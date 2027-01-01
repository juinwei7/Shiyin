import Foundation
import os

/// Grok Build（grok，R185、design §154）。grok 是會自己讀寫檔案、執行指令的代理：工具一個都不給（D307）；
/// 每次用自己暫存的設定資料夾，只有登入檔指到使用者的（D308），用完整個刪掉，`~/.grok` 不會留下會議內容
struct GrokCLI: LLMBackend {
    let model: String

    /// 登入的網站：沒登入、登入過期又連不到，grok 的回答一樣，多連一次才分得出來（design §154.4）
    static let signInServer = URL(string: "https://auth.x.ai/")!

    func generateJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                      onStart: (Subprocess) -> Void) async throws -> Data {
        guard let exe = Paths.findTool("grok") else { throw LLMError.notInstalled("grok") }
        let waiting = LLMUse.current?.userWaiting == true
        return try await CLIRun.retrying(.grok, images: [], ask: { failure in
            // 對話開始了就有代號；沒開始的（沒登入、模型名稱不對）問它自己
            failure.coded ? nil : await GrokStatus.reason(exe, model: model, message: failure.message)
        }, attempt: { _, bare in
            // 沒開始對話就停了，可能是舊版不認得 --effort：再試的那一次不帶
            try await attempt(exe, system: system, prompt: prompt, format: format, effort: waiting && !bare ? ClaudeCLI.waitingEffort : nil, onStart: onStart)
        })
    }

    /// limited：帶 `--json-schema`，由伺服器限制輸出的格式
    private func attempt(_ exe: URL, system: String, prompt: String, format: LLMClient.OutputFormat, effort: String?, limited: Bool = true,
                         onStart: (Subprocess) -> Void) async throws -> Data {
        let dir = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: dir) }
        // 設定、提示詞放在工作目錄外面；工作目錄是空的
        let home = dir.appendingPathComponent("home", isDirectory: true), workspace = dir.appendingPathComponent("workspace", isDirectory: true)
        try Self.prepare(home: home)
        try FileManager.default.createDirectory(at: workspace, withIntermediateDirectories: true)
        // 提示詞用檔案，不放在命令列參數（R185.4）；grok 有 --prompt-file 時不讀標準輸入
        let systemFile = dir.appendingPathComponent("system.txt"), promptFile = dir.appendingPathComponent("prompt.txt")
        // 格式也寫進提示詞：用訂閱的帳號，伺服器不一定照 --json-schema 限制（design §154.1）
        try (system + LLMClient.OutputFormat.instruction + format.schema).write(to: systemFile, atomically: true, encoding: .utf8)
        try prompt.write(to: promptFile, atomically: true, encoding: .utf8)
        let process = Subprocess(exe, Self.arguments(system: systemFile.path, prompt: promptFile.path, schema: limited ? format.schema : nil,
                                                       model: model, effort: effort),
                                 environment: Self.environment(home: home.path), directory: workspace)
        onStart(process)
        let result = try await process.run(timeout: LLMClient.timeout)
        let answer = Self.answer(result.stdout), turn = Self.turn(home) ?? answer.turn
        if let output = answer.output { return output }
        // 400、422：可能是伺服器不收格式的限制，不看訊息，不帶限制再送一次就知道（同 §149.3）
        if limited, let status = turn?.status, status == 400 || status == 422 {
            return try await attempt(exe, system: system, prompt: prompt, format: format, effort: effort, limited: false, onStart: onStart)
        }
        throw Self.failure(result, answer: answer, turn: turn, model: model)
    }

    /// 只問一次就結束。工具先只留一個、再把它拿掉：模型收到 0 個工具（D307；`--tools ""` 沒有作用，search_tool、use_tool 是 MCP 的）
    nonisolated static func arguments(system: String, prompt: String, schema: String?, model: String, effort: String?) -> [String] {
        var arguments = ["--prompt-file", prompt, "--system-prompt-file", system, "--output-format", "json", "--verbatim",
                         "--tools", "todo_write", "--disallowed-tools", "todo_write,search_tool,use_tool", "--disable-web-search",
                         "--no-memory", "--no-subagents", "--no-plan", "--permission-mode", "dontAsk"]
        if let schema { arguments += ["--json-schema", schema] }
        if !model.isEmpty { arguments += ["-m", model] }
        if let effort { arguments += ["--effort", effort] }
        return arguments
    }

    /// 這次不要的功能（design §154.2）：更新、記憶、另外的小請求、統計；登入後對話預設可以同步到帳號，也關掉；其他工具的規則、帳號上接的服務不帶。
    /// HEADLESS_RETRY_DEADLINE_SECS：5 分鐘沒有輸出它就自己停，長的會議想得比這久，照拾音的 20 分鐘
    nonisolated static let switches: [String: String] = {
        var switches = ["GROK_DISABLE_AUTOUPDATER": "1", "GROK_STORAGE_MODE": "local"]
        for name in ["MEMORY", "WORKFLOWS", "TURN_SUMMARY", "TITLE_REFRESH", "SESSION_RECAP", "SESSION_SEARCH",
                     "TELEMETRY_ENABLED", "TELEMETRY_TRACE_UPLOAD", "FEEDBACK_ENABLED", "AGENT_HOST_SESSION_PORTABILITY",
                     "MANAGED_MCPS_ENABLED", "MANAGED_MCP_GATEWAY_TOOLS_ENABLED", "HEADLESS_RETRY_DEADLINE_SECS"] { switches["GROK_\(name)"] = "0" }
        for tool in ["CLAUDE", "CURSOR", "CODEX"] {
            for kind in ["AGENTS", "HOOKS", "MCPS", "RULES", "SKILLS", "SESSIONS"] { switches["GROK_\(tool)_\(kind)_ENABLED"] = "0" }
        }
        return switches
    }()

    /// 環境變數關不掉的兩種：使用者在 Claude Code 打開的外掛（它的 hook 會執行，拿得到整份逐字稿和紀錄）、`~/.agents` 的技能和指令。
    /// imported 是它「已經匯入過 Claude 的設定」的記號：之後只看自己的設定，這裡是空的
    nonisolated static let config = """
        [claude_compat]
        imported = true

        [skills]
        ignore = ["~/.agents"]

        """

    /// 建好這次的設定資料夾。先放一份空的清單，它就不會每次重抓一份子代理的範本（一小時內抓過的不再抓）
    nonisolated static func prepare(home: URL) throws {
        let bundled = home.appendingPathComponent("bundled", isDirectory: true)
        try FileManager.default.createDirectory(at: bundled, withIntermediateDirectories: true)
        try Data(#"{"version":"none","checksums":{}}"#.utf8).write(to: bundled.appendingPathComponent("manifest.json"))
        try Data(config.utf8).write(to: home.appendingPathComponent("config.toml"))
    }

    /// home：這次暫存的設定資料夾
    nonisolated static func environment(home: String) -> [String: String] {
        let base = Paths.subprocessEnvironment(extra: switches)
        return base.merging(["GROK_HOME": home, "GROK_AUTH_PATH": authFile(base)]) { _, new in new }
    }

    /// 使用者的登入檔在哪裡，同 grok 自己的規則。拾音只告訴它位置，不讀內容（R55.2）
    nonisolated static func authFile(_ environment: [String: String]) -> String {
        if let path = environment["GROK_AUTH_PATH"], !path.isEmpty { return path }
        let home = environment["GROK_HOME"].flatMap { $0.isEmpty ? nil : $0 } ?? (NSHomeDirectory() as NSString).appendingPathComponent(".grok")
        return (home as NSString).appendingPathComponent("auth.json")
    }

    struct Answer {
        var output: Data?
        /// grok 自己的訊息
        var message: String?
        /// 對話跑完了，只是內容不能用
        var finished = false
        /// 2.x 沒有對話紀錄檔，伺服器的狀態碼夾在訊息裡
        var turn: Turn?
    }

    /// 標準輸出是一個 JSON 物件：照限制回的在 structuredOutput；伺服器沒照限制時結果在文字裡，常包著 ```json（同 agy，§95.1）；
    /// 沒跑起來、失敗是 `{"type":"error","message":…}`
    nonisolated static func answer(_ stdout: Data) -> Answer {
        guard let object = try? JSONSerialization.jsonObject(with: stdout) as? [String: Any] else { return Answer() }
        let finished = object["type"] as? String != "error"
        // 只收有內容的物件：空的 {} 會存成空白的紀錄（同文字那一條路）；null、字串給 JSONSerialization.data 會丟 Objective-C 例外
        if finished, object["is_error"] as? Bool != true,
           let output = (object["structuredOutput"] ?? object["structured_output"]) as? [String: Any], !output.isEmpty {
            return Answer(output: try? JSONSerialization.data(withJSONObject: output), finished: true)
        }
        if finished, let text = object["text"] as? String, let output = AntigravityCLI.firstJSONObject(in: text) { return Answer(output: output, finished: true) }
        let errors = (object["errors"] as? [Any])?.compactMap { $0 as? String }.joined(separator: " ")
        let message = [object["message"] as? String, errors].compactMap { $0 }.first { !$0.isEmpty }
        return Answer(message: message, finished: finished, turn: finished ? nil : message.flatMap(turn(message:)))
    }

    /// 2.x 的訊息：`Internal error: {"message":"API error (status 404 Not Found): …","http_status":404}`
    private nonisolated static func turn(message: String) -> Turn? {
        guard let inner = AntigravityCLI.firstJSONObject(in: message), let object = try? JSONSerialization.jsonObject(with: inner) as? [String: Any],
              let status = object["http_status"] as? Int else { return nil }
        return Turn(status: status, message: object["message"] as? String)
    }

    /// 這次對話的紀錄裡，失敗的那一輪（design §154.4）：代號只有這裡有，標準輸出只給一句話
    struct Turn: Equatable {
        /// -32003：額度用完（HTTP 429）；-32000：要登入。2.x 沒有
        var code: Int?
        var status: Int?
        /// auth：要使用者重新登入；auth_transient：登入還在，只是暫時換不到憑證，自己會好
        var kind: String?
        var message: String?
    }

    nonisolated static func turn(_ home: URL) -> Turn? {
        // sessions/<工作目錄>/<對話>/updates.jsonl：這個設定資料夾只跑過這一次，只有一份
        let sessions = home.appendingPathComponent("sessions", isDirectory: true)
        guard let file = FileManager.default.enumerator(at: sessions, includingPropertiesForKeys: nil)?
            .compactMap({ $0 as? URL }).first(where: { $0.lastPathComponent == "updates.jsonl" }),
              let text = try? String(contentsOf: file, encoding: .utf8) else { return nil }
        return turn(updates: text)
    }

    nonisolated static func turn(updates: String) -> Turn? {
        var kind: String?, turn: Turn?
        for line in updates.split(separator: "\n") {
            guard let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any],
                  let update = (object["params"] as? [String: Any])?["update"] as? [String: Any] else { continue }
            switch update["sessionUpdate"] as? String {
            case "retry_state" where update["type"] as? String == "failed": kind = update["error_type"] as? String
            case "turn_completed":
                guard let error = update["error"] as? [String: Any], let code = error["code"] as? Int else { turn = nil; continue }
                let data = error["data"] as? [String: Any]
                turn = Turn(code: code, status: data?["http_status"] as? Int, message: data?["message"] as? String ?? error["data"] as? String)
            default: break
            }
        }
        turn?.kind = kind
        return turn
    }

    /// 沒有結果的原因：代號說得出來的直接說，其他的照一般的失敗再試一次
    nonisolated static func failure(_ result: SubprocessResult, answer: Answer, turn: Turn?, model: String) -> CLIAttemptFailure {
        let message = turn?.message ?? answer.message ?? result.stderrTail(500)
        // 2.x 的 401 分不出是要重新登入、還是暫時換不到憑證
        let unsure = turn?.code == nil && turn?.status == 401
        let reason: LLMError? = switch (turn?.code, turn?.status, turn?.kind) {
        case (-32003, _, _), (_, 402?, _), (_, 429?, _): .cliLimited(.grok, resetsAt: nil, message: message)
        case (_, _, "auth_transient"?),
             _ where unsure: nil
        case (-32000, _, _), (_, 401?, _), (_, _, "auth"?): .notLoggedIn("grok")
        case (_, 404?, _): .modelUnavailable(.grok, model: model, chosen: !model.isEmpty, message: message)
        default: nil
        }
        let known = turn != nil || answer.finished
        return CLIAttemptFailure(reason: reason, unsure: unsure ? .notLoggedIn("grok") : nil, coded: known, message: message,
                                 cause: known ? .cliError : .cli(result), answered: known)
    }

    func listModels() async -> [String] { await listChoices().map(\.id) }

    /// 這個帳號能用的模型和名稱；沒登入、問不到是空的
    func listChoices() async -> [LLMModelChoice] {
        guard let exe = Paths.findTool("grok"), let status = await GrokStatus.ask(exe), status.signedIn else { return [] }
        return status.models
    }
}

