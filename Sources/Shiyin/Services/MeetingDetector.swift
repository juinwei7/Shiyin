import AppKit
import CoreAudio
import SwiftUI

/// 偵測線上會議（design §21.7、§153、R19.4、R184）：每 2 秒看哪些會議 app 在用麥克風，交給 `MeetingCalls` 判斷；
/// 要提醒、要自動開始、會議好像結束了，都交給 AppModel
@MainActor
final class MeetingDetector {
    struct MeetingApp: Equatable {
        var bundleID: String      // 已知名單裡的 ID（helper 程序也歸到主程式）
        var name: String
    }

    enum Prompt: Equatable {
        case start(MeetingApp)
        /// 設定是自動開始（R184）：倒數完開始錄
        case autoStart(MeetingApp)
        /// 倒數完卻開始不了（沒有麥克風權限、音源開不起來，R184.2）
        case startFailed(MeetingApp)
        case stop(MeetingApp)
    }

    /// 偵測到線上會議時（R184.1）
    enum Mode: String, CaseIterable { case remind, auto, off }

    /// 已知的會議 app
    nonisolated static let meetingApps: [String: String] = [
        "us.zoom.xos": "Zoom", "com.microsoft.teams2": "Microsoft Teams", "com.microsoft.teams": "Microsoft Teams",
        "Cisco-Systems.Spark": "Webex", "com.cisco.webexmeetingsapp": "Webex", "com.apple.FaceTime": "FaceTime",
        "com.tinyspeck.slackmacgap": "Slack", "jp.naver.line.mac": "LINE", "com.hnc.Discord": "Discord",
    ]
    /// 瀏覽器：可能在開 Google Meet
    nonisolated static let browsers: [String: String] = [
        "com.google.Chrome": "Chrome", "com.apple.Safari": "Safari", "com.microsoft.edgemac": "Edge",
        "company.thebrowser.Browser": "Arc", "org.mozilla.firefox": "Firefox", "com.brave.Browser": "Brave",
    ]
    static let mutedKey = "meetingDetectionMuted"

    /// 要提醒時呼叫（AppModel 決定用通知還是浮動視窗）
    var onPrompt: ((Prompt) -> Void)?
    /// 自動開始這場錄音的 app 不到 1 分鐘就不用麥克風了（R184.4）
    var onBrief: ((MeetingApp) -> Void)?
    /// 現在有會議 app 在用麥克風（R95：倒數時會議又開始了就不停止）
    var meetingAppActive: Bool { calls.active }
    var isRecording: () -> Bool = { false }

    private var timer: Timer?
    private var calls = MeetingCalls()
    /// 看過第一次了（拾音剛打開、剛從「不用管」改回來時是 false）
    private(set) var watching = false
    /// 正在背景問系統哪些 app 在用麥克風：還沒回來就不再問
    private var querying = false
    #if DEBUG
    /// shiyinctl meetingapp：模擬某個 app 開始、停止用麥克風
    var simulated: [String: Bool] = [:]
    #endif

    /// 存兩個鍵（design §153.1）：舊版讀到「自動」時是「提醒我」
    nonisolated static func mode(detects: Bool, autoRecords: Bool) -> Mode { !detects ? .off : autoRecords ? .auto : .remind }
    static var mode: Mode { mode(detects: AppSettings.meetingDetection, autoRecords: AppSettings.meetingAutoRecord) }

    /// 自動開始錄，還是用問的（R184.3、R184.7）：瀏覽器用麥克風不一定是在開會；這次通話錄過一段、自己停掉的不能又開始
    nonisolated static func startsItself(_ bundleID: String, recorded: Bool, mode: Mode) -> Bool {
        mode == .auto && !recorded && meetingApps[bundleID] != nil
    }

    /// 現在正在用麥克風（倒數時每 0.5 秒看一次）
    func isUsing(_ app: MeetingApp) -> Bool { calls.isUsing(app.bundleID) }
    func startedRecording(for bundleID: String, automatically: Bool) { calls.startedRecording(for: bundleID, automatically: automatically) }
    func forget(_ app: MeetingApp) { calls.forget(app.bundleID) }
    func askLater(_ app: MeetingApp) { calls.askLater(app.bundleID) }

