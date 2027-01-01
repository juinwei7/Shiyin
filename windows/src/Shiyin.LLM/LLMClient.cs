using System.Globalization;
using System.Runtime.InteropServices;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;

namespace Shiyin.LLM;

/// <summary>Enterprise：公司的企業伺服器（R51、M§36.3），選單一直有（D124），模型由公司的後台設定</summary>
public enum LLMProvider { Claude, Codex, Antigravity, Grok, Anthropic, OpenAI, Gemini, OpenAICompatible, Enterprise, None }

public static class LLMProviders
{
    public static readonly LLMProvider[] All = Enum.GetValues<LLMProvider>();

    /// <summary>存在設定裡的代號（跟 Mac 的 rawValue 相同）</summary>
    public static string Code(this LLMProvider p) => p switch
    {
        LLMProvider.Claude => "claude",
        LLMProvider.Codex => "codex",
        LLMProvider.Antigravity => "antigravity",
        LLMProvider.Grok => "grok",
        LLMProvider.Anthropic => "anthropic",
        LLMProvider.OpenAI => "openai",
        LLMProvider.Gemini => "gemini",
        LLMProvider.OpenAICompatible => "openaiCompatible",
        LLMProvider.Enterprise => "enterprise",
        _ => "none",
    };

    public static LLMProvider? Parse(string? code) => All.Cast<LLMProvider?>().FirstOrDefault(p => p!.Value.Code() == code);

    public static string Label(this LLMProvider p) => p switch
    {
        LLMProvider.Claude => L.T("Claude（claude CLI）"),
        LLMProvider.Codex => L.T("Codex（codex CLI）"),
        LLMProvider.Antigravity => L.T("Antigravity（agy CLI）"),
        LLMProvider.Grok => L.T("Grok（grok CLI）"),
        LLMProvider.Anthropic => "Anthropic API",
        LLMProvider.OpenAI => "OpenAI API",
        LLMProvider.Gemini => "Gemini API",
        LLMProvider.OpenAICompatible => L.T("OpenAI 相容 API"),
        // 登入的是拾音雲端時另一個名字（R136.9）
        LLMProvider.Enterprise => ServerNames.Named(L.T("公司"), L.T("拾音雲端")),
        _ => L.T("不整理"),
    };

    /// <summary>「由 xx 整理」用的名稱</summary>
    public static string ShortLabel(this LLMProvider p) => p switch
    {
        LLMProvider.Claude => "Claude",
        LLMProvider.Codex => "Codex",
        LLMProvider.Antigravity => "Antigravity",
        LLMProvider.Grok => "Grok",
        LLMProvider.OpenAICompatible or LLMProvider.None => p.Label(),
        LLMProvider.Enterprise => ServerNames.Named(L.T("公司的模型"), L.T("拾音雲端")),
        _ => p.Label(),
    };

    /// <summary>使用者自己安裝、登入的命令列工具（claude、codex、agy、grok）的執行檔名稱；API、公司、不整理是 null（同 Mac 的 cliName）</summary>
    public static string? CliName(this LLMProvider p) => p switch
    {
        LLMProvider.Claude => "claude",
        LLMProvider.Codex => "codex",
        LLMProvider.Antigravity => "agy",
        LLMProvider.Grok => "grok",
        _ => null,
    };
    public static bool IsCli(this LLMProvider p) => p.CliName() is not null;
    /// <summary>CLI 的產品名稱：登入按鈕、說明用（「登入 Claude Code」）</summary>
    public static string CliProductName(this LLMProvider p) => p == LLMProvider.Claude ? "Claude Code" : p.ShortLabel();

