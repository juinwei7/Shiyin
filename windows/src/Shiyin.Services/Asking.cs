using Shiyin.Data;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services.Capture;
using Shiyin.Text;

namespace Shiyin.Services;

/// <summary>問所有會議的範圍</summary>
public enum AskScope { All, Folder, Recent }

public static class AskScopes
{
    public static string Code(this AskScope s) => s switch { AskScope.Folder => "folder", AskScope.Recent => "recent", _ => "all" };
    public static string Label(this AskScope s) => s switch
    {
        AskScope.Folder => L.T("目前的資料夾"),
        AskScope.Recent => L.T("最近 30 天"),
        _ => L.T("所有會議"),
    };
}

/// <summary>問所有會議問到哪一步（R133.2、M§107，同 Mac 的 AskPhase）：請整理工具想要找什麼（抽關鍵詞），或用這些詞找到幾場、正在整理回答</summary>
public abstract record AskPhase
{
    public sealed record Keywords : AskPhase;
    public sealed record Answering(IReadOnlyList<string> Words, int Count) : AskPhase;
}

/// <summary>提問頁空白時可以點的例子（R160.10、M§135.4，同 Mac 的 AskSuggestions）：點了直接問</summary>
public static class AskSuggestions
{
    /// <summary>這場會議：一定有「重點」，再依紀錄裡有的段落挑（待辦、決議，還有空位時未決問題），最多 3 個</summary>
    public static List<string> ForMeeting(MeetingNotes? notes)
    {
        var list = new List<string> { L.T("這場會議的重點是什麼？") };
        if (notes?.ActionItems.Count > 0) list.Add(L.T("誰負責什麼？期限是哪一天？"));
        if (notes?.Decisions.Count > 0) list.Add(L.T("做了哪些決定？為什麼？"));
        if (list.Count < 3 && notes?.OpenQuestions.Count > 0) list.Add(L.T("還有哪些問題沒有結論？"));
        return [.. list.Take(3)];
    }

    /// <summary>所有會議：固定 3 個</summary>
    public static List<string> ForAll => [L.T("最近一週有哪些待辦？"), L.T("最近一個月做了哪些決定？"), L.T("哪些問題一直沒有結論？")];

    /// <summary>例子、「提問」不能按的原因（同 Mac：整理工具不能用、正在回答上一題）；能問時 null</summary>
    public static string? BlockedReason(string? unavailable, bool asking) =>
        unavailable ?? (asking ? L.T("正在回答上一個問題") : null);
}

/// <summary>
/// 一次提問進行中的東西（M§136.4，同 Mac 的 AskRun）：問題、要換掉的那一題、一半的回答；送出的會議、存成一題的方法由 AskService 填，
/// 停止時（SaveStopped）用。Partial 在背景的執行緒呼叫（最多每 0.15 秒一次）
/// </summary>
public sealed class AskRun
{
    public required string Question { get; init; }
    /// <summary>重新回答：換掉哪一題（問答的 id）</summary>
    public long? Replacing { get; init; }
    /// <summary>失敗後重試要用的：問所有會議的範圍、資料夾</summary>
    public AskScope Scope { get; init; }
    public long? Folder { get; init; }
    public DateTime StartedAt { get; } = DateTime.Now;
    /// <summary>一半的回答變了</summary>
    public Action<AskPrompt.Answer>? Partial { get; init; }

    volatile AskPrompt.Answer? draft;
    /// <summary>目前的一半的回答；還沒出字是 null</summary>
    public AskPrompt.Answer? Draft => draft;

    internal IReadOnlySet<long>? MeetingIds;
    internal bool DocumentCitations;
    /// <summary>存成一題之前補上的（問所有會議的關鍵詞、找到的會議、日期）</summary>
    internal Func<AskPrompt.Answer, AskPrompt.Answer> Complete = a => a;
    internal Func<AskPrompt.Answer, QuestionRecord>? Record;
    internal StreamThrottle? Throttle;
    /// <summary>存過了（回答完存的或停止時存的）：停止剛好碰上回答完時只存一次</summary>
    internal readonly Lock Gate = new();
    internal bool Saved;

