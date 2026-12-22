import CloudKit
import CryptoKit
import Foundation

/// iCloud（CloudKit）當雲端紀錄的遠端（R147、design §124.2、D236、D237）：
///
///     Meeting（recordName 是雲端 id）  revision、deleted、purged、meta（加密欄位）、content／audio（加密過的 asset）、
///                                      contentBytes、audioSha、audioBytes、audioChannels、updatedAt
///     Folders（folders）               revision、list（加密欄位）
///     Key（key）                       key（加密欄位，AES 金鑰）
///
/// 寫之前比版本、存的時候 ifServerRecordUnchanged（同伺服器的 409）；刪除留墓碑
@MainActor
struct CloudKitRecordsRemote: RecordsRemote {
    let store: CloudKitStore
    let cache: CloudKitCache

    nonisolated static let meetingType = "Meeting"
    nonisolated static let foldersType = "Folders"
    nonisolated static let keyType = "Key"
    /// 拉變更時只拿這些（asset 套用時才抓那一場）
    nonisolated static let listKeys = ["revision", "deleted", "purged", "meta", "audioSha", "contentBytes", "audioBytes"]

    // MARK: 金鑰（D237）

    func key() async throws -> SymmetricKey {
        if let key = cache.key { return key }
        for _ in 0..<2 {
            if let record = try await store.fetch(["key"], keys: nil)["key"] {
                guard let data = record.encryptedValues["key"] as? Data, data.count == 32 else { throw KeyLost() }
                cache.key = SymmetricKey(data: data)
                return cache.key!
            }
            // 第一台：建一把。同時有別台也在建（存的時候已經有了）就再抓一次用別台的
            let record = store.newRecord(type: Self.keyType, name: "key")
            let data = SymmetricKey(size: .bits256).withUnsafeBytes { Data($0) }
            record.encryptedValues["key"] = data
            switch try await store.save([record])["key"] {
            case .saved:
                cache.key = SymmetricKey(data: data)
                return cache.key!
            case .conflict: continue
            case .quotaExceeded: throw ICloudFull()
            case .failed(let error): throw error
            case nil: throw KeyLost()
            }
        }
        throw KeyLost()
    }

    /// 金鑰的 record 在、但加密欄位讀不到（使用者重設了 iCloud 的加密資料，D237）
    struct KeyLost: LocalizedError {
        var errorDescription: String? {
            String(localized: "iCloud 裡的加密金鑰讀不到（可能重設過 iCloud 的加密資料）：在設定刪除 iCloud 裡的會議，再重新打開同步")
        }
    }

    struct ICloudFull: LocalizedError {
        var errorDescription: String? { String(localized: "iCloud 的空間不夠") }
    }

    // MARK: RecordsRemote

    func prepare() async {}

    func noSpace() -> Int64? { nil }

    func deleteAll() async throws {
        // 每場改成 purged 的墓碑：別台照「雲端整個清掉」處理（會議留著、停止同步）；金鑰留著
        var token: Data?
        var tombstones: [CKRecord] = []
        repeat {
            let page = try await store.changes(since: token, keys: ["revision", "deleted", "purged"])
            for record in page.records where record.recordType == Self.meetingType && record.int("purged") == 0 {
                record["revision"] = record.int("revision") + 1
                record["deleted"] = 1
                record["purged"] = 1
                Self.clearContent(record)
                tombstones.append(record)
            }
            token = page.token
            if !page.more { break }
        } while true
        try await store.overwrite(tombstones)
        try await store.delete(["folders"])
        cache.sizes = [:]
    }

    func delete(_ cloudId: String, base: Int) async throws {
        // 不在了、別台又改了（版本對不上）、已經是墓碑：同伺服器的 404、409，下一輪拉下來
        guard let record = try await store.fetch([cloudId], keys: ["revision", "deleted"])[cloudId],
              record.int("revision") == base, record.int("deleted") == 0 else { return }
        record["revision"] = base + 1
        record["deleted"] = 1
        Self.clearContent(record)
        record["updatedAt"] = Clock.now()
        if case .failed(let error) = try await store.save([record])[cloudId] { throw error }
        cache.sizes[cloudId] = nil
    }

