using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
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

/// <summary>失敗的原因（已經是給使用者看的話）</summary>
/// <summary>從網址匯入的失敗，訊息是給使用者看的。Retryable：yt-dlp 可能太舊（網站改了），值得強制檢查一次新版再試（M§131.3）</summary>
public sealed class MediaImportException(string message, bool retryable = false) : Exception(message)
{
    public bool Retryable { get; } = retryable;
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
        var sums = await http.GetStringAsync(url + "SHA2-256SUMS", cancel);
        var expected = ExpectedHash(sums, AssetName) ?? throw new MediaImportException(L.T("下載 yt-dlp 失敗：讀不到官方的檢查碼"));
        var work = paths.MakeTempDirectory();
        try
        {
            var file = Path.Combine(work, AssetName);
            await FileDownload.Run(http, new Uri(url + AssetName), file, progress, cancel);
            // 非同步算、可以取消：從預覽的對話框呼叫時不卡住畫面（5.8.0 發版前的 code review）
            if (await ModelStore.Sha256(file, cancel) != expected) throw new MediaImportException(L.T("下載的 yt-dlp 跟官方的檢查碼不符，沒有使用"));
            System.IO.Directory.CreateDirectory(Directory(paths));
            File.Move(file, Path.Combine(Directory(paths), "yt-dlp.exe"), overwrite: true);
            settings.Set(AppSettings.MediaToolCheckedAtKey, DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"));
            Log.Info($"yt-dlp {version} installed");
        }
        finally { try { System.IO.Directory.Delete(work, true); } catch (IOException) { } }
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
    public static async Task<MediaInfo> Probe(ShiyinPaths paths, AppSettings settings, Uri url, CancellationToken cancel = default)
    {
        var (code, stdout, stderr) = await Run(Executable(paths, settings),
            ["--no-config", "--no-warnings", "--encoding", "utf-8", "-J", "--no-playlist", "--flat-playlist", url.AbsoluteUri], null, TimeSpan.FromSeconds(90), cancel);
        return code == 0 && MediaInfo.Decode(stdout, url) is { } info ? info : throw new MediaImportException(Explain(stderr));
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

    /// <summary>yt-dlp 的錯誤說成人話（R156.9、M§131.4）：看最後一行 ERROR:</summary>
    public static string Explain(string stderr) => Classify(stderr).Message;

    /// <summary>yt-dlp 下載失敗的例外：網址本身的問題（要登入、地區、直播、不存在）和網路斷線不重試，其他可能是 yt-dlp 太舊（M§131.3）</summary>
    public static MediaImportException Failure(string stderr)
    {
        var (message, retryable) = Classify(stderr);
        return new MediaImportException(message, retryable);
    }

    static (string Message, bool Retryable) Classify(string stderr)
    {
        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var error = lines.LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal)) ?? lines.LastOrDefault() ?? "";
        var lower = error.ToLowerInvariant();
        bool Has(params string[] words) => words.Any(lower.Contains);
        // 新開的網站、改版的網站：新版的 yt-dlp 可能就支援了
        if (Has("unsupported url")) return (L.T("拾音不支援這個網站的網址"), true);
        if (Has("sign in", "login", "log in", "members", "cookies", "age-restricted", "confirm your age")) return (L.T("這部影片要登入才看得到，拾音沒辦法下載"), false);
        // 地區限制的訊息常常也有 unavailable，要先看
        if (Has("not available in your country", "geo-restricted", "geo restricted", "your region")) return (L.T("這部影片在這個地區看不到"), false);
        if (Has("live event", "is live", "premieres", "live stream")) return (L.T("直播中、還沒開始的影片不能匯入"), false);
        if (Has("private video", "unavailable", "does not exist", "removed", "not found", "http error 404")) return (L.T("影片不存在、被刪除或不公開"), false);
        if (Has("requested format is not available", "no video formats")) return (L.T("這個網址沒有拾音讀得了的聲音格式"), true);
        // 連不上網路（DNS、逾時）換新版沒用；其他「下載不到」（例如網站回 403）常常是 yt-dlp 太舊
        if (Has("getaddrinfo", "nodename nor servname", "name or service not known", "timed out", "network is unreachable",
                "connection refused", "connection reset", "no route to host"))
            return (L.T("網路連不上，請確認網路再試一次"), false);
        var detail = error.StartsWith("ERROR:", StringComparison.Ordinal) ? error[6..].Trim() : error;
        if (detail.StartsWith('[') && detail.IndexOf(']') is var close and > 0) detail = detail[(close + 1)..].Trim();
        if (detail.Length == 0) return (L.T("下載失敗"), true);
        return (L.F("下載失敗：%@", detail.Length > 200 ? detail[..200] : detail), true);
    }

    /// <summary>下載工具、直接連結的錯誤說成人話：網路的錯誤（沒有網路、連不上 GitHub、逾時）一律是「網路連不上」（R156.9）</summary>
    public static string Describe(Exception e) => e switch
    {
        MediaImportException m => m.Message,
        TaskCanceledException { InnerException: TimeoutException } => L.T("網路連不上，請確認網路再試一次"),
        OperationCanceledException => L.T("已取消"),
        HttpRequestException or TimeoutException or System.Net.Sockets.SocketException => L.T("網路連不上，請確認網路再試一次"),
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
            throw new MediaImportException(L.T("網路連不上，請確認網路再試一次"));
        }
        lock (stdout) lock (stderr) return (process.ExitCode, stdout.ToString(), stderr.ToString());
    }
}

/// <summary>下載一個檔案到指定的位置，回報進度（yt-dlp、直接的連結）。回傳 Content-Type 的類型</summary>
public static class FileDownload
{
    public static async Task<string?> Run(HttpClient http, Uri url, string destination, Action<long, long>? progress, CancellationToken cancel)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            throw new MediaImportException(status is 404 or 410 ? L.T("找不到這個檔案（網址可能失效了）") : L.F("下載失敗（HTTP %lld）", (long)status));
        }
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
