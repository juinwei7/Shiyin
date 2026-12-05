import Foundation
import GRDB

/// 會議：清單、建立、標題和資料夾、垃圾桶、永久刪除（AppDatabase 照功能分檔，2026-12-01）
extension AppDatabase {
    // MARK: 會議

    func meetingRows(trash: Bool = false) throws -> [MeetingRow] {
        try pool.read { db in
            let meetings = try Meeting
                .filter(trash ? Column("deleted_at") != nil : Column("deleted_at") == nil)
                .order(sql: "meeting_date DESC, id DESC").fetchAll(db)
            // 背景的輔助工作（壓縮、逐字稿校正、猜說話者、重新辨識說話者）不算會議的狀態（design §21.2、§23.3）
            let auxiliary = JobKind.allCases.filter(\.isAuxiliary).map { "'\($0.rawValue)'" }.joined(separator: ", ")
            let latest = try Job.fetchAll(db, sql: "SELECT * FROM jobs WHERE id IN (SELECT MAX(id) FROM jobs WHERE kind NOT IN (\(auxiliary)) GROUP BY meeting_id)")
            let byMeeting = Dictionary(uniqueKeysWithValues: latest.map { ($0.meetingId, $0) })
            // 待確認的題數也算說話者的建議（R33.3）
            let speakerQuestions = Dictionary(uniqueKeysWithValues: try Row.fetchAll(db, sql: """
                SELECT meeting_id, COUNT(*) AS n FROM speakers WHERE name_source = 'default' AND suggested_name IS NOT NULL GROUP BY meeting_id
                """).map { (Int64($0["meeting_id"] as Int64), Int($0["n"] as Int64)) })
            return meetings.map { m in
                MeetingRow(meeting: m, latestJob: byMeeting[m.id ?? 0],
                           reviewCount: (m.decodedNotes?.reviewItems.count ?? 0) + (speakerQuestions[m.id ?? 0] ?? 0))
            }
        }
    }

    /// 清單上的一列（同 meetingRows 的算法）：只改了一場的說話者、紀錄時換掉那一列，不用整份重讀
    func meetingRow(_ id: Int64) throws -> MeetingRow? {
        try pool.read { db in
            guard let meeting = try Meeting.fetchOne(db, key: id) else { return nil }
            let auxiliary = JobKind.allCases.filter(\.isAuxiliary).map { "'\($0.rawValue)'" }.joined(separator: ", ")
            let latest = try Job.fetchOne(db, sql: "SELECT * FROM jobs WHERE meeting_id = ? AND kind NOT IN (\(auxiliary)) ORDER BY id DESC LIMIT 1",
                                          arguments: [id])
            let speakerQuestions = try Int.fetchOne(db, sql: """
                SELECT COUNT(*) FROM speakers WHERE meeting_id = ? AND name_source = 'default' AND suggested_name IS NOT NULL
                """, arguments: [id]) ?? 0
            return MeetingRow(meeting: meeting, latestJob: latest,
                              reviewCount: (meeting.decodedNotes?.reviewItems.count ?? 0) + speakerQuestions)
        }
    }

    func meeting(_ id: Int64) throws -> Meeting? {
        try pool.read { db in try Meeting.fetchOne(db, key: id) }
    }

    func segments(_ meetingId: Int64, kind: String = "final") throws -> [Segment] {
        try pool.read { db in
            try Segment.filter(Column("meeting_id") == meetingId && Column("kind") == kind).order(Column("seq")).fetchAll(db)
        }
    }

    /// 只讀這幾段（改一段文字、接受校正之後，design §21.12）
    func segments(ids: [Int64]) throws -> [Segment] {
        try pool.read { db in try Segment.filter(ids.contains(Column("id"))).fetchAll(db) }
    }

    func versionCount(_ meetingId: Int64) throws -> Int {
        try pool.read { db in try NotesVersion.filter(Column("meeting_id") == meetingId).fetchCount(db) }
    }

    func latestJob(_ meetingId: Int64) throws -> Job? {
        try pool.read { db in
            try Job.filter(Column("meeting_id") == meetingId && !JobKind.allCases.filter(\.isAuxiliary).map(\.rawValue).contains(Column("kind")))
                .order(Column("id").desc).fetchOne(db)
        }
    }

    /// 排隊中、進行中的依回答修正送了哪些題目（題目文字）：前一批還在修正時可以接著送，每一批是一個工作（design §31.2、GitHub #41）
    func revisingQuestions(_ meetingId: Int64) throws -> Set<String> {
        let payloads = try pool.read { db in
            try String.fetchAll(db, sql: "SELECT payload FROM jobs WHERE meeting_id = ? AND kind = ? AND status IN (?, ?) AND payload IS NOT NULL",
                                arguments: [meetingId, JobKind.revise.rawValue, JobStatus.queued.rawValue, JobStatus.running.rawValue])
        }
        return Set(payloads.flatMap { (try? JSONDecoder().decode(RevisePayload.self, from: Data($0.utf8)))?.answers.map(\.question) ?? [] })
    }