    func folders() async throws -> (revision: Int, folders: [RecordFolder]) {
        guard let record = try await store.fetch(["folders"], keys: nil)["folders"] else { return (0, []) }
        let list = (record.encryptedValues["list"] as? String).flatMap { try? JSONDecoder().decode([RecordFolder].self, from: Data($0.utf8)) } ?? []
        return (record.int("revision"), list)
    }

    func putFolders(_ folders: [RecordFolder], base: Int) async throws -> Int? {
        let record: CKRecord
        if let current = try await store.fetch(["folders"], keys: ["revision"])["folders"] {
            guard current.int("revision") == base else { return nil }
            record = current
        } else {
            guard base == 0 else { return nil }
            record = store.newRecord(type: Self.foldersType, name: "folders")
        }
        record["revision"] = base + 1
        record.encryptedValues["list"] = String(decoding: try JSONEncoder().encode(folders), as: UTF8.self)
        switch try await store.save([record])["folders"] {
        case .saved: return base + 1
        case .conflict: return nil
        case .quotaExceeded: throw ICloudFull()
        case .failed(let error): throw error
        case nil: return nil
        }
    }

    func changes(since cursor: String) async throws -> (records: [RemoteRecord], next: String, more: Bool) {
        let token = cursor == "0" ? nil : Data(base64Encoded: cursor)
        let page = try await store.changes(since: token, keys: Self.listKeys)
        // 從頭拿的（包括 token 太舊、CloudKit 要從頭來的）：之前記的每場大小清掉，不然中間刪掉的還算在用量裡
        if page.fromStart { cache.sizes = [:] }
        var records: [RemoteRecord] = []
        for record in page.records where record.recordType == Self.meetingType {
            let id = record.recordID.recordName
            let deleted = record.int("deleted") != 0
            cache.sizes[id] = deleted ? nil : Int64(record.int("contentBytes") + record.int("audioBytes"))
            var value: [String: Any] = ["id": id, "revision": record.int("revision"), "deleted": deleted, "purged": record.int("purged") != 0]
            if let meta = record.encryptedValues["meta"] as? String, let object = try? JSONSerialization.jsonObject(with: Data(meta.utf8)) {
                value["meta"] = object
            }
            if let sha = record["audioSha"] as? String { value["audio"] = ["sha256": sha] }
            if let remote = RemoteRecord(value) { records.append(remote) }
        }
        if page.fromStart, !page.more { cache.complete = true }
        return (records, page.token?.base64EncodedString() ?? cursor, page.more)
    }

    func content(_ cloudId: String, revision: Int) async throws -> URL {
        let key = try await key()
        guard let record = try await store.fetch([cloudId], keys: ["content"])[cloudId],
              let asset = record["content"] as? CKAsset, let file = asset.fileURL else { throw RecordsRemoteNotReady() }
        let destination = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-icloud-\(UUID().uuidString).shiyin")
        try await Task.detached { try RecordCrypto.open(file, to: destination, key: key) }.value   // 錄音有幾十 MB，不在主執行緒解
        return destination
    }

