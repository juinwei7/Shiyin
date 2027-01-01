import GRDB
import XCTest
@testable import Shiyin

/// 刪除一位說話者的所有句子（R171、design §144）：刪的時候拿掉什麼、復原之後每一列跟刪之前一樣
final class SpeakerDeleteTests: ShiyinTestCase {
    /// 40 維、只有一個 1（同 Windows 測試的 OneHot：兩邊的快照要一模一樣）
    private func voice(_ hot: Int, seconds: Double = 20) -> SpeakerVoice {
        SpeakerVoice(embedding: (0..<40).map { $0 == hot ? 1 : 0 }, seconds: seconds, source: "mix")
    }

    /// 三位說話者：電視（說話者 2）說了第 2、4、5 句，取名「電視」、存了聲紋、有校正建議和精簡版
    private func makeMeeting(_ db: AppDatabase) throws -> Int64 {
        let id = try insertMeeting(db)
        let lines: [(Int?, String)] = [(1, "大家好"), (2, "今天天氣晴"), (1, "我們開始"), (2, "插播一則廣告"), (2, "廣告後回來"), (3, "好的"), (nil, "（雜音）"), (1, "散會")]
        try db.saveTranscript(id, segments: lines.enumerated().map { i, line in
            Segment(meetingId: id, seq: i, start: Double(i * 5), end: Double(i * 5 + 5), text: line.1, lowConfidence: i == 3, speaker: line.0,
                    kind: "final", channel: i == 4 ? 1 : nil, speakerManual: i == 4)
        }, duration: 40, speakerCount: 3, voices: [1: voice(0), 2: voice(1), 3: voice(2)])
        try db.renameSpeaker(id, idx: 1, name: "小明")
        try db.learnVoiceprint(id, idx: 1, name: "小明")
        try db.renameSpeaker(id, idx: 2, name: "電視")
        try db.learnVoiceprint(id, idx: 2, name: "電視")
        let segments = try db.segments(id)
        try db.saveCorrections(id, [
            Correction(meetingId: id, segmentId: segments[3].id!, original: "廣告", suggestion: "廣播", reason: "同音"),
            Correction(meetingId: id, segmentId: segments[2].id!, original: "開始", suggestion: "開場", reason: "用字"),
        ])
        try db.saveCleanLines(id, [segments[1].id!: "天氣晴", segments[0].id!: "大家好"])
        return id
    }

    /// 刪除牽涉的每張表，整份排好轉成文字（復原後要一字不差）。說話者照會議、編號排：復原說話者的調整本來就是整場刪掉重新放回去
    private func dump(_ db: AppDatabase) throws -> String {
        try db.pool.read { d in
            try ["segments", "speakers", "corrections", "clean_lines", "voiceprints", "people"].map { table in
                let order = table == "speakers" ? "meeting_id, idx" : "rowid"
                return try Row.fetchAll(d, sql: "SELECT * FROM \(table) ORDER BY \(order)").map { "\($0)" }.joined(separator: "\n")
            }.joined(separator: "\n--\n") + "\n--\n"
                + (try Row.fetchAll(d, sql: "SELECT rowid, meeting_id, kind, ref, text FROM search ORDER BY rowid").map { "\($0)" }.joined(separator: "\n"))
        }
    }

    /// 選單放不放（R171.1）：算正式逐字稿裡有說話的人，說話者表裡沒說話的不算（只剩一位說話的人＝刪掉整份逐字稿）
    func testMenuNeedsAnotherSpeakerWhoTalks() throws {
        let db = try makeDatabase()
        let id = try makeMeeting(db)
        func detail(_ id: Int64) throws -> MeetingDetail {
            MeetingDetail(meeting: try XCTUnwrap(try db.meeting(id)), segments: try db.segments(id), notes: nil, versionCount: 0, latestJob: nil,
                          speakers: Dictionary(uniqueKeysWithValues: try db.speakers(id).map { ($0.idx, $0.name) }), bookmarks: [], corrections: [])
        }
        let full = try detail(id)
        XCTAssertEqual(full.lineCount(of: 2), 3)
        XCTAssertTrue(full.canDeleteLines(of: 2))
        XCTAssertFalse(full.canDeleteLines(of: nil))
        XCTAssertFalse(full.canDeleteLines(of: 9))
        // 說話者表有兩位、只有一位說話（辨識出來沒說話的）
        let silent = try insertMeeting(db, title: "一位說話")
        try db.saveTranscript(silent, segments: [Segment(meetingId: silent, seq: 0, start: 0, end: 3, text: "乙", lowConfidence: false, speaker: 1)],
                              duration: 3, speakerCount: 2)
        let one = try detail(silent)
        XCTAssertEqual(one.speakers.count, 2)
        XCTAssertFalse(one.canDeleteLines(of: 1))
        XCTAssertFalse(one.canDeleteLines(of: 2))
    }

