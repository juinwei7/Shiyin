import XCTest
@testable import Shiyin

/// 從一句「分成兩場」：那一句（和它的標記重點）要到後面那場（R90、design §64、§81.6）
@MainActor
final class SplitAtSentenceTests: ShiyinTestCase {
    private func meeting(_ db: AppDatabase, _ starts: [Double], seconds: Int) throws -> Int64 {
        let id = try XCTUnwrap(try db.insertMeeting(Meeting(title: "週會", meetingDate: "2026-12-24", sourceFilename: "週會.wav", durationSeconds: seconds, templateId: "general", source: "recording"), audioExtension: "m4a").id)
        let segments = starts.enumerated().map { i, start in
            Segment(meetingId: id, seq: i, start: start, end: i + 1 < starts.count ? starts[i + 1] : Double(seconds), text: "第\(i)句",
                    lowConfidence: false, speaker: 1, kind: "final")
        }
        try db.saveTranscript(id, segments: segments, duration: seconds, speakerCount: 1)
        return id
    }

    /// 逐字稿右鍵的「從這裡分成兩場…」：切點是那一句的開始四捨五入到 0.01 秒（AppModel.splitMeeting），進位的（12.3456 → 12.35）比開始晚
    func testTranscriptSplitTakesTheSentence() throws {
        let db = try makeDatabase()
        for start in [12.3456, 12.35, 12.3449, 599.9951] {
            let id = try meeting(db, [0, start, start + 8], seconds: 700)
            try db.addBookmark(id, time: start, label: "第1句")   // 在這一句按「標記重點」
            let plan = EditPlan(pieces: [.init(meetingId: id, start: 0, end: 700)]), cut = (start * 100).rounded() / 100
            let split = try XCTUnwrap(try db.applyEdit(id, plan: plan, cut: cut, splitTitle: "（2）", audioExtension: nil)?.created?.id)
            XCTAssertEqual(try db.segments(id).map(\.text), ["第0句"], "\(start)")
            let moved = try db.segments(split)
            XCTAssertEqual(moved.map(\.text), ["第1句", "第2句"], "\(start)")
            XCTAssertEqual(try XCTUnwrap(moved.first).start, 0, accuracy: 0.0051)
            XCTAssertEqual(try db.bookmarks(id).count, 0, "\(start)")
            XCTAssertEqual(try db.bookmarks(split).map(\.label), ["第1句"], "\(start)")
        }
    }

    /// 編輯畫面的「從這句分成兩場」：前面刪過一段時，切點和句子各自換算到新的時間軸，會差在最後一位小數
    func testEditorSplitTakesTheSentence() async throws {
        let db = try makeDatabase()
        for deleted in 1...6 {
            for at in [7, 8, 9] {
                let id = try meeting(db, (0..<12).map { Double($0) * 7.31 + 0.1 }, seconds: 90)
                let editor = MeetingEditor(meetingId: id)
                await editor.load(db: db)
                editor.deleteLines([editor.lines[deleted]])
                editor.cut(at: editor.lines[at].start)
                let split = try XCTUnwrap(try db.applyEdit(id, plan: editor.plan, cut: editor.planCut, splitTitle: "（2）", audioExtension: nil)?.created?.id)
                XCTAssertEqual(try db.segments(split).first?.text, "第\(at)句", "刪掉第 \(deleted) 句")
                XCTAssertEqual(try db.segments(id).last?.text, "第\(deleted == at - 1 ? at - 2 : at - 1)句", "刪掉第 \(deleted) 句")
            }
        }
    }
}
