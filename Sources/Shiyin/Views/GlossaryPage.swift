import SwiftUI

/// 主視窗側欄的「詞彙」（R129、R138、design §103、§110）：清單為主——頁首、找或新增的框、群組那一排、詞的清單。
/// 點一下選、⌘／⇧ 多選、雙擊就地改；Return 改名、Delete 刪除、↑↓、⌘A、Esc；右鍵和滑過出現的「⋯」同一份選單
struct GlossaryPage: View {
    @Environment(AppModel.self) private var model
    @FocusState private var findFocused: Bool
    @FocusState private var listFocused: Bool
    @FocusState private var termFocused: Bool
    /// ⇧ 點選、⇧↑↓ 從這一列算起
    @State private var anchor: Int64?
    @State private var plusHovered = false
    /// 清單卡片的寬度：決定分幾欄（design §110）
    @State private var listWidth: CGFloat = 0
    /// 就地改一個詞（R100）：雙擊、Return、右鍵「重新命名…」
    @State private var editingTerm: Int64?
    @State private var termText = ""
    /// 群組的新增、改名彈窗（design §100.3）
    @State private var groupSheet: RenameTarget?
    @AppStorage(AppSettings.glossarySortKey) private var sort = "added"
    /// 「建議加入」預設只列前幾條，展開了就記住（R160.18）
    @AppStorage(AppSettings.glossarySuggestionsExpandedKey) private var suggestionsExpanded = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    /// 頁面和設定頁共用的說明
    static var description: String { String(localized: "系統名、產品名、人名的正確寫法。轉錄時當成提示，整理時也會參考。") }

    var body: some View {
        ScrollViewReader { proxy in
            ScrollView {
                VStack(alignment: .leading, spacing: 14) {
                    header
                    findField(proxy)
                    toolbarRow
                    suggestions
                    list(proxy)
                    company
                    promptPreview
                }
                .padding(.horizontal, 28)
                .padding(.top, 24)
                .padding(.bottom, 32)
                // 清單是分欄的格子，比其他頁面寬（寬的視窗排到 4 欄）；視窗更寬時同其他頁面置中（design §147）
                .frame(maxWidth: 1040, alignment: .leading)
                .frame(maxWidth: .infinity)
            }
        }
        // 文字按鈕、圖示用一般的字色（R128.6）
        .tint(Color.primary)
        .navigationTitle(MeetingLanguage.ui(zh: "詞彙", en: "Glossary"))
        .toolbar { SettingsToolbarItem() }
        // 打開這頁時更新公司詞彙表（R53.1）
        .task { await EnterpriseServer.shared.refreshGlossary() }
        .sheet(item: $groupSheet) { RenameSheet(target: $0).environment(model) }
        // 詞被刪掉了：選取裡拿掉
        .onChange(of: model.glossary.compactMap(\.id)) { _, ids in
            let alive = Set(ids)
            if !model.glossarySelection.isSubset(of: alive) { model.glossarySelection.formIntersection(alive) }
        }
    }

    // MARK: 頁首

