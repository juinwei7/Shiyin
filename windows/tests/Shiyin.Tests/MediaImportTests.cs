using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>從網址匯入影片、音檔（R156、M§131.7）：同 Mac 的 MediaImportTests</summary>
public class MediaImportTests
{
    /// <summary>網址分類：整段文字取第一個 http、https 網址；結尾是拾音讀得了的副檔名就直接下載，其他交給 yt-dlp</summary>
    [Fact]
    public void Parse()
    {
        Assert.Equal(new MediaLink(new Uri("https://www.youtube.com/watch?v=aqz-KE-bpKQ"), false), MediaLink.Parse("https://www.youtube.com/watch?v=aqz-KE-bpKQ"));
        Assert.Equal(new MediaLink(new Uri("https://youtu.be/abc123"), false), MediaLink.Parse("講座錄影（https://youtu.be/abc123）請看"));
        Assert.Equal(new MediaLink(new Uri("http://example.com/talk.MP3"), true), MediaLink.Parse("http://example.com/talk.MP3"));
        Assert.Equal(new MediaLink(new Uri("https://cdn.example.com/a/b/lecture.m4a?token=1"), true), MediaLink.Parse("https://cdn.example.com/a/b/lecture.m4a?token=1"));
        Assert.Equal(new MediaLink(new Uri("https://podcasts.example.com/ep/1"), false), MediaLink.Parse("先看 shiyin://share?x=1 再看 https://podcasts.example.com/ep/1"));
        Assert.Null(MediaLink.Parse("ftp://example.com/a.mp3"));
        Assert.Null(MediaLink.Parse("沒有網址"));
        Assert.Null(MediaLink.Parse(""));
    }

    /// <summary>拖進主視窗的網址（R156.12）：WebLink 優先，再來是文字裡第一個網址；一般的字、檔案不算</summary>
    [Fact]
    public void DroppedUrl()
    {
        Assert.Equal("https://www.youtube.com/watch?v=1", MediaLink.DroppedUrl(new Uri("https://www.youtube.com/watch?v=1"), "https://example.com/other"));
        Assert.Equal("https://youtu.be/abc", MediaLink.DroppedUrl(null, "https://youtu.be/abc"));
        Assert.Equal("https://youtu.be/abc", MediaLink.DroppedUrl(null, "講座錄影（https://youtu.be/abc）。"));
        Assert.Equal("shiyin://share?server=https://s.example.com&id=1", MediaLink.DroppedUrl(null, "shiyin://share?server=https://s.example.com&id=1"));
        Assert.Equal("https://youtu.be/abc", MediaLink.DroppedUrl(new Uri("file:///C:/a.mp3"), "https://youtu.be/abc"));
        Assert.Null(MediaLink.DroppedUrl(null, "一般的字"));
        Assert.Null(MediaLink.DroppedUrl(null, "ftp://example.com/a.mp3"));
        Assert.Null(MediaLink.DroppedUrl(null, null));
    }

    /// <summary>顯示、log 用的網站名稱：去掉 www.、m.，小寫</summary>
    [Fact]
    public void SiteName()
    {
        Assert.Equal("youtube.com", MediaLink.SiteName(new Uri("https://WWW.YouTube.com/watch?v=1")));
        Assert.Equal("youtube.com", MediaLink.SiteName(new Uri("https://m.youtube.com/watch?v=1")));
        Assert.Equal("podcasts.apple.com", MediaLink.SiteName(new Uri("https://podcasts.apple.com/tw/podcast/x")));
    }

