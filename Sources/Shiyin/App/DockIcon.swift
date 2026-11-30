import AppKit
import SwiftUI

/// 在 Dock 顯示拾音（design §113、R141、D229）：設定關掉時，沒有開著的一般視窗就不在 Dock 顯示（`.accessory`），只留選單列的圖示；
/// 打開主視窗、設定這些一般視窗時換回 `.regular`，⌘Tab 切得回來、螢幕上方有拾音的選單，關掉後又藏起來。
/// 浮動的小視窗（選單列的小視窗、錄音島、字幕、偵測會議的提醒、自己畫的選單）都是 NSPanel，不算
@MainActor
enum DockIcon {
    private static var observers: [NSObjectProtocol] = []
    private static var setting: Bool?

    static func install() {
        guard observers.isEmpty else { return }
        // 先記下現在的值：不然啟動後任何設定一改就提前算（主視窗還沒出現，會先藏起來）
        setting = AppSettings.showDockIcon
        let center = NotificationCenter.default
        // 視窗出現、關掉、縮到 Dock、整個 app 藏起來都重算；關掉的通知來時視窗還看得到，等這一輪跑完再看
        let names = [NSWindow.didBecomeKeyNotification, NSWindow.didBecomeMainNotification, NSWindow.willCloseNotification,
                     NSWindow.didMiniaturizeNotification, NSWindow.didDeminiaturizeNotification, NSWindow.didChangeOcclusionStateNotification,
                     NSApplication.didHideNotification, NSApplication.didUnhideNotification]
        for name in names {
            observers.append(center.addObserver(forName: name, object: nil, queue: .main) { _ in
                DispatchQueue.main.async { MainActor.assumeIsolated { update() } }
            })
        }
        // 設定頁改了開關：馬上套用。任何設定改了都會通知，只比對這一個值
        observers.append(center.addObserver(forName: UserDefaults.didChangeNotification, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { if setting != AppSettings.showDockIcon { update() } }
        })
        // 啟動時主視窗可能還沒出現：馬上算的話會先藏起來再出現，等一下再算
        DispatchQueue.main.asyncAfter(deadline: .now() + 1) { MainActor.assumeIsolated { update() } }
    }

    static func update() {
        apply(AppSettings.showDockIcon || hasOpenWindow ? .regular : .accessory)
    }

    /// 一般視窗的內容出現了（`dockIconWindow()`）：視窗馬上就會出現，直接換回 `.regular`。從背景打開視窗（被別的 app 的視窗蓋著）時
    /// 上面那些通知一個都不會來
    static func windowAppeared() {
        apply(.regular)
    }

    private static func apply(_ policy: NSApplication.ActivationPolicy) {
        setting = AppSettings.showDockIcon
        guard NSApp.activationPolicy() != policy else { return }
        NSApp.setActivationPolicy(policy)
        log.info("dock icon: \(policy == .regular ? "shown" : "hidden", privacy: .public)")
    }

    /// 開著的一般視窗：有標題列、不是 NSPanel，看得到或縮在 Dock 裡（藏掉 Dock 就叫不回來了）。整個 app 被藏起來（⌘H）時也算
    static var hasOpenWindow: Bool {
        NSApp.isHidden || NSApp.windows.contains {
            !($0 is NSPanel) && $0.styleMask.contains(.titled) && ($0.isVisible || $0.isMiniaturized)
        }
    }
}

extension View {
    /// 一般視窗的內容（design §113）：出現時把拾音放回 Dock，消失（視窗關掉）後重算
    func dockIconWindow() -> some View {
        onAppear { DockIcon.windowAppeared() }
            .onDisappear { DispatchQueue.main.async { MainActor.assumeIsolated { DockIcon.update() } } }
    }
}
