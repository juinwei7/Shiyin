import Foundation
import GRDB

/// 會議紀錄和版本、範本（AppDatabase 照功能分檔，2026-12-01）
extension AppDatabase {
    // MARK: 會議紀錄

    /// 寫入新的會議紀錄，舊的那一版存進 notes_versions（R6.7）
    /// 會議紀錄怎麼來的，決定草稿狀態和要不要留版本（design §21.3）
    enum NotesSource {
        case edit        // 手動編輯、取代、略過待確認、匯入：草稿被改過就標成 2（改過的草稿）
        case draft       // 用即時逐字稿整理的草稿：notes_draft = 1，不留版本
        case generated   // 正式整理：取代沒改過的草稿不留版本；取代改過的草稿留一版（原因「草稿（改過）」）
        case revised     // 校稿：在草稿上校稿，結果仍然是草稿（2）
    }

    /// 回傳是否取代了使用者改過的草稿（畫面要提示，design §21.3）
    @discardableResult
    func saveNotes(_ meetingId: Int64, notes: MeetingNotes, by provider: String?, reason: String, source: NotesSource = .edit,
                   template: String? = nil) throws -> Bool {
        try pool.write { db in try Self.saveNotes(db, meetingId, notes: notes, by: provider, reason: reason, source: source, template: template) }
    }

    /// template：整理、草稿用的範本（design §89），記在會議上；舊的那一版帶著它原本的範本存進版本紀錄
    @discardableResult
    static func saveNotes(_ db: Database, _ meetingId: Int64, notes: MeetingNotes, by provider: String?, reason: String,
                                  source: NotesSource = .edit, template: String? = nil) throws -> Bool {
        guard var m = try Meeting.fetchOne(db, key: meetingId) else { return false }
        let wasDraft = m.notesDraft
        var keepVersion = true
        var versionReason = reason
        switch source {
        case .edit: if wasDraft != 0 { m.notesDraft = 2 }
        case .draft:
            keepVersion = false
            m.notesDraft = 1
        case .generated:
            if wasDraft == 1 { keepVersion = false }
            if wasDraft == 2 { versionReason = String(localized: "草稿（改過）") }
            m.notesDraft = 0
        case .revised: if wasDraft != 0 { m.notesDraft = 2 }
        }
        if keepVersion, let old = m.notes {
            var version = NotesVersion(meetingId: meetingId, notes: old, reason: versionReason, templateId: m.notesTemplate)
            try version.insert(db)
        }
        if source == .generated || source == .draft { m.notesTemplate = template }
        m.notes = notes.jsonString()
        if let provider { m.notesBy = provider }
        if !m.titleLocked && !notes.title.trimmingCharacters(in: .whitespaces).isEmpty {
            m.title = notes.title.trimmingCharacters(in: .whitespaces)
        }
        m.updatedAt = Clock.now()
        try m.update(db)
        try index(db, meetingId: meetingId, kind: .notes, ref: 0, text: notes.plainText)
        try index(db, meetingId: meetingId, kind: .title, ref: 0, text: m.displayTitle)
        return source == .generated && wasDraft == 2
    }

    /// 版本紀錄（R115、design §89）：目前的在最前面，再來由新到舊。
    /// notes_versions 的一列是「被換掉的那一版」，reason、created_at 是換掉它的那次存檔，
    /// 所以每一版怎麼來的、什麼時候，看比它舊的那一列；最舊的一版不知道（nil）
    func notesHistory(_ meetingId: Int64) throws -> [NotesHistoryEntry] {
        try pool.read { db in
            guard let meeting = try Meeting.fetchOne(db, key: meetingId), let current = meeting.decodedNotes else { return [] }
            let rows = try NotesVersion.filter(Column("meeting_id") == meetingId).order(Column("id")).fetchAll(db)
            var entries: [NotesHistoryEntry] = []
            for (k, row) in rows.enumerated() {
                guard let notes = try? JSONDecoder().decode(MeetingNotes.self, from: Data(row.notes.utf8)) else { continue }
                entries.append(NotesHistoryEntry(versionId: row.id, notes: notes, templateId: row.templateId,
                                                 origin: k > 0 ? rows[k - 1].reason : nil, time: k > 0 ? rows[k - 1].createdAt : nil))
            }
            entries.append(NotesHistoryEntry(versionId: nil, notes: current, templateId: meeting.notesTemplate,
                                             origin: rows.last?.reason, time: rows.last?.createdAt))
            return entries.reversed()
        }
    }

