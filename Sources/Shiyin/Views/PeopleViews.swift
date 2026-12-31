import SwiftUI

/// 側欄的一個人（design §60.2、R85.1）：頭像、名字、一起開過幾場和最近一場
struct PersonRow: View {
    let person: PersonOverview

    var body: some View {
        HStack(spacing: 10) {
            PersonAvatar(name: person.name, color: Color.person(person.name), size: 26, isMe: person.isMe, scales: false)
            VStack(alignment: .leading, spacing: 1) {
                Text(person.isMe ? String(localized: "\(person.name)（我）") : person.name).lineLimit(1)
                Text(PersonPage.summaryLine(person)).font(.caption).foregroundStyle(.secondary).lineLimit(1)
            }
        }
        .padding(.vertical, 2)
    }
}

/// 人物頁（design §60.2、R85.2）：一起開過的會議、他負責的待辦，在這裡改名、合併、刪除聲音特徵
struct PersonPage: View {
    @Environment(AppModel.self) private var model
    let person: PersonOverview
    @State private var meetings: [PersonMeeting] = []
    @State private var items: [PersonActionItem] = []
    /// 兩段先列最近幾條（R85.8、D271）：主視窗照人重建這一頁（.id(person.id)），換人就收回；不存設定（記住展開的話，待辦多的人又把會議擠下去）
    @State private var showAllItems = false
    @State private var showAllMeetings = false
    /// 這一頁讀的是第幾次的待辦（model.personItemsChanged）
    @State private var loadedChange = 0

    static let previewCount = 5

