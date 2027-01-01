using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 動態（R146、M§123、design-windows §11.73，同 Mac 的 ActivityLogTests）：公告的檢查（跟 Mac 共用 shared/fixtures/announcements.json）、
/// 合併、存讀、看過、壞檔、保留、顯示的字；Mac 寫的檔讀得懂、寫出來的格式 Mac 讀得懂
/// </summary>
public sealed class ActivityTests : IDisposable
{
    readonly TempHome home = new();

    public void Dispose() => home.Dispose();

    string NewFile() => Path.Combine(home.Path, $"activity-{Guid.NewGuid():N}.json");

    (ActivityLog Log, string File) TemporaryLog()
    {
        var file = NewFile();
        return (new ActivityLog(file), file);
    }

    static ActivityLog.Announcement Announcement(string id, string server = "s", string? title = null) =>
        new(server, id, ActivityLog.Level.Info, title ?? $"公告 {id}", "", null, null, null, null);

    static string FixturePath => Path.GetFullPath(Path.Combine(Golden.Root, "..", "fixtures", "announcements.json"));

    [Fact]
    public void AnnouncementRulesMatchFixture()
    {
        var cases = JsonNode.Parse(File.ReadAllText(FixturePath))!["cases"]!.AsArray();
        Assert.NotEmpty(cases);
        foreach (var testCase in cases)
        {
            var name = testCase!["name"]!.GetValue<string>();
            var parsed = Announcements.Parse(testCase["input"]!.ToJsonString(), "s");
            var expected = testCase["expected"]!.AsArray();
            Assert.True(expected.Count == parsed.Count, $"{name}：應該有 {expected.Count} 則，實際 {parsed.Count} 則");
            foreach (var (got, want) in parsed.Zip(expected))
            {
                Assert.Equal("s", got.Server);
                Assert.True(want!["id"]!.GetValue<string>() == got.Id, $"{name} id");
                Assert.True(want["level"]!.GetValue<string>() == ActivityLog.LevelName(got.Level), $"{name} {got.Id} level");
                Assert.True(want["title"]!.GetValue<string>() == got.Title, $"{name} {got.Id} title");
                Assert.True(want["body"]!.GetValue<string>() == got.Body, $"{name} {got.Id} body");
                Assert.True(want["url"]?.GetValue<string>() == got.Url, $"{name} {got.Id} url");
                foreach (var (date, key) in new[] { (got.PublishedAt, "publishedAt"), (got.StartsAt, "startsAt"), (got.EndsAt, "endsAt") })
                {
                    if (want[key] is JsonValue seconds)
                    {
                        Assert.True(date is not null, $"{name} {got.Id} {key} 應該有日期");
                        Assert.True(Math.Abs(date!.Value.ToUnixTimeMilliseconds() / 1000.0 - seconds.GetValue<double>()) < 0.001, $"{name} {got.Id} {key}");
                    }
                    else Assert.True(date is null, $"{name} {got.Id} {key} 應該是 null，實際 {date:O}");
                }
            }
        }
    }

