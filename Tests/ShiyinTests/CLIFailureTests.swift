import XCTest
@testable import Shiyin

/// CLI 的整理工具失敗時照固定的代號說原因，代號說不出來就自動再試一次（R180、design §149）：同 Windows 的 CliFailureTests。
/// 用假的 claude、codex、agy；回的內容是 2026-12-29 用 Claude Code 2.1.354、Codex 0.180.0、agy 1.6.5 實測的樣子
@MainActor
final class CLIFailureTests: ShiyinTestCase {
    /// 整理的第 n 次印 out.n、err.n，用 code.n 結束，codex 把 result.n 寫進 -o 的檔案；查登入、額度、模型印 <名稱>.out，用 <名稱>.code 結束
    private static let script = #"""
        #!/bin/sh
        dir=$(dirname "$0")
        printf '%s\n' "$*" >> "$dir/calls"
        answer() { cat "$dir/$1.out" 2>/dev/null; exit "$(cat "$dir/$1.code" 2>/dev/null || echo 0)"; }
        case "$1 $2" in
          "auth status"|"login status"|"login --status") answer login;;
          "usage --json") answer usage;;
          "models "*) answer models;;
          "app-server "*)
            [ -f "$dir/limits.out" ] || exit 2
            while IFS= read -r line; do
              case "$line" in
                *'"id":2,'*) cat "$dir/limits.out";;
                *'"id":3,'*) cat "$dir/catalog.out";;
                *'"id":4,'*) cat "$dir/config.out";;
                *'"id":5,'*) cat "$dir/account.out";;
              esac
            done
            exit 0;;
        esac
        n=$(( $(cat "$dir/count" 2>/dev/null || echo 0) + 1 ))
        echo "$n" > "$dir/count"
        cat > "$dir/input.$n"
        while [ $# -gt 0 ]; do
          [ "$1" = "-o" ] && [ -f "$dir/result.$n" ] && cp "$dir/result.$n" "$2"
          shift
        done
        [ -f "$dir/err.$n" ] && cat "$dir/err.$n" >&2
        [ -f "$dir/out.$n" ] && cat "$dir/out.$n"
        exit "$(cat "$dir/code.$n" 2>/dev/null || echo 0)"
        """#

    /// 有沒有連到 agy 的登入伺服器
    final class SignInServer: URLProtocol {
        nonisolated(unsafe) static var reachable = true
        override class func canInit(with request: URLRequest) -> Bool { request.url?.host() == "oauth2.googleapis.com" }
        override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
        override func startLoading() {
            guard Self.reachable else { client?.urlProtocol(self, didFailWithError: URLError(.cannotFindHost)); return }
            client?.urlProtocol(self, didReceive: HTTPURLResponse(url: request.url!, statusCode: 404, httpVersion: nil, headerFields: nil)!, cacheStoragePolicy: .notAllowed)
            client?.urlProtocolDidFinishLoading(self)
        }
        override func stopLoading() {}
    }

    private var tools: URL!

    override func setUp() async throws {
        try await super.setUp()
        tools = Self.home.appendingPathComponent("tools-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: tools, withIntermediateDirectories: true)
        for name in ["claude", "codex", "agy"] {
            try write(name, Self.script)
            try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: tools.appendingPathComponent(name).path)
        }
        UserDefaults.standard.register(defaults: ["debugToolDirectory": tools.path])
        CLIRun.retryDelays = (0, 0)
        NetworkStatus.testOverride = false
        SignInServer.reachable = true
        URLProtocol.registerClass(SignInServer.self)
    }

    override func tearDown() async throws {
        UserDefaults.standard.register(defaults: ["debugToolDirectory": ""])
        CLIRun.retryDelays = (2, 15)
        NetworkStatus.testOverride = nil
        URLProtocol.unregisterClass(SignInServer.self)
        try await super.tearDown()
    }

    private func write(_ name: String, _ text: String) throws {
        try text.write(to: tools.appendingPathComponent(name), atomically: true, encoding: .utf8)
    }

    /// 整理跑了幾次
    private var runs: Int {
        Int((try? String(contentsOf: tools.appendingPathComponent("count"), encoding: .utf8))?.trimmingCharacters(in: .whitespacesAndNewlines) ?? "") ?? 0
    }

    private var calls: [String] {
        ((try? String(contentsOf: tools.appendingPathComponent("calls"), encoding: .utf8)) ?? "").split(separator: "\n").map(String.init)
    }

    private func ask(_ backend: any LLMBackend, images: [LLMImage] = []) async throws -> String {
        String(decoding: try await backend.generateJSON(system: "S", prompt: "P", format: .meetingNotes, images: images, onStart: { _ in }), as: UTF8.self)
    }

    private func failure(_ backend: any LLMBackend, line: UInt = #line) async -> LLMError? {
        do {
            let output = try await ask(backend)
            XCTFail("要失敗，拿到 \(output)", line: line)
        } catch let error as LLMError {
            return error
        } catch {
            XCTFail("要是 LLMError，拿到 \(error)", line: line)
        }
        return nil
    }

    // MARK: Claude Code

    private static let claudeOK = #"{"type":"system","subtype":"init","model":"claude-opus-5-6"}"# + "\n"
        + #"{"type":"result","subtype":"success","is_error":false,"result":"","structured_output":{"title":"週會"}}"#

    /// 失敗時 claude 印的：init、assistant（代號在 error）、result（狀態碼在 api_error_status）；event 是 rate_limit_event 那一行
    private static func claudeError(_ code: String?, _ status: Int?, _ message: String, event: String? = nil) -> String {
        let error = code.map { #","error":"\#($0)""# } ?? ""
        return ([#"{"type":"system","subtype":"init","model":"claude-opus-5-6"}"#, event,
                 #"{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"\#(message)"}]}\#(error)}"#,
                 #"{"type":"result","subtype":"success","is_error":true,"api_error_status":\#(status.map(String.init) ?? "null"),"result":"\#(message)"}"#]
            as [String?]).compactMap { $0 }.joined(separator: "\n") + "\n"
    }

    /// 代號說得出來的原因：沒登入、額度用完、模型不能用；其他的有代號但不是這三種
    func testClaudeCodes() {
        let cases: [(String?, Int?, String?)] = [
            ("authentication_failed", nil, "LLMError.notLoggedIn(claude)"), ("authentication_failed", 401, "LLMError.notLoggedIn(claude)"),
            ("authentication_failed", 403, "LLMError.notLoggedIn(claude)"), ("oauth_org_not_allowed", nil, "LLMError.notLoggedIn(claude)"),
            ("rate_limit", 429, "LLMError.limited"), ("billing_error", 400, "LLMError.limited"), ("unknown", 402, "LLMError.limited"),
            ("model_not_found", 404, "LLMError.notConfigured"),
            ("server_error", 529, nil), ("server_error", nil, nil), ("invalid_request", 400, nil), (nil, 413, nil), (nil, nil, nil),
        ]
        for (code, status, expected) in cases {
            let result = SubprocessResult(status: 1, reason: .exit, stdout: Data(Self.claudeError(code, status, "x").utf8), stderr: "")
            let failure = ClaudeCLI.failure(result, model: "")
            XCTAssertEqual(failure.reason?.logSummary, expected, "\(code ?? "-") \(status ?? 0)")
            XCTAssertEqual(failure.coded, code != nil || status != nil)
            XCTAssertTrue(failure.answered)
            XCTAssertEqual(failure.cause, .cliError)
            XCTAssertEqual(failure.message, "x")
        }
        // 訊息寫什麼都不影響判斷
        let misleading = SubprocessResult(status: 1, reason: .exit, stdout: Data(Self.claudeError("server_error", 500, "usage limit reached, please run /login").utf8), stderr: "")
        XCTAssertNil(ClaudeCLI.failure(misleading, model: "").reason)
        // 一行 JSON 都沒有（舊版不認得參數）
        let old = ClaudeCLI.failure(SubprocessResult(status: 1, reason: .exit, stdout: Data(), stderr: "error: unknown option '--effort'\n"), model: "")
        XCTAssertFalse(old.answered)
        XCTAssertFalse(old.coded)
        XCTAssertEqual(old.cause, .cliExit1)
    }

    /// 模型不能用：自己填的寫那個名字；沒填時寫 Claude Code 這次用的
    func testClaudeModelMessage() {
        let result = SubprocessResult(status: 1, reason: .exit, stdout: Data(Self.claudeError("model_not_found", 404, "not available").utf8), stderr: "")
        XCTAssertEqual(ClaudeCLI.failure(result, model: "sonnet-9").reason?.localizedDescription,
                       "Claude Code 現在不能用模型 sonnet-9。請到設定 → 整理工具換一個模型，或留空用預設。\nClaude Code 的訊息：not available")
        XCTAssertEqual(ClaudeCLI.failure(result, model: "").reason?.localizedDescription,
                       "Claude Code 預設的模型 claude-opus-5-6 現在不能用。請到設定 → 整理工具的「模型」選一個能用的。\nClaude Code 的訊息：not available")
        XCTAssertEqual(LLMError.modelUnavailable(.claude, model: "", chosen: false, message: "").localizedDescription,
                       "Claude Code 預設的模型現在不能用。請到設定 → 整理工具的「模型」選一個能用的。")
    }

    /// 額度用完：不再試，說幾點恢復（rate_limit_event 的 resetsAt，只看 rejected 的那一行）
    func testClaudeLimitIsNotRetried() async throws {
        let resets = Int(Date().timeIntervalSince1970) + 3 * 86400
        try write("out.1", Self.claudeError("rate_limit", 429, "You've hit your weekly limit", event:
            #"{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","resetsAt":\#(resets),"rateLimitType":"seven_day"}}"#))
        try write("code.1", "1")
        let error = await failure(ClaudeCLI(model: ""))
        guard case .limited(let message)? = error else { return XCTFail("\(String(describing: error))") }
        let time = try XCTUnwrap(LLMError.resetText(Date(timeIntervalSince1970: Double(resets))))
        XCTAssertEqual(message, "Claude Code 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Codex 或 API。\n" + time)
        XCTAssertEqual(runs, 1)
    }

    /// 伺服器忙：自動再試一次就好；再試的那一次不帶圖片
    func testRetriesOnceAndSucceeds() async throws {
        try write("out.1", Self.claudeError("server_error", 529, "Overloaded"))
        try write("code.1", "1")
        try write("out.2", Self.claudeOK)
        let image = LLMImage(label: "[00:10] 的畫面", jpeg: Data([1, 2, 3]))
        let output = try await ask(ClaudeCLI(model: ""), images: [image])
        XCTAssertEqual(output, #"{"title":"週會"}"#)
        XCTAssertEqual(runs, 2)
        XCTAssertTrue(calls[0].contains("--input-format stream-json"))
        XCTAssertFalse(calls[1].contains("--input-format stream-json"))
        XCTAssertEqual(try String(contentsOf: tools.appendingPathComponent("input.2"), encoding: .utf8), "P")
    }

    /// 一直失敗：再試過一次就停，說明下一行附工具自己的訊息；統計的種類照舊
    func testGivesUpAfterOneRetry() async throws {
        for n in 1...2 {
            try write("out.\(n)", Self.claudeError("server_error", 500, "Internal server error"))
            try write("code.\(n)", "1")
        }
        let error = await failure(ClaudeCLI(model: ""))
        guard case .failed(let message, cause: .cliError)? = error else { return XCTFail("\(String(describing: error))") }
        XCTAssertEqual(message, "Claude Code 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。\nClaude Code 的訊息：Internal server error")
        XCTAssertEqual(runs, 2)
        // 有代號：不用再問登入
        XCTAssertFalse(calls.contains { $0.hasPrefix("auth status") })
    }

    /// 舊版不認得 --effort（一行 JSON 都沒有）：再試的那一次不帶
    func testOldClaudeWithoutEffort() async throws {
        try write("err.1", "error: unknown option '--effort'\n")
        try write("code.1", "1")
        try write("out.2", Self.claudeOK)
        try write("login.out", #"{"loggedIn":true,"email":"a@example.com"}"#)
        let output = try await LLMUse.$current.withValue(LLMUse(purpose: "ask")) { try await ask(ClaudeCLI(model: "")) }
        XCTAssertEqual(output, #"{"title":"週會"}"#)
        let generations = calls.filter { $0.hasPrefix("-p") }
        XCTAssertEqual(generations.count, 2)
        XCTAssertTrue(generations[0].contains("--effort low"))
        XCTAssertFalse(generations[1].contains("--effort"))
    }

    /// 一個代號都沒有：問它登入了沒有
    func testClaudeWithoutCodesAsksLogin() async throws {
        try write("err.1", "something odd\n")
        try write("code.1", "1")
        try write("login.out", #"{"loggedIn":false}"#)
        try write("login.code", "1")
        let error = await failure(ClaudeCLI(model: ""))
        XCTAssertEqual(error?.logSummary, "LLMError.notLoggedIn(claude)")
        XCTAssertEqual(runs, 1)
    }

    /// 沒有網路：不問工具、不再試
    func testOffline() async throws {
        NetworkStatus.testOverride = true
        try write("out.1", Self.claudeError("server_error", nil, "Unable to connect to API"))
        try write("code.1", "1")
        let error = await failure(ClaudeCLI(model: ""))
        guard case .unreachable("目前沒有網路，請連上網路後再試")? = error else { return XCTFail("\(String(describing: error))") }
        XCTAssertEqual(runs, 1)
    }

    /// 等著再試的時候按取消：馬上停，不再跑
    func testCancelWhileWaiting() async throws {
        CLIRun.retryDelays = (60, 60)
        try write("out.1", Self.claudeError("server_error", 500, "x"))
        try write("code.1", "1")
        let task = Task { try await ask(ClaudeCLI(model: "")) }
        for _ in 0..<100 where runs == 0 { try await Task.sleep(for: .milliseconds(50)) }
        try await Task.sleep(for: .milliseconds(500))
        let start = Date()
        task.cancel()
        do {
            _ = try await task.value
            XCTFail("要丟出取消")
        } catch { XCTAssertTrue(error is CancellationError, "\(error)") }
        XCTAssertLessThan(Date().timeIntervalSince(start), 3)
        XCTAssertEqual(runs, 1)
    }

    // MARK: Codex

    private static let codexBusy = #"{"type":"thread.started","thread_id":"1"}"# + "\n" + #"{"type":"turn.started"}"# + "\n"
        + #"{"type":"error","message":"Reconnecting... 1/5"}"# + "\n"
        + #"{"type":"turn.failed","error":{"message":"We're currently experiencing high demand, which may cause temporary errors."}}"# + "\n"

    /// app-server 的回答；額度的內容照官方的欄位
    private func codexAnswers(limits: String? = nil, catalog: String = "gpt-6.3", config: String = "{}", account: String = "null") throws {
        let normal = #"{"primary":{"usedPercent":20,"resetsAt":1800000000},"secondary":{"usedPercent":35,"resetsAt":1800500000},"credits":{"hasCredits":false,"unlimited":false},"rateLimitReachedType":null}"#
        try write("limits.out", #"{"id":2,"result":{"ordinaryUsageAllowed":null,"rateLimits":\#(limits ?? normal)}}"# + "\n")
        try write("catalog.out", #"{"id":3,"result":{"data":[{"id":"\#(catalog)","model":"\#(catalog)","hidden":false,"isDefault":true}],"nextCursor":null}}"# + "\n")
        try write("config.out", #"{"id":4,"result":{"config":\#(config)}}"# + "\n")
        try write("account.out", #"{"id":5,"result":{"account":\#(account),"requiresOpenaiAuth":true}}"# + "\n")
    }

    /// 回答的一行一行 → 原因
    private func reason(_ lines: [String], model: String = "") -> LLMError? {
        var answers = CodexStatus.Answers()
        lines.forEach { answers.add($0) }
        return answers.reason(model: model, message: "m")
    }

    /// 伺服器忙（訊息是英文、沒有代號）：問過登入、額度、模型都沒問題，自動再試一次就好
    func testCodexRetriesWhenNothingIsWrong() async throws {
        try codexAnswers()
        try write("out.1", Self.codexBusy)
        try write("code.1", "1")
        try write("result.2", #"{"title":"週會"}"#)
        let output = try await ask(CodexCLI(model: ""))
        XCTAssertEqual(output, #"{"title":"週會"}"#)
        XCTAssertEqual(runs, 2)
        XCTAssertTrue(calls[0].contains("--json"))
        XCTAssertEqual(calls.filter { $0.hasPrefix("app-server") }.count, 1)
    }

    /// 一直失敗：說明下一行是 turn.failed 的訊息（不是重連的那一行、不含提示詞）
    func testCodexGivesUp() async throws {
        try codexAnswers()
        for n in 1...2 {
            try write("out.\(n)", Self.codexBusy)
            try write("err.\(n)", "user\n逐字稿的內容\n")
            try write("code.\(n)", "1")
        }
        let error = await failure(CodexCLI(model: ""))
        guard case .failed(let message, cause: .cliExit1)? = error else { return XCTFail("\(String(describing: error))") }
        XCTAssertEqual(message, "Codex 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。\nCodex 的訊息：We're currently experiencing high demand, which may cause temporary errors.")
        XCTAssertEqual(runs, 2)
    }

    /// 設定檔壞掉時 app-server 每一題都回錯誤，`codex login status` 的結束代碼也是 1（跟沒登入一樣）
    private func brokenCodexConfig() throws {
        for (file, id) in [("limits", 2), ("catalog", 3), ("config", 4), ("account", 5)] {
            try write("\(file).out", #"{"id":\#(id),"error":{"code":-32603,"message":"invalid configuration at config.toml:2:6"}}"# + "\n")
        }
        try write("login.out", "Error loading configuration: config.toml:2:6: key with no value\n")
        try write("login.code", "1")
    }

    /// 還沒開始就失敗（設定檔壞掉）：沒有事件，錯誤在 stderr。不能說成沒登入，使用者重新登入也沒有用
    func testCodexErrorBeforeItStarts() async throws {
        try brokenCodexConfig()
        for n in 1...2 {
            try write("err.\(n)", "Error loading config.toml: invalid type\n")
            try write("code.\(n)", "1")
        }
        let error = await failure(CodexCLI(model: ""))
        XCTAssertEqual(error?.localizedDescription, "Codex 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。\nCodex 的訊息：Error loading config.toml: invalid type")
    }

    /// 登入被取消：額度查不到才問帳號（換發 token）；不再試
    func testCodexSignedOut() async throws {
        try codexAnswers()
        try write("limits.out", #"{"id":2,"error":{"code":-32600,"message":"codex account authentication required to read rate limits"}}"# + "\n")
        try write("out.1", Self.codexBusy)
        try write("code.1", "1")
        let error = await failure(CodexCLI(model: ""))
        XCTAssertEqual(error?.logSummary, "LLMError.notLoggedIn(codex)")
        XCTAssertEqual(runs, 1)
    }

    /// 舊版沒有 app-server：問不出原因，照一般的失敗再試一次
    func testCodexWithoutAppServer() async throws {
        try write("out.1", Self.codexBusy)
        try write("code.1", "1")
        try write("login.code", "1")
        try write("result.2", "{}")
        let output = try await ask(CodexCLI(model: ""))
        XCTAssertEqual(output, "{}")
        XCTAssertEqual(runs, 2)
    }

    /// app-server 的回答 → 原因（design §149.2 的表）
    func testCodexAnswers() throws {
        let catalog = #"{"id":3,"result":{"data":[{"id":"gpt-6.3","model":"gpt-6.3"},{"id":"gpt-6.3-mini","model":"gpt-6.3-mini","hidden":true}],"nextCursor":null}}"#
        let config = #"{"id":4,"result":{"config":{"model":null,"model_provider":null}}}"#
        func limits(_ body: String, allowed: String = "null") -> String { #"{"id":2,"result":{"ordinaryUsageAllowed":\#(allowed),"rateLimits":\#(body)}}"# }
        let normal = limits(#"{"primary":{"usedPercent":99,"resetsAt":1800000000},"secondary":null,"credits":null,"rateLimitReachedType":null}"#)
        XCTAssertNil(reason([normal, catalog, config]))

        // 額度：用滿的那一段、伺服器說的種類、花費上限、伺服器說不能用；還有加購的點數就不算
        let full = #"{"primary":{"usedPercent":100,"resetsAt":4000000000},"secondary":{"usedPercent":40,"resetsAt":4100000000},"credits":{"hasCredits":false,"unlimited":false}}"#
        XCTAssertEqual(reason([limits(full), catalog, config])?.localizedDescription,
                       "Codex 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Claude Code 或 API。\n" + (LLMError.resetText(Date(timeIntervalSince1970: 4_000_000_000)) ?? "?"))
        XCTAssertNil(reason([limits(full.replacingOccurrences(of: #""hasCredits":false"#, with: #""hasCredits":true"#)), catalog, config]))
        for body in [#"{"primary":null,"secondary":null,"rateLimitReachedType":"workspace_member_credits_depleted"}"#, #"{"primary":null,"secondary":null,"spendControlReached":true}"#] {
            XCTAssertEqual(reason([limits(body), catalog, config])?.localizedDescription,
                           "Codex 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Claude Code 或 API。\nCodex 的訊息：m")
        }
        XCTAssertEqual(reason([limits(#"{"primary":null,"secondary":null}"#, allowed: "false"), catalog, config])?.logSummary, "LLMError.limited")
        // 用自訂的服務：ChatGPT 帳號的額度滿了也跟它無關（設定可能寫在 profile 裡，看不出是哪個服務）
        for own in [#""model_provider":"azure""#, #""model_provider":null,"profile":"work""#] {
            XCTAssertNil(reason([limits(full), catalog, config.replacingOccurrences(of: #""model_provider":null"#, with: own)]))
        }

        // 模型：清單裡沒有；隱藏的也算有。自訂的服務、清單沒有完整給時不判斷
        XCTAssertNil(reason([normal, catalog, config], model: "gpt-6.3-mini"))
        XCTAssertEqual(reason([normal, catalog, config], model: "gpt-5")?.localizedDescription,
                       "Codex 現在不能用模型 gpt-5。請到設定 → 整理工具換一個模型，或留空用預設。\nCodex 的訊息：m")
        XCTAssertEqual(reason([normal, catalog, config.replacingOccurrences(of: #""model":null"#, with: #""model":"gpt-5""#)])?.localizedDescription,
                       "Codex 預設的模型 gpt-5 現在不能用。請到設定 → 整理工具的「模型」選一個能用的。\nCodex 的訊息：m")
        XCTAssertNil(reason([normal, catalog, config.replacingOccurrences(of: #""model_provider":null"#, with: #""model_provider":"azure""#)], model: "gpt-5"))
        XCTAssertNil(reason([normal, catalog.replacingOccurrences(of: #""nextCursor":null"#, with: #""nextCursor":"2""#), config], model: "gpt-5"))

        // API key 登入：額度查不到、帳號還在，看不出原因；沒登入；自己的服務不用登入
        let noLimits = #"{"id":2,"error":{"code":-32600,"message":"chatgpt authentication required"}}"#
        XCTAssertNil(reason([noLimits, catalog, config, #"{"id":5,"result":{"account":{"type":"apiKey"},"requiresOpenaiAuth":true}}"#]))
        XCTAssertEqual(reason([noLimits, catalog, config, #"{"id":5,"result":{"account":null,"requiresOpenaiAuth":true}}"#])?.logSummary, "LLMError.notLoggedIn(codex)")
        XCTAssertNil(reason([noLimits, catalog, config, #"{"id":5,"result":{"account":null,"requiresOpenaiAuth":false}}"#]))
        // 沒等到的題目不影響已經有答案的：說了沒登入就是沒登入；設定還沒回來時不能拿額度來說
        XCTAssertEqual(reason([noLimits, #"{"id":5,"result":{"account":null,"requiresOpenaiAuth":true}}"#])?.logSummary, "LLMError.notLoggedIn(codex)")
        XCTAssertNil(reason([limits(full), catalog]))
    }

    /// 什麼時候問完：額度查不到時要等帳號的回答；通知、看不懂的行不算
    func testCodexAnswersComplete() {
        var answers = CodexStatus.Answers()
        for line in ["not json", #"{"method":"account/updated","params":{}}"#, #"{"id":7,"method":"currentTime/read"}"#, #"{"id":3,"result":{}}"#, #"{"id":4,"error":{"code":1}}"#] { answers.add(line) }
        XCTAssertFalse(answers.complete)
        answers.add(#"{"id":2,"error":{"code":-32600}}"#)
        XCTAssertTrue(answers.needsAccount)
        XCTAssertFalse(answers.complete)
        answers.add(#"{"id":5,"result":{}}"#)
        XCTAssertTrue(answers.complete)
    }

    func testCodexErrorMessage() {
        XCTAssertEqual(CodexCLI.errorMessage(Data(Self.codexBusy.utf8)), "We're currently experiencing high demand, which may cause temporary errors.")
        XCTAssertEqual(CodexCLI.errorMessage(Data((#"{"type":"error","message":"a"}"# + "\n" + #"{"type":"error","message":"b"}"#).utf8)), "b")
        XCTAssertNil(CodexCLI.errorMessage(Data("user\n逐字稿\n".utf8)))
    }

    // MARK: Antigravity

    private static let agyUsage = #"{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"name":"Gemini Models","buckets":[{"id":"gemini-weekly","window":"weekly","remaining_fraction":%@,"reset_time":"2099-01-05T02:06:58Z"}]},{"name":"Claude and GPT models","buckets":[{"id":"3p-weekly","window":"weekly","remaining_fraction":0,"reset_time":"2099-01-06T02:06:58Z"},{"id":"3p-5h","window":"5h","remaining_fraction":0.5,"reset_time":"2099-01-01T02:06:58Z"}]}]}}}"#

    /// 額度分組：Gemini 的跟其他模型的分開算，沒填模型當成 Gemini
    func testAgyUsedUp() throws {
        let half = Data(Self.agyUsage.replacingOccurrences(of: "%@", with: "0.4").utf8), empty = Data(Self.agyUsage.replacingOccurrences(of: "%@", with: "0").utf8)
        XCTAssertNil(AntigravityCLI.usedUp(half, model: ""))
        XCTAssertNil(AntigravityCLI.usedUp(half, model: "gemini-4-hydrogen-high"))
        XCTAssertEqual(AntigravityCLI.usedUp(empty, model: ""), .init(resetsAt: try Date("2099-01-05T02:06:58Z", strategy: .iso8601)))
        XCTAssertEqual(AntigravityCLI.usedUp(half, model: "claude-sonnet-5-6"), .init(resetsAt: try Date("2099-01-06T02:06:58Z", strategy: .iso8601)))
        XCTAssertNil(AntigravityCLI.usedUp(Data(), model: ""))
    }

    private static let agyFailed = #"{"event":"result","result":{"status":"ERROR","error":"Individual quota reached. Resets in 157h34m50s."}}"# + "\n"

    func testAgyReasons() async throws {
        try write("out.1", Self.agyFailed)
        try write("code.1", "3")
        // 沒登入：結束代碼 1，而且連得到登入的伺服器
        try write("login.code", "1")
        let signedOut = await failure(AntigravityCLI(model: ""))
        XCTAssertEqual(signedOut?.logSummary, "LLMError.notLoggedIn(agy)")
        // 額度用完
        try write("count", "0")
        try write("login.code", "0")
        try write("usage.out", Self.agyUsage.replacingOccurrences(of: "%@", with: "0"))
        let limited = await failure(AntigravityCLI(model: ""))
        XCTAssertEqual(limited?.logSummary, "LLMError.limited")
        XCTAssertTrue(limited?.localizedDescription.hasPrefix("Antigravity 的用量額度用完了，") == true)
        // 填的模型不在清單裡
        try write("count", "0")
        try write("usage.out", Self.agyUsage.replacingOccurrences(of: "%@", with: "0.5"))
        try write("models.out", "Fetching available models...\ngemini-4-hydrogen-high\tGemini Hydrogen (High)\n")
        try write("out.2", Self.agyFailed)
        try write("code.2", "3")
        let model = await failure(AntigravityCLI(model: "gemini-2"))
        XCTAssertEqual(model?.logSummary, "LLMError.notConfigured")
        XCTAssertEqual(runs, 2)
    }

    /// 用的模型不在清單裡：那只是旁證，先照樣再試一次，好了就算了（只是忙的話不能說成模型不能用、暫停整理）；又失敗才說是模型
    func testUnlistedModelIsRetriedFirst() async throws {
        try codexAnswers()
        try write("out.1", Self.codexBusy)
        try write("code.1", "1")
        try write("result.2", #"{"title":"週會"}"#)
        let output = try await ask(CodexCLI(model: "gpt-mine"))
        XCTAssertEqual(output, #"{"title":"週會"}"#)
        try write("count", "0")
        try write("out.2", Self.codexBusy)
        try write("code.2", "1")
        try FileManager.default.removeItem(at: tools.appendingPathComponent("result.2"))
        let error = await failure(CodexCLI(model: "gpt-mine"))
        XCTAssertEqual(error?.logSummary, "LLMError.notConfigured")
        XCTAssertEqual(runs, 2)
        // 工具自己的代號說的（claude 的 model_not_found）：不用再試
        try write("count", "0")
        try write("out.1", Self.claudeError("model_not_found", 404, "x"))
        let coded = await failure(ClaudeCLI(model: "x"))
        XCTAssertEqual(coded?.logSummary, "LLMError.notConfigured")
        XCTAssertEqual(runs, 1)
    }

    /// agy 的結束代碼 1 分不出沒登入和連不到：連不到登入的伺服器時看不出來，照一般的失敗再試一次
    func testAgyUnreachableIsNotSignedOut() async throws {
        SignInServer.reachable = false
        try write("login.code", "1")
        let status = await CLILogin.status(.antigravity)
        XCTAssertNil(status)
        for n in 1...2 { try write("out.\(n)", Self.agyFailed); try write("code.\(n)", "3") }
        let error = await failure(AntigravityCLI(model: ""))
        XCTAssertEqual(error?.localizedDescription, "Antigravity 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。\nAntigravity 的訊息：Individual quota reached. Resets in 157h34m50s.")
        XCTAssertEqual(runs, 2)
    }

    /// 登入狀態只看結束代碼，印出來的字只拿來顯示；舊版 agy 沒有 login --status（結束代碼 2）看 agy models
    func testLoginStatusReadsExitCodes() async throws {
        try write("login.out", "Logged in using ChatGPT\n")
        var status = await CLILogin.status(.codex)
        XCTAssertEqual(status, .init(loggedIn: true, detail: "Logged in using ChatGPT"))
        // Codex 的結束代碼 1：沒登入、設定檔壞掉、用自訂的服務都是，問 app-server 才知道是哪一種；沒有 app-server（舊版）看不出來
        try write("login.code", "1")
        status = await CLILogin.status(.codex)
        XCTAssertNil(status)
        try codexAnswers()
        try write("limits.out", #"{"id":2,"error":{"code":-32600,"message":"codex account authentication required"}}"# + "\n")
        status = await CLILogin.status(.codex)
        XCTAssertEqual(status, .init(loggedIn: false, detail: ""))
        // 只問帳號：額度、模型清單、設定都沒有回答也看得出來
        for file in ["limits", "catalog", "config"] { try write("\(file).out", "") }
        status = await CLILogin.status(.codex)
        XCTAssertEqual(status, .init(loggedIn: false, detail: ""))
        try write("account.out", #"{"id":5,"result":{"account":null,"requiresOpenaiAuth":false}}"# + "\n")
        status = await CLILogin.status(.codex)
        XCTAssertNil(status)
        try brokenCodexConfig()
        try write("login.code", "2")
        status = await CLILogin.status(.codex)
        XCTAssertNil(status)
        status = await CLILogin.status(.antigravity)
        XCTAssertEqual(status?.loggedIn, true)
        try write("models.code", "1")
        status = await CLILogin.status(.antigravity)
        XCTAssertEqual(status?.loggedIn, false)
    }

    // MARK: 說明

    /// 幾點恢復：今天的只寫幾點，其他天寫日期；過了的不寫
    func testResetText() throws {
        let calendar = Calendar.current
        let now = try XCTUnwrap(calendar.date(from: DateComponents(year: 2026, month: 12, day: 29, hour: 20)))
        let today = try XCTUnwrap(calendar.date(from: DateComponents(year: 2026, month: 12, day: 29, hour: 21, minute: 5)))
        let tomorrow = try XCTUnwrap(calendar.date(from: DateComponents(year: 2026, month: 12, day: 30, hour: 9)))
        XCTAssertEqual(LLMError.resetText(today, now: now), "預計 21:05 恢復。")
        XCTAssertEqual(LLMError.resetText(tomorrow, now: now), "預計 12月30日 09:00 恢復。")
        XCTAssertNil(LLMError.resetText(now, now: today))
    }

    /// 工具的訊息併成一行、最多 300 字；沒有訊息就不附
    func testToolMessage() {
        func text(_ message: String, note: String? = nil) -> String {
            LLMError.cliGaveUp(.codex, CLIAttemptFailure(message: message, cause: .cliExit1, note: note)).localizedDescription
        }
        let advice = "Codex 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。"
        XCTAssertEqual(text(""), advice)
        XCTAssertEqual(text(" a\n\n  b \n"), advice + "\nCodex 的訊息：a b")
        XCTAssertEqual(text(String(repeating: "x", count: 301)), advice + "\nCodex 的訊息：" + String(repeating: "x", count: 300) + "…")
        XCTAssertEqual(text("a", note: "附註"), advice + "\nCodex 的訊息：a\n附註")
        // 引導、設定頁在原因後面再接一句時，不含工具的訊息
        XCTAssertEqual(LLMError.reason(text("a", note: "附註")), advice)
        XCTAssertEqual(LLMError.reason("只有一段"), "只有一段")
    }

    /// 失敗橫幅的「重新登入」：看工作紀錄的種類，而且是現在選的那個工具
    func testNeedsLogin() {
        XCTAssertTrue(LLMError.needsLogin(errorKind: "LLMError.notLoggedIn(codex)", provider: .codex))
        XCTAssertFalse(LLMError.needsLogin(errorKind: "LLMError.notLoggedIn(codex)", provider: .claude))
        XCTAssertFalse(LLMError.needsLogin(errorKind: "LLMError.failed.cliExit1", provider: .codex))
        XCTAssertFalse(LLMError.needsLogin(errorKind: nil, provider: .codex))
        XCTAssertFalse(LLMError.needsLogin(errorKind: "LLMError.rejected", provider: .anthropic))
        XCTAssertEqual(SummarizerProblem.paused(.codex, "x", needsLogin: true).action, .login(.codex))
        XCTAssertEqual(SummarizerProblem.paused(.codex, "請重新登入").action, .openSettings)
    }

    /// 附圖片的請求失敗：可能是圖片的問題才改成只送文字
    func testMayBeImages() {
        for cause in [FailureCause.http400, .http404, .http413, .http500, .httpOther] { XCTAssertTrue(LLMError.failed("x", cause: cause).mayBeImages) }
        XCTAssertTrue(LLMError.badOutput("x").mayBeImages)
        for cause in [FailureCause.http503, .cliExit1, .cliError, .incomplete, .unknown] { XCTAssertFalse(LLMError.failed("image", cause: cause).mayBeImages) }
        XCTAssertFalse(LLMError.rejected("image").mayBeImages)
        XCTAssertFalse(LLMError.limited("image").mayBeImages)
        XCTAssertFalse(LLMError.unreachable("image").mayBeImages)
    }
}
