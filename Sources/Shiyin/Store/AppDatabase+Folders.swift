import Foundation
import GRDB

/// 資料夾（R9.2、R104、R118、R153；design §92、§128）：名字只在同一層裡不重複，最多三層。
/// 層次的規則在 FolderTree（純邏輯），這裡在同一個交易裡讀整份資料夾再檢查（資料夾不多）
extension AppDatabase {
    /// 第一層是 1，最多 3（design §128.2）
    static let maxFolderDepth = FolderTree.maxDepth

    /// 資料夾的操作不行的原因（介面不給這些選項；資料庫這一層也擋）
    enum FolderError: LocalizedError, Equatable {
        case notFound
        /// 上層已經是第三層、放完超過三層
        case tooDeep
        /// 上層是共用資料夾、自己是共用資料夾（共用資料夾只能在第一層、裡面不分層，R153.7）
        case shared
        /// 放進自己或自己的子資料夾
        case intoItself
        /// 新的那一層已經有同名的（移動不合併）
        case nameTaken(String)
        /// 改名撞到同一層的資料夾，兩個裡面任一個有子資料夾（R153.2）
        case cannotMerge(String)

        init(_ problem: FolderTree.MoveProblem) {
            switch problem {
            case .intoItself: self = .intoItself
            case .tooDeep: self = .tooDeep
            case .nameTaken(let name): self = .nameTaken(name)
            case .shared: self = .shared
            case .notFound: self = .notFound
            }
        }

        var errorDescription: String? {
            switch self {
            case .notFound: return String(localized: "找不到這個資料夾")
            case .tooDeep: return String(localized: "資料夾最多三層")
            case .shared: return String(localized: "共用資料夾只能在第一層，裡面不能有子資料夾")
            case .intoItself: return String(localized: "不能放進自己或自己的子資料夾")
            case .nameTaken(let name): return String(localized: "那裡已經有「\(name)」")
            case .cannotMerge(let name): return String(localized: "已經有「\(name)」。有子資料夾的資料夾不能合併，換一個名字。")
            }
        }
    }

    /// 整份資料夾的層次（在交易裡讀）
    nonisolated static func folderTree(_ db: Database) throws -> FolderTree {
        FolderTree(try Folder.fetchAll(db))
    }

    func folderTree() throws -> FolderTree {
        try pool.read { db in try Self.folderTree(db) }
    }

    /// 建一個資料夾（R104、R153.1）：同一層已經有這個名字就回傳那一個的 id。
    /// parent 是第三層、共用資料夾時不能建（丟 FolderError）
    @discardableResult
    func createFolder(_ name: String, parent: Int64? = nil) throws -> Int64 {
        try pool.write { db in try Self.folderId(db, creating: name, parent: parent) }
    }

    nonisolated static func folderId(_ db: Database, creating name: String, parent: Int64? = nil) throws -> Int64 {
        if let id = try Int64.fetchOne(db, sql: "SELECT id FROM folders WHERE COALESCE(parent_id, 0) = ? AND name = ?", arguments: [parent ?? 0, name]) {
            return id
        }
        if let parent {
            let tree = try folderTree(db)
            guard let folder = tree.folder(parent) else { throw FolderError.notFound }
            guard folder.shared == 0 else { throw FolderError.shared }
            guard tree.depth(parent) < maxFolderDepth else { throw FolderError.tooDeep }
        }
        try db.execute(sql: "INSERT INTO folders (name, created_at, parent_id) VALUES (?, ?, ?)", arguments: [name, Clock.now(), parent])
        return db.lastInsertedRowID
    }

