import XCTest
import GRDB
@testable import Shiyin

/// Meeting 手寫的 init(row:)（design §21.12）：每個欄位都填上非預設的值，存進去（Codable 編碼）再讀出來要一模一樣。
/// 手寫的讀取漏了有預設值的欄位時編譯器不會報錯，只會悄悄用預設值，這個測試抓得到
final class MeetingRowDecodingTests: ShiyinTestCase {
    func testEveryColumnRoundTrips() throws {
        let db = try makeDatabase()
        let folder = try db.createFolder("專案 A")
        var meeting = Meeting(
            title: "週會", titleLocked: true, meetingDate: "2026-12-01", participants: "王小明, 李嘉欣", sourceFilename: "weekly.m4a",
            audioFile: "abc.m4a", durationSeconds: 3_600, notes: #"{"title":"週會"}"#, notesBy: "claude", notesTemplate: "standup",
            createdAt: "2026-12-01T01:02:03Z", updatedAt: "2026-12-02T04:05:06Z", templateId: "standup", userNotes: "自己的筆記",
            source: "url", sourceUrl: "https://example.com/v", channels: "both", deletedAt: "2026-12-03T00:00:00Z", folderId: folder,
            language: "ja", languageSource: "detected", detectedFrom: "zh", notesDraft: 2, transcribedWith: "japanese", minSpeakers: 3, speakerCheck: 0.42, speakerHintDismissed: true,
            folderDecided: true, sharedFrom: "amy@example.com", sharedId: "share-1")
        try db.pool.write { try meeting.insert($0) }
        // 每個存的欄位都要跟預設值不一樣（用反射列出全部，不是只看上面寫到的）：之後 Meeting 加了欄位、這裡沒填，
        // 兩邊都是預設值時比對照樣會過，所以先要求這裡把新欄位填上（2026-12-15 code review）
        let blank = Meeting(meetingDate: "", sourceFilename: "")
        let defaults = Dictionary(uniqueKeysWithValues: Mirror(reflecting: blank).children.compactMap { c in c.label.map { ($0, String(describing: c.value)) } })
        let filled = Mirror(reflecting: meeting).children.compactMap { c in c.label.map { ($0, String(describing: c.value)) } }
        XCTAssertEqual(filled.count, defaults.count)
        for (name, value) in filled { XCTAssertNotEqual(value, defaults[name], "測試資料的 \(name) 還是預設值：新的欄位要在這裡填上非預設的值") }
        let saved = try XCTUnwrap(try db.meeting(meeting.id!))
        XCTAssertEqual(saved, meeting)
        // 會議清單也是同一個讀法
        XCTAssertEqual(try db.meetingRows(trash: true).first?.meeting, meeting)
    }
}