    public static bool UsesApiKey(this LLMProvider p) => p is LLMProvider.Anthropic or LLMProvider.OpenAI or LLMProvider.Gemini or LLMProvider.OpenAICompatible;
    /// <summary>「取得 API key」的網頁（R35.3）；OpenAI 相容 API 各家不同，沒有</summary>
    public static string? ApiKeyUrl(this LLMProvider p) => p switch
    {
        LLMProvider.Anthropic => "https://console.anthropic.com/settings/keys",
        LLMProvider.OpenAI => "https://platform.openai.com/api-keys",
        LLMProvider.Gemini => "https://aistudio.google.com/apikey",
        _ => null,
    };
    /// <summary>OpenAI 相容 API 的 key 可以不填：本機的 Ollama、LM Studio 不需要（M§19.3）</summary>
    public static bool KeyOptional(this LLMProvider p) => p == LLMProvider.OpenAICompatible;
    /// <summary>認證管理員裡的帳號名稱（Mac 是鑰匙圈的 account）</summary>
    public static string KeyAccount(this LLMProvider p) => p.Code();
    /// <summary>模型設定的鍵；API 的預設模型</summary>
    public static string ModelKey(this LLMProvider p) => p.Code() + "Model";

    public static string DefaultModel(this LLMProvider p) => p switch
    {
        LLMProvider.Anthropic => "claude-sonnet-5-5",
        LLMProvider.OpenAI => "gpt-5",
        LLMProvider.Gemini => "gemini-3.8-flash",
        _ => "",
    };

    /// <summary>結果格式不對時附加的說明：OpenAI 相容 API 的模型不一定支援 JSON 輸出</summary>
    public static string BadOutputHint(this LLMProvider p) =>
        p is LLMProvider.OpenAICompatible or LLMProvider.Enterprise ? " " + L.T("這個模型可能不支援 JSON 輸出，可以換一個模型試試。") : "";
}

/// <summary>Rejected：key 錯誤或沒權限（401、403、代號是 API_KEY_INVALID）；Limited：429、402、CLI 的額度用完；
/// Unreachable：連不到；NotConfigured：OpenAI 相容 API 沒填網址或模型、設定為不整理（M§34.4）</summary>
/// BadAnswer：提問的回答格式不對（M§21.8），不說「會議紀錄」
/// <summary>Quota：拾音雲端這個月的整理次數用完（R136.7、M§109.4）：會議頁給「升級方案…」，不是設定問題</summary>
public enum LLMErrorKind { NotInstalled, NotLoggedIn, MissingKey, Rejected, Limited, Unreachable, NotConfigured, Failed, BadOutput, BadAnswer, Quota }

/// <summary>「其他」的失敗是哪一種（M§61.1、R86）：只看 HTTP 狀態碼、CLI 的結束代碼，不看錯誤的文字；<see cref="FailureCauses.Key"/> 是統計的鍵（同 Mac）</summary>
public enum FailureCause
{
    Http400, Http404, Http413, Http500, Http502, Http503, Http504, Http529, HttpOther,
    Incomplete,
    CliExit1, CliExit2, CliExit127, CliSignal, CliExitOther, CliNoOutput, CliError,
    Unknown,
}

public static class FailureCauses
{
    /// <summary>統計、error_kind 用的鍵：http404、cliExit1…（Mac 的 rawValue）</summary>
    public static string Key(this FailureCause cause) { var name = cause.ToString(); return char.ToLowerInvariant(name[0]) + name[1..]; }

    public static FailureCause Http(int status) => status switch
    {
        400 => FailureCause.Http400,
        404 => FailureCause.Http404,
        413 => FailureCause.Http413,
        500 => FailureCause.Http500,
        502 => FailureCause.Http502,
        503 => FailureCause.Http503,
        504 => FailureCause.Http504,
        529 => FailureCause.Http529,
        _ => FailureCause.HttpOther,
    };

    /// <summary>CLI 結束了但沒有結果：0 是沒有輸出；被系統結束（Windows 的 NTSTATUS 是負數，Mac、Linux 是 128 以上）是 CliSignal</summary>
    public static FailureCause Cli(ProcessResult result) => result.ExitCode switch
    {
        < 0 or > 128 => FailureCause.CliSignal,
        0 => FailureCause.CliNoOutput,
        1 => FailureCause.CliExit1,
        2 => FailureCause.CliExit2,
        127 => FailureCause.CliExit127,
        _ => FailureCause.CliExitOther,
    };
}

