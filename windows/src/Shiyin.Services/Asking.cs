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
/// 對會議提問（M§21.8、R19.6、D32，同 Mac 的 Asking）：不排進工作佇列，使用者在等；同時只問一題（畫面管），取消用 CancellationToken
/// </summary>
public sealed class AskService(AppDatabase db, AppSettings settings, LLMClient llm)
{
    /// <summary>跨會議時最多帶幾場會議、總共多少字</summary>
    /// <summary>匿名使用統計（design-windows §12.10）；沒給（測試）就不累計</summary>
    public UsageStats? Usage { get; init; }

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

    /// <summary>問一場會議，存進資料庫並回傳</summary>
    public async Task<QuestionRecord> AskMeeting(long id, string question, CancellationToken cancel)
    {
        using var inFlight = new InFlight(this, live: false);
        question = question.Trim();
        var meeting = db.Meeting(id) ?? throw LLMException.Failed(L.T("這場會議已經被刪除，沒辦法匯出"));
        var (provider, model) = (settings.Provider, settings.Model);
        var language = meeting.MeetingLanguage;
        var names = db.Speakers(id).ToDictionary(s => s.Idx, s => s.Name);
        var lines = db.Segments(id).Select(s => Line(s, names, language)).ToList();
        var history = db.Questions(id).TakeLast(3)
            .Select(q => AskPrompt.Answer.Decode(q.Answer) is { } a ? (q.Question, AskPrompt.HistoryText(a)) : default)
            .Where(h => h.Question is not null).ToList();
        var documents = db.Documents(id).Select(DocumentText.From).ToList();
        var prompt = AskPrompt.MeetingPrompt(meeting, meeting.DecodedNotes, lines, history, question, AskPrompt.Today(), documents);
        using var use = LLMUse.Begin(id, "ask");   // 送到雲端時帶這是哪一場的提問（M§109.7）
        var json = await llm.GenerateJson(provider, model, AskPrompt.MeetingSystem(language, documents.Count > 0), prompt, AskPrompt.MeetingFormat, cancel);
        var raw = AskPrompt.Answer.Decode(json) ?? throw LLMException.BadAnswer("JSON" + provider.BadOutputHint());
        var record = new QuestionRecord
        {
            MeetingId = id, Question = question, Answer = AskPrompt.Validate(raw, null, documents.Count > 0).JsonString(), Provider = provider.Code(),
        };
        cancel.ThrowIfCancellationRequested();
        db.SaveQuestion(record);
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
    public async Task<QuestionRecord> AskLive(long id, string question, IReadOnlyList<Recorder.LiveLine> live, CancellationToken cancel)
    {
        using var inFlight = new InFlight(this, live: true);
        question = question.Trim();
        var meeting = db.Meeting(id) ?? throw LLMException.Failed(L.T("這場會議已經被刪除，沒辦法匯出"));
        var (provider, model) = (settings.Provider, settings.Model);
        var history = db.Questions(id).Where(q => q.IsLive).TakeLast(3)
            .Select(q => AskPrompt.Answer.Decode(q.Answer) is { } a ? (q.Question, AskPrompt.HistoryText(a)) : default)
            .Where(h => h.Question is not null).ToList();
        var documents = db.Documents(id).Select(DocumentText.From).ToList();
        var prompt = AskPrompt.LivePrompt(meeting, LiveTranscript(live), db.Bookmarks(id), history, question, AskPrompt.Today(), documents);
        using var use = LLMUse.Begin(id, "ask");   // 送到雲端時帶這是哪一場的提問（M§109.7）
        var json = await llm.GenerateJson(provider, model, AskPrompt.LiveSystem(meeting.MeetingLanguage, documents.Count > 0), prompt, AskPrompt.MeetingFormat, cancel);
        var raw = AskPrompt.Answer.Decode(json) ?? throw LLMException.BadAnswer("JSON" + provider.BadOutputHint());
        var record = new QuestionRecord
        {
            MeetingId = id, Scope = AskPrompt.LiveScope, Question = question, Answer = AskPrompt.Validate(raw, null, documents.Count > 0).JsonString(),
            Provider = provider.Code(),
        };
        cancel.ThrowIfCancellationRequested();
        db.SaveQuestion(record);
        Usage?.Asked();
        return record;
    }

    /// <summary>問所有會議：抽關鍵詞 → 全文搜尋挑會議和片段 → 回答（M§21.8）。phase：問到哪一步（R133.2，在背景的執行緒呼叫）</summary>
    public async Task<QuestionRecord> AskAll(string question, AskScope scope, long? folder, CancellationToken cancel, Action<AskPhase>? phase = null)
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
        AskPrompt.Answer answer;
        if (blocks.Count == 0)
            answer = new AskPrompt.Answer(range is { } r ? L.F("%@～%@ 沒有會議，也找不到跟這個問題有關的會議。", r.From, r.To)
                                                        : L.T("找不到跟這個問題有關的會議。可以換個說法，或用會議裡實際講的詞再問一次。"),
                false, [], keywords, [], DateFrom: range?.From, DateTo: range?.To);
        else
        {
            // 3. 回答
            var json = await llm.GenerateJson(provider, model, AskPrompt.AllSystem(language), AskPrompt.AllPrompt(language, blocks, question, today),
                AskPrompt.AllFormat, cancel);
            var raw = AskPrompt.Answer.Decode(json) ?? throw LLMException.BadAnswer("JSON" + provider.BadOutputHint());
            answer = AskPrompt.Validate(raw, blocks.Select(b => b.Id).ToHashSet()) with
            {
                Keywords = keywords, MeetingIds = blocks.Select(b => b.Id).ToList(), DateFrom = range?.From, DateTo = range?.To,
            };
        }
        var record = new QuestionRecord { MeetingId = null, Scope = scope.Code(), Question = question, Answer = answer.JsonString(), Provider = provider.Code() };
        cancel.ThrowIfCancellationRequested();
        db.SaveQuestion(record);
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
