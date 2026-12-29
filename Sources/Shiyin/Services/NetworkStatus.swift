import Foundation
import Network
import os

/// 這台裝置有沒有網路（R164.2、design §109.8）：沒有網路時拾音雲端的說法照實說「目前沒有網路」，不說忙碌中。
/// 系統的網路狀態（NWPathMonitor），app 啟動時開始監看；狀態不是 satisfied 算沒有網路，還沒拿到狀態前算有網路
enum NetworkStatus {
    private static let offline = OSAllocatedUnfairLock(initialState: false)
    nonisolated(unsafe) private static var monitor: NWPathMonitor?
    private static let startLock = OSAllocatedUnfairLock(initialState: ())

    /// 開始監看（重複呼叫沒關係）
    static func start() {
        startLock.withLock {
            guard monitor == nil else { return }
            let path = NWPathMonitor()
            path.pathUpdateHandler = { update in offline.withLock { $0 = update.status != .satisfied } }
            path.start(queue: DispatchQueue(label: "com.weiwei.shiyin.network"))
            monitor = path
        }
    }

    /// 測試固定有沒有網路（不看這台電腦真的網路狀態）
    nonisolated(unsafe) static var testOverride: Bool?

    static var isOffline: Bool {
        if let testOverride { return testOverride }
        #if DEBUG
        // 測試不能關使用者的 Wi-Fi：-debugOffline YES 當成沒有網路
        if UserDefaults.standard.bool(forKey: "debugOffline") { return true }
        #endif
        start()
        return offline.withLock { $0 }
    }

    /// 系統說連不到的錯誤碼：沒有網路、找不到主機、連不上、逾時、斷線
    static let unreachableCodes: Set<URLError.Code> = [.notConnectedToInternet, .cannotFindHost, .dnsLookupFailed, .cannotConnectToHost,
                                                       .timedOut, .networkConnectionLost]

    /// 現在連不連得到這個網址：任何 HTTP 回應都算連得到，不下載內容
    static func reaches(_ url: URL, timeout: TimeInterval = 8) async -> Bool {
        if isOffline { return false }
        var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: timeout)
        request.httpMethod = "HEAD"
        do {
            _ = try await URLSession.shared.data(for: request)
            return true
        } catch {
            return !((error as? URLError).map { unreachableCodes.contains($0.code) } ?? false)
        }
    }
}
