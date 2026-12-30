using Shiyin.IO;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>匯入（R3）：拖進來或選的檔案。封包、逐字稿、Markdown 筆記直接匯入，錄音和影片問過選項再匯入</summary>
public sealed partial class AppController
{
    // MARK: 匯入（R3）

    /// <summary>
    /// 拖進來或選的檔案：封包、逐字稿、Markdown 直接匯入；回傳要問匯入選項的錄音、影片（R1.2）。
    /// selected：目前選的會議（Markdown 筆記加到那一場）
    /// </summary>
    public List<string> RequestImport(IReadOnlyList<string> files, long? folder, long? selected)
    {
        // 文件加到選取中的會議（R61.1、R61.3）；其他照舊匯入
        var documents = files.Where(DocumentReader.IsDroppedDocument).ToList();
        if (documents.Count > 0)
        {
            AddDroppedDocuments(documents, selected);
            files = files.Where(f => !DocumentReader.IsDroppedDocument(f)).ToList();
            if (files.Count == 0) return [];
        }
        var packages = files.Where(f => Importer.Extension(f) == "shiyin").ToList();
        var transcripts = files.Where(f => Importer.TranscriptExtensions.Contains(Importer.Extension(f))).ToList();
        var markdown = files.Where(f => Importer.MarkdownExtensions.Contains(Importer.Extension(f))).ToList();
        foreach (var p in packages) ImportPackage(p, folder);
        foreach (var t in transcripts) ImportTranscript(t, folder);
        if (markdown.Count > 0) ImportMarkdownNotes(markdown, folder, selected);
        var media = files.Where(Importer.IsMedia).ToList();
        if (media.Count == 0 && packages.Count == 0 && transcripts.Count == 0 && markdown.Count == 0)
            Error?.Invoke(L.T("只能匯入錄音、影片、逐字稿（srt、vtt、txt）、Markdown 或 .shiyin 檔"));
        return media;
    }

    /// <summary>匯入選項按「匯入」：多個檔案時標題、日期各自推算</summary>
    public Task ConfirmImport(IReadOnlyList<string> files, ImportOptions options, long? folder) =>
        ImportFiles(files, files.Count == 1 ? options
            : new ImportOptions { Participants = options.Participants, TemplateId = options.TemplateId, Language = options.Language, MinSpeakers = options.MinSpeakers }, folder);

    /// <summary>從檔案總管開、拖到圖示上：不跳對話框，直接用預設值</summary>
    public Task ImportDirectly(IReadOnlyList<string> files, long? folder, long? selected)
    {
        var other = files.Where(f => !Importer.IsMedia(f)).ToList();
        if (other.Count > 0) RequestImport(other, folder, selected);
        return ImportFiles(files.Where(Importer.IsMedia).ToList(), new ImportOptions(), folder);
    }

    /// <summary>複製檔案在背景做，大檔案（或從外接硬碟複製）時不卡住畫面（M§21.13、R20.4）</summary>
    public async Task ImportFiles(IReadOnlyList<string> files, ImportOptions options, long? folder)
    {
        if (files.Count == 0) return;
        if (options.FolderId is null) options = options with { FolderId = folder };
        Interlocked.Add(ref importing, files.Count);
        Changed?.Invoke(null);
        Meeting? last = null;
        var failures = new List<string>();
        foreach (var file in files)
        {
            try
            {
                last = await Task.Run(() => Importer.ImportFile(file, options, Db, Paths, Settings, usage: Usage));
                Runner.Wake();
            }
            catch (ImportException e) { failures.Add(e.Message); }
            Interlocked.Decrement(ref importing);
            Changed?.Invoke(null);
        }
        if (failures.Count > 0) Error?.Invoke(string.Join("\n", failures));
        if (last?.Id is long id) Reveal?.Invoke(id);
    }

    /// <summary>解開封包、複製錄音在背景做（M§21.13、R20.4）</summary>
    public async void ImportPackage(string file, long? folder)
    {
        Interlocked.Increment(ref importing);
        Changed?.Invoke(null);
        try
        {
            var meeting = await Task.Run(() => MeetingPackage.Import(file, Db, Paths, folder));
            Changed?.Invoke(null);
            Reveal?.Invoke(meeting.Id!.Value);
            Notice?.Invoke(L.F("已匯入「%@」", meeting.DisplayTitle));
        }
        catch (Exception e) when (e is MeetingPackage.PackageException or IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Error?.Invoke(e.Message);
        }
        catch (Exception e)
        {
            // async void：沒接到的例外會直接結束整個 app。壞掉的封包解壓縮時丟的是 InvalidDataException（不是 IOException）、
            // 裡面的 JSON 壞掉是 JsonException：都當成這個檔案匯不進來
            Log.Error($"import package failed: {e.GetType().Name}");
            Error?.Invoke(MeetingPackage.PackageException.Invalid(L.T("壓縮檔讀寫失敗")).Message);
        }
        finally
        {
            Interlocked.Decrement(ref importing);
            Changed?.Invoke(null);
        }
    }

    public void ImportTranscript(string file, long? folder)
    {
        try
        {
            var meeting = Importer.ImportTranscript(file, folder, Db, Settings);
            Runner.Wake();
            Changed?.Invoke(null);
            Reveal?.Invoke(meeting.Id!.Value);
        }
        catch (Exception e) when (e is ImportException or IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Error?.Invoke(e.Message);
        }
    }

    /// <summary>Markdown 當成使用者筆記：有選會議就加到那場，沒有就建一場新的（R3.5）。回傳要顯示的會議</summary>
    public long? ImportMarkdownNotes(IReadOnlyList<string> files, long? folder, long? selected)
    {
        long? shown = null;
        foreach (var file in files)
        {
            string text;
            try { text = File.ReadAllText(file); } catch (IOException) { continue; }
            if (selected is long id && Db.Meeting(id) is { } meeting)
            {
                var merged = meeting.UserNotes.Length == 0 ? text : meeting.UserNotes + "\n\n" + text;
                Perform(id, () => Db.UpdateUserNotes(id, merged));
                shown = id;
            }
            else
            {
                try
                {
                    var created = Db.InsertMeeting(new Meeting
                    {
                        MeetingDate = DateText.String(Importer.Today), SourceFilename = Path.GetFileName(file), UserNotes = text,
                        Source = "transcript", FolderId = folder, Language = Settings.DefaultMeetingLanguage.Code(),
                    }, null);
                    Perform(null, () => Db.UpdateUserNotes(created.Id!.Value, text));
                    shown = selected = created.Id;
                }
                catch (Microsoft.Data.Sqlite.SqliteException e) { Error?.Invoke(e.Message); }
            }
        }
        if (shown is long s) Reveal?.Invoke(s);
        return shown;
    }
}
