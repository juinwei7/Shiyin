import AppKit
import SwiftUI

/// 錄音島（design §57、R81、D165、D166）：錄音中、偵測到會議時，螢幕上方正中間（有瀏海就接在瀏海兩側）的小視窗。
/// 全螢幕的 app 上、每個桌面都看得到；分享畫面、截圖拍不到；不搶焦點
@MainActor
final class RecordingIsland {
    static let shared = RecordingIsland()

    /// 設定「在螢幕上方顯示錄音島」（R81.8），預設開
    static var isEnabled: Bool { AppSettings.recordingIsland }

    /// 展開、收起的動畫（IslandRoot）：同一個形狀長大縮小。視窗變大時馬上放大、形狀在裡面長；變小時等動畫跑完才縮（shrinkDelay）
    static let spring = Animation.spring(response: 0.42, dampingFraction: 0.82)
    static let shrinkDelay: TimeInterval = 0.5
    /// 展開前先放大到這麼大（展開後的大小還不知道），動畫跑完再縮成展開後真正的大小
    static let canvas = CGSize(width: 420, height: 300)
    static var reduceMotion: Bool { NSWorkspace.shared.accessibilityDisplayShouldReduceMotion }

    let state = IslandState()
    private var panel: IslandPanel?
    private var timer: Timer?
    private var observers: [NSObjectProtocol] = []
    private var contentSize = CGSize(width: 200, height: 32)
    /// 視窗現在該多大：平常等於 contentSize；收起的動畫還在跑時是新舊的聯集（每 0.5 秒的 update 也照這個放）
    private var windowSize = CGSize(width: 200, height: 32)
    /// 收起時晚一點才縮視窗（形狀還在縮）
    private var shrinkTask: Task<Void, Never>?
    private weak var model: AppModel?

