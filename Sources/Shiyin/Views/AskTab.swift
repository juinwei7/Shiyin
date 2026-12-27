import SwiftUI

/// 對這場會議提問（design §21.8、R19.6）：回答附上錄音時間點，點了跳過去；問答紀錄留在會議裡
struct AskTab: View {
    @Environment(AppModel.self) private var model
    @Environment(\.snapshotMode) private var snapshotMode
    let detail: MeetingDetail
    @State private var question = ""
    @State private var follow = AskFollow()

    /// 正在問這場：會議頁問的，或錄音中問、停止錄音後才回來的（design §129.1）
    private var asking: Bool { model.asking == .meeting(detail.meeting.id!) || model.asking == .live(detail.meeting.id!) }

    var body: some View {
        VStack(spacing: 0) {
            if snapshotMode {
                // 截圖畫不出 ScrollView 的內容（DEBUG 的 snapshot），直接排出來
                list(nil)
                Spacer(minLength: 0)
            } else {
                ScrollViewReader { proxy in
                    ScrollView { list(proxy) }
                        .onChange(of: model.meetingQuestions.count) { old, new in
                            // 新的一題存好時捲到它（刪除一題時不捲）
                            if new > old, let last = model.meetingQuestions.last?.id { withAnimation { proxy.scrollTo(last, anchor: .top) } }
                        }
                        .followingAsk(follow, asking: asking && model.askStream.request?.replacing == nil, proxy: proxy)
                }
            }
            Divider()
            AskInputBar(question: $question, placeholder: String(localized: "問這場會議，例如：誰負責寄信的部分？"),
                        busy: model.asking != nil, onClear: model.meetingQuestions.isEmpty ? nil : {
                            model.confirmClearQuestions(meetingId: detail.meeting.id, count: model.meetingQuestions.count)
                        }) {
                model.askMeeting(question)
                question = ""
            }
        }
        .onAppear {
            model.loadMeetingQuestions(detail.meeting.id!)
            question = model.askDrafts[detail.meeting.id!] ?? ""
            restoreQuestion()
        }
        .onChange(of: question) { _, text in model.askDrafts[detail.meeting.id!] = text }
        .onChange(of: model.askRestore) { _, _ in restoreQuestion() }
        .onDisappear {
            model.clearAskFailure(.meeting(detail.meeting.id!))
            model.clearAskFailure(.live(detail.meeting.id!))
        }
    }

    /// 還沒出字就停止的那一題：問題放回輸入框（R161.3）
    private func restoreQuestion() {
        // 這場的；錄音中問的那題在停止錄音後、還沒出字就按了停止（會議頁的卡片），也放回這裡
        let id = detail.meeting.id!
        guard let restore = model.askRestore, restore.target == .meeting(id) || restore.target == .live(id) else { return }
        question = restore.question
        model.askRestore = nil
    }

    /// 這場失敗的那一題（R161.4）：有的話不顯示空白時的介紹（2026-12-15 發版前的 code review）
    private var failure: AskFailure? {
        guard let failure = model.askFailure, failure.request.replacing == nil, let id = detail.meeting.id,
              failure.request.target == .meeting(id) || failure.request.target == .live(id) else { return nil }
        return failure
    }

    private func list(_ proxy: ScrollViewProxy?) -> some View {
        VStack(alignment: .leading, spacing: 18) {
            if model.meetingQuestions.isEmpty && !asking && failure == nil {
                VStack(alignment: .leading, spacing: 10) {
                    Text("問這場會議").font(.songti(18))
                    Text("回答只根據這場會議的會議紀錄和逐字稿，每一點都附上時間，點了就能聽原話。")
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    // 例子做成可以點的問題（R160.10）
                    AskSuggestions(questions: AskSuggestions.forMeeting(detail.notes)) { model.askMeeting($0) }
                }
            }
            ForEach(model.meetingQuestions) { record in
                // 錄音中問的（R154.4）：結論上方一行灰字
                QuestionView(record: record, isLast: record.id == model.meetingQuestions.last?.id, caption: record.liveCaption) { time in
                    seek(time)
                }
                .id(record.id)
            }
            // 新問的那一題（重新回答的畫在原本的位置）、失敗的那一題（R161.1、R161.4）
            if asking, model.askStream.request?.replacing == nil {
                StreamingQuestionView(onCitation: seek, onGrow: { if follow.following { proxy?.scrollTo("asking", anchor: .top) } }).id("asking")
            } else if let failure {
                FailedQuestionView(failure: failure).id("failure")
            }
        }
        .contentFont()   // 文字大小（design §38.5）
        .frame(maxWidth: .infinity, alignment: .leading)
        .pageColumn(padding: 32)
        .padding(.vertical, 20)
    }

    private func seek(_ time: String) {
        if let seconds = TimeFormat.seconds(time) { model.player.seek(to: seconds) }
    }
}

