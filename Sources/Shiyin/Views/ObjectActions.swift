import SwiftUI

// 每一種東西都能直接改、刪（R100、design §74）：畫面上的「⋯」、右鍵、「更多」用同一份選單內容

/// 選單裡會刪掉、移除東西的項目：紅色的字和圖示（R101）。macOS 的選單不會照 role 變色，
/// 要自己上色；title 已經查過字串表（呼叫的地方用 `String(localized:)`）
struct DestructiveMenuButton: View {
    let title: String
    var systemImage = "trash"
    let action: () -> Void

    init(_ title: String, systemImage: String = "trash", action: @escaping () -> Void) {
        self.title = title
        self.systemImage = systemImage
        self.action = action
    }

    var body: some View {
        Button(role: .destructive, action: action) {
            Label { Text(verbatim: title).foregroundStyle(.red) } icon: { Image(systemName: systemImage).foregroundStyle(.red) }
        }
        // 選單的圖示用主色畫（字用前景色）
        .tint(.red)
    }
}

extension View {
    /// 選單項目顯示圖示（macOS 的選單預設只顯示文字；R101）；圖示跟字同色，不用 app 的主色
    func menuIcons() -> some View { labelStyle(.titleAndIcon).tint(.primary) }
}

/// 選單列（系統選單）裡放同一份「⋯」的內容（R100：選到資料夾時的「資料夾」選單，design §126.2）
struct MenuEntryItems: View {
    let entries: [MenuEntry]

    var body: some View {
        ForEach(entries) { entry in
            switch entry.kind {
            case .divider: Divider()
            case .header: Text(verbatim: entry.title)
            case .submenu(let items):
                Menu { MenuEntryItems(entries: items) } label: { label(entry) }
                    .disabled(!entry.enabled)
            case .action(let action):
                if entry.destructive {
                    DestructiveMenuButton(entry.title, systemImage: entry.icon ?? "trash", action: action).disabled(!entry.enabled)
                } else {
                    Button(action: action) { label(entry) }.disabled(!entry.enabled)
                        .help(entry.help ?? "")
                        .modifier(MenuEntryAccessibilityName(name: entry.accessibilityName))
                }
            }
        }
    }

    @ViewBuilder private func label(_ entry: MenuEntry) -> some View {
        if let icon = entry.icon { Label { Text(verbatim: entry.indentedTitle) } icon: { Image(systemName: icon) } } else { Text(verbatim: entry.indentedTitle) }
    }
}

// MARK: - 紀錄的條目（R100、design §74）

/// 在哪一張人物卡片裡（PeopleNotes）。同一條待辦在好幾張都有（好幾位負責人）時，編輯框只放在 editing 那一張
struct NoteItemCard: Equatable {
    let index: Int
    let editing: Bool
}

extension EnvironmentValues {
    @Entry var noteItemCard: NoteItemCard?
}

/// 一條紀錄的動作：雙擊就地改、右鍵、滑過時行尾的「⋯」。ref 是 nil（不是這場會議的紀錄）時什麼都不加
private struct NoteItemActions: ViewModifier {
    @Environment(AppModel.self) private var model
    @Environment(\.noteItemCard) private var card
    let ref: NoteItemRef?
    let text: String
    let time: String

    func body(content: Content) -> some View {
        if let ref {
            content
                // 整行（含行尾空白）都可以右鍵、雙擊：先撐滿整行再設可點的範圍（反過來的話只有字的範圍收得到；
                // 2026-11-16 自己驗收時發現）。文字不當成可選取（selectableUnlessEditable），右鍵才是這一份
                .frame(maxWidth: .infinity, alignment: .leading)
                .contentShape(Rectangle())
                .onTapGesture(count: 2) { model.beginNoteItemEdit(ref, card: card?.index) }
                .floatingRowMenu { model.noteItemMenu(ref, text: text, time: time, card: card?.index) }
        } else {
            content
        }
    }
}