    internal void Update(string json)
    {
        if (AskPrompt.PartialAnswer(json, MeetingIds, DocumentCitations) is not { } answer) return;
        draft = answer;
        Partial?.Invoke(answer);
    }
}

/// <summary>
/// 對會議提問（M§21.8、R19.6、D32，同 Mac 的 Asking）：不排進工作佇列，使用者在等；同時只問一題（畫面管），取消用 CancellationToken
/// </summary>
public sealed class AskService(AppDatabase db, AppSettings settings, LLMClient llm)
{
    /// <summary>跨會議時最多帶幾場會議、總共多少字</summary>
    /// <summary>匿名使用統計（design-windows §12.10）；沒給（測試）就不累計</summary>
    public UsageStats? Usage { get; init; }

    /// <summary>打到一半、還沒送出的問題（R160.22）</summary>
    public AskDrafts Drafts { get; } = new(db, settings);

    public const int MeetingLimit = 8;
    public const int CharacterLimit = 40_000;

    /// <summary>不能問時的原因</summary>
    public string? UnavailableReason => settings.Provider != LLMProvider.None ? settings.SummarizerProblem?.Message   // 沒登入、沒有 key…（R45.4）
        : settings.NeedsProviderSetup ? L.T("還沒設定整理工具，沒辦法提問；請到設定選擇 Claude、Codex 或 API")
        : L.T("整理工具設定為「不整理」，沒辦法提問；請到設定改成 Claude、Codex 或 API");

    static string Line(Segment s, IReadOnlyDictionary<int, string> names, MeetingLanguage language)
    {
        var speaker = s.Speaker is int i
            ? (names.TryGetValue(i, out var n) ? n : language.DefaultSpeaker(i)) + language.Text("：", ": ", "：")  // l10n-skip
            : "";
        return $"[{TimeFormat.String(s.Start)}] {speaker}{s.Text}";
    }

    /// <summary>錄音中的常用問題（R162.4，同 Mac 的 LiveAsk.quickQuestions）：按鈕上的短名字、送出的問題</summary>
    public static List<(string Label, string Question)> QuickQuestions =>
    [
        (L.T("剛剛在講什麼"), L.T("最近幾分鐘在討論什麼？重點是什麼？")),
        (L.T("決定了什麼"), L.T("到目前為止決定了什麼？還有什麼還沒定案？")),
        (L.T("幫我想一句回覆"), L.T("針對剛剛的討論，幫我想一句現在可以說的回覆。")),
        (L.T("我可以問什麼"), L.T("有哪些地方還沒講清楚、我可以提出來問？")),
    ];

    /// <summary>追問用的之前的問答（最近 3 組）：重新回答時只取那一題前面的</summary>
    static List<(string Question, string Answer)> History(IEnumerable<QuestionRecord> records, long? replacing, MeetingLanguage language) =>
        records.Where(q => replacing is not long r || (q.Id ?? 0) < r).TakeLast(3)
            .Select(q => AskPrompt.Answer.Decode(q.Answer) is { } a ? (q.Question, AskPrompt.HistoryText(a, language)) : default)
            .Where(h => h.Question is not null).ToList();

    /// <summary>送出、解析（M§136.1）：有 run.Partial 時邊產生邊顯示（節流 0.15 秒），沒有時照舊一次拿完整的</summary>
    async Task<AskPrompt.Answer> Generate(LLMProvider provider, string model, string system, string prompt, OutputFormat format, AskRun? run,
                                          CancellationToken cancel)
    {
        string json;
        if (run?.Partial is null) json = await llm.GenerateJson(provider, model, system, prompt, format, cancel);
        else
        {
            var throttle = run.Throttle = new StreamThrottle(run.Update);
            try { json = await llm.StreamJson(provider, model, system, prompt, format, throttle.Update, cancel); }
            finally { throttle.Close(); }
        }
        return AskPrompt.Answer.Decode(json) ?? throw LLMException.BadAnswer("JSON" + provider.BadOutputHint());
    }

