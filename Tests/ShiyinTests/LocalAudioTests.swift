import GRDB
import XCTest
import AVFoundation
@testable import Shiyin

/// 本機只留最近的錄音（R152、design §127）：哪些可以移走、移走時不標成要上傳、要聽時改回等著下載、最後用到的時間
final class LocalAudioTests: ShiyinTestCase {
    private let account = "http://127.0.0.1:8791 it@example.com"
    private let icloud = "icloud someone"
    private let signature = "597137:1796399593"
    private let now = Date(timeIntervalSince1970: 1_796_400_000)   // 2026-12-04
    private var cutoff: Date { now.addingTimeInterval(-7 * 86_400) }

    /// 一場 20 天前的會議，有錄音、已經傳到雲端（雲端記的就是這個簽章）
    private func oldSyncedMeeting(_ db: AppDatabase) throws -> Int64 {
        let id = try insertMeeting(db)
        var meeting = try XCTUnwrap(db.meeting(id))
        meeting.audioFile = "\(id).m4a"
        meeting.meetingDate = "2026-11-14"
        meeting.createdAt = "2026-11-14T02:00:00Z"
        try db.updateMeeting(meeting)
        try db.markCloudSynced(id, account: account, cloudId: UUID().uuidString.lowercased(), revision: 1, audioSha: "sha", audioLocal: signature)
        return id
    }

    func testCandidatesNeedEveryRemoteToHaveThisRecording() throws {
        let db = try makeDatabase()
        let id = try oldSyncedMeeting(db)
        XCTAssertEqual(try db.offloadCandidates(before: cutoff).map(\.meeting.id), [id])
        XCTAssertEqual(try db.offloadCandidates(before: cutoff).first?.signature, signature)

        // 另一邊（iCloud）還沒傳上去：不能移走
        try db.markCloudSynced(id, account: icloud, cloudId: "i", revision: 1, audioSha: nil, audioLocal: nil)
        XCTAssertTrue(try db.offloadCandidates(before: cutoff).isEmpty)
        // 兩邊都有同一份：可以
        try db.markCloudSynced(id, account: icloud, cloudId: "i", revision: 1, audioSha: "sha", audioLocal: signature)
        XCTAssertEqual(try db.offloadCandidates(before: cutoff).count, 1)
        // 一邊記的是別的檔（錄音換過還沒傳）：不能
        try db.markCloudSynced(id, account: icloud, cloudId: "i", revision: 1, audioSha: "sha", audioLocal: "1:2")
        XCTAssertTrue(try db.offloadCandidates(before: cutoff).isEmpty)
        try db.markCloudSynced(id, account: icloud, cloudId: "i", revision: 1, audioSha: "sha", audioLocal: signature)

        // 改過還沒上傳：不能
        try db.renameSpeaker(id, idx: 1, name: "Amy")
        XCTAssertTrue(try db.offloadCandidates(before: cutoff).isEmpty)
    }

    func testCandidatesWaitForDaysSinceMeetingAndLastUse() throws {
        let db = try makeDatabase()
        let id = try oldSyncedMeeting(db)
        // 會議還在天數內
        XCTAssertTrue(try db.offloadCandidates(before: DateText.date("2026-11-10")!).isEmpty)
        // 最近聽過
        try db.touchAudio(id, now: now.addingTimeInterval(-86_400))
        XCTAssertTrue(try db.offloadCandidates(before: cutoff).isEmpty)
        XCTAssertEqual(try db.offloadCandidates(before: now).map(\.meeting.id), [id])
    }

