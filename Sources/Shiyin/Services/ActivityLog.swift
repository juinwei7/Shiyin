import Foundation
import Observation

/// 動態（R146、design §123.1）：這台的事（錄音、轉錄、整理完成…）和登入的伺服器發的公告，新的在前。
/// 存在 SHIYIN_HOME/activity.json（D234，不進資料庫）；檔案不在、讀不了、格式不對都當成空的
@MainActor @Observable
final class ActivityLog {
    static let shared = ActivityLog(file: Paths.home.appendingPathComponent("activity.json"))

    enum Kind: String, Codable {
        case recorded, transcribed, transcribeFailed, draft, summarized, summarizeFailed, serverFallback, shared, announcement
        case downloadFailed   // 從網址匯入的下載失敗（R156.7）
    }

    struct Item: Codable, Identifiable, Equatable {
        var id: String
        var kind: Kind
        /// 這台收到、發生的時間：排序、算有沒有看過都用它
        var date: Date
        var meetingId: Int64?
        /// 當時的會議標題（會議刪了才用，平常顯示現在的標題）；分享的是分享的標題
        var title: String?
        /// 錯誤的第一行、待確認幾題、自動停止的原因（idle、timer、meetingEnd、brief）、分享的人
        var detail: String?
        var shareId: String?
        /// 分享的內容更新了（不是第一次分享）
        var updated: Bool?
        var announcement: Announcement?
    }

    struct Announcement: Codable, Equatable {
        enum Level: String, Codable { case info, maintenance, important }
        /// 伺服器的 key（同雲端紀錄的帳號：網址＋信箱，CloudRecords.accountKey）
        var server: String
        var id: String
        var level: Level
        var title: String
        var body: String
        var url: URL?
        var publishedAt: Date?
        var startsAt: Date?
        var endsAt: Date?
        /// 拾音雲端會推播到 iPhone 的（iPhone 登記過推播時，拿到這則不再跳本地通知，design §123.3）
        var push: Bool? = nil

        var key: String { "\(server) \(id)" }
    }

    static let maxItems = 200
    static let maxAge: TimeInterval = 30 * 86400
    /// 一次拿到很多則新的公告（例如第一次登入）時最多跳幾則通知，其他的只在動態裡
    static let maxNotifications = 3

    private(set) var items: [Item] = []
    private(set) var lastSeen: Date = .distantPast
    /// 刪掉的公告（key）：之後拿到同一則不再加
    private var dismissed: [String] = []
    /// 新的公告：跳系統通知（AppModel 接到 Notifier）
    @ObservationIgnored var onNewAnnouncement: ((Item) -> Void)?

    private let file: URL

    init(file: URL) {
        self.file = file
        load()
    }

    var hasUnseen: Bool { items.contains { $0.date > lastSeen } }

    // MARK: 這台的事

    /// 錄音存好、排了轉錄（reason：idle、timer、meetingEnd 是自動停止的原因；brief 是太短、放到垃圾桶的，沒有排轉錄）
    func recorded(meetingId: Int64, title: String, reason: String?) {
        add(Item(id: UUID().uuidString, kind: .recorded, date: Date(), meetingId: meetingId, title: title, detail: reason))
    }

    func jobFinished(_ kind: Kind, meetingId: Int64, title: String, detail: String? = nil) {
        add(Item(id: UUID().uuidString, kind: kind, date: Date(), meetingId: meetingId, title: title, detail: detail))
    }

    func serverFallback(meetingId: Int64, title: String) {
        add(Item(id: UUID().uuidString, kind: .serverFallback, date: Date(), meetingId: meetingId, title: title))
    }

    /// 有人分享了會議：同一場分享只留最新的一條
    func shared(id: String, title: String, from: String, updated: Bool) {
        items.removeAll { $0.kind == .shared && $0.shareId == id }
        add(Item(id: UUID().uuidString, kind: .shared, date: Date(), title: title, detail: from, shareId: id, updated: updated))
    }

    private func add(_ item: Item) {
        items.insert(item, at: 0)
        save()
    }

    // MARK: 看過、刪除

    /// 打開動態：回傳這次算新的那幾條（照樣標著），之後都算看過
    func opened() -> Set<String> {
        let unseen = Set(items.filter { $0.date > lastSeen }.map(\.id))
        lastSeen = Date()
        save()
        return unseen
    }

    func delete(_ id: String) {
        guard let index = items.firstIndex(where: { $0.id == id }) else { return }
        if let announcement = items[index].announcement { dismiss(announcement.key) }
        items.remove(at: index)
        save()
    }