    func install(_ model: AppModel) {
        guard timer == nil else { return }
        self.model = model
        // 錄音的狀態、提醒都在 Recorder 上，每 0.5 秒看一次要不要出現、展開（便宜：只比對幾個值）
        timer = Timer.scheduledTimer(withTimeInterval: 0.5, repeats: true) { _ in
            MainActor.assumeIsolated { RecordingIsland.shared.update() }
        }
        timer?.tolerance = 0.1
        // 換 app、換桌面、螢幕設定變了：重新放到目前在用的螢幕
        let workspace = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.didActivateApplicationNotification, NSWorkspace.activeSpaceDidChangeNotification] {
            observers.append(workspace.addObserver(forName: name, object: nil, queue: .main) { _ in
                MainActor.assumeIsolated { RecordingIsland.shared.place(animated: false) }
            })
        }
        observers.append(NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { RecordingIsland.shared.place(animated: false) }
        })
    }

    // MARK: 偵測會議的提醒（R81.3）

    /// deadline、countdown：會議結束的倒數（R95）：訊息每秒換成剩下的秒數，倒數完才收起來（不是 30 秒）。
    /// prompt 是 nil：定時停止的倒數（R110.3）
    func showPrompt(_ prompt: MeetingDetector.Prompt?, actions: [(id: String, title: String, action: () -> Void)], message: String,
                    deadline: Date? = nil, countdown: ((Int) -> String)? = nil) {
        let value = IslandState.Prompt(prompt: prompt, message: message, actions: actions.map { item in
            IslandState.Action(id: item.id, title: item.title, run: { [weak self] in
                self?.closePrompt()
                item.action()
            })
        }, expires: deadline?.addingTimeInterval(2) ?? Date().addingTimeInterval(30), deadline: deadline, countdown: countdown)
        expand { [weak self] in
            self?.state.prompt = value
            self?.update()
        }
    }

    func perform(_ id: String) { state.prompt?.actions.first { $0.id == id }?.run() }

    // MARK: 截圖（design §83.2）

    /// 截好了：展開 1.5 秒顯示縮圖和「已截圖 12:34」
    func flashScreen(_ image: NSImage, at: Double) {
        let flash = IslandState.Flash(image: image, at: at, until: Date().addingTimeInterval(1.5))
        expand { [weak self] in
            self?.state.flash = flash
            self?.update()
        }
    }

    /// 要展開時（滑過、提醒、偵測會議、截圖）：視窗先放大，收起的島在大視窗裡置中、在螢幕上的位置不變，下一輪才換成展開，
    /// 形狀從原本的位置往外長（視窗跟著內容放大的話，SwiftUI 的動畫起點是舊視窗的左上角，看起來先跳到左邊再長；2026-12-12 使用者：「應該從原本位置擴散」）
    func expand(_ change: @escaping @MainActor () -> Void) {
        guard prepareCanvas() else { return change() }
        DispatchQueue.main.async { MainActor.assumeIsolated { change() } }
    }

    /// 視窗放大到 canvas（看得到、沒有減少動態效果、還沒那麼大時）；有放大回傳 true
    private func prepareCanvas() -> Bool {
        guard let panel, panel.isVisible, !Self.reduceMotion,
              windowSize.width < Self.canvas.width || windowSize.height < Self.canvas.height else { return false }
        shrinkTask?.cancel()
        // 萬一沒有展開（滑過又馬上出去）也要縮回來；先排好再放大：放大時 SwiftUI 可能馬上回報大小（contentSizeChanged），
        // 它會取消這個、排自己的，不能被這裡後寫的蓋掉
        shrinkTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(1))
            guard let self, !Task.isCancelled else { return }
            windowSize = contentSize
            place(animated: false)
        }
        windowSize = CGSize(width: max(windowSize.width, Self.canvas.width), height: max(windowSize.height, Self.canvas.height))
        place(animated: false)
        panel.contentView?.layoutSubtreeIfNeeded()
        return true
    }

    /// 截不到（沒有權限、要重新打開拾音）：當成提醒展開 10 秒
    func showScreenshotProblem() { update() }

    func closePrompt() {
        state.prompt = nil
        update()
    }

    // MARK: 出現、位置

    func update() {
        guard let model else { return }
        // 新的提醒要展開：先放大視窗，下一輪才換（同 expand）
        let key = IslandState.hintKey(model.recorder, screenshotProblem: model.screenshotProblem)
        if key != nil, key != state.hintKey, !state.hintExpanded, prepareCanvas() {
            DispatchQueue.main.async { MainActor.assumeIsolated { RecordingIsland.shared.update() } }
            return
        }
        state.tick(model.recorder, screenshotProblem: model.screenshotProblem)
        let show = Self.isEnabled && (model.recorder.isRecording || state.prompt != nil) && !yieldsToLiveActivity
        if show {
            let panel = ensurePanel(model)
            place(animated: false)
            if !panel.isVisible { panel.orderFrontRegardless() }
        } else if let panel, panel.isVisible {
            panel.orderOut(nil)
            state.hover = false
        }
    }

    /// 系統的即時動態開著（R81.13.3）：收起來、滑過的錄音島不畫（兩個疊在瀏海兩邊），提示、剛出現的提醒、截圖的縮圖照樣出現。
    /// 提醒有按鈕（「繼續錄」「知道了」）時也留著：系統的島只放得下那一句，按鈕只有錄音島有；滑鼠還在島上時不收（按鈕按到一半）
    private var yieldsToLiveActivity: Bool {
        #if SHIYIN_LIVE_ACTIVITY
        if #available(macOS 27.3, *), let model {
            return LiveActivityController.shared.isShowing && state.prompt == nil && state.flash == nil && !state.hintExpanded
                && !(state.hover && panel?.isVisible == true) && IslandHint.current(model)?.buttons.isEmpty != false
        }
        #endif
        return false
    }

    /// SwiftUI 的內容量好大小時呼叫：視窗跟著內容（收起時只有一小塊，不擋下面的視窗，R81.6）
    func contentSizeChanged(_ size: CGSize) {
        guard size.width > 0, size.height > 0, size != contentSize else { return }
        contentSize = size
        shrinkTask?.cancel()
        // 形狀由 SwiftUI 動畫：視窗先取新舊的聯集（變大馬上放大），等動畫跑完再縮成新的大小，形狀才不會被切到
        let union = CGSize(width: max(windowSize.width, size.width), height: max(windowSize.height, size.height))
        guard union != size, !Self.reduceMotion, panel?.isVisible == true else {
            windowSize = size
            return place(animated: false)
        }
        windowSize = union
        place(animated: false)
        shrinkTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(Self.shrinkDelay))
            guard let self, !Task.isCancelled else { return }
            windowSize = contentSize
            place(animated: false)
        }
    }

    private func ensurePanel(_ model: AppModel) -> IslandPanel {
        if let panel { return panel }
        let panel = IslandPanel(contentRect: NSRect(x: 0, y: 0, width: 600, height: 300),
                                styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = false
        panel.hidesOnDeactivate = false
        panel.isMovable = false
        panel.acceptsMouseMovedEvents = true
        // 一律拍不到（R81.7，不看「分享畫面時藏起拾音的視窗」的設定）
        panel.sharingType = .none
        #if DEBUG
        // 驗證：-debugIslandCapture YES 才拍得到；-debugIslandBehind YES 放在桌面層，不會出現在使用者的畫面上（design §57.3）
        if UserDefaults.standard.bool(forKey: "debugIslandCapture") { panel.sharingType = .readOnly }
        if UserDefaults.standard.bool(forKey: "debugIslandBehind") { panel.level = NSWindow.Level(Int(CGWindowLevelForKey(.desktopWindow)) + 1) }
        #endif
        let hosting = IslandHostingView(rootView: IslandRoot(state: state).environment(model))
        hosting.safeAreaRegions = []
        panel.contentView = hosting
        self.panel = panel
        return panel
    }

    func place(animated: Bool) {
        guard let panel, let screen = NSScreen.main ?? NSScreen.screens.first else { return }
        let notch = IslandNotch(screen: screen)
        if state.notch != notch { state.notch = notch }
        let width = max(windowSize.width, 1), height = max(windowSize.height, 1)
        let midX = notch.midX ?? screen.frame.midX
        // 有瀏海：上緣貼著螢幕的上緣；系統的動態島：跟它播放中的大小同一個上緣（D254）；沒有：選單列下方 6 pt
        let top = notch.systemIsland ? screen.frame.maxY - notch.top
            : notch.hasNotch ? screen.frame.maxY : screen.frame.maxY - notch.menuBarHeight - 6
        let frame = NSRect(x: (midX - width / 2).rounded(), y: top - height, width: width, height: height)
        guard panel.frame != frame else { return }
        if animated && panel.isVisible {
            NSAnimationContext.runAnimationGroup { context in
                context.duration = 0.2
                context.timingFunction = CAMediaTimingFunction(name: .easeOut)
                panel.animator().setFrame(frame, display: true)
            }
        } else {
            panel.setFrame(frame, display: true)
        }
    }

    #if DEBUG
    /// shiyinctl state 的 island（design §57.3）
    var debugInfo: [String: Any] {
        ["visible": panel?.isVisible ?? false, "mode": yieldsToLiveActivity ? "system" : state.debugMode(model?.recorder),
         "frame": panel.map { [$0.frame.minX, $0.frame.minY, $0.frame.width, $0.frame.height] } ?? [],
         "notch": state.notch.hasNotch, "systemIsland": state.notch.systemIsland, "windowNumber": panel?.windowNumber ?? 0,
         "prompt": state.prompt?.message ?? "", "hintKey": state.hintKey ?? ""]
    }
    #endif
}

