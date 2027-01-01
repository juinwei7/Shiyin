import XCTest
@testable import Shiyin

/// 引導「整理工具」那一步的判斷（R177、design §148.6）：案例同 Windows
final class OnboardingProviderTests: ShiyinTestCase {
    /// 「先不用」：有整理工具在用才寫成「不整理」
    func testSkipTurnsOffOnlyWhenSomethingWouldSummarize() {
        // 沒選過、沒有 CLI：只是跳過
        XCTAssertFalse(OnboardingProvider.skipTurnsOff(chosen: nil, detected: .none))
        // 沒選過，但有 CLI 會自動用上（R35.1）：不寫的話逐字稿還是會送出去
        for cli in [LLMProvider.claude, .codex, .antigravity, .grok] {
            XCTAssertTrue(OnboardingProvider.skipTurnsOff(chosen: nil, detected: cli), cli.rawValue)
        }
        // 選過的，有沒有 CLI 都寫；原本就是「不整理」的維持「不整理」
        for chosen in LLMProvider.allCases {
            XCTAssertTrue(OnboardingProvider.skipTurnsOff(chosen: chosen, detected: .none), chosen.rawValue)
            XCTAssertTrue(OnboardingProvider.skipTurnsOff(chosen: chosen, detected: .claude), chosen.rawValue)
        }
    }

    /// 雲端選項：Claude、ChatGPT、Gemini，沒有對應的 CLI、雲端開放、沒登入任何帳號，四個都成立才有
    func testCloudIsOfferedOnlyWithoutCLIAndAccount() {
        for usual in ["claude", "chatgpt", "gemini"] {
            XCTAssertTrue(OnboardingProvider.offersCloud(usual: usual, hasCLI: false, cloudAvailable: true, account: .none), usual)
            XCTAssertFalse(OnboardingProvider.offersCloud(usual: usual, hasCLI: true, cloudAvailable: true, account: .none), usual)
            XCTAssertFalse(OnboardingProvider.offersCloud(usual: usual, hasCLI: false, cloudAvailable: false, account: .none), usual)
            XCTAssertFalse(OnboardingProvider.offersCloud(usual: usual, hasCLI: false, cloudAvailable: true, account: .cloud), usual)
            XCTAssertFalse(OnboardingProvider.offersCloud(usual: usual, hasCLI: false, cloudAvailable: true, account: .company), usual)
        }
        for usual in ["cloud", "other", "none"] {
            XCTAssertFalse(OnboardingProvider.offersCloud(usual: usual, hasCLI: false, cloudAvailable: true, account: .none), usual)
        }
    }

    /// 切換第一段時自動選的不是還沒登入的雲端（不然會自己跳出瀏覽器）；登入了的雲端、公司照舊選第一個
    func testAutomaticChoiceNeverOpensTheBrowser() {
        func option(_ provider: LLMProvider, needsSignIn: Bool = false) -> OnboardingProvider.Option {
            .init(provider: provider, title: "", cost: "", needsSignIn: needsSignIn)
        }
        XCTAssertEqual(OnboardingProvider.automatic([option(.enterprise, needsSignIn: true), option(.openai)])?.provider, .openai)
        XCTAssertEqual(OnboardingProvider.automatic([option(.codex), option(.openai)])?.provider, .codex)
        XCTAssertEqual(OnboardingProvider.automatic([option(.enterprise)])?.provider, .enterprise)
        XCTAssertEqual(OnboardingProvider.automatic([option(.enterprise), option(.openaiCompatible)])?.provider, .enterprise)
        XCTAssertNil(OnboardingProvider.automatic([option(.enterprise, needsSignIn: true)]))
        XCTAssertNil(OnboardingProvider.automatic([]))
    }

    /// 登出、公司不提供整理了：原本是「不整理」的改回「不整理」，其他的清掉（等於沒選過）；選的不是伺服器的不動
    func testProviderAfterServer() {
        XCTAssertEqual(AppSettings.providerAfterServer(saved: "enterprise", previous: "none"), "none")
        XCTAssertNil(AppSettings.providerAfterServer(saved: "enterprise", previous: "claude"))
        XCTAssertNil(AppSettings.providerAfterServer(saved: "enterprise", previous: nil))
        XCTAssertEqual(AppSettings.providerAfterServer(saved: "codex", previous: "none"), "codex")
        XCTAssertNil(AppSettings.providerAfterServer(saved: nil, previous: "none"))
    }

    /// 改用伺服器整理之前記住原本選的；沒選過的把之前記的舊值清掉，已經是伺服器的不動
    func testRememberLocalProvider() throws {
        let suite = "ShiyinTests.rememberLocalProvider"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        func remembered(_ provider: String?, old: String?) -> String? {
            defaults.set(provider, forKey: AppSettings.providerKey)
            defaults.set(old, forKey: AppSettings.previousProviderKey)
            AppSettings.rememberLocalProvider(defaults)
            return defaults.string(forKey: AppSettings.previousProviderKey)
        }
        XCTAssertEqual(remembered("none", old: nil), "none")
        XCTAssertEqual(remembered("claude", old: "none"), "claude")
        XCTAssertNil(remembered(nil, old: "none"))
        XCTAssertNil(remembered("", old: "none"))
        XCTAssertEqual(remembered("enterprise", old: "none"), "none")
    }
}
