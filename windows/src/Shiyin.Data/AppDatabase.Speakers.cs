using System.Text.Json;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Text;
using Shiyin.Transcribe;

namespace Shiyin.Data;

/// <summary>設定頁的認識的人：幾份聲紋、最近出現在哪場會議</summary>
/// <summary>EnrolledAt：錄過「我的聲音」的人（M§56.1）錄的時間</summary>
public sealed record PersonSummary(long Id, string Name, int VoiceprintCount, string? LastMeetingTitle, string? LastMeetingDate, string? EnrolledAt = null);

/// <summary>一組問答（M§21.8）：meeting_id 是 NULL 時是問所有會議</summary>
public sealed class QuestionRecord
{
    public long? Id { get; set; }
    public long? MeetingId { get; set; }
    public string Scope { get; set; } = "";
    public string Question { get; set; } = "";
    /// <summary>AskPrompt.Answer 的 JSON</summary>
    public string Answer { get; set; } = "";
    public string Provider { get; set; } = "";
    public string CreatedAt { get; set; } = Clock.Now();
    public AskPrompt.Answer? Decoded => AskPrompt.Answer.Decode(Answer);
    /// <summary>錄音中問的（M§129.2：scope 是 live，用即時逐字稿回答）</summary>
    public bool IsLive => Scope == AskPrompt.LiveScope;
}

public sealed partial class AppDatabase
{
    /// <summary>說話少於這個秒數不比對、不學：太短的聲紋不準</summary>
    public static double VoiceprintMinimumSeconds { get; set; } = 8.0;
    /// <summary>相似度門檻（cosine）。Mac 是 0.65；Windows 的聲紋模型（3D-Speaker）不同：AMI 9 場陌生人最高 0.535、
    /// 同一人最低 0.632，取 0.6（design-windows §9、D58）。到這裡算候選，沒到直接帶入的門檻就在待確認問（R33）</summary>
    public static double VoiceprintThreshold { get; set; } = 0.6;
    /// <summary>直接帶入：很像，而且比第二像的人高出一截（M§21.4、D91）。Mac 是 0.88、0.15；Windows 的模型分數比較低，
    /// AMI 同一人 0.61～0.92，取 0.78：第一次 17 位直接帶入 10、問 7，聲紋存多了直接帶入 16、問 1（design-windows §9）</summary>
    public static double VoiceprintAutoThreshold { get; set; } = 0.78;
    public static double VoiceprintAutoMargin { get; set; } = 0.15;
    /// <summary>同一個人的聲紋最多留幾份，超過刪最舊的</summary>
    public const int VoiceprintsPerPerson = 30;

    /// <summary>轉錄完：還是預設名稱的說話者跟認識的人比對。很有把握的自動帶入名字，夠像但沒把握的存成說話者的建議，
    /// 在待確認問（R33、M§21.4）。一個人在一場會議只對到一位說話者，依相似度由高到低分配。回傳帶入了幾位</summary>
    public int MatchVoiceprints(long meetingId) => Write(db =>
    {
        var speakers = db.Query("SELECT * FROM speakers WHERE meeting_id = ?", meetingId).Select(ToSpeaker)
            .Where(s => s.NameSource == "default" && s.Embedding is not null && s.SpeechSeconds >= VoiceprintMinimumSeconds).ToList();
        if (speakers.Count == 0) return 0;
        var library = Library(db);
        if (library.Count == 0) return 0;
        var candidates = new List<(double Score, int Idx, long Person)>();
        var scores = new Dictionary<int, Dictionary<long, double>>();
        foreach (var speaker in speakers)
        {
            var vector = Voiceprint.Vector(speaker.Embedding!);
            scores[speaker.Idx] = [];
            foreach (var (person, prints) in library)
            {
                var score = prints.Select(p => Voiceprint.Similarity(vector, p)).DefaultIfEmpty(0).Max();
                scores[speaker.Idx][person] = score;
                if (score >= VoiceprintThreshold) candidates.Add((score, speaker.Idx, person));
            }
        }
        var language = FetchMeeting(db, meetingId)?.MeetingLanguage ?? MeetingLanguage.Zh;
        var usedSpeakers = new HashSet<int>();
        var usedPeople = db.Query("SELECT person_id FROM speakers WHERE meeting_id = ? AND person_id IS NOT NULL", meetingId)
            .Select(r => r.Long("person_id")).ToHashSet();
        var matched = 0;
        foreach (var c in candidates.OrderByDescending(c => c.Score).ThenBy(c => c.Idx).ThenBy(c => c.Person))
        {
            if (usedSpeakers.Contains(c.Idx) || usedPeople.Contains(c.Person)) continue;
            if (db.Scalar("SELECT name FROM people WHERE id = ?", c.Person) is not string name) continue;
            usedSpeakers.Add(c.Idx);
            usedPeople.Add(c.Person);
            var second = scores[c.Idx].Where(p => p.Key != c.Person).Select(p => p.Value).DefaultIfEmpty(0).Max();
            if (c.Score >= VoiceprintAutoThreshold && c.Score - second >= VoiceprintAutoMargin)
            {
                db.Execute("UPDATE speakers SET name = ?, name_source = 'voiceprint', person_id = ? WHERE meeting_id = ? AND idx = ?", name, c.Person, meetingId, c.Idx);
                matched++;
            }
            else
            {
                // 沒把握：不帶入，存成建議，在待確認問「說話者 N 是 X 嗎？」（M§27）
                var reason = language.Format("聲音跟之前的%@很像", "Sounds like %@ from earlier meetings", "以前の%@の声に似ています", name);  // l10n-skip：會議語言的原因
                db.Execute("""
                    UPDATE speakers SET suggested_name = ?, suggestion_reason = ?, suggestion_time = NULL
                    WHERE meeting_id = ? AND idx = ? AND name_source = 'default'
                    """, name, reason, meetingId, c.Idx);
            }
        }
        return matched;
    });

    /// <summary>每位說話者最像的幾位認識的人（不含目前的名字），由高到低：「是別人」的選單、待確認的「不是」用（R33）</summary>
    public Dictionary<int, List<string>> VoiceprintCandidates(long meetingId, int limit = 3) => Read(db =>
    {
        var result = new Dictionary<int, List<string>>();
        var speakers = db.Query("SELECT * FROM speakers WHERE meeting_id = ?", meetingId).Select(ToSpeaker)
            .Where(s => s.Embedding is not null && s.SpeechSeconds >= VoiceprintMinimumSeconds).ToList();
        if (speakers.Count == 0) return result;
        var library = Library(db);
        if (library.Count == 0) return result;
        var names = db.Query("SELECT id, name FROM people").ToDictionary(r => r.Long("id"), r => r.Str("name"));
        foreach (var speaker in speakers)
        {
            var vector = Voiceprint.Vector(speaker.Embedding!);
            result[speaker.Idx] = library
                .Where(p => names.ContainsKey(p.Key) && !string.Equals(names[p.Key], speaker.Name, StringComparison.OrdinalIgnoreCase))
                .Select(p => (Name: names[p.Key], Score: p.Value.Select(e => Voiceprint.Similarity(vector, e)).DefaultIfEmpty(0).Max()))
                .OrderByDescending(p => p.Score).Take(limit).Select(p => p.Name).ToList();
        }
        return result;
    });

