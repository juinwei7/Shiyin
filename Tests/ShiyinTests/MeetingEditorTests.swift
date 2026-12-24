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
}
