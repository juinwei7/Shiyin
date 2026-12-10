import SwiftUI

/// 對這場會議提問（design §21.8、R19.6）：回答附上錄音時間點，點了跳過去；問答紀錄留在會議裡
struct AskTab: View {
    @Environment(AppModel.self) private var model
    @Environment(\.snapshotMode) private var snapshotMode
    @Environment(\.textScale) private var scale
    let detail: MeetingDetail
    @State private var question = ""

    /// 正在問這場：會議頁問的，或錄音中問、停止錄音後才回來的（design §129.1）
    private var asking: Bool { model.asking == .meeting(detail.meeting.id!) || model.asking == .live(detail.meeting.id!) }

    var body: some View {
        VStack(spacing: 0) {
            if snapshotMode {
                // 截圖畫不出 ScrollView 的內容（DEBUG 的 snapshot），直接排出來
                list
                Spacer(minLength: 0)
            } else {
                ScrollViewReader { proxy in
                    ScrollView { list }
                        .onChange(of: model.meetingQuestions.count) { _, _ in
                            if let last = model.meetingQuestions.last?.id { withAnimation { proxy.scrollTo(last, anchor: .top) } }
                        }
                }
            }
            Divider()
            AskInputBar(question: $question, placeholder: String(localized: "問這場會議，例如：誰負責寄信的部分？"),
                        busy: model.asking != nil, onClear: model.meetingQuestions.isEmpty ? nil : {
                            model.clearQuestions(meetingId: detail.meeting.id)
                        }) {
                model.askMeeting(question)
                question = ""
            }
        }
        .onAppear { model.loadMeetingQuestions(detail.meeting.id!) }
    }

    private var list: some View {
        VStack(alignment: .leading, spacing: 18) {
            if model.meetingQuestions.isEmpty && !asking {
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
                QuestionView(record: record, caption: record.liveCaption) { time in
                    if let seconds = TimeFormat.seconds(time) { model.player.seek(to: seconds) }
                }
                .id(record.id)
            }
            if asking {
                HStack(spacing: 10) {
                    ProgressView().controlSize(.small)
                    Text("正在用 \(AppSettings.provider.shortLabel) 回答…").foregroundStyle(.secondary)
                    Button("取消") { model.cancelAsk() }.buttonStyle(.link)
                }
                .id("asking")
            }
        }
        .contentFont()   // 文字大小（design §38.5）
        .padding(.horizontal, 32)
        .padding(.vertical, 20)
        .frame(maxWidth: 760 * scale, alignment: .leading)
        .frame(maxWidth: .infinity, alignment: .leading)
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
            HStack(spacing: 10) {
                TextField(placeholder, text: $question, axis: .vertical)
                    .textFieldStyle(.sheet)
                    .lineLimit(1...4)
                    .onSubmit(submit)
                Button("提問", action: submit)
                    .buttonStyle(SheetPillButtonStyle(.primary))
                    .disabled(busy || question.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || model.askUnavailableReason != nil)
                if let onClear {
                    // 自己畫的選單（R105.5）：「⋯」不加圈，同其他地方的「⋯」
                    FloatingMenuDropdown(name: String(localized: "更多"), chevron: false, help: String(localized: "更多"), entries: {
                        [.action(String(localized: "清除問答紀錄"), icon: "trash", destructive: true, onClear)]
                    }) {
                        Image(systemName: "ellipsis").frame(width: 18, height: 18)
                    }
                    .foregroundStyle(.secondary)
                }
            }
        }
        .padding(.horizontal, 32)
        .padding(.vertical, 12)
    }

    private func submit() {
        guard !busy, model.askUnavailableReason == nil, !question.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return }
        onSubmit()
    }
}

/// 一組問答（R139、design §111）：問題，回答分結論、重點（後面接來源的序號）、來源（跨會議照會議分組）；
/// 問所有會議的最下面是「查了什麼」（R133.1）
struct QuestionView: View {
    @Environment(AppModel.self) private var model
    let record: QuestionRecord
    var meetingTitle: ((Int64) -> String?)? = nil
    /// 結論上方一行灰字：錄音中的「根據即時逐字稿…」、錄完之後的「錄音中問的」（design §129.1）
    var caption: String? = nil
    let onCitation: (String) -> Void
    var onMeetingCitation: ((Int64, String) -> Void)? = nil

