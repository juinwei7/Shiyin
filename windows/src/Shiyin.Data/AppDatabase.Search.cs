using System.Globalization;
using System.Text.RegularExpressions;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Text;
using Shiyin.Transcribe;

namespace Shiyin.Data;

public enum SearchKind { Title, Segment, Notes, UserNotes }

/// <summary>全文搜尋的一筆結果（R9.1）</summary>
public sealed record SearchHit(long MeetingId, SearchKind Kind, long Ref, string Snippet)
{
    public string Id => $"{MeetingId}-{SearchKinds.Code(Kind)}-{Ref}";
}

public static class SearchKinds
{
    public static string Code(SearchKind k) => k switch
    {
        SearchKind.Title => "title",
        SearchKind.Segment => "segment",
        SearchKind.Notes => "notes",
        _ => "user_notes",
    };

    public static SearchKind? Parse(string code) => code switch
    {
        "title" => SearchKind.Title,
        "segment" => SearchKind.Segment,
        "notes" => SearchKind.Notes,
        "user_notes" => SearchKind.UserNotes,
        _ => null,
    };
}

/// <summary>詞彙表建議（M§17.5）：使用者確認才加進詞彙表</summary>
public sealed record GlossarySuggestion(string Term, GlossarySuggestion.From Source)
{
    public enum From { Participant, Speaker, Correction, Title }
    public string Id => SwiftText.Lower(Term);

    public string SourceLabel => Source switch
    {
        From.Participant => L.T("參加者"),
        From.Speaker => L.T("說話者名字"),
        From.Correction => L.T("校正過的字"),
        _ => L.T("會議標題"),
    };
}

public sealed partial class AppDatabase
{
    // MARK: 搜尋（R9.1）

    /// <summary>搜尋表的 rowid（M§20.11、D27）：段落用段落的 id；標題、會議紀錄、筆記用 2^50 + 會議 id × 4 + 種類</summary>
    const long MetaRowidBase = 1L << 50;

    static long SearchRowid(long meetingId, SearchKind kind) => MetaRowidBase + meetingId * 4 + kind switch
    {
        SearchKind.Title => 1,
        SearchKind.Notes => 2,
        SearchKind.UserNotes => 3,
        _ => throw new ArgumentException("段落的 rowid 就是段落的 id"),  // l10n-skip
    };

    static void IndexSegment(Db db, long meetingId, long id, string text) =>
        db.Execute("INSERT INTO search (rowid, meeting_id, kind, ref, text) VALUES (?, ?, 'segment', ?, ?)", id, meetingId, id, text);

    /// <summary>刪掉這場會議所有段落的索引（段落還在資料庫裡的時候呼叫）</summary>
    static void UnindexSegments(Db db, long meetingId) =>
        db.Execute("DELETE FROM search WHERE rowid IN (SELECT id FROM segments WHERE meeting_id = ?)", meetingId);

    static void UnindexMeeting(Db db, long meetingId) =>
        db.Execute("DELETE FROM search WHERE rowid IN (?, ?, ?)",
            SearchRowid(meetingId, SearchKind.Title), SearchRowid(meetingId, SearchKind.Notes), SearchRowid(meetingId, SearchKind.UserNotes));

    /// <summary>標題、會議紀錄、筆記（ref 是 0）</summary>
    static void Index(Db db, long meetingId, SearchKind kind, string text)
    {
        var rowid = SearchRowid(meetingId, kind);
        db.Execute("DELETE FROM search WHERE rowid = ?", rowid);
        if (text.Length == 0) return;
        db.Execute("INSERT INTO search (rowid, meeting_id, kind, ref, text) VALUES (?, ?, ?, ?, ?)", rowid, meetingId, SearchKinds.Code(kind), 0L, text);
    }

    static void RebuildSearch(Db db)
    {
        db.Execute("DELETE FROM search");
        db.Execute("INSERT INTO search (rowid, meeting_id, kind, ref, text) SELECT id, meeting_id, 'segment', id, text FROM segments");
        // 只讀需要的欄位：migration 裡呼叫時，後面版本才加的欄位還不存在
        foreach (var row in db.Query("SELECT id, title, source_filename, user_notes, notes FROM meetings"))
        {
            var m = new Meeting { Id = row.Long("id"), Title = row.Str("title"), SourceFilename = row.Str("source_filename"),
                Notes = row.StrOrNull("notes"), UserNotes = row.Str("user_notes") };
            Index(db, m.Id!.Value, SearchKind.Title, m.DisplayTitle);
            Index(db, m.Id!.Value, SearchKind.UserNotes, m.UserNotes);
            if (m.DecodedNotes is { } notes) Index(db, m.Id!.Value, SearchKind.Notes, notes.PlainText);
        }
    }

