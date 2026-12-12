import GRDB
import XCTest
@testable import Shiyin

/// AI 工具的修改、刪除（R158、design §133）：權限、共用資料夾、有工作時不能改、通知的代號、寫入後資料庫的樣子。
/// 輸出的文字由標準答案（mcp/calls.json）比對；這裡測標準答案沒涵蓋的情況。代號的例子同 Windows 的 McpEditTests
final class MCPEditTests: ShiyinTestCase {
    func testAccessLevels() {
        XCTAssertEqual(MCPAccess(setting: nil), .read)
        XCTAssertEqual(MCPAccess(setting: "xyz"), .read)
        XCTAssertEqual(MCPAccess(setting: "delete"), .delete)
        for tool in ["list_meetings", "search_meetings", "get_meeting_notes", "get_transcript", "list_action_items"] {
            XCTAssertTrue(MCPAccess.read.allows(tool), tool)
        }
        for tool in MCPAccess.editTools {
            XCTAssertFalse(MCPAccess.read.allows(tool), tool)
            XCTAssertTrue(MCPAccess.edit.allows(tool), tool)
            XCTAssertTrue(MCPAccess.delete.allows(tool), tool)
        }
        XCTAssertFalse(MCPAccess.edit.allows("delete_meeting"))
        XCTAssertTrue(MCPAccess.delete.allows("delete_meeting"))
        XCTAssertTrue(MCPAccess.denied("replace_text").contains("可以修改 / Can edit"))
        XCTAssertTrue(MCPAccess.denied("delete_meeting").contains("可以修改和刪除 / Can edit and delete"))
        // 工具清單：讀的工具唯讀，修改、刪除的不是
        for definition in MCPTools.definitions {
            let name = definition["name"] as? String ?? ""
            let annotations = definition["annotations"] as? [String: Any] ?? [:]
            XCTAssertEqual(annotations["readOnlyHint"] as? Bool, MCPAccess.required(for: name) == .read, name)
        }
        XCTAssertEqual(MCPTools.definitions.count, MCPTools.names.count)
    }

    func testChangeNoticeCode() {
        XCTAssertEqual(MCPChangeNotice.code("/Users/test/Library/Application Support/Shiyin"), "0a85c4d606cf")
        XCTAssertTrue(MCPChangeNotice.name.hasPrefix("com.weiwei.shiyin.changed."))
    }

    private func meetingWithNotes(_ db: AppDatabase) throws -> Int64 {
        let id = try insertMeeting(db, title: "週會")
        try db.saveTranscript(id, segments: [
            Segment(meetingId: id, seq: 0, start: 0, end: 2, text: "預算先抓五萬", lowConfidence: false, speaker: 1, kind: "final"),
            Segment(meetingId: id, seq: 1, start: 2, end: 4, text: "好，五萬可以", lowConfidence: false, speaker: 2, kind: "final"),
        ], duration: 4, speakerCount: 2)
        try db.saveNotes(id, notes: MeetingNotes(summary: [.init(text: "預算五萬", time: "00:00")]), by: nil, reason: "整理")
        return id
    }

    /// 用詞修正的處數（R160.11、design §135.4）：同 replace 的規則，即時逐字稿的段落也算（replace 也會改），預覽和結果一致
    func testCountOccurrencesMatchesReplace() throws {
        let db = try makeDatabase()
        let id = try meetingWithNotes(db)
        try db.pool.write { db in
            var live = Segment(meetingId: id, seq: 0, start: 0, end: 2, text: "五萬塊", lowConfidence: false, speaker: nil, kind: "live")
            try live.insert(db)
        }
        let found = try db.countOccurrences(id, find: "五萬")
        XCTAssertEqual(found.segmentsChanged, 3)
        XCTAssertTrue(found.notesChanged)
        XCTAssertEqual(try db.countOccurrences(id, find: "六萬").segmentsChanged, 0)
        XCTAssertFalse(try db.countOccurrences(id, find: "").notesChanged)
        let replaced = try db.replace(id, find: "五萬", with: "六萬")
        XCTAssertEqual(replaced.segmentsChanged, found.segmentsChanged)
        XCTAssertEqual(replaced.notesChanged, found.notesChanged)
    }

