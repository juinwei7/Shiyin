import SwiftUI
import UniformTypeIdentifiers

struct RootView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    @AppStorage("hasCompletedOnboarding") private var hasCompletedOnboarding = false

    var body: some View {
        @Bindable var model = model
        MainView()
            .tint(.celadon)
            .onAppear {
                let open = openWindow
                model.openMainWindow = {
                    open(id: "main")
                    NSApp.activate()
                }
                model.openWindowById = { open(id: $0) }
                // 第一次使用：打開引導（R10.2）
                if !hasCompletedOnboarding { openWindow(id: "onboarding") }
                model.promptAccountIfNeeded()
            }
            // 錄音中不跳帳號的彈窗（R136.4），錄完再跳
            .onChange(of: model.recorder.isRecording) { _, recording in if !recording { model.promptAccountIfNeeded() } }
            .fileImporter(isPresented: $model.showFileImporter,
                          allowedContentTypes: Importer.contentTypes + Importer.otherTypes,
                          allowsMultipleSelection: true) { result in
                if case .success(let urls) = result { model.requestImport(urls) }
            }
            .sheet(isPresented: $model.showImportSheet) { ImportSheet(urls: model.pendingImport) }
            .sheet(isPresented: $model.showExportSheet) { ExportSheet() }
            .sheet(item: $model.shareTarget) { ShareSheet(meetingId: $0.meetingId, startWithEmail: $0.email) }
            .sheet(item: $model.linkImport, onDismiss: { model.linkImport = nil }) { ImportLinkSheet(state: $0) }
            .sheet(isPresented: $model.showAccountSheet) { AccountSheet() }
            .sheet(isPresented: $model.showRediarizeSheet) { RediarizeSheet() }
            .sheet(isPresented: $model.showStopTimerSheet) { StopTimerSheet() }
            .alert("出了一點問題", isPresented: Binding(get: { model.errorMessage != nil },
                                                   set: { if !$0 { model.errorMessage = nil } })) {
                Button("好") {}
            } message: {
                Text(model.errorMessage ?? "")
            }
            .alert("拾音沒有麥克風權限", isPresented: Binding(get: { model.recorder.permissionDenied },
                                                       set: { model.recorder.permissionDenied = $0 })) {
                Button("打開系統設定") { Recorder.openPrivacySettings() }
                Button("取消", role: .cancel) {}
            } message: {
                Text("請到「系統設定 → 隱私權與安全性 → 麥克風」打開「拾音」，再重新開始錄音。")
            }
            .alert("錄音的提醒", isPresented: Binding(get: { model.recorder.failureMessage != nil },
                                                 set: { if !$0 { model.recorder.failureMessage = nil } })) {
                Button("好") {}
            } message: {
                Text(model.recorder.failureMessage ?? "")
            }
            .overlay(alignment: .bottom) {
                VStack(spacing: 8) {
                    UpdateProgressToast()
                    NoticeToast()
                }
                .padding(.bottom, 72)
            }
    }
}

/// 短暫的提示訊息
struct NoticeToast: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let message = model.noticeMessage {
            Text(message)
                .font(.callout)
                .padding(.horizontal, 14)
                .padding(.vertical, 8)
                .background(.regularMaterial, in: Capsule())
                .task(id: message) {
                    try? await Task.sleep(for: .seconds(3))
                    if model.noticeMessage == message { model.noticeMessage = nil }
                }
        }
    }
}

/// 更新下載中、準備安裝時一直顯示（design §12，4.7.1）：網路慢的時候看得出來還在下載
struct UpdateProgressToast: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        switch model.updater.state {
        case .downloading:
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 8) {
                    Image(systemName: "arrow.down.circle")
                    Text(model.updater.progress?.text ?? model.updater.state.label).monospacedDigit()
                    Text("下載好會自動重新開啟").foregroundStyle(.secondary)
                }
                if let fraction = model.updater.progress?.fraction { ProgressView(value: fraction).tint(.signal) } else { ProgressView().progressViewStyle(.linear) }
            }
            .font(.callout)
            .padding(.horizontal, 14)
            .padding(.vertical, 10)
            .frame(maxWidth: 520)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 12))
        case .installing:
            HStack(spacing: 8) {
                ProgressView().controlSize(.small)
                Text(model.updater.state.label)
            }
            .font(.callout)
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
            .background(.regularMaterial, in: Capsule())
        default:
            EmptyView()
        }
    }
}

