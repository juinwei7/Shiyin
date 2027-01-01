import AppKit
import SwiftUI

// MARK: - 自己畫的選單（R105、design §79）

/// 「⋯」和右鍵選單的一項（自己畫的選單：圓角深色面板、細線圖示、右邊灰色的快捷鍵、子選單「›」）
struct MenuEntry: Identifiable {
    enum Kind {
        case action(() -> Void)
        case submenu([MenuEntry])
        case divider
        /// 段落的小灰字（「範本」「會議語言」），不能選
        case header
    }

    let id = UUID()
    var title = ""
    var icon: String?
    /// 只是提示（例如 ↩、⌘⌫），不註冊快捷鍵
    var shortcut: String?
    /// 標題下面一行小灰字（「從網址匯入…」的「影片、音檔、分享連結」，design §131.8）；有的話這一項比較高
    var detail: String?
    /// 標題後面的小標籤（聲紋自動帶入的與會者「自動」，GitHub #61），同會議頁名字後面的那個
    var badge: String?
    var destructive = false
    var enabled = true
    var kind: Kind
    /// 縮排幾格（子資料夾，R153.6）：一格 16 pt
    var indent = 0
    /// 滑過的說明（停用的原因，例如「子資料夾、有子資料夾的資料夾不能共用」）
    var help: String?
    /// 輔助使用唸的名字（子資料夾唸完整路徑）；nil 照標題
    var accessibilityName: String?

    static func action(_ title: String, icon: String? = nil, shortcut: String? = nil, detail: String? = nil, destructive: Bool = false,
                       enabled: Bool = true, indent: Int = 0, help: String? = nil, accessibilityName: String? = nil,
                       _ action: @escaping () -> Void) -> MenuEntry {
        MenuEntry(title: title, icon: icon, shortcut: shortcut, detail: detail, destructive: destructive, enabled: enabled, kind: .action(action),
                  indent: indent, help: help, accessibilityName: accessibilityName)
    }

    /// 系統選單（選單列、SwiftUI 的 Menu）的縮排：標題前面加全形空白（NSMenuItem 的 indentationLevel SwiftUI 拿不到）
    var indentedTitle: String { Self.indented(title, indent) }

    static func indented(_ title: String, _ indent: Int) -> String { String(repeating: "\u{3000}", count: max(0, indent)) + title }

    static func submenu(_ title: String, icon: String? = nil, badge: String? = nil, _ items: [MenuEntry]) -> MenuEntry {
        MenuEntry(title: title, icon: icon, badge: badge, enabled: !items.isEmpty, kind: .submenu(items))
    }

    static var divider: MenuEntry { MenuEntry(kind: .divider) }

    static func header(_ title: String) -> MenuEntry { MenuEntry(title: title, enabled: false, kind: .header) }

    /// 開關（取代選單裡的 Toggle）：開著時打勾
    static func toggle(_ title: String, isOn: Bool, enabled: Bool = true, _ set: @escaping (Bool) -> Void) -> MenuEntry {
        .action(title, icon: isOn ? "checkmark" : nil, enabled: enabled) { set(!isOn) }
    }

    /// 單選（取代 Picker）：選到的那一項打勾
    static func choices<Value: Equatable>(_ options: [(value: Value, title: String)], selected: Value,
                                          _ pick: @escaping (Value) -> Void) -> [MenuEntry] {
        options.map { option in .action(option.title, icon: option.value == selected ? "checkmark" : nil) { pick(option.value) } }
    }

    #if DEBUG
    /// DEBUG：選單的項目一行一個（子選單寫「移到資料夾 ▸ 客戶」，縮排是全形空白，停用的加「（停用）」、打勾的圖示加「（✓）」）
    static func debugTitles(_ entries: [MenuEntry], _ prefix: String = "") -> [String] {
        entries.flatMap { e -> [String] in
            if e.isDivider { return [prefix + "——"] }
            if e.isHeader { return [prefix + "【\(e.title)】"] }   // l10n-skip
            let line = prefix + e.indentedTitle + (e.badge.map { "［\($0)］" } ?? "")   // l10n-skip
                + (e.shortcut.map { "（\($0)）" } ?? "") + (e.destructive ? "（紅）" : "")   // l10n-skip
                + (e.icon == "checkmark" ? "（✓）" : "") + (e.enabled ? "" : "（停用）")   // l10n-skip
            if case .submenu(let items) = e.kind { return [line] + debugTitles(items, prefix + e.title + " ▸ ") }
            return [line]
        }
    }
    #endif

    var isDivider: Bool { if case .divider = kind { true } else { false } }
    var isHeader: Bool { if case .header = kind { true } else { false } }
}

/// 開著的選單：一個透明的面板（不搶焦點，跟系統選單一樣主視窗照樣是作用中的），子選單畫在旁邊、面板跟著變大。
/// 點選單外面、按 Esc、選了一項、切到別的 app 就關
@MainActor
final class FloatingMenuController {
    static let shared = FloatingMenuController()

    private var panel: NSPanel?
    private var monitors: [Any] = []
    /// 選單開著時讓作用中的視窗送滑鼠移動事件（滑過靠它，見 installMonitors），關掉時改回原本的
    private var movedWindow: (window: NSWindow, accepted: Bool)?
    private var state: FloatingMenuState?
    /// 看得到的第一層、子選單（不含陰影的邊）在螢幕上的位置，選單所在螢幕可以用的範圍（扣掉選單列、Dock）
    private var menuRect: NSRect = .zero
    private var submenuRect: NSRect?
    private var screenFrame: NSRect = .zero
    /// 量過的子選單大小（第一層的位置當鍵）
    private var submenuSizes: [Int: CGSize] = [:]

