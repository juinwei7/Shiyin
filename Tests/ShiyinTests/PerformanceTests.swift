import XCTest
@testable import Shiyin

/// 畫面效能的幾個小零件（design §118）
final class PerformanceTests: ShiyinTestCase {
    private func json(_ title: String) -> String {
        String(decoding: try! JSONEncoder().encode(MeetingNotes(title: title, summary: [.init(text: "重點")])), as: UTF8.self)
    }

    /// 同一場、同一份 JSON 用留著的；JSON 變了重解；別場各記各的
    func testNotesCache() {
        let first = json("第一版"), second = json("第二版")
        XCTAssertEqual(NotesCache.decode(first, meetingId: 9001)?.title, "第一版")
        XCTAssertEqual(NotesCache.decode(first, meetingId: 9001)?.title, "第一版")
        XCTAssertEqual(NotesCache.decode(second, meetingId: 9001)?.title, "第二版")
        XCTAssertEqual(NotesCache.decode(first, meetingId: 9001)?.title, "第一版")
        XCTAssertEqual(NotesCache.decode(second, meetingId: 9002)?.title, "第二版")
        // 沒有 id（還沒存的會議）不記，照樣解得出來
        XCTAssertEqual(NotesCache.decode(first, meetingId: nil)?.title, "第一版")
    }

    /// 解不開的 JSON 是 nil，之後換成解得開的要拿到新的
    func testNotesCacheBadJSON() {
        XCTAssertNil(NotesCache.decode("{不是 JSON", meetingId: 9003))
        XCTAssertNil(NotesCache.decode("{不是 JSON", meetingId: 9003))
        XCTAssertEqual(NotesCache.decode(json("好了"), meetingId: 9003)?.title, "好了")
    }

    /// Meeting.decodedNotes 走同一條路：改了 notes 之後拿到的是新的
    func testDecodedNotesFollowsChanges() {
        var meeting = Meeting(id: 9004, meetingDate: "2026-12-01", sourceFilename: "a.wav", notes: json("舊的"))
        XCTAssertEqual(meeting.decodedNotes?.title, "舊的")
        meeting.notes = json("新的")
        XCTAssertEqual(meeting.decodedNotes?.title, "新的")
        meeting.notes = nil
        XCTAssertNil(meeting.decodedNotes)
    }

    /// 升級前的備份只留最近三份，不是備份的檔案不動
    func testPruneBackups() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-backups-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let backups = (1...5).map { "shiyin-2026-0\($0)-01T000000Z-before-v\($0).sqlite" }
        for name in backups + ["notes.txt", "shiyin-manual-copy.sqlite"] {
            FileManager.default.createFile(atPath: folder.appendingPathComponent(name).path, contents: Data())
        }
        AppDatabase.pruneBackups(in: folder)
        let left = try FileManager.default.contentsOfDirectory(atPath: folder.path).sorted()
        XCTAssertEqual(left, (backups.suffix(3) + ["notes.txt", "shiyin-manual-copy.sqlite"]).sorted())
        // 再跑一次不會多刪
        AppDatabase.pruneBackups(in: folder)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: folder.path).count, 5)
    }
}
