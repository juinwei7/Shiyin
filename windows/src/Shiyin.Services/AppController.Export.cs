using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>匯出（R7）：會議紀錄、心智圖、逐字稿、錄音、整場會議的封包</summary>
public sealed partial class AppController
{
    // MARK: 匯出（R7）

    public sealed class ExportException(string message) : Exception(message);

    /// <summary>依會議 id 從資料庫讀要匯出的資料；會議已經被永久刪除時丟出錯誤（M§20.9）</summary>
    public ExportBundle Bundle(long meetingId)
    {
        if (Db.Meeting(meetingId) is not { } meeting) throw new ExportException(L.T("這場會議已經被刪除，沒辦法匯出"));
        return new ExportBundle(meeting, Db.Segments(meetingId), Db.Speakers(meetingId).ToDictionary(s => s.Idx, s => s.Name),
            Db.Bookmarks(meetingId), meeting.DecodedNotes) { Documents = Db.Documents(meetingId), Screens = Db.Screens(meetingId), FolderName = Db.FolderName(meeting.FolderId), FolderPath = Db.FolderPath(meeting.FolderId) };
    }

    /// <summary>分享、匯出用的（M§117.4）：別台剪過、新的錄音還沒下載好時，這台的還是沒剪過的那一份，不帶，不然剪掉的內容會跟著出去</summary>
    public ExportBundle OutgoingBundle(long meetingId)
    {
        var bundle = Bundle(meetingId);
        if (AudioOutdated(meetingId)) bundle.Meeting.AudioFile = "";
        return bundle;
    }

    /// <summary>
    /// 寫出檔案；文字格式、封包在背景寫，長會議不卡住畫面（M§21.13）。
    /// progress：錄音、封包的完成比例（R120、design-windows §11.53）。取消時刪掉寫到一半的檔案、丟 OperationCanceledException；
    /// 存檔時選了取代的原本那份，還沒被換掉（m4a、封包寫暫存檔、最後才換）就留著
    /// </summary>
    public async Task Export(ExportItem item, string format, bool times, bool speakers, long meetingId, string path, CancellationToken cancel = default,
        IProgress<double>? progress = null)
    {
        var before = Stamp(path);
        try
        {
            await ExportWork(item, format, times, speakers, meetingId, path, cancel, progress);
            cancel.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(path) && Stamp(path) != before) File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // 刪不掉也還是取消，不變成錯誤
            throw;
        }
    }

    /// <summary>檔案的修改時間和大小：取消時分得出是不是這次寫的</summary>
    static (DateTime, long)? Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
    }

    async Task ExportWork(ExportItem item, string format, bool times, bool speakers, long meetingId, string path, CancellationToken cancel,
        IProgress<double>? progress)
    {
        var b = OutgoingBundle(meetingId);
        switch (item)
        {
            case ExportItem.Notes when format == "pdf": await Platform().NotesPdf(b, path, cancel); break;
            case ExportItem.Notes when format == "docx": await Platform().NotesDocx(b, path, cancel); break;
            case ExportItem.Notes: await Task.Run(() => File.WriteAllText(path, Shiyin.Services.Export.ExportScript.Text(Settings, b, NotesExporter.Markdown(b))), cancel); break;
            case ExportItem.MindMap:
            {
                // 心智圖（M§42.4）：段落名稱跟著會議語言，同其他匯出
                var layout = MindMapLayout(b, Settings) ?? throw new ExportException(L.T("這場會議還沒有會議紀錄，畫不出心智圖"));
                var language = b.Meeting.MeetingLanguage;
                if (format == "svg") await Task.Run(() => File.WriteAllText(path, Notes.MindMap.Svg(layout, language)), cancel);
                else if (format == "pdf") await Platform().MindMapPdf(layout, language, path, cancel);
                else await Platform().MindMapPng(layout, language, path, cancel);
                break;
            }
            case ExportItem.Transcript when format == "docx": await Platform().TranscriptDocx(b, times, speakers, path, cancel); break;
            case ExportItem.Transcript:
                await Task.Run(() => File.WriteAllText(path, Shiyin.Services.Export.ExportScript.Text(Settings, b, TranscriptExporter.Text(b, format, times, speakers))), cancel);
                break;
            case ExportItem.Audio:
                if (!Paths.HasAudio(b.Meeting)) throw new ExportException(L.T("這場會議沒有錄音檔"));
                await Platform().Audio(Paths.AudioPath(b.Meeting), format, path, b.Meeting.Channels == "both", progress, cancel);
                break;
            case ExportItem.Package: await Task.Run(() => MeetingPackage.Export(b, path, Paths, appVersion, progress, cancel), cancel); break;
        }
    }

    IExportPlatform Platform() => exporter ?? throw new ExportException(L.T("這個格式在這裡不能匯出"));

    /// <summary>匯出用的心智圖排版（會議語言的段落名稱；中文會議用簡體時轉，M§47.2）；沒有紀錄時 null</summary>
    public static Notes.MindMap.Layout? MindMapLayout(ExportBundle b, AppSettings? settings = null)
    {
        if (b.Notes is not { IsEmpty: false } notes) return null;
        var language = b.Meeting.MeetingLanguage;
        Func<string, string>? script = settings is null ? null : s => settings.Script(s, language);
        return Notes.MindMap.LayoutOf(Notes.MindMap.Tree(notes, b.Meeting.DisplayTitle, Notes.MindMap.Labels.For(language, script)));
    }

    public static string SuggestedFilename(ExportItem item, string format, Meeting? meeting)
    {
        if (meeting is null) return L.F("會議.%@", format);
        // Windows 的檔名不能有 \ / : * ? " < > |，換成全形
        var name = $"{meeting.MeetingDate} {meeting.DisplayTitle}";
        foreach (var (from, to) in new[] { ('/', '／'), ('\\', '＼'), (':', '：'), ('*', '＊'), ('?', '？'), ('"', '＂'), ('<', '＜'), ('>', '＞'), ('|', '｜') })
            name = name.Replace(from, to);
        return item switch
        {
            ExportItem.Transcript => L.F("%@（逐字稿）.%@", name, format),
            ExportItem.MindMap => L.F("%@（心智圖）.%@", name, format),
            _ => $"{name}.{format}",
        };
    }
}
