using System.Security.Cryptography;
using System.Text.Json;
using Shiyin.Localization;

namespace Shiyin.Services;

/// <summary>更新失敗記在匿名統計的哪一種（R149.4、M§125.2）；Windows 裝在使用者自己的資料夾，沒有 Mac 的「沒有權限替換」</summary>
public enum UpdateFailure { Busy, Download, Signature, Other }

public sealed class UpdateException(string message, UpdateFailure reason = UpdateFailure.Other) : Exception(message)
{
    public UpdateFailure Reason => reason;
}

/// <summary>
/// 更新檔的說明（design-windows §14.2、D50）：CI 打包後寫「版本、架構、每個套件檔的 SHA-256」，用更新金鑰（ECDSA P-256）簽章，
/// 跟 Release 一起上傳（shiyin-update-win-&lt;架構&gt;.json 和 .sig）。app 內建公鑰，套用前驗證。等於 Mac 的「新版要跟目前同一個簽章身分」
/// </summary>
public sealed record UpdateManifest(string Version, string Arch, IReadOnlyList<UpdateManifest.PackageFile> Files, string? Notes = null)
{
    public sealed record PackageFile(string Name, long Size, string Sha256);

    public static UpdateManifest? Parse(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var files = r.GetProperty("files").EnumerateArray().Select(f => new PackageFile(
                f.GetProperty("name").GetString()!, f.GetProperty("size").GetInt64(), f.GetProperty("sha256").GetString()!.ToLowerInvariant())).ToList();
            var version = r.GetProperty("version").GetString()!;
            var arch = r.GetProperty("arch").GetString()!;
            if (files.Count == 0 || files.Any(f => f.Name.IndexOfAny(['/', '\\', ':']) >= 0 || f.Name.StartsWith('.'))) return null;
            return new UpdateManifest(version, arch, files, r.TryGetProperty("notes", out var n) ? n.GetString() : null);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or NullReferenceException)
        {
            return null;
        }
    }

    public string Json()
    {
        var o = new System.Text.Json.Nodes.JsonObject
        {
            ["version"] = Version, ["arch"] = Arch,
            ["files"] = new System.Text.Json.Nodes.JsonArray(Files.Select(f => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
            {
                ["name"] = f.Name, ["size"] = f.Size, ["sha256"] = f.Sha256,
            }).ToArray()),
        };
        if (Notes is not null) o["notes"] = Notes;
        return o.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}

public static class UpdateSignature
{
    /// <summary>簽 manifest 檔案的原始位元組（DER 格式的 ECDSA P-256、SHA-256），回傳 base64</summary>
    public static string Sign(byte[] manifest, string privateKeyPem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privateKeyPem);
        return Convert.ToBase64String(key.SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    public static bool Verify(byte[] manifest, string signatureBase64, string publicKeyPem)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(publicKeyPem);
            return key.KeySize == 256
                && key.VerifyData(manifest, Convert.FromBase64String(signatureBase64.Trim()), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>產生一把更新金鑰（scripts/windows/update-key.cs 用）：私鑰、公鑰的 PEM</summary>
    public static (string Private, string Public) Generate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key.ExportPkcs8PrivateKeyPem(), key.ExportSubjectPublicKeyInfoPem());
    }
}

/// <summary>Velopack 那一邊（Platform）：找新版、下載、套用並重開</summary>
public interface IUpdatePlatform
{
    string CurrentVersion { get; }
    /// <summary>x64 / arm64</summary>
    string Arch { get; }
    /// <summary>有比較新的版本就回傳版本號和說明；沒有回傳 null</summary>
    Task<(string Version, string? Notes)?> Check(CancellationToken cancel);
    /// <summary>下載新版的套件，回傳下載好的檔案（檔名 → 路徑）</summary>
    Task<IReadOnlyDictionary<string, string>> Download(string version, Action<int> progress, CancellationToken cancel);
    /// <summary>同一個 Release 裡的 shiyin-update-win-&lt;架構&gt;.json 和 .sig</summary>
    Task<(byte[] Manifest, string Signature)> FetchManifest(string version, CancellationToken cancel);
    void DeleteDownloads(string version);
    /// <summary>這一版的更新檔還在（下載、驗證好之後；下載別的版本時 Velopack 可能把它清掉）</summary>
    bool HasDownloaded(string version) => true;
    /// <summary>結束拾音、套用、重新開啟</summary>
    void ApplyAndRestart(string version);
    /// <summary>計量付費連線（行動網路、熱點、漫遊、超過上限）：不在背景下載（R169.4）</summary>
    bool IsMetered => false;
    /// <summary>這台電腦完全沒有網路（沒有任何連上的網路介面）：自動檢查、背景下載不開始，也不算失敗（R169.11）</summary>
    bool IsOffline => false;
    /// <summary>拾音結束後套用、不重新開啟（R169.3）：呼叫完要馬上結束</summary>
    void ApplyOnExit(string version) { }
}