    /// 錄音檔在同一個交易裡刪：刪不掉時整筆退回，資料庫照舊記著這個檔（5.7.0 發布前的 code review）；刪得掉時檔案沒了
    func testOffloadRemovesTheFileOrRollsBack() throws {
        let db = try makeDatabase()
        let id = try oldSyncedMeeting(db)
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("offload-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: dir.path); try? FileManager.default.removeItem(at: dir) }
        let file = dir.appendingPathComponent("audio.wav")
        try Data("x".utf8).write(to: file)
        try FileManager.default.setAttributes([.posixPermissions: 0o555], ofItemAtPath: dir.path)
        XCTAssertThrowsError(try db.setCloudAudioOffloaded(id, signature: signature, removing: file))
        XCTAssertNotEqual(try db.meeting(id)?.audioFile, "")
        XCTAssertFalse(try XCTUnwrap(db.cloudMeeting(id, account: account)).audioOffloaded)
        XCTAssertTrue(FileManager.default.fileExists(atPath: file.path))

        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: dir.path)
        XCTAssertTrue(try db.setCloudAudioOffloaded(id, signature: signature, removing: file))
        XCTAssertEqual(try db.meeting(id)?.audioFile, "")
        XCTAssertFalse(FileManager.default.fileExists(atPath: file.path))
    }