    static Dictionary<long, List<float[]>> Library(Db db)
    {
        var result = new Dictionary<long, List<float[]>>();
        foreach (var r in db.Query("SELECT person_id, embedding FROM voiceprints ORDER BY id"))
        {
            var id = r.Long("person_id");
            if (!result.TryGetValue(id, out var list)) result[id] = list = [];
            list.Add(Voiceprint.Vector(r.Blob("embedding") ?? []));
        }
        return result;
    }

    /// <summary>說話者被取名之後：連到同名的人（沒有就建立），把這場會議的聲紋存起來（M§21.4）。
    /// 名字是預設的「說話者 N」時，取消連結、刪掉這場會議這位說話者存過的聲紋。
    /// learn 是 false（R130.2、M§104.2）：照樣連到那個人，但不存聲紋、記成不學</summary>
    public void LearnVoiceprint(long meetingId, int idx, string name, string source = "manual", bool learn = true) => Write(db =>
    {
        db.Execute("DELETE FROM voiceprints WHERE meeting_id = ? AND speaker_idx = ?", meetingId, idx);
        if (SpeakerNames.IsDefault(name))
        {
            db.Execute("UPDATE speakers SET person_id = NULL WHERE meeting_id = ? AND idx = ?", meetingId, idx);
            DeleteOrphanPeople(db);
            return;
        }
        var personId = db.Scalar("SELECT id FROM people WHERE name = ? COLLATE NOCASE", name) as long?;
        if (personId is null)
        {
            db.Execute("INSERT INTO people (name, created_at) VALUES (?, ?)", name, Clock.Now());
            personId = db.LastInsertRowId;
        }
        db.Execute("UPDATE speakers SET person_id = ?, name_source = ?, learn_voice = ? WHERE meeting_id = ? AND idx = ?", personId, source, learn, meetingId, idx);
        if (learn) StoreVoiceprint(db, meetingId, idx, personId.Value);
    });

    /// <summary>人物頁的「用這場的聲音認他」「不要用這場的聲音認他」（M§104.2、R130.4）：這場連到這個人的說話者（通常一位）</summary>
    public void SetMeetingVoice(long personId, long meetingId, bool on) => Write(db =>
    {
        var idxs = db.Query("SELECT idx FROM speakers WHERE meeting_id = ? AND person_id = ?", meetingId, personId).Select(r => r.Int("idx")).ToList();
        foreach (var idx in idxs)
        {
            db.Execute("DELETE FROM voiceprints WHERE meeting_id = ? AND speaker_idx = ?", meetingId, idx);
            db.Execute("UPDATE speakers SET learn_voice = ? WHERE meeting_id = ? AND idx = ?", on, meetingId, idx);
            if (on) StoreVoiceprint(db, meetingId, idx, personId);
        }
    });

    /// <summary>把這場這位說話者的聲紋存給這個人：說話夠長、有聲紋才存；跟他已有的某份幾乎一樣就不重複存；每人最多 30 份（M§21.4）</summary>
    static void StoreVoiceprint(Db db, long meetingId, int idx, long personId)
    {
        if (db.QueryOne("SELECT * FROM speakers WHERE meeting_id = ? AND idx = ?", meetingId, idx) is not { } sr) return;
        var speaker = ToSpeaker(sr);
        if (speaker.Embedding is not { } embedding || speaker.SpeechSeconds < VoiceprintMinimumSeconds) return;
        var vector = Voiceprint.Vector(embedding);
        var existing = db.Query("SELECT embedding FROM voiceprints WHERE person_id = ?", personId).Select(r => Voiceprint.Vector(r.Blob("embedding") ?? []));
        // 跟已有的某份幾乎一樣就不重複存
        if (existing.Any(e => Voiceprint.Similarity(vector, e) > 0.95)) return;
        db.Execute("INSERT INTO voiceprints (person_id, embedding, audio_source, meeting_id, speaker_idx, created_at) VALUES (?, ?, ?, ?, ?, ?)",
            personId, embedding, speaker.AudioSource, meetingId, idx, Clock.Now());
        // 錄的「我的聲音」不算在上限裡、不刪（M§56.1）
        db.Execute("""
            DELETE FROM voiceprints WHERE person_id = ? AND audio_source <> 'enroll' AND id NOT IN
              (SELECT id FROM voiceprints WHERE person_id = ? AND audio_source <> 'enroll' ORDER BY id DESC LIMIT ?)
            """, personId, personId, VoiceprintsPerPerson);
    }

    /// <summary>錄好的聲紋存成「我」的一份 enroll 聲紋（M§56.1、R80）：先刪掉現有的那份（整個資料庫最多一份），照名字找人、沒有就建立。
    /// 之前的「我」換了名字、又沒有其他聲紋和會議用到時刪掉。回傳「我」的 id</summary>
    public long EnrollVoiceprint(string name, float[] embedding) => Write(db =>
    {
        var trimmed = name.Trim();
        db.Execute("DELETE FROM voiceprints WHERE audio_source = 'enroll'");
        var personId = db.Scalar("SELECT id FROM people WHERE name = ? COLLATE NOCASE", trimmed) as long?;
        if (personId is null)
        {
            db.Execute("INSERT INTO people (name, created_at) VALUES (?, ?)", trimmed, Clock.Now());
            personId = db.LastInsertRowId;
        }
        db.Execute("INSERT INTO voiceprints (person_id, embedding, audio_source, meeting_id, speaker_idx, created_at) VALUES (?, ?, 'enroll', NULL, NULL, ?)",
            personId, Voiceprint.Data(embedding), Clock.Now());
        DeleteOrphanPeople(db);
        return personId.Value;
    });

    /// <summary>刪掉「我的聲音」那份聲紋（R80.4）</summary>
    public void DeleteEnrollment() => Write(db =>
    {
        db.Execute("DELETE FROM voiceprints WHERE audio_source = 'enroll'");
        DeleteOrphanPeople(db);
    });

    /// <summary>「我」：有 enroll 聲紋的那個人</summary>
    public (long PersonId, string Name, string CreatedAt)? Enrollment() => Read(db =>
        db.QueryOne("""
            SELECT p.id, p.name, v.created_at FROM voiceprints v JOIN people p ON p.id = v.person_id
            WHERE v.audio_source = 'enroll' LIMIT 1
            """) is { } r ? (r.Long("id"), r.Str("name"), r.Str("created_at")) : ((long, string, string)?)null);

    /// <summary>這場會議說話者辨識至少分出幾個人（M§23.2），null 自動判斷</summary>
    public void SetMinSpeakers(long meetingId, int? minSpeakers) =>
        Write(db => db.Execute("UPDATE meetings SET min_speakers = ? WHERE id = ?", minSpeakers, meetingId));

