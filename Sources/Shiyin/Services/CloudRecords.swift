import Foundation




/// 雲端紀錄（R144、design §117）：登入的帳號（公司的伺服器、拾音雲端）打開了雲端紀錄時，會議雙向同步。
/// 一輪：通知雲端這台刪掉的 → 資料夾 → 拉別台的變更 → 推這台改過的 → 下載還沒有的錄音。同一時間只有一輪；
/// 打開拾音、打開開關、每 5 分鐘、這台改了東西後 30 秒跑。log 只寫場數、位元組、HTTP 狀態
@MainActor @Observable
final class CloudRecords {
    static let shared = CloudRecords()

    enum Phase: Equatable {
        case idle
        case syncing(done: Int, total: Int)
        /// 雲端的空間滿了（R144.5）
        case full(used: Int64, quota: Int64)
        case failed(String)
    }

    /// 空間滿了、或方案沒有空間（上限 0）
    var isFull: Bool { if case .full = phase { true } else { false } }

    struct Counts: Equatable { var synced = 0, pending = 0, conflicts = 0 }
    struct Usage: Equatable { var count: Int; var used: Int64; var quota: Int64? }

    private(set) var phase: Phase = .idle
    private(set) var counts = Counts()
    private(set) var usage: Usage?
    private(set) var lastSynced: Date?
    /// 一直失敗、跳過的會議（側欄列出來）：上傳的是這台的 id，下載的是雲端的 id
    private(set) var skipped: Set<Int64> = []
    private(set) var skippedRemote: Set<String> = []
    /// 每次同步、改了狀態就加一：畫面讀它，每場的雲朵跟著更新
    private(set) var tick = 0

    @ObservationIgnored private var running = false
    @ObservationIgnored private var again = false
    @ObservationIgnored private var loop: Task<Void, Never>?
    @ObservationIgnored private var soon: Task<Void, Never>?
    @ObservationIgnored private var failures: [Int64: Int] = [:]
    @ObservationIgnored private var remoteFailures: [String: Int] = [:]
    /// 開著的編輯器（token → 會議 id）、因為編輯中先不套用的會議
    @ObservationIgnored private var editors: [UUID: Int64] = [:]
    @ObservationIgnored private var held: Set<Int64> = []
    @ObservationIgnored private weak var model: AppModel?

    nonisolated static let interval: Duration = .seconds(300)
    nonisolated static let debounce: Duration = .seconds(30)

    private var server: EnterpriseServer { .shared }

    /// 這個帳號的代號（「伺服器網址 信箱」）：可以用雲端紀錄才有
    var account: String? {
        guard let url = server.savedURL, let account = server.account, account.records == true else { return nil }
        return Self.accountKey(url, email: account.email)
    }

    nonisolated static func accountKey(_ url: URL, email: String) -> String {
        url.absoluteString.trimmingCharacters(in: CharacterSet(charactersIn: "/")).lowercased() + " " + email.lowercased()
    }

    /// 這個帳號有沒有打開雲端紀錄（讀 tick：登入、打開、每一輪之後畫面跟著重算）
    var enabled: Bool {
        _ = tick
        return isEnabled
    }

    /// 開關和這個帳號每場的同步狀態記在記憶體（refreshCounts 讀一次）：畫面重算時不查資料庫（design §118.3）
    @ObservationIgnored private var isEnabled = false
    @ObservationIgnored private var statuses: [Int64: AppDatabase.CloudMeeting] = [:]

    func start(model: AppModel) {
        self.model = model
        refreshCounts()
        loop?.cancel()
        loop = Task { [weak self] in
            try? await Task.sleep(for: .seconds(5))
            while !Task.isCancelled {
                await self?.sync()
                try? await Task.sleep(for: Self.interval)
            }
        }
    }

    /// 登入、登出、換帳號（AppModel.refreshEnvironment 叫）
    func accountChanged() {
        refreshCounts()
        guard enabled else { return }
        soon?.cancel()
        Task { await sync() }
    }

