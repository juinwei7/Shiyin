import SwiftUI

/// 閱讀用的欄位：放在內容欄裡（跟著視窗變寬、太寬就置中，design §147）
struct ReadingColumn<Content: View>: View {
    @Environment(\.snapshotMode) private var snapshotMode
    @ViewBuilder var content: Content

    var body: some View {
        if snapshotMode {
            column
        } else {
            ScrollView { column }
        }
    }

    private var column: some View {
        VStack(alignment: .leading, spacing: 26) {
            content
        }
        .contentFont()   // 文字大小（design §38.5）：欄寬跟著放大，一行的字數不變
        .pageColumn(padding: 32)
        .padding(.vertical, 24)
    }
}

struct NotesSection<Content: View, Accessory: View>: View {
    let title: String
    /// 「拷貝這一段」的文字（R155）：給了的話滑過段落時標題旁出現拷貝圖示，標題右鍵也有
    var copyText: String?
    /// 標題右邊的按鈕（「待辦」的「加到提醒事項」，design §52.2）
    var accessory: Accessory
    var content: Content
    @State private var hovering = false

    init(title: String, copyText: String? = nil, @ViewBuilder content: () -> Content) where Accessory == EmptyView {
        self.title = title
        self.copyText = copyText
        self.accessory = EmptyView()
        self.content = content()
    }

    init(title: String, copyText: String? = nil, @ViewBuilder accessory: () -> Accessory, @ViewBuilder content: () -> Content) {
        self.title = title
        self.copyText = copyText
        self.accessory = accessory()
        self.content = content()
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if let copyText {
                // 標題的右鍵（R155）：整行都收得到
                titleRow
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .contentShape(Rectangle())
                    .floatingContextMenu { [.action(String(localized: "拷貝這一段"), icon: "doc.on.doc") { Self.copy(copyText) }] }
            } else {
                titleRow
            }
            NotesCard { content }
        }
        .onSettledHover { hovering = $0 }
    }

    /// 段落標題維持宋體、小一號，內容放進卡片（design §101.1、R127.1）
    private var titleRow: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Text(title).contentTitleFont(16)
            if let copyText {
                // 滑過整個段落才出現，不搶標題（R155）；看不到時也留著位置，標題列的高度不跳
                QuietIconButton(systemImage: "doc.on.doc", label: String(localized: "拷貝這一段"), size: 13) { Self.copy(copyText) }
                    .alignmentGuide(.firstTextBaseline) { $0[VerticalAlignment.center] + 4 }
                    .opacity(hovering ? 1 : 0)
            }
            if Accessory.self != EmptyView.self {
                Spacer()
                accessory
            }
        }
    }

    private static func copy(_ text: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
    }
}

/// 紀錄的卡片（design §101.1）：圓角 12、淺色白底加細框、深色淡淡的亮底；內距跟著文字大小
struct NotesCard<Content: View>: View {
    @Environment(\.textScale) private var scale
    @ViewBuilder var content: Content

    var body: some View {
        content
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, 16 * scale)
            .padding(.vertical, 12 * scale)
            .background(Color.cardFill, in: RoundedRectangle(cornerRadius: 12))
            .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(Color.cardStroke))
    }
}

/// 時間點那一欄（design §101.1、R127.2）：靠右、固定的最小寬度，沒有時間點的列也留同樣的寬，內容的右緣才對齊。
/// 條目的列右邊有 22 pt 留給滑過才出現的「⋯」（floatingRowMenu）；沒有「⋯」的列（待辦表格、議題名稱）`menuInset` 補同樣的寬，時間點才上下對齊
struct TimeColumn: View {
    @Environment(\.textScale) private var scale
    let time: String
    var anchor: String? = nil
    var menuInset = false

    var body: some View {
        Group {
            if time.isEmpty {
                Color.clear.frame(width: 44 * scale, height: 1)
            } else {
                TimeButton(time: time, anchor: anchor)
                    .frame(minWidth: 44 * scale, alignment: .trailing)
            }
        }
        .padding(.trailing, menuInset ? 22 : 0)
    }
}

/// 從這一條的時間點開始播的那一列（design §101.2、R127.3）：淡淡的圓角底，文字的位置不動
private struct PlayingRowBackground: ViewModifier {
    let playing: Bool