    /// <summary>重新辨識說話者（M§23.3）：段落換成新的說話者；刪掉這場存過的聲紋；重建說話者，inherited 的沿用名字</summary>
    public void ReassignSpeakers(long meetingId, IReadOnlyList<(long Id, int? Speaker)> segmentSpeakers, IReadOnlyDictionary<int, SpeakerVoice> voices,
                                 IReadOnlyDictionary<int, SpeakerRules.Inherited> inherited) => Write(db =>
    {
        foreach (var (id, speaker) in segmentSpeakers) db.Execute("UPDATE segments SET speaker = ? WHERE id = ?", speaker, id);
        db.Execute("DELETE FROM voiceprints WHERE meeting_id = ?", meetingId);
        var language = FetchMeeting(db, meetingId)?.MeetingLanguage ?? MeetingLanguage.Zh;
        db.Execute("DELETE FROM speakers WHERE meeting_id = ?", meetingId);
        var count = segmentSpeakers.Select(s => s.Speaker ?? 0).DefaultIfEmpty(0).Max();
        for (var idx = 1; idx <= count; idx++)
        {
            var speaker = new SpeakerName { MeetingId = meetingId, Idx = idx, Name = language.DefaultSpeaker(idx) };
            if (inherited.TryGetValue(idx, out var old))
            {
                speaker.Name = old.Name;
                speaker.NameSource = old.Source;
                speaker.PersonId = old.PersonId;
            }
            if (voices.TryGetValue(idx, out var voice))
            {
                speaker.Embedding = Voiceprint.Data(voice.Embedding);
                speaker.SpeechSeconds = voice.Seconds;
                speaker.AudioSource = voice.Source;
            }
            InsertSpeakerRow(db, speaker);
        }
        DeleteOrphanPeople(db);
        db.Execute("DELETE FROM speaker_undo WHERE meeting_id = ?", meetingId);
        db.Execute("UPDATE meetings SET updated_at = ? WHERE id = ?", Clock.Now(), meetingId);
    });

    /// <summary>「不是他」：自動帶入的名字不對，回到預設名稱；之後重新比對也不再帶入這位</summary>
    public void RejectVoiceprintMatch(long meetingId, int idx, string defaultName) => Write(db =>
    {
        db.Execute("UPDATE speakers SET name = ?, name_source = 'manual', person_id = NULL WHERE meeting_id = ? AND idx = ?", defaultName, meetingId, idx);
        db.Execute("DELETE FROM voiceprints WHERE meeting_id = ? AND speaker_idx = ?", meetingId, idx);
        DeleteOrphanPeople(db);
        db.Execute("DELETE FROM speaker_undo WHERE meeting_id = ?", meetingId);
    });

    /// <summary>沒有聲紋、也沒有連到任何說話者的人，不留在認識的人裡</summary>
    static void DeleteOrphanPeople(Db db) => db.Execute("""
        DELETE FROM people WHERE id NOT IN (SELECT person_id FROM voiceprints)
          AND id NOT IN (SELECT person_id FROM speakers WHERE person_id IS NOT NULL)
        """);

    /// <summary>存 AI 猜的名字：只寫還是預設名稱、還沒有建議的說話者（聲紋的建議優先：有聲音當根據，M§27）</summary>
    public void SaveSpeakerSuggestions(long meetingId, IReadOnlyList<SpeakerNaming.Suggestion> suggestions) => Write(db =>
    {
        foreach (var s in suggestions)
            db.Execute("""
                UPDATE speakers SET suggested_name = ?, suggestion_reason = ?, suggestion_time = ?
                WHERE meeting_id = ? AND idx = ? AND name_source = 'default' AND suggested_name IS NULL
                """, s.Name, s.Reason, s.Time, meetingId, s.Speaker);
    });

    /// <summary>
    /// 說話者改名的整套（M§21.4、§21.6）：改名、記住聲音（開著聲紋時）、清掉 AI 猜的建議、紀錄裡的舊名字換成新的。
    /// app 的改名（AppController.RenameSpeaker）和 AI 工具的 rename_speaker（M§133.2）共用（同 Mac 的 renameSpeakerEverywhere）。
    /// voiceprints：設定的「聲紋」開著（資料庫讀不到設定，呼叫的人給）；learn：要不要用這段聲音認他（R130.1），null 照這位說話者上次的選擇
    /// </summary>
    public void RenameSpeakerEverywhere(long meetingId, int idx, string name, string? old, bool voiceprints, string source = "manual", bool? learn = null)
    {
        RenameSpeaker(meetingId, idx, name);
        if (voiceprints) LearnVoiceprint(meetingId, idx, name, source, learn ?? Speakers(meetingId).FirstOrDefault(s => s.Idx == idx)?.LearnVoice ?? true);
        ClearSpeakerSuggestion(meetingId, idx);
        if (old is not null) ReplaceSpeakerNameInNotes(meetingId, old, name);
    }

    public void ClearSpeakerSuggestion(long meetingId, int idx) => Write(db =>
        db.Execute("UPDATE speakers SET suggested_name = NULL, suggestion_reason = NULL, suggestion_time = NULL WHERE meeting_id = ? AND idx = ?", meetingId, idx));

    /// <summary>說話者改名後，會議紀錄裡的舊名字換成新名字（M§21.6）；有改到就存一版</summary>
    public bool ReplaceSpeakerNameInNotes(long meetingId, string old, string replacement)
    {
        if (old == replacement || Meeting(meetingId) is not { DecodedNotes: { } notes } meeting) return false;
        var updated = notes.ReplacingSpeakerName(old, replacement, SpeakerNames.IsDefault(old), meeting.MeetingLanguage.IsSimplifiedContent());
        if (updated.SameAs(notes)) return false;
        SaveNotes(meetingId, updated, null, L.T("說話者改名"));
        return true;
    }

    public List<PersonSummary> PeopleSummaries() => Read(db => db.Query("""
        SELECT p.id, p.name,
          (SELECT count(*) FROM voiceprints v WHERE v.person_id = p.id) AS prints,
          (SELECT v.created_at FROM voiceprints v WHERE v.person_id = p.id AND v.audio_source = 'enroll' LIMIT 1) AS enrolled,
          (SELECT m.id FROM speakers s JOIN meetings m ON m.id = s.meeting_id
             WHERE s.person_id = p.id AND m.deleted_at IS NULL ORDER BY m.meeting_date DESC LIMIT 1) AS last_id
        FROM people p ORDER BY p.name COLLATE NOCASE
        """).Select(r =>
    {
        var last = r.LongOrNull("last_id") is long id ? FetchMeeting(db, id) : null;
        return new PersonSummary(r.Long("id"), r.Str("name"), r.Int("prints"), last?.DisplayTitle, last?.MeetingDate, r.StrOrNull("enrolled"));
    }).ToList());

    /// <summary>改名：認識的人和所有連到他的說話者一起改；新名字已經有人用了就合併過去</summary>
    public void RenamePerson(long id, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return;
        Write(db =>
        {
            if (db.QueryOne("SELECT * FROM people WHERE name = ? COLLATE NOCASE AND id <> ?", trimmed, id) is { } other)
            {
                var otherId = other.Long("id");
                db.Execute("UPDATE voiceprints SET person_id = ? WHERE person_id = ?", otherId, id);
                db.Execute("UPDATE speakers SET person_id = ?, name = ? WHERE person_id = ?", otherId, other.Str("name"), id);
                db.Execute("DELETE FROM people WHERE id = ?", id);
            }
            else
            {
                db.Execute("UPDATE people SET name = ? WHERE id = ?", trimmed, id);
                db.Execute("UPDATE speakers SET name = ? WHERE person_id = ?", trimmed, id);
            }
        });
    }

    /// <summary>刪除認識的人：聲紋刪掉（外鍵），已經帶入的名字留著</summary>
    public void DeletePerson(long id) => Write(db => db.Execute("DELETE FROM people WHERE id = ?", id));

