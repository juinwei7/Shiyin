using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Transcribe;
using Shiyin.Whisper;

namespace Shiyin.Services;

/// <summary>
/// 用企業伺服器轉錄（M§36.3、R50、design-windows §12.11）：寫成 16-bit WAV → 建工作 → 分塊上傳（可以接著傳）→ 等結果；
/// 伺服器上的工作等 JobRunner 把逐字稿存好才刪（Remove）。
/// Windows 的說話者辨識也交給伺服器（同一個模型，聲紋直接用伺服器算的，沒有 NVIDIA 的電腦不用自己跑）。
/// 連不上、伺服器忙、登入失效時不算失敗：一直等、自動再試（R50.5、R49.4），使用者可以按「改在這台電腦轉錄」
/// </summary>
public sealed class ServerTranscriber(EnterpriseServer server)
{
    /// <summary>使用者按了「改在這台電腦轉錄」；Automatic 是連不上太久自動改的（R93、M§67）</summary>
    public sealed class SwitchToLocalException(bool automatic = false) : Exception
    {
        public bool Automatic { get; } = automatic;
    }

    /// <summary>連不上（網路、伺服器出錯）連續這麼久就自動改在這台電腦轉錄（R93、M§67）</summary>
    public static readonly TimeSpan DefaultAutoLocalAfter = TimeSpan.FromMinutes(10);

    /// <summary>伺服器轉錄失敗（例如錄音太長）：不是暫時的問題，工作算失敗</summary>
    public sealed class FailedException(string message) : Exception(message);

    /// <summary>
    /// 這場會議比拾音雲端方案的單場上限長（quota_exceeded 的 maxMeetingMinutes，R136.7，同 Mac）：等也不會變，不佔著轉錄線，
    /// 工作直接失敗；會議頁給「改在這台電腦轉錄」「升級方案…」「重試」（ErrorKind ServerTranscriber.tooLong）
    /// </summary>
    public sealed class TooLongException(string message) : Exception(message), ILogSummary
    {
        public const string Kind = AppDatabase.TooLong;
        public string LogSummary => Kind;
    }

    public const int ChunkSize = 8 * 1024 * 1024;
    /// <summary>伺服器上的工作不見了（過期、被取消、不認得的狀態）最多重建幾次（M§36.3，同 Mac）：超過算失敗，不會一直重傳</summary>
    public const int MaxRecreations = 2;
    /// <summary>伺服器給的時間的上限（M§36.2，同 Mac）：一天的錄音再多一成（24 × 3600 × 1.1 秒）。超過的段落、接縫不收</summary>
    public const double MaxSeconds = 95_040;
    /// <summary>伺服器給的說話者編號只接受 1～64（M§36.2）：資料庫照最大的編號一個一個建說話者</summary>
    public const int MaxSpeaker = 64;

