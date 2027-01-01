import AVFoundation
import CloudKit
import Foundation
import GRDB

/// 會議的雙向同步，兩個各跑各的、可以一起開（design §124.7）：
/// `server` 是雲端紀錄（R144、design §117，登入的公司伺服器、拾音雲端打開了雲端紀錄時）；
/// `icloud` 是 iCloud 同步（R147、design §124，使用者的 iCloud）。每場會議對每個帳號一列同步狀態（cloud_links）。
/// 一輪：通知雲端這台刪掉的 → 共用資料夾（雲端紀錄這一邊，design §126.2）→ 資料夾 → 拉別台的變更 → 推這台改過的 → 下載還沒有的錄音。同一時間只有一輪；
/// 打開拾音、打開開關、每 5 分鐘（iCloud 60 秒）、這台改了東西後 30 秒（iCloud 5 秒）、收到 iCloud 的通知時跑。log 只寫場數、位元組、HTTP 狀態
@MainActor @Observable
final class CloudRecords {
    enum Channel { case server, icloud }

    static let server = CloudRecords(.server)
    static let icloud = CloudRecords(.icloud)
    static var all: [CloudRecords] { [icloud, server] }

    let channel: Channel

    init(_ channel: Channel) { self.channel = channel }

    enum Phase: Equatable {
        case idle
        case syncing(done: Int, total: Int)
        /// 雲端的空間滿了（R144.5）
        case full(used: Int64, quota: Int64)
        case failed(String)
    }

    /// 空間滿了、或方案沒有空間（上限 0）
    var isFull: Bool { if case .full = phase { true } else { false } }

    struct Counts: Equatable { var synced = 0, pending = 0 }
    struct Usage: Equatable { var count: Int; var used: Int64; var quota: Int64? }

    private(set) var phase: Phase = .idle
    private(set) var counts = Counts()
    private(set) var usage: Usage?
    private(set) var lastSynced: Date?
    /// 上一次試是失敗的那幾場（連同不再試的），給畫面看：其他場照常同步（design §117.3）。有一場失敗、一輪結束才換，畫面不會跟著每一場重排
    private var stuck: Set<RoundFailures.Item> = []
    /// 有幾場沒辦法同步（側欄）；推、下載錄音都失敗的算一場
    var stuckCount: Int { Set(stuck.map(\.id)).count }
    /// 最近一次失敗的原因（設定頁跟場數一起寫）
    private(set) var stuckReason = ""
    /// 上一輪為什麼停下來（phase 是 failed 的時候看），會議頁照它寫等著下載的錄音怎麼了：連不上、登入失效（connection），
    /// 這台電腦的問題（computer，computerTrouble），只是不收新的、錄音照樣下載（uploads，refusesUploads）
    enum Stopped { case connection, computer, uploads }
    private(set) var stopped = Stopped.connection
    /// 這場的錄音上次沒下載成功（其他場照常）：會議頁、分享和匯出的視窗不要一直轉圈
    func audioFailed(_ id: Int64) -> Bool { stuck.contains(RoundFailures.Item(stage: .audio, id: String(id))) }
    /// 每次同步、改了狀態就加一：畫面讀它，每場的雲朵跟著更新
    private(set) var tick = 0
    /// 共用資料夾（design §126.2，只有雲端紀錄這一邊）：上一次 GET shared 拿到的，雲端 id → 成員、場數、網頁版；共用的視窗讀它
    var sharedFolders: [String: SharedFolders.Remote] = [:]
    /// 這台共用、停止、離開、改了成員就加一：同步拿 GET shared 的時候剛好改了，那次的清單可能是舊的，不套用
    @ObservationIgnored var sharedEdits = 0

    @ObservationIgnored private var running = false
    @ObservationIgnored private var again = false
    /// 這一輪開始時的登入（雲端紀錄那一邊）：中途登出、換了帳號，剩下的請求不送（不會把 A 的會議傳到 B 的帳號）
    @ObservationIgnored private var login: Int?
    @ObservationIgnored private var loop: Task<Void, Never>?
    @ObservationIgnored private var soon: Task<Void, Never>?
    /// 失敗的那幾場、不再試的。推、下載錄音記的是這台的 id，拉、刪除是雲端的 id
    @ObservationIgnored private var roundFailures = RoundFailures()
    /// roundFailures 記的是哪個帳號的
    @ObservationIgnored private var failedAccount: String?
    /// 推的時候別台先存了、已經再跑過一輪的（同一場只多跑一次，design §117.4）
    @ObservationIgnored private var retried: Set<Int64> = []
    /// 開著的編輯器（token → 會議 id）、因為編輯中先不套用的會議
    @ObservationIgnored private var editors: [UUID: Int64] = [:]
    @ObservationIgnored private var held: Set<Int64> = []
    @ObservationIgnored private weak var model: AppModel?

    nonisolated static let interval: Duration = .seconds(300)
    nonisolated static let debounce: Duration = .seconds(30)
    /// iCloud（design §124.3）：別台改了有通知，定時的只是補漏；這台改了很快送出
    nonisolated static let icloudInterval: Duration = .seconds(60)
    nonisolated static let icloudDebounce: Duration = .seconds(5)

    private var server: EnterpriseServer { .shared }

    /// 這個帳號的代號：iCloud 是「icloud <iCloud 使用者的 id>」（打開了、這台登入了 iCloud 才有）；
    /// 雲端紀錄是登入的伺服器（「伺服器網址 信箱」，可以用雲端紀錄才有）
    var account: String? {
        switch channel {
        case .icloud: return ICloudSync.shared.account
        case .server:
            guard let url = server.savedURL, let account = server.account, account.records == true else { return nil }
            return Self.accountKey(url, email: account.email)
        }
    }

    /// 遠端（design §124.1）
    var remote: RecordsRemote {
        if channel == .icloud, let remote = ICloudSync.shared.remote { return remote }
        return ServerRecordsRemote(login: login)
    }

    /// 這一輪還是同一個帳號（登出、換帳號、換 iCloud 使用者後停下來，換好的帳號另外跑一輪）
    private func checkAccount(_ account: String) throws {
        try Task.checkCancellation()
        guard self.account == account else { throw CancellationError() }
    }

