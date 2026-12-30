import Foundation

/// 雲端紀錄的「遠端」（design §124.1）：登入的伺服器（§117）或使用者的 iCloud（§124、D236）。
/// 同步的流程、衝突、資料庫在 CloudRecords，這裡只管把東西放上去、拿下來
@MainActor
protocol RecordsRemote {
    /// 一輪開始前（伺服器：重拿帳號資料，看方案的空間）
    func prepare() async
    /// 推之前：方案沒有空間（拾音雲端的方案上限是 0）就不打包，回目前用了多少
    func noSpace() -> Int64?
    /// 刪掉遠端的全部（這台的不刪）
    func deleteAll() async throws
    /// 刪掉一場：base 是這台知道的版本；別台又改了（衝突）、已經不在也算處理完
    func delete(_ cloudId: String, base: Int) async throws
    /// 資料夾的清單和版本（遠端整份沒了是版本 0）
    func folders() async throws -> (revision: Int, folders: [RecordFolder])
    /// 推資料夾：版本對不上（別台先改了）回 nil，下一輪先拉再推
    func putFolders(_ folders: [RecordFolder], base: Int) async throws -> Int?
    /// 別台的變更：cursor 之後的（套用時看版本略過自己推的、套用過的）
    func changes(since cursor: String) async throws -> (records: [RemoteRecord], next: String, more: Bool)
    /// 一場的內容封包（不含錄音），下載到暫存檔
    func content(_ cloudId: String, revision: Int) async throws -> URL
    /// 推一場。sharedFolder：所在的資料夾是共用的（design §126.1，明碼欄位，只有伺服器用；iCloud 不管）
    func put(_ cloudId: String, base: Int, meta: [String: Any], content: URL, audio: RecordAudio, sharedFolder: String?) async throws -> RecordPutResult
    /// 一場的錄音，下載到暫存檔（sha256 對不上算失敗）
    func audio(_ cloudId: String, revision: Int, sha: String) async throws -> URL
    /// 用了多少（設定頁顯示）
    func usage() async -> CloudRecords.Usage?
}

extension RecordsRemote {
    /// 不在共用資料夾的一場
    func put(_ cloudId: String, base: Int, meta: [String: Any], content: URL, audio: RecordAudio) async throws -> RecordPutResult {
        try await put(cloudId, base: base, meta: meta, content: content, audio: audio, sharedFolder: nil)
    }
}

/// 雲端紀錄的資料夾（名稱、順序同步，§117.5）。parent：上層的雲端 id，第一層是 ""（design §128.4）；
/// nil（沒有這個欄位）＝舊版的拾音推的，不知道層次，拉到時本機的層次不動
struct RecordFolder: Codable, Equatable {
    var id: String
    var name: String
    var order: Int
    var parent: String? = nil
}

/// 推一場時的錄音：沒有、沿用遠端的、換一個新的
enum RecordAudio {
    case none
    case keep
    case file(CloudAudio.Encoded)
}

enum RecordPutResult {
    case done(revision: Int)
    /// 別台先改了：遠端的版本（被刪掉的是 -1）
    case conflict(remote: Int)
    /// 空間滿了
    case full(used: Int64, quota: Int64, message: String)
}

/// 遠端的一場（§117.3）
struct RemoteRecord {
    var id: String
    var revision: Int
    var deleted: Bool
    var meta: [String: Any]
    var audioSha: String?
    /// 整個清掉的（別台按了「刪除雲端上的紀錄」、管理者刪除）：這台的留著，只停止同步
    var purged: Bool

    init?(_ value: Any?) {
        guard let o = value as? [String: Any], let id = o["id"] as? String, let revision = o["revision"] as? Int else { return nil }
        self.id = id
        self.revision = revision
        deleted = o["deleted"] as? Bool ?? false
        meta = o["meta"] as? [String: Any] ?? [:]
        audioSha = (o["audio"] as? [String: Any])?["sha256"] as? String
        purged = o["purged"] as? Bool ?? false
    }
}

/// 遠端的這一筆暫時拿不到（剛好在換錄音、內容，別台剛好又存了一版）：這一筆這一輪略過、不算失敗，下一輪再來
struct RecordsRemoteNotReady: Error {}

// MARK: - 登入的伺服器（§117，原本 CloudRecords 裡的呼叫搬過來，行為不變）

@MainActor
struct ServerRecordsRemote: RecordsRemote {
    /// 這一輪開始時的登入：中途換了帳號，剩下的請求不送（不會把 A 的會議傳到 B 的帳號）；nil 是不檢查
    var login: Int?
    private var server: EnterpriseServer { .shared }

    private func call(_ method: String, _ path: String, json: Any? = nil, body: Data? = nil, headers: [String: String] = [:],
                      timeout: TimeInterval = 60) async throws -> (Data, HTTPURLResponse) {
        try await server.call(method, path, json: json, body: body, headers: headers, timeout: timeout, expireOnForbidden: false, login: login)
    }

