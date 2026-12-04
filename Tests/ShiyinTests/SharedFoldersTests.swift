import Foundation
import GRDB
import XCTest
@testable import Shiyin

/// 共用資料夾（R151、design §126）：GET shared 的解析、403 的種類、套用到本機的資料夾、自己的資料夾清單、上傳帶的 sharedFolder
final class SharedFoldersTests: ShiyinTestCase {
    private let account = "http://127.0.0.1:8787 amy@example.com"
    private let icloud = "icloud _abc"

    private func state(_ id: String, _ name: String, owner: Bool = false, others: Int = 0, fallback: String? = nil) -> AppDatabase.SharedFolderState {
        AppDatabase.SharedFolderState(cloudId: id, name: name, isOwner: owner, others: others, fallbackName: fallback ?? "\(name)（王小明）")
    }

    private func folder(_ db: AppDatabase, cloudId: String) throws -> Folder? {
        try db.folders().first { $0.cloudId == cloudId }
    }

    // MARK: API

    /// GET shared 的格式（design §126.1）：role、owner、members、meetings、webUrl；壞掉的一筆略過
    func testParseList() throws {
        let json: [String: Any] = ["folders": [
            ["id": "A1B2C3D4-0000-0000-0000-000000000001", "name": "專案週會", "role": "member",
             "owner": ["email": "amy@example.com", "name": "Amy"], "members": [["email": "bob@example.com", "name": "Bob"], ["email": "cy@example.com"]],
             "meetings": ["mine": 1, "others": 12], "webUrl": "/records/shared/a1b2c3d4-0000-0000-0000-000000000001"],
            ["id": "x", "name": "我的", "role": "owner", "owner": ["email": "bob@example.com", "name": "Bob"], "members": [], "meetings": ["mine": 3, "others": 0]],
            ["name": "沒有 id"],
        ]]
        let list = SharedFolders.parseList(json)
        XCTAssertEqual(list.count, 2)
        XCTAssertEqual(list[0].id, "a1b2c3d4-0000-0000-0000-000000000001")   // 小寫，同 cloud_id
        XCTAssertFalse(list[0].isOwner)
        XCTAssertEqual(list[0].owner.display, "Amy")
        XCTAssertEqual(list[0].members.map(\.email), ["bob@example.com", "cy@example.com"])
        XCTAssertEqual(list[0].members[1].display, "cy@example.com")
        XCTAssertEqual(list[0].others, 12)
        XCTAssertEqual(list[0].mine, 1)
        XCTAssertTrue(list[1].isOwner)
        XCTAssertEqual(list[1].webPath, "/records/shared/x")   // 沒給 webUrl 時照規格的位置
        let web = SharedFolders.webURL(base: URL(string: "https://shiyin.example.com/")!, path: list[0].webPath)
        XCTAssertEqual(web.absoluteString, "https://shiyin.example.com/records/shared/a1b2c3d4-0000-0000-0000-000000000001")
    }

    /// 400 unknown_member 帶 emails（伺服器實作時定下的，design §126.1）
    func testUnknownMembers() throws {
        let data = try JSONSerialization.data(withJSONObject: ["error": ["kind": "unknown_member", "message": "這些信箱不在公司的員工名單上", "emails": ["x@example.com"]]])
        XCTAssertEqual(SharedFolders.unknownEmails(data), ["x@example.com"])
        let other = try JSONSerialization.data(withJSONObject: ["error": ["kind": "bad_request", "message": "x"]])
        XCTAssertEqual(SharedFolders.unknownEmails(other), [])
    }

    /// 403 的 not_member、not_owner 不是登入失效（同 D221 的例外）；kind forbidden 照舊是
    func testForbiddenKinds() throws {
        func failure(_ status: Int, _ kind: String) throws -> EnterpriseServer.Failure {
            let data = try JSONSerialization.data(withJSONObject: ["error": ["kind": kind, "message": "伺服器的訊息"]])
            let response = HTTPURLResponse(url: URL(string: "https://shiyin.example.com")!, statusCode: status, httpVersion: nil, headerFields: nil)!
            return EnterpriseServer.failure(data, response)
        }
        for kind in ["not_member", "not_owner"] {
            let value = try failure(403, kind)
            XCTAssertEqual(value, .server(kind: kind, message: "伺服器的訊息"))
            XCTAssertFalse(value.expiresLogin)
            XCTAssertFalse(value.isSetupProblem)
            XCTAssertEqual(value.errorDescription, "伺服器的訊息")
        }
        XCTAssertTrue(try failure(403, "forbidden").expiresLogin)
        XCTAssertTrue(try failure(404, "not_found").isNotFound)
    }

