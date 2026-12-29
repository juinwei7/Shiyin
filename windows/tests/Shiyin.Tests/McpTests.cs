using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Services.Mcp;
using Xunit;

namespace Shiyin.Tests;

/// <summary>本地 MCP（M§44.6、design-windows §11.12）：照 fixtures.json 的 mcp 建資料庫、叫工具，回傳的文字跟 Mac 的 mcp/calls.json 逐字比</summary>
public sealed class McpTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "shiyin-mcp-" + Guid.NewGuid().ToString("N"));

    public McpTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        SqliteCleanup();
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    static void SqliteCleanup() => Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

    /// <summary>跟 Mac 的 GoldenDump.insertFixture 一樣</summary>
    static long InsertFixture(AppDatabase db, Golden.MeetingFixture fx, Meeting? meeting = null, string? audioExtension = "m4a")
    {
        var inserted = db.InsertMeeting(Golden.WithFolder(db, fx, meeting), audioExtension);
        var mid = inserted.Id!.Value;
        var segments = fx.Segments.Select(s => { var c = s.Clone(); c.MeetingId = mid; return c; }).ToList();
        db.SaveTranscript(mid, segments, fx.Meeting.DurationSeconds ?? 0, segments.Select(s => s.Speaker ?? 0).DefaultIfEmpty(0).Max(), fx.Voices, "breeze");
        foreach (var (idx, name) in fx.Speakers.OrderBy(p => p.Key)) db.RenameSpeaker(mid, idx, name);
        foreach (var b in fx.Bookmarks) db.AddBookmark(mid, b.Time, b.Label);
        if (fx.Notes is { } notes) db.SaveNotes(mid, notes, "claude", "整理", NotesSource.Generated);  // l10n-skip
        db.UpdateUserNotes(mid, fx.Meeting.UserNotes);
        foreach (var term in fx.Glossary) db.AddTerm(term);
        return mid;
    }

    Dictionary<string, long> Seed(AppDatabase db)
    {
        var spec = Golden.Fixtures.GetProperty("mcp");
        var ids = new Dictionary<string, long>();
        foreach (var key in spec.GetProperty("meetings").EnumerateArray()) ids[key.GetString()!] = InsertFixture(db, Golden.Meeting(key.GetString()!));
        var trashed = InsertFixture(db, Golden.Meeting(spec.GetProperty("trashed").GetString()!));
        db.SetTrashed(trashed, true);
        ids["trashed"] = trashed;
        var fx = Golden.Meeting(spec.GetProperty("recording").GetString()!);
        var recording = fx.Meeting.Clone();
        recording.Source = "recording";
        ids["recording"] = InsertFixture(db, fx, recording, audioExtension: null);
        // 錄音中的會議還沒有長度（IsUnfinishedRecording 靠這個認；上面存逐字稿時寫了 0）
        db.Write(d => d.Execute("UPDATE meetings SET duration_seconds = NULL WHERE id = ?", ids["recording"]));
        return ids;
    }

    [Fact]
    public void ToolsMatchMac()
    {
        using var db = new AppDatabase(Path.Combine(dir, "mcp.sqlite"));
        var ids = Seed(db);
        var expected = Golden.ExpectedJson("mcp/calls.json").EnumerateArray().ToList();
        var calls = Golden.Fixtures.GetProperty("mcp").GetProperty("calls").EnumerateArray().ToList();
        Assert.Equal(expected.Count, calls.Count);
        for (var i = 0; i < calls.Count; i++)
        {
            var call = calls[i];
            var name = call.GetProperty("name").GetString()!;
            var args = call.TryGetProperty("args", out var a) ? (JsonNode.Parse(a.GetRawText()) as JsonObject)! : [];
            if (call.TryGetProperty("meeting", out var key)) args["meeting_id"] = ids.GetValueOrDefault(key.GetString()!);
            var limit = call.TryGetProperty("maxChars", out var mc) ? mc.GetInt32() : McpTools.TranscriptLimit;
            var result = McpTools.Call(name, args, db, limit);
            var where = $"mcp/calls.json[{i}] {name} {args.ToJsonString()}";
            if (expected[i].TryGetProperty("unknown", out _))
            {
                Assert.True(result is null, where);
                continue;
            }
            Assert.NotNull(result);
            Assert.True(expected[i].GetProperty("text").GetString() == result.Text,
                $"{where}\n--- Mac\n{expected[i].GetProperty("text").GetString()}\n--- Windows\n{result.Text}");
            Assert.True(expected[i].GetProperty("isError").GetBoolean() == result.IsError, where);
        }
    }

    [Fact]
    public void DefinitionsMatchMac()
    {
        var expected = Golden.ExpectedJson("mcp/tools.json");
        Assert.Equal(expected.GetProperty("instructions").GetString(), McpTools.Instructions);
        Golden.SameJson(expected.GetProperty("tools"), JsonDocument.Parse(McpTools.Definitions().ToJsonString()).RootElement, "mcp/tools.json");
    }

    // MARK: 協定、開關、唯讀（M§44.1）

    static JsonObject Request(object id, string method, JsonObject? parameters = null) => new()
    {
        ["jsonrpc"] = "2.0", ["id"] = JsonValue.Create(id), ["method"] = method, ["params"] = parameters ?? [],
    };

    static string ToolText(JsonObject reply) => reply["result"]!["content"]![0]!["text"]!.GetValue<string>();

    [Fact]
    public void Protocol()
    {
        var paths = new ShiyinPaths(dir);
        var init = McpServer.Handle(Request(1, "initialize", new JsonObject { ["protocolVersion"] = "2025-03-26" }).ToJsonString(), paths, "4.7.0")!;
        Assert.Equal("2025-03-26", init["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.Equal("shiyin", init["result"]!["serverInfo"]!["name"]!.GetValue<string>());
        Assert.Equal(McpTools.Instructions, init["result"]!["instructions"]!.GetValue<string>());
        var old = McpServer.Handle(Request("a", "initialize", new JsonObject { ["protocolVersion"] = "1999-01-01" }).ToJsonString(), paths, "4.7.0")!;
        Assert.Equal(McpServer.FallbackProtocolVersion, old["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.Equal("a", old["id"]!.GetValue<string>());
        Assert.Null(McpServer.Handle("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", paths, "4.7.0"));
        Assert.Equal(McpTools.Names.Length, McpServer.Handle(Request(2, "tools/list").ToJsonString(), paths, "4.7.0")!["result"]!["tools"]!.AsArray().Count);
        Assert.Equal(-32602, McpServer.Handle(Request(3, "tools/call", new JsonObject { ["name"] = "nope" }).ToJsonString(), paths, "4.7.0")!["error"]!["code"]!.GetValue<int>());
        Assert.Equal(-32601, McpServer.Handle(Request(4, "resources/list").ToJsonString(), paths, "4.7.0")!["error"]!["code"]!.GetValue<int>());
        var parse = McpServer.Handle("not json", paths, "4.7.0")!;
        Assert.Equal(-32700, parse["error"]!["code"]!.GetValue<int>());
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(parse.ToJsonString()).RootElement.GetProperty("id").ValueKind);
    }

    [Fact]
    public void SwitchCompanyAndDatabaseState()
    {
        var paths = new ShiyinPaths(dir);
        JsonObject Call(IReadOnlyDictionary<string, string>? overrides = null) =>
            McpServer.Handle(Request(1, "tools/call", new JsonObject { ["name"] = "list_meetings" }).ToJsonString(), paths, "4.7.0", overrides)!;
        // 預設關
        Assert.StartsWith("Reading meetings is turned off in Shiyin.", ToolText(Call()));
        Assert.True(Call()["result"]!["isError"]!.GetValue<bool>());
        var on = new Dictionary<string, string> { [AppSettings.McpEnabledKey] = "YES" };
        // 沒有資料庫
        Assert.Equal("Shiyin has no meetings yet.", ToolText(Call(on)));
        // 有資料庫：拾音開著（另一條連線寫入中）也讀得到
        using (var db = new AppDatabase(paths.Database)) { Seed(db); Assert.StartsWith("5 meetings (newest first).", ToolText(Call(on))); }
        SqliteCleanup();
        // 拾音沒開、旁邊沒有 -wal、-shm：改用一般連線，資料不變
        foreach (var suffix in new[] { "-wal", "-shm" }) File.Delete(paths.Database + suffix);
        Assert.False(File.Exists(paths.Database + "-wal"));
        Assert.StartsWith("5 meetings (newest first).", ToolText(Call(on)));
        SqliteCleanup();
        // 公司關掉
        var company = new Dictionary<string, string>(on)
        {
            [EnterpriseServer.AccountKey] = "{\"email\":\"t@example.com\",\"name\":\"T\",\"serverName\":\"Test\",\"engine\":\"breeze\",\"llm\":false,\"mcp\":false}",
        };
        Assert.Equal("Your company's Shiyin server has turned off reading meetings from AI tools.", ToolText(Call(company)));
        company[EnterpriseServer.AccountKey] = "{\"email\":\"t@example.com\",\"name\":\"T\",\"serverName\":\"Test\",\"engine\":\"breeze\",\"llm\":false}";
        Assert.StartsWith("5 meetings", ToolText(Call(company)));
        // 少一個 migration（更新後還沒開過拾音）、多一個（舊的程式）
        Exec(paths.Database, "DELETE FROM grdb_migrations WHERE identifier = 'v10'");
        Assert.StartsWith("Shiyin was updated and its meeting database needs a one-time upgrade.", ToolText(Call(on)));
        Exec(paths.Database, "INSERT INTO grdb_migrations VALUES ('v10'), ('v999')");
        Assert.StartsWith("This copy of Shiyin is older than the meeting database.", ToolText(Call(on)));
    }

    // MARK: 加到 AI 工具（M§44.3、design-windows §11.12）

    [Fact]
    public void AddToClaudeDesktopKeepsOtherSettings()
    {
        var config = Path.Combine(dir, "Claude", "claude_desktop_config.json");
        // 沒有檔案：建一份
        Assert.True(McpSetup.AddToConfigFile(McpClient.ClaudeDesktop, config, @"C:\ShiyinApp\current\shiyin-mcp.exe", null).Ok);
        Assert.Equal(@"C:\ShiyinApp\current\shiyin-mcp.exe", JsonNode.Parse(File.ReadAllText(config))!["mcpServers"]!["shiyin"]!["command"]!.GetValue<string>());
        // 原本有別的設定：保留，留 .bak；按兩次只有一個 shiyin；帶 SHIYIN_HOME
        File.WriteAllText(config, "{\"globalShortcut\": \"Alt+Space\", \"mcpServers\": {\"other\": {\"command\": \"x.exe\"}}}");
        Assert.True(McpSetup.AddToConfigFile(McpClient.ClaudeDesktop, config, "s.exe", @"C:\Demo").Ok);
        Assert.True(McpSetup.AddToConfigFile(McpClient.ClaudeDesktop, config, "s.exe", @"C:\Demo").Ok);
        var root = JsonNode.Parse(File.ReadAllText(config))!;
        Assert.Equal("Alt+Space", root["globalShortcut"]!.GetValue<string>());
        Assert.Equal("x.exe", root["mcpServers"]!["other"]!["command"]!.GetValue<string>());
        Assert.Equal(2, root["mcpServers"]!.AsObject().Count);
        Assert.Equal(@"C:\Demo", root["mcpServers"]!["shiyin"]!["env"]!["SHIYIN_HOME"]!.GetValue<string>());
        Assert.True(File.Exists(config + ".bak"));
        // 不是 JSON 物件：不動
        File.WriteAllText(config, "[1, 2]");
        Assert.False(McpSetup.AddToConfigFile(McpClient.ClaudeDesktop, config, "s.exe", null).Ok);
        Assert.Equal("[1, 2]", File.ReadAllText(config));
        File.WriteAllText(config, "{\"mcpServers\": 3}");
        Assert.False(McpSetup.AddToConfigFile(McpClient.ClaudeDesktop, config, "s.exe", null).Ok);
        Assert.Equal(McpClientStatus.Unreadable, McpSetup.ConfigStatus(McpClient.ClaudeDesktop, config).Status);
    }

    /// <summary>Claude Desktop 寫出來的跟以前一樣：只有 command（指定 SHIYIN_HOME 時加 env），原本鍵的順序、縮排、結尾換行</summary>
    [Fact]
    public void ClaudeDesktopOutputUnchanged()
    {
        var config = Path.Combine(dir, "Claude", "claude_desktop_config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        File.WriteAllText(config, "{\"globalShortcut\": \"Alt+Space\"}");
        Assert.True(McpSetup.AddToConfigFile(McpClient.ClaudeDesktop, config, @"C:\A\shiyin-mcp.exe", null).Ok);
        Assert.Equal("{\n  \"globalShortcut\": \"Alt+Space\",\n  \"mcpServers\": {\n    \"shiyin\": {\n      \"command\": \"C:\\\\A\\\\shiyin-mcp.exe\"\n    }\n  }\n}\n",
            File.ReadAllText(config).Replace("\r\n", "\n"));
    }

    // MARK: 一鍵加到更多 AI 工具（R170、M§143）

    /// <summary>每個工具一筆的樣子（M§143.1，同 Mac 的 testEntries）</summary>
    [Fact]
    public void ClientEntries()
    {
        Assert.Equal("{\"command\":\"s.exe\"}", McpClients.Entry(McpClient.ClaudeDesktop, "s.exe", null).ToJsonString());
        Assert.Equal("{\"type\":\"stdio\",\"command\":\"s.exe\"}", McpClients.Entry(McpClient.Cursor, "s.exe", null).ToJsonString());
        Assert.Equal("{\"type\":\"stdio\",\"command\":\"s.exe\",\"env\":{\"SHIYIN_HOME\":\"D\"},\"tools\":[\"*\"]}",
            McpClients.Entry(McpClient.Copilot, "s.exe", "D").ToJsonString());
        Assert.Equal("{\"command\":\"s.exe\"}", McpClients.Entry(McpClient.Antigravity, "s.exe", null).ToJsonString());
        Assert.Equal("{\"command\":\"s.exe\"}", McpClients.Entry(McpClient.LmStudio, "s.exe", null).ToJsonString());
        Assert.Equal("Grok Build", McpClients.ShortName(McpClient.Cursor));
        // 代號同 Mac 的 MCPClient
        Assert.Equal(["claudeCode", "codex", "claudeDesktop", "cursor", "copilot", "antigravity", "lmStudio"], McpClients.All.Select(McpClients.Id));
        Assert.Equal(McpClient.Cursor, McpClients.FromId("cursor"));
        Assert.Null(McpClients.FromId("zed"));
    }

    /// <summary>設定檔的位置、有沒有裝（M§143.1）</summary>
    [Fact]
    public void ClientPathsAndInstalled()
    {
        var home = Path.Combine(dir, "user");
        Directory.CreateDirectory(home);
        var env = new McpClientEnvironment(home, Isolated: false, ClaudeDesktopConfig: Path.Combine(dir, "Packages", "claude_desktop_config.json"),
            HasClaudeDesktop: true, HasClaude: false, HasCodex: true, LocalAppData: Path.Combine(dir, "local"), ProgramFiles: Path.Combine(dir, "pf"));
        string? Rel(McpClient c, McpClientEnvironment e) => McpClients.ConfigPath(c, e)?.Replace(home, "~").Replace('\\', '/');
        Assert.Null(Rel(McpClient.ClaudeCode, env));
        Assert.Equal(env.ClaudeDesktopConfig.Replace('\\', '/'), Rel(McpClient.ClaudeDesktop, env));
        Assert.Equal("~/.cursor/mcp.json", Rel(McpClient.Cursor, env));
        Assert.Equal("~/.copilot/mcp-config.json", Rel(McpClient.Copilot, env));
        Assert.Equal(Path.Combine(dir, "cp", "mcp-config.json").Replace('\\', '/'), Rel(McpClient.Copilot, env with { CopilotHome = Path.Combine(dir, "cp") }));
        Assert.Equal("~/.gemini/config/mcp_config.json", Rel(McpClient.Antigravity, env));
        Assert.Equal("~/.lmstudio/mcp.json", Rel(McpClient.LmStudio, env));
        // 隔離（DEBUG 的 SHIYIN_MCP_CLIENT_HOME）：Claude Desktop 也在那個資料夾底下，不看 COPILOT_HOME
        var isolated = env with { Isolated = true, CopilotHome = Path.Combine(dir, "cp") };
        Assert.Equal("~/AppData/Roaming/Claude/claude_desktop_config.json", Rel(McpClient.ClaudeDesktop, isolated));
        Assert.Equal("~/.copilot/mcp-config.json", Rel(McpClient.Copilot, isolated));

        bool Has(McpClient c, McpClientEnvironment e) => McpClients.Installed(c, e);
        Assert.False(Has(McpClient.ClaudeCode, env));
        Assert.True(Has(McpClient.Codex, env));
        Assert.True(Has(McpClient.ClaudeDesktop, env));
        Assert.False(Has(McpClient.Cursor, env));
        Assert.False(Has(McpClient.Copilot, env));
        Directory.CreateDirectory(Path.Combine(home, ".cursor"));
        Assert.True(Has(McpClient.Cursor, env));
        // VS Code 裝了就算有 Copilot
        Directory.CreateDirectory(Path.Combine(dir, "local", "Programs", "Microsoft VS Code"));
        File.WriteAllText(Path.Combine(dir, "local", "Programs", "Microsoft VS Code", "Code.exe"), "");
        Assert.True(Has(McpClient.Copilot, env));
        Assert.False(Has(McpClient.Copilot, isolated));
        Assert.False(Has(McpClient.ClaudeDesktop, isolated));
        Directory.CreateDirectory(Path.Combine(home, ".gemini", "config"));
        Assert.True(Has(McpClient.Antigravity, env));
        // LM Studio：只有 .cache\lm-studio 時設定檔在那裡
        Directory.CreateDirectory(Path.Combine(home, ".cache", "lm-studio"));
        Assert.True(Has(McpClient.LmStudio, env));
        Assert.Equal("~/.cache/lm-studio/mcp.json", Rel(McpClient.LmStudio, env));
    }

    /// <summary>加入、移除、狀態（M§143.2）：其他設定保留、按兩次一樣、移除只拿掉 shiyin、留 .bak；看不懂的不動</summary>
    [Fact]
    public void ConfigFileAddRemoveStatus()
    {
        var config = Path.Combine(dir, ".cursor", "mcp.json");
        Assert.Equal(McpClientStatus.NotAdded, McpSetup.ConfigStatus(McpClient.Cursor, config).Status);
        Assert.True(McpSetup.RemoveFromConfigFile(McpClient.Cursor, config).Ok);   // 沒有檔案：已經不在了
        Assert.False(File.Exists(config));
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        File.WriteAllText(config, "{\"mcpServers\": {\"other\": {\"command\": \"x\"}}, \"theme\": \"dark\"}");
        var added = McpSetup.AddToConfigFile(McpClient.Cursor, config, "s.exe", null);
        Assert.True(added.Ok, added.Message);
        Assert.True(McpSetup.AddToConfigFile(McpClient.Cursor, config, "s.exe", null).Ok);
        Assert.Equal(McpClientStatus.Added, McpSetup.ConfigStatus(McpClient.Cursor, config).Status);
        var root = JsonNode.Parse(File.ReadAllText(config))!;
        Assert.Equal(["other", "shiyin"], root["mcpServers"]!.AsObject().Select(p => p.Key));
        Assert.Equal("stdio", root["mcpServers"]!["shiyin"]!["type"]!.GetValue<string>());
        Assert.Equal("dark", root["theme"]!.GetValue<string>());
        Assert.True(File.Exists(config + ".bak"));
        Assert.True(McpSetup.RemoveFromConfigFile(McpClient.Cursor, config).Ok);
        root = JsonNode.Parse(File.ReadAllText(config))!;
        Assert.Equal(["other"], root["mcpServers"]!.AsObject().Select(p => p.Key));
        Assert.Equal(McpClientStatus.NotAdded, McpSetup.ConfigStatus(McpClient.Cursor, config).Status);
        // 空白的檔案當成空物件；有註解的看不懂，不動，原因寫出設定檔
        File.WriteAllText(config, "  ");
        Assert.True(McpSetup.AddToConfigFile(McpClient.Cursor, config, "s.exe", null).Ok);
        const string commented = "{\n  // 註解\n  \"mcpServers\": {}\n}";
        File.WriteAllText(config, commented);
        var state = McpSetup.ConfigStatus(McpClient.Cursor, config);
        Assert.Equal(McpClientStatus.Unreadable, state.Status);
        Assert.Contains(config, state.Reason);
        Assert.False(McpSetup.AddToConfigFile(McpClient.Cursor, config, "s.exe", null).Ok);
        Assert.False(McpSetup.RemoveFromConfigFile(McpClient.Cursor, config).Ok);
        Assert.Equal(commented, File.ReadAllText(config));
        // 重複的鍵（最上層、裡面的物件都算）：看不懂、不動，也不會丟例外（第一次 code review）
        foreach (var duplicated in new[] { "{\"a\":1,\"a\":2,\"mcpServers\":{}}", "{\"mcpServers\":{\"x\":{\"command\":\"a\",\"command\":\"b\"}}}" })
        {
            File.WriteAllText(config, duplicated);
            Assert.Equal(McpClientStatus.Unreadable, McpSetup.ConfigStatus(McpClient.Cursor, config).Status);
            Assert.False(McpSetup.AddToConfigFile(McpClient.Cursor, config, "s.exe", null).Ok);
            Assert.Equal(duplicated, File.ReadAllText(config));
        }
    }

    [Fact]
    public async Task AddToClaudeCodeAndCodexArguments()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("假的 CLI 是 sh 腳本，只在有 /bin/sh 的機器跑");
        var log = Path.Combine(dir, "calls.txt");
        var script = Path.Combine(dir, "fake-cli.sh");
        // 每次呼叫記一行參數（用 | 分隔）；remove 失敗（還沒加過）也沒關係
        File.WriteAllText(script, $"#!/bin/sh\nIFS='|'; echo \"$*\" >> '{log}'\ncase \"$2\" in remove) echo 'not found' >&2; exit 1;; esac\nexit 0\n");
        var tool = new Shiyin.LLM.ToolCommand("/bin/sh", [script]);
        var runner = new Shiyin.LLM.ProcessRunner();
        var r = await McpSetup.AddToClaudeCode(tool, runner, "/x/shiyin-mcp.exe", "/home/demo");
        Assert.True(r.Ok, r.Message);
        r = await McpSetup.AddToCodex(tool, runner, "/x/shiyin-mcp.exe", null);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(
        [
            "mcp|remove|--scope|user|shiyin",
            "mcp|add|--scope|user|shiyin|-e|SHIYIN_HOME=/home/demo|--|/x/shiyin-mcp.exe",
            "mcp|remove|shiyin",
            "mcp|add|shiyin|--|/x/shiyin-mcp.exe",
        ], File.ReadAllLines(log));
        // 失敗時寫 CLI 的錯誤訊息第一行
        File.WriteAllText(script, "#!/bin/sh\necho 'error: bad config' >&2\necho 'second line' >&2\nexit 2\n");
        r = await McpSetup.AddToCodex(tool, runner, "/x/shiyin-mcp.exe", null);
        Assert.False(r.Ok);
        Assert.EndsWith("error: bad config", r.Message);
        Assert.False((await McpSetup.AddToClaudeCode(null, runner, "s", null)).Ok);
    }

    /// <summary>CLI 的狀態、移除（M§143.2）：mcp get 的結束碼；Claude Code 先拿使用者範圍的，不行再讓 claude 自己找；已經不在了算移除好了</summary>
    [Fact]
    public async Task CliStatusAndRemove()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("假的 CLI 是 sh 腳本，只在有 /bin/sh 的機器跑");
        var log = Path.Combine(dir, "cli-calls.txt");
        var script = Path.Combine(dir, "fake-cli2.sh");
        var tool = new Shiyin.LLM.ToolCommand("/bin/sh", [script]);
        var runner = new Shiyin.LLM.ProcessRunner();
        // 加在專案範圍：get 成功、使用者範圍的 remove 失敗、不帶範圍的 remove 成功
        File.WriteAllText(script, $"#!/bin/sh\nIFS='|'; echo \"$*\" >> '{log}'\ncase \"$*\" in 'mcp|remove|--scope|user|shiyin') echo 'not in user scope' >&2; exit 1;; esac\nexit 0\n");
        Assert.Equal(McpClientStatus.Added, (await McpSetup.CliStatus(tool, runner)).Status);
        var r = await McpSetup.RemoveFromCli(McpClient.ClaudeCode, tool, runner);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(["mcp|get|shiyin", "mcp|remove|--scope|user|shiyin", "mcp|remove|shiyin"], File.ReadAllLines(log));
        // 已經不在（M§149.6）：Codex 看 mcp list --json 的清單，Claude Code 看 mcp get 失敗而且設定檔裡沒有；CLI 印什麼字都不看
        void Fake(string body) => File.WriteAllText(script, "#!/bin/sh\n" + body + "\n");
        async Task<McpSetup.Outcome> Remove(McpClient client) => await McpSetup.RemoveFromCli(client, tool, runner);
        Fake("case \"$2\" in list) echo '[{\"name\":\"gh\"}]'; exit 0;; esac\necho 'odd words' >&2\nexit 1");
        Assert.Equal(McpClientStatus.NotAdded, (await McpSetup.CliStatus(tool, runner)).Status);
        Assert.True((await Remove(McpClient.Codex)).Ok);
        // 還在卻移除不了：寫原因
        Fake("case \"$2\" in list) echo '[{\"name\":\"shiyin\"}]'; exit 0;; esac\necho 'permission denied' >&2\nexit 1");
        r = await Remove(McpClient.Codex);
        Assert.False(r.Ok);
        Assert.EndsWith("permission denied", r.Message);
        // 清單讀不到（CLI 自己壞掉、舊版沒有 --json）：不能說移除好了
        Fake("echo 'No MCP server named shiyin' >&2\nexit 1");
        Assert.False((await Remove(McpClient.Codex)).Ok);
        Fake("case \"$2\" in list) echo 'No MCP servers configured yet.'; exit 0;; esac\nexit 1");
        Assert.False((await Remove(McpClient.Codex)).Ok);
        // Claude Code：設定檔裡沒有拾音、沒有設定檔都是已經不在；還有、讀不懂都不算
        var config = Path.Combine(dir, "claude-config");
        Directory.CreateDirectory(config);
        tool = tool with { Environment = new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = config } };
        Fake("echo 'odd words' >&2\nexit 1");
        Assert.True((await Remove(McpClient.ClaudeCode)).Ok);
        foreach (var (text, ok) in new[] { ("""{"mcpServers":{"gh":{}}}""", true), ("{}", true), ("""{"mcpServers":{"shiyin":{}}}""", false), ("{ broken", false) })
        {
            File.WriteAllText(Path.Combine(config, ".claude.json"), text);
            r = await Remove(McpClient.ClaudeCode);
            Assert.Equal(ok, r.Ok);
            if (!ok) Assert.EndsWith("odd words", r.Message);
        }
        // remove 失敗、清單也逾時（不知道還在不在）：不能說移除好了（第一次 code review）
        Fake("case \"$2\" in list) sleep 30;; esac\necho 'busy' >&2\nexit 1");
        Assert.False((await McpSetup.RemoveFromCli(McpClient.Codex, tool, runner, TimeSpan.FromSeconds(1))).Ok);
        // 問不出來時畫面照舊（第三輪 code review）
        var unknown = new McpClientState(McpClientStatus.Unknown);
        Assert.Equal(McpClientStatus.Added, unknown.Resolved(new(McpClientStatus.Added)).Status);
        Assert.Equal(McpClientStatus.NotAdded, unknown.Resolved(new(McpClientStatus.Added), McpClientStatus.NotAdded).Status);
        Assert.Equal(McpClientStatus.NotAdded, unknown.Resolved(new(McpClientStatus.Checking)).Status);
        Assert.Equal(McpClientStatus.NotAdded, new McpClientState(McpClientStatus.NotAdded).Resolved(new(McpClientStatus.Added), McpClientStatus.Added).Status);
        Assert.False((await McpSetup.RemoveFromCli(McpClient.ClaudeCode, null, runner)).Ok);
        Assert.Equal(McpClientStatus.NotAdded, (await McpSetup.CliStatus(null, runner)).Status);
    }

    [Fact]
    public void CopyTexts()
    {
        Assert.Equal("claude mcp add --scope user shiyin -- \"C:\\A B\\shiyin-mcp.exe\"", McpSetup.ClaudeCodeCommand(@"C:\A B\shiyin-mcp.exe", null));
        Assert.Equal("claude mcp add --scope user shiyin -e \"SHIYIN_HOME=C:\\Demo\" -- \"s.exe\"", McpSetup.ClaudeCodeCommand("s.exe", @"C:\Demo"));
        var json = JsonNode.Parse(McpSetup.ConfigJson("s.exe", null))!;
        Assert.Equal("s.exe", json["mcpServers"]!["shiyin"]!["command"]!.GetValue<string>());
        Assert.Null(json["mcpServers"]!["shiyin"]!["env"]);
    }

    static void Exec(string path, string sql)
    {
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        SqliteCleanup();
    }
}
