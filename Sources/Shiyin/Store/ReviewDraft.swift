import Foundation
import Observation

/// 待確認的回答（design §31.2、R41.2）：待確認分頁和紀錄旁的就地回答共用同一份，兩邊看到的一樣。
/// 草稿存在資料庫（§21.15、R20.6）：打字停 0.8 秒存一次；換分頁、換會議、結束拾音都還在，直到送出。
/// 回答是照題號存的：題目換了（前一題依回答修正好了、改了說話者的名字、重新整理、復原上一版）跟著換到新的題號，不在了的清掉（`sync`）
@MainActor
@Observable
final class ReviewDraft {
    let meetingId: Int64
    /// 題號 → 回答（是非題是 `YesNoAnswer` 的文字）
    var answers: [Int: String] = [:] { didSet { scheduleSave() } }
    var dismissed: Set<Int> = [] { didSet { scheduleSave() } }
    /// 說話者編號 → 回答（「是」「不是，名字」）
    var speakerAnswers: [Int: String] = [:] { didSet { scheduleSave() } }
    var speakerSkipped: Set<Int> = [] { didSet { scheduleSave() } }
    /// 就地回答展開中的那一條紀錄（R41.2），同時只展開一條；那一條挪了位置跟著走（`sync`）
    private(set) var expanded: NoteItemRef?
    /// 展開的時候是畫面上的哪一列（HeldRows）
    @ObservationIgnored private(set) var expandedRow: NoteRowID?

    @ObservationIgnored private unowned let model: AppModel
    /// 上次對過的紀錄：題目、展開的那一條從它找到新的位置
    @ObservationIgnored private var notes: MeetingNotes?
    /// 每一題在畫面上的編號（`rows`），題號變了也不變
    @ObservationIgnored private var ids: [UUID] = []
    /// 說話者編號 → 草稿的 key（建議換了人就是新的題目）
    @ObservationIgnored private var speakerKeys: [Int: String] = [:]
    @ObservationIgnored private var loaded = false
    @ObservationIgnored private var muted = false
    @ObservationIgnored private var saveTask: Task<Void, Never>?
    @ObservationIgnored nonisolated(unsafe) private var observer: NSObjectProtocol?

