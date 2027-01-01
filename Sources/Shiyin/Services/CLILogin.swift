import AppKit
import Foundation

/// Claude Code、Codex、Antigravity、Grok 的登入狀態與重新登入（3.1.2，使用者回報：登入過期時只看到英文錯誤，不知道怎麼辦）
@MainActor
enum CLILogin {
    struct Status: Equatable {
        var loggedIn: Bool
        /// 已登入時的說明，例如「someone@example.com（Max 方案）」或「Logged in using ChatGPT」
        var detail: String
    }

    /// 查登入狀態，不會送出請求、不消耗額度。找不到指令或看不懂輸出時回傳 nil。
    /// 注意：「登入過期、刷新失敗」時這裡可能還是顯示已登入，要實際送出請求才知道（設定裡的「測試整理工具」）
    static func status(_ provider: LLMProvider) async -> Status? {
        #if DEBUG
        // -debugCLILogin no：當成沒登入，不執行 CLI（design §34.6）
        if UserDefaults.standard.string(forKey: "debugCLILogin") == "no", provider.isCLI {
            return Status(loggedIn: false, detail: "")
        }
        #endif
        switch provider {
        case .claude:
            guard let exe = Paths.findTool("claude"),
                  let output = await run(exe, ["auth", "status", "--json"]),
                  let object = try? JSONSerialization.jsonObject(with: output.stdout) as? [String: Any],
                  let loggedIn = object["loggedIn"] as? Bool else { return nil }
            var detail = object["email"] as? String ?? (object["authMethod"] as? String ?? "")
            if let plan = object["subscriptionType"] as? String, !plan.isEmpty {
                detail += String(localized: "（\(plan.capitalized) 方案）")
            }
            return Status(loggedIn: loggedIn, detail: detail)
        case .codex:
            // 桌面版附的 codex 也一樣問它自己（跟 CLI 共用 ~/.codex，拾音不讀登入資料，R55.2）
            guard let tool = Paths.locateTool("codex"),
                  let output = await run(tool.url, ["login", "status"], environment: tool.environment) else { return nil }
            // 結束代碼 0 已登入。1 可能是沒登入，也可能是設定檔壞掉、用自訂的服務（不用登入）：再問 app-server 才分得出來（design §149.2）
            guard output.succeeded else { return await CodexStatus.needsLogin(tool) ? Status(loggedIn: false, detail: "") : nil }
            // 印出來的那一行（stdout 或 stderr）只拿來顯示
            let line = (String(decoding: output.stdout, as: UTF8.self) + "\n" + output.stderr).split(whereSeparator: \.isNewline)
                .map { $0.trimmingCharacters(in: .whitespaces) }.first { !$0.isEmpty } ?? ""
            return Status(loggedIn: true, detail: line)
        case .antigravity:
            guard let exe = Paths.findTool("agy") else { return nil }
            let environment = Paths.subprocessEnvironment()
            // `agy login --status` 的結束代碼：0 已登入；1 沒登入，連不到時也是 1（design §95.3）
            var output = await run(exe, ["login", "--status"], environment: environment)
            // 舊版沒有這個指令：看 `agy models`，0、1 的分法一樣
            if let first = output, first.reason == .exit, first.status > 1 { output = await run(exe, ["models"], environment: environment) }
            guard let output, output.reason == .exit, output.status == 0 || output.status == 1 else { return nil }
            if output.status == 0 { return Status(loggedIn: true, detail: "") }
            return await NetworkStatus.reaches(AntigravityCLI.signInServer) ? Status(loggedIn: false, detail: "") : nil
        case .grok:
            guard let exe = Paths.findTool("grok"), let signedIn = await GrokStatus.signedIn(exe) else { return nil }
            return Status(loggedIn: signedIn, detail: "")
        default:
            return nil
        }
    }

    /// 查登入狀態並記進快取（design §34.1）；看不出來時快取是 nil，當作準備好
    @discardableResult
    static func refresh(_ provider: LLMProvider) async -> Status? {
        let status = await status(provider)
        CLILoginCache.store(provider, status?.loggedIn)
        return status
    }

    /// 目前的整理工具是 CLI 時，距離上次查超過 60 秒才再查（app 啟動、回到前景）
    static func refreshIfStale() async {
        let provider = AppSettings.provider
        guard provider.isCLI, CLILoginCache.isStale(provider, after: 60) else { return }
        await refresh(provider)
    }

    /// 打開「終端機」執行登入指令（會開瀏覽器登入頁）。用 .command 檔案打開，不需要自動化權限
    static func openLogin(_ provider: LLMProvider) {
        guard let tool = provider.cliName, let location = Paths.locateTool(tool) else { return }
        // 桌面版附的 codex：打開那個 app 登入（R55.3），不開終端機
        if let app = location.appURL {
            NSWorkspace.shared.open(app)
            return
        }
        let exe = location.url
        let arguments = switch provider {
        case .codex, .grok: "login"
        case .antigravity: AntigravityCLI.loginArguments
        default: "auth login"
        }
        let intro = provider == .antigravity ? AntigravityCLI.loginIntro
            : String(localized: "拾音：正在打開瀏覽器登入 \(provider.shortLabel)。登入完成後，回到拾音按「重試」或「測試整理工具」。")
        let done = String(localized: "完成後可以關掉這個視窗。")
        let script = """
            #!/bin/zsh
            clear
            echo \(shellQuote(intro))
            echo
            \(shellQuote(exe.path)) \(arguments)
            echo
            echo \(shellQuote(done))
            """
        do {
            let file = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-\(tool)-login.command")
            try script.write(to: file, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: file.path)
            NSWorkspace.shared.open(file)
        } catch {
            log.error("open login failed: \(error.localizedDescription, privacy: .public)")
        }
    }

    private static func shellQuote(_ text: String) -> String {
        "'" + text.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }

    /// 用桌面版附的 codex 時是 app 的名稱（例如 ChatGPT），使用者自己裝的是 nil（R55.3）
    nonisolated static func desktopApp(_ provider: LLMProvider) -> String? {
        provider == .codex ? Paths.locateTool("codex")?.desktopApp : nil
    }

    private static func run(_ exe: URL, _ arguments: [String], environment: [String: String]? = nil) async -> SubprocessResult? {
        let process = Subprocess(exe, arguments, environment: environment, directory: FileManager.default.temporaryDirectory)
        return try? await process.run(timeout: 20)
    }
}