struct MainView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    @AppStorage("hasSeenGuide") private var hasSeenGuide = false
    @State private var dropTargeted = false

    /// 右邊那一欄：人物頁、多選、會議頁或空白頁
    @ViewBuilder
    private var detailContent: some View {
        if model.sidebarMode == .glossary && !model.showTrash && model.searchQuery.trimmingCharacters(in: .whitespaces).isEmpty {
            // 詞彙表（R129、design §103）
            GlossaryPage()
        } else if model.sidebarMode == .people && !model.showTrash && model.searchQuery.trimmingCharacters(in: .whitespaces).isEmpty {
            // 人物頁（design §60.2）
            if let person = model.peopleOverview.first(where: { $0.id == model.selectedPerson }) {
                PersonPage(person: person).id(person.id)
            } else {
                PeopleEmptyView().toolbar { SettingsToolbarItem() }
            }
        } else if model.multiSelected.count > 1 {
            MultiSelectionView(ids: model.multiSelected).toolbar { SettingsToolbarItem() }
        } else if model.selection == nil, let id = model.selectedShared, let item = model.sharedWithMe.first(where: { $0.id == id }) {
            // 與我分享的預覽（R125.5、design §99.4）
            SharedPreview(item: item).id(item.id).toolbar { SettingsToolbarItem() }
        } else if let detail = model.detail {
            MeetingDetailView(detail: detail)
                .id(detail.meeting.id)
        } else {
            EmptyDetailView().toolbar { SettingsToolbarItem() }
        }
    }

    var body: some View {
        @Bindable var model = model
        NavigationSplitView {
            SidebarView()
                .navigationSplitViewColumnWidth(min: 240, ideal: 280, max: 380)
        } detail: {
            detailContent
        }
        .dropDestination(for: URL.self) { urls, _ in
            model.requestImport(urls)
            return true
        } isTargeted: { dropTargeted = $0 }
        .overlay {
            if dropTargeted {
                RoundedRectangle(cornerRadius: 12)
                    .strokeBorder(Color.celadon, style: StrokeStyle(lineWidth: 3, dash: [8, 6]))
                    .padding(8)
                    .allowsHitTesting(false)
            }
        }
        .onAppear {
            // 完成引導後才自動打開使用說明（只一次）
            if !hasSeenGuide && UserDefaults.standard.bool(forKey: "hasCompletedOnboarding") {
                hasSeenGuide = true
                openWindow(id: "guide")
            }
        }
        // 重新命名、新資料夾的彈窗（R102、design §76）
        .sheet(item: Binding(get: { model.renameTarget }, set: { model.renameTarget = $0 })) { RenameSheet(target: $0) }
        // 資料夾的自動加入條件（design §72）
        .sheet(item: Binding(get: { model.editingFolderRule.map(EditingFolder.init) }, set: { model.editingFolderRule = $0?.id })) {
            FolderRuleSheet(folderId: $0.id)
        }
        // 有新版時詢問（R10.6）
        .alert(String(localized: "拾音 \(model.updater.prompt?.version ?? "") 可以更新了"), isPresented: Binding(
            get: { model.updater.prompt != nil }, set: { if !$0 { model.updater.prompt = nil } })) {
            Button("稍後", role: .cancel) { model.updater.prompt = nil }
            Button("下載並更新") {
                if let manifest = model.updater.prompt {
                    model.updater.prompt = nil
                    model.noticeMessage = String(localized: "正在下載更新，完成後拾音會自動重新打開")
                    Task { await model.updater.install(manifest, model: model) }
                }
            }
        } message: {
            // 更新內容只列前幾項（R10.6、design §12）：tag 的說明中英各一段、每段好幾條，整段放進對話框太長
            Text([ReleaseNotes.text(model.updater.prompt?.notes, english: MeetingLanguage.interface == .en),
                  String(localized: "目前是 \(Updater.currentVersion)。更新時拾音會結束並重新打開，會議資料都會保留。")]
                .filter { !$0.isEmpty }.joined(separator: "\n\n"))
        }
        // 刪除、移除、分成兩場的確認（R106、design §80）：同一種彈窗，取代系統的確認對話框
        .sheet(item: Binding(get: { model.activeConfirmation }, set: { if $0 == nil { model.clearConfirmations() } })) { ConfirmSheet(request: $0) }
        .sheet(item: Binding(get: { model.editingMeeting.map(EditingMeeting.init) }, set: { model.editingMeeting = $0?.id })) {
            MeetingEditSheet(meetingId: $0.id)
        }
        .modifier(ScreenSheets())
    }
}

/// 選了兩場以上的會議（R88、design §62）：能一起做的事
/// 工具列最右邊的齒輪：打開設定（R108.1，同選單列的「設定⋯」、⌘,）。每一種頁面在自己工具列的最後放一個：
/// 掛在外層的話會排到「匯出」「更多」前面
struct SettingsToolbarItem: ToolbarContent {
    var body: some ToolbarContent {
        ToolbarItem(placement: .primaryAction) { SettingsButton() }
            .sharedBackgroundVisibility(.hidden)   // 不畫玻璃膠囊（design §102.1）
    }

    private struct SettingsButton: View {
        @Environment(\.openWindow) private var openWindow

        var body: some View {
            Button { openWindow.settings() } label: { Label("設定", systemImage: "gearshape") }
                .help("設定（⌘,）")
        }
    }
}

struct MultiSelectionView: View {
    @Environment(AppModel.self) private var model
    let ids: [Int64]

    /// 右鍵選單裡「移到資料夾 ›」的那幾項（別的資料夾、新資料夾、移出）
    private var folderEntries: [MenuEntry] {
        for entry in model.meetingMenu(ids) {
            if case .submenu(let items) = entry.kind, entry.title == String(localized: "移到資料夾") { return items }
        }
        return []
    }

    var body: some View {
        ContentUnavailableView {
            Label("已選取 \(ids.count) 場會議", systemImage: "square.stack")
        } description: {
            Text("按住 ⌘ 點選可以加入或取消，按住 ⇧ 點選一次選一段。")
        } actions: {
            HStack {
                if model.showTrash {
                    Button("還原") { model.restore(ids) }
                    Button("永久刪除…", role: .destructive) { model.confirmPurge = ids }
                } else {
                    // 先轉錄這幾場（R122.3、design §96.3）：同選單的第一項
                    if let title = model.prioritizeTitle(ids) {
                        Button(title) { model.prioritizeTranscription(ids, announce: true) }
                    }
                    // 同右鍵的「移到資料夾 ›」（自己畫的選單，R105.5）
                    FloatingMenuDropdown(String(localized: "移到資料夾"), systemImage: "folder", bordered: true) { folderEntries }
                        .foregroundStyle(Color.primary)   // 這個畫面的按鈕預設是強調色，不用（R128.6）
                    Button("移到垃圾桶…", role: .destructive) {
                        model.deleteTargets = ids
                        model.confirmDelete = true
                    }
                }
            }
        }
    }
}

