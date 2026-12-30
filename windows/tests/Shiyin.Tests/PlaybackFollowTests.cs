using Shiyin.Model;
using Xunit;

namespace Shiyin.Tests;

/// <summary>播放跟隨（R20.3.2、M§21.12、W§11.97）：每 0.2 秒看一次，什麼時候捲過去、什麼時候出現「回到播放位置」</summary>
public class PlaybackFollowTests
{
    readonly PlaybackFollow follow = new();
    /// <summary>畫面上看得到的第一句、最後一句；清單裡有 1～100 句</summary>
    (long First, long Last) screen = (1, 5);
    HashSet<long> hidden = [];
    long now = 1000;

    bool? Shown(long id) => id is < 1 or > 100 || hidden.Contains(id) ? null : id >= screen.First && id <= screen.Last;

    /// <summary>過 0.2 秒；playing 是正在播的那一句</summary>
    bool Tick(long? playing, bool jumped = false)
    {
        now += 200;
        return follow.Step(now, playing, jumped, Shown);
    }

    /// <summary>Player 跳了幾次、最後一次跳到幾秒</summary>
    int seeks;
    double sought;

    void Seek(double target) => (seeks, sought) = (seeks + 1, target);

    /// <summary>過 0.2 秒：播放時間是 time、那時是哪一句</summary>
    bool Jumped(long? id, double time) => follow.Jumped(now += 200, id, time, seeks, sought);

    /// <summary>同 TranscriptTab.Follow 的一次：先看有沒有跳、再看要不要捲</summary>
    bool Poll(long? id, double time)
    {
        var jumped = Jumped(id, time);
        return follow.Step(now, id, jumped, Shown);
    }

    /// <summary>同一句播一陣子</summary>
    void Stay(long id, int ticks = 5)
    {
        for (var i = 0; i < ticks; i++) Assert.False(Tick(id));
    }

    [Fact]
    public void FollowsWhilePlayingSentenceIsOnScreen()
    {
        Assert.True(Tick(1));
        Stay(1);
        for (long id = 2; id <= 6; id++)
        {
            Assert.True(Tick(id));   // 第 6 句還在畫面下面：上一句看得到，照樣捲過去
            Assert.False(follow.Away);
        }
        screen = (2, 6);
        Stay(6);
        Assert.False(follow.Away);
    }

    /// <summary>捲走：同一句還在播就出現按鈕（長的句子不用等到下一句，GitHub #68），之後換句都不拉回來</summary>
    [Fact]
    public void ScrollingAwayStopsFollowing()
    {
        Assert.True(Tick(3));
        Stay(3);
        screen = (40, 45);
        Assert.False(Tick(3));
        Assert.True(follow.Away);
        for (long id = 4; id < 40; id++)
        {
            Assert.False(Tick(id));
            Assert.True(follow.Away);
        }
        // 播到畫面上的這幾句了：自己接回來跟
        Assert.True(Tick(40));
        Assert.False(follow.Away);
        Stay(40);
        Assert.True(Tick(41));
    }

    [Fact]
    public void ScrollingBackResumes()
    {
        Tick(3);
        Stay(3);
        screen = (40, 45);
        Tick(3);
        Assert.True(follow.Away);
        screen = (2, 7);
        Assert.False(Tick(3));
        Assert.False(follow.Away);
        Assert.True(Tick(4));
    }

    /// <summary>按「回到播放位置」、換了播放位置（還是同一句也算）：捲過去、按鈕收起來</summary>
    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    [InlineData(true, 80)]
    public void ReturningOrSeekingResumes(bool seek, long id)
    {
        Tick(3);
        Stay(3);
        screen = (40, 45);
        Tick(3);
        Assert.True(follow.Away);
        if (!seek) follow.Return(now);
        Assert.True(Tick(id, jumped: seek));
        Assert.False(follow.Away);
        // 捲過去、清單排好之前不判斷：不會閃一下按鈕
        Assert.False(Tick(id));
        Assert.False(follow.Away);
        screen = (id - 2, id + 2);
        Stay(id);
        Assert.False(follow.Away);
    }

    /// <summary>按了時間點，MediaPlayer 晚一點才開始播（中間是「緩衝中」）：開始播時才捲過去</summary>
    [Fact]
    public void SeekWaitsForPlaybackToStart()
    {
        Tick(3);
        Stay(3);
        screen = (40, 45);
        Tick(3);
        Assert.False(Tick(null, jumped: true));
        Assert.False(follow.Away);
        Assert.False(Tick(null));
        Assert.True(Tick(80));
        Assert.False(follow.Away);
    }