    func clear() {
        for item in items { if let announcement = item.announcement { dismiss(announcement.key) } }
        items = []
        save()
    }

    private func dismiss(_ key: String) {
        dismissed.removeAll { $0 == key }
        dismissed.append(key)
        if dismissed.count > Self.maxItems { dismissed.removeFirst(dismissed.count - Self.maxItems) }
    }

    // MARK: 公告（design §123.2）

    /// 這次從伺服器拿到的公告（已經檢查過，新的在前）放進動態：新的加、改了的更新、沒拿到的拿掉；
    /// server 是 nil（沒登入）時拿掉所有公告。回傳新加的（跳通知用）
    @discardableResult
    func mergeAnnouncements(_ list: [Announcement], server: String?) -> [Item] {
        var next = items
        let incoming = Dictionary(list.map { ($0.key, $0) }, uniquingKeysWith: { first, _ in first })
        // 別台伺服器的、撤掉或過期的
        next.removeAll { item in
            guard let announcement = item.announcement else { return false }
            return announcement.server != server || incoming[announcement.key] == nil
        }
        var added: [Item] = []
        let now = Date()
        for announcement in list where announcement.server == server {
            if let index = next.firstIndex(where: { $0.announcement?.key == announcement.key }) {
                next[index].announcement = announcement
            } else if !dismissed.contains(announcement.key), !added.contains(where: { $0.announcement?.key == announcement.key }) {
                added.append(Item(id: "announcement \(announcement.key)", kind: .announcement, date: now, announcement: announcement))
            }
        }
        next.insert(contentsOf: added, at: 0)
        if next != items {
            items = next
            save()
        }
        return added
    }

    @ObservationIgnored private var lastFetch = Date.distantPast
    @ObservationIgnored private var fetching = false
    @ObservationIgnored private var knownServer: String??

    /// 目前登入的伺服器（網址＋信箱）
    private var serverKey: String? {
        let server = EnterpriseServer.shared
        guard let url = server.savedURL, let email = server.account?.email else { return nil }
        return CloudRecords.accountKey(url, email: email)
    }

    /// 登入、登出、換帳號之後（AppModel.refreshEnvironment）：馬上拿一次，原本那台的公告拿掉。
    /// 同一個帳號重新登入也算（登入失效後再登入：中間的失效不一定經過這裡，所以比登入的次數，不比登入狀態）
    func accountChanged() {
        let key = serverKey.map { "\($0) \(EnterpriseServer.shared.loginGeneration)" }
        guard knownServer != .some(key) else { return }
        knownServer = .some(key)
        Task { await refreshAnnouncements(force: true) }
    }

    /// 跟登入的伺服器拿公告（啟動、回到前景、登入之後、每 15 分鐘）；60 秒內不重拿（force 不管）。
    /// 拿不到（連不上、伺服器錯誤）這次略過，動態不動；舊的伺服器回 404 當成沒有公告
    func refreshAnnouncements(force: Bool = false) async {
        let server = EnterpriseServer.shared
        guard let key = serverKey else {
            mergeAnnouncements([], server: nil)
            return
        }
        guard server.isSignedIn, !fetching, force || Date().timeIntervalSince(lastFetch) >= 60 else { return }
        fetching = true
        defer { fetching = false }
        lastFetch = Date()
        do {
            let (data, response) = try await server.call("GET", "api/v1/announcements", timeout: 15, expireOnForbidden: false)
            // 中途登出、換了帳號：這次的不算
            guard serverKey == key else { return }
            let list: [Announcement]
            switch response.statusCode {
            case 200: list = Self.parseAnnouncements(data, server: key)
            case 404: list = []
            default: return
            }
            let added = mergeAnnouncements(list, server: key)
            for item in added.prefix(Self.maxNotifications) { onNewAnnouncement?(item) }
        } catch {
            log.error("announcements failed: \(error.localizedDescription)")
        }
    }

