import AppKit
import CryptoKit
import Foundation
import IOKit
import os

/// 企業伺服器（design §36、R49～R52）：網址、登入（伺服器的登入頁＋OAuth 授權碼＋PKCE，D121）、換 token、呼叫 API。
/// 網址和帳號（信箱、名字、伺服器名稱，不是密鑰）存 UserDefaults，有帳號就算登入了；refresh token 只存在鑰匙圈（R49.6），
/// 第一次真的要呼叫伺服器時才讀（§22.1：不在啟動、打開設定頁時讀）；access token 只放記憶體
@MainActor
@Observable
final class EnterpriseServer {
    static let shared = EnterpriseServer()

    static let urlKey = "enterpriseServerURL"

    /// 登入的網址、帳號、工作區存的地方：平常是共用的設定；DEBUG 可以用環境變數 SHIYIN_DEBUG_LOGIN_SUITE 換成另一份
    /// （測登入時不動到使用者正在用的拾音：共用的設定是即時讀的，design §124.6）
    nonisolated static var loginDefaults: UserDefaults {
        #if DEBUG
        if let suite = ProcessInfo.processInfo.environment["SHIYIN_DEBUG_LOGIN_SUITE"], !suite.isEmpty, let defaults = UserDefaults(suiteName: suite) {
            return defaults
        }
        #endif
        return .standard
    }
    nonisolated static let accountKey = "enterpriseServerAccount"
    static let keychainAccount = "enterpriseServer"
    /// 這版 app 說的 API 版本（M§36.2）
    static let apiVersion = 1
    nonisolated static let callbackScheme = "shiyin"
    nonisolated static let redirectURI = "shiyin://auth"

    /// 換 token 時帶的這台電腦的代號（伺服器算同時登入的電腦用，design §36.2、D272）：硬體 UUID 加伺服器的主機名稱取 SHA-256。
    /// 電腦名稱會變（macOS 遇到同名的電腦自動改成「MacBook Pro (2)」），代號不會；每台伺服器拿到的不一樣，也看不出硬體 UUID
    nonisolated static func deviceKey(for base: URL) -> String {
        let digest = SHA256.hash(data: Data("shiyin-device|\(displayHost(base).lowercased())|\(deviceSeed)".utf8))  // l10n-skip
        return digest.prefix(16).map { String(format: "%02x", $0) }.joined()
    }

