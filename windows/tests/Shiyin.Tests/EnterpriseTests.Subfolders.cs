using System.Text.Json.Nodes;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 子資料夾（R153、M§128、design-windows §11.76）：AppController 的建立、移動、刪除（提示、側欄的鍵），
/// 兩台 Windows 透過假伺服器同步層次（資料夾清單的 parent：來回、舊版推的沒有欄位不動層次、"" 回到第一層、指到清單裡沒有的當第一層、
/// 舊版刪掉上層時還在清單裡的子資料夾不跟著刪）
/// </summary>
public sealed partial class EnterpriseTests
{
    [Fact]
    public void SubfolderControllerRules()
    {
        var a = Device(Server(), "a");
        var controller = a.Controller;
        var notices = new List<string>();
        controller.Notice += notices.Add;
        var product = controller.CreateFolder("產品")!.Value;
        var client = controller.CreateFolder("客戶", product)!.Value;
        Assert.Equal("已建立資料夾「產品 / 客戶」", notices[^1]);
        // 建在裡面：上層展開，看得到新的
        Assert.True(SidebarCollapse.IsRowExpanded(settings, SidebarCollapse.FolderKey(product)));
        Assert.Null(controller.CreateFolder("客戶", product));   // 同一層已經有
        var month = controller.CreateFolder("2026-12", client)!.Value;
        Assert.Null(controller.CreateFolder("第四層", month));
        Assert.Equal("資料夾最多三層", notices[^1]);
        // 移動：不行的不動、提示原因；可以的提示移到哪裡
        Assert.Equal(FolderProblem.IntoItself, controller.MoveFolder(product, month));
        Assert.Equal("不能放進自己或自己的子資料夾", notices[^1]);
        Assert.Null(controller.MoveFolder(month, product));
        Assert.Equal("已把「2026-12」移到「產品」", notices[^1]);
        Assert.Null(controller.MoveFolder(month, null));
        Assert.Equal("已把「2026-12」移到第一層", notices[^1]);
        Assert.Equal(FolderProblem.NameTaken, controller.MoveFolder(a.Db.CreateFolder("客戶"), product));
        Assert.Equal("那裡已經有「客戶」", notices[^1]);
        // 移會議的提示寫完整路徑
        var meeting = a.Db.InsertMeeting(new Meeting { Title = "週會", MeetingDate = "2026-12-01" }, null).Id!.Value;
        controller.MoveToFolder(meeting, client);
        Assert.Equal("已移到「產品 / 客戶」", notices[^1]);
        // 刪除連子孫：每一個的側欄鍵都拿掉，會議移出
        controller.MoveFolder(month, client);
        SidebarCollapse.SetRow(settings, SidebarCollapse.FolderKey(month), true);
        settings.Set(AppSettings.SidebarOrderKey, [SidebarCollapse.FolderKey(month), SidebarCollapse.FolderKey(product)]);
        controller.DeleteFolder(product);
        Assert.DoesNotContain(SidebarCollapse.FolderKey(month), SidebarCollapse.Expanded(settings));
        Assert.DoesNotContain(SidebarCollapse.FolderKey(product), SidebarCollapse.Expanded(settings));
        Assert.Empty(SidebarDrag.Order(settings));
        Assert.DoesNotContain(a.Db.Folders(), f => f.Id == month || f.Id == client);
        Assert.Null(a.Db.Meeting(meeting)!.FolderId);
        // 共用：子資料夾、有子資料夾的不行（選單停用、ShareFolder 也擋）
        var parent = a.Db.CreateFolder("上層");
        var sub = a.Db.CreateFolder("下層", parent);
        Assert.False(controller.CanShareFolder(parent));
        Assert.False(controller.CanShareFolder(sub));
        Assert.True(controller.CanShareFolder(a.Db.CreateFolder("空的")));
        Assert.Equal("子資料夾、有子資料夾的資料夾不能共用",
            Assert.Throws<InvalidOperationException>(() => controller.ShareFolder(sub, ["bob@example.com"]).GetAwaiter().GetResult()).Message);
        // 改名撞到同一層有子資料夾的：不合併、說明
        var other = a.Db.CreateFolder("別的");
        var errors = new List<string>();
        controller.Error += errors.Add;
        Assert.Equal(other, controller.RenameFolder(other, "上層"));
        Assert.Equal("已經有「上層」。有子資料夾的資料夾不能合併，換一個名字。", errors.Single());
        Assert.Equal("別的", a.Db.FolderName(other));
    }

