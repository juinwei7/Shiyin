import AppKit
import UniformTypeIdentifiers

// MARK: - 拖曳（R103、design §77）

extension UTType {
    /// 拖的會議（id 用逗號分開），只在拾音裡面（Info.plist 宣告）
    static let shiyinMeetingIDs = UTType(exportedAs: "com.weiwei.shiyin.meeting-ids")
    /// 拖的資料夾（鍵：folderid:<id>）
    static let shiyinSidebarItem = UTType(exportedAs: "com.weiwei.shiyin.sidebar-item")
}

/// 側欄「資料夾」那一段的一列
struct SidebarFolderItem: Identifiable {
    var folderId: Int64
    var name: String
    var count: Int
    /// 第一層是 0（子資料夾一層縮排一格，R153.3）
    var depth = 0

    var key: String { AppModel.folderKey(folderId) }
    var id: String { key }
}

/// 側欄「資料夾」那一段看得到的一行（R153.3）：資料夾，或展開的資料夾這一層最近的會議（排在它的子資料夾後面）
enum SidebarFolderLine: Identifiable {
    case folder(SidebarFolderItem)
    case peek(folderId: Int64, depth: Int)

    var id: String {
        switch self {
        case .folder(let item): item.key
        case .peek(let folderId, _): "peek-" + AppModel.folderKey(folderId)
        }
    }
}

extension AppModel {
    /// 拖曳排序的鍵 → 資料夾 id
    nonisolated static func folderId(fromKey key: String) -> Int64? {
        key.hasPrefix("folderid:") ? Int64(key.dropFirst("folderid:".count)) : nil
    }

    /// 同一層的資料夾（parent nil 是第一層）：拖曳排過的照 sidebarOrder，沒排過的（新的）在後面，照名稱
    func sidebarChildren(_ parent: Int64?) -> [SidebarFolderItem] { sidebarChildren(parent, sidebarOrderContext) }

    /// 排側欄要用的：各資料夾的場數、拖曳排過的順序。走整棵樹（每次重畫）時只算一次，
    /// 原本每個資料夾都把所有會議重算一次（O(資料夾 × 會議)，code review 2026-12-07）
    private struct SidebarOrderContext {
        let counts: [Int64: Int]
        let rank: [String: Int]
    }

    private var sidebarOrderContext: SidebarOrderContext {
        SidebarOrderContext(counts: Dictionary(grouping: meetings.compactMap(\.meeting.folderId), by: { $0 }).mapValues(\.count),
                            rank: Dictionary(sidebarOrder.enumerated().map { ($1, $0) }, uniquingKeysWith: { a, _ in a }))
    }

    private func sidebarChildren(_ parent: Int64?, _ context: SidebarOrderContext) -> [SidebarFolderItem] {
        let tree = folderTree
        let counts = context.counts
        let depth = parent.map { tree.depth($0) } ?? 0
        let defaults = tree.childIds(parent).compactMap { id in tree.folder(id).map { SidebarFolderItem(folderId: id, name: $0.name, count: counts[id] ?? 0, depth: depth) } }
            .sorted { a, b in
                let order = a.name.localizedStandardCompare(b.name)
                return order == .orderedSame ? a.folderId < b.folderId : order == .orderedAscending
            }
        let rank = context.rank
        return defaults.enumerated().sorted { a, b in
            switch (rank[a.element.key], rank[b.element.key]) {
            case let (x?, y?): return x < y
            case (_?, nil): return true
            case (nil, _?): return false
            case (nil, nil): return a.offset < b.offset
            }
        }.map(\.element)
    }

    /// 所有資料夾照側欄的順序：每個資料夾後面接它的子資料夾（不管有沒有展開）
    var sidebarFolderItems: [SidebarFolderItem] { sidebarFolderItems(replacing: nil) }

    /// replacing：某一層換成這個順序（拖曳排序後寫回 sidebarOrder 用）
    private func sidebarFolderItems(replacing: (parent: Int64?, items: [SidebarFolderItem])?) -> [SidebarFolderItem] {
        var out: [SidebarFolderItem] = []
        var seen: Set<Int64> = []
        let context = sidebarOrderContext
        func visit(_ parent: Int64?) {
            let items = replacing.flatMap { $0.parent == parent ? $0.items : nil } ?? sidebarChildren(parent, context)
            for item in items where seen.insert(item.folderId).inserted {
                out.append(item)
                visit(item.folderId)
            }
        }
        visit(nil)
        return out
    }

    /// 側欄「資料夾」那一段看得到的行（R153.3）：展開的資料夾先列子資料夾（各自可以再展開），再列這一層最近的會議；
    /// 收起時子資料夾一起藏起來
    var sidebarFolderLines: [SidebarFolderLine] {
        var out: [SidebarFolderLine] = []
        var seen: Set<Int64> = []
        let context = sidebarOrderContext
        func visit(_ parent: Int64?) {
            for item in sidebarChildren(parent, context) where seen.insert(item.folderId).inserted {
                out.append(.folder(item))
                guard isRowExpanded(item.key) else { continue }
                visit(item.folderId)
                out.append(.peek(folderId: item.folderId, depth: item.depth))
            }
        }
        visit(nil)
        return out
    }

