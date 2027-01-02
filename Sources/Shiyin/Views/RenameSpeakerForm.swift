import SwiftUI

// 重新命名說話者的彈窗、「用這段聲音認得他」（從 TranscriptTab.swift 分出來，2026-12-01；R160.2 改成彈窗，2026-12-10）

/// 重新命名說話者（R160.2、design §135.2）：頁首的名字、「+N」、逐字稿點名字、右鍵都打開這一個，樣子同其他彈窗
struct RenameSpeakerSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let idx: Int
    /// 名字欄正在輸入或點選的人物名字
    @State private var name = ""
    /// 「用這段聲音認得他」的勾選（`LearnVoiceToggle` 有顯示時，儲存會帶上，R130.2）
    @State private var learn = true
    /// 認識的人（`people`）：打開時讀一次，建議清單用
    @State private var people: [SpeakerRename.PersonSuggestion] = []
    /// 人物建議列表是否展開
    @State private var listOpen = false
    /// 聚焦後還沒改字：列出全部人物；改過字才依輸入過濾
    @State private var showAllOnFocus = true
    /// 鍵盤或滑鼠亮選的建議列（`suggestions` 的 index）
    @State private var highlighted: Int?
    /// 正在套用點選的名字，擋住 `onChange(of: name)` 把列表再打開
    @State private var applyingPick = false
    /// 點選建議後下一次聚焦先不要自動展開列表
    @State private var keepListClosed = false
    /// 剛點選填入的名字：那一次 `name` 的 `onChange` 不要把列表再打開
    @State private var pickedName: String?
    /// `onAppear` 填入名字觸發的 `onChange` 跑完後才 true，才開始依打字過濾
    @State private var ready = false
    /// 名字欄是否有焦點
    @FocusState private var nameFocused: Bool

    var body: some View {
        if let detail = model.detail {
            let current = detail.speakerName(idx) ?? ""
            let automatic = detail.speakerSources[idx] == "voiceprint"
            let voice = detail.speakerVoice[idx]
            let learnable = voice?.learnable == true && LearnVoiceToggle.shows(for: name)
            let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
            // 名字沒改、只改了「用這段聲音認得他」也要存（R130.2）
            let canSave = !trimmed.isEmpty && (trimmed != current || (learnable && learn != voice?.learn))
            let others = detail.speakers.keys.sorted().filter { $0 != idx }
            let suggestions = SpeakerRename.peopleSuggestions(people, query: showAllOnFocus ? "" : name)
            let showsList = listOpen && !people.isEmpty && !suggestions.isEmpty
            VStack(alignment: .leading, spacing: 18) {
                SheetHeader(title: String(localized: "重新命名說話者"), subtitle: hint(automatic: automatic, learnable: learnable, empty: trimmed.isEmpty))
                VStack(alignment: .leading, spacing: 10) {
                    nameField(canSave: canSave, learnable: learnable, trimmed: trimmed, suggestions: suggestions, showsList: showsList)
                    if showsList { suggestionList(suggestions) }
                    if learnable { LearnVoiceToggle(isOn: $learn) }
                    if let undo = detail.speakerUndoLabel {
                        Button("復原：\(undo)", systemImage: "arrow.uturn.backward") {
                            dismiss()
                            model.undoSpeakerEdit()
                        }
                        .buttonStyle(.borderless)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .help("復原最近一次合併或改句子的說話者")
                    }
                }
                HStack(spacing: 10) {
                    if automatic {
                        Button("不是他") {
                            dismiss()
                            model.rejectVoiceprintMatch(idx)
                        }
                        .buttonStyle(SheetPillButtonStyle(.secondary))
                        .help("拾音認錯人了：拿掉自動帶入的名字，這段聲音也不會再拿來認他")
                    }
                    if !others.isEmpty {
                        // 打開子選單，不加「…」（R160.8）；自己畫的選單（R105.5）
                        MenuPillButton(title: String(localized: "合併到"), help: String(localized: "同一個人被分成兩位時，把這位說的話全部算到另一位")) {
                            others.map { other in .action(detail.speakerName(other) ?? "", icon: "person") {
                                dismiss()
                                model.mergeSpeaker(idx, into: other)
                            } }
                        }
                    }
                    Spacer()
                    Button("取消") { dismiss() }
                        .buttonStyle(SheetPillButtonStyle(.secondary))
                        .modifier(ShortcutWhen(shortcut: .cancelAction, enabled: !showsList))
                    Button("儲存") { save(trimmed, learnable) }
                        .buttonStyle(SheetPillButtonStyle(.primary))
                        .modifier(ShortcutWhen(shortcut: .defaultAction, enabled: !(showsList && highlighted != nil)))
                        .disabled(!canSave)
                }
            }
            .sheetChrome(width: 480)
            .onAppear {
                name = current
                learn = voice?.learn ?? true
                // 從 DB 重讀 peopleOverview、meetingPeople，寫進 AppModel 快取
                model.reloadPeopleOverview()
                people = model.peopleOverview.map { SpeakerRename.PersonSuggestion(id: $0.id, name: $0.name, isMe: $0.isMe) }
                listOpen = !people.isEmpty
                // 填入目前的名字會觸發 onChange；等那一次過了再開始依打字過濾
                DispatchQueue.main.async { ready = true }
            }
            .onChange(of: nameFocused) { _, focused in
                if focused {
                    if keepListClosed {
                        keepListClosed = false
                        return
                    }
                    showAllOnFocus = true
                    highlighted = nil
                    listOpen = !people.isEmpty
                }
            }
            .onChange(of: name) { _, _ in
                guard ready else { return }
                // 點選會改名字；SwiftUI 的 onChange 可能在 pick() 返回後才跑，那時不能把列表再打開
                if applyingPick || pickedName == name {
                    applyingPick = false
                    pickedName = nil
                    return
                }
                keepListClosed = false
                showAllOnFocus = false
                highlighted = nil
                if nameFocused { listOpen = !people.isEmpty }
            }
            .onKeyPress(.escape) {
                guard showsList else { return .ignored }
                collapseList()
                return .handled
            }
            .onExitCommand {
                if showsList { collapseList() } else { dismiss() }
            }
        }
    }

    /// 名字欄（樣子同 `SheetTextField`）；聚焦列出人物，↑↓ 亮選、Return 填入亮選的人（列表沒亮選時仍是儲存）
    ///
    /// - Parameters:
    ///   - canSave: 能不能按儲存
    ///   - learnable: 顯示「用這段聲音認得他」且儲存時要帶 `learn`
    ///   - trimmed: 去空白後的名字，儲存時用
    ///   - suggestions: 目前列出的建議人物
    ///   - showsList: 建議列表是否展開（影響 Return、方向鍵）
    /// - Returns: 名字輸入欄
    private func nameField(canSave: Bool, learnable: Bool, trimmed: String, suggestions: [SpeakerRename.PersonSuggestion], showsList: Bool) -> some View {
        TextField(String(localized: "例如：小明"), text: $name)
            .textFieldStyle(.plain)
            .font(.system(size: 15))
            .focused($nameFocused)
            .focusEffectDisabled()
            .sheetFieldBox(focused: nameFocused)
            .onSubmit {
                if showsList, let highlighted, suggestions.indices.contains(highlighted) {
                    pick(suggestions[highlighted])
                } else if canSave {
                    save(trimmed, learnable)
                }
            }
            .onKeyPress(.upArrow) { moveHighlight(-1, count: suggestions.count, showsList: showsList) }
            .onKeyPress(.downArrow) { moveHighlight(1, count: suggestions.count, showsList: showsList) }
            // TextField 會先吃掉方向鍵；onMoveCommand 才收得到 ↑↓
            .onMoveCommand { direction in
                switch direction {
                case .up: _ = moveHighlight(-1, count: suggestions.count, showsList: showsList)
                case .down: _ = moveHighlight(1, count: suggestions.count, showsList: showsList)
                default: break
                }
            }
            .onAppear { DispatchQueue.main.async { nameFocused = true } }
    }

    /// 可捲動的建議列表（大約 6 列高）
    ///
    /// - Parameter suggestions: 要列出的建議人物
    /// - Returns: 建議列表
    private func suggestionList(_ suggestions: [SpeakerRename.PersonSuggestion]) -> some View {
        ScrollViewReader { proxy in
            ScrollView {
                VStack(alignment: .leading, spacing: 2) {
                    ForEach(Array(suggestions.enumerated()), id: \.element.id) { index, person in
                        Button { pick(person) } label: {
                            HStack(spacing: 8) {
                                PersonAvatar(name: person.name, color: Color.person(person.name), size: 18,
                                             isMe: person.isMe, scales: false)
                                Text(person.name).lineLimit(1)
                                Spacer(minLength: 0)
                            }
                            .padding(.horizontal, 8)
                            .padding(.vertical, 5)
                            .background(highlighted == index ? Color.primary.opacity(0.08) : Color.clear,
                                        in: RoundedRectangle(cornerRadius: 6, style: .continuous))
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .id(person.id)
                        .accessibilityLabel(Text(person.name))
                    }
                }
            }
            .onChange(of: highlighted) { _, index in
                guard let index, suggestions.indices.contains(index) else { return }
                proxy.scrollTo(suggestions[index].id)
            }
        }
        // 大約 6 列，其餘捲動
        .frame(maxHeight: 196)
        .padding(6)
        .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
    }

    /// 移動鍵盤亮選的建議列
    ///
    /// - Parameters:
    ///   - delta: 方向（-1 上、1 下）
    ///   - count: 建議有幾列
    ///   - showsList: 列表是否展開
    /// - Returns: `.handled` 表示吃掉方向鍵，`.ignored` 交給別的
    private func moveHighlight(_ delta: Int, count: Int, showsList: Bool) -> KeyPress.Result {
        guard showsList, count > 0 else { return .ignored }
        if let highlighted {
            self.highlighted = min(max(highlighted + delta, 0), count - 1)
        } else {
            highlighted = delta > 0 ? 0 : count - 1
        }
        return .handled
    }

    /// 把名字欄改成選中人物的 canonical 名字，不收合鍵盤，不儲存
    ///
    /// - Parameter person: 選中的認識的人
    private func pick(_ person: SpeakerRename.PersonSuggestion) {
        applyingPick = true
        pickedName = person.name
        name = person.name
        showAllOnFocus = false
        collapseList()
        keepListClosed = true
        nameFocused = true
        DispatchQueue.main.async { applyingPick = false }
    }

    /// 收合建議列表、清掉亮選
    private func collapseList() {
        listOpen = false
        highlighted = nil
    }

    private func hint(automatic: Bool, learnable: Bool, empty: Bool) -> String {
        if empty { return String(localized: "名字不能是空的。") }
        let usage = learnable ? String(localized: "整場逐字稿和之後的會議紀錄都會用這個名字。")
            : String(localized: "整場逐字稿和之後的會議紀錄都會用這個名字；拾音也會記住這個人的聲音，之後的會議自動帶入。")
        return automatic ? String(localized: "這個名字是拾音認出聲音後自動帶入的，不對的話直接改，或按「不是他」。") + usage : usage
    }

    private func save(_ trimmed: String, _ learnable: Bool) {
        dismiss()
        model.renameSpeaker(idx, to: trimmed, learnVoice: learnable ? learn : nil)
    }
}

