using Shiyin.Data;
using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Text;
using Shiyin.Transcribe;

namespace Shiyin.Services;

/// <summary>編輯會議（R107、M§81、design-windows §11.40）：能不能編輯、套用、還原、30 天後清掉編輯前的錄音（同 Mac 的 MeetingEditing.swift）</summary>
public sealed partial class AppController
{
    /// <summary>編輯會議的錄音（design-windows §11.40）：Windows 是 Media Foundation（Platform）；沒給（測試）只接 WAV</summary>
    public IAudioEditor AudioEditor { get; init; } = new AudioEdit.WavOnly();

    /// <summary>正在套用編輯、分成兩場、還原的那場（接錄音要幾秒，會議頁上方顯示「正在套用編輯…」）；同時只做一場</summary>
    public long? ApplyingEdit { get; private set; }

    /// <summary>這場正在套用編輯、還原（合併進來的那幾場也算）：錄音、內容這時不能從別的地方換掉（雲端紀錄、本機只留最近的錄音、公司規定）</summary>
    public bool IsApplyingEdit(long id) => applying.Contains(id);
    volatile IReadOnlyCollection<long> applying = [];

    /// <summary>錄音的長度（秒）；讀不到是 null</summary>
    public double? AudioSeconds(string path)
    {
        try
        {
            using var reader = AudioEditor.Open(path);
            return reader.Seconds;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>
    /// 從那個字開始播（R183、M§152.2）：那個字在錄音的第幾秒。text 是畫面上的字（精簡版可能不一樣）、at 是第幾個字（UTF-16）；
    /// 讀那一句的聲音估，讀不到時只照字數分。背景執行
    /// </summary>
    public Task<double> WordStart(Meeting meeting, Segment segment, string text, int at) => Task.Run(() =>
    {
        var seconds = segment.End - segment.Start;
        float[] levels = [];
        try
        {
            using var reader = AudioEditor.Open(Paths.AudioPath(meeting));
            levels = AudioLevels.Read(reader, segment.Start, seconds, meeting.Channels == "both" ? segment.Channel : null);
        }
        // 什麼樣的檔案都可能遇到，聽得到就好：不能因為估不準就不播
        catch (Exception e) { Log.Error($"word start: can't read audio {e.GetType().Name}"); }
        return segment.Start + WordTiming.Start(at, text, seconds, levels);
    });

    /// <summary>編輯畫面的波形（M§81.5）：每 step 秒一個峰值。背景執行</summary>
    public Task<float[]> Peaks(string path, double step, CancellationToken cancel) => Task.Run(() =>
    {
        using var stream = decoder.Open(path);
        return AudioEdit.Peaks(stream, step, cancel);
    }, cancel);

    /// <summary>不能編輯的原因（R107.1）；null 是可以，空字串是會議不見了（不用說）</summary>
    public string? EditProblem(long id)
    {
        if (Db.Meeting(id) is not { } meeting) return "";
        if (Recorder.IsRecording && Recorder.MeetingId == id) return L.T("這場會議還在錄音，請先停止錄音再編輯");
        if (meeting.DeletedAt is not null) return L.T("垃圾桶裡的會議要先還原才能操作");
        if (ApplyingEdit is not null || Db.HasActiveJobs(id) || Runner.RunningJob(id) is not null) return L.T("正在處理這場會議，完成後才能編輯");
        return null;
    }

    /// <summary>「編輯會議…」（右鍵、「⋯」、更多）：可以的話回傳 true，畫面打開編輯畫面；不行就說原因</summary>
    public bool RequestEditMeeting(long id)
    {
        if (EditProblem(id) is { } problem)
        {
            if (problem.Length > 0) Notice?.Invoke(problem);
            return false;
        }
        // 錄音只在雲端（R152）：先下載。沒有錄音的編輯會讓雲端留著舊的完整錄音（M§127）
        if (CloudAudioProblem([id]) is { } inCloud)
        {
            Notice?.Invoke(inCloud);
            return false;
        }
        if (!AudioReady(id))
        {
            Notice?.Invoke(AudioBusy().Message);
            return false;
        }
        return true;
    }

    /// <summary>
    /// 合併時可以選的會議（M§81.5）：不在垃圾桶、不是這場、不在錄音或處理中；同一天、前後三天的在前面（照相差的天數），
    /// 其他照列表的順序（日期新的在前）
    /// </summary>
    public (List<MeetingRow> Near, List<MeetingRow> Older) MergeCandidates(long id)
    {
        if (Db.Meeting(id) is not { } base_ || DateText.Date(base_.MeetingDate) is not { } day) return ([], []);
        var rows = Db.MeetingRows().Where(r => r.Id != id && !(Recorder.IsRecording && Recorder.MeetingId == r.Id) && !Db.HasActiveJobs(r.Id)).ToList();
        double Distance(MeetingRow r) => DateText.Date(r.Meeting.MeetingDate) is { } d ? Math.Abs(d.DayNumber - day.DayNumber) : double.PositiveInfinity;
        return (rows.Where(r => Distance(r) <= 3).OrderBy(Distance).ToList(), rows.Where(r => Distance(r) > 3).ToList());
    }

    /// <summary>
    /// 套用（R107.7）：背景接好錄音（分成兩場時前後各一個檔），一個交易改資料庫，再換檔案（EditAudio）、複製參考文件、排重新整理。
    /// cut 是新時間軸上的切點
    /// </summary>
    public async Task ApplyMeetingEdit(long id, EditPlan plan, double? cut)
    {
        if (EditProblem(id) is { } problem)
        {
            if (problem.Length > 0) Notice?.Invoke(problem);
            return;
        }
        if (Db.Meeting(id) is not { } meeting) return;
        // 合併進來的那場錄音只在雲端：先下載，不然那一段會變成安靜（M§127）
        var used = AudioEdit.MeetingsIn(plan);
        if (CloudAudioProblem(used) is { } inCloud)
        {
            Notice?.Invoke(inCloud);
            return;
        }
        var splitTitle = L.F("%@（2）", meeting.DisplayTitle);
        var parts = cut is double c ? plan.Split(c) : null;
        (ApplyingEdit, applying) = (id, [id, .. used]);
        Changed?.Invoke(id);
        List<string> temps = [];
        var (released, settled) = (false, (bool?)null);
        try
        {
            // 上一次換到一半的先放好：放不好就照著沒有錄音編輯的話，原本的錄音就接不回來了
            if (!AudioReady([id, .. used])) throw AudioBusy();
            var sources = new Dictionary<long, string>();
            var titles = new Dictionary<long, string>();
            foreach (var meetingId in used)
            {
                if ((meetingId == id ? meeting : Db.Meeting(meetingId)) is not { } m) continue;
                if (Paths.HasAudio(m)) sources[meetingId] = Paths.AudioPath(m);
                titles[meetingId] = m.DisplayTitle;
            }
            async Task<string?> Compose(EditPlan p)
            {
                var dir = Paths.MakeTempDirectory();
                temps.Add(dir);
                return await AudioEditor.Compose(p, sources, dir, CancellationToken.None);
            }
            var head = await Compose(parts?.Head ?? plan);
            var tail = parts is { } split ? await Compose(split.Tail) : null;
            released = true;
            ReleasingAudio?.Invoke(id);
            // 新的放進 audio\、現在的移得開，才改資料庫；沒改成的話 finally 的 SettleAudio 放回去
            var before = RecordingFiles.Stamp(Db.EditRecord(id));
            await Stage(head, id, before, RecordingFiles.Edited);
            await Stage(tail, id, before, RecordingFiles.SplitOff);
            await SetAside(id, meeting.AudioFile, before);
            if (Db.ApplyEdit(id, plan, parts is null ? null : cut, splitTitle, head is null ? null : PathText.Extension(head)) is not { } outcome) return;
            RemoveServerJobs(outcome.ServerJobs);
            settled = await SettleAudio(id);
            foreach (var (from, to) in outcome.DocumentCopies)
            {
                try
                {
                    var target = Path.Combine([Paths.Documents, .. to.Split('/')]);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(Path.Combine([Paths.Documents, .. from.Split('/')]), target, overwrite: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"copy document failed: {e.GetType().Name}"); }
            }
            var others = titles.Where(p => p.Key != id).Select(p => p.Value).ToList();
            var message = outcome.Created is { } split2 ? L.F("已分成兩場：「%@」", split2.DisplayTitle)
                : others.Count > 0 ? L.F("已合併「%@」，那場移到垃圾桶", others[0])
                : L.F("已編輯「%@」", meeting.DisplayTitle);
            if (outcome.Resummarize.Count == 0) { }
            else if (Settings.SummarizerReady)
            {
                foreach (var meetingId in outcome.Resummarize) Db.Enqueue(meetingId, JobKind.Summarize);
                Runner.Wake();
                message += L.T("。會議紀錄正在重新整理");
            }
            else message += L.T("。會議紀錄要重新整理，設定好整理工具後按「重新整理」");
            // 錄音還沒換上去的先不轉（找不到檔案）：換好之後會議頁有「開始轉錄」
            if (outcome.Retranscribe.Count > 0 && settled != false)
            {
                foreach (var meetingId in outcome.Retranscribe) Db.Enqueue(meetingId, JobKind.Transcribe);
                Runner.Wake();
                message += L.T("。正在轉錄");
            }
            if (settled == false) message += AudioLater;
            Changed?.Invoke(null);
            Notice?.Invoke(message);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error($"apply edit failed: {e.GetType().Name}");
            Error?.Invoke(L.F("編輯會議失敗：%@", e.Message));
            Changed?.Invoke(null);
        }
        finally
        {
            if (settled is null) await SettleAudio(id);
            (ApplyingEdit, applying) = (null, []);
            foreach (var dir in temps) LocalFiles.TryDeleteFolder(dir);
            // 沒換成也要重新載入：播放器剛才放掉了
            if (released) AudioReplaced?.Invoke(id);
            Changed?.Invoke(id);
        }
    }

    /// <summary>換掉的錄音還留在伺服器上的（轉到一半失敗、取消的）請它刪掉；送不出去不管，過期會自己清</summary>
    internal void RemoveServerJobs(List<string> ids)
    {
        if (Enterprise is { } enterprise) foreach (var remoteId in ids) _ = ServerTranscriber.Remove(enterprise, remoteId);
    }

    /// <summary>「還原成編輯前的樣子…」：可以的話回傳 true（畫面打開確認）；沒編輯過、不能動時說明（R107.8）</summary>
    public bool RequestRestoreEdit(long id)
    {
        if (Db.EditRecord(id) is null)
        {
            Notice?.Invoke(L.T("這場會議沒有編輯過。編輯會議後 30 天內可以從這裡還原。"));
            return false;
        }
        if (EditProblem(id) is { } problem)
        {
            if (problem.Length > 0) Notice?.Invoke(problem);
            return false;
        }
        return true;
    }

    /// <summary>還原確認彈窗的說明：原本多長、編輯後的修改會不見、分出去的會議移到垃圾桶、合併進來的從垃圾桶拿出來</summary>
    public string RestoreEditMessage(long id)
    {
        if (Db.EditRecord(id) is not { } record || JsonRead.Parse(record.Snapshot) is not { ValueKind: System.Text.Json.JsonValueKind.Object } snapshot) return "";
        var lines = new List<string>
        {
            L.F("會議會回到編輯前的樣子（原本 %@），錄音、逐字稿、標記重點、會議紀錄都換回來。", TimeFormat.String(snapshot.Long("durationSeconds") ?? 0)),
            L.T("編輯之後對逐字稿、說話者、筆記的修改會不見。"),
        };
        foreach (var other in record.SplitIds)
            if (Db.Meeting(other) is { DeletedAt: null } m) lines.Add(L.F("分出去的「%@」會移到垃圾桶。", m.DisplayTitle));
        foreach (var other in record.MergedIds)
            if (Db.Meeting(other) is { DeletedAt: not null } m) lines.Add(L.F("合併進來的「%@」會從垃圾桶還原。", m.DisplayTitle));
        return string.Join("\n", lines.Select(l => "・" + l));  // l10n-skip
    }

    /// <summary>還原（確認後）：資料一個交易換回去，錄音從 audio\edits\ 搬回來、刪掉現在的，編輯後加進來的參考文件刪掉</summary>
    public async Task RestoreMeetingEdit(long id)
    {
        if (EditProblem(id) is { } problem)
        {
            if (problem.Length > 0) Notice?.Invoke(problem);
            return;
        }
        if (Db.Meeting(id) is not { } meeting || Db.EditRecord(id) is null) return;
        (ApplyingEdit, applying) = (id, [id]);
        Changed?.Invoke(id);
        var (released, settled) = (false, (bool?)null);
        try
        {
            // 編輯前的錄音要在，才動現在這份。現在也沒有錄音檔的（自己刪掉的）照樣還原逐字稿
            if (!AudioReady(id) || Db.EditRecord(id) is not { } record || StuckOriginal(record) is not null) throw AudioBusy();
            var original = record.AudioFile.Length == 0 ? null : OriginalAudio(meeting, record);
            if (original is null && record.AudioFile.Length > 0 && Paths.HasAudio(meeting)) throw new IOException(L.T("找不到編輯前的錄音"));
            released = true;
            ReleasingAudio?.Invoke(id);
            var stamp = RecordingFiles.Stamp(record);
            if (original != Paths.AudioPath(meeting)) await SetAside(id, meeting.AudioFile, stamp);
            // 要放回去的位置還有別的檔（編輯過的 wav 壓縮成 m4a 之後沒刪掉）：也移開，不然搬回來時分不出哪一份是編輯前的
            if (original is not null && original == Paths.AudioRelative(record.AudioFile)) await SetAside(id, Path.GetFileName(original), stamp);
            if (Db.RestoreEdit(id, original is not null) is not { } outcome) return;
            RemoveServerJobs(outcome.ServerJobs);
            // 分出去的移到垃圾桶了：它的工作不用做完（同 MoveToTrash）
            outcome.Trashed.ForEach(Runner.Cancel);
            settled = await SettleAudio(id);
            outcome.RemovedDocuments.ForEach(Db.RemoveDocumentFile);
            var message = L.T("已還原成編輯前的樣子");
            if (outcome.Trashed.Count > 0) message += L.T("，分出去的會議移到垃圾桶");
            if (outcome.Untrashed.Count > 0) message += L.T("，合併進來的會議已從垃圾桶拿出來");
            if (settled == false) message += AudioLater;
            Changed?.Invoke(null);
            Notice?.Invoke(message);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error($"restore edit failed: {e.GetType().Name}");
            Error?.Invoke(L.F("還原失敗：%@", e.Message));
            Changed?.Invoke(null);
        }
        finally
        {
            if (settled is null) await SettleAudio(id);
            (ApplyingEdit, applying) = (null, []);
            if (released) AudioReplaced?.Invoke(id);
            Changed?.Invoke(id);
        }
    }
}
