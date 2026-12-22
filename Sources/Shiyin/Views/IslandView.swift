import AppKit
import SwiftUI

/// 錄音島的畫面（design §57.1、§57.2）：黑底白字，接在瀏海兩側（沒有瀏海時是選單列下方的膠囊）。
/// 收起：紅點、時間；提醒：展開成那一句和按鈕；偵測會議：要開始錄音嗎；滑過去：音量、最新一句、控制
struct IslandRoot: View {
    @Environment(AppModel.self) private var model
    let state: IslandState
    @State private var bookmarked = false
    @State private var captured = false
    @State private var leaveTask: Task<Void, Never>?

    /// 瀏海、系統的動態島兩側各放多寬（紅點、時間）：IslandNotch.wing（瀏海 64 pt；系統的動態島預設縮放時 74 pt）
    private var wing: CGFloat { state.notch.wing }

    var body: some View {
        island
            .background(HoverTracker { inside in hoverChanged(inside) })
            .fixedSize()
            .onGeometryChange(for: CGSize.self) { $0.size } action: { RecordingIsland.shared.contentSizeChanged($0) }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
            .environment(\.colorScheme, .dark)
            .font(.system(size: 13))
            // 展開、收起是同一個形狀長大縮小（彈簧），下面的內容淡入淡出；減少動態效果時不動
            // （2026-12-12 使用者：「放大縮小的動畫可以絲滑一些」）
            .animation(RecordingIsland.reduceMotion ? nil : RecordingIsland.spring, value: mode)
    }

    private enum Mode: Equatable { case collapsed, prompt, hover, flash, hint }

    private var mode: Mode {
        let recorder = model.recorder
        if state.prompt != nil { return .prompt }
        if state.hover && recorder.isRecording { return .hover }
        if state.flash != nil && recorder.isRecording { return .flash }
        if state.hintExpanded && currentHint != nil { return .hint }
        return .collapsed
    }

    /// 一個形狀、一個第一列；展開時下面多一塊內容。形狀的大小、圓角跟著動畫變，第一列（紅點、時間）不動
    private var island: some View {
        let notch = state.notch
        let mode = mode
        let expanded = mode != .collapsed
        return VStack(alignment: .leading, spacing: 0) {
            header(mode)
                // 有瀏海時第一列置中：兩翼要對著正中間的瀏海（靠左的話右翼的時間會跑到瀏海底下）
                .padding(.horizontal, !notch.hasNotch && expanded ? 16 : 0)
                .frame(maxWidth: expanded ? .infinity : nil, alignment: notch.hasNotch ? .center : .leading)
            if expanded {
                expandedBody(mode)
                    .padding(.horizontal, 18)
                    .padding(.top, notch.hasNotch ? 10 : 2)
                    .padding(.bottom, 16)
                    .transition(.opacity)
            }
        }
        .frame(width: expanded ? max(420, notch.width + 2 * wing) : nil, alignment: .leading)
        .foregroundStyle(.white)
        // 系統的動態島：上緣不貼螢幕，四個角都圓（D254）
        .background(IslandShape(radius: cornerRadius(expanded), flushTop: notch.hasNotch && !notch.systemIsland)
            .fill(.black.opacity(notch.hasNotch || expanded ? 1 : 0.9)))
        .overlay {
            // 沒有瀏海：選單列下方的膠囊，細框
            if !notch.hasNotch { IslandShape(radius: cornerRadius(expanded), flushTop: false).stroke(.white.opacity(0.1)) }
        }
    }

    /// 收起時：瀏海是下緣 10 pt 的圓角，系統的動態島、沒有瀏海時是膠囊；展開時 20 pt
    private func cornerRadius(_ expanded: Bool) -> CGFloat {
        let notch = state.notch
        if expanded { return 20 }
        return notch.systemIsland || !notch.hasNotch ? notch.height / 2 : 10
    }

    @ViewBuilder
    private func header(_ mode: Mode) -> some View {
        if mode == .prompt {
            promptHeader
        } else if mode == .collapsed && !state.notch.hasNotch {
            // 沒有瀏海、收起：紅點和時間放在一起的小膠囊
            HStack(spacing: 8) {
                statusDot
                elapsed
            }
            .padding(.horizontal, 12)
            .frame(height: state.notch.height)
        } else {
            // 觸控螢幕（系統的動態島，R81.11、D254）：點第一列展開、收起；手指點完游標還停在島上，沒有滑進、滑出。
            // 收起、展開都是同一個第一列（不換 view，動畫時紅點、時間不會閃）
            recordingHeader.contentShape(Rectangle()).onTapGesture { toggleByTap() }
        }
    }

