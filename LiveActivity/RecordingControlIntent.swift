import AppIntents
import Foundation

/// 即時動態的按鈕（design §57.5、D274）：只編在小工具 extension 裡、在 extension 的程序跑，
/// 送 Darwin 通知叫主程式做（名字帶這個活動的 token，主程式只聽自己的）。系統靠 Metadata.appintents 認得它（build-app.sh 產生）。
/// 五個按鈕都用這一個型別：「打開拾音」另做一個帶 openAppWhenRun 的 intent 時，按它跑成了「停止」（2026-12-21 實測）
struct RecordingControlIntent: AppIntent {
    static let title: LocalizedStringResource = "錄音控制"  // l10n-skip
    static let isDiscoverable = false

    @Parameter(title: "動作") var action: String  // l10n-skip
    @Parameter(title: "活動") var token: String  // l10n-skip

    init() {}

    init(_ action: RecordingActivityAttributes.Action, token: String) {
        self.action = action.rawValue
        self.token = token
    }

    func perform() async throws -> some IntentResult {
        if let action = RecordingActivityAttributes.Action(rawValue: action) {
            postControl(action, token: token)
        }
        return .result()
    }
}

private func postControl(_ action: RecordingActivityAttributes.Action, token: String) {
    let name = RecordingActivityAttributes.controlNotification(action, token: token)
    CFNotificationCenterPostNotification(CFNotificationCenterGetDarwinNotifyCenter(), CFNotificationName(name as CFString), nil, nil, true)
}