struct SidebarView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var trashTargeted = false

    var body: some View {
        @Bindable var model = model
        VStack(spacing: 0) {
            let searching = !model.searchQuery.trimmingCharacters(in: .whitespaces).isEmpty
            if searching {
                SearchResultsList()
            } else if model.sidebarMode == .people && !model.showTrash {
                peopleList
            } else {
                meetingList
            }
            Divider()
            if model.importingCount > 0 {
                // 大檔案在背景匯入（design §21.13、R20.4）
                HStack(spacing: 8) {
                    ProgressView().controlSize(.small)
                    Text("正在匯入 \(model.importingCount) 個檔案…").foregroundStyle(.secondary)
                    Spacer()
                }
                .font(.callout)
                .padding(.horizontal, 14)
                .padding(.top, 8)
            }
            HStack {
                Button {
                    model.showTrash.toggle()
                    model.selection = nil
                } label: {
                    Label(model.showTrash ? "回到所有會議" : "垃圾桶（\(model.trash.count)）",
                          systemImage: model.showTrash ? "chevron.backward" : "trash")
                }
                .buttonStyle(.borderless)
                .foregroundStyle(trashTargeted ? Color.celadon : .secondary)
                // 會議拖到這裡＝移到垃圾桶（R103.1，可以還原）
                .meetingDrop(enabled: !model.showTrash, targeted: $trashTargeted) { model.moveToTrash($0) }
                Spacer()
                // 匯入放這裡：側邊欄的工具列放不下，會被收進「>>」（design §22.2、R21.5）；垃圾桶裡換成清空（R88.3）
                if model.showTrash {
                    Button { model.confirmEmptyTrash = true } label: {
                        Label("清空垃圾桶…", systemImage: "trash.slash")
                    }
                    .buttonStyle(.borderless)
                    .foregroundStyle(.secondary)
                    .disabled(model.trash.isEmpty)
                } else {
                    // 點字＝匯入檔案；旁邊的箭頭是自己畫的選單，還有「從連結匯入…」（R135、R105.5）
                    HStack(spacing: 0) {
                        Button { model.showFileImporter = true } label: {
                            Label("匯入", systemImage: "square.and.arrow.down")
                        }
                        .buttonStyle(.borderless)
                        FloatingMenuDropdown(name: String(localized: "更多匯入方式"), entries: {
                            [.action(String(localized: "匯入錄音或檔案…"), icon: "square.and.arrow.down", shortcut: "⌘O") { model.showFileImporter = true },
                             .action(String(localized: "從連結匯入…"), icon: "link", shortcut: "⇧⌘O") { model.showLinkImport() }]
                        }) { EmptyView() }
                    }
                    .fixedSize()
                    .foregroundStyle(.secondary)
                    .help("匯入錄音、影片、逐字稿或 .shiyin 封包（⌘O）；箭頭裡可以貼上分享的網址（⇧⌘O）")
                }
            }
            .font(.callout)
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
        }
        .searchable(text: $model.searchQuery, placement: .sidebar, prompt: "搜尋所有會議")
        .onAppear { model.reloadPeopleOverview() }
        .toolbar {
            ToolbarItemGroup {
                RecordingControls()
                // 問所有會議（design §21.8）；錄音中放不下，會被收進「>>」（design §22.2）
                if !model.recorder.isRecording {
                    Button { model.openWindowById?("ask") } label: {
                        Label("提問", systemImage: "questionmark.bubble")
                    }
                    .help("問所有會議，回答附上是哪一場會議、哪個時間點")
                }
            }
            .sharedBackgroundVisibility(.hidden)   // 不畫玻璃膠囊（design §102.1）
        }
    }

    /// 側欄最上面的兩組（design §60.2、R85.1）：所有會議、人物，再來是資料夾。跟資料夾同一種列，
    /// 點了換下面那一段的內容（macOS 的側欄是導覽清單，不放分段控制）
    @ViewBuilder
    private var scopeSections: some View {
        let people = model.sidebarMode == .people
        Section {
            // 所有會議是回到預設的畫面，不畫選到的樣子；人物模式時人物亮
            FolderRow(name: String(localized: "所有會議"), count: model.meetings.count, symbol: "tray.full", selected: false) {
                model.sidebarMode = .meetings
                model.folderFilter = nil
            }
            FolderRow(name: String(localized: "人物"), count: model.peopleOverview.count, symbol: "person.2", selected: people) {
                model.sidebarMode = .people
                model.reloadPeopleOverview()
            }
            // 詞彙表（R129、design §103）：下面的列表照舊是會議
            FolderRow(name: MeetingLanguage.ui(zh: "詞彙", en: "Glossary"), count: model.glossary.count, symbol: "character.book.closed",
                      selected: model.sidebarMode == .glossary, countLabel: String(localized: "\(model.glossary.count) 個詞")) {
                model.sidebarMode = .glossary
            }
        }
        // 段落可以收起；每個資料夾可以在原地展開最近的會議（R101、design §75）。一直顯示，標題右邊「+」建空的資料夾（R104、design §78）
        Section {
            if model.isSectionExpanded("folders") {
                SidebarFolderRows()
                if model.folders.isEmpty {
                    Text("按 + 新增資料夾").font(.callout).foregroundStyle(.secondary).selectionDisabled()
                }
            }
        } header: {
            HStack(spacing: 6) {
                // 段落標題跟「+」在輔助使用裡併成一個元件，按下去要是「+」，收合改成有名字的動作（同會議列表的標題）
                SidebarSectionHeader(title: String(localized: "資料夾"), key: "folders", besideMenu: true)
                Spacer(minLength: 4)
                // 不用 Button：List 裡的 SwiftUI 按鈕會讓整個表格的點擊卡住（見 sidebarClick）
                SidebarHeaderIcon(systemName: "plus")
                    .sidebarClick { model.renameTarget = .newFolder([]) }
                    .padding(.trailing, SidebarHeaderIcon.trailing)
                    .help("新資料夾")
                    .accessibilityElement()
                    .accessibilityAddTraits(.isButton)
                    .accessibilityLabel(Text("新資料夾"))
                    .accessibilityAction { model.renameTarget = .newFolder([]) }
            }
        }
        // 與我分享（R125.5、design §99.4）：有東西時才出現
        if !model.sharedWithMe.isEmpty {
            Section {
                if model.isSectionExpanded("shared") {
                    ForEach(model.sharedWithMe) { item in
                        let selected = model.selection == nil && model.selectedShared == item.id
                        SharedRow(item: item)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .contentShape(Rectangle())
                            .sidebarClick { model.selectShared(item.id) }
                            .floatingRowMenu(selected: selected) { model.sharedMenu(item) }
                            .sidebarSelectableRow(selected: selected)
                    }
                }
            } header: {
                SidebarSectionHeader(title: String(localized: "與我分享"), key: "shared")
            }
        }
    }

    /// 一場會議的列：右邊的「⋯」跟右鍵同一份（R100）；選到的是多選裡的一場時，選單對整個多選
    private func meetingRow(_ row: MeetingRow) -> some View {
        let selected = model.listSelection.contains(row.id)
        return MeetingRowView(row: row, status: model.status(row))
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(Rectangle())
            // 拖到資料夾、其他會議的標題、垃圾桶（R103.1）；在多選裡時拖整個多選。點一下選取（⌘、⇧ 多選）也在這裡，
            // 不經過 List 自己的點擊、拖曳（design §77）。垃圾桶裡的不能拖。把手只蓋內容，不蓋右邊的「⋯」
            .sidebarDragHandle(type: model.showTrash ? nil : .shiyinMeetingIDs, label: row.meeting.displayTitle,
                               data: { Data(model.dragIDs(for: row.id).map(String.init).joined(separator: ",").utf8) }) {
                model.clickMeetingRow(row.id, modifiers: $0)
            }
            // 「⋯」和右鍵：自己畫的選單（R105）；選到的是多選裡的一場時，選單對整個多選
            .floatingRowMenu(selected: selected) { model.meetingMenu(model.dragIDs(for: row.id)) }
            .sidebarSelectableRow(selected: selected)
            .tag(row.id)
    }

    /// 人物模式：上面同樣是所有會議、人物、資料夾，下面是認識的人（design §60.2）
    private var peopleList: some View {
        @Bindable var model = model
        return List(selection: $model.selectedPerson) {
            scopeSections
            Section {
                if model.isSectionExpanded("people") {
                    ForEach(model.peopleOverview) { person in
                        PersonRow(person: person)
                            .floatingRowMenu(selected: model.selectedPerson == person.id) { model.personMenu(person) }
                            .sidebarSelectableRow(selected: model.selectedPerson == person.id)
                            .tag(person.id)
                    }
                    if model.peopleOverview.isEmpty {
                        Text("在逐字稿點「說話者 1」改成名字，或到設定錄一段你自己的聲音，拾音就會記住這個人。")
                            .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                            .selectionDisabled()
                    }
                }
            } header: {
                SidebarSectionHeader(title: String(localized: "人物"), key: "people")
            }
        }
        // 選到一個人時按 Return 重新命名、Delete 移除（R85.7、R100）
        .onKeyPress(.return) { model.sidebarReturn() ? .handled : .ignored }
        .onDeleteCommand { model.sidebarDelete() }
    }

    private var meetingList: some View {
        @Bindable var model = model
        // 多選（R88、design §62）：⌘、⇧ 點選；右鍵在選取的列上是全部
        return List(selection: $model.listSelection) {
            if model.showTrash {
                Text("垃圾桶裡的會議 30 天後會永久刪除").font(.caption).foregroundStyle(.secondary)
            } else {
                scopeSections
            }
            if model.showTrash {
                Section {
                    ForEach(model.filteredMeetings) { row in meetingRow(row) }
                }
            } else {
                // 排序、分組、篩選（R97、design §71）：標題那一列有「顯示方式」，分組時每組一段
                // 會議列表、分組的每一組都可以收起（R101、design §75）
                let groups = model.meetingGroups
                let grouped = model.effectiveGrouping != .none
                let expanded = model.isSectionExpanded("meetings")
                Section {
                    if expanded {
                        if model.meetingFilter.isActive { MeetingFilterBar() }
                        if model.meetingFilter.isActive && model.filteredMeetings.isEmpty { MeetingFilterEmpty() }
                        if model.listShowsOthersOnly && model.filteredMeetings.isEmpty {
                            Text("不在資料夾裡的會議會列在這裡").font(.callout).foregroundStyle(.secondary).selectionDisabled()
                        }
                        if !grouped, let rows = groups.first?.rows {
                            ForEach(rows) { row in meetingRow(row) }
                        }
                    }
                } header: {
                    MeetingListHeader()
                }
                if grouped && expanded {
                    ForEach(groups) { group in
                        let key = AppModel.groupKey(group)
                        Section {
                            if model.isSectionExpanded(key) {
                                ForEach(group.rows) { row in meetingRow(row) }
                            }
                        } header: {
                            SidebarSectionHeader(title: group.title, key: key)
                        }
                    }
                }
            }
        }
        // 鍵盤（R100）：Return 重新命名、Delete 移到垃圾桶（垃圾桶裡是永久刪除），都照現在選到的
        .onKeyPress(.return) { model.sidebarReturn() ? .handled : .ignored }
        .onDeleteCommand { model.sidebarDelete() }
        .overlay {
            if model.filteredMeetings.isEmpty && model.showTrash {
                Text("垃圾桶是空的").foregroundStyle(.secondary)
            }
        }
    }
}

