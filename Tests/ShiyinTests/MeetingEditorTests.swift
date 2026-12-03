import XCTest
@testable import Shiyin

/// 編輯會議畫面的合併、對調先後（R107.6、R107.11、design §81.4；同 Windows 的 MeetingEditTests）
@MainActor
final class MeetingEditorTests: ShiyinTestCase {
    private func meeting(_ db: AppDatabase, _ title: String, seconds: Int, createdAt: String) throws -> Meeting {
        var draft = Meeting(title: title, meetingDate: "2026-11-15", sourceFilename: "\(title).wav", durationSeconds: seconds,
                            templateId: "general", source: "import")
        draft.createdAt = createdAt
        return try db.insertMeeting(draft, audioExtension: nil)
    }

    private func pieces(_ editor: MeetingEditor) -> [[Double]] {
        editor.plan.pieces.map { [Double($0.meetingId), $0.start, $0.end] }
    }

    private func ranges(_ editor: MeetingEditor) -> [[Double]] {
        editor.deleted.map { [$0.lowerBound, $0.upperBound] }
    }

    /// 先開的那場在前；對調後各場的刪掉的段落、把手外面的部分跟著那場走，播放頭留在同一場的同一個時間；再對調回到原本的樣子
    func testSwapMergeOrder() throws {
        let db = try makeDatabase()
        let own = try meeting(db, "包裝會議", seconds: 59, createdAt: "2026-11-16T01:00:00Z").id!
        let other = try meeting(db, "前一場", seconds: 30, createdAt: "2026-11-15T01:00:00Z")
        let o = Double(other.id!), m = Double(own)
        let editor = MeetingEditor(meetingId: own)
        editor.load(db: db)
        editor.setStart(2)
        editor.setEnd(55)
        editor.deleteRange(20...30)

        editor.merge(with: other, db: db)
        XCTAssertEqual(editor.parts.map(\.id), [other.id!, own])
        XCTAssertEqual(ranges(editor), [[30, 32], [50, 60], [85, 89]])
        XCTAssertEqual(pieces(editor), [[o, 0, 30], [m, 2, 20], [m, 30, 55]])

        editor.swapMergeOrder(db: db)
        XCTAssertEqual(editor.parts.map(\.id), [own, other.id!])
        XCTAssertEqual(ranges(editor), [[0, 2], [20, 30], [55, 59]])
        XCTAssertEqual(pieces(editor), [[m, 2, 20], [m, 30, 55], [o, 0, 30]])
        editor.swapMergeOrder(db: db)
        XCTAssertEqual(ranges(editor), [[30, 32], [50, 60], [85, 89]])
        XCTAssertEqual(pieces(editor), [[o, 0, 30], [m, 2, 20], [m, 30, 55]])

        // 把手裁進兩場
        editor.setStart(10)
        editor.setEnd(80)
        editor.seek(40)
        editor.swapMergeOrder(db: db)
        XCTAssertEqual([editor.total, editor.start, editor.end, editor.playhead], [89, 0, 89, 10])
        XCTAssertEqual(ranges(editor), [[0, 2], [20, 30], [50, 69]])
        XCTAssertEqual(pieces(editor), [[m, 2, 20], [m, 30, 50], [o, 10, 30]])
        editor.swapMergeOrder(db: db)
        XCTAssertEqual(ranges(editor), [[0, 10], [30, 32], [50, 60], [80, 89]])
        XCTAssertEqual(editor.playhead, 40)

        editor.unmerge(db: db)
        XCTAssertEqual([editor.total, editor.start, editor.end], [59, 2, 50])
        XCTAssertEqual(ranges(editor), [[20, 30]])
    }
}
