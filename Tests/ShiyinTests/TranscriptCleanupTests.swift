import XCTest
@testable import Shiyin

/// 精簡逐字稿（design §70）：不送說話者的名字；結果只能刪字、補標點，加了原文沒有的字就不用（GitHub #42）
final class TranscriptCleanupTests: ShiyinTestCase {
    func testPromptHasNoSpeakerNames() {
        let context = TranscriptCleanup.Context(language: .zh, segments: ["嗯，先看時程", "好的"])
        XCTAssertEqual(TranscriptCleanup.prompt(context, range: 0..<2).split(separator: "\n").dropFirst().map(String.init), ["[0] 嗯，先看時程", "[1] 好的"])
    }

    func testAddedCount() {
        let added = TranscriptCleanup.addedCount
        XCTAssertEqual(added("那個我們下週三上線", "嗯，那個，我們就是下週三，下週三上線。"), 0)   // 只刪字
        XCTAssertEqual(added("我們下週三上線。", "我們下週三上線"), 0)                              // 補標點
        XCTAssertEqual(added("We ship on Wednesday.", "um, we, we ship on wednesday"), 0)          // 大小寫
        XCTAssertEqual(added("", "嗯。"), 0)
        XCTAssertEqual(added("王小明：我們下週三上線", "我們下週三上線"), 3)                          // 多了名字
        XCTAssertEqual(added("我們下周三上線", "我們下週三上線"), 1)                                 // 換一個字
        XCTAssertEqual(added("We will ship on Wednesday", "we ship on wednesday"), 4)
        XCTAssertGreaterThan(added("We launch next Wednesday.", "我們下週三上線"), 10)               // 翻譯
    }

    func testValidateRejectsAddedText() {
        let context = TranscriptCleanup.Context(language: .zh, segments: ["嗯，先看時程", "好的，沒問題", "對對對。", "那個，預算大概一百萬", "就是下週三上線",
                                                                         "嗯，我同意這個做法", "那個，下週一再看"])
        let lines = TranscriptCleanup.validate([
            .init(segment: 0, text: "王小明：先看時程"),          // 名字是原文沒有的：不用
            .init(segment: 1, text: "[1] 好的，沒問題"),          // 編號拿掉後跟原文一樣：當成沒改
            .init(segment: 2, text: ""),                          // 整句都是贅字
            .init(segment: 3, text: "預算大概一百萬元左右"),       // 補了字：不用
            .init(segment: 4, text: "[4] 下週三上線。"),           // 編號拿掉、只刪字
            .init(segment: 5, text: "我不同意這個做法"),           // 多一個字意思就反了：不用
            .init(segment: 6, text: "下周一再看"),                 // 順手改了一個字：也不用，照原文
        ], context: context, range: 0..<7)
        XCTAssertEqual(lines, [.init(segment: 2, text: ""), .init(segment: 4, text: "下週三上線。")])
    }

    /// 簡體的會議（存的是簡體）模型照繁體寫回來：只差字形不算加字，精簡過的那句留著；真的加了字照樣不用（R71、design §70）。
    /// 繁體的會議照字比（testValidateRejectsAddedText 的「週」改「周」）
    func testValidateIgnoresScriptDifference() {
        let context = TranscriptCleanup.Context(language: .zh, segments: ["嗯，我们讨论一下这个问题", "那个，预算大概一百万", "我们讨论一下这个问题"],
                                                simplified: true)
        let raw: [TranscriptCleanup.Line] = [
            .init(segment: 0, text: "我們討論一下這個問題"),      // 去贅字、繁體：留
            .init(segment: 1, text: "預算大概不到一百萬"),          // 加了「不到」：不用
            .init(segment: 2, text: "我們討論一下這個問題"),      // 只換字形、沒精簡：不用
        ]
        let kept = TranscriptCleanup.validate(raw, context: context, range: 0..<3)
        XCTAssertEqual(kept.map(\.segment), [0])
    }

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

    /// 5.5.3 以前存下來的精簡版（那時連名字一起送）讀出來時拿掉；簡體會議存的名字是轉過的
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
