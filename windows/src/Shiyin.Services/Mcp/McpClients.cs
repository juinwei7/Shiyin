using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.Localization;

namespace Shiyin.Services.Mcp;

/// <summary>一鍵加到的 AI 工具（R170、M§143.1，同 Mac 的 MCPClient）：順序就是設定頁清單的順序</summary>
public enum McpClient { ClaudeCode, Codex, ClaudeDesktop, Cursor, Copilot, Antigravity, LmStudio }

/// <summary>Unknown：CLI 問不出來（mcp get 逾時、跑不起來），畫面照舊顯示上次的狀態，不能當成沒加（同 Mac）</summary>
public enum McpClientStatus { Checking, NotAdded, Added, Unreadable, Unknown }

/// <summary>一個工具現在的狀態；設定檔看不懂時帶原因（R170.7）</summary>
public sealed record McpClientState(McpClientStatus Status, string? Reason = null)
{
    /// <summary>問不出來時用什麼顯示：上次知道的；剛加入、移除完的照那個動作的結果；都沒有才當成沒加（「加入」再按一次結果一樣）</summary>
    public McpClientState Resolved(McpClientState? previous, McpClientStatus? expected = null)
    {
        if (Status != McpClientStatus.Unknown) return this;
        if (expected is { } e) return new(e);
        if (previous is { Status: not (McpClientStatus.Checking or McpClientStatus.Unknown) }) return previous;
        return new(McpClientStatus.NotAdded);
    }
}

/// <summary>
/// 找工具、設定檔用的位置（M§143.1）：Home 是使用者資料夾（DEBUG 的 SHIYIN_MCP_CLIENT_HOME 指到暫存資料夾時 Isolated，
/// 只看那個資料夾底下）；Claude Desktop 的設定檔和有沒有裝照原本的判斷（MSIX 套件，design-windows §11.12）
/// </summary>
public sealed record McpClientEnvironment(
    string Home, bool Isolated, string ClaudeDesktopConfig, bool HasClaudeDesktop, bool HasClaude, bool HasCodex,
    string? CopilotHome = null, string? LocalAppData = null, string? ProgramFiles = null);

public static class McpClients
{
    public static readonly McpClient[] All = Enum.GetValues<McpClient>();

    /// <summary>DEBUG 指令、測試用的代號（同 Mac 的 rawValue）</summary>
    public static string Id(McpClient client) => client switch
    {
        McpClient.ClaudeCode => "claudeCode",
        McpClient.Codex => "codex",
        McpClient.ClaudeDesktop => "claudeDesktop",
        McpClient.Cursor => "cursor",
        McpClient.Copilot => "copilot",
        McpClient.Antigravity => "antigravity",
        _ => "lmStudio",
    };

    public static McpClient? FromId(string id) => All.Cast<McpClient?>().FirstOrDefault(c => Id(c!.Value) == id);

    /// <summary>顯示的名字（照官方現在的叫法）</summary>
    public static string Name(McpClient client) => client switch
    {
        McpClient.ClaudeCode => "Claude Code",
        McpClient.Codex => "Codex",
        McpClient.ClaudeDesktop => "Claude Desktop",
        McpClient.Cursor => L.T("Cursor（Grok Build）"),
        McpClient.Copilot => "GitHub Copilot",
        McpClient.Antigravity => "Antigravity",
        _ => "LM Studio",
    };

    /// <summary>句子裡用的名字：Cursor 改名後 app 叫 Grok Build（清單上兩個名字都寫）</summary>
    public static string ShortName(McpClient client) => client == McpClient.Cursor ? "Grok Build" : Name(client);

    /// <summary>用 CLI 加的（claude、codex）；其他寫 JSON 設定檔</summary>
    public static string? Cli(McpClient client) => client switch
    {
        McpClient.ClaudeCode => "claude",
        McpClient.Codex => "codex",
        _ => null,
    };

    /// <summary>加入後怎麼開始用：CLI 的開新對話就有，其他要重新開啟那個程式（Copilot 是 VS Code 或 Copilot CLI）</summary>
    public static string StartHint(McpClient client) => Cli(client) is not null
        ? L.T("開新的對話就能用。")
        : L.F("重新開啟 %@ 後就能用。", client == McpClient.Copilot ? L.T("VS Code 或 Copilot CLI") : ShortName(client));

