import Foundation
import os

/// 一鍵加到的 AI 工具（design §143.1）：設定頁的清單、加入、移除、DEBUG 指令都照這張表，順序就是清單的順序
enum MCPClient: String, CaseIterable, Identifiable, Sendable {
    case claudeCode, codex, claudeDesktop, cursor, copilot, antigravity, lmStudio

    var id: String { rawValue }

    /// 顯示的名字（照官方現在的叫法）
    var name: String {
        switch self {
        case .claudeCode: "Claude Code"
        case .codex: "Codex"
        case .claudeDesktop: "Claude Desktop"
        case .cursor: String(localized: "Cursor（Grok Build）")
        case .copilot: "GitHub Copilot"
        case .antigravity: "Antigravity"
        case .lmStudio: "LM Studio"
        }
    }

    /// 用 CLI 加的（claude、codex）；其他寫 JSON 設定檔
    var cli: String? {
        switch self {
        case .claudeCode: "claude"
        case .codex: "codex"
        default: nil
        }
    }

    /// 句子裡用的名字：Cursor 改名後 app 叫 Grok Build（清單上兩個名字都寫）
    var shortName: String { self == .cursor ? "Grok Build" : name }

    /// 加入後怎麼開始用：CLI 的開新對話就有，其他要重新開啟那個程式（Copilot 是 VS Code 或 Copilot CLI）
    var startHint: String {
        if cli != nil { return String(localized: "開新的對話就能用。") }
        return String(localized: "重新開啟 \(self == .copilot ? String(localized: "VS Code 或 Copilot CLI") : shortName) 後就能用。")
    }

    // MARK: 設定檔、有沒有裝

    /// 找設定檔、判斷有沒有裝的家目錄。DEBUG 可以用 SHIYIN_MCP_CLIENT_HOME 指到暫存資料夾，不碰使用者真的設定檔（design §143.4）
    static var home: URL {
        #if DEBUG
        if let path = debugHome { return URL(fileURLWithPath: path, isDirectory: true) }
        #endif
        return FileManager.default.homeDirectoryForCurrentUser
    }

    #if DEBUG
    static var debugHome: String? {
        ProcessInfo.processInfo.environment["SHIYIN_MCP_CLIENT_HOME"].flatMap { $0.isEmpty ? nil : $0 }
    }
    #endif

    /// 只看 home 底下（DEBUG 指到暫存資料夾時，不看系統的 /Applications 和 COPILOT_HOME）
    private static var isolated: Bool {
        #if DEBUG
        return debugHome != nil
        #else
        return false
        #endif
    }

    /// JSON 設定檔的位置；CLI 的工具是 nil
    func configURL(home: URL = MCPClient.home, environment: [String: String] = ShellEnvironment.current) -> URL? {
        func at(_ path: String) -> URL { home.appendingPathComponent(path) }
        switch self {
        case .claudeCode, .codex: return nil
        case .claudeDesktop: return at("Library/Application Support/Claude/claude_desktop_config.json")
        case .cursor: return at(".cursor/mcp.json")
        case .copilot:
            // VS Code 和 Copilot CLI 共用（design §143.1）；有設 COPILOT_HOME 就在那裡
            if !Self.isolated, let custom = environment["COPILOT_HOME"], !custom.isEmpty {
                return URL(fileURLWithPath: custom, isDirectory: true).appendingPathComponent("mcp-config.json")
            }
            return at(".copilot/mcp-config.json")
        case .antigravity: return at(".gemini/config/mcp_config.json")
        case .lmStudio:
            // 官方文件只說在 app 裡打開；一般是 ~/.lmstudio，有的 Mac 版放在 ~/.cache/lm-studio
            let cache = at(".cache/lm-studio")
            if !Self.exists(at(".lmstudio")), Self.exists(cache) { return cache.appendingPathComponent("mcp.json") }
            return at(".lmstudio/mcp.json")
        }
    }

