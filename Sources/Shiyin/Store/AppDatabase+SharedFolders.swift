import Foundation
import GRDB

/// 共用資料夾的本機資料（R151、design §126.2）：`folders.shared`（0 一般、1 我建立的、2 我加入的）、`shared_others`（同事放的場數）。
/// 共用資料夾的 id 就是資料夾的雲端 id（`folders.cloud_id`）。我加入的（2）不進自己的資料夾清單（`cloudFolders`），由 GET shared 決定
extension AppDatabase {
    /// GET shared 的一筆，套用到本機要的部分
    struct SharedFolderState: Equatable {
        var cloudId: String
        var name: String
        var isOwner: Bool
        var others: Int
        /// 名稱被這台別的資料夾用掉時改用的（「專案（王小明）」）
        var fallbackName: String
    }

    /// 套用的結果
    struct SharedFolderChanges: Equatable {
        /// 不再共用的（被移除、停止共用、別台停止的）：原本的名稱；通知一次
        var stopped: [String] = []
        /// 這一輪新加入的（這台第一次看到）
        var joined: [String] = []
        /// 有改到資料夾（畫面要重讀）
        var changed = false
    }

    /// 套用 GET shared（design §126.2），同一個交易：
    /// - 本機沒有的：建一個資料夾（雲端 id 是那個 uuid、shared 照 role、名稱用伺服器的；被別的資料夾用掉時用 fallbackName）
    /// - 已經有的：shared 照 role（管理者改建立的人時 1、2 互換）、同事放的場數、名稱照伺服器的
    ///   （改名都先送到伺服器、成功才改這台，伺服器的名稱就是最新的）
    /// - 本機是共用的、伺服器上沒有了：變回一般的資料夾（裡面自己的會議留著）
    /// - 本機一般的資料夾變成共用的（又被加回來、別台共用了）：裡面已經同步過的會議在這個帳號標成要上傳，
    ///   帶 sharedFolder 再推一次（伺服器上那幾場是移出共用時清掉的；內容一樣，伺服器不用再收檔）
    /// 名稱直接改那一列，不跟同名的合併（共用資料夾不能被合併掉）
    func applySharedFolders(_ remote: [SharedFolderState], account: String? = nil) throws -> SharedFolderChanges {
        try pool.write { db in
            var changes = SharedFolderChanges()
            for folder in remote {
                let role = folder.isOwner ? 1 : 2
                if let row = try Row.fetchOne(db, sql: "SELECT id, name, shared, shared_others, parent_id FROM folders WHERE cloud_id = ?",
                                              arguments: [folder.cloudId]) {
                    let id: Int64 = row["id"]
                    if (row["shared"] as Int) != role || (row["shared_others"] as Int) != folder.others {
                        try db.execute(sql: "UPDATE folders SET shared = ?, shared_others = ? WHERE id = ?", arguments: [role, folder.others, id])
                        changes.changed = true
                    }
                    if (row["shared"] as Int) == 0, let account { try Self.markFolderMeetingsForPush(db, folderId: id, account: account) }
                    // 共用資料夾只能在第一層（R153.7）：這台剛好是子資料夾時（同步還沒跟上）移到第一層，名字照第一層的檢查
                    let wanted = try Self.sharedFolderName(db, folder, excluding: id)
                    if wanted != (row["name"] as String) || (row["parent_id"] as Int64?) != nil {
                        try db.execute(sql: "UPDATE folders SET name = ?, parent_id = NULL WHERE id = ?", arguments: [wanted, id])
                        changes.changed = true
                    }
                    // 共用資料夾裡不分層（R153.7）：這台在裡面建了子資料夾（別台共用出去時還沒同步過來）的，子資料夾連同裡面的移到第一層，
                    // 名字在第一層撞到的加數字；裡面的會議是自己的、不跟著共用
                    for child in try Row.fetchAll(db, sql: "SELECT id, name FROM folders WHERE parent_id = ? ORDER BY id", arguments: [id]) {
                        let name: String = child["name"]
                        var free = name, n = 2
                        while try Bool.fetchOne(db, sql: "SELECT EXISTS (SELECT 1 FROM folders WHERE parent_id IS NULL AND name = ?)", arguments: [free]) == true {
                            free = "\(name) \(n)"
                            n += 1
                        }
                        try db.execute(sql: "UPDATE folders SET name = ?, parent_id = NULL WHERE id = ?", arguments: [free, child["id"] as Int64])
                        changes.changed = true
                    }
                } else {
                    let name = try Self.sharedFolderName(db, folder, excluding: nil)
                    try db.execute(sql: "INSERT INTO folders (name, created_at, cloud_id, shared, shared_others) VALUES (?, ?, ?, ?, ?)",
                                   arguments: [name, Clock.now(), folder.cloudId, role, folder.others])
                    changes.changed = true
                    if !folder.isOwner { changes.joined.append(name) }
                }
            }
            let ids = Set(remote.map(\.cloudId))
            for row in try Row.fetchAll(db, sql: "SELECT id, name, cloud_id FROM folders WHERE shared <> 0") where !ids.contains(row["cloud_id"] as String? ?? "") {
                try db.execute(sql: "UPDATE folders SET shared = 0, shared_others = 0 WHERE id = ?", arguments: [row["id"] as Int64])
                changes.stopped.append(row["name"])
                changes.changed = true
            }
            return changes
        }
    }

