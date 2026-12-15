import XCTest
@testable import Shiyin

/// 錄音中提問（design §129、R154）：送出的即時逐字稿、不能問的原因、出處對到哪一句、存成 scope live。
/// 提示詞本身由標準答案比（prompts/<語言>/ask-live-*.txt，GoldenTests）
final class LiveAskTests: ShiyinTestCase {
    /// 即時逐字稿：[時間] 內容，沒有說話者；前後空白去掉、空的句子不送；一小時以上寫 h:mm:ss
    func testLiveLines() {
        let lines = AskPrompt.liveLines([(0.4, "大家好。"), (59.96, "  上線日期先訂在下週三。 "), (75, "   "), (3725.7, "Redis 再確認。")])
        XCTAssertEqual(lines, ["[00:00] 大家好。", "[00:59] 上線日期先訂在下週三。", "[1:02:05] Redis 再確認。"])
    }

    /// 還在變的那一句（volatileText）不送；有沒有句子（hasLiveLines）第一句定稿時才變
    @MainActor func testVolatileNotSent() {
        let recorder = Recorder()
        recorder.injectLive(final: nil, volatile: "還在變的")
        XCTAssertFalse(recorder.hasLiveLines)
        XCTAssertEqual(LiveAsk.transcript(recorder.liveLines), [])
        recorder.injectLive(final: "第一句定稿了", volatile: "第二句還在說")
        XCTAssertTrue(recorder.hasLiveLines)
        let sent = LiveAsk.transcript(recorder.liveLines)
        XCTAssertEqual(sent, ["[00:00] 第一句定稿了"])
        XCTAssertFalse(sent.joined().contains("第二句還在說"))
    }

    /// 不能問的三種原因（R154.3）：即時逐字稿關著（沒有句子）、整理工具、還沒說話；順序照 design §129.1
    func testUnavailableReasons() {
        let provider = "還沒設定整理工具"
        XCTAssertEqual(LiveAsk.unavailableReason(liveTranscription: false, hasLines: false, provider: provider), "即時逐字稿關著，錄完才能提問")
        XCTAssertEqual(LiveAsk.unavailableReason(liveTranscription: false, hasLines: false, provider: nil), "即時逐字稿關著，錄完才能提問")
        XCTAssertEqual(LiveAsk.unavailableReason(liveTranscription: true, hasLines: false, provider: provider), provider)
        XCTAssertEqual(LiveAsk.unavailableReason(liveTranscription: true, hasLines: false, provider: nil), "開始說話後才能提問")
        XCTAssertEqual(LiveAsk.unavailableReason(liveTranscription: true, hasLines: true, provider: provider), provider)
        XCTAssertNil(LiveAsk.unavailableReason(liveTranscription: true, hasLines: true, provider: nil))
        // 錄音中才在設定裡關掉：已經有的句子照樣能問
        XCTAssertNil(LiveAsk.unavailableReason(liveTranscription: false, hasLines: true, provider: nil))
    }

    /// 出處的時間點對到哪一句（R154.2）：畫面上的時間剛好是它的優先、再來是落在 start～end、都沒有就最接近的
    func testCitationLine() {
        let a = Recorder.LiveLine(start: 10.2, end: 12.7, text: "A")
        let b = Recorder.LiveLine(start: 12.7, end: 15.0, text: "B")
        let c = Recorder.LiveLine(start: 20.0, end: 25.0, text: "C")
        let lines = [a, b, c]
        XCTAssertEqual(LiveAsk.line(at: 12, in: lines), b.id)    // 畫面上 B 寫 00:12（A 的 end 也過了 12 秒）
        XCTAssertEqual(LiveAsk.line(at: 10, in: lines), a.id)
        XCTAssertEqual(LiveAsk.line(at: 11, in: lines), a.id)    // 落在 A 裡
        XCTAssertEqual(LiveAsk.line(at: 17, in: lines), b.id)    // B 結束 2 秒、C 開始還有 3 秒
        XCTAssertEqual(LiveAsk.line(at: 100, in: lines), c.id)
        XCTAssertEqual(LiveAsk.line(at: 0, in: lines), a.id)
        XCTAssertNil(LiveAsk.line(at: 5, in: []))
    }

    /// 存成 scope live（R154.4）：同一張表、同一場；會議頁照時間列出全部，錄音中問的標「錄音中問的」
    func testLiveScopeStored() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        let answer = #"{"answer":"下週三","citations":[{"quote":"上線日期先訂在下週三","time":"00:59"}],"found":true,"points":[]}"#
        try db.saveQuestion(QuestionRecord(meetingId: id, scope: QuestionRecord.liveScope, question: "上線日期？", answer: answer, provider: "anthropic"))
        try db.saveQuestion(QuestionRecord(meetingId: id, question: "誰負責？", answer: answer, provider: "anthropic"))
        let all = try db.questions(meetingId: id)
        XCTAssertEqual(all.map(\.question), ["上線日期？", "誰負責？"])
        XCTAssertEqual(all.map(\.scope), ["live", ""])
        XCTAssertEqual(all.filter(\.isLive).map(\.question), ["上線日期？"])
        XCTAssertEqual(all.map(\.liveCaption), ["錄音中問的", nil])
        XCTAssertEqual(all.first?.decoded?.citations.first?.time, "00:59")
        // 問所有會議的紀錄不混進來
        XCTAssertEqual(try db.questions(meetingId: nil), [])
    }

    /// 錄音中提問的 system：單場的規則 2～6 原樣、多一條規則 7，再來 AI 的建議那三條（8～10，R162）；參考文件、畫面的規則接在後面
    func testLiveSystemRules() {
        let system = AskPrompt.liveSystem(.zh, documents: true, screens: true)
        XCTAssertTrue(system.contains("\n7. 逐字稿是會議進行中的即時辨識"))
        XCTAssertTrue(system.contains("\n8. 使用者請你出主意"))
        XCTAssertTrue(system.contains("\n10. 追問要求換個角度"))
        XCTAssertTrue(system.contains("\n11. 「會議參考資料」"))
        XCTAssertTrue(system.contains("\n12. 「會議中的畫面」"))
        let single = AskPrompt.meetingSystem(.zh)
        for rule in ["2.", "3.", "4.", "5.", "6."] {
            let line = { (text: String) in text.split(separator: "\n").first { $0.hasPrefix(rule) } }
            XCTAssertEqual(line(system), line(single), rule)
        }
    }
}
