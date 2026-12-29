import SwiftUI
import UniformTypeIdentifiers

// MARK: 範本（R6.2）

struct TemplateSettings: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.defaultTemplateKey) private var defaultTemplate = "general"
    @State private var selection: String?
    @State private var draft: TemplateDefinition?
    @State private var draftName = ""

    var body: some View {
        HSplitView {
            VStack(alignment: .leading, spacing: 8) {
                List(selection: $selection) {
                    ForEach(model.templates) { template in
                        HStack {
                            Text(template.displayName)
                            Spacer()
                            if template.id == defaultTemplate { Text("預設").font(.caption).foregroundStyle(.secondary) }
                        }
                        .tag(template.id)
                        // 右鍵（R100）：複製、設為預設、刪除（自訂的才有）
                        .contextMenu {
                            Button("複製") { create(from: template) }
                            Button("設為預設範本") { setDefault(template) }.disabled(defaultTemplate == template.id)
                            if !template.builtin {
                                Divider()
                                Button("刪除…", role: .destructive) { confirmDelete(template) }
                            }
                        }
                    }
                }
                HStack {
                    Button("新增", systemImage: "plus") { create(from: nil) }
                    Button("複製", systemImage: "plus.square.on.square") {
                        // 複製正在編輯的內容（包括還沒存的修改）
                        create(from: model.templates.first { $0.id == selection }, definition: draft)
                    }
                    .disabled(selection == nil)
                }
                .buttonStyle(.borderless)
                .padding(8)
            }
            .frame(minWidth: 170, maxWidth: 200)
            editor
                .frame(minWidth: 380)
        }
        // 換範本或關掉設定時，沒按「儲存」的修改也存起來，不要無聲丟掉
        .onChange(of: selection) { old, id in
            saveIfChanged(old)
            load(id)
        }
        .onAppear { if selection == nil { selection = model.templates.first?.id } }
        .onDisappear { saveIfChanged(selection) }
        .onReceive(NotificationCenter.default.publisher(for: .flushDrafts)) { _ in saveIfChanged(selection) }   // 設定開著就結束拾音
    }

    @ViewBuilder
    private var editor: some View {
        if let template = model.templates.first(where: { $0.id == selection }), let shown = draft {
            // 不用 Binding($draft)：點清單的空白處清掉選取時 draft 先變 nil，還在畫面上的多行輸入框更新綁定時
            // 會強制解開而當掉（2026-11-25 驗 design §86 時發現）
            let binding = Binding<TemplateDefinition>(get: { draft ?? shown }, set: { draft = $0 })
            // 欄位的名稱寫在框的上面、字靠左（design §86、R112.2）：不用 Form 預設的「左邊標籤、字靠右」
            Form {
                // 內建範本不能改：說明放最上面、給一顆複製的按鈕（R112.1；原本在最下面，要捲才看得到）
                if template.builtin {
                    Section {
                        HStack(alignment: .center, spacing: 10) {
                            Image(systemName: "lock").foregroundStyle(.secondary).accessibilityHidden(true)
                            Text("內建範本不能修改。按「複製一份來改」，就能改段落、加自訂段落。")
                                .foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                            Spacer(minLength: 8)
                            Button("複製一份來改") { create(from: template, definition: draft) }
                                .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                        }
                    }
                }
                Section {
                    VStack(alignment: .leading, spacing: 6) {
                        SheetFieldLabel(String(localized: "名稱"))
                        // 分組的 Form 裡單行輸入框的字預設靠右
                        TextField("", text: $draftName, prompt: Text("範本名稱")).textFieldStyle(.sheetCompact)
                            .labelsHidden().multilineTextAlignment(.leading)
                    }
                    VStack(alignment: .leading, spacing: 6) {
                        SheetFieldLabel(String(localized: "用途說明"))
                        SheetTextEditor(placeholder: String(localized: "例如：週會、專案會議用"), text: binding.description, height: 54)
                    }
                }
                .disabled(template.builtin)
                Section {
                    ForEach(TemplateDefinition.builtinSections, id: \.id) { section in
                        Toggle(section.label, isOn: Binding(
                            get: { binding.wrappedValue.sections.contains(section.id) },
                            set: { on in
                                if on { binding.wrappedValue.sections.append(section.id) }
                                else { binding.wrappedValue.sections.removeAll { $0 == section.id } }
                            }))
                    }
                } header: {
                    Text("要產生的段落")
                } footer: {
                    Text("關掉「議題詳細」時，紀錄裡沒有議題：播放條上沒有議題帶，心智圖改用摘要。")
                        .font(.caption).foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                .disabled(template.builtin)
                Section {
                    if binding.wrappedValue.custom.isEmpty {
                        Text("還沒有自訂段落。").foregroundStyle(.secondary)
                    }
                    ForEach(binding.wrappedValue.custom.indices, id: \.self) { i in
                        let custom = binding.custom.safe(i, fallback: .init(title: "", instruction: ""))
                        VStack(alignment: .leading, spacing: 6) {
                            HStack {
                                SheetFieldLabel(String(localized: "段落名稱"))
                                Spacer()
                                Button { binding.custom.remove(i) } label: { Image(systemName: "trash") }
                                    .buttonStyle(.borderless)
                                    .foregroundStyle(.secondary)
                                    .help("移除這個段落")
                                    .accessibilityLabel("移除這個段落")
                            }
                            TextField("", text: custom.title, prompt: Text("例如：風險")).textFieldStyle(.sheetCompact)
                                .labelsHidden().multilineTextAlignment(.leading)
                            SheetFieldLabel(String(localized: "要寫什麼")).padding(.top, 4)
                            SheetTextEditor(placeholder: String(localized: "例如：列出討論中提到的風險、負責人和期限。可以分行，用 - 條列。"),
                                            text: custom.instruction)
                        }
                        .padding(.vertical, 4)
                    }
                    Button("新增自訂段落", systemImage: "plus") { binding.wrappedValue.custom.append(.init(title: "", instruction: "")) }
                } header: {
                    Text("自訂段落")
                } footer: {
                    Text("每個自訂段落是會議紀錄裡的一節，整理工具照「要寫什麼」寫成條列；負責人、期限這類待辦，請打開上面的「待辦」。")
                        .font(.caption).foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                .disabled(template.builtin)
                Section("額外指示（選填）") {
                    SheetTextEditor(placeholder: String(localized: "給整理工具的其他要求，例如：金額、數字照原文寫。可以分行。"), text: binding.instruction)
                }
                .disabled(template.builtin)
                HStack {
                    Spacer()
                    Button("設為預設範本") { setDefault(template) }.disabled(defaultTemplate == template.id)
                    if !template.builtin {
                        Button("刪除…", role: .destructive) { confirmDelete(template) }
                        Button("儲存") {
                            model.saveTemplate(TemplateRecord(id: template.id, name: draftName.isEmpty ? String(localized: "未命名範本") : draftName,
                                                              builtin: false, definition: binding.wrappedValue.jsonString()))
                        }
                        .primaryActionStyle()
                    }
                }
            }
            .formStyle(.grouped)
        } else {
            Text("選一個範本").foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }

    private func load(_ id: String?) {
        guard let template = model.templates.first(where: { $0.id == id }) else { draft = nil; return }
        draft = template.definition(for: .interface)
        // 內建範本不能改、不會存檔：簡體介面顯示簡體（design §48.2）
        if template.builtin, MeetingLanguage.simplifiedInterface { draft = draft?.mappingText(ChineseScript.toSimplifiedUI) }
        draftName = template.displayName
    }

    /// 設為預設之後馬上會用到：改到一半的先存起來，不然整理用的還是改之前的（R112.8）
    private func setDefault(_ template: TemplateRecord) {
        saveIfChanged(selection)
        defaultTemplate = template.id
    }

    /// 自訂範本有改過就存檔
    private func saveIfChanged(_ id: String?) {
        guard let template = model.templates.first(where: { $0.id == id }), !template.builtin, let draft else { return }
        let name = draftName.isEmpty ? String(localized: "未命名範本") : draftName
        guard draft != template.definition(for: .interface) || name != template.displayName else { return }
        model.saveTemplate(TemplateRecord(id: template.id, name: name, builtin: false, definition: draft.jsonString()))
    }

    /// 刪除自訂範本：會丟資料，先確認（R160.4、拾音樣式 R160.1）
    private func confirmDelete(_ template: TemplateRecord) {
        AppDialog.present(ConfirmRequest(id: "deleteTemplate:\(template.id)", title: String(localized: "刪除範本「\(template.displayName)」？"),
                                         message: String(localized: "已經整理好的會議紀錄不會變。刪掉的範本不能復原。"),
                                         confirmTitle: String(localized: "刪除")) {
            // 刪掉的是預設範本的話，預設改回一般會議，不然新會議會指到不存在的範本
            if defaultTemplate == template.id { defaultTemplate = "general" }
            model.deleteTemplate(template.id)
            if selection == template.id || selection == nil { selection = model.templates.first?.id }
        })
    }

    private func create(from original: TemplateRecord?, definition edited: TemplateDefinition? = nil) {
        // 複製的是正在改的這一份（右鍵的「複製」也是，R112.8）：先存起來，名字、內容都拿改過的
        saveIfChanged(selection)
        let source = original.map { template in model.templates.first { $0.id == template.id } ?? template }
        let id = "custom-\(UUID().uuidString.prefix(8))"
        // 沒給編輯中的內容（右鍵的「複製」）時，複製畫面上看到的：簡體介面的內建範本轉成簡體（同 select，Windows 巡檢時發現）
        let shown = source.map { template -> TemplateDefinition in
            let definition = template.definition(for: .interface)
            return template.builtin && MeetingLanguage.simplifiedInterface ? definition.mappingText(ChineseScript.toSimplifiedUI) : definition
        }
        let definition = edited ?? shown
            // 新範本預設有議題（R113.1）：沒有議題時播放條上沒有議題帶
            ?? TemplateDefinition(description: "", sections: ["summary", "decisions", "actionItems", "topics"], custom: [], instruction: "")
        model.saveTemplate(TemplateRecord(id: id, name: source.map { String(localized: "\($0.displayName)（副本）") } ?? String(localized: "新範本"), builtin: false,
                                          definition: definition.jsonString()))
        selection = id
    }
}
