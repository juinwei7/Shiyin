import Foundation
import os

// claude / codex CLI（沿用第二版，design §8.4）。
// 工作目錄是一個空的暫存資料夾：不會讀到任何專案的 CLAUDE.md，用完就刪

struct ClaudeCLI: LLMBackend {
    let model: String

    func generateJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                      onStart: (Subprocess) -> Void) async throws -> Data {
        try await run(system: system, prompt: prompt, format: format, images: images, onStart: onStart, onPartial: nil)
    }

    func streamJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                    onStart: (Subprocess) -> Void, onPartial: @escaping @Sendable (String) -> Void) async throws -> Data {
        try await run(system: system, prompt: prompt, format: format, images: images, onStart: onStart, onPartial: onPartial)
    }

    /// 這種整理工具怎麼加快（design §136.2）：使用者在等（LLMUse.userWaiting）時用 Claude Code 自己那層的 --effort low，
    /// 跟模型無關（模型照設定，值怎麼對應到模型由 Claude Code 決定；不支援的值它只會警告、照預設）。使用者自己的設定可能是最高的思考強度
    ///（2026-12-15 使用者的 Opus xhigh 一題 4 分鐘還沒出字）
    nonisolated static let waitingEffort = "low"

    private func run(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                     onStart: (Subprocess) -> Void, onPartial: (@Sendable (String) -> Void)?) async throws -> Data {
        let effort = LLMUse.current?.userWaiting == true ? Self.waitingEffort : nil
        return try await CLIRun.retrying(.claude, images: images, ask: { failure in
            // 一個代號都沒有（舊版）：問它登入了沒有
            guard !failure.coded, await CLILogin.status(.claude)?.loggedIn == false else { return nil }
            return .notLoggedIn("claude")
        }, attempt: { images, bare in
            // 舊版不認得 --effort 時一行 JSON 都沒有：再試的那一次不帶
            try await attempt(system: system, prompt: prompt, format: format, images: images, onStart: onStart, onPartial: onPartial,
                              effort: bare ? nil : effort)
        })
    }

    private func attempt(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                         onStart: (Subprocess) -> Void, onPartial: (@Sendable (String) -> Void)?, effort: String?) async throws -> Data {
        guard let exe = Paths.findTool("claude") else { throw LLMError.notInstalled("claude") }
        let dir = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: dir) }
        // 不能加 --bare：--bare 不讀 OAuth 登入資訊。輸出一律用 stream-json：錯誤的代號在 assistant 那一行（design §149.2），
        // 最後一行是 result（structured_output）。有畫面的圖片時（design §83.5）輸入也用：stdin 一行使用者訊息（提示詞、每張的說明和圖片）。
        // 邊產生邊顯示（design §136.2）：加 --include-partial-messages，一半的 JSON 在 input_json_delta 裡
        let streamInput = !images.isEmpty
        let args = Self.arguments(system: system, schema: format.schema, model: model, streamInput: streamInput,
                                  partial: onPartial != nil, effort: effort)
        let process = Subprocess(exe, args, directory: dir)
        onStart(process)
        let input = streamInput ? try Self.streamMessage(prompt, images: images) : Data(prompt.utf8)
        let partial = OSAllocatedUnfairLock(initialState: "")
        let result = try await process.run(input: input, timeout: LLMClient.timeout, onLine: onPartial.map { onPartial in
            { line in
                guard let delta = Self.partialDelta(line) else { return }
                let text = partial.withLock { text -> String in
                    if case .text(let more) = delta { text += more } else { text = "" }
                    return text
                }
                if !text.isEmpty { onPartial(text) }
            }
        })
        if let output = Self.output(result.stdout) { return output }
        throw Self.failure(result, model: model)
    }

    /// 最後那一行 result 的結果；失敗、沒有結果是 nil
    nonisolated static func output(_ stdout: Data) -> Data? {
        for line in String(decoding: stdout, as: UTF8.self).split(separator: "\n").reversed() where line.contains("\"result\"") {
            guard let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any],
                  object["type"] as? String == "result" else { continue }
            guard object["is_error"] as? Bool != true, let output = object["structured_output"], output is [String: Any] || output is [Any]
            else { return nil }
            return try? JSONSerialization.data(withJSONObject: output)
        }
        return nil
    }

    /// 沒有結果的原因（design §149.2）：assistant 那一行的 `error`、result 的 `api_error_status`、rate_limit_event 的 `resetsAt`
    nonisolated static func failure(_ result: SubprocessResult, model: String) -> CLIAttemptFailure {
        var error: String?, status: Int?, message: String?, used: String?, resetsAt: Date?
        var answered = false
        for line in String(decoding: result.stdout, as: UTF8.self).split(separator: "\n") {
            guard let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any] else { continue }
            answered = true
            switch object["type"] as? String {
            case "system" where object["subtype"] as? String == "init": used = object["model"] as? String
            case "assistant": error = object["error"] as? String ?? error
            case "rate_limit_event":
                guard let info = object["rate_limit_info"] as? [String: Any], info["status"] as? String == "rejected" else { continue }
                resetsAt = (info["resetsAt"] as? Double).map(Date.init(timeIntervalSince1970:))
            case "result":
                status = object["api_error_status"] as? Int
                message = object["result"] as? String
            default: break
            }
        }
        let text = message.flatMap { $0.isEmpty ? nil : $0 } ?? result.stderrTail(500)
        let reason: LLMError? = switch (error, status) {
        case ("authentication_failed"?, _), ("oauth_org_not_allowed"?, _), (_, 401?), (_, 403?): .notLoggedIn("claude")
        case ("rate_limit"?, _), ("billing_error"?, _), (_, 402?), (_, 429?): .cliLimited(.claude, resetsAt: resetsAt, message: text)
        case ("model_not_found"?, _), (_, 404?): .modelUnavailable(.claude, model: model.isEmpty ? used ?? "" : model, chosen: !model.isEmpty, message: text)
        default: nil
        }
        // 有 result 那一行：claude 自己說失敗了（結束代碼 1），統計照舊記 cliError
        return CLIAttemptFailure(reason: reason, coded: error != nil || status != nil, message: text,
                                 cause: message == nil ? .cli(result) : .cliError, answered: answered)
    }

    /// claude -p 的參數：輸出一律用 stream-json，有圖片時輸入也用；partial 是邊產生邊顯示，effort 是使用者在等時加的
    nonisolated static func arguments(system: String, schema: String, model: String, streamInput: Bool, partial: Bool, effort: String?) -> [String] {
        var args = ["-p"] + (streamInput ? ["--input-format", "stream-json"] : [])
            + ["--output-format", "stream-json", "--verbose"]
            + (partial ? ["--include-partial-messages"] : [])
            + ["--tools", "", "--no-session-persistence", "--strict-mcp-config", "--system-prompt", system, "--json-schema", schema]
        if !model.isEmpty { args += ["--model", model] }
        if let effort { args += ["--effort", effort] }
        return args
    }

    enum PartialDelta: Equatable {
        /// 結構化輸出（模型呼叫 StructuredOutput 工具）重新開始：重試時會再開一個
        case reset
        case text(String)
    }

    /// stream-json 的一行（--include-partial-messages，design §136.2）：工具輸入的一小段 JSON；其他的行是 nil
    nonisolated static func partialDelta(_ line: String) -> PartialDelta? {
        guard line.contains("\"stream_event\""),
              let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any],
              object["type"] as? String == "stream_event", let event = object["event"] as? [String: Any] else { return nil }
        switch event["type"] as? String {
        case "content_block_start":
            return (event["content_block"] as? [String: Any])?["type"] as? String == "tool_use" ? .reset : nil
        case "content_block_delta":
            guard let delta = event["delta"] as? [String: Any], delta["type"] as? String == "input_json_delta",
                  let text = delta["partial_json"] as? String, !text.isEmpty else { return nil }
            return .text(text)
        default:
            return nil
        }
    }

    /// stream-json 的一行使用者訊息：提示詞，再來每張畫面的說明和圖片
    static func streamMessage(_ prompt: String, images: [LLMImage]) throws -> Data {
        var content: [[String: Any]] = [["type": "text", "text": prompt]]
        for image in images {
            content.append(["type": "text", "text": image.label])
            content.append(["type": "image", "source": ["type": "base64", "media_type": "image/jpeg", "data": image.jpeg.base64EncodedString()]])
        }
        let message: [String: Any] = ["type": "user", "message": ["role": "user", "content": content]]
        return try JSONSerialization.data(withJSONObject: message) + Data("\n".utf8)
    }

    func listModels() async -> [String] { await listChoices().map(\.id) }

    /// 問 Claude Code 自己有哪些模型（R179）：stream-json 的 initialize 回應裡有 models，不送提示詞、不花額度，約 1 秒。
    /// 每次都問，Claude Code 更新後清單就跟著換。不跑使用者的 hooks（打開選單不是在用它工作）
    func listChoices() async -> [LLMModelChoice] {
        guard let exe = Paths.findTool("claude"), let dir = try? Paths.makeTempDirectory() else { return [] }
        defer { try? FileManager.default.removeItem(at: dir) }
        let args = ["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--no-session-persistence",
                    "--tools", "", "--strict-mcp-config", "--settings", #"{"disableAllHooks":true}"#]
        let request = #"{"type":"control_request","request_id":"models","request":{"subtype":"initialize"}}"# + "\n"
        guard let result = try? await Subprocess(exe, args, directory: dir).run(input: Data(request.utf8), timeout: 30) else { return [] }
        return Self.choices(String(decoding: result.stdout, as: UTF8.self))
    }

    /// control_response 那一行的 models：value 是 --model 收的代號（opus、sonnet 這種會一直指到最新的），overflow 是較舊的，
    /// 不是的就是 Claude Code 自己主推的，當成建議（都沒標 overflow 時分不出來，不建議）。default 不列：留空就是預設
    nonisolated static func choices(_ output: String) -> [LLMModelChoice] {
        for line in output.split(separator: "\n") where line.contains("\"control_response\"") {
            guard let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any],
                  let models = ((object["response"] as? [String: Any])?["response"] as? [String: Any])?["models"] as? [[String: Any]] else { continue }
            let marksOlder = models.contains { $0["overflow"] as? Bool == true }
            return models.compactMap { model in
                guard let id = model["value"] as? String, !id.isEmpty, id != "default" else { return nil }
                return LLMModelChoice(id: id, name: model["displayName"] as? String ?? id, recommended: marksOlder && model["overflow"] as? Bool != true)
            }
        }
        return []
    }
}

