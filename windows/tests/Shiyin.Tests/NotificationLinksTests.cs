using Shiyin.Services;
using Xunit;
using Link = Shiyin.Services.NotificationLinks.Link;

namespace Shiyin.Tests;

/// <summary>通知的 shiyin: 網址（design-windows §12.2、D62）：會改變狀態的動作要權杖</summary>
public sealed class NotificationLinksTests
{
    [Fact]
    public void OpensMeeting()
    {
        var links = new NotificationLinks();
        Assert.Equal(new Link.Open(12), links.Parse(NotificationLinks.OpenMeeting(12)));
        Assert.Equal(new Link.Open(null), links.Parse("shiyin:open"));
        Assert.Equal(new Link.Open(null), links.Parse("shiyin:open?meeting=abc"));
        Assert.Equal(new Link.Open(null), links.Parse("shiyin:open?meeting=-3"));
        // 本地 MCP 的會議連結（M§44.5）：shiyin://open，可以帶秒數
        Assert.Equal(new Link.Open(42, 320), links.Parse("shiyin://open?meeting=42&t=320"));
        Assert.Equal(new Link.Open(42), links.Parse("shiyin://open?meeting=42"));
        Assert.Equal(new Link.Open(42, 0), links.Parse("shiyin://open?meeting=42&t=-5"));
        Assert.Equal(new Link.Open(42), links.Parse("shiyin://open?meeting=42&t=abc"));
        Assert.Equal(new Link.Open(null), links.Parse("shiyin://open?t=5"));
    }

    /// <summary>分享的通知（R125.5）：打開「與我分享」的那一場；id 不是 32 個十六進位字時只打開主視窗</summary>
    [Fact]
    public void OpensSharedMeeting()
    {
        var links = new NotificationLinks();
        Assert.Equal(new Link.OpenShare("a5e7e310b4ea9ff95109b5b46dab6b74"), links.Parse(NotificationLinks.OpenShare("a5e7e310b4ea9ff95109b5b46dab6b74")));
        Assert.Equal(new Link.OpenShare("a5e7e310b4ea9ff95109b5b46dab6b74"), links.Parse("shiyin:open?share=A5E7E310B4EA9FF95109B5B46DAB6B74"));
        Assert.Equal(new Link.Open(null), links.Parse("shiyin:open?share=a5e7"));
        Assert.Equal(new Link.Open(12), links.Parse("shiyin:open?share=x&meeting=12"));
    }

    /// <summary>公告的通知（R146.5、M§123.2）：打開動態、展開那一條；動態的 id 有空白、網址、信箱，原樣帶回來</summary>
    [Fact]
    public void OpensActivity()
    {
        var links = new NotificationLinks();
        const string id = "announcement https://shiyin.example.com/base amy+test@example.com a_8f2c&x=1";
        Assert.Equal(new Link.OpenActivity(id), links.Parse(NotificationLinks.OpenActivity(id)));
        Assert.Equal(new Link.OpenActivity(null), links.Parse("shiyin:open?activity="));
    }

    [Fact]
    public void PromptNeedsThisRunsToken()
    {
        var links = new NotificationLinks();
        Assert.Equal(new Link.Prompt("start", "zoom"), links.Parse(links.Prompt("start", "zoom")));
        Assert.Equal(new Link.Prompt("mute", "ms teams"), links.Parse(links.Prompt("mute", "ms teams")));
        // 網頁裡的連結、上次啟動留下的通知：只打開主視窗
        Assert.Equal(new Link.Open(null), links.Parse("shiyin:prompt?action=start&app=zoom"));
        Assert.Equal(new Link.Open(null), links.Parse(new NotificationLinks().Prompt("start", "zoom")));
        Assert.Equal(new Link.Open(null), links.Parse($"shiyin:prompt?action=delete&app=zoom&token={links.Token}"));
        Assert.Equal(new Link.Open(null), links.Parse($"shiyin:prompt?action=start&token={links.Token}"));
    }

    [Fact]
    public void IgnoresOtherArguments()
    {
        var links = new NotificationLinks();
        Assert.Null(links.Parse(@"C:\錄音\會議.m4a"));
        Assert.Null(links.Parse("https://example.com/shiyin:open"));
        Assert.True(NotificationLinks.IsLink("SHIYIN:open"));
        Assert.Equal(new Link.Open(null), links.Parse("shiyin:something-else"));
    }

    [Fact]
    public void TokensDifferPerRun() => Assert.NotEqual(new NotificationLinks().Token, new NotificationLinks().Token);
}
