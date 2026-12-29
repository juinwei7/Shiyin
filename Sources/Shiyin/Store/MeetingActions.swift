import AppKit
import Foundation
import GRDB
import os

/// 會議的操作：開啟、改資訊、垃圾桶、重試、重新轉錄、先轉錄這場（AppModel 照功能分檔，2026-12-01）
extension AppModel {
    // MARK: 會議操作

    func reveal(_ id: Int64) {
        reload()
        showTrash = trash.contains { $0.id == id }
        sidebarMode = .meetings   // 停在詞彙、人物頁時右邊不是會議（§60.2、§103），通知、連結、錄音島帶過來的會議會看不到
        selection = id
        expandToShow(id)
        openMainWindow?()
    }

    /// 會議連結 shiyin://open?meeting=…&t=…（design §44.5）：有時間點時切到逐字稿、從那裡開始，沒有時看紀錄
    func openMeetingLink(_ id: Int64, seconds: Double?, activate: Bool = true) {
        if activate { NSApp.activate() }
        guard (try? db.meeting(id)) != nil else {
            openMainWindow?()
            noticeMessage = String(localized: "找不到這場會議，可能已經刪掉了")
            return
        }
        reveal(id)
        guard let seconds else {
            tab = .summary
            return
        }
        tab = .transcript
        player.seek(to: seconds, play: false)
        if let segment = detail?.segmentId(at: seconds) { flashSegment(segment) }
    }

    /// 編輯會議資訊：沒動過的欄位給 nil，照資料庫現在的
    func updateInfo(title: String?, date: String?, participants: String?) {
        guard let id = selection else { return }
        // 舊的標題用存的 title：還沒有標題時畫面上是檔名，第一次取名不是「換掉一個詞」（R163.3）
        let oldTitle = (try? db.meeting(id))?.title
        let saved = perform(.all) { try db.updateInfo(id, title: title, date: date, participants: participants) }
        let newTitle = title?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        // 標題沒改（只改日期、與會者）時不動已經出現的提示（同 Windows；2026-12-15 發版前的 code review）
        if saved, let oldTitle, !oldTitle.isEmpty, !newTitle.isEmpty, newTitle != oldTitle { offerTermFix(meetingId: id, old: oldTitle, new: newTitle) }   // R163
    }

    /// 改會議語言（design §16.3）：之後的轉錄、整理、匯出都用新的語言，已經有的逐字稿和紀錄不會自動重做
    func setMeetingLanguage(_ language: MeetingLanguage) {
        guard let meeting = detail?.meeting, let id = meeting.id, meeting.meetingLanguage != language else { return }
        if recorder.isRecording && recorder.meetingId == id {
            // 錄音中：即時逐字稿也要換語言（跟自動偵測換語言同一條路，會一起更新資料庫）
            recorder.switchLanguage(to: language, source: .manual)
            noticeMessage = String(localized: "會議語言改成 \(language.name)，即時逐字稿也跟著換了")
            return
        }
        guard perform(.all, { try db.setLanguage(id, language, source: .manual) }) else { return }
        noticeMessage = String(localized: "會議語言改成 \(language.name)，要重新轉錄或整理的話，從「更多 → 重新處理」選")
    }

    /// 錄音中選「大約幾個人」（design §26.2）：錄完轉錄時用
    func setMinSpeakers(_ count: Int?) {
        guard let id = selection else { return }
        perform(.detail([.meeting])) { try db.setMinSpeakers(id, count) }
    }

    func setTemplate(_ templateId: String) {
        guard let id = detail?.meeting.id else { return }
        perform { try db.setTemplate(id, templateId: templateId) }
    }

    /// 「會議 → 移到垃圾桶…」：先記住是哪幾場（多選時是全部，R88），再問要不要刪
    func requestDelete() {
        let ids = multiSelected.isEmpty ? [selection].compactMap { $0 } : multiSelected
        guard !ids.isEmpty else { return }
        // 可以還原的不確認（R160.3、D252）：直接移、提示可以從垃圾桶還原
        moveToTrash(ids)
    }

