import AppKit
import Foundation
import GRDB
import os

/// 說話者的操作：修正、改名、聲紋認錯、AI 猜的名字（design §24、§21.5；AppModel 照功能分檔，2026-12-01）
extension AppModel {
    // MARK: 說話者的修正（design §24、R23）

    /// 轉錄或重新辨識說話者時不能改：完成時會整份寫回段落的說話者
    private func speakerEditProblem(_ id: Int64, transcript: Bool = false) -> String? {
        if detail?.meeting.deletedAt != nil { return String(localized: "垃圾桶裡的會議要先還原才能操作") }
        if detailStatus?.isActive == true || (try? db.hasActiveJob(id, kind: .rediarize)) == true {
            return transcript ? String(localized: "正在處理這場會議，完成後才能修改逐字稿") : String(localized: "正在處理這場會議，完成後才能改說話者")
        }
        return nil
    }

    /// 從某一句分成兩場（R90、design §64）：走編輯會議的套用（整場保留、在這句切開），所以一樣能還原（D180）
    func splitMeeting(at segmentId: Int64) {
        guard let id = selection, let detail, let segment = detail.segments.first(where: { $0.id == segmentId }) else { return }
        let cut = (segment.start * 100).rounded() / 100
        guard cut > 0 else { return }
        let end = max(Double(detail.meeting.durationSeconds ?? 0), player.duration,
                      detail.segments.map(\.end).max() ?? 0, ((try? db.segments(id, kind: "live")) ?? []).map(\.end).max() ?? 0)
        applyMeetingEdit(id, plan: EditPlan(pieces: [.init(meetingId: id, start: 0, end: end)]), cut: cut)
    }

    /// 「刪除這句」（R89、design §63）：不用確認，跟說話者的調整共用「復原」
    @discardableResult
    func deleteSegment(_ segmentId: Int64) -> Bool {
        guard let id = selection, let segment = detail?.segments.first(where: { $0.id == segmentId }) else { return false }
        if let problem = speakerEditProblem(id, transcript: true) {
            noticeMessage = problem
            return false
        }
        let preview = segment.text.count > 12 ? String(segment.text.prefix(12)) + "…" : segment.text
        var deleted = false
        perform(.detail([.speakers, .segments, .corrections])) {
            deleted = try db.deleteSegment(id, id: segmentId, label: String(localized: "刪除一句「\(preview)」"))
            // 刪光了：「復原」就在畫面上，沒有句子可以按右鍵
            if deleted, detail?.segments.count != 1 { noticeMessage = String(localized: "已刪除這句。要復原的話，在逐字稿按右鍵選「復原」。") }
        }
        return deleted
    }

    /// 刪除選起來的句子（R182、design §151）：不用確認，跟說話者的調整共用「復原」。回傳有沒有刪（不能改的時候選取留著）
    @discardableResult
    func deleteSegments(_ ids: [Int64]) -> Bool {
        guard ids.count != 1 else { return deleteSegment(ids[0]) }
        guard let id = selection, detail?.meeting.id == id, !ids.isEmpty else { return false }
        if let problem = speakerEditProblem(id, transcript: true) {
            noticeMessage = problem
            return false
        }
        var deleted = 0
        perform(.detail([.speakers, .segments, .corrections])) {
            deleted = try db.deleteSegments(id, ids: ids, label: String(localized: "刪除 \(ids.count) 句"))
            if deleted > 0, detail?.segments.count != deleted { noticeMessage = String(localized: "已刪除 \(deleted) 句。要復原的話，在逐字稿按右鍵選「復原」。") }
        }
        return deleted > 0
    }

    /// 「刪除「X」說的所有句子…」（R171、design §144）：一次拿掉幾十句、復原只有一格，先確認、寫出句數（D279）
    func requestDeleteSpeakerSegments(_ idx: Int) {
        // 名字、句數從 detail 拿：detail 還是上一場（按著滑鼠時延後重新載入）就不做
        guard let id = selection, let detail, detail.meeting.id == id, let name = detail.speakers[idx] else { return }
        if let problem = speakerEditProblem(id, transcript: true) {
            noticeMessage = problem
            return
        }
        let count = detail.lineCount(of: idx)
        guard count > 0 else { return }
        AppDialog.present(ConfirmRequest(
            id: "deleteSpeakerSegments", title: String(localized: "刪除「\(name)」說的 \(count) 句？"),
            message: String(localized: "會從逐字稿、搜尋和匯出拿掉，錄音不會改。\n可以從逐字稿的右鍵選「復原」拿回來。"),
            confirmTitle: String(localized: "刪除")) { [weak self] in
                // 確認開著時可能換了會議、說話者被合併或重新編號（同步、本地 MCP）：不是確認的那一位就不刪
                guard let self, selection == id else { return }
                deleteSpeakerSegments(idx, expecting: name)
            }, in: AppDialog.mainWindow)
    }

