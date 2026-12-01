import XCTest
@testable import Shiyin

/// 精簡逐字稿（design §70）：模型照抄進來的行首（編號、說話者的名字）要拿掉（GitHub #42）
final class TranscriptCleanupTests: ShiyinTestCase {
    func testStripEcho() {
        let strip = TranscriptCleanup.stripEcho
        XCTAssertEqual(strip("王小明：先看時程", "王小明", "嗯，先看時程"), "先看時程")
        XCTAssertEqual(strip("[12] 王小明: 先看時程", "王小明", "嗯，先看時程"), "先看時程")
        XCTAssertEqual(strip("[12]\u{3000}先看時程", nil, "嗯，先看時程"), "先看時程")
        XCTAssertEqual(strip("王小明 ： 先看時程", "王小明", "嗯，先看時程"), "先看時程")
        XCTAssertEqual(strip("Speaker 1: Let's start.", "Speaker 1", "Um, let's start."), "Let's start.")
        XCTAssertEqual(strip("說話者 1：好", "說話者 1", "好好好"), "好")
        // 原文本來就這樣開頭的不動；名字後面不是冒號的不動；不是數字的方括號不動
        XCTAssertEqual(strip("王小明：我先說", "王小明", "王小明：我先說一下"), "王小明：我先說")
        XCTAssertEqual(strip("劉先生說的對", "劉先生", "嗯，劉先生說的對"), "劉先生說的對")
        XCTAssertEqual(strip("[重點] 先看時程", nil, "嗯，[重點] 先看時程"), "[重點] 先看時程")
        XCTAssertEqual(strip("[3] 第三點", "王小明", "[3] 嗯第三點"), "[3] 第三點")
        XCTAssertEqual(strip("", "王小明", "嗯。"), "")
    }

    func testValidateDropsEchoedPrefix() {
        let context = TranscriptCleanup.Context(language: .zh, segments: [("嗯，先看時程", "王小明"), ("好的，沒問題", "王小明"), ("對對對。", "李大華")])
        let lines = TranscriptCleanup.validate([.init(segment: 0, text: "王小明：先看時程"), .init(segment: 1, text: "王小明：好的，沒問題"),
                                                .init(segment: 2, text: "")], context: context, range: 0..<3)
        // 第二句拿掉名字後跟原文一樣：當成沒改
        XCTAssertEqual(lines, [.init(segment: 0, text: "先看時程"), .init(segment: 2, text: "")])
    }

    /// 修正前存下來的精簡版讀出來時也要拿掉；簡體會議存的名字是轉過的
    func testStripEchoesOnStoredLines() {
        let segments = [Segment(id: 1, meetingId: 1, seq: 0, start: 0, end: 1, text: "嗯，先看時程", lowConfidence: false, speaker: 1, kind: "final"),
                        Segment(id: 2, meetingId: 1, seq: 1, start: 1, end: 2, text: "嗯。", lowConfidence: false, speaker: 2, kind: "final"),
                        Segment(id: 3, meetingId: 1, seq: 2, start: 2, end: 3, text: "那個，下週再說", lowConfidence: false, speaker: 2, kind: "final"),
                        Segment(id: 4, meetingId: 1, seq: 3, start: 3, end: 4, text: "沒有說話者", lowConfidence: false, speaker: nil, kind: "final")]
        let stored: [Int64: String] = [1: "刘先生：先看时程", 2: "", 3: "說話者 2：下週再說", 4: "沒有說話者"]
        let result = TranscriptCleanup.stripEchoes(stored, segments: segments, names: [1: "劉先生"], language: .zh)
        XCTAssertEqual(result, [1: "先看时程", 2: "", 3: "下週再說", 4: "沒有說話者"])
    }
}
