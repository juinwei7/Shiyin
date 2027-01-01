import Foundation

/// 拾音所有檔案的位置（design §3）。資料一律放 SHIYIN_HOME，不放專案資料夾。
enum Paths {
    static let home: URL = {
        if let custom = ProcessInfo.processInfo.environment["SHIYIN_HOME"], !custom.isEmpty {
            return URL(fileURLWithPath: (custom as NSString).expandingTildeInPath, isDirectory: true)
        }
        #if DEBUG
        // 測試用的複本可以把資料夾寫在 Info.plist（ShiyinDebugHome）：app 內更新替換完是用 open 重新打開的，不帶環境變數，
        // 不這樣的話測試裝好的那一份會開到正式的資料（design §112.3 的驗證）
        if let fixed = Bundle.main.object(forInfoDictionaryKey: "ShiyinDebugHome") as? String, !fixed.isEmpty {
            return URL(fileURLWithPath: fixed, isDirectory: true)
        }
        #endif
        return FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Shiyin", isDirectory: true)
    }()

    static var modelsDir: URL { home.appendingPathComponent("models", isDirectory: true) }
    static var backupsDir: URL { home.appendingPathComponent("backups", isDirectory: true) }
    /// 第二版留下的 Python 環境與 mlx 模型，第三版用不到（R10.5）
    static var legacyItems: [URL] {
        [home.appendingPathComponent("venv", isDirectory: true),
         home.appendingPathComponent("models/breeze-asr-25", isDirectory: true)]
    }
    static var audioDir: URL { home.appendingPathComponent("audio", isDirectory: true) }
    static var recordingDir: URL { audioDir.appendingPathComponent("recording", isDirectory: true) }
    /// 編輯會議前的錄音，留 30 天（design §81.3）
    static var editsAudioDir: URL { audioDir.appendingPathComponent("edits", isDirectory: true) }
    static var database: URL { home.appendingPathComponent("shiyin.sqlite") }
    /// 會議的參考文件的原始檔（design §39.1）
    static var documentsDir: URL { home.appendingPathComponent("documents", isDirectory: true) }
    /// 會議頁逐字稿的翻譯（design §106.6、D222）：<會議 id>-<目標語言>.json
    static var translationsDir: URL { home.appendingPathComponent("translations", isDirectory: true) }
    static var tmpDir: URL { home.appendingPathComponent("tmp", isDirectory: true) }
    /// 背景下載好、等結束拾音時換上的新版（design §142.2）：tmp 每次啟動會清掉，所以另外放
    static var updatesDir: URL { home.appendingPathComponent("updates", isDirectory: true) }
    static var logsDir: URL { home.appendingPathComponent("logs", isDirectory: true) }

    /// 從 Finder 開的 app 只有系統 PATH，外部工具一律在這些目錄找
    static let toolDirectories: [String] = [
        "/opt/homebrew/bin", "/usr/local/bin",
        (NSHomeDirectory() as NSString).appendingPathComponent(".local/bin"),
    ]

    /// grok 只認官方安裝程式放的地方：npm 上有別人做的同名指令，會裝在 toolDirectories（design §154.1）
    private static let grokDirectory = (NSHomeDirectory() as NSString).appendingPathComponent(".grok/bin")

    /// 找到的外部工具（design §37.1）
    struct ToolLocation: Equatable {
        let url: URL
        /// 接在子程序 PATH 前面的資料夾（桌面版附的 codex 的 codex-path，有 rg）
        let extraPath: [String]
        /// 桌面版附的 codex：app 的名稱和位置；使用者自己裝的 CLI 是 nil
        let desktopApp: String?
        let appURL: URL?

        /// 子程序用的環境變數
        var environment: [String: String] { Paths.subprocessEnvironment(prependPath: extraPath) }
    }

    static func findTool(_ name: String) -> URL? { locateTool(name)?.url }

    /// 先找使用者自己裝的（toolDirectories），codex 找不到時再找 Codex 桌面版附的（R55.1）
    static func locateTool(_ name: String) -> ToolLocation? {
        #if DEBUG
        // -debugNoCLI YES：當成沒有安裝 claude、codex、agy、grok（包括桌面版附的），在裝了 CLI 的電腦上測（design §19.6）
        if ["claude", "codex", "agy", "grok"].contains(name) && UserDefaults.standard.bool(forKey: "debugNoCLI") { return nil }
        // -debugToolDirectory <資料夾>：先找這個資料夾，用假的 claude、codex 測（design §40.3）
        if let debugDir = UserDefaults.standard.string(forKey: "debugToolDirectory"), !debugDir.isEmpty {
            let path = (debugDir as NSString).appendingPathComponent(name)
            if FileManager.default.isExecutableFile(atPath: path) {
                return ToolLocation(url: URL(fileURLWithPath: path), extraPath: [], desktopApp: nil, appURL: nil)
            }
        }
        // -debugOnlyDesktopCLI YES：不看使用者自己裝的，只找桌面版附的（design §37.4）
        let skipInstalled = UserDefaults.standard.bool(forKey: "debugOnlyDesktopCLI")
        #else
        let skipInstalled = false
        #endif
        if !skipInstalled {
            for dir in name == "grok" ? [grokDirectory] : toolDirectories {
                let path = (dir as NSString).appendingPathComponent(name)
                if FileManager.default.isExecutableFile(atPath: path) {
                    return ToolLocation(url: URL(fileURLWithPath: path), extraPath: [], desktopApp: nil, appURL: nil)
                }
            }
        }
        if name == "codex", let codex = DesktopApps.codex() {
            return ToolLocation(url: codex.executable, extraPath: codex.pathDir.map { [$0.path] } ?? [],
                                desktopApp: codex.name, appURL: codex.app)
        }
        return nil
    }

    /// 子程序用的環境變數：補上工具目錄到 PATH
    static func subprocessEnvironment(extra: [String: String] = [:], prependPath: [String] = []) -> [String: String] {
        var env = ProcessInfo.processInfo.environment
        let current = env["PATH"] ?? "/usr/bin:/bin:/usr/sbin:/sbin"
        env["PATH"] = (prependPath + toolDirectories + [current]).joined(separator: ":")
        env.merge(extra) { _, new in new }
        return env
    }

    static func ensureDirectories() throws {
        let fm = FileManager.default
        for dir in [home, audioDir, recordingDir, tmpDir, logsDir, modelsDir, backupsDir] {
            try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        }
        try fm.setAttributes([.posixPermissions: 0o700], ofItemAtPath: home.path)
    }

    /// 在 tmp/ 底下建立一個用完即刪的資料夾
    static func makeTempDirectory() throws -> URL {
        let dir = tmpDir.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }
}