    /// 最後一次完成的轉錄只做到第幾秒（沒人說話太久而自動停止，design §35.3）；轉錄了全部是 nil
    func transcribedUntil(_ meetingId: Int64) throws -> Double? {
        try pool.read { db in
            let payload = try String.fetchOne(db, sql: """
                SELECT payload FROM jobs WHERE meeting_id = ? AND kind = 'transcribe' AND status = 'done' ORDER BY id DESC LIMIT 1
                """, arguments: [meetingId])
            return payload.flatMap { try? JSONDecoder().decode(TranscribePayload.self, from: Data($0.utf8)) }?.until
        }
    }

    /// 建立會議並給定錄音檔名（需要先拿到 id 才能命名，所以在同一個交易裡做兩步）
    func insertMeeting(_ meeting: Meeting, audioExtension: String?) throws -> Meeting {
        try pool.write { db in
            var m = meeting
            try m.insert(db)
            if let audioExtension { m.audioFile = "\(m.id!).\(audioExtension)" }
            try m.update(db)
            try Self.index(db, meetingId: m.id!, kind: .title, ref: 0, text: m.displayTitle)
            return m
        }
    }

    func updateMeeting(_ meeting: Meeting) throws {
        try pool.write { db in
            var m = meeting
            m.updatedAt = Clock.now()
            try m.update(db)
            try Self.index(db, meetingId: m.id!, kind: .title, ref: 0, text: m.displayTitle)
            try Self.index(db, meetingId: m.id!, kind: .userNotes, ref: 0, text: m.userNotes)
        }
    }

    /// 移進資料夾（R9.2）；folderId 是 nil 時移出資料夾
    func setFolder(_ ids: [Int64], folderId: Int64?) throws {
        guard !ids.isEmpty else { return }
        try pool.write { db in
            for id in ids {
                // 自己移進、移出資料夾後不再自動放、不再建議（design §72）
                try db.execute(sql: "UPDATE meetings SET folder_id = ?, folder_decided = 1, updated_at = ? WHERE id = ?", arguments: [folderId, Clock.now(), id])
            }
        }
    }

    /// 建一個資料夾（R104）：已經有這個名字就回傳那一個的 id
    @discardableResult
    func createFolder(_ name: String) throws -> Int64 {
        try pool.write { db in try Self.folderId(db, creating: name) }
    }

    nonisolated static func folderId(_ db: Database, creating name: String) throws -> Int64 {
        if let id = try Int64.fetchOne(db, sql: "SELECT id FROM folders WHERE name = ?", arguments: [name]) { return id }
        try db.execute(sql: "INSERT INTO folders (name, created_at) VALUES (?, ?)", arguments: [name, Clock.now()])
        return db.lastInsertedRowID
    }

    /// 資料夾的名字（MCP、背景工作用；畫面用 AppModel.folderName）；nil、找不到時 nil
    func folderName(_ id: Int64?) throws -> String? {
        guard let id else { return nil }
        return try pool.read { db in try String.fetchOne(db, sql: "SELECT name FROM folders WHERE id = ?", arguments: [id]) }
    }

    /// 所有資料夾（會議都移走了也還在，R104）
    func folders() throws -> [Folder] {
        try pool.read { db in try Folder.order(Column("id")).fetchAll(db) }
    }

    /// 重新命名（design §92.2）：跟別的資料夾同名時合併進那一個（會議移過去；那一個沒有條件就帶過去，有就用它的），
    /// 回傳最後留下的資料夾 id
    @discardableResult
    func renameFolder(_ id: Int64, to name: String) throws -> Int64 {
        guard !name.isEmpty else { return id }
        return try pool.write { db in
            guard let target = try Int64.fetchOne(db, sql: "SELECT id FROM folders WHERE name = ? AND id <> ?", arguments: [name, id]) else {
                try db.execute(sql: "UPDATE folders SET name = ? WHERE id = ?", arguments: [name, id])
                return id
            }
            try db.execute(sql: "UPDATE meetings SET folder_id = ?, updated_at = ? WHERE folder_id = ?", arguments: [target, Clock.now(), id])
            let targetHasRule = try Bool.fetchOne(db, sql: "SELECT 1 FROM folder_rules WHERE folder_id = ?", arguments: [target]) ?? false
            if !targetHasRule {
                try db.execute(sql: "UPDATE folder_rules SET folder_id = ? WHERE folder_id = ?", arguments: [target, id])
            }
            // 條件還掛在這個資料夾上的話跟著刪（ON DELETE CASCADE）
            try db.execute(sql: "DELETE FROM folders WHERE id = ?", arguments: [id])
            return target
        }
    }