    /// 照公司規定清掉舊的錄音、會議（R142.2）：錄音中、還有工作的會議不動；正在看的那場錄音被刪時停止播放
    @discardableResult
    func applyDeviceRetention(now: Date = Date()) -> CompanyPolicy.RetentionResult? {
        guard let policy = CompanyPolicy.account?.deviceRetention else { return nil }
        let skip = Set([recorder.isRecording ? recorder.meetingId : nil, editingMeeting, applyingEdit].compactMap { $0 })
        guard let result = try? CompanyPolicy.applyRetention(db: db, policy: policy, skip: skip, now: now) else { return nil }
        guard !result.audioRemoved.isEmpty || !result.trashed.isEmpty else { return result }
        log.info("device retention: \(result.audioRemoved.count) audio removed, \(result.trashed.count) meetings trashed")
        if let current = selection, result.audioRemoved.contains(current) || result.trashed.contains(current) { player.unload() }
        if let current = selection, result.trashed.contains(current) { selection = nil }
        reload()
        return result
    }

    func moveToTrash(_ id: Int64) { moveToTrash([id]) }

    /// 移到垃圾桶（R9.3）；多選時一起移（R88.2），正在錄音的那場跳過
    func moveToTrash(_ ids: [Int64]) {
        let recording = recorder.isRecording ? recorder.meetingId : nil
        if let recording, ids.contains(recording) {
            // 只有這一場：是「不能做的原因」，底部提示就好（R160.1，不跳彈窗）；多選時其他場照樣移，這句要留著讓人注意到
            if ids.count == 1 { noticeMessage = String(localized: "這場會議還在錄音，請先停止錄音再移到垃圾桶") }
            else { errorMessage = String(localized: "還在錄音的那場會議沒有移到垃圾桶，請先停止錄音") }
        }
        // 已經在垃圾桶裡就不再處理，不然 30 天的期限會重新計算
        let targets = ids.filter { $0 != recording && (try? db.meeting($0))?.deletedAt == nil }
        guard !targets.isEmpty else { return }
        let order = meetingGroups.flatMap(\.rows).map(\.id)
        targets.forEach { runner.cancel(meetingId: $0) }
        // 沒寫進去（例如磁碟滿了）：會議還在原處，不停止播放、不換選取、不說已經移走
        guard perform(.all, { for id in targets { try db.setTrashed(id, true) } }) else { return }
        selectedMeetings = []
        // 正在看的那場移走了：停止播放、改選側欄的下一場（R9.3）
        if let current = selection, targets.contains(current) {
            player.unload()
            selection = MeetingNeighbor.after(current, in: order, removing: Set(targets))
        }
        noticeMessage = targets.count == 1 ? String(localized: "已移到垃圾桶，30 天內都可以還原")
                                           : String(localized: "已把 \(targets.count) 場會議移到垃圾桶，30 天內都可以還原")
    }

    func restore(_ id: Int64) { restore([id]) }

    /// 還原（多選時一起，R88）：回到會議列表，選取還原的那幾場
    func restore(_ ids: [Int64]) {
        guard let first = ids.first else { return }
        perform { for id in ids { try db.setTrashed(id, false) } }
        showTrash = false
        selection = first
        if ids.count > 1 { selectedMeetings = Set(ids) }
    }

    func deletePermanently(_ id: Int64) { deletePermanently([id]) }

    /// 永久刪除（垃圾桶裡的「永久刪除」，多選時一起，R88）
    func deletePermanently(_ ids: [Int64]) {
        let meetings = ids.compactMap { try? db.meeting($0) }.filter { !(recorder.isRecording && recorder.meetingId == $0.id) }
        guard !meetings.isEmpty else { return }
        for meeting in meetings {
            runner.cancel(meetingId: meeting.id!)
            if selection == meeting.id { player.unload() }
        }
        perform {
            for meeting in meetings {
                try db.deleteMeeting(meeting.id!)
                if meeting.hasAudio { try? FileManager.default.removeItem(at: meeting.audioURL) }
                TranscriptTranslation.removeCache(meetingId: meeting.id!)
            }
            purgeExpiredEdits()
        }
        selectedMeetings = []
    }

    /// 別台永久刪掉了這場（雲端紀錄，design §117.3）：同永久刪除，但不跳確認、不通知雲端（呼叫的人清掉 cloud_deletes）
    func deleteFromCloudSync(_ id: Int64) {
        guard let meeting = try? db.meeting(id), !(recorder.isRecording && recorder.meetingId == id) else { return }
        runner.cancel(meetingId: id)
        if selection == id { player.unload() }
        perform {
            try db.deleteMeeting(id)
            if meeting.hasAudio { try? FileManager.default.removeItem(at: meeting.audioURL) }
            TranscriptTranslation.removeCache(meetingId: id)
        }
    }

