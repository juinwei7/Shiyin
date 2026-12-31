import AppKit
import SwiftUI

/// 字幕視窗（R132.7、design §106.5、D223）：錄音中浮在最上層的小視窗，放最新幾句即時逐字稿或翻譯。
/// 全螢幕的 app 上、每個桌面都看得到；分享畫面、截圖拍不到；不搶焦點；可以拖、拉大小，位置記住；可以往上捲看最近 5 分鐘
@MainActor
final class SubtitlePanel {
    static let shared = SubtitlePanel()
    static let autosaveName = "SubtitlePanel"

    private var panel: SubtitleWindow?

    var isVisible: Bool { panel?.isVisible == true }
    var frame: NSRect? { panel?.frame }

    func show(_ model: AppModel) {
        let panel = ensurePanel(model)
        if !panel.isVisible { panel.orderFrontRegardless() }
    }

    func hide() { panel?.orderOut(nil) }

    /// 拖曳背景移動視窗（按鈕照常按得到，所以不用 isMovableByWindowBackground）
    func move(by delta: CGSize, from origin: NSPoint) {
        panel?.setFrameOrigin(NSPoint(x: origin.x + delta.width, y: origin.y + delta.height))
    }

    /// 拖曳用的游標位置（螢幕座標）
    static var mouseLocation: NSPoint {
        #if DEBUG
        if let debugMouse { return debugMouse }
        #endif
        return NSEvent.mouseLocation
    }

    #if DEBUG
    private static var debugMouse: NSPoint?

    /// 驗證：在字幕視窗的 (x, y)（左上角算起）按下，分 12 步拖 (dx, dy)（往右、往下是正的）再放開。事件都排進佇列，同真的拖曳，
    /// 只有游標的位置用給的，不動真的滑鼠
    func drag(from point: NSPoint, by delta: CGSize) async {
        guard let panel else { return }
        let start = panel.convertPoint(toScreen: NSPoint(x: point.x, y: panel.frame.height - point.y))
        func post(_ type: NSEvent.EventType, _ mouse: NSPoint) async {
            Self.debugMouse = mouse
            if let event = NSEvent.mouseEvent(with: type, location: panel.convertPoint(fromScreen: mouse), modifierFlags: [],
                                              timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: panel.windowNumber,
                                              context: nil, eventNumber: 0, clickCount: 1, pressure: type == .leftMouseUp ? 0 : 1) {
                NSApp.postEvent(event, atStart: false)
            }
            try? await Task.sleep(for: .milliseconds(30))
        }
        await post(.leftMouseDown, start)
        for step in 1...12 {
            let part = CGFloat(step) / 12
            await post(.leftMouseDragged, NSPoint(x: start.x + delta.width * part, y: start.y - delta.height * part))
        }
        await post(.leftMouseUp, NSPoint(x: start.x + delta.width, y: start.y - delta.height))
        try? await Task.sleep(for: .milliseconds(100))
        Self.debugMouse = nil
    }

    /// 驗證：直接給捲動區一個滾輪事件
    func wheel(_ points: Int32) {
        func scrollView(_ view: NSView) -> NSScrollView? {
            (view as? NSScrollView) ?? view.subviews.lazy.compactMap(scrollView).first
        }
        guard let scroll = panel?.contentView.flatMap(scrollView),
              let event = CGEvent(scrollWheelEvent2Source: nil, units: .pixel, wheelCount: 1, wheel1: points, wheel2: 0, wheel3: 0) else { return }
        NSEvent(cgEvent: event).map(scroll.scrollWheel)
    }
    #endif

    private func ensurePanel(_ model: AppModel) -> SubtitleWindow {
        if let panel { return panel }
        let panel = SubtitleWindow(contentRect: NSRect(x: 0, y: 0, width: 720, height: 120),
                                   styleMask: [.borderless, .nonactivatingPanel, .resizable], backing: .buffered, defer: false)
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = true
        panel.hidesOnDeactivate = false
        panel.minSize = NSSize(width: 360, height: 72)
        // 一律拍不到（同錄音島，R132.7）
        panel.sharingType = .none
        #if DEBUG
        // 驗證：-debugIslandCapture YES 才拍得到；-debugIslandBehind YES 放在桌面層（design §57.3、§106.8）
        if UserDefaults.standard.bool(forKey: "debugIslandCapture") { panel.sharingType = .readOnly }
        if UserDefaults.standard.bool(forKey: "debugIslandBehind") { panel.level = NSWindow.Level(Int(CGWindowLevelForKey(.desktopWindow)) + 1) }
        #endif
        let hosting = IslandHostingView(rootView: SubtitleView().environment(model))
        hosting.safeAreaRegions = []
        // 視窗的大小由使用者拉，不跟著字的多少變（不然句子一長視窗就被撐高）
        hosting.sizingOptions = []
        panel.contentView = hosting
        // 位置、大小記住；第一次（或記住的位置不在任何螢幕上）放在目前螢幕的下方置中
        let restored = panel.setFrameUsingName(Self.autosaveName)
        if !restored || !NSScreen.screens.contains(where: { $0.visibleFrame.intersects(panel.frame) }),
           let screen = NSScreen.main ?? NSScreen.screens.first {
            let visible = screen.visibleFrame
            panel.setFrame(NSRect(x: (visible.midX - 360).rounded(), y: visible.minY + 80, width: 720, height: 120), display: false)
        }
        panel.setFrameAutosaveName(Self.autosaveName)
        self.panel = panel
        return panel
    }
}