    public void DeleteAllPeople() => Write(db => db.Execute("DELETE FROM people"));

    public List<string> PeopleNames() => Read(db => db.Query("SELECT name FROM people ORDER BY name COLLATE NOCASE").Select(r => r.Str("name")).ToList());

    // MARK: 說話者的修正（M§24.2～§24.4、R23）

    /// <summary>改之前先存一份，只留最近一次</summary>
    static void SaveSpeakerUndo(Db db, long meetingId, string label, string? notesBefore = null, string? notesAfter = null,
                                (long Id, long NewId, string Gap)? split = null, (Segment Segment, List<Correction> Corrections)? deleted = null)
    {
        var snapshot = SpeakerSnapshot(db, meetingId);
        if (notesBefore is not null) snapshot.Add("notesBefore", notesBefore);
        if (notesAfter is not null) snapshot.Add("notesAfter", notesAfter);
        // 拆句（M§46.1）：前半句、後半句的 id，中間去掉的空白
        if (split is { } sp) snapshot.Add("split", new JNode.Obj().Add("id", new JNode.Int(sp.Id)).Add("newId", new JNode.Int(sp.NewId)).Add("gap", sp.Gap));
        // 刪除一句（M§63）：那一句的整筆資料、它的校正建議，鍵照 Mac 的 Segment、Correction（Codable，沒有值的選填欄位不寫）
        if (deleted is { } d)
            snapshot.Add("deleted", new JNode.Obj().Add("segment", SegmentJson(d.Segment))
                .Add("corrections", new JNode.Arr(d.Corrections.Select(CorrectionJson))));
        WriteSpeakerUndo(db, meetingId, label, snapshot);
    }

    /// <summary>現在每一句的說話者、每位說話者（同 Mac 的 SpeakerSnapshot 的 segments、speakers；改之前先拿，存之前可以再補上別的）</summary>
    static JNode.Obj SpeakerSnapshot(Db db, long meetingId)
    {
        var segments = new JNode.Arr(db.Query("SELECT id, speaker, speaker_manual FROM segments WHERE meeting_id = ? AND kind = 'final'", meetingId)
            .Select(r =>
            {
                var o = new JNode.Obj().Add("id", new JNode.Int(r.Long("id")));
                if (r.LongOrNull("speaker") is long sp) o.Add("speaker", new JNode.Int(sp));
                return (JNode)o.Add("manual", JNode.Of(r.Bool("speaker_manual")));
            }));
        var speakers = new JNode.Arr(db.Query("SELECT * FROM speakers WHERE meeting_id = ?", meetingId).Select(ToSpeaker).Select(s =>
        {
            var o = new JNode.Obj().Add("idx", new JNode.Int(s.Idx)).Add("name", s.Name).Add("nameSource", s.NameSource);
            if (s.PersonId is long p) o.Add("personId", new JNode.Int(p));
            if (s.Embedding is { } e) o.Add("embedding", Convert.ToBase64String(e));
            o.Add("speechSeconds", JNode.Of(s.SpeechSeconds)).Add("audioSource", s.AudioSource);
            // 2026-12-22 起也存（以前復原會把「不要用這段聲音認他」、名字的建議弄掉）；舊的快照沒有，照預設（同 Mac）
            o.Add("learnVoice", JNode.Of(s.LearnVoice));
            if (s.SuggestedName is { } name) o.Add("suggestedName", name);
            if (s.SuggestionReason is { } reason) o.Add("suggestionReason", reason);
            if (s.SuggestionTime is { } time) o.Add("suggestionTime", time);
            return (JNode)o;
        }));
        return new JNode.Obj().Add("segments", segments).Add("speakers", speakers);
    }

    static void WriteSpeakerUndo(Db db, long meetingId, string label, JNode.Obj snapshot)
    {
        // Mac 用沒有排序的 JSONEncoder 寫（Data 是 base64、斜線會跳脫）；讀的時候兩邊都只看內容
        var json = SwiftJsonWriter.Write(snapshot, sortKeys: false, escapeSlashes: true);
        db.Execute("INSERT OR REPLACE INTO speaker_undo (meeting_id, snapshot, label, created_at) VALUES (?, ?, ?, ?)", meetingId, json, label, Clock.Now());
    }

    /// <summary>Mac 的 Segment 用 JSONEncoder 寫出來的樣子（宣告的順序；speaker、channel 是 nil 時沒有這個鍵）</summary>
    static JNode SegmentJson(Segment s)
    {
        var o = new JNode.Obj().Add("id", new JNode.Int(s.Id ?? 0)).Add("meetingId", new JNode.Int(s.MeetingId)).Add("seq", new JNode.Int(s.Seq))
            .Add("start", JNode.Of(s.Start)).Add("end", JNode.Of(s.End)).Add("text", s.Text).Add("lowConfidence", JNode.Of(s.LowConfidence));
        if (s.Speaker is int speaker) o.Add("speaker", new JNode.Int(speaker));
        o.Add("kind", s.Kind);
        if (s.Channel is int channel) o.Add("channel", new JNode.Int(channel));
        return o.Add("speakerManual", JNode.Of(s.SpeakerManual));
    }

    static JNode CorrectionJson(Correction c) => new JNode.Obj().Add("id", new JNode.Int(c.Id ?? 0)).Add("meetingId", new JNode.Int(c.MeetingId))
        .Add("segmentId", new JNode.Int(c.SegmentId)).Add("original", c.Original).Add("suggestion", c.Suggestion).Add("reason", c.Reason)
        .Add("status", c.Status).Add("createdAt", c.CreatedAt);

    /// <summary>可以復原的調整（顯示用的說明），沒有就是 null</summary>
    public string? SpeakerUndoLabel(long meetingId) => Read(db => db.Scalar("SELECT label FROM speaker_undo WHERE meeting_id = ?", meetingId) as string);

