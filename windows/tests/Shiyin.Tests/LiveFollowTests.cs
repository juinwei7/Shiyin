using Shiyin.Model;
using Xunit;

namespace Shiyin.Tests;

/// <summary>錄音中的即時逐字稿跟著最新（R2.2、W§11.98）：什麼時候不跟、什麼時候再跟；數字同 Mac 的 SubtitleLineTests</summary>
public class LiveFollowTests
{
    const double Viewport = 400;
    readonly LiveFollow follow = new();
    double content = 1000;

    /// <summary>捲到離底部 up 的地方</summary>
    void At(double up) => follow.Moved(content - Viewport - up, content, Viewport);

    [Theory]
    [InlineData(30, true)]
    [InlineData(45, false)]
    public void ScrollingUpStopsFollowing(double up, bool following)
    {
        At(0);
        At(up);
        Assert.Equal(following, follow.Following);
    }

    /// <summary>一格一格捲上去（還在捲）：離開底部那一刻就不跟，這時進來的新的字不能拉回去</summary>
    [Fact]
    public void StopsWhileStillScrolling()
    {
        At(0);
        foreach (var up in new[] { 5.0, 18, 36 })
        {
            At(up);
            Assert.True(follow.Following);
        }
        At(52);
        Assert.False(follow.ShouldScroll(10_000));
        content += 60;   // 新的字進來，底部更遠
        At(130);
        Assert.False(follow.ShouldScroll(10_200));
    }

    /// <summary>字變多了還沒捲過去：不是使用者捲的，照樣跟</summary>
    [Fact]
    public void NewTextIsNotScrolling()
    {
        At(0);
        content += 200;
        At(200);
        Assert.True(follow.Following);
        At(120);   // 正在捲下去
        content += 90;
        At(210);   // 又進來一句
        Assert.True(follow.Following);
    }

    /// <summary>內容變矮（視窗變寬、辨識中的那句不見了）：位置變小也不是使用者捲的</summary>
    [Fact]
    public void ShrinkingTextIsNotScrolling()
    {
        At(0);
        content -= 100;
        At(60);
        Assert.True(follow.Following);
    }

    [Fact]
    public void ScrollingBackToTheBottomFollowsAgain()
    {
        At(0);
        At(300);
        Assert.False(follow.Following);
        At(200);   // 往下捲一點，還沒到底
        Assert.False(follow.Following);
        At(20);
        Assert.True(follow.Following);
    }

    [Fact]
    public void ResumeAndStop()
    {
        At(0);
        At(300);
        follow.Resume();
        Assert.True(follow.ShouldScroll(0));
        At(150);   // 正在捲回最底下
        Assert.True(follow.Following);
        follow.Stop();
        Assert.False(follow.Following);
    }

    /// <summary>點了回答的出處：從最底下捲上去，頭幾格還在底部附近，不能又跟起來（這時進來的字會把它拉回去）</summary>
    [Fact]
    public void JumpingUpFromTheBottomStaysStopped()
    {
        At(0);
        follow.Stop();
        foreach (var up in new[] { 8.0, 25, 39, 90, 300 })
        {
            At(up);
            Assert.False(follow.ShouldScroll(0));
        }
        At(0);   // 自己捲回最底下
        Assert.True(follow.Following);
    }

    /// <summary>往上看著，內容變矮、剛好變成在最底下（視窗變寬）：跟著最新</summary>
    [Fact]
    public void ShrinkingToTheBottomFollows()
    {
        At(0);
        At(60);
        Assert.False(follow.Following);
        content -= 100;
        At(0);
        Assert.True(follow.Following);
    }

    /// <summary>剛往上滾滾輪、畫面還沒開始動：這一下先不拉；沒有離開底部的話過一下照樣跟</summary>
    [Fact]
    public void TouchingHoldsForAMoment()
    {
        At(0);
        follow.Touched(5_000);
        Assert.False(follow.ShouldScroll(5_020));
        Assert.True(follow.Following);
        Assert.True(follow.ShouldScroll(5_300));
        follow.Touched(6_000);
        follow.Resume();   // 滾了一下又按「回到最新」：馬上回去
        Assert.True(follow.ShouldScroll(6_010));
    }
}
