import GRDB
import XCTest
@testable import Shiyin

/// 編輯會議、還原之後，工作紀錄跟著那一份錄音走（R107.12、design §81.1、§81.3）
final class MeetingEditJobsTests: ShiyinTestCase {
    private func meeting(_ db: AppDatabase, transcribed: Bool = true) throws -> Int64 {
        let id = try insertMeeting(db)
        if transcribed {
            try db.saveTranscript(id, segments: (0..<4).map {
                Segment(meetingId: id, seq: $0, start: Double($0 * 10), end: Double($0 * 10 + 9), text: "第 \($0 + 1) 句", lowConfidence: false, speaker: 1, kind: "final")
            }, duration: 40, speakerCount: 1)
        }
        return id
    }

    private func cut(_ db: AppDatabase, _ id: Int64, _ start: Double, _ end: Double) throws -> AppDatabase.EditOutcome {
        try XCTUnwrap(try db.applyEdit(id, plan: EditPlan(pieces: [EditPlan.Piece(meetingId: id, start: start, end: end)]), cut: nil, splitTitle: "", audioExtension: nil))
    }

    /// 剪過之後「重試」不能接著拿剪之前送上去的那一份，也不能照剪之前的秒數只轉一段；別場的不動
    func testEditForgetsTheOldTranscription() throws {
        let db = try makeDatabase()
        let id = try meeting(db), other = try meeting(db)
        for (meetingId, status, remote) in [(id, JobStatus.done, "done"), (id, .cancelled, "cancelled"), (id, .failed, "failed"), (other, .failed, "other")] {
            let job = try db.enqueue(meetingId, kind: .transcribe, payload: #"{"until":30,"remoteId":"\#(remote)","detected":"en","detectedFrom":"zh"}"#)
            try db.finish(try XCTUnwrap(job.id), status: status)
        }
        XCTAssertEqual(try db.transcribedUntil(id), 30)

        XCTAssertEqual(try cut(db, id, 10, 40).serverJobs, ["cancelled", "failed"])
        XCTAssertNil(try XCTUnwrap(try db.latestJob(id)).payload)
        XCTAssertNil(try db.transcribedUntil(id))
        XCTAssertNotNil(try XCTUnwrap(try db.latestJob(other)).payload)
        // 再剪一次：已經清掉了
        XCTAssertEqual(try cut(db, id, 0, 20).serverJobs, [])
    }

    /// 還原之後，編輯過那一份的整理失敗、重新轉錄不留著：狀態、失敗的提示回到編輯前
    func testRestoreDropsTheJobsOfTheEditedMeeting() throws {
        let db = try makeDatabase()
        let id = try meeting(db), other = try meeting(db)
        let before = try XCTUnwrap(try db.enqueue(id, kind: .transcribe).id)
        try db.finish(before, status: .done)
        _ = try cut(db, id, 10, 40)
        for (kind, payload) in [(JobKind.transcribe, #"{"remoteId":"edited"}"#), (.clean, nil), (.summarize, nil)] {
            try db.finish(try XCTUnwrap(try db.enqueue(id, kind: kind, payload: payload).id), status: .failed, error: "失敗")
        }
        let failed = try XCTUnwrap(try db.enqueue(other, kind: .summarize).id)
        try db.finish(failed, status: .failed)

        XCTAssertEqual(try XCTUnwrap(try db.restoreEdit(id)).serverJobs, ["edited"])
        XCTAssertEqual(try db.latestJob(id)?.id, before)
        XCTAssertNil(try db.lastJob(id, kind: .clean))
        XCTAssertEqual(try db.latestJob(other)?.id, failed)
    }

    /// 轉錄沒成功的錄音剪接之後，在哪一場、那一場就看得到失敗和「重試」；有筆記也不自動整理（整理好會把失敗蓋掉）
    func testUntranscribedRecordingStaysVisible() throws {
        let db = try makeDatabase()
        let id = try meeting(db, transcribed: false), done = try meeting(db)
        try db.updateUserNotes(id, "要追的事")
        try db.finish(try XCTUnwrap(try db.enqueue(id, kind: .transcribe, payload: #"{"remoteId":"before"}"#).id), status: .failed, error: "沒有網路", errorKind: "offline")
        func failure(_ meetingId: Int64) throws -> [String?] {
            let job = try XCTUnwrap(try db.latestJob(meetingId))
            return [job.kind.rawValue, job.status.rawValue, job.error, job.errorKind, job.payload]
        }
        let failed: [String?] = ["transcribe", "failed", "沒有網路", "offline", nil]

        // 分成兩場：兩場都還沒轉錄
        let split = try XCTUnwrap(try db.applyEdit(id, plan: EditPlan(pieces: [EditPlan.Piece(meetingId: id, start: 0, end: 40)]), cut: 20, splitTitle: "（2）", audioExtension: nil))
        XCTAssertEqual(split.resummarize, [])
        XCTAssertEqual(try failure(id), failed)
        XCTAssertEqual(try failure(try XCTUnwrap(split.created?.id)), failed)

        // 合併進轉錄過的：合併後的錄音有一段還沒轉錄
        let merged = try XCTUnwrap(try db.applyEdit(done, plan: EditPlan(pieces: [EditPlan.Piece(meetingId: done, start: 0, end: 40), EditPlan.Piece(meetingId: id, start: 0, end: 20)]),
                                                    cut: nil, splitTitle: "", audioExtension: nil))
        XCTAssertEqual(merged.resummarize, [])
        XCTAssertEqual(try failure(done), failed)
        // 合併後再剪一次：還沒轉錄的那一段還在，一樣看得到、不整理
        XCTAssertTrue(try db.hasFailedTranscription(done))
        XCTAssertEqual(try cut(db, done, 0, 50).resummarize, [])
        XCTAssertEqual(try failure(done), failed)
        // 重試成功之後照舊整理
        try db.finish(try XCTUnwrap(try db.enqueue(done, kind: .transcribe).id), status: .done)
        XCTAssertFalse(try db.hasFailedTranscription(done))
        XCTAssertEqual(try cut(db, done, 0, 30).resummarize, [done])
        _ = try db.restoreEdit(done)
        XCTAssertNil(try db.latestJob(done))

        // 反過來合併（還沒轉錄的在前面）、分出去的再剪：有了逐字稿，那一段一樣還沒轉錄
        let reversed = try XCTUnwrap(try db.applyEdit(id, plan: EditPlan(pieces: [EditPlan.Piece(meetingId: id, start: 0, end: 20), EditPlan.Piece(meetingId: done, start: 0, end: 40)]),
                                                      cut: 30, splitTitle: "（2）", audioExtension: nil))
        for meetingId in [id, try XCTUnwrap(reversed.created?.id)] {
            XCTAssertFalse(try db.segments(meetingId).isEmpty)
            XCTAssertEqual(try cut(db, meetingId, 0, 30).resummarize, [])
            XCTAssertEqual(try failure(meetingId), failed)
        }
        _ = try db.restoreEdit(id)

        // 重新轉錄沒成功的也一樣：失敗還在、不整理；之後自己整理過就照舊
        try db.finish(try XCTUnwrap(try db.enqueue(done, kind: .transcribe).id), status: .failed)
        XCTAssertEqual(try cut(db, done, 0, 30).resummarize, [])
        try db.finish(try XCTUnwrap(try db.enqueue(done, kind: .summarize).id), status: .done)
        XCTAssertEqual(try cut(db, done, 0, 20).resummarize, [done])
        // 剪到一句都不剩：沒有東西可以整理
        XCTAssertEqual(try cut(db, done, 0, 0.5).resummarize, [])
    }

    /// 轉錄失敗後面還有草稿紀錄（狀態只看最後一個工作）：剪接後補上失敗，不把它當成轉錄好了；還原後回到剪接前
    func testDraftDoesNotHideTheFailure() throws {
        let db = try makeDatabase()
        let id = try meeting(db, transcribed: false)
        try db.updateUserNotes(id, "要追的事")
        try db.finish(try XCTUnwrap(try db.enqueue(id, kind: .transcribe).id), status: .failed, error: "沒有網路")
        let draft = try XCTUnwrap(try db.enqueue(id, kind: .summarize, payload: #"{"draft":true}"#).id)
        try db.finish(draft, status: .done)
        XCTAssertTrue(try db.hasFailedTranscription(id))
        XCTAssertEqual(try cut(db, id, 0, 20).resummarize, [])
        let latest = try XCTUnwrap(try db.latestJob(id))
        XCTAssertEqual([latest.kind.rawValue, latest.status.rawValue, latest.error], ["transcribe", "failed", "沒有網路"])
        // 最後一個已經是它了：再剪一次不會越補越多
        _ = try cut(db, id, 0, 10)
        XCTAssertEqual(try db.latestJob(id)?.id, latest.id)
        _ = try db.restoreEdit(id)
        XCTAssertEqual(try db.latestJob(id)?.id, draft)
    }

    /// 編輯前就失敗的，還原後照樣是失敗、可以重試
    func testRestoreKeepsTheFailureFromBeforeTheEdit() throws {
        let db = try makeDatabase()
        let id = try meeting(db, transcribed: false)
        let failed = try XCTUnwrap(try db.enqueue(id, kind: .transcribe).id)
        try db.finish(failed, status: .failed, error: "沒有網路")
        _ = try cut(db, id, 0, 20)
        try db.finish(try XCTUnwrap(try db.enqueue(id, kind: .transcribe).id), status: .done)
        _ = try db.restoreEdit(id)
        let latest = try XCTUnwrap(try db.latestJob(id))
        XCTAssertEqual([latest.id == failed, latest.status == .failed], [true, true])
    }

    /// 這次修正之前就編輯過的會議（快照沒有 lastJobId）：照編輯的時間分
    func testRestoreOfAnOlderSnapshotUsesTheEditTime() throws {
        let db = try makeDatabase()
        let id = try meeting(db)
        let before = try XCTUnwrap(try db.enqueue(id, kind: .summarize).id)
        try db.finish(before, status: .done)
        _ = try cut(db, id, 10, 40)
        let after = try XCTUnwrap(try db.enqueue(id, kind: .summarize).id)
        try db.finish(after, status: .failed)
        try db.pool.write { d in
            let snapshot = try XCTUnwrap(try String.fetchOne(d, sql: "SELECT snapshot FROM meeting_edits WHERE meeting_id = ?", arguments: [id]))
            var object = try XCTUnwrap(try JSONSerialization.jsonObject(with: Data(snapshot.utf8)) as? [String: Any])
            XCTAssertEqual((object.removeValue(forKey: "lastJobId") as? NSNumber)?.int64Value, before)
            try d.execute(sql: "UPDATE meeting_edits SET snapshot = ?, created_at = '2026-12-20T03:00:00Z' WHERE meeting_id = ?",
                          arguments: [String(decoding: try JSONSerialization.data(withJSONObject: object), as: UTF8.self), id])
            try d.execute(sql: "UPDATE jobs SET created_at = '2026-12-20T02:59:59Z' WHERE id = ?", arguments: [before])
            try d.execute(sql: "UPDATE jobs SET created_at = '2026-12-20T03:00:00Z' WHERE id = ?", arguments: [after])
        }
        XCTAssertNotNil(try db.restoreEdit(id))
        XCTAssertEqual(try db.latestJob(id)?.id, before)
    }

    /// 沒轉錄過的（只有即時逐字稿也算還沒）、沒有筆記：沒有東西可以整理，不排
    func testNothingToSummarize() throws {
        let db = try makeDatabase()
        XCTAssertEqual(try cut(db, try meeting(db), 0, 20).resummarize.count, 1)
        let id = try meeting(db, transcribed: false)
        XCTAssertEqual(try cut(db, id, 0, 20).resummarize, [])
        try db.appendLiveSegment(id, start: 0, end: 1, text: "大家好")
        XCTAssertEqual(try cut(db, id, 0, 20).resummarize, [])
        try db.updateUserNotes(id, "要追的事")
        XCTAssertEqual(try cut(db, id, 0, 20).resummarize, [id])
    }
}
