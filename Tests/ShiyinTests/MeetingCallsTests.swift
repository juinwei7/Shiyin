import XCTest
@testable import Shiyin

/// 偵測到開會時自動開始錄（R184、design §153）
final class MeetingCallsTests: ShiyinTestCase {
    /// 每 2 秒看一次，回傳每一次有事件的時間
    private func run(_ calls: inout MeetingCalls, from: Int, to: Int, using: Set<String>, recording: Bool = false, muted: Set<String> = []) -> [(at: Int, event: MeetingCalls.Event)] {
        stride(from: from, to: to, by: 2).flatMap { at in
            calls.update(now: Date(timeIntervalSince1970: Double(at)), using: using, recording: recording, muted: muted).map { (at, $0) }
        }
    }

    func testAsksOncePerCallAndForgetsAPreview() {
        var calls = MeetingCalls()
        XCTAssertEqual(run(&calls, from: 0, to: 8, using: ["teams"]).map(\.event), [.start("teams", recorded: false)])
        XCTAssertTrue(calls.isUsing("teams"))
        _ = run(&calls, from: 8, to: 10, using: [])
        XCTAssertFalse(calls.isUsing("teams"), "停了的當下就不算正在用")
        XCTAssertTrue(calls.active, "停不到 10 秒，這次通話還沒結束")
        // 倒數時停了：忘掉，再用滿 5 秒重新問
        calls.forget("teams")
        XCTAssertFalse(calls.active)
        XCTAssertEqual(run(&calls, from: 10, to: 20, using: ["teams"]).map(\.at), [16])
    }

    func testStoppingYourselfNeverRestartsAutomatically() {
        var calls = MeetingCalls()
        _ = run(&calls, from: 0, to: 30, using: ["us.zoom.xos"], recording: true)
        let after = run(&calls, from: 30, to: 40, using: ["us.zoom.xos"])
        XCTAssertEqual(after.map(\.event), [.start("us.zoom.xos", recorded: true)])
        XCTAssertFalse(MeetingDetector.startsItself("us.zoom.xos", recorded: true, mode: .auto))
        XCTAssertTrue(MeetingDetector.startsItself("us.zoom.xos", recorded: false, mode: .auto))
    }

    func testOnlyMeetingAppsStartThemselves() {
        for app in MeetingDetector.browsers.keys {
            XCTAssertFalse(MeetingDetector.startsItself(app, recorded: false, mode: .auto), "\(app) 是瀏覽器，用問的")
        }
        for app in MeetingDetector.meetingApps.keys {
            XCTAssertTrue(MeetingDetector.startsItself(app, recorded: false, mode: .auto))
            XCTAssertFalse(MeetingDetector.startsItself(app, recorded: false, mode: .remind))
        }
    }

    /// 兩個鍵 ↔ 三種做法；舊版只認得第一個鍵，「自動」在舊版是「提醒我」
    func testModeKeys() {
        XCTAssertEqual(MeetingDetector.mode(detects: true, autoRecords: false), .remind)
        XCTAssertEqual(MeetingDetector.mode(detects: true, autoRecords: true), .auto)
        XCTAssertEqual(MeetingDetector.mode(detects: false, autoRecords: false), .off)
        XCTAssertEqual(MeetingDetector.mode(detects: false, autoRecords: true), .off)
    }

    /// 動過的錄音不丟（R184.4）
    func testUntouchedRecording() throws {
        let db = try makeDatabase()
        func recording() throws -> Int64 {
            try db.insertMeeting(Meeting(meetingDate: "2026-12-31", sourceFilename: "錄音 2026-12-31 10:00", templateId: "general", source: "recording"),
                                 audioExtension: nil).id!
        }
        let untouched = try recording()
        XCTAssertTrue(try db.isUntouchedRecording(untouched, template: "general"))
        // 即時逐字稿是自動的，不算動過
        try db.pool.write { d in
            try d.execute(sql: "INSERT INTO segments (meeting_id, kind, seq, start, end, text) VALUES (?, 'live', 0, 0, 2, '喂')", arguments: [untouched])
        }
        XCTAssertTrue(try db.isUntouchedRecording(untouched, template: "general"))

        let marked = try recording()
        try db.addBookmark(marked, time: 3)
        XCTAssertFalse(try db.isUntouchedRecording(marked, template: "general"))

        let noted = try recording()
        try db.updateUserNotes(noted, "記得回電")
        XCTAssertFalse(try db.isUntouchedRecording(noted, template: "general"))

        let titled = try recording()
        try db.updateInfo(titled, title: "客戶來電", date: nil, participants: nil)
        XCTAssertFalse(try db.isUntouchedRecording(titled, template: "general"))

        let filed = try recording()
        try db.setFolderDecided(filed)
        XCTAssertFalse(try db.isUntouchedRecording(filed, template: "general"), "自己移進、移出資料夾的")

        let spoken = try recording()
        try db.setLanguage(spoken, .ja, source: .detected)
        XCTAssertTrue(try db.isUntouchedRecording(spoken, template: "general"), "聽出來的是自動的")
        try db.setLanguage(spoken, .ja, source: .manual)
        XCTAssertFalse(try db.isUntouchedRecording(spoken, template: "general"))

        let counted = try recording()
        try db.setMinSpeakers(counted, 3)
        XCTAssertFalse(try db.isUntouchedRecording(counted, template: "general"))

        let templated = try recording()
        try db.setTemplate(templated, templateId: "oneonone")
        XCTAssertFalse(try db.isUntouchedRecording(templated, template: "general"))
        XCTAssertTrue(try db.isUntouchedRecording(templated, template: "oneonone"), "預設的範本就是它，不是自己換的")

        XCTAssertFalse(try db.isUntouchedRecording(99_999, template: "general"), "找不到的不能當成沒動過")
    }
}
