using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 共用資料夾（R151、M§126、design-windows §11.75，同 Mac 的 SharedFoldersTests）：GET shared 的解析、403 的種類、套用到本機的資料夾、
/// 自己的資料夾清單、上傳帶的 sharedFolder。兩個人接假伺服器整個走一次的在 EnterpriseTests.SharedFolders
/// </summary>
public sealed class SharedFoldersTests : IDisposable
{
    const string Account = "http://127.0.0.1:8787 amy@example.com";
    const string ICloud = "icloud _abc";

    readonly TempHome home = new();
    readonly AppDatabase db;

    public SharedFoldersTests()
    {
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        db = new AppDatabase(paths.Database, paths.Backups);
    }

    public void Dispose()
    {
        db.Dispose();
        home.Dispose();
    }

    static AppDatabase.SharedFolderState State(string id, string name, bool owner = false, int others = 0, string? fallback = null) =>
        new(id, name, owner, others, fallback ?? $"{name}（王小明）");

    Folder? FolderOf(string cloudId) => db.Folders().FirstOrDefault(f => f.CloudId == cloudId);

    long Meeting(string title = "週會") => db.InsertMeeting(new Meeting { Title = title, TitleLocked = true, MeetingDate = "2026-12-01" }, null).Id!.Value;

    // MARK: API

    /// <summary>GET shared 的格式（M§126.1）：role、owner、members、meetings、webUrl；壞掉的一筆略過</summary>
    [Fact]
    public void ParseList()
    {
        var json = JsonNode.Parse("""
            {"folders": [
              {"id": "A1B2C3D4-0000-0000-0000-000000000001", "name": "專案週會", "role": "member",
               "owner": {"email": "amy@example.com", "name": "Amy"}, "members": [{"email": "bob@example.com", "name": "Bob"}, {"email": "cy@example.com"}],
               "meetings": {"mine": 1, "others": 12}, "webUrl": "/records/shared/a1b2c3d4-0000-0000-0000-000000000001"},
              {"id": "x", "name": "我的", "role": "owner", "owner": {"email": "bob@example.com", "name": "Bob"}, "members": [], "meetings": {"mine": 3, "others": 0}},
              {"name": "沒有 id"}
            ]}
            """);
        var list = SharedFolders.ParseList(json);
        Assert.Equal(2, list.Count);
        Assert.Equal("a1b2c3d4-0000-0000-0000-000000000001", list[0].Id);   // 小寫，同 cloud_id
        Assert.False(list[0].IsOwner);
        Assert.Equal("Amy", list[0].Owner.Display);
        Assert.Equal(["bob@example.com", "cy@example.com"], list[0].Members.Select(m => m.Email));
        Assert.Equal("cy@example.com", list[0].Members[1].Display);
        Assert.Equal((1, 12), (list[0].Mine, list[0].Others));
        Assert.True(list[1].IsOwner);
        Assert.Equal("/records/shared/x", list[1].WebPath);   // 沒給 webUrl 時照規格的位置
        Assert.Equal("https://shiyin.example.com/records/shared/a1b2c3d4-0000-0000-0000-000000000001",
            SharedFolders.WebUrl(new Uri("https://shiyin.example.com/"), list[0].WebPath).ToString());
    }

    /// <summary>400 unknown_member 帶 emails（伺服器實作時定下的，M§126.1）</summary>
    [Fact]
    public void UnknownMembers()
    {
        Assert.Equal(["x@example.com"], SharedFolders.UnknownEmails("""{"error": {"kind": "unknown_member", "message": "這些信箱不在公司的員工名單上", "emails": ["x@example.com"]}}"""));
        Assert.Empty(SharedFolders.UnknownEmails("""{"error": {"kind": "bad_request", "message": "x"}}"""));
        Assert.Empty(SharedFolders.UnknownEmails("不是 JSON"));
    }