    /// <summary>暫停時換了位置、過一陣子才按播放：看不到正在播的那一句就出現按鈕，不拉走（同 Mac）</summary>
    [Fact]
    public void SeekWhilePausedDoesNotPullLater()
    {
        Tick(3);
        Stay(3);
        Tick(null, jumped: true);
        for (var i = 0; i < 20; i++) Tick(null);
        screen = (40, 45);
        Assert.False(Tick(80));
        Assert.True(follow.Away);
    }

    /// <summary>暫停時捲到別的地方，再按播放：出現按鈕</summary>
    [Fact]
    public void ScrollingWhilePausedShowsTheButton()
    {
        Tick(3);
        Stay(3);
        Tick(null);
        Assert.False(follow.Away);
        screen = (40, 45);
        Tick(null);
        Assert.False(follow.Away);   // 沒在播，沒有東西可以回去
        Assert.False(Tick(3));
        Assert.True(follow.Away);
    }

    /// <summary>改字（playing 是 null）：本來在跟的改完照樣跟；本來就捲走的改完不拉走，就算改完清單重排過</summary>
    [Fact]
    public void EditingKeepsWhatItWas()
    {
        Tick(3);
        Stay(3);
        Tick(null);
        follow.Relayout(now);
        Assert.True(Tick(9));   // 播到畫面外了，上一次跟的那一句還在畫面上
        Assert.False(follow.Away);

        screen = (40, 45);
        Stay(9);
        Tick(9);
        Assert.True(follow.Away);
        Tick(null);
        Assert.False(follow.Away);
        follow.Relayout(now);
        Assert.False(Tick(12));
        Assert.True(follow.Away);
    }

    /// <summary>不是使用者捲的（打開「我的筆記」、改視窗大小、換文字大小）：正在播的那一句被擠出畫面，照樣跟；已經捲走的照舊不跟</summary>
    [Fact]
    public void RelayoutKeepsFollowing()
    {
        Tick(5);
        Stay(5);
        screen = (1, 4);
        follow.Relayout(now);
        Assert.True(Tick(5));
        Assert.False(follow.Away);

        screen = (40, 45);
        Stay(5);
        Tick(5);
        Assert.True(follow.Away);
        follow.Relayout(now);
        Assert.False(Tick(5));
        Assert.True(follow.Away);
    }

    /// <summary>說話者篩選、精簡版藏起來的那幾句：沒有按鈕、不捲；下一句有列的照原本的</summary>
    [Fact]
    public void HiddenSentencesAreSkipped()
    {
        hidden = [6, 7];
        Tick(5);
        Stay(5);
        Assert.False(Tick(6));
        Assert.False(Tick(7));
        Assert.False(follow.Away);
        Assert.True(Tick(8));   // 第 8 句緊接在第 5 句下面，剛好在畫面外

        screen = (40, 45);
        Stay(8);
        Tick(8);
        Assert.True(follow.Away);
        hidden = [9];
        Assert.False(Tick(9));
        Assert.False(follow.Away);
        Assert.False(Tick(10));
        Assert.True(follow.Away);
        // 換了篩選，上一次跟的那一句不在清單裡了：照原本的（捲走的不拉回來）
        hidden = [10];
        Assert.False(Tick(11));
        Assert.True(follow.Away);
    }

    /// <summary>跳到藏起來的句子：播到列著的那一句再捲過去，中間隔多久都一樣（同 Mac）</summary>
    [Fact]
    public void SeekingToAHiddenSentenceWaitsForAListedOne()
    {
        Tick(3);
        Stay(3);
        hidden = [70, 71];
        Assert.False(Tick(70, jumped: true));
        Stay(70, 12);
        Stay(71, 12);
        Assert.False(follow.Away);
        Assert.True(Tick(72));
        Assert.False(follow.Away);
    }

    [Fact]
    public void NewMeetingStartsOver()
    {
        Tick(3);
        Stay(3);
        screen = (40, 45);
        Tick(3);
        Assert.True(follow.Away);
        follow.Reset();
        Assert.False(follow.Away);
        Assert.True(Tick(1));
    }