    /// 硬體 UUID；讀不到（不該發生）時用存在設定裡的隨機值
    private nonisolated static let deviceSeed: String = {
        let service = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("IOPlatformExpertDevice"))
        if service != 0 {
            defer { IOObjectRelease(service) }
            if let uuid = IORegistryEntryCreateCFProperty(service, kIOPlatformUUIDKey as CFString, kCFAllocatorDefault, 0)?.takeRetainedValue() as? String,
               !uuid.isEmpty { return uuid }
        }
        if let saved = UserDefaults.standard.string(forKey: "deviceKeySeed") { return saved }  // l10n-skip
        let seed = UUID().uuidString
        UserDefaults.standard.set(seed, forKey: "deviceKeySeed")  // l10n-skip
        return seed
    }()

    /// 公司伺服器的模組（R142、design §114）：模組沒開、舊的伺服器沒有這幾段
    struct Branding: Codable, Equatable {
        var name: String
        /// logo 的路徑（/branding/logo?v=<雜湊>）；沒有 logo 是 nil
        var logo: String?
    }
    struct DeviceRetention: Codable, Equatable {
        var audioDays: Int?
        var meetingDays: Int?
    }
    struct Watermark: Codable, Equatable {
        /// 範本：{company}、{name}、{email}、{time}
        var text: String
        var diagonal: Bool?
    }
    /// 伺服器把轉錄交給外部服務（R143、design §116）：provider 是 openai、gemini、compatible（公司自架）
    struct ExternalTranscription: Codable, Equatable {
        var provider: String
        var model: String?

        /// 隱私說明裡的名稱：「OpenAI（gpt-transcribe）」
        var label: String {
            let name = switch provider {
            case "openai": "OpenAI"
            case "gemini": "Google Gemini"
            default: String(localized: "公司自架的轉錄服務")
            }
            guard let model, !model.isEmpty else { return name }
            return MeetingLanguage.ui(zh: "\(name)（\(model)）", en: "\(name) (\(model))")  // l10n-skip
        }

        /// 接在中文句子裡：開頭、結尾是英文字時前後加空白（「送到 OpenAI（gpt-transcribe）轉錄」「送到公司自架的轉錄服務轉錄」）
        var phrase: String {
            let label = label
            return (label.first?.isASCII == true ? " " : "") + label + (label.last?.isASCII == true ? " " : "")
        }
    }

    /// 伺服器的 /api/v1/info
    struct Info: Codable, Equatable {
        struct Transcription: Codable, Equatable {
            var engine: String
            var languages: [String]
            /// 公司關掉伺服器轉錄時是 false（R50.9）；舊的伺服器沒有這個欄位 = 有提供
            var enabled: Bool?
            /// 伺服器用外部服務轉錄（R143）；在伺服器自己轉、舊的伺服器是 nil
            var external: ExternalTranscription?
        }
        var server: String
        var apiVersion: Int
        var minAppApi: Int
        var name: String
        var version: String
        var maxAudioSeconds: Int?
        var transcription: Transcription
        var llm: Bool
        /// 提問可以邊產生邊顯示（R161.9、design §36.2）：舊的伺服器沒有
        var llmStream: Bool?
        /// 公司讓不讓 AI 工具讀取會議（本地 MCP，R69.6）；沒有 = 允許
        var mcp: Bool?
        /// 分享會議（R125、design §99.2）：關著、舊的伺服器沒有這段
        var sharing: EnterpriseShares.Sharing?
        /// 拾音雲端（R136、design §109.2）：公司版沒有這個欄位
        var cloud: Bool?
        var branding: Branding?
        var deviceRetention: DeviceRetention?
        var watermark: Watermark?
        /// 雲端紀錄（R144、design §117.1）：公司打開了模組、雲端的方案有才有
        var records: Records?
        /// 共用資料夾（R151、design §126.1）：雲端紀錄和模組 archive 都打開才有
        var sharedFolders: Records?
    }
    struct Records: Codable, Equatable { var enabled: Bool? }

    /// 登入的帳號（不含密鑰）
    struct Account: Codable, Equatable {
        var email: String
        var name: String
        var serverName: String
        var engine: String
        var llm: Bool
        /// 伺服器支援提問邊產生邊顯示（R161.9）：不支援是 nil
        var llmStream: Bool?
        /// 伺服器的版本（回報問題用，R52.3）；4.2 以前存的帳號沒有
        var serverVersion: String?
        /// 公司關掉本地 MCP 時是 false（R69.6）；沒有 = 允許
        var mcp: Bool?
        /// 分享會議（R125）：伺服器沒開是 nil
        var sharing: EnterpriseShares.Sharing?
        /// 登入的是拾音雲端（R136）；公司的伺服器是 nil 或 false
        var cloud: Bool?
        /// 公司關掉伺服器轉錄時是 false（R50.9）；有提供是 nil
        var transcription: Bool?
        /// 公司的品牌、員工端的資料保留、匯出浮水印（R142）：模組沒開是 nil
        var branding: Branding?
        var deviceRetention: DeviceRetention?
        var watermark: Watermark?
        /// 伺服器用外部服務轉錄（R143）：在伺服器自己轉是 nil
        var transcriptionExternal: ExternalTranscription?
        /// 這個帳號可以用雲端紀錄（R144）；沒有是 nil
        var records: Bool?
        /// 公司打開了共用資料夾（R151）；沒有是 nil
        var sharedFolders: Bool?

        /// 頁面、選項上的公司名稱：品牌打開時是公司設定的名稱
        var companyName: String { branding?.name ?? serverName }
    }

    /// 帳號的種類（R136.1）：同時只能登入一個
    enum Kind: Equatable { case none, company, cloud }

    var kind: Kind { account.map { $0.cloud == true ? .cloud : .company } ?? .none }

    /// 存著的帳號是拾音雲端（`Shiyin --mcp`、錯誤訊息這些地方不一定有 EnterpriseServer，直接讀存著的帳號）
    /// 畫面上每一列都會問（named、狀態的字），存著的帳號沒變時用上次解出來的結果，不每次解碼
    nonisolated static var isCloud: Bool {
        guard let data = Self.loginDefaults.data(forKey: accountKey) else { return false }
        return isCloudCache.withLock { cache in
            if let cached = cache, cached.data == data { return cached.cloud }
            let cloud = (try? JSONDecoder().decode(Account.self, from: data))?.cloud == true
            cache = (data, cloud)
            return cloud
        }
    }
    private nonisolated static let isCloudCache = OSAllocatedUnfairLock<(data: Data, cloud: Bool)?>(initialState: nil)

    /// 拾音雲端的問題給使用者看的中性說法（R164、design §109.8）：沒有網路時照實說，其他一律忙碌中；企業伺服器不用這句
    nonisolated static var cloudBusy: String {
        NetworkStatus.isOffline ? String(localized: "目前沒有網路，請連上網路後再試") : String(localized: "拾音雲端忙碌中，請稍後再試")
    }

    /// 介面上的字照登入的是哪一種寫（R136.9）：公司的字一字不改，雲端另一句
    nonisolated static func named(_ company: @autoclosure () -> String, cloud: @autoclosure () -> String) -> String {
        isCloud ? cloud() : company()
    }

    /// 選項、設定裡的名稱：「拾音雲端」或「企業伺服器（公司名稱）」
    var displayName: String {
        guard let account else { return String(localized: "企業伺服器") }
        return account.cloud == true ? String(localized: "拾音雲端") : String(localized: "企業伺服器（\(account.companyName)）")
    }

    /// 雲端的帳號、方案、用量（design §109.3）：只放記憶體，登入後、打開設定頁、用雲端的轉錄或整理完成後（AppModel.jobFinished）重拿
    private(set) var cloudAccount: CloudAccount?
    @ObservationIgnored private var cloudAccountFetched = Date.distantPast
    /// 第幾次拿帳號資料：比較早送出的比較晚回來時（強制重拿、換工作區），不要用舊的蓋掉新的
    @ObservationIgnored private var cloudAccountRequest = 0

    /// 公司的企業伺服器關掉了「讓 AI 工具讀取會議」（R69.6、design §44.1）。直接讀存著的帳號：`Shiyin --mcp` 不建 EnterpriseServer
    nonisolated static var mcpBlocked: Bool {
        guard let data = Self.loginDefaults.data(forKey: accountKey),
              let account = try? JSONDecoder().decode(Account.self, from: data) else { return false }
        return account.mcp == false
    }

    enum Status: Equatable {
        case signedOut
        case signedIn
        /// 登入失效（帳號被停用、離職、撤銷、30 天沒用）：用到伺服器的工作停著等重新登入（R49.4）
        case expired(String)
    }

    private(set) var account: Account?
    private(set) var status: Status = .signedOut {
        // 登入、失效、重新登入：整理工具「準備好了沒」要重算（R51.3；只看帳號的話，登入完成前算的會留著「登入已失效」）
        didSet { if status != oldValue { NotificationCenter.default.post(name: .summarizerStateChanged, object: nil) } }
    }

    @ObservationIgnored private var accessToken: String?
    @ObservationIgnored private var accessExpires = Date.distantPast
    @ObservationIgnored private var refreshing: Task<String, Error>?
    /// 公司沒有提供伺服器轉錄、設定還選著伺服器：AppModel 把轉錄改回本機的（R50.9）
    @ObservationIgnored var onServerTranscriptionOff: (() -> Void)?
    /// 登入、登出各加一：進行中的換 token 回來時登入已經換過了，就不能動到新的登入（design §36.2）；
    /// 動態、iPhone 的推播用它判斷重新登入了（design §123）
    @ObservationIgnored private(set) var loginGeneration = 0
    /// 換到了新的 refresh token 但鑰匙圈寫不進去：先留在記憶體用（舊的已經作廢），下次換 token 時再寫
    @ObservationIgnored private var unsavedRefresh: String?

    /// 公司的 logo（R142.1、design §114.2）：下載到 SHIYIN_HOME/cache/，帳號頁顯示；沒有是 nil
    private(set) var companyLogo: NSImage?

    private init() {
        if let data = Self.loginDefaults.data(forKey: Self.accountKey), let saved = try? JSONDecoder().decode(Account.self, from: data) {
            account = saved
            status = .signedIn
            companyLogo = Self.cachedLogo(saved.branding?.logo)
        }
    }

    // MARK: 公司的 logo（design §114.2）

    nonisolated static var logoDirectory: URL { Paths.home.appendingPathComponent("cache", isDirectory: true) }

    /// 快取的檔名帶 logo 網址的版本（v=）：公司換了 logo 就是另一個檔
    nonisolated static func logoFile(_ logo: String) -> URL? {
        guard let version = URLComponents(string: logo)?.queryItems?.first(where: { $0.name == "v" })?.value,
              !version.isEmpty, version.allSatisfy({ $0.isLetter || $0.isNumber }) else { return nil }
        return logoDirectory.appendingPathComponent("company-logo-\(version)")
    }

    nonisolated static func cachedLogo(_ logo: String?) -> NSImage? {
        guard let logo, let file = logoFile(logo), let data = try? Data(contentsOf: file) else { return nil }
        return NSImage(data: data)
    }

    /// 只收 PNG、JPEG，1 MB 以內（不收 SVG 這類可能帶程式的格式）
    nonisolated static func isLogoImage(_ data: Data) -> Bool {
        guard data.count <= 1_000_000, data.count > 8 else { return false }
        let head = [UInt8](data.prefix(8))
        return head == [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A] || head.prefix(3) == [0xFF, 0xD8, 0xFF]
    }

    /// 照帳號的 branding 更新 logo：沒有就刪掉快取；有新的版本就下載（失敗保留原本的圖示）
    func refreshLogo(base: URL) async {
        guard let logo = account?.branding?.logo, let file = Self.logoFile(logo),
              var components = URLComponents(url: base, resolvingAgainstBaseURL: false), let path = URLComponents(string: logo) else {
            Self.removeLogos(keeping: nil)
            companyLogo = nil
            return
        }
        if !FileManager.default.fileExists(atPath: file.path) {
            components.path = (components.path.hasSuffix("/") ? String(components.path.dropLast()) : components.path) + path.path
            components.queryItems = path.queryItems
            guard let url = components.url, let (data, response) = try? await URLSession.shared.data(for: URLRequest(url: url, timeoutInterval: 15)),
                  (response as? HTTPURLResponse)?.statusCode == 200, Self.isLogoImage(data) else { return }
            // 下載的這段時間登出、換了帳號或 logo：這張不是現在的，不存、不顯示
            guard account?.branding?.logo == logo else { return }
            try? FileManager.default.createDirectory(at: Self.logoDirectory, withIntermediateDirectories: true)
            guard (try? data.write(to: file, options: .atomic)) != nil else { return }
        }
        Self.removeLogos(keeping: file)
        companyLogo = Self.cachedLogo(logo)
    }

    nonisolated static func removeLogos(keeping: URL?) {
        let files = (try? FileManager.default.contentsOfDirectory(at: logoDirectory, includingPropertiesForKeys: nil)) ?? []
        for file in files where file.lastPathComponent.hasPrefix("company-logo-") && file.lastPathComponent != keeping?.lastPathComponent {
            try? FileManager.default.removeItem(at: file)
        }
    }

    var isSignedIn: Bool {
        #if DEBUG
        if Self.debugUnreachable { return true }
        #endif
        return account != nil && status == .signedIn
    }
    /// 有登入過（失效了也算）：設定頁顯示帳號、正式轉錄的選項照樣出現
    var hasAccount: Bool { account != nil }
    /// 伺服器支援提問邊產生邊顯示（R161.9、design §36.3）：有帳號而且 info 說支援
    var streamsLLM: Bool { account?.llmStream == true }
    /// 登出了（不是登入失效）：等伺服器的轉錄改回這台電腦（R49.5）
    var isSignedOut: Bool {
        #if DEBUG
        if Self.debugUnreachable { return false }
        #endif
        return account == nil
    }
    /// 伺服器有提供轉錄（R50.9）：有帳號，而且公司沒有關掉
    var transcribes: Bool { account.map { $0.transcription != false } ?? false }

    var savedURL: URL? {
        #if DEBUG
        if Self.debugUnreachable { return URL(string: "http://127.0.0.1:9") }
        #endif
        return Self.loginDefaults.string(forKey: Self.urlKey).flatMap { Self.normalized($0) }
    }
    /// 隱私說明用的主機名稱（design §36.5）
    var host: String { savedURL.map(Self.displayHost) ?? "" }

    // MARK: 網址

    /// 只接受 https；DEBUG 版可以用本機的 http（R49.2）。去掉結尾的 /，貼了 /api/v1/info、加入連結的 /join 之類的也去掉。
    /// 有帳號密碼（user:pass@）、主機是百分比編碼的非英文字的不接受（加入連結用來假裝成別的網站，design §36.2）
    nonisolated static func normalized(_ text: String) -> URL? {
        var value = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if !value.contains("://") { value = "https://" + value }
        while value.hasSuffix("/") { value.removeLast() }
        for suffix in ["/api/v1/info", "/api/v1", "/admin", "/login", "/join"] where value.hasSuffix(suffix) { value.removeLast(suffix.count) }
        guard let url = URL(string: value), let host = url.host(), !host.isEmpty, let scheme = url.scheme?.lowercased() else { return nil }
        guard (url.user() ?? "").isEmpty, (url.password() ?? "").isEmpty, displayHost(url).allSatisfy(\.isASCII) else { return nil }
        if scheme == "https" { return url }
        #if DEBUG
        if scheme == "http" && ["127.0.0.1", "localhost", "::1"].contains(host) { return url }
        #endif
        return nil
    }

    /// 給人看的主機名稱：國際化網域是 punycode（xn--…），長得像別的網站的字元騙不了人。
    /// host() 對國際化網域回傳百分比編碼，percentEncoded: false 才是 punycode
    nonisolated static func displayHost(_ url: URL) -> String {
        url.host(percentEncoded: false) ?? ""
    }

    /// 同一台伺服器（不管結尾的斜線、大小寫）
    nonisolated static func sameServer(_ a: URL, _ b: URL) -> Bool {
        a.absoluteString.lowercased().trimmingCharacters(in: CharacterSet(charactersIn: "/")) ==
            b.absoluteString.lowercased().trimmingCharacters(in: CharacterSet(charactersIn: "/"))
    }

    enum Failure: LocalizedError, Equatable {
        /// 伺服器回的東西解不開（分享的 API 共用）
        static var badResponse: Failure {
            .server(kind: "bad_response", message: EnterpriseServer.named(String(localized: "企業伺服器的回應不對"), cloud: EnterpriseServer.cloudBusy))
        }

        case invalidURL
        case notShiyin
        case serverTooOld
        case appTooOld
        case unreachable(String)
        case untrusted
        case loginExpired
        case forbidden(String)
        case denied(String)
        case server(kind: String, message: String)
        /// 雲端的額度用完（R136.7、design §109.4）
        case quotaExceeded(Quota)
        case cancelled

        var errorDescription: String? { text(cloud: EnterpriseServer.isCloud) }

        /// cloud：用雲端的說法（登入雲端的過程中還沒有存著的帳號，不能看 isCloud）
        func text(cloud: Bool) -> String {
            func named(_ company: @autoclosure () -> String, cloud cloudText: @autoclosure () -> String) -> String { cloud ? cloudText() : company() }
            switch self {
            case .invalidURL: return String(localized: "網址不對：要以 https:// 開頭，例如 https://shiyin.example.com")
            // 雲端的網址是內建的，不會是使用者打錯：回的東西不對就是路上被攔了（D299）
            case .notShiyin: return named(String(localized: "這個網址不是拾音的企業伺服器"), cloud: EnterpriseServer.cloudBusy)
            case .serverTooOld: return named(String(localized: "企業伺服器的版本太舊，請通知公司的管理者更新"), cloud: EnterpriseServer.cloudBusy)
            case .appTooOld: return String(localized: "拾音的版本太舊，請先更新拾音")
            case .unreachable(let raw):
                // 系統的錯誤說明自己有句號（「無法連接伺服器。」），放進括號會變成「（無法連接伺服器。）。」
                let detail = raw.trimmingCharacters(in: CharacterSet(charactersIn: "。.").union(.whitespaces))  // l10n-skip
                // 拾音雲端用中性的說法，系統的錯誤只進 log（R164）
                return named(String(localized: "連不到企業伺服器（\(detail)）。請確認網址，在公司外面要先連 VPN。"), cloud: EnterpriseServer.cloudBusy)
            case .untrusted: return named(String(localized: "企業伺服器的憑證不受這台 Mac 信任，請公司的管理者協助安裝憑證"),
                                          cloud: String(localized: "拾音雲端的憑證不受這台 Mac 信任：所在的網路可能攔截了連線，換一個網路再試"))
            case .loginExpired: return named(String(localized: "企業伺服器的登入已失效，請重新登入"), cloud: String(localized: "拾音雲端的登入已失效，請重新登入"))
            case .forbidden(let message), .denied(let message): return message
            case .server(_, let message): return message
            case .quotaExceeded(let quota): return quota.text
            case .cancelled: return String(localized: "已取消")
            }
        }

        var isQuota: Bool {
            if case .quotaExceeded = self { return true }
            return false
        }

        /// 只有伺服器說帳號被停用、不在允許的網域這類（kind forbidden）才是登入失效；額度用完、密碼不對（D221）、路上擋下的（D299）不登出
        var expiresLogin: Bool {
            if case .forbidden = self { return true }
            return false
        }

        /// 設定問題（登入失效、帳號被停用）：工作停著等，不算失敗（R49.4、R51.3）
        var isSetupProblem: Bool {
            switch self {
            case .loginExpired, .forbidden, .denied, .notShiyin, .serverTooOld, .appTooOld, .invalidURL, .untrusted: return true
            default: return false
            }
        }

        /// 暫時的問題：連不上、伺服器忙、5xx（R50.5：等著、自動再試）
        var isTemporary: Bool {
            switch self {
            case .unreachable: return true
            case .server(let kind, _): return kind == "busy" || kind == "server_error"
            default: return false
            }
        }
    }

    /// 雲端的 403 quota_exceeded（design §109.2）：哪一項、用了多少、上限、哪天重算
    struct Quota: Equatable {
        var limit: String
        var used: Int?
        var max: Int?
        var resetsAt: String?
        var message: String
        /// 處理的網頁（電腦數超過時是官網的「已登入的電腦」）：不是 http(s) 的不用
        var url: URL? = nil

        nonisolated static func parse(_ error: [String: Any]) -> Quota {
            func count(_ value: Any?) -> Int? {
                guard let number = value as? NSNumber, CFGetTypeID(number) != CFBooleanGetTypeID(), number.doubleValue >= 0, number.doubleValue < 1e12 else { return nil }
                return number.intValue
            }
            let url = (error["url"] as? String).flatMap(URL.init(string:)).flatMap { ["http", "https"].contains($0.scheme?.lowercased() ?? "") && $0.host() != nil ? $0 : nil }
            return Quota(limit: error["limit"] as? String ?? "", used: count(error["used"]), max: count(error["max"]),
                         resetsAt: error["resetsAt"] as? String, message: error["message"] as? String ?? "", url: url)
        }

        /// 登入時電腦數超過方案（design §109.2）：登入那一列放「管理已登入的電腦…」打開 url
        var devicesPage: URL? { limit == "devices" ? url : nil }

        /// R136.7 的字：認得的項目自己組（用了多少、哪天重算），其他用伺服器的訊息
        var text: String {
            let day = resetsAt.map { ShareDate.day($0) }
            switch limit {
            case "transcribeMinutes":
                if let used, let max, let day { return String(localized: "這個月的雲端轉錄用完了（\(used)／\(max) 分鐘，\(day) 重算）。可以升級方案，或改在這台電腦轉錄。") }
                return String(localized: "這個月的雲端轉錄用完了。可以升級方案，或改在這台電腦轉錄。")
            case "summaries":
                if let used, let max, let day { return String(localized: "這個月的雲端整理用完了（\(used)／\(max) 次，\(day) 重算）。可以升級方案，或改用其他整理工具。") }
                return String(localized: "這個月的雲端整理用完了。可以升級方案，或改用其他整理工具。")
            case "maxMeetingMinutes":
                if let max { return String(localized: "這場會議比方案的單場上限（\(max) 分鐘）長。可以升級方案，或改在這台電腦轉錄。") }
                return String(localized: "這場會議比方案的單場上限長。可以升級方案，或改在這台電腦轉錄。")
            // 有網頁才用自己的字（按鈕在旁邊）；舊的伺服器只有訊息，網址寫在訊息裡
            case "devices" where url != nil:
                if let max { return String(localized: "你的方案最多 \(max) 台電腦同時登入，已經滿了。先在「已登入的電腦」登出一台，再回來登入。") }
                return String(localized: "同時登入的電腦已經滿了。先在「已登入的電腦」登出一台，再回來登入。")
            default:
                return message.isEmpty ? String(localized: "拾音雲端的額度用完了。可以升級方案。") : message
            }
        }
    }

    /// 確認那是拾音的伺服器、版本相容（R49.1、R49.2）
    func fetchInfo(_ url: URL) async throws -> Info {
        var request = URLRequest(url: url.appending(path: "api/v1/info"))
        request.timeoutInterval = 15
        Self.addLanguage(&request)
        let (data, response) = try await Self.send(request)
        guard response.statusCode == 200, let info = try? JSONDecoder().decode(Info.self, from: data), info.server == "shiyin" else {
            throw Failure.notShiyin
        }
        if info.apiVersion < Self.apiVersion { throw Failure.serverTooOld }
        if info.minAppApi > Self.apiVersion { throw Failure.appTooOld }
        return info
    }

    /// 重新讀伺服器的資訊（R51.5、design §36.3）：公司在後台加了模型、改了名稱或轉錄引擎；連不上就保留舊的。不讀鑰匙圈
    func refreshInfo() async {
        guard let url = savedURL, let before = account, let info = try? await fetchInfo(url) else { return }
        // 讀的時候登出、換了帳號或伺服器：不要蓋掉
        guard let current = account, current.email == before.email, let saved = savedURL, Self.sameServer(saved, url) else { return }
        var updated = current
        updated.serverName = info.name
        updated.engine = info.transcription.engine
        updated.llm = info.llm
        updated.llmStream = info.llmStream == true ? true : nil
        updated.serverVersion = info.version
        updated.mcp = info.mcp
        updated.sharing = info.sharing?.enabled == true ? info.sharing : nil
        updated.cloud = info.cloud == true ? true : nil
        updated.transcription = info.transcription.enabled == false ? false : nil
        updated.branding = info.branding
        updated.deviceRetention = info.deviceRetention
        updated.watermark = info.watermark
        updated.transcriptionExternal = info.transcription.external
        updated.records = info.records?.enabled == true ? true : nil
        updated.sharedFolders = info.sharedFolders?.enabled == true ? true : nil
        let logoChanged = updated.branding != current.branding || (companyLogo == nil && updated.branding?.logo != nil)
        if updated != current {
            save(updated)
            useLocalIfServerOff()
            NotificationCenter.default.post(name: .summarizerStateChanged, object: nil)
        }
        // logo 換了、還沒下載過（剛升級的 app）：帳號先存好再下載。下載要等（最多 15 秒），回來之後不能再寫帳號：
        // 這段時間登出、換了帳號的話，會把舊的帳號寫回去（登出的人又出現帳號）
        if logoChanged { await refreshLogo(base: url) }
        await refreshGlossary()
    }

    /// 公司詞彙表（R53.1）：舊的伺服器回 404 就是沒有；連不上保留上次的
    func refreshGlossary() async {
        guard isSignedIn, let (data, response) = try? await call("GET", "api/v1/glossary", timeout: 15) else { return }
        if response.statusCode == 404 { CompanyGlossary.save([], updatedAt: nil); return }
        guard response.statusCode == 200, let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let terms = object["terms"] as? [String] else { return }
        CompanyGlossary.save(terms, updatedAt: object["updatedAt"] as? String)
    }

    // MARK: 登入（M§36.2）

    /// 一次登入：PKCE 的 verifier 和 state 只放記憶體
    struct Attempt {
        let base: URL
        let info: Info
        let verifier: String
        let state: String

        var loginURL: URL {
            let challenge = Self.base64URL(Data(SHA256.hash(data: Data(verifier.utf8))))
            var components = URLComponents(url: base.appending(path: "login"), resolvingAgainstBaseURL: false)!
            components.queryItems = [
                URLQueryItem(name: "client_id", value: "shiyin-app"),
                URLQueryItem(name: "redirect_uri", value: EnterpriseServer.redirectURI),
                URLQueryItem(name: "state", value: state),
                URLQueryItem(name: "code_challenge", value: challenge),
                URLQueryItem(name: "code_challenge_method", value: "S256"),
            ]
            return components.url!
        }

        static func base64URL(_ data: Data) -> String {
            data.base64EncodedString().replacingOccurrences(of: "+", with: "-").replacingOccurrences(of: "/", with: "_")
                .replacingOccurrences(of: "=", with: "")
        }

        /// 32 bytes 隨機；系統產生不出來就不登入（全是 0 的 state、verifier 等於沒有保護）
        static func random() throws -> String {
            var bytes = [UInt8](repeating: 0, count: 32)
            guard SecRandomCopyBytes(kSecRandomDefault, bytes.count, &bytes) == errSecSuccess else {
                throw Failure.server(kind: "random", message: String(localized: "沒辦法產生登入用的隨機碼，請再試一次"))
            }
            return base64URL(Data(bytes))
        }
    }

    /// 第一步：檢查網址，準備好登入頁的網址（設定頁再用 ASWebAuthenticationSession 打開）
    func beginSignIn(_ text: String) async throws -> Attempt {
        guard let url = Self.normalized(text) else { throw Failure.invalidURL }
        let info = try await fetchInfo(url)
        return Attempt(base: url, info: info, verifier: try Attempt.random() + Attempt.random(), state: try Attempt.random())
    }

    /// 第二步：登入頁轉回 shiyin://auth?code=…&state=…，用授權碼加 PKCE 換 token
    func completeSignIn(_ attempt: Attempt, callback: URL) async throws {
        let items = URLComponents(url: callback, resolvingAgainstBaseURL: false)?.queryItems ?? []
        func value(_ name: String) -> String? { items.first { $0.name == name }?.value }
        // state 不是這次發的（網頁裡的連結、舊的登入）就忽略
        guard value("state") == attempt.state else { throw Failure.cancelled }
        if value("error") != nil {
            throw Failure.denied(value("error_description") ?? (attempt.info.cloud == true ? String(localized: "拾音雲端拒絕了這次登入") : String(localized: "企業伺服器拒絕了這次登入")))
        }
        guard let code = value("code") else { throw Failure.cancelled }
        let tokens = try await tokenRequest(attempt.base, [
            "grant_type": "authorization_code", "code": code, "code_verifier": attempt.verifier,
            "device": Host.current().localizedName ?? "Mac", "platform": "mac", "appVersion": Updater.currentVersion,
            "deviceKey": Self.deviceKey(for: attempt.base),
        ])
        // 加入連結換到另一台（R49.7、design §36.2）：新的登入成功了才登出舊的。先拿舊伺服器的 access token
        //（同時在換的 token 也等它換完，不然換完會把舊伺服器的 refresh token 寫回鑰匙圈），存好新的登入之後再撤銷
        var previous: (url: URL, token: String?)?
        if account != nil, let old = savedURL, !Self.sameServer(old, attempt.base) {
            previous = (old, try? await validAccessToken())
        }
        try Keychain.set(Self.keychainAccount, tokens.refreshToken)
        loginGeneration += 1
        refreshing = nil
        unsavedRefresh = nil
        Self.loginDefaults.set(attempt.base.absoluteString, forKey: Self.urlKey)
        let account = Account(email: tokens.email, name: tokens.name, serverName: attempt.info.name,
                              engine: attempt.info.transcription.engine, llm: attempt.info.llm,
                              llmStream: attempt.info.llmStream == true ? true : nil, serverVersion: attempt.info.version,
                              mcp: attempt.info.mcp, sharing: attempt.info.sharing?.enabled == true ? attempt.info.sharing : nil,
                              cloud: attempt.info.cloud == true ? true : nil,
                              transcription: attempt.info.transcription.enabled == false ? false : nil,
                              branding: attempt.info.branding, deviceRetention: attempt.info.deviceRetention, watermark: attempt.info.watermark,
                              transcriptionExternal: attempt.info.transcription.external,
                              records: attempt.info.records?.enabled == true ? true : nil,
                              sharedFolders: attempt.info.sharedFolders?.enabled == true ? true : nil)
        // 換了一台：上一台的工作區、帳號資料不能帶過去
        Self.loginDefaults.removeObject(forKey: CloudService.workspaceKey)
        cloudAccount = nil
        save(account)
        accessToken = tokens.accessToken
        accessExpires = Date().addingTimeInterval(TimeInterval(tokens.expiresIn) - 60)
        status = .signedIn
        useLocalIfServerOff()
        log.info("enterprise server signed in")
        if let previous {
            // 舊伺服器那邊撤銷這台電腦（送不出去也照樣換）；舊公司的詞彙表不能留給新的公司用
            if let token = previous.token { await Self.revoke(previous.url, token: token) }
            CompanyGlossary.clear()
            // 新的伺服器沒有提供整理：整理工具原本是「公司」的改成還沒設定（同登出，R49.5）
            if !attempt.info.llm { Self.restoreLocalProvider() }
            log.info("enterprise server switched")
        }
        await refreshLogo(base: attempt.base)
        await refreshGlossary()
    }

    /// 登出（R49.5）：伺服器那邊撤銷這台電腦（送不出去也照樣清掉本機的），轉錄、整理改回本機的
    func signOut() async {
        if let url = savedURL, let token = try? await validAccessToken() { await Self.revoke(url, token: token) }
        forgetLogin()
        CompanyGlossary.clear()
        Self.loginDefaults.removeObject(forKey: Self.accountKey)
        Self.loginDefaults.removeObject(forKey: CloudService.workspaceKey)
        account = nil
        cloudAccount = nil
        companyLogo = nil
        Self.removeLogos(keeping: nil)
        status = .signedOut
        Self.restoreLocalEngine()
        Self.restoreLocalProvider()
        log.info("enterprise server signed out")
    }

    // MARK: 雲端的帳號（design §109.3）

    /// GET /api/v1/account：雲端才問；force 是 false 時 30 秒內不重拿。拿不到保留上次的
    func refreshCloudAccount(force: Bool = false) async {
        guard account?.cloud == true, isSignedIn, force || Date().timeIntervalSince(cloudAccountFetched) > 30 else { return }
        cloudAccountFetched = Date()
        cloudAccountRequest += 1
        let request = cloudAccountRequest
        guard let (data, response) = try? await call("GET", "api/v1/account", timeout: 15, expireOnForbidden: false), response.statusCode == 200,
              let parsed = CloudAccount.parse(try? JSONSerialization.jsonObject(with: data)), account?.cloud == true,
              request == cloudAccountRequest else { return }
        cloudAccount = parsed
    }

    /// 送給雲端的請求要帶的工作區（使用者選過才帶；公司的伺服器不帶）
    var workspaceHeaders: [String: String] {
        guard account?.cloud == true, let id = Self.loginDefaults.string(forKey: CloudService.workspaceKey) else { return [:] }
        return ["X-Shiyin-Workspace": id]
    }

    /// 換工作區（個人、團隊）：之後的請求算在那裡
    func selectWorkspace(_ id: String) async {
        Self.loginDefaults.set(id, forKey: CloudService.workspaceKey)
        await refreshCloudAccount(force: true)
    }

    /// 撤銷這台電腦在伺服器上的登入（POST /api/v1/auth/logout）；送不出去不管
    private static func revoke(_ url: URL, token: String) async {
        var request = URLRequest(url: url.appending(path: "api/v1/auth/logout"))
        request.httpMethod = "POST"
        request.timeoutInterval = 10
        request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        _ = try? await send(request)
    }

    /// 只清掉存下來的值是企業伺服器的設定（啟動參數帶的值不算：曾經因此刪掉使用者自己選的整理工具）。
    /// 整理工具、轉錄引擎存在一般的設定，不是登入的那一份（DEBUG 的 SHIYIN_DEBUG_LOGIN_SUITE 只換登入的網址、帳號）
    /// 登出時用伺服器轉錄的改回用伺服器之前的本機引擎（同 AppModel.setServerTranscription(false)）；沒記的刪掉回到預設。
    /// 不能一律刪掉：沒有值是照「中文的字」的預設（design §138.1），選過 Breeze 的簡體使用者登出後會變成 Qwen3-ASR
    private static func restoreLocalEngine() {
        let saved = Bundle.main.bundleIdentifier.flatMap { UserDefaults.standard.persistentDomain(forName: $0) } ?? [:]
        guard saved[AppSettings.transcriptionEngineKey] as? String == "server" else { return }
        if let local = saved["accountLocalEngine"] as? String, local != "server" {  // l10n-skip
            UserDefaults.standard.set(local, forKey: AppSettings.transcriptionEngineKey)
        } else {
            UserDefaults.standard.removeObject(forKey: AppSettings.transcriptionEngineKey)
        }
    }

    private static func restoreLocalProvider() {
        let saved = Bundle.main.bundleIdentifier.flatMap { UserDefaults.standard.persistentDomain(forName: $0) } ?? [:]
        let provider = saved[AppSettings.providerKey] as? String
        guard provider == LLMProvider.enterprise.rawValue else { return }
        if let local = AppSettings.providerAfterServer(saved: provider, previous: saved[AppSettings.previousProviderKey] as? String) {
            UserDefaults.standard.set(local, forKey: AppSettings.providerKey)
        } else {
            UserDefaults.standard.removeObject(forKey: AppSettings.providerKey)
        }
    }

    private func forgetLogin() {
        Keychain.delete(Self.keychainAccount)
        loginGeneration += 1
        refreshing = nil
        unsavedRefresh = nil
        accessToken = nil
        accessExpires = .distantPast
    }

    private func save(_ account: Account) {
        self.account = account
        if let data = try? JSONEncoder().encode(account) { Self.loginDefaults.set(data, forKey: Self.accountKey) }
    }

    /// 重讀 info、登入完成（加入別台也是）之後：公司沒有提供伺服器轉錄（R50.9）而轉錄還選著伺服器時改回本機的，
    /// 不然設定會卡在 server（例如從有提供的公司換到關掉的公司）。之後公司又打開不自動切回
    private func useLocalIfServerOff() {
        if account?.transcription == false, AppSettings.transcriptionEngine == "server" { onServerTranscriptionOff?() }
    }

    private struct TokenResponse {
        var accessToken: String
        var expiresIn: Int
        var refreshToken: String
        var email: String
        var name: String
    }

    private func tokenRequest(_ base: URL, _ body: [String: String]) async throws -> TokenResponse {
        var request = URLRequest(url: base.appending(path: "api/v1/auth/token"))
        request.httpMethod = "POST"
        request.timeoutInterval = 20
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        Self.addLanguage(&request)
        request.httpBody = try JSONSerialization.data(withJSONObject: body)
        let (data, response) = try await Self.send(request)
        // 登入的過程中還沒有存著的帳號（或存著的是另一台）：錯誤照要登入的那台選說法，不能看 isCloud（同 Windows 的 CloudTarget）
        let cloud = (Self.isCloud && savedURL.map { Self.sameServer($0, base) } == true) || (CloudService.isAvailable && Self.sameServer(base, CloudService.url))
        guard response.statusCode == 200 else { throw Self.failure(data, response, cloud: cloud) }
        guard let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let access = json["access_token"] as? String, let refresh = json["refresh_token"] as? String else {
            throw Failure.notShiyin
        }
        let user = json["user"] as? [String: Any]
        return TokenResponse(accessToken: access, expiresIn: json["expires_in"] as? Int ?? 3600, refreshToken: refresh,
                             email: user?["email"] as? String ?? "", name: user?["name"] as? String ?? "")
    }

    /// 還有效的 access token；過期了用 refresh token 換（同時只換一次：refresh token 換過就作廢，design §5.2）
    func validAccessToken() async throws -> String {
        #if DEBUG
        if Self.debugUnreachable { return "debug" }
        #endif
        guard account != nil, let base = savedURL else { throw Failure.loginExpired }
        if let accessToken, accessExpires > Date() { return accessToken }
        if let refreshing { return try await refreshing.value }
        let generation = loginGeneration
        let task = Task { @MainActor () throws -> String in
            defer { if self.loginGeneration == generation { self.refreshing = nil } }
            // 鑰匙圈讀不到（沒有、使用者拒絕存取）：當成要重新登入，但不刪鑰匙圈的項目
            guard let refresh = self.unsavedRefresh ?? (try? Keychain.read(Self.keychainAccount)), !refresh.isEmpty else {
                self.status = .expired(Failure.loginExpired.errorDescription ?? "")
                throw Failure.loginExpired
            }
            do {
                // 代號也帶：更新前登入的那一筆伺服器還沒有，換 token 時補上
                let tokens = try await self.tokenRequest(base, ["grant_type": "refresh_token", "refresh_token": refresh,
                                                                "appVersion": Updater.currentVersion, "deviceKey": Self.deviceKey(for: base)])
                // 換的這段時間重新登入、登出了：這是上一次登入的 token，不能蓋掉新的
                guard self.loginGeneration == generation else { return try await self.validAccessToken() }
                // 先放記憶體再寫鑰匙圈：舊的 refresh token 換過就作廢，寫不進去也不能丟掉新的
                self.accessToken = tokens.accessToken
                self.accessExpires = Date().addingTimeInterval(TimeInterval(tokens.expiresIn) - 60)
                do {
                    try Keychain.set(Self.keychainAccount, tokens.refreshToken)
                    self.unsavedRefresh = nil
                } catch {
                    self.unsavedRefresh = tokens.refreshToken
                    log.error("enterprise refresh token not saved to keychain: \(error.localizedDescription, privacy: .public)")
                }
                if self.status != .signedIn { self.status = .signedIn }
                return tokens.accessToken
            } catch let failure as Failure {
                guard self.loginGeneration == generation else { return try await self.validAccessToken() }
                // 伺服器說登入失效、帳號被停用：清掉這台的登入，等使用者重新登入（R49.4）
                if failure == .loginExpired { self.markExpired(nil) }
                else if case .forbidden(let message) = failure { self.markExpired(message) }
                throw failure
            }
        }
        refreshing = task
        return try await task.value
    }

    /// 伺服器說 access token 不能用了（整理的請求回 401）：丟掉，下次用 refresh token 換新的
    func invalidateAccess() {
        accessToken = nil
        accessExpires = .distantPast
    }

    private func markExpired(_ message: String?) {
        forgetLogin()
        status = .expired(message ?? Failure.loginExpired.errorDescription ?? "")
        log.info("enterprise server login expired")
    }

    // MARK: API

    /// 呼叫 API：帶 access token，401 時換一次 token 再送（R49.4）。
    /// expireOnForbidden 是 false 時 403 不當成登入失效（分享的 403 是「公司關掉了分享」這類，design §99.2）。
    /// login：這串動作開始時的 loginGeneration；中途登出、換了帳號就丟 CancellationError，不會拿新帳號的 token 送舊帳號的東西
    func call(_ method: String, _ path: String, json: Any? = nil, body: Data? = nil, headers: [String: String] = [:],
              timeout: TimeInterval = 60, expireOnForbidden: Bool = true, login: Int? = nil) async throws -> (Data, HTTPURLResponse) {
        guard let base = savedURL else { throw Failure.loginExpired }
        // 中途換了伺服器（加入連結，design §36.2）：新伺服器的 token 不能送到舊的伺服器、舊伺服器的回應不能動到新的登入；
        // 當成工作不在了（轉錄在新的伺服器重建）
        func switched() -> Bool { savedURL.map { !Self.sameServer($0, base) } ?? true }
        // 401 換 token、工作區被拒改用預設，各自最多重送一次（同 Windows 的兩個旗標）
        var refreshed = false, workspaceDropped = false, reloggedIn = false
        while true {
            let token = try await validAccessToken()
            let generation = loginGeneration
            if let login, login != generation { throw CancellationError() }
            if switched() { throw Failure.server(kind: "not_found", message: "") }
            var request = URLRequest(url: Self.url(base, path))
            request.httpMethod = method
            request.timeoutInterval = timeout
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
            Self.addLanguage(&request)
            // 雲端：算在使用者選的工作區（design §109.2）
            let workspace = workspaceHeaders["X-Shiyin-Workspace"]
            if let workspace { request.setValue(workspace, forHTTPHeaderField: "X-Shiyin-Workspace") }
            for (name, value) in headers { request.setValue(value, forHTTPHeaderField: name) }
            if let json {
                request.setValue("application/json", forHTTPHeaderField: "Content-Type")
                request.httpBody = try JSONSerialization.data(withJSONObject: json)
            }
            // 分塊上傳（錄音、分享的封包、雲端紀錄；Content-Type 是 application/offset+octet-stream）：送的時候看有沒有進度（R165）
            let (data, response): (Data, HTTPURLResponse)
            if json == nil, let body, headers["Content-Type"] == Self.chunkType { (data, response) = try await Self.sendUpload(request, body: body) }
            else {
                if json == nil, let body { request.httpBody = body }
                (data, response) = try await Self.send(request)
            }
            if let login, login != loginGeneration { throw CancellationError() }
            if switched() { throw Failure.server(kind: "not_found", message: "") }
            // 送出去之後重新登入了：被拒的是上一次登入的 token，不能把新的登入當成失效，用新的再送一次
            if (response.statusCode == 401 || response.statusCode == 403), loginGeneration != generation, !reloggedIn {
                reloggedIn = true
                continue
            }
            if response.statusCode == 401 && !refreshed {
                refreshed = true
                accessToken = nil
                accessExpires = .distantPast
                continue
            }
            if response.statusCode == 401 {
                let failure = Self.failure(data, response)
                if failure == .loginExpired { markExpired(nil) }
                throw failure
            }
            if response.statusCode == 403 {
                let failure = Self.failure(data, response)
                // 不再是那個工作區的成員：改用帳號的預設，再送一次
                if case .server(let kind, _) = failure, kind == "workspace_forbidden", workspace != nil, !workspaceDropped {
                    workspaceDropped = true
                    Self.loginDefaults.removeObject(forKey: CloudService.workspaceKey)
                    continue
                }
                if expireOnForbidden {
                    // 額度用完、密碼不對這類不是登入失效（D221）
                    if failure.expiresLogin { markExpired(failure.errorDescription) }
                    throw failure
                }
            }
            return (data, response)
        }
    }

    /// 伺服器網址＋路徑；路徑裡的「?」後面當成查詢字串（appending(path:) 會把「?」編碼掉，分享的 people?q=、?t= 要用）
    nonisolated static func url(_ base: URL, _ path: String) -> URL {
        let parts = path.split(separator: "?", maxSplits: 1, omittingEmptySubsequences: false)
        guard parts.count == 2, var components = URLComponents(url: base.appending(path: String(parts[0])), resolvingAgainstBaseURL: false)
        else { return base.appending(path: path) }
        components.percentEncodedQuery = String(parts[1])
        return components.url ?? base.appending(path: String(parts[0]))
    }

    /// 企業伺服器專用的連線（design §36.2、D126）：不跟著轉址。URLSession.shared 會跟著 307、308 轉到別的主機，
    /// Authorization 會拿掉，但 body（refresh token、錄音、逐字稿）照樣送過去
    nonisolated static let session = URLSession(configuration: .default, delegate: NoRedirect(), delegateQueue: nil)

    /// 送出請求（錯誤照 exchange 換成 Failure）
    nonisolated static func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        try await exchange { try await session.data(for: request) }
    }

    /// 分塊上傳的 Content-Type（design §36.2）：call 看到它就走 sendUpload（Windows 同一個規則）
    nonisolated static let chunkType = "application/offset+octet-stream"

    /// 分塊上傳的一塊（R165、design §36.2）：送到一半 30 秒送不出資料、或還沒開始送／整塊送完 120 秒沒有回應就取消，丟「連不上」
    /// （轉錄照連不上等一下再試，下一輪從伺服器收到的地方接著傳）。用牆上的時間算：電腦睡著醒來時上一塊的連線多半已經斷了，醒來就重送
    nonisolated static func sendUpload(_ request: URLRequest, body: Data, limits: UploadWatch.Limits = .standard) async throws -> (Data, HTTPURLResponse) {
        let watch = UploadWatch(limits)
        let work = Task { try await exchange { try await session.upload(for: request, from: body, delegate: watch) } }
        let watchdog = Task {
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(250))
                if watch.giveUpIfStalled() { work.cancel(); return }
            }
        }
        defer { watchdog.cancel() }
        do {
            return try await withTaskCancellationHandler { try await work.value } onCancel: { work.cancel() }
        } catch is CancellationError where watch.gaveUp {
            log.info("enterprise upload stalled while \(watch.sentAll ? "waiting for the response" : "sending", privacy: .public), giving up this chunk")
            throw Failure.unreachable(URLError(.timedOut).localizedDescription)
        }
    }

    /// 送出、收回應；連不上、逾時、憑證不受信任換成 Failure；伺服器要轉址（3xx）是錯誤
    private nonisolated static func exchange(_ work: () async throws -> (Data, URLResponse)) async throws -> (Data, HTTPURLResponse) {
        do {
            let (data, response) = try await work()
            guard let http = response as? HTTPURLResponse else { throw Failure.notShiyin }
            if (300..<400).contains(http.statusCode) { throw redirected(http.statusCode) }
            return (data, http)
        } catch let error as URLError {
            switch error.code {
            case .cancelled: throw CancellationError()
            case .serverCertificateUntrusted, .serverCertificateHasBadDate, .serverCertificateHasUnknownRoot, .serverCertificateNotYetValid,
                 .secureConnectionFailed, .clientCertificateRejected:
                throw Failure.untrusted
            case .appTransportSecurityRequiresSecureConnection: throw Failure.invalidURL
            default:
                // 拾音雲端給使用者的字是中性的（R164），系統的錯誤代碼記在這裡
                log.info("enterprise request unreachable: URLError \(error.code.rawValue, privacy: .public)")
                throw Failure.unreachable(error.localizedDescription)
            }
        }
    }

    /// 伺服器要轉到別的網址：不跟著轉（D126），不是暫時的問題（轉錄的工作算失敗）
    nonisolated static func redirected(_ status: Int) -> Failure {
        .server(kind: "redirect", message: named(String(localized: "企業伺服器要求轉到別的網址（HTTP \(status)），拾音不會跟著轉。請確認網址，或請公司的管理者檢查伺服器的設定。"),
                                                 cloud: String(localized: "拾音雲端的連線被轉到別的網址：所在的網路可能攔截了連線，換一個網路再試。")))
    }

    /// 伺服器的錯誤 {"error": {"kind", "message"}}（M§36.2）。登入失效、帳號被停用只認伺服器自己說的（帶 kind，D299）：
    /// 沒有 kind 的 401、403 是路上回的（防火牆、代理、Cloudflare 的驗證頁），當成暫時連不上，登入留著
    nonisolated static func failure(_ data: Data, _ response: HTTPURLResponse, cloud: Bool? = nil) -> Failure {
        let error = (try? JSONSerialization.jsonObject(with: data) as? [String: Any])?["error"] as? [String: Any]
        let status = response.statusCode
        // 拾音雲端：伺服器帶 kind 的訊息照用（伺服器那邊也是中性的說法）；沒有 kind 的（經過的代理、Cloudflare 回的）用中性的說法（R164）
        let message = cloud ?? isCloud ? (error?["kind"] is String ? error?["message"] as? String : nil) ?? cloudFallback(status)
            : error?["message"] as? String ?? String(localized: "企業伺服器回傳錯誤（HTTP \(status)）")
        guard let kind = error?["kind"] as? String else {
            return .server(kind: status >= 500 || status == 401 || status == 403 ? "server_error" : "bad_request", message: message)
        }
        switch (status, kind) {
        case (401, _), (_, "unauthorized"): return .loginExpired
        case (_, "quota_exceeded"): return .quotaExceeded(Quota.parse(error ?? [:]))
        // 不是登入失效的 403（D221）：照種類處理
        // 共用資料夾（design §126.1）：不是成員、不是建立的人
        case (403, "workspace_forbidden"), (403, "password_required"), (403, "wrong_password"), (403, "view_only"),
             (403, "not_member"), (403, "not_owner"): return .server(kind: kind, message: message)
        case (403, _), (_, "forbidden"): return .forbidden(message)
        default: return .server(kind: kind, message: message)
        }
    }

    /// 拾音雲端沒有附訊息的錯誤（R164、design §109.8）：太大的照實說（再試也一樣），其他忙碌中
    nonisolated static func cloudFallback(_ status: Int) -> String {
        status == 413 ? String(localized: "內容太大，拾音雲端沒辦法處理") : cloudBusy
    }

    /// 伺服器給的訊息用 app 的介面語言（M§36.2）
    nonisolated static func addLanguage(_ request: inout URLRequest) {
        request.setValue(MeetingLanguage.ui(zh: "zh-TW", en: "en"), forHTTPHeaderField: "Accept-Language")
    }

    // MARK: DEBUG

    #if DEBUG
    /// shiyinctl enterpriselogin：伺服器開發用的登入（design §11.1 的 devLogin）不經過瀏覽器，直接送出信箱，走一樣的 completeSignIn
    func debugDevSignIn(_ text: String, email: String) async throws {
        let attempt = try await beginSignIn(text)
        if let site = try await debugSiteOrigin(attempt) { return try await debugSiteDevSignIn(attempt, site: site, email: email) }
        _ = try await Self.send(URLRequest(url: attempt.loginURL))
        try await debugSubmit(attempt, path: "login/dev", fields: ["email": email])
    }

    /// 拾音雲端的登入頁在官網（伺服器專案的 CD27）：登入網址 302 轉到官網。回傳官網的 origin；不轉的（公司的伺服器）是 nil
    private func debugSiteOrigin(_ attempt: Attempt) async throws -> String? {
        let (_, response) = try await URLSession.shared.data(for: URLRequest(url: attempt.loginURL), delegate: NoRedirect())
        guard let http = response as? HTTPURLResponse, (300..<400).contains(http.statusCode),
              let location = http.value(forHTTPHeaderField: "Location"), let site = URL(string: location, relativeTo: attempt.loginURL),
              let components = URLComponents(url: site.absoluteURL, resolvingAgainstBaseURL: false), let scheme = components.scheme, let host = components.host
        else { return nil }
        return "\(scheme)://\(host)" + (components.port.map { ":\($0)" } ?? "")
    }

    /// 官網登入頁的開發用登入：POST web/v1/signin/dev（JSON、Origin 是官網），回來的 redirect 是官網的 /signin/app/#url=shiyin://auth?…
    private func debugSiteDevSignIn(_ attempt: Attempt, site: String, email: String) async throws {
        let challenge = URLComponents(url: attempt.loginURL, resolvingAgainstBaseURL: false)?.queryItems?.first { $0.name == "code_challenge" }?.value ?? ""
        var request = URLRequest(url: attempt.base.appending(path: "web/v1/signin/dev"))
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue(site, forHTTPHeaderField: "Origin")
        request.httpBody = try JSONSerialization.data(withJSONObject: ["email": email, "return": "/", "state": attempt.state, "challenge": challenge])
        let (data, _) = try await Self.send(request)
        guard let redirect = (try JSONSerialization.jsonObject(with: data) as? [String: Any])?["redirect"] as? String,
              let fragment = URLComponents(string: redirect)?.percentEncodedFragment,   // 解碼過的會被裡面的 & 切開
              let callback = URLComponents(string: "?" + fragment)?.queryItems?.first(where: { $0.name == "url" })?.value,
              let url = URL(string: callback)
        else { throw Failure.notShiyin }
        try await completeSignIn(attempt, callback: url)
    }

    /// shiyinctl enterprise signup：雲端版的「建立帳號」（伺服器專案的 design §14.2）不經過瀏覽器：登入頁 → 建立帳號頁 → 送出，走一樣的 completeSignIn
    func debugSignUp(_ text: String, email: String, password: String) async throws {
        let attempt = try await beginSignIn(text)
        _ = try await Self.send(URLRequest(url: attempt.loginURL))
        var signup = URLComponents(url: attempt.loginURL, resolvingAgainstBaseURL: false)!
        signup.path = attempt.base.appending(path: "signup").path
        _ = try await Self.send(URLRequest(url: signup.url!))
        try await debugSubmit(attempt, path: "signup", fields: ["email": email, "password": password, "confirm": password, "terms": "on"])
    }

    /// 送出登入頁的表單（帶著這次登入的 state、PKCE），從回應的網頁拿轉回 app 的網址、完成登入
    private func debugSubmit(_ attempt: Attempt, path: String, fields: [String: String]) async throws {
        var request = URLRequest(url: attempt.base.appending(path: path))
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        let challenge = URLComponents(url: attempt.loginURL, resolvingAgainstBaseURL: false)?.queryItems?.first { $0.name == "code_challenge" }?.value ?? ""
        var form = URLComponents()
        form.queryItems = fields.sorted { $0.key < $1.key }.map { URLQueryItem(name: $0.key, value: $0.value) }
            + [URLQueryItem(name: "state", value: attempt.state), URLQueryItem(name: "challenge", value: challenge)]
        request.httpBody = Data((form.percentEncodedQuery ?? "").replacingOccurrences(of: "+", with: "%2B").utf8)
        let (data, _) = try await Self.send(request)
        let html = String(decoding: data, as: UTF8.self)
        guard let range = html.range(of: #"window\.location\.replace\("([^"]+)"\)"#, options: .regularExpression) else { throw Failure.notShiyin }
        let quoted = String(html[range]).replacingOccurrences(of: "window.location.replace(", with: "").dropLast()
        let callback = try JSONDecoder().decode(String.self, from: Data(quoted.utf8))
        try await completeSignIn(attempt, callback: URL(string: callback)!)
    }

    /// 測試用：讓 access token 立刻過期（下一次呼叫會換新的）
    func debugExpireAccess() { accessExpires = .distantPast }

    /// 測試 R93：啟動參數 -debugEnterpriseUnreachable YES 假裝登入了一台連不上的伺服器（http://127.0.0.1:9），
    /// 只在記憶體，不寫共用設定（使用者的拾音也用 enterpriseServerURL）
    static let debugUnreachable = UserDefaults.standard.bool(forKey: "debugEnterpriseUnreachable")

    var debugState: [String: Any] {
        var state: [String: Any] = ["url": savedURL?.absoluteString ?? "", "hasAccount": account != nil]
        switch status {
        case .signedOut: state["status"] = "signedOut"
        case .signedIn: state["status"] = "signedIn"
        case .expired(let message): state["status"] = "expired"; state["message"] = message
        }
        if let account { state["email"] = account.email; state["serverName"] = account.serverName; state["engine"] = account.engine; state["transcriptionExternal"] = account.transcriptionExternal?.label }
        state["transcribes"] = transcribes
        state["streamsLLM"] = streamsLLM
        state["transcriptionEngine"] = AppSettings.transcriptionEngine
        state["glossary"] = CompanyGlossary.terms
        // 公司伺服器的模組（R142）
        state["companyName"] = account?.companyName ?? ""
        state["companyLogo"] = companyLogo != nil
        state["policy"] = account.map(CompanyPolicy.lines) ?? []
        state["watermark"] = CompanyPolicy.watermark().map { ["text": $0.text, "diagonal": $0.diagonal] } as Any
        return state
    }
    #endif
}