    /// <summary>復原最近一次說話者的調整。合併時換過名字的會議紀錄，之後沒有再改的話一起換回去</summary>
    public bool UndoSpeakerEdit(long meetingId) => Write(db =>
    {
        if (db.Scalar("SELECT snapshot FROM speaker_undo WHERE meeting_id = ?", meetingId) is not string json
            || JsonRead.Parse(json) is not { ValueKind: JsonValueKind.Object } snapshot) return false;
        if (snapshot.Str("notesAfter") is { } after && snapshot.Str("notesBefore") is { } before
            && db.Scalar("SELECT notes FROM meetings WHERE id = ?", meetingId) as string == after
            && db.Scalar("SELECT notes FROM notes_versions WHERE meeting_id = ? ORDER BY id DESC LIMIT 1", meetingId) as string == before)
            UndoNotes(db, meetingId);
        if (snapshot.TryGetProperty("split", out var split) && split.ValueKind == JsonValueKind.Object)
            JoinSplit(db, meetingId, split.Long("id") ?? 0, split.Long("newId") ?? 0, split.Str("gap") ?? "");
        if (snapshot.Get("deleted") is { ValueKind: JsonValueKind.Object } deleted) RestoreDeleted(db, meetingId, deleted);
        // 刪掉的人物放回去時同名的人已經有了（之後在別場取了同樣的名字）：改連到那個人
        var personIds = snapshot.Get("deletedMany") is { ValueKind: JsonValueKind.Object } many ? RestoreDeletedMany(db, meetingId, many) : [];
        foreach (var s in snapshot.GetProperty("segments").EnumerateArray())
            db.Execute("UPDATE segments SET speaker = ?, speaker_manual = ? WHERE id = ?", s.Long("speaker"), s.Bool("manual") ?? false, s.Long("id"));
        var people = db.Query("SELECT id FROM people").Select(r => r.Long("id")).ToHashSet();
        db.Execute("DELETE FROM speakers WHERE meeting_id = ?", meetingId);
        foreach (var s in snapshot.GetProperty("speakers").EnumerateArray())
        {
            var personId = s.Long("personId") is long given ? personIds.GetValueOrDefault(given, given) : (long?)null;
            InsertSpeakerRow(db, new SpeakerName
            {
                MeetingId = meetingId, Idx = (int)(s.Long("idx") ?? 0), Name = s.Str("name") ?? "", NameSource = s.Str("nameSource") ?? "default",
                PersonId = personId is long p && people.Contains(p) ? p : null,
                Embedding = s.Str("embedding") is { } b ? Convert.FromBase64String(b) : null,
                SpeechSeconds = s.Double("speechSeconds") ?? 0, AudioSource = s.Str("audioSource") ?? "mix",
                LearnVoice = s.Bool("learnVoice") ?? true, SuggestedName = s.Str("suggestedName"), SuggestionReason = s.Str("suggestionReason"),
                SuggestionTime = s.Str("suggestionTime"),
            });
        }
        db.Execute("DELETE FROM speaker_undo WHERE meeting_id = ?", meetingId);
        return true;
    });

    /// <summary>合併說話者（R23.1）：from 的段落併到 into；聲紋依說話秒數加權平均；from 存過的聲紋刪掉；
    /// 會議紀錄裡 from 的名字換成 into 的名字（存一版）。回傳兩人原本的名字</summary>
    public (string From, string Into)? MergeSpeakers(long meetingId, int from, int into, string label) => Write(db =>
    {
        if (from == into
            || db.QueryOne("SELECT * FROM speakers WHERE meeting_id = ? AND idx = ?", meetingId, into) is not { } ar
            || db.QueryOne("SELECT * FROM speakers WHERE meeting_id = ? AND idx = ?", meetingId, from) is not { } br
            || FetchMeeting(db, meetingId) is not { } meeting) return ((string, string)?)null;
        var a = ToSpeaker(ar);
        var b = ToSpeaker(br);
        string? notesAfter = null;
        if (meeting.DecodedNotes is { } notes && a.Name != b.Name)
        {
            var updated = notes.ReplacingSpeakerName(b.Name, a.Name, SpeakerNames.IsDefault(b.Name), meeting.MeetingLanguage.IsSimplifiedContent());
            if (!updated.SameAs(notes))
            {
                SaveNotes(db, meetingId, updated, null, L.T("合併說話者"));
                notesAfter = db.Scalar("SELECT notes FROM meetings WHERE id = ?", meetingId) as string;
            }
        }
        SaveSpeakerUndo(db, meetingId, label, notesAfter is null ? null : meeting.Notes, notesAfter);
        db.Execute("UPDATE segments SET speaker = ? WHERE meeting_id = ? AND speaker = ?", into, meetingId, from);
        var seconds = a.SpeechSeconds + b.SpeechSeconds;
        var embedding = a.Embedding;
        if (a.Embedding is { } x && b.Embedding is { } y)
        {
            var (u, v) = (Voiceprint.Vector(x), Voiceprint.Vector(y));
            float wa = (float)Math.Max(a.SpeechSeconds, 1), wb = (float)Math.Max(b.SpeechSeconds, 1);
            var sum = u.Zip(v, (p, q) => p * wa + q * wb).ToArray();
            var norm = MathF.Sqrt(sum.Aggregate(0f, (s, z) => s + z * z));
            if (norm > 0) sum = sum.Select(z => z / norm).ToArray();
            embedding = Voiceprint.Data(sum);
        }
        else if (a.Embedding is null && b.Embedding is { } only) embedding = only;
        db.Execute("UPDATE speakers SET speech_seconds = ?, embedding = ? WHERE meeting_id = ? AND idx = ?", seconds, embedding, meetingId, into);
        db.Execute("DELETE FROM speakers WHERE meeting_id = ? AND idx = ?", meetingId, from);
        db.Execute("DELETE FROM voiceprints WHERE meeting_id = ? AND speaker_idx = ?", meetingId, from);
        DeleteOrphanPeople(db);
        return (b.Name, a.Name);
    });

    /// <summary>改句子的說話者（R23.2）：to 是 null 時新增一位說話者（預設名稱）；改過的句子標成 speaker_manual；
    /// 沒有段落的說話者拿掉。回傳句子現在的說話者</summary>
    public int ReassignSegments(long meetingId, IReadOnlyList<long> ids, int? to, string label) => Write(db =>
    {
        SaveSpeakerUndo(db, meetingId, label);
        var target = to ?? AddSpeaker(db, meetingId);
        foreach (var id in ids) db.Execute("UPDATE segments SET speaker = ?, speaker_manual = 1 WHERE id = ? AND meeting_id = ?", target, id, meetingId);
        RemoveEmptySpeakers(db, meetingId);
        return target;
    });

    /// <summary>新增一位說話者（預設名稱），回傳編號</summary>
    static int AddSpeaker(Db db, long meetingId)
    {
        var target = (int)((db.Scalar("SELECT MAX(idx) FROM speakers WHERE meeting_id = ?", meetingId) as long?) ?? 0) + 1;
        var language = FetchMeeting(db, meetingId)?.MeetingLanguage ?? MeetingLanguage.Zh;
        InsertSpeakerRow(db, new SpeakerName
        {
            MeetingId = meetingId, Idx = target, Name = language.DefaultSpeaker(target),
            AudioSource = db.Scalar("SELECT audio_source FROM speakers WHERE meeting_id = ? LIMIT 1", meetingId) as string ?? "mix",
        });
        return target;
    }

    /// <summary>沒有段落的說話者拿掉</summary>
    static void RemoveEmptySpeakers(Db db, long meetingId)
    {
        var empty = db.Query("""
            SELECT idx FROM speakers s WHERE meeting_id = ?
              AND NOT EXISTS (SELECT 1 FROM segments g WHERE g.meeting_id = s.meeting_id AND g.speaker = s.idx)
            """, meetingId).Select(r => r.Int("idx")).ToList();
        foreach (var e in empty)
        {
            db.Execute("DELETE FROM speakers WHERE meeting_id = ? AND idx = ?", meetingId, e);
            db.Execute("DELETE FROM voiceprints WHERE meeting_id = ? AND speaker_idx = ?", meetingId, e);
        }
        DeleteOrphanPeople(db);
    }

    /// <summary>拆句時去掉的空白（M§46.1）：空白、tab、換行、全形空白</summary>
    static bool IsGap(char c) => c is ' ' or '\t' or '\n' or '\r' or '\u3000';

    /// <summary>拆句時前半句換成誰說的（R70.9）：Idx 是 null 時是新的說話者</summary>
    public readonly record struct HeadSpeaker(int? Idx);

