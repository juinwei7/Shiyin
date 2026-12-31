import Foundation
import GRDB

/// 說話者的修正（design §24.2～§24.4、R23）：合併、改句子的說話者、復原最近一次；說話者辨識的自我檢查（§24.5）
extension AppDatabase {
    private struct SpeakerSnapshot: Codable {
        struct SegmentState: Codable { var id: Int64; var speaker: Int?; var manual: Bool }
        struct SpeakerState: Codable {
            var idx: Int, name: String, nameSource: String, personId: Int64?
            var embedding: Data?, speechSeconds: Double, audioSource: String
            /// 2026-12-22 起也存（以前復原會把「不要用這段聲音認他」、名字的建議弄掉）；舊的快照沒有，照預設
            var learnVoice: Bool?
            var suggestedName: String?, suggestionReason: String?, suggestionTime: String?
        }
        var segments: [SegmentState]
        var speakers: [SpeakerState]
        /// 合併時換了會議紀錄裡的名字：換之前、換之後的會議紀錄（JSON）。復原時會議紀錄還是換之後的樣子，就換回去
        var notesBefore: String?
        var notesAfter: String?
        /// 拆句（design §46.1）：前半句、後半句的 id，中間去掉的空白
        struct SplitState: Codable { var id: Int64; var newId: Int64; var gap: String }
        var split: SplitState?
        /// 刪除一句（design §63）：那一句的整筆資料、它的校正建議
        struct DeletedState: Codable { var segment: Segment; var corrections: [Correction] }
        var deleted: DeletedState?
        /// 一次刪好幾句：一位說話者的所有句子（R171、design §144）、選起來的那幾句（R182、design §151）。刪掉的每一句（整筆資料、
        /// 校正建議、精簡版）、刪之前整場每一句的 seq、這場因此拿掉的聲紋、因此沒人用而刪掉的人物。Windows 寫一樣的鍵（SpeakerEdits.DeleteMany）
        struct DeletedManyState: Codable {
            struct Line: Codable { var segment: Segment; var corrections: [Correction]; var clean: String? }
            struct SeqState: Codable { var id: Int64; var seq: Int }
            struct VoiceprintState: Codable {
                var id: Int64, personId: Int64, embedding: Data, audioSource: String
                var meetingId: Int64?, speakerIdx: Int?, createdAt: String
            }
            var lines: [Line]
            var seqs: [SeqState]
            var voiceprints: [VoiceprintState]
            var people: [Person]
        }
        var deletedMany: DeletedManyState?
    }

    /// 改之前先存一份，只留最近一次
    private static func saveSpeakerUndo(_ db: Database, meetingId: Int64, label: String,
                                        notesBefore: String? = nil, notesAfter: String? = nil,
                                        split: SpeakerSnapshot.SplitState? = nil, deleted: SpeakerSnapshot.DeletedState? = nil) throws {
        var snapshot = try speakerSnapshot(db, meetingId: meetingId)
        (snapshot.notesBefore, snapshot.notesAfter, snapshot.split, snapshot.deleted) = (notesBefore, notesAfter, split, deleted)
        try writeSpeakerUndo(db, meetingId: meetingId, label: label, snapshot)
    }

    /// 現在每一句的說話者、每位說話者（改之前先拿，存之前可以再補上別的）
    private static func speakerSnapshot(_ db: Database, meetingId: Int64) throws -> SpeakerSnapshot {
        let segments = try Row.fetchAll(db, sql: "SELECT id, speaker, speaker_manual FROM segments WHERE meeting_id = ? AND kind = 'final'",
                                        arguments: [meetingId])
            .map { SpeakerSnapshot.SegmentState(id: $0["id"], speaker: $0["speaker"], manual: $0["speaker_manual"]) }
        let speakers = try SpeakerName.filter(Column("meeting_id") == meetingId).fetchAll(db).map {
            SpeakerSnapshot.SpeakerState(idx: $0.idx, name: $0.name, nameSource: $0.nameSource, personId: $0.personId,
                                         embedding: $0.embedding, speechSeconds: $0.speechSeconds, audioSource: $0.audioSource,
                                         learnVoice: $0.learnVoice, suggestedName: $0.suggestedName,
                                         suggestionReason: $0.suggestionReason, suggestionTime: $0.suggestionTime)
        }
        return SpeakerSnapshot(segments: segments, speakers: speakers)
    }