/// 登入了沒有、能用哪些模型（design §154.4）：跟 `grok agent stdio`（ACP，編輯器接 grok 用的介面）打一次招呼，
/// 不開對話、不花額度，約 0.1 秒
struct GrokStatus: Equatable {
    var signedIn: Bool
    var models: [LLMModelChoice]

    private static let hello = #"{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":1,"clientCapabilities":{}}}"#

    /// 招呼的回答；別的行、舊版沒有這個欄位是 nil（看不出來）
    nonisolated static func parse(_ line: String) -> GrokStatus? {
        guard let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any], object["id"] as? Int == 1,
              let meta = (object["result"] as? [String: Any])?["_meta"] as? [String: Any],
              let method = meta["defaultAuthMethodId"] else { return nil }
        let models = (meta["modelState"] as? [String: Any])?["availableModels"] as? [[String: Any]] ?? []
        return GrokStatus(signedIn: method is String, models: models.compactMap { model in
            guard let id = model["modelId"] as? String, !id.isEmpty else { return nil }
            return LLMModelChoice(id: id, name: model["name"] as? String ?? id)
        })
    }

    /// 等多久（測試會改）
    static var patience = 15.0

    /// 標準輸入要開著等回答；15 秒沒有回答是 nil
    static func ask(_ exe: URL) async -> GrokStatus? {
        guard let home = try? Paths.makeTempDirectory() else { return nil }
        defer { try? FileManager.default.removeItem(at: home) }
        try? GrokCLI.prepare(home: home)
        let process = Subprocess(exe, ["agent", "stdio"], environment: GrokCLI.environment(home: home.path), directory: FileManager.default.temporaryDirectory)
        let status = OSAllocatedUnfairLock<GrokStatus?>(initialState: nil)
        _ = try? await process.run(input: Data((hello + "\n").utf8), keepsInputOpen: true, timeout: patience) { line in
            guard let answer = parse(line) else { return }
            status.withLock { $0 = answer }
            // 問完了：關掉輸入它就會結束；3 秒還在就結束它
            process.closeInput()
            DispatchQueue.global().asyncAfter(deadline: .now() + 3) { process.terminate() }
        }
        return status.withLock { $0 }
    }

    /// 確定是沒登入：登入過期又連不到時它也說沒登入，連得到登入的網站才算；看不出來是 nil
    static func signedIn(_ exe: URL) async -> Bool? {
        guard let status = await ask(exe) else { return nil }
        if status.signedIn { return true }
        return await NetworkStatus.reaches(GrokCLI.signInServer) ? false : nil
    }

    /// 對話沒開始就停了的原因：沒登入、填的模型不在清單裡；說不出來是 nil
    static func reason(_ exe: URL, model: String, message: String) async -> LLMError? {
        guard let status = await ask(exe) else { return nil }
        guard status.signedIn else { return await NetworkStatus.reaches(GrokCLI.signInServer) ? .notLoggedIn("grok") : nil }
        guard !model.isEmpty, !status.models.isEmpty, !status.models.contains(where: { $0.id == model }) else { return nil }
        return .modelUnavailable(.grok, model: model, chosen: true, message: message)
    }
}
