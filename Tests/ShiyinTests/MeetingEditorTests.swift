import AVFoundation
import XCTest
@testable import Shiyin

/// 編輯會議畫面的合併、對調先後（R107.6、R107.11、design §81.4；同 Windows 的 MeetingEditTests）
@MainActor
final class MeetingEditorTests: ShiyinTestCase {
    private func meeting(_ db: AppDatabase, _ title: String, seconds: Int, createdAt: String) throws -> Meeting {
        var draft = Meeting(title: title, meetingDate: "2026-11-15", sourceFilename: "\(title).wav", durationSeconds: seconds,
                            templateId: "general", source: "import")
        draft.createdAt = createdAt
        return try db.insertMeeting(draft, audioExtension: nil)
    }

    private func pieces(_ editor: MeetingEditor) -> [[Double]] {
        editor.plan.pieces.map { [Double($0.meetingId), $0.start, $0.end] }
    }

    private func ranges(_ editor: MeetingEditor) -> [[Double]] {
        editor.deleted.map { [$0.lowerBound, $0.upperBound] }
    }

    /// 還沒轉錄的會議資料庫沒有總長：照錄音的。沒寫總長的 flac，AVAudioFile 讀出來是 0，時間軸只剩 1 秒、套用就剪掉整場（R172）
    func testLengthOfARecordingThatDoesNotSayIt() async throws {
        let db = try makeDatabase()
        var draft = Meeting(title: "匯入的", meetingDate: "2026-12-24", sourceFilename: "a.flac", templateId: "general", source: "import")
        draft.createdAt = "2026-12-24T01:00:00Z"
        let meeting = try db.insertMeeting(draft, audioExtension: "flac")
        try FileManager.default.createDirectory(at: Paths.audioDir, withIntermediateDirectories: true)
        let file = try AVAudioFile(forWriting: meeting.audioURL, settings: [AVFormatIDKey: kAudioFormatFLAC, AVSampleRateKey: 44_100.0, AVNumberOfChannelsKey: 1])
        let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: 44_100))
        buffer.frameLength = 44_100
        for _ in 0..<20 { try file.write(from: buffer) }
        file.close()
        var data = try Data(contentsOf: meeting.audioURL)
        XCTAssertEqual(data.prefix(4), Data("fLaC".utf8))
        // STREAMINFO 的總取樣數（36 個位元）改成 0：邊錄邊存的 flac 就是這樣
        data[21] &= 0xF0
        for i in 22...25 { data[i] = 0 }
        try data.write(to: meeting.audioURL)

        let editor = MeetingEditor(meetingId: meeting.id!)
        await editor.load(db: db)
        XCTAssertEqual(editor.total, 20, accuracy: 0.1)
        XCTAssertEqual(editor.end, editor.total)
    }

    /// 先開的那場在前；對調後各場的刪掉的段落、把手外面的部分跟著那場走，播放頭留在同一場的同一個時間；再對調回到原本的樣子
    func testSwapMergeOrder() async throws {
        let db = try makeDatabase()
        let own = try meeting(db, "包裝會議", seconds: 59, createdAt: "2026-11-16T01:00:00Z").id!
        let other = try meeting(db, "前一場", seconds: 30, createdAt: "2026-11-15T01:00:00Z")
        let o = Double(other.id!), m = Double(own)
        let editor = MeetingEditor(meetingId: own)
        await editor.load(db: db)
        editor.setStart(2)
        editor.setEnd(55)
        editor.deleteRange(20...30)

        await editor.merge(with: other, db: db)
        XCTAssertEqual(editor.parts.map(\.id), [other.id!, own])
        XCTAssertEqual(ranges(editor), [[30, 32], [50, 60], [85, 89]])
        XCTAssertEqual(pieces(editor), [[o, 0, 30], [m, 2, 20], [m, 30, 55]])

        editor.swapMergeOrder(db: db)
        XCTAssertEqual(editor.parts.map(\.id), [own, other.id!])
        XCTAssertEqual(ranges(editor), [[0, 2], [20, 30], [55, 59]])
        XCTAssertEqual(pieces(editor), [[m, 2, 20], [m, 30, 55], [o, 0, 30]])
        editor.swapMergeOrder(db: db)
        XCTAssertEqual(ranges(editor), [[30, 32], [50, 60], [85, 89]])
        XCTAssertEqual(pieces(editor), [[o, 0, 30], [m, 2, 20], [m, 30, 55]])

        // 把手裁進兩場
        editor.setStart(10)
        editor.setEnd(80)
        editor.seek(40)
        editor.swapMergeOrder(db: db)
        XCTAssertEqual([editor.total, editor.start, editor.end, editor.playhead], [89, 0, 89, 10])
        XCTAssertEqual(ranges(editor), [[0, 2], [20, 30], [50, 69]])
        XCTAssertEqual(pieces(editor), [[m, 2, 20], [m, 30, 50], [o, 10, 30]])
        editor.swapMergeOrder(db: db)
        XCTAssertEqual(ranges(editor), [[0, 10], [30, 32], [50, 60], [80, 89]])
        XCTAssertEqual(editor.playhead, 40)

        editor.unmerge(db: db)
        XCTAssertEqual([editor.total, editor.start, editor.end], [59, 2, 50])
        XCTAssertEqual(ranges(editor), [[20, 30]])
    }

    /// 套用前先說會自己開始轉錄（R174.3），跟套用時真的會排的一樣：太長而沒轉錄的才說，合併進轉錄過的、別的原因失敗的不說
    func testSaysItWillTranscribe() async throws {
        let db = try makeDatabase()
        func recorded(_ title: String, _ failure: String?, transcribed: Bool = false) throws -> Meeting {
            let made = try meeting(db, title, seconds: 40, createdAt: "2026-12-24T0\(title.count):00:00Z")
            if transcribed {
                try db.saveTranscript(made.id!, segments: [Segment(meetingId: made.id!, seq: 0, start: 0, end: 40, text: "一", lowConfidence: false, speaker: 1, kind: "final")],
                                      duration: 40, speakerCount: 1)
            }
            if let failure { try db.finish(try XCTUnwrap(try db.enqueue(made.id!, kind: .transcribe).id), status: .failed, error: "太長", errorKind: failure) }
            return made
        }
        func says(_ own: Meeting, merging other: Meeting? = nil, end: Double = 26, cut: Double? = nil) async throws -> Bool {
            let editor = MeetingEditor(meetingId: own.id!)
            await editor.load(db: db)
            if let other { await editor.merge(with: other, db: db) } else { editor.setEnd(end) }
            if let cut { editor.seek(cut); editor.toggleCut() }
            XCTAssertEqual(editor.cut, cut)
            let says = editor.retranscribes
            let outcome = try XCTUnwrap(try db.applyEdit(own.id!, plan: editor.plan, cut: editor.planCut, splitTitle: "（2）", audioExtension: nil))
            XCTAssertEqual(says, !outcome.retranscribe.isEmpty, own.title)
            XCTAssertFalse(says && editor.resummarizes)
            return says
        }
        let tooLong = ServerTranscriber.TooLong.kind
        let short = try await says(try recorded("一", tooLong)), split = try await says(try recorded("一", tooLong), cut: 13)
        XCTAssertTrue(short)
        XCTAssertTrue(split)
        let offline = try await says(try recorded("一", "NSURLErrorDomain -1009")), done = try await says(try recorded("一", tooLong, transcribed: true))
        XCTAssertFalse(offline)
        XCTAssertFalse(done)
        let merged = try await says(try recorded("一", tooLong), merging: try recorded("一二", nil, transcribed: true))
        XCTAssertFalse(merged)
        // 之前合併進轉錄過的會議（那時候不轉），現在從接起來的地方分開：後面那場沒有逐字稿，會轉
        let joined = try recorded("一", nil, transcribed: true)
        let together = try await says(joined, merging: try recorded("一二", tooLong))
        XCTAssertFalse(together)
        let apart = try await says(joined, end: 80, cut: 40)
        XCTAssertTrue(apart)
        // 切在一句話中間：那一句照開始分在前面那場（不是照中點），後面那場就沒有逐字稿了；切在第一句中間的話兩場都有
        func spoken(_ starts: [Double]) throws -> Meeting {
            let made = try recorded("一", tooLong)
            try db.saveTranscript(made.id!, segments: starts.enumerated().map { i, start in
                Segment(meetingId: made.id!, seq: i, start: start, end: i + 1 < starts.count ? starts[i + 1] : 40, text: "一", lowConfidence: false, speaker: 1, kind: "final")
            }, duration: 40, speakerCount: 1)
            return made
        }
        let late = try await says(try spoken([0, 10]), end: 40, cut: 15), early = try await says(try spoken([0, 20]), end: 40, cut: 5)
        XCTAssertTrue(late)
        XCTAssertFalse(early)
    }
}
