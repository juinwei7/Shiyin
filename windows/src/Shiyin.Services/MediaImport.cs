using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.IO;
using Shiyin.Localization;

namespace Shiyin.Services;

/// <summary>從網址匯入影片、音檔（R156、M§131、design-windows §11.78）</summary>
public static class MediaImport
{
    /// <summary>使用說明的版本（R156.3）：說明改了就加一，使用者要重新同意</summary>
    public const int ConsentVersion = 1;

    /// <summary>下載工作的內容（M§131.5）；JSON 的欄位名同 Mac（url、direct）</summary>
    public sealed record Payload(string Url, bool Direct)
    {
        public string Encode() => new System.Text.Json.Nodes.JsonObject { ["direct"] = Direct, ["url"] = Url }
            .ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        public static Payload? Decode(string? json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json ?? "{}");
                var root = doc.RootElement;
                return root.TryGetProperty("url", out var u) && u.GetString() is { } url
                    ? new Payload(url, root.TryGetProperty("direct", out var d) && d.ValueKind == JsonValueKind.True) : null;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
        }
    }

    /// <summary>撤回同意後，排著的下載、「重新下載」都不跑（R156.3）</summary>
    public static string WithdrawnMessage => L.T("已撤回從網址匯入的同意：要下載的話，按「重新下載」再同意一次");

    public static bool Consented(AppSettings settings) => (settings.Double(AppSettings.MediaImportConsentKey) ?? 0) >= ConsentVersion;

    public static DateTimeOffset? ConsentDate(AppSettings settings) =>
        DateTimeOffset.TryParse(settings.String(AppSettings.MediaImportConsentAtKey), out var date) ? date : null;

    public static void SetConsent(AppSettings settings, bool agreed)
    {
        if (agreed)
        {
            settings.Set(AppSettings.MediaImportConsentKey, (double)ConsentVersion);
            settings.Set(AppSettings.MediaImportConsentAtKey, DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"));
        }
        else
        {
            settings.Remove(AppSettings.MediaImportConsentKey);
            settings.Remove(AppSettings.MediaImportConsentAtKey);
        }
    }
}

/// <summary>從網址匯入的失敗，訊息是給使用者看的</summary>
public sealed class MediaImportException(string message) : Exception(message);

/// <summary>yt-dlp 下載失敗，還沒問原因（<see cref="MediaTool.Diagnose"/>）</summary>
public sealed class MediaToolException(string stderr) : Exception
{
    public string Stderr { get; } = stderr;
}

/// <summary>貼上的網址：直接的音檔、影片連結，或交給 yt-dlp 的網站（M§131.1）</summary>
public sealed record MediaLink(Uri Url, bool Direct)
{
    /// <summary>拾音讀得了的副檔名（同 Mac）：網址結尾是這些就直接下載</summary>
    public static readonly HashSet<string> DirectExtensions = ["mp3", "m4a", "wav", "aac", "flac", "mp4", "mov", "m4v", "caf", "aif", "aiff"];

    /// <summary>文字裡第一個 http、https 網址（取法同分享網址，R135.4）；拾音分享的網址先由 EnterpriseShares.ParsePastedLink 認</summary>
    public static MediaLink? Parse(string text)
    {
        foreach (var candidate in EnterpriseShares.UrlCandidates(text))
        {
            if (candidate.StartsWith("shiyin://", StringComparison.OrdinalIgnoreCase)) continue;
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.Host.Length == 0) continue;
            var ext = Path.GetExtension(url.AbsolutePath).TrimStart('.').ToLowerInvariant();
            return new MediaLink(url, DirectExtensions.Contains(ext));
        }
        return null;
    }

    /// <summary>
    /// 拖進主視窗的網址（R156.12、design-windows §11.78）：瀏覽器給的 WebLink 優先，沒有的話取文字裡第一個 http、https、shiyin:// 網址；
    /// 都沒有（拖的是一般的字、檔案）是 null
    /// </summary>
    public static string? DroppedUrl(Uri? webLink, string? text)
    {
        if (webLink is not null && webLink.Scheme is "http" or "https" or "shiyin") return webLink.AbsoluteUri;
        foreach (var candidate in EnterpriseShares.UrlCandidates(text ?? ""))
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" or "shiyin") return candidate;
        return null;
    }

    /// <summary>顯示、log 用的網站名稱：主機去掉 www.、m.（log 只寫這個，不寫完整網址，R156.10）</summary>
    public static string SiteName(Uri url)
    {
        var host = url.Host.ToLowerInvariant();
        foreach (var prefix in new[] { "www.", "m." })
            if (host.StartsWith(prefix, StringComparison.Ordinal)) host = host[prefix.Length..];
        return host;
    }
}

