using System.Globalization;
using System.Text;
using Shiyin.Model;
using Shiyin.Text;

namespace Shiyin.Notes;

/// <summary>
/// 精簡逐字稿（R96、M§70、design-windows §11.29，同 Mac 的 TranscriptCleanup）：請整理工具去掉贅字、重複、說到一半改口的部分，
/// 一句一句對回原本的段落。不改意思、不摘要、不合併或拆開句子；整句都是贅字時給空字串（畫面上不顯示那一句）
/// </summary>
public static class TranscriptCleanup
{
    /// <summary>每次送出的句數（同 Mac）</summary>
    public const int ChunkSize = 120;

    /// <summary>只送每一句的文字，不送說話者的名字（GitHub #42，同 Mac）：模型看不到名字就不會把名字寫回來</summary>
    /// <summary>Simplified：這場存的是簡體（R71 的「中文的字」選簡體），比較時不分繁簡</summary>
    public sealed record Context(MeetingLanguage Language, IReadOnlyList<string> Segments, bool Simplified = false);

    /// <summary>精簡只能刪字、補標點：結果裡不是從原文來的字最多幾個（M§70）。0：一個字都不能加，多一個「不」意思就反了</summary>
    public const int MaxAdded = 0;

    /// <summary>Segment：句子在整份逐字稿裡的位置（從 0 開始）</summary>
    public sealed record Line(int Segment, string Text);

    public const string JsonSchema = """{"type":"object","additionalProperties":false,"required":["lines"],"properties":{"lines":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["segment","text"],"properties":{"segment":{"type":"integer"},"text":{"type":"string"}}}}}}""";

    /// <summary>工具說明是給模型看的，不是介面文字</summary>
    public static readonly OutputFormat Format = new(JsonSchema, "save_clean_transcript", "Save the cleaned-up transcript lines");

    /// <summary>共用別的語言那份的精調語言（粵語）最後接一段逐字稿的說明（同校正，M§41.2）</summary>
    public static string System(MeetingLanguage language)
    {
        var text = language.Prompt(SystemChinese, SystemEnglish, SystemJapanese);
        return language.Profile.TranscriptNote is { } note ? text + "\n\n" + note.Correction : text;
    }

    const string SystemChinese = """
        你是會議逐字稿的編輯。逐字稿是語音辨識自動產生的口語，你的工作是把每一句整理成好讀的版本。

        規則：
        1. 去掉贅字和口頭禪（嗯、呃、啊、那個、就是、然後、對對對這類沒有意思的用法）、重複的字詞、說到一半改口的部分（只留改口後的說法）。
        2. 不改意思、不摘要、不補沒說的內容、不翻譯；專有名詞、人名、數字、日期照原文。每一句獨立整理，不要把兩句合併或把一句拆開。
        3. 可以補上或整理標點，讓句子通順。
        4. segment 填句首的編號；整句都是贅字（例如「嗯。」「對對對。」）時 text 給空字串。
        5. 只回傳有改的句子；不用改的句子不要列。
        """;

    const string SystemEnglish = """
        You edit meeting transcripts. The transcript is spoken language produced by speech recognition; make each line easy to read.

        Rules:
        1. Remove filler words and verbal tics (um, uh, like, you know, I mean, so, when they carry no meaning), repeated words, and false starts (keep only what the speaker settled on).
        2. Do not change the meaning, summarize, add anything that wasn't said, or translate; keep names, numbers and dates as they are. Clean each line on its own; do not merge lines or split a line.
        3. You may add or fix punctuation so the line reads well.
        4. Put the number at the start of the line in "segment". If the whole line is filler (for example "Um." or "Yeah, yeah."), set "text" to an empty string.
        5. Return only the lines you changed; leave out lines that need no changes.
        """;

    const string SystemJapanese = """
        あなたは会議の文字起こしの編集者です。文字起こしは音声認識で作られた話し言葉です。各行を読みやすく整えてください。

        ルール：
        1. フィラーや口癖（えー、あのー、えっと、まあ、なんか など意味のない使い方）、繰り返し、言い直しの前半（言い直した後だけを残す）を取り除く。
        2. 意味を変えない。要約しない。言っていない内容を足さない。翻訳しない。固有名詞、人名、数字、日付は原文のまま。各行は独立して整え、行をまとめたり分けたりしない。
        3. 読みやすくなるように句読点を補ったり整えたりしてよい。
        4. segment には行頭の番号を入れる。行全体がフィラー（例：「えー。」「はいはい。」）なら text は空文字列にする。
        5. 変更した行だけを返し、変更のない行は含めない。
        """;

    /// <summary>這一批的句子 [start, end)：「[編號] 文字」</summary>
    public static string Prompt(Context c, int start, int end)
    {
        var l = c.Language;
        var lines = new List<string>
        {
            l.Prompt("逐字稿（每行開頭的數字是句子編號，segment 欄位填這個數字）：",
                "Transcript (the number at the start of each line is the line number; put it in the \"segment\" field):",
                "文字起こし（各行の先頭の数字は行番号。segment 欄にこの数字を入れる）："),  // l10n-skip
        };
        for (var i = start; i < end; i++) lines.Add($"[{i}] {c.Segments[i]}");
        return string.Join("\n", lines);
    }