    func testSharedFolderCantBeEnteredOrLeft() throws {
        let db = try makeDatabase()
        let id = try meetingWithNotes(db)
        let shared = try db.createFolder("團隊")
        let plain = try db.createFolder("自己")
        try db.pool.write { try $0.execute(sql: "UPDATE folders SET shared = 1 WHERE id = ?", arguments: [shared]) }

        let into = try XCTUnwrap(MCPTools.call("update_meeting_info", ["meeting_id": id, "folder": "團隊"], db: db))
        XCTAssertTrue(into.isError)
        XCTAssertTrue(into.text.contains("shared folder"))
        XCTAssertNil(try db.meeting(id)?.folderId)

        let ok = try XCTUnwrap(MCPTools.call("update_meeting_info", ["meeting_id": id, "folder": "自己"], db: db))
        XCTAssertFalse(ok.isError)
        XCTAssertTrue(ok.changed)
        XCTAssertEqual(try db.meeting(id)?.folderId, plain)

        try db.setFolder([id], folderId: shared)
        let out = try XCTUnwrap(MCPTools.call("update_meeting_info", ["meeting_id": id, "folder": NSNull()], db: db))
        XCTAssertTrue(out.isError)
        XCTAssertEqual(try db.meeting(id)?.folderId, shared)
        // 同一個資料夾（沒有移動）不算
        let same = try XCTUnwrap(MCPTools.call("update_meeting_info", ["meeting_id": id, "folder": "團隊", "title": "新的週會"], db: db))
        XCTAssertFalse(same.isError)
        XCTAssertEqual(try db.meeting(id)?.title, "新的週會")
    }

    func testMeetingWithActiveJobsCantBeChanged() throws {
        let db = try makeDatabase()
        let id = try meetingWithNotes(db)
        _ = try db.enqueue(id, kind: .summarize)
        for (tool, args) in [("delete_meeting", [:]), ("replace_text", ["find": "五萬", "replace": "六萬"]),
                             ("update_meeting_notes", ["notes": ["summary": []]])] as [(String, [String: Any])] {
            let result = try XCTUnwrap(MCPTools.call(tool, args.merging(["meeting_id": id]) { a, _ in a }, db: db))
            XCTAssertTrue(result.isError, tool)
            XCTAssertTrue(result.text.contains("still being transcribed or summarized"), tool)
        }
        XCTAssertNil(try db.meeting(id)?.deletedAt)
    }

    func testWritesGoThroughTheAppDatabase() throws {
        let db = try makeDatabase()
        let id = try meetingWithNotes(db)
        // 改紀錄：留一個版本、搜尋得到
        let notes = try XCTUnwrap(MCPTools.call("update_meeting_notes", ["meeting_id": id, "notes": ["actionItems": [["owner": "阿傑", "task": "寄報價單"]]]], db: db))
        XCTAssertTrue(notes.changed, notes.text)
        XCTAssertEqual(try db.meeting(id)?.decodedNotes?.actionItems.first?.task, "寄報價單")
        XCTAssertEqual(try db.meeting(id)?.decodedNotes?.summary.first?.text, "預算五萬")
        XCTAssertEqual(try db.pool.read {
            try Int.fetchOne($0, sql: "SELECT count(*) FROM notes_versions WHERE meeting_id = ? AND reason = ?", arguments: [id, String(localized: "AI 工具修改")])
        }, 1)
        XCTAssertFalse(try db.search("報價單", limit: 10).isEmpty)
        // 一樣的內容：不寫、不通知
        let again = try XCTUnwrap(MCPTools.call("update_meeting_notes", ["meeting_id": id, "notes": ["actionItems": [["owner": "阿傑", "task": "寄報價單"]]]], db: db))
        XCTAssertFalse(again.changed)
        // 說話者改名：紀錄裡的名字跟著換
        try db.saveNotes(id, notes: MeetingNotes(summary: [.init(text: "說話者 1 說預算五萬", time: "00:00")]), by: nil, reason: "整理")
        let rename = try XCTUnwrap(MCPTools.call("rename_speaker", ["meeting_id": id, "speaker": 1, "name": "阿傑"], db: db))
        XCTAssertTrue(rename.changed, rename.text)
        XCTAssertEqual(try db.speakers(id).first { $0.idx == 1 }?.name, "阿傑")
        XCTAssertEqual(try db.meeting(id)?.decodedNotes?.summary.first?.text, "阿傑 說預算五萬")
        // 刪除：移到垃圾桶，之後找不到
        let delete = try XCTUnwrap(MCPTools.call("delete_meeting", ["meeting_id": id], db: db))
        XCTAssertTrue(delete.changed)
        XCTAssertNotNil(try db.meeting(id)?.deletedAt)
        XCTAssertTrue(try XCTUnwrap(MCPTools.call("get_transcript", ["meeting_id": id], db: db)).isError)
    }

    func testInvalidDatesAreRejected() throws {
        let db = try makeDatabase()
        let id = try meetingWithNotes(db)
        for date in ["2026-02-30", "2026-13-01", "26-1-1", "2026/12/01"] {
            let result = try XCTUnwrap(MCPTools.call("update_meeting_info", ["meeting_id": id, "date": date], db: db))
            XCTAssertTrue(result.isError, date)
        }
        let ok = try XCTUnwrap(MCPTools.call("update_meeting_info", ["meeting_id": id, "date": "2024-02-29"], db: db))
        XCTAssertFalse(ok.isError, ok.text)
    }
}
