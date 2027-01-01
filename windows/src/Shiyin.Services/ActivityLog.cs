using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>
/// 動態（R146、M§123.1、design-windows §11.73，同 Mac 的 ActivityLog）：這台的事（錄音、轉錄、整理完成…）和登入的伺服器發的公告，新的在前。
/// 存在 SHIYIN_HOME\activity.json（D234，不進資料庫），格式同 Mac（Mac 寫的檔讀得懂、反過來也是）；檔案不在、讀不了、格式不對都當成空的。
/// 錄音存好是在背景執行緒寫的：裡面上鎖，改了發 <see cref="Changed"/>（在改的那條執行緒上）
/// </summary>
public sealed partial class ActivityLog
{
    /// <summary>DownloadFailed：從網址匯入的下載失敗（R156.7）；新的加在最後（存的是 KindNames 的名字，順序對應）</summary>
    public enum Kind { Recorded, Transcribed, TranscribeFailed, Draft, Summarized, SummarizeFailed, ServerFallback, Shared, Announcement, DownloadFailed }

    public enum Level { Info, Maintenance, Important }

    /// <summary>伺服器的公告（M§123.2）。Server：伺服器的 key（同雲端紀錄的帳號：網址＋信箱，CloudRecords.AccountKey）；Url 只留 https://</summary>
    public sealed record Announcement(string Server, string Id, Level Level, string Title, string Body, string? Url,
        DateTimeOffset? PublishedAt, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt)
    {
        public string Key => $"{Server} {Id}";
    }

    /// <summary>
    /// 一條動態。Date：這台收到、發生的時間（排序、算有沒有看過都用它）；Title：當時的會議標題（會議刪了才用，平常顯示現在的標題），
    /// 分享的是分享的標題；Detail：錯誤的第一行、待確認幾題、自動停止的原因（idle、timer、meetingEnd）、分享的人；Updated：分享的內容更新了
    /// </summary>
    public sealed record Item(string Id, Kind Kind, DateTimeOffset Date)
    {
        public long? MeetingId { get; init; }
        public string? Title { get; init; }
        public string? Detail { get; init; }
        public string? ShareId { get; init; }
        public bool? Updated { get; init; }
        public Announcement? Announcement { get; init; }
    }

    public const int MaxItems = 200;
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    readonly string file;
    readonly object gate = new();
    List<Item> items = [];
    DateTimeOffset? lastSeen;
    /// <summary>刪掉的公告（key）：之後拿到同一則不再加</summary>
    readonly List<string> dismissed = [];

    /// <summary>動態改了（加、刪、看過、公告）</summary>
    public event Action? Changed;

    public ActivityLog(string file)
    {
        this.file = file;
        Load();
    }

    public IReadOnlyList<Item> Items { get { lock (gate) return [.. items]; } }

    /// <summary>上次打開動態的時間；沒打開過是 null</summary>
    public DateTimeOffset? LastSeen { get { lock (gate) return lastSeen; } }

    /// <summary>紅點：有比上次打開晚的</summary>
    public bool HasUnseen { get { lock (gate) return items.Any(Unseen); } }

    bool Unseen(Item item) => lastSeen is not { } seen || item.Date > seen;

    /// <summary>現在，截到毫秒（存檔只存到毫秒：存讀前後一樣，看過的比較不會差一點點）</summary>
    static DateTimeOffset Now() => DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    static string NewId() => Guid.NewGuid().ToString("D").ToUpperInvariant();

    // MARK: 這台的事

    /// <summary>錄音存好、排了轉錄（reason：idle、timer、meetingEnd 是自動停止的原因；brief 是太短、放到垃圾桶的，沒有排轉錄）</summary>
    public void Recorded(long meetingId, string title, string? reason) =>
        Add(new Item(NewId(), Kind.Recorded, Now()) { MeetingId = meetingId, Title = title, Detail = reason });

    public void JobFinished(Kind kind, long meetingId, string title, string? detail = null) =>
        Add(new Item(NewId(), kind, Now()) { MeetingId = meetingId, Title = title, Detail = detail });