    /// <summary>
    /// 丟掉不能用的句子（同 Mac）：編號不在這一批、同一句重複（留第一個）、跟原文一樣、比原文長太多（原文字數＋max(10, 20%)）、
    /// 加了原文沒有的字（超過 MaxAdded：模型在補字、改寫、翻譯，那一句照原文）。
    /// 文字去頭尾空白；空字串（整句都是贅字）留著。字數照 Swift 的字形叢集。
    /// 簡體的會議（Context.Simplified）比較時不分繁簡（R71）：存的是簡體、提示詞是繁體，模型常照繁體寫回來，只差字形不算改字
    /// （存的時候照設定轉）。繁體的會議照字比：「週」改成「周」也是改字
    /// </summary>
    public static List<Line> Validate(IEnumerable<Line> raw, Context context, int start, int end)
    {
        var seen = new HashSet<int>();
        var result = new List<Line>();
        foreach (var item in raw)
        {
            if (item.Segment < start || item.Segment >= end || !seen.Add(item.Segment)) continue;
            var original = context.Segments[item.Segment];
            // 我們自己放在行首的編號被照抄時先拿掉；其他的不去修，不合格就不用
            var text = StripEcho(SwiftText.Trim(item.Text), null, original);
            var count = SwiftText.Count(original);
            var (a, b) = context.Simplified ? (ChineseScript.ToSimplified(text), ChineseScript.ToSimplified(original)) : (text, original);
            if (a == b || SwiftText.Count(text) > count + Math.Max(10, count / 5) || AddedCount(a, b) > MaxAdded) continue;
            result.Add(new Line(item.Segment, text));
        }
        return result;
    }

    /// <summary>
    /// 結果裡有幾個字不是從原文來的（同 Mac 的 addedCount）：只看字母、數字（標點、空白、符號不算，A～Z 不分大小寫），照 Unicode 純量、
    /// 照順序對（最長共同子序列）。去贅字、補標點是 0；補了原文沒有的詞、換了說法、翻成別的語言就會有
    /// </summary>
    public static int AddedCount(string cleaned, string original)
    {
        var a = Letters(cleaned);
        var b = Letters(original);
        if (a.Count == 0 || b.Count == 0) return a.Count;
        var previous = new int[b.Count + 1];
        var current = new int[b.Count + 1];
        foreach (var x in a)
        {
            for (var j = 0; j < b.Count; j++) current[j + 1] = x == b[j] ? previous[j] + 1 : Math.Max(previous[j + 1], current[j]);
            (previous, current) = (current, previous);
        }
        return a.Count - previous[b.Count];
    }

    static List<int> Letters(string text)
    {
        var result = new List<int>(text.Length);
        // 先做 NFKC（全形半形、組合字元的寫法不同不算改字）
        foreach (var rune in text.Normalize(NormalizationForm.FormKC).EnumerateRunes())
        {
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
                    or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
                    or UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark
                    or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
                    or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber
                    or UnicodeCategory.OtherNumber:
                    result.Add(rune.Value is >= 65 and <= 90 ? rune.Value + 32 : rune.Value);
                    break;
            }
        }
        return result;
    }

    /// <summary>
    /// 開頭的「[數字]」、「說話者＋冒號」拿掉；原文本來就這樣開頭的不動。冒號全形半形都算，後面的空白一起拿掉（同 Mac 的 stripEcho）。
    /// 兩個用途：行首的編號是我們自己加的，模型照抄時拿掉（Validate）；5.5.3 以前連說話者的名字一起送，模型有時把名字寫回來
    /// （GitHub #42），那時存下來的精簡版讀出來時拿掉（StripEchoes）
    /// </summary>
    public static string StripEcho(string text, string? speaker, string original)
    {
        static string DropBlank(string s)
        {
            var i = 0;
            while (i < s.Length && (s[i] == ' ' || s[i] == '\u3000' || s[i] == '\t')) i++;
            return s[i..];
        }
        // 開頭是「[數字]」的話回傳後面的；不是就 null
        static string? AfterNumber(string s)
        {
            if (!s.StartsWith('[')) return null;
            var close = s.IndexOf(']');
            if (close < 2) return null;
            for (var i = 1; i < close; i++) if (s[i] is < '0' or > '9') return null;
            return DropBlank(s[(close + 1)..]);
        }
        // 開頭是「說話者＋冒號」的話回傳後面的
        string? AfterSpeaker(string s)
        {
            if (string.IsNullOrEmpty(speaker) || !s.StartsWith(speaker, StringComparison.Ordinal)) return null;
            var after = DropBlank(s[speaker.Length..]);
            if (after.Length == 0 || (after[0] != '：' && after[0] != ':')) return null;
            return DropBlank(after[1..]);
        }
        var rest = text;
        if (AfterNumber(rest) is { } number && AfterNumber(original) is null) rest = number;
        if (AfterSpeaker(rest) is { } spoken && AfterSpeaker(original) is null) rest = spoken;
        return rest;
    }

    /// <summary>
    /// 已經存下來的精簡版（修正前產生的）讀出來時也拿掉照抄的行首。speakerOf：這一段的說話者名字的寫法（名字、中文會議轉成簡體的名字），
    /// 沒有說話者是空的
    /// </summary>
    public static Dictionary<long, string> StripEchoes(Dictionary<long, string> lines, IEnumerable<(long Id, string Text, IReadOnlyList<string> Speakers)> segments)
    {
        if (lines.Count == 0) return lines;
        var result = new Dictionary<long, string>(lines);
        foreach (var (id, original, speakers) in segments)
        {
            if (!lines.TryGetValue(id, out var text) || text.Length == 0) continue;
            foreach (var speaker in speakers)
            {
                var cleaned = StripEcho(text, speaker, original);
                if (cleaned == text) continue;
                result[id] = cleaned;
                break;
            }
        }
        return result;
    }
}
