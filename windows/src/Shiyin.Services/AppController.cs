using System.Text;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services.Capture;
using Shiyin.Text;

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
    /// <summary>要顯示這場會議（匯入完、錄音開始、點了通知）</summary>
    public event Action<long>? Reveal;
    /// <summary>一次還原了好幾場（R88、M§62）：回到會議列表、選取那幾場</summary>
    public event Action<IReadOnlyList<long>>? RevealMany;
    /// <summary>要換掉、刪掉這場會議的錄音檔（編輯會議、分成兩場、還原、永久刪除）：畫面先停止播放、放掉檔案。在呼叫的執行緒上同步觸發</summary>
    public event Action<long>? ReleasingAudio;
    /// <summary>錄音檔換了（編輯會議、分成兩場、還原，design-windows §11.40）：畫面重新載入播放器</summary>
    public event Action<long>? AudioReplaced;
    /// <summary>再找不確定的地方做完（M§88）：會議 id、多找到幾題</summary>
    public event Action<long, int>? MoreReviewFound;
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
        recorder.Finished += RecordingFinished;
        recorder.LiveFinished += EnqueueDraftNotes;
        recorder.LiveFinal += (id, start, end, text) =>
        {
            try { db.AppendLiveSegment(id, start, end, text); } catch (Exception e) { Log.Error($"append live failed: {e.GetType().Name}"); }
        };
        recorder.LanguageChanged += (id, language) => Perform(id, () => db.SetLanguage(id, language));
        runner.Rediarized += (id, count, error) =>
        {
            if (count is int n) Notice?.Invoke(L.F("已重新辨識說話者：分出 %lld 位。名字請再確認一下；會議紀錄要更新的話，請重新整理會議紀錄。", n));
            else if (error is not null and not OperationCanceledException) Error?.Invoke(L.F("重新辨識說話者失敗：%@", error.Message));
        };
        runner.EditedDraftReplaced += _ =>
            Notice?.Invoke(L.T("正式版的會議紀錄好了；你改過的草稿留在版本紀錄裡，按紀錄分頁「編輯」旁的「復原上一版」可以找回"));
        runner.Changed += () => Changed?.Invoke(null);
        // 自動放進資料夾了（M§72）
        runner.Organized += Organized;
        // 再找不確定的地方做完（M§88）：找到時 App 展開待確認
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
        PurgeExpiredTrash();
        PurgeExpiredEdits();
        RecoverRecordings();
        Runner.Start();
        // 語言偵測模型很小（60 MB），開著自動偵測就先下載好
        if (Settings.AutoDetectLanguage) Models.AutoStart(ModelStore.Model.LanguageDetection);
    }

    void Perform(long? meetingId, Action work)
    {
        try { work(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Error?.Invoke(e.Message); }
        Changed?.Invoke(meetingId);
    }

    // MARK: 狀態

    public MeetingStatus Status(MeetingRow row) => Status(row.Id, row.LatestJob, row.ReviewCount);

    public MeetingStatus Status(long meetingId, Job? latestJob, int reviewCount)
    {
        if (Recorder.MeetingId == meetingId) return new MeetingStatus.Recording();
        if (Runner.RunningJob(meetingId) is { } running)
            return running.Job.Kind == JobKind.Transcribe ? new MeetingStatus.Transcribing(running.Progress, running.Stage) : new MeetingStatus.Summarizing();
        if (latestJob is not null)
            switch (latestJob.Status)
            {
                case JobStatus.Queued or JobStatus.Running: return new MeetingStatus.Queued();
                case JobStatus.Failed: return new MeetingStatus.Failed(latestJob.Kind, latestJob.Error ?? "");
                case JobStatus.Cancelled when latestJob.Kind == JobKind.Transcribe: return new MeetingStatus.Cancelled();
            }
        return reviewCount > 0 ? new MeetingStatus.Review(reviewCount) : new MeetingStatus.Done();
    }

    public MeetingStatus Status(MeetingDetail detail) => Status(detail.Meeting.Id!.Value, detail.LatestJob, detail.ReviewCount);

    /// <summary>這場會議是在模型下載好之前用快速辨識轉錄的，現在可以用 Breeze 重新轉錄（M§21.17）；固定用 Qwen 的語言（粵語）看 Qwen（M§41.3）</summary>
    public bool CanUpgradeTranscript(Meeting meeting) =>
        meeting.TranscribedWith == "system" && !Settings.UseFastTranscriber && Paths.HasAudio(meeting) && meeting.DeletedAt is null
        && Models.IsInstalled(meeting.MeetingLanguage.Profile.Transcription.Model == "qwen" ? ModelStore.Model.Qwen : ModelStore.Transcription(meeting.MeetingLanguage));

    // MARK: 資料夾（R9.2；R118 起用 id 辨識，名字只用來顯示）

    public void MoveToFolder(long id, long? folderId) => MoveToFolder([id], folderId);

    /// <summary>移到資料夾（R9.2）；folderId 是 null 時移出資料夾。多選時一起移（R88、M§62），已經在那裡的跳過</summary>
    public void MoveToFolder(IReadOnlyList<long> ids, long? folderId)
    {
        var name = Db.FolderName(folderId);
        var targets = ids.Where(id => Db.Meeting(id)?.FolderId != folderId).ToList();
        if (targets.Count == 0)
        {
            if (ids.Count == 1) Notice?.Invoke(folderId is null ? L.T("這場會議沒有在任何資料夾裡") : L.F("這場會議已經在「%@」", name));
            else if (ids.Count > 1) Notice?.Invoke(folderId is null ? L.T("這些會議都沒有在資料夾裡") : L.F("這些會議都已經在「%@」", name));
            return;
        }
        Perform(null, () => Db.SetFolder(targets, folderId));
        if (targets.Count == 1) Notice?.Invoke(folderId is null ? L.T("已移出資料夾") : L.F("已移到「%@」", name));
        else Notice?.Invoke(folderId is null ? L.F("已把 %lld 場會議移出資料夾", targets.Count) : L.F("已把 %lld 場會議移到「%@」", targets.Count, name));
    }

    /// <summary>「新資料夾…」（從會議的選單建的）：建好後把會議移進去；同名的已經有就移進那一個（R102）</summary>
    public void MoveToNewFolder(IReadOnlyList<long> ids, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return;
        long? id = null;
        Perform(null, () => id = Db.CreateFolder(trimmed));
        if (id is long folderId) MoveToFolder(ids, folderId);
    }

    /// <summary>
    /// 這幾場會議都在同一個資料夾時是那個資料夾（FolderId 是 null：都不在資料夾裡），不一樣時是 null（「移到資料夾」的選單，M§62）
    /// </summary>
    public static CommonFolder? CommonFolderOf(IEnumerable<MeetingRow> rows, IReadOnlyCollection<long> ids)
    {
        var folders = rows.Where(r => ids.Contains(r.Id)).Select(r => r.Meeting.FolderId).Distinct().ToList();
        return folders.Count == 1 ? new CommonFolder(folders[0]) : null;
    }

    /// <summary>
    /// 重新命名（R118：只改資料夾那一筆）；改成已經有的名字時合併進那一個（M§92.2）。合併時側欄拿掉原本那個的鍵（留下的那個照舊的位置）。
    /// 回傳最後留下的資料夾 id（正在看原本那個時，畫面換成看留下的那個）
    /// </summary>
    public long RenameFolder(long id, string newName)
    {
        var name = newName.Trim();
        if (name.Length == 0 || name == Db.FolderName(id)) return id;
        var kept = id;
        Perform(null, () => kept = Db.RenameFolder(id, name));
        if (kept != id)
        {
            SidebarCollapse.SetRow(Settings, SidebarCollapse.FolderKey(id), false);
            SidebarDrag.Remove(Settings, SidebarCollapse.FolderKey(id));
        }
        return kept;
    }

    /// <summary>
    /// 建一個空的資料夾（R104、M§78，「資料夾」標題的「+」、DEBUG 的 foldernew）：已經有同名的資料夾時不建。回傳新資料夾的 id
    /// </summary>
    public long? CreateFolder(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0 || Db.Folders().Any(f => f.Name == trimmed)) return null;
        long? id = null;
        Perform(null, () => id = Db.CreateFolder(trimmed));
        Notice?.Invoke(L.F("已建立資料夾「%@」", trimmed));
        return id;
    }

    /// <summary>刪除資料夾：會議留著，移回「不在資料夾」，條件一起刪；側欄展開、排序的鍵拿掉（R101、R103）</summary>
    public void DeleteFolder(long id)
    {
        SidebarCollapse.SetRow(Settings, SidebarCollapse.FolderKey(id), false);
        SidebarDrag.Remove(Settings, SidebarCollapse.FolderKey(id));
        Perform(null, () => Db.DeleteFolder(id));
    }

    // MARK: 匯入（R3）

    /// <summary>
    /// 拖進來或選的檔案：封包、逐字稿、Markdown 直接匯入；回傳要問匯入選項的錄音、影片（R1.2）。
    /// selected：目前選的會議（Markdown 筆記加到那一場）
    /// </summary>
    public List<string> RequestImport(IReadOnlyList<string> files, long? folder, long? selected)
    {
        // 文件加到選取中的會議（R61.1、R61.3）；其他照舊匯入
        var documents = files.Where(DocumentReader.IsDroppedDocument).ToList();
        if (documents.Count > 0)
        {
            AddDroppedDocuments(documents, selected);
            files = files.Where(f => !DocumentReader.IsDroppedDocument(f)).ToList();
            if (files.Count == 0) return [];
        }
        var packages = files.Where(f => Importer.Extension(f) == "shiyin").ToList();
        var transcripts = files.Where(f => Importer.TranscriptExtensions.Contains(Importer.Extension(f))).ToList();
        var markdown = files.Where(f => Importer.MarkdownExtensions.Contains(Importer.Extension(f))).ToList();
        foreach (var p in packages) ImportPackage(p, folder);
        foreach (var t in transcripts) ImportTranscript(t, folder);
        if (markdown.Count > 0) ImportMarkdownNotes(markdown, folder, selected);
        var media = files.Where(Importer.IsMedia).ToList();
        if (media.Count == 0 && packages.Count == 0 && transcripts.Count == 0 && markdown.Count == 0)
            Error?.Invoke(L.T("只能匯入錄音、影片、逐字稿（srt、vtt、txt）、Markdown 或 .shiyin 檔"));
        return media;
    }

    /// <summary>匯入選項按「匯入」：多個檔案時標題、日期各自推算</summary>
    public Task ConfirmImport(IReadOnlyList<string> files, ImportOptions options, long? folder) =>
        ImportFiles(files, files.Count == 1 ? options
            : new ImportOptions { Participants = options.Participants, TemplateId = options.TemplateId, Language = options.Language }, folder);

    /// <summary>從檔案總管開、拖到圖示上：不跳對話框，直接用預設值</summary>
    public Task ImportDirectly(IReadOnlyList<string> files, long? folder, long? selected)
    {
        var other = files.Where(f => !Importer.IsMedia(f)).ToList();
        if (other.Count > 0) RequestImport(other, folder, selected);
        return ImportFiles(files.Where(Importer.IsMedia).ToList(), new ImportOptions(), folder);
    }

    /// <summary>複製檔案在背景做，大檔案（或從外接硬碟複製）時不卡住畫面（M§21.13、R20.4）</summary>
    public async Task ImportFiles(IReadOnlyList<string> files, ImportOptions options, long? folder)
    {
        if (files.Count == 0) return;
        if (options.FolderId is null) options = options with { FolderId = folder };
        Interlocked.Add(ref importing, files.Count);
        Changed?.Invoke(null);
        Meeting? last = null;
        var failures = new List<string>();
        foreach (var file in files)
        {
            try
            {
                last = await Task.Run(() => Importer.ImportFile(file, options, Db, Paths, Settings, usage: Usage));
                Runner.Wake();
            }
            catch (ImportException e) { failures.Add(e.Message); }
            Interlocked.Decrement(ref importing);
            Changed?.Invoke(null);
        }
        if (failures.Count > 0) Error?.Invoke(string.Join("\n", failures));
        if (last?.Id is long id) Reveal?.Invoke(id);
    }

    /// <summary>解開封包、複製錄音在背景做（M§21.13、R20.4）</summary>
    public async void ImportPackage(string file, long? folder)
    {
        Interlocked.Increment(ref importing);
        Changed?.Invoke(null);
        try
        {
            var meeting = await Task.Run(() => MeetingPackage.Import(file, Db, Paths, folder));
            Changed?.Invoke(null);
            Reveal?.Invoke(meeting.Id!.Value);
            Notice?.Invoke(L.F("已匯入「%@」", meeting.DisplayTitle));
        }
        catch (Exception e) when (e is MeetingPackage.PackageException or IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Error?.Invoke(e.Message);
        }
        catch (Exception e)
        {
            // async void：沒接到的例外會直接結束整個 app。壞掉的封包解壓縮時丟的是 InvalidDataException（不是 IOException）、
            // 裡面的 JSON 壞掉是 JsonException：都當成這個檔案匯不進來
            Log.Error($"import package failed: {e.GetType().Name}");
            Error?.Invoke(MeetingPackage.PackageException.Invalid(L.T("壓縮檔讀寫失敗")).Message);
        }
        finally
        {
            Interlocked.Decrement(ref importing);
            Changed?.Invoke(null);
        }
    }

    public void ImportTranscript(string file, long? folder)
    {
        try
        {
            var meeting = Importer.ImportTranscript(file, folder, Db, Settings);
            Runner.Wake();
            Changed?.Invoke(null);
            Reveal?.Invoke(meeting.Id!.Value);
        }
        catch (Exception e) when (e is ImportException or IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Error?.Invoke(e.Message);
        }
    }

    /// <summary>Markdown 當成使用者筆記：有選會議就加到那場，沒有就建一場新的（R3.5）。回傳要顯示的會議</summary>
    public long? ImportMarkdownNotes(IReadOnlyList<string> files, long? folder, long? selected)
    {
        long? shown = null;
        foreach (var file in files)
        {
            string text;
            try { text = File.ReadAllText(file); } catch (IOException) { continue; }
            if (selected is long id && Db.Meeting(id) is { } meeting)
            {
                var merged = meeting.UserNotes.Length == 0 ? text : meeting.UserNotes + "\n\n" + text;
                Perform(id, () => Db.UpdateUserNotes(id, merged));
                shown = id;
            }
            else
            {
                try
                {
                    var created = Db.InsertMeeting(new Meeting
                    {
                        MeetingDate = DateText.String(Importer.Today), SourceFilename = Path.GetFileName(file), UserNotes = text,
                        Source = "transcript", FolderId = folder, Language = Settings.DefaultMeetingLanguage.Code(),
                    }, null);
                    Perform(null, () => Db.UpdateUserNotes(created.Id!.Value, text));
                    shown = selected = created.Id;
                }
                catch (Microsoft.Data.Sqlite.SqliteException e) { Error?.Invoke(e.Message); }
            }
        }
        if (shown is long s) Reveal?.Invoke(s);
        return shown;
    }

    // MARK: 錄音（R1、R2）

    /// <summary>開始錄音：建一場會議、開始錄。回傳會議 id（沒開始回傳 null）</summary>
    public long? StartRecording(long? folder)
    {
        if (Recorder.IsRecording) return null;
        var now = DateTime.Now;
        try
        {
            var meeting = Db.InsertMeeting(new Meeting
            {
                MeetingDate = DateText.String(DateOnly.FromDateTime(now)),
                SourceFilename = L.F("錄音 %@", now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)),
                TemplateId = Settings.DefaultTemplate, Source = "recording", Channels = Settings.RecordSource, FolderId = folder,
                Language = Settings.DefaultMeetingLanguage.Code(),
            }, null);
            Recorder.Start(meeting.Id!.Value, meeting.MeetingLanguage);
            Changed?.Invoke(null);
            Reveal?.Invoke(meeting.Id!.Value);
            return meeting.Id;
        }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Error?.Invoke(L.F("沒辦法開始錄音：%@", e.Message));
            return null;
        }
    }

    /// <summary>DEBUG：用音訊檔模擬錄音（record-sim）</summary>
    public long? StartSimulatedRecording(string file, double speed, bool both, long? folder, bool systemSilent = false, bool stereo = false)
    {
        if (Recorder.IsRecording) return null;
        var meeting = Db.InsertMeeting(new Meeting
        {
            MeetingDate = DateText.String(Importer.Today), SourceFilename = L.T("模擬錄音"), Source = "recording",
            Channels = both ? "both" : "mic", FolderId = folder, Language = Settings.DefaultMeetingLanguage.Code(),
        }, null);
        Recorder.StartSimulated(meeting.Id!.Value, file, speed, both, meeting.MeetingLanguage, decoder, systemSilent, stereo);
        Changed?.Invoke(null);
        Reveal?.Invoke(meeting.Id!.Value);
        return meeting.Id;
    }

    public void ToggleRecording(long? folder)
    {
        if (Recorder.IsRecording) Recorder.Stop();
        else StartRecording(folder);
    }

    /// <summary>錄音結束：把錄音檔接到會議上並排轉錄（R2.5）</summary>
    void RecordingFinished(Recorder.Result result)
    {
        try
        {
            if (result.Error is not null)
            {
                Error?.Invoke(result.Error);
                Usage?.Failed(UsageStats.Failure.Recording);
            }
            if (Db.Meeting(result.MeetingId) is not { } meeting) return;
            // 麥克風暫停的時段（R116.7）：逐字稿標示用；存不進去不影響錄音（同 Mac 的 try?）
            if (result.MicPauses is { Count: > 0 } pauses)
                try { Db.SetMicPauses(result.MeetingId, pauses); } catch (Microsoft.Data.Sqlite.SqliteException) { }
            // 只有檔案本身確實幾乎是空的（不到 0.5 秒的音訊）才當作沒錄到東西；不能只看 duration，萬一計算出錯會把整場錄音刪掉
            var bytes = result.File is { } f && File.Exists(f) ? new FileInfo(f).Length : 0;
            if (result.File is not { } file || bytes <= 44 + 16000)
            {
                if (result.File is { } empty) File.Delete(empty);
                Db.DeleteMeeting(result.MeetingId);
                Changed?.Invoke(null);
                return;
            }
            var destination = Path.Combine(Paths.Audio, $"{result.MeetingId}.wav");
            File.Delete(destination);
            File.Move(file, destination);
            var original = meeting.Clone();
            try
            {
                meeting.AudioFile = Path.GetFileName(destination);
                if (result.Duration > 0) meeting.DurationSeconds = (int)Math.Round(result.Duration, MidpointRounding.AwayFromZero);
                Db.UpdateMeeting(meeting);
                // 沒人說話太久而自動停止：只轉錄到最後說話後 15 秒（M§35.3、R48.3）
                var until = result.IdleSince is double since && since + 15 < result.Duration ? since + 15 : (double?)null;
                Db.Enqueue(result.MeetingId, JobKind.Transcribe, until is double u ? JobRunner.Encode(new TranscribePayload(u)) : null);
                Usage?.Recorded(result.Duration);
                if (result.IdleSince is not null) IdleStopped?.Invoke(result.MeetingId, meeting.DisplayTitle);
                if (result.Scheduled) TimerStopped?.Invoke(result.MeetingId, meeting.DisplayTitle);
            }
            catch
            {
                // 資料庫寫不進去（磁碟滿時常一起發生）：搬回 recording，下次開啟由復原流程接回（M§20.3）。會議改到一半的話改回去
                try { File.Move(destination, file); } catch (IOException) { }
                try { Db.UpdateMeeting(original); } catch (Microsoft.Data.Sqlite.SqliteException) { }
                throw;
            }
            Runner.Wake();
            Changed?.Invoke(null);
            Reveal?.Invoke(result.MeetingId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Error?.Invoke(L.F("錄音存檔失敗：%@（檔案還在 %@）", e.Message, result.File ?? ""));
        }
    }

    /// <summary>錄音太短就不整理草稿：轉錄很快，等正式版就好（DEBUG 用 debugDraftMinimumSeconds 改）</summary>
    public double DraftMinimumSeconds => Settings.Double("debugDraftMinimumSeconds") ?? 180;

    /// <summary>
    /// 草稿紀錄（M§21.3、R19.1）：即時辨識收尾後，錄音夠長、即時逐字稿夠多、會自動整理時，轉錄的同時先用即時逐字稿整理一份草稿
    /// </summary>
    void EnqueueDraftNotes(long meetingId, double duration)
    {
        if (duration < DraftMinimumSeconds || !Settings.AutoSummarize || !Settings.SummarizerReady) return;
        if (Db.Meeting(meetingId) is not { } meeting || !Paths.HasAudio(meeting) || meeting.Notes is not null) return;
        if (Db.Segments(meetingId, "live").Sum(s => Shiyin.Text.SwiftText.Count(s.Text)) < 100) return;
        try
        {
            Db.Enqueue(meetingId, JobKind.Summarize, JobRunner.Encode(new SummarizePayload(true)));
            Runner.Wake();
        }
        catch (Exception e) { Log.Error($"enqueue draft notes failed: {e.GetType().Name}"); }
    }

    /// <summary>啟動時處理上次沒正常結束的錄音（R1.5）</summary>
    public void RecoverRecordings()
    {
        var files = Directory.Exists(Paths.Recording) ? Directory.GetFiles(Paths.Recording) : [];
        foreach (var file in files.Where(f => Importer.Extension(f) == "wav"))
        {
            try
            {
                WavRepair.Repair(file);
                // 檔名是 <會議id>-<uuid>.wav；找不到會議就建一場新的
                if (MeetingIdOf(file) is long id && Db.Meeting(id) is { } meeting)
                {
                    var destination = Path.Combine(Paths.Audio, $"{id}.wav");
                    File.Delete(destination);
                    File.Move(file, destination);
                    var original = meeting.Clone();
                    try
                    {
                        meeting.AudioFile = Path.GetFileName(destination);
                        if (meeting.Title.Length == 0) meeting.Title = L.T("復原的錄音");
                        Db.UpdateMeeting(meeting);
                        Db.Enqueue(id, JobKind.Transcribe);
                    }
                    catch
                    {
                        // 搬回 recording、會議改回去，下次開啟再試（M§20.6）
                        try { File.Move(destination, file); } catch (IOException) { }
                        try { Db.UpdateMeeting(original); } catch (Microsoft.Data.Sqlite.SqliteException) { }
                        throw;
                    }
                }
                else
                {
                    Importer.ImportFile(file, new ImportOptions { Title = L.T("復原的錄音"), SourceName = L.T("復原的錄音.wav") }, Db, Paths, Settings, move: true);
                }
                Notice?.Invoke(L.T("找到上次沒有正常結束的錄音，已經復原並開始轉錄。"));
            }
            catch (Exception e) when (e is IOException or WavRepair.RepairException or ImportException or Microsoft.Data.Sqlite.SqliteException)
            {
                Log.Error($"recover recording failed: {e.GetType().Name}");
                // 只有標頭、沒有聲音（錄音開始一兩秒內就當掉，資料還在緩衝區）：沒有東西可以復原，刪掉，空的會議在下面一起清掉。
                // Mac 會一直留著、每次開啟都再失敗一次（design-windows §6）
                try { if (new FileInfo(file).Length <= 44) File.Delete(file); } catch (IOException) { }
            }
        }
        // 錄音中途當掉、連錄音檔都沒有的空會議（M§20.6）；recording 裡還有錄音檔的會議是這次沒復原成功的，留著下次再試
        var remaining = (Directory.Exists(Paths.Recording) ? Directory.GetFiles(Paths.Recording) : []).Select(MeetingIdOf).OfType<long>().ToHashSet();
        foreach (var id in Db.EmptyRecordingMeetings())
            if (!remaining.Contains(id) && Recorder.MeetingId != id)
                try { Db.DeleteMeeting(id); } catch (Microsoft.Data.Sqlite.SqliteException) { }
    }

    static long? MeetingIdOf(string file) =>
        long.TryParse(Path.GetFileNameWithoutExtension(file).Split('-')[0], out var id) ? id : null;

    void CleanUpPreviousRun()
    {
        if (!Directory.Exists(Paths.Tmp)) return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(Paths.Tmp))
            try
            {
                if (Directory.Exists(entry)) Directory.Delete(entry, true); else File.Delete(entry);
            }
            catch (IOException) { }
    }

    // MARK: 會議操作

    public void UpdateInfo(long id, string title, string date, string participants) =>
        Perform(id, () => Db.UpdateInfo(id, title, date, participants));

    /// <summary>改會議語言（M§16.3）：之後的轉錄、整理、匯出都用新的語言，已經有的逐字稿和紀錄不會自動重做</summary>
    public void SetMeetingLanguage(long id, MeetingLanguage language)
    {
        if (Db.Meeting(id) is not { } meeting || meeting.MeetingLanguage == language) return;
        if (Recorder.IsRecording && Recorder.MeetingId == id)
        {
            // 錄音中：即時逐字稿也要換語言（跟自動偵測換語言同一條路，會一起更新資料庫）
            Recorder.SwitchLanguage(language);
            Notice?.Invoke(L.F("會議語言改成 %@，即時逐字稿也跟著換了", language.Name()));
            return;
        }
        Perform(id, () => Db.SetLanguage(id, language));
        Notice?.Invoke(L.F("會議語言改成 %@，要重新轉錄或整理的話，從「更多 → 重新處理」選", language.Name()));
    }

    /// <summary>錄音中選「大約幾個人」（M§26.2）：錄完轉錄時用</summary>
    public void SetMinSpeakers(long id, int? count) => Perform(id, () => Db.SetMinSpeakers(id, count));

    public void SetTemplate(long id, string templateId) => Perform(id, () => Db.SetTemplate(id, templateId));

    public void MoveToTrash(long id) => MoveToTrash([id]);

    /// <summary>移到垃圾桶（R9.3）；多選時一起移（R88.2），正在錄音的那場跳過、說明原因</summary>
    public void MoveToTrash(IReadOnlyList<long> ids)
    {
        long? recording = Recorder.IsRecording ? Recorder.MeetingId : null;
        if (recording is long r && ids.Contains(r))
            Error?.Invoke(ids.Count == 1 ? L.T("這場會議還在錄音，請先停止錄音再移到垃圾桶") : L.T("還在錄音的那場會議沒有移到垃圾桶，請先停止錄音"));
        // 已經在垃圾桶裡就不再處理，不然 30 天的期限會重新計算
        var targets = ids.Where(id => id != recording && Db.Meeting(id) is { DeletedAt: null }).ToList();
        if (targets.Count == 0) return;
        foreach (var id in targets) Runner.Cancel(id);
        Perform(null, () => { foreach (var id in targets) Db.SetTrashed(id, true); });
        Notice?.Invoke(targets.Count == 1 ? L.T("已移到垃圾桶，30 天內都可以還原") : L.F("已把 %lld 場會議移到垃圾桶，30 天內都可以還原", targets.Count));
    }

    public void Restore(long id) => Restore([id]);

    /// <summary>還原（多選時一起，R88）：回到會議列表，選取還原的那幾場</summary>
    public void Restore(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0) return;
        Perform(null, () => { foreach (var id in ids) Db.SetTrashed(id, false); });
        if (ids.Count == 1) Reveal?.Invoke(ids[0]);
        else RevealMany?.Invoke(ids);
    }

    public void DeletePermanently(long id) => DeletePermanently([id]);

    /// <summary>永久刪除（垃圾桶裡的「永久刪除」，多選時一起，R88）；正在錄音的那場不刪</summary>
    public void DeletePermanently(IReadOnlyList<long> ids)
    {
        var meetings = ids.Select(Db.Meeting).OfType<Meeting>().Where(m => !(Recorder.IsRecording && Recorder.MeetingId == m.Id)).ToList();
        if (meetings.Count == 0) return;
        foreach (var meeting in meetings)
        {
            Runner.Cancel(meeting.Id!.Value);
            ReleasingAudio?.Invoke(meeting.Id!.Value);
        }
        Perform(null, () =>
        {
            foreach (var meeting in meetings)
            {
                Db.DeleteMeeting(meeting.Id!.Value);
                if (Paths.HasAudio(meeting)) try { File.Delete(Paths.AudioPath(meeting)); } catch (IOException) { }
            }
            // 編輯前的錄音（M§81.3）跟著快照刪掉
            PurgeExpiredEdits();
        });
    }

    /// <summary>清空垃圾桶（R88.3）</summary>
    public void EmptyTrash() => DeletePermanently(Db.MeetingRows(trash: true).Select(r => r.Id).ToList());

    void PurgeExpiredTrash()
    {
        foreach (var meeting in Db.ExpiredTrash(30))
        {
            try { Db.DeleteMeeting(meeting.Id!.Value); } catch (Microsoft.Data.Sqlite.SqliteException) { continue; }
            if (Paths.HasAudio(meeting)) try { File.Delete(Paths.AudioPath(meeting)); } catch (IOException) { }
        }
    }

    /// <summary>照公司規定清掉舊的錄音、會議（R142.2、M§114.3）：錄音中的不動；有變動時重畫</summary>
    public CompanyPolicy.RetentionResult? ApplyDeviceRetention(DeviceRetention? policy, DateTimeOffset now)
    {
        if (policy is null) return null;
        var skip = new HashSet<long>();
        if (Recorder.MeetingId is long recording) skip.Add(recording);
        var result = CompanyPolicy.Apply(Db, Paths, policy, skip, now);
        if (result.AudioRemoved.Count > 0 || result.Trashed.Count > 0)
        {
            Log.Info($"device retention: {result.AudioRemoved.Count} audio removed, {result.Trashed.Count} meetings trashed");
            Changed?.Invoke(null);
        }
        return result;
    }

    public void CancelJobs(long id) => Runner.Cancel(id);

    // MARK: 先轉錄這場（R122、M§96.2）

    /// <summary>排隊等轉錄的會議 id，照轉錄的順序（不含正在轉的那場）</summary>
    public List<long> TranscribeQueue() => Db.TranscriptionQueue().Where(j => j.Kind == JobKind.Transcribe).Select(j => j.MeetingId).ToList();

    /// <summary>選到的會議裡排隊等轉錄的那幾場（照隊伍的順序）；它們已經是隊伍最前面那幾場（按了也不會變）時是空的（同 Mac 的 prioritizeTargets）</summary>
    public static List<long> PrioritizeTargets(IReadOnlyList<long> queue, IEnumerable<long> ids)
    {
        var wanted = ids.ToHashSet();
        var targets = queue.Where(wanted.Contains).ToList();
        return queue.Take(targets.Count).ToHashSet().SetEquals(targets) ? [] : targets;
    }

    /// <summary>
    /// 選到的會議排隊中的轉錄排到最前面：目前正在轉的不中斷，轉完接著轉這幾場。
    /// announce：選單來的才提示（會議頁那一條本身會變）
    /// </summary>
    public void PrioritizeTranscription(IReadOnlyList<long> ids, bool announce)
    {
        var targets = PrioritizeTargets(TranscribeQueue(), ids);
        if (targets.Count == 0) return;
        try { Db.PrioritizeTranscription(targets); }
        catch (Microsoft.Data.Sqlite.SqliteException e) { Error?.Invoke(e.Message); return; }
        Changed?.Invoke(null);
        Runner.Wake();
        if (!announce) return;
        Notice?.Invoke(targets.Count == 1 && Db.Meeting(targets[0]) is { } meeting
            ? L.F("「%@」排在下一個轉錄", meeting.DisplayTitle) : L.F("這 %lld 場排到最前面，接著轉錄", targets.Count));
    }

    public void Retry(long id)
    {
        if (Db.LatestJob(id) is not { Status: JobStatus.Failed or JobStatus.Cancelled } job) return;
        // 整理工具還沒準備好時重試也一樣會失敗（R46.2）：說原因
        if (job.Kind.UsesSummarizer() && Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        Perform(id, () => Db.Enqueue(id, job.Kind, job.Payload));
        Runner.Wake();
    }

    /// <summary>
    /// 重新轉錄、重新整理、檢查聽錯的字、復原上一版之前再擋一次：選單的停用狀態可能沒有更新，
    /// 不擋的話會在處理中重複排工作（多花整理工具的額度），或替垃圾桶裡的會議跑
    /// </summary>
    bool ReadyForAction(long id)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail) return false;
        if (detail.Meeting.DeletedAt is not null) { Notice?.Invoke(L.T("垃圾桶裡的會議要先還原才能操作")); return false; }
        if (Recorder.IsRecording && Recorder.MeetingId == id) { Notice?.Invoke(L.T("這場會議還在錄音")); return false; }
        if (Status(detail).IsActive) { Notice?.Invoke(L.T("這場會議還在處理中，完成後再試一次")); return false; }
        return true;
    }

    public void Retranscribe(long id)
    {
        if (!ReadyForAction(id)) return;
        if (Db.Meeting(id) is not { } meeting || !Paths.HasAudio(meeting))
        {
            Notice?.Invoke(L.T("這場會議沒有錄音，沒辦法重新轉錄"));
            return;
        }
        Perform(id, () => Db.Enqueue(id, JobKind.Transcribe));
        Runner.Wake();
    }

    /// <summary>「更多 → 重新處理 → 重新辨識說話者…」（M§23.4）：能做的話回傳 true，畫面打開選人數的視窗（R22.4）</summary>
    public bool RequestRediarize(long id)
    {
        if (!ReadyForAction(id)) return false;
        if (RediarizeProblem(id) is { } problem)
        {
            Notice?.Invoke(problem);
            return false;
        }
        return true;
    }

    string? RediarizeProblem(long id)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail) return null;
        if (!Paths.HasAudio(detail.Meeting)) return L.T("這場會議沒有錄音，沒辦法重新辨識說話者");
        if (!detail.Segments.Any(s => s.Kind == "final")) return L.T("還沒有正式逐字稿，轉錄完成後再試一次");
        if (detail.Segments.Any(s => s.Channel is not null)) return L.T("這場會議是分聲道轉錄的，請用「重新轉錄」");
        if (Db.HasActiveJob(id, JobKind.Rediarize)) return L.T("已經在重新辨識說話者了");
        if (!Models.IsInstalled(ModelStore.Model.Diarization))
        {
            Models.AutoStart(ModelStore.Model.Diarization);
            return L.T("說話者辨識的模型還在下載，下載好後再試一次");
        }
        return null;
    }

    /// <summary>選人數的視窗按「開始」：記住人數（R22.3），排重新辨識的工作</summary>
    public void Rediarize(long id, int? minSpeakers)
    {
        Perform(id, () =>
        {
            Db.SetMinSpeakers(id, minSpeakers);
            Db.Enqueue(id, JobKind.Rediarize);
        });
        Runner.Wake();
    }

    // MARK: 說話者的修正（M§24、R23）

    /// <summary>轉錄或重新辨識說話者時不能改：完成時會整份寫回段落的說話者</summary>
    string? SpeakerEditProblem(long id, MeetingDetail detail, bool transcript = false)
    {
        if (detail.Meeting.DeletedAt is not null) return L.T("垃圾桶裡的會議要先還原才能操作");
        if (Status(detail).IsActive || Db.HasActiveJob(id, JobKind.Rediarize))
            return transcript ? L.T("正在處理這場會議，完成後才能修改逐字稿") : L.T("正在處理這場會議，完成後才能改說話者");
        return null;
    }

    /// <summary>「刪除這句」（R89、M§63）：不用確認，跟說話者的調整共用「復原」（D171）</summary>
    public void DeleteSegment(long id, long segmentId)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail || detail.Segments.FirstOrDefault(s => s.Id == segmentId) is not { } segment) return;
        if (SpeakerEditProblem(id, detail, transcript: true) is { } problem) { Notice?.Invoke(problem); return; }
        // 復原的說明：前 12 個字（Swift 的字形叢集）
        var preview = SwiftText.Count(segment.Text) > 12 ? SwiftText.Prefix(segment.Text, 12) + "…" : segment.Text;
        Perform(id, () =>
        {
            if (Db.DeleteSegment(id, segmentId, L.F("刪除一句「%@」", preview)))
                Notice?.Invoke(L.T("已刪除這句。要復原的話，在逐字稿按右鍵選「復原」。"));
        });
    }

    /// <summary>
    /// 從某一句分成兩場（R90、M§64）：走編輯會議的套用（整場保留、在這句切開，M§81.6），所以一樣能還原（D180）。
    /// 片段是整場（會議長度、錄音長度、最後一句的結尾取大的）、切點是那一句的開始（四捨五入到 0.01 秒）。選取留在原本那場
    /// </summary>
    public async Task SplitMeeting(long id, long segmentId)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail || detail.Segments.FirstOrDefault(s => s.Id == segmentId) is not { } segment) return;
        var cut = Math.Round(segment.Start * 100, MidpointRounding.AwayFromZero) / 100;
        if (cut <= 0) return;
        var meeting = detail.Meeting;
        var audio = Paths.HasAudio(meeting) ? AudioSeconds(Paths.AudioPath(meeting)) ?? 0 : 0;
        var end = new[] { meeting.DurationSeconds ?? 0, audio, Db.Segments(id).Select(s => s.End).DefaultIfEmpty(0).Max(),
            Db.Segments(id, "live").Select(s => s.End).DefaultIfEmpty(0).Max() }.Max();
        await ApplyMeetingEdit(id, new EditPlan([new EditPlan.Piece(id, 0, end)]), cut);
    }

    /// <summary>搬檔案、取代舊的；播放器剛放掉的檔案可能還被系統開著一下子：遇到 IOException 每 0.2 秒重試，最多 2 秒</summary>
    static async Task MoveWithRetry(string source, string destination)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && attempt < 10) { await Task.Delay(200); }
        }
    }

    /// <summary>「合併到…」（R23.1）：from 說的話全部算 into 的；會議紀錄裡的名字跟著換</summary>
    public void MergeSpeaker(long id, int from, int into)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail) return;
        if (SpeakerEditProblem(id, detail) is { } problem) { Notice?.Invoke(problem); return; }
        var fromName = detail.SpeakerName(from)!;
        var intoName = detail.SpeakerName(into)!;
        var source = detail.SpeakerSources.GetValueOrDefault(into);
        Perform(id, () =>
        {
            if (Db.MergeSpeakers(id, from, into, L.F("把「%@」合併到「%@」", fromName, intoName)) is null) return;
            // 使用者取的名字：用合併後的聲紋重新學（自動帶入的名字不學，M§21.4）
            if (Settings.Voiceprints && source is "manual" or "suggestion") Db.LearnVoiceprint(id, into, intoName, source);
            Notice?.Invoke(L.F("已把「%@」合併到「%@」。要復原的話，點說話者的名字選「復原」。", fromName, intoName));
        });
    }

    /// <summary>「這句是誰說的」（R23.2）：to 是 null 時新增一位說話者</summary>
    public void ReassignSegments(long id, IReadOnlyList<long> ids, int? to)
    {
        if (ids.Count == 0 || MeetingDetail.Load(Db, id) is not { } detail) return;
        if (SpeakerEditProblem(id, detail) is { } problem) { Notice?.Invoke(problem); return; }
        var target = to is int t ? detail.SpeakerName(t)! : L.T("新的說話者");
        var label = ids.Count == 1 ? L.F("把一句改成「%@」說的", target) : L.F("把 %lld 句改成「%@」說的", ids.Count, target);
        Perform(id, () => Db.ReassignSegments(id, ids, to, label));
    }

    /// <summary>「拆成兩句…」（R70、M§46）：at 是 UTF-16 的位置，to 是後半句的說話者（null 是新的說話者）</summary>
    public void SplitSegment(long id, long segmentId, int at, int? to)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail) return;
        if (SpeakerEditProblem(id, detail) is { } problem) { Notice?.Invoke(problem); return; }
        var target = to is int t ? detail.SpeakerName(t)! : L.T("新的說話者");
        Perform(id, () =>
        {
            if (Db.SplitSegment(id, segmentId, at, to, L.F("把一句拆成兩句（後半句是「%@」說的）", target)) is not null)
                Notice?.Invoke(L.T("已拆成兩句。要復原的話，在逐字稿按右鍵選「復原」。"));
        });
    }

    /// <summary>說話者改名視窗、右鍵選單的「復原：…」（R44.4）：只復原最近一次合併或改句子</summary>
    public void UndoSpeakerEdit(long id)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail) return;
        if (SpeakerEditProblem(id, detail) is { } problem) { Notice?.Invoke(problem); return; }
        if (Db.SpeakerUndoLabel(id) is not { } label)
        {
            Notice?.Invoke(L.T("沒有可以復原的說話者調整（改名、重新辨識說話者之後就不能復原之前的調整）"));
            return;
        }
        Perform(id, () => { if (Db.UndoSpeakerEdit(id)) Notice?.Invoke(L.F("已復原：%@", label)); });
    }

    public void DismissSpeakerHint(long id) => Perform(id, () => Db.DismissSpeakerHint(id));

    /// <summary>source：manual（使用者改名）或 suggestion（套用 AI 猜的名字，M§21.5）。
    /// learnVoice：要不要用這段聲音認他（R130.1）；null 照這位說話者上次的選擇（套用建議、待確認傳 true，R130.3）</summary>
    public void RenameSpeaker(long id, int idx, string name, string source = "manual", bool? learnVoice = null)
    {
        if (Db.Meeting(id) is not { } meeting) return;
        var trimmed = name.Trim();
        // 清空就回到預設名稱，用會議語言（會帶進會議紀錄和匯出），不是介面語言
        var fallback = meeting.MeetingLanguage.DefaultSpeaker(idx);  // l10n-skip
        var newName = trimmed.Length == 0 ? fallback : trimmed;
        var speaker = Db.Speakers(id).FirstOrDefault(s => s.Idx == idx);
        var old = speaker?.Name;
        var learn = learnVoice ?? speaker?.LearnVoice ?? true;
        Perform(id, () =>
        {
            Db.RenameSpeaker(id, idx, newName);
            // 記住這個人的聲音（M§21.4）；改回預設名稱就忘掉這場會議的這一份
            if (Settings.Voiceprints) Db.LearnVoiceprint(id, idx, newName, source, learn);
            Db.ClearSpeakerSuggestion(id, idx);
            // 會議紀錄裡的舊名字換成新名字（M§21.6）
            if (old is not null) Db.ReplaceSpeakerNameInNotes(id, old, newName);
        });
    }

    /// <summary>「不是他」：聲紋自動帶入的名字不對，回到預設名稱（M§21.4）；會議紀錄裡的名字也換回去</summary>
    public void RejectVoiceprintMatch(long id, int idx)
    {
        if (Db.Meeting(id) is not { } meeting) return;
        var fallback = meeting.MeetingLanguage.DefaultSpeaker(idx);  // l10n-skip
        var old = Db.Speakers(id).FirstOrDefault(s => s.Idx == idx)?.Name;
        Perform(id, () =>
        {
            Db.RejectVoiceprintMatch(id, idx, fallback);
            if (old is not null) Db.ReplaceSpeakerNameInNotes(id, old, fallback);
        });
    }

    public void ApplySpeakerSuggestion(long id, int idx)
    {
        if (Db.Speakers(id).FirstOrDefault(s => s.Idx == idx) is { NameSource: "default", SuggestedName: { } name })
            RenameSpeaker(id, idx, name, "suggestion", learnVoice: true);
    }

    public void ApplyAllSpeakerSuggestions(long id)
    {
        foreach (var s in Db.Speakers(id).Where(s => s.NameSource == "default" && s.SuggestedName is not null).OrderBy(s => s.Idx))
            ApplySpeakerSuggestion(id, s.Idx);
    }

    public void DismissSpeakerSuggestion(long id, int idx) => Perform(id, () => Db.ClearSpeakerSuggestion(id, idx));

    /// <summary>待確認的說話者題目送出（R33.2、M§27）：回答是 YesNoAnswer 的文字（依會議語言）。
    /// 是 = 套用建議；不是而且有名字 = 改成那個名字；不是沒填、略過 = 清掉建議；還沒選的不動</summary>
    public void AnswerSpeakerQuestions(long id, IReadOnlyDictionary<int, string> answers, IReadOnlySet<int> skipped)
    {
        if (Db.Meeting(id) is not { } meeting) return;
        foreach (var s in Db.Speakers(id).Where(s => s.NameSource == "default" && s.SuggestedName is not null).OrderBy(s => s.Idx))
        {
            if (skipped.Contains(s.Idx))
            {
                DismissSpeakerSuggestion(id, s.Idx);
                continue;
            }
            if (YesNoAnswer.Parse(answers.GetValueOrDefault(s.Idx) ?? "", meeting.MeetingLanguage) is not { IsYes: { } yes } choice) continue;
            var name = choice.Correction.Trim();
            if (yes) ApplySpeakerSuggestion(id, s.Idx);
            else if (name.Length > 0) RenameSpeaker(id, s.Idx, name, learnVoice: true);   // 待確認回答的照舊會學（R130.3）
            else DismissSpeakerSuggestion(id, s.Idx);
        }
    }

    // MARK: 整理（R6）

    public void Resummarize(long id)
    {
        if (!ReadyForAction(id) || Db.Meeting(id) is not { } meeting) return;
        if (Db.Segments(id).Count == 0 && meeting.UserNotes.Length == 0)
        {
            Notice?.Invoke(L.T("還沒有逐字稿或筆記可以整理"));
            return;
        }
        if (Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"));
            return;
        }
        // 沒登入、沒有 key…：不排，說原因（R45.4、M§34.2）
        if (Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        DocumentsChanged.Remove(id);
        Perform(id, () => Db.Enqueue(id, JobKind.Summarize));
        Runner.Wake();
    }

    /// <summary>「人物」的「產生每個人的重點」（R92、M§66）：只補上這一段，摘要、決議、待辦這些段落不動</summary>
    /// <summary>
    /// 逐字稿「精簡」的「產生精簡版」（R96、M§70）：擋法和訊息同「產生每個人的重點」；在輔助線跑，不發通知。
    /// 已經在產生（排隊或進行中）時不再排
    /// </summary>
    public void GenerateCleanTranscript(long id)
    {
        if (!ReadyForAction(id)) return;
        if (Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"));
            return;
        }
        if (Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        if (Db.HasActiveJob(id, JobKind.Clean)) return;
        Perform(id, () => Db.Enqueue(id, JobKind.Clean));
        Runner.Wake();
    }

    /// <summary>正在產生這場會議的精簡版（Active）和進度（0～1，排隊中、第一批還沒回來是 null）</summary>
    public (bool Active, double? Progress) CleaningProgress(long meetingId)
    {
        if (Runner.Running(JobLane.Assist) is { } running && running.Job.Kind == JobKind.Clean && running.Job.MeetingId == meetingId)
            return (true, running.Progress);
        return (Db.HasActiveJob(meetingId, JobKind.Clean), null);
    }

    public void GeneratePeopleNotes(long id)
    {
        if (!ReadyForAction(id)) return;
        if (Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"));
            return;
        }
        if (Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        Perform(id, () => Db.Enqueue(id, JobKind.Summarize, JobRunner.Encode(new SummarizePayload(People: true))));
        Runner.Wake();
    }

    /// <summary>「改用這一版」（R115.3、M§89）：那一版變成目前的紀錄，原本的留成一版</summary>
    public void UseNotesVersion(long id, long versionId)
    {
        if (!ReadyForAction(id)) return;
        Perform(id, () => { if (Db.UseNotesVersion(id, versionId)) Notice?.Invoke(L.T("已改用這一版，原本的版本留在版本紀錄裡")); });
    }

    /// <summary>「再找不確定的地方」（R114、M§88）：整理工具再找一次要確認的地方，只加待確認，其他段落不動</summary>
    public void FindMoreReview(long id)
    {
        if (!ReadyForAction(id)) return;
        if (Db.Meeting(id)?.DecodedNotes is null) { Notice?.Invoke(L.T("還沒有會議紀錄，整理完才能再找不確定的地方")); return; }
        if (Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"));
            return;
        }
        if (Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        ReviewFinished.Remove(id);
        Perform(id, () => Db.Enqueue(id, JobKind.Summarize, JobRunner.Encode(new SummarizePayload(Review: true))));
        Runner.Wake();
    }

    // MARK: 參考文件（R61，M§39.4）

    /// <summary>拖進主視窗的文件：加到選取中的會議（R61.1）</summary>
    public void AddDroppedDocuments(IReadOnlyList<string> files, long? selected)
    {
        if (selected is not long id || Db.Meeting(id) is not { DeletedAt: null })
        {
            Error?.Invoke(L.T("先選一場會議，再把文件拖進來"));
            return;
        }
        _ = AddDocuments(files, id);
    }

    /// <summary>一份一份依序讀（加入的順序固定），讀取中記在 ReadingDocuments；讀完複製原始檔、寫資料庫</summary>
    public async Task AddDocuments(IReadOnlyList<string> files, long meetingId)
    {
        if (files.Count == 0 || Db.Meeting(meetingId) is not { } meeting) return;
        var language = meeting.MeetingLanguage;
        if (!ReadingDocuments.TryGetValue(meetingId, out var names)) ReadingDocuments[meetingId] = names = [];
        names.AddRange(files.Select(Path.GetFileName)!);
        Changed?.Invoke(meetingId);
        var added = new List<MeetingDocument>();
        var failures = new List<string>();
        foreach (var file in files)
        {
            try { added.Add(await Task.Run(() => DocumentStore.Add(file, meetingId, language, Db, Paths, Ocr))); }
            catch (DocumentError e) { failures.Add(e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { failures.Add(e.Message); }
            names.Remove(Path.GetFileName(file));
            if (names.Count == 0) ReadingDocuments.Remove(meetingId);
            Changed?.Invoke(meetingId);
        }
        if (failures.Count > 0) Error?.Invoke(string.Join("\n", failures));
        if (added.Count == 0) return;
        Notice?.Invoke(added.Count == 1
            ? added[0].Ocr ? L.F("已加入「%@」，用文字辨識讀出文字", added[0].Name) : L.F("已加入「%@」", added[0].Name)
            : L.F("已加入 %lld 份文件", added.Count));
        MarkDocumentsChanged(meetingId);
    }

    /// <summary>移除：不另外確認（重新加入就回來了）</summary>
    public void RemoveDocument(long documentId)
    {
        if (Db.Document(documentId) is not { } document) return;
        Perform(document.MeetingId, () => Db.DeleteDocument(documentId));
        Notice?.Invoke(L.F("已移除「%@」", document.Name));
        MarkDocumentsChanged(document.MeetingId);
    }

    /// <summary>原始檔的位置；不在了回傳 null 並說明</summary>
    public string? DocumentFile(MeetingDocument document)
    {
        var path = Paths.DocumentPath(document);
        if (File.Exists(path)) return path;
        Error?.Invoke(L.F("找不到「%@」的原始檔", document.Name));
        return null;
    }

    /// <summary>已經有會議紀錄（含草稿）時，紀錄分頁頂部提示重新整理（R61.8）</summary>
    void MarkDocumentsChanged(long meetingId)
    {
        if (Db.Meeting(meetingId)?.Notes is null) return;
        DocumentsChanged.Add(meetingId);
        Changed?.Invoke(meetingId);
    }

    public void DismissDocumentsChanged(long meetingId)
    {
        DocumentsChanged.Remove(meetingId);
        Changed?.Invoke(meetingId);
    }

    public void UndoNotes(long id)
    {
        if (!ReadyForAction(id)) return;
        Perform(id, () => { if (!Db.UndoNotes(id)) Notice?.Invoke(L.T("沒有上一版可以復原")); });
    }

    /// <summary>編輯器按「完成」或關掉時存檔（R6.6）。編輯期間會議紀錄被別的工作改過的話提醒一下：舊的那一版還在版本紀錄裡</summary>
    public void FinishNotesEdit(MeetingNotes draft, MeetingNotes? baseline, long meetingId, bool automatically = false)
    {
        if (MeetingNotes.Same(draft, baseline)) return;
        if (baseline is not null && Db.Meeting(meetingId)?.DecodedNotes is { } current && !MeetingNotes.Same(current, baseline))
            Notice?.Invoke(L.T("編輯期間會議紀錄有更新，已用你改的版本存檔；按「編輯」旁的「復原上一版」可以找回更新的內容"));
        else if (automatically)
            Notice?.Invoke(L.T("已儲存剛才編輯的會議紀錄"));
        SaveEditedNotes(draft, meetingId);
    }

    /// <summary>meetingId 要明確給：編輯器關掉時（切到別場會議、錄音停止後自動跳到那場），選的會議可能已經是別場</summary>
    public void SaveEditedNotes(MeetingNotes notes, long meetingId)
    {
        if (Db.Meeting(meetingId)?.DecodedNotes is not { } current || MeetingNotes.Same(notes, current)) return;
        Perform(meetingId, () => Db.SaveNotes(meetingId, notes, null, L.T("手動編輯")));
    }

    /// <summary>回傳是否送出成功；失敗時畫面上的回答要留著</summary>
    public bool SubmitReview(long id, IReadOnlyDictionary<int, string> answers, IReadOnlySet<int> dismissed)
    {
        if (Db.Meeting(id) is not { DecodedNotes: { } notes } meeting || !ReadyForAction(id)) return false;
        // 回答分三類（M§31.3）：確認（是非題回答「是」、沒填答案）和略過直接從紀錄移除，不送整理工具（R41.4、D103）；
        // 只有要改內容的回答（打字的、「不是」）才送整理工具依回答修正
        var confirmed = new HashSet<int>();
        var dismissedAll = dismissed.ToHashSet();
        var modified = new List<(int Index, string Text)>();
        foreach (var (index, raw) in answers)
        {
            var text = raw.Trim();
            if (text.Length == 0 || dismissed.Contains(index) || index < 0 || index >= notes.ReviewItems.Count) continue;
            var choice = YesNoAnswer.Parse(text, meeting.MeetingLanguage);
            if (choice is { IsYes: true, Correction.Length: 0 }) confirmed.Add(index);
            else if (choice is { IsYes: false, Correction.Length: 0 }) dismissedAll.Add(index);   // 「不是」沒填答案：跟略過一樣（R41.4）
            else modified.Add((index, text));
        }
        dismissed = dismissedAll;
        var answered = modified.OrderBy(a => a.Index)
            .Select(a => new ReviewAnswerJson(notes.ReviewItems[a.Index].Time, notes.ReviewItems[a.Index].Question, a.Text)).ToList();
        if (answered.Count > 0 && Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，沒辦法依回答修正。請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，沒辦法依回答修正。請先到設定改成 Claude、Codex 或 API"));
            return false;
        }
        if (answered.Count > 0 && Settings.SummarizerProblem is { } problem)
        {
            Error?.Invoke(problem.Message);
            return false;
        }
        var skipped = dismissed.Count(i => i >= 0 && i < notes.ReviewItems.Count);
        Perform(id, () =>
        {
            if (confirmed.Count > 0 || dismissed.Count > 0) Db.ResolveReviewItems(id, confirmed, dismissed);
            if (answered.Count > 0) Db.Enqueue(id, JobKind.Revise, JobRunner.Encode(new RevisePayload(answered)));
        });
        Runner.Wake();
        // 題目都處理完時紀錄頂部可以接著再找（R114.5）；還有題目、校稿還沒好時畫面不顯示
        ReviewFinished.Add(id);
        Usage?.Reviewed(answered.Count, confirmed.Count, skipped);   // 匿名統計（R41.7）：只記題數
        return true;
    }

    public void UpdateSegment(long meetingId, long segmentId, string text) => Perform(meetingId, () => Db.UpdateSegmentText(segmentId, text));

    // MARK: 逐字稿校正（M§17.4）

    /// <summary>手動檢查可能聽錯的字（「更多 → 重新處理」）</summary>
    public void CheckTranscript(long id)
    {
        if (!ReadyForAction(id)) return;
        if (Db.Segments(id).Count == 0) { Notice?.Invoke(L.T("還沒有逐字稿可以檢查")); return; }
        if (Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"));
            return;
        }
        if (Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        Perform(id, () => Db.Enqueue(id, JobKind.Correct));
        Runner.Wake();
    }

    public void AcceptCorrection(long meetingId, long id) =>
        Perform(meetingId, () => { if (!Db.AcceptCorrection(id)) Notice?.Invoke(L.T("這一段已經改過，找不到建議要改的文字")); });

    public void RejectCorrection(long meetingId, long id) => Perform(meetingId, () => Db.RejectCorrections([id]));

    public void RevertCorrection(long meetingId, long id) =>
        Perform(meetingId, () => { if (!Db.RevertCorrection(id)) Notice?.Invoke(L.T("這一段已經改過，沒辦法還原")); });

    /// <summary>同一個詞的每一處一起接受或忽略（M§21.11、R20.2）</summary>
    public void AcceptCorrections(long meetingId, IReadOnlyList<long> ids) => Perform(meetingId, () =>
    {
        var failed = Db.AcceptCorrections(ids);
        if (failed > 0) Notice?.Invoke(L.F("有 %lld 則建議的段落已經改過，沒有套用", failed));
    });

    public void RejectCorrections(long meetingId, IReadOnlyList<long> ids) => Perform(meetingId, () => Db.RejectCorrections(ids));

    public void AcceptAllCorrections(long meetingId) =>
        AcceptCorrections(meetingId, Db.Corrections(meetingId).Where(c => c.Status == "pending" && c.Id is not null).Select(c => c.Id!.Value).ToList());

    public void RejectAllCorrections(long meetingId) =>
        RejectCorrections(meetingId, Db.Corrections(meetingId).Where(c => c.Status == "pending" && c.Id is not null).Select(c => c.Id!.Value).ToList());

    // MARK: 編輯中的草稿（M§21.15、R20.6）

    public Dictionary<string, string> Drafts(long meetingId) => Db.Drafts(meetingId);
    public (string Key, string Text)? LatestDraft(long meetingId, string prefix) => Db.LatestDraft(meetingId, prefix);

    public void SaveDraft(long meetingId, string key, string text)
    {
        try { Db.SetDraft(meetingId, key, text); } catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Error($"save draft failed: {e.SqliteErrorCode}"); }
    }

    public void DeleteDrafts(long meetingId, string prefix)
    {
        try { Db.DeleteDrafts(meetingId, prefix); } catch (Microsoft.Data.Sqlite.SqliteException) { }
    }

    // MARK: 筆記、重點、取代、詞彙表、範本、認識的人

    /// <summary>筆記編輯器存檔（M§20.4）：只更新筆記，不整份重新讀取</summary>
    public void SaveUserNotes(long id, string text)
    {
        try { Db.UpdateUserNotes(id, text); } catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Error($"save user notes failed: {e.SqliteErrorCode}"); }
    }

    public void AddBookmark(long meetingId, double time, string label = "") => Perform(meetingId, () => Db.AddBookmark(meetingId, time, label));
    public void DeleteBookmark(long meetingId, long id) => Perform(meetingId, () => Db.DeleteBookmark(id));

    /// <summary>錄音中標記重點（全域快捷鍵、錄音畫面的按鈕）：回傳有沒有標</summary>
    public bool BookmarkRecording()
    {
        if (!Recorder.IsRecording || Recorder.MeetingId is not long id) return false;
        AddBookmark(id, Recorder.Elapsed);
        return true;
    }

    public ReplaceResult? Replace(long id, string find, string replacement, bool addToGlossary)
    {
        if (find.Length == 0 || find == replacement) return null;
        ReplaceResult? result = null;
        Perform(id, () =>
        {
            result = Db.Replace(id, find, replacement);
            if (addToGlossary) Db.AddTerm(replacement);
        });
        return result;
    }

    public void AddTerm(string term) => Perform(null, () => Db.AddTerm(term));

    /// <summary>
    /// 新增詞彙（R94.1、M§68）：一次貼上好幾個時用換行、逗號、頓號、分號分開，已經有的跳過。
    /// 一個詞而且已經有、或一次好幾個時說明結果（Notice，同 Mac 的 noticeMessage）；回傳同一句（設定頁也寫在輸入框下面），沒有要說的是 null
    /// </summary>
    public string? AddTerms(string text, long? group = null)
    {
        var terms = GlossaryInput.Split(text);
        if (terms.Count == 0) return null;
        var added = 0;
        Perform(null, () => added = Db.AddTerms(terms, group));
        string? message = null;
        // 看著某一組時（R126.4）：新加的和已經有的都放進這一組
        if (group is long g && GlossaryGroupName(g) is { } name)
            message = added == terms.Count ? L.F("已加入 %lld 個詞彙到「%@」", (long)added, name)
                : L.F("已把 %lld 個詞彙放進「%@」，其中 %lld 個是新加的", (long)terms.Count, name, (long)added);
        else if (terms.Count == 1 && added == 0) message = L.F("「%@」已經在詞彙表裡了", terms[0]);
        else if (terms.Count > 1)
            message = added == terms.Count ? L.F("已加入 %lld 個詞彙", (long)added) : L.F("已加入 %lld 個詞彙，%lld 個已經有了", (long)added, (long)(terms.Count - added));
        if (message is not null) Notice?.Invoke(message);
        return message;
    }

    /// <summary>
    /// 詞彙表匯出成文字檔（R117.1、M§91）：只有自己的詞，順序同畫面。成功時 Notice、失敗時 Error，回傳同一句（設定頁寫在輸入框下面）
    /// </summary>
    public string ExportGlossary(string path, IReadOnlyList<string>? only = null)
    {
        // 看著某一組時只匯出那一組（R126.4）
        var terms = only?.ToList() ?? Db.Glossary().Select(t => t.Term).ToList();
        try { File.WriteAllText(path, GlossaryFile.Export(terms), new UTF8Encoding(false)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error?.Invoke(e.Message);
            return e.Message;
        }
        var message = L.F("已匯出 %lld 個詞彙", (long)terms.Count);
        Notice?.Invoke(message);
        return message;
    }

    /// <summary>從文字檔匯入詞彙（R117.2、R117.3，同 Mac 的 importGlossary）：一律合併，已經有的跳過，不刪原本的</summary>
    public string ImportGlossary(string path, long? group = null)
    {
        string Fail(string message)
        {
            Error?.Invoke(message);
            return message;
        }
        byte[] data;
        try
        {
            if (new FileInfo(path).Length > GlossaryFile.MaxBytes) return Fail(L.T("檔案太大：詞彙表的文字檔通常只有幾 KB"));
            data = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Fail(e.Message); }
        if (GlossaryFile.Decode(data) is not { } text) return Fail(L.T("讀不懂這個檔案的文字編碼，請另存成 UTF-8 的文字檔再匯入"));
        var terms = GlossaryFile.TermsFromFile(text);
        if (terms.Count == 0) return Fail(L.T("檔案裡沒有詞彙"));
        var added = 0;
        Perform(null, () => added = Db.AddTerms(terms, group));
        var message = group is long g && GlossaryGroupName(g) is { } name
            ? added == terms.Count ? L.F("已從檔案加入 %lld 個詞彙到「%@」", (long)added, name)
                : L.F("已從檔案把 %lld 個詞彙放進「%@」，其中 %lld 個是新加的", (long)terms.Count, name, (long)added)
            : added == 0 ? L.F("檔案裡的 %lld 個詞彙都已經在詞彙表裡了", (long)terms.Count)
            : added == terms.Count ? L.F("已從檔案加入 %lld 個詞彙", (long)added)
            : L.F("已從檔案加入 %lld 個詞彙，%lld 個已經有了", (long)added, (long)(terms.Count - added));
        Notice?.Invoke(message);
        return message;
    }

    // MARK: 詞彙表的群組（R126、M§100、design-windows §11.59）

    public string? GlossaryGroupName(long id) => Db.GlossaryGroups().FirstOrDefault(g => g.Id == id)?.Name;

    /// <summary>建一組（同名的已經有就用那一組），把這幾個詞加進去；回傳群組 id</summary>
    public long CreateGlossaryGroup(string name, IReadOnlyCollection<long>? terms = null)
    {
        long id = 0;
        Perform(null, () =>
        {
            id = Db.CreateGlossaryGroup(name);
            if (terms is { Count: > 0 }) Db.SetGroup(id, terms, true);
        });
        return id;
    }

    /// <summary>改名；跟別的群組同名時合併過去，回傳留下的 id</summary>
    public long RenameGlossaryGroup(long id, string name)
    {
        var kept = id;
        Perform(null, () => kept = Db.RenameGlossaryGroup(id, name));
        return kept;
    }

    public void DeleteGlossaryGroup(long id) => Perform(null, () => Db.DeleteGlossaryGroup(id));

    public void SetGroup(long id, IReadOnlyCollection<long> terms, bool on)
    {
        if (terms.Count > 0) Perform(null, () => Db.SetGroup(id, terms, on));
    }

    /// <summary>刪除勾選的詞彙（R94.3）</summary>
    public void DeleteTerms(IReadOnlyCollection<long> ids)
    {
        if (ids.Count > 0) Perform(null, () => Db.DeleteTerms(ids));
    }
    public void DismissGlossarySuggestion(string term) => Perform(null, () => Db.DismissGlossarySuggestion(term));
    public void DeleteTerm(long id) => Perform(null, () => Db.DeleteTerm(id));
    public void SaveTemplate(TemplateRecord template) => Perform(null, () => Db.SaveTemplate(template));
    public void DeleteTemplate(string id) => Perform(null, () => Db.DeleteTemplate(id));
    public void RenamePerson(long id, string name) => Perform(null, () => Db.RenamePerson(id, name));

    /// <summary>人物頁的「用／不要用這場的聲音認他」（R130.4、M§104.3）：做完提示一行，不用確認</summary>
    public void SetMeetingVoice(long personId, Meeting meeting, bool on)
    {
        if (meeting.Id is not long meetingId) return;
        Perform(meetingId, () =>
        {
            Db.SetMeetingVoice(personId, meetingId, on);
            Notice?.Invoke(on ? L.F("之後會用「%@」的聲音認他", meeting.DisplayTitle) : L.F("之後不會用「%@」的聲音認他", meeting.DisplayTitle));
        });
    }
    public void DeletePerson(long id) => Perform(null, () => Db.DeletePerson(id));
    public void DeleteAllPeople() => Perform(null, Db.DeleteAllPeople);

    /// <summary>錄好的「我的聲音」算聲紋、存成「我」（R80、M§56）。回傳錯誤訊息，成功是 null</summary>
    public async Task<string?> EnrollVoice(string name, float[] samples)
    {
        try
        {
            // ConfigureAwait(false)：DEBUG 的控制通道在 UI 執行緒上等結果
            var embedding = await Task.Run(() => VoiceEnrollment.BestVoiceprint(Runner.DiarizeClip(samples))).ConfigureAwait(false);
            if (embedding is null) return L.T("沒聽清楚你的聲音：請在安靜的地方再錄一次，照著畫面上的文字唸完。");
            Db.EnrollVoiceprint(name, embedding);
            Changed?.Invoke(null);
            return null;
        }
        catch (Exception e)
        {
            Log.Error($"enroll voice failed: {e.GetType().Name}");
            return L.F("沒辦法算出聲音特徵：%@", e.Message);
        }
    }

    /// <summary>只刪那份聲紋，會議裡的名字照舊（R80.4）</summary>
    public void DeleteEnrollment() => Perform(null, Db.DeleteEnrollment);

    // MARK: 匯出（R7）

    public sealed class ExportException(string message) : Exception(message);

    /// <summary>依會議 id 從資料庫讀要匯出的資料；會議已經被永久刪除時丟出錯誤（M§20.9）</summary>
    public ExportBundle Bundle(long meetingId)
    {
        if (Db.Meeting(meetingId) is not { } meeting) throw new ExportException(L.T("這場會議已經被刪除，沒辦法匯出"));
        return new ExportBundle(meeting, Db.Segments(meetingId), Db.Speakers(meetingId).ToDictionary(s => s.Idx, s => s.Name),
            Db.Bookmarks(meetingId), meeting.DecodedNotes) { Documents = Db.Documents(meetingId), FolderName = Db.FolderName(meeting.FolderId) };
    }

    /// <summary>
    /// 寫出檔案；文字格式、封包在背景寫，長會議不卡住畫面（M§21.13）。
    /// progress：錄音、封包的完成比例（R120、design-windows §11.53）。取消時刪掉寫到一半的檔案、丟 OperationCanceledException；
    /// 存檔時選了取代的原本那份，還沒被換掉（m4a、封包寫暫存檔、最後才換）就留著
    /// </summary>
    public async Task Export(ExportItem item, string format, bool times, bool speakers, long meetingId, string path, CancellationToken cancel = default,
        IProgress<double>? progress = null)
    {
        var before = Stamp(path);
        try
        {
            await ExportWork(item, format, times, speakers, meetingId, path, cancel, progress);
            cancel.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(path) && Stamp(path) != before) File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // 刪不掉也還是取消，不變成錯誤
            throw;
        }
    }

    /// <summary>檔案的修改時間和大小：取消時分得出是不是這次寫的</summary>
    static (DateTime, long)? Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
    }

    async Task ExportWork(ExportItem item, string format, bool times, bool speakers, long meetingId, string path, CancellationToken cancel,
        IProgress<double>? progress)
    {
        var b = Bundle(meetingId);
        switch (item)
        {
            case ExportItem.Notes when format == "pdf": await Platform().NotesPdf(b, path, cancel); break;
            case ExportItem.Notes when format == "docx": await Platform().NotesDocx(b, path, cancel); break;
            case ExportItem.Notes: await Task.Run(() => File.WriteAllText(path, Shiyin.Services.Export.ExportScript.Text(Settings, b, NotesExporter.Markdown(b))), cancel); break;
            case ExportItem.MindMap:
            {
                // 心智圖（M§42.4）：段落名稱跟著會議語言，同其他匯出
                var layout = MindMapLayout(b, Settings) ?? throw new ExportException(L.T("這場會議還沒有會議紀錄，畫不出心智圖"));
                var language = b.Meeting.MeetingLanguage;
                if (format == "svg") await Task.Run(() => File.WriteAllText(path, Notes.MindMap.Svg(layout, language)), cancel);
                else if (format == "pdf") await Platform().MindMapPdf(layout, language, path, cancel);
                else await Platform().MindMapPng(layout, language, path, cancel);
                break;
            }
            case ExportItem.Transcript when format == "docx": await Platform().TranscriptDocx(b, times, speakers, path, cancel); break;
            case ExportItem.Transcript:
                await Task.Run(() => File.WriteAllText(path, Shiyin.Services.Export.ExportScript.Text(Settings, b, TranscriptExporter.Text(b, format, times, speakers))), cancel);
                break;
            case ExportItem.Audio:
                if (!Paths.HasAudio(b.Meeting)) throw new ExportException(L.T("這場會議沒有錄音檔"));
                await Platform().Audio(Paths.AudioPath(b.Meeting), format, path, b.Meeting.Channels == "both", progress, cancel);
                break;
            case ExportItem.Package: await Task.Run(() => MeetingPackage.Export(b, path, Paths, appVersion, progress, cancel), cancel); break;
        }
    }

    IExportPlatform Platform() => exporter ?? throw new ExportException(L.T("這個格式在這裡不能匯出"));

    /// <summary>匯出用的心智圖排版（會議語言的段落名稱；中文會議用簡體時轉，M§47.2）；沒有紀錄時 null</summary>
    public static Notes.MindMap.Layout? MindMapLayout(ExportBundle b, AppSettings? settings = null)
    {
        if (b.Notes is not { IsEmpty: false } notes) return null;
        var language = b.Meeting.MeetingLanguage;
        Func<string, string>? script = settings is null ? null : s => settings.Script(s, language);
        return Notes.MindMap.LayoutOf(Notes.MindMap.Tree(notes, b.Meeting.DisplayTitle, Notes.MindMap.Labels.For(language, script)));
    }

    public static string SuggestedFilename(ExportItem item, string format, Meeting? meeting)
    {
        if (meeting is null) return L.F("會議.%@", format);
        // Windows 的檔名不能有 \ / : * ? " < > |，換成全形
        var name = $"{meeting.MeetingDate} {meeting.DisplayTitle}";
        foreach (var (from, to) in new[] { ('/', '／'), ('\\', '＼'), (':', '：'), ('*', '＊'), ('?', '？'), ('"', '＂'), ('<', '＜'), ('>', '＞'), ('|', '｜') })
            name = name.Replace(from, to);
        return item switch
        {
            ExportItem.Transcript => L.F("%@（逐字稿）.%@", name, format),
            ExportItem.MindMap => L.F("%@（心智圖）.%@", name, format),
            _ => $"{name}.{format}",
        };
    }

    // MARK: 搜尋（R9.1）

    public List<SearchHit> Search(string query) => query.Trim().Length == 0 ? [] : Db.Search(query);
}
