import Foundation

/// 正在就地改的那一條紀錄（R100、design §74）：哪一場、第幾條、原文，和那時的整份紀錄（紀錄變了照它們找現在在哪）。
/// 會議頁和人物頁的待辦是同一份：在一邊改到一半，到另一邊看得到、接著改（R85.9）
struct NoteItemEdit {
    /// 編輯框的身分：換了就重建
    var id = UUID()
    let meetingId: Int64
    var ref: NoteItemRef
    /// 開始改的時候是畫面上的哪一列：挪了位置還是同一列（HeldRows）
    let row: NoteRowID
    var original: String
    var notes: MeetingNotes
    /// 在第幾張人物卡片動手的（PeopleNotes）；不是在卡片裡是 nil
    var card: Int?

    init(meetingId: Int64, ref: NoteItemRef, row: NoteRowID? = nil, original: String, notes: MeetingNotes, card: Int? = nil) {
        (self.meetingId, self.ref, self.row) = (meetingId, ref, row ?? NoteRowID(item: ref, group: ref.group))
        (self.original, self.notes, self.card) = (original, notes, card)
    }

    /// 前幾個字，提示裡說是哪一條用
    var preview: String { original.count > 12 ? String(original.prefix(12)) + "…" : original }

    /// 就是人物頁的這一條待辦
    func isItem(_ entry: PersonActionItem) -> Bool { meetingId == entry.meeting.id && ref == .actionItems(entry.index) }
}

/// 改到一半、那一條已經不在了（重新整理過）：打的字留在會議頁上方的提示條，可以拷貝。也存在資料庫，按「拷貝」「不用」才刪（loseNoteText）
struct LostNoteDraft: Equatable {
    let meetingId: Int64
    let text: String
    /// 在哪個人的人物頁發現的：那一頁也顯示
    var personPage: Int64?
}

/// 改到一半的那一條存成草稿的樣子（R20.6）：哪一條、那時的原文和整份紀錄（接回來時照它們找，說話者改過名字也找得到）、打到一半的字
struct SavedNoteItem: Codable {
    let ref: NoteItemRef
    let original: String
    let notes: MeetingNotes
    let text: String

    /// 沒有改（或改回原樣）、整條刪光：沒有要留的字，是 nil
    init?(_ edit: NoteItemEdit, text: String) {
        guard text != edit.original, !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return nil }
        (ref, original, notes, self.text) = (edit.ref, edit.original, edit.notes, text)
    }

    init?(json: String) {
        guard let saved = try? JSONDecoder().decode(SavedNoteItem.self, from: Data(json.utf8)) else { return nil }
        self = saved
    }

    var json: String? { (try? JSONEncoder().encode(self)).map { String(decoding: $0, as: UTF8.self) } }

    /// 在現在的紀錄裡接著改；那一條已經不在了是 nil
    func resumed(meetingId: Int64, in now: MeetingNotes) -> NoteItemEdit? {
        now.follow(ref, text: original, from: notes).map { NoteItemEdit(meetingId: meetingId, ref: $0.ref, original: $0.text, notes: now) }
    }
}

/// 清單每一列的編號平常就是位置。有輸入框的那幾列（正在就地改、展開著就地回答）一直用開始時的那一個，被別列佔走就跟它換：
/// 前面多了、少了一條時是同一列往下移，不是重建。重建的話注音打到一半的字會不見、整段變成全選，再打一個字前面打的就全部蓋掉
struct HeldRows<ID: Hashable> {
    private var swaps: [(ID, ID)] = []

    /// now 那一列用 row 這個編號
    mutating func hold(_ now: ID, as row: ID) { swaps.append((self[now], row)) }

    subscript(_ at: ID) -> ID { swaps.reduce(at) { $0 == $1.0 ? $1.1 : $0 == $1.1 ? $1.0 : $0 } }
}

/// 一條紀錄在畫面上的編號、它那一組的編號（待辦不分組，在人物卡片裡動手的是那一張）。
/// 兩個分開記：前面多了一個議題之後才開始改的，那一條的編號是新的位置、議題的還是舊的
struct NoteRowID: Equatable {
    let item: NoteItemRef
    let group: NoteGroupRef?
}

