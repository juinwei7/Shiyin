using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shiyin.Services;

/// <summary>
/// 伺服器的公告（R146.5、M§123.2、design-windows §11.73，同 Mac 的 ActivityLog.refreshAnnouncements、parseAnnouncements）：
/// 跟登入的公司伺服器或拾音雲端拿 GET /api/v1/announcements，檢查過放進動態；新的發 <see cref="Arrived"/>（App 跳 toast，一次最多 3 則）
/// </summary>
public sealed class Announcements
{
    /// <summary>一次拿到很多則新的公告（例如第一次登入）時最多跳幾則通知，其他的只在動態裡</summary>
    public const int MaxNotifications = 3;
    public const int MaxCount = 50;
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(60);

    readonly EnterpriseServer server;
    readonly ActivityLog log;
    readonly object gate = new();
    DateTime lastFetch = DateTime.MinValue;
    bool fetching;
    (string? Key, bool SignedIn) known;

    /// <summary>新的公告（在拿公告的那條執行緒上觸發）</summary>
    public event Action<ActivityLog.Item>? Arrived;

    public Announcements(EnterpriseServer server, ActivityLog log)
    {
        this.server = server;
        this.log = log;
        known = (ServerKey, server.IsSignedIn);
    }

    /// <summary>目前登入的伺服器（網址＋信箱，同雲端紀錄的帳號）；沒登入是 null</summary>
    public string? ServerKey => server.SavedUrl is { } url && server.Account is { } account ? CloudRecords.AccountKey(url, account.Email) : null;

    /// <summary>
    /// 帳號可能變了（EnterpriseServer.Changed）：登入、登出、換伺服器、登入失效後重新登入時馬上拿一次，原本那台的公告拿掉。
    /// 其他的 Changed（logo、雲端的用量）不動
    /// </summary>
    public void AccountChanged()
    {
        var now = (ServerKey, server.IsSignedIn);
        lock (gate)
        {
            if (now == known) return;
            known = now;
        }
        _ = Refresh(force: true);
    }

    /// <summary>
    /// 跟登入的伺服器拿公告（啟動、回到前景、登入之後、每 15 分鐘）；60 秒內不重拿（force 不管）。沒登入時拿掉所有公告。
    /// 拿不到（連不上、伺服器錯誤）這次略過，動態不動；舊的伺服器回 404 當成沒有公告
    /// </summary>
    public async Task Refresh(bool force = false, CancellationToken cancel = default)
    {
        if (ServerKey is not { } key)
        {
            log.MergeAnnouncements([], null);
            return;
        }
        lock (gate)
        {
            if (!server.IsSignedIn || fetching || (!force && DateTime.UtcNow - lastFetch < MinInterval)) return;
            fetching = true;
            lastFetch = DateTime.UtcNow;
        }
        try
        {
            var (status, body, _) = await server.Call(HttpMethod.Get, "api/v1/announcements", timeout: TimeSpan.FromSeconds(15), cancel: cancel, expireOnForbidden: false);
            // 中途登出、換了帳號：這次的不算
            if (ServerKey != key) return;
            List<ActivityLog.Announcement> list;
            switch (status)
            {
                case 200: list = Parse(body, key); break;
                case 404: list = []; break;
                default: return;
            }
            var added = log.MergeAnnouncements(list, key);
            foreach (var item in added.Take(MaxNotifications)) Arrived?.Invoke(item);
        }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException or IOException)
        {
            Log.Info($"announcements failed: {(e as EnterpriseException)?.Kind.ToString() ?? e.GetType().Name}");
        }
        finally
        {
            lock (gate) fetching = false;
        }
    }

    // MARK: 檢查（M§123.2，Mac 同一個規則，測試資料 shared/fixtures/announcements.json）

    /// <summary>
    /// id、title 去掉頭尾空白後是空的略過；id 超過 100 字略過；title 超過 200 字、body 超過 4000 字截斷（UTF-16）；url 不是 https:// 的丟掉；
    /// level 只認 info、maintenance、important；日期要有時間和時區；同一個 id 只留第一則；最多 50 則。格式不對是空的
    /// </summary>
    public static List<ActivityLog.Announcement> Parse(string json, string server)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException) { return []; }
        var result = new List<ActivityLog.Announcement>();
        if ((root as JsonObject)?["announcements"] is not JsonArray list) return result;
        foreach (var node in list)
        {
            if (result.Count >= MaxCount) break;
            if (node is not JsonObject entry) continue;
            var id = (Str(entry["id"]) ?? "").Trim();
            var title = (Str(entry["title"]) ?? "").Trim();
            if (id.Length == 0 || id.Length > 100 || title.Length == 0 || result.Any(a => a.Id == id)) continue;
            var body = (Str(entry["body"]) ?? "").Trim();
            var url = Str(entry["url"]) is { } link && link.StartsWith("https://", StringComparison.Ordinal) && Uri.TryCreate(link, UriKind.Absolute, out _) ? link : null;
            result.Add(new ActivityLog.Announcement(server, id, ActivityLog.ParseLevel(Str(entry["level"])) ?? ActivityLog.Level.Info,
                Prefix(title, 200), Prefix(body, 4000), url,
                ActivityLog.ParseDate(Str(entry["publishedAt"])), ActivityLog.ParseDate(Str(entry["startsAt"])), ActivityLog.ParseDate(Str(entry["endsAt"]))));
        }
        return result;
    }

    /// <summary>前 n 個 UTF-16 單位（同 Mac）；切在代理對中間時少留那半個</summary>
    public static string Prefix(string text, int limit)
    {
        if (text.Length <= limit) return text;
        var cut = limit;
        if (char.IsHighSurrogate(text[cut - 1]) && char.IsLowSurrogate(text[cut])) cut--;
        return text[..cut];
    }

    static string? Str(JsonNode? value) => value is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
}