    var isOpen: Bool { panel != nil }

    #if DEBUG
    /// DEBUG 驗收時使用者在用別的 app，點別的 app 不關選單（floatothers off）
    var ignoreOtherApps = false

    /// DEBUG：開著的選單的項目（子選單寫「移到資料夾 ▸ 客戶」）、選某一項
    var debugTitles: [String] { state.map { MenuEntry.debugTitles($0.entries) } ?? [] }

    func debugPick(_ path: String) {
        guard let state else { return }
        var entries = state.entries
        let parts = path.components(separatedBy: " ▸ ")
        for (i, part) in parts.enumerated() {
            // 同名的子資料夾用完整路徑（輔助使用的名字）指定
            guard let entry = entries.first(where: { $0.title == part }) ?? entries.first(where: { $0.accessibilityName == part }) else { return }
            if i == parts.count - 1 { state.activate(entry) } else if case .submenu(let items) = entry.kind { entries = items }
        }
    }

    var debugWindowNumber: Int { panel?.windowNumber ?? -1 }

    /// DEBUG：面板、第一層、子選單、螢幕可以用的範圍（螢幕座標，左下原點）；比螢幕高的那一塊在捲
    var debugLayout: [String: Any] {
        func rect(_ r: NSRect?) -> [Double] { r.map { [$0.minX, $0.minY, $0.width, $0.height].map { Double($0) } } ?? [] }
        guard let panel, let state else { return [:] }
        return ["panel": rect(panel.frame), "menu": rect(menuRect), "submenu": rect(submenuRect), "screen": rect(screenFrame),
                "menuScrolls": state.scrolls(sub: false), "submenuScrolls": state.scrolls(sub: true)]
    }

    var debugState: String {
        guard let state else { return "" }
        let mouse = state.lastPoint.map { "\(Int($0.x)),\(Int($0.y))" } ?? "-"
        return "open=\(state.openSubmenu ?? -1) hl=\(state.highlighted ?? -1) sub=\(state.subHighlighted ?? -1) frame=\(state.submenuFrame) mouse=\(mouse)"
    }
    #endif

    /// 在螢幕上的一點打開（右鍵）：左上角對齊這一點
    func show(_ entries: [MenuEntry], at point: NSPoint, from parent: NSWindow? = nil) {
        show(entries, anchor: NSRect(origin: point, size: .zero), gap: 0, from: parent)
    }

    /// 右鍵（或 ⌃ 點）開的選單正在產生項目的時候，是那一下：看點在哪個字上（逐字稿「從這裡播放」，design §152）。
    /// 「⋯」、輔助使用開的是 nil
    private(set) var opening: NSEvent?

    /// 右鍵的地方
    func show(from event: NSEvent, in window: NSWindow, _ entries: () -> [MenuEntry]) {
        opening = event
        let items = entries()
        opening = nil
        show(items, at: window.convertPoint(toScreen: event.locationInWindow), from: window)
    }

    /// 在一個 view 下面打開（「⋯」按鈕）
    func show(_ entries: [MenuEntry], below view: NSView) {
        guard let window = view.window else { return }
        let rect = window.convertToScreen(view.convert(view.bounds, to: nil))
        show(entries, anchor: rect, gap: 4, from: window)
    }

    /// 選單的左上角對齊 anchor 的左下（往下 gap）。同系統選單（GitHub #44）：下面放不下、上面比較寬時開在 anchor 上面，
    /// 右邊放不下時右緣對齊 anchor 的右邊（右鍵就是開在游標左邊），還超出就挪進螢幕；比螢幕高的選單捲動
    private func show(_ entries: [MenuEntry], anchor: NSRect, gap: CGFloat, from parent: NSWindow?) {
        close()
        guard !entries.isEmpty else { return }
        screenFrame = (NSScreen.screens.first { $0.frame.contains(anchor.origin) } ?? parent?.screen ?? NSScreen.main)?.visibleFrame ?? .zero
        let state = FloatingMenuState(entries: entries) { [weak self] in self?.close() }
        state.placeSubmenu = { [weak self] index in self?.placeSubmenu(index) }
        self.state = state
        let host = NSHostingView(rootView: FloatingMenuView(state: state))
        let size = Self.size(host, limit: screenFrame.height)
        // 先量再清掉：sizingOptions 是空的時候 fittingSize 一律是 0×0（5.5.3 以前因此往上、往左挪從沒作用過，選單一律往下長）。
        // 清掉是為了面板的大小由這裡決定，不被內容的限制條件拉著跑
        host.sizingOptions = []
        state.mainSize = size
        state.heightLimit = screenFrame.height

        let below = anchor.minY - gap - screenFrame.minY, above = screenFrame.maxY - anchor.maxY - gap
        var top = size.height <= below || below >= above ? anchor.minY - gap : anchor.maxY + gap + size.height
        top = min(max(top, screenFrame.minY + size.height), screenFrame.maxY)
        var left = anchor.minX
        if left + size.width > screenFrame.maxX { left = anchor.maxX - size.width }
        left = min(max(left, screenFrame.minX), screenFrame.maxX - size.width)
        menuRect = NSRect(x: left, y: top - size.height, width: size.width, height: size.height)

        let panel = NSPanel(contentRect: NSRect(origin: .zero, size: size), styleMask: [.borderless, .nonactivatingPanel],
                            backing: .buffered, defer: false)
        panel.isFloatingPanel = true
        // 主視窗在桌面層（DEBUG 驗收時放在所有視窗後面）時選單也跟著放低，不出現在使用者的畫面上
        if let parent, parent.level < .normal {
            panel.level = NSWindow.Level(rawValue: parent.level.rawValue + 1)
        } else {
            panel.level = .popUpMenu
        }
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = false   // 陰影畫在內容裡（圓角）
        panel.hidesOnDeactivate = true
        panel.contentView = host
        self.panel = panel
        layout()
        panel.orderFront(nil)
        installMonitors()
    }

