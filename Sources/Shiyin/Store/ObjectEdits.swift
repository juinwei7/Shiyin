import Foundation

/// 正在就地改的那一條紀錄（R100、design §74）：哪一場、第幾條、原文，和那時的整份紀錄（紀錄變了照它們找現在在哪）
struct NoteItemEdit {
    /// 編輯框的身分：換了就重建
    var id = UUID()
    let meetingId: Int64
    var ref: NoteItemRef
    var original: String
    var notes: MeetingNotes
}

/// 改到一半、那一條已經不在了（重新整理過）：打的字留在會議頁上方的提示條，可以拷貝
struct LostNoteDraft: Equatable {
    let meetingId: Int64
    let text: String
}

/// 每一種東西都能直接改、刪（R100、design §74）
extension AppModel {
    /// 重新命名一場會議：打開重新命名的彈窗（R102；日期、與會者照舊在會議頁的「編輯」改）
    func requestRenameMeeting(_ id: Int64) {
        renameTarget = .meeting(id)
    }

    /// 紀錄現在鎖著：在轉錄、整理的時候不能改。轉錄還在排隊、先看到草稿的可以：改過的草稿，正式版好了會留在版本紀錄（design §21.3）
    var notesLocked: Bool {
        guard let detail, let status = detailStatus, status.isActive else { return false }
        return !(status == .queued && detail.latestJob?.kind == .transcribe && detail.latestJob?.status == .queued && detail.meeting.notesDraft != 0)
    }

    /// 紀錄能不能就地改：有紀錄、不在垃圾桶、沒在錄這場、沒在整理（同「編輯」按鈕）、沒有在看以前的版本（R115.2，改到的會是目前的版本）
    var canEditNotes: Bool {
        guard let detail, detail.notes != nil, detail.meeting.deletedAt == nil, viewingNotes == nil else { return false }
        return !notesLocked && recorder.meetingId != detail.meeting.id
    }

    /// 不能編輯會議紀錄的原因（R160.7：停用時寫原因）；能編輯時 nil
    var noteEditBlockedReason: String? {
        guard !canEditNotes, let detail else { return nil }
        if detail.meeting.deletedAt != nil { return String(localized: "垃圾桶裡的會議不能編輯，先還原") }
        if recorder.meetingId == detail.meeting.id { return String(localized: "錄音中不能編輯") }
        if notesLocked { return String(localized: "正在處理這場會議，完成後才能編輯") }
        if viewingNotes != nil { return String(localized: "正在看以前的版本，回到目前的版本才能編輯") }
        return nil
    }

    /// 正在就地改的那一條（只算目前這場會議、目前的版本）
    var editingNoteItem: NoteItemRef? {
        guard let edit = noteItemEdit, viewingNotes == nil, edit.meetingId == detail?.meeting.id else { return nil }
        return edit.ref
    }

    /// 開始就地改一條（雙擊、右鍵「編輯這一條」）
    func beginNoteItemEdit(_ ref: NoteItemRef) {
        guard canEditNotes, let id = detail?.meeting.id, let notes = detail?.notes, let original = notes.text(at: ref) else { return }
        noteItemDraft = original
        noteItemEdit = NoteItemEdit(meetingId: id, ref: ref, original: original, notes: notes)
    }

    func cancelNoteItemEdit() {
        noteItemEdit = nil
        noteItemDraft = ""
    }

