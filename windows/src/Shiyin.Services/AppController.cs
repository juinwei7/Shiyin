using Shiyin.Data;
using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services.Capture;

namespace Shiyin.Services;

/// <summary>匯出 docx、PDF、錄音（平台的部分：OpenXml、WebView2、Media Foundation，design-windows §13）</summary>
public interface IExportPlatform
{
    Task NotesPdf(ExportBundle bundle, string path, CancellationToken cancel);
    Task NotesDocx(ExportBundle bundle, string path, CancellationToken cancel);
    Task TranscriptDocx(ExportBundle bundle, bool times, bool speakers, string path, CancellationToken cancel);
    /// <summary>心智圖（M§42.4、design-windows §11.10）：PNG 是 2 倍、PDF 一頁跟圖一樣大</summary>
    Task MindMapPng(Notes.MindMap.Layout layout, MeetingLanguage language, string path, CancellationToken cancel);
    Task MindMapPdf(Notes.MindMap.Layout layout, MeetingLanguage language, string path, CancellationToken cancel);
    /// <summary>
    /// 錄音轉成 m4a 或 wav（同格式時直接複製）。mixChannels：「麥克風＋電腦聲音」的錄音，m4a 兩個聲道混在一起（R73.2）；
    /// progress：完成的比例（R120），直接複製時不回報
    /// </summary>
    Task Audio(string source, string format, string path, bool mixChannels, IProgress<double>? progress, CancellationToken cancel);
}

public enum ExportItem { Notes, MindMap, Transcript, Audio, Package }

/// <summary>幾場會議都在同一個資料夾（「移到資料夾」的選單，M§62）：FolderId 是那個資料夾，null 是都不在資料夾裡（R118）</summary>
public sealed record CommonFolder(long? FolderId);

public static class ExportItems
{
    public static string Label(this ExportItem item) => item switch
    {
        ExportItem.Notes => L.T("會議紀錄"),
        ExportItem.MindMap => L.T("心智圖"),
        ExportItem.Transcript => L.T("逐字稿"),
        ExportItem.Audio => L.T("錄音"),
        _ => L.T("整場會議（.shiyin）"),
    };

    public static string[] Formats(this ExportItem item) => item switch
    {
        ExportItem.Notes => ["md", "pdf", "docx"],
        ExportItem.MindMap => ["png", "pdf", "svg"],
        ExportItem.Transcript => ["txt", "md", "srt", "vtt", "docx"],
        ExportItem.Audio => ["m4a", "wav"],
        _ => ["shiyin"],
    };
}

/// <summary>
/// 會議的操作（同 Mac 的 AppModel，不含畫面的狀態）：匯入、錄音存檔、當掉後復原、垃圾桶、重新轉錄、說話者的修正、整理、校正。
/// 畫面（ViewModel）傳入要操作哪一場會議；結果用 Notice、Error 事件告訴使用者，資料改了用 Changed 通知重讀
/// </summary>
public sealed partial class AppController
{
    public AppDatabase Db { get; }
    public AppSettings Settings { get; }
    public ShiyinPaths Paths { get; }
    public ModelStore Models { get; }
    public JobRunner Runner { get; }
    public Recorder Recorder { get; }
    /// <summary>匿名使用統計（design-windows §12.10）；沒給（測試）就不累計</summary>
    public UsageStats? Usage { get; init; }
    /// <summary>動態（R146、M§123.1）：錄音存好時寫「錄音完成」；沒給（測試）就不寫</summary>
    public ActivityLog? Activity { get; init; }
    /// <summary>偵測會議（R184）：因為會議 app 在開會才開始錄的要告訴它；沒給（測試）就不說</summary>
    public MeetingDetector? Detector { get; init; }
    /// <summary>因為會議結束而自動停止的那場（R95）：AppHost 停止錄音前設，錄音存好時動態寫原因 meetingEnd（同 Mac 的 meetingEndStopped）</summary>
    public long? MeetingEndStopped { get; set; }
    readonly IAudioDecoder decoder;
    readonly IExportPlatform? exporter;
    readonly string appVersion;