    func close() {
        monitors.forEach(NSEvent.removeMonitor)
        monitors = []
        if let movedWindow { movedWindow.window.acceptsMouseMovedEvents = movedWindow.accepted }
        movedWindow = nil
        panel?.orderOut(nil)
        panel = nil
        state = nil
        submenuRect = nil
        submenuSizes = [:]
    }

    /// 選單畫出來的大小（不含陰影的邊），高度最多 limit（再高就捲）
    private static func size(_ host: NSView, limit: CGFloat) -> CGSize {
        let inset = FloatingMenuView.shadowInset, fitting = host.fittingSize
        return CGSize(width: fitting.width - 2 * inset, height: min(fitting.height - 2 * inset, limit))
    }

    /// 子選單打開、換、關上時排位置（state 換 openSubmenu 時叫）：跟它那一列同高，下面放不下就往上挪；
    /// 右邊放不下、左邊比較寬時開在第一層的左邊（同系統選單）。第一層不動
    private func placeSubmenu(_ index: Int?) {
        guard let state, let panel, let index, state.entries.indices.contains(index),
              case .submenu(let items) = state.entries[index].kind else {
            submenuRect = nil
            layout()
            return
        }
        let size = submenuSizes[index] ?? Self.size(NSHostingView(rootView: FloatingMenuView(state: FloatingMenuState(entries: items) {})),
                                                    limit: screenFrame.height)
        submenuSizes[index] = size
        state.subSize = size
        // 那一列的上緣：照畫面回報的框（第一層捲過也對），還沒有的話照列數算。子選單的面板比它的第一列高 5（內距）
        let rowTop = state.rowFrames[index].map { panel.frame.maxY - $0.minY }
            ?? menuRect.maxY - FloatingMenuView.padding - FloatingMenuView.height(of: Array(state.entries.prefix(index)), padded: false)
        let top = min(max(rowTop + FloatingMenuView.padding, screenFrame.minY + size.height), screenFrame.maxY)
        let spacing = FloatingMenuView.submenuSpacing
        let right = screenFrame.maxX - menuRect.maxX - spacing, left = menuRect.minX - spacing - screenFrame.minX
        let x = size.width <= right || right >= left ? menuRect.maxX + spacing : menuRect.minX - spacing - size.width
        submenuRect = NSRect(x: x, y: top - size.height, width: size.width, height: size.height)
        layout()
    }

    /// 面板＝第一層和子選單合起來、往外留陰影的邊；兩塊在面板裡的位置交給畫面（左上原點）
    private func layout() {
        guard let panel, let state else { return }
        let union = submenuRect.map { menuRect.union($0) } ?? menuRect
        func origin(_ r: NSRect) -> CGPoint { CGPoint(x: r.minX - union.minX, y: union.maxY - r.maxY) }
        state.mainOrigin = origin(menuRect)
        state.subOrigin = submenuRect.map(origin) ?? .zero
        let inset = FloatingMenuView.shadowInset
        panel.setFrame(union.insetBy(dx: -inset, dy: -inset), display: true)
    }

    private func installMonitors() {
        // 點在選單外面：關掉，這一下不往下傳（同系統選單）
        if let m = NSEvent.addLocalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown, .otherMouseDown], handler: { [weak self] event in
            guard let self, let panel = self.panel else { return event }
            if event.window === panel { return event }
            self.close()
            return nil
        }) { monitors.append(m) }
        if let m = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown], handler: { [weak self] _ in
            Task { @MainActor in
                #if DEBUG
                if self?.ignoreOtherApps == true { return }
                #endif
                self?.close()
            }
        }) { monitors.append(m) }
        // 滑過：面板不是作用中的視窗，SwiftUI 的 onHover 有時慢半拍（快速斜著移到子選單時經過的列來不及算），
        // app 收到滑鼠移動就自己算游標在哪一列
        if let key = NSApp.keyWindow {
            movedWindow = (key, key.acceptsMouseMovedEvents)
            key.acceptsMouseMovedEvents = true
        }
        if let m = NSEvent.addLocalMonitorForEvents(matching: [.mouseMoved, .leftMouseDragged], handler: { [weak self] event in
            guard let self, let panel = self.panel, let content = panel.contentView else { return event }
            // 事件的位置換成面板裡的位置（左上原點）
            let screen = event.window.map { $0.convertPoint(toScreen: event.locationInWindow) } ?? event.locationInWindow
            let point = panel.convertPoint(fromScreen: screen)
            self.state?.trackMouse(CGPoint(x: point.x, y: content.bounds.height - point.y))
            return event
        }) { monitors.append(m) }
        // 鍵盤：上下移、Return 選、→ 打開子選單、← 回上一層、Esc 關
        if let m = NSEvent.addLocalMonitorForEvents(matching: .keyDown, handler: { [weak self] event in
            guard let self, let state = self.state else { return event }
            return state.handleKey(event) ? nil : event
        }) { monitors.append(m) }
    }
}

/// 選單的狀態：滑鼠或鍵盤移到哪一項、哪個子選單開著
@Observable
@MainActor
final class FloatingMenuState {
    let entries: [MenuEntry]
    let dismiss: () -> Void
    /// 第一層亮著的那一項、開著的子選單（第一層的位置）、子選單裡亮著的那一項
    var highlighted: Int?
    private(set) var openSubmenu: Int?
    var subHighlighted: Int?