/// <summary>整理工具的錯誤（M§19、§21.9）：訊息給使用者看；log 只寫 <see cref="LogSummary"/>，不寫內容（R18.8）</summary>
public sealed class LLMException(LLMErrorKind kind, string detail, FailureCause cause = FailureCause.Unknown) : Exception(Describe(kind, detail)), ILogSummary
{
    public LLMErrorKind Kind { get; } = kind;
    public string Detail { get; } = detail;
    /// <summary>Failed 的種類（R86）：統計、回報問題用，不含任何文字</summary>
    public FailureCause Cause { get; } = cause;
    /// <summary>企業伺服器、拾音雲端自己的錯誤的 error.kind（workspace_forbidden 時換工作區再送，M§109.2）；其他是 null</summary>
    public string? ServerKind { get; init; }

    static string Describe(LLMErrorKind kind, string detail) => kind switch
    {
        // 只有 Claude 桌面版：說明要另外裝 Claude Code（R56.3）
        LLMErrorKind.NotInstalled when detail == "claude" && DesktopApps.HasClaude() =>
            L.T("這台電腦找不到 Claude Code（命令列版）。Claude 桌面版不能直接用，請到設定 → 整理工具照說明安裝 Claude Code；或改用 API（填 API key）、選「不整理」"),
        // 一般使用者不知道什麼是指令：說清楚是給已經在用 Claude Code（Codex、Antigravity、Grok）的人，沒有的話改用 API（R35.4）
        LLMErrorKind.NotInstalled => detail switch
        {
            "codex" => L.T("這台電腦找不到 codex。沒有在用 Codex 的話，請到設定 → 整理工具改用 API（填 API key）或選「不整理」"),
            "agy" => L.T("這台電腦找不到 agy。沒有在用 Antigravity 的話，請到設定 → 整理工具改用 API（填 API key）或選「不整理」"),
            "grok" => L.T("這台電腦找不到 grok。沒有在用 Grok 的話，請到設定 → 整理工具改用 API（填 API key）或選「不整理」"),
            _ => L.T("這台電腦找不到 claude。沒有在用 Claude Code 的話，請到設定 → 整理工具改用 API（填 API key）或選「不整理」"),
        },
        // 用桌面版附的 codex：到那個 app 登入（R55.3）
        LLMErrorKind.NotLoggedIn when detail == "codex" && DesktopApps.CodexAppName() is { } app =>
            L.F("Codex 還沒登入或登入已過期，請打開 %@ 重新登入後再試一次。", app),
        LLMErrorKind.NotLoggedIn => detail switch
        {
            "codex" => L.T("Codex 還沒登入或登入已過期，請重新登入後再試一次（終端機指令：codex login）。"),
            "agy" => L.T("Antigravity 還沒登入或登入已過期，請重新登入後再試一次（終端機指令：agy）。"),
            "grok" => L.T("Grok 還沒登入或登入已過期，請重新登入後再試一次（終端機指令：grok login）。"),
            _ => L.T("Claude Code 還沒登入或登入已過期，請重新登入後再試一次（終端機指令：claude auth login）。"),
        },
        LLMErrorKind.MissingKey => L.F("還沒有填 %@ 的 API key，請到設定 → 整理工具填寫", detail),
        LLMErrorKind.BadOutput => L.F("回傳的會議紀錄格式不正確：%@", detail),
        LLMErrorKind.BadAnswer => L.F("回傳的回答格式不正確：%@", detail),
        _ => detail,
    };

    public static LLMException NotInstalled(string name) => new(LLMErrorKind.NotInstalled, name);
    public static LLMException NotLoggedIn(string name) => new(LLMErrorKind.NotLoggedIn, name);
    public static LLMException MissingKey(string name) => new(LLMErrorKind.MissingKey, name);
    public static LLMException Failed(string detail, FailureCause cause = FailureCause.Unknown) => new(LLMErrorKind.Failed, detail, cause);
    public static LLMException Rejected(string detail) => new(LLMErrorKind.Rejected, detail);
    public static LLMException Limited(string detail) => new(LLMErrorKind.Limited, detail);
    public static LLMException Quota(string detail) => new(LLMErrorKind.Quota, detail);
    public static LLMException Unreachable(string detail) => new(LLMErrorKind.Unreachable, detail);
    public static LLMException NotConfigured(string detail) => new(LLMErrorKind.NotConfigured, detail);