    /// 伺服器回的公告（design §123.2 的檢查，Windows 同一個規則，測試資料 shared/fixtures/announcements.json）
    nonisolated static func parseAnnouncements(_ data: Data, server: String) -> [Announcement] {
        guard let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let list = root["announcements"] as? [Any] else { return [] }
        var result: [Announcement] = []
        for case let entry as [String: Any] in list {
            guard result.count < 50 else { break }
            let id = (entry["id"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let title = (entry["title"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            guard !id.isEmpty, id.utf16.count <= 100, !title.isEmpty, !result.contains(where: { $0.id == id }) else { continue }
            let body = (entry["body"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let url = (entry["url"] as? String).flatMap { $0.hasPrefix("https://") ? URL(string: $0) : nil }
            result.append(Announcement(server: server, id: id, level: (entry["level"] as? String).flatMap(Announcement.Level.init) ?? .info,
                                       title: Self.prefix(title, 200), body: Self.prefix(body, 4000), url: url,
                                       publishedAt: Self.date(entry["publishedAt"]), startsAt: Self.date(entry["startsAt"]),
                                       endsAt: Self.date(entry["endsAt"]), push: entry["push"] as? Bool == true ? true : nil))
        }
        return result
    }

    /// 前 n 個 UTF-16 單位（Windows 的 string 長度同一個算法）；切在代理對中間時少留那半個
    nonisolated private static func prefix(_ text: String, _ limit: Int) -> String {
        guard text.utf16.count > limit else { return text }
        var index = text.utf16.index(text.utf16.startIndex, offsetBy: limit)
        if String.Index(index, within: text.unicodeScalars) == nil { index = text.utf16.index(before: index) }
        return String(text.unicodeScalars[..<index])
    }

    nonisolated static func date(_ value: Any?) -> Date? {
        guard let text = value as? String else { return nil }
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let date = formatter.date(from: text) { return date }
        formatter.formatOptions = [.withInternetDateTime]
        return formatter.date(from: text)
    }

    // MARK: 檔案

    private struct Stored: Codable {
        var version = 1
        var lastSeen: Date?
        var dismissed: [String]?
        var items: [Lenient]?
    }

    /// 一條讀不懂（之後的版本多了種類）就略過那一條，不要整份當成壞掉
    private struct Lenient: Codable {
        var item: Item?
        init(_ item: Item) { self.item = item }
        init(from decoder: Decoder) throws { item = try? Item(from: decoder) }
        func encode(to encoder: Encoder) throws { try item?.encode(to: encoder) }
    }

    private func load() {
        guard let data = try? Data(contentsOf: file), let stored = try? Self.decoder.decode(Stored.self, from: data) else { return }
        lastSeen = stored.lastSeen ?? .distantPast
        dismissed = stored.dismissed ?? []
        items = (stored.items ?? []).compactMap(\.item)
        prune()
    }

    private func save() {
        prune()
        let stored = Stored(lastSeen: lastSeen == .distantPast ? nil : lastSeen, dismissed: dismissed, items: items.map(Lenient.init))
        do {
            try Self.encoder.encode(stored).write(to: file, options: .atomic)
        } catch {
            log.error("activity save failed: \(error.localizedDescription)")
        }
    }

    /// 最近 200 條、30 天內的
    private func prune() {
        let cutoff = Date().addingTimeInterval(-Self.maxAge)
        items = Array(items.filter { $0.date >= cutoff }.prefix(Self.maxItems))
    }

    private static let encoder: JSONEncoder = {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys]
        encoder.dateEncodingStrategy = .custom { date, encoder in
            let formatter = ISO8601DateFormatter()
            formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
            var container = encoder.singleValueContainer()
            try container.encode(formatter.string(from: date))
        }
        return encoder
    }()

    private static let decoder: JSONDecoder = {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .custom { decoder in
            let container = try decoder.singleValueContainer()
            let text = try container.decode(String.self)
            guard let date = ActivityLog.date(text) else {
                throw DecodingError.dataCorruptedError(in: container, debugDescription: "date")
            }
            return date
        }
        return decoder
    }()
}

extension ActivityLog {
    /// 動態的時間：「剛剛」「5 分鐘前」「昨天」「12/1」
    static func when(_ date: Date, now: Date = Date()) -> String {
        let calendar = Calendar.current
        if now.timeIntervalSince(date) < 60 { return String(localized: "剛剛") }
        if calendar.isDate(date, inSameDayAs: now) {
            let formatter = RelativeDateTimeFormatter()
            formatter.unitsStyle = .full
            return formatter.localizedString(for: date, relativeTo: now)
        }
        if let yesterday = calendar.date(byAdding: .day, value: -1, to: now), calendar.isDate(date, inSameDayAs: yesterday) {
            return String(localized: "昨天")
        }
        let formatter = DateFormatter()
        formatter.setLocalizedDateFormatFromTemplate(calendar.isDate(date, equalTo: now, toGranularity: .year) ? "Md" : "yMd")
        return formatter.string(from: date)
    }
}

// MARK: - 顯示的字（Mac、iPhone 共用；Windows 同一套字）

extension ActivityLog.Item {
    /// 標題、說明；meeting 是資料庫裡現在的那場（刪了是 nil，用存的標題）
    func display(meeting: Meeting?) -> (title: String, detail: String) {
        let name = meeting?.displayTitle ?? title ?? ""
        switch kind {
        case .recorded:
            var detail = [name, TimeFormat.duration(meeting?.durationSeconds)].filter { !$0.isEmpty }.joined(separator: " · ")
            switch self.detail {
            case "idle": detail += "\n" + String(localized: "30 分鐘沒有人說話，已自動停止")
            case "timer": detail += "\n" + String(localized: "已到設定的時間，自動停止")
            case "meetingEnd": detail += "\n" + String(localized: "會議結束，已自動停止")
            case "brief": detail += "\n" + String(localized: "不到 1 分鐘就結束了，已移到垃圾桶")   // 自動開始的（R184.4）
            default: break
            }
            return (String(localized: "錄音完成"), detail)
        case .transcribed:
            return (String(localized: "轉錄完成"), name)
        case .transcribeFailed:
            return (String(localized: "轉錄失敗"), self.detail.map { String(localized: "\(name)：\($0)") } ?? name)
        case .draft:
            return (String(localized: "會議紀錄草稿好了"), name)
        case .summarized:
            let count = Int(self.detail ?? "") ?? 0
            return (String(localized: "會議紀錄整理好了"), count > 0 ? String(localized: "\(name)，有 \(count) 題待確認") : name)
        case .summarizeFailed:
            return (String(localized: "整理失敗"), self.detail.map { String(localized: "\(name)：\($0)") } ?? name)
        case .downloadFailed:
            return (String(localized: "下載失敗"), self.detail.map { String(localized: "\(name)：\($0)") } ?? name)
        case .serverFallback:
            // 拾音雲端用中性的說法（R164；顯示時才組字，不知道當時有沒有網路）
            return (EnterpriseServer.named(String(localized: "企業伺服器連不上，已改在這台電腦轉錄"), cloud: String(localized: "拾音雲端忙碌中，已改在這台電腦轉錄")), name)
        case .shared:
            return (String(localized: "\(self.detail ?? "")分享了「\(title ?? "")」給你"),
                    updated == true ? String(localized: "分享的內容更新了，可以再匯入一次") : String(localized: "在側欄的「與我分享」匯入"))
        case .announcement:
            guard let announcement else { return ("", "") }
            return (announcement.shownTitle, announcement.summary)
        }
    }

    /// 圖示（SF Symbols，跟字同色）
    var symbol: String {
        switch kind {
        case .recorded: "waveform"
        case .transcribed: "text.quote"
        case .draft, .summarized: "doc.text"
        case .transcribeFailed, .summarizeFailed, .downloadFailed: "exclamationmark.triangle"
        case .serverFallback: "icloud.slash"
        case .shared: "person.2"
        case .announcement:
            switch announcement?.level ?? .info {
            case .info: "megaphone"
            case .maintenance: "wrench.and.screwdriver"
            case .important: "exclamationmark.circle"
            }
        }
    }
}

extension ActivityLog.Announcement {
    /// 維護時間「12/5 22:00～12/6 02:00」（沒有時間是 nil）
    var window: String? {
        guard startsAt != nil || endsAt != nil else { return nil }
        let formatter = DateFormatter()
        formatter.setLocalizedDateFormatFromTemplate("MdHHmm")
        let text = [startsAt, endsAt].map { $0.map(formatter.string(from:)) ?? "" }.joined(separator: "～")  // l10n-skip
        return String(localized: "維護時間：\(text)")
    }

    /// 介面上的標題、內容：伺服器給的中文是繁體，簡體介面轉成簡體（design §123.2）
    var shownTitle: String { Self.ui(title) }
    var shownBody: String { Self.ui(body) }

    private static func ui(_ text: String) -> String {
        MeetingLanguage.simplifiedInterface ? ChineseScript.toSimplifiedUI(text) : text
    }

    /// 清單上的說明：維護的先寫時間，再接內容的第一段
    var summary: String {
        let first = shownBody.components(separatedBy: "\n").first { !$0.trimmingCharacters(in: .whitespaces).isEmpty } ?? ""
        return [level == .maintenance ? window : nil, first].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: "\n")
    }
}