    /// <summary>把一句拆成兩句（R70、M§46.1）：at 是 UTF-16 的位置，to 是後半句的說話者（null 是新的說話者）；
    /// headTo 是前半句的說話者（R70.9，同 Mac 的 headTo）：不給照舊。任一邊沒有字就不拆，回傳 null；拆了回傳後半句的 id</summary>
    public long? SplitSegment(long meetingId, long id, int at, int? to, string label, HeadSpeaker? headTo = null) => Write(db =>
    {
        if (db.QueryOne("SELECT * FROM segments WHERE id = ?", id) is not { } row) return (long?)null;
        var segment = ToSegment(row);
        if (segment.MeetingId != meetingId || segment.Kind != "final") return null;
        var text = segment.Text;
        if (at <= 0 || at >= text.Length) return null;
        int headEnd = at, tailStart = at, headStart = 0, tailEnd = text.Length;
        while (headEnd > 0 && IsGap(text[headEnd - 1])) headEnd--;
        while (tailStart < text.Length && IsGap(text[tailStart])) tailStart++;
        while (headStart < headEnd && IsGap(text[headStart])) headStart++;
        while (tailEnd > tailStart && IsGap(text[tailEnd - 1])) tailEnd--;
        if (headStart >= headEnd || tailStart >= tailEnd) return null;
        var head = text[headStart..headEnd];
        var tail = text[tailStart..tailEnd];
        var gap = text[headEnd..tailStart];
        // 時間照字數（不算空白）的比例，四捨五入到 0.01 秒（同 Mac 的 rounded()）
        double a = head.Count(c => !IsGap(c)), b = tail.Count(c => !IsGap(c));
        var cut = Math.Round((segment.Start + (segment.End - segment.Start) * a / (a + b)) * 100, MidpointRounding.AwayFromZero) / 100;
        // 先佔好 id 才存得了復原：新的一句的 id 是現在最大的 + 1（AUTOINCREMENT）
        var newId = ((db.Scalar("SELECT seq FROM sqlite_sequence WHERE name = 'segments'") as long?) ?? 0) + 1;
        SaveSpeakerUndo(db, meetingId, label, split: (id, newId, gap));
        // 前半句換人：新的說話者先加（編號比後半句的新說話者小，照出現的先後，同 Mac）
        if (headTo is { } h) db.Execute("UPDATE segments SET speaker = ?, speaker_manual = 1 WHERE id = ?", h.Idx ?? AddSpeaker(db, meetingId), id);
        var target = to ?? AddSpeaker(db, meetingId);
        db.Execute("UPDATE segments SET seq = seq + 1 WHERE meeting_id = ? AND seq > ?", meetingId, segment.Seq);
        db.Execute("UPDATE segments SET text = ?, end = ? WHERE id = ?", head, cut, id);
        db.Execute("UPDATE search SET text = ? WHERE rowid = ?", head, id);
        var second = new Segment
        {
            MeetingId = meetingId, Seq = segment.Seq + 1, Start = cut, End = segment.End, Text = tail, LowConfidence = segment.LowConfidence,
            Speaker = target, Kind = "final", Channel = segment.Channel, SpeakerManual = true,
        };
        InsertSegmentRow(db, second);
        // 復原存的 id 要對（同一個交易裡只有這裡新增段落，AUTOINCREMENT 一定是這個）
        if (second.Id != newId) throw new InvalidOperationException("split: unexpected segment id");  // l10n-skip
        IndexSegment(db, meetingId, newId, tail);
        // 校正建議跟著文字（R70.6）：待確認的看原文、已接受的看建議，只在後半句找得到的移過去
        foreach (var c in db.Query("SELECT id, status, original, suggestion FROM corrections WHERE segment_id = ?", id).ToList())
        {
            var key = c.Str("status") == "accepted" ? c.Str("suggestion") : c.Str("original");
            if (key.Length > 0 && !head.Contains(key, StringComparison.Ordinal) && tail.Contains(key, StringComparison.Ordinal))
                db.Execute("UPDATE corrections SET segment_id = ? WHERE id = ?", newId, c.Long("id"));
        }
        RemoveEmptySpeakers(db, meetingId);
        return newId;
    });

    /// <summary>復原拆句（M§46.1）：兩句接回一句，文字是兩句現在的內容</summary>
    static void JoinSplit(Db db, long meetingId, long id, long newId, string gap)
    {
        if (db.QueryOne("SELECT * FROM segments WHERE id = ?", id) is not { } fr || db.QueryOne("SELECT * FROM segments WHERE id = ?", newId) is not { } sr) return;
        var (first, second) = (ToSegment(fr), ToSegment(sr));
        var text = first.Text + gap + second.Text;
        db.Execute("UPDATE corrections SET segment_id = ? WHERE segment_id = ?", id, newId);
        db.Execute("UPDATE segments SET text = ?, end = ? WHERE id = ?", text, second.End, id);
        db.Execute("UPDATE search SET text = ? WHERE rowid = ?", text, id);
        db.Execute("DELETE FROM search WHERE rowid = ?", newId);
        db.Execute("DELETE FROM segments WHERE id = ?", newId);
        db.Execute("UPDATE segments SET seq = seq - 1 WHERE meeting_id = ? AND seq > ?", meetingId, second.Seq);
    }

    /// <summary>刪除一句（R89、M§63）：校正建議跟著刪（ON DELETE CASCADE），後面的 seq 往前補，只剩這句的說話者拿掉；
    /// 都記在說話者的復原裡（D171）。不是這場的段落回傳 false</summary>
    public bool DeleteSegment(long meetingId, long id, string label) => Write(db =>
    {
        if (db.QueryOne("SELECT * FROM segments WHERE id = ?", id) is not { } row) return false;
        var segment = ToSegment(row);
        if (segment.MeetingId != meetingId) return false;
        var corrections = db.Query("SELECT * FROM corrections WHERE segment_id = ? ORDER BY id", id).Select(ToCorrection).ToList();
        SaveSpeakerUndo(db, meetingId, label, deleted: (segment, corrections));
        db.Execute("DELETE FROM search WHERE rowid = ?", id);
        db.Execute("DELETE FROM segments WHERE id = ?", id);
        db.Execute("UPDATE segments SET seq = seq - 1 WHERE meeting_id = ? AND seq > ?", meetingId, segment.Seq);
        RemoveEmptySpeakers(db, meetingId);
        return true;
    });

