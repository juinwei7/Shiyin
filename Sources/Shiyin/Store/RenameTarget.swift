import Foundation

/// 重新命名的彈窗要改的東西（R102、design §76）
enum RenameTarget: Identifiable, Equatable {
    case meeting(Int64)
    case folder(Int64)
    /// 新資料夾：建立後把這幾場會議移進去
    case newFolder([Int64])
    /// 新增子資料夾（R153.1）：放在這個資料夾裡
    case newSubfolder(Int64)
    case person(Int64)
    case bookmark(Int64)
    /// 詞彙表的群組（design §100.3）；新群組建立後把這幾個詞加進去（空的就是只建群組）
    case glossaryGroup(Int64)
    case newGlossaryGroup([Int64])

    var id: String { "\(self)" }
}

extension AppModel {
    /// 彈窗打開時輸入框裡的字
    func currentName(for target: RenameTarget) -> String {
        switch target {
        case .meeting(let id):
            guard let meeting = (meetings + trash).first(where: { $0.id == id })?.meeting ?? (try? db.meeting(id)) else { return "" }
            return meeting.title.isEmpty ? meeting.displayTitle : meeting.title
        case .folder(let id): return folderName(id)
        case .newFolder, .newSubfolder: return ""
        case .person(let id):
            // 人物總覽只在打開過人物列表後才有；沒有時從資料庫讀
            return peopleOverview.first { $0.id == id }?.name ?? ((try? db.peopleSummaries()) ?? people).first { $0.id == id }?.name ?? ""
        case .bookmark(let id): return detail?.bookmarks.first { $0.id == id }?.label ?? ""
        case .glossaryGroup(let id): return glossaryGroupName(id) ?? ""
        case .newGlossaryGroup: return ""
        }
    }

    /// 改成這個名字會跟別的東西合併時，那個東西的名字（資料夾同名、人物同名大小寫不分）
    func renameConflict(for target: RenameTarget, name: String) -> String? {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return nil }
        switch target {
        // 名字只要同一層裡不重複（R153.2）
        case .folder(let id):
            guard folderTree.folder(id) != nil else { return nil }
            return folderTree.sibling(named: name, parent: folderTree.parent(id), excluding: id) != nil ? name : nil
        case .newFolder:
            return folderTree.sibling(named: name, parent: nil) != nil ? name : nil
        case .newSubfolder(let parent):
            return folderTree.sibling(named: name, parent: parent) != nil ? name : nil
        case .glossaryGroup(let id):
            return glossaryGroups.first { $0.id != id && $0.name.caseInsensitiveCompare(name) == .orderedSame }?.name
        case .newGlossaryGroup:
            return glossaryGroups.first { $0.name.caseInsensitiveCompare(name) == .orderedSame }?.name
        case .person(let id):
            let all = peopleOverview.isEmpty ? ((try? db.peopleSummaries()) ?? people).map { ($0.id, $0.name) } : peopleOverview.map { ($0.id, $0.name) }
            return all.first { $0.0 != id && $0.1.caseInsensitiveCompare(name) == .orderedSame }?.1
        default:
            return nil
        }
    }

    /// 不能用這個名字的原因（共用資料夾不能跟別的資料夾合併，design §126.2；有子資料夾的不能合併，R153.2）；可以的是 nil
    func renameBlocked(for target: RenameTarget, name: String) -> String? {
        guard case .folder(let id) = target, let other = renameConflict(for: target, name: name),
              let otherId = folderTree.sibling(named: other, parent: folderTree.parent(id), excluding: id) else { return nil }
        if folderSharing(id) != 0 || folderSharing(otherId) != 0 {
            return String(localized: "已經有「\(other)」。共用資料夾不能跟別的資料夾合併，換一個名字。")
        }
        if folderTree.hasChildren(id) || folderTree.hasChildren(otherId) {
            return AppDatabase.FolderError.cannotMerge(other).localizedDescription
        }
        return nil
    }

    /// 彈窗按「儲存」（或「建立並移入」）
    func commitRename(_ target: RenameTarget, to name: String) {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return }
        switch target {
        case .meeting(let id):
            guard let meeting = try? db.meeting(id), name != currentName(for: target) else { return }
            let saved = perform(.all) { try db.updateInfo(id, title: name, date: meeting.meetingDate, participants: meeting.participants) }
            // 舊的標題用存的 title：還沒有標題時顯示的是檔名，第一次取名不建議（R163.3）
            if saved, !meeting.title.isEmpty { offerTermFix(meetingId: id, old: meeting.title, new: name) }   // R163
        case .folder(let id): renameFolder(id, to: name)
        case .newFolder(let ids):
            // 「+」建的是空的資料夾（R104），從會議的選單建的會把會議移進去
            if ids.isEmpty { createFolder(name) } else { moveToNewFolder(ids, name: name) }
        case .newSubfolder(let parent): createFolder(name, parent: parent)
        case .person(let id):
            renamePerson(id, to: name)
            // 改成已經有的名字時合併過去，選那個人
            if sidebarMode == .people {
                selectedPerson = peopleOverview.first { $0.name.caseInsensitiveCompare(name) == .orderedSame }?.id
            }
        case .bookmark(let id): renameBookmark(id, label: name)
        case .glossaryGroup(let id): renameGlossaryGroup(id, to: name)
        case .newGlossaryGroup(let ids):
            // 從群組那一列建的空群組：建好就看那一組
            if let id = createGlossaryGroup(name, terms: ids), ids.isEmpty { glossaryFilter = .group(id) }
        }
    }
}
