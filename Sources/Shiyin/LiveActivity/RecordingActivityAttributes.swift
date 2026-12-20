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
    }

    /// 點活動時打開這一場（不帶標題）
    var meetingId: Int64

    /// 點活動：打開這一場（同 AI 工具的會議連結，design §44.5）
    static func openLink(_ meetingId: Int64) -> URL {
        URL(string: "shiyin://open?meeting=\(meetingId)")!  // l10n-skip
    }

    /// 按鈕（原型，design §57.5）：pause、resume、bookmark、stop；帶這一場的 id，別的網頁猜不到、按了也不會動到錄音
    static func actionLink(_ action: String, meetingId: Int64) -> URL {
        URL(string: "shiyin://recording?action=\(action)&meeting=\(meetingId)")!  // l10n-skip
    }
}
#endif