extension View {
    func noteItemActions(ref: NoteItemRef?, text: String, time: String) -> some View {
        modifier(NoteItemActions(ref: ref, text: text, time: time))
    }
}

/// 就地改一條紀錄：Return 儲存、Esc 取消；待辦只改事項
struct NoteItemEditor: View {
    @Environment(AppModel.self) private var model
    /// 人物頁的待辦存到那一場（不一定是正在看的會議）；沒給是存到正在看的會議
    var save: ((String) -> Void)?

    var body: some View {
        if let edit = model.noteItemEdit {
            InlineItemEditor(initial: model.noteItemDraft,
                             boxes: model.noteItemBoxes,
                             focusRequest: model.noteItemFocusRequest,
                             typed: { model.noteItemTyped($0) },
                             save: save ?? { model.editNoteItem(edit.ref, text: $0, original: edit.original) },
                             cancel: { model.cancelNoteItemEdit() })
                .id(edit.id)
                // 剛換到看得到這一條的顯示方式：框排好了才捲得過去
                .onAppear { if model.noteItemBoxes.takeReturn() { DispatchQueue.main.async { model.noteItemFocusRequest += 1 } } }
        }
    }
}

/// 把就地改的那一格（連「取消」「儲存」）捲到畫面中間：一條改到一半又去改別條，不換過去（beginNoteItemEdit），
/// 不帶回去的話「先儲存或取消」不知道在哪裡按（同逐字稿的 flashSegment）
private struct ShowsNoteItemEdit: ViewModifier {
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func body(content: Content) -> some View {
        ScrollViewReader { proxy in
            content.onChange(of: model.noteItemFocusRequest) {
                guard let id = model.noteItemEdit?.id else { return }
                withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.25)) { proxy.scrollTo(id, anchor: .center) }
            }
        }
    }
}

extension View {
    func showsNoteItemEdit() -> some View { modifier(ShowsNoteItemEdit()) }
}

/// 就地改一條字的框和按鈕（會議頁的紀錄、人物頁的待辦共用，R100、R85.9）：Return 儲存、Esc 取消，空的時不能存
struct InlineItemEditor: View {
    let initial: String
    /// 記這個框在不在畫面上、有沒有焦點；出現時要不要焦點也看它
    let boxes: NoteItemBoxes
    /// 換了就把焦點叫回來
    let focusRequest: Int
    let typed: (String) -> Void
    let save: (String) -> Void
    let cancel: () -> Void
    @State private var text = ""
    @State private var box = UUID()
    @FocusState private var focused: Bool

    private var isBlank: Bool { text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            TextField("這一條的內容", text: $text, axis: .vertical)
                .textFieldStyle(.sheet)
                .focused($focused)
                .onSubmit { if !isBlank { save(text) } }
                .onExitCommand { cancel() }
            HStack(spacing: 8) {
                Text("Return 儲存、Esc 取消").font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("取消") { cancel() }
                    .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                Button("儲存") { save(text) }
                    .buttonStyle(SheetPillButtonStyle(.primary, compact: true))
                    .disabled(isBlank)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .onAppear {
            text = initial
            if boxes.appeared(box) { focused = true }
        }
        .onDisappear { boxes.disappeared(box) }
        .onChange(of: focused) { boxes.focusChanged(box, to: focused) }
        .onChange(of: focusRequest) { DispatchQueue.main.async { focused = true } }   // 選單正在收，晚一輪才收得到焦點
        .onChange(of: text) { typed(text) }
    }
}

extension View {
    /// 能直接改的紀錄（R100）不開文字選取：開了的話右鍵是系統的文字選單、雙擊只選到一個詞。
    /// 要拷貝用右鍵的「拷貝」，要改一部分雙擊進去改
    @ViewBuilder
    func selectableUnlessEditable(_ editable: Bool) -> some View {
        if editable { self } else { textSelection(.enabled) }
    }
}