    public void ServerFallback(long meetingId, string title) =>
        Add(new Item(NewId(), Kind.ServerFallback, Now()) { MeetingId = meetingId, Title = title });

    /// <summary>有人分享了會議：同一場分享只留最新的一條</summary>
    public void Shared(string id, string title, string from, bool updated)
    {
        lock (gate)
        {
            items.RemoveAll(i => i.Kind == Kind.Shared && i.ShareId == id);
            items.Insert(0, new Item(NewId(), Kind.Shared, Now()) { Title = title, Detail = from, ShareId = id, Updated = updated });
            Save();
        }
        Changed?.Invoke();
    }

    void Add(Item item)
    {
        lock (gate)
        {
            items.Insert(0, item);
            Save();
        }
        Changed?.Invoke();
    }

    // MARK: 看過、刪除

    /// <summary>打開動態：回傳這次算新的那幾條（照樣標著），之後都算看過</summary>
    public HashSet<string> Opened()
    {
        HashSet<string> unseen;
        lock (gate)
        {
            unseen = [.. items.Where(Unseen).Select(i => i.Id)];
            lastSeen = Now();
            Save();
        }
        Changed?.Invoke();
        return unseen;
    }

    public void Delete(string id)
    {
        lock (gate)
        {
            var index = items.FindIndex(i => i.Id == id);
            if (index < 0) return;
            if (items[index].Announcement is { } announcement) Dismiss(announcement.Key);
            items.RemoveAt(index);
            Save();
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        lock (gate)
        {
            foreach (var item in items) if (item.Announcement is { } announcement) Dismiss(announcement.Key);
            items = [];
            Save();
        }
        Changed?.Invoke();
    }

    void Dismiss(string key)
    {
        dismissed.Remove(key);
        dismissed.Add(key);
        if (dismissed.Count > MaxItems) dismissed.RemoveRange(0, dismissed.Count - MaxItems);
    }

    // MARK: 公告（M§123.2）

    /// <summary>
    /// 這次從伺服器拿到的公告（已經檢查過，新的在前）放進動態：新的加（刪過的不加）、改了的更新（時間不變、不算新的）、沒拿到的拿掉、
    /// 別台伺服器的拿掉；server 是 null（沒登入）時拿掉所有公告。回傳新加的（跳通知用）
    /// </summary>
    public List<Item> MergeAnnouncements(IReadOnlyList<Announcement> list, string? server)
    {
        var added = new List<Item>();
        bool changed;
        lock (gate)
        {
            var next = new List<Item>(items);
            var incoming = new Dictionary<string, Announcement>();
            foreach (var announcement in list) incoming.TryAdd(announcement.Key, announcement);
            next.RemoveAll(i => i.Announcement is { } a && (a.Server != server || !incoming.ContainsKey(a.Key)));
            var now = Now();
            foreach (var announcement in list.Where(a => a.Server == server))
            {
                var index = next.FindIndex(i => i.Announcement?.Key == announcement.Key);
                if (index >= 0) next[index] = next[index] with { Announcement = announcement };
                else if (!dismissed.Contains(announcement.Key) && !added.Any(i => i.Announcement?.Key == announcement.Key))
                    added.Add(new Item("announcement " + announcement.Key, Kind.Announcement, now) { Announcement = announcement });
            }
            next.InsertRange(0, added);
            changed = !next.SequenceEqual(items);
            if (changed)
            {
                items = next;
                Save();
            }
        }
        if (changed) Changed?.Invoke();
        return added;
    }

    // MARK: 檔案（格式同 Mac：{"version": 1, "lastSeen", "dismissed": [], "items": []}，鍵照字母排）

    static readonly string[] KindNames = ["recorded", "transcribed", "transcribeFailed", "draft", "summarized", "summarizeFailed", "serverFallback", "shared", "announcement", "downloadFailed"];
    static readonly string[] LevelNames = ["info", "maintenance", "important"];

    public static string KindName(Kind kind) => KindNames[(int)kind];
    public static string LevelName(Level level) => LevelNames[(int)level];

    static Kind? ParseKind(string? name) => Array.IndexOf(KindNames, name) is var i and >= 0 ? (Kind)i : null;
    public static Level? ParseLevel(string? name) => Array.IndexOf(LevelNames, name) is var i and >= 0 ? (Level)i : null;

    void Load()
    {
        JsonObject? root;
        try { root = JsonNode.Parse(File.ReadAllBytes(file)) as JsonObject; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return; }
        if (root is null) return;
        lock (gate)
        {
            lastSeen = ParseDate(Str(root["lastSeen"]));
            if (root["dismissed"] is JsonArray keys) dismissed.AddRange(keys.Select(Str).OfType<string>());
            // 一條讀不懂（之後的版本多了種類）就略過那一條，不要整份當成壞掉
            items = root["items"] is JsonArray list ? list.Select(ReadItem).OfType<Item>().ToList() : [];
            Prune();
        }
    }

    static string? Str(JsonNode? value) => value is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    /// <summary>有這個鍵但型別不對：這一條讀不懂（同 Mac 的 Codable）；沒有、null 是沒有</summary>
    sealed class Malformed : Exception;

    static string? OptionalString(JsonObject o, string key) =>
        o[key] is null ? null : Str(o[key]) ?? throw new Malformed();

    static DateTimeOffset? OptionalDate(JsonObject o, string key) =>
        o[key] is null ? null : ParseDate(Str(o[key])) ?? throw new Malformed();

    static Item? ReadItem(JsonNode? node)
    {
        if (node is not JsonObject o || Str(o["id"]) is not { } id || ParseKind(Str(o["kind"])) is not { } kind || ParseDate(Str(o["date"])) is not { } date) return null;
        try
        {
            long? meetingId = null;
            if (o["meetingId"] is JsonValue m)
                meetingId = m.GetValueKind() == JsonValueKind.Number && m.TryGetValue<long>(out var value) ? value : throw new Malformed();
            else if (o["meetingId"] is not null) throw new Malformed();
            bool? updated = o["updated"] switch
            {
                null => null,
                JsonValue u when u.GetValueKind() is JsonValueKind.True or JsonValueKind.False => u.GetValue<bool>(),
                _ => throw new Malformed(),
            };
            Announcement? announcement = null;
            if (o["announcement"] is JsonObject a)
            {
                if (Str(a["server"]) is not { } server || Str(a["id"]) is not { } announcementId || ParseLevel(Str(a["level"])) is not { } level
                    || Str(a["title"]) is not { } title || Str(a["body"]) is not { } body) throw new Malformed();
                announcement = new Announcement(server, announcementId, level, title, body, OptionalString(a, "url"),
                    OptionalDate(a, "publishedAt"), OptionalDate(a, "startsAt"), OptionalDate(a, "endsAt"));
            }
            else if (o["announcement"] is not null) throw new Malformed();
            return new Item(id, kind, date)
            {
                MeetingId = meetingId, Title = OptionalString(o, "title"), Detail = OptionalString(o, "detail"), ShareId = OptionalString(o, "shareId"),
                Updated = updated, Announcement = announcement,
            };
        }
        catch (Exception e) when (e is Malformed or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>先寫暫存檔再換名；寫不進去只記 log（動態只是提示，不影響其他功能）</summary>
    void Save()
    {
        Prune();
        var root = new JsonObject
        {
            ["dismissed"] = new JsonArray([.. dismissed.Select(k => (JsonNode)k)]),
            ["items"] = new JsonArray([.. items.Select(WriteItem)]),
        };
        if (lastSeen is { } seen) root["lastSeen"] = DateString(seen);
        root["version"] = 1;
        try
        {
            var temp = file + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(Options));
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"activity save failed: {e.GetType().Name}"); }
    }

    static readonly JsonSerializerOptions Options = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>沒有的欄位不寫；鍵照字母排（同 Mac 的 .sortedKeys）</summary>
    static JsonNode WriteItem(Item item)
    {
        var o = new JsonObject();
        if (item.Announcement is { } a)
        {
            var announcement = new JsonObject { ["body"] = a.Body };
            if (a.EndsAt is { } ends) announcement["endsAt"] = DateString(ends);
            announcement["id"] = a.Id;
            announcement["level"] = LevelName(a.Level);
            if (a.PublishedAt is { } published) announcement["publishedAt"] = DateString(published);
            announcement["server"] = a.Server;
            if (a.StartsAt is { } starts) announcement["startsAt"] = DateString(starts);
            announcement["title"] = a.Title;
            if (a.Url is { } url) announcement["url"] = url;
            o["announcement"] = announcement;
        }
        o["date"] = DateString(item.Date);
        if (item.Detail is { } detail) o["detail"] = detail;
        o["id"] = item.Id;
        o["kind"] = KindName(item.Kind);
        if (item.MeetingId is { } meetingId) o["meetingId"] = meetingId;
        if (item.ShareId is { } shareId) o["shareId"] = shareId;
        if (item.Title is { } title) o["title"] = title;
        if (item.Updated is { } updated) o["updated"] = updated;
        return o;
    }

    /// <summary>最近 200 條、30 天內的</summary>
    void Prune()
    {
        var cutoff = DateTimeOffset.UtcNow - MaxAge;
        if (items.Count <= MaxItems && items.All(i => i.Date >= cutoff)) return;
        items = items.Where(i => i.Date >= cutoff).Take(MaxItems).ToList();
    }

    // MARK: 日期（ISO 8601：要有時間和時區，可以有小數秒；同 Mac 的 ISO8601DateFormatter .withInternetDateTime）

    [GeneratedRegex(@"^([0-9]{4})-([0-9]{2})-([0-9]{2})T([0-9]{2}):([0-9]{2}):([0-9]{2})(?:\.([0-9]+))?(Z|[+-][0-9]{2}:[0-9]{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDate();

    /// <summary>只有日期（2026-12-31）、沒有時區、解不開都是 null（DateTimeOffset.TryParse 會收只有日期的，不能用）</summary>
    public static DateTimeOffset? ParseDate(string? text)
    {
        if (text is null || IsoDate().Match(text) is not { Success: true } m) return null;
        int Part(int i) => int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture);
        try
        {
            var zone = m.Groups[8].Value;
            var offset = zone == "Z" ? TimeSpan.Zero
                : (zone[0] == '-' ? -1 : 1) * new TimeSpan(int.Parse(zone[1..3], CultureInfo.InvariantCulture), int.Parse(zone[4..6], CultureInfo.InvariantCulture), 0);
            var date = new DateTimeOffset(Part(1), Part(2), Part(3), Part(4), Part(5), Part(6), offset);
            // 小數秒：最多到 100 奈秒（.NET 的 tick），多的捨去
            var fraction = m.Groups[7].Value;
            if (fraction.Length > 0) date = date.AddTicks(long.Parse(fraction.PadRight(7, '0')[..7], CultureInfo.InvariantCulture));
            return date;
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>寫進檔案的日期：UTC、毫秒（2026-12-02T02:44:56.123Z，同 Mac）</summary>
    public static string DateString(DateTimeOffset date) => date.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    // MARK: 顯示的字（同 Mac 的 ActivityLog.Item.display，字同系統通知）

    /// <summary>動態的時間：「剛剛」「5 分鐘前」「昨天」「12/1」（照這台電腦的時區算哪一天）</summary>
    public static string When(DateTimeOffset date, DateTimeOffset? now = null)
    {
        var current = now ?? DateTimeOffset.Now;
        var ago = current - date;
        if (ago < TimeSpan.FromSeconds(60)) return L.T("剛剛");
        var day = date.ToLocalTime().Date;
        var today = current.ToLocalTime().Date;
        if (day == today) return ago.TotalMinutes < 60 ? L.F("%lld 分鐘前", (long)ago.TotalMinutes) : L.F("%lld 小時前", (long)ago.TotalHours);
        if (day == today.AddDays(-1)) return L.T("昨天");
        var local = date.ToLocalTime();
        if (local.Year == current.ToLocalTime().Year) return $"{local.Month}/{local.Day}";  // l10n-skip
        return L.English ? $"{local.Month}/{local.Day}/{local.Year}" : $"{local.Year}/{local.Month}/{local.Day}";  // l10n-skip
    }

    /// <summary>標題、說明。meeting：資料庫裡現在的那場（刪了是 null，用存的標題）；cloud：登入的是拾音雲端（伺服器改本機的字）</summary>
    public static (string Title, string Detail) Display(Item item, Meeting? meeting, bool cloud = false)
    {
        var name = meeting?.DisplayTitle ?? item.Title ?? "";
        switch (item.Kind)
        {
            case Kind.Recorded:
                var duration = meeting?.DurationSeconds is int seconds ? L.Ui(TimeFormat.Duration(seconds, MeetingLanguages.Interface)) : "";
                var detail = string.Join(" · ", new[] { name, duration }.Where(s => s.Length > 0));
                var reason = item.Detail switch
                {
                    "idle" => L.T("30 分鐘沒有人說話，已自動停止"),
                    "timer" => L.T("已到設定的時間，自動停止"),
                    "meetingEnd" => L.T("會議結束，已自動停止"),
                    "brief" => L.T("不到 1 分鐘就結束了，已移到垃圾桶"),   // 自動開始的（R184.4）
                    _ => null,
                };
                return (L.T("錄音完成"), reason is null ? detail : detail + "\n" + reason);
            case Kind.Transcribed:
                return (L.T("轉錄完成"), name);
            case Kind.TranscribeFailed:
                return (L.T("轉錄失敗"), item.Detail is { } error ? L.F("%@：%@", name, error) : name);
            case Kind.Draft:
                return (L.T("會議紀錄草稿好了"), name);
            case Kind.Summarized:
                var count = int.TryParse(item.Detail, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
                return (L.T("會議紀錄整理好了"), count > 0 ? L.F("%@，有 %lld 題待確認", name, (long)count) : name);
            case Kind.SummarizeFailed:
                return (L.T("整理失敗"), item.Detail is { } failure ? L.F("%@：%@", name, failure) : name);
            case Kind.DownloadFailed:
                return (L.T("下載失敗"), item.Detail is { } downloadError ? L.F("%@：%@", name, downloadError) : name);
            case Kind.ServerFallback:
                // 拾音雲端用中性的說法（R164；顯示時才組字，不知道當時有沒有網路）
                return (cloud ? L.T("拾音雲端忙碌中，已改在這台電腦轉錄") : L.T("企業伺服器連不上，已改在這台電腦轉錄"), name);
            case Kind.Shared:
                return (L.F("%@分享了「%@」給你", item.Detail ?? "", item.Title ?? ""),
                    item.Updated == true ? L.T("分享的內容更新了，可以再匯入一次") : L.T("在側欄的「與我分享」匯入"));
            default:
                return item.Announcement is { } announcement ? (L.Ui(announcement.Title), Summary(announcement)) : ("", "");
        }
    }

    /// <summary>維護時間「12/5 22:00～12/6 02:00」（照這台電腦的時區；沒有時間是 null）</summary>
    public static string? Window(Announcement announcement)
    {
        if (announcement.StartsAt is null && announcement.EndsAt is null) return null;
        static string Format(DateTimeOffset? date)
        {
            if (date?.ToLocalTime() is not { } local) return "";
            var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
            return L.English ? $"{local.Month}/{local.Day}, {time}" : $"{local.Month}/{local.Day} {time}";  // l10n-skip
        }
        return L.F("維護時間：%@", Format(announcement.StartsAt) + "～" + Format(announcement.EndsAt));  // l10n-skip：「～」
    }

    /// <summary>清單、通知上的說明：維護的先寫時間，再接內容的第一段</summary>
    public static string Summary(Announcement announcement)
    {
        // 空白的行（空格、全形空格、tab，同 Mac 的 .whitespaces）略過
        static bool Blank(string line) => line.All(c => c == '\t' || char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator);
        // 伺服器給的中文是繁體，簡體介面轉成簡體（M§123.2）
        var first = L.Ui(announcement.Body).Split('\n').FirstOrDefault(line => !Blank(line)) ?? "";
        var window = announcement.Level == Level.Maintenance ? Window(announcement) : null;
        return string.Join("\n", new[] { window, first }.Where(s => !string.IsNullOrEmpty(s)));
    }
}
