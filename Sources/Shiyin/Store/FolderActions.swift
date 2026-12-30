import AppKit
import Foundation
import GRDB
import os

/// 資料夾的操作（R9.2、R153；AppModel 照功能分檔，2026-12-01。條件、自動加入在 OrganizeActions.swift，層次的規則在 FolderTree）
extension AppModel {
    // MARK: 資料夾（R9.2）

    /// 現有的資料夾（資料夾表裡的每一個，R104 的空資料夾也在）和各自的場數（只算直接放在這一層的，不含垃圾桶），
    /// 照完整路徑排序（子資料夾接在上層後面，R153.6）
    var folders: [(id: Int64, name: String, count: Int)] {
        let counts = Dictionary(grouping: meetings.compactMap(\.meeting.folderId), by: { $0 }).mapValues(\.count)
        return folderTree.sortedByPath().compactMap { id in folderTree.folder(id).map { (id: id, name: $0.name, count: counts[id] ?? 0) } }
    }

    /// 資料夾的名字（R118：只用來顯示）；nil、找不到是空字串
    func folderName(_ id: Int64?) -> String {
        guard let id else { return "" }
        return folderTree.folder(id)?.name ?? ""
    }

    /// 完整路徑「產品 / 客戶 / 2026-12」（R153.6）：說明、依資料夾分組的組名、會議頁的資料夾；nil、找不到是空字串
    func folderPathText(_ id: Int64?) -> String { folderTree.pathText(id) }

    /// 第一層是 0（縮排用）
    func folderIndent(_ id: Int64) -> Int { folderTree.depth(id) - 1 }

    /// 看某個資料夾時包含的範圍：自己和所有子孫（R153.3）
    func folderScope(_ id: Int64) -> Set<Int64> { folderTree.subtree(id) }

    /// 新會議要放進的資料夾：正在看某個資料夾時就放那裡（檔案拖到資料夾上是 importFolderOverride，照拖的地方）。
    /// 看著共用資料夾時不放：放進去同事就看得到，要自己移進去、經過移進共用資料夾的說明（R151.2，2026-12-07 code review 後使用者選的）
    var currentFolder: Int64? {
        if let importFolderOverride { return importFolderOverride }
        guard !showTrash, let folderFilter, folderSharing(folderFilter) == 0 else { return nil }
        return folderFilter
    }

    func moveToFolder(_ id: Int64, folderId: Int64?) { moveToFolder([id], folderId: folderId) }

    /// 建一個空的資料夾（R104，「資料夾」標題的「+」、⇧⌘N；R153.1 的「新增子資料夾…」帶 parent）；回傳新資料夾的 id。
    /// 同一層已經有這個名字、上層不能再分層（第三層、共用資料夾）時不建
    @discardableResult
    func createFolder(_ name: String, parent: Int64? = nil) -> Int64? {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, folderTree.sibling(named: name, parent: parent) == nil, folderTree.canCreate(under: parent) else { return nil }
        var id: Int64?
        guard perform(.all, { id = try db.createFolder(name, parent: parent) }) else { return nil }
        noticeMessage = String(localized: "已建立資料夾「\(folderPathText(id))」")
        if let parent { setRow(Self.folderKey(parent), expanded: true) }
        return id
    }