    /// 照路徑一層一層找、沒有就建（封包匯入，R153.8、design §128.4）：每一層照「同一層同名就用那個」，同名的是共用資料夾時不放進去
    /// （ownFolderId：封包不能不經確認就把會議放進共用資料夾）；超過三層的放在第三層。空的路徑是 nil
    func folderId(creatingPath path: [String]) throws -> Int64? {
        let names = path.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty }
        guard !names.isEmpty else { return nil }
        return try pool.write { db in
            var parent: Int64?
            for name in names.prefix(Self.maxFolderDepth) {
                parent = try Self.ownFolderId(db, name, parent: parent)
            }
            return parent
        }
    }

    /// 資料夾的名字（MCP、背景工作用；畫面用 AppModel.folderName）；nil、找不到時 nil
    func folderName(_ id: Int64?) throws -> String? {
        guard let id else { return nil }
        return try pool.read { db in try String.fetchOne(db, sql: "SELECT name FROM folders WHERE id = ?", arguments: [id]) }
    }

    /// 名稱陣列：第一層到這一層（design §128.2）；nil、找不到是空的
    func folderPath(_ id: Int64?) throws -> [String] {
        guard id != nil else { return [] }
        return try folderTree().path(id)
    }

    /// 所有子孫（不含自己）
    func folderDescendants(_ id: Int64) throws -> [Int64] { try folderTree().descendants(id) }

    /// 第一層是 1
    func folderDepth(_ id: Int64) throws -> Int { try folderTree().depth(id) }

    /// 子樹的高度（自己算 1）
    func folderHeight(_ id: Int64) throws -> Int { try folderTree().height(id) }

    /// 所有資料夾（會議都移走了也還在，R104）
    func folders() throws -> [Folder] {
        try pool.read { db in try Folder.order(Column("id")).fetchAll(db) }
    }

    /// 移動資料夾（R153.4、design §128.2）：parent 是 nil 時回到第一層。不改名、不改會議。
    /// 放進自己或子孫、放完超過三層、新的那一層已經有同名的、共用資料夾，丟 FolderError
    func moveFolder(_ id: Int64, parent: Int64?) throws {
        try pool.write { db in
            let tree = try Self.folderTree(db)
            if let problem = tree.moveProblem(id, to: parent) { throw FolderError(problem) }
            guard tree.parent(id) != parent else { return }
            try db.execute(sql: "UPDATE folders SET parent_id = ? WHERE id = ?", arguments: [parent, id])
        }
    }

    /// 重新命名（design §92.2、§128.2）：跟同一層的資料夾同名時合併進那一個（會議移過去；那一個沒有條件就帶過去，有就用它的），
    /// 回傳最後留下的資料夾 id。兩個裡面任一個有子資料夾時不合併，丟 FolderError.cannotMerge；
    /// 同名的是共用資料夾時不合併（自己的會議會變成同事看得到；介面先擋了，這裡擋雲端紀錄拉到的別台改名，design §126.2），丟 FolderError.nameTaken
    @discardableResult
    func renameFolder(_ id: Int64, to name: String) throws -> Int64 {
        guard !name.isEmpty else { return id }
        return try pool.write { db in
            let parent = try Int64.fetchOne(db, sql: "SELECT parent_id FROM folders WHERE id = ?", arguments: [id])
            guard let target = try Int64.fetchOne(db, sql: "SELECT id FROM folders WHERE COALESCE(parent_id, 0) = ? AND name = ? AND id <> ?",
                                                  arguments: [parent ?? 0, name, id]) else {
                try db.execute(sql: "UPDATE folders SET name = ? WHERE id = ?", arguments: [name, id])
                return id
            }
            if try Int.fetchOne(db, sql: "SELECT shared FROM folders WHERE id = ?", arguments: [target]) != 0 {
                throw FolderError.nameTaken(name)
            }
            if try Bool.fetchOne(db, sql: "SELECT EXISTS (SELECT 1 FROM folders WHERE parent_id IN (?, ?))", arguments: [id, target]) == true {
                throw FolderError.cannotMerge(name)
            }
            try db.execute(sql: "UPDATE meetings SET folder_id = ?, updated_at = ? WHERE folder_id = ?", arguments: [target, Clock.now(), id])
            let targetHasRule = try Bool.fetchOne(db, sql: "SELECT 1 FROM folder_rules WHERE folder_id = ?", arguments: [target]) ?? false
            if !targetHasRule {
                try db.execute(sql: "UPDATE folder_rules SET folder_id = ? WHERE folder_id = ?", arguments: [target, id])
            }
            // 條件還掛在這個資料夾上的話跟著刪（ON DELETE CASCADE）
            try db.execute(sql: "DELETE FROM folders WHERE id = ?", arguments: [id])
            return target
        }
    }

    /// 刪除資料夾（R153.5）：子孫跟著刪，所有層的會議留著、移回「不在資料夾」（垃圾桶裡的也是），條件一起刪。
    /// 回傳刪掉的資料夾 id（自己在最前面，再來是子孫）
    @discardableResult
    func deleteFolder(_ id: Int64) throws -> [Int64] {
        try pool.write { db in
            let ids = [id] + (try Self.folderTree(db).descendants(id))
            for folder in ids {
                try db.execute(sql: "UPDATE meetings SET folder_id = NULL, updated_at = ? WHERE folder_id = ?", arguments: [Clock.now(), folder])
            }
            // 子孫照 parent_id 的 ON DELETE CASCADE 也會刪，這裡直接全部刪（不靠外鍵有沒有開）
            for folder in ids.reversed() {
                try db.execute(sql: "DELETE FROM folders WHERE id = ?", arguments: [folder])
            }
            return ids
        }
    }
}