    /// <summary>設定問題（R46.1）：重試也不會好，要改設定或登入</summary>
    public bool IsSetupProblem => Kind is LLMErrorKind.NotInstalled or LLMErrorKind.NotLoggedIn or LLMErrorKind.MissingKey
        or LLMErrorKind.Rejected or LLMErrorKind.NotConfigured;

    /// <summary>工作紀錄的 error_kind（LogSummary）是不是設定問題（M§34.4）</summary>
    public static bool IsSetupProblemKind(string? errorKind) =>
        errorKind is not null && new[] { "LLMError.notInstalled", "LLMError.notLoggedIn", "LLMError.missingKey", "LLMError.rejected", "LLMError.notConfigured" }
            .Any(errorKind.StartsWith);

    /// <summary>工作紀錄的 error_kind 是不是「這個 CLI 沒登入」（M§149.4）：失敗橫幅的「重新登入」、暫停時的登入按鈕</summary>
    public static bool NeedsLogin(string? errorKind, LLMProvider provider) =>
        provider.CliName() is { } name && errorKind == NotLoggedIn(name).LogSummary;

    /// <summary>額度用完（R62.2、R180.3、M§40.2）：哪個工具、怎麼辦；下一行是幾點恢復，工具沒給時間就附它自己的訊息</summary>
    internal static LLMException CliLimited(LLMProvider provider, DateTimeOffset? resetsAt, string message)
    {
        var advice = provider switch
        {
            LLMProvider.Codex => L.T("Codex 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Claude Code 或 API。"),
            LLMProvider.Antigravity => L.T("Antigravity 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Gemini API 或其他整理工具。"),
            LLMProvider.Grok => L.T("Grok 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 API 或其他整理工具。"),
            _ => L.T("Claude Code 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Codex 或 API。"),
        };
        return Limited(Lines(advice, (resetsAt is { } date ? ResetText(date, DateTimeOffset.Now) : null) ?? ToolMessage(provider, message)));
    }

    /// <summary>模型不能用（R180.4）：設定問題。model 空的是不知道工具預設用哪一個；chosen 是使用者在設定裡填的</summary>
    internal static LLMException ModelUnavailable(LLMProvider provider, string model, bool chosen, string message)
    {
        var name = provider.CliProductName();
        var advice = chosen ? L.F("%@ 現在不能用模型 %@。請到設定 → 整理工具換一個模型，或留空用預設。", name, model)
            : model.Length == 0 ? L.F("%@ 預設的模型現在不能用。請到設定 → 整理工具的「模型」選一個能用的。", name)
            : L.F("%@ 預設的模型 %@ 現在不能用。請到設定 → 整理工具的「模型」選一個能用的。", name, model);
        return NotConfigured(Lines(advice, ToolMessage(provider, message)));
    }

    /// <summary>自動再試過還是沒有結果，代號也說不出原因（R180.2）</summary>
    internal static LLMException CliGaveUp(LLMProvider provider, CliAttemptException failure) =>
        Failed(Lines(L.F("%@ 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。", provider.CliProductName()),
            ToolMessage(provider, failure.ToolMessage), failure.Note), failure.Cause);

    static string Lines(params string?[] parts) => string.Join("\n", parts.OfType<string>());

    /// <summary>說明的第一段：原因和怎麼辦，不含後面附的工具訊息、恢復時間。後面還要再接一句話時（引導、設定頁）用這個</summary>
    public static string Reason(string message) => message.Split('\n')[0];

