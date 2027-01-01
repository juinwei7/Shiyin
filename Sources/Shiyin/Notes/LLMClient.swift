import Foundation

enum LLMProvider: String, CaseIterable, Identifiable {
    /// enterprise：公司的企業伺服器（R51、design §36.3），選單一直有（D124），模型由公司的後台設定
    case claude, codex, antigravity, grok, anthropic, openai, gemini, openaiCompatible, enterprise, none
    var id: String { rawValue }

    /// 使用者自己安裝、登入的命令列工具（claude、codex、agy、grok）的執行檔名稱；API、公司、不整理是 nil
    var cliName: String? {
        switch self {
        case .claude: return "claude"
        case .codex: return "codex"
        case .antigravity: return "agy"
        case .grok: return "grok"
        default: return nil
        }
    }
    var isCLI: Bool { cliName != nil }
    /// CLI 的產品名稱：登入按鈕、說明用（「登入 Claude Code」）
    var cliProductName: String { self == .claude ? "Claude Code" : shortLabel }

    /// 整理時送會議中的畫面的圖片本身（design §83.5、D188）：OpenAI 相容 API 看設定（很多本機模型不能看圖），企業伺服器先只送文字
    @MainActor
    var sendsScreenImages: Bool {
        switch self {
        case .claude, .codex, .anthropic, .openai, .gemini: true
        case .openaiCompatible: AppSettings.compatibleSendsImages
        // agy 一次跑完的模式不能附圖（R121.5）；grok 要把整張圖放在命令列（design §154.1）
        case .antigravity, .grok, .enterprise, .none: false
        }
    }

    var label: String {
        switch self {
        case .claude: return String(localized: "Claude（claude CLI）")
        case .codex: return String(localized: "Codex（codex CLI）")
        case .antigravity: return String(localized: "Antigravity（agy CLI）")
        case .grok: return String(localized: "Grok（grok CLI）")
        case .anthropic: return "Anthropic API"
        case .openai: return "OpenAI API"
        case .gemini: return "Gemini API"
        case .openaiCompatible: return String(localized: "OpenAI 相容 API")
        case .enterprise: return EnterpriseServer.named(String(localized: "公司"), cloud: String(localized: "拾音雲端"))
        case .none: return String(localized: "不整理")
        }
    }

    /// 「由 xx 整理」用的名稱
    var shortLabel: String {
        switch self {
        case .claude: return "Claude"
        case .codex: return "Codex"
        case .antigravity: return "Antigravity"
        case .grok: return "Grok"
        case .anthropic: return "Anthropic API"
        case .openai: return "OpenAI API"
        case .gemini: return "Gemini API"
        case .openaiCompatible: return String(localized: "OpenAI 相容 API")
        case .enterprise: return EnterpriseServer.named(String(localized: "公司的模型"), cloud: String(localized: "拾音雲端"))
        case .none: return String(localized: "不整理")
        }
    }

    var usesAPIKey: Bool { [.anthropic, .openai, .gemini, .openaiCompatible].contains(self) }
    /// 「取得 API key」的網頁（R35.3）；OpenAI 相容 API 各家不同，沒有
    var apiKeyURL: URL? {
        switch self {
        case .anthropic: return URL(string: "https://console.anthropic.com/settings/keys")
        case .openai: return URL(string: "https://platform.openai.com/api-keys")
        case .gemini: return URL(string: "https://aistudio.google.com/apikey")
        default: return nil
        }
    }
    /// OpenAI 相容 API 的 key 可以不填：本機的 Ollama、LM Studio 不需要（design §19.3）
    var keyOptional: Bool { self == .openaiCompatible }
    /// 鑰匙圈的 account（design §8.4）
    var keychainAccount: String { rawValue }

    /// 模型設定存在 UserDefaults 的 key；API 的預設模型
    var modelKey: String { "\(rawValue)Model" }
    var defaultModel: String {
        switch self {
        case .anthropic: return "claude-sonnet-5-5"
        case .openai: return "gpt-5"
        case .gemini: return "gemini-3.8-flash"
        default: return ""
        }
    }

