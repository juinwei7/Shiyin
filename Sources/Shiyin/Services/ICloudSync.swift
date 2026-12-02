import AppKit
import CloudKit
import Foundation

/// iCloud 同步（R147、design §124.1）：開關、iCloud 帳號的狀態、使用者的 id、這次開 app 的金鑰和用量。
/// 開關和使用者的 id 記在 SHIYIN_HOME/icloud-sync.json（跟著這份資料，不放共用的設定）
@MainActor @Observable
final class ICloudSync {
    static let shared = ICloudSync(file: Paths.home.appendingPathComponent("icloud-sync.json"))

    enum Status: Equatable {
        case checking
        case available
        case noAccount
        case restricted
        case temporarilyUnavailable
        /// 這個版本沒有 iCloud 的權限（ad-hoc、自簽的 Mac 版）
        case unsupportedBuild
        case failed(String)
    }

    nonisolated static let containerID = "iCloud.com.weiwei.shiyin"

    /// 拾音的 zone；DEBUG 可以用 SHIYIN_ICLOUD_ZONE 換一個（測試不碰使用者的，design §124.6）
    nonisolated static var zoneName: String {
        #if DEBUG
        if let zone = ProcessInfo.processInfo.environment["SHIYIN_ICLOUD_ZONE"], !zone.isEmpty { return zone }
        #endif
        return "Shiyin"
    }

    /// 使用者打開了 iCloud 同步
    private(set) var isOn = false
    /// iCloud 使用者的 id（userRecordID 的 recordName）：上次拿到的，開 app 時不用等網路
    private(set) var user: String?
    private(set) var status: Status = .checking

    @ObservationIgnored let cache = CloudKitCache()
    @ObservationIgnored private let file: URL
    @ObservationIgnored private var started = false
    @ObservationIgnored private var prepared = false

    init(file: URL) {
        self.file = file
        load()
    }

    /// iCloud 同步的帳號（CloudRecords.icloud 的 account）：打開了、這台登入了 iCloud 才有
    var account: String? {
        guard isOn, Self.supported, let user else { return nil }
        switch status {
        case .noAccount, .restricted, .unsupportedBuild: return nil
        default: return "icloud \(user)"
        }
    }

    /// 開關能不能打開；不能的話是原因
    var blockedReason: String? {
        switch status {
        case .available: return nil
        case .checking: return String(localized: "正在確認 iCloud 帳號…")
        case .noAccount: return String(localized: "這台 Mac 沒有登入 iCloud：到「系統設定」登入 Apple 帳號、打開 iCloud")
        case .restricted: return String(localized: "這台裝置不允許使用 iCloud（家長控制、公司的管理設定）")
        case .temporarilyUnavailable: return String(localized: "iCloud 暫時不能用，稍後再試")
        case .unsupportedBuild: return String(localized: "這個版本不能用 iCloud 同步")
        case .failed(let message): return String(localized: "讀不到 iCloud 帳號：\(message)")
        }
    }

    // MARK: 權限、容器

    /// 有沒有 iCloud 的權限：ad-hoc、自簽版沒有，這時一建 CKContainer 拾音就會結束，完全不碰 CloudKit（design §124.1）
    nonisolated static let supported: Bool = {
        guard let task = SecTaskCreateFromSelf(nil),
              let value = SecTaskCopyValueForEntitlement(task, "com.apple.developer.icloud-services" as CFString, nil) else { return false }
        return CFGetTypeID(value) == CFArrayGetTypeID() || CFGetTypeID(value) == CFStringGetTypeID()
    }()

    @ObservationIgnored private lazy var container: CKContainer? = Self.supported ? CKContainer(identifier: Self.containerID) : nil

    var store: CloudKitDatabaseStore? {
        container.map { CloudKitDatabaseStore(database: $0.privateCloudDatabase, zoneID: CKRecordZone.ID(zoneName: Self.zoneName)) }
    }

    var remote: CloudKitRecordsRemote? { store.map { CloudKitRecordsRemote(store: $0, cache: cache) } }

    // MARK: 開 app、帳號

    /// 開 app 時（CloudRecords.start）：讀帳號、iCloud 帳號換了就重讀
    func start() {
        guard !started else { return }
        started = true
        guard Self.supported else {
            status = .unsupportedBuild
            return
        }
        NotificationCenter.default.addObserver(forName: .CKAccountChanged, object: nil, queue: .main) { _ in
            Task { @MainActor in await ICloudSync.shared.refresh() }
        }
        Task { await refresh() }
    }

    /// 重讀 iCloud 帳號的狀態、使用者的 id；換了人是另一個帳號（design §124.3）
    func refresh() async {
        guard let container else {
            status = .unsupportedBuild
            return
        }
        let before = account
        do {
            switch try await container.accountStatus() {
            case .available:
                let id = try await container.userRecordID().recordName
                if id != user {
                    user = id
                    cache.key = nil
                    cache.sizes = [:]
                    cache.complete = false
                    prepared = false
                    save()
                }
                status = .available
            case .noAccount: status = .noAccount
            case .restricted: status = .restricted
            case .temporarilyUnavailable: status = .temporarilyUnavailable
            default: status = .temporarilyUnavailable
            }
        } catch {
            log.error("icloud account check failed: \(error.logSummary, privacy: .public)")
            status = .failed(error.localizedDescription)
        }
        if isOn, status == .available { registerForNotifications() }
        if account != before { CloudRecords.icloud.accountChanged() }
    }

    /// 一輪開始前（CloudKitRecordsRemote.prepare 之前）：zone、通知的訂閱，這次開 app 做一次
    func prepare() async {
        guard !prepared, let store else { return }
        do {
            try await store.prepare()
            prepared = true
        } catch {
            log.error("icloud prepare failed: \(error.logSummary, privacy: .public)")
        }
    }

    // MARK: 開關

    func setOn(_ on: Bool) {
        guard on != isOn else { return }
        isOn = on
        save()
        if on { registerForNotifications() }
        CloudRecords.icloud.accountChanged()
    }

    /// CloudKit 的通知（design §124.3）：打開了才登記（要 aps-environment 的權限）
    private func registerForNotifications() {
        NSApplication.shared.registerForRemoteNotifications()
    }

    /// 收到的遠端通知是不是 CloudKit 的（Mac 的 AppDelegate、iPhone 的 PushAppDelegate 問）
    nonisolated static func isCloudKitNotification(_ userInfo: [AnyHashable: Any]) -> Bool {
        CKNotification(fromRemoteNotificationDictionary: userInfo) != nil
    }

    // MARK: 檔案

    private struct Stored: Codable {
        var on: Bool
        var user: String?
    }

    private func load() {
        guard let data = try? Data(contentsOf: file), let stored = try? JSONDecoder().decode(Stored.self, from: data) else { return }
        (isOn, user) = (stored.on, stored.user)
    }

    private func save() {
        do {
            try JSONEncoder().encode(Stored(on: isOn, user: user)).write(to: file, options: .atomic)
        } catch {
            log.error("icloud settings not saved: \(error.logSummary, privacy: .public)")
        }
    }
}
