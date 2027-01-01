import XCTest
@testable import Shiyin

/// API key 貼錯家的提醒（R173、design §145）：案例同 Windows 的 ApiKeyHintTests
final class APIKeyHintTests: ShiyinTestCase {
    private func message(_ key: String, _ provider: LLMProvider, url: String = "") -> String? {
        APIKeyHint.message(key: key, provider: provider, baseURL: url)
    }

    func testKeyFromAnotherNamedService() {
        XCTAssertEqual(message("sk-ant-api03-abcdef", .openai), "這把看起來是 Anthropic 的 key（sk-ant- 開頭），現在選的是 OpenAI API。")
        XCTAssertEqual(message("sk-ant-api03-abcdef", .gemini), "這把看起來是 Anthropic 的 key（sk-ant- 開頭），現在選的是 Gemini API。")
        XCTAssertEqual(message("sk-proj-abcdef", .anthropic), "這把看起來是 OpenAI 的 key（sk-proj- 開頭），現在選的是 Anthropic API。")
        XCTAssertEqual(message("sk-svcacct-abcdef", .gemini), "這把看起來是 OpenAI 的 key（sk-svcacct- 開頭），現在選的是 Gemini API。")
        XCTAssertEqual(message("sk-admin-abcdef", .anthropic), "這把看起來是 OpenAI 的 key（sk-admin- 開頭），現在選的是 Anthropic API。")
        XCTAssertEqual(message("AIzaSyabcdef", .openai), "這把看起來是 Gemini 的 key（AIza 開頭），現在選的是 OpenAI API。")
    }

    func testKeyOfTheSelectedServiceIsQuiet() {
        XCTAssertNil(message("sk-ant-api03-abcdef", .anthropic))
        XCTAssertNil(message("sk-proj-abcdef", .openai))
        XCTAssertNil(message("sk-svcacct-abcdef", .openai))
        XCTAssertNil(message("AIzaSyabcdef", .gemini))
    }

    /// 只能用「OpenAI 相容 API」接的服務：多說一句要選哪個（R173.4）
    func testCompatibleOnlyServiceSaysWhereToGo() {
        XCTAssertEqual(message("gsk_abcdef", .openai), "這把看起來是 Groq 的 key（gsk_ 開頭），現在選的是 OpenAI API。Groq 要選「OpenAI 相容 API」。")
        XCTAssertEqual(message("sk-or-v1-abcdef", .openai), "這把看起來是 OpenRouter 的 key（sk-or- 開頭），現在選的是 OpenAI API。OpenRouter 要選「OpenAI 相容 API」。")
        XCTAssertEqual(message("xai-abcdef", .anthropic), "這把看起來是 xAI 的 key（xai- 開頭），現在選的是 Anthropic API。xAI 要選「OpenAI 相容 API」。")
    }

    /// 認不出的不提示（R173.2）：單純 sk- 開頭的 OpenAI 舊 key、很多相容服務都是
    func testUnknownKeysAreQuiet() {
        for provider in [LLMProvider.anthropic, .openai, .gemini, .openaiCompatible] {
            XCTAssertNil(message("sk-abcdef0123456789", provider, url: "https://api.groq.com/openai/v1"))
            XCTAssertNil(message("abcdef0123456789", provider, url: "https://api.groq.com/openai/v1"))
            XCTAssertNil(message("", provider))
            XCTAssertNil(message("   ", provider))
            // 大小寫要一樣
            XCTAssertNil(message("aizaSyabcdef", provider, url: "https://api.groq.com/openai/v1"))
            XCTAssertNil(message("SK-ANT-abcdef", provider, url: "https://api.groq.com/openai/v1"))
        }
    }

    func testSurroundingWhitespaceIsIgnored() {
        XCTAssertEqual(message("  sk-ant-api03-abcdef\n", .openai), "這把看起來是 Anthropic 的 key（sk-ant- 開頭），現在選的是 OpenAI API。")
        XCTAssertNil(message("\tsk-ant-api03-abcdef ", .anthropic))
    }

