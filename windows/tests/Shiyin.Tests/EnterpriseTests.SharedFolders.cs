using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Services.Capture;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 共用資料夾（R151、M§126、design-windows §11.75）：兩個人（amy、bob）各自的拾音接同一台假伺服器走一次：
/// amy 共用給 bob、bob 拉到資料夾（同名的不合併）、bob 放的會議帶 sharedFolder、同事放的場數、改名跟著改、
/// 推的時候已經不是成員（403 not_member）這場留著再一輪、not_owner 不登出、停止共用變回一般的、又被加回來重推、離開
/// </summary>
public sealed partial class EnterpriseTests
{
    /// <summary>
    /// 照 M§126.1 的假伺服器（雲端紀錄＋共用資料夾），每個人自己的 token 和雲端紀錄（FakeEnterprise 只有一個帳號）。
    /// 會議的內容、錄音不收（PUT 直接回新的版本）：第一階段的 app 不下載同事放的會議，只看帶的 sharedFolder
    /// </summary>
    sealed class SharedFolderServer : IDisposable
    {
        public readonly TestServer Server = new();
        public readonly List<string> Requests = [];
        /// <summary>公司的員工名單（信箱 → 名字）</summary>
        public readonly Dictionary<string, string> Directory = new() { ["amy@example.com"] = "Amy", ["bob@example.com"] = "Bob" };

        public sealed class Record
        {
            public int Revision;
            public string? SharedFolder;
            public JsonObject Meta = [];
        }

        public sealed class Shared
        {
            public required string Name;
            public required string Owner;
            public readonly List<string> Members = [];
        }

        /// <summary>每個人的雲端紀錄：信箱 → 雲端 id → 一場</summary>
        public readonly Dictionary<string, Dictionary<string, Record>> Records = [];
        readonly Dictionary<string, (int Revision, JsonArray Folders)> folders = [];
        public readonly Dictionary<string, Shared> SharedFolders = [];
        readonly Dictionary<string, string> codes = [], tokens = [], refreshes = [];
        /// <summary>這個人下一次 GET shared 回上一次的清單（拿清單之後才被移除：推的時候 403 not_member）</summary>
        public string? StaleFor;
        /// <summary>回了幾次 403 not_member</summary>
        public int NotMember;
        readonly Dictionary<string, string> lastShared = [];
        readonly object gate = new();

        public SharedFolderServer() => Server.Handle = c => Handle(c);

        public Record? RecordOf(string email, Func<Record, bool> match)
        {
            lock (gate) return Records.GetValueOrDefault(email)?.Values.FirstOrDefault(match);
        }