    /// 排版（FloatingMenuController 照螢幕算好）：第一層、子選單在面板裡的位置（陰影的邊以內，左上原點）和大小，
    /// 比 heightLimit（螢幕可以用的高度）高的那一塊捲動。nil 是照內容的大小（量大小的時候）
    var mainOrigin: CGPoint = .zero
    var subOrigin: CGPoint = .zero
    var mainSize: CGSize?
    var subSize: CGSize?
    var heightLimit: CGFloat = .infinity
    /// 換子選單時請 controller 排位置
    @ObservationIgnored var placeSubmenu: ((Int?) -> Void)?

    init(entries: [MenuEntry], dismiss: @escaping () -> Void) {
        self.entries = entries
        self.dismiss = dismiss
    }

    var submenuEntries: [MenuEntry] {
        guard let i = openSubmenu, case .submenu(let items) = entries[i].kind else { return [] }
        return items
    }

    func setOpenSubmenu(_ index: Int?) {
        guard openSubmenu != index else { return }
        openSubmenu = index
        placeSubmenu?(index)
    }

    /// 這一塊比螢幕高、在捲
    func scrolls(sub: Bool) -> Bool {
        FloatingMenuView.height(of: sub ? submenuEntries : entries) > heightLimit + 0.5
    }

    func activate(_ entry: MenuEntry) {
        guard entry.enabled, case .action(let action) = entry.kind else { return }
        dismiss()
        action()
    }

    /// 子選單開著時滑到別的列：游標正往子選單移（斜著經過別的列）才等一下再換，這段時間滑進子選單就不換；
    /// 一經過就換掉的話子選單點不到（2026-11-17 自己驗收時發現）。其他時候馬上換（同系統選單）：原本一律等 0.45 秒，
    /// 「+N」裡一個人換到下一個人都要等（GitHub #66）
    @ObservationIgnored private var pendingSwitch: Task<Void, Never>?
    /// 子選單在面板裡的框、最後一次滑鼠移動的位置（都是左上原點）：換子選單之前看游標是不是已經在子選單裡
    @ObservationIgnored var submenuFrame: CGRect = .zero
    @ObservationIgnored var lastPoint: CGPoint?
    /// 最近幾次滑鼠移動的位置（舊的在前）：看方向用幾次之前的位置當起點，一次移動的位移太小、方向不準
    /// （斜著移的時候也常有一下只往下動），只看一下的話斜著移向子選單會被當成換人、子選單被換掉
    @ObservationIgnored private var recentPoints: [CGPoint] = []

    func hover(_ index: Int, from previous: CGPoint? = nil) {
        highlighted = index
        pendingSwitch?.cancel()
        let apply = { [weak self] in
            guard let self else { return }
            if case .submenu = self.entries[index].kind, self.entries[index].enabled {
                if self.openSubmenu != index { self.subHighlighted = nil; self.subRowFrames = [:]; self.setOpenSubmenu(index) }
            } else {
                self.subRowFrames = [:]
                self.setOpenSubmenu(nil)
            }
        }
        guard openSubmenu != nil, openSubmenu != index, let point = lastPoint,
              Self.heading(from: previous, to: point, toward: submenuFrame) else { apply(); return }
        pendingSwitch = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .milliseconds(300))
            guard let self, !Task.isCancelled else { return }
            if let point = self.lastPoint, self.submenuFrame.insetBy(dx: -4, dy: -4).contains(point) {
                self.highlighted = self.openSubmenu
                return
            }
            apply()
        }
    }

    /// 每一列在面板裡的框（左上原點）：第一層、子選單分開放
    @ObservationIgnored var rowFrames: [Int: CGRect] = [:]
    @ObservationIgnored var subRowFrames: [Int: CGRect] = [:]

    /// 游標移動：照現在的位置亮那一列（第一層換列會開、換子選單；離開選單時只留子選單那一列亮著）

    func trackMouse(_ point: CGPoint) {
        let previous = recentPoints.first
        recentPoints.append(point)
        if recentPoints.count > 4 { recentPoints.removeFirst() }
        lastPoint = point
        if openSubmenu != nil, let j = subRowFrames.first(where: { $0.value.contains(point) })?.key {
            if subHighlighted != j { hoverSubmenu(j) }
        } else if let i = rowFrames.first(where: { $0.value.contains(point) })?.key {
            if highlighted != i || (openSubmenu == nil && isSubmenu(i)) { hover(i, from: previous) }
        } else if openSubmenu == nil || !submenuFrame.contains(point) {
            if highlighted != openSubmenu { highlighted = openSubmenu }
            if subHighlighted != nil { subHighlighted = nil }
        }
    }

    private func isSubmenu(_ i: Int) -> Bool { if case .submenu = entries[i].kind { true } else { false } }

    /// 游標是不是正往子選單移：往子選單那一邊移動，而且落在「起點（幾次移動之前的位置）、子選單靠近這邊的上下兩角」圍成的三角形裡（上下多留 4 點）
    nonisolated static func heading(from previous: CGPoint?, to point: CGPoint, toward submenu: CGRect) -> Bool {
        guard let previous, submenu.width > 0, submenu.height > 0 else { return false }
        let right = submenu.midX > previous.x
        guard right ? point.x > previous.x : point.x < previous.x else { return false }
        let edge = right ? submenu.minX : submenu.maxX
        let a = CGPoint(x: edge, y: submenu.minY - 4), b = CGPoint(x: edge, y: submenu.maxY + 4)
        func cross(_ p: CGPoint, _ q: CGPoint) -> CGFloat { (q.x - p.x) * (point.y - p.y) - (q.y - p.y) * (point.x - p.x) }
        let sides = [cross(previous, a), cross(a, b), cross(b, previous)]
        return !(sides.contains { $0 < 0 } && sides.contains { $0 > 0 })
    }

    /// 滑進子選單：取消還沒換的，亮回子選單那一列
    func hoverSubmenu(_ index: Int) {
        pendingSwitch?.cancel()
        subHighlighted = index
        highlighted = openSubmenu
    }

    /// 回傳有沒有處理
    func handleKey(_ event: NSEvent) -> Bool {
        let inSub = openSubmenu != nil && subHighlighted != nil
        func step(_ from: Int?, _ delta: Int, in list: [MenuEntry]? = nil) -> Int? {
            let list = list ?? (inSub ? submenuEntries : entries)
            let usable = list.indices.filter { !list[$0].isDivider && !list[$0].isHeader && list[$0].enabled }
            guard !usable.isEmpty else { return nil }
            guard let from, let i = usable.firstIndex(of: from) else { return delta > 0 ? usable.first : usable.last }
            return usable[(i + delta + usable.count) % usable.count]
        }
        switch event.keyCode {
        case 53:   // Esc
            if inSub { subHighlighted = nil; setOpenSubmenu(nil) } else { dismiss() }
        case 125, 126:   // ↓ ↑
            let delta = event.keyCode == 125 ? 1 : -1
            if inSub { subHighlighted = step(subHighlighted, delta) } else { highlighted = step(highlighted, delta); setOpenSubmenu(nil) }
        case 124:   // →
            if !inSub, let i = highlighted, case .submenu(let items) = entries[i].kind, entries[i].enabled {
                setOpenSubmenu(i)
                subHighlighted = step(nil, 1, in: items)
            }
        case 123:   // ←
            if inSub { subHighlighted = nil; setOpenSubmenu(nil) }
        case 36, 76:   // Return、Enter
            if inSub, let j = subHighlighted { activate(submenuEntries[j]) }
            else if let i = highlighted {
                if case .submenu(let items) = entries[i].kind { setOpenSubmenu(i); subHighlighted = step(nil, 1, in: items) } else { activate(entries[i]) }
            }
        case 51 where event.modifierFlags.contains(.command):
            // 漏到選單列會丟掉選著的那一場，不是右鍵的這一場：選單裡有這一項就做這一項
            if let entry = entries.first(where: { $0.shortcut == "⌘⌫" && $0.enabled }) { activate(entry) }
        default:
            // 選單開著時其他的鍵不能漏到後面的視窗（Delete 會把選到的會議丟進垃圾桶）；⌘ 開頭的照舊（⌘Q、⌘W）
            return !event.modifierFlags.contains(.command)
        }
        return true
    }
}

