using Microsoft.Data.Sqlite;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Text;

namespace Shiyin.Services;

/// <summary>
/// 編輯、還原會議時換錄音檔（R107.13、design-windows §11.40）。Windows 上被開著的檔案搬不動，app 也可能剛好在中間被關掉，所以：
/// 新的錄音先放進 audio\、現在的原地改名移開，兩個都成功才改資料庫，最後照資料庫現在的樣子把檔案放到對的地方。
/// 最後一步跟啟動時的復原是同一套（RecoverEditedAudio），停在哪裡都接得下去，編輯前的錄音一定留著
/// </summary>
public sealed partial class AppController
{
    static IOException AudioBusy() => new(L.T("錄音檔正在使用中，等一下再試一次"));
    /// <summary>資料庫改好了、錄音還換不上去（被別的程式開著）：接在「已編輯…」後面</summary>
    static string AudioLater => L.T("。錄音檔正在使用中，下次打開拾音時會換好");

    // MARK: 改資料庫之前

    /// <summary>動這幾場的錄音之前：上一次換到一半的先放好。放不好（檔案被別的程式開著）回傳 false，這次先不要動</summary>
    bool AudioReady(params IReadOnlyCollection<long> ids)
    {
        var waiting = ids.Where(AudioUnsettled).ToList();
        RecoverEditedAudio();
        foreach (var id in waiting.Where(id => !AudioUnsettled(id))) AudioReplaced?.Invoke(id);
        return !ids.Any(id => AudioUnsettled(id) || HasDiscarded(id));
    }

    /// <summary>
    /// 編輯好的錄音先放進 audio\：資料庫改好之後 app 才被關掉、或搬不動，下次照樣換得上去。
    /// 暫存的資料夾下次啟動就清掉了，留在那裡的話只剩逐字稿
    /// </summary>
    async Task Stage(string? composed, long id, string before, string kind)
    {
        if (composed is not null) await MoveOrBusy(composed, Path.Combine(Paths.Audio, RecordingFiles.SwapName(id, PathText.Extension(composed), before, kind)));
    }

    /// <summary>audio\ 裡這場的錄音（name）在原地改名移開：被別的程式開著時移不開，就停在這裡，什麼都沒改到。沒有這個檔的不用</summary>
    async Task SetAside(long id, string name, string before)
    {
        var path = Path.Combine(Paths.Audio, name);
        if (name.Length == 0 || !File.Exists(path)) return;
        var aside = Path.Combine(Paths.Audio, RecordingFiles.SwapName(id, PathText.Extension(name), before, RecordingFiles.Aside));
        // 上一次移開的還在（放不回去）：它可能是唯一的原始錄音，不能蓋掉
        if (File.Exists(aside)) throw AudioBusy();
        await MoveOrBusy(path, aside);
    }

