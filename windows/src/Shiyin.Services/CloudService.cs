using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.LLM;
using Shiyin.Localization;

namespace Shiyin.Services;

/// <summary>
/// 拾音雲端（R136、M§109.1、design-windows §11.67，同 Mac 的 CloudService）：app 內建的網址。登入、轉錄、整理、分享都照企業伺服器的做法
/// （同一個 EnterpriseServer，D220）；還沒開放時介面上不出現雲端（R136.8）。DEBUG 用 --set cloudServerURL=&lt;網址&gt; 打開並指定網址
/// （EnterpriseServer.CloudDebugUrl）
/// </summary>
public static class CloudService
{
    /// <summary>雲端開放了沒：2026-12-14 起開放（6.1.0，R136.12）</summary>
    public static bool Released => true;
    /// <summary>伺服器專案的網址還沒定（Q8），先放這個</summary>
    public static readonly Uri DefaultUrl = new("https://shiyin-api.weibuilds.com/");
    /// <summary>DEBUG 的 --set cloudServerURL=&lt;網址&gt;（同 Mac 的 -cloudServerURL）</summary>
    public const string DebugUrlKey = "cloudServerURL";
    /// <summary>這台電腦的雲端服務算在哪個工作區（個人、團隊）：送給雲端的請求帶 X-Shiyin-Workspace</summary>
    public const string WorkspaceKey = "cloudWorkspace";
    /// <summary>舊用戶的「帳號」對話框跳過了（R136.4）</summary>
    public const string AccountPromptShownKey = "accountPromptShown";
    /// <summary>跳舊用戶的對話框（或走完引導）時拾音雲端開放了沒（R136.8，同 Mac 的 accountPromptCloud）</summary>
    public const string AccountPromptCloudKey = "accountPromptCloud";

    /// <summary>
    /// 舊用戶要不要跳「帳號」對話框（R136.4、R136.8、M§109.3）：完成過引導，而且還沒跳過，
    /// 或跳的時候雲端還沒開放、現在開放了（再跳一次）。有沒有登入、在不在錄音由呼叫的地方看
    /// </summary>
    public static bool ShouldPromptAccount(bool onboarded, bool shown, bool sawCloud, bool cloudAvailable) =>
        onboarded && (!shown || (!sawCloud && cloudAvailable));
}