    private var header: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline, spacing: 10) {
                Text(MeetingLanguage.ui(zh: "詞彙", en: "Glossary")).contentTitleFont(26).accessibilityAddTraits(.isHeader)
                Spacer(minLength: 0)
                if !model.glossary.isEmpty {
                    Text("\(model.glossary.count) 個詞").font(.callout).foregroundStyle(.secondary)
                }
                FloatingMenuDropdown(name: String(localized: "更多"), chevron: false, help: String(localized: "匯入、匯出、群組")) {
                    moreEntries
                } content: {
                    Image(systemName: "ellipsis").frame(width: 18, height: 18)
                }
                .foregroundStyle(.secondary)
            }
            Text(Self.description).font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
    }

    /// 頁首的「⋯」：匯入、匯出；看著群組時多改名、刪除群組
    private var moreEntries: [MenuEntry] {
        var items: [MenuEntry] = [
            .action(String(localized: "從檔案匯入…"), icon: "square.and.arrow.down") { importFile() },
            .action(groupId.flatMap(model.glossaryGroupName).map { String(localized: "匯出「\($0)」…") } ?? String(localized: "匯出…"),
                    icon: "square.and.arrow.up", enabled: !inFilter.isEmpty) { exportFile() },
        ]
        if let id = groupId {
            items += [.divider,
                      .action(String(localized: "重新命名群組…"), icon: "pencil") { groupSheet = .glossaryGroup(id) },
                      .action(String(localized: "刪除群組…"), icon: "trash", destructive: true) { model.confirmDeleteGlossaryGroup = id }]
        }
        return items
    }

    // MARK: 找或新增（R138.2）

    private func findField(_ proxy: ScrollViewProxy) -> some View {
        let query = Binding(get: { model.glossaryQuery }, set: { model.glossaryQuery = $0 })
        return VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
                // 貼上好幾行時保留換行（R94.1），Return 是送出
                TextField("找詞或新增", text: query, prompt: Text("找詞，或打新的詞按 Return 加入"), axis: .vertical)
                    .textFieldStyle(.plain)
                    .lineLimit(1...4)
                    .focused($findFocused)
                    .onSubmit { submitFind(proxy) }
                    .onExitCommand { model.glossaryQuery = "" }
                if !model.glossaryQuery.isEmpty {
                    Button { model.glossaryQuery = "" } label: { Image(systemName: "xmark.circle.fill") }
                        .buttonStyle(.plain).foregroundStyle(.secondary)
                        .help("清除").accessibilityLabel("清除")
                }
            }
            .font(.system(size: 15))
            .focusEffectDisabled()
            .sheetFieldBox(focused: findFocused)
            .background {
                // ⌘F 到這個框（R129.4）
                Button("搜尋") { findFocused = true }.keyboardShortcut("f").hidden()
            }
            if let hint = model.glossaryFindHint(model.glossaryQuery) {
                Text(hint).font(.caption).foregroundStyle(.secondary)
            }
        }
    }

    private func submitFind(_ proxy: ScrollViewProxy) {
        let picked = model.submitGlossaryFind(group: groupId)
        anchor = picked.first
        if let first = picked.first { proxy.scrollTo(first, anchor: .center) }
    }

    // MARK: 群組那一排、選了好幾個時的那一排（R138.3、R138.4）

    private var toolbarRow: some View {
        HStack(alignment: .center, spacing: 8) {
            if checked.count > 1 {
                selectionBar
            } else if model.glossaryGroups.isEmpty {
                // 還沒有詞時用不到群組
                if !model.glossary.isEmpty {
                    Button("新增群組…") { groupSheet = .newGlossaryGroup([]) }.buttonStyle(.borderless).font(.callout)
                }
            } else {
                FlowLayout(spacing: 6) {
                    chip(String(localized: "全部"), .all)
                    chip(String(localized: "未分類"), .ungrouped)
                    ForEach(model.glossaryGroups) { group in
                        let entries: () -> [MenuEntry] = {
                            [.action(String(localized: "重新命名…"), icon: "pencil") { groupSheet = .glossaryGroup(group.id!) },
                             .divider,
                             .action(String(localized: "刪除群組…"), icon: "trash", destructive: true) { model.confirmDeleteGlossaryGroup = group.id }]
                        }
                        HStack(spacing: 0) {
                            chip(group.name, .group(group.id!))
                                .floatingContextMenu(entries)
                            // 選到的群組旁邊一顆「⋯」，同右鍵（R160.17）
                            if model.glossaryFilter == .group(group.id!) { FloatingMenuButton(entries: entries) }
                        }
                    }
                    Button { groupSheet = .newGlossaryGroup([]) } label: {
                        Image(systemName: "plus").font(.system(size: 14, weight: .light))
                            .frame(width: 26, height: 26)
                            .background(plusHovered ? Color.primary.opacity(0.06) : .clear, in: RoundedRectangle(cornerRadius: 6))
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.borderless)
                    .foregroundStyle(.secondary)
                    .onHover { plusHovered = $0 }
                    .help("新增群組…")
                    .accessibilityLabel("新增群組…")
                }
            }
            Spacer(minLength: 0)
            if checked.count <= 1 && model.glossary.count > 1 {
                // 自己畫的選單（R105.5）：按鈕寫目前的排序
                let sorts = [("added", String(localized: "加入順序")), ("recent", String(localized: "最近加入")), ("alpha", String(localized: "字母順序"))]
                FloatingMenuDropdown(sorts.first { $0.0 == sort }?.1 ?? sorts[0].1, name: String(localized: "排序")) {
                    MenuEntry.choices(sorts.map { (value: $0.0, title: $0.1) }, selected: sort) { sort = $0 }
                }
                .font(.callout)
                .foregroundStyle(.secondary)
            }
        }
    }

    private var selectionBar: some View {
        HStack(spacing: 14) {
            Text("已選 \(checked.count) 個").foregroundStyle(.secondary)
            FloatingMenuDropdown(String(localized: "加到群組")) { groupEntries(Array(checked)) }
            if let id = groupId, let name = model.glossaryGroupName(id) {
                Button("從「\(name)」移出") { model.setGroup(id, terms: Array(checked), on: false) }.buttonStyle(.borderless)
            }
            Button("刪除…") { model.confirmDeleteTerms = Array(checked) }.buttonStyle(.borderless).foregroundStyle(.red)
            Button("取消") { clearSelection() }.buttonStyle(.borderless)
        }
        .font(.callout)
    }

    private func chip(_ title: String, _ target: AppModel.GlossaryFilter) -> some View {
        let on = filter == target
        return Button { model.glossaryFilter = target } label: {
            HStack(spacing: 4) {
                Text(title).fontWeight(on ? .semibold : .regular)
                Text("\(count(target))").foregroundStyle(.secondary)
            }
            .font(.callout)
            .padding(.horizontal, 10).padding(.vertical, 4)
            .background(on ? Color.primary.opacity(0.12) : .clear, in: Capsule())
            .overlay(Capsule().strokeBorder(Color.primary.opacity(on ? 0 : 0.15)))
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
    }

    // MARK: 建議加入（design §17.5）

    @ViewBuilder private var suggestions: some View {
        if !model.glossarySuggestions.isEmpty {
            let all = model.glossarySuggestions
            // 預設 5 條，自己的詞彙不會被擠到下面（R160.18）
            let limit = 5
            let shownSuggestions = suggestionsExpanded ? all : Array(all.prefix(limit))
            VStack(alignment: .leading, spacing: 8) {
                HStack(alignment: .top) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("建議加入")
                        Text("從參加者、說話者名字、校正過的字、會議標題找到的").font(.caption).foregroundStyle(.secondary)
                    }
                    Spacer()
                    if all.count > 1 {
                        Button("全部忽略") { all.forEach { model.dismissGlossarySuggestion($0.term) } }
                            .buttonStyle(.borderless).foregroundStyle(.secondary)
                            .help(String(localized: "這 \(all.count) 個建議都不加，之後也不再建議"))
                        Button("全部加入") { model.addTerms(all.map(\.term).joined(separator: "\n"), group: groupId) }
                            .buttonStyle(.borderless)
                            .help(String(localized: "把這 \(all.count) 個詞都加進詞彙表"))
                    }
                }
                ForEach(shownSuggestions) { suggestion in
                    HStack(spacing: 8) {
                        Text(suggestion.term)
                        Text(suggestion.sourceLabel).font(.caption).foregroundStyle(.secondary)
                        Spacer()
                        Button("忽略") { model.dismissGlossarySuggestion(suggestion.term) }.buttonStyle(.borderless).foregroundStyle(.secondary)
                        Button("加入") { model.addTerms(suggestion.term, group: groupId) }.buttonStyle(.borderless)
                    }
                }
                if all.count > limit {
                    Button(suggestionsExpanded ? String(localized: "收起") : String(localized: "再看 \(all.count - limit) 條")) {
                        withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.18)) { suggestionsExpanded.toggle() }
                    }
                    .buttonStyle(.borderless)
                    .foregroundStyle(.secondary)
                    .font(.callout)
                }
            }
            .padding(12)
            .frame(maxWidth: .infinity, alignment: .leading)
            .glossaryCard()
        }
    }

    // MARK: 清單（R138.4）

    @ViewBuilder private func list(_ proxy: ScrollViewProxy) -> some View {
        if model.glossary.isEmpty {
            Text("還沒有詞彙。在上面的框打字按 Return 加入；用詞修正時勾選「加進詞彙表」也會加到這裡。")
                .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        } else if shown.isEmpty {
            Text(model.glossaryQuery.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? String(localized: "這一組還沒有詞彙")
                                                                                            : String(localized: "沒有含「\(model.glossaryQuery)」的詞彙"))
                .font(.callout).foregroundStyle(.secondary)
        } else {
            // 自動分欄（R138.4）：先由上往下排滿一欄再換下一欄。欄、格都從同一份 rows 切出來（不要再讀 shown：篩選、刪除後長度會變）
            let rows = shown
            let columns = columnCount
            let perColumn = max(1, (rows.count + columns - 1) / columns)
            // 選取算一次傳進每一格（每格自己算是 O(n²)，幾百個詞時滑過就卡）
            let checked = self.checked
            HStack(alignment: .top, spacing: 4) {
                ForEach(0..<columns, id: \.self) { column in
                    VStack(spacing: 0) {
                        ForEach(rows.dropFirst(column * perColumn).prefix(perColumn)) { term in
                            cell(term, selected: checked.contains(term.id ?? -1)).id(term.id)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .top)
                }
            }
            .padding(6)
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { listWidth = $0 }
            .glossaryCard()
            .focusable()
            .focusEffectDisabled()
            .focused($listFocused)
            .onKeyPress(.upArrow) { move(-1, proxy) }
            .onKeyPress(.downArrow) { move(1, proxy) }
            // ←→ 換到隔壁欄的同一列
            .onKeyPress(.leftArrow) { move(-rowsPerColumn, proxy, clamp: true) }
            .onKeyPress(.rightArrow) { move(rowsPerColumn, proxy, clamp: true) }
            .onKeyPress(.return) {
                guard editingTerm == nil, checked.count == 1, let term = model.glossary.first(where: { $0.id == checked.first }) else { return .ignored }
                startEditing(term)
                return .handled
            }
            .onKeyPress(.escape) {
                guard editingTerm == nil, !checked.isEmpty else { return .ignored }
                clearSelection()
                return .handled
            }
            .onKeyPress(keys: ["a"]) { press in
                guard press.modifiers == .command, editingTerm == nil else { return .ignored }
                model.glossarySelection = Set(shownIds)
                return .handled
            }
            .onDeleteCommand { deleteSelected() }
        }
    }

    /// 一格：詞、接著灰色小字的群組名、滑過或選到時的「⋯」
    private func cell(_ term: GlossaryTerm, selected: Bool) -> some View {
        let id = term.id ?? -1
        return GlossaryCell(selected: selected, menu: { menuEntries(for: term) }, click: { click(term) }) { showsMore in
            if editingTerm == id {
                TextField("詞彙", text: $termText)
                    .textFieldStyle(.plain)
                    .focused($termFocused)
                    .onSubmit { saveTerm(term) }
                    .onExitCommand { editingTerm = nil }
                    // 點到別處（失去焦點）也存，同 Finder 改檔名
                    .onChange(of: termFocused) { _, focused in if !focused && editingTerm == id { saveTerm(term) } }
                    .focusEffectDisabled()
                    .sheetFieldBox(focused: termFocused, compact: true)
            } else {
                Text(term.term).lineLimit(1).truncationMode(.tail)
                    .layoutPriority(1)
                // 在哪些群組（R126.3）：灰色小字接在詞後面
                let names = groups(of: term).compactMap(model.glossaryGroupName)
                if !names.isEmpty {
                    Text(names.joined(separator: MeetingLanguage.ui(zh: "、", en: ", "))).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                }
                Spacer(minLength: 4)
                FloatingMenuButton { menuEntries(for: term) }
                    .opacity(showsMore ? 1 : 0)
                    .allowsHitTesting(showsMore)
            }
        }
    }

    /// 點一格（R138.4）：雙擊就地改；⌘ 加入或拿掉；⇧ 選一段；其他只選這一列。修飾鍵讀這一下的事件
    private func click(_ term: GlossaryTerm) {
        guard let id = term.id, editingTerm == nil else { return }
        listFocused = true
        let event = NSApp.currentEvent
        if event?.clickCount == 2 {
            model.glossarySelection = [id]
            startEditing(term)
            return
        }
        let modifiers = event?.modifierFlags ?? []
        var selection = model.glossarySelection
        if modifiers.contains(.command) {
            if selection.contains(id) { selection.remove(id) } else { selection.insert(id) }
            anchor = id
        } else if modifiers.contains(.shift), let from = anchor, let a = shownIds.firstIndex(of: from), let b = shownIds.firstIndex(of: id) {
            selection = Set(shownIds[min(a, b)...max(a, b)])
        } else {
            selection = [id]
            anchor = id
        }
        model.glossarySelection = selection
    }

    /// ↑↓ 照順序換選取、←→ 換欄（clamp：隔壁欄沒有這一列時停在原地），⇧ 加選
    private func move(_ delta: Int, _ proxy: ScrollViewProxy, clamp: Bool = false) -> KeyPress.Result {
        guard editingTerm == nil, !shownIds.isEmpty else { return .ignored }
        let current = anchor.flatMap { shownIds.firstIndex(of: $0) } ?? (delta > 0 ? -1 : shownIds.count)
        let target = current + delta
        if clamp && (target < 0 || target >= shownIds.count) && current >= 0 && current < shownIds.count { return .handled }
        let id = shownIds[min(max(target, 0), shownIds.count - 1)]
        if NSApp.currentEvent?.modifierFlags.contains(.shift) == true { model.glossarySelection.insert(id) } else { model.glossarySelection = [id] }
        anchor = id
        proxy.scrollTo(id)
        return .handled
    }

    /// Delete：一個直接刪（同原本的垃圾桶）；好幾個要確認
    private func deleteSelected() {
        let ids = Array(checked)
        guard editingTerm == nil, !ids.isEmpty else { return }
        if ids.count == 1 {
            model.deleteTerm(ids[0])
            clearSelection()
        } else {
            model.confirmDeleteTerms = ids
        }
    }

    private func clearSelection() {
        model.glossarySelection = []
        anchor = nil
    }

    /// 右鍵、「⋯」：在選取裡而且選了好幾個時是整組的選單，不然是這一個詞的
    private func menuEntries(for term: GlossaryTerm) -> [MenuEntry] {
        guard let id = term.id else { return [] }
        let selection = checked
        guard selection.count > 1, selection.contains(id) else { return termEntries(term) }
        var entries: [MenuEntry] = [.submenu(String(localized: "加到群組"), icon: "tag", groupEntries(Array(selection)))]
        if let group = groupId, let name = model.glossaryGroupName(group) {
            entries.append(.action(String(localized: "從「\(name)」移出"), icon: "minus.circle") { model.setGroup(group, terms: Array(selection), on: false) })
        }
        entries += [.divider, .action(String(localized: "刪除 \(selection.count) 個…"), icon: "trash", destructive: true) { model.confirmDeleteTerms = Array(selection) }]
        return entries
    }

    /// 一個詞的右鍵：重新命名、加到群組、從這一組移出、刪除
    private func termEntries(_ term: GlossaryTerm) -> [MenuEntry] {
        guard let id = term.id else { return [] }
        var entries: [MenuEntry] = [.action(String(localized: "重新命名…"), icon: "pencil", shortcut: "↩") { startEditing(term) },
                                    .submenu(String(localized: "加到群組"), icon: "tag", groupEntries([id]))]
        if let group = groupId, let name = model.glossaryGroupName(group) {
            entries.append(.action(String(localized: "從「\(name)」移出"), icon: "minus.circle") { model.setGroup(group, terms: [id], on: false) })
        }
        entries += [.divider, .action(String(localized: "刪除"), icon: "trash", shortcut: "⌫", destructive: true) { model.deleteTerm(id) }]
        return entries
    }

    /// 「加到群組」：每個群組（這幾個詞都在裡面時打勾）、新增群組
    private func groupEntries(_ ids: [Int64]) -> [MenuEntry] {
        var entries: [MenuEntry] = model.glossaryGroups.map { group in
            let all = !ids.isEmpty && ids.allSatisfy { model.glossaryMemberships[$0]?.contains(group.id!) == true }
            return .toggle(group.name, isOn: all) { model.setGroup(group.id!, terms: ids, on: $0) }
        }
        if !entries.isEmpty { entries.append(.divider) }
        entries.append(.action(String(localized: "新增群組…"), icon: "plus") { groupSheet = .newGlossaryGroup(ids) })
        return entries
    }

    // MARK: 公司的詞彙（R53.3）、轉錄提示（R124.4）

    @ViewBuilder private var company: some View {
        if !model.companyGlossary.isEmpty {
            DisclosureGroup {
                Text(model.companyGlossary.joined(separator: MeetingLanguage.ui(zh: "、", en: ", ")))
                    .textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.top, 6)
            } label: {
                VStack(alignment: .leading, spacing: 2) {
                    Text("公司的詞彙（\(model.companyGlossary.count) 個）")
                    Text("由\(EnterpriseServer.shared.account?.serverName ?? String(localized: "公司"))的管理者維護，接在你的詞後面一起用。")
                        .font(.caption).foregroundStyle(.secondary)
                }
            }
            .padding(12)
            .glossaryCard()
        }
    }

    /// 轉錄提示的預覽；放不下時說明轉錄會先放跟那場會議有關的詞（R124.4、design §98.4）
    @ViewBuilder private var promptPreview: some View {
        let terms = CompanyGlossary.merge(model.glossary.map(\.term), model.companyGlossary)
        if !terms.isEmpty {
            let language = AppSettings.defaultMeetingLanguage
            let prompt = WhisperEngine.prompt(glossary: terms, language: language)
            let fitting = WhisperEngine.fittingTermCount(glossary: terms, language: language)
            VStack(alignment: .leading, spacing: 4) {
                if fitting < terms.count {
                    Text("共 \(terms.count) 個詞，轉錄一次只放得下約 \(fitting) 個，會先放跟那場會議有關的詞。")
                        .font(.caption).foregroundStyle(.secondary)
                    Text(String(localized: "沒有相關的詞時的轉錄提示：\(prompt)"))
                        .font(.caption).foregroundStyle(.tertiary).textSelection(.enabled)
                } else {
                    Text(String(localized: "目前的轉錄提示：\(prompt)"))
                        .font(.caption).foregroundStyle(.tertiary).textSelection(.enabled)
                }
            }
            .fixedSize(horizontal: false, vertical: true)
        }
    }

    // MARK: 資料

    /// 選取裡列在清單上的（被刪掉的、篩選掉的不算，動作只作用在看得到的）
    private var checked: Set<Int64> { model.glossarySelection.intersection(shownIds) }

    /// 看著的群組；群組被刪掉了當成「全部」
    private var filter: AppModel.GlossaryFilter {
        if case .group(let id) = model.glossaryFilter, model.glossaryGroupName(id) == nil { return .all }
        return model.glossaryFilter
    }

    private var groupId: Int64? { if case .group(let id) = filter { id } else { nil } }

    private func groups(of term: GlossaryTerm) -> [Int64] { model.glossaryMemberships[term.id ?? -1] ?? [] }

    private func count(_ filter: AppModel.GlossaryFilter) -> Int {
        switch filter {
        case .all: model.glossary.count
        case .ungrouped: model.glossary.count { groups(of: $0).isEmpty }
        case .group(let id): model.glossary.count { groups(of: $0).contains(id) }
        }
    }

    /// 這一組的詞，照選的排序（R126.5）
    private var inFilter: [GlossaryTerm] {
        let terms: [GlossaryTerm] = switch filter {
        case .all: model.glossary
        case .ungrouped: model.glossary.filter { groups(of: $0).isEmpty }
        case .group(let id): model.glossary.filter { groups(of: $0).contains(id) }
        }
        switch sort {
        case "recent": return terms.reversed()
        case "alpha": return terms.sorted { $0.term.localizedStandardCompare($1.term) == .orderedAscending }
        default: return terms
        }
    }

    /// 目前列出來的詞（框裡有字時只有符合的）
    private var shown: [GlossaryTerm] {
        let q = model.glossaryQuery.trimmingCharacters(in: .whitespacesAndNewlines)
        return q.isEmpty ? inFilter : inFilter.filter { model.glossaryMatches($0, query: q) }
    }

    private var shownIds: [Int64] { shown.compactMap(\.id) }

    /// 每 190 pt 一欄，1～4 欄（還沒量到寬度時 1 欄）
    private var columnCount: Int { max(1, min(4, Int((listWidth - 12) / 190))) }

    /// 每一欄幾格（←→ 跳這麼多個）
    private var rowsPerColumn: Int { max(1, (shown.count + columnCount - 1) / columnCount) }

    private func importFile() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.plainText, .commaSeparatedText, .tabSeparatedText]
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        model.importGlossary(from: url, group: groupId)
    }

    /// 看著某一組時只匯出那一組，檔名帶群組名（R126.4）
    private func exportFile() {
        let panel = NSSavePanel()
        let name: String? = switch filter {
        case .all: nil
        case .ungrouped: String(localized: "未分類")
        case .group(let id): model.glossaryGroupName(id)
        }
        panel.nameFieldStringValue = name.map { String(localized: "拾音詞彙表 - \($0).txt") } ?? String(localized: "拾音詞彙表.txt")
        panel.allowedContentTypes = [.plainText]
        guard panel.runModal() == .OK, let url = panel.url else { return }
        model.exportGlossary(to: url, terms: inFilter)
    }

    private func startEditing(_ term: GlossaryTerm) {
        termText = term.term
        editingTerm = term.id
        termFocused = true
    }

    /// 改成已經有的詞時合併（R100）
    private func saveTerm(_ term: GlossaryTerm) {
        let text = termText.trimmingCharacters(in: .whitespacesAndNewlines)
        editingTerm = nil
        listFocused = true
        guard let id = term.id, !text.isEmpty, text != term.term else { return }
        model.renameTerm(id, to: text)
    }
}