final class SubtitleWindow: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

/// 字幕上的一句：主要的那一行、次要的那一行（照顯示方式，design §106.5）
struct SubtitleLine: Identifiable, Equatable {
    var id: String
    var primary: String
    var secondary: String?
    var volatile = false

    /// 往上捲看得到多久以前的（GitHub PR #79，luketou），更早的在錄音畫面看
    static let historySeconds = 300.0

    /// 留在字幕視窗裡的：從最新一句往回 5 分鐘。since：正在往回看，從這一句開始的都留著，上面的字才不會一直不見、畫面往上跳
    static func recent(_ lines: [Recorder.LiveLine], since: UUID? = nil) -> ArraySlice<Recorder.LiveLine> {
        if let since, let index = lines.lastIndex(where: { $0.id == since }) { return lines[index...] }
        guard let last = lines.last else { return [] }
        let first = lines.lastIndex { $0.end < last.end - historySeconds }
        return lines[(first.map { $0 + 1 } ?? 0)...]
    }

    /// 定稿的句子（翻譯關著或這場不翻時是即時逐字稿原文）
    @MainActor
    static func settled(_ lines: some Sequence<Recorder.LiveLine>, _ model: AppModel) -> [SubtitleLine] {
        lines.filter { !$0.text.isEmpty }.map {
            line($0.id.uuidString, $0.text, model.liveTranslator.translations[$0.id], volatile: false, model)
        }
    }

    /// 辨識中的那一句
    @MainActor
    static func volatile(_ model: AppModel) -> SubtitleLine? {
        let text = model.recorder.volatileText
        return text.isEmpty ? nil : line("volatile", text, model.liveTranslator.volatile?.text, volatile: true, model)
    }

    @MainActor
    private static func line(_ id: String, _ original: String, _ translation: String?, volatile: Bool, _ model: AppModel) -> SubtitleLine {
        guard AppSettings.liveTranslation, model.liveTranslator.status == .ready else {
            return SubtitleLine(id: id, primary: original, volatile: volatile)
        }
        switch AppSettings.translationDisplay {
        case .translationFirst:
            return SubtitleLine(id: id, primary: translation ?? original, secondary: translation == nil ? nil : original, volatile: volatile)
        case .originalFirst:
            return SubtitleLine(id: id, primary: original, secondary: translation, volatile: volatile)
        case .translationOnly:
            return SubtitleLine(id: id, primary: translation ?? original, volatile: volatile || translation == nil)
        }
    }

    /// 平常看得到的：定稿的最後兩句加辨識中的那一句
    @MainActor
    static func lines(_ model: AppModel) -> [SubtitleLine] {
        settled(model.recorder.liveLines.suffix(2), model) + [volatile(model)].compactMap { $0 }
    }
}

/// 字幕視窗的內容：黑色半透明的底、白字，最新的在最下面。往上捲就停在那裡，
/// 辨識中的字留在最下面一行照樣更新；按「回到最新」或捲到底再跟著最新
struct SubtitleView: View {
    @Environment(AppModel.self) private var model
    // 開關、顯示方式換了要重畫
    @AppStorage(AppSettings.liveTranslationKey) private var on = false
    @AppStorage(AppSettings.translationDisplayKey) private var display: TranslationDisplay = .translationFirst
    @AppStorage(AppSettings.subtitleFontSizeKey) private var fontSize = 22.0
    @State private var hovering = false
    /// 要不要跟著最新：同錄音畫面，在排版途中算、只有變了才改狀態（design §25.4）
    /// 視窗很矮：只留底部的留白那麼多，再多就是往回看，不然最新的字會被切掉、又沒有「回到最新」
    @State private var follow = LiveFollow(slack: 12)
    /// 往回看：停在使用者捲到的地方
    @State private var reading = false
    /// 往回看時最上面的那一句（還沒有定稿的句子時是 nil）
    @State private var since: UUID?
    /// 拖曳開始時的游標（螢幕座標）和視窗位置：視窗跟著動，所以不能用手勢自己的位移
    @State private var dragStart: (mouse: NSPoint, origin: NSPoint)?

