import Foundation

/// iCloud 雲碟（或任何同步資料夾）當雲端紀錄的遠端（R147、design §124.2、D236）：
///
///     <資料夾>/shiyin-sync.json        {"format": 1, "id": "<uuid>"}
///     <資料夾>/folders.json            {"revision", "folders"}
///     <資料夾>/meetings/<雲端 id>/record.json、content-<sha>.shiyin、audio-<sha>.m4a
///
/// 讀寫都經過 NSFileCoordinator（iCloud 雲碟的檔案可能還在雲上，協調的讀會先下載）。先寫內容、錄音，最後寫 record.json；
/// 另一台看到新的 record.json 但內容還沒傳到時丟 RecordsRemoteNotReady，下一輪再來
@MainActor
struct FolderRecordsRemote: RecordsRemote {
    let root: URL

    nonisolated static let format = 1

    // MARK: 資料夾的 id

    /// shiyin-sync.json 的 id；create 時沒有就建一個（第一台）
    nonisolated static func marker(_ root: URL, create: Bool = false) throws -> String {
        let url = root.appendingPathComponent("shiyin-sync.json")
        if let data = try Store.read(url), let o = try? JSONSerialization.jsonObject(with: data) as? [String: Any], let id = o["id"] as? String {
            return id
        }
        guard create else { throw CocoaError(.fileReadNoSuchFile) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let id = UUID().uuidString.lowercased()
        try Store.write(try JSONSerialization.data(withJSONObject: ["format": format, "id": id], options: [.sortedKeys]), to: url)
        return id
    }

    // MARK: RecordsRemote

    func prepare() async {}

    func noSpace() -> Int64? { nil }

    func deleteAll() async throws {
        let root = root
        try await Self.io {
            // 每場留一個 purged 的墓碑：別台照「雲端整個清掉」處理（會議留著、停止同步），不會當成這台刪了
            for id in try Store.meetingIds(root) {
                let dir = Store.meetingDir(root, id)
                let revision = (try? Store.record(dir))?.revision ?? 0
                try Store.writeRecord(["id": id, "revision": revision + 1, "deleted": true, "purged": true, "updatedAt": Clock.now(), "device": Store.device], in: dir)
                try Store.removeExtras(dir, keeping: [])
            }
            try Store.write(try JSONSerialization.data(withJSONObject: ["revision": 0, "folders": []]), to: root.appendingPathComponent("folders.json"))
        }
    }

    func delete(_ cloudId: String, base: Int) async throws {
        let root = root
        try await Self.io {
            let dir = Store.meetingDir(root, cloudId)
            // 不在了、別台又改了（版本對不上）：同伺服器的 404、409，下一輪拉下來當成新的一場
            guard let current = try Store.record(dir), current.revision == base, !current.deleted else { return }
            try Store.writeRecord(["id": cloudId, "revision": base + 1, "deleted": true, "updatedAt": Clock.now(), "device": Store.device], in: dir)
            try Store.removeExtras(dir, keeping: [])
        }
    }

    func folders() async throws -> (revision: Int, folders: [RecordFolder]) {
        let root = root
        return try await Self.io {
            guard let data = try Store.read(root.appendingPathComponent("folders.json")) else { return (0, []) }
            struct Stored: Decodable { var revision: Int; var folders: [RecordFolder] }
            let stored = try JSONDecoder().decode(Stored.self, from: data)
            return (stored.revision, stored.folders)
        }
    }

    func putFolders(_ folders: [RecordFolder], base: Int) async throws -> Int? {
        let root = root
        return try await Self.io {
            let url = root.appendingPathComponent("folders.json")
            let current = (try Store.read(url)).flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] }?["revision"] as? Int ?? 0
            guard current == base else { return nil }
            let body: [String: Any] = ["revision": base + 1, "folders": folders.map { ["id": $0.id, "name": $0.name, "order": $0.order] }]
            try Store.write(try JSONSerialization.data(withJSONObject: body, options: [.sortedKeys]), to: url)
            return base + 1
        }
    }

    /// 每次掃全部的 record.json（每場一個小檔）；套用時看版本略過舊的，游標不用
    func changes(since cursor: String) async throws -> (records: [RemoteRecord], next: String, more: Bool) {
        let root = root
        // [String: Any] 不能從背景帶回來：每場先轉成 JSON 的 Data
        let raw: [Data] = try await Self.io {
            try Store.meetingIds(root).compactMap { id -> Data? in
                // 一場讀不到（還在雲上、壞掉）就先略過這場，其他照讀
                guard let record = try? Store.record(Store.meetingDir(root, id)) else { return nil }
                return try? JSONSerialization.data(withJSONObject: record.json)
            }
        }
        return (raw.compactMap { RemoteRecord(try? JSONSerialization.jsonObject(with: $0)) }, "folder", false)
    }

    func content(_ cloudId: String, revision: Int) async throws -> URL {
        let root = root
        return try await Self.io {
            let dir = Store.meetingDir(root, cloudId)
            guard let record = try Store.record(dir), let name = (record.json["content"] as? [String: Any])?["file"] as? String
            else { throw RecordsRemoteNotReady() }
            return try Store.copyOut(dir.appendingPathComponent(name))
        }
    }

    func put(_ cloudId: String, base: Int, meta: [String: Any], content: URL, audio: RecordAudio) async throws -> RecordPutResult {
        let root = root
        let newAudio: CloudAudio.Encoded? = if case .file(let encoded) = audio { encoded } else { nil }
        let keepAudio = if case .keep = audio { true } else { false }
        // [String: Any] 不能跨到背景：先轉成 JSON
        let metaData = try JSONSerialization.data(withJSONObject: meta)
        return try await Self.io {
            let dir = Store.meetingDir(root, cloudId)
            let current = try Store.record(dir)
            if let current {
                // 別台先改了、刪了：同伺服器的 409
                guard current.revision == base, !current.deleted else { return .conflict(remote: current.deleted ? -1 : current.revision) }
            } else if base != 0 {
                return .conflict(remote: -1)   // 遠端整個沒了（資料夾被清掉）
            }
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
            let contentSha = try CloudAudio.sha256(content)
            let contentBytes = Int64((try content.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
            let contentName = "content-\(contentSha.prefix(12)).shiyin"
            try Store.copyIn(content, to: dir.appendingPathComponent(contentName))
            var audioEntry: [String: Any]?
            if let newAudio {
                let name = "audio-\(newAudio.sha256.prefix(12)).m4a"
                try Store.copyIn(newAudio.url, to: dir.appendingPathComponent(name))
                audioEntry = ["file": name, "sha256": newAudio.sha256, "bytes": newAudio.bytes, "channels": newAudio.channels]
            } else if keepAudio {
                audioEntry = current?.json["audio"] as? [String: Any]
            }
            let record: [String: Any] = [
                "id": cloudId, "revision": base + 1, "deleted": false,
                "meta": (try? JSONSerialization.jsonObject(with: metaData)) ?? [:],
                "content": ["file": contentName, "sha256": contentSha, "bytes": contentBytes],
                "audio": audioEntry ?? NSNull(), "updatedAt": Clock.now(), "device": Store.device,
            ]
            try Store.writeRecord(record, in: dir)
            try Store.removeExtras(dir, keeping: [contentName, audioEntry?["file"] as? String].compactMap { $0 })
            return .done(revision: base + 1)
        }
    }

    func audio(_ cloudId: String, revision: Int, sha: String) async throws -> URL {
        let root = root
        return try await Self.io {
            let dir = Store.meetingDir(root, cloudId)
            // record.json 換了錄音：這次的不是要的那份，下一輪照新的來
            guard let record = try Store.record(dir), let audio = record.json["audio"] as? [String: Any],
                  audio["sha256"] as? String == sha, let name = audio["file"] as? String else { throw RecordsRemoteNotReady() }
            let file = try Store.copyOut(dir.appendingPathComponent(name))
            guard try CloudAudio.sha256(file) == sha else {
                try? FileManager.default.removeItem(at: file)
                throw RecordsRemoteNotReady()   // 還沒傳完整
            }
            return file
        }
    }

    func usage() async -> CloudRecords.Usage? {
        let root = root
        return try? await Self.io {
            var (count, used) = (0, Int64(0))
            for id in try Store.meetingIds(root) {
                guard let record = try? Store.record(Store.meetingDir(root, id)), !record.deleted else { continue }
                count += 1
                used += ((record.json["content"] as? [String: Any])?["bytes"] as? NSNumber)?.int64Value ?? 0
                used += ((record.json["audio"] as? [String: Any])?["bytes"] as? NSNumber)?.int64Value ?? 0
            }
            return CloudRecords.Usage(count: count, used: used, quota: nil)
        }
    }

    /// 檔案的工作放到背景（NSFileCoordinator 會等 iCloud 下載）
    nonisolated private static func io<T: Sendable>(_ work: @escaping @Sendable () throws -> T) async throws -> T {
        try await Task.detached(priority: .utility) { try work() }.value
    }

    // MARK: - 檔案

    enum Store {
        struct Record {
            var json: [String: Any]
            var revision: Int { json["revision"] as? Int ?? 0 }
            var deleted: Bool { json["deleted"] as? Bool ?? false }
            var updatedAt: String { json["updatedAt"] as? String ?? "" }
        }

        static var device: String {
            #if os(iOS)
            "iPhone"   // l10n-skip
            #else
            Host.current().localizedName ?? "Mac"   // l10n-skip
            #endif
        }

        static func meetingDir(_ root: URL, _ id: String) -> URL {
            root.appendingPathComponent("meetings", isDirectory: true).appendingPathComponent(id, isDirectory: true)
        }

        /// meetings/ 底下每場的資料夾（雲端 id）
        static func meetingIds(_ root: URL) throws -> [String] {
            let dir = root.appendingPathComponent("meetings", isDirectory: true)
            guard FileManager.default.fileExists(atPath: dir.path) else { return [] }
            return try FileManager.default.contentsOfDirectory(atPath: dir.path).filter { !$0.hasPrefix(".") }
        }

        /// 一場的 record.json；iCloud 留下的衝突版本（兩台幾秒內同時寫）留版本大的、一樣大留晚寫的（D236）
        static func record(_ dir: URL) throws -> Record? {
            let url = dir.appendingPathComponent("record.json")
            guard let data = try read(url), let json = try JSONSerialization.jsonObject(with: data) as? [String: Any] else { return nil }
            var best = Record(json: json)
            let conflicts = NSFileVersion.unresolvedConflictVersionsOfItem(at: url) ?? []
            guard !conflicts.isEmpty else { return best }
            var winner: NSFileVersion?
            for version in conflicts {
                guard let data = try? Data(contentsOf: version.url),
                      let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { continue }
                let candidate = Record(json: json)
                if (candidate.revision, candidate.updatedAt) > (best.revision, best.updatedAt) { (best, winner) = (candidate, version) }
            }
            var failure: Error?
            NSFileCoordinator().coordinate(writingItemAt: url, options: .forReplacing, error: nil) { target in
                do {
                    if let winner { try winner.replaceItem(at: target, options: []) }
                    for version in conflicts { version.isResolved = true }
                    try NSFileVersion.removeOtherVersionsOfItem(at: target)
                } catch { failure = error }
            }
            if let failure { log.error("record conflict cleanup failed: \(failure.logSummary, privacy: .public)") }
            return best
        }

        static func writeRecord(_ record: [String: Any], in dir: URL) throws {
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
            try write(try JSONSerialization.data(withJSONObject: record, options: [.sortedKeys]), to: dir.appendingPathComponent("record.json"))
        }

        /// 協調的讀：還在雲上的檔案會先下載；檔案不在是 nil
        static func read(_ url: URL) throws -> Data? {
            requestDownload(url)
            var result: Data?, failure: Error?, coordinatorError: NSError?
            NSFileCoordinator().coordinate(readingItemAt: url, options: [], error: &coordinatorError) { target in
                guard FileManager.default.fileExists(atPath: target.path) else { return }
                do { result = try Data(contentsOf: target) } catch { failure = error }
            }
            if let failure { throw failure }
            if let coordinatorError, coordinatorError.code != NSFileReadNoSuchFileError { throw coordinatorError }
            return result
        }

        static func write(_ data: Data, to url: URL) throws {
            var failure: Error?, coordinatorError: NSError?
            NSFileCoordinator().coordinate(writingItemAt: url, options: .forReplacing, error: &coordinatorError) { target in
                do { try data.write(to: target, options: .atomic) } catch { failure = error }
            }
            if let error = failure ?? coordinatorError { throw error }
        }

        /// 這台的檔放進資料夾（已經有同名的就不重寫：檔名帶 sha，同名就是同一份）
        static func copyIn(_ source: URL, to url: URL) throws {
            guard !FileManager.default.fileExists(atPath: url.path) else { return }
            var failure: Error?, coordinatorError: NSError?
            NSFileCoordinator().coordinate(writingItemAt: url, options: .forReplacing, error: &coordinatorError) { target in
                do { try FileManager.default.copyItem(at: source, to: target) } catch { failure = error }
            }
            if let error = failure ?? coordinatorError { throw error }
        }

        /// 資料夾裡的檔複製到暫存檔（還在雲上的先下載）；不在丟 RecordsRemoteNotReady
        static func copyOut(_ url: URL) throws -> URL {
            requestDownload(url)
            let temp = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-folder-\(UUID().uuidString)")
            var failure: Error?, coordinatorError: NSError?, found = false
            NSFileCoordinator().coordinate(readingItemAt: url, options: [], error: &coordinatorError) { target in
                guard FileManager.default.fileExists(atPath: target.path) else { return }
                found = true
                do { try FileManager.default.copyItem(at: target, to: temp) } catch { failure = error }
            }
            if let failure { throw failure }
            guard found, coordinatorError == nil else { throw RecordsRemoteNotReady() }
            return temp
        }

        /// 一場的資料夾裡除了 record.json 和 keeping 以外的檔（舊版本的內容、錄音）刪掉
        static func removeExtras(_ dir: URL, keeping: [String]) throws {
            let keep = Set(keeping + ["record.json"])
            for name in (try? FileManager.default.contentsOfDirectory(atPath: dir.path)) ?? [] where !keep.contains(name) && !name.hasPrefix(".") {
                let url = dir.appendingPathComponent(name)
                NSFileCoordinator().coordinate(writingItemAt: url, options: .forDeleting, error: nil) { target in
                    try? FileManager.default.removeItem(at: target)
                }
            }
        }

        /// iCloud 雲碟上還沒下載的檔（舊系統是「.名稱.icloud」的佔位檔）：先叫系統下載
        private static func requestDownload(_ url: URL) {
            let placeholder = url.deletingLastPathComponent().appendingPathComponent(".\(url.lastPathComponent).icloud")
            if !FileManager.default.fileExists(atPath: url.path), FileManager.default.fileExists(atPath: placeholder.path) {
                try? FileManager.default.startDownloadingUbiquitousItem(at: url)
            }
        }
    }
}