    /// 結果格式不對時附加的說明：OpenAI 相容 API 的模型不一定支援 JSON 輸出（design §19.3）
    var badOutputHint: String {
        self == .openaiCompatible || self == .enterprise ? " " + String(localized: "這個模型可能不支援 JSON 輸出，可以換一個模型試試。") : ""
    }
}

/// 「其他」的失敗是哪一種（design §61.1、R86）：只看 HTTP 狀態碼、CLI 的結束代碼，不看錯誤的文字（D114）
enum FailureCause: String, CaseIterable {
    case http400, http404, http413, http500, http502, http503, http504, http529, httpOther
    case incomplete
    case cliExit1, cliExit2, cliExit127, cliSignal, cliExitOther, cliNoOutput, cliError
    case unknown

    static func http(_ status: Int) -> FailureCause {
        switch status {
        case 400: return .http400
        case 404: return .http404
        case 413: return .http413
        case 500: return .http500
        case 502: return .http502
        case 503: return .http503
        case 504: return .http504
        case 529: return .http529
        default: return .httpOther
        }
    }

    /// CLI 結束了但沒有結果：結束代碼 0 是沒有輸出；被訊號結束（或 128 以上）是被系統結束
    static func cli(_ result: SubprocessResult) -> FailureCause {
        if result.reason == .uncaughtSignal || result.status > 128 { return .cliSignal }
        switch result.status {
        case 0: return .cliNoOutput
        case 1: return .cliExit1
        case 2: return .cliExit2
        case 127: return .cliExit127
        default: return .cliExitOther
        }
    }
}

enum LLMError: LocalizedError {
    case notInstalled(String)
    /// claude / codex 沒登入或登入過期（使用者回報：只看到英文的 OAuth 錯誤，不知道要做什麼）
    case notLoggedIn(String)
    case missingKey(String)
    /// key 錯誤或沒有權限：HTTP 401、403，或代號是 API_KEY_INVALID（design §34.4、§149.3）
    case rejected(String)
    /// 額度或用量上限：HTTP 429、402，或 CLI 的額度用完（design §149.2）
    case limited(String)
    /// 拾音雲端這個月的整理次數用完（R136.7、design §109.4）：會議頁給「升級方案…」
    case quota(String)
    /// 連不到服務（網路）
    case unreachable(String)
    /// OpenAI 相容 API 沒填網址或模型、網址不對；整理工具是「不整理」
    case notConfigured(String)
    /// 其他的失敗；cause 是統計、回報問題用的種類（design §61.1、R86），不含任何文字
    case failed(String, cause: FailureCause = .unknown)
    case badOutput(String)
    /// 提問的回答格式不對（design §21.8）：不說「會議紀錄」
    case badAnswer(String)

    var errorDescription: String? {
        switch self {
        case .notInstalled(let name):
            // 一般使用者不知道什麼是指令：說清楚是給已經在用 Claude Code（Codex）的人，沒有的話改用 API（R35.4）
            if name == "claude" && DesktopApps.hasClaude {
                // 只有 Claude 桌面版：說明要另外裝 Claude Code（R56.3）
                return String(localized: "這台 Mac 找不到 Claude Code（命令列版）。Claude 桌面版不能直接用，請到設定 → 整理工具照說明安裝 Claude Code；或改用 API（填 API key）、選「不整理」")
            }
            switch name {
            case "codex": return String(localized: "這台 Mac 找不到 codex。沒有在用 Codex 的話，請到設定 → 整理工具改用 API（填 API key）或選「不整理」")
            case "agy": return String(localized: "這台 Mac 找不到 agy。沒有在用 Antigravity 的話，請到設定 → 整理工具改用 API（填 API key）或選「不整理」")
            case "grok": return String(localized: "這台 Mac 找不到 grok。沒有在用 Grok 的話，請到設定 → 整理工具改用 API（填 API key）或選「不整理」")
            default: return String(localized: "這台 Mac 找不到 claude。沒有在用 Claude Code 的話，請到設定 → 整理工具改用 API（填 API key）或選「不整理」")
            }
        case .notLoggedIn(let name):
            // 用桌面版附的 codex：到那個 app 登入（R55.3）
            if name == "codex", let app = CLILogin.desktopApp(.codex) {
                return String(localized: "Codex 還沒登入或登入已過期，請打開 \(app) 重新登入後再試一次。")
            }
            switch name {
            case "codex": return String(localized: "Codex 還沒登入或登入已過期，請重新登入後再試一次（終端機指令：codex login）。")
            case "agy": return String(localized: "Antigravity 還沒登入或登入已過期，請重新登入後再試一次（終端機指令：agy）。")
            case "grok": return String(localized: "Grok 還沒登入或登入已過期，請重新登入後再試一次（終端機指令：grok login）。")
            default: return String(localized: "Claude Code 還沒登入或登入已過期，請重新登入後再試一次（終端機指令：claude auth login）。")
            }
        case .missingKey(let name): return String(localized: "還沒有填 \(name) 的 API key，請到設定 → 整理工具填寫")
        case .rejected(let detail), .limited(let detail), .quota(let detail), .unreachable(let detail), .notConfigured(let detail): return detail
        case .failed(let detail, _): return detail
        case .badOutput(let detail): return String(localized: "回傳的會議紀錄格式不正確：\(detail)")
        case .badAnswer(let detail): return String(localized: "回傳的回答格式不正確：\(detail)")
        }
    }