    /// <summary>yt-dlp -J 的輸出（2026-12-08 實測 YouTube 的回應，只留用到的欄位）</summary>
    [Fact]
    public void DecodeInfo()
    {
        var url = new Uri("https://www.youtube.com/watch?v=aqz-KE-bpKQ");
        var json = """
            {"_type": "video", "title": "Big Buck Bunny 60fps 4K - Official Blender Foundation Short Film", "duration": 635,
             "uploader": "Blender", "upload_date": "20141110", "extractor_key": "Youtube", "live_status": "not_live", "is_live": false}
            """;
        Assert.Equal(new MediaInfo("Big Buck Bunny 60fps 4K - Official Blender Foundation Short Film", 635, "Blender", "2014-11-10", "youtube.com"),
                     MediaInfo.Decode(json, url));
        // 播放清單、直播：預覽時說明不能匯入
        Assert.True(MediaInfo.Decode("""{"_type": "playlist", "title": "清單"}""", url)!.IsPlaylist);
        Assert.True(MediaInfo.Decode("""{"title": "直播", "live_status": "is_live"}""", url)!.IsLive);
        Assert.True(MediaInfo.Decode("""{"title": "預告", "live_status": "is_upcoming"}""", url)!.IsLive);
        // 沒有標題用網站名稱；日期格式不對就不用；上傳者沒有時用頻道
        var bare = MediaInfo.Decode("""{"upload_date": "2014", "channel": "頻道"}""", url)!;
        Assert.Equal("youtube.com", bare.Title);
        Assert.Null(bare.UploadDate);
        Assert.Equal("頻道", bare.Uploader);
        Assert.Null(MediaInfo.Decode("null", url));
    }

    /// <summary>下載時標準輸出的一行（M§131.5）</summary>
    [Fact]
    public void ParseLine()
    {
        Assert.Equal(new MediaTool.OutputLine.Progress(1024.0 / 30767611), MediaTool.ParseLine("SHIYIN 1024 30767611 NA"));
        Assert.Equal(new MediaTool.OutputLine.Progress(0.5), MediaTool.ParseLine("SHIYIN 500 NA 1000"));
        Assert.Equal(new MediaTool.OutputLine.Progress(1), MediaTool.ParseLine("SHIYIN 2000 1000 NA"));
        Assert.Null(MediaTool.ParseLine("SHIYIN 500 NA NA"));
        Assert.Null(MediaTool.ParseLine("[download] 50%"));
        Assert.Equal(new MediaTool.OutputLine.File(@"C:\x\media.m4a"), MediaTool.ParseLine("FILE C:\\x\\media.m4a\r\n"));
    }

    /// <summary>yt-dlp 的錯誤說成人話（R156.9）：看最後一行 ERROR:</summary>
    [Fact]
    public void Explain()
    {
        Assert.Equal("拾音不支援這個網站的網址", MediaTool.Explain("ERROR: Unsupported URL: https://example.com/"));
        Assert.Equal("影片不存在、被刪除或不公開", MediaTool.Explain("WARNING: x\nERROR: [youtube] xxxxxxxxxxx: This video is unavailable"));
        Assert.Equal("這部影片在這個地區看不到", MediaTool.Explain("ERROR: [youtube] abc: Video unavailable. This video is not available in your country"));
        Assert.Equal("這部影片要登入才看得到，拾音沒辦法下載", MediaTool.Explain("ERROR: [youtube] abc: Sign in to confirm your age"));
        Assert.Equal("直播中、還沒開始的影片不能匯入", MediaTool.Explain("ERROR: [youtube] abc: This live event will begin in 3 hours"));
        Assert.Equal("這個網址沒有拾音讀得了的聲音格式", MediaTool.Explain("ERROR: [youtube] abc: Requested format is not available"));
        Assert.Equal("網路連不上，請確認網路再試一次",
                     MediaTool.Explain("ERROR: Unable to download webpage: <urlopen error [Errno 8] nodename nor servname provided>"));
        Assert.Equal("下載失敗：something odd happened", MediaTool.Explain("ERROR: [generic] something odd happened"));
        Assert.Equal("下載失敗", MediaTool.Explain(""));
    }

