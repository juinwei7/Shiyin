using System.IO.Compression;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Services.Mcp;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 子資料夾（R153、M§128、design-windows §11.76）：migration v29、層次的規則（三層、同一層不重名、移動、刪除連子孫、改名合併的限制、共用資料夾），
/// 看資料夾含子孫、依資料夾分組的路徑、自動加入照路徑排序、封包的 folderPath、MCP 的路徑、側欄的順序（M§128.5 的單元測試，同 Mac 的案例）
/// </summary>
public sealed class SubfolderTests : IDisposable
{
    readonly TempHome home = new();
    readonly AppDatabase db;

    public SubfolderTests()
    {
        db = new AppDatabase(Path.Combine(home.Path, "shiyin.sqlite"));
        db.SeedTemplates();
    }

    public void Dispose()
    {
        db.Dispose();
        home.Dispose();
    }

    long Meeting(string title, long? folder, string date = "2026-12-01")
    {
        var m = db.InsertMeeting(new Meeting { Title = title, MeetingDate = date, Source = "import", SourceFilename = "x.wav", FolderId = folder }, null);
        return m.Id!.Value;
    }

    /// <summary>產品 → 客戶 A → 2026-12，產品 → 客戶 B → 2026-12（不同層可以同名）</summary>
    (long Product, long A, long B, long A12, long B12) Tree()
    {
        var product = db.CreateFolder("產品");
        var a = db.CreateFolder("客戶 A", product);
        var b = db.CreateFolder("客戶 B", product);
        return (product, a, b, db.CreateFolder("2026-12", a), db.CreateFolder("2026-12", b));
    }

    // MARK: migration v29

