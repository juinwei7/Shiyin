import Foundation

/// 編輯會議（R107、design §81）：打開編輯畫面、套用、還原、30 天後清掉編輯前的錄音
extension AppModel {
    /// 不能編輯的原因（R107.1）；nil 是可以
    func editProblem(_ id: Int64) -> String? {
        guard let meeting = meetings.first(where: { $0.id == id })?.meeting ?? (try? db.meeting(id)) else { return "" }
        if recorder.meetingId == id && recorder.isRecording { return String(localized: "這場會議還在錄音，請先停止錄音再編輯") }
        if meeting.deletedAt != nil { return String(localized: "垃圾桶裡的會議要先還原才能操作") }
        if applyingEdit != nil || (try? db.hasActiveJobs(id)) == true { return String(localized: "正在處理這場會議，完成後才能編輯") }
        return nil
    }

    /// 「編輯會議…」（右鍵、「⋯」、更多）：選到那場、打開編輯畫面
    func requestEditMeeting(_ id: Int64) {
        if let problem = editProblem(id) {
            if !problem.isEmpty { noticeMessage = problem }
            return
        }
        // 錄音只在雲端（R152）：先下載。沒有錄音的編輯會讓雲端留著舊的完整錄音（design §127）
        if let problem = cloudAudioProblem([id]) {
            noticeMessage = problem
            return
        }
        if selection != id { selection = id }
        editingMeeting = id
    }

    /// 合併時可以選的會議（§81.5）：不在垃圾桶、不是這場、不在錄音或處理中；同一天、前後三天的在前面
    func mergeCandidates(for id: Int64) -> (near: [MeetingRow], older: [MeetingRow]) {
        guard let base = meetings.first(where: { $0.id == id })?.meeting,
              let day = DateText.date(base.meetingDate) else { return ([], []) }
        // 有工作在排隊、在跑的會議一次查完（畫面每打一個字都會來算，不能每一場各查一次）
        let busy = Set(((try? db.activeJobs()) ?? []).map(\.meetingId))
        let rows = meetings.filter { row in
            row.id != id && !(recorder.meetingId == row.id && recorder.isRecording) && !busy.contains(row.id)
        }
        func distance(_ row: MeetingRow) -> Double {
            DateText.date(row.meeting.meetingDate).map { abs($0.timeIntervalSince(day)) / 86_400 } ?? .infinity
        }
        let near = rows.filter { distance($0) <= 3 }.sorted { distance($0) < distance($1) }
        let older = rows.filter { distance($0) > 3 }
        return (near, older)
    }

    /// 套用（R107.7）：背景接好錄音（分成兩場時前後各一個檔），一個交易改資料庫，再換檔案、複製參考文件、排重新整理
    func applyMeetingEdit(_ id: Int64, plan: EditPlan, cut: Double?) {
        if let problem = editProblem(id) {
            if !problem.isEmpty { noticeMessage = problem }
            return
        }
        guard let meeting = try? db.meeting(id) else { return }
        // 合併進來的那場錄音只在雲端：先下載，不然那一段會變成安靜（design §127）
        if let problem = cloudAudioProblem(Array(Set(plan.pieces.map(\.meetingId)))) {
            noticeMessage = problem
            return
        }
        var sources: [Int64: URL] = [:]
        var titles: [Int64: String] = [:]
        for meetingId in Set(plan.pieces.map(\.meetingId)) {
            guard let m = meetingId == id ? meeting : try? db.meeting(meetingId) else { continue }
            if m.hasAudio { sources[meetingId] = m.audioURL }
            titles[meetingId] = m.displayTitle
        }
        let splitTitle = String(localized: "\(meeting.displayTitle)（2）")
        let parts = cut.flatMap { plan.split(at: $0) }
        applyingEdit = id
        Task {
            defer { applyingEdit = nil }
            var temps: [URL] = []
            defer { temps.forEach { try? FileManager.default.removeItem(at: $0.deletingLastPathComponent()) } }
            do {
                let head = try await Task.detached(priority: .userInitiated) {
                    try await AudioEdit.compose(parts?.head ?? plan, sources: sources)
                }.value
                let tail = try await Task.detached(priority: .userInitiated) { () async throws -> URL? in
                    guard let parts else { return nil }
                    return try await AudioEdit.compose(parts.tail, sources: sources)
                }.value
                temps = [head, tail].compactMap { $0 }
                guard let outcome = try db.applyEdit(id, plan: plan, cut: parts == nil ? nil : cut, splitTitle: splitTitle,
                                                     audioExtension: head?.pathExtension) else { return }
                removeServerJobs(outcome.serverJobs)
                if selection == id { player.unload() }
                try Self.replaceAudio(db, meeting, with: head, firstEdit: outcome.firstEdit)
                if let tail, let created = outcome.created { try FileManager.default.moveItem(at: tail, to: created.audioURL) }
                for copy in outcome.documentCopies {
                    let from = Paths.documentsDir.appendingPathComponent(copy.from), to = Paths.documentsDir.appendingPathComponent(copy.to)
                    try? FileManager.default.createDirectory(at: to.deletingLastPathComponent(), withIntermediateDirectories: true)
                    try? FileManager.default.copyItem(at: from, to: to)
                }
                let others = titles.filter { $0.key != id }.map(\.value)
                var message: String
                if let created = outcome.created {
                    message = String(localized: "已分成兩場：「\(created.displayTitle)」")
                } else if let other = others.first {
                    message = String(localized: "已合併「\(other)」，那場移到垃圾桶")
                } else {
                    message = String(localized: "已編輯「\(meeting.displayTitle)」")
                }
                if outcome.resummarize.isEmpty {
                } else if AppSettings.summarizerReady {
                    for meetingId in outcome.resummarize { try db.enqueue(meetingId, kind: .summarize) }
                    runner.wake()
                    message += String(localized: "。會議紀錄正在重新整理")
                } else {
                    message += String(localized: "。會議紀錄要重新整理，設定好整理工具後按「重新整理」")
                }
                if !outcome.retranscribe.isEmpty {
                    for meetingId in outcome.retranscribe { try db.enqueue(meetingId, kind: .transcribe) }
                    runner.wake()
                    message += String(localized: "。正在轉錄")
                }
                reload()
                if selection == id { reloadDetail(forceAudio: true) }
                noticeMessage = message
            } catch {
                errorMessage = String(localized: "編輯會議失敗：\(error.localizedDescription)")
                reload()
            }
        }
    }