/// <summary>雲端的帳號、方案、用量（GET /api/v1/account，M§109.2；同 Mac 的 CloudAccount）：只放記憶體</summary>
public sealed record CloudAccount(string Email, string Name, IReadOnlyList<CloudAccount.Workspace> Workspaces, string? CurrentWorkspace, string PlanId, string PlanName,
    string? ResetsAt, CloudAccount.Meter? TranscribeMinutes, CloudAccount.Meter? Summaries, string? PricingUrl, string? AccountUrl,
    CloudAccount.Meter? Records = null, string? RecordsExpiresAt = null, string? RecordsUrl = null)
{
    /// <summary>這個方案沒有雲端紀錄的空間（R144.10；Records 是位元組，Limit 0）：不給打開，已經打開的不再上傳</summary>
    public bool PlanHasNoRecords => Records?.Limit == 0;

    public sealed record Workspace(string Id, string Kind, string Name, string Role);

    /// <summary>這個月用了多少；Limit 是 null 表示不限</summary>
    public sealed record Meter(long Used, long? Limit);

    /// <summary>
    /// email 是空的、不是物件就是 null；工作區少了 id 的略過；數字是負的、不是整數的不算；連結不是 http(s) 的不用（規則同 Mac 的 CloudAccount.parse，
    /// 標準答案 server/cloud.json）
    /// </summary>
    public static CloudAccount? Parse(JsonNode? value)
    {
        if (value is not JsonObject json || Str(json["email"]) is not { Length: > 0 } email) return null;
        var workspaces = (json["workspaces"] as JsonArray ?? []).Select(item =>
            item is JsonObject o && Text(o["id"]) is { Length: > 0 } id
                ? new Workspace(id, Str(o["kind"]) ?? "personal", Str(o["name"]) ?? "", Str(o["role"]) ?? "member") : null).OfType<Workspace>().ToList();
        var plan = json["plan"] as JsonObject;
        var planId = Str(plan?["id"]) ?? "";
        var usage = json["usage"] as JsonObject;
        var links = json["links"] as JsonObject;
        return new CloudAccount(email, Str(json["name"]) ?? "", workspaces, Text(json["workspace"]), planId,
            Str(plan?["name"]) is { Length: > 0 } planName ? planName : planId, Str(usage?["resetsAt"]),
            MeterOf(usage?["transcribeMinutes"]), MeterOf(usage?["summaries"]), Link(links?["pricing"]), Link(links?["account"]),
            MeterOf(usage?["records"]), Str((usage?["records"] as JsonObject)?["expiresAt"]), Link(links?["records"]));
    }

    static string? Str(JsonNode? value) => value is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    /// <summary>字串，或數字（id 可能是數字，同 Mac 的 NSNumber.stringValue）；true、false 不算</summary>
    static string? Text(JsonNode? value)
    {
        if (Str(value) is { } text) return text;
        if (value is not JsonValue v || v.GetValueKind() != JsonValueKind.Number || !v.TryGetValue<double>(out var d)) return null;
        return d == Math.Floor(d) && Math.Abs(d) < 1e15 ? ((long)d).ToString(CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture);
    }

    /// <summary>不是負的整數（true、false、小數不算）</summary>
    static long? Count(JsonNode? value)
    {
        if (value is not JsonValue v || v.GetValueKind() != JsonValueKind.Number || !v.TryGetValue<double>(out var d)) return null;
        if (!double.IsFinite(d) || d < 0 || d != Math.Floor(d) || d >= 1e12) return null;
        return (long)d;
    }

    static Meter? MeterOf(JsonNode? value) => value is JsonObject o && Count(o["used"]) is long used ? new Meter(used, Count(o["limit"])) : null;

    /// <summary>http(s) 而且有主機才用（javascript: 之類的不打開）；照伺服器給的字（同 Mac 的 absoluteString）</summary>
    static string? Link(JsonNode? value) =>
        Str(value) is { } text && Uri.TryCreate(text, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" && url.Host.Length > 0 ? text : null;

    /// <summary>現在算在哪個工作區的名字（個人的是「個人」）</summary>
    public string? WorkspaceName => CurrentWorkspace is { } id && Workspaces.FirstOrDefault(w => w.Id == id) is { } found
        ? found.Kind == "personal" ? L.T("個人") : found.Name : null;

    public bool Equals(CloudAccount? other) => other is not null && Email == other.Email && Name == other.Name && Workspaces.SequenceEqual(other.Workspaces)
        && CurrentWorkspace == other.CurrentWorkspace && PlanId == other.PlanId && PlanName == other.PlanName && ResetsAt == other.ResetsAt
        && TranscribeMinutes == other.TranscribeMinutes && Summaries == other.Summaries && PricingUrl == other.PricingUrl && AccountUrl == other.AccountUrl;

    public override int GetHashCode() => HashCode.Combine(Email, CurrentWorkspace, PlanId, Workspaces.Count);
}

/// <summary>
/// 轉錄、整理要不要用伺服器（R49.3、R136.5、R136.6，同 Mac 的 ServerUseToggles、applyEnterpriseDefaults）：公司、雲端共用。
/// 改成用伺服器時記住原本的本機引擎、整理工具，取消時改回去
/// </summary>
public static class ServerUse
{
    public const string LocalEngineKey = "accountLocalEngine";
    public const string PreviousProviderKey = "accountPreviousProvider";

    /// <summary>
    /// 登入公司後預設轉錄、整理都用它（R49.3）：設定頁的登入、加入連結共用；雲端不呼叫（R136.6：使用者自己選）。
    /// 公司關掉伺服器轉錄時轉錄留在這台電腦（R50.9）
    /// </summary>
    public static void ApplyCompanyDefaults(AppSettings settings, bool llm, bool transcription)
    {
        if (transcription) SetTranscription(settings, true);
        if (llm) SetSummarizer(settings, true);
    }

    /// <summary>
    /// 登入之後（設定頁、引導、對話框的登入、加入連結、DEBUG 的 enterprise login 共用）：公司照 R49.3 預設轉錄、整理都用公司的；
    /// 雲端轉錄留在這台電腦、整理不動（R136.6：使用者自己選），拿一次帳號資料
    /// </summary>
    public static void AfterSignIn(AppSettings settings, EnterpriseServer server)
    {
        if (server.Kind == EnterpriseKind.Company) ApplyCompanyDefaults(settings, server.Account?.Llm == true, server.Transcribes);
        else
        {
            settings.NotifySummarizerChanged();
            _ = server.RefreshCloudAccount(force: true);
        }
    }

    public static bool UsesServerTranscription(AppSettings settings) => settings.TranscriptionEngine == "server";

    public static void SetTranscription(AppSettings settings, bool useServer)
    {
        var engine = settings.String(AppSettings.TranscriptionEngineKey);
        if (useServer)
        {
            if (engine is { Length: > 0 } local && local != "server") settings.Set(LocalEngineKey, local);
            // 沒選過引擎（照預設）不記，改回時回到預設（簡體的人是 Qwen3-ASR，M§138.1）；也不留之前記的舊值
            else if (engine is not "server") settings.Remove(LocalEngineKey);
            settings.Set(AppSettings.TranscriptionEngineKey, "server");
        }
        else if (settings.String(LocalEngineKey) is { Length: > 0 } local && local != "server") settings.Set(AppSettings.TranscriptionEngineKey, local);
        else settings.Remove(AppSettings.TranscriptionEngineKey);
    }

    public static void SetSummarizer(AppSettings settings, bool useServer)
    {
        var enterprise = LLMProvider.Enterprise.Code();
        var provider = settings.String(AppSettings.ProviderKey);
        if (useServer)
        {
            if (provider is { Length: > 0 } previous && previous != enterprise) settings.Set(PreviousProviderKey, previous);
            settings.Set(AppSettings.ProviderKey, enterprise);
        }
        else if (settings.String(PreviousProviderKey) is { Length: > 0 } previous && previous != enterprise) settings.Set(AppSettings.ProviderKey, previous);
        else settings.Remove(AppSettings.ProviderKey);
        settings.NotifySummarizerChanged();
    }
}