    /// 重讀會議時（刪掉前面一條、復原上一版、改了說話者的名字、重新整理完、別台改的）：找正在改的那一條現在在哪。
    /// 不在了就收起來；打過字的留在提示條，不會不見
    func settleNoteItemEdit(in loaded: MeetingDetail) {
        guard var edit = noteItemEdit, edit.meetingId == loaded.meeting.id, edit.notes != loaded.notes else { return }
        guard let notes = loaded.notes, let now = notes.follow(edit.ref, text: edit.original, from: edit.notes) else {
            let typed = noteItemDraft.trimmingCharacters(in: .whitespacesAndNewlines)
            if !typed.isEmpty, typed != edit.original { lostNoteDraft = LostNoteDraft(meetingId: edit.meetingId, text: typed) }
            return cancelNoteItemEdit()
        }
        // 還沒動過的框跟著換成新的字，不然按儲存會把舊的名字存回去
        if now.text != edit.original, noteItemDraft == edit.original {
            noteItemDraft = now.text
            edit.id = UUID()
        }
        (edit.ref, edit.original, edit.notes) = (now.ref, now.text, notes)
        noteItemEdit = edit
    }

    /// 沒給原文時（DEBUG 的指令）照第幾條
    private static func located(_ item: NoteItemRef, original: String?, in notes: MeetingNotes) -> NoteItemRef? {
        guard let original else { return item }
        return notes.locate(item, text: original)
    }

    static var noteItemGone: String { String(localized: "會議紀錄已經變了，這一條沒有改動") }

    /// 就地改一條紀錄：存成一個版本，同手動編輯。original 是開始改的時候的原文：紀錄後來變了照它找，不在了就不動、打的字留在提示條
    func editNoteItem(_ item: NoteItemRef, text: String, original: String? = nil) {
        // 正在整理、錄音中：框留著，等能存的時候再存，打的字不會不見
        if let reason = noteEditBlockedReason {
            noticeMessage = reason
            return
        }
        cancelNoteItemEdit()
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard canEditNotes, let id = detail?.meeting.id, var notes = detail?.notes, !trimmed.isEmpty else { return }
        guard let ref = Self.located(item, original: original, in: notes) else {
            lostNoteDraft = LostNoteDraft(meetingId: id, text: trimmed)
            return
        }
        guard let old = notes.text(at: ref), old != trimmed else { return }
        notes.setText(trimmed, at: ref)
        saveEditedNotes(notes, meetingId: id)
        // 換掉一個詞、逐字稿還有舊的寫法時建議一起改（R163）
        offerTermFix(meetingId: id, old: old, new: trimmed)
    }

    /// 刪除一條紀錄：不確認，可以用「復原上一版會議紀錄」還原
    /// original 是打開選單時那一條的字（同 editNoteItem）
    func deleteNoteItem(_ item: NoteItemRef, original: String? = nil) {
        guard canEditNotes, let id = detail?.meeting.id, var notes = detail?.notes else { return }
        guard let ref = Self.located(item, original: original, in: notes) else {
            noticeMessage = Self.noteItemGone
            return
        }
        guard notes.text(at: ref) != nil else { return }
        // 正在改的就是這一條：一起收起來（改的是別條時，重讀時照原文找，settleNoteItemEdit）
        if editingNoteItem == ref { cancelNoteItemEdit() }
        notes.remove(at: ref)
        saveEditedNotes(notes, meetingId: id)
        noticeMessage = String(localized: "已刪除一條紀錄，按「編輯」旁的「復原上一版」可以還原")
    }

    /// 人物頁的待辦不能改的原因（R85.9，說法同 noteEditBlockedReason）：在垃圾桶（這頁讀了之後才丟的）、錄音中、正在處理那場；能改是 nil
    func personItemBlockedReason(_ meeting: Meeting) -> String? {
        guard let id = meeting.id else { return nil }
        if (try? db.meeting(id))?.deletedAt != nil { return String(localized: "垃圾桶裡的會議不能編輯，先還原") }
        if recorder.meetingId == id { return String(localized: "錄音中不能編輯") }
        if applyingEdit == id || (try? db.hasActiveJobs(id)) == true { return String(localized: "正在處理這場會議，完成後才能編輯") }
        return nil
    }

