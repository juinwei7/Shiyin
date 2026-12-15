using System.Globalization;
using System.Text;

namespace Shiyin.Notes;

/// <summary>
/// 讀到一半的 JSON（M§136.3，同 Mac 的 PartialJSON）：回答邊產生邊顯示時，整理工具交來的是「到目前為止的 JSON 原文」。
/// 任何地方斷掉都回到目前為止的值：字串沒結束就用到目前的字；物件、陣列沒結束就用已經有的成員，還沒結束的物件加一個鍵 __partial；
/// 鍵沒有值的丟掉；結尾還在寫的數字、true／false／null 丟掉（可能還沒寫完）。
/// 值是 Dictionary&lt;string, object?&gt;、List&lt;object?&gt;、string、long、double、bool、null
/// </summary>
public static class PartialJson
{
    public const string PartialKey = "__partial";

    /// <summary>開頭不是 { 的字（OpenAI 相容 API 的圍欄、前面的說明）跳過到第一個 {；什麼都還沒有時回 null</summary>
    public static object? Parse(string text)
    {
        var start = text.IndexOf('{');
        if (start < 0) return null;
        var parser = new Parser(text, start);
        return parser.Value() is { } v ? v.Value : null;
    }

    /// <summary>Complete：值結束了沒；Incomplete 的數字、字面值不算</summary>
    readonly record struct Item(object? Value, bool Complete, bool Text);

    sealed class Parser(string s, int index)
    {
        int i = index;

        bool AtEnd => i >= s.Length;

        void SkipSpace()
        {
            while (!AtEnd && s[i] is ' ' or '\n' or '\r' or '\t') i++;
        }

        /// <summary>連一個字都還沒有時是 null</summary>
        public Item? Value()
        {
            SkipSpace();
            if (AtEnd) return null;
            return s[i] switch
            {
                '{' => Object(),
                '[' => Array(),
                '"' => String(),
                't' => Literal("true", true),
                'f' => Literal("false", false),
                'n' => Literal("null", null),
                _ => Number(),
            };
        }

        /// <summary>還沒結束的字串、物件、陣列先用；結尾還在寫的數字、字面值不算</summary>
        static bool Usable(Item item) => item.Complete || item.Text;

        Item Object()
        {
            i++;   // {
            var result = new Dictionary<string, object?>();
            while (true)
            {
                SkipSpace();
                if (AtEnd) break;
                if (s[i] == '}') { i++; return new Item(result, true, true); }
                if (s[i] == ',') { i++; continue; }
                if (s[i] != '"') break;   // 不是鍵：格式不對，停在這裡
                var key = String();
                if (!key.Complete || key.Value is not string name) break;
                SkipSpace();
                if (AtEnd || s[i] != ':') break;
                i++;
                if (Value() is not { } item) break;
                if (Usable(item)) result[name] = item.Value;
                if (!item.Complete) break;
            }
            result[PartialKey] = true;
            return new Item(result, false, true);
        }

        Item Array()
        {
            i++;   // [
            var result = new List<object?>();
            while (true)
            {
                SkipSpace();
                if (AtEnd) break;
                if (s[i] == ']') { i++; return new Item(result, true, true); }
                if (s[i] == ',') { i++; continue; }
                if (Value() is not { } item) break;
                if (Usable(item)) result.Add(item.Value);
                if (!item.Complete) break;
            }
            return new Item(result, false, true);
        }

        Item String()
        {
            i++;   // "
            var output = new StringBuilder();
            while (!AtEnd)
            {
                var c = s[i];
                if (c == '"') { i++; return new Item(output.ToString(), true, true); }
                if (c == '\\')
                {
                    // 結尾不完整的跳脫丟掉
                    if (i + 1 >= s.Length) { i = s.Length; break; }
                    var e = s[i + 1];
                    if (e == 'u')
                    {
                        if (i + 5 >= s.Length || !int.TryParse(s.AsSpan(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                        {
                            i = s.Length;
                            break;
                        }
                        i += 6;
                        // 代理對：後面接著 \uDC00～\uDFFF；還沒寫完的話這個字先不放
                        if (code is >= 0xD800 and <= 0xDBFF)
                        {
                            if (i + 5 >= s.Length) { i = s.Length; break; }
                            if (s[i] != '\\' || s[i + 1] != 'u'
                                || !int.TryParse(s.AsSpan(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var low)
                                || low is < 0xDC00 or > 0xDFFF) continue;
                            output.Append((char)code).Append((char)low);
                            i += 6;
                            continue;
                        }
                        output.Append((char)code);
                        continue;
                    }
                    output.Append(e switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', _ => e });   // \" \\ \/
                    i += 2;
                    continue;
                }
                output.Append(c);
                i++;
            }
            return new Item(output.ToString(), false, true);
        }

        Item? Literal(string word, object? value)
        {
            var n = 0;
            while (n < word.Length && i + n < s.Length)
            {
                if (s[i + n] != word[n]) { i = s.Length; return null; }
                n++;
            }
            if (n < word.Length) { i = s.Length; return new Item(null, false, false); }
            i += word.Length;
            return new Item(value, true, false);
        }

        Item? Number()
        {
            var start = i;
            while (!AtEnd && "+-0123456789.eE".Contains(s[i])) i++;
            if (i == start) { i = s.Length; return null; }
            var text = s[start..i];
            // 到結尾才停：可能還沒寫完
            if (AtEnd) return new Item(null, false, false);
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)) return new Item(whole, true, false);
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return new Item(number, true, false);
            return new Item(null, false, false);
        }
    }
}
