using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Services.Capture;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 雲端紀錄（R144、M§117、design-windows §11.72）：本機資料（trigger、上傳中又改、衝突、刪除、只存之後的），
/// 兩台 Windows 透過假的伺服器互相同步（新增、錄音、改了只傳文字、衝突、兩份都留、永久刪除）
/// </summary>
public sealed partial class EnterpriseTests
{
    sealed partial class FakeEnterprise
    {
        /// <summary>info 的 records.enabled（雲端紀錄的模組）</summary>
        public bool Records;

        public sealed class StoredRecord
        {
            public int Revision;
            public long Seq;
            public bool Deleted;
            public bool Purged;
            public JsonObject Meta = [];
            public byte[] Content = [];
            public string ContentSha = "";
            public byte[]? Audio;
            public string? AudioSha;
        }

        sealed class PendingUpload
        {
            public required string Id;
            public required int Base;
            public required JsonObject Meta;
            public required string ContentSha;
            public byte[]? Content;
            public byte[]? Audio;
            public string? AudioSha;
            public bool KeepAudio;
            public readonly Dictionary<string, MemoryStream> Parts = [];
            public readonly Dictionary<string, long> Sizes = [];
        }

        public readonly Dictionary<string, StoredRecord> StoredRecords = [];
        readonly Dictionary<string, PendingUpload> pendingUploads = [];
        long recordSeq;
        public int FoldersRevision;
        public JsonArray RecordFolders = [];
        /// <summary>送出內容或錄音（content、audio）之前：下載途中使用者改了東西、換了帳號</summary>
        public Func<string, Task>? OnRecordDownload;
        /// <summary>每個上傳的要求（PUT、PATCH）收到時</summary>
        public Func<Task>? OnRecordUpload;
        /// <summary>收到一塊內容或錄音（content、audio）、還沒回應時：上傳到一半使用者改了東西</summary>
        public Func<string, Task>? OnRecordPart;
        /// <summary>收到的錄音上傳幾次（改了只傳文字時不會再傳）</summary>
        public int AudioUploads;
        /// <summary>
        /// 在伺服器上壞掉的那幾場（M§117.3）：「雲端 id 段落」（content、audio、put、delete）→ 回的狀態碼，0 是傳到一半斷線，200 是傳得完、內容是壞的。
        /// id 寫 * 是第一個來要的那一場
        /// </summary>
        public readonly ConcurrentDictionary<string, int> BrokenRecords = new();
        /// <summary>壞掉的那幾場被要了幾次，照順序</summary>
        public readonly ConcurrentQueue<string> BrokenAsked = new();
        /// <summary>回完一次壞掉的之後（接著整個網路斷了）</summary>
        public Action? AfterBroken;
        /// <summary>雲端紀錄的要求全部斷線（網路斷了）</summary>
        public volatile bool RecordsUnreachable;
        /// <summary>公司伺服器的授權到期：寫入（資料夾、會議）回 402，拉、下載照常</summary>
        public volatile bool RecordsUnlicensed;
        /// <summary>一個人的空間（bytes）：放不下的那一場回 413，用量不會超過它（同伺服器）</summary>
        public long? RecordsQuota;
        /// <summary>收到幾次「要存這一場」（PUT，連同被擋下的）</summary>
        public int RecordPuts;

        long UsedBytes() { lock (StoredRecords) return StoredRecords.Values.Where(r => !r.Deleted).Sum(r => (long)r.Content.Length + (r.Audio?.Length ?? 0)); }

        void Commit(StoredRecord record, PendingUpload upload)
        {
            record.Revision++;
            record.Seq = ++recordSeq;
            record.Meta = upload.Meta;
            record.ContentSha = upload.ContentSha;
            if (upload.Content is not null) record.Content = upload.Content;
            if (upload.Audio is not null) (record.Audio, record.AudioSha) = (upload.Audio, upload.AudioSha);
            else if (!upload.KeepAudio) (record.Audio, record.AudioSha) = (null, null);
        }

        static JsonObject Describe(string id, StoredRecord r)
        {
            var o = new JsonObject { ["id"] = id, ["revision"] = r.Revision, ["deleted"] = r.Deleted };
            if (r.Deleted) { o["purged"] = r.Purged; return o; }
            o["meta"] = r.Meta.DeepClone();
            if (r.AudioSha is not null) o["audio"] = new JsonObject { ["sha256"] = r.AudioSha, ["bytes"] = r.Audio!.Length, ["channels"] = 1 };
            return o;
        }

        async Task<bool> HandleRecords(HttpListenerContext c, string method, string path, byte[] body)
        {
            if (!path.StartsWith("/api/v1/records")) return false;
            var query = c.Request.QueryString;
            var parts = path["/api/v1/records".Length..].Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            var (asked, step) = (method, parts) switch
            {
                ("GET", [var id, var file]) => (id, file),
                ("PUT", [var id]) when id != "folders" => (id, "put"),
                ("DELETE", [var id]) => (id, "delete"),
                _ => ("", ""),
            };
            if (asked.Length > 0)
            {
                if (BrokenRecords.TryRemove($"* {step}", out var first)) BrokenRecords[$"{asked} {step}"] = first;
                if (BrokenRecords.TryGetValue($"{asked} {step}", out var status))
                {
                    BrokenAsked.Enqueue($"{asked} {step}");
                    AfterBroken?.Invoke();
                    if (status == 200)
                    {
                        await c.Response.OutputStream.WriteAsync(new byte[500]);
                        c.Response.Close();
                        return true;
                    }
                    if (status > 0) { await Error(c, status, "server_error"); return true; }
                    // 說有 1000 個位元組，送了一半就斷
                    c.Response.ContentLength64 = 1000;
                    await c.Response.OutputStream.WriteAsync(new byte[500]);
                    c.Response.Abort();
                    return true;
                }
            }
            if (RecordsUnreachable) { c.Response.Abort(); return true; }
            if (step == "put") RecordPuts++;
            if (RecordsUnlicensed && method == "PUT") { await Error(c, 402, "license_required", "授權到期了"); return true; }
            switch (method, parts.Length > 0 ? parts[0] : "")
            {
                case ("GET", "changes"):
                {
                    var since = long.TryParse(query["since"], out var s) ? s : 0;
                    JsonArray list;
                    lock (StoredRecords) list = new JsonArray([.. StoredRecords.Where(p => p.Value.Seq > since && p.Value.Revision > 0).OrderBy(p => p.Value.Seq)
                        .Select(p => (JsonNode)Describe(p.Key, p.Value))]);
                    await Json(c, 200, new JsonObject { ["records"] = list, ["cursor"] = recordSeq.ToString(), ["more"] = false });
                    return true;
                }
                case ("GET", "folders"):
                    await Json(c, 200, new JsonObject { ["revision"] = FoldersRevision, ["folders"] = RecordFolders.DeepClone() });
                    return true;
                case ("PUT", "folders"):
                {
                    var o = JsonNode.Parse(body)!.AsObject();
                    if (o["baseRevision"]!.GetValue<int>() != FoldersRevision) { await Error(c, 409, "conflict"); return true; }
                    RecordFolders = o["folders"]!.AsArray();
                    await Json(c, 200, new JsonObject { ["revision"] = ++FoldersRevision });
                    return true;
                }
                case ("GET", "usage"):
                    lock (StoredRecords)
                        _ = Json(c, 200, new JsonObject
                        {
                            ["count"] = StoredRecords.Values.Count(r => !r.Deleted && r.Revision > 0),
                            ["usedBytes"] = UsedBytes(), ["quotaBytes"] = RecordsQuota ?? AccountRecords?["limit"]?.GetValue<long>() ?? 20_000_000_000,   // 雲端：同帳號資料的上限
                        });
                    return true;
                case ("DELETE", "") when query["confirm"] == "all":
                    lock (StoredRecords) foreach (var r in StoredRecords.Values.Where(r => !r.Deleted)) (r.Deleted, r.Purged, r.Revision, r.Seq) = (true, true, r.Revision + 1, ++recordSeq);
                    (FoldersRevision, RecordFolders) = (0, []);   // 同伺服器：資料夾的清單也一起刪
                    await Json(c, 200, new JsonObject { ["ok"] = true });
                    return true;
                case ("DELETE", var id):
                {
                    StoredRecord? r;
                    lock (StoredRecords) StoredRecords.TryGetValue(id, out r);
                    if (r is null || r.Deleted) { await Error(c, 404, "not_found"); return true; }
                    if (int.TryParse(query["baseRevision"], out var b) && b != r.Revision) { await Json(c, 409, new JsonObject { ["revision"] = r.Revision }); return true; }
                    lock (StoredRecords) (r.Deleted, r.Revision, r.Seq) = (true, r.Revision + 1, ++recordSeq);
                    await Json(c, 200, new JsonObject { ["revision"] = r.Revision });
                    return true;
                }
                case ("PUT", var id):
                {
                    if (OnRecordUpload is { } uploading) await uploading();
                    var o = JsonNode.Parse(body)!.AsObject();
                    var baseRevision = o["baseRevision"]!.GetValue<int>();
                    StoredRecord record;
                    lock (StoredRecords) record = StoredRecords.TryGetValue(id, out var existing) ? existing : StoredRecords[id] = new StoredRecord();
                    if (record.Revision != baseRevision)
                    {
                        await Json(c, 409, new JsonObject { ["revision"] = record.Revision, ["deleted"] = record.Deleted });
                        return true;
                    }
                    var upload = new PendingUpload
                    {
                        Id = id, Base = baseRevision, Meta = o["meta"]!.AsObject().DeepClone().AsObject(), ContentSha = o["content"]!["sha256"]!.GetValue<string>(),
                        KeepAudio = o["audio"] is JsonValue keep && keep.GetValue<string>() == "keep",
                    };
                    var uploads = new JsonArray();
                    if (upload.ContentSha != record.ContentSha) { uploads.Add("content"); upload.Sizes["content"] = o["content"]!["bytes"]!.GetValue<long>(); }
                    if (o["audio"] is JsonObject audio)
                    {
                        uploads.Add("audio");
                        upload.Sizes["audio"] = audio["bytes"]!.GetValue<long>();
                        upload.AudioSha = audio["sha256"]!.GetValue<string>();
                    }
                    if (RecordsQuota is { } quota && UsedBytes() + upload.Sizes.Values.Sum() > quota)
                    {
                        await Json(c, 413, new JsonObject { ["kind"] = "too_large", ["usedBytes"] = UsedBytes(), ["quotaBytes"] = quota, ["message"] = "空間滿了" });
                        return true;
                    }
                    if (uploads.Count == 0)
                    {
                        upload.Content = record.Content;
                        lock (StoredRecords) Commit(record, upload);
                        await Json(c, 200, new JsonObject { ["revision"] = record.Revision });
                        return true;
                    }
                    var token = Guid.NewGuid().ToString("N");
                    lock (StoredRecords) pendingUploads[token] = upload;
                    await Json(c, 202, new JsonObject { ["pending"] = token, ["uploads"] = uploads });
                    return true;
                }
                case ("PATCH", var id) when parts.Length == 4 && parts[1] == "uploads":
                {
                    PendingUpload? upload;
                    lock (StoredRecords) pendingUploads.TryGetValue(parts[2], out upload);
                    if (upload is null || upload.Id != id) { await Error(c, 404, "not_found"); return true; }
                    var part = parts[3];
                    if (OnRecordPart is { } receiving) await receiving(part);
                    if (!upload.Parts.TryGetValue(part, out var stream)) upload.Parts[part] = stream = new MemoryStream();
                    var offset = long.Parse(c.Request.Headers["Upload-Offset"]!);
                    if (offset != stream.Length)
                    {
                        c.Response.Headers["Upload-Offset"] = stream.Length.ToString();
                        await Error(c, 409, "offset");
                        return true;
                    }
                    stream.Write(body);
                    if (stream.Length < upload.Sizes[part])
                    {
                        c.Response.StatusCode = 204;
                        c.Response.Headers["Upload-Offset"] = stream.Length.ToString();
                        c.Response.Close();
                        return true;
                    }
                    if (part == "audio") { upload.Audio = stream.ToArray(); AudioUploads++; }
                    else upload.Content = stream.ToArray();
                    if (upload.Sizes.Keys.Any(k => !upload.Parts.TryGetValue(k, out var s) || s.Length < upload.Sizes[k]))
                    {
                        c.Response.StatusCode = 204;
                        c.Response.Headers["Upload-Offset"] = stream.Length.ToString();
                        c.Response.Close();
                        return true;
                    }
                    StoredRecord record;
                    lock (StoredRecords)
                    {
                        record = StoredRecords[id];
                        if (upload.Content is null) upload.Content = record.Content;
                        Commit(record, upload);
                        pendingUploads.Remove(parts[2]);
                    }
                    await Json(c, 200, new JsonObject { ["revision"] = record.Revision });
                    return true;
                }
                case ("GET", var id) when parts.Length == 2:
                {
                    StoredRecord? r;
                    lock (StoredRecords) StoredRecords.TryGetValue(id, out r);
                    var bytes = parts[1] == "audio" ? r?.Audio : r?.Content;
                    if (r is null || bytes is null) { await Error(c, 404, "not_found"); return true; }
                    if (OnRecordDownload is { } wait) await wait(parts[1]);
                    if (int.TryParse(query["revision"], out var revision) && revision != r.Revision) { await Error(c, 409, "revision"); return true; }
                    c.Response.StatusCode = 200;
                    await c.Response.OutputStream.WriteAsync(bytes);
                    c.Response.Close();
                    return true;
                }
            }
            await Error(c, 404, "not_found");
            return true;
        }
    }