    /// <summary>「Codex 的訊息：…」：工具自己的訊息併成一行，最多 300 字</summary>
    static string? ToolMessage(LLMProvider provider, string message)
    {
        var text = string.Join(" ", message.Split('\n', '\r').Select(l => l.Trim()).Where(l => l.Length > 0));
        if (text.Length == 0) return null;
        // 不切在一個字（代理對）的中間
        if (text.Length > 300) text = text[..(char.IsHighSurrogate(text[299]) ? 299 : 300)] + "…";
        return L.F("%@ 的訊息：%@", provider.CliProductName(), text);
    }

    /// <summary>「預計 12月30日 21:00 恢復。」：這台電腦的時區，今天的只寫幾點；已經過了的時間不寫（同 Mac 的 resetText）</summary>
    internal static string? ResetText(DateTimeOffset date, DateTimeOffset now)
    {
        if (date <= now) return null;
        var (local, today) = (date.ToLocalTime(), now.ToLocalTime().Date);
        var format = local.Date == today ? "HH:mm" : L.English ? "MMM d 'at' HH:mm" : "M'月'd'日' HH:mm";   // l10n-skip
        return L.F("預計 %@ 恢復。", local.ToString(format, CultureInfo.InvariantCulture));
    }

    /// <summary>1970 年起的秒數；0、不合理的是 null</summary>
    internal static DateTimeOffset? UnixTime(double seconds) => seconds is > 0 and < 253402300800 ? DateTimeOffset.FromUnixTimeSeconds((long)seconds) : null;

    public static LLMException BadOutput(string detail) => new(LLMErrorKind.BadOutput, detail);
    public static LLMException BadAnswer(string detail) => new(LLMErrorKind.BadAnswer, detail);

    /// <summary>寫進 log 的錯誤摘要：只有種類，不含訊息（整理工具回傳的錯誤訊息可能帶有逐字稿）</summary>
    public string LogSummary => Kind switch
    {
        LLMErrorKind.NotInstalled => $"LLMError.notInstalled({Detail})",
        LLMErrorKind.NotLoggedIn => $"LLMError.notLoggedIn({Detail})",
        LLMErrorKind.MissingKey => $"LLMError.missingKey({Detail})",
        LLMErrorKind.Rejected => "LLMError.rejected",
        LLMErrorKind.Limited => "LLMError.limited",
        LLMErrorKind.Quota => "LLMError.quota",
        LLMErrorKind.Unreachable => "LLMError.unreachable",
        LLMErrorKind.NotConfigured => "LLMError.notConfigured",
        LLMErrorKind.Failed => Cause == FailureCause.Unknown ? "LLMError.failed" : $"LLMError.failed.{Cause.Key()}",
        LLMErrorKind.BadAnswer => "LLMError.badAnswer",
        _ => "LLMError.badOutput",
    };
}

public static class ErrorSummary
{
    /// <summary>任何錯誤的摘要（design-windows §12.7、R54.4）：整理工具、轉錄的錯誤寫種類，Windows 系統元件的錯誤加上 HRESULT，其他寫型別名稱</summary>
    public static string LogSummary(this Exception e) => e switch
    {
        ILogSummary known => known.LogSummary,
        ExternalException system => $"{e.GetType().Name} 0x{system.HResult:X8}",
        _ => e.GetType().Name,
    };
}

/// <summary>API key 存放（Windows 是認證管理員，design-windows §12.5）</summary>
public interface IKeyStore
{
    /// <summary>讀 key；沒有回傳 null。讀不到（系統拒絕）丟例外</summary>
    string? Read(string account);
    bool Exists(string account);
}

