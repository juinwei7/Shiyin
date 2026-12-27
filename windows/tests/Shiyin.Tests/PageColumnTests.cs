using Shiyin.Model;
using Xunit;

namespace Shiyin.Tests;

/// <summary>內容欄的寬度（R175、W§11.93；同 Mac 的 PageColumnTests）</summary>
public class PageColumnTests
{
    /// <summary>內距不同的列（會議頁上方 32、逐字稿 20）加上內距後一樣寬：外緣對得齊</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(32)]
    public void RowsWithDifferentPaddingShareOuterEdge(double padding) =>
        Assert.Equal(PageColumn.MaxWidth, PageColumn.ContentWidth(1, padding) + padding * 2);

    [Fact]
    public void SameNumbersAsMac()
    {
        Assert.Equal(1000, PageColumn.MaxWidth);
        Assert.Equal(936, PageColumn.ContentWidth(1, 32));
        Assert.Equal(960, PageColumn.ContentWidth(1, 20));
    }

    /// <summary>文字放大，整欄跟著放大（一行的字數不變）；內距不放大</summary>
    [Fact]
    public void ScalesWithTextSize()
    {
        Assert.Equal(1500 - 64, PageColumn.ContentWidth(1.5, 32));
        Assert.Equal(850 - 40, PageColumn.ContentWidth(0.85, 20));
    }

    /// <summary>錄音中的標題不設上限：照舊佔滿</summary>
    [Fact]
    public void UnlimitedStaysUnlimited() =>
        Assert.Equal(double.PositiveInfinity, PageColumn.ContentWidth(1.15, 32, double.PositiveInfinity));

    /// <summary>上限比內距還小時不會變成負的（負的寬度排版會丟例外）</summary>
    [Fact]
    public void NeverNegative() => Assert.Equal(0, PageColumn.ContentWidth(1, 32, 40));
}
