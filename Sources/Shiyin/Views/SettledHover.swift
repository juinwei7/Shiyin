import AppKit
import SwiftUI

/// 正在捲動嗎（design §141.2）：滾輪、觸控板（含慣性）最後一次真的捲了多遠的時間
@MainActor
enum ScrollActivity {
    /// 停下來多久算停了：慣性捲動最後幾步的間隔也在裡面
    static let settle = 0.12
    private static var last = -Double.infinity
    private static var monitor: Any?

    /// 第一個用到的列開始監看，之後一直都在
    static func start() {
        guard monitor == nil else { return }
        monitor = NSEvent.addLocalMonitorForEvents(matching: .scrollWheel) { event in
            // 手指只是放在觸控板上也有事件，位移是 0
            if event.scrollingDeltaX != 0 || event.scrollingDeltaY != 0 { note() }
            return event
        }
    }

    static func note(at time: Double = ProcessInfo.processInfo.systemUptime) { last = time }

    /// 還要等多久才算停了；已經停了是 0
    static func remaining(at time: Double = ProcessInfo.processInfo.systemUptime) -> Double { max(0, last + settle - time) }
}

extension View {
    /// 清單的一列：滑過才出現的東西（「⋯」、淡底）用這個，不用 `onHover`。捲動時每一列都從游標底下經過，
    /// `onHover` 會讓每一列都插入、拿掉一次按鈕，每次整個視窗重新排版，捲一步的工作變三倍（design §141.2）。
    /// 捲動中不更新，停下來才顯示游標底下那一列的；沒在捲動時跟 `onHover` 一樣馬上就有
    func onSettledHover(_ action: @escaping (Bool) -> Void) -> some View { modifier(SettledHover(action: action)) }
}

private struct SettledHover: ViewModifier {
    let action: (Bool) -> Void
    @State private var tracker = SettledHoverState()

    func body(content: Content) -> some View {
        content.onHover { tracker.update(inside: $0, action) }
    }
}

/// 一列的滑過：一般的 class，改它不會讓畫面重算
@MainActor
final class SettledHoverState {
    private(set) var inside = false
    private(set) var shown = false
    private var waiting: Task<Void, Never>?

    func update(inside: Bool, _ action: @escaping (Bool) -> Void) {
        ScrollActivity.start()
        self.inside = inside
        guard inside else {
            waiting?.cancel()
            waiting = nil
            if shown { set(false, action) }
            return
        }
        guard !shown, waiting == nil else { return }
        guard ScrollActivity.remaining() > 0 else { return set(true, action) }
        waiting = Task { [weak self] in
            while ScrollActivity.remaining() > 0 {
                try? await Task.sleep(for: .seconds(ScrollActivity.remaining() + 0.005))
                guard !Task.isCancelled else { return }
            }
            guard let self, self.inside else { return }
            self.waiting = nil
            self.set(true, action)
        }
    }

    private func set(_ value: Bool, _ action: (Bool) -> Void) {
        shown = value
        #if DEBUG
        DebugMetrics.bump("rowHover")
        #endif
        action(value)
    }
}