    /// 設定問題（R46.1）：重試也不會好，要改設定或登入
    var isSetupProblem: Bool {
        switch self {
        case .notInstalled, .notLoggedIn, .missingKey, .rejected, .notConfigured: return true
        case .limited, .quota, .unreachable, .failed, .badOutput, .badAnswer: return false
        }
    }

    /// 工作紀錄的 error_kind（`logSummary`）是不是設定問題（design §34.4）
    static func isSetupProblem(errorKind: String?) -> Bool {
        guard let errorKind else { return false }
        return ["LLMError.notInstalled", "LLMError.notLoggedIn", "LLMError.missingKey", "LLMError.rejected", "LLMError.notConfigured"]
            .contains { errorKind.hasPrefix($0) }
    }

    /// 工作紀錄的 error_kind 是不是「這個 CLI 沒登入」（design §149.4）：失敗橫幅的「重新登入」
    static func needsLogin(errorKind: String?, provider: LLMProvider) -> Bool {
        guard let name = provider.cliName else { return false }
        return errorKind == LLMError.notLoggedIn(name).logSummary
    }

    /// 附了圖片的請求沒有成功，要不要改成只送文字再送一次（design §149.3）：可能是模型不能看圖，不猜原因。
    /// 伺服器忙、key、額度、連不到跟圖片無關；500 也算（llama.cpp 的伺服器遇到不能看圖的模型回 500）
    var mayBeImages: Bool {
        switch self {
        case .badOutput: true
        case .failed(_, let cause): [.http400, .http404, .http413, .http500, .httpOther].contains(cause)
        default: false
        }
    }
}

extension Error {
    /// 寫進 log 用的錯誤摘要：只有種類，不含訊息。整理工具回傳的錯誤訊息可能帶有逐字稿或會議紀錄（design §20.8、R18.8）
    var logSummary: String {
        if let error = self as? LLMError {
            switch error {
            case .notInstalled(let name): return "LLMError.notInstalled(\(name))"
            case .notLoggedIn(let name): return "LLMError.notLoggedIn(\(name))"
            case .missingKey(let name): return "LLMError.missingKey(\(name))"
            case .rejected: return "LLMError.rejected"
            case .limited: return "LLMError.limited"
            case .quota: return "LLMError.quota"
            case .unreachable: return "LLMError.unreachable"
            case .notConfigured: return "LLMError.notConfigured"
            case .failed(_, let cause): return cause == .unknown ? "LLMError.failed" : "LLMError.failed.\(cause.rawValue)"
            case .badOutput: return "LLMError.badOutput"
            case .badAnswer: return "LLMError.badAnswer"
            }
        }
        if self is ServerTranscriber.TooLong { return ServerTranscriber.TooLong.kind }
        let error = self as NSError
        return "\(error.domain) \(error.code)"
    }
}

