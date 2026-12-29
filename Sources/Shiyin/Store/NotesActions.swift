import AppKit
import Foundation
import GRDB
import os

/// 會議紀錄的操作：重新整理、精簡版、版本紀錄、編輯、待確認（AppModel 照功能分檔，2026-12-01）
extension AppModel {
    /// meetingId：沒指定是選取的那場
    func resummarize(_ meetingId: Int64? = nil) {
        guard let id = meetingId ?? selection else { return }
        // 指定的不是正在看的那場（用拾音雲端整理時登入到一半換了會議，R148.3）：畫面上的狀態不是它的，設定好了就直接排
        if id != selection {
            guard AppSettings.provider != .none, AppSettings.summarizerProblem == nil else { return }
            perform { try db.enqueue(id, kind: .summarize) }
            runner.wake()
            return
        }
        guard readyForAction(id), !needsTranscriptFirst() else { return }
        if let detail, detail.segments.isEmpty && detail.meeting.userNotes.isEmpty {
            noticeMessage = String(localized: "還沒有逐字稿或筆記可以整理")
            return
        }
        guard AppSettings.provider != .none else {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API")
            return
        }
        // 沒登入、沒有 key…：不排，說原因（R45.4、design §34.2）
        if let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        documentsChanged.remove(id)
        screensChanged.remove(id)
        perform { try db.enqueue(id, kind: .summarize) }
        runner.wake()
    }

    /// 會議頁「用拾音雲端整理」確認、登入之後（R148.3、design §125.1）：整理工具改成拾音雲端，整理按下去的那場。
    /// 之前其他沒整理的會議不自動整理（同 R45.4）。登入有效、雲端提供整理才改；改不了回傳 false
    @discardableResult
    func useCloudSummarizer(for meetingId: Int64) -> Bool {
        let server = EnterpriseServer.shared
        guard server.kind == .cloud, server.status == .signedIn, server.account?.llm == true else { return false }
        AppSettings.rememberLocalProvider()
        UserDefaults.standard.set(LLMProvider.enterprise.rawValue, forKey: AppSettings.providerKey)
        runner.wake()
        refreshEnvironment()
        NotificationCenter.default.post(name: .summarizerStateChanged, object: nil)
        resummarize(meetingId)
        return true
    }

    /// 逐字稿「精簡」的「產生精簡版」（R96、design §70）：在輔助線跑，不發通知
    func generateCleanTranscript() {
        guard let id = selection, readyForAction(id) else { return }
        guard AppSettings.provider != .none else {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API")
            return
        }
        if let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        if (try? db.hasActiveJob(id, kind: .clean)) == true { return }
        perform { try db.enqueue(id, kind: .clean) }
        runner.wake()
    }

    /// 正在產生這場會議的精簡版：進度（0～1，還沒開始是 nil）
    func cleaningProgress(_ meetingId: Int64) -> Double?? {
        if let running = runner.running[.assist], running.job.kind == .clean, running.job.meetingId == meetingId { return .some(running.progress) }
        if (try? db.hasActiveJob(meetingId, kind: .clean)) == true { return .some(nil) }
        return nil
    }

    /// 「人物」的「產生每個人的重點」（R92、design §66）：只補上這一段，摘要、決議、待辦這些段落不動
    func generatePeopleNotes() {
        guard let id = selection, readyForAction(id), !needsTranscriptFirst() else { return }
        guard AppSettings.provider != .none else {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API")
            return
        }
        if let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        let payload = String(decoding: (try? JSONEncoder().encode(SummarizePayload(people: true))) ?? Data(), as: UTF8.self)
        perform { try db.enqueue(id, kind: .summarize, payload: payload) }
        runner.wake()
    }

    /// 「再找不確定的地方」（R114、design §88）：整理工具再找一次要確認的地方，只加待確認，其他段落不動
    func findMoreReview() {
        guard let id = selection, readyForAction(id), !needsTranscriptFirst() else { return }
        guard detail?.notes != nil else {
            noticeMessage = String(localized: "還沒有會議紀錄，整理完才能再找不確定的地方")
            return
        }
        guard AppSettings.provider != .none else {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API")
            return
        }
        if let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        reviewFinished.remove(id)
        let payload = String(decoding: (try? JSONEncoder().encode(SummarizePayload(review: true))) ?? Data(), as: UTF8.self)
        perform { try db.enqueue(id, kind: .summarize, payload: payload) }
        runner.wake()
    }