/// 側欄的資料夾列（R9.2）：所有會議、人物點了換下面的列表；資料夾點了在原地展開（R101）。有選單時（資料夾，R100）滑過或選到時
/// 數量的位置換成「⋯」。整列用點擊手勢，不用 Button：List 裡的按鈕會把右鍵當成點擊，右鍵選單出不來
/// （2026-11-16 自己驗收時發現）
struct FolderRow: View {
    @Environment(AppModel.self) private var model
    let name: String
    let count: Int
    let symbol: String
    let selected: Bool
    /// 資料夾（R101）：點了在原地展開、收起，圖示換成打開或關著的資料夾（nil 是所有會議、人物這種一般的列）
    var folder: FolderState? = nil
    /// 拖曳排序用的鍵（R103.2）；nil 不能拖
    var dragKey: String? = nil
    /// 收拖過來的會議、資料夾（排序）、檔案（R103）
    var drop: SidebarRowDrop? = nil
    var menu: (() -> [MenuEntry])? = nil
    /// 輔助使用唸的數量（預設「N 場」；詞彙是「N 個詞」）
    var countLabel: String? = nil
    let action: () -> Void
    @State private var hovering = false
    @State private var dropState: SidebarDropState?
    @State private var height: CGFloat = 28

    /// 輔助使用的值：展開了沒、幾場（右邊不顯示場數）
    private var accessibilityState: String {
        let meetings = countLabel ?? String(localized: "\(count) 場")
        guard let folder else { return meetings }
        return String(localized: "\(folder.expanded ? String(localized: "已展開") : String(localized: "已收起"))、\(meetings)")
    }

