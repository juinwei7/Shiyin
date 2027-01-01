namespace Shiyin.Transcribe;

/// <summary>
/// 一句裡的某個字大約在第幾秒（R183、M§152）：不存每個字的時間，按下去時用那一句的聲音估。
/// 規則、數字同 Mac 的 WordTiming（標準答案 pipeline/word-times.json）；音量用 float 算，結果才會一樣
/// </summary>
public static class WordTiming
{
    /// <summary>提早這麼多開始播：估的差多半在這之內，晚了那個字的開頭會被切掉，早一點只是多聽到前一兩個字</summary>
    public const double Lead = 0.35;
    /// <summary>每 10 毫秒的音量，連續這麼多格（0.25 秒）安靜才算停頓：字和字中間、塞音前面本來就有一點空</summary>
    const int ShortestPause = 25;
    /// <summary>算有聲音：比這一句大聲的地方（第 90 百分位）小不到 20 dB，而且比最安靜的地方（第 5 百分位）大 6 dB 以上</summary>
    const float BelowLoud = 20, AboveQuiet = 6;

    /// <summary>第 at 個字（UTF-16 的位置）從這一句開始之後幾秒開始播。levels：這一句每 10 毫秒的音量（dB），讀不到就給空的，只照字數分</summary>
    public static double Start(int at, string text, double duration, float[] levels)
    {
        var part = Fraction(text, at);
        return part <= 0 || duration <= 0 ? 0 : Math.Max(0, Time(part, duration, levels) - Lead);
    }

    /// <summary>說了 part（0～1）這麼多的時候是第幾秒：只數有聲音的地方；剛好落在停頓上時取停頓之後</summary>
    static double Time(double part, double duration, float[] levels)
    {
        if (Talking(levels) is not { } talking) return duration * part;
        var target = part * talking.Count(on => on);
        var passed = 0;
        for (var i = 0; i < talking.Length; i++)
        {
            if (!talking[i]) continue;
            if (passed + 1 > target) return Math.Min(duration, i / 100.0);
            passed++;
        }
        return duration * part;
    }

    /// <summary>at 前面的字佔整句多少（照每個字大約說多久）。點在英文單字、數字中間時從那個單字的開頭算</summary>
    public static double Fraction(string text, int at)
    {
        var end = WordStart(text, Math.Clamp(at, 0, text.Length));
        var total = Weight(text);
        return total > 0 ? Weight(text.AsSpan(0, end)) / total : 0;
    }

    /// <summary>往回找到英文單字、數字的開頭；中文、日文一個字就是一個字</summary>
    static int WordStart(string text, int at)
    {
        if (at >= text.Length) return at;
        if (char.IsLowSurrogate(text[at]) && at > 0) at--;
        while (at > 0 && IsPartOfWord(text[at]) && IsPartOfWord(text[at - 1])) at--;
        return at;
    }

    static bool IsPartOfWord(char c) => Weight(c) is > 0 and < 1;

    static double Weight(ReadOnlySpan<char> text)
    {
        var sum = 0.0;
        foreach (var c in text) sum += Weight(c);
        return sum;
    }

    /// <summary>一個字大約說多久（中文一個字是 1）：數字、英文字母比較短，標點、空白不佔時間。罕用字（兩個一組）前半算 1、後半算 0</summary>
    static double Weight(char c) => c switch
    {
        (>= '\u3400' and <= '\u9FFF') or (>= '\u3041' and <= '\u30FF') or (>= '\uAC00' and <= '\uD7A3') or (>= '\uF900' and <= '\uFAFF')
            or (>= '\uD840' and <= '\uD88F') => 1,   // 漢字、假名、韓文、罕用字的前半
        (>= '0' and <= '9') or (>= '\uFF10' and <= '\uFF19') => 0.8,
        (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '\u00C0' and <= '\u024F') or (>= '\uFF21' and <= '\uFF3A') or (>= '\uFF41' and <= '\uFF5A') => 0.28,
        _ => 0,
    };

    /// <summary>每一格有沒有聲音；太短、幾乎沒有聲音（分不出來）是 null</summary>
    static bool[]? Talking(float[] levels)
    {
        if (levels.Length < 5) return null;
        // 前後各 2 格的平均：一格一格的音量跳得很厲害
        var smooth = new float[levels.Length];
        for (var i = 0; i < levels.Length; i++)
        {
            int from = Math.Max(0, i - 2), to = Math.Min(levels.Length - 1, i + 2);
            var sum = 0f;
            for (var k = from; k <= to; k++) sum += levels[k];
            smooth[i] = sum / (to - from + 1);
        }
        var sorted = smooth.Order().ToArray();
        var threshold = Math.Max(Percentile(sorted, 0.9) - BelowLoud, Percentile(sorted, 0.05) + AboveQuiet);
        var on = smooth.Select(level => level >= threshold).ToArray();
        if (on.Count(x => x) < 0.15 * on.Length) return null;
        // 太短的安靜不算停頓（最前面、最後面的不管多短都算）
        for (var i = 0; i < on.Length;)
        {
            if (on[i])
            {
                i++;
                continue;
            }
            var first = i;
            while (i < on.Length && !on[i]) i++;
            if (first > 0 && i < on.Length && i - first < ShortestPause) Array.Fill(on, true, first, i - first);
        }
        return on;
    }

    static float Percentile(float[] sorted, double p)
    {
        var at = p * (sorted.Length - 1);
        var low = (int)at;
        var high = Math.Min(low + 1, sorted.Length - 1);
        return sorted[low] + (sorted[high] - sorted[low]) * (float)(at - low);
    }
}
