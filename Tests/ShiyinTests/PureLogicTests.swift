import XCTest
@testable import Shiyin

/// 不碰資料庫、不讀設定的規則（tasks AR1）。Windows 有同樣的測試或標準答案；這裡讓 Mac 改壞時自己就看得到
final class PureLogicTests: XCTestCase {
    private var taipei: Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "Asia/Taipei")!
        return calendar
    }

    private func date(_ y: Int, _ m: Int, _ d: Int, _ h: Int = 12, _ min: Int = 0, _ s: Int = 0) -> Date {
        taipei.date(from: DateComponents(year: y, month: m, day: d, hour: h, minute: min, second: s))!
    }

    // MARK: 紀錄的一條現在在哪（design §74）

    func testLocateFindsTheSameItemAfterItMoved() {
        let items = { (texts: [String]) in texts.map { MeetingNotes.Item(text: $0) } }
        var notes = MeetingNotes(summary: items(["甲", "乙", "丙", "丁"]))
        notes.topics = [.init(title: "一", start: "", points: items(["甲", "子"])), .init(title: "二", start: "", points: items(["丑", "子"]))]
        XCTAssertEqual(notes.locate(.summary(2), text: "丙"), .summary(2))
        // 前面刪了一條：跟著往前；不會跑到別段同樣的字
        notes.remove(at: .summary(0))
        XCTAssertEqual(notes.locate(.summary(2), text: "丙"), .summary(1))
        XCTAssertNil(notes.locate(.summary(0), text: "甲"))
        // 同樣的字有兩條：先看同一個議題，再看最近的議題
        XCTAssertEqual(notes.locate(.topicPoint(1, 0), text: "子"), .topicPoint(1, 1))
        XCTAssertEqual(notes.locate(.topicPoint(0, 0), text: "子"), .topicPoint(0, 1))
        XCTAssertEqual(notes.locate(.topicPoint(5, 0), text: "甲"), .topicPoint(0, 0))
        XCTAssertNil(notes.locate(.decisions(0), text: "乙"))
    }

    /// 改說話者的名字、「一起改…」整份換字：條數和時間點都一樣時同一個位置就是它；重新整理過（條數不同）、沒有時間點的不認
    func testFollowKeepsTheItemWhenEveryLineIsReworded() {
        func notes(_ name: String, _ times: [String] = ["00:01", "00:05"]) -> MeetingNotes {
            var notes = MeetingNotes(summary: times.map { .init(text: "\(name)說 \($0)", time: $0) })
            notes.topics = [.init(title: "一", start: "", points: [.init(text: "\(name)負責估價", time: "00:09"), .init(text: "\(name)沒有時間")])]
            return notes
        }
        let old = notes("說話者 2"), renamed = notes("陳家豪")
        let moved = renamed.follow(.summary(1), text: "說話者 2說 00:05", from: old)
        XCTAssertEqual(moved?.ref, .summary(1))
        XCTAssertEqual(moved?.text, "陳家豪說 00:05")
        XCTAssertEqual(renamed.follow(.topicPoint(0, 0), text: "說話者 2負責估價", from: old)?.text, "陳家豪負責估價")
        XCTAssertNil(renamed.follow(.topicPoint(0, 1), text: "說話者 2沒有時間", from: old))
        XCTAssertNil(notes("陳家豪", ["00:01"]).follow(.summary(0), text: "說話者 2說 00:01", from: old))
        XCTAssertNil(notes("陳家豪", ["00:01", "00:07"]).follow(.summary(0), text: "說話者 2說 00:01", from: old))
    }

    /// 文字一樣的有好幾條（兩個人都要「準備簡報」）：前面刪了一條、復原、改了名字之後還是原本那個人的，不會接到別人的那一條
    func testFollowTellsIdenticalItemsApart() {
        func tasks(_ items: (owner: String, task: String)...) -> MeetingNotes {
            MeetingNotes(actionItems: items.map { .init(owner: $0.owner, task: $0.task, due: "", time: "00:20") })
        }
        let old = tasks(("王小明", "訂會議室"), ("王小明", "準備簡報"), ("李小美", "準備簡報"))
        let shorter = tasks(("王小明", "準備簡報"), ("李小美", "準備簡報"))
        XCTAssertEqual(shorter.follow(.actionItems(1), text: "準備簡報", from: old)?.ref, .actionItems(0))
        XCTAssertEqual(shorter.follow(.actionItems(2), text: "準備簡報", from: old)?.ref, .actionItems(1))
        XCTAssertEqual(old.follow(.actionItems(0), text: "準備簡報", from: shorter)?.ref, .actionItems(1))
        XCTAssertEqual(old.follow(.actionItems(1), text: "準備簡報", from: shorter)?.ref, .actionItems(2))
        // 王小明的那一條不在了：不是李小美的那一條
        let gone = tasks(("王小明", "訂會議室"), ("李小美", "準備簡報"))
        XCTAssertNil(gone.follow(.actionItems(1), text: "準備簡報", from: old))
        XCTAssertEqual(gone.follow(.actionItems(2), text: "準備簡報", from: old)?.ref, .actionItems(1))
        // 前面刪了一條，王小明又改了名字
        let renamed = tasks(("王大明", "準備簡報"), ("李小美", "準備簡報"))
        XCTAssertEqual(renamed.follow(.actionItems(1), text: "準備簡報", from: old)?.ref, .actionItems(0))
        XCTAssertEqual(renamed.follow(.actionItems(2), text: "準備簡報", from: old)?.ref, .actionItems(1))
    }

    // MARK: 定時停止（design §84）

    func testStopTimerReadsTheWaysPeopleTypeATime() {
        for (text, hour, minute) in [("15:30", 15, 30), ("15：30", 15, 30), ("１５３０", 15, 30), ("930", 9, 30), (" 9:05 ", 9, 5), ("15", 15, 0), ("0", 0, 0)] {
            let time = StopTimer.parse(text)
            XCTAssertEqual(time?.hour, hour, text)
            XCTAssertEqual(time?.minute, minute, text)
        }
        for text in ["", ":", "24:00", "12:60", "15:3:0", "12345", "三點", "-1", "9:", "1 5"] {
            XCTAssertNil(StopTimer.parse(text), text)
        }
    }

    func testStopTimerPicksTheNextTimeAndCountsUp() {
        let now = date(2026, 12, 22, 15, 30, 20)
        XCTAssertEqual(StopTimer.next(hour: 15, minute: 31, after: now, calendar: taipei), date(2026, 12, 22, 15, 31))
        XCTAssertEqual(StopTimer.next(hour: 15, minute: 30, after: now, calendar: taipei), date(2026, 12, 23, 15, 30), "這一分已經過了：明天")
        XCTAssertEqual(StopTimer.clock(date(2026, 12, 22, 9, 5), calendar: taipei), "09:05")
        XCTAssertEqual(StopTimer.secondsLeft(now.addingTimeInterval(4.2), now: now), 5)
        XCTAssertEqual(StopTimer.secondsLeft(now.addingTimeInterval(-3), now: now), 0)
        XCTAssertEqual(StopTimer.defaultTime(now: date(2026, 12, 22, 22, 57), calendar: taipei), "00:00", "進位過了午夜")
        XCTAssertEqual(StopTimer.defaultTime(now: date(2026, 12, 22, 14, 31), calendar: taipei), "15:35")
    }

    // MARK: 編輯會議的時間軸（design §81.1）

    func testEditPlanMapsTimesAcrossDeletedParts() throws {
        // 0～100 刪掉 20～30、25～40（重疊）：留 0～20、40～100
        let plan = EditPlan(pieces: EditPlan.keeping(7, start: 0, end: 100, deleted: [25...40, 20...30]))
        XCTAssertEqual(plan.pieces.map { [$0.start, $0.end] }, [[0, 20], [40, 100]])
        XCTAssertEqual(plan.duration, 80)
        XCTAssertFalse(plan.keepsWhole(7))
        XCTAssertEqual(plan.map(7, 50), 30)
        XCTAssertNil(plan.map(7, 30))
        XCTAssertNil(plan.map(8, 10), "別場的時間")
        XCTAssertEqual(plan.snap(7, 30), 20, "刪掉的對到下一段的開始")
        XCTAssertEqual(plan.snap(7, 200), 80, "後面沒有了：最後一段的結束")
        XCTAssertEqual(plan.source(at: 30)?.time, 50)
        // 一句話看中點：中點在刪掉的那段就不留，在保留的那段夾進去
        XCTAssertNil(plan.mapSentence(7, start: 18, end: 30))
        let kept = try XCTUnwrap(plan.mapSentence(7, start: 38, end: 50))
        XCTAssertEqual([kept.start, kept.end], [20, 30])
        XCTAssertEqual(plan.remapUserNotes("[00:50] 重點\n沒有時間\n[00:30] 刪掉的", meetingId: 7), "[00:30] 重點\n沒有時間\n[00:20] 刪掉的")
    }

    func testEditPlanSplitKeepsEverySecond() throws {
        let plan = EditPlan(pieces: [.init(meetingId: 1, start: 0, end: 20), .init(meetingId: 2, start: 5, end: 65)])
        let (head, tail) = try XCTUnwrap(plan.split(at: 50))
        XCTAssertEqual(head.duration + tail.duration, plan.duration)
        XCTAssertEqual(tail.pieces, [.init(meetingId: 2, start: 35, end: 65)])
        XCTAssertNil(plan.split(at: 0))
        XCTAssertNil(plan.split(at: 80))
        // 剛好切在接縫：不留長度是 0 的片段
        let (first, second) = try XCTUnwrap(plan.split(at: 20))
        XCTAssertEqual([first.pieces.count, second.pieces.count], [1, 1])
    }

    // MARK: 檔名裡的日期（design §14）

    func testMeetingDateComesFromTheFileName() {
        // 檔名的日期照這台電腦的時區
        let local = Calendar(identifier: .gregorian)
        let today = local.date(from: DateComponents(year: 2026, month: 3, day: 10, hour: 12))!, modified = local.date(from: DateComponents(year: 2026, month: 1, day: 5, hour: 12))!
        for (name, expected) in [("2026-02-27 週會.m4a", "2026-02-27"), ("REC_20260227_103000.wav", "2026-02-27"), ("2026.2.7.mp3", "2026-02-07"),
                                 ("8_27 例會.m4a", "2025-08-27"), ("3-10.m4a", "2026-03-10"), ("0227.m4a", "2026-02-27"),
                                 ("2026-02-30.m4a", "2026-01-05"), ("週會.m4a", "2026-01-05")] {
            XCTAssertEqual(Importer.inferDate(filename: name, modified: modified, today: today), expected, name)
        }
    }

    // MARK: 長錄音切段（design §21.16）

    func testLongRecordingsAreCutWhereItIsQuiet() {
        let rate = Int(AudioDecoder.sampleRate)
        // 10 分鐘、每段 4 分鐘；第 4 分 5 秒附近有一秒安靜
        var samples = [Float](repeating: 0.2, count: 600 * rate)
        for i in 244 * rate..<246 * rate { samples[i] = 0 }
        let chunks = WhisperEngine.chunks(samples, seconds: 240)
        XCTAssertEqual(chunks.first?.lowerBound, 0)
        XCTAssertEqual(chunks.last?.upperBound, samples.count)
        for (a, b) in zip(chunks, chunks.dropFirst()) { XCTAssertEqual(a.upperBound, b.lowerBound, "不重疊、不漏") }
        XCTAssertTrue((244 * rate...246 * rate).contains(chunks[0].upperBound), "切在安靜的地方")
        XCTAssertGreaterThanOrEqual(chunks.last!.count, 120 * rate, "最後一段不短於 2 分鐘")
        XCTAssertEqual(WhisperEngine.chunks(samples, seconds: 0), [0..<samples.count])
        XCTAssertEqual(WhisperEngine.chunks([], seconds: 240), [0..<0])
    }

    // MARK: 詞彙的順序（design §98.1、§100.2）

    func testGlossaryPutsTermsOfThisMeetingFirst() {
        let context = GlossaryContext(meeting: "跟 acme 談 API 上線", folder: ["甲專案 甲專案", "甲專案、乙專案"], recent: ["丙專案"])
        let ranked = GlossaryOrder.rank(["丁專案", "丙專案", "乙專案", "甲專案", "Acme", "王小明", "AP"], context, groups: [[], [], [], [], [1], [1], []])
        XCTAssertEqual(ranked.terms, ["Acme", "王小明", "甲專案", "乙專案", "丙專案", "丁專案", "AP"])
        XCTAssertEqual(ranked.related, 5, "「AP」只是 API 的一部分，不算出現過")
    }

    // MARK: 校正建議（D17）

    func testUnusableCorrectionsAreDropped() {
        let context = TranscriptCorrection.Context(language: .zh, title: "", participants: [], speakerNames: [], glossary: [],
                                                   segments: [("今天談拾音", nil), ("下週上限", nil)])
        func item(_ segment: Int, _ original: String, _ suggestion: String) -> CorrectionSuggestion {
            .init(segment: segment, original: original, suggestion: suggestion, reason: "")
        }
        let good = item(1, " 上限 ", "上線")
        let kept = TranscriptCorrection.validate([good, item(1, "上限", "上架"), item(0, "沒有這個字", "x"), item(5, "今天", "明天"), item(-1, "今天", "明天"),
                                                  item(0, "拾音", "拾音 "), item(0, "", "x")], context: context, range: 0..<2)
        XCTAssertEqual(kept, [item(1, "上限", "上線")])
        XCTAssertEqual(TranscriptCorrection.apply(kept[0], to: "下週上限"), "下週上線")
        XCTAssertEqual(TranscriptCorrection.revert(kept[0], in: "下週上線"), "下週上限")
        XCTAssertNil(TranscriptCorrection.apply(kept[0], to: "已經改過了"))
        XCTAssertTrue(TranscriptCorrection.validate([good], context: context, range: 0..<1).isEmpty, "不在這一批")
    }

    // MARK: 重新辨識說話者之後的名字（design §23.3、§24.2）

    func testNamesFollowTheSameVoiceAfterDiarizingAgain() {
        func segment(_ start: Double, _ end: Double, _ speaker: Int, manual: Bool = false) -> Segment {
            Segment(id: nil, meetingId: 1, seq: 0, start: start, end: end, text: "", lowConfidence: false, speaker: speaker, speakerManual: manual)
        }
        let old = [SpeakerName(meetingId: 1, idx: 1, name: "王小明", nameSource: "manual", personId: 9), SpeakerName(meetingId: 1, idx: 2, name: "說話者 2")]
        let segments = [segment(0, 60, 1), segment(60, 70, 1), segment(70, 100, 2), segment(100, 130, 2, manual: true)]
        // 原本的 1 分成新的 2（60 秒）和 3（10 秒）：名字跟著最多的那位，沒取過名字的不沿用
        let new: [Int?] = [2, 3, 1, 1]
        let names = JobRunner.inheritNames(old: old, segments: segments, newSpeakers: new)
        XCTAssertEqual(names.keys.sorted(), [2])
        XCTAssertEqual(names[2]?.name, "王小明")
        XCTAssertEqual(names[2]?.personId, 9)
        XCTAssertEqual(JobRunner.oldToNew(segments: segments, newSpeakers: new), [1: 2, 2: 1])
        // 新的那位混了好幾個人（不到六成）：不沿用
        XCTAssertTrue(JobRunner.inheritNames(old: old, segments: [segment(0, 50, 1), segment(50, 100, 2)], newSpeakers: [1, 1]).isEmpty)
    }

    // MARK: agy 的參數、輸出（design §95.1）

    /// agy 1.6.4 用 strict 時擋掉自己的 Finish：沒有 structured_output，response 是兩份 JSON 接在一起
    @MainActor func testAgyResponseWithTwoObjectsUsesTheFirst() throws {
        func object(_ response: String) throws -> [String: String]? {
            let line = try JSONSerialization.data(withJSONObject: ["event": "result", "result": ["status": "SUCCESS", "response": response]])
            return try AntigravityCLI.parse(line).output.map { try XCTUnwrap(JSONSerialization.jsonObject(with: $0) as? [String: String]) }
        }
        XCTAssertEqual(try object(#"{"a":"ok"}"# + "\n" + #"{"a":"{\"a\":\"ok\"}"}"# + "\n"), ["a": "ok"])
        XCTAssertEqual(try object(#"好的：{"a":"字串裡的 } 和 \" 不算"} 完成"#), ["a": "字串裡的 } 和 \" 不算"])
        XCTAssertEqual(try object(#"{不是 JSON} {"a":"b"}"#), ["a": "b"])
        XCTAssertNil(try object(#"{"list":[{"a":"b"}"#))   // 被截斷：不拿裡面的小物件
    }

    @MainActor func testAgyRunsInPrintModeWithAnEmptyPrompt() {
        // -p 後面一定要有值：少了空字串，agy 會把下一個參數當成提示詞
        let base = ["-p", "", "--input-format", "stream-json", "--output-format", "stream-json", "--json-schema", "/t/schema.json",
                    "--settings", "/t/settings.json", "--disable-slash-commands"]
        XCTAssertEqual(AntigravityCLI.arguments(schema: "/t/schema.json", settings: "/t/settings.json", model: ""), base)
        XCTAssertEqual(AntigravityCLI.arguments(schema: "/t/schema.json", settings: "/t/settings.json", model: "m"), base + ["--model", "m"])
    }

    @MainActor func testAgyResultIsReadFromTheLastResultLine() throws {
        func parse(_ lines: String...) -> AntigravityCLI.Parsed { AntigravityCLI.parse(Data(lines.joined(separator: "\n").utf8)) }
        let ok = parse(#"{"event":"step_update"}"#, "雜訊", #"{"event":"result","result":{"status":"SUCCESS","conversation_id":"c1","structured_output":{"a":1}}}"#)
        XCTAssertEqual(try JSONSerialization.jsonObject(with: XCTUnwrap(ok.output)) as? [String: Int], ["a": 1])
        XCTAssertEqual(ok.conversationID, "c1")
        XCTAssertNil(ok.error)
        // structured_output 是 null、字串：從 response 取，不能當掉
        for value in ["null", #""text""#, "1"] {
            let fallback = parse(#"{"event":"result","result":{"status":"SUCCESS","structured_output":\#(value),"response":"好的 {\"b\":2}"}}"#)
            XCTAssertEqual(try JSONSerialization.jsonObject(with: XCTUnwrap(fallback.output)) as? [String: Int], ["b": 2], value)
        }
        let empty = parse(#"{"event":"result","result":{"status":"SUCCESS","response":"沒有"}}"#)
        XCTAssertNil(empty.output)
        XCTAssertNotNil(empty.error)
        XCTAssertEqual(parse(#"{"event":"result","result":{"status":"ERROR","error":"quota"}}"#).error, "quota")
        XCTAssertEqual(parse(#"{"event":"result","result":{"status":"CANCELLED","error":""}}"#).error, "CANCELLED")
        XCTAssertNil(parse("").output)
    }

    // MARK: Claude Code、Codex 的模型清單（R179）

    func testClaudeModelChoicesComeFromTheInitializeResponse() {
        let output = #"{"type":"system","subtype":"hook_started"}"# + "\n"
            + #"{"type":"control_response","response":{"subtype":"success","request_id":"models","response":{"models":[{"value":"default","displayName":"Default"},{"value":"opus","displayName":"Opus 5.6"},{"value":"claude-opus-5-5","displayName":"Opus 5.5","overflow":true},{"value":"x"}]}}}"# + "\n"
        XCTAssertEqual(ClaudeCLI.choices(output), [LLMModelChoice(id: "opus", name: "Opus 5.6", recommended: true),
                                                   LLMModelChoice(id: "claude-opus-5-5", name: "Opus 5.5"),
                                                   LLMModelChoice(id: "x", name: "x", recommended: true)])
        // 沒標哪些較舊：不分建議
        XCTAssertEqual(ClaudeCLI.choices(#"{"type":"control_response","response":{"response":{"models":[{"value":"opus","displayName":"Opus"}]}}}"#),
                       [LLMModelChoice(id: "opus", name: "Opus")])
        XCTAssertTrue(ClaudeCLI.choices(#"{"type":"control_response","response":{"subtype":"error"}}"#).isEmpty)   // 舊版沒有清單
        XCTAssertTrue(ClaudeCLI.choices("").isEmpty)
    }

    func testCodexModelChoicesSkipHiddenModels() {
        let output = #"{"models":[{"slug":"gpt-b","display_name":"GPT-B","visibility":"list"},{"slug":"gpt-hidden","display_name":"H","visibility":"hide"},{"slug":"gpt-a","visibility":"list"}]}"#
        XCTAssertEqual(CodexCLI.choices(Data(output.utf8)), [LLMModelChoice(id: "gpt-b", name: "GPT-B"), LLMModelChoice(id: "gpt-a", name: "gpt-a")])
        XCTAssertTrue(CodexCLI.choices(Data("error: unrecognized subcommand".utf8)).isEmpty)
    }
}
