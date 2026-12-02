using System.Net;
using System.Text.Json.Nodes;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 伺服器的公告（R146.5、M§123.2、design-windows §11.73）：假伺服器的 GET /api/v1/announcements。舊的伺服器 404 當成沒有、
/// 新的最多跳 3 則、60 秒內不重拿、撤掉的拿掉、改了的更新、伺服器錯誤不動、登出拿掉、重新登入馬上拿
/// </summary>
public sealed partial class EnterpriseTests
{
    sealed partial class FakeEnterprise
    {
        /// <summary>GET /api/v1/announcements 回的公告；null 是舊的伺服器（404）</summary>
        public JsonArray? AnnouncementList;
        /// <summary>回這個錯誤代替（伺服器出錯）</summary>
        public int? AnnouncementsStatus;
        public int AnnouncementRequests;
        public string? AnnouncementLanguage;

        async Task<bool> HandleAnnouncements(HttpListenerContext c, string method, string path)
        {
            if (method != "GET" || path != "/api/v1/announcements") return false;
            AnnouncementRequests++;
            AnnouncementLanguage = c.Request.Headers["Accept-Language"];
            if (AnnouncementsStatus is int status) { await Error(c, status, "server_error"); return true; }
            if (AnnouncementList is null) { await Error(c, 404, "not_found"); return true; }
            await Json(c, 200, new JsonObject { ["announcements"] = AnnouncementList.DeepClone() });
            return true;
        }
    }

    static JsonNode Notice(string id, string title, string level = "info") =>
        new JsonObject { ["id"] = id, ["level"] = level, ["title"] = title, ["body"] = "內容", ["publishedAt"] = "2026-12-02T10:00:00+08:00" };

    [Fact]
    public async Task AnnouncementsFromServer()
    {
        var server = await SignedIn();
        var log = new ActivityLog(Path.Combine(home.Path, "activity.json"));
        var announcements = new Announcements(server, log);
        var arrived = new List<string>();
        announcements.Arrived += item => { lock (arrived) arrived.Add(item.Announcement!.Id); };
        server.Changed += announcements.AccountChanged;
        var key = CloudRecords.AccountKey(server.SavedUrl!, "amy@example.com");
        Assert.Equal(key, announcements.ServerKey);
        log.JobFinished(ActivityLog.Kind.Transcribed, 1, "週會");

        // 舊的伺服器（404）：當成沒有公告，不是錯誤
        await announcements.Refresh(force: true);
        Assert.Equal(1, fake.AnnouncementRequests);
        Assert.NotNull(fake.AnnouncementLanguage);
        Assert.Single(log.Items);

        // 第一次登入時伺服器上已經有好幾則：都進動態，只跳 3 則通知
        fake.AnnouncementList = [.. Enumerable.Range(1, 5).Select(i => Notice($"n{i}", $"公告 {i}"))];
        await announcements.Refresh(force: true);
        Assert.Equal(6, log.Items.Count);
        Assert.Equal(new[] { "n1", "n2", "n3" }, arrived);
        Assert.All(log.Items.Take(5), i => Assert.Equal(key, i.Announcement!.Server));

        // 60 秒內不重拿（force 不管）
        await announcements.Refresh();
        Assert.Equal(2, fake.AnnouncementRequests);

        // 撤掉兩則、改了一則的標題、發一則重要的：撤掉的拿掉，改了的更新（不再跳通知），新的在最上面
        fake.AnnouncementList = [Notice("n9", "停機公告", "important"), Notice("n1", "改過的標題"), Notice("n2", "公告 2"), Notice("n3", "公告 3")];
        await announcements.Refresh(force: true);
        Assert.Equal(new[] { "n9", "n1", "n2", "n3" }, log.Items.Select(i => i.Announcement?.Id).OfType<string>());
        Assert.Equal("改過的標題", log.Items[1].Announcement!.Title);
        Assert.Equal(ActivityLog.Level.Important, log.Items[0].Announcement!.Level);
        Assert.Equal(new[] { "n1", "n2", "n3", "n9" }, arrived);

        // 伺服器出錯：這次略過，動態不動
        fake.AnnouncementsStatus = 500;
        await announcements.Refresh(force: true);
        Assert.Equal(5, log.Items.Count);
        fake.AnnouncementsStatus = null;

        // 登出：公告都拿掉，這台的事留著；不再問伺服器
        var requests = fake.AnnouncementRequests;
        await server.SignOut();
        await Eventually(() => log.Items.Count == 1);
        Assert.Equal(ActivityLog.Kind.Transcribed, log.Items[0].Kind);
        Assert.Equal(requests, fake.AnnouncementRequests);

        // 重新登入：馬上拿（不等 60 秒）
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        await Eventually(() => log.Items.Count == 5);
    }
}
