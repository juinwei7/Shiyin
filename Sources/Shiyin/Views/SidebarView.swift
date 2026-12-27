import SwiftUI
import UniformTypeIdentifiers

// 側欄：會議清單、資料夾、人物、詞彙的入口（從 MainWindow.swift 分出來，2026-12-01）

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
            // 雲端紀錄的同步狀態（design §117.5）：同步中、失敗、空間滿了才出現
            CloudSyncStatus()
            HStack {
                Button {
                    model.showTrash.toggle()
                    model.selection = nil
                } label: {
                    // 英文「Back to All Meetings」加上右邊的「Empty Trash…」在側欄放不下、會折成兩行：前面有返回的箭頭，只寫「All Meetings」
                    Label(model.showTrash ? MeetingLanguage.ui(zh: "回到所有會議", en: "All Meetings") : String(localized: "垃圾桶（\(model.trash.count)）"),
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
                    // 點了跳自己畫的選單：匯入檔案、從網址匯入（R156.12、D249，原本點字直接選檔，網址匯入藏在箭頭裡找不到）
                    FloatingMenuDropdown(String(localized: "匯入"), systemImage: "square.and.arrow.down",
                                         help: String(localized: "匯入錄音、影片、逐字稿或 .shiyin 封包（⌘O），或從網址匯入影片、音檔（⇧⌘O）")) {
                        [.action(String(localized: "匯入錄音或檔案…"), icon: "square.and.arrow.down", shortcut: "⌘O") { model.showFileImporter = true },
                         .action(String(localized: "從網址匯入…"), icon: "link", shortcut: "⇧⌘O",
                                 detail: String(localized: "影片、音檔、分享連結")) { model.showLinkImport() }]
                        // iCloud 同步（R147.7）：沒打開時打開設定，打開了馬上同步一次；沒有 iCloud 權限的版本沒有這一項（R147.1）
                        + (ICloudSync.supported ? [.action(String(localized: "iCloud 同步"), icon: "icloud") { model.syncICloudNow() }] : [])
                    }
                    .foregroundStyle(.secondary)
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
                        // 一行說怎麼做（R160.10）：長的說明在右邊的空白頁，側欄放不下會被截斷
                        Text("點逐字稿裡的說話者來認人")
                            .font(.callout).foregroundStyle(.secondary).lineLimit(2)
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
                // 英文比側欄寬：折成兩行，不要截掉後半句（「…deleted permanently afte…」）。側欄的列預設只有一行，要明寫
                Text("垃圾桶裡的會議 30 天後會永久刪除").font(.caption).foregroundStyle(.secondary).lineLimit(3)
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
                        // 看著共用資料夾：最上面一行「還有 N 場是同事放的・在網頁上看」（R151.3）
                        if let folder = model.folderFilter, model.folderRecord(folder)?.sharedOthers ?? 0 > 0 {
                            SharedOthersLine(folderId: folder).selectionDisabled()
                        }
                        if model.meetingFilter.isActive { MeetingFilterBar() }
                        let empty = groups.allSatisfy(\.rows.isEmpty)   // 篩選、排序只算一次
                        if model.meetingFilter.isActive && empty { MeetingFilterEmpty() }
                        if model.listShowsOthersOnly && empty {
                            // 英文比側欄寬（「Meetings that aren't in a folder ap…」）：可以折成兩行
                            Text("不在資料夾裡的會議會列在這裡").font(.callout).foregroundStyle(.secondary).lineLimit(2).selectionDisabled()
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
            if model.showTrash && model.filteredMeetings.isEmpty {
                Text("垃圾桶是空的").foregroundStyle(.secondary)
            }
        }
    }
}