/// 選單的樣子：圓角 14 的面板（深色模式深灰、淺色白），每一項高 30：細線圖示、字、右邊灰色的快捷鍵或「›」
struct FloatingMenuView: View {
    let state: FloatingMenuState

    var body: some View {
        // 兩塊的位置由 FloatingMenuController 照螢幕算（子選單可能在左邊、比第一層高）。
        // 用 padding 不用 offset：面板的大小要算到挪過的部分，不然被切掉
        ZStack(alignment: .topLeading) {
            panel(state.entries, sub: false, size: state.mainSize)
                .padding(.leading, state.mainOrigin.x).padding(.top, state.mainOrigin.y)
            if state.openSubmenu != nil {
                panel(state.submenuEntries, sub: true, size: state.subSize)
                    .onGeometryChange(for: CGRect.self) { $0.frame(in: .global) } action: { state.submenuFrame = $0 }
                    .padding(.leading, state.subOrigin.x).padding(.top, state.subOrigin.y)
            }
        }
        .padding(FloatingMenuView.shadowInset)   // 陰影的空間
        .fixedSize()
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
    }

    static let rowHeight: CGFloat = 30
    /// 有第二行小灰字的項目
    static let detailRowHeight: CGFloat = 44
    static let shadowInset: CGFloat = 12
    static let dividerHeight: CGFloat = 9
    /// 面板的內距、子選單和第一層的間隔
    static let padding: CGFloat = 5
    static let submenuSpacing: CGFloat = 4

    /// 這些項目畫出來的高度（段落標題跟列一樣高）；padded 加上面板上下的內距
    static func height(of entries: [MenuEntry], padded: Bool = true) -> CGFloat {
        entries.reduce(0) { $0 + height(of: $1) } + (padded ? 2 * padding : 0)
    }

    static func height(of entry: MenuEntry) -> CGFloat {
        entry.isDivider ? dividerHeight : entry.detail == nil ? rowHeight : detailRowHeight
    }

    /// 一塊選單；比螢幕高（大小是量好再限高的）時捲動，鍵盤移到的那一項捲進來
    @ViewBuilder
    private func panel(_ entries: [MenuEntry], sub: Bool, size: CGSize?) -> some View {
        if let size, state.scrolls(sub: sub) {
            ScrollViewReader { proxy in
                ScrollView(.vertical) { rows(entries, sub: sub) }
                    .onChange(of: sub ? state.subHighlighted : state.highlighted) { _, index in
                        if let index, entries.indices.contains(index) { proxy.scrollTo(entries[index].id) }
                    }
            }
            .frame(width: size.width, height: size.height)
            .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
            .floatingPanelChrome()
        } else {
            rows(entries, sub: sub)
                .fixedSize()
                .floatingPanelChrome()
        }
    }