    struct FolderState {
        var expanded: Bool
        /// 右上角的標記：齒輪（有自動加入條件）
        var badge: String?
    }

    var body: some View {
        let showMenu = menu != nil && (hovering || selected)
        let state = dropState
        let into = state == .into
        HStack {
            HStack {
                Label {
                    Text(name)
                } icon: {
                    // 拖東西進來時也是打開的資料夾
                    if let folder { FolderGlyph(open: folder.expanded || into, badge: folder.badge) } else { Image(systemName: symbol) }
                }
                // 圖示跟字同色（不用側欄預設的主色）；選到時一塊灰底，拖東西進來時青瓷綠
                .labelStyle(SidebarLabelStyle())
                .foregroundStyle(into ? Color.celadon : .primary)
                // 輔助使用照舊是一顆按鈕（「⋯」另外一顆）；資料夾的值是展開了沒，可以往上、往下移（R103.2）
                .accessibilityAddTraits(selected ? [.isButton, .isSelected] : .isButton)
                // 右邊不顯示場數，輔助使用照樣唸得到
                .accessibilityValue(Text(accessibilityState))
                .accessibilityAction(.default, action)
                .accessibilityActions {
                    if let dragKey {
                        Button("往上移") { model.moveSidebarItem(dragKey, by: -1) }
                        Button("往下移") { model.moveSidebarItem(dragKey, by: 1) }
                    }
                }
                Spacer()
            }
            .contentShape(Rectangle())
            // 可以拖的列（資料夾）蓋拖曳把手：拖了排序，沒拖就是點一下（R103.2、design §77）；其他列（所有會議、人物）
            // 蓋只接點一下的 view，不用 onTapGesture（會讓整個表格的點擊卡住，見 sidebarClick）
            .modifier(FolderRowHandle(name: name, dragKey: dragKey, action: action))
            // 右邊不放場數，滑過或選到時「⋯」
            if let menu {
                FloatingMenuButton(entries: menu)
                    .opacity(showMenu ? 1 : 0)
                    .allowsHitTesting(showMenu)
            }
        }
        .contentShape(Rectangle())
        .modifier(FolderRowContextMenu(menu: menu))
        .onHover { hovering = $0 }
        .sidebarHover(selected: selected)
        // 拖進來：整列一塊青瓷綠的底；排序：上緣或下緣一條線（design §77）
        .background {
            RoundedRectangle(cornerRadius: SidebarHoverModifier.radius, style: .continuous)
                .fill(Color.celadon.opacity(into ? 0.18 : 0))
                .padding(.horizontal, -SidebarHoverModifier.inset.width)
                .padding(.vertical, -SidebarHoverModifier.inset.height)
        }
        .overlay(alignment: state == .after ? .bottom : .top) {
            if state == .before || state == .after {
                Capsule().fill(Color.celadon).frame(height: 2)
                    .padding(.horizontal, -SidebarHoverModifier.inset.width)
                    .offset(y: (state == .before ? -1 : 1) * (SidebarHoverModifier.inset.height + 1))
                    .allowsHitTesting(false)
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { height = $0 }
        .modifier(FolderRowDragModifier(drop: drop, height: height, state: $dropState))
    }
}

/// 有選單的列：右鍵打開自己畫的選單（R105）
private struct FolderRowContextMenu: ViewModifier {
    let menu: (() -> [MenuEntry])?

    func body(content: Content) -> some View {
        if let menu { content.floatingContextMenu(menu) } else { content }
    }
}

/// 有鍵的列蓋拖曳把手
private struct FolderRowHandle: ViewModifier {
    let name: String
    let dragKey: String?
    let action: () -> Void

    func body(content: Content) -> some View {
        if let dragKey {
            content.sidebarDragHandle(type: .shiyinSidebarItem, label: name, data: { Data(dragKey.utf8) }, onClick: action)
        } else {
            content.sidebarClick(action)
        }
    }
}

/// 有 drop 的列收拖過來的會議、資料夾（排序）、檔案
private struct FolderRowDragModifier: ViewModifier {
    let drop: SidebarRowDrop?
    let height: CGFloat
    @Binding var state: SidebarDropState?

    func body(content: Content) -> some View {
        if let drop {
            let types = [drop.meetings != nil ? UTType.shiyinMeetingIDs : nil, drop.item != nil ? .shiyinSidebarItem : nil,
                         drop.files != nil ? .fileURL : nil].compactMap { $0 }
            content.onDrop(of: types, delegate: SidebarRowDropDelegate(drop: drop, height: height, state: $state))
        } else {
            content
        }
    }
}

/// 「移到資料夾」選單：既有的資料夾、新資料夾、移出資料夾（R9.2）
struct FolderMenu: View {
    @Environment(AppModel.self) private var model
    /// nil：目前選取的會議。工具列的選單可能沿用之前建立的，按下時才決定是哪一場，不然會移到上一場會議
    var meetingIds: [Int64]? = nil
    /// 這幾場現在在的資料夾；nil：工具列的選單（按下時才決定是哪幾場）
    var current: CommonFolder? = nil

    private var targets: [Int64] { meetingIds ?? [model.selection].compactMap { $0 } }

    var body: some View {
        Menu("移到資料夾", systemImage: "folder") {
            if meetingIds == nil || current == nil || current == .mixed {
                // 工具列的選單內容不會更新，列出全部資料夾和固定的「移出資料夾」，選到原本的資料夾時 AppModel 會說明；
                // 多選而且在不同資料夾時也是這樣
                ForEach(model.folders, id: \.id) { item in
                    Button(item.name) { model.moveToFolder(targets, folderId: item.id) }
                }
                if !model.folders.isEmpty { Divider() }
                Button("新資料夾…", systemImage: "folder.badge.plus") { if !targets.isEmpty { model.renameTarget = .newFolder(targets) } }
                Button("移出資料夾", systemImage: "minus.circle") { model.moveToFolder(targets, folderId: nil) }
            } else if case .same(let folder) = current {
                let others = model.folders.filter { $0.id != folder }
                ForEach(others, id: \.id) { item in
                    Button(item.name) { model.moveToFolder(targets, folderId: item.id) }
                }
                if !others.isEmpty { Divider() }
                Button("新資料夾…", systemImage: "folder.badge.plus") { if !targets.isEmpty { model.renameTarget = .newFolder(targets) } }
                if let folder {
                    Button("移出「\(model.folderName(folder))」", systemImage: "minus.circle") { model.moveToFolder(targets, folderId: nil) }
                }
            }
        }
    }
}

/// 全文搜尋結果（R9.1）：依會議分組，顯示摘錄
struct SearchResultsList: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let groups = Dictionary(grouping: model.searchResults, by: \.meetingId)
        let order = model.searchResults.map(\.meetingId).reduce(into: [Int64]()) { if !$0.contains($1) { $0.append($1) } }
        // 這幾場的標題和語言先查好，不要每一筆結果都掃一次整份清單
        let meetings = Dictionary(model.meetings.filter { groups[$0.id] != nil }.map { ($0.id, $0.meeting) }, uniquingKeysWith: { a, _ in a })
        List {
            // 還在等、還在查的時候不說找不到（結果是上一次查的）
            if model.searchResults.isEmpty && model.searchedQuery == model.searchQuery {
                Text("找不到「\(model.searchQuery)」").foregroundStyle(.secondary)
            }
            ForEach(order, id: \.self) { meetingId in
                Section(meetings[meetingId]?.displayTitle ?? String(localized: "會議")) {
                    ForEach(groups[meetingId] ?? []) { hit in
                        Button { model.openSearchHit(hit) } label: {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(kindLabel(hit.kind)).font(.caption2).foregroundStyle(.secondary)
                                Text(hit.snippet).font(.callout).lineLimit(3)
                                    .contentGlyphs(meetings[meetingId]?.meetingLanguage ?? .zh)
                            }
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                    }
                }
            }
        }
    }