    @ViewBuilder
    private func expandedBody(_ mode: Mode) -> some View {
        switch mode {
        case .prompt: if let prompt = state.prompt { promptBody(prompt) }
        case .hover: controls
        case .flash: if let flash = state.flash { flashBody(flash) }
        case .hint: if let hint = currentHint { hintBody(hint) }
        case .collapsed: EmptyView()
        }
    }

    /// 瀏海兩側：左邊紅點、右邊時間；中間被瀏海擋住的地方不放東西。沒有瀏海時放在一起
    @ViewBuilder
    private var recordingHeader: some View {
        let notch = state.notch
        if notch.systemIsland {
            // 紅點靠左端、時間靠右端：系統的島播放中變寬時蓋的是中間；時間比翼長（1:02:05）時往內長
            HStack(spacing: 0) {
                statusDot.padding(.leading, 18).frame(width: wing, alignment: .leading)
                Color.clear.frame(width: notch.width)
                elapsed.fixedSize().padding(.trailing, 16).frame(width: wing, alignment: .trailing)
            }
            .frame(height: notch.height)
        } else if notch.hasNotch {
            HStack(spacing: 0) {
                statusDot.frame(width: wing)
                Color.clear.frame(width: notch.width)
                elapsed.frame(width: wing)
            }
            .frame(height: notch.height)
        } else {
            HStack(spacing: 8) {
                statusDot
                elapsed
                Spacer(minLength: 0)
            }
            .frame(height: 30)
        }
    }

    @ViewBuilder
    private var promptHeader: some View {
        let notch = state.notch
        // 定時停止的倒數（R110.3）用計時器的圖示，會議 app 的提醒用聲波
        let symbol = state.prompt.map { $0.prompt == nil } == true ? "timer" : "waveform"
        if notch.hasNotch {
            HStack(spacing: 0) {
                Image(systemName: symbol).foregroundStyle(Color.celadon).frame(width: wing)
                Color.clear.frame(width: notch.width)
                Color.clear.frame(width: wing)
            }
            .frame(height: notch.height)
        } else {
            HStack {
                Image(systemName: symbol).foregroundStyle(Color.celadon)
                Spacer(minLength: 0)
            }
            .frame(height: 30)
        }
    }

    /// 紅點；暫停時是暫停的圖示；有提醒（收回之後）是琥珀色的點
    @ViewBuilder
    private var statusDot: some View {
        let recorder = model.recorder
        if recorder.isPaused {
            Image(systemName: "pause.fill").font(.system(size: 10)).foregroundStyle(.white.opacity(0.8))
        } else {
            Circle()
                .fill(state.hintKey != nil ? Color.signal : Color.red)
                .frame(width: 8, height: 8)
        }
    }

    private var elapsed: some View {
        Text(TimeFormat.string(Double(model.recorder.elapsedSeconds)))
            .font(.system(size: 12, weight: .semibold).monospacedDigit())
            .foregroundStyle(.white)
    }

    // MARK: 展開