struct CodexCLI: LLMBackend {
    let model: String

    func generateJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                      onStart: (Subprocess) -> Void) async throws -> Data {
        guard let tool = Paths.locateTool("codex") else { throw LLMError.notInstalled("codex") }
        return try await CLIRun.retrying(.codex, images: images, ask: { failure in
            await CodexStatus.reason(tool, model: model, message: failure.message)
        }, attempt: { images, _ in
            try await attempt(tool, system: system, prompt: prompt, format: format, images: images, onStart: onStart)
        })
    }

    private func attempt(_ tool: Paths.ToolLocation, system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                         onStart: (Subprocess) -> Void) async throws -> Data {
        let dir = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: dir) }
        let schemaFile = dir.appendingPathComponent("schema.json")
        let output = dir.appendingPathComponent("out.json")
        try format.schema.write(to: schemaFile, atomically: true, encoding: .utf8)
        // --json：錯誤訊息從事件拿。不帶時 codex 把收到的提示詞（含逐字稿）照抄在 stderr（GitHub #60）
        var args = ["exec", "--skip-git-repo-check", "--ephemeral", "--sandbox", "read-only", "--color", "never", "--json",
                    "--output-schema", schemaFile.path, "-o", output.path]
        if !model.isEmpty { args += ["-m", model] }
        // 會議中的畫面（design §83.5）：圖片寫進暫存資料夾、每張一個 --image；提示詞最後列出第幾張是哪個時間
        var attached = ""
        for (index, image) in images.enumerated() {
            let file = dir.appendingPathComponent("screen-\(index + 1).jpg")
            try image.jpeg.write(to: file)
            args += ["--image", file.path]
            attached += "\n[\(index + 1)] \(image.label)"
        }
        args.append("-")
        let process = Subprocess(tool.url, args, environment: tool.environment, directory: dir)
        onStart(process)
        // Codex 沒有獨立的系統提示詞參數，放在使用者提示詞前面
        let result = try await process.run(input: Data((system + "\n\n" + prompt + (attached.isEmpty ? "" : "\n" + attached)).utf8),
                                           timeout: LLMClient.timeout)
        if result.succeeded, let data = try? Data(contentsOf: output), !data.isEmpty { return data }
        let message = Self.errorMessage(result.stdout)
        throw CLIAttemptFailure(message: message ?? result.stderrTail(300), cause: .cli(result), answered: message != nil,
                                // 桌面版附的 codex 出錯：建議另外裝 CLI（R55.4）
                                note: tool.desktopApp.map { String(localized: "這是 \($0) 附的 codex，也可以另外安裝 Codex CLI（npm install -g @openai/codex）再試。") })
    }

    /// `codex exec --json` 的錯誤訊息：turn.failed 的，沒有的話最後一個 error 的
    nonisolated static func errorMessage(_ stdout: Data) -> String? {
        var failed: String?, last: String?
        for line in String(decoding: stdout, as: UTF8.self).split(separator: "\n") {
            guard let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any] else { continue }
            switch object["type"] as? String {
            case "turn.failed": failed = (object["error"] as? [String: Any])?["message"] as? String
            case "error": last = object["message"] as? String
            default: break
            }
        }
        return failed ?? last
    }

    func listModels() async -> [String] { await listChoices().map(\.id) }

    /// 問 Codex 自己有哪些模型（R179）：`codex debug models` 印出目前的模型目錄（需要時 Codex 自己更新），不花額度
    func listChoices() async -> [LLMModelChoice] {
        guard let tool = Paths.locateTool("codex"),
              let result = try? await Subprocess(tool.url, ["debug", "models"], environment: tool.environment,
                                                 directory: FileManager.default.temporaryDirectory).run(timeout: 30),
              result.succeeded else { return [] }
        return Self.choices(result.stdout)
    }

    /// 只列 visibility 是 list 的（hide 是 Codex 自己用的、收起來的舊模型），順序照 Codex 的
    nonisolated static func choices(_ output: Data) -> [LLMModelChoice] {
        guard let object = try? JSONSerialization.jsonObject(with: output) as? [String: Any],
              let models = object["models"] as? [[String: Any]] else { return [] }
        return models.compactMap { model in
            guard let id = model["slug"] as? String, !id.isEmpty, model["visibility"] as? String == "list" else { return nil }
            return LLMModelChoice(id: id, name: model["display_name"] as? String ?? id)
        }
    }
}