    /// <summary>給使用者看的訊息（一般提示、錯誤）</summary>
    public event Action<string>? Notice;
    public event Action<string>? Error;
    /// <summary>沒人說話太久，自動停止了錄音（R48.2）：App 送通知（會議 id、標題）</summary>
    public event Action<long, string>? IdleStopped;
    /// <summary>到了定時停止的時間，自動停止了（R110.3）：會議 id、標題</summary>
    public event Action<long, string>? TimerStopped;
    /// <summary>資料改了：會議 id（null 是列表也要重讀）</summary>
    public event Action<long?>? Changed;
    /// <summary>AI 工具（本地 MCP）在另一個程序改了資料庫（M§133.4）：畫面看正在看的那場是不是被移到垃圾桶了。在 UI 執行緒，接著來 Changed</summary>
    public event Action? ExternalChanged;
    /// <summary>要顯示這場會議（匯入完、錄音開始、點了通知）</summary>
    public event Action<long>? Reveal;
    /// <summary>偵測到開會、自己開始錄了（R184）：使用者正在用主視窗時不換畫面</summary>
    public event Action<long>? StartedAutomatically;
    /// <summary>自動開始的那場不到 1 分鐘就結束，放到垃圾桶了（R184.4）：還停在那一場的話回到原本看的。排在 Changed 前面</summary>
    public event Action<long>? Discarded;
    /// <summary>從會議的提醒、自動開始的錄音開始不了（R184.2）：在倒數的地方說一聲</summary>
    public event Action<MeetingDetector.MeetingApp>? StartFailed;
    /// <summary>一次還原了好幾場（R88、M§62）：回到會議列表、選取那幾場</summary>
    public event Action<IReadOnlyList<long>>? RevealMany;
    /// <summary>要換掉、刪掉這場會議的錄音檔（編輯會議、分成兩場、還原、永久刪除）：畫面先停止播放、放掉檔案。在呼叫的執行緒上同步觸發</summary>
    public event Action<long>? ReleasingAudio;
    /// <summary>錄音檔換了（編輯會議、分成兩場、還原，design-windows §11.40）：畫面重新載入播放器</summary>
    public event Action<long>? AudioReplaced;
    /// <summary>再找不確定的地方做完（M§88）：會議 id、多找到幾題</summary>
    public event Action<long, int>? MoreReviewFound;
    /// <summary>檢查可能聽錯的字做完（找到幾處）或失敗（GitHub #60）：App 在選取中的那場說一聲</summary>
    public event Action<long, int?, Exception?>? Corrected;
    /// <summary>重新辨識說話者做完：會議 id、分出幾位；失敗、取消是 null（失敗的原因另外走 Error）</summary>
    public event Action<long, int?>? Rediarized;
    /// <summary>這次選取期間送出過待確認的會議（R114.5、M§88）：題目都處理完時紀錄頂部顯示「再找不確定的地方」；App 換會議時清掉</summary>
    public HashSet<long> ReviewFinished { get; } = [];

    /// <summary>正在匯入的檔案數，側邊欄下方顯示（M§21.13、R20.4）</summary>
    public int ImportingCount => Volatile.Read(ref importing);
    int importing;

    /// <summary>文字辨識（Platform 的 Windows.Media.Ocr）；沒給（測試）時掃描的 PDF、圖片讀不出文字</summary>
    public IDocumentOcr? Ocr { get; init; }
    /// <summary>正在讀取的參考文件：會議 id → 檔名（M§39.4）。只在畫面的執行緒改</summary>
    public Dictionary<long, List<string>> ReadingDocuments { get; } = [];
    /// <summary>已經有會議紀錄、之後才加入或移除文件的會議（R61.8）：紀錄分頁頂部提示重新整理。只記在記憶體</summary>
    public HashSet<long> DocumentsChanged { get; } = [];

