import XCTest
@testable import Shiyin

/// 一鍵加到更多 AI 工具（R170、design §143）：設定檔的合併、移除，工具表的路徑
final class MCPClientTests: XCTestCase {
    private func json(_ text: String) -> Data { Data(text.utf8) }

    func testParse() throws {
        // 沒有檔案、空白的檔案：空物件
        XCTAssertEqual(MCPConfigFile.parse(nil)?.count, 0)
        XCTAssertEqual(MCPConfigFile.parse(json(" \n"))?.count, 0)
        // 不是 JSON 物件、mcpServers 不是物件、有註解：看不懂，不動（R170.7）
        XCTAssertNil(MCPConfigFile.parse(json("[1, 2]")))
        XCTAssertNil(MCPConfigFile.parse(json(#"{"mcpServers": 3}"#)))
        XCTAssertNil(MCPConfigFile.parse(json("{\n  // 註解\n  \"mcpServers\": {}\n}")))
        XCTAssertNil(MCPConfigFile.parse(json("{")))
        // 重複的鍵：工具用最後一個，拾音讀到第一個，寫回去會丟掉真正在用的，不動（第一次 code review）
        XCTAssertNil(MCPConfigFile.parse(json(#"{"mcpServers": {"a": {}}, "mcpServers": {"b": {}}}"#)))
        XCTAssertNil(MCPConfigFile.parse(json(#"{"mcpServers": {"a": {"x": 1, "x": 2}}}"#)))
        XCTAssertNil(MCPConfigFile.parse(json(#"{"a": 1, "\u0061": 2}"#)))
        // 不同物件裡同名、值裡面像鍵的字串、陣列裡的物件：不算重複
        XCTAssertNotNil(MCPConfigFile.parse(json(#"{"a": {"command": "x"}, "b": {"command": "y"}, "c": "d:\"e\": 1", "list": [{"k": 1}, {"k": 2}]}"#)))
        let root = try XCTUnwrap(MCPConfigFile.parse(json(#"{"theme": "dark", "mcpServers": {"shiyin": {"command": "/old"}}}"#)))
        XCTAssertTrue(MCPConfigFile.contains(root))
        XCTAssertFalse(MCPConfigFile.contains(try XCTUnwrap(MCPConfigFile.parse(json(#"{"mcpServers": {"other": {}}}"#)))))
    }

    func testAddKeepsOtherSettingsAndIsIdempotent() throws {
        let original = try XCTUnwrap(MCPConfigFile.parse(json(#"{"theme": "dark", "mcpServers": {"other": {"command": "x"}}}"#)))
        let entry = MCPClient.cursor.entry(command: "/Users/a/Library/Application Support/Shiyin/bin/shiyin-mcp")
        let once = MCPConfigFile.adding(entry, to: original)
        let twice = MCPConfigFile.adding(entry, to: once)
        XCTAssertEqual(try MCPConfigFile.encode(once), try MCPConfigFile.encode(twice))
        let decoded = try XCTUnwrap(JSONSerialization.jsonObject(with: MCPConfigFile.encode(twice)) as? [String: Any])
        XCTAssertEqual(decoded["theme"] as? String, "dark")
        let servers = try XCTUnwrap(decoded["mcpServers"] as? [String: Any])
        XCTAssertEqual(servers.count, 2)
        XCTAssertEqual((servers["other"] as? [String: Any])?["command"] as? String, "x")
        XCTAssertEqual(servers["shiyin"] as? [String: String], ["type": "stdio", "command": "/Users/a/Library/Application Support/Shiyin/bin/shiyin-mcp"])
    }

    /// Claude Desktop 寫出來的跟以前（addToClaudeDesktop）一字不差：排序過的鍵、縮排、斜線不跳脫、沒有結尾換行
    func testClaudeDesktopOutputUnchanged() throws {
        let root = MCPConfigFile.adding(MCPClient.claudeDesktop.entry(command: "/Users/a/Library/Application Support/Shiyin/bin/shiyin-mcp"),
                                        to: try XCTUnwrap(MCPConfigFile.parse(json(#"{"globalShortcut": "Alt+Space"}"#))))
        let text = String(decoding: try MCPConfigFile.encode(root), as: UTF8.self)
        XCTAssertEqual(text, """
        {
          "globalShortcut" : "Alt+Space",
          "mcpServers" : {
            "shiyin" : {
              "command" : "/Users/a/Library/Application Support/Shiyin/bin/shiyin-mcp"
            }
          }
        }
        """)
    }

    func testRemoveOnlyTakesShiyin() throws {
        let root = try XCTUnwrap(MCPConfigFile.parse(json(#"{"theme": "dark", "mcpServers": {"other": {"command": "x"}, "shiyin": {"command": "y"}}}"#)))
        let removed = MCPConfigFile.removing(from: root)
        XCTAssertFalse(MCPConfigFile.contains(removed))
        XCTAssertEqual(removed["theme"] as? String, "dark")
        XCTAssertEqual((removed["mcpServers"] as? [String: Any])?.keys.sorted(), ["other"])
        // 沒有 mcpServers：照舊
        XCTAssertEqual(try MCPConfigFile.encode(MCPConfigFile.removing(from: ["a": 1])), try MCPConfigFile.encode(["a": 1]))
    }

    /// 每個工具一筆的樣子（design §143.1）
    func testEntries() {
        XCTAssertEqual(MCPClient.claudeDesktop.entry(command: "/l") as? [String: String], ["command": "/l"])
        XCTAssertEqual(MCPClient.cursor.entry(command: "/l") as? [String: String], ["type": "stdio", "command": "/l"])
        let copilot = MCPClient.copilot.entry(command: "/l")
        XCTAssertEqual(copilot["type"] as? String, "stdio")
        XCTAssertEqual(copilot["tools"] as? [String], ["*"])
        XCTAssertEqual(MCPClient.antigravity.entry(command: "/l") as? [String: String], ["command": "/l"])
        XCTAssertEqual(MCPClient.lmStudio.entry(command: "/l") as? [String: String], ["command": "/l"])
        // 句子裡的名字：Cursor 改名後的 app 叫 Grok Build
        XCTAssertEqual(MCPClient.cursor.shortName, "Grok Build")
        XCTAssertEqual(MCPClient.claudeDesktop.shortName, "Claude Desktop")
    }

    /// 工具表的設定檔位置（design §143.1）
    func testConfigPaths() throws {
        let home = FileManager.default.temporaryDirectory.appendingPathComponent("mcp-clients-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: home) }
        func path(_ client: MCPClient, _ env: [String: String] = [:]) -> String? {
            client.configURL(home: home, environment: env)?.path.replacingOccurrences(of: home.path, with: "~")
        }
        XCTAssertNil(path(.claudeCode))
        XCTAssertNil(path(.codex))
        XCTAssertEqual(path(.claudeDesktop), "~/Library/Application Support/Claude/claude_desktop_config.json")
        XCTAssertEqual(path(.cursor), "~/.cursor/mcp.json")
        XCTAssertEqual(path(.copilot), "~/.copilot/mcp-config.json")
        XCTAssertEqual(path(.copilot, ["COPILOT_HOME": "/tmp/cp"]), "/tmp/cp/mcp-config.json")
        XCTAssertEqual(path(.antigravity), "~/.gemini/config/mcp_config.json")
        // LM Studio：一般是 ~/.lmstudio；只有 ~/.cache/lm-studio 的時候用那裡
        XCTAssertEqual(path(.lmStudio), "~/.lmstudio/mcp.json")
        try FileManager.default.createDirectory(at: home.appendingPathComponent(".cache/lm-studio"), withIntermediateDirectories: true)
        XCTAssertEqual(path(.lmStudio), "~/.cache/lm-studio/mcp.json")
        try FileManager.default.createDirectory(at: home.appendingPathComponent(".lmstudio"), withIntermediateDirectories: true)
        XCTAssertEqual(path(.lmStudio), "~/.lmstudio/mcp.json")
    }

    /// 登入 shell 的 printenv（design §143.1）：只看標記中間、只留那三個變數，rc 檔印出的別的東西不算
    func testShellEnvironmentParse() {
        let b = ShellEnvironment.begin, e = ShellEnvironment.end
        let output = "Welcome!\nCLAUDE_CONFIG_DIR=/noise\n\(b)\nPATH=/usr/bin\nCLAUDE_CONFIG_DIR=/Users/a/.claude-work\nCOPILOT_HOME=/x=y\nCODEX_HOME=\n\(e)\nbye\n"
        XCTAssertEqual(ShellEnvironment.parse(output), ["CLAUDE_CONFIG_DIR": "/Users/a/.claude-work", "COPILOT_HOME": "/x=y"])
        XCTAssertNil(ShellEnvironment.parse("no markers"))
        XCTAssertNil(ShellEnvironment.parse("\(b)\nCODEX_HOME=/c"))   // 沒有結尾（逾時被截斷）不算
        XCTAssertEqual(ShellEnvironment.parse("\(b)\nPATH=/x\n\(e)\n"), [:])   // 讀到了、沒有設
        // 原本有的不蓋
        XCTAssertEqual(ShellEnvironment.applied(to: ["CLAUDE_CONFIG_DIR": "/keep"])["CLAUDE_CONFIG_DIR"], "/keep")
    }

    /// 真的跑一次（假的登入 shell：先印別的字，再照 -c 的指令跑）：讀到 shell 設的值，claude、codex 的子程序會帶上
    func testShellEnvironmentLoad() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-shell-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir); unsetenv("SHIYIN_DEBUG_LOGIN_SHELL"); ShellEnvironment.resetForTesting() }
        let shell = dir.appendingPathComponent("fake-shell")
        try "#!/bin/sh\necho 'Last login: banner'\n[ \"$1 $2 $3\" = '-l -i -c' ] || exit 9\nexport CODEX_HOME=/tmp/shell-codex\nexec /bin/sh -c \"$4\"\n"
            .write(to: shell, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: shell.path)
        ShellEnvironment.resetForTesting()
        setenv("SHIYIN_DEBUG_LOGIN_SHELL", shell.path, 1)
        await ShellEnvironment.load()
        if (ProcessInfo.processInfo.environment["CODEX_HOME"] ?? "").isEmpty {
            XCTAssertEqual(ShellEnvironment.current["CODEX_HOME"], "/tmp/shell-codex")
            XCTAssertEqual(ShellEnvironment.applied(to: ["PATH": "/usr/bin"])["CODEX_HOME"], "/tmp/shell-codex")
        }
    }

    /// 問不出來（逾時）時顯示什麼：上次的、剛做完的動作的結果，都沒有才當沒加
    func testUnknownStatusResolved() {
        XCTAssertEqual(MCPClientStatus.unknown.resolved(previous: .added), .added)
        XCTAssertEqual(MCPClientStatus.unknown.resolved(previous: .added, expected: .notAdded), .notAdded)
        XCTAssertEqual(MCPClientStatus.unknown.resolved(previous: .checking), .notAdded)
        XCTAssertEqual(MCPClientStatus.unknown.resolved(previous: nil), .notAdded)
        XCTAssertEqual(MCPClientStatus.notAdded.resolved(previous: .added, expected: .added), .notAdded)   // 問得出來就照問到的
    }

    /// 改寫設定檔保留原本的權限（0600 的不能變成 0644：別的工具的 token 可能在裡面）
    func testRewriteKeepsPermissions() throws {
        let home = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-perm-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: home) }
        let url = home.appendingPathComponent(".cursor/mcp.json")
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(#"{"mcpServers": {"gh": {"command": "x", "env": {"TOKEN": "t"}}}}"#.utf8).write(to: url)
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
        let root = try XCTUnwrap(MCPConfigFile.parse(try Data(contentsOf: url)))
        try MCPSetup.rewrite(url, MCPConfigFile.adding(MCPClient.cursor.entry(command: "/x/shiyin-mcp"), to: root))
        XCTAssertTrue(MCPConfigFile.contains(try XCTUnwrap(MCPConfigFile.parse(try Data(contentsOf: url)))))
        let mode = try FileManager.default.attributesOfItem(atPath: url.path)[.posixPermissions] as? NSNumber
        XCTAssertEqual(mode?.intValue, 0o600)
        // 沒有原檔時 0644；暫存檔不會留下來
        let fresh = home.appendingPathComponent(".lmstudio/mcp.json")
        try MCPSetup.rewrite(fresh, MCPConfigFile.adding(MCPClient.lmStudio.entry(command: "/x"), to: [:]))
        XCTAssertEqual((try FileManager.default.attributesOfItem(atPath: fresh.path)[.posixPermissions] as? NSNumber)?.intValue, 0o644)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: url.deletingLastPathComponent().path).sorted(), ["mcp.json", "mcp.json.bak"])
    }

    /// 移除失敗時只有 `mcp get` 明確說找不到才算已經不在（CLI 自己壞掉的失敗不算）
    func testSaysNotFound() {
        XCTAssertTrue(MCPConfigFile.saysNotFound("No MCP server found with name: shiyin"))
        XCTAssertTrue(MCPConfigFile.saysNotFound("Error: No MCP server named 'shiyin' found."))
        XCTAssertFalse(MCPConfigFile.saysNotFound("SyntaxError: Unexpected token in ~/.claude.json"))
        XCTAssertFalse(MCPConfigFile.saysNotFound("Error: config file not found"))
        XCTAssertFalse(MCPConfigFile.saysNotFound("env: node: not found"))
        XCTAssertFalse(MCPConfigFile.saysNotFound(""))
    }

    /// csh、tcsh 的 -l 只能單獨用
    func testLoginShellArguments() {
        XCTAssertEqual(ShellEnvironment.arguments(shell: "/bin/zsh", script: "s"), ["-l", "-i", "-c", "s"])
        XCTAssertEqual(ShellEnvironment.arguments(shell: "/opt/homebrew/bin/fish", script: "s"), ["-l", "-i", "-c", "s"])
        XCTAssertEqual(ShellEnvironment.arguments(shell: "/bin/tcsh", script: "s"), ["-c", "s"])
        XCTAssertEqual(ShellEnvironment.arguments(shell: "/bin/csh", script: "s"), ["-c", "s"])
    }

    /// shell 的設定檔有寫到那幾個變數才跑登入 shell（大部分人不跑）
    func testRcFilesMention() throws {
        let home = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-rc-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: home) }
        guard (ProcessInfo.processInfo.environment["SHIYIN_DEBUG_LOGIN_SHELL"] ?? "").isEmpty else { return }
        XCTAssertFalse(ShellEnvironment.rcFilesMention(home: home))
        try "export PATH=/opt/homebrew/bin:$PATH\nalias ll='ls -l'\n".write(to: home.appendingPathComponent(".zshrc"), atomically: true, encoding: .utf8)
        XCTAssertFalse(ShellEnvironment.rcFilesMention(home: home))
        try FileManager.default.createDirectory(at: home.appendingPathComponent(".config/fish"), withIntermediateDirectories: true)
        try "set -gx COPILOT_HOME ~/cfg/copilot\n".write(to: home.appendingPathComponent(".config/fish/config.fish"), atomically: true, encoding: .utf8)
        XCTAssertTrue(ShellEnvironment.rcFilesMention(home: home))
        // fish 的 set -Ux 存在 fish_variables、ZDOTDIR 的 ~/.config/zsh 也看
        try FileManager.default.removeItem(at: home.appendingPathComponent(".config/fish/config.fish"))
        XCTAssertFalse(ShellEnvironment.rcFilesMention(home: home))
        try "SETUVAR CODEX_HOME:/Users/a/cfg/codex\n".write(to: home.appendingPathComponent(".config/fish/fish_variables"), atomically: true, encoding: .utf8)
        XCTAssertTrue(ShellEnvironment.rcFilesMention(home: home))
        try FileManager.default.removeItem(at: home.appendingPathComponent(".config/fish/fish_variables"))
        try FileManager.default.createDirectory(at: home.appendingPathComponent(".config/zsh"), withIntermediateDirectories: true)
        try "export CLAUDE_CONFIG_DIR=~/.claude-work\n".write(to: home.appendingPathComponent(".config/zsh/.zshrc"), atomically: true, encoding: .utf8)
        XCTAssertTrue(ShellEnvironment.rcFilesMention(home: home))
    }
}