    var body: some View {
        let answer = record.decoded
        VStack(alignment: .leading, spacing: 10) {
            Text(record.question).fontWeight(.semibold).textSelection(.enabled)
            if let caption {
                Text(caption).contentFont(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            if let answer {
                let content = AnswerContent(answer, meetingTitle: meetingTitle) { id in model.meetings.first { $0.id == id }?.meeting.meetingDate }
                // 結論
                if !content.conclusion.isEmpty {
                    Text(Self.markdown(content.conclusion))
                        .textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
                        .foregroundStyle(answer.found ? .primary : .secondary)
                }
                if !content.points.isEmpty { pointsView(content) }
                if !content.note.isEmpty {
                    Text(Self.markdown(content.note)).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
                }
                if !content.groups.isEmpty { sourcesView(content) }
                // 問所有會議：用哪些詞、哪段期間找到哪幾場（R133.1、R139.4）；沒存關鍵詞的舊問答、單場的提問不顯示
                if record.meetingId == nil, let keywords = answer.keywords, !keywords.isEmpty || answer.dateFrom != nil {
                    SearchTrail(keywords: keywords, meetingIds: answer.meetingIds ?? [], dateFrom: answer.dateFrom, dateTo: answer.dateTo)
                        .padding(.top, 2)
                }
            }
        }
        .padding(14)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.secondary.opacity(0.06), in: RoundedRectangle(cornerRadius: 10))
    }

    /// 重點：「•」、一句話、右邊依據的來源序號（點了同點那個來源）
    private func pointsView(_ content: AnswerContent) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            sectionTitle(String(localized: "重點"))
            ForEach(Array(content.points.enumerated()), id: \.offset) { _, point in
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Text("•").foregroundStyle(.secondary)
                    Text(Self.markdown(point.text)).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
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

    /// 回答常用 **粗體**：解析行內的 Markdown
    static func markdown(_ text: String) -> AttributedString {
        (try? AttributedString(markdown: text, options: .init(interpretedSyntax: .inlineOnlyPreservingWhitespace))) ?? AttributedString(text)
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

    var body: some View {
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
            .padding(.horizontal, 24)
            .padding(.vertical, 14)
            Divider()
            ScrollViewReader { proxy in
                ScrollView {
                    VStack(alignment: .leading, spacing: 18) {
                        if model.allQuestions.isEmpty && model.asking != .all {
                            Text("拾音會先找出相關的會議片段，再請整理工具回答，回答附上是哪一場會議、哪個時間點。")
                                .foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                            // 例子做成可以點的問題（R160.10）
                            AskSuggestions(questions: AskSuggestions.forAll) { model.askAll($0, scope: scope) }
                        }
                        ForEach(model.allQuestions) { record in
                            QuestionView(record: record, meetingTitle: { id in
                                model.meetings.first { $0.id == id }?.meeting.displayTitle
                            }, onCitation: { _ in }, onMeetingCitation: { id, time in model.openCitation(meetingId: id, time: time) })
                            .id(record.id)
                        }
                        if model.asking == .all {
                            HStack(spacing: 10) {
                                ProgressView().controlSize(.small)
                                // 問到哪一步（R133.2）
                                Group {
                                    if case .answering(let keywords, let count) = model.askPhase {
                                        Text(count == 0 ? String(localized: "用\(SearchTrail.wordList(keywords))找過，沒有相關的會議")
                                             : String(localized: "用\(SearchTrail.wordList(keywords))找到 \(count) 場會議，正在用 \(AppSettings.provider.shortLabel) 整理回答…"))
                                    } else {
                                        Text("正在想要找什麼…")
                                    }
                                }
                                .foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                                Button("取消") { model.cancelAsk() }.buttonStyle(.link)
                            }
                        }
                    }
                    .contentFont()   // 文字大小（design §38.5）
                    .padding(24)
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .onChange(of: model.allQuestions.count) { _, _ in
                    if let last = model.allQuestions.last?.id { withAnimation { proxy.scrollTo(last, anchor: .top) } }
                }
            }
            Divider()
            AskInputBar(question: $question, placeholder: String(localized: "問所有會議，例如：寄信的機制最後怎麼決定的？"),
                        busy: model.asking != nil, onClear: model.allQuestions.isEmpty ? nil : { model.clearQuestions(meetingId: nil) }) {
                model.askAll(question, scope: scope)
                question = ""
            }
        }
        .frame(minWidth: 560, minHeight: 480)
        .contentTextScale()
        .onAppear { model.loadAllQuestions() }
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
