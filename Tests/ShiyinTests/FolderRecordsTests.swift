import XCTest
@testable import Shiyin

/// iCloud 雲碟的資料夾當雲端紀錄的遠端（design §124.2、D236）：在暫存資料夾裡推、拉、衝突、刪除、資料夾、整個清掉、錄音
@MainActor
final class FolderRecordsTests: ShiyinTestCase {
    private var root: URL!

    override func setUp() async throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent("folder-records-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }

    override func tearDown() async throws {
        try? FileManager.default.removeItem(at: root)
    }

    private func file(_ text: String) throws -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("folder-records-\(UUID().uuidString)")
        try Data(text.utf8).write(to: url)
        return url
    }

    private func audio(_ text: String) throws -> CloudAudio.Encoded {
        let url = try file(text)
        return CloudAudio.Encoded(url: url, bytes: Int64(text.utf8.count), sha256: try CloudAudio.sha256(url), channels: 1)
    }

    /// 第一台建 shiyin-sync.json，第二台讀到同一個 id
    func testMarker() throws {
        XCTAssertThrowsError(try FolderRecordsRemote.marker(root))
        let id = try FolderRecordsRemote.marker(root, create: true)
        XCTAssertEqual(try FolderRecordsRemote.marker(root), id)
        XCTAssertEqual(try FolderRecordsRemote.marker(root, create: true), id)
    }

    /// 推新的、改、版本對不上是衝突；拉得到、內容和錄音拿得回來；沿用錄音；舊的檔清掉
    func testPutChangesAndConflicts() async throws {
        let remote = FolderRecordsRemote(root: root)
        let meta: [String: Any] = ["title": "週會", "folderId": NSNull(), "trashedAt": NSNull()]
        let voice = try audio("錄音一")
        guard case .done(let first) = try await remote.put("m1", base: 0, meta: meta, content: try file("內容一"), audio: .file(voice))
        else { return XCTFail("第一次推") }
        XCTAssertEqual(first, 1)

        var (records, _, _) = try await remote.changes(since: "0")
        XCTAssertEqual(records.map(\.id), ["m1"])
        XCTAssertEqual(records.first?.revision, 1)
        XCTAssertEqual(records.first?.meta["title"] as? String, "週會")
        XCTAssertEqual(records.first?.audioSha, voice.sha256)
        let content1 = try await remote.content("m1", revision: 1)
        let audio1 = try await remote.audio("m1", revision: 1, sha: voice.sha256)
        XCTAssertEqual(try String(contentsOf: content1, encoding: .utf8), "內容一")
        XCTAssertEqual(try String(contentsOf: audio1, encoding: .utf8), "錄音一")

        // 改了內容、錄音沿用
        guard case .done(let second) = try await remote.put("m1", base: 1, meta: meta, content: try file("內容二"), audio: .keep)
        else { return XCTFail("第二次推") }
        XCTAssertEqual(second, 2)
        (records, _, _) = try await remote.changes(since: "0")
        XCTAssertEqual(records.first?.audioSha, voice.sha256)
        let content2 = try await remote.content("m1", revision: 2)
        XCTAssertEqual(try String(contentsOf: content2, encoding: .utf8), "內容二")
        // 舊版本的內容不留
        let names = try FileManager.default.contentsOfDirectory(atPath: root.appendingPathComponent("meetings/m1").path).sorted()
        XCTAssertEqual(names.filter { $0.hasPrefix("content-") }.count, 1)
        XCTAssertEqual(names.filter { $0.hasPrefix("audio-") }.count, 1)

        // 另一台以為還是版本 1：衝突，回遠端的版本
        guard case .conflict(let remoteRevision) = try await remote.put("m1", base: 1, meta: meta, content: try file("別台"), audio: .none)
        else { return XCTFail("應該是衝突") }
        XCTAssertEqual(remoteRevision, 2)
        // 錄音換了：舊的 sha 拿不到（下一輪照新的來）
        do {
            _ = try await remote.audio("m1", revision: 2, sha: "舊的")
            XCTFail("應該拿不到")
        } catch is RecordsRemoteNotReady {}
    }

    /// 刪除留墓碑；別台以舊版本推是衝突 -1；版本對不上的刪除不動；整個清掉是 purged
    func testDeletesAndPurge() async throws {
        let remote = FolderRecordsRemote(root: root)
        let meta: [String: Any] = ["title": "訪談"]
        _ = try await remote.put("m1", base: 0, meta: meta, content: try file("a"), audio: .none)
        _ = try await remote.put("m2", base: 0, meta: meta, content: try file("b"), audio: .none)
        // 版本對不上（別台又改了）：不刪
        try await remote.delete("m1", base: 5)
        var (records, _, _) = try await remote.changes(since: "0")
        XCTAssertEqual(records.first { $0.id == "m1" }?.deleted, false)
        try await remote.delete("m1", base: 1)
        (records, _, _) = try await remote.changes(since: "0")
        let tomb = try XCTUnwrap(records.first { $0.id == "m1" })
        XCTAssertTrue(tomb.deleted)
        XCTAssertEqual(tomb.revision, 2)
        guard case .conflict(let gone) = try await remote.put("m1", base: 1, meta: meta, content: try file("c"), audio: .none)
        else { return XCTFail("刪掉的應該是衝突") }
        XCTAssertEqual(gone, -1)
        // 新的雲端 id 推得上去
        guard case .done = try await remote.put("m3", base: 0, meta: meta, content: try file("d"), audio: .none) else { return XCTFail() }
        // 遠端整個沒了，以為有版本的推是 -1
        guard case .conflict(let missing) = try await remote.put("m9", base: 3, meta: meta, content: try file("e"), audio: .none)
        else { return XCTFail() }
        XCTAssertEqual(missing, -1)

        try await remote.deleteAll()
        (records, _, _) = try await remote.changes(since: "0")
        XCTAssertTrue(records.allSatisfy { $0.deleted && $0.purged })
        let folders = try await remote.folders()
        XCTAssertEqual(folders.revision, 0)
        let usage = await remote.usage()
        XCTAssertEqual(usage?.count, 0)
    }

    /// 資料夾：沒有檔是版本 0；版本對不上回 nil
    func testFolders() async throws {
        let remote = FolderRecordsRemote(root: root)
        var folders = try await remote.folders()
        XCTAssertEqual(folders.revision, 0)
        XCTAssertTrue(folders.folders.isEmpty)
        let list = [RecordFolder(id: "f1", name: "專案 A", order: 0)]
        let revision = try await remote.putFolders(list, base: 0)
        XCTAssertEqual(revision, 1)
        let stale = try await remote.putFolders(list, base: 0)
        XCTAssertNil(stale)
        folders = try await remote.folders()
        XCTAssertEqual(folders.revision, 1)
        XCTAssertEqual(folders.folders, list)
    }

    /// 用量：沒刪的場數、內容加錄音的大小
    func testUsage() async throws {
        let remote = FolderRecordsRemote(root: root)
        _ = try await remote.put("m1", base: 0, meta: [:], content: try file("12345"), audio: .file(try audio("123")))
        let usage = await remote.usage()
        XCTAssertEqual(usage?.count, 1)
        XCTAssertEqual(usage?.used, 8)
        XCTAssertNil(usage?.quota)
    }
}
