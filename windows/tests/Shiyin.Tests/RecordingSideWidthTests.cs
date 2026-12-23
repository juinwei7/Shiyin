using Shiyin.Model;
using Xunit;

namespace Shiyin.Tests;

/// <summary>錄音畫面右欄的寬度（R154.7，同 Mac 的 RecordingSideWidthTests）</summary>
public sealed class RecordingSideWidthTests
{
    [Fact]
    public void Clamped()
    {
        // 最窄 260；即時逐字稿至少留 360（加 1 的分隔線）
        Assert.Equal(260, RecordingSideWidth.Clamped(100, 1100));
        Assert.Equal(739, RecordingSideWidth.Clamped(900, 1100));
        Assert.Equal(420, RecordingSideWidth.Clamped(420, 1100));
        // 還沒量到兩欄的寬度：最多一般寬
        Assert.Equal(300, RecordingSideWidth.Clamped(900, 0));
        Assert.Equal(280, RecordingSideWidth.Clamped(280, 0));
        // 視窗很窄：最寬是一般寬；逐字稿 300＋一般寬也放不下時縮到放得下（最窄 260）
        Assert.Equal(299, RecordingSideWidth.Clamped(500, 600));
        Assert.Equal(260, RecordingSideWidth.Clamped(300, 560));
        Assert.Equal(300, RecordingSideWidth.Clamped(500, 660));
    }

    [Fact]
    public void WideAndToggle()
    {
        Assert.Equal(550, RecordingSideWidth.Wide(1100));
        Assert.Equal(420, RecordingSideWidth.Wide(800));
        Assert.Equal(339, RecordingSideWidth.Wide(700));
        Assert.True(RecordingSideWidth.CanWiden(700));
        Assert.False(RecordingSideWidth.CanWiden(660));
        Assert.Equal(550, RecordingSideWidth.Toggled(300, 1100));
        Assert.Equal(550, RecordingSideWidth.Toggled(310, 1100));
        Assert.Equal(300, RecordingSideWidth.Toggled(480, 1100));
        Assert.False(RecordingSideWidth.IsWide(320));
        Assert.True(RecordingSideWidth.IsWide(321));
    }
}
