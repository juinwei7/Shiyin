import SwiftUI

// 紀錄分頁：會議紀錄的頁面、看舊版本和待確認做完的橫幅（從 NotesTabs.swift 分出來，2026-12-01）

/// 紀錄分頁（R44.1，design §33.1）：待確認的條、摘要、決議、待辦、未決問題、議題、自訂段落，一頁捲到底（順序同匯出）。
/// 可以切換成編輯模式（R6.6），一份編輯器編全部；也可以切換成心智圖（R67，design §42.4）
struct NotesPage: View {
    @Environment(AppModel.self) private var model
    @Environment(\.snapshotMode) private var snapshotMode
    @AppStorage(AppSettings.notesViewKey) private var notesView = "list"
    let detail: MeetingDetail
    @State private var editing: MeetingNotes?
    @State private var base: MeetingNotes?
    /// 心智圖的縮放（design §65）：換會議時這個 view 跟著換，回到預設；切回條列時清掉
    @State private var mindMapZoom: Double?
    /// 條列分批畫到第幾塊（design §21.12）：換會議、換分頁時這個 view 跟著換；從編輯、心智圖、人物切回條列時歸零，一樣分批畫
    @State private var shownBlocks = 0
    /// 畫完一次了：之後紀錄變了（多一段、看別的版本、雲端更新）一律整頁畫。不然前面多出一段時後面的塊號往後移，
    /// 已經畫出來的最後一段、頁尾會暫時不見，正在就地改的字也跟著不見（2026-12-15 code review）
    @State private var drawnAll = false

    var body: some View {
        content
            // 剛才在人物頁改別場的待辦：這一場改到一半的那一條拿回來（換會議時 reloadDetail 會拿）
            .onAppear { if let current = model.detail { model.restoreNoteItemEdit(in: current) } }
    }

