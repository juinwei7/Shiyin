import AppKit
import CryptoKit
import Foundation
import Network
import Observation
import os
import Security

/// app 內更新（R10.6、design §12、D10）：
/// 讀更新資訊 JSON → 比版本 → 下載 DMG → 驗證 SHA-256 → 取出新 app → 檢查簽章符合目前 app 的
/// designated requirement → 放進 updates/ → app 結束後由小腳本替換（R169、design §142：自動檢查到的先在背景下載好，
/// 結束拾音時換上；「重新開啟並更新」換完重新開啟）
@MainActor
@Observable
final class Updater {
    struct Manifest: Codable, Equatable {
        var version: String
        var url: String
        var sha256: String
        var notes: String?
    }

    enum State: Equatable {
        /// ready：新版已經下載、驗證、放進 updates/，結束拾音時換上（design §142.1）
        case idle, checking, upToDate, available(Manifest), downloading, installing, ready(Manifest), failed(String)

        var label: String {
            switch self {
            case .idle: return ""
            case .checking: return String(localized: "正在檢查…")
            case .upToDate: return String(localized: "已是最新版本")
            case .available(let m): return String(localized: "有新版本 \(m.version)")
            case .downloading: return String(localized: "正在下載更新…")
            case .installing: return String(localized: "正在準備安裝…")
            case .ready(let m): return String(localized: "\(m.version) 已經下載好，結束拾音時會自動更新")
            case .failed(let reason): return reason
            }
        }
    }

    enum UpdateError: LocalizedError {
        case noURL, insecureURL, http(Int), badManifest, checksum, noApp, signature(String), notNewer, busy

        var errorDescription: String? {
            switch self {
            case .noURL: return String(localized: "還沒有設定更新網址")
            case .insecureURL: return String(localized: "更新網址必須是 https")
            case .http(let code): return String(localized: "更新網址回傳 HTTP \(code)")
            case .badManifest: return String(localized: "更新資訊的格式不對")
            case .checksum: return String(localized: "下載的檔案驗證失敗（SHA-256 不符），已刪除")
            case .noApp: return String(localized: "更新檔裡找不到拾音")
            case .signature(let reason): return String(localized: "新版的簽章跟目前的拾音不符，拒絕安裝（\(reason)）")
            case .notNewer: return String(localized: "更新檔的版本沒有比較新")
            case .busy: return String(localized: "錄音或轉錄、整理進行中，完成後再更新")
            }
        }
    }

    /// 更新失敗記在匿名統計的哪一種（R149.4、§125.2）：連不到、HTTP 錯誤、下載中斷、SHA-256 不符都算下載
    nonisolated static func failureReason(_ error: Error) -> UsageStats.UpdateFailure {
        if error is URLError { return .download }
        switch error as? UpdateError {
        case .busy: return .busy
        case .http, .checksum: return .download
        case .signature: return .signature
        default: return .other
        }
    }

    static let urlKey = "updateURL"
    private static let lastCheckedKey = "updateLastChecked"

    /// 主視窗跳的詢問（design §142.1）：available 是「可以更新了」（按了才下載，R10.6），ready 是「準備好了」（R169.2）
    enum Prompt: Equatable {
        case available(Manifest), ready(Manifest)

        var manifest: Manifest {
            switch self {
            case .available(let m), .ready(let m): return m
            }
        }
    }

    /// 這次的下載是誰開始的（design §142.1）：foreground 是使用者按的（主視窗顯示進度、結束前先問），
    /// relaunch 是按了「下載並更新」（準備好就直接重新開啟）
    struct Download: Equatable {
        var foreground: Bool
        var relaunch: Bool
    }

    /// 找到新版時怎麼做（design §142.1）
    enum NewVersionAction: Equatable {
        /// 已經放好同一版，自動檢查不用再做什麼
        case nothing
        /// 已經放好同一版，手動檢查：再問一次要不要重新開啟
        case offerAgain
        /// 下載、放好
        case stage
        /// 錄音中的自動檢查：錄完再看（那時才下載，或照 R10.6 先問），錄音中不下載也不問
        case waitThenStage
        /// 照 R10.6 先問（行動網路、低數據模式、不能寫入的資料夾；手動檢查遇到錄音中）
        case ask
    }

    nonisolated static func action(for version: String, staged: String?, userInitiated: Bool, recording: Bool,
                                   canReplace: Bool, metered: Bool) -> NewVersionAction {
        if staged == version { return userInitiated ? .offerAgain : .nothing }
        // 錄音中的自動檢查不跳對話框（R169.5）：行動網路、不能寫入的也等錄完，背景的迴圈那時再看要下載還是先問（第二十一次 code review）
        if recording, !userInitiated { return .waitThenStage }
        guard canReplace, !metered else { return .ask }
        if recording { return .ask }
        return .stage
    }

    var state: State = .idle
    /// 有新版時要問使用者（主視窗會跳出對話框）
    var prompt: Prompt?
    private(set) var download: Download?
    /// 已經下載、驗證、放進 updates/ 的新版（design §142.1）：跟 state 分開記，檢查更新、下載更新的版本、失敗的時候
    /// state 會變，放好的照樣在結束時換上
    private(set) var staged: Manifest?
    /// 結束時換上新版後要不要重新打開（「重新開啟並更新」才是 true，design §142.4）
    @ObservationIgnored var relaunchOnQuit = false
    /// 錄音、轉錄、整理在不在進行（AppModel 在 scheduleAutomaticChecks 給）
    @ObservationIgnored private weak var model: AppModel?
    /// 這次執行問過「準備好了」的版本：同一版只問一次（R169.2）
    @ObservationIgnored private var offeredVersion: String?
    @ObservationIgnored private var offerTask: Task<Void, Never>?
    @ObservationIgnored private var backgroundTask: Task<Void, Never>?
    @ObservationIgnored private var downloadTask: Task<FileDownloader.Response, Error>?
    /// 背景下載被錄音停下來（不算失敗，錄完再下載）
    @ObservationIgnored private var interruptedByRecording = false
    /// 上一次自動檢查因為沒有網路沒做（R169.11）
    @ObservationIgnored private var skippedOffline = false
    #if DEBUG
    /// shiyinctl metered on|off：假裝是行動網路（design §142.7）
    @ObservationIgnored static var debugMetered: Bool?
    /// shiyinctl updateoffline on|off：假裝這台電腦沒有網路（R169.11）
    @ObservationIgnored static var debugOffline: Bool?
    #endif

    /// 下載的進度（design §12，4.7.1）：網路慢的時候要看得出來還在下載
    struct Progress: Equatable {
        var version: String
        var received: Int64
        /// 不知道總共多大時是 0
        var total: Int64

