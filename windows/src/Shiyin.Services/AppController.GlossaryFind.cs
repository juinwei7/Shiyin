using Shiyin.Localization;
using Shiyin.Notes;

namespace Shiyin.Services;

/// <summary>詞彙頁「找或新增」的框（R138.2、M§110，同 Mac 的 Store/GlossaryFind.swift）：打字篩選，Enter 加入新的詞、已經有的選到它</summary>
public sealed partial class AppController
{
    /// <summary>框下面那一行：按 Enter 會做什麼；框是空的時沒有</summary>
    public string? GlossaryFindHint(string text)
    {
        var terms = GlossaryInput.Split(text);
        if (terms.Count == 0) return null;
        var glossary = Db.Glossary();
        var existing = glossary.Select(t => t.Term.ToLowerInvariant()).ToHashSet();
        var fresh = terms.Where(t => !existing.Contains(t.ToLowerInvariant())).ToList();
        if (fresh.Count == 0)
            return terms.Count == 1 ? L.F("已經有「%@」，按 Enter 選到它", Spelling(glossary, terms[0]))
                : L.F("這 %lld 個都已經有了，按 Enter 選到它們", (long)terms.Count);
        var add = fresh.Count == 1 ? L.F("按 Enter 加入「%@」", fresh[0]) : L.F("按 Enter 加入 %lld 個詞", (long)fresh.Count);
        var skipped = terms.Count - fresh.Count;
        return skipped > 0 ? add + L.F("（已經有 %lld 個，會跳過）", (long)skipped) : add;
    }

    /// <summary>這個詞是不是框裡打的字要找的（打了好幾個詞時，含其中一個就算）</summary>
    public static bool GlossaryMatches(string term, string query)
    {
        var terms = GlossaryInput.Split(query);
        var words = terms.Count > 1 ? terms : [query.Trim()];
        return words.Any(w => w.Length > 0 && term.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 按 Enter：有新的詞就加進去（看著群組時放進那一組）；回傳要選到的詞和要捲過去的那一個。
    /// 只加一個、或全部都已經有時選到它們；一次加好幾個時不選（整張清單都選起來太重），只捲到第一個
    /// </summary>
    public (List<long> Select, long? ScrollTo) SubmitGlossaryFind(string text, long? group)
    {
        var terms = GlossaryInput.Split(text);
        if (terms.Count == 0) return ([], null);
        var before = Db.Glossary();
        var existing = before.Select(t => t.Term.ToLowerInvariant()).ToHashSet();
        var wanted = terms.Select(t => t.ToLowerInvariant()).ToHashSet();
        var beforeIds = before.Select(t => t.Id).OfType<long>().ToHashSet();
        var hasFresh = terms.Any(t => !existing.Contains(t.ToLowerInvariant()));
        if (hasFresh) AddTerms(text, group);
        var after = Db.Glossary();
        var added = after.Where(t => t.Id is long id && !beforeIds.Contains(id)).Select(t => t.Id!.Value).ToList();
        var matched = after.Where(t => wanted.Contains(t.Term.ToLowerInvariant())).Select(t => t.Id).OfType<long>().ToList();
        if (!hasFresh) Notice?.Invoke(L.F("已經有「%@」", Spelling(after, terms[0])));
        var select = added.Count == 0 ? matched : added.Count == 1 ? added : [];
        var target = added.Count == 0 ? matched : added;
        return (select, target.Count > 0 ? target[0] : null);
    }

    /// <summary>詞彙表裡的寫法（打「redis」時寫「Redis」）</summary>
    static string Spelling(List<Model.GlossaryTerm> glossary, string text) =>
        glossary.FirstOrDefault(t => string.Equals(t.Term, text, StringComparison.OrdinalIgnoreCase))?.Term ?? text;
}
