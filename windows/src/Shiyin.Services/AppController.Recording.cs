using Shiyin.IO;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services.Capture;

namespace Shiyin.Services;

/// <summary>錄音（R1、R2）：開始、模擬錄音、停止後存檔和排轉錄、即時逐字稿的草稿紀錄、當掉後復原、清掉上次的暫存</summary>
public sealed partial class AppController
{
    // MARK: 錄音（R1、R2）

    /// <summary>因為會議 app 在開會才開始的那一場：哪個 app、是不是倒數完自己開始的、是不是不到 1 分鐘就結束了（存檔時放到垃圾桶，M§153.4）</summary>
    (long Id, MeetingDetector.MeetingApp App, bool Automatic, bool Brief)? meetingAppRecording;

    /// <summary>
    /// 開始錄音：建一場會議、開始錄。回傳會議 id（沒開始回傳 null）。
    /// app：因為這個會議 app 在開會才開始的（按了提醒的「開始錄音」「馬上開始」、倒數完，R184）；automatic：倒數完自己開始的
    /// </summary>
    public long? StartRecording(long? folder, string? app = null, bool automatic = false)
    {
        if (Recorder.IsRecording) return null;
        var now = DateTime.Now;
        // 會議 app 開會時開始的：只錄麥克風的話，戴耳機就沒有對方的聲音（R184.6）；設定不動
        var source = app is not null && Settings.RecordSource == "mic" ? "both" : Settings.RecordSource;
        try
        {
            var meeting = Db.InsertMeeting(new Meeting
            {
                MeetingDate = DateText.String(DateOnly.FromDateTime(now)),
                SourceFilename = L.F("錄音 %@", now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)),
                TemplateId = Settings.DefaultTemplate, Source = "recording", Channels = source, FolderId = folder,
                Language = Settings.DefaultMeetingLanguage.Code(),
            }, null);
            var id = meeting.Id!.Value;
            meetingAppRecording = app is null ? null : (id, new(app, MeetingDetector.DisplayName(app)), automatic, false);
            StartRecorder(id, meeting.MeetingLanguage, source);
            // 音源開不起來、沒有麥克風權限：空的會議會刪掉（RecordingFinished），留在原本的畫面
            if (!Recorder.IsRecording) return null;
            if (app is not null) Detector?.StartedRecording(app, automatic);
            Changed?.Invoke(null);
            if (automatic) StartedAutomatically?.Invoke(id); else Reveal?.Invoke(id);
            return id;
        }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Error?.Invoke(L.F("沒辦法開始錄音：%@", e.Message));
            return null;
        }
    }

    void StartRecorder(long id, MeetingLanguage language, string source)
    {
#if DEBUG
        // --set debugRecordFile=<音檔>：開始錄音改用模擬錄音（同 Mac 的 -debugRecordFile；虛擬機沒有音效裝置）
        if (Settings.String("debugRecordFile") is { Length: > 0 } file)
        {
            Recorder.StartSimulated(id, file, 1, source == "both", language, decoder);
            return;
        }
#endif
        Recorder.Start(id, language, source);
    }

    /// <summary>
    /// 自動開始的那場不到 1 分鐘就結束了（語音訊息、試麥克風；R184.4、M§153.4）：停止、放到垃圾桶、不轉錄。
    /// 使用者動過的（標記、筆記、截圖、會議語言…；筆記打到一半、正在回答提問也算）不丟，照平常的「會議好像結束了」
    /// </summary>
    public void DiscardBrief()
    {
        if (meetingAppRecording is not { Automatic: true } started || !Recorder.IsRecording || Recorder.MeetingId != started.Id
            || InUse?.Invoke(started.Id) == true || !Db.IsUntouchedRecording(started.Id, Settings.DefaultTemplate)) return;
        meetingAppRecording = started with { Brief = true };
        Recorder.Stop();
    }

    /// <summary>畫面上正在用這一場、但還沒存進資料庫：筆記打到一半、正在回答錄音中的提問（App 給）</summary>
    public Func<long, bool>? InUse { get; set; }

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
        if (!Recorder.IsRecording) StartRecording(folder);
        // 看到倒數就按錄音，剛好跟倒數完自動開始撞在一起：是要錄，不是要停
        else if (meetingAppRecording is not { Automatic: true } started || started.Id != Recorder.MeetingId || Recorder.Elapsed >= 1.5) Recorder.Stop();
    }

    /// <summary>錄音結束：把錄音檔接到會議上並排轉錄（R2.5）</summary>
    void RecordingFinished(Recorder.Result result)
    {
        // 會議結束的倒數停的（動態寫原因，M§123.1）：用過就清掉
        var meetingEnded = MeetingEndStopped == result.MeetingId;
        MeetingEndStopped = null;
        var meetingApp = meetingAppRecording?.Id == result.MeetingId ? meetingAppRecording : null;
        meetingAppRecording = null;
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
                // 人在會議裡，看不到主視窗上寫原因的對話框
                if (result.File is null && meetingApp is { App: var failed }) StartFailed?.Invoke(failed);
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
                // 自動開始、不到 1 分鐘就結束的（R184.4）：錄音檔接好了，放到垃圾桶，不轉錄、不算進統計
                if (meetingApp is { Brief: true, App: var brief })
                {
                    Db.SetTrashed(result.MeetingId, true);
                    Activity?.Recorded(result.MeetingId, meeting.DisplayTitle, "brief");
                    Discarded?.Invoke(result.MeetingId);
                    Changed?.Invoke(null);
                    Notice?.Invoke(L.F("%@ 用麥克風不到 1 分鐘，這段錄音放到垃圾桶了", brief.Name));
                    return;
                }
                // 沒人說話太久而自動停止：只轉錄到最後說話後 15 秒（M§35.3、R48.3）
                var until = result.IdleSince is double since && since + 15 < result.Duration ? since + 15 : (double?)null;
                Db.Enqueue(result.MeetingId, JobKind.Transcribe, until is double u ? JobRunner.Encode(new TranscribePayload(u)) : null);
                Usage?.Recorded(result.Duration);
                if (result.IdleSince is not null) IdleStopped?.Invoke(result.MeetingId, meeting.DisplayTitle);
                if (result.Scheduled) TimerStopped?.Invoke(result.MeetingId, meeting.DisplayTitle);
                // 動態（R146.2、M§123.1）：錄音完成，自動停止的寫原因
                Activity?.Recorded(result.MeetingId, meeting.DisplayTitle,
                    result.IdleSince is not null ? "idle" : result.Scheduled ? "timer" : meetingEnded ? "meetingEnd" : null);
            }
            catch
            {
                // 資料庫寫不進去（磁碟滿時常一起發生）：搬回 recording，下次開啟由復原流程接回（M§20.3）。會議改到一半的話改回去
                LocalFiles.TryMove(destination, file);
                try { Db.UpdateMeeting(original); } catch (Microsoft.Data.Sqlite.SqliteException) { }
                throw;
            }
            Runner.Wake();
            Changed?.Invoke(null);
            Reveal?.Invoke(result.MeetingId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // 搬不回 recording 時（防毒開著）還在 audio/，下次開啟一樣會接回來
            var kept = File.Exists(result.File) || !File.Exists(StrayRecording(result.MeetingId)) ? result.File ?? "" : StrayRecording(result.MeetingId);
            Error?.Invoke(L.F("錄音存檔失敗：%@（檔案還在 %@）", e.Message, kept));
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
        // 錄音檔已經搬到 audio/、會議還沒寫好就當掉（或搬不回 recording）：搬回 recording，走下面同一條路。
        // 不接的話，會議會被當成沒有錄音的空會議刪掉，錄音留在資料夾裡找不到（2026-12-22 code review）
        // recording 裡已經有這場的檔案時，這一份另外變成一場（檔名不帶會議 id）：兩個檔接到同一場的話，後面那個會蓋掉前面的
        var waiting = (Directory.Exists(Paths.Recording) ? Directory.GetFiles(Paths.Recording) : []).Select(MeetingIdOf).ToHashSet();
        foreach (var id in Db.UnfinishedRecordings())
            if (Recorder.MeetingId != id && File.Exists(StrayRecording(id)))
                LocalFiles.TryMove(StrayRecording(id), Path.Combine(Paths.Recording, $"{(waiting.Contains(id) ? "moved" : id)}-{Guid.NewGuid()}.wav"));
        var files = Directory.Exists(Paths.Recording) ? Directory.GetFiles(Paths.Recording) : [];
        foreach (var file in files.Where(f => Importer.Extension(f) == "wav"))
        {
            try
            {
                var seconds = WavRepair.Repair(file);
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
                        // 沒寫長度的話，錄音之後照公司規定刪掉時會跟錄到一半的空會議一樣，下次啟動整場刪掉（M§20.6）
                        if (seconds is double length) meeting.DurationSeconds = Math.Max(1, (int)Math.Round(length, MidpointRounding.AwayFromZero));
                        if (meeting.Title.Length == 0) meeting.Title = L.T("復原的錄音");
                        Db.UpdateMeeting(meeting);
                        Db.Enqueue(id, JobKind.Transcribe);
                    }
                    catch
                    {
                        // 搬回 recording、會議改回去，下次開啟再試（M§20.6）
                        LocalFiles.TryMove(destination, file);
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
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or WavRepair.RepairException or ImportException or Microsoft.Data.Sqlite.SqliteException)
            {
                Log.Error($"recover recording failed: {e.GetType().Name}");
                // 只有標頭、沒有聲音（錄音開始一兩秒內就當掉，資料還在緩衝區）：沒有東西可以復原，刪掉，空的會議在下面一起清掉。
                // Mac 會一直留著、每次開啟都再失敗一次（design-windows §6）
                try { if (new FileInfo(file).Length <= 44) LocalFiles.TryDelete(file); } catch (IOException) { }
            }
        }
        // 錄音中途當掉、連錄音檔都沒有的空會議（M§20.6）；recording 裡還有錄音檔的會議是這次沒復原成功的，留著下次再試
        var remaining = (Directory.Exists(Paths.Recording) ? Directory.GetFiles(Paths.Recording) : []).Select(MeetingIdOf).OfType<long>().ToHashSet();
        foreach (var id in Db.EmptyRecordingMeetings())
            if (!remaining.Contains(id) && Recorder.MeetingId != id && !File.Exists(StrayRecording(id)))
                try { Db.DeleteMeeting(id); } catch (Microsoft.Data.Sqlite.SqliteException) { }
    }

    /// <summary>這場的錄音停止時搬過去的位置</summary>
    string StrayRecording(long id) => Path.Combine(Paths.Audio, $"{id}.wav");

    static long? MeetingIdOf(string file) =>
        long.TryParse(Path.GetFileNameWithoutExtension(file).Split('-')[0], out var id) ? id : null;

    void CleanUpPreviousRun()
    {
        if (!Directory.Exists(Paths.Tmp)) return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(Paths.Tmp))
        {
            if (Directory.Exists(entry)) LocalFiles.TryDeleteFolder(entry); else LocalFiles.TryDelete(entry);
        }
    }
}