    private static func writeSpeakerUndo(_ db: Database, meetingId: Int64, label: String, _ snapshot: SpeakerSnapshot) throws {
        let json = String(decoding: try JSONEncoder().encode(snapshot), as: UTF8.self)
        try db.execute(sql: "INSERT OR REPLACE INTO speaker_undo (meeting_id, snapshot, label, created_at) VALUES (?, ?, ?, ?)",
                       arguments: [meetingId, json, label, Clock.now()])
    }

    /// 可以復原的調整（顯示用的說明），沒有就是 nil
    func speakerUndoLabel(_ meetingId: Int64) throws -> String? {
        try pool.read { db in try String.fetchOne(db, sql: "SELECT label FROM speaker_undo WHERE meeting_id = ?", arguments: [meetingId]) }
    }

    /// 復原最近一次說話者的調整。合併時換過名字的會議紀錄，之後沒有再改的話一起換回去（拿掉合併時存的那一版）
    @discardableResult
    func undoSpeakerEdit(_ meetingId: Int64) throws -> Bool {
        try pool.write { db in
            guard let json = try String.fetchOne(db, sql: "SELECT snapshot FROM speaker_undo WHERE meeting_id = ?", arguments: [meetingId]),
                  let snapshot = try? JSONDecoder().decode(SpeakerSnapshot.self, from: Data(json.utf8)) else { return false }
            if let after = snapshot.notesAfter, let before = snapshot.notesBefore,
               try String.fetchOne(db, sql: "SELECT notes FROM meetings WHERE id = ?", arguments: [meetingId]) == after,
               try String.fetchOne(db, sql: "SELECT notes FROM notes_versions WHERE meeting_id = ? ORDER BY id DESC LIMIT 1",
                                   arguments: [meetingId]) == before {
                try Self.undoNotes(db, meetingId)
            }
            if let split = snapshot.split { try Self.joinSplit(db, meetingId: meetingId, split) }
            if let deleted = snapshot.deleted { try Self.restoreDeleted(db, meetingId: meetingId, deleted) }
            // 刪掉的人物放回去時同名的人已經有了（之後在別場取了同樣的名字）：改連到那個人
            let personIds = try snapshot.deletedMany.map { try Self.restoreDeletedMany(db, meetingId: meetingId, $0) } ?? [:]
            for s in snapshot.segments {
                try db.execute(sql: "UPDATE segments SET speaker = ?, speaker_manual = ? WHERE id = ?", arguments: [s.speaker, s.manual, s.id])
            }
            let people = Set(try Int64.fetchAll(db, sql: "SELECT id FROM people"))
            try SpeakerName.filter(Column("meeting_id") == meetingId).deleteAll(db)
            for s in snapshot.speakers {
                var row = SpeakerName(meetingId: meetingId, idx: s.idx, name: s.name)
                row.nameSource = s.nameSource
                row.personId = s.personId.map { personIds[$0] ?? $0 }.flatMap { people.contains($0) ? $0 : nil }
                row.embedding = s.embedding
                row.speechSeconds = s.speechSeconds
                row.audioSource = s.audioSource
                row.learnVoice = s.learnVoice ?? true
                (row.suggestedName, row.suggestionReason, row.suggestionTime) = (s.suggestedName, s.suggestionReason, s.suggestionTime)
                try row.insert(db)
            }
            try db.execute(sql: "DELETE FROM speaker_undo WHERE meeting_id = ?", arguments: [meetingId])
            return true
        }
    }