    /// 確認後真的刪（DEBUG 的 deletespeaker … confirm 也走這裡）：句數照目前載入的逐字稿，跟確認、復原的說明一致。
    /// expecting：確認時的名字，這個編號現在不是那一位就不刪
    func deleteSpeakerSegments(_ idx: Int, expecting: String? = nil) {
        guard let id = selection, let detail, detail.meeting.id == id, let name = detail.speakers[idx],
              expecting == nil || expecting == name else { return }
        if let problem = speakerEditProblem(id, transcript: true) {
            noticeMessage = problem
            return
        }
        let count = detail.lineCount(of: idx)
        guard count > 0 else { return }
        perform(.detail([.speakers, .segments, .corrections])) {
            if try db.deleteSpeakerSegments(id, speaker: idx, label: String(localized: "刪除「\(name)」的 \(count) 句")) > 0 {
                noticeMessage = String(localized: "已刪除「\(name)」的 \(count) 句。會議紀錄沒有改，要的話按「重新整理」。")
            }
        }
    }

    /// 「合併到…」（R23.1）：from 說的話全部算 into 的；會議紀錄裡的名字跟著換
    func mergeSpeaker(_ from: Int, into: Int) {
        guard let id = selection else { return }
        if let problem = speakerEditProblem(id) {
            noticeMessage = problem
            return
        }
        guard let fromName = detail?.speakerName(from), let intoName = detail?.speakerName(into) else { return }
        let source = detail?.speakerSources[into]
        let learn = detail?.speakerVoice[into]?.learn ?? true   // 「不要用這段聲音認他」照舊（design §21.4）
        perform(.detail([.speakers, .segments, .meeting])) {
            guard try db.mergeSpeakers(id, from: from, into: into,
                                       label: String(localized: "把「\(fromName)」合併到「\(intoName)」")) != nil else { return }
            // 使用者取的名字：用合併後的聲紋重新學（自動帶入的名字不學，design §21.4）
            if AppSettings.voiceprints, source == "manual" || source == "suggestion" {
                try db.learnVoiceprint(id, idx: into, name: intoName, source: source ?? "manual", learn: learn)
            }
            noticeMessage = String(localized: "已把「\(fromName)」合併到「\(intoName)」。要復原的話，點說話者的名字選「復原」。")
        }
    }

    /// 「這句是誰說的」（R23.2）：to 是 nil 時新增一位說話者。回傳有沒有改（不能改的時候選取留著，R182）
    @discardableResult
    func reassignSegments(_ ids: [Int64], to idx: Int?) -> Bool {
        guard let id = selection, !ids.isEmpty else { return false }
        if let problem = speakerEditProblem(id) {
            noticeMessage = problem
            return false
        }
        let target = idx.flatMap { detail?.speakerName($0) } ?? String(localized: "新的說話者")
        let label = ids.count == 1 ? String(localized: "把一句改成「\(target)」說的")
                                   : String(localized: "把 \(ids.count) 句改成「\(target)」說的")
        var done = false
        perform(.detail([.speakers, .segments])) {
            try db.reassignSegments(id, ids: ids, to: idx, label: label)
            done = true
        }
        return done
    }

    /// 「拆成兩句…」（R70、design §46）：at 是 UTF-16 的位置，to 是後半句的說話者（nil 是新的說話者）
    /// headTo：前半句換成誰說的（R70.9、GitHub #65）；不給照舊，`.some(nil)` 是新的說話者
    func splitSegment(_ segmentId: Int64, at: Int, to idx: Int?, headTo: Int?? = nil) {
        guard let id = selection else { return }
        if let problem = speakerEditProblem(id) {
            noticeMessage = problem
            return
        }
        let name = { (idx: Int?) in idx.flatMap { self.detail?.speakerName($0) } ?? String(localized: "新的說話者") }
        let label = headTo.map { String(localized: "把一句拆成兩句（前半句是「\(name($0))」、後半句是「\(name(idx))」說的）") }
            ?? String(localized: "把一句拆成兩句（後半句是「\(name(idx))」說的）")
        perform(.detail([.speakers, .segments, .corrections])) {
            if try db.splitSegment(id, id: segmentId, at: at, to: idx, headTo: headTo, label: label) != nil {
                noticeMessage = String(localized: "已拆成兩句。要復原的話，在逐字稿按右鍵選「復原」。")
            }
        }
    }

    /// 「復原說話者的調整」（改名小視窗、逐字稿右鍵選單）：只復原最近一次合併或改句子
    func undoSpeakerEdit() {
        guard let id = selection else { return }
        if let problem = speakerEditProblem(id) {
            noticeMessage = problem
            return
        }
        guard let label = try? db.speakerUndoLabel(id) else {
            noticeMessage = String(localized: "沒有可以復原的說話者調整（改名、重新辨識說話者之後就不能復原之前的調整）")
            return
        }
        perform(.detail([.speakers, .segments, .meeting, .corrections])) {
            if try db.undoSpeakerEdit(id) { noticeMessage = String(localized: "已復原：\(label)") }
        }
    }