    private func kindLabel(_ kind: SearchHit.Kind) -> String {
        switch kind {
        case .title: return String(localized: "標題")
        case .segment: return String(localized: "逐字稿")
        case .notes: return String(localized: "會議紀錄")
        case .userNotes: return String(localized: "我的筆記")
        case .screen: return String(localized: "會議中的畫面")
        }
    }
}

struct MeetingRowView: View {
    let row: MeetingRow
    let status: MeetingStatus

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(row.meeting.displayTitle).lineLimit(1).contentGlyphs(row.meeting.meetingLanguage)
            HStack(spacing: 8) {
                Text(shortDate).monospacedDigit().foregroundStyle(.secondary)
                Text(status.label).foregroundStyle(color)
            }
            .font(.caption)
            if case .transcribing(let p?, _) = status {
                ProgressView(value: p).controlSize(.mini).tint(.signal)
            }
        }
        .padding(.vertical, 3)
    }

    private var shortDate: String {
        let parts = row.meeting.meetingDate.split(separator: "-")
        guard parts.count == 3 else { return row.meeting.meetingDate }
        let thisYear = String(Calendar.current.component(.year, from: Date()))
        return parts[0] == thisYear ? "\(parts[1])/\(parts[2])" : "\(parts[0])/\(parts[1])/\(parts[2])"
    }

    private var color: Color {
        switch status {
        case .recording, .failed: return .red
        case .queued, .transcribing, .summarizing, .review: return .signal
        default: return .secondary
        }
    }
}