    /// 我加入的資料夾在這台的名稱：伺服器的名稱，被第一層別的資料夾用掉時用 fallbackName，再不行加數字
    /// （共用資料夾一律在第一層，名字只要第一層裡不重複，design §128）
    nonisolated private static func sharedFolderName(_ db: Database, _ folder: SharedFolderState, excluding id: Int64?) throws -> String {
        func taken(_ name: String) throws -> Bool {
            try Bool.fetchOne(db, sql: "SELECT EXISTS (SELECT 1 FROM folders WHERE parent_id IS NULL AND name = ? AND id IS NOT ?)",
                              arguments: [name, id]) ?? false
        }
        if try !taken(folder.name) { return folder.name }
        if try !taken(folder.fallbackName) { return folder.fallbackName }
        var n = 2
        while try taken("\(folder.fallbackName) \(n)") { n += 1 }
        return "\(folder.fallbackName) \(n)"
    }

    /// 雲端紀錄拉到自己的資料夾、要建一個（design §117.3、§126.2、§128.4）：見 ownFolderId
    func createOwnFolder(_ name: String, parent: Int64? = nil) throws -> Int64 {
        try pool.write { db in try Self.ownFolderId(db, name, parent: parent) }
    }

    /// 自己的資料夾（雲端紀錄拉到的、封包匯入的，design §126.2、§128.4）：建在 parent 底下（nil 是第一層），同一層同名的一般資料夾就用那個。
    /// 同名的是共用資料夾（只會在第一層）時不併進去，不然自己的會議沒經過確認就變成同事看得到：
    /// 我加入的那個先換一個名字（下一輪 GET shared 照 fallbackName 改）再建自己的；我共用出去的那個名字不動，自己的改用「名字 2」
    nonisolated static func ownFolderId(_ db: Database, _ name: String, parent: Int64?) throws -> Int64 {
        guard let row = try Row.fetchOne(db, sql: "SELECT id, shared FROM folders WHERE COALESCE(parent_id, 0) = ? AND name = ?",
                                         arguments: [parent ?? 0, name]) else {
            return try folderId(db, creating: name, parent: parent)
        }
        let shared: Int = row["shared"]
        guard shared != 0 else { return row["id"] }
        var n = 2
        if shared == 1 {
            // 「名字 2」已經是自己的（上一次匯入建的）就用那個，是共用資料夾才往下數
            while try Bool.fetchOne(db, sql: "SELECT EXISTS (SELECT 1 FROM folders WHERE parent_id IS NULL AND name = ? AND shared <> 0)",
                                    arguments: ["\(name) \(n)"]) == true {
                n += 1
            }
            return try folderId(db, creating: "\(name) \(n)", parent: parent)
        }
        while try Bool.fetchOne(db, sql: "SELECT EXISTS (SELECT 1 FROM folders WHERE parent_id IS NULL AND name = ?)", arguments: ["\(name) \(n)"]) == true {
            n += 1
        }
        try db.execute(sql: "UPDATE folders SET name = ? WHERE id = ?", arguments: ["\(name) \(n)", row["id"] as Int64])
        return try folderId(db, creating: name, parent: parent)
    }