    private func rows(_ entries: [MenuEntry], sub: Bool) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            ForEach(Array(entries.enumerated()), id: \.element.id) { index, entry in
                if entry.isDivider {
                    Rectangle().fill(Color.primary.opacity(0.1)).frame(height: 1)
                        .padding(.horizontal, 8).padding(.vertical, 4)
                } else if entry.isHeader {
                    // 段落的小灰字：跟列一樣高（子選單的位置照列數算），字對齊項目的文字
                    Text(entry.title)
                        .font(.system(size: 12))
                        .foregroundStyle(.secondary)
                        .padding(.leading, 9 + 18 + 10)
                        .padding(.top, 4)
                        .frame(height: FloatingMenuView.rowHeight, alignment: .leading)
                        .accessibilityAddTraits(.isHeader)
                } else {
                    row(entry, highlighted: sub ? state.subHighlighted == index : (state.highlighted == index || state.openSubmenu == index))
                        .onGeometryChange(for: CGRect.self) { $0.frame(in: .global) } action: { frame in
                            if sub { state.subRowFrames[index] = frame } else { state.rowFrames[index] = frame }
                        }
                        .onTapGesture {
                            if case .submenu = entry.kind { if !sub { state.hover(index) } } else { state.activate(entry) }
                        }
                }
            }
        }
        .padding(FloatingMenuView.padding)
        .frame(minWidth: 200, alignment: .leading)
    }

    private func row(_ entry: MenuEntry, highlighted: Bool) -> some View {
        let color: Color = entry.destructive ? .red : .primary
        return HStack(spacing: 10) {
            // 子資料夾一層一格（R153.6）
            if entry.indent > 0 { Color.clear.frame(width: CGFloat(entry.indent) * 16 - 10, height: 1) }
            Group {
                if let icon = entry.icon { Image(systemName: icon) } else { Color.clear }
            }
            .font(.system(size: 14, weight: .light))
            .frame(width: 18)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 5) {
                    Text(entry.title).font(.system(size: 14)).lineLimit(1)
                    if let badge = entry.badge {
                        Text(badge)
                            .font(.system(size: 10))
                            .fixedSize()
                            .padding(.horizontal, 4)
                            .padding(.vertical, 1)
                            .background(Color.secondary.opacity(0.15), in: Capsule())
                            .foregroundStyle(Color(nsColor: .secondaryLabelColor))
                    }
                }
                if let detail = entry.detail {
                    Text(detail).font(.system(size: 11)).foregroundStyle(Color(nsColor: .secondaryLabelColor)).lineLimit(1)
                }
            }
            Spacer(minLength: 16)
            // 快捷鍵、「›」一律灰色（刪除那一項也是；.secondary 會跟著紅色變淡紅）
            if let shortcut = entry.shortcut {
                Text(shortcut).font(.system(size: 13)).foregroundStyle(Color(nsColor: .secondaryLabelColor))
            } else if case .submenu = entry.kind {
                Image(systemName: "chevron.right").font(.system(size: 11, weight: .medium)).foregroundStyle(Color(nsColor: .secondaryLabelColor))
            }
        }
        .foregroundStyle(color)
        .padding(.horizontal, 9)
        .frame(height: FloatingMenuView.height(of: entry))
        .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Color.primary.opacity(highlighted && entry.enabled ? 0.09 : 0)))
        .contentShape(Rectangle())
        .opacity(entry.enabled ? 1 : 0.35)
        .help(entry.help ?? "")
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.isButton)
        .modifier(MenuEntryAccessibilityName(name: entry.accessibilityName))
    }
}

// MARK: - 「⋯」和右鍵

/// 抓一個 NSView 當選單的位置（匯出的「分享…」也用它放分享選單）
final class MenuAnchorBox {
    weak var view: NSView?
}

struct MenuAnchor: NSViewRepresentable {
    let box: MenuAnchorBox
    func makeNSView(context: Context) -> NSView {
        let view = NSView()
        box.view = view
        return view
    }
    func updateNSView(_ view: NSView, context: Context) { box.view = view }
}

/// 下拉按鈕（取代內容區的 Menu、Picker，R105.5、design §79.5）：內容、小的 chevron，按了在下面打開自己畫的選單。
/// 一般是滑過才有淡底；bordered 一直有淡底（取代原本有底的下拉選擇器，例如「所有說話者」）。不用強調色
struct FloatingMenuDropdown<Content: View>: View {
    /// 輔助使用唸的名字；DEBUG 的 `dropdown <名字>` 也用它找
    let name: String
    var bordered = false
    var chevron = true
    var help: String?
    let entries: () -> [MenuEntry]
    @ViewBuilder let content: () -> Content
    @State private var box = MenuAnchorBox()
    @State private var hovering = false

    var body: some View {
        Button { open() } label: {
            HStack(spacing: 4) {
                content()
                if chevron {
                    Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold)).foregroundStyle(.secondary)
                }
            }
            .padding(.horizontal, bordered ? 10 : 6)
            .padding(.vertical, bordered ? 5 : 3)
            .background(Color.primary.opacity(bordered ? (hovering ? 0.1 : 0.06) : (hovering ? 0.06 : 0)), in: RoundedRectangle(cornerRadius: 6))
            .contentShape(Rectangle())
            .background(MenuAnchor(box: box))
        }
        .buttonStyle(.borderless)
        .fixedSize()
        .onHover { hovering = $0 }
        .help(help ?? "")
        .accessibilityLabel(Text(name))
        #if DEBUG
        .onAppear { FloatingMenuDropdownRegistry.shared.add(name, box: box, entries: entries) }
        #endif
    }

    private func open() {
        if let view = box.view { FloatingMenuController.shared.show(entries(), below: view) }
    }
}

extension FloatingMenuDropdown where Content == Label<Text, Image> {
    /// 字加圖示的下拉按鈕
    init(_ title: String, systemImage: String, bordered: Bool = false, help: String? = nil, entries: @escaping () -> [MenuEntry]) {
        self.init(name: title, bordered: bordered, help: help, entries: entries) { Label(title, systemImage: systemImage) }
    }
}