    @ViewBuilder private var content: some View {
        if let current = editing {
            NotesEditor(notes: Binding(draft: $editing, fallback: current)) { save in
                if save || editing == base { finish(save) } else { confirmDiscard() }
            }
                .onDisappear { finish(true, automatically: true) }   // 切到別的分頁、別場會議：自動存，不丟掉打的字
                .onReceive(NotificationCenter.default.publisher(for: .flushDrafts)) { _ in finish(true, automatically: true) }   // 結束拾音也一樣
                .holdsCloudUpdates(detail.meeting.id!, while: true)   // 編輯中別台的版本先不套用（design §117.3）
        } else if let notes = detail.notes, !notes.isEmpty, notesView == "mindMap" {
            mindMapPage(notes)
        } else if let notes = detail.notes, !notes.isEmpty, notesView == "people" {
            // 人物（R92、design §66）：條列、心智圖不變，依人整理的另外一頁
            ReadingColumn {
                header(notes)
                PeopleNotes(detail: detail, notes: notes)
            }
            .showsNoteItemEdit()
        } else if let notes = detail.notes, !notes.isEmpty {
            // 分批畫（design §21.12）：長會議的紀錄一次排版要 0.2 秒以上，先畫頁首和填滿畫面的前幾段，其他的一塊一塊補上，
            // 中間讓出主執行緒（畫面、滑鼠、鍵盤照常）。全部畫完就跟一次畫的一樣（捲動、高度都不用估）
            let blocks = NotesBlocks(notes)
            let visible = snapshotMode || drawnAll ? .max : max(shownBlocks, blocks.initial)
            ReadingColumn {
                header(notes)
                if blocks.shows(.summary, within: visible) {
                    NotesSection(title: String(localized: "摘要"), copyText: MeetingNotes.copyText(notes.summary)) { ItemList(items: notes.summary, detail: detail) { .summary($0) } }
                }
                if blocks.shows(.decisions, within: visible) {
                    NotesSection(title: String(localized: "決議"), copyText: MeetingNotes.copyText(notes.decisions)) { ItemList(items: notes.decisions, detail: detail) { .decisions($0) } }
                }
                if blocks.shows(.actionItems, within: visible) {
                    NotesSection(title: String(localized: "待辦"), copyText: MeetingNotes.copyText(notes.actionItems)) {
                        // 加到提醒事項（design §52.2、R76.1）：垃圾桶裡的會議不顯示
                        if detail.meeting.deletedAt == nil {
                            Button("加到提醒事項", systemImage: "checklist") { model.addActionItemsToReminders() }
                                .buttonStyle(.borderless)
                                .foregroundStyle(.secondary)
                                .font(.callout)
                                .disabled(model.addingReminders)
                                .help("把這場會議的待辦加到「提醒事項」app 的「\(Reminders.listTitle)」列表，加過的不會重複加")
                        }
                    } content: {
                        ActionItemsTable(items: notes.actionItems, detail: detail) { .actionItems($0) }
                    }
                }
                if blocks.shows(.openQuestions, within: visible) {
                    NotesSection(title: String(localized: "未決問題"), copyText: MeetingNotes.copyText(notes.openQuestions)) { ItemList(items: notes.openQuestions, detail: detail) { .openQuestions($0) } }
                }
                if blocks.shows(.topics(0), within: visible) {
                    // 整個議題一張卡片，議題之間一條線；開始時間在議題名稱那一行的最右邊（design §101.1）
                    NotesSection(title: String(localized: "議題"), copyText: MeetingNotes.copyText(notes.topics)) {
                        VStack(alignment: .leading, spacing: 12) {
                            NoteGroups(groups: notes.topics, ref: NoteGroupRef.topic) { t, topic in
                                if blocks.shows(NotesBlocks.topic(t), within: visible) {
                                    if t > 0 { Divider() }
                                    VStack(alignment: .leading, spacing: 9) {
                                        HStack(alignment: .firstTextBaseline, spacing: 10) {
                                            Text(topic.title).contentTitleFont(15)
                                                .frame(maxWidth: .infinity, alignment: .leading)
                                            TimeColumn(time: topic.start, anchor: "topic:\(t)", menuInset: true)
                                        }
                                        ItemList(items: topic.points, detail: detail) { .topicPoint(t, $0) }
                                    }
                                }
                            }
                        }
                    }
                }
                NoteGroups(groups: notes.custom, ref: NoteGroupRef.custom) { c, section in
                    if blocks.shows(.custom(c), within: visible) {
                        NotesSection(title: section.title, copyText: MeetingNotes.copyText(section.items)) { ItemList(items: section.items, detail: detail) { .custom(c, $0) } }
                    }
                }
                if let by = detail.meeting.notesBy, visible >= blocks.count {
                    Text("由 \(LLMProvider(rawValue: by)?.shortLabel ?? by) 整理．\(templateName)")
                        .contentFont(.caption)
                        .foregroundStyle(.tertiary)
                }
            }
            .showsNoteItemEdit()
            // 每塊之間睡一下：讓主執行緒畫出這一塊、處理滑鼠鍵盤，再補下一塊；換會議、換分頁時 view 不見了就停。
            // 還沒畫完時紀錄換了（看別的版本）照新的段落重新補到底
            .task(id: blocks) {
                while !drawnAll {
                    if max(shownBlocks, blocks.initial) >= blocks.count {
                        drawnAll = true
                        break
                    }
                    try? await Task.sleep(for: .milliseconds(1))
                    if Task.isCancelled { return }
                    shownBlocks = max(shownBlocks, blocks.initial) + 1
                }
            }
            .onDisappear {   // 切到編輯、心智圖、人物：回來時再分批畫
                shownBlocks = 0
                drawnAll = false
            }
        } else {
            NotesPlaceholder(detail: detail)
        }
    }