    /// 滑過去（R81.5）：音量、最新一句即時逐字稿、有提醒時那一句，按鈕
    private var controls: some View {
        let recorder = model.recorder
        return VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 14) {
                micStatus(recorder)
                if recorder.hasSystem {
                    HStack(spacing: 6) {
                        Image(systemName: "speaker.wave.2.fill").foregroundStyle(.secondary)
                        LevelMeter(segments: 12) { [recorder] in recorder.systemLevel }
                    }
                }
                Spacer(minLength: 0)
            }
            if let line = latestLine {
                Text(line).foregroundStyle(.secondary).lineLimit(2).frame(maxWidth: .infinity, alignment: .leading)
            }
            if let stopAt = recorder.stopAt {
                // 定時停止（design §84、R110.2）
                Label("\(StopTimer.label(stopAt)) 自動停止錄音", systemImage: "timer").foregroundStyle(.secondary)
            }
            if let hint = currentHint {
                Label(hint.text, systemImage: hint.symbol).foregroundStyle(Color.signal).lineLimit(3)
                    .fixedSize(horizontal: false, vertical: true)
                // 提醒的按鈕也放這裡：展開的提醒一滑過去就換成這個畫面，不放的話「知道了」「繼續錄」永遠按不到
                hintButtons(hint)
            }
            // 按鈕放不下時（加了「截圖」、英文比較長）：先讓「暫停」「打開拾音」只留圖示，再不夠就只有「停止並轉錄」留字
            ViewThatFits(in: .horizontal) {
                controlButtons(iconOnly: [])
                controlButtons(iconOnly: [.pause, .open])
                controlButtons(iconOnly: [.pause, .bookmark, .screenshot, .open])
            }
        }
    }

    /// 麥克風的音量；麥克風＋電腦聲音時整塊是按鈕，單獨暫停、繼續錄麥克風（design §90、R116）
    @ViewBuilder
    private func micStatus(_ recorder: Recorder) -> some View {
        let status = HStack(spacing: 6) {
            Image(systemName: recorder.micPaused ? "mic.slash.fill" : "mic.fill").foregroundStyle(.secondary)
            if recorder.micPaused {
                Text("麥克風已暫停").foregroundStyle(.secondary)
            } else {
                LevelMeter(segments: 12) { [recorder] in recorder.micLevel }.allowsHitTesting(false)
            }
        }
        if recorder.canPauseMic {
            Button { recorder.setMicPaused(!recorder.micPaused) } label: { status.contentShape(Rectangle()) }
                .buttonStyle(.plain)
                .help(recorder.micPaused ? "繼續錄麥克風" : "暫停麥克風：只錄電腦聲音。用喇叭開會時避免錄到回音，同一個房間的人說話也不會錄到")
                .accessibilityLabel(recorder.micPaused ? "繼續錄麥克風" : "暫停麥克風")
        } else {
            status
        }
    }

    /// 截好的畫面：縮圖和時間（design §83.2）
    private func flashBody(_ flash: IslandState.Flash) -> some View {
        HStack(spacing: 12) {
            Image(nsImage: flash.image)
                .resizable()
                .aspectRatio(contentMode: .fit)
                .frame(maxWidth: 120, maxHeight: 68)
                .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                .overlay(RoundedRectangle(cornerRadius: 6, style: .continuous).strokeBorder(.white.opacity(0.15)))
            VStack(alignment: .leading, spacing: 3) {
                Label("已截圖", systemImage: "camera.viewfinder").font(.system(size: 13, weight: .semibold))
                Text("\(TimeFormat.string(flash.at)) 的畫面，整理時會一起參考").foregroundStyle(.white.opacity(0.65))
            }
            Spacer(minLength: 0)
        }
    }

    private enum ControlButton { case pause, bookmark, screenshot, open }

    private func controlButtons(iconOnly: Set<ControlButton>) -> some View {
        let recorder = model.recorder
        return HStack(spacing: 8) {
            IslandButton(title: recorder.isPaused ? String(localized: "繼續") : String(localized: "暫停"),
                         symbol: recorder.isPaused ? "play.fill" : "pause.fill", iconOnly: iconOnly.contains(.pause)) {
                recorder.isPaused ? recorder.resume() : recorder.pause()
            }
            IslandButton(title: bookmarked ? String(localized: "已標記") : String(localized: "標記重點"),
                         symbol: bookmarked ? "star.fill" : "star", iconOnly: iconOnly.contains(.bookmark)) {
                model.addBookmark(at: recorder.elapsed, meetingId: recorder.meetingId)
                bookmarked = true
                Task { try? await Task.sleep(for: .seconds(1.5)); bookmarked = false }
            }
            // 會議中的畫面（R109.1）：島本身不會被截進去
            IslandButton(title: captured ? String(localized: "已截圖") : String(localized: "截圖"),
                         symbol: captured ? "checkmark" : "camera.viewfinder", iconOnly: iconOnly.contains(.screenshot)) {
                model.captureScreen {
                    captured = true
                    Task { try? await Task.sleep(for: .seconds(1.5)); captured = false }
                }
            }
            IslandButton(title: String(localized: "打開拾音"), symbol: "macwindow", iconOnly: iconOnly.contains(.open)) {
                if let id = recorder.meetingId { model.reveal(id) }
                NSApp.activate()
            }
            Spacer(minLength: 0)
            IslandButton(title: String(localized: "停止並轉錄"), symbol: "stop.fill", role: .destructive) { recorder.stop() }
        }
    }

    private func hintBody(_ hint: IslandHint) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            Label(hint.text, systemImage: hint.symbol)
                .foregroundStyle(.white)
                .fixedSize(horizontal: false, vertical: true)
            hintButtons(hint)
        }
    }

    @ViewBuilder
    private func hintButtons(_ hint: IslandHint) -> some View {
        if !hint.buttons.isEmpty {
            HStack(spacing: 8) {
                Spacer(minLength: 0)
                ForEach(Array(hint.buttons.enumerated()), id: \.offset) { _, button in
                    IslandButton(title: button.title, role: button.primary ? .primary : .normal, action: button.action)
                }
            }
        }
    }

    private func promptBody(_ prompt: IslandState.Prompt) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            // 會議結束的倒數（R95）：每秒換成剩下的秒數
            if let deadline = prompt.deadline, let countdown = prompt.countdown {
                TimelineView(.periodic(from: .now, by: 1)) { context in
                    Text(countdown(max(0, Int(deadline.timeIntervalSince(context.date).rounded(.up)))))
                        .font(.system(size: 14, weight: .medium)).fixedSize(horizontal: false, vertical: true)
                }
            } else {
                Text(prompt.message).font(.system(size: 14, weight: .medium)).fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 8) {
                Spacer(minLength: 0)
                ForEach(Array(prompt.actions.enumerated()), id: \.offset) { index, action in
                    IslandButton(title: action.title, role: index == prompt.actions.count - 1 ? .primary : .normal, action: action.run)
                }
            }
        }
    }

    // MARK: 資料

    /// 最新一句即時逐字稿（還沒定稿的優先）
    private var latestLine: String? {
        let recorder = model.recorder
        let text = recorder.volatileText.isEmpty ? recorder.liveLines.last?.text ?? "" : recorder.volatileText
        return text.isEmpty ? nil : text
    }

    /// 目前的提醒和它的按鈕，跟錄音畫面的提示列同一句、同樣的按鈕（R81.2）
    private var currentHint: IslandHint? { IslandHint.current(model) }

    /// 滑出去 0.3 秒後才收回（滑過邊界不會閃）
    private func hoverChanged(_ inside: Bool) {
        leaveTask?.cancel()
        if inside {
            if !state.hover {
                // 視窗先放大再展開，形狀從原本的位置往外長（RecordingIsland.expand）
                RecordingIsland.shared.expand { [state] in
                    state.hover = true
                }
            }
        } else {
            leaveTask = Task {
                try? await Task.sleep(for: .seconds(0.3))
                guard !Task.isCancelled else { return }
                state.hover = false
            }
        }
    }

    /// 點第一列（只有系統的動態島的 Mac，也就是觸控螢幕；其他 Mac 點了照舊沒反應）：收起時展開、展開時收起。
    /// 剛展開 0.6 秒內的點擊是手指碰到時游標移過來、展開它的那一下，不算
    private func toggleByTap() {
        guard state.notch.systemIsland, model.recorder.isRecording else { return }
        if !state.hover {
            leaveTask?.cancel()
            RecordingIsland.shared.expand { [state] in state.hover = true }
        } else if Date().timeIntervalSince(state.hoverSince) > 0.6 {
            leaveTask?.cancel()
            state.hover = false
        }
    }
}