    /// 這台改了東西（AppModel.reload 叫）：30 秒後同步，連續改只跑一次
    func changed() {
        refreshCounts()   // 改了東西：trigger 標了要上傳，雲朵、側欄跟著變
        guard enabled else { return }
        soon?.cancel()
        soon = Task { [weak self] in
            try? await Task.sleep(for: Self.debounce)
            guard !Task.isCancelled else { return }
            // 同步另外開一個 Task：套用別台的變更時 reload() 又會叫 changed()、取消 soon，只能取消等待，不能中斷正在跑的這一輪
            Task { await self?.sync() }
        }
    }

    // MARK: 開關（R144.1、R144.8）

    /// all：這台現有的也存上去；否則只存之後建的
    /// 側欄的「重試」：跳過的那幾場再試一次（下載的從頭拉變更）
    func retrySkipped() {
        (skipped, skippedRemote, failures, remoteFailures) = ([], [], [:], [:])
        Task { await sync() }
    }

    func enable(all: Bool) {
        guard let account, let model else { return }
        try? model.db.enableCloud(account, since: all ? nil : Clock.now())
        (skipped, skippedRemote, failures, remoteFailures) = ([], [], [:], [:])
        refreshCounts()
        Task { await sync() }
    }

    func disable() {
        guard let account, let model else { return }
        try? model.db.disableCloud(account)
        phase = .idle
        refreshCounts()
    }

    /// 刪除雲端上的全部（這台的不刪）
    func deleteRemote() async throws {
        guard let account, let model else { return }
        let (data, response) = try await server.call("DELETE", "api/v1/records?confirm=all", expireOnForbidden: false)
        guard response.statusCode == 200 else { throw EnterpriseServer.failure(data, response) }
        try model.db.forgetCloud(account)
        usage = nil
        lastSynced = nil
        phase = .idle
        refreshCounts()
        model.reload()
    }

