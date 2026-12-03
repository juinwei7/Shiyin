import CloudKit
import CryptoKit
import Foundation

/// iCloud 同步（R147、design §124.2）：使用者私人資料庫裡拾音那個 zone 的存取。
/// CloudKitRecordsRemote 只透過這個協定碰 CloudKit：測試接記憶體裡的假的（FakeCloudKitStore）
protocol CloudKitStore: Sendable {
    /// 抓幾筆（keys 是 nil 抓全部的欄位）；沒有的不在結果裡
    func fetch(_ names: [String], keys: [String]?) async throws -> [String: CKRecord]
    /// 存（ifServerRecordUnchanged：抓回來之後別台先存了是衝突）；每筆的結果
    func save(_ records: [CKRecord]) async throws -> [String: CloudKitSaveOutcome]
    /// 改過的欄位直接蓋掉，不看別台（整個清掉的墓碑）
    func overwrite(_ records: [CKRecord]) async throws
    func delete(_ names: [String]) async throws
    /// token 之後改過的 record（nil 從頭）、新的 token、還有沒有下一批、這一批是不是從頭拿的（token 太舊時 CloudKit 會從頭來）
    func changes(since token: Data?, keys: [String]?) async throws -> (records: [CKRecord], token: Data?, more: Bool, fromStart: Bool)
    func newRecord(type: String, name: String) -> CKRecord
}

enum CloudKitSaveOutcome {
    case saved
    /// 別台先存了：伺服器上的那份（拿得到的話）
    case conflict(CKRecord?)
    /// iCloud 的空間不夠
    case quotaExceeded
    case failed(Error)
}

/// 真的 CloudKit：容器的私人資料庫、一個自訂的 zone（第一次用時建）
struct CloudKitDatabaseStore: CloudKitStore {
    let database: CKDatabase
    let zoneID: CKRecordZone.ID

    private func id(_ name: String) -> CKRecord.ID { CKRecord.ID(recordName: name, zoneID: zoneID) }

    func newRecord(type: String, name: String) -> CKRecord { CKRecord(recordType: type, recordID: id(name)) }

    /// zone、通知（每次開 app 確認一次，已經有了也沒關係）
    func prepare() async throws {
        _ = try await database.modifyRecordZones(saving: [CKRecordZone(zoneID: zoneID)], deleting: [])
        let subscription = CKRecordZoneSubscription(zoneID: zoneID, subscriptionID: "shiyin-\(zoneID.zoneName)")
        let info = CKSubscription.NotificationInfo()
        info.shouldSendContentAvailable = true   // 不顯示，只叫 app 拉（design §124.3）
        subscription.notificationInfo = info
        _ = try await database.modifySubscriptions(saving: [subscription], deleting: [])
    }

    func fetch(_ names: [String], keys: [String]?) async throws -> [String: CKRecord] {
        guard !names.isEmpty else { return [:] }
        let results: [CKRecord.ID: Result<CKRecord, Error>]
        do {
            results = try await database.records(for: names.map(id), desiredKeys: keys)
        } catch let error as CKError where error.code == .zoneNotFound {
            return [:]
        }
        var found: [String: CKRecord] = [:]
        for (recordID, result) in results {
            switch result {
            case .success(let record): found[recordID.recordName] = record
            case .failure(let error as CKError) where error.code == .unknownItem || error.code == .zoneNotFound: continue
            case .failure(let error): throw error
            }
        }
        return found
    }

    func save(_ records: [CKRecord]) async throws -> [String: CloudKitSaveOutcome] {
        guard !records.isEmpty else { return [:] }
        let results: [CKRecord.ID: Result<CKRecord, Error>]
        do {
            results = try await database.modifyRecords(saving: records, deleting: [], savePolicy: .ifServerRecordUnchanged, atomically: false).saveResults
        } catch let error as CKError where error.code == .quotaExceeded {
            return Dictionary(uniqueKeysWithValues: records.map { ($0.recordID.recordName, CloudKitSaveOutcome.quotaExceeded) })
        }
        var outcomes: [String: CloudKitSaveOutcome] = [:]
        for (recordID, result) in results {
            switch result {
            case .success: outcomes[recordID.recordName] = .saved
            case .failure(let error as CKError) where error.code == .serverRecordChanged: outcomes[recordID.recordName] = .conflict(error.serverRecord)
            case .failure(let error as CKError) where error.code == .quotaExceeded: outcomes[recordID.recordName] = .quotaExceeded
            case .failure(let error): outcomes[recordID.recordName] = .failed(error)
            }
        }
        return outcomes
    }

