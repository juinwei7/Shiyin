import Foundation

/// 貼上的 API key 是不是貼錯家（R173、design §145）。
/// 只看 key 開頭的幾個字，在這台電腦上判斷：不送出、不寫 log；提示裡只有表上的開頭，沒有 key 其餘的內容。
enum APIKeyHint {
    /// 認得的一家。`provider` 是 nil：拾音沒有它自己的選項，只能用「OpenAI 相容 API」接；
    /// `host` 是它的 API 的網域（選「OpenAI 相容 API」時拿來對網址，R173.3）
    struct Service: Equatable {
        let prefix: String
        let name: String
        let provider: LLMProvider?
        let host: String

        /// 這把 key 該存在哪個整理工具
        var home: LLMProvider { provider ?? .openaiCompatible }
    }

    /// 開頭 → 哪一家。只列開頭夠特別、不會跟別家撞的；認不出的不提示（各家的格式會變，認不出不代表錯，R173.2）。
    /// 單純 `sk-` 開頭的不列：OpenAI 的舊 key 和很多相容服務都是。Windows 的測試拿這張表比對（`ApiKeyHintTests`），每一列寫成一行
    static let table: [Service] = [
        Service(prefix: "sk-ant-", name: "Anthropic", provider: .anthropic, host: "anthropic.com"),
        Service(prefix: "sk-proj-", name: "OpenAI", provider: .openai, host: "openai.com"),
        Service(prefix: "sk-svcacct-", name: "OpenAI", provider: .openai, host: "openai.com"),
        Service(prefix: "sk-admin-", name: "OpenAI", provider: .openai, host: "openai.com"),
        Service(prefix: "sk-or-", name: "OpenRouter", provider: nil, host: "openrouter.ai"),
        Service(prefix: "AIza", name: "Gemini", provider: .gemini, host: "generativelanguage.googleapis.com"),
        Service(prefix: "gsk_", name: "Groq", provider: nil, host: "groq.com"),
        Service(prefix: "xai-", name: "xAI", provider: nil, host: "x.ai"),
    ]

    /// 這把 key 是哪一家的；認不出是 nil。大小寫要一樣（`AIza`）
    static func service(ofKey key: String) -> Service? {
        let trimmed = key.trimmingCharacters(in: .whitespacesAndNewlines)
        return table.first { trimmed.hasPrefix($0.prefix) }
    }

    /// 網址是哪一家的；沒填、格式不對、本機、認不出是 nil
    static func service(ofURL baseURL: String) -> Service? {
        guard let host = OpenAICompatibleAPI.normalized(baseURL)?.host(percentEncoded: false)?.lowercased() else { return nil }
        return table.first { host == $0.host || host.hasSuffix("." + $0.host) }
    }

    enum Mismatch: Equatable {
        /// key 是別家的（R173.1、R173.4）
        case tool(key: Service, selected: LLMProvider)
        /// 選「OpenAI 相容 API」：key 是一家的、網址是另一家的（R173.3）
        case url(key: Service, url: Service)
    }

    static func mismatch(key: String, provider: LLMProvider, baseURL: String) -> Mismatch? {
        guard let service = service(ofKey: key) else { return nil }
        switch provider {
        case .anthropic, .openai, .gemini:
            return service.provider == provider ? nil : .tool(key: service, selected: provider)
        case .openaiCompatible:
            guard let target = self.service(ofURL: baseURL), target.name != service.name else { return nil }
            return .url(key: service, url: target)
        case .claude, .codex, .antigravity, .grok, .enterprise, .none:
            return nil
        }
    }

    /// 欄位下面的提示；沒有問題是 nil
    static func message(key: String, provider: LLMProvider, baseURL: String) -> String? {
        switch mismatch(key: key, provider: provider, baseURL: baseURL) {
        case nil:
            return nil
        case .tool(let service, let selected)?:
            return service.provider == nil
                ? String(localized: "這把看起來是 \(service.name) 的 key（\(service.prefix) 開頭），現在選的是 \(selected.label)。\(service.name) 要選「OpenAI 相容 API」。")
                : String(localized: "這把看起來是 \(service.name) 的 key（\(service.prefix) 開頭），現在選的是 \(selected.label)。")
        case .url(let service, let target)?:
            return String(localized: "這把看起來是 \(service.name) 的 key（\(service.prefix) 開頭），網址卻是 \(target.name) 的。")
        }
    }

    /// 換整理工具時，欄位裡還沒存的 key 要不要留著（R173.5）：換到這把 key 那一家才留，其他照舊清掉
    static func keeps(_ key: String, for provider: LLMProvider) -> Bool {
        service(ofKey: key)?.home == provider
    }
}