    /// 這台 Mac 上有沒有這個工具（R170.1）：CLI 找得到執行檔；其他看設定資料夾或 app
    var installed: Bool {
        let home = Self.home
        func folder(_ path: String) -> Bool { Self.exists(home.appendingPathComponent(path)) }
        func app(_ names: String...) -> Bool {
            names.contains { name in
                let places = Self.isolated ? [home.path + "/Applications"] : ["/Applications", home.path + "/Applications"]
                return places.contains { Self.exists(URL(fileURLWithPath: "\($0)/\(name).app")) }
            }
        }
        switch self {
        case .claudeCode, .codex: return cli.flatMap { Paths.locateTool($0) } != nil
        case .claudeDesktop: return app("Claude")
        case .cursor: return folder(".cursor") || app("Cursor", "Grok Build")
        case .copilot: return configURL().map { Self.exists($0.deletingLastPathComponent()) } == true || app("Visual Studio Code")
        case .antigravity: return folder(".gemini/config") || app("Antigravity")
        case .lmStudio: return folder(".lmstudio") || folder(".cache/lm-studio") || app("LM Studio")
        }
    }

    private static func exists(_ url: URL) -> Bool { FileManager.default.fileExists(atPath: url.path) }

    /// 設定檔裡登記的那一筆（design §143.1）：Cursor、Copilot 要寫 type；Copilot 的範例都有 tools
    func entry(command: String) -> [String: Any] {
        switch self {
        case .cursor: ["type": "stdio", "command": command]
        case .copilot: ["type": "stdio", "command": command, "tools": ["*"]]
        default: ["command": command]
        }
    }
}

/// 一個工具現在的狀態（R170.4、R170.7）
enum MCPClientStatus: Equatable, Sendable {
    /// CLI 的還在問（`claude mcp get`）
    case checking
    case notAdded
    case added
    /// 設定檔不是拾音看得懂的格式：不動它，那一列寫原因
    case unreadable(String)
    /// CLI 問不出來（`mcp get` 逾時、跑不起來）：畫面照舊顯示上次的狀態，不能當成「沒加」（不然已加入的那一列會變回「加入」、沒有「⋯」可以移除）
    case unknown

    /// 問不出來時用什麼顯示：上次知道的；剛加入、移除完的照那個動作的結果；都沒有才當成沒加（「加入」再按一次結果一樣）
    func resolved(previous: MCPClientStatus?, expected: MCPClientStatus? = nil) -> MCPClientStatus {
        guard self == .unknown else { return self }
        if let expected { return expected }
        if let previous, previous != .checking, previous != .unknown { return previous }
        return .notAdded
    }
}

/// JSON 設定檔的讀寫（design §143.2）：只動 mcpServers.shiyin，其他照留
enum MCPConfigFile {
    /// 拾音看得懂的設定檔：JSON 物件、mcpServers 不在或是物件。沒有檔案、空白的檔案當成空物件；看不懂是 nil
    static func parse(_ data: Data?) -> [String: Any]? {
        guard let data, !String(decoding: data, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return [:] }
        guard let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              root["mcpServers"] == nil || root["mcpServers"] is [String: Any],
              !hasDuplicateKeys(data) else { return nil }
        return root
    }

    /// `codex mcp list --json` 的清單裡沒有拾音（清單看不懂不算沒有）
    static func listLacksShiyin(_ output: Data) -> Bool {
        guard let list = try? JSONSerialization.jsonObject(with: output) as? [[String: Any]] else { return false }
        return !list.contains { $0["name"] as? String == MCPSetup.serverName }
    }

    /// 同一個物件裡有重複的鍵：JSONSerialization 留第一個，那些工具（JavaScript）用最後一個，寫回去會丟掉真正在用的那份，
    /// 當成看不懂、不動它（第一次 code review）。只在 JSONSerialization 讀得懂之後叫（格式是對的）
    static func hasDuplicateKeys(_ data: Data) -> Bool {
        let bytes = [UInt8](data)
        let quote = UInt8(ascii: "\""), backslash = UInt8(ascii: "\\"), colon = UInt8(ascii: ":")
        let spaces: Set<UInt8> = [0x20, 0x09, 0x0A, 0x0D]
        var objects: [Set<String>?] = []   // 每一層：物件是看過的鍵，陣列是 nil
        var i = 0
        while i < bytes.count {
            switch bytes[i] {
            case UInt8(ascii: "{"): objects.append([])
            case UInt8(ascii: "["): objects.append(nil)
            case UInt8(ascii: "}"), UInt8(ascii: "]"): _ = objects.popLast()
            case quote:
                var end = i + 1, escaped = false
                while end < bytes.count {
                    if escaped { escaped = false } else if bytes[end] == backslash { escaped = true } else if bytes[end] == quote { break }
                    end += 1
                }
                var next = end + 1
                while next < bytes.count, spaces.contains(bytes[next]) { next += 1 }
                if next < bytes.count, bytes[next] == colon, let last = objects.last, var keys = last {
                    let raw = Data(bytes[i...min(end, bytes.count - 1)])
                    let key = (try? JSONSerialization.jsonObject(with: raw, options: .fragmentsAllowed) as? String) ?? String(decoding: raw, as: UTF8.self)
                    if keys.contains(key) { return true }
                    keys.insert(key)
                    objects[objects.count - 1] = keys
                }
                i = end
            default: break
            }
            i += 1
        }
        return false
    }