    static async Task MoveOrBusy(string from, string to)
    {
        try { await MoveWithRetry(from, to); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"edit: a recording is in use: {e.GetType().Name}");
            throw AudioBusy();
        }
    }

    // MARK: 改好資料庫之後、復原

    /// <summary>
    /// 改好（或沒改成）資料庫之後：把這場的檔案放到對的地方。剛放掉的、防毒正在掃的要等一下，每 0.2 秒再試、最多 2 秒。
    /// 回傳錄音是不是放好了；沒有的話下次啟動、下次編輯時再放
    /// </summary>
    async Task<bool> SettleAudio(long id)
    {
        for (var attempt = 0; ; attempt++)
        {
            RecoverEditedAudio();
            var unsettled = AudioUnsettled(id);
            // 用不到的（移開的舊錄音）刪不掉也算放好了，只是多等一下
            if (attempt >= 10 || (!unsettled && !SwapFiles().Any(f => f.Id == id))) return !unsettled;
            await Task.Delay(200);
        }
    }

    /// <summary>
    /// 編輯、還原換錄音換到一半的（資料庫沒改成、搬檔失敗、app 被關掉）：照資料庫現在的樣子把檔案放到對的地方。
    /// 啟動時、每次編輯和還原的前後跑；搬不動、認不出是哪一場的留到下一次。正在換的時候不能從別的地方叫（會把剛移開的放回去）
    /// </summary>
    public void RecoverEditedAudio()
    {
        try
        {
            var files = SwapFiles();
            foreach (var file in files.Where(f => f.Kind != RecordingFiles.Aside)) PlaceEdited(file);
            foreach (var kept in EditsFiles()) FinishRestore(kept);
            CollectOriginals();
            // 編輯前的先收好，後面才知道其他移開的用不到了
            foreach (var file in files.Where(f => f.Kind == RecordingFiles.Aside).OrderBy(f => f.Before != RecordingFiles.Never)) PutAsideBack(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException) { Log.Error($"recover edited audio failed: {e.GetType().Name}"); }
    }

    /// <summary>編輯好的：這次編輯記進資料庫了就換上去；沒有的是這次沒做，不要了</summary>
    void PlaceEdited(RecordingFiles.Swap file)
    {
        if (Destination(file) is not { } meeting) { LocalFiles.TryDelete(file.Path); return; }
        var id = meeting.Id!.Value;
        var path = Paths.AudioPath(meeting);
        // 換掉的應該已經移開了；萬一還在，可能是編輯前那份的先收起來
        if (File.Exists(path) && Db.EditRecord(id) is { } record && IsOriginal(record, path) && !TryMove(path, KeepAs(record, Path.GetFileName(path)))) return;
        // 這之前可能已經把逐字稿存上雲端、錄音沿用舊的那份：要再傳一次
        if (TryMove(file.Path, path)) Db.MarkAudioChanged(id);
    }

    /// <summary>編輯好的錄音要放到哪一場；這次編輯沒有記進資料庫、那場永久刪除了、錄音後來清掉了是 null</summary>
    Meeting? Destination(RecordingFiles.Swap file)
    {
        if (Db.EditRecord(file.Id) is not { } record || RecordingFiles.Stamp(record) == file.Before) return null;
        var id = file.Kind == RecordingFiles.SplitOff ? record.SplitIds.LastOrDefault() : file.Id;
        return Db.Meeting(id) is { } meeting && meeting.AudioFile == $"{id}.{file.Extension}" ? meeting : null;
    }

    /// <summary>還原已經記進資料庫（沒有快照了）、編輯前的錄音還在 audio\edits\：搬回來</summary>
    void FinishRestore(string kept)
    {
        if (RestorePending(kept) is { } meeting && TryMove(kept, Paths.AudioPath(meeting))) Db.MarkAudioChanged(meeting.Id!.Value);
    }

    /// <summary>
    /// audio\edits\ 的這份是還原之後還沒搬回去的：回傳那場會議。
    /// audio 裡還有一份時（6.4.0 以前刪不掉編輯過的就停住），長度對得上會議的是編輯前那份才算
    /// </summary>
    Meeting? RestorePending(string kept)
    {
        if (MeetingOf(kept) is not (_, { } meeting) || meeting.AudioFile != Path.GetFileName(kept) || Db.EditRecord(meeting.Id!.Value) is not null) return null;
        var path = Paths.AudioPath(meeting);
        return !File.Exists(path) || (HasLength(kept, meeting.DurationSeconds) && !HasLength(path, meeting.DurationSeconds)) ? meeting : null;
    }

    /// <summary>
    /// 編輯前的錄音還在原位、檔名跟現在的不同（6.4.0 以前編輯時搬檔失敗：新的是 m4a，原本的 wav 沒搬走）：收進 audio\edits\。
    /// 之後錄音再換過（雲端紀錄、再編輯一次）就分不出哪一份是編輯前的
    /// </summary>
    void CollectOriginals()
    {
        foreach (var path in Db.EditAudioFiles().Where(f => !File.Exists(Paths.AudioRelative(f))).Select(f => Path.Combine(Paths.Audio, Path.GetFileName(f))))
        {
            if (!File.Exists(path) || MeetingOf(path) is not (_, { } meeting) || meeting.AudioFile == Path.GetFileName(path)) continue;
            if (Db.EditRecord(meeting.Id!.Value) is { } record && StuckOriginal(record) is null) TryMove(path, KeepAs(record, Path.GetFileName(path)));
        }
    }

    /// <summary>移開的：這次沒有記進資料庫就放回原位；記了的，可能是編輯前那份就收進 audio\edits\，確定用不到才刪</summary>
    void PutAsideBack(RecordingFiles.Swap aside)
    {
        // 會議已經永久刪除
        if (Db.Meeting(aside.Id) is not { } meeting) { LocalFiles.TryDelete(aside.Path); return; }
        var path = Path.Combine(Paths.Audio, aside.Name);
        var record = Db.EditRecord(aside.Id);
        if (aside.Before is { } before)
        {
            if (RecordingFiles.Stamp(record) == before)
            {
                PutBack();
                return;
            }
        }
        else
        {
            // 6.4.1 移開的沒有記號，看現在的錄音在不在。還原好了、編輯前的還沒搬回來時不能放回去：編輯前的逐字稿會配到編輯過的錄音
            if (record is null && File.Exists(Path.Combine(Paths.EditsAudio, aside.Name))) return;
            if (meeting.AudioFile == aside.Name && !File.Exists(path)) { PutBack(); return; }
        }
        var original = record is { AudioFile.Length: > 0 } ? Paths.AudioRelative(record.AudioFile) : null;
        if (IsOriginal(record, aside.Path)) TryMove(aside.Path, KeepAs(record!, aside.Name));
        else if ((meeting.AudioFile.Length == 0 || File.Exists(Paths.AudioPath(meeting))) && (original is null || File.Exists(original))) LocalFiles.TryDelete(aside.Path);

        // 移開的時候雲端紀錄剛好在傳這場的話，會當成沒有錄音：再傳一次
        void PutBack() { if (!File.Exists(path) && TryMove(aside.Path, path)) Db.MarkAudioChanged(aside.Id); }
    }

    // MARK: 還沒放好的

    /// <summary>
    /// 這場的錄音還沒放好（換到一半，檔案被別的程式開著）：先不能編輯、還原，雲端紀錄也不傳、不換，等放好了再說。
    /// 不等的話，編輯會變成沒有錄音，雲端會存成新的逐字稿配舊的錄音
    /// </summary>
    public bool AudioUnsettled(long id)
    {
        try { return SwapFiles().Any(f => WaitingOn(f).Contains(id)) || EditsFiles($"{id}.*").Any(kept => RestorePending(kept) is not null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Error($"check edited audio failed: {e.GetType().Name}");
            return false;
        }
    }

    /// <summary>
    /// 哪幾場的錄音在等這個檔案。編輯好的：要放到的那場，和編輯的那場（分成兩場時不同，再編輯一次就認不出是哪一次分出去的）；
    /// 移開的：該放回去、還沒放回去的那場
    /// </summary>
    long[] WaitingOn(RecordingFiles.Swap file)
    {
        if (file.Kind != RecordingFiles.Aside) return Destination(file) is { } meeting ? [file.Id, meeting.Id!.Value] : [];
        return Db.Meeting(file.Id) is { } owner && owner.AudioFile == file.Name && !File.Exists(Paths.AudioPath(owner))
            && (file.Before is null || RecordingFiles.Stamp(Db.EditRecord(file.Id)) == file.Before) ? [file.Id] : [];
    }

    /// <summary>
    /// 上一次沒做成、編輯好的還刪不掉（防毒、備份正開著）。記號比的是「跟資料庫現在的一樣就是沒做成」：
    /// 這時再編輯一次，它會被當成這一次的，放開之後蓋掉更早分出去那場的錄音
    /// </summary>
    bool HasDiscarded(long id)
    {
        try { return SwapFiles().Any(f => f.Id == id && f.Kind != RecordingFiles.Aside); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"check discarded audio failed: {e.GetType().Name}");
            return false;
        }
    }

    /// <summary>
    /// 從這場分出去的那場，錄音還沒放好：照這場的編輯紀錄才認得出是誰的，這時永久刪除這場，那份錄音下次就被當成用不到的刪掉。
    /// 兩場一起刪的（going）不用等
    /// </summary>
    bool HoldsSplitAudio(long id, params IReadOnlyCollection<long> going) => SwapFiles().Any(f =>
        f.Id == id && f.Kind == RecordingFiles.SplitOff && Destination(f) is { } split && !going.Contains(split.Id!.Value));

    List<RecordingFiles.Swap> SwapFiles() =>
        Directory.Exists(Paths.Audio) ? Directory.EnumerateFiles(Paths.Audio).Select(RecordingFiles.ParseSwap).OfType<RecordingFiles.Swap>().ToList() : [];

    List<string> EditsFiles(string pattern = "*") => Directory.Exists(Paths.EditsAudio) ? Directory.EnumerateFiles(Paths.EditsAudio, pattern).ToList() : [];

    // MARK: 編輯前的錄音

    /// <summary>
    /// 這份可能是編輯前的錄音，不能刪：第一次編輯移開的一定是；其他的看紀錄記的那份在不在（6.4.0 以前編輯時搬檔失敗，編輯前的還在原位）。
    /// 副檔名可能跟紀錄記的不同（之後重新轉錄、壓縮成 m4a）
    /// </summary>
    bool IsOriginal(MeetingEditRecord? record, string path) => record is { AudioFile.Length: > 0 }
        && (RecordingFiles.ParseSwap(path) is { Kind: RecordingFiles.Aside, Before: RecordingFiles.Never }
            || (!File.Exists(Paths.AudioRelative(record.AudioFile)) && (StuckOriginal(record) is not { } stuck || stuck == path)));

    /// <summary>編輯前的錄音收在 audio\edits\ 的哪裡。先改紀錄再搬：中間停下來 PutAsideBack 接著做完</summary>
    string KeepAs(MeetingEditRecord record, string name)
    {
        if (record.AudioFile != "edits/" + name) Db.SetEditAudio(record.MeetingId, name);
        Directory.CreateDirectory(Paths.EditsAudio);
        return Path.Combine(Paths.EditsAudio, name);
    }

    /// <summary>編輯前的錄音移開了、還收不進 audio\edits\（被別的程式開著）</summary>
    string? StuckOriginal(MeetingEditRecord record)
    {
        if (record.AudioFile.Length == 0 || File.Exists(Paths.AudioRelative(record.AudioFile))) return null;
        var asides = SwapFiles().Where(f => f.Kind == RecordingFiles.Aside && f.Id == record.MeetingId).ToList();
        return (asides.Find(f => f.Before == RecordingFiles.Never) ?? asides.Find(f => f.Name == Path.GetFileName(record.AudioFile)))?.Path;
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

    /// <summary>不再用的錄音（雲端換成別台的版本）：可能是編輯前的那份就收進 audio\edits\，不然刪掉</summary>
    async Task Retire(long id, string path)
    {
        if (!File.Exists(path)) return;
        if (Db.EditRecord(id) is { } record && IsOriginal(record, path)) await MoveWithRetry(path, KeepAs(record, Path.GetFileName(path)));
        else await DeleteWithRetry(path);
    }

    /// <summary>
    /// 最後一次編輯超過 30 天：刪掉編輯前的錄音和快照（R107.8）；audio\edits\ 裡沒人用的檔（會議永久刪除了）一起刪。
    /// 會議還在的不刪：還原到一半沒搬回來的原始錄音（RecoverEditedAudio 會放回去）
    /// </summary>
    public void PurgeExpiredEdits()
    {
        foreach (var record in Db.ExpiredEdits(MeetingEditRecord.KeepDays))
        {
            if (AudioUnsettled(record.MeetingId) || StuckOriginal(record) is not null || OnlyRecording(record)) continue;
            // 刪不掉（被開著）下次再刪：先刪快照的話，這個檔就沒有人記得了
            if (record.AudioFile.Length > 0 && !LocalFiles.TryDelete(Paths.AudioRelative(record.AudioFile))) continue;
            Db.DeleteEditRecord(record.MeetingId);
        }
        var keep = Db.EditAudioFiles();
        foreach (var file in EditsFiles())
        {
            if (keep.Contains("edits/" + Path.GetFileName(file)) || MeetingOf(file) is (_, not null)) continue;
            LocalFiles.TryDelete(file);
        }
    }

    /// <summary>這場、或分出去的那場該有的錄音檔不見了：編輯前的這份是唯一的錄音，到期也留著，還原得回來</summary>
    bool OnlyRecording(MeetingEditRecord record) => record.AudioFile.Length > 0 && File.Exists(Paths.AudioRelative(record.AudioFile))
        && record.SplitIds.Prepend(record.MeetingId).Any(id => Db.Meeting(id) is { AudioFile.Length: > 0 } meeting && !Paths.HasAudio(meeting));

    // MARK: 檔案

    static bool TryMove(string from, string to)
    {
        try { File.Move(from, to, overwrite: true); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"edited audio: move failed: {e.GetType().Name}"); return false; }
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
}