/// 錄音島的狀態：滑過去、偵測會議的提醒、提醒展開到什麼時候（design §57.2）
@MainActor
@Observable
final class IslandState {
    struct Action {
        var id: String
        var title: String
        var run: () -> Void
    }

    struct Prompt {
        /// 會議 app 的提醒；nil 是定時停止的倒數（R110.3）
        var prompt: MeetingDetector.Prompt?
        var message: String
        var actions: [Action]
        var expires: Date
        /// 倒數到什麼時候、訊息怎麼寫（R95）；nil 是一般的提醒
        var deadline: Date? = nil
        var countdown: ((Int) -> String)? = nil
    }

    struct Flash {
        var image: NSImage
        var at: Double
        var until: Date
    }

    var hover = false { didSet { if hover && !oldValue { hoverSince = Date() } } }

    /// 什麼時候展開的（滑過、DEBUG 的 island hover on 都算）：觸控螢幕點一下時游標先移過來（展開），同一下點擊不能又把它收起來

    @ObservationIgnored var hoverSince = Date.distantPast
    var prompt: Prompt?
    /// 剛截好的畫面（design §83.2）
    var flash: Flash?
    /// 新的提醒出現後展開 10 秒（R81.2），之後收回成琥珀色的點
    private(set) var hintExpanded = false
    private(set) var hintKey: String?
    @ObservationIgnored private var expandedUntil = Date.distantPast
    var notch = IslandNotch.none

