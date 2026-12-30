import XCTest
@testable import Shiyin

/// 工作佇列的 SQL（design §20.5、§96.1），用暫存資料庫
final class JobQueueTests: ShiyinTestCase {
    /// 整場確認換的語言跟著伺服器上的工作記在 payload（design §138.3）：重開接著等的照它；不在伺服器上了就清掉、重新偵測；
    /// 舊版存的 payload（沒有語言）照樣讀得到
    func testDetectedLanguageStaysWithTheServerJob() throws {
        let start = TranscribePayload(until: 19.5)
        let sent = start.with(remoteId: "job1", detected: .en, from: .zh)
        let read = try JSONDecoder().decode(TranscribePayload.self, from: JSONEncoder().encode(sent))
        XCTAssertEqual([read.remoteId, read.detected, read.detectedFrom], ["job1", "en", "zh"])
        XCTAssertEqual(read.until, 19.5)
        let back = read.with(remoteId: nil, detected: .en, from: .zh)
        XCTAssertEqual([back.remoteId, back.detected, back.detectedFrom], [nil, nil, nil])
        XCTAssertEqual(back.until, 19.5)
        // 沒換語言的不記
        XCTAssertNil(start.with(remoteId: "job1", detected: nil, from: .zh).detectedFrom)
        let old = try JSONDecoder().decode(TranscribePayload.self, from: Data(#"{"remoteId":"job1"}"#.utf8))
        XCTAssertEqual([old.remoteId, old.detected], ["job1", nil])
    }

    /// 失敗、取消之後再轉一次（design §138.3）：取消的、自己選過語言的重新送，只留「轉到第幾秒」；其他的接著拿伺服器上那份
    func testRetryingACancelledTranscriptionStartsOver() throws {
        let sent = String(decoding: try JSONEncoder().encode(TranscribePayload(until: 9.5).with(remoteId: "job1", detected: .en, from: .zh)), as: UTF8.self)
        for (cancelled, chosen) in [(true, false), (false, true), (true, true)] {
            let again = try JSONDecoder().decode(TranscribePayload.self, from: Data(XCTUnwrap(TranscribePayload.retrying(sent, cancelled: cancelled, languageChosen: chosen)).utf8))
            XCTAssertEqual(again.until, 9.5)
            XCTAssertEqual([again.remoteId, again.detected, again.detectedFrom], [nil, nil, nil])
        }
        XCTAssertEqual(TranscribePayload.retrying(sent, cancelled: false, languageChosen: false), sent)
        XCTAssertNil(TranscribePayload.retrying(nil, cancelled: true, languageChosen: true))
    }

    /// 偵測到的語言跟逐字稿一起存（design §138.3）：說話者的預設名字照新的語言；使用者自己選過的不動
    func testDetectedLanguageIsSavedWithTheTranscript() throws {
        let db = try makeDatabase()
        let heard = try insertMeeting(db), chosen = try insertMeeting(db)
        try db.setLanguage(chosen, .ja, source: .manual)
        for id in [heard, chosen] {
            let line = Segment(id: nil, meetingId: id, seq: 0, start: 0, end: 1, text: "hello", lowConfidence: false, speaker: 1)
            try db.saveTranscript(id, segments: [line], duration: 1, speakerCount: 1, detected: (.en, .zh))
        }
        let saved = try XCTUnwrap(db.meeting(heard)), kept = try XCTUnwrap(db.meeting(chosen))
        XCTAssertEqual([saved.language, saved.languageSource, saved.detectedFrom], ["en", "detected", "zh"])
        XCTAssertEqual([kept.language, kept.languageSource, kept.detectedFrom], ["ja", "manual", nil])
        XCTAssertEqual(try db.speakers(heard).map(\.name), [MeetingLanguage.en.defaultSpeaker(1)])
        XCTAssertEqual(try db.speakers(chosen).map(\.name), [MeetingLanguage.ja.defaultSpeaker(1)])
    }

    func testClaimOrderAndLanes() throws {
        let db = try makeDatabase()
        let a = try insertMeeting(db), b = try insertMeeting(db)
        let first = try db.enqueue(a, kind: .transcribe)
        _ = try db.enqueue(b, kind: .transcribe)
        _ = try db.enqueue(a, kind: .summarize)
        // 轉錄線只拿轉錄線的工作，照排的順序
        let claimed = try XCTUnwrap(db.claimNext(lane: .transcribe))
        XCTAssertEqual(claimed.id, first.id)
        XCTAssertEqual(try db.jobStatus(claimed.id!), .running)
        XCTAssertEqual(try db.claimNext(lane: .llm)?.kind, .summarize)
        XCTAssertEqual(try db.claimNext(lane: .transcribe)?.meetingId, b)
        XCTAssertNil(try db.claimNext(lane: .transcribe))
    }

    /// 依回答修正進行中又送回答（design §31.2）：只有 revise 時可以接著排；還有別種工作（整理、壓縮…）時要擋
    func testActiveJobsExceptRevise() throws {
        let db = try makeDatabase()
        let a = try insertMeeting(db)
        XCTAssertFalse(try db.hasActiveJobs(a))
        _ = try db.enqueue(a, kind: .revise)
        XCTAssertTrue(try db.hasActiveJobs(a))
        XCTAssertFalse(try db.hasActiveJobs(a, except: .revise))
        _ = try db.enqueue(a, kind: .summarize)
        XCTAssertTrue(try db.hasActiveJobs(a, except: .revise))
    }

    /// 紀錄能不能改（會議頁的 notesLocked、人物頁的待辦）：轉錄、整理排著或在跑都不能；壓縮、校正這些輔助的可以（壓縮會排在別場的轉錄後面，
    /// 等很久）；轉錄還在排隊、先看到草稿的可以（design §21.3、§60.2）
    @MainActor func testNotesLockIgnoresAuxiliaryJobs() throws {
        let db = try makeDatabase()
        let a = try insertMeeting(db)
        for kind in JobKind.allCases where kind.isAuxiliary { _ = try db.enqueue(a, kind: kind) }
        XCTAssertNil(try db.latestJob(a), "狀態不看輔助的工作")
        XCTAssertFalse(AppModel.notesLocked(.done, latestJob: nil, draft: false))
        for kind in [JobKind.transcribe, .summarize, .revise] {
            let job = try db.enqueue(a, kind: kind)
            XCTAssertEqual(try db.latestJob(a)?.id, job.id)
            XCTAssertTrue(AppModel.notesLocked(.queued, latestJob: job, draft: false))
            XCTAssertEqual(AppModel.notesLocked(.queued, latestJob: job, draft: true), kind != .transcribe)
            XCTAssertTrue(AppModel.notesLocked(kind == .transcribe ? .transcribing(0.5, "") : .summarizing, latestJob: job, draft: true))
        }
    }

    /// 正常結束：執行中的改回排隊，不算意外結束（design §20.5、§20.12）
    func testReleaseRunningIsNotACrash() throws {
        let db = try makeDatabase()
        let job = try db.enqueue(try insertMeeting(db), kind: .transcribe)
        _ = try db.claimNext(lane: .transcribe)
        try db.releaseRunning()
        XCTAssertEqual(try db.jobStatus(job.id!), .queued)
        let again = try XCTUnwrap(db.claimNext(lane: .transcribe))
        XCTAssertEqual(again.crashes, 0)
    }

    /// 意外結束：第 1 次改回排隊，第 2 次標成失敗、不再自動重跑
    func testCrashTwiceFails() throws {
        let db = try makeDatabase()
        let job = try db.enqueue(try insertMeeting(db), kind: .transcribe)
        _ = try db.claimNext(lane: .transcribe)
        try db.requeueRunning()
        XCTAssertEqual(try db.jobStatus(job.id!), .queued)
        _ = try db.claimNext(lane: .transcribe)
        try db.requeueRunning()
        XCTAssertEqual(try db.jobStatus(job.id!), .failed)
        XCTAssertNil(try db.claimNext(lane: .transcribe))
    }

    func testCancelJobs() throws {
        let db = try makeDatabase()
        let meeting = try insertMeeting(db)
        let running = try db.enqueue(meeting, kind: .transcribe)
        let queued = try db.enqueue(meeting, kind: .summarize)
        _ = try db.claimNext(lane: .transcribe)
        XCTAssertEqual(try db.cancelJobs(meeting), [running.id!])
        XCTAssertEqual(try db.jobStatus(running.id!), .cancelled)
        XCTAssertEqual(try db.jobStatus(queued.id!), .cancelled)
    }

    /// 別台轉好的逐字稿同步過來（design §117.3）：這台在跑、排著、失敗、取消的轉錄都算做完（不再寫「轉錄失敗」「已取消轉錄」），
    /// 其他排著的取消；還留在伺服器上的交出來刪掉，在跑的那個自己會刪。別場的不動
    func testSupersedeJobs() throws {
        let db = try makeDatabase()
        let meeting = try insertMeeting(db), other = try insertMeeting(db)
        func transcribe(_ id: Int64, _ remote: String, _ status: JobStatus) throws -> Int64 {
            let job = try db.enqueue(id, kind: .transcribe, payload: #"{"remoteId":"\#(remote)"}"#).id!
            _ = try db.claimNext(lane: .transcribe)
            if status != .running { try db.finish(job, status: status, error: "連不上", errorKind: "NSURLErrorDomain -1009") }
            return job
        }
        let failed = try transcribe(meeting, "failed", .failed), cancelled = try transcribe(meeting, "cancelled", .cancelled)
        let elsewhere = try transcribe(other, "other", .failed), running = try transcribe(meeting, "running", .running)
        let queued = try db.enqueue(meeting, kind: .transcribe, payload: #"{"remoteId":"queued"}"#).id!
        let summary = try db.enqueue(meeting, kind: .summarize).id!
        let draft = try db.enqueue(meeting, kind: .summarize, payload: #"{"draft":true}"#)
        try db.finish(draft.id!, status: .failed, error: "額度用完了")
        try db.setJobPayload(running, #"{"until":30}"#)   // 只轉到沒人說話之前（別台轉的是整份）
        let result = try db.supersedeJobs(meeting)
        XCTAssertEqual(result.running, [running])
        XCTAssertEqual(result.serverJobs, ["failed", "cancelled", "queued"])
        for job in [failed, cancelled, running, queued] { XCTAssertEqual(try db.jobStatus(job), .done) }
        for job in [summary, draft.id!] { XCTAssertEqual(try db.jobStatus(job), .cancelled) }
        XCTAssertEqual(try db.jobStatus(elsewhere), .failed)
        XCTAssertNil(try db.latestJob(meeting)?.error)
        XCTAssertNil(try db.transcribedUntil(meeting))
    }

    /// 側欄的一列（單獨重查跟整份清單算出來的要一樣，design §20.13 的局部重讀）
    func testMeetingRowMatchesList() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        _ = try db.enqueue(id, kind: .transcribe)
        let fromList = try XCTUnwrap(db.meetingRows().first { $0.id == id })
        XCTAssertEqual(try db.meetingRow(id), fromList)
        XCTAssertNil(try db.meetingRow(9999))
    }

    /// 草稿紀錄排在轉錄後面（design §21.3）：會議的狀態照轉錄的，草稿好了、失敗、取消都不會蓋住轉錄排隊中、失敗、取消；之後的正式整理照舊
    func testStatusSkipsTheDraft() throws {
        let db = try makeDatabase()
        let draftPayload = String(decoding: try JSONEncoder().encode(SummarizePayload(draft: true)), as: UTF8.self)
        for status in [JobStatus.queued, .failed, .cancelled, .done] {
            for draftStatus in [JobStatus.queued, .done, .failed, .cancelled] {
                let id = try insertMeeting(db)
                func add(_ kind: JobKind, _ payload: String?, _ status: JobStatus) throws -> Int64 {
                    let job = try XCTUnwrap(try db.enqueue(id, kind: kind, payload: payload).id)
                    if status != .queued { try db.finish(job, status: status, error: status == .failed ? "沒有網路" : nil) }
                    return job
                }
                func latest() throws -> Int64? {
                    let row = try XCTUnwrap(db.meetingRows().first { $0.id == id })
                    XCTAssertEqual(try db.meetingRow(id), row)
                    XCTAssertEqual(try db.latestJob(id), row.latestJob)
                    return row.latestJob?.id
                }
                let transcribe = try add(.transcribe, nil, status)
                let draft = try add(.summarize, draftPayload, draftStatus)
                // 轉錄好了照舊算：整理工具出問題、正式整理沒排時，草稿失敗的原因還要看得到
                XCTAssertEqual(try latest(), status == .done ? draft : transcribe, "\(status)、草稿 \(draftStatus)")
                for payload in [nil, #"{"draft":false,"people":true}"#] {
                    let summary = try add(.summarize, payload, .done)
                    XCTAssertEqual(try latest(), summary)
                }
            }
        }
    }

    /// 改過的草稿復原、換回之前的版本（design §21.3）：還沒有正式逐字稿時照舊算草稿，有了就不算
    func testRestoringAVersionOfTheDraft() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        func edit(_ text: String) throws { try db.saveNotes(id, notes: MeetingNotes(title: text), by: nil, reason: "手動編輯") }
        func state() throws -> String { let m = try XCTUnwrap(db.meeting(id)); return "\(m.decodedNotes?.title ?? "") \(m.notesDraft)" }
        try db.saveNotes(id, notes: MeetingNotes(title: "草稿"), by: nil, reason: "草稿", source: .draft)
        try edit("改一次")
        XCTAssertTrue(try db.undoNotes(id))
        XCTAssertEqual(try state(), "草稿 2")
        try edit("改兩次")
        let first = try XCTUnwrap(db.notesHistory(id).last?.versionId)
        XCTAssertTrue(try db.useNotesVersion(id, versionId: first))
        XCTAssertEqual(try state(), "草稿 2")
        try db.saveTranscript(id, segments: [Segment(meetingId: id, seq: 0, start: 0, end: 3, text: "一", lowConfidence: false, speaker: 1)],
                              duration: 3, speakerCount: 1)
        XCTAssertTrue(try db.undoNotes(id))
        XCTAssertEqual(try state(), "改兩次 0")
    }

    /// 「重試」：草稿改排正式整理（正式逐字稿已經好了，再排草稿會直接跳過）；其他的照原本的
    func testRetryingTheDraftIsAFormalSummary() throws {
        func encode(_ payload: SummarizePayload) throws -> String { String(decoding: try JSONEncoder().encode(payload), as: UTF8.self) }
        XCTAssertNil(SummarizePayload.retrying(nil))
        XCTAssertNil(SummarizePayload.retrying(try encode(SummarizePayload(draft: true))))
        for payload in [SummarizePayload(people: true), SummarizePayload(review: true)] {
            let text = try encode(payload)   // 只編一次：JSONEncoder 每次的鍵順序不一定一樣
            XCTAssertEqual(SummarizePayload.retrying(text), text)
        }
    }

    /// 剩餘時間（design §36.3）：在伺服器上排隊、等伺服器時沒有，也不顯示百分比；排完隊從開始轉的時候算
    @MainActor
    func testRemainingSkipsServerQueue() throws {
        let db = try makeDatabase()
        let job = try db.enqueue(try insertMeeting(db), kind: .transcribe)
        let now = Date()
        var running = JobRunner.Running(job: job, startedAt: now.addingTimeInterval(-180))
        // 沒有經過伺服器：同以前，經過的時間 ÷ 進度
        running.progress = 0.25
        XCTAssertEqual(try XCTUnwrap(running.remaining), 540, accuracy: 1)
        // 伺服器上排隊：進度停在 0.1，不顯示百分比、沒有剩餘時間
        running.progress = 0.1
        running.server = ServerNote(text: "", queued: true)
        XCTAssertNil(running.shownProgress)
        XCTAssertNil(running.remaining)
        running.server = ServerNote(text: "拾音雲端忙碌中，30 秒後自動再試", waiting: true)
        XCTAssertNil(running.remaining)
        // 開始轉了一分鐘、走到 0.5：剩下 0.5 ÷（0.4 ÷ 60 秒）＝ 75 秒，排隊的三分鐘不算
        running.server = ServerNote(text: "")
        running.estimateFrom = (now.addingTimeInterval(-60), 0.1)
        running.progress = 0.5
        XCTAssertEqual(running.shownProgress, 0.5)
        XCTAssertEqual(try XCTUnwrap(running.remaining), 75, accuracy: 1)
    }
}
