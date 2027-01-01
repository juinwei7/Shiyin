using System.Text.RegularExpressions;
using Shiyin.LLM;
using Xunit;

namespace Shiyin.Tests;

/// <summary>API key 貼錯家的提醒（R173、M§145）：表跟 Mac 的 APIKeyHint.table 一樣，案例同 Mac 的 APIKeyHintTests</summary>
public sealed class ApiKeyHintTests
{
    static readonly LLMProvider[] WithKey = [LLMProvider.Anthropic, LLMProvider.OpenAI, LLMProvider.Gemini, LLMProvider.OpenAICompatible];
    const string Groq = "https://api.groq.com/openai/v1";

    static string? Message(string key, LLMProvider provider, string url = "") => ApiKeyHint.Message(key, provider, url);

    /// <summary>每一列的開頭、名稱、整理工具、網域、順序都跟 Mac 一樣</summary>
    [Fact]
    public void TableMatchesMac()
    {
        // Windows 的 git 取出 .swift 時換行是 CRLF，正規表示式照 LF 寫
        var swift = File.ReadAllText(Path.Combine(Golden.Root, "..", "..", "Sources", "Shiyin", "Notes", "APIKeyHint.swift")).Replace("\r\n", "\n");
        var rows = Regex.Matches(swift, "Service\\(prefix: \"([^\"]+)\", name: \"([^\"]+)\", provider: (nil|\\.[A-Za-z]+), host: \"([^\"]+)\"\\)")
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value == "nil" ? null : m.Groups[3].Value[1..], m.Groups[4].Value))
            .ToArray();
        Assert.NotEmpty(rows);
        // 表以外沒有別的 Service(…)（多一列、少一列、寫成兩行都會在這裡不相等）
        Assert.Equal(Regex.Matches(swift, @"Service\(prefix:").Count, rows.Length);
        Assert.Equal(rows, ApiKeyHint.Table.Select(s => (s.Prefix, s.Name, s.Provider?.Code(), s.Host)).ToArray());
    }

    [Fact]
    public void KeyFromAnotherNamedService()
    {
        Assert.Equal("這把看起來是 Anthropic 的 key（sk-ant- 開頭），現在選的是 OpenAI API。", Message("sk-ant-api03-abcdef", LLMProvider.OpenAI));
        Assert.Equal("這把看起來是 Anthropic 的 key（sk-ant- 開頭），現在選的是 Gemini API。", Message("sk-ant-api03-abcdef", LLMProvider.Gemini));
        Assert.Equal("這把看起來是 OpenAI 的 key（sk-proj- 開頭），現在選的是 Anthropic API。", Message("sk-proj-abcdef", LLMProvider.Anthropic));
        Assert.Equal("這把看起來是 OpenAI 的 key（sk-svcacct- 開頭），現在選的是 Gemini API。", Message("sk-svcacct-abcdef", LLMProvider.Gemini));
        Assert.Equal("這把看起來是 OpenAI 的 key（sk-admin- 開頭），現在選的是 Anthropic API。", Message("sk-admin-abcdef", LLMProvider.Anthropic));
        Assert.Equal("這把看起來是 Gemini 的 key（AIza 開頭），現在選的是 OpenAI API。", Message("AIzaSyabcdef", LLMProvider.OpenAI));
    }

    [Fact]
    public void KeyOfTheSelectedServiceIsQuiet()
    {
        Assert.Null(Message("sk-ant-api03-abcdef", LLMProvider.Anthropic));
        Assert.Null(Message("sk-proj-abcdef", LLMProvider.OpenAI));
        Assert.Null(Message("sk-svcacct-abcdef", LLMProvider.OpenAI));
        Assert.Null(Message("AIzaSyabcdef", LLMProvider.Gemini));
    }

    /// <summary>只能用「OpenAI 相容 API」接的服務：多說一句要選哪個（R173.4）</summary>
    [Fact]
    public void CompatibleOnlyServiceSaysWhereToGo()
    {
        Assert.Equal("這把看起來是 Groq 的 key（gsk_ 開頭），現在選的是 OpenAI API。Groq 要選「OpenAI 相容 API」。", Message("gsk_abcdef", LLMProvider.OpenAI));
        Assert.Equal("這把看起來是 OpenRouter 的 key（sk-or- 開頭），現在選的是 OpenAI API。OpenRouter 要選「OpenAI 相容 API」。", Message("sk-or-v1-abcdef", LLMProvider.OpenAI));
        Assert.Equal("這把看起來是 xAI 的 key（xai- 開頭），現在選的是 Anthropic API。xAI 要選「OpenAI 相容 API」。", Message("xai-abcdef", LLMProvider.Anthropic));
    }

    /// <summary>認不出的不提示（R173.2）：單純 sk- 開頭的 OpenAI 舊 key、很多相容服務都是</summary>
    [Fact]
    public void UnknownKeysAreQuiet()
    {
        foreach (var provider in WithKey)
        {
            Assert.Null(Message("sk-abcdef0123456789", provider, Groq));
            Assert.Null(Message("abcdef0123456789", provider, Groq));
            Assert.Null(Message("", provider));
            Assert.Null(Message("   ", provider));
            Assert.Null(ApiKeyHint.Message(null, provider, null));
            // 大小寫要一樣
            Assert.Null(Message("aizaSyabcdef", provider, Groq));
            Assert.Null(Message("SK-ANT-abcdef", provider, Groq));
        }
    }

    [Fact]
    public void SurroundingWhitespaceIsIgnored()
    {
        Assert.Equal("這把看起來是 Anthropic 的 key（sk-ant- 開頭），現在選的是 OpenAI API。", Message("  sk-ant-api03-abcdef\n", LLMProvider.OpenAI));
        Assert.Null(Message("\tsk-ant-api03-abcdef ", LLMProvider.Anthropic));
    }

    /// <summary>選「OpenAI 相容 API」：看網址（R173.3）</summary>
    [Fact]
    public void CompatibleApiChecksTheUrl()
    {
        var compatible = LLMProvider.OpenAICompatible;
        Assert.Equal("這把看起來是 OpenAI 的 key（sk-proj- 開頭），網址卻是 Groq 的。", Message("sk-proj-abcdef", compatible, Groq));
        Assert.Equal("這把看起來是 Groq 的 key（gsk_ 開頭），網址卻是 OpenRouter 的。", Message("gsk_abcdef", compatible, "https://openrouter.ai/api/v1/"));
        Assert.Equal("這把看起來是 Anthropic 的 key（sk-ant- 開頭），網址卻是 Gemini 的。",
            Message("sk-ant-abcdef", compatible, "https://generativelanguage.googleapis.com/v1beta/openai/"));
        Assert.Equal("這把看起來是 Gemini 的 key（AIza 開頭），網址卻是 xAI 的。", Message("AIzaSyabcdef", compatible, "HTTPS://API.X.AI/v1"));
        // 同一家
        Assert.Null(Message("gsk_abcdef", compatible, Groq));
        Assert.Null(Message("sk-or-v1-abcdef", compatible, "https://openrouter.ai/api/v1"));
        Assert.Null(Message("sk-svcacct-abcdef", compatible, "https://api.openai.com/v1"));
        Assert.Null(Message("AIzaSyabcdef", compatible, "https://generativelanguage.googleapis.com/v1beta/openai"));
        Assert.Null(Message("sk-ant-abcdef", compatible, "https://api.anthropic.com/v1/chat/completions"));
        // 沒填、格式不對、本機、認不出的服務
        foreach (var url in new[] { "", "api.groq.com/openai/v1", "http://localhost:11434/v1", "http://127.0.0.1:1234/v1", "https://llm.example.com/v1",
                                    "https://notgroq.com/v1", "https://max.ai/v1", "https://groq.com.example.org/v1" })
            Assert.Null(Message("sk-proj-abcdef", compatible, url));
    }

    [Fact]
    public void ToolsWithoutAKeyAreQuiet()
    {
        foreach (var provider in new[] { LLMProvider.Claude, LLMProvider.Codex, LLMProvider.Antigravity, LLMProvider.Grok, LLMProvider.Enterprise, LLMProvider.None })
            Assert.Null(Message("sk-ant-api03-abcdef", provider, Groq));
    }

    /// <summary>提示裡只有表上的開頭，沒有 key 其餘的內容（R173.6）</summary>
    [Fact]
    public void MessageNeverCarriesTheRestOfTheKey()
    {
        const string secret = "Zq9SECRETzq9";
        foreach (var service in ApiKeyHint.Table)
            foreach (var provider in WithKey)
            {
                var text = Message(service.Prefix + secret, provider, Groq) ?? "";
                Assert.DoesNotContain(secret, text);
                Assert.DoesNotContain("Zq9", text);
            }
    }

    /// <summary>換整理工具時留不留欄位裡的 key（R173.5）：換到這把 key 那一家才留</summary>
    [Fact]
    public void KeepsTheTypedKeyOnlyForItsOwnTool()
    {
        Assert.True(ApiKeyHint.Keeps("sk-ant-api03-abcdef", LLMProvider.Anthropic));
        Assert.False(ApiKeyHint.Keeps("sk-ant-api03-abcdef", LLMProvider.OpenAI));
        Assert.False(ApiKeyHint.Keeps("sk-ant-api03-abcdef", LLMProvider.OpenAICompatible));
        Assert.True(ApiKeyHint.Keeps(" sk-proj-abcdef ", LLMProvider.OpenAI));
        Assert.True(ApiKeyHint.Keeps("AIzaSyabcdef", LLMProvider.Gemini));
        Assert.True(ApiKeyHint.Keeps("gsk_abcdef", LLMProvider.OpenAICompatible));
        Assert.True(ApiKeyHint.Keeps("sk-or-v1-abcdef", LLMProvider.OpenAICompatible));
        Assert.False(ApiKeyHint.Keeps("gsk_abcdef", LLMProvider.OpenAI));
        foreach (var provider in LLMProviders.All)
        {
            Assert.False(ApiKeyHint.Keeps("sk-abcdef0123456789", provider));
            Assert.False(ApiKeyHint.Keeps("", provider));
            Assert.False(ApiKeyHint.Keeps(null, provider));
        }
        Assert.False(ApiKeyHint.Keeps("sk-ant-api03-abcdef", LLMProvider.Claude));
    }

    /// <summary>表：前面的開頭不能蓋住後面的；同名的是同一家；每一家的網址都對得回自己</summary>
    [Fact]
    public void TableRowsDoNotShadowEachOther()
    {
        var table = ApiKeyHint.Table;
        Assert.Equal(table.Length, table.Select(s => s.Prefix).Distinct().Count());
        for (var i = 0; i < table.Length; i++)
        {
            Assert.NotEmpty(table[i].Prefix);
            for (var j = i + 1; j < table.Length; j++)
                Assert.False(table[j].Prefix.StartsWith(table[i].Prefix, StringComparison.Ordinal), $"{table[i].Prefix} 蓋住 {table[j].Prefix}");
            foreach (var other in table.Where(s => s.Name == table[i].Name))
            {
                Assert.Equal(table[i].Provider, other.Provider);
                Assert.Equal(table[i].Host, other.Host);
            }
            Assert.Equal(table[i].Name, ApiKeyHint.ServiceOfUrl($"https://api.{table[i].Host}/v1")?.Name);
        }
    }
}