    /// <summary>存一題：重新回答時換掉那一題（同一個 id），不然新加一題。已經按了停止（停止時存過了）時不再存，丟 OperationCanceledException</summary>
    QuestionRecord Save(QuestionRecord record, AskRun? run)
    {
        if (run is null) { db.SaveQuestion(record); return record; }
        lock (run.Gate)
        {
            if (run.Saved) throw new OperationCanceledException();
            run.Saved = true;
            if (run.Replacing is long id) db.ReplaceQuestion(id, record); else db.SaveQuestion(record);
        }
        return record;
    }

    /// <summary>
    /// 「停止」（R161.3）：已經出現的內容（結論、重點或建議）加 Stopped 存成一題；什麼都還沒有、或剛好已經回答完存好時回 null。
    /// 重新回答中停止也回 null：原本的回答留著、寫到一半的不存（成功才換掉，R161.5；2026-12-15 發版前的 code review）
    /// </summary>
    public QuestionRecord? SaveStopped(AskRun run)
    {
        run.Throttle?.Close();
        lock (run.Gate)
        {
            if (run.Saved || run.Replacing is not null || run.Draft is not { } draft || run.Record is null
                || (draft.Text.Length == 0 && (draft.Points?.Count ?? 0) == 0 && (draft.Suggestions?.Count ?? 0) == 0)) return null;
            run.Saved = true;
            var record = run.Record(run.Complete(draft with { Stopped = true }));
            db.SaveQuestion(record);
            return record;
        }
    }

    /// <summary>還沒出字就停止（問題放回輸入框）：之後回答回來也不存</summary>
    public static void Discard(AskRun run)
    {
        run.Throttle?.Close();
        lock (run.Gate) run.Saved = true;
    }

    /// <summary>問一場會議，存進資料庫並回傳；run：邊產生邊顯示、重新回答、停止時要的（沒給照舊）</summary>
    public async Task<QuestionRecord> AskMeeting(long id, string question, CancellationToken cancel, AskRun? run = null)
    {
        using var inFlight = new InFlight(this, live: false);
        question = question.Trim();
        var meeting = db.Meeting(id) ?? throw LLMException.Failed(L.T("這場會議已經被刪除，沒辦法匯出"));
        var (provider, model) = (settings.Provider, settings.Model);
        var language = meeting.MeetingLanguage;
        var names = db.Speakers(id).ToDictionary(s => s.Idx, s => s.Name);
        var lines = db.Segments(id).Select(s => Line(s, names, language)).ToList();
        var history = History(db.Questions(id), run?.Replacing, language);
        var documents = db.Documents(id).Select(DocumentText.From).ToList();
        var prompt = AskPrompt.MeetingPrompt(meeting, meeting.DecodedNotes, lines, history, question, AskPrompt.Today(), documents);
        QuestionRecord Record(AskPrompt.Answer answer) => new() { MeetingId = id, Question = question, Answer = answer.JsonString(), Provider = provider.Code() };
        if (run is not null) (run.DocumentCitations, run.Record) = (documents.Count > 0, Record);
        using var use = LLMUse.Begin(id, "ask");   // 送到雲端時帶這是哪一場的提問（M§109.7）
        var raw = await Generate(provider, model, AskPrompt.MeetingSystem(language, documents.Count > 0), prompt, AskPrompt.MeetingFormat, run, cancel);
        var record = Record(AskPrompt.Validate(raw, null, documents.Count > 0));
        cancel.ThrowIfCancellationRequested();
        Save(record, run);
        Usage?.Asked();
        return record;
    }

    // MARK: 錄音中提問（M§129、R154）

    int asking, askingLive;
    /// <summary>正在問（這場會議、所有會議、錄音中都算）：錄音中正在問時其他的提問不能送，反過來也是（M§129.1，同時只問一題）</summary>
    public bool Busy => Volatile.Read(ref asking) > 0;
    /// <summary>錄音中的提問正在回答</summary>
    public bool LiveBusy => Volatile.Read(ref askingLive) > 0;

