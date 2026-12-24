import XCTest
@testable import Shiyin

/// 有錄音、沒有逐字稿時按得到轉錄（R174、design §146）
final class MissingTranscriptTests: ShiyinTestCase {
    /// 會議頁讀到的內容；audio 是錄音只在雲端的那種（不用真的放檔案）
    private func detail(_ job: (JobKind, JobStatus)?, segments: Int = 0, notes: String = "", audio: Bool = true, trashed: Bool = false) -> MeetingDetail {
        var meeting = Meeting(meetingDate: "2026-12-22", sourceFilename: "", templateId: "general", source: "recording")
        meeting.id = 1
        meeting.userNotes = notes
        meeting.deletedAt = trashed ? "2026-12-23T00:00:00Z" : nil
        var detail = MeetingDetail(
            meeting: meeting,
            segments: (0..<segments).map { Segment(meetingId: 1, seq: $0, start: 0, end: 1, text: "一", lowConfidence: false, speaker: 1) },
            notes: nil, versionCount: 0, latestJob: job.map { Job(meetingId: 1, kind: $0.0, status: $0.1, createdAt: "") }, speakers: [:], bookmarks: [])
        detail.audioInCloud = audio
        return detail
    }

    /// 整理失敗的「重試」：沒有逐字稿、也沒有筆記時先轉錄，其他照舊再整理一次（R174.1）
    func testRetryTranscribesFirst() {
        XCTAssertTrue(detail((.summarize, .failed)).retryTranscribes)
        XCTAssertFalse(detail((.summarize, .failed), segments: 1).retryTranscribes, "有逐字稿：失敗是別的原因")
        XCTAssertFalse(detail((.summarize, .failed), notes: "要追的事").retryTranscribes, "只有筆記也整理得成")
        XCTAssertFalse(detail((.summarize, .failed), audio: false).retryTranscribes, "沒有錄音轉不了")
        XCTAssertFalse(detail((.summarize, .done)).retryTranscribes)
        XCTAssertFalse(detail((.transcribe, .failed)).retryTranscribes, "轉錄自己的重試：帶著原本記的")
        XCTAssertFalse(detail(nil).retryTranscribes)
    }

    /// 沒有逐字稿的分頁：上面那一條沒有轉錄的按鈕時才放「開始轉錄」（R174.2）
    func testEmptyPagesOfferTranscription() {
        XCTAssertTrue(detail(nil).offersTranscription(.done), "匯入的只有錄音")
        XCTAssertTrue(detail((.transcribe, .done)).offersTranscription(.done), "句子全刪了")
        XCTAssertTrue(detail((.summarize, .done), notes: "要追的事").offersTranscription(.review(2)), "只用筆記整理過")
        XCTAssertTrue(detail((.summarize, .failed), notes: "要追的事").offersTranscription(.failed(.summarize, "")), "那一條的重試是再整理一次")

        XCTAssertFalse(detail((.summarize, .failed)).offersTranscription(.failed(.summarize, "")), "那一條就是「開始轉錄」")
        XCTAssertFalse(detail((.transcribe, .failed)).offersTranscription(.failed(.transcribe, "")))
        XCTAssertFalse(detail((.transcribe, .cancelled)).offersTranscription(.cancelled))
        for status in [MeetingStatus.recording, .queued, .transcribing(nil, ""), .summarizing] {
            XCTAssertFalse(detail(nil).offersTranscription(status), "\(status)")
        }
        XCTAssertFalse(detail(nil, segments: 1).offersTranscription(.done))
        XCTAssertFalse(detail(nil, audio: false).offersTranscription(.done), "沒有錄音")
        XCTAssertFalse(detail(nil, trashed: true).offersTranscription(.done), "垃圾桶裡的要先還原")
    }

    /// 比方案的單場上限長而沒轉錄的，剪短、分成兩場之後自己再轉（R174.3）
    func testShortenedRecordingIsTranscribedAgain() throws {
        let db = try makeDatabase()
        func meeting(_ failure: (JobStatus, String?)?, transcribed: Bool = false) throws -> Int64 {
            let id = try insertMeeting(db)
            if transcribed {
                try db.saveTranscript(id, segments: [Segment(meetingId: id, seq: 0, start: 0, end: 40, text: "一", lowConfidence: false, speaker: 1, kind: "final")],
                                      duration: 40, speakerCount: 1)
            }
            if let failure {
                let job = try XCTUnwrap(try db.enqueue(id, kind: .transcribe).id)
                XCTAssertEqual(try db.claimNext(lane: .transcribe)?.id, job)   // 真的開始跑過（合併進來補的那種沒有）
                try db.finish(job, status: failure.0, error: "太長", errorKind: failure.1)
            }
            return id
        }
        func edit(_ pieces: [(Int64, Double, Double)], cut: Double? = nil) throws -> AppDatabase.EditOutcome {
            let plan = EditPlan(pieces: pieces.map { EditPlan.Piece(meetingId: $0.0, start: $0.1, end: $0.2) })
            return try XCTUnwrap(try db.applyEdit(pieces[0].0, plan: plan, cut: cut, splitTitle: "（2）", audioExtension: nil))
        }
        let tooLong = ServerTranscriber.TooLong(message: "").logSummary
        XCTAssertEqual(tooLong, ServerTranscriber.TooLong.kind)

        // 剪短：有筆記也一樣先轉錄，不排整理。用 6.4.0 編輯過、後面多了一個失敗的整理也算
        let id = try meeting((.failed, tooLong))
        try db.updateUserNotes(id, "要追的事")
        try db.finish(try XCTUnwrap(try db.enqueue(id, kind: .summarize).id), status: .failed, error: "還沒有逐字稿")
        let shorter = try edit([(id, 0, 26)])
        XCTAssertEqual(shorter.retranscribe, [id])
        XCTAssertEqual(shorter.resummarize, [])
        // 分成兩場：兩場都轉
        let split = try edit([(id, 0, 26)], cut: 13)
        XCTAssertEqual(split.retranscribe, [id, try XCTUnwrap(split.created?.id)])

        // 別的原因、自己取消的：照舊等使用者按「重試」（R107.12）
        for failure in [(JobStatus.failed, "NSURLErrorDomain -1009"), (.failed, nil), (.cancelled, nil)] as [(JobStatus, String?)] {
            XCTAssertEqual(try edit([(try meeting(failure), 0, 26)]).retranscribe, [], "\(failure)")
        }
        XCTAssertEqual(try edit([(try meeting(nil), 0, 26)]).retranscribe, [])
        // 已經有逐字稿的會整份換掉：重新轉錄被拒絕的照舊重新整理，合併進轉錄過的等使用者按「重試」確認
        let done = try meeting((.failed, tooLong), transcribed: true)
        let again = try edit([(done, 0, 26)])
        XCTAssertEqual(again.retranscribe, [])
        XCTAssertEqual(again.resummarize, [done])
        let merged = try edit([(try meeting(nil, transcribed: true), 0, 40), (try meeting((.failed, tooLong)), 0, 26)])
        XCTAssertEqual(merged.retranscribe, [])
        XCTAssertEqual(merged.resummarize, [])
    }
}
