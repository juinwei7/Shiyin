import CloudKit
import XCTest
@testable import Shiyin

/// iCloud 同步的遠端（design §124.2、§124.6）：CloudKitRecordsRemote 接記憶體裡的假 CloudKit，
/// 推、拉、衝突、墓碑、整個清掉、資料夾、加密來回、用量、空間不夠
@MainActor
final class CloudKitRecordsTests: ShiyinTestCase {
    private var temp: URL!

    override func setUp() async throws {
        temp = FileManager.default.temporaryDirectory.appendingPathComponent("cloudkit-records-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: temp, withIntermediateDirectories: true)
    }

    override func tearDown() async throws {
        try? FileManager.default.removeItem(at: temp)
    }

    private func file(_ text: String) throws -> URL {
        let url = temp.appendingPathComponent(UUID().uuidString)
        try Data(text.utf8).write(to: url)
        return url
    }

    private func audio(_ text: String) throws -> CloudAudio.Encoded {
        let url = try file(text)
        return CloudAudio.Encoded(url: url, bytes: Int64(text.utf8.count), sha256: try CloudAudio.sha256(url), channels: 1)
    }

    /// 下載回來的檔案在系統的暫存資料夾，用的人自己刪
    private func downloaded(_ url: URL) -> URL {
        addTeardownBlock { try? FileManager.default.removeItem(at: url) }
        return url
    }

    private func device(_ store: FakeCloudKitStore) -> CloudKitRecordsRemote {
        CloudKitRecordsRemote(store: store, cache: CloudKitCache())
    }

    /// 第一台建金鑰，第二台用同一把：一台加密的內容另一台解得開；存在 CloudKit 的不是明文
    func testKeySharedAndContentEncrypted() async throws {
        let store = FakeCloudKitStore(directory: temp)
        let a = device(store), b = device(store)
        guard case .done = try await a.put("m1", base: 0, meta: ["title": "預算會議"], content: try file("機密的逐字稿"), audio: .none)
        else { return XCTFail("推") }
        let keyA = try await a.key(), keyB = try await b.key()
        XCTAssertEqual(keyA.withUnsafeBytes { Data($0) }, keyB.withUnsafeBytes { Data($0) })
        let content = downloaded(try await b.content("m1", revision: 1))
        XCTAssertEqual(try String(contentsOf: content, encoding: .utf8), "機密的逐字稿")
        let stored = try XCTUnwrap(store.assetData("m1", "content"))
        XCTAssertNil(stored.range(of: Data("機密的逐字稿".utf8)))
        XCTAssertNil(store.plainValue("m1", "title"))
    }

    /// 舊版傳錯 sha 的錄音（design §124.7：這台上傳過的錄音被當成下載來的那份沿用）：解得開就收下，不然別台永遠下載不了
    func testAudioWithWrongShaStillDownloads() async throws {
        let store = FakeCloudKitStore(directory: temp)
        let a = device(store), b = device(store)
        let original = try file("原始的錄音")
        let wrong = CloudAudio.Encoded(url: original, bytes: 15, sha256: "壓縮檔的 sha", channels: 1)
        guard case .done = try await a.put("m1", base: 0, meta: ["title": "週會"], content: try file("內容"), audio: .file(wrong))
        else { return XCTFail("推") }
        let recording = downloaded(try await b.audio("m1", revision: 1, sha: "壓縮檔的 sha"))
        XCTAssertEqual(try String(contentsOf: recording, encoding: .utf8), "原始的錄音")
    }

    /// 推新的、拉得到、沿用錄音、版本對不上是衝突、錄音換了舊的 sha 拿不到
    func testPutChangesAndConflicts() async throws {
        let store = FakeCloudKitStore(directory: temp)
        let remote = device(store)
        let voice = try audio("錄音一")
        guard case .done(let first) = try await remote.put("m1", base: 0, meta: ["title": "週會", "folderId": NSNull()], content: try file("內容一"),
                                                          audio: .file(voice))
        else { return XCTFail("第一次推") }
        XCTAssertEqual(first, 1)

        var page = try await remote.changes(since: "0")
        XCTAssertEqual(page.records.map(\.id), ["m1"])
        XCTAssertEqual(page.records.first?.revision, 1)
        XCTAssertEqual(page.records.first?.meta["title"] as? String, "週會")
        XCTAssertEqual(page.records.first?.audioSha, voice.sha256)
        let audio1 = downloaded(try await remote.audio("m1", revision: 1, sha: voice.sha256))
        XCTAssertEqual(try String(contentsOf: audio1, encoding: .utf8), "錄音一")

        // 改了內容、錄音沿用
        guard case .done(let second) = try await remote.put("m1", base: 1, meta: ["title": "週會（改）"], content: try file("內容二"), audio: .keep)
        else { return XCTFail("第二次推") }
        XCTAssertEqual(second, 2)
        page = try await remote.changes(since: "0")
        XCTAssertEqual(page.records.first?.audioSha, voice.sha256)
        XCTAssertEqual(page.records.first?.meta["title"] as? String, "週會（改）")
        let content2 = downloaded(try await remote.content("m1", revision: 2))
        XCTAssertEqual(try String(contentsOf: content2, encoding: .utf8), "內容二")

        // 另一台以為還是版本 1：衝突，回遠端的版本
        guard case .conflict(let remoteRevision) = try await remote.put("m1", base: 1, meta: [:], content: try file("別台"), audio: .none)
        else { return XCTFail("應該是衝突") }
        XCTAssertEqual(remoteRevision, 2)
        do {
            _ = try await remote.audio("m1", revision: 2, sha: "舊的")
            XCTFail("應該拿不到")
        } catch is RecordsRemoteNotReady {}

        // 沒有錄音了：錄音的欄位拿掉
        guard case .done = try await remote.put("m1", base: 2, meta: [:], content: try file("內容三"), audio: .none) else { return XCTFail() }
        page = try await remote.changes(since: "0")
        XCTAssertNil(page.records.first?.audioSha)
    }

    /// 抓完到存之間別台先存了：存的時候是衝突（ifServerRecordUnchanged）
    func testRaceBetweenFetchAndSave() async throws {
        let store = FakeCloudKitStore(directory: temp)
        let a = device(store), b = device(store)
        _ = try await a.put("m1", base: 0, meta: [:], content: try file("a"), audio: .none)
        store.beforeSave = {
            store.beforeSave = nil
            _ = try? await b.put("m1", base: 1, meta: [:], content: try! self.file("b"), audio: .none)
        }
        guard case .conflict(let remote) = try await a.put("m1", base: 1, meta: [:], content: try file("a2"), audio: .none)
        else { return XCTFail("應該是衝突") }
        XCTAssertEqual(remote, 2)
    }

    /// 游標之後只給改過的
    func testIncrementalChanges() async throws {
        let store = FakeCloudKitStore(directory: temp)
        let remote = device(store)
        _ = try await remote.put("m1", base: 0, meta: [:], content: try file("a"), audio: .none)
        _ = try await remote.put("m2", base: 0, meta: [:], content: try file("b"), audio: .none)
        let first = try await remote.changes(since: "0")
        XCTAssertEqual(Set(first.records.map(\.id)), ["m1", "m2"])
        _ = try await remote.put("m2", base: 1, meta: [:], content: try file("b2"), audio: .none)
        let next = try await remote.changes(since: first.next)
        XCTAssertEqual(next.records.map(\.id), ["m2"])
        XCTAssertEqual(next.records.first?.revision, 2)
    }

    /// 刪除留墓碑；版本對不上不刪；別台以舊版本推是 -1；整個清掉是 purged、資料夾歸零、用量 0
    func testDeletesAndPurge() async throws {
        let store = FakeCloudKitStore(directory: temp)
        let remote = device(store)
        _ = try await remote.put("m1", base: 0, meta: ["title": "訪談"], content: try file("a"), audio: .file(try audio("聲音")))
        _ = try await remote.put("m2", base: 0, meta: [:], content: try file("b"), audio: .none)
        _ = try await remote.putFolders([RecordFolder(id: "f1", name: "專案", order: 0)], base: 0)
        try await remote.delete("m1", base: 5)
        var page = try await remote.changes(since: "0")
        XCTAssertEqual(page.records.first { $0.id == "m1" }?.deleted, false)
        try await remote.delete("m1", base: 1)
        page = try await remote.changes(since: "0")
        let tomb = try XCTUnwrap(page.records.first { $0.id == "m1" })
        XCTAssertTrue(tomb.deleted)
        XCTAssertEqual(tomb.revision, 2)
        XCTAssertNil(store.assetData("m1", "audio"))
        guard case .conflict(let gone) = try await remote.put("m1", base: 1, meta: [:], content: try file("c"), audio: .none)
        else { return XCTFail("刪掉的應該是衝突") }
        XCTAssertEqual(gone, -1)
        guard case .conflict(let missing) = try await remote.put("m9", base: 3, meta: [:], content: try file("d"), audio: .none)
        else { return XCTFail() }
        XCTAssertEqual(missing, -1)

        try await remote.deleteAll()
        page = try await remote.changes(since: "0")
        XCTAssertTrue(page.records.allSatisfy { $0.deleted && $0.purged })
        let folders = try await remote.folders()
        XCTAssertEqual(folders.revision, 0)
        let usage = await remote.usage()
        XCTAssertEqual(usage?.count, 0)
        // 金鑰留著：清掉之後再推的別台解得開
        _ = try await remote.put("m3", base: 0, meta: [:], content: try file("新的"), audio: .none)
        let content = downloaded(try await device(store).content("m3", revision: 1))
        XCTAssertEqual(try String(contentsOf: content, encoding: .utf8), "新的")
    }

    /// 資料夾：沒有是版本 0；版本對不上回 nil；名稱是加密欄位
    func testFolders() async throws {
        let store = FakeCloudKitStore(directory: temp)
        let remote = device(store)
        var folders = try await remote.folders()
        XCTAssertEqual(folders.revision, 0)
        let list = [RecordFolder(id: "f1", name: "專案 A", order: 0)]
        let revision = try await remote.putFolders(list, base: 0)
        XCTAssertEqual(revision, 1)
        let stale = try await remote.putFolders(list, base: 0)
        XCTAssertNil(stale)
        folders = try await device(store).folders()
        XCTAssertEqual(folders.revision, 1)
        XCTAssertEqual(folders.folders, list)
        XCTAssertNil(store.plainValue("folders", "list"))
    }

    /// 用量：沒刪的場數、內容加錄音的大小（新的一台從頭掃）；空間不夠回 .full
    func testUsageAndQuota() async throws {
        let store = FakeCloudKitStore(directory: temp)
        let remote = device(store)
        _ = try await remote.put("m1", base: 0, meta: [:], content: try file("12345"), audio: .file(try audio("123")))
        _ = try await remote.put("m2", base: 0, meta: [:], content: try file("12"), audio: .none)
        try await remote.delete("m2", base: 1)
        let usage = await device(store).usage()
        XCTAssertEqual(usage?.count, 1)
        XCTAssertEqual(usage?.used, 8)
        XCTAssertNil(usage?.quota)
        store.full = true
        guard case .full = try await remote.put("m4", base: 0, meta: [:], content: try file("x"), audio: .none) else { return XCTFail("應該是滿了") }
    }

    /// token 太舊、CloudKit 從頭給（changeTokenExpired）：之前記的每場大小要清掉，中間整個刪掉的不能還算在用量裡
    func testExpiredTokenResetsUsage() async throws {
        let store = FakeCloudKitStore(directory: temp)
        let remote = device(store)
        _ = try await remote.put("m1", base: 0, meta: [:], content: try file("12345"), audio: .none)
        _ = try await remote.put("m2", base: 0, meta: [:], content: try file("12"), audio: .none)
        let first = try await remote.changes(since: "0")
        let before = await remote.usage()
        XCTAssertEqual(before?.count, 2)
        try await store.delete(["m2"])   // 別台整個刪掉（沒有墓碑，增量拿不到）
        store.expireTokens = true
        _ = try await remote.changes(since: first.next)
        let after = await remote.usage()
        XCTAssertEqual(after?.count, 1)
    }
}

/// 記憶體裡的 CloudKit：存的時候 asset 複製一份（同上傳），用 revision 模擬 ifServerRecordUnchanged，變更用流水號當 token
final class FakeCloudKitStore: CloudKitStore, @unchecked Sendable {
    private let directory: URL
    private var records: [String: CKRecord] = [:]
    private var sequence: [String: Int] = [:]
    private var counter = 0
    private let zoneID = CKRecordZone.ID(zoneName: "Test")
    var full = false
    /// 模擬 token 太舊（changeTokenExpired）：給了 token 也從頭拿
    var expireTokens = false
    /// 存之前（模擬別台剛好先存）
    var beforeSave: (() async -> Void)?