    /// 改人物頁的一條待辦（R85.9）：改的是那場會議的紀錄，存成一個版本（同會議頁）。
    /// 不出「一起改逐字稿」的提示條（在會議頁，這時看不到）
    func editPersonActionItem(_ entry: PersonActionItem, text: String) {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let id = entry.meeting.id, !trimmed.isEmpty, trimmed != entry.item.task, var notes = personItemNotes(entry) else { return }
        notes.setText(trimmed, at: .actionItems(entry.index))
        saveEditedNotes(notes, meetingId: id)
    }

    /// 刪除人物頁的一條待辦（R85.9）：不確認，可以到那場會議「復原上一版」
    func deletePersonActionItem(_ entry: PersonActionItem) {
        guard let id = entry.meeting.id, var notes = personItemNotes(entry) else { return }
        notes.remove(at: .actionItems(entry.index))
        saveEditedNotes(notes, meetingId: id)
        noticeMessage = String(localized: "已刪除一條待辦，打開那場會議、按「編輯」旁的「復原上一版」可以還原")
    }

    /// 那場現在的紀錄。不能改、那一條已經不是原本的事項（這頁讀了之後重新整理過）時不動，提示原因（打的字不會默默不見）
    private func personItemNotes(_ entry: PersonActionItem) -> MeetingNotes? {
        if let reason = personItemBlockedReason(entry.meeting) {
            noticeMessage = reason
            return nil
        }
        guard let id = entry.meeting.id, let notes = try? db.meeting(id)?.decodedNotes,
              notes.text(at: .actionItems(entry.index)) == entry.item.task else {
            noticeMessage = String(localized: "那場會議的紀錄已經變了，這條待辦沒有改動")
            return nil
        }
        return notes
    }

    func renameBookmark(_ id: Int64, label: String) {
        perform(.detail([.bookmarks])) { try db.renameBookmark(id, label: label.trimmingCharacters(in: .whitespacesAndNewlines)) }
    }

    func renameTerm(_ id: Int64, to term: String) { perform { try db.renameTerm(id, to: term) } }

    // MARK: 側欄的鍵盤：照現在選到、亮起來的是什麼

    /// Return：重新命名。回傳有沒有處理
    func sidebarReturn() -> Bool {
        // 看著詞彙表時右邊不是會議，側欄的 Return、Delete 不動看不到的那場（R129）
        guard !showTrash, sidebarMode != .glossary else { return false }
        if sidebarMode == .people {
            guard let id = selectedPerson else { return false }
            renameTarget = .person(id)
            return true
        }
        if selectedMeetings.count > 1 { return false }
        // 選到「與我分享」的一場：不能改名，也不能動到後面正在看的資料夾（R160.20）
        if selection == nil, selectedShared != nil { return false }
        if let id = selection {
            requestRenameMeeting(id)
        } else if let folder = folderFilter {
            // 我加入的共用資料夾不能改名：打開共用設定（design §126.2）
            if folderSharing(folder) == 2 { openSharing(folder) } else { renameTarget = .folder(folder) }
        } else {
            return false
        }
        return true
    }

    /// Delete：刪除或移除（都先確認）
    func sidebarDelete() {
        if sidebarMode == .glossary && !showTrash { return }
        if sidebarMode == .people && !showTrash {
            if let id = selectedPerson { confirmRemovePerson = id }
            return
        }
        // 選到「與我分享」的一場：不能刪到後面正在看的資料夾（R160.20）；要拿掉用右鍵的「從清單移除」
        if selection == nil, multiSelected.isEmpty, selectedShared != nil { return }
        let ids = multiSelected.isEmpty ? [selection].compactMap { $0 } : multiSelected
        if !ids.isEmpty {
            if showTrash {
                confirmPurge = ids
            } else {
                // 可以還原的不確認（R160.3、D252）
                moveToTrash(ids)
            }
        } else if !showTrash, let folder = folderFilter {
            // 我加入的共用資料夾：Delete 是「離開…」（design §126.2）
            if folderSharing(folder) == 2 { confirmation = .leaveFolder(folder) } else { confirmDeleteFolder = folder }
        }
    }
}