extension FloatingMenuDropdown where Content == Text {
    /// 只有字的下拉按鈕（字寫目前的值，例如「所有說話者」）
    init(_ title: String, name: String? = nil, bordered: Bool = false, help: String? = nil, entries: @escaping () -> [MenuEntry]) {
        self.init(name: name ?? title, bordered: bordered, help: help, entries: entries) { Text(title) }
    }
}

#if DEBUG
/// DEBUG：`dropdown <名字>` 打開畫面上的下拉按鈕（背景的測試版點不到按鈕，design §79.5）
@MainActor
final class FloatingMenuDropdownRegistry {
    static let shared = FloatingMenuDropdownRegistry()
    private var items: [String: (box: MenuAnchorBox, entries: () -> [MenuEntry])] = [:]

    func add(_ name: String, box: MenuAnchorBox, entries: @escaping () -> [MenuEntry]) { items[name] = (box, entries) }

    var names: [String] { items.filter { $0.value.box.view?.window != nil }.keys.sorted() }

    /// 名字完全相同的優先，不然是包含這個字的第一個（還在視窗裡的）
    func open(_ name: String) -> Bool {
        let alive = items.filter { $0.value.box.view?.window != nil }
        guard let item = alive[name] ?? alive.first(where: { $0.key.contains(name) })?.value, let view = item.box.view else { return false }
        FloatingMenuController.shared.show(item.entries(), below: view)
        return true
    }
}
#endif

/// 有字的按鈕打開自己畫的選單，掛在按鈕下面（紀錄分頁的「版本紀錄」，design §89）；樣子同旁邊的「復原上一版」「編輯」
struct FloatingMenuLabelButton: View {
    let title: String
    let systemImage: String
    var help: String?
    /// 只放圖示（編輯列，design §102.4）；title 給輔助使用
    var iconOnly = false
    let entries: () -> [MenuEntry]
    @State private var box = MenuAnchorBox()
    @State private var hovering = false

    var body: some View {
        Button {
            if let view = box.view { FloatingMenuController.shared.show(entries(), below: view) }
        } label: {
            if iconOnly {
                Image(systemName: systemImage)
                    .font(.system(size: 15, weight: .light))
                    .frame(width: 26, height: 26)
                    .background(hovering ? Color.primary.opacity(0.06) : .clear, in: RoundedRectangle(cornerRadius: 6))
                    .contentShape(Rectangle())
                    .background(MenuAnchor(box: box))
            } else {
                Label(title, systemImage: systemImage).background(MenuAnchor(box: box))
            }
        }
        .buttonStyle(.borderless)
        .foregroundStyle(.secondary)   // 不用強調色（R128.6）
        .onHover { hovering = $0 }
        .help(help ?? "")
        .accessibilityLabel(Text(title))
    }
}

/// 列右邊的「⋯」：打開自己畫的選單，掛在按鈕下面
struct FloatingMenuButton: View {
    let entries: () -> [MenuEntry]
    @State private var box = MenuAnchorBox()

    var body: some View {
        Button {
            if let view = box.view { FloatingMenuController.shared.show(entries(), below: view) }
        } label: {
            Image(systemName: "ellipsis")
                .frame(width: 22, height: 20)
                .contentShape(Rectangle())
                .background(NotInSnapshot { MenuAnchor(box: box) })
        }
        .buttonStyle(.borderless)
        .tint(.secondary)
        .help("更多動作")
        .accessibilityLabel(Text("更多動作"))
    }
}

/// 右鍵（或 Control-點一下）：在游標的地方打開自己畫的選單。列上蓋一個不接任何事件的透明 view 只是記下位置，
/// app 層級的事件監看收到右鍵時找游標下面最小的那一個（展開的會議在資料夾列裡面這種情況取裡面的）
private struct RightClickCatcher: NSViewRepresentable {
    let entries: () -> [MenuEntry]
    /// 左鍵按下，回傳 true 是用掉了（逐字稿一次選好幾句，design §151）；沒給就照平常
    var click: ((RowClick) -> Bool)?

    func makeNSView(context: Context) -> CatcherView { CatcherView() }
    func updateNSView(_ view: CatcherView, context: Context) { (view.entries, view.click) = (entries, click) }

    final class CatcherView: NSView {
        var entries: (() -> [MenuEntry])?
        var click: ((RowClick) -> Bool)?

        override func hitTest(_ point: NSPoint) -> NSView? { nil }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if window != nil { RightClickRegistry.shared.add(self) }
        }
    }
}

/// 左鍵點在一列上：按著的修飾鍵、離這一列左邊、右邊多遠
struct RowClick {
    let flags: NSEvent.ModifierFlags
    let fromLeft: CGFloat
    let fromRight: CGFloat
    let window: NSWindow
}

@MainActor
private final class RightClickRegistry {
    static let shared = RightClickRegistry()
    private let views = NSHashTable<RightClickCatcher.CatcherView>.weakObjects()
    private var monitor: Any?

    func add(_ view: RightClickCatcher.CatcherView) {
        views.add(view)
        guard monitor == nil else { return }
        monitor = NSEvent.addLocalMonitorForEvents(matching: [.rightMouseDown, .leftMouseDown]) { [weak self] event in
            // 彈窗開著時後面的視窗不收點擊
            guard let self, let window = event.window, window.attachedSheet == nil, !ClickShield.covers(event) else { return event }
            guard event.type == .rightMouseDown || event.modifierFlags.contains(.control) else { return self.click(event, window) ? nil : event }
            guard let view = self.view(at: event, window), let entries = view.entries else { return event }
            FloatingMenuController.shared.show(from: event, in: window, entries)
            return nil
        }
    }