    init(directory: URL) { self.directory = directory }

    func newRecord(type: String, name: String) -> CKRecord {
        CKRecord(recordType: type, recordID: CKRecord.ID(recordName: name, zoneID: zoneID))
    }

    func fetch(_ names: [String], keys: [String]?) async throws -> [String: CKRecord] {
        var found: [String: CKRecord] = [:]
        for name in names { if let record = records[name] { found[name] = record.copy() as? CKRecord } }
        return found
    }

    func save(_ incoming: [CKRecord]) async throws -> [String: CloudKitSaveOutcome] {
        if let beforeSave { await beforeSave() }
        var outcomes: [String: CloudKitSaveOutcome] = [:]
        for record in incoming {
            let name = record.recordID.recordName
            if full { outcomes[name] = .quotaExceeded; continue }
            if let server = records[name] {
                // Key 只建一次；其他的版本要接著伺服器上的
                if record.recordType == CloudKitRecordsRemote.keyType || server.int("revision") + 1 != record.int("revision") {
                    outcomes[name] = .conflict(server.copy() as? CKRecord)
                    continue
                }
            }
            store(record)
            outcomes[name] = .saved
        }
        return outcomes
    }

    func overwrite(_ incoming: [CKRecord]) async throws { incoming.forEach(store) }

