import AppKit
import SwiftUI

/// 拾音樣式的提示、確認（design §135.1、R160.1）：`ConfirmSheet` 放進 AppKit 的彈窗，接在視窗目前最上層的彈窗上。
/// SwiftUI 的 `.sheet` 同一層同時只能有一個：匯出、分享、編輯會議開著時出錯，要疊在它們上面才看得到
@MainActor
enum AppDialog {
    /// 開著的（依 `ConfirmRequest.id`）：同一件事再來一次時先關掉舊的
    private static var open: [String: NSWindow] = [:]
    /// 要開在主視窗、但主視窗看不到（縮在 Dock、關著、剛打開還沒出現）的：主視窗出現時再打開（同原本掛在主視窗的警告框）
    private static var pending: [String: ConfirmRequest] = [:]
    private static var retry: Timer?

    /// 主視窗（有側欄的那個）
    static var mainWindow: NSWindow? {
        NSApp.windows.first { $0.identifier?.rawValue.hasPrefix("main") == true && $0.isVisible }
    }

    /// 在主視窗最上層的彈窗上打開；主視窗看不到時等它出現（錯誤、麥克風權限、錄音的提醒、有新版）。
    /// 不能丟掉：model 的值還在，onChange 不會再來一次（例如 permissionDenied 只有彈窗的按鈕會清掉）
    static func presentOnMain(_ request: ConfirmRequest) {
        // 主視窗還沒打開、或這個彈窗現在還不能問（waitWhile）：先記著，之後每 0.5 秒再看
        guard mainWindow != nil, request.waitWhile?() != true else {
            pending[request.id] = request
            watchMainWindow()
            return
        }
        pending[request.id] = nil
        present(request, in: mainWindow)
    }

    /// 有在等的時候每 0.5 秒看一次：在背景打開、從 Dock 還原的主視窗不一定變成 key，視窗的通知等不到（2026-12-12 實測）
    private static func watchMainWindow() {
        guard retry == nil else { return }
        retry = Timer.scheduledTimer(withTimeInterval: 0.5, repeats: true) { timer in
            MainActor.assumeIsolated {
                guard pending.isEmpty || mainWindow != nil else { return }
                timer.invalidate()
                retry = nil
                let waiting = pending.values.sorted { $0.id < $1.id }
                pending = [:]
                waiting.forEach(presentOnMain)
            }
        }
    }

    /// 在 window（沒給就是按鈕所在的視窗）最上層的彈窗上打開
    static func present(_ request: ConfirmRequest, in window: NSWindow? = NSApp.keyWindow) {
        guard var top = window ?? mainWindow else { return }
        dismiss(request.id)
        while let sheet = top.attachedSheet { top = sheet }
        let sheet = NSWindow(contentRect: .zero, styleMask: [.titled], backing: .buffered, defer: false)
        let id = request.id
        let view = NSHostingView(rootView: ConfirmSheet(request: request) { [weak sheet] in
            guard let sheet else { return }
            if open[id] === sheet { open[id] = nil }
            sheet.sheetParent?.endSheet(sheet)
        })
        // 大小只算一次：NSHostingController 的 preferredContentSize 會跟視窗的大小互相觸發，AppKit 判定成更新迴圈丟例外（當掉）
        sheet.contentView = view
        sheet.setContentSize(view.fittingSize)
        sheet.identifier = NSUserInterfaceItemIdentifier("dialog-\(id)")
        open[id] = sheet
        top.beginSheet(sheet)
    }

    /// 程式自己關（那件事已經不成立了）
    static func dismiss(_ id: String) {
        pending[id] = nil
        guard let sheet = open.removeValue(forKey: id) else { return }
        sheet.sheetParent?.endSheet(sheet)
    }

    /// 開著的有哪些（DEBUG 的 state 用）
    static var openIds: [String] { open.keys.sorted() }
    static var pendingIds: [String] { pending.keys.sorted() }
}