    var body: some View {
        ReadingColumn {
            header
            // 按「儲存」才發現那一條不在了（重新整理過）：打的字在這裡
            if let lost = model.lostNoteDraft, lost.personPage == person.id { LostNoteDraftBanner(meetingId: lost.meetingId) }
            NotesSection(title: String(localized: "負責的待辦")) {
                if !items.isEmpty {
                    Button("加到提醒事項", systemImage: "checklist") { model.addPersonItemsToReminders(items) }
                        .buttonStyle(.borderless)
                        .foregroundStyle(.secondary)
                        .font(.callout)
                        .disabled(model.addingReminders)
                        .help("把這些待辦加到「提醒事項」app 的「\(Reminders.listTitle)」列表，加過的不會重複加")
                }
            } content: {
                if items.isEmpty {
                    Text("會議紀錄裡還沒有這個人負責的待辦。").foregroundStyle(.secondary)
                } else {
                    // 表格和「顯示全部」放在同一張卡片裡（NotesSection 的每個子元件各是一張）
                    VStack(alignment: .leading, spacing: 8) {
                        itemsGrid
                        if items.count > Self.previewCount {
                            showAllButton(showAllItems ? String(localized: "只顯示最近 \(Self.previewCount) 條") : String(localized: "顯示全部 \(items.count) 條")) {
                                showAllItems.toggle()
                            }
                        }
                    }
                }
            }
            NotesSection(title: MeetingLanguage.ui(zh: "會議", en: "Meetings")) {
                VStack(alignment: .leading, spacing: 8) {
                    ForEach(showAllMeetings ? meetings : Array(meetings.prefix(Self.previewCount))) { entry in
                        Button { model.openFromPersonPage(entry.id) } label: {
                            HStack(alignment: .firstTextBaseline, spacing: 14) {
                                Text(entry.meeting.meetingDate).monospacedDigit().foregroundStyle(.secondary)
                                Text(entry.meeting.displayTitle).meetingText().lineLimit(1)
                                Spacer(minLength: 12)
                                Text(Self.spoke(entry.seconds)).font(.callout).foregroundStyle(.secondary)
                                // 這場的聲音拿來認他（R130.4）
                                Image(systemName: "waveform")
                                    .font(.system(size: 11))
                                    .foregroundStyle(.secondary)
                                    .opacity(entry.usesVoice ? 1 : 0)
                                    .help("用這場的聲音認得他")
                                    .accessibilityHidden(!entry.usesVoice)
                                    .accessibilityLabel(Text("用這場的聲音認得他"))
                            }
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .help("打開這場會議")
                        .floatingRowMenu { meetingMenu(entry) }
                    }
                    if meetings.count > Self.previewCount {
                        showAllButton(showAllMeetings ? String(localized: "只顯示最近 \(Self.previewCount) 場") : String(localized: "顯示全部 \(meetings.count) 場")) {
                            showAllMeetings.toggle()
                        }
                    }
                }
            }
        }
        .showsNoteItemEdit()
        // 文字按鈕、選單用一般的字色（R128.6，同會議頁）
        .tint(Color.primary)
        .navigationTitle(person.name)
        // 改名、合併、刪除放在工具列右上角的「更多」，跟會議頁同一個位置
        .toolbar {
            ToolbarItem(placement: .primaryAction) { moreMenu }
                .sharedBackgroundVisibility(.hidden)
            SettingsToolbarItem()
        }
        .task(id: person) {
            load()
            model.restorePersonItemEdit(among: items)
            // 上次改到一半的在比較後面：直接展開，存好之後那一條還看得到
            if items.dropFirst(Self.previewCount).contains(where: isEditing) { showAllItems = true }
        }
        // 那一場的紀錄在別處變了（別台同步進來、整理好了）：這一頁列的跟著換；正在改的那一條跟到新的位置（load）
        .onChange(of: model.meetings) { load() }
        .onChange(of: model.personItemsChanged) { if model.personItemsChanged != loadedChange { load() } }
    }

    private func isEditing(_ entry: PersonActionItem) -> Bool { model.noteItemEdit?.isItem(entry) == true }

    /// 正在改的那一條挪了位置也是同一列（HeldRows）
    private func rowID(_ entry: PersonActionItem) -> String {
        guard let edit = model.noteItemEdit, edit.meetingId == entry.meeting.id, case .actionItems(let row) = edit.row.item, case .actionItems(let now) = edit.ref else { return entry.id }
        var held = HeldRows<Int>()
        held.hold(now, as: row)
        return PersonActionItem.id(edit.meetingId, held[entry.index])
    }

    /// 先列最近 5 條；正在改的那一條收起清單時也留著，不然打的字像是不見了
    private var shownItems: [PersonActionItem] {
        showAllItems ? items : items.enumerated().filter { $0.offset < Self.previewCount || isEditing($0.element) }.map(\.element)
    }

    /// 「顯示全部 N 條」「只顯示最近 5 條」：同「加到提醒事項」的文字按鈕
    private func showAllButton(_ title: String, action: @escaping () -> Void) -> some View {
        Button(title, action: action)
            .buttonStyle(.borderless)
            .foregroundStyle(.secondary)
            .font(.callout)
            .padding(.top, 2)
    }

    /// 頭像、名字、摘要；改名、合併、刪除收在右邊的「更多」（同會議頁的「更多」，破壞性的動作不跟其他並排）
    private var header: some View {
        HStack(alignment: .center, spacing: 16) {
            PersonAvatar(name: person.name, color: Color.person(person.name), size: 52, isMe: person.isMe, scales: false)
            VStack(alignment: .leading, spacing: 4) {
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Text(person.name).contentTitleFont(26).textSelection(.enabled).lineLimit(1)
                    QuietIconButton(systemImage: "pencil", label: String(localized: "重新命名")) { model.renameTarget = .person(person.id) }
                    if person.isMe {
                        Text("我").font(.callout).foregroundStyle(.secondary)
                    }
                }
                Text(Self.summaryLine(person, long: true) + Self.voiceLine(person)).font(.callout).foregroundStyle(.secondary)
                actions
            }
            Spacer(minLength: 0)
        }
        .padding(.bottom, 4)
    }

