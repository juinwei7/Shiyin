import Foundation

/// 首次使用引導「整理工具」那一步的判斷（R177、design §148.6）：純函式，Windows 的單元測試比同一張表
enum OnboardingProvider {
    /// 第二段的一個選項
    struct Option {
        var provider: LLMProvider
        var title: String
        var cost: String
        /// 按了要先在瀏覽器登入（還沒登入的拾音雲端，R177.2）：不自動選
        var needsSignIn = false
    }

    /// 點「先不用」要不要寫成「不整理」（R177.1）。有整理工具在用（選過的，或會自動用上的 CLI，R35.1）才寫：不寫的話逐字稿還是會自動送出去。
    /// 本來就不會整理的只是跳過，等於還沒設定；原本就是「不整理」的照舊
    static func skipTurnsOff(chosen: LLMProvider?, detected: LLMProvider) -> Bool {
        chosen != nil || detected != .none
    }

    /// 要不要多一個「拾音雲端」（R177.2）：選了 Claude、ChatGPT、Gemini，這台電腦沒有對應的 CLI，雲端開放、還沒登入任何帳號
    static func offersCloud(usual: String, hasCLI: Bool, cloudAvailable: Bool, account: EnterpriseServer.Kind) -> Bool {
        ["claude", "chatgpt", "gemini"].contains(usual) && !hasCLI && cloudAvailable && account == .none
    }

    /// 切換第一段時自動選的：第一個不用登入的。自動選到還沒登入的雲端會自己跳出瀏覽器
    static func automatic(_ options: [Option]) -> Option? {
        options.first { !$0.needsSignIn }
    }
}