    func body(content: Content) -> some View {
        content
            .padding(.horizontal, 6)
            .padding(.vertical, 3)
            .background(playing ? Color.celadon.opacity(0.10) : Color.clear, in: RoundedRectangle(cornerRadius: 6))
            .padding(.horizontal, -6)
            .padding(.vertical, -3)
    }
}

/// 清單的一列（ItemList、ActionItemsTable）
struct NoteRow<Item>: Identifiable {
    let id: AnyHashable
    let ref: NoteItemRef?
    let item: Item
}

/// 編號是那一條的位置；有輸入框的那幾列見 HeldRows
private func noteRows<Item>(_ items: [Item], ref: (Int) -> NoteItemRef?, held: HeldRows<NoteItemRef>) -> [NoteRow<Item>] {
    items.enumerated().map { index, item in
        let ref = ref(index)
        return NoteRow(id: ref.map { AnyHashable(held[$0]) } ?? AnyHashable(index), ref: ref, item: item)
    }
}

/// 一組一組的條目（議題、自訂段落、每個人的卡片）：裡面有輸入框的那一組，前面多了、少了一組也是同一個（HeldRows）
struct NoteGroups<Group, Content: View>: View {
    @Environment(AppModel.self) private var model
    let groups: [Group]
    /// 第幾組在紀錄裡的位置
    let ref: (Int) -> NoteGroupRef
    @ViewBuilder let content: (Int, Group) -> Content

    var body: some View {
        let held = model.heldNotes.groups
        ForEach(groups.indices.map { (id: held[ref($0)], index: $0) }, id: \.id) { row in content(row.index, groups[row.index]) }
    }
}

/// 一條紀錄：內容加上時間點（R6.4：點時間點就跳到錄音那裡）。
/// `ref` 給每一條在會議紀錄裡的位置（R41.1）：有對到待確認的題目時，時間點後面顯示標記，點了在下面展開題目就地回答
struct ItemList: View {
    @Environment(AppModel.self) private var model
    @Environment(\.noteItemCard) private var card
    let items: [MeetingNotes.Item]
    var detail: MeetingDetail? = nil
    var ref: (Int) -> NoteItemRef? = { _ in nil }

    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            ForEach(noteRows(items, ref: ref, held: detail == nil ? HeldRows() : model.heldNotes.items)) { row in
                let (item, ref) = (row.item, row.ref)
                VStack(alignment: .leading, spacing: 8) {
                    if let ref, detail != nil, model.editingNoteItem == ref, card?.editing != false {
                        // 就地改這一條（R100、design §74）
                        NoteItemEditor()
                    } else {
                        // 內容撐滿、「？」和時間點靠右成一欄（design §101.1、R127.2）；卡片裡一條一條分得開，不放圓點
                        HStack(alignment: .firstTextBaseline, spacing: 10) {
                            Text(item.text).meetingText()
                                .selectableUnlessEditable(ref != nil && detail != nil)
                                .fixedSize(horizontal: false, vertical: true)
                                .frame(maxWidth: .infinity, alignment: .leading)
                            if let ref, let detail { ReviewMarker(ref: ref, count: detail.reviewCount(ref)) }
                            TimeColumn(time: item.time, anchor: ref?.anchor)
                        }
                        .modifier(PlayingRowBackground(playing: ref != nil && model.player.anchor == ref?.anchor))
                        .noteItemActions(ref: detail == nil ? nil : ref, text: item.text, time: item.time)
                    }
                    if let ref, let detail, model.reviewDraft?.expanded == ref {
                        InlineReviewCard(detail: detail, indexes: detail.reviewLinks[ref] ?? [])
                    }
                }
            }
        }
        .lineSpacing(3)
    }
}

/// 待確認的標記（R41.1，design §31.2）：這一條紀錄有幾題整理時不確定的地方，琥珀色跟側欄的「待確認 N 題」一樣。
/// 點了在那一條下面展開題目（R41.2）；同時只展開一條，再點一次收合
struct ReviewMarker: View {
    @Environment(AppModel.self) private var model
    let ref: NoteItemRef
    let count: Int