/// 擋掉轉址：回傳 nil，URLSession 就把 3xx 的回應原樣交回來（EnterpriseServer.send 當成錯誤）
class NoRedirect: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}

/// 分塊上傳的一塊送得怎樣（R165、design §36.2）：最後一次送出資料的時間、開始送了沒、整塊送完了沒；看門狗問卡住了沒。
/// 這個請求自己的 delegate，轉址照樣擋（繼承 NoRedirect，D126）
final class UploadWatch: NoRedirect, @unchecked Sendable {
    struct Limits: Sendable {
        /// 送到一半多久沒有送出新的資料；還沒開始送（排隊等連線、連線中）、整塊送完多久沒有回應（秒）。
        /// 送完要等久一點：最後一塊伺服器要算整個檔的 SHA-256、組檔，上行慢時「送完」的資料可能還在系統的緩衝裡
        var sending: TimeInterval
        var waiting: TimeInterval
        static let standard = Limits(sending: 30, waiting: 120)
    }

    private let limits: Limits
    private let lock = NSLock()
    private var last = Date()
    private var started = false
    private var done = false
    private var stalled = false

    init(_ limits: Limits) { self.limits = limits }

    var sentAll: Bool { lock.withLock { done } }
    var gaveUp: Bool { lock.withLock { stalled } }

    /// 卡住了沒；卡住就記下來（之後的取消算卡住，不是使用者取消）
    func giveUpIfStalled(now: Date = Date()) -> Bool {
        lock.withLock {
            if !stalled { stalled = now.timeIntervalSince(last) > (started && !done ? limits.sending : limits.waiting) }
            return stalled
        }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didSendBodyData bytesSent: Int64, totalBytesSent: Int64,
                    totalBytesExpectedToSend: Int64) {
        lock.withLock {
            last = Date()
            started = true
            done = totalBytesExpectedToSend > 0 && totalBytesSent >= totalBytesExpectedToSend
        }
    }
}
