import Foundation
import GRDB

/// 逐字稿：段落、說話者、編輯中的草稿、校正（AppDatabase 照功能分檔，2026-12-01）
extension AppDatabase {
    // MARK: 逐字稿

    /// 「說話者 1」「Speaker 1」「話者 1」這種預設名稱
    static func isDefaultSpeakerName(_ name: String) -> Bool {
        (try? defaultSpeakerPattern.wholeMatch(in: name)) != nil
    }

    /// 語言檔裡每種語言的預設說話者名稱（design §41.1）：「說話者 %lld」→「說話者 \d+」，接成一個樣式
    private static let defaultSpeakerPattern: Regex<AnyRegexOutput> = {
        // 每種語言的寫法，加上中文用簡體時的寫法（「说话者 %lld」，design §47.2）
        let speakers = LanguageProfiles.all.flatMap { [$0.speaker, ChineseScript.toSimplified($0.speaker)] }
        let forms = Array(Set(speakers)).sorted().map { speaker -> String in
            let parts = speaker.components(separatedBy: "%lld")
            return parts.map { NSRegularExpression.escapedPattern(for: $0) }.joined(separator: "\\d+")
        }
        return try! Regex("^(?:" + forms.joined(separator: "|") + ")$")
    }()

    /// 寫入正式逐字稿：取代舊的正式版，並刪掉即時預覽（design §5.3）
    /// voices：每位說話者的聲紋、說話秒數、收音（design §21.4），寫進 speakers
    /// transcribedWith：用哪個引擎轉錄的（breeze、japanese、system，design §21.17）；匯入的逐字稿不寫
    func saveTranscript(_ meetingId: Int64, segments: [Segment], duration: Int, speakerCount: Int,
                        voices: [Int: SpeakerVoice] = [:], transcribedWith: String? = nil,
                        detected: (language: MeetingLanguage, from: MeetingLanguage)? = nil) throws {
        try pool.write { db in
            // 整場確認換的語言（design §138.3）跟逐字稿一起存，不會只存到一半；轉錄途中使用者自己選了語言就照他選的（R166.3）。
            // 要在說話者之前：預設名字照會議語言
            if let detected {
                try db.execute(sql: "UPDATE meetings SET language = ?, language_source = ?, detected_from = ? WHERE id = ? AND language_source IS NOT ?",
                               arguments: [detected.language.rawValue, LanguageSource.detected.rawValue, detected.from.rawValue, meetingId, LanguageSource.manual.rawValue])
            }
            try Self.unindexSegments(db, meetingId: meetingId)
            try Segment.filter(Column("meeting_id") == meetingId).deleteAll(db)
            // 逐字稿換掉了，說話者的復原資料對不上（design §24.2）
            try db.execute(sql: "DELETE FROM speaker_undo WHERE meeting_id = ?", arguments: [meetingId])
            for var s in segments {
                try s.insert(db)
                try Self.indexSegment(db, meetingId: meetingId, id: s.id!, text: s.text)
            }
            // 說話者：保留已改過的名字，新的編號補上預設名字（跟著會議語言）
            let language = try Meeting.fetchOne(db, key: meetingId)?.meetingLanguage ?? .zh
            let existing = try SpeakerName.filter(Column("meeting_id") == meetingId).fetchAll(db)
            // 預設名稱（任何語言的「說話者 1」）不算改過，換了會議語言後要用新語言的預設名稱
            let named = Dictionary(uniqueKeysWithValues: existing.filter { !Self.isDefaultSpeakerName($0.name) }.map { ($0.idx, $0) })
            try SpeakerName.filter(Column("meeting_id") == meetingId).deleteAll(db)
            for idx in stride(from: 1, through: speakerCount, by: 1) {
                var speaker = SpeakerName(meetingId: meetingId, idx: idx,
                                          name: language.defaultSpeaker(idx))
                if let old = named[idx] {
                    speaker.name = old.name
                    speaker.nameSource = old.nameSource == "default" ? "manual" : old.nameSource
                    speaker.personId = old.personId
                    speaker.learnVoice = old.learnVoice   // 「不要用這段聲音」跟著名字保留（design §104.1）
                }
                if let voice = voices[idx] {
                    speaker.embedding = Voiceprint.data(voice.embedding)
                    speaker.speechSeconds = voice.seconds
                    speaker.audioSource = voice.source
                }
                try speaker.insert(db)
            }
            if var m = try Meeting.fetchOne(db, key: meetingId) {
                m.durationSeconds = duration
                if let transcribedWith { m.transcribedWith = transcribedWith }
                m.updatedAt = Clock.now()
                try m.update(db)
            }
        }
    }

