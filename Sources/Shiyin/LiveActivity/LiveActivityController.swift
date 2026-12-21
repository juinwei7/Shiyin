#if SHIYIN_LIVE_ACTIVITY
import ActivityKit
import AppKit


/// 錄音中的系統即時動態（R81.13、design §57.5）：每秒看一次錄音的狀態，真的變了才 update（開始、暫停、繼續、提醒換了、停止）。
/// 時間由系統自己跳（timerStart），不送音量、即時逐字稿。設定 `liveActivity`（預設開；原型階段跟錄音島同時出現，R81.13.3 定了再改）
@available(macOS 27.3, *)
@MainActor
final class LiveActivityController {
    static let shared = LiveActivityController()

    private var activity: Activity<RecordingActivityAttributes>?
    private var current: RecordingActivityAttributes.ContentState?
    private var timer: Timer?
    /// 開始失敗的原因（沒開、系統不給）：同一場只記一次 log、不每秒重試
    private var failedMeeting: Int64?
    /// 系統只讓前景的 app 開始（.visibility）：在背景開始錄的（快捷鍵、選單列、自動開始）等拾音到前景再試
    private var waitingForeground: Int64?
    private(set) var lastError: String?

    static var isEnabled: Bool { UserDefaults.standard.object(forKey: "liveActivity") as? Bool ?? true }  // l10n-skip

    func install(_ model: AppModel) {
        guard timer == nil else { return }
        // 上一次結束時沒收掉的（當掉、強制結束）：先收掉，免得系統的島上留著不會動的錄音
        for leftover in Activity<RecordingActivityAttributes>.activities {
            Task { await leftover.end(nil, dismissalPolicy: .immediate) }
        }
        timer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { _ in
            MainActor.assumeIsolated { LiveActivityController.shared.sync(model) }
        }
    }

    func sync(_ model: AppModel) {
        let recorder = model.recorder
        guard Self.isEnabled, recorder.isRecording, let meetingId = recorder.meetingId else { end(); return }
        let hint = IslandHint.current(model)
        let state = RecordingActivityAttributes.ContentState(
            paused: recorder.isPaused, timerStart: Date().addingTimeInterval(-recorder.elapsed),
            elapsedWhenPaused: recorder.elapsedSeconds, hint: hint?.text, hintSymbol: hint?.symbol)
        if let activity, activity.attributes.meetingId == meetingId {
            guard let current, Self.changed(current, state) else { return }
            self.current = state
            Task { await activity.update(ActivityContent(state: state, staleDate: nil)) }
            return
        }
        end()
        guard failedMeeting != meetingId, waitingForeground != meetingId || NSApp.isActive else { return }
        do {
            activity = try Activity.request(attributes: RecordingActivityAttributes(meetingId: meetingId),
                                            content: ActivityContent(state: state, staleDate: nil))
            current = state
            lastError = nil
            waitingForeground = nil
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

    /// 只有暫停、提醒換了、時間的起點差超過 2 秒（暫停後繼續）才算變了；每秒的計時誤差不算
    static func changed(_ old: RecordingActivityAttributes.ContentState, _ new: RecordingActivityAttributes.ContentState) -> Bool {
        old.paused != new.paused || old.hint != new.hint || old.hintSymbol != new.hintSymbol
            || (!new.paused && abs(old.timerStart.timeIntervalSince(new.timerStart)) > 2)
            || (new.paused && old.elapsedWhenPaused != new.elapsedWhenPaused)
    }

    private func end() {
        guard let activity else { return }
        self.activity = nil
        current = nil
        Task { await activity.end(nil, dismissalPolicy: .immediate) }
        log.info("live activity ended")
    }

    /// 即時動態的按鈕送來的連結（原型，design §57.5）：shiyin://recording?action=…&meeting=<id>，id 要是錄音中的那一場
    static func handle(_ url: URL, model: AppModel) -> Bool {
        guard url.scheme == "shiyin", url.host == "recording",
              let items = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems else { return false }
        let recorder = model.recorder
        guard recorder.isRecording, let id = recorder.meetingId,
              items.first(where: { $0.name == "meeting" })?.value == String(id) else { return true }
        switch items.first(where: { $0.name == "action" })?.value {
        case "pause": recorder.pause()
        case "resume": recorder.resume()
        case "bookmark": model.addBookmark(at: recorder.elapsed, meetingId: id)
        case "stop": recorder.stop()
        default: break
        }
        shared.sync(model)
        return true
    }

    #if DEBUG
    var debugInfo: [String: Any] {
        ["active": activity != nil, "paused": current?.paused ?? false, "hint": current?.hint ?? "",
         "enabled": ActivityAuthorizationInfo().areActivitiesEnabled, "error": lastError ?? ""]
    }
    #endif
}

#endif
