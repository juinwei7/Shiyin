import GRDB
import XCTest
@testable import Shiyin

/// 逐字稿一次選好幾句（R182、design §151）。選取的規則、從哪一秒開始播（R183）兩邊共用標準答案（util/selection.json、pipeline/word-times.json），
/// 這裡只看標準答案看不出來的
final class SentenceSelectionTests: ShiyinTestCase {
    private func makeMeeting(_ db: AppDatabase) throws -> Int64 {
        let id = try insertMeeting(db)
        try db.saveTranscript(id, segments: (0..<6).map { i in
            Segment(meetingId: id, seq: i, start: Double(i * 5), end: Double(i * 5 + 5), text: "第 \(i) 句", lowConfidence: false, speaker: i % 2 + 1, kind: "final")
        }, duration: 30, speakerCount: 2)
        try db.renameSpeaker(id, idx: 2, name: "小明")
        return id
    }

    /// 刪掉選起來的、復原之後每一句（id、時間、說話者）跟刪之前一樣；別場的 id 混進來不會刪到別場
    func testDeleteSelectedLinesAndUndo() throws {
        let db = try makeDatabase()
        let id = try makeMeeting(db), other = try makeMeeting(db)
        let before = try db.segments(id), foreign = try db.segments(other)
        let picked = [before[1].id!, before[2].id!, before[4].id!]
        XCTAssertEqual(try db.deleteSegments(id, ids: picked + [foreign[0].id!], label: "刪除 3 句"), 3)
        XCTAssertEqual(try db.segments(id).map(\.text), ["第 0 句", "第 3 句", "第 5 句"])
        XCTAssertEqual(try db.segments(id).map(\.seq), [0, 1, 2])
        XCTAssertEqual(try db.segments(other).count, 6)
        XCTAssertTrue(try db.search("第 4 句").allSatisfy { $0.meetingId == other }, "搜尋也找不到刪掉的")
        XCTAssertEqual(try db.speakerUndoLabel(id), "刪除 3 句")
        XCTAssertTrue(try db.undoSpeakerEdit(id))
        XCTAssertEqual(try db.segments(id), before)
    }

    /// 一位說話者的句子都選起來刪掉：說話者跟著拿掉，復原後名字還在
    func testDeletingAllLinesOfASpeakerRemovesTheSpeaker() throws {
        let db = try makeDatabase()
        let id = try makeMeeting(db)
        let ming = try db.segments(id).filter { $0.speaker == 2 }.compactMap(\.id)
        try db.deleteSegments(id, ids: ming, label: "刪除 3 句")
        XCTAssertEqual(try db.speakers(id).map(\.idx), [1])
        try db.undoSpeakerEdit(id)
        XCTAssertEqual(try db.speakers(id).first { $0.idx == 2 }?.name, "小明")
    }

    /// 什麼都沒刪到（重新轉錄剛換掉）：原本的復原還在
    func testNothingToDeleteKeepsTheUndoSlot() throws {
        let db = try makeDatabase()
        let id = try makeMeeting(db)
        try db.reassignSegments(id, ids: [try db.segments(id)[0].id!], to: 2, label: "改成小明")
        XCTAssertEqual(try db.deleteSegments(id, ids: [99_999], label: "刪除"), 0)
        XCTAssertEqual(try db.deleteSegments(id, ids: [], label: "刪除"), 0)
        XCTAssertEqual(try db.speakerUndoLabel(id), "改成小明")
    }

    /// 播放的時間不會早於這一句的開頭、不會晚於結尾，後面的字不會比前面的早
    func testWordTimesStayInsideTheLineAndGoForward() {
        let text = "好，那 Oatly 的部分我們下週三以前再確認一次，謝謝。"
        let levels: [Float] = (0..<700).map { i in (150..<280).contains(i) || i < 30 ? -70 : -20 - Float(i % 7) }
        var last = 0.0
        for at in 0...text.utf16.count {
            let time = WordTiming.start(of: at, in: text, duration: 7, levels: levels)
            XCTAssertGreaterThanOrEqual(time, last)
            XCTAssertLessThanOrEqual(time, 7)
            last = time
        }
        XCTAssertEqual(WordTiming.start(of: 0, in: text, duration: 7, levels: levels), 0)
    }
}
