using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>從網址匯入的下載工作（R156.7、M§131.5）：下載聲音、確認讀得了，接上這場會議再排轉錄（同 Mac 的 JobRunner+Download）</summary>
public sealed partial class JobRunner
{
    /// <summary>下載 yt-dlp、直接的連結用（AppHost 給）</summary>
    public HttpClient? Http { get; init; }

    async Task Download(Job job, RunningJob state, CancellationToken cancel)
    {
        var payload = MediaImport.Payload.Decode(job.Payload);
        if (payload is null || !Uri.TryCreate(payload.Url, UriKind.Absolute, out var url)) throw new MediaImportException(L.T("網址不對，沒辦法下載"));
        var http = Http ?? throw new MediaImportException(L.T("網路連不上，請確認網路再試一次"));
        // 撤回同意後（R156.3）：排著的、重開 app 再排的都不下載
        if (!MediaImport.Consented(settings)) throw new MediaImportException(MediaImport.WithdrawnMessage);
        Log.Info($"download {job.Id} from {MediaLink.SiteName(url)}");
        // 側欄、會議頁顯示「下載中 45%」（同轉錄的進度）；「下載」的英文是按鈕的 Download，這裡要 Downloading
        state.Stage = MeetingLanguages.Ui("下載", "Downloading");
        state.Progress = 0;
        var work = paths.MakeTempDirectory();
        try
        {
            string file;
            if (payload.Direct)
            {
                file = await DownloadDirect(http, url, work, state, cancel);
            }
            else
            {
                try { await MediaTool.EnsureReady(http, paths, settings, cancel: cancel); }
                catch (Exception e) when (e is not OperationCanceledException || !cancel.IsCancellationRequested)
                {
                    throw new MediaImportException(MediaTool.Describe(e));
                }
                file = await DownloadFromSite(http, url, job, work, state, cancel);
            }
            cancel.ThrowIfCancellationRequested();
            if (!IsStillRunning(job)) return;
            if (!Readable(file)) throw new MediaImportException(L.T("這個網址沒有拾音讀得了的聲音格式"));
            var ext = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
            var filename = $"{job.MeetingId}.{(ext.Length == 0 ? "m4a" : ext)}";
            Directory.CreateDirectory(paths.Audio);
            File.Move(file, Path.Combine(paths.Audio, filename), overwrite: true);
            db.SetAudioFile(job.MeetingId, filename);
            db.Enqueue(job.MeetingId, JobKind.Transcribe);
            Usage?.Imported();
            AudioReplaced?.Invoke(job.MeetingId);
            Wake();
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>直接的音檔、影片連結：HttpClient 下載（不用 yt-dlp）</summary>
    static async Task<string> DownloadDirect(HttpClient http, Uri url, string work, RunningJob state, CancellationToken cancel)
    {
        var ext = Path.GetExtension(url.AbsolutePath).TrimStart('.').ToLowerInvariant();
        var file = Path.Combine(work, $"media.{(ext.Length == 0 ? "m4a" : ext)}");
        string? type;
        try
        {
            type = await FileDownload.Run(http, url, file, (received, total) => { if (total > 0) state.Progress = (double)received / total; },
                status => status is 404 or 410 ? L.T("找不到這個檔案（網址可能失效了）") : L.F("伺服器回傳 HTTP %lld，請稍後再試", (long)status), cancel);
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException || e is TaskCanceledException { InnerException: TimeoutException })
        {
            throw new MediaImportException(MediaTool.Describe(e));
        }
        if (type?.StartsWith("text/", StringComparison.Ordinal) == true) throw new MediaImportException(L.T("這個網址是網頁，不是音檔或影片"));
        return file;
    }

    /// <summary>網站（同 Mac 的 downloadFromSite）：失敗時強制檢查一次新版（網站改了、yt-dlp 太舊最常見），有新版就換上再試，
    /// 還是失敗才問原因（M§131.3、§149.5）</summary>
    async Task<string> DownloadFromSite(HttpClient http, Uri url, Job job, string work, RunningJob state, CancellationToken cancel)
    {
        string stderr;
        try { return await DownloadWithTool(url, work, state, cancel); }
        catch (MediaToolException e) { stderr = e.Stderr; }
        bool updated;
        try { updated = await MediaTool.EnsureReady(http, paths, settings, force: true, cancel: cancel); }
        catch (Exception e) when (e is not OperationCanceledException || !cancel.IsCancellationRequested) { updated = false; }
        cancel.ThrowIfCancellationRequested();
        if (updated)
        {
            Log.Info($"download {job.Id}: retry with updated yt-dlp");
            try { return await DownloadWithTool(url, work, state, cancel); }
            catch (MediaToolException e) { stderr = e.Stderr; }
        }
        throw new MediaImportException(await MediaTool.Diagnose(http, MediaTool.Executable(paths, settings), url, cancel) ?? MediaTool.Unexplained(stderr));
    }

    /// <summary>網站：yt-dlp 只下載聲音，標準輸出一行一行讀進度和檔案（M§131.5）</summary>
    async Task<string> DownloadWithTool(Uri url, string work, RunningJob state, CancellationToken cancel)
    {
        string? path = null;
        var (code, _, stderr) = await MediaTool.Run(MediaTool.Executable(paths, settings), MediaTool.DownloadArguments(url, work), line =>
        {
            switch (MediaTool.ParseLine(line))
            {
                case MediaTool.OutputLine.Progress p: state.Progress = p.Value; break;
                case MediaTool.OutputLine.File f: path = f.Path; break;
            }
        }, TimeSpan.FromHours(6), cancel);
        if (code != 0) throw new MediaToolException(stderr);
        if (path is not null && File.Exists(path)) return path;
        // 沒印出路徑時（舊版 yt-dlp），找暫存資料夾裡的 media.*
        return Directory.EnumerateFiles(work, "media.*").FirstOrDefault(f => !f.EndsWith(".part", StringComparison.Ordinal))
            ?? throw new MediaImportException(L.T("找不到下載的檔案"));
    }

    /// <summary>下載下來的檔案拾音讀得了（解碼器打得開、有聲音）才收（M§131.5）</summary>
    bool Readable(string file)
    {
        try
        {
            using var stream = decoder.Open(file);
            var buffer = new List<float>();
            stream.Fill(buffer, 16000);
            return buffer.Count > 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }
}