    func prepare() async {
        // 拾音雲端：方案有沒有空間、到期日跟著帳號資料（30 秒內不重拿）
        await server.refreshCloudAccount()
    }

    func noSpace() -> Int64? {
        // 拾音雲端的方案沒有空間（R144.10）：不打包、不轉錄音就知道傳不上去；升級後帳號資料的上限變了，下一輪接著傳
        guard server.kind == .cloud, let records = server.cloudAccount?.records, records.limit == 0 else { return nil }
        return Int64(records.used)
    }

    func deleteAll() async throws {
        let (data, response) = try await call("DELETE", "api/v1/records?confirm=all")
        guard response.statusCode == 200 else { throw EnterpriseServer.failure(data, response) }
    }

    func delete(_ cloudId: String, base: Int) async throws {
        let (data, response) = try await call("DELETE", "api/v1/records/\(cloudId)?baseRevision=\(base)")
        // 409：刪之前別台又改了，下一輪拉下來當成新的一場（不默默丟掉別台的修改）
        guard [200, 404, 409].contains(response.statusCode) else { throw EnterpriseServer.failure(data, response) }
    }

    func folders() async throws -> (revision: Int, folders: [RecordFolder]) {
        let (data, response) = try await call("GET", "api/v1/records/folders")
        guard response.statusCode == 200 else { throw EnterpriseServer.failure(data, response) }
        struct Reply: Decodable { var revision: Int; var folders: [RecordFolder] }
        let reply = try JSONDecoder().decode(Reply.self, from: data)
        return (reply.revision, reply.folders)
    }

    func putFolders(_ folders: [RecordFolder], base: Int) async throws -> Int? {
        let body: [String: Any] = ["baseRevision": base, "folders": folders.map { folder -> [String: Any] in
            var item: [String: Any] = ["id": folder.id, "name": folder.name, "order": folder.order]
            if let parent = folder.parent { item["parent"] = parent }
            return item
        }]
        let (data, response) = try await call("PUT", "api/v1/records/folders", json: body)
        if response.statusCode == 409 { return nil }
        guard response.statusCode == 200, let revision = (try? JSONSerialization.jsonObject(with: data) as? [String: Any])?["revision"] as? Int
        else { throw EnterpriseServer.failure(data, response) }
        return revision
    }

    func changes(since cursor: String) async throws -> (records: [RemoteRecord], next: String, more: Bool) {
        let (data, response) = try await call("GET", "api/v1/records/changes?since=\(cursor)")
        guard response.statusCode == 200, let reply = try JSONSerialization.jsonObject(with: data) as? [String: Any],
              let next = reply["cursor"] as? String else { throw EnterpriseServer.failure(data, response) }
        return ((reply["records"] as? [Any] ?? []).compactMap(RemoteRecord.init), next, (reply["more"] as? Bool) == true)
    }

    func content(_ cloudId: String, revision: Int) async throws -> URL {
        try await download("api/v1/records/\(cloudId)/content", revision: revision)
    }