    public void RebuildSearchIndex() => Write(RebuildSearch);

    /// <summary>trigram 至少要 3 個字；1～2 個字改用 LIKE</summary>
    public List<SearchHit> Search(string query, int limit = 200)
    {
        var q = query.Trim();
        if (q.Length == 0) return [];
        return Read(db =>
        {
            List<Row> rows;
            if (SwiftText.Count(q) >= 3)
            {
                var phrase = "\"" + q.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
                rows = db.Query("""
                    SELECT s.meeting_id, s.kind, s.ref, s.text FROM search s
                    JOIN meetings m ON m.id = s.meeting_id AND m.deleted_at IS NULL
                    WHERE search MATCH ? ORDER BY m.meeting_date DESC, s.meeting_id DESC, s.ref LIMIT ?
                    """, phrase, limit);
            }
            else
            {
                rows = db.Query("""
                    SELECT s.meeting_id, s.kind, s.ref, s.text FROM search s
                    JOIN meetings m ON m.id = s.meeting_id AND m.deleted_at IS NULL
                    WHERE s.text LIKE ? ESCAPE '\' ORDER BY m.meeting_date DESC, s.meeting_id DESC, s.ref LIMIT ?
                    """, "%" + q.Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%", limit);
            }
            var hits = new List<SearchHit>();
            foreach (var row in rows)
            {
                if (SearchKinds.Parse(row.Str("kind")) is not { } kind) continue;
                hits.Add(new SearchHit(row.Long("meeting_id"), kind, row.Long("ref"), Snippet(row.Str("text"), q)));
            }
            return hits;
        });
    }

    /// <summary>命中處前 30 個字、後 50 個字（字形叢集）</summary>
    static string Snippet(string text, string query)
    {
        var at = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        var starts = StringInfo.ParseCombiningCharacters(text);
        if (at < 0) return SwiftText.Prefix(text, 80);
        var first = Array.FindLastIndex(starts, s => s <= at);
        var endChar = at + query.Length;
        var last = Array.FindIndex(starts, s => s >= endChar);
        if (last < 0) last = starts.Length;
        var from = Math.Max(0, first - 30);
        var to = Math.Min(starts.Length, last + 50);
        var startIndex = starts[from];
        var endIndex = to < starts.Length ? starts[to] : text.Length;
        return (from > 0 ? "…" : "") + text[startIndex..endIndex].Replace("\n", " ", StringComparison.Ordinal) + (to < starts.Length ? "…" : "");
    }

    // MARK: 範本

    /// <summary>內建範本依固定順序，自訂範本接在後面依名稱排序</summary>
    public List<TemplateRecord> Templates()
    {
        var order = BuiltinTemplates.All.Select(t => t.Id).ToList();
        var list = Read(db => db.Query("SELECT * FROM templates").Select(ToTemplate).ToList());
        list.Sort((a, b) =>
        {
            int x = order.IndexOf(a.Id), y = order.IndexOf(b.Id);
            if (x >= 0 && y >= 0) return x.CompareTo(y);
            if (x >= 0) return -1;
            if (y >= 0) return 1;
            return SwiftText.Compare(a.Name, b.Name);
        });
        return list;
    }

    public void SaveTemplate(TemplateRecord template) => Write(db => db.Execute("""
        INSERT INTO templates (id, name, builtin, definition, updated_at) VALUES (?, ?, ?, ?, ?)
        ON CONFLICT (id) DO UPDATE SET name = excluded.name, builtin = excluded.builtin, definition = excluded.definition, updated_at = excluded.updated_at
        """, template.Id, template.Name, template.Builtin, template.Definition, Clock.Now()));

    public void DeleteTemplate(string id) => Write(db => db.Execute("DELETE FROM templates WHERE id = ?", id));

    /// <summary>中文版內建範本寫進資料庫，名稱或內容改了就覆蓋（比對解析後的內容：Mac 寫的鍵順序不固定）</summary>
    public void SeedTemplates()
    {
        var existing = Templates().ToDictionary(t => t.Id);
        foreach (var t in BuiltinTemplates.All)
        {
            if (existing.TryGetValue(t.Id, out var current) && current.Name == t.Name
                && TemplateDefinition.Decode(current.Definition).SameAs(t.Definition)) continue;
            SaveTemplate(new TemplateRecord { Id = t.Id, Name = t.Name, Builtin = true, Definition = t.Definition.JsonString() });
        }
    }

    // MARK: 工作

    public Job Enqueue(long meetingId, JobKind kind, string? payload = null) => Write(db =>
    {
        var job = new Job { MeetingId = meetingId, Kind = kind, Payload = payload };
        db.Execute("INSERT INTO jobs (meeting_id, kind, status, payload, error, created_at, started_at, finished_at, crashes, error_kind) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            job.MeetingId, job.Kind.Code(), job.Status.Code(), job.Payload, job.Error, job.CreatedAt, job.StartedAt, job.FinishedAt, job.Crashes, job.ErrorKind);
        job.Id = db.LastInsertRowId;
        return job;
    });

    /// <summary>工作的 payload 換掉（企業伺服器的工作 id，M§36.3）</summary>
    public void SetJobPayload(long jobId, string? payload) => Write(db => db.Execute("UPDATE jobs SET payload = ? WHERE id = ?", payload, jobId));

    /// <summary>這條線排隊中的工作，照拿的順序：priority 大的先，一樣的照 id（M§96.1）</summary>
    static string QueuedSql(JobLane lane) =>
        $"SELECT * FROM jobs WHERE status = 'queued' AND kind IN ({string.Join(", ", JobKinds.All.Where(k => k.Lane() == lane).Select(k => $"'{k.Code()}'"))}) ORDER BY priority DESC, id";

    /// <summary>取出下一個排隊的工作，改成 running</summary>
    public Job? ClaimNext(JobLane lane) => Claim(QueuedSql(lane) + " LIMIT 1");

    /// <summary>已經送到企業伺服器、還沒拿到結果的下一個轉錄（payload 有 remoteId，R50.9）：本機的模型還沒好時也能先去伺服器拿</summary>
    public Job? ClaimNextUploadedTranscribe() =>
        Claim("SELECT * FROM jobs WHERE status = 'queued' AND kind = 'transcribe' AND payload LIKE '%\"remoteId\"%' ORDER BY priority DESC, id LIMIT 1");

    /// <summary>先用讀的看有沒有，有才開寫入交易（M§118.3）：閒著的時候每條線每 2 秒問一次，不用每次都搶寫入</summary>
    Job? Claim(string sql) => Read(db => db.QueryOne(sql)) is null ? null : Write(db =>
    {
        if (db.QueryOne(sql) is not { } r) return null;
        var job = ToJob(r);
        job.Status = JobStatus.Running;
        job.StartedAt = Clock.Now();
        db.Execute("UPDATE jobs SET status = ?, started_at = ? WHERE id = ?", job.Status.Code(), job.StartedAt, job.Id);
        return job;
    });

    /// <summary>errorKind：錯誤的種類，回報問題時用，不含內容（M§21.9）</summary>
    public void Finish(long jobId, JobStatus status, string? error = null, string? errorKind = null) =>
        Write(db => db.Execute("UPDATE jobs SET status = ?, error = ?, error_kind = ?, finished_at = ? WHERE id = ?",
            status.Code(), error, errorKind, Clock.Now(), jobId));

    /// <summary>轉錄線排隊中的工作（轉錄、壓縮、重新辨識說話者），照拿的順序（M§96.1）</summary>
    public List<Job> TranscriptionQueue() => Read(db => db.Query(QueuedSql(JobLane.Transcribe)).Select(ToJob).ToList());

    /// <summary>
    /// 先轉錄這場（R122、M§96.1）：這幾場會議排隊中的轉錄排到轉錄線最前面，彼此照原本的先後；執行中的不動。
    /// 回傳挑出的工作 id（新的順序），沒有排隊的轉錄時是空的
    /// </summary>
    public List<long> PrioritizeTranscription(IEnumerable<long> meetingIds)
    {
        var wanted = meetingIds.ToHashSet();
        return Write(db =>
        {
            var queue = db.Query(QueuedSql(JobLane.Transcribe)).Select(ToJob).ToList();
            var picked = queue.Where(j => j.Kind == JobKind.Transcribe && wanted.Contains(j.MeetingId)).Select(j => j.Id!.Value).ToList();
            if (picked.Count == 0) return picked;
            var top = queue.Max(j => j.Priority);
            for (var i = 0; i < picked.Count; i++) db.Execute("UPDATE jobs SET priority = ? WHERE id = ?", top + picked.Count - i, picked[i]);
            return picked;
        });
    }

    /// <summary>執行中的工作改回排隊，排在所有排隊中的工作前面：下次打開先跑它（M§96.1、R122.4）</summary>
    static void Requeue(Db db)
    {
        var top = (long)db.Scalar("SELECT COALESCE(MAX(priority), 0) FROM jobs WHERE status = 'queued'")!;
        db.Execute("UPDATE jobs SET status = 'queued', started_at = NULL, priority = ? WHERE status = 'running'", top + 1);
    }

    /// <summary>啟動時：還是 running 的工作表示上次意外結束（M§20.5、D26）；累計 2 次就標成失敗，不到 2 次改回排隊</summary>
    public void RequeueRunning() => Write(db =>
    {
        db.Execute("UPDATE jobs SET crashes = crashes + 1 WHERE status = 'running'");
        db.Execute("UPDATE jobs SET status = 'failed', error = ?, finished_at = ? WHERE status = 'running' AND crashes >= 2",
            L.T("執行這個工作時拾音意外結束了 2 次，已經停止自動重試。可以按「重試」再試一次。"), Clock.Now());
        Requeue(db);
    });

    /// <summary>正常結束拾音時：執行中的工作改回排隊，不算意外結束</summary>
    public void ReleaseRunning() => Write(db => Requeue(db));

    /// <summary>取消這場會議所有排隊中、執行中的工作，回傳原本執行中的工作 id</summary>
    public List<long> CancelJobs(long meetingId) => Write(db =>
    {
        var running = db.Query("SELECT id FROM jobs WHERE meeting_id = ? AND status = 'running'", meetingId).Select(r => r.Long("id")).ToList();
        db.Execute("UPDATE jobs SET status = 'cancelled', finished_at = ? WHERE meeting_id = ? AND status IN ('queued', 'running')", Clock.Now(), meetingId);
        return running;
    });

    /// <summary>
    /// 這台沒有逐字稿、別台轉好的剛同步過來（M§117.3）：這台的轉錄不用了，在跑、排著、沒轉成的都算做完，
    /// 不然逐字稿都在了，列表和會議頁還一直寫「轉錄失敗」「已取消轉錄」。其他排著、在跑的工作取消；
    /// 沒整理成的（沒有逐字稿時的草稿、整理）也是，不然會改寫「整理失敗」。
    /// 回傳原本執行中的工作 id、還留在伺服器上的（呼叫的人刪掉）
    /// </summary>
    public (List<long> Running, List<string> ServerJobs) SupersedeJobs(long meetingId) => Write(db =>
    {
        var serverJobs = ForgetTranscriptions(db, meetingId);   // 標成做完就分不出哪些還留在伺服器上，先拿
        var running = db.Query("SELECT id FROM jobs WHERE meeting_id = ? AND status = 'running'", meetingId).Select(r => r.Long("id")).ToList();
        db.Execute("""
            UPDATE jobs SET status = 'done', error = NULL, error_kind = NULL, payload = NULL, finished_at = ?
            WHERE meeting_id = ? AND kind = 'transcribe' AND status <> 'done'
            """, Clock.Now(), meetingId);
        db.Execute("""
            UPDATE jobs SET status = 'cancelled', error = NULL, error_kind = NULL, finished_at = ?
            WHERE meeting_id = ? AND (status IN ('queued', 'running') OR (kind = 'summarize' AND status = 'failed'))
            """, Clock.Now(), meetingId);
        return (running, serverJobs);
    });

    public bool HasActiveJob(long meetingId, JobKind kind) => Read(db =>
        (long)db.Scalar("SELECT COUNT(*) FROM jobs WHERE meeting_id = ? AND kind = ? AND status IN ('queued', 'running')", meetingId, kind.Code())! > 0);

    public bool HasQueuedTranscribe(MeetingLanguage language) => Read(db => (long)db.Scalar("""
        SELECT EXISTS (SELECT 1 FROM jobs j JOIN meetings m ON m.id = j.meeting_id
                       WHERE j.status = 'queued' AND j.kind = 'transcribe' AND m.language = ?)
        """, language.Code())! != 0);

    public JobStatus? JobStatusOf(long jobId) => Read(db => db.Scalar("SELECT status FROM jobs WHERE id = ?", jobId) is string s ? JobKinds.ParseStatus(s) : (JobStatus?)null);

    public List<Job> ActiveJobs() => Read(db => db.Query("SELECT * FROM jobs WHERE status IN ('queued', 'running') ORDER BY id").Select(ToJob).ToList());

    // MARK: 詞彙表

    public List<GlossaryTerm> Glossary() => Read(db => db.Query("SELECT * FROM glossary ORDER BY id")
        .Select(r => new GlossaryTerm { Id = r.Long("id"), Term = r.Str("term"), CreatedAt = r.Str("created_at") }).ToList());

    /// <summary>轉錄排詞彙用的文字（R124、M§98.2）：這場、同資料夾之前最近 5 場、之前最近 10 場（不算垃圾桶），同 Mac 的 glossaryContext</summary>
    public GlossaryContext GlossaryContext(long meetingId) => Read(db =>
    {
        if (FetchMeeting(db, meetingId) is not { } meeting) return Transcribe.GlossaryContext.Empty;
        const string before = "deleted_at IS NULL AND id != ? AND (meeting_date < ? OR (meeting_date = ? AND id < ?))";
        object?[] arguments = [meetingId, meeting.MeetingDate, meeting.MeetingDate, meetingId];
        List<string> folder = meeting.FolderId is { } folderId
            ? [.. db.Query($"SELECT * FROM meetings WHERE {before} AND folder_id = ? ORDER BY meeting_date DESC, id DESC LIMIT 5", [.. arguments, folderId])
                .Select(r => GlossaryText(db, ToMeeting(r)))]
            : [];
        List<string> recent = [.. db.Query($"SELECT * FROM meetings WHERE {before} ORDER BY meeting_date DESC, id DESC LIMIT 10", arguments)
            .Select(r => GlossaryText(db, ToMeeting(r)))];
        return new GlossaryContext(GlossaryText(db, meeting), folder, recent);
    });

    /// <summary>一場會議的標題、參加者、筆記、會議紀錄、參考文件和畫面的字、即時和正式的逐字稿</summary>
    static string GlossaryText(Db db, Meeting meeting)
    {
        var parts = new List<string> { meeting.DisplayTitle, meeting.Participants, meeting.UserNotes, meeting.DecodedNotes?.PlainText ?? "" };
        foreach (var r in db.Query("SELECT pages FROM documents WHERE meeting_id = ? ORDER BY id", meeting.Id))
            parts.AddRange(new MeetingDocument { Pages = r.Str("pages") }.PageTexts);
        parts.AddRange(db.Query("SELECT text FROM segments WHERE meeting_id = ? ORDER BY kind, seq", meeting.Id).Select(r => r.Str("text")));
        return string.Join("\n", parts.Where(p => p.Length > 0));
    }

    public void AddTerm(string term)
    {
        var trimmed = term.Trim();
        if (trimmed.Length == 0) return;
        Write(db => db.Execute("INSERT OR IGNORE INTO glossary (term, created_at) VALUES (?, ?)", trimmed, Clock.Now()));
    }

    public void DeleteTerm(long id) => Write(db => db.Execute("DELETE FROM glossary WHERE id = ?", id));

    /// <summary>改一個詞（R100、M§74，同 Mac 的 renameTerm）：改成已經有的詞時合併（刪掉這一個，群組關係搬到留下的那個，R126.7）；空的不改</summary>
    public void RenameTerm(long id, string term)
    {
        var trimmed = term.Trim();
        if (trimmed.Length == 0) return;
        Write(db =>
        {
            if (db.Scalar("SELECT id FROM glossary WHERE term = ? AND id != ?", trimmed, id) is { } other)
            {
                db.Execute("INSERT OR IGNORE INTO glossary_group_terms (group_id, term_id) SELECT group_id, ? FROM glossary_group_terms WHERE term_id = ? ORDER BY group_id",
                    Convert.ToInt64(other), id);
                db.Execute("DELETE FROM glossary WHERE id = ?", id);
            }
            else db.Execute("UPDATE glossary SET term = ? WHERE id = ?", trimmed, id);
        });
    }

    /// <summary>
    /// 一次加好幾個（R94.1、M§68，同 Mac 的 addTerms）：回傳實際加進去的個數；已經有的跳過（INSERT OR IGNORE，term 是 UNIQUE）。
    /// group 不是 null 時新加的和已經有的詞都放進這一組（R126.4、M§100.1）
    /// </summary>
    public int AddTerms(IEnumerable<string> terms, long? group = null) => Write(db =>
    {
        var added = 0;
        foreach (var term in terms)
        {
            var trimmed = term.Trim();
            if (trimmed.Length == 0) continue;
            added += db.Execute("INSERT OR IGNORE INTO glossary (term, created_at) VALUES (?, ?)", trimmed, Clock.Now());
            if (group is { } g)
                db.Execute("INSERT OR IGNORE INTO glossary_group_terms (group_id, term_id) SELECT ?, id FROM glossary WHERE term = ?", g, trimmed);
        }
        return added;
    });

    // MARK: 詞彙表的群組（M§100.1、R126，同 Mac）

    public List<GlossaryGroup> GlossaryGroups() => Read(db => db.Query("SELECT * FROM glossary_groups ORDER BY id")
        .Select(r => new GlossaryGroup(r.Long("id"), r.Str("name"), r.Str("created_at"))).ToList());

    /// <summary>詞的 id → 它在的群組 id（照群組 id 排）</summary>
    public Dictionary<long, List<long>> GlossaryMemberships() => Read(db =>
    {
        var map = new Dictionary<long, List<long>>();
        foreach (var r in db.Query("SELECT term_id, group_id FROM glossary_group_terms ORDER BY term_id, group_id"))
        {
            if (!map.TryGetValue(r.Long("term_id"), out var list)) map[r.Long("term_id")] = list = [];
            list.Add(r.Long("group_id"));
        }
        return map;
    });

    /// <summary>轉錄排序用（M§100.2）：每個詞在哪些群組；自己的詞照完全相同的字對，公司的詞沒有群組</summary>
    public List<List<long>> GlossaryGroupsOf(IReadOnlyList<string> terms)
    {
        var ids = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var t in Glossary()) if (t.Id is long id) ids.TryAdd(t.Term, id);
        var memberships = GlossaryMemberships();
        return [.. terms.Select(t => ids.TryGetValue(t, out var id) && memberships.TryGetValue(id, out var g) ? g : [])];
    }

    /// <summary>同名（不分大小寫）的已經有就回傳那一個</summary>
    public long CreateGlossaryGroup(string name)
    {
        var trimmed = name.Trim();
        return Write(db =>
        {
            if (db.Scalar("SELECT id FROM glossary_groups WHERE name = ?", trimmed) is { } existing) return Convert.ToInt64(existing);
            db.Execute("INSERT INTO glossary_groups (name, created_at) VALUES (?, ?)", trimmed, Clock.Now());
            return db.LastInsertRowId;
        });
    }

    /// <summary>跟別的群組同名（不分大小寫）時合併進那一組（同資料夾，M§92.2），回傳留下的 id</summary>
    public long RenameGlossaryGroup(long id, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return id;
        return Write(db =>
        {
            if (db.Scalar("SELECT id FROM glossary_groups WHERE name = ? AND id != ?", trimmed, id) is { } found)
            {
                var other = Convert.ToInt64(found);
                db.Execute("INSERT OR IGNORE INTO glossary_group_terms (group_id, term_id) SELECT ?, term_id FROM glossary_group_terms WHERE group_id = ? ORDER BY term_id",
                    other, id);
                db.Execute("DELETE FROM glossary_groups WHERE id = ?", id);
                return other;
            }
            db.Execute("UPDATE glossary_groups SET name = ? WHERE id = ?", trimmed, id);
            return id;
        });
    }

    /// <summary>刪掉群組（詞不刪，關係跟著刪）</summary>
    public void DeleteGlossaryGroup(long id) => Write(db => db.Execute("DELETE FROM glossary_groups WHERE id = ?", id));

    /// <summary>把詞加進（on）或移出一組</summary>
    public void SetGroup(long groupId, IEnumerable<long> terms, bool on) => Write(db =>
    {
        foreach (var term in terms)
            db.Execute(on ? "INSERT OR IGNORE INTO glossary_group_terms (group_id, term_id) VALUES (?, ?)"
                          : "DELETE FROM glossary_group_terms WHERE group_id = ? AND term_id = ?", groupId, term);
    });

    /// <summary>批次刪除（R94.3）</summary>
    public void DeleteTerms(IEnumerable<long> ids) => Write(db =>
    {
        foreach (var id in ids) db.Execute("DELETE FROM glossary WHERE id = ?", id);
    });

    static readonly Regex TitleWord = new("[A-Za-z][A-Za-z0-9.+\\-]{2,}");

    /// <summary>詞彙表建議（M§17.5、R14.5）：從參加者、改過名字的說話者、接受過的校正、中文會議標題裡的英文詞找</summary>
    public List<GlossarySuggestion> GlossarySuggestions(int limit = 12) => Read(db =>
    {
        var found = new Dictionary<string, (string Term, GlossarySuggestion.From Source, int Count)>();
        void Add(string raw, GlossarySuggestion.From source)
        {
            var term = raw.Trim();
            var length = SwiftText.Count(term);
            if (length < 2 || length > 40) return;
            var key = SwiftText.Lower(term);
            found[key] = found.TryGetValue(key, out var e) ? (e.Term, e.Source, e.Count + 1) : (term, source, 1);
        }
        // 只讀用得到的三欄：整筆會帶著會議紀錄的 JSON（M§118.1）
        var meetings = db.Query("SELECT title, participants, language FROM meetings WHERE deleted_at IS NULL")
            .Select(r => new Meeting { Title = r.Str("title"), Participants = r.Str("participants"), Language = r.Str("language") }).ToList();
        foreach (var m in meetings) foreach (var p in m.ParticipantList) Add(p, GlossarySuggestion.From.Participant);
        foreach (var r in db.Query("SELECT s.name FROM speakers s JOIN meetings m ON m.id = s.meeting_id WHERE m.deleted_at IS NULL"))
        {
            var name = r.Str("name");
            if (!SpeakerNames.IsDefault(name)) Add(name, GlossarySuggestion.From.Speaker);
        }
        foreach (var r in db.Query("SELECT suggestion FROM corrections WHERE status = 'accepted'"))
        {
            var term = r.Str("suggestion");
            if (SwiftText.Characters(term).Any(c => SwiftText.IsAscii(c) && SwiftText.IsLetter(c))) Add(term, GlossarySuggestion.From.Correction);
        }
        // 中文、日文會議標題裡的英文詞通常是產品名、專案名；英文這種用空格分詞的語言，標題就不拆了（語言檔的 spaced）
        foreach (var m in meetings.Where(m => !m.MeetingLanguage.Profile.Spaced))
            foreach (Match match in TitleWord.Matches(m.Title)) Add(match.Value, GlossarySuggestion.From.Title);
        var existing = db.Query("SELECT term FROM glossary").Select(r => SwiftText.Lower(r.Str("term"))).ToHashSet();
        var dismissed = db.Query("SELECT term FROM glossary_dismissed").Select(r => SwiftText.Lower(r.Str("term"))).ToHashSet();
        return found.Where(p => !existing.Contains(p.Key) && !dismissed.Contains(p.Key)).Select(p => p.Value)
            .OrderByDescending(v => v.Count).ThenBy(v => v.Term, SwiftText.Comparer)
            .Take(limit).Select(v => new GlossarySuggestion(v.Term, v.Source)).ToList();
    });

    public void DismissGlossarySuggestion(string term) => DismissGlossarySuggestions([term]);

    /// <summary>「全部忽略」（R160.18）：這幾個建議都不加，之後也不再建議；一次寫完</summary>
    public void DismissGlossarySuggestions(IEnumerable<string> terms) => Write(db =>
    {
        foreach (var term in terms) db.Execute("INSERT OR IGNORE INTO glossary_dismissed (term) VALUES (?)", term);
    });
}