    // MARK: 套用 GET shared

    /// 加入、名稱、場數、role 互換、被移除（design §126.2）
    func testApplySharedFolders() throws {
        let db = try makeDatabase()
        // 我加入的：建一個資料夾（shared = 2），不進自己的資料夾清單
        var changes = try db.applySharedFolders([state("f1", "專案週會", others: 2)])
        XCTAssertEqual(changes.joined, ["專案週會"])
        XCTAssertTrue(changes.changed)
        var joined = try XCTUnwrap(folder(db, cloudId: "f1"))
        XCTAssertEqual(joined.shared, 2)
        XCTAssertEqual(joined.sharedOthers, 2)
        XCTAssertTrue(try db.cloudFolders().isEmpty)
        XCTAssertTrue(try db.folderIsShared(joined.id!))

        // 一樣的清單再套用：沒有變
        changes = try db.applySharedFolders([state("f1", "專案週會", others: 2)])
        XCTAssertEqual(changes, AppDatabase.SharedFolderChanges())

        // 建立的人改名、同事又放了一場
        let meeting = try insertMeeting(db)
        try db.setFolder([meeting], folderId: joined.id!)
        changes = try db.applySharedFolders([state("f1", "專案週會（新）", others: 3)])
        XCTAssertTrue(changes.changed)
        joined = try XCTUnwrap(folder(db, cloudId: "f1"))
        XCTAssertEqual(joined.name, "專案週會（新）")
        XCTAssertEqual(joined.sharedOthers, 3)

        // 管理者改建立的人：我變成建立的人（2 → 1），進自己的資料夾清單
        _ = try db.applySharedFolders([state("f1", "專案週會（新）", owner: true, others: 3)])
        XCTAssertEqual(try folder(db, cloudId: "f1")?.shared, 1)
        XCTAssertEqual(try db.cloudFolders().map(\.cloudId), ["f1"])
        _ = try db.applySharedFolders([state("f1", "專案週會（新）", others: 3)])
        XCTAssertEqual(try folder(db, cloudId: "f1")?.shared, 2)

        // 被移除、停止共用：變回一般的資料夾，裡面自己的會議留著，通知一次
        changes = try db.applySharedFolders([])
        XCTAssertEqual(changes.stopped, ["專案週會（新）"])
        joined = try XCTUnwrap(folder(db, cloudId: "f1"))
        XCTAssertEqual(joined.shared, 0)
        XCTAssertEqual(joined.sharedOthers, 0)
        XCTAssertEqual(try db.meeting(meeting)?.folderId, joined.id)
        XCTAssertEqual(try db.cloudFolders().map(\.cloudId), ["f1"])   // 變成自己的資料夾，推上去
        XCTAssertEqual(try db.applySharedFolders([]), AppDatabase.SharedFolderChanges())   // 只通知一次

        // 又被加回來：同一個資料夾（照雲端 id），不另外建；裡面已經同步過的會議帶 sharedFolder 再推一次（伺服器移出共用時清掉了）
        try db.markCloudSynced(meeting, account: account, cloudId: "m1", revision: 3, audioSha: nil, audioLocal: nil)
        try db.markCloudSynced(meeting, account: icloud, cloudId: "m1", revision: 1, audioSha: nil, audioLocal: nil)
        changes = try db.applySharedFolders([state("f1", "專案週會（新）", others: 3)], account: account)
        XCTAssertEqual(changes.joined, [])
        XCTAssertEqual(try db.folders().count, 1)
        XCTAssertEqual(try folder(db, cloudId: "f1")?.shared, 2)
        XCTAssertEqual(try db.cloudMeeting(meeting, account: account)?.dirty, 1)
        XCTAssertEqual(try db.cloudMeeting(meeting, account: icloud)?.dirty, 0)
        XCTAssertEqual(try db.sharedFolderCloudId(joined.id), "f1")
        // 已經是共用的，下一輪不再標
        try db.markCloudSynced(meeting, account: account, cloudId: "m1", revision: 4, audioSha: nil, audioLocal: nil)
        _ = try db.applySharedFolders([state("f1", "專案週會（新）", others: 3)], account: account)
        XCTAssertEqual(try db.cloudMeeting(meeting, account: account)?.dirty, 0)
    }