    /// <summary>
    /// v29（M§128.1）：只跑到 v28 的資料庫有資料夾（id 有跳號）、會議、條件、雲端 id、共用；跑完 id 不變、會議和條件照舊、
    /// 新建的 id 比原本的都大（sqlite_sequence 跟著新表）、不同層可以同名、同一層不行（唯一索引）、上層刪掉時子孫跟著刪
    /// </summary>
    [Fact]
    public void MigrationV29KeepsFoldersAndAllowsSameNameInDifferentParents()
    {
        var path = Path.Combine(home.Path, "v28.sqlite");
        using (var old = new AppDatabase(path, null, null, migrateUntil: "v28"))
            old.Write(d =>
            {
                d.Execute("INSERT INTO folders (id, name, created_at, cloud_id, shared, shared_others) VALUES (2, '客戶', '2026-11-01T00:00:00Z', 'c-2', 0, 0)");
                d.Execute("INSERT INTO folders (id, name, created_at, cloud_id, shared, shared_others) VALUES (7, '共用的', '2026-11-02T00:00:00Z', 'c-7', 2, 3)");
                d.Execute("INSERT INTO folders (id, name, created_at) VALUES (9, '設計', '2026-11-03T00:00:00Z')");
                d.Execute("DELETE FROM folders WHERE id = 9");
                d.Execute("INSERT INTO meetings (title, folder_id, created_at, meeting_date, updated_at, source_filename, audio_file) VALUES ('週會', 2, '', '2026-11-01', '', '', '')");
                d.Execute("INSERT INTO folder_rules (folder_id, keywords, people, template_id, created_at) VALUES (2, '[\"客戶\"]', '[]', NULL, '')");
            });
        using var migrated = new AppDatabase(path);
        Assert.Equal([(2L, "客戶", "c-2", 0, (long?)null), (7L, "共用的", "c-7", 2, null)],
            migrated.Folders().Select(f => (f.Id, f.Name, f.CloudId, f.Shared, f.ParentId)));
        Assert.Equal(3, migrated.Folders().Single(f => f.Id == 7).SharedOthers);
        Assert.Equal(2L, migrated.Read(d => d.Scalar("SELECT folder_id FROM meetings WHERE title = '週會'")));
        Assert.Equal(["客戶"], migrated.FolderRules().Single(r => r.FolderId == 2).Keywords);
        // 下一號接著舊表的下一號：刪掉的最大號 9 不再用（側欄的鍵記 folderid:<id>，M§128.1）
        var child = migrated.CreateFolder("客戶", 2);
        Assert.Equal(10, child);
        Assert.Equal(2, migrated.Folders().Single(f => f.Id == child).ParentId);
        // 同一層不能重名：資料庫的唯一索引擋（第一層 parent_id 是 NULL 也算同一層）
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() =>
            migrated.Write(d => d.Execute("INSERT INTO folders (name, created_at) VALUES ('客戶', '')")));
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() =>
            migrated.Write(d => d.Execute("INSERT INTO folders (name, created_at, parent_id) VALUES ('客戶', '', 2)")));
        // 外鍵照舊：刪資料夾時會議移出、條件刪掉；子孫跟著刪（parent_id 的 ON DELETE CASCADE）
        migrated.Write(d => d.Execute("DELETE FROM folders WHERE id = 2"));
        Assert.Null(migrated.Read(d => d.Scalar("SELECT folder_id FROM meetings WHERE title = '週會'")));
        Assert.Empty(migrated.FolderRules());
        Assert.DoesNotContain(migrated.Folders(), f => f.Id == child);
        Assert.Empty(migrated.Read(d => d.Query("PRAGMA foreign_key_check")));
        Assert.Equal(1L, migrated.Read(d => d.Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'folders_sibling_name'")));
    }

    // MARK: 規則（M§128.2）

    /// <summary>建立：同一層同名就用那個、不同層可以同名；路徑、深度、高度、子孫；第三層、共用資料夾底下不能建（資料庫也擋）</summary>
    [Fact]
    public void CreateFoldersUpToThreeLevels()
    {
        var (product, a, b, a12, b12) = Tree();
        Assert.Equal(a, db.CreateFolder("客戶 A", product));
        Assert.NotEqual(a12, b12);
        Assert.NotEqual(product, db.CreateFolder("客戶 A"));   // 第一層的「客戶 A」是另一個
        Assert.Equal(["產品", "客戶 A", "2026-12"], db.FolderPath(a12));
        Assert.Equal("產品 / 客戶 B / 2026-12", db.FolderPathText(b12));
        Assert.Equal("", db.FolderPathText(null));
        Assert.Equal((1, 2, 3), (db.FolderDepth(product), db.FolderDepth(a), db.FolderDepth(a12)));
        Assert.Equal((3, 2, 1), (db.FolderHeight(product), db.FolderHeight(a), db.FolderHeight(a12)));
        Assert.Equal([a, a12, b, b12], db.FolderDescendants(product));
        Assert.Equal(3, AppDatabase.MaxFolderDepth);
        // 第三層底下不能建
        Assert.Equal(FolderProblem.TooDeep, Assert.Throws<FolderException>(() => db.CreateFolder("第四層", a12)).Problem);
        Assert.Equal(FolderProblem.TooDeep, db.LoadFolderTree().CreateProblem(a12));
        // 共用資料夾底下不能建
        var shared = db.CreateFolder("共用");
        db.MarkFolderShared(shared, null);
        Assert.Equal(FolderProblem.ParentShared, Assert.Throws<FolderException>(() => db.CreateFolder("子", shared)).Problem);
        Assert.Equal(FolderProblem.Missing, Assert.Throws<FolderException>(() => db.CreateFolder("子", 999)).Problem);
    }

    /// <summary>移動：可以的移過去（不改名、不改會議）；放進自己或子孫、超過三層、那一層有同名的、共用資料夾都擋（不合併）；回到第一層</summary>
    [Fact]
    public void MoveFoldersWithinTheRules()
    {
        var (product, a, b, a12, b12) = Tree();
        var meeting = Meeting("週會", a12);
        var tree = db.LoadFolderTree();
        Assert.Equal(FolderProblem.IntoItself, tree.MoveProblem(product, product));
        Assert.Equal(FolderProblem.IntoItself, tree.MoveProblem(product, a12));
        Assert.Equal(FolderProblem.IntoItself, Assert.Throws<FolderException>(() => db.MoveFolder(a, a12)).Problem);
        // 客戶 A（高度 2）放進客戶 B（第二層）：2 + 2 > 3
        Assert.Equal(FolderProblem.TooDeep, Assert.Throws<FolderException>(() => db.MoveFolder(a, b)).Problem);
        // a 的 2026-12 放進客戶 B：那一層已經有 2026-12，不合併
        Assert.Equal(FolderProblem.NameTaken, Assert.Throws<FolderException>(() => db.MoveFolder(a12, b)).Problem);
        // 原本就在那裡：不做事、不算錯
        Assert.Null(tree.MoveProblem(a12, a));
        db.MoveFolder(a12, a);
        // 回到第一層：名字、會議、子孫都跟著
        db.MoveFolder(a, null);
        Assert.Equal(["客戶 A", "2026-12"], db.FolderPath(a12));
        Assert.Equal(a12, db.Meeting(meeting)!.FolderId);
        // 第一層的 2026-12 放進客戶 B 底下的話撞名；改名之後可以
        var top = db.CreateFolder("2026-11");
        db.MoveFolder(top, b);
        Assert.Equal("產品 / 客戶 B / 2026-11", db.FolderPathText(top));
        // 共用資料夾：不能移、不能收
        var shared = db.CreateFolder("共用");
        db.MarkFolderShared(shared, null);
        Assert.Equal(FolderProblem.Shared, Assert.Throws<FolderException>(() => db.MoveFolder(shared, product)).Problem);
        Assert.Equal(FolderProblem.ParentShared, Assert.Throws<FolderException>(() => db.MoveFolder(a, shared)).Problem);
        // 共用的條件：第一層、沒有子資料夾
        tree = db.LoadFolderTree();
        Assert.False(tree.CanShare(product));
        Assert.False(tree.CanShare(b12));
        var empty = db.CreateFolder("空的");
        Assert.True(db.LoadFolderTree().CanShare(empty));
    }

    /// <summary>刪除（R153.5）：子孫跟著刪，所有層的會議（垃圾桶裡的也是）移到不在資料夾，條件跟著刪；回傳刪掉的資料夾</summary>
    [Fact]
    public void DeleteRemovesDescendantsAndKeepsMeetings()
    {
        var (product, a, b, a12, b12) = Tree();
        var top = Meeting("產品會議", product);
        var deep = Meeting("十二月", a12);
        var trashed = Meeting("垃圾桶裡的", b12);
        db.SetTrashed(trashed, true);
        var other = db.CreateFolder("別的");
        var keep = Meeting("別的會議", other);
        db.SaveFolderRule(new FolderRule { FolderId = a12, Keywords = ["十二月"] });
        db.SaveFolderRule(new FolderRule { FolderId = other, Keywords = ["別的"] });
        Assert.Equal([product, a, a12, b, b12], db.DeleteFolder(product));
        Assert.Equal([other], db.Folders().Select(f => f.Id));
        Assert.All(new[] { top, deep, trashed }, id => Assert.Null(db.Meeting(id)!.FolderId));
        Assert.Equal(other, db.Meeting(keep)!.FolderId);
        Assert.Equal([other], db.FolderRules().Select(r => r.FolderId));
    }

    /// <summary>改名（R153.2）：同一層撞名照舊合併；不同層同名不合併（只改名）；任一個有子資料夾時不合併（資料庫擋、對話框說明）</summary>
    [Fact]
    public void RenameMergesOnlyWithinTheSameLevelWithoutSubfolders()
    {
        var (product, a, b, a12, b12) = Tree();
        // 不同層同名：只改名
        var top = db.CreateFolder("頂層");
        Assert.Equal(top, db.RenameFolder(top, "客戶 A"));
        Assert.Equal("客戶 A", db.FolderName(top));
        // 同一層、兩個都沒有子資料夾：合併
        var c = db.CreateFolder("客戶 C", product);
        var meeting = Meeting("拜訪", c);
        var d = db.CreateFolder("客戶 D", product);
        Assert.Equal(d, db.RenameFolder(c, "客戶 D"));
        Assert.Equal(d, db.Meeting(meeting)!.FolderId);
        // 有子資料夾的：不合併
        Assert.Equal(FolderProblem.HasSubfolders, Assert.Throws<FolderException>(() => db.RenameFolder(a, "客戶 B")).Problem);
        Assert.Equal(FolderProblem.HasSubfolders, Assert.Throws<FolderException>(() => db.RenameFolder(d, "客戶 B")).Problem);
        Assert.Equal("客戶 A", db.FolderName(a));
        Assert.Equal("已經有「客戶 B」。有子資料夾的資料夾不能合併，換一個名字。", AppController.FolderProblemText(FolderProblem.HasSubfolders, "客戶 B"));
        // 對話框的撞名只看同一層
        var tree = db.LoadFolderTree();
        var folders = tree.All.Select(f => (f.Id, f.Name, tree.Parent(f.Id))).ToList();
        Assert.Equal("2026-12", Renaming.Conflict(new RenameTarget.Folder(a12), "2026-12", folders.Append((99L, "2026-12", (long?)a)), []));
        Assert.Null(Renaming.Conflict(new RenameTarget.Folder(a12), "客戶 B", folders, []));
        Assert.Equal("2026-12", Renaming.Conflict(new RenameTarget.NewFolder([], b), "2026-12", folders, []));
        Assert.Null(Renaming.Conflict(new RenameTarget.NewFolder([], product), "2026-12", folders, []));
        Assert.Equal("newSubfolder(3)", new RenameTarget.NewFolder([], 3).Key);
        Assert.Equal("newFolder([])", new RenameTarget.NewFolder([]).Key);
    }

    // MARK: 看資料夾、分組、自動加入（M§128.2）

    /// <summary>看資料夾含子孫（列表、提問的範圍）；依資料夾分組照會議自己的資料夾、組名是完整路徑、照路徑排序</summary>
    [Fact]
    public void FolderScopeIncludesDescendantsAndGroupsUsePaths()
    {
        var (product, a, b, a12, b12) = Tree();
        var other = db.CreateFolder("產品週會");
        var m1 = Meeting("產品會議", product, "2026-12-05");
        var m2 = Meeting("A 的十二月", a12, "2026-12-04");
        var m3 = Meeting("B 的十二月", b12, "2026-12-03");
        var m4 = Meeting("別的", other, "2026-12-02");
        var m5 = Meeting("沒放", null, "2026-12-01");
        var tree = db.LoadFolderTree();
        var rows = db.MeetingRows();
        var people = new Dictionary<long, HashSet<long>>();
        List<long> Ids(long folder) => MeetingList.Filtered(rows, false, folder, new MeetingFilter(), MeetingSort.DateDesc, people, null, tree).Select(r => r.Id).ToList();
        Assert.Equal([m1, m2, m3], Ids(product));
        Assert.Equal([m2], Ids(a));
        Assert.Equal([m3], Ids(b12));
        // 沒給層次時照舊只看這一層
        Assert.Equal([m1], MeetingList.Filtered(rows, false, product, new MeetingFilter(), MeetingSort.DateDesc, people, null).Select(r => r.Id));

        var groups = MeetingList.Groups(MeetingList.Filtered(rows, false, null, new MeetingFilter(), MeetingSort.DateDesc, people, null, tree),
            MeetingGrouping.Folder, MeetingSort.DateDesc, trash: false, null, tree);
        // 照路徑一層一層比：「產品」底下的都排在「產品週會」前面（前面一樣時短的在前）
        Assert.Equal(["產品", "產品 / 客戶 A / 2026-12", "產品 / 客戶 B / 2026-12", "產品週會", "不在資料夾"], groups.Select(g => g.Title));
        Assert.Equal([$"folder-{product}", $"folder-{a12}", $"folder-{b12}", $"folder-{other}", "folder-none"], groups.Select(g => g.Id));
        Assert.Equal([[m1], [m2], [m3], [m4], [m5]], groups.Select(g => g.Rows.Select(r => r.Id).ToList()));

        // 提問的「目前的資料夾」含子孫（只看會議的範圍，不叫整理工具）
        var asking = new AskService(db, AppSettings.InMemory(), null!);
        db.SaveTranscript(m2, [new Segment { MeetingId = m2, Start = 0, End = 1, Text = "預算再討論", Kind = "final" }], 1, 0);
        db.SaveTranscript(m4, [new Segment { MeetingId = m4, Start = 0, End = 1, Text = "預算不夠", Kind = "final" }], 1, 0);
        Assert.Equal([m2], asking.Blocks(["預算"], AskScope.Folder, product).Select(x => x.Id));
        Assert.Equal([m2], asking.Blocks(["預算"], AskScope.Folder, a12).Select(x => x.Id));
        Assert.Equal(new[] { m2, m4 }.Order(), asking.Blocks(["預算"], AskScope.All, null).Select(x => x.Id).Order());
    }

    /// <summary>自動加入（R153.6）：每一層都能設條件；好幾個符合時照完整路徑排序放第一個</summary>
    [Fact]
    public void AutoFileSortsByFullPath()
    {
        var (product, a, _, a12, b12) = Tree();
        var zeta = db.CreateFolder("Z 組");
        db.SaveFolderRule(new FolderRule { FolderId = zeta, Keywords = ["週會"] });
        db.SaveFolderRule(new FolderRule { FolderId = b12, Keywords = ["週會"] });
        db.SaveFolderRule(new FolderRule { FolderId = a12, Keywords = ["週會"] });
        // 產品 / 客戶 A / 2026-12 < 產品 / 客戶 B / 2026-12 < Z 組（照名稱，中文跟英文誰先照語系；這裡比的是同一個上層底下）
        var expected = new[] { zeta, a12, b12 }.OrderBy(id => id, db.LoadFolderTree().PathComparer).First();
        Assert.Equal(expected, db.AutoFile(Meeting("產品週會", null)));
        Assert.NotEqual(b12, expected);
        // 上層也有條件：上層的路徑比較短，排在自己的子資料夾前面
        db.SaveFolderRule(new FolderRule { FolderId = a, Keywords = ["週會"] });
        Assert.True(db.LoadFolderTree().ComparePaths(a, a12) < 0);
        Assert.True(db.LoadFolderTree().ComparePaths(product, a) < 0);
    }

    // MARK: 封包、MCP（M§128.4）

    ShiyinPaths Paths()
    {
        var paths = new ShiyinPaths(Path.Combine(home.Path, "home"));
        paths.EnsureDirectories();
        return paths;
    }

    string Export(long id, ShiyinPaths paths, string name)
    {
        var m = db.Meeting(id)!;
        var bundle = new ExportBundle(m, [], new Dictionary<int, string>(), [], null) { FolderName = db.FolderName(m.FolderId), FolderPath = db.FolderPath(m.FolderId) };
        var file = Path.Combine(home.Path, name + ".shiyin");
        MeetingPackage.Export(bundle, file, paths, "5.7.0");
        return file;
    }

    static PackageJson.MeetingInfo Info(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        using var reader = new StreamReader(zip.GetEntry("meeting.json")!.Open());
        return PackageJson.ReadMeeting(reader.ReadToEnd())!;
    }

    /// <summary>
    /// 封包（R153.8）：folder 照舊是名稱、另外 folderPath；匯入照路徑一層一層找、沒有就建；超過三層的放在第三層；只有 folder 的舊封包放第一層的同名資料夾
    /// </summary>
    [Fact]
    public void PackageCarriesFolderPath()
    {
        var paths = Paths();
        var (_, _, _, a12, _) = Tree();
        var file = Export(Meeting("十二月的會", a12), paths, "path");
        var info = Info(file);
        Assert.Equal("2026-12", info.Folder);
        Assert.Equal(["產品", "客戶 A", "2026-12"], info.FolderPath);
        // 沒在資料夾：不寫 folderPath
        Assert.Null(Info(Export(Meeting("沒放", null), paths, "none")).FolderPath);

        using (var fresh = new AppDatabase(Path.Combine(home.Path, "fresh.sqlite")))
        {
            var imported = MeetingPackage.Import(file, fresh, paths);
            Assert.Equal("產品 / 客戶 A / 2026-12", fresh.FolderPathText(imported.FolderId));
            // 再匯入一次：每一層都用已經有的
            var again = MeetingPackage.Import(file, fresh, paths);
            Assert.Equal(imported.FolderId, again.FolderId);
            Assert.Equal(3, fresh.Folders().Count);
        }

        // 超過三層的放在第三層；只有 folder 的舊封包放第一層的同名資料夾
        var deep = Path.Combine(home.Path, "deep.shiyin");
        var old = Path.Combine(home.Path, "old.shiyin");
        Rewrite(file, deep, o => o["folderPath"] = new JsonArray("A", "B", "C", "D"));
        Rewrite(file, old, o => o.Remove("folderPath"));
        using (var fresh = new AppDatabase(Path.Combine(home.Path, "fresh2.sqlite")))
        {
            Assert.Equal("A / B / C", fresh.FolderPathText(MeetingPackage.Import(deep, fresh, paths).FolderId));
            var sub = fresh.CreateFolder("2026-12", fresh.CreateFolder("別的上層"));
            var placed = MeetingPackage.Import(old, fresh, paths).FolderId!.Value;
            Assert.NotEqual(sub, placed);
            Assert.Equal("2026-12", fresh.FolderPathText(placed));
        }
        // 路徑的第一層同名的是共用資料夾：不放進去（要經過確認），建自己的「產品週會 2」；名字去掉前後空白（同 Mac）
        var shared = db.CreateFolder("產品週會");
        db.MarkFolderShared(shared, null);
        var into = Path.Combine(home.Path, "into.shiyin");
        Rewrite(file, into, o => o["folderPath"] = new JsonArray(" 產品週會 ", "子"));
        var beside = MeetingPackage.Import(into, db, paths).FolderId;
        Assert.Equal("產品週會 2 / 子", db.FolderPathText(beside));
        Assert.Equal(beside, MeetingPackage.Import(into, db, paths).FolderId);
        var legacy = Path.Combine(home.Path, "legacy-shared.shiyin");
        Rewrite(file, legacy, o => { o.Remove("folderPath"); o["folder"] = "產品週會 "; });
        Assert.NotEqual(shared, MeetingPackage.Import(legacy, db, paths).FolderId);
    }

    static void Rewrite(string source, string destination, Action<JsonObject> change)
    {
        File.Copy(source, destination, overwrite: true);
        using var zip = ZipFile.Open(destination, ZipArchiveMode.Update);
        var entry = zip.GetEntry("meeting.json")!;
        JsonObject o;
        using (var reader = new StreamReader(entry.Open())) o = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
        entry.Delete();
        change(o);
        using var writer = new StreamWriter(zip.CreateEntry("meeting.json").Open());
        writer.Write(o.ToJsonString());
    }

    /// <summary>MCP（R153.8）：會議的 folder 寫完整路徑；資料夾參數收名稱或完整路徑，含子孫資料夾；只給名稱時所有同名的</summary>
    [Fact]
    public void McpUsesFullPaths()
    {
        var (product, a, _, a12, b12) = Tree();
        Meeting("產品會議", product);
        Meeting("A 的十二月", a12);
        Meeting("B 的十二月", b12);
        string List(string? folder)
        {
            var args = new JsonObject();
            if (folder is not null) args["folder"] = folder;
            return McpTools.Call("list_meetings", args, db)!.Text;
        }
        var lines = List(null).Split('\n');
        string Info(string title) => lines[Array.FindIndex(lines, l => l.Contains(title, StringComparison.Ordinal)) + 1];
        Assert.Contains(" · folder 產品 / 客戶 A / 2026-12 · ", Info("A 的十二月"));
        Assert.Contains(" · folder 產品 · ", Info("產品會議"));
        Assert.Contains("3 meetings", List("產品"));
        Assert.Contains("1 meeting ", List("產品 / 客戶 A"));
        Assert.Contains("2 meetings", List("2026-12"));
        Assert.Contains("1 meeting ", List("產品 / 客戶 B / 2026-12"));
        Assert.StartsWith("No meetings found", List("產品 / 客戶 C"));
        Assert.Contains("1 meeting ", List("客戶 A"));
        _ = a;
    }

    // MARK: 側欄（M§128.3）

    /// <summary>側欄的順序：每個資料夾底下接它的子資料夾；同一層照 sidebarOrder、沒排過的照名稱；Alt+↑／↓ 只在同一層裡移</summary>
    [Fact]
    public void SidebarOrderNestsSubfolders()
    {
        var settings = AppSettings.InMemory();
        var (product, a, b, a12, b12) = Tree();
        var other = db.CreateFolder("別的");
        var tree = db.LoadFolderTree();
        string Key(long id) => SidebarCollapse.FolderKey(id);
        Assert.Equal([(other, 0), (product, 0), (a, 1), (a12, 2), (b, 1), (b12, 2)],
            SidebarDrag.Tree(settings, tree).Select(x => (x.Folder.Id, x.Level)));
        var flat = SidebarDrag.Tree(settings, tree).Select(x => Key(x.Folder.Id)).ToList();
        // 客戶 B 往上移一格：跟客戶 A 換，不跑到別層
        Assert.True(SidebarDrag.MoveBy(settings, flat, Key(b), -1, SidebarDrag.Siblings(settings, tree, b)));
        Assert.Equal([other, product, b, b12, a, a12], SidebarDrag.Tree(settings, tree).Select(x => x.Folder.Id));
        // 同一層的第一個不能再往上
        flat = SidebarDrag.Tree(settings, tree).Select(x => Key(x.Folder.Id)).ToList();
        Assert.False(SidebarDrag.MoveBy(settings, flat, Key(b), -1, SidebarDrag.Siblings(settings, tree, b)));
        // 產品拖到「別的」前面：子資料夾跟著
        Assert.True(SidebarDrag.Move(settings, flat, Key(product), Key(other), before: true));
        Assert.Equal([product, b, b12, a, a12, other], SidebarDrag.Tree(settings, tree).Select(x => x.Folder.Id));
        // 帶你去子資料夾裡的會議：每一層都展開
        var m = Meeting("深的", a12);
        SidebarCollapse.ExpandToShow(settings, m, [], db.MeetingRows(), tree);
        Assert.Equal(new[] { Key(product), Key(a), Key(a12) }.Order(StringComparer.Ordinal), SidebarCollapse.Expanded(settings).Order(StringComparer.Ordinal));
    }
}