private extension View {
    /// 詞彙頁的卡片：同紀錄的卡片（design §101.1）
    func glossaryCard() -> some View {
        background(Color.cardFill, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(Color.cardStroke))
    }
}

/// 設定的「詞彙表」頁（R129.2）：只留說明、幾個詞和「打開詞彙表」，內容在主視窗側欄的「詞彙」
struct GlossarySettings: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Text(GlossaryPage.description)
            .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        LabeledContent {
            Button("打開詞彙表") { model.showGlossary() }
        } label: {
            Text(model.glossary.isEmpty ? String(localized: "還沒有詞彙") : String(localized: "共 \(model.glossary.count) 個詞"))
            Text("詞彙表在主視窗側欄的「詞彙」，可以新增、分群組、匯入匯出。")
        }
    }
}

/// 清單的一格：滑過的狀態放在自己這裡，滑鼠移動時只重畫進出的那兩格，不重算整頁
private struct GlossaryCell<Content: View>: View {
    let selected: Bool
    let menu: () -> [MenuEntry]
    let click: () -> Void
    /// 給的是要不要顯示「⋯」（滑過或選到）
    @ViewBuilder let content: (Bool) -> Content
    @State private var hovering = false

    var body: some View {
        HStack(spacing: 6) { content(hovering || selected) }
            .padding(.leading, 10)
            .padding(.trailing, 4)
            .frame(height: 30)
            .background(RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(Color.primary.opacity(selected ? 0.11 : hovering ? 0.06 : 0)))
            .contentShape(Rectangle())
            .onSettledHover { hovering = $0 }
            .onTapGesture(perform: click)
            // 右鍵：自己畫的選單（R105.5），同「⋯」
            .floatingContextMenu(menu)
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(selected ? [.isButton, .isSelected] : .isButton)
            .accessibilityHint("雙擊可以修改")
    }
}
