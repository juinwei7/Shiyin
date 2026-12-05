import XCTest
@testable import Shiyin

/// 工作佇列的 SQL（design §20.5、§96.1），用暫存資料庫
final class JobQueueTests: ShiyinTestCase {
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
}
