using System.Text.RegularExpressions;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Notes;

/// <summary>
/// 畫面上的回答（M§111，同 Mac 的 AnswerContent）：結論、重點、照會議分組的來源。舊的存檔（沒有 points）從回答切出「- 」列點；
/// 回答裡的「【會議 N】」換成那場的標題（R139.2、R139.6）
/// </summary>
public sealed class AskAnswerContent
{
    public sealed record Point(string Text, List<int> Sources);
    public sealed record Source(int Number, AskPrompt.Citation Citation);
    public sealed record Group(long? MeetingId, string Title, string Date, List<Source> Sources);

    public string Conclusion { get; }
    public List<Point> Points { get; }
    /// <summary>舊的存檔裡列點後面的字（例如「要更精確的日期請再問一次」），放在重點下面</summary>
    public string Note { get; } = "";
    /// <summary>AI 的建議（R162.1）</summary>
    public List<string> Suggestions { get; } = [];
    public List<Group> Groups { get; } = [];
    readonly Dictionary<int, Source> byNumber = [];

    public AskAnswerContent(AskPrompt.Answer answer, Func<long, string?>? meetingTitle, Func<long, string?>? meetingDate = null)
    {
        string? Title(long id) => meetingTitle?.Invoke(id);
        if (answer.Points is { } points)
        {
            Conclusion = ReplacingMeetingNumbers(answer.Text, Title);
            Points = points.Select(p => new Point(ReplacingMeetingNumbers(p.Text, Title), p.Sources)).ToList();
        }
        else
        {
            // 舊的存檔：「- 」「• 」「* 」「・」開頭的行是列點，其他是結論
            List<string> lines = [], after = [];
            List<Point> bullets = [];
            foreach (var line in answer.Text.Split('\n'))
            {
                var trimmed = line.Trim(' ', '\t', '\r');
                var marker = new[] { "- ", "• ", "* ", "・" }.FirstOrDefault(m => trimmed.StartsWith(m, StringComparison.Ordinal));
                if (marker is not null) bullets.Add(new Point(ReplacingMeetingNumbers(trimmed[marker.Length..], Title), []));
                else if (trimmed.Length > 0) (bullets.Count == 0 ? lines : after).Add(trimmed);
            }
            Conclusion = ReplacingMeetingNumbers(string.Join("\n", lines), Title);
            Points = bullets;
            Note = ReplacingMeetingNumbers(string.Join("\n", after), Title);
        }
        Suggestions = (answer.Suggestions ?? []).Select(s => ReplacingMeetingNumbers(s, Title)).ToList();
        // 同一段原文只列一次（新的存檔 Validate 已經去重；舊的在這裡去）
        var seen = new List<AskPrompt.Citation>();
        foreach (var citation in answer.Citations)
        {
            if (seen.Contains(citation)) continue;
            seen.Add(citation);
            var source = new Source(seen.Count, citation);
            byNumber[source.Number] = source;
            var group = Groups.FirstOrDefault(g => g.MeetingId == citation.MeetingId);
            if (group is not null) group.Sources.Add(source);
            else
            {
                var id = citation.MeetingId;
                Groups.Add(new Group(id, id is long m ? Title(m) ?? L.T("會議") : L.T("會議"),
                    id is long d ? meetingDate?.Invoke(d) ?? "" : "", [source]));
            }
        }
    }

    public Source? SourceOf(int n) => byNumber.GetValueOrDefault(n);

    /// <summary>拷貝回答的純文字（R161.5、M§136.4，同 Mac 的 plainText）：結論；重點（接序號）；AI 的建議；來源（跨會議每組前面一行標題和日期）。
    /// 沒有的段落不寫；粗體的記號拿掉</summary>
    public string PlainText
    {
        get
        {
            static string Plain(string text) => text.Replace("**", "");
            var parts = new List<string>();
            if (Conclusion.Length > 0) parts.Add(Plain(Conclusion));
            if (Points.Count > 0)
                parts.Add(string.Join("\n", new[] { L.T("重點") }.Concat(Points.Select(p =>
                    "• " + Plain(p.Text) + (p.Sources.Count == 0 ? "" : " " + string.Concat(p.Sources.Select(Circled)))))));   // l10n-skip
            if (Note.Length > 0) parts.Add(Plain(Note));
            if (Suggestions.Count > 0) parts.Add(string.Join("\n", new[] { L.T("AI 的建議") }.Concat(Suggestions.Select(s => "• " + Plain(s)))));   // l10n-skip
            if (Groups.Count > 0)
            {
                var lines = new List<string> { L.T("來源") };
                foreach (var group in Groups)
                {
                    if (group.MeetingId is not null)
                        lines.Add(group.Date.Length == 0 ? group.Title : group.Title + MeetingLanguages.Ui($"（{group.Date}）", $" ({group.Date})"));   // l10n-skip
                    foreach (var source in group.Sources)
                        lines.Add($"{Circled(source.Number)} {(source.Citation.Time.Length == 0 ? "" : source.Citation.Time + " ")}{source.Citation.Quote}");
                }
                parts.Add(string.Join("\n", lines));
            }
            return string.Join("\n\n", parts);
        }
    }

    /// <summary>①～⑳，21 以上寫 (21)</summary>
    public static string Circled(int n) => n is >= 1 and <= 20 ? char.ConvertFromUtf32(0x2460 + n - 1) : $"({n})";

    static readonly Regex MeetingNumber = new(@"【會議\s*(\d+)】|【会議\s*(\d+)】|【会议\s*(\d+)】|\[Meeting\s*(\d+)\]");   // l10n-skip

    /// <summary>「【會議 74】」「[Meeting 74]」「【会議 74】」：後面已經接著那場的標題就拿掉，不然換成標題；找不到標題的不動（同 Mac）</summary>
    public static string ReplacingMeetingNumbers(string text, Func<long, string?> titles)
    {
        var result = text;
        foreach (Match match in MeetingNumber.Matches(text).Reverse())
        {
            var digits = match.Groups.Values.Skip(1).FirstOrDefault(g => g.Success)?.Value;
            if (digits is null || !long.TryParse(digits, out var id) || titles(id) is not { } title) continue;
            var end = match.Index + match.Length;
            var after = result[end..].TrimStart(' ');
            var replacement = after.StartsWith(title.Length > 8 ? title[..8] : title, StringComparison.Ordinal) ? "" : MeetingLanguages.Ui($"「{title}」", $"“{title}”");   // l10n-skip：引號
            result = result[..match.Index] + replacement + result[end..];
            if (replacement.Length == 0 && match.Index < result.Length && result[match.Index] == ' ') result = result.Remove(match.Index, 1);
        }
        return result;
    }
}
