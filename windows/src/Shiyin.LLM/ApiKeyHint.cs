using Shiyin.Localization;

namespace Shiyin.LLM;

/// <summary>
/// 貼上的 API key 是不是貼錯家（R173、M§145）：同 Mac 的 APIKeyHint。
/// 只看 key 開頭的幾個字，在這台電腦上判斷：不送出、不寫 log；提示裡只有表上的開頭，沒有 key 其餘的內容。
/// </summary>
public static class ApiKeyHint
{
    /// <summary>
    /// 認得的一家。Provider 是 null：拾音沒有它自己的選項，只能用「OpenAI 相容 API」接；
    /// Host 是它的 API 的網域（選「OpenAI 相容 API」時拿來對網址，R173.3）
    /// </summary>
    public sealed record Service(string Prefix, string Name, LLMProvider? Provider, string Host)
    {
        /// <summary>這把 key 該存在哪個整理工具</summary>
        public LLMProvider Home => Provider ?? LLMProvider.OpenAICompatible;
    }

    /// <summary>開頭 → 哪一家（跟 Mac 的 APIKeyHint.table 同樣的列、同樣的順序，測試會比）。認不出的不提示（R173.2）；單純 sk- 開頭的不列</summary>
    public static readonly Service[] Table =
    [
        new("sk-ant-", "Anthropic", LLMProvider.Anthropic, "anthropic.com"),
        new("sk-proj-", "OpenAI", LLMProvider.OpenAI, "openai.com"),
        new("sk-svcacct-", "OpenAI", LLMProvider.OpenAI, "openai.com"),
        new("sk-admin-", "OpenAI", LLMProvider.OpenAI, "openai.com"),
        new("sk-or-", "OpenRouter", null, "openrouter.ai"),
        new("AIza", "Gemini", LLMProvider.Gemini, "generativelanguage.googleapis.com"),
        new("gsk_", "Groq", null, "groq.com"),
        new("xai-", "xAI", null, "x.ai"),
    ];

    /// <summary>這把 key 是哪一家的；認不出是 null。大小寫要一樣（AIza）</summary>
    public static Service? ServiceOfKey(string? key)
    {
        var trimmed = (key ?? "").Trim();
        return Table.FirstOrDefault(s => trimmed.StartsWith(s.Prefix, StringComparison.Ordinal));
    }

    /// <summary>網址是哪一家的；沒填、格式不對、本機、認不出是 null</summary>
    public static Service? ServiceOfUrl(string? baseUrl)
    {
        if (OpenAICompatibleApi.Normalized(baseUrl ?? "") is not { } url) return null;
        var host = url.IdnHost.ToLowerInvariant();
        return Table.FirstOrDefault(s => host == s.Host || host.EndsWith("." + s.Host, StringComparison.Ordinal));
    }

    /// <summary>Url 是 null：key 是別家的（R173.1、R173.4）；有值：選「OpenAI 相容 API」，key 是一家的、網址是另一家的（R173.3）</summary>
    public sealed record Mismatch(Service Key, LLMProvider Selected, Service? Url);

    public static Mismatch? Check(string? key, LLMProvider provider, string? baseUrl)
    {
        if (ServiceOfKey(key) is not { } service) return null;
        switch (provider)
        {
            case LLMProvider.Anthropic or LLMProvider.OpenAI or LLMProvider.Gemini:
                return service.Provider == provider ? null : new Mismatch(service, provider, null);
            case LLMProvider.OpenAICompatible:
                return ServiceOfUrl(baseUrl) is { } target && target.Name != service.Name ? new Mismatch(service, provider, target) : null;
            default:
                return null;
        }
    }

    /// <summary>欄位下面的提示；沒有問題是 null</summary>
    public static string? Message(string? key, LLMProvider provider, string? baseUrl)
    {
        if (Check(key, provider, baseUrl) is not { } found) return null;
        var service = found.Key;
        if (found.Url is { } target)
            return L.F("這把看起來是 %@ 的 key（%@ 開頭），網址卻是 %@ 的。", service.Name, service.Prefix, target.Name);
        return service.Provider is null
            ? L.F("這把看起來是 %@ 的 key（%@ 開頭），現在選的是 %@。%@ 要選「OpenAI 相容 API」。", service.Name, service.Prefix, found.Selected.Label(), service.Name)
            : L.F("這把看起來是 %@ 的 key（%@ 開頭），現在選的是 %@。", service.Name, service.Prefix, found.Selected.Label());
    }

    /// <summary>換整理工具時，欄位裡還沒存的 key 要不要留著（R173.5）：換到這把 key 那一家才留，其他照舊不放回去</summary>
    public static bool Keeps(string? key, LLMProvider provider) => ServiceOfKey(key)?.Home == provider;
}
