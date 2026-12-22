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

    /// 側欄的一列（單獨重查跟整份清單算出來的要一樣，design §20.13 的局部重讀）
    func testMeetingRowMatchesList() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        _ = try db.enqueue(id, kind: .transcribe)
        let fromList = try XCTUnwrap(db.meetingRows().first { $0.id == id })
        XCTAssertEqual(try db.meetingRow(id), fromList)
        XCTAssertNil(try db.meetingRow(9999))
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