    /// 說話者可能分得不夠的提示（design §24.5）
    func dismissSpeakerHint() {
        guard let id = selection else { return }
        perform(.detail([.meeting])) { try db.dismissSpeakerHint(id) }
    }

    /// source：manual（使用者改名）或 suggestion（套用 AI 猜的名字，design §21.5）。
    /// learnVoice：要不要用這段聲音認他（R130.1）；nil 照這位說話者上次的選擇（套用建議、待確認傳 true，R130.3）
    func renameSpeaker(_ idx: Int, to name: String, source: String = "manual", learnVoice: Bool? = nil) {
        guard let id = selection else { return }
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        // 清空就回到預設名稱，用會議語言（會帶進會議紀錄和匯出），不是介面語言
        let language = detail?.meeting.meetingLanguage ?? .zh
        let fallback = language.defaultSpeaker(idx)  // l10n-skip
        let name = trimmed.isEmpty ? fallback : trimmed
        let old = detail?.speakers[idx]
        // 記住這個人的聲音（design §21.4；改回預設名稱就忘掉這場會議的這一份）、紀錄裡的舊名字換成新名字（design §21.6）
        let learn = learnVoice ?? (detail?.speakerVoice[idx]?.learn ?? true)
        perform(.detail([.speakers, .meeting])) {
            try db.renameSpeakerEverywhere(id, idx: idx, name: name, old: old, source: source, learn: learn)
        }
    }

    /// 「不是他」：聲紋自動帶入的名字不對，回到預設名稱（design §21.4）；會議紀錄裡的名字也換回去
    func rejectVoiceprintMatch(_ idx: Int) {
        guard let id = selection else { return }
        let language = detail?.meeting.meetingLanguage ?? .zh
        let fallback = language.defaultSpeaker(idx)  // l10n-skip
        let old = detail?.speakers[idx]
        perform(.detail([.speakers, .meeting])) {
            try db.rejectVoiceprintMatch(id, idx: idx, defaultName: fallback)
            if let old { try db.replaceSpeakerNameInNotes(id, from: old, to: fallback) }
        }
    }

    // MARK: 猜說話者的建議（design §21.5、R19.2）

    func applySpeakerSuggestion(_ idx: Int) {
        guard let suggestion = detail?.speakerSuggestions[idx] else { return }
        renameSpeaker(idx, to: suggestion.name, source: "suggestion", learnVoice: true)
    }

    func applyAllSpeakerSuggestions() {
        for idx in (detail?.speakerSuggestions.keys.sorted() ?? []) { applySpeakerSuggestion(idx) }
    }

    func dismissSpeakerSuggestion(_ idx: Int) {
        guard let id = selection else { return }
        perform(.detail([.speakers])) { try db.clearSpeakerSuggestion(id, idx: idx) }
    }

    /// 待確認的說話者題目送出（R33.2、design §27）：回答是 YesNoAnswer 的文字（依會議語言）。
    /// 是 = 套用建議；不是而且有名字 = 改成那個名字；不是沒填、略過 = 清掉建議；還沒選的不動
    func answerSpeakerQuestions(_ answers: [Int: String], skipped: Set<Int>) {
        guard let detail else { return }
        let language = detail.meeting.meetingLanguage
        for idx in detail.speakerSuggestions.keys.sorted() {
            if skipped.contains(idx) {
                dismissSpeakerSuggestion(idx)
                continue
            }
            guard let choice = YesNoAnswer(answers[idx] ?? "", language: language), let yes = choice.isYes else { continue }
            let name = choice.correction.trimmingCharacters(in: .whitespacesAndNewlines)
            if yes {
                applySpeakerSuggestion(idx)
            } else if !name.isEmpty {
                renameSpeaker(idx, to: name, learnVoice: true)   // 待確認回答的照舊會學（R130.3）
            } else {
                dismissSpeakerSuggestion(idx)
            }
        }
    }
}

extension MeetingDetail {
    /// 這位說話者在正式逐字稿說了幾句（R171.2 的句數）
    func lineCount(of idx: Int) -> Int {
        segments.reduce(0) { $0 + ($1.kind == "final" && $1.speaker == idx ? 1 : 0) }
    }

    /// 「刪除「X」說的所有句子…」放不放（R171.1）：這位說話者有名字、有說話，而且不是這場唯一說話的人（等於刪掉整份逐字稿）。
    /// 算正式逐字稿裡有說話的，不算說話者表（辨識出來沒說話的、匯入時建的空說話者也在表裡）
    func canDeleteLines(of idx: Int?) -> Bool {
        guard let idx, speakers[idx] != nil else { return false }
        let talking = Set(segments.lazy.filter { $0.kind == "final" }.compactMap(\.speaker))
        return talking.contains(idx) && talking.count > 1
    }
}