    /// 清空垃圾桶（R88.3）
    func emptyTrash() {
        deletePermanently(trash.map(\.id))
    }

    func purgeExpiredTrash() {
        for meeting in (try? db.expiredTrash(olderThan: 30)) ?? [] {
            try? db.deleteMeeting(meeting.id!)
            if meeting.hasAudio { try? FileManager.default.removeItem(at: meeting.audioURL) }
            TranscriptTranslation.removeCache(meetingId: meeting.id!)
        }
    }

    func cancelJobs() {
        guard let id = selection else { return }
        manualChecks.remove(id)
        runner.cancel(meetingId: id)
    }

    // MARK: 先轉錄這場（design §96.2、R122）

    /// 這場會議排在轉錄隊伍的第幾個（0 是下一個；不算正在轉的那場）；沒有在排隊等轉錄是 nil
    func queuePosition(_ meetingId: Int64) -> Int? { transcribeQueue.firstIndex(of: meetingId) }

    /// 選到的會議裡排隊等轉錄的那幾場；它們已經是隊伍最前面那幾場（按了也不會變）時是空的
    func prioritizeTargets(_ ids: [Int64]) -> [Int64] {
        let wanted = Set(ids)
        let targets = transcribeQueue.filter { wanted.contains($0) }
        return Set(transcribeQueue.prefix(targets.count)) == Set(targets) ? [] : targets
    }

    /// 選單、多選畫面的按鈕上的字（design §96.3）；不能做（沒有排隊的、已經在最前面）是 nil
    func prioritizeTitle(_ ids: [Int64]) -> String? {
        let targets = prioritizeTargets(ids)
        if targets.isEmpty { return nil }
        if ids.count == 1 { return String(localized: "先轉錄這場") }
        return targets.count == ids.count ? String(localized: "先轉錄這 \(targets.count) 場") : String(localized: "先轉錄其中排隊的 \(targets.count) 場")
    }

    /// 選到的會議排隊中的轉錄排到最前面：目前正在轉的不中斷，轉完接著轉這幾場。announce：選單來的才提示（會議頁那一條本身會變）
    func prioritizeTranscription(_ ids: [Int64], announce: Bool) {
        let targets = prioritizeTargets(ids)
        guard !targets.isEmpty else { return }
        do {
            try db.prioritizeTranscription(targets)
        } catch {
            errorMessage = error.localizedDescription
            return
        }
        reload()
        runner.wake()
        guard announce else { return }
        if targets.count == 1, let meeting = meetings.first(where: { $0.id == targets[0] })?.meeting {
            noticeMessage = String(localized: "「\(meeting.displayTitle)」排在下一個轉錄")
        } else {
            noticeMessage = String(localized: "這 \(targets.count) 場排到最前面，接著轉錄")
        }
    }

    func retry() {
        guard let id = selection, let job = detail?.latestJob, job.status == .failed || job.status == .cancelled else { return }
        // 沒有逐字稿可以整理：先轉錄，轉好會自己整理（R174.1）。在檢查整理工具之前，轉錄用不到它
        if detail?.retryTranscribes == true { return retranscribe() }
        // 整理工具還沒準備好時重試也一樣會失敗（R46.2）：說原因
        if job.kind.usesSummarizer, let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        // 要用到錄音的工作、錄音只在雲端（R152）：先下載
        if [.transcribe, .compress, .rediarize].contains(job.kind), let problem = cloudAudioProblem([id]) { noticeMessage = problem; return }
        // 撤回了從網址匯入的同意（R156.3）：先在「從網址匯入」重新同意、預覽，按「匯入」才重新下載這一場
        if job.kind == .download, !AppSettings.mediaImportConsented,
           let payload = try? JSONDecoder().decode(MediaImport.Payload.self, from: Data((job.payload ?? "{}").utf8)) {
            linkImport = LinkImport(text: payload.url, retrying: detail?.meeting)
            return
        }
        guard job.kind == .transcribe else {
            perform { try db.enqueue(id, kind: job.kind, payload: job.kind == .summarize ? SummarizePayload.retrying(job.payload) : job.payload) }
            runner.wake()
            return
        }
        let payload = TranscribePayload.retrying(job.payload, cancelled: job.status == .cancelled,
                                                 languageChosen: detail?.meeting.languageSource == LanguageSource.manual.rawValue)
        confirmRetranscription(id) { [weak self] in
            // 確認開著時可能已經在轉了
            guard let self, detail?.latestJob?.id == job.id else { return }
            perform { try self.db.enqueue(id, kind: .transcribe, payload: payload) }
            runner.wake()
        }
    }