    func testDeleteAllLinesOfASpeakerAndUndo() throws {
        let db = try makeDatabase()
        let id = try makeMeeting(db)
        // 另一場會議也有小明：小明不會因為這場刪了電視而受影響
        let other = try insertMeeting(db, title: "另一場")
        try db.saveTranscript(other, segments: [Segment(meetingId: other, seq: 0, start: 0, end: 3, text: "電視說的", lowConfidence: false, speaker: 1)],
                              duration: 3, speakerCount: 1, voices: [1: voice(4)])
        try db.renameSpeaker(other, idx: 1, name: "小明")
        try db.learnVoiceprint(other, idx: 1, name: "小明")
        let before = try dump(db)

        XCTAssertEqual(try db.deleteSpeakerSegments(id, speaker: 2, label: "刪除「電視」的 3 句"), 3)
        let segments = try db.segments(id)
        XCTAssertEqual(segments.map(\.text), ["大家好", "我們開始", "好的", "（雜音）", "散會"])
        XCTAssertEqual(segments.map(\.seq), [0, 1, 2, 3, 4])
        XCTAssertEqual(try db.speakers(id).map(\.idx), [1, 3])
        XCTAssertEqual(try db.corrections(id).map(\.original), ["開始"])
        XCTAssertEqual(Set(try db.cleanLines(id).values), ["大家好"])
        XCTAssertTrue(try db.search("廣告").isEmpty)
        XCTAssertTrue(try db.search("天氣晴").isEmpty)
        XCTAssertFalse(try db.search("電視說的").isEmpty, "別場的句子不動")
        try db.pool.read { d in
            XCTAssertEqual(try Int.fetchOne(d, sql: "SELECT count(*) FROM voiceprints WHERE meeting_id = ? AND speaker_idx = 2", arguments: [id]), 0)
            XCTAssertEqual(try Int.fetchOne(d, sql: "SELECT count(*) FROM voiceprints WHERE meeting_id = ? AND speaker_idx = 1", arguments: [id]), 1)
            XCTAssertEqual(try Int.fetchOne(d, sql: "SELECT count(*) FROM voiceprints WHERE meeting_id = ?", arguments: [other]), 1)
            XCTAssertEqual(try String.fetchAll(d, sql: "SELECT name FROM people ORDER BY id"), ["小明"])
        }
        XCTAssertEqual(try db.speakerUndoLabel(id), "刪除「電視」的 3 句")

        XCTAssertTrue(try db.undoSpeakerEdit(id))
        XCTAssertEqual(try dump(db), before)
        XCTAssertNil(try db.speakerUndoLabel(id))
        XCTAssertEqual(Set(try db.search("廣告").map(\.ref)), Set(try db.segments(id).filter { $0.text.contains("廣告") }.compactMap(\.id)))
    }

    /// 沒有這位說話者的句子：什麼都不動，原本的復原還在
    func testNothingToDeleteKeepsTheUndoSlot() throws {
        let db = try makeDatabase()
        let id = try makeMeeting(db)
        try db.reassignSegments(id, ids: [try db.segments(id)[5].id!], to: 1, label: "改成小明")
        let before = try dump(db)
        XCTAssertEqual(try db.deleteSpeakerSegments(id, speaker: 3, label: "刪除"), 0)
        XCTAssertEqual(try db.deleteSpeakerSegments(id, speaker: 9, label: "刪除"), 0)
        XCTAssertEqual(try dump(db), before)
        XCTAssertEqual(try db.speakerUndoLabel(id), "改成小明")
    }

    /// 刪了之後別場取了同樣的名字（新的人物）：復原時連到那個人，聲紋也給他，不會因為名字重複整個復原失敗
    func testUndoLinksToAPersonCreatedMeanwhile() throws {
        let db = try makeDatabase()
        let id = try makeMeeting(db)
        try db.deleteSpeakerSegments(id, speaker: 2, label: "刪除「電視」的 3 句")
        let other = try insertMeeting(db, title: "另一場")
        try db.saveTranscript(other, segments: [Segment(meetingId: other, seq: 0, start: 0, end: 3, text: "新聞", lowConfidence: false, speaker: 1)],
                              duration: 3, speakerCount: 1, voices: [1: voice(5)])
        try db.renameSpeaker(other, idx: 1, name: "電視")
        try db.learnVoiceprint(other, idx: 1, name: "電視")
        let person = try XCTUnwrap(db.speakers(other).first?.personId)

        XCTAssertTrue(try db.undoSpeakerEdit(id))
        XCTAssertEqual(try db.segments(id).count, 8)
        XCTAssertEqual(try db.speakers(id).first { $0.idx == 2 }?.personId, person)
        try db.pool.read { d in
            XCTAssertEqual(try Int64.fetchAll(d, sql: "SELECT person_id FROM voiceprints WHERE meeting_id = ? AND speaker_idx = 2", arguments: [id]), [person])
            XCTAssertEqual(try String.fetchAll(d, sql: "SELECT name FROM people ORDER BY id"), ["小明", "電視"])
        }
    }

