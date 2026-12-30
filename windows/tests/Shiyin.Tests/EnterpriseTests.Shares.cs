using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Services.Capture;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 透過企業伺服器分享會議（R125、M§99、design-windows §11.58）：標準答案 server/shares.json；
/// 假伺服器照 M§99.2 回應：建分享、續傳、更新版本、名單、連結、與我分享、匯入、用連結打開、伺服器關掉分享、不合理的回應
/// </summary>
public sealed partial class EnterpriseTests
{
    sealed partial class FakeEnterprise
    {
        public sealed class FakeShare
        {
            public string Id = "";
            public string Status = "uploading";
            public int Version = 1;
            public long Expected;
            public string Sha = "";
            public byte[] Received = [];
            public byte[] Package = [];
            public bool Uploading = true;
            public bool NewVersion;
            public JsonNode? Meeting;
            public JsonNode? Contents;
            public string? ExpiresAt;
            public readonly List<string> Recipients = [];
            public readonly Dictionary<string, int> Imported = [];
            public string? LinkAccess;
            public string LinkToken = "tok-" + Guid.NewGuid().ToString("N")[..16];
            /// <summary>密碼連結的密碼（R137.1）；換成別的權限時清掉</summary>
            public string? Password;
            /// <summary>只能看，不能下載或匯入（R137.2）</summary>
            public bool ViewOnly;
        }

        /// <summary>建分享收到的本體（看 viewOnly 帶了沒）</summary>
        public JsonObject? LastCreateBody;
        /// <summary>用連結存取時收到的 X-Shiyin-Share-Password</summary>
        public readonly List<string?> SharePasswords = [];

        /// <summary>密碼連結（M§109.2）：沒帶 403 password_required、不對 403 wrong_password；回傳 true 是擋下來了</summary>
        async Task<bool> RejectPassword(HttpListenerContext c, FakeShare share)
        {
            // HttpListener 照 Latin-1 讀標頭：app 送的是 UTF-8 的位元組（中文的密碼），換回來再比
            var given = c.Request.Headers["X-Shiyin-Share-Password"] is { } raw ? Uri.UnescapeDataString(raw) : null;   // UTF-8 的百分比編碼（M§109.2）
            lock (SharePasswords) SharePasswords.Add(given);
            if (share.LinkAccess != "password") return false;
            if (given is null) { await Error(c, 403, "password_required", "這個連結要密碼"); return true; }
            if (given != share.Password) { await Error(c, 403, "wrong_password", "密碼不對"); return true; }
            return false;
        }

        /// <summary>info 的 sharing；null 是舊的伺服器、沒開</summary>
        public JsonObject? Sharing;
        /// <summary>公司在後台關掉了分享：分享的端點都回 403</summary>
        public bool SharingOff;
        /// <summary>舊的伺服器：沒有 share-links（沒有本體的 404）</summary>
        public bool NoShareLinks;
        public readonly Dictionary<string, FakeShare> Shares = [];
        public readonly HashSet<string> Hidden = [];
        /// <summary>第一次 PATCH 回 409、位置 0（斷線後接著傳）</summary>
        public bool ConflictOnce;
        /// <summary>每次 PATCH 先等這麼久（測取消）</summary>
        public int PatchDelayMs;
        /// <summary>加名單、建連結先等這麼久再做（測傳完之後才取消）</summary>
        public int RecipientsDelayMs;
        /// <summary>建分享回這個 id（不合理的回應）</summary>
        public string? CreateId;
        /// <summary>詳情回這段原文（不合理的回應）</summary>
        public string? DetailBody;
        /// <summary>詳情先等這麼久再回（測讀到一半停止分享）</summary>
        public int DetailDelayMs;
        public string? LastPeopleQuery;