    static func contains(_ root: [String: Any]) -> Bool {
        (root["mcpServers"] as? [String: Any])?[MCPSetup.serverName] != nil
    }

    static func adding(_ entry: [String: Any], to root: [String: Any]) -> [String: Any] {
        var root = root
        var servers = root["mcpServers"] as? [String: Any] ?? [:]
        servers[MCPSetup.serverName] = entry
        root["mcpServers"] = servers
        return root
    }

    static func removing(from root: [String: Any]) -> [String: Any] {
        guard var servers = root["mcpServers"] as? [String: Any] else { return root }
        var root = root
        servers[MCPSetup.serverName] = nil
        root["mcpServers"] = servers
        return root
    }

    /// 排序過的鍵、縮排（同以前寫 Claude Desktop 的樣子，一字不差）
    static func encode(_ root: [String: Any]) throws -> Data {
        try JSONSerialization.data(withJSONObject: root, options: [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes])
    }
}

/// 使用者在 shell 設的、跟 AI 工具設定位置有關的環境變數（design §143.1）：從 Finder、Dock 開的 app 拿不到 shell 的環境變數，
/// 用使用者的登入 shell 讀一次（`-l -i` 才會讀 .zprofile、.zshrc；前後有標記，rc 檔印出別的東西不會混進來；5 秒逾時）。
/// app 自己的環境變數優先（從終端機開的就有）。DEBUG 不讀（測試不碰使用者真的設定），SHIYIN_DEBUG_LOGIN_SHELL 指到假的 shell 時才讀
enum ShellEnvironment {
    static let names = ["CLAUDE_CONFIG_DIR", "CODEX_HOME", "COPILOT_HOME"]
    private struct State: Sendable {
        var values: [String: String]?
        var failedAt: Date?
        var running: Task<Void, Never>?
    }
    private static let state = OSAllocatedUnfairLock(initialState: State())

    /// 讀成功就記住（之後改了 shell 設定要重開拾音）；同時叫的等同一次；讀失敗（逾時、沒有標記）不記，60 秒後再試
    static func load() async {
        let task: Task<Void, Never>? = state.withLock { s in
            if s.values != nil { return nil }
            if let failed = s.failedAt, Date().timeIntervalSince(failed) < 60 { return nil }
            if let running = s.running { return running }
            let started = Task { await read() }
            s.running = started
            return started
        }
        await task?.value
    }

    private static func read() async {
        // 沒有 shell 可以讀（DEBUG）、shell 的設定檔沒寫到這幾個變數（大部分人）：當成讀到了、沒有值，不跑 shell
        // （互動式 shell 會跑 .zshrc 裡的所有東西：碰到桌面、文件夾會跳系統的權限詢問，也可能很慢）
        var values: [String: String]? = [:]
        if let shell = loginShell(), rcFilesMention(home: FileManager.default.homeDirectoryForCurrentUser) {
            let script = "echo \(begin); /usr/bin/printenv; echo \(end)"   // sh、zsh、bash、fish、tcsh 都看得懂
            let result = try? await Subprocess(URL(fileURLWithPath: shell), arguments(shell: shell, script: script),
                                               environment: Paths.subprocessEnvironment()).run(timeout: 5)
            values = result.flatMap { parse(String(decoding: $0.stdout, as: UTF8.self)) }
        }
        let loaded = values
        state.withLock { s in
            s.running = nil
            if let loaded { s.values = loaded } else { s.failedAt = Date() }
        }
    }

