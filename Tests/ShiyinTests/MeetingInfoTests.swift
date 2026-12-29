import XCTest
@testable import Shiyin

/// 編輯會議資訊（R160.5、design §135.4）：沒動過的欄位不寫，標題清空之後整理時會取名
final class MeetingInfoTests: ShiyinTestCase {
    private func named(_ title: String) -> MeetingNotes {
        var notes = MeetingNotes()
        notes.title = title
        notes.summary = [.init(text: "上線時程照舊", time: "00:05")]
        return notes
    }

    /// 開著「編輯會議資訊」只填與會者，整理剛好取好標題：標題照整理取的，也沒有鎖住
    func testUntouchedFieldsKeepWhatOrganizingWrote() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db, title: "錄音 2026-12-30 14:00.wav")
        XCTAssertEqual(try db.meeting(id)?.displayTitle, "錄音 2026-12-30 14:00")
        try db.saveNotes(id, notes: named("v3.6 上線會議"), by: nil, reason: "")
        try db.updateInfo(id, participants: "王小明")
        let meeting = try XCTUnwrap(try db.meeting(id))
        XCTAssertEqual(meeting.title, "v3.6 上線會議")
        XCTAssertFalse(meeting.titleLocked)
        XCTAssertEqual(meeting.participants, "王小明")
        XCTAssertEqual(meeting.meetingDate, "2026-12-01")
    }

    /// 自己取的標題整理時不換；清空就交給整理取
    func testClearedTitleIsNamedAgain() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        try db.updateInfo(id, title: "產品週會")
        try db.saveNotes(id, notes: named("v3.6 上線會議"), by: nil, reason: "")
        XCTAssertEqual(try db.meeting(id)?.title, "產品週會")
        try db.updateInfo(id, title: "")
        XCTAssertEqual(try db.meeting(id)?.title, "")
        XCTAssertEqual(try db.meeting(id)?.titleLocked, false)
        try db.saveNotes(id, notes: named("v3.6 上線會議"), by: nil, reason: "")
        XCTAssertEqual(try db.meeting(id)?.title, "v3.6 上線會議")
    }

    /// 6.6.2 以前清空標題也會鎖住：那些會議再整理一次也要有標題
    func testMeetingsClearedByOlderVersions() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        try db.pool.write { try $0.execute(sql: "UPDATE meetings SET title = '', title_locked = 1 WHERE id = ?", arguments: [id]) }
        try db.saveNotes(id, notes: named("v3.6 上線會議"), by: nil, reason: "")
        XCTAssertEqual(try db.meeting(id)?.title, "v3.6 上線會議")
        // 這個標題不是使用者取的：再整理一次照樣換
        XCTAssertEqual(try db.meeting(id)?.titleLocked, false)
        try db.saveNotes(id, notes: named("v3.6 上線與測試"), by: nil, reason: "")
        XCTAssertEqual(try db.meeting(id)?.title, "v3.6 上線與測試")
    }
}