    /// 刪除資料夾：會議留著、移回「不在資料夾」（垃圾桶裡的也是），條件一起刪
    func deleteFolder(_ id: Int64) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET folder_id = NULL, updated_at = ? WHERE folder_id = ?", arguments: [Clock.now(), id])
            try db.execute(sql: "DELETE FROM folders WHERE id = ?", arguments: [id])
        }
    }

    /// 錄音中途當掉、連錄音檔都沒有的會議（design §20.6）
    func emptyRecordingMeetings() throws -> [Int64] {
        try pool.read { db in
            try Int64.fetchAll(db, sql: "SELECT id FROM meetings WHERE source = 'recording' AND audio_file = '' AND deleted_at IS NULL")
        }
    }

    /// 永久刪除（垃圾桶清除或使用者確認）；參考文件的原始檔一起刪（design §39.1）
    func deleteMeeting(_ id: Int64) throws {
        let files = try pool.write { db -> [String] in
            let documents = try MeetingDocument.filter(Column("meeting_id") == id).fetchAll(db)
            let files = documents.map(\.file)
            // 段落、畫面會跟著會議刪掉（ON DELETE CASCADE），所以先刪索引
            try Self.unindexSegments(db, meetingId: id)
            try Self.unindexMeeting(db, meetingId: id)
            for screen in documents where screen.isScreen {
                try db.execute(sql: "DELETE FROM search WHERE rowid = ?", arguments: [Self.screenRowidBase + screen.id!])
            }
            _ = try Meeting.deleteOne(db, key: id)
            return files
        }
        files.forEach(removeDocumentFile)
    }

    /// 從 cut 秒分成兩場（R90、design §64）：開始時間 ≥ cut 的段落、標記重點搬到新的一場，時間減 cut；說話者兩邊各留有段落的，
    /// 只在新的一場說話的人，聲紋改指新的一場。audioExtension 是切好的錄音的副檔名（兩場相同，原本那場的檔名跟著換，D172）。
    /// 回傳新的一場（錄音檔名已經給好，檔案由呼叫的人搬）
    func splitMeeting(_ id: Int64, at cut: Double, title: String, audioExtension: String?) throws -> Meeting? {
        try pool.write { db in try Self.splitMeeting(db, id, at: cut, title: title, audioExtension: audioExtension) }
    }

    /// 同上，在呼叫的人的交易裡（編輯會議套用時一起分，design §81.1）
    static func splitMeeting(_ db: Database, _ id: Int64, at cut: Double, title: String, audioExtension: String?) throws -> Meeting? {
        guard var original = try Meeting.fetchOne(db, key: id) else { return nil }
        // 麥克風暫停的標示（design §90.2）：分成兩場後時間對不上，拿掉
        try db.execute(sql: "DELETE FROM mic_pauses WHERE meeting_id = ?", arguments: [id])
        var meeting = original
        meeting.id = nil
        meeting.sharedId = nil   // 分出來的是自己做的，再匯入時「取代」不碰它（design §99.4）
        meeting.title = title
        meeting.audioFile = ""
        meeting.notes = nil
        meeting.notesBy = nil
        meeting.notesDraft = 0
        meeting.userNotes = ""
        meeting.speakerHintDismissed = false
        meeting.durationSeconds = original.durationSeconds.map { max(0, $0 - Int(cut.rounded())) }
        let started = ISO8601DateFormatter().date(from: original.createdAt) ?? Date()
        meeting.createdAt = ISO8601DateFormatter().string(from: started.addingTimeInterval(cut))
        meeting.updatedAt = Clock.now()
        try meeting.insert(db)
        let newId = meeting.id!
        if let audioExtension {
            meeting.audioFile = "\(newId).\(audioExtension)"
            try meeting.update(db)
        }
        try index(db, meetingId: newId, kind: .title, ref: 0, text: meeting.displayTitle)

        let moved = try Segment.filter(Column("meeting_id") == id && Column("start") >= cut).order(Column("seq")).fetchAll(db).compactMap(\.id)
        for (seq, segmentId) in moved.enumerated() {
            try db.execute(sql: "UPDATE segments SET meeting_id = ?, seq = ?, start = MAX(0, start - ?), end = MAX(0, end - ?) WHERE id = ?",
                           arguments: [newId, seq, cut, cut, segmentId])
        }
        for chunk in stride(from: 0, to: moved.count, by: 500).map({ Array(moved[$0..<min($0 + 500, moved.count)]) }) {
            let marks = chunk.map { _ in "?" }.joined(separator: ",")
            try db.execute(sql: "UPDATE corrections SET meeting_id = ? WHERE segment_id IN (\(marks))", arguments: StatementArguments([newId] + chunk))
            try db.execute(sql: "UPDATE search SET meeting_id = ? WHERE rowid IN (\(marks))", arguments: StatementArguments([newId] + chunk))
        }
        try db.execute(sql: "UPDATE bookmarks SET meeting_id = ?, time = MAX(0, time - ?) WHERE meeting_id = ? AND time >= ?",
                       arguments: [newId, cut, id, cut])
        // 會議中的畫面（design §83.7）：切點之後的搬到新的一場（檔案在 documents/<id>/，id 不變不用搬）
        try db.execute(sql: "UPDATE documents SET meeting_id = ?, at = MAX(0, at - ?) WHERE meeting_id = ? AND at IS NOT NULL AND at >= ?",
                       arguments: [newId, cut, id, cut])
        try db.execute(sql: "UPDATE search SET meeting_id = ? WHERE rowid IN (SELECT ? + id FROM documents WHERE meeting_id = ? AND at IS NOT NULL)",
                       arguments: [newId, screenRowidBase, newId])

        func speaks(_ meetingId: Int64, _ idx: Int) throws -> Bool {
            try Bool.fetchOne(db, sql: "SELECT EXISTS (SELECT 1 FROM segments WHERE meeting_id = ? AND speaker = ?)", arguments: [meetingId, idx]) ?? false
        }
        for var speaker in try SpeakerName.filter(Column("meeting_id") == id).fetchAll(db) {
            if try !speaks(id, speaker.idx), try speaks(newId, speaker.idx) {
                try db.execute(sql: "UPDATE voiceprints SET meeting_id = ? WHERE meeting_id = ? AND speaker_idx = ?", arguments: [newId, id, speaker.idx])
            }
            speaker.meetingId = newId
            try speaker.insert(db)
        }
        try removeEmptySpeakers(db, meetingId: id)
        try removeEmptySpeakers(db, meetingId: newId)

        original.durationSeconds = Int(cut.rounded())
        if let audioExtension { original.audioFile = "\(id).\(audioExtension)" }
        original.updatedAt = Clock.now()
        try original.update(db)
        // 段落換了，說話者的復原對不上（design §24.2）
        try db.execute(sql: "DELETE FROM speaker_undo WHERE meeting_id = ?", arguments: [id])
        return meeting
    }

    /// 這場會議有沒有排隊中或執行中的工作（任何種類，含壓縮、校正這些輔助工作）
    func hasActiveJobs(_ meetingId: Int64) throws -> Bool {
        try pool.read { db in
            try Job.filter(Column("meeting_id") == meetingId
                           && [JobStatus.queued.rawValue, JobStatus.running.rawValue].contains(Column("status"))).fetchCount(db) > 0
        }
    }

    /// 移到垃圾桶或還原（R9.3）
    func setTrashed(_ id: Int64, _ trashed: Bool) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET deleted_at = ? WHERE id = ?", arguments: [trashed ? Clock.now() : nil, id])
        }
    }

    func expiredTrash(olderThan days: Int) throws -> [Meeting] {
        let cutoff = ISO8601DateFormatter().string(from: Date().addingTimeInterval(-Double(days) * 86_400))
        return try pool.read { db in
            try Meeting.filter(Column("deleted_at") != nil && Column("deleted_at") < cutoff).fetchAll(db)
        }
    }

    /// 只改一個欄位（範本、會議語言）。不要用 updateMeeting 整列寫回：畫面上的 Meeting 可能是舊的（例如筆記另外存過），會把別的欄位蓋回去
    func setTemplate(_ id: Int64, templateId: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET template_id = ?, updated_at = ? WHERE id = ?", arguments: [templateId, Clock.now(), id])
        }
    }

    func setLanguage(_ id: Int64, _ language: MeetingLanguage) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET language = ?, updated_at = ? WHERE id = ?", arguments: [language.rawValue, Clock.now(), id])
        }
    }

    func updateInfo(_ id: Int64, title: String, date: String, participants: String) throws {
        try pool.write { db in
            guard var m = try Meeting.fetchOne(db, key: id) else { return }
            if m.title != title { m.titleLocked = true }
            m.title = title
            m.meetingDate = date
            m.participants = participants
            m.updatedAt = Clock.now()
            try m.update(db)
            try Self.index(db, meetingId: id, kind: .title, ref: 0, text: m.displayTitle)
        }
    }
}
