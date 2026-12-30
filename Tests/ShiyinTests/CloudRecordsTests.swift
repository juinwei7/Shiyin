import AVFoundation
import CloudKit
import GRDB
import XCTest
@testable import Shiyin

/// 雲端紀錄的本機資料（design §117.2～§117.4、R144）：trigger 標要上傳、套用別台的版本不留標記、兩台都改了、刪除、錄音轉 AAC
final class CloudRecordsTests: ShiyinTestCase {
    private let account = "http://127.0.0.1:8791 it@example.com"

    private func synced(_ db: AppDatabase, _ id: Int64) throws {
        try db.markCloudSynced(id, account: account, cloudId: UUID().uuidString.lowercased(), revision: 1, audioSha: nil, audioLocal: nil)
    }

    func testTriggersMarkRealChangesOnly() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        // 還沒算進哪個帳號：改了也不標、內容版本也不換（沒同步的不動，標準答案才固定）
        try db.renameSpeaker(id, idx: 1, name: "Amy")
        XCTAssertNil(try db.cloudMeeting(id, account: account))
        XCTAssertNil(try db.cloudVersion(id))
        try synced(db, id)
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 0)

        // 整列寫回、值沒變：不算改過（GRDB 的 update 會寫所有欄位）
        var meeting = try XCTUnwrap(db.meeting(id))
        try db.updateMeeting(meeting)
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 0)
        // 標題、段落、說話者、重點、筆記改了：標成要上傳
        meeting.title = "新標題"
        try db.updateMeeting(meeting)
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 1)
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
            XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 1)
        }
        // 錄音中的即時段落不算
        try synced(db, id)
        try db.appendLiveSegment(id, start: 3, end: 4, text: "即時")
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 0)
        // 不再同步這場：沒有 link、之後打開「全部存上去」也不會放上去
        try db.excludeFromCloud(id)
        meeting = try XCTUnwrap(db.meeting(id))
        meeting.title = "又改了"
        try db.updateMeeting(meeting)
        XCTAssertNil(try db.cloudMeeting(id, account: account))
        XCTAssertEqual(try db.assignCloudMeetings("icloud someone", since: "0000"), 0)
    }

    func testUploadInFlightKeepsLaterEdits() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        try db.addToCloud(id, account: account)
        let (cloudId, base) = try db.beginCloudUpload(id, account: account)
        XCTAssertEqual(base, 0)
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 2)
        // 上傳中又改了：傳完不能當成同步好
        try db.updateUserNotes(id, "上傳中寫的")
        try db.finishCloudUpload(id, account: account, revision: 1, audioSha: nil, audioLocal: nil, started: nil)
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 1)
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.cloudId, cloudId)
        // 沒再改：傳完就是同步好
        _ = try db.beginCloudUpload(id, account: account)
        try db.finishCloudUpload(id, account: account, revision: 2, audioSha: nil, audioLocal: nil, started: nil)
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 0)
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.revision, 2)
    }

    func testKeepLocalAndDeletes() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        try db.addToCloud(id, account: account)
        _ = try db.beginCloudUpload(id, account: account)
        // 上傳到一半 app 被關掉（還標著上傳中）：下一輪開始時改回要上傳，別的帳號的不動
        XCTAssertEqual(try db.cloudMeetingsToPush(account), [])
        try db.restartCloudUploads("別的帳號")
        XCTAssertEqual(try db.cloudMeetingsToPush(account), [])
        try db.restartCloudUploads(account)
        XCTAssertEqual(try db.cloudMeetingsToPush(account), [id])
        _ = try db.beginCloudUpload(id, account: account)
        try db.failCloudUpload(id, account: account)
        // 兩台都改了、這台的比較晚：版本記成雲端的、維持要上傳
        try db.keepLocalVersion(id, account: account, remoteRevision: 5, remoteAudioSha: nil)
        XCTAssertEqual(try db.cloudMeetingsToPush(account), [id])
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.revision, 5)
        // 雲端的錄音也換過了（別台編輯過）：這台的錄音要一起重傳；沒換就沿用
        try db.finishCloudUpload(id, account: account, revision: 5, audioSha: "sha", audioLocal: "1:2", started: nil)
        try db.keepLocalVersion(id, account: account, remoteRevision: 6, remoteAudioSha: "sha")
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.audioLocal, "1:2")
        try db.keepLocalVersion(id, account: account, remoteRevision: 7, remoteAudioSha: "trimmed")
        XCTAssertNil(try db.cloudMeeting(id, account: account)?.audioLocal)
        // 記下雲端現在的錄音是哪一份：這台沒有錄音可以傳時沿用它，不會變成沒有錄音
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.audioSha, "trimmed")

        // 永久刪除：記下要通知雲端（版本是上次同步的）；還沒上傳過的不記
        try db.finishCloudUpload(id, account: account, revision: 6, audioSha: nil, audioLocal: nil, started: nil)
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
        XCTAssertEqual(try db.unassignedMeetings(account).count, 0)
        XCTAssertEqual(try db.cloudMeeting(old, account: account)?.dirty, 1)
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
        XCTAssertEqual(try db.cloudMeeting(target, account: account)?.dirty, 0)
        XCTAssertEqual(try db.cloudMeeting(target, account: account)?.revision, 2)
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
        let before = try db.cloudMeeting(target, account: account)
        let beforeMeeting = try db.meeting(target)
        // 最後一步（記雲端的版本）失敗：整個退回，不會變成套用一半、被當成這台改過（design §117.3）
        XCTAssertThrowsError(try MeetingPackage.apply(file, into: target, db: db, also: { _ in throw CocoaError(.userCancelled) }))
        XCTAssertEqual(try db.meeting(target)?.title, beforeMeeting?.title)
        XCTAssertEqual(try db.segments(target).map(\.text), ["這台的"])
        XCTAssertEqual(try db.cloudMeeting(target, account: account), before)
        // 成功：內容和雲端的版本在同一個交易裡
        try MeetingPackage.apply(file, into: target, db: db, also: { _ in
            try db.markCloudSynced(target, account: self.account, cloudId: "x", revision: 3, audioSha: nil, audioLocal: nil)
        })
        XCTAssertEqual(try db.meeting(target)?.title, "別台的標題")
        XCTAssertEqual(try db.segments(target).map(\.text), ["別台的第一句"])
        XCTAssertEqual(try db.cloudMeeting(target, account: account)?.dirty, 0)
        XCTAssertEqual(try db.cloudMeeting(target, account: account)?.revision, 3)
        // 交易外面照常各自一個交易
        try db.updateUserNotes(target, "之後改的")
        XCTAssertEqual(try db.cloudMeeting(target, account: account)?.dirty, 1)
    }

    /// 別台改了會議語言（design §138.3）：套用時當成選過的（manual）、清掉偵測前的語言，會議頁不會出現「這場聽起來是…／改回…」；
    /// 語言一樣就不動（這台整場確認換的語言、提示照舊）
    @MainActor func testApplyingAnotherLanguageCountsAsChosen() throws {
        let db = try makeDatabase()
        func package(_ language: MeetingLanguage) throws -> URL {
            let source = try insertMeeting(db, title: "別台的")
            try db.setLanguage(source, language, source: .detected, detectedFrom: .zh)
            let bundle = ExportBundle(meeting: try XCTUnwrap(db.meeting(source)), segments: [], speakers: [:], bookmarks: [], notes: nil)
            let file = Self.home.appendingPathComponent("content-\(UUID().uuidString).shiyin")
            try MeetingPackage.export(bundle, to: file, includeAudio: false)
            return file
        }
        func state(_ id: Int64) throws -> [String?] {
            let meeting = try XCTUnwrap(db.meeting(id))
            return [meeting.language, meeting.languageSource, meeting.detectedFrom]
        }
        // 這台的整場確認把中文換成英文
        let target = try insertMeeting(db, title: "這台的")
        try db.setLanguage(target, .en, source: .detected, detectedFrom: .zh)
        // 別台也是英文（只改了別的地方）：語言、提示都照舊
        try MeetingPackage.apply(try package(.en), into: target, db: db)
        XCTAssertEqual(try state(target), ["en", "detected", "zh"])
        // 別台按了「改回中文」：中文、選過的，不會變成「這場聽起來是中文，已經用中文轉錄／改回中文」
        try MeetingPackage.apply(try package(.zh), into: target, db: db)
        XCTAssertEqual(try state(target), ["zh", "manual", nil])
        // 別台的整場確認換成日文：一樣當成選過的（這台之後重新轉錄不再偵測、不出提示）
        try MeetingPackage.apply(try package(.ja), into: target, db: db)
        XCTAssertEqual(try state(target), ["ja", "manual", nil])
    }

    /// 封包沒有逐字稿、這台有（design §117.4）：那一台還沒拿到就改了別的。錄音是同一份（沒有要換、或只是重新轉檔，長度一樣）時
    /// 這台轉好的逐字稿、說話者、語言留著，要再傳一次；別台剪過（長度不同）的照封包。這台的工作什麼時候算舊的也在這裡
    @MainActor func testApplyKeepsTheOnlyTranscript() throws {
        let db = try makeDatabase()
        func package(transcript: Bool, notes: Bool = false, seconds: Int = 60) throws -> URL {
            let source = try insertMeeting(db, title: "別台改的")
            if transcript {
                try db.saveTranscript(source, segments: [Segment(meetingId: source, seq: 0, start: 0, end: 2, text: "別台轉的", lowConfidence: false, kind: "final")],
                                      duration: seconds, speakerCount: 1)
            }
            var meeting = try XCTUnwrap(db.meeting(source))
            meeting.title = "別台改的"
            meeting.titleLocked = true
            meeting.durationSeconds = seconds
            try db.updateMeeting(meeting)
            let bundle = ExportBundle(meeting: meeting, segments: try db.segments(source), speakers: [:], bookmarks: [],
                                      notes: notes ? MeetingNotes(title: "別台整理的") : nil)
            let file = Self.home.appendingPathComponent("content-\(UUID().uuidString).shiyin")
            try MeetingPackage.export(bundle, to: file, includeAudio: false)
            return file
        }
        func apply(_ file: URL, transcript: Bool, notes: Bool = false, audioReplaced: Bool = false) throws -> (Meeting, [String], MeetingPackage.Applied) {
            let id = try insertMeeting(db, title: "這台的")
            if transcript {
                try db.saveTranscript(id, segments: [Segment(meetingId: id, seq: 0, start: 0, end: 2, text: "おはよう", lowConfidence: false, speaker: 1, kind: "final")],
                                      duration: 61, speakerCount: 1, detected: (.ja, .zh))
                try db.renameSpeaker(id, idx: 1, name: "Amy")
            }
            if notes { try db.saveNotes(id, notes: MeetingNotes(title: "這台整理的"), by: "claude", reason: "") }
            var applied: MeetingPackage.Applied?
            try MeetingPackage.apply(file, into: id, db: db, audioReplaced: audioReplaced, also: { applied = $0 })
            XCTAssertEqual(try db.meeting(id)?.title, "別台改的")
            return (try XCTUnwrap(db.meeting(id)), try db.segments(id).map(\.text) + db.speakers(id).map(\.name), try XCTUnwrap(applied))
        }
        // 這台有、封包沒有，錄音是同一份：留著，要傳回去
        for replaced in [false, true] {
            let (meeting, content, applied) = try apply(package(transcript: false), transcript: true, notes: true, audioReplaced: replaced)
            XCTAssertEqual(content, ["おはよう", "Amy"])
            XCTAssertEqual([meeting.language, meeting.languageSource, meeting.detectedFrom], ["ja", "detected", "zh"])
            XCTAssertEqual(meeting.durationSeconds, 61)
            XCTAssertEqual(meeting.decodedNotes?.title, "這台整理的")
            XCTAssertEqual(applied, MeetingPackage.Applied(merged: true, jobsObsolete: false))
        }
        // 別台剪過：照封包（沒有逐字稿），這台正在跑的不算了
        let (trimmed, gone, cut) = try apply(package(transcript: false, seconds: 30), transcript: true, notes: true, audioReplaced: true)
        XCTAssertEqual(gone, [])
        XCTAssertEqual(trimmed.durationSeconds, 30)
        XCTAssertEqual(cut, MeetingPackage.Applied(merged: false, jobsObsolete: true))
        // 兩邊都有：照封包；只有會議紀錄是這台才有的也要傳回去
        XCTAssertEqual(try apply(package(transcript: true, notes: true), transcript: true).2, MeetingPackage.Applied())
        XCTAssertEqual(try apply(package(transcript: true), transcript: true, notes: true).2, MeetingPackage.Applied(merged: true))
        // 別台先轉錄好了：這台第一次的轉錄不用了，算做完；都沒有的照樣轉
        XCTAssertEqual(try apply(package(transcript: true), transcript: false).2, MeetingPackage.Applied(jobsObsolete: true, transcribed: true))
        XCTAssertEqual(try apply(package(transcript: false), transcript: false).2, MeetingPackage.Applied())
        // 還沒正式轉錄：即時逐字稿留著
        let live = try insertMeeting(db)
        try db.appendLiveSegment(live, start: 0, end: 2, text: "即時的那句")
        try MeetingPackage.apply(package(transcript: false), into: live, db: db)
        XCTAssertEqual(try db.meeting(live)?.title, "別台改的")
        XCTAssertEqual(try db.segments(live, kind: "live").map(\.text), ["即時的那句"])
    }

    /// 這台比較晚改、還沒有逐字稿（design §117.4）：雲端那一份的逐字稿、說話者、語言、長度、會議紀錄拿來補，標題照這台的；
    /// 錄音不是同一個檔、長度也不一樣（剪過）的對不上，不拿；這台自己有的不動
    @MainActor func testFillTakesTheOtherTranscript() throws {
        let db = try makeDatabase()
        let source = try insertMeeting(db, title: "別台的")
        try db.saveTranscript(source, segments: [Segment(meetingId: source, seq: 0, start: 0, end: 2, text: "おはよう", lowConfidence: false, speaker: 1, kind: "final")],
                              duration: 61, speakerCount: 1, detected: (.ja, .zh))
        let bundle = ExportBundle(meeting: try XCTUnwrap(db.meeting(source)), segments: try db.segments(source), speakers: [1: "Amy"], bookmarks: [],
                                  notes: MeetingNotes(title: "別台整理的"))
        let file = Self.home.appendingPathComponent("content-\(UUID().uuidString).shiyin")
        try MeetingPackage.export(bundle, to: file, includeAudio: false)
        func fill(seconds: Int, otherAudio: Bool, line: String? = nil, notes: String? = nil, draft: Bool = false) throws -> (filled: Bool, meeting: Meeting, content: [String]) {
            let id = try insertMeeting(db, title: "這台的")
            if let line {
                try db.saveTranscript(id, segments: [Segment(meetingId: id, seq: 0, start: 0, end: 2, text: line, lowConfidence: false, kind: "final")], duration: seconds, speakerCount: 0)
            }
            if let notes { try db.saveNotes(id, notes: MeetingNotes(title: notes), by: "claude", reason: "", source: draft ? .draft : .generated) }
            var meeting = try XCTUnwrap(db.meeting(id))
            meeting.title = "這台改的"
            meeting.titleLocked = true
            meeting.userNotes = "這台的筆記"
            meeting.durationSeconds = seconds
            try db.updateMeeting(meeting)
            var filled: Bool?
            try MeetingPackage.fill(file, into: id, db: db, otherAudio: otherAudio, check: {}) { filled = $0 }
            meeting = try XCTUnwrap(db.meeting(id))
            XCTAssertEqual([meeting.title, meeting.userNotes], ["這台改的", "這台的筆記"])
            return (try XCTUnwrap(filled), meeting, try db.segments(id).map(\.text) + db.speakers(id).map(\.name))
        }
        for otherAudio in [false, true] {
            let (filled, meeting, content) = try fill(seconds: 60, otherAudio: otherAudio, notes: otherAudio ? "草稿" : nil, draft: otherAudio)
            XCTAssertTrue(filled)
            XCTAssertEqual(content, ["おはよう", "Amy"])
            XCTAssertEqual([meeting.language, meeting.languageSource], ["ja", "manual"])
            XCTAssertEqual([meeting.durationSeconds, meeting.notesDraft], [61, 0])
            XCTAssertEqual(meeting.decodedNotes?.title, "別台整理的")
        }
        let kept = try fill(seconds: 60, otherAudio: false, notes: "這台整理的")
        XCTAssertEqual([kept.meeting.decodedNotes?.title, kept.content.first], ["這台整理的", "おはよう"])
        for (seconds, line) in [(30, nil), (60, "這台轉的")] as [(Int, String?)] {
            let (filled, meeting, content) = try fill(seconds: seconds, otherAudio: true, line: line)
            XCTAssertFalse(filled)
            XCTAssertEqual(content, line.map { [$0] } ?? [])
            XCTAssertEqual([meeting.language, "\(meeting.durationSeconds ?? 0)"], ["zh", "\(seconds)"])
            XCTAssertNil(meeting.decodedNotes)
        }
        // 下載的這段時間這台又改了：整個不動
        let id = try insertMeeting(db)
        XCTAssertThrowsError(try MeetingPackage.fill(file, into: id, db: db, otherAudio: false, check: { throw RecordsRemoteNotReady() }) { _ in XCTFail() })
        XCTAssertEqual(try db.segments(id).count, 0)
    }

    /// 別台來的一份怎麼處理（design §117.4、§124.7）：這台還沒傳的修改跟它比時間；沒有逐字稿的先拿來補；錄音跟著贏的那一份。
    /// 剛接上另一邊那場（打開關了很久的 iCloud）一律比時間，舊的不能蓋掉新的
    func testPlanForAnotherDevicesVersion() throws {
        let db = try makeDatabase()
        try FileManager.default.createDirectory(at: Paths.audioDir, withIntermediateDirectories: true)
        let (pending, offloaded) = (AppDatabase.cloudAudioPending, AppDatabase.cloudAudioOffloaded)
        /// 這台的一場：2026-12-02 改的，上次同步的錄音是 sha「one」；synced 是同步時記下的錄音（"own" 是現在這個檔）
        func meeting(line: Bool = true, dirty: Bool = true, synced: String? = "own", channel: String? = nil) throws -> Int64 {
            let id = try db.insertMeeting(Meeting(meetingDate: "2026-12-01", sourceFilename: "週會", durationSeconds: 60, templateId: "general", source: "import"),
                                          audioExtension: "m4a").id!
            let audio = try XCTUnwrap(db.meeting(id)).audioURL
            try Data("錄音".utf8).write(to: audio)
            if line { try db.saveTranscript(id, segments: [Segment(meetingId: id, seq: 0, start: 0, end: 2, text: "大家好", lowConfidence: false, kind: "final")], duration: 60, speakerCount: 1) }
            try db.markCloudSynced(id, account: channel ?? account, cloudId: "cloud\(id)", revision: 1, audioSha: "one", audioLocal: synced == "own" ? CloudAudio.signature(audio) : synced)
            try db.setCloudVersion(id, "local", editedAt: "2026-12-02T00:00:00Z")
            if dirty { try db.markCloudChanged(id, account: channel ?? account) }
            return id
        }
        func plan(_ id: Int64?, day: String = "2026-12-01", sha: String? = "one", version: String = "remote") throws -> CloudRecords.Plan {
            let record = try XCTUnwrap(RemoteRecord(["id": "cloud", "revision": 2, "meta": ["version": version, "editedAt": day + "T00:00:00Z"],
                                                     "audio": sha.map { ["sha256": $0] } as Any] as [String: Any]))
            let cloud = try id.flatMap { try db.cloudMeeting($0, account: account) }
            return try CloudRecords.plan(record, local: id, ownLink: cloud != nil, cloud: cloud, db: db)
        }
        func own(_ id: Int64) -> String? { (try? db.meeting(id)).flatMap { CloudAudio.signature($0.audioURL) } }
        let later = "2026-12-03"
        // 這台沒有的、沒改過的：照它；錄音換了就下載
        XCTAssertEqual(try plan(nil), .take(audioLocal: pending))
        XCTAssertEqual(try plan(nil, sha: nil), .take(audioLocal: nil))
        let clean = try meeting(dirty: false)
        XCTAssertEqual(try plan(clean), .take(audioLocal: own(clean)))
        XCTAssertEqual(try plan(clean, sha: "two"), .take(audioLocal: pending))
        XCTAssertEqual(try plan(clean, version: "local"), .same(audioLocal: own(clean)))
        // 兩台都改了：比較晚的贏
        let edited = try meeting()
        XCTAssertEqual(try plan(edited), .keep)
        XCTAssertEqual(try plan(edited, sha: "two"), .keep)
        XCTAssertEqual(try plan(edited, day: later), .take(audioLocal: own(edited)))
        XCTAssertEqual(try plan(edited, day: later, sha: "two"), .take(audioLocal: pending))
        // 這台剪過、還原過（沒有記是哪一份）還沒傳：雲端的錄音看起來沒有變，也要換回來
        for synced in ["剪之前的", nil] {
            let trimmed = try meeting(synced: synced)
            XCTAssertEqual(try plan(trimmed), .keep)
            XCTAssertEqual(try plan(trimmed, day: later), .take(audioLocal: pending))
            XCTAssertEqual(try plan(trimmed, day: later, sha: nil), .take(audioLocal: nil))
        }
        // 這台沒有自己的錄音：雲端的換過就照雲端的；沒換、雲端也沒有錄音的留這台的
        for synced in [pending, offloaded] {
            let elsewhere = try meeting(synced: synced)
            XCTAssertEqual(try plan(elsewhere), .keep)
            XCTAssertEqual(try plan(elsewhere, sha: nil), .keep)
            XCTAssertEqual(try plan(elsewhere, sha: "two"), .take(audioLocal: pending))
            XCTAssertEqual(try plan(elsewhere, day: later), .take(audioLocal: synced))
        }
        // 比較晚、但還沒有逐字稿：先拿來補；錄音換過的要比長度
        XCTAssertEqual(try plan(meeting(line: false)), .fill(otherAudio: false))
        XCTAssertEqual(try plan(meeting(line: false, synced: offloaded)), .fill(otherAudio: false))
        XCTAssertEqual(try plan(meeting(line: false), sha: "two"), .fill(otherAudio: true))
        XCTAssertEqual(try plan(meeting(line: false, synced: "剪之前的")), .fill(otherAudio: true))
        let untranscribed = try meeting(line: false)
        XCTAssertEqual(try plan(untranscribed, day: later), .take(audioLocal: own(untranscribed)))
        // 剛接上另一邊那場：沒有還沒傳的修改也比時間；這台的錄音還沒下載好也一樣
        for synced in ["own", pending, offloaded] {
            let other = try meeting(dirty: false, synced: synced, channel: "https://it.example.com it@example.com")
            XCTAssertEqual(try plan(other, sha: "icloud"), .keep)
            XCTAssertEqual(try plan(other, day: later, sha: "icloud"), .take(audioLocal: pending))
            XCTAssertEqual(try plan(other, version: "local"), .same(audioLocal: synced == "own" ? own(other) : synced))
        }
    }

    /// 雲端紀錄、iCloud 都開著（design §124.7）：另一邊剪過的錄音還在下載時，這一邊先不傳（配的會是舊的錄音）；
    /// 另一邊也有還沒傳的修改（先傳才會下載）、只留在雲端的、沒有打開的不等
    func testWaitsForTheRecordingFromTheOtherSide() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        let icloud = "icloud _abc"
        func waits() -> Bool { CloudRecords.awaitsAudio(id, from: [account], db: db) }
        XCTAssertFalse(waits())
        try db.markCloudSynced(id, account: icloud, cloudId: "cloud", revision: 1, audioSha: "one", audioLocal: "1:2")
        try db.markCloudSynced(id, account: account, cloudId: "cloud", revision: 2, audioSha: "two", audioLocal: AppDatabase.cloudAudioPending)
        XCTAssertTrue(waits())
        XCTAssertFalse(CloudRecords.awaitsAudio(id, from: [], db: db))
        try db.markCloudChanged(id, account: account)
        XCTAssertFalse(waits())
        try db.markCloudSynced(id, account: account, cloudId: "cloud", revision: 3, audioSha: "two", audioLocal: AppDatabase.cloudAudioOffloaded)
        XCTAssertFalse(waits())
        // 下載好了：這一邊要傳（內容和錄音一起）
        try db.markCloudSynced(id, account: account, cloudId: "cloud", revision: 3, audioSha: "two", audioLocal: AppDatabase.cloudAudioPending)
        try db.setCloudAudioFile(id, file: "\(id).m4a", account: account, cloudId: "cloud", revision: 3, sha: "two", local: "3:4")
        XCTAssertFalse(waits())
        XCTAssertEqual(try db.cloudMeeting(id, account: icloud)?.dirty, 1)
    }

    /// 兩邊都在等錄音、iCloud 又套用了別台剪過的版本（design §124.7）：現在的逐字稿配的是 iCloud 那一份，雲端紀錄等的是剪之前的，
    /// 先不下載；iCloud 的下載好就不用等了。另一邊沒打開、等的是同一份、這一邊沒有還沒傳的修改時照樣下載
    func testDownloadsTheRecordingOfTheAppliedVersion() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        let icloud = "icloud _abc"
        func yields(_ side: String, to others: [String]) throws -> Bool {
            CloudRecords.yieldsAudio(try XCTUnwrap(db.cloudMeeting(id, account: side)), to: others, db: db)
        }
        func applyFromICloud(_ notes: String, sha: String) throws {
            try db.transaction {
                try db.updateUserNotes(id, notes)
                try db.markCloudSynced(id, account: icloud, cloudId: "i1", revision: 2, audioSha: sha, audioLocal: AppDatabase.cloudAudioPending)
            }
        }
        try db.markCloudSynced(id, account: account, cloudId: "c1", revision: 1, audioSha: "full", audioLocal: AppDatabase.cloudAudioPending)
        XCTAssertFalse(try yields(account, to: [icloud]))
        // 使用者自己改了字、iCloud 沒在等：照樣下載（傳不上去的那場，錄音也要來）
        try db.updateUserNotes(id, "這台改的")
        XCTAssertFalse(try yields(account, to: [icloud]))

        try applyFromICloud("iPhone 剪過的", sha: "cut")
        XCTAssertTrue(try yields(account, to: [icloud]))
        XCTAssertFalse(try yields(icloud, to: [account]))
        XCTAssertFalse(try yields(account, to: []))
        try db.setCloudAudioFile(id, file: "\(id).m4a", account: icloud, cloudId: "i1", revision: 2, sha: "cut", local: "3:4")
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.audioPending, false)
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 1)

        // 兩邊等的是同一份：哪一邊先下載都一樣
        try db.markCloudSynced(id, account: account, cloudId: "c1", revision: 3, audioSha: "same", audioLocal: AppDatabase.cloudAudioPending)
        try applyFromICloud("iPhone 又改了", sha: "same")
        XCTAssertFalse(try yields(account, to: [icloud]))
    }

    /// 別台剪過的錄音還在等下載、或這台的只留在雲端時還原（design §117.4）：放回來的是這台自己的錄音，每個帳號都不用雲端那一份了、
    /// 跟著這次的修改傳上去；編輯前的錄音不在了，沒有東西可以放回來的照舊。
    /// 按還原時正在上傳的，傳完也不能把開始時的「等著下載」寫回來（下一輪會把剛還原的原始錄音換掉）
    func testRestoreStopsWaitingForTheOtherRecording() throws {
        let db = try makeDatabase()
        for (kept, state) in [true, false].flatMap({ kept in [AppDatabase.cloudAudioPending, AppDatabase.cloudAudioOffloaded].map { (kept, $0) } }) {
            let id = try db.insertMeeting(Meeting(meetingDate: "2026-12-01", sourceFilename: "週會", durationSeconds: 60, templateId: "general", source: "import"),
                                          audioExtension: "m4a").id!
            _ = try db.applyEdit(id, plan: EditPlan(pieces: [.init(meetingId: id, start: 0, end: 30)]), cut: nil, splitTitle: "", audioExtension: "m4a")
            for account in [account, "icloud _abc"] {
                try db.markCloudSynced(id, account: account, cloudId: "cloud\(id)", revision: 2, audioSha: "trimmed again", audioLocal: state)
                _ = try db.beginCloudUpload(id, account: account)
            }
            XCTAssertNotNil(try db.restoreEdit(id, ownAudio: kept))
            for account in [account, "icloud _abc"] {
                XCTAssertEqual(try db.cloudMeeting(id, account: account)?.audioLocal, kept ? nil : state)
                try db.finishCloudUpload(id, account: account, revision: 3, audioSha: "trimmed again", audioLocal: state, started: state)
                let link = try XCTUnwrap(db.cloudMeeting(id, account: account))
                XCTAssertEqual(link.revision, 3)
                XCTAssertEqual(link.audioLocal, kept ? nil : state)
                XCTAssertEqual(link.dirty, 1)
            }
        }
    }

    /// 雲端換了錄音（別台編輯過，§81.1）：這台沒轉成的轉錄記的是換掉之前的那一份，清掉、伺服器上的刪掉；正在跑的不動；
    /// 等著下載同一份（本機只留最近的錄音）、錄音沒換的照舊
    func testReplacedRecordingForgetsFinishedTranscriptions() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        func mark(_ sha: String, _ local: String) throws -> [String] {
            try db.markCloudSynced(id, account: account, cloudId: "cloud", revision: 1, audioSha: sha, audioLocal: local)
        }
        func payloads() throws -> [String?] {
            try db.pool.read { try Row.fetchAll($0, sql: "SELECT payload FROM jobs ORDER BY id").map { $0["payload"] } }
        }
        XCTAssertEqual(try mark("one", AppDatabase.cloudAudioOffloaded), [])
        for remote in ["failed", "running"] { try db.enqueue(id, kind: .transcribe, payload: #"{"remoteId":"\#(remote)"}"#) }
        try db.pool.write { try $0.execute(sql: "UPDATE jobs SET status = CASE WHEN payload LIKE '%failed%' THEN 'failed' ELSE 'running' END") }
        let before = try payloads()
        XCTAssertTrue(try db.requestCloudAudio([id]))
        XCTAssertEqual(try mark("one", AppDatabase.cloudAudioPending), [])
        XCTAssertEqual(try mark("one", "3:4"), [])
        XCTAssertEqual(try payloads(), before)
        XCTAssertEqual(try mark("two", AppDatabase.cloudAudioPending), ["failed"])
        XCTAssertEqual(try payloads(), [nil, before[1]])
        // 這台剪過、結果照雲端的：雲端的錄音沒換，這台的要換回去
        try db.pool.write { try $0.execute(sql: "UPDATE jobs SET status = 'failed'") }
        XCTAssertEqual(try mark("two", "5:6"), [])
        XCTAssertEqual(try mark("two", AppDatabase.cloudAudioPending), ["running"])
        XCTAssertEqual(try mark("two", AppDatabase.cloudAudioPending), [])
    }

    /// 兩個帳號（雲端紀錄、iCloud，design §124.7）：改了兩邊都標、內容版本換新的；套用一邊的版本後那一邊乾淨、另一邊要上傳（轉過去）
    func testTwoAccountsBridgeAndVersion() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        let icloud = "icloud _abc"
        try synced(db, id)
        try db.markCloudSynced(id, account: icloud, cloudId: "i1", revision: 1, audioSha: nil, audioLocal: nil)
        try db.updateUserNotes(id, "這台改的")
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 1)
        XCTAssertEqual(try db.cloudMeeting(id, account: icloud)?.dirty, 1)
        let mine = try XCTUnwrap(db.cloudVersion(id))
        XCTAssertEqual(mine.count, 32)
        try db.updateUserNotes(id, "又改了")
        XCTAssertNotEqual(try db.cloudVersion(id), mine)

        // iCloud 拉到別台的版本：在一個交易裡套用、記成同步、內容版本設成遠端的；雲端紀錄那邊標著要上傳
        try synced(db, id)
        try db.markCloudSynced(id, account: icloud, cloudId: "i1", revision: 1, audioSha: nil, audioLocal: nil)
        try db.transaction {
            try db.updateUserNotes(id, "iPhone 改的")
            try db.markCloudSynced(id, account: icloud, cloudId: "i1", revision: 2, audioSha: nil, audioLocal: nil)
            try db.setCloudVersion(id, "remote-version", editedAt: "2026-01-01T00:00:00Z")
        }
        XCTAssertEqual(try db.cloudMeeting(id, account: icloud)?.dirty, 0)
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 1)
        XCTAssertEqual(try db.cloudVersion(id), "remote-version")
        XCTAssertEqual(try db.cloudMeetingsToPush(account), [id])
        XCTAssertEqual(try db.cloudMeetingsToPush(icloud), [])

        // 一邊整個清掉：只停那一邊
        try db.excludeFromCloud(id, account: icloud)
        XCTAssertNil(try db.cloudMeeting(id, account: icloud))
        XCTAssertNotNil(try db.cloudMeeting(id, account: account))
        XCTAssertEqual(try db.assignCloudMeetings(icloud, since: "0000"), 0)   // 清掉的那一邊不自動放回去
        // 永久刪除：每個有雲端 id 的帳號都記要通知
        try db.markCloudSynced(id, account: icloud, cloudId: "i1", revision: 3, audioSha: nil, audioLocal: nil)
        try db.deleteMeeting(id)
        XCTAssertEqual(try db.cloudDeletes(icloud).map(\.baseRevision), [3])
        XCTAssertEqual(try db.cloudDeletes(account).map(\.baseRevision), [1])
        XCTAssertTrue(try db.cloudLinks(id).isEmpty)
    }

    /// 「不再同步這場」（design §117.5）：每一邊雲端上的那份排進刪除的佇列，這場停止同步、之後也不會自動放上去；
    /// 一邊連不上也不會下一輪又用新的 id 推回去（5.6.0 發版前的 code review）
    func testExcludeQueuesDeletesForEverySide() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        let icloud = "icloud _abc"
        try synced(db, id)
        try db.markCloudSynced(id, account: icloud, cloudId: "i1", revision: 4, audioSha: nil, audioLocal: nil)
        try db.excludeFromCloudQueuingDeletes(id)
        XCTAssertEqual(try db.cloudDeletes(icloud).map(\.baseRevision), [4])
        XCTAssertEqual(try db.cloudDeletes(account).map(\.baseRevision), [1])
        XCTAssertTrue(try db.cloudLinks(id).isEmpty)
        XCTAssertEqual(try db.assignCloudMeetings(account, since: "0000"), 0)
        XCTAssertEqual(try db.assignCloudMeetings(icloud, since: "0000"), 0)
        XCTAssertEqual(try db.cloudMeetingsToPush(icloud), [])
    }

    /// 錯誤是誰的（design §117.3、§124.3）：登入、取消、iCloud 暫時的問題每一場都一樣，整輪停；斷線、逾時要再問一次伺服器；
    /// 伺服器回的錯誤、解不開、格式錯是那一場的，其他場照做
    func testWhichErrorsStopTheRound() {
        for failure in [EnterpriseServer.Failure.loginExpired, .forbidden(""), .denied(""), .cancelled, .untrusted, .invalidURL, .notShiyin, .appTooOld, .serverTooOld] {
            XCTAssertEqual(CloudRecords.scope(failure), .round, "\(failure)")
        }
        XCTAssertEqual(CloudRecords.scope(URLError(.notConnectedToInternet)), .round)
        XCTAssertEqual(CloudRecords.scope(CancellationError()), .round)
        for code in [CKError.Code.networkUnavailable, .networkFailure, .serviceUnavailable, .requestRateLimited, .zoneBusy] {
            XCTAssertEqual(CloudRecords.scope(CKError(code)), .round, "\(code)")
        }
        XCTAssertEqual(CloudRecords.scope(EnterpriseServer.Failure.unreachable("")), .connection)
        XCTAssertEqual(CloudRecords.scope(EnterpriseServer.Failure.server(kind: "server_error", message: "")), .meeting)
        // 公司伺服器的授權到期：誰的都不收，上傳馬上停（round 接著下載錄音，最後寫原因）
        XCTAssertEqual(CloudRecords.scope(EnterpriseServer.Failure.server(kind: "license_required", message: "")), .round)
        XCTAssertTrue(CloudRecords.refusesUploads(EnterpriseServer.Failure.server(kind: "license_required", message: "")))
        for error: Error in [EnterpriseServer.Failure.server(kind: "busy", message: ""), EnterpriseServer.Failure.loginExpired, URLError(.timedOut)] {
            XCTAssertFalse(CloudRecords.refusesUploads(error), "\(error)")
        }
        XCTAssertEqual(CloudRecords.scope(EnterpriseServer.Failure.badResponse), .meeting)
        XCTAssertEqual(CloudRecords.scope(CKError(.invalidArguments)), .meeting)
        XCTAssertEqual(CloudRecords.scope(RecordCrypto.BadFile()), .meeting)
        XCTAssertEqual(CloudRecords.scope(CocoaError(.fileReadCorruptFile)), .meeting)
    }

    /// 磁碟滿了、資料庫整個讀寫不了、iCloud 的金鑰讀不到（design §117.3）：不是哪一場的問題，整輪停、照實說，不會一場一場都變成不再試。
    /// 只有那一筆寫不進資料庫、只有那個檔案讀不到的是那一場的
    func testComputerTroubleIsNotOneMeetingsFault() {
        let whole: [Error] = [DatabaseError(resultCode: .SQLITE_FULL), DatabaseError(resultCode: .SQLITE_IOERR), DatabaseError(resultCode: .SQLITE_BUSY),
                              CocoaError(.fileWriteOutOfSpace), POSIXError(.ENOSPC), AVError(.diskFull), CloudKitRecordsRemote.KeyLost()]
        for error in whole {
            XCTAssertTrue(CloudRecords.computerTrouble(error), "\(error)")
            XCTAssertEqual(CloudRecords.scope(error), .round, "\(error)")
        }
        // 系統丟的是 NSError
        XCTAssertTrue(CloudRecords.computerTrouble(NSError(domain: NSCocoaErrorDomain, code: NSFileWriteOutOfSpaceError)))
        XCTAssertTrue(CloudRecords.computerTrouble(NSError(domain: NSPOSIXErrorDomain, code: Int(ENOSPC))))
        // CORRUPT_VTAB 是搜尋的索引壞了：只有那一場寫不進去
        for error: Error in [DatabaseError(resultCode: .SQLITE_CONSTRAINT), DatabaseError(resultCode: .SQLITE_CORRUPT_VTAB), CocoaError(.fileWriteNoPermission),
                             CocoaError(.fileNoSuchFile), AVError(.fileFormatNotRecognized)] {
            XCTAssertFalse(CloudRecords.computerTrouble(error), "\(error)")
            XCTAssertEqual(CloudRecords.scope(error), .meeting, "\(error)")
        }
        XCTAssertFalse(CloudRecords.computerTrouble(EnterpriseServer.Failure.unreachable("")))   // 連不上的不是這台電腦的問題
    }

    /// 哪些每一輪都再試、哪些三次之後就不再試（design §117.3）：雲端的檔案本身壞了，不要每 5 分鐘重新下載一次
    func testWhichErrorsAreWorthRetrying() {
        XCTAssertTrue(CloudRecords.worthRetrying(EnterpriseServer.Failure.server(kind: "server_error", message: "")))
        XCTAssertTrue(CloudRecords.worthRetrying(EnterpriseServer.Failure.unreachable("")))
        XCTAssertFalse(CloudRecords.worthRetrying(EnterpriseServer.Failure.server(kind: "bad_download", message: "")))
        XCTAssertFalse(CloudRecords.worthRetrying(RecordCrypto.BadFile()))
        XCTAssertFalse(CloudRecords.worthRetrying(CocoaError(.fileReadCorruptFile)))
    }

    /// 同一場在兩邊用同一個雲端 id（design §124.7）：先推的那邊給的 id，另一邊推的時候沿用；拉到別的帳號已有的 id 認得出是哪一場；
    /// 雲端刪掉後重新存上去給新的
    func testSameCloudIdAcrossAccounts() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        let icloud = "icloud _abc"
        try db.addToCloud(id, account: icloud)
        let (first, _) = try db.beginCloudUpload(id, account: icloud)
        try db.addToCloud(id, account: account)
        let (second, _) = try db.beginCloudUpload(id, account: account)
        XCTAssertEqual(first, second)
        XCTAssertNil(try db.meetingId(cloudId: first, account: "別的帳號"))
        XCTAssertEqual(try db.meetingId(cloudId: first), id)
        try db.linkCloudId(id, account: "第三個", cloudId: first)
        XCTAssertEqual(try db.meetingId(cloudId: first, account: "第三個"), id)
        try db.newCloudIdentity(id, account: account)
        XCTAssertNotEqual(try db.cloudMeeting(id, account: account)?.cloudId, first)
    }

    /// 改的時間（design §117.4、v27）：內容版本換了就記下；套用遠端的版本時設成遠端的；錄音下載完還原；沒有時用 updated_at
    func testEditedAtFollowsContentVersion() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        let updated = "2020-01-01T00:00:00Z"
        try db.pool.write { db in try db.execute(sql: "UPDATE meetings SET updated_at = ? WHERE id = ?", arguments: [updated, id]) }
        XCTAssertEqual(try db.cloudEditedAt(id), updated)   // 還沒改過：updated_at
        try synced(db, id)
        try db.updateUserNotes(id, "改了")
        let stamped = try db.cloudEditedAt(id)
        XCTAssertNotEqual(stamped, updated)
        XCTAssertTrue(stamped.hasSuffix("Z") && stamped.count == 20, stamped)   // 同 Clock.now() 的格式
        // 套用遠端的那一份：時間是遠端的
        try db.setCloudVersion(id, "remote-v", editedAt: "2026-01-01T00:00:00Z")
        XCTAssertEqual(try db.cloudEditedAt(id), "2026-01-01T00:00:00Z")
        XCTAssertEqual(try db.cloudVersion(id), "remote-v")
        // 錄音下載完：內容版本、時間都不變
        try db.markCloudSynced(id, account: account, cloudId: "c1", revision: 2, audioSha: "sha", audioLocal: AppDatabase.cloudAudioPending)
        try db.setCloudAudioFile(id, file: "\(id).m4a", account: account, cloudId: "c1", revision: 2, sha: "sha", local: "1:1")
        XCTAssertEqual(try db.cloudEditedAt(id), "2026-01-01T00:00:00Z")
        XCTAssertEqual(try db.cloudVersion(id), "remote-v")
    }

    /// 兩台都改了（design §117.4）：比改的時間，一樣時比內容版本；雲端沒帶時間的當成比較早
    func testLastEditWins() {
        XCTAssertTrue(CloudRecords.remoteIsLater(editedAt: "2026-12-02T09:03:00Z", version: "a", localEditedAt: "2026-12-02T09:02:40Z", localVersion: "b"))
        XCTAssertFalse(CloudRecords.remoteIsLater(editedAt: "2026-12-02T09:02:00Z", version: "z", localEditedAt: "2026-12-02T09:02:40Z", localVersion: "b"))
        // 同一秒：兩台各自比，結果相反才對（一台用遠端的、另一台留著自己的，最後兩台一樣）
        XCTAssertTrue(CloudRecords.remoteIsLater(editedAt: "2026-12-02T09:02:40Z", version: "b", localEditedAt: "2026-12-02T09:02:40Z", localVersion: "a"))
        XCTAssertFalse(CloudRecords.remoteIsLater(editedAt: "2026-12-02T09:02:40Z", version: "a", localEditedAt: "2026-12-02T09:02:40Z", localVersion: "b"))
        XCTAssertFalse(CloudRecords.remoteIsLater(editedAt: nil, version: "z", localEditedAt: "2026-12-02T09:02:40Z", localVersion: "a"))
    }

    /// v27 之前記的衝突：每一輪開頭清掉、維持要上傳（design §117.4）
    func testOldConflictsCleared() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        try synced(db, id)
        try db.pool.write { db in
            try db.execute(sql: "UPDATE cloud_links SET conflict = 5, conflict_version = 'x', dirty = 1 WHERE meeting_id = ?", arguments: [id])
        }
        XCTAssertEqual(try db.cloudMeetingsToPush(account), [])
        XCTAssertEqual(try db.clearCloudConflicts(account), 1)
        XCTAssertNil(try db.cloudMeeting(id, account: account)?.conflict)
        XCTAssertEqual(try db.cloudMeetingsToPush(account), [id])
        XCTAssertEqual(try db.clearCloudConflicts(account), 0)
    }

    /// 錄音下載好了（design §124.7）：這一邊同步好、內容版本不變；另一邊同一份錄音的照舊不用傳，不是同一份的要傳（把錄音轉過去）
    func testDownloadedAudioMarksSameAudioElsewhere() throws {
        let db = try makeDatabase()
        let a = try insertMeeting(db), b = try insertMeeting(db)
        let icloud = "icloud _abc"
        for id in [a, b] {
            try db.markCloudSynced(id, account: icloud, cloudId: "i\(id)", revision: 1, audioSha: "sha-x", audioLocal: AppDatabase.cloudAudioPending)
            try db.setCloudVersion(id, "v\(id)", editedAt: nil)
        }
        try db.markCloudSynced(a, account: account, cloudId: "s1", revision: 1, audioSha: "sha-x", audioLocal: AppDatabase.cloudAudioPending)
        try db.markCloudSynced(b, account: account, cloudId: "s2", revision: 1, audioSha: nil, audioLocal: nil)
        for id in [a, b] {
            try db.setCloudAudioFile(id, file: "\(id).m4a", account: icloud, cloudId: "i\(id)", revision: 1, sha: "sha-x", local: "100:1")
        }
        XCTAssertEqual(try db.cloudVersion(a), "v\(a)")
        XCTAssertEqual(try db.cloudMeeting(a, account: icloud)?.audioLocal, "100:1")
        XCTAssertEqual(try db.cloudMeeting(a, account: account)?.audioLocal, "100:1")
        XCTAssertEqual(try db.cloudMeeting(a, account: account)?.dirty, 0)
        XCTAssertEqual(try db.cloudMeeting(b, account: account)?.dirty, 1)   // 雲端紀錄那邊沒有這份錄音：要傳
        XCTAssertEqual(try db.meeting(b)?.audioFile, "\(b).m4a")
        // 另一邊也在等下載，是另一份錄音：現在這份就是，跟著內容傳過去，不能沿用那邊舊的
        let c = try insertMeeting(db)
        try db.markCloudSynced(c, account: icloud, cloudId: "ic", revision: 2, audioSha: "new", audioLocal: AppDatabase.cloudAudioPending)
        try db.markCloudSynced(c, account: account, cloudId: "sc", revision: 5, audioSha: "other", audioLocal: AppDatabase.cloudAudioPending)
        try db.setCloudAudioFile(c, file: "\(c).m4a", account: icloud, cloudId: "ic", revision: 2, sha: "new", local: "3:4")
        XCTAssertEqual(try db.cloudMeeting(c, account: icloud)?.audioLocal, "3:4")
        XCTAssertNil(try db.cloudMeeting(c, account: account)?.audioLocal)
        XCTAssertEqual(try db.cloudMeeting(c, account: account)?.dirty, 1)
        // 另一邊的錄音只留在雲端（本機只留最近的錄音）：換過的一樣傳過去，同一份的記成有了。還記成只在雲端的話，
        // 要編輯時會說「錄音在雲端」，把那邊舊的下載回來蓋掉剪過的這份
        for (sha, local, dirty) in [("old", nil, 1), ("cut", "3:4", 0)] as [(String, String?, Int)] {
            let id = try insertMeeting(db)
            try db.markCloudSynced(id, account: account, cloudId: "s\(id)", revision: 1, audioSha: sha, audioLocal: AppDatabase.cloudAudioOffloaded)
            try db.markCloudSynced(id, account: icloud, cloudId: "i\(id)", revision: 2, audioSha: "cut", audioLocal: AppDatabase.cloudAudioPending)
            try db.setCloudAudioFile(id, file: "\(id).m4a", account: icloud, cloudId: "i\(id)", revision: 2, sha: "cut", local: "3:4")
            let link = try XCTUnwrap(db.cloudMeeting(id, account: account))
            XCTAssertEqual(link.audioLocal, local)
            XCTAssertEqual(link.dirty, dirty)
            XCTAssertFalse(try db.audioInCloud(id))
            XCTAssertFalse(try db.requestCloudAudio([id]))
        }
    }

    /// 下載錄音的這幾分鐘使用者改了這場：錄音放好，那次的修改還是要上傳（2026-12-22 code review：原本整個標成同步好）
    func testDownloadedAudioKeepsEditsMadeMeanwhile() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        try db.markCloudSynced(id, account: account, cloudId: "c1", revision: 3, audioSha: "sha", audioLocal: AppDatabase.cloudAudioPending)
        try db.updateUserNotes(id, "下載的時候打的")
        let version = try db.cloudVersion(id)
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 1)
        try db.setCloudAudioFile(id, file: "\(id).m4a", account: account, cloudId: "c1", revision: 3, sha: "sha", local: "1:1")
        let link = try XCTUnwrap(db.cloudMeeting(id, account: account))
        XCTAssertEqual(link.dirty, 1)
        XCTAssertEqual(link.audioLocal, "1:1")
        XCTAssertEqual(try db.cloudVersion(id), version)
        XCTAssertEqual(try db.cloudMeetingsToPush(account), [id])
    }

    /// 復原說話者的調整：「不要用這段聲音認他」、名字的建議跟著回來（原本會變回預設）
    func testUndoingAMergeRestoresVoiceChoiceAndSuggestion() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        try db.saveTranscript(id, segments: [
            Segment(meetingId: id, seq: 0, start: 0, end: 2, text: "一", lowConfidence: false, speaker: 1, kind: "final"),
            Segment(meetingId: id, seq: 1, start: 2, end: 4, text: "二", lowConfidence: false, speaker: 2, kind: "final"),
        ], duration: 4, speakerCount: 2)
        try db.pool.write { db in
            try db.execute(sql: "UPDATE speakers SET learn_voice = 0, suggested_name = 'Amy', suggestion_reason = '自我介紹', suggestion_time = '00:01' WHERE meeting_id = ? AND idx = 2",
                           arguments: [id])
        }
        XCTAssertNotNil(try db.mergeSpeakers(id, from: 2, into: 1, label: "合併"))
        XCTAssertTrue(try db.undoSpeakerEdit(id))
        let restored = try XCTUnwrap(db.speakers(id).first { $0.idx == 2 })
        XCTAssertFalse(restored.learnVoice)
        XCTAssertEqual(restored.suggestedName, "Amy")
        XCTAssertEqual(restored.suggestionReason, "自我介紹")
        XCTAssertEqual(restored.suggestionTime, "00:01")
    }

    /// 下載、解壓縮的這段時間這台又改了：check 丟錯誤，整個不套用
    @MainActor func testApplyStopsWhenTheMeetingChangedMeanwhile() throws {
        let source = try makeDatabase(), db = try makeDatabase()
        let from = try insertMeeting(source, title: "遠端的")
        let file = Self.home.appendingPathComponent("changed-\(UUID().uuidString).shiyin")
        try MeetingPackage.export(ExportBundle(meeting: try XCTUnwrap(source.meeting(from)), segments: [], speakers: [:], bookmarks: [], notes: nil),
                                  to: file, includeAudio: false)
        let id = try insertMeeting(db, title: "這台的")
        try db.markCloudSynced(id, account: account, cloudId: "c1", revision: 1, audioSha: nil, audioLocal: nil)
        let before = try db.cloudVersion(id)
        try db.updateUserNotes(id, "剛剛打的")
        XCTAssertThrowsError(try MeetingPackage.apply(file, into: id, db: db, check: {
            guard try db.cloudVersion(id) == before else { throw RecordsRemoteNotReady() }
        }))
        XCTAssertEqual(try db.meeting(id)?.userNotes, "剛剛打的")
        XCTAssertEqual(try db.cloudMeeting(id, account: account)?.dirty, 1)
    }

    /// v25 → v26（design §124.7）：meetings 的 cloud_* 搬到 cloud_links，空字串變成不再同步這場，舊的欄位拿掉
    func testMigrationMovesLinks() throws {
        let folder = Self.home.appendingPathComponent("db-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let path = folder.appendingPathComponent("shiyin.sqlite").path
        let queue = try DatabaseQueue(path: path)
        try AppDatabase.migrator.migrate(queue, upTo: "v25")
        try queue.write { db in
            for (title, account, cloudId, revision, dirty) in [("同步的", "http://srv a@b.c" as String?, "c1" as String?, 4 as Int?, 1),
                                                              ("不同步的", "", nil, nil, 0), ("還沒決定的", nil, nil, nil, 0)] {
                try db.execute(sql: """
                    INSERT INTO meetings (title, meeting_date, source_filename, audio_file, template_id, source, created_at, updated_at,
                        cloud_account, cloud_id, cloud_revision, cloud_dirty, cloud_audio_sha, cloud_audio_local)
                    VALUES (?, '2026-12-01', ?, '', 'general', 'import', '2026-12-01T00:00:00Z', '2026-12-01T00:00:00Z', ?, ?, ?, ?, 'sha', 'pending')
                    """, arguments: [title, title, account, cloudId, revision, dirty])
            }
        }
        try queue.close()
        let db = try AppDatabase(path: path)
        let links = try db.cloudMeetings("http://srv a@b.c")
        XCTAssertEqual(links.count, 1)
        XCTAssertEqual(links.first?.cloudId, "c1")
        XCTAssertEqual(links.first?.revision, 4)
        XCTAssertEqual(links.first?.dirty, 1)
        XCTAssertEqual(links.first?.audioLocal, AppDatabase.cloudAudioPending)
        // 另一個帳號（iCloud）：不同步的不會被放上去，存在雲端紀錄的、還沒決定的會
        XCTAssertEqual(Set(try db.unassignedMeetings("icloud x").map(\.title)), ["同步的", "還沒決定的"])
        let columns = try db.pool.read { db in try db.columns(in: "meetings").map(\.name) }
        XCTAssertFalse(columns.contains("cloud_account"))
        XCTAssertTrue(columns.contains("cloud_version"))
        XCTAssertTrue(columns.contains("cloud_edited_at"))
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