    /// 合併說話者（R23.1）：from 的段落併到 into；聲紋依說話秒數加權平均；from 存過的聲紋刪掉；
    /// 會議紀錄裡 from 的名字換成 into 的名字（存一版）。回傳兩人原本的名字
    func mergeSpeakers(_ meetingId: Int64, from: Int, into: Int, label: String) throws -> (from: String, into: String)? {
        try pool.write { db in
            guard from != into,
                  let a = try SpeakerName.filter(Column("meeting_id") == meetingId && Column("idx") == into).fetchOne(db),
                  let b = try SpeakerName.filter(Column("meeting_id") == meetingId && Column("idx") == from).fetchOne(db),
                  let meeting = try Meeting.fetchOne(db, key: meetingId) else { return nil }
            var notesAfter: String?
            if let notes = meeting.decodedNotes, a.name != b.name {
                let updated = notes.replacingSpeakerName(b.name, with: a.name, isDefaultName: Self.isDefaultSpeakerName(b.name),
                                                         simplified: AppSettings.simplifiedChinese(for: meeting.meetingLanguage))
                if updated != notes {
                    try Self.saveNotes(db, meetingId, notes: updated, by: nil, reason: String(localized: "合併說話者"))
                    notesAfter = try String.fetchOne(db, sql: "SELECT notes FROM meetings WHERE id = ?", arguments: [meetingId])
                }
            }
            try Self.saveSpeakerUndo(db, meetingId: meetingId, label: label,
                                     notesBefore: notesAfter == nil ? nil : meeting.notes, notesAfter: notesAfter)
            try db.execute(sql: "UPDATE segments SET speaker = ? WHERE meeting_id = ? AND speaker = ?", arguments: [into, meetingId, from])
            var merged = a
            merged.speechSeconds = a.speechSeconds + b.speechSeconds
            switch (a.embedding, b.embedding) {
            case let (x?, y?):
                let (u, v) = (Voiceprint.vector(x), Voiceprint.vector(y))
                let (wa, wb) = (Float(max(a.speechSeconds, 1)), Float(max(b.speechSeconds, 1)))
                var sum = zip(u, v).map { $0 * wa + $1 * wb }
                let norm = sqrt(sum.reduce(0) { $0 + $1 * $1 })
                if norm > 0 { sum = sum.map { $0 / norm } }
                merged.embedding = Voiceprint.data(sum)
            case (nil, let y?):
                merged.embedding = y
            default:
                break
            }
            try db.execute(sql: "UPDATE speakers SET speech_seconds = ?, embedding = ? WHERE meeting_id = ? AND idx = ?",
                           arguments: [merged.speechSeconds, merged.embedding, meetingId, into])
            try db.execute(sql: "DELETE FROM speakers WHERE meeting_id = ? AND idx = ?", arguments: [meetingId, from])
            try db.execute(sql: "DELETE FROM voiceprints WHERE meeting_id = ? AND speaker_idx = ?", arguments: [meetingId, from])
            try Self.deleteOrphanPeople(db)
            return (b.name, a.name)
        }
    }

    /// 改句子的說話者（R23.2）：to 是 nil 時新增一位說話者（預設名稱）；改過的句子標成 speaker_manual；
    /// 沒有段落的說話者拿掉。回傳句子現在的說話者
    @discardableResult
    func reassignSegments(_ meetingId: Int64, ids: [Int64], to idx: Int?, label: String) throws -> Int {
        try pool.write { db in
            try Self.saveSpeakerUndo(db, meetingId: meetingId, label: label)
            var target = idx ?? 0
            if idx == nil { target = try Self.addSpeaker(db, meetingId: meetingId) }
            for id in ids {
                try db.execute(sql: "UPDATE segments SET speaker = ?, speaker_manual = 1 WHERE id = ? AND meeting_id = ?",
                               arguments: [target, id, meetingId])
            }
            try Self.removeEmptySpeakers(db, meetingId: meetingId)
            return target
        }
    }

    /// 拆句時去掉的空白（design §46.1）：空白、tab、換行、全形空白
    private static func isGap(_ unit: UInt16) -> Bool { unit == 0x20 || unit == 0x09 || unit == 0x0A || unit == 0x0D || unit == 0x3000 }

