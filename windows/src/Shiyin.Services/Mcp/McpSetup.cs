using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.LLM;
using Shiyin.Localization;

namespace Shiyin.Services.Mcp;

/// <summary>
/// 把本地 MCP 加到 AI 工具（M§44.3、M§143、design-windows §11.12）：工具表裡的工具（加入、移除、已加入）、複製設定。
/// Windows 不用 Mac 的啟動檔：安裝版的 shiyin-mcp.exe 在 Velopack 的 current 資料夾，更新後路徑不變；
/// SHIYIN_HOME 是用環境變數指定的（DEBUG、示範資料）時，登記時一起帶
/// </summary>
public static class McpSetup
{
    public const string ServerName = "shiyin";

    public sealed record Outcome(bool Ok, string Message);

    /// <summary>shiyin-mcp.exe：跟 Shiyin.exe 同一個資料夾</summary>
    public static string ServerPath(string appDirectory) => Path.Combine(appDirectory, "shiyin-mcp.exe");

    /// <summary>SHIYIN_HOME 是用環境變數指定的才回傳（完整路徑）</summary>
    public static string? CustomHome() =>
        System.Environment.GetEnvironmentVariable("SHIYIN_HOME") is { Length: > 0 } ? ShiyinPaths.FromEnvironment().Home : null;

    // MARK: 複製

    public static string ClaudeCodeCommand(string server, string? home) =>
        $"claude mcp add --scope user {ServerName}" + (home is null ? "" : $" -e \"SHIYIN_HOME={home}\"") + $" -- \"{server}\"";

    public static string ConfigJson(string server, string? home) =>
        new JsonObject { ["mcpServers"] = new JsonObject { [ServerName] = Entry(server, home) } }.ToJsonString(Pretty);

    static JsonObject Entry(string server, string? home)
    {
        var entry = new JsonObject { ["command"] = server };
        if (home is not null) entry["env"] = new JsonObject { ["SHIYIN_HOME"] = home };
        return entry;
    }

    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // MARK: Claude Code、Codex

    public static Task<Outcome> AddToClaudeCode(ToolCommand? tool, ProcessRunner runner, string server, string? home)
    {
        if (tool is null) return Task.FromResult(new Outcome(false, L.T("找不到 claude")));
        // -e 可以接好幾個值，要放在名稱後面（放前面會把名稱也當成環境變數）
        var add = new List<string> { "mcp", "add", "--scope", "user", ServerName };
        if (home is not null) add.AddRange(["-e", $"SHIYIN_HOME={home}"]);
        add.AddRange(["--", server]);
        return Register(tool, runner, ["mcp", "remove", "--scope", "user", ServerName], add,
            L.T("已加到 Claude Code，開新的對話就能用。"), e => L.F("沒有加到 Claude Code：%@", e));
    }

    public static Task<Outcome> AddToCodex(ToolCommand? tool, ProcessRunner runner, string server, string? home)
    {
        if (tool is null) return Task.FromResult(new Outcome(false, L.T("找不到 codex")));
        var add = new List<string> { "mcp", "add", ServerName };
        if (home is not null) add.AddRange(["--env", $"SHIYIN_HOME={home}"]);
        add.AddRange(["--", server]);
        return Register(tool, runner, ["mcp", "remove", ServerName], add,
            L.T("已加到 Codex，開新的對話就能用。"), e => L.F("沒有加到 Codex：%@", e));
    }