/// <summary>預覽看到的資訊（M§131.4）</summary>
public sealed record MediaInfo(string Title, double? Duration = null, string? Uploader = null, string? UploadDate = null, string Site = "",
                               bool IsPlaylist = false, bool IsLive = false)
{
    /// <summary>yt-dlp -J 的輸出</summary>
    public static MediaInfo? Decode(string json, Uri url)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(json).RootElement; } catch (JsonException) { return null; }
        if (root.ValueKind != JsonValueKind.Object) return null;
        string? Str(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var type = Str("_type");
        var title = Str("title")?.Trim() ?? "";
        string? date = null;
        if (Str("upload_date") is { Length: 8 } raw && raw.All(char.IsAsciiDigit)) date = $"{raw[..4]}-{raw[4..6]}-{raw[6..]}";
        var uploader = (Str("uploader") ?? Str("channel"))?.Trim();
        var live = Str("live_status");
        double? duration = root.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : null;
        var isLive = live is "is_live" or "is_upcoming" || (root.TryGetProperty("is_live", out var l) && l.ValueKind == JsonValueKind.True);
        return new MediaInfo(title.Length == 0 ? MediaLink.SiteName(url) : title, duration, string.IsNullOrEmpty(uploader) ? null : uploader, date,
                             MediaLink.SiteName(url), type is "playlist" or "multi_video", isLive);
    }
}

/// <summary>yt-dlp：同意後第一次用到時在 app 裡下載官方發布檔、比對 SHA-256，每天最多檢查一次新版（R156.4、M§131.3）</summary>
public static class MediaTool
{
    public const string ReleasesUrl = "https://github.com/yt-dlp/yt-dlp/releases";

    /// <summary>官方發布的檔名：ARM64 有自己的一份</summary>
    public static string AssetName => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "yt-dlp_arm64.exe" : "yt-dlp.exe";

    public static string Directory(ShiyinPaths paths) => Path.Combine(paths.Home, "tools");

    public static string Executable(ShiyinPaths paths, AppSettings settings)
    {
#if DEBUG
        // --set debugToolDirectory=<資料夾>：裡面有 yt-dlp.exe 時用那一個（假的，測錯誤，M§131.7）
        if (settings.String("debugToolDirectory") is { Length: > 0 } debug && File.Exists(Path.Combine(debug, "yt-dlp.exe")))
            return Path.Combine(debug, "yt-dlp.exe");
#endif
        return Path.Combine(Directory(paths), "yt-dlp.exe");
    }

    public static bool IsInstalled(ShiyinPaths paths, AppSettings settings) => File.Exists(Executable(paths, settings));

    public static long InstalledSize(ShiyinPaths paths, AppSettings settings) =>
        File.Exists(Executable(paths, settings)) ? new FileInfo(Executable(paths, settings)).Length : 0;

    /// <summary>SHA2-256SUMS 裡那個檔名的 SHA-256（小寫）</summary>
    public static string? ExpectedHash(string sums, string asset)
    {
        foreach (var line in sums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (parts[^1].TrimStart('*') == asset) return parts[0].ToLowerInvariant();
        }
        return null;
    }