    /// 標題下面看得到的動作（R100）：合併到、移除這個人；重新命名是名字旁的鉛筆，右上角「更多」照舊
    private var actions: some View {
        let others = model.peopleOverview.filter { $0.id != person.id }
        return HStack(spacing: 16) {
            if !others.isEmpty {
                // 自己畫的選單（R105.5）；滑過的淡底多出來的內距往左收，字跟上面的說明對齊
                FloatingMenuDropdown(String(localized: "合併到"), systemImage: "arrow.triangle.merge", help: String(localized: "同一個人被記成兩個名字時，合併成一個")) {
                    others.map { other in
                        .action(other.name) {
                            model.confirmMergePerson(person.id, into: other)
                        }
                    }
                }
                .padding(.leading, -6)
            }
            Button("移除這個人…", systemImage: "person.badge.minus", role: .destructive) { model.confirmRemovePerson = person.id }
                .foregroundStyle(.red)
        }
        .buttonStyle(.borderless)
        .font(.callout)
        .padding(.top, 4)
    }

    private var moreMenu: some View {
        Menu {
            PersonMenuItems(person: person)
        } label: {
            Label("更多", systemImage: "ellipsis.circle")
        }
        .accessibilityLabel(Text("更多"))
        .help("重新命名、跟另一個名字合併（同一個人被記成兩個名字時）、移除這個人")
    }

    /// 他負責的待辦：事項、期限、哪一場會議和時間點（點了打開那場、從那裡播放）。事項雙擊就地改、右鍵和「⋯」改刪（R85.9）
    private var itemsGrid: some View {
        Grid(alignment: .leadingFirstTextBaseline, horizontalSpacing: 18, verticalSpacing: 9) {
            GridRow {
                Text("事項")
                Text("期限")
                Text("會議")
            }
            .contentFont(.caption)
            .foregroundStyle(.secondary)
            Divider().gridCellUnsizedAxes(.horizontal)
            ForEach(shownItems.map { (id: rowID($0), entry: $0) }, id: \.id) { row in
                let entry = row.entry
                GridRow {
                    itemCell(entry)
                    Text(entry.item.due.isEmpty ? "—" : entry.item.due).monospacedDigit()
                        .foregroundStyle(entry.item.due.isEmpty ? .secondary : .primary)
                    Button {
                        model.openFromPersonPage(entry.meeting.id ?? 0, seconds: TimeFormat.seconds(entry.item.time))
                    } label: {
                        HStack(spacing: 6) {
                            Text(entry.meeting.displayTitle).lineLimit(1)
                            if !entry.item.time.isEmpty { Text(entry.item.time).monospacedDigit().foregroundStyle(.secondary) }
                        }
                    }
                    .buttonStyle(.plain)
                    .font(.callout)
                    .help("打開這場會議，跳到這裡")
                }
            }
        }
    }

    /// 事項那一格：能直接改的不開文字選取（同會議頁，要拷貝用右鍵）；改的時候換成就地編輯的框（跟會議頁同一份狀態，design §60.2）
    @ViewBuilder
    private func itemCell(_ entry: PersonActionItem) -> some View {
        if isEditing(entry) {
            NoteItemEditor { model.savePersonItemEdit($0) }
        } else {
            Text(entry.item.task).meetingText().fixedSize(horizontal: false, vertical: true)
                .frame(maxWidth: .infinity, alignment: .leading)
                .contentShape(Rectangle())
                .onTapGesture(count: 2) { model.beginPersonItemEdit(entry, among: items) }
                .floatingRowMenu { model.personItemMenu(entry) { model.beginPersonItemEdit(entry, among: items) } }
        }
    }

    private func load() {
        model.settlePersonItemEdit()   // 刪掉一條，後面的位置會往前移：改到一半的編輯框不能跑到別條上
        loadedChange = model.personItemsChanged
        meetings = (try? model.db.personMeetings(person.id)) ?? []
        items = (try? model.db.personActionItems(person.name)) ?? []
    }

    /// 「N 場會議・最近 <日期>」；人物頁上方用長的寫法
    static func summaryLine(_ person: PersonOverview, long: Bool = false) -> String {
        guard let date = person.lastMeetingDate else {
            return person.isMe ? String(localized: "錄過你的聲音，還沒有一起開過會議") : String(localized: "還沒有一起開過會議")
        }
        return long ? String(localized: "一起開過 \(person.meetingCount) 場會議，最近 \(date)")
            : String(localized: "\(person.meetingCount) 場會議・最近 \(date)")
    }