/// <summary>企業伺服器的登入（M§36.3）：Services 的 EnterpriseServer 實作，整理工具用它拿 access token</summary>
public interface IEnterpriseAccess
{
    /// <summary>伺服器的網址；沒有登入過是 null</summary>
    string? BaseUrl { get; }
    /// <summary>登入了、伺服器有提供整理</summary>
    bool LlmReady { get; }
    /// <summary>還有效的 access token；登入失效時丟 <see cref="LLMException"/>（NotConfigured）</summary>
    Task<string> AccessToken(CancellationToken cancel);
    /// <summary>伺服器說 access token 不能用了：下次用 refresh token 換新的</summary>
    void InvalidateAccess();
    /// <summary>伺服器給的訊息用 app 的介面語言（Accept-Language）</summary>
    string Language { get; }
    /// <summary>企業伺服器專用的 HttpClient：不跟著轉址（M§36.2、D126）</summary>
    HttpClient Http { get; }
    /// <summary>拾音雲端：算在哪個工作區（請求帶 X-Shiyin-Workspace，M§109.2）；公司的伺服器、沒選過是 null</summary>
    string? Workspace { get; }
    /// <summary>登入的是拾音雲端（錯誤訊息裡的名字照這個寫，R136.9）</summary>
    bool IsCloud { get; }
    /// <summary>伺服器說不是那個工作區的成員（workspace_forbidden）：清掉選的工作區，改用帳號的預設</summary>
    void ForgetWorkspace();
    /// <summary>伺服器的 info 說支援提問邊產生邊顯示（R161.9、M§36.2）；舊的伺服器、測試用的假帳號是 false</summary>
    bool StreamsLlm => false;
}

/// <summary>找外部程式（claude、codex、agy、grok），找不到回傳 null（design-windows §10）</summary>
public interface IToolLocator
{
    ToolCommand? Find(string name);
}

/// <summary>要執行的程式：真正的執行檔，加上要放在最前面的參數（例如用 node 執行 js 時是 js 的路徑）。
/// DesktopApp、AppUserModelId：桌面版附的 codex 時是那個 app 的名稱和啟動用的 id（R55，M§37）</summary>
public sealed record ToolCommand(string Executable, IReadOnlyList<string> PrefixArguments, IReadOnlyDictionary<string, string>? Environment = null,
    string? DesktopApp = null, string? AppUserModelId = null);

/// <summary>一種整理工具的呼叫方式（M§19.1、D22）</summary>
public interface ILLMBackend
{
    /// <summary>回傳符合 format.Schema 的 JSON</summary>
    Task<string> GenerateJson(string system, string prompt, OutputFormat format, CancellationToken cancel);

    /// <summary>同 GenerateJson，回答邊產生邊顯示（M§136.1）：onPartial 收到「到目前為止的 JSON 原文」（整段），哪個執行緒都可能。
    /// 預設直接呼叫 GenerateJson、不會有 onPartial（Codex、Antigravity、Grok、Gemini；企業伺服器在伺服器支援時才串流，R161.9）</summary>
    Task<string> StreamJson(string system, string prompt, OutputFormat format, Action<string> onPartial, CancellationToken cancel) =>
        GenerateJson(system, prompt, format, cancel);

    /// <summary>可用的模型，給設定頁選；不支援或失敗回空陣列</summary>
    Task<List<string>> ListModels(CancellationToken cancel);

    /// <summary>同 ListModels，帶名稱和建議：Claude Code、Codex（R179）、Grok 有，其他的名稱就是代號</summary>
    async Task<List<LLMModelChoice>> ListChoices(CancellationToken cancel) =>
        [.. (await ListModels(cancel)).Select(id => new LLMModelChoice(id, id))];
}

/// <summary>設定頁「選擇」的一個模型（同 Mac 的 LLMModelChoice）：Id 是送給整理工具的代號，Name 是顯示的名稱（沒有另外的名稱就同 Id）</summary>
public sealed record LLMModelChoice(string Id, string Name, bool Recommended = false);

/// <summary>
/// 這次請求是哪一場會議的哪一種工作（R136.11、M§109.7；同 Mac 的 LLMUse）：送到拾音雲端、公司的伺服器時帶在標頭
/// （X-Shiyin-Meeting、X-Shiyin-Purpose），雲端的整理次數一場會議一個月只算一次。只有這台的會議編號和種類，沒有內容。
/// Purpose：summarize、draft、revise、review、people、correct、names、cleanup、ask、test
/// </summary>
public sealed record LLMUse(long? Meeting, string Purpose)
{
    static readonly AsyncLocal<LLMUse?> current = new();

