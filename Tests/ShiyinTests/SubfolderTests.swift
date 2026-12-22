import Foundation
import GRDB
import XCTest
@testable import Shiyin

/// 子資料夾（R153、design §128.5）：migration v29、三層、移動、刪除連子孫、改名合併的限制、共用資料夾的限制、看資料夾含子孫、
/// 依資料夾分組的路徑、自動加入照路徑排序、資料夾清單的 parent、封包的 folderPath、MCP 的路徑
final class SubfolderTests: ShiyinTestCase {
    /// 產品 / 客戶 / 2026-12 三層，另一個客戶底下也有 2026-12
    private func makeTree(_ db: AppDatabase) throws -> (product: Int64, client: Int64, month: Int64, other: Int64, otherMonth: Int64) {
        let product = try db.createFolder("產品")
        let client = try db.createFolder("客戶 A", parent: product)
        let month = try db.createFolder("2026-12", parent: client)
        let other = try db.createFolder("客戶 B", parent: product)
        let otherMonth = try db.createFolder("2026-12", parent: other)
        return (product, client, month, other, otherMonth)
    }

    // MARK: migration v29

    /// 打開只跑到 v28 的資料庫（跑 v29）：升級前的備份檔名只到秒，兩個遷移的測試在同一秒會撞名，先清掉測試暫存資料夾裡的備份
    private func openMigrated(_ path: String) throws -> AppDatabase {
        try? FileManager.default.removeItem(at: Paths.backupsDir)
        return try AppDatabase(path: path)
    }