    /// 把一句拆成兩句（R70、design §46.1）：at 是 UTF-16 的位置，to 是後半句的說話者（nil 是新的說話者）；
    /// headTo 是前半句的說話者（R70.9）：不給（外層 nil）照舊，`.some(nil)` 是新的說話者。任一邊沒有字就不拆，回傳 nil；拆了回傳後半句的 id
    @discardableResult
    func splitSegment(_ meetingId: Int64, id: Int64, at: Int, to idx: Int?, headTo headSpeaker: Int?? = nil, label: String) throws -> Int64? {
        try pool.write { db in
            guard let segment = try Segment.fetchOne(db, key: id), segment.meetingId == meetingId, segment.kind == "final" else { return nil }
            let units = Array(segment.text.utf16)
            guard at > 0, at < units.count else { return nil }
            var headEnd = at, tailStart = at
            while headEnd > 0, Self.isGap(units[headEnd - 1]) { headEnd -= 1 }
            while tailStart < units.count, Self.isGap(units[tailStart]) { tailStart += 1 }
            var headStart = 0, tailEnd = units.count
            while headStart < headEnd, Self.isGap(units[headStart]) { headStart += 1 }
            while tailEnd > tailStart, Self.isGap(units[tailEnd - 1]) { tailEnd -= 1 }
            guard headStart < headEnd, tailStart < tailEnd,
                  let head = String(utf16CodeUnits: Array(units[headStart..<headEnd]), count: headEnd - headStart) as String?,
                  let tail = String(utf16CodeUnits: Array(units[tailStart..<tailEnd]), count: tailEnd - tailStart) as String?
            else { return nil }
            let gap = String(utf16CodeUnits: Array(units[headEnd..<tailStart]), count: tailStart - headEnd)
            // 時間照字數（不算空白）的比例，四捨五入到 0.01 秒
            let a = Double(units[headStart..<headEnd].filter { !Self.isGap($0) }.count)
            let b = Double(units[tailStart..<tailEnd].filter { !Self.isGap($0) }.count)
            let cut = ((segment.start + (segment.end - segment.start) * a / (a + b)) * 100).rounded() / 100
            // 先佔好 id 才存得了復原：新的一句的 id 是現在最大的 + 1（AUTOINCREMENT）
            let newId = (try Int64.fetchOne(db, sql: "SELECT seq FROM sqlite_sequence WHERE name = 'segments'") ?? 0) + 1
            try Self.saveSpeakerUndo(db, meetingId: meetingId, label: label, split: .init(id: id, newId: newId, gap: gap))
            // 前半句換人：新的說話者先加（編號比後半句的新說話者小，照出現的先後）
            if let headIdx = headSpeaker {
                let speaker = try headIdx ?? Self.addSpeaker(db, meetingId: meetingId)
                try db.execute(sql: "UPDATE segments SET speaker = ?, speaker_manual = 1 WHERE id = ?", arguments: [speaker, id])
            }
            var target = idx ?? 0
            if idx == nil { target = try Self.addSpeaker(db, meetingId: meetingId) }
            try db.execute(sql: "UPDATE segments SET seq = seq + 1 WHERE meeting_id = ? AND seq > ?", arguments: [meetingId, segment.seq])
            try db.execute(sql: "UPDATE segments SET text = ?, end = ? WHERE id = ?", arguments: [head, cut, id])
            try db.execute(sql: "UPDATE search SET text = ? WHERE rowid = ?", arguments: [head, id])
            var second = Segment(meetingId: meetingId, seq: segment.seq + 1, start: cut, end: segment.end, text: tail,
                                 lowConfidence: segment.lowConfidence, speaker: target, kind: "final", channel: segment.channel,
                                 speakerManual: true)
            try second.insert(db)
            // 復原存的 id 要對（同一個交易裡只有這裡新增段落，AUTOINCREMENT 一定是這個）
            guard let secondId = second.id, secondId == newId else { throw DatabaseError(message: "split: unexpected segment id") }
            try Self.indexSegment(db, meetingId: meetingId, id: secondId, text: tail)
            // 校正建議跟著文字（R70.6）：待確認的看原文、已接受的看建議，只在後半句找得到的移過去
            for c in try Correction.filter(Column("segment_id") == id).fetchAll(db) {
                let key = c.status == "accepted" ? c.suggestion : c.original
                if !key.isEmpty, !head.contains(key), tail.contains(key) {
                    try db.execute(sql: "UPDATE corrections SET segment_id = ? WHERE id = ?", arguments: [secondId, c.id])
                }
            }
            try Self.removeEmptySpeakers(db, meetingId: meetingId)
            return secondId
        }
    }