    init(meetingId: Int64, model: AppModel) {
        self.meetingId = meetingId
        self.model = model
        // 拾音要結束了：馬上存（design §21.15）
        observer = NotificationCenter.default.addObserver(forName: .flushDrafts, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.flush() }
        }
    }

    deinit {
        if let observer { NotificationCenter.default.removeObserver(observer) }
    }

    /// 展開（或收起）一條的就地回答
    func expand(_ ref: NoteItemRef?) {
        expandedRow = ref.map { model.heldNotes.row($0) }
        expanded = ref
    }

    /// 清單的一列：照題目認，不照題號。照題號的話，前一題整理好、後面的往前移時，正在打的字會接到下一題的回答裡
    struct Row: Identifiable {
        let id: UUID
        let index: Int
    }

    func rows(_ indexes: [Int]) -> [Row] {
        indexes.filter(ids.indices.contains).map { Row(id: ids[$0], index: $0) }
    }

    private var questions: [String] { (notes?.reviewItems ?? []).map(\.question) }

    /// 載入會議、會議紀錄或說話者換掉時呼叫：第一次從資料庫讀草稿；題目換了，還在的題目把回答帶過去，不在了的清掉；
    /// 說話者的建議被套用或清掉（例如從「猜到幾位說話者」那邊）就不留那位的回答。links 是每一條紀錄對到哪幾題
    func sync(notes new: MeetingNotes?, links: [NoteItemRef: [Int]], suggestions: [Int: SpeakerNaming.Suggestion]) {
        let old = notes
        let newQuestions = (new?.reviewItems ?? []).map(\.question)
        let newKeys = Dictionary(uniqueKeysWithValues: suggestions.map { ($0.key, "\($0.key):\($0.value.name)") })
        notes = new
        if !loaded {
            loaded = true
            ids = newQuestions.map { _ in UUID() }
            speakerKeys = newKeys
            let drafts = model.drafts(meetingId)
            guard !drafts.isEmpty else { return }
            withoutSaving {
                for (index, question) in newQuestions.enumerated() {
                    if let answer = drafts["review:" + question] { answers[index] = answer }
                    if drafts["review-skip:" + question] != nil { dismissed.insert(index) }
                }
                for (idx, key) in newKeys {
                    if let answer = drafts["speaker-review:" + key] { speakerAnswers[idx] = answer }
                    if drafts["speaker-review-skip:" + key] != nil { speakerSkipped.insert(idx) }
                }
            }
            return
        }
        let oldQuestions = (old?.reviewItems ?? []).map(\.question)
        if newQuestions != oldQuestions {
            // 題目換了：草稿照題目的文字存（design §31.2），不在了、字換了的刪掉舊的，還在的照新的字存
            saveTask?.cancel()
            let moved = old.flatMap { new?.reviewItemsMoved(from: $0) } ?? [:]
            for (index, question) in oldQuestions.enumerated() where moved[index].map({ newQuestions[$0] }) != question {
                model.saveDraft(meetingId, key: "review:" + question, text: "")
                model.saveDraft(meetingId, key: "review-skip:" + question, text: "")
            }
            withoutSaving {
                answers = Dictionary(uniqueKeysWithValues: answers.compactMap { index, answer in moved[index].map { ($0, answer) } })
                dismissed = Set(dismissed.compactMap { moved[$0] })
            }
            let kept = Dictionary(uniqueKeysWithValues: moved.map { ($0.value, ids[$0.key]) })
            ids = newQuestions.indices.map { kept[$0] ?? UUID() }
            save()
        }
        if let ref = expanded {
            // 卡片跟著那一條走（前面多了、少了一條）；那一條不在了、題目都處理完了就收起來
            var now: NoteItemRef? = ref
            if old != new { now = old.flatMap { old in old.text(at: ref).flatMap { new?.follow(ref, text: $0, from: old)?.ref } } }
            if now.flatMap({ links[$0] }) == nil { now = nil }
            if now != ref { expanded = now }
        }
        if newKeys != speakerKeys {
            speakerKeys = newKeys
            withoutSaving {
                speakerAnswers = speakerAnswers.filter { newKeys[$0.key] != nil }
                speakerSkipped = speakerSkipped.filter { newKeys[$0] != nil }
            }
        }
    }

    /// 「全部略過」（R41.5）：還沒回答的題目都標成略過，已經有回答的不動。questions 是畫面上列出來的題號（修正中的不算，R41.3）
    func skipAllUnanswered(questions: [Int], speakers: [Int]) {
        var skipQuestions = dismissed
        for index in questions where (answers[index] ?? "").trimmingCharacters(in: .whitespaces).isEmpty {
            skipQuestions.insert(index)
        }
        dismissed = skipQuestions
        var skipSpeakers = speakerSkipped
        for idx in speakers where (speakerAnswers[idx] ?? "").isEmpty { skipSpeakers.insert(idx) }
        speakerSkipped = skipSpeakers
    }

    /// 還有沒回答也沒略過的題目（「全部略過」才有東西可以略）
    func hasUnanswered(questions: [Int], speakers: [Int]) -> Bool {
        questions.contains { !dismissed.contains($0) && (answers[$0] ?? "").trimmingCharacters(in: .whitespaces).isEmpty }
            || speakers.contains { !speakerSkipped.contains($0) && (speakerAnswers[$0] ?? "").isEmpty }
    }

    /// 送出後：草稿刪掉、回答清空
    func clear() {
        saveTask?.cancel()
        model.deleteDrafts(meetingId, prefix: "review")
        model.deleteDrafts(meetingId, prefix: "speaker-review")
        withoutSaving { answers = [:]; dismissed = []; speakerAnswers = [:]; speakerSkipped = [] }
        expand(nil)
    }

    /// 卡片只送了這幾題（R41.2）：只清這幾題的回答，其他留著；題目消失後 `sync` 會把它們的草稿刪掉
    func clear(_ sent: [Row]) {
        let indexes = Set(sent.compactMap { ids.firstIndex(of: $0.id) })
        withoutSaving {
            for index in indexes { answers[index] = nil }
            dismissed.subtract(indexes)
        }
        expand(nil)
    }

    /// 馬上存（結束拾音、換會議）
    func flush() {
        saveTask?.cancel()
        save()
    }

    // MARK: 題數、送出鈕（待確認分頁和就地回答共用）

    /// 已回答的題數；`only` 給了就只算這幾題（卡片）
    func answeredCount(only: Set<Int>? = nil) -> Int {
        answers.filter { (only?.contains($0.key) ?? true) && !dismissed.contains($0.key) && !$0.value.trimmingCharacters(in: .whitespaces).isEmpty }.count
    }

    func dismissedCount(only: Set<Int>? = nil) -> Int {
        only.map { dismissed.intersection($0).count } ?? dismissed.count
    }

    var answeredCount: Int { answeredCount() }

    var speakerAnsweredCount: Int {
        speakerAnswers.filter { !speakerSkipped.contains($0.key) && !$0.value.isEmpty }.count
    }

    /// 待確認分頁：全部的題目（含說話者題目）；卡片（`only`）：只有這幾題
    func hasSomethingToSubmit(only: Set<Int>? = nil) -> Bool {
        if let only { return answeredCount(only: only) + dismissedCount(only: only) > 0 }
        return answeredCount + speakerAnsweredCount > 0 || !dismissed.isEmpty || !speakerSkipped.isEmpty
    }

    var hasSomethingToSubmit: Bool { hasSomethingToSubmit() }

    func submitTitle(only: Set<Int>? = nil) -> String {
        let answered = answeredCount(only: only) + (only == nil ? speakerAnsweredCount : 0)
        let skipped = dismissedCount(only: only) + (only == nil ? speakerSkipped.count : 0)
        switch (answered, skipped) {
        case (0, 0): return String(localized: "送出")
        case (0, let d): return String(localized: "略過 \(d) 題")
        case (let a, 0): return String(localized: "送出 \(a) 題回答")
        case (let a, let d): return String(localized: "送出 \(a) 題回答、略過 \(d) 題")
        }
    }

    var submitTitle: String { submitTitle() }

    // MARK: 存草稿

    private func withoutSaving(_ body: () -> Void) {
        muted = true
        body()
        muted = false
    }

    /// 打字停 0.8 秒存一次
    private func scheduleSave() {
        guard loaded, !muted else { return }
        saveTask?.cancel()
        saveTask = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(800))
            guard !Task.isCancelled else { return }
            self?.save()
        }
    }

    private func save() {
        guard loaded else { return }
        for (index, question) in questions.enumerated() {
            model.saveDraft(meetingId, key: "review:" + question, text: answers[index] ?? "")
            model.saveDraft(meetingId, key: "review-skip:" + question, text: dismissed.contains(index) ? "1" : "")
        }
        for (idx, key) in speakerKeys {
            model.saveDraft(meetingId, key: "speaker-review:" + key, text: speakerAnswers[idx] ?? "")
            model.saveDraft(meetingId, key: "speaker-review-skip:" + key, text: speakerSkipped.contains(idx) ? "1" : "")
        }
    }
}