    func overwrite(_ records: [CKRecord]) async throws {
        // 一次最多 400 筆（CloudKit 的上限），分批
        for start in stride(from: 0, to: records.count, by: 200) {
            let batch = Array(records[start..<min(start + 200, records.count)])
            let results = try await database.modifyRecords(saving: batch, deleting: [], savePolicy: .changedKeys, atomically: false).saveResults
            for result in results.values { _ = try result.get() }
        }
    }

    func delete(_ names: [String]) async throws {
        guard !names.isEmpty else { return }
        let results = try await database.modifyRecords(saving: [], deleting: names.map(id), savePolicy: .changedKeys, atomically: false).deleteResults
        for result in results.values {
            if case .failure(let error as CKError) = result, error.code == .unknownItem { continue }
            _ = try result.get()
        }
    }

    /// fromStart：這一頁是從頭拿的（沒給 token，或 token 太舊、CloudKit 要從頭來）：呼叫的人照從頭處理（例如清掉記的每場大小）
    func changes(since token: Data?, keys: [String]?) async throws -> (records: [CKRecord], token: Data?, more: Bool, fromStart: Bool) {
        let serverToken = token.flatMap { try? NSKeyedUnarchiver.unarchivedObject(ofClass: CKServerChangeToken.self, from: $0) }
        do {
            let reply = try await database.recordZoneChanges(inZoneWith: zoneID, since: serverToken, desiredKeys: keys, resultsLimit: 200)
            let records = reply.modificationResultsByID.values.compactMap { try? $0.get().record }
            let next = try NSKeyedArchiver.archivedData(withRootObject: reply.changeToken, requiringSecureCoding: true)
            return (records, next, reply.moreComing, serverToken == nil)
        } catch let error as CKError where error.code == .changeTokenExpired && serverToken != nil {
            return try await changes(since: nil, keys: keys)   // 太久沒拉：從頭拿，套用時看版本略過
        } catch let error as CKError where error.code == .zoneNotFound {
            return ([], token, false, serverToken == nil)   // 還沒有人用過（prepare 會建）
        }
    }

    #if DEBUG
    /// shiyinctl icloud resetzone：刪掉整個 zone（測試用的 zone 測完清掉，design §124.6）
    func deleteZone() async throws {
        _ = try await database.modifyRecordZones(saving: [], deleting: [zoneID])
    }
    #endif
}

/// 內容封包、錄音在裝置上加密再上傳（D237）：AES-GCM，金鑰在 CloudKit 的加密欄位。
/// 檔案格式：「SYE1」＋ nonce、密文、tag（CryptoKit 的 combined）
enum RecordCrypto {
    private static let magic = Data("SYE1".utf8)

    struct BadFile: LocalizedError {
        var errorDescription: String? { String(localized: "iCloud 裡的檔案解不開（加密的金鑰對不上）") }
    }

    static func seal(_ source: URL, to destination: URL, key: SymmetricKey) throws {
        let box = try AES.GCM.seal(try Data(contentsOf: source), using: key)
        guard let combined = box.combined else { throw BadFile() }
        try (magic + combined).write(to: destination)
    }

    static func open(_ source: URL, to destination: URL, key: SymmetricKey) throws {
        let data = try Data(contentsOf: source)
        guard data.prefix(magic.count) == magic else { throw BadFile() }
        do {
            let box = try AES.GCM.SealedBox(combined: data.dropFirst(magic.count))
            try AES.GCM.open(box, using: key).write(to: destination)
        } catch is CryptoKitError {
            throw BadFile()
        }
    }
}
