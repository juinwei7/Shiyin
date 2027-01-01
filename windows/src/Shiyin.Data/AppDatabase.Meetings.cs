using System.Globalization;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Text;

namespace Shiyin.Data;

/// <summary>列表用：會議加上推算狀態所需的資料</summary>
public sealed record MeetingRow(Meeting Meeting, Job? LatestJob, int ReviewCount)
{
    public long Id => Meeting.Id ?? 0;
}

public sealed record ReplaceResult(int SegmentsChanged, bool NotesChanged);

/// <summary>會議紀錄怎麼來的，決定草稿狀態和要不要留版本（M§21.3）</summary>
public enum NotesSource
{
    /// <summary>手動編輯、取代、略過待確認、匯入：草稿被改過就標成 2</summary>
    Edit,
    /// <summary>用即時逐字稿整理的草稿：notes_draft = 1，不留版本</summary>
    Draft,
    /// <summary>正式整理：取代沒改過的草稿不留版本；取代改過的草稿留一版（原因「草稿（改過）」）</summary>
    Generated,
    /// <summary>校稿：在草稿上校稿，結果仍然是草稿（2）</summary>
    Revised,
}

public sealed partial class AppDatabase
{
    /// <summary>
    /// 會議的狀態看最後一個這種工作（同 Mac 的 statusJobs）。背景的輔助工作不算（M§21.2、§23.3）；轉錄還沒成功時草稿紀錄也不算：
    /// 它排在轉錄後面，算進來的話轉錄還在排隊、失敗、取消都會被它蓋住，看起來像做完了（M§21.3）
    /// </summary>
    static readonly string StatusJobs = $$"""
        kind NOT IN ({{string.Join(", ", JobKinds.All.Where(k => k.IsAuxiliary()).Select(k => $"'{k.Code()}'"))}}) AND NOT (kind = 'summarize' AND IFNULL(payload, '') LIKE '%"draft":true%' AND IFNULL((SELECT t.status FROM jobs t
            WHERE t.meeting_id = jobs.meeting_id AND t.kind = 'transcribe' ORDER BY t.id DESC LIMIT 1), 'done') <> 'done')
        """;

    // MARK: 會議

    public List<MeetingRow> MeetingRows(bool trash = false) => Read(db =>
    {
        var meetings = db.Query($"SELECT * FROM meetings WHERE deleted_at IS {(trash ? "NOT " : "")}NULL ORDER BY meeting_date DESC, id DESC")
            .Select(ToMeeting).ToList();
        var latest = db.Query($"SELECT * FROM jobs WHERE id IN (SELECT MAX(id) FROM jobs WHERE {StatusJobs} GROUP BY meeting_id)")
            .Select(ToJob).ToDictionary(j => j.MeetingId);
        // 待確認的題數也算說話者的建議（R33.3）
        var speakerQuestions = db.Query("SELECT meeting_id, COUNT(*) AS n FROM speakers WHERE name_source = 'default' AND suggested_name IS NOT NULL GROUP BY meeting_id")
            .ToDictionary(r => r.Long("meeting_id"), r => r.Int("n"));
        return meetings.Select(m => new MeetingRow(m, latest.GetValueOrDefault(m.Id ?? 0),
            ReviewCount(m) + speakerQuestions.GetValueOrDefault(m.Id ?? 0))).ToList();
    });

    /// <summary>每場會議紀錄的 JSON 和待確認的題數（同 Mac 的 NotesCache，M§118.1）：每次重讀清單都把每一場的 JSON 解一次很慢，
    /// 一個字都沒變才用留著的。只留題數：MeetingNotes 裡是可以改的清單，不共用</summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<long, (string Json, int Count)> reviewCounts = new();
    /// <summary>留幾場：超過就整個清掉重來</summary>
    const int ReviewCountsKept = 3000;

    int ReviewCount(Meeting m)
    {
        if (m.Notes is not { Length: > 0 } json || m.Id is not long id) return 0;
        if (reviewCounts.TryGetValue(id, out var cached) && cached.Json == json) return cached.Count;
        var count = m.DecodedNotes?.ReviewItems.Count ?? 0;
        if (reviewCounts.Count >= ReviewCountsKept) reviewCounts.Clear();
        reviewCounts[id] = (json, count);
        return count;
    }

    public Meeting? Meeting(long id) => Read(db => FetchMeeting(db, id));

    /// <summary>這個 id 給過會議（id 不會重複用）：現在沒有這場，就是永久刪除了。資料庫換回比較舊的備份時，之後才錄的不算</summary>
    public bool HadMeeting(long id) => Read(db => db.Scalar("SELECT seq FROM sqlite_sequence WHERE name = 'meetings'") is long last && id <= last);

    public List<Segment> Segments(long meetingId, string kind = "final") =>
        Read(db => db.Query("SELECT * FROM segments WHERE meeting_id = ? AND kind = ? ORDER BY seq", meetingId, kind).Select(ToSegment).ToList());

    /// <summary>只讀這幾段（改一段文字、接受校正之後，M§21.12）</summary>
    public List<Segment> Segments(IReadOnlyList<long> ids) => ids.Count == 0 ? [] : Read(db =>
        db.Query($"SELECT * FROM segments WHERE id IN ({string.Join(", ", ids.Select(_ => "?"))})", ids.Cast<object?>().ToArray()).Select(ToSegment).ToList());

    public int VersionCount(long meetingId) => Read(db => (int)(long)db.Scalar("SELECT COUNT(*) FROM notes_versions WHERE meeting_id = ?", meetingId)!);

    public Job? LatestJob(long meetingId) => Read(db => LatestJob(db, meetingId));

    static Job? LatestJob(Db db, long meetingId) =>
        db.QueryOne($"SELECT * FROM jobs WHERE meeting_id = ? AND {StatusJobs} ORDER BY id DESC LIMIT 1", meetingId) is { } r ? ToJob(r) : null;