    /// <summary>復原刪掉的一句（M§63）：用原本的 id 放回去，後面的 seq 往後移，索引和校正建議加回來。
    /// Mac 存的快照也讀得懂（數字可能寫成 12 或 12.5）</summary>
    static void RestoreDeleted(Db db, long meetingId, JsonElement deleted)
    {
        if (deleted.Get("segment") is not { ValueKind: JsonValueKind.Object } s || s.Long("id") is not long id
            || db.QueryOne("SELECT id FROM segments WHERE id = ?", id) is not null) return;
        var seq = s.Long("seq") ?? 0;
        var kind = s.Str("kind") ?? "final";
        var text = s.Str("text") ?? "";
        db.Execute("UPDATE segments SET seq = seq + 1 WHERE meeting_id = ? AND seq >= ?", meetingId, seq);
        db.Execute("INSERT INTO segments (id, meeting_id, seq, start, end, text, low_confidence, speaker, kind, channel, speaker_manual) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            id, meetingId, seq, s.Double("start") ?? 0, s.Double("end") ?? 0, text, s.Bool("lowConfidence") ?? false, s.Long("speaker"), kind,
            s.Long("channel"), s.Bool("speakerManual") ?? false);
        if (kind == "final") IndexSegment(db, meetingId, id, text);
        if (deleted.Get("corrections") is not { ValueKind: JsonValueKind.Array } corrections) return;
        foreach (var c in corrections.EnumerateArray())
        {
            // 原本的 id 被用掉了（AUTOINCREMENT，正常不會）就給新的，不要讓整個復原失敗
            var cid = c.Long("id") is long given && db.QueryOne("SELECT id FROM corrections WHERE id = ?", given) is null ? given : (long?)null;
            db.Execute("INSERT INTO corrections (id, meeting_id, segment_id, original, suggestion, reason, status, created_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                cid, meetingId, id, c.Str("original") ?? "", c.Str("suggestion") ?? "", c.Str("reason") ?? "", c.Str("status") ?? "pending",
                c.Str("createdAt") ?? Clock.Now());
        }
    }

    /// <summary>
    /// 刪除一位說話者的所有句子（R171、M§144）：一個交易。句子的搜尋索引、校正建議（ON DELETE CASCADE）、精簡版跟著刪，
    /// 剩下的 seq 往前補（同刪一句），說話者和這場的聲紋拿掉、因此沒人用的人物刪掉；都記在復原裡（跟說話者的修正共用一格）。
    /// 快照的 deletedMany 跟 Mac 的 SpeakerSnapshot.DeletedManyState 同樣的鍵，對方存的復原得了。回傳刪了幾句（沒有這位說話者說的句子是 0，什麼都不動）
    /// </summary>
    public int DeleteSpeakerSegments(long meetingId, int speaker, string label) => DeleteMany(meetingId, s => s.Speaker == speaker, label);

    /// <summary>刪除選起來的好幾句（R182、M§151）：做法、復原同刪一位說話者的所有句子。回傳刪了幾句（一句都不在這場的逐字稿裡是 0，什麼都不動）</summary>
    public int DeleteSegments(long meetingId, IReadOnlyCollection<long> ids, string label)
    {
        var chosen = ids.ToHashSet();
        return DeleteMany(meetingId, s => s.Id is long id && chosen.Contains(id), label);
    }

    int DeleteMany(long meetingId, Func<Segment, bool> which, string label) => Write(db =>
    {
        var doomed = db.Query("SELECT * FROM segments WHERE meeting_id = ? AND kind = 'final' ORDER BY seq, id", meetingId).Select(ToSegment).Where(which).ToList();
        if (doomed.Count == 0) return 0;
        var lines = doomed.Select(s =>
        {
            var o = new JNode.Obj().Add("segment", SegmentJson(s)).Add("corrections",
                new JNode.Arr(db.Query("SELECT * FROM corrections WHERE segment_id = ? ORDER BY id", s.Id).Select(ToCorrection).Select(CorrectionJson)));
            if (db.Scalar("SELECT text FROM clean_lines WHERE segment_id = ?", s.Id) is string clean) o.Add("clean", clean);
            return (JNode)o;
        }).ToList();
        var seqs = db.Query("SELECT id, seq FROM segments WHERE meeting_id = ? ORDER BY id", meetingId)
            .Select(r => (JNode)new JNode.Obj().Add("id", new JNode.Int(r.Long("id"))).Add("seq", new JNode.Int(r.Long("seq")))).ToList();
        var voiceprints = db.Query("SELECT id, person_id, embedding, audio_source, meeting_id, speaker_idx, created_at FROM voiceprints WHERE meeting_id = ? ORDER BY id", meetingId)
            .Select(r =>
            {
                var o = new JNode.Obj().Add("id", new JNode.Int(r.Long("id"))).Add("personId", new JNode.Int(r.Long("person_id")))
                    .Add("embedding", Convert.ToBase64String(r.Blob("embedding") ?? [])).Add("audioSource", r.Str("audio_source"));
                if (r.LongOrNull("meeting_id") is long m) o.Add("meetingId", new JNode.Int(m));
                if (r.LongOrNull("speaker_idx") is long idx) o.Add("speakerIdx", new JNode.Int(idx));
                return (Id: r.Long("id"), Json: (JNode)o.Add("createdAt", r.Str("created_at")));
            }).ToList();
        var people = db.Query("SELECT id, name, created_at FROM people ORDER BY id")
            .Select(r => (Id: r.Long("id"), Json: (JNode)new JNode.Obj().Add("id", new JNode.Int(r.Long("id"))).Add("name", r.Str("name")).Add("createdAt", r.Str("created_at"))))
            .ToList();
        var snapshot = SpeakerSnapshot(db, meetingId);
        foreach (var s in doomed)
        {
            db.Execute("DELETE FROM search WHERE rowid = ?", s.Id);
            db.Execute("DELETE FROM segments WHERE id = ?", s.Id);
        }
        // 剩下的往前補：每一句減掉排在它前面被刪掉的句數（同一句一句刪，第一句的編號不變，同 Mac）
        var removed = doomed.Select(s => s.Seq).Order().ToList();
        var shift = 0;
        foreach (var r in db.Query("SELECT id, seq FROM segments WHERE meeting_id = ? ORDER BY seq, id", meetingId).ToList())
        {
            var seq = r.Int("seq");
            while (shift < removed.Count && removed[shift] < seq) shift++;
            if (shift > 0) db.Execute("UPDATE segments SET seq = ? WHERE id = ?", seq - shift, r.Long("id"));
        }
        RemoveEmptySpeakers(db, meetingId);
        // 實際被拿掉的聲紋、人物（RemoveEmptySpeakers、DeleteOrphanPeople 刪的）才記
        var voiceprintsLeft = db.Query("SELECT id FROM voiceprints WHERE meeting_id = ?", meetingId).Select(r => r.Long("id")).ToHashSet();
        var peopleLeft = db.Query("SELECT id FROM people").Select(r => r.Long("id")).ToHashSet();
        snapshot.Add("deletedMany", new JNode.Obj().Add("lines", new JNode.Arr(lines)).Add("seqs", new JNode.Arr(seqs))
            .Add("voiceprints", new JNode.Arr(voiceprints.Where(v => !voiceprintsLeft.Contains(v.Id)).Select(v => v.Json)))
            .Add("people", new JNode.Arr(people.Where(p => !peopleLeft.Contains(p.Id)).Select(p => p.Json))));
        WriteSpeakerUndo(db, meetingId, label, snapshot);
        return doomed.Count;
    });