    public Action<string> Stage { get; init; } = _ => { };
    /// <summary>0～1：上傳 0～0.1、伺服器轉錄 0.1～1</summary>
    public Action<double> Progress { get; init; } = _ => { };
    public Func<bool> ShouldContinue { get; init; } = () => true;
    public Func<bool> SwitchToLocal { get; init; } = () => false;
    /// <summary>伺服器的狀態（null：伺服器的部分做完了）</summary>
    public Action<ServerNote?> OnServer { get; init; } = _ => { };
    /// <summary>伺服器的工作 id 換了（建立、重建、放棄）：JobRunner 記進工作的 payload，app 重開時接著做。拿到結果時不清（存好逐字稿才刪）</summary>
    public Action<string?> OnRemoteId { get; init; } = _ => { };
    /// <summary>只去拿已經送出的工作、不重新上傳（公司後來關掉伺服器轉錄，R50.9）：伺服器上那份不見了、被拒絕、轉錄失敗時改在這台電腦轉</summary>
    public bool CollectOnly { get; init; }
    /// <summary>測試縮短等待</summary>
    public Func<int, TimeSpan> RetryDelay { get; init; } = attempt => TimeSpan.FromSeconds(Math.Min(300, 30 * (1 << Math.Min(attempt - 1, 4))));
    public TimeSpan PollRunning { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan PollQueued { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>伺服器收齊了、狀態還是上傳中時多久再問一次（M§36.2，同 Mac）；測試縮短</summary>
    public TimeSpan PollSettled { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>伺服器收齊了、狀態還是上傳中連續幾次（每 3 秒一次，約 2 分鐘）就當成工作不見了、重新建一個（同 Mac）</summary>
    public const int MaxSettledPolls = 40;
    /// <summary>拾音雲端的額度用完時多久再問一次（R136.7：升級了就接著轉）；測試縮短</summary>
    public TimeSpan QuotaRetry { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>連不上連續多久自動改本機（JobRunner 給；DEBUG 的 --set serverAutoLocalSeconds 改短，測試也改短）</summary>
    public TimeSpan AutoLocalAfter { get; init; } = DefaultAutoLocalAfter;

    /// <summary>RemoteId：伺服器上的工作。逐字稿存好了才刪（M§36.3），中途結束 app 的話下次直接再拿結果、不用重傳</summary>
    public sealed record Result(TranscriptionResult Transcription, string TranscribedWith, string? RemoteId = null);

    // MARK: WAV

    /// <summary>16 kHz、16-bit、單聲道的 WAV（伺服器只收這種，D120）；回傳大小和 SHA-256</summary>
    public static (long Bytes, string Sha256) WriteWav(float[] samples, string path)
    {
        var dataBytes = samples.Length * 2;
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var header = new byte[44];
        void Put(int offset, string text) => Encoding.ASCII.GetBytes(text).CopyTo(header, offset);
        Put(0, "RIFF"); BitConverter.TryWriteBytes(header.AsSpan(4), 36 + dataBytes); Put(8, "WAVE");
        Put(12, "fmt "); BitConverter.TryWriteBytes(header.AsSpan(16), 16); BitConverter.TryWriteBytes(header.AsSpan(20), (short)1);
        BitConverter.TryWriteBytes(header.AsSpan(22), (short)1); BitConverter.TryWriteBytes(header.AsSpan(24), 16000);
        BitConverter.TryWriteBytes(header.AsSpan(28), 32000); BitConverter.TryWriteBytes(header.AsSpan(32), (short)2);
        BitConverter.TryWriteBytes(header.AsSpan(34), (short)16); Put(36, "data"); BitConverter.TryWriteBytes(header.AsSpan(40), dataBytes);
        file.Write(header);
        sha.AppendData(header);
        var block = new byte[160_000 * 2];
        for (var index = 0; index < samples.Length; index += 160_000)
        {
            var end = Math.Min(index + 160_000, samples.Length);
            for (var i = index; i < end; i++)
            {
                var v = Math.Clamp(samples[i], -1f, 1f) * 32767f;
                BitConverter.TryWriteBytes(block.AsSpan((i - index) * 2), (short)MathF.Round(v));
            }
            var length = (end - index) * 2;
            file.Write(block, 0, length);
            sha.AppendData(block, 0, length);
        }
        return (44 + (long)dataBytes, Convert.ToHexStringLower(sha.GetHashAndReset()));
    }

    // MARK: 流程

    /// <summary>回傳 null 表示被取消（伺服器上的工作也刪掉）。拿到結果時伺服器上的工作還在（Result.RemoteId），呼叫的人存好逐字稿再 Remove</summary>
    public async Task<Result?> Transcribe(string wav, long bytes, string sha256, TranscriptionOptions options, string? remoteId, CancellationToken cancel)
    {
        var id = remoteId;
        var waited = 0;
        var rejected = 0;
        var recreations = 0;
        // 伺服器說收齊了、狀態還是上傳中的次數
        var settledPolls = 0;
        // 正在顯示「多久後再試」
        var waiting = false;
        // 從什麼時候開始連續連不上（R93）、伺服器收到錄音的哪裡
        DateTime? unreachableSince = null;
        long received = 0;
        // 真的有進展才從頭算。只看問不問得到狀態的話，網路只擋上傳（不收 PATCH、擋大的請求）、或轉好了拿不到結果時，
        // 每一輪都問得到，10 分鐘永遠算不到、一直隔 30 秒重送同一塊（同 Mac）
        void Moved() { unreachableSince = null; waited = 0; }
        void MovedTo(long offset) { if (offset > received) { received = offset; Moved(); } }
        // 伺服器上的工作不見了：重新建一個、從頭上傳；一直不見就算失敗（只去拿的改在這台電腦轉）
        void Lost()
        {
            id = null;
            received = 0;
            OnRemoteId(null);
            if (++recreations <= MaxRecreations) return;
            Log.Error($"enterprise job lost {recreations} times, giving up");
            if (CollectOnly) throw new SwitchToLocalException();
            throw new FailedException(server.Named(L.T("企業伺服器一直沒有留住這場的轉錄工作"), ServerNames.CloudBusy));
        }
        OnServer(new ServerNote(""));
        try
        {
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (!ShouldContinue()) { await Delete(id); return null; }
                if (SwitchToLocal()) { await Delete(id); OnRemoteId(null); throw new SwitchToLocalException(); }
                // 登出了（R49.5）：轉錄改回這台電腦，不是停著等重新登入（登入失效的才等）
                if (server.IsSignedOut) { OnRemoteId(null); throw new SwitchToLocalException(); }
                try
                {
                    if (id is null)
                    {
                        // 只去拿（R50.9）：伺服器上那份不見了（過期、被取消）就改在這台電腦轉，不再上傳到不提供轉錄的伺服器
                        if (CollectOnly) throw new SwitchToLocalException();
                        id = await Create(bytes, sha256, options, cancel);
                        OnRemoteId(id);
                    }
                    var state = await Status(id, cancel);
                    if (waiting) { OnServer(new ServerNote("")); waiting = false; }
                    if (state.Status is not ("uploading" or "done")) Moved();
                    switch (state.Status)
                    {
                        case "uploading":
                            var sent = await Upload(id, wav, bytes, MovedTo, cancel);
                            Moved();
                            switch (sent)
                            {
                                case false:
                                    // 伺服器說收到的檔案不對，從頭再傳；連續兩次就放棄
                                    received = 0;
                                    if (++rejected > 2)
                                        throw new FailedException(server.Named(L.T("錄音一直沒辦法完整傳到企業伺服器"), L.T("錄音上傳沒有完成，請稍後再試")));
                                    break;
                                case null:
                                    // 伺服器收齊了、狀態還是上傳中（驗證整個檔時連線斷了，伺服器可能一直停在這裡）：隔 3 秒再問，
                                    // 約 2 分鐘還是這樣就當成工作不見了、重新建一個，不會一直快速重問（同 Mac）
                                    if (++settledPolls > MaxSettledPolls)
                                    {
                                        settledPolls = 0;
                                        await Delete(id);
                                        Lost();
                                        continue;
                                    }
                                    await Task.Delay(PollSettled, cancel);
                                    break;
                                case true:
                                    settledPolls = 0;
                                    break;
                            }
                            break;
                        case "queued" or "running":
                            recreations = 0;
                            Report(state);
                            await Task.Delay(state.Status == "running" ? PollRunning : PollQueued, cancel);
                            break;
                        case "done":
                            Progress(1);
                            try { return await Fetch(id, cancel) with { RemoteId = id }; }
                            catch (WhisperException e) when (e.Kind == WhisperErrorKind.Empty)
                            {
                                // 沒有內容：同下面的 failed，伺服器上那份刪掉，不要留到過期、重試時又拿到同一份
                                await Delete(id);
                                OnRemoteId(null);
                                throw;
                            }
                        case "failed":
                            await Delete(id);
                            OnRemoteId(null);
                            if (state.ErrorKind == "empty") throw new WhisperException(WhisperErrorKind.Empty);
                            if (CollectOnly) throw new SwitchToLocalException();
                            throw new FailedException(state.ErrorMessage ?? server.Named(L.T("企業伺服器轉錄失敗"), ServerNames.CloudBusy));
                        default:
                            // 取消、過期（伺服器清掉了）、不認得的狀態
                            Lost();
                            break;
                    }
                }
                catch (EnterpriseException e) when (e.ServerKind == "not_found")
                {
                    Lost();
                }
                catch (EnterpriseException e) when (e.IsQuota && e.Quota?.Limit == "maxMeetingMinutes")
                {
                    // 比方案的單場上限長：不停著等（後面的會議照常轉），使用者決定改在這台電腦轉或升級方案後重試
                    await Delete(id);
                    OnRemoteId(null);
                    throw new TooLongException(e.Message);
                }
                catch (EnterpriseException e) when (e.IsTemporary || e.IsSetupProblem || e.IsQuota)
                {
                    // 連不上（網路、伺服器出錯）連續太久：自動改在這台電腦轉錄（R93）；伺服器忙、登入失效、雲端的額度用完（R136.7）照舊等
                    TimeSpan? limit = null;
                    if (IsUnreachable(e))
                    {
                        var since = unreachableSince ??= DateTime.UtcNow;
                        var left = AutoLocalAfter - (DateTime.UtcNow - since);
                        if (left <= TimeSpan.Zero)
                        {
                            await Delete(id);
                            OnRemoteId(null);
                            Log.Info($"enterprise server unreachable for {(int)AutoLocalAfter.TotalSeconds}s, switching to local transcription");
                            throw new SwitchToLocalException(automatic: true);
                        }
                        limit = left;
                    }
                    else unreachableSince = null;
                    waited++;
                    waiting = true;
                    await WaitForServer(e, waited, cancel, limit);
                }
                catch (EnterpriseException e)
                {
                    await Delete(id);
                    OnRemoteId(null);
                    // 只去拿（R50.9）：伺服器拒絕了（例如公司關掉了轉錄）就改在這台電腦轉
                    if (CollectOnly) throw new SwitchToLocalException();
                    throw new FailedException(e.Message);
                }
            }
        }
        finally { OnServer(null); }
    }

    /// <summary>
    /// 等伺服器（R50.5）：30 秒、1 分鐘、2 分鐘…最長 5 分鐘再試；登入失效時等使用者重新登入（每 5 秒看一次）；
    /// 雲端的額度用完（R136.7）一分鐘再問一次，說明是用了多少、哪天重算，旁邊多「升級方案…」（不自動改本機，使用者選）
    /// </summary>
    async Task WaitForServer(EnterpriseException failure, int attempt, CancellationToken cancel, TimeSpan? limit = null)
    {
        var setup = failure.IsSetupProblem;
        var delay = failure.IsQuota ? QuotaRetry : setup ? TimeSpan.FromSeconds(5) : RetryDelay(attempt);
        // 快到自動改本機的時間（R93）時只等到那時候（無條件進位到秒、至少 1 秒，同 Mac）
        if (limit is { } l && TimeSpan.FromSeconds(Math.Max(1, Math.Ceiling(l.TotalSeconds))) is var cap && cap < delay) delay = cap;
        var seconds = (long)delay.TotalSeconds;
        var cloud = server.IsCloud;
        var text = setup || failure.IsQuota ? failure.Message
            // 拾音雲端：忙、出錯、連不上都是中性的說法；沒有網路時照實說（R164、M§109.8）
            : cloud ? NetworkStatus.IsOffline ? L.T("目前沒有網路，連上後會自動再試") : L.F("拾音雲端忙碌中，%lld 秒後自動再試", seconds)
            : failure.ServerKind == "busy" ? L.F("等企業伺服器：伺服器忙，%lld 秒後再試", seconds)
            : failure.Kind == EnterpriseFailure.Server ? L.F("等企業伺服器：伺服器出錯，%lld 秒後再試", seconds)
            : L.F("等企業伺服器：連不上，%lld 秒後再試", seconds);
        OnServer(new ServerNote(text, Waiting: true, Quota: failure.IsQuota));
        Stage(server.Named(L.T("等企業伺服器"), L.T("等拾音雲端")));
        Log.Info($"waiting for enterprise server: {(failure.IsQuota ? "quota" : setup ? "login" : "unreachable")}");
        var until = DateTime.UtcNow + delay;
        var startedOffline = NetworkStatus.IsOffline;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(1000, Math.Max(10, (until - DateTime.UtcNow).TotalMilliseconds))), cancel);
            if (!ShouldContinue() || SwitchToLocal() || server.IsSignedOut) return;
            // 重新登入了就馬上再試
            if (setup && server.IsSignedIn) return;
            // 開始等時沒有網路、現在連上了：馬上再試（同 Mac）
            if (startedOffline && !NetworkStatus.IsOffline) return;
        }
    }