    /// 比拾音雲端方案的單場上限長而轉錄失敗的會議（R136.7）：重新排，這一次在這台電腦轉（同等伺服器時的「改在這台電腦轉錄」，只在記憶體）
    func retryLocally() {
        guard let id = selection, let job = detail?.latestJob, job.kind == .transcribe, job.status == .failed else { return }
        if let problem = cloudAudioProblem([id]) { noticeMessage = problem; return }
        confirmRetranscription(id) { [weak self] in
            guard let self, detail?.latestJob?.id == job.id else { return }
            perform {
                let queued = try self.db.enqueue(id, kind: .transcribe, payload: job.payload)
                if let jobId = queued.id { self.runner.localJobs.insert(jobId) }
            }
            runner.wake()
        }
    }

    /// 重新轉錄、重新整理、檢查聽錯的字、復原上一版之前再擋一次：工具列和選單的停用狀態可能沒有更新，
    /// 不擋的話會在處理中重複排工作（多花整理工具的額度），或替垃圾桶裡的會議跑。
    /// editingNotes：只改會議紀錄的（復原上一版、改用某一版），跟「編輯」一樣看 notesLocked
    func readyForAction(_ id: Int64, editingNotes: Bool = false) -> Bool {
        if detail?.meeting.deletedAt != nil {
            noticeMessage = String(localized: "垃圾桶裡的會議要先還原才能操作")
            return false
        }
        if recorder.isRecording && recorder.meetingId == id {
            noticeMessage = String(localized: "這場會議還在錄音")
            return false
        }
        // 正在套用編輯會議（接錄音要幾秒到幾十秒）也算：這時重新轉錄會用舊的錄音跑完，把編輯後的逐字稿蓋回去
        if (editingNotes ? notesLocked : detailStatus?.isActive == true) || applyingEdit == id {
            noticeMessage = String(localized: "這場會議還在處理中，完成後再試一次")
            return false
        }
        return true
    }

    /// 只有草稿、還沒有正式逐字稿（轉錄失敗、取消）：整理工具讀的是正式逐字稿，排了只會失敗、把「轉錄失敗」和「重試」蓋掉，
    /// 有筆記時還會只拿筆記整理、換掉草稿（design §21.3）。回傳 true 是已經說明原因、不要排
    func needsTranscriptFirst() -> Bool {
        guard let detail, detail.meeting.notesDraft != 0, detail.segments.isEmpty else { return false }
        noticeMessage = String(localized: "還沒有逐字稿，請先完成轉錄")
        return true
    }

    /// 沒有逐字稿的分頁要不要放「開始轉錄」（R174.2）；正在套用編輯、還在匯入時不放（錄音還沒換好、還沒複製完）
    var offersTranscription: Bool {
        guard let detail, let status = detailStatus, applyingEdit != detail.meeting.id, !stillImporting(detail) else { return false }
        return detail.offersTranscription(status)
    }

    /// 匯入先建會議、複製完錄音才排轉錄：這中間按轉錄會讀到一半的檔案，複製完又排一次。
    /// 同步來的、匯入的 .shiyin 也沒有工作，有逐字稿、不是匯入的錄音檔就不擋
    private func stillImporting(_ detail: MeetingDetail) -> Bool {
        importingCount > 0 && detail.latestJob == nil && detail.meeting.source == "import" && detail.segments.isEmpty
    }

    func retranscribe() {
        guard let id = selection, readyForAction(id) else { return }
        guard detail?.meeting.hasAudio == true, !audioOutdated(id) else {
            noticeMessage = cloudAudioProblem([id]) ?? String(localized: "這場會議沒有錄音，沒辦法重新轉錄")
            return
        }
        if let detail, stillImporting(detail) { noticeMessage = String(localized: "這場會議還在處理中，完成後再試一次"); return }
        perform { try db.enqueue(id, kind: .transcribe) }
        runner.wake()
    }