    /// 復原拆句（design §46.1）：兩句接回一句，文字是兩句現在的內容
    private static func joinSplit(_ db: Database, meetingId: Int64, _ split: SpeakerSnapshot.SplitState) throws {
        guard let first = try Segment.fetchOne(db, key: split.id), let second = try Segment.fetchOne(db, key: split.newId) else { return }
        let text = first.text + split.gap + second.text
        try db.execute(sql: "UPDATE corrections SET segment_id = ? WHERE segment_id = ?", arguments: [split.id, split.newId])
        try db.execute(sql: "UPDATE segments SET text = ?, end = ? WHERE id = ?", arguments: [text, second.end, split.id])
        try db.execute(sql: "UPDATE search SET text = ? WHERE rowid = ?", arguments: [text, split.id])
        try db.execute(sql: "DELETE FROM search WHERE rowid = ?", arguments: [split.newId])
        try db.execute(sql: "DELETE FROM segments WHERE id = ?", arguments: [split.newId])
        try db.execute(sql: "UPDATE segments SET seq = seq - 1 WHERE meeting_id = ? AND seq > ?", arguments: [meetingId, second.seq])
    }

    /// 刪除一句（R89、design §63）：校正建議跟著刪（ON DELETE CASCADE），只剩這句的說話者拿掉；都記在復原裡
    @discardableResult
    func deleteSegment(_ meetingId: Int64, id: Int64, label: String) throws -> Bool {
        try pool.write { db in
            guard let segment = try Segment.fetchOne(db, key: id), segment.meetingId == meetingId else { return false }
            let corrections = try Correction.filter(Column("segment_id") == id).fetchAll(db)
            try Self.saveSpeakerUndo(db, meetingId: meetingId, label: label, deleted: .init(segment: segment, corrections: corrections))
            try db.execute(sql: "DELETE FROM search WHERE rowid = ?", arguments: [id])
            try db.execute(sql: "DELETE FROM segments WHERE id = ?", arguments: [id])
            try db.execute(sql: "UPDATE segments SET seq = seq - 1 WHERE meeting_id = ? AND seq > ?", arguments: [meetingId, segment.seq])
            try Self.removeEmptySpeakers(db, meetingId: meetingId)
            return true
        }
    }

    /// 復原刪掉的一句：用原本的 id 放回去，後面的 seq 往後移，索引和校正建議加回來
    private static func restoreDeleted(_ db: Database, meetingId: Int64, _ deleted: SpeakerSnapshot.DeletedState) throws {
        guard try Segment.fetchOne(db, key: deleted.segment.id) == nil else { return }
        try db.execute(sql: "UPDATE segments SET seq = seq + 1 WHERE meeting_id = ? AND seq >= ?", arguments: [meetingId, deleted.segment.seq])
        var segment = deleted.segment
        try segment.insert(db)
        if let id = segment.id, segment.kind == "final" { try indexSegment(db, meetingId: meetingId, id: id, text: segment.text) }
        for var correction in deleted.corrections { try correction.insert(db) }
    }

    /// 刪除一位說話者的所有句子（R171、design §144）：一個交易。句子的搜尋索引、校正建議（ON DELETE CASCADE）、精簡版跟著刪，
    /// 剩下的 seq 往前補（同刪一句），說話者和這場的聲紋拿掉、因此沒人用的人物刪掉；都記在復原裡（跟說話者的修正共用一格）。
    /// 回傳刪了幾句（沒有這位說話者說的句子是 0，什麼都不動）
    @discardableResult
    func deleteSpeakerSegments(_ meetingId: Int64, speaker idx: Int, label: String) throws -> Int {
        try deleteMany(meetingId, Column("speaker") == idx, label: label)
    }

    /// 刪除選起來的好幾句（R182、design §151）：做法、復原同刪一位說話者的所有句子。回傳刪了幾句（一句都不在這場的逐字稿裡是 0，什麼都不動）
    @discardableResult
    func deleteSegments(_ meetingId: Int64, ids: [Int64], label: String) throws -> Int {
        try deleteMany(meetingId, ids.contains(Column("id")), label: label)
    }

