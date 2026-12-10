import SwiftUI

// 紀錄分頁：會議紀錄的頁面、看舊版本和待確認做完的橫幅（從 NotesTabs.swift 分出來，2026-12-01）

/// 紀錄分頁（R44.1，design §33.1）：待確認的條、摘要、決議、待辦、未決問題、議題、自訂段落，一頁捲到底（順序同匯出）。
/// 可以切換成編輯模式（R6.6），一份編輯器編全部；也可以切換成心智圖（R67，design §42.4）
struct NotesPage: View {
    @Environment(AppModel.self) private var model
    @Environment(\.textScale) private var scale
    @Environment(\.snapshotMode) private var snapshotMode
    @AppStorage(AppSettings.notesViewKey) private var notesView = "list"
    let detail: MeetingDetail
    @State private var editing: MeetingNotes?
    @State private var base: MeetingNotes?
    /// 心智圖的縮放（design §65）：換會議時這個 view 跟著換，回到預設；切回條列時清掉
    @State private var mindMapZoom: Double?

    var body: some View {
        if let current = editing {
            NotesEditor(notes: Binding(draft: $editing, fallback: current)) { finish($0) }
                .onDisappear { finish(true, automatically: true) }   // 切到別的分頁、別場會議：自動存，不丟掉打的字
                .holdsCloudUpdates(detail.meeting.id!, while: true)   // 編輯中別台的版本先不套用（design §117.3）
        } else if let notes = detail.notes, !notes.isEmpty, notesView == "mindMap" {
            mindMapPage(notes)
        } else if let notes = detail.notes, !notes.isEmpty, notesView == "people" {
            // 人物（R92、design §66）：條列、心智圖不變，依人整理的另外一頁
            ReadingColumn {
                header(notes)
                PeopleNotes(detail: detail, notes: notes)
            }
        } else if let notes = detail.notes, !notes.isEmpty {
            ReadingColumn {
                header(notes)
                if !notes.summary.isEmpty {
                    NotesSection(title: String(localized: "摘要"), copyText: MeetingNotes.copyText(notes.summary)) { ItemList(items: notes.summary, detail: detail) { .summary($0) } }
                }
                if !notes.decisions.isEmpty {
                    NotesSection(title: String(localized: "決議"), copyText: MeetingNotes.copyText(notes.decisions)) { ItemList(items: notes.decisions, detail: detail) { .decisions($0) } }
                }
                if !notes.actionItems.isEmpty {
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
                if !notes.openQuestions.isEmpty {
                    NotesSection(title: String(localized: "未決問題"), copyText: MeetingNotes.copyText(notes.openQuestions)) { ItemList(items: notes.openQuestions, detail: detail) { .openQuestions($0) } }
                }
                if !notes.topics.isEmpty {
                    // 整個議題一張卡片，議題之間一條線；開始時間在議題名稱那一行的最右邊（design §101.1）
                    NotesSection(title: String(localized: "議題"), copyText: MeetingNotes.copyText(notes.topics)) {
                        VStack(alignment: .leading, spacing: 12) {
                            ForEach(Array(notes.topics.enumerated()), id: \.offset) { t, topic in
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
                ForEach(Array(notes.custom.enumerated()), id: \.offset) { c, section in
                    if !section.items.isEmpty {
                        NotesSection(title: section.title, copyText: MeetingNotes.copyText(section.items)) { ItemList(items: section.items, detail: detail) { .custom(c, $0) } }
                    }
                }
                if let by = detail.meeting.notesBy {
                    Text("由 \(LLMProvider(rawValue: by)?.shortLabel ?? by) 整理．\(templateName)")
                        .contentFont(.caption)
                        .foregroundStyle(.tertiary)
                }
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
        EditBar(viewMode: $notesView, disabled: model.detailStatus?.isActive == true || model.viewingNotes != nil,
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
                    .frame(maxWidth: 680 * scale, alignment: .leading)
                    .padding(.horizontal, 32)
                    .padding(.top, 24)
                    .padding(.bottom, 26)
                    .frame(maxWidth: .infinity, alignment: .leading)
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

    private func finish(_ save: Bool, automatically: Bool = false) {
        guard let draft = editing, let id = detail.meeting.id else { return }
        editing = nil
        if save { model.finishNotesEdit(draft, base: base, meetingId: id, automatically: automatically) }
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
                .disabled(model.detailStatus?.isActive == true)
                // 停用時寫原因（R160.7）
                .help(model.detailStatus?.isActive == true ? String(localized: "正在處理這場會議，完成後才能改用這一版")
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
