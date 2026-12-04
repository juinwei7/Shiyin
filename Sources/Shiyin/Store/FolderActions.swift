import AppKit
import Foundation
import GRDB
import os

/// 資料夾的操作（R9.2；AppModel 照功能分檔，2026-12-01。條件、自動加入在 OrganizeActions.swift）
extension AppModel {
    // MARK: 資料夾（R9.2）

    /// 現有的資料夾（資料夾表裡的每一個，R104 的空資料夾也在）和各自的場數（不含垃圾桶），依名稱排序
    var folders: [(id: Int64, name: String, count: Int)] {
        let counts = Dictionary(grouping: meetings.compactMap(\.meeting.folderId), by: { $0 }).mapValues(\.count)
        return folderList.compactMap { f in f.id.map { (id: $0, name: f.name, count: counts[$0] ?? 0) } }
            .sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    /// 資料夾的名字（R118：只用來顯示）；nil、找不到是空字串
    func folderName(_ id: Int64?) -> String {
        guard let id else { return "" }
        return folderList.first { $0.id == id }?.name ?? ""
    }

    /// 新會議要放進的資料夾：正在看某個資料夾時就放那裡
    var currentFolder: Int64? { importFolderOverride ?? (showTrash ? nil : folderFilter) }

    func moveToFolder(_ id: Int64, folderId: Int64?) { moveToFolder([id], folderId: folderId) }

    /// 建一個空的資料夾（R104，「資料夾」標題的「+」、⇧⌘N）；回傳新資料夾的 id
    @discardableResult
    func createFolder(_ name: String) -> Int64? {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, !folders.contains(where: { $0.name == name }) else { return nil }
        var id: Int64?
        guard perform(.all, { id = try db.createFolder(name) }) else { return nil }
        noticeMessage = String(localized: "已建立資料夾「\(name)」")
        return id
    }

    /// 「新資料夾…」建好後把會議移進去（R102）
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
        let name = folderName(folderId)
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
        let folders = Set((showTrash ? trash : meetings).filter { ids.contains($0.id) }.map(\.meeting.folderId))
        return folders.count == 1 ? .same(folders.first!) : .mixed
    }

    /// 重新命名（R118：只改資料夾那一筆）；改成已經有的名字時合併進那一個（design §92.2）。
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

    /// 刪除資料夾：會議留著，移回「不在資料夾」，條件一起刪
    func deleteFolder(_ id: Int64) {
        perform { try db.deleteFolder(id) }
        if folderFilter == id { folderFilter = nil }
        setRow(Self.folderKey(id), expanded: false)
        sidebarOrder.removeAll { $0 == Self.folderKey(id) }
    }
}