    /// 每 0.5 秒：提醒換了就展開 10 秒；偵測會議的提醒 30 秒沒按就收起來；截圖的縮圖 1.5 秒後收起來
    func tick(_ recorder: Recorder, screenshotProblem: ScreenShot.Failure? = nil) {
        let now = Date()
        if let prompt, prompt.expires < now { self.prompt = nil }
        if let flash, flash.until < now { self.flash = nil }
        let key = Self.hintKey(recorder, screenshotProblem: screenshotProblem)
        if key != hintKey {
            hintKey = key
            if key != nil { expandedUntil = now.addingTimeInterval(10) }
        }
        let expanded = key != nil && now < expandedUntil
        if expanded != hintExpanded { hintExpanded = expanded }
    }

    /// 目前的提醒是哪一個（順序同錄音畫面的提示列）：沒人說話 → 截不到圖 → 藍牙 → 收音 → 重新連接
    static func hintKey(_ recorder: Recorder, screenshotProblem: ScreenShot.Failure? = nil) -> String? {
        guard recorder.isRecording else { return nil }
        if recorder.idlePrompt { return "idle" }
        if let screenshotProblem { return "screenshot:\(screenshotProblem)" }
        if let mic = recorder.micHint { return "mic:\(mic.name)" }
        if let hint = recorder.levelHint { return "level:\(hint.rawValue)" }
        if let warning = recorder.deviceWarning { return "device:\(warning)" }
        return nil
    }

    #if DEBUG
    func debugMode(_ recorder: Recorder?) -> String {
        if prompt != nil { return "prompt" }
        guard recorder?.isRecording == true else { return "hidden" }
        if hover { return "hover" }
        if flash != nil { return "flash" }
        if hintExpanded { return "hint" }
        return "collapsed"
    }
    #endif
}

/// 瀏海的位置和大小；沒有瀏海時是選單列的高度
struct IslandNotch: Equatable {
    var width: CGFloat
    var height: CGFloat
    var midX: CGFloat?
    var menuBarHeight: CGFloat

    var hasNotch: Bool { midX != nil }
    /// 鏡頭是小小的挖孔、系統在它周圍畫動態島（2026 年的觸控 MacBook Pro，D254）：width 是中間（系統閒著的膠囊在裡面），height 是島的高度
    var systemIsland = false
    /// 兩翼各多寬（紅點、時間）；systemIsland 時島的上緣離螢幕多遠
    var wing: CGFloat = 64
    var top: CGFloat = 0

