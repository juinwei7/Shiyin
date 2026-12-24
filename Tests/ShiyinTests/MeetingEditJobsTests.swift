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
            // 按了「重試」又沒成功：那一段還是沒轉錄
            try run(db, meetingId, .cancelled)
            XCTAssertEqual(try cut(db, meetingId, 0, 29).resummarize, [])
        }
        // 自己整理過就照舊
        try db.finish(try XCTUnwrap(try db.enqueue(id, kind: .summarize).id), status: .done)
        XCTAssertEqual(try cut(db, id, 0, 28).resummarize, [id])
        _ = try db.restoreEdit(id)
        XCTAssertEqual(try cut(db, done, 0, 20).resummarize, [done])
        // 剪到一句都不剩：沒有東西可以整理
        XCTAssertEqual(try cut(db, done, 0, 0.5).resummarize, [])
    }

    /// 真的開始跑過的轉錄（取消、失敗的那種）
    private func run(_ db: AppDatabase, _ id: Int64, _ status: JobStatus, errorKind: String? = nil) throws {
        let job = try XCTUnwrap(try db.enqueue(id, kind: .transcribe).id)
        XCTAssertEqual(try db.claimNext(lane: .transcribe)?.id, job)
        try db.finish(job, status: status, error: status == .failed ? "失敗" : nil, errorKind: errorKind)
    }

    /// 重新轉錄取消、失敗過的：原本那份逐字稿是完整的，剪接、分成兩場、合併都照舊整理，不然紀錄裡還是剪掉的內容
    func testUnfinishedRetranscriptionStillSummarizes() throws {
        let db = try makeDatabase()
        for status in [JobStatus.cancelled, .failed] {
            let id = try meeting(db), other = try meeting(db)
            for meetingId in [id, other] {
                try run(db, meetingId, .done)
                try run(db, meetingId, status)
                XCTAssertFalse(try db.hasFailedTranscription(meetingId))
            }
            XCTAssertEqual(try cut(db, id, 10, 40).resummarize, [id])
            let split = try XCTUnwrap(try db.applyEdit(id, plan: EditPlan(pieces: [EditPlan.Piece(meetingId: id, start: 0, end: 30)]), cut: 20, splitTitle: "（2）", audioExtension: nil))
            let created = try XCTUnwrap(split.created?.id)
            XCTAssertEqual(split.resummarize, [id, created])
            XCTAssertNil(try db.latestJob(created))
            // 合併進正常的那場：不會把「已取消」帶過去
            let normal = try meeting(db)
            try run(db, normal, .done)
            let merged = try XCTUnwrap(try db.applyEdit(normal, plan: EditPlan(pieces: [EditPlan.Piece(meetingId: normal, start: 0, end: 40), EditPlan.Piece(meetingId: other, start: 0, end: 40)]),
                                                        cut: nil, splitTitle: "", audioExtension: nil))
            XCTAssertEqual(merged.resummarize, [normal])
            XCTAssertEqual(try db.latestJob(normal)?.status, .done)
        }
    }

    /// 沒人說話的錄音整段都轉過了：不管合併進來還是合併別場，都照舊整理，不會變成「轉錄失敗」
    func testSilentRecordingCountsAsTranscribed() throws {
        let db = try makeDatabase()
        let silent = try meeting(db, transcribed: false), id = try meeting(db)
        try run(db, id, .done)
        try run(db, silent, .failed, errorKind: WhisperError.empty.logSummary)
        XCTAssertFalse(try db.hasFailedTranscription(silent))
        XCTAssertEqual(try cut(db, silent, 0, 20).resummarize, [])
        func merge(_ first: Int64, _ second: Int64) throws -> [Int64] {
            try XCTUnwrap(try db.applyEdit(first, plan: EditPlan(pieces: [EditPlan.Piece(meetingId: first, start: 0, end: 20), EditPlan.Piece(meetingId: second, start: 0, end: 20)]),
                                           cut: nil, splitTitle: "", audioExtension: nil)).resummarize
        }
        XCTAssertEqual(try merge(id, silent), [id])
        XCTAssertEqual(try db.latestJob(id)?.status, .done)
        _ = try db.restoreEdit(id)
        XCTAssertEqual(try merge(silent, id), [silent])
    }

    /// 轉錄失敗後面還有草稿紀錄（狀態不看草稿，design §21.3）：剪接後失敗還在，不把它當成轉錄好了，也不會越補越多
    func testDraftDoesNotHideTheFailure() throws {
        let db = try makeDatabase()
        let id = try meeting(db, transcribed: false)
        try db.updateUserNotes(id, "要追的事")
        let failed = try XCTUnwrap(try db.enqueue(id, kind: .transcribe).id)
        try db.finish(failed, status: .failed, error: "沒有網路")
        try db.finish(try XCTUnwrap(try db.enqueue(id, kind: .summarize, payload: #"{"draft":true}"#).id), status: .done)
        XCTAssertTrue(try db.hasFailedTranscription(id))
        for end in [20.0, 10] {
            XCTAssertEqual(try cut(db, id, 0, end).resummarize, [])
            XCTAssertEqual(try db.latestJob(id)?.id, failed)
        }
        _ = try db.restoreEdit(id)
        XCTAssertEqual(try db.latestJob(id)?.id, failed)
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

    /// 合併清掉來自哪個分享、編輯後重新轉錄換掉會議語言：還原時放回編輯前的；以前存的快照沒有記，不動現在的
    func testRestoreBringsBackLanguageAndShare() throws {
        let db = try makeDatabase()
        for recorded in [true, false] {
            let id = try meeting(db), other = try meeting(db)
            var before = try XCTUnwrap(db.meeting(id))
            (before.language, before.languageSource, before.detectedFrom, before.sharedId) = ("en", "detected", "zh", "share")
            try db.updateMeeting(before)
            _ = try db.applyEdit(id, plan: EditPlan(pieces: [.init(meetingId: id, start: 0, end: 40), .init(meetingId: other, start: 0, end: 20)]),
                                 cut: nil, splitTitle: "", audioExtension: nil)
            XCTAssertNil(try db.meeting(id)?.sharedId)
            try db.setLanguage(id, .ja, source: .detected, detectedFrom: .en)
            if !recorded {
                try db.pool.write { d in
                    let snapshot = try XCTUnwrap(try String.fetchOne(d, sql: "SELECT snapshot FROM meeting_edits WHERE meeting_id = ?", arguments: [id]))
                    var object = try XCTUnwrap(try JSONSerialization.jsonObject(with: Data(snapshot.utf8)) as? [String: Any])
                    for key in ["language", "languageSource", "detectedFrom", "sharedId"] { XCTAssertNotNil(object.removeValue(forKey: key)) }
                    try d.execute(sql: "UPDATE meeting_edits SET snapshot = ? WHERE meeting_id = ?",
                                  arguments: [String(decoding: try JSONSerialization.data(withJSONObject: object), as: UTF8.self), id])
                }
            }
            XCTAssertNotNil(try db.restoreEdit(id))
            let after = try XCTUnwrap(db.meeting(id))
            XCTAssertEqual([after.language, after.languageSource, after.detectedFrom, after.sharedId],
                           recorded ? ["en", "detected", "zh", "share"] : ["ja", "detected", "en", nil])
        }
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