    /// 提示條和編輯列：條列、心智圖共用
    @ViewBuilder private func header(_ notes: MeetingNotes) -> some View {
        // 加入、移除文件之後還沒重新整理（R61.8）：提示列不跟著文字大小（R59.2）
        if let id = detail.meeting.id, model.documentsChanged.contains(id) || model.screensChanged.contains(id) {
            DocumentsBanner().environment(\.textScale, 1)
        }
        // 這場很像某個資料夾裡的會議（R98.3）
        if let id = detail.meeting.id, let suggestion = model.folderSuggestion(for: detail.meeting) {
            FolderSuggestionBanner(meetingId: id, suggestion: suggestion).environment(\.textScale, 1)
        }
        if let viewing = model.viewingNotes {
            NotesVersionBanner(entry: viewing).environment(\.textScale, 1)
        } else if detail.reviewCount == 0, let id = detail.meeting.id, model.reviewFinished.contains(id), model.detailStatus?.isActive != true {
            ReviewDoneBanner(meetingId: id).environment(\.textScale, 1)
        }
        // 待確認不再是整條橫幅：編輯列右邊的「待確認 N」，點了在下面展開（design §102.3、R128.4）
        let showsReview = model.viewingNotes == nil && detail.reviewCount > 0
        // 看以前的版本時不能編輯、復原（R115.2）；版本紀錄一直可以換
        EditBar(viewMode: $notesView, disabled: model.notesLocked || model.viewingNotes != nil,
                onUndo: detail.canUndoNotes && model.viewingNotes == nil ? { model.undoNotes() } : nil,
                versions: detail.canUndoNotes ? { model.notesVersionMenu() } : nil,
                review: showsReview ? (detail.reviewCount, model.reviewExpanded, {
                    withAnimation(.easeInOut(duration: 0.15)) { model.reviewExpanded.toggle() }
                }) : nil) {
            base = notes; editing = notes
        }
        if showsReview && model.reviewExpanded {
            NotesCard { ReviewTab(detail: detail, embedded: true) }
        }
    }

    /// 心智圖模式（design §42.4）：上面照舊是提示條、編輯列，下面是心智圖；段落名稱跟著介面語言（同條列）。
    /// 整頁一起上下捲（同條列）：待確認展開時很高，放在捲動外面會把整個視窗的內容往上推（2026-11-05 使用者看到整個視窗空白）
    private func mindMapPage(_ notes: MeetingNotes) -> some View {
        // 段落名稱用介面語言（同條列）；簡體介面轉成簡體（design §48.2）
        let labels = MindMap.Labels(.interface, script: { MeetingLanguage.simplifiedInterface ? ChineseScript.toSimplifiedUI($0) : $0 })
        let layout = MindMap.layout(MindMap.tree(notes: notes, title: detail.meeting.displayTitle, labels: labels))
        func page(width: Double) -> some View {
            VStack(alignment: .leading, spacing: 0) {
                VStack(alignment: .leading, spacing: 26) { header(notes) }
                    .contentFont()
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .pageColumn(padding: 32)
                    .padding(.top, 24)
                    .padding(.bottom, 26)
                MindMapView(layout: layout, language: detail.meeting.meetingLanguage, availableWidth: width,
                            onSeek: model.player.isLoaded ? { model.player.seek(to: $0) } : nil, zoom: $mindMapZoom)
            }
        }
        return Group {
            if snapshotMode {
                page(width: 900)
            } else {
                GeometryReader { geo in
                    ScrollView(.vertical) { page(width: geo.size.width) }
                }
            }
        }
        .onDisappear { mindMapZoom = nil }   // 切回條列、編輯、換分頁時回到預設（R91.3）
    }

    /// 改過之後按「取消」、Esc：先確認（同編輯會議），不然整份改的字一下就不見（R160.4）
    private func confirmDiscard() {
        AppDialog.present(ConfirmRequest(id: "discardNotesEdit", title: String(localized: "放棄這些改動？"),
                                         message: String(localized: "會議紀錄會回到編輯前的樣子。"),
                                         confirmTitle: String(localized: "放棄")) { finish(false) })
    }

    private func finish(_ save: Bool, automatically: Bool = false) {
        guard let draft = editing, let id = detail.meeting.id else { return }
        editing = nil
        // 存不進去（空間滿了）：留在編輯器裡，打的字不會不見
        if save, !model.finishNotesEdit(draft, base: base, meetingId: id, automatically: automatically) { editing = draft }
    }

    private var templateName: String {
        String(localized: "範本：") + (model.templates.first { $0.id == detail.meeting.templateId }?.displayName ?? String(localized: "一般會議"))
    }
}

/// 正在看以前的版本（R115.2、design §89）：哪一版、什麼時候；「回到目前的版本」「改用這一版」
struct NotesVersionBanner: View {
    @Environment(AppModel.self) private var model
    let entry: NotesHistoryEntry

    /// 哪一版，後面接灰字的時間
    private var title: AttributedString {
        var text = AttributedString(String(localized: "正在看以前的版本：\(model.notesVersionLabel(entry))"))
        if let time = model.notesVersionTime(entry) {
            var suffix = AttributedString("　" + time)   // l10n-skip：全形空白加時間
            suffix.foregroundColor = .secondary
            text += suffix
        }
        return text
    }