    /// <summary>
    /// 雲端紀錄的資料夾清單帶上層（R153.8、M§128.4）：A 建的三層，B 照樣分層（先建上層）；A 移動、B 跟著；
    /// 舊版的拾音推上去（沒有 parent）時 B 的層次不動、名字照改，下一輪 B 推回有 parent 的清單；parent 是 "" 時回到第一層；
    /// 指到清單裡沒有的 id 當第一層；舊版刪掉上層、子資料夾還在清單裡時，子資料夾移到上一層、不跟著刪
    /// </summary>
    [Fact]
    public async Task FolderParentsSyncBetweenTwoComputers()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        var b = Device(server, "b");
        var product = a.Db.CreateFolder("產品");
        var client = a.Db.CreateFolder("客戶 A", product);
        var month = a.Db.CreateFolder("2026-12", client);
        var meeting = a.Db.InsertMeeting(new Meeting { Title = "十二月週會", MeetingDate = "2026-12-01", Source = "import" }, null).Id!.Value;
        a.Db.SetFolder([meeting], month);
        a.Cloud.Enable(all: true);
        await a.Cloud.Sync();
        await Eventually(() => a.Cloud.Current is CloudRecords.Phase.Idle);
        // 推上去的清單：第一層是空字串、其他是上層的雲端 id
        JsonObject Remote(string name) => fake.RecordFolders.OfType<JsonObject>().Single(f => f["name"]!.GetValue<string>() == name);
        Assert.Equal("", Remote("產品")["parent"]!.GetValue<string>());
        Assert.Equal(a.Db.FolderCloudId(product), Remote("客戶 A")["parent"]!.GetValue<string>());
        Assert.Equal(a.Db.FolderCloudId(client), Remote("2026-12")["parent"]!.GetValue<string>());

        // B：拉下來照樣分層，會議放在第三層
        b.Cloud.Enable(all: true);
        await b.Cloud.Sync();
        await Eventually(() => b.Cloud.Current is CloudRecords.Phase.Idle);
        var copy = b.Db.MeetingRows().Single().Meeting;
        Assert.Equal("產品 / 客戶 A / 2026-12", b.Db.FolderPathText(copy.FolderId));
        long OnB(long aId) => b.Db.FolderIdByCloudId(a.Db.FolderCloudId(aId)!)!.Value;

        // A 把 2026-12 移到第一層 → B 跟著
        a.Db.MoveFolder(month, null);
        await a.Cloud.Sync();
        await b.Cloud.Sync();
        Assert.Equal("2026-12", b.Db.FolderPathText(OnB(month)));

        // 舊版的拾音推上去（沒有 parent 欄位），還把「客戶 A」改名：B 的層次不動、名字照改；B 下一輪推回有 parent 的清單
        var old = new JsonArray([.. fake.RecordFolders.OfType<JsonObject>().Select(f =>
        {
            var o = new JsonObject { ["id"] = f["id"]!.GetValue<string>(), ["name"] = f["name"]!.GetValue<string>(), ["order"] = f["order"]!.GetValue<int>() };
            if (o["name"]!.GetValue<string>() == "客戶 A") o["name"] = "客戶甲";
            return (JsonNode)o;
        })]);
        (fake.RecordFolders, fake.FoldersRevision) = (old, fake.FoldersRevision + 1);
        await b.Cloud.Sync();
        Assert.Equal("產品 / 客戶甲", b.Db.FolderPathText(OnB(client)));
        Assert.Equal(b.Db.FolderCloudId(OnB(product)), Remote("客戶甲")["parent"]?.GetValue<string>());
        await a.Cloud.Sync();
        Assert.Equal("產品 / 客戶甲", a.Db.FolderPathText(client));

        // parent 是空字串：回到第一層；指到清單裡沒有的 id：當第一層
        var list = fake.RecordFolders.DeepClone().AsArray();
        foreach (var f in list.OfType<JsonObject>().Where(f => f["name"]!.GetValue<string>() == "客戶甲")) f["parent"] = "";
        (fake.RecordFolders, fake.FoldersRevision) = (list, fake.FoldersRevision + 1);
        await b.Cloud.Sync();
        Assert.Null(b.Db.LoadFolderTree().Parent(OnB(client)));
        await a.Cloud.Sync();
        Assert.Null(a.Db.LoadFolderTree().Parent(client));
        a.Db.MoveFolder(client, product);
        await a.Cloud.Sync();
        await b.Cloud.Sync();
        Assert.Equal(OnB(product), b.Db.LoadFolderTree().Parent(OnB(client)));
        list = fake.RecordFolders.DeepClone().AsArray();
        foreach (var f in list.OfType<JsonObject>().Where(f => f["name"]!.GetValue<string>() == "客戶甲")) f["parent"] = "not-in-the-list";
        (fake.RecordFolders, fake.FoldersRevision) = (list, fake.FoldersRevision + 1);
        await b.Cloud.Sync();
        Assert.Null(b.Db.LoadFolderTree().Parent(OnB(client)));
        await a.Cloud.Sync();

        // 新的子資料夾（這一輪才有的上層和子資料夾）：照層次先建上層
        var design = a.Db.CreateFolder("設計");
        var review = a.Db.CreateFolder("評審", design);
        a.Db.MoveFolder(client, product);
        await a.Cloud.Sync();
        await b.Cloud.Sync();
        Assert.Equal("設計 / 評審", b.Db.FolderPathText(OnB(review)));
        Assert.Equal("產品 / 客戶甲", b.Db.FolderPathText(OnB(client)));

