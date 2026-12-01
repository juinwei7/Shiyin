import AVFoundation
import XCTest
@testable import Shiyin

/// 雲端紀錄的本機資料（design §117.2～§117.4、R144）：trigger 標要上傳、套用別台的版本不留標記、衝突、刪除、錄音轉 AAC
final class CloudRecordsTests: ShiyinTestCase {
    private let account = "http://127.0.0.1:8791 it@example.com"

    private func synced(_ db: AppDatabase, _ id: Int64) throws {
        try db.markCloudSynced(id, account: account, cloudId: UUID().uuidString.lowercased(), revision: 1, audioSha: nil, audioLocal: nil)
    }

    func testTriggersMarkRealChangesOnly() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        // 還沒算進哪個帳號：改了也不標
        try db.renameSpeaker(id, idx: 1, name: "Amy")
        XCTAssertEqual(try db.cloudMeeting(id)?.dirty, 0)
        try synced(db, id)
        XCTAssertEqual(try db.cloudMeeting(id)?.dirty, 0)

        // 整列寫回、值沒變：不算改過（GRDB 的 update 會寫所有欄位）
        var meeting = try XCTUnwrap(db.meeting(id))
        try db.updateMeeting(meeting)
        XCTAssertEqual(try db.cloudMeeting(id)?.dirty, 0)
        // 標題、段落、說話者、重點、筆記改了：標成要上傳
        meeting.title = "新標題"
        try db.updateMeeting(meeting)
        XCTAssertEqual(try db.cloudMeeting(id)?.dirty, 1)
        for change in [
            { try db.saveTranscript(id, segments: [Segment(meetingId: id, seq: 0, start: 0, end: 2, text: "大家好", lowConfidence: false, kind: "final")], duration: 2, speakerCount: 1) },
            { try db.renameSpeaker(id, idx: 1, name: "Bob") },
            { try db.addBookmark(id, time: 1, label: "重點") },
            { try db.updateUserNotes(id, "我的筆記") },
            { try db.setFolder([id], folderId: try db.createFolder("專案 A")) },
            { try db.setTrashed(id, true) },
        ] {
            try synced(db, id)
            try change()
            XCTAssertEqual(try db.cloudMeeting(id)?.dirty, 1)
        }
        // 錄音中的即時段落不算
        try synced(db, id)
        try db.appendLiveSegment(id, start: 3, end: 4, text: "即時")
        XCTAssertEqual(try db.cloudMeeting(id)?.dirty, 0)
        // 不同步的會議（空字串）不標
        try db.excludeFromCloud(id)
        meeting = try XCTUnwrap(db.meeting(id))
        meeting.title = "又改了"
        try db.updateMeeting(meeting)
        XCTAssertEqual(try db.cloudMeeting(id)?.dirty, 0)
    }

    func testUploadInFlightKeepsLaterEdits() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        try db.addToCloud(id, account: account)
        let (cloudId, base) = try db.beginCloudUpload(id)
        XCTAssertEqual(base, 0)
        XCTAssertEqual(try db.cloudMeeting(id)?.dirty, 2)
        // 上傳中又改了：傳完不能當成同步好
        try db.updateUserNotes(id, "上傳中寫的")
        try db.finishCloudUpload(id, revision: 1, audioSha: nil, audioLocal: nil)
        XCTAssertEqual(try db.cloudMeeting(id)?.dirty, 1)
        XCTAssertEqual(try db.cloudMeeting(id)?.cloudId, cloudId)
        // 沒再改：傳完就是同步好
        _ = try db.beginCloudUpload(id)
        try db.finishCloudUpload(id, revision: 2, audioSha: nil, audioLocal: nil)
        XCTAssertEqual(try db.cloudMeeting(id)?.dirty, 0)
        XCTAssertEqual(try db.cloudMeeting(id)?.revision, 2)
    }

    func testConflictAndDeletes() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        try db.addToCloud(id, account: account)
        _ = try db.beginCloudUpload(id)
        try db.setCloudConflict(id, remoteRevision: 5)
        let cloud = try XCTUnwrap(db.cloudMeeting(id))
        XCTAssertEqual(cloud.conflict, 5)
        XCTAssertEqual(cloud.dirty, 1)
        XCTAssertEqual(try db.cloudMeetingsToPush(account), [])   // 衝突的不上傳
        try db.keepLocalVersion(id, remoteRevision: 5)
        XCTAssertEqual(try db.cloudMeetingsToPush(account), [id])
        XCTAssertEqual(try db.cloudMeeting(id)?.revision, 5)

        // 永久刪除：記下要通知雲端（版本是上次同步的）；還沒上傳過的不記
        try db.finishCloudUpload(id, revision: 6, audioSha: nil, audioLocal: nil)
        try db.deleteMeeting(id)
        let deletes = try db.cloudDeletes(account)
        XCTAssertEqual(deletes.map(\.baseRevision), [6])
        try db.removeCloudDelete(account, cloudId: deletes[0].cloudId)
        let fresh = try insertMeeting(db)
        try db.addToCloud(fresh, account: account)
        try db.deleteMeeting(fresh)
        XCTAssertTrue(try db.cloudDeletes(account).isEmpty)
    }

    func testAssignOnlyMeetingsAfterEnabling() throws {
        let db = try makeDatabase()
        let old = try insertMeeting(db, title: "舊的")
        try db.enableCloud(account, since: "2999-01-01T00:00:00Z")
        XCTAssertEqual(try db.assignCloudMeetings(account, since: "2999-01-01T00:00:00Z"), 0)
        try db.enableCloud(account, since: nil)
        let state = try XCTUnwrap(db.cloudState(account))
        XCTAssertTrue(state.enabled)
        XCTAssertEqual(try db.assignCloudMeetings(account, since: state.enabledAt!), 1)
        XCTAssertEqual(try db.cloudMeeting(old)?.account, account)
        XCTAssertEqual(try db.cloudMeeting(old)?.dirty, 1)
        try db.disableCloud(account)
        XCTAssertFalse(try XCTUnwrap(db.cloudState(account)).enabled)
    }

    @MainActor func testApplyingAnotherDevicesVersionLeavesNothingToUpload() throws {
        let db = try makeDatabase()
        // 別台的版本：封包（不帶錄音）
        let source = try insertMeeting(db, title: "來源")
        var meeting = try XCTUnwrap(db.meeting(source))
        meeting.title = "別台改的標題"
        meeting.userNotes = "別台的筆記"
        try db.updateMeeting(meeting)
        try db.saveTranscript(source, segments: [
            Segment(meetingId: source, seq: 0, start: 0, end: 2, text: "第一句", lowConfidence: false, speaker: 1, kind: "final"),
            Segment(meetingId: source, seq: 1, start: 2, end: 4, text: "第二句", lowConfidence: false, speaker: 2, kind: "final"),
        ], duration: 4, speakerCount: 2)
        try db.renameSpeaker(source, idx: 2, name: "Bob")
        try db.addBookmark(source, time: 3, label: "決議")
        let bundle = ExportBundle(meeting: try XCTUnwrap(db.meeting(source)), segments: try db.segments(source),
                                  speakers: Dictionary(uniqueKeysWithValues: try db.speakers(source).map { ($0.idx, $0.name) }),
                                  bookmarks: try db.bookmarks(source), notes: nil)
        let file = Self.home.appendingPathComponent("content-\(UUID().uuidString).shiyin")
        try MeetingPackage.export(bundle, to: file, includeAudio: false)

        // 這台的那一場：舊的內容，已經同步過
        let target = try insertMeeting(db, title: "這台的")
        try db.saveTranscript(target, segments: [Segment(meetingId: target, seq: 0, start: 0, end: 1, text: "舊的", lowConfidence: false, kind: "final")], duration: 1, speakerCount: 1)
        try db.addBookmark(target, time: 0.5, label: "舊的重點")
        try synced(db, target)
        try MeetingPackage.apply(file, into: target, db: db)
        try db.markCloudSynced(target, account: account, cloudId: "x", revision: 2, audioSha: nil, audioLocal: nil)

        let applied = try XCTUnwrap(db.meeting(target))
        XCTAssertEqual(applied.title, "別台改的標題")
        XCTAssertEqual(applied.userNotes, "別台的筆記")
        XCTAssertEqual(try db.segments(target).map(\.text), ["第一句", "第二句"])
        XCTAssertEqual(try db.speakers(target).first { $0.idx == 2 }?.name, "Bob")
        XCTAssertEqual(try db.bookmarks(target).map(\.label), ["決議"])
        XCTAssertEqual(try db.cloudMeeting(target)?.dirty, 0)
        XCTAssertEqual(try db.cloudMeeting(target)?.revision, 2)
    }

    @MainActor func testApplyIsOneTransaction() throws {
        let db = try makeDatabase()
        let source = try insertMeeting(db, title: "來源")
        var meeting = try XCTUnwrap(db.meeting(source))
        meeting.title = "別台的標題"
        try db.updateMeeting(meeting)
        try db.saveTranscript(source, segments: [Segment(meetingId: source, seq: 0, start: 0, end: 2, text: "別台的第一句", lowConfidence: false, kind: "final")],
                              duration: 2, speakerCount: 1)
        let bundle = ExportBundle(meeting: try XCTUnwrap(db.meeting(source)), segments: try db.segments(source),
                                  speakers: [:], bookmarks: [], notes: nil)
        let file = Self.home.appendingPathComponent("content-\(UUID().uuidString).shiyin")
        try MeetingPackage.export(bundle, to: file, includeAudio: false)

        let target = try insertMeeting(db, title: "這台的")
        try db.saveTranscript(target, segments: [Segment(meetingId: target, seq: 0, start: 0, end: 1, text: "這台的", lowConfidence: false, kind: "final")],
                              duration: 1, speakerCount: 1)
        try synced(db, target)
        let before = try db.cloudMeeting(target)
        let beforeMeeting = try db.meeting(target)
        // 最後一步（記雲端的版本）失敗：整個退回，不會變成套用一半、被當成這台改過（design §117.3）
        XCTAssertThrowsError(try MeetingPackage.apply(file, into: target, db: db) { throw CocoaError(.userCancelled) })
        XCTAssertEqual(try db.meeting(target)?.title, beforeMeeting?.title)
        XCTAssertEqual(try db.segments(target).map(\.text), ["這台的"])
        XCTAssertEqual(try db.cloudMeeting(target), before)
        // 成功：內容和雲端的版本在同一個交易裡
        try MeetingPackage.apply(file, into: target, db: db) {
            try db.markCloudSynced(target, account: self.account, cloudId: "x", revision: 3, audioSha: nil, audioLocal: nil)
        }
        XCTAssertEqual(try db.meeting(target)?.title, "別台的標題")
        XCTAssertEqual(try db.segments(target).map(\.text), ["別台的第一句"])
        XCTAssertEqual(try db.cloudMeeting(target)?.dirty, 0)
        XCTAssertEqual(try db.cloudMeeting(target)?.revision, 3)
        // 交易外面照常各自一個交易
        try db.updateUserNotes(target, "之後改的")
        XCTAssertEqual(try db.cloudMeeting(target)?.dirty, 1)
    }

    func testAudioIsEncodedSmall() async throws {
        // 10 秒、16 kHz 的雙聲道 WAV → AAC：長度一樣、比原本小很多
        let wav = Self.home.appendingPathComponent("tone-\(UUID().uuidString).wav")
        let format = try XCTUnwrap(AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: 16_000, channels: 2, interleaved: false))
        let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 160_000))
        buffer.frameLength = 160_000
        for c in 0..<2 { for i in 0..<160_000 { buffer.floatChannelData![c][i] = 0.3 * sin(Float(i) * (c == 0 ? 0.05 : 0.08)) } }
        do {
            let file = try AVAudioFile(forWriting: wav, settings: [AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: 16_000, AVNumberOfChannelsKey: 2,
                                                                  AVLinearPCMBitDepthKey: 16, AVLinearPCMIsFloatKey: false])
            try file.write(from: buffer)
        }
        let encoded = try await CloudAudio.encode(wav, to: Self.home.appendingPathComponent("tone-\(UUID().uuidString).m4a"))
        XCTAssertEqual(encoded.channels, 2)
        let wavBytes = Int64(try XCTUnwrap(wav.resourceValues(forKeys: [.fileSizeKey]).fileSize))
        XCTAssertLessThan(encoded.bytes, wavBytes / 4)
        XCTAssertEqual(encoded.sha256.count, 64)
        let duration = try await AVURLAsset(url: encoded.url).load(.duration).seconds
        XCTAssertEqual(duration, 10, accuracy: 0.2)
    }
}