    /// sharedFolder 不用（共用資料夾只在公司的伺服器，design §126）
    func put(_ cloudId: String, base: Int, meta: [String: Any], content: URL, audio: RecordAudio, sharedFolder: String?) async throws -> RecordPutResult {
        let key = try await key()
        let record: CKRecord
        if let current = try await store.fetch([cloudId], keys: ["revision", "deleted", "audioBytes"])[cloudId] {
            // 別台先改了、刪了：同伺服器的 409
            guard current.int("revision") == base, current.int("deleted") == 0 else {
                return .conflict(remote: current.int("deleted") != 0 ? -1 : current.int("revision"))
            }
            record = current
        } else {
            guard base == 0 else { return .conflict(remote: -1) }   // 雲端整個沒了（刪除 iCloud 裡的會議之後）
            record = store.newRecord(type: Self.meetingType, name: cloudId)
        }
        let temp = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: temp) }
        let sealedContent = temp.appendingPathComponent("content")
        try await Task.detached { try RecordCrypto.seal(content, to: sealedContent, key: key) }.value
        let contentBytes = Int64((try content.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
        record["revision"] = base + 1
        record["deleted"] = 0
        record["purged"] = 0
        record.encryptedValues["meta"] = String(decoding: try JSONSerialization.data(withJSONObject: meta, options: [.sortedKeys]), as: UTF8.self)
        record["content"] = CKAsset(fileURL: sealedContent)
        record["contentBytes"] = contentBytes
        var audioBytes = Int64(record.int("audioBytes"))
        switch audio {
        case .none:
            for field in ["audio", "audioSha", "audioBytes", "audioChannels"] { record[field] = nil }
            audioBytes = 0
        case .keep:
            break   // 沒碰的欄位存的時候不送，雲端的錄音照舊
        case .file(let encoded):
            let sealedAudio = temp.appendingPathComponent("audio")
            try await Task.detached { try RecordCrypto.seal(encoded.url, to: sealedAudio, key: key) }.value
            record["audio"] = CKAsset(fileURL: sealedAudio)
            record["audioSha"] = encoded.sha256
            record["audioBytes"] = encoded.bytes
            record["audioChannels"] = encoded.channels
            audioBytes = encoded.bytes
        }
        record["updatedAt"] = Clock.now()
        switch try await store.save([record])[cloudId] {
        case .saved:
            cache.sizes[cloudId] = contentBytes + audioBytes
            return .done(revision: base + 1)
        case .conflict(let server):
            // 抓完到存之間別台先存了
            var remote = server
            if remote == nil { remote = try await store.fetch([cloudId], keys: ["revision", "deleted"])[cloudId] }
            guard let remote, remote.int("deleted") == 0 else { return .conflict(remote: -1) }
            return .conflict(remote: remote.int("revision"))
        case .quotaExceeded:
            return .full(used: cache.sizes.values.reduce(0, +), quota: 0, message: ICloudFull().errorDescription ?? "")
        case .failed(let error):
            throw error
        case nil:
            throw CKError(.internalError)
        }
    }

    func audio(_ cloudId: String, revision: Int, sha: String) async throws -> URL {
        let key = try await key()
        // 雲端換了錄音：這次的不是要的那份，下一輪照新的來
        guard let record = try await store.fetch([cloudId], keys: ["audio", "audioSha"])[cloudId], record["audioSha"] as? String == sha,
              let asset = record["audio"] as? CKAsset, let file = asset.fileURL else { throw RecordsRemoteNotReady() }
        let destination = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-icloud-\(UUID().uuidString).m4a")
        // AES-GCM 解得開就是上傳的那一份、沒有壞（D237），不再比 sha：2026-12-02 以前，這台自己上傳過的錄音會被當成「別的帳號下載來的那份」
        // 沿用，原始檔配上壓縮檔的 sha 傳上去（design §124.7）；比 sha 的話那幾場在別台永遠下載不了
        try await Task.detached { try RecordCrypto.open(file, to: destination, key: key) }.value   // 錄音有幾十 MB，不在主執行緒解
        return destination
    }

    /// 用了多少：拉變更時記的每場大小；這次開 app 還沒從頭拉過就先掃一次（只拿大小）
    func usage() async -> CloudRecords.Usage? {
        if !cache.complete {
            var token: Data?
            var sizes: [String: Int64] = [:]
            repeat {
                guard let page = try? await store.changes(since: token, keys: ["deleted", "contentBytes", "audioBytes"]) else { return nil }
                for record in page.records where record.recordType == Self.meetingType {
                    sizes[record.recordID.recordName] = record.int("deleted") != 0 ? nil : Int64(record.int("contentBytes") + record.int("audioBytes"))
                }
                token = page.token
                if !page.more { break }
            } while true
            cache.sizes = sizes
            cache.complete = true
        }
        return CloudRecords.Usage(count: cache.sizes.count, used: cache.sizes.values.reduce(0, +), quota: nil)
    }

    /// 墓碑：拿掉內容、錄音、meta
    private static func clearContent(_ record: CKRecord) {
        for field in ["content", "contentBytes", "audio", "audioSha", "audioBytes", "audioChannels"] { record[field] = nil }
        record.encryptedValues["meta"] = nil
    }
}

/// 這次開 app 的金鑰、每場的大小（ICloudSync 留著，CloudKitRecordsRemote 每次用同一份）
@MainActor
final class CloudKitCache {
    var key: SymmetricKey?
    var sizes: [String: Int64] = [:]
    /// sizes 是從頭拉過的完整一份
    var complete = false
}

extension CKRecord {
    /// 整數欄位（沒有是 0）
    func int(_ field: String) -> Int { (self[field] as? NSNumber)?.intValue ?? 0 }
}
