#if DEBUG
import AppKit

extension DebugControl {
    /// 捲動的量測（design §21.12）：主視窗裡內容最高的捲動區從某個位置開始，每次捲幾點、等 25 毫秒（讓 SwiftUI 排版、畫完），
    /// 量每一步主執行緒用了多少 CPU 時間。用 CPU 時間不用間隔：電腦在忙別的時不會量到等待
    static func scrollBench(from: Double, step: CGFloat, count: Int, underMouse: Bool, wheel: Bool) async -> [String: Any] {
        func scrollViews(_ view: NSView) -> [NSScrollView] {
            view.subviews.flatMap(scrollViews) + ((view as? NSScrollView).map { [$0] } ?? [])
        }
        let candidates = NSApp.windows.filter(\.isVisible).flatMap { scrollViews($0.contentView ?? NSView()) }
            .filter { !($0.documentView is NSTextView) && !($0.documentView is NSOutlineView) }
        guard let scroll = candidates.max(by: { ($0.documentView?.frame.height ?? 0) < ($1.documentView?.frame.height ?? 0) }),
              let document = scroll.documentView else { return ["error": "找不到捲動區"] }   // l10n-skip
        // 量的時候放到最上層、每個桌面都有、幾乎全透明、不接滑鼠：系統算「看得到」（才收得到滑過），使用者看不出來；量完放回去
        let window = scroll.window
        let saved = (level: window?.level, alpha: window?.alphaValue, ignores: window?.ignoresMouseEvents, behavior: window?.collectionBehavior)
        window?.collectionBehavior.formUnion([.canJoinAllSpaces, .fullScreenAuxiliary])
        window?.alphaValue = 0.004
        window?.ignoresMouseEvents = true
        window?.level = .floating
        // underMouse：把視窗移到游標底下（游標落在捲動區中間），等於使用者把滑鼠停在內容上捲。
        // 滑過要真的滑鼠進過這個視窗才有（結果的 rowHover 大於 0），是 0 就只量到捲動
        let origin = window?.frame.origin
        if underMouse, let window {
            let middle = scroll.convert(NSPoint(x: scroll.bounds.midX + 100, y: scroll.bounds.midY), to: nil), mouse = NSEvent.mouseLocation
            window.setFrameOrigin(NSPoint(x: mouse.x - middle.x, y: mouse.y - middle.y))
        }
        defer {
            if let level = saved.level { window?.level = level }
            if let behavior = saved.behavior { window?.collectionBehavior = behavior }
            window?.alphaValue = saved.alpha ?? 1
            window?.ignoresMouseEvents = saved.ignores ?? false
            if underMouse, let origin { window?.setFrameOrigin(origin) }
        }
        func move(to y: CGFloat) {
            // 等於真的用滾輪捲：滾輪事件排進佇列（沒有視窗，只有事件監看收得到），位置照樣直接移 clip view，每一步才一樣遠
            if wheel, let cg = CGEvent(scrollWheelEvent2Source: nil, units: .pixel, wheelCount: 1, wheel1: Int32(-step), wheel2: 0, wheel3: 0),
               let event = NSEvent(cgEvent: cg) { NSApp.postEvent(event, atStart: false) }
            scroll.contentView.scroll(to: NSPoint(x: 0, y: y))
            scroll.reflectScrolledClipView(scroll.contentView)
        }
        func cpu() -> Double {
            var t = timespec()
            clock_gettime(CLOCK_THREAD_CPUTIME_ID, &t)
            return Double(t.tv_sec) * 1000 + Double(t.tv_nsec) / 1_000_000
        }
        move(to: max(0, document.frame.height - scroll.contentView.bounds.height) * from)
        try? await Task.sleep(for: .milliseconds(600))
        // 閒著時主執行緒本來就用的（計時器、量測自己）：扣掉才是捲動的
        let idleStart = cpu(), idleInstructions = DebugMetrics.instructionsM()
        for _ in 0..<10 { try? await Task.sleep(for: .milliseconds(25)) }
        let idle = (cpu() - idleStart) / 10, idleWork = (DebugMetrics.instructionsM() - idleInstructions) / 10
        let workStart = DebugMetrics.instructionsM(), hoverStart = DebugMetrics.counts["rowHover", default: 0]
        ScrollActivity.start()
        var costs: [Double] = [], wheelSeen = 0
        for _ in 0..<count {
            let start = cpu()
            move(to: scroll.contentView.bounds.minY + step)
            try? await Task.sleep(for: .milliseconds(25))
            costs.append(max(0, cpu() - start - idle))
            if ScrollActivity.remaining() > 0 { wheelSeen += 1 }
        }
        let work = (DebugMetrics.instructionsM() - workStart) / Double(max(count, 1)) - idleWork
        let hovers = DebugMetrics.counts["rowHover", default: 0] - hoverStart
        // 停下來之後：游標底下那一列的「⋯」要出現
        try? await Task.sleep(for: .milliseconds(350))
        let settled = DebugMetrics.counts["rowHover", default: 0] - hoverStart - hovers
        let sorted = costs.sorted()
        return ["document": Double(document.frame.height), "viewport": Double(scroll.contentView.bounds.height), "end": Double(scroll.contentView.bounds.minY),
                "steps": count, "costs": costs.map { ($0 * 10).rounded() / 10 }, "idleMs": idle, "instructionsM": work, "meanMs": costs.reduce(0, +) / Double(max(count, 1)),
                "p50Ms": sorted[sorted.count / 2], "p95Ms": sorted[Int(Double(sorted.count) * 0.95)], "maxMs": sorted.last ?? 0,
                "kind": String(describing: type(of: document)), "width": Double(document.frame.width),
                "legacyScrollers": scroll.scrollerStyle == .legacy, "window": NSStringFromRect(scroll.window?.frame ?? .zero),
                "visible": scroll.window?.occlusionState.contains(.visible) ?? false,
                "mouse": NSStringFromPoint(NSEvent.mouseLocation), "wheelSeen": wheelSeen, "rowHover": hovers, "rowHoverSettled": settled, "key": scroll.window?.isKeyWindow ?? false, "active": NSApp.isActive]
    }
}
#endif