/// 提問的輸入列（單場和所有會議共用）
struct AskInputBar: View {
    @Environment(AppModel.self) private var model
    @Binding var question: String
    let placeholder: String
    let busy: Bool
    var onClear: (() -> Void)?
    let onSubmit: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            if let reason = model.askUnavailableReason {
                Label(reason, systemImage: "exclamationmark.triangle").font(.caption).foregroundStyle(Color.signal)
            }
            HStack(alignment: .bottom, spacing: 10) {
                AskComposer(placeholder: placeholder, text: $question, minLines: 1,
                            canSubmit: !busy && !question.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && model.askUnavailableReason == nil,
                            onSubmit: submit)
                if let onClear {
                    // 自己畫的選單（R105.5）：「⋯」不加圈，同其他地方的「⋯」
                    FloatingMenuDropdown(name: String(localized: "更多"), chevron: false, help: String(localized: "更多"), entries: {
                        [.action(String(localized: "清除問答紀錄…"), icon: "trash", destructive: true, onClear)]
                    }) {
                        Image(systemName: "ellipsis").frame(width: 18, height: 18)
                    }
                    .foregroundStyle(.secondary)
                    .padding(.bottom, 8)
                }
            }
        }
        .pageColumn(padding: 32)   // 跟上面的問答同一欄（design §147）
        .padding(.vertical, 12)
    }

    private func submit() {
        guard !busy, model.askUnavailableReason == nil, !question.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return }
        onSubmit()
    }
}

/// 提問的輸入框（R154.8、design §129.1）：錄音中、會議頁、所有會議共用。輸入框獨佔一行，送出是框內右下角的 ↑；
/// 多行（字多時長到 8 行再捲動），Return 送出、⌥Return 換行
struct AskComposer: View {
    let placeholder: String
    @Binding var text: String
    /// 最少幾行高（錄音中的右欄窄，兩行起）
    var minLines = 1
    let canSubmit: Bool
    var disabled = false
    let onSubmit: () -> Void
    @FocusState private var focused: Bool

    var body: some View {
        HStack(alignment: .bottom, spacing: 8) {
            TextField(placeholder, text: $text, axis: .vertical)
                .textFieldStyle(.plain)
                .lineLimit(minLines...8)
                .focused($focused)
                .focusEffectDisabled()
                .onSubmit { if canSubmit { onSubmit() } }
                .padding(.vertical, 3)
                .disabled(disabled)
            Button { if canSubmit { onSubmit() } } label: {
                Image(systemName: "arrow.up")
                    .font(.system(size: 12, weight: .bold))
                    .foregroundStyle(canSubmit ? Color(nsColor: .windowBackgroundColor) : Color.secondary)
                    .frame(width: 24, height: 24)
                    .background(Circle().fill(canSubmit ? Color.primary : Color.primary.opacity(0.1)))
                    .contentShape(Circle())
            }
            .buttonStyle(.plain)
            .disabled(!canSubmit)
            .help(String(localized: "提問（Return）"))
            .accessibilityLabel(Text("提問"))
        }
        // 框的上下內距少 3 點：一行的時候跟原本的輸入框差不多高（↑ 是 24 點）
        .padding(.vertical, -3)
        .padding(.trailing, -5)
        .sheetFieldBox(focused: focused)
        .opacity(disabled ? 0.55 : 1)
    }
}

/// 一組問答（R139、design §111、§136.5）：問題、回答（AnswerBody）、底列的動作（拷貝、重新回答、⋯）；右鍵同一份選單
struct QuestionView: View {
    @Environment(AppModel.self) private var model
    let record: QuestionRecord
    /// 最新的一題底列一直顯示，其他的滑過才顯示（R161.5）
    var isLast = false
    var meetingTitle: ((Int64) -> String?)? = nil
    /// 結論上方一行灰字：錄音中的「根據即時逐字稿…」、錄完之後的「錄音中問的」（design §129.1）
    var caption: String? = nil
    let onCitation: (String) -> Void
    var onMeetingCitation: ((Int64, String) -> Void)? = nil
    @State private var hovering = false

    var body: some View {
        let answer = record.decoded
        // 正在重新回答這一題：這個位置畫正在回答的卡片（舊的回答先不顯示）
        if let id = record.id, model.askStream.request?.replacing == id {
            StreamingQuestionView(caption: caption, meetingTitle: meetingTitle, onCitation: onCitation, onMeetingCitation: onMeetingCitation)
        } else if let failure = model.askFailure, failure.request.replacing != nil, failure.request.replacing == record.id {
            FailedQuestionView(failure: failure)
        } else {
            VStack(alignment: .leading, spacing: 10) {
                QuestionHeader(question: record.question, caption: caption)
                if let answer {
                    AnswerBody(answer: answer, crossMeeting: record.meetingId == nil, meetingTitle: meetingTitle,
                               onCitation: onCitation, onMeetingCitation: onMeetingCitation)
                }
                QuestionActions(record: record, stopped: answer?.stopped == true, visible: isLast || hovering)
            }
            .questionCard()
            .onSettledHover { hovering = $0 }
            .floatingContextMenu { QuestionActions.entries(record, model: model) }
        }
    }

