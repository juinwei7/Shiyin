import Foundation
import os

/// 回答邊產生邊顯示的節流（design §136.1）：整理工具在背景執行緒交來「到目前為止的 JSON 原文」，
/// 這裡只記最新的一份，最多每 0.15 秒交給主執行緒一次（照順序，拿到的一定是最新的整段）；close() 之後不再交出去
final class LLMStreamThrottle: Sendable {
    static let interval: TimeInterval = 0.15

    private struct State {
        var latest: String?
        var scheduled = false
        var lastFlush: DispatchTime = .init(uptimeNanoseconds: 0)
        var closed = false
    }

    private let state = OSAllocatedUnfairLock(initialState: State())
    private let handler: @MainActor @Sendable (String) -> Void

    init(_ handler: @escaping @MainActor @Sendable (String) -> Void) {
        self.handler = handler
    }

    /// 哪個執行緒都可以呼叫
    func update(_ text: String) {
        let delay: TimeInterval? = state.withLock { s in
            guard !s.closed else { return nil }
            s.latest = text
            guard !s.scheduled else { return nil }
            s.scheduled = true
            let elapsed = Double(DispatchTime.now().uptimeNanoseconds &- s.lastFlush.uptimeNanoseconds) / 1e9
            return max(0, Self.interval - elapsed)
        }
        guard let delay else { return }
        DispatchQueue.main.asyncAfter(deadline: .now() + delay) { [self] in
            let text: String? = state.withLock { s in
                s.scheduled = false
                s.lastFlush = .now()
                guard !s.closed else { return nil }
                return s.latest
            }
            guard let text else { return }
            MainActor.assumeIsolated { handler(text) }
        }
    }

    func close() {
        state.withLock { $0.closed = true }
    }

    /// 給 LLMBackend 的 onPartial
    var onPartial: @Sendable (String) -> Void { { [self] text in update(text) } }
}