    /// <summary>換了播放位置，還是播到下一句</summary>
    [Fact]
    public void JumpedTellsSeekingFromPlayingOn()
    {
        Assert.True(Jumped(1, 0));       // 第一次
        Assert.False(Jumped(1, 0.2));
        Assert.False(Jumped(2, 0.4));    // 播到下一句
        // 跳到別的地方：MediaPlayer 還沒到新的位置（讀到的還是舊的）先不算
        Seek(60);
        Assert.False(Jumped(2, 0.6));
        Assert.True(Jumped(30, 60.1));
        Assert.False(Jumped(30, 60.3));
        // 跳到正在播的同一句
        Seek(60);
        Assert.True(Jumped(30, 60.1));
        Assert.False(Jumped(30, 60.3));
        // 畫面卡了三秒：還是同一句就不算，換了句算
        Assert.False(Jumped(30, 63.3));
        Assert.True(Jumped(32, 66.3));
        // 播完按播放從頭來（沒有經過 Seek）
        Assert.True(Jumped(1, 0));
        // 跳到最後面，播放器停在結尾
        Seek(210);
        Assert.True(Jumped(100, 200));
        // 換了會議
        follow.Reset();
        Assert.True(Jumped(1, 0.2));
    }

    /// <summary>在「紀錄」分頁跳過、切過來時已經播過去了：之後剛好播到那個時間（換了一場、從頭再播）不能算跳過去</summary>
    [Fact]
    public void SeeksElsewhereAreForgotten()
    {
        Jumped(1, 0);
        Seek(100);
        now += 30_000;
        Assert.True(Jumped(60, 130));     // 剛切回這一頁
        Assert.False(Jumped(60, 130.2));
        follow.Reset();
        Assert.True(Jumped(1, 0));
        for (var t = 0.2; t < 110; t += 0.2) Assert.False(Jumped(1 + (long)t / 5, t));
    }

    /// <summary>錄音壓縮好換檔案：重新載入時會歸零一下，再接回原本的位置，捲走的不拉回來</summary>
    [Fact]
    public void ReplacingTheAudioKeepsThePlace()
    {
        Assert.True(Poll(3, 12));
        Stay(3);
        screen = (40, 45);
        Assert.False(Poll(3, 13));
        Assert.True(follow.Away);
        Assert.False(Poll(null, 0));
        Assert.False(follow.Away);
        Assert.False(Poll(3, 13.2));
        Assert.False(Poll(4, 14));
        Assert.True(follow.Away);
    }

    /// <summary>點出處、「跳到第一處」：帶過去看的那一句不能馬上又被拉走，就算清單剛重排過（取消了說話者篩選）、剛切到這一頁</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LookingElsewhereStays(bool fromAnotherTab)
    {
        Poll(3, 12);
        Stay(3);
        if (fromAnotherTab) now += 30_000;
        else follow.Relayout(now);
        follow.Look(now, seeks);
        follow.Relayout(now);
        screen = (40, 45);
        var time = fromAnotherTab ? 42 : 12.0;
        for (long id = fromAnotherTab ? 9 : 3; id < 14; id++)
        {
            Assert.False(Poll(id, time += 0.2));
            Assert.False(Poll(id, time += 0.2));
        }
        Assert.True(follow.Away);
        // 播到畫面上的這幾句了：接著跟
        Assert.True(Poll(40, time + 0.2));
    }

    /// <summary>帶過去看的地方，正在播的那一句也在畫面上：接著跟，按鈕不會閃一下</summary>
    [Fact]
    public void LookingNearbyKeepsFollowing()
    {
        Tick(3);
        Stay(3);
        follow.Look(now, seeks);
        for (var i = 0; i < 5; i++)
        {
            Assert.False(Tick(3));
            Assert.False(follow.Away);
        }
        Assert.True(Tick(4));
    }

    /// <summary>搜尋結果點進來：看那一句，接著跳到那一句的時間；過一陣子才按播放的，照平常捲過去</summary>
    [Fact]
    public void SeekingAfterLookingCounts()
    {
        Poll(3, 12);
        follow.Look(now, seeks);
        Seek(160);
        Assert.False(Poll(3, 12.2));
        Assert.True(Poll(40, 160));

        follow.Reset();
        follow.Look(now, seeks);
        now += 10_000;
        Assert.True(Poll(1, 0));
    }

    [Theory]
    [InlineData(0, 40, 400, true)]
    [InlineData(-28, 40, 400, true)]      // 上面露出三成
    [InlineData(-30, 40, 400, false)]
    [InlineData(388, 40, 400, true)]      // 下面露出三成
    [InlineData(390, 40, 400, false)]
    [InlineData(-900, 40, 400, false)]
    [InlineData(-300, 2000, 400, true)]   // 比畫面高的長句
    [InlineData(-1950, 2000, 400, false)]
    [InlineData(0, 0, 400, false)]        // 還沒排好
    [InlineData(0, 40, 0, false)]
    public void ShownMeansAtLeastThirtyPercent(double top, double height, double viewport, bool shown) =>
        Assert.Equal(shown, PlaybackFollow.IsShown(top, height, viewport));
}