    /// 刪一位說話者之後再刪一句、拆句：復原的格子換成最近一次（只復原最近一次，R171.4）
    func testLaterEditReplacesTheUndo() throws {
        let db = try makeDatabase()
        let id = try makeMeeting(db)
        try db.deleteSpeakerSegments(id, speaker: 2, label: "刪除「電視」的 3 句")
        let first = try db.segments(id)[0]
        try db.deleteSegment(id, id: first.id!, label: "刪除一句")
        XCTAssertEqual(try db.speakerUndoLabel(id), "刪除一句")
        XCTAssertTrue(try db.undoSpeakerEdit(id))
        XCTAssertEqual(try db.segments(id).map(\.text), ["大家好", "我們開始", "好的", "（雜音）", "散會"])
        XCTAssertEqual(try db.segments(id).map(\.seq), [0, 1, 2, 3, 4])
    }

    /// 只刪一句：精簡版、只說這一句的人的聲紋和人物也記在復原裡（R182.5）
    func testDeleteOneSentenceAndUndo() throws {
        let db = try makeDatabase()
        let id = try makeMeeting(db)
        try db.renameSpeaker(id, idx: 3, name: "小華")
        try db.learnVoiceprint(id, idx: 3, name: "小華")
        let target = try db.segments(id)[5]
        try db.saveCleanLines(id, [target.id!: "好"])
        try db.saveCorrections(id, [Correction(meetingId: id, segmentId: target.id!, original: "好的", suggestion: "好啊", reason: "用字")])
        let before = try dump(db)

        XCTAssertTrue(try db.deleteSegment(id, id: target.id!, label: "刪除一句「好的」"))
        XCTAssertEqual(try db.segments(id).map(\.text), ["大家好", "今天天氣晴", "我們開始", "插播一則廣告", "廣告後回來", "（雜音）", "散會"])
        XCTAssertEqual(try db.segments(id).map(\.seq), Array(0..<7))
        XCTAssertEqual(try db.speakers(id).map(\.idx), [1, 2])
        XCTAssertTrue(try db.cleanLines(id).isEmpty)
        XCTAssertFalse(try db.deleteSegment(id, id: target.id!, label: "再刪一次"), "已經不在了")
        XCTAssertEqual(try db.speakerUndoLabel(id), "刪除一句「好的」")

        XCTAssertTrue(try db.undoSpeakerEdit(id))
        XCTAssertEqual(try dump(db), before)
    }