    /// 把一個資料夾拖到另一個的前面或後面（R103.2）：排序只在同一層裡；不同層時先移到那一層再排序（R153.4，不能放的不動）
    func moveSidebarItem(_ key: String, to target: String, before: Bool) {
        guard key != target, let dragged = Self.folderId(fromKey: key), let targetId = Self.folderId(fromKey: target),
              folderTree.folder(dragged) != nil, folderTree.folder(targetId) != nil else { return }
        let parent = folderTree.parent(targetId)
        if folderTree.parent(dragged) != parent {
            guard folderTree.moveProblem(dragged, to: parent) == nil else { return }
            moveFolder(dragged, parent: parent)
            guard folderTree.parent(dragged) == parent else { return }
        }
        var items = sidebarChildren(parent)
        guard let from = items.firstIndex(where: { $0.key == key }) else { return }
        let moved = items.remove(at: from)
        guard let to = items.firstIndex(where: { $0.key == target }) else { return }
        items.insert(moved, at: before ? to : to + 1)
        sidebarOrder = sidebarFolderItems(replacing: (parent, items)).map(\.key)
    }

    /// 往上、往下移一格（VoiceOver 的動作）：同一層裡
    func moveSidebarItem(_ key: String, by offset: Int) {
        guard let id = Self.folderId(fromKey: key), folderTree.folder(id) != nil else { return }
        let keys = sidebarChildren(folderTree.parent(id)).map(\.key)
        guard let i = keys.firstIndex(of: key), keys.indices.contains(i + offset) else { return }
        moveSidebarItem(key, to: keys[i + offset], before: offset < 0)
    }

    /// 拖一個資料夾放到另一個資料夾上（R153.4）：放進去、放在前面或後面（那一層）可不可以
    func canDropSidebarItem(_ key: String, on target: String, _ state: SidebarDropState) -> Bool {
        guard let dragged = Self.folderId(fromKey: key), let targetId = Self.folderId(fromKey: target), dragged != targetId else { return false }
        switch state {
        case .into: return folderTree.moveProblem(dragged, to: targetId) == nil && folderTree.parent(dragged) != targetId
        case .before, .after:
            let parent = folderTree.parent(targetId)
            return folderTree.parent(dragged) == parent || folderTree.moveProblem(dragged, to: parent) == nil
        }
    }

    /// 拖一場會議時帶的會議：在多選裡就是整個多選（列表的順序）
    func dragIDs(for id: Int64) -> [Int64] {
        let multi = multiSelected
        return multi.count > 1 && multi.contains(id) ? multi : [id]
    }

    /// 點下面列表的會議（design §77）：一般是只選這場；⌘ 加入或拿掉；⇧ 從上一次點的那場選到這場（照列表看到的順序）
    func clickMeetingRow(_ id: Int64, modifiers: NSEvent.ModifierFlags) {
        // 看著詞彙表時點會議：回到會議（R129）
        if sidebarMode == .glossary { sidebarMode = .meetings }
        if modifiers.contains(.command) {
            var ids = listSelection
            if ids.contains(id) { ids.remove(id) } else { ids.insert(id) }
            listSelection = ids
            selectionAnchor = id
        } else if modifiers.contains(.shift), let anchor = selectionAnchor ?? selection {
            let order = meetingGroups.flatMap(\.rows).map(\.id)
            if let a = order.firstIndex(of: anchor), let b = order.firstIndex(of: id) {
                listSelection = Set(order[min(a, b)...max(a, b)])
            } else {
                listSelection = [id]
            }
        } else {
            listSelection = [id]
            selectionAnchor = id
        }
    }

    /// 會議拖到下面列表的標題：移進現在看的資料夾；「其他會議」是移出資料夾
    func dropOnListHeader(_ ids: [Int64]) {
        if let folder = folderFilter {
            moveToFolder(ids, folderId: folder)
        } else if listShowsOthersOnly {
            let inFolder = ids.filter { id in meetings.first { $0.id == id }?.meeting.folderId != nil }
            if inFolder.isEmpty {
                noticeMessage = ids.count == 1 ? String(localized: "這場會議沒有在任何資料夾裡") : String(localized: "這些會議都沒有在資料夾裡")
            } else {
                moveToFolder(inFolder, folderId: nil)
            }
        }
    }

    /// 下面列表的標題能不能收會議（看所有會議、有篩選時不行）
    var listHeaderAcceptsMeetings: Bool {
        !showTrash && (folderFilter != nil || listShowsOthersOnly)
    }

    /// 從 Finder 拖到資料夾上的檔案：匯入到那個資料夾（R103.3）；參考文件（PDF 這類）要拖到會議頁
    func importDropped(_ urls: [URL], into folder: Int64) {
        let files = urls.filter { !DocumentReader.isDroppedDocument($0) }
        if files.isEmpty {
            errorMessage = String(localized: "參考文件請拖到會議頁，會加進那場會議")
            return
        }
        importFolderOverride = folder
        requestImport(files)
        importFolderOverride = nil
        if showImportSheet { pendingImportFolder = folder }
    }
}