    /// 「重新轉錄…」（選單、升級的提示列）：會整份換掉逐字稿、沒有復原，先確認（R160.4）；還沒有正式逐字稿時直接轉
    func requestRetranscribe() {
        guard let id = selection, readyForAction(id) else { return }
        guard detail?.meeting.hasAudio == true, !audioOutdated(id) else { return retranscribe() }
        confirmRetranscription(id) { [weak self] in self?.retranscribe() }
    }

    /// 已經有正式逐字稿的會整份換掉：先確認。「重新轉錄…」之外，重新轉錄沒成功、合併進還沒轉錄的會議之後按「重試」也是
    private func confirmRetranscription(_ id: Int64, then action: @escaping () -> Void) {
        guard detail?.segments.contains(where: { $0.kind == "final" }) == true else { return action() }
        AppDialog.present(ConfirmRequest(
            id: "retranscribe", title: String(localized: "重新轉錄這場會議？"),
            message: String(localized: "逐字稿會整份換成新的，改過的文字、接受過的校正、拆開或合併過的句子都不會留下，也不能復原。說話者的名字會留著。"),
            confirmTitle: String(localized: "重新轉錄")) { [weak self] in
                // 確認開著時可能換了會議
                guard self?.selection == id else { return }
                action()
            }, in: AppDialog.mainWindow)
    }

    /// 整場確認語言換了語言的提示（design §138.3、R166.3）按「改回」：用原本的語言重新轉錄，之後不再偵測（算使用者選的）
    func revertDetectedLanguage() {
        guard let meeting = detail?.meeting, let id = meeting.id, let from = meeting.detectedFrom.flatMap(MeetingLanguage.init(rawValue:)),
              readyForAction(id) else { return }
        // 沒有錄音就重新轉錄不了：語言、提示都不動（不然語言改了、逐字稿還是偵測到的語言）
        guard meeting.hasAudio, !audioOutdated(id) else {
            noticeMessage = cloudAudioProblem([id]) ?? String(localized: "這場會議沒有錄音，沒辦法重新轉錄")
            return
        }
        guard perform(.all, { try db.setLanguage(id, from, source: .manual) }) else { return }
        retranscribe()
    }

    /// 收掉那條提示：語言照偵測到的
    func dismissDetectedLanguage() {
        guard let id = detail?.meeting.id else { return }
        perform(.detail([.meeting])) { try db.clearDetectedFrom(id) }
    }

    /// 「更多 → 重新辨識說話者…」（design §23.4）：按下時檢查能不能做（R22.4），可以才打開選人數的視窗
    func requestRediarize() {
        guard let id = selection, readyForAction(id) else { return }
        if let problem = rediarizeProblem(id) {
            noticeMessage = problem
            return
        }
        rediarizeMeetingId = id
        showRediarizeSheet = true
    }

    private func rediarizeProblem(_ id: Int64) -> String? {
        guard let detail, detail.meeting.id == id else { return nil }
        if !detail.meeting.hasAudio || audioOutdated(id) { return cloudAudioProblem([id]) ?? String(localized: "這場會議沒有錄音，沒辦法重新辨識說話者") }
        if !detail.segments.contains(where: { $0.kind == "final" }) { return String(localized: "還沒有正式逐字稿，轉錄完成後再試一次") }
        if detail.segments.contains(where: { $0.channel != nil }) { return String(localized: "這場會議是分聲道轉錄的，請用「重新轉錄」") }
        if (try? db.hasActiveJob(id, kind: .rediarize)) == true { return String(localized: "已經在重新辨識說話者了") }
        return nil
    }

    /// 選人數的視窗按「開始」（DEBUG 的 rediarize 也用這個）：記住人數（R22.3），排重新辨識的工作
    func rediarize(meetingId: Int64, minSpeakers: Int?) {
        if helperResult?.meetingId == meetingId { helperResult = nil }
        perform { try db.setMinSpeakers(meetingId, minSpeakers); try db.enqueue(meetingId, kind: .rediarize) }
        runner.wake()
    }
}