    public static LLMUse? Current => current.Value;

    /// <summary>使用者在等這次的結果（提問、測試整理工具，M§136.2，同 Mac 的 userWaiting）：整理工具能加快的就加快，
    /// 每種整理工具自己決定怎麼做，不在呼叫的地方寫任何模型、整理工具專屬的參數</summary>
    public bool UserWaiting => Purpose is "ask" or "test";

    /// <summary>從這裡到 Dispose 之間（包含 await 下去的呼叫）送出的請求都帶這個</summary>
    public static IDisposable Begin(long? meeting, string purpose)
    {
        var previous = current.Value;
        current.Value = new LLMUse(meeting, purpose);
        return new Scope(previous);
    }

    /// <summary>加在其他標頭（工作區）後面</summary>
    public static IReadOnlyDictionary<string, string> Headers(IReadOnlyDictionary<string, string>? others)
    {
        var headers = others is null ? new Dictionary<string, string>() : new Dictionary<string, string>(others);
        if (Current is not { } use) return headers;
        headers["X-Shiyin-Purpose"] = use.Purpose;
        if (use.Meeting is { } meeting) headers["X-Shiyin-Meeting"] = meeting.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return headers;
    }

    sealed class Scope(LLMUse? previous) : IDisposable
    {
        public void Dispose() => current.Value = previous;
    }
}

/// <summary>整理工具的入口（M§8.4、§19）：輸出一律用 JSON schema 限制</summary>
public sealed class LLMClient(IKeyStore keys, IToolLocator tools, ProcessRunner runner, HttpClient http)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(20);

    /// <summary>API 的網址改到別的地方（DEBUG 的 llmurl：假伺服器，M§19.5）</summary>
    public Dictionary<LLMProvider, string> BaseUrlOverrides { get; } = [];

    /// <summary>OpenAI 相容 API 的網址（設定裡的 openaiCompatibleBaseURL）</summary>
    public Func<string> CompatibleBaseUrl { get; set; } = () => "";

    /// <summary>企業伺服器（M§36.3）；沒有就是 null</summary>
    public IEnterpriseAccess? Enterprise { get; set; }

    /// <summary>agy 存對話的資料夾（M§95.4）：跑完刪掉這次的對話；測試換成暫存資料夾</summary>
    public string AgyDataDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity-cli");

    internal IKeyStore Keys => keys;
    internal IToolLocator Tools => tools;
    internal ProcessRunner Runner => runner;
    internal HttpClient Http => http;

    /// <summary>CLI 登入了沒有；看不出來是 null</summary>
    internal Task<CliLoginStatus?> LoginStatus(LLMProvider provider, CancellationToken cancel) => CliLoginStatus.Check(provider, tools, runner, http, cancel);

    internal string Base(LLMProvider provider, string standard) => BaseUrlOverrides.TryGetValue(provider, out var url) ? url : standard;

    public ILLMBackend? Backend(LLMProvider provider, string model) => provider switch
    {
        LLMProvider.Claude => new ClaudeCli(this, model),
        LLMProvider.Codex => new CodexCli(this, model),
        LLMProvider.Antigravity => new AgyCli(this, model),
        LLMProvider.Grok => new GrokCli(this, model),
        LLMProvider.Anthropic => new AnthropicApi(this, model.Length == 0 ? provider.DefaultModel() : model),
        LLMProvider.OpenAI => new OpenAIApi(this, model.Length == 0 ? provider.DefaultModel() : model),
        LLMProvider.Gemini => new GeminiApi(this, model.Length == 0 ? provider.DefaultModel() : model),
        LLMProvider.OpenAICompatible => new OpenAICompatibleApi(this, model, Base(provider, CompatibleBaseUrl())),
        LLMProvider.Enterprise => new EnterpriseApi(this, model),
        _ => null,
    };

    public Task<string> GenerateJson(LLMProvider provider, string model, string system, string prompt, OutputFormat format, CancellationToken cancel)
    {
        var backend = Backend(provider, model) ?? throw LLMException.Failed(L.T("整理工具設定為「不整理」"));
        return backend.GenerateJson(system, prompt, format, cancel);
    }

    /// <summary>同 GenerateJson，回答邊產生邊顯示（M§136.1）；不支援的整理工具不會呼叫 onPartial</summary>
    public Task<string> StreamJson(LLMProvider provider, string model, string system, string prompt, OutputFormat format, Action<string> onPartial,
                                   CancellationToken cancel)
    {
        var backend = Backend(provider, model) ?? throw LLMException.Failed(L.T("整理工具設定為「不整理」"));
        return backend.StreamJson(system, prompt, format, onPartial, cancel);
    }

    public async Task<MeetingNotes> Generate(LLMProvider provider, string model, string system, string prompt, CancellationToken cancel)
    {
        var json = await GenerateJson(provider, model, system, prompt, OutputFormat.MeetingNotes, cancel);
        return MeetingNotes.Decode(json) ?? throw LLMException.BadOutput("JSON" + provider.BadOutputHint());
    }

    public Task<List<string>> ListModels(LLMProvider provider, CancellationToken cancel) =>
        Backend(provider, "")?.ListModels(cancel) ?? Task.FromResult(new List<string>());

    /// <summary>同 ListModels，帶名稱和建議（R179）</summary>
    public Task<List<LLMModelChoice>> ListModelChoices(LLMProvider provider, CancellationToken cancel) =>
        Backend(provider, "")?.ListChoices(cancel) ?? Task.FromResult(new List<LLMModelChoice>());

    /// <summary>公司在後台設定的模型（R51.1）；取不到是 null</summary>
    public Task<List<EnterpriseModel>?> EnterpriseModels(CancellationToken cancel) => new EnterpriseApi(this, "").Models(cancel);
}

