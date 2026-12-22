#if DEBUG
import AppKit

extension DebugControl {
    /// 捲動的量測（design §21.12）：主視窗裡內容最高的捲動區從某個位置開始，每次捲幾點、等 25 毫秒（讓 SwiftUI 排版、畫完），
    /// 量每一步主執行緒用了多少 CPU 時間。用 CPU 時間不用間隔：電腦在忙別的時不會量到等待
    static func scrollBench(from: Double, step: CGFloat, count: Int) async -> [String: Any] {
        func scrollViews(_ view: NSView) -> [NSScrollView] {
            view.subviews.flatMap(scrollViews) + ((view as? NSScrollView).map { [$0] } ?? [])
        }
        let candidates = NSApp.windows.filter(\.isVisible).flatMap { scrollViews($0.contentView ?? NSView()) }
            .filter { !($0.documentView is NSTextView) && !($0.documentView is NSOutlineView) }
        guard let scroll = candidates.max(by: { ($0.documentView?.frame.height ?? 0) < ($1.documentView?.frame.height ?? 0) }),
              let document = scroll.documentView else { return ["error": "找不到捲動區"] }   // l10n-skip
        func move(to y: CGFloat) {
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
        let idleStart = cpu()
        for _ in 0..<10 { try? await Task.sleep(for: .milliseconds(25)) }
        let idle = (cpu() - idleStart) / 10
        var costs: [Double] = []
        for _ in 0..<count {
            let start = cpu()
            move(to: scroll.contentView.bounds.minY + step)
            try? await Task.sleep(for: .milliseconds(25))
            costs.append(max(0, cpu() - start - idle))
        }
        let sorted = costs.sorted()
        return ["document": Double(document.frame.height), "viewport": Double(scroll.contentView.bounds.height), "end": Double(scroll.contentView.bounds.minY),
                "steps": count, "idleMs": idle, "meanMs": costs.reduce(0, +) / Double(max(count, 1)),
                "p50Ms": sorted[sorted.count / 2], "p95Ms": sorted[Int(Double(sorted.count) * 0.95)], "maxMs": sorted.last ?? 0,
                "kind": String(describing: type(of: document))]
    }
}
#endif
