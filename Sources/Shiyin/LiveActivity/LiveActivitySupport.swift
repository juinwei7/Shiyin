/// 這一版有沒有系統的即時動態（R81.13、design §57.5）：用 27.3 以上的 SDK 建（SHIYIN_LIVE_ACTIVITY）、系統也是 27.3 以上。
/// 設定頁、使用說明照這個決定要不要出現即時動態的字（不用 #if 包在畫面的程式裡）
enum LiveActivitySupport {
    static var isAvailable: Bool {
        #if SHIYIN_LIVE_ACTIVITY
        if #available(macOS 27.3, *) { return true }
        #endif
        return false
    }
}