    /// <summary>JSON 設定檔的位置；CLI 的工具是 null</summary>
    public static string? ConfigPath(McpClient client, McpClientEnvironment env)
    {
        string At(params string[] parts) => Path.Combine([env.Home, .. parts]);
        switch (client)
        {
            case McpClient.ClaudeCode or McpClient.Codex: return null;
            case McpClient.ClaudeDesktop: return env.Isolated ? At("AppData", "Roaming", "Claude", "claude_desktop_config.json") : env.ClaudeDesktopConfig;
            case McpClient.Cursor: return At(".cursor", "mcp.json");
            case McpClient.Copilot:
                // VS Code 和 Copilot CLI 共用；有設 COPILOT_HOME 就在那裡
                if (!env.Isolated && env.CopilotHome is { Length: > 0 } custom) return Path.Combine(custom, "mcp-config.json");
                return At(".copilot", "mcp-config.json");
            case McpClient.Antigravity: return At(".gemini", "config", "mcp_config.json");
            default:
                // 官方文件只說在 app 裡打開；一般是 .lmstudio，有的放在 .cache\lm-studio
                var cache = At(".cache", "lm-studio");
                return !Directory.Exists(At(".lmstudio")) && Directory.Exists(cache) ? Path.Combine(cache, "mcp.json") : At(".lmstudio", "mcp.json");
        }
    }

    /// <summary>這台電腦上有沒有這個工具（R170.1）：CLI 找得到；其他看設定資料夾或安裝的位置</summary>
    public static bool Installed(McpClient client, McpClientEnvironment env)
    {
        bool Folder(params string[] parts) => Directory.Exists(Path.Combine([env.Home, .. parts]));
        bool Program(params string[] relative)
        {
            if (env.Isolated) return relative.Any(r => File.Exists(Path.Combine(env.Home, "Programs", r)));
            var roots = new[] { env.LocalAppData is { } local ? Path.Combine(local, "Programs") : null, env.ProgramFiles }.OfType<string>();
            return roots.Any(root => relative.Any(r => File.Exists(Path.Combine(root, r))));
        }
        return client switch
        {
            McpClient.ClaudeCode => env.HasClaude,
            McpClient.Codex => env.HasCodex,
            McpClient.ClaudeDesktop => env.Isolated ? Directory.Exists(Path.GetDirectoryName(ConfigPath(client, env))) : env.HasClaudeDesktop,
            McpClient.Cursor => Folder(".cursor") || Program(Path.Combine("cursor", "Cursor.exe"), Path.Combine("Grok Build", "Grok Build.exe")),
            McpClient.Copilot => Directory.Exists(Path.GetDirectoryName(ConfigPath(client, env))) || Program(Path.Combine("Microsoft VS Code", "Code.exe")),
            McpClient.Antigravity => Folder(".gemini", "config") || Program(Path.Combine("Antigravity", "Antigravity.exe")),
            _ => Folder(".lmstudio") || Folder(".cache", "lm-studio") || Program(Path.Combine("LM Studio", "LM Studio.exe")),
        };
    }

    /// <summary>設定檔裡登記的那一筆（M§143.1）：Cursor、Copilot 要寫 type；Copilot 的範例都有 tools；有指定 SHIYIN_HOME 時帶 env</summary>
    public static JsonObject Entry(McpClient client, string server, string? home)
    {
        var entry = new JsonObject();
        if (client is McpClient.Cursor or McpClient.Copilot) entry["type"] = "stdio";
        entry["command"] = server;
        if (home is not null) entry["env"] = new JsonObject { ["SHIYIN_HOME"] = home };
        if (client == McpClient.Copilot) entry["tools"] = new JsonArray("*");
        return entry;
    }
}

/// <summary>JSON 設定檔的讀寫（M§143.2）：只動 mcpServers.shiyin，其他照留（Windows 保留原本鍵的順序）</summary>
public static class McpConfigFile
{
    /// <summary>拾音看得懂的設定檔：JSON 物件、mcpServers 不在或是物件。沒有內容、空白當成空物件；看不懂是 null。
    /// 重複的鍵也算看不懂（那些工具用最後一個，寫回去哪一個都可能丟掉真正在用的；不擋的話 JsonObject 讀到時會丟 ArgumentException）</summary>
    public static JsonObject? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        try
        {
            return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) is JsonObject root
                && (root["mcpServers"] is null || root["mcpServers"] is JsonObject) ? root : null;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public static bool Contains(JsonObject root) => root["mcpServers"] is JsonObject servers && servers.ContainsKey(McpSetup.ServerName);

    /// <summary>codex mcp list --json 的清單裡沒有拾音（清單看不懂不算沒有）</summary>
    public static bool ListLacksShiyin(string output)
    {
        try
        {
            return JsonNode.Parse(output) is JsonArray list && !list.Any(s => (s as JsonObject)?["name"] is JsonValue v
                && v.TryGetValue<string>(out var name) && name == McpSetup.ServerName);
        }
        catch (JsonException) { return false; }
    }

    public static void Add(JsonObject root, JsonObject entry)
    {
        if (root["mcpServers"] is not JsonObject servers) root["mcpServers"] = servers = [];
        servers[McpSetup.ServerName] = entry;
    }

    public static void Remove(JsonObject root)
    {
        if (root["mcpServers"] is JsonObject servers) servers.Remove(McpSetup.ServerName);
    }
}