struct IslandHint {
    struct Button {
        var title: String
        var primary: Bool
        var action: () -> Void
    }

    var text: String
    var symbol: String
    var buttons: [Button]
}

extension IslandHint {
    /// 目前的提醒（順序同錄音畫面的提示列）：錄音島、系統的即時動態（design §57.5）用同一句
    @MainActor static func current(_ model: AppModel) -> IslandHint? {
        let recorder = model.recorder
        guard recorder.isRecording else { return nil }
        if recorder.idlePrompt {
            return IslandHint(text: String(localized: "好像沒人在說話了，要停止錄音嗎？再 15 分鐘沒人說話會自動停止。"), symbol: "moon.zzz", buttons: [
                .init(title: String(localized: "繼續錄"), primary: false) { recorder.continueAfterIdle() },
                .init(title: String(localized: "停止錄音"), primary: true) { recorder.stop() },
            ])
        }
        if let problem = model.screenshotProblem {
            // 截不到圖（design §83.2）
            switch problem {
            case .denied:
                // 按鈕的順序同收音提醒（打開系統設定、知道了）
                return IslandHint(text: String(localized: "要允許拾音「錄製螢幕」才能截圖。"), symbol: "camera.viewfinder", buttons: [
                    .init(title: String(localized: "打開系統設定"), primary: true) { Recorder.openPrivacySettings("Privacy_ScreenCapture") },
                    .init(title: String(localized: "知道了"), primary: false) { model.screenshotProblem = nil },
                ])
            case .needsRelaunch:
                return IslandHint(text: String(localized: "剛允許的權限要重新打開拾音才會生效，錄完這場再重新打開。"), symbol: "camera.viewfinder",
                                  buttons: [.init(title: String(localized: "知道了"), primary: false) { model.screenshotProblem = nil }])
            }
        }
        if let hint = recorder.micHint {
            var buttons: [IslandHint.Button] = []
            if let builtIn = hint.builtIn {
                buttons.append(.init(title: String(localized: "改用 \(builtIn.name)"), primary: true) { model.switchMicrophone(builtIn.uid) })
            }
            buttons.append(.init(title: String(localized: "知道了"), primary: false) { recorder.dismissMicHint() })
            return IslandHint(text: hint.text, symbol: "headphones", buttons: buttons)
        }
        if let hint = recorder.levelHint {
            var buttons: [IslandHint.Button] = []
            if hint == .systemDenied {
                buttons.append(.init(title: String(localized: "打開系統設定"), primary: true) { Recorder.openPrivacySettings("Privacy_AudioCapture") })
            }
            buttons.append(.init(title: String(localized: "知道了"), primary: false) { recorder.dismissLevelHint() })
            return IslandHint(text: recorder.text(for: hint), symbol: hint.symbol, buttons: buttons)
        }
        if let warning = recorder.deviceWarning {
            return IslandHint(text: warning, symbol: "arrow.triangle.2.circlepath", buttons: [])
        }
        return nil
    }
}