    /// <summary>先移除同名的（不在也沒關係）再加，按兩次不會重複</summary>
    static async Task<Outcome> Register(ToolCommand tool, ProcessRunner runner, List<string> remove, List<string> add, string done, Func<string, string> failed)
    {
        try
        {
            try { await runner.Run(tool, remove, null, null, TimeSpan.FromSeconds(20), CancellationToken.None); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
            var result = await runner.Run(tool, add, null, null, TimeSpan.FromSeconds(20), CancellationToken.None);
            return result.Succeeded ? new Outcome(true, done) : new Outcome(false, failed(FirstLine(result.Stderr.Length > 0 ? result.Stderr : result.Stdout)));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new Outcome(false, failed(e.Message));
        }
    }

    static string FirstLine(string text)
    {
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length == 0 ? L.T("沒有錯誤訊息") : line.Length > 200 ? line[..200] : line;
    }

    // MARK: 工具表的加入、移除、已加入（R170、M§143.2）

    /// <summary>JSON 設定檔的工具（Claude Desktop、Cursor、Copilot、Antigravity、LM Studio）：只改 mcpServers.shiyin，其他設定保留；
    /// 原檔先複製成 .bak。不是拾音看得懂的格式就不動（R170.7）</summary>
    public static Outcome AddToConfigFile(McpClient client, string configPath, string server, string? home)
    {
        var name = McpClients.ShortName(client);
        try
        {
            var root = McpConfigFile.Parse(File.Exists(configPath) ? File.ReadAllText(configPath) : null);
            if (root is null) return new Outcome(false, Unreadable(client, configPath));
            McpConfigFile.Add(root, McpClients.Entry(client, server, home));
            Write(configPath, root);
            return new Outcome(true, L.F("已加到 %@，%@", name, McpClients.StartHint(client)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Outcome(false, L.F("沒有加到 %@：%@", name, e.Message));
        }
    }

    public static Outcome RemoveFromConfigFile(McpClient client, string configPath)
    {
        var name = McpClients.ShortName(client);
        try
        {
            // 沒有檔案、裡面沒有拾音：已經不在了，不用寫
            if (File.Exists(configPath))
            {
                var root = McpConfigFile.Parse(File.ReadAllText(configPath));
                if (root is null) return new Outcome(false, Unreadable(client, configPath));
                if (McpConfigFile.Contains(root))
                {
                    McpConfigFile.Remove(root);
                    Write(configPath, root);
                }
            }
            return new Outcome(true, L.F("已從 %@ 移除。", name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Outcome(false, L.F("沒有從 %@ 移除：%@", name, e.Message));
        }
    }

    /// <summary>設定檔裡有沒有 mcpServers.shiyin（指到哪裡都算，R170.4）</summary>
    public static McpClientState ConfigStatus(McpClient client, string configPath)
    {
        if (!File.Exists(configPath)) return new(McpClientStatus.NotAdded);
        JsonObject? root;
        try { root = McpConfigFile.Parse(File.ReadAllText(configPath)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { root = null; }
        if (root is null) return new(McpClientStatus.Unreadable, Unreadable(client, configPath));
        return new(McpConfigFile.Contains(root) ? McpClientStatus.Added : McpClientStatus.NotAdded);
    }

    /// <summary>Claude Code、Codex：`mcp get shiyin` 的結束碼（會跑一下 claude、codex，背景做）</summary>
    public static async Task<McpClientState> CliStatus(ToolCommand? tool, ProcessRunner runner) => await CliRegistered(tool, runner) switch
    {
        true => new(McpClientStatus.Added),
        false => new(McpClientStatus.NotAdded),
        null => new(McpClientStatus.Unknown),
    };

    /// <summary>跑完的 `mcp get`：成功是 true、失敗是 false；跑不起來、逾時是 null（不知道）</summary>
    static async Task<bool?> CliRegistered(ToolCommand? tool, ProcessRunner runner, TimeSpan? timeout = null)
    {
        if (tool is null) return false;
        try
        {
            return (await runner.Run(tool, ["mcp", "get", ServerName], null, null, timeout ?? TimeSpan.FromSeconds(20), CancellationToken.None)).Succeeded;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Claude Code 先拿使用者範圍的（拾音加的都在這裡），不在的話再讓 claude 自己找；已經不在了當成移除好了</summary>
    public static async Task<Outcome> RemoveFromCli(McpClient client, ToolCommand? tool, ProcessRunner runner, TimeSpan? timeout = null)
    {
        var name = McpClients.ShortName(client);
        if (tool is null) return new Outcome(false, L.F("找不到 %@", McpClients.Cli(client) ?? name));
        List<string>[] attempts = client == McpClient.ClaudeCode
            ? [["mcp", "remove", "--scope", "user", ServerName], ["mcp", "remove", ServerName]]
            : [["mcp", "remove", ServerName]];
        var reason = "";
        foreach (var args in attempts)
        {
            try
            {
                var result = await runner.Run(tool, args, null, null, timeout ?? TimeSpan.FromSeconds(20), CancellationToken.None);
                if (result.Succeeded) return new Outcome(true, L.F("已從 %@ 移除。", name));
                reason = FirstLine(result.Stderr.Length > 0 ? result.Stderr : result.Stdout);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                reason = e.Message;
            }
        }
        // 已經不在了（在別的地方移除過）算移除好了。CLI 自己壞掉（設定檔損毀、要更新）、逾時都不算，照實回報移除失敗（同 Mac）
        if (await AlreadyRemoved(client, tool, runner, timeout)) return new Outcome(true, L.F("已從 %@ 移除。", name));
        return new Outcome(false, L.F("沒有從 %@ 移除：%@", name, reason));
    }

    /// <summary>它的設定裡是不是已經沒有拾音了（M§149.6）：Codex 看 mcp list --json；Claude Code 沒有 JSON 的清單，
    /// mcp get 跑完失敗而且設定檔讀得懂、裡面沒有才算</summary>
    static async Task<bool> AlreadyRemoved(McpClient client, ToolCommand tool, ProcessRunner runner, TimeSpan? timeout)
    {
        try
        {
            string[] arguments = client == McpClient.Codex ? ["mcp", "list", "--json"] : ["mcp", "get", ServerName];
            var result = await runner.Run(tool, arguments, null, null, timeout ?? TimeSpan.FromSeconds(20), CancellationToken.None);
            if (client == McpClient.Codex) return result.Succeeded && McpConfigFile.ListLacksShiyin(result.Stdout);
            if (result.Succeeded) return false;
            const string folderKey = "CLAUDE_CONFIG_DIR";
            var folder = tool.Environment?.GetValueOrDefault(folderKey) ?? Environment.GetEnvironmentVariable(folderKey);
            var config = Path.Combine(string.IsNullOrEmpty(folder) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : folder, ".claude.json");
            return !File.Exists(config) || McpConfigFile.Parse(File.ReadAllText(config)) is { } root && !McpConfigFile.Contains(root);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    static string Unreadable(McpClient client, string configPath) =>
        L.F("%@ 的設定檔不是拾音看得懂的格式，沒有改動：%@", McpClients.ShortName(client), configPath);

    /// <summary>寫回：原檔先複製成 .bak，資料夾不在就建，先寫暫存檔再換掉</summary>
    static void Write(string configPath, JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        var temp = configPath + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(Pretty) + "\n");
        try
        {
            if (File.Exists(configPath))
            {
                // 原檔變成 .bak、暫存檔換上去：保留原檔的權限（ACL；別的工具的 token 可能放在 env 裡）。
                // 給了備份的名字，換到一半失敗時兩個檔都還在（不給的話原檔可能已經不見）
                var backup = configPath + ".bak";
                File.Delete(backup);
                File.Replace(temp, configPath, backup);
            }
            else File.Move(temp, configPath);
        }
        catch
        {
            // Replace 可能已經把原檔改名成 .bak、卻沒把新的換上去：搬回去，不讓那個工具的設定檔不見
            var backup = configPath + ".bak";
            try { if (!File.Exists(configPath) && File.Exists(backup)) File.Move(backup, configPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