/// <summary>
/// app 內更新（R10.6、M§12；design-windows §14.2）：檢查 → 下載 → 驗證更新金鑰的簽章、版本、架構、SHA-256 → 套用。
/// 自動檢查到的新版先在背景下載、驗證，結束拾音時套用；「重新開啟並更新」套用並重開（R169、M§142）。
/// 錄音中不在背景下載、錄音或工作中不重新開啟；驗證不過就刪掉下載的檔案，舊版完全不受影響。
/// onEvent：匿名統計的次數（R149、M§125.2，AppHost 接到 UsageStats.UpdateEvent）：started、prompted、later、failed 加上原因（FailureKey）、checkFailed。
/// recording：錄音中（busy 是錄音或工作）
/// </summary>
public sealed class Updater(IUpdatePlatform platform, string publicKeyPem, AppSettings settings, Func<bool> busy, Action<string>? onEvent = null, Func<bool>? recording = null)
{
    public abstract record State
    {
        public sealed record Idle : State;
        public sealed record Checking : State;
        public sealed record UpToDate : State;
        public sealed record Available(string Version, string? Notes) : State;
        public sealed record Downloading(int Percent) : State;
        public sealed record Installing : State;
        /// <summary>已經下載、驗證好，結束拾音時套用（M§142.1）</summary>
        public sealed record Ready(string Version, string? Notes) : State;
        public sealed record Failed(string Reason) : State;

        public string Label => this switch
        {
            Checking => L.T("正在檢查…"),
            UpToDate => L.T("已是最新版本"),
            Available a => L.F("有新版本 %@", a.Version),
            Downloading d => L.F("正在下載更新 %lld%%…", (long)d.Percent),
            Installing => L.T("正在準備安裝…"),
            Ready r => L.F("%@ 已經下載好，結束拾音時會自動更新", r.Version),
            Failed f => f.Reason,
            _ => "",
        };
    }

    const string LastCheckedKey = "updateLastChecked";
    /// <summary>下載、驗證好的版本（M§142.6）：當機、強制結束後下次打開時靠它找回來。Velopack 啟動時自動套用關掉了，只套用這一版</summary>
    const string StagedKey = "updateStagedVersion";
    /// <summary>
    /// 啟動時套用過、或結束時已經交給 Velopack 套用的版本：套用失敗、重開還是舊版的話不再試（不然每次打開都重開）；
    /// 結束後馬上又打開時也不會再套用一次（第一個 Update.exe 還在等，第十三次 code review）
    /// </summary>
    const string StartupApplyKey = "updateStartupApplied";

    public State Current { get; private set; } = new State.Idle();
    public event Action? Changed;
    /// <summary>照 R10.6 先問（行動網路、手動檢查遇到錄音中）：版本、說明</summary>
    public event Action<string, string?>? AskToInstall;
    /// <summary>準備好了，問要不要現在重新開啟（R169.2）：版本、說明。錄音、工作中不問，結束了再問；同一版只問一次</summary>
    public event Action<string, string?>? ReadyToRestart;
    /// <summary>這次的下載是使用者按的（主視窗顯示進度、結束前先問；M§142.1）</summary>
    public bool DownloadInForeground { get; private set; }
    /// <summary>正在背景下載、或手動檢查開始的下載（測試等它）</summary>
    public Task? Staging { get; private set; }
    /// <summary>錄音中、工作中多久看一次（測試改短）</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>沒有網路時自動檢查多久再看一次（R169.11）</summary>
    public TimeSpan OfflinePoll { get; init; } = TimeSpan.FromMinutes(1);
    /// <summary>啟動後多久做第一次自動檢查（測試改短）</summary>
    public TimeSpan FirstCheckDelay { get; init; } = TimeSpan.FromSeconds(30);