    /// 「瀏海」比這個窄的是挖孔加系統的動態島。預設縮放時觸控 MacBook Pro 59 pt（14、16 吋像素密度一樣）、瀏海的 MacBook 約 180～200 pt；
    /// 換「顯示器縮放」時兩種都等比例變（挖孔最寬約 80 pt、瀏海最窄約 150 pt），100 分得開。系統的動態島沒有 API 可以問（macOS 27.2），用寬度分
    static let systemIslandMaxCutout: CGFloat = 100
    /// 2026-12-12 在 Mac17,13（macOS 27.2、預設縮放）上量的：挖孔 59 pt；系統的島閒著 58×31、離上緣 8.5 pt，播放中（正在播放、即時動態）138×36、離上緣 4.5 pt。
    /// 拾音的島跟它播放中同高、同上緣，看起來是同一顆島：中間 84 pt（閒著的膠囊包在裡面）。換縮放時這些都照挖孔的寬度等比例變（實體大小不變）
    static let referenceCutout: CGFloat = 59
    static let systemPlayingWidth: CGFloat = 138
    static let systemIslandMiddle: CGFloat = 84
    static let systemIslandHeight: CGFloat = 36
    static let systemIslandTop: CGFloat = 4.5
    /// 系統的島播放中蓋在中間時，兩端要露出來的寬度：時間（約 35 pt）加邊距。不跟縮放變（字的大小不變）。
    /// 預設縮放時全長 138＋2×47＝232 pt（196 pt 時時間被蓋掉一半；266 pt 使用者說「有點長」）
    static let systemIslandClearance: CGFloat = 47

    static let none = IslandNotch(width: 0, height: 26, midX: nil, menuBarHeight: 24)

    init(width: CGFloat, height: CGFloat, midX: CGFloat?, menuBarHeight: CGFloat) {
        self.width = width
        self.height = height
        self.midX = midX
        self.menuBarHeight = menuBarHeight
    }

    init(screen: NSScreen) {
        let menuBar = max(0, screen.frame.maxY - screen.visibleFrame.maxY)
        var noNotch = false
        var cutout: (width: CGFloat, midX: CGFloat)?
        var notchHeight = screen.safeAreaInsets.top
        #if DEBUG
        noNotch = UserDefaults.standard.bool(forKey: "debugIslandNoNotch")
        // -debugSystemIsland YES：當成有系統動態島的螢幕（在沒有那種螢幕的 Mac 上驗 R81.11）
        if UserDefaults.standard.bool(forKey: "debugSystemIsland") { cutout = (Self.referenceCutout, screen.frame.midX) }
        // -debugCutoutWidth <pt> [-debugCutoutHeight <pt>]：當成這麼寬（、高）的瀏海或挖孔，在這台驗別種螢幕、別的縮放（D254）
        let debugWidth = UserDefaults.standard.double(forKey: "debugCutoutWidth")
        if debugWidth > 0 {
            cutout = (CGFloat(debugWidth), screen.frame.midX)
            let debugHeight = UserDefaults.standard.double(forKey: "debugCutoutHeight")
            if debugHeight > 0 { notchHeight = CGFloat(debugHeight) }
        }
        #endif
        // 瀏海＝螢幕的寬度扣掉左右兩塊選單列
        if cutout == nil, !noNotch, screen.safeAreaInsets.top > 0, let left = screen.auxiliaryTopLeftArea, let right = screen.auxiliaryTopRightArea {
            let width = screen.frame.width - left.width - right.width
            cutout = (width, screen.frame.minX + left.width + width / 2)
        }
        if let cutout, cutout.width < Self.systemIslandMaxCutout {
            // 系統的動態島（R81.11、D254）：把系統閒著的膠囊包在中間，跟它播放中同高；尺寸照挖孔的寬度等比例（顯示器縮放）
            let scale = cutout.width / Self.referenceCutout
            let middle = Self.systemIslandMiddle * scale
            self.init(width: middle, height: (Self.systemIslandHeight * scale).rounded(), midX: cutout.midX, menuBarHeight: menuBar)
            systemIsland = true
            top = Self.systemIslandTop * scale
            wing = ((Self.systemPlayingWidth * scale + 2 * Self.systemIslandClearance - middle) / 2).rounded()
        } else if let cutout {
            self.init(width: cutout.width, height: notchHeight, midX: cutout.midX, menuBarHeight: menuBar)
        } else {
            self.init(width: 0, height: 26, midX: nil, menuBarHeight: menuBar)
        }
    }
}

/// 不會變成 key、可以放在選單列上的視窗
final class IslandPanel: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
}

/// 拾音不在前面時，第一下就按得到島上的按鈕
final class IslandHostingView<Content: View>: NSHostingView<Content> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}