    func put(_ cloudId: String, base: Int, meta: [String: Any], content: URL, audio: RecordAudio, sharedFolder: String?) async throws -> RecordPutResult {
        let contentSha = try await Task.detached { try CloudAudio.sha256(content) }.value
        let contentBytes = Int64((try content.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
        let audioBody: Any = switch audio {
        case .none: NSNull()
        case .keep: "keep"
        case .file(let encoded): ["bytes": encoded.bytes, "sha256": encoded.sha256, "channels": encoded.channels] as [String: Any]
        }
        var body: [String: Any] = [
            "baseRevision": base, "meta": meta, "content": ["bytes": contentBytes, "sha256": contentSha], "audio": audioBody,
        ]
        // 共用資料夾（design §126.1）：明碼的 sharedFolder，伺服器靠它決定誰讀得到；不在共用資料夾時不帶（伺服器清掉）
        if let sharedFolder { body["sharedFolder"] = sharedFolder }
        let (data, response) = try await call("PUT", "api/v1/records/\(cloudId)", json: body, timeout: 120)
        let reply = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
        switch response.statusCode {
        case 200:
            return .done(revision: reply["revision"] as? Int ?? base + 1)
        case 202:
            guard let token = reply["pending"] as? String else { throw EnterpriseServer.Failure.badResponse }
            var revision: Int?
            for part in reply["uploads"] as? [String] ?? [] {
                let file: URL? = part == "audio" ? { if case .file(let encoded) = audio { encoded.url } else { nil } }() : content
                guard let file else { throw EnterpriseServer.Failure.badResponse }
                if let done = try await upload(cloudId: cloudId, token: token, part: part, file: file) { revision = done }
            }
            guard let revision else { throw EnterpriseServer.Failure.badResponse }
            return .done(revision: revision)
        case 409:
            return .conflict(remote: reply["deleted"] as? Bool == true ? -1 : reply["revision"] as? Int ?? 0)
        case 413:
            return .full(used: (reply["usedBytes"] as? NSNumber)?.int64Value ?? 0, quota: (reply["quotaBytes"] as? NSNumber)?.int64Value ?? 0,
                         message: reply["message"] as? String ?? "")
        default:
            throw EnterpriseServer.failure(data, response)
        }
    }

    func audio(_ cloudId: String, revision: Int, sha: String) async throws -> URL {
        try await download("api/v1/records/\(cloudId)/audio", revision: revision, expectedSha: sha)
    }

    func usage() async -> CloudRecords.Usage? {
        guard let (data, response) = try? await call("GET", "api/v1/records/usage"), response.statusCode == 200,
              let o = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return nil }
        return CloudRecords.Usage(count: o["count"] as? Int ?? 0, used: (o["usedBytes"] as? NSNumber)?.int64Value ?? 0,
                                  quota: (o["quotaBytes"] as? NSNumber)?.int64Value)
    }

    /// 傳一個檔（8 MB 一塊，從伺服器收到的地方接著傳）；最後一塊收齊時伺服器回新的版本（衝突時這場記成衝突、回 nil）
    private func upload(cloudId: String, token: String, part: String, file: URL) async throws -> Int? {
        let bytes = Int64((try file.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
        let handle = try FileHandle(forReadingFrom: file)
        defer { try? handle.close() }
        var offset: Int64 = 0, stalled = 0
        while true {
            try Task.checkCancellation()
            try handle.seek(toOffset: UInt64(offset))
            let chunk = try handle.read(upToCount: EnterpriseShares.chunkSize) ?? Data()
            let (data, response) = try await call("PATCH", "api/v1/records/\(cloudId)/uploads/\(token)/\(part)", body: chunk, headers: [
                "Upload-Offset": String(offset), "Content-Type": EnterpriseServer.chunkType,
            ], timeout: 300)
            let before = offset
            switch response.statusCode {
            case 200:
                let reply = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
                return reply?["revision"] as? Int
            case 204:
                offset = EnterpriseShares.offset(response, bytes: bytes) ?? offset + Int64(chunk.count)
                if offset >= bytes { return nil }   // 這個檔好了，還要等另一個
            case 409 where ((try? JSONSerialization.jsonObject(with: data)) as? [String: Any])?["kind"] as? String == "offset":
                offset = EnterpriseShares.offset(response, bytes: bytes) ?? 0
            default:
                throw EnterpriseServer.failure(data, response)
            }
            stalled = offset > before ? 0 : stalled + 1
            if stalled >= 3 {
                throw EnterpriseServer.Failure.server(kind: "upload_stalled", message: EnterpriseServer.named(String(localized: "會議一直沒辦法完整傳到企業伺服器"),
                                                                                                              cloud: String(localized: "會議上傳沒有完成，請稍後再試")))
            }
        }
    }

    /// 下載到暫存檔（8 MB 一段，用 Range；中途換了版本從頭來）
    private func download(_ path: String, revision: Int, expectedSha: String? = nil) async throws -> URL {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-cloud-\(UUID().uuidString)")
        FileManager.default.createFile(atPath: file.path, contents: nil)
        let handle = try FileHandle(forWritingTo: file)
        var finished = false
        defer {
            try? handle.close()
            if !finished { try? FileManager.default.removeItem(at: file) }   // 斷線、取消、換了版本：不留半個檔
        }
        var offset: Int64 = 0
        while true {
            try Task.checkCancellation()
            let end = offset + Int64(EnterpriseShares.chunkSize) - 1
            let (data, response) = try await call("GET", "\(path)?revision=\(revision)", headers: ["Range": "bytes=\(offset)-\(end)"],
                                                         timeout: 300)
            if response.statusCode == 409 { throw RecordsRemoteNotReady() }   // 別台剛好又存了一版：下一輪先拉下來
            guard response.statusCode == 200 || response.statusCode == 206 else { throw EnterpriseServer.failure(data, response) }
            try handle.write(contentsOf: data)
            offset += Int64(data.count)
            // 總長度在 Content-Range 的斜線後面；200 是整個檔
            let total = response.statusCode == 200 ? offset
                : response.value(forHTTPHeaderField: "Content-Range").flatMap { $0.split(separator: "/").last.flatMap { Int64($0) } } ?? offset
            if offset >= total || data.isEmpty { break }
        }
        try handle.close()
        if let expectedSha, try await Task.detached(operation: { try CloudAudio.sha256(file) }).value != expectedSha {
            throw EnterpriseServer.Failure.server(kind: "bad_download", message: String(localized: "下載的檔案不完整"))
        }
        finished = true
        return file
    }
}