        async Task Handle(HttpListenerContext c)
        {
            var path = c.Request.Url!.AbsolutePath;
            var method = c.Request.HttpMethod;
            lock (Requests) Requests.Add($"{method} {path}");
            using var reader = new MemoryStream();
            await c.Request.InputStream.CopyToAsync(reader);
            var body = Encoding.UTF8.GetString(reader.ToArray());
            switch (method, path)
            {
                case ("GET", "/api/v1/info"):
                    await Json(c, 200, new JsonObject
                    {
                        ["server"] = "shiyin", ["apiVersion"] = 1, ["minAppApi"] = 1, ["name"] = "測試公司", ["version"] = "1.2.0",
                        ["transcription"] = new JsonObject { ["engine"] = "breeze" }, ["llm"] = false,
                        ["records"] = new JsonObject { ["enabled"] = true }, ["sharedFolders"] = new JsonObject { ["enabled"] = true },
                    });
                    return;
                case ("GET", "/login"):
                    await Text(c, "<form>dev</form>");
                    return;
                case ("POST", "/login/dev"):
                {
                    var form = body.Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
                    var code = "code-" + Guid.NewGuid().ToString("N");
                    lock (gate) codes[code] = form["email"];
                    await Text(c, $"<script>window.location.replace(\"shiyin://auth?code={code}&state={Uri.EscapeDataString(form["state"])}\");</script>");
                    return;
                }
                case ("POST", "/api/v1/auth/token"):
                {
                    var o = JsonNode.Parse(body)!.AsObject();
                    string? email;
                    lock (gate)
                        email = o["grant_type"]!.GetValue<string>() == "authorization_code" ? codes.GetValueOrDefault(o["code"]!.GetValue<string>())
                            : refreshes.GetValueOrDefault(o["refresh_token"]!.GetValue<string>());
                    if (email is null) { await Error(c, 401, "unauthorized"); return; }
                    var (access, refresh) = ("access-" + Guid.NewGuid().ToString("N"), "refresh-" + Guid.NewGuid().ToString("N"));
                    lock (gate) (tokens[access], refreshes[refresh]) = (email, email);
                    await Json(c, 200, new JsonObject
                    {
                        ["access_token"] = access, ["expires_in"] = 3600, ["refresh_token"] = refresh,
                        ["user"] = new JsonObject { ["email"] = email, ["name"] = Directory.GetValueOrDefault(email, "") },
                    });
                    return;
                }
            }
            string? user;
            lock (gate) user = tokens.GetValueOrDefault(c.Request.Headers["Authorization"]?.Replace("Bearer ", "") ?? "");
            if (user is null) { await Error(c, 401, "unauthorized"); return; }
            if (path == "/api/v1/people")
            {
                var q = c.Request.QueryString["q"] ?? "";
                await Json(c, 200, new JsonObject
                {
                    ["people"] = new JsonArray([.. Directory.Where(p => p.Key.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Value.Contains(q, StringComparison.OrdinalIgnoreCase))
                        .Select(p => (JsonNode)new JsonObject { ["email"] = p.Key, ["name"] = p.Value })]),
                });
                return;
            }
            if (path.StartsWith("/api/v1/records/shared", StringComparison.Ordinal)) { await HandleShared(c, method, path, body, user); return; }
            if (path.StartsWith("/api/v1/records", StringComparison.Ordinal)) { await HandleRecords(c, method, path, body, user); return; }
            await Error(c, 404, "not_found");
        }

        async Task HandleRecords(HttpListenerContext c, string method, string path, string body, string user)
        {
            var rest = path["/api/v1/records".Length..].Trim('/');
            JsonObject? reply = null;
            var status = 200;
            lock (gate)
            {
                var mine = Records.TryGetValue(user, out var r) ? r : Records[user] = [];
                var (revision, list) = folders.GetValueOrDefault(user, (0, []));
                switch (method, rest)
                {
                    case ("GET", "changes"):
                        reply = new JsonObject { ["records"] = new JsonArray(), ["cursor"] = "0", ["more"] = false };
                        break;
                    case ("GET", "folders"):
                        reply = new JsonObject { ["revision"] = revision, ["folders"] = list.DeepClone() };
                        break;
                    case ("PUT", "folders"):
                    {
                        var o = JsonNode.Parse(body)!.AsObject();
                        if (o["baseRevision"]!.GetValue<int>() != revision) { status = 409; reply = ErrorBody("conflict", "衝突"); break; }
                        folders[user] = (revision + 1, o["folders"]!.AsArray().DeepClone().AsArray());
                        reply = new JsonObject { ["revision"] = revision + 1 };
                        break;
                    }
                    case ("GET", "usage"):
                        reply = new JsonObject { ["count"] = mine.Count, ["usedBytes"] = 0, ["quotaBytes"] = 20_000_000_000 };
                        break;
                    case ("PUT", var id):
                    {
                        var o = JsonNode.Parse(body)!.AsObject();
                        var shared = o["sharedFolder"]?.GetValue<string>();
                        // 帶不是自己加入的資料夾：403 not_member（M§126.1）
                        if (shared is not null && (!SharedFolders.TryGetValue(shared, out var folder) || folder.Owner != user && !folder.Members.Contains(user)))
                        {
                            status = 403;
                            NotMember++;
                            reply = ErrorBody("not_member", "你不是這個共用資料夾的成員");
                            break;
                        }
                        var record = mine.TryGetValue(id, out var existing) ? existing : mine[id] = new Record();
                        if (o["baseRevision"]!.GetValue<int>() != record.Revision) { status = 409; reply = new JsonObject { ["revision"] = record.Revision }; break; }
                        (record.Revision, record.SharedFolder, record.Meta) = (record.Revision + 1, shared, o["meta"]!.AsObject().DeepClone().AsObject());
                        reply = new JsonObject { ["revision"] = record.Revision };
                        break;
                    }
                    default:
                        status = 404;
                        reply = ErrorBody("not_found", "找不到");
                        break;
                }
            }
            await Json(c, status, reply!);
        }