    // MARK: 版本紀錄（R115、design §89）

    /// 「版本紀錄」選單：目前的在最上面，再來由新到舊；正在看的那一版打勾
    func notesVersionMenu() -> [MenuEntry] {
        guard let id = selection else { return [] }
        return ((try? db.notesHistory(id)) ?? []).map { entry in
            let shown = viewingNotes.map { $0.versionId == entry.versionId } ?? entry.isCurrent
            let label = entry.isCurrent ? String(localized: "\(notesVersionLabel(entry))（目前）") : notesVersionLabel(entry)
            return MenuEntry.action(label, icon: shown ? "checkmark" : nil, shortcut: notesVersionTime(entry)) { [weak self] in
                self?.viewingNotes = entry.isCurrent ? nil : entry
            }
        }
    }

    /// 一版的說明：用的範本（知道的話）・怎麼來的（最舊的一版寫「第一版」）。
    /// 怎麼來的是存檔當時的文字（資料庫裡的原因）：簡體介面轉成簡體（design §48.2）
    func notesVersionLabel(_ entry: NotesHistoryEntry) -> String {
        let template = entry.templateId.map { id in templates.first { $0.id == id }?.displayName ?? String(localized: "已刪除的範本") }
        let origin = entry.origin.map { MeetingLanguage.simplifiedInterface ? ChineseScript.toSimplifiedUI($0) : $0 } ?? String(localized: "第一版")
        return [template, origin].compactMap { $0 }.joined(separator: "・")
    }

    /// 一版是什麼時候的：「11月24日 下午3:30」這類（系統的格式），最舊的一版不知道
    func notesVersionTime(_ entry: NotesHistoryEntry) -> String? {
        entry.time.flatMap { try? Date($0, strategy: .iso8601) }?.formatted(.dateTime.month().day().hour().minute())
    }

    /// 「改用這一版」（R115.3）：那一版變成目前的紀錄，原本的留成一版
    func useViewedNotesVersion() {
        guard let id = selection, let versionId = viewingNotes?.versionId, readyForAction(id, editingNotes: true) else { return }
        viewingNotes = nil
        perform {
            if try db.useNotesVersion(id, versionId: versionId) { noticeMessage = String(localized: "已改用這一版，原本的版本留在版本紀錄裡") }
        }
    }

    func undoNotes() {
        guard let id = selection, readyForAction(id, editingNotes: true) else { return }
        perform {
            if try !db.undoNotes(id) { noticeMessage = String(localized: "沒有上一版可以復原") }
        }
    }

    /// 手動編輯會議紀錄（R6.6）
    /// 編輯器按「完成」或關掉時存檔。編輯期間會議紀錄被別的工作改過的話提醒一下：舊的那一版還在版本紀錄裡。
    /// 回傳 false 是存不進去（空間滿了）
    @discardableResult
    func finishNotesEdit(_ draft: MeetingNotes, base: MeetingNotes?, meetingId: Int64, automatically: Bool = false) -> Bool {
        guard draft != base else { return true }
        let current = try? db.meeting(meetingId)?.decodedNotes
        guard saveEditedNotes(draft, meetingId: meetingId) else { return false }
        if let base, let current, current != base {
            noticeMessage = String(localized: "編輯期間會議紀錄有更新，已用你改的版本存檔；按「編輯」旁的「復原上一版」可以找回更新的內容")
        } else if automatically {
            noticeMessage = String(localized: "已儲存剛才編輯的會議紀錄")
        }
        return true
    }

    /// meetingId 要明確給：編輯器關掉時（切到別場會議、錄音停止後自動跳到那場），selection 可能已經是別場。回傳 false 是存不進去
    @discardableResult
    func saveEditedNotes(_ notes: MeetingNotes, meetingId: Int64) -> Bool {
        guard let current = try? db.meeting(meetingId)?.decodedNotes, notes != current else { return true }
        return perform { try db.saveNotes(meetingId, notes: notes, by: nil, reason: String(localized: "手動編輯")) }
    }