    private func deleteMany(_ meetingId: Int64, _ which: SQLSpecificExpressible, label: String) throws -> Int {
        try pool.write { db in
            let doomed = try Segment.filter(Column("meeting_id") == meetingId && Column("kind") == "final").filter(which)
                .order(Column("seq"), Column("id")).fetchAll(db)
            guard !doomed.isEmpty else { return 0 }
            var lines: [SpeakerSnapshot.DeletedManyState.Line] = []
            for segment in doomed {
                let corrections = try Correction.filter(Column("segment_id") == segment.id).order(Column("id")).fetchAll(db)
                let clean = try String.fetchOne(db, sql: "SELECT text FROM clean_lines WHERE segment_id = ?", arguments: [segment.id])
                lines.append(.init(segment: segment, corrections: corrections, clean: clean))
            }
            let seqs = try Row.fetchAll(db, sql: "SELECT id, seq FROM segments WHERE meeting_id = ? ORDER BY id", arguments: [meetingId])
                .map { SpeakerSnapshot.DeletedManyState.SeqState(id: $0["id"], seq: $0["seq"]) }
            let voiceprints = try Row.fetchAll(db, sql: """
                SELECT id, person_id, embedding, audio_source, meeting_id, speaker_idx, created_at FROM voiceprints WHERE meeting_id = ? ORDER BY id
                """, arguments: [meetingId]).map {
                SpeakerSnapshot.DeletedManyState.VoiceprintState(id: $0["id"], personId: $0["person_id"], embedding: $0["embedding"],
                                                                 audioSource: $0["audio_source"], meetingId: $0["meeting_id"],
                                                                 speakerIdx: $0["speaker_idx"], createdAt: $0["created_at"])
            }
            let people = try Person.order(Column("id")).fetchAll(db)
            var snapshot = try Self.speakerSnapshot(db, meetingId: meetingId)
            for segment in doomed {
                try db.execute(sql: "DELETE FROM search WHERE rowid = ?", arguments: [segment.id])
                try db.execute(sql: "DELETE FROM segments WHERE id = ?", arguments: [segment.id])
            }
            // 剩下的往前補：每一句減掉排在它前面被刪掉的句數（同一句一句刪，第一句的編號不變）
            let removed = doomed.map(\.seq).sorted()
            var shift = 0
            for row in try Row.fetchAll(db, sql: "SELECT id, seq FROM segments WHERE meeting_id = ? ORDER BY seq, id", arguments: [meetingId]) {
                let seq: Int = row["seq"]
                while shift < removed.count, removed[shift] < seq { shift += 1 }
                if shift > 0 { try db.execute(sql: "UPDATE segments SET seq = ? WHERE id = ?", arguments: [seq - shift, row["id"] as Int64]) }
            }
            try Self.removeEmptySpeakers(db, meetingId: meetingId)
            // 實際被拿掉的聲紋、人物（removeEmptySpeakers、deleteOrphanPeople 刪的）才記
            let voiceprintsLeft = Set(try Int64.fetchAll(db, sql: "SELECT id FROM voiceprints WHERE meeting_id = ?", arguments: [meetingId]))
            let peopleLeft = Set(try Int64.fetchAll(db, sql: "SELECT id FROM people"))
            snapshot.deletedMany = .init(lines: lines, seqs: seqs, voiceprints: voiceprints.filter { !voiceprintsLeft.contains($0.id) },
                                         people: people.filter { !peopleLeft.contains($0.id ?? 0) })
            try Self.writeSpeakerUndo(db, meetingId: meetingId, label: label, snapshot)
            return doomed.count
        }
    }

