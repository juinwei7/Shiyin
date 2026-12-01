import XCTest
@testable import Shiyin

/// .shiyin 封包的匯入（design §20.10）
final class PackageImportTests: ShiyinTestCase {
    /// 沒帶錄音的封包匯入到一半失敗：清理時不能動錄音資料夾。這種封包建出來的會議 audioFile 是空的，audioURL 就是整個 audio/，
    /// 3.0 起的清理照著刪，別場的錄音會全部不見
    func testFailedImportWithoutAudioKeepsTheAudioFolder() throws {
        let db = try makeDatabase()
        let source = try insertMeeting(db)
        let bundle = ExportBundle(meeting: try XCTUnwrap(db.meeting(source)), segments: [], speakers: [:],
                                  bookmarks: [Bookmark(meetingId: source, time: 1, label: "重點")], notes: nil)
        let file = Self.home.appendingPathComponent("content-\(UUID().uuidString).shiyin")
        try MeetingPackage.export(bundle, to: file, includeAudio: false)
        try FileManager.default.createDirectory(at: Paths.audioDir, withIntermediateDirectories: true)
        let other = Paths.audioDir.appendingPathComponent("other-\(UUID().uuidString).m4a")
        try Data("別場的錄音".utf8).write(to: other)
        defer { try? FileManager.default.removeItem(at: other) }
        // 讓匯入在寫重點標記時失敗
        try db.pool.write { try $0.execute(sql: "CREATE TRIGGER stop BEFORE INSERT ON bookmarks BEGIN SELECT RAISE(ABORT, 'stop'); END") }
        let before = try db.meetingsIncludingTrash().count
        XCTAssertThrowsError(try MeetingPackage.importPackage(file, db: db))
        XCTAssertTrue(FileManager.default.fileExists(atPath: other.path))
        XCTAssertEqual(try db.meetingsIncludingTrash().count, before)
    }
}