    /// <summary>403 的 not_member、not_owner 不是登入失效（同 D221 的例外）；kind forbidden 照舊是</summary>
    [Fact]
    public void ForbiddenKinds()
    {
        static EnterpriseException Failure(int status, string kind) =>
            EnterpriseServer.Failure(status, new JsonObject { ["error"] = new JsonObject { ["kind"] = kind, ["message"] = "伺服器的訊息" } }.ToJsonString(), cloud: false);
        foreach (var kind in new[] { "not_member", "not_owner" })
        {
            var failure = Failure(403, kind);
            Assert.Equal((EnterpriseFailure.Server, kind, "伺服器的訊息"), (failure.Kind, failure.ServerKind, failure.Message));
            Assert.False(failure.ExpiresLogin);
            Assert.False(failure.IsSetupProblem);
        }
        Assert.True(Failure(403, "forbidden").ExpiresLogin);
        Assert.Equal("not_found", Failure(404, "not_found").ServerKind);
    }

    /// <summary>我加入的資料夾的名稱被用掉時的名稱：「專案（王小明）」；建立的人沒有名字時用信箱</summary>
    [Fact]
    public void FallbackName()
    {
        var remote = new SharedFolders.Remote("f1", "專案", false, new EnterpriseShares.Person("amy@example.com", "王小明"), [], 0, 0, "");
        Assert.Equal("專案（王小明）", SharedFolders.FallbackName(remote));
        Assert.Equal("專案（amy@example.com）", SharedFolders.FallbackName(remote with { Owner = new EnterpriseShares.Person("amy@example.com", null) }));
    }

    // MARK: 套用 GET shared

    /// <summary>加入、名稱、場數、role 互換、被移除、又被加回來（M§126.2）</summary>
    [Fact]
    public void ApplySharedFolders()
    {
        // 我加入的：建一個資料夾（shared = 2），不進自己的資料夾清單
        var changes = db.ApplySharedFolders([State("f1", "專案週會", others: 2)]);
        Assert.Equal(["專案週會"], changes.Joined);
        Assert.True(changes.Changed);
        var joined = FolderOf("f1")!;
        Assert.Equal((2, 2), (joined.Shared, joined.SharedOthers));
        Assert.True(joined.IsJoined);
        Assert.Empty(db.CloudFolders());
        Assert.True(db.FolderIsShared(joined.Id));

        // 一樣的清單再套用：沒有變
        Assert.True(db.ApplySharedFolders([State("f1", "專案週會", others: 2)]).IsEmpty);

        // 建立的人改名、同事又放了一場
        var meeting = Meeting();
        db.SetFolder([meeting], joined.Id);
        Assert.True(db.ApplySharedFolders([State("f1", "專案週會（新）", others: 3)]).Changed);
        joined = FolderOf("f1")!;
        Assert.Equal(("專案週會（新）", 3), (joined.Name, joined.SharedOthers));

        // 管理者改建立的人：我變成建立的人（2 → 1），進自己的資料夾清單；再換回來
        db.ApplySharedFolders([State("f1", "專案週會（新）", owner: true, others: 3)]);
        Assert.Equal(1, FolderOf("f1")!.Shared);
        Assert.Equal(["f1"], db.CloudFolders().Select(f => f.CloudId));
        db.ApplySharedFolders([State("f1", "專案週會（新）", others: 3)]);
        Assert.Equal(2, FolderOf("f1")!.Shared);

        // 被移除、停止共用：變回一般的資料夾，裡面自己的會議留著，通知一次
        changes = db.ApplySharedFolders([]);
        Assert.Equal(["專案週會（新）"], changes.Stopped);
        joined = FolderOf("f1")!;
        Assert.Equal((0, 0), (joined.Shared, joined.SharedOthers));
        Assert.Equal(joined.Id, db.Meeting(meeting)!.FolderId);
        Assert.Equal(["f1"], db.CloudFolders().Select(f => f.CloudId));   // 變成自己的資料夾，推上去
        Assert.True(db.ApplySharedFolders([]).IsEmpty);   // 只通知一次

        // 又被加回來：同一個資料夾（照雲端 id），不另外建；裡面已經同步過的會議在雲端紀錄這一邊帶 sharedFolder 再推一次
        db.MarkCloudSynced(meeting, Account, "m1", 3, null, null);
        db.MarkCloudSynced(meeting, ICloud, "m1", 1, null, null);
        changes = db.ApplySharedFolders([State("f1", "專案週會（新）", others: 3)], Account);
        Assert.Empty(changes.Joined);
        Assert.Single(db.Folders());
        Assert.Equal(2, FolderOf("f1")!.Shared);
        Assert.Equal(1, db.CloudMeetingOf(meeting, Account)!.Dirty);
        Assert.Equal(0, db.CloudMeetingOf(meeting, ICloud)!.Dirty);
        Assert.Equal("f1", db.SharedFolderCloudId(joined.Id));
        // 已經是共用的，下一輪不再標
        db.MarkCloudSynced(meeting, Account, "m1", 4, null, null);
        db.ApplySharedFolders([State("f1", "專案週會（新）", others: 3)], Account);
        Assert.Equal(0, db.CloudMeetingOf(meeting, Account)!.Dirty);
    }