        JsonObject Describe(string id, Shared folder, string user)
        {
            int Count(Func<string, bool> who) => Records.Where(p => who(p.Key)).Sum(p => p.Value.Values.Count(r => r.SharedFolder == id));
            return new JsonObject
            {
                ["id"] = id, ["name"] = folder.Name, ["role"] = folder.Owner == user ? "owner" : "member",
                ["owner"] = new JsonObject { ["email"] = folder.Owner, ["name"] = Directory.GetValueOrDefault(folder.Owner, "") },
                ["members"] = new JsonArray([.. folder.Members.Select(m => (JsonNode)new JsonObject { ["email"] = m, ["name"] = Directory.GetValueOrDefault(m, "") })]),
                ["meetings"] = new JsonObject { ["mine"] = Count(u => u == user), ["others"] = Count(u => u != user) },
                ["webUrl"] = $"/records/shared/{id}",
            };
        }

        /// <summary>移出共用：這個人（null：所有人）放在這個資料夾的會議不再共用（伺服器不換版本，app 不用重推）</summary>
        void Unshare(string id, string? who)
        {
            foreach (var (email, records) in Records)
                if (who is null || email == who)
                    foreach (var record in records.Values.Where(r => r.SharedFolder == id)) record.SharedFolder = null;
        }

