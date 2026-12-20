using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.Localization;

namespace Shiyin.Model;

/// <summary>
/// 拾音雲端的 403 quota_exceeded（R136.7、M§109.2、§109.4，同 Mac 的 EnterpriseServer.Quota）：哪一項、用了多少、上限、哪天重算。
/// 轉錄（Services 的 EnterpriseException）、整理（LLM 的 ApiRequest.ServerError）都用，所以放在 Core
/// </summary>
public sealed record CloudQuota(string Limit, long? Used, long? Max, string? ResetsAt, string Message, Uri? Url = null)
{
    /// <summary>
    /// error 物件（{"kind": "quota_exceeded", "message", "limit", "used", "max", "resetsAt", "url"}）；數字是負的、太大、不是數字（true、字串）就當成沒有；
    /// url（處理的網頁，電腦數超過時是官網的「已登入的電腦」）不是 http(s) 的不用
    /// </summary>
    public static CloudQuota Parse(JsonObject? error)
    {
        static long? Count(JsonNode? value)
        {
            if (value is not JsonValue v || v.GetValueKind() != JsonValueKind.Number || !v.TryGetValue<double>(out var d)) return null;
            if (!double.IsFinite(d) || d < 0 || d >= 1e12) return null;
            return (long)Math.Truncate(d);
        }
        static string? Text(JsonNode? value) => value is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
        var url = Uri.TryCreate(Text(error?["url"]), UriKind.Absolute, out var link) && link.Scheme is "http" or "https" ? link : null;
        return new CloudQuota(Text(error?["limit"]) ?? "", Count(error?["used"]), Count(error?["max"]), Text(error?["resetsAt"]), Text(error?["message"]) ?? "", url);
    }

    /// <summary>登入時電腦數超過方案（M§109.2）：登入那一列放「管理已登入的電腦…」打開它</summary>
    public Uri? DevicesPage => Limit == "devices" ? Url : null;

    /// <summary>R136.7 的字：認得的項目自己組（用了多少、哪天重算），其他用伺服器的訊息</summary>
    public string Text
    {
        get
        {
            var day = ResetsAt is { } stamp ? DateText.ServerDay(stamp) : null;
            switch (Limit)
            {
                case "transcribeMinutes":
                    if (Used is long used && Max is long max && day is not null)
                        return L.F("這個月的雲端轉錄用完了（%lld／%lld 分鐘，%@ 重算）。可以升級方案，或改在這台電腦轉錄。", used, max, day);
                    return L.T("這個月的雲端轉錄用完了。可以升級方案，或改在這台電腦轉錄。");
                case "summaries":
                    if (Used is long usedSummaries && Max is long maxSummaries && day is not null)
                        return L.F("這個月的雲端整理用完了（%lld／%lld 次，%@ 重算）。可以升級方案，或改用其他整理工具。", usedSummaries, maxSummaries, day);
                    return L.T("這個月的雲端整理用完了。可以升級方案，或改用其他整理工具。");
                case "maxMeetingMinutes":
                    if (Max is long minutes) return L.F("這場會議比方案的單場上限（%lld 分鐘）長。可以升級方案，或改在這台電腦轉錄。", minutes);
                    return L.T("這場會議比方案的單場上限長。可以升級方案，或改在這台電腦轉錄。");
                // 有網頁才用自己的字（按鈕在旁邊）；舊的伺服器只有訊息，網址寫在訊息裡
                case "devices" when Url is not null:
                    if (Max is long computers) return L.F("你的方案最多 %lld 台電腦同時登入，已經滿了。先在「已登入的電腦」登出一台，再回來登入。", computers);
                    return L.T("同時登入的電腦已經滿了。先在「已登入的電腦」登出一台，再回來登入。");
                default:
                    return Message.Length == 0 ? L.T("拾音雲端的額度用完了。可以升級方案。") : Message;
            }
        }
    }
}
