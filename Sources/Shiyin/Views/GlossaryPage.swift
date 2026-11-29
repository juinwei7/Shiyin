import SwiftUI

/// 主視窗側欄的「詞彙」（R129、design §103、D217）：標題和說明，下面是詞彙表的內容
struct GlossaryPage: View {
    @Environment(AppModel.self) private var model

    /// 頁面和設定頁共用的說明
    static var description: String {
        String(localized: "系統名、產品名、人名的正確寫法。轉錄時會當成提示（最多約 150 字），整理時也會參考。實驗顯示，有沒有詞彙提示，專有名詞的正確率差很多。")
    }

    var body: some View {
        // 標題放在表單的第一段裡，跟內容一起捲，不會被工具列蓋住
        Form {
            Section {
                GlossaryEditor(showsDescription: false)
            } header: {
                VStack(alignment: .leading, spacing: 6) {
                    Text("詞彙表").contentTitleFont(26).foregroundStyle(.primary)
                        .accessibilityAddTraits(.isHeader)
                    Text(Self.description)
                        .font(.callout).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .textCase(nil)
                .padding(.bottom, 8)
            }
        }
        .formStyle(.grouped)
        .frame(maxWidth: 820)
        .frame(maxWidth: .infinity, alignment: .leading)
        // 文字按鈕、圖示用一般的字色（R128.6）
        .tint(Color.primary)
        .navigationTitle(String(localized: "詞彙表"))
        .toolbar { SettingsToolbarItem() }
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

/// 詞彙表的內容（沿用第二版）。是 Form 的一個 Section 的內容（R44.5）：詞彙一條一列，不用 List。
/// 放在主視窗側欄的「詞彙」那一頁（R129、design §103）；設定頁只留入口
struct GlossaryEditor: View {
    @Environment(AppModel.self) private var model
    /// 最上面那一句說明：頁面自己的標題下面已經有時不放
    var showsDescription = true
    @FocusState private var searchFocused: Bool
    @State private var newTerm = ""
    /// 搜尋（R94.2）、勾選（R94.3）
    @State private var query = ""
    @State private var selected: Set<Int64> = []
    @State private var confirmDelete = false
    /// 就地改一個詞（R100）：雙擊、右鍵「重新命名…」
    @State private var editingTerm: Int64?
    @State private var termText = ""
    @FocusState private var termFocused: Bool

    /// 群組（design §100.3、R126）：新增、改名的彈窗開在設定視窗上；刪除要確認
    @State private var groupSheet: RenameTarget?
    @State private var deletingGroup: Int64?
    @AppStorage(AppSettings.glossarySortKey) private var sort = "added"

    /// 勾選裡還在詞彙表的（勾了之後被單獨刪掉的不算）
    private var checked: Set<Int64> { selected.intersection(model.glossary.compactMap(\.id)) }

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

    /// 目前列出來的詞（搜尋時只有搜到的）
    private var shown: [GlossaryTerm] {
        let q = query.trimmingCharacters(in: .whitespaces)
        return q.isEmpty ? inFilter : inFilter.filter { $0.term.range(of: q, options: .caseInsensitive) != nil }
    }

    /// 轉錄提示的預覽；放不下時說明轉錄會先放跟那場會議有關的詞（R124.4、design §98.4）
    @ViewBuilder private var promptPreview: some View {
        let terms = CompanyGlossary.merge(model.glossary.map(\.term), model.companyGlossary)
        let language = AppSettings.defaultMeetingLanguage
        let prompt = WhisperEngine.prompt(glossary: terms, language: language)
        let fitting = WhisperEngine.fittingTermCount(glossary: terms, language: language)
        if fitting < terms.count {
            VStack(alignment: .leading, spacing: 4) {
                Text("共 \(terms.count) 個詞，轉錄一次只放得下約 \(fitting) 個，會先放跟那場會議有關的詞。")
                    .font(.caption).foregroundStyle(.secondary)
                Text(String(localized: "沒有相關的詞時的轉錄提示：\(prompt)"))
                    .font(.caption).foregroundStyle(.tertiary).textSelection(.enabled)
            }
            .fixedSize(horizontal: false, vertical: true)
        } else {
            Text(String(localized: "目前的轉錄提示：\(prompt)"))
                .font(.caption).foregroundStyle(.tertiary).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
        }
    }

    var body: some View {
        if showsDescription {
            Text(GlossaryPage.description)
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
        // 一次貼上好幾個也可以（R94.1）：換行、逗號、頓號、分號分開
        HStack(alignment: .top) {
            TextField("新增詞彙", text: $newTerm, prompt: Text("產品名、人名；可以一次貼上好幾個"), axis: .vertical)
                .lineLimit(1...4)
                .textFieldStyle(.roundedBorder)
                .onSubmit(add)
            Button("新增", action: add).disabled(newTerm.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
        }
        // 匯入、匯出（R117、design §91）：匯入一律合併
        HStack(spacing: 14) {
            Button("從檔案匯入…", action: importFile).buttonStyle(.borderless)
                .help("加進文字檔裡的詞（.txt、.csv），已經有的跳過，原本的詞不會被刪掉")
            Button("匯出…", action: exportFile).buttonStyle(.borderless)
                .disabled(inFilter.isEmpty)
                .help(inFilter.isEmpty ? String(localized: "還沒有詞彙可以匯出") : String(localized: "存成文字檔，一行一個詞"))
            Spacer()
        }
        .font(.callout)
        groupBar
        // 詞彙表建議（design §17.5）：最多 12 個
        if !model.glossarySuggestions.isEmpty {
            VStack(alignment: .leading, spacing: 6) {
                Text("建議加入：從參加者、說話者名字、校正過的字、會議標題找到的").font(.caption).foregroundStyle(.secondary)
                ForEach(model.glossarySuggestions) { suggestion in
                    HStack(spacing: 8) {
                        Text(suggestion.term)
                        Text(suggestion.sourceLabel).font(.caption).foregroundStyle(.secondary)
                        Spacer()
                        Button("忽略") { model.dismissGlossarySuggestion(suggestion.term) }.buttonStyle(.borderless)
                        Button("加入") { model.addTerms(suggestion.term, group: groupId) }.buttonStyle(.borderless)
                    }
                }
            }
            .padding(10)
            .background(Color.signal.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
        }
        if model.glossary.isEmpty {
            Text("還沒有詞彙。用詞修正時勾選「加進詞彙表」也會加到這裡。").font(.callout).foregroundStyle(.secondary)
        }
        // 搜尋（R94.2）：超過 10 個才出現；排序（R126.5）：2 個以上
        if model.glossary.count > 10 {
            TextField("搜尋詞彙", text: $query, prompt: Text("輸入要找的字")).textFieldStyle(.roundedBorder)
                .focused($searchFocused)
                .background {
                    // ⌘F 搜尋詞彙（R129.4、design §103），同逐字稿的做法
                    Button("搜尋") { searchFocused = true }
                        .keyboardShortcut("f")
                        .hidden()
                }
        }
        if model.glossary.count > 1 {
            // 自己畫的選單（R105.5）：按鈕寫目前的排序
            let sorts = [("added", String(localized: "加入順序")), ("recent", String(localized: "最近加入")), ("alpha", String(localized: "字母順序"))]
            LabeledContent("排序") {
                FloatingMenuDropdown(sorts.first { $0.0 == sort }?.1 ?? sorts[0].1, name: String(localized: "排序")) {
                    MenuEntry.choices(sorts.map { (value: $0.0, title: $0.1) }, selected: sort) { sort = $0 }
                }
            }
        }
        // 全選、刪除勾選的（R94.3）
        if !shown.isEmpty {
            HStack {
                let ids = Set(shown.compactMap(\.id))
                if ids.isSubset(of: selected) {
                    Button("取消勾選") { selected.subtract(ids) }.buttonStyle(.borderless)
                } else {
                    Button(query.isEmpty ? "全選" : "全選搜到的 \(ids.count) 個") { selected.formUnion(ids) }.buttonStyle(.borderless)
                }
                Spacer()
                if !checked.isEmpty {
                    FloatingMenuDropdown(String(localized: "加到群組")) { groupEntries(Array(checked)) }
                    if let id = groupId, let name = model.glossaryGroupName(id) {
                        Button("從「\(name)」移出") { model.setGroup(id, terms: Array(checked), on: false) }.buttonStyle(.borderless)
                    }
                    Button("刪除勾選的 \(checked.count) 個…", role: .destructive) { confirmDelete = true }
                }
            }
            .font(.callout)
        }
        ForEach(shown) { term in
            HStack {
                if editingTerm == term.id {
                    TextField("詞彙", text: $termText)
                        .textFieldStyle(.roundedBorder)
                        .focused($termFocused)
                        .onSubmit { saveTerm(term) }
                        .onExitCommand { editingTerm = nil }
                    Button("取消") { editingTerm = nil }.buttonStyle(.borderless)
                    Button("儲存") { saveTerm(term) }.buttonStyle(.borderless)
                } else {
                    Toggle(isOn: Binding(get: { selected.contains(term.id ?? -1) },
                                         set: { if let id = term.id { if $0 { selected.insert(id) } else { selected.remove(id) } } })) {
                        HStack(spacing: 6) {
                            Text(term.term)
                                .onTapGesture(count: 2) { startEditing(term) }
                                .help("雙擊可以修改")
                            // 在哪些群組（R126.3）
                            ForEach(groups(of: term), id: \.self) { gid in
                                if let name = model.glossaryGroupName(gid) {
                                    Text(name).font(.caption).foregroundStyle(.secondary)
                                        .padding(.horizontal, 6).padding(.vertical, 1)
                                        .background(Color.primary.opacity(0.06), in: Capsule())
                                }
                            }
                        }
                    }
                    .toggleStyle(.checkbox)
                    Spacer()
                    Button { startEditing(term) } label: { Image(systemName: "pencil") }
                        .buttonStyle(.borderless).foregroundStyle(.secondary).help("修改「\(term.term)」")
                    Button { model.deleteTerm(term.id!) } label: { Image(systemName: "trash") }
                        .buttonStyle(.borderless).foregroundStyle(.secondary).help("刪除「\(term.term)」")
                }
            }
            // 右鍵：自己畫的選單（R105.5）
            .floatingContextMenu { termEntries(term) }
        }
        if shown.isEmpty && !model.glossary.isEmpty {
            Text(query.trimmingCharacters(in: .whitespaces).isEmpty ? String(localized: "這一組還沒有詞彙") : String(localized: "沒有含「\(query)」的詞彙"))
                .font(.callout).foregroundStyle(.secondary)
        }
        // 公司詞彙表（R53.3）：唯讀，接在自己的詞後面
        if !model.companyGlossary.isEmpty {
            DisclosureGroup {
                Text(model.companyGlossary.joined(separator: MeetingLanguage.ui(zh: "、", en: ", ")))
                    .textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
            } label: {
                VStack(alignment: .leading, spacing: 2) {
                    Text("公司的詞彙（\(model.companyGlossary.count) 個）")
                    Text("由\(EnterpriseServer.shared.account?.serverName ?? String(localized: "公司"))的管理者維護，接在你的詞後面一起用。")
                        .font(.caption).foregroundStyle(.secondary)
                }
            }
        }
        promptPreview
            // 打開這頁時更新公司詞彙表（R53.1）
            .task { await EnterpriseServer.shared.refreshGlossary() }
            .confirmationDialog("刪除勾選的 \(checked.count) 個詞彙？", isPresented: $confirmDelete) {
                Button("刪除", role: .destructive) {
                    model.deleteTerms(Array(checked))
                    selected = []
                }
            }
            .sheet(item: $groupSheet) { RenameSheet(target: $0).environment(model) }
            .confirmationDialog(String(localized: "刪除群組「\(deletingGroup.flatMap(model.glossaryGroupName) ?? "")」？"),
                                isPresented: Binding(get: { deletingGroup != nil }, set: { if !$0 { deletingGroup = nil } })) {
                Button("刪除群組", role: .destructive) {
                    if let id = deletingGroup { model.deleteGlossaryGroup(id) }
                    deletingGroup = nil
                }
            } message: {
                Text("裡面的 \(deletingGroup.map { count(.group($0)) } ?? 0) 個詞彙不會被刪除。")
            }
    }

    // MARK: 群組（design §100.3、R126）

    /// 「全部」「未分類」、每個群組、「新增群組…」；選到群組時下一行是改名、刪除
    @ViewBuilder private var groupBar: some View {
        FlowLayout(spacing: 6) {
            chip(String(localized: "全部"), .all)
            chip(String(localized: "未分類"), .ungrouped)
            ForEach(model.glossaryGroups) { group in
                chip(group.name, .group(group.id!))
                    .floatingContextMenu {
                        [.action(String(localized: "重新命名…"), icon: "pencil") { groupSheet = .glossaryGroup(group.id!) },
                         .divider,
                         .action(String(localized: "刪除群組…"), icon: "trash", destructive: true) { deletingGroup = group.id }]
                    }
            }
            Button("新增群組…") { groupSheet = .newGlossaryGroup([]) }
                .buttonStyle(.borderless).font(.callout)
                .padding(.vertical, 4)
        }
        if let id = groupId, let name = model.glossaryGroupName(id) {
            HStack(spacing: 14) {
                Text("\(name)・\(count(.group(id))) 個詞").foregroundStyle(.secondary)
                Button("重新命名…") { groupSheet = .glossaryGroup(id) }.buttonStyle(.borderless)
                Button("刪除群組…") { deletingGroup = id }.buttonStyle(.borderless)
                Spacer()
            }
            .font(.callout)
        }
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

    /// 「加到群組 ▸」：每個群組一項，這幾個詞都在裡面的打勾（點了全部移出），否則點了全部加入；最後「新增群組…」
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

    /// 一個詞的右鍵：重新命名、加到群組、從這一組移出、刪除
    private func termEntries(_ term: GlossaryTerm) -> [MenuEntry] {
        guard let id = term.id else { return [] }
        var entries: [MenuEntry] = [.action(String(localized: "重新命名…"), icon: "pencil") { startEditing(term) },
                                    .submenu(String(localized: "加到群組"), icon: "tag", groupEntries([id]))]
        if let group = groupId, let name = model.glossaryGroupName(group) {
            entries.append(.action(String(localized: "從「\(name)」移出"), icon: "minus.circle") { model.setGroup(group, terms: [id], on: false) })
        }
        entries += [.divider, .action(String(localized: "刪除"), icon: "trash", destructive: true) { model.deleteTerm(id) }]
        return entries
    }

    private func add() {
        model.addTerms(newTerm, group: groupId)
        newTerm = ""
    }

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
        guard let id = term.id, !text.isEmpty, text != term.term else { return }
        model.renameTerm(id, to: text)
    }
}