    public AppController(AppDatabase db, AppSettings settings, ShiyinPaths paths, ModelStore models, JobRunner runner, Recorder recorder,
                         IAudioDecoder decoder, IExportPlatform? exporter, string appVersion)
    {
        (Db, Settings, Paths, Models, Runner, Recorder) = (db, settings, paths, models, runner, recorder);
        (this.decoder, this.exporter, this.appVersion) = (decoder, exporter, appVersion);
        NoteItems = new NoteItemEditing(this);
        recorder.Finished += RecordingFinished;
        recorder.LiveFinished += EnqueueDraftNotes;
        recorder.LiveFinal += (id, start, end, text) =>
        {
            try { db.AppendLiveSegment(id, start, end, text); } catch (Exception e) { Log.Error($"append live failed: {e.GetType().Name}"); }
        };
        recorder.LanguageChanged += (id, language, source) => Perform(id, () => db.SetLanguage(id, language, source));
        runner.Rediarized += (id, count, error) =>
        {
            Rediarized?.Invoke(id, count);
            if (count is null && error is not null and not OperationCanceledException) Error?.Invoke(L.F("重新辨識說話者失敗：%@", error.Message));
        };
        runner.EditedDraftReplaced += _ =>
            Notice?.Invoke(L.T("正式版的會議紀錄好了；你改過的草稿留在版本紀錄裡，按紀錄分頁「編輯」旁的「復原上一版」可以找回"));
        runner.Changed += () => Changed?.Invoke(null);
        // 自動放進資料夾了（M§72）
        runner.Organized += Organized;
        // 再找不確定的地方做完（M§88）：找到時 App 展開待確認
        runner.Corrected += (id, count, error) => Corrected?.Invoke(id, count, error);
        runner.MoreReviewFound += (id, count) =>
        {
            Notice?.Invoke(count > 0 ? L.F("多找到 %lld 個不確定的地方", count) : L.T("沒有找到其他不確定的地方"));
            MoreReviewFound?.Invoke(id, count);
        };
    }

    /// <summary>啟動時：內建範本、清掉上次的暫存、過期的垃圾桶、復原錄音、開始工作佇列（同 Mac 的 AppModel.start）</summary>
    public void Start()
    {
        Db.SeedTemplates();
        CleanUpPreviousRun();
        // 先放好換到一半的錄音，再清垃圾桶：分出去的那場的錄音照原本那場的紀錄放，那場清掉了就認不出來
        RecoverEditedAudio();
        PurgeExpiredTrash();
        PurgeExpiredEdits();
        RecoverRecordings();
        _ = Task.Run(RemoveLeftoverOriginals);
        Runner.Start();
        Models.AutoStart(ModelStore.Model.LanguageDetection);   // 語言偵測模型很小（60 MB），先下載好
    }

    /// <summary>
    /// AI 工具（本地 MCP）在另一個程序改了資料庫（M§133.4、design-windows §11.80；AppHost 收到具名事件後在 UI 執行緒叫）：
    /// 畫面先處理正在看的那場（ExternalChanged），再整個重新載入、雲端紀錄排同步（Changed，同 Mac 的 reload）
    /// </summary>
    public void ExternalChange()
    {
        ExternalChanged?.Invoke();
        Changed?.Invoke(null);
    }