        async Task<bool> HandleShare(HttpListenerContext c, string method, string path, byte[] body, bool authorized)
        {
            // 貼上網址匯入（R135、M§99.2）：用連結的代碼查是哪一場，回摘要＋id
            if (path.StartsWith("/api/v1/share-links/", StringComparison.Ordinal) && method == "GET")
            {
                if (NoShareLinks) { c.Response.StatusCode = 404; c.Response.Close(); return true; }
                var token = path["/api/v1/share-links/".Length..];
                if (Shares.Values.FirstOrDefault(s => s.LinkAccess is not null && s.LinkToken == token) is not { } found) { await Error(c, 404, "not_found", "找不到這個分享"); return true; }
                if (!authorized && found.LinkAccess is not ("public" or "password")) { await Error(c, 401, "unauthorized"); return true; }
                if (!authorized && await RejectPassword(c, found)) return true;
                await Json(c, 200, new JsonObject
                {
                    ["id"] = found.Id, ["from"] = new JsonObject { ["email"] = "bob@example.com", ["name"] = "Bob" }, ["meeting"] = found.Meeting?.DeepClone(),
                    ["contents"] = found.Contents?.DeepClone(), ["bytes"] = found.Package.Length, ["version"] = found.Version, ["expiresAt"] = found.ExpiresAt,
                    ["viewOnly"] = found.ViewOnly,
                });
                return true;
            }
            if (!path.StartsWith("/api/v1/shares", StringComparison.Ordinal) && !path.StartsWith("/api/v1/shared-with-me", StringComparison.Ordinal)
                && path != "/api/v1/people") return false;
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var share = parts.Length >= 4 && parts[2] == "shares" ? Shares.GetValueOrDefault(parts[3]) : null;
            var rest = parts.Length >= 5 ? parts[4] : "";
            if (!authorized)
            {
                // 公開的連結、密碼連結（代碼對）：摘要、下載、回報匯入；密碼連結要帶對的密碼，只能看的不能下載
                var byLink = share is { LinkAccess: "public" or "password" } && c.Request.QueryString["t"] == share.LinkToken
                             && (method, rest) is ("GET", "summary") or ("GET", "package") or ("POST", "imported");
                if (!byLink) { await Error(c, Disabled ? 403 : 401, Disabled ? "forbidden" : "unauthorized"); return true; }
                if (await RejectPassword(c, share!)) return true;
                if (share!.ViewOnly && (method, rest) is ("GET", "package")) { await Error(c, 403, "view_only", "分享的人設定只能看"); return true; }
            }
            else if (SharingOff) { await Error(c, 403, "forbidden", "公司沒有開放分享會議"); return true; }
            if (path == "/api/v1/people")
            {
                LastPeopleQuery = c.Request.QueryString["q"];
                await Json(c, 200, new JsonObject { ["people"] = new JsonArray(new JsonObject { ["email"] = "bob@example.com", ["name"] = "Bob" }, new JsonObject { ["name"] = "沒有信箱" }) });
                return true;
            }
            if (path == "/api/v1/shared-with-me" && method == "GET")
            {
                var list = Shares.Values.Where(s => s.Recipients.Contains("amy@example.com") && !Hidden.Contains(s.Id) && s.Package.Length > 0)
                    .Select(s => (JsonNode)new JsonObject
                    {
                        ["id"] = s.Id, ["from"] = new JsonObject { ["email"] = "bob@example.com", ["name"] = "Bob" }, ["meeting"] = s.Meeting?.DeepClone(),
                        ["contents"] = s.Contents?.DeepClone(), ["bytes"] = s.Package.Length, ["version"] = s.Version, ["updatedAt"] = "2026-11-27T05:00:00Z",
                        ["expiresAt"] = s.ExpiresAt, ["importedVersion"] = s.Imported.TryGetValue("amy@example.com", out var v) ? v : null, ["viewOnly"] = s.ViewOnly,
                    });
                await Json(c, 200, new JsonObject { ["shares"] = new JsonArray([.. list]) });
                return true;
            }
            if (parts.Length == 4 && parts[2] == "shared-with-me" && method == "DELETE")
            {
                Hidden.Add(parts[3]);
                await NoContent(c);
                return true;
            }
            if (path == "/api/v1/shares" && method == "POST")
            {
                var o = JsonNode.Parse(body)!.AsObject();
                LastCreateBody = o;
                var id = CreateId ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
                Shares[id] = new FakeShare
                {
                    Id = id, Expected = o["package"]!["bytes"]!.GetValue<long>(), Sha = o["package"]!["sha256"]!.GetValue<string>(),
                    Meeting = o["meeting"]!.DeepClone(), Contents = o["contents"]!.DeepClone(),
                    ExpiresAt = o["expiresInDays"] is JsonValue days ? $"2026-12-{days.GetValue<int>():00}T00:00:00Z" : null,
                    ViewOnly = o["viewOnly"]?.GetValue<bool>() ?? false,
                };
                await Json(c, 201, new JsonObject { ["id"] = id, ["status"] = "uploading" });
                return true;
            }
            if (share is null) { await Error(c, 404, "not_found", "找不到這個分享"); return true; }
            switch (method, rest)
            {
                case ("GET", ""):
                    if (DetailDelayMs > 0) await Task.Delay(DetailDelayMs);
                    if (DetailBody is not null) { await Text(c, 200, DetailBody); return true; }
                    await Json(c, 200, Detail(share));
                    return true;
                case ("PATCH", ""):
                {
                    var o = JsonNode.Parse(body)!.AsObject();
                    if (o.ContainsKey("expiresInDays"))
                        share.ExpiresAt = o["expiresInDays"] is JsonValue days ? $"2026-12-{days.GetValue<int>():00}T00:00:00Z" : null;
                    if (o["viewOnly"] is JsonValue viewOnly) share.ViewOnly = viewOnly.GetValue<bool>();
                    await Json(c, 200, Detail(share));
                    return true;
                }
                case ("DELETE", ""):
                    Shares.Remove(share.Id);
                    await NoContent(c);
                    return true;
                case ("POST", "versions"):
                {
                    var o = JsonNode.Parse(body)!.AsObject();
                    (share.Expected, share.Sha, share.Received, share.Uploading, share.NewVersion) =
                        (o["package"]!["bytes"]!.GetValue<long>(), o["package"]!["sha256"]!.GetValue<string>(), [], true, true);
                    share.Meeting = o["meeting"]!.DeepClone();
                    await Json(c, 200, Detail(share));
                    return true;
                }
                case ("HEAD", "package"):
                    c.Response.Headers["Upload-Offset"] = share.Received.Length.ToString();
                    c.Response.StatusCode = 200;
                    c.Response.Close();
                    return true;
                case ("PATCH", "package"):
                {
                    if (PatchDelayMs > 0) await Task.Delay(PatchDelayMs);
                    var offset = long.Parse(c.Request.Headers["Upload-Offset"]!);
                    if (ConflictOnce || offset != share.Received.Length)
                    {
                        ConflictOnce = false;
                        c.Response.Headers["Upload-Offset"] = share.Received.Length.ToString();
                        await Error(c, 409, "conflict");
                        return true;
                    }
                    share.Received = [.. share.Received, .. body];
                    if (share.Received.Length == share.Expected)
                    {
                        if (Convert.ToHexStringLower(SHA256.HashData(share.Received)) != share.Sha) { share.Received = []; await Error(c, 400, "bad_request"); return true; }
                        share.Package = share.Received;
                        share.Received = [];
                        if (share.NewVersion) share.Version++;
                        (share.Status, share.Uploading, share.NewVersion) = ("ready", false, false);
                    }
                    c.Response.Headers["Upload-Offset"] = (share.Package.Length > 0 && share.Received.Length == 0 ? share.Package.Length : share.Received.Length).ToString();
                    c.Response.StatusCode = 204;
                    c.Response.Close();
                    return true;
                }
                case ("POST", "recipients"):
                {
                    if (RecipientsDelayMs > 0) await Task.Delay(RecipientsDelayMs);
                    var emails = JsonNode.Parse(body)!["emails"]!.AsArray().Select(e => e!.GetValue<string>()).ToList();
                    var refused = emails.Where(e => !e.EndsWith("@example.com", StringComparison.Ordinal)).ToList();
                    if (refused.Count > 0) { await Error(c, 400, "bad_request", "不能分享給公司以外的信箱：" + string.Join("、", refused)); return true; }
                    foreach (var e in emails) if (!share.Recipients.Contains(e)) share.Recipients.Add(e);
                    await Json(c, 200, new JsonObject { ["recipients"] = RecipientsJson(share) });
                    return true;
                }
                case ("DELETE", "recipients") when parts.Length == 6:
                    share.Recipients.Remove(Uri.UnescapeDataString(parts[5]));
                    await NoContent(c);
                    return true;
                case ("POST", "link"):
                {
                    // 密碼連結（M§109.2）：換成 password 一定要帶密碼，已經是 password 時再帶是改密碼（網址不變）；換成別的權限時刪掉密碼
                    var o = JsonNode.Parse(body)!.AsObject();
                    var access = o["access"]!.GetValue<string>();
                    var password = o["password"]?.GetValue<string>();
                    if (access == "password" && password is null && share.LinkAccess != "password") { await Error(c, 400, "bad_request", "要設密碼"); return true; }
                    if (password is { Length: < 4 or > 64 }) { await Error(c, 400, "bad_request", "密碼要 4～64 個字"); return true; }
                    share.LinkAccess = access;
                    share.Password = access == "password" ? password ?? share.Password : null;
                    await Json(c, 200, LinkJson(share)!);
                    return true;
                }
                case ("DELETE", "link"):
                    share.LinkAccess = null;
                    await NoContent(c);
                    return true;
                case ("GET", "summary"):
                    await Json(c, 200, new JsonObject
                    {
                        ["from"] = new JsonObject { ["email"] = "bob@example.com", ["name"] = "Bob" }, ["meeting"] = share.Meeting?.DeepClone(),
                        ["contents"] = share.Contents?.DeepClone(), ["bytes"] = share.Package.Length, ["version"] = share.Version, ["expiresAt"] = share.ExpiresAt,
                        ["viewOnly"] = share.ViewOnly,
                    });
                    return true;
                case ("GET", "package"):
                {
                    var range = c.Request.Headers["Range"] ?? "";
                    var match = System.Text.RegularExpressions.Regex.Match(range, @"^bytes=(\d+)-(\d+)$");
                    var total = share.Package.Length;
                    var start = match.Success ? int.Parse(match.Groups[1].Value) : 0;
                    var end = match.Success ? Math.Min(int.Parse(match.Groups[2].Value), total - 1) : total - 1;
                    if (start >= total) { await Error(c, 416, "range_not_satisfiable"); return true; }
                    var slice = share.Package[start..(end + 1)];
                    c.Response.StatusCode = match.Success ? 206 : 200;
                    if (match.Success) c.Response.Headers["Content-Range"] = $"bytes {start}-{end}/{total}";
                    c.Response.Headers["X-Shiyin-Share-Version"] = share.Version.ToString();
                    await c.Response.OutputStream.WriteAsync(slice);
                    c.Response.Close();
                    return true;
                }
                case ("POST", "imported"):
                    share.Imported["amy@example.com"] = JsonNode.Parse(body)!["version"]!.GetValue<int>();
                    await NoContent(c);
                    return true;
            }
            await Error(c, 404, "not_found");
            return true;
        }

        static JsonArray RecipientsJson(FakeShare share) => new([.. share.Recipients.Select(e => (JsonNode)new JsonObject
        {
            ["email"] = e, ["name"] = e == "bob@example.com" ? "Bob" : null, ["openedAt"] = null,
            ["importedAt"] = share.Imported.ContainsKey(e) ? "2026-11-27T05:04:00Z" : null, ["importedVersion"] = share.Imported.TryGetValue(e, out var v) ? v : null,
        })]);

        JsonObject? LinkJson(FakeShare share) => share.LinkAccess is null ? null
            : new JsonObject { ["url"] = $"{Server.Url}/s/{share.LinkToken}", ["access"] = share.LinkAccess };