    /// 回答常用 **粗體**：解析行內的 Markdown。回答到一半時粗體可能還沒寫完（只有開頭的「**」），先補上結尾，不然會看到「**」
    static func markdown(_ text: String) -> AttributedString {
        var text = text
        if text.components(separatedBy: "**").count % 2 == 0 { text += "**" }
        return (try? AttributedString(markdown: text, options: .init(interpretedSyntax: .inlineOnlyPreservingWhitespace))) ?? AttributedString(text)
    }
}

/// 卡片的問題和灰字說明
private struct QuestionHeader: View {
    let question: String
    let caption: String?

    var body: some View {
        Text(question).fontWeight(.semibold).textSelection(.enabled)
        if let caption {
            Text(caption).contentFont(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
    }
}

extension View {
    /// 問答卡片的底（design §111）
    func questionCard() -> some View {
        padding(14)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(Color.secondary.opacity(0.06), in: RoundedRectangle(cornerRadius: 10))
    }
}

/// 回答的內容（R139、R162、design §111、§136.5）：結論、重點（後面接來源的序號）、AI 的建議、來源（跨會議照會議分組）；
/// 問所有會議的最下面是「查了什麼」（R133.1）。正在回答的一半的回答也用這個
struct AnswerBody: View {
    @Environment(AppModel.self) private var model
    let answer: AskPrompt.Answer
    /// 問所有會議的回答：出處照會議分組、最下面「查了什麼」
    let crossMeeting: Bool
    var meetingTitle: ((Int64) -> String?)? = nil
    let onCitation: (String) -> Void
    var onMeetingCitation: ((Int64, String) -> Void)? = nil

    var body: some View {
        let content = AnswerContent(answer, meetingTitle: meetingTitle) { id in model.meetings.first { $0.id == id }?.meeting.meetingDate }
        // 結論
        if !content.conclusion.isEmpty {
            Text(QuestionView.markdown(content.conclusion))
                .textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
                .foregroundStyle(answer.found ? .primary : .secondary)
        }
        if !content.points.isEmpty { pointsView(content) }
        if !content.note.isEmpty {
            Text(QuestionView.markdown(content.note)).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
        }
        if !content.suggestions.isEmpty { suggestionsView(content) }
        if !content.groups.isEmpty { sourcesView(content) }
        // 問所有會議：用哪些詞、哪段期間找到哪幾場（R133.1、R139.4）；沒存關鍵詞的舊問答、單場的提問不顯示
        if crossMeeting, let keywords = answer.keywords, !keywords.isEmpty || answer.dateFrom != nil {
            SearchTrail(keywords: keywords, meetingIds: answer.meetingIds ?? [], dateFrom: answer.dateFrom, dateTo: answer.dateTo)
                .padding(.top, 2)
        }
    }

    /// 重點：「•」、一句話、右邊依據的來源序號（點了同點那個來源）
    private func pointsView(_ content: AnswerContent) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            sectionTitle(String(localized: "重點"))
            ForEach(Array(content.points.enumerated()), id: \.offset) { _, point in
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Text("•").foregroundStyle(.secondary)
                    Text(QuestionView.markdown(point.text)).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
                    Spacer(minLength: 10)
                    HStack(spacing: 2) {
                        ForEach(point.sources, id: \.self) { n in
                            if let source = content.source(n) { numberButton(source) }
                        }
                    }
                }
            }
        }
    }

    /// AI 的建議（R162.1、R162.5）：會議裡沒說過的想法，每條可以單獨拷貝
    private func suggestionsView(_ content: AnswerContent) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            sectionTitle(String(localized: "AI 的建議"))
                .help(String(localized: "這些是 AI 依會議內容提出的想法，不是會議裡說過或決定的事"))
            ForEach(Array(content.suggestions.enumerated()), id: \.offset) { _, suggestion in
                SuggestionRow(text: suggestion)
            }
        }
    }

    private func numberButton(_ source: AnswerContent.Source) -> some View {
        Button { open(source) } label: { Text(AnswerContent.circled(source.number)).monospacedDigit() }
            .buttonStyle(.plain)
            .foregroundStyle(.secondary)
            .help(source.citation.time.isEmpty ? String(localized: "出自這場會議的參考文件") : String(localized: "從 \(source.citation.time) 開始"))
    }

    /// 來源：跨會議照會議分組（會議名字和日期，點了打開那場），下面每個「① 時間 原文」，點了跳到那一刻
    private func sourcesView(_ content: AnswerContent) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            sectionTitle(String(localized: "來源"))
            ForEach(content.groups) { group in
                VStack(alignment: .leading, spacing: 4) {
                    if let id = group.meetingId { groupHeader(id: id, group: group) }
                    ForEach(group.sources, id: \.number) { source in sourceRow(source, indented: group.meetingId != nil) }
                }
            }
        }
        .contentFont(.callout)
        .foregroundStyle(.secondary)
    }

    private func groupHeader(id: Int64, group: AnswerContent.Group) -> some View {
        Button { model.openSearchedMeeting(id) } label: {
            HStack(spacing: 0) {
                Text(group.title).foregroundStyle(.primary).lineLimit(1).meetingText()
                if !group.date.isEmpty { Text(" · \(group.date)").monospacedDigit() }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help("打開這場會議")
    }

    private func sourceRow(_ source: AnswerContent.Source, indented: Bool) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            if source.citation.time.isEmpty {
                // 參考文件的出處（design §39.3）：沒有錄音的時間點，quote 開頭寫了文件名稱和頁數
                Label(AnswerContent.circled(source.number), systemImage: "paperclip")
                    .labelStyle(.titleAndIcon)
                    .help("出自這場會議的參考文件")
            } else {
                Button { open(source) } label: { Text("\(AnswerContent.circled(source.number)) \(source.citation.time)").monospacedDigit() }
                    .buttonStyle(.plain)
                    .help(source.citation.meetingId == nil ? String(localized: "從 \(source.citation.time) 開始播放")
                                                          : String(localized: "打開這場會議，從 \(source.citation.time) 開始"))
            }
            Text(source.citation.quote).lineLimit(2).meetingText()
        }
        .padding(.leading, indented ? 12 : 0)
    }

    private func sectionTitle(_ title: String) -> some View {
        Text(title).contentFont(.callout).foregroundStyle(.secondary).padding(.top, 2)
    }

    private func open(_ source: AnswerContent.Source) {
        guard !source.citation.time.isEmpty else { return }
        if let id = source.citation.meetingId, let onMeetingCitation { onMeetingCitation(id, source.citation.time) }
        else { onCitation(source.citation.time) }
    }
}