        async Task HandleShared(HttpListenerContext c, string method, string path, string body, string user)
        {
            var parts = path["/api/v1/records/shared".Length..].Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            JsonObject reply;
            var status = 200;
            lock (gate)
            {
                Shared? folder = parts.Length > 0 ? SharedFolders.GetValueOrDefault(parts[0]) : null;
                var member = folder is not null && (folder.Owner == user || folder.Members.Contains(user));
                List<string> Unknown(IEnumerable<string> emails) => emails.Where(e => !Directory.ContainsKey(e)).ToList();
                switch (method, parts.Length)
                {
                    case ("GET", 0):
                        if (StaleFor == user && lastShared.TryGetValue(user, out var stale))
                        {
                            StaleFor = null;
                            reply = JsonNode.Parse(stale)!.AsObject();
                            break;
                        }
                        reply = new JsonObject
                        {
                            ["folders"] = new JsonArray([.. SharedFolders.Where(p => p.Value.Owner == user || p.Value.Members.Contains(user)).Select(p => (JsonNode)Describe(p.Key, p.Value, user))]),
                        };
                        lastShared[user] = reply.ToJsonString();
                        break;
                    case ("POST", 0):
                    {
                        var o = JsonNode.Parse(body)!.AsObject();
                        var id = o["id"]!.GetValue<string>();
                        var members = o["members"]!.AsArray().Select(m => m!.GetValue<string>().ToLowerInvariant()).Where(m => m != user).Distinct().ToList();
                        if (Unknown(members) is { Count: > 0 } unknown) { (status, reply) = (400, UnknownBody(unknown)); break; }
                        if (SharedFolders.TryGetValue(id, out var existing) && existing.Owner != user) { (status, reply) = (409, ErrorBody("exists", "已經有了")); break; }
                        status = existing is null ? 201 : 200;
                        var created = existing ?? (SharedFolders[id] = new Shared { Name = "", Owner = user });
                        created.Name = o["name"]!.GetValue<string>();
                        created.Members.Clear();
                        created.Members.AddRange(members);
                        reply = Describe(id, created, user);
                        break;
                    }
                    case ("PATCH", 1):
                    {
                        if (!member) { (status, reply) = (404, ErrorBody("not_found", "找不到")); break; }
                        if (folder!.Owner != user) { (status, reply) = (403, ErrorBody("not_owner", "只有建立的人能改共用資料夾")); break; }
                        var o = JsonNode.Parse(body)!.AsObject();
                        var add = (o["add"] as JsonArray ?? []).Select(m => m!.GetValue<string>().ToLowerInvariant()).ToList();
                        if (Unknown(add) is { Count: > 0 } unknown) { (status, reply) = (400, UnknownBody(unknown)); break; }
                        if (o["name"]?.GetValue<string>() is { } name) folder.Name = name;
                        folder.Members.AddRange(add.Where(a => a != folder.Owner && !folder.Members.Contains(a)));
                        foreach (var removed in (o["remove"] as JsonArray ?? []).Select(m => m!.GetValue<string>().ToLowerInvariant()))
                            if (folder.Members.Remove(removed)) Unshare(parts[0], removed);
                        reply = Describe(parts[0], folder, user);
                        break;
                    }
                    case ("DELETE", 1):
                        if (!member) { (status, reply) = (404, ErrorBody("not_found", "找不到")); break; }
                        if (folder!.Owner != user) { (status, reply) = (403, ErrorBody("not_owner", "只有建立的人能停止共用")); break; }
                        SharedFolders.Remove(parts[0]);
                        Unshare(parts[0], null);
                        reply = new JsonObject { ["ok"] = true };
                        break;
                    case ("POST", 2) when parts[1] == "leave":
                        if (!member) { (status, reply) = (404, ErrorBody("not_found", "找不到")); break; }
                        if (folder!.Owner == user) { (status, reply) = (400, ErrorBody("bad_request", "建立的人不能離開")); break; }
                        folder.Members.Remove(user);
                        Unshare(parts[0], user);
                        reply = new JsonObject { ["ok"] = true };
                        break;
                    default:
                        (status, reply) = (404, ErrorBody("not_found", "找不到"));
                        break;
                }
            }
            await Json(c, status, reply);
        }

        static JsonObject ErrorBody(string kind, string message) => new() { ["error"] = new JsonObject { ["kind"] = kind, ["message"] = message } };

        static JsonObject UnknownBody(List<string> emails) => new()
        {
            ["error"] = new JsonObject
            {
                ["kind"] = "unknown_member", ["message"] = "這些信箱不在公司的員工名單上", ["emails"] = new JsonArray([.. emails.Select(e => (JsonNode)e)]),
            },
        };

        static async Task Json(HttpListenerContext c, int status, JsonObject body)
        {
            var bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
            c.Response.StatusCode = status;
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        }

        static async Task Text(HttpListenerContext c, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            c.Response.StatusCode = 200;
            c.Response.ContentType = "text/html; charset=utf-8";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        }

        static Task Error(HttpListenerContext c, int status, string kind) => Json(c, status, ErrorBody(kind, "錯誤"));

        public void Dispose() => Server.Dispose();
    }