/// 工具列的錄音按鈕（R1）：可以選錄音來源
struct RecordingControls: View {
    static func sourceLabel(_ source: String) -> String {
        switch source {
        case "both": return String(localized: "麥克風＋電腦聲音（線上會議）")
        case "system": return String(localized: "只錄電腦聲音")
        default: return String(localized: "只錄麥克風")
        }
    }

    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.recordSourceKey) private var source = "mic"
    @AppStorage(AppSettings.defaultMeetingLanguageKey) private var language: MeetingLanguage = .systemDefault
    @AppStorage(AppSettings.liveTranslationKey) private var translating = false
    @AppStorage(AppSettings.inputDeviceKey) private var device = ""

    var body: some View {
        if model.recorder.isRecording {
            // 側邊欄上方的空間很窄，只放「● 經過時間」和停止，避免整組被收進工具列的「>>」
            HStack(spacing: 4) {
                Button {
                    if let id = model.recorder.meetingId { model.reveal(id) }
                } label: {
                    HStack(spacing: 6) {
                        Circle().fill(model.recorder.isPaused ? Color.secondary : .red).frame(width: 8, height: 8)
                        RecorderClock(recorder: model.recorder)
                    }
                }
                .help(model.recorder.isPaused ? "已暫停，點一下打開錄音中的會議" : "錄音中，點一下打開這場會議")
                .accessibilityLabel(model.recorder.isPaused ? "已暫停" : "錄音中")
                Button { model.recorder.stop() } label: { Label("停止", systemImage: "stop.fill") }
                    .help("停止錄音並開始轉錄（⌘R）")
            }
        } else {
            // 這兩個選項是之後錄音的設定，選完畫面不會變，跳一個提示讓人知道選到了。
            // 按鈕和箭頭分成兩個控制項（A11Y1）：分割選單（Menu 的 primaryAction）箭頭那一半在輔助使用裡沒有名字，VoiceOver 讀不出來
            ControlGroup {
                Button { model.startRecording() } label: {
                    Label(MeetingLanguage.ui(zh: "錄音", en: "Record"), systemImage: "record.circle")
                }
                .help("開始錄音（⌘R），用\(language.uiName)辨識；點右邊的箭頭可以改錄音來源和語言")
                Menu {
                    Picker("錄音來源", selection: Binding(get: { source }, set: { value in
                        source = value
                        model.noticeMessage = String(localized: "之後的錄音：\(Self.sourceLabel(value))")
                    })) {
                        ForEach(["mic", "both", "system"], id: \.self) { Text(Self.sourceLabel($0)).tag($0) }
                    }
                    .pickerStyle(.inline)
                    // 麥克風（R58.1、design §38.2）：跟設定頁同一個設定
                    if source != "system" {
                        Picker("麥克風", selection: Binding(get: { device }, set: { model.switchMicrophone($0) })) {
                            MicrophoneOptions(saved: device)
                        }
                        .pickerStyle(.inline)
                    }
                    Picker("會議語言", selection: Binding(get: { language }, set: { value in
                        language = value
                        model.noticeMessage = String(localized: "之後的錄音都用\(value.uiName)")
                    })) {
                        ForEach(MeetingLanguage.allCases) { Text($0.name).tag($0) }
                    }
                    .pickerStyle(.inline)
                    // 即時翻譯（R132.1、design §106.4）：選的會議語言能翻時才有
                    if LiveTranslator.pair(for: language) != nil {
                        Toggle("即時翻譯成\(LiveTranslator.targetName)", isOn: Binding(get: { translating }, set: { model.setTranslation($0) }))
                    }
                } label: {
                    Label("錄音選項", systemImage: "chevron.down")
                }
                .menuIndicator(.hidden)
                .help("錄音來源、麥克風、會議語言")
                .accessibilityLabel(Text("錄音選項"))
            }
            .controlGroupStyle(.navigation)
            // 工具列的選單建立一次就不會更新勾選，選項變了（含接上、拔掉麥克風）就換一個新的選單
            .id("\(source)-\(language.rawValue)-\(device)-\(MicrophoneMonitor.shared.signature)")
        }
    }
}

