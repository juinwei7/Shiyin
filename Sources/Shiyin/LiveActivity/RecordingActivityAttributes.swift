#if SHIYIN_LIVE_ACTIVITY
import ActivityKit
import Foundation

/// 系統的即時動態（R81.13、design §57.5）：主程式和小工具 extension（LiveActivity/）都編這一份，ActivityKit 照型別的名字對上。
/// 不放會議的內容（標題、逐字稿、說話者，R81.13.2）：系統的島、選單列可能出現在分享的畫面上
@available(macOS 27.3, *)
struct RecordingActivityAttributes: ActivityAttributes {
    struct ContentState: Codable, Hashable {
        var paused: Bool
        /// 照暫停扣掉的起點：系統用 Text(timerInterval:) 自己跳秒，不用每秒更新
        var timerStart: Date
        /// 暫停時顯示的固定時間（秒）
        var elapsedWhenPaused: Int
        /// 收音提醒那一句和圖示（同錄音畫面的提示列）；沒有是 nil
        var hint: String?
        var hintSymbol: String?
        /// 剛按了標記重點：按鈕顯示「已標記」約 1.5 秒（同錄音島）
        var bookmarked = false
    }

    /// 主程式照介面語言翻好的字：extension 不帶自己的翻譯（design §57.5）
    struct Labels: Codable, Hashable {
        var recording: String
        var paused: String
        var pause: String
        var resume: String
        var bookmark: String
        var bookmarked: String
        var open: String
        var stop: String
    }

    var meetingId: Int64
    /// 每次開始活動時隨機產生：按鈕送的通知帶它，主程式只聽自己這一個活動的（同一台電腦上別的拾音、別的帳號、猜得到會議 id 的程式都對不上）
    var token: String
    var labels: Labels

    /// 按鈕的動作（design §57.5、D274）
    enum Action: String, CaseIterable {
        case pause, resume, bookmark, open, stop
    }

    /// 按鈕的 intent 在 extension 裡送、主程式聽的 Darwin 通知名字：沒有內容，token 和動作都放在名字裡
    static func controlNotification(_ action: Action, token: String) -> String {
        "com.weiwei.shiyin.recording.\(token).\(action.rawValue)"  // l10n-skip
    }
}
#endif