    /// 錄音中的即時預覽段落（kind = live）
    func appendLiveSegment(_ meetingId: Int64, start: Double, end: Double, text: String) throws {
        try pool.write { db in
            let seq = try Int.fetchOne(db, sql: "SELECT COALESCE(MAX(seq), -1) + 1 FROM segments WHERE meeting_id = ?",
                                       arguments: [meetingId]) ?? 0
            var segment = Segment(meetingId: meetingId, seq: seq, start: start, end: end, text: text, lowConfidence: false,
                                  speaker: nil, kind: "live")
            try segment.insert(db)
        }
    }

    /// 最後一段即時預覽的字（接上收尾的標點，design §5.3）
    func setLastLiveSegment(_ meetingId: Int64, text: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE segments SET text = ? WHERE id = (SELECT MAX(id) FROM segments WHERE meeting_id = ? AND kind = 'live')",
                           arguments: [text, meetingId])
        }
    }

    /// 某種工作最後一次的紀錄（輔助工作也算；精簡逐字稿失敗時要說明，R96）
    func lastJob(_ meetingId: Int64, kind: JobKind) throws -> Job? {
        try pool.read { db in
            try Job.filter(Column("meeting_id") == meetingId && Column("kind") == kind.rawValue).order(Column("id").desc).fetchOne(db)
        }
    }

    /// 精簡逐字稿（R96）：段落 id → 精簡後的文字（空字串是整句都是贅字）；沒產生過是空的
    func cleanLines(_ meetingId: Int64) throws -> [Int64: String] {
        try pool.read { db in
            let rows = try Row.fetchAll(db, sql: """
                SELECT c.segment_id, c.text FROM clean_lines c JOIN segments s ON s.id = c.segment_id WHERE s.meeting_id = ?
                """, arguments: [meetingId])
            return Dictionary(uniqueKeysWithValues: rows.map { (Int64.fromDatabaseValue($0[0]) ?? 0, String.fromDatabaseValue($0[1]) ?? "") })
        }
    }

    /// 存精簡逐字稿：這場會議原本的精簡版整份換掉；段落已經不在（整理期間被刪、重新轉錄）的跳過
    func saveCleanLines(_ meetingId: Int64, _ lines: [Int64: String]) throws {
        try pool.write { db in
            try db.execute(sql: "DELETE FROM clean_lines WHERE segment_id IN (SELECT id FROM segments WHERE meeting_id = ?)", arguments: [meetingId])
            for (id, text) in lines {
                try db.execute(sql: """
                    INSERT INTO clean_lines (segment_id, text) SELECT id, ? FROM segments WHERE id = ? AND meeting_id = ?
                    """, arguments: [text, id, meetingId])
            }
        }
    }

    func updateSegmentText(_ id: Int64, text: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE segments SET text = ? WHERE id = ?", arguments: [text, id])
            try db.execute(sql: "UPDATE search SET text = ? WHERE rowid = ?", arguments: [text, id])
        }
    }

    // MARK: 編輯中的草稿（design §21.15、R20.6）

    /// key：review:<題目>、review-skip:<題目>、speaker-review:…、segment:<段落 id>、note-item（紀錄的一條）、lost-note-item（那一條不在了）、ask（提問）。
    /// 找和刪都照 key 的開頭，一種不能是另一種的開頭
    func drafts(_ meetingId: Int64) throws -> [String: String] {
        try pool.read { db in
            Dictionary(try Row.fetchAll(db, sql: "SELECT key, text FROM drafts WHERE meeting_id = ?", arguments: [meetingId])
                .map { ($0["key"] as String, $0["text"] as String) }, uniquingKeysWith: { a, _ in a })
        }
    }

    /// 最近改過、key 以 prefix 開頭的草稿
    func latestDraft(_ meetingId: Int64, prefix: String) throws -> (key: String, text: String)? {
        try pool.read { db in
            try Row.fetchOne(db, sql: "SELECT key, text FROM drafts WHERE meeting_id = ? AND substr(key, 1, ?) = ? ORDER BY updated_at DESC LIMIT 1",
                             arguments: [meetingId, prefix.count, prefix]).map { ($0["key"], $0["text"]) }
        }
    }

    /// 每一場的這種草稿，最近改過的在前面
    func drafts(key: String) throws -> [(meetingId: Int64, text: String)] {
        try pool.read { db in
            try Row.fetchAll(db, sql: "SELECT meeting_id, text FROM drafts WHERE key = ? ORDER BY updated_at DESC", arguments: [key])
                .map { ($0["meeting_id"], $0["text"]) }
        }
    }

    /// 存草稿；text 是空的就刪掉
    func setDraft(_ meetingId: Int64, key: String, text: String) throws {
        try pool.write { db in
            if text.isEmpty {
                try db.execute(sql: "DELETE FROM drafts WHERE meeting_id = ? AND key = ?", arguments: [meetingId, key])
            } else {
                try db.execute(sql: """
                    INSERT INTO drafts (meeting_id, key, text, updated_at) VALUES (?, ?, ?, ?)
                    ON CONFLICT (meeting_id, key) DO UPDATE SET text = excluded.text, updated_at = excluded.updated_at
                    """, arguments: [meetingId, key, text, Clock.now()])
            }
        }
    }

    func deleteDrafts(_ meetingId: Int64, prefix: String) throws {
        try pool.write { db in
            try db.execute(sql: "DELETE FROM drafts WHERE meeting_id = ? AND substr(key, 1, ?) = ?", arguments: [meetingId, prefix.count, prefix])
        }
    }

    // MARK: 逐字稿校正（design §17.4）

    func corrections(_ meetingId: Int64) throws -> [Correction] {
        try pool.read { db in try Correction.filter(Column("meeting_id") == meetingId).order(Column("id")).fetchAll(db) }
    }

    /// 存一次校正的結果：之前還沒處理的建議換成這次的，已接受、已拒絕的保留。
    /// 檢查的時候使用者刪掉的句子跳過（不然外鍵失敗，一則都存不進去）；回傳存了幾則
    @discardableResult
    func saveCorrections(_ meetingId: Int64, _ items: [Correction]) throws -> Int {
        try pool.write { db in
            try db.execute(sql: "DELETE FROM corrections WHERE meeting_id = ? AND status = 'pending'", arguments: [meetingId])
            let segments = Set(try Int64.fetchAll(db, sql: "SELECT id FROM segments WHERE meeting_id = ?", arguments: [meetingId]))
            let kept = items.filter { segments.contains($0.segmentId) }
            for var item in kept { try item.insert(db) }
            return kept.count
        }
    }

    /// 接受：改段落文字（含搜尋索引）。段落之後被改過、找不到原文時回傳 false
    @discardableResult
    func acceptCorrection(_ id: Int64) throws -> Bool {
        try pool.write { db in try Self.acceptCorrection(db, id) }
    }

    /// 一次接受多則（同一個詞的每一處，或全部，design §21.11）：同一個交易；回傳沒套用的數量（段落之後改過）
    func acceptCorrections(_ ids: [Int64]) throws -> Int {
        try pool.write { db in try ids.filter { try !Self.acceptCorrection(db, $0) }.count }
    }

    private static func acceptCorrection(_ db: Database, _ id: Int64) throws -> Bool {
        guard var correction = try Correction.fetchOne(db, key: id), correction.status == "pending",
              let segment = try Segment.fetchOne(db, key: correction.segmentId),
              let text = TranscriptCorrection.apply(correction.suggestionValue, to: segment.text) else { return false }
        try db.execute(sql: "UPDATE segments SET text = ? WHERE id = ?", arguments: [text, segment.id])
        try db.execute(sql: "UPDATE search SET text = ? WHERE rowid = ?", arguments: [text, segment.id])
        correction.status = "accepted"
        try correction.update(db)
        return true
    }

    /// 還原已接受的建議：改回原文，回到待確認
    @discardableResult
    func revertCorrection(_ id: Int64) throws -> Bool {
        try pool.write { db in
            guard var correction = try Correction.fetchOne(db, key: id), correction.status == "accepted",
                  let segment = try Segment.fetchOne(db, key: correction.segmentId),
                  let text = TranscriptCorrection.revert(correction.suggestionValue, in: segment.text) else { return false }
            try db.execute(sql: "UPDATE segments SET text = ? WHERE id = ?", arguments: [text, segment.id])
            try db.execute(sql: "UPDATE search SET text = ? WHERE rowid = ?", arguments: [text, segment.id])
            correction.status = "pending"
            try correction.update(db)
            return true
        }
    }

    func rejectCorrection(_ id: Int64) throws {
        try rejectCorrections([id])
    }

    func rejectCorrections(_ ids: [Int64]) throws {
        try pool.write { db in
            for id in ids {
                try db.execute(sql: "UPDATE corrections SET status = 'rejected' WHERE id = ? AND status = 'pending'", arguments: [id])
            }
        }
    }

    func speakers(_ meetingId: Int64) throws -> [SpeakerName] {
        try pool.read { db in try SpeakerName.filter(Column("meeting_id") == meetingId).order(Column("idx")).fetchAll(db) }
    }

    /// 只改名字和名字的來源，不動聲紋等其他欄位（design §21.1）
    func renameSpeaker(_ meetingId: Int64, idx: Int, name: String) throws {
        try pool.write { db in
            try db.execute(sql: """
                INSERT INTO speakers (meeting_id, idx, name, name_source) VALUES (?, ?, ?, ?)
                ON CONFLICT (meeting_id, idx) DO UPDATE SET name = excluded.name, name_source = excluded.name_source
                """, arguments: [meetingId, idx, name, Self.isDefaultSpeakerName(name) ? "default" : "manual"])
            // 改名之後不能再復原合併、改句子（復原會把名字一起換回去，跟會議紀錄對不上，design §24.4）
            try db.execute(sql: "DELETE FROM speaker_undo WHERE meeting_id = ?", arguments: [meetingId])
        }
    }
}