    sealed class InFlight : IDisposable
    {
        readonly AskService owner;
        readonly bool live;
        public InFlight(AskService owner, bool live)
        {
            (this.owner, this.live) = (owner, live);
            Interlocked.Increment(ref owner.asking);
            if (live) Interlocked.Increment(ref owner.askingLive);
        }
        public void Dispose()
        {
            Interlocked.Decrement(ref owner.asking);
            if (live) Interlocked.Decrement(ref owner.askingLive);
        }
    }

    /// <summary>
    /// 錄音中不能問的原因（M§129.1，同 Mac 的 LiveAsk.unavailableReason）：即時逐字稿關著（而且沒有句子）→ 整理工具還沒設定好
    ///（同會議頁的提問，開會前就能先去設定）→ 還沒有定稿的句子；可以問是 null
    /// </summary>
    public static string? LiveUnavailableReason(bool liveTranscription, bool hasLines, string? provider)
    {
        if (!liveTranscription && !hasLines) return L.T("即時逐字稿關著，錄完才能提問");
        if (provider is not null) return provider;
        return hasLines ? null : L.T("開始說話後才能提問");
    }

    /// <summary>這場錄音現在能不能問（hasLines：錄音有沒有定稿的句子，Recorder.HasLiveLines）</summary>
    public string? LiveUnavailableReason(bool hasLines) => LiveUnavailableReason(settings.LiveTranscription, hasLines, UnavailableReason);

    /// <summary>送出的即時逐字稿（M§129.2，同 Mac 的 LiveAsk.transcript）：只有已定稿的句子（Recorder.LiveLines；還在變的那一句在 VolatileText，不送）</summary>
    public static List<string> LiveTranscript(IReadOnlyList<Recorder.LiveLine> lines) => AskPrompt.LiveLines(lines.Select(l => (l.Start, l.Text)));

    /// <summary>
    /// 錄音中問這場會議（M§129.2，同 Mac 的 askLive）：用送出時的即時逐字稿、存好的我的筆記、標記重點、參考文件、這場錄音中最近 3 組問答；
    /// 回答的格式、解析、Validate 同單場。存進 questions，scope 是 live
    /// </summary>
    public async Task<QuestionRecord> AskLive(long id, string question, IReadOnlyList<Recorder.LiveLine> live, CancellationToken cancel, AskRun? run = null)
    {
        using var inFlight = new InFlight(this, live: true);
        question = question.Trim();
        var meeting = db.Meeting(id) ?? throw LLMException.Failed(L.T("這場會議已經被刪除，沒辦法匯出"));
        var (provider, model) = (settings.Provider, settings.Model);
        var history = History(db.Questions(id).Where(q => q.IsLive), run?.Replacing, meeting.MeetingLanguage);
        var documents = db.Documents(id).Select(DocumentText.From).ToList();
        var prompt = AskPrompt.LivePrompt(meeting, LiveTranscript(live), db.Bookmarks(id), history, question, AskPrompt.Today(), documents);
        QuestionRecord Record(AskPrompt.Answer answer) =>
            new() { MeetingId = id, Scope = AskPrompt.LiveScope, Question = question, Answer = answer.JsonString(), Provider = provider.Code() };
        if (run is not null) (run.DocumentCitations, run.Record) = (documents.Count > 0, Record);
        using var use = LLMUse.Begin(id, "ask");   // 送到雲端時帶這是哪一場的提問（M§109.7）
        var raw = await Generate(provider, model, AskPrompt.LiveSystem(meeting.MeetingLanguage, documents.Count > 0), prompt, AskPrompt.MeetingFormat, run, cancel);
        var record = Record(AskPrompt.Validate(raw, null, documents.Count > 0));
        cancel.ThrowIfCancellationRequested();
        Save(record, run);
        Usage?.Asked();
        return record;
    }

