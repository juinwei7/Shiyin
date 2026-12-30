using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Shiyin.IO;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>伺服器的 /api/v1/info（M§36.2）</summary>
/// <summary>Mcp：公司讓不讓 AI 工具讀取會議（本地 MCP，R69.6）；沒有 = 允許。Sharing：分享會議（R125、M§99.2），關著、舊的伺服器是 null。
/// Cloud：拾音雲端（R136、M§109.2 的 "cloud": true），公司版沒有這個欄位。TranscriptionEnabled：公司關掉伺服器轉錄時是 false（R50.9），舊的伺服器沒有 = 有提供。
/// Branding、Retention、Watermark：公司伺服器的模組（R142、M§114.1），模組沒開是 null。External：伺服器用外部服務轉錄（R143、M§116），在伺服器自己轉是 null。
/// Records：雲端紀錄的模組打開了（R144、M§117.1）；SharedFolders：共用資料夾（雲端紀錄和模組 archive 都打開，R151、M§126.1）。
/// LlmStream：提問可以邊產生邊顯示（R161.9、M§36.2），舊的伺服器沒有</summary>
public sealed record EnterpriseInfo(string Name, string Version, int ApiVersion, int MinAppApi, int? MaxAudioSeconds, string Engine, bool Llm, bool? Mcp = null,
    EnterpriseShares.Sharing? Sharing = null, bool Cloud = false, bool? TranscriptionEnabled = null,
    CompanyBranding? Branding = null, DeviceRetention? Retention = null, CompanyWatermark? Watermark = null, ExternalTranscription? External = null,
    bool Records = false, bool SharedFolders = false, bool LlmStream = false)
{
    /// <summary>能轉錄的會議語言（拾音雲端的 transcription.languages）；沒有給是 null</summary>
    public IReadOnlyList<string>? Languages { get; init; }
    /// <summary>免費方案收得下多長的會議（拾音雲端的 freePlan，R176、M§148.4）；舊的雲端、公司的伺服器是 null</summary>
    public Transcribe.CloudSpeedOffer.Room? FreePlan { get; init; }
}

/// <summary>登入的帳號（不含密鑰），存在 settings.json</summary>
/// <summary>登入的帳號（不含密鑰）；ServerVersion 是伺服器的版本（回報問題用，R52.3），4.2 以前存的帳號沒有</summary>
/// Mcp 是公司關掉本地 MCP 時的 false（R69.6）；Sharing 是公司開了分享會議（R125），沒開是 null；Cloud 是登入了拾音雲端（R136.1）；
/// Transcription 是公司關掉伺服器轉錄時的 false（R50.9），有提供是 null；SharedFolders 是公司打開了共用資料夾（R151）；LlmStream 是伺服器支援提問邊產生邊顯示（R161.9）
public sealed record EnterpriseAccount(string Email, string Name, string ServerName, string Engine, bool Llm, string? ServerVersion = null, bool? Mcp = null,
    EnterpriseShares.Sharing? Sharing = null, bool Cloud = false, bool? Transcription = null,
    CompanyBranding? Branding = null, DeviceRetention? Retention = null, CompanyWatermark? Watermark = null, ExternalTranscription? External = null,
    bool Records = false, bool SharedFolders = false, bool LlmStream = false)
{
    /// <summary>頁面、選項上的公司名稱：品牌打開時是公司設定的名稱（R142.1）</summary>
    public string CompanyName => Branding?.Name ?? ServerName;
}

/// <summary>帳號的種類（R136.1、M§109.1）：同時只能登入一個</summary>
public enum EnterpriseKind { None, Company, Cloud }

/// <summary>企業伺服器的回應：內容是位元組，標頭（含內容的標頭，例如 Content-Range）攤平成不分大小寫的字典（分享的上傳、下載用，M§99.2）</summary>
public sealed record EnterpriseResponse(int Status, byte[] Body, IReadOnlyDictionary<string, string> Headers)
{
    public string Text => Encoding.UTF8.GetString(Body);
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

/// <summary>
/// 分塊上傳的一塊（R165、M§36.2）：一次寫 64 KB，記下最後一次寫出去的時間、開始送了沒、整塊送完了沒；看門狗問卡住了沒。
/// SocketsHttpHandler 在舊的連線上重送時會再寫一次：每次開始寫都從頭算
/// </summary>
sealed class UploadContent(byte[] payload) : HttpContent
{
    public const string MediaType = "application/offset+octet-stream";
    const int Piece = 64 * 1024;
    readonly object gate = new();
    DateTime last = DateTime.UtcNow;
    bool started, done;

    public bool SentAll { get { lock (gate) return done; } }

    /// <summary>送到一半 Sending 沒有寫出新的資料；還沒開始送（排隊等連線、連線中）、整塊送完 Waiting 沒有回應</summary>
    public bool Stalled((TimeSpan Sending, TimeSpan Waiting) limits)
    {
        lock (gate) return DateTime.UtcNow - last > (started && !done ? limits.Sending : limits.Waiting);
    }

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancel)
    {
        lock (gate) { last = DateTime.UtcNow; started = true; done = false; }
        for (var at = 0; at < payload.Length; at += Piece)
        {
            await stream.WriteAsync(payload.AsMemory(at, Math.Min(Piece, payload.Length - at)), cancel);
            lock (gate) last = DateTime.UtcNow;
        }
        await stream.FlushAsync(cancel);
        lock (gate) { last = DateTime.UtcNow; done = true; }
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, default);

    protected override bool TryComputeLength(out long length)
    {
        length = payload.Length;
        return true;
    }
}

/// <summary>轉錄交給企業伺服器時，畫面上進度後面的說明（排隊第幾、為什麼在等）；有值就顯示「改在這台電腦轉錄」（R50.3、R50.5）。
/// Quota：拾音雲端的額度用完（R136.7），旁邊多「升級方案…」；Upgrade：免費方案在拾音雲端排隊、前面有人（R167.2），旁邊多「訂閱優先轉錄…」</summary>
public sealed record ServerNote(string Text, bool Waiting = false, bool Quota = false, bool Queued = false, bool Upgrade = false);

/// <summary>refresh token 存在哪裡：Windows 是認證管理員（design-windows §12.11），測試、DEBUG 放記憶體</summary>
public interface ISecretStore
{
    string? Read(string account);
    void Save(string account, string value);
    void Delete(string account);
}

/// <summary>QuotaExceeded：拾音雲端的額度用完（R136.7、M§109.4）</summary>
public enum EnterpriseFailure { InvalidUrl, NotShiyin, ServerTooOld, AppTooOld, Unreachable, Untrusted, LoginExpired, Forbidden, Denied, Server, Cancelled, QuotaExceeded }

/// <summary>企業伺服器的錯誤；ServerKind 是伺服器的 error.kind（busy、not_found…）；Quota 是額度用完時的那一項、用了多少</summary>
public sealed class EnterpriseException(EnterpriseFailure kind, string message, string? serverKind = null) : Exception(message)
{
    public EnterpriseFailure Kind { get; } = kind;
    public string? ServerKind { get; } = serverKind;
    public CloudQuota? Quota { get; init; }