    var body: some View {
        if count > 0 {
            Button {
                if let draft = model.reviewDraft {
                    draft.expand(draft.expanded == ref ? nil : ref)
                } else {
                    model.tab = .summary
                    model.reviewExpanded = true
                }
            } label: {
                Text(count > 1 ? "\(MeetingLanguage.ui(zh: "？", en: "?"))\(count)" : MeetingLanguage.ui(zh: "？", en: "?"))
                    .contentFont(.caption2, weight: .semibold, monospacedDigit: true)
                    .foregroundStyle(Color.signal)
                    .padding(.horizontal, count > 1 ? 5 : 0)
                    .frame(minWidth: 17, minHeight: 17)
                    .background(Color.signal.opacity(0.16), in: Capsule())
            }
            .buttonStyle(.plain)
            .help(count > 1 ? String(localized: "整理時有 \(count) 題不確定的地方，點了就能回答") : String(localized: "整理時有一題不確定的地方，點了就能回答"))
            .accessibilityLabel(String(localized: "待確認 \(count) 題"))
        }
    }
}

/// 就地回答（R41.2，design §31.2）：展開在那一條紀錄下面，列出對應的題目；回答跟待確認分頁是同一份草稿，
/// 「送出」的規則也一樣（送目前所有已回答和略過的題目）
struct InlineReviewCard: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail
    let indexes: [Int]

    var body: some View {
        if let draft = model.reviewDraft, draft.meetingId == detail.meeting.id, let items = detail.notes?.reviewItems {
            let shown = Set(indexes.filter { items.indices.contains($0) })
            VStack(alignment: .leading, spacing: 12) {
                ForEach(draft.rows(shown.sorted())) { row in
                    ReviewQuestionRow(index: row.index, number: detail.reviewNumber(row.index), item: items[row.index], language: detail.meeting.meetingLanguage, draft: draft)
                }
                HStack(spacing: 12) {
                    // 回答「是」不送整理工具（R41.4、GitHub #52）
                    Text(shown.contains { items[$0].yesNo }
                         ? "只送這一條的題目；打字的回答、「不是」加答案交給整理工具修正，回答「是」和略過的直接移除。"
                         : "只送這一條的題目；有回答的交給整理工具依答案修正，略過的直接移除。")
                        .contentFont(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    Spacer()
                    Button("收合") { draft.expand(nil) }
                        .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                    // 只送這一條對到的題目（R41.2），題數也只算這幾題
                    Button(draft.submitTitle(only: shown)) { model.submitReviewDraft(only: shown) }
                        .buttonStyle(SheetPillButtonStyle(.primary, compact: true))
                        .disabled(!draft.hasSomethingToSubmit(only: shown) || model.detailStatus?.isActive == true)
                        .help(model.detailStatus?.isActive == true ? String(localized: "正在處理這場會議，完成後才能送出")
                              : draft.hasSomethingToSubmit(only: shown) ? "" : String(localized: "先回答至少一題"))
                }
            }
            .padding(14)
            .background(Color.signal.opacity(0.07), in: RoundedRectangle(cornerRadius: 8))
            .padding(.leading, 14)
        }
    }
}

/// 沒有會議紀錄時的說明與動作
struct NotesPlaceholder: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    let detail: MeetingDetail

    var body: some View {
        let status = model.detailStatus
        // 每一種說明都要看它：在設定換了整理工具（包括換成「不整理」、從「不整理」換掉）這裡才會跟著重畫
        let problem = model.summarizerProblem
        VStack(alignment: .leading, spacing: 12) {
            if status == .recording {
                Text("錄音結束、轉錄完成後，會議紀錄會出現在這裡。").foregroundStyle(.secondary)
            } else if status?.isActive == true {
                Text("轉錄和整理完成後，會議紀錄會出現在這裡。").foregroundStyle(.secondary)
            } else if detail.segments.isEmpty && detail.meeting.userNotes.isEmpty {
                Text("還沒有逐字稿。").foregroundStyle(.secondary)
                if model.offersTranscription { Button("開始轉錄") { model.retranscribe() } }
            } else if AppSettings.needsProviderSetup {
                // 沒選過整理工具、也沒有 claude、codex（R35.2）：說還沒設定，給打開設定的按鈕（整理工具是第一個分頁）
                Text("還沒設定整理工具。選好之後，就能把逐字稿整理成摘要、決議和待辦；之後的會議轉錄完會自動整理。")
                    .foregroundStyle(.secondary)
                setupButtons
            } else if AppSettings.provider == .none {
                // 設成「不整理」：不放按不下去的「整理成會議紀錄」，給得了出路的按鈕（R177.3）
                Text("整理工具目前設定為「不整理」。要產生會議紀錄，請到設定選擇 Claude、Codex 或 API。")
                    .foregroundStyle(.secondary)
                setupButtons
            } else if let problem {
                // 選了整理工具但還沒準備好（沒登入、沒有 key…，R45.4）：說原因，給修的按鈕
                // 不加 fixedSize：這裡不在 ScrollView 裡，量最小高度時整個視窗的內容會被往上推
                Text("整理工具還沒設定好：\(problem.message)")
                    .foregroundStyle(.secondary)
                Button(problem.actionTitle) {
                    switch problem.action {
                    case .openSettings: openWindow.settings(problem.settingsPage)
                    case .login(let provider): CLILogin.openLogin(provider)
                    }
                }
            } else {
                Text("這場會議還沒整理成會議紀錄。").foregroundStyle(.secondary)
                Button("整理成會議紀錄") { model.resummarize() }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.vertical, 32)
        .pageColumn(padding: 32)   // 還沒有會議紀錄時的說明也跟會議頁上方同一欄（design §147）
    }

    /// 還沒設定、設成「不整理」：拾音雲端開放、沒登入公司時多一條不用設定的路（R148、R177.3、design §125.1）
    @ViewBuilder private var setupButtons: some View {
        if CloudService.isAvailable, EnterpriseServer.shared.kind != .company, let id = detail.meeting.id {
            CloudSummarizeOffer(meetingId: id)
        } else {
            Button("設定整理工具") { openWindow.settings(.provider) }
        }
    }
}