    /// <summary>問所有會議：抽關鍵詞 → 全文搜尋挑會議和片段 → 回答（M§21.8）。phase：問到哪一步（R133.2，在背景的執行緒呼叫）</summary>
    public async Task<QuestionRecord> AskAll(string question, AskScope scope, long? folder, CancellationToken cancel, Action<AskPhase>? phase = null,
                                             AskRun? run = null)
    {
        using var inFlight = new InFlight(this, live: false);
        question = question.Trim();
        var (provider, model) = (settings.Provider, settings.Model);
        var language = MeetingLanguages.Interface;
        var today = AskPrompt.Today();
        phase?.Invoke(new AskPhase.Keywords());
        // 1. 抽關鍵詞；問題有時間範圍時也抽日期（R139.3）
        using var use = LLMUse.Begin(null, "ask");   // 問所有會議沒有會議編號
        var keywordsJson = await llm.GenerateJson(provider, model, AskPrompt.KeywordsSystem(language), AskPrompt.KeywordsPrompt(language, question, today),
            AskPrompt.KeywordsFormat, cancel);
        var (rawKeywords, dateFrom, dateTo) = ParseKeywords(keywordsJson, provider);
        var keywords = rawKeywords.Select(k => k.Trim()).Where(k => SwiftText.Count(k) >= 2).ToList();
        var range = AskPrompt.DateRange(dateFrom, dateTo);
        cancel.ThrowIfCancellationRequested();
        // 2. 那段期間的會議和全文搜尋，挑會議和片段
        var blocks = Blocks(keywords, scope, folder, range);
        phase?.Invoke(new AskPhase.Answering(keywords, blocks.Count));
        // 存成一題之前補上用了哪些詞、送了哪些會議、哪段期間（停止時也補）
        var ids = blocks.Select(b => b.Id).ToList();
        AskPrompt.Answer Complete(AskPrompt.Answer a) => a with { Keywords = keywords, MeetingIds = ids, DateFrom = range?.From, DateTo = range?.To };
        // 範圍是「目前的資料夾」：記下是哪個（重新回答用原本的）
        QuestionRecord Record(AskPrompt.Answer a) => new()
        {
            MeetingId = null, Scope = scope.Code(), Question = question, Provider = provider.Code(),
            Answer = (scope == AskScope.Folder ? a with { Folder = folder } : a).JsonString(),
        };
        if (run is not null) (run.MeetingIds, run.Complete, run.Record) = (ids.ToHashSet(), Complete, Record);
        AskPrompt.Answer answer;
        if (blocks.Count == 0)
            answer = Complete(new AskPrompt.Answer(range is { } r ? L.F("%@～%@ 沒有會議，也找不到跟這個問題有關的會議。", r.From, r.To)
                                                                 : L.T("找不到跟這個問題有關的會議。可以換個說法，或用會議裡實際講的詞再問一次。"), false, []));
        else
        {
            // 3. 回答（邊產生邊顯示，M§136.4）
            var raw = await Generate(provider, model, AskPrompt.AllSystem(language), AskPrompt.AllPrompt(language, blocks, question, today), AskPrompt.AllFormat,
                run, cancel);
            answer = Complete(AskPrompt.Validate(raw, ids.ToHashSet()));
        }
        var record = Record(answer);
        cancel.ThrowIfCancellationRequested();
        Save(record, run);
        Usage?.Asked();
        return record;
    }