/// AI 的一條建議：灰色燈泡、字、右邊拷貝這一條（按了換打勾 1.5 秒）
private struct SuggestionRow: View {
    @Environment(AppModel.self) private var model
    let text: String
    @State private var copied = false

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Image(systemName: "lightbulb").font(.system(size: 11, weight: .light)).foregroundStyle(.secondary)
                .accessibilityHidden(true)
            Text(QuestionView.markdown(text)).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 10)
            QuietIconButton(systemImage: copied ? "checkmark" : "doc.on.doc", label: String(localized: "拷貝這一條建議"), size: 11) {
                model.copyText(String(QuestionView.markdown(text).characters))
                copied = true
                Task { @MainActor in
                    try? await Task.sleep(for: .seconds(1.5))
                    copied = false
                }
            }
            .padding(.vertical, -4)   // 按鈕比字高，不要把這一列撐得比重點的列高
        }
    }
}

/// 卡片底列（R161.5）：停止過的寫「已停止」，再來拷貝回答、重新回答、「⋯」；看不到時透明、位置留著
struct QuestionActions: View {
    @Environment(AppModel.self) private var model
    let record: QuestionRecord
    let stopped: Bool
    let visible: Bool
    @State private var copied = false

    var body: some View {
        let blocked = model.questionActionBlocked
        HStack(spacing: 2) {
            if stopped {
                Text("已停止").contentFont(.caption).foregroundStyle(.secondary).padding(.trailing, 6)
            }
            Group {
                QuietIconButton(systemImage: copied ? "checkmark" : "doc.on.doc", label: String(localized: "拷貝回答"), size: 13) {
                    model.copyAnswer(record)
                    copied = true
                    Task { @MainActor in
                        try? await Task.sleep(for: .seconds(1.5))
                        copied = false
                    }
                }
                QuietIconButton(systemImage: "arrow.clockwise", label: String(localized: "重新回答"), help: blocked ?? String(localized: "重新回答"),
                                size: 13) { model.reanswer(record) }
                    .disabled(blocked != nil)
                FloatingMenuDropdown(name: String(localized: "更多"), chevron: false, help: String(localized: "更多"), entries: {
                    Self.entries(record, model: model)
                }) {
                    Image(systemName: "ellipsis").font(.system(size: 13, weight: .light)).frame(width: 24, height: 24)
                }
                .foregroundStyle(.secondary)
            }
            .opacity(visible ? 1 : 0)
            .allowsHitTesting(visible)
            .accessibilityHidden(!visible)
        }
        .padding(.top, -2)
    }

    /// 「⋯」和右鍵同一份（R100）
    static func entries(_ record: QuestionRecord, model: AppModel) -> [MenuEntry] {
        let blocked = model.questionActionBlocked
        return [
            .action(String(localized: "拷貝回答"), icon: "doc.on.doc") { model.copyAnswer(record) },
            .action(String(localized: "拷貝問題"), icon: "text.quote") { model.copyText(record.question) },
            .action(String(localized: "重新回答"), icon: "arrow.clockwise", enabled: blocked == nil, help: blocked) { model.reanswer(record) },
            .divider,
            .action(String(localized: "刪除這一題"), icon: "trash", destructive: true) { model.deleteQuestion(record) },
        ]
    }
}

/// 正在回答的卡片（R161.1、R161.2、design §136.5）：問題、一半的回答、底列的進度和「停止」。只有這一塊讀 askStream，出字時清單不重排
struct StreamingQuestionView: View {
    @Environment(AppModel.self) private var model
    var caption: String? = nil
    var meetingTitle: ((Int64) -> String?)? = nil
    var onCitation: (String) -> Void = { _ in }
    var onMeetingCitation: ((Int64, String) -> Void)? = nil
    /// 一半的回答變長時（清單跟著捲，AskFollow）
    var onGrow: (() -> Void)? = nil