    /// 這幾個變數現在的值：app 自己的優先，沒有才用 shell 的（還沒讀到就只有 app 自己的）
    static var current: [String: String] {
        let process = ProcessInfo.processInfo.environment
        var merged = state.withLock { $0.values } ?? [:]
        for name in names { if let value = process[name], !value.isEmpty { merged[name] = value } }
        return merged
    }

    /// 給 claude、codex 子程序的環境變數補上 shell 設的這幾個（原本有的不蓋）
    static func applied(to environment: [String: String]) -> [String: String] {
        var result = environment
        for (name, value) in current where (result[name] ?? "").isEmpty { result[name] = value }
        return result
    }

    static let begin = "__SHIYIN_ENV_BEGIN__", end = "__SHIYIN_ENV_END__"

    #if DEBUG
    /// 單元測試用：清掉讀過的值
    static func resetForTesting() { state.withLock { $0 = State() } }
    #endif

    /// 登入 shell 的參數：csh、tcsh 的 `-l` 只能單獨用，改成 `-c`（會讀 .tcshrc、.cshrc，setenv 通常寫在那裡）；其他（sh、zsh、bash、fish）`-l -i -c`
    static func arguments(shell: String, script: String) -> [String] {
        ["csh", "tcsh"].contains((shell as NSString).lastPathComponent) ? ["-c", script] : ["-l", "-i", "-c", script]
    }

    /// printenv 的輸出：只看標記中間、只留 names 裡有值的；沒有完整的標記（逾時被截斷、shell 沒跑到）是 nil
    static func parse(_ output: String) -> [String: String]? {
        guard let from = output.range(of: begin + "\n"), let to = output.range(of: "\n" + end, range: from.upperBound..<output.endIndex)
        else { return nil }
        var values: [String: String] = [:]
        for line in output[from.upperBound..<to.lowerBound].split(separator: "\n") {
            guard let eq = line.firstIndex(of: "=") else { continue }
            let name = String(line[..<eq]), value = String(line[line.index(after: eq)...])
            if names.contains(name), !value.isEmpty { values[name] = value }
        }
        return values
    }

    /// shell 的設定檔有沒有寫到這幾個變數：家目錄底下常見的那幾個、ZDOTDIR 常放的 ~/.config/zsh、fish 的 conf.d 和
    /// fish_variables（set -Ux）、oh-my-zsh 的 custom。寫在其他地方 source 進來的讀不到，照預設的位置
    static func rcFilesMention(home: URL) -> Bool {
        #if DEBUG
        if !(ProcessInfo.processInfo.environment["SHIYIN_DEBUG_LOGIN_SHELL"] ?? "").isEmpty { return true }
        #endif
        let fm = FileManager.default
        var files = [".zshenv", ".zprofile", ".zshrc", ".zlogin", ".zshrc.local", ".bash_profile", ".bashrc", ".bash_login", ".profile",
                     ".config/zsh/.zshenv", ".config/zsh/.zprofile", ".config/zsh/.zshrc", ".config/zsh/.zlogin",
                     ".config/fish/config.fish", ".config/fish/fish_variables", ".tcshrc", ".cshrc", ".login"]
            .map { home.appendingPathComponent($0) }
        for folder in [".config/fish/conf.d", ".oh-my-zsh/custom", ".config/zsh"] {
            let url = home.appendingPathComponent(folder)
            files += ((try? fm.contentsOfDirectory(at: url, includingPropertiesForKeys: nil)) ?? [])
                .filter { ["fish", "zsh", "sh"].contains($0.pathExtension) }
        }
        return files.contains { file in
            guard let text = try? String(contentsOf: file, encoding: .utf8) else { return false }
            return names.contains { text.contains($0) }
        }
    }

    private static func loginShell() -> String? {
        #if DEBUG
        guard let fake = ProcessInfo.processInfo.environment["SHIYIN_DEBUG_LOGIN_SHELL"], !fake.isEmpty else { return nil }
        return fake
        #else
        guard let entry = getpwuid(getuid()), let shell = entry.pointee.pw_shell else { return nil }
        let path = String(cString: shell)
        return FileManager.default.isExecutableFile(atPath: path) ? path : nil
        #endif
    }
}