    /// 改用以前的某一版（R115.3）：目前的存成一版（原因「改用以前的版本」），那一版變成目前的紀錄（不刪，可以再換回來）；
    /// 會議的範本換成那一版的範本（範本還在的話）。回傳是否換了
    @discardableResult
    func useNotesVersion(_ meetingId: Int64, versionId: Int64) throws -> Bool {
        try pool.write { db in
            guard let version = try NotesVersion.fetchOne(db, key: versionId), version.meetingId == meetingId,
                  var m = try Meeting.fetchOne(db, key: meetingId) else { return false }
            if let old = m.notes {
                var archived = NotesVersion(meetingId: meetingId, notes: old, reason: String(localized: "改用以前的版本"), templateId: m.notesTemplate)
                try archived.insert(db)
            }
            m.notes = version.notes
            m.notesTemplate = version.templateId
            m.notesDraft = try Self.draftAfterRestoring(db, m)
            if let template = version.templateId, try TemplateRecord.fetchOne(db, key: template) != nil { m.templateId = template }
            if !m.titleLocked, let title = m.decodedNotes?.title.trimmingCharacters(in: .whitespaces), !title.isEmpty { m.title = title }
            m.updatedAt = Clock.now()
            try m.update(db)
            try Self.index(db, meetingId: meetingId, kind: .notes, ref: 0, text: m.decodedNotes?.plainText ?? "")
            try Self.index(db, meetingId: meetingId, kind: .title, ref: 0, text: m.displayTitle)
            return true
        }
    }

    /// 已經問過的待確認題目（design §88）：版本紀錄（舊到新）和目前紀錄的題目，去掉前後空白、去重複，最多最近的 60 題
    func askedReviewQuestions(_ meetingId: Int64) throws -> [String] {
        try pool.read { db in
            let versions = try NotesVersion.filter(Column("meeting_id") == meetingId).order(Column("id")).fetchAll(db)
            let current = try Meeting.fetchOne(db, key: meetingId)?.decodedNotes
            var seen = Set<String>()
            var asked: [String] = []
            for notes in versions.compactMap({ try? JSONDecoder().decode(MeetingNotes.self, from: Data($0.notes.utf8)) }) + [current].compactMap({ $0 }) {
                for item in notes.reviewItems {
                    let question = item.question.trimmingCharacters(in: .whitespacesAndNewlines)
                    if !question.isEmpty, seen.insert(MeetingNotes.questionKey(question)).inserted { asked.append(question) }
                }
            }
            return Array(asked.suffix(60))
        }
    }

    /// 復原上一版：成功回傳 true
    func undoNotes(_ meetingId: Int64) throws -> Bool {
        try pool.write { db in try Self.undoNotes(db, meetingId) }
    }

    /// 換成之前的某一版以後還算不算草稿：還沒有正式逐字稿時，之前的那一版也是用即時逐字稿整理的，照舊算（改過的）草稿，
    /// 不然轉錄失敗時會當成已經有正式的紀錄（design §21.3）；其他的不再當草稿
    private static func draftAfterRestoring(_ db: Database, _ m: Meeting) throws -> Int {
        guard m.notesDraft != 0, let id = m.id, try !hasTranscript(db, id) else { return 0 }
        return 2
    }

    static func undoNotes(_ db: Database, _ meetingId: Int64) throws -> Bool {
        guard let version = try NotesVersion.filter(Column("meeting_id") == meetingId).order(Column("id").desc).fetchOne(db),
              var m = try Meeting.fetchOne(db, key: meetingId) else { return false }
        m.notes = version.notes
        m.notesTemplate = version.templateId
        m.notesDraft = try draftAfterRestoring(db, m)
        if !m.titleLocked, let title = m.decodedNotes?.title, !title.isEmpty { m.title = title }
        m.updatedAt = Clock.now()
        try m.update(db)
        _ = try version.delete(db)
        try index(db, meetingId: meetingId, kind: .notes, ref: 0, text: m.decodedNotes?.plainText ?? "")
        try index(db, meetingId: meetingId, kind: .title, ref: 0, text: m.displayTitle)
        return true
    }

