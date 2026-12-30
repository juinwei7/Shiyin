import SwiftUI

/// 待確認（R6）：每題可以回答或略過，送出後由 LLM 依回答修正。
/// 最上面是說話者的題目（聲紋沒把握的、AI 猜的，R33、design §27）：送出時直接改名字，不經過整理工具。
/// 回答存在 `ReviewDraft`（design §31.2），跟紀錄旁的就地回答（R41.2）共用同一份。
/// 4.1 起嵌在紀錄頂部的「還有 N 題待確認」裡（`embedded`，R44.2）：不自己捲動、不另外留邊
struct ReviewTab: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail
    var embedded = false

    private var items: [MeetingNotes.ReviewItem] { detail.notes?.reviewItems ?? [] }
    /// 列出來的題號：修正中的題目不列（R41.3、design §31.2），題號照紀錄裡的順序，送出時對得上
    private var shownIndexes: [Int] { items.indices.filter { !detail.revisingReviewItems.contains($0) } }
    private var speakerItems: [(idx: Int, suggestion: SpeakerNaming.Suggestion)] {
        detail.speakerSuggestions.sorted { $0.key < $1.key }.map { ($0.key, $0.value) }
    }

    var body: some View {
        if detail.notes == nil && speakerItems.isEmpty {
            NotesPlaceholder(detail: detail)
        } else if shownIndexes.isEmpty && speakerItems.isEmpty {
            ReadingColumn {
                Label("沒有待確認的項目", systemImage: "checkmark.circle.fill")
                    .foregroundStyle(Color.celadon)
                Text("會議紀錄裡推測出來的人名、專有名詞、負責人和期限，都已經確認過了。")
                    .foregroundStyle(.secondary)
            }
        } else if let draft = model.reviewDraft, draft.meetingId == detail.meeting.id {
            content(draft)
        }
    }

    private func content(_ draft: ReviewDraft) -> some View {
        VStack(spacing: 0) {
            if embedded {
                VStack(alignment: .leading, spacing: 18) { rows(draft) }
            } else {
                ReadingColumn { rows(draft) }
            }
            Divider().padding(.vertical, embedded ? 8 : 0)
            HStack(spacing: 12) {
                Text(footnote)
                    .contentFont(.callout)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer()
                Button(draft.submitTitle) { model.submitReviewDraft() }
                    .buttonStyle(SheetPillButtonStyle(.primary, compact: true))
                    .disabled(!draft.hasSomethingToSubmit || model.detailStatus?.isActive == true)
                    // 停用時寫原因（R160.7）
                    .help(model.detailStatus?.isActive == true ? String(localized: "正在處理這場會議，完成後才能送出")
                          : draft.hasSomethingToSubmit ? "" : String(localized: "先回答至少一題"))
            }
            .pageColumn(padding: embedded ? 0 : 32, maxWidth: embedded ? .infinity : PageColumn.maxWidth)
            .padding(.vertical, embedded ? 0 : 12)
        }
    }

    /// 說明、全部略過、說話者的題目、紀錄的題目
    @ViewBuilder private func rows(_ draft: ReviewDraft) -> some View {
        let speakerIdxs = speakerItems.map(\.idx)
        let shown = shownIndexes
        HStack(alignment: .firstTextBaseline, spacing: 12) {
            Text(shown.contains { items[$0].yesNo } || !speakerItems.isEmpty
                 ? "以下是整理時不確定的地方。按「是」「不是」或直接回答就好；看不懂或不重要的可以略過。"
                 : "以下是整理時不確定的地方。直接回答就好；看不懂或不重要的可以略過。")
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
            // 全部略過（R41.5）：還沒回答的都標成略過，已經有回答的不動
            Button("全部略過") { draft.skipAllUnanswered(questions: shown, speakers: speakerIdxs) }
                .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                .disabled(!draft.hasUnanswered(questions: shown, speakers: speakerIdxs))
                .help("還沒回答的題目都標成略過，送出後直接移除")
        }
        ForEach(speakerItems, id: \.idx) { item in
            speakerRow(item.idx, item.suggestion, draft: draft)
        }
        ForEach(draft.rows(shown)) { row in
            ReviewQuestionRow(index: row.index, number: detail.reviewNumber(row.index), item: items[row.index], language: language, draft: draft)
        }
    }

    /// 說話者的題目（R33.2）：「『說話者 3』是 weiwei 嗎？」，下面是原因；選「不是」可以挑最像的人或打名字，也可以不填
    private func speakerRow(_ idx: Int, _ suggestion: SpeakerNaming.Suggestion, draft: ReviewDraft) -> some View {
        let skipped = draft.speakerSkipped.contains(idx)
        let current = detail.speakers[idx] ?? ""
        let question = language.format(zh: "「%@」是%@嗎？", en: "Is “%@” %@?", ja: "「%@」は%@ですか？",
                                       current, suggestion.name)  // l10n-skip：會議語言的題目
        let choice = YesNoAnswer(draft.speakerAnswers[idx] ?? "", language: language) ?? YesNoAnswer(isYes: nil)
        let others = (detail.speakerCandidates[idx] ?? []).filter { $0.caseInsensitiveCompare(suggestion.name) != .orderedSame }
        return VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline, spacing: 10) {
                Image(systemName: "person.crop.circle.badge.questionmark")
                    .foregroundStyle(Color.speaker(idx))
                    .frame(width: 12)
                Text(question).meetingText()
                    .textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
                    .foregroundStyle(skipped ? .secondary : .primary)
                    .strikethrough(skipped)
                // 略過的題目收成一行（R41.5）：只留題目和「取消略過」
                if skipped {
                    Spacer(minLength: 0)
                    SkipButton(skipped: true) { draft.speakerSkipped.remove(idx) }
                }
            }
            if !skipped {
                if !suggestion.reason.isEmpty || !suggestion.time.isEmpty {
                    HStack(alignment: .firstTextBaseline, spacing: 6) {
                        if !suggestion.time.isEmpty { TimeButton(time: suggestion.time) }
                        Text(suggestion.reason).meetingText()
                            .contentFont(.callout)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    .padding(.leading, 22)
                }
                HStack(spacing: 12) {
                    YesNoPicker(choice: choice, language: language, disabled: false) { draft.speakerAnswers[idx] = $0 }
                    Spacer()
                    SkipButton(skipped: false) { draft.speakerSkipped.insert(idx) }
                }
                .padding(.leading, 22)
                if choice.isYes == false {
                    HStack(spacing: 10) {
                        if !others.isEmpty {
                            // 自己畫的選單（R105.5、design §79）
                            FloatingMenuDropdown(String(localized: "是…"), bordered: true) {
                                others.map { name in
                                    .action(name) { draft.speakerAnswers[idx] = YesNoAnswer(isYes: false, correction: name).text(language) }
                                }
                            }
                        }
                        TextField("是誰？（可以不填）", text: Binding(get: { choice.correction }, set: { text in
                            draft.speakerAnswers[idx] = YesNoAnswer(isYes: false, correction: text).text(language)
                        }))
                        .textFieldStyle(.sheetCompact)
                    }
                    .padding(.leading, 22)
                }
            }
        }
    }

    private var language: MeetingLanguage { detail.meeting.meetingLanguage }

    private var footnote: String {
        let provider = AppSettings.provider == .none ? "LLM" : AppSettings.provider.label
        let speakers = String(localized: "說話者的題目不會送給整理工具，送出後直接換名字。")
        guard !items.isEmpty else { return speakers }
        // 整理工具的名字放括號裡：公司的伺服器叫「公司」，直接接在句子中間會變成「交給 公司 依答案…」。
        // 回答「是」跟略過一樣直接移除、不送整理工具（R41.4）：有是非題時要講清楚，不然會以為沒有修正（GitHub #52）
        let notes = items.contains(where: \.yesNo)
            ? String(localized: "打字的回答、「不是」加上正確答案會交給整理工具（\(provider)）修正會議紀錄；回答「是」和略過的題目直接移除，不用等。改錯了可以按「編輯」旁的「復原上一版」。")
            : String(localized: "有回答的題目會交給整理工具（\(provider)）依答案修正會議紀錄；略過的題目直接移除。改錯了可以按「編輯」旁的「復原上一版」。")
        return speakerItems.isEmpty ? notes : notes + " " + speakers
    }
}

