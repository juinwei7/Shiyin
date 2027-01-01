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
            let latest = try Job.fetchAll(db, sql: "SELECT * FROM jobs WHERE id IN (SELECT MAX(id) FROM jobs WHERE \(Self.statusJobs) GROUP BY meeting_id)")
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
            let speakerQuestions = try Int.fetchOne(db, sql: """
                SELECT COUNT(*) FROM speakers WHERE meeting_id = ? AND name_source = 'default' AND suggested_name IS NOT NULL
                """, arguments: [id]) ?? 0
            return MeetingRow(meeting: meeting, latestJob: try Self.latestJob(db, id),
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
        try pool.read { db in try Self.latestJob(db, meetingId) }
    }

    static func latestJob(_ db: Database, _ meetingId: Int64) throws -> Job? {
        try Job.fetchOne(db, sql: "SELECT * FROM jobs WHERE meeting_id = ? AND \(statusJobs) ORDER BY id DESC LIMIT 1", arguments: [meetingId])
    }

    /// 會議的狀態看最後一個這種工作。背景的輔助工作（壓縮、逐字稿校正、猜說話者、重新辨識說話者）不算（design §21.2、§23.3）；
    /// 轉錄還沒成功時草稿紀錄也不算：它排在轉錄後面，算進來的話轉錄還在排隊、失敗、取消都會被它蓋住，看起來像做完了（§21.3）
    private static let statusJobs: String = {
        let auxiliary = JobKind.allCases.filter(\.isAuxiliary).map { "'\($0.rawValue)'" }.joined(separator: ", ")
        return #"""
            kind NOT IN (\#(auxiliary)) AND NOT (kind = 'summarize' AND IFNULL(payload, '') LIKE '%"draft":true%' AND IFNULL((SELECT t.status FROM jobs t
                WHERE t.meeting_id = jobs.meeting_id AND t.kind = 'transcribe' ORDER BY t.id DESC LIMIT 1), 'done') <> 'done')
            """#
    }()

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

    /// 還沒錄完的會議（不在垃圾桶裡的）：啟動時看錄音檔是不是已經搬到 audio/、只差寫進資料庫（design §20.6）
    func unfinishedRecordings() throws -> [Int64] {
        try pool.read { db in
            try Int64.fetchAll(db, sql: "SELECT id FROM meetings WHERE \(Meeting.unfinishedRecordingSQL) AND deleted_at IS NULL")
        }
    }

    /// 錄音中途當掉、什麼都沒留下的會議（design §20.6）：這些會在啟動時永久刪除，所以每一樣內容都要確認是空的
    /// （沒錄完、沒有逐字稿、紀錄、筆記、標記、文件和畫面，雲端也沒有這一場）
    func emptyRecordingMeetings() throws -> [Int64] {
        try pool.read { db in
            try Int64.fetchAll(db, sql: """
                SELECT id FROM meetings WHERE \(Meeting.unfinishedRecordingSQL) AND deleted_at IS NULL
                    AND COALESCE(notes, '') = '' AND user_notes = ''
                    AND NOT EXISTS (SELECT 1 FROM segments WHERE meeting_id = meetings.id)
                    AND NOT EXISTS (SELECT 1 FROM bookmarks WHERE meeting_id = meetings.id)
                    AND NOT EXISTS (SELECT 1 FROM documents WHERE meeting_id = meetings.id)
                    AND NOT EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = meetings.id AND cloud_id IS NOT NULL)
                """)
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

        let from = cut - EditPlan.cutTolerance
        let moved = try Segment.filter(Column("meeting_id") == id && Column("start") >= from).order(Column("seq")).fetchAll(db).compactMap(\.id)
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
                       arguments: [newId, cut, id, from])
        // 會議中的畫面（design §83.7）：切點之後的搬到新的一場（檔案在 documents/<id>/，id 不變不用搬）
        try db.execute(sql: "UPDATE documents SET meeting_id = ?, at = MAX(0, at - ?) WHERE meeting_id = ? AND at IS NOT NULL AND at >= ?",
                       arguments: [newId, cut, id, from])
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

    /// 這場會議有沒有排隊中或執行中的工作（任何種類，含壓縮、校正這些輔助工作）；except 的那一種不算
    func hasActiveJobs(_ meetingId: Int64, except kind: JobKind? = nil) throws -> Bool {
        try pool.read { db in
            try Job.filter(Column("meeting_id") == meetingId
                           && [JobStatus.queued.rawValue, JobStatus.running.rawValue].contains(Column("status"))
                           && Column("kind") != kind?.rawValue).fetchCount(db) > 0
        }
    }

    /// 移到垃圾桶或還原（R9.3）
    func setTrashed(_ id: Int64, _ trashed: Bool) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET deleted_at = ? WHERE id = ?", arguments: [trashed ? Clock.now() : nil, id])
        }
    }

    /// 這場錄音使用者沒有動過（R184.4、design §153.4）：沒有筆記、重點、文件和截圖、提問，標題、與會者沒填，
    /// 資料夾、範本（template 是開始時給的）、會議語言、人數沒換過
    func isUntouchedRecording(_ id: Int64, template: String) throws -> Bool {
        try pool.read { db in
            try Bool.fetchOne(db, sql: """
                SELECT TRIM(user_notes) = '' AND title = '' AND participants = '' AND folder_decided = 0
                   AND template_id = ? AND language_source <> 'manual' AND min_speakers IS NULL
                   AND NOT EXISTS (SELECT 1 FROM bookmarks WHERE meeting_id = meetings.id)
                   AND NOT EXISTS (SELECT 1 FROM documents WHERE meeting_id = meetings.id)
                   AND NOT EXISTS (SELECT 1 FROM questions WHERE meeting_id = meetings.id)
                FROM meetings WHERE id = ?
                """, arguments: [template, id]) ?? false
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

    /// 改會議語言，記下是誰定的（design §138.3）；detectedFrom 是整場確認語言換掉之前的語言（會議頁的「改回」），其他情況清掉
    func setLanguage(_ id: Int64, _ language: MeetingLanguage, source: LanguageSource, detectedFrom: MeetingLanguage? = nil) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET language = ?, language_source = ?, detected_from = ?, updated_at = ? WHERE id = ?",
                           arguments: [language.rawValue, source.rawValue, detectedFrom?.rawValue, Clock.now(), id])
        }
    }

    /// 收掉「這場聽起來是…」的提示（design §138.3）
    func clearDetectedFrom(_ id: Int64) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET detected_from = NULL WHERE id = ?", arguments: [id])
        }
    }

    /// 從網址匯入的來源（R156.8）：重新下載時網址改了
    func setSourceUrl(_ id: Int64, _ url: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET source_url = ?, updated_at = ? WHERE id = ? AND source_url != ?", arguments: [url, Clock.now(), id, url])
        }
    }

    /// 改標題、日期、與會者；nil 是照舊。改過的標題鎖住，整理時不換；清空的交給整理時取名
    func updateInfo(_ id: Int64, title: String? = nil, date: String? = nil, participants: String? = nil) throws {
        try pool.write { db in
            guard var m = try Meeting.fetchOne(db, key: id) else { return }
            if let title, m.title != title {
                m.title = title
                m.titleLocked = !title.isEmpty
            }
            m.meetingDate = date ?? m.meetingDate
            m.participants = participants ?? m.participants
            m.updatedAt = Clock.now()
            try m.update(db)
            try Self.index(db, meetingId: id, kind: .title, ref: 0, text: m.displayTitle)
        }
    }
}
