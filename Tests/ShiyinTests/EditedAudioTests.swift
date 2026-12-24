import XCTest
@testable import Shiyin

/// 編輯會議、還原換錄音檔（R107.13、design §81.3）：換到一半被關掉，原始錄音也留著
@MainActor
final class EditedAudioTests: ShiyinTestCase {
    private var db: AppDatabase!

    override func setUp() async throws {
        try? FileManager.default.removeItem(at: Paths.audioDir)
        try FileManager.default.createDirectory(at: Paths.editsAudioDir, withIntermediateDirectories: true)
        db = try makeDatabase()
    }

    private func recorded(_ content: String?) throws -> Meeting {
        let meeting = try db.insertMeeting(Meeting(meetingDate: "2026-12-01", sourceFilename: "測試", templateId: "general", source: "import"),
                                           audioExtension: content == nil ? nil : "wav")
        if let content { try write(content, to: meeting.audioURL) }
        return meeting
    }

    private func edit(_ meeting: Meeting) throws -> Meeting {
        _ = try db.applyEdit(meeting.id!, plan: EditPlan(pieces: [.init(meetingId: meeting.id!, start: 0, end: 30)]), cut: nil, splitTitle: "", audioExtension: "wav")
        return try XCTUnwrap(try db.meeting(meeting.id!))
    }

    private func composed(_ content: String) throws -> URL {
        let url = Self.home.appendingPathComponent("\(UUID().uuidString).wav")
        try write(content, to: url)
        return url
    }

    private func write(_ content: String, to url: URL) throws { try Data(content.utf8).write(to: url) }
    private func read(_ url: URL) -> String? { (try? Data(contentsOf: url)).map { String(decoding: $0, as: UTF8.self) } }
    private func kept(_ name: String) -> URL { Paths.editsAudioDir.appendingPathComponent(name) }

    /// 資料庫改了、還沒搬就被關掉：原始錄音還在原位、audio/edits/ 沒有。再編輯時收進去，不能當成編輯過的刪掉
    func testNextEditKeepsTheOriginalLeftInPlace() throws {
        let meeting = try edit(try recorded("original")), name = meeting.audioFile
        try AppModel.replaceAudio(db, meeting, with: try composed("second"), firstEdit: false)
        XCTAssertEqual(read(kept(name)), "original")
        XCTAssertEqual(read(meeting.audioURL), "second")
        // 平常再編輯：編輯前的還在，舊的直接刪
        try AppModel.replaceAudio(db, meeting, with: try composed("third"), firstEdit: false)
        XCTAssertEqual(read(kept(name)), "original")
        XCTAssertEqual(read(meeting.audioURL), "third")
    }

    /// 原本就沒有錄音（合併進來才有）：沒有原始錄音要留，不會在 audio/edits/ 留下東西
    func testNothingIsKeptWithoutAnOriginal() throws {
        let meeting = try edit(try recorded(nil))
        try write("merged", to: meeting.audioURL)
        try AppModel.replaceAudio(db, meeting, with: try composed("second"), firstEdit: false)
        XCTAssertNil(read(kept(meeting.audioFile)))
        XCTAssertEqual(read(meeting.audioURL), "second")
    }

    /// 清掉過期的時候：還原到一半沒搬回去的放回原位，現在的錄音還在就兩份都留；會議永久刪除了才刪
    func testPurgeKeepsTheOriginalsOfMeetingsThatStillExist() throws {
        let interrupted = try recorded("edited"), both = try recorded("edited")
        try FileManager.default.removeItem(at: interrupted.audioURL)
        for name in [interrupted.audioFile, both.audioFile] { try write("original", to: kept(name)) }
        try write("gone", to: kept("999.m4a"))
        AppModel.purgeExpiredEdits(db)
        XCTAssertEqual(read(interrupted.audioURL), "original")
        XCTAssertNil(read(kept(interrupted.audioFile)))
        XCTAssertEqual(read(both.audioURL), "edited")
        XCTAssertEqual(read(kept(both.audioFile)), "original")
        XCTAssertNil(read(kept("999.m4a")))

        // 編輯過的：30 天內留著，過了連快照一起刪
        let edited = try edit(try recorded("current"))
        try write("before", to: kept(edited.audioFile))
        AppModel.purgeExpiredEdits(db)
        XCTAssertEqual(read(kept(edited.audioFile)), "before")
        #if DEBUG
        try db.ageEdit(edited.id!, days: 31)
        AppModel.purgeExpiredEdits(db)
        XCTAssertNil(read(kept(edited.audioFile)))
        XCTAssertNil(try db.editRecord(edited.id!))
        XCTAssertEqual(read(edited.audioURL), "current")
        #endif
    }

    /// 公司的保留規定（R142.2、design §114.3）：到期的連編輯前的錄音一起刪，錄音只留在雲端的（這台沒有現在的錄音）也是；正在編輯的不動
    func testCompanyRetentionRemovesTheOriginalToo() throws {
        let policy = EnterpriseServer.DeviceRetention(audioDays: 7, meetingDays: nil)
        var ids: [Int64] = []
        for offloaded in [false, true, false] {
            let meeting = try edit(try recorded("原本的"))
            try write("剪過的", to: meeting.audioURL)
            try write("原本的", to: kept("\(meeting.id!).wav"))
            if offloaded {
                try FileManager.default.removeItem(at: meeting.audioURL)
                try db.pool.write { try $0.execute(sql: "UPDATE meetings SET audio_file = '' WHERE id = ?", arguments: [meeting.id]) }
            }
            ids.append(meeting.id!)
        }
        let busy = ids[2]
        let result = try CompanyPolicy.applyRetention(db: db, policy: policy, skip: [busy], now: Date(timeIntervalSince1970: 1_800_000_000))
        XCTAssertEqual(result.audioRemoved.sorted(), Array(ids.prefix(2)))
        for id in ids.prefix(2) {
            XCTAssertNil(try db.editRecord(id))
            XCTAssertEqual(try db.meeting(id)?.audioFile, "")
            XCTAssertNil(read(kept("\(id).wav")))
        }
        XCTAssertEqual(read(kept("\(busy).wav")), "原本的")
        XCTAssertNotNil(try db.editRecord(busy))
        // 沒有錄音、也沒編輯過的不算
        XCTAssertEqual(try CompanyPolicy.applyRetention(db: db, policy: policy, skip: [busy], now: Date(timeIntervalSince1970: 1_800_000_000)).audioRemoved, [])
    }
}