    /// <summary>某種工作最後一次的紀錄（輔助工作也算；精簡逐字稿失敗時要說明，R96、M§70）</summary>
    public Job? LastJob(long meetingId, JobKind kind) => Read(db =>
        db.QueryOne("SELECT * FROM jobs WHERE meeting_id = ? AND kind = ? ORDER BY id DESC LIMIT 1", meetingId, kind.Code()) is { } r ? ToJob(r) : null);

    /// <summary>精簡逐字稿（R96、M§70）：段落 id → 精簡後的文字（空字串是整句都是贅字）；沒產生過是空的</summary>
    public Dictionary<long, string> CleanLines(long meetingId) => Read(db =>
        db.Query("SELECT c.segment_id, c.text FROM clean_lines c JOIN segments s ON s.id = c.segment_id WHERE s.meeting_id = ?", meetingId)
            .ToDictionary(r => r.Long("segment_id"), r => r.Str("text")));

    /// <summary>存精簡逐字稿：這場會議原本的精簡版整份換掉；段落已經不在（整理期間被刪、重新轉錄）的跳過（同 Mac）</summary>
    public void SaveCleanLines(long meetingId, IReadOnlyDictionary<long, string> lines) => Write(db =>
    {
        db.Execute("DELETE FROM clean_lines WHERE segment_id IN (SELECT id FROM segments WHERE meeting_id = ?)", meetingId);
        foreach (var (id, text) in lines)
            db.Execute("INSERT INTO clean_lines (segment_id, text) SELECT id, ? FROM segments WHERE id = ? AND meeting_id = ?", text, id, meetingId);
    });

    /// <summary>最後一次完成的轉錄的 payload（M§35.3：until 是只轉錄到第幾秒）；沒有就是 null</summary>
    public string? LastTranscribePayload(long meetingId) => Read(db =>
        db.Scalar("SELECT payload FROM jobs WHERE meeting_id = ? AND kind = 'transcribe' AND status = 'done' ORDER BY id DESC LIMIT 1", meetingId) as string);

    /// <summary>建立會議並給定錄音檔名（需要先拿到 id 才能命名，所以在同一個交易裡做兩步）</summary>
    public Meeting InsertMeeting(Meeting meeting, string? audioExtension) => Write(db =>
    {
        var m = meeting.Clone();
        m.Id = InsertMeetingRow(db, m);
        if (audioExtension is not null) m.AudioFile = $"{m.Id}.{audioExtension}";
        UpdateMeetingRow(db, m);
        Index(db, m.Id!.Value, SearchKind.Title, m.DisplayTitle);
        return m;
    });

    public void UpdateMeeting(Meeting meeting) => Write(db =>
    {
        var m = meeting.Clone();
        m.UpdatedAt = Clock.Now();
        UpdateMeetingRow(db, m);
        Index(db, m.Id!.Value, SearchKind.Title, m.DisplayTitle);
        Index(db, m.Id!.Value, SearchKind.UserNotes, m.UserNotes);
    });

    /// <summary>
    /// 移進資料夾（R9.2）；folderId 是 null 時移出資料夾。
    /// 自己移進、移出資料夾後不再自動放、不再建議（folder_decided，M§72）
    /// </summary>
    public void SetFolder(IReadOnlyList<long> ids, long? folderId)
    {
        if (ids.Count == 0) return;
        Write(db =>
        {
            foreach (var id in ids) db.Execute("UPDATE meetings SET folder_id = ?, folder_decided = 1, updated_at = ? WHERE id = ?", folderId, Clock.Now(), id);
        });
    }

    /// <summary>還沒錄完的會議（同 Mac 的 Meeting.unfinishedRecordingSQL）：錄音檔、長度都是停止錄音時才寫。
    /// 只看沒有錄音檔不夠：錄音移到雲端（R152）、照公司規定刪掉（R142.2）的會議也沒有錄音檔（2026-12-22 code review）</summary>
    public const string UnfinishedRecordingSql = "(source = 'recording' AND audio_file = '' AND duration_seconds IS NULL)";

    /// <summary>還沒錄完的會議（不在垃圾桶裡的）：啟動時看錄音檔是不是已經搬到 audio/、只差寫進資料庫（M§20.6）</summary>
    public List<long> UnfinishedRecordings() => Read(db =>
        db.Query($"SELECT id FROM meetings WHERE {UnfinishedRecordingSql} AND deleted_at IS NULL").Select(r => r.Long("id")).ToList());

    /// <summary>錄音中途當掉、什麼都沒留下的會議（M§20.6）：這些會在啟動時永久刪除，所以每一樣內容都要確認是空的</summary>
    public List<long> EmptyRecordingMeetings() => Read(db => db.Query($"""
        SELECT id FROM meetings WHERE {UnfinishedRecordingSql} AND deleted_at IS NULL
            AND COALESCE(notes, '') = '' AND user_notes = ''
            AND NOT EXISTS (SELECT 1 FROM segments WHERE meeting_id = meetings.id)
            AND NOT EXISTS (SELECT 1 FROM bookmarks WHERE meeting_id = meetings.id)
            AND NOT EXISTS (SELECT 1 FROM documents WHERE meeting_id = meetings.id)
            AND NOT EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = meetings.id AND cloud_id IS NOT NULL)
        """).Select(r => r.Long("id")).ToList());

    /// <summary>永久刪除；參考文件的原始檔一起刪（M§39.1）</summary>
    public void DeleteMeeting(long id)
    {
        var files = Write(db =>
        {
            var files = db.Query("SELECT file FROM documents WHERE meeting_id = ?", id).Select(r => r.Str("file")).ToList();
            // 段落會跟著會議刪掉（ON DELETE CASCADE），所以先刪索引
            UnindexSegments(db, id);
            UnindexMeeting(db, id);
            db.Execute("DELETE FROM meetings WHERE id = ?", id);
            return files;
        });
        files.ForEach(RemoveDocumentFile);
    }

