using System.Text.Json;
using Shiyin.Model;
using Xunit;

namespace Shiyin.Tests;

/// <summary>在紀錄、標題改字之後建議一起改逐字稿（R163、M§137）：照跟 Mac 共用的例子（shared/fixtures/term-fix.json）</summary>
public sealed class TermFixTests
{
    [Fact]
    public void OffersMatchFixture()
    {
        var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(Golden.Root, "..", "fixtures", "term-fix.json"))).RootElement;
        foreach (var item in root.GetProperty("cases").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString();
            var transcript = item.GetProperty("transcript").EnumerateArray().Select(x => x.GetString()!).ToList();
            var got = TermFix.For(item.GetProperty("old").GetString()!, item.GetProperty("new").GetString()!,
                word => transcript.Count(line => line.Contains(word, StringComparison.Ordinal)));
            var want = item.GetProperty("expected");
            if (want.ValueKind == JsonValueKind.Null) Assert.True(got is null, name);
            else Assert.Equal(new TermFix.Offer(want.GetProperty("from").GetString()!, want.GetProperty("to").GetString()!, want.GetProperty("segments").GetInt32()), got);
        }
    }
}
