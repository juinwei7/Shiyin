import Foundation

/// 資料夾的層次（R153、design §128.2）：最多三層，名字只在同一層裡不重複。純邏輯，資料庫的規則、畫面的選單都用它
struct FolderTree {
    /// 第一層是 1，最多 3
    static let maxDepth = 3
    /// 完整路徑的分隔（「產品 / 客戶 / 2026-12」）；MCP、匯出、依資料夾分組的組名都用它
    static let separator = " / "

    private(set) var byId: [Int64: Folder] = [:]
    /// 上層 → 直接的子資料夾（nil 是第一層），照 id
    private(set) var children: [Int64?: [Int64]] = [:]

    init(_ folders: [Folder] = []) {
        for folder in folders {
            guard let id = folder.id else { continue }
            byId[id] = folder
        }
        for folder in folders {
            guard let id = folder.id else { continue }
            // 上層不在（不該發生）時當成第一層
            let parent = folder.parentId.flatMap { byId[$0] == nil ? nil : $0 }
            children[parent, default: []].append(id)
        }
        for key in children.keys { children[key]?.sort() }
    }

    var isEmpty: Bool { byId.isEmpty }

    func folder(_ id: Int64?) -> Folder? { id.flatMap { byId[$0] } }

    /// 上層（第一層、找不到是 nil）
    func parent(_ id: Int64) -> Int64? {
        guard let parent = byId[id]?.parentId, byId[parent] != nil else { return nil }
        return parent
    }

    /// 第一層到上層（不含自己）；壞掉的資料（繞圈）停在繞回來的地方
    func ancestors(_ id: Int64) -> [Int64] {
        var chain: [Int64] = []
        var seen: Set<Int64> = [id]
        var current = parent(id)
        while let p = current, seen.insert(p).inserted {
            chain.append(p)
            current = parent(p)
        }
        return chain.reversed()
    }

    /// 名稱陣列：第一層到這一層；找不到是空的
    func path(_ id: Int64?) -> [String] {
        guard let id, let folder = byId[id] else { return [] }
        return ancestors(id).compactMap { byId[$0]?.name } + [folder.name]
    }

    /// 「A / B / C」；找不到是空字串
    func pathText(_ id: Int64?) -> String { path(id).joined(separator: Self.separator) }

    /// 第一層是 1
    func depth(_ id: Int64) -> Int { ancestors(id).count + 1 }

    /// 直接的子資料夾（照 id）
    func childIds(_ parent: Int64?) -> [Int64] { children[parent] ?? [] }

    func hasChildren(_ id: Int64) -> Bool { !(children[id] ?? []).isEmpty }

    /// 所有子孫（不含自己），先上層再下層
    func descendants(_ id: Int64) -> [Int64] {
        var out: [Int64] = []
        var seen: Set<Int64> = [id]
        var queue = childIds(id)
        while !queue.isEmpty {
            let next = queue.removeFirst()
            guard seen.insert(next).inserted else { continue }
            out.append(next)
            queue += childIds(next)
        }
        return out
    }

    /// 自己和所有子孫（看某個資料夾時包含的範圍，R153.3）
    func subtree(_ id: Int64) -> Set<Int64> { Set([id] + descendants(id)) }

    /// 子樹的高度：自己算 1，有子資料夾 2、有孫資料夾 3
    func height(_ id: Int64) -> Int {
        var best = 1
        var stack: [(Int64, Int)] = [(id, 1)]
        var seen: Set<Int64> = []
        while let (node, level) = stack.popLast() {
            guard seen.insert(node).inserted else { continue }
            best = max(best, level)
            stack += childIds(node).map { ($0, level + 1) }
        }
        return best
    }

    /// 同一層裡叫這個名字的資料夾（parent nil 是第一層）
    func sibling(named name: String, parent: Int64?, excluding: Int64? = nil) -> Int64? {
        childIds(parent).first { $0 != excluding && byId[$0]?.name == name }
    }

