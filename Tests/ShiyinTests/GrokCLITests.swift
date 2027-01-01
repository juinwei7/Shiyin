import XCTest
@testable import Shiyin

/// Grok（grok CLI，R185、design §154）：參數、環境變數、結果和失敗的代號，同 Windows 的 GrokCliTests。
/// 用假的 grok；回的內容是 2027-01-01 用 grok 1.0.122 接本機的假伺服器錄的
@MainActor
final class GrokCLITests: ShiyinTestCase {
    /// `grok agent stdio` 收到一行招呼就回 hello.out，等輸入關掉才結束；整理的第 n 次記下參數、環境變數、兩個提示詞檔、工作目錄，
    /// 把 updates.n 放進設定資料夾當成這次對話的紀錄，印 out.n、err.n，用 code.n 結束
    private static let script = #"""
        #!/bin/sh
        dir=$(dirname "$0")
        if [ "$1 $2" = "agent stdio" ]; then
          IFS= read -r line
          printf '%s\n' "$line" >> "$dir/hellos"
          cat "$dir/hello.out" 2>/dev/null
          cat > /dev/null
          exit 0
        fi
        n=$(( $(cat "$dir/count" 2>/dev/null || echo 0) + 1 ))
        echo "$n" > "$dir/count"
        printf '%s\n' "$@" > "$dir/args.$n"
        printf '%s\n' "$GROK_HOME" > "$dir/home.$n"
        cp "$GROK_HOME/bundled/manifest.json" "$dir/manifest.$n"
        cp "$GROK_HOME/config.toml" "$dir/config.$n"
        ls -A > "$dir/workspace.$n"
        while [ $# -gt 0 ]; do
          [ "$1" = "--prompt-file" ] && cp "$2" "$dir/prompt.$n"
          [ "$1" = "--system-prompt-file" ] && cp "$2" "$dir/system.$n"
          shift
        done
        if [ -f "$dir/updates.$n" ]; then
          mkdir -p "$GROK_HOME/sessions/%2Ft/01a2"
          cp "$dir/updates.$n" "$GROK_HOME/sessions/%2Ft/01a2/updates.jsonl"
        fi
        [ -f "$dir/err.$n" ] && cat "$dir/err.$n" >&2
        [ -f "$dir/out.$n" ] && cat "$dir/out.$n"
        exit "$(cat "$dir/code.$n" 2>/dev/null || echo 0)"
        """#

    /// 有沒有連到登入的網站
    final class SignInServer: URLProtocol {
        nonisolated(unsafe) static var reachable = true
        override class func canInit(with request: URLRequest) -> Bool { request.url?.host() == "auth.x.ai" }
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
        try write("grok", Self.script)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: tools.appendingPathComponent("grok").path)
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

    private func read(_ name: String) -> String {
        ((try? String(contentsOf: tools.appendingPathComponent(name), encoding: .utf8)) ?? "").trimmingCharacters(in: .newlines)
    }

    private var runs: Int { Int(read("count")) ?? 0 }

    private func ask(_ model: String = "") async throws -> String {
        String(decoding: try await GrokCLI(model: model).generateJSON(system: "S", prompt: "逐字稿", format: .meetingNotes, images: [], onStart: { _ in }), as: UTF8.self)
    }

    private func failure(_ model: String = "", line: UInt = #line) async -> LLMError? {
        do {
            let output = try await ask(model)
            XCTFail("要失敗，拿到 \(output)", line: line)
        } catch let error as LLMError {
            return error
        } catch {
            XCTFail("要是 LLMError，拿到 \(error)", line: line)
        }
        return nil
    }

    // MARK: 錄下來的內容

    private static let ok = #"{"text":"{\"title\":\"週會\"}","stopReason":"end_turn","structuredOutput":{"title":"週會"},"type":"result","subtype":"success","is_error":false}"#
    private static let mismatch = #"{"text":"這不是 JSON","structuredOutput":null,"type":"result","subtype":"error_max_structured_output_retries","is_error":true,"errors":["model output was not valid JSON"]}"#
    /// 伺服器沒照限制回：結果包在文字裡
    private static let written = #"{"text":"好的：\n\n```json\n{\"title\":\"週會\"}\n```\n要調整再說。","structuredOutput":null,"type":"result","subtype":"error_max_structured_output_retries","is_error":true,"errors":["model output was not valid JSON"]}"#
    private static let stopped = #"{"type":"error","message":"Couldn't set model 'x'","cwd":"/t"}"#
    /// 2.0.31 接本機的假伺服器錄的：沒有對話紀錄檔，狀態碼夾在訊息裡
    private static func unified(_ status: Int) -> String {
        #"{"type":"error","message":"Internal error: {\n  \"message\": \"API error (status \#(status)): x\",\n  \"http_status\": \#(status)\n}","cwd":"/t"}"#
    }

    /// 一輪失敗的對話紀錄；data 是 error.data 的 JSON，kind 是 retry_state 的 error_type
    private static func updates(code: Int, data: String, kind: String) -> String {
        [#"{"timestamp":1,"method":"session/update","params":{"sessionId":"01a2","update":{"sessionUpdate":"user_message_chunk","content":{"type":"text","text":"逐字稿"}}}}"#,
         #"{"timestamp":2,"method":"_x.ai/session/update","params":{"sessionId":"01a2","update":{"sessionUpdate":"retry_state","type":"failed","error_type":"\#(kind)","message":"m"}}}"#,
         #"{"timestamp":3,"method":"_x.ai/session/update","params":{"sessionId":"01a2","update":{"sessionUpdate":"turn_completed","stop_reason":"error","error":{"code":\#(code),"message":"Internal error","data":\#(data)}}}}"#]
            .joined(separator: "\n") + "\n"
    }

    private static func status(_ status: Int, kind: String = "api") -> String {
        updates(code: -32603, data: #"{"message":"API error (status \#(status)): x","http_status":\#(status)}"#, kind: kind)
    }

    private static func hello(_ method: String, models: String = #"[{"modelId":"grok-4.6","name":"Grok 4.6"},{"modelId":"grok-4.5"}]"#) -> String {
        #"{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"_meta":{"grokShell":true,"defaultAuthMethodId":\#(method),"modelState":{"currentModelId":"grok-4.6","availableModels":\#(models)}}}}"# + "\n"
    }

    // MARK: 參數、環境變數

    /// 工具一個都不給、不連網；提示詞在檔案裡
    func testArguments() {
        let base = ["--prompt-file", "/t/prompt.txt", "--system-prompt-file", "/t/system.txt", "--output-format", "json", "--verbatim",
                    "--tools", "todo_write", "--disallowed-tools", "todo_write,search_tool,use_tool", "--disable-web-search",
                    "--no-memory", "--no-subagents", "--no-plan", "--permission-mode", "dontAsk"]
        XCTAssertEqual(GrokCLI.arguments(system: "/t/system.txt", prompt: "/t/prompt.txt", schema: nil, model: "", effort: nil), base)
        XCTAssertEqual(GrokCLI.arguments(system: "/t/system.txt", prompt: "/t/prompt.txt", schema: "{}", model: "grok-4.6", effort: "low"),
                       base + ["--json-schema", "{}", "-m", "grok-4.6", "--effort", "low"])
    }

    /// 設定資料夾是這次暫存的、登入檔是使用者的；上傳、同步、別的工具的規則都關掉
    func testEnvironment() {
        let environment = GrokCLI.environment(home: "/t/home")
        XCTAssertEqual(environment["GROK_HOME"], "/t/home")
        XCTAssertEqual(environment["GROK_AUTH_PATH"], GrokCLI.authFile(ProcessInfo.processInfo.environment))
        XCTAssertEqual(environment["GROK_STORAGE_MODE"], "local")
        XCTAssertEqual(environment["GROK_DISABLE_AUTOUPDATER"], "1")
        for name in ["GROK_MEMORY", "GROK_TELEMETRY_ENABLED", "GROK_TELEMETRY_TRACE_UPLOAD", "GROK_CLAUDE_RULES_ENABLED", "GROK_CURSOR_MCPS_ENABLED", "GROK_CODEX_SESSIONS_ENABLED",
                     "GROK_AGENT_HOST_SESSION_PORTABILITY", "GROK_MANAGED_MCPS_ENABLED", "GROK_HEADLESS_RETRY_DEADLINE_SECS"] {
            XCTAssertEqual(environment[name], "0", name)
        }
        XCTAssertEqual(GrokCLI.switches.count, 33)
        XCTAssertEqual(GrokCLI.authFile([:]), NSHomeDirectory() + "/.grok/auth.json")
        XCTAssertEqual(GrokCLI.authFile(["GROK_HOME": "/g"]), "/g/auth.json")
        XCTAssertEqual(GrokCLI.authFile(["GROK_HOME": "/g", "GROK_AUTH_PATH": "/a.json"]), "/a.json")
        XCTAssertEqual(GrokCLI.authFile(["GROK_HOME": "", "GROK_AUTH_PATH": ""]), NSHomeDirectory() + "/.grok/auth.json")
    }

    /// 只認官方安裝的位置：別人做的同名指令裝在 /opt/homebrew/bin 這些地方
    func testOnlyTheOfficialLocation() {
        UserDefaults.standard.register(defaults: ["debugToolDirectory": ""])
        XCTAssertEqual(Paths.locateTool("grok").map(\.url.path) ?? NSHomeDirectory() + "/.grok/bin/grok", NSHomeDirectory() + "/.grok/bin/grok")
    }

    // MARK: 結果、代號

    func testAnswer() throws {
        func answer(_ text: String) -> GrokCLI.Answer { GrokCLI.answer(Data(text.utf8)) }
        XCTAssertEqual(try JSONSerialization.jsonObject(with: XCTUnwrap(answer(Self.ok).output)) as? [String: String], ["title": "週會"])
        XCTAssertNil(answer(Self.mismatch).output)
        XCTAssertTrue(answer(Self.mismatch).finished)
        XCTAssertEqual(answer(Self.mismatch).message, "model output was not valid JSON")
        XCTAssertEqual(answer(Self.written).output, Data(#"{"title":"週會"}"#.utf8))
        // 前面的說明提到 {}：不拿空的當結果
        XCTAssertEqual(answer(#"{"type":"result","text":"照 {} 的格式：{\"title\":\"a\"}"}"#).output, Data(#"{"title":"a"}"#.utf8))
        XCTAssertNil(answer(#"{"type":"result","text":"{}"}"#).output)
        XCTAssertFalse(answer(Self.stopped).finished)
        XCTAssertEqual(answer(Self.stopped).message, "Couldn't set model 'x'")
        // 空的 structuredOutput 也不算：改看文字，文字裡沒有就是失敗，不會存成空白的紀錄
        XCTAssertEqual(answer(#"{"type":"result","structuredOutput":{},"text":"{\"title\":\"a\"}"}"#).output, Data(#"{"title":"a"}"#.utf8))
        for empty in ["{}", "[]"] {
            let answer = answer(#"{"type":"result","is_error":false,"structuredOutput":\#(empty),"text":"{}"}"#)
            XCTAssertNil(answer.output)
            XCTAssertTrue(answer.finished)
        }
        // 不是物件的結果不能拿去做成 JSON（會當掉）
        XCTAssertNil(answer(#"{"type":"result","is_error":false,"structuredOutput":null}"#).output)
        XCTAssertNil(answer(#"{"type":"result","is_error":false,"structuredOutput":"x"}"#).output)
        XCTAssertNil(answer("error: unexpected argument '--json-schema' found").message)
        // 2.x：狀態碼在訊息裡；跑完的文字裡有同樣的字不算
        XCTAssertEqual(answer(Self.unified(404)).turn, GrokCLI.Turn(status: 404, message: "API error (status 404): x"))
        XCTAssertNil(answer(Self.stopped).turn)
        XCTAssertNil(answer(#"{"type":"result","is_error":true,"errors":["{\"http_status\":404}"]}"#).turn)
        XCTAssertFalse(answer("").finished)
    }

    /// 代號說得出來的原因；說不出來的是 nil（照一般的失敗再試一次）
    func testCodes() {
        let cases: [(String, String?)] = [
            (Self.updates(code: -32003, data: #""API error (status 429 Too Many Requests): x""#, kind: "rate_limit"), "LLMError.limited"),
            (Self.status(402), "LLMError.limited"), (Self.status(429), "LLMError.limited"),
            (Self.status(401, kind: "auth"), "LLMError.notLoggedIn(grok)"), (Self.status(401, kind: "legacy_auth"), "LLMError.notLoggedIn(grok)"),
            (Self.updates(code: -32000, data: #""x""#, kind: "auth"), "LLMError.notLoggedIn(grok)"),
            (Self.updates(code: -32603, data: #""x""#, kind: "auth"), "LLMError.notLoggedIn(grok)"),
            // 登入還在，只是剛睡醒之類的換不到憑證：不叫人重新登入
            (Self.status(401, kind: "auth_transient"), nil),
            (Self.status(404), "LLMError.notConfigured"),
            (Self.status(403), nil), (Self.status(400), nil), (Self.status(500), nil),
            (Self.updates(code: -32603, data: "null", kind: "server"), nil),
        ]
        let result = SubprocessResult(status: 1, reason: .exit, stdout: Data(), stderr: "")
        for (updates, reason) in cases {
            let turn = GrokCLI.turn(updates: updates)
            XCTAssertNotNil(turn, updates)
            let failure = GrokCLI.failure(result, answer: GrokCLI.Answer(message: "一句話"), turn: turn, model: "")
            XCTAssertEqual(failure.reason?.logSummary, reason, updates)
            XCTAssertTrue(failure.coded)
            XCTAssertTrue(failure.answered)
        }
        XCTAssertEqual(GrokCLI.turn(updates: Self.status(404))?.message, "API error (status 404): x")
        XCTAssertEqual(GrokCLI.turn(updates: cases[0].0)?.message, "API error (status 429 Too Many Requests): x")
        // 成功的一輪、不是 JSON 的行、沒有紀錄
        XCTAssertNil(GrokCLI.turn(updates: #"{"params":{"update":{"sessionUpdate":"turn_completed","stop_reason":"end_turn"}}}"#))
        XCTAssertNil(GrokCLI.turn(updates: "x\n"))
        XCTAssertNil(GrokCLI.turn(URL(fileURLWithPath: "/不存在")))
    }

    func testHello() {
        XCTAssertEqual(GrokStatus.parse(Self.hello(#""cached_token""#)),
                       GrokStatus(signedIn: true, models: [.init(id: "grok-4.6", name: "Grok 4.6"), .init(id: "grok-4.5", name: "grok-4.5")]))
        XCTAssertEqual(GrokStatus.parse(Self.hello("null"))?.signedIn, false)
        // 別的通知、錯誤、沒有這個欄位的版本：看不出來
        XCTAssertNil(GrokStatus.parse(#"{"jsonrpc":"2.0","method":"_x.ai/models","params":{}}"#))
        XCTAssertNil(GrokStatus.parse(#"{"jsonrpc":"2.0","id":1,"error":{"code":-32601,"message":"x"}}"#))
        XCTAssertNil(GrokStatus.parse(#"{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"_meta":{"grokShell":true}}}"#))
        XCTAssertNil(GrokStatus.parse("Error: x"))
    }

    // MARK: 走一遍

    /// 提示詞在檔案、工作目錄是空的、用完整個刪掉；使用者在等時才加 --effort
    func testRun() async throws {
        try write("out.1", Self.ok)
        let output = try await ask("grok-4.5")
        XCTAssertEqual(output, #"{"title":"週會"}"#)
        // 格式也寫在提示詞裡
        XCTAssertEqual(read("system.1"), "S\n\nRespond with only a JSON object that matches this JSON schema, with no other text:\n" + LLMClient.OutputFormat.meetingNotes.schema)
        XCTAssertEqual(read("prompt.1"), "逐字稿")
        XCTAssertEqual(read("workspace.1"), "")
        XCTAssertEqual(read("manifest.1"), #"{"version":"none","checksums":{}}"#)
        // 使用者在 Claude Code 打開的外掛、~/.agents 都不帶：外掛的 hook 會執行
        XCTAssertEqual(read("config.1"), "[claude_compat]\nimported = true\n\n[skills]\nignore = [\"~/.agents\"]")
        let arguments = read("args.1").split(separator: "\n").map(String.init)
        XCTAssertFalse(arguments.contains { $0.contains("逐字稿") })
        XCTAssertEqual(arguments.suffix(2), ["-m", "grok-4.5"])
        let home = read("home.1")
        XCTAssertTrue(home.hasPrefix(Paths.tmpDir.path), home)
        XCTAssertFalse(FileManager.default.fileExists(atPath: (home as NSString).deletingLastPathComponent))
        try write("out.2", Self.ok)
        _ = try await LLMUse.$current.withValue(LLMUse(purpose: "ask")) { try await ask() }
        XCTAssertEqual(read("args.2").split(separator: "\n").suffix(2).map(String.init), ["--effort", "low"])
    }

    /// 伺服器不收格式的限制（400、422）：不帶限制馬上再送一次，不等；又失敗才照一般的失敗再試
    func testFormatRejectedByTheServer() async throws {
        CLIRun.retryDelays = (30, 30)   // 等到就會逾時
        for (index, status) in [400, 422].enumerated() {
            let first = index * 2 + 1
            try write("updates.\(first)", Self.status(status))
            try write("out.\(first)", Self.stopped)
            try write("code.\(first)", "1")
            try write("out.\(first + 1)", Self.written)
            let output = try await ask("grok-4.5")
            XCTAssertEqual(output, #"{"title":"週會"}"#)
            XCTAssertEqual(runs, first + 1)
            XCTAssertTrue(read("args.\(first)").contains("--json-schema"))
            XCTAssertFalse(read("args.\(first + 1)").contains("--json-schema"))
            XCTAssertEqual(read("system.\(first + 1)"), read("system.\(first)"))
        }
        CLIRun.retryDelays = (0, 0)
        for n in 5...8 { try write("updates.\(n)", Self.status(400)); try write("out.\(n)", Self.stopped); try write("code.\(n)", "1") }
        let error = await failure()
        XCTAssertEqual(error?.logSummary, "LLMError.failed.cliError")
        XCTAssertEqual(runs, 8)
    }

    /// 額度用完、要重新登入、模型不能用：第一次就說，不再試
    func testKnownReasonsAreNotRetried() async throws {
        let cases = [(Self.status(429), "LLMError.limited", "Grok 的用量額度用完了，"), (Self.status(401, kind: "auth"), "LLMError.notLoggedIn(grok)", "Grok 還沒登入或登入已過期，"),
                     (Self.status(404), "LLMError.notConfigured", "Grok 預設的模型現在不能用。")]
        for (index, item) in cases.enumerated() {
            try write("updates.\(index + 1)", item.0)
            try write("out.\(index + 1)", Self.stopped)
            try write("code.\(index + 1)", "1")
            let error = await failure()
            XCTAssertEqual(error?.logSummary, item.1)
            XCTAssertTrue(error?.localizedDescription.hasPrefix(item.2) == true, error?.localizedDescription ?? "")
            XCTAssertEqual(runs, index + 1)
        }
        XCTAssertEqual(read("hellos"), "")   // 有代號就不用再問
    }

    /// 2.x：402、404 一樣第一次就說；400 馬上不帶限制再送；401 分不出是不是暫時的，再試一次還是 401 才說要重新登入
    func testUnified() async throws {
        let cases = [(402, "LLMError.limited", 1), (404, "LLMError.notConfigured", 2)]
        for (status, reason, run) in cases {
            try write("out.\(run)", Self.unified(status)); try write("code.\(run)", "1")
            let error = await failure()
            XCTAssertEqual(error?.logSummary, reason)
            XCTAssertEqual(runs, run)
        }
        try write("out.3", Self.unified(400)); try write("code.3", "1")
        try write("out.4", Self.written)
        var output = try await ask()
        XCTAssertEqual(output, #"{"title":"週會"}"#)
        XCTAssertFalse(read("args.4").contains("--json-schema"))
        try write("out.5", Self.unified(401)); try write("code.5", "1")
        try write("out.6", Self.ok)
        output = try await ask()
        XCTAssertEqual(output, #"{"title":"週會"}"#)
        for n in 7...8 { try write("out.\(n)", Self.unified(401)); try write("code.\(n)", "1") }
        let signedOut = await failure()
        XCTAssertEqual(signedOut?.logSummary, "LLMError.notLoggedIn(grok)")
        XCTAssertEqual(runs, 8)
        XCTAssertEqual(read("hellos"), "")
    }

    /// 伺服器忙、剛睡醒換不到憑證、內容不符合 schema：自動再試一次，又失敗才說，附 grok 的訊息
    func testOtherFailuresAreRetriedOnce() async throws {
        try write("updates.1", Self.status(401, kind: "auth_transient"))
        try write("out.1", Self.stopped)
        try write("code.1", "1")
        try write("out.2", Self.ok)
        let output = try await ask()
        XCTAssertEqual(output, #"{"title":"週會"}"#)
        try write("out.3", Self.mismatch)
        try write("updates.4", Self.status(500))
        try write("out.4", Self.stopped)
        try write("code.4", "1")
        let error = await failure()
        XCTAssertEqual(error?.logSummary, "LLMError.failed.cliError")
        XCTAssertEqual(error?.localizedDescription, "Grok 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。\nGrok 的訊息：API error (status 500): x")
        XCTAssertEqual(runs, 4)
        XCTAssertEqual(read("hellos"), "")
    }

    /// 對話沒開始就停了：問它登入了沒有、模型在不在清單裡
    func testAsksWhyItNeverStarted() async throws {
        for n in 1...5 { try write("out.\(n)", Self.stopped); try write("code.\(n)", "1") }
        try write("hello.out", Self.hello("null"))
        let signedOut = await failure()
        XCTAssertEqual(signedOut?.logSummary, "LLMError.notLoggedIn(grok)")
        XCTAssertEqual(runs, 1)
        // 模型不在清單裡只是旁證：先再試一次
        try write("hello.out", Self.hello(#""cached_token""#))
        let model = await failure("grok-1")
        XCTAssertEqual(model?.logSummary, "LLMError.notConfigured")
        XCTAssertEqual(model?.localizedDescription, "Grok 現在不能用模型 grok-1。請到設定 → 整理工具換一個模型，或留空用預設。\nGrok 的訊息：Couldn't set model 'x'")
        XCTAssertEqual(runs, 3)
        // 連不到登入的網站：看不出是不是沒登入
        try write("hello.out", Self.hello("null"))
        SignInServer.reachable = false
        let unknown = await failure()
        XCTAssertEqual(unknown?.logSummary, "LLMError.failed.cliExit1")
        XCTAssertEqual(runs, 5)
    }

    /// 登入狀態、設定頁的模型清單；沒登入時清單是空的（它會列內建的那幾個）
    func testStatusAndModels() async throws {
        let before = try FileManager.default.contentsOfDirectory(atPath: Paths.tmpDir.path)
        // 一直不回答：等到時間到
        GrokStatus.patience = 0.5
        var status = await CLILogin.status(.grok)
        GrokStatus.patience = 15
        XCTAssertNil(status)
        try write("hello.out", Self.hello(#""cached_token""#))
        status = await CLILogin.status(.grok)
        XCTAssertEqual(status, .init(loggedIn: true, detail: ""))
        var choices = await LLMClient.listModelChoices(.grok)
        XCTAssertEqual(choices, [.init(id: "grok-4.6", name: "Grok 4.6"), .init(id: "grok-4.5", name: "grok-4.5")])
        try write("hello.out", Self.hello("null"))
        status = await CLILogin.status(.grok)
        XCTAssertEqual(status, .init(loggedIn: false, detail: ""))
        choices = await LLMClient.listModelChoices(.grok)
        XCTAssertEqual(choices, [])
        SignInServer.reachable = false
        status = await CLILogin.status(.grok)
        XCTAssertNil(status)
        // 問完的暫存資料夾都刪了
        XCTAssertEqual(Set(try FileManager.default.contentsOfDirectory(atPath: Paths.tmpDir.path)), Set(before))
    }
}
