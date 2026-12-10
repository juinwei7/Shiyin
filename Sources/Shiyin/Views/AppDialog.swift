import AppKit
import SwiftUI

/// 拾音樣式的提示、確認（design §135.1、R160.1）：`ConfirmSheet` 放進 AppKit 的彈窗，接在視窗目前最上層的彈窗上。
/// SwiftUI 的 `.sheet` 同一層同時只能有一個：匯出、分享、編輯會議開著時出錯，要疊在它們上面才看得到
@MainActor
enum AppDialog {
    /// 開著的（依 `ConfirmRequest.id`）：同一件事再來一次時先關掉舊的
    private static var open: [String: NSWindow] = [:]

    /// 主視窗（有側欄的那個）
    static var mainWindow: NSWindow? {
        NSApp.windows.first { $0.identifier?.rawValue.hasPrefix("main") == true && $0.isVisible }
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
        guard let sheet = open.removeValue(forKey: id) else { return }
        sheet.sheetParent?.endSheet(sheet)
    }

    /// 開著的有哪些（DEBUG 的 state 用）
    static var openIds: [String] { open.keys.sorted() }
}