/// 設定頁「選擇」的一個模型：id 是送給整理工具的代號，name 是顯示的名稱（沒有另外的名稱就同 id）
struct LLMModelChoice: Hashable, Sendable {
    var id: String
    var name: String
    var recommended = false
}

/// 一種整理工具的呼叫方式（design §19.1、D22）。每種整理工具一個實作，放在 Notes/Backends/
@MainActor
protocol LLMBackend {
    /// 回傳符合 format.schema 的 JSON；images 是會議中的畫面（design §83.5），不支援看圖的整理工具不會收到
    func generateJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                      onStart: (Subprocess) -> Void) async throws -> Data
    /// 同 generateJSON，回答邊產生邊顯示（design §136.1）：onPartial 收到「到目前為止的 JSON 原文」（整段），哪個執行緒都可能。
    /// 預設直接呼叫 generateJSON、不會有 onPartial（Codex、Antigravity、Grok、Gemini、企業伺服器）
    func streamJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                    onStart: (Subprocess) -> Void, onPartial: @escaping @Sendable (String) -> Void) async throws -> Data
    /// 可用的模型，給設定頁選；不支援或失敗回空陣列
    func listModels() async -> [String]
}

extension LLMBackend {
    func streamJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                    onStart: (Subprocess) -> Void, onPartial: @escaping @Sendable (String) -> Void) async throws -> Data {
        try await generateJSON(system: system, prompt: prompt, format: format, images: images, onStart: onStart)
    }
}

extension LLMProvider {
    /// 這個整理工具的實作；「不整理」沒有
    @MainActor
    func backend(model: String) -> (any LLMBackend)? {
        switch self {
        case .claude: return ClaudeCLI(model: model)
        case .codex: return CodexCLI(model: model)
        case .antigravity: return AntigravityCLI(model: model)
        case .grok: return GrokCLI(model: model)
        case .anthropic: return AnthropicAPI(model: model.isEmpty ? defaultModel : model)
        case .openai: return OpenAIAPI(model: model.isEmpty ? defaultModel : model)
        case .gemini: return GeminiAPI(model: model.isEmpty ? defaultModel : model)
        case .openaiCompatible: return OpenAICompatibleAPI(model: model, baseURL: OpenAICompatibleAPI.savedBaseURL)
        case .enterprise: return EnterpriseAPI(model: model)
        case .none: return nil
        }
    }
}

/// 產生會議紀錄的入口（design §8.4、§19）。
/// 這次請求是哪一場會議的哪一種工作（R136.11、design §109.7）：送到拾音雲端、公司的伺服器時帶在標頭，
/// 雲端的整理次數一場會議一個月只算一次（校正、猜名字、提問、精簡不另外算）。只有這台的會議編號和種類，沒有內容
struct LLMUse: Sendable, Equatable {
    /// 這台電腦的會議編號；不是某一場的（問所有會議、連線測試）是 nil
    var meeting: Int64?
    /// summarize、draft、revise、review、people、correct、names、cleanup、ask、test
    var purpose: String

    @TaskLocal static var current: LLMUse?

    /// 使用者在等這次的結果（提問、測試整理工具，design §136.2）：整理工具能加快的就加快（每種整理工具自己決定怎麼做，
    /// 不在呼叫的地方寫任何模型、整理工具專屬的參數）；背景的整理會議紀錄不是
    var userWaiting: Bool { purpose == "ask" || purpose == "test" }

    static var headers: [String: String] {
        guard let use = current else { return [:] }
        var headers = ["X-Shiyin-Purpose": use.purpose]
        if let meeting = use.meeting { headers["X-Shiyin-Meeting"] = String(meeting) }
        return headers
    }
}

/// 輸出一律用 JSON schema 限制；逐字稿校正（design §17.4）用同一套呼叫方式，只是格式不同
@MainActor
enum LLMClient {
    static let timeout: TimeInterval = 20 * 60

    #if DEBUG
    /// shiyinctl llmurl：把 API 的網址改到本機的假伺服器（design §19.5）
    static var debugBaseURLs: [LLMProvider: String] = [:]
    #endif