/// 一題待確認（design §31.2）：待確認分頁和紀錄旁的就地回答共用。
/// 是非題（R32）給「是」「不是」，選了「不是」才要填正確的答案；舊的草稿認不出來時照舊用輸入框
struct ReviewQuestionRow: View {
    let index: Int
    /// 畫面上的題號（修正中的題目不算，`MeetingDetail.reviewNumber`）
    let number: Int
    let item: MeetingNotes.ReviewItem
    let language: MeetingLanguage
    let draft: ReviewDraft

    var body: some View {
        let isDismissed = draft.dismissed.contains(index)
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline, spacing: 10) {
                Text("\(number)")
                    .contentFont(.callout, weight: .semibold, monospacedDigit: true)
                    .foregroundStyle(Color.signal)
                TimeButton(time: item.time)
                Text(item.question).meetingText()
                    .textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
                    .foregroundStyle(isDismissed ? .secondary : .primary)
                    .strikethrough(isDismissed)
                // 略過的題目收成一行（R41.5）：只留題號、時間點、題目和「取消略過」
                if isDismissed {
                    Spacer(minLength: 0)
                    SkipButton(skipped: true) { draft.dismissed.remove(index) }
                }
            }
            if isDismissed {
                EmptyView()
            } else if item.yesNo, let choice = YesNoAnswer(draft.answers[index] ?? "", language: language) {
                HStack(spacing: 12) {
                    YesNoPicker(choice: choice, language: language, disabled: false) { draft.answers[index] = $0 }
                    Spacer()
                    SkipButton(skipped: false) { draft.dismissed.insert(index) }
                }
                .padding(.leading, 22)
                if choice.isYes == false {
                    TextField("正確的是…（可以不填）", text: Binding(get: { choice.correction }, set: { text in
                        draft.answers[index] = YesNoAnswer(isYes: false, correction: text).text(language)
                    }))
                    .textFieldStyle(.sheetCompact)
                    .padding(.leading, 22)
                }
            } else {
                HStack(spacing: 12) {
                    TextField("你的回答", text: Binding(get: { draft.answers[index] ?? "" }, set: { draft.answers[index] = $0 }))
                        .textFieldStyle(.sheetCompact)
                    SkipButton(skipped: false) { draft.dismissed.insert(index) }
                }
                .padding(.leading, 22)
            }
        }
    }
}