    /// 「新資料夾…」建好後把會議移進去（R102）：建在第一層，同名的就用那個
    func moveToNewFolder(_ ids: [Int64], name: String) {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return }
        var id: Int64?
        perform { id = try db.createFolder(name) }
        if let id { moveToFolder(ids, folderId: id) }
    }

    /// 移到資料夾（R9.2）；folderId 是 nil 時移出資料夾。多選時一起移（R88），已經在那裡的跳過。
    /// 移進共用資料夾、同事還看不到（雲端紀錄沒打開、這場不同步）時先說明（design §126.2），checkShared 是 false 時不問
    func moveToFolder(_ ids: [Int64], folderId: Int64?, checkShared: Bool = true) {
        let name = folderPathText(folderId)
        let targets = ids.filter { (try? db.meeting($0))?.folderId != folderId }
        if checkShared, !targets.isEmpty, sharedMoveNeedsCloud(targets, folderId: folderId), let folderId {
            sharedMovePrompt = SharedMovePrompt(ids: targets, folderId: folderId)
            return
        }
        if targets.isEmpty {
            if ids.count == 1 {
                noticeMessage = name.isEmpty ? String(localized: "這場會議沒有在任何資料夾裡") : String(localized: "這場會議已經在「\(name)」")
            } else {
                noticeMessage = name.isEmpty ? String(localized: "這些會議都沒有在資料夾裡") : String(localized: "這些會議都已經在「\(name)」")
            }
            return
        }
        guard perform(.all, { try db.setFolder(targets, folderId: folderId) }) else { return }
        if targets.count == 1 {
            noticeMessage = name.isEmpty ? String(localized: "已移出資料夾") : String(localized: "已移到「\(name)」")
        } else {
            noticeMessage = name.isEmpty ? String(localized: "已把 \(targets.count) 場會議移出資料夾") : String(localized: "已把 \(targets.count) 場會議移到「\(name)」")
        }
    }

    /// 這幾場會議所在的資料夾：都一樣時是 `.same(資料夾 id，nil 是都不在資料夾)`，不一樣時是 `.mixed`
    func commonFolder(_ ids: [Int64]) -> CommonFolder {
        // 照 id 找，不看現在是不是垃圾桶：開著垃圾桶去搜尋時，選的是還在的會議（同 meetingMenu）
        let rows = meetings.filter { ids.contains($0.id) }
        let folders = Set((rows.isEmpty ? trash.filter { ids.contains($0.id) } : rows).map(\.meeting.folderId))
        return folders.count == 1 ? .same(folders.first!) : .mixed
    }

    /// 重新命名（R118：只改資料夾那一筆）；改成同一層已經有的名字時合併進那一個（design §92.2），有子資料夾的不合併（R153.2）。
    /// 共用資料夾：我建立的先改伺服器的名稱、不合併；我加入的不能改（design §126.2）
    func renameFolder(_ id: Int64, to newName: String) {
        let name = newName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, name != folderName(id) else { return }
        switch folderSharing(id) {
        case 1: return renameSharedFolder(id, to: name)
        case 2: return
        default: break
        }
        let wasFiltering = folderFilter == id
        var kept = id
        perform { kept = try db.renameFolder(id, to: name) }
        guard kept != id else { return }
        // 合併：看的是原本那個時換成留下的那個；側欄拿掉原本那個（留下的那個照舊的位置）
        if wasFiltering { folderFilter = kept }
        setRow(Self.folderKey(id), expanded: false)
        sidebarOrder.removeAll { $0 == Self.folderKey(id) }
    }

    /// 刪除資料夾（R153.5）：子資料夾一起刪，所有層的會議留著、移回「不在資料夾」，條件一起刪
    func deleteFolder(_ id: Int64) {
        var removed: [Int64] = [id]
        perform { removed = try db.deleteFolder(id) }
        let keys = Set(removed.map(Self.folderKey))
        if let folderFilter, removed.contains(folderFilter) { self.folderFilter = nil }
        for key in keys { setRow(key, expanded: false) }
        sidebarOrder.removeAll { keys.contains($0) }
    }

    // MARK: 子資料夾（R153、design §128）

    /// 「新增子資料夾…」：一般的資料夾、不是第三層（共用資料夾沒有）
    func canAddSubfolder(_ id: Int64) -> Bool { folderTree.canCreate(under: id) }

    /// 「共用…」：第一層、裡面沒有子資料夾（R153.7）
    func canShareFolder(_ id: Int64) -> Bool { folderTree.canShare(id) }

    /// 不能共用的說明（滑過「共用…」看）
    nonisolated static var cannotShareSubfolderText: String { String(localized: "子資料夾、有子資料夾的資料夾不能共用") }

    /// 移動資料夾（R153.4）：parent 是 nil 時回到第一層。不行的（介面不列或停用）說明原因、不做
    func moveFolder(_ id: Int64, parent: Int64?) {
        if let problem = folderTree.moveProblem(id, to: parent) {
            errorMessage = AppDatabase.FolderError(problem).localizedDescription
            return
        }
        guard folderTree.parent(id) != parent else { return }
        guard perform(.all, { try db.moveFolder(id, parent: parent) }) else { return }
        if let parent { setRow(Self.folderKey(parent), expanded: true) }
        noticeMessage = parent == nil ? String(localized: "已把「\(folderName(id))」移到第一層")
                                      : String(localized: "已把「\(folderName(id))」移到「\(folderPathText(parent))」")
    }

    /// 「移到…」的位置（R153.4、design §128.3）：「第一層」和照路徑順序的資料夾（縮排）；放不進去的（放完超過三層、那一層有同名的）
    /// 停用、說明原因，自己、自己的子孫、共用資料夾、第三層不列；現在的位置打勾停用（規則在 FolderTree.moveTargets）
    func folderMoveTargets(_ id: Int64) -> [FolderTree.MoveTarget] { folderTree.moveTargets(id) }
}