    /// <summary>哪些錯誤值得更新 yt-dlp 再試（M§131.3）：網址本身的問題、網路斷線不試（同 Mac）</summary>
    [Fact]
    public void Retryable()
    {
        Assert.True(MediaTool.Failure("ERROR: Unsupported URL: https://example.com/").Retryable);
        Assert.True(MediaTool.Failure("ERROR: [youtube] abc: Requested format is not available").Retryable);
        Assert.True(MediaTool.Failure("ERROR: unable to download video data: HTTP Error 403: Forbidden").Retryable);
        Assert.True(MediaTool.Failure("").Retryable);
        Assert.False(MediaTool.Failure("ERROR: [youtube] abc: Sign in to confirm your age").Retryable);
        Assert.False(MediaTool.Failure("ERROR: [youtube] abc: Video unavailable. This video is not available in your country").Retryable);
        Assert.False(MediaTool.Failure("ERROR: [youtube] abc: This live event will begin in 3 hours").Retryable);
        Assert.False(MediaTool.Failure("ERROR: [youtube] xxxxxxxxxxx: This video is unavailable").Retryable);
        Assert.False(MediaTool.Failure("ERROR: Unable to download webpage: <urlopen error [Errno 8] nodename nor servname provided>").Retryable);
        Assert.Equal("下載失敗：unable to download video data: HTTP Error 403: Forbidden",
                     MediaTool.Failure("ERROR: unable to download video data: HTTP Error 403: Forbidden").Message);
        // 下載工具、直接連結的網路錯誤
        Assert.Equal("網路連不上，請確認網路再試一次", MediaTool.Describe(new HttpRequestException("No such host is known (github.com:443)")));
        Assert.Equal("網路連不上，請確認網路再試一次", MediaTool.Describe(new TaskCanceledException("timeout", new TimeoutException())));
        Assert.Equal("找不到這個檔案（網址可能失效了）", MediaTool.Describe(new MediaImportException("找不到這個檔案（網址可能失效了）")));
    }

    /// <summary>看起來是分享的網址卻認不得（複製不完整、伺服器不是 https）：不當成影片網址（M§131.1，同 Mac）</summary>
    [Fact]
    public void LooksLikeShareLink()
    {
        Assert.True(EnterpriseShares.LooksLikeShareLink("https://shiyin.example.com/s/abc"));
        Assert.True(EnterpriseShares.LooksLikeShareLink("王小明分享了週會 http://10.0.0.5/s/abcdefghijklmnopqrstu"));
        Assert.True(EnterpriseShares.LooksLikeShareLink("https://shiyin.example.com/shares/123"));
        Assert.True(EnterpriseShares.LooksLikeShareLink("https://shiyin.example.com/s/"));
        Assert.False(EnterpriseShares.LooksLikeShareLink("https://www.youtube.com/watch?v=aqz-KE-bpKQ"));
        Assert.False(EnterpriseShares.LooksLikeShareLink("https://www.dropbox.com/s/abc123/talk.mp3?dl=1"));
        Assert.False(EnterpriseShares.LooksLikeShareLink("https://podcasts.example.com/ep/1"));
        Assert.False(EnterpriseShares.LooksLikeShareLink("https://www.reddit.com/r/videos/s/AbCdEf1234"));
        Assert.False(EnterpriseShares.LooksLikeShareLink("https://www.dropbox.com/s/abc123/talk?dl=1"));
    }

    /// <summary>官方 SHA2-256SUMS 的格式（「雜湊  檔名」，可能有 *）</summary>
    [Fact]
    public void ExpectedHash()
    {
        var sums = "AA11  yt-dlp\nbb22  yt-dlp.exe\ncc33 *yt-dlp_arm64.exe\n";
        Assert.Equal("cc33", MediaTool.ExpectedHash(sums, "yt-dlp_arm64.exe"));
        Assert.Equal("bb22", MediaTool.ExpectedHash(sums, "yt-dlp.exe"));
        Assert.Null(MediaTool.ExpectedHash(sums, "yt-dlp_macos"));
    }

    /// <summary>下載工作的內容：JSON 同 Mac（url、direct），重新下載時原樣再排一次</summary>
    [Fact]
    public void Payload()
    {
        var payload = new MediaImport.Payload("https://youtu.be/abc", false);
        Assert.Equal(payload, MediaImport.Payload.Decode(payload.Encode()));
        // Mac 排的工作（JSONEncoder 的斜線跳脫）
        Assert.Equal(new MediaImport.Payload("http://127.0.0.1:62682/a.m4a", true), MediaImport.Payload.Decode("""{"direct":true,"url":"http:\/\/127.0.0.1:62682\/a.m4a"}"""));
        Assert.Equal(JobLane.Download, JobKind.Download.Lane());
        Assert.False(JobKind.Download.IsAuxiliary());
        Assert.Equal(JobKind.Download, JobKinds.Parse("download"));
        Assert.Equal(JobLane.Download, JobKinds.ParseLane("download"));
    }
}