/// Antigravity CLI（agy，R121、design §95）。agy 是會自己讀寫檔案、執行指令的代理：每次用 --settings 帶只在這次有效的設定，
/// 把讀寫檔案、指令、連網、MCP 都擋掉（D204），使用者自己的設定檔不動；工作目錄是空的暫存資料夾，用完就刪
struct AntigravityCLI: LLMBackend {
    let model: String

    /// agy 說沒登入時確認是不是只是連不到（兩種的結束代碼一樣，design §95.3）：Google 的登入伺服器，任何回應都算連得到
    static let signInServer = URL(string: "https://oauth2.googleapis.com/")!

    /// 登入：直接開 agy（沒有登入的子指令；第一次開會問配色、信任資料夾，接著在瀏覽器登入）
    static let loginArguments = ""
    static var loginIntro: String {
        String(localized: "拾音：正在打開 Antigravity CLI。照畫面在瀏覽器登入，完成後輸入 /quit 離開，再回到拾音按「重試」或「測試整理工具」。")
    }

    /// 只在這次有效的設定（--settings，不會存檔）：每個工具動作都要核准，拒絕規則擋掉所有會碰到檔案、指令、網路、MCP 的動作；
    /// 背景模式沒有人核准，等於全部不能用（design §95.2）
    static let sessionSettings = #"{"toolPermission":"strict","agentMode":"","permissions":{"deny":["read_file(*)","write_file(*)","command(*)","unsandboxed(*)","read_url(*)","execute_url(*)","download_url(*)","mcp(*)"]}}"#