    /// 「・用 M 場的聲音認得他」（R130.5）；錄過我的聲音的加「和錄的聲音」
    static func voiceLine(_ person: PersonOverview) -> String {
        switch (person.voiceMeetings, person.isMe) {
        case (0, false): return ""
        case (0, true): return String(localized: "・用錄的聲音認得他")
        case (let n, false): return String(localized: "・用 \(n) 場的聲音認得他")
        case (let n, true): return String(localized: "・用 \(n) 場的聲音和錄的聲音認得他")
        }
    }

    /// 會議列的右鍵和「⋯」（R130.4）：用／不要用這場的聲音認他、打開這場會議
    private func meetingMenu(_ entry: PersonMeeting) -> [MenuEntry] {
        var entries: [MenuEntry] = []
        if AppSettings.voiceprints {
            if entry.usesVoice {
                entries.append(.action(String(localized: "不要用這場的聲音認他"), icon: "waveform.slash") {
                    model.setMeetingVoice(personId: person.id, meeting: entry.meeting, on: false)
                    load()
                })
            } else if entry.canUseVoice {
                entries.append(.action(String(localized: "用這場的聲音認他"), icon: "waveform") {
                    model.setMeetingVoice(personId: person.id, meeting: entry.meeting, on: true)
                    load()
                })
            }
            if !entries.isEmpty { entries.append(.divider) }
        }
        return entries + model.meetingLinkMenu(entry.meeting)
    }

    static func spoke(_ seconds: Double) -> String {
        let minutes = Int((seconds / 60).rounded())
        return minutes < 1 ? String(localized: "說了不到 1 分鐘") : String(localized: "說了 \(minutes) 分鐘")
    }
}

/// 一個人的動作（R85.7）：人物頁的「更多」和側欄人物列的右鍵選單共用
struct PersonMenuItems: View {
    @Environment(AppModel.self) private var model
    let person: PersonOverview

    var body: some View {
        Group {
            let others = model.peopleOverview.filter { $0.id != person.id }
            Button("重新命名…", systemImage: "pencil") {
                model.selectedPerson = person.id
                model.renameTarget = .person(person.id)
            }
            if !others.isEmpty {
                Menu("合併到", systemImage: "person.2") {
                    ForEach(others) { other in
                        Button(other.name) {
                            model.confirmMergePerson(person.id, into: other)
                        }
                    }
                }
            }
            Divider()
            DestructiveMenuButton(String(localized: "移除這個人…"), systemImage: "person.crop.circle.badge.minus") { model.confirmRemovePerson = person.id }
        }
        .menuIcons()
    }
}

/// 人物模式、還沒選人時的右邊（design §60.2）；還沒有人時說明怎麼認人、可以直接錄自己的聲音（R160.10，同「還沒有會議」）
struct PeopleEmptyView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        if model.peopleOverview.isEmpty {
            ContentUnavailableView {
                Label("還沒有認識的人", systemImage: "person.2")
            } description: {
                // 說明的寬度只放得下約 13 個字：自己在逗號後換行（同「還沒有會議」）
                Text("在逐字稿點「說話者 1」改成名字，\n拾音就會記住他的聲音。\n先錄一段自己的聲音，\n第一場會議就認得你。")
            } actions: {
                Button("錄一段我的聲音…") {
                    model.requestEnrollVoice = true
                    openWindow.settings(.transcription)
                }
                .disabled(!AppSettings.voiceprints || model.recorder.isRecording)
                .help(!AppSettings.voiceprints ? String(localized: "先到「設定 → 轉錄」打開「記住說話者的聲音」")
                      : model.recorder.isRecording ? String(localized: "錄音中不能錄（麥克風在用）") : "")
            }
        } else {
            ContentUnavailableView("選一個人", systemImage: "person.2", description: Text("看一起開過的會議和負責的待辦。"))
        }
    }
}