struct EditBar: View {
    /// list／mindMap／people；nil 不顯示切換
    var viewMode: Binding<String>? = nil
    /// 轉錄或整理中不能編輯：工作完成時會整份寫回，手動改的會被蓋掉
    var disabled = false
    /// nil：沒有上一版，不顯示
    var onUndo: (() -> Void)? = nil
    /// 版本紀錄的選單（R115.1）；nil：沒有以前的版本，不顯示
    var versions: (() -> [MenuEntry])? = nil
    /// 待確認（design §102.3）：題數、展開了沒、點了切換；nil 不顯示
    var review: (count: Int, expanded: Bool, toggle: () -> Void)? = nil
    let onEdit: () -> Void

    var body: some View {
        HStack(spacing: 6) {
            if let viewMode {
                QuietSegmentedPicker(name: String(localized: "顯示方式"),
                                     options: [("list", String(localized: "條列")), ("mindMap", String(localized: "心智圖")), ("people", String(localized: "人物"))],
                                     selection: viewMode)
                    .help("把會議紀錄切換成條列、心智圖或依人物整理")
            }
            Spacer()
            if let review {
                ReviewChip(count: review.count, expanded: review.expanded, action: review.toggle)
            }
            // 只放灰色圖示，滑過有說明（design §102.4、R128.5）
            if let versions {
                FloatingMenuLabelButton(title: String(localized: "版本紀錄"), systemImage: "clock.arrow.circlepath",
                                        help: String(localized: "看以前的版本、改用某一版（換範本整理前的紀錄都在這裡）"), iconOnly: true, entries: versions)
            }
            if let onUndo {
                QuietIconButton(systemImage: "arrow.uturn.backward", label: String(localized: "復原上一版"),
                                help: disabled ? String(localized: "正在處理這場會議，完成後才能復原")
                                    : String(localized: "換回上一版會議紀錄（再按一次換回更早的）"), action: onUndo)
                    .disabled(disabled)
            }
            QuietIconButton(systemImage: "pencil", label: String(localized: "編輯"),
                            help: disabled ? String(localized: "正在處理這場會議，完成後才能編輯") : String(localized: "直接修改會議紀錄，存檔時會留一個版本"),
                            action: onEdit)
                .disabled(disabled)
        }
        .font(.body)   // 按鈕不跟著文字大小（R59.2）
        .padding(.bottom, -18)
    }
}