    /// <summary>名稱被這台別的資料夾用掉：用「名稱（建立的人）」，不合併（共用資料夾不能被合併掉）</summary>
    [Fact]
    public void NameCollisionDoesNotMerge()
    {
        var mine = db.CreateFolder("週會");
        var meeting = Meeting();
        db.SetFolder([meeting], mine);
        db.ApplySharedFolders([State("f1", "週會"), State("f2", "週會", fallback: "週會（王小明）")]);
        Assert.Equal(["週會", "週會（王小明）", "週會（王小明） 2"], db.Folders().Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal(mine, db.Meeting(meeting)!.FolderId);
        // 自己的那個改掉了：下一輪換回伺服器的名稱
        db.RenameFolder(mine, "週會 2026");
        db.ApplySharedFolders([State("f1", "週會"), State("f2", "週會", fallback: "週會（王小明）")]);
        Assert.Equal("週會", FolderOf("f1")!.Name);

        // 雲端紀錄拉到自己的資料夾、同名的是我加入的：不併進共用的那個，各自一個
        var own = db.CreateOwnFolder("週會");
        Assert.NotEqual(FolderOf("f1")!.Id, own);
        Assert.Equal(0, db.FolderById(own)!.Shared);
        Assert.NotEqual("週會", FolderOf("f1")!.Name);
        // 一般的同名資料夾照舊（同 CreateFolder）
        Assert.Equal(own, db.CreateOwnFolder("週會"));
    }

    // MARK: 上傳

    /// <summary>
    /// 共用（我建立的）：裡面已經同步過的會議在雲端紀錄這一邊標成要上傳（帶 sharedFolder 重推），別的帳號不動；內容版本不換；
    /// 上傳帶的 sharedFolder 只有共用的資料夾才有
    /// </summary>
    [Fact]
    public void MarkFolderSharedRepushesMeetings()
    {
        var folder = db.CreateFolder("專案");
        var inside = Meeting("在資料夾裡");
        var outside = Meeting("不在");
        db.SetFolder([inside], folder);
        foreach (var id in new[] { inside, outside })
        {
            db.MarkCloudSynced(id, Account, Guid.NewGuid().ToString(), 1, null, null);
            db.MarkCloudSynced(id, ICloud, Guid.NewGuid().ToString(), 1, null, null);
        }
        Assert.Null(db.SharedFolderCloudId(folder));
        var versionBefore = db.CloudVersion(inside);

        var cloudId = db.MarkFolderShared(folder, Account);
        Assert.Equal(36, cloudId.Length);
        Assert.Equal(cloudId, db.SharedFolderCloudId(folder));
        Assert.Null(db.SharedFolderCloudId(null));
        Assert.Equal(1, db.CloudMeetingOf(inside, Account)!.Dirty);
        Assert.Equal(0, db.CloudMeetingOf(inside, ICloud)!.Dirty);
        Assert.Equal(0, db.CloudMeetingOf(outside, Account)!.Dirty);
        Assert.Equal(versionBefore, db.CloudVersion(inside));   // 內容沒變，伺服器不用再收檔
        Assert.Equal([cloudId], db.CloudFolders().Select(f => f.CloudId));   // 我建立的照樣在自己的清單

        // 停止共用：不再帶 sharedFolder（伺服器自己清掉，不用重推）；已經有雲端 id 的照用
        db.MarkFolderNotShared(folder);
        Assert.Null(db.SharedFolderCloudId(folder));
        Assert.Equal(cloudId, db.EnsureFolderCloudId(folder));
        // 改名直接改那一列（共用的改名送到伺服器之後），雲端 id 不變
        db.SetFolderName(folder, "專案（新）");
        Assert.Equal(("專案（新）", cloudId), (db.FolderById(folder)!.Name, db.FolderById(folder)!.CloudId));
    }
}
