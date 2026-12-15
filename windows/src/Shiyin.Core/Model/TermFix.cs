using System.Globalization;

namespace Shiyin.Model;

/// <summary>
/// 在紀錄、標題改字之後，建議一起改逐字稿（R163、M§137，同 Mac 的 TermFix）：判斷改的是不是「換掉一個詞」、要建議的寫法。
/// 純函式，共用例子 shared/fixtures/term-fix.json。字照字素切（同 Swift 的 Character）
/// </summary>
public static class TermFix
{
    /// <summary>Segments：逐字稿有幾段寫成 From</summary>
    public sealed record Offer(string From, string To, int Segments);

    /// <summary>換掉的部分最多幾個字；超過改前整段的這個比例時是改寫、不算</summary>
    public const int MaxLength = 20;
    public const double MaxShare = 0.6;

    /// <summary>count：逐字稿有幾段含有這個字（規則同取代：區分大小寫、子字串）。不是「換掉一個詞」、逐字稿都找不到時回 null</summary>
    public static Offer? For(string oldText, string newText, Func<string, int> count)
    {
        var a = Elements(oldText);
        var b = Elements(newText);
        var prefix = 0;
        while (prefix < a.Count && prefix < b.Count && a[prefix] == b[prefix]) prefix++;
        var suffix = 0;
        while (suffix < a.Count - prefix && suffix < b.Count - prefix && a[a.Count - 1 - suffix] == b[b.Count - 1 - suffix]) suffix++;
        var from = a.GetRange(prefix, a.Count - suffix - prefix);
        var to = b.GetRange(prefix, b.Count - suffix - prefix);
        // 只加字、只刪字、換行、太長、改寫都不算
        if (from.Count == 0 || to.Count == 0 || from.Count > MaxLength || to.Count > MaxLength
            || from.Any(IsNewline) || to.Any(IsNewline) || from.Count > a.Count * MaxShare) return null;
        var before = a.GetRange(0, prefix);
        var after = a.GetRange(a.Count - suffix, suffix);
        // 英文、數字：前後緊接著的也是英文字母或數字時擴到整個單字
        if (IsWordChar(from[0]) || IsWordChar(to[0]) || IsWordChar(from[^1]) || IsWordChar(to[^1]))
        {
            var left = string.Concat(Enumerable.Reverse(before).TakeWhile(IsWordChar).Reverse());
            var right = string.Concat(after.TakeWhile(IsWordChar));
            var word = left + string.Concat(from) + right;
            var found = count(word);
            return found > 0 ? new Offer(word, left + string.Concat(to) + right, found) : null;
        }
        // 中文：換掉兩個字以上時它本身就是詞，直接用；只差一個字時往前後帶字（前後各一、只帶前、只帶後），帶的字要是字母或數字
        var l = before.Count > 0 && IsLetter(before[^1]) ? before[^1] : null;
        var r = after.Count > 0 && IsLetter(after[0]) ? after[0] : null;
        var candidates = new List<(string Left, string Right)>();
        if (from.Count >= 2) candidates.Add(("", ""));
        else
        {
            if (l is not null && r is not null) candidates.Add((l, r));
            if (l is not null) candidates.Add((l, ""));
            if (r is not null) candidates.Add(("", r));
        }
        foreach (var (left, right) in candidates)
        {
            var word = left + string.Concat(from) + right;
            var found = count(word);
            if (found > 0) return new Offer(word, left + string.Concat(to) + right, found);
        }
        return null;
    }

    static List<string> Elements(string text)
    {
        var list = new List<string>();
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext()) list.Add(e.GetTextElement());
        return list;
    }

    static bool IsNewline(string s) => s.Contains('\n') || s.Contains('\r');

    /// <summary>英文字母、數字（ASCII）：擴到整個單字用</summary>
    static bool IsWordChar(string s) => s.Length == 1 && char.IsAscii(s[0]) && char.IsLetterOrDigit(s[0]);

    /// <summary>字母、數字（含中文）：中文往前後帶的字要是這種，標點、空白不帶</summary>
    static bool IsLetter(string s) => char.IsLetterOrDigit(s, 0);
}
