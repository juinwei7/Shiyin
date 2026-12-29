using System.Text.Json;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Speakers;
using Shiyin.Text;
using Shiyin.Transcribe;
using Shiyin.Whisper;

namespace Shiyin.Services;

/// <summary>校稿工作的 payload（JSON 跟 Mac 相同）</summary>
public sealed record RevisePayload(List<ReviewAnswerJson> Answers);
public sealed record ReviewAnswerJson(string Time, string Question, string Answer);
/// <summary>
/// 整理工作的 payload：draft 是用即時逐字稿整理草稿（M§21.3）；people 是只補上每個人的重點，其他段落不動（M§66）；
/// review 是再找不確定的地方，只加待確認（M§88）
/// </summary>
public sealed record SummarizePayload(bool Draft = false, bool People = false, bool Review = false)
{
    /// <summary>「重試」要排的 payload：草稿改排正式整理。草稿算進狀態時正式逐字稿已經好了，再排草稿會直接跳過、還是沒有紀錄（M§21.3，同 Mac）</summary>
    public static string? Retrying(string? payload) => JobRunner.Decode<SummarizePayload>(payload) is { Draft: true } ? null : payload;
}
/// <summary>
/// 轉錄工作的 payload。until：只轉錄到第幾秒（沒人說話太久而自動停止的錄音，M§35.3）；remoteId：企業伺服器上還沒拿到結果的工作（M§36.3），
/// app 重開時接著傳、接著等；detected、detectedFrom：送上去時整場確認換的語言、換掉之前的（M§138.3），接著等的不再偵測，轉好了才寫進會議；
/// cloud：設定是在這台電腦轉，這一場改用拾音雲端（R176、M§148.2），只有 Windows 寫
/// </summary>
public sealed record TranscribePayload(double? Until, string? RemoteId = null, string? Detected = null, string? DetectedFrom = null, bool Cloud = false)
{
    /// <summary>
    /// 失敗、取消之後再轉一次的 payload（M§138.3，同 Mac）。取消的、使用者自己選過語言的當成重新送：伺服器上那份是之前的語言
    /// （取消時刪了，連不上時可能沒刪掉）；其他的接著拿。這一場改用雲端的（Cloud）：失敗的照樣在雲端重試；自己取消的回到設定，不再不問就上傳（R176.2）
    /// </summary>
    public static string? Retrying(string? payload, bool cancelled, bool languageChosen) =>
        payload is not null && (cancelled || languageChosen) && JobRunner.Decode<TranscribePayload>(payload) is { } old
            ? JobRunner.Encode(new TranscribePayload(old.Until, Cloud: old.Cloud && !cancelled)) : payload;

    /// <summary>記下（或清掉）伺服器上的工作；語言跟著它，不在伺服器上了就重新偵測</summary>
    public TranscribePayload With(string? remoteId, MeetingLanguage? detected, MeetingLanguage original) => this with
    {
        RemoteId = remoteId,
        Detected = remoteId is null ? null : detected?.Code(),
        DetectedFrom = remoteId is null || detected is null ? null : original.Code(),
    };

    /// <summary>改在這台電腦轉（R136.7、R176.6）：伺服器上的不要了，重開 app 也不會又回到雲端</summary>
    public static string? Locally(string? payload) =>
        JobRunner.Decode<TranscribePayload>(payload) is { Cloud: true } old ? JobRunner.Encode(new TranscribePayload(old.Until)) : payload;
}

/// <summary>執行中的工作（顯示用）</summary>
public sealed class RunningJob(Job job)
{
    public Job Job { get; } = job;
    public DateTime StartedAt { get; } = DateTime.UtcNow;
    /// <summary>目前階段，顯示用</summary>
    public string Stage { get; internal set; } = "";
    public double? Progress { get; internal set; }
    public LLMProvider? Provider { get; internal set; }
    /// <summary>轉錄交給企業伺服器時的狀態：有值就顯示「改在這台電腦轉錄」（R50.3、R50.5）</summary>
    public ServerNote? Server { get; internal set; }
    internal CancellationTokenSource Cancel { get; } = new();
    // MARK: 推薦用雲端轉錄（R176、M§148.2）：JobRunner 的鎖裡改

    /// <summary>這次轉的是幾秒的錄音；還不知道（匯入的檔案剛開始讀）是 null</summary>
    public double? AudioSeconds { get; internal set; }
    /// <summary>這次照哪個語言轉（整場確認語言換過的算換過的）</summary>
    public MeetingLanguage? Language { get; internal set; }
    /// <summary>正在這台電腦轉錄，可以停下來改用雲端；已經要換過去、正在停的不算</summary>
    public bool Here => Local is not null && !ToCloud;
    /// <summary>這場從雲端改回這台電腦過（按了「改在這台電腦轉錄」、連不上太久）：不再推薦雲端</summary>
    public bool LeftCloud { get; internal set; }
    /// <summary>只停這台電腦的轉錄（工作照樣在跑）；沒有在這台電腦轉時是 null</summary>
    internal CancellationTokenSource? Local { get; set; }
    /// <summary>要改用雲端轉這場，正在等這台電腦的停下來（whisper 算到一半、慢的電腦要好幾秒）；Always：在雲端建好工作後，之後的會議也用雲端</summary>
    public bool ToCloud { get; internal set; }
    internal bool AlwaysCloud { get; set; }

    /// <summary>
    /// 算剩餘時間的起點（時間、當時的進度）：伺服器排完隊、等完開始轉的時候，排隊、等的時間不算進去；在這台電腦轉的是進度開始走的時候，
    /// 整場確認語言、載入模型、檢查顯示卡的時間不算（算進去的話剛過 3% 時會高估好幾倍，轉得快的電腦也被說轉得慢，R176.1）。
    /// null 是工作開始時、0
    /// </summary>
    internal (DateTime At, double Progress)? EstimateFrom { get; set; }

    /// <summary>在這台電腦轉的進度：開始走的時候記下估剩餘時間的起點；退回去（顯示卡出錯、改用處理器重轉）就重新記</summary>
    internal void Advance(double progress)
    {
        if (progress < Progress - 0.01) EstimateFrom = null;
        if (progress > 0) EstimateFrom ??= (DateTime.UtcNow, progress);
        Progress = progress;
    }

    /// <summary>畫面上的進度：在伺服器上排隊時進度不會動，不顯示百分比（M§36.3）</summary>
    public double? ShownProgress => Server is { Queued: true } ? null : Progress;

    /// <summary>預估剩餘秒數：從起點到現在的時間 ÷ 這段走了多少進度 × 還沒走的；在伺服器上排隊、等伺服器時沒有</summary>
    public TimeSpan? Remaining
    {
        get
        {
            if (Progress is not double p || Server is { Queued: true } or { Waiting: true }) return null;
            var (at, from) = EstimateFrom ?? (StartedAt, 0);
            if (p - from <= 0.03) return null;
            return (DateTime.UtcNow - at) / (p - from) * (1 - p);
        }
    }

    // MARK: 不讓電腦睡眠（R1.9、M§20.14）

    readonly Lock awakeGate = new();
    IDisposable? awake;
    bool ended;

    /// <summary>
    /// 工作在跑時擋著睡眠；只是在等企業伺服器（連不上、登入失效、額度用完）時放掉，不然筆電為了一個在等的工作整晚不睡，
    /// 接上了再拿。工作結束（End）之後才到的通知不再拿
    /// </summary>
    internal void KeepAwake(bool on, Func<IDisposable> request)
    {
        lock (awakeGate)
        {
            if (on && !ended) awake ??= request();
            else Release();
        }
    }

    internal void End()
    {
        lock (awakeGate)
        {
            ended = true;
            Release();
        }
    }

    void Release()
    {
        awake?.Dispose();
        awake = null;
    }
}

/// <summary>
/// 工作佇列（M§21.2）：轉錄線、整理線、輔助線各跑一個迴圈，互不等待。事件在背景執行緒觸發，畫面要自己切回 UI 執行緒
/// </summary>
public sealed partial class JobRunner
{
    readonly AppDatabase db;
    readonly AppSettings settings;
    readonly ShiyinPaths paths;
    readonly ModelStore models;
    readonly LLMClient llm;
    readonly IAudioDecoder decoder;
    readonly ISpeechEngines engines;
    readonly IAudioCompressor compressor;
    readonly IPowerRequests power;
    readonly object gate = new();
    readonly Dictionary<JobLane, RunningJob> running = [];
    readonly Dictionary<JobLane, SemaphoreSlim> wakeups = Enum.GetValues<JobLane>().ToDictionary(l => l, _ => new SemaphoreSlim(0));
    readonly CancellationTokenSource stopping = new();
    readonly List<Task> loops = [];