    /// <summary>
    /// 從 cut 秒分成兩場（R90、M§64）：開始時間 ≥ cut 的段落（正式、即時都算）、標記重點搬到新的一場，時間減 cut、seq 重新從 0 編；
    /// 校正建議、搜尋索引跟著段落。說話者兩邊各留有段落的；只在新的一場說話的人，聲紋改指新的一場。
    /// audioExtension：切好的錄音的副檔名（null 是沒有錄音）；跟原本那場的不同時（匯入的 mp3 切成 m4a，design-windows §11.23）
    /// 原本那場的錄音檔名一起改。回傳新的一場（錄音檔名已經給好，檔案由呼叫的人搬）
    /// </summary>
    public Meeting? SplitMeeting(long id, double cut, string title, string? audioExtension) => Write(db => SplitMeeting(db, id, cut, title, audioExtension));

    /// <summary>同上，在呼叫的人的交易裡（編輯會議套用時一起分，M§81.1）</summary>
    internal static Meeting? SplitMeeting(Db db, long id, double cut, string title, string? audioExtension)
    {
        if (FetchMeeting(db, id) is not { } original) return null;
        // 麥克風暫停的標示（M§90.2）：分成兩場後時間對不上，拿掉
        db.Execute("DELETE FROM mic_pauses WHERE meeting_id = ?", id);
        var meeting = original.Clone();
        meeting.Id = null;
        meeting.SharedId = null;   // 分出來的是自己做的，再匯入時「取代」不碰它（M§99.4）
        meeting.Title = title;
        meeting.AudioFile = "";
        meeting.Notes = null;
        meeting.NotesBy = null;
        meeting.NotesDraft = 0;
        meeting.UserNotes = "";
        meeting.SpeakerHintDismissed = false;
        // Swift 的 rounded() 是四捨五入
        var cutSeconds = (int)Math.Round(cut, MidpointRounding.AwayFromZero);
        meeting.DurationSeconds = original.DurationSeconds is int d ? Math.Max(0, d - cutSeconds) : null;
        var started = DateTimeOffset.TryParse(original.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : Clock.Source();
        meeting.CreatedAt = started.AddSeconds(cut).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        meeting.UpdatedAt = Clock.Now();
        var newId = InsertMeetingRow(db, meeting);
        meeting.Id = newId;
        if (audioExtension is not null)
        {
            meeting.AudioFile = $"{newId}.{audioExtension}";
            UpdateMeetingRow(db, meeting);
        }
        Index(db, newId, SearchKind.Title, meeting.DisplayTitle);

        var from = cut - EditPlan.CutTolerance;
        var moved = db.Query("SELECT id FROM segments WHERE meeting_id = ? AND start >= ? ORDER BY seq", id, from).Select(r => r.Long("id")).ToList();
        for (var seq = 0; seq < moved.Count; seq++)
            db.Execute("UPDATE segments SET meeting_id = ?, seq = ?, start = MAX(0, start - ?), end = MAX(0, end - ?) WHERE id = ?", newId, seq, cut, cut, moved[seq]);
        db.Execute("UPDATE corrections SET meeting_id = ? WHERE segment_id IN (SELECT id FROM segments WHERE meeting_id = ?)", newId, newId);
        db.Execute("UPDATE search SET meeting_id = ? WHERE rowid IN (SELECT id FROM segments WHERE meeting_id = ?)", newId, newId);
        db.Execute("UPDATE bookmarks SET meeting_id = ?, time = MAX(0, time - ?) WHERE meeting_id = ? AND time >= ?", newId, cut, id, from);

        bool Speaks(long meetingId, int idx) =>
            (long)db.Scalar("SELECT EXISTS (SELECT 1 FROM segments WHERE meeting_id = ? AND speaker = ?)", meetingId, idx)! != 0;
        foreach (var speaker in db.Query("SELECT * FROM speakers WHERE meeting_id = ?", id).Select(ToSpeaker).ToList())
        {
            if (!Speaks(id, speaker.Idx) && Speaks(newId, speaker.Idx))
                db.Execute("UPDATE voiceprints SET meeting_id = ? WHERE meeting_id = ? AND speaker_idx = ?", newId, id, speaker.Idx);
            speaker.MeetingId = newId;
            InsertSpeakerRow(db, speaker);
        }
        RemoveEmptySpeakers(db, id);
        RemoveEmptySpeakers(db, newId);

        original.DurationSeconds = cutSeconds;
        if (audioExtension is not null && original.AudioFile.Length > 0
            && !string.Equals(System.IO.Path.GetExtension(original.AudioFile).TrimStart('.'), audioExtension, StringComparison.OrdinalIgnoreCase))
            original.AudioFile = System.IO.Path.ChangeExtension(original.AudioFile, audioExtension);
        original.UpdatedAt = Clock.Now();
        UpdateMeetingRow(db, original);
        // 段落換了，說話者的復原對不上（M§24.2）
        db.Execute("DELETE FROM speaker_undo WHERE meeting_id = ?", id);
        return meeting;
    }

    /// <summary>這場會議有沒有排隊中或執行中的工作（任何種類，含壓縮、校正這些輔助工作；M§64）</summary>
    /// <summary>排隊中、進行中的依回答修正的 payload：前一批還在修正時可以接著送，每一批是一個工作（M§31.2、GitHub #41）</summary>
    public List<string> RevisingPayloads(long meetingId) => Read(db =>
        db.Query("SELECT payload FROM jobs WHERE meeting_id = ? AND kind = ? AND status IN ('queued', 'running') AND payload IS NOT NULL",
            meetingId, JobKind.Revise.Code()).Select(r => r.Str("payload")).ToList());

    /// <summary>這場會議有沒有排隊中或執行中的工作（任何種類）；except 的那一種不算（同 Mac 的 hasActiveJobs）</summary>
    public bool HasActiveJobs(long meetingId, JobKind? except = null) => Read(db =>
        (long)db.Scalar("SELECT COUNT(*) FROM jobs WHERE meeting_id = ? AND status IN ('queued', 'running') AND kind IS NOT ?",
            meetingId, except?.Code())! > 0);

    /// <summary>所有會議（含垃圾桶裡的）：公司規定的資料保留（R142.2）</summary>
    public List<Meeting> AllMeetingsIncludingTrash() => Read(db => db.Query("SELECT * FROM meetings").Select(ToMeeting).ToList());

    /// <summary>錄音檔刪掉之後：會議變成沒有錄音（同匯入純文字的會議，沒有播放器）</summary>
    /// <remarks>長度沒寫到的（以前復原的錄音、一直沒轉錄成功）補 0：不然看起來跟錄到一半的空會議一樣，下次啟動會整場刪掉（M§20.6）</remarks>
    public void ClearAudio(long id) => Write(db => db.Execute("UPDATE meetings SET audio_file = '', duration_seconds = COALESCE(duration_seconds, 0) WHERE id = ?", id));

    /// <summary>這場錄音使用者沒有動過（R184.4、M§153.4）：沒有筆記、重點、文件和截圖、提問，標題、與會者沒填，
    /// 資料夾、範本（template 是開始時給的）、會議語言、人數沒換過。同 Mac 的 isUntouchedRecording</summary>
    public bool IsUntouchedRecording(long id, string template) => Read(db => db.Scalar("""
        SELECT TRIM(user_notes) = '' AND title = '' AND participants = '' AND folder_decided = 0
           AND template_id = ? AND language_source <> 'manual' AND min_speakers IS NULL
           AND NOT EXISTS (SELECT 1 FROM bookmarks WHERE meeting_id = meetings.id)
           AND NOT EXISTS (SELECT 1 FROM documents WHERE meeting_id = meetings.id)
           AND NOT EXISTS (SELECT 1 FROM questions WHERE meeting_id = meetings.id)
        FROM meetings WHERE id = ?
        """, template, id) is 1L);

    /// <summary>移到垃圾桶或還原（R9.3）</summary>
    public void SetTrashed(long id, bool trashed) =>
        Write(db => db.Execute("UPDATE meetings SET deleted_at = ? WHERE id = ?", trashed ? Clock.Now() : null, id));

    public List<Meeting> ExpiredTrash(int days)
    {
        var cutoff = Clock.Source().AddDays(-days).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        return Read(db => db.Query("SELECT * FROM meetings WHERE deleted_at IS NOT NULL AND deleted_at < ?", cutoff).Select(ToMeeting).ToList());
    }

    /// <summary>只改一個欄位（範本、會議語言）：不要整列寫回，畫面上的 Meeting 可能是舊的</summary>
    public void SetTemplate(long id, string templateId) =>
        Write(db => db.Execute("UPDATE meetings SET template_id = ?, updated_at = ? WHERE id = ?", templateId, Clock.Now(), id));

    /// <summary>從網址匯入的來源（R156.8）：重新下載時網址改了</summary>
    public void SetSourceUrl(long id, string url) =>
        Write(db => db.Execute("UPDATE meetings SET source_url = ?, updated_at = ? WHERE id = ? AND source_url != ?", url, Clock.Now(), id, url));

    /// <summary>改會議語言，記下是誰定的（M§138.3）；detectedFrom 是整場確認語言換掉之前的語言（會議頁的「改回」），其他情況清掉</summary>
    public void SetLanguage(long id, MeetingLanguage language, LanguageSource source, MeetingLanguage? detectedFrom = null) =>
        Write(db => db.Execute("UPDATE meetings SET language = ?, language_source = ?, detected_from = ?, updated_at = ? WHERE id = ?",
            language.Code(), source.Code(), detectedFrom?.Code(), Clock.Now(), id));

    /// <summary>收掉「這場聽起來是…」的提示（M§138.3）</summary>
    public void ClearDetectedFrom(long id) => Write(db => db.Execute("UPDATE meetings SET detected_from = NULL WHERE id = ?", id));

    /// <summary>改標題、日期、與會者；null 是照舊。改過的標題鎖住，整理時不換；清空的交給整理時取名</summary>
    public void UpdateInfo(long id, string? title = null, string? date = null, string? participants = null) => Write(db =>
    {
        if (FetchMeeting(db, id) is not { } m) return;
        if (title is not null && m.Title != title) (m.Title, m.TitleLocked) = (title, title.Length > 0);
        m.MeetingDate = date ?? m.MeetingDate;
        m.Participants = participants ?? m.Participants;
        m.UpdatedAt = Clock.Now();
        UpdateMeetingRow(db, m);
        Index(db, id, SearchKind.Title, m.DisplayTitle);
    });

    public void SetAudioFile(long meetingId, string filename) =>
        Write(db => db.Execute("UPDATE meetings SET audio_file = ? WHERE id = ?", filename, meetingId));

    // MARK: 逐字稿

    /// <summary>寫入正式逐字稿：取代舊的正式版，並刪掉即時預覽（M§5.3）。voices：每位說話者的聲紋、說話秒數、收音</summary>
    public void SaveTranscript(long meetingId, IReadOnlyList<Segment> segments, int duration, int speakerCount,
                               IReadOnlyDictionary<int, SpeakerVoice>? voices = null, string? transcribedWith = null,
                               (MeetingLanguage Language, MeetingLanguage From)? detected = null) => Write(db =>
    {
        // 整場確認換的語言（M§138.3）跟逐字稿一起存，不會只存到一半；轉錄途中使用者自己選了語言就照他選的（R166.3）。
        // 要在說話者之前：預設名字照會議語言
        if (detected is { } d)
            db.Execute("UPDATE meetings SET language = ?, language_source = ?, detected_from = ? WHERE id = ? AND language_source IS NOT ?",
                d.Language.Code(), LanguageSource.Detected.Code(), d.From.Code(), meetingId, LanguageSource.Manual.Code());
        UnindexSegments(db, meetingId);
        db.Execute("DELETE FROM segments WHERE meeting_id = ?", meetingId);
        // 逐字稿換掉了，說話者的復原資料對不上（M§24.2）
        db.Execute("DELETE FROM speaker_undo WHERE meeting_id = ?", meetingId);
        foreach (var s in segments)
        {
            var copy = s.Clone();
            copy.MeetingId = meetingId;
            InsertSegmentRow(db, copy);
            IndexSegment(db, meetingId, copy.Id!.Value, copy.Text);
        }
        // 說話者：保留已改過的名字，新的編號補上預設名字（跟著會議語言）
        var language = FetchMeeting(db, meetingId)?.MeetingLanguage ?? MeetingLanguage.Zh;
        var existing = db.Query("SELECT * FROM speakers WHERE meeting_id = ?", meetingId).Select(ToSpeaker).ToList();
        var named = new Dictionary<int, SpeakerName>();
        foreach (var s in existing.Where(s => !SpeakerNames.IsDefault(s.Name))) named[s.Idx] = s;
        db.Execute("DELETE FROM speakers WHERE meeting_id = ?", meetingId);
        for (var idx = 1; idx <= speakerCount; idx++)
        {
            var speaker = new SpeakerName { MeetingId = meetingId, Idx = idx, Name = language.DefaultSpeaker(idx) };
            if (named.TryGetValue(idx, out var old))
            {
                speaker.Name = old.Name;
                speaker.NameSource = old.NameSource == "default" ? "manual" : old.NameSource;
                speaker.PersonId = old.PersonId;
                speaker.LearnVoice = old.LearnVoice;   // 「不要用這段聲音」跟著名字保留（M§104.1）
            }
            if (voices is not null && voices.TryGetValue(idx, out var voice))
            {
                speaker.Embedding = Voiceprint.Data(voice.Embedding);
                speaker.SpeechSeconds = voice.Seconds;
                speaker.AudioSource = voice.Source;
            }
            InsertSpeakerRow(db, speaker);
        }
        if (FetchMeeting(db, meetingId) is { } m)
        {
            m.DurationSeconds = duration;
            if (transcribedWith is not null) m.TranscribedWith = transcribedWith;
            m.UpdatedAt = Clock.Now();
            UpdateMeetingRow(db, m);
        }
    });

    /// <summary>錄音中的即時預覽段落（kind = live）</summary>
    public void AppendLiveSegment(long meetingId, double start, double end, string text) => Write(db =>
    {
        var seq = (long)db.Scalar("SELECT COALESCE(MAX(seq), -1) + 1 FROM segments WHERE meeting_id = ?", meetingId)!;
        InsertSegmentRow(db, new Segment { MeetingId = meetingId, Seq = (int)seq, Start = start, End = end, Text = text, Kind = "live" });
    });

    public void UpdateSegmentText(long id, string text) => Write(db =>
    {
        db.Execute("UPDATE segments SET text = ? WHERE id = ?", text, id);
        db.Execute("UPDATE search SET text = ? WHERE rowid = ?", text, id);
    });

    // MARK: 編輯中的草稿（M§21.15、R20.6）

    /// <summary>
    /// key：review:&lt;題目&gt;、review-skip:&lt;題目&gt;、speaker-review:…、segment:&lt;段落 id&gt;、note-item（紀錄的一條）、lost-note-item（那一條不在了）、
    /// ask（提問）。找和刪都照 key 的開頭，一種不能是另一種的開頭
    /// </summary>
    public Dictionary<string, string> Drafts(long meetingId) => Read(db =>
    {
        var result = new Dictionary<string, string>();
        foreach (var r in db.Query("SELECT key, text FROM drafts WHERE meeting_id = ?", meetingId)) result.TryAdd(r.Str("key"), r.Str("text"));
        return result;
    });

    public (string Key, string Text)? LatestDraft(long meetingId, string prefix) => Read(db =>
        db.QueryOne("SELECT key, text FROM drafts WHERE meeting_id = ? AND substr(key, 1, ?) = ? ORDER BY updated_at DESC LIMIT 1",
            meetingId, SqliteLength(prefix), prefix) is { } r ? (r.Str("key"), r.Str("text")) : ((string, string)?)null);

    /// <summary>每一場的這種草稿，最近改過的在前面</summary>
    public List<(long MeetingId, string Text)> Drafts(string key) => Read(db =>
        db.Query("SELECT meeting_id, text FROM drafts WHERE key = ? ORDER BY updated_at DESC", key).Select(r => (r.Long("meeting_id"), r.Str("text"))).ToList());

    /// <summary>存草稿；text 是空的就刪掉</summary>
    public void SetDraft(long meetingId, string key, string text) => Write(db =>
    {
        if (text.Length == 0) db.Execute("DELETE FROM drafts WHERE meeting_id = ? AND key = ?", meetingId, key);
        else db.Execute("""
            INSERT INTO drafts (meeting_id, key, text, updated_at) VALUES (?, ?, ?, ?)
            ON CONFLICT (meeting_id, key) DO UPDATE SET text = excluded.text, updated_at = excluded.updated_at
            """, meetingId, key, text, Clock.Now());
    });

    public void DeleteDrafts(long meetingId, string prefix) =>
        Write(db => db.Execute("DELETE FROM drafts WHERE meeting_id = ? AND substr(key, 1, ?) = ?", meetingId, SqliteLength(prefix), prefix));

    /// <summary>SQLite 的 substr 用字元（Unicode 碼位）算；Mac 傳的是 Swift 的 count（字形叢集），一般的前綴（ASCII）兩者相同</summary>
    static int SqliteLength(string s) => s.EnumerateRunes().Count();

    // MARK: 逐字稿校正（M§17.4）

    public List<Correction> Corrections(long meetingId) =>
        Read(db => db.Query("SELECT * FROM corrections WHERE meeting_id = ? ORDER BY id", meetingId).Select(ToCorrection).ToList());

    /// <summary>存一次校正的結果：之前還沒處理的建議換成這次的，已接受、已拒絕的保留。
    /// 檢查的時候使用者刪掉的句子跳過（不然外鍵失敗，一則都存不進去）；回傳存了幾則</summary>
    public int SaveCorrections(long meetingId, IReadOnlyList<Correction> items) => Write(db =>
    {
        db.Execute("DELETE FROM corrections WHERE meeting_id = ? AND status = 'pending'", meetingId);
        var segments = db.Query("SELECT id FROM segments WHERE meeting_id = ?", meetingId).Select(r => r.Long("id")).ToHashSet();
        var kept = items.Where(c => segments.Contains(c.SegmentId)).ToList();
        foreach (var c in kept)
        {
            db.Execute("INSERT INTO corrections (meeting_id, segment_id, original, suggestion, reason, status, created_at) VALUES (?, ?, ?, ?, ?, ?, ?)",
                c.MeetingId, c.SegmentId, c.Original, c.Suggestion, c.Reason, c.Status, c.CreatedAt);
            c.Id = db.LastInsertRowId;
        }
        return kept.Count;
    });

    /// <summary>接受：改段落文字（含搜尋索引）。段落之後被改過、找不到原文時回傳 false</summary>
    public bool AcceptCorrection(long id) => Write(db => Accept(db, id));

    /// <summary>一次接受多則：同一個交易；回傳沒套用的數量</summary>
    public int AcceptCorrections(IReadOnlyList<long> ids) => Write(db => ids.Count(id => !Accept(db, id)));

    static bool Accept(Db db, long id)
    {
        if (db.QueryOne("SELECT * FROM corrections WHERE id = ?", id) is not { } r) return false;
        var c = ToCorrection(r);
        if (c.Status != "pending" || db.QueryOne("SELECT * FROM segments WHERE id = ?", c.SegmentId) is not { } sr) return false;
        var segment = ToSegment(sr);
        if (TranscriptCorrection.Apply(c.Original, c.Suggestion, segment.Text) is not { } text) return false;
        db.Execute("UPDATE segments SET text = ? WHERE id = ?", text, segment.Id);
        db.Execute("UPDATE search SET text = ? WHERE rowid = ?", text, segment.Id);
        db.Execute("UPDATE corrections SET status = 'accepted' WHERE id = ?", id);
        return true;
    }

    /// <summary>還原已接受的建議：改回原文，回到待確認</summary>
    public bool RevertCorrection(long id) => Write(db =>
    {
        if (db.QueryOne("SELECT * FROM corrections WHERE id = ?", id) is not { } r) return false;
        var c = ToCorrection(r);
        if (c.Status != "accepted" || db.QueryOne("SELECT * FROM segments WHERE id = ?", c.SegmentId) is not { } sr) return false;
        var segment = ToSegment(sr);
        if (TranscriptCorrection.Revert(c.Original, c.Suggestion, segment.Text) is not { } text) return false;
        db.Execute("UPDATE segments SET text = ? WHERE id = ?", text, segment.Id);
        db.Execute("UPDATE search SET text = ? WHERE rowid = ?", text, segment.Id);
        db.Execute("UPDATE corrections SET status = 'pending' WHERE id = ?", id);
        return true;
    });

    public void RejectCorrections(IReadOnlyList<long> ids) => Write(db =>
    {
        foreach (var id in ids) db.Execute("UPDATE corrections SET status = 'rejected' WHERE id = ? AND status = 'pending'", id);
    });

    public List<SpeakerName> Speakers(long meetingId) =>
        Read(db => db.Query("SELECT * FROM speakers WHERE meeting_id = ? ORDER BY idx", meetingId).Select(ToSpeaker).ToList());

    /// <summary>只改名字和名字的來源，不動聲紋等其他欄位（M§21.1）</summary>
    public void RenameSpeaker(long meetingId, int idx, string name) => Write(db =>
    {
        db.Execute("""
            INSERT INTO speakers (meeting_id, idx, name, name_source) VALUES (?, ?, ?, ?)
            ON CONFLICT (meeting_id, idx) DO UPDATE SET name = excluded.name, name_source = excluded.name_source
            """, meetingId, idx, name, SpeakerNames.IsDefault(name) ? "default" : "manual");
        // 改名之後不能再復原合併、改句子（M§24.4）
        db.Execute("DELETE FROM speaker_undo WHERE meeting_id = ?", meetingId);
    });

    // MARK: 重點與筆記

    public List<Bookmark> Bookmarks(long meetingId) =>
        Read(db => db.Query("SELECT * FROM bookmarks WHERE meeting_id = ? ORDER BY time", meetingId).Select(ToBookmark).ToList());

    /// <summary>一個重點標記（重新命名的對話框讀目前的名字，R102）</summary>
    public Bookmark? Bookmark(long id) => Read(db => db.QueryOne("SELECT * FROM bookmarks WHERE id = ?", id) is { } r ? ToBookmark(r) : null);

    public void AddBookmark(long meetingId, double time, string label = "") =>
        Write(db => db.Execute("INSERT INTO bookmarks (meeting_id, time, label) VALUES (?, ?, ?)", meetingId, time, label));

    public void DeleteBookmark(long id) => Write(db => db.Execute("DELETE FROM bookmarks WHERE id = ?", id));

    /// <summary>重新命名一個重點標記（R100、M§74）</summary>
    public void RenameBookmark(long id, string label) => Write(db => db.Execute("UPDATE bookmarks SET label = ? WHERE id = ?", label, id));

    // MARK: 麥克風暫停的時段（R116.7、M§90.2）

    /// <summary>這場麥克風暫停的時段：整場換掉（同 Mac 的 setMicPauses）</summary>
    public void SetMicPauses(long meetingId, IEnumerable<MicPause> pauses) => Write(db =>
    {
        db.Execute("DELETE FROM mic_pauses WHERE meeting_id = ?", meetingId);
        foreach (var pause in pauses)
            db.Execute("INSERT INTO mic_pauses (meeting_id, start, end) VALUES (?, ?, ?)", meetingId, pause.Start, pause.End ?? pause.Start);
    });

    public List<MicPause> MicPauses(long meetingId) =>
        Read(db => db.Query("SELECT start, end FROM mic_pauses WHERE meeting_id = ? ORDER BY start", meetingId)
            .Select(r => new MicPause(r.Double("start"), r.Double("end"))).ToList());

    public void UpdateUserNotes(long meetingId, string text) => Write(db =>
    {
        db.Execute("UPDATE meetings SET user_notes = ?, updated_at = ? WHERE id = ?", text, Clock.Now(), meetingId);
        Index(db, meetingId, SearchKind.UserNotes, text);
    });

    // MARK: 會議紀錄

    /// <summary>寫入新的會議紀錄，舊的那一版存進 notes_versions（R6.7）。回傳是否取代了使用者改過的草稿（M§21.3）</summary>
    /// <remarks>template：整理、草稿用的範本（M§89），記在會議上；舊的那一版帶著它原本的範本存進版本紀錄</remarks>
    public bool SaveNotes(long meetingId, MeetingNotes notes, string? by, string reason, NotesSource source = NotesSource.Edit, string? template = null) =>
        Write(db => SaveNotes(db, meetingId, notes, by, reason, source, template));

    internal static bool SaveNotes(Db db, long meetingId, MeetingNotes notes, string? by, string reason, NotesSource source = NotesSource.Edit,
                                   string? template = null)
    {
        if (FetchMeeting(db, meetingId) is not { } m) return false;
        var wasDraft = m.NotesDraft;
        var keepVersion = true;
        var versionReason = reason;
        switch (source)
        {
            case NotesSource.Edit: if (wasDraft != 0) m.NotesDraft = 2; break;
            case NotesSource.Draft:
                keepVersion = false;
                m.NotesDraft = 1;
                break;
            case NotesSource.Generated:
                if (wasDraft == 1) keepVersion = false;
                if (wasDraft == 2) versionReason = L.T("草稿（改過）");
                m.NotesDraft = 0;
                break;
            case NotesSource.Revised: if (wasDraft != 0) m.NotesDraft = 2; break;
        }
        if (keepVersion && m.Notes is { } old)
            db.Execute("INSERT INTO notes_versions (meeting_id, notes, reason, created_at, template_id) VALUES (?, ?, ?, ?, ?)",
                meetingId, old, versionReason, Clock.Now(), m.NotesTemplate);
        if (source is NotesSource.Generated or NotesSource.Draft) m.NotesTemplate = template;
        m.Notes = notes.JsonString();
        if (by is not null) m.NotesBy = by;
        m.AdoptTitle(notes.Title);
        m.UpdatedAt = Clock.Now();
        UpdateMeetingRow(db, m);
        Index(db, meetingId, SearchKind.Notes, notes.PlainText);
        Index(db, meetingId, SearchKind.Title, m.DisplayTitle);
        return source == NotesSource.Generated && wasDraft == 2;
    }

    /// <summary>復原上一版：成功回傳 true</summary>
    public bool UndoNotes(long meetingId) => Write(db => UndoNotes(db, meetingId));

    /// <summary>
    /// 版本紀錄（R115、M§89）：目前的在最前面，再來由新到舊。notes_versions 的一列是「被換掉的那一版」，reason、created_at 是換掉它的那次存檔，
    /// 所以每一版怎麼來的、什麼時候，看比它舊的那一列；最舊的一版不知道（null）
    /// </summary>
    public List<NotesHistoryEntry> NotesHistory(long meetingId) => Read(db =>
    {
        if (FetchMeeting(db, meetingId) is not { DecodedNotes: { } current } meeting) return [];
        var rows = db.Query("SELECT * FROM notes_versions WHERE meeting_id = ? ORDER BY id", meetingId).Select(ToVersion).ToList();
        var entries = new List<NotesHistoryEntry>();
        for (var k = 0; k < rows.Count; k++)
            if (MeetingNotes.Decode(rows[k].Notes) is { } notes)
                entries.Add(new(rows[k].Id, notes, rows[k].TemplateId, k > 0 ? rows[k - 1].Reason : null, k > 0 ? rows[k - 1].CreatedAt : null));
        entries.Add(new(null, current, meeting.NotesTemplate, rows.Count > 0 ? rows[^1].Reason : null, rows.Count > 0 ? rows[^1].CreatedAt : null));
        entries.Reverse();
        return entries;
    });

    /// <summary>
    /// 改用以前的某一版（R115.3）：目前的存成一版（原因「改用以前的版本」），那一版變成目前的紀錄（不刪，可以再換回來）；
    /// 會議的範本換成那一版的範本（範本還在的話）。回傳是否換了
    /// </summary>
    public bool UseNotesVersion(long meetingId, long versionId) => Write(db =>
    {
        if (db.QueryOne("SELECT * FROM notes_versions WHERE id = ?", versionId) is not { } vr || FetchMeeting(db, meetingId) is not { } m) return false;
        var version = ToVersion(vr);
        if (version.MeetingId != meetingId) return false;
        if (m.Notes is { } old)
            db.Execute("INSERT INTO notes_versions (meeting_id, notes, reason, created_at, template_id) VALUES (?, ?, ?, ?, ?)",
                meetingId, old, L.T("改用以前的版本"), Clock.Now(), m.NotesTemplate);
        m.Notes = version.Notes;
        m.NotesTemplate = version.TemplateId;
        m.NotesDraft = DraftAfterRestoring(db, m);
        if (version.TemplateId is { } template && db.QueryOne("SELECT id FROM templates WHERE id = ?", template) is not null) m.TemplateId = template;
        m.AdoptTitle(m.DecodedNotes?.Title);
        m.UpdatedAt = Clock.Now();
        UpdateMeetingRow(db, m);
        Index(db, meetingId, SearchKind.Notes, m.DecodedNotes?.PlainText ?? "");
        Index(db, meetingId, SearchKind.Title, m.DisplayTitle);
        return true;
    });

    /// <summary>已經問過的待確認題目（M§88）：版本紀錄（舊到新）和目前紀錄的題目，去掉前後空白、去重複，最多最近的 60 題</summary>
    public List<string> AskedReviewQuestions(long meetingId) => Read(db =>
    {
        var all = db.Query("SELECT notes FROM notes_versions WHERE meeting_id = ? ORDER BY id", meetingId).Select(r => MeetingNotes.Decode(r.Str("notes"))).ToList();
        all.Add(FetchMeeting(db, meetingId)?.DecodedNotes);
        var seen = new HashSet<string>();
        var asked = new List<string>();
        foreach (var notes in all.OfType<MeetingNotes>())
            foreach (var item in notes.ReviewItems)
            {
                var question = item.Question.Trim();
                if (question.Length > 0 && seen.Add(MeetingNotes.QuestionKey(question))) asked.Add(question);
            }
        return asked.Count > 60 ? asked[^60..] : asked;
    });

    /// <summary>
    /// 換成之前的某一版以後還算不算草稿：還沒有正式逐字稿時，之前的那一版也是用即時逐字稿整理的，照舊算（改過的）草稿，
    /// 不然轉錄失敗時會當成已經有正式的紀錄（M§21.3，同 Mac）；其他的不再當草稿
    /// </summary>
    static int DraftAfterRestoring(Db db, Meeting m) => m.NotesDraft != 0 && !HasTranscript(db, m.Id!.Value) ? 2 : 0;

    internal static bool UndoNotes(Db db, long meetingId)
    {
        if (db.QueryOne("SELECT * FROM notes_versions WHERE meeting_id = ? ORDER BY id DESC LIMIT 1", meetingId) is not { } vr
            || FetchMeeting(db, meetingId) is not { } m) return false;
        var version = ToVersion(vr);
        m.Notes = version.Notes;
        m.NotesTemplate = version.TemplateId;
        m.NotesDraft = DraftAfterRestoring(db, m);
        m.AdoptTitle(m.DecodedNotes?.Title);
        m.UpdatedAt = Clock.Now();
        UpdateMeetingRow(db, m);
        db.Execute("DELETE FROM notes_versions WHERE id = ?", version.Id);
        Index(db, meetingId, SearchKind.Notes, m.DecodedNotes?.PlainText ?? "");
        Index(db, meetingId, SearchKind.Title, m.DisplayTitle);
        return true;
    }

    /// <summary>全文取代：逐字稿＋會議紀錄</summary>
    public ReplaceResult Replace(long meetingId, string find, string replacement) => Write(db =>
    {
        var changed = 0;
        foreach (var s in db.Query("SELECT * FROM segments WHERE meeting_id = ? ORDER BY rowid", meetingId).Select(ToSegment))
        {
            if (find.Length == 0 || !s.Text.Contains(find, StringComparison.Ordinal)) continue;
            s.Text = s.Text.Replace(find, replacement, StringComparison.Ordinal);
            db.Execute("UPDATE segments SET text = ? WHERE id = ?", s.Text, s.Id);
            db.Execute("UPDATE search SET text = ? WHERE rowid = ?", s.Text, s.Id);
            changed++;
        }
        var notesChanged = false;
        if (FetchMeeting(db, meetingId)?.DecodedNotes is { } notes)
        {
            var updated = notes.Replacing(find, replacement);
            if (!updated.SameAs(notes))
            {
                SaveNotes(db, meetingId, updated, null, L.F("取代「%@」→「%@」", find, replacement));
                notesChanged = true;
            }
        }
        return new ReplaceResult(changed, notesChanged);
    });

    /// <summary>
    /// 用詞修正按之前就知道會改到哪裡（R160.11、M§135.4）：規則同 Replace（這場所有段落、區分大小寫；會議紀錄換掉後有沒有變），不寫入。
    /// 回傳會改到幾段逐字稿、會議紀錄會不會變
    /// </summary>
    public ReplaceResult CountOccurrences(long meetingId, string find) => find.Length == 0 ? new ReplaceResult(0, false) : Read(db =>
    {
        var segments = db.Query("SELECT text FROM segments WHERE meeting_id = ?", meetingId).Count(r => r.Str("text").Contains(find, StringComparison.Ordinal));
        // 換成一定不一樣的字：Replacing 有比對到就會變
        var notes = FetchMeeting(db, meetingId)?.DecodedNotes is { } decoded && !decoded.Replacing(find, find + "\u0001").SameAs(decoded);
        return new ReplaceResult(segments, notes);
    });

    /// <summary>這場逐字稿每一段的字（「一起改逐字稿」的候選在記憶體裡數，規則同 CountOccurrences 的段數，R163）</summary>
    public List<string> SegmentTexts(long meetingId) => Read(db => db.Query("SELECT text FROM segments WHERE meeting_id = ?", meetingId).Select(r => r.Str("text")).ToList());

    /// <summary>只略過、不需要 LLM 的待確認題目：直接從會議紀錄移除</summary>
    public void DismissReviewItems(long meetingId, IReadOnlySet<int> indexes) => ResolveReviewItems(meetingId, new HashSet<int>(), indexes);

    /// <summary>確認（是非題回答「是」）和略過的題目直接從紀錄移除（R41.4、M§31.3），留一個版本；兩種都沒有就不動</summary>
    public void ResolveReviewItems(long meetingId, IReadOnlySet<int> confirmed, IReadOnlySet<int> dismissed)
    {
        var indexes = confirmed.Union(dismissed).ToHashSet();
        if (indexes.Count == 0) return;
        var reason = dismissed.Count == 0 ? L.T("確認待確認") : confirmed.Count == 0 ? L.T("略過待確認") : L.T("確認、略過待確認");
        Write(db =>
        {
            if (FetchMeeting(db, meetingId)?.DecodedNotes is not { } notes) return;
            var kept = notes.ReviewItems.Where((_, i) => !indexes.Contains(i)).ToList();
            SaveNotes(db, meetingId, notes with { ReviewItems = kept }, null, reason);
        });
    }
}