    /// 換上新的錄音：第一次編輯時原本的錄音搬到 audio/edits/（還原用），之後的編輯舊的直接刪。
    /// audio/edits/ 應該有原本的錄音卻沒有（上次資料庫改了、還沒搬就被關掉）時，現在這份可能就是：不刪，放進去（R107.13）
    static func replaceAudio(_ db: AppDatabase, _ meeting: Meeting, with new: URL?, firstEdit: Bool) throws {
        let fm = FileManager.default
        if meeting.hasAudio {
            let name = "\(meeting.id!).\(meeting.audioURL.pathExtension)"
            let kept = Paths.editsAudioDir.appendingPathComponent(name)
            if try firstEdit || (db.editRecord(meeting.id!)?.audioFile == "edits/" + name && !fm.fileExists(atPath: kept.path)) {
                try fm.createDirectory(at: Paths.editsAudioDir, withIntermediateDirectories: true)
                try? fm.removeItem(at: kept)
                try fm.moveItem(at: meeting.audioURL, to: kept)
            } else {
                try fm.removeItem(at: meeting.audioURL)
            }
        }
        if let new {
            let destination = Paths.audioDir.appendingPathComponent("\(meeting.id!).\(new.pathExtension)")
            try? fm.removeItem(at: destination)
            try fm.moveItem(at: new, to: destination)
        }
    }

    /// 換掉的錄音還留在伺服器上的（轉到一半失敗、取消的）請它刪掉；送不出去不管，過期會自己清
    func removeServerJobs(_ ids: [String]) {
        guard !ids.isEmpty else { return }
        Task { for id in ids { await ServerTranscriber.remove(id) } }
    }

    /// 「還原成編輯前的樣子…」要確認（R107.8）
    func requestRestoreEdit(_ id: Int64) {
        guard (try? db.editRecord(id)) ?? nil != nil else {
            noticeMessage = String(localized: "這場會議沒有編輯過。編輯會議後 30 天內可以從這裡還原。")
            return
        }
        if let problem = editProblem(id) {
            if !problem.isEmpty { noticeMessage = problem }
            return
        }
        confirmRestoreEdit = id
    }