    var body: some View {
        let _ = (on, display)
        let recent = SubtitleLine.recent(model.recorder.liveLines, since: since)
        ZStack(alignment: .topTrailing) {
            ScrollViewReader { proxy in
                ScrollView {
                    VStack(alignment: .leading, spacing: 8) {
                        ForEach(SubtitleLine.settled(recent, model)) { row($0) }
                        // 辨識中的一直在變，只重算這一行（design §21.12）
                        Isolated {
                            if let line = SubtitleLine.volatile(model) {
                                row(line)
                                    .onChange(of: [line.primary.count, line.secondary?.count ?? 0]) { _, _ in stickToLatest(proxy) }
                            } else if model.recorder.liveLines.isEmpty {
                                Text("等有人說話…").font(.system(size: size * 0.7)).foregroundStyle(.white.opacity(0.5))
                            }
                        }
                    }
                    .padding(.vertical, 14)
                    .padding(.horizontal, 18)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .id("content")
                }
                .scrollIndicators(.hidden)
                // 字比視窗少時靠下；跟著最新時內容變高，底部不動；往回看時上面不動
                .defaultScrollAnchor(.bottom)
                .defaultScrollAnchor(reading ? .top : .bottom, for: .sizeChanges)
                .onScrollGeometryChange(for: Bool.self) { geometry in
                    follow.update(offset: geometry.contentOffset.y, content: geometry.contentSize.height, bottom: geometry.visibleRect.maxY)
                } action: { _, following in
                    DispatchQueue.main.async {
                        reading = !following
                        since = following ? nil : since ?? SubtitleLine.recent(model.recorder.liveLines).first?.id
                    }
                }
                // 新的一句、翻好一句：同錄音畫面，自己捲到底。只靠上面的 anchor 的話，差一點點沒貼在底部就不會再跟
                .onChange(of: [model.recorder.liveLines.count, model.liveTranslator.translations.count]) { _, _ in stickToLatest(proxy) }
                // 關掉再打開、下一場錄音：從最新的開始
                .onChange(of: model.subtitlesVisible) { _, _ in backToLatest(proxy) }
                .safeAreaInset(edge: .bottom, spacing: 0) {
                    if reading { latest(proxy) }
                }
            }
            if hovering { controls.padding(8) }
        }
        .background(Color.black.opacity(0.72), in: RoundedRectangle(cornerRadius: 14))
        .contentShape(RoundedRectangle(cornerRadius: 14))
        .onHover { hovering = $0 }
        .gesture(DragGesture(minimumDistance: 2).onChanged { _ in
            let mouse = SubtitlePanel.mouseLocation
            if dragStart == nil, let frame = SubtitlePanel.shared.frame { dragStart = (mouse, frame.origin) }
            guard let start = dragStart else { return }
            SubtitlePanel.shared.move(by: CGSize(width: mouse.x - start.mouse.x, height: mouse.y - start.mouse.y), from: start.origin)
        }.onEnded { _ in dragStart = nil })
        .clipShape(RoundedRectangle(cornerRadius: 14))
        .environment(\.colorScheme, .dark)
        .accessibilityElement(children: .combine)
        .accessibilityLabel("字幕")
    }

    private func stickToLatest(_ proxy: ScrollViewProxy) {
        if follow.following { proxy.scrollTo("content", anchor: .bottom) }
    }

    private func backToLatest(_ proxy: ScrollViewProxy) {
        follow.following = true
        reading = false
        since = nil
        proxy.scrollTo("content", anchor: .bottom)
    }

    /// 往回看時最下面的一行：最新的字（放不下時看得到最後面），右邊「回到最新」
    private func latest(_ proxy: ScrollViewProxy) -> some View {
        HStack(spacing: 10) {
            Isolated {
                Text(SubtitleLine.lines(model).last?.primary ?? "")
                    .font(.system(size: size * 0.8, weight: .medium))
                    .foregroundStyle(.white.opacity(0.7))
                    .lineLimit(1)
                    .truncationMode(.head)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            Button("回到最新", systemImage: "arrow.down") { backToLatest(proxy) }
                .controlSize(.small)
        }
        .padding(.vertical, 8)
        .padding(.horizontal, 18)
        .background(Color(white: 0.16))
    }

    private func row(_ line: SubtitleLine) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(line.primary)
                .font(.system(size: size, weight: .medium))
                .foregroundStyle(.white.opacity(line.volatile ? 0.7 : 1))
            if let secondary = line.secondary {
                Text(secondary)
                    .font(.system(size: size * 0.62))
                    .foregroundStyle(.white.opacity(0.6))
            }
        }
        .fixedSize(horizontal: false, vertical: true)
    }

    private var size: CGFloat { CGFloat(min(40, max(16, fontSize))) }

    /// 滑過時右上角：字小一點、字大一點、關掉
    private var controls: some View {
        HStack(spacing: 6) {
            roundButton("textformat.size.smaller", help: String(localized: "字小一點")) { fontSize = max(16, fontSize - 2) }
            roundButton("textformat.size.larger", help: String(localized: "字大一點")) { fontSize = min(40, fontSize + 2) }
            roundButton("xmark", help: String(localized: "關掉字幕視窗（\(GlobalHotKey.Key.subtitle.display)）")) { model.setSubtitles(false) }
        }
    }

    private func roundButton(_ symbol: String, help: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(.white.opacity(0.8))
                .frame(width: 24, height: 24)
                .background(Color.white.opacity(0.15), in: Circle())
                .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .help(help)
        .accessibilityLabel(help)
    }
}