    var body: some View {
        #if DEBUG
        let _ = DebugMetrics.bump("streamingQuestionBody")
        #endif
        if let request = model.askStream.request {
            VStack(alignment: .leading, spacing: 10) {
                QuestionHeader(question: request.question, caption: caption)
                if let draft = model.askStream.draft {
                    AnswerBody(answer: draft, crossMeeting: request.target == .all, meetingTitle: meetingTitle,
                               onCitation: onCitation, onMeetingCitation: onMeetingCitation)
                }
                AskingStatus(request: request, writing: model.askStream.draft != nil)
            }
            .questionCard()
            .onChange(of: model.askStream.draft) { _, _ in onGrow?() }
        }
    }
}

/// 回答出字時清單要不要跟著捲（design §136.5）：開始問時跟，使用者自己捲動過就不跟。不是 @Observable，改它不會讓畫面重算
final class AskFollow {
    var following = true
}

extension View {
    /// 正在回答的卡片出字時跟著捲：卡片頂端捲到畫面最上面為止（還不夠高時捲到最下面）；使用者捲動過就不跟
    func followingAsk(_ follow: AskFollow, asking: Bool, proxy: ScrollViewProxy) -> some View {
        onScrollPhaseChange { _, phase in
            if phase == .interacting { follow.following = false }
        }
        .onChange(of: asking) { _, now in
            guard now else { return }
            follow.following = true
            withAnimation { proxy.scrollTo("asking", anchor: .top) }
        }
    }
}

/// 正在回答的那一行（R161.2）：小的轉圈、正在做什麼和秒數、「停止」
private struct AskingStatus: View {
    @Environment(AppModel.self) private var model
    let request: AskRequest
    /// 已經出字：只寫「正在回答…」
    let writing: Bool