    /// <summary>最新版的版本號：releases/latest 轉址到 …/tag/版本（不用 API，沒有次數限制）</summary>
    public static async Task<string> LatestVersion(HttpClient http, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, $"{ReleasesUrl}/latest");
        using var response = await http.SendAsync(request, cancel);
        var final = response.RequestMessage?.RequestUri;
        var segments = final?.Segments.Select(s => s.Trim('/')).ToArray() ?? [];
        var tag = segments.Length >= 2 && segments[^2] == "tag" ? segments[^1] : null;
        return string.IsNullOrEmpty(tag) ? throw new MediaImportException(L.T("讀不到 yt-dlp 的最新版本，請稍後再試")) : tag;
    }

    static (string Path, DateTime Written, string Version)? cachedVersion;

    /// <summary>
    /// 裝的版本（yt-dlp --version）：記在記憶體，檔案換了才再跑（M§131.3；yt-dlp.exe 每次啟動要解開約 20 MB，
    /// 設定頁在模型下載時每 0.25 秒重畫一次，不能每次都跑）
    /// </summary>
    public static async Task<string?> InstalledVersion(ShiyinPaths paths, AppSettings settings)
    {
        if (!IsInstalled(paths, settings)) return null;
        var exe = Executable(paths, settings);
        var written = File.GetLastWriteTimeUtc(exe);
        if (cachedVersion is var (path, time, version) && path == exe && time == written) return version;
        try
        {
            var (code, stdout, _) = await Run(exe, ["--version"], null, TimeSpan.FromSeconds(30), default);
            var text = stdout.Trim();
            if (code != 0 || text.Length == 0) return null;
            cachedVersion = (exe, written, text);
            return text;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
    }

    /// <summary>下載這一版、比對官方的 SHA-256，對了才換上去（M§131.3）</summary>
    public static async Task Install(HttpClient http, ShiyinPaths paths, AppSettings settings, string version, Action<long, long>? progress,
                                     CancellationToken cancel = default)
    {
        var url = $"{ReleasesUrl}/download/{version}/";
        var sums = "";
        try { sums = await http.GetStringAsync(url + "SHA2-256SUMS", cancel); }
        catch (HttpRequestException e) when (e.StatusCode is not null) { }   // 伺服器有回答、只是不給：不是連不上
        var expected = ExpectedHash(sums, AssetName) ?? throw new MediaImportException(L.T("下載 yt-dlp 失敗：讀不到官方的檢查碼"));
        var work = paths.MakeTempDirectory();
        try
        {
            var file = Path.Combine(work, AssetName);
            await FileDownload.Run(http, new Uri(url + AssetName), file, progress, status => L.F("下載 yt-dlp 失敗（HTTP %lld）", (long)status), cancel);
            // 非同步算、可以取消：從預覽的對話框呼叫時不卡住畫面（5.8.0 發版前的 code review）
            if (await ModelStore.Sha256(file, cancel) != expected) throw new MediaImportException(L.T("下載的 yt-dlp 跟官方的檢查碼不符，沒有使用"));
            System.IO.Directory.CreateDirectory(Directory(paths));
            File.Move(file, Path.Combine(Directory(paths), "yt-dlp.exe"), overwrite: true);
            settings.Set(AppSettings.MediaToolCheckedAtKey, DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"));
            Log.Info($"yt-dlp {version} installed");
        }
        finally { LocalFiles.TryDeleteFolder(work); }
    }

    /// <summary>
    /// 沒裝就裝最新版；裝了就每天最多檢查一次新版（force：下載失敗後強制檢查）。回傳有沒有換新版。新版下載失敗照用舊的
    /// </summary>
    public static async Task<bool> EnsureReady(HttpClient http, ShiyinPaths paths, AppSettings settings, bool force = false,
                                               Action<long, long>? progress = null, CancellationToken cancel = default)
    {
#if DEBUG
        if (settings.String("debugToolDirectory") is { Length: > 0 } debug && File.Exists(Path.Combine(debug, "yt-dlp.exe"))) return false;
#endif
        if (!IsInstalled(paths, settings))
        {
            await Install(http, paths, settings, await LatestVersion(http, cancel), progress, cancel);
            return true;
        }
        var last = DateTimeOffset.TryParse(settings.String(AppSettings.MediaToolCheckedAtKey), out var t) ? t : DateTimeOffset.MinValue;
        if (!force && DateTimeOffset.UtcNow - last < TimeSpan.FromHours(24)) return false;
        try
        {
            var latest = await LatestVersion(http, cancel);
            settings.Set(AppSettings.MediaToolCheckedAtKey, DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"));
            if (await InstalledVersion(paths, settings) == latest) return false;
            await Install(http, paths, settings, latest, progress, cancel);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error($"yt-dlp update check failed: {e.GetType().Name}");
            return false;
        }
    }

    public static void Remove(ShiyinPaths paths, AppSettings settings)
    {
        try { File.Delete(Path.Combine(Directory(paths), "yt-dlp.exe")); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        settings.Remove(AppSettings.MediaToolCheckedAtKey);
    }

    /// <summary>預覽（M§131.4）：-J，播放清單只列不展開</summary>
    public static async Task<MediaInfo> Probe(HttpClient http, ShiyinPaths paths, AppSettings settings, Uri url, CancellationToken cancel = default)
    {
        var (code, stdout, stderr) = await Run(Executable(paths, settings),
            ["--no-config", "--no-warnings", "--encoding", "utf-8", "-J", "--no-playlist", "--flat-playlist", url.AbsoluteUri], null, TimeSpan.FromSeconds(90), cancel);
        if (code == 0 && MediaInfo.Decode(stdout, url) is { } info) return info;
        throw new MediaImportException(await Diagnose(http, Executable(paths, settings), url, cancel) ?? L.F("讀不到這個網址的內容：%@", Unexplained(stderr)));
    }

    /// <summary>
    /// 只下載聲音、雙聲道以內（M§131.5；2026-12-08 實測只寫 m4a 會挑到 5.1 聲道）；Podcast 這類只有 mp3 的也收，都沒有才下載小的影片。
    /// webm、opus 拾音讀不了，不選（同 Mac）
    /// </summary>
    public const string FormatSelector =
        "bestaudio[ext=m4a][audio_channels<=2]/bestaudio[acodec^=mp4a][audio_channels<=2]/bestaudio[ext=m4a]"
        + "/bestaudio[ext=mp3]/bestaudio[ext=aac]/bestaudio[ext=flac]/bestaudio[ext=wav]/best[ext=mp4][height<=480]/best[ext=mp4]";

    public static List<string> DownloadArguments(Uri url, string directory) =>
    [
        "--no-config", "--no-warnings", "--encoding", "utf-8", "--no-playlist", "-f", FormatSelector,
        "-o", Path.Combine(directory, "media.%(ext)s"),
        "--newline", "--progress",
        "--progress-template", "download:SHIYIN %(progress.downloaded_bytes)s %(progress.total_bytes)s %(progress.total_bytes_estimate)s",
        "--print", "after_move:FILE %(filepath)s", "--no-simulate", "--no-mtime", url.AbsoluteUri,
    ];

    public abstract record OutputLine
    {
        public sealed record Progress(double Value) : OutputLine;
        public sealed record File(string Path) : OutputLine;
    }

    /// <summary>下載時標準輸出的一行：SHIYIN 已下載 總數 估計（NA 跳過）、FILE 路徑</summary>
    public static OutputLine? ParseLine(string line)
    {
        var text = line.Trim();
        if (text.StartsWith("FILE ", StringComparison.Ordinal)) return new OutputLine.File(text[5..]);
        if (!text.StartsWith("SHIYIN ", StringComparison.Ordinal)) return null;
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)
            .Select(p => double.TryParse(p, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : (double?)null).ToArray();
        if (parts.Length != 3 || parts[0] is not double received || (parts[1] ?? parts[2]) is not double total || total <= 0) return null;
        return new OutputLine.Progress(Math.Clamp(received / total, 0, 1));
    }

    static string UnreachableMessage => L.T("網路連不上，請確認網路再試一次");

    /// <summary>讀資訊、下載失敗之後問原因（R156.9、R180.6、M§149.5）：yt-dlp 的欄位、自己連一次同一個網址、yt-dlp 認不認得這個網站。
    /// 三件事同時問；都說不出來是 null，由呼叫的人附 yt-dlp 自己的訊息（Unexplained）</summary>
    public static async Task<string?> Diagnose(HttpClient http, string exe, Uri url, CancellationToken cancel = default)
    {
        if (NetworkStatus.IsOffline) return UnreachableMessage;
        var info = Query(exe, ["-J", "--no-playlist", "--flat-playlist", "--ignore-no-formats-error", "-f", FormatSelector, url.AbsoluteUri], TimeSpan.FromSeconds(60), cancel);
        var page = NetworkStatus.Visit(http, HttpMethod.Get, url, TimeSpan.FromSeconds(15), cancel);
        // 不連網：每個會處理這個網址的網站一行，底下縮排列出網址
        var sites = Query(exe, ["--list-extractors", url.AbsoluteUri], TimeSpan.FromSeconds(30), cancel);
        await Task.WhenAll(info, page, sites);
        var supported = await sites is { } list ? Recognized(list, url.AbsoluteUri) : null;
        return Reason(await info, await page, supported);
    }

    /// <summary>三個答案說得出來的原因；說不出來是 null</summary>
    internal static string? Reason(string? json, (int? Status, bool Unreachable) page, bool? supported)
    {
        if (Explain(json) is { } text) return text;
        if (page.Unreachable) return UnreachableMessage;
        if (page.Status is 404 or 410) return L.T("影片不存在、被刪除或不公開");
        // 網頁是好的，yt-dlp 卻讀不到，也不認得這個網站。讀得到就是支援的（一般網頁裡嵌的影片也下載得了），是下載時才出錯
        return json is null && page.Status is >= 200 and < 300 && supported == false ? L.T("拾音不支援這個網站的網址") : null;
    }

    /// <summary>問 yt-dlp 一件事的輸出；失敗、執行不起來、逾時是 null</summary>
    static async Task<string?> Query(string exe, string[] arguments, TimeSpan timeout, CancellationToken cancel)
    {
        try
        {
            var (code, stdout, _) = await Run(exe, ["--no-config", "--no-warnings", "--encoding", "utf-8", .. arguments], null, timeout, cancel);
            return code == 0 ? stdout : null;
        }
        catch (Exception e) when (e is MediaImportException or IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    /// <summary>yt-dlp 讀到的欄位（-J 加 --ignore-no-formats-error：沒有能下載的格式時也照樣給）說得出來的原因；說不出來、讀不到是 null</summary>
    internal static string? Explain(string? json)
    {
        JsonObject? info = null;
        try { info = json is null ? null : JsonNode.Parse(json) as JsonObject; } catch (JsonException) { }
        if (info is null) return null;
        string? Text(string key) => info[key] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
        if (Text("live_status") is "is_live" or "is_upcoming") return L.T("直播中、還沒開始的影片不能匯入");
        if (Text("availability") is "needs_auth" or "premium_only" or "subscriber_only" or "private") return L.T("這部影片要登入才看得到，拾音沒辦法下載");
        if (info["formats"] is not JsonArray formats) return null;
        if (formats.Count == 0) return L.T("這部影片拿不到聲音：可能不存在、不公開，或在這個地區看不到");
        return Text("format_id") is null ? L.T("這個網址沒有拾音讀得了的聲音格式") : null;
    }

    /// <summary>yt-dlp 認不認得這個網站：只有 generic 就是不認得；看不懂是 null</summary>
    internal static bool? Recognized(string list, string url)
    {
        var name = "";
        var matched = new List<string>();
        foreach (var line in list.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0))
        {
            if (line[0] != ' ') name = line.Trim();
            else if (line.Contains(url, StringComparison.Ordinal)) matched.Add(name);
        }
        return matched.Count == 0 ? null : matched.Any(m => m != "generic");
    }

    /// <summary>代號說不出原因：yt-dlp 最後一行 ERROR: 的內容（前面的「[網站]」不要）。「下載失敗」由顯示的地方寫，這裡不重複</summary>
    internal static string Unexplained(string stderr)
    {
        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var detail = lines.LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal)) is { } error ? error[6..].Trim() : lines.LastOrDefault() ?? "";
        if (detail.StartsWith('[') && detail.IndexOf(']') is var close and > 0) detail = detail[(close + 1)..].Trim();
        return detail.Length == 0 ? L.T("下載工具沒有說明原因，請稍後再試") : detail.Length > 200 ? detail[..200] : detail;
    }

    /// <summary>下載工具、直接連結的錯誤說成人話：網路的錯誤（沒有網路、連不上 GitHub、逾時）一律是「網路連不上」（R156.9）</summary>
    public static string Describe(Exception e) => e switch
    {
        MediaImportException m => m.Message,
        TaskCanceledException { InnerException: TimeoutException } => UnreachableMessage,
        OperationCanceledException => L.T("已取消"),
        HttpRequestException or TimeoutException or System.Net.Sockets.SocketException => UnreachableMessage,
        _ => e.Message,
    };

    /// <summary>執行 yt-dlp（ArgumentList，不經過 cmd.exe）；標準輸出逐行回呼、標準錯誤收起來。取消時結束程序</summary>
    public static async Task<(int Code, string Stdout, string Stderr)> Run(string exe, IReadOnlyList<string> arguments, Action<string>? onLine,
                                                                          TimeSpan timeout, CancellationToken cancel)
    {
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        using var process = new Process { StartInfo = info };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stdout) stdout.AppendLine(e.Data);
            onLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timer.CancelAfter(timeout);
        try { await process.WaitForExitAsync(timer.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            cancel.ThrowIfCancellationRequested();
            throw new MediaImportException(UnreachableMessage);
        }
        lock (stdout) lock (stderr) return (process.ExitCode, stdout.ToString(), stderr.ToString());
    }
}

/// <summary>下載一個檔案到指定的位置，回報進度（yt-dlp、直接的連結）。回傳 Content-Type 的類型</summary>
public static class FileDownload
{
    /// <summary>refused：伺服器回傳錯誤的狀態碼時怎麼說</summary>
    public static async Task<string?> Run(HttpClient http, Uri url, string destination, Action<long, long>? progress, Func<int, string> refused, CancellationToken cancel)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (!response.IsSuccessStatusCode) throw new MediaImportException(refused((int)response.StatusCode));
        var total = response.Content.Headers.ContentLength ?? 0;
        await using var input = await response.Content.ReadAsStreamAsync(cancel);
        await using (var output = File.Create(destination))
        {
            var buffer = new byte[81920];
            long received = 0, reported = -1;
            while (true)
            {
                // 整個下載沒有逾時（影片可能很大），但 30 秒沒收到資料就算中斷（同 ModelStore；HttpClient.Timeout 管不到內容）
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                idle.CancelAfter(TimeSpan.FromSeconds(30));
                int read;
                try { read = await input.ReadAsync(buffer, idle.Token); }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    throw new MediaImportException(L.T("網路連不上，請確認網路再試一次"));
                }
                if (read == 0) break;
                await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                received += read;
                // 百分比變了才回報
                var percent = total > 0 ? received * 100 / total : received / (1 << 20);
                if (percent != reported) { reported = percent; progress?.Invoke(received, total); }
            }
        }
        return response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
    }
}