    /// <summary>錄完的 WAV「壓縮」成 m4a：照原樣複製（測試不需要真的編碼）</summary>
    sealed class CopyCompressor : IAudioCompressor
    {
        public double? Seconds(string path) => File.Exists(path) ? 60 : null;
        public Task Compress(string wavPath, string m4aPath, CancellationToken cancel)
        {
            File.Copy(wavPath, m4aPath, overwrite: true);
            return Task.CompletedTask;
        }
    }

    /// <summary>一台電腦：自己的 SHIYIN_HOME、資料庫、同步；伺服器、帳號共用（同一個人的兩台電腦）</summary>
    (AppController Controller, AppDatabase Db, ShiyinPaths Paths, CloudRecords Cloud) Device(EnterpriseServer server, string name, IAudioEditor? editor = null,
        IAudioCompressor? compressor = null)
    {
        var paths = new ShiyinPaths(Path.Combine(home.Path, name));
        paths.EnsureDirectories();
        var db = new AppDatabase(paths.Database, paths.Backups);
        opened.Add(db);
        settings.Set(AppSettings.ProviderKey, "none");
        var models = new ModelStore(paths.Models, http, OfflineModels());
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http);
        var runner = new JobRunner(db, settings, paths, models, llm, new WavDecoder(), new NoEngines(), new NoCompressor(), NoPower.Instance);
        var recorder = new Recorder(settings, paths, NoPower.Instance, new Recorder.Hooks((_, _) => [], _ => null, null, _ => null));
        var controller = new AppController(db, settings, paths, models, runner, recorder, new WavDecoder(), null, "5.2.0")
        {
            Enterprise = server, AudioEditor = editor ?? new AudioEdit.WavOnly(),
        };
        return (controller, db, paths, new CloudRecords(controller, server, compressor ?? new CopyCompressor()));
    }

    const string Account = "http://127.0.0.1:8791 it@example.com";

    void Synced(AppDatabase db, long id) => db.MarkCloudSynced(id, Account, Guid.NewGuid().ToString(), 1, null, null);

    [Fact]
    public void CloudTriggersMarkRealChangesOnly()
    {
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        var id = db.InsertMeeting(new Meeting { Title = "週會" }, null).Id!.Value;
        // 還沒算進哪個帳號：改了也不標、內容版本也不換（M§124.7）
        db.RenameSpeaker(id, 1, "Amy");
        Assert.Null(db.CloudMeetingOf(id, Account));
        Assert.Null(db.CloudVersion(id));
        Synced(db, id);
        // 整列寫回、值沒變：不算改過
        var meeting = db.Meeting(id)!;
        db.UpdateMeeting(meeting);
        Assert.Equal(0, db.CloudMeetingOf(id, Account)!.Dirty);
        meeting.Title = "新標題";
        db.UpdateMeeting(meeting);
        Assert.Equal(1, db.CloudMeetingOf(id, Account)!.Dirty);
        foreach (var change in new Action[]
        {
            () => db.SaveTranscript(id, [new Segment { MeetingId = id, Start = 0, End = 2, Text = "大家好", Kind = "final" }], 2, 1),
            () => db.RenameSpeaker(id, 1, "Bob"),
            () => db.AddBookmark(id, 1, "重點"),
            () => db.UpdateUserNotes(id, "我的筆記"),
            () => db.SetTrashed(id, true),
        })
        {
            Synced(db, id);
            change();
            Assert.Equal(1, db.CloudMeetingOf(id, Account)!.Dirty);
        }
        // 錄音中的即時段落不算
        Synced(db, id);
        db.AppendLiveSegment(id, 3, 4, "即時");
        Assert.Equal(0, db.CloudMeetingOf(id, Account)!.Dirty);
        // 不再同步這場：沒有 link、之後「全部存上去」也不會放上去
        db.ExcludeFromCloud(id);
        meeting = db.Meeting(id)!;
        meeting.Title = "又改了";
        db.UpdateMeeting(meeting);
        Assert.Null(db.CloudMeetingOf(id, Account));
        Assert.Equal(0, db.AssignCloudMeetings(Account, "0000"));
    }

    [Fact]
    public void CloudUploadInFlightKeepsLaterEdits()
    {
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        var id = db.InsertMeeting(new Meeting { Title = "週會" }, null).Id!.Value;
        db.AddToCloud(id, Account);
        var (cloudId, baseRevision) = db.BeginCloudUpload(id, Account);
        Assert.Equal(0, baseRevision);
        Assert.Equal(2, db.CloudMeetingOf(id, Account)!.Dirty);
        // 上傳中又改了：傳完不能當成同步好
        db.UpdateUserNotes(id, "上傳中寫的");
        db.FinishCloudUpload(id, Account, 1, null, null, null);
        Assert.Equal(1, db.CloudMeetingOf(id, Account)!.Dirty);
        Assert.Equal(cloudId, db.CloudMeetingOf(id, Account)!.CloudId);
        db.BeginCloudUpload(id, Account);
        db.FinishCloudUpload(id, Account, 2, null, null, null);
        Assert.Equal(0, db.CloudMeetingOf(id, Account)!.Dirty);

        // 兩台都改了、這台的比較晚：版本記成雲端的、維持要上傳（M§117.4）
        db.UpdateUserNotes(id, "又改了");
        db.KeepLocalVersion(id, Account, 5, null);
        Assert.Equal([id], db.CloudMeetingsToPush(Account));
        Assert.Equal(5, db.CloudMeetingOf(id, Account)!.Revision);
        // v27 之前記的衝突：清掉、照樣上傳
        db.Write(d => d.Execute("UPDATE cloud_links SET conflict = 7 WHERE meeting_id = ?", id));
        Assert.Empty(db.CloudMeetingsToPush(Account));
        Assert.Equal(1, db.ClearCloudConflicts(Account));
        Assert.Equal([id], db.CloudMeetingsToPush(Account));
        // 永久刪除：記下要通知雲端（版本是上次同步的）；還沒上傳過的不記
        db.FinishCloudUpload(id, Account, 6, null, null, null);
        db.DeleteMeeting(id);
        Assert.Equal([6], db.CloudDeletes(Account).Select(d => d.BaseRevision));
        db.RemoveCloudDelete(Account, cloudId);
        var fresh = db.InsertMeeting(new Meeting { Title = "新的" }, null).Id!.Value;
        db.AddToCloud(fresh, Account);
        db.DeleteMeeting(fresh);
        Assert.Empty(db.CloudDeletes(Account));

        // 只存之後的：打開之前的會議不算
        var old = db.InsertMeeting(new Meeting { Title = "舊的" }, null).Id!.Value;
        db.EnableCloud(Account, "2999-01-01T00:00:00Z");
        Assert.Equal(0, db.AssignCloudMeetings(Account, "2999-01-01T00:00:00Z"));
        db.EnableCloud(Account, null);
        Assert.Equal(1, db.AssignCloudMeetings(Account, db.CloudStateOf(Account)!.EnabledAt!));
        Assert.Equal(Account, db.CloudMeetingOf(old, Account)!.Account);
    }

    /// <summary>接好的錄音就是「edited」這幾個字（測試不需要真的 m4a）</summary>
    sealed class PretendEditor : IAudioEditor
    {
        public IPcmReader Open(string path) => throw new IOException(path);

        public Task<string?> Compose(EditPlan plan, IReadOnlyDictionary<long, string> sources, string directory, CancellationToken cancel)
        {
            var output = Path.Combine(directory, "edit.m4a");
            File.WriteAllText(output, "edited");
            return Task.FromResult<string?>(output);
        }
    }

    /// <summary>
    /// 錄音傳到一半（m4a 傳的就是原檔，長的要好幾分鐘）時編輯會議：照樣換得掉、編輯前的那份收好（R107.13）；
    /// 這一輪傳完的是舊的，那場還是要上傳，接著傳編輯過的
    /// </summary>
    [Fact]
    public async Task EditingWhileTheRecordingUploads()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a", new PretendEditor());
        var errors = new List<string>();
        a.Controller.Error += errors.Add;
        var created = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01", Source = "import", DurationSeconds = 60 }, "m4a");
        var (id, path) = (created.Id!.Value, a.Paths.AudioPath(created));
        File.WriteAllText(path, "original");
        var audio = new List<string>();
        fake.OnRecordPart = async part =>
        {
            if (part != "audio") return;
            audio.Add(File.ReadAllText(path));
            if (audio.Count == 1) await a.Controller.ApplyMeetingEdit(id, new EditPlan([new EditPlan.Piece(id, 1, 30)]), null);
        };
        a.Cloud.Enable(all: true);
        await a.Cloud.Sync();
        await Eventually(() => a.Cloud.Current is CloudRecords.Phase.Idle && !a.Cloud.Running && fake.AudioUploads == 2);
        Assert.Empty(errors);
        Assert.Equal(["original", "edited"], audio);
        Assert.Equal("edited", File.ReadAllText(path));
        Assert.Equal("original", File.ReadAllText(Path.Combine(a.Paths.EditsAudio, $"{id}.m4a")));
        Assert.Equal("edited", System.Text.Encoding.UTF8.GetString(fake.StoredRecords.Values.Single().Audio!));
        Assert.Equal(0, a.Db.CloudMeetingOf(id, a.Cloud.Account!)!.Dirty);
    }

    /// <summary>上傳到一半拾音被關掉（還標著上傳中）：下一次打開的第一輪重新傳，不會等到又改了才傳（M§117.3）</summary>
    [Fact]
    public async Task UploadCutOffByQuittingStartsOver()
    {
        var (a, b) = await TwoComputers();
        a.Controller.UpdateInfo(a.Id, "關掉之前改的", "2026-12-01", "");
        a.Db.BeginCloudUpload(a.Id, a.Cloud.Account!);
        await a.Sync();
        Assert.Equal(0, a.Link.Dirty);
        await b.Sync();
        Assert.Equal("關掉之前改的", b.Db.Meeting(b.Id)!.Title);
    }

    /// <summary>轉 AAC 要幾秒到幾十秒：這段時間做的事</summary>
    sealed class SlowCompressor(Func<Task> during) : IAudioCompressor
    {
        bool done;
        public double? Seconds(string path) => File.Exists(path) ? 60 : null;

        public async Task Compress(string wavPath, string m4aPath, CancellationToken cancel)
        {
            var sound = File.ReadAllBytes(wavPath);
            if (!done) { done = true; await during(); }
            File.WriteAllBytes(m4aPath, sound);
        }
    }

    /// <summary>
    /// 上傳前錄音在轉 AAC 時改了標題、剪短了：這一次傳的還是改之前的內容，不能記成改之後的版本。
    /// 記錯的話，剛好在兩次上傳之間拉到的那台看到同一個版本就不再下載，一直停在舊的（M§117.3）
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditingWhileTheRecordingIsConverted(bool trimmed)
    {
        fake.Records = true;
        var server = await SignedIn();
        Computer a = null!;
        a = new Computer(Device(server, "a", new PretendEditor(), new SlowCompressor(async () =>
        {
            if (trimmed) await a.Trim();
            else a.Controller.UpdateInfo(a.Id, "新標題", "2026-12-01", "");
        })));
        var created = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01", Source = "import", DurationSeconds = 60 }, "wav");
        a.Id = created.Id!.Value;
        File.WriteAllText(a.Paths.AudioPath(created), "original");
        // B 在第二次上傳之前拉：拿到改之前的
        var b = new Computer(Device(server, "b", new PretendEditor()));
        var uploads = 0;
        fake.OnRecordUpload = async () =>
        {
            if (++uploads != 2) return;
            b.Cloud.Enable(all: true);
            await b.Sync();
            b.Id = b.Db.MeetingRows(trash: false).Single().Id;
            Assert.Equal(("週會", 60, "original"), (b.Db.Meeting(b.Id)!.Title, b.Db.Meeting(b.Id)!.DurationSeconds, b.Audio));
        };
        a.Cloud.Enable(all: true);
        await a.Sync();
        await a.Sync();
        await b.Sync();
        Assert.Equal(2, uploads);
        foreach (var computer in new[] { a, b })
        {
            var meeting = computer.Db.Meeting(computer.Id)!;
            Assert.Equal(trimmed ? ("週會", 29, "edited") : ("新標題", 60, "original"), (meeting.Title, meeting.DurationSeconds, computer.Audio));
            Assert.Equal(0, computer.Link.Dirty);
        }
    }

    /// <summary>兩台登入同一個帳號、同一場會議（60 秒的錄音，PretendEditor 剪過的就是「edited」）：A 存上去、B 拉下來</summary>
    async Task<(Computer A, Computer B)> TwoComputers()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = new Computer(Device(server, "a", new PretendEditor()));
        var created = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01", Source = "import", DurationSeconds = 60 }, "m4a");
        a.Id = created.Id!.Value;
        File.WriteAllText(a.Paths.AudioPath(created), "original");
        a.Cloud.Enable(all: true);
        await a.Sync();
        var b = new Computer(Device(server, "b", new PretendEditor()));
        b.Cloud.Enable(all: true);
        await b.Sync();
        b.Id = b.Db.MeetingRows(trash: false).Single().Id;
        Assert.Equal("original", b.Audio);
        return (a, b);
    }

    sealed class Computer((AppController Controller, AppDatabase Db, ShiyinPaths Paths, CloudRecords Cloud) device)
    {
        public AppController Controller => device.Controller;
        public AppDatabase Db => device.Db;
        public ShiyinPaths Paths => device.Paths;
        public CloudRecords Cloud => device.Cloud;
        public long Id;
        public string Audio => File.ReadAllText(Paths.AudioPath(Db.Meeting(Id)!));
        public AppDatabase.CloudMeeting Link => Db.CloudMeetingOf(Id, Cloud.Account!)!;

        public async Task Sync()
        {
            await Cloud.Sync();
            await Eventually(() => Cloud.Current is CloudRecords.Phase.Idle && !Cloud.Running);
        }

        public Task Trim() => Controller.ApplyMeetingEdit(Id, new EditPlan([new EditPlan.Piece(Id, 1, 30)]), null);
        public void EditedAt(string at) => Db.Write(d => d.Execute("UPDATE meetings SET cloud_edited_at = ? WHERE id = ?", at, Id));
    }

    /// <summary>B 剪過錄音、A 比較晚改標題：整場以 A 的為準，雲端和 B 的錄音也要是 A 的那一份，不能變成 A 的逐字稿配 B 剪過的錄音</summary>
    [Fact]
    public async Task LaterEditWinsWithItsOwnRecording()
    {
        var (a, b) = await TwoComputers();
        await b.Trim();
        b.EditedAt("2026-01-01T00:00:00Z");
        a.Controller.UpdateInfo(a.Id, "A 晚改的", "2026-12-01", "");
        await b.Sync();
        Assert.Equal("edited", System.Text.Encoding.UTF8.GetString(fake.StoredRecords.Values.Single().Audio!));
        await a.Sync();
        await b.Sync();
        Assert.Equal(("A 晚改的", 60, "original"), (b.Db.Meeting(b.Id)!.Title, b.Db.Meeting(b.Id)!.DurationSeconds, b.Audio));
        Assert.Equal("original", System.Text.Encoding.UTF8.GetString(fake.StoredRecords.Values.Single().Audio!));
    }

    /// <summary>反過來：A 剪過錄音、B 比較晚改標題：照 B 的，A 的錄音也要換回雲端那一份（A 剪過的還沒傳上去，雲端的錄音看起來沒有變）</summary>
    [Fact]
    public async Task EarlierTrimGivesWayWithItsRecording()
    {
        var (a, b) = await TwoComputers();
        await a.Trim();
        a.EditedAt("2026-01-01T00:00:00Z");
        b.Controller.UpdateInfo(b.Id, "B 晚改的", "2026-12-01", "");
        await b.Sync();
        await a.Sync();
        Assert.Equal(("B 晚改的", 60, "original"), (a.Db.Meeting(a.Id)!.Title, a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio));
        Assert.Equal(0, a.Link.Dirty);
        Assert.Equal("original", System.Text.Encoding.UTF8.GetString(fake.StoredRecords.Values.Single().Audio!));
    }

    /// <summary>
    /// A 還原了、編輯前的錄音還搬不回來（檔案被開著，design-windows §11.40）：先不傳（會變成編輯前的逐字稿配編輯過的錄音），
    /// 別台的修改也先不套用；放好之後標成要上傳，兩樣一起傳
    /// </summary>
    [Fact]
    public async Task RecordingThatIsNotInPlaceWaits()
    {
        var (a, b) = await TwoComputers();
        await a.Trim();
        await a.Sync();
        await b.Sync();
        Assert.Equal("edited", b.Audio);
        FakeEnterprise.StoredRecord Stored() => fake.StoredRecords.Values.Single();
        var stamp = RecordingFiles.Stamp(a.Db.EditRecord(a.Id));
        a.Db.RestoreEdit(a.Id);
        File.Move(a.Paths.AudioPath(a.Db.Meeting(a.Id)!), Path.Combine(a.Paths.Audio, RecordingFiles.SwapName(a.Id, "m4a", stamp, RecordingFiles.Aside)));
        var revision = Stored().Revision;
        await a.Sync();
        Assert.Equal((revision, 1), (Stored().Revision, a.Link.Dirty));
        b.Controller.UpdateInfo(b.Id, "B 先改的", "2026-12-01", "");
        b.EditedAt("2099-01-01T00:00:00Z");
        await b.Sync();
        await a.Cloud.Sync();
        Assert.Equal(("週會", 60), (a.Db.Meeting(a.Id)!.Title, a.Db.Meeting(a.Id)!.DurationSeconds));

        // 放好了；A 又改了一次（最後改的）：A 的逐字稿、A 的錄音
        a.Controller.RecoverEditedAudio();
        Assert.Equal("original", a.Audio);
        a.EditedAt("2099-01-02T00:00:00Z");
        await a.Sync();
        await b.Sync();
        Assert.Equal("original", System.Text.Encoding.UTF8.GetString(Stored().Audio!));
        Assert.Equal(("週會", 60, "original"), (b.Db.Meeting(b.Id)!.Title, b.Db.Meeting(b.Id)!.DurationSeconds, b.Audio));
        // 逐字稿先傳過（標成同步好了）的話，錄音放好也要再傳一次
        var link = a.Link;
        Assert.Equal(0, link.Dirty);
        File.Move(a.Paths.AudioPath(a.Db.Meeting(a.Id)!), Path.Combine(a.Paths.EditsAudio, $"{a.Id}.m4a"));
        a.Controller.RecoverEditedAudio();
        Assert.Equal(("original", 1), (a.Audio, a.Link.Dirty));
    }

    /// <summary>
    /// 錄好還沒轉錄就存上去、B 轉錄好了；A 還沒拿到就改了標題（比較晚）：整場照 A 的，但 A 沒有逐字稿，先把 B 轉好的逐字稿、說話者、語言、
    /// 會議紀錄拿來補再傳，雲端那一份不會變成空的（B 沒有開機，之後的新電腦也拿得到）。A 剪過錄音的不算（逐字稿跟錄音對不上了）
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaterEditWithoutATranscriptKeepsTheOtherOne(bool trimmed)
    {
        var (a, b) = await TwoComputers();
        b.Db.SaveTranscript(b.Id, [new Segment { MeetingId = b.Id, Start = 0, End = 2, Text = "おはよう", Speaker = 1, Kind = "final" }], 61, 1,
            detected: (MeetingLanguage.Ja, MeetingLanguage.Zh));
        b.Db.RenameSpeaker(b.Id, 1, "Amy");
        b.Db.SaveNotes(b.Id, new MeetingNotes { Title = "B 整理的" }, "claude", "");
        b.EditedAt("2026-01-01T00:00:00Z");
        if (trimmed) await a.Trim();
        else a.Controller.UpdateInfo(a.Id, "A 晚改的", "2026-12-01", "");
        var editedAt = a.Db.CloudEditedAt(a.Id);
        a.Db.Enqueue(a.Id, JobKind.Transcribe);
        var job = a.Db.ClaimNext(JobLane.Transcribe)!;
        await b.Sync();
        await a.Sync();
        // 不用再轉的停掉、算做完（逐字稿都在了，不能寫「已取消轉錄」）；對不上的照樣轉完再傳
        Assert.Equal(trimmed ? JobStatus.Running : JobStatus.Done, a.Db.JobStatusOf(job.Id!.Value));
        Assert.Equal(trimmed ? 1 : 0, a.Link.Dirty);
        Assert.Equal(trimmed ? [] : ["おはよう"], a.Db.Segments(a.Id).Select(s => s.Text));
        if (trimmed) a.Db.CancelJobs(a.Id);
        await a.Sync();
        await b.Sync();
        await a.Sync();
        foreach (var computer in new[] { a, b })
        {
            var meeting = computer.Db.Meeting(computer.Id)!;
            Assert.Equal(0, computer.Link.Dirty);
            Assert.Equal(trimmed ? "edited" : "original", computer.Audio);
            Assert.Equal(trimmed ? "週會" : "A 晚改的", meeting.Title);
            Assert.Equal(trimmed ? [] : ["おはよう"], computer.Db.Segments(computer.Id).Select(s => s.Text));
            if (trimmed) continue;
            Assert.Equal("Amy", computer.Db.Speakers(computer.Id).Single().Name);
            Assert.Equal(("ja", 61), (meeting.Language, meeting.DurationSeconds));
            Assert.Equal("B 整理的", MeetingNotes.Decode(meeting.Notes)?.Title);
            // 合併的不是新的修改：改的時間還是 A 的那次
            Assert.Equal(editedAt, computer.Db.CloudEditedAt(computer.Id));
        }
        if (!trimmed) Assert.Equal(LanguageSource.Detected.Code(), b.Db.Meeting(b.Id)!.LanguageSource);
    }

    /// <summary>
    /// A 正在轉錄（還有排著的）時，B 剪短了同一場：A 套用之後取消，不然轉完會把整份舊錄音的逐字稿存回來、再傳出去，剪掉的又回來了。
    /// 別台轉錄好了、這台也在轉第一次的，一樣不用轉了；只改標題的照樣轉完
    /// </summary>
    [Theory]
    [InlineData("改標題", JobStatus.Running)]
    [InlineData("剪短", JobStatus.Cancelled)]
    [InlineData("轉錄好了", JobStatus.Done)]
    public async Task ChangesFromAnotherComputerStopTheTranscription(string change, JobStatus status)
    {
        var (a, b) = await TwoComputers();
        a.Db.Enqueue(a.Id, JobKind.Transcribe);
        var job = a.Db.ClaimNext(JobLane.Transcribe)!;
        a.Db.Enqueue(a.Id, JobKind.Compress);
        if (change == "剪短") await b.Trim();
        else if (change == "改標題") b.Controller.UpdateInfo(b.Id, "B 改的", "2026-12-01", "");
        else b.Db.SaveTranscript(b.Id, [new Segment { MeetingId = b.Id, Start = 0, End = 2, Text = "大家好", Speaker = 1, Kind = "final" }], 60, 1);
        await b.Sync();
        await a.Sync();
        Assert.Equal(change == "剪短" ? "edited" : "original", a.Audio);
        Assert.Equal(status, a.Db.JobStatusOf(job.Id!.Value));
        Assert.Equal(status == JobStatus.Running, a.Db.HasActiveJobs(a.Id));
        Assert.Equal(change == "轉錄好了" ? ["大家好"] : [], a.Db.Segments(a.Id).Select(s => s.Text));
    }

    /// <summary>
    /// 這台轉錄失敗、取消了，草稿紀錄照樣整理好；B 轉好的逐字稿同步過來之後不能還一直寫「轉錄失敗」「已取消轉錄」（整場照 B 的、只拿逐字稿來補都一樣），
    /// 之後編輯這場也不會當成有一段沒轉錄。還留在伺服器上的工作交出來刪掉。這台本來就有逐字稿的（重新轉錄失敗）照舊
    /// </summary>
    [Theory]
    [InlineData(JobStatus.Failed, false)]
    [InlineData(JobStatus.Cancelled, false)]
    [InlineData(JobStatus.Failed, true)]
    public async Task TranscriptFromAnotherComputerSettlesTheFailedOne(JobStatus status, bool editedHereLater)
    {
        var (a, b) = await TwoComputers();
        a.Db.Enqueue(a.Id, JobKind.Transcribe, """{"remoteId":"server-job"}""");
        a.Db.Finish(a.Db.ClaimNext(JobLane.Transcribe)!.Id!.Value, status, "連不上", "HttpRequestException");
        // 照即時逐字稿先整理的草稿好了；再整理一次時額度用完
        a.Db.SaveNotes(a.Id, new MeetingNotes { Title = "草稿" }, "claude", "草稿", NotesSource.Draft);
        a.Db.Finish(a.Db.Enqueue(a.Id, JobKind.Summarize, """{"draft":true}""").Id!.Value, JobStatus.Failed, "額度用完了");
        await a.Sync();
        await b.Sync();
        Assert.Equal((JobKind.Transcribe, status), (a.Db.LatestJob(a.Id)!.Kind, a.Db.LatestJob(a.Id)!.Status));
        b.Db.SaveTranscript(b.Id, [new Segment { MeetingId = b.Id, Start = 0, End = 2, Text = "大家好", Speaker = 1, Kind = "final" }], 60, 1);
        b.Db.SaveNotes(b.Id, new MeetingNotes { Title = "正式的" }, "claude", "整理", NotesSource.Generated);
        if (editedHereLater)
        {
            b.EditedAt("2026-01-01T00:00:00Z");
            a.Controller.UpdateInfo(a.Id, "A 晚改的", "2026-12-01", "");
        }
        await b.Sync();
        await a.Sync();
        Assert.Equal(["大家好"], a.Db.Segments(a.Id).Select(s => s.Text));
        // 轉錄算做完、沒整理成的草稿不算：列表、會議頁寫「完成」；紀錄是 B 整理好的，不再是草稿
        foreach (var latest in new[] { a.Db.LatestJob(a.Id)!, a.Db.MeetingRows().Single(m => m.Meeting.Id == a.Id).LatestJob! })
            Assert.True(latest is { Kind: JobKind.Transcribe, Status: JobStatus.Done } or { Kind: JobKind.Summarize, Status: JobStatus.Cancelled, Error: null });
        Assert.Equal(("正式的", 0), (MeetingNotes.Decode(a.Db.Meeting(a.Id)!.Notes)!.Title, a.Db.Meeting(a.Id)!.NotesDraft));
        Assert.Equal(0L, a.Db.Read(d => d.Scalar("SELECT COUNT(*) FROM jobs WHERE kind = 'transcribe' AND (status <> 'done' OR payload IS NOT NULL OR error IS NOT NULL)")));

        // 已經有逐字稿、重新轉錄失敗：B 之後改了標題不影響這台的「轉錄失敗」
        a.Db.Enqueue(a.Id, JobKind.Transcribe, """{"remoteId":"again"}""");
        a.Db.Finish(a.Db.ClaimNext(JobLane.Transcribe)!.Id!.Value, JobStatus.Failed, "連不上", "HttpRequestException");
        b.Controller.UpdateInfo(b.Id, "B 改的", "2026-12-01", "");
        b.EditedAt("2099-01-01T00:00:00Z");
        await b.Sync();
        await a.Sync();
        Assert.Equal(("B 改的", JobStatus.Failed), (a.Db.Meeting(a.Id)!.Title, a.Db.LatestJob(a.Id)!.Status));
        Assert.Equal(["again"], a.Db.SupersedeJobs(a.Id).ServerJobs);
    }

    /// <summary>
    /// 雲端換了錄音、這台還沒下載好（一場一場抓，要好幾分鐘）就改了標題：傳上去的還是雲端那一份，不能拿這台舊的錄音蓋掉 B 剪過的。
    /// 這段時間匯出、分享的也不帶這台舊的錄音（B 剪掉的內容會跟著出去）；下載好就照常
    /// </summary>
    [Fact]
    public async Task EditingBeforeTheNewRecordingArrives()
    {
        var (a, b) = await TwoComputers();
        await b.Trim();
        await b.Sync();
        // A 拿到內容、錄音抓不到（網路斷了）
        fake.OnRecordDownload = part => part == "audio" ? throw new IOException("offline") : Task.CompletedTask;
        await a.Cloud.Sync();
        await Eventually(() => !a.Cloud.Running);
        Assert.True(a.Link.AudioPending);
        Assert.Equal((29, "original"), (a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio));
        async Task<string?> ExportedAudio()
        {
            var file = Path.Combine(a.Paths.Tmp, $"{Guid.NewGuid()}.shiyin");
            await a.Controller.Export(ExportItem.Package, "shiyin", true, true, a.Id, file);
            using var zip = System.IO.Compression.ZipFile.OpenRead(file);
            if (zip.Entries.FirstOrDefault(e => e.Name.StartsWith("audio.")) is not { } entry) return null;
            using var reader = new StreamReader(entry.Open());
            return await reader.ReadToEndAsync();
        }
        Assert.Null(await ExportedAudio());
        await Assert.ThrowsAsync<AppController.ExportException>(() => a.Controller.Export(ExportItem.Audio, "m4a", true, true, a.Id, Path.Combine(a.Paths.Tmp, "a.m4a")));
        Assert.Equal("original", a.Audio);   // 只是不帶，會議記的錄音照舊
        a.Controller.UpdateInfo(a.Id, "A 改的", "2026-12-01", "");
        fake.OnRecordDownload = null;
        await a.Sync();
        Assert.Equal("edited", await ExportedAudio());
        await b.Sync();
        Assert.Equal("edited", System.Text.Encoding.UTF8.GetString(fake.StoredRecords.Values.Single().Audio!));
        Assert.Equal((("A 改的", "edited"), ("A 改的", "edited")), ((a.Db.Meeting(a.Id)!.Title, a.Audio), (b.Db.Meeting(b.Id)!.Title, b.Audio)));
        Assert.False(a.Link.AudioPending);
    }

    /// <summary>
    /// A 剪過、B 又剪了一次；A 拿到內容、錄音還沒下載好就還原：放回來的是 A 自己的錄音，不再等 B 那一份，跟著逐字稿傳上去。
    /// B 之後又改了標題的話照 B 的，錄音也要是 B 那一份（雲端的錄音看起來沒有變，A 這邊還沒傳過）
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoringBeforeTheNewRecordingArrives(bool renamedLater)
    {
        var (a, b) = await TwoComputers();
        await a.Trim();
        await a.Sync();
        await b.Sync();
        await b.Controller.ApplyMeetingEdit(b.Id, new EditPlan([new EditPlan.Piece(b.Id, 1, 10)]), null);
        File.WriteAllText(b.Paths.AudioPath(b.Db.Meeting(b.Id)!), "edited twice");
        await b.Sync();
        fake.OnRecordDownload = part => part == "audio" ? throw new IOException("offline") : Task.CompletedTask;
        await a.Cloud.Sync();
        await Eventually(() => !a.Cloud.Running);
        Assert.True(a.Link.AudioPending);
        Assert.Equal((9, "edited"), (a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio));
        await a.Controller.RestoreMeetingEdit(a.Id);
        Assert.Equal((60, "original"), (a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio));
        if (renamedLater)
        {
            a.EditedAt("2026-01-01T00:00:00Z");
            b.Controller.UpdateInfo(b.Id, "B 晚改的", "2026-12-01", "");
            await b.Sync();
        }
        fake.OnRecordDownload = null;
        await a.Sync();
        await b.Sync();
        var last = renamedLater ? (9, "edited twice") : (60, "original");
        Assert.Equal(last.Item2, System.Text.Encoding.UTF8.GetString(fake.StoredRecords.Values.Single().Audio!));
        Assert.Equal((last, last), ((a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio), (b.Db.Meeting(b.Id)!.DurationSeconds, b.Audio)));
    }

    /// <summary>
    /// 同上，但按還原時這場正在上傳（A 拿到內容後改了標題）：傳完不能把「等著下載」寫回來，
    /// 不然下一輪 B 剪過的錄音會把剛還原的原始錄音換掉
    /// </summary>
    [Fact]
    public async Task RestoringWhileTheMeetingIsUploading()
    {
        var (a, b) = await TwoComputers();
        await a.Trim();
        await a.Sync();
        await b.Sync();
        await b.Controller.ApplyMeetingEdit(b.Id, new EditPlan([new EditPlan.Piece(b.Id, 1, 10)]), null);
        File.WriteAllText(b.Paths.AudioPath(b.Db.Meeting(b.Id)!), "edited twice");
        await b.Sync();
        fake.OnRecordDownload = part => part == "audio" ? throw new IOException("offline") : Task.CompletedTask;
        await a.Cloud.Sync();
        await Eventually(() => !a.Cloud.Running);
        Assert.True(a.Link.AudioPending);
        a.Controller.UpdateInfo(a.Id, "A 改的", "2026-12-01", "");
        fake.OnRecordUpload = async () =>
        {
            fake.OnRecordUpload = null;
            await a.Controller.RestoreMeetingEdit(a.Id);
        };
        await a.Cloud.Sync();
        await Eventually(() => !a.Cloud.Running);
        Assert.Null(fake.OnRecordUpload);
        Assert.Equal((60, "original"), (a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio));
        Assert.False(a.Link.AudioPending);
        fake.OnRecordDownload = null;
        await a.Sync();
        await b.Sync();
        Assert.Equal("original", System.Text.Encoding.UTF8.GetString(fake.StoredRecords.Values.Single().Audio!));
        Assert.Equal(((60, "original"), (60, "original")),
            ((a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio), (b.Db.Meeting(b.Id)!.DurationSeconds, b.Audio)));
    }

    /// <summary>
    /// 錄音只留在雲端的會議還原（編輯前的那一份還在這台）：放回來的就是這場的錄音，不再算「只在雲端」。
    /// 還算的話，接著按「編輯會議」會先下載，拿雲端剪過的那一份把原始錄音蓋掉；別台先前又剪過的也一樣
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoringARecordingKeptInTheCloud(bool trimmedElsewhere)
    {
        var (a, b) = await TwoComputers();
        settings.Set(AppSettings.LocalAudioDaysKey, 7);
        await a.Trim();
        await a.Sync();
        await b.Sync();
        Assert.Equal([a.Id], await a.Controller.OffloadLocalAudio(DateTimeOffset.Now.AddDays(20)));
        if (trimmedElsewhere)
        {
            await b.Controller.ApplyMeetingEdit(b.Id, new EditPlan([new EditPlan.Piece(b.Id, 1, 10)]), null);
            File.WriteAllText(b.Paths.AudioPath(b.Db.Meeting(b.Id)!), "edited twice");
            b.EditedAt("2026-01-01T00:00:00Z");
        }
        await a.Controller.RestoreMeetingEdit(a.Id);
        Assert.Equal((60, "original", false), (a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio, a.Db.AudioInCloud(a.Id)));
        Assert.True(a.Controller.RequestEditMeeting(a.Id));
        if (trimmedElsewhere) await b.Sync();
        await a.Sync();
        await b.Sync();
        Assert.Equal("original", System.Text.Encoding.UTF8.GetString(fake.StoredRecords.Values.Single().Audio!));
        foreach (var computer in new[] { a, b })
        {
            Assert.Equal((60, "original"), (computer.Db.Meeting(computer.Id)!.DurationSeconds, computer.Audio));
            Assert.Equal(0, computer.Link.Dirty);
        }
    }

    /// <summary>
    /// 兩台都剪過，照比較晚的 A；A 還沒傳上去（正在整理），B 又還原了（更晚）：照 B 的，A 的錄音也要換回整份。
    /// 雲端的錄音回到第一次的那一份，跟 A 上次同步的看起來一樣，但 A 手上的是剪過的
    /// </summary>
    [Fact]
    public async Task RecordingFollowsWhenTheOtherComputerRestores()
    {
        var (a, b) = await TwoComputers();
        await b.Trim();
        b.EditedAt("2026-01-01T00:00:00Z");
        await b.Sync();
        await a.Trim();
        a.EditedAt("2026-01-02T00:00:00Z");
        a.Db.Enqueue(a.Id, JobKind.Summarize);
        await a.Sync();
        Assert.Equal((1, 29, "edited"), (a.Link.Dirty, a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio));
        await b.Controller.RestoreMeetingEdit(b.Id);
        await b.Sync();
        await a.Sync();
        Assert.Equal((60, "original"), (a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio));
        a.Db.CancelJobs(a.Id);
        a.Controller.UpdateInfo(a.Id, "A 之後改的", "2026-12-01", "");
        await a.Sync();
        await b.Sync();
        Assert.Equal(("A 之後改的", 60, "original"), (b.Db.Meeting(b.Id)!.Title, b.Db.Meeting(b.Id)!.DurationSeconds, b.Audio));
        Assert.Equal("original", System.Text.Encoding.UTF8.GetString(fake.StoredRecords.Values.Single().Audio!));
    }

    /// <summary>
    /// B 剪過、A 的錄音還是舊的，新的正在下載：重新轉錄、改回原本的語言、重新辨識說話者用的都是舊的錄音，會把剪掉的內容帶回來、傳回去。
    /// 先說正在下載；下載好了照樣可以做。這個帳號沒有打開（下載不到）的不擋
    /// </summary>
    [Fact]
    public async Task OutdatedRecordingIsNotTranscribedAgain()
    {
        var (a, b) = await TwoComputers();
        Segment Line(double start, string text) => new() { MeetingId = a.Id, Start = start, End = start + 2, Text = text, Speaker = 1, Kind = "final" };
        a.Db.SaveTranscript(a.Id, [Line(2, "開頭"), Line(50, "剪掉的那一段")], 60, 1, detected: (MeetingLanguage.Ja, MeetingLanguage.Zh));
        await a.Sync();
        await b.Sync();
        await b.Trim();
        await b.Sync();
        fake.OnRecordDownload = part => part == "audio" ? throw new IOException("offline") : Task.CompletedTask;
        await a.Cloud.Sync();
        await Eventually(() => !a.Cloud.Running);
        Assert.Equal((true, 29, "original"), (a.Link.AudioPending, a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio));

        var notices = new List<string>();
        a.Controller.Notice += notices.Add;
        Assert.False(a.Controller.RetranscribeReplaces(a.Id));   // 不先問「重新轉錄這場會議？」，直接說原因
        a.Controller.Retranscribe(a.Id);
        a.Controller.RevertDetectedLanguage(a.Id);
        Assert.False(a.Controller.RequestRediarize(a.Id));
        Assert.Equal(3, notices.Count(n => n == "錄音在雲端，正在下載，好了再試一次"));
        Assert.False(a.Db.HasActiveJobs(a.Id));
        Assert.Equal("ja", a.Db.Meeting(a.Id)!.Language);
        await Eventually(() => !a.Cloud.Running);

        a.Cloud.Disable();
        Assert.True(a.Controller.RetranscribeReplaces(a.Id));
        a.Cloud.Enable(all: false);
        await Eventually(() => !a.Cloud.Running);
        Assert.False(a.Controller.RetranscribeReplaces(a.Id));

        fake.OnRecordDownload = null;
        await a.Sync();
        Assert.Equal("edited", a.Audio);
        Assert.True(a.Controller.RetranscribeReplaces(a.Id));
        a.Controller.Retranscribe(a.Id);
        Assert.True(a.Db.HasActiveJobs(a.Id));
        Assert.Equal(["開頭"], b.Db.Segments(b.Id).Select(s => s.Text));
    }

    /// <summary>還沒正式轉錄、只有即時逐字稿的那台，別台改了標題：即時的那幾句留著</summary>
    [Fact]
    public async Task LiveLinesStayWhenAnotherComputerRenames()
    {
        var (a, b) = await TwoComputers();
        a.Db.AppendLiveSegment(a.Id, 0, 2, "即時的那句");
        b.Controller.UpdateInfo(b.Id, "B 改的", "2026-12-01", "");
        await b.Sync();
        await a.Sync();
        Assert.Equal(("B 改的", 60), (a.Db.Meeting(a.Id)!.Title, a.Db.Meeting(a.Id)!.DurationSeconds));
        Assert.Equal(["即時的那句"], a.Db.Segments(a.Id, "live").Select(s => s.Text));
    }

    /// <summary>A 的錄音只在雲端（本機只留最近的錄音），B 剪過、A 比較晚改標題：A 沒有自己的錄音可以傳，照 B 的，逐字稿和錄音才對得上</summary>
    [Fact]
    public async Task LaterEditWithoutItsRecordingFollowsTheCloud()
    {
        var (a, b) = await TwoComputers();
        settings.Set(AppSettings.LocalAudioDaysKey, 7);
        Assert.Equal([a.Id], await a.Controller.OffloadLocalAudio(DateTimeOffset.Now.AddDays(30)));
        await b.Trim();
        b.EditedAt("2026-01-01T00:00:00Z");
        a.Controller.UpdateInfo(a.Id, "A 晚改的", "2026-12-01", "");
        await b.Sync();
        await a.Sync();
        await b.Sync();
        foreach (var computer in new[] { a, b })
        {
            Assert.Equal(("週會", 29, "edited"), (computer.Db.Meeting(computer.Id)!.Title, computer.Db.Meeting(computer.Id)!.DurationSeconds, computer.Audio));
            Assert.Equal(0, computer.Link.Dirty);
        }
    }

    /// <summary>
    /// A 的轉錄失敗過、B 剪過錄音，同步之後 A 按「重試」（M§81.1）：伺服器上那一份、只轉到第幾秒都是剪之前的，不能再用；正在跑的不動。
    /// 只換內容、錄音沒換的照舊接著拿
    /// </summary>
    [Fact]
    public async Task RetryAfterTheRecordingWasReplaced()
    {
        var (a, b) = await TwoComputers();
        const string payload = """{"until":30,"remoteId":"job-before"}""";
        a.Db.Finish(a.Db.Enqueue(a.Id, JobKind.Transcribe, payload).Id!.Value, JobStatus.Failed, "沒有網路");
        b.Controller.UpdateInfo(b.Id, "只改標題", "2026-12-01", "");
        await b.Sync();
        await a.Sync();
        Assert.Equal("只改標題", a.Db.Meeting(a.Id)!.Title);
        Assert.Equal(payload, a.Db.LatestJob(a.Id)!.Payload);

        await b.Trim();
        await b.Sync();
        await a.Sync();
        Assert.Equal((29, "edited"), (a.Db.Meeting(a.Id)!.DurationSeconds, a.Audio));
        Assert.Equal((JobStatus.Failed, (string?)null), (a.Db.LatestJob(a.Id)!.Status, a.Db.LatestJob(a.Id)!.Payload));
        // 伺服器上的那一份也刪掉
        await Eventually(() => fake.Requests.Any(r => r.StartsWith("DELETE", StringComparison.Ordinal) && r.Contains("job-before", StringComparison.Ordinal)));
        a.Controller.Retry(a.Id);
        Assert.Equal((JobStatus.Queued, (string?)null), (a.Db.LatestJob(a.Id)!.Status, a.Db.LatestJob(a.Id)!.Payload));
    }

    /// <summary>錄音換了才忘掉轉錄；正在跑的不動（自己會記、會收尾）；等著下載同一份錄音（本機只留最近的錄音）不算換</summary>
    [Fact]
    public void ReplacedRecordingForgetsFinishedTranscriptions()
    {
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        var id = db.InsertMeeting(new Meeting { Title = "週會" }, null).Id!.Value;
        List<string> Mark(string sha, string local) => db.MarkCloudSynced(id, Account, "cloud", 1, sha, local);
        string?[] Payloads() => db.Read(d => d.Query("SELECT payload FROM jobs ORDER BY id")).Select(r => r.StrOrNull("payload")).ToArray();
        Assert.Empty(Mark("one", AppDatabase.CloudAudioOffloaded));
        foreach (var remote in new[] { "failed", "running" }) db.Enqueue(id, JobKind.Transcribe, $"{{\"remoteId\":\"{remote}\"}}");
        db.Write(d => d.Execute("UPDATE jobs SET status = CASE WHEN payload LIKE '%failed%' THEN 'failed' ELSE 'running' END"));
        var before = Payloads();
        Assert.True(db.RequestCloudAudio([id]));
        Assert.Empty(Mark("one", AppDatabase.CloudAudioPending));
        Assert.Empty(Mark("one", "3:4"));
        Assert.Equal(before, Payloads());
        Assert.Equal(["failed"], Mark("two", AppDatabase.CloudAudioPending));
        Assert.Equal([null, before[1]], Payloads());
        // 這台剪過、結果照雲端的：雲端的錄音沒換，這台的要換回去
        db.Finish(db.Enqueue(id, JobKind.Transcribe, """{"remoteId":"trimmed"}""").Id!.Value, JobStatus.Failed);
        Assert.Empty(Mark("two", "5:6"));
        Assert.Equal(["trimmed"], Mark("two", AppDatabase.CloudAudioPending));
        Assert.Empty(Mark("two", AppDatabase.CloudAudioPending));
    }

    /// <summary>別的帳號也在等下載：這份錄音下載好了就跟著內容傳過去，不能沿用那邊舊的</summary>
    [Fact]
    public void DownloadedRecordingGoesToTheOtherAccount()
    {
        const string other = "https://other.example.com x@example.com";
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        var id = db.InsertMeeting(new Meeting { Title = "週會" }, null).Id!.Value;
        db.MarkCloudSynced(id, Account, "cloud", 2, "new", AppDatabase.CloudAudioPending);
        db.MarkCloudSynced(id, other, "cloud-2", 5, "other", AppDatabase.CloudAudioPending);
        db.SetCloudAudioFile(id, $"{id}.m4a", Account, "cloud", 2, "new", "3:4");
        Assert.Equal((0, "3:4"), (db.CloudMeetingOf(id, Account)!.Dirty, db.CloudMeetingOf(id, Account)!.AudioLocal));
        Assert.Equal((1, (string?)null), (db.CloudMeetingOf(id, other)!.Dirty, db.CloudMeetingOf(id, other)!.AudioLocal));
        // 錄音只留在別的帳號的雲端（本機只留最近的錄音）：換過的一樣傳過去，同一份的記成有了。還記成只在雲端的話，
        // 要編輯時會說「錄音在雲端」，把那邊舊的下載回來蓋掉剪過的這份
        foreach (var (sha, dirty, local) in new[] { ("old", 1, (string?)null), ("cut", 0, "3:4") })
        {
            var offloaded = db.InsertMeeting(new Meeting { Title = "週會" }, null).Id!.Value;
            db.MarkCloudSynced(offloaded, other, $"o{offloaded}", 1, sha, AppDatabase.CloudAudioOffloaded);
            db.MarkCloudSynced(offloaded, Account, $"c{offloaded}", 2, "cut", AppDatabase.CloudAudioPending);
            db.SetCloudAudioFile(offloaded, $"{offloaded}.m4a", Account, $"c{offloaded}", 2, "cut", "3:4");
            Assert.Equal((dirty, local), (db.CloudMeetingOf(offloaded, other)!.Dirty, db.CloudMeetingOf(offloaded, other)!.AudioLocal));
            Assert.False(db.AudioInCloud(offloaded));
            Assert.False(db.RequestCloudAudio([offloaded]));
        }
    }

    [Fact]
    public async Task TwoComputersSyncThroughTheServer()
    {
        fake.Records = true;
        var server = await SignedIn();
        Assert.True(server.Account!.Records);
        var a = Device(server, "a");
        var b = Device(server, "b");

        // A：一場有錄音的會議，全部存上去
        // 匯入會排轉錄（有工作在排的不上傳）：直接建一場、放錄音檔
        var source = Wav(2).Wav;
        var created = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01", Source = "import" }, "wav");
        File.Copy(source, a.Paths.AudioPath(created));
        var id = created.Id!.Value;
        a.Db.SaveTranscript(id, [new Segment { MeetingId = id, Start = 0, End = 2, Text = "大家好", Speaker = 1, Kind = "final" }], 2, 1);
        a.Db.RenameSpeaker(id, 1, "Amy");
        a.Db.SetFolder([id], a.Db.CreateFolder("專案 A"));
        Assert.Equal(1, a.Cloud.UnassignedSummary().Count);
        a.Cloud.Enable(all: true);
        await a.Cloud.Sync();
        // Enable 自己也在背景跑一輪：排在這一輪後面時，這裡看到的可能是它正在同步（CI 的 windows-11-arm 上遇過），等它也做完
        await Eventually(() => a.Cloud.Current is CloudRecords.Phase.Idle);
        Assert.Equal((1, 0), a.Cloud.Counts);
        var stored = fake.StoredRecords.Values.Single();
        Assert.Equal("週會", stored.Meta["title"]!.GetValue<string>());
        Assert.Equal(File.ReadAllBytes(source), stored.Audio);
        Assert.Equal(1, fake.AudioUploads);

        // B：打開後拉下來，逐字稿、說話者、資料夾、錄音都在
        b.Cloud.Enable(all: true);
        await b.Cloud.Sync();
        var copy = b.Db.MeetingRows(trash: false).Single().Id;
        Assert.Equal(["大家好"], b.Db.Segments(copy).Select(s => s.Text));
        Assert.Equal("Amy", b.Db.Speakers(copy).Single(s => s.Idx == 1).Name);
        Assert.Equal("專案 A", b.Db.FolderName(b.Db.Meeting(copy)!.FolderId!.Value));
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(b.Paths.AudioPath(b.Db.Meeting(copy)!)));
        Assert.Equal(0, b.Db.CloudMeetingOf(copy, b.Cloud.Account!)!.Dirty);   // 換了錄音檔不算這台改過

        // B 改標題 → A 跟著變，錄音沒有重傳
        b.Controller.UpdateInfo(copy, "週會（B 改的）", b.Db.Meeting(copy)!.MeetingDate, "");
        await b.Cloud.Sync();
        await a.Cloud.Sync();
        Assert.Equal("週會（B 改的）", a.Db.Meeting(id)!.Title);
        Assert.Equal(1, fake.AudioUploads);

        // 兩邊都改（M§117.4）：整場以最後改的為準，不用選。B 先改、先送（時間比較早），A 後改 → 兩台都是 A 的
        static void EditedAt(AppDatabase db, long meeting, string at) =>
            db.Write(d => d.Execute("UPDATE meetings SET cloud_edited_at = ? WHERE id = ?", at, meeting));
        b.Controller.UpdateInfo(copy, "B 的標題", b.Db.Meeting(copy)!.MeetingDate, "");
        EditedAt(b.Db, copy, "2026-01-01T00:00:00Z");
        a.Controller.UpdateInfo(id, "A 的標題", a.Db.Meeting(id)!.MeetingDate, "");
        await b.Cloud.Sync();
        await a.Cloud.Sync();
        await b.Cloud.Sync();
        Assert.Equal(("A 的標題", "A 的標題"), (a.Db.Meeting(id)!.Title, b.Db.Meeting(copy)!.Title));
        Assert.Equal(((1, 0), (1, 0)), (a.Cloud.Counts, b.Cloud.Counts));
        // 反過來：A 先送的比較早，B 後改的留著、蓋掉雲端的
        a.Controller.UpdateInfo(id, "A 早改的", a.Db.Meeting(id)!.MeetingDate, "");
        EditedAt(a.Db, id, "2026-01-02T00:00:00Z");
        b.Controller.UpdateInfo(copy, "B 晚改的", b.Db.Meeting(copy)!.MeetingDate, "");
        await a.Cloud.Sync();
        await b.Cloud.Sync();
        await a.Cloud.Sync();
        Assert.Equal(("B 晚改的", "B 晚改的"), (a.Db.Meeting(id)!.Title, b.Db.Meeting(copy)!.Title));
        Assert.Equal(1, a.Db.MeetingRows(trash: false).Count);

        // 一台永久刪除、另一台改過：改過的留著（新的雲端 id 重新存上去），刪掉的那台再拉回來
        var before = b.Db.CloudMeetingOf(copy, b.Cloud.Account!)!.CloudId;
        b.Controller.UpdateInfo(copy, "B 刪除前改的", b.Db.Meeting(copy)!.MeetingDate, "");
        a.Controller.DeletePermanently(id);
        await a.Cloud.Sync();
        await b.Cloud.Sync();
        await a.Cloud.Sync();
        Assert.Equal(["B 刪除前改的"], a.Db.MeetingRows(trash: false).Select(m => m.Meeting.Title));
        Assert.NotEqual(before, b.Db.CloudMeetingOf(copy, b.Cloud.Account!)!.CloudId);

        // A 再永久刪除（B 沒改）→ B 也不見
        a.Controller.DeletePermanently(a.Db.MeetingRows(trash: false).Single().Id);
        await a.Cloud.Sync();
        await b.Cloud.Sync();
        Assert.Empty(b.Db.MeetingRows(trash: false));
        Assert.Equal((0, 0), b.Cloud.Counts);

        // 之前存在別台伺服器的那場「存到雲端」：那邊的 id、版本用不上，當成新的一場傳上去
        var other = b.Db.InsertMeeting(new Meeting { Title = "別台伺服器的", TitleLocked = true, MeetingDate = "2026-12-01" }, null).Id!.Value;
        b.Db.MarkCloudSynced(other, "https://other.example.com x@example.com", "old-id", 9, null, null);
        b.Cloud.Add(other);
        await b.Cloud.Sync();
        var moved = b.Db.CloudMeetingOf(other, b.Cloud.Account!)!;
        Assert.Equal((b.Cloud.Account, 1, 0), (moved.Account, moved.Revision, moved.Dirty));
        Assert.NotEqual("old-id", moved.CloudId);
        Assert.Contains(fake.StoredRecords.Values, r => r.Meta["title"]?.GetValue<string>() == "別台伺服器的");
    }

    /// <summary>拾音雲端的方案沒有雲端紀錄的空間（R144.10）：不上傳（不打包、不轉錄音），狀態是「方案沒有」不是失敗；升級後下一輪接著傳</summary>
    [Fact]
    public async Task CloudPlanWithoutRecordsDoesNotUpload()
    {
        fake.Records = true;
        fake.AccountRecords = new JsonObject { ["used"] = 0, ["limit"] = 0, ["count"] = 0 };
        var server = await CloudSignedIn();
        await server.RefreshCloudAccount(force: true);
        Assert.True(server.CloudAccount!.PlanHasNoRecords);
        var a = Device(server, "a");
        var created = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01", Source = "import" }, "wav");
        File.Copy(Wav(2).Wav, a.Paths.AudioPath(created));
        var id = created.Id!.Value;
        a.Db.SaveTranscript(id, [new Segment { MeetingId = id, Start = 0, End = 2, Text = "大家好", Speaker = 1, Kind = "final" }], 2, 1);
        a.Cloud.Enable(all: true);
        await a.Cloud.Sync();
        await Eventually(() => a.Cloud.Current is CloudRecords.Phase.Full { Quota: 0 });
        Assert.Empty(fake.StoredRecords);
        Assert.Equal(0, fake.AudioUploads);
        Assert.Equal(1, a.Cloud.Counts.Pending);

        // 升級了（帳號資料的上限變了）：下一輪傳上去
        fake.AccountRecords = new JsonObject { ["used"] = 0, ["limit"] = 10_000_000_000, ["count"] = 0 };
        await server.RefreshCloudAccount(force: true);
        Assert.False(server.CloudAccount!.PlanHasNoRecords);
        await a.Cloud.Sync();
        await Eventually(() => a.Cloud.Current is CloudRecords.Phase.Idle);
        Assert.Equal("週會", fake.StoredRecords.Values.Single().Meta["title"]!.GetValue<string>());
        Assert.Equal((1, 0), a.Cloud.Counts);
    }

    /// <summary>
    /// 登入過期：帳號變了（Enterprise.Changed，同 AppHost）才馬上同步。過期本身也會發 Changed，不能又同步、再過期一次一直轉
    /// （2026-12-05 虛擬機：DEBUG 版重開後登入沒了，幾分鐘記了 1.9 萬次「cloud sync failed: LoginExpired」）；重新登入後照樣同步
    /// </summary>
    [Fact]
    public async Task ExpiredLoginDoesNotSyncAgainAndAgain()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        server.Changed += a.Cloud.AccountChanged;
        var changes = 0;
        server.Changed += () => Interlocked.Increment(ref changes);
        a.Cloud.Enable(all: true);
        await a.Cloud.Sync();
        await Eventually(() => a.Cloud.Current is CloudRecords.Phase.Idle && !a.Cloud.Running);

        server.InvalidateAccess();
        fake.RejectRefresh = true;
        await a.Cloud.Sync();
        Assert.False(server.IsSignedIn);
        await Task.Delay(300);
        var settled = Volatile.Read(ref changes);
        await Task.Delay(500);
        Assert.Equal(settled, Volatile.Read(ref changes));

        // 重新登入：馬上同步一輪
        fake.RejectRefresh = false;
        int before;
        lock (fake.Requests) before = fake.Requests.Count;
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        await Eventually(() =>
        {
            lock (fake.Requests) return fake.Requests.Skip(before).Any(r => r.StartsWith("GET /api/v1/records", StringComparison.Ordinal));
        });
        // 等這一輪同步跑完再結束：不然 Dispose 關資料庫時同步還在寫（偶發 SqliteTransaction.Complete 的 NullReferenceException）
        await Eventually(() => a.Cloud.Current is CloudRecords.Phase.Idle && !a.Cloud.Running);
    }

    /// <summary>兩台都改了（M§117.4）：比改的時間，一樣時比內容版本；雲端沒帶時間的當成比較早</summary>
    [Fact]
    public void LastEditWinsByTimeThenVersion()
    {
        Assert.True(CloudRecords.RemoteIsLater("2026-12-02T09:03:00Z", "a", "2026-12-02T09:02:40Z", "b"));
        Assert.False(CloudRecords.RemoteIsLater("2026-12-02T09:02:00Z", "z", "2026-12-02T09:02:40Z", "b"));
        Assert.True(CloudRecords.RemoteIsLater("2026-12-02T09:02:40Z", "b", "2026-12-02T09:02:40Z", "a"));
        Assert.False(CloudRecords.RemoteIsLater("2026-12-02T09:02:40Z", "a", "2026-12-02T09:02:40Z", "b"));
        Assert.False(CloudRecords.RemoteIsLater(null, "z", "2026-12-02T09:02:40Z", "a"));
    }

    /// <summary>改的時間（v27）：內容版本換了就記下；套用遠端的版本時設成遠端的；錄音下載完還原；沒有時用 updated_at</summary>
    [Fact]
    public void EditedAtFollowsContentVersion()
    {
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        var id = db.InsertMeeting(new Meeting { Title = "週會" }, null).Id!.Value;
        db.Write(d => d.Execute("UPDATE meetings SET updated_at = '2020-01-01T00:00:00Z' WHERE id = ?", id));
        Assert.Equal("2020-01-01T00:00:00Z", db.CloudEditedAt(id));
        db.MarkCloudSynced(id, Account, "c1", 1, null, null);
        db.UpdateUserNotes(id, "改了");
        var stamped = db.CloudEditedAt(id);
        Assert.NotEqual("2020-01-01T00:00:00Z", stamped);
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", stamped);
        db.SetCloudVersion(id, "remote-v", "2026-01-01T00:00:00Z");
        Assert.Equal("2026-01-01T00:00:00Z", db.CloudEditedAt(id));
        db.MarkCloudSynced(id, Account, "c1", 2, "sha", AppDatabase.CloudAudioPending);
        db.SetCloudAudioFile(id, $"{id}.m4a", Account, "c1", 2, "sha", "1:1");
        Assert.Equal(("2026-01-01T00:00:00Z", "remote-v"), (db.CloudEditedAt(id), db.CloudVersion(id)));
    }

    [Fact]
    public async Task SameVersionFromTheOtherSideIsNotAConflict()
    {
        // M§124.7：Mac 同時開著雲端紀錄和 iCloud 時，同一份修改可能先從 iCloud 到、再從伺服器到：內容版本一樣就不算衝突、不重新下載
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        var b = Device(server, "b");
        var id = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01" }, null).Id!.Value;
        a.Cloud.Enable(all: true);
        await a.Cloud.Sync();
        b.Cloud.Enable(all: true);
        await b.Cloud.Sync();
        var copy = b.Db.MeetingRows(trash: false).Single().Id;
        Assert.Equal(a.Db.CloudVersion(id), b.Db.CloudVersion(copy));

        // A 改了、推上去（帶新的內容版本）
        a.Controller.UpdateInfo(id, "週會（改）", a.Db.Meeting(id)!.MeetingDate, "");
        await a.Cloud.Sync();
        var version = a.Db.CloudVersion(id);
        Assert.NotNull(version);
        Assert.Equal(version, fake.StoredRecords.Values.Single().Meta["version"]!.GetValue<string>());

        // B 已經從另一邊拿到同一份（內容版本一樣、這一邊標著要上傳）：拉的時候記成同步，不是衝突
        b.Db.AddToCloud(copy, b.Cloud.Account!);
        b.Db.SetCloudVersion(copy, version, null);
        await b.Cloud.Sync();
        Assert.Equal((1, 0), b.Cloud.Counts);
        var link = b.Db.CloudMeetingOf(copy, b.Cloud.Account!)!;
        Assert.Equal((2, 0), (link.Revision!.Value, link.Dirty));
        Assert.Equal("週會", b.Db.Meeting(copy)!.Title);   // 沒有重新下載（真的情況內容本來就一樣）
    }

    [Fact]
    public async Task CloudWipeKeepsOtherComputersAndBadRecordsAreSkipped()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        var b = Device(server, "b");
        long Meeting((AppController Controller, AppDatabase Db, ShiyinPaths Paths, CloudRecords Cloud) d, string title, long? folder = null)
        {
            var id = d.Db.InsertMeeting(new Meeting { Title = title, TitleLocked = true, MeetingDate = "2026-12-01" }, null).Id!.Value;
            d.Db.SaveTranscript(id, [new Segment { MeetingId = id, Start = 0, End = 1, Text = title, Kind = "final" }], 1, 0);
            if (folder is { } f) d.Db.SetFolder([id], f);
            return id;
        }
        // 資料夾傳上去之後改名：新電腦照雲端的資料夾（新名字），不照封包裡的舊名字多建一個
        var folder = a.Db.CreateFolder("專案 A");
        Meeting(a, "週會", folder);
        Meeting(a, "壞掉的那場");
        a.Cloud.Enable(all: true);
        await a.Cloud.Sync();
        a.Db.RenameFolder(folder, "專案 B");
        await a.Cloud.Sync();

        // 一筆的內容打不開：三次之後跳過，其他的照樣同步，側欄寫幾場沒辦法同步
        var broken = fake.StoredRecords.Values.Single(r => r.Meta["title"]!.GetValue<string>() == "壞掉的那場");
        broken.Content = "not a zip"u8.ToArray();
        b.Cloud.Enable(all: true);   // 打開時背景也跑一輪；這裡至少再跑三輪
        for (var i = 0; i < 3; i++) await b.Cloud.Sync();
        await Eventually(() => b.Cloud.Current is CloudRecords.Phase.Idle);   // 背景的那一輪可能排在最後面
        Assert.True(b.Cloud.Failures.GivenUp(RoundFailures.Stage.Pull, fake.StoredRecords.Single(r => r.Value == broken).Key));
        Assert.Equal(["週會"], b.Db.MeetingRows(trash: false).Select(m => m.Meeting.Title));
        Assert.Equal(["專案 B"], b.Db.CloudFolders().Select(f => f.Name));

        // A 按「刪除雲端上的紀錄」：B 的會議留著、不再同步（不是「別台永久刪掉了」）
        await a.Cloud.DeleteRemote();
        await b.Cloud.Sync();
        var kept = b.Db.MeetingRows(trash: false).Single();
        Assert.Equal("週會", kept.Meeting.Title);
        Assert.Null(b.Db.CloudMeetingOf(kept.Id, b.Cloud.Account!));   // 這一邊停了（M§124.7 的 excluded），之後也不會自動放回去
        Assert.Equal(0, b.Db.AssignCloudMeetings(b.Cloud.Account!, "0000"));
        // 雲端的資料夾清單也沒了：B 的資料夾留著、會議還在裡面（不是別台刪掉了資料夾）
        Assert.Equal(["專案 B"], b.Db.CloudFolders().Select(f => f.Name));
        Assert.NotNull(b.Db.Meeting(kept.Id)!.FolderId);
        Assert.Equal((0, 0), b.Cloud.Counts);
        Assert.False(a.Cloud.Enabled);
        Assert.Equal(2, a.Db.MeetingRows(trash: false).Count);
    }

    [Fact]
    public async Task ScreensKeepTheirTimeThroughCloudPackages()
    {
        var server = await SignedIn();
        var a = Device(server, "a");
        var b = Device(server, "b");
        // Mac 錄的會議中的畫面（documents.at）：Windows 不錄畫面，但經過封包、雲端紀錄要留著時間點，不能變成一般的參考文件
        var id = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01" }, null).Id!.Value;
        var screen = a.Db.AddDocument(id, "screen.jpg", DocumentKind.Image, ["畫面上的字"], true, at: 12.5);
        Directory.CreateDirectory(Path.GetDirectoryName(a.Paths.DocumentPath(screen))!);
        File.WriteAllBytes(a.Paths.DocumentPath(screen), [0xFF, 0xD8, 0xFF]);
        Assert.Empty(a.Db.Documents(id));
        var file = Path.Combine(home.Path, "content.shiyin");
        a.Controller.ExportCloudContent(id, file);

        var copy = b.Controller.ImportCloudContent(file, null).Id!.Value;
        Assert.Empty(b.Db.Documents(copy));
        Assert.Equal([(12.5, "畫面上的字")], b.Db.Screens(copy).Select(d => (d.At!.Value, d.PageTexts.Single())));
        // 再套用一次（別台改了別的地方）：畫面換成封包的，不會多一份
        b.Controller.ApplyCloudContent(file, copy);
        Assert.Single(b.Db.Screens(copy));
        Assert.True(File.Exists(b.Paths.DocumentPath(b.Db.Screens(copy).Single())));
    }

    /// <summary>
    /// 別台改了會議語言（M§138.3，同 Mac）：套用時當成選過的（manual）、清掉偵測前的語言，會議頁不會出現「這場聽起來是…／改回…」；
    /// 語言一樣就不動（這台整場確認換的語言、提示照舊）
    /// </summary>
    [Fact]
    public async Task LanguageChangedOnAnotherDeviceCountsAsChosen()
    {
        var server = await SignedIn();
        var a = Device(server, "a");
        var b = Device(server, "b");
        var id = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01" }, null).Id!.Value;
        var file = Path.Combine(home.Path, "content.shiyin");
        a.Controller.ExportCloudContent(id, file);
        var copy = b.Controller.ImportCloudContent(file, null).Id!.Value;
        (string, string, string?) State() => (b.Db.Meeting(copy)!.Language, b.Db.Meeting(copy)!.LanguageSource, b.Db.Meeting(copy)!.DetectedFrom);
        void Apply(MeetingLanguage language)
        {
            a.Db.SetLanguage(id, language, LanguageSource.Manual);   // 來源不在封包裡
            a.Controller.ExportCloudContent(id, file);
            b.Controller.ApplyCloudContent(file, copy);
        }
        // B 的整場確認把中文換成英文
        b.Db.SetLanguage(copy, MeetingLanguage.En, LanguageSource.Detected, MeetingLanguage.Zh);
        // A 也是英文（只改了別的地方）：語言、提示都照舊
        Apply(MeetingLanguage.En);
        Assert.Equal(("en", "detected", (string?)"zh"), State());
        // A 按了「改回中文」：中文、選過的，不會變成「這場聽起來是中文，已經用中文轉錄／改回中文」
        Apply(MeetingLanguage.Zh);
        Assert.Equal(("zh", "manual", (string?)null), State());
        // A 的整場確認換成日文：一樣當成選過的
        Apply(MeetingLanguage.Ja);
        Assert.Equal(("ja", "manual", (string?)null), State());
    }

    [Fact]
    public async Task CloudApplyIsOneTransactionAndWaitsForTheEditor()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        var b = Device(server, "b");
        var id = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01" }, null).Id!.Value;
        var doc = a.Db.AddDocument(id, "報價單.txt", DocumentKind.Text, ["報價"], false);
        Directory.CreateDirectory(Path.GetDirectoryName(a.Paths.DocumentPath(doc))!);
        File.WriteAllText(a.Paths.DocumentPath(doc), "報價");
        a.Cloud.Enable(all: true);
        await a.Cloud.Sync();
        b.Cloud.Enable(all: true);
        await b.Cloud.Sync();
        var copy = b.Db.MeetingRows(trash: false).Single().Id;
        var before = b.Db.CloudMeetingOf(copy, b.Cloud.Account!)!;
        var oldDoc = b.Paths.DocumentPath(b.Db.Documents(copy).Single());

        // 套用到一半失敗（最後記雲端版本時丟例外）：會議、文件、同步狀態都是套用前的樣子，新複製的文件原始檔清掉，舊的還在
        a.Controller.UpdateInfo(id, "週會（A 改的）", "2026-12-01", "");
        await a.Cloud.Sync();
        var file = Path.Combine(home.Path, "content.shiyin");
        a.Controller.ExportCloudContent(id, file);
        Assert.Throws<InvalidOperationException>(() => b.Controller.ApplyCloudContent(file, copy, _ => throw new InvalidOperationException()));
        Assert.Equal("週會", b.Db.Meeting(copy)!.Title);
        Assert.Equal(before, b.Db.CloudMeetingOf(copy, b.Cloud.Account!));
        Assert.Single(b.Db.Documents(copy));
        Assert.True(File.Exists(oldDoc));
        Assert.Single(Directory.GetDirectories(b.Paths.Documents));

        // 編輯器開著：先不套用、cursor 不往前；關掉之後下一輪套上
        var editing = true;
        b.Cloud.Editing = meeting => editing && meeting == copy;
        var cursor = b.Db.CloudStateOf(b.Cloud.Account!)!.Cursor;
        await b.Cloud.Sync();
        Assert.Equal("週會", b.Db.Meeting(copy)!.Title);
        Assert.Equal(cursor, b.Db.CloudStateOf(b.Cloud.Account!)!.Cursor);
        editing = false;
        await b.Cloud.Sync();
        Assert.Equal("週會（A 改的）", b.Db.Meeting(copy)!.Title);
        Assert.Equal(0, b.Db.CloudMeetingOf(copy, b.Cloud.Account!)!.Dirty);
        Assert.Single(b.Db.Documents(copy));
        Assert.False(File.Exists(oldDoc));   // 舊文件的檔等交易成功才刪

        // 跳過的那筆 cursor 不往前：雲端修好之後，重開拾音（新的 CloudRecords）還會再試
        var broken = fake.StoredRecords.Values.Single();
        var good = broken.Content;
        a.Controller.UpdateInfo(id, "週會（第二版）", "2026-12-01", "");
        await a.Cloud.Sync();
        broken.Content = "not a zip"u8.ToArray();
        for (var i = 0; i < 3; i++) await b.Cloud.Sync();
        Assert.True(b.Cloud.Failures.GivenUp(RoundFailures.Stage.Pull, fake.StoredRecords.Single(r => r.Value == broken).Key));
        broken.Content = good;
        a.Controller.UpdateInfo(id, "週會（第三版）", "2026-12-01", "");
        await a.Cloud.Sync();
        var reopened = new CloudRecords(b.Controller, server, new CopyCompressor());
        await reopened.Sync();
        Assert.Equal("週會（第三版）", b.Db.Meeting(copy)!.Title);
    }

    /// <summary>
    /// 下載途中這台又改了（M§117.3、M§117.4，2026-12-22 審查）：內容下載好時這台換過內容、打開了編輯器都不套用，下一輪照改的時間比；
    /// 錄音下載好時改過的那次修改照舊要上傳
    /// </summary>
    [Fact]
    public async Task EditsMadeWhileDownloadingAreKept()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        var b = Device(server, "b");
        var source = Wav(2).Wav;
        var created = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01", Source = "import" }, "wav");
        File.Copy(source, a.Paths.AudioPath(created));
        var id = created.Id!.Value;
        a.Cloud.Enable(all: true);
        await a.Cloud.Sync();

        // B 第一次拉：錄音下載到一半時寫了筆記 → 錄音放好，筆記照樣要上傳
        long copy = 0;
        fake.OnRecordDownload = part =>
        {
            if (part == "audio") b.Db.UpdateUserNotes(copy = b.Db.MeetingRows(trash: false).Single().Id, "下載的時候打的");
            return Task.CompletedTask;
        };
        b.Cloud.Enable(all: true);
        await b.Cloud.Sync();
        fake.OnRecordDownload = null;
        // Enable 自己的那一輪也做完；那次的修改會在某一輪傳上去，A 看得到
        await b.Cloud.Sync();
        Assert.True(File.Exists(b.Paths.AudioPath(b.Db.Meeting(copy)!)));
        Assert.Equal("下載的時候打的", b.Db.Meeting(copy)!.UserNotes);
        await a.Cloud.Sync();
        Assert.Equal("下載的時候打的", a.Db.Meeting(id)!.UserNotes);
        Assert.Equal(1, fake.AudioUploads);

        // A 改了標題；B 下載內容的時候寫了筆記 → 不被 A 的蓋掉，照改的時間比（B 比較晚）
        a.Controller.UpdateInfo(id, "A 改的", "2026-12-01", "");
        a.Db.Write(d => d.Execute("UPDATE meetings SET cloud_edited_at = '2026-01-01T00:00:00Z' WHERE id = ?", id));
        await a.Cloud.Sync();
        fake.OnRecordDownload = _ => { fake.OnRecordDownload = null; b.Db.UpdateUserNotes(copy, "又打了一些"); return Task.CompletedTask; };
        await b.Cloud.Sync();
        Assert.Equal("又打了一些", b.Db.Meeting(copy)!.UserNotes);
        await b.Cloud.Sync();
        await a.Cloud.Sync();
        Assert.Equal("又打了一些", a.Db.Meeting(id)!.UserNotes);

        // 下載的時候打開了編輯器：先不套用，關掉之後下一輪套上
        a.Controller.UpdateInfo(id, "A 又改了", "2026-12-01", "");
        await a.Cloud.Sync();
        var editing = false;
        b.Cloud.Editing = _ => editing;
        fake.OnRecordDownload = _ => { editing = true; return Task.CompletedTask; };
        await b.Cloud.Sync();
        Assert.NotEqual("A 又改了", b.Db.Meeting(copy)!.Title);
        fake.OnRecordDownload = null;
        editing = false;
        await b.Cloud.Sync();
        Assert.Equal("A 又改了", b.Db.Meeting(copy)!.Title);
    }

    /// <summary>同步途中換了帳號（登出、重新登入）：剩下的請求不送，上一個帳號的會議不會傳到新的帳號（2026-12-22 審查）</summary>
    [Fact]
    public async Task SwitchingAccountsStopsTheRound()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        foreach (var title in new[] { "一", "二", "三" }) a.Db.InsertMeeting(new Meeting { Title = title, TitleLocked = true, MeetingDate = "2026-12-01" }, null);
        var account = a.Cloud.Account!;
        a.Db.EnableCloud(account, null);
        a.Cloud.RefreshCounts();
        var generation = server.LoginGeneration;
        fake.OnRecordUpload = async () =>
        {
            fake.OnRecordUpload = null;
            await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        };
        await a.Cloud.Sync();
        Assert.True(server.LoginGeneration > generation);
        // 第一場送出去時換了登入：回應不用、後面的都不送；三場都還是要上傳
        Assert.Single(fake.StoredRecords);
        Assert.Equal(3, a.Db.CloudMeetingsToPush(account).Count);
        Assert.IsType<CloudRecords.Phase.Idle>(a.Cloud.Current);
        // 新的登入另外跑一輪：照常傳完
        await a.Cloud.Sync();
        Assert.Empty(a.Db.CloudMeetingsToPush(a.Cloud.Account!));
        Assert.Equal(["一", "三", "二"], fake.StoredRecords.Values.Where(r => r.Revision > 0).Select(r => r.Meta["title"]!.GetValue<string>()).Order(StringComparer.Ordinal));
    }

    /// <summary>換 token 的途中重新登入了：被拒的是上一次登入的，不能把新的登入當成失效，也不能蓋掉新的（2026-12-22 審查）</summary>
    [Fact]
    public async Task SigningInWhileRefreshingKeepsTheNewLogin()
    {
        var server = await SignedIn();
        fake.OnRefresh = async () =>
        {
            fake.OnRefresh = null;
            await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        };
        server.InvalidateAccess();
        var token = await server.AccessToken();
        Assert.Equal(fake.Access, token);
        Assert.True(server.IsSignedIn);
        // 存著的是新的 refresh token：再換一次照樣可以
        server.InvalidateAccess();
        token = await server.AccessToken();
        Assert.Equal(fake.Access, token);
    }

    /// <summary>刪除雲端上的全部：等正在跑的那一輪結束才刪，這台的會議不會變成「不再同步」（2026-12-22 審查，同 Mac）</summary>
    [Fact]
    public async Task DeletingRemoteWaitsForTheRunningRound()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        var id = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01" }, null).Id!.Value;
        var account = a.Cloud.Account!;
        a.Db.EnableCloud(account, null);
        a.Cloud.RefreshCounts();
        Task? delete = null;
        var early = true;
        fake.OnRecordUpload = async () =>
        {
            fake.OnRecordUpload = null;
            delete = Task.Run(a.Cloud.DeleteRemote);
            await Task.Delay(200);
            early = delete.IsCompleted;
        };
        await a.Cloud.Sync();
        await delete!;
        Assert.False(early);
        Assert.DoesNotContain(fake.StoredRecords.Values, r => r.Revision > 0 && !r.Deleted);
        a.Db.EnableCloud(account, null);
        a.Cloud.RefreshCounts();
        await a.Cloud.Sync();
        Assert.NotNull(a.Db.CloudMeetingOf(id, account)?.CloudId);   // 不再同步的是 null
        Assert.Contains(fake.StoredRecords.Values, r => !r.Deleted);
    }
}