    /// <summary>工作開始、結束、進度以外的狀態改變</summary>
    public event Action? Changed;
    public event Action<Job, Exception?>? Finished;
    /// <summary>錄音壓縮成 m4a，換了檔案（正在播的要接著播）</summary>
    public event Action<long>? AudioReplaced;
    /// <summary>正式版取代了使用者改過的草稿（M§21.3）</summary>
    public event Action<long>? EditedDraftReplaced;
    /// <summary>重新辨識說話者做完（分出幾位）或失敗（M§23.3）</summary>
    public event Action<long, int?, Exception?>? Rediarized;
    /// <summary>檢查可能聽錯的字做完（找到幾處）或失敗（GitHub #60，同 Mac 的 onCorrected）</summary>
    public event Action<long, int?, Exception?>? Corrected;
    /// <summary>企業伺服器連不上太久，自動改在這台電腦轉錄了（R93、M§67）：App 發通知</summary>
    public event Action<long>? ServerFallback;
    /// <summary>自動放進資料夾了（M§72）：會議 id、資料夾 id（R118）；App 提示「「X」已放進「Y」」</summary>
    public event Action<long, long?>? Organized;
    /// <summary>再找不確定的地方做完（M§88）：會議 id、多找到幾題</summary>
    public event Action<long, int>? MoreReviewFound;

    /// <summary>匿名使用統計（design-windows §12.10）；沒給（測試）就不累計</summary>
    public UsageStats? Usage { get; init; }
    /// <summary>這個引擎剛剛用哪一種顯示卡轉的（匿名統計，R176.10）；沒給（測試）當成沒有</summary>
    public Func<TranscriptionOptions.EngineKind, UsageStats.Accel>? Acceleration { get; init; }
    /// <summary>語言偵測（同錄音時的，M§18.8）：正式轉錄前整場確認語言用（M§138.3）；模型還沒下載回空的</summary>
    public Func<float[], Dictionary<MeetingLanguage, double>>? DetectLanguage { get; init; }

    /// <summary>每一線找不到工作時等多久再找一次</summary>
    public TimeSpan IdleDelay { get; init; } = TimeSpan.FromSeconds(2);

    public JobRunner(AppDatabase db, AppSettings settings, ShiyinPaths paths, ModelStore models, LLMClient llm, IAudioDecoder decoder,
                     ISpeechEngines engines, IAudioCompressor compressor, IPowerRequests power)
    {
        (this.db, this.settings, this.paths, this.models, this.llm) = (db, settings, paths, models, llm);
        (this.decoder, this.engines, this.compressor, this.power) = (decoder, engines, compressor, power);
        models.Installed += _ => Wake();
    }

    public void Start()
    {
        try { db.RequeueRunning(); } catch (Exception e) { Log.Error($"requeue failed: {e.GetType().Name}"); }
        foreach (var lane in Enum.GetValues<JobLane>()) loops.Add(Task.Run(() => Loop(lane)));
    }

    public void Wake()
    {
        foreach (var w in wakeups.Values) if (w.CurrentCount == 0) w.Release();
    }

    public bool IsBusy { get { lock (gate) return running.Count > 0; } }

    public RunningJob? Running(JobLane lane) { lock (gate) return running.GetValueOrDefault(lane); }

    /// <summary>畫面上顯示的執行中工作：轉錄優先，其次是整理（使用者在等的）；背景的輔助工作（壓縮、校正、猜說話者）不算</summary>
    public RunningJob? RunningJob(long meetingId) => FirstRunning(meetingId, _ => true);

    RunningJob? FirstRunning(long meetingId, Func<RunningJob, bool> wanted)
    {
        lock (gate)
            return Enum.GetValues<JobLane>().Select(l => running.GetValueOrDefault(l))
                .FirstOrDefault(r => r is not null && r.Job.MeetingId == meetingId && !r.Job.Kind.IsAuxiliary() && wanted(r));
    }

    /// <summary>
    /// 畫面上寫的那個工作：按了取消的不算。載入模型時停不下來（磁碟慢的電腦要十幾秒），這段時間還寫「轉錄中」像按了沒反應
    /// （2026-12-22 虛擬機量到 16 秒）；這時已經開始跑的別的工作（取消後馬上重新整理）照樣看得到進度。
    /// 要等它真的停下來的（編輯會議會動到錄音檔）用 <see cref="RunningJob"/>
    /// </summary>
    public RunningJob? ShownJob(long meetingId) => FirstRunning(meetingId, r => !r.Cancel.IsCancellationRequested);

    public void Cancel(long meetingId)
    {
        try
        {
            Stop(db.CancelJobs(meetingId));
        }
        catch (Exception e) { Log.Error($"cancel failed: {e.GetType().Name}"); }
        Changed?.Invoke();
    }

    /// <summary>已經在資料庫裡取消的工作（CancelJobs 的回傳）：正在跑的停下來</summary>
    public void Stop(IReadOnlyCollection<long> ids)
    {
        lock (gate)
            foreach (var r in running.Values.Where(r => ids.Contains(r.Job.Id ?? -1))) r.Cancel.Cancel();
    }

    /// <summary>結束 app 時：執行中的工作先改回排隊（不算意外結束，M§20.5），再停止，下次開啟會從頭重跑。等最多 timeout</summary>
    public void TerminateAll(TimeSpan timeout)
    {
        try { db.ReleaseRunning(); } catch (Exception e) { Log.Error($"release running jobs failed: {e.GetType().Name}"); }
        stopping.Cancel();
        lock (gate) foreach (var r in running.Values) r.Cancel.Cancel();
        Wake();
        Task.WaitAll([.. loops], timeout);
    }