/// 會議頁上有輸入框的那幾列（正在就地改、展開著就地回答），一條一條的和一組一組的
struct HeldNotes {
    private(set) var items = HeldRows<NoteItemRef>()
    private(set) var groups = HeldRows<NoteGroupRef>()

    /// card：在第幾張人物卡片裡
    mutating func hold(_ now: NoteItemRef, as row: NoteRowID, card: Int? = nil) {
        items.hold(now, as: row.item)
        if let now = now.group ?? card.map(NoteGroupRef.person), let group = row.group { groups.hold(now, as: group) }
    }

    /// 這一條現在是畫面上的哪一列
    func row(_ ref: NoteItemRef, card: Int? = nil) -> NoteRowID {
        NoteRowID(item: items[ref], group: (ref.group ?? card.map(NoteGroupRef.person)).map { groups[$0] })
    }
}

/// 就地改一條紀錄的框現在怎麼樣。換了顯示方式、換成新的字時框會重建，新的先出現、舊的才消失，所以記住是哪一個框
@Observable
final class NoteItemBoxes {
    @ObservationIgnored private var shown: Set<UUID> = []
    /// 正在打字的那一格。畫面只觀察這個
    private(set) var focused: UUID?
    /// 畫面上有沒有：沒有就是現在的顯示方式（條列、人物）看不到那一條
    var isShown: Bool { !shown.isEmpty }
    /// 正在打字：框重建時接著給焦點
    var isFocused: Bool { focused != nil }
    /// 下一個框出現時要焦點：按了「編輯這一條」、正在打字時重建。切分頁、打開會議看到上次改到一半的不要（同 SegmentEditBuffer）
    @ObservationIgnored var focusesNext = false
    /// 下一個框出現時捲過去：剛換了顯示方式才看得到的
    @ObservationIgnored var returnsNext = false

    /// 回傳要不要焦點
    func appeared(_ box: UUID) -> Bool {
        shown.insert(box)
        defer { focusesNext = false }
        return focusesNext
    }

    func disappeared(_ box: UUID) {
        shown.remove(box)
        focusChanged(box, to: false)
    }

    func focusChanged(_ box: UUID, to on: Bool) {
        if on { focused = box } else if focused == box { focused = nil }
    }

    func takeReturn() -> Bool {
        defer { returnsNext = false }
        return returnsNext
    }
}

/// 每一種東西都能直接改、刪（R100、design §74）
extension AppModel {
    /// 重新命名一場會議：打開重新命名的彈窗（R102；日期、與會者照舊在會議頁的「編輯」改）
    func requestRenameMeeting(_ id: Int64) {
        renameTarget = .meeting(id)
    }

    /// 紀錄現在鎖著：在轉錄、整理的時候不能改。轉錄還在排隊、先看到草稿的可以：改過的草稿，正式版好了會留在版本紀錄（design §21.3）
    var notesLocked: Bool {
        guard let detail, let status = detailStatus else { return false }
        return Self.notesLocked(status, latestJob: detail.latestJob, draft: detail.meeting.notesDraft != 0)
    }