    /// 資料夾變成共用（我建立的）：設 shared = 1（還沒有雲端 id 的先給一個），裡面已經同步過的會議在這個帳號標成要上傳，
    /// 重新推一次帶 sharedFolder（design §126.2）。回傳雲端 id
    @discardableResult
    func markFolderShared(_ id: Int64, account: String?) throws -> String {
        try pool.write { db in
            var current = try String.fetchOne(db, sql: "SELECT cloud_id FROM folders WHERE id = ?", arguments: [id])
            if current == nil {
                current = UUID().uuidString.lowercased()
                try db.execute(sql: "UPDATE folders SET cloud_id = ? WHERE id = ?", arguments: [current, id])
            }
            try db.execute(sql: "UPDATE folders SET shared = 1 WHERE id = ?", arguments: [id])
            if let account { try Self.markFolderMeetingsForPush(db, folderId: id, account: account) }
            return current!
        }
    }

    /// 資料夾裡已經同步過的會議在這個帳號標成要上傳（帶 sharedFolder 重推）；內容版本不換
    nonisolated private static func markFolderMeetingsForPush(_ db: Database, folderId: Int64, account: String) throws {
        try db.execute(sql: """
            UPDATE cloud_links SET dirty = 1 WHERE account = ? AND excluded = 0 AND dirty = 0
              AND meeting_id IN (SELECT id FROM meetings WHERE folder_id = ?)
            """, arguments: [account, folderId])
    }

    /// 換一個新的雲端 id：共用時伺服器說這個 id 是別人的共用資料夾（以前加入的，離開、被移除之後留在這台的同名資料夾沿用了那個 id，
    /// design §126.2）。回傳新的 id
    func renewFolderCloudId(_ id: Int64) throws -> String {
        let cloudId = UUID().uuidString.lowercased()
        try pool.write { db in try db.execute(sql: "UPDATE folders SET cloud_id = ? WHERE id = ?", arguments: [cloudId, id]) }
        return cloudId
    }

    /// 這台還沒有雲端 id 的資料夾先給一個（共用要用它當共用資料夾的 id）
    func ensureFolderCloudId(_ id: Int64) throws -> String {
        try pool.write { db in
            if let current = try String.fetchOne(db, sql: "SELECT cloud_id FROM folders WHERE id = ?", arguments: [id]) { return current }
            let cloudId = UUID().uuidString.lowercased()
            try db.execute(sql: "UPDATE folders SET cloud_id = ? WHERE id = ?", arguments: [cloudId, id])
            return cloudId
        }
    }

    /// 停止共用、離開、被移除：變回一般的資料夾（裡面自己的會議留著）
    func markFolderNotShared(_ id: Int64) throws {
        try pool.write { db in try db.execute(sql: "UPDATE folders SET shared = 0, shared_others = 0 WHERE id = ?", arguments: [id]) }
    }

    /// 這場會議上傳時要帶的 sharedFolder：所在的資料夾是共用的才有（design §126.1）
    func sharedFolderCloudId(_ folderId: Int64?) throws -> String? {
        guard let folderId else { return nil }
        return try pool.read { db in
            try String.fetchOne(db, sql: "SELECT cloud_id FROM folders WHERE id = ? AND shared <> 0", arguments: [folderId])
        }
    }

    /// 本機的資料夾名稱改了（我建立的共用資料夾送 PATCH 成功之後）：直接改那一列，不合併
    func setFolderName(_ id: Int64, _ name: String) throws {
        try pool.write { db in try db.execute(sql: "UPDATE folders SET name = ? WHERE id = ?", arguments: [name, id]) }
    }
}