    /// <summary>一個人的一台電腦：自己的設定、認證、SHIYIN_HOME、登入（共用資料夾要兩個不同的人，Device 共用同一份設定）</summary>
    async Task<(AppController Controller, AppDatabase Db, CloudRecords Cloud, EnterpriseServer Server)> Colleague(SharedFolderServer fake, string email)
    {
        var own = AppSettings.InMemory();
        own.Set(AppSettings.ProviderKey, "none");
        var server = new EnterpriseServer(own, http, new MemorySecrets(), "5.0.0", email) { AllowLocalHttp = true };
        await server.DebugDevSignIn(fake.Server.Url, email);
        var paths = new ShiyinPaths(Path.Combine(home.Path, email));
        paths.EnsureDirectories();
        var db = new AppDatabase(paths.Database, paths.Backups);
        opened.Add(db);
        var models = new ModelStore(paths.Models, http, OfflineModels());
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http);
        var runner = new JobRunner(db, own, paths, models, llm, new WavDecoder(), new NoEngines(), new NoCompressor(), NoPower.Instance);
        var recorder = new Recorder(own, paths, NoPower.Instance, new Recorder.Hooks((_, _) => [], _ => null, null, _ => null));
        var controller = new AppController(db, own, paths, models, runner, recorder, new WavDecoder(), null, "5.0.0") { Enterprise = server };
        return (controller, db, new CloudRecords(controller, server, new CopyCompressor()), server);
    }

    static async Task Synced(CloudRecords cloud)
    {
        await cloud.Sync();
        // 同步自己排的下一輪（Enable、共用之後、again）：等它也做完
        await Eventually(() => !cloud.Running);
        await Task.Delay(50);
        await Eventually(() => !cloud.Running);
    }

    [Fact]
    public async Task SharedFolderBetweenTwoColleagues()
    {
        using var fake = new SharedFolderServer();
        var amy = await Colleague(fake, "amy@example.com");
        var bob = await Colleague(fake, "bob@example.com");
        Assert.True(amy.Controller.CanShareFolders);
        var stopped = new List<string>();
        bob.Cloud.SharedFolderStopped += name => { lock (stopped) stopped.Add(name); };
        bool SignedIn(EnterpriseServer s) => s.HasAccount && s.ExpiredMessage is null;

        // amy：「專案週會」放一場，打開雲端紀錄（全部存上去）
        var project = amy.Db.CreateFolder("專案週會");
        var amyMeeting = amy.Db.InsertMeeting(new Meeting { Title = "amy 的週會", TitleLocked = true, MeetingDate = "2026-12-01" }, null).Id!.Value;
        amy.Db.SetFolder([amyMeeting], project);
        amy.Cloud.Enable(all: true);
        await Synced(amy.Cloud);
        Assert.Null(fake.RecordOf("amy@example.com", _ => true)!.SharedFolder);

        // 不在員工名單的：伺服器回 unknown_member，帶是哪幾個信箱，沒有共用
        var unknown = await Assert.ThrowsAsync<SharedFolders.UnknownMembersException>(() => amy.Controller.ShareFolder(project, ["x@example.com"]));
        Assert.Equal(["x@example.com"], unknown.Emails);
        Assert.Equal(0, amy.Controller.FolderSharing(project));
        Assert.True(SignedIn(amy.Server));

        // 共用給 bob：資料夾變成我建立的（1），裡面已經同步過的那場帶 sharedFolder 重推
        await amy.Controller.ShareFolder(project, ["bob@example.com"]);
        var sharedId = amy.Db.FolderById(project)!.CloudId!;
        Assert.Equal(1, amy.Controller.FolderSharing(project));
        Assert.Equal(["bob@example.com"], fake.SharedFolders[sharedId].Members);
        await Synced(amy.Cloud);
        Assert.Equal(sharedId, fake.RecordOf("amy@example.com", _ => true)!.SharedFolder);
        Assert.Equal([sharedId], amy.Db.CloudFolders().Select(f => f.CloudId));   // 我建立的照樣在自己的清單

        // bob：自己也有一個「專案週會」（同名不合併），打開雲端紀錄 → 側欄多一個「專案週會（Amy）」（我加入的，2），同事放了 1 場
        var bobOwn = bob.Db.CreateFolder("專案週會");
        var bobMeeting = bob.Db.InsertMeeting(new Meeting { Title = "bob 的會", TitleLocked = true, MeetingDate = "2026-12-02" }, null).Id!.Value;
        bob.Db.SetFolder([bobMeeting], bobOwn);
        bob.Cloud.Enable(all: true);
        await Synced(bob.Cloud);
        var joined = bob.Db.Folders().Single(f => f.CloudId == sharedId);
        Assert.Equal(("專案週會（Amy）", 2, 1), (joined.Name, joined.Shared, joined.SharedOthers));
        Assert.Equal(bobOwn, bob.Db.Meeting(bobMeeting)!.FolderId);   // 自己的那個沒被併掉
        Assert.DoesNotContain(sharedId, bob.Db.CloudFolders().Select(f => f.CloudId));   // 我加入的不進自己的資料夾清單
        Assert.Equal("Amy", bob.Controller.SharedFolderInfo(joined.Id)!.Owner.Display);
        Assert.Equal($"{fake.Server.Url}/records/shared/{sharedId}", bob.Controller.SharedFolderWebUrl(joined.Id)!.ToString());

        // bob 把自己的會移進共用資料夾（同步中的會議不跳說明）→ 上傳帶 sharedFolder；amy 那邊同事放了 1 場
        Assert.False(bob.Controller.SharedMoveNeedsCloud([bobMeeting], joined.Id));
        bob.Controller.MoveToFolder([bobMeeting], joined.Id);
        await Synced(bob.Cloud);
        Assert.Equal(sharedId, fake.RecordOf("bob@example.com", _ => true)!.SharedFolder);
        await Synced(amy.Cloud);
        Assert.Equal(1, amy.Db.FolderById(project)!.SharedOthers);

        // 成員改名、帶不是成員的資料夾：403 not_owner、not_member 寫出伺服器的訊息，不登出
        var notOwner = await Assert.ThrowsAsync<EnterpriseException>(() => new SharedFolders(bob.Server).Update(sharedId, name: "bob 改的"));
        Assert.Equal("not_owner", notOwner.ServerKind);
        Assert.Equal("只有建立的人能改共用資料夾", notOwner.Message);
        Assert.True(SignedIn(bob.Server));
        var put = await bob.Server.CallRaw(HttpMethod.Put, "api/v1/records/x", new StringContent("""{"baseRevision":0,"meta":{},"content":{"bytes":1,"sha256":"x"},"sharedFolder":"no-such"}""",
            Encoding.UTF8, "application/json"), expireOnForbidden: false);
        Assert.Equal("not_member", EnterpriseServer.Failure(put.Status, put.Text).ServerKind);
        Assert.True(SignedIn(bob.Server));

        // amy 改名（先送到伺服器、成功才改這台）→ bob 跟著改（名稱沒被用掉了）
        amy.Controller.RenameFolder(project, "專案週會 2027");
        await Eventually(() => amy.Db.FolderName(project) == "專案週會 2027");
        Assert.Equal("專案週會 2027", fake.SharedFolders[sharedId].Name);
        await Synced(bob.Cloud);
        Assert.Equal("專案週會 2027", bob.Db.FolderName(joined.Id));
        // bob 不能改我加入的資料夾的名稱
        Assert.Equal(joined.Id, bob.Controller.RenameFolder(joined.Id, "亂改"));
        Assert.Equal("專案週會 2027", bob.Db.FolderName(joined.Id));

        // 拿 GET shared 之後才被移除（推的時候 403 not_member）：這場留著要上傳，馬上再一輪，套用之後資料夾變回一般的、不帶 sharedFolder 推上去
        bob.Controller.UpdateInfo(bobMeeting, "bob 的會（改）", "2026-12-02", "");
        await bob.Cloud.Sync();   // 先記住一份還是成員的清單
        bob.Controller.UpdateInfo(bobMeeting, "bob 的會（再改）", "2026-12-02", "");
        fake.StaleFor = "bob@example.com";
        await amy.Controller.RemoveSharedFolderMember(project, "bob@example.com");
        var rejected = fake.NotMember;
        await Synced(bob.Cloud);
        await Eventually(() => bob.Db.FolderById(joined.Id)!.Shared == 0 && !bob.Cloud.Running);
        Assert.Equal(0, bob.Db.CloudMeetingOf(bobMeeting, bob.Cloud.Account!)!.Dirty);
        var bobRecord = fake.RecordOf("bob@example.com", _ => true)!;
        Assert.Equal("bob 的會（再改）", bobRecord.Meta["title"]!.GetValue<string>());
        Assert.Null(bobRecord.SharedFolder);
        Assert.Equal(joined.Id, bob.Db.Meeting(bobMeeting)!.FolderId);   // 會議留在同名的資料夾
        Assert.Contains(sharedId, bob.Db.CloudFolders().Select(f => f.CloudId));   // 變成自己的資料夾
        Assert.Equal(["專案週會 2027"], stopped);   // 通知一次
        Assert.Equal(rejected + 1, fake.NotMember);   // 帶著 sharedFolder 推了一次被拒，下一輪不帶
        Assert.True(SignedIn(bob.Server));

        // 又被加回來：同一個資料夾變回共用的，裡面的那場帶 sharedFolder 重推
        await amy.Controller.AddSharedFolderMembers(project, ["bob@example.com"]);
        await Synced(bob.Cloud);
        Assert.Equal(2, bob.Db.FolderById(joined.Id)!.Shared);
        Assert.Equal(sharedId, fake.RecordOf("bob@example.com", _ => true)!.SharedFolder);

        // bob 離開：這台的資料夾變回一般的、會議留著、伺服器移出共用
        Assert.True(await bob.Controller.LeaveSharedFolder(joined.Id));
        Assert.Equal(0, bob.Db.FolderById(joined.Id)!.Shared);
        Assert.DoesNotContain("bob@example.com", fake.SharedFolders[sharedId].Members);
        Assert.Null(fake.RecordOf("bob@example.com", _ => true)!.SharedFolder);
        await Synced(bob.Cloud);
        Assert.Equal(0, bob.Db.FolderById(joined.Id)!.Shared);   // 下一輪也不會又變回共用的
        Assert.Single(stopped);   // 自己離開的不通知

        // 留下的同名資料夾自己共用出去：沿用的 id 還是 amy 的共用資料夾（409 exists），換一個新的 id 再建，amy 的不動
        await bob.Controller.ShareFolder(joined.Id, ["amy@example.com"]);
        var ownId = bob.Db.FolderById(joined.Id)!.CloudId!;
        Assert.NotEqual(sharedId, ownId);
        Assert.Equal(1, bob.Db.FolderById(joined.Id)!.Shared);
        Assert.Equal("bob@example.com", fake.SharedFolders[ownId].Owner);
        Assert.Equal("amy@example.com", fake.SharedFolders[sharedId].Owner);
        await Synced(bob.Cloud);
        Assert.Equal(ownId, fake.RecordOf("bob@example.com", _ => true)!.SharedFolder);
        Assert.True(await bob.Controller.StopSharingFolder(joined.Id));

        // amy 停止共用：成員看不到了，amy 的資料夾變回一般的
        Assert.True(await amy.Controller.StopSharingFolder(project));
        Assert.Equal(0, amy.Controller.FolderSharing(project));
        Assert.Empty(fake.SharedFolders);
        Assert.Null(fake.RecordOf("amy@example.com", _ => true)!.SharedFolder);
        await Synced(amy.Cloud);
        Assert.Equal(0, amy.Controller.FolderSharing(project));
        Assert.Equal(project, amy.Db.Meeting(amyMeeting)!.FolderId);
        Assert.True(SignedIn(amy.Server) && SignedIn(bob.Server));
    }
}