    /// 壓縮、校正、猜說話者這些輔助的工作不會換掉紀錄，狀態本來就不看它們（statusJobs）：排著、在跑都能改
    static func notesLocked(_ status: MeetingStatus, latestJob: Job?, draft: Bool) -> Bool {
        status.isActive && !(status == .queued && latestJob?.kind == .transcribe && latestJob?.status == .queued && draft)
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

    /// 正在就地改的那一條（只算目前這場會議、目前的版本；在垃圾桶裡不能改，還原了再接著改）
    var editingNoteItem: NoteItemRef? {
        guard let edit = noteItemEdit, viewingNotes == nil, let meeting = detail?.meeting, edit.meetingId == meeting.id, meeting.deletedAt == nil else { return nil }
        return edit.ref
    }

    var heldNotes: HeldNotes {
        var held = HeldNotes()
        if let edit = noteItemEdit, let ref = editingNoteItem { held.hold(ref, as: edit.row, card: edit.card) }
        if let draft = reviewDraft, let ref = draft.expanded, let row = draft.expandedRow { held.hold(ref, as: row) }
        return held
    }

    /// 開始就地改一條（雙擊、右鍵「編輯這一條」）
    func beginNoteItemEdit(_ ref: NoteItemRef, card: Int? = nil) {
        guard canEditNotes, let id = detail?.meeting.id, let notes = detail?.notes, let original = notes.text(at: ref) else { return }
        if keepsUnsavedNoteItem(in: id, beginning: ref) { return }
        startNoteItemEdit(NoteItemEdit(meetingId: id, ref: ref, row: heldNotes.row(ref, card: card), original: original, notes: notes, card: card))
    }

    private func startNoteItemEdit(_ edit: NoteItemEdit) {
        saveNoteItemDraft()   // 別場改到一半的先存起來，回到那一場時接著改
        noteItemDraft = edit.original
        noteItemBoxes.focusesNext = true
        noteItemEdit = edit
    }

    /// 已經在改這一條、同一場的別條改到一半還沒存：不換過去，打的字不能不見；說是哪一條，帶回那一條、給焦點（同逐字稿，R105.4）
    private func keepsUnsavedNoteItem(in meetingId: Int64, beginning ref: NoteItemRef) -> Bool {
        guard let edit = noteItemEdit, edit.meetingId == meetingId else { return false }
        if edit.ref != ref {
            guard noteItemDraft != edit.original else { return false }
            noticeMessage = String(localized: "「\(edit.preview)」那一條改到一半，先儲存或取消")
        }
        if noteItemBoxes.isShown {
            noteItemFocusRequest += 1
        } else {
            // 每個人的重點只在「人物」、其他的在「條列」：換到看得到那一條的，框出現之後再捲過去（NoteItemEditor），不然沒有地方按「儲存」「取消」
            noteItemBoxes.returnsNext = true
            UserDefaults.standard.set(edit.ref.sectionName == "person" ? "people" : "list", forKey: AppSettings.notesViewKey)
        }
        return true
    }

    private static let noteItemDraftKey = "note-item"
    /// 不能用上面那個開頭：草稿照 key 的開頭刪
    private static let lostNoteKey = "lost-note-item"

    /// 編輯框裡打的字：停 0.8 秒存成草稿（同逐字稿、待確認，design §21.15）
    func noteItemTyped(_ text: String) {
        guard text != noteItemDraft else { return }
        noteItemDraft = text
        noteItemSaveTask?.cancel()
        noteItemSaveTask = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(800))
            if !Task.isCancelled { self?.saveNoteItemDraft() }
        }
    }

    /// 改到一半的那一條存成草稿（R20.6）；沒有要留的字就拿掉
    func saveNoteItemDraft() {
        guard let edit = noteItemEdit else { return }
        saveDraft(edit.meetingId, key: Self.noteItemDraftKey, text: SavedNoteItem(edit, text: noteItemDraft)?.json ?? "")
    }

    /// 打開一場、從垃圾桶還原、從人物頁回來：上次改到一半的那一條接著改（拾音結束過、中間改過別場的），不搶焦點；沒存到的字放回提示條。
    /// 在垃圾桶裡的先留著
    func restoreNoteItemEdit(in loaded: MeetingDetail) {
        guard let id = loaded.meeting.id, loaded.meeting.deletedAt == nil else { return }
        settleNoteItemEdit(id, notes: loaded.notes)   // 在人物頁時這一場變過、那一頁還沒重讀就回來了
        if lostNoteDraft?.meetingId != id, let text = latestDraft(id, prefix: Self.lostNoteKey)?.text {
            lostNoteDraft = LostNoteDraft(meetingId: id, text: text)
        }
        resumeNoteItem(id, notes: loaded.notes)
    }

    /// 這一場存著的那一條接著改
    private func resumeNoteItem(_ id: Int64, notes: MeetingNotes?) {
        guard noteItemEdit?.meetingId != id, let saved = latestDraft(id, prefix: Self.noteItemDraftKey).flatMap({ SavedNoteItem(json: $0.text) }) else { return }
        guard let edit = notes.flatMap({ saved.resumed(meetingId: id, in: $0) }) else {
            loseNoteText(saved.text, original: saved.original, meetingId: id)
            deleteDrafts(id, prefix: Self.noteItemDraftKey)
            return
        }
        resume(edit, text: saved.text)
    }

    private func resume(_ edit: NoteItemEdit, text: String) {
        saveNoteItemDraft()   // 別場改到一半的
        noteItemBoxes.focusesNext = false
        noteItemDraft = text
        noteItemEdit = edit
    }

    /// 那一條不在了：打的字放在提示條，也存起來（關掉拾音、去看別場回來都還在）。沒改過、全部刪掉的不用
    private func loseNoteText(_ text: String, original: String, meetingId: Int64) {
        let typed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !typed.isEmpty, typed != original else { return }
        // 上一次留下的還沒處理：接在後面
        let all = [latestDraft(meetingId, prefix: Self.lostNoteKey)?.text, typed].compactMap { $0 }.joined(separator: "\n")
        saveDraft(meetingId, key: Self.lostNoteKey, text: all)
        lostNoteDraft = LostNoteDraft(meetingId: meetingId, text: all, personPage: openPersonPage)
    }

    /// 提示條的「拷貝」「不用」
    func dismissLostNoteText() {
        if let id = lostNoteDraft?.meetingId { deleteDrafts(id, prefix: Self.lostNoteKey) }
        lostNoteDraft = nil
    }

    func cancelNoteItemEdit() {
        if let id = noteItemEdit?.meetingId { deleteDrafts(id, prefix: Self.noteItemDraftKey) }
        noteItemEdit = nil
        noteItemDraft = ""
    }

    /// 重讀會議時（刪掉前面一條、復原上一版、改了說話者的名字、重新整理完、別台改的）：找正在改的那一條現在在哪。
    /// 不在了就收起來；打過字的留在提示條，不會不見
    func settleNoteItemEdit(in loaded: MeetingDetail) {
        // 人物頁開著：跟那一頁列的待辦一起換（PersonPage.load）。先換的話它列的還是舊的、對不上，框會先不見再重建一個
        if openPersonPage != nil, let edit = noteItemEdit, edit.meetingId == loaded.meeting.id {
            if edit.notes != loaded.notes { personItemsChanged += 1 }
            return
        }
        settleNoteItemEdit(loaded.meeting.id, notes: loaded.notes)
    }

    private func settleNoteItemEdit(_ meetingId: Int64?, notes loaded: MeetingNotes?) {
        guard var edit = noteItemEdit, edit.meetingId == meetingId, edit.notes != loaded else { return }
        personItemsChanged += 1   // 人物頁列的位置也舊了
        guard let notes = loaded, let now = notes.follow(edit.ref, text: edit.original, from: edit.notes) else {
            loseNoteText(noteItemDraft, original: edit.original, meetingId: edit.meetingId)
            return cancelNoteItemEdit()
        }
        // 還沒動過的框跟著換成新的字，不然按儲存會把舊的名字存回去
        if now.text != edit.original, noteItemDraft == edit.original {
            noteItemDraft = now.text
            edit.id = UUID()
            noteItemBoxes.focusesNext = noteItemBoxes.isFocused
        }
        edit.card = edit.card.flatMap { notes.followPerson($0, from: edit.notes) }
        (edit.ref, edit.original, edit.notes) = (now.ref, now.text, notes)
        noteItemEdit = edit
        saveNoteItemDraft()   // 存著的草稿也跟上新的位置、原文，不然下次打開接不回來
    }

    /// 存一條改好的，回傳有沒有存進去。先收掉編輯框再存（存了會重讀，原文已經換掉，會被當成那一條不在了）；存不進去（空間滿了）就把框放回來
    private func storeNoteItem(_ notes: MeetingNotes, meetingId: Int64) -> Bool {
        let (edit, draft) = (noteItemEdit, noteItemDraft)
        cancelNoteItemEdit()
        if saveEditedNotes(notes, meetingId: meetingId) { return true }
        (noteItemDraft, noteItemEdit) = (draft, edit)
        saveNoteItemDraft()
        return false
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
        guard let id = detail?.meeting.id, var notes = detail?.notes else { return }   // 沒有打開會議：改到一半的草稿不動
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return cancelNoteItemEdit() }
        guard let ref = Self.located(item, original: original, in: notes) else {
            cancelNoteItemEdit()
            loseNoteText(trimmed, original: original ?? "", meetingId: id)
            return
        }
        guard let old = notes.text(at: ref), old != trimmed else { return cancelNoteItemEdit() }
        notes.setText(trimmed, at: ref)
        guard storeNoteItem(notes, meetingId: id) else { return }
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
        guard saveEditedNotes(notes, meetingId: id) else { return }
        noticeMessage = String(localized: "已刪除一條紀錄，按「編輯」旁的「復原上一版」可以還原")
    }

    /// 人物頁的待辦不能改的原因（R85.9，說法同 noteEditBlockedReason）：在垃圾桶（這頁讀了之後才丟的）、錄音中、正在處理那場；能改是 nil
    func personItemBlockedReason(_ meeting: Meeting) -> String? {
        guard let id = meeting.id else { return nil }
        let now = try? db.meeting(id), job = try? db.latestJob(id)
        if now?.deletedAt != nil { return String(localized: "垃圾桶裡的會議不能編輯，先還原") }
        if recorder.meetingId == id { return String(localized: "錄音中不能編輯") }
        // 跟會議頁同一個規則（notesLocked）：錄音排著壓縮、在校正逐字稿時照樣能改
        if applyingEdit == id || Self.notesLocked(status(meetingId: id, latestJob: job, reviewCount: 0), latestJob: job, draft: now?.notesDraft ?? 0 != 0) {
            return String(localized: "正在處理這場會議，完成後才能編輯")
        }
        return nil
    }

    /// 人物頁開始就地改一條待辦（R85.9）。items 是那一頁列的待辦
    func beginPersonItemEdit(_ entry: PersonActionItem, among items: [PersonActionItem]) {
        // 不能改時說原因（R160.7）
        if let reason = personItemBlockedReason(entry.meeting) {
            noticeMessage = reason
            return
        }
        guard let id = entry.meeting.id, !keepsUnsavedPersonItem(beginning: entry, among: items), let notes = personItemNotes(entry) else { return }
        // 那一場有改到一半的（在會議頁、別人的那一頁）：拿回來，同打開那場會議
        if noteItemEdit?.meetingId != id {
            resumeNoteItem(id, notes: notes)
            if noteItemEdit?.meetingId == id, keepsUnsavedPersonItem(beginning: entry, among: items, resumed: true) { return }
        }
        startNoteItemEdit(NoteItemEdit(meetingId: id, ref: .actionItems(entry.index), original: entry.item.task, notes: notes))
    }

    /// 已經在改這一條，或有別條改到一半還沒存：不換過去（同 keepsUnsavedNoteItem）。別條在這一頁（不一定是同一場）就帶回那一條；
    /// 同一場的別條這一頁看不到（摘要、別人的待辦）就說在哪一場。resumed：剛從草稿拿回來，框還沒出現
    private func keepsUnsavedPersonItem(beginning entry: PersonActionItem, among items: [PersonActionItem], resumed: Bool = false) -> Bool {
        guard let edit = noteItemEdit else { return false }
        let listed = items.contains(where: edit.isItem)
        if !edit.isItem(entry) {
            guard noteItemDraft != edit.original, listed || edit.meetingId == entry.meeting.id else { return false }
            noticeMessage = listed ? String(localized: "「\(edit.preview)」那一條改到一半，先儲存或取消")
                : String(localized: "「\(edit.preview)」那一條在「\(entry.meeting.displayTitle)」的會議紀錄裡改到一半，先到那裡儲存或取消")
        }
        if listed {
            if noteItemBoxes.isShown, !resumed { noteItemFocusRequest += 1 } else { noteItemBoxes.returnsNext = true }
        }
        return true
    }

    /// 打開人物頁：這一頁的待辦有上次改到一半的，接著改，不搶焦點。好幾場都有時接最近的那一條，其他的留著（打開那場會議時再接）
    func restorePersonItemEdit(among items: [PersonActionItem]) {
        if let edit = noteItemEdit, items.contains(where: edit.isItem) { return }
        for draft in (try? db.drafts(key: Self.noteItemDraftKey)) ?? [] {
            guard let saved = SavedNoteItem(json: draft.text),
                  let edit = items.first(where: { $0.meeting.id == draft.meetingId })?.meeting.decodedNotes
                    .flatMap({ saved.resumed(meetingId: draft.meetingId, in: $0) }),
                  items.contains(where: edit.isItem) else { continue }
            return resume(edit, text: saved.text)
        }
    }

    /// 人物頁重讀時：找正在改的那一條現在在哪（那場不一定是正在看的會議，reloadDetail 不會管）
    func settlePersonItemEdit() {
        guard let id = noteItemEdit?.meetingId, let meeting = try? db.meeting(id) else { return }
        settleNoteItemEdit(id, notes: meeting.decodedNotes)
    }

    /// 人物頁按「儲存」（R85.9）：改的是那場會議的紀錄，存成一個版本（同會議頁）。那場這時不能改就說原因、框留著；
    /// 那一條不在了，打的字留在提示條。不出「一起改逐字稿」的提示條（在會議頁，這時看不到）
    func savePersonItemEdit(_ text: String) {
        noteItemDraft = text   // 打完馬上按 Return：畫面還沒通知
        settlePersonItemEdit()
        guard let edit = noteItemEdit, let meeting = try? db.meeting(edit.meetingId), var notes = meeting.decodedNotes else { return cancelNoteItemEdit() }
        if let reason = personItemBlockedReason(meeting) {
            noticeMessage = reason
            return
        }
        let trimmed = noteItemDraft.trimmingCharacters(in: .whitespacesAndNewlines)   // 沒動過的框，這時已經換成新的字
        guard !trimmed.isEmpty, trimmed != edit.original else { return cancelNoteItemEdit() }
        notes.setText(trimmed, at: edit.ref)
        if storeNoteItem(notes, meetingId: edit.meetingId) { personItemsChanged += 1 }
    }

    /// 刪除人物頁的一條待辦（R85.9）：不確認，可以到那場會議「復原上一版」
    func deletePersonActionItem(_ entry: PersonActionItem) {
        guard let id = entry.meeting.id, var notes = personItemNotes(entry) else { return }
        // 正在改的就是這一條：一起收起來（改的是別條時，重讀這一頁時照原文找，settlePersonItemEdit）
        if noteItemEdit?.isItem(entry) == true { cancelNoteItemEdit() }
        notes.remove(at: .actionItems(entry.index))
        guard saveEditedNotes(notes, meetingId: id) else { return }
        personItemsChanged += 1
        noticeMessage = String(localized: "已刪除一條待辦，打開那場會議、按「編輯」旁的「復原上一版」可以還原")
    }

    /// 那場現在的紀錄。不能改、那一條已經不是原本的事項（這頁讀了之後重新整理過）時不動，提示原因、重讀這一頁
    private func personItemNotes(_ entry: PersonActionItem) -> MeetingNotes? {
        if let reason = personItemBlockedReason(entry.meeting) {
            noticeMessage = reason
            return nil
        }
        guard let id = entry.meeting.id, let notes = try? db.meeting(id)?.decodedNotes,
              notes.text(at: .actionItems(entry.index)) == entry.item.task else {
            personItemsChanged += 1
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
        if DeleteKey.isExtra { return }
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