    string? notes;
    string? offeredVersion;
    /// <summary>已經下載、驗證好的新版（M§142.1）：跟 Current 分開記，檢查更新、下載更新的版本、失敗時 Current 會變，這一版照樣在結束時套用</summary>
    State.Ready? staged;
    public string? StagedVersion => staged?.Version;
    bool waitingInBackground;
    string? backgroundVersion;
    readonly object backgroundGate = new();
    CancellationTokenSource? offerCancel;
    /// <summary>背景下載中按了「下載並更新」：下載好就重新開啟</summary>
    bool relaunchRequested;
    /// <summary>Stage 正在跑（1）：同時只有一個下載</summary>
    int stageRunning;
    /// <summary>這次的「準備好了」是手動檢查、按了「重新開啟並更新」要馬上問的（忙也問）</summary>
    bool offerForced;
    bool Recording => recording?.Invoke() ?? false;

    /// <summary>找到新版時怎麼做（M§142.1，同 Mac 的 Updater.NewVersionAction）</summary>
    public enum NewVersionAction { Nothing, OfferAgain, Stage, WaitThenStage, Ask }

    public static NewVersionAction Decide(string version, string? staged, bool userInitiated, bool recording, bool metered)
    {
        if (staged == version) return userInitiated ? NewVersionAction.OfferAgain : NewVersionAction.Nothing;
        // 錄音中的自動檢查不跳對話框（R169.5）：計量付費連線也等錄完，背景的迴圈那時再看要下載還是先問（第二十一次 code review，同 Mac）
        if (recording && !userInitiated) return NewVersionAction.WaitThenStage;
        // Windows 裝在使用者自己的資料夾，沒有 Mac 的「不能寫入」
        if (metered || recording) return NewVersionAction.Ask;
        return NewVersionAction.Stage;
    }

    /// <summary>套用更新、重開之前做的事（畫面還沒存的字先存起來）：更新器直接結束程式，不會經過「結束拾音」</summary>
    public Func<Task>? BeforeRestart { get; set; }

    void Set(State state)
    {
        Current = state;
        Changed?.Invoke();
    }

