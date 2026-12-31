#if SHIYIN_LIVE_ACTIVITY
import ActivityKit
import AppKit

/// 錄音中的系統即時動態（R81.13、design §57.5）：每秒看一次錄音的狀態，真的變了才 update（開始、暫停、繼續、提醒換了、已標記、停止）。
/// 時間由系統自己跳（timerStart），不送音量、即時逐字稿。系統有就用；開著「分享畫面時藏起拾音的視窗」時不用（分享整個螢幕時對方看得到系統的島），
/// 以前關掉的（`liveActivity`）照舊關著（R181.3）。開著的時候錄音島收起來（R81.13.3）
@available(macOS 27.3, *)
@MainActor
final class LiveActivityController {
    static let shared = LiveActivityController()

    private weak var model: AppModel?
    private var activity: Activity<RecordingActivityAttributes>?
    private var current: RecordingActivityAttributes.ContentState?
    private var timer: Timer?
    /// 開始失敗的原因（沒開、系統不給）：同一場只記一次 log、不每秒重試
    private var failedMeeting: Int64?
    /// 系統只讓前景的 app 開始（.visibility，R81.13.5）：在背景開始錄的（快捷鍵、選單列、自動開始）等拾音到前景再試
    private var waitingForeground: Int64?
    /// 按鈕的 Darwin 通知在聽哪一個活動的 token（design §57.5、D274）
    private var observedToken: String?
    /// 按了標記重點：到這個時間前按鈕顯示「已標記」
    private var bookmarkedUntil = Date.distantPast
    private(set) var lastError: String?

    /// 系統的活動開著：錄音島只在提示、展開的提醒、截圖的縮圖時出現（R81.13.3）。
    /// 使用者在系統那邊關掉、系統自己結束的不算（下一秒 sync 會收掉）
    var isShowing: Bool { activity.map { $0.activityState == .active || $0.activityState == .stale } ?? false }

    func install(_ model: AppModel) {
        guard timer == nil else { return }
        self.model = model
        // 上一次結束時沒收掉的（當掉、強制結束）：先收掉，免得系統的島上留著不會動的錄音
        for leftover in Activity<RecordingActivityAttributes>.activities {
            Task { await leftover.end(nil, dismissalPolicy: .immediate) }
        }
        timer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { _ in
            MainActor.assumeIsolated { LiveActivityController.shared.sync() }
        }
        timer?.tolerance = 0.2
    }

    func sync() {
        guard let model else { return }
        let recorder = model.recorder
        guard AppSettings.liveActivity, !AppSettings.hideFromScreenSharing, recorder.isRecording, let meetingId = recorder.meetingId else { end(); return }
        let hint = IslandHint.current(model)
        let state = RecordingActivityAttributes.ContentState(
            paused: recorder.isPaused, timerStart: Date().addingTimeInterval(-recorder.elapsed),
            elapsedWhenPaused: recorder.elapsedSeconds, hint: hint?.text, hintSymbol: hint?.symbol,
            bookmarked: Date() < bookmarkedUntil)
        if let activity, activity.attributes.meetingId == meetingId {
            // 使用者在系統那邊關掉、系統自己結束：這一場不再開，錄音島接手（R81.13.3）；.pending（還沒顯示）等它
            if activity.activityState == .ended || activity.activityState == .dismissed {
                end()
                failedMeeting = meetingId
                log.info("live activity ended by the system")
                return
            }
            guard let current, Self.changed(current, state) else { return }
            self.current = state
            Task { await activity.update(ActivityContent(state: state, staleDate: nil)) }
            return
        }
        end()
        guard failedMeeting != meetingId, waitingForeground != meetingId || NSApp.isActive else { return }
        do {
            let token = UUID().uuidString
            activity = try Activity.request(attributes: RecordingActivityAttributes(meetingId: meetingId, token: token, labels: Self.labels),
                                            content: ActivityContent(state: state, staleDate: nil))
            current = state
            lastError = nil
            waitingForeground = nil
            observe(token)
            log.info("live activity started")
        } catch ActivityAuthorizationError.visibility {
            lastError = "visibility"  // l10n-skip
            guard waitingForeground != meetingId else { return }
            waitingForeground = meetingId
            log.info("live activity waits for foreground")
        } catch {
            failedMeeting = meetingId
            lastError = error.localizedDescription
            log.error("live activity not started: \(error.localizedDescription, privacy: .public)")
        }
    }

    /// 照介面語言翻好的字（同錄音島的按鈕）
    private static var labels: RecordingActivityAttributes.Labels {
        .init(recording: String(localized: "錄音中"), paused: String(localized: "已暫停"),
              pause: String(localized: "暫停"), resume: String(localized: "繼續"),
              bookmark: String(localized: "標記重點"), bookmarked: String(localized: "已標記"),
              open: String(localized: "打開拾音"), stop: String(localized: "停止並轉錄"))
    }