    /// 復原一次刪掉的好幾句（design §144、§151）：先放回人物、聲紋，再用原本的 id 放回句子、索引、校正建議、精簡版，seq 全部照快照設回。
    /// 回傳人物原本的 id → 現在的 id（同名的人已經有了就連到那個人）
    private static func restoreDeletedMany(_ db: Database, meetingId: Int64, _ many: SpeakerSnapshot.DeletedManyState) throws -> [Int64: Int64] {
        func taken(_ table: String, _ id: Int64) throws -> Bool {
            try Int64.fetchOne(db, sql: "SELECT id FROM \(table) WHERE id = ?", arguments: [id]) != nil
        }
        var personIds: [Int64: Int64] = [:]
        for person in many.people {
            guard let old = person.id else { continue }
            if let same = try Int64.fetchOne(db, sql: "SELECT id FROM people WHERE name = ? COLLATE NOCASE", arguments: [person.name]) {
                personIds[old] = same
                continue
            }
            try db.execute(sql: "INSERT INTO people (id, name, created_at) VALUES (?, ?, ?)",
                           arguments: [try taken("people", old) ? nil : old, person.name, person.createdAt])
            personIds[old] = db.lastInsertedRowID
        }
        for v in many.voiceprints {
            let personId = personIds[v.personId] ?? v.personId
            // 人物在這之間被移除了（設定頁）就不放回這份聲紋
            guard try taken("people", personId), try !taken("voiceprints", v.id) else { continue }
            try db.execute(sql: """
                INSERT INTO voiceprints (id, person_id, embedding, audio_source, meeting_id, speaker_idx, created_at) VALUES (?, ?, ?, ?, ?, ?, ?)
                """, arguments: [v.id, personId, v.embedding, v.audioSource, v.meetingId, v.speakerIdx, v.createdAt])
        }
        for line in many.lines {
            guard let id = line.segment.id, try !taken("segments", id) else { continue }
            var segment = line.segment
            try segment.insert(db)
            if segment.kind == "final" { try indexSegment(db, meetingId: meetingId, id: id, text: segment.text) }
            for c in line.corrections {
                // 原本的 id 被用掉了（AUTOINCREMENT，正常不會）就給新的，不要讓整個復原失敗（同 Windows 的刪一句）
                var correction = c
                if let cid = c.id, try taken("corrections", cid) { correction.id = nil }
                try correction.insert(db)
            }
            if let clean = line.clean {
                try db.execute(sql: "INSERT OR REPLACE INTO clean_lines (segment_id, text) VALUES (?, ?)", arguments: [id, clean])
            }
        }
        for s in many.seqs {
            try db.execute(sql: "UPDATE segments SET seq = ? WHERE id = ? AND meeting_id = ?", arguments: [s.seq, s.id, meetingId])
        }
        return personIds
    }

    /// 新增一位說話者（預設名稱），回傳編號
    private static func addSpeaker(_ db: Database, meetingId: Int64) throws -> Int {
        let target = (try Int.fetchOne(db, sql: "SELECT MAX(idx) FROM speakers WHERE meeting_id = ?", arguments: [meetingId]) ?? 0) + 1
        let language = try Meeting.fetchOne(db, key: meetingId)?.meetingLanguage ?? .zh
        var speaker = SpeakerName(meetingId: meetingId, idx: target, name: language.defaultSpeaker(target))
        speaker.audioSource = try String.fetchOne(db, sql: "SELECT audio_source FROM speakers WHERE meeting_id = ? LIMIT 1",
                                                  arguments: [meetingId]) ?? "mix"
        try speaker.insert(db)
        return target
    }

    /// 沒有段落的說話者拿掉
    static func removeEmptySpeakers(_ db: Database, meetingId: Int64) throws {
        let empty = try Int.fetchAll(db, sql: """
            SELECT idx FROM speakers s WHERE meeting_id = ?
              AND NOT EXISTS (SELECT 1 FROM segments g WHERE g.meeting_id = s.meeting_id AND g.speaker = s.idx)
            """, arguments: [meetingId])
        for e in empty {
            try db.execute(sql: "DELETE FROM speakers WHERE meeting_id = ? AND idx = ?", arguments: [meetingId, e])
            try db.execute(sql: "DELETE FROM voiceprints WHERE meeting_id = ? AND speaker_idx = ?", arguments: [meetingId, e])
        }
        try deleteOrphanPeople(db)
    }

    /// 說話者辨識完記下自我檢查的分數（design §24.5），之前按過的「不用了」重設
    func setSpeakerCheck(_ meetingId: Int64, _ score: Double?) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET speaker_check = ?, speaker_hint_dismissed = 0 WHERE id = ?", arguments: [score, meetingId])
        }
    }

    func dismissSpeakerHint(_ meetingId: Int64) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET speaker_hint_dismissed = 1 WHERE id = ?", arguments: [meetingId])
        }
    }
}
