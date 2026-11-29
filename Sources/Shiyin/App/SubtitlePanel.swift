import AppKit
import SwiftUI

/// 字幕視窗（R132.7、design §106.5、D223）：錄音中浮在最上層的小視窗，放最新幾句即時逐字稿或翻譯。
/// 全螢幕的 app 上、每個桌面都看得到；分享畫面、截圖拍不到；不搶焦點；可以拖、拉大小，位置記住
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

    /// 定稿的最後兩句加辨識中的那一句；翻譯關著或這場不翻時是即時逐字稿原文
    @MainActor
    static func lines(_ model: AppModel) -> [SubtitleLine] {
        let recorder = model.recorder, translator = model.liveTranslator
        let translating = AppSettings.liveTranslation && translator.status == .ready
        let display = AppSettings.translationDisplay
        func line(_ id: String, _ original: String, _ translation: String?, volatile: Bool) -> SubtitleLine {
            guard translating else { return SubtitleLine(id: id, primary: original, volatile: volatile) }
            switch display {
            case .translationFirst:
                return SubtitleLine(id: id, primary: translation ?? original, secondary: translation == nil ? nil : original, volatile: volatile)
            case .originalFirst:
                return SubtitleLine(id: id, primary: original, secondary: translation, volatile: volatile)
            case .translationOnly:
                return SubtitleLine(id: id, primary: translation ?? original, volatile: volatile || translation == nil)
            }
        }
        var result = recorder.liveLines.suffix(2).filter { !$0.text.isEmpty }.map {
            line($0.id.uuidString, $0.text, translator.translations[$0.id], volatile: false)
        }
        if !recorder.volatileText.isEmpty {
            result.append(line("volatile", recorder.volatileText, translator.volatile?.text, volatile: true))
        }
        return result
    }
}

/// 字幕視窗的內容：黑色半透明的底、白字，最新的在最下面，放不下的從上面截掉
struct SubtitleView: View {
    @Environment(AppModel.self) private var model
    // 開關、顯示方式換了要重畫
    @AppStorage(AppSettings.liveTranslationKey) private var on = false
    @AppStorage(AppSettings.translationDisplayKey) private var display: TranslationDisplay = .translationFirst
    @AppStorage(AppSettings.subtitleFontSizeKey) private var fontSize = 22.0
    @State private var hovering = false
    /// 拖曳開始時的游標（螢幕座標）和視窗位置：視窗跟著動，所以不能用手勢自己的位移
    @State private var dragStart: (mouse: NSPoint, origin: NSPoint)?

    var body: some View {
        let _ = (on, display)
        let lines = SubtitleLine.lines(model)
        ZStack(alignment: .topTrailing) {
            VStack(alignment: .leading, spacing: 8) {
                if lines.isEmpty {
                    Text("等有人說話…").font(.system(size: size * 0.7)).foregroundStyle(.white.opacity(0.5))
                }
                ForEach(lines) { line in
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
            }
            .padding(.vertical, 14)
            .padding(.horizontal, 18)
            // 最小寬高是 0：字比視窗多時從上面截掉，不把視窗撐大
            .frame(minWidth: 0, maxWidth: .infinity, minHeight: 0, maxHeight: .infinity, alignment: .bottomLeading)
            .clipped()
            if hovering { controls.padding(8) }
        }
        .background(Color.black.opacity(0.72), in: RoundedRectangle(cornerRadius: 14))
        .contentShape(RoundedRectangle(cornerRadius: 14))
        .onHover { hovering = $0 }
        .gesture(DragGesture(minimumDistance: 2).onChanged { _ in
            let mouse = NSEvent.mouseLocation
            if dragStart == nil, let frame = SubtitlePanel.shared.frame { dragStart = (mouse, frame.origin) }
            guard let start = dragStart else { return }
            SubtitlePanel.shared.move(by: CGSize(width: mouse.x - start.mouse.x, height: mouse.y - start.mouse.y), from: start.origin)
        }.onEnded { _ in dragStart = nil })
        .environment(\.colorScheme, .dark)
        .accessibilityElement(children: .combine)
        .accessibilityLabel("字幕")
    }

    private var size: CGFloat { CGFloat(min(40, max(16, fontSize))) }

    /// 滑過時右上角：字小一點、字大一點、關掉
    private var controls: some View {
        HStack(spacing: 6) {
            roundButton("textformat.size.smaller", help: String(localized: "字小一點")) { fontSize = max(16, fontSize - 2) }
            roundButton("textformat.size.larger", help: String(localized: "字大一點")) { fontSize = min(40, fontSize + 2) }
            roundButton("xmark", help: String(localized: "關掉字幕視窗（\(GlobalHotKey.subtitleDisplay)）")) { model.setSubtitles(false) }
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