    /// 只有暫停、提醒換了、已標記、時間的起點差超過 2 秒（暫停後繼續）才算變了；每秒的計時誤差不算
    static func changed(_ old: RecordingActivityAttributes.ContentState, _ new: RecordingActivityAttributes.ContentState) -> Bool {
        old.paused != new.paused || old.hint != new.hint || old.hintSymbol != new.hintSymbol || old.bookmarked != new.bookmarked
            || (!new.paused && abs(old.timerStart.timeIntervalSince(new.timerStart)) > 2)
            || (new.paused && old.elapsedWhenPaused != new.elapsedWhenPaused)
    }

    private func end() {
        stopObserving()
        guard let activity else { return }
        self.activity = nil
        current = nil
        Task { await activity.end(nil, dismissalPolicy: .immediate) }
        log.info("live activity ended")
    }

    /// 結束 app（錄音中）：馬上收掉系統的活動，不然島上會留著不會動的「錄音中」，到下次打開拾音才收（install）。
    /// done 在背景叫；沒有活動時馬上叫。不能用 MainActor 的 Task 等：結束時主佇列可能不再執行別的工作（design §20.12）
    func endNow(_ done: @escaping @Sendable () -> Void) {
        timer?.invalidate()
        stopObserving()
        guard let activity else { done(); return }
        self.activity = nil
        Task.detached {
            await activity.end(nil, dismissalPolicy: .immediate)
            done()
        }
    }

    // MARK: 按鈕（design §57.5、D274）

    /// 聽這個活動的按鈕：extension 裡的 intent 送 com.weiwei.shiyin.recording.<token>.<動作>
    private func observe(_ token: String) {
        stopObserving()
        observedToken = token
        let center = CFNotificationCenterGetDarwinNotifyCenter()
        let observer = Unmanaged.passUnretained(self).toOpaque()
        for action in RecordingActivityAttributes.Action.allCases {
            let name = RecordingActivityAttributes.controlNotification(action, token: token)
            CFNotificationCenterAddObserver(center, observer, { _, _, name, _, _ in
                guard let name = name?.rawValue as String? else { return }
                DispatchQueue.main.async { MainActor.assumeIsolated { LiveActivityController.shared.received(name) } }
            }, name as CFString, nil, .deliverImmediately)
        }
    }

    private func stopObserving() {
        guard observedToken != nil else { return }
        observedToken = nil
        CFNotificationCenterRemoveEveryObserver(CFNotificationCenterGetDarwinNotifyCenter(), Unmanaged.passUnretained(self).toOpaque())
    }

    /// 收到按鈕：只做這個活動的、而且那一場還在錄（同錄音島的按鈕）
    private func received(_ name: String) {
        guard let model, let token = observedToken, let activity, activity.attributes.token == token,
              model.recorder.isRecording, let id = model.recorder.meetingId, activity.attributes.meetingId == id,
              let action = RecordingActivityAttributes.Action.allCases.first(where: {
                  RecordingActivityAttributes.controlNotification($0, token: token) == name
              }) else { return }
        let recorder = model.recorder
        switch action {
        case .pause: recorder.pause()
        case .resume: recorder.resume()
        case .bookmark:
            model.addBookmark(at: recorder.elapsed, meetingId: id)
            bookmarkedUntil = Date().addingTimeInterval(1.5)
        case .open:
            // 背景的 app 自己 NSApp.activate() 會被擋（macOS 的合作式啟用）：經過 LaunchServices 重新打開自己
            model.reveal(id)
            let configuration = NSWorkspace.OpenConfiguration()
            configuration.activates = true
            NSWorkspace.shared.openApplication(at: Bundle.main.bundleURL, configuration: configuration)
            NSApp.activate()
        case .stop: recorder.stop()
        }
        log.info("live activity button: \(action.rawValue, privacy: .public)")
        sync()
    }

    #if DEBUG
    var debugInfo: [String: Any] {
        ["active": activity != nil, "paused": current?.paused ?? false, "hint": current?.hint ?? "",
         "bookmarked": current?.bookmarked ?? false, "observing": observedToken != nil, "showing": isShowing,
         "enabled": ActivityAuthorizationInfo().areActivitiesEnabled, "error": lastError ?? ""]
    }

    /// DEBUG 的 liveactivity systemend：活動從系統那邊結束（同使用者在系統關掉），驗錄音島接手、同一場不再開
    func debugSystemEnd() {
        guard let activity else { return }
        Task { await activity.end(nil, dismissalPolicy: .immediate) }
    }

    /// DEBUG 的 liveactivity press <動作>：等於按了即時動態的按鈕（同 extension 送的通知、帶這個活動的 token，別的拾音收不到）
    func debugPress(_ action: String) {
        guard let token = observedToken, let action = RecordingActivityAttributes.Action(rawValue: action) else { return }
        let name = RecordingActivityAttributes.controlNotification(action, token: token)
        CFNotificationCenterPostNotification(CFNotificationCenterGetDarwinNotifyCenter(), CFNotificationName(name as CFString), nil, nil, true)
    }
    #endif
}

#endif
