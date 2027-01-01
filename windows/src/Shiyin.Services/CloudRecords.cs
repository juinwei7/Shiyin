using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>
/// 雲端紀錄（R144、M§117，同 Mac 的 CloudRecords）：登入的帳號（公司的伺服器、拾音雲端）打開了雲端紀錄時，會議雙向同步。
/// 一輪：通知雲端這台刪掉的 → 共用資料夾（M§126.2）→ 資料夾 → 拉別台的變更 → 推這台改過的 → 下載還沒有的錄音。同一時間只有一輪；
/// 打開拾音、打開開關、每 5 分鐘、這台改了東西後 30 秒跑。log 只寫場數、位元組、HTTP 狀態。在背景執行緒跑，畫面看 StateChanged
/// </summary>
public sealed class CloudRecords
{
    public abstract record Phase
    {
        public sealed record Idle : Phase;
        public sealed record Syncing(int Done, int Total) : Phase;
        /// <summary>雲端的空間滿了（R144.5）</summary>
        public sealed record Full(long Used, long Quota) : Phase;
        public sealed record Failed(string Message) : Phase;
    }

    public sealed record Usage(int Count, long Used, long? Quota);


    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5), Debounce = TimeSpan.FromSeconds(30);

    readonly AppController controller;
    readonly EnterpriseServer server;
    /// <summary>登入的是拾音雲端（方案沒有空間時的文字用，R144.10）</summary>
    public bool IsCloud => server.IsCloud;
    readonly IAudioCompressor compressor;
    readonly object gate = new();
    /// <summary>同一時間只有一輪：同時要同步的排隊、依序跑（叫了 Sync 就等到自己那一輪做完）</summary>
    readonly SemaphoreSlim one = new(1, 1);
    CancellationTokenSource? soon;
    CancellationTokenSource? loop;
    /// <summary>推的時候別台先存了、已經再拉過一次的（同一場只多跑一次，M§117.4）；這一輪有新的就再拉、再推</summary>
    readonly HashSet<long> retried = [];
    bool pushConflicts;
    /// <summary>這一輪開始時的登入：中途登出、換了帳號，剩下的請求不送（不會把 A 的會議傳到 B 的帳號，M§117.3）</summary>
    int login;
    /// <summary>這一輪做完馬上再一輪（拿 GET shared 時剛好共用、停止了；推的時候 403 not_member，M§126.2）</summary>
    volatile bool again;
    /// <summary>這台共用、停止、離開、改了名稱就加一：同步拿 GET shared 的時候剛好改了，那次的清單可能是舊的，不套用</summary>
    int sharedEdits;
    /// <summary>共用資料夾（M§126.2）：上一次 GET shared 拿到的，雲端 id → 成員、場數、網頁版（整份換掉，共用的視窗、側欄讀它）</summary>
    IReadOnlyDictionary<string, SharedFolders.Remote> sharedFolders = new Dictionary<string, SharedFolders.Remote>();

    public CloudRecords(AppController controller, EnterpriseServer server, IAudioCompressor compressor)
    {
        (this.controller, this.server, this.compressor) = (controller, server, compressor);
        controller.Cloud = this;
        // 這台改了東西：30 秒後同步（同步自己套用的變更也會來，多跑一輪沒關係，同 Mac）
        controller.Changed += _ => Changed();
        RefreshCounts();
    }

    AppDatabase Db => controller.Db;

    public Phase Current { get; private set; } = new Phase.Idle();
    /// <summary>
    /// 上一輪為什麼停下來（Phase.Failed 的時候看），會議頁照它寫等著下載的錄音怎麼了：連不上、登入失效（Connection），
    /// 這台電腦的問題（Computer，ComputerTrouble），只是不收新的、錄音照樣下載（Uploads，RefusesUploads）
    /// </summary>
    public enum StopReason { Connection, Computer, Uploads }
    public StopReason Stopped { get; private set; }
    public (int Synced, int Pending) Counts { get; private set; }
    public Usage? CloudUsage { get; private set; }
    public DateTimeOffset? LastSynced { get; private set; }
    /// <summary>上一次試是失敗的那幾場、不再試的：其他場照常同步（M§117.3）。推、下載錄音記的是這台的 id，拉、刪除是雲端的 id</summary>
    internal RoundFailures Failures { get; } = new();
    /// <summary>Failures 記的是哪個帳號的</summary>
    string? failedAccount;
    /// <summary>有幾場沒辦法同步（側欄）</summary>
    public int StuckCount => Failures.Count;
    /// <summary>最近一次失敗的原因（設定頁跟場數一起寫）</summary>
    public string StuckReason => Failures.Reason;
    /// <summary>這場的錄音上次沒下載成功（其他場照常）：會議頁、分享和匯出的視窗不要一直轉圈</summary>
    public bool AudioFailed(long id) => Failures.Contains(RoundFailures.Stage.Audio, $"{id}");
    /// <summary>狀態變了（任何執行緒，畫面要 Post）</summary>
    public event Action? StateChanged;
    /// <summary>上一次通知畫面時的階段、沒辦法同步的場數（Notify）</summary>
    (Phase Phase, int Stuck) shown = (new Phase.Idle(), 0);
    /// <summary>畫面上正在看的那場（錄音先下載它）</summary>
    public Func<long?>? Selected { get; set; }
    /// <summary>這場的編輯器開著嗎（會議紀錄的編輯器、逐字稿改一段、編輯會議的畫面；主視窗回答）：開著時別台的版本先不套用（M§117.3）</summary>
    public Func<long, bool>? Editing { get; set; }
    /// <summary>這場正在編輯會議、還原，或錄音還沒換好（design-windows §11.40）：先不傳，別台的內容、錄音也先不換，放好了再說</summary>
    bool Settling(long id) => controller.IsApplyingEdit(id) || controller.AudioUnsettled(id);
    /// <summary>共用資料夾不再共用了（被移除、建立的人停止共用，M§126.2）：原本的名稱；App 通知一次（任何執行緒）</summary>
    public event Action<string>? SharedFolderStopped;

    /// <summary>這個帳號的代號（「伺服器網址 信箱」）：可以用雲端紀錄才有</summary>
    public string? Account => server.SavedUrl is { } url && server.Account is { Records: true } account ? AccountKey(url, account.Email) : null;

    public static string AccountKey(Uri url, string email) => url.ToString().Trim('/').ToLowerInvariant() + " " + email.ToLowerInvariant();

    /// <summary>這個帳號有沒有打開雲端紀錄（記憶體裡的，RefreshCounts 讀一次；畫面重算時不查資料庫，M§118.3）</summary>
    public bool Enabled { get; private set; }
    /// <summary>這個帳號每場的同步狀態（整份換掉，不改裡面，別的執行緒讀到的是舊的或新的一份）</summary>
    IReadOnlyDictionary<long, AppDatabase.CloudMeeting> statuses = new Dictionary<long, AppDatabase.CloudMeeting>();

    public void Start()
    {
        RefreshCounts();
        loop?.Cancel();
        var cancel = (loop = new CancellationTokenSource()).Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancel);
                while (!cancel.IsCancellationRequested)
                {
                    await Sync();
                    await Task.Delay(Interval, cancel);
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    public void Stop() => loop?.Cancel();

    /// <summary>上一次 AccountChanged 看到的帳號、登入了沒</summary>
    (string? Account, bool SignedIn) known;

    /// <summary>
    /// 登入、登出、換帳號（Enterprise.Changed）：帳號、登入了沒變了才馬上同步（同 Announcements）。Changed 很常來，登入過期也會：
    /// 過期了還同步會再過期一次、又來一次，一直轉（2026-12-05 虛擬機：DEBUG 版重開後幾分鐘記了 1.9 萬次）
    /// </summary>
    public void AccountChanged()
    {
        RefreshCounts();
        var now = (Account, server.IsSignedIn);
        lock (gate)
        {
            if (now == known) return;
            known = now;
        }
        if (!Enabled || !now.IsSignedIn) return;
        soon?.Cancel();
        _ = Task.Run(Sync);
    }

    /// <summary>這台改了東西：30 秒後同步，連續改只跑一次</summary>
    public void Changed()
    {
        RefreshCounts();   // 改了東西：trigger 標了要上傳，雲朵、側欄跟著變
        if (!Enabled) return;
        CancellationToken cancel;
        lock (gate)
        {
            soon?.Cancel();
            cancel = (soon = new CancellationTokenSource()).Token;
        }
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(Debounce, cancel); }
            catch (OperationCanceledException) { return; }
            await Sync();
        });
    }

    // MARK: 開關（R144.1、R144.8）

    /// <summary>側欄、設定頁的「重試」，會議頁的「再試一次」：不再試的那幾場也再試（下載的從頭拉變更）</summary>
    public void RetrySkipped()
    {
        ClearFailures();
        _ = Task.Run(Sync);
    }

    void ClearFailures()
    {
        if (Failures.Count == 0) return;
        Failures.Clear();
        Notify();   // 按了馬上換成「正在從雲端下載錄音…」，側欄的「N 場沒辦法同步」收起來
    }

    /// <summary>all：這台現有的也存上去；否則只存之後建的</summary>
    public void Enable(bool all)
    {
        if (Account is not { } account) return;
        Db.EnableCloud(account, all ? null : Clock.Now());
        ClearFailures();
        RefreshCounts();
        _ = Task.Run(Sync);
    }

    public void Disable()
    {
        if (Account is not { } account) return;
        Db.DisableCloud(account);
        Current = new Phase.Idle();
        RefreshCounts();
    }

    /// <summary>刪除雲端上的全部（這台的不刪）</summary>
    public async Task DeleteRemote()
    {
        if (Account is not { } account) return;
        // 等正在跑的那一輪結束、刪完之前不開新的一輪：不然那一輪會拉到剛寫的「整個清掉」，把這台的會議當成別台清掉的、
        // 標成不再同步，重新打開時就不會放回去（同 Mac）
        await one.WaitAsync();
        try
        {
            login = server.LoginGeneration;
            if (Account != account) throw new OperationCanceledException();   // 等的時候換了帳號：不能刪到另一個帳號的
            var response = await Call(HttpMethod.Delete, "api/v1/records?confirm=all");
            if (response.Status != 200) throw EnterpriseServer.Failure(response.Status, response.Text, server.IsCloud);
            Db.ForgetCloud(account);
            (CloudUsage, LastSynced, Current) = (null, null, new Phase.Idle());
        }
        finally
        {
            again = false;
            one.Release();
        }
        RefreshCounts();
        controller.CloudChanged();
    }

    /// <summary>這台的會議有幾場、多大（第一次打開時問要不要全部存上去；錄音壓縮後約原本的 1/4）</summary>
    public (int Count, long Bytes) UnassignedSummary()
    {
        if (Account is not { } account) return (0, 0);
        var meetings = Db.UnassignedMeetings(account);
        long bytes = 0;
        foreach (var m in meetings)
            if (controller.Paths.HasAudio(m) && new FileInfo(controller.Paths.AudioPath(m)) is { Exists: true } file)
                bytes += Importer.Extension(m.AudioFile) == "wav" ? file.Length / 4 : file.Length;
        return (meetings.Count, bytes);
    }

    /// <summary>重讀開關、每場的狀態、場數；跟原本一樣就不通知畫面（每次 AppController.Changed 都會來）</summary>
    public void RefreshCounts()
    {
        var enabled = false;
        var current = new Dictionary<long, AppDatabase.CloudMeeting>();
        if (Account is { } account)
        {
            enabled = Db.CloudStateOf(account)?.Enabled == true;
            foreach (var m in Db.CloudMeetings(account)) current[m.Id] = m;
        }
        var values = current.Values.ToList();
        var counts = (values.Count(m => m.Revision is not null && m.Dirty == 0), values.Count(m => m.Dirty != 0));
        lock (gate)
        {
            if (enabled == Enabled && counts == Counts && current.Count == statuses.Count
                && current.All(p => statuses.TryGetValue(p.Key, out var old) && old == p.Value)) return;
            (Enabled, Counts, statuses) = (enabled, counts, current);
        }
        Notify();
    }

    /// <summary>通知畫面，記下這次給它看的是什麼</summary>
    void Notify()
    {
        lock (gate) shown = (Current, StuckCount);
        StateChanged?.Invoke();
    }

    /// <summary>
    /// 階段、沒辦法同步的場數跟畫面上次看到的不一樣：再通知一次（側欄的「沒有同步成功」「N 場沒辦法同步」、會議頁的「要連上網路才能下載錄音」，M§127）。
    /// 跟畫面看到的比，不是跟這一輪開始時比：都是閒著、中間寫過「同步中」的，也要通知才會收起來
    /// </summary>
    void NotifyIfChanged()
    {
        lock (gate) if (shown == (Current, StuckCount)) return;
        Notify();
    }

    /// <summary>這場的同步狀態（畫面用）：雲端紀錄打開、這場算這個帳號的才有</summary>
    public AppDatabase.CloudMeeting? Status(long id) => Enabled && statuses.TryGetValue(id, out var cloud) ? cloud : null;

    /// <summary>錄音只在雲端的會議（本機只留最近的錄音，R152）：畫面用，讀記憶體裡的狀態</summary>
    public List<long> OffloadedIds => Enabled ? statuses.Values.Where(m => m.AudioOffloaded).Select(m => m.Id).ToList() : [];

    // MARK: 一場會議

    /// <summary>「⋯」的「存到雲端」</summary>
    public void Add(long id)
    {
        if (Account is not { } account) return;
        Db.AddToCloud(id, account);
        Changed();
        RefreshCounts();
        controller.CloudChanged(id);
    }

    /// <summary>
    /// 「不再同步這場」做不了：錄音只在雲端（R152.6），雲端那份刪了錄音就沒了。開始下載、說明「先下載回來」，回傳 true。
    /// 選單在跳確認之前先問：不然讀完「雲端上的這場會刪掉」按了「不再同步」才說要先下載（code review 2026-12-07，同 Mac）
    /// </summary>
    public bool ExcludeBlocked(long id)
    {
        if (controller.CloudAudioProblem([id]) is not { } problem) return false;
        controller.Announce(problem == LocalAudio.NeedsSignIn ? problem : L.T("這場的錄音只在雲端，先下載回來，好了再選「不再同步這場」"));
        return true;
    }

    /// <summary>「不再同步這場」：雲端上刪掉，這台留著</summary>
    public async Task Exclude(long id)
    {
        if (Account is not { } account || Db.CloudMeetingOf(id, account) is not { } cloud) return;
        // 錄音只在雲端（R152.6）：選單那裡跳確認前就擋了（ExcludeBlocked），這裡是確認期間又變了的時候
        if (ExcludeBlocked(id)) return;
        if (cloud is { CloudId: { } cloudId, Revision: { } revision })
        {
            var response = await server.CallRaw(HttpMethod.Delete, $"api/v1/records/{cloudId}?baseRevision={revision}", expireOnForbidden: false,
                login: server.LoginGeneration);
            if (response.Status is not (200 or 404 or 409)) throw EnterpriseServer.Failure(response.Status, response.Text, server.IsCloud);
        }
        Db.ExcludeFromCloud(id);
        RefreshCounts();
        controller.CloudChanged(id);
    }

    // MARK: 一輪

    /// <summary>這一輪的請求：中途登出、換了帳號就丟 OperationCanceledException，整輪停下來（換好的帳號另外跑一輪）</summary>
    Task<EnterpriseResponse> Call(HttpMethod method, string path, HttpContent? content = null, IReadOnlyDictionary<string, string>? headers = null,
                                  TimeSpan? timeout = null) =>
        server.CallRaw(method, path, content, headers, timeout, expireOnForbidden: false, login: login);

    public async Task Sync()
    {
        if (Account is null || !Enabled) return;
        await one.WaitAsync();
        try
        {
            // 排隊的時候登出、關掉了
            login = server.LoginGeneration;
            if (Account is not { } account || !Enabled) return;
            await Round(account);
            if (Current is not Phase.Full) Current = new Phase.Idle();
            LastSynced = DateTimeOffset.Now;
        }
        catch (OperationCanceledException) { Current = new Phase.Idle(); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error($"cloud sync failed: {Describe(e)}");
            Stopped = RefusesUploads(e) ? StopReason.Uploads : ComputerTrouble(e) ? StopReason.Computer : StopReason.Connection;
            Current = new Phase.Failed(Explain(e));
        }
        finally
        {
            one.Release();
            // RefreshCounts 只看開關、場數、每場的狀態
            RefreshCounts();
            NotifyIfChanged();
            // 共用資料夾的清單可能是舊的、推的時候不是成員了：馬上再一輪（M§126.2）
            if (again)
            {
                again = false;
                _ = Task.Run(Sync);
            }
        }
    }

    /// <summary>一輪在跑嗎（DEBUG 的 cloud state）</summary>
    public bool Running => one.CurrentCount == 0;

    static string Describe(Exception e) => e is EnterpriseException ee ? $"{ee.Kind} {ee.ServerKind}" : e.GetType().Name;

    /// <summary>
    /// 給使用者看的原因。伺服器的錯誤（EnterpriseException）已經照雲端、公司寫好；伺服器的回應解不開，拾音雲端用中性的說法（R164）；
    /// 這台電腦上的錯誤（磁碟、資料庫、金鑰）照實說，不是雲端的問題、再試也不會好（同 Mac）
    /// </summary>
    string Explain(Exception e) => e is JsonException ? server.Named(e.Message, ServerNames.CloudBusy) : e.Message;

    async Task Round(string account)
    {
        if (Db.CloudStateOf(account) is not { EnabledAt: { } since }) return;
        // 換了帳號：上一個帳號沒辦法同步的那幾場不算這個帳號的
        if (failedAccount != account) ClearFailures();
        failedAccount = account;
        Db.RestartCloudUploads(account);
        Db.AssignCloudMeetings(account, since);
        // v27 之前記的衝突：清掉、從頭拉一次，照時間重新比（M§117.4）
        if (Db.ClearCloudConflicts(account) > 0) Db.SetCloudCursor(account, "0");
        // 拾音雲端：方案有沒有空間、到期日跟著帳號資料（30 秒內不重拿）
        await server.RefreshCloudAccount();
        await PushDeletes(account);
        // 共用資料夾在拉資料夾之前套用（M§126.2）：被移除、停止共用的先變回一般的，我加入的不會被當成別台刪掉的資料夾
        await PullShared(account);
        await PullFolders(account);
        await Pull(account);
        // 拉得到變更就是連上了：上一輪「沒有同步成功」的字先拿掉，會議頁接著寫「正在從雲端下載錄音…」
        if (Current is Phase.Failed) SetPhase(new Phase.Idle());
        // 送上去的兩段：伺服器不收新的（授權到期）時錄音照樣下載，這一輪最後照實說
        EnterpriseException? refused = null;
        try
        {
            await PushFolders(account);
            await Push(account);
            // 推的時候別台先存了（M§117.4）：馬上再拉一次、比時間、再推（同一場只多跑一次）
            if (pushConflicts)
            {
                pushConflicts = false;
                await Pull(account);
                await Push(account);
            }
        }
        catch (EnterpriseException e) when (RefusesUploads(e)) { refused = e; }
        await DownloadAudio(account);
        await RefreshUsage();
        if (refused is not null) throw refused;
    }

    /// <summary>
    /// 這個錯誤要整輪停下來嗎（M§117.3，同 Mac 的 stopsRound）。登入失效、帳號被停用、伺服器不收新的（RefusesUploads）、
    /// 這台電腦整個的問題（ComputerTrouble）：每一場都一樣，停。
    /// 連線斷了、逾時：先問一次用量，問不到就是網路的問題，停（不要一場一場等到逾時）；問得到就只是那一場的。
    /// 伺服器回的錯誤（那一場的檔案壞了）、這台電腦上的錯誤（封包打不開、檔案寫不進來）：那一場的，其他場照做
    /// </summary>
    async Task<bool> StopsRound(Exception e) => e switch
    {
        EnterpriseException { Kind: EnterpriseFailure.Server } => RefusesUploads(e),
        EnterpriseException { Kind: EnterpriseFailure.Unreachable } or HttpRequestException => !await RefreshUsage(),
        EnterpriseException => true,
        _ => ComputerTrouble(e),
    };

    /// <summary>公司伺服器的授權到期（402 license_required）：誰的都不收，不用一場一場打包去試。拉、下載伺服器照常給</summary>
    public static bool RefusesUploads(Exception e) => e is EnterpriseException { ServerKind: "license_required" };

    /// <summary>
    /// 磁碟滿了、資料庫整個讀寫不了：不是哪一場的問題。停下來、照實說（Phase.Failed 的說明），空出空間之後下一輪自己接著做，不會一場一場都變成不再試。
    /// 只有那一筆寫不進資料庫的（違反限制、搜尋的索引壞了）是那一場的
    /// </summary>
    public static bool ComputerTrouble(Exception e) => e switch
    {
        // SQLite 的 BUSY、LOCKED、READONLY、IOERR、CORRUPT（267 是 CORRUPT_VTAB：搜尋的索引）、FULL、CANTOPEN、NOTADB
        SqliteException sqlite => sqlite.SqliteErrorCode is 5 or 6 or 8 or 10 or 11 or 13 or 14 or 26 && sqlite.SqliteExtendedErrorCode != 267,
        // Windows 的 ERROR_DISK_FULL、ERROR_HANDLE_DISK_FULL：寫檔是 IOException，轉 AAC 是 COMException
        _ => e.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027),
    };

    /// <summary>
    /// 某一場失敗了：記下來。true 是接著做下一場，false 是這一段連三場都失敗、這一輪不再試。
    /// 再試有用的（WorthRetrying）每一輪都再試；其他的三次之後不再試，到重開拾音或按「重試」
    /// </summary>
    bool CarryOn(RoundFailures.Stage stage, string id, Exception e)
    {
        Log.Error($"cloud {stage} failed for one meeting: {Describe(e)}");
        var more = Failures.Failed(stage, id, WorthRetrying(e), Explain(e));
        Notify();   // 會議頁馬上寫「錄音下載失敗」，不用等其他場都下載完
        return more;
    }

    /// <summary>
    /// 下一輪再試可能就好了：伺服器、連線的問題。這台電腦上的錯誤、下載下來內容對不上的（雲端的檔案本身壞了）再試多半一樣，
    /// 錄音一小時約 29 MB，不要每 5 分鐘重新下載一次
    /// </summary>
    static bool WorthRetrying(Exception e) => e is HttpRequestException or EnterpriseException { ServerKind: not "bad_download" };

    // MARK: 刪除

    async Task PushDeletes(string account)
    {
        foreach (var (cloudId, baseRevision) in Failures.Begin(RoundFailures.Stage.Delete, Db.CloudDeletes(account), d => d.CloudId))
        {
            try
            {
                var response = await Call(HttpMethod.Delete, $"api/v1/records/{cloudId}?baseRevision={baseRevision}");
                // 409：刪之前別台又改了，下一輪拉下來當成新的一場（不默默丟掉別台的修改）
                if (response.Status is not (200 or 404 or 409)) throw EnterpriseServer.Failure(response.Status, response.Text, server.IsCloud);
            }
            catch (EnterpriseException e)
            {
                if (await StopsRound(e)) throw;
                if (!CarryOn(RoundFailures.Stage.Delete, cloudId, e)) return;
                continue;
            }
            Db.RemoveCloudDelete(account, cloudId);
            Failures.Succeeded(RoundFailures.Stage.Delete, cloudId);
        }
    }

    // MARK: 共用資料夾（M§126.2）

    /// <summary>上一次 GET shared 拿到的共用資料夾（雲端 id → 成員、場數、網頁版）</summary>
    public IReadOnlyDictionary<string, SharedFolders.Remote> Shared => sharedFolders;

    /// <summary>共用、改名、加人、移除之後伺服器回的那一筆（共用的視窗馬上看得到）；null 是停止共用、離開了</summary>
    public void RememberShared(string cloudId, SharedFolders.Remote? remote)
    {
        lock (gate)
        {
            var copy = new Dictionary<string, SharedFolders.Remote>(sharedFolders);
            if (remote is null) copy.Remove(cloudId); else copy[cloudId] = remote;
            sharedFolders = copy;
        }
        Notify();
    }

    /// <summary>這台要共用、停止、離開、改名了（前後各叫一次）：這中間拿到的 GET shared 不套用</summary>
    public void SharedEdit() => Interlocked.Increment(ref sharedEdits);

    /// <summary>公司的伺服器、帳號有共用資料夾時才拿（拾音雲端沒有）</summary>
    bool SharesFolders => !server.IsCloud && server.Account is { SharedFolders: true };

    async Task PullShared(string account)
    {
        if (!SharesFolders) return;
        var edits = Volatile.Read(ref sharedEdits);
        var list = await new SharedFolders(server).List();
        // 查的時候登出、換了帳號：上一個帳號的清單不能套用
        if (login != server.LoginGeneration) throw new OperationCanceledException();
        if (list is null) return;
        // 拿的時候這台剛好共用、停止、離開了：這次的清單可能是舊的（會把剛共用的資料夾變回一般的），下一輪再套用
        if (edits != Volatile.Read(ref sharedEdits))
        {
            again = true;
            return;
        }
        ApplyShared(list, account);
    }

    void ApplyShared(List<SharedFolders.Remote> list, string account)
    {
        var byId = new Dictionary<string, SharedFolders.Remote>();
        foreach (var remote in list) byId.TryAdd(remote.Id, remote);
        lock (gate) sharedFolders = byId;
        var changes = Db.ApplySharedFolders(list.Select(r => new AppDatabase.SharedFolderState(r.Id, r.Name, r.IsOwner, r.Others, SharedFolders.FallbackName(r))).ToList(),
            account);
        if (changes.Joined.Count > 0) Log.Info($"shared folders: joined {changes.Joined.Count}");
        if (changes.Changed) controller.CloudChanged();
        // 被移除、停止共用：資料夾變回一般的，通知一次（名稱不寫進 log）
        foreach (var name in changes.Stopped) SharedFolderStopped?.Invoke(name);
    }

    // MARK: 資料夾

    /// <summary>
    /// 資料夾清單的一項（M§117.1）。Parent（R153.8、M§128.4）：上層的雲端 id，第一層是空字串；null 是沒有這個欄位（舊版的拾音推的，不知道層次）
    /// </summary>
    sealed record FolderInfo(string Id, string Name, int Order, string? Parent = null);

    static JsonObject FolderJson(FolderInfo f)
    {
        var o = new JsonObject { ["id"] = f.Id, ["name"] = f.Name, ["order"] = f.Order };
        if (f.Parent is not null) o["parent"] = f.Parent;
        return o;
    }

    /// <summary>比對用的固定寫法（照 id 排、鍵照字母）</summary>
    static string Canonical(IEnumerable<FolderInfo> folders) => new JsonArray(folders.OrderBy(f => f.Id, StringComparer.Ordinal)
        .Select(f => (JsonNode)FolderJson(f)).ToArray()).ToJsonString();

    static List<FolderInfo> ParseFolders(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>()
        .Select(f => new FolderInfo(f["id"]?.GetValue<string>() ?? "", f["name"]?.GetValue<string>() ?? "", f["order"]?.GetValue<int>() ?? 0,
            f["parent"] is JsonValue parent && parent.TryGetValue<string>(out var p) ? p : null))
        .Where(f => f.Id.Length > 0).ToList();

    /// <summary>
    /// 拉資料夾清單（M§117.3）：新的建起來、改名、別台刪掉的刪掉。子資料夾（R153.8、M§128.4）：新的照 parent 建在對的上層（照清單的層次先建上層）；
    /// 已經有的，parent 跟本機不同時移過去（MoveFolder 不允許時不動，下一輪推的時候照本機的蓋掉）；沒有 parent 欄位的（舊版推的）本機的層次不動，
    /// parent 指向清單裡沒有的 id 時當成第一層。先移、再改名（改名照新的那一層合併）、最後刪：被刪的資料夾底下還在清單裡的子資料夾先移出來，不跟著刪
    /// </summary>
    async Task PullFolders(string account)
    {
        var response = await Call(HttpMethod.Get, "api/v1/records/folders");
        if (response.Status != 200 || JsonNode.Parse(response.Text) is not JsonObject reply) throw EnterpriseServer.Failure(response.Status, response.Text, server.IsCloud);
        var revision = reply["revision"]?.GetValue<int>() ?? 0;
        if (Db.CloudStateOf(account) is not { } state || revision == state.FoldersRevision) return;
        if (revision == 0)
        {
            // 雲端的資料夾整份沒了（別台按了「刪除雲端上的紀錄」、管理者刪除）：這台的資料夾留著，不是別台刪掉了；接著重新傳上去
            Db.SetCloudFolders(account, 0, "");
            return;
        }
        var remote = ParseFolders(reply["folders"]);
        var previous = ParseFolders(JsonNode.Parse(state.FoldersSynced ?? "[]")).Select(f => f.Id).ToHashSet();
        var before = Db.Folders();
        var byId = remote.GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.First());
        // 清單裡的上層（沒有欄位、空字串、指向清單裡沒有的：第一層）
        string? RemoteParent(FolderInfo f) => f.Parent is { Length: > 0 } p && p != f.Id && byId.ContainsKey(p) ? p : null;
        int RemoteDepth(FolderInfo f)
        {
            var depth = 1;
            var seen = new HashSet<string> { f.Id };
            for (var p = RemoteParent(f); p is not null && seen.Add(p) && depth < 10; p = RemoteParent(byId[p])) depth++;
            return depth;
        }
        var ordered = remote.OrderBy(RemoteDepth).ToList();
        long? LocalParent(FolderInfo f) => RemoteParent(f) is { } p ? Db.FolderIdByCloudId(p) : null;
        // 新的：照層次先建上層，建在對的上層（同一層同名的就用那一個）；我加入的共用資料夾同名時不併進去（只在第一層，M§126.2）
        foreach (var folder in ordered)
        {
            if (Db.FolderIdByCloudId(folder.Id) is not null) continue;
            long created;
            var parent = folder.Parent is null ? null : LocalParent(folder);
            try { created = parent is long p ? Db.CreateFolder(folder.Name, p) : Db.CreateOwnFolder(folder.Name); }
            catch (FolderException) { created = Db.CreateOwnFolder(folder.Name); }   // 上層建不了子資料夾（共用、超過三層）：放第一層
            if (Db.FolderCloudId(created) is not { } current) Db.SetFolderCloudId(created, folder.Id);
            // 同一層同名、雲端 id 不同，而且清單裡沒有它原本的 id：就是同一個資料夾，改用清單的 id（共用的不換：由 GET shared 決定）
            else if (current != folder.Id && !byId.ContainsKey(current) && !Db.FolderIsShared(created)) Db.ReplaceFolderCloudId(created, folder.Id);
        }
        // 已經有的：上層不同時移過去（沒有 parent 欄位的不動）
        foreach (var folder in ordered)
        {
            if (folder.Parent is null || Db.FolderIdByCloudId(folder.Id) is not { } local || Db.FolderIsShared(local)) continue;
            var parent = LocalParent(folder);
            if (Db.FolderById(local)?.ParentId != parent && Db.LoadFolderTree().MoveProblem(local, parent) is null) Db.MoveFolder(local, parent);
        }
        // 改名（共用資料夾的名稱照 GET shared，同名時不合併，M§126.2；有子資料夾的不合併，留著原本的名字）
        foreach (var folder in ordered)
        {
            if (Db.FolderIdByCloudId(folder.Id) is not { } local || Db.FolderIsShared(local) || Db.FolderName(local) == folder.Name) continue;
            try { Db.RenameFolder(local, folder.Name); }
            catch (FolderException) { Log.Info("cloud folders: rename would merge with subfolders or a shared folder, kept"); }
        }
        // 別台刪掉的資料夾：這台也刪（會議留著、移出資料夾）。共用的不刪：還在共用就是 GET shared 說的（被移除、停止共用的這一輪已經變回一般的）。
        // 子資料夾還在清單裡的（舊版的拾音只刪了上層，它不知道層次）先移到上一層（不行就第一層），不跟著刪（同 Mac 的 applyCloudFolders）
        var keep = remote.Select(f => f.Id).ToHashSet();
        foreach (var gone in previous.Except(keep))
        {
            if (Db.FolderIdByCloudId(gone) is not { } local || Db.FolderIsShared(local)) continue;
            var tree = Db.LoadFolderTree();
            foreach (var child in tree.Children(local).Where(c => c.CloudId is { } id && keep.Contains(id)))
            {
                var now = Db.LoadFolderTree();
                if (now.MoveProblem(child.Id, tree.Parent(local)) is null) Db.MoveFolder(child.Id, tree.Parent(local));
                else if (now.MoveProblem(child.Id, null) is null) Db.MoveFolder(child.Id, null);
            }
            Db.DeleteFolder(local);
        }
        // 拉到的清單有改到這台的資料夾（名稱、層次、新的、刪的）：畫面重讀（同 Mac）
        if (!Db.Folders().SequenceEqual(before)) controller.CloudChanged();
        Db.SetCloudFolders(account, revision, Canonical(remote));
    }

    /// <summary>
    /// 推資料夾清單（M§117.3）：每個自己的資料夾（我加入的共用資料夾不算）寫 parent（上層的雲端 id，第一層空字串，R153.8）；
    /// 還沒有雲端 id 的先給一個。順序：上一次同步的清單裡有的照它的順序，新的接在後面照 id（同 Mac 的 cloudFolderList(synced:)）——
    /// 拉到時上層先建、每台的 id 順序不同，照 id 排的話兩台會一直互相推
    /// </summary>
    async Task PushFolders(string account)
    {
        if (Db.CloudStateOf(account) is not { } state) return;
        var folders = Db.CloudFolders();
        var cloudIds = new Dictionary<long, string>();
        foreach (var folder in folders)
        {
            var cloudId = folder.CloudId ?? Guid.NewGuid().ToString().ToLowerInvariant();
            if (folder.CloudId is null) Db.SetFolderCloudId(folder.Id, cloudId);
            cloudIds[folder.Id] = cloudId;
        }
        var known = new Dictionary<string, int>();
        foreach (var f in ParseFolders(JsonNode.Parse(state.FoldersSynced is { Length: > 0 } synced ? synced : "[]"))) known.TryAdd(f.Id, f.Order);
        var list = folders.OrderBy(f => known.TryGetValue(cloudIds[f.Id], out var o) ? o : int.MaxValue).ThenBy(f => f.Id)
            .Select((folder, order) => new FolderInfo(cloudIds[folder.Id], folder.Name, order,
                folder.ParentId is long parent ? cloudIds.GetValueOrDefault(parent) ?? Db.FolderCloudId(parent) ?? "" : "")).ToList();
        var canonical = Canonical(list);
        if (canonical == state.FoldersSynced) return;
        var body = new JsonObject
        {
            ["baseRevision"] = state.FoldersRevision,
            ["folders"] = new JsonArray(list.Select(f => (JsonNode)FolderJson(f)).ToArray()),
        };
        var response = await Call(HttpMethod.Put, "api/v1/records/folders", Json(body));
        if (response.Status == 409) return;   // 別台先改了：下一輪先拉下來再推
        if (response.Status != 200 || JsonNode.Parse(response.Text)?["revision"]?.GetValue<int>() is not { } revision)
            throw EnterpriseServer.Failure(response.Status, response.Text, server.IsCloud);
        Db.SetCloudFolders(account, revision, canonical);
    }

    static StringContent Json(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");

    // MARK: 拉

    /// <param name="Purged">整個清掉的（別台按了「刪除雲端上的紀錄」、管理者刪除）：這台的留著，只停止同步</param>
    sealed record RemoteRecord(string Id, int Revision, bool Deleted, JsonObject Meta, string? AudioSha, bool Purged)
    {
        public static RemoteRecord? From(JsonNode? node) =>
            node is JsonObject o && o["id"]?.GetValue<string>() is { } id && o["revision"]?.GetValue<int>() is { } revision
                ? new RemoteRecord(id, revision, o["deleted"]?.GetValue<bool>() ?? false, o["meta"] as JsonObject ?? [], o["audio"]?["sha256"]?.GetValue<string>(),
                    o["purged"]?.GetValue<bool>() ?? false)
                : null;

        public string? MetaString(string name) => Meta[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    }

    async Task Pull(string account)
    {
        var cursor = Db.CloudStateOf(account)?.Cursor ?? "0";
        // 有沒套用的那筆（失敗的、跳過的、編輯中先不套用的）之後 cursor 就不往前存：下一輪、重開拾音時重列，套用過的看版本略過，
        // 不會把那一場忘掉（M§117.3）
        var persist = true;
        while (true)
        {
            var response = await Call(HttpMethod.Get, $"api/v1/records/changes?since={Uri.EscapeDataString(cursor)}");
            if (response.Status != 200 || JsonNode.Parse(response.Text) is not JsonObject reply || reply["cursor"]?.GetValue<string>() is not { } next)
                throw EnterpriseServer.Failure(response.Status, response.Text, server.IsCloud);
            // 已經套用過的先濾掉（同 Mac）：cursor 沒有往前時每一輪都會再列一次，不濾的話側欄每 5 分鐘閃一次「同步中」
            var changed = new List<RemoteRecord>();
            foreach (var record in (reply["records"] as JsonArray ?? []).Select(RemoteRecord.From).OfType<RemoteRecord>())
                if (NeedsApply(record, account)) changed.Add(record);
                else Failures.Forget(RoundFailures.Stage.Pull, record.Id);
            var records = Failures.Begin(RoundFailures.Stage.Pull, changed, r => r.Id, whole: false);
            if (records.Count < changed.Count) persist = false;   // 不再試的那幾筆還沒套用
            for (var i = 0; i < records.Count; i++)
            {
                var record = records[i];
                SetPhase(new Phase.Syncing(i, records.Count));
                try
                {
                    if (!await Apply(record, account)) persist = false;
                    Failures.Succeeded(RoundFailures.Stage.Pull, record.Id);
                }
                catch (NotReadyException) { persist = false; }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                {
                    // 這一筆有問題（伺服器上的檔案壞了、封包打不開）：其他的照樣同步（M§117.3）。連三筆都失敗就換下一頁，伺服器真的不行了那一次就會知道
                    if (await StopsRound(e)) throw;
                    persist = false;
                    if (!CarryOn(RoundFailures.Stage.Pull, record.Id, e)) break;
                }
            }
            if (persist) Db.SetCloudCursor(account, next);
            cursor = next;
            if (reply["more"]?.GetValue<bool>() != true) break;
        }
    }

    void SetPhase(Phase phase)
    {
        Current = phase;
        Notify();
    }

    /// <summary>這一筆有沒有事要做（同 Apply 開頭略過的那兩種）：沒有這場的墓碑、這台已經是這個版本或更新的</summary>
    bool NeedsApply(RemoteRecord record, string account)
    {
        var local = Db.MeetingIdByCloudId(record.Id, account);
        return record.Deleted ? local is not null
            : !(local is { } id && Db.CloudMeetingOf(id, account)?.Revision is { } revision && revision >= record.Revision);
    }

    /// <summary>一筆別台的變更（M§117.3 的 1）。回傳 false：這一筆先不套用（編輯器開著、錄音還沒放好、等著刪掉），之後再來</summary>
    async Task<bool> Apply(RemoteRecord record, string account)
    {
        // 這台刪掉了、雲端還沒刪成（伺服器回錯誤）：這台已經沒有這一場，照平常會當成新的又下載回來，先不套用。
        // 版本比刪的時候新的是別台又改過：刪不成了（同 PushDeletes 收到 409），不用再刪、照平常拿回來
        if (!record.Deleted && Db.CloudDeletes(account).Find(d => d.CloudId == record.Id) is { CloudId: not null } deleted)
        {
            if (record.Revision <= deleted.BaseRevision) return false;
            Db.RemoveCloudDelete(account, record.Id);
            Failures.Forget(RoundFailures.Stage.Delete, record.Id);
        }
        var local = Db.MeetingIdByCloudId(record.Id, account);
        var cloud = local is { } l ? Db.CloudMeetingOf(l, account) : null;
        if (record.Deleted)
        {
            if (local is not { } gone || cloud is null) return true;
            if (record.Purged)
            {
                // 雲端整個清掉了：這台的會議留著，只停這一邊（之後不會自動存上去這一邊）
                Db.ExcludeFromCloud(gone, account);
                Db.RemoveCloudDelete(account, record.Id);
                controller.CloudChanged(gone);
            }
            else if (cloud.Dirty == 0) return controller.DeleteFromCloudSync(gone, account, record.Id);
            // 別台永久刪除、這台改過（M§117.4）：改過的留著，用新的雲端 id 重新存上去
            else Db.NewCloudIdentity(gone, account);
            return true;
        }
        if (cloud?.Revision is { } revision && revision >= record.Revision) return true;   // 自己傳上去的、已經套用過的
        // 雲端換了一份錄音：之前下載失敗的是舊的那一份，重新算
        if (local is { } had && record.AudioSha != cloud?.AudioSha) Failures.Forget(RoundFailures.Stage.Audio, $"{had}");
        var version = record.MetaString("version");
        var editedAt = record.MetaString("editedAt");
        // 錄音：跟上次一樣照舊，不然排著下載
        var audioLocal = record.AudioSha is null ? null : record.AudioSha == cloud?.AudioSha ? cloud?.AudioLocal : AppDatabase.CloudAudioPending;
        if (local is { } same && version is not null && version == Db.CloudVersion(same))
        {
            // 同一份內容（從 Mac 轉到 iCloud 再回來這類，M§124.7）：不算衝突、不用下載，記成同步到這個版本
            controller.RemoveServerJobs(Db.MarkCloudSynced(same, account, record.Id, record.Revision, record.AudioSha, audioLocal));
            return true;
        }
        // 兩台都改了：整場以最後改的為準（M§117.4、D239）。這台的比較晚：記成從雲端這一版改的，這一輪推上去蓋掉（錄音也是）；
        // 雲端的比較晚：照下面套用，這台那次的修改不要了。
        // 雲端的錄音換過、這台又沒有自己的那一份（只在雲端、還沒下載）：逐字稿要跟著現在的錄音，也照雲端的
        var own = local is { } here && cloud is not null ? OwnAudio(here, cloud) : null;
        var fills = false;
        if (local is { } changed && cloud is { Dirty: not 0 }
            && !RemoteIsLater(editedAt, version, Db.CloudEditedAt(changed), Db.CloudVersion(changed))
            && (record.AudioSha is null || record.AudioSha == cloud.AudioSha || own is not null))
        {
            // 這台還沒有逐字稿：雲端的可能有（別台轉好了），先拿來補再傳，不能用空的蓋掉
            fills = Db.Segments(changed).Count == 0;
            if (!fills)
            {
                Db.KeepLocalVersion(changed, account, record.Revision, record.AudioSha);
                return true;
            }
        }
        // 照雲端的：這台自己的錄音不是上次同步的那一份（剪過、還原過，還沒傳上去）的話，也換回雲端那一份
        if (cloud is { Dirty: not 0 } && !fills && record.AudioSha is not null && own is not null && own != audioLocal) audioLocal = AppDatabase.CloudAudioPending;
        // 編輯器開著的那場先不套用：編輯器裡是舊的內容，存的時候會把剛套用的蓋掉；存了之後（Changed）、下一輪再來
        if (local is { } open && (Editing?.Invoke(open) == true || Settling(open))) return false;
        var localVersion = local is { } mine ? Db.CloudVersion(mine) : null;
        var file = await Download($"api/v1/records/{record.Id}/content", record.Revision);
        try
        {
            // 下載的這段時間打開了編輯器：同上，先不套用
            if (local is { } opened && (Editing?.Invoke(opened) == true || Settling(opened))) return false;
            var folder = record.MetaString("folderId") is { } folderCloudId ? Db.FolderIdByCloudId(folderCloudId) : null;
            var trashedAt = record.MetaString("trashedAt");
            List<string> serverJobs = [];
            List<long> stopped = [];
            // 內容、資料夾、垃圾桶、雲端的版本在同一個交易裡寫（M§117.3）：中途失敗、app 被結束都是整個沒做，下一輪重來，
            // 不會留下套用一半、被當成這台改過的假衝突。內容版本設成遠端的（M§124.7）
            void Mark(long id, MeetingPackage.Applied applied = default)
            {
                Db.SetFolderForSync(id, folder);
                Db.SetTrashedForSync(id, trashedAt);
                if (applied.Transcribed) (stopped, serverJobs) = Db.SupersedeJobs(id);
                else if (applied.JobsObsolete) stopped = Db.CancelJobs(id);
                serverJobs.AddRange(Db.MarkCloudSynced(id, account, record.Id, record.Revision, record.AudioSha, audioLocal));
                // 合起來的（這台轉好的逐字稿、那一台改的標題）是新的內容，這一輪就傳回去；改的時間還是那一台的
                Db.SetCloudVersion(id, applied.Merged ? Guid.NewGuid().ToString().ToLowerInvariant() : version, editedAt);
                if (applied.Merged) Db.MarkCloudChanged(id, account);
            }
            long applied;
            if (local is { } existing)
            {
                // 下載、解壓縮的這段時間這台又改了（內容版本換了）、錄音移走或換了：這次不套用，下一輪照新的狀態重新比（M§117.4）
                void Unchanged()
                {
                    if (Db.CloudVersion(existing) != localVersion || Db.CloudMeetingOf(existing, account) != cloud || controller.IsApplyingEdit(existing))
                        throw new ChangedMeanwhileException();
                }
                try
                {
                    if (fills)
                    {
                        // 雲端的逐字稿是照雲端那份錄音的：這台自己的那一份換過（剪過、還原過）也要比長度
                        var otherAudio = record.AudioSha != cloud?.AudioSha || (own is not null && own != cloud?.AudioLocal);
                        var localEditedAt = Db.CloudEditedAt(existing);
                        await Task.Run(() => controller.FillFromCloudContent(file, existing, filled =>
                        {
                            Db.KeepLocalVersion(existing, account, record.Revision, record.AudioSha);
                            if (!filled) return;
                            // 這台的轉錄不用了；合起來的是新的內容，改的時間還是這台的
                            (stopped, serverJobs) = Db.SupersedeJobs(existing);
                            Db.SetCloudVersion(existing, Guid.NewGuid().ToString().ToLowerInvariant(), localEditedAt);
                        }, Unchanged, otherAudio));
                    }
                    else await Task.Run(() => controller.ApplyCloudContent(file, existing, applied => Mark(existing, applied), Unchanged,
                        cloud?.Replaces(record.AudioSha, audioLocal) ?? false));
                }
                catch (ChangedMeanwhileException) { return false; }
                applied = existing;
            }
            else applied = (await Task.Run(() => controller.ImportCloudContent(file, folder, id => Mark(id)))).Id!.Value;
            controller.Runner.Stop(stopped);
            controller.RemoveServerJobs(serverJobs);
            controller.CloudChanged(applied);
            return true;
        }
        finally
        {
            TryDelete(file);
        }
    }

    /// <summary>套用別台的版本之前，這台的內容換過了</summary>
    sealed class ChangedMeanwhileException : Exception;

    /// <summary>雲端的這場剛好又換了一版（別台剛存的）：這一輪略過、不算失敗，下一輪先拉下來（同 Mac 的 RecordsRemoteNotReady）</summary>
    sealed class NotReadyException : Exception;

    /// <summary>兩台都改了時雲端的是不是比較晚（M§117.4）：比改的時間，一樣時比內容版本（兩台各自比，結果一樣）；
    /// 雲端沒帶時間的（舊版推的）當成比較早</summary>
    public static bool RemoteIsLater(string? editedAt, string? version, string localEditedAt, string? localVersion)
    {
        var byTime = string.CompareOrdinal(editedAt ?? "", localEditedAt);
        return byTime != 0 ? byTime > 0 : string.CompareOrdinal(version ?? "", localVersion ?? "") > 0;
    }

    // MARK: 推

    async Task Push(string account)
    {
        var ids = Failures.Begin(RoundFailures.Stage.Push, Db.CloudMeetingsToPush(account).Where(id => !controller.IsRecordingMeeting(id)), id => $"{id}");
        // 滿了沒有每一輪重新看。用量不能拿來判斷：伺服器不讓它超過上限，放不下的那場沒算在裡面
        if (Current is Phase.Full) Current = new Phase.Idle();
        // 拾音雲端的方案沒有空間（R144.10）：不打包、不轉錄音就知道傳不上去；升級後帳號資料的上限變了，下一輪接著傳
        if (ids.Count > 0 && server.IsCloud && server.CloudAccount?.Records is { Limit: 0 } records)
        {
            SetPhase(new Phase.Full(records.Used, 0));
            return;
        }
        for (var i = 0; i < ids.Count; i++)
        {
            var id = ids[i];
            SetPhase(new Phase.Syncing(i, ids.Count));
            try
            {
                await Push(id, account);
                Failures.Succeeded(RoundFailures.Stage.Push, $"{id}");
            }
            catch (OperationCanceledException)
            {
                Db.FailCloudUpload(id, account);
                throw;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Db.FailCloudUpload(id, account);
                var kind = (e as EnterpriseException)?.ServerKind;
                if (kind == "too_large")
                {
                    // 放不下：這一輪不再傳（一輪只白打包一場）。這場下一輪排最後，後面小的、放得下的先傳
                    CarryOn(RoundFailures.Stage.Push, $"{id}", e);
                    return;
                }
                // 共用資料夾已經不是成員（拿 GET shared 之後才被移除）：這場留著要上傳，馬上再一輪（先套用 GET shared，
                // 資料夾變回一般的，就不帶 sharedFolder；同一場只多跑一次），其他場照傳（M§126.1）
                if (kind == "not_member")
                {
                    if (retried.Add(id)) again = true;
                    Log.Info("cloud push: not a member of the shared folder any more");
                    continue;
                }
                // 這場有問題（伺服器不收、封包打不開、錄音轉不了）：其他場照傳
                if (await StopsRound(e)) throw;
                if (!CarryOn(RoundFailures.Stage.Push, $"{id}", e)) return;
            }
        }
    }

    async Task Push(long id, string account)
    {
        // 逐字稿改好了、錄音還沒換上去：這時傳的會是新的逐字稿配舊的錄音（換好會標成要上傳）
        if (Settling(id)) return;
        if (Db.CloudMeetingOf(id, account) is not { } cloud || Db.Meeting(id) is not { UpdatedAt: var updatedAt }) return;
        var (cloudId, baseRevision) = Db.BeginCloudUpload(id, account);
        // 內容版本：同一份修改從兩邊（Mac 的雲端紀錄和 iCloud）到時認得出來（M§124.7）；還沒有的先給一個（不帶的話會互相再推一次）。
        // 要在內容之前讀：打包、轉錄音的這段時間又改了，帶的是這一份的版本，那次修改再傳一次時是新的版本。
        // 晚讀的話別台拿到「舊的內容、新的版本」，之後看到同一個版本就不再下載，一直停在舊的（M§117.3）
        var version = Db.CloudVersion(id);
        if (version is null)
        {
            version = Guid.NewGuid().ToString().ToLowerInvariant();
            Db.SetCloudVersion(id, version, updatedAt);
        }
        // 改的時間：兩台都改了時以最後改的為準（M§117.4）
        var editedAt = Db.CloudEditedAt(id);
        if (Db.Meeting(id) is not { } meeting) return;
        var temp = Path.Combine(Path.GetTempPath(), $"shiyin-cloud-{Guid.NewGuid()}");
        Directory.CreateDirectory(temp);
        try
        {
            var content = Path.Combine(temp, "content.shiyin");
            await Task.Run(() => controller.ExportCloudContent(id, content));
            var contentSha = await Task.Run(() => Sha256(content));
            var contentBytes = new FileInfo(content).Length;

            // 錄音：這台的檔跟上次傳的一樣就沿用；這台沒有錄音（被資料保留刪了）也沿用雲端的。
            // 等著下載的也沿用：這台的還是別台編輯之前的那一份
            JsonNode? audio = null;
            string? audioFile = null;
            var (audioSha, audioLocal) = (cloud.AudioSha, cloud.AudioLocal);
            var paths = controller.Paths;
            if (!cloud.AudioPending && paths.HasAudio(meeting) && File.Exists(paths.AudioPath(meeting)) && Signature(paths.AudioPath(meeting)) is { } signature)
            {
                if (signature == cloud.AudioLocal && cloud.AudioSha is not null) audio = "keep";
                else if (await controller.CloudAudioFile(meeting, compressor, temp, CancellationToken.None) is { } file)
                {
                    audioFile = file;
                    var sha = await Task.Run(() => Sha256(file));
                    audio = new JsonObject { ["bytes"] = new FileInfo(file).Length, ["sha256"] = sha, ["channels"] = controller.AudioChannels(file) };
                    (audioSha, audioLocal) = (sha, signature);
                }
                else if (cloud.AudioSha is not null) audio = "keep";
            }
            else if (cloud.AudioSha is not null) audio = "keep";
            var meta = new JsonObject
            {
                ["title"] = meeting.DisplayTitle, ["meetingDate"] = meeting.MeetingDate, ["language"] = meeting.Language, ["createdAt"] = meeting.CreatedAt,
                ["folderId"] = Db.FolderCloudId(meeting.FolderId), ["trashedAt"] = meeting.DeletedAt,
            };
            if (meeting.DurationSeconds is { } duration) meta["durationSeconds"] = duration;
            meta["version"] = version;
            meta["editedAt"] = editedAt;
            var body = new JsonObject
            {
                ["baseRevision"] = baseRevision, ["meta"] = meta, ["content"] = new JsonObject { ["bytes"] = contentBytes, ["sha256"] = contentSha }, ["audio"] = audio,
            };
            // 所在的資料夾是共用的：明碼的 sharedFolder，伺服器靠它決定誰讀得到；不在共用資料夾時不帶（伺服器清掉，M§126.1）
            if (Db.SharedFolderCloudId(meeting.FolderId) is { } sharedFolder) body["sharedFolder"] = sharedFolder;
            var response = await Call(HttpMethod.Put, $"api/v1/records/{cloudId}", Json(body), timeout: TimeSpan.FromMinutes(2));
            var reply = response.Text.Length > 0 && response.Text.TrimStart().StartsWith('{') ? JsonNode.Parse(response.Text) as JsonObject ?? [] : [];
            switch (response.Status)
            {
                case 200:
                    Db.FinishCloudUpload(id, account, reply["revision"]?.GetValue<int>() ?? baseRevision + 1, audioSha, audioLocal, cloud.AudioLocal);
                    retried.Remove(id);
                    break;
                case 202:
                    if (reply["pending"]?.GetValue<string>() is not { } token) throw EnterpriseServer.Failure(500, "", server.IsCloud);
                    int? revision = null;
                    foreach (var part in (reply["uploads"] as JsonArray ?? []).Select(p => p?.GetValue<string>()))
                    {
                        var file = part == "audio" ? audioFile : content;
                        if (file is null || part is null) throw EnterpriseServer.Failure(500, "", server.IsCloud);
                        if (await Upload(cloudId, token, part, file) is { } done) revision = done;
                    }
                    if (revision is not { } finished) throw EnterpriseServer.Failure(500, "", server.IsCloud);
                    Db.FinishCloudUpload(id, account, finished, audioSha, audioLocal, cloud.AudioLocal);
                    retried.Remove(id);
                    break;
                case 409:
                    // 雲端已經刪了、這台改過：改過的留著，用新的雲端 id 重新存上去；別台先存了：維持要上傳，再拉一次比時間（M§117.4）
                    if (reply["deleted"]?.GetValue<bool>() == true) Db.NewCloudIdentity(id, account);
                    else Db.FailCloudUpload(id, account);
                    if (retried.Add(id)) pushConflicts = true;
                    break;
                case 413:
                    SetPhase(new Phase.Full(reply["usedBytes"]?.GetValue<long>() ?? 0, reply["quotaBytes"]?.GetValue<long>() ?? 0));
                    throw new EnterpriseException(EnterpriseFailure.Server, reply["message"]?.GetValue<string>() ?? "", "too_large");
                default:
                    throw EnterpriseServer.Failure(response.Status, response.Text, server.IsCloud);
            }
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>傳一個檔（8 MB 一塊，從伺服器收到的地方接著傳）；最後一塊收齊時伺服器回新的版本（這個檔好了、還要等另一個是 null）</summary>
    async Task<int?> Upload(string cloudId, string token, string part, string file)
    {
        // 錄音是 m4a 時傳的就是原檔：開到傳完，編輯會議照樣能把它換掉（傳完那場還是要上傳，下一輪傳新的）
        await using var stream = LocalFiles.OpenShared(file);
        var bytes = stream.Length;
        var buffer = new byte[EnterpriseShares.ChunkSize];
        var (offset, stalled) = (0L, 0);
        while (true)
        {
            stream.Seek(offset, SeekOrigin.Begin);
            var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(EnterpriseShares.ChunkSize, Math.Max(0, bytes - offset))));
            var content = new ByteArrayContent(buffer, 0, read);
            content.Headers.ContentType = new MediaTypeHeaderValue(UploadContent.MediaType);
            var response = await Call(HttpMethod.Patch, $"api/v1/records/{cloudId}/uploads/{token}/{part}", content,
                new Dictionary<string, string> { ["Upload-Offset"] = offset.ToString() }, TimeSpan.FromMinutes(5));
            var before = offset;
            switch (response.Status)
            {
                case 200:
                    return JsonNode.Parse(response.Text)?["revision"]?.GetValue<int>();
                case 204:
                    offset = EnterpriseShares.Offset(response, bytes) ?? offset + read;
                    if (offset >= bytes) return null;
                    break;
                case 409 when (JsonNode.Parse(response.Text)?["kind"]?.GetValue<string>() == "offset"):
                    offset = EnterpriseShares.Offset(response, bytes) ?? 0;
                    break;
                default:
                    throw EnterpriseServer.Failure(response.Status, response.Text, server.IsCloud);
            }
            stalled = offset > before ? 0 : stalled + 1;
            if (stalled >= 3)
                throw new EnterpriseException(EnterpriseFailure.Server, server.Named(L.T("會議一直沒辦法完整傳到企業伺服器"), L.T("會議上傳沒有完成，請稍後再試")), "upload_stalled");
        }
    }

    // MARK: 下載

    /// <summary>下載到暫存檔（8 MB 一段，用 Range；中途換了版本從頭來）</summary>
    async Task<string> Download(string path, int revision, string? expectedSha = null)
    {
        var file = Path.Combine(Path.GetTempPath(), $"shiyin-cloud-{Guid.NewGuid()}");
        try
        {
            await using (var output = File.Create(file))
            {
                long offset = 0;
                while (true)
                {
                    var end = offset + EnterpriseShares.ChunkSize - 1;
                    var response = await Call(HttpMethod.Get, $"{path}?revision={revision}", headers: new Dictionary<string, string> { ["Range"] = $"bytes={offset}-{end}" },
                        timeout: TimeSpan.FromMinutes(5));
                    if (response.Status == 409) throw new NotReadyException();
                    if (response.Status is not (200 or 206)) throw EnterpriseServer.Failure(response.Status, response.Text, server.IsCloud);
                    await output.WriteAsync(response.Body);
                    offset += response.Body.Length;
                    // 總長度在 Content-Range 的斜線後面；200 是整個檔
                    var total = response.Status == 200 ? offset
                        : response.Header("Content-Range") is { } range && long.TryParse(range[(range.LastIndexOf('/') + 1)..], out var t) ? t : offset;
                    if (offset >= total || response.Body.Length == 0) break;
                }
            }
            if (expectedSha is not null && Sha256(file) != expectedSha)
                throw new EnterpriseException(EnterpriseFailure.Server, L.T("下載的檔案不完整"), "bad_download");
            return file;
        }
        catch
        {
            TryDelete(file);
            throw;
        }
    }

    /// <summary>還沒有的錄音（新電腦、雲端換了錄音）：一場一場下載，打開的那場先（M§117.3）</summary>
    async Task DownloadAudio(string account)
    {
        var pending = Failures.Begin(RoundFailures.Stage.Audio, Db.CloudAudioPendingOf(account), id => $"{id}");
        if (Selected?.Invoke() is { } selected && pending.Remove(selected)) pending.Insert(0, selected);
        foreach (var id in pending)
        {
            try
            {
                if (!await DownloadAudio(id, account)) continue;
                Failures.Succeeded(RoundFailures.Stage.Audio, $"{id}");
            }
            catch (NotReadyException) { }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                // 這場的錄音有問題（伺服器上的檔案壞了、寫不進來）：其他場照樣下載
                if (await StopsRound(e)) throw;
                if (!CarryOn(RoundFailures.Stage.Audio, $"{id}", e)) return;
            }
        }
    }

    /// <summary>
    /// 下載一場的錄音、換上去。回傳 false：這一輪不用（在編輯）。這場還有沒傳的修改也下載：等著下載的是雲端那一份，
    /// 這台自己剪過、還原過的不會在等（那時 audio_local 就清掉了）；不然傳不上去的那場錄音永遠不會來
    /// </summary>
    async Task<bool> DownloadAudio(long id, string account)
    {
        if (UsesAudio(id) || Db.Meeting(id) is not { } meeting
            || Db.CloudMeetingOf(id, account) is not { CloudId: { } cloudId, Revision: { } revision, AudioSha: { } sha }) return false;
        var file = await Download($"api/v1/records/{cloudId}/audio", revision, sha);
        try
        {
            // 下載的這幾分鐘這場刪了、換了錄音、正在編輯：這次的不放，下一輪照新的狀態來
            if (Db.CloudMeetingOf(id, account) is not { AudioLocal: AppDatabase.CloudAudioPending } current || current.CloudId != cloudId || current.AudioSha != sha
                || Db.Meeting(id)?.AudioFile != meeting.AudioFile || UsesAudio(id)) return true;
            await controller.ReplaceAudioFromCloud(id, file, (name, target) =>
                Db.SetCloudAudioFile(id, name, account, cloudId, revision, sha, Signature(target)));
            return true;
        }
        finally { TryDelete(file); }
    }

    /// <summary>這台有這場自己的錄音（不是只在雲端、不是還在等著下載）：錄音檔的簽章（同 audio_local）</summary>
    string? OwnAudio(long id, AppDatabase.CloudMeeting link) =>
        !link.AudioPending && !link.AudioOffloaded && Db.Meeting(id) is { } meeting && controller.Paths.HasAudio(meeting)
            ? Signature(controller.Paths.AudioPath(meeting)) : null;

    /// <summary>編輯會議的畫面正在播、正在剪這份錄音：不能換掉</summary>
    bool UsesAudio(long id) => Settling(id) || controller.AudioInUse?.Invoke(id) == true;

    /// <summary>用了多少（設定頁顯示）。回傳問得到嗎：也用來分辨是網路斷了，還是只有那一場的檔案有問題（StopsRound）</summary>
    async Task<bool> RefreshUsage()
    {
        try
        {
            var response = await Call(HttpMethod.Get, "api/v1/records/usage");
            if (response.Status != 200 || JsonNode.Parse(response.Text) is not JsonObject o) return false;
            CloudUsage = new Usage(o["count"]?.GetValue<int>() ?? 0, o["usedBytes"]?.GetValue<long>() ?? 0, o["quotaBytes"]?.GetValue<long?>());
            return true;
        }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException or JsonException or InvalidOperationException) { return false; }
    }

    // MARK: 檔案

    public static string Sha256(string path)
    {
        using var stream = LocalFiles.OpenShared(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>這台的錄音檔（大小:修改時間）：跟上次傳上去的那份比，換了才重傳</summary>
    public static string? Signature(string path) =>
        new FileInfo(path) is { Exists: true } file ? $"{file.Length}:{new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeSeconds()}" : null;

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>DEBUG 的 cloud state：帳號、開關、階段、每場的同步狀態（標題給測試比對用）</summary>
    public JsonObject DebugState()
    {
        var state = new JsonObject
        {
            ["account"] = Account, ["enabled"] = Enabled, ["synced"] = Counts.Synced, ["pending"] = Counts.Pending,
            ["running"] = Running, ["stuck"] = StuckCount,
            ["phase"] = Current switch
            {
                Phase.Syncing s => $"syncing {s.Done}/{s.Total}",
                Phase.Full f => $"full {f.Used}/{f.Quota}",
                Phase.Failed f => $"failed: {f.Message}",
                _ => "idle",
            },
        };
        if (CloudUsage is { } usage) state["usage"] = new JsonObject { ["count"] = usage.Count, ["used"] = usage.Used, ["quota"] = usage.Quota ?? -1 };
        if (Account is { } account)
            state["meetings"] = new JsonArray(Db.CloudMeetings(account).Select(m =>
            {
                var meeting = Db.Meeting(m.Id);
                return (JsonNode)new JsonObject
                {
                    ["id"] = m.Id, ["title"] = meeting?.DisplayTitle ?? "", ["cloudId"] = m.CloudId ?? "", ["revision"] = m.Revision ?? -1, ["dirty"] = m.Dirty,
                    ["conflict"] = m.Conflict, ["audioSha"] = m.AudioSha ?? "", ["audioLocal"] = m.AudioLocal ?? "", ["audioUsedAt"] = Db.AudioUsedAt(m.Id) ?? "",
                    ["hasAudio"] = meeting is not null && controller.Paths.HasAudio(meeting), ["trashed"] = meeting?.DeletedAt is not null,
                    ["folder"] = (meeting?.FolderId is { } folder) ? Db.FolderPathText(folder) : "",
                };
            }).ToArray());
        return state;
    }
}