        var fraction: Double? { total > 0 ? min(1, Double(received) / Double(total)) : nil }
        var percent: Int { Int((fraction ?? 0) * 100) }

        /// 「正在下載 4.7.1　45%（13.2 MB / 30.5 MB）」
        var text: String {
            let received = ByteCountFormatter.string(fromByteCount: self.received, countStyle: .file)
            guard total > 0 else { return String(localized: "正在下載 \(version)　已下載 \(received)") }
            let total = ByteCountFormatter.string(fromByteCount: self.total, countStyle: .file)
            return String(localized: "正在下載 \(version)　\(percent)%（\(received) / \(total)）")
        }
    }

    private(set) var progress: Progress?
    @ObservationIgnored private var progressUpdated = Date.distantPast

    /// 百分比變了、或離上次超過 1 秒才更新：一直變的屬性會讓整個視窗重排（錄音中的效能，design §21.12）
    private func report(_ received: Int64, _ total: Int64) {
        guard var current = progress else { return }
        let next = Progress(version: current.version, received: received, total: total)
        guard next.percent != current.percent || Date().timeIntervalSince(progressUpdated) >= 1 || next.total != current.total else { return }
        current = next
        progress = current
        progressUpdated = Date()
    }

    static var currentVersion: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0"
    }

    /// 以前在設定裡填過的網址優先，沒填就用建置時寫進 Info.plist 的
    static var feedURLString: String {
        let custom = UserDefaults.standard.string(forKey: urlKey)?.trimmingCharacters(in: .whitespaces) ?? ""
        return custom.isEmpty ? builtInFeed : custom
    }

    private nonisolated static var builtInFeed: String {
        (Bundle.main.object(forInfoDictionaryKey: "ShiyinUpdateURL") as? String ?? "").trimmingCharacters(in: .whitespaces)
    }

    /// 存著的網址跟內建的不一樣（R181.10）：設定裡才列出來、可以改回內建的
    nonisolated static func usesCustomFeed(_ stored: String, builtIn: String = builtInFeed) -> Bool {
        let custom = stored.trimmingCharacters(in: .whitespaces)
        return !custom.isEmpty && custom != builtIn
    }

    /// 只接受 https；localhost、127.0.0.1 例外，給測試用
    static func validated(_ url: URL?) throws -> URL {
        guard let url, let scheme = url.scheme?.lowercased() else { throw UpdateError.noURL }
        if scheme == "https" { return url }
        if scheme == "http", ["localhost", "127.0.0.1"].contains(url.host?.lowercased() ?? "") { return url }
        throw UpdateError.insecureURL
    }

    /// 版本號依數字逐段比較，例如 3.0.10 比 3.0.9 新
    nonisolated static func isNewer(_ candidate: String, than current: String) -> Bool {
        let a = candidate.split(separator: ".").map { Int($0) ?? 0 }
        let b = current.split(separator: ".").map { Int($0) ?? 0 }
        for i in 0..<max(a.count, b.count) {
            let x = i < a.count ? a[i] : 0, y = i < b.count ? b[i] : 0
            if x != y { return x > y }
        }
        return false
    }

    // MARK: 檢查

    /// 等到電腦「連續醒著」這麼久（R169.11）。照牆上時間算的計時器，闔著的 Mac 一被叫醒就到期，剛好在網路還沒接上的那幾秒；
    /// 只用睡著就停的時鐘也不夠：闔著時每次被叫醒幾秒會一直累計，一晚下來還是在某次被叫醒的幾秒裡到期（第三輪 code review，
    /// 這台 Mac 的紀錄是每小時約 14 秒）。所以等完發現這段期間睡過就整段重等
    private static func sleepAwake(seconds: Int) async {
        while !Task.isCancelled {
            let watch = SleepWatch()
            try? await Task.sleep(for: .seconds(seconds), clock: SuspendingClock())
            guard watch.slept else { return }
        }
    }

    /// 啟動時先看有沒有上次放好的新版（design §142.4）；30 秒後檢查一次，之後每小時看看距離上次檢查是否超過 24 小時
    func scheduleAutomaticChecks(model: AppModel) {
        self.model = model
        restore()
        Task { [weak self] in
            await Self.sleepAwake(seconds: 30)
            while let self {
                let last = UserDefaults.standard.object(forKey: Self.lastCheckedKey) as? Date ?? .distantPast
                if !Self.feedURLString.isEmpty, Date().timeIntervalSince(last) > 24 * 3600 {
                    // 沒有網路、網路剛回來：不檢查，（連續醒著）一分鐘後回頭重看要不要檢查（R169.11）
                    guard await self.checkAutomatically() else {
                        await Self.sleepAwake(seconds: 60)
                        continue
                    }
                }
                // 每小時照牆上的時間（同原本：只算醒著的時間的話，天天只開一下的電腦要好幾天才看一次）。
                // 等的期間睡著過＝剛醒來：連續醒著兩分鐘才看，不在醒來的那一刻、闔著被叫醒的那幾秒去試（R169.11）
                let watch = SleepWatch()
                try? await Task.sleep(for: .seconds(3600))
                if watch.slept { await Self.sleepAwake(seconds: 120) }
            }
        }
    }

    /// 這次的「準備好了」是手動檢查、按了「重新開啟並更新」要馬上問的（忙也問）
    @ObservationIgnored private var promptForced = false
    /// 「準備好了」打開前再看一次（R169.2）：主視窗關著時會等到打開才問（AppDialog），那時可能在錄音、轉錄、整理，先不問、等結束。
    /// 手動檢查、按了「重新開啟並更新」的照樣馬上問
    var holdReadyPrompt: Bool { !promptForced && isBusy }
    private var isRecording: Bool { model?.recorder.isRecording ?? false }
    private var isBusy: Bool { isRecording || (model?.runner.isBusy ?? false) }

    /// 自動檢查（每小時的迴圈、shiyinctl autocheck）：這台電腦沒有網路、網路剛回來就不檢查，也不算檢查失敗（R169.11）。回傳有沒有檢查
    @discardableResult
    func checkAutomatically() async -> Bool {
        if await Self.currentNetwork().offline {
            // 每分鐘會再來一次：只在剛發現沒有網路時寫一行
            if !skippedOffline { log.info("update check skipped: offline") }
            skippedOffline = true
            return false
        }
        if skippedOffline {
            // 網路剛回來（介面接上了、DNS 可能還沒好）：這次先不檢查，呼叫的人一分鐘後再來，那時網路、要不要檢查都重看
            skippedOffline = false
            log.info("update check deferred: network just back")
            return false
        }
        await check(userInitiated: false)
        return true
    }

    func check(userInitiated: Bool) async {
        switch state {
        case .downloading, .installing:
            joinRunningDownload(userInitiated: userInitiated)
            return
        default: break
        }
        let watch = SleepWatch()
        // 已經放好的新版（self.staged）：檢查失敗、沒有更新的版本時照樣是準備好（design §142.1）。
        // 每次用都讀最新的：等網路的期間 restore() 驗完簽章、設定頁按的下載做完，都會放好（第十五次 code review）
        do {
            let url = try Self.validated(URL(string: Self.feedURLString))
            state = .checking
            let request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 20)
            let (data, response) = try await URLSession.shared.data(for: request)
            let code = (response as? HTTPURLResponse)?.statusCode ?? 0
            guard code == 200 else { throw UpdateError.http(code) }
            guard let manifest = try? JSONDecoder().decode(Manifest.self, from: data), Self.isPlainVersion(manifest.version) else { throw UpdateError.badManifest }
            UserDefaults.standard.set(Date(), forKey: Self.lastCheckedKey)
            // 檢查的期間別的地方開始下載了（設定頁按了、背景的迴圈）：不要蓋掉下載中的狀態，不然會再下載一次
            if joinRunningDownload(userInitiated: userInitiated) { return }
            guard Self.isNewer(manifest.version, than: Self.currentVersion) else {
                state = staged.map { .ready($0) } ?? .upToDate
                // 手動檢查、已經放好了：再問一次（R169.6），不然選單的「檢查更新…」只打開主視窗、什麼都沒有
                if userInitiated, let staged { offer(staged, force: true) }
                return
            }
            // 看網路最多等 2 秒：等的期間別的地方開始下載了的話一樣不動（同上）
            let metered = await Self.isMeteredNetwork()
            if joinRunningDownload(userInitiated: userInitiated) { return }
            let action = Self.action(for: manifest.version, staged: staged?.version, userInitiated: userInitiated, recording: isRecording,
                                     canReplace: Self.canReplace(Bundle.main.bundleURL), metered: metered)
            log.info("update \(manifest.version, privacy: .public) found: \(String(describing: action), privacy: .public)")
            switch action {
            case .nothing:
                state = .ready(staged ?? manifest)
            case .offerAgain:
                state = .ready(staged ?? manifest)
                offer(staged ?? manifest, force: true)
            case .stage:
                state = .available(manifest)
                if userInitiated {
                    // 不等下載完：選單的「檢查更新…」要馬上打開主視窗看進度
                    Task { await self.stage(manifest, foreground: true, relaunch: false) }
                } else {
                    startBackground(manifest)
                }
            case .waitThenStage:
                state = .available(manifest)
                startBackground(manifest)
            case .ask:
                // 先問了：等錄音結束的背景下載不再自己開始（不然問的時候照樣下載，第十九次 code review）
                backgroundManifest = nil
                state = .available(manifest)
                prompt = .available(manifest)
                UsageStats.shared.updateEvent("prompted")
            }
        } catch UpdateError.noURL where !userInitiated {
            if !joinRunningDownload(userInitiated: false) { state = staged.map { .ready($0) } ?? .idle }
        } catch {
            // 自動檢查失敗不跳視窗打擾使用者，只顯示在設定裡；已經放好的新版照樣結束時換上。
            // 檢查的期間別的地方開始下載了：不蓋掉下載中的狀態（同上）
            if !joinRunningDownload(userInitiated: userInitiated) {
                state = staged.map { .ready($0) } ?? .failed(error.localizedDescription)
                if userInitiated, let staged { offer(staged, force: true) }
            }
            // 自動檢查到一半電腦睡著、斷線：不是更新壞了，不記檢查失敗（R169.11）。狀態上面已經設好，這裡等網路的結果不影響
            // 手動檢查不進這一段：回來馬上有人讀狀態（選單的「檢查更新…」），不能多一次讓出
            if !userInitiated, await Self.pausedByNetwork(error, userInitiated: false, watch: watch) {
                log.info("update check paused: no network")
                return
            }
            UsageStats.shared.updateEvent("checkFailed")
            log.error("update check failed: \(error.localizedDescription, privacy: .public)")
        }
    }

    /// 正在下載（背景的、使用者按的）時回傳 true，檢查不要動狀態；手動檢查的話改成使用者按的（R169.6）：
    /// 主視窗看得到進度、結束前會問。檢查開始前、等網路的期間、失敗時都可能遇到
    @discardableResult
    private func joinRunningDownload(userInitiated: Bool) -> Bool {
        guard var current = download else { return false }
        if userInitiated, !current.foreground {
            current.foreground = true
            download = current
        }
        return true
    }

    /// 網路是行動熱點、iPhone 分享的網路或低數據模式（R169.4）：NWPathMonitor 的第一個 path，最多等 2 秒，等不到當成不是
    nonisolated static func isMeteredNetwork() async -> Bool { await currentNetwork().metered }

    /// 這台電腦現在的網路，當場看一次（最多等 2 秒，等不到當成有網路、不是計量付費）。
    /// offline 只算「完全沒有網路」（`.unsatisfied`）：要先連線才通的（隨選 VPN）照樣試，不然那些電腦永遠不會自動更新（R169.11）
    nonisolated static func currentNetwork() async -> (offline: Bool, metered: Bool) {
        #if DEBUG
        let debug = await MainActor.run { (debugOffline, debugMetered) }
        if debug.0 != nil || debug.1 != nil { return (debug.0 ?? false, debug.1 ?? false) }
        #endif
        return await withCheckedContinuation { continuation in
            let monitor = NWPathMonitor()
            let done = OSAllocatedUnfairLock(initialState: false)
            let finish: @Sendable (Bool, Bool) -> Void = { offline, metered in
                guard done.withLock({ old in defer { old = true }; return !old }) else { return }
                monitor.cancel()
                // 沒有網路時每 30、60 秒會看一次：回呼抓著這個監看、監看又抓著回呼，不拿掉就一直留著
                monitor.pathUpdateHandler = nil
                continuation.resume(returning: (offline, metered))
            }
            monitor.pathUpdateHandler = { path in finish(path.status == .unsatisfied, path.isExpensive || path.isConstrained) }
            monitor.start(queue: .global(qos: .utility))
            DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + 2) { finish(false, false) }
        }
    }

    /// 這段期間電腦有沒有睡著過：會繼續走、睡著就停的兩個時鐘差超過幾秒（R169.11）
    struct SleepWatch {
        private let wall = ContinuousClock.now
        private let awake = SuspendingClock.now
        var slept: Bool { Self.slept(wall: ContinuousClock.now - wall, awake: SuspendingClock.now - awake) }
        static func slept(wall: Duration, awake: Duration) -> Bool { wall - awake > .seconds(3) }
    }

    /// 背景的檢查、下載失敗，是不是被睡眠、斷線打斷的（R169.11）：不是更新壞了，不記進統計的失敗。
    /// 只看連線類的錯誤（`URLError`）：伺服器回錯誤碼、SHA-256、簽章不符照樣算；使用者按的也照樣算（他在等結果）
    nonisolated static func isNetworkPause(_ error: Error, userInitiated: Bool, offline: Bool, slept: Bool) -> Bool {
        !userInitiated && error is URLError && (offline || slept)
    }

    /// 同上，需要時才當場看網路（不是背景的連線錯誤、睡著過就不用看）；判斷只有 `isNetworkPause` 那一份
    nonisolated static func pausedByNetwork(_ error: Error, userInitiated: Bool, watch: SleepWatch) async -> Bool {
        guard !userInitiated, error is URLError else { return false }
        let slept = watch.slept
        let offline = slept ? false : await currentNetwork().offline
        return isNetworkPause(error, userInitiated: userInitiated, offline: offline, slept: slept)
    }

    /// app 所在的資料夾能不能寫入：不能的話換不了（一般使用者帳號裝在 /Applications），照 R10.6 打開 DMG
    nonisolated static func canReplace(_ target: URL) -> Bool {
        FileManager.default.isWritableFile(atPath: target.deletingLastPathComponent().path)
    }

    /// 自動檢查找到的新版在背景下載（design §142.2）：錄音中等錄完；下載中開始錄音就停下來，錄完重新下載
    private func startBackground(_ manifest: Manifest) {
        // 等錄音結束的期間又檢查到更新的版本：迴圈每一圈讀最新的，不下載舊的那一版
        backgroundManifest = manifest
        guard backgroundTask == nil else { return }
        backgroundTask = Task { [weak self] in
            var waitedForNetwork = false
            while let self, !Task.isCancelled, self.backgroundManifest != nil {
                if self.isRecording {
                    // 醒著的時間：錄完馬上闔上的話，不在下次被叫醒的那一刻開始下載（錄音中電腦本來就醒著，等的長度不變）
                    await Self.sleepAwake(seconds: 30)
                    continue
                }
                // 等錄音的期間可能換了網路（最多等 2 秒），看完再讀一次要下載哪一版（檢查決定先問的話會清掉）
                let network = await Self.currentNetwork()
                let metered = network.metered
                guard !Task.isCancelled, let manifest = self.backgroundManifest else { break }
                // 等的期間別的地方（手動檢查、下載並更新）已經開始或做完了；正在檢查的等它檢查完
                switch self.state {
                case .checking:
                    try? await Task.sleep(for: .seconds(1))
                    continue
                case .downloading, .installing: self.backgroundTask = nil; return
                default: if self.staged?.version == manifest.version { self.backgroundTask = nil; return }
                }
                // 沒有網路：不開始下載、不算失敗，同等錄音結束，每 30 秒看一次（R169.11）
                if network.offline {
                    waitedForNetwork = true
                    await Self.sleepAwake(seconds: 30)
                    continue
                }
                // 網路剛回來：連續醒著十秒再回頭全部重看一次（介面接上了、DNS 可能還沒好）
                if waitedForNetwork {
                    waitedForNetwork = false
                    await Self.sleepAwake(seconds: 10)
                    continue
                }
                // 換成行動熱點、低數據模式，或拾音被搬到不能寫入的資料夾：不在背景下載，改成先問（R169.4，第十九次 code review）
                if metered || !Self.canReplace(Bundle.main.bundleURL) {
                    self.backgroundManifest = nil
                    self.state = .available(manifest)
                    self.prompt = .available(manifest)
                    UsageStats.shared.updateEvent("prompted")
                    break
                }
                guard await self.stage(manifest, foreground: false, relaunch: false) == .interrupted else { break }
            }
            self?.backgroundTask = nil
        }
    }

    /// 背景要下載的那一版（startBackground 的迴圈讀這個）
    private var backgroundManifest: Manifest?

    /// 放好的新版（design §142.2）。不叫 .app：Launch Services、Spotlight 不會把它當成另一份拾音登記
    /// （同一個 bundle id、版本比較新，shiyin:// 連結、「打開方式」可能開到它）。換上時腳本複製成 .app
    nonisolated static func stagedApp(_ version: String) -> URL {
        stagedDirectory(version).appendingPathComponent("Shiyin.staged", isDirectory: true)
    }

    // MARK: 安裝

    /// 「下載並更新」（主視窗的詢問、設定頁的按鈕）：下載、驗證、放好，接著重新開啟（R10.6）
    func install(_ manifest: Manifest, model: AppModel) async {
        if self.model == nil { self.model = model }
        await stage(manifest, foreground: true, relaunch: true)
    }

    enum StageOutcome { case ready, interrupted, failed }

    /// 下載 DMG、驗證、取出新 app、檢查簽章，放進 updates/<版本>/（design §142.2）。
    /// 準備好之後 relaunch 的直接重新開啟，其他的等錄音、轉錄、整理都結束再問（R169.2）
    @discardableResult
    func stage(_ manifest: Manifest, foreground: Bool, relaunch: Bool) async -> StageOutcome {
        // 已經在下載（例如設定頁按了、主視窗的詢問又按一次、背景的下載）就不再下載一次；
        // 使用者按的接手這次下載：看得到進度、下載好照按的重新打開
        switch state {
        case .downloading, .installing:
            if var current = download, foreground || relaunch {
                current.foreground = current.foreground || foreground
                current.relaunch = current.relaunch || relaunch
                download = current
            }
            return .failed
        default: break
        }
        if let staged, staged.version == manifest.version {
            state = .ready(staged)
            if relaunch { restartOrOffer(staged) } else if foreground { offer(staged, force: true) }
            return .ready
        }
        // 從設定頁開始時，主視窗還開著的詢問收起來：開著的 alert 會擋住結束（下載中結束要能問）
        if foreground { prompt = nil }
        UsageStats.shared.updateEvent("started")
        var workDir: URL?
        interruptedByRecording = false
        let watch = SleepWatch()
        do {
            if relaunch { guard !isBusy else { throw UpdateError.busy } }
            guard Self.isNewer(manifest.version, than: Self.currentVersion) else { throw UpdateError.notNewer }
            let feed = try Self.validated(URL(string: Self.feedURLString))
            let dmgURL = try Self.validated(URL(string: manifest.url, relativeTo: feed)?.absoluteURL)

            download = Download(foreground: foreground, relaunch: relaunch)
            state = .downloading
            progress = Progress(version: manifest.version, received: 0, total: 0)
            progressUpdated = .distantPast
            let work = try Paths.makeTempDirectory()
            workDir = work
            let dmg = work.appendingPathComponent("update.dmg")
            let task = Task {
                try await FileDownloader(destination: dmg) { received, total in
                    Task { @MainActor [weak self] in self?.progressed(received, total) }
                }.run(dmgURL)
            }
            downloadTask = task
            let code = try await task.value.status
            downloadTask = nil
            // 錄音停下載的取消晚到、下載已經完成：不算被停下（後面解開、簽章失敗要照實報錯），要不要等錄完由下面再判斷
            interruptedByRecording = false
            progress = nil
            guard code == 200 else { throw UpdateError.http(code) }
            let hash = try await Task.detached { try ModelStore.sha256(dmg) }.value
            guard hash == manifest.sha256.lowercased() else { throw UpdateError.checksum }
            // 背景下載的這時候開始了錄音：解開、檢查簽章留到錄完（R169.5）。
            // 「使用者按的」讀 download：背景下載中手動檢查會把它改成 true（check()），參數是開始時的值
            if download?.foreground == false, isRecording {
                interruptedByRecording = true
                throw CancellationError()
            }

            state = .installing
            let extracted = try await Self.extractApp(from: dmg, into: work)
            try await Task.detached { try Self.checkSignature(extracted) }.value
            let stagedVersion = Bundle(url: extracted)?.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""
            guard Self.isNewer(stagedVersion, than: Self.currentVersion) else { throw UpdateError.notNewer }
            // 版本會當成 updates/ 底下的資料夾名稱、結束時腳本會刪它：一定要是簽過的 app 自己的版本（make-dmg.sh 從 Info.plist 寫進更新資訊）
            guard stagedVersion == manifest.version, Self.isPlainVersion(stagedVersion) else { throw UpdateError.badManifest }

            let target = Bundle.main.bundleURL
            guard Self.canReplace(target) else {
                let asked = download?.foreground ?? foreground
                download = nil
                // 一般使用者帳號不能改 /Applications：打開 DMG 讓使用者自己拖（背景下載不會走到這裡：開始前就檢查過）
                if asked { NSWorkspace.shared.open(dmg) }
                UsageStats.shared.updateFailed(.permission)
                state = .failed(String(localized: "沒有權限替換「\(target.deletingLastPathComponent().path)」裡的拾音，已經打開下載好的 DMG，請把拾音拖進「應用程式」取代舊版"))
                return .failed
            }
            // 放進 updates/<版本>/：自己放的只留這一版；先在 tmp 解好再搬，放到一半的不會被當成準備好
            let versionDir = Self.stagedDirectory(manifest.version)
            staged = nil
            Self.removeOwnStaged()
            try? FileManager.default.removeItem(at: versionDir)
            try FileManager.default.createDirectory(at: versionDir, withIntermediateDirectories: true)
            try FileManager.default.moveItem(at: extracted, to: Self.stagedApp(manifest.version))
            try JSONEncoder().encode(manifest).write(to: versionDir.appendingPathComponent("manifest.json"))
            // 給哪一份拾音的：同一個 SHIYIN_HOME 可能有兩份拾音（桌面一份、下載的一份），另一份不能拿去換
            try Self.bundleKey(Bundle.main.bundleURL).write(to: versionDir.appendingPathComponent("target"), atomically: true, encoding: .utf8)
            try? FileManager.default.removeItem(at: work)
            let asked = download?.foreground ?? foreground
            let relaunchNow = download?.relaunch ?? relaunch
            download = nil
            staged = manifest
            state = .ready(manifest)
            log.info("update \(manifest.version, privacy: .public) staged")
            // 下載好時正在錄音、轉錄、整理：手動開始的也等結束再問（R169.2），不在會議中跳出來
            if relaunchNow { restartOrOffer(manifest) } else { offer(manifest, force: asked, waitIfBusy: true) }
            return .ready
        } catch {
            // 被睡眠、斷線打斷的背景下載不算失敗（R169.11）。看網路最多等 2 秒，要在收拾之前看：這時狀態還是下載中，
            // 別的地方不會開始另一次下載；手動檢查可能在這期間接手（joinRunningDownload），所以「使用者按的」看完再讀
            // 其他的錯誤（SHA-256、簽章、被錄音停下）、已經是使用者按的下載不等，照原本一步做完
            let pausedIfBackground = error is URLError && !interruptedByRecording && download?.foreground == false
                ? await Self.pausedByNetwork(error, userInitiated: false, watch: watch) : false
            let asked = download?.foreground ?? foreground
            downloadTask = nil
            progress = nil
            download = nil
            // 失敗時把下載和解出來的檔案都刪掉，舊版完全不受影響
            if let workDir { try? FileManager.default.removeItem(at: workDir) }
            if interruptedByRecording {
                log.info("update download paused for recording")
                state = .available(manifest)
                return .interrupted
            }
            // 背景下載被睡眠、斷線打斷：不記失敗，下面照樣約一小時後再試（那時沒有網路會等網路回來）
            let paused = !asked && pausedIfBackground
            if !paused { UsageStats.shared.updateFailed(Self.failureReason(error)) }
            // 下載更新的版本失敗：之前放好的照樣是準備好（錯誤在手動時另外提示）
            state = staged.map { .ready($0) } ?? .failed(error.localizedDescription)
            if asked {
                model?.errorMessage = String(localized: "更新失敗：\(error.localizedDescription)")
            } else if error is URLError || { if case .http = error as? UpdateError { return true }; return false }() {
                // 背景下載連不到、中斷：約一小時後每小時的檢查再試（design §142.2）；SHA-256、簽章不符的等 24 小時
                UserDefaults.standard.set(Date().addingTimeInterval(-23 * 3600), forKey: Self.lastCheckedKey)
            }
            if paused {
                log.info("update download paused: no network")
            } else {
                log.error("update failed: \(error.localizedDescription, privacy: .public)")
            }
            return .failed
        }
    }

    /// 下載的進度；背景下載中開始錄音就停下來（R169.5）
    private func progressed(_ received: Int64, _ total: Int64) {
        report(received, total)
        if download?.foreground == false, isRecording, let downloadTask {
            interruptedByRecording = true
            downloadTask.cancel()
        }
    }

    /// 準備好了：等錄音、轉錄、整理都結束再問（R169.2）。force 是手動檢查、按了「下載並更新」：已經問過也再問，忙也馬上問
    /// force：問過了也再問；忙的時候也馬上問（使用者剛按了檢查更新、已經準備好的）。waitIfBusy：force 也等忙完
    private func offer(_ manifest: Manifest, force: Bool, waitIfBusy: Bool = false) {
        if !force, offeredVersion == manifest.version { return }
        offerTask?.cancel()
        offerTask = Task { [weak self] in
            while !force || waitIfBusy, let self, self.isBusy {
                try? await Task.sleep(for: .seconds(30))
                if Task.isCancelled { return }
            }
            guard let self, let ready = self.staged, ready.version == manifest.version else { return }
            self.offeredVersion = ready.version
            self.promptForced = force && !waitIfBusy
            self.prompt = .ready(ready)
            UsageStats.shared.updateEvent("prompted")
        }
    }

    /// 按了「下載並更新」、下載好了：可以的話直接重新開啟，不行（下載中開始了錄音、轉錄）就等結束再問
    private func restartOrOffer(_ manifest: Manifest) {
        if !restartNow() { offer(manifest, force: false) }
    }

    /// 「重新開啟並更新」（design §142.3）：結束拾音，替換腳本換好後重新打開。錄音、轉錄、整理中不結束
    @discardableResult
    func restartNow() -> Bool {
        // 先收起詢問：彈窗已經自己關了，prompt 留著的話之後同一版再問時 onChange 不會觸發
        prompt = nil
        guard staged != nil else { return false }
        guard !isBusy else {
            model?.noticeMessage = String(localized: "錄音或轉錄、整理結束後再重新開啟；不然結束拾音時也會自動更新")
            return false
        }
        relaunchOnQuit = true
        // 等這一輪事件結束（按鈕所在的彈窗收起來）再結束：主視窗還掛著彈窗時 terminate 不會結束
        DispatchQueue.main.async { [weak self] in
            NSApp.terminate(nil)
            // 走到這裡表示結束被取消了（還有別的彈窗開著）：不要讓之後一般的結束也重新打開。
            // 已經答應結束、只是等轉錄停下來（terminateLater）的不算：等一下就會結束，照樣要重新打開
            guard let self, !AppDelegate.quitAccepted else { return }
            self.relaunchOnQuit = false
            self.model?.noticeMessage = String(localized: "拾音沒有結束：先關掉開著的視窗，再按一次「重新開啟並更新」")
        }
        return true
    }

    /// 只有數字和點（6.3.4）：版本會當成資料夾名稱，`/`、`..` 不能進來（第九次 code review）
    nonisolated static func isPlainVersion(_ version: String) -> Bool {
        version.range(of: #"^[0-9]+(\.[0-9]+){0,3}$"#, options: .regularExpression) != nil
    }

    /// updates/<版本>@<這一份拾音的代號>/：同一個 SHIYIN_HOME 的兩份拾音（桌面一份、下載的一份）下載同一版時各放各的，
    /// 不會互相蓋掉、換完互相刪掉（第二十次 code review）
    nonisolated static func stagedDirectory(_ version: String) -> URL {
        Paths.updatesDir.appendingPathComponent("\(version)@\(copyTag(bundleKey(Bundle.main.bundleURL)))", isDirectory: true)
    }

    /// 一份拾音的代號：路徑的 SHA-256 前 8 個字
    nonisolated static func copyTag(_ key: String) -> String {
        SHA256.hash(data: Data(key.utf8)).prefix(4).map { String(format: "%02x", $0) }.joined()
    }

    /// 資料夾名稱裡的版本（「6.3.4@代號」或舊的「6.3.4」）；不是數字和點的不算
    nonisolated static func versionOf(folder name: String) -> String? {
        let version = String(name.split(separator: "@", maxSplits: 1, omittingEmptySubsequences: false).first ?? "")
        return isPlainVersion(version) ? version : nil
    }

    /// 結束拾音時（applicationWillTerminate，design §142.4）：有放好的新版就啟動替換腳本。只啟動腳本，不讓結束變慢
    func installOnQuit() {
        if case .installing = state { Self.detachMounts() }
        // 背景下載、等錄音結束的時候結束：下次打開 30 秒後就再檢查、下載（R169.8），不等 24 小時
        if staged == nil, download != nil || backgroundTask != nil {
            UserDefaults.standard.set(Date().addingTimeInterval(-24 * 3600), forKey: Self.lastCheckedKey)
        }
        guard let manifest = staged else { return }
        let dir = Self.stagedDirectory(manifest.version)
        let app = Self.stagedApp(manifest.version)
        let target = Bundle.main.bundleURL
        guard FileManager.default.fileExists(atPath: app.path), Self.isNewer(manifest.version, than: Self.currentVersion),
              Self.canReplace(target) else {
            if relaunchOnQuit { Self.relaunchAfterExit(target) }
            return
        }
        do {
            try Self.launchReplacement(staged: app, target: target, work: dir, relaunch: relaunchOnQuit, expected: Self.currentVersion)
            log.info("update \(manifest.version, privacy: .public) will be installed on quit (relaunch \(self.relaunchOnQuit, privacy: .public))")
        } catch {
            log.error("update replace script failed: \(error.localizedDescription, privacy: .public)")
            if relaunchOnQuit { Self.relaunchAfterExit(target) }
        }
    }

    /// 按了「重新開啟並更新」卻換不了：至少重新打開（等這個程序結束再 open，不然只會叫到前面）
    nonisolated static func relaunchAfterExit(_ target: URL, pid: Int32 = ProcessInfo.processInfo.processIdentifier) {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = ["-c", "i=0; while kill -0 \"$1\" 2>/dev/null && [ $i -lt 600 ]; do i=$((i + 1)); sleep 0.1; done; /usr/bin/open \"$2\"",
                             "sh", String(pid), target.path]
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try? process.run()
    }

    /// 啟動時（design §142.4）：上次放好、還沒換上的新版（當機、強制結束）。比目前新、簽章還對才算準備好，不再問；
    /// 已經換好了（版本沒有比較新）或簽章不對就刪掉
    private func restore() {
        let fm = FileManager.default
        guard let names = try? fm.contentsOfDirectory(atPath: Paths.updatesDir.path), !names.isEmpty else { return }
        var found: (Manifest, URL)?
        let me = Self.bundleKey(Bundle.main.bundleURL)
        let mine = "@" + Self.copyTag(me)
        // 自己的先看：搬過位置的（另一個代號）只在自己沒有放好的時候接手
        for name in names.sorted(by: { $0.hasSuffix(mine) && !$1.hasSuffix(mine) }) {
            let dir = Paths.updatesDir.appendingPathComponent(name, isDirectory: true)
            guard let version = Self.versionOf(folder: name) else { try? fm.removeItem(at: dir); continue }
            // 另一份拾音放的（同一個 SHIYIN_HOME）、那一份還用得到：不動它，留給那一份結束時換（第十五次 code review）
            if Self.belongsToOtherCopy(dir, version: version, me: me) { continue }
            if found == nil, let data = try? Data(contentsOf: dir.appendingPathComponent("manifest.json")),
               let manifest = try? JSONDecoder().decode(Manifest.self, from: data), manifest.version == version,
               Self.isNewer(version, than: Self.currentVersion), fm.fileExists(atPath: dir.appendingPathComponent("Shiyin.staged").path),
               Self.canReplace(Bundle.main.bundleURL) {
                // 放好之後拾音被搬到不能寫入的資料夾：結束時換不了，丟掉，下次檢查照 R169.4 先問。
                // 原本那一份不在了（拾音被搬到別的地方）：就是這一份，搬成這一份的資料夾、改記成這一份（第十七次 code review）
                let own = Self.stagedDirectory(version)
                if dir.lastPathComponent != own.lastPathComponent {
                    try? fm.removeItem(at: own)
                    guard (try? fm.moveItem(at: dir, to: own)) != nil else { try? fm.removeItem(at: dir); continue }
                }
                found = (manifest, Self.stagedApp(version))
                try? me.write(to: own.appendingPathComponent("target"), atomically: true, encoding: .utf8)
            } else {
                try? fm.removeItem(at: dir)
            }
        }
        guard let (manifest, app) = found else { return }
        Task { [weak self] in
            let valid = await Task.detached { (try? Self.checkSignature(app)) != nil }.value
            guard let self else { return }
            guard valid else {
                try? FileManager.default.removeItem(at: app.deletingLastPathComponent())
                return
            }
            guard self.staged == nil else { return }
            self.staged = manifest
            switch self.state {
            case .idle, .upToDate, .failed: self.state = .ready(manifest)
            default: break
            }
            // 上次問過了，這次不再主動問；結束時照樣換上
            self.offeredVersion = manifest.version
        }
    }

    /// 卸載 tmp/<UUID>/mnt 掛著的更新 DMG（design §142.2）：背景解開的時候結束拾音，extractApp 的 defer 來不及跑，
    /// 會留一個看不到的唯讀磁碟、tmp 也刪不掉。結束時（還在解開）和下次啟動清 tmp 之前各做一次
    /// 刪掉這一份拾音放的（和沒寫是給誰的）updates/<版本>/；同一個 SHIYIN_HOME 的另一份拾音放的留著（第十六次 code review）
    nonisolated static func removeOwnStaged(in updates: URL = Paths.updatesDir, me: String = Updater.bundleKey(Bundle.main.bundleURL)) {
        let fm = FileManager.default
        for name in (try? fm.contentsOfDirectory(atPath: updates.path)) ?? [] {
            let dir = updates.appendingPathComponent(name, isDirectory: true)
            if let version = versionOf(folder: name), belongsToOtherCopy(dir, version: version, me: me) { continue }
            try? fm.removeItem(at: dir)
        }
    }

    /// updates/<版本>/ 是另一份拾音放的、那一份還用得到：target 寫的不是這一份，那裡還有拾音、版本比放好的舊。
    /// 那一份被搬走、刪掉、已經是這一版以上的話不算（不然留在 updates/ 永遠沒人刪，第十七次 code review）
    nonisolated static func belongsToOtherCopy(_ dir: URL, version: String, me: String) -> Bool {
        guard let target = try? String(contentsOf: dir.appendingPathComponent("target"), encoding: .utf8), target != me,
              let info = NSDictionary(contentsOf: URL(fileURLWithPath: target).appendingPathComponent("Contents/Info.plist")),
              let installed = info["CFBundleShortVersionString"] as? String else { return false }
        return isNewer(version, than: installed)
    }

    /// 比對是不是同一份拾音用的路徑（解開捷徑）
    nonisolated static func bundleKey(_ url: URL) -> String {
        url.resolvingSymlinksInPath().standardizedFileURL.path
    }

    /// 這個資料夾本身是一個掛載點（它所在的磁碟就是它自己）
    nonisolated static func isMountPoint(_ url: URL) -> Bool {
        guard let volume = try? url.resourceValues(forKeys: [.volumeURLKey]).volume else { return false }
        return volume.resolvingSymlinksInPath().standardizedFileURL.path == url.resolvingSymlinksInPath().standardizedFileURL.path
    }

    nonisolated static func detachMounts(in tmp: URL = Paths.tmpDir) {
        let fm = FileManager.default
        for name in (try? fm.contentsOfDirectory(atPath: tmp.path)) ?? [] {
            let mount = tmp.appendingPathComponent(name).appendingPathComponent("mnt", isDirectory: true)
            // 只卸載真的掛著的：attach 前就建好資料夾，當機、重開機後留著的是一般的資料夾，對它 detach -force 可能卸掉它所在的磁碟（第十四次 code review）
            guard isMountPoint(mount) else { continue }
            let detach = Process()
            detach.executableURL = URL(fileURLWithPath: "/usr/bin/hdiutil")
            detach.arguments = ["detach", mount.path, "-force"]
            detach.standardOutput = FileHandle.nullDevice
            detach.standardError = FileHandle.nullDevice
            try? detach.run()
            detach.waitUntilExit()
        }
    }

    /// 唯讀掛載 DMG，把裡面的拾音複製出來
    private static func extractApp(from dmg: URL, into work: URL) async throws -> URL {
        let mount = work.appendingPathComponent("mnt", isDirectory: true)
        try FileManager.default.createDirectory(at: mount, withIntermediateDirectories: true)
        let attach = try await Subprocess(URL(fileURLWithPath: "/usr/bin/hdiutil"),
                                          ["attach", "-nobrowse", "-readonly", "-noautoopen", "-mountpoint", mount.path, dmg.path])
            .run(timeout: 120)
        guard attach.succeeded else { throw UpdateError.noApp }
        defer {
            let detach = Process()
            detach.executableURL = URL(fileURLWithPath: "/usr/bin/hdiutil")
            detach.arguments = ["detach", mount.path, "-force"]
            try? detach.run()
            detach.waitUntilExit()
        }
        let items = (try? FileManager.default.contentsOfDirectory(at: mount, includingPropertiesForKeys: nil)) ?? []
        guard let app = items.first(where: { $0.pathExtension == "app" && Bundle(url: $0)?.bundleIdentifier == Bundle.main.bundleIdentifier })
        else { throw UpdateError.noApp }
        let staged = work.appendingPathComponent("Shiyin.app", isDirectory: true)
        let copy = try await Subprocess(URL(fileURLWithPath: "/usr/bin/ditto"), [app.path, staged.path]).run(timeout: 300)
        guard copy.succeeded else { throw UpdateError.noApp }
        return staged
    }

    /// Developer ID 版的拾音（design §112.3）：Apple 發的 Developer ID 憑證、這個 Team 簽的、bundle id 是拾音。
    /// 是真的 Developer ID 版 `codesign -d -r-` 印出來的 designated requirement；Team ID 是作者的開發者帳號
    nonisolated static let developerTeamID = "YBKD3L94QR"
    nonisolated static func developerIDRequirement(team: String = developerTeamID) -> String {
        "identifier \"com.weiwei.shiyin\" and anchor apple generic and certificate 1[field.1.2.840.113635.100.6.2.6]"
            + " and certificate leaf[field.1.2.840.113635.100.6.1.13] and certificate leaf[subject.OU] = \"\(team)\""
    }

    /// 新 app 的簽章要有效，而且符合目前這個 app 的 designated requirement（自簽憑證時等於同一張憑證），
    /// 或是 Developer ID 版的拾音（過渡，design §112.3：自簽的版本要能更新成 Developer ID 簽的版本；
    /// 換成 Developer ID 之後這兩個條件是同一條）
    nonisolated static func checkSignature(_ app: URL, team: String = developerTeamID) throws {
        var selfCode: SecCode?
        var selfStatic: SecStaticCode?
        var requirement: SecRequirement?
        guard SecCodeCopySelf([], &selfCode) == errSecSuccess, let selfCode,
              SecCodeCopyStaticCode(selfCode, [], &selfStatic) == errSecSuccess, let selfStatic,
              SecCodeCopyDesignatedRequirement(selfStatic, [], &requirement) == errSecSuccess, let requirement
        else { throw UpdateError.signature(String(localized: "讀不到目前 app 的簽章")) }
        var newStatic: SecStaticCode?
        guard SecStaticCodeCreateWithPath(app as CFURL, [], &newStatic) == errSecSuccess, let newStatic else {
            throw UpdateError.signature(String(localized: "讀不到新版的簽章"))
        }
        let flags = SecCSFlags(rawValue: UInt32(kSecCSCheckAllArchitectures | kSecCSCheckNestedCode | kSecCSStrictValidate))
        let status = SecStaticCodeCheckValidity(newStatic, flags, requirement)
        guard status != errSecSuccess else { return }
        var developerID: SecRequirement?
        if SecRequirementCreateWithString(developerIDRequirement(team: team) as CFString, [], &developerID) == errSecSuccess, let developerID,
           SecStaticCodeCheckValidity(newStatic, flags, developerID) == errSecSuccess {
            log.info("update signed with Developer ID")
            return
        }
        // 兩個都不符合：說的是跟目前的簽章比的結果（一般人遇到的是這個）
        throw UpdateError.signature(SecCopyErrorMessageString(status, nil) as String? ?? String(localized: "錯誤代碼 \(status)"))
    }

    /// 替換腳本（design §142.4）：路徑用參數傳入。
    /// 等這個 app 結束 → 新版先複製到目標旁邊 → 有人又打開了就這次不換 → 舊版改名備份、新版改名成目標（同一個資料夾裡的改名，一瞬間）
    /// → 成功刪備份和放好的新版、失敗還原 → 要的話重新開啟。關機、登出時系統送的 TERM 不理，換完再走
    nonisolated static let replacementScript = """
    #!/bin/sh
    trap '' TERM HUP INT
    pid="$1"; new="$2"; target="$3"; work="$4"; relaunch="$5"; expected="$6"
    backup="$target.updating"; incoming="$target.update-new"
    # 要重新打開的，換成、沒換成都要打開（換不了就打開舊版）
    finish() { [ "$relaunch" = "1" ] && /usr/bin/open "$target"; exit "$1"; }
    i=0
    while kill -0 "$pid" 2>/dev/null; do
      i=$((i + 1)); [ "$i" -gt 600 ] && finish 1
      sleep 0.1
    done
    # 拾音又被打開了（目標的執行檔在跑）。AI 工具開著的 MCP 伺服器（同一個執行檔加 --mcp）不算
    running() {
      # 從 Finder 開的拾音沒有 LANG：C locale 的 ps 會把中文路徑（例如「拾.app」）跳脫成 M-… ，比對不到
      LC_ALL=en_US.UTF-8 /bin/ps -axo args= | {
        while IFS= read -r line; do
          case "$line" in
            *" --mcp"*) ;;
            "$target/Contents/MacOS/"*) exit 0 ;;
          esac
        done
        exit 1
      }
    }
    rm -rf "$incoming" "$backup"
    if ! /usr/bin/ditto "$new" "$incoming"; then rm -rf "$incoming"; finish 1; fi
    if running; then rm -rf "$incoming"; exit 0; fi
    # 結束之後使用者自己裝了別的版本（官網下載的拖進來）：不要換回放好的那一版。放好的留著，下次打開時不比較新就刪掉
    if [ -n "$expected" ]; then
      now=$(/usr/libexec/PlistBuddy -c "Print :CFBundleShortVersionString" "$target/Contents/Info.plist" 2>/dev/null)
      if [ "$now" != "$expected" ]; then rm -rf "$incoming"; finish 0; fi
    fi
    if mv "$target" "$backup"; then
      if mv "$incoming" "$target"; then
        rm -rf "$backup" "$work"
      else
        mv "$backup" "$target"; rm -rf "$incoming"
      fi
    else
      rm -rf "$incoming"
    fi
    finish 0
    """

    @discardableResult
    /// environment：nil 是照拾音自己的（測試給一份沒有 LANG 的，同從 Finder 打開的拾音）
    /// expected：結束時目標的版本（換之前再看一次，不一樣就是使用者自己裝了別的，不換）
    nonisolated static func launchReplacement(staged: URL, target: URL, work: URL, relaunch: Bool, expected: String,
                                              pid: Int32 = ProcessInfo.processInfo.processIdentifier,
                                              environment: [String: String]? = nil) throws -> Process {
        let script = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-replace-\(UUID().uuidString).sh")
        try replacementScript.write(to: script, atomically: true, encoding: .utf8)
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = [script.path, String(pid), staged.path, target.path, work.path, relaunch ? "1" : "0", expected]
        if let environment { process.environment = environment }
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try process.run()
        return process
    }
}
