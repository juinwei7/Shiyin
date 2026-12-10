import CryptoKit
import Foundation
import notify

/// AI 工具可以做的事（design §133.1、R158）：只能讀取（預設）、可以修改、可以修改和刪除
enum MCPAccess: String, CaseIterable, Sendable {
    case read, edit, delete

    /// 設定的值；沒有值、不認得的值都是只能讀取
    init(setting: String?) { self = MCPAccess(rawValue: setting ?? "") ?? .read }

    static let editTools = ["update_meeting_notes", "update_meeting_info", "rename_speaker", "replace_text"]
    static let deleteTools = ["delete_meeting"]

    /// 這個工具要的權限
    static func required(for tool: String) -> MCPAccess {
        deleteTools.contains(tool) ? .delete : editTools.contains(tool) ? .edit : .read
    }

    private var level: Int {
        switch self {
        case .read: 0
        case .edit: 1
        case .delete: 2
        }
    }

    func allows(_ tool: String) -> Bool { level >= Self.required(for: tool).level }

    /// 權限不夠時回給 AI 的原因：請使用者到設定的哪裡改（中英文的選項名稱都寫）
    static func denied(_ tool: String) -> String {
        let place = "under \"AI 工具可以做的事 / What AI tools can do\" in Shiyin › Settings › AI Tools (AI 工具)."  // l10n-skip
        return required(for: tool) == .delete
            ? "Shiyin doesn't let AI tools delete meetings. To delete meetings, ask the user to choose \"可以修改和刪除 / Can edit and delete\" " + place  // l10n-skip
            : "Shiyin only lets AI tools read meetings. To change meetings, ask the user to choose \"可以修改 / Can edit\" " + place  // l10n-skip
    }
}

/// AI 工具改了資料庫，通知開著的拾音重新載入（design §133.4）。Darwin 通知的名字帶著資料夾的代號：
/// 只通知用同一個 SHIYIN_HOME 的拾音（DEBUG 版用暫存資料夾時不會收到使用者的）
enum MCPChangeNotice {
    /// SHIYIN_HOME 完整路徑的 SHA-256 前 12 個十六進位（Windows 同）
    static func code(_ home: String) -> String {
        SHA256.hash(data: Data(home.utf8)).map { String(format: "%02x", $0) }.joined().prefix(12).description
    }

    static var name: String { "com.weiwei.shiyin.changed." + code(Paths.home.standardizedFileURL.path) }

    static func post() { notify_post(name) }

    /// app 啟動時註冊一次，收到就在主執行緒叫 handler
    @MainActor static func observe(_ handler: @escaping @MainActor () -> Void) {
        var token: Int32 = 0
        notify_register_dispatch(name, &token, .main) { _ in MainActor.assumeIsolated { handler() } }
    }
}