    /// <summary>版本號依數字逐段比較，例如 3.0.10 比 3.0.9 新</summary>
    public static bool IsNewer(string candidate, string current)
    {
        static int[] Parts(string v) => v.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var (a, b) = (Parts(candidate), Parts(current));
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var (x, y) = (i < a.Length ? a[i] : 0, i < b.Length ? b[i] : 0);
            if (x != y) return x > y;
        }
        return false;
    }

    /// <summary>啟動 30 秒後檢查一次，之後每小時看看距離上次檢查是否超過 24 小時</summary>
    public async Task RunAutomaticChecks(CancellationToken cancel)
    {
        Restore();
        try
        {
            await Task.Delay(FirstCheckDelay, cancel);
            while (!cancel.IsCancellationRequested)
            {
                var last = settings.Double(LastCheckedKey) is double t ? DateTimeOffset.FromUnixTimeSeconds((long)t) : DateTimeOffset.MinValue;
                // 沒有網路：不檢查，一分鐘後再看（R169.11，同 Mac）
                if (DateTimeOffset.UtcNow - last > TimeSpan.FromHours(24) && !await CheckAutomatically(cancel))
                {
                    await Task.Delay(OfflinePoll, cancel);
                    continue;
                }
                await Task.Delay(TimeSpan.FromHours(1), cancel);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>自動檢查：這台電腦沒有網路、網路剛回來就不檢查，也不算檢查失敗（R169.11）。回傳有沒有檢查</summary>
    public async Task<bool> CheckAutomatically(CancellationToken cancel = default)
    {
        if (platform.IsOffline)
        {
            // 每分鐘會再來一次：只在剛發現沒有網路時寫一行（紀錄是寫檔的）
            if (!skippedOffline) Log.Info("update check skipped: offline");
            skippedOffline = true;
            return false;
        }
        if (skippedOffline)
        {
            // 網路剛回來（介面接上了、DNS 可能還沒好）：這次先不檢查，呼叫的人過一會再來（同 Mac）
            skippedOffline = false;
            Log.Info("update check deferred: network just back");
            return false;
        }
        await Check(userInitiated: false, cancel);
        return true;
    }

    /// <summary>
    /// 背景的檢查、下載失敗是不是因為斷線（R169.11，同 Mac 的 Updater.isNetworkPause）：失敗的時候這台電腦沒有網路，不是更新壞了，不記進統計的失敗。
    /// 只算連線類的：連不到、逾時、連線中斷（HttpIOException，或 IOException 裡面是 SocketException）。
    /// 其他的 IOException（磁碟滿了、讀不到下載好的檔案）、驗證不過（UpdateException）照樣算；使用者按的也照樣算。
    /// Windows 不另外看「睡著過」：這裡的統計沒有睡眠造成的失敗（design-windows §14.2）
    /// </summary>
    public static bool IsNetworkPause(Exception e, bool userInitiated, bool offline) =>
        !userInitiated && offline && e is HttpRequestException or OperationCanceledException or HttpIOException
            or IOException { InnerException: System.Net.Sockets.SocketException };

    /// <summary>上一次自動檢查因為沒有網路沒做（R169.11）</summary>
    bool skippedOffline;

    public async Task Check(bool userInitiated, CancellationToken cancel = default)
    {
        if (JoinRunningDownload(userInitiated)) return;
        // 已經下載好的新版（staged 欄位）：檢查失敗、沒有更新的版本時照樣是準備好（M§142.1）。
        // 每次用都讀最新的：檢查的期間設定頁按的下載可能做完了（第十五次 code review，同 Mac）
        try
        {
            Set(new State.Checking());
            var found = await platform.Check(cancel);
            settings.Set(LastCheckedKey, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            // 檢查的期間別的地方開始下載了（設定頁按了、背景的迴圈）：不要蓋掉下載中的狀態，不然會再下載一次
            if (JoinRunningDownload(userInitiated)) return;
            if (found is not { } f || !IsNewer(f.Version, platform.CurrentVersion))
            {
                Set(staged ?? (State)new State.UpToDate());
                // 手動檢查、已經下載好了：再問一次（R169.6，同 Mac）
                if (userInitiated && staged is not null) Offer(staged.Version, force: true);
                return;
            }
            notes = f.Notes;
            switch (Decide(f.Version, staged?.Version, userInitiated, Recording, platform.IsMetered))
            {
                case NewVersionAction.Nothing:
                    Set(staged!);
                    break;
                case NewVersionAction.OfferAgain:
                    Set(staged!);
                    Offer(staged!.Version, force: true);
                    break;
                case NewVersionAction.Stage when userInitiated:
                    Set(new State.Available(f.Version, f.Notes));
                    // 不等下載完：設定頁、主視窗馬上看得到進度
                    Staging = Stage(f.Version, foreground: true, relaunch: false, default);
                    break;
                case NewVersionAction.Stage or NewVersionAction.WaitThenStage:
                    Set(new State.Available(f.Version, f.Notes));
                    Staging = Background(f.Version);
                    break;
                case NewVersionAction.Ask:
                    // 先問了：等錄音結束的背景下載不再自己開始（第十九次 code review，同 Mac）
                    lock (backgroundGate) backgroundVersion = null;
                    Set(new State.Available(f.Version, f.Notes));
                    // 「詢問」在跳出對話框的地方記（App.AskToUpdate），這裡不再記一次
                    AskToInstall?.Invoke(f.Version, f.Notes);
                    break;
            }
        }
        // 呼叫的人取消的才不算失敗；HttpClient 逾時也是 OperationCanceledException，要當成檢查失敗，不然狀態停在「正在檢查」、
        // 背景的迴圈一直等檢查完（第十四次 code review）
        catch (Exception e) when (e is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            // 自動檢查失敗不跳視窗打擾使用者，只顯示在設定裡；已經下載好的新版照樣結束時套用。
            // 檢查的期間別的地方開始下載了：不蓋掉下載中的狀態（同上）
            if (!JoinRunningDownload(userInitiated))
            {
                Set(staged ?? (State)new State.Failed(e.Message));
                if (userInitiated && staged is not null) Offer(staged.Version, force: true);
            }
            // 自動檢查失敗的時候沒有網路：不記檢查失敗（R169.11）
            if (IsNetworkPause(e, userInitiated, platform.IsOffline))
            {
                Log.Info("update check paused: no network");
                return;
            }
            onEvent?.Invoke("checkFailed");
            Log.Error($"update check failed: {e.GetType().Name}");
        }
    }

    /// <summary>自動檢查找到的新版在背景下載（M§142.2）：錄音中等錄完；下載中開始錄音就停下來，錄完重新下載</summary>
    async Task Background(string version)
    {
        // 等錄音結束的期間又檢查到更新的版本：迴圈每一圈讀最新的，不下載舊的那一版（同 Mac）。
        // 迴圈在執行緒池、檢查在 UI 執行緒：旗標和版本一起鎖，結束前再看一次有沒有更新的版本（第十四次 code review）
        lock (backgroundGate)
        {
            backgroundVersion = version;
            if (waitingInBackground) return;
            waitingInBackground = true;
        }
        var waitedForNetwork = false;
        try
        {
            while (true)
            {
                // 錄音中、正在檢查（檢查完會決定要不要下載）：等
                if (Recording || Current is State.Checking) { await Task.Delay(Poll); continue; }
                lock (backgroundGate)
                {
                    // 檢查決定先問了（清掉了）：不再自己下載（第十九次 code review）
                    if (backgroundVersion is null) { waitingInBackground = false; return; }
                    version = backgroundVersion;
                }
                // 沒有網路：不開始下載、不算失敗，同等錄音結束（R169.11，同 Mac）
                if (platform.IsOffline && Current is not (State.Downloading or State.Installing) && staged?.Version != version)
                {
                    waitedForNetwork = true;
                    await Task.Delay(Poll);
                    continue;
                }
                // 網路剛回來：再等一輪，回頭全部重看（同 Mac）
                if (waitedForNetwork)
                {
                    waitedForNetwork = false;
                    await Task.Delay(Poll);
                    continue;
                }
                // 等錄音的期間換成計量付費連線：不在背景下載，改成先問（R169.4，同 Mac）
                if (platform.IsMetered && Current is not (State.Downloading or State.Installing) && staged?.Version != version)
                {
                    lock (backgroundGate) { backgroundVersion = null; waitingInBackground = false; }
                    Set(new State.Available(version, notes));
                    AskToInstall?.Invoke(version, notes);
                    return;
                }
                // 等的期間別的地方（手動檢查、下載並更新）已經開始或做完了
                var done = Current is State.Downloading or State.Installing || staged?.Version == version
                    || await Stage(version, foreground: false, relaunch: false, default) != Interrupted;
                if (!done) continue;
                lock (backgroundGate)
                {
                    if (backgroundVersion is not { } latest || latest == version || !IsNewer(latest, version))
                    {
                        waitingInBackground = false;
                        return;
                    }
                }
                await Task.Delay(Poll);
            }
        }
        catch
        {
            lock (backgroundGate) waitingInBackground = false;
            throw;
        }
    }

    const string Interrupted = "\u0001interrupted";

    /// <summary>「下載並更新」（主視窗的詢問、設定頁的按鈕）：下載、驗證，接著套用並重開（R10.6）。失敗回傳原因（也會寫進 Current）</summary>
    public Task<string?> Install(string version, CancellationToken cancel = default) => Stage(version, foreground: true, relaunch: true, cancel);

    /// <summary>
    /// 下載、驗證（M§142.2）。準備好之後 relaunch 的直接重開，其他的等錄音、工作都結束再問（R169.2）。
    /// 失敗回傳原因；背景下載被錄音停下來回傳 Interrupted
    /// </summary>
    async Task<string?> Stage(string version, bool foreground, bool relaunch, CancellationToken cancel)
    {
        // 已經在下載（例如設定頁按了、主視窗的詢問又按一次、背景的下載）就不再下載一次；
        // 使用者按的接手這次下載：看得到進度、下載好照按的重新開啟（同 Mac）。
        // 背景的迴圈在執行緒池、按鈕在 UI 執行緒，看狀態再設狀態不是一步：用旗標確保同時只有一個（第十二次 code review）
        if (Interlocked.CompareExchange(ref stageRunning, 1, 0) != 0)
        {
            if (foreground && !DownloadInForeground) { DownloadInForeground = true; Changed?.Invoke(); }
            if (relaunch) relaunchRequested = true;
            return null;
        }
        try { return await StageOnce(version, foreground, relaunch, cancel); }
        finally
        {
            relaunchRequested = false;
            Volatile.Write(ref stageRunning, 0);
        }
    }

    async Task<string?> StageOnce(string version, bool foreground, bool relaunch, CancellationToken cancel)
    {
        if (staged is { } ready && ready.Version == version)
        {
            Set(ready);
            if (relaunch) return await RestartOrOffer(ready.Version);
            if (foreground) Offer(ready.Version, force: true);
            return null;
        }
        onEvent?.Invoke("started");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var interrupted = false;
        try
        {
            if (relaunch && busy()) throw new UpdateException(L.T("錄音或轉錄、整理進行中，完成後再更新"), UpdateFailure.Busy);
            if (!IsNewer(version, platform.CurrentVersion)) throw new UpdateException(L.T("更新檔的版本沒有比較新"));
            DownloadInForeground = foreground;
            Set(new State.Downloading(0));
            // Velopack 的回呼同一個百分比會來好幾次：變了才通知，畫面不用一直重畫（R10.6）。背景下載中開始錄音就停下來（R169.5）
            // 「使用者按的」讀 DownloadInForeground：背景下載中手動檢查會把它改成 true（Check），參數是開始時的值
            var files = await platform.Download(version, p =>
            {
                if (!DownloadInForeground && Recording && !stop.IsCancellationRequested) { interrupted = true; stop.Cancel(); }
                if (Current != new State.Downloading(p)) Set(new State.Downloading(p));
            }, stop.Token);
            // 錄音停下載的取消晚到、下載已經完成：這次的檔案照用，後面不用已經取消的 stop（不然驗證失敗會被當成被錄音停下）
            var token = stop.Token;
            if (interrupted && stop.IsCancellationRequested) { interrupted = false; token = cancel; }
            if (!DownloadInForeground && Recording) { interrupted = true; throw new OperationCanceledException(); }
            Set(new State.Installing());
            var (manifestBytes, signature) = await platform.FetchManifest(version, token);
            await Verify(manifestBytes, signature, version, files, token);
            var asked = DownloadInForeground;
            var relaunchNow = relaunch || relaunchRequested;
            DownloadInForeground = false;
            relaunchRequested = false;
            staged = new State.Ready(version, notes);
            settings.Set(StagedKey, version);
            Set(staged);
            Log.Info($"update {version} staged");
            if (relaunchNow) return await RestartOrOffer(version);
            // 下載好時正在錄音、轉錄、整理：手動開始的也等結束再問（R169.2）
            Offer(version, force: asked, waitIfBusy: true);
            return null;
        }
        catch (Exception e)
        {
            var asked = DownloadInForeground;
            DownloadInForeground = false;
            relaunchRequested = false;
            // Velopack 自己的例外也要接住：不然狀態停在「正在下載」，這次執行都不能再更新，統計也漏記（R149.4）
            platform.DeleteDownloads(version);
            // 下載更新的版本時 Velopack 可能清掉了之前下載好的：不在了就不能再說「準備好了」
            if (staged is { } kept && !platform.HasDownloaded(kept.Version)) ForgetStaged();
            if (interrupted)
            {
                Log.Info("update download paused for recording");
                Set(new State.Available(version, notes));
                return Interrupted;
            }
            // 呼叫的人取消的才算取消；HttpClient 逾時也是 OperationCanceledException，算下載失敗
            var canceled = e is OperationCanceledException && cancel.IsCancellationRequested;
            var reason = canceled ? L.T("已取消更新，舊版沒有改動") : e.Message;
            // 下載更新的版本失敗：之前下載好的照樣是準備好（錯誤由呼叫的人提示）
            Set(staged ?? (State)new State.Failed(reason));
            // 取消的不算失敗（R149.1）；其他的記 failed 和原因（R149.4）
            var paused = false;
            if (!canceled)
            {
                var key = FailureKey(e);
                // 背景下載失敗的時候沒有網路：不記失敗（R169.11）；下面照樣約一小時後再試（那時沒有網路會等網路回來）
                paused = IsNetworkPause(e, asked, platform.IsOffline);
                if (!paused)
                {
                    onEvent?.Invoke("failed");
                    onEvent?.Invoke(key);
                }
                // 背景下載連不到、中斷：約一小時後每小時的檢查再試（M§142.2）；簽章、SHA-256 不符的等 24 小時
                if (!asked && key == "failedDownload" && e is not UpdateException)
                    settings.Set(LastCheckedKey, DateTimeOffset.UtcNow.AddHours(-23).ToUnixTimeSeconds());
            }
            if (paused) Log.Info("update download paused: no network");
            else Log.Error($"update failed: {e.GetType().Name}");
            return reason;
        }
    }

    void ForgetStaged()
    {
        staged = null;
        settings.Remove(StagedKey);
        settings.Remove(StartupApplyKey);
    }

    /// <summary>
    /// 「準備好了」打開前再看一次（R169.2）：主視窗收著時會等到打開才問，那時可能在錄音、轉錄、整理。
    /// 手動檢查、按了「重新開啟並更新」的照樣馬上問
    /// </summary>
    public bool HoldReadyPrompt => !offerForced && busy();

    /// <summary>先不問的「準備好了」：等不忙了再問（同一版也再問）</summary>
    public void OfferWhenIdle(string version) => Offer(version, force: true, waitIfBusy: true);

    /// <summary>
    /// 正在下載（背景的、使用者按的）時回傳 true，檢查不要動狀態；手動檢查的話改成使用者按的（R169.6，同 Mac 的 joinRunningDownload）：
    /// 主視窗看得到進度、結束前會問。檢查開始前、檢查的期間、失敗時都可能遇到
    /// </summary>
    bool JoinRunningDownload(bool userInitiated)
    {
        if (Current is not (State.Downloading or State.Installing)) return false;
        if (userInitiated && !DownloadInForeground) { DownloadInForeground = true; Changed?.Invoke(); }
        return true;
    }

    /// <summary>
    /// 打開拾音時、主視窗出來之前（M§142.6）：上次下載、驗證好卻沒套用成就先套用、重新打開，回傳 true（這個程序馬上會結束）。
    /// Windows 關機、登出時拾音直接被結束，不會經過「結束拾音」（Mac 的 applicationWillTerminate 關機時也會跑），
    /// 只能在下次打開時換。同一版只試一次：套用失敗、重開還是舊版的話照舊結束時套用
    /// </summary>
    public bool ApplyLeftoverAtStartup()
    {
        if (settings.String(StagedKey) is not { } version) return false;
        if (!IsNewer(version, platform.CurrentVersion) || !platform.HasDownloaded(version))
        {
            ForgetStaged();
            return false;
        }
        if (settings.String(StartupApplyKey) == version) return false;
        settings.Set(StartupApplyKey, version);
        settings.Flush();
        try
        {
            Log.Info($"update {version} applied at startup");
            platform.ApplyAndRestart(version);
            return true;
        }
        catch (Exception e)
        {
            Log.Error($"apply at startup failed: {e.GetType().Name}");
            return false;
        }
    }

    /// <summary>
    /// 啟動時找回上次下載、驗證好的版本（M§142.6，同 Mac 的 restore）：當機、強制結束時沒套用成，這次結束再套用。
    /// 已經是這一版（套用過了）、更新檔不在了就忘掉
    /// </summary>
    public void Restore()
    {
        if (settings.String(StagedKey) is not { } version) return;
        if (IsNewer(version, platform.CurrentVersion) && platform.HasDownloaded(version))
        {
            staged = new State.Ready(version, null);
            // 上次問過了，這次不再主動問；結束時照樣套用（同 Mac）
            offeredVersion = version;
            if (Current is State.Idle or State.UpToDate or State.Failed) Set(staged);
            Log.Info($"update {version} restored");
        }
        else ForgetStaged();
    }

    /// <summary>準備好了：等錄音、工作都結束再問（R169.2）。force 是手動檢查、按了「下載並更新」：已經問過也再問，忙也馬上問</summary>
    void Offer(string version, bool force, bool waitIfBusy = false)
    {
        if (!force && offeredVersion == version) return;
        // 同時只等一個：新的詢問取代還在等忙完的舊詢問（同 Mac 的 offerTask），同一版不會問兩次
        offerCancel?.Cancel();
        var cancel = (offerCancel = new CancellationTokenSource()).Token;
        _ = Task.Run(async () =>
        {
            while ((!force || waitIfBusy) && busy())
            {
                await Task.Delay(Poll);
                if (cancel.IsCancellationRequested) return;
            }
            if (cancel.IsCancellationRequested || (!force && offeredVersion == version)) return;
            if (staged is not { } r || r.Version != version) return;
            offerForced = force && !waitIfBusy;
            offeredVersion = version;
            onEvent?.Invoke("prompted");
            ReadyToRestart?.Invoke(r.Version, r.Notes);
        });
    }

    /// <summary>按了「下載並更新」、下載好了：可以的話直接重開，不行（下載中開始了錄音、工作）就等結束再問</summary>
    async Task<string?> RestartOrOffer(string version)
    {
        if (await RestartNow() is null) return null;
        Offer(version, force: false);
        return null;
    }

    /// <summary>「重新開啟並更新」（M§142.3）：套用並重開。錄音、工作中不重開，回傳要提示的字</summary>
    public async Task<string?> RestartNow()
    {
        if (staged is not { } r) return null;
        // 下載更新的版本時 Velopack 可能清掉了這一版的更新檔：不然按了不會重開、也沒有任何訊息
        if (!platform.HasDownloaded(r.Version))
        {
            ForgetStaged();
            if (Current is State.Ready) Set(new State.Idle());
            return L.T("新版的更新檔不在了，下次檢查更新時會重新下載");
        }
        if (busy()) return L.T("錄音或轉錄、整理結束後再重新開啟；不然結束拾音時也會自動更新");
        if (BeforeRestart is { } before) await before();
        platform.ApplyAndRestart(r.Version);
        return null;
    }

    /// <summary>結束拾音時（App.Quit 存好、停好工作之後，M§142.6）：有下載好的新版就交給 Velopack 在結束後套用、不重開</summary>
    public void ApplyOnExit()
    {
        // 背景下載、等錄音結束的時候結束：下次打開 30 秒後就再檢查、下載（R169.8），不等 24 小時
        if (staged is null && (Current is State.Downloading or State.Installing || waitingInBackground))
            settings.Set(LastCheckedKey, DateTimeOffset.UtcNow.AddHours(-24).ToUnixTimeSeconds());
        if (staged is not { } r) return;
        try
        {
            platform.ApplyOnExit(r.Version);
            settings.Set(StartupApplyKey, r.Version);
            settings.Flush();
            Log.Info($"update {r.Version} will be applied on exit");
        }
        catch (Exception e) { Log.Error($"apply on exit failed: {e.GetType().Name}"); }
    }

    /// <summary>「稍後」（R149）</summary>
    public void Later() => onEvent?.Invoke("later");

    /// <summary>更新失敗記在匿名統計的哪一種（R149.4、M§125.2）：連不到、下載中斷、逾時、SHA-256 不符都算下載；鍵同 Mac 的 UsageStats.UpdateFailure</summary>
    public static string FailureKey(Exception e) => e switch
    {
        UpdateException { Reason: UpdateFailure.Busy } => "failedBusy",
        UpdateException { Reason: UpdateFailure.Download } => "failedDownload",
        UpdateException { Reason: UpdateFailure.Signature } => "failedSignature",
        UpdateException => "failedOther",
        HttpRequestException or IOException or OperationCanceledException => "failedDownload",
        _ => "failedOther",
    };

    /// <summary>簽章、版本、架構、每個套件檔的 SHA-256 都要對</summary>
    public async Task Verify(byte[] manifestBytes, string signature, string version, IReadOnlyDictionary<string, string> files, CancellationToken cancel)
    {
        if (!UpdateSignature.Verify(manifestBytes, signature, publicKeyPem))
            throw new UpdateException(L.F("新版的簽章跟目前的拾音不符，拒絕安裝（%@）", L.T("更新金鑰不符")), UpdateFailure.Signature);
        var manifest = UpdateManifest.Parse(manifestBytes) ?? throw new UpdateException(L.T("更新資訊的格式不對"));
        if (manifest.Version != version || !IsNewer(manifest.Version, platform.CurrentVersion))
            throw new UpdateException(L.T("更新檔的版本沒有比較新"));
        if (!string.Equals(manifest.Arch, platform.Arch, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException(L.T("更新資訊的格式不對"));
        foreach (var (name, path) in files)
        {
            var expected = manifest.Files.FirstOrDefault(f => f.Name == name) ?? throw new UpdateException(L.T("更新資訊的格式不對"));
            if (new FileInfo(path).Length != expected.Size || await ModelStore.Sha256(path, cancel) != expected.Sha256)
                throw new UpdateException(L.T("下載的檔案驗證失敗（SHA-256 不符），已刪除"), UpdateFailure.Download);
        }
        if (files.Count == 0) throw new UpdateException(L.T("更新檔裡找不到拾音"));
    }
}
