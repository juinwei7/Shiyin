using Shiyin.Notes;
using Xunit;

namespace Shiyin.Tests;

/// <summary>問會議的回答分三段（R139、M§111）：去重換序號、舊的存檔、會議編號換標題、日期範圍</summary>
public sealed class AskStructureTests
{
    [Fact]
    public void DateRangeIsRewrittenWithZeroPadding()
    {
        // 模型可能回沒補零的日期：重新寫成 YYYY-MM-DD，照字串比才對得上會議日期（同 Mac 的 dateRange）
        Assert.Equal(("2026-02-03", "2026-02-09"), AskPrompt.DateRange("2026-2-3", "2026-2-9"));
        Assert.Equal(("2026-02-03", "2026-02-09"), AskPrompt.DateRange(" 2026-02-09", "2026-2-3 "));
        Assert.Null(AskPrompt.DateRange("上週", "2026-02-09"));
        Assert.Null(AskPrompt.DateRange("", ""));
    }

    [Fact]
    public void ValidateMergesDuplicateCitationsAndRenumbersPoints()
    {
        var answer = new AskPrompt.Answer("結論", true,
        [
            new(7, "00:04", "Redis 還在測"),
            new(99, "00:10", "不在提供的會議"),
            new(7, "00:04", "Redis 還在測"),
            new(8, "00:03", "SendGrid"),
        ], Points: [new("Redis", [1, 3]), new("SendGrid", [4, 2]), new("  ", [1])]);
        var result = AskPrompt.Validate(answer, new HashSet<long> { 7, 8 });
        Assert.Equal(2, result.Citations.Count);
        Assert.Equal("00:03", result.Citations[1].Time);
        Assert.Equal(2, result.Points!.Count);
        Assert.Equal([1], result.Points[0].Sources);
        Assert.Equal([2], result.Points[1].Sources);
    }

    [Fact]
    public void OldAnswersBecomeBulletsAndMeetingNumbersBecomeTitles()
    {
        var answer = new AskPrompt.Answer("兩場會議都有提到：\n- 【會議 74】Casual Conversation：問候\n- 【會議 64】說了早安\n要更精確請再問一次。", true,
            [new(74, "01:04", "Good morning"), new(74, "01:04", "Good morning")], MeetingIds: [74, 64]);
        var titles = new Dictionary<long, string> { [74] = "Casual Conversation", [64] = "麥塊 RPG" };
        var content = new AskAnswerContent(answer, id => titles.GetValueOrDefault(id));
        Assert.Equal("兩場會議都有提到：", content.Conclusion);
        Assert.Equal(2, content.Points.Count);
        Assert.Equal("Casual Conversation：問候", content.Points[0].Text);   // 後面已經接著標題：拿掉編號
        Assert.Equal("「麥塊 RPG」說了早安", content.Points[1].Text);
        Assert.Equal("要更精確請再問一次。", content.Note);
        Assert.Single(content.Groups);
        Assert.Single(content.Groups[0].Sources);   // 同一段原文只列一次
        Assert.Equal("①", AskAnswerContent.Circled(1));
        Assert.Equal("(21)", AskAnswerContent.Circled(21));
    }

    [Fact]
    public void DateRangeNeedsTwoDatesAndSwapsReversed()
    {
        Assert.Equal(("2026-11-16", "2026-11-22"), AskPrompt.DateRange("2026-11-22", "2026-11-16"));
        Assert.Null(AskPrompt.DateRange("", ""));
        Assert.Null(AskPrompt.DateRange("上週", "2026-11-22"));
    }
}