    async Task Loop(JobLane lane)
    {
        while (!stopping.IsCancellationRequested)
        {
            Job? job = null;
            try
            {
                if (lane != JobLane.Transcribe || PrepareTranscription()) job = db.ClaimNext(lane);
                // 本機的模型還沒好：公司關掉伺服器轉錄前已經送出去的先去伺服器拿，不用等下載（R50.9）
                else if (CollectsUploaded) job = db.ClaimNextUploadedTranscribe();
            }
            catch (Exception e) { Log.Error($"claim failed: {e.GetType().Name}"); }
            if (job is not null)
            {
                // 收尾時丟的例外（查工作狀態時資料庫忙、事件的處理函式出錯）不能讓這一線的迴圈結束：
                // 結束了沒人知道，之後的會議都停在「排隊中」直到重開 app
                try { await Execute(job, lane); }
                catch (Exception e) { Log.Error($"job {job.Id} loop error: {e.GetType().Name}"); }
                continue;
            }
            try { await wakeups[lane].WaitAsync(IdleDelay, stopping.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// 轉錄線能不能接工作：模型還沒下載好的語言先用快速辨識（M§21.17），Breeze、日文模型在背景下載；
    /// 快速辨識、說話者辨識的模型也還沒好時先不接（Mac 的內建辨識不用下載，Windows 要，design-windows §8）
    /// </summary>
    /// <summary>「我的聲音」（R80、design-windows §11.20）：一段錄音辨識說話者、算聲紋。每次建新的辨識器，不跟轉錄線共用</summary>
    public Diarizer.Output DiarizeClip(float[] samples, CancellationToken cancel = default) => engines.Diarize(samples, null, _ => { }, cancel);

    bool PrepareTranscription()
    {
        // 轉錄用企業伺服器：這台電腦不用模型（R50.7），說話者也在伺服器辨識
        if (UsesEnterprise) return true;
        var waiting = false;
        if (!settings.UseFastTranscriber)
            foreach (var language in MeetingLanguages.All)
            {
                var wanted = ModelStore.Transcription(language, settings.TranscriptionEngine);
                if (models.IsInstalled(wanted) || !db.HasQueuedTranscribe(language)) continue;
                models.AutoStart(wanted);
                // Qwen 還沒下載好、Breeze 在時先用 Breeze（R43.7）；都沒有才等快速辨識
                if (wanted == ModelStore.Model.Qwen && ModelStore.BreezeStandsInForQwen(language) && models.IsInstalled(ModelStore.Model.Breeze)) continue;
                if (!models.IsInstalled(ModelStore.Model.FastRecognition)) waiting = true;
            }
        if (settings.UseFastTranscriber && !models.IsInstalled(ModelStore.Model.FastRecognition)) waiting = true;
        if (waiting) models.AutoStart(ModelStore.Model.FastRecognition);
        if (settings.Diarize && !models.IsInstalled(ModelStore.Model.Diarization))
        {
            models.AutoStart(ModelStore.Model.Diarization);
            // 下載失敗時不擋：這次不分說話者
            if (models.StateOf(ModelStore.Model.Diarization) is not ModelStore.State.Failed) waiting = true;
        }
        return !waiting;
    }

    void KeepAwake(RunningJob state, bool on) => state.KeepAwake(on, () => power.KeepAwake(L.T("拾音正在轉錄或整理會議紀錄")));

    async Task Execute(Job job, JobLane lane)
    {
        var state = new RunningJob(job);
        lock (gate) running[lane] = state;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(state.Cancel.Token, stopping.Token);
        Exception? failure = null;
        var notify = true;
        KeepAwake(state, true);
        Changed?.Invoke();
        Log.Info($"job {job.Id} {job.Kind.Code()} started");
        try
        {
            switch (job.Kind)
            {
                case JobKind.Transcribe: await Task.Run(() => Transcribe(job, state, cancel.Token)); break;
                case JobKind.Summarize:
                    var payload = Decode<SummarizePayload>(job.Payload) ?? new SummarizePayload();
                    notify = await Summarize(job, state, null, payload.Draft, cancel.Token, peopleOnly: payload.People, review: payload.Review);
                    break;
                case JobKind.Revise:
                    var answers = Decode<RevisePayload>(job.Payload)?.Answers ?? throw LLMException.Failed("payload");
                    notify = await Summarize(job, state, answers.Select(a => new ReviewAnswer(a.Time, a.Question, a.Answer)).ToList(), false, cancel.Token);
                    break;
                case JobKind.Compress: await Compress(job, cancel.Token); break;
                case JobKind.Correct: await Correct(job, state, cancel.Token); break;
                case JobKind.NameSpeakers: await NameSpeakers(job, state, cancel.Token); break;
                case JobKind.Rediarize: await Task.Run(() => Rediarize(job, state, cancel.Token)); break;
                case JobKind.Clean: await Clean(job, state, cancel.Token); break;
                case JobKind.Download: await Download(job, state, cancel.Token); break;
            }
        }
        catch (Exception e)
        {
            failure = e;
        }
        finally { state.End(); }
        lock (gate) running.Remove(lane);

        var jobId = job.Id!.Value;
        if (db.JobStatusOf(jobId) == JobStatus.Running)
        {
            try
            {
                if (failure is not null)
                {
                    db.Finish(jobId, JobStatus.Failed, Message(failure), failure.LogSummary());
                    Log.Error($"job {jobId} failed: {failure.LogSummary()}");
                    // 設定問題（沒登入、key 錯誤…）：暫停自動整理，設定改了、登入了、測試成功才再排（R46.3、M§34.4）
                    if (job.Kind is JobKind.Summarize or JobKind.Revise && failure is LLMException { IsSetupProblem: true }
                        && settings.Provider != LLMProvider.None)
                    {
                        settings.PauseSummarizer(settings.Provider, failure.Message);
                        Log.Info("summarizer paused after setup problem");
                    }
                }
                else
                {
                    db.Finish(jobId, JobStatus.Done);
                    Log.Info($"job {jobId} done");
                    if (job.Kind is JobKind.Summarize or JobKind.Revise) settings.ClearSummarizerPause();
                }
                CountUsage(job, failure);
            }
            catch (Exception e) { Log.Error($"finish failed: {e.GetType().Name}"); }
            // 壓縮、逐字稿校正是背景的輔助工作，不發通知；有草稿時正式版不再發（M§21.3）
            if (!job.Kind.IsAuxiliary() && (notify || failure is not null)) Finished?.Invoke(job, failure);
        }
        Changed?.Invoke();
    }

    static string Message(Exception e) => e is OperationCanceledException ? L.T("已取消") : e.Message;

    /// <summary>匿名使用統計（M§30.1）：只算真的跑完的工作（取消的不算）；轉錄成功在 Transcribe 裡算（要用到長度）</summary>
    void CountUsage(Job job, Exception? failure)
    {
        if (Usage is not { } usage) return;
        switch (job.Kind, failure is not null)
        {
            case (JobKind.Transcribe, true): usage.Failed(UsageStats.Failure.Transcribe); break;
            case (JobKind.Rediarize, false): usage.Rediarized(); break;
            case (JobKind.Rediarize, true): usage.Failed(UsageStats.Failure.Diarize); break;
            case (JobKind.Summarize or JobKind.Revise, false): usage.Summarized(settings.Provider); break;
            case (JobKind.Summarize or JobKind.Revise, true):
                // 種類、整理工具、是不是草稿另外記（R47、M§34.5）
                var draft = job.Kind == JobKind.Summarize && (Decode<SummarizePayload>(job.Payload)?.Draft ?? false);
                usage.SummarizeFailed(failure!, settings.Provider, draft);
                break;
        }
    }

    /// <summary>payload 的 JSON（跟 Mac 的 Codable 相同的欄位）。不用反射的序列化，修剪過的 app 也能用</summary>
    internal static T? Decode<T>(string? json) where T : class
    {
        try
        {
            using var doc = JsonDocument.Parse(json ?? "{}");
            var root = doc.RootElement;
            string? Text(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (typeof(T) == typeof(TranscribePayload))
                return new TranscribePayload(root.TryGetProperty("until", out var u) && u.ValueKind == JsonValueKind.Number ? u.GetDouble() : null,
                    Text("remoteId"), Text("detected"), Text("detectedFrom"),
                    root.TryGetProperty("cloud", out var c) && c.ValueKind == JsonValueKind.True) as T;
            if (typeof(T) == typeof(SummarizePayload))
                return new SummarizePayload(root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True,
                    root.TryGetProperty("people", out var p) && p.ValueKind == JsonValueKind.True,
                    root.TryGetProperty("review", out var rv) && rv.ValueKind == JsonValueKind.True) as T;
            if (typeof(T) == typeof(RevisePayload))
                return new RevisePayload(root.GetProperty("answers").EnumerateArray().Select(a => new ReviewAnswerJson(
                    a.GetProperty("time").GetString() ?? "", a.GetProperty("question").GetString() ?? "", a.GetProperty("answer").GetString() ?? "")).ToList()) as T;
            return null;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>people 是 false 時不寫：草稿的 payload 跟以前一字不差（同 Mac 的 encode，M§66）</summary>
    public static string Encode(SummarizePayload payload)
    {
        var json = new System.Text.Json.Nodes.JsonObject { ["draft"] = payload.Draft };
        if (payload.People) json["people"] = true;
        if (payload.Review) json["review"] = true;
        return json.ToJsonString();
    }

    public static string Encode(TranscribePayload payload)
    {
        var o = new System.Text.Json.Nodes.JsonObject { ["until"] = payload.Until };
        if (payload.RemoteId is not null) o["remoteId"] = payload.RemoteId;
        if (payload.Detected is not null) o["detected"] = payload.Detected;
        if (payload.DetectedFrom is not null) o["detectedFrom"] = payload.DetectedFrom;
        if (payload.Cloud) o["cloud"] = true;
        return o.ToJsonString();
    }

    /// <summary>最後一次完成的轉錄只做到第幾秒（M§35.3）；轉錄了全部是 null</summary>
    public static double? TranscribedUntil(string? payload) => Decode<TranscribePayload>(payload)?.Until;

    public static string Encode(RevisePayload payload) => new System.Text.Json.Nodes.JsonObject
    {
        ["answers"] = new System.Text.Json.Nodes.JsonArray(payload.Answers.Select(a => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
        {
            ["time"] = a.Time, ["question"] = a.Question, ["answer"] = a.Answer,
        }).ToArray()),
    }.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    bool IsStillRunning(Job job) => db.JobStatusOf(job.Id!.Value) == JobStatus.Running;

    // MARK: 轉錄（M§6）

    /// <summary>企業伺服器（M§36.3）；沒有就是 null</summary>
    public EnterpriseServer? Enterprise { get; init; }

    /// <summary>自己的詞＋公司的詞（R53.2）：轉錄、猜說話者、校正、整理共用</summary>
    List<string> GlossaryTerms()
    {
        var own = db.Glossary().Select(t => t.Term);
        return Enterprise is { } enterprise ? enterprise.Glossary.Merged(own) : [.. own];
    }

    /// <summary>轉錄用的詞彙表（R124、M§98.3）：跟這場有關的詞排前面，提示放不下的才是不相關的詞；log 不寫詞</summary>
    List<string> TranscriptionGlossary(long meetingId)
    {
        var terms = GlossaryTerms();
        if (terms.Count <= 1) return terms;
        var started = System.Diagnostics.Stopwatch.StartNew();
        var ranked = GlossaryOrder.Rank(terms, db.GlossaryContext(meetingId), db.GlossaryGroupsOf(terms));
        Log.Info($"transcribe glossary: {terms.Count} terms, {ranked.Related} related, {started.ElapsedMilliseconds} ms");
        return ranked.Terms;
    }

    /// <summary>正式轉錄用企業伺服器（R50.1）：選了而且登入過（登入失效也算，工作停著等重新登入）</summary>
    /// <summary>公司關掉伺服器轉錄時（R50.9）照本機轉，舊的設定還沒換掉也一樣</summary>
    public bool UsesEnterprise => Enterprise is { Transcribes: true } && settings.TranscriptionEngine == "server";

    /// <summary>企業伺服器連不上連續多久就自動改在這台電腦轉錄（R93）；DEBUG 的 --set serverAutoLocalSeconds 改短</summary>
    public TimeSpan ServerAutoLocalAfter { get; init; } = ServerTranscriber.DefaultAutoLocalAfter;

    /// <summary>使用者按了「改在這台電腦轉錄」的工作（R50.5）：只在記憶體，app 重開後照設定</summary>
    readonly HashSet<long> localJobs = [];

    /// <summary>這場會議正在等企業伺服器的轉錄改在這台電腦轉（R50.5）</summary>
    public void TranscribeLocally(long meetingId)
    {
        lock (gate)
        {
            if (!running.TryGetValue(JobLane.Transcribe, out var state) || state.Job.MeetingId != meetingId || state.Job.Id is not long id) return;
            localJobs.Add(id);
        }
        Log.Info("transcription switched to this computer");
    }

    /// <summary>
    /// 這場會議正在這台電腦轉錄，改用拾音雲端（R176、M§148.2）：同一個工作接著做，不取消、不重新排隊；呼叫之前先確定登入了、方案收得下。
    /// 回傳 false：這場現在不是在這台電腦轉（剛好轉完、取消了、已經在雲端），什麼都沒改。按下去時剛好轉完的用轉好的，不上傳
    /// </summary>
    /// <param name="always">在雲端建好這場的工作之後，之後的會議也用雲端（正式轉錄的設定改成伺服器）</param>
    public bool TranscribeOnCloud(long meetingId, bool always = false)
    {
        lock (gate)
        {
            if (Enterprise is not { IsCloud: true, IsSignedIn: true, Transcribes: true }) return false;
            if (!running.TryGetValue(JobLane.Transcribe, out var state) || state.Job.MeetingId != meetingId || state.Local is not { } local
                || state.ToCloud || state.Cancel.IsCancellationRequested) return false;
            (state.ToCloud, state.AlwaysCloud) = (true, always);
            // 之前按過「改在這台電腦轉錄」、從失敗改在這台電腦重試的：現在要上雲端，那個記號不算了，不然一上去又跳回來
            if (state.Job.Id is long id) localJobs.Remove(id);
            local.Cancel();
        }
        Log.Info("transcription switched to the cloud");
        return true;
    }

    /// <summary>重新排的這個工作在這台電腦轉（比雲端方案的單場上限長、按了「改在這台電腦轉錄」，R136.7）：只在記憶體</summary>
    public void MarkLocal(long jobId) { lock (gate) localJobs.Add(jobId); }

    bool IsLocal(Job job) { lock (gate) return job.Id is long id && localJobs.Contains(id); }

    /// <summary>
    /// 這場用企業伺服器轉錄：設定是伺服器而且公司有提供；或公司後來關掉伺服器轉錄、這場已經送出去（有 RemoteId）：照樣去拿、不再上傳
    /// （CollectsUploaded），伺服器的訊息照 R50.5 顯示（R50.9）。公司照樣提供、使用者自己改成這台電腦時照本機轉；按了「改在這台電腦轉錄」的不算
    /// </summary>
    internal bool TranscribesOnServer(Job job, TranscribePayload payload) => Decide(job, payload).Server;

    /// <summary>這一場改用拾音雲端的（payload 的 Cloud，R176）當成設定是伺服器；後來登入的是公司的伺服器時不算，不會送過去</summary>
    (bool Server, bool CollectOnly) Decide(Job job, TranscribePayload payload) =>
        ServerDecision(settings.TranscriptionEngine == "server" || (payload.Cloud && Enterprise is { IsCloud: true }), Enterprise is { HasAccount: true }, Enterprise is { Transcribes: true },
            IsLocal(job), payload.RemoteId is not null);

    /// <summary>公司關掉了伺服器轉錄、帳號還在：之前送出去的轉錄照樣去伺服器拿（R50.9）</summary>
    bool CollectsUploaded => Enterprise is { HasAccount: true, Transcribes: false };

    /// <summary>
    /// 這一場走不走伺服器、是不是只去拿（R50.1、R50.5、R50.9）：純函式，跟 Mac 的 TranscriptionOptions.resolve 同一套規則，
    /// 每一種組合照標準答案 server/decisions.json 對（M§119.1）。只去拿：公司關掉了伺服器轉錄、帳號還在、這場已經送出去
    /// </summary>
    public static (bool Server, bool CollectOnly) ServerDecision(bool settingIsServer, bool hasAccount, bool serverTranscribes, bool local, bool uploaded)
    {
        var collect = uploaded && hasAccount && !serverTranscribes;
        var server = ((settingIsServer && serverTranscribes) || collect) && !local;
        return (server, server && collect);
    }

    /// <summary>
    /// 正式轉錄前用整場確認語言（M§138.3、R166.3；同 Mac 的 checkLanguage）：自動偵測開著、語言不是使用者選的、偵測的模型已經有了（不為這個等下載）、
    /// 還沒送上伺服器才叫（送上去的語言記在工作裡）；平均最有把握的語言跟現在的語系不同才換（粵語的會議偵測到中文不換），記下換掉之前的語言給會議頁「改回」
    /// </summary>
    MeetingLanguage? CheckLanguage(Meeting meeting, string audio, CancellationToken cancel)
    {
        if (!settings.AutoDetectLanguage || meeting.LanguageSource == LanguageSource.Manual.Code() || DetectLanguage is not { } detect
            || !models.IsInstalled(ModelStore.Model.LanguageDetection)) return null;
        var current = meeting.MeetingLanguage;
        try
        {
            using var stream = decoder.Open(audio);
            if (LanguageCheck.WholeFile(stream, detect, cancel) is not { Count: > 0 } probabilities) return null;
            Log.Info("whole-file language check: " + string.Join(", ", probabilities.OrderBy(p => p.Key.Code(), StringComparer.Ordinal)
                .Select(p => $"{p.Key.Code()} {p.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}")));
            var best = probabilities.OrderByDescending(p => p.Value).First();
            if (best.Key.Profile.Family == current.Profile.Family || best.Value < LanguageCollector.Threshold) return null;
            return best.Key;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error($"whole-file language check failed: {e.GetType().Name}");
            return null;
        }
    }

    void Transcribe(Job job, RunningJob state, CancellationToken cancel)
    {
        if (db.Meeting(job.MeetingId) is not { } meeting) return;
        var startedAt = DateTime.UtcNow;
        var payload = Decode<TranscribePayload>(job.Payload) ?? new TranscribePayload(null);
        // 偵測之後使用者自己選了別的語言：伺服器上那份是舊的語言，不接著拿，照他選的重新送
        if (payload.Detected is { } sent && sent != meeting.Language && meeting.LanguageSource == LanguageSource.Manual.Code())
        {
            RemoveServerJob(payload.RemoteId);
            payload = payload.With(null, null, meeting.MeetingLanguage);
            if (job.Id is long changed) db.SetJobPayload(changed, Encode(payload));
        }
        // 沒人說話太久而自動停止的錄音：只轉錄到最後說話後 15 秒，錄音檔不動（M§35.3、R48.3）
        var until = payload.Until;
        var trimmed = until is double u ? AudioTrim.Prefix(paths.AudioPath(meeting), u, paths.Tmp) : null;
        if (trimmed is not null) Log.Info($"transcribing only the first {(int)until!.Value}s (idle auto-stop)");
        // 正式轉錄前用整場確認語言（M§138.3，同 Mac）：只看要轉的那段，換了就用新的語言轉（那個語言的模型還沒有就開始下載，這一場同 D35）；
        // 轉完才存進會議（記下換掉之前的語言給會議頁「改回」），中途取消、失敗不留；送上伺服器之後記在工作裡，重開接著等的照那個語言
        var original = MeetingLanguages.Parse(payload.DetectedFrom) ?? meeting.MeetingLanguage;
        MeetingLanguage? detected;
        try { detected = payload.RemoteId is not null ? MeetingLanguages.Parse(payload.Detected) : CheckLanguage(meeting, trimmed ?? paths.AudioPath(meeting), cancel); }
        catch when (trimmed is not null)
        {
            // 確認到一半按了取消：複製出來的前段（可能幾百 MB）不留
            LocalFiles.TryDeleteFolder(Path.GetDirectoryName(trimmed)!);
            throw;
        }
        if (detected is { } detectedLanguage)
        {
            meeting.Language = detectedLanguage.Code();
            // 用企業伺服器、拾音雲端轉的不用這台的模型（改在這台轉時才下載，見下面的 SwitchToLocalException）
            if (!settings.UseFastTranscriber && !TranscribesOnServer(job, payload)) models.AutoStart(ModelStore.Transcription(detectedLanguage, settings.TranscriptionEngine));
        }
        var options = TranscriptionOptions.Current(settings, models, meeting.MeetingLanguage, TranscriptionGlossary(job.MeetingId),
            meeting.Channels, meeting.MinSpeakers);
        TranscriptionResult? ran = null;
        var transcribedWith = options.TranscribedWith;
        var onServer = false;
        // 伺服器上的工作：逐字稿存好了才刪（M§36.3），之前結束 app 的話下次直接再拿結果、不用重傳重轉
        string? serverJob = null;
        try
        {
            (state.AudioSeconds, state.Language) = (until ?? meeting.DurationSeconds, meeting.MeetingLanguage);
            onServer = TranscribesOnServer(job, payload);
            // 這一場改用雲端的、之後登出了：回到這台電腦，之後再登入也不會又跑去雲端（R176.6）
            void BackHere()
            {
                lock (gate) state.LeftCloud = true;
                if (!payload.Cloud) return;
                payload = payload.With(null, null, original) with { Cloud = false };
                if (job.Id is long id) db.SetJobPayload(id, Encode(payload));
            }
            if (!onServer) { if (payload.Cloud) BackHere(); }
            // 在伺服器轉 ⇄ 在這台電腦轉可以換（R50.5、R176）：換過去的從頭轉，換回來過的不再推薦雲端，不會一直來回
            while (ran is null)
            {
                if (!onServer)
                {
                    if (RunHere() is { } here) { ran = here; break; }
                    if (!state.ToCloud || cancel.IsCancellationRequested || !IsStillRunning(job)) return;
                    // 停下來了：記在工作裡（app 重開照樣在雲端），進度、花的時間從頭算
                    lock (gate) (state.ToCloud, onServer) = (false, true);
                    payload = payload with { Cloud = true };
                    if (job.Id is long moved) db.SetJobPayload(moved, Encode(payload));
                    startedAt = DateTime.UtcNow;
                    (state.Progress, state.EstimateFrom) = (null, (startedAt, 0));
                    Changed?.Invoke();
                    continue;
                }
                try
                {
                    if (TranscribeOnServer(job, state, trimmed ?? paths.AudioPath(meeting), options, payload, cancel, id => payload.With(id, detected, original)) is not { } remote) return;
                    (ran, transcribedWith, serverJob) = (remote.Transcription, remote.TranscribedWith, remote.RemoteId);
                }
                catch (ServerTranscriber.SwitchToLocalException switched)
                {
                    onServer = false;
                    BackHere();
                    (state.Progress, state.EstimateFrom) = (null, null);   // 起點等進度開始走再記
                    // 改在這台電腦轉（R50.5）：用本機的引擎，模型還沒下載好就先下載、先用快速辨識（同 D35）；
                    // 連不上太久自動改的（R93）發通知
                    state.Server = null;
                    if (switched.Automatic) ServerFallback?.Invoke(job.MeetingId);
                    if (!settings.UseFastTranscriber) models.AutoStart(ModelStore.Transcription(meeting.MeetingLanguage, settings.TranscriptionEngine));
                    models.AutoStart(ModelStore.Model.Diarization);
                }
            }

            // 在這台電腦轉。按了改用雲端停下來的、中途取消的是 null
            TranscriptionResult? RunHere()
            {
                using var local = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                lock (gate) state.Local = local;
                try { return Run(local.Token); }
                // 停下來時引擎丟的不一定是取消（llama-server 被結束是連線的錯誤）
                catch (Exception e) when (state.ToCloud && !cancel.IsCancellationRequested)
                {
                    Log.Info($"local transcription stopped for the cloud: {e.GetType().Name}");
                    return null;
                }
                finally { lock (gate) state.Local = null; }
            }

            TranscriptionResult? Run(CancellationToken stop)
            {
                if (options.Engine == TranscriptionOptions.EngineKind.Fast && !settings.UseFastTranscriber)
                    Log.Info("transcription model not ready, using the fast recognizer");
                var pipeline = new TranscriptionPipeline(options, decoder, engines, options.Model ?? models.PathOf(ModelStore.Transcription(options.Language)))
                {
                    Stage = s => state.Stage = s,
                    Progress = state.Advance,
                    Length = seconds => state.AudioSeconds = seconds,
                    ShouldContinue = () => IsStillRunning(job),
                    MakeTempDirectory = paths.MakeTempDirectory,
                };
                return pipeline.Run(trimmed ?? paths.AudioPath(meeting), stop);
            }
        }
        finally
        {
            if (trimmed is not null) LocalFiles.TryDeleteFolder(Path.GetDirectoryName(trimmed)!);
            if (job.Id is long jobId) lock (gate) localJobs.Remove(jobId);
        }
        if (ran is not { } result) return;
        // 只轉錄前段時，會議長度維持整個錄音（播放、資訊列用）
        var savedDuration = trimmed is not null ? Math.Max(meeting.DurationSeconds ?? 0, result.Duration) : result.Duration;
        // 中文會議用簡體時，存檔前才轉（M§47.2、D154）
        var language = meeting.MeetingLanguage;
        var segments = result.Segments.Select((s, i) => new Segment
        {
            MeetingId = job.MeetingId, Seq = i, Start = s.Start, End = s.End, Text = settings.Script(s.Text, language), LowConfidence = s.LowConfidence,
            Speaker = result.Speakers[i], Kind = "final", Channel = result.Channels[i],
        }).ToList();
        // 拿到結果後被取消、會議被丟掉：不存逐字稿、不排後面的整理（同 Mac，每個引擎都經過這裡）；伺服器上那份也刪掉。
        // 跟存在同一個交易裡看：雲端剛套用別台剪短的版本時會取消這個工作（M§117.3），看完才存的話會把它蓋掉。
        // 整場確認語言換的語言：轉錄成功了才跟逐字稿一起存（M§138.3），之後的整理照新的語言
        var saved = db.Transaction(() =>
        {
            if (!IsStillRunning(job)) return false;
            db.SaveTranscript(job.MeetingId, segments, (int)Math.Round(savedDuration, MidpointRounding.AwayFromZero),
                result.Speakers.Max() ?? 0, result.Voices, transcribedWith, detected is { } heard ? (heard, original) : null);
            return true;
        });
        if (!saved)
        {
            RemoveServerJob(serverJob);
            return;
        }
        if (serverJob is not null)
        {
            if (job.Id is long jobId) db.SetJobPayload(jobId, Encode(payload.With(null, null, original)));
            RemoveServerJob(serverJob);
        }
        // 匿名使用統計（M§30.1）：語音長度、實際花的時間、引擎；說話者辨識跟 pipeline 的條件一樣
        Usage?.Transcribed(result.Duration, (DateTime.UtcNow - startedAt).TotalSeconds, onServer ? "server" : transcribedWith, meeting.MeetingLanguage,
            meeting.Source is "import" or "url", options.Diarize && result.Duration > 5);
        if (!onServer) Usage?.Accelerated(result.Duration, Acceleration?.Invoke(options.Engine) ?? UsageStats.Accel.None);   // R176.10
        // 說話者辨識的碰撞率（M§24.3）：可能把人併在一起時，逐字稿分頁會提示
        db.SetSpeakerCheck(job.MeetingId, result.DiarizationQuality?.MergeRisk);
        // 聲紋比對（M§21.4）：在整理之前，會議紀錄裡就會是名字
        if (settings.Voiceprints)
        {
            var matched = db.MatchVoiceprints(job.MeetingId);
            if (matched > 0) Log.Info($"voiceprints matched {matched} speakers");
        }
        // 說話者對到人物之後：照資料夾的條件放（M§72；人物的條件要先對到人）
        var filed = db.AutoFile(job.MeetingId);
        if (filed is not null) Organized?.Invoke(job.MeetingId, filed);
        if (settings.CompressAudio && Importer.Extension(meeting.AudioFile) == "wav") db.Enqueue(job.MeetingId, JobKind.Compress);
        // 校正在輔助線、整理在整理線，兩個同時開始（M§21.2、R20.1）。
        // 整理工具還沒準備好（沒登入、沒有 key…）就都不排，不會「整理失敗」（R45.4、M§34.2）
        var summarizerReady = settings.SummarizerReady;
        if (!summarizerReady) Log.Info("summarizer not ready, skip auto jobs");
        if (settings.CorrectTranscript && summarizerReady) db.Enqueue(job.MeetingId, JobKind.Correct);
        if (settings.AutoSummarize && summarizerReady)
        {
            db.Enqueue(job.MeetingId, JobKind.Summarize);
            // 還有預設名稱的說話者就猜名字（M§21.5）：在輔助線、校正後面，不擋整理
            if (db.Speakers(job.MeetingId).Any(s => s.NameSource == "default")) db.Enqueue(job.MeetingId, JobKind.NameSpeakers);
        }
        Wake();
    }

    /// <summary>刪掉伺服器上的工作（不等它：連不上時不拖住後面的整理；刪不掉伺服器自己會過期）</summary>
    void RemoveServerJob(string? remoteId)
    {
        if (remoteId is not null && Enterprise is { } enterprise) _ = ServerTranscriber.Remove(enterprise, remoteId);
    }

    /// <summary>
    /// 交給企業伺服器（M§36.3、design-windows §12.11）：解碼成 16 kHz 單聲道、寫成 16-bit WAV 上傳；說話者也在伺服器辨識（聲紋是同一個模型）。
    /// 回傳 null 表示被取消
    /// </summary>
    /// <param name="saved">記下（或清掉）伺服器上的工作時存進資料庫的 payload（整場確認換的語言跟著記，M§138.3）</param>
    ServerTranscriber.Result? TranscribeOnServer(Job job, RunningJob state, string audio, TranscriptionOptions options, TranscribePayload payload,
                                                 CancellationToken cancel, Func<string?, TranscribePayload> saved)
    {
        state.Stage = L.T("讀取錄音");
        var folder = Path.Combine(paths.Tmp, "enterprise-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var current = payload.RemoteId;
        try
        {
            var wav = Path.Combine(folder, "upload.wav");
            var (bytes, sha256) = ServerTranscriber.WriteWav(decoder.Decode(audio, cancel), wav);
            if (!IsStillRunning(job)) return null;
            var transcriber = new ServerTranscriber(Enterprise!)
            {
                Stage = s => state.Stage = s,
                Progress = p => state.Progress = p,
                ShouldContinue = () => IsStillRunning(job),
                SwitchToLocal = () => IsLocal(job),
                AutoLocalAfter = ServerAutoLocalAfter,
                CollectOnly = Decide(job, payload).CollectOnly,
                OnServer = note =>
                {
                    // 排完隊、等完伺服器開始轉：剩餘時間從這時候算
                    if (state.Server is { Queued: true } or { Waiting: true } && note is not ({ Queued: true } or { Waiting: true }))
                        state.EstimateFrom = (DateTime.UtcNow, state.Progress ?? 0);
                    state.Server = note;
                    KeepAwake(state, note is not { Waiting: true });
                    Changed?.Invoke();
                },
                OnRemoteId = remoteId =>
                {
                    current = remoteId;
                    // 「之後的會議也用拾音雲端轉錄」（R176.3）：雲端真的收了這場才改設定
                    if (remoteId is not null && state.AlwaysCloud)
                    {
                        state.AlwaysCloud = false;
                        ServerUse.SetTranscription(settings, true);
                    }
                    if (job.Id is long id) db.SetJobPayload(id, Encode(saved(remoteId)));
                },
            };
            // 說話者在伺服器辨識：不看這台電腦有沒有說話者辨識的模型
            return transcriber.Transcribe(wav, bytes, sha256, options with { Diarize = settings.Diarize }, payload.RemoteId, cancel).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            // 使用者按了取消：伺服器上那份也刪掉（同 Mac）。結束 app 的留著，下次接著拿
            RemoveServerJob(current);
            throw;
        }
        finally
        {
            LocalFiles.TryDeleteFolder(folder);
        }
    }

    // MARK: 重新辨識說話者（M§23.3、R22）

    /// <summary>只重跑說話者辨識，用這場記住的人數；逐字稿文字、校正、重點、會議紀錄都不動</summary>
    void Rediarize(Job job, RunningJob state, CancellationToken cancel)
    {
        if (db.Meeting(job.MeetingId) is not { } meeting) return;
        try
        {
            state.Stage = L.T("重新辨識說話者");
            var samples = decoder.Decode(paths.AudioPath(meeting), cancel);
            if (!IsStillRunning(job)) return;
            var output = engines.Diarize(samples, meeting.MinSpeakers, p => state.Progress = p, cancel);
            if (!IsStillRunning(job)) return;

            var segments = db.Segments(job.MeetingId);
            var transcribed = segments.Select(s => new TranscribedSegment(s.Start, s.End, s.Text, s.LowConfidence)).ToList();
            var (speakers, numbering) = SpeakerRules.AssignNumbering(output.Turns, transcribed);
            var source = meeting.Channels == "both" ? "mix" : meeting.Channels;
            var voices = new Dictionary<int, SpeakerVoice>();
            foreach (var (raw, number) in numbering)
                if (output.Voiceprints.TryGetValue(raw, out var embedding))
                    voices[number] = new SpeakerVoice(embedding, output.SpeechSeconds.GetValueOrDefault(raw), source);
            // 短句再跟每位說話者比一次（R34）；使用者改過的句子下面另外處理，不用查
            var locked = Enumerable.Range(0, segments.Count).Where(i => segments[i].SpeakerManual).ToHashSet();
            speakers = TranscriptionPipeline.Recheck(engines, transcribed, speakers, voices, samples, locked, cancel);
            var old = db.Speakers(job.MeetingId);
            // 使用者改過說話者的句子（M§24.2）不照新的結果，跟著原本那位說話者對應到的新說話者
            var assigned = speakers.ToList();
            var auto = Enumerable.Range(0, segments.Count).Where(i => !segments[i].SpeakerManual).ToList();
            var inherited = SpeakerRules.InheritNames(old, auto.Select(i => segments[i]).ToList(), auto.Select(i => speakers[i]).ToList());
            var mapping = SpeakerRules.OldToNew(segments, speakers);
            var extra = new Dictionary<int, int>();
            var next = (speakers.Max() ?? 0) + 1;
            for (var i = 0; i < segments.Count; i++)
            {
                if (!segments[i].SpeakerManual || segments[i].Speaker is not int o) continue;
                if (mapping.TryGetValue(o, out var n)) { assigned[i] = n; continue; }
                if (!extra.ContainsKey(o))
                {
                    extra[o] = next;
                    // 預設名稱不沿用（編號變了，用新編號的預設名稱）
                    if (old.FirstOrDefault(s => s.Idx == o) is { } speaker && speaker.NameSource != "default")
                        inherited[next] = new SpeakerRules.Inherited(speaker.Name, speaker.NameSource, speaker.PersonId);
                    next++;
                }
                assigned[i] = extra[o];
            }
            db.ReassignSpeakers(job.MeetingId, segments.Select((s, i) => (s.Id!.Value, assigned[i])).ToList(), voices, inherited);
            db.SetSpeakerCheck(job.MeetingId, output.Quality?.MergeRisk);
            // 沿用使用者取的名字：用新的、比較乾淨的分群重新學聲紋（自動帶入的名字本來就不學）。
            // 使用者說過不要用這個人的聲音（R130.2）：照名字（不分大小寫）沿用那個選擇，不偷偷學回去（M§104.1，同 Mac）
            var declined = old.Where(s => !s.LearnVoice).Select(s => s.Name.ToLowerInvariant()).ToHashSet();
            foreach (var (idx, item) in inherited.Where(p => p.Value.Source != "voiceprint"))
                db.LearnVoiceprint(job.MeetingId, idx, item.Name, item.Source, learn: !declined.Contains(item.Name.ToLowerInvariant()));
            if (settings.Voiceprints) db.MatchVoiceprints(job.MeetingId);
            if (settings.SummarizerReady && db.Speakers(job.MeetingId).Any(s => s.NameSource == "default"))
                db.Enqueue(job.MeetingId, JobKind.NameSpeakers);
            var count = assigned.Where(a => a is not null).Distinct().Count();
            Log.Info($"rediarized meeting {job.MeetingId}: {count} speakers, {inherited.Count} names kept");
            Rediarized?.Invoke(job.MeetingId, count, null);
            Wake();
        }
        catch (Exception e)
        {
            Rediarized?.Invoke(job.MeetingId, null, e);
            throw;
        }
    }

    // MARK: 猜說話者（M§21.5、R19.2）

    /// <summary>從對話內容猜還沒有名字的說話者，存成建議。輔助功能：失敗只記 log</summary>
    async Task NameSpeakers(Job job, RunningJob state, CancellationToken cancel)
    {
        try
        {
            if (db.Meeting(job.MeetingId) is not { } meeting) return;
            var provider = settings.Provider;
            if (provider == LLMProvider.None) return;
            var speakers = db.Speakers(job.MeetingId);
            var unnamed = speakers.Where(s => s.NameSource == "default").Select(s => s.Idx).ToList();
            var segments = db.Segments(job.MeetingId);
            if (unnamed.Count == 0 || segments.Count == 0) return;
            state.Provider = provider;
            state.Stage = L.T("猜說話者");
            var names = speakers.ToDictionary(s => s.Idx, s => s.Name);
            var language = meeting.MeetingLanguage;
            var context = new SpeakerNaming.Context(language, meeting.MeetingDate, meeting.Title, meeting.ParticipantList, db.PeopleNames(),
                GlossaryTerms(), unnamed,
                idx => names.TryGetValue(idx, out var n) ? n : language.DefaultSpeaker(idx),
                segments.Select(s => (s.Start, s.Speaker, s.Text)).ToList());
            using var use = LLMUse.Begin(job.MeetingId, "names");   // 送到雲端時帶這是哪一場的哪一種工作（M§109.7）
            var json = await llm.GenerateJson(provider, settings.Model, SpeakerNaming.System(language), SpeakerNaming.Prompt(context),
                SpeakerNaming.Format, cancel);
            var suggestions = SpeakerNaming.Validate(ParseSuggestions(json, provider), context);
            if (!IsStillRunning(job)) return;
            // 中文會議用簡體時，原因、名字轉成簡體（M§47.2）
            suggestions = suggestions.Select(s => s with { Name = settings.Script(s.Name, language), Reason = settings.Script(s.Reason, language) }).ToList();
            db.SaveSpeakerSuggestions(job.MeetingId, suggestions);
            Log.Info($"speaker names suggested: {suggestions.Count}");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error($"speaker naming failed: {e.LogSummary()}");
        }
    }

    static List<SpeakerNaming.Suggestion> ParseSuggestions(string json, LLMProvider provider)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("speakerNames").EnumerateArray().Select(e => new SpeakerNaming.Suggestion(
                e.GetProperty("speaker").GetInt32(), e.GetProperty("name").GetString() ?? "", e.GetProperty("reason").GetString() ?? "",
                e.GetProperty("time").GetString() ?? "")).ToList();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw LLMException.BadOutput(e.Message + provider.BadOutputHint());
        }
    }

    // MARK: 逐字稿校正（M§17.4）

    /// <summary>找出可能聽錯的字，存成待確認的建議。輔助功能：失敗不發通知、不影響整理會議紀錄，正在看這場時畫面說一聲（Corrected）</summary>
    async Task Correct(Job job, RunningJob state, CancellationToken cancel)
    {
        try
        {
            if (db.Meeting(job.MeetingId) is not { } meeting) return;
            var provider = settings.Provider;
            if (provider == LLMProvider.None) return;
            var segments = db.Segments(job.MeetingId);
            if (segments.Count == 0) return;
            state.Provider = provider;
            state.Stage = L.T("檢查可能聽錯的字");
            var language = meeting.MeetingLanguage;
            var names = db.Speakers(job.MeetingId).ToDictionary(s => s.Idx, s => s.Name);
            string? SpeakerName(int? idx) => idx is int i ? names.TryGetValue(i, out var n) ? n : language.DefaultSpeaker(i) : null;
            var context = new TranscriptCorrection.Context(language, meeting.Title, meeting.ParticipantList,
                names.Values.Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList(), GlossaryTerms(),
                segments.Select(s => (s.Text, SpeakerName(s.Speaker))).ToList());
            var result = new List<CorrectionSuggestion>();
            for (var start = 0; start < segments.Count; start += TranscriptCorrection.ChunkSize)
            {
                var end = Math.Min(start + TranscriptCorrection.ChunkSize, segments.Count);
                using var use = LLMUse.Begin(job.MeetingId, "correct");
                var json = await llm.GenerateJson(provider, settings.Model, TranscriptCorrection.System(language),
                    TranscriptCorrection.Prompt(context, start, end), TranscriptCorrection.Format, cancel);
                result.AddRange(TranscriptCorrection.Validate(ParseCorrections(json, provider), context, start, end));
                state.Progress = (double)end / segments.Count;
            }
            if (!IsStillRunning(job)) return;
            var corrections = result.Where(s => segments[s.Segment].Id is not null).Select(s => new Correction
            {
                // 中文會議用簡體時，建議和原因轉成簡體（原文照逐字稿，已經對過，M§47.2）
                MeetingId = job.MeetingId, SegmentId = segments[s.Segment].Id!.Value, Original = s.Original,
                Suggestion = settings.Script(s.Suggestion, language), Reason = settings.Script(s.Reason, language),
            }).ToList();
            db.SaveCorrections(job.MeetingId, corrections);
            Corrected?.Invoke(job.MeetingId, corrections.Count, null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error($"transcript correction failed: {e.LogSummary()}");
            Corrected?.Invoke(job.MeetingId, null, e);
        }
    }

    static List<CorrectionSuggestion> ParseCorrections(string json, LLMProvider provider)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("corrections").EnumerateArray().Select(e => new CorrectionSuggestion(
                e.GetProperty("segment").GetInt32(), e.GetProperty("original").GetString() ?? "", e.GetProperty("suggestion").GetString() ?? "",
                e.GetProperty("reason").GetString() ?? "")).ToList();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw LLMException.BadOutput(e.Message + provider.BadOutputHint());
        }
    }

    // MARK: 精簡逐字稿（R96、M§70）

    /// <summary>
    /// 每一句都存（同 Mac）：整理工具改過的用改過的，沒改的存原文（有沒有產生過看有沒有這份）；中文會議用簡體時轉成簡體。
    /// 失敗照一般的工作記下原因（逐字稿的「精簡」寫「上次產生精簡版失敗：…」）；輔助工作，不發通知
    /// </summary>
    async Task Clean(Job job, RunningJob state, CancellationToken cancel)
    {
        if (db.Meeting(job.MeetingId) is not { } meeting) return;
        var provider = settings.Provider;
        if (provider == LLMProvider.None) throw LLMException.NotConfigured(L.T("還沒設定整理工具，請到設定選擇 Claude、Codex 或 API"));
        var segments = db.Segments(job.MeetingId);
        if (segments.Count == 0) return;
        state.Provider = provider;
        state.Stage = L.T("產生精簡版");
        var language = meeting.MeetingLanguage;
        var context = new TranscriptCleanup.Context(language, segments.Select(s => s.Text).ToList(), settings.SimplifiedChinese(language));
        var changed = new Dictionary<int, string>();
        for (var start = 0; start < segments.Count; start += TranscriptCleanup.ChunkSize)
        {
            var end = Math.Min(start + TranscriptCleanup.ChunkSize, segments.Count);
            using var use = LLMUse.Begin(job.MeetingId, "cleanup");
            var json = await llm.GenerateJson(provider, settings.Model, TranscriptCleanup.System(language),
                TranscriptCleanup.Prompt(context, start, end), TranscriptCleanup.Format, cancel);
            foreach (var line in TranscriptCleanup.Validate(ParseCleanLines(json, provider), context, start, end)) changed[line.Segment] = line.Text;
            state.Progress = (double)end / segments.Count;
        }
        if (!IsStillRunning(job)) return;
        var lines = new Dictionary<long, string>();
        for (var i = 0; i < segments.Count; i++)
            if (segments[i].Id is long id) lines[id] = changed.TryGetValue(i, out var text) ? settings.Script(text, language) : segments[i].Text;
        db.SaveCleanLines(job.MeetingId, lines);
    }

    static List<TranscriptCleanup.Line> ParseCleanLines(string json, LLMProvider provider)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("lines").EnumerateArray().Select(e => new TranscriptCleanup.Line(
                e.GetProperty("segment").GetInt32(), e.GetProperty("text").GetString() ?? "")).ToList();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw LLMException.BadOutput(e.Message + provider.BadOutputHint());
        }
    }

    // MARK: 壓縮（M§6.4）

    async Task Compress(Job job, CancellationToken cancel)
    {
        if (db.Meeting(job.MeetingId) is not { } meeting || !paths.HasAudio(meeting) || Importer.Extension(meeting.AudioFile) != "wav") return;
        var source = paths.AudioPath(meeting);
        var output = Path.Combine(paths.Audio, $"{job.MeetingId}.m4a");
        LocalFiles.TryDelete(output);
        try { await compressor.Compress(source, output, cancel); }
        catch
        {
            LocalFiles.TryDelete(output);
            throw;
        }
        // 壓縮的時候工作被取消、會議被永久刪除了：不能留下沒有會議的 m4a（使用者以為錄音已經刪掉，同 Mac）
        if (!IsStillRunning(job))
        {
            LocalFiles.TryDelete(output);
            return;
        }
        // 刪掉唯一的原始錄音之前，確認壓好的檔案長度對得上（同 Mac）
        if (!SameLength(source, output))
        {
            Log.Error($"compress: length mismatch ({compressor.Seconds(source):0}s → {compressor.Seconds(output):0}s), keeping the original");
            LocalFiles.TryDelete(output);
            throw new IOException(L.T("無法建立壓縮工作"));
        }
        db.SetAudioFile(job.MeetingId, Path.GetFileName(output));
        // 先請播放器換成壓好的再刪：停在這場的會議頁時，「麥克風＋電腦聲音」的 wav 一直開著，Windows 刪不掉（M§6.4）
        AudioReplaced?.Invoke(job.MeetingId);
        if (!await LocalFiles.TryDeleteWithRetry(source)) Log.Error("compress: could not remove the original recording");
    }

    /// <summary>壓好的跟原本一樣長（差 1 秒或 1% 以內）：可以刪掉原本的</summary>
    internal bool SameLength(string original, string compressed) =>
        compressor.Seconds(original) is double before && compressor.Seconds(compressed) is double after && Math.Abs(after - before) <= Math.Max(1, before * 0.01);

    // MARK: 整理（M§8）

    /// <summary>回傳要不要發通知：草稿沒做（正式逐字稿已經好了）、正式版取代了草稿、只補上每個人的重點時不發</summary>
    async Task<bool> Summarize(Job job, RunningJob state, List<ReviewAnswer>? answers, bool draft, CancellationToken cancel, bool peopleOnly = false,
                               bool review = false)
    {
        if (db.Meeting(job.MeetingId) is not { } meeting) return false;
        // 草稿（M§21.3）：正式逐字稿已經好了就不做（短的會議轉錄比較快）
        if (draft && db.Segments(job.MeetingId).Count > 0) return false;
        var provider = settings.Provider;
        if (provider == LLMProvider.None)
            throw LLMException.NotConfigured(settings.NeedsProviderSetup ? L.T("還沒設定整理工具，請到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，請到設定改成 Claude、Codex 或 API"));
        state.Provider = provider;
        state.Stage = draft ? L.T("整理草稿") : review ? L.T("找不確定的地方") : answers is null ? L.T("整理") : L.T("校稿");
        var segments = db.Segments(job.MeetingId, draft ? "live" : "final");
        if (segments.Count == 0 && meeting.UserNotes.Length == 0) throw LLMException.Failed(L.T("還沒有逐字稿，請先完成轉錄"));
        var templates = db.Templates();
        var template = templates.FirstOrDefault(t => t.Id == meeting.TemplateId) ?? templates.FirstOrDefault(t => t.Id == "general");
        var definition = template?.DefinitionFor(meeting.MeetingLanguage) ?? TemplateDefinition.Decode("{}");
        // 只補上每個人的重點（M§66）：範本只要 people（說明、額外指示照舊，沒有自訂段落），整理完只換掉 people，其他段落不動
        if (peopleOnly)
        {
            if (meeting.DecodedNotes is null) return false;
            definition = new TemplateDefinition(definition.Description, ["people"], [], definition.Instruction);
        }
        // 再找不確定的地方（M§88）：範本不要任何段落，只剩待確認
        if (review)
        {
            if (meeting.DecodedNotes is null) return false;
            definition = new TemplateDefinition(definition.Description, [], [], definition.Instruction);
        }
        var asked = review ? db.AskedReviewQuestions(job.MeetingId) : [];
        var context = new NotesContext(meeting, segments, db.Speakers(job.MeetingId).ToDictionary(s => s.Idx, s => s.Name),
            db.Bookmarks(job.MeetingId), GlossaryTerms(), definition,
            db.Documents(job.MeetingId).Select(DocumentText.From).ToList());
        string prompt;
        if (answers is not null)
        {
            if (meeting.DecodedNotes is not { } current) return false;
            prompt = NotesPrompt.Revise(context, current, answers);
        }
        else if (review && meeting.DecodedNotes is { } shown) prompt = NotesPrompt.MoreReview(context, shown, asked);
        else prompt = NotesPrompt.Summarize(context);
        using var use = LLMUse.Begin(job.MeetingId, draft ? "draft" : review ? "review" : peopleOnly ? "people" : answers is null ? "summarize" : "revise");
        var notes = await llm.Generate(provider, settings.Model, NotesPrompt.System(meeting.MeetingLanguage, context.Documents is { Count: > 0 }), prompt, cancel);
        if (!IsStillRunning(job)) return false;
        // 中文會議用簡體時，整理完才轉（提示詞照舊，M§47.2、D154）
        var simplified = settings.SimplifiedChinese(meeting.MeetingLanguage);
        if (simplified) notes = notes.Simplified();
        // 存紀錄：整理的期間改了說話者的名字時，整理工具寫的還是開始時的名字，先換成現在的（M§21.6、D296，同 Mac）。
        // 讀名字和存紀錄在同一個交易裡：改名在 UI 執行緒，中間不會又被改。save 拿到換好的紀錄
        T Saving<T>(Func<MeetingNotes, T> save) => db.Transaction(() =>
        {
            var names = db.Speakers(job.MeetingId).ToDictionary(s => s.Idx, s => s.Name);
            var renamed = context.RenamedSpeakers(names, db.Segments(job.MeetingId, draft ? "live" : "final"), simplified);
            var written = notes;
            // 修正的期間確認過、略過的題目：整理工具照開始時的紀錄回，換名字之前比
            if (answers is not null && meeting.DecodedNotes is { } start && db.Meeting(job.MeetingId)?.DecodedNotes is { } current)
                written = written.WithoutReviewItemsResolvedBetween(start, current, renamed, context.SpeakerNames(names), simplified, SpeakerNames.IsDefault);
            return save(written.ReplacingSpeakerNames(renamed, SpeakerNames.IsDefault, simplified));
        });
        if (peopleOnly)
        {
            // 整理的期間紀錄可能被改過：用現在的紀錄，只換掉 people
            return Saving(written =>
            {
                if (db.Meeting(job.MeetingId)?.DecodedNotes is { } current)
                    db.SaveNotes(job.MeetingId, current with { People = written.People }, null, L.T("補上每個人的重點"), NotesSource.Edit);
                return false;
            });
        }
        if (review)
        {
            // 去掉空的、問過的（同一題只留一次），接在現在的紀錄後面；其他段落不動。問過的題目寫的是開始時的名字，換名字之前比；
            // 簡體時名字可能是繁體，轉過再比
            var seen = asked.Select(question => MeetingNotes.QuestionKey(simplified ? ChineseScript.ToSimplified(question) : question)).ToHashSet();
            var isNew = notes.ReviewItems.Select(item => MeetingNotes.QuestionKey(item.Question) is { Length: > 0 } key && seen.Add(key)).ToList();
            var found = Saving(written =>
            {
                var items = written.ReviewItems.Where((_, i) => isNew[i]).ToList();
                if (items.Count > 0 && db.Meeting(job.MeetingId)?.DecodedNotes is { } latest)
                    db.SaveNotes(job.MeetingId, latest with { ReviewItems = [.. latest.ReviewItems, .. items] }, null, L.T("再找不確定的地方"), NotesSource.Edit);
                return items.Count;
            });
            MoreReviewFound?.Invoke(job.MeetingId, found);
            return false;
        }
        if (draft)
        {
            return Saving(written =>
            {
                // 整理草稿的期間正式逐字稿好了、或已經有會議紀錄：丟掉草稿
                if (db.Segments(job.MeetingId).Count > 0 || db.Meeting(job.MeetingId)?.Notes is not null) return false;
                db.SaveNotes(job.MeetingId, written, provider.Code(), L.T("草稿"), NotesSource.Draft, template?.Id);
                return true;
            });
        }
        var hadDraft = db.Meeting(job.MeetingId)?.NotesDraft ?? 0;
        var replacedEdited = Saving(written => db.SaveNotes(job.MeetingId, written, provider.Code(), answers is null ? L.T("重新整理") : L.T("校稿"),
            answers is null ? NotesSource.Generated : NotesSource.Revised, template?.Id));
        if (replacedEdited) EditedDraftReplaced?.Invoke(job.MeetingId);
        // 整理完有標題了，照資料夾的條件放（M§72）
        if (db.AutoFile(job.MeetingId) is { } folder) Organized?.Invoke(job.MeetingId, folder);
        return answers is not null || hadDraft == 0;
    }
}
