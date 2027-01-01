using Shiyin.Model;
using Xunit;

namespace Shiyin.Tests;

/// <summary>逐字稿一次選好幾句（R182、M§151）的規則：跟 Mac 共用標準答案；刪除、復原在 DatabaseTests、MeetingEditTests</summary>
public class SentenceSelectionTests
{
    [Fact]
    public void SameStepsAsTheMac()
    {
        var cases = Golden.Fixtures.GetProperty("selectionCases").EnumerateArray().ToList();
        var expected = Golden.ExpectedJson("util/selection.json").EnumerateArray().ToList();
        Assert.Equal(expected.Count, cases.Count);
        for (var i = 0; i < cases.Count; i++)
        {
            var listed = cases[i].GetProperty("listed").EnumerateArray().Select(x => x.GetInt64()).ToList();
            var selection = new SentenceSelection();
            var steps = new List<string>();
            foreach (var step in cases[i].GetProperty("steps").EnumerateArray())
            {
                var name = step[0].GetString()!;
                long Id() => step[1].GetInt64();
                switch (name)
                {
                    case "start": selection.Start(Id()); break;
                    case "toggle": selection.Toggle(Id()); break;
                    case "toggleEnds": selection.Toggle(Id(), endsWhenEmpty: true); break;
                    case "extend": selection.Extend(Id(), listed); break;
                    case "selectAll": selection.SelectAll(listed); break;
                    case "keep": selection.Keep(step[1].EnumerateArray().Select(x => x.GetInt64()).ToHashSet()); break;
                    default: selection.End(); break;
                }
                steps.Add($"{name} {selection.IsOn} {string.Join(",", selection.Ids.Order())}");
            }
            Assert.Equal(expected[i].GetProperty("steps").EnumerateArray().Select(s =>
                $"{s.GetProperty("step").GetString()} {s.GetProperty("on").GetBoolean()} {string.Join(",", s.GetProperty("ids").EnumerateArray())}"), steps);
        }
    }

    [Fact]
    public void CopiedLinesAreTheSameAsTheMac()
    {
        var cases = Golden.Fixtures.GetProperty("copyLinesCases").EnumerateArray().ToList();
        var expected = Golden.ExpectedJson("util/copy-lines.json").EnumerateArray().ToList();
        Assert.Equal(expected.Count, cases.Count);
        for (var i = 0; i < cases.Count; i++)
            Assert.Equal(expected[i].GetProperty("text").GetString(), SentenceSelection.Copied(
                [.. cases[i].GetProperty("lines").EnumerateArray().Select(l => (l[0].GetString(), l[1].GetString()!))], cases[i].GetProperty("colon").GetString()!));
    }
}