/// 編輯列右邊的「待確認 N」（design §102.3、R128.4）：「？」保留琥珀色，字是灰的；點了在編輯列下面展開待確認
struct ReviewChip: View {
    let count: Int
    let expanded: Bool
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 5) {
                Image(systemName: "questionmark.circle.fill").font(.system(size: 12)).foregroundStyle(Color.signal)
                    .accessibilityHidden(true)   // 按鈕本身唸「待確認 N 題」，圖示不另外唸（原本唸圖示的英文名字）
                Text("待確認 \(count)").font(.callout).foregroundStyle(.secondary)
                Image(systemName: expanded ? "chevron.up" : "chevron.down")
                    .font(.system(size: 9, weight: .semibold))
                    .foregroundStyle(.tertiary)
            }
            .padding(.horizontal, 8)
            .frame(height: 26)
            .background(hovering ? Color.primary.opacity(0.06) : .clear, in: RoundedRectangle(cornerRadius: 6))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .help(expanded ? String(localized: "收起待確認") : String(localized: "整理時有不確定的地方，點了展開回答"))
        .accessibilityLabel(String(localized: "待確認 \(count) 題"))
        .accessibilityValue(expanded ? String(localized: "已展開") : String(localized: "已收起"))
    }
}

struct ActionItemsTable: View {
    @Environment(AppModel.self) private var model
    @Environment(\.textScale) private var scale
    let items: [MeetingNotes.ActionItem]
    var detail: MeetingDetail? = nil
    var ref: (Int) -> NoteItemRef? = { _ in nil }

    var body: some View {
        // 四欄：負責人、事項、期限、時間點（靠右，design §101.1、R127.2）
        Grid(alignment: .leadingFirstTextBaseline, horizontalSpacing: 18, verticalSpacing: 9) {
            GridRow {
                Text("負責人")
                Text("事項")
                Text("期限")
                Color.clear.frame(width: 1, height: 1).gridCellUnsizedAxes([.horizontal, .vertical])
            }
            .contentFont(.caption)
            .foregroundStyle(.secondary)
            Divider().gridCellUnsizedAxes(.horizontal)
            ForEach(noteRows(items, ref: ref, held: detail == nil ? HeldRows() : model.heldNotes.items)) { row in
                let (item, ref) = (row.item, row.ref)
                GridRow {
                    HStack(alignment: .firstTextBaseline, spacing: 6) {
                        // 負責人是這場的說話者時放他的頭像（design §58.2、R83.2）
                        if let idx = detail?.speakerIdx(named: item.owner) {
                            PersonAvatar(name: item.owner, color: Color.speaker(idx), isMe: idx == detail?.selfIdx)
                                .alignmentGuide(.firstTextBaseline) { $0[VerticalAlignment.center] + 4 * scale }
                        }
                        Text(item.owner.isEmpty ? String(localized: "未指定") : item.owner).meetingText()
                            .foregroundStyle(item.owner.isEmpty ? Color.signal : Color.primary)
                    }
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        if let ref, detail != nil, model.editingNoteItem == ref {
                            NoteItemEditor()
                        } else {
                        Text(item.task).meetingText()
                            .selectableUnlessEditable(ref != nil && detail != nil)
                            .fixedSize(horizontal: false, vertical: true)
                        if let ref, let detail { ReviewMarker(ref: ref, count: detail.reviewCount(ref)) }
                        // 已經加到提醒事項的（design §52.2、R76.4）：完成了打勾
                        if detail != nil, let done = model.reminderStatus[Reminders.key(item.task)] {
                            Image(systemName: done ? "checkmark.circle.fill" : "checklist")
                                .foregroundStyle(done ? Color.celadon : Color.secondary)
                                .contentFont(.caption)
                                .help(done ? "已在提醒事項裡完成" : "已加到提醒事項")
                                .accessibilityLabel(Text(done ? "已在提醒事項裡完成" : "已加到提醒事項"))
                        }
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .modifier(PlayingRowBackground(playing: ref != nil && model.player.anchor == ref?.anchor))
                    .noteItemActions(ref: detail == nil || model.editingNoteItem == ref ? nil : ref, text: item.task, time: item.time)
                    .gridColumnAlignment(.leading)
                    Text(item.due.isEmpty ? "—" : item.due)
                        .monospacedDigit()
                        .foregroundStyle(item.due.isEmpty ? .secondary : .primary)
                    TimeColumn(time: item.time, anchor: ref?.anchor, menuInset: true)
                        .gridColumnAlignment(.trailing)
                }
                if let ref, let detail, model.reviewDraft?.expanded == ref {
                    GridRow {
                        InlineReviewCard(detail: detail, indexes: detail.reviewLinks[ref] ?? [])
                            .gridCellColumns(4)
                    }
                }
            }
        }
    }
}