    /// 可不可以在這裡建子資料夾：第一層一定可以；上層是第三層、共用資料夾不行（R153.1）
    func canCreate(under parent: Int64?) -> Bool {
        guard let parent else { return true }
        guard let folder = byId[parent] else { return false }
        return folder.shared == 0 && depth(parent) < Self.maxDepth
    }

    /// 移動資料夾不行的原因（R153.4、design §128.2）
    enum MoveProblem: Equatable {
        /// 放進自己或自己的子資料夾
        case intoItself
        /// 放完超過三層
        case tooDeep
        /// 新的那一層已經有同名的（不合併）
        case nameTaken(String)
        /// 自己是共用資料夾、新的上層是共用資料夾
        case shared
        case notFound
    }

    /// 移到 parent 底下（nil 是第一層）可不可以；可以是 nil。已經在那裡也是 nil
    func moveProblem(_ id: Int64, to parent: Int64?) -> MoveProblem? {
        guard let folder = byId[id] else { return .notFound }
        if folder.shared != 0 { return .shared }
        if let parent {
            guard let target = byId[parent] else { return .notFound }
            if parent == id || descendants(id).contains(parent) { return .intoItself }
            if target.shared != 0 { return .shared }
            if depth(parent) + height(id) > Self.maxDepth { return .tooDeep }
        }
        if self.parent(id) == parent { return nil }
        if sibling(named: folder.name, parent: parent, excluding: id) != nil { return .nameTaken(folder.name) }
        return nil
    }

    /// 「移到…」的一個位置（R153.4、design §128.3）
    struct MoveTarget: Equatable {
        /// nil 是第一層
        var parent: Int64?
        /// 縮排幾格（第一層 0）
        var indent: Int
        /// 現在就在這裡（打勾、停用）
        var current: Bool
        /// 放不進去的原因（停用、滑過說明）；可以放是 nil
        var problem: MoveProblem?
    }

    /// 「移到…」列的位置：「第一層」和照路徑順序的資料夾；自己、自己的子孫、共用資料夾、第三層（本來就不能有子資料夾）不列，
    /// 放完超過三層、那一層有同名的停用。自己是共用資料夾時是空的（共用資料夾不能移）
    func moveTargets(_ id: Int64) -> [MoveTarget] {
        guard let folder = byId[id], folder.shared == 0 else { return [] }
        let excluded = subtree(id)
        func target(_ parent: Int64?) -> MoveTarget {
            let current = self.parent(id) == parent
            return MoveTarget(parent: parent, indent: parent.map { depth($0) - 1 } ?? 0, current: current,
                              problem: current ? nil : moveProblem(id, to: parent))
        }
        return [target(nil)] + sortedByPath().filter { !excluded.contains($0) && canCreate(under: $0) }.map(target)
    }

    /// 依資料夾分組的順序（R153.6）：照完整路徑，不在資料夾（nil）的放最後
    func groupOrder(_ folders: Set<Int64?>) -> [Int64?] {
        folders.sorted { a, b in
            guard let a, let b else { return a != nil && b == nil }
            let pa = path(a), pb = path(b)
            return pa == pb ? a < b : Self.pathLess(pa, pb)
        }
    }

    /// 共用（R153.7）：第一層、裡面沒有子資料夾
    func canShare(_ id: Int64) -> Bool { byId[id] != nil && parent(id) == nil && !hasChildren(id) }

    /// 路徑的排序：一層一層照名稱比（短的在前）
    static func pathLess(_ a: [String], _ b: [String]) -> Bool {
        for (x, y) in zip(a, b) {
            switch x.localizedStandardCompare(y) {
            case .orderedAscending: return true
            case .orderedDescending: return false
            case .orderedSame: continue
            }
        }
        return a.count < b.count
    }

    /// 所有資料夾照完整路徑排序（選單、自動加入的條件），id 小的在前
    func sortedByPath() -> [Int64] {
        let paths = Dictionary(uniqueKeysWithValues: byId.keys.map { ($0, path($0)) })
        return byId.keys.sorted { a, b in
            let pa = paths[a]!, pb = paths[b]!
            if pa == pb { return a < b }
            return Self.pathLess(pa, pb)
        }
    }
}