    func delete(_ names: [String]) async throws {
        for name in names { records[name] = nil; sequence[name] = nil }
    }

    func changes(since token: Data?, keys: [String]?) async throws -> (records: [CKRecord], token: Data?, more: Bool, fromStart: Bool) {
        let fromStart = token == nil || expireTokens
        let after = fromStart ? 0 : token.flatMap { Int(String(decoding: $0, as: UTF8.self)) } ?? 0
        let changed = sequence.filter { $0.value > after }.sorted { $0.value < $1.value }.compactMap { records[$0.key]?.copy() as? CKRecord }
        return (changed, Data(String(counter).utf8), false, fromStart)
    }

    private func store(_ record: CKRecord) {
        let copy = record.copy() as! CKRecord
        // 上傳：asset 複製到「伺服器」，暫存檔刪掉也拿得到
        for field in ["content", "audio"] {
            guard let asset = copy[field] as? CKAsset, let url = asset.fileURL else { continue }
            let kept = directory.appendingPathComponent("server-\(UUID().uuidString)")
            try? FileManager.default.copyItem(at: url, to: kept)
            copy[field] = CKAsset(fileURL: kept)
        }
        let name = copy.recordID.recordName
        records[name] = copy
        counter += 1
        sequence[name] = counter
    }

    /// 測試看存在「伺服器」上的 asset 內容
    func assetData(_ name: String, _ field: String) -> Data? {
        (records[name]?[field] as? CKAsset)?.fileURL.flatMap { try? Data(contentsOf: $0) }
    }

    /// 沒加密的欄位裡有沒有這個值（meta、資料夾名稱應該只在加密欄位）
    func plainValue(_ name: String, _ key: String) -> Any? { records[name]?[key] }
}