        JsonObject Detail(FakeShare share) => new()
        {
            ["id"] = share.Id, ["status"] = share.Status, ["version"] = share.Version, ["expiresAt"] = share.ExpiresAt, ["meeting"] = share.Meeting?.DeepClone(),
            ["contents"] = share.Contents?.DeepClone(), ["bytes"] = share.Package.Length, ["uploading"] = share.Uploading,
            ["recipients"] = RecipientsJson(share), ["link"] = LinkJson(share), ["viewOnly"] = share.ViewOnly,
        };

        static Task NoContent(HttpListenerContext c)
        {
            c.Response.StatusCode = 204;
            c.Response.Close();
            return Task.CompletedTask;
        }
    }

    // MARK: 標準答案

    static JsonNode? Nullable<T>(T? value) where T : struct => value is { } v ? JsonValue.Create(v) : null;

    static JsonNode? MeetingJson(EnterpriseShares.MeetingInfo? m) => m is null ? null : new JsonObject
    {
        ["title"] = m.Title, ["meetingDate"] = m.MeetingDate, ["durationSeconds"] = Nullable(m.DurationSeconds), ["language"] = m.Language,
    };

    static JsonObject ContentsJson(EnterpriseShares.Contents c) => new() { ["audio"] = c.Audio, ["userNotes"] = c.UserNotes, ["documents"] = c.Documents };

    static JsonObject PersonJson(EnterpriseShares.Person p) => new() { ["email"] = p.Email, ["name"] = p.Name, ["display"] = p.Display };

    /// <summary>標準答案（M§99.6）：建分享送的本體、info.sharing／詳情／與我分享／摘要的解析、不合理的值、名單 500 人截斷、shiyin://share 連結</summary>
    [Fact]
    public void SharesMatchMac()
    {
        var f = JsonNode.Parse(Golden.Fixtures.GetProperty("shares").GetRawText())!.AsObject();
        static int? Int(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<int>() : null;
        var actual = new JsonObject
        {
            ["create"] = new JsonArray([.. f["create"]!.AsArray().Select(item =>
            {
                var m = item!["meeting"]!;
                var k = item["contents"]!;
                var info = new EnterpriseShares.MeetingInfo(m["title"]?.GetValue<string>() ?? "", m["meetingDate"]?.GetValue<string>() ?? "", Int(m["durationSeconds"]),
                    m["language"]?.GetValue<string>() ?? "zh");
                var contents = new EnterpriseShares.Contents(k["audio"]?.GetValue<bool>() ?? true, k["userNotes"]?.GetValue<bool>() ?? true, k["documents"]?.GetValue<bool>() ?? true);
                return (JsonNode)new JsonObject
                {
                    ["input"] = item.DeepClone(),
                    ["body"] = EnterpriseShares.CreateBody(info, contents, Int(item["bytes"]) ?? 0, item["sha256"]?.GetValue<string>() ?? "", Int(item["expiresInDays"]),
                        item["viewOnly"]?.GetValue<bool>() ?? false),
                };
            })]),
            ["sharing"] = new JsonArray([.. f["sharing"]!.AsArray().Select(input => (JsonNode)new JsonObject
            {
                ["input"] = input?.DeepClone(),
                ["sharing"] = EnterpriseShares.ParseSharing(input) is { } s
                    ? new JsonObject
                    {
                        ["publicLinks"] = s.PublicLinks, ["maxDays"] = Nullable(s.MaxDays), ["maxBytes"] = Nullable(s.MaxBytes),
                        ["linkAccess"] = new JsonArray([.. s.AllowedAccess.Select(a => (JsonNode)a)]), ["viewOnly"] = s.SupportsViewOnly,
                    } : null,
            })]),
            ["detail"] = new JsonArray([.. f["detail"]!.AsArray().Select(input =>
            {
                var d = EnterpriseShares.ParseDetail(input);
                return (JsonNode)new JsonObject
                {
                    ["input"] = input?.DeepClone(),
                    ["detail"] = d is null ? null : new JsonObject
                    {
                        ["id"] = d.Id, ["status"] = d.Status, ["version"] = d.Version, ["expiresAt"] = d.ExpiresAt, ["meeting"] = MeetingJson(d.Meeting),
                        ["contents"] = ContentsJson(d.Contents), ["bytes"] = d.Bytes, ["uploading"] = d.Uploading, ["recipientCount"] = d.Recipients.Count,
                        ["recipients"] = new JsonArray([.. d.Recipients.Take(3).Select(r => (JsonNode)new JsonObject
                        {
                            ["email"] = r.Email, ["name"] = r.Name, ["openedAt"] = r.OpenedAt, ["importedAt"] = r.ImportedAt, ["importedVersion"] = Nullable(r.ImportedVersion),
                        })]),
                        ["link"] = d.Link is { } link ? new JsonObject { ["url"] = link.Url, ["access"] = link.Access } : null,
                        ["viewOnly"] = d.ViewOnly,
                    },
                };
            })]),
            ["sharedWithMe"] = new JsonArray([.. f["sharedWithMe"]!.AsArray().Select(input => (JsonNode)new JsonObject
            {
                ["input"] = input?.DeepClone(),
                ["items"] = new JsonArray([.. EnterpriseShares.ParseSharedWithMe(input).Select(i => (JsonNode)new JsonObject
                {
                    ["id"] = i.Id, ["from"] = PersonJson(i.From), ["meeting"] = MeetingJson(i.Meeting), ["contents"] = ContentsJson(i.Contents), ["bytes"] = i.Bytes,
                    ["version"] = i.Version, ["updatedAt"] = i.UpdatedAt, ["expiresAt"] = i.ExpiresAt, ["importedVersion"] = Nullable(i.ImportedVersion),
                    ["isNew"] = i.IsNew, ["title"] = i.Title, ["viewOnly"] = i.ViewOnly,
                })]),
            })]),
            ["summary"] = new JsonArray([.. f["summary"]!.AsArray().Select(input =>
            {
                var s = EnterpriseShares.ParseSummary(input);
                return (JsonNode)new JsonObject
                {
                    ["input"] = input?.DeepClone(),
                    ["summary"] = s is null ? null : new JsonObject
                    {
                        ["from"] = PersonJson(s.From), ["meeting"] = MeetingJson(s.Meeting), ["contents"] = ContentsJson(s.Contents), ["bytes"] = s.Bytes,
                        ["version"] = s.Version, ["expiresAt"] = s.ExpiresAt, ["viewOnly"] = s.ViewOnly,
                    },
                };
            })]),
            ["links"] = new JsonArray([.. f["links"]!.AsArray().Select(input =>
            {
                var link = EnterpriseShares.ParseShareLink(input!.GetValue<string>());
                return (JsonNode)new JsonObject
                {
                    ["input"] = input.DeepClone(),
                    ["link"] = link is null ? null : new JsonObject { ["server"] = link.Server.ToString().TrimEnd('/'), ["id"] = link.Id, ["token"] = link.Token },
                };
            })]),
            // 貼上的網址（R135）
            ["pastedLinks"] = new JsonArray([.. f["pastedLinks"]!.AsArray().Select(input =>
            {
                var link = EnterpriseShares.ParsePastedLink(input!.GetValue<string>());
                return (JsonNode)new JsonObject
                {
                    ["input"] = input.DeepClone(),
                    ["link"] = link is null ? null : new JsonObject
                    {
                        ["kind"] = link.Share is null ? "code" : "share", ["server"] = link.Server.ToString().TrimEnd('/'),
                        ["id"] = link.Share?.Id, ["token"] = link.Share is { } s ? s.Token : link.Token,
                    },
                };
            })]),
        };
        Golden.Json("server/shares.json", actual.ToJsonString());
        // Windows 交過來的網址多一個斜線（shiyin://share/?…）、沒有 // 的寫法也認得
        Assert.NotNull(EnterpriseShares.ParseShareLink("shiyin://share/?server=https://shiyin.example.com&id=a5e7e310b4ea9ff95109b5b46dab6b74"));
        Assert.NotNull(EnterpriseShares.ParseShareLink("shiyin:share?server=https://shiyin.example.com&id=a5e7e310b4ea9ff95109b5b46dab6b74"));
        Assert.False(EnterpriseShares.IsShareLink("shiyin://shared?server=x"));
        // DEBUG 可以連本機的 http（同登入）
        Assert.Null(EnterpriseShares.ParseShareLink("shiyin://share?server=http://127.0.0.1:8788&id=a5e7e310b4ea9ff95109b5b46dab6b74"));
        Assert.NotNull(EnterpriseShares.ParseShareLink("shiyin://share?server=http://127.0.0.1:8788&id=a5e7e310b4ea9ff95109b5b46dab6b74", allowLocalHttp: true));
    }

    // MARK: 流程

    (AppController Controller, AppDatabase Db, ShiyinPaths Paths) ShareController(EnterpriseServer server, IExportPlatform? exporter = null)
    {
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        var db = new AppDatabase(paths.Database, paths.Backups);
        opened.Add(db);
        settings.Set(AppSettings.ProviderKey, "none");
        var models = new ModelStore(paths.Models, http, OfflineModels());
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http);
        var runner = new JobRunner(db, settings, paths, models, llm, new WavDecoder(), new NoEngines(), new NoCompressor(), NoPower.Instance);
        var recorder = new Recorder(settings, paths, NoPower.Instance, new Recorder.Hooks((_, _) => [], _ => null, null, _ => null));
        var controller = new AppController(db, settings, paths, models, runner, recorder, new WavDecoder(), exporter, "5.1.0") { Enterprise = server };
        return (controller, db, paths);
    }

