import SwiftUI

/// 會議列表的「顯示方式」：排序、分組、篩選（R97、design §71）。選單列的「顯示方式」放成三個子選單（系統選單）；
/// 列表上方的按鈕是自己畫的選單（`entries(_:)`，R105.5）
struct MeetingListMenu: View {
    let model: AppModel
    var submenus = false

    var body: some View {
        if submenus {
            // 選單列：Picker 的選單樣式就是有打勾的子選單（inline 會在子選單頭尾多出分隔線）
            sortPicker.pickerStyle(.menu)
            groupingPicker.pickerStyle(.menu)
                .disabled(model.showTrash)
            Menu("篩選") { filters }
                .disabled(model.showTrash)
        } else {
            // inline 的 Picker 自己會帶段落標題和分隔線；再包一層 Section 會多出連續好幾條分隔線（2026-11-16 自己驗收時發現）
            sortPicker.pickerStyle(.inline)
            if !model.showTrash {
                groupingPicker.pickerStyle(.inline)
                Section("篩選") { filters }
            }
        }
    }

    private var sortPicker: some View {
        @Bindable var model = model
        return Picker("排序方式", selection: $model.meetingSort) {
            ForEach(MeetingSort.allCases) { Text($0.label).tag($0) }
        }
    }

    /// 看某個資料夾時不能依資料夾分組，打勾的是實際用的
    private var groupingPicker: some View {
        Picker("分組方式", selection: Binding(get: { model.effectiveGrouping }, set: { model.meetingGrouping = $0 })) {
            ForEach(model.availableGroupings) { Text($0.label).tag($0) }
        }
    }

    @ViewBuilder
    private var filters: some View {
        @Bindable var model = model
        Toggle("有待確認的", isOn: $model.meetingFilter.needsReview)
        // 沒有設定「我」時不出現（R97.3）
        if model.myName != nil {
            Toggle("有我的待辦的", isOn: $model.meetingFilter.myActionItems)
        }
        if !model.peopleOverview.isEmpty {
            Picker("有誰參加", selection: $model.meetingFilter.personId) {
                Text("不限").tag(Int64?.none)
                Divider()
                ForEach(model.peopleOverview) { person in
                    Text(person.isMe ? String(localized: "\(person.name)（我）") : person.name).tag(Optional(person.id))
                }
            }
            .pickerStyle(.menu)
        }
        Picker("範本", selection: $model.meetingFilter.templateId) {
            Text("不限").tag(String?.none)
            Divider()
            ForEach(model.templates) { template in
                Text(template.displayName).tag(Optional(template.id))
            }
        }
        .pickerStyle(.menu)
        if model.meetingFilter.isActive {
            Divider()
            Button("清除篩選") { model.meetingFilter = MeetingFilter() }
        }
    }
}

extension MeetingListMenu {
    /// 列表上方「顯示方式」的自己畫的選單（R105.5、design §79）：排序、分組、篩選三段，選到的打勾；有誰參加、範本是子選單
    @MainActor
    static func entries(_ model: AppModel) -> [MenuEntry] {
        var entries: [MenuEntry] = [.header(String(localized: "排序方式"))]
        entries += MenuEntry.choices(MeetingSort.allCases.map { ($0, $0.label) }, selected: model.meetingSort) { model.meetingSort = $0 }
        // 垃圾桶裡只能排序
        guard !model.showTrash else { return entries }
        // 看某個資料夾時不能依資料夾分組，打勾的是實際用的
        entries += [.divider, .header(String(localized: "分組方式"))]
        entries += MenuEntry.choices(model.availableGroupings.map { ($0, $0.label) }, selected: model.effectiveGrouping) { model.meetingGrouping = $0 }
        entries += [.divider, .header(String(localized: "篩選"))]
        let filter = model.meetingFilter
        entries.append(.toggle(String(localized: "有待確認的"), isOn: filter.needsReview) { model.meetingFilter.needsReview = $0 })
        // 沒有設定「我」時不出現（R97.3）
        if model.myName != nil {
            entries.append(.toggle(String(localized: "有我的待辦的"), isOn: filter.myActionItems) { model.meetingFilter.myActionItems = $0 })
        }
        if !model.peopleOverview.isEmpty {
            let pick: (Int64?) -> Void = { model.meetingFilter.personId = $0 }
            let people = model.peopleOverview.map { person in
                (value: Optional(person.id), title: person.isMe ? String(localized: "\(person.name)（我）") : person.name)
            }
            entries.append(.submenu(String(localized: "有誰參加"),
                                    MenuEntry.choices([(nil, String(localized: "不限"))], selected: filter.personId, pick) + [.divider]
                                        + MenuEntry.choices(people, selected: filter.personId, pick)))
        }
        let pickTemplate: (String?) -> Void = { model.meetingFilter.templateId = $0 }
        entries.append(.submenu(String(localized: "範本"),
                                MenuEntry.choices([(nil, String(localized: "不限"))], selected: filter.templateId, pickTemplate) + [.divider]
                                    + MenuEntry.choices(model.templates.map { (Optional($0.id), $0.displayName) }, selected: filter.templateId, pickTemplate)))
        if filter.isActive {
            entries += [.divider, .action(String(localized: "清除篩選")) { model.meetingFilter = MeetingFilter() }]
        }
        return entries
    }
}