    /// <summary>cloud：登入（或正在登入）的是拾音雲端時另一句（R136.9）；沒給時看存著的帳號（ServerNames）</summary>
    public static EnterpriseException Of(EnterpriseFailure kind, string? detail = null, bool? cloud = null)
    {
        var isCloud = cloud ?? ServerNames.Cloud;
        return new(kind, kind switch
        {
            EnterpriseFailure.InvalidUrl => L.T("網址不對：要以 https:// 開頭，例如 https://shiyin.example.com"),
            // 雲端的網址是內建的，不會是使用者打錯：回的東西不對就是路上被攔了（D299，同 Mac）
            EnterpriseFailure.NotShiyin => isCloud ? ServerNames.CloudBusy : L.T("這個網址不是拾音的企業伺服器"),
            EnterpriseFailure.ServerTooOld => isCloud ? ServerNames.CloudBusy : L.T("企業伺服器的版本太舊，請通知公司的管理者更新"),
            EnterpriseFailure.AppTooOld => L.T("拾音的版本太舊，請先更新拾音"),
            // 拾音雲端用中性的說法，系統的錯誤只進 log（R164）；系統的錯誤說明自己有句號，放進括號會變成「（….）。」（同 Mac）
            EnterpriseFailure.Unreachable => isCloud ? ServerNames.CloudBusy
                : L.F("連不到企業伺服器（%@）。請確認網址，在公司外面要先連 VPN。", (detail ?? "").TrimEnd('。', '.', ' ')),
            EnterpriseFailure.Untrusted => isCloud ? L.T("拾音雲端的憑證不受這台電腦信任：所在的網路可能攔截了連線，換一個網路再試")
                : L.T("企業伺服器的憑證不受這台電腦信任，請公司的管理者協助安裝憑證"),
            EnterpriseFailure.LoginExpired => isCloud ? L.T("拾音雲端的登入已失效，請重新登入") : L.T("企業伺服器的登入已失效，請重新登入"),
            EnterpriseFailure.Cancelled => L.T("已取消"),
            _ => detail ?? "",
        });
    }

    /// <summary>只有伺服器說帳號被停用、不在允許的網域這類（kind forbidden）才是登入失效；額度用完、密碼不對（D221）、路上擋下的（D299）不登出</summary>
    public bool ExpiresLogin => Kind == EnterpriseFailure.Forbidden;

    public bool IsQuota => Kind == EnterpriseFailure.QuotaExceeded;

    /// <summary>設定問題（登入失效、帳號被停用）：工作停著等，不算失敗（R49.4、R51.3）</summary>
    public bool IsSetupProblem => Kind is EnterpriseFailure.LoginExpired or EnterpriseFailure.Forbidden or EnterpriseFailure.Denied
        or EnterpriseFailure.NotShiyin or EnterpriseFailure.ServerTooOld or EnterpriseFailure.AppTooOld or EnterpriseFailure.InvalidUrl
        or EnterpriseFailure.Untrusted;

    /// <summary>暫時的問題：連不上、伺服器忙、5xx（R50.5：等著、自動再試）</summary>
    public bool IsTemporary => Kind == EnterpriseFailure.Unreachable || (Kind == EnterpriseFailure.Server && ServerKind is "busy" or "server_error");
}

/// <summary>
/// 企業伺服器（M§36、R49～R52、design-windows §12.11）：網址、登入（伺服器的登入頁＋OAuth 授權碼＋PKCE，D121）、換 token、呼叫 API。
/// 網址和帳號（不含密鑰）存設定，有帳號就算登入了；refresh token 只存在認證管理員（R49.6）；access token 只放記憶體。
/// Windows 的登入頁用預設瀏覽器打開，回來走 shiyin://auth（App 把網址交給 <see cref="CompleteSignIn"/>）
/// </summary>
public sealed class EnterpriseServer : IEnterpriseAccess
{
    public const string UrlKey = "enterpriseServerURL";
    public const string AccountKey = "enterpriseServerAccount";
    public const string CredentialAccount = "enterpriseServer";
    public const int ApiVersion = 1;
    public const string RedirectUri = "shiyin://auth";
    public static readonly TimeSpan AttemptLifetime = TimeSpan.FromMinutes(10);

    readonly AppSettings settings;
    readonly HttpClient http;
    readonly ISecretStore secrets;
    readonly string appVersion;
    readonly string device;
    readonly SemaphoreSlim refreshing = new(1);
    readonly object gate = new();
    string? accessToken;
    DateTime accessExpires = DateTime.MinValue;
    string? expiredMessage;
    CloudAccount? cloudAccount;
    DateTime cloudAccountFetched = DateTime.MinValue;
    /// <summary>第幾次拿帳號資料：比較早送出的比較晚回來時（強制重拿、換工作區），不要用舊的蓋掉新的</summary>
    int cloudAccountRequest;

    /// <summary>登入狀態、帳號改了（在呼叫的執行緒上觸發）</summary>
    public event Action? Changed;

    /// <summary>DEBUG 可以用本機的 http（R49.2）</summary>
    public bool AllowLocalHttp { get; init; }