        // 舊版刪掉「產品」（舊版不知道層次，子資料夾留在清單裡）：B 把「客戶甲」移到第一層再刪「產品」
        var productCloud = a.Db.FolderCloudId(product)!;
        list = new JsonArray([.. fake.RecordFolders.OfType<JsonObject>().Where(f => f["id"]!.GetValue<string>() != productCloud).Select(f =>
        {
            var o = f.DeepClone().AsObject();
            o.Remove("parent");
            return (JsonNode)o;
        })]);
        (fake.RecordFolders, fake.FoldersRevision) = (list, fake.FoldersRevision + 1);
        await b.Cloud.Sync();
        Assert.Null(b.Db.FolderIdByCloudId(productCloud));
        Assert.Equal("客戶甲", b.Db.FolderPathText(OnB(client)));
        Assert.Equal("設計 / 評審", b.Db.FolderPathText(OnB(review)));

        // 兩台的 id 順序不同（A 先建的「後來」放進後建的裡面，B 拉的時候上層先建）：推的順序照上一次同步的清單，同步幾輪版本不再變
        await a.Cloud.Sync();
        var early = a.Db.CreateFolder("早建的");
        var late = a.Db.CreateFolder("晚建的");
        a.Db.MoveFolder(early, late);
        await a.Cloud.Sync();
        await b.Cloud.Sync();
        Assert.Equal("晚建的 / 早建的", b.Db.FolderPathText(OnB(early)));
        Assert.True(OnB(late) < OnB(early));
        await a.Cloud.Sync();
        await b.Cloud.Sync();
        var settled = fake.FoldersRevision;
        await a.Cloud.Sync();
        await b.Cloud.Sync();
        await a.Cloud.Sync();
        Assert.Equal(settled, fake.FoldersRevision);
    }

    /// <summary>
    /// 同名的資料夾兩台各給了不同的雲端 id：改用清單的 id，不能變成互相刪掉對方的（2026-12-22 審查：原本另一台會把整個資料夾刪掉、
    /// 會議移出來；同 Mac 的 testSameNameFolderWithAnotherCloudIdIsAdopted）
    /// </summary>
    [Fact]
    public async Task SameNameFolderWithAnotherCloudIdIsAdopted()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        var b = Device(server, "b");
        var onA = a.Db.CreateFolder("工作");
        var meetingA = a.Db.InsertMeeting(new Meeting { Title = "A 的", MeetingDate = "2026-12-01" }, null).Id!.Value;
        a.Db.SetFolder([meetingA], onA);
        a.Cloud.Enable(all: true);
        await a.Cloud.Sync();
        var cloudId = a.Db.FolderCloudId(onA)!;

        // B 也有「工作」，在另一個帳號已經給了自己的 id；裡面的會議在那邊同步過
        var onB = b.Db.CreateFolder("工作");
        b.Db.SetFolderCloudId(onB, "b-own-id");
        var meetingB = b.Db.InsertMeeting(new Meeting { Title = "B 的", MeetingDate = "2026-12-01" }, null).Id!.Value;
        b.Db.SetFolder([meetingB], onB);
        b.Db.MarkCloudSynced(meetingB, "https://other.example.com x@example.com", "m", 1, null, null);
        b.Db.UpdateUserNotes(meetingB, "筆記");   // 有連結之後改過才有內容版本
        b.Db.MarkCloudSynced(meetingB, "https://other.example.com x@example.com", "m", 1, null, null);
        var version = b.Db.CloudVersion(meetingB);
        b.Cloud.Enable(all: true);
        await b.Cloud.Sync();
        await b.Cloud.Sync();
        Assert.Equal(cloudId, b.Db.FolderCloudId(onB));
        Assert.Equal(onB, b.Db.Meeting(meetingB)!.FolderId);
        // 另一邊帶舊的 id 傳過的要重傳；內容版本不變，不算新的修改
        Assert.Equal(1, b.Db.CloudMeetingOf(meetingB, "https://other.example.com x@example.com")!.Dirty);
        Assert.Equal(version, b.Db.CloudVersion(meetingB));

        // A：資料夾還在、兩場都在裡面
        await a.Cloud.Sync();
        Assert.Equal(cloudId, a.Db.FolderCloudId(onA));
        Assert.Equal(["A 的", "B 的"], a.Db.MeetingRows(trash: false).Where(m => m.Meeting.FolderId == onA).Select(m => m.Meeting.Title).Order(StringComparer.Ordinal));

        // 還沒更新的電腦把自己的 id 推上來：A 照樣留著資料夾和裡面的會議
        foreach (var f in fake.RecordFolders.OfType<JsonObject>()) f["id"] = "other-id";
        fake.FoldersRevision++;
        await a.Cloud.Sync();
        Assert.Equal("other-id", a.Db.FolderCloudId(onA));
        Assert.Equal(onA, a.Db.Meeting(meetingA)!.FolderId);
    }
}
