using Shiyin.Data;
using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Text;

namespace Shiyin.Services;

/// <summary>編輯會議（R107、M§81、design-windows §11.40）：能不能編輯、套用、還原、30 天後清掉編輯前的錄音（同 Mac 的 MeetingEditing.swift）</summary>
public sealed partial class AppController
{
    /// <summary>編輯會議的錄音（design-windows §11.40）：Windows 是 Media Foundation（Platform）；沒給（測試）只接 WAV</summary>
    public IAudioEditor AudioEditor { get; init; } = new AudioEdit.WavOnly();

    /// <summary>正在套用編輯、分成兩場、還原的那場（接錄音要幾秒，會議頁上方顯示「正在套用編輯…」）；同時只做一場</summary>
    public long? ApplyingEdit { get; private set; }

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
    /// 套用（R107.7）：背景接好錄音（分成兩場時前後各一個檔），一個交易改資料庫，再換檔案、複製參考文件、排重新整理。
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
        if (CloudAudioProblem(AudioEdit.MeetingsIn(plan)) is { } inCloud)
        {
            Notice?.Invoke(inCloud);
            return;
        }
        // 上一次換到一半的先放好，下面才看得到這場的錄音
        RecoverEditedAudio();
        var sources = new Dictionary<long, string>();
        var titles = new Dictionary<long, string>();
        foreach (var meetingId in AudioEdit.MeetingsIn(plan))
        {
            if ((meetingId == id ? meeting : Db.Meeting(meetingId)) is not { } m) continue;
            if (Paths.HasAudio(m)) sources[meetingId] = Paths.AudioPath(m);
            titles[meetingId] = m.DisplayTitle;
        }
        var splitTitle = L.F("%@（2）", meeting.DisplayTitle);
        var parts = cut is double c ? plan.Split(c) : null;
        ApplyingEdit = id;
        Changed?.Invoke(id);
        List<string> temps = [];
        var released = false;
        try
        {
            async Task<string?> Compose(EditPlan p)
            {
                var dir = Paths.MakeTempDirectory();
                temps.Add(dir);
                return await AudioEditor.Compose(p, sources, dir, CancellationToken.None);
            }
            var head = await Compose(parts?.Head ?? plan);
            var tail = parts is { } split ? await Compose(split.Tail) : null;
            // 錄音移得開才改資料庫；沒改成的話 finally 的 RecoverEditedAudio 放回去
            released = true;
            ReleasingAudio?.Invoke(id);
            var aside = await SetAside(meeting);
            if (Db.ApplyEdit(id, plan, parts is null ? null : cut, splitTitle, head is null ? null : PathText.Extension(head)) is not { } outcome) return;
            RemoveServerJobs(outcome.ServerJobs);
            await ReplaceAudio(meeting, aside, head, outcome.FirstEdit);
            if (tail is not null && outcome.Created is { } created) await MoveWithRetry(tail, Paths.AudioPath(created));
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
            if (outcome.Retranscribe.Count > 0)
            {
                foreach (var meetingId in outcome.Retranscribe) Db.Enqueue(meetingId, JobKind.Transcribe);
                Runner.Wake();
                message += L.T("。正在轉錄");
            }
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
            RecoverEditedAudio();
            ApplyingEdit = null;
            foreach (var dir in temps) LocalFiles.TryDeleteFolder(dir);
            // 沒換成也要重新載入：播放器剛才放掉了
            if (released) AudioReplaced?.Invoke(id);
            Changed?.Invoke(id);
        }
    }

    /// <summary>編輯、還原時移開的錄音：audio\&lt;會議 id&gt;.&lt;副檔名&gt;.editing（換好就沒有了）</summary>
    const string AsideSuffix = ".editing";

    /// <summary>
    /// 要換掉的錄音先在原地改名移開，再改資料庫（R107.13）：Windows 上被開著的檔案搬不動，移不開就停在這裡，什麼都沒改到。
    /// 原本先改資料庫再搬，搬不動時逐字稿剪了、錄音還是原本那份，再編輯或還原會把它當成編輯過的刪掉。回傳移到哪裡；沒有錄音是 null
    /// </summary>
    async Task<string?> SetAside(Meeting meeting)
    {
        if (!Paths.HasAudio(meeting)) return null;
        var path = Paths.AudioPath(meeting);
        var aside = path + AsideSuffix;
        try
        {
            // 上一次移開的還沒放好（RecoverEditedAudio 搬不動）：它可能是唯一的原始錄音，不能蓋掉
            if (File.Exists(aside)) throw new IOException(aside);
            await MoveWithRetry(path, aside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"edit: the recording is in use: {e.GetType().Name}");
            throw new IOException(L.T("錄音檔正在使用中，等一下再試一次"));
        }
        return aside;
    }

    /// <summary>
    /// 換上新的錄音：第一次編輯時原本的錄音搬到 audio\edits\（還原用），之後的編輯舊的直接刪。
    /// audio\edits\ 那份不在（6.4.0 以前搬到一半失敗）時，現在這份可能就是原始錄音：不刪，放進去
    /// </summary>
    async Task ReplaceAudio(Meeting meeting, string? aside, string? replacement, bool firstEdit)
    {
        if (replacement is not null) await MoveWithRetry(replacement, Path.Combine(Paths.Audio, $"{meeting.Id}.{PathText.Extension(replacement)}"));
        if (aside is null) return;
        var name = $"{meeting.Id}.{PathText.Extension(meeting.AudioFile)}";
        var record = Db.EditRecord(meeting.Id!.Value);
        if (firstEdit || IsOriginal(record, aside)) await MoveWithRetry(aside, KeepAs(record!, name));
        else LocalFiles.TryDelete(aside);
    }

    /// <summary>紀錄記的編輯前的錄音不在，也沒有卡在別的 .editing：移開的這份可能就是，不能刪。副檔名可能換過（重新轉錄後壓縮成 m4a）</summary>
    bool IsOriginal(MeetingEditRecord? record, string aside) => record is { AudioFile.Length: > 0 } && !File.Exists(Paths.AudioRelative(record.AudioFile))
        && (StuckOriginal(record) is not { } stuck || stuck == aside);

    /// <summary>編輯前的錄音收在 audio\edits\ 的哪裡。先改紀錄再搬：中間停下來 PutAsideBack 接著做完</summary>
    string KeepAs(MeetingEditRecord record, string name)
    {
        if (record.AudioFile != "edits/" + name) Db.SetEditAudio(record.MeetingId, name);
        Directory.CreateDirectory(Paths.EditsAudio);
        return Path.Combine(Paths.EditsAudio, name);
    }

    /// <summary>編輯前的錄音還卡在 audio\&lt;檔名&gt;.editing（被別的程式開著，搬不進 audio\edits\）</summary>
    string? StuckOriginal(MeetingEditRecord record) => record.AudioFile.Length > 0 && !File.Exists(Paths.AudioRelative(record.AudioFile))
        && Path.Combine(Paths.Audio, Path.GetFileName(record.AudioFile) + AsideSuffix) is var stuck && File.Exists(stuck) ? stuck : null;

    /// <summary>
    /// 編輯、還原換錄音換到一半停下來的（資料庫沒改成、搬檔失敗、app 被關掉）：照資料庫現在的樣子把檔案放到對的地方，原始錄音一定留著。
    /// 啟動時、每次編輯和還原的前後跑；搬不動、認不出是哪一場的留到下一次
    /// </summary>
    public void RecoverEditedAudio()
    {
        try
        {
            if (Directory.Exists(Paths.EditsAudio)) foreach (var kept in Directory.EnumerateFiles(Paths.EditsAudio).ToList()) FinishRestore(kept);
            if (Directory.Exists(Paths.Audio)) foreach (var aside in Directory.EnumerateFiles(Paths.Audio, "*" + AsideSuffix).ToList()) PutAsideBack(aside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { Log.Error($"recover edited audio failed: {e.GetType().Name}"); }
    }

    /// <summary>
    /// 還原已經記進資料庫（沒有快照了）、編輯前的錄音還在 audio\edits\：搬回來。
    /// audio 裡還有一份時（6.4.0 以前刪不掉編輯過的就停住），長度對得上會議的是編輯前那份才換
    /// </summary>
    void FinishRestore(string kept)
    {
        if (MeetingOf(kept) is not (_, { } meeting) || meeting.AudioFile != Path.GetFileName(kept) || Db.EditRecord(meeting.Id!.Value) is not null) return;
        var path = Paths.AudioPath(meeting);
        if (!File.Exists(path) || (HasLength(kept, meeting.DurationSeconds) && !HasLength(path, meeting.DurationSeconds))) TryMove(kept, path);
    }

    /// <summary>移開的錄音：還沒換掉就放回原位；已經換掉的，是編輯前那份就收進 audio\edits\，確定用不到才刪</summary>
    void PutAsideBack(string aside)
    {
        var path = aside[..^AsideSuffix.Length];
        if (MeetingOf(path) is not { } owner) return;
        // 會議已經永久刪除
        if (owner.Meeting is not { } meeting) { LocalFiles.TryDelete(aside); return; }
        var name = Path.GetFileName(path);
        var record = Db.EditRecord(owner.Id);
        var original = record is { AudioFile.Length: > 0 } ? Paths.AudioRelative(record.AudioFile) : null;
        // 還原好了、編輯前的還沒搬回來（FinishRestore 搬不動）：現在放回去的話，編輯前的逐字稿會配到編輯過的錄音
        if (record is null && File.Exists(Path.Combine(Paths.EditsAudio, name))) return;
        if (meeting.AudioFile == name && !File.Exists(path)) TryMove(aside, path);
        else if (IsOriginal(record, aside)) TryMove(aside, KeepAs(record!, name));
        else if ((meeting.AudioFile.Length == 0 || File.Exists(Paths.AudioPath(meeting))) && (original is null || File.Exists(original))) LocalFiles.TryDelete(aside);
    }

    static void TryMove(string from, string to)
    {
        try { File.Move(from, to, overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"recover edited audio: move failed: {e.GetType().Name}"); }
    }

    /// <summary>audio、audio\edits\ 的檔案（&lt;會議 id&gt;.&lt;副檔名&gt;）是哪一場的：檔名不是這個樣子是 null，會議永久刪除了 Meeting 是 null</summary>
    (long Id, Meeting? Meeting)? MeetingOf(string path) =>
        long.TryParse(Path.GetFileNameWithoutExtension(path), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) ? (id, Db.Meeting(id)) : null;

    /// <summary>錄音是不是這麼長（會議記的長度是整數秒）</summary>
    bool HasLength(string path, long? seconds) => seconds is long expected && AudioSeconds(path) is double actual && Math.Abs(actual - expected) <= 1.5;

    /// <summary>刪檔案；播放器剛放掉的檔案可能還被系統開著一下子（同 MoveWithRetry）</summary>
    static async Task DeleteWithRetry(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && attempt < 10) { await Task.Delay(200); }
        }
    }

    /// <summary>換掉的錄音還留在伺服器上的（轉到一半失敗、取消的）請它刪掉；送不出去不管，過期會自己清</summary>
    void RemoveServerJobs(List<string> ids)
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
        if (Db.Meeting(id) is not { } meeting || Db.EditRecord(id) is not { } record) return;
        RecoverEditedAudio();
        ApplyingEdit = id;
        Changed?.Invoke(id);
        var released = false;
        try
        {
            // 編輯前的錄音要在，才動現在這份。現在也沒有錄音檔的（自己刪掉的）照樣還原逐字稿
            if (StuckOriginal(record) is not null) throw new IOException(L.T("錄音檔正在使用中，等一下再試一次"));
            var original = record.AudioFile.Length == 0 ? null : OriginalAudio(meeting, record);
            if (original is null && record.AudioFile.Length > 0 && Paths.HasAudio(meeting)) throw new IOException(L.T("找不到編輯前的錄音"));
            released = true;
            ReleasingAudio?.Invoke(id);
            var aside = original == Paths.AudioPath(meeting) ? null : await SetAside(meeting);
            if (Db.RestoreEdit(id) is not { } outcome) return;
            RemoveServerJobs(outcome.ServerJobs);
            // 分出去的移到垃圾桶了：它的工作不用做完（同 MoveToTrash）
            outcome.Trashed.ForEach(Runner.Cancel);
            if (original is not null && Paths.AudioRelative(outcome.RestoredAudio) is var restored && original != restored) await MoveWithRetry(original, restored);
            if (aside is not null) LocalFiles.TryDelete(aside);
            outcome.RemovedDocuments.ForEach(Db.RemoveDocumentFile);
            var message = L.T("已還原成編輯前的樣子");
            if (outcome.Trashed.Count > 0) message += L.T("，分出去的會議移到垃圾桶");
            if (outcome.Untrashed.Count > 0) message += L.T("，合併進來的會議已從垃圾桶拿出來");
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
            RecoverEditedAudio();
            ApplyingEdit = null;
            if (released) AudioReplaced?.Invoke(id);
            Changed?.Invoke(id);
        }
    }

    /// <summary>
    /// 編輯前的錄音在哪裡：audio\edits\。不在時，audio 裡的那份可能就是（6.4.0 以前編輯時搬檔失敗：逐字稿剪了，錄音沒換）：
    /// 檔名跟編輯後的不同，或長度是編輯前的、不是編輯後的。都沒有是 null
    /// </summary>
    string? OriginalAudio(Meeting meeting, MeetingEditRecord record)
    {
        if (Paths.AudioRelative(record.AudioFile) is var kept && File.Exists(kept)) return kept;
        if (JsonRead.Parse(record.Snapshot) is not { ValueKind: System.Text.Json.JsonValueKind.Object } snapshot || snapshot.Str("audioFile") is not { Length: > 0 } name) return null;
        var path = Path.Combine(Paths.Audio, name);
        if (!File.Exists(path)) return null;
        return name != meeting.AudioFile || (HasLength(path, snapshot.Long("durationSeconds")) && snapshot.Long("durationSeconds") != meeting.DurationSeconds) ? path : null;
    }

    /// <summary>
    /// 最後一次編輯超過 30 天：刪掉編輯前的錄音和快照（R107.8）；audio\edits\ 裡沒人用的檔（會議永久刪除了）一起刪。
    /// 會議還在的不刪：還原到一半沒搬回來的原始錄音（RecoverEditedAudio 會放回去）
    /// </summary>
    public void PurgeExpiredEdits()
    {
        foreach (var record in Db.ExpiredEdits(MeetingEditRecord.KeepDays))
        {
            // 刪不掉（被開著）下次再刪：先刪快照的話，這個檔就沒有人記得了
            if (record.AudioFile.Length > 0 && !LocalFiles.TryDelete(Paths.AudioRelative(record.AudioFile))) continue;
            Db.DeleteEditRecord(record.MeetingId);
        }
        if (!Directory.Exists(Paths.EditsAudio)) return;
        var keep = Db.EditAudioFiles();
        foreach (var file in Directory.EnumerateFiles(Paths.EditsAudio))
        {
            if (keep.Contains("edits/" + Path.GetFileName(file)) || MeetingOf(file) is (_, not null)) continue;
            LocalFiles.TryDelete(file);
        }
    }
}