    var body: some View {
        HStack(alignment: .center, spacing: 8) {
            ProgressView().controlSize(.small)
            if writing {
                Text("正在回答…").foregroundStyle(.secondary)
            } else {
                // 還沒出字：寫正在做什麼和等了幾秒（第 2 秒起才寫秒數）
                TimelineView(.periodic(from: request.startedAt, by: 1)) { context in
                    let seconds = Int(context.date.timeIntervalSince(request.startedAt))
                    Text(seconds >= 2 ? phase + String(localized: "（\(seconds) 秒）") : phase)
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            Spacer(minLength: 8)
            Button("停止") { model.stopAsk() }
                .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                .help(writing ? String(localized: "停止回答，已經出現的內容會留下來") : String(localized: "停止回答"))
        }
        .contentFont(.callout)
    }

    private var phase: String {
        let tool = request.provider.shortLabel
        // 問所有會議問到哪一步（R133.2）
        if request.target == .all {
            if case .answering(let keywords, let count) = model.askPhase {
                return count == 0 ? String(localized: "用\(SearchTrail.wordList(keywords))找過，沒有相關的會議")
                    : String(localized: "用\(SearchTrail.wordList(keywords))找到 \(count) 場會議，正在用 \(tool) 整理回答…")
            }
            return String(localized: "正在想要找什麼…")
        }
        return String(localized: "正在用 \(tool) 回答…")
    }
}

/// 回答失敗的那一題（R161.4）：問題、原因、「重試」
struct FailedQuestionView: View {
    @Environment(AppModel.self) private var model
    let failure: AskFailure

    var body: some View {
        let blocked = model.questionActionBlocked
        VStack(alignment: .leading, spacing: 10) {
            Text(failure.request.question).fontWeight(.semibold).textSelection(.enabled)
            Label(failure.message, systemImage: "exclamationmark.triangle")
                .contentFont(.callout)
                .foregroundStyle(Color.signal)
                .textSelection(.enabled)
                .fixedSize(horizontal: false, vertical: true)
            HStack {
                Button("重試") { model.retryAsk() }
                    .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                    .disabled(blocked != nil)
                    .help(blocked ?? String(localized: "再問一次"))
                Spacer()
            }
        }
        .questionCard()
    }
}

/// 畫面上的回答（design §111）：結論、重點、照會議分組的來源。舊的存檔（沒有 points）從 answer 切出「- 」列點；
/// 回答裡的「【會議 N】」換成那場的標題（R139.2、R139.6）
struct AnswerContent {
    struct Point { var text: String; var sources: [Int] }
    struct Source { var number: Int; var citation: AskPrompt.Citation }
    struct Group: Identifiable {
        var meetingId: Int64?
        var title: String
        var date: String
        var sources: [Source]
        var id: String { meetingId.map(String.init) ?? "-" }
    }

    var conclusion: String
    var points: [Point]
    /// 舊的存檔裡列點後面的字（例如「要更精確的日期請再問一次」），放在重點下面
    var note = ""
    /// AI 的建議（R162.1）
    var suggestions: [String] = []
    var groups: [Group]
    private var byNumber: [Int: Source]

    init(_ answer: AskPrompt.Answer, meetingTitle: ((Int64) -> String?)?, meetingDate: @escaping (Int64) -> String? = { _ in nil }) {
        let titles: (Int64) -> String? = { id in meetingTitle?(id) }
        if let points = answer.points {
            conclusion = Self.replacingMeetingNumbers(answer.answer, titles: titles)
            self.points = points.map { Point(text: Self.replacingMeetingNumbers($0.text, titles: titles), sources: $0.sources) }
        } else {
            // 舊的存檔：「- 」「• 」「* 」開頭的行是列點，其他是結論
            var lines: [String] = [], after: [String] = [], bullets: [Point] = []
            for line in answer.answer.components(separatedBy: "\n") {
                let trimmed = line.trimmingCharacters(in: .whitespaces)
                if let marker = ["- ", "• ", "* ", "・"].first(where: { trimmed.hasPrefix($0) }) {
                    bullets.append(Point(text: Self.replacingMeetingNumbers(String(trimmed.dropFirst(marker.count)), titles: titles), sources: []))
                } else if !trimmed.isEmpty {
                    if bullets.isEmpty { lines.append(trimmed) } else { after.append(trimmed) }
                }
            }
            conclusion = Self.replacingMeetingNumbers(lines.joined(separator: "\n"), titles: titles)
            points = bullets
            note = Self.replacingMeetingNumbers(after.joined(separator: "\n"), titles: titles)
        }
        suggestions = (answer.suggestions ?? []).map { Self.replacingMeetingNumbers($0, titles: titles) }
        // 同一段原文只列一次（新的存檔 validate 已經去重；舊的在這裡去）
        var seen: [AskPrompt.Citation] = []
        var groups: [Group] = []
        var byNumber: [Int: Source] = [:]
        for citation in answer.citations where !seen.contains(citation) {
            seen.append(citation)
            let source = Source(number: seen.count, citation: citation)
            byNumber[source.number] = source
            if let i = groups.firstIndex(where: { $0.meetingId == citation.meetingId }) {
                groups[i].sources.append(source)
            } else {
                let id = citation.meetingId
                groups.append(Group(meetingId: id, title: id.flatMap(titles) ?? String(localized: "會議"),
                                    date: id.flatMap(meetingDate) ?? "",
                                    sources: [source]))
            }
        }
        self.groups = groups
        self.byNumber = byNumber
    }

    func source(_ n: Int) -> Source? { byNumber[n] }

    /// 拷貝回答的純文字（R161.5、design §136.4）：結論；重點；AI 的建議；來源（跨會議每組前面一行標題和日期）。沒有的段落不寫
    var plainText: String {
        func plain(_ text: String) -> String { String(QuestionView.markdown(text).characters) }
        var parts: [String] = []
        if !conclusion.isEmpty { parts.append(plain(conclusion)) }
        if !points.isEmpty {
            parts.append(([String(localized: "重點")] + points.map { point in
                "• " + plain(point.text) + (point.sources.isEmpty ? "" : " " + point.sources.map(Self.circled).joined())
            }).joined(separator: "\n"))
        }
        if !note.isEmpty { parts.append(plain(note)) }
        if !suggestions.isEmpty { parts.append(([String(localized: "AI 的建議")] + suggestions.map { "• " + plain($0) }).joined(separator: "\n")) }
        if !groups.isEmpty {
            var lines = [String(localized: "來源")]
            for group in groups {
                if group.meetingId != nil {
                    lines.append(group.date.isEmpty ? group.title : group.title + MeetingLanguage.ui(zh: "（\(group.date)）", en: " (\(group.date))"))
                }
                for source in group.sources {
                    let time = source.citation.time.isEmpty ? "" : source.citation.time + " "
                    lines.append("\(Self.circled(source.number)) \(time)\(source.citation.quote)")
                }
            }
            parts.append(lines.joined(separator: "\n"))
        }
        return parts.joined(separator: "\n\n")
    }

    /// ①～⑳，21 以上寫 (21)
    static func circled(_ n: Int) -> String {
        guard (1...20).contains(n), let scalar = Unicode.Scalar(0x2460 + n - 1) else { return "(\(n))" }
        return String(Character(scalar))
    }

    /// 「【會議 74】」「[Meeting 74]」「【会議 74】」：後面已經接著那場的標題就拿掉，不然換成標題；找不到標題的不動
    static func replacingMeetingNumbers(_ text: String, titles: (Int64) -> String?) -> String {
        guard let regex = try? NSRegularExpression(pattern: #"【會議\s*(\d+)】|【会議\s*(\d+)】|【会议\s*(\d+)】|\[Meeting\s*(\d+)\]"#) else { return text }   // l10n-skip
        var result = text
        for match in regex.matches(in: text, range: NSRange(text.startIndex..., in: text)).reversed() {
            guard let whole = Range(match.range, in: result) else { continue }
            let digits = (1..<match.numberOfRanges).compactMap { Range(match.range(at: $0), in: result).map { String(result[$0]) } }.first
            guard let digits, let id = Int64(digits), let title = titles(id) else { continue }
            let after = result[whole.upperBound...].trimmingCharacters(in: .whitespaces)
            let replacement = after.hasPrefix(String(title.prefix(8))) ? "" : MeetingLanguage.ui(zh: "「\(title)」", en: "“\(title)”")
            result.replaceSubrange(whole, with: replacement)
            if replacement.isEmpty, result[whole.lowerBound...].hasPrefix(" ") { result.remove(at: whole.lowerBound) }
        }
        return result
    }
}

/// 問所有會議的回答上方（R133.1、design §107）：用哪些詞找到幾場會議；點「N 場會議」展開清單，點一場打開它。
/// 已經刪掉、在垃圾桶的不算
struct SearchTrail: View {
    @Environment(AppModel.self) private var model
    let keywords: [String]
    let meetingIds: [Int64]
    /// 照問題裡的時間範圍找的那段期間（R139.3）
    var dateFrom: String? = nil
    var dateTo: String? = nil
    @State private var expanded = false

    /// 「2026-11-16～2026-11-22 和「A」「B」」：日期範圍接關鍵詞
    private var basis: String {
        let range = dateFrom.map { from in dateTo.map { from == $0 ? from : "\(from)～\($0)" } ?? from }   // l10n-skip
        let words = keywords.isEmpty ? nil : Self.wordList(keywords)
        // 中文的日期前後空一格（「用 2026-11-16～2026-11-22 和「A」」），英文不用
        return [range.map { MeetingLanguage.ui(zh: " \($0) ", en: $0) }, words].compactMap { $0 }.joined(separator: MeetingLanguage.ui(zh: "和", en: " and "))
    }

    /// 「A」「B」（英文 “A”, “B”）；最多列 5 個，多的寫「等 N 個詞」
    static func wordList(_ keywords: [String]) -> String {
        let shown = keywords.prefix(5).map { MeetingLanguage.ui(zh: "「\($0)」", en: "“\($0)”") }
            .joined(separator: MeetingLanguage.ui(zh: "", en: ", "))
        return keywords.count > 5 ? shown + String(localized: "等 \(keywords.count) 個詞") : shown
    }

    var body: some View {
        let rows = meetingIds.compactMap { id in model.meetings.first { $0.id == id } }
        VStack(alignment: .leading, spacing: 6) {
            if rows.isEmpty {
                // 當時找到的會議後來都刪掉了，不要寫成沒找到
                Text(meetingIds.isEmpty ? String(localized: "用\(basis)找過，沒有相關的會議")
                     : String(localized: "用\(basis)找到的會議都已經刪除"))
            } else {
                HStack(alignment: .firstTextBaseline, spacing: 4) {
                    Text("用\(basis)找到")
                    Button {
                        withAnimation(.easeInOut(duration: 0.15)) { expanded.toggle() }
                    } label: {
                        HStack(spacing: 3) {
                            Text("\(rows.count) 場會議").underline()
                            Image(systemName: expanded ? "chevron.up" : "chevron.down").font(.system(size: 9, weight: .semibold))
                        }
                    }
                    .buttonStyle(.plain)
                    .help(expanded ? String(localized: "收起") : String(localized: "列出這幾場會議"))
                    .accessibilityValue(expanded ? String(localized: "已展開") : String(localized: "已收起"))
                }
                if expanded {
                    VStack(alignment: .leading, spacing: 4) {
                        ForEach(rows) { row in
                            Button { model.openSearchedMeeting(row.id) } label: {
                                HStack(spacing: 10) {
                                    Text(row.meeting.meetingDate).monospacedDigit()
                                    Text(row.meeting.displayTitle).foregroundStyle(.primary).lineLimit(1).meetingText()
                                }
                                .contentShape(Rectangle())
                            }
                            .buttonStyle(.plain)
                            .help("打開這場會議")
                        }
                    }
                    .padding(.leading, 12)
                }
            }
        }
        .contentFont(.callout)
        .foregroundStyle(.secondary)
        .fixedSize(horizontal: false, vertical: true)
    }
}

/// 問所有會議（design §21.8）：獨立的視窗，可以一邊看會議一邊問；出處點了打開那場會議
struct AskAllView: View {
    @Environment(AppModel.self) private var model
    @State private var question = ""
    @State private var scope: AskScope = .all
    @State private var follow = AskFollow()

    private var page: some View {
        VStack(spacing: 0) {
            HStack {
                Text("問所有會議").font(.songti(20))
                Spacer()
                // 範圍（R139.4）：不用青瓷綠的分段控制
                Text("範圍").foregroundStyle(.secondary)
                QuietSegmentedPicker(options: AskScope.allCases.filter { $0 != .folder || model.folderFilter != nil }.map { ($0, $0.label) },
                                     selection: $scope)
                    .accessibilityLabel(Text("範圍"))
            }
            .pageColumn(padding: 24)   // 視窗拉得很寬時同主視窗的內容欄（design §147）
            .padding(.vertical, 14)
            Divider()
            ScrollViewReader { proxy in
                ScrollView {
                    VStack(alignment: .leading, spacing: 18) {
                        if model.allQuestions.isEmpty && model.asking != .all && !(model.askFailure.map { $0.request.replacing == nil && $0.request.target == .all } ?? false) {
                            Text("拾音會先找出相關的會議片段，再請整理工具回答，回答附上是哪一場會議、哪個時間點。")
                                .foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                            // 例子做成可以點的問題（R160.10）
                            AskSuggestions(questions: AskSuggestions.forAll) { model.askAll($0, scope: scope) }
                        }
                        ForEach(model.allQuestions) { record in
                            QuestionView(record: record, isLast: record.id == model.allQuestions.last?.id, meetingTitle: meetingTitle,
                                         onCitation: { _ in }, onMeetingCitation: openCitation)
                            .id(record.id)
                        }
                        // 新問的那一題（重新回答的畫在原本的位置）、失敗的那一題（R161.1、R161.4）
                        if model.asking == .all, model.askStream.request?.replacing == nil {
                            StreamingQuestionView(meetingTitle: meetingTitle, onMeetingCitation: openCitation,
                                                  onGrow: { if follow.following { proxy.scrollTo("asking", anchor: .top) } }).id("asking")
                        } else if let failure = model.askFailure, failure.request.replacing == nil, failure.request.target == .all {
                            FailedQuestionView(failure: failure).id("failure")
                        }
                    }
                    .contentFont()   // 文字大小（design §38.5）
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .pageColumn(padding: 24)
                    .padding(.vertical, 24)
                }
                .onChange(of: model.allQuestions.count) { old, new in
                    if new > old, let last = model.allQuestions.last?.id { withAnimation { proxy.scrollTo(last, anchor: .top) } }
                }
                .followingAsk(follow, asking: model.asking == .all && model.askStream.request?.replacing == nil, proxy: proxy)
            }
            Divider()
            AskInputBar(question: $question, placeholder: String(localized: "問所有會議，例如：寄信的機制最後怎麼決定的？"),
                        busy: model.asking != nil, onClear: model.allQuestions.isEmpty ? nil : {
                            model.confirmClearQuestions(meetingId: nil, count: model.allQuestions.count)
                        }) {
                model.askAll(question, scope: scope)
                question = ""
            }
        }
    }

    var body: some View {
        // 給多大就多大（同主視窗右邊那一欄）：內容欄左邊的空白跟著視窗的寬度變，不能讓它算進視窗的最小寬度，
        // 不然視窗拉得很寬之後一次縮很多（並排到窄的一格）會被擋在半路
        ColumnFill { page }
        .frame(minWidth: 560, minHeight: 480)
        .pageWidthSource()
        .contentTextScale()
        .onAppear {
            model.loadAllQuestions()
            question = model.askDrafts[0] ?? ""
            restoreQuestion()
        }
        .onChange(of: question) { _, text in model.askDrafts[0] = text }
        .onChange(of: model.askRestore) { _, _ in restoreQuestion() }
        .onDisappear { model.clearAskFailure(.all) }
    }

    private func meetingTitle(_ id: Int64) -> String? { model.meetings.first { $0.id == id }?.meeting.displayTitle }
    private func openCitation(_ id: Int64, _ time: String) { model.openCitation(meetingId: id, time: time) }

    /// 還沒出字就停止的那一題：問題放回輸入框（R161.3）
    private func restoreQuestion() {
        guard let restore = model.askRestore, restore.target == .all else { return }
        question = restore.question
        model.askRestore = nil
    }
}


/// 提問頁空白時可以點的例子（R160.10、design §135.4）：點了直接問
struct AskSuggestions: View {
    @Environment(AppModel.self) private var model
    let questions: [String]
    let ask: (String) -> Void

    var body: some View {
        FlowLayout(spacing: 8) {
            ForEach(questions, id: \.self) { question in
                // 同「提問」按鈕：整理工具不能用、正在回答時停用並寫原因（R160.7）
                let blocked = model.askUnavailableReason ?? (model.asking != nil ? String(localized: "正在回答上一個問題") : nil)
                Button(question) { ask(question) }
                    .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                    .disabled(blocked != nil)
                    .help(blocked ?? String(localized: "問這一題"))
            }
        }
    }

    /// 這場會議：依紀錄裡有的段落挑，最多 3 個
    static func forMeeting(_ notes: MeetingNotes?) -> [String] {
        var list = [String(localized: "這場會議的重點是什麼？")]
        if notes?.actionItems.isEmpty == false { list.append(String(localized: "誰負責什麼？期限是哪一天？")) }
        if notes?.decisions.isEmpty == false { list.append(String(localized: "做了哪些決定？為什麼？")) }
        if list.count < 3, notes?.openQuestions.isEmpty == false { list.append(String(localized: "還有哪些問題沒有結論？")) }
        return Array(list.prefix(3))
    }

    static var forAll: [String] {
        [String(localized: "最近一週有哪些待辦？"), String(localized: "最近一個月做了哪些決定？"), String(localized: "哪些問題一直沒有結論？")]
    }
}