    var body: some View {
        HStack(spacing: 10) {
            Label { Text(title) } icon: { Image(systemName: "clock.arrow.circlepath") }
                .lineLimit(2)
            Spacer(minLength: 8)
            Button("回到目前的版本") { model.viewingNotes = nil }
            Button("改用這一版") { model.useViewedNotesVersion() }
                .primaryActionStyle()
                .disabled(model.notesLocked)
                // 停用時寫原因（R160.7）
                .help(model.notesLocked ? String(localized: "正在處理這場會議，完成後才能改用這一版")
                      : String(localized: "這一版變成目前的會議紀錄，原本的留在版本紀錄裡，可以再換回來"))
        }
        .font(.callout)
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .background(Color.celadon.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
    }
}

/// 待確認都處理完了（R114.5、design §88）：可以接著再找不確定的地方；✕ 收起
struct ReviewDoneBanner: View {
    @Environment(AppModel.self) private var model
    let meetingId: Int64

    var body: some View {
        HStack(spacing: 10) {
            Label("待確認都處理完了", systemImage: "checkmark.circle")
            Spacer(minLength: 8)
            Button("再找不確定的地方") { model.findMoreReview() }
            Button { model.reviewFinished.remove(meetingId) } label: { Image(systemName: "xmark") }
                .buttonStyle(.borderless)
                .foregroundStyle(.secondary)
                .help("不用了")
                .accessibilityLabel("不用了")
        }
        .font(.callout)
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .background(Color.celadon.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
    }
}

/// 條列分批畫的塊（design §21.12）：依畫面上的順序，摘要、決議、待辦、未決問題各一塊，議題每 4 個一塊，自訂段落各一塊；
/// 空的段落不算（不畫，也不多等一輪）。頁首、提示條一開始就畫，頁尾「由…整理」跟最後一塊一起出現。
/// 條列加了段落要在這裡加一種，畫面用 `shows` 問
struct NotesBlocks: Equatable {
    enum Kind: Hashable {
        case summary, decisions, actionItems, openQuestions
        /// 第幾組議題（每組 topicsPerBlock 個）
        case topics(Int)
        /// 第幾個自訂段落
        case custom(Int)
    }

    static let topicsPerBlock = 4
    /// 第一次畫的條數：大約填滿一個畫面多一點（一條一到三行）
    static let initialItems = 24

    let kinds: [Kind]
    /// 第一次畫幾塊：累積到 initialItems 條為止，至少一塊
    let initial: Int
    /// 每一段在第幾塊（`shows` 每個議題都問一次）
    private let position: [Kind: Int]

    init(_ notes: MeetingNotes) {
        var blocks: [(kind: Kind, items: Int)] = []
        for (kind, count) in [(Kind.summary, notes.summary.count), (.decisions, notes.decisions.count),
                              (.actionItems, notes.actionItems.count), (.openQuestions, notes.openQuestions.count)] where count > 0 {
            blocks.append((kind, count))
        }
        for start in stride(from: 0, to: notes.topics.count, by: Self.topicsPerBlock) {
            let group = notes.topics[start..<min(start + Self.topicsPerBlock, notes.topics.count)]
            blocks.append((.topics(start / Self.topicsPerBlock), group.reduce(0) { $0 + 1 + $1.points.count }))   // 議題名稱算一條
        }
        for (c, section) in notes.custom.enumerated() where !section.items.isEmpty {
            blocks.append((.custom(c), section.items.count))
        }
        kinds = blocks.map(\.kind)
        position = Dictionary(uniqueKeysWithValues: kinds.enumerated().map { ($1, $0) })
        var total = 0, shown = 0
        while shown < blocks.count, total < Self.initialItems {
            total += blocks[shown].items
            shown += 1
        }
        initial = max(shown, 1)
    }

    var count: Int { kinds.count }

    /// 第 t 個議題在哪一組
    static func topic(_ t: Int) -> Kind { .topics(t / topicsPerBlock) }

    /// 畫到 visible 塊時這一段畫不畫；空的段落不畫
    func shows(_ kind: Kind, within visible: Int) -> Bool {
        position[kind].map { $0 < visible } ?? false
    }
}