    /// API 的網址（不含路徑）；DEBUG 建置可以用 llmurl 改掉
    static func apiBase(_ provider: LLMProvider, _ standard: String) -> String {
        #if DEBUG
        if let url = debugBaseURLs[provider] { return url }
        #endif
        return standard
    }

    /// 要模型輸出的格式：JSON schema，以及 Anthropic API 用的工具名稱和說明
    struct OutputFormat {
        let schema: String
        let toolName: String
        let toolDescription: String

        /// 把格式寫進提示詞時的說明，後面接 schema（D24）：限制輸出的參數不支援、或不一定有用的時候
        static let instruction = "\n\nRespond with only a JSON object that matches this JSON schema, with no other text:\n"  // l10n-skip

        static var meetingNotes: OutputFormat {
            OutputFormat(schema: MeetingNotes.jsonSchema, toolName: "save_meeting_notes",
                         toolDescription: String(localized: "儲存整理好的會議紀錄"))
        }
    }

    static func generate(provider: LLMProvider, model: String, system: String, prompt: String, images: [LLMImage] = [],
                         onStart: (Subprocess) -> Void) async throws -> MeetingNotes {
        let data = try await generateJSON(provider: provider, model: model, system: system, prompt: prompt,
                                          format: .meetingNotes, images: images, onStart: onStart)
        do { return try JSONDecoder().decode(MeetingNotes.self, from: data) }
        catch { throw LLMError.badOutput(error.localizedDescription + provider.badOutputHint) }
    }

    /// 回傳符合 format.schema 的 JSON
    static func generateJSON(provider: LLMProvider, model: String, system: String, prompt: String,
                             format: OutputFormat, images: [LLMImage] = [], onStart: (Subprocess) -> Void) async throws -> Data {
        guard let backend = provider.backend(model: model) else {
            throw LLMError.failed(String(localized: "整理工具設定為「不整理」"))
        }
        do {
            return try await backend.generateJSON(system: system, prompt: prompt, format: format, images: images, onStart: onStart)
        } catch let error as LLMError where !images.isEmpty && error.mayBeImages {
            // 模型可能不能看圖（design §83.5）：同一次整理改成只送文字，畫面辨識出的文字照樣在提示詞裡。CLI 自己再試的那一次就不帶圖
            log.info("request with images failed, retrying with text only")
            return try await backend.generateJSON(system: system, prompt: prompt, format: format, images: [], onStart: onStart)
        }
    }

    /// 同 generateJSON，回答邊產生邊顯示（design §136.1）；不支援的整理工具不會呼叫 onPartial
    static func streamJSON(provider: LLMProvider, model: String, system: String, prompt: String, format: OutputFormat,
                           images: [LLMImage] = [], onStart: (Subprocess) -> Void,
                           onPartial: @escaping @Sendable (String) -> Void) async throws -> Data {
        guard let backend = provider.backend(model: model) else {
            throw LLMError.failed(String(localized: "整理工具設定為「不整理」"))
        }
        do {
            return try await backend.streamJSON(system: system, prompt: prompt, format: format, images: images, onStart: onStart, onPartial: onPartial)
        } catch let error as LLMError where !images.isEmpty && error.mayBeImages {
            log.info("request with images failed, retrying with text only")
            return try await backend.streamJSON(system: system, prompt: prompt, format: format, images: [], onStart: onStart, onPartial: onPartial)
        }
    }

    /// 列出可用的模型，給設定頁選（失敗就回空陣列）
    static func listModels(_ provider: LLMProvider) async -> [String] {
        await provider.backend(model: "")?.listModels() ?? []
    }

    /// 同 listModels，帶名稱和建議：Claude Code、Codex（R179）、Grok 有，其他的名稱就是代號
    static func listModelChoices(_ provider: LLMProvider) async -> [LLMModelChoice] {
        switch provider {
        case .claude: await ClaudeCLI(model: "").listChoices()
        case .codex: await CodexCLI(model: "").listChoices()
        case .grok: await GrokCLI(model: "").listChoices()
        default: await listModels(provider).map { LLMModelChoice(id: $0, name: $0) }
        }
    }
}