/// 依條件決定是否綁定快捷鍵（列表展開時取消不接 Esc、列表亮選時儲存不接 Return）
private struct ShortcutWhen: ViewModifier {
    let shortcut: KeyboardShortcut
    let enabled: Bool
    func body(content: Content) -> some View {
        if enabled { content.keyboardShortcut(shortcut) } else { content }
    }
}

/// 主視窗打開重新命名說話者的彈窗（R160.2）：拆成自己的修飾器，主視窗那一串太長時 CI 的編譯器型別檢查會逾時
struct SpeakerRenameSheets: ViewModifier {
    @Environment(AppModel.self) private var model

    private struct Target: Identifiable { let id: Int }

    func body(content: Content) -> some View {
        content.sheet(item: Binding(get: { model.renamingSpeaker.map(Target.init) }, set: { model.renamingSpeaker = $0?.id })) {
            RenameSpeakerSheet(idx: $0.id)
        }
    }
}

/// 改名時的「用這段聲音認得他」（R130.1、design §104.3）：預設勾；取消就只改名字、不記這段聲音
struct LearnVoiceToggle: View {
    @Binding var isOn: Bool

    /// 聲紋功能打開、名字不是空的或預設的「說話者 N」時才顯示
    static func shows(for name: String) -> Bool {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return AppSettings.voiceprints && !trimmed.isEmpty && !AppDatabase.isDefaultSpeakerName(trimmed)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            Toggle("用這段聲音認得他", isOn: $isOn)
                .toggleStyle(.checkbox)
                .font(.callout)
            Text("之後的會議會自動認出他。這段聲音混了別人或收音很差時取消勾選。")
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.leading, 20)
        }
    }
}
