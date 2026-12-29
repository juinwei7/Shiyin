import AppKit
import Foundation

/// 把本地 MCP 加到 AI 工具（design §44.3、§143）：啟動檔、工具表裡的工具（加入、移除、已加入）、複製設定
enum MCPSetup {
    static let serverName = "shiyin"

    struct Outcome: Equatable {
        var ok: Bool
        var message: String
    }

    // MARK: 啟動檔（D148）

    /// AI 工具登記的都是這個檔：拾音每次啟動時改寫成目前的路徑，搬家、更新後不用重新設定
    static var launcherURL: URL { Paths.home.appendingPathComponent("bin/shiyin-mcp") }

    static func launcherScript(executable: String, home: String?) -> String {
        var lines = ["#!/bin/sh", "# 拾音的 MCP 伺服器（design §44.3）。拾音每次啟動時重寫，指到目前這份拾音；不要手動改"]  // l10n-skip
        if let home { lines.append("export SHIYIN_HOME=\(shellQuote(home))") }
        lines.append("exec \(shellQuote(executable)) --mcp \"$@\"")
        return lines.joined(separator: "\n") + "\n"
    }

    enum SetupError: LocalizedError {
        case translocated
        var errorDescription: String? {
            switch self {
            case .translocated: return String(localized: "先把拾音拖進「應用程式」資料夾再打開，AI 工具才找得到它。")
            }
        }
    }

    /// 沒拖進「應用程式」就從 DMG、下載資料夾打開時，macOS 把拾音搬到暫時的路徑（App Translocation），啟動檔不能指過去（design §44.3）
    static var isTranslocated: Bool {
        #if DEBUG
        if ProcessInfo.processInfo.environment["SHIYIN_FAKE_TRANSLOCATED"] == "1" { return true }
        #endif
        return Bundle.main.bundlePath.contains("/AppTranslocation/")
    }