    func generateJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                      onStart: (Subprocess) -> Void) async throws -> Data {
        guard let exe = Paths.findTool("agy") else { throw LLMError.notInstalled("agy") }
        return try await CLIRun.retrying(.antigravity, images: [], ask: { failure in
            await Self.reason(exe, model: model, message: failure.message)
        }, attempt: { _, _ in
            try await attempt(exe, system: system, prompt: prompt, format: format, onStart: onStart)
        })
    }

    private func attempt(_ exe: URL, system: String, prompt: String, format: LLMClient.OutputFormat,
                         onStart: (Subprocess) -> Void) async throws -> Data {
        let dir = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: dir) }
        // 設定、schema 放在工作目錄外面；工作目錄是空的
        let workspace = dir.appendingPathComponent("workspace", isDirectory: true)
        try FileManager.default.createDirectory(at: workspace, withIntermediateDirectories: true)
        let schemaFile = dir.appendingPathComponent("schema.json"), settingsFile = dir.appendingPathComponent("settings.json")
        try format.schema.write(to: schemaFile, atomically: true, encoding: .utf8)
        try Self.sessionSettings.write(to: settingsFile, atomically: true, encoding: .utf8)
        // 提示詞從 stdin 送（stream-json 一行一則），不放在命令列參數（R121.4）
        let process = Subprocess(exe, Self.arguments(schema: schemaFile.path, settings: settingsFile.path, model: model),
                                 environment: Paths.subprocessEnvironment(), directory: workspace)
        onStart(process)
        // 第一行就帶 conversation_id：先記下來，逾時、取消、沒有 result 那一行時也刪得到這次的對話（§95.4）
        let conversation = OSAllocatedUnfairLock<String?>(initialState: nil)
        defer { if let id = conversation.withLock({ $0 }) { Self.removeConversation(id) } }
        let result = try await process.run(input: try Self.message(system: system, prompt: prompt, schema: format.schema),
                                           timeout: LLMClient.timeout,
                                           onLine: { line in
                                               guard let id = Self.conversationID(in: line) else { return }
                                               conversation.withLock { if $0 == nil { $0 = id } }
                                           })
        let parsed = Self.parse(result.stdout)
        if let id = parsed.conversationID { conversation.withLock { if $0 == nil { $0 = id } } }
        if let output = parsed.output { return output }
        throw CLIAttemptFailure(message: parsed.error ?? result.stderrTail(500), cause: parsed.error == nil ? .cli(result) : .cliError,
                                answered: parsed.answered)
    }

    /// 沒有結果的原因（design §149.2）：登入看 `agy login --status`，額度看 `agy usage --json`，模型看 `agy models`；都不花額度
    private static func reason(_ exe: URL, model: String, message: String) async -> LLMError? {
        if await CLILogin.status(.antigravity)?.loggedIn == false { return .notLoggedIn("agy") }
        if let usage = await query(exe, ["usage", "--json"]), usage.succeeded, let limit = usedUp(usage.stdout, model: model) {
            return .cliLimited(.antigravity, resetsAt: limit.resetsAt, message: message)
        }
        guard !model.isEmpty, let list = await query(exe, ["models"]), list.succeeded else { return nil }
        let models = Self.models(String(decoding: list.stdout, as: UTF8.self))
        return models.isEmpty || models.contains(model) ? nil : .modelUnavailable(.antigravity, model: model, chosen: true, message: message)
    }

    private static func query(_ exe: URL, _ arguments: [String]) async -> SubprocessResult? {
        try? await Subprocess(exe, arguments, environment: Paths.subprocessEnvironment(), directory: FileManager.default.temporaryDirectory).run(timeout: 20)
    }

    struct UsedUp: Equatable { var resetsAt: Date? }

    /// `agy usage --json` 裡這個模型用的那一組有沒有用完、幾點恢復（好幾段都用完時取晚的）；沒用完是 nil。
    /// Gemini 的額度（每週、五小時）跟其他模型分開算；沒填模型時當成 Gemini
    nonisolated static func usedUp(_ output: Data, model: String) -> UsedUp? {
        guard let object = try? JSONSerialization.jsonObject(with: output) as? [String: Any],
              let groups = ((object["command"] as? [String: Any])?["data"] as? [String: Any])?["groups"] as? [[String: Any]] else { return nil }
        let gemini = model.isEmpty || model.hasPrefix("gemini")
        let empty = groups.flatMap { $0["buckets"] as? [[String: Any]] ?? [] }.filter { bucket in
            (bucket["id"] as? String ?? "").hasPrefix("gemini") == gemini && (bucket["remaining_fraction"] as? Double).map { $0 <= 0 } == true
        }
        guard !empty.isEmpty else { return nil }
        return UsedUp(resetsAt: empty.compactMap { ($0["reset_time"] as? String).flatMap { try? Date($0, strategy: .iso8601) } }.max())
    }

    /// 明確用 -p（跑一次就結束），不靠 agy 自己判斷要不要開互動畫面。agy 的 -p 一定要帶值，提示詞走 stdin，所以給空字串
    static func arguments(schema: String, settings: String, model: String) -> [String] {
        ["-p", "", "--input-format", "stream-json", "--output-format", "stream-json", "--json-schema", schema,
         "--settings", settings, "--disable-slash-commands"] + (model.isEmpty ? [] : ["--model", model])
    }

    /// stream-json 的一行使用者訊息。agy 沒有系統提示詞參數，放在前面；--json-schema 只在最後整理格式，
    /// 不在提示詞裡寫出 schema 時第一輪會自己發明格式（實測），所以照 OpenAI 相容 API 的退回做法把 schema 也寫進去（D24）
    static func message(system: String, prompt: String, schema: String) throws -> Data {
        let text = system + "\n\n" + prompt
            + "\n\nRespond with only a JSON object that matches this JSON schema, with no other text:\n" + schema  // l10n-skip
        let line: [String: Any] = ["event": "user", "message": ["content": text]]
        return try JSONSerialization.data(withJSONObject: line) + Data("\n".utf8)
    }

    struct Parsed {
        var output: Data?
        var error: String?
        var conversationID: String?
        /// 有 result 那一行
        var answered = false
    }

    /// 最後一行 result：status 是 SUCCESS 時取 structured_output（沒有就從 response 取 JSON）；其他狀態取 error
    static func parse(_ stdout: Data) -> Parsed {
        let lines = String(decoding: stdout, as: UTF8.self).split(separator: "\n")
        guard let object = lines.reversed().lazy.compactMap({ line -> [String: Any]? in
                  guard let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any],
                        object["event"] as? String == "result" else { return nil }
                  return object["result"] as? [String: Any]
              }).first else { return Parsed() }
        var parsed = Parsed(conversationID: (object["conversation_id"] as? String).flatMap { $0.isEmpty ? nil : $0 }, answered: true)
        if object["status"] as? String == "SUCCESS" {
            // 只收物件、陣列（同 Windows）：null、字串給 JSONSerialization.data 會丟 Objective-C 例外（try? 接不到，整個 app 會當掉）
            if let structured = object["structured_output"], structured is [String: Any] || structured is [Any],
               JSONSerialization.isValidJSONObject(structured),
               let data = try? JSONSerialization.data(withJSONObject: structured) {
                parsed.output = data
            } else if let response = object["response"] as? String {
                parsed.output = firstJSONObject(in: response)
            }
            if parsed.output == nil { parsed.error = String(localized: "agy 沒有回傳 JSON") }
        } else {
            parsed.error = (object["error"] as? String).flatMap { $0.isEmpty ? nil : $0 } ?? (object["status"] as? String)
        }
        return parsed
    }

    /// 回應裡第一個完整的 JSON 物件。agy 1.6.4 用 strict 時連它自己交結構化結果的 Finish 也擋掉：沒有 structured_output，
    /// response 是模型的回答後面再接一份 Finish 的內容，取第一個 { 到最後一個 } 會把兩份黏在一起（design §95.1）。
    /// 括號沒有收完（被截斷）是 nil，不拿裡面的小物件充數
    static func firstJSONObject(in text: String) -> Data? {
        let bytes = Array(text.utf8)
        var next = 0
        while let start = bytes[next...].firstIndex(of: UInt8(ascii: "{")) {
            var depth = 0, inString = false, escaped = false, end: Int?
            for i in start..<bytes.count {
                let byte = bytes[i]
                if escaped { escaped = false; continue }
                if inString {
                    if byte == UInt8(ascii: "\\") { escaped = true } else if byte == UInt8(ascii: "\"") { inString = false }
                    continue
                }
                if byte == UInt8(ascii: "\"") { inString = true } else if byte == UInt8(ascii: "{") { depth += 1 } else if byte == UInt8(ascii: "}") {
                    depth -= 1
                    if depth == 0 { end = i; break }
                }
            }
            guard let end else { return nil }
            let data = Data(bytes[start...end])
            if (try? JSONSerialization.jsonObject(with: data)) is [String: Any] { return data }
            next = end + 1
        }
        return nil
    }

    /// stream-json 一行裡的 conversation_id（step_update、result 都有）
    nonisolated static func conversationID(in line: String) -> String? {
        guard line.contains("conversation_id"),
              let match = line.firstMatch(of: #/"conversation_id"\s*:\s*"([0-9A-Fa-f-]{36})"/#) else { return nil }
        return String(match.1)
    }

    /// agy 沒有不留紀錄的參數，每次都會把整段對話存進 ~/.gemini/antigravity-cli（D204）：只刪這次的對話檔和 brain 資料夾。
    /// id 一定要是 UUID 才刪；agy 改了存放方式時這裡什麼都不做
    static func removeConversation(_ id: String) {
        guard UUID(uuidString: id) != nil else { return }
        let root = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".gemini/antigravity-cli", isDirectory: true)
        try? FileManager.default.removeItem(at: root.appendingPathComponent("conversations/\(id).db"))
        try? FileManager.default.removeItem(at: root.appendingPathComponent("brain/\(id)", isDirectory: true))
    }

    /// agy models：一行一個「代號<Tab>名稱」，沒登入時結束代碼 1
    func listModels() async -> [String] {
        guard let exe = Paths.findTool("agy"),
              let result = try? await Subprocess(exe, ["models"], environment: Paths.subprocessEnvironment(),
                                                 directory: FileManager.default.temporaryDirectory).run(timeout: 30),
              result.succeeded else { return [] }
        return Self.models(String(decoding: result.stdout, as: UTF8.self))
    }

    static func models(_ output: String) -> [String] {
        output.split(separator: "\n").compactMap { line in
            let parts = line.split(separator: "\t", maxSplits: 1)
            return parts.count == 2 ? String(parts[0]).trimmingCharacters(in: .whitespaces) : nil
        }
    }
}