    /// 6.6.3 以前刪一句存的快照（deleted，只有那一句和校正建議）照樣復原得了
    func testUndoesAnOldSingleDeletion() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        try db.saveTranscript(id, segments: ["第一句", "第二句"].enumerated().map { i, text in
            Segment(meetingId: id, seq: i, start: Double(i * 5), end: Double(i * 5 + 5), text: text, lowConfidence: false, speaker: 1)
        }, duration: 15, speakerCount: 1, voices: [1: voice(0)])
        let old = #"""
        {"segments":[{"id":1,"speaker":1,"manual":false},{"id":2,"speaker":1,"manual":false},{"id":9,"speaker":2,"manual":true}],"speakers":[{"idx":1,"name":"說話者 1","nameSource":"default","speechSeconds":10,"audioSource":"mix","learnVoice":true},{"idx":2,"name":"小陳","nameSource":"manual","speechSeconds":3,"audioSource":"mic","learnVoice":true}],"deleted":{"segment":{"id":9,"meetingId":1,"seq":1,"start":5,"end":7.5,"text":"中間那句","lowConfidence":true,"speaker":2,"kind":"final","speakerManual":true},"corrections":[{"id":7,"meetingId":1,"segmentId":9,"original":"中間","suggestion":"中間的","reason":"用字","status":"pending","createdAt":"2026-12-22T00:00:00Z"}]}}
        """#
        try db.pool.write { d in
            try d.execute(sql: "INSERT INTO speaker_undo (meeting_id, snapshot, label, created_at) VALUES (?, ?, '刪除一句', ?)", arguments: [id, old, Clock.now()])
        }
        XCTAssertTrue(try db.undoSpeakerEdit(id))
        XCTAssertEqual(try db.segments(id).map(\.text), ["第一句", "中間那句", "第二句"])
        XCTAssertEqual(try db.segments(id).map(\.seq), [0, 1, 2])
        XCTAssertEqual(try db.speakers(id).map(\.name), ["說話者 1", "小陳"])
        XCTAssertEqual(try db.corrections(id).map(\.segmentId), [9])
    }

    /// 「檢查可能聽錯的字」跑到一半刪了句子：那一句的建議跳過，其他的照樣存
    func testCorrectionsSkipSentencesDeletedMeanwhile() throws {
        let db = try makeDatabase()
        let id = try makeMeeting(db)
        let segments = try db.segments(id)
        let found = [3, 2, 0].map { Correction(meetingId: id, segmentId: segments[$0].id!, original: "原\($0)", suggestion: "改", reason: "") }
        try db.deleteSegments(id, ids: [segments[3].id!, segments[4].id!], label: "刪除 2 句")
        XCTAssertEqual(try db.saveCorrections(id, found), 2)
        XCTAssertEqual(try db.corrections(id).map(\.original), ["原2", "原0"])
    }

    /// Windows 存的快照（同一個情境，Windows 的 MeetingEditTests.SeedSpeakerDeleteMeeting 產生）：內容跟 Mac 存的一樣，Mac 也復原得了
    /// （反過來 Windows 的 SpeakerDeleteSnapshotMatchesMac 拿 Mac 存的復原）
    func testSnapshotMatchesWindowsAndUndoesIt() throws {
        let windows = #"""
{"segments":[{"id":1,"speaker":1,"manual":false},{"id":2,"speaker":2,"manual":false},{"id":3,"speaker":1,"manual":false},{"id":4,"speaker":2,"manual":false},{"id":5,"speaker":2,"manual":true},{"id":6,"speaker":3,"manual":false},{"id":7,"manual":false},{"id":8,"speaker":1,"manual":false}],"speakers":[{"idx":1,"name":"小明","nameSource":"manual","personId":1,"embedding":"AACAPwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==","speechSeconds":20,"audioSource":"mix","learnVoice":true},{"idx":2,"name":"電視","nameSource":"manual","personId":2,"embedding":"AAAAAAAAgD8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==","speechSeconds":20,"audioSource":"mix","learnVoice":true},{"idx":3,"name":"說話者 3","nameSource":"default","embedding":"AAAAAAAAAAAAAIA\/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==","speechSeconds":20,"audioSource":"mix","learnVoice":true}],"deletedMany":{"lines":[{"segment":{"id":2,"meetingId":1,"seq":1,"start":5,"end":10,"text":"今天天氣晴","lowConfidence":false,"speaker":2,"kind":"final","speakerManual":false},"corrections":[],"clean":"天氣晴"},{"segment":{"id":4,"meetingId":1,"seq":3,"start":15,"end":20,"text":"插播一則廣告","lowConfidence":true,"speaker":2,"kind":"final","speakerManual":false},"corrections":[{"id":1,"meetingId":1,"segmentId":4,"original":"廣告","suggestion":"廣播","reason":"同音","status":"pending","createdAt":"2026-12-22T00:00:00Z"}]},{"segment":{"id":5,"meetingId":1,"seq":4,"start":20,"end":25,"text":"廣告後回來","lowConfidence":false,"speaker":2,"kind":"final","channel":1,"speakerManual":true},"corrections":[]}],"seqs":[{"id":1,"seq":0},{"id":2,"seq":1},{"id":3,"seq":2},{"id":4,"seq":3},{"id":5,"seq":4},{"id":6,"seq":5},{"id":7,"seq":6},{"id":8,"seq":7}],"voiceprints":[{"id":2,"personId":2,"embedding":"AAAAAAAAgD8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==","audioSource":"mix","meetingId":1,"speakerIdx":2,"createdAt":"2026-12-22T00:00:00Z"}],"people":[{"id":2,"name":"電視","createdAt":"2026-12-22T00:00:00Z"}]}}
"""#
        let db = try makeDatabase()
        let id = try makeMeeting(db)
        XCTAssertEqual(id, 1)
        try db.pool.write { d in
            for table in ["corrections", "voiceprints", "people"] { try d.execute(sql: "UPDATE \(table) SET created_at = '2026-12-22T00:00:00Z'") }
        }
        let before = try dump(db)
        XCTAssertEqual(try db.deleteSpeakerSegments(id, speaker: 2, label: "刪除「電視」的 3 句"), 3)
        let mac = try XCTUnwrap(db.pool.read { try String.fetchOne($0, sql: "SELECT snapshot FROM speaker_undo WHERE meeting_id = ?", arguments: [id]) })
        // 解析後比內容（鍵的順序、數字的寫法可以不同）
        let parse = { (json: String) in try JSONSerialization.jsonObject(with: Data(json.utf8)) as? NSDictionary }
        XCTAssertEqual(try parse(mac), try parse(windows))
        try db.pool.write { try $0.execute(sql: "UPDATE speaker_undo SET snapshot = ? WHERE meeting_id = ?", arguments: [windows, id]) }
        XCTAssertTrue(try db.undoSpeakerEdit(id))
        XCTAssertEqual(try dump(db), before)
    }
}