    /// <summary>算「連不上」的失敗（R93）：網路不通、伺服器出錯；伺服器忙（在排隊）、登入失效不算</summary>
    static bool IsUnreachable(EnterpriseException e) =>
        e.Kind == EnterpriseFailure.Unreachable || (e.Kind == EnterpriseFailure.Server && e.ServerKind == "server_error");

    /// <summary>
    /// 前面還有人在排（R167，同 Mac §36.3）：拾音雲端照方案排隊（付費的在免費的前面），付費的寫「訂閱優先」，免費的旁邊給「訂閱優先轉錄…」。
    /// 照這場工作的 prioritized（伺服器看工作本身的優先序：方案剛換、換了工作區都對得上）；舊的雲端沒有這個欄位時看帳號的方案，
    /// 不是優先的時候順便重拿帳號（30 秒內不重拿）：剛到期的人帳號還記著付費方案、不給按鈕，拿到 free 就給。公司的伺服器沒有方案，照舊
    /// </summary>
    ServerNote QueueNote(int ahead, bool? prioritized)
    {
        if (server.IsCloud && prioritized != true) _ = server.RefreshCloudAccount();
        return QueueNote(ahead, server.IsCloud, server.CloudAccount?.PlanId, prioritized);
    }

    /// <summary>plan：雲端帳號的方案 id（free、standard、pro…；還沒拿到是 null）；prioritized：伺服器說這場照付費的優先序排（舊的雲端沒有是 null）</summary>
    public static ServerNote QueueNote(int ahead, bool cloud, string? plan, bool? prioritized)
    {
        var plain = new ServerNote(L.F("前面還有 %lld 場", (long)ahead), Queued: true);
        var priority = new ServerNote(L.F("訂閱優先，前面還有 %lld 場", (long)ahead), Queued: true);
        var upgrade = plain with { Upgrade = true };
        if (!cloud) return plain;
        var known = string.IsNullOrEmpty(plan) ? null : plan;
        return prioritized switch
        {
            true => priority,
            // 沒有優先：付費的方案（後台把那個方案的優先序設成 0）不叫他升級
            false => known is null or "free" ? upgrade : plain,
            null => known is null ? plain : known == "free" ? upgrade : priority,
        };
    }