    /// 這台的會議有幾場、多大（第一次打開時問要不要全部存上去）
    func unassignedSummary() -> (count: Int, bytes: Int64) {
        guard let model, let meetings = try? model.db.unassignedMeetings() else { return (0, 0) }
        let bytes = meetings.reduce(Int64(0)) { total, m in
            total + (m.hasAudio ? Int64((try? m.audioURL.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0) / 4 : 0)
        }
        return (meetings.count, bytes)
    }

    /// 重讀開關、每場的狀態、場數；跟原本一樣就不通知畫面
    func refreshCounts() {
        var enabled = false
        var statuses: [Int64: AppDatabase.CloudMeeting] = [:]
        if let account, let model {
            enabled = (try? model.db.cloudState(account))?.enabled == true
            for m in (try? model.db.cloudMeetings(account)) ?? [] { statuses[m.id] = m }
        }
        let values = Array(statuses.values)
        let counts = Counts(synced: values.filter { $0.revision != nil && $0.dirty == 0 && $0.conflict == nil }.count,
                            pending: values.filter { $0.dirty != 0 && $0.conflict == nil }.count,
                            conflicts: values.filter { $0.conflict != nil }.count)
        guard enabled != isEnabled || statuses != self.statuses || counts != self.counts else { return }
        (isEnabled, self.statuses) = (enabled, statuses)
        if counts != self.counts { self.counts = counts }
        tick += 1
    }

    /// 這場的同步狀態（畫面用）：雲端紀錄打開、這場算這個帳號的才有
    func status(_ id: Int64) -> AppDatabase.CloudMeeting? {
        _ = tick
        return isEnabled ? statuses[id] : nil
    }

    /// 有衝突的會議（側欄的「看看」跳到第一場）
    func conflicted() -> [Int64] {
        statuses.values.filter { $0.conflict != nil }.map(\.id).sorted()
    }

    // MARK: 一場會議

    /// 「⋯」的「存到雲端」
    func add(_ id: Int64) {
        guard let account, let model else { return }
        // 之前存在別的帳號（別台伺服器）的：那邊的雲端 id、版本在這裡用不上，當成新的一場
        if let other = (try? model.db.cloudMeeting(id))?.account, !other.isEmpty, other != account { try? model.db.newCloudIdentity(id) }
        try? model.db.addToCloud(id, account: account)
        changed()
        refreshCounts()
    }

    /// 「不再同步這場」：雲端上刪掉，這台留著
    func exclude(_ id: Int64) async throws {
        guard let model, let cloud = try model.db.cloudMeeting(id) else { return }
        if let cloudId = cloud.cloudId, let revision = cloud.revision {
            let (data, response) = try await server.call("DELETE", "api/v1/records/\(cloudId)?baseRevision=\(revision)", expireOnForbidden: false)
            guard [200, 404, 409].contains(response.statusCode) else { throw EnterpriseServer.failure(data, response) }
        }
        try model.db.excludeFromCloud(id)
        refreshCounts()
        model.reload()
    }

    enum Resolution { case useRemote, keepLocal, keepBoth }

    /// 衝突的三個按鈕（design §117.4）
    func resolve(_ id: Int64, _ resolution: Resolution) async {
        guard let model, let account, let cloud = try? model.db.cloudMeeting(id), let remote = cloud.conflict else { return }
        do {
            switch resolution {
            case .keepLocal:
                // 雲端刪掉了：用新的 id 重新上傳；改過：蓋掉雲端的
                if remote < 0 { try model.db.newCloudIdentity(id) } else { try model.db.keepLocalVersion(id, remoteRevision: remote) }
            case .useRemote:
                if remote < 0 {
                    model.deleteFromCloudSync(id)
                    if let cloudId = cloud.cloudId { try model.db.removeCloudDelete(account, cloudId: cloudId) }
                } else {
                    // 這台的版本歸零、從頭拉一次變更：拉到雲端的版本時套用（只有這場會真的下載）
                    try model.db.markCloudSynced(id, account: account, cloudId: cloud.cloudId ?? "", revision: 0, audioSha: cloud.audioSha,
                                                 audioLocal: cloud.audioLocal)
                    try model.db.setCloudCursor(account, "0")
                }
            case .keepBoth:
                // 這台的另存一場（新的 id、標題加註），原本這場等下一輪套用雲端的版本
                guard remote >= 0 else { try model.db.newCloudIdentity(id); break }
                let copy = try duplicate(id, model: model)
                try model.db.addToCloud(copy, account: account)
                try model.db.markCloudSynced(id, account: account, cloudId: cloud.cloudId ?? "", revision: 0, audioSha: cloud.audioSha,
                                             audioLocal: cloud.audioLocal)
                try model.db.setCloudCursor(account, "0")
            }
        } catch {
            log.error("resolve failed: \(error.logSummary, privacy: .public)")
            model.errorMessage = error.localizedDescription
        }
        refreshCounts()
        model.reload()
        await sync()
    }

    /// 「兩份都留」：這台的版本另存成新的一場（標題加「（這台電腦的版本）」）
    private func duplicate(_ id: Int64, model: AppModel) throws -> Int64 {
        let bundle = try model.exportBundle(meetingId: id)
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-copy-\(UUID().uuidString).shiyin")
        defer { try? FileManager.default.removeItem(at: file) }
        try MeetingPackage.export(bundle, to: file)
        var copy = try MeetingPackage.importPackage(file, db: model.db, folder: bundle.meeting.folderId)
        copy.title = String(localized: "\(bundle.meeting.displayTitle)（這台電腦的版本）")
        copy.titleLocked = true
        try model.db.updateMeeting(copy)
        return copy.id!
    }

    // MARK: 一輪

    func sync() async {
        guard let account, let model, enabled else { return }
        if running { again = true; return }
        running = true
        defer {
            running = false
            refreshCounts()
            if again { again = false; Task { await sync() } }
        }
        do {
            try await round(account: account, model: model)
            if case .full = phase {} else { phase = .idle }
            lastSynced = Date()
        } catch is CancellationError {
            phase = .idle
        } catch {
            log.error("cloud sync failed: \(error.logSummary, privacy: .public)")
            phase = .failed(error.localizedDescription)
        }
    }

    private func round(account: String, model: AppModel) async throws {
        let db = model.db
        guard let state = try db.cloudState(account), let since = state.enabledAt else { return }
        try db.assignCloudMeetings(account, since: since)
        // 拾音雲端：方案有沒有空間、到期日跟著帳號資料（30 秒內不重拿）
        await server.refreshCloudAccount()
        try await pushDeletes(account, db: db)
        try await pullFolders(account, db: db)
        try await pull(account, model: model)
        try await pushFolders(account, db: db)
        try await push(account, model: model)
        try await downloadAudio(account, model: model)
        await refreshUsage()
    }

    // MARK: 刪除

    private func pushDeletes(_ account: String, db: AppDatabase) async throws {
        for (cloudId, base) in try db.cloudDeletes(account) {
            let (data, response) = try await server.call("DELETE", "api/v1/records/\(cloudId)?baseRevision=\(base)", expireOnForbidden: false)
            // 409：刪之前別台又改了，下一輪拉下來當成新的一場（不默默丟掉別台的修改）
            guard [200, 404, 409].contains(response.statusCode) else { throw EnterpriseServer.failure(data, response) }
            try db.removeCloudDelete(account, cloudId: cloudId)
        }
    }

    // MARK: 資料夾

    private struct FolderJSON: Codable, Equatable { var id: String; var name: String; var order: Int }

    private static func canonical(_ folders: [FolderJSON]) -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys]
        return String(decoding: (try? encoder.encode(folders.sorted { $0.id < $1.id })) ?? Data(), as: UTF8.self)
    }

    private func pullFolders(_ account: String, db: AppDatabase) async throws {
        let (data, response) = try await server.call("GET", "api/v1/records/folders", expireOnForbidden: false)
        guard response.statusCode == 200 else { throw EnterpriseServer.failure(data, response) }
        struct Reply: Decodable { var revision: Int; var folders: [FolderJSON] }
        let reply = try JSONDecoder().decode(Reply.self, from: data)
        guard let state = try db.cloudState(account), reply.revision != state.foldersRevision else { return }
        if reply.revision == 0 {
            // 雲端的資料夾整份沒了（別台按了「刪除雲端上的紀錄」、管理者刪除）：這台的資料夾留著，不是別台刪掉了；接著重新傳上去
            try db.setCloudFolders(account, revision: 0, synced: "")
            return
        }
        let previous = Set(((try? JSONDecoder().decode([FolderJSON].self, from: Data((state.foldersSynced ?? "[]").utf8))) ?? []).map(\.id))
        let remote = Set(reply.folders.map(\.id))
        for folder in reply.folders {
            if let local = try db.folderId(cloudId: folder.id) {
                if try db.folderName(local) != folder.name { try db.renameFolder(local, to: folder.name) }
            } else {
                let local = try db.createFolder(folder.name)
                if try db.folderCloudId(local) == nil { try db.setFolderCloudId(local, folder.id) }
            }
        }
        // 別台刪掉的資料夾：這台也刪（會議留著、移出資料夾）
        for gone in previous.subtracting(remote) {
            if let local = try db.folderId(cloudId: gone) { try db.deleteFolder(local) }
        }
        try db.setCloudFolders(account, revision: reply.revision, synced: Self.canonical(reply.folders))
    }

    private func pushFolders(_ account: String, db: AppDatabase) async throws {
        guard let state = try db.cloudState(account) else { return }
        var list: [FolderJSON] = []
        for (order, folder) in try db.cloudFolders().enumerated() {
            let cloudId = folder.cloudId ?? UUID().uuidString.lowercased()
            if folder.cloudId == nil { try db.setFolderCloudId(folder.id, cloudId) }
            list.append(FolderJSON(id: cloudId, name: folder.name, order: order))
        }
        let canonical = Self.canonical(list)
        guard canonical != state.foldersSynced else { return }
        let body: [String: Any] = ["baseRevision": state.foldersRevision, "folders": list.map { ["id": $0.id, "name": $0.name, "order": $0.order] }]
        let (data, response) = try await server.call("PUT", "api/v1/records/folders", json: body, expireOnForbidden: false)
        if response.statusCode == 409 { return }   // 別台先改了：下一輪先拉下來再推
        guard response.statusCode == 200, let revision = (try? JSONSerialization.jsonObject(with: data) as? [String: Any])?["revision"] as? Int
        else { throw EnterpriseServer.failure(data, response) }
        try db.setCloudFolders(account, revision: revision, synced: canonical)
    }

    // MARK: 拉

    private struct RemoteRecord {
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

    private func pull(_ account: String, model: AppModel) async throws {
        let db = model.db
        var cursor = try db.cloudState(account)?.cursor ?? "0"
        // 有沒套用的那筆（跳過的、編輯中先不套用的）之後 cursor 就不往前存：下一輪、重開拾音時重列，套用過的看版本略過，
        // 不會把那一場忘掉（design §117.3）
        var persist = true
        while true {
            let (data, response) = try await server.call("GET", "api/v1/records/changes?since=\(cursor)", expireOnForbidden: false)
            guard response.statusCode == 200, let reply = try JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let next = reply["cursor"] as? String else { throw EnterpriseServer.failure(data, response) }
            let records = (reply["records"] as? [Any] ?? []).compactMap(RemoteRecord.init)
            for (index, record) in records.enumerated() {
                if skippedRemote.contains(record.id) { persist = false; continue }
                phase = .syncing(done: index, total: records.count)
                do {
                    if try await !apply(record, account: account, model: model) { persist = false }
                    remoteFailures[record.id] = nil
                } catch let error where error is EnterpriseServer.Failure || error is URLError || error is CancellationError {
                    throw error   // 連線、伺服器的問題：整輪停下來，cursor 不前進
                } catch {
                    // 這一筆本身有問題（封包打不開、寫不進資料庫）：三次之後跳過，其他的照樣同步（design §117.3）
                    remoteFailures[record.id, default: 0] += 1
                    guard remoteFailures[record.id]! >= 3 else { throw error }
                    skippedRemote.insert(record.id)
                    persist = false
                    log.error("cloud pull skipped a record: \(error.logSummary, privacy: .public)")
                }
            }
            if persist { try db.setCloudCursor(account, next) }
            cursor = next
            if (reply["more"] as? Bool) != true { break }
        }
    }

    /// 一筆別台的變更（design §117.3 的 1）。回傳 false：這一筆先不套用（編輯器開著），之後再來
    private func apply(_ record: RemoteRecord, account: String, model: AppModel) async throws -> Bool {
        let db = model.db
        let local = try db.meetingId(cloudId: record.id, account: account)
        let cloud = try local.flatMap { try db.cloudMeeting($0) }
        if record.deleted {
            guard let local, let cloud else { return true }
            if record.purged {
                // 雲端整個清掉了：這台的會議留著，同「不再同步這場」（之後不會自動存上去）
                try db.excludeFromCloud(local)
                try db.removeCloudDelete(account, cloudId: record.id)
                model.reload()
            } else if cloud.dirty == 0 && cloud.conflict == nil {
                model.deleteFromCloudSync(local)
                try db.removeCloudDelete(account, cloudId: record.id)
            } else {
                try db.setCloudConflict(local, remoteRevision: -1)
            }
            return true
        }
        if let cloud, let revision = cloud.revision, revision >= record.revision { return true }   // 自己傳上去的、已經套用過的
        if let local, let cloud, cloud.dirty != 0 || cloud.conflict != nil {
            // 兩邊都改了：等使用者選（design §117.4）
            if cloud.conflict != record.revision { try db.setCloudConflict(local, remoteRevision: record.revision) }
            return true
        }
        // 編輯器開著的那場先不套用：編輯器裡是舊的內容，存的時候會把剛套用的蓋掉；關掉後（setEditing）再同步一次
        if let local, isEditing(local, model: model) {
            held.insert(local)
            return false
        }
        let file = try await download("api/v1/records/\(record.id)/content", revision: record.revision)
        defer { try? FileManager.default.removeItem(at: file) }
        let folder = try (record.meta["folderId"] as? String).flatMap { try db.folderId(cloudId: $0) }
        let trashedAt = record.meta["trashedAt"] as? String
        // 錄音：雲端換了（或這台還沒有）就排著下載
        let audioLocal: String? = record.audioSha == nil ? nil : (record.audioSha == cloud?.audioSha ? cloud?.audioLocal : AppDatabase.cloudAudioPending)
        // 內容、資料夾、垃圾桶、雲端的版本在同一個交易裡寫（design §117.3）：中途失敗、app 被結束都是整個沒做，下一輪重來，
        // 不會留下套用一半、被當成這台改過的假衝突
        let (cloudId, revision, audioSha) = (record.id, record.revision, record.audioSha)
        let id: Int64
        if let local {
            try await Task.detached {
                try MeetingPackage.apply(file, into: local, db: db) {
                    try db.setFolderForSync(local, folderId: folder)
                    try db.setTrashedForSync(local, deletedAt: trashedAt)
                    try db.markCloudSynced(local, account: account, cloudId: cloudId, revision: revision, audioSha: audioSha, audioLocal: audioLocal)
                }
            }.value
            id = local
        } else {
            id = try await Task.detached {
                try MeetingPackage.importPackage(file, db: db, folder: folder, folderFromPackage: false) { id in
                    try db.setFolderForSync(id, folderId: folder)
                    try db.setTrashedForSync(id, deletedAt: trashedAt)
                    try db.markCloudSynced(id, account: account, cloudId: cloudId, revision: revision, audioSha: audioSha, audioLocal: audioLocal)
                }
            }.value.id!
        }
        model.reload()
        if model.selection == id { model.reloadDetail() }
        return true
    }

    // MARK: 編輯器開著的那場先不套用（design §117.3）

    /// 會議紀錄的編輯、逐字稿改一段開著（id 有值）、關掉（nil）。關掉時有先不套用的就馬上同步一次
    func setEditing(_ token: UUID, _ id: Int64?) {
        let before = editors[token]
        editors[token] = id
        guard let before, before != id, held.contains(before), let model, !isEditing(before, model: model) else { return }
        held.remove(before)
        Task { await sync() }
    }

    /// 編輯會議的畫面開著、正在套用編輯，或會議紀錄、逐字稿的編輯器開著
    private func isEditing(_ id: Int64, model: AppModel) -> Bool {
        editors.values.contains(id) || model.editingMeeting == id || model.applyingEdit == id
    }

    // MARK: 推

    private func push(_ account: String, model: AppModel) async throws {
        let db = model.db
        let ids = try db.cloudMeetingsToPush(account).filter { id in
            !(model.recorder.isRecording && model.recorder.meetingId == id) && !skipped.contains(id)
        }
        // 拾音雲端的方案沒有空間（R144.10）：不打包、不轉錄音就知道傳不上去；升級後帳號資料的上限變了，下一輪接著傳
        if !ids.isEmpty, server.kind == .cloud, let records = server.cloudAccount?.records, records.limit == 0 {
            phase = .full(used: Int64(records.used), quota: 0)
            return
        }
        for (index, id) in ids.enumerated() {
            try Task.checkCancellation()
            phase = .syncing(done: index, total: ids.count)
            do {
                try await push(id, model: model)
                failures[id] = nil
            } catch let failure as EnterpriseServer.Failure {
                try? db.failCloudUpload(id)
                if case .server(let kind, _) = failure, kind == "too_large" { return }
                throw failure
            } catch is CancellationError {
                try? db.failCloudUpload(id)
                throw CancellationError()
            } catch {
                // 這場本身有問題（封包打不開、錄音轉不了）：三次之後跳過，其他場照傳
                try? db.failCloudUpload(id)
                failures[id, default: 0] += 1
                if failures[id]! >= 3 { skipped.insert(id) }
                log.error("cloud push skipped a meeting: \(error.logSummary, privacy: .public)")
            }
        }
    }

    private func push(_ id: Int64, model: AppModel) async throws {
        let db = model.db
        guard let cloud = try db.cloudMeeting(id) else { return }
        let bundle = try model.exportBundle(meetingId: id)
        let meeting = bundle.meeting
        let (cloudId, baseRevision) = try db.beginCloudUpload(id)
        let temp = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: temp) }
        let content = temp.appendingPathComponent("content.shiyin")
        try await Task.detached { try MeetingPackage.export(bundle, to: content, includeAudio: false) }.value
        let contentSha = try await Task.detached { try CloudAudio.sha256(content) }.value
        let contentBytes = Int64((try content.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)

        // 錄音：這台的檔跟上次傳的一樣就沿用；這台沒有錄音（被資料保留刪了）也沿用雲端的
        var audio: Any = NSNull()
        var audioFile: CloudAudio.Encoded?
        var audioSha = cloud.audioSha, audioLocal = cloud.audioLocal
        if meeting.hasAudio, FileManager.default.fileExists(atPath: meeting.audioURL.path), let signature = CloudAudio.signature(meeting.audioURL) {
            if signature == cloud.audioLocal, cloud.audioSha != nil {
                audio = "keep"
            } else {
                let encoded = try await CloudAudio.encode(meeting.audioURL, to: temp.appendingPathComponent("audio.m4a"))
                audioFile = encoded
                audio = ["bytes": encoded.bytes, "sha256": encoded.sha256, "channels": encoded.channels]
                (audioSha, audioLocal) = (encoded.sha256, signature)
            }
        } else if cloud.audioSha != nil {
            audio = "keep"
        }
        var meta: [String: Any] = [
            "title": meeting.displayTitle, "meetingDate": meeting.meetingDate, "language": meeting.language, "createdAt": meeting.createdAt,
            "folderId": try db.folderCloudId(meeting.folderId) ?? NSNull(), "trashedAt": meeting.deletedAt ?? NSNull(),
        ]
        if let duration = meeting.durationSeconds { meta["durationSeconds"] = duration }
        let body: [String: Any] = [
            "baseRevision": baseRevision, "meta": meta, "content": ["bytes": contentBytes, "sha256": contentSha], "audio": audio,
        ]
        let (data, response) = try await server.call("PUT", "api/v1/records/\(cloudId)", json: body, timeout: 120, expireOnForbidden: false)
        let reply = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
        switch response.statusCode {
        case 200:
            try db.finishCloudUpload(id, revision: reply["revision"] as? Int ?? baseRevision + 1, audioSha: audioSha, audioLocal: audioLocal)
        case 202:
            guard let token = reply["pending"] as? String else { throw EnterpriseServer.Failure.badResponse }
            var revision: Int?
            for part in reply["uploads"] as? [String] ?? [] {
                let file = part == "audio" ? audioFile?.url : content
                guard let file else { throw EnterpriseServer.Failure.badResponse }
                if let done = try await upload(cloudId: cloudId, token: token, part: part, file: file) { revision = done }
            }
            guard let revision else { throw EnterpriseServer.Failure.badResponse }
            try db.finishCloudUpload(id, revision: revision, audioSha: audioSha, audioLocal: audioLocal)
        case 409:
            try db.setCloudConflict(id, remoteRevision: reply["deleted"] as? Bool == true ? -1 : reply["revision"] as? Int ?? 0)
        case 413:
            phase = .full(used: (reply["usedBytes"] as? NSNumber)?.int64Value ?? 0, quota: (reply["quotaBytes"] as? NSNumber)?.int64Value ?? 0)
            throw EnterpriseServer.Failure.server(kind: "too_large", message: reply["message"] as? String ?? "")
        default:
            throw EnterpriseServer.failure(data, response)
        }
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
            let (data, response) = try await server.call("PATCH", "api/v1/records/\(cloudId)/uploads/\(token)/\(part)", body: chunk, headers: [
                "Upload-Offset": String(offset), "Content-Type": "application/offset+octet-stream",
            ], timeout: 300, expireOnForbidden: false)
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
            if stalled >= 3 { throw EnterpriseServer.Failure.server(kind: "upload_stalled", message: "") }
        }
    }

    // MARK: 下載

    /// 下載到暫存檔（8 MB 一段，用 Range；中途換了版本從頭來）
    private func download(_ path: String, revision: Int, expectedSha: String? = nil) async throws -> URL {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-cloud-\(UUID().uuidString)")
        FileManager.default.createFile(atPath: file.path, contents: nil)
        let handle = try FileHandle(forWritingTo: file)
        defer { try? handle.close() }
        var offset: Int64 = 0
        while true {
            try Task.checkCancellation()
            let end = offset + Int64(EnterpriseShares.chunkSize) - 1
            let (data, response) = try await server.call("GET", "\(path)?revision=\(revision)", headers: ["Range": "bytes=\(offset)-\(end)"],
                                                         timeout: 300, expireOnForbidden: false)
            guard response.statusCode == 200 || response.statusCode == 206 else {
                try? FileManager.default.removeItem(at: file)
                throw EnterpriseServer.failure(data, response)
            }
            try handle.write(contentsOf: data)
            offset += Int64(data.count)
            // 總長度在 Content-Range 的斜線後面；200 是整個檔
            let total = response.statusCode == 200 ? offset
                : response.value(forHTTPHeaderField: "Content-Range").flatMap { $0.split(separator: "/").last.flatMap { Int64($0) } } ?? offset
            if offset >= total || data.isEmpty { break }
        }
        try handle.close()
        if let expectedSha, try CloudAudio.sha256(file) != expectedSha {
            try? FileManager.default.removeItem(at: file)
            throw EnterpriseServer.Failure.server(kind: "bad_download", message: "")
        }
        return file
    }

    /// 還沒有的錄音（新電腦、雲端換了錄音）：一場一場下載，打開的那場先（design §117.3）
    private func downloadAudio(_ account: String, model: AppModel) async throws {
        let db = model.db
        var pending = try db.cloudAudioPending(account)
        if let selected = model.selection, let index = pending.firstIndex(of: selected) { pending.insert(pending.remove(at: index), at: 0) }
        for id in pending {
            try Task.checkCancellation()
            guard let cloud = try db.cloudMeeting(id), let cloudId = cloud.cloudId, let revision = cloud.revision, let sha = cloud.audioSha,
                  cloud.dirty == 0, var meeting = try db.meeting(id) else { continue }
            let file = try await download("api/v1/records/\(cloudId)/audio", revision: revision, expectedSha: sha)
            let old = meeting.hasAudio ? meeting.audioURL : nil
            meeting.audioFile = "\(id).m4a"
            if FileManager.default.fileExists(atPath: meeting.audioURL.path) { try FileManager.default.removeItem(at: meeting.audioURL) }
            try FileManager.default.moveItem(at: file, to: meeting.audioURL)
            if let old, old != meeting.audioURL { try? FileManager.default.removeItem(at: old) }
            try db.setAudioFile(id, meeting.audioFile)
            // 換了錄音檔名會被 trigger 標成改過：這是雲端的那份，不用再傳
            try db.markCloudSynced(id, account: account, cloudId: cloudId, revision: revision, audioSha: sha,
                                   audioLocal: CloudAudio.signature(meeting.audioURL))
            if model.selection == id { model.reloadDetail(forceAudio: true) }
        }
    }

    private func refreshUsage() async {
        guard let (data, response) = try? await server.call("GET", "api/v1/records/usage", expireOnForbidden: false), response.statusCode == 200,
              let o = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return }
        usage = Usage(count: o["count"] as? Int ?? 0, used: (o["usedBytes"] as? NSNumber)?.int64Value ?? 0, quota: (o["quotaBytes"] as? NSNumber)?.int64Value)
        if case .full = phase, let quota = usage?.quota, let used = usage?.used, used < quota { phase = .idle }
    }

    #if DEBUG
    /// shiyinctl cloud state：帳號、開關、階段、每場的同步狀態（標題給測試比對用，DEBUG 才有）
    func debugState(_ model: AppModel) -> [String: Any] {
        var state: [String: Any] = ["account": account ?? NSNull(), "enabled": enabled, "synced": counts.synced, "pending": counts.pending,
                                    "conflicts": counts.conflicts, "running": running]
        switch phase {
        case .idle: state["phase"] = "idle"
        case .syncing(let done, let total): state["phase"] = "syncing \(done)/\(total)"
        case .full(let used, let quota): state["phase"] = "full \(used)/\(quota)"
        case .failed(let message): state["phase"] = "failed: \(message)"
        }
        if let usage { state["usage"] = ["count": usage.count, "used": usage.used, "quota": usage.quota ?? -1] }
        if let account, let meetings = try? model.db.cloudMeetings(account) {
            state["meetings"] = meetings.map { m -> [String: Any] in
                let meeting = try? model.db.meeting(m.id)
                return ["id": m.id, "title": meeting?.displayTitle ?? "", "cloudId": m.cloudId ?? "", "revision": m.revision ?? -1, "dirty": m.dirty,
                        "conflict": m.conflict ?? NSNull(), "audioSha": m.audioSha ?? "", "audioLocal": m.audioLocal ?? "",
                        "hasAudio": meeting?.hasAudio ?? false, "trashed": meeting?.deletedAt != nil, "folder": (try? model.db.folderName(meeting?.folderId)) ?? ""]
            }
        }
        return state
    }
    #endif
}