/// 島上的按鈕：白色半透明的膠囊；主要的是青瓷綠，停止是紅色
private struct IslandButton: View {
    enum Role { case normal, primary, destructive }
    let title: String
    var symbol: String?
    var role: Role = .normal
    /// 放不下時只留圖示（滑過提示和 VoiceOver 照樣是完整的字）
    var iconOnly = false
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: 5) {
                if let symbol { Image(systemName: symbol).font(.system(size: 11)) }
                if !iconOnly || symbol == nil { Text(title).lineLimit(1) }
            }
            .font(.system(size: 12, weight: .medium))
            .foregroundStyle(.white)
            .padding(.horizontal, iconOnly ? 9 : 11)
            .padding(.vertical, 6)
            .background(Capsule().fill(background))
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .help(iconOnly ? title : "")
        .accessibilityLabel(Text(title))
    }

    private var background: Color {
        switch role {
        case .normal: return .white.opacity(0.14)
        case .primary: return Color(nsColor: .dynamic(light: 0x2D6A5D, dark: 0x2D6A5D))
        case .destructive: return Color(red: 0.75, green: 0.2, blue: 0.2)
        }
    }
}

/// 上緣貼著螢幕（接在瀏海下面）時上面兩個角是直角；沒有瀏海時四個角都是圓角
struct IslandShape: Shape {
    var radius: CGFloat
    var flushTop: Bool

    /// 展開、收起時圓角跟著大小一起動畫
    var animatableData: CGFloat {
        get { radius }
        set { radius = newValue }
    }

    func path(in rect: CGRect) -> Path {
        let radius = min(radius, rect.height / 2)
        return flushTop
            ? UnevenRoundedRectangle(topLeadingRadius: 0, bottomLeadingRadius: radius, bottomTrailingRadius: radius,
                                     topTrailingRadius: 0, style: .continuous).path(in: rect)
            : RoundedRectangle(cornerRadius: radius, style: .continuous).path(in: rect)
    }
}

/// 滑鼠進出：拾音不在前面時也要收得到（.activeAlways），SwiftUI 的 onHover 在不是 key 的視窗上不一定收得到
private struct HoverTracker: NSViewRepresentable {
    let changed: (Bool) -> Void

    func makeNSView(context: Context) -> TrackingView {
        let view = TrackingView()
        view.changed = changed
        return view
    }

    func updateNSView(_ view: TrackingView, context: Context) { view.changed = changed }

    final class TrackingView: NSView {
        var changed: ((Bool) -> Void)?

        override func updateTrackingAreas() {
            super.updateTrackingAreas()
            trackingAreas.forEach(removeTrackingArea)
            addTrackingArea(NSTrackingArea(rect: bounds, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self))
        }

        override func mouseEntered(with event: NSEvent) { changed?(true) }
        override func mouseExited(with event: NSEvent) { changed?(false) }
        override func hitTest(_ point: NSPoint) -> NSView? { nil }
    }
}