    /// 還原確認彈窗的說明：原本多長、編輯後的修改會不見、分出去的會議移到垃圾桶、合併進來的從垃圾桶拿出來
    func restoreEditMessage(_ id: Int64) -> String {
        guard let record = try? db.editRecord(id),
              let snapshot = try? JSONDecoder().decode(EditSnapshot.self, from: Data(record.snapshot.utf8)) else { return "" }
        var lines = [String(localized: "會議會回到編輯前的樣子（原本 \(TimeFormat.string(Double(snapshot.durationSeconds ?? 0)))），錄音、逐字稿、標記重點、會議紀錄都換回來。"),
                     String(localized: "編輯之後對逐字稿、說話者、筆記的修改會不見。")]
        for other in record.splitIds {
            if let m = try? db.meeting(other), m.deletedAt == nil { lines.append(String(localized: "分出去的「\(m.displayTitle)」會移到垃圾桶。")) }
        }
        for other in record.mergedIds {
            if let m = try? db.meeting(other), m.deletedAt != nil { lines.append(String(localized: "合併進來的「\(m.displayTitle)」會從垃圾桶還原。")) }
        }
        return lines.map { "・" + $0 }.joined(separator: "\n")  // l10n-skip
    }

    func restoreMeetingEdit(_ id: Int64) {
        if let problem = editProblem(id) {
            if !problem.isEmpty { noticeMessage = problem }
            return
        }
        applyingEdit = id
        defer { applyingEdit = nil }
        do {
            // 編輯前的錄音要在，才動現在這份（R107.13）。現在也沒有錄音檔的（自己刪掉的）照樣還原逐字稿
            guard let record = try db.editRecord(id) else { return }
            let hasOriginal = !record.audioFile.isEmpty && FileManager.default.fileExists(atPath: Paths.audioDir.appendingPathComponent(record.audioFile).path)
            if !record.audioFile.isEmpty, !hasOriginal, try db.meeting(id)?.hasAudio == true {
                errorMessage = String(localized: "還原失敗：\(String(localized: "找不到編輯前的錄音"))")
                return
            }
            if selection == id { player.unload() }
            guard let outcome = try db.restoreEdit(id, ownAudio: hasOriginal) else { return }
            removeServerJobs(outcome.serverJobs)
            // 分出去的移到垃圾桶了：它的工作不用做完（同 moveToTrash）
            outcome.trashed.forEach { runner.cancel(meetingId: $0) }
            let fm = FileManager.default
            if !outcome.currentAudio.isEmpty { try? fm.removeItem(at: Paths.audioDir.appendingPathComponent(outcome.currentAudio)) }
            if hasOriginal {
                let destination = Paths.audioDir.appendingPathComponent(outcome.restoredAudio)
                try? fm.removeItem(at: destination)
                try fm.moveItem(at: Paths.audioDir.appendingPathComponent(outcome.editsAudio), to: destination)
            }
            outcome.removedDocuments.forEach(db.removeDocumentFile)
            var message = String(localized: "已還原成編輯前的樣子")
            if !outcome.trashed.isEmpty { message += String(localized: "，分出去的會議移到垃圾桶") }
            if !outcome.untrashed.isEmpty { message += String(localized: "，合併進來的會議已從垃圾桶拿出來") }
            reload()
            if selection == id { reloadDetail(forceAudio: true) }
            noticeMessage = message
        } catch {
            errorMessage = String(localized: "還原失敗：\(error.localizedDescription)")
            reload()
        }
    }

    func purgeExpiredEdits() { Self.purgeExpiredEdits(db) }

    /// 最後一次編輯超過 30 天：刪掉編輯前的錄音和快照（R107.8）；audio/edits/ 裡沒人用的檔（會議永久刪除了）一起刪。
    /// 會議還在的不刪：還原到一半被關掉、沒搬回去的原始錄音，現在的錄音不在就放回去（R107.13）
    static func purgeExpiredEdits(_ db: AppDatabase) {
        let fm = FileManager.default
        for record in (try? db.expiredEdits(olderThan: MeetingEditRecord.keepDays)) ?? [] {
            if !record.audioFile.isEmpty { try? fm.removeItem(at: Paths.audioDir.appendingPathComponent(record.audioFile)) }
            try? db.deleteEditRecord(record.meetingId)
        }
        guard let keep = try? db.editAudioFiles(),
              let files = try? fm.contentsOfDirectory(atPath: Paths.editsAudioDir.path) else { return }
        for name in files where !keep.contains("edits/" + name) {
            let file = Paths.editsAudioDir.appendingPathComponent(name)
            do {
                if let id = Int64(file.deletingPathExtension().lastPathComponent), let meeting = try db.meeting(id) {
                    if meeting.audioFile == name, !meeting.hasAudio { try fm.moveItem(at: file, to: meeting.audioURL) }
                } else {
                    try fm.removeItem(at: file)
                }
            } catch { log.error("purge edits failed: \(error.logSummary, privacy: .public)") }
        }
    }
}