    func testOffloadKeepsTheCloudVersionAndDoesNotUpload() throws {
        let db = try makeDatabase()
        let id = try oldSyncedMeeting(db)
        try db.setCloudVersion(id, "v1", editedAt: "2026-11-14T03:00:00Z")
        XCTAssertFalse(try db.setCloudAudioOffloaded(id, signature: "1:2"), "簽章不對不動")
        XCTAssertTrue(try db.setCloudAudioOffloaded(id, signature: signature))

        XCTAssertEqual(try db.meeting(id)?.audioFile, "")
        let link = try XCTUnwrap(db.cloudMeeting(id, account: account))
        XCTAssertEqual(link.dirty, 0)
        XCTAssertTrue(link.audioOffloaded)
        XCTAssertEqual(link.audioSha, "sha")
        XCTAssertEqual(try db.cloudVersion(id), "v1")
        XCTAssertEqual(try db.cloudEditedAt(id), "2026-11-14T03:00:00Z")
        XCTAssertTrue(try db.audioInCloud(id))
        XCTAssertEqual(try db.offloadedMeetings().map(\.id), [id])
        XCTAssertTrue(try db.offloadCandidates(before: cutoff).isEmpty, "已經移走的不再算")

        // 要聽了：改成等著下載（背景下載會拉回來）；再按一次沒有要改的
        XCTAssertTrue(try db.requestCloudAudio([id]))
        XCTAssertTrue(try XCTUnwrap(db.cloudMeeting(id, account: account)).audioPending)
        XCTAssertTrue(try db.audioInCloud(id))
        XCTAssertFalse(try db.requestCloudAudio([id]))
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 0)
    }

    /// 啟動時會永久刪除的空會議（design §20.6）：錄音移到雲端、照公司規定刪掉的不能算進來，當掉時留下任何內容的也不算
    /// （2026-12-22 code review：原本只看沒有錄音檔，重開拾音會刪掉整場、連雲端那份）
    func testOnlyTrulyEmptyRecordingsAreDeletedAtLaunch() throws {
        let db = try makeDatabase()
        func recorded(_ change: (inout Meeting) -> Void = { _ in }) throws -> Int64 {
            var meeting = Meeting(meetingDate: "2026-11-14", sourceFilename: "錄音", templateId: "general", source: "recording")
            change(&meeting)
            return try XCTUnwrap(db.insertMeeting(meeting, audioExtension: nil).id)
        }
        let empty = try recorded()
        XCTAssertEqual(try db.emptyRecordingMeetings(), [empty])
        XCTAssertEqual(try db.unfinishedRecordings(), [empty])

        // 錄完、錄音移到雲端（R152）
        let offloaded = try recorded { $0.durationSeconds = 600; $0.createdAt = "2026-11-14T02:00:00Z" }
        var meeting = try XCTUnwrap(db.meeting(offloaded))
        meeting.audioFile = "\(offloaded).m4a"
        try db.updateMeeting(meeting)
        try db.markCloudSynced(offloaded, account: account, cloudId: "c", revision: 1, audioSha: "sha", audioLocal: signature)
        XCTAssertTrue(try db.setCloudAudioOffloaded(offloaded, signature: signature))
        // 照公司規定刪掉錄音（R142.2）
        let cleared = try recorded { $0.durationSeconds = 600 }
        try db.clearAudio(cleared)
        // 以前復原的錄音沒寫長度，一直沒轉錄成功、錄音又照規定刪掉的
        let unknown = try recorded()
        var recovered = try XCTUnwrap(db.meeting(unknown))
        recovered.audioFile = "\(unknown).wav"
        try db.updateMeeting(recovered)
        try db.clearAudio(unknown)
        XCTAssertFalse(try XCTUnwrap(db.meeting(unknown)).isUnfinishedRecording)
        // 當掉時留下筆記、標記、即時逐字稿的
        _ = try recorded { $0.userNotes = "[00:10] 重點" }
        let bookmarked = try recorded()
        try db.pool.write { try $0.execute(sql: "INSERT INTO bookmarks (meeting_id, time, label) VALUES (?, 1, '')", arguments: [bookmarked]) }
        let spoken = try recorded()
        try db.pool.write { try $0.execute(sql: "INSERT INTO segments (meeting_id, seq, start, end, text, kind) VALUES (?, 0, 0, 1, '你好', 'live')", arguments: [spoken]) }
        // 長度沒寫到、但雲端有這一場
        let linked = try recorded()
        try db.markCloudSynced(linked, account: account, cloudId: "d", revision: 1, audioSha: nil, audioLocal: nil)
        XCTAssertEqual(try db.emptyRecordingMeetings(), [empty])
        // 啟動時看錄音檔是不是只差寫進資料庫的：有筆記、標記的也算，錄完的（移到雲端、清掉錄音）不算
        let unfinished = try db.unfinishedRecordings()
        XCTAssertTrue(Set([empty, bookmarked, spoken]).isSubset(of: unfinished))
        XCTAssertFalse(unfinished.contains(offloaded) || unfinished.contains(cleared))

        XCTAssertTrue(try XCTUnwrap(db.meeting(empty)).isUnfinishedRecording)
        XCTAssertFalse(try XCTUnwrap(db.meeting(offloaded)).isUnfinishedRecording, "AI 工具讀得到、資料保留照樣處理")
        XCTAssertFalse(try XCTUnwrap(db.meeting(cleared)).isUnfinishedRecording)
    }

    /// 復原的錄音照檔案算長度（當掉時標頭寫的是 0）；不寫的話，錄音照公司規定刪掉後會被當成錄到一半的空會議
    func testRepairedRecordingReportsItsLength() throws {
        var wav = Data("RIFF".utf8) + Data(count: 4) + Data("WAVEfmt ".utf8)
        func append<T: FixedWidthInteger>(_ value: T) { withUnsafeBytes(of: value.littleEndian) { wav.append(contentsOf: $0) } }
        append(UInt32(16)); append(UInt16(1)); append(UInt16(1)); append(UInt32(16000)); append(UInt32(32000)); append(UInt16(2)); append(UInt16(16))
        wav += Data("data".utf8) + Data(count: 4) + Data(count: 32000 * 3)
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("\(UUID().uuidString).wav")
        defer { try? FileManager.default.removeItem(at: file) }
        try wav.write(to: file)
        XCTAssertEqual(try WAVRepair.repair(file), 3)
        XCTAssertEqual(try AVAudioFile(forReading: file).length, 48000)
    }

    func testTouchAudioWritesAtMostOncePerDay() throws {
        let db = try makeDatabase()
        let id = try oldSyncedMeeting(db)
        try db.touchAudio(id, now: now)
        try db.touchAudio(id, now: now.addingTimeInterval(3600))
        let used = try db.pool.read { try String.fetchOne($0, sql: "SELECT audio_used_at FROM meetings WHERE id = ?", arguments: [id]) }
        XCTAssertEqual(used, now.ISO8601Format())
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 0, "用到錄音不算改了會議")
    }
}