    /// 回傳是否送出成功；失敗時畫面上的回答要留著
    @discardableResult
    func submitReview(answers: [Int: String], dismissed: Set<Int>) -> Bool {
        guard let id = selection, let detail, let notes = detail.notes else { return false }
        // 前一批回答還在依回答修正（design §31.2、GitHub #41）：照樣送，排在後面接著改（每一批是一個工作，開始時讀當下的紀錄）。
        // 原本擋下來只跳一個提示、回答留在原處，看起來送了、AI 卻沒處理。轉錄、整理這些會整份換掉紀錄的工作照舊擋：
        // 還有修正以外的工作在排、在跑時走 readyForAction
        let revising = detail.isRevising && detail.meeting.deletedAt == nil && applyingEdit != id
            && (try? db.hasActiveJobs(id, except: .revise)) == false
        guard revising || readyForAction(id) else { return false }
        let language = detail.meeting.meetingLanguage
        // 回答分三類（design §31.3）：確認（是非題回答「是」、沒填答案）和略過直接從紀錄移除，不送整理工具（R41.4、D103）；
        // 只有要改內容的回答（打字的、「不是」）才送整理工具依回答修正
        var confirmed: Set<Int> = []
        var dismissed = dismissed
        var rejected = 0
        var modified: [(Int, ReviewAnswer)] = []
        for (index, text) in answers {
            let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty, !dismissed.contains(index), notes.reviewItems.indices.contains(index) else { continue }
            let item = notes.reviewItems[index]
            if let choice = YesNoAnswer(trimmed, language: language), choice.isYes == true {
                confirmed.insert(index)
            } else if let choice = YesNoAnswer(trimmed, language: language), choice.isYes == false, choice.correction.isEmpty {
                dismissed.insert(index)   // 「不是」沒填答案：有問題但不知道對的是什麼，跟略過一樣（R41.4）
                rejected += 1
            } else {
                modified.append((index, ReviewAnswer(time: item.time, question: item.question, answer: trimmed)))
            }
        }
        let answered = modified.sorted { $0.0 < $1.0 }.map(\.1)
        if !answered.isEmpty && needsTranscriptFirst() { return false }
        if !answered.isEmpty && AppSettings.provider == .none {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，沒辦法依回答修正。請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，沒辦法依回答修正。請先到設定改成 Claude、Codex 或 API")
            return false
        }
        if !answered.isEmpty, let problem = AppSettings.summarizerProblem {
            errorMessage = problem.message
            return false
        }
        // 寫不進資料庫時（perform 已經顯示錯誤）不提示「已確認」、不清掉畫面上的回答
        guard perform(.all, {
            if !confirmed.isEmpty || !dismissed.isEmpty { try db.resolveReviewItems(id, confirmed: confirmed, dismissed: dismissed) }
            if !answered.isEmpty {
                let payload = String(decoding: try JSONEncoder().encode(RevisePayload(answers: answered)), as: UTF8.self)
                try db.enqueue(id, kind: .revise, payload: payload)
            }
        }) else { return false }
        runner.wake()
        if revising && !answered.isEmpty { noticeMessage = String(localized: "前面的回答還在修正，這次的回答排在後面接著改") }
        let skipped = dismissed.filter { notes.reviewItems.indices.contains($0) }.count
        // 只有確認、略過（不用整理工具）：說清楚做了什麼，不然只看到「都處理完了」會以為 AI 沒處理（GitHub #52）
        if answered.isEmpty, let notice = Self.resolvedNotice(confirmed: confirmed.count, skipped: skipped, rejected: rejected) { noticeMessage = notice }
        // 題目都處理完時紀錄頂部可以接著再找（R114.5）；還有題目、校稿還沒好時畫面不顯示
        reviewFinished.insert(id)
        // 匿名統計（R41.7）：只記題數
        UsageStats.shared.reviewed(answered: answered.count, confirmed: confirmed.count, skipped: skipped)
        return true
    }

    /// 送出的題目都是確認、略過時的提示（同 Windows 的 ResolvedNotice）。skipped 含 rejected（「不是」沒填正確答案）：
    /// 有 rejected 時不能說「不用修改」（使用者剛說了不對），照實說沒有修改、為什麼
    nonisolated static func resolvedNotice(confirmed: Int, skipped: Int, rejected: Int = 0) -> String? {
        if rejected > 0 {
            return String(localized: "已處理 \(confirmed + skipped) 題；回答「不是」的 \(rejected) 題沒有填正確答案，會議紀錄沒有修改")
        }
        switch (confirmed, skipped) {
        case (0, 0): return nil
        case (let c, 0): return String(localized: "已確認 \(c) 題，會議紀錄不用修改")
        case (0, let d): return String(localized: "已略過 \(d) 題，會議紀錄不用修改")
        case (let c, let d): return String(localized: "已確認 \(c) 題、略過 \(d) 題，會議紀錄不用修改")
        }
    }
}
