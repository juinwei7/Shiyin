using Shiyin.LLM;
using Shiyin.Localization;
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

    /// <summary>失敗的原因看 yt-dlp 的欄位（R156.9、M§149.5；2026-12-29 用 yt-dlp 2026.12.12 實測，只留用到的欄位，同 Mac）</summary>
    [Theory]
    // 私人、不存在、地區限制、有版權保護：沒有任何格式
    [InlineData("""{"live_status":null,"availability":null,"formats":[]}""", "這部影片拿不到聲音：可能不存在、不公開，或在這個地區看不到")]
    [InlineData("""{"live_status":"not_live","availability":"public","formats":[]}""", "這部影片拿不到聲音：可能不存在、不公開，或在這個地區看不到")]
    [InlineData("""{"live_status":"not_live","availability":"needs_auth","formats":[]}""", "這部影片要登入才看得到，拾音沒辦法下載")]
    [InlineData("""{"live_status":"is_live","availability":"public","format_id":"94","formats":[{}]}""", "直播中、還沒開始的影片不能匯入")]
    [InlineData("""{"live_status":"is_upcoming","formats":[]}""", "直播中、還沒開始的影片不能匯入")]
    // 有格式但挑不到拾音讀得了的
    [InlineData("""{"live_status":"not_live","availability":"public","formats":[{},{}]}""", "這個網址沒有拾音讀得了的聲音格式")]
    // 讀得到、挑得到：不是這部影片的問題
    [InlineData("""{"live_status":"not_live","availability":"public","format_id":"140","formats":[{}]}""", null)]
    [InlineData("""{"_type":"playlist"}""", null)]
    // 讀不到、看不懂
    [InlineData(null, null)]
    [InlineData("null", null)]
    [InlineData("ERROR: Unsupported URL", null)]
    public void Explain(string? json, string? expected) => Assert.Equal(expected, MediaTool.Explain(json));

    /// <summary>欄位、自己連一次的結果、認不認得這個網站 → 原因（M§149.5）</summary>
    [Theory]
    [InlineData("""{"live_status":"is_live","formats":[]}""", 200, false, true, "直播中、還沒開始的影片不能匯入")]
    [InlineData(null, null, true, false, "網路連不上，請確認網路再試一次")]
    [InlineData(null, 404, false, false, "影片不存在、被刪除或不公開")]
    [InlineData(null, 410, false, false, "影片不存在、被刪除或不公開")]
    [InlineData(null, 200, false, false, "拾音不支援這個網站的網址")]
    // 一般網頁裡嵌的影片：yt-dlp 只用 generic 就讀得到，下載到一半失敗不是「不支援」
    [InlineData("""{"format_id":"0","formats":[{"format_id":"0"}]}""", 200, false, false, null)]
    // 網頁自己就不正常（擋下來、伺服器壞了）、認得的網站、查不到：不下結論
    [InlineData(null, 403, false, false, null)]
    [InlineData(null, 503, false, false, null)]
    [InlineData(null, null, false, false, null)]
    [InlineData(null, 200, false, true, null)]
    [InlineData(null, 200, false, null, null)]
    public void Reason(string? json, int? status, bool unreachable, bool? supported, string? expected) =>
        Assert.Equal(expected, MediaTool.Reason(json, (status, unreachable), supported));

    /// <summary>欄位說不出原因：附 yt-dlp 最後一行 ERROR: 的內容，不拿它判斷</summary>
    [Fact]
    public void Unexplained()
    {
        Assert.Equal("something odd happened", MediaTool.Unexplained("WARNING: x\nERROR: [generic] something odd happened\r\n"));
        Assert.Equal("unable to download video data: HTTP Error 403: Forbidden", MediaTool.Unexplained("ERROR: unable to download video data: HTTP Error 403: Forbidden"));
        Assert.Equal("Unsupported URL: https://example.com/", MediaTool.Unexplained("ERROR: Unsupported URL: https://example.com/"));
        Assert.Equal("下載工具沒有說明原因，請稍後再試", MediaTool.Unexplained(""));
        // 下載工具、直接連結的網路錯誤：看例外的種類
        Assert.Equal("網路連不上，請確認網路再試一次", MediaTool.Describe(new HttpRequestException("No such host is known (github.com:443)")));
        Assert.Equal("網路連不上，請確認網路再試一次", MediaTool.Describe(new TaskCanceledException("timeout", new TimeoutException())));
        Assert.Equal("找不到這個檔案（網址可能失效了）", MediaTool.Describe(new MediaImportException("找不到這個檔案（網址可能失效了）")));
    }

    /// <summary>yt-dlp 認不認得這個網站（--list-extractors 網址）：網址列在哪個網站底下，只有 generic 是不認得</summary>
    [Theory]
    [InlineData("generic\r\n  https://example.com/\r\n", "https://example.com/", false)]
    [InlineData("youtube\n  https://youtu.be/abc\ngeneric\n", "https://youtu.be/abc", true)]
    [InlineData("youtube\ngeneric\n", "https://youtu.be/abc", null)]
    [InlineData("", "https://youtu.be/abc", null)]
    public void Recognized(string list, string url, bool? expected) => Assert.Equal(expected, MediaTool.Recognized(list, url));

    /// <summary>三件事一起問（假的 yt-dlp、假的網站）：欄位 → 連不連得到、狀態碼 → 認不認得這個網站；都說不出來是 null</summary>
    [Fact]
    public async Task Diagnose()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("假的 yt-dlp 是 sh 腳本，只在有 /bin/sh 的機器跑"); return; }
        var dir = TempDirectory.Create();
        var probe = NetworkStatus.Probe;
        NetworkStatus.Probe = () => false;
        try
        {
            var exe = Path.Combine(dir, "yt-dlp");
            await File.WriteAllTextAsync(exe, """
                #!/bin/sh
                dir=$(dirname "$0")
                case "$*" in
                  *--list-extractors*) cat "$dir/sites" 2>/dev/null || exit 1;;
                  *) cat "$dir/info" 2>/dev/null || exit 1;;
                esac

                """);
            File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var url = new Uri("https://video.example.com/1");
            async Task<string?> Why(Func<HttpResponseMessage> page)
            {
                using var http = new HttpClient(new Page(page));
                return await MediaTool.Diagnose(http, exe, url);
            }
            static HttpResponseMessage Status(int code) => new((System.Net.HttpStatusCode)code);
            Assert.Equal("網路連不上，請確認網路再試一次", await Why(() => throw new HttpRequestException(HttpRequestError.NameResolutionError)));
            Assert.Equal("影片不存在、被刪除或不公開", await Why(() => Status(404)));
            Assert.Null(await Why(() => Status(200)));
            await File.WriteAllTextAsync(Path.Combine(dir, "sites"), $"generic\n  {url.AbsoluteUri}\n");
            Assert.Equal("拾音不支援這個網站的網址", await Why(() => Status(200)));
            await File.WriteAllTextAsync(Path.Combine(dir, "info"), """{"formats":[]}""");
            Assert.Equal("這部影片拿不到聲音：可能不存在、不公開，或在這個地區看不到", await Why(() => Status(404)));
            NetworkStatus.Probe = () => true;
            Assert.Equal("網路連不上，請確認網路再試一次", await Why(() => Status(200)));
        }
        finally
        {
            NetworkStatus.Probe = probe;
            TempDirectory.Delete(dir);
        }
    }

    sealed class Page(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) { await Task.Yield(); return respond(); }
    }

    /// <summary>第一次用要下載 yt-dlp：伺服器回錯誤時說是下載工具沒下載好（同 Mac），不是影片的網站、也不是沒有網路</summary>
    [Fact]
    public async Task InstallFailures()
    {
        using var home = new TempHome();
        var paths = new ShiyinPaths(home.Path);
        async Task<string> Fail(int sums, int tool)
        {
            using var http = new HttpClient(new Release(sums, tool));
            var e = await Assert.ThrowsAsync<MediaImportException>(() => MediaTool.Install(http, paths, AppSettings.InMemory(), "2026.12.12", null));
            return e.Message;
        }
        Assert.Equal("下載 yt-dlp 失敗：讀不到官方的檢查碼", await Fail(503, 200));
        Assert.Equal("下載 yt-dlp 失敗（HTTP 503）", await Fail(200, 503));
        Assert.Equal("下載 yt-dlp 失敗（HTTP 404）", await Fail(200, 404));
        Assert.Equal("下載的 yt-dlp 跟官方的檢查碼不符，沒有使用", await Fail(200, 200));
    }

    /// <summary>假的發布頁：檢查碼的檔案、yt-dlp 各回什麼狀態碼</summary>
    sealed class Release(int sums, int tool) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var isSums = request.RequestUri!.AbsolutePath.EndsWith("SUMS", StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)(isSums ? sums : tool))
            {
                Content = new StringContent(isSums ? $"{new string('0', 64)}  {MediaTool.AssetName}\n" : "x"),
            });
        }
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