    /// <summary>復原一次刪掉的好幾句（M§144、§151）：先放回人物、聲紋，再用原本的 id 放回句子、索引、校正建議、精簡版，seq 全部照快照設回。
    /// 回傳人物原本的 id → 現在的 id（同名的人已經有了就連到那個人）。Mac 存的快照也讀得懂（數字可能寫成 12 或 12.5）</summary>
    static Dictionary<long, long> RestoreDeletedMany(Db db, long meetingId, JsonElement many)
    {
        bool Taken(string table, long id) => db.QueryOne($"SELECT id FROM {table} WHERE id = ?", id) is not null;
        IEnumerable<JsonElement> Items(string key) => many.Get(key) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : [];
        var personIds = new Dictionary<long, long>();
        foreach (var p in Items("people"))
        {
            if (p.Long("id") is not long old) continue;
            var name = p.Str("name") ?? "";
            if (db.Scalar("SELECT id FROM people WHERE name = ? COLLATE NOCASE", name) is long same)
            {
                personIds[old] = same;
                continue;
            }
            db.Execute("INSERT INTO people (id, name, created_at) VALUES (?, ?, ?)", Taken("people", old) ? null : old, name, p.Str("createdAt") ?? Clock.Now());
            personIds[old] = db.LastInsertRowId;
        }
        foreach (var v in Items("voiceprints"))
        {
            if (v.Long("id") is not long id || v.Long("personId") is not long given || v.Str("embedding") is not { } embedding) continue;
            var personId = personIds.GetValueOrDefault(given, given);
            // 人物在這之間被移除了（設定頁）就不放回這份聲紋
            if (!Taken("people", personId) || Taken("voiceprints", id)) continue;
            db.Execute("INSERT INTO voiceprints (id, person_id, embedding, audio_source, meeting_id, speaker_idx, created_at) VALUES (?, ?, ?, ?, ?, ?, ?)",
                id, personId, Convert.FromBase64String(embedding), v.Str("audioSource") ?? "mix", v.Long("meetingId"), v.Long("speakerIdx"), v.Str("createdAt") ?? Clock.Now());
        }
        foreach (var line in Items("lines"))
        {
            if (line.Get("segment") is not { ValueKind: JsonValueKind.Object } s || s.Long("id") is not long id || Taken("segments", id)) continue;
            var kind = s.Str("kind") ?? "final";
            var text = s.Str("text") ?? "";
            db.Execute("INSERT INTO segments (id, meeting_id, seq, start, end, text, low_confidence, speaker, kind, channel, speaker_manual) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                id, meetingId, s.Long("seq") ?? 0, s.Double("start") ?? 0, s.Double("end") ?? 0, text, s.Bool("lowConfidence") ?? false, s.Long("speaker"), kind,
                s.Long("channel"), s.Bool("speakerManual") ?? false);
            if (kind == "final") IndexSegment(db, meetingId, id, text);
            if (line.Get("corrections") is { ValueKind: JsonValueKind.Array } corrections)
                foreach (var c in corrections.EnumerateArray())
                {
                    // 原本的 id 被用掉了（AUTOINCREMENT，正常不會）就給新的，不要讓整個復原失敗
                    var cid = c.Long("id") is long cg && !Taken("corrections", cg) ? cg : (long?)null;
                    db.Execute("INSERT INTO corrections (id, meeting_id, segment_id, original, suggestion, reason, status, created_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                        cid, meetingId, id, c.Str("original") ?? "", c.Str("suggestion") ?? "", c.Str("reason") ?? "", c.Str("status") ?? "pending",
                        c.Str("createdAt") ?? Clock.Now());
                }
            if (line.Str("clean") is { } clean) db.Execute("INSERT OR REPLACE INTO clean_lines (segment_id, text) VALUES (?, ?)", id, clean);
        }
        foreach (var q in Items("seqs"))
            if (q.Long("id") is long id && q.Long("seq") is long seq) db.Execute("UPDATE segments SET seq = ? WHERE id = ? AND meeting_id = ?", seq, id, meetingId);
        return personIds;
    }

    /// <summary>說話者辨識完記下自我檢查的分數（M§24.5），之前按過的「不用了」重設</summary>
    public void SetSpeakerCheck(long meetingId, double? score) =>
        Write(db => db.Execute("UPDATE meetings SET speaker_check = ?, speaker_hint_dismissed = 0 WHERE id = ?", score, meetingId));

    public void DismissSpeakerHint(long meetingId) =>
        Write(db => db.Execute("UPDATE meetings SET speaker_hint_dismissed = 1 WHERE id = ?", meetingId));

    // MARK: 問答（M§21.8）

    /// <summary>回報問題用：最近失敗的工作的種類、錯誤種類、日期（不讀 error，那裡可能有逐字稿，M§21.9）</summary>
    public List<(string Kind, string? ErrorKind, string Date)> RecentFailures(int limit) => Read(db =>
        db.Query("SELECT kind, error_kind, finished_at FROM jobs WHERE status = 'failed' ORDER BY finished_at DESC, id DESC LIMIT ?", limit)
            .Select(r => (r.Str("kind"), r.StrOrNull("error_kind"), (r.StrOrNull("finished_at") ?? "") is var d && d.Length > 10 ? d[..10] : d))
            .ToList());

    public List<QuestionRecord> Questions(long? meetingId) => Read(db =>
        (meetingId is long id
            ? db.Query("SELECT * FROM questions WHERE meeting_id = ? ORDER BY id", id)
            : db.Query("SELECT * FROM questions WHERE meeting_id IS NULL ORDER BY id"))
        .Select(r => new QuestionRecord
        {
            Id = r.Long("id"), MeetingId = r.LongOrNull("meeting_id"), Scope = r.Str("scope"), Question = r.Str("question"),
            Answer = r.Str("answer"), Provider = r.Str("provider"), CreatedAt = r.Str("created_at"),
        }).ToList());

    public void SaveQuestion(QuestionRecord q) => Write(db =>
    {
        db.Execute("INSERT INTO questions (meeting_id, scope, question, answer, provider, created_at) VALUES (?, ?, ?, ?, ?, ?)",
            q.MeetingId, q.Scope, q.Question, q.Answer, q.Provider, q.CreatedAt);
        q.Id = db.LastInsertRowId;
    });

    public QuestionRecord? Question(long id) => Read(db =>
        db.Query("SELECT * FROM questions WHERE id = ?", id).Select(r => new QuestionRecord
        {
            Id = r.Long("id"), MeetingId = r.LongOrNull("meeting_id"), Scope = r.Str("scope"), Question = r.Str("question"),
            Answer = r.Str("answer"), Provider = r.Str("provider"), CreatedAt = r.Str("created_at"),
        }).FirstOrDefault());

    /// <summary>重新回答（R161.5、M§136.4）：同一個 id 換掉回答，清單裡的位置不變；回答中那一題被刪掉（清除問答紀錄）時新加一題，回答不會不見</summary>
    public void ReplaceQuestion(long id, QuestionRecord q) => Write(db =>
    {
        if (db.Execute("UPDATE questions SET scope = ?, answer = ?, provider = ?, created_at = ? WHERE id = ?", q.Scope, q.Answer, q.Provider, q.CreatedAt, id) > 0)
        {
            q.Id = id;
            return;
        }
        db.Execute("INSERT INTO questions (meeting_id, scope, question, answer, provider, created_at) VALUES (?, ?, ?, ?, ?, ?)",
            q.MeetingId, q.Scope, q.Question, q.Answer, q.Provider, q.CreatedAt);
        q.Id = db.LastInsertRowId;
    });

    public void DeleteQuestion(long id) => Write(db => db.Execute("DELETE FROM questions WHERE id = ?", id));

    public void DeleteQuestions(long? meetingId) => Write(db =>
    {
        if (meetingId is long id) db.Execute("DELETE FROM questions WHERE meeting_id = ?", id);
        else db.Execute("DELETE FROM questions WHERE meeting_id IS NULL");
    });
}
