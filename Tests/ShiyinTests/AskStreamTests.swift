import XCTest
@testable import Shiyin

/// 提問邊產生邊顯示（design §136）：讀到一半的 JSON、一半的回答、追問帶建議（跟 Windows 共用 shared/fixtures/ask-stream.json）、
/// claude stream-json 的一行、節流、拷貝的純文字、存取一題
final class AskStreamTests: ShiyinTestCase {
    private func fixture() throws -> [String: Any] {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("shared/fixtures/ask-stream.json")
        return try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
    }

    /// 讀到一半的回答（design §136.3）：照共用的例子比
    func testPartialAnswersMatchFixture() throws {
        let cases = try XCTUnwrap(try fixture()["partialAnswers"] as? [[String: Any]])
        for item in cases {
            let name = item["name"] as? String ?? ""
            let ids = (item["meetingIds"] as? [Int]).map { Set($0.map(Int64.init)) }
            let got = AskPrompt.partialAnswer(item["input"] as? String ?? "", meetingIds: ids)
            guard let want = item["expected"] as? [String: Any] else {
                XCTAssertNil(got, name)
                continue
            }
            let answer = try XCTUnwrap(got, name)
            XCTAssertEqual(answer.answer, want["answer"] as? String, name)
            XCTAssertEqual(answer.found, want["found"] as? Bool, name)
            let points = want["points"] as? [[String: Any]] ?? []
            XCTAssertEqual(answer.points?.map(\.text), points.map { $0["text"] as? String ?? "" }, name)
            XCTAssertEqual(answer.points?.map(\.sources), points.map { $0["sources"] as? [Int] ?? [] }, name)
            XCTAssertEqual(answer.suggestions, want["suggestions"] as? [String], name)
            let citations = want["citations"] as? [[String: Any]] ?? []
            XCTAssertEqual(answer.citations.map(\.time), citations.map { $0["time"] as? String ?? "" }, name)
            XCTAssertEqual(answer.citations.map(\.quote), citations.map { $0["quote"] as? String ?? "" }, name)
            XCTAssertEqual(answer.citations.map(\.meetingId), citations.map { ($0["meetingId"] as? Int).map(Int64.init) }, name)
        }
    }

    /// 追問帶進提示詞的上一個回答（R162.3）：建議也帶，三種語言的開頭
    func testHistoryTextMatchesFixture() throws {
        let cases = try XCTUnwrap(try fixture()["historyText"] as? [[String: Any]])
        for item in cases {
            let name = item["name"] as? String ?? ""
            let data = try JSONSerialization.data(withJSONObject: item["answer"] ?? [:])
            let answer = try JSONDecoder().decode(AskPrompt.Answer.self, from: data)
            let language = MeetingLanguage(rawValue: item["language"] as? String ?? "zh") ?? .zh
            XCTAssertEqual(AskPrompt.historyText(answer, language: language), item["expected"] as? String, name)
        }
    }