    /// <summary>階段的文字會接「中 N%」（「企業伺服器轉錄中 42%」），排隊第幾放在後面的說明；排隊時只接「中」（ServerNote.Queued）</summary>
    void Report(JobState state)
    {
        if (state.Status == "queued")
        {
            Stage(server.Named(L.T("企業伺服器排隊"), L.T("拾音雲端排隊")));
            // busy：現在沒有轉錄主機能接（主機斷線、外接的辨識服務暫時不能用，M§36.2）：中性的說法，比排第幾優先
            OnServer(state.Stage == "waiting_models" ? new ServerNote(L.T("伺服器正在準備模型"), Queued: true)
                : state.Stage == "busy" ? new ServerNote(L.T("伺服器忙碌中，請稍候"), Queued: true)
                : state.QueueAhead is > 0 ? QueueNote(state.QueueAhead.Value, state.Prioritized) : new ServerNote("", Queued: true));
            Progress(0.1);
        }
        else
        {
            Stage(state.Stage == "diarize" ? server.Named(L.T("企業伺服器辨識說話者"), L.T("拾音雲端辨識說話者"))
                : server.Named(L.T("企業伺服器轉錄"), L.T("拾音雲端轉錄")));
            OnServer(new ServerNote(""));
            Progress(0.1 + 0.9 * (state.Progress ?? 0));
        }
    }