    /// 名稱被這台別的資料夾用掉：用「名稱（建立的人）」，不合併（共用資料夾不能被合併掉）
    func testNameCollisionDoesNotMerge() throws {
        let db = try makeDatabase()
        let mine = try db.createFolder("週會")
        let meeting = try insertMeeting(db)
        try db.setFolder([meeting], folderId: mine)
        _ = try db.applySharedFolders([state("f1", "週會"), state("f2", "週會", fallback: "週會（王小明）")])
        let names = try db.folders().map(\.name).sorted()
        XCTAssertEqual(names, ["週會", "週會（王小明）", "週會（王小明） 2"])
        XCTAssertEqual(try db.meeting(meeting)?.folderId, mine)
        // 自己的那個改掉了：下一輪換回伺服器的名稱
        try db.renameFolder(mine, to: "週會 2026")
        _ = try db.applySharedFolders([state("f1", "週會"), state("f2", "週會", fallback: "週會（王小明）")])
        XCTAssertEqual(try folder(db, cloudId: "f1")?.name, "週會")

        // 雲端紀錄拉到自己的資料夾、同名的是我加入的：不併進共用的那個，各自一個
        let own = try db.createOwnFolder("週會")
        XCTAssertNotEqual(own, try folder(db, cloudId: "f1")?.id)
        XCTAssertEqual(try db.folders().first { $0.id == own }?.shared, 0)
        XCTAssertNotEqual(try folder(db, cloudId: "f1")?.name, "週會")
        // 一般的同名資料夾照舊（同 createFolder）
        XCTAssertEqual(try db.createOwnFolder("週會"), own)
    }

    // MARK: 上傳

    /// 共用（我建立的）：裡面已經同步過的會議在雲端紀錄這一邊標成要上傳（帶 sharedFolder 重推），iCloud 那邊不動；
    /// 上傳帶的 sharedFolder 只有共用的資料夾才有
    func testMarkFolderSharedRepushesMeetings() throws {
        let db = try makeDatabase()
        let folderId = try db.createFolder("專案")
        let inside = try insertMeeting(db, title: "在資料夾裡")
        let outside = try insertMeeting(db, title: "不在")
        try db.setFolder([inside], folderId: folderId)
        for id in [inside, outside] {
            try db.markCloudSynced(id, account: account, cloudId: UUID().uuidString.lowercased(), revision: 1, audioSha: nil, audioLocal: nil)
            try db.markCloudSynced(id, account: icloud, cloudId: UUID().uuidString.lowercased(), revision: 1, audioSha: nil, audioLocal: nil)
        }
        XCTAssertNil(try db.sharedFolderCloudId(folderId))
        let versionBefore = try db.cloudVersion(inside)

        let cloudId = try db.markFolderShared(folderId, account: account)
        XCTAssertEqual(cloudId.count, 36)
        XCTAssertEqual(try db.sharedFolderCloudId(folderId), cloudId)
        XCTAssertNil(try db.sharedFolderCloudId(nil))
        XCTAssertEqual(try db.cloudMeeting(inside, account: account)?.dirty, 1)
        XCTAssertEqual(try db.cloudMeeting(inside, account: icloud)?.dirty, 0)
        XCTAssertEqual(try db.cloudMeeting(outside, account: account)?.dirty, 0)
        XCTAssertEqual(try db.cloudVersion(inside), versionBefore)   // 內容沒變，伺服器不用再收檔
        XCTAssertEqual(try db.cloudFolders().map(\.cloudId), [cloudId])   // 我建立的照樣在自己的清單

        // 停止共用：不再帶 sharedFolder（伺服器自己清掉，不用重推）
        try db.markFolderNotShared(folderId)
        XCTAssertNil(try db.sharedFolderCloudId(folderId))
        // 已經有雲端 id 的照用
        XCTAssertEqual(try db.ensureFolderCloudId(folderId), cloudId)
    }

    /// 我加入的資料夾的名稱被用掉時的名稱：「專案（王小明）」；建立的人沒有名字時用信箱
    @MainActor func testFallbackName() {
        let remote = SharedFolders.Remote(id: "f1", name: "專案", isOwner: false, owner: EnterpriseShares.Person(email: "amy@example.com", name: "王小明"),
                                          members: [], mine: 0, others: 0, webPath: "")
        XCTAssertEqual(CloudRecords.fallbackName(remote), "專案（王小明）")
        var noName = remote
        noName.owner = EnterpriseShares.Person(email: "amy@example.com", name: nil)
        XCTAssertEqual(CloudRecords.fallbackName(noName), "專案（amy@example.com）")
    }
}
