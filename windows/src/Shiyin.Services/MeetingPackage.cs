using System.IO.Compression;
using System.Text;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>
/// 整場會議封包 .shiyin（M§10、R7.4、R3.3）：zip 的根目錄有 manifest.json、meeting.json、transcript.json、audio.*，
/// 跟 Mac 互相匯入（design-windows §13）。JSON 的格式在 Core 的 PackageJson，跟 Mac 的標準答案比對過
/// </summary>
public static class MeetingPackage
{
    public sealed class PackageException(string message) : Exception(message)
    {
        public static PackageException Invalid(string reason) => new(L.F("這不是有效的拾音封包：%@", reason));
        public static PackageException TooNew(int version) => new(L.F("這個封包是新版拾音匯出的（格式 %lld），請先更新拾音再匯入", version));
    }

    /// <summary>
    /// progress：完成的比例（R120、design-windows §11.53）：錄音一段一段放進 zip（每 1 MB），照寫了多少位元組回報；
    /// 取消時停下來、刪掉寫到一半的檔案（丟 OperationCanceledException）。includeAudio：雲端紀錄的內容封包不帶錄音（錄音另外傳，M§117）
    /// </summary>
    public static void Export(ExportBundle b, string destination, ShiyinPaths paths, string appVersion,
        IProgress<double>? progress = null, CancellationToken cancel = default, bool includeAudio = true)
    {
        var m = b.Meeting;
        string? audioName = includeAudio && paths.HasAudio(m) ? "audio." + Importer.Extension(m.AudioFile) : null;
        var temp = destination + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                Add(zip, "manifest.json", PackageJson.Write(new PackageJson.Manifest(PackageJson.FormatVersion, appVersion, Clock.Now(), audioName)));
                Add(zip, "meeting.json", PackageJson.Write(new PackageJson.MeetingInfo(
                    m.Title, m.TitleLocked, m.MeetingDate, m.Participants, m.SourceFilename, m.DurationSeconds, m.TemplateId, m.UserNotes,
                    m.Channels, b.FolderName, m.Language, b.Notes, m.NotesBy,
                    b.Speakers.Select(s => (s.Key, s.Value)).ToList(), b.Bookmarks.Select(x => (x.Time, x.Label)).ToList())));
                Add(zip, "transcript.json", PackageJson.Write(b.Segments.Select(s =>
                    new PackageJson.SegmentInfo(s.Start, s.End, s.Text, s.LowConfidence, s.Speaker))));
                // 錄音已經壓縮過，不再壓；自己一段一段複製，才回報得了進度、取消得了
                progress?.Report(0.05);
                if (audioName is not null) CopyIntoZip(zip, paths.AudioPath(m), audioName, progress, cancel);
                cancel.ThrowIfCancellationRequested();
                // 參考文件（M§39.5）：原始檔不在了的那份不放（不然匯入時會被當成壞掉的封包）
                var documents = b.Documents.Concat(b.Screens).Where(d => File.Exists(paths.DocumentPath(d))).ToList();
                if (documents.Count > 0)
                {
                    var entries = PackageJson.DocumentEntries(documents);
                    foreach (var (entry, document) in entries.Zip(documents))
                        zip.CreateEntryFromFile(paths.DocumentPath(document), entry.File, CompressionLevel.Optimal);
                    Add(zip, "documents.json", PackageJson.Write(entries));
                }
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: true);
            progress?.Report(1);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>錄音放進 zip（不壓縮）：每 1 MB 回報 5～95%、看一次取消</summary>
    static void CopyIntoZip(ZipArchive zip, string source, string name, IProgress<double>? progress, CancellationToken cancel)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        entry.LastWriteTime = ZipTime(File.GetLastWriteTime(source));
        using var input = File.OpenRead(source);
        using var output = entry.Open();
        var buffer = new byte[1 << 20];
        long done = 0, total = Math.Max(1, input.Length);
        int n;
        while ((n = input.Read(buffer)) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            output.Write(buffer, 0, n);
            done += n;
            progress?.Report(0.05 + 0.9 * done / total);
        }
    }

    /// <summary>
    /// zip 記的修改時間只能是 1980～2107 年，超出的設下去會丟例外：換成 1980-01-01（同 .NET 的 CreateEntryFromFile，
    /// 改成自己複製之前就是這樣）
    /// </summary>
    static DateTime ZipTime(DateTime time) => time.Year is < 1980 or > 2107 ? new DateTime(1980, 1, 1, 0, 0, 0) : time;

    static void Add(ZipArchive zip, string name, string text)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>
    /// folder：封包沒帶資料夾時放進的資料夾（目前正在看的那個）；封包帶的是資料夾的名字，用名字找（沒有就建）那個資料夾（R118、M§92.4）。
    /// 在背景執行（M§21.13）。只讀根目錄的這幾個檔案，不解開整個 zip：封包可能來自別人，裡面的路徑可以指到這台電腦上的任何地方。
    /// sharedFrom、sharedId：從企業伺服器的分享匯入時的分享者和分享 id（M§99.4），跟會議一起寫進去
    /// </summary>
    /// <param name="folderFromPackage">false 時不照封包裡的資料夾名字建資料夾（雲端紀錄用雲端的資料夾 id，名字可能是改名前的，M§117.3）</param>
    public static Meeting Import(string path, AppDatabase db, ShiyinPaths paths, long? folder = null, string? sharedFrom = null, string? sharedId = null,
                                 bool folderFromPackage = true)
    {
        using var zip = OpenZip(path);
        var (info, segments, audio, documents) = Unpack(zip);
        var meeting = db.InsertMeeting(new Meeting
        {
            Title = info.Title, TitleLocked = info.TitleLocked, MeetingDate = info.MeetingDate, Participants = info.Participants,
            SourceFilename = info.SourceFilename, DurationSeconds = info.DurationSeconds, NotesBy = info.NotesBy,
            TemplateId = info.TemplateId, UserNotes = info.UserNotes, Source = "package", Channels = info.Channels,
            FolderId = string.IsNullOrEmpty(info.Folder) || !folderFromPackage ? folder : db.CreateFolder(info.Folder), Language = info.Language ?? "zh",
            SharedFrom = sharedFrom, SharedId = sharedId,
        }, audio is null ? null : ImportRules.SafeExtension(audio.Name));
        var id = meeting.Id!.Value;
        try
        {
            if (audio is not null)
            {
                paths.EnsureDirectories();
                audio.ExtractToFile(paths.AudioPath(meeting), overwrite: true);
            }
            db.SaveTranscript(id, segments.Select((s, i) => new Segment
            {
                MeetingId = id, Seq = i, Start = s.Start, End = s.End, Text = s.Text, LowConfidence = s.LowConfidence,
                Speaker = s.Speaker, Kind = "final",
            }).ToList(), info.DurationSeconds ?? 0, 0);
            foreach (var (idx, name) in info.Speakers) db.RenameSpeaker(id, idx, name);
            foreach (var (time, label) in info.Bookmarks) db.AddBookmark(id, time, label);
            if (info.Notes is not null) db.SaveNotes(id, info.Notes, info.NotesBy, L.T("匯入"));
            db.UpdateUserNotes(id, info.UserNotes);
            foreach (var (doc, entry) in documents)
                DocumentStore.Save(entry, doc.Name, DocumentKinds.Parse(doc.Kind)!.Value, doc.Pages, doc.Ocr, id, db, paths, doc.At);
            return db.Meeting(id) ?? meeting;
        }
        catch
        {
            try { db.DeleteMeeting(id); } catch (Microsoft.Data.Sqlite.SqliteException) { }
            if (meeting.AudioFile.Length > 0) try { File.Delete(paths.AudioPath(meeting)); } catch (IOException) { }
            throw;
        }
    }

    /// <summary>
    /// 雲端紀錄（M§117.3）：把別台的版本套用到這台已經有的那場。會議的資訊、段落、說話者的名字、重點、筆記、會議紀錄、
    /// 參考文件換成封包的；這台才有的（說話者連到的認識的人、聲紋）照舊。錄音、資料夾、垃圾桶由呼叫的人處理（同 Mac 的 MeetingPackage.apply）
    /// </summary>
    public static void Apply(string path, long id, AppDatabase db, ShiyinPaths paths)
    {
        using var zip = OpenZip(path);
        var (info, segments, _, documents) = Unpack(zip);
        if (db.Meeting(id) is not { } meeting) return;
        meeting.Title = info.Title;
        meeting.TitleLocked = info.TitleLocked;
        meeting.MeetingDate = info.MeetingDate;
        meeting.Participants = info.Participants;
        meeting.SourceFilename = info.SourceFilename;
        meeting.DurationSeconds = info.DurationSeconds;
        meeting.TemplateId = info.TemplateId;
        meeting.UserNotes = info.UserNotes;
        meeting.Channels = info.Channels;
        meeting.Language = info.Language ?? "zh";
        db.UpdateMeeting(meeting);
        // 段落：說話者的名字、連到的人照編號保留，再換成封包的名字
        var speakerCount = Math.Max(info.Speakers.Select(s => s.Idx).DefaultIfEmpty(0).Max(), segments.Select(s => s.Speaker ?? 0).DefaultIfEmpty(0).Max());
        db.SaveTranscript(id, segments.Select((s, i) => new Segment
        {
            MeetingId = id, Seq = i, Start = s.Start, End = s.End, Text = s.Text, LowConfidence = s.LowConfidence, Speaker = s.Speaker, Kind = "final",
        }).ToList(), info.DurationSeconds ?? 0, speakerCount);
        foreach (var (idx, name) in info.Speakers) db.RenameSpeaker(id, idx, name);
        foreach (var bookmark in db.Bookmarks(id)) db.DeleteBookmark(bookmark.Id!.Value);
        foreach (var (time, label) in info.Bookmarks) db.AddBookmark(id, time, label);
        // 會議紀錄一樣就不存（不多一個版本紀錄）
        if (info.Notes is not null && MeetingNotes.Decode(meeting.Notes)?.JsonString() != info.Notes.JsonString())
            db.SaveNotes(id, info.Notes, info.NotesBy, L.T("從其他裝置同步"));
        // 參考文件、會議中的畫面：整份換掉
        foreach (var document in db.Documents(id).Concat(db.Screens(id))) db.DeleteDocument(document.Id!.Value);
        foreach (var (doc, entry) in documents)
            DocumentStore.Save(entry, doc.Name, DocumentKinds.Parse(doc.Kind)!.Value, doc.Pages, doc.Ocr, id, db, paths, doc.At);
    }

    static ZipArchive OpenZip(string path)
    {
        try { return ZipFile.OpenRead(path); }
        catch (InvalidDataException) { throw PackageException.Invalid(L.T("壓縮檔讀寫失敗")); }
    }

    /// <summary>讀封包、檢查內容（M§20.10）：manifest、meeting、逐字稿、錄音檔的名字、參考文件都檢查過才回傳</summary>
    static (PackageJson.MeetingInfo Info, List<PackageJson.SegmentInfo> Segments, ZipArchiveEntry? Audio,
            List<(PackageJson.DocumentInfo Info, ZipArchiveEntry Entry)> Documents) Unpack(ZipArchive zip)
    {
        {
            var manifest = Read(zip, "manifest.json") is { } mj ? PackageJson.ReadManifest(mj) : null;
            if (manifest is null) throw PackageException.Invalid(L.T("缺少 manifest.json"));
            if (manifest.Format > PackageJson.FormatVersion) throw PackageException.TooNew(manifest.Format);
            var info = Read(zip, "meeting.json") is { } ij ? PackageJson.ReadMeeting(ij) : null;
            if (info is null) throw PackageException.Invalid(L.T("缺少 meeting.json"));
            // transcript.json 存在卻讀不出來就報錯，不要當成沒有逐字稿（M§20.10、R18.10）
            var segments = new List<PackageJson.SegmentInfo>();
            if (Read(zip, "transcript.json") is { } tj)
                segments = PackageJson.ReadSegments(tj) ?? throw PackageException.Invalid(L.T("transcript.json 讀不出來"));
            ZipArchiveEntry? audio = null;
            if (manifest.Audio is { } audioName)
            {
                audio = Entry(zip, audioName);
                if (audioName.Length == 0 || audioName.StartsWith('.') || audioName.IndexOfAny(['/', '\\', ':']) >= 0 || audio is null)
                    throw PackageException.Invalid(L.T("封包裡的錄音檔不正確"));
            }

            // 參考文件（M§39.5）：先全部檢查過，再建立會議
            var documents = new List<(PackageJson.DocumentInfo Info, ZipArchiveEntry Entry)>();
            if (Read(zip, "documents.json") is { } dj)
            {
                var list = PackageJson.ReadDocuments(dj) ?? throw PackageException.Invalid(L.T("封包裡的文件不正確"));
                foreach (var info2 in list)
                {
                    if (DocumentKinds.Parse(info2.Kind) is null || !PackageJson.IsSafeDocumentPath(info2.File) || Entry(zip, info2.File) is not { } entry)
                        throw PackageException.Invalid(L.T("封包裡的文件不正確"));
                    documents.Add((info2, entry));
                }
            }

            return (info, segments, audio, documents);
        }
    }

    /// <summary>根目錄的檔案（不接受子資料夾裡的同名檔案）</summary>
    static ZipArchiveEntry? Entry(ZipArchive zip, string name) => zip.Entries.FirstOrDefault(e => e.FullName == name);

    static string? Read(ZipArchive zip, string name)
    {
        if (Entry(zip, name) is not { } entry) return null;
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