    // MARK: API（M§36.2）

    /// <summary>Prioritized：拾音雲端說這場照付費的優先序排（R167；公司的伺服器、舊的雲端沒有）</summary>
    sealed record JobState(string Status, int? QueueAhead, string? Stage, double? Progress, string? ErrorKind, string? ErrorMessage, bool? Prioritized = null);

    /// <summary>建工作時送的 settings（M§36.2；標準答案 server/settings.json）：Windows 的說話者也交給伺服器（D122），分聲道不送</summary>
    public static JsonObject Settings(TranscriptionOptions options)
    {
        var settings = new JsonObject
        {
            ["language"] = options.Language.Code(), ["glossary"] = new JsonArray([.. options.Glossary.Select(t => (JsonNode)t)]),
            ["diarize"] = options.Diarize, ["splitChannels"] = false, ["audioSource"] = options.AudioSource,
        };
        if (options.MinSpeakers is int min) settings["minSpeakers"] = min;
        if (options.ServerEngine == "qwen") settings["engine"] = "qwen";
        return settings;
    }

    async Task<string> Create(long bytes, string sha256, TranscriptionOptions options, CancellationToken cancel)
    {
        var body = new JsonObject
        {
            ["settings"] = Settings(options),
            ["audio"] = new JsonObject { ["format"] = "wav", ["sampleRate"] = 16000, ["channels"] = 1, ["bytes"] = bytes, ["sha256"] = sha256 },
        };
        var (status, text, _) = await server.Call(HttpMethod.Post, "api/v1/transcriptions",
            new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), cancel: cancel);
        if (status != 201 || (JsonNode.Parse(text) as JsonObject)?["id"]?.GetValue<string>() is not { } id) throw EnterpriseServer.Failure(status, text);
        Log.Info("enterprise job created");
        return id;
    }

    async Task<JobState> Status(string id, CancellationToken cancel)
    {
        var (status, text, _) = await server.Call(HttpMethod.Get, $"api/v1/transcriptions/{id}", timeout: TimeSpan.FromSeconds(30), cancel: cancel);
        if (status != 200 || JsonNode.Parse(text) is not JsonObject o) throw EnterpriseServer.Failure(status, text);
        var error = o["error"] as JsonObject;
        // 進度限在 0～1（同 Mac：畫面拿來算百分比）
        var progress = o["progress"]?.GetValue<double>() is double p ? double.IsFinite(p) ? Math.Clamp(p, 0, 1) : 0 : (double?)null;
        return new JobState(o["status"]?.GetValue<string>() ?? "", o["queueAhead"]?.GetValue<int>(), o["stage"]?.GetValue<string>(),
            progress, error?["kind"]?.GetValue<string>(), error?["message"]?.GetValue<string>(),
            o["prioritized"] is JsonValue prioritized && prioritized.TryGetValue<bool>(out var flag) ? flag : null);
    }

    /// <summary>
    /// 從伺服器收到的地方接著傳（HEAD 問位置），一次 8 MB。回傳 false 表示伺服器說檔案不對、要從頭傳；null 表示伺服器早就收齊了、這次沒有送。
    /// 伺服器給的位置不合理（負的、比檔案大）就從頭傳；位置一直不往前就算失敗，不會一直重送（M§36.2，同 Mac）。
    /// received：伺服器收到哪裡（上次斷掉的那一塊可能收了一部分）
    /// </summary>
    async Task<bool?> Upload(string id, string wav, long bytes, Action<long> received, CancellationToken cancel)
    {
        var (headStatus, headBody, head) = await server.Call(HttpMethod.Head, $"api/v1/transcriptions/{id}/audio", timeout: TimeSpan.FromSeconds(30), cancel: cancel);
        if (headStatus != 200) throw EnterpriseServer.Failure(headStatus == 404 ? 404 : headStatus, headBody.Length > 0 ? headBody : """{"error":{"kind":"not_found"}}""");
        var offset = Offset(head, bytes) ?? 0;
        received(offset);
        if (offset >= bytes) return null;
        Stage(L.T("上傳錄音"));
        await using var file = File.OpenRead(wav);
        var buffer = new byte[ChunkSize];
        var chunks = (bytes + ChunkSize - 1) / ChunkSize;
        var sent = 0;
        var stalled = 0;
        while (offset < bytes)
        {
            if (!ShouldContinue() || SwitchToLocal()) return true;
            if (stalled >= 3 || ++sent > chunks * 2 + 3)
            {
                Log.Error("enterprise upload offset not advancing");
                throw new FailedException(server.Named(L.T("錄音一直沒辦法完整傳到企業伺服器"), L.T("錄音上傳沒有完成，請稍後再試")));
            }
            file.Seek(offset, SeekOrigin.Begin);
            var read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(ChunkSize, bytes - offset)), cancel);
            if (read == 0) break;
            var content = new ByteArrayContent(buffer, 0, read);
            content.Headers.ContentType = new MediaTypeHeaderValue(UploadContent.MediaType);
            var (status, text, headers) = await server.Call(HttpMethod.Patch, $"api/v1/transcriptions/{id}/audio", content,
                new Dictionary<string, string> { ["Upload-Offset"] = offset.ToString() }, TimeSpan.FromMinutes(5), cancel);
            var before = offset;
            switch (status)
            {
                case 204: offset = Offset(headers, bytes) ?? offset + read; break;
                case 409: offset = Offset(headers, bytes) ?? 0; break;
                case 400:
                    Log.Error("enterprise upload rejected, restarting");
                    return false;
                default: throw EnterpriseServer.Failure(status, text);
            }
            stalled = offset > before ? 0 : stalled + 1;
            received(offset);
            Progress(0.1 * offset / Math.Max(bytes, 1));
        }
        return true;
    }

    /// <summary>伺服器回的 Upload-Offset：沒有、不是數字是 null；負的、比檔案大當成 0（從頭傳）</summary>
    static long? Offset(HttpResponseHeaders headers, long bytes) =>
        headers.TryGetValues("Upload-Offset", out var values) && long.TryParse(values.FirstOrDefault(), out var v) ? v >= 0 && v <= bytes ? v : 0 : null;

    async Task<Result> Fetch(string id, CancellationToken cancel)
    {
        var (status, text, _) = await server.Call(HttpMethod.Get, $"api/v1/transcriptions/{id}/result", timeout: TimeSpan.FromMinutes(2), cancel: cancel);
        if (status != 200 || JsonNode.Parse(text) is not JsonObject o) throw EnterpriseServer.Failure(status, text);
        return Parse(o);
    }

    /// <summary>
    /// 伺服器的結果（M§36.2）換成本機的 TranscriptionResult：段落、說話者、聲紋（Windows 同一個模型）、分不準的分數。
    /// 少了開始、結束、文字的段落略過；時間不合理的段落也略過（不是有限的數字、開始是負的、結束比開始早、超過 MaxSeconds），
    /// 接縫只留 0～MaxSeconds（同 Mac，標準答案 server/result.json）。說話者、聲紋的編號只接受 1～MaxSpeaker
    /// </summary>
    public static Result Parse(JsonObject o)
    {
        var segments = new List<TranscribedSegment>();
        var speakers = new List<int?>();
        foreach (var s in (o["segments"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (s["start"] is not JsonValue start || !start.TryGetValue<double>(out var from) || s["end"] is not JsonValue end || !end.TryGetValue<double>(out var to)
                || s["text"] is not JsonValue t || !t.TryGetValue<string>(out var text)) continue;
            if (!double.IsFinite(from) || !double.IsFinite(to) || from < 0 || to < from || to > MaxSeconds) continue;
            segments.Add(new TranscribedSegment(from, to, text, s["lowConfidence"] is JsonValue low && low.TryGetValue<bool>(out var l) && l));
            speakers.Add(s["speaker"] is JsonValue v && v.TryGetValue<int>(out var n) && n is >= 1 and <= MaxSpeaker ? n : null);
        }
        if (segments.Count == 0) throw new WhisperException(WhisperErrorKind.Empty);
        var voices = new Dictionary<int, SpeakerVoice>();
        foreach (var (key, value) in o["voices"] as JsonObject ?? [])
            if (int.TryParse(key, out var speaker) && speaker is >= 1 and <= MaxSpeaker && value is JsonObject voice && voice["embedding"] is JsonArray embedding)
                voices[speaker] = new SpeakerVoice([.. embedding.Select(x => x!.GetValue<float>())], voice["seconds"]?.GetValue<double>() ?? 0,
                    voice["source"]?.GetValue<string>() ?? "mix");
        SpeakerRules.Quality? quality = o["diarizationQuality"] is JsonObject q
            ? new SpeakerRules.Quality(q["collisionRate"]?.GetValue<double>() ?? 0, q["multiSpeakerChunks"]?.GetValue<int>() ?? 0,
                q["cohesion"]?.GetValue<double>() ?? 0, q["clusters"]?.GetValue<int>() ?? 0, q["chunks"]?.GetValue<int>() ?? 0)
            : null;
        var seams = (o["seams"] as JsonArray ?? []).Select(x => x is JsonValue v && v.TryGetValue<double>(out var d) ? d : double.NaN)
            .Where(x => double.IsFinite(x) && x >= 0 && x <= MaxSeconds).ToList();
        // 錄音長度：不合理（負的、超過上限）時用最後一段的結束時間
        var duration = o["duration"] is JsonValue dv && dv.TryGetValue<double>(out var dd) && double.IsFinite(dd) && dd >= 0 && dd <= MaxSeconds ? dd : segments[^1].End;
        var transcription = new TranscriptionResult(segments, speakers, segments.Select(_ => (int?)null).ToList(), duration, voices, seams, quality);
        return new Result(transcription, o["transcribedWith"]?.GetValue<string>() ?? o["engine"]?.GetValue<string>() ?? "breeze");
    }

    Task Delete(string? id) => Remove(server, id);

    /// <summary>刪掉伺服器上的工作（錄音、結果）：JobRunner 存好逐字稿之後、拿到結果後被取消時用；刪不掉不算錯（伺服器自己會過期）</summary>
    public static async Task Remove(EnterpriseServer server, string? id)
    {
        if (id is null) return;
        try { await server.Call(HttpMethod.Delete, $"api/v1/transcriptions/{id}", timeout: TimeSpan.FromSeconds(15)); }
        catch (Exception e) when (e is EnterpriseException or OperationCanceledException) { }
    }
}