    /// <summary>
    /// 分塊上傳的一塊送到一半多久送不出資料、還沒開始送／整塊送完多久沒有回應就斷掉（R165、M§36.2）；測試改小。
    /// 送完要等久一點：最後一塊伺服器要算整個檔的 SHA-256、組檔，上行慢時「送完」的資料可能還在系統的緩衝裡
    /// </summary>
    public (TimeSpan Sending, TimeSpan Waiting) UploadStall { get; init; } = (TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120));

    /// <summary>DEBUG 的 --set cloudServerURL=&lt;網址&gt;（M§109.6，AppHost 給）：打開拾音雲端、接本機的假伺服器；測試也用它</summary>
    public Uri? CloudDebugUrl { get; init; }
    /// <summary>拾音雲端開放了（R136.8）：沒開放時介面上不出現雲端</summary>
    public bool CloudAvailable => CloudService.Released || CloudDebugUrl is not null;
    public Uri CloudUrl => CloudDebugUrl ?? CloudService.DefaultUrl;

    /// <summary>公司詞彙表（R53）；App 給 SHIYIN_HOME 裡的檔案</summary>
    public CompanyGlossary Glossary { get; init; } = new(null);

    /// <summary>這台電腦不會變的值（App 給 Windows 的 MachineGuid）：換 token 時帶的代號由它算（<see cref="DeviceKey"/>）；沒給就不帶</summary>
    public string? DeviceSeed { get; init; }

    /// <summary>
    /// 這台電腦在這台伺服器的代號（伺服器算同時登入的電腦用，M§36.2、D272）：seed 加伺服器的主機名稱取 SHA-256 的前 16 bytes。
    /// 電腦名稱會變、代號不會；每台伺服器拿到的不一樣，也看不出 seed
    /// </summary>
    public static string DeviceKey(Uri server, string seed) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"shiyin-device|{server.IdnHost.ToLowerInvariant()}|{seed}")).AsSpan(0, 16));

    /// <summary>http 要用 <see cref="NoRedirectClient"/>：企業伺服器的請求不跟著轉址（M§36.2、D126）</summary>
    public EnterpriseServer(AppSettings settings, HttpClient http, ISecretStore secrets, string appVersion, string device)
    {
        this.settings = settings;
        this.http = http;
        this.secrets = secrets;
        this.appVersion = appVersion;
        this.device = device;
    }

    /// <summary>
    /// DEBUG 的 --set debugEnterpriseUnreachable=YES（R93、design-windows §11.26，同 Mac 的 -debugEnterpriseUnreachable）：
    /// 假裝登入了一台連不上的伺服器（http://127.0.0.1:9），只在記憶體，不寫設定、不讀認證管理員
    /// </summary>
    public bool DebugUnreachable { get; init; }
    static readonly Uri UnreachableUrl = new("http://127.0.0.1:9/");

    public EnterpriseAccount? Account
    {
        get
        {
            if (DebugUnreachable) return new EnterpriseAccount("debug@example.invalid", "", "", "breeze", false);
            if (settings.String(AccountKey) is not { Length: > 0 } json) return null;
            try
            {
                var o = JsonNode.Parse(json) as JsonObject;
                return o is null ? null : new EnterpriseAccount(Str(o, "email"), Str(o, "name"), Str(o, "serverName"), Str(o, "engine"),
                    o["llm"]?.GetValue<bool>() ?? false, o["serverVersion"]?.GetValue<string>(), OptionalBool(o["mcp"]), EnterpriseShares.ParseSharing(o["sharing"]),
                    OptionalBool(o["cloud"]) == true, OptionalBool(o["transcription"]) == false ? false : null,
                    CompanyPolicy.ParseBranding(o["branding"]), CompanyPolicy.ParseRetention(o["deviceRetention"]), CompanyPolicy.ParseWatermark(o["watermark"]),
                    CompanyPolicy.ParseExternal(o["transcriptionExternal"]), OptionalBool(o["records"]) == true, OptionalBool(o["sharedFolders"]) == true,
                    OptionalBool(o["llmStream"]) == true);
            }
            catch (JsonException) { return null; }
        }
    }

    public bool HasAccount => Account is not null;
    /// <summary>登出了（不是登入失效）：等伺服器的轉錄改回這台電腦（R49.5，同 Mac 的 isSignedOut）</summary>
    public bool IsSignedOut => !DebugUnreachable && !HasAccount;

    /// <summary>伺服器有提供轉錄（R50.9）：有帳號，而且公司沒有關掉</summary>
    public bool Transcribes => Account is { Transcription: not false };

    /// <summary>帳號的種類（R136.1）</summary>
    public EnterpriseKind Kind => Account is { } account ? account.Cloud ? EnterpriseKind.Cloud : EnterpriseKind.Company : EnterpriseKind.None;
    public bool IsCloud => Account?.Cloud == true;

    /// <summary>介面上的字照登入的是哪一種寫（R136.9）：公司的字一字不改，雲端另一句</summary>
    public string Named(string company, string cloud) => IsCloud ? cloud : company;

    /// <summary>選項、設定裡的名稱：「拾音雲端」或「企業伺服器（公司名稱）」</summary>
    public string DisplayName => Account is not { } account ? L.T("企業伺服器") : account.Cloud ? L.T("拾音雲端") : L.F("企業伺服器（%@）", account.CompanyName);

    // MARK: 公司的 logo（R142.1、M§114.2）

    /// <summary>logo 的快取資料夾（SHIYIN_HOME/cache）；null 時不下載（測試）</summary>
    public string? LogoDirectory { get; init; }

    /// <summary>快取的檔名帶 logo 網址的版本（v=）：公司換了 logo 就是另一個檔</summary>
    public string? LogoFile(string logo)
    {
        if (LogoDirectory is null) return null;
        var version = ParseQuery(logo.IndexOf('?') is var i and >= 0 ? logo[(i + 1)..] : "").GetValueOrDefault("v");
        return version is { Length: > 0 } && version.All(char.IsAsciiLetterOrDigit) ? Path.Combine(LogoDirectory, "company-logo-" + version) : null;
    }

    /// <summary>帳號頁顯示的公司 logo（已經下載的）；沒有是 null</summary>
    public string? CompanyLogoPath => Account is { Cloud: false, Branding.Logo: { } logo } && LogoFile(logo) is { } file && File.Exists(file) ? file : null;

    /// <summary>只收 PNG、JPEG，1 MB 以內</summary>
    public static bool IsLogoImage(byte[] data) =>
        data.Length is > 8 and <= 1_000_000 && (data.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }) || data.AsSpan(0, 3).SequenceEqual(new byte[] { 0xFF, 0xD8, 0xFF }));

    /// <summary>照帳號的 branding 更新 logo：沒有就刪掉快取；有新的版本就下載（失敗保留原本的圖示）</summary>
    public async Task RefreshLogo(Uri baseUrl, CancellationToken cancel = default)
    {
        if (Account?.Branding?.Logo is not { } logo || LogoFile(logo) is not { } file)
        {
            RemoveLogos(null);
            return;
        }
        if (!File.Exists(file))
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUrl, logo.TrimStart('/')));
                var response = await SendRaw(request, TimeSpan.FromSeconds(15), cancel);
                if (response.Status != 200 || !IsLogoImage(response.Body)) return;
                Directory.CreateDirectory(LogoDirectory!);
                await File.WriteAllBytesAsync(file + ".tmp", response.Body, cancel);
                File.Move(file + ".tmp", file, overwrite: true);
            }
            catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException or IOException) { return; }
        }
        RemoveLogos(file);
        Changed?.Invoke();
    }

    void RemoveLogos(string? keep)
    {
        if (LogoDirectory is null || !Directory.Exists(LogoDirectory)) return;
        foreach (var file in Directory.GetFiles(LogoDirectory, "company-logo-*"))
            if (file != keep) LocalFiles.TryDelete(file);
    }

    /// <summary>錯誤訊息用雲端的說法：登入的是雲端，或是正在連雲端的網址（登入雲端時還沒有帳號）</summary>
    /// <summary>
    /// 這個網址是拾音雲端（錯誤用雲端的說法）：存著的雲端帳號那台、或內建的雲端網址；沒給網址時看存著的帳號。
    /// 已經登入拾音雲端時加入公司的伺服器，公司那台連不到要說「先連 VPN」，不是「拾音雲端忙碌中」（原本只要存著雲端帳號就一律算雲端）
    /// </summary>
    bool CloudTarget(Uri? target) => target is null ? IsCloud
        : (IsCloud && SavedUrl is { } saved && SameServer(saved, target))
          || (CloudAvailable && string.Equals(target.GetLeftPart(UriPartial.Authority), CloudUrl.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase));
    int loginGeneration;
    /// <summary>登入、登出、登入失效各加一：一串動作（同步一輪）開始時記下來，途中不一樣了就是換了帳號（同 Mac 的 loginGeneration，M§36.2）</summary>
    public int LoginGeneration => Volatile.Read(ref loginGeneration);

    public bool IsSignedIn { get { lock (gate) return DebugUnreachable || (HasAccount && expiredMessage is null); } }
    /// <summary>登入失效的說明；沒有失效是 null</summary>
    public string? ExpiredMessage { get { lock (gate) return HasAccount ? expiredMessage : null; } }
    public Uri? SavedUrl => DebugUnreachable ? UnreachableUrl : Normalized(settings.String(UrlKey) ?? "", AllowLocalHttp);
    /// <summary>隱私說明用的主機名稱（M§36.5）；國際化網域是 punycode</summary>
    public string Host => SavedUrl?.IdnHost ?? "";
    public string Language => L.English ? "en" : "zh-TW";

    // IEnterpriseAccess（整理工具，R51）
    public string? BaseUrl => HasAccount ? SavedUrl?.ToString().TrimEnd('/') : null;
    public HttpClient Http => http;
    public bool LlmReady => IsSignedIn && Account?.Llm == true;
    /// <summary>伺服器支援提問邊產生邊顯示（R161.9、M§36.3）</summary>
    public bool StreamsLlm => Account?.LlmStream == true;
    /// <summary>拾音雲端：設定選的工作區（M§109.2）；公司的伺服器不帶</summary>
    public string? Workspace => IsCloud && settings.String(CloudService.WorkspaceKey) is { Length: > 0 } workspace ? workspace : null;
    public void ForgetWorkspace() => settings.Remove(CloudService.WorkspaceKey);

    async Task<string> IEnterpriseAccess.AccessToken(CancellationToken cancel)
    {
        try { return await AccessToken(cancel); }
        catch (EnterpriseException e) when (e.IsSetupProblem) { throw LLMException.NotConfigured(e.Message); }
        catch (EnterpriseException e) { throw LLMException.Unreachable(e.Message); }
    }

    static string Str(JsonObject o, string key) => o[key]?.GetValue<string>() ?? "";

    /// <summary>
    /// 伺服器的回應型別不對（例如 apiVersion 是字串、transcription 不是物件）時 GetValue、索引子丟出的例外：
    /// 加入連結可以指到任何網站，接住當成不是拾音的伺服器，不能讓 app 當掉（design-windows §12.11）
    /// </summary>
    static bool IsMalformed(Exception e) => e is JsonException or InvalidOperationException or FormatException or ArgumentException;

    /// <summary>企業伺服器專用的 HttpClient（M§36.2、D126）：不跟著轉址。跟著 307、308 轉到別的主機時，
    /// Authorization 會拿掉，但 body（refresh token、錄音、逐字稿）照樣送過去。下載模型、更新用的共用 HttpClient 不變。
    /// 標頭用 UTF-8 送（保險；連結的密碼已經是百分比編碼的 ASCII，M§109.2）：預設只收 ASCII，有非 ASCII 的標頭送出時丟例外</summary>
    public static HttpClient NoRedirectClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8 }) { Timeout = TimeSpan.FromMinutes(20) };

    // MARK: 網址

    /// <summary>
    /// 只接受 https；DEBUG 可以用本機的 http。去掉結尾的 /，貼了 /api/v1/info、加入連結的 /join 之類的也去掉。
    /// 有帳號密碼（user:pass@）的不接受（加入連結用來假裝成別的網站，M§36.2）
    /// </summary>
    public static Uri? Normalized(string text, bool allowLocalHttp = false)
    {
        var value = text.Trim();
        if (value.Length == 0) return null;
        if (!value.Contains("://", StringComparison.Ordinal)) value = "https://" + value;
        while (value.EndsWith('/')) value = value[..^1];
        foreach (var suffix in new[] { "/api/v1/info", "/api/v1", "/admin", "/login", "/join" })
            if (value.EndsWith(suffix, StringComparison.Ordinal)) value = value[..^suffix.Length];
        if (!Uri.TryCreate(value + "/", UriKind.Absolute, out var url) || url.Host.Length == 0 || url.UserInfo.Length > 0) return null;
        if (url.Scheme == "https") return url;
        if (allowLocalHttp && url.Scheme == "http" && url.Host is "127.0.0.1" or "localhost" or "[::1]") return url;
        return null;
    }

    /// <summary>給人看的主機名稱：國際化網域是 punycode（xn--…），長得像別的網站的字元騙不了人</summary>
    public static string DisplayHost(Uri url) => url.IdnHost;

    /// <summary>同一台伺服器（不管結尾的斜線、大小寫，同 Mac）</summary>
    public static bool SameServer(Uri a, Uri b) =>
        string.Equals(a.ToString().TrimEnd('/'), b.ToString().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>確認那是拾音的伺服器、版本相容（R49.1、R49.2）；型別不對也是「不是拾音的企業伺服器」</summary>
    public async Task<EnterpriseInfo> FetchInfo(Uri url, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url, "api/v1/info"));
        request.Headers.AcceptLanguage.ParseAdd(Language);
        var (status, body, _) = await Send(request, TimeSpan.FromSeconds(15), cancel);
        EnterpriseInfo? info = null;
        if (status == 200)
        {
            try
            {
                if (JsonNode.Parse(body) is JsonObject o && o["server"]?.GetValue<string>() == "shiyin")
                    info = new EnterpriseInfo(Str(o, "name"), Str(o, "version"), o["apiVersion"]?.GetValue<int>() ?? 0, o["minAppApi"]?.GetValue<int>() ?? 0,
                        o["maxAudioSeconds"]?.GetValue<int>(), o["transcription"]?["engine"]?.GetValue<string>() ?? "breeze", o["llm"]?.GetValue<bool>() ?? false,
                        OptionalBool(o["mcp"]), EnterpriseShares.ParseSharing(o["sharing"]), OptionalBool(o["cloud"]) == true,
                        OptionalBool(o["transcription"]?["enabled"]), CompanyPolicy.ParseBranding(o["branding"]),
                        CompanyPolicy.ParseRetention(o["deviceRetention"]), CompanyPolicy.ParseWatermark(o["watermark"]),
                        CompanyPolicy.ParseExternal(o["transcription"]?["external"]), OptionalBool(o["records"]?["enabled"]) == true,
                        OptionalBool(o["sharedFolders"]?["enabled"]) == true, OptionalBool(o["llmStream"]) == true)
                    {
                        // 格式怪的當成沒有，不能讓登入失敗
                        Languages = (o["transcription"]?["languages"] as JsonArray)?.Select(l => l is JsonValue v && v.TryGetValue<string>(out var code) ? code : null).OfType<string>().ToList(),
                        FreePlan = Services.CloudAccount.ParseFreePlan(o["freePlan"]),
                    };
            }
            catch (Exception e) when (IsMalformed(e)) { }
        }
        if (info is null) throw EnterpriseException.Of(EnterpriseFailure.NotShiyin, cloud: CloudTarget(url));
        if (info.ApiVersion < ApiVersion) throw EnterpriseException.Of(EnterpriseFailure.ServerTooOld, cloud: info.Cloud || CloudTarget(url));
        if (info.MinAppApi > ApiVersion) throw EnterpriseException.Of(EnterpriseFailure.AppTooOld);
        return info;
    }

    // MARK: 登入（M§36.2）

    /// <summary>一次登入：PKCE 的 verifier 和 state 只放記憶體，10 分鐘有效</summary>
    public sealed record Attempt(Uri Base, EnterpriseInfo Info, string Verifier, string State, DateTime Expires)
    {
        public Uri LoginUrl
        {
            get
            {
                var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));
                var query = string.Join("&", new[]
                {
                    ("client_id", "shiyin-app"), ("redirect_uri", RedirectUri), ("state", State),
                    ("code_challenge", challenge), ("code_challenge_method", "S256"),
                }.Select(p => p.Item1 + "=" + Uri.EscapeDataString(p.Item2)));
                return new Uri(Base, "login?" + query);
            }
        }
    }

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    static string Random32() => Base64Url(RandomNumberGenerator.GetBytes(32));

    Attempt? pending;
    /// <summary>還在等瀏覽器登入的登入頁網址（DEBUG 的控制通道用：虛擬機沒有瀏覽器時，從外面走登入頁，再把 shiyin://auth 交回來）</summary>
    public Uri? PendingLoginUrl { get { lock (gate) return pending?.LoginUrl; } }
    /// <summary>正在登入的是不是拾音雲端；沒有在登入是 null</summary>
    public bool? PendingIsCloud { get { lock (gate) return pending?.Info.Cloud; } }

    /// <summary>第一步：檢查網址，準備好登入頁的網址（App 用預設瀏覽器打開）</summary>
    public async Task<Attempt> BeginSignIn(string text, CancellationToken cancel = default)
    {
        if (Normalized(text, AllowLocalHttp) is not { } url) throw EnterpriseException.Of(EnterpriseFailure.InvalidUrl);
        var info = await FetchInfo(url, cancel);
        var attempt = new Attempt(url, info, Random32() + Random32(), Random32(), DateTime.UtcNow + AttemptLifetime);
        lock (gate) pending = attempt;
        return attempt;
    }

    /// <summary>使用者按了「取消」（R136.3）：之後瀏覽器才轉回來的 state 對不上，當成取消</summary>
    public void CancelSignIn()
    {
        lock (gate) pending = null;
    }

    /// <summary>第二步：登入頁轉回 shiyin://auth?code=…&amp;state=…（App 收到網址時呼叫）。state 不是這次發的（網頁裡的連結、舊的登入）就忽略</summary>
    public async Task CompleteSignIn(Uri callback, CancellationToken cancel = default)
    {
        var query = ParseQuery(callback.Query);
        Attempt? attempt;
        lock (gate) attempt = pending;
        if (attempt is null || attempt.Expires < DateTime.UtcNow || query.GetValueOrDefault("state") != attempt.State)
            throw EnterpriseException.Of(EnterpriseFailure.Cancelled);
        lock (gate) pending = null;
        if (query.ContainsKey("error"))
            throw new EnterpriseException(EnterpriseFailure.Denied, query.GetValueOrDefault("error_description")
                ?? (attempt.Info.Cloud ? L.T("拾音雲端拒絕了這次登入") : L.T("企業伺服器拒絕了這次登入")));
        if (query.GetValueOrDefault("code") is not { Length: > 0 } code) throw EnterpriseException.Of(EnterpriseFailure.Cancelled);
        var tokens = await TokenRequest(attempt.Base, new JsonObject
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["code_verifier"] = attempt.Verifier,
            ["device"] = device, ["platform"] = "windows", ["appVersion"] = appVersion,
            ["deviceKey"] = DeviceSeed is { } seed ? DeviceKey(attempt.Base, seed) : null,
        }, cancel);
        // 加入連結換到另一台（R49.7、M§36.2）：新的登入成功了才登出舊的。先拿舊伺服器的 access token
        //（同時在換的 token 也等它換完，不然換完會把舊伺服器的 refresh token 寫回去），存好新的登入之後再撤銷
        (Uri Url, string? Token)? previous = null;
        if (HasAccount && SavedUrl is { } old && !SameServer(old, attempt.Base))
        {
            string? token = null;
            try { token = await AccessToken(cancel); }
            catch (EnterpriseException) { }
            previous = (old, token);
        }
        // 從這裡開始是新的登入：進行中的同步停下來，還在換的舊 token 回來時不能蓋掉新的（AccessToken 在同一把鎖裡比）。
        // 網址、帳號和兩個 token 在同一把鎖裡一起換：分開換的話，中間來要 token 的會把新的 refresh token 送到舊的伺服器，
        // 被退回來還會把剛登入的當成失效；或拿新帳號的 token 送舊帳號的會議。代別最後才加：看到新的代別時，
        // 其他的一定都換好了；拿著舊代別的，要到 token 之後會再比一次（2026-12-22 code review）
        lock (gate)
        {
            secrets.Save(CredentialAccount, tokens.Refresh);   // 存不進去會丟例外：其他的都還沒換，維持原本的登入
            settings.Set(UrlKey, attempt.Base.ToString().TrimEnd('/'));
            // 換了一台：上一台的工作區、帳號資料不能帶過去（M§109.2）
            settings.Remove(CloudService.WorkspaceKey);
            cloudAccount = null;
            cloudAccountFetched = DateTime.MinValue;
            SaveAccount(tokens.Email, tokens.Name, attempt.Info);
            accessToken = tokens.Access;
            accessExpires = DateTime.UtcNow + TimeSpan.FromSeconds(tokens.ExpiresIn - 60);
            expiredMessage = null;
            Interlocked.Increment(ref loginGeneration);
        }
        Log.Info("enterprise server signed in");
        if (previous is { } p)
        {
            // 舊伺服器那邊撤銷這台電腦（送不出去也照樣換）；舊公司的詞彙表不能留給新的公司用
            if (p.Token is { } token) await Revoke(p.Url, token, cancel);
            Glossary.Clear();
            // 新的伺服器沒有提供整理：整理工具原本是「公司」的改成還沒設定（同登出，R49.5）
            if (!attempt.Info.Llm) ServerUse.ForgetSummarizer(settings);
            Log.Info("enterprise server switched");
        }
        Changed?.Invoke();
        await RefreshLogo(attempt.Base, cancel);
        await RefreshGlossary(cancel);
    }

    /// <summary>重新讀伺服器的資訊（R51.5、M§36.3）：公司在後台加了模型、改了名稱或轉錄引擎；連不上就保留舊的。不讀認證管理員</summary>
    public async Task RefreshInfo(CancellationToken cancel = default)
    {
        if (SavedUrl is not { } url || Account is not { } before) return;
        EnterpriseInfo info;
        try { info = await FetchInfo(url, cancel); }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException) { return; }
        // 讀的時候登出、換了帳號或伺服器：不要蓋掉
        if (Account is not { } current || current.Email != before.Email || SavedUrl is not { } saved || !SameServer(saved, url)) return;
        var transcription = info.TranscriptionEnabled == false ? false : (bool?)null;
        if (current.ServerName != info.Name || current.Engine != info.Engine || current.Llm != info.Llm || current.ServerVersion != info.Version
            || current.Mcp != info.Mcp || current.Sharing != info.Sharing || current.Cloud != info.Cloud || current.Transcription != transcription
            || current.Branding != info.Branding || current.Retention != info.Retention || current.Watermark != info.Watermark || current.External != info.External
            || current.Records != info.Records || current.SharedFolders != info.SharedFolders || current.LlmStream != info.LlmStream)
        {
            SaveAccount(current.Email, current.Name, info);
            // logo 換了：下載新的（M§114.2）
            if (current.Branding != info.Branding) await RefreshLogo(url, cancel);
            Changed?.Invoke();
            settings.NotifySummarizerChanged();
        }
        else if (info.Branding?.Logo is not null && CompanyLogoPath is null) await RefreshLogo(url, cancel);
        await RefreshGlossary(cancel);
    }

    /// <summary>公司詞彙表（R53.1）：舊的伺服器回 404 就是沒有；連不上、登入失效保留上次的</summary>
    public async Task RefreshGlossary(CancellationToken cancel = default)
    {
        if (!IsSignedIn) return;
        try
        {
            var (status, body, _) = await Call(HttpMethod.Get, "api/v1/glossary", timeout: TimeSpan.FromSeconds(15), cancel: cancel);
            if (status == 404) { Glossary.Save([], null); return; }
            if (status != 200 || JsonNode.Parse(body) is not JsonObject o || o["terms"] is not JsonArray terms) return;
            Glossary.Save(terms.Select(t => t?.GetValue<string>()).OfType<string>(), o["updatedAt"]?.GetValue<string>());
        }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException) { }
    }

    /// <summary>shiyin://join?server=… 是不是加入連結（R49.7）</summary>
    public static bool IsJoin(string url) =>
        url.StartsWith("shiyin://join", StringComparison.OrdinalIgnoreCase) || url.StartsWith("shiyin:join", StringComparison.OrdinalIgnoreCase);

    /// <summary>加入連結裡的伺服器網址（還沒檢查）</summary>
    public static string JoinServer(string url)
    {
        var query = url.IndexOf('?') is var i and >= 0 ? url[(i + 1)..] : "";
        return ParseQuery(query).GetValueOrDefault("server") ?? "";
    }

    void SaveAccount(string email, string name, EnterpriseInfo info)
    {
        var account = new JsonObject
        {
            ["email"] = email, ["name"] = name, ["serverName"] = info.Name, ["engine"] = info.Engine, ["llm"] = info.Llm,
            ["serverVersion"] = info.Version,
        };
        if (info.Mcp is bool mcp) account["mcp"] = mcp;
        if (info.TranscriptionEnabled == false) account["transcription"] = false;
        // 拾音雲端（R136.1）：照 info 的 cloud 記，公司的伺服器不寫
        if (info.Cloud) account["cloud"] = true;
        // 公司伺服器的模組（R142）：打開了才記
        if (info.Branding is { } branding) account["branding"] = CompanyPolicy.Save(branding);
        if (info.Retention is { } retention) account["deviceRetention"] = CompanyPolicy.Save(retention);
        if (info.Watermark is { } watermark) account["watermark"] = CompanyPolicy.Save(watermark);
        // 伺服器用外部服務轉錄（R143）
        if (info.External is { } external) account["transcriptionExternal"] = CompanyPolicy.Save(external);
        // 雲端紀錄（R144）：模組打開了才記
        if (info.Records) account["records"] = true;
        // 共用資料夾（R151）：公司打開了才記
        if (info.SharedFolders) account["sharedFolders"] = true;
        // 提問邊產生邊顯示（R161.9）：伺服器支援才記
        if (info.LlmStream) account["llmStream"] = true;
        // 分享會議（R125）：公司開了才記（同 Mac 的 Account.sharing）；連結的權限、只能看（R137）照伺服器給的原樣記
        if (info.Sharing is { Enabled: true } sharing)
        {
            var saved = new JsonObject
            {
                ["enabled"] = true, ["publicLinks"] = sharing.PublicLinks,
                ["maxDays"] = sharing.MaxDays is int days ? days : null, ["maxBytes"] = sharing.MaxBytes is long bytes ? bytes : null,
            };
            if (sharing.LinkAccess is { } access) saved["linkAccess"] = new JsonArray([.. access.Select(a => (JsonNode)a)]);
            if (sharing.ViewOnly is bool viewOnly) saved["viewOnly"] = viewOnly;
            account["sharing"] = saved;
        }
        settings.Set(AccountKey, account.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        // 存帳號的唯一入口（重讀 info、登入、加入別台都經過這裡）：公司沒有提供伺服器轉錄（R50.9）而轉錄還選著伺服器時改回本機的，
        // 不然設定會卡在 server（例如從有提供的公司換到關掉的公司）。之後公司又打開不自動切回
        if (info.TranscriptionEnabled == false && ServerUse.UsesServerTranscription(settings)) ServerUse.SetTranscription(settings, false);
    }

    static bool? OptionalBool(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    /// <summary>公司的企業伺服器關掉了「讓 AI 工具讀取會議」（R69.6、M§44.1）：直接讀存著的帳號（shiyin-mcp 不建 EnterpriseServer）</summary>
    public static bool McpBlocked(AppSettings settings)
    {
        if (settings.String(AccountKey) is not { Length: > 0 } json) return false;
        try { return JsonNode.Parse(json) is JsonObject o && OptionalBool(o["mcp"]) == false; }
        catch (JsonException) { return false; }
    }

    /// <summary>shiyin://auth 的網址是不是登入的回呼（App 判斷要不要交給 CompleteSignIn）</summary>
    public static bool IsCallback(string url) =>
        url.StartsWith("shiyin://auth", StringComparison.OrdinalIgnoreCase) || url.StartsWith("shiyin:auth", StringComparison.OrdinalIgnoreCase);

    static Dictionary<string, string> ParseQuery(string query) =>
        query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2).GroupBy(p => Uri.UnescapeDataString(p[0]))
            .ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' ')));

    /// <summary>登出（R49.5）：伺服器那邊撤銷這台電腦（送不出去也照樣清掉本機的），轉錄、整理改回本機的</summary>
    public async Task SignOut(CancellationToken cancel = default)
    {
        if (SavedUrl is { } url)
        {
            try { await Revoke(url, await AccessToken(cancel), cancel); }
            catch (EnterpriseException) { }
        }
        ForgetLogin();
        Glossary.Clear();
        RemoveLogos(null);
        settings.Remove(AccountKey);
        settings.Remove(CloudService.WorkspaceKey);
        lock (gate)
        {
            expiredMessage = null;
            cloudAccount = null;
        }
        // 用伺服器轉錄的改回用伺服器之前的本機引擎，沒記的回到預設（M§138.1：一律刪掉的話，選過 Breeze 的簡體使用者會變成 Qwen3-ASR）
        if (settings.TranscriptionEngine == "server") ServerUse.SetTranscription(settings, false);
        ServerUse.ForgetSummarizer(settings);
        Log.Info("enterprise server signed out");
        Changed?.Invoke();
        settings.NotifySummarizerChanged();
    }

    // MARK: 雲端的帳號（M§109.3）

    /// <summary>雲端的帳號、方案、用量（GET /api/v1/account）：只放記憶體；沒拿過、拿不到是 null（設定頁只顯示信箱）</summary>
    public CloudAccount? CloudAccount { get { lock (gate) return IsCloud ? cloudAccount : null; } }

    /// <summary>雲端才問（公司版沒有這個端點，app 不問）；force 是 false 時 30 秒內不重拿。拿不到保留上次的；內容變了才通知 Changed。回傳這次拿到的，沒拿、拿不到是 null</summary>
    public async Task<CloudAccount?> RefreshCloudAccount(bool force = false, CancellationToken cancel = default)
    {
        if (!IsCloud || !IsSignedIn) return null;
        int request;
        lock (gate)
        {
            if (!force && DateTime.UtcNow - cloudAccountFetched < TimeSpan.FromSeconds(30)) return null;
            cloudAccountFetched = DateTime.UtcNow;
            request = ++cloudAccountRequest;
        }
        try
        {
            var (status, body, _) = await Call(HttpMethod.Get, "api/v1/account", timeout: TimeSpan.FromSeconds(15), cancel: cancel, expireOnForbidden: false);
            if (status != 200 || !IsCloud || Services.CloudAccount.Parse(JsonNode.Parse(body)) is not { } parsed) return null;
            bool changed;
            lock (gate)
            {
                if (request != cloudAccountRequest) return parsed;
                changed = cloudAccount != parsed;
                cloudAccount = parsed;
            }
            if (changed) Changed?.Invoke();
            return parsed;
        }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException || IsMalformed(e)) { return null; }
    }

    /// <summary>換工作區（個人、團隊）：之後的請求算在那裡，重拿帳號資料</summary>
    public async Task SelectWorkspace(string id, CancellationToken cancel = default)
    {
        settings.Set(CloudService.WorkspaceKey, id);
        await RefreshCloudAccount(force: true, cancel);
    }

    /// <summary>撤銷這台電腦在伺服器上的登入（POST /api/v1/auth/logout）；送不出去不管</summary>
    async Task Revoke(Uri url, string token, CancellationToken cancel)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url, "api/v1/auth/logout"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            await Send(request, TimeSpan.FromSeconds(10), cancel);
        }
        catch (EnterpriseException) { }
    }

    void ForgetLogin()
    {
        lock (gate)
        {
            Interlocked.Increment(ref loginGeneration);
            secrets.Delete(CredentialAccount);
            accessToken = null;
            accessExpires = DateTime.MinValue;
        }
    }

    public void InvalidateAccess()
    {
        lock (gate)
        {
            accessToken = null;
            accessExpires = DateTime.MinValue;
        }
    }

    /// <summary>generation：被拒的是哪一次的登入（LoginGeneration）；已經換成新的登入時什麼都不做、回 false。比對和標記在同一把鎖裡</summary>
    bool MarkExpired(string? message, bool forget, int generation)
    {
        var fallback = Named(L.T("企業伺服器的登入已失效，請重新登入"), L.T("拾音雲端的登入已失效，請重新登入"));
        lock (gate)
        {
            if (generation != LoginGeneration) return false;
            if (forget) ForgetLogin();
            expiredMessage = message ?? fallback;
        }
        Log.Info("enterprise server login expired");
        Changed?.Invoke();
        settings.NotifySummarizerChanged();
        return true;
    }

    sealed record Tokens(string Access, int ExpiresIn, string Refresh, string Email, string Name);

    async Task<Tokens> TokenRequest(Uri baseUrl, JsonObject body, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUrl, "api/v1/auth/token"))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.AcceptLanguage.ParseAdd(Language);
        var (status, text, _) = await Send(request, TimeSpan.FromSeconds(20), cancel);
        if (status != 200) throw Failure(status, text, CloudTarget(baseUrl));
        // 型別不對、少了 token（同 Mac）：不是拾音的伺服器
        try
        {
            if (JsonNode.Parse(text) is JsonObject o && Str(o, "access_token") is { Length: > 0 } access && Str(o, "refresh_token") is { Length: > 0 } refresh)
                return new Tokens(access, o["expires_in"]?.GetValue<int>() ?? 3600, refresh,
                    o["user"]?["email"]?.GetValue<string>() ?? "", o["user"]?["name"]?.GetValue<string>() ?? "");
        }
        catch (Exception e) when (IsMalformed(e)) { }
        throw EnterpriseException.Of(EnterpriseFailure.NotShiyin, cloud: CloudTarget(baseUrl));
    }

    /// <summary>還有效的 access token；過期了用 refresh token 換（同時只換一次：refresh token 換過就作廢）</summary>
    public async Task<string> AccessToken(CancellationToken cancel = default)
    {
        if (DebugUnreachable) return "debug";
        if (!HasAccount || SavedUrl is null) throw EnterpriseException.Of(EnterpriseFailure.LoginExpired, cloud: IsCloud);
        lock (gate) if (accessToken is not null && accessExpires > DateTime.UtcNow) return accessToken;
        await refreshing.WaitAsync(cancel);
        try
        {
            string? refresh;
            int generation;
            Uri? url;
            lock (gate)
            {
                if (accessToken is not null && accessExpires > DateTime.UtcNow) return accessToken;
                generation = LoginGeneration;
                url = SavedUrl;   // 跟 refresh token 一起讀：等的時候可能換了伺服器
                try { refresh = secrets.Read(CredentialAccount); }
                catch (Exception e) when (e is not OperationCanceledException) { refresh = null; }
            }
            if (url is null) throw EnterpriseException.Of(EnterpriseFailure.LoginExpired, cloud: IsCloud);
            if (string.IsNullOrEmpty(refresh))
            {
                // 讀不到（沒有、系統拒絕）：要重新登入，但不刪認證管理員的項目
                if (MarkExpired(null, forget: false, generation)) throw EnterpriseException.Of(EnterpriseFailure.LoginExpired, cloud: IsCloud);
            }
            else try
            {
                // 代號也帶：更新前登入的那一筆伺服器還沒有，換 token 時補上
                var tokens = await TokenRequest(url, new JsonObject
                {
                    ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["appVersion"] = appVersion,
                    ["deviceKey"] = DeviceSeed is { } seed ? DeviceKey(url, seed) : null,
                }, cancel);
                // 換的這段時間重新登入、登出了：這是上一次登入的 token，不能蓋掉新的，下面重來
                var (current, wasExpired) = (false, false);
                lock (gate)
                    if (generation == LoginGeneration)
                    {
                        secrets.Save(CredentialAccount, tokens.Refresh);
                        accessToken = tokens.Access;
                        accessExpires = DateTime.UtcNow + TimeSpan.FromSeconds(tokens.ExpiresIn - 60);
                        (current, wasExpired) = (true, expiredMessage is not null);
                        expiredMessage = null;
                    }
                if (wasExpired) Changed?.Invoke();
                if (current) return tokens.Access;
            }
            catch (EnterpriseException) when (generation != LoginGeneration) { }   // 被拒的是上一次登入的，不能把新的登入當成失效
            catch (EnterpriseException e) when (e.Kind is EnterpriseFailure.LoginExpired or EnterpriseFailure.Forbidden)
            {
                // 伺服器說登入失效、帳號被停用：清掉這台的登入，等使用者重新登入（R49.4）；剛好登入完成了就用新的再來
                if (MarkExpired(e.Kind == EnterpriseFailure.Forbidden ? e.Message : null, forget: true, generation)) throw;
            }
        }
        finally { refreshing.Release(); }
        return await AccessToken(cancel);
    }

    // MARK: API

    /// <summary>
    /// 呼叫 API：帶 access token，401 時換一次 token 再送（R49.4）。回傳狀態碼、內容、回應的標頭。
    /// expireOnForbidden 是 false 時 403 不當成登入失效（分享的 403 是「公司關掉了分享」這類，M§99.2）。
    /// login（CallRaw）：這串動作開始時的 LoginGeneration；中途登出、換了帳號就丟 OperationCanceledException，
    /// 不會拿新帳號的 token 送舊帳號的東西
    /// </summary>
    public async Task<(int Status, string Body, HttpResponseHeaders Headers)> Call(HttpMethod method, string path, HttpContent? content = null,
        IReadOnlyDictionary<string, string>? headers = null, TimeSpan? timeout = null, CancellationToken cancel = default, bool expireOnForbidden = true)
    {
        var (status, body, responseHeaders) = await CallCore(method, path, content, headers, timeout, cancel, expireOnForbidden, null, ReadText, text => text);
        return (status, body, responseHeaders);
    }

    /// <summary>同 Call，內容是位元組、標頭攤平（分享的上傳、下載，M§99.2）</summary>
    public async Task<EnterpriseResponse> CallRaw(HttpMethod method, string path, HttpContent? content = null,
        IReadOnlyDictionary<string, string>? headers = null, TimeSpan? timeout = null, CancellationToken cancel = default, bool expireOnForbidden = true, int? login = null)
    {
        var (status, raw, _) = await CallCore(method, path, content, headers, timeout, cancel, expireOnForbidden, login, ReadRaw, r => Encoding.UTF8.GetString(r.Body));
        return new EnterpriseResponse(status, raw.Body, raw.Headers);
    }

    async Task<(int Status, T Body, HttpResponseHeaders Headers)> CallCore<T>(HttpMethod method, string path, HttpContent? content,
        IReadOnlyDictionary<string, string>? headers, TimeSpan? timeout, CancellationToken cancel, bool expireOnForbidden, int? login,
        Func<HttpRequestMessage, HttpResponseMessage, CancellationToken, Task<T>> read, Func<T, string> text)
    {
        if (SavedUrl is not { } url) throw EnterpriseException.Of(EnterpriseFailure.LoginExpired);
        // 中途換了伺服器（加入連結，M§36.2）：新伺服器的 token 不能送到舊的伺服器、舊伺服器的回應不能動到新的登入；
        // 當成工作不在了（轉錄在新的伺服器重建）
        bool Switched() => SavedUrl is not { } now || !SameServer(now, url);
        // 再送一次要同樣的內容：先讀成位元組（送出後 HttpRequestMessage 會連內容一起放掉）
        byte[]? payload = null;
        List<KeyValuePair<string, IEnumerable<string>>> contentHeaders = [];
        if (content is not null)
        {
            payload = await content.ReadAsByteArrayAsync(cancel);
            contentHeaders = [.. content.Headers];
        }
        var (refreshed, workspaceDropped, reloggedIn) = (false, false, false);
        while (true)
        {
            var generation = LoginGeneration;
            var token = await AccessToken(cancel);
            if (login is int started && started != LoginGeneration) throw new OperationCanceledException();
            if (Switched()) throw new EnterpriseException(EnterpriseFailure.Server, "", "not_found");
            using var request = new HttpRequestMessage(method, new Uri(url, path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.AcceptLanguage.ParseAdd(Language);
            // 拾音雲端：算在使用者選的工作區（M§109.2）
            var workspace = Workspace;
            if (workspace is not null) request.Headers.TryAddWithoutValidation("X-Shiyin-Workspace", workspace);
            foreach (var (name, value) in headers ?? new Dictionary<string, string>()) request.Headers.TryAddWithoutValidation(name, value);
            // 分塊上傳（錄音、分享的封包、雲端紀錄；Content-Type 是 application/offset+octet-stream）：送的時候看有沒有進度（R165，同 Mac）
            UploadContent? upload = null;
            if (payload is not null)
            {
                HttpContent body = content!.Headers.ContentType?.MediaType == UploadContent.MediaType
                    ? upload = new UploadContent(payload) : new ByteArrayContent(payload);
                foreach (var (name, values) in contentHeaders) body.Headers.TryAddWithoutValidation(name, values);
                request.Content = body;
            }
            var (status, reply, responseHeaders) = await Send(request, timeout ?? TimeSpan.FromSeconds(60), cancel, read, upload);
            if (login is int before && before != LoginGeneration) throw new OperationCanceledException();
            if (Switched()) throw new EnterpriseException(EnterpriseFailure.Server, "", "not_found");
            // 送出去之後重新登入了：被拒的是上一次登入的 token，不能把新的登入當成失效，用新的再送一次（同 Mac）
            if (status is 401 or 403 && generation != LoginGeneration && !reloggedIn) { reloggedIn = true; continue; }
            if (status == 401 && !refreshed) { refreshed = true; InvalidateAccess(); continue; }
            if (status == 401)
            {
                var failure = Failure(status, text(reply), IsCloud);
                if (failure.Kind == EnterpriseFailure.LoginExpired) MarkExpired(null, forget: true, generation);
                throw failure;
            }
            if (status == 403)
            {
                var failure = Failure(status, text(reply), IsCloud);
                // 不再是那個工作區的成員：改用帳號的預設，再送一次（M§109.2）
                if (failure.ServerKind == "workspace_forbidden" && workspace is not null && !workspaceDropped)
                {
                    workspaceDropped = true;
                    ForgetWorkspace();
                    continue;
                }
                if (expireOnForbidden)
                {
                    // 額度用完、密碼不對這類不是登入失效（D221）
                    if (failure.ExpiresLogin) MarkExpired(failure.Message, forget: true, generation);
                    throw failure;
                }
            }
            return (status, reply, responseHeaders);
        }
    }

    static async Task<string> ReadText(HttpRequestMessage request, HttpResponseMessage response, CancellationToken cancel) =>
        request.Method == HttpMethod.Head ? "" : await response.Content.ReadAsStringAsync(cancel);

    /// <summary>位元組和攤平的標頭：內容的標頭要在回應放掉之前讀</summary>
    static async Task<(byte[] Body, Dictionary<string, string> Headers)> ReadRaw(HttpRequestMessage request, HttpResponseMessage response, CancellationToken cancel)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in response.Headers) headers[name] = string.Join(", ", values);
        foreach (var (name, values) in response.Content.Headers) headers[name] = string.Join(", ", values);
        var body = request.Method == HttpMethod.Head ? [] : await response.Content.ReadAsByteArrayAsync(cancel);
        return (body, headers);
    }

    /// <summary>不帶 token 送出（用連結打開的分享：公開的連結不用登入，M§99.2）；錯誤同 Call 的連線錯誤</summary>
    public async Task<EnterpriseResponse> SendRaw(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancel = default)
    {
        request.Headers.AcceptLanguage.ParseAdd(Language);
        var (status, raw, _) = await Send(request, timeout, cancel, ReadRaw);
        return new EnterpriseResponse(status, raw.Body, raw.Headers);
    }

    /// <summary>送出請求；連不上、逾時、憑證不受信任換成 EnterpriseException；伺服器要轉址（3xx）是錯誤（D126）</summary>
    Task<(int, string, HttpResponseHeaders)> Send(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancel) => Send(request, timeout, cancel, ReadText);

    /// <summary>
    /// upload：分塊上傳的一塊（R165、M§36.2）。照 UploadStall 看進度，卡住就取消、丟「連不上」（轉錄照連不上等一下再試，
    /// 下一輪從伺服器收到的地方接著傳）；不用 timeout 的總時間（網路慢、一直有在送的不能被切斷）。
    /// 用牆上的時間算：電腦睡著醒來時上一塊的連線多半已經斷了，醒來就重送
    /// </summary>
    async Task<(int, T, HttpResponseHeaders)> Send<T>(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancel,
        Func<HttpRequestMessage, HttpResponseMessage, CancellationToken, Task<T>> read, UploadContent? upload = null)
    {
        using var limit = new CancellationTokenSource(upload is null ? timeout : Timeout.InfiniteTimeSpan);
        using var stalled = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, limit.Token, stalled.Token);
        using var watchdog = upload is null ? null : new Timer(_ =>
        {
            if (!upload.Stalled(UploadStall)) return;
            try { stalled.Cancel(); } catch (ObjectDisposedException) { }
        }, null, 250, 250);
        var target = request.RequestUri;
        try
        {
            using var response = await http.SendAsync(request, linked.Token);
            watchdog?.Change(Timeout.Infinite, Timeout.Infinite);   // 回應來了：之後讀內容不算卡住
            // 轉址：NoRedirectClient 會原樣交回 3xx；給錯 HttpClient、已經跟著轉了的（RequestUri 換了）也當成錯誤
            if ((int)response.StatusCode is >= 300 and < 400 || request.RequestUri != target) throw Redirected((int)response.StatusCode, CloudTarget(target));
            var body = await read(request, response, linked.Token);
            return ((int)response.StatusCode, body, response.Headers);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (stalled.IsCancellationRequested)
        {
            Log.Info($"enterprise upload stalled while {(upload!.SentAll ? "waiting for the response" : "sending")}, giving up this chunk");
            throw EnterpriseException.Of(EnterpriseFailure.Unreachable, L.T("逾時"), CloudTarget(target));
        }
        catch (OperationCanceledException) { throw EnterpriseException.Of(EnterpriseFailure.Unreachable, L.T("逾時"), CloudTarget(target)); }
        catch (HttpRequestException e) when (e.InnerException is System.Security.Authentication.AuthenticationException)
        {
            throw EnterpriseException.Of(EnterpriseFailure.Untrusted, cloud: CloudTarget(target));
        }
        catch (HttpRequestException e) { throw EnterpriseException.Of(EnterpriseFailure.Unreachable, e.HttpRequestError.ToString(), CloudTarget(target)); }
    }

    /// <summary>伺服器要轉到別的網址：不跟著轉（D126），不是暫時的問題（轉錄的工作算失敗）</summary>
    public static EnterpriseException Redirected(int status, bool? cloud = null) => new(EnterpriseFailure.Server, cloud ?? ServerNames.Cloud
        ? L.T("拾音雲端的連線被轉到別的網址：所在的網路可能攔截了連線，換一個網路再試。")
        : L.F("企業伺服器要求轉到別的網址（HTTP %lld），拾音不會跟著轉。請確認網址，或請公司的管理者檢查伺服器的設定。", (long)status), "redirect");

    /// <summary>
    /// 伺服器的錯誤 {"error": {"kind", "message"}}（M§36.2）；kind、message 不是字串就當成沒有。
    /// 登入失效、帳號被停用只認伺服器自己說的（帶 kind，D299）：沒有 kind 的 401、403 是路上回的（防火牆、代理、Cloudflare 的驗證頁），
    /// 當成暫時連不上，登入留著。403 也不一律是登入失效（M§109.2、D221）：quota_exceeded 是額度用完；workspace_forbidden、
    /// password_required、wrong_password、view_only 是一般的錯誤
    /// </summary>
    public static EnterpriseException Failure(int status, string body, bool? cloud = null)
    {
        string? kind = null, message = null;
        JsonObject? error = null;
        try
        {
            error = (JsonNode.Parse(body) as JsonObject)?["error"] as JsonObject;
            kind = error?["kind"] is JsonValue kv && kv.TryGetValue<string>(out var k) ? k : null;
            message = error?["message"] is JsonValue mv && mv.TryGetValue<string>(out var m) ? m : null;
        }
        catch (Exception e) when (IsMalformed(e)) { }
        // 拾音雲端：伺服器帶 kind 的訊息照用（伺服器那邊也是中性的說法）；沒有 kind 的（經過的代理、Cloudflare 回的）用中性的說法（R164）
        var isCloud = cloud ?? ServerNames.Cloud;
        if (isCloud && kind is null) message = null;
        message ??= isCloud ? ServerNames.CloudFallback(status) : L.F("企業伺服器回傳錯誤（HTTP %lld）", status);
        if (kind is null)
            return new EnterpriseException(EnterpriseFailure.Server, message, status is >= 500 or 401 or 403 ? "server_error" : "bad_request");
        if (status == 401 || kind == "unauthorized") return EnterpriseException.Of(EnterpriseFailure.LoginExpired, cloud: cloud);
        if (kind == "quota_exceeded")
        {
            var quota = CloudQuota.Parse(error);
            return new EnterpriseException(EnterpriseFailure.QuotaExceeded, quota.Text, kind) { Quota = quota };
        }
        // 不是登入失效的 403（D221）：照種類處理。共用資料夾（M§126.1）：不是成員、不是建立的人
        if (status == 403 && kind is "workspace_forbidden" or "password_required" or "wrong_password" or "view_only" or "not_member" or "not_owner")
            return new EnterpriseException(EnterpriseFailure.Server, message, kind);
        if (status == 403 || kind == "forbidden") return new EnterpriseException(EnterpriseFailure.Forbidden, message, kind);
        return new EnterpriseException(EnterpriseFailure.Server, message, kind);
    }

    // MARK: DEBUG

    /// <summary>控制通道的 enterprise login：伺服器開發用的登入（不經過瀏覽器），走一樣的 CompleteSignIn</summary>
    public async Task DebugDevSignIn(string text, string email, CancellationToken cancel = default)
    {
        var attempt = await BeginSignIn(text, cancel);
        using (var form = new HttpRequestMessage(HttpMethod.Get, attempt.LoginUrl)) await Send(form, TimeSpan.FromSeconds(15), cancel);
        var challenge = ParseQuery(attempt.LoginUrl.Query)["code_challenge"];
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(attempt.Base, "login/dev"))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = email, ["state"] = attempt.State, ["challenge"] = challenge }),
        };
        var (_, html, _) = await Send(request, TimeSpan.FromSeconds(15), cancel);
        var match = Regex.Match(html, "window\\.location\\.replace\\((\"[^\"]+\")\\)");
        if (!match.Success) throw EnterpriseException.Of(EnterpriseFailure.NotShiyin);
        var callback = JsonSerializer.Deserialize<string>(match.Groups[1].Value)!;
        await CompleteSignIn(new Uri(callback), cancel);
    }
}