    /// <summary>日期：要有時間和時區（Z、±hh:mm），可以有小數秒；只有日期、沒有時區、不合理的都是 null</summary>
    [Fact]
    public void DatesNeedTimeAndZone()
    {
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796176800), ActivityLog.ParseDate("2026-12-02T10:00:00+08:00"));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1796176800250), ActivityLog.ParseDate("2026-12-02T02:00:00.250Z"));
        Assert.Equal(1796176800123, ActivityLog.ParseDate("2026-12-02T02:00:00.123456789Z")?.ToUnixTimeMilliseconds());
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796176800), ActivityLog.ParseDate("2026-12-01T21:00:00-05:00"));
        foreach (var bad in new[] { "2026-12-31", "2026-12-02T10:00:00", "2026-12-02 10:00:00Z", "2026-13-02T10:00:00Z", "2026-12-02T25:00:00Z",
                     "2026-12-02T10:00:00+0800", "2026-12-02T10:00Z", "不是日期", "", " 2026-12-02T10:00:00Z", "２０２６-12-02T10:00:00Z" })
            Assert.True(ActivityLog.ParseDate(bad) is null, bad);
    }

    /// <summary>截斷用 UTF-16 長度；切在代理對中間時少留那半個</summary>
    [Fact]
    public void PrefixKeepsSurrogatePairs()
    {
        Assert.Equal("ab", Announcements.Prefix("ab", 5));
        Assert.Equal("abc", Announcements.Prefix("abcd", 3));
        Assert.Equal("ab", Announcements.Prefix("ab😀c", 3));
        Assert.Equal("ab😀", Announcements.Prefix("ab😀c", 4));
    }

    /// <summary>新的加、改了更新（不再算新的）、沒拿到的拿掉、刪過的不再加、別台伺服器的拿掉</summary>
    [Fact]
    public void MergeAnnouncements()
    {
        var (log, _) = TemporaryLog();
        log.JobFinished(ActivityLog.Kind.Transcribed, 1, "週會");
        var added = log.MergeAnnouncements([Announcement("a"), Announcement("b")], "s");
        Assert.Equal(new[] { "a", "b" }, added.Select(i => i.Announcement?.Id));
        Assert.Equal(new[] { ActivityLog.Kind.Announcement, ActivityLog.Kind.Announcement, ActivityLog.Kind.Transcribed }, log.Items.Select(i => i.Kind));

        log.Opened();
        added = log.MergeAnnouncements([Announcement("a", title: "改過的標題"), Announcement("b")], "s");
        Assert.Empty(added);
        Assert.Equal("改過的標題", log.Items[0].Announcement?.Title);
        Assert.False(log.HasUnseen, "內容改了不算新的");

        log.MergeAnnouncements([Announcement("a")], "s");
        Assert.Equal(new[] { "a" }, log.Items.Select(i => i.Announcement?.Id).OfType<string>());   // 撤掉的拿掉

        log.Delete(log.Items[0].Id);
        Assert.Empty(log.MergeAnnouncements([Announcement("a")], "s"));   // 刪過的不再加

        log.MergeAnnouncements([Announcement("c")], "s");
        log.MergeAnnouncements([Announcement("z", server: "t")], "t");
        Assert.Equal(new[] { "z" }, log.Items.Select(i => i.Announcement?.Id).OfType<string>());   // 換了伺服器，原本那台的拿掉
        log.MergeAnnouncements([], null);
        Assert.Equal(new[] { ActivityLog.Kind.Transcribed }, log.Items.Select(i => i.Kind));   // 登出：公告都拿掉，這台的事留著
    }

    /// <summary>全部清除：這台的事清掉，公告記成刪過（之後拿到同一則不再加）</summary>
    [Fact]
    public void ClearDismissesAnnouncements()
    {
        var (log, file) = TemporaryLog();
        log.JobFinished(ActivityLog.Kind.Transcribed, 1, "週會");
        log.MergeAnnouncements([Announcement("a"), Announcement("b")], "s");
        log.Clear();
        Assert.Empty(log.Items);
        Assert.Equal(new[] { "c" }, log.MergeAnnouncements([Announcement("a"), Announcement("b"), Announcement("c")], "s").Select(i => i.Announcement?.Id));
        Assert.Empty(new ActivityLog(file).MergeAnnouncements([Announcement("a"), Announcement("b")], "s"));
    }

    /// <summary>存檔再讀回來一樣；看過的時間、刪過的公告也留著</summary>
    [Fact]
    public void SaveAndLoad()
    {
        var (log, file) = TemporaryLog();
        log.Recorded(3, "訪談", "idle");
        log.Shared("sh1", "週會", "王小明", updated: false);
        log.Shared("sh1", "週會", "王小明", updated: true);
        var full = new ActivityLog.Announcement("s", "m", ActivityLog.Level.Maintenance, "維護", "12/5 晚上維護\n錄音不受影響", "https://example.com/status",
            ActivityLog.ParseDate("2026-12-02T10:00:00+08:00"), ActivityLog.ParseDate("2026-12-05T22:00:00.5+08:00"), ActivityLog.ParseDate("2026-12-06T02:00:00Z"));
        log.MergeAnnouncements([Announcement("a"), Announcement("b"), full], "s");
        log.Delete(log.Items.First(i => i.Announcement?.Id == "b").Id);
        log.Opened();
        var reloaded = new ActivityLog(file);
        Assert.Equal(log.Items, reloaded.Items);   // 時間存到毫秒，記憶體裡也是
        Assert.Single(reloaded.Items, i => i.Kind == ActivityLog.Kind.Shared);   // 同一場分享只留最新的
        Assert.True(reloaded.Items.First(i => i.Kind == ActivityLog.Kind.Shared).Updated == true);
        Assert.Equal(log.LastSeen, reloaded.LastSeen);
        Assert.False(reloaded.HasUnseen);
        Assert.Empty(reloaded.MergeAnnouncements([Announcement("a"), Announcement("b"), full], "s"));
    }

    /// <summary>打開時新的那幾條照樣標著，之後算看過；開著時進來的新的算沒看過</summary>
    [Fact]
    public void Opened()
    {
        var (log, _) = TemporaryLog();
        log.JobFinished(ActivityLog.Kind.Transcribed, 1, "週會");
        Assert.True(log.HasUnseen);
        Assert.Equal(new[] { log.Items[0].Id }, log.Opened().ToArray());
        Assert.False(log.HasUnseen);
        Thread.Sleep(5);
        log.JobFinished(ActivityLog.Kind.Summarized, 1, "週會", "2");
        Assert.True(log.HasUnseen);
    }

    /// <summary>壞掉的檔案當成空的；讀不懂的一條略過，其他照讀</summary>
    [Fact]
    public void BrokenFile()
    {
        var file = NewFile();
        File.WriteAllText(file, "不是 JSON");
        Assert.Empty(new ActivityLog(file).Items);
        File.WriteAllText(file, "[1,2]");
        Assert.Empty(new ActivityLog(file).Items);
        var now = ActivityLog.DateString(DateTimeOffset.UtcNow);
        File.WriteAllText(file, $$$"""
            {"version":1,"items":[{"id":"x","kind":"later","date":"{{{now}}}"},{"id":"y","kind":"transcribed","date":"{{{now}}}","meetingId":2,"title":"週會"},
             {"id":"z","kind":"transcribed","date":"2026-12-02"},{"id":"w","kind":"transcribed","date":"{{{now}}}","meetingId":"2"},
             {"id":"v","kind":"announcement","date":"{{{now}}}","announcement":{"server":"s","id":"a","level":"urgent","title":"t","body":""}},
             {"id":"u","kind":"shared","date":"{{{now}}}","updated":"yes"}, 5]}
            """);
        Assert.Equal(new[] { "y" }, new ActivityLog(file).Items.Select(i => i.Id));
    }

    /// <summary>最多 200 條、30 天內</summary>
    [Fact]
    public void Retention()
    {
        var file = NewFile();
        var old = ActivityLog.DateString(DateTimeOffset.UtcNow.AddDays(-31));
        var recent = ActivityLog.DateString(DateTimeOffset.UtcNow.AddDays(-1));
        var items = Enumerable.Range(0, 210).Select(i => $$"""{"id":"r{{i}}","kind":"transcribed","date":"{{recent}}"}""")
            .Append($$"""{"id":"old","kind":"transcribed","date":"{{old}}"}""");
        File.WriteAllText(file, $$"""{"version":1,"items":[{{string.Join(",", items)}}]}""");
        var log = new ActivityLog(file);
        Assert.Equal(200, log.Items.Count);
        Assert.DoesNotContain(log.Items, i => i.Id == "old");
        // 寫入時也清（刪過的公告留最近 200 個）
        log.Recorded(1, "週會", null);
        Assert.Equal(200, JsonNode.Parse(File.ReadAllText(file))!["items"]!.AsArray().Count);
    }

    /// <summary>
    /// Mac 寫的檔（JSONEncoder：sortedKeys、斜線寫成 \/、日期有毫秒、沒有的欄位不寫）讀得懂；Windows 寫出來的鍵、日期同 Mac 的格式
    /// </summary>
    [Fact]
    public void FileFormatMatchesMac()
    {
        var file = NewFile();
        // 動態只留 30 天：條目的日期照今天算，寫死的話過一個月這個測試就過不了（2027-01-01）
        var day = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        File.WriteAllText(file, """
            {"dismissed":["https:\/\/shiyin.example.com amy@example.com old"],"items":[{"announcement":{"body":"12\/5 22:00～12\/6 02:00 維護。","endsAt":"2026-12-05T18:00:00.000Z","id":"a_8f2c","level":"maintenance","publishedAt":"2026-12-02T02:00:00.000Z","server":"https:\/\/shiyin.example.com amy@example.com","startsAt":"2026-12-05T14:00:00.000Z","title":"12\/5 晚上系統維護","url":"https:\/\/shiyin.example.com\/status"},"date":"2026-12-01T18:44:56.123Z","id":"announcement https:\/\/shiyin.example.com amy@example.com a_8f2c","kind":"announcement"},{"date":"2026-12-01T18:40:00.000Z","detail":"meetingEnd","id":"6F1C2B4A-0E1D-4C55-9C1B-2D3E4F5A6B7C","kind":"recorded","meetingId":12,"title":"週會"}],"lastSeen":"2026-12-01T18:41:00.000Z","version":1}
            """.Replace("2026-12-01", day));
        var log = new ActivityLog(file);
        Assert.Equal(2, log.Items.Count);
        var announcement = log.Items[0].Announcement!;
        Assert.Equal(("https://shiyin.example.com amy@example.com", "a_8f2c", ActivityLog.Level.Maintenance, "https://shiyin.example.com/status"),
            (announcement.Server, announcement.Id, announcement.Level, announcement.Url));
        Assert.Equal(DateTimeOffset.Parse("2026-12-05T22:00:00+08:00", CultureInfo.InvariantCulture), announcement.StartsAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.Parse($"{day}T18:44:56Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds() + 123), log.Items[0].Date);
        Assert.Equal((12L, "meetingEnd", "週會"), (log.Items[1].MeetingId!.Value, log.Items[1].Detail!, log.Items[1].Title!));
        Assert.True(log.HasUnseen);   // 公告比 lastSeen 晚
        // 刪過的那則（Mac 記的）不再加
        Assert.Empty(log.MergeAnnouncements([Announcement("old", server: "https://shiyin.example.com amy@example.com"), announcement], announcement.Server));

        // Windows 寫出來的：鍵照字母排、沒有的欄位不寫、日期 UTC 帶毫秒、version 1
        log.Opened();
        var root = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.Equal(new[] { "dismissed", "items", "lastSeen", "version" }, root.Select(p => p.Key));
        Assert.Equal(1, root["version"]!.GetValue<int>());
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", root["lastSeen"]!.GetValue<string>());
        var items = root["items"]!.AsArray();
        Assert.Equal(new[] { "announcement", "date", "id", "kind" }, items[0]!.AsObject().Select(p => p.Key));
        Assert.Equal(new[] { "body", "endsAt", "id", "level", "publishedAt", "server", "startsAt", "title", "url" }, items[0]!["announcement"]!.AsObject().Select(p => p.Key));
        Assert.Equal("2026-12-05T14:00:00.000Z", items[0]!["announcement"]!["startsAt"]!.GetValue<string>());
        Assert.Equal($"{day}T18:44:56.123Z", items[0]!["date"]!.GetValue<string>());
        Assert.Equal(new[] { "date", "detail", "id", "kind", "meetingId", "title" }, items[1]!.AsObject().Select(p => p.Key));
        Assert.Equal(JsonValueKind.Number, items[1]!["meetingId"]!.GetValueKind());
        // 寫出來的再讀一次一樣
        Assert.Equal(log.Items, new ActivityLog(file).Items);
    }

    /// <summary>簡體介面把伺服器給的繁體轉成簡體（M§123.2；字同 Mac 的 testPushFlagAndSimplified）</summary>
    [Fact]
    public void AnnouncementsInSimplifiedInterface()
    {
        L.UseSimplified(new Dictionary<string, string>());
        try
        {
            var item = new ActivityLog.Item("a", ActivityLog.Kind.Announcement, DateTimeOffset.UtcNow)
                { Announcement = Announcement("p") with { Title = "系統維護", Body = "錄音不受影響" } };
            Assert.Equal(("系统维护", "录音不受影响"), ActivityLog.Display(item, null));
        }
        finally { L.Use(null); }
    }

    [Fact]
    public void Display()
    {
        L.Use(null);
        var recorded = new ActivityLog.Item("1", ActivityLog.Kind.Recorded, DateTimeOffset.UtcNow) { MeetingId = 9, Title = "訪談", Detail = "meetingEnd" };
        Assert.Equal("錄音完成", ActivityLog.Display(recorded, null).Title);
        Assert.Equal("訪談\n會議結束，已自動停止", ActivityLog.Display(recorded, null).Detail);
        // 資料庫裡現在的那場：現在的標題、長度
        var meeting = new Meeting { Title = "改過名的訪談", DurationSeconds = 65 * 60 };
        Assert.Equal("改過名的訪談 · 1 小時 5 分鐘\n會議結束，已自動停止", ActivityLog.Display(recorded, meeting).Detail);
        var failed = new ActivityLog.Item("2", ActivityLog.Kind.TranscribeFailed, DateTimeOffset.UtcNow) { MeetingId = 9, Title = "訪談", Detail = "連不上" };
        Assert.Equal(("轉錄失敗", "訪談：連不上"), ActivityLog.Display(failed, null));
        var summarized = new ActivityLog.Item("3", ActivityLog.Kind.Summarized, DateTimeOffset.UtcNow) { MeetingId = 9, Title = "訪談", Detail = "2" };
        Assert.Equal(("會議紀錄整理好了", "訪談，有 2 題待確認"), ActivityLog.Display(summarized, null));
        var fallback = new ActivityLog.Item("4", ActivityLog.Kind.ServerFallback, DateTimeOffset.UtcNow) { MeetingId = 9, Title = "訪談" };
        Assert.Equal("拾音雲端忙碌中，已改在這台電腦轉錄", ActivityLog.Display(fallback, null, cloud: true).Title);
        var shared = new ActivityLog.Item("5", ActivityLog.Kind.Shared, DateTimeOffset.UtcNow) { Title = "週會", Detail = "王小明", ShareId = "x", Updated = true };
        Assert.Equal(("王小明分享了「週會」給你", "分享的內容更新了，可以再匯入一次"), ActivityLog.Display(shared, null));

        var maintenance = Announcement("m") with { Level = ActivityLog.Level.Maintenance, Body = "\n第一段\n第二段" };
        Assert.Equal("第一段", ActivityLog.Summary(maintenance));
        var start = new DateTimeOffset(new DateTime(2026, 12, 5, 22, 0, 0, DateTimeKind.Local));
        maintenance = maintenance with { StartsAt = start, EndsAt = start.AddHours(4) };
        Assert.Equal("維護時間：12/5 22:00～12/6 02:00\n第一段", ActivityLog.Summary(maintenance));
        Assert.Equal("第一段", ActivityLog.Summary(maintenance with { Level = ActivityLog.Level.Info }));
        var item = new ActivityLog.Item("6", ActivityLog.Kind.Announcement, DateTimeOffset.UtcNow) { Announcement = maintenance };
        Assert.Equal((maintenance.Title, "維護時間：12/5 22:00～12/6 02:00\n第一段"), ActivityLog.Display(item, null));

        var now = new DateTimeOffset(new DateTime(2026, 12, 2, 15, 0, 0, DateTimeKind.Local));
        Assert.Equal("剛剛", ActivityLog.When(now.AddSeconds(-30), now));
        Assert.Equal("5 分鐘前", ActivityLog.When(now.AddMinutes(-5), now));
        Assert.Equal("2 小時前", ActivityLog.When(now.AddHours(-2), now));
        Assert.Equal("昨天", ActivityLog.When(now.AddDays(-1), now));
        Assert.Equal("11/28", ActivityLog.When(now.AddDays(-4), now));
        Assert.Equal("2025/12/1", ActivityLog.When(new DateTimeOffset(new DateTime(2025, 12, 1, 9, 0, 0, DateTimeKind.Local)), now));
    }
}