    /// 選「OpenAI 相容 API」：看網址（R173.3）
    func testCompatibleAPIChecksTheURL() {
        XCTAssertEqual(message("sk-proj-abcdef", .openaiCompatible, url: "https://api.groq.com/openai/v1"),
                       "這把看起來是 OpenAI 的 key（sk-proj- 開頭），網址卻是 Groq 的。")
        XCTAssertEqual(message("gsk_abcdef", .openaiCompatible, url: "https://openrouter.ai/api/v1/"),
                       "這把看起來是 Groq 的 key（gsk_ 開頭），網址卻是 OpenRouter 的。")
        XCTAssertEqual(message("sk-ant-abcdef", .openaiCompatible, url: "https://generativelanguage.googleapis.com/v1beta/openai/"),
                       "這把看起來是 Anthropic 的 key（sk-ant- 開頭），網址卻是 Gemini 的。")
        XCTAssertEqual(message("AIzaSyabcdef", .openaiCompatible, url: "HTTPS://API.X.AI/v1"),
                       "這把看起來是 Gemini 的 key（AIza 開頭），網址卻是 xAI 的。")
        // 同一家
        XCTAssertNil(message("gsk_abcdef", .openaiCompatible, url: "https://api.groq.com/openai/v1"))
        XCTAssertNil(message("sk-or-v1-abcdef", .openaiCompatible, url: "https://openrouter.ai/api/v1"))
        XCTAssertNil(message("sk-svcacct-abcdef", .openaiCompatible, url: "https://api.openai.com/v1"))
        XCTAssertNil(message("AIzaSyabcdef", .openaiCompatible, url: "https://generativelanguage.googleapis.com/v1beta/openai"))
        XCTAssertNil(message("sk-ant-abcdef", .openaiCompatible, url: "https://api.anthropic.com/v1/chat/completions"))
        // 沒填、格式不對、本機、認不出的服務
        for url in ["", "api.groq.com/openai/v1", "http://localhost:11434/v1", "http://127.0.0.1:1234/v1", "https://llm.example.com/v1",
                    "https://notgroq.com/v1", "https://max.ai/v1", "https://groq.com.example.org/v1"] {
            XCTAssertNil(message("sk-proj-abcdef", .openaiCompatible, url: url), url)
        }
    }

    func testToolsWithoutAKeyAreQuiet() {
        for provider in [LLMProvider.claude, .codex, .antigravity, .grok, .enterprise, .none] {
            XCTAssertNil(message("sk-ant-api03-abcdef", provider, url: "https://api.groq.com/openai/v1"))
        }
    }

    /// 提示裡只有表上的開頭，沒有 key 其餘的內容（R173.6）
    func testMessageNeverCarriesTheRestOfTheKey() throws {
        let secret = "Zq9SECRETzq9"
        for service in APIKeyHint.table {
            for provider in [LLMProvider.anthropic, .openai, .gemini, .openaiCompatible] {
                let text = message(service.prefix + secret, provider, url: "https://api.groq.com/openai/v1") ?? ""
                XCTAssertFalse(text.contains(secret), "\(service.prefix) \(provider)")
                XCTAssertFalse(text.contains("Zq9"), "\(service.prefix) \(provider)")
            }
        }
    }

    /// 換整理工具時留不留欄位裡的 key（R173.5）：換到這把 key 那一家才留
    func testKeepsTheTypedKeyOnlyForItsOwnTool() {
        XCTAssertTrue(APIKeyHint.keeps("sk-ant-api03-abcdef", for: .anthropic))
        XCTAssertFalse(APIKeyHint.keeps("sk-ant-api03-abcdef", for: .openai))
        XCTAssertFalse(APIKeyHint.keeps("sk-ant-api03-abcdef", for: .openaiCompatible))
        XCTAssertTrue(APIKeyHint.keeps(" sk-proj-abcdef ", for: .openai))
        XCTAssertTrue(APIKeyHint.keeps("AIzaSyabcdef", for: .gemini))
        XCTAssertTrue(APIKeyHint.keeps("gsk_abcdef", for: .openaiCompatible))
        XCTAssertTrue(APIKeyHint.keeps("sk-or-v1-abcdef", for: .openaiCompatible))
        XCTAssertFalse(APIKeyHint.keeps("gsk_abcdef", for: .openai))
        for provider in LLMProvider.allCases {
            XCTAssertFalse(APIKeyHint.keeps("sk-abcdef0123456789", for: provider), "認不出的照舊清掉")
            XCTAssertFalse(APIKeyHint.keeps("", for: provider))
        }
        XCTAssertFalse(APIKeyHint.keeps("sk-ant-api03-abcdef", for: .claude))
    }

    /// 表：前面的開頭不能蓋住後面的（`sk-` 排在 `sk-ant-` 前面就永遠對不到後面那一列）
    func testTableRowsDoNotShadowEachOther() {
        let table = APIKeyHint.table
        XCTAssertEqual(Set(table.map(\.prefix)).count, table.count)
        for (i, earlier) in table.enumerated() {
            for later in table[(i + 1)...] {
                XCTAssertFalse(later.prefix.hasPrefix(earlier.prefix), "\(earlier.prefix) 蓋住 \(later.prefix)")
            }
            XCTAssertFalse(earlier.prefix.isEmpty)
            // 同名的是同一家：整理工具、網域一樣
            for other in table where other.name == earlier.name {
                XCTAssertEqual(other.provider, earlier.provider)
                XCTAssertEqual(other.host, earlier.host)
            }
            // 每一家的網址都對得回自己
            XCTAssertEqual(APIKeyHint.service(ofURL: "https://api.\(earlier.host)/v1")?.name, earlier.name)
        }
    }
}
