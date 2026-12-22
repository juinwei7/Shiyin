import SwiftUI
import UniformTypeIdentifiers

// 側欄的資料夾列和它的選單、拖曳（從 MainWindow.swift 分出來，2026-12-01）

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
    /// 子資料夾縮排幾格（R153.3，一格 16 pt）
    var indent = 0
    let action: () -> Void
    @State private var hovering = false
    @State private var dropState: SidebarDropState?
    @State private var height: CGFloat = 28

    /// 輔助使用的值：展開了沒、幾場（右邊不顯示場數）、共用資料夾
    private var accessibilityState: String {
        let meetings = countLabel ?? String(localized: "\(count) 場")
        guard let folder else { return meetings }
        let state = String(localized: "\(folder.expanded ? String(localized: "已展開") : String(localized: "已收起"))、\(meetings)")
        return folder.shared ? String(localized: "共用資料夾、\(state)") : state
    }

    struct FolderState {
        var expanded: Bool
        /// 右上角的標記：齒輪（有自動加入條件）
        var badge: String?
        /// 共用資料夾（R151.2）：名稱旁邊一個灰色的小 person.2
        var shared = false
    }

    var body: some View {
        let showMenu = menu != nil && (hovering || selected)
        let state = dropState
        let into = state == .into
        HStack {
            HStack {
                Label {
                    if folder?.shared == true {
                        HStack(spacing: 5) {
                            Text(name)
                            Image(systemName: "person.2").font(.system(size: 10)).foregroundStyle(.secondary)
                                .accessibilityHidden(true)
                        }
                    } else {
                        Text(name)
                    }
                } icon: {
                    // 拖東西進來時也是打開的資料夾
                    if let folder { FolderGlyph(open: folder.expanded || into, badge: folder.badge) } else { Image(systemName: symbol) }
                }
                // 圖示跟字同色（不用側欄預設的主色）；選到時一塊灰底，拖東西進來時青瓷綠
                .labelStyle(SidebarLabelStyle())
                .padding(.leading, CGFloat(indent) * SidebarPeekIndent.step)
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
        .onSettledHover { hovering = $0 }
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
    /// DEBUG 截圖（ImageRenderer）畫不出收拖曳的 view
    @Environment(\.snapshotMode) private var snapshotMode

    func body(content: Content) -> some View {
        if let drop, !snapshotMode {
            let types = [drop.meetings != nil ? UTType.shiyinMeetingIDs : nil, drop.item != nil || drop.into != nil ? .shiyinSidebarItem : nil,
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
                    folderButton(item.id, name: item.name)
                }
                if !model.folders.isEmpty { Divider() }
                Button("新資料夾…", systemImage: "folder.badge.plus") { if !targets.isEmpty { model.renameTarget = .newFolder(targets) } }
                Button("移出資料夾", systemImage: "minus.circle") { model.moveToFolder(targets, folderId: nil) }
            } else if case .same(let folder) = current {
                // 照路徑順序、子資料夾縮排（R153.6）；現在的那個打勾停用
                ForEach(model.folders, id: \.id) { item in
                    folderButton(item.id, name: item.name, current: item.id == folder)
                }
                if !model.folders.isEmpty { Divider() }
                Button("新資料夾…", systemImage: "folder.badge.plus") { if !targets.isEmpty { model.renameTarget = .newFolder(targets) } }
                if let folder {
                    Button("移出「\(model.folderName(folder))」", systemImage: "minus.circle") { model.moveToFolder(targets, folderId: nil) }
                }
            }
        }
    }
}

extension FolderMenu {
    /// 一個資料夾：子資料夾縮排（標題前面加全形空白），輔助使用唸完整路徑
    fileprivate func folderButton(_ id: Int64, name: String, current: Bool = false) -> some View {
        Button { model.moveToFolder(targets, folderId: id) } label: {
            if current { Label(MenuEntry.indented(name, model.folderIndent(id)), systemImage: "checkmark") } else { Text(MenuEntry.indented(name, model.folderIndent(id))) }
        }
        .disabled(current)
        .accessibilityLabel(Text(model.folderPathText(id)))
    }
}

/// 正在編輯條件的資料夾（sheet(item:) 要 Identifiable）
struct EditingFolder: Identifiable {
    let id: Int64
}