/// <summary>
/// 回答邊產生邊顯示的節流（M§136.1，同 Mac 的 LLMStreamThrottle）：整理工具在背景交來「到目前為止的 JSON 原文」，
/// 這裡只記最新的一份，最多每 0.15 秒交給 handler 一次（拿到的一定是最新的整段；handler 在執行緒池上跑，一次只有一個）；Close 之後不再交出去
/// </summary>
public sealed class StreamThrottle(Action<string> handler)
{
    public static TimeSpan Interval { get; set; } = TimeSpan.FromMilliseconds(150);
    readonly Lock gate = new();
    string? latest;
    // version：Update 的次數；交出去的是哪一次。scheduled 在 handler 跑完才放掉：同一時間只有一個 handler、照順序
    long version, delivered;
    bool scheduled, closed;
    long lastFlush;

    /// <summary>哪個執行緒都可以呼叫</summary>
    public void Update(string text)
    {
        TimeSpan delay;
        lock (gate)
        {
            if (closed) return;
            latest = text;
            version++;
            if (scheduled) return;
            scheduled = true;
            delay = Wait();
        }
        Schedule(delay);
    }

    /// <summary>距離上一次交出去不到 Interval 時等到 Interval（在 gate 裡呼叫）</summary>
    TimeSpan Wait()
    {
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(lastFlush);
        return lastFlush == 0 || elapsed >= Interval ? TimeSpan.Zero : Interval - elapsed;
    }

    void Schedule(TimeSpan delay) => _ = Task.Delay(delay).ContinueWith(_ => Flush(), TaskScheduler.Default);

    void Flush()
    {
        string? text;
        long sending;
        lock (gate)
        {
            lastFlush = System.Diagnostics.Stopwatch.GetTimestamp();
            text = closed ? null : latest;
            sending = version;
        }
        if (text is not null) handler(text);
        TimeSpan? next = null;
        lock (gate)
        {
            delivered = sending;
            // 交出去的時候又來了新的：handler 跑完才排下一次（不會兩個 handler 同時跑、舊的蓋掉新的）
            if (!closed && version != delivered) next = Wait();
            else scheduled = false;
        }
        if (next is { } wait) Schedule(wait);
    }

    public void Close()
    {
        lock (gate) closed = true;
    }
}