    /// 寫啟動檔，內容一樣就不寫。DEBUG 版沒有指定 SHIYIN_HOME 時不寫：不然使用者的 AI 工具會被指到 DEBUG 版
    @discardableResult
    static func installLauncher() throws -> URL {
        let customHome = ProcessInfo.processInfo.environment["SHIYIN_HOME"].flatMap { $0.isEmpty ? nil : Paths.home.path }
        #if DEBUG
        guard customHome != nil else { throw CocoaError(.featureUnsupported) }
        #endif
        guard !isTranslocated else { throw SetupError.translocated }
        guard let executable = Bundle.main.executableURL?.path else { throw CocoaError(.fileNoSuchFile) }
        removeQuarantine(in: Bundle.main.bundleURL)
        let url = launcherURL
        let script = launcherScript(executable: executable, home: customHome)
        if (try? String(contentsOf: url, encoding: .utf8)) != script {
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data(script.utf8).write(to: url, options: .atomic)
        }
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: url.path)
        return url
    }

    /// 拿掉 bundle 的隔離屬性（D150）：從網路下載的拾音每個檔案都有 com.apple.quarantine，AI 工具直接執行裡面的執行檔時
    /// Gatekeeper 會跳出提示、程序卡住。拾音跑得起來就代表使用者放行過。主執行檔沒有隔離屬性就不走整個 bundle（每次啟動都會叫）
    @discardableResult
    static func removeQuarantine(in bundle: URL) -> Int {
        let name = "com.apple.quarantine"
        let executable = Bundle(url: bundle)?.executableURL ?? bundle
        guard getxattr(executable.path, name, nil, 0, 0, XATTR_NOFOLLOW) >= 0 else { return 0 }
        var urls = [bundle]
        if let items = FileManager.default.enumerator(at: bundle, includingPropertiesForKeys: nil) {
            for case let url as URL in items { urls.append(url) }
        }
        var removed = 0, failed = 0
        for url in urls where getxattr(url.path, name, nil, 0, 0, XATTR_NOFOLLOW) >= 0 {
            if removexattr(url.path, name, XATTR_NOFOLLOW) == 0 { removed += 1 } else { failed += 1 }
        }
        log.info("mcp: removed quarantine from \(removed) file(s), \(failed) failed")
        return removed
    }

    static func shellQuote(_ text: String) -> String { "'" + text.replacingOccurrences(of: "'", with: "'\\''") + "'" }

    // MARK: 複製

    static var claudeCodeCommand: String { "claude mcp add --scope user \(serverName) -- \(shellQuote(launcherURL.path))" }

    static var configJSON: String {
        let object: [String: Any] = ["mcpServers": [serverName: ["command": launcherURL.path]]]
        let data = (try? JSONSerialization.data(withJSONObject: object, options: [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes])) ?? Data()
        return String(decoding: data, as: UTF8.self)
    }

    enum CopyItem { case claudeCodeCommand, configJSON }

    /// 設定頁「複製」選單的兩項：先確定啟動檔在，再放進剪貼簿
    static func copy(_ item: CopyItem) {
        _ = try? installLauncher()
        let text = item == .claudeCodeCommand ? claudeCodeCommand : configJSON
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
    }

    // MARK: Claude Code、Codex

    static func addToClaudeCode() async -> Outcome {
        guard let tool = Paths.locateTool("claude") else { return Outcome(ok: false, message: String(localized: "找不到 claude")) }
        return await register(tool, remove: ["mcp", "remove", "--scope", "user", serverName],
                              add: { ["mcp", "add", "--scope", "user", serverName, "--", $0] },
                              done: String(localized: "已加到 Claude Code，開新的對話就能用。"),
                              failed: { String(localized: "沒有加到 Claude Code：\($0)") })
    }

    static func addToCodex() async -> Outcome {
        guard let tool = Paths.locateTool("codex") else { return Outcome(ok: false, message: String(localized: "找不到 codex")) }
        return await register(tool, remove: ["mcp", "remove", serverName],
                              add: { ["mcp", "add", serverName, "--", $0] },
                              done: String(localized: "已加到 Codex，開新的對話就能用。"),
                              failed: { String(localized: "沒有加到 Codex：\($0)") })
    }

    /// 先移除同名的（不在也沒關係）再加，按兩次不會重複
    private static func register(_ tool: Paths.ToolLocation, remove: [String], add: (String) -> [String],
                                 done: String, failed: (String) -> String) async -> Outcome {
        do {
            let launcher = try installLauncher()
            _ = try? await Subprocess(tool.url, remove, environment: ShellEnvironment.applied(to: tool.environment)).run(timeout: 20)
            let result = try await Subprocess(tool.url, add(launcher.path), environment: ShellEnvironment.applied(to: tool.environment)).run(timeout: 20)
            guard result.succeeded else {
                let stdout = String(decoding: result.stdout, as: UTF8.self)
                return Outcome(ok: false, message: failed(firstLine(result.stderr.isEmpty ? stdout : result.stderr)))
            }
            return Outcome(ok: true, message: done)
        } catch {
            return Outcome(ok: false, message: failed(error.localizedDescription))
        }
    }

    private static func firstLine(_ text: String) -> String {
        let line = text.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.first { !$0.isEmpty } ?? ""
        return line.isEmpty ? String(localized: "沒有錯誤訊息") : String(line.prefix(200))
    }

    // MARK: 工具表的加入、移除、已加入（design §143.2）

    static func add(_ client: MCPClient) async -> Outcome {
        #if DEBUG
        if let refusal = debugRefusal(client) { return refusal }
        #endif
        await ShellEnvironment.load()
        if let url = client.configURL() { return addToConfigFile(client, at: url) }
        return client == .codex ? await addToCodex() : await addToClaudeCode()
    }

    static func remove(_ client: MCPClient) async -> Outcome {
        #if DEBUG
        if let refusal = debugRefusal(client) { return refusal }
        #endif
        await ShellEnvironment.load()
        guard let url = client.configURL() else { return await removeFromCLI(client) }
        do {
            let fm = FileManager.default
            // 沒有檔案、裡面沒有拾音：已經不在了，不用寫
            if fm.fileExists(atPath: url.path) {
                guard let root = MCPConfigFile.parse(try Data(contentsOf: url)) else {
                    return Outcome(ok: false, message: unreadable(client, url))
                }
                if MCPConfigFile.contains(root) { try rewrite(url, MCPConfigFile.removing(from: root)) }
            }
            return Outcome(ok: true, message: String(localized: "已從 \(client.shortName) 移除。"))
        } catch {
            return Outcome(ok: false, message: String(localized: "沒有從 \(client.shortName) 移除：\(error.localizedDescription)"))
        }
    }

    /// 設定頁打開時、加入或移除後看一次（R170.4）：JSON 看設定檔裡有沒有 mcpServers.shiyin（指到哪裡都算）；
    /// CLI 用 `mcp get` 的結束碼（會跑一下 claude、codex，背景做）
    static func status(_ client: MCPClient) async -> MCPClientStatus {
        await ShellEnvironment.load()
        if let url = client.configURL() {
            guard FileManager.default.fileExists(atPath: url.path) else { return .notAdded }
            guard let data = try? Data(contentsOf: url), let root = MCPConfigFile.parse(data) else { return .unreadable(unreadable(client, url)) }
            return MCPConfigFile.contains(root) ? .added : .notAdded
        }
        switch await cliRegistered(client) {
        case true?: return .added
        case false?: return .notAdded
        case nil: return .unknown
        }
    }

    #if DEBUG
    /// DEBUG 版不碰使用者真的 AI 工具設定（design §143.4）：JSON 的要 SHIYIN_MCP_CLIENT_HOME，CLI 的要暫存的 CLAUDE_CONFIG_DIR、CODEX_HOME
    private static func debugRefusal(_ client: MCPClient) -> Outcome? {
        let env = ProcessInfo.processInfo.environment
        let isolated = switch client {
        case .claudeCode: !(env["CLAUDE_CONFIG_DIR"] ?? "").isEmpty
        case .codex: !(env["CODEX_HOME"] ?? "").isEmpty
        default: MCPClient.debugHome != nil
        }
        return isolated ? nil : Outcome(ok: false, message: "DEBUG: set SHIYIN_MCP_CLIENT_HOME / CLAUDE_CONFIG_DIR / CODEX_HOME to a scratch folder")   // l10n-skip
    }
    #endif

    /// CLI 的工具有沒有登記拾音：`mcp get` 跑完、成功是 true、失敗是 false；跑不起來、逾時是 nil（不知道）
    private static func cliRegistered(_ client: MCPClient) async -> Bool? {
        guard let name = client.cli, let tool = Paths.locateTool(name) else { return false }
        guard let result = try? await Subprocess(tool.url, ["mcp", "get", serverName], environment: ShellEnvironment.applied(to: tool.environment)).run(timeout: 20) else { return nil }
        return result.succeeded
    }

    /// JSON 設定檔的工具（Claude Desktop、Cursor、Copilot、Antigravity、LM Studio）：只改 mcpServers.shiyin，其他設定保留
    /// （鍵的順序會變）；原檔先複製成 .bak。不是拾音看得懂的格式就不動（R170.7）
    private static func addToConfigFile(_ client: MCPClient, at url: URL) -> Outcome {
        do {
            let launcher = try installLauncher()
            let exists = FileManager.default.fileExists(atPath: url.path)
            guard let root = MCPConfigFile.parse(exists ? try Data(contentsOf: url) : nil) else {
                return Outcome(ok: false, message: unreadable(client, url))
            }
            try rewrite(url, MCPConfigFile.adding(client.entry(command: launcher.path), to: root))
            return Outcome(ok: true, message: String(localized: "已加到 \(client.shortName)，\(client.startHint)"))
        } catch {
            return Outcome(ok: false, message: String(localized: "沒有加到 \(client.shortName)：\(error.localizedDescription)"))
        }
    }

    private static func unreadable(_ client: MCPClient, _ url: URL) -> String {
        String(localized: "\(client.shortName) 的設定檔不是拾音看得懂的格式，沒有改動：\(url.path)")
    }

    /// 寫回設定檔：原檔先複製成 .bak，資料夾不在就建。設定檔是捷徑（dotfiles 管的）時寫到它指的檔，不把捷徑換成檔案
    static func rewrite(_ url: URL, _ root: [String: Any]) throws {
        let fm = FileManager.default
        let target = url.resolvingSymlinksInPath()
        // 原本的權限（例如 0600：別的工具的 token 放在 env 裡）：暫存檔一開始就用這個權限建（沒有檔案時 0644），
        // 寫完再換上去，中間不會有一瞬間變成別人讀得到
        let permissions = ((try? fm.attributesOfItem(atPath: target.path))?[.posixPermissions] as? NSNumber)?.uint16Value ?? 0o644
        if fm.fileExists(atPath: target.path) {
            let backup = target.appendingPathExtension("bak")
            try? fm.removeItem(at: backup)
            try fm.copyItem(at: target, to: backup)
        }
        try fm.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
        let temp = target.deletingLastPathComponent().appendingPathComponent(".\(target.lastPathComponent).shiyin-tmp")
        unlink(temp.path)
        let fd = open(temp.path, O_WRONLY | O_CREAT | O_EXCL, mode_t(permissions))
        guard fd >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        do {
            let handle = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
            try handle.write(contentsOf: MCPConfigFile.encode(root))
            try handle.synchronize()
            try handle.close()
            guard Darwin.rename(temp.path, target.path) == 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        } catch {
            unlink(temp.path)
            throw error
        }
    }

    /// Claude Code 先拿使用者範圍的（拾音加的都在這裡），不在的話再讓 claude 自己找（使用者自己加在別的範圍）
    private static func removeFromCLI(_ client: MCPClient) async -> Outcome {
        guard let name = client.cli, let tool = Paths.locateTool(name) else {
            return Outcome(ok: false, message: String(localized: "找不到 \(client.cli ?? client.name)"))
        }
        let attempts = client == .claudeCode ? [["mcp", "remove", "--scope", "user", serverName], ["mcp", "remove", serverName]]
                                             : [["mcp", "remove", serverName]]
        var reason = ""
        for args in attempts {
            do {
                let result = try await Subprocess(tool.url, args, environment: ShellEnvironment.applied(to: tool.environment)).run(timeout: 20)
                if result.succeeded { return Outcome(ok: true, message: String(localized: "已從 \(client.shortName) 移除。")) }
                reason = firstLine(result.stderr.isEmpty ? String(decoding: result.stdout, as: UTF8.self) : result.stderr)
            } catch {
                reason = error.localizedDescription
            }
        }
        // 已經不在了（在別的地方移除過）：當成移除好了。CLI 自己壞掉（設定檔損毀、要更新）、逾時都不算，照實回報移除失敗
        if await alreadyRemoved(client, tool) { return Outcome(ok: true, message: String(localized: "已從 \(client.shortName) 移除。")) }
        return Outcome(ok: false, message: String(localized: "沒有從 \(client.shortName) 移除：\(reason)"))
    }

    /// 它的設定裡是不是已經沒有拾音了（design §149.6）：Codex 看 `mcp list --json`；Claude Code 沒有 JSON 的清單，
    /// `mcp get` 跑完失敗而且設定檔讀得懂、裡面沒有才算
    private static func alreadyRemoved(_ client: MCPClient, _ tool: Paths.ToolLocation) async -> Bool {
        let environment = ShellEnvironment.applied(to: tool.environment)
        let arguments = client == .codex ? ["mcp", "list", "--json"] : ["mcp", "get", serverName]
        guard let result = try? await Subprocess(tool.url, arguments, environment: environment).run(timeout: 20), result.reason == .exit else { return false }
        if client == .codex { return result.succeeded && MCPConfigFile.listLacksShiyin(result.stdout) }
        guard !result.succeeded else { return false }
        let folder = environment["CLAUDE_CONFIG_DIR"].flatMap { $0.isEmpty ? nil : URL(fileURLWithPath: $0, isDirectory: true) }
            ?? FileManager.default.homeDirectoryForCurrentUser
        let config = folder.appendingPathComponent(".claude.json")
        guard FileManager.default.fileExists(atPath: config.path) else { return true }
        guard let root = (try? Data(contentsOf: config)).flatMap({ MCPConfigFile.parse($0) }) else { return false }
        return !MCPConfigFile.contains(root)
    }
}

/// 會議連結（design §44.5）：shiyin://open?meeting=<id>&t=<秒數>
enum MeetingLink {
    static func parse(_ url: URL) -> (meetingId: Int64, seconds: Double?)? {
        guard url.scheme == "shiyin", url.host == "open",
              let items = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems,
              let id = items.first(where: { $0.name == "meeting" })?.value.flatMap({ Int64($0) }) else { return nil }
        return (id, items.first { $0.name == "t" }?.value.flatMap { Double($0) }.map { max(0, $0) })
    }
}