/// 列表上方的「顯示方式」按鈕：細線的滑桿圖示（同「資料夾」的「+」），按了打開自己畫的選單；篩選中是青瓷綠
private struct MeetingListOptionsButton: View {
    let model: AppModel
    @State private var box = MenuAnchorBox()

    var body: some View {
        Button {
            if let view = box.view { FloatingMenuController.shared.show(MeetingListMenu.entries(model), below: view) }
        } label: {
            SidebarHeaderIcon(systemName: "slider.horizontal.3", active: model.meetingFilter.isActive)
                .background(MenuAnchor(box: box))
        }
        // 側欄的 List 裡不用 .plain 的 Button（design §77），同列右邊的「⋯」
        .buttonStyle(.borderless)
        .fixedSize()
        .help("排序、分組、篩選會議")
        .accessibilityLabel(Text("顯示方式"))
        #if DEBUG
        .onAppear { FloatingMenuDropdownRegistry.shared.add(String(localized: "顯示方式"), box: box) { MeetingListMenu.entries(model) } }
        #endif
    }
}

/// 會議那一段的標題：「所有會議」或資料夾名稱、分組方式，右邊「顯示方式」按鈕；篩選中按鈕變實心（design §71）
struct MeetingListHeader: View {
    @Environment(AppModel.self) private var model
    @State private var dropTargeted = false

    var body: some View {
        HStack(spacing: 6) {
            // 名稱是收合的按鈕（R101、design §75）；右邊的「顯示方式」不動。會議拖到這裡＝移進現在看的地方，
            // 「其他會議」是移出資料夾（R103.1）
            SidebarSectionHeader(title: title, key: "meetings", besideMenu: true)
                .foregroundStyle(dropTargeted ? Color.celadon : Color.secondary)
            Spacer(minLength: 4)
            MeetingListOptionsButton(model: model)
                .padding(.trailing, SidebarHeaderIcon.trailing)
        }
        .contentShape(Rectangle())
        .meetingDrop(enabled: model.listHeaderAcceptsMeetings, targeted: $dropTargeted) { model.dropOnListHeader($0) }
    }

    private var title: String {
        // 下面只放資料夾以外的會議時叫「其他會議」（R101.6）
        // 子資料夾寫完整路徑（R153）
        let scope = model.folderFilter.map { model.folderPathText($0) }
            ?? (model.listShowsOthersOnly ? String(localized: "其他會議") : String(localized: "所有會議"))
        let grouping = model.effectiveGrouping
        return grouping == .none ? scope : scope + "・" + grouping.label
    }
}

/// 篩選中的那一列（列表最上面）：「篩選：有待確認、王小明 有參加」，✕ 清掉（R97.3）
struct MeetingFilterBar: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Image(systemName: "line.3.horizontal.decrease").foregroundStyle(Color.celadon)
            Text("篩選：\(model.filterSummary)")
                .lineLimit(2)
                .frame(maxWidth: .infinity, alignment: .leading)
            Button { model.meetingFilter = MeetingFilter() } label: {
                Image(systemName: "xmark.circle.fill").foregroundStyle(.secondary)
            }
            .buttonStyle(.borderless)
            .help("清除篩選")
            .accessibilityLabel(Text("清除篩選"))
        }
        .font(.callout)
        .selectionDisabled()
    }
}

/// 篩選後沒有會議（R97.3）：說明、清除篩選
struct MeetingFilterEmpty: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("沒有符合篩選的會議").foregroundStyle(.secondary)
            Button("清除篩選") { model.meetingFilter = MeetingFilter() }
                .buttonStyle(.borderless)
                .foregroundStyle(.primary)
        }
        .font(.callout)
        .padding(.vertical, 4)
        .selectionDisabled()
    }
}