    /// <summary>做資料庫的動作；失敗時顯示錯誤、回傳 false</summary>
    bool Perform(long? meetingId, Action work)
    {
        var ok = true;
        try { work(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Error?.Invoke(e.Message); ok = false; }
        Changed?.Invoke(meetingId);
        return ok;
    }

    // MARK: 狀態

    public MeetingStatus Status(MeetingRow row) => Status(row.Id, row.LatestJob, row.ReviewCount);

    public MeetingStatus Status(long meetingId, Job? latestJob, int reviewCount)
    {
        if (Recorder.MeetingId == meetingId) return new MeetingStatus.Recording();
        if (Runner.ShownJob(meetingId) is { } running)
            // 從網址匯入的下載同轉錄顯示進度（「下載中 45%」，M§131.5）
            return running.Job.Kind is JobKind.Transcribe or JobKind.Download
                ? new MeetingStatus.Transcribing(running.ShownProgress, running.Stage) : new MeetingStatus.Summarizing();
        if (latestJob is not null)
            switch (latestJob.Status)
            {
                case JobStatus.Queued or JobStatus.Running: return new MeetingStatus.Queued();
                case JobStatus.Failed: return new MeetingStatus.Failed(latestJob.Kind, latestJob.Error ?? "");
                case JobStatus.Cancelled when latestJob.Kind is JobKind.Transcribe or JobKind.Download: return new MeetingStatus.Cancelled();
            }
        return reviewCount > 0 ? new MeetingStatus.Review(reviewCount) : new MeetingStatus.Done();
    }

    public MeetingStatus Status(MeetingDetail detail) => Status(detail.Meeting.Id!.Value, detail.LatestJob, detail.ReviewCount);

    /// <summary>紀錄現在鎖著：在轉錄、整理的時候不能改。轉錄還在排隊、先看到草稿的可以：改過的草稿，正式版好了會留在版本紀錄（M§21.3，同 Mac）</summary>
    public bool NotesLocked(MeetingDetail detail) => NotesLocked(detail.Meeting, detail.LatestJob);

    /// <summary>壓縮、校正、猜說話者這些輔助的工作不會換掉紀錄，狀態本來就不看它們（StatusJobs）：排著、在跑都能改</summary>
    bool NotesLocked(Meeting meeting, Job? latestJob) => Status(meeting.Id!.Value, latestJob, 0) is { IsActive: true } status
        && !(status is MeetingStatus.Queued && latestJob is { Kind: JobKind.Transcribe, Status: JobStatus.Queued } && meeting.NotesDraft != 0);

    /// <summary>有錄音可以轉，還沒有正式逐字稿（R174、M§146，同 Mac）。錄音只在雲端的也算：按下去先下載</summary>
    bool MissingTranscript(MeetingDetail detail) => detail.Segments.Count == 0 && (detail.AudioInCloud || Paths.HasAudio(detail.Meeting));

    /// <summary>整理失敗是因為沒有逐字稿、也沒有筆記可以整理（R174.1）：再整理幾次都一樣，「重試」要先轉錄</summary>
    public bool RetryTranscribes(MeetingDetail detail) => detail.LatestJob is { Kind: JobKind.Summarize, Status: JobStatus.Failed }
        && detail.Meeting.UserNotes.Length == 0 && MissingTranscript(detail);

    /// <summary>
    /// 沒有逐字稿的分頁要不要放「開始轉錄」（R174.2）：不在垃圾桶、沒有工作在跑（正在套用編輯、還在匯入也算，錄音還沒換好、還沒複製完），
    /// 上面那一條也沒有轉錄的按鈕（轉錄失敗、取消、RetryTranscribes）
    /// </summary>
    public bool OffersTranscription(MeetingDetail detail) => MissingTranscript(detail) && !RetryTranscribes(detail)
        && detail.Meeting.DeletedAt is null && ApplyingEdit != detail.Meeting.Id && !StillImporting(detail.Meeting)
        && Status(detail) is { IsActive: false } and not (MeetingStatus.Cancelled or MeetingStatus.Failed { Kind: JobKind.Transcribe });

    /// <summary>
    /// 匯入先建會議、複製完錄音才排轉錄：這中間按轉錄會讀到一半的檔案，複製完又排一次。
    /// 同步來的、匯入的 .shiyin 也沒有工作，有逐字稿、不是匯入的錄音檔就不擋
    /// </summary>
    bool StillImporting(Meeting meeting) => ImportingCount > 0 && meeting.Source == "import"
        && Db.LatestJob(meeting.Id!.Value) is null && Db.Segments(meeting.Id!.Value).Count == 0;

    /// <summary>這場會議是在模型下載好之前用快速辨識轉錄的，現在可以用 Breeze 重新轉錄（M§21.17）；固定用 Qwen 的語言（粵語）看 Qwen（M§41.3）</summary>
    public bool CanUpgradeTranscript(Meeting meeting) =>
        meeting.TranscribedWith == "system" && !Settings.UseFastTranscriber && Paths.HasAudio(meeting) && meeting.DeletedAt is null
        && Models.IsInstalled(meeting.MeetingLanguage.Profile.Transcription.Model == "qwen" ? ModelStore.Model.Qwen : ModelStore.Transcription(meeting.MeetingLanguage));

    // MARK: 搜尋（R9.1）

    public List<SearchHit> Search(string query) => query.Trim().Length == 0 ? [] : Db.Search(query);
}