    /// 游標下面最小的那一個
    private func view(at event: NSEvent, _ window: NSWindow, where matches: (RightClickCatcher.CatcherView) -> Bool = { _ in true }) -> RightClickCatcher.CatcherView? {
        views.allObjects.filter { view in
            matches(view) && view.window === window && !view.isHiddenOrHasHiddenAncestor && view.showsPoint(view.convert(event.locationInWindow, from: nil))
        }.min { $0.bounds.width * $0.bounds.height < $1.bounds.width * $1.bounds.height }
    }

    /// 左鍵：選單開著時這一下是關選單的，拾音在別的 app 後面時是把視窗叫過來的
    private func click(_ event: NSEvent, _ window: NSWindow) -> Bool {
        guard NSApp.takesClicks, !FloatingMenuController.shared.isOpen, let view = view(at: event, window, where: { $0.click != nil }), let click = view.click else { return false }
        let x = view.convert(event.locationInWindow, from: nil).x
        guard click(RowClick(flags: event.modifierFlags.intersection([.command, .shift, .option, .control]),
                             fromLeft: x, fromRight: view.bounds.width - x, window: window)) else { return false }
        window.comeForward()
        return true
    }
}

/// 浮在清單上面的東西（逐字稿選取中下面那一條，design §151）：點在上面不是給底下那一列的。
/// 上面兩種點擊是從 app 的事件監看拿的、只看位置，不知道誰蓋著誰
struct ClickShield: NSViewRepresentable {
    private static let views = NSHashTable<NSView>.weakObjects()

    static func covers(_ event: NSEvent) -> Bool {
        views.allObjects.contains { view in
            view.window != nil && view.window === event.window && !view.isHiddenOrHasHiddenAncestor && view.showsPoint(view.convert(event.locationInWindow, from: nil))
        }
    }

    func makeNSView(context: Context) -> NSView {
        let view = ShieldView()
        Self.views.add(view)
        return view
    }
    func updateNSView(_ view: NSView, context: Context) {}

    private final class ShieldView: NSView {
        override func hitTest(_ point: NSPoint) -> NSView? { nil }
    }
}

extension NSView {
    /// 這一點在元件裡、而且看得到。捲出去、被標題列蓋住的那一列還在畫面樹裡，只比 bounds 會打到看不見的；
    /// 只比 visibleRect 也不行：不裁切的元件（macOS 14 起預設）visibleRect 比自己還大，整個視窗都會打到它
    func showsPoint(_ point: NSPoint) -> Bool { bounds.contains(point) && visibleRect.contains(point) }
}

extension View {
    /// 右鍵打開自己畫的選單（取代系統的 contextMenu）
    func floatingContextMenu(onClick: ((RowClick) -> Bool)? = nil, _ entries: @escaping () -> [MenuEntry]) -> some View {
        overlay(NotInSnapshot { RightClickCatcher(entries: entries, click: onClick) })
    }

    /// 列右邊的「⋯」（滑過或選到時顯示）＋右鍵，同一份選單。onClick：左鍵按下（逐字稿一次選好幾句，design §151）
    func floatingRowMenu(selected: Bool = false, onClick: ((RowClick) -> Bool)? = nil, _ entries: @escaping () -> [MenuEntry]) -> some View {
        modifier(FloatingRowMenuModifier(selected: selected, onClick: onClick, entries: entries))
    }
}

private struct FloatingRowMenuModifier: ViewModifier {
    /// 右邊留給「⋯」的寬度
    static let trailing: CGFloat = 22
    var selected: Bool
    var onClick: ((RowClick) -> Bool)?
    let entries: () -> [MenuEntry]
    @State private var hovering = false

    func body(content: Content) -> some View {
        content
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.trailing, Self.trailing)
            // 點「⋯」照樣打開選單
            .floatingContextMenu(onClick: onClick.map { click in { $0.fromRight > Self.trailing ? click($0) : false } }, entries)
            // 「⋯」滑過或選到時才建：每一列都放一顆（含定位用的 NSView）時，長會議的紀錄一次幾百顆，
            // 換會議時多花約 0.08 秒（2026-11-17 用使用者資料的複本量到；使用者覺得「卡卡的」）
            .overlay(alignment: .trailing) {
                if hovering || selected { FloatingMenuButton(entries: entries) }
            }
            .onSettledHover { hovering = $0 }
            // VoiceOver 的「顯示選單」（VO-Shift-M）：同右鍵，在游標的位置打開
            .accessibilityAction(.showMenu) {
                guard let window = NSApp.keyWindow else { return }
                FloatingMenuController.shared.show(entries(), at: NSEvent.mouseLocation, from: window)
            }
    }
}

extension View {
    /// 浮出的面板的外框（自己畫的選單、議題帶的卡片，design §79、§87）：圓角 14、深色 white 0.17／淺色白色、細框、陰影
    func floatingPanelChrome() -> some View {
        background {
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .fill(Color(nsColor: NSColor(name: nil) { appearance in
                    appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua ? NSColor(white: 0.17, alpha: 1) : NSColor(white: 1, alpha: 1)
                }))
                .shadow(color: .black.opacity(0.28), radius: 10, y: 4)
        }
        .overlay(RoundedRectangle(cornerRadius: 14, style: .continuous).strokeBorder(Color.primary.opacity(0.1)))
    }
}

/// 有另外的輔助使用名字（子資料夾的完整路徑）時換掉標題
struct MenuEntryAccessibilityName: ViewModifier {
    let name: String?

    func body(content: Content) -> some View {
        if let name { content.accessibilityLabel(Text(name)) } else { content }
    }
}