    /// 遷移：舊資料的 id 不變、會議和條件照舊、遷移後新建的 id 比原本的大、不同層可以同名、同一層不行
    func testMigrationKeepsIdsAndAllowsSameNameInDifferentLevels() throws {
        let folder = Self.home.appendingPathComponent("db-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let path = folder.appendingPathComponent("shiyin.sqlite").path
        let queue = try DatabaseQueue(path: path)
        try AppDatabase.makeMigrator(sidebarKeys: false).migrate(queue, upTo: "v28")
        try queue.write { db in
            for (name, cloud, shared) in [("週會", "c1", 0), ("客戶", nil, 0), ("共用的", "c3", 1), ("要刪的", nil, 0)] as [(String, String?, Int)] {
                try db.execute(sql: "INSERT INTO folders (name, created_at, cloud_id, shared) VALUES (?, '2026-12-01T00:00:00Z', ?, ?)",
                               arguments: [name, cloud, shared])
            }
            // 刪掉中間的一個：id 有空號（照搬，不重新編號）
            try db.execute(sql: "DELETE FROM folders WHERE name = '客戶'")
            try db.execute(sql: """
                INSERT INTO meetings (title, meeting_date, source_filename, audio_file, template_id, source, created_at, updated_at, folder_id)
                VALUES ('第一場', '2026-12-01', 'a', '', 'general', 'import', '2026-12-01T00:00:00Z', '2026-12-01T00:00:00Z', 4)
                """)
            try db.execute(sql: "INSERT INTO folder_rules (folder_id, keywords, created_at) VALUES (1, '[\"週會\"]', '2026-12-01T00:00:00Z')")
        }
        try queue.close()

        let db = try openMigrated(path)
        let folders = try db.folders()
        XCTAssertEqual(folders.map(\.id), [1, 3, 4])
        XCTAssertEqual(folders.map(\.name), ["週會", "共用的", "要刪的"])
        XCTAssertEqual(folders.map(\.cloudId), ["c1", "c3", nil])
        XCTAssertEqual(folders.map(\.shared), [0, 1, 0])
        XCTAssertEqual(folders.map(\.parentId), [nil, nil, nil])
        let meeting = try XCTUnwrap(db.meetingsIncludingTrash().first)
        XCTAssertEqual(meeting.folderId, 4)
        XCTAssertEqual(try db.folderRules().map(\.folderId), [1])
        // 參照還是指 folders（不是改名前的舊表）：刪資料夾時會議移出、條件跟著刪
        let schema = try db.pool.read { db in try String.fetchAll(db, sql: "SELECT sql FROM sqlite_master WHERE sql LIKE '%folders_new%' OR sql LIKE '%folders_old%'") }
        XCTAssertEqual(schema, [])
        let sequences = try db.pool.read { db in try String.fetchAll(db, sql: "SELECT name FROM sqlite_sequence WHERE name LIKE 'folders%'") }
        XCTAssertEqual(sequences, ["folders"])
        try db.deleteFolder(1)
        XCTAssertEqual(try db.folderRules(), [])

        // 遷移後新建的 id 比原本的都大
        let created = try db.createFolder("新的")
        XCTAssertGreaterThan(created, 4)
        // 不同層可以同名；同一層不行（唯一索引）
        let sub = try db.createFolder("週會", parent: 4)
        XCTAssertNotEqual(sub, created)
        XCTAssertEqual(try db.createFolder("週會", parent: 4), sub)   // 同一層同名：用那個
        XCTAssertThrowsError(try db.pool.write { db in
            try db.execute(sql: "INSERT INTO folders (name, created_at, parent_id) VALUES ('週會', '2026-12-05T00:00:00Z', 4)")
        })
        XCTAssertThrowsError(try db.pool.write { db in
            try db.execute(sql: "INSERT INTO folders (name, created_at) VALUES ('新的', '2026-12-05T00:00:00Z')")
        })
    }

    /// 遷移：刪掉的最大號不會再被用（側欄的展開、順序用 folderid:<id> 記，重用會套到新的資料夾上）
    func testMigrationKeepsDeletedHighestIdsUnused() throws {
        let folder = Self.home.appendingPathComponent("db-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let path = folder.appendingPathComponent("shiyin.sqlite").path
        let queue = try DatabaseQueue(path: path)
        try AppDatabase.makeMigrator(sidebarKeys: false).migrate(queue, upTo: "v28")
        try queue.write { db in
            for name in ["一", "二", "三", "四", "五"] {
                try db.execute(sql: "INSERT INTO folders (name, created_at) VALUES (?, '2026-12-01T00:00:00Z')", arguments: [name])
            }
            try db.execute(sql: "DELETE FROM folders WHERE id IN (4, 5)")
        }
        try queue.close()

        let db = try openMigrated(path)
        XCTAssertEqual(try db.folders().compactMap(\.id), [1, 2, 3])
        let sequences = try db.pool.read { db in try Row.fetchAll(db, sql: "SELECT name, seq FROM sqlite_sequence WHERE name LIKE 'folders%'") }
        XCTAssertEqual(sequences.map { $0["name"] as String }, ["folders"])
        XCTAssertEqual(sequences.first?["seq"] as Int64?, 5)
        XCTAssertEqual(try db.createFolder("新的"), 6)

        // 一個資料夾都沒有的（seq 也沒有）：照常從 1 開始
        let emptyFolder = Self.home.appendingPathComponent("db-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: emptyFolder, withIntermediateDirectories: true)
        let empty = try AppDatabase(path: emptyFolder.appendingPathComponent("shiyin.sqlite").path)
        XCTAssertEqual(try empty.createFolder("第一個"), 1)
    }

    // MARK: 規則

    /// 三層：第三層底下不能建、移完超過三層不行
    func testDepthLimit() throws {
        let db = try makeDatabase()
        let t = try makeTree(db)
        XCTAssertEqual(try db.folderDepth(t.month), 3)
        XCTAssertEqual(try db.folderHeight(t.product), 3)
        XCTAssertEqual(try db.folderPath(t.month), ["產品", "客戶 A", "2026-12"])
        XCTAssertThrowsError(try db.createFolder("太深", parent: t.month)) { XCTAssertEqual($0 as? AppDatabase.FolderError, .tooDeep) }
        // 有兩層的「客戶 A」放進「客戶 B」底下會變成四層
        XCTAssertThrowsError(try db.moveFolder(t.client, parent: t.other)) { XCTAssertEqual($0 as? AppDatabase.FolderError, .tooDeep) }
        // 一層的資料夾放到第二層底下可以
        let loose = try db.createFolder("零散")
        try db.moveFolder(loose, parent: t.client)
        XCTAssertEqual(try db.folderPath(loose), ["產品", "客戶 A", "零散"])
        let tree = try db.folderTree()
        XCTAssertFalse(tree.canCreate(under: t.month))
        XCTAssertTrue(tree.canCreate(under: t.client))
    }

    /// 放進自己或自己的子孫不行；同一層有同名的不行（移動不合併）；回到第一層
    func testMoveRules() throws {
        let db = try makeDatabase()
        let t = try makeTree(db)
        XCTAssertThrowsError(try db.moveFolder(t.product, parent: t.product)) { XCTAssertEqual($0 as? AppDatabase.FolderError, .intoItself) }
        XCTAssertThrowsError(try db.moveFolder(t.product, parent: t.month)) { XCTAssertEqual($0 as? AppDatabase.FolderError, .intoItself) }
        XCTAssertThrowsError(try db.moveFolder(t.otherMonth, parent: t.client)) {
            XCTAssertEqual($0 as? AppDatabase.FolderError, .nameTaken("2026-12"))
        }
        try db.moveFolder(t.otherMonth, parent: nil)
        XCTAssertEqual(try db.folderPath(t.otherMonth), ["2026-12"])
        // 移動不改名、不改會議
        let meeting = try insertMeeting(db)
        try db.setFolder([meeting], folderId: t.client)
        try db.moveFolder(t.client, parent: nil)
        XCTAssertEqual(try db.meeting(meeting)?.folderId, t.client)
        XCTAssertEqual(try db.folderPath(t.month), ["客戶 A", "2026-12"])
    }

    /// 「移到…」的位置：第一層、照路徑順序；自己和子孫、第三層不列；現在的位置打勾；超過三層、同名的停用
    func testMoveTargets() throws {
        let db = try makeDatabase()
        let t = try makeTree(db)
        let tree = try db.folderTree()
        let targets = tree.moveTargets(t.otherMonth)
        XCTAssertEqual(targets.map(\.parent), [nil, t.product, t.client, t.other])
        XCTAssertEqual(targets.map(\.indent), [0, 0, 1, 1])
        XCTAssertEqual(targets.map(\.current), [false, false, false, true])
        XCTAssertEqual(targets.map(\.problem), [nil, nil, .nameTaken("2026-12"), nil])
        // 兩層的「客戶 A」：放進「客戶 B」會超過三層
        let client = tree.moveTargets(t.client)
        XCTAssertEqual(client.map(\.parent), [nil, t.product, t.other])
        XCTAssertEqual(client.map(\.problem), [nil, nil, .tooDeep])
        XCTAssertEqual(client[1].current, true)
    }

    /// 刪除：子孫一起刪，所有層的會議變不在資料夾（垃圾桶裡的也是），條件跟著刪
    func testDeleteRemovesDescendants() throws {
        let db = try makeDatabase()
        let t = try makeTree(db)
        let unrelated = try db.createFolder("別的")
        var meetings: [Int64] = []
        for folder in [t.product, t.client, t.month, t.otherMonth, unrelated] {
            let id = try insertMeeting(db)
            try db.setFolder([id], folderId: folder)
            meetings.append(id)
        }
        try db.setTrashed(meetings[2], true)
        try db.saveFolderRule(FolderRule(folderId: t.month, keywords: ["月會"]))
        try db.saveFolderRule(FolderRule(folderId: unrelated, keywords: ["別的"]))
        let removed = try db.deleteFolder(t.product)
        XCTAssertEqual(removed.first, t.product)
        XCTAssertEqual(Set(removed), [t.product, t.client, t.month, t.other, t.otherMonth])
        XCTAssertEqual(try db.folders().compactMap(\.id), [unrelated])
        for id in meetings.prefix(4) { XCTAssertNil(try db.meeting(id)?.folderId) }
        XCTAssertEqual(try db.meeting(meetings[4])?.folderId, unrelated)
        XCTAssertEqual(try db.folderRules().map(\.folderId), [unrelated])
    }

    /// 改名撞到同一層的：沒有子資料夾照舊合併；任一個有子資料夾不合併；不同層同名不算撞名
    func testRenameMergeRules() throws {
        let db = try makeDatabase()
        let t = try makeTree(db)
        // 不同層同名：直接改
        XCTAssertEqual(try db.renameFolder(t.otherMonth, to: "客戶 A"), t.otherMonth)
        XCTAssertEqual(try db.folderPath(t.otherMonth), ["產品", "客戶 B", "客戶 A"])
        // 有子資料夾的撞名：不合併
        XCTAssertThrowsError(try db.renameFolder(t.other, to: "客戶 A")) { XCTAssertEqual($0 as? AppDatabase.FolderError, .cannotMerge("客戶 A")) }
        XCTAssertEqual(try db.folderName(t.other), "客戶 B")
        // 對方有子資料夾也不合併
        let empty = try db.createFolder("空的", parent: t.product)
        XCTAssertThrowsError(try db.renameFolder(empty, to: "客戶 A")) { XCTAssertEqual($0 as? AppDatabase.FolderError, .cannotMerge("客戶 A")) }
        // 兩個都沒有子資料夾：合併（會議搬過去）
        let sibling = try db.createFolder("2026-11", parent: t.client)
        let meeting = try insertMeeting(db)
        try db.setFolder([meeting], folderId: sibling)
        XCTAssertEqual(try db.renameFolder(sibling, to: "2026-12"), t.month)
        XCTAssertEqual(try db.meeting(meeting)?.folderId, t.month)
    }

    /// 共用資料夾：只能在第一層、裡面不能有子資料夾、不能移、別的不能移進去；子資料夾、有子資料夾的不能共用
    func testSharedFolderRestrictions() throws {
        let db = try makeDatabase()
        let t = try makeTree(db)
        let shared = try db.createFolder("共用")
        try db.markFolderShared(shared, account: nil)
        let loose = try db.createFolder("零散")
        XCTAssertThrowsError(try db.createFolder("子", parent: shared)) { XCTAssertEqual($0 as? AppDatabase.FolderError, .shared) }
        XCTAssertThrowsError(try db.moveFolder(loose, parent: shared)) { XCTAssertEqual($0 as? AppDatabase.FolderError, .shared) }
        XCTAssertThrowsError(try db.moveFolder(shared, parent: t.product)) { XCTAssertEqual($0 as? AppDatabase.FolderError, .shared) }
        let tree = try db.folderTree()
        XCTAssertFalse(tree.canCreate(under: shared))
        XCTAssertEqual(tree.moveTargets(shared), [])
        XCTAssertFalse(tree.moveTargets(loose).contains { $0.parent == shared })
        XCTAssertTrue(tree.canShare(loose))
        XCTAssertFalse(tree.canShare(t.product))   // 有子資料夾
        XCTAssertFalse(tree.canShare(t.client))    // 子資料夾
        // 我加入的共用資料夾（GET shared）一律在第一層：這台剛好是子資料夾的移到第一層，名字照第一層的檢查
        try db.setFolderCloudId(t.otherMonth, "s1")
        _ = try db.applySharedFolders([AppDatabase.SharedFolderState(cloudId: "s1", name: "產品", isOwner: false, others: 0, fallbackName: "產品（王小明）")])
        let joined = try XCTUnwrap(db.folders().first { $0.cloudId == "s1" })
        XCTAssertNil(joined.parentId)
        XCTAssertEqual(joined.name, "產品（王小明）")
    }

    /// 看資料夾含子孫；依資料夾分組照路徑、組名是完整路徑；自動加入照完整路徑排序
    func testScopeGroupsAndAutoFile() throws {
        let db = try makeDatabase()
        let t = try makeTree(db)
        let top = try db.createFolder("B 部門")
        // 中文、英文誰先看系統語系，排序的比較只用同一種字
        let next = try db.createFolder("產品 2")
        let tree = try db.folderTree()
        XCTAssertEqual(tree.subtree(t.client), [t.client, t.month])
        XCTAssertEqual(tree.subtree(t.product), [t.product, t.client, t.month, t.other, t.otherMonth])
        XCTAssertEqual(tree.groupOrder([nil, t.otherMonth, next, t.month, t.product]), [t.product, t.month, t.otherMonth, next, nil] as [Int64?])
        XCTAssertEqual(tree.pathText(t.month), "產品 / 客戶 A / 2026-12")
        XCTAssertEqual(tree.pathText(t.otherMonth), "產品 / 客戶 B / 2026-12")

        let early = try db.createFolder("A 專案")
        let late = try db.createFolder("Z 月會", parent: early)
        try db.saveFolderRule(FolderRule(folderId: top, keywords: ["週會"]))
        try db.saveFolderRule(FolderRule(folderId: late, keywords: ["週會"]))
        let meeting = try db.insertMeeting(Meeting(title: "產品週會", meetingDate: "2026-12-01", sourceFilename: "x", templateId: "general", source: "import"),
                                           audioExtension: nil).id!
        // 照名稱的話「B 部門」<「Z 月會」；照路徑「A 專案 / Z 月會」<「B 部門」
        XCTAssertEqual(try db.autoFile(meeting), late)
    }

    // MARK: 同步

    /// 資料夾清單的 parent：來回一樣；舊版的清單（沒有 parent）不動層次；"" 回到第一層；清單裡沒有的上層當成第一層
    func testCloudFolderListParent() throws {
        let a = try makeDatabase()
        let t = try makeTree(a)
        let list = try a.cloudFolderList()
        XCTAssertEqual(list.count, 5)
        XCTAssertEqual(list.first { $0.name == "產品" }?.parent, "")
        let cloud = Dictionary(uniqueKeysWithValues: try a.folders().map { ($0.id!, $0.cloudId!) })
        XCTAssertEqual(list.first { $0.id == cloud[t.month] }?.parent, cloud[t.client])
        // JSON 來回：第一層寫 ""
        let json = String(decoding: try JSONEncoder().encode(list), as: UTF8.self)
        XCTAssertTrue(json.contains("\"parent\":\"\""))
        let decoded = try JSONDecoder().decode([RecordFolder].self, from: Data(json.utf8))
        XCTAssertEqual(decoded, list)

        // 另一台：清單的順序是子資料夾在前面也照樣建在對的上層
        let b = try makeDatabase()
        try b.applyCloudFolders(list.reversed(), previous: [])
        let tb = try b.folderTree()
        func path(_ cloudId: String?) throws -> [String] { try b.folderPath(try b.folderId(cloudId: cloudId ?? "")) }
        XCTAssertEqual(try path(cloud[t.month]), ["產品", "客戶 A", "2026-12"])
        XCTAssertEqual(try path(cloud[t.otherMonth]), ["產品", "客戶 B", "2026-12"])
        XCTAssertEqual(tb.byId.count, 5)
        // 另一台的 id 順序不同（上層先建）：推回去的清單照上一次同步的順序，跟拉到的一樣（不會兩台一直互相推）
        XCTAssertEqual(try b.cloudFolderList(synced: list), list)
        // 新的接在後面
        let added = try b.createFolder("新的")
        let withNew = try b.cloudFolderList(synced: list)
        XCTAssertEqual(Array(withNew.prefix(5)), list)
        XCTAssertEqual(withNew.last?.id, try b.folderCloudId(added))
        XCTAssertEqual(withNew.last?.order, 5)
        try b.deleteFolder(added)

        // 舊版的拾音推的（沒有 parent）：層次不動，名稱照改
        var old = list.map { RecordFolder(id: $0.id, name: $0.name, order: $0.order) }
        old[old.firstIndex { $0.id == cloud[t.month] }!].name = "十二月"
        try b.applyCloudFolders(old, previous: Set(list.map(\.id)))
        XCTAssertEqual(try path(cloud[t.month]), ["產品", "客戶 A", "十二月"])
        // 推回去：本機的層次（parent）又寫上去
        XCTAssertEqual(try b.cloudFolderList().first { $0.id == cloud[t.month] }?.parent, cloud[t.client])

        // "" 移回第一層；指到清單裡沒有的 id 當成第一層
        var moved = try b.cloudFolderList()
        moved[moved.firstIndex { $0.id == cloud[t.month] }!].parent = ""
        moved[moved.firstIndex { $0.id == cloud[t.otherMonth] }!].parent = "不存在"
        try b.applyCloudFolders(moved, previous: Set(list.map(\.id)))
        XCTAssertEqual(try path(cloud[t.month]), ["十二月"])
        XCTAssertEqual(try path(cloud[t.otherMonth]), ["2026-12"])

        // 規則不允許的移動不動：「客戶 A」移到「客戶 B」底下（上層先處理）之後，十二月再放進「客戶 A」會變成四層
        var deep = try b.cloudFolderList()
        deep[deep.firstIndex { $0.id == cloud[t.month] }!].parent = cloud[t.client]!
        deep[deep.firstIndex { $0.id == cloud[t.client] }!].parent = cloud[t.other]!
        try b.applyCloudFolders(deep, previous: Set(list.map(\.id)))
        XCTAssertEqual(try path(cloud[t.client]), ["產品", "客戶 B", "客戶 A"])
        XCTAssertEqual(try path(cloud[t.month]), ["十二月"])
        // 下一輪推的時候照本機的覆蓋
        XCTAssertEqual(try b.cloudFolderList().first { $0.id == cloud[t.month] }?.parent, "")
    }

    /// 同名的資料夾兩台各給了不同的雲端 id（一台先開 iCloud、另一台先登入公司）：改用清單的 id，不能變成互相刪掉對方的
    /// （2026-12-22 code review：原本 A 會把整個資料夾刪掉、會議移出來）
    func testSameNameFolderWithAnotherCloudIdIsAdopted() throws {
        func device() throws -> (db: AppDatabase, folder: Int64, meeting: Int64) {
            let db = try makeDatabase()
            let folder = try db.createFolder("工作")
            let meeting = try insertMeeting(db)
            try db.setFolder([meeting], folderId: folder)
            return (db, folder, meeting)
        }
        let a = try device(), b = try device()
        let listA = try a.db.cloudFolderList()
        _ = try b.db.cloudFolderList()   // B 在另一個帳號已經給了自己的 id
        try b.db.markCloudSynced(b.meeting, account: "icloud x", cloudId: "m", revision: 1, audioSha: nil, audioLocal: nil)
        let version = try b.db.cloudVersion(b.meeting)

        // B 拉到 A 的清單：同一個資料夾，改用 A 的 id；會議還在裡面，另一邊帶舊 id 傳過的要重傳（內容版本不變）
        try b.db.applyCloudFolders(listA, previous: [])
        XCTAssertEqual(try b.db.folderCloudId(b.folder), listA[0].id)
        XCTAssertEqual(try b.db.meeting(b.meeting)?.folderId, b.folder)
        XCTAssertEqual(try b.db.cloudMeeting(b.meeting, account: "icloud x")?.dirty, 1)
        XCTAssertEqual(try b.db.cloudVersion(b.meeting), version)
        XCTAssertEqual(try b.db.cloudFolderList(synced: listA), listA, "推回去跟拉到的一樣")

        // 舊版的拾音把自己的 id 推上來：A 照樣留著資料夾和裡面的會議
        let other = [RecordFolder(id: "other-id", name: "工作", order: 0, parent: "")]
        try a.db.applyCloudFolders(other, previous: Set(listA.map(\.id)))
        XCTAssertEqual(try a.db.folderCloudId(a.folder), "other-id")
        XCTAssertEqual(try a.db.meeting(a.meeting)?.folderId, a.folder)

        // 我分享出去的資料夾：雲端 id 由 GET shared 決定，不換
        try a.db.pool.write { try $0.execute(sql: "UPDATE folders SET shared = 1 WHERE id = ?", arguments: [a.folder]) }
        try a.db.applyCloudFolders([RecordFolder(id: "third-id", name: "工作", order: 0, parent: "")], previous: [])
        XCTAssertEqual(try a.db.folderCloudId(a.folder), "other-id")
    }

    /// 別台刪掉的資料夾：這台也刪；子資料夾還在清單裡的（舊版只刪了上層）移到上一層，不跟著刪
    func testCloudFolderDeleteKeepsListedChildren() throws {
        let a = try makeDatabase()
        let t = try makeTree(a)
        let list = try a.cloudFolderList()
        let b = try makeDatabase()
        try b.applyCloudFolders(list, previous: [])
        let cloud = Dictionary(uniqueKeysWithValues: try a.folders().map { ($0.id!, $0.cloudId!) })
        // 舊版刪了「客戶 A」（子資料夾還在清單裡，沒有 parent 欄位）
        let old = list.filter { $0.id != cloud[t.client] }.map { RecordFolder(id: $0.id, name: $0.name, order: $0.order) }
        try b.applyCloudFolders(old, previous: Set(list.map(\.id)))
        XCTAssertNil(try b.folderId(cloudId: cloud[t.client]!))
        let month = try XCTUnwrap(b.folderId(cloudId: cloud[t.month]!))
        XCTAssertEqual(try b.folderPath(month), ["產品", "2026-12"])
        // 新版刪了「客戶 B」（子資料夾也一起刪，清單裡兩個都沒有）
        let now = try b.cloudFolderList()
        let newer = now.filter { $0.id != cloud[t.other] && $0.id != cloud[t.otherMonth] }
        try b.applyCloudFolders(newer, previous: Set(now.map(\.id)))
        XCTAssertNil(try b.folderId(cloudId: cloud[t.other]!))
        XCTAssertNil(try b.folderId(cloudId: cloud[t.otherMonth]!))
    }

    // MARK: 封包

    /// 封包：folder 寫名稱、folderPath 寫完整路徑；匯入照路徑放（沒有就建）、超過三層放在第三層、只有 folder 的舊封包放第一層的同名資料夾
    func testPackageFolderPath() throws {
        let a = try makeDatabase()
        let t = try makeTree(a)
        let source = try insertMeeting(a, title: "月會")
        try a.setFolder([source], folderId: t.otherMonth)
        let bundle = ExportBundle(meeting: try XCTUnwrap(a.meeting(source)), segments: [], speakers: [:], bookmarks: [], notes: nil,
                                  folderName: "2026-12", folderPath: try a.folderPath(t.otherMonth))
        let file = Self.home.appendingPathComponent("folder-\(UUID().uuidString).shiyin")
        try MeetingPackage.export(bundle, to: file, includeAudio: false)

        let b = try makeDatabase()
        let existing = try b.createFolder("產品")
        let imported = try MeetingPackage.importPackage(file, db: b)
        XCTAssertEqual(try b.folderPath(imported.folderId), ["產品", "客戶 B", "2026-12"])
        XCTAssertEqual(try b.folderTree().ancestors(try XCTUnwrap(imported.folderId)).first, existing)
        // 再匯入一次：照路徑找到同一個
        XCTAssertEqual(try MeetingPackage.importPackage(file, db: b).folderId, imported.folderId)

        func info(folder: String?, path: [String]?) -> MeetingPackage.MeetingJSON {
            MeetingPackage.MeetingJSON(title: "x", titleLocked: false, meetingDate: "2026-12-01", participants: "", sourceFilename: "x",
                                       durationSeconds: nil, templateId: "general", userNotes: "", channels: "mic", folder: folder,
                                       folderPath: path, language: "zh", notes: nil, notesBy: nil, speakers: [], bookmarks: [])
        }
        // 超過三層：放在第三層
        let deep = try XCTUnwrap(MeetingPackage.packageFolder(info(folder: "D", path: ["產品", "客戶 B", "2026-12", "D"]), db: b))
        XCTAssertEqual(try b.folderPath(deep), ["產品", "客戶 B", "2026-12"])
        // 舊封包只有 folder：第一層的同名資料夾（不是「客戶 B」底下那個）
        let legacy = try XCTUnwrap(MeetingPackage.packageFolder(info(folder: "2026-12", path: nil), db: b))
        XCTAssertEqual(try b.folderPath(legacy), ["2026-12"])
        XCTAssertNil(try MeetingPackage.packageFolder(info(folder: "", path: nil), db: b))
        // 路徑的第一層同名的是共用資料夾：不放進去（要經過確認），建自己的「共用 2」
        let shared = try b.createFolder("共用")
        try b.markFolderShared(shared, account: nil)
        let beside = try XCTUnwrap(MeetingPackage.packageFolder(info(folder: "子", path: ["共用", "子"]), db: b))
        XCTAssertEqual(try b.folderPath(beside), ["共用 2", "子"])
        XCTAssertNotEqual(try MeetingPackage.packageFolder(info(folder: "共用", path: nil), db: b), shared)
        // JSON：folder 照舊是名稱，另外有 folderPath
        let data = try JSONEncoder().encode(info(folder: "2026-12", path: ["產品", "2026-12"]))
        let object = try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
        XCTAssertEqual(object["folder"] as? String, "2026-12")
        XCTAssertEqual(object["folderPath"] as? [String], ["產品", "2026-12"])
        let bare = try XCTUnwrap(JSONSerialization.jsonObject(with: JSONEncoder().encode(info(folder: "", path: nil))) as? [String: Any])
        XCTAssertNil(bare["folderPath"])
    }

    // MARK: MCP

    /// MCP：會議的 folder 寫完整路徑；資料夾參數接受名稱或完整路徑，含子資料夾
    func testMCPFolderPath() throws {
        let db = try makeDatabase()
        let t = try makeTree(db)
        let inMonth = try insertMeeting(db, title: "十二月的會")
        try db.setFolder([inMonth], folderId: t.month)
        let inProduct = try insertMeeting(db, title: "產品的會")
        try db.setFolder([inProduct], folderId: t.product)
        let outside = try insertMeeting(db, title: "外面的會")
        _ = outside

        let all = try XCTUnwrap(MCPTools.call("list_meetings", [:], db: db))
        XCTAssertTrue(all.text.contains("folder 產品 / 客戶 A / 2026-12"), all.text)
        XCTAssertTrue(all.text.contains("folder 產品 · "), all.text)

        let product = try XCTUnwrap(MCPTools.call("list_meetings", ["folder": "產品"], db: db))
        XCTAssertTrue(product.text.hasPrefix("2 meetings"), product.text)
        XCTAssertFalse(product.text.contains("外面的會"))
        let path = try XCTUnwrap(MCPTools.call("list_meetings", ["folder": "產品/客戶 A"], db: db))
        XCTAssertTrue(path.text.contains("十二月的會") && !path.text.contains("產品的會"), path.text)
        // 同名的好幾個都算
        let other = try insertMeeting(db, title: "B 的十二月")
        try db.setFolder([other], folderId: t.otherMonth)
        let month = try XCTUnwrap(MCPTools.call("list_meetings", ["folder": "2026-12"], db: db))
        XCTAssertTrue(month.text.hasPrefix("2 meetings"), month.text)
        let none = try XCTUnwrap(MCPTools.call("list_meetings", ["folder": "沒有這個"], db: db))
        XCTAssertTrue(none.text.hasPrefix("No meetings found"), none.text)
    }
}