    /// 取代前先算會改到幾處（R160.11、design §135.4）：比對同 replace，逐字稿看這場所有的段落（即時逐字稿的也會被改）
    func countOccurrences(_ meetingId: Int64, find: String) throws -> ReplaceResult {
        guard !find.isEmpty else { return ReplaceResult(segmentsChanged: 0, notesChanged: false) }
        return try pool.read { db in
            let segments = try Segment.filter(Column("meeting_id") == meetingId).fetchAll(db).count { $0.text.contains(find) }
            // 換成一定不一樣的字：replacing 有比對到就會變
            let notes = try Meeting.fetchOne(db, key: meetingId)?.decodedNotes.map { $0.replacing(find, with: find + "\u{1}") != $0 } ?? false
            return ReplaceResult(segmentsChanged: segments, notesChanged: notes)
        }
    }

    /// 這場逐字稿每一段的字（「一起改逐字稿」的候選在記憶體裡數，規則同 countOccurrences 的段數，R163）
    func segmentTexts(_ meetingId: Int64) throws -> [String] {
        try pool.read { db in try String.fetchAll(db, sql: "SELECT text FROM segments WHERE meeting_id = ?", arguments: [meetingId]) }
    }

    /// 全文取代：逐字稿＋會議紀錄（沿用第二版）
    func replace(_ meetingId: Int64, find: String, with replacement: String) throws -> ReplaceResult {
        try pool.write { db in
            var changed = 0
            for var s in try Segment.filter(Column("meeting_id") == meetingId).fetchAll(db) where s.text.contains(find) {
                s.text = s.text.replacingOccurrences(of: find, with: replacement)
                try s.update(db)
                try db.execute(sql: "UPDATE search SET text = ? WHERE rowid = ?", arguments: [s.text, s.id])
                changed += 1
            }
            var notesChanged = false
            if let m = try Meeting.fetchOne(db, key: meetingId), let notes = m.decodedNotes {
                let updated = notes.replacing(find, with: replacement)
                if updated != notes {
                    try Self.saveNotes(db, meetingId, notes: updated, by: nil, reason: String(localized: "取代「\(find)」→「\(replacement)」"))
                    notesChanged = true
                }
            }
            return ReplaceResult(segmentsChanged: changed, notesChanged: notesChanged)
        }
    }

    /// 只略過、不需要 LLM 的待確認題目：直接從會議紀錄移除
    func dismissReviewItems(_ meetingId: Int64, indexes: Set<Int>) throws {
        try resolveReviewItems(meetingId, confirmed: [], dismissed: indexes)
    }

    /// 確認（是非題回答「是」）和略過的題目直接從紀錄移除（R41.4、design §31.3），留一個版本；兩種都沒有就不動
    func resolveReviewItems(_ meetingId: Int64, confirmed: Set<Int>, dismissed: Set<Int>) throws {
        let indexes = confirmed.union(dismissed)
        guard !indexes.isEmpty else { return }
        let reason = dismissed.isEmpty ? String(localized: "確認待確認")
            : confirmed.isEmpty ? String(localized: "略過待確認") : String(localized: "確認、略過待確認")
        try pool.write { db in
            guard let m = try Meeting.fetchOne(db, key: meetingId), var notes = m.decodedNotes else { return }
            notes.reviewItems = notes.reviewItems.enumerated().filter { !indexes.contains($0.offset) }.map(\.element)
            try Self.saveNotes(db, meetingId, notes: notes, by: nil, reason: reason)
        }
    }

    // MARK: 範本

    /// 內建範本依固定順序（一般會議在最前面），自訂範本接在後面依名稱排序
    func templates() throws -> [TemplateRecord] {
        let order = BuiltinTemplates.all.map(\.id)
        return try pool.read { db in try TemplateRecord.fetchAll(db) }.sorted { a, b in
            switch (order.firstIndex(of: a.id), order.firstIndex(of: b.id)) {
            case let (x?, y?): return x < y
            case (_?, nil): return true
            case (nil, _?): return false
            default: return a.name < b.name
            }
        }
    }

    func saveTemplate(_ template: TemplateRecord) throws {
        try pool.write { db in
            var t = template
            t.updatedAt = Clock.now()
            try t.save(db)
        }
    }

    func deleteTemplate(_ id: String) throws {
        _ = try pool.write { db in try TemplateRecord.deleteOne(db, key: id) }
    }
}