    static (List<string> Keywords, string? DateFrom, string? DateTo) ParseKeywords(string json, LLMProvider provider)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? Text(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
            return (root.GetProperty("keywords").EnumerateArray().Select(e => e.GetString() ?? "").ToList(), Text("dateFrom"), Text("dateTo"));
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw LLMException.BadAnswer(e.Message + provider.BadOutputHint());
        }
    }

    /// <summary>問題有時間範圍（R139.3）時那段期間的會議排前面（新到舊），再補用每個關鍵詞搜尋、依命中數和日期挑的；最多 8 場。
    /// 每場帶摘要、決議、待辦和命中的段落（前後各一段），總長 40,000 字以內（同 Mac）</summary>
    public List<AskPrompt.MeetingBlock> Blocks(IReadOnlyList<string> keywords, AskScope scope, long? folder, (string From, string To)? range = null)
    {
        var hits = new Dictionary<long, List<SearchHit>>();
        foreach (var keyword in keywords)
            foreach (var hit in db.Search(keyword, 300))
                (hits.TryGetValue(hit.MeetingId, out var list) ? list : hits[hit.MeetingId] = []).Add(hit);
        var cutoff = DateText.String(DateOnly.FromDateTime(DateTime.Now.AddDays(-30)));
        // 「目前的資料夾」包含子孫資料夾的會議（R153.3）
        var folders = scope == AskScope.Folder && folder is long f ? db.LoadFolderTree().WithDescendants(f) : [];
        bool InScope(Meeting? m) => m is { DeletedAt: null } && scope switch
        {
            AskScope.Folder => m.FolderId is long id && folders.Contains(id),
            AskScope.Recent => string.CompareOrdinal(m.MeetingDate, cutoff) >= 0,
            _ => true,
        };
        var searched = hits.Select(p => (Meeting: db.Meeting(p.Key), Hits: p.Value))
            .Where(c => InScope(c.Meeting))
            .OrderByDescending(c => c.Hits.Count).ThenByDescending(c => c.Meeting!.MeetingDate, StringComparer.Ordinal).ToList();
        var candidates = new List<(Meeting? Meeting, List<SearchHit> Hits)>();
        if (range is { } r)
            candidates = db.MeetingRows()
                .Where(row => string.CompareOrdinal(row.Meeting.MeetingDate, r.From) >= 0 && string.CompareOrdinal(row.Meeting.MeetingDate, r.To) <= 0)
                .Select(row => db.Meeting(row.Id)).Where(InScope)
                .OrderByDescending(m => m!.MeetingDate, StringComparer.Ordinal).ThenByDescending(m => m!.Id ?? 0)
                .Select(m => (m, hits.TryGetValue(m!.Id ?? -1, out var list) ? list : new List<SearchHit>())).ToList();
        var picked = candidates.Select(c => c.Meeting!.Id).ToHashSet();
        candidates.AddRange(searched.Where(c => !picked.Contains(c.Meeting!.Id)));
        var blocks = new List<AskPrompt.MeetingBlock>();
        var total = 0;
        foreach (var (meeting, list) in candidates.Take(MeetingLimit))
        {
            var id = meeting!.Id!.Value;
            var language = meeting.MeetingLanguage;
            var notes = meeting.DecodedNotes;
            var summary = (notes?.Summary ?? []).Concat(notes?.Decisions ?? []).Select(x => x.Time.Length == 0 ? x.Text : $"[{x.Time}] {x.Text}")
                .Concat((notes?.ActionItems ?? []).Select(a => AskPrompt.ActionLine(a, language))).ToList();
            var segments = db.Segments(id);
            var names = db.Speakers(id).ToDictionary(s => s.Idx, s => s.Name);
            var index = new Dictionary<long, int>();
            for (var i = 0; i < segments.Count; i++) if (segments[i].Id is long sid) index.TryAdd(sid, i);
            var wanted = new SortedSet<int>();
            foreach (var hit in list.Where(h => h.Kind == SearchKind.Segment))
                if (index.TryGetValue(hit.Ref, out var i))
                    foreach (var j in new[] { i - 1, i, i + 1 }) if (j >= 0 && j < segments.Count) wanted.Add(j);
            var lines = wanted.Select(i => Line(segments[i], names, language)).ToList();
            static int Size(IEnumerable<string> items) => items.Sum(SwiftText.Count);
            if (total + Size(summary) + Size(lines) > CharacterLimit)
            {
                // 放不下整場：只放到上限為止的段落
                var room = CharacterLimit - total - Size(summary);
                if (room <= 200) break;
                var used = 0;
                lines = lines.TakeWhile(l => (used += SwiftText.Count(l)) <= room).ToList();
            }
            total += Size(summary) + Size(lines);
            blocks.Add(new AskPrompt.MeetingBlock(id, meeting.DisplayTitle, meeting.MeetingDate, summary, lines));
        }
        return blocks;
    }
}