    /// 這個是 iCloud 同步
    var usesICloud: Bool { channel == .icloud }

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
        if channel == .icloud { ICloudSync.shared.start() }
        refreshCounts()
        loop?.cancel()
        loop = Task { [weak self] in
            try? await Task.sleep(for: .seconds(5))
            while !Task.isCancelled {
                await self?.sync()
                try? await Task.sleep(for: self?.usesICloud == true ? Self.icloudInterval : Self.interval)
            }
        }
    }

    /// 回到前景（design §124.3）：iCloud 馬上同步一輪；雲端紀錄上一輪超過 5 分鐘才跑（每點一下 app 都打伺服器太頻繁）
    func becameActive() {
        guard enabled else { return }
        if channel == .server, let lastSynced, Date().timeIntervalSince(lastSynced) < 300 { return }
        Task { await sync() }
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
        let wait = usesICloud ? Self.icloudDebounce : Self.debounce
        soon = Task { [weak self] in
            try? await Task.sleep(for: wait)
            guard !Task.isCancelled else { return }
            // 同步另外開一個 Task：套用別台的變更時 reload() 又會叫 changed()、取消 soon，只能取消等待，不能中斷正在跑的這一輪
            Task { await self?.sync() }
        }
    }

    // MARK: 開關（R144.1、R144.8）

    /// 側欄、設定頁的「重試」，會議頁的「再試一次」：不再試的那幾場也再試（下載的從頭拉變更）
    func retrySkipped() {
        clearFailures()
        Task { await sync() }
    }

    private func clearFailures() {
        roundFailures = RoundFailures()
        showStuck()
    }

    /// 沒辦法同步的那幾場給畫面看（值真的變了才設）
    private func showStuck() {
        if stuck != roundFailures.failing { stuck = roundFailures.failing }
        if stuckReason != roundFailures.reason { stuckReason = roundFailures.reason }
    }

    /// all：這台現有的也存上去；否則只存之後建的
    func enable(all: Bool) {
        guard let account, let model else { return }
        try? model.db.enableCloud(account, since: all ? nil : Clock.now())
        clearFailures()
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
        // 等正在跑的那一輪結束、刪完之前不開新的一輪：不然那一輪會拉到剛寫的「整個清掉」，把這台的會議當成別台清掉的、
        // 標成不再同步，重新打開時就不會放回去
        while running { try await Task.sleep(for: .milliseconds(200)) }
        running = true
        login = server.loginGeneration
        defer {
            running = false
            again = false
            login = nil
        }
        guard self.account == account else { throw CancellationError() }   // 等的時候換了帳號：不能刪到另一個帳號的
        try await remote.deleteAll()
        try model.db.forgetCloud(account)
        usage = nil
        lastSynced = nil
        phase = .idle
        refreshCounts()
        model.reload()
    }

    /// 這台的會議有幾場、多大（第一次打開時問要不要全部存上去）
    func unassignedSummary() -> (count: Int, bytes: Int64) {
        guard let model, let account, let meetings = try? model.db.unassignedMeetings(account) else { return (0, 0) }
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
        let counts = Counts(synced: values.filter { $0.revision != nil && $0.dirty == 0 }.count,
                            pending: values.filter { $0.dirty != 0 }.count)
        guard enabled != isEnabled || statuses != self.statuses || counts != self.counts else { return }
        (isEnabled, self.statuses) = (enabled, statuses)
        if counts != self.counts { self.counts = counts }
        tick += 1
    }

    /// 錄音只在雲端的會議（這一邊；本機只留最近的錄音，R152）：畫面用，讀記憶體裡的狀態
    var offloadedIds: [Int64] {
        _ = tick
        return isEnabled ? statuses.values.filter(\.audioOffloaded).map(\.id) : []
    }

    /// 這場的同步狀態（畫面用）：雲端紀錄打開、這場算這個帳號的才有
    func status(_ id: Int64) -> AppDatabase.CloudMeeting? {
        _ = tick
        return isEnabled ? statuses[id] : nil
    }

    // MARK: 一場會議

    /// 「⋯」的「存到雲端」：放到這一邊（打開的每一邊都叫，design §124.7）
    func add(_ id: Int64) {
        guard enabled, let account, let model else { return }
        try? model.db.addToCloud(id, account: account)
        changed()
        refreshCounts()
    }

    /// 「不再同步這場」：這台留著、之後也不會自動放上去；每一邊雲端上的那份排進刪除的佇列（cloud_deletes），在各自的那一輪刪
    /// （一邊連不上就下一輪再刪，不會因為另一邊刪了一半，下一輪又用新的 id 推回去）
    static func exclude(_ id: Int64) async throws {
        guard let model = server.model ?? icloud.model else { return }
        // 錄音只在雲端（R152.6）：選單那裡跳確認前就擋了（excludeBlocked），這裡是確認期間又變了的時候
        if excludeBlocked(id, model: model) { return }
        try model.db.excludeFromCloudQueuingDeletes(id)
        all.forEach { $0.refreshCounts() }
        model.reload()
        for channel in all where channel.enabled { Task { await channel.sync() } }
    }

    /// 「不再同步這場」做不了：錄音只在雲端（R152.6），雲端那份刪了錄音就沒了。開始下載、說明「先下載回來」，回傳 true。
    /// 選單在跳確認之前先問：不然讀完「雲端上的這場會刪掉」按了「不再同步」才說要先下載（code review 2026-12-07）
    static func excludeBlocked(_ id: Int64, model: AppModel) -> Bool {
        guard let problem = model.cloudAudioProblem([id]) else { return false }
        model.noticeMessage = problem == CloudRecordsText.audioNeedsSignIn ? problem
            : String(localized: "這場的錄音只在雲端，先下載回來，好了再選「不再同步這場」")
        return true
    }

    /// 這場在打開的任何一邊（畫面用：雲朵、刪除的說明）
    static func anyStatus(_ id: Int64) -> [AppDatabase.CloudMeeting] { all.compactMap { $0.status(id) } }

    /// 這場的錄音在等雲端下載（新電腦、別台換了錄音）：從哪一邊（iCloud 先）；會議頁在播放條的位置寫「正在從…下載錄音…」（design §117.3、§124.3）
    static func downloadingAudio(_ id: Int64?) -> CloudRecords? {
        guard let id else { return nil }
        return all.first { $0.status(id)?.audioPending == true }
    }

    // MARK: 一輪

    func sync() async {
        guard let account, let model, enabled else { return }
        if running { again = true; return }
        running = true
        login = server.loginGeneration
        defer {
            running = false
            login = nil
            showStuck()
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
            stopped = Self.refusesUploads(error) ? .uploads : Self.computerTrouble(error) ? .computer : .connection
            phase = .failed(Self.explain(error))
        }
    }

    /// 給使用者看的原因。伺服器的錯誤（Failure）已經照雲端、公司寫好；伺服器的回應解不開，拾音雲端用中性的說法（R164）；
    /// 這台電腦上的錯誤（磁碟、資料庫、金鑰）照實說，不是雲端的問題、再試也不會好
    private static func explain(_ error: Error) -> String {
        error is DecodingError ? EnterpriseServer.named(error.localizedDescription, cloud: EnterpriseServer.cloudBusy) : error.localizedDescription
    }

    private func round(account: String, model: AppModel) async throws {
        let db = model.db
        guard let state = try db.cloudState(account), let since = state.enabledAt else { return }
        // 換了帳號：上一個帳號沒辦法同步的那幾場不算這個帳號的
        if failedAccount != account { clearFailures() }
        failedAccount = account
        try db.restartCloudUploads(account)
        try db.assignCloudMeetings(account, since: since)
        // v27 之前記的衝突：清掉、從頭拉一次，照時間重新比（design §117.4）
        if try db.clearCloudConflicts(account) > 0 { try db.setCloudCursor(account, "0") }
        if usesICloud { await ICloudSync.shared.prepare() }
        let remote = self.remote
        await remote.prepare()
        try await pushDeletes(account, db: db)
        // 共用資料夾在拉資料夾之前套用（design §126.2）：被移除、停止共用的先變回一般的，我加入的不會被當成別台刪掉的資料夾
        try await pullShared(model: model)
        try await pullFolders(account, model: model)
        try await pull(account, model: model)
        // 拉得到變更就是連上了：上一輪「沒有同步成功」的字先拿掉，會議頁接著寫「正在從雲端下載錄音…」
        if case .failed = phase { phase = .idle }
        // 送上去的兩段：伺服器不收新的（授權到期）時錄音照樣下載，這一輪最後照實說
        var refused: Error?
        do {
            try await pushFolders(account, db: db)
            try await push(account, model: model)
        } catch where Self.refusesUploads(error) { refused = error }
        try await downloadAudio(account, model: model)
        await refreshUsage()
        if let refused { throw refused }
    }

    // MARK: 某一場失敗了（design §117.3）

    enum FailureScope { case round, connection, meeting }

    /// 錯誤是誰的：
    /// - 整輪的（round）：登入失效、帳號被停用、伺服器不收新的（refusesUploads）、取消，iCloud 暫時的問題（design §124.3），
    ///   這台電腦整個的問題（computerTrouble）。每一場都會一樣
    /// - 連線（connection）：斷了、逾時，要問一下伺服器還在不在才知道
    /// - 那一場的（meeting）：伺服器回的錯誤（那一場的檔案壞了）、這台電腦上的錯誤（封包打不開、錄音解不開、檔案寫不進來）
    nonisolated static func scope(_ error: Error) -> FailureScope {
        if let failure = error as? EnterpriseServer.Failure {
            switch failure {
            case .server: return refusesUploads(failure) ? .round : .meeting
            case .unreachable: return .connection
            default: return .round
            }
        }
        if error is URLError || error is CancellationError || computerTrouble(error) { return .round }
        guard let error = error as? CKError else { return .meeting }
        switch error.code {
        case .networkUnavailable, .networkFailure, .serviceUnavailable, .requestRateLimited, .zoneBusy,
             .notAuthenticated, .accountTemporarilyUnavailable, .operationCancelled:
            return .round
        default:
            return .meeting
        }
    }

    /// 公司伺服器的授權到期（402 license_required）：誰的都不收，不用一場一場打包去試。拉、下載伺服器照常給
    nonisolated static func refusesUploads(_ error: Error) -> Bool {
        if case .server(kind: "license_required", _)? = error as? EnterpriseServer.Failure { true } else { false }
    }

    /// 磁碟滿了、資料庫整個讀寫不了、iCloud 的金鑰讀不到：不是哪一場的問題。停下來、照實說（phase 的 failed），
    /// 空出空間之後下一輪自己接著做，不會一場一場都變成不再試。只有那一筆寫不進資料庫的（違反限制、搜尋的索引壞了）是那一場的
    nonisolated static func computerTrouble(_ error: Error) -> Bool {
        if error is CloudKitRecordsRemote.KeyLost { return true }
        if let error = error as? DatabaseError {
            return error.extendedResultCode != .SQLITE_CORRUPT_VTAB
                && [.SQLITE_BUSY, .SQLITE_LOCKED, .SQLITE_READONLY, .SQLITE_IOERR, .SQLITE_CORRUPT, .SQLITE_FULL, .SQLITE_CANTOPEN, .SQLITE_NOTADB]
                .contains(error.resultCode)
        }
        return (error as? CocoaError)?.code == .fileWriteOutOfSpace || (error as? POSIXError)?.code == .ENOSPC || (error as? AVError)?.code == .diskFull
    }

    /// 這個錯誤要整輪停下來嗎。連線斷了、逾時先問一次用量：問不到就是網路的問題，停（不要一場一場等到逾時）；問得到就只是那一場的
    private func stopsRound(_ error: Error) async -> Bool {
        switch Self.scope(error) {
        case .round: true
        case .connection: await !refreshUsage()
        case .meeting: false
        }
    }

    /// 某一場失敗了：記下來。true 是接著做下一場，false 是這一段連三場都失敗、這一輪不再試。
    /// 再試有用的（worthRetrying）每一輪都再試；其他的三次之後不再試，到重開拾音或按「重試」
    private func carryOn(_ stage: RoundFailures.Stage, _ id: String, _ error: Error) -> Bool {
        log.error("cloud \(stage.rawValue, privacy: .public) failed for one meeting: \(error.logSummary, privacy: .public)")
        defer { showStuck() }   // 會議頁馬上寫「錄音下載失敗」，不用等其他場都下載完
        return roundFailures.failed(stage, id, retry: Self.worthRetrying(error), reason: Self.explain(error))
    }

    /// 下一輪再試可能就好了：伺服器、連線的問題。這台電腦上的錯誤、下載下來內容對不上的（雲端的檔案本身壞了）再試多半一樣，
    /// 錄音一小時約 29 MB，不要每 5 分鐘重新下載一次
    nonisolated static func worthRetrying(_ error: Error) -> Bool {
        guard let failure = error as? EnterpriseServer.Failure else { return false }
        if case .server(let kind, _) = failure { return kind != "bad_download" }
        return true
    }

    // MARK: 刪除

    private func pushDeletes(_ account: String, db: AppDatabase) async throws {
        for (cloudId, base) in roundFailures.begin(.delete, try db.cloudDeletes(account), id: { $0.cloudId }) {
            do {
                // 刪之前別台又改了：下一輪拉下來當成新的一場（不默默丟掉別台的修改）
                try await remote.delete(cloudId, base: base)
            } catch {
                if await stopsRound(error) { throw error }
                guard carryOn(.delete, cloudId, error) else { return }
                continue
            }
            try db.removeCloudDelete(account, cloudId: cloudId)
            roundFailures.succeeded(.delete, cloudId)
        }
    }

    // MARK: 共用資料夾（design §126.2）

    /// GET shared：公司的伺服器、帳號有共用資料夾時才拿（iCloud、拾音雲端沒有）
    private func pullShared(model: AppModel) async throws {
        guard channel == .server, server.kind == .company, server.account?.sharedFolders == true else { return }
        let edits = sharedEdits
        let list = try await SharedFolders.list()
        guard login == server.loginGeneration else { throw CancellationError() }
        guard let list else { return }
        // 拿的時候這台剛好共用、停止、離開了：這次的清單可能是舊的（會把剛共用的資料夾變回一般的），下一輪再套用
        guard edits == sharedEdits else {
            again = true
            return
        }
        try applyShared(list, model: model)
    }

    // MARK: 資料夾

    private typealias FolderJSON = RecordFolder

    private static func canonical(_ folders: [FolderJSON]) -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys]
        return String(decoding: (try? encoder.encode(folders.sorted { $0.id < $1.id })) ?? Data(), as: UTF8.self)
    }

    private func pullFolders(_ account: String, model: AppModel) async throws {
        let db = model.db
        let reply = try await remote.folders()
        try checkAccount(account)
        guard let state = try db.cloudState(account), reply.revision != state.foldersRevision else { return }
        if reply.revision == 0 {
            // 雲端的資料夾整份沒了（別台按了「刪除雲端上的紀錄」、管理者刪除）：這台的資料夾留著，不是別台刪掉了；接著重新傳上去
            try db.setCloudFolders(account, revision: 0, synced: "")
            return
        }
        let previous = Set(((try? JSONDecoder().decode([FolderJSON].self, from: Data((state.foldersSynced ?? "[]").utf8))) ?? []).map(\.id))
        // 層次照清單的 parent（design §128.4）；舊版推的（沒有 parent）本機的層次不動。有改到就重讀（側欄的名稱、層次）
        let before = try db.folders()
        try db.applyCloudFolders(reply.folders, previous: previous)
        if try db.folders() != before { model.reload() }
        try db.setCloudFolders(account, revision: reply.revision, synced: Self.canonical(reply.folders))
    }

    private func pushFolders(_ account: String, db: AppDatabase) async throws {
        guard let state = try db.cloudState(account) else { return }
        // 每個資料夾帶上層的雲端 id，第一層 ""（design §128.4）；順序沿用上一次同步的清單
        let synced = (try? JSONDecoder().decode([FolderJSON].self, from: Data((state.foldersSynced ?? "[]").utf8))) ?? []
        let list = try db.cloudFolderList(synced: synced)
        let canonical = Self.canonical(list)
        guard canonical != state.foldersSynced else { return }
        // 別台先改了（nil）：下一輪先拉下來再推
        guard let revision = try await remote.putFolders(list, base: state.foldersRevision) else { return }
        try db.setCloudFolders(account, revision: revision, synced: canonical)
    }

    // MARK: 拉

    private func pull(_ account: String, model: AppModel) async throws {
        let db = model.db
        var cursor = try db.cloudState(account)?.cursor ?? "0"
        // 有沒套用的那筆（失敗的、跳過的、編輯中先不套用的）之後 cursor 就不往前存：下一輪、重開拾音時重列，套用過的看版本略過，
        // 不會把那一場忘掉（design §117.3）
        var persist = true
        let remote = self.remote
        while true {
            let (all, next, more) = try await remote.changes(since: cursor)
            try checkAccount(account)
            // 已經套用過的先濾掉（自己剛推上去的也會在變更裡，不濾的話每一輪側欄都在「同步中」；伺服器的照樣，design §124.3）
            var todo: [RemoteRecord] = []
            for record in all {
                if try needsApply(record, account: account, db: db) { todo.append(record) } else { roundFailures.forget(.pull, record.id) }
            }
            let records = roundFailures.begin(.pull, todo, whole: false, id: \.id)
            if records.count < todo.count { persist = false }   // 不再試的那幾筆還沒套用
            for (index, record) in records.enumerated() {
                phase = .syncing(done: index, total: records.count)
                try checkAccount(account)
                do {
                    if try await !apply(record, account: account, model: model) { persist = false }
                    roundFailures.succeeded(.pull, record.id)
                } catch is RecordsRemoteNotReady {
                    // 遠端的這場剛好在換（錄音、內容換了）：下一輪再來，不算失敗
                    persist = false
                } catch {
                    // 這一筆有問題（伺服器上的檔案壞了、封包打不開）：其他的照樣同步。連三筆都失敗就換下一頁，伺服器真的不行了那一次就會知道
                    if await stopsRound(error) { throw error }
                    persist = false
                    guard carryOn(.pull, record.id, error) else { break }
                }
            }
            if persist { try db.setCloudCursor(account, next) }
            cursor = next
            if !more { break }
        }
    }

    /// 這一筆有沒有事要做（同 apply 開頭略過的那兩種）：沒有這場的墓碑、這台已經是這個版本或更新的
    private func needsApply(_ record: RemoteRecord, account: String, db: AppDatabase) throws -> Bool {
        let local = try db.meetingId(cloudId: record.id, account: account)
        if record.deleted { return local != nil }
        if let local, let revision = try db.cloudMeeting(local, account: account)?.revision, revision >= record.revision { return false }
        return true
    }

    /// 一筆別台的變更（design §117.3 的 1）。回傳 false：這一筆先不套用（編輯器開著、等著刪掉），之後再來
    private func apply(_ record: RemoteRecord, account: String, model: AppModel) async throws -> Bool {
        let db = model.db
        // 這台刪掉了、雲端還沒刪成（伺服器回錯誤）：這台已經沒有這一場，照平常會當成新的又下載回來，先不套用。
        // 版本比刪的時候新的是別台又改過：刪不成了（同 pushDeletes 收到 409），不用再刪、照平常拿回來
        if !record.deleted, let deleted = try db.cloudDeletes(account).first(where: { $0.cloudId == record.id }) {
            guard record.revision > deleted.baseRevision else { return false }
            try db.removeCloudDelete(account, cloudId: record.id)
            roundFailures.forget(.delete, record.id)
        }
        var local = try db.meetingId(cloudId: record.id, account: account)
        // 這一邊還沒有、別的帳號有同一個 id：同一場會議（另一邊先拉到了，design §124.7），接在那一場上，不另外建一場
        let ownLink = local != nil
        if local == nil, !record.deleted { local = try db.meetingId(cloudId: record.id) }
        let cloud = try local.flatMap { try db.cloudMeeting($0, account: account) }
        if record.deleted {
            guard ownLink, let local, let cloud else { return true }
            if record.purged {
                // 雲端整個清掉了：這台的會議留著，只停這一邊（之後不會自動存上去這一邊，別的帳號照常）
                try db.excludeFromCloud(local, account: account)
                try db.removeCloudDelete(account, cloudId: record.id)
                model.reload()
            } else if cloud.dirty == 0 {
                model.deleteFromCloudSync(local)
                try db.removeCloudDelete(account, cloudId: record.id)
            } else {
                // 別台永久刪除、這台改過（design §117.4）：改過的留著，用新的雲端 id 重新存上去
                try db.newCloudIdentity(local, account: account)
            }
            return true
        }
        if ownLink, let cloud, let revision = cloud.revision, revision >= record.revision { return true }   // 自己傳上去的、已經套用過的
        // 雲端換了一份錄音：之前下載失敗的是舊的那一份，重新算
        if let local, record.audioSha != cloud?.audioSha { roundFailures.forget(.audio, String(local)) }
        let version = record.meta["version"] as? String
        let editedAt = record.meta["editedAt"] as? String
        let plan = try Self.plan(record, local: local, ownLink: ownLink, cloud: cloud, db: db)
        if let local, case .same(let audioLocal) = plan {
            model.removeServerJobs(try db.markCloudSynced(local, account: account, cloudId: record.id, revision: record.revision,
                                                          audioSha: record.audioSha, audioLocal: audioLocal))
            return true
        }
        if let local, plan == .keep {
            if !ownLink { try db.linkCloudId(local, account: account, cloudId: record.id) }
            try db.keepLocalVersion(local, account: account, remoteRevision: record.revision, remoteAudioSha: record.audioSha)
            return true
        }
        // 編輯器開著的那場先不套用：編輯器裡是舊的內容，存的時候會把剛套用的蓋掉；關掉後（setEditing）再同步一次
        if let local, isEditing(local, model: model) {
            held.insert(local)
            return false
        }
        let localVersion = try local.flatMap { try db.cloudVersion($0) }
        // 下載、解壓縮的這段時間這台又改了（內容版本換了）、錄音移走或換了：這次不套用，下一輪照新的狀態重新比（design §117.4）
        let unchanged: @Sendable (Int64) throws -> Void = { local in
            guard try db.cloudVersion(local) == localVersion, try db.cloudMeeting(local, account: account) == cloud else { throw RecordsRemoteNotReady() }
        }
        let file = try await remote.content(record.id, revision: record.revision)
        defer { try? FileManager.default.removeItem(at: file) }
        try checkAccount(account)
        // 下載的這段時間打開了編輯器：同上，先不套用
        if let local, isEditing(local, model: model) {
            held.insert(local)
            return false
        }
        let folder = try (record.meta["folderId"] as? String).flatMap { try db.folderId(cloudId: $0) }
        let trashedAt = record.meta["trashedAt"] as? String
        // 內容、資料夾、垃圾桶、雲端的版本在同一個交易裡寫（design §117.3）：中途失敗、app 被結束都是整個沒做，下一輪重來，
        // 不會留下套用一半、被當成這台改過的假衝突。內容版本設成遠端的；trigger 把另一邊（有開的話）標成要上傳，轉過去（design §124.7）
        let (cloudId, revision, audioSha) = (record.id, record.revision, record.audioSha)
        let audio: String? = if case .take(let audioLocal) = plan { audioLocal } else { nil }
        let id: Int64
        if let local, case .fill(let otherAudio) = plan {
            let (stopped, serverJobs) = try await Task.detached {
                var stopped: [Int64] = [], serverJobs: [String] = []
                let localEditedAt = try db.cloudEditedAt(local)
                try MeetingPackage.fill(file, into: local, db: db, otherAudio: otherAudio, check: { try unchanged(local) }) { filled in
                    if !ownLink { try db.linkCloudId(local, account: account, cloudId: cloudId) }
                    try db.keepLocalVersion(local, account: account, remoteRevision: revision, remoteAudioSha: audioSha)
                    guard filled else { return }
                    // 這台的轉錄不用了；合起來的是新的內容，改的時間還是這台的
                    (stopped, serverJobs) = try db.supersedeJobs(local)
                    try db.setCloudVersion(local, UUID().uuidString.lowercased(), editedAt: localEditedAt)
                }
                return (stopped, serverJobs)
            }.value
            model.runner.stop(stopped)
            model.removeServerJobs(serverJobs)
            id = local
        } else if let local {
            let replaced = cloud?.replaces(audioSha: audioSha, audioLocal: audio) ?? (audio == AppDatabase.cloudAudioPending)
            let (stopped, serverJobs) = try await Task.detached {
                var stopped: [Int64] = [], serverJobs: [String] = []
                try MeetingPackage.apply(file, into: local, db: db, audioReplaced: replaced, check: { try unchanged(local) }) { applied in
                    try db.setFolderForSync(local, folderId: folder)
                    try db.setTrashedForSync(local, deletedAt: trashedAt)
                    if applied.transcribed { (stopped, serverJobs) = try db.supersedeJobs(local) }
                    else if applied.jobsObsolete { stopped = try db.cancelJobs(local) }
                    serverJobs += try db.markCloudSynced(local, account: account, cloudId: cloudId, revision: revision, audioSha: audioSha, audioLocal: audio)
                    // 合起來的（這台轉好的逐字稿、那一台改的標題）是新的內容，這一輪就傳回去；改的時間還是那一台的
                    try db.setCloudVersion(local, applied.merged ? UUID().uuidString.lowercased() : version, editedAt: editedAt)
                    if applied.merged { try db.markCloudChanged(local, account: account) }
                }
                return (stopped, serverJobs)
            }.value
            model.runner.stop(stopped)
            model.removeServerJobs(serverJobs)
            id = local
        } else {
            id = try await Task.detached {
                try MeetingPackage.importPackage(file, db: db, folder: folder, folderFromPackage: false) { id in
                    try db.setFolderForSync(id, folderId: folder)
                    try db.setTrashedForSync(id, deletedAt: trashedAt)
                    try db.markCloudSynced(id, account: account, cloudId: cloudId, revision: revision, audioSha: audioSha, audioLocal: audio)
                    try db.setCloudVersion(id, version, editedAt: editedAt)
                }
            }.value.id!
        }
        model.reload()
        if model.selection == id { model.reloadDetail() }
        return true
    }

    /// 別台來的一份要怎麼處理（design §117.4）：只看資料庫和這台的錄音檔，跟網路、畫面無關
    enum Plan: Equatable {
        /// 同一份內容（從另一邊先到了、兩台都開著雲端紀錄和 iCloud，design §124.7）：不算衝突、不用下載，記成同步到這個版本
        case same(audioLocal: String?)
        /// 兩台都改了、這台的比較晚：記成從雲端這一版改的，這一輪推上去蓋掉（錄音也是）
        case keep
        /// 同上，但這台還沒有逐字稿：雲端的可能有（別台轉好了），先拿來補再傳，不能用空的蓋掉。
        /// otherAudio：雲端的錄音跟這台的不是同一個檔（逐字稿是照雲端那一份的，要比長度才知道對不對得上）
        case fill(otherAudio: Bool)
        /// 照雲端的，這台還沒傳的修改不要了；audioLocal 是套用之後這台的錄音的狀態
        case take(audioLocal: String?)
    }

    /// 兩台都改了：整場以最後改的為準（D239）。local 是這台的那一場；ownLink 是這一邊本來就接著它（不是剛從另一邊認出來的）
    nonisolated static func plan(_ record: RemoteRecord, local: Int64?, ownLink: Bool, cloud: AppDatabase.CloudMeeting?, db: AppDatabase) throws -> Plan {
        let audioLocal = try audioLocal(record, local: local, cloud: ownLink ? cloud : nil, db: db)
        guard let local else { return .take(audioLocal: audioLocal) }
        let (version, localVersion) = (record.meta["version"] as? String, try db.cloudVersion(local))
        if let version, version == localVersion { return .same(audioLocal: audioLocal) }
        // 這一邊沒有還沒傳的修改：照雲端的。剛接上另一邊那場時一律比時間：這一邊可能很久沒更新（關掉過），不能拿舊的蓋掉新的
        if ownLink, cloud?.dirty == 0 { return .take(audioLocal: audioLocal) }
        let own = try ownAudio(local, db: db)
        let later = try !remoteIsLater(editedAt: record.meta["editedAt"] as? String, version: version,
                                       localEditedAt: db.cloudEditedAt(local), localVersion: localVersion)
        // 雲端的錄音換過、這台又沒有自己的那一份（只在雲端、還沒下載）：逐字稿要跟著現在的錄音，照雲端的
        if later, !ownLink || record.audioSha == nil || record.audioSha == cloud?.audioSha || own != nil {
            guard try db.segments(local).isEmpty else { return .keep }
            return .fill(otherAudio: record.audioSha != cloud?.audioSha || (own != nil && own != cloud?.audioLocal))
        }
        // 這台自己的錄音不是上次同步的那一份（剪過、還原過，還沒傳上去）的話，也換回雲端那一份
        return .take(audioLocal: record.audioSha != nil && own != nil && own != audioLocal ? AppDatabase.cloudAudioPending : audioLocal)
    }

    /// 兩台都改了時雲端的是不是比較晚（design §117.4）：比改的時間，一樣時比內容版本（兩台各自比，結果一樣）；
    /// 雲端沒帶時間的（舊版推的）當成比較早
    nonisolated static func remoteIsLater(editedAt: String?, version: String?, localEditedAt: String, localVersion: String?) -> Bool {
        (editedAt ?? "", version ?? "") > (localEditedAt, localVersion ?? "")
    }

    /// 這一筆的錄音在這台的狀態：跟這一邊上次的一樣就照舊；這場別的帳號有同一份（sha 一樣）就用那份；不然排著下載
    nonisolated private static func audioLocal(_ record: RemoteRecord, local: Int64?, cloud: AppDatabase.CloudMeeting?, db: AppDatabase) throws -> String? {
        guard let sha = record.audioSha else { return nil }
        if sha == cloud?.audioSha { return cloud?.audioLocal }
        if let local, let same = try db.cloudLinks(local).first(where: { $0.audioSha == sha && $0.audioLocal != nil && !$0.audioPending }) {
            return same.audioLocal
        }
        return AppDatabase.cloudAudioPending
    }

    /// 這台有這場自己的錄音（不是只在雲端、不是還在等著下載）：錄音檔的簽章（同 audio_local）
    nonisolated private static func ownAudio(_ id: Int64, db: AppDatabase) throws -> String? {
        guard let meeting = try db.meeting(id), meeting.hasAudio, try !db.audioInCloud(id) else { return nil }
        return CloudAudio.signature(meeting.audioURL)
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

    /// 這場有編輯器開著、有打到一半還沒存的字（自動開始的錄音要不要丟也看它，design §153.4）
    static func isEditing(_ id: Int64) -> Bool { all.contains { $0.editors.values.contains(id) } }

    /// 編輯會議的畫面開著、正在套用編輯，或會議紀錄、逐字稿的編輯器開著
    private func isEditing(_ id: Int64, model: AppModel) -> Bool {
        editors.values.contains(id) || model.editingMeeting == id || model.applyingEdit == id
    }

    // MARK: 推

    private func push(_ account: String, model: AppModel) async throws {
        let db = model.db
        let waiting = try db.cloudMeetingsToPush(account).filter { !(model.recorder.isRecording && model.recorder.meetingId == $0) }
        let ids = roundFailures.begin(.push, waiting, id: { String($0) }).filter { !Self.awaitsAudio($0, from: otherSides($0), db: db) }
        // 滿了沒有每一輪重新看。用量不能拿來判斷：伺服器不讓它超過上限，放不下的那場沒算在裡面
        if isFull { phase = .idle }
        // 拾音雲端的方案沒有空間（R144.10）：不打包、不轉錄音就知道傳不上去；升級後帳號資料的上限變了，下一輪接著傳
        if !ids.isEmpty, let used = remote.noSpace() {
            phase = .full(used: used, quota: 0)
            return
        }
        for (index, id) in ids.enumerated() {
            try checkAccount(account)
            phase = .syncing(done: index, total: ids.count)
            do {
                try await push(id, account: account, model: model)
                roundFailures.succeeded(.push, String(id))
            } catch {
                try? db.failCloudUpload(id, account: account)
                if case .server(let kind, _) = error as? EnterpriseServer.Failure {
                    if kind == "too_large" {
                        // 放不下：這一輪不再傳（一輪只白打包一場）。這場下一輪排最後，後面小的、放得下的先傳
                        _ = carryOn(.push, String(id), error)
                        return
                    }
                    // 共用資料夾已經不是成員（拿 GET shared 之後才被移除）：這場留著要上傳，馬上再一輪（先套用 GET shared，
                    // 資料夾變回一般的，就不帶 sharedFolder；同一場只多跑一次），其他場照傳（design §126.1）
                    if kind == "not_member" {
                        if retried.insert(id).inserted { again = true }
                        log.info("cloud push: not a member of the shared folder any more")
                        continue
                    }
                }
                // 這場有問題（伺服器不收、封包打不開、錄音轉不了）：其他場照傳
                if await stopsRound(error) { throw error }
                guard carryOn(.push, String(id), error) else { return }
            }
        }
    }

    /// 雲端紀錄、iCloud 可以一起開：另外打開著、這場的錄音還下載得到的帳號
    private func otherSides(_ id: Int64) -> [String] {
        Self.all.filter { $0 !== self && $0.enabled && !$0.roundFailures.givenUp(.audio, String(id)) }.compactMap(\.account)
    }

    /// 雲端紀錄、iCloud 都開著時，另一邊（others 是打開著、下載得到的帳號）的錄音換過、正在下載：內容已經是剪過的、這台的錄音還是舊的，
    /// 等換好了再傳過去這一邊（design §124.7）。另一邊也有還沒傳的修改時不等：兩邊都在等錄音的話會互相等，改的字都傳不上去
    nonisolated static func awaitsAudio(_ id: Int64, from others: [String], db: AppDatabase) -> Bool {
        others.contains { account in
            guard let link = try? db.cloudMeeting(id, account: account) else { return false }
            return link.audioPending && link.dirty == 0
        }
    }

    /// 整個錄音檔的 SHA-256（一小時的 WAV 有幾百 MB），在背景算
    nonisolated private static func sha256(_ file: URL) async throws -> String {
        try await Task.detached { try CloudAudio.sha256(file) }.value
    }

    private func push(_ id: Int64, account: String, model: AppModel) async throws {
        let db = model.db
        guard let cloud = try db.cloudMeeting(id, account: account), let updatedAt = try db.meeting(id)?.updatedAt else { return }
        let (cloudId, baseRevision) = try db.beginCloudUpload(id, account: account)
        // 內容版本：同一份修改從兩邊到時認得出來（design §124.7）。還沒有的（沒改過、舊版拉下來的）先給一個：
        // 不帶的話另一台從兩邊拉到時認不出是同一份，會互相再推一次。
        // 要在內容之前讀：打包、轉錄音的這段時間又改了，帶的是這一份的版本，那次修改再傳一次時是新的版本。
        // 晚讀的話別台拿到「舊的內容、新的版本」，之後看到同一個版本就不再下載，一直停在舊的（design §117.3）
        var version = try db.cloudVersion(id)
        if version == nil {
            version = UUID().uuidString.lowercased()
            try db.setCloudVersion(id, version, editedAt: updatedAt)
        }
        // 改的時間：兩台都改了時以最後改的為準（design §117.4）
        let editedAt = try db.cloudEditedAt(id)
        let bundle = try model.exportBundle(meetingId: id)
        let meeting = bundle.meeting
        let temp = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: temp) }
        let content = temp.appendingPathComponent("content.shiyin")
        try await Task.detached { try MeetingPackage.export(bundle, to: content, includeAudio: false) }.value

        // 錄音：這台的檔跟上次傳的一樣就沿用；這台沒有錄音（被資料保留刪了）也沿用雲端的。
        // 等著下載的也沿用：這台的還是別台編輯之前的那一份
        var audio = RecordAudio.none
        var audioSha = cloud.audioSha, audioLocal = cloud.audioLocal
        if !cloud.audioPending, meeting.hasAudio, FileManager.default.fileExists(atPath: meeting.audioURL.path), let signature = CloudAudio.signature(meeting.audioURL) {
            if signature == cloud.audioLocal, cloud.audioSha != nil {
                audio = .keep
            } else if let same = try db.cloudLinks(id).first(where: { $0.audioLocal == signature && $0.audioSha != nil }), let sha = same.audioSha,
                      try await Self.sha256(meeting.audioURL) == sha {
                // 這台的錄音就是另一邊下載來的那份（壓縮過的 AAC）：直接用，不重新壓縮（design §124.7）。
                // 要比過內容：另一邊是這台自己上傳的話，那邊記的 sha 是壓縮後的檔，跟這台的原始檔（WAV、原本的 m4a）不一樣
                let bytes = Int64((try meeting.audioURL.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
                audio = .file(CloudAudio.Encoded(url: meeting.audioURL, bytes: bytes, sha256: sha, channels: CloudAudio.channels(meeting.audioURL)))
                (audioSha, audioLocal) = (sha, signature)
            } else {
                let encoded = try await CloudAudio.encode(meeting.audioURL, to: temp.appendingPathComponent("audio.m4a"))
                audio = .file(encoded)
                (audioSha, audioLocal) = (encoded.sha256, signature)
            }
        } else if cloud.audioSha != nil {
            audio = .keep
        }
        var meta: [String: Any] = [
            "title": meeting.displayTitle, "meetingDate": meeting.meetingDate, "language": meeting.language, "createdAt": meeting.createdAt,
            "folderId": try db.folderCloudId(meeting.folderId) ?? NSNull(), "trashedAt": meeting.deletedAt ?? NSNull(),
        ]
        if let duration = meeting.durationSeconds { meta["durationSeconds"] = duration }
        meta["version"] = version
        meta["editedAt"] = editedAt
        // 所在的資料夾是共用的：帶 sharedFolder（design §126.1，只有伺服器）
        let sharedFolder = channel == .server ? try db.sharedFolderCloudId(meeting.folderId) : nil
        switch try await remote.put(cloudId, base: baseRevision, meta: meta, content: content, audio: audio, sharedFolder: sharedFolder) {
        case .done(let revision):
            try db.finishCloudUpload(id, account: account, revision: revision, audioSha: audioSha, audioLocal: audioLocal, started: cloud.audioLocal)
            retried.remove(id)
        case .conflict(let remote):
            if remote < 0 {
                // 雲端已經刪了、這台改過（design §117.4）：改過的留著，用新的雲端 id 重新存上去
                try db.newCloudIdentity(id, account: account)
            } else {
                // 拉完到推之間別台先存了：維持要上傳，再一輪拉下來比時間
                try db.failCloudUpload(id, account: account)
            }
            if retried.insert(id).inserted { again = true }
        case .full(let used, let quota, let message):
            phase = .full(used: used, quota: quota)
            throw EnterpriseServer.Failure.server(kind: "too_large", message: message)
        }
    }

    // MARK: 下載

    /// 還沒有的錄音（新電腦、雲端換了錄音）：一場一場下載，打開的那場先（design §117.3）
    private func downloadAudio(_ account: String, model: AppModel) async throws {
        let db = model.db
        var pending = roundFailures.begin(.audio, try db.cloudAudioPending(account), id: { String($0) })
        if let selected = model.selection, let index = pending.firstIndex(of: selected) { pending.insert(pending.remove(at: index), at: 0) }
        for id in pending {
            try checkAccount(account)
            do {
                guard try await downloadAudio(id, account: account, model: model) else { continue }
                roundFailures.succeeded(.audio, String(id))
            } catch is RecordsRemoteNotReady {
                continue   // 雲端的這場剛好在換錄音、別台剛好又存了一版：這場下一輪再來，其他場照樣下載、這一輪不算失敗
            } catch {
                // 這場的錄音有問題（伺服器上的檔案壞了、解不開、寫不進來）：其他場照樣下載
                if await stopsRound(error) { throw error }
                guard carryOn(.audio, String(id), error) else { return }
            }
        }
    }

    /// 兩邊都在等錄音、等的不是同一份，這一邊（link）又有還沒傳的修改：那些修改可能就是另一邊套用進來的，現在的逐字稿配的是那邊的錄音。
    /// 這一邊的先不下載，不然是剪過的逐字稿配舊的錄音，還會蓋掉那邊的；那邊的下載好，這一邊就不用等了（setCloudAudioFile，design §124.7）
    nonisolated static func yieldsAudio(_ link: AppDatabase.CloudMeeting, to others: [String], db: AppDatabase) -> Bool {
        link.dirty != 0 && others.contains { account in
            guard let other = try? db.cloudMeeting(link.id, account: account) else { return false }
            return other.audioPending && other.audioSha != link.audioSha
        }
    }

    /// 下載一場的錄音、換上去。回傳 false：這一輪不用（在編輯、要等另一邊的）。這場還有沒傳的修改也下載：等著下載的是雲端那一份，
    /// 這台自己剪過、還原過的不會在等（那時 audio_local 就清掉了）；不然傳不上去的那場錄音永遠不會來
    private func downloadAudio(_ id: Int64, account: String, model: AppModel) async throws -> Bool {
        let db = model.db
        // 編輯會議的畫面正在播、正在剪這份錄音：不能換掉
        func usesAudio(_ id: Int64) -> Bool { model.editingMeeting == id || model.applyingEdit == id }
        guard let cloud = try db.cloudMeeting(id, account: account), let cloudId = cloud.cloudId, let revision = cloud.revision,
              let sha = cloud.audioSha, var meeting = try db.meeting(id), !usesAudio(id), !Self.yieldsAudio(cloud, to: otherSides(id), db: db)
        else { return false }
        let file = try await remote.audio(cloudId, revision: revision, sha: sha)
        defer { try? FileManager.default.removeItem(at: file) }   // 搬走了就沒有
        try checkAccount(account)
        // 下載的這幾分鐘這場刪了、換了錄音、正在編輯、另一邊套用了換過錄音的版本：這次的不放，下一輪照新的狀態來
        guard let current = try db.cloudMeeting(id, account: account), current.cloudId == cloudId, current.audioSha == sha, current.audioPending,
              try db.meeting(id)?.audioFile == meeting.audioFile, !usesAudio(id), !Self.yieldsAudio(current, to: otherSides(id), db: db)
        else { return true }
        let old = meeting.hasAudio ? meeting.audioURL : nil
        meeting.audioFile = "\(id).m4a"
        if FileManager.default.fileExists(atPath: meeting.audioURL.path) { try FileManager.default.removeItem(at: meeting.audioURL) }
        try FileManager.default.moveItem(at: file, to: meeting.audioURL)
        if let old, old != meeting.audioURL { try? FileManager.default.removeItem(at: old) }
        // 換了錄音檔名會被 trigger 標成改過：這是雲端的那份，這一邊不用再傳（別的帳號沒有這份的轉過去）
        try db.setCloudAudioFile(id, file: meeting.audioFile, account: account, cloudId: cloudId, revision: revision, sha: sha,
                                 local: CloudAudio.signature(meeting.audioURL))
        if model.selection == id {
            model.player.unload()   // 檔名沒有變，播放器還留著換掉之前的那一份：長度、聲音都對不上新的逐字稿
            model.reloadDetail(forceAudio: true)
        }
        Self.all.filter { $0 !== self }.forEach { $0.changed() }   // 等這份錄音的另一邊（awaitsAudio）可以傳了
        #if os(macOS)
        // iPhone 關掉雲端處理時錄的（R147.4、design §124.3）：只有即時逐字稿、還沒正式轉錄，就在這台轉錄、之後照常整理
        if try db.segments(id).isEmpty, try !db.activeJobs().contains(where: { $0.meetingId == id }) {
            _ = try db.enqueue(id, kind: .transcribe)
            model.runner.wake()
            log.info("cloud: queued transcription for a synced recording")
        }
        #endif
        return true
    }

    /// 用了多少（設定頁顯示）。回傳問得到嗎：也用來分辨是網路斷了，還是只有那一場的檔案有問題（stopsRound）
    @discardableResult private func refreshUsage() async -> Bool {
        guard let usage = await remote.usage() else { return false }
        self.usage = usage
        return true
    }

    #if DEBUG
    /// shiyinctl cloud state：帳號、開關、階段、每場的同步狀態（標題給測試比對用，DEBUG 才有）
    func debugState(_ model: AppModel) -> [String: Any] {
        var state: [String: Any] = ["account": account ?? NSNull(), "enabled": enabled, "synced": counts.synced, "pending": counts.pending,
                                    "running": running, "stuck": stuck.map { "\($0.stage.rawValue) \($0.id)" }.sorted(),
                                    "givenUp": stuck.filter { roundFailures.givenUp($0.stage, $0.id) }.map { "\($0.stage.rawValue) \($0.id)" }.sorted()]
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