/// 「略過」「取消略過」（R41.5）：不用勾選框，按了那題收成一行
struct SkipButton: View {
    let skipped: Bool
    let action: () -> Void

    var body: some View {
        Button(skipped ? "取消略過" : "略過", action: action)
            .buttonStyle(.borderless)
            .foregroundStyle(.secondary)
            .fixedSize()
    }
}

/// 是非題的「是」「不是」（design §27）：選了「是」就清掉填過的答案
struct YesNoPicker: View {
    let choice: YesNoAnswer
    let language: MeetingLanguage
    let disabled: Bool
    let set: (String) -> Void

    var body: some View {
        QuietSegmentedPicker(name: String(localized: "回答"), options: [(Bool?.some(true), String(localized: "是")), (Bool?.some(false), String(localized: "不是"))],
                             selection: Binding(get: { choice.isYes }, set: { yes in
            set(YesNoAnswer(isYes: yes, correction: yes == false ? choice.correction : "").text(language))
        }))
        .disabled(disabled)
    }
}

/// 是非題的回答（design §27）：存成會議語言的文字，就是草稿和送給校稿的回答。
/// 「是」→ 是／Yes／はい；「不是」→ 不是／No／いいえ；不是而且填了答案 →「不是，答案」「No, 答案」「いいえ、答案」
struct YesNoAnswer: Equatable {
    /// nil：還沒選
    var isYes: Bool?
    var correction = ""

    init(isYes: Bool?, correction: String = "") {
        self.isYes = isYes
        self.correction = correction
    }

    /// 從存起來的文字認回來；空字串是還沒選，認不出來的（例如舊的草稿）回傳 nil
    init?(_ text: String, language: MeetingLanguage) {
        let yes = Self.yes(language), no = Self.no(language), separator = Self.separator(language)
        if text.isEmpty {
            self.init(isYes: nil)
        } else if text == yes {
            self.init(isYes: true)
        } else if text == no {
            self.init(isYes: false)
        } else if text.hasPrefix(no + separator) {
            self.init(isYes: false, correction: String(text.dropFirst(no.count + separator.count)))
        } else {
            return nil
        }
    }

    func text(_ language: MeetingLanguage) -> String {
        switch isYes {
        case nil: return ""
        case true?: return Self.yes(language)
        case false?: return correction.isEmpty ? Self.no(language) : Self.no(language) + Self.separator(language) + correction
        }
    }

    private static func yes(_ l: MeetingLanguage) -> String { l.text(zh: "是", en: "Yes", ja: "はい") }
    private static func no(_ l: MeetingLanguage) -> String { l.text(zh: "不是", en: "No", ja: "いいえ") }
    private static func separator(_ l: MeetingLanguage) -> String { l.text(zh: "，", en: ", ", ja: "、") }
}