    /// 一半的 JSON 本身：沒結束的物件標 __partial、結尾還在寫的數字和字面值不算、陣列裡結束的物件沒有 __partial
    func testPartialJSON() throws {
        let object = try XCTUnwrap(PartialJSON.parse(#"{"a": [1, 2, {"b": "x"}, {"c": "y"#) as? [String: Any])
        let list = try XCTUnwrap(object["a"] as? [Any])
        XCTAssertEqual(list.count, 4)
        XCTAssertEqual(list[0] as? Int, 1)
        XCTAssertNil((list[2] as? [String: Any])?[PartialJSON.partialKey])
        XCTAssertEqual((list[3] as? [String: Any])?[PartialJSON.partialKey] as? Bool, true)
        XCTAssertEqual((list[3] as? [String: Any])?["c"] as? String, "y")
        XCTAssertEqual(object[PartialJSON.partialKey] as? Bool, true)
        // 數字寫到一半（可能是 12 還是 123）不算
        let numbers = try XCTUnwrap(PartialJSON.parse(#"{"n": [1, 12"#) as? [String: Any])
        XCTAssertEqual((numbers["n"] as? [Any])?.compactMap { $0 as? Int }, [1])
        // 完整的 JSON 沒有 __partial
        let full = try XCTUnwrap(PartialJSON.parse(#"{"ok": true, "n": null, "x": 1.5}"#) as? [String: Any])
        XCTAssertNil(full[PartialJSON.partialKey])
        XCTAssertEqual(full["ok"] as? Bool, true)
        XCTAssertEqual(full["x"] as? Double, 1.5)
        // 代理對（emoji）寫完才放
        XCTAssertEqual((PartialJSON.parse(#"{"e": "😀"#) as? [String: Any])?["e"] as? String, "😀")
        XCTAssertEqual((PartialJSON.parse(#"{"e": "a\ud83d"#) as? [String: Any])?["e"] as? String, "a")
        XCTAssertNil(PartialJSON.parse("還沒有大括號"))
    }

    /// claude 的 stream-json（2026-12-15 claude 2.1.311 實測的樣子）：工具開始清空、input_json_delta 接上去，其他的行不管
    func testClaudePartialDelta() {
        XCTAssertEqual(ClaudeCLI.partialDelta(#"{"type":"stream_event","event":{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"t","name":"StructuredOutput","input":{}}}}"#), .reset)
        XCTAssertEqual(ClaudeCLI.partialDelta(#"{"type":"stream_event","event":{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"answer\": \"陽光"}}}"#),
                       .text(#"{"answer": "陽光"#))
        XCTAssertNil(ClaudeCLI.partialDelta(#"{"type":"stream_event","event":{"type":"content_block_start","content_block":{"type":"thinking","thinking":""}}}"#))
        XCTAssertNil(ClaudeCLI.partialDelta(#"{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"thinking_delta","thinking":""}}}"#))
        XCTAssertNil(ClaudeCLI.partialDelta(#"{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"input_json_delta","partial_json":""}}}"#))
        XCTAssertNil(ClaudeCLI.partialDelta(#"{"type":"result","subtype":"success","structured_output":{}}"#))
        XCTAssertNil(ClaudeCLI.partialDelta("not json"))
    }

    /// 使用者在等的請求（design §136.2）：提問、測試整理工具是；背景的整理不是。只有這裡決定，呼叫的地方不寫整理工具的參數
    func testUserWaiting() {
        XCTAssertTrue(LLMUse(meeting: 1, purpose: "ask").userWaiting)
        XCTAssertTrue(LLMUse(meeting: nil, purpose: "test").userWaiting)
        for purpose in ["summarize", "draft", "revise", "review", "people", "correct", "names", "cleanup"] {
            XCTAssertFalse(LLMUse(meeting: 1, purpose: purpose).userWaiting, purpose)
        }
    }

    /// Claude Code 怎麼加快：使用者在等時加 --effort low（跟模型無關，模型照設定）；錯誤提到 effort 時拿掉再試一次
    func testClaudeEffort() {
        let waiting = ClaudeCLI.arguments(system: "s", schema: "{}", model: "", streamInput: false, partial: true, effort: ClaudeCLI.waitingEffort)
        XCTAssertEqual(Array(waiting.suffix(2)), ["--effort", "low"])
        XCTAssertTrue(waiting.contains("--include-partial-messages"))
        let background = ClaudeCLI.arguments(system: "s", schema: "{}", model: "opus", streamInput: false, partial: false, effort: nil)
        XCTAssertFalse(background.contains("--effort"))
        XCTAssertEqual(Array(background.suffix(2)), ["--model", "opus"])
        XCTAssertTrue(ClaudeCLI.mentionsEffort(.failed("error: unknown option '--effort'", cause: .cliExit1)))
        XCTAssertFalse(ClaudeCLI.mentionsEffort(.failed("error: unknown option '--json-schema'", cause: .cliExit1)))
        XCTAssertFalse(ClaudeCLI.mentionsEffort(.notLoggedIn("claude")))
        // 值不支援的警告在錯誤的尾巴、其實是別的原因失敗：不重跑
        XCTAssertFalse(ClaudeCLI.mentionsEffort(.failed("Unknown --effort value \"low\" for this model, using the default effort\nAPI Error: Connection error", cause: .cliExit1)))
    }

    /// 節流（design §136.1）：短時間內很多次只交出少數幾次，最後一次一定是最新的；close 之後不再交出去
    /// 等送完才檢查、次數上限照實際花的時間算（CI 的機器慢，固定等 0.6 秒時還沒送完，2026-12-15）
    @MainActor func testThrottleDeliversLatest() async throws {
        var received: [String] = []
        let throttle = LLMStreamThrottle { received.append($0) }
        let sent = expectation(description: "送完")
        let start = Date()
        DispatchQueue.global().async {
            for i in 1...50 { throttle.update("v\(i)"); usleep(2_000) }
            sent.fulfill()
        }
        await fulfillment(of: [sent], timeout: 30)
        let elapsed = Date().timeIntervalSince(start)
        try await Task.sleep(for: .seconds(LLMStreamThrottle.interval * 3))
        XCTAssertEqual(received.last, "v50")
        XCTAssertLessThanOrEqual(received.count, Int(elapsed / LLMStreamThrottle.interval) + 2)
        XCTAssertLessThan(received.count, 50)
        throttle.close()
        throttle.update("after")
        try await Task.sleep(for: .seconds(0.3))
        XCTAssertEqual(received.last, "v50")
    }

    /// 跨會議、範圍是「目前的資料夾」的回答記下資料夾（重新回答用原本的）：寫進 JSON、讀得回來，舊的存檔沒有是 nil
    func testAnswerKeepsFolder() throws {
        var answer = AskPrompt.Answer(answer: "好", found: true, citations: [])
        answer.folder = 7
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        let json = String(decoding: try encoder.encode(answer), as: UTF8.self)
        XCTAssertTrue(json.contains("\"folder\":7"))
        XCTAssertEqual(try JSONDecoder().decode(AskPrompt.Answer.self, from: Data(json.utf8)).folder, 7)
        XCTAssertNil(try JSONDecoder().decode(AskPrompt.Answer.self, from: Data(#"{"answer":"好","found":true,"citations":[]}"#.utf8)).folder)
    }

    /// 拷貝回答的純文字（R161.5）：結論、重點（接序號）、AI 的建議、來源（跨會議每組一行標題和日期），Markdown 的粗體拿掉
    func testPlainText() {
        let answer = AskPrompt.Answer(answer: "**小王**負責。", points: [.init(text: "範本", sources: [1]), .init(text: "週三", sources: [])],
                                      suggestions: ["可以先問小王"], found: true,
                                      citations: [.init(meetingId: 7, time: "00:05", quote: "我來寫"), .init(meetingId: 8, time: "1:02:03", quote: "週三")])
        let content = AnswerContent(answer, meetingTitle: { $0 == 7 ? "週會" : "月會" }, meetingDate: { $0 == 7 ? "2026-12-01" : "" })
        XCTAssertEqual(content.plainText, """
        小王負責。

        重點
        • 範本 ①
        • 週三

        AI 的建議
        • 可以先問小王

        來源
        週會（2026-12-01）
        ① 00:05 我來寫
        月會
        ② 1:02:03 週三
        """)
        // 沒有的段落不寫
        XCTAssertEqual(AnswerContent(AskPrompt.Answer(answer: "沒提到", found: false, citations: []), meetingTitle: nil).plainText, "沒提到")
    }

    /// 停止過的存 stopped: true、建議跟著存；舊的存檔讀回來沒有這兩個（nil）
    func testStoppedAndSuggestionsRoundTrip() throws {
        var answer = AskPrompt.Answer(answer: "到一半", suggestions: ["建議"], found: true, citations: [])
        answer.stopped = true
        let decoded = try JSONDecoder().decode(AskPrompt.Answer.self, from: JSONEncoder().encode(answer))
        XCTAssertEqual(decoded.stopped, true)
        XCTAssertEqual(decoded.suggestions, ["建議"])
        let old = try JSONDecoder().decode(AskPrompt.Answer.self, from: Data(#"{"answer":"舊的","found":true,"citations":[],"stopped":false}"#.utf8))
        XCTAssertNil(old.stopped)
        XCTAssertNil(old.suggestions)
    }

    /// 重新回答換掉同一題（位置不變）、刪除一題
    func testReplaceAndDeleteQuestion() throws {
        let db = try makeDatabase()
        let meeting = try insertMeeting(db)
        for q in ["第一題", "第二題", "第三題"] {
            try db.saveQuestion(QuestionRecord(meetingId: meeting, question: q, answer: #"{"answer":"舊","found":true,"citations":[]}"#, provider: "claude"))
        }
        var list = try db.questions(meetingId: meeting)
        let second = try XCTUnwrap(list[1].id)
        try db.replaceQuestion(id: second, with: QuestionRecord(meetingId: meeting, scope: "", question: "第二題",
                                                                 answer: #"{"answer":"新","found":true,"citations":[]}"#, provider: "anthropic"))
        list = try db.questions(meetingId: meeting)
        XCTAssertEqual(list.map(\.question), ["第一題", "第二題", "第三題"])
        XCTAssertEqual(list[1].decoded?.answer, "新")
        XCTAssertEqual(list[1].provider, "anthropic")
        XCTAssertEqual(try db.question(id: second)?.id, second)
        try db.deleteQuestion(id: second)
        XCTAssertEqual(try db.questions(meetingId: meeting).map(\.question), ["第一題", "第三題"])
        // 回答中那一題被刪掉了：新加一題，回答不會不見
        try db.replaceQuestion(id: second, with: QuestionRecord(meetingId: meeting, question: "第二題", answer: #"{"answer":"新","found":true,"citations":[]}"#, provider: "claude"))
        XCTAssertEqual(try db.questions(meetingId: meeting).map(\.question), ["第一題", "第三題", "第二題"])
    }

    /// 錄音中的常用問題（R162.4）：四個，名字和送出的問題都不是空的
    func testQuickQuestions() {
        XCTAssertEqual(LiveAsk.quickQuestions.count, 4)
        XCTAssertTrue(LiveAsk.quickQuestions.allSatisfy { !$0.label.isEmpty && $0.question.count > $0.label.count })
    }
}