    /// <summary>平台的匯出（WebView2、Word）在 Mac 上沒有：寫一個看得出是誰寫的小檔（用 email 寄出的測試只看檔名、順序）</summary>
    sealed class FakeExport : IExportPlatform
    {
        public Task NotesPdf(ExportBundle bundle, string path, CancellationToken cancel) => File.WriteAllTextAsync(path, "%PDF fake", cancel);
        public Task NotesDocx(ExportBundle bundle, string path, CancellationToken cancel) => File.WriteAllTextAsync(path, "PK fake docx", cancel);
        public Task TranscriptDocx(ExportBundle bundle, bool times, bool speakers, string path, CancellationToken cancel) => Task.CompletedTask;
        public Task MindMapPng(Notes.MindMap.Layout layout, MeetingLanguage language, string path, CancellationToken cancel) => Task.CompletedTask;
        public Task MindMapPdf(Notes.MindMap.Layout layout, MeetingLanguage language, string path, CancellationToken cancel) => Task.CompletedTask;
        public Task Audio(string source, string format, string path, bool mixChannels, IProgress<double>? progress, CancellationToken cancel) => Task.CompletedTask;
    }

    long ShareableMeeting(AppDatabase db, ShiyinPaths paths)
    {
        var source = Path.Combine(home.Path, "週會.wav");
        File.Copy(Wav(2).Wav, source, overwrite: true);
        var meeting = Importer.ImportFile(source, new ImportOptions(), db, paths, settings);
        var id = meeting.Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, Start = 0, End = 2, Text = "大家好", Speaker = 1 }], 2, 1, transcribedWith: "breeze");
        db.UpdateUserNotes(id, "我的筆記");
        return id;
    }

    /// <summary>用 email 寄出（R125.11、M§99.4）：主旨、內文同 Mac 的字；上次勾的附件；三種附件的順序、檔名、封包</summary>
    [Fact]
    public async Task EmailAttachmentsAndDraft()
    {
        var server = await SignedIn();
        var (controller, db, paths) = ShareController(server);
        var id = ShareableMeeting(db, paths);
        db.SaveNotes(id, new MeetingNotes { Title = "週會", Summary = [new MeetingNotes.Item("確認上線時程")] }, "claude", "整理", NotesSource.Generated);
        var meeting = db.Meeting(id)!;
        Assert.Equal(meeting.DisplayTitle, EmailDraft.Subject(meeting));
        Assert.Equal($"附件是「{meeting.DisplayTitle}」（{meeting.MeetingDate}）的會議紀錄。", EmailDraft.Body(meeting, package: false));
        Assert.Equal($"附件是「{meeting.DisplayTitle}」（{meeting.MeetingDate}）的會議紀錄。\n\n.shiyin 用拾音打開可以匯入整場會議（逐字稿、錄音、說話者）。還沒有拾音：https://shiyin.weibuilds.com",
            EmailDraft.Body(meeting, package: true));
        // Mac 原始碼裡的字一樣（介面字串的鍵相同，英文由翻譯表）
        var mac = File.ReadAllText(Path.Combine(Golden.Root, "..", "..", "Sources", "Shiyin", "Store", "Shares.swift")).Replace("\r\n", "\n");
        Assert.Contains("附件是「\\(meeting.displayTitle)」（\\(meeting.meetingDate)）的會議紀錄。", mac);
        Assert.Contains(".shiyin 用拾音打開可以匯入整場會議（逐字稿、錄音、說話者）。還沒有拾音：\\(siteURL)", mac);
        Assert.Contains(EmailDraft.SiteUrl, mac);

        // 上次勾的：沒存過是只有 PDF，存了照存的
        Assert.Equal([EmailAttachment.Pdf], controller.SavedEmailItems);
        controller.SavedEmailItems = [EmailAttachment.Shiyin, EmailAttachment.Docx];
        Assert.Equal(["docx", "shiyin"], settings.StringList(AppController.EmailShareItemsKey));
        Assert.Equal([EmailAttachment.Docx, EmailAttachment.Shiyin], controller.SavedEmailItems.Order());
        controller.SavedEmailItems = [];
        Assert.Empty(controller.SavedEmailItems);

        // 沒有平台的匯出（PDF、Word 要 WebView2、Word）：說明不能匯出，不是當掉
        await Assert.ThrowsAsync<AppController.ExportException>(() => controller.EmailAttachments(id, new HashSet<EmailAttachment> { EmailAttachment.Docx }));
        // 有平台的匯出：三種附件照固定的順序、匯出的檔名，都在 tmp/email-…；封包是真的
        (controller, db, paths) = ShareController(server, new FakeExport());
        var progress = new List<double>();
        var files = await controller.EmailAttachments(id, new HashSet<EmailAttachment> { EmailAttachment.Shiyin, EmailAttachment.Pdf, EmailAttachment.Docx },
            progress: new Progress<double>(v => { lock (progress) progress.Add(v); }));
        Assert.Equal([AppController.SuggestedFilename(ExportItem.Notes, "pdf", meeting), AppController.SuggestedFilename(ExportItem.Notes, "docx", meeting),
                      AppController.SuggestedFilename(ExportItem.Package, "shiyin", meeting)], files.Select(Path.GetFileName));
        Assert.All(files, f => Assert.StartsWith(Path.Combine(paths.Tmp, "email-"), f));
        Assert.Equal(["%PDF fake", "PK fake docx"], files.Take(2).Select(File.ReadAllText));
        using (var package = System.IO.Compression.ZipFile.OpenRead(files[2]))
            Assert.Contains(package.Entries, e => e.FullName == "transcript.json");
        // PrepareEmail：做好回傳大小；沒有勾的不做
        var prepared = await controller.PrepareEmail(id, new HashSet<EmailAttachment> { EmailAttachment.Pdf });
        Assert.NotNull(prepared);
        Assert.Equal(new FileInfo(prepared!.Value.Files[0]).Length, prepared.Value.Bytes);
        Assert.Null(await controller.PrepareEmail(id, new HashSet<EmailAttachment>()));
        Assert.False(controller.ShareBusy);
    }

    static readonly JsonObject SharingOn = new() { ["enabled"] = true, ["publicLinks"] = true, ["maxDays"] = 30, ["maxBytes"] = 2147483648 };

    /// <summary>分享、續傳、名單（公司以外的放回欄位）、連結、期限、更新內容、停止分享（R125.2～R125.4）</summary>
    [Fact]
    public async Task ShareUploadsAndManagesTheShare()
    {
        fake.Sharing = (JsonObject)SharingOn.DeepClone();
        var server = await SignedIn();
        Assert.Equal(new EnterpriseShares.Sharing(true, true, 30, 2147483648), server.Account?.Sharing);
        var (controller, db, paths) = ShareController(server);
        var errors = new List<string>();
        controller.Error += e => { lock (errors) errors.Add(e); };
        var id = ShareableMeeting(db, paths);
        Assert.NotNull(controller.Sharing);
        fake.ConflictOnce = true;   // 第一塊 409：從伺服器說的位置接著傳
        var back = await controller.ShareMeeting(id, ["bob@example.com", "x@outside.org"], "company", 7, new EnterpriseShares.Contents(Audio: false, UserNotes: false));
        // 名單有公司以外的：分享和連結留著，信箱放回欄位
        Assert.Equal(["bob@example.com", "x@outside.org"], back);
        Assert.Contains(errors, e => e.Contains("不能分享給公司以外的信箱：x@outside.org"));
        var shareId = controller.ShareId(id);
        Assert.NotNull(shareId);
        var share = fake.Shares[shareId!];
        Assert.Equal("ready", share.Status);
        // 不帶錄音、筆記：封包裡沒有錄音，筆記是空的
        using (var zip = new ZipArchive(new MemoryStream(share.Package)))
        {
            Assert.DoesNotContain(zip.Entries, e => e.Name.StartsWith("audio.", StringComparison.Ordinal));
            using var reader = new StreamReader(zip.GetEntry("meeting.json")!.Open());
            Assert.Equal("", JsonNode.Parse(reader.ReadToEnd())!["userNotes"]!.GetValue<string>());
        }
        Assert.False(share.Contents!["audio"]!.GetValue<bool>());
        var detail = controller.ShareDetail(id)!;
        Assert.Equal(("company", 0), (detail.Link?.Access, detail.Recipients.Count));
        Assert.Equal(["bob@example.com", "x@outside.org"], await controller.AddShareRecipients(id, ["bob@example.com", "x@outside.org"]));
        Assert.Empty(await controller.AddShareRecipients(id, ["bob@example.com"]));
        Assert.Equal(["bob@example.com"], controller.ShareDetail(id)!.Recipients.Select(r => r.Email));
        Assert.Equal("Bob", controller.ShareDetail(id)!.Recipients[0].Name);
        await controller.SetShareExpiry(id, 30);
        Assert.Equal("2026-12-30T00:00:00Z", controller.ShareDetail(id)!.ExpiresAt);
        // 更新內容：版本 2，帶的內容照原本的
        db.UpdateUserNotes(id, "改過的筆記");
        await controller.UpdateShareContents(id);
        Assert.Equal(2, controller.ShareDetail(id)!.Version);
        Assert.False(controller.ShareDetail(id)!.Contents.Audio);
        await controller.RemoveShareRecipient(id, "bob@example.com");
        Assert.Empty(controller.ShareDetail(id)!.Recipients);
        await controller.SetShareLink(id, null);
        Assert.Null(controller.ShareDetail(id)!.Link);
        await controller.StopSharing(id);
        Assert.Empty(fake.Shares);
        Assert.Null(controller.ShareId(id));
        Assert.Null(controller.ShareDetail(id));
        Assert.Equal(2, errors.Count);
    }

    /// <summary>上傳到一半取消：伺服器上建到一半的分享刪掉、不記進 meeting_shares</summary>
    [Fact]
    public async Task CancelledShareIsDeletedOnTheServer()
    {
        fake.Sharing = (JsonObject)SharingOn.DeepClone();
        var server = await SignedIn();
        var (controller, db, paths) = ShareController(server);
        var id = ShareableMeeting(db, paths);
        fake.PatchDelayMs = 800;
        var task = controller.ShareMeeting(id, ["bob@example.com"], null, null, new EnterpriseShares.Contents());
        await Eventually(() => fake.Shares.Count > 0, 5);
        Assert.Single(fake.Shares);
        Assert.True(controller.ShareBusy);
        controller.CancelShare();
        Assert.Equal(["bob@example.com"], await task);
        await Eventually(() => fake.Shares.Count == 0, 5);
        Assert.Empty(fake.Shares);
        Assert.Null(controller.ShareId(id));
        Assert.False(controller.ShareBusy);
        Assert.Null(controller.ShareProgress);
    }

    /// <summary>分享過、伺服器連不上（R160.25）：記成「讀不到」，不是還沒分享；讀到了、停止了就拿掉</summary>
    [Fact]
    public async Task UnreadableShareIsNotTreatedAsNew()
    {
        fake.Sharing = (JsonObject)SharingOn.DeepClone();
        var server = await SignedIn();
        var (controller, db, paths) = ShareController(server);
        var id = ShareableMeeting(db, paths);
        Assert.False(controller.ShareUnread(id));
        fake.DetailBody = "壞掉的回應";
        Assert.Empty(await controller.ShareMeeting(id, ["bob@example.com"], null, 7, new EnterpriseShares.Contents()));
        Assert.Null(controller.ShareDetail(id));
        Assert.True(controller.ShareUnread(id));
        var first = Assert.IsType<string>(controller.ShareId(id));
        // 讀不到時不能再分享一份：原本那份會看不到、停不掉
        Assert.Equal(["amy@example.com"], await controller.ShareMeeting(id, ["amy@example.com"], null, 7, new EnterpriseShares.Contents()));
        Assert.Equal(first, controller.ShareId(id));
        Assert.Single(fake.Shares);
        fake.DetailBody = null;
        await controller.LoadShareDetail(id);
        Assert.False(controller.ShareUnread(id));
        Assert.Equal("bob@example.com", Assert.Single(controller.ShareDetail(id)!.Recipients).Email);
        // 還在讀的時候停止分享了：讀失敗回來不能又記成「分享過、讀不到」
        fake.DetailBody = "壞掉的回應";
        fake.DetailDelayMs = 400;
        var reading = controller.LoadShareDetail(id);
        await controller.StopSharing(id);
        await reading;
        Assert.False(controller.ShareUnread(id));
        Assert.Null(controller.ShareId(id));
    }

    /// <summary>檔案傳完、正在加名單時關掉（R160.24）：一樣是不分享了，伺服器上的刪掉、不跳錯誤、不記進 meeting_shares</summary>
    [Fact]
    public async Task CancellingWhileAddingRecipientsStopsTheShare()
    {
        fake.Sharing = (JsonObject)SharingOn.DeepClone();
        var server = await SignedIn();
        var (controller, db, paths) = ShareController(server);
        var id = ShareableMeeting(db, paths);
        var messages = new List<string>();
        controller.Error += messages.Add;
        controller.Notice += messages.Add;
        fake.RecipientsDelayMs = 600;
        var task = controller.ShareMeeting(id, ["bob@example.com"], "company", null, new EnterpriseShares.Contents());
        await Eventually(() => fake.Requests.Any(r => r.EndsWith("/recipients", StringComparison.Ordinal)), 5);
        controller.CancelShare();
        Assert.Equal(["bob@example.com"], await task);
        Assert.Empty(fake.Shares);
        Assert.Null(controller.ShareId(id));
        Assert.Null(controller.ShareDetail(id));
        Assert.False(controller.ShareBusy);
        Assert.Empty(messages);
        Assert.DoesNotContain(fake.Requests, r => r.EndsWith("/link", StringComparison.Ordinal));
    }

    /// <summary>
    /// 登入、登出、換帳號（M§99.4）：「與我分享」馬上跟著換，不等 15 分鐘、不送通知。Enterprise.Changed 很常來（用量、logo、登入過期），
    /// 帳號沒變不打伺服器，過期也不會一直轉
    /// </summary>
    [Fact]
    public async Task SharedListFollowsTheAccount()
    {
        fake.Sharing = (JsonObject)SharingOn.DeepClone();
        var server = await SignedIn();
        var (controller, db, paths) = ShareController(server);
        var id = ShareableMeeting(db, paths);
        await controller.ShareMeeting(id, [], null, 7, new EnterpriseShares.Contents());
        var share = fake.Shares[controller.ShareId(id)!];
        share.Recipients.Add("amy@example.com");
        server.Changed += controller.SharedAccountChanged;   // 同 AppHost
        var changes = 0;
        server.Changed += () => changes++;
        List<string> arrived = [], gone = [];
        controller.SharedMeetingArrived += item => arrived.Add(item.Id);
        controller.SharedItemGone += gone.Add;
        int Asked()
        {
            lock (fake.Requests) return fake.Requests.Count(r => r == "GET /api/v1/shared-with-me");
        }

        // 打開時就登入著的不是「剛登入」；之後帳號沒變的通知也不打伺服器
        controller.SharedAccountChanged();
        Assert.Equal(0, Asked());
        await controller.RefreshSharedWithMe(notify: false);
        Assert.Single(controller.SharedWithMe);
        controller.SharedAccountChanged();
        Assert.Equal(1, Asked());

        // 登出：馬上拿掉，正在看的那一場收起來，不再問伺服器
        await server.SignOut();
        Assert.Empty(controller.SharedWithMe);
        Assert.Equal([share.Id], gone);
        Assert.Equal(1, Asked());

        // 登入：馬上拿到；以前就分享的不跳「王小明分享了…」
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        await Eventually(() => controller.SharedWithMe.Count == 1);
        Assert.Empty(arrived);

        // 登入過期：查的時候才發現，拿掉清單就停，不會過期 → 再查 → 再過期一直轉
        server.InvalidateAccess();
        fake.RejectRefresh = true;
        (changes, var before) = (0, Asked());
        await controller.RefreshSharedWithMe();
        Assert.False(server.IsSignedIn);
        Assert.Empty(controller.SharedWithMe);
        Assert.Equal((1, before), (changes, Asked()));

        // 換到另一台的帳號、這次剛好查不到：不能留著原本那個帳號的
        fake.RejectRefresh = false;
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        await Eventually(() => controller.SharedWithMe.Count == 1);
        gone.Clear();
        using var other = new FakeEnterprise { Sharing = (JsonObject)SharingOn.DeepClone(), SharingOff = true };
        await server.DebugDevSignIn(other.Server.Url, "amy@example.com");
        Assert.Empty(controller.SharedWithMe);
        Assert.Equal([share.Id], gone);
    }

    /// <summary>「更新內容」按了就關掉對話框：記得傳的是哪一場，打開別場的分享才不會畫它的進度、「取消」取消到它（M§99.4）</summary>
    [Fact]
    public async Task BusyShareKnowsWhichMeeting()
    {
        fake.Sharing = (JsonObject)SharingOn.DeepClone();
        var server = await SignedIn();
        var (controller, db, paths) = ShareController(server);
        var first = ShareableMeeting(db, paths);
        var second = ShareableMeeting(db, paths);
        Assert.Null(controller.ShareBusyMeeting);
        fake.PatchDelayMs = 400;
        var task = controller.ShareMeeting(first, [], null, 7, new EnterpriseShares.Contents());
        Assert.Equal((true, (long?)first), (controller.ShareBusy, controller.ShareBusyMeeting));
        // 同時只傳一場：第二場不會送出去，也不會蓋掉記住的那一場
        await controller.ShareMeeting(second, [], null, 7, new EnterpriseShares.Contents());
        Assert.Null(controller.ShareId(second));
        Assert.Equal(first, controller.ShareBusyMeeting);
        await task;
        Assert.NotNull(controller.ShareId(first));
        Assert.Equal((false, (long?)null), (controller.ShareBusy, controller.ShareBusyMeeting));
    }

    /// <summary>與我分享（R125.5）：新的才通知、匯入成自己的一份、記下是誰分享的、回報伺服器；從清單移除</summary>
    [Fact]
    public async Task SharedWithMeImportsAndHides()
    {
        fake.Sharing = (JsonObject)SharingOn.DeepClone();
        var server = await SignedIn();
        var (controller, db, paths) = ShareController(server);
        var id = ShareableMeeting(db, paths);
        await controller.ShareMeeting(id, [], null, 7, new EnterpriseShares.Contents());
        var share = fake.Shares[controller.ShareId(id)!];
        share.Recipients.Add("amy@example.com");
        var arrived = new List<string>();
        controller.SharedMeetingArrived += item => arrived.Add(item.Id);
        await controller.RefreshSharedWithMe();
        await controller.RefreshSharedWithMe();
        Assert.Equal([share.Id], arrived);
        var item = Assert.Single(controller.SharedWithMe);
        Assert.Equal(("Bob", "週會", true), (item.From.Display, item.Title, item.IsNew));
        long? revealed = null;
        controller.Reveal += m => revealed = m;
        await controller.ImportShared(item, null);
        Assert.NotNull(revealed);
        var imported = db.Meeting(revealed!.Value)!;
        Assert.Equal(("Bob", "package"), (imported.SharedFrom, imported.Source));
        Assert.Equal(["大家好"], db.Segments(revealed.Value).Select(s => s.Text));
        Assert.True(paths.HasAudio(imported));
        Assert.Equal(1, share.Imported["amy@example.com"]);
        Assert.False(Assert.Single(controller.SharedWithMe).IsNew);
        Assert.Empty(Directory.GetFiles(paths.Tmp, "shared-*"));
        // 錄音還在雲端（本機只留最近的錄音、別台剪過還沒下載好）：先不更新，不然分享裡的錄音會不見
        var problems = new List<string>();
        controller.Error += problems.Add;
        db.AddToCloud(id, "cloud");
        db.MarkCloudSynced(id, "cloud", "c1", 1, "sha", AppDatabase.CloudAudioOffloaded);
        await controller.UpdateShareContents(id);
        Assert.Equal([LocalAudio.NeedsSignIn], problems);
        Assert.Equal(1, controller.ShareDetail(id)!.Version);
        db.MarkCloudSynced(id, "cloud", "c1", 1, "sha", "1:2");
        // 分享者更新過：再通知一次
        await controller.UpdateShareContents(id);
        Assert.Equal((1, 2), (problems.Count, controller.ShareDetail(id)!.Version));
        await controller.RefreshSharedWithMe();
        Assert.Equal([share.Id, share.Id], arrived);
        Assert.True(Assert.Single(controller.SharedWithMe).IsNew);
        // 再匯入（M§99.4）：另存一份 → 兩場都在；取代 → 之前的兩場移到垃圾桶（新的成功後才動），只剩新的
        var first = revealed.Value;
        Assert.Equal([first], controller.PreviousImports(share.Id));
        await controller.ImportShared(Assert.Single(controller.SharedWithMe), null);
        var copy = revealed!.Value;
        Assert.NotEqual(first, copy);
        Assert.Equal([first, copy], controller.PreviousImports(share.Id));
        await controller.ImportShared(Assert.Single(controller.SharedWithMe), null, controller.PreviousImports(share.Id));
        var latest = revealed!.Value;
        Assert.Equal([latest], controller.PreviousImports(share.Id));
        Assert.All(new[] { first, copy }, m => Assert.NotNull(db.Meeting(m)!.DeletedAt));
        Assert.Equal((share.Id, "Bob"), (db.Meeting(latest)!.SharedId, db.Meeting(latest)!.SharedFrom));
        var gone = new List<string>();
        controller.SharedItemGone += g => gone.Add(g);
        await controller.HideShared(share.Id);
        Assert.Empty(controller.SharedWithMe);
        Assert.Contains(share.Id, gone);
    }

    /// <summary>公開的連結（R125.6）：沒登入也拿得到摘要、下載得了（Range 一段一段）；只有公司的連結沒登入時說明要先登入</summary>
    [Fact]
    public async Task ShareLinkWorksWithoutSigningIn()
    {
        fake.Sharing = (JsonObject)SharingOn.DeepClone();
        var server = await SignedIn();
        var (controller, db, paths) = ShareController(server);
        var id = ShareableMeeting(db, paths);
        await controller.ShareMeeting(id, [], "public", 7, new EnterpriseShares.Contents());
        var share = fake.Shares[controller.ShareId(id)!];
        var link = EnterpriseShares.ParseShareLink($"shiyin://share?server={Uri.EscapeDataString(fake.Server.Url)}&id={share.Id.ToUpperInvariant()}&t={share.LinkToken}", allowLocalHttp: true)!;
        Assert.Equal(share.Id, link.Id);
        var otherSettings = AppSettings.InMemory();
        var stranger = new EnterpriseServer(otherSettings, http, new MemorySecrets(), "5.1.0", "別台") { AllowLocalHttp = true };
        var api = new EnterpriseShares(stranger);
        var summary = await api.GetSummary(link);
        Assert.Equal(("Bob", "週會", share.Package.Length), (summary.From.Display, summary.Meeting?.Title, (int)summary.Bytes));
        var file = Path.Combine(home.Path, "下載.shiyin");
        var progress = new List<double>();
        Assert.Equal(1, await api.Download(link, file, summary.Bytes, summary.Version, progress.Add));
        Assert.Equal(share.Package, File.ReadAllBytes(file));
        Assert.Equal(1, progress[^1]);
        // 下載到一半時分享者更新了（M§99.4）：伺服器送的版本不同，前面那段不能接，從頭下載新的那版
        var stale = Path.Combine(home.Path, "一半.shiyin");
        File.WriteAllBytes(stale, share.Package[..(share.Package.Length / 2)]);
        var (oldPackage, oldVersion) = (share.Package, share.Version);
        share.Package = [.. share.Package.Reverse()];
        share.Version = 2;
        Assert.Equal(2, await api.Download(link, stale, oldPackage.Length, 1, _ => { }));
        Assert.Equal(share.Package, File.ReadAllBytes(stale));
        (share.Package, share.Version) = (oldPackage, oldVersion);
        await api.Imported(link, 1);
        Assert.Equal(1, share.Imported["amy@example.com"]);
        // 只有公司裡的人打得開：沒登入的回 401，說明要先登入哪一台
        await controller.SetShareLink(id, "company");
        var strangerController = ShareController(stranger).Controller;
        var e = await Assert.ThrowsAsync<EnterpriseException>(() => strangerController.ShareSummary(link));
        Assert.Contains("要先在「設定 → 帳號」登入", e.Message);
        Assert.Contains("127.0.0.1", e.Message);
    }

    /// <summary>貼上網址匯入（R135）：網頁的代碼問 share-links 換到 id 和摘要；公司的連結沒登入時說要登入哪一台；舊的伺服器、亂打的代碼說原因</summary>
    [Fact]
    public async Task PastedWebLinkResolves()
    {
        fake.Sharing = (JsonObject)SharingOn.DeepClone();
        var server = await SignedIn();
        var (controller, db, paths) = ShareController(server);
        var id = ShareableMeeting(db, paths);
        await controller.ShareMeeting(id, [], "public", 7, new EnterpriseShares.Contents());
        var share = fake.Shares[controller.ShareId(id)!];
        var pasted = EnterpriseShares.ParsePastedLink($"王小明分享了週會：{fake.Server.Url}/s/{share.LinkToken}。", allowLocalHttp: true)!;
        Assert.Equal((null, share.LinkToken), (pasted.Share, pasted.Token));
        Assert.Null(EnterpriseShares.ParsePastedLink($"{fake.Server.Url}/s/{share.LinkToken}"));   // 正式版不接受 http
        var stranger = new EnterpriseServer(AppSettings.InMemory(), http, new MemorySecrets(), "5.1.0", "別台") { AllowLocalHttp = true };
        var strangerController = ShareController(stranger).Controller;
        // 公開的連結不用登入：拿到 id、帶著代碼（下載、回報匯入用 ?t=）
        var (link, summary) = await strangerController.ResolvePastedLink(pasted);
        Assert.Equal((share.Id, share.LinkToken, "週會"), (link.Id, link.Token, summary.Title));
        // 通知信的網址：已經知道 id，登入的人直接拿摘要
        var mail = EnterpriseShares.ParsePastedLink($"{fake.Server.Url}/shares/{share.Id.ToUpperInvariant()}", allowLocalHttp: true)!;
        Assert.Equal((share.Id, (string?)null), (mail.Share!.Id, mail.Share.Token));
        // 公司內的連結：沒登入說要登入哪一台，登入了照樣拿得到
        await controller.SetShareLink(id, "company");
        var e = await Assert.ThrowsAsync<EnterpriseException>(() => strangerController.ResolvePastedLink(pasted));
        Assert.Equal(EnterpriseFailure.LoginExpired, e.Kind);
        Assert.Contains("要先在「設定 → 帳號」登入 127.0.0.1", e.Message);
        Assert.Equal(share.Id, (await controller.ResolvePastedLink(pasted)).Link.Id);
        // 亂打的代碼：伺服器的訊息；舊的伺服器（沒有這個端點）：說還不支援
        var wrong = EnterpriseShares.ParsePastedLink($"{fake.Server.Url}/s/AAAAAAAAAAAAAAAAAAAAAA", allowLocalHttp: true)!;
        Assert.Equal("找不到這個分享", (await Assert.ThrowsAsync<EnterpriseException>(() => controller.ResolvePastedLink(wrong))).Message);
        fake.NoShareLinks = true;
        var old = await Assert.ThrowsAsync<EnterpriseException>(() => controller.ResolvePastedLink(pasted));
        Assert.Equal("unsupported", old.ServerKind);
    }

    /// <summary>
    /// 密碼連結（R137.1、M§109.5）：建立時帶密碼；沒登入的人從網址匯入要密碼（password_required）、猜錯（wrong_password）都不是登入失效；
    /// 對的密碼查得到、下載和回報匯入也帶同一個密碼；改密碼後網址不變、舊的不能用
    /// </summary>
    [Fact]
    public async Task PasswordLinkNeedsThePassword()
    {
        fake.Sharing = new JsonObject { ["enabled"] = true, ["publicLinks"] = false, ["linkAccess"] = new JsonArray("company", "password"), ["viewOnly"] = true };
        var server = await SignedIn();
        Assert.Equal(["company", "password"], server.Account!.Sharing!.AllowedAccess);
        var (controller, db, paths) = ShareController(server);
        var notices = new List<string>();
        controller.Notice += n => notices.Add(n);
        var id = ShareableMeeting(db, paths);
        await controller.ShareMeeting(id, [], "password", 7, new EnterpriseShares.Contents(), password: "暗號1234");
        var share = fake.Shares[controller.ShareId(id)!];
        Assert.Equal(("password", "暗號1234"), (share.LinkAccess, share.Password));
        Assert.Equal("password", controller.ShareDetail(id)!.Link!.Access);
        Assert.False(fake.LastCreateBody!.ContainsKey("viewOnly"));   // 不是只能看：不帶這個欄位（舊的伺服器不認得）
        var url = controller.ShareDetail(id)!.Link!.Url;
        var stranger = new EnterpriseServer(AppSettings.InMemory(), http, new MemorySecrets(), "5.1.0", "別台") { AllowLocalHttp = true };
        var strangerController = ShareController(stranger).Controller;
        var pasted = EnterpriseShares.ParsePastedLink(url, allowLocalHttp: true)!;
        var required = await Assert.ThrowsAsync<EnterpriseException>(() => strangerController.ResolvePastedLink(pasted));
        Assert.Equal(("password_required", false), (required.ServerKind, required.ExpiresLogin));
        Assert.True(AppController.NeedsPassword(required));
        var wrong = await Assert.ThrowsAsync<EnterpriseException>(() => strangerController.ResolvePastedLink(pasted, "猜錯了"));
        Assert.Equal("wrong_password", wrong.ServerKind);
        var (link, summary) = await strangerController.ResolvePastedLink(pasted, "暗號1234");
        Assert.Equal((share.Id, "暗號1234", "週會"), (link.Id, link.Password, summary.Title));
        // 下載、回報匯入都帶密碼
        fake.SharePasswords.Clear();
        var api = new EnterpriseShares(stranger);
        var file = Path.Combine(home.Path, "密碼.shiyin");
        await api.Download(link, file, summary.Bytes, summary.Version, _ => { });
        await api.Imported(link, 1);
        Assert.Equal(share.Package, File.ReadAllBytes(file));
        Assert.NotEmpty(fake.SharePasswords);
        Assert.All(fake.SharePasswords, p => Assert.Equal("暗號1234", p));
        Assert.Equal(1, share.Imported["amy@example.com"]);
        // 改密碼：網址不變，舊的不對、新的可以
        await controller.SetShareLink(id, "password", "新的密碼");
        Assert.Contains("已設定連結的密碼", notices);
        Assert.Equal(url, controller.ShareDetail(id)!.Link!.Url);
        Assert.Equal("wrong_password", (await Assert.ThrowsAsync<EnterpriseException>(() => strangerController.ResolvePastedLink(pasted, "暗號1234"))).ServerKind);
        Assert.Equal(share.Id, (await strangerController.ResolvePastedLink(pasted, "新的密碼")).Link.Id);
        // 換成公司裡登入的人：伺服器刪掉密碼
        await controller.SetShareLink(id, "company");
        Assert.Null(share.Password);
        Assert.True(server.IsSignedIn);
        // 「在網頁上看」的網址：連結是 /s/<代碼>，名單上的人是 /shares/<id>
        Assert.Equal($"{fake.Server.Url}/s/{share.LinkToken}", link.WebUrl.ToString());
        Assert.Equal($"{fake.Server.Url}/shares/{share.Id}", new EnterpriseShares.ShareLink(server.SavedUrl!, share.Id, null).WebUrl.ToString());
        Assert.True(EnterpriseShares.ValidPassword("1234") && !EnterpriseShares.ValidPassword("123") && !EnterpriseShares.ValidPassword(new string('a', 65)));
        var generated = EnterpriseShares.GeneratePassword();
        Assert.Equal(8, generated.Length);
        Assert.DoesNotContain(generated, c => c is '0' or 'o' or '1' or 'l' or 'i');
    }

    /// <summary>只能看（R137.2、M§109.5）：建分享時帶 viewOnly、分享後可以打開或關掉；收到的人的摘要、與我分享標成只能看，不能下載、不能匯入</summary>
    [Fact]
    public async Task ViewOnlyShareCannotBeImported()
    {
        fake.Sharing = new JsonObject { ["enabled"] = true, ["publicLinks"] = true, ["viewOnly"] = true };
        var server = await SignedIn();
        Assert.True(server.Account!.Sharing!.SupportsViewOnly);
        Assert.Equal(["company", "public"], server.Account.Sharing.AllowedAccess);
        var (controller, db, paths) = ShareController(server);
        var id = ShareableMeeting(db, paths);
        await controller.ShareMeeting(id, [], "public", 7, new EnterpriseShares.Contents(), viewOnly: true);
        var share = fake.Shares[controller.ShareId(id)!];
        Assert.True(fake.LastCreateBody!["viewOnly"]!.GetValue<bool>());
        Assert.True(controller.ShareDetail(id)!.ViewOnly);
        await controller.SetShareViewOnly(id, false);
        Assert.False(share.ViewOnly);
        Assert.False(controller.ShareDetail(id)!.ViewOnly);
        await controller.SetShareViewOnly(id, true);
        Assert.True(controller.ShareDetail(id)!.ViewOnly);
        Assert.Equal("2026-12-07T00:00:00Z", controller.ShareDetail(id)!.ExpiresAt);   // 只改只能看，期限不動
        // 沒登入的人：摘要標成只能看，下載被擋
        var stranger = new EnterpriseServer(AppSettings.InMemory(), http, new MemorySecrets(), "5.1.0", "別台") { AllowLocalHttp = true };
        var pasted = EnterpriseShares.ParsePastedLink($"{fake.Server.Url}/s/{share.LinkToken}", allowLocalHttp: true)!;
        var (link, summary) = await ShareController(stranger).Controller.ResolvePastedLink(pasted);
        Assert.True(summary.ViewOnly);
        var blocked = await Assert.ThrowsAsync<EnterpriseException>(() => new EnterpriseShares(stranger).Download(link, Path.Combine(home.Path, "x.shiyin"), summary.Bytes, 1, _ => { }));
        Assert.Equal("view_only", blocked.ServerKind);
        // 與我分享：標成只能看，「匯入」不會匯入
        share.Recipients.Add("amy@example.com");
        await controller.RefreshSharedWithMe();
        var item = Assert.Single(controller.SharedWithMe);
        Assert.True(item.ViewOnly);
        var before = db.MeetingRows().Count;
        await controller.ImportShared(item, null);
        Assert.Equal(before, db.MeetingRows().Count);
        Assert.Empty(share.Imported);
    }

    /// <summary>公司關掉分享（403）不是登入失效；不合理的回應是錯誤，不會當掉；員工名單的查詢字有編碼</summary>
    [Fact]
    public async Task SharingErrorsDoNotSignOut()
    {
        fake.Sharing = (JsonObject)SharingOn.DeepClone();
        var server = await SignedIn();
        var api = new EnterpriseShares(server);
        var people = await api.People("a&b+c=d#?");
        Assert.Equal("a&b+c=d#?", fake.LastPeopleQuery);
        Assert.Equal(["bob@example.com"], people.Select(p => p.Email));
        fake.SharingOff = true;
        var off = await Assert.ThrowsAsync<EnterpriseException>(() => api.SharedWithMe());
        Assert.Equal((EnterpriseFailure.Forbidden, "公司沒有開放分享會議"), (off.Kind, off.Message));
        Assert.True(server.IsSignedIn);
        Assert.Null(server.ExpiredMessage);
        Assert.True(secrets.Values.ContainsKey(EnterpriseServer.CredentialAccount));
        var (controller, _, _) = ShareController(server);
        await controller.RefreshSharedWithMe();
        Assert.True(server.IsSignedIn);
        fake.SharingOff = false;
        // 不合理的回應：建分享回的 id 不是 32 個十六進位字、詳情少了 status
        fake.CreateId = "not-an-id";
        var bad = await Assert.ThrowsAsync<EnterpriseException>(() => api.Create(EnterpriseShares.CreateBody(new("t", "2026-11-27", null, "zh"), new(), 1, new string('a', 64), null)));
        Assert.Equal("bad_response", bad.ServerKind);
        fake.CreateId = null;
        var created = await api.Create(EnterpriseShares.CreateBody(new("t", "2026-11-27", null, "zh"), new(), 1, new string('a', 64), null));
        fake.DetailBody = """{"id":"x","status":"gone"}""";
        Assert.Equal("bad_response", (await Assert.ThrowsAsync<EnterpriseException>(() => api.GetDetail(created))).ServerKind);
        fake.DetailBody = "不是 JSON";
        Assert.Equal("bad_response", (await Assert.ThrowsAsync<EnterpriseException>(() => api.GetDetail(created))).ServerKind);
        // 沒有開分享的伺服器：帳號沒有 sharing，分享對話框只有「用檔案分享…」
        fake.Sharing = new JsonObject { ["enabled"] = false };
        await server.RefreshInfo();
        Assert.Null(server.Account?.Sharing);
        Assert.Null(controller.Sharing);
        Assert.Equal(["x@example.com"], await controller.ShareMeeting(1, ["x@example.com"], null, null, new EnterpriseShares.Contents()));
    }
}