    static var muted: [String] { UserDefaults.standard.stringArray(forKey: mutedKey) ?? [] }

    static func mute(_ bundleID: String) {
        var list = muted
        if !list.contains(bundleID) { list.append(bundleID) }
        UserDefaults.standard.set(list, forKey: mutedKey)
    }

    static func unmute(_ bundleID: String) {
        UserDefaults.standard.set(muted.filter { $0 != bundleID }, forKey: mutedKey)
    }

    static func displayName(_ bundleID: String) -> String {
        meetingApps[bundleID] ?? browsers[bundleID].map { String(localized: "\($0)（可能是 Google Meet）") } ?? bundleID
    }

    func start() {
        guard timer == nil else { return }
        let timer = Timer(timeInterval: 2, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.tick() }
        }
        timer.tolerance = 0.5
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
    }

    /// 問系統要一個一個程序問，一次十幾毫秒：在背景問（原本在主執行緒，每 2 秒掉一兩格，2026-12-22 量的）
    private func tick() {
        guard Self.mode != .off else { stopWatching(); return }
        guard !querying else { return }
        querying = true
        Task.detached(priority: .utility) { [weak self] in
            let using = Self.runningMeetingApps()
            await self?.queried(using)
        }
    }

    private func queried(_ using: Set<String>) {
        querying = false
        if Self.mode == .off { stopWatching() } else { evaluate(simulating(using)) }
    }

    /// 「不用管」：是不看了，不是大家都停了。當成都停了的話，正在錄的會議會被停掉，自動開始的還會放到垃圾桶
    private func stopWatching() {
        calls = MeetingCalls()
        watching = false
    }

    private func evaluate(_ using: Set<String>) {
        if !watching {
            watching = true
            calls.alreadyRunning(using)
        }
        let muted = Set(Self.muted)
        for event in calls.update(now: Date(), using: using, recording: isRecording(), muted: muted) {
            switch event {
            case .start(let id, let recorded):
                log.info("meeting app started using the microphone: \(id, privacy: .public)")
                onPrompt?(Self.startsItself(id, recorded: recorded, mode: Self.mode) ? .autoStart(Self.app(id)) : .start(Self.app(id)))
            case .brief(let id, let others):
                // 別的會議 app 還在開（一場剛結束就換到另一個 app 開）：錄到的是那一場，繼續錄。瀏覽器、不要再提醒的本來就不會自己錄，不算
                guard !others.contains(where: { Self.meetingApps[$0] != nil && !muted.contains($0) }) else { continue }
                log.info("meeting app used the microphone for less than a minute: \(id, privacy: .public)")
                onBrief?(Self.app(id))
            case .stop(let id):
                log.info("meeting apps stopped using the microphone")
                onPrompt?(.stop(Self.app(id)))
            }
        }
    }

    static func app(_ id: String) -> MeetingApp { MeetingApp(bundleID: id, name: displayName(id)) }

    /// 正在用麥克風的已知會議 app（拾音自己、系統程序不算）
    nonisolated private static func runningMeetingApps() -> Set<String> {
        var result = Set<String>()
        for object in processObjects() {
            guard isRunningInput(object), let bundle = bundleID(object) else { continue }
            if let known = known(bundle) { result.insert(known) }
        }
        return result
    }

    private func simulating(_ using: Set<String>) -> Set<String> {
        #if DEBUG
        var result = using
        // 模擬的 app 也經過同一套對照（helper 程序歸到主程式）
        for (bundle, on) in simulated {
            guard let known = Self.known(bundle) else { continue }
            if on { result.insert(known) } else { result.remove(known) }
        }
        return result
        #else
        return using
        #endif
    }

    /// 正在用麥克風的 app（design §45.2、R57.2）：瀏覽器、找不到是誰時，被佔住的提示建議改用 Chrome
    struct MicrophoneUser: Equatable {
        var name: String
        var isBrowser: Bool
        /// Mac 上的通話（iPhone 轉接的電話、FaceTime，design §45.5、R57.7）
        var isCall = false
    }

    /// Mac 上的通話最優先，其次是已知的會議 app、瀏覽器，再其次是其他一般的 app；拾音自己、系統的背景程序不算。都沒有回傳 nil
    func microphoneUser() -> MicrophoneUser? {
        var known: MicrophoneUser?, other: MicrophoneUser?
        #if DEBUG
        // 模擬的 app（meetingapp）
        for (bundle, on) in simulated.sorted(by: { $0.key < $1.key }) where on {
            guard let user = Self.microphoneUser(bundle: bundle) else { continue }
            if user.isCall { return user }
            if known == nil { known = user }
        }
        #endif
        let own = ProcessInfo.processInfo.processIdentifier
        for object in Self.processObjects() {
            guard Self.isRunningInput(object), let pid = Self.pid(object), pid != own else { continue }
            let bundle = Self.bundleID(object) ?? ""
            guard bundle != Bundle.main.bundleIdentifier else { continue }   // 另一份拾音
            if let user = Self.microphoneUser(bundle: bundle) {
                // 聲音變 0 是通話開的語音處理，同時開著會議 app 也一樣（design §45.5）
                if user.isCall { return user }
                if known == nil { known = user }
            } else if other == nil, let app = NSRunningApplication(processIdentifier: pid), app.activationPolicy == .regular,
                      let name = app.localizedName {
                other = MicrophoneUser(name: name, isBrowser: false)
            }
        }
        return known ?? other
    }

    /// Mac 上的通話、已知的會議 app、瀏覽器。通話由系統的 avconferenced 收音（GitHub #11 的 log）；
    /// Safari 的網頁由 WebKit 的 GPU 程序收音（GitHub #4 的 log）
    static func microphoneUser(bundle: String) -> MicrophoneUser? {
        if bundle == "com.apple.avconferenced" { return MicrophoneUser(name: "avconferenced", isBrowser: false, isCall: true) }
        if bundle == "com.apple.WebKit.GPU" { return MicrophoneUser(name: "Safari", isBrowser: true) }
        guard let known = known(bundle) else { return nil }
        if let name = meetingApps[known] { return MicrophoneUser(name: name, isBrowser: false) }
        return browsers[known].map { MicrophoneUser(name: $0, isBrowser: true) }
    }

    /// 已知名單裡的 ID：完全相同，或是它的 helper（前綴相同，例如 com.google.Chrome.helper）
    nonisolated static func known(_ bundle: String) -> String? {
        // Safari 的網頁由 WebKit 的 GPU 程序收音（GitHub #4 的 log）；別的 app 裡的網頁也是它，Safari 沒開著就不算
        if bundle == "com.apple.WebKit.GPU" {
            return NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.Safari").isEmpty ? nil : "com.apple.Safari"
        }
        let all = Array(meetingApps.keys) + Array(browsers.keys)
        return all.first { bundle == $0 || bundle.hasPrefix($0 + ".") }
    }

    // MARK: Core Audio 的程序物件（macOS 14.2+，不需要權限）

    nonisolated private static func processObjects() -> [AudioObjectID] {
        AudioHAL.objects(AudioHAL.system, kAudioHardwarePropertyProcessObjectList)
    }

    nonisolated private static func isRunningInput(_ object: AudioObjectID) -> Bool {
        (AudioHAL.value(object, kAudioProcessPropertyIsRunningInput, as: UInt32.self) ?? 0) != 0
    }

    nonisolated private static func pid(_ object: AudioObjectID) -> pid_t? {
        AudioHAL.value(object, kAudioProcessPropertyPID, as: pid_t.self)
    }

    nonisolated private static func bundleID(_ object: AudioObjectID) -> String? {
        AudioHAL.string(object, kAudioProcessPropertyBundleID).flatMap { $0.isEmpty ? nil : $0 }
    }
}