/// 麥克風的選項（R58、design §38.2）：系統預設（寫出現在是哪一支）、每一支麥克風；存的那支沒接上時也列出來，勾選才看得到。
/// tag 是 UID，系統預設是空字串
struct MicrophoneOptions: View {
    let saved: String

    var body: some View {
        let monitor = MicrophoneMonitor.shared
        if let name = monitor.defaultInput?.name {
            Text("系統預設（\(name)）").tag("")
        } else {
            Text("系統預設").tag("")
        }
        ForEach(monitor.inputs) { Text($0.name).tag($0.uid) }
        if !saved.isEmpty && !monitor.inputs.contains(where: { $0.uid == saved }) {
            Text("之前選的麥克風（沒有接上，會用系統預設）").tag(saved)
        }
    }
}

struct EmptyDetailView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        if model.showTrash {
            ContentUnavailableView("垃圾桶", systemImage: "trash", description: Text("選一場會議來還原或永久刪除。"))
        } else if model.meetings.isEmpty {
            ContentUnavailableView {
                Label("還沒有會議", systemImage: "waveform")
            } description: {
                Text("按「錄音」開始，或把錄音檔拖進來。")
            } actions: {
                HStack {
                    Button("開始錄音") { model.startRecording() }
                        .buttonStyle(.borderedProminent)
                    Button("匯入錄音…") { model.showFileImporter = true }
                    Button("看使用說明") { openWindow(id: "guide") }
                }
            }
        } else {
            ContentUnavailableView("從左邊選一場會議", systemImage: "waveform",
                                   description: Text("也可以把新的錄音檔拖進來。"))
        }
    }
}

/// 從視窗匯入時的對話框
struct ImportSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let urls: [URL]
    @State private var title = ""
    @State private var date = Date()
    @State private var participants = ""
    @State private var templateId = AppSettings.defaultTemplate
    @State private var language = AppSettings.defaultMeetingLanguage
    @State private var speakerCount = 0

    var body: some View {
        // 同其他彈窗的樣子（R106、design §80）
        VStack(alignment: .leading, spacing: 16) {
            SheetHeader(title: urls.count == 1 ? String(localized: "匯入錄音") : String(localized: "匯入 \(urls.count) 個錄音檔"),
                        onClose: { model.pendingImport = []; dismiss() })
            VStack(alignment: .leading, spacing: 4) {
                ForEach(urls, id: \.self) { url in
                    Label(url.lastPathComponent, systemImage: "waveform").lineLimit(1).truncationMode(.middle)
                }
            }
            .foregroundStyle(.secondary)
            if urls.count == 1 {
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "標題"))
                    SheetTextField(placeholder: String(localized: "選填，沒填就由整理時命名"), text: $title)
                }
            }
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "會議日期"))
                    if urls.count == 1 {
                        SheetDateField(label: String(localized: "會議日期"), date: $date)
                    } else {
                        Text("依各檔案的檔名或修改日期").font(.system(size: 15)).foregroundStyle(.secondary)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .sheetFieldBox()
                    }
                }
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "大約幾個人"))
                    // 先填人數（design §26.2）
                    SheetMenuField(options: [(0, String(localized: "自動判斷"))] + (2...12).map { ($0, String(localized: "\($0) 人")) },
                                   selection: $speakerCount)
                        .help("人多、吵雜或手機放在桌上錄音時，先告訴拾音大約幾個人，說話者會分得比較準")
                }
            }
            VStack(alignment: .leading, spacing: 6) {
                SheetFieldLabel(String(localized: "與會者"))
                SheetTextField(placeholder: String(localized: "選填，用逗號分隔"), text: $participants)
            }
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "範本"))
                    SheetMenuField(options: model.templates.map { ($0.id, $0.displayName) }, selection: $templateId)
                }
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "會議語言"))
                    SheetMenuField(options: MeetingLanguage.allCases.map { ($0, $0.name) }, selection: $language)
                        .help("決定轉錄和會議紀錄用的語言")
                }
            }
            HStack(spacing: 10) {
                Spacer()
                Button("取消") {
                    model.pendingImport = []
                    dismiss()
                }
                .buttonStyle(SheetPillButtonStyle(.secondary))
                .keyboardShortcut(.cancelAction)
                Button("匯入並開始轉錄") {
                    model.confirmImport(ImportOptions(title: title, date: urls.count == 1 ? DateText.string(date) : nil,
                                                      participants: participants, templateId: templateId, language: language,
                                                      minSpeakers: speakerCount == 0 ? nil : speakerCount))
                }
                .buttonStyle(SheetPillButtonStyle(.primary))
                .keyboardShortcut(.defaultAction)
            }
        }
        .sheetChrome(width: 480)
        .onAppear {
            if let first = urls.first,
               let inferred = DateText.date(Importer.inferDate(filename: first.lastPathComponent, modified: Importer.modificationDate(first))) {
                date = inferred
            }
        }
    }
}

/// 正在編輯條件的資料夾（sheet(item:) 要 Identifiable）
struct EditingFolder: Identifiable {
    let id: Int64
}