/// 沒有通知權限時的提醒：不搶焦點的小浮動視窗，右上角，30 秒後自己收起（design §21.7）；倒數的到期限才收起（§153.3）
@MainActor
final class MeetingPromptPanel {
    static let shared = MeetingPromptPanel()
    private var panel: NSPanel?
    private var closeTask: Task<Void, Never>?
    #if DEBUG
    /// -debugQuietPrompts YES：不顯示（驗證時不要跳到使用者的畫面上），只記下目前的提醒
    private(set) var current: MeetingDetector.Prompt?
    var quiet: Bool { UserDefaults.standard.bool(forKey: "debugQuietPrompts") }
    #endif
    /// 目前提醒的按鈕動作（DEBUG 的 meetingaction 也用）
    private(set) var actions: [String: () -> Void] = [:]
    /// 開著的是定時停止的倒數（R110.3）：按鈕、改定時時收起
    private(set) var showsStopTimer = false

    /// prompt 是 nil：定時停止的倒數（R110.3）
    func show(_ prompt: MeetingDetector.Prompt?, actions: [(id: String, title: String, action: () -> Void)], message: String,
              deadline: Date? = nil, countdown: ((Int) -> String)? = nil) {
        close()
        showsStopTimer = prompt == nil
        var map: [String: () -> Void] = [:]
        for item in actions { map[item.id] = { [weak self] in self?.close(); item.action() } }
        self.actions = map
        #if DEBUG
        current = prompt
        if quiet { return }
        #endif
        let content = MeetingPromptView(message: message, deadline: deadline, countdown: countdown,
                                        buttons: actions.map { item in (item.title, map[item.id]!) })
        let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 420, height: 120),
                            styleMask: [.nonactivatingPanel, .titled, .fullSizeContentView], backing: .buffered, defer: false)
        panel.titleVisibility = .hidden
        panel.titlebarAppearsTransparent = true
        panel.isFloatingPanel = true
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.hidesOnDeactivate = false
        // 標題列是透明的（只為了圓角和陰影），內容不用避開它，不然上面會多一塊空白
        let hosting = NSHostingView(rootView: content)
        hosting.safeAreaRegions = []
        panel.contentView = hosting
        panel.setContentSize(panel.contentView!.fittingSize)
        if let screen = NSScreen.main?.visibleFrame {
            panel.setFrameOrigin(NSPoint(x: screen.maxX - panel.frame.width - 16, y: screen.maxY - panel.frame.height - 16))
        }
        #if DEBUG
        // 驗證用：同錄音島，放在桌面層，不會出現在使用者的畫面上（design §57.3）
        if UserDefaults.standard.bool(forKey: "debugIslandBehind") { panel.level = NSWindow.Level(Int(CGWindowLevelForKey(.desktopWindow)) + 1) }
        #endif
        panel.orderFrontRegardless()
        self.panel = panel
        let seconds = deadline.map { max(0, $0.timeIntervalSinceNow) + 2 } ?? 30
        closeTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            guard !Task.isCancelled else { return }
            self?.close()
        }
    }

    func perform(_ id: String) { actions[id]?() }

    func close() {
        closeTask?.cancel()
        panel?.orderOut(nil)
        panel = nil
        actions = [:]
        showsStopTimer = false
        #if DEBUG
        current = nil
        #endif
    }
}

private struct MeetingPromptView: View {
    let message: String
    let deadline: Date?
    let countdown: ((Int) -> String)?
    let buttons: [(String, () -> Void)]

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Group {
                if let deadline, let countdown {
                    TimelineView(.periodic(from: .now, by: 1)) { context in label(countdown(StopTimer.secondsLeft(deadline, now: context.date))) }
                } else {
                    label(message)
                }
            }
            HStack {
                Spacer()
                ForEach(Array(buttons.enumerated()), id: \.offset) { index, button in
                    if index == buttons.count - 1 {
                        Button(button.0, action: button.1).buttonStyle(.borderedProminent)
                    } else {
                        Button(button.0, action: button.1)
                    }
                }
            }
        }
        .padding(16)
        .frame(width: 420)   // 英文的三個按鈕在 360 放不下，「Don't Ask for This App」會被截掉
        .tint(.celadon)
    }

    private func label(_ text: String) -> some View {
        Label(text, systemImage: "waveform.circle.fill")
            .font(.callout)
            .fixedSize(horizontal: false, vertical: true)
    }
}
