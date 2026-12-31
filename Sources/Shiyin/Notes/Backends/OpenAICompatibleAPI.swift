import Foundation

/// OpenAI 相容 API（design §19.3、D24）：Groq、OpenRouter、Ollama、LM Studio 等。
/// 用 Chat Completions；模型不支援 json_schema 時退回 JSON 模式
struct OpenAICompatibleAPI: LLMBackend {
    static let baseURLKey = "openaiCompatibleBaseURL"
    /// 設定頁「常用」選單
    static let presets: [(name: String, url: String)] = [
        ("Groq", "https://api.groq.com/openai/v1"),
        ("OpenRouter", "https://openrouter.ai/api/v1"),
        ("NexRoute", "https://nexroute.run/v1"),
        ("Ollama", "http://localhost:11434/v1"),
        ("LM Studio", "http://localhost:1234/v1"),
    ]

    let model: String
    let baseURL: String
    /// 企業伺服器（design §36.3）：key 換成登入拿到的 access token、模型可以留空（伺服器用公司設定的預設模型）、錯誤訊息裡的名稱
    var key: (@MainActor () async throws -> String?)? = nil
    var requiresModel = true
    var name: String? = nil
    /// 企業伺服器自己擋下的（額度、暫停、格式）只顯示伺服器的訊息（R51.6）
    var plainServerErrors = false
    /// 拾音雲端：連線、伺服器的問題用中性的說法（R164、design §109.8）；公司的伺服器照舊
    private var cloudNeutral: Bool { plainServerErrors && EnterpriseServer.isCloud }
    /// 企業伺服器用不跟著轉址的連線（design §36.2、D126）
    var session: URLSession = .shared
    /// 每次送出時另外帶的標頭（拾音雲端的工作區，design §109.2）
    var extraHeaders: (@MainActor () -> [String: String])? = nil

    /// 設定裡的網址；DEBUG 建置可以用 llmurl 取代
    @MainActor
    static var savedBaseURL: String {
        LLMClient.apiBase(.openaiCompatible, UserDefaults.standard.string(forKey: baseURLKey) ?? "")
    }

    /// 整理過的網址：只接受 http、https；去掉結尾的「/」和使用者多貼的「/chat/completions」
    nonisolated static func normalized(_ text: String) -> URL? {
        var s = text.trimmingCharacters(in: .whitespacesAndNewlines)
        while s.hasSuffix("/") { s.removeLast() }
        if s.hasSuffix("/chat/completions") { s.removeLast("/chat/completions".count) }
        while s.hasSuffix("/") { s.removeLast() }
        guard let url = URL(string: s), let scheme = url.scheme?.lowercased(), ["http", "https"].contains(scheme),
              let host = url.host(percentEncoded: false), !host.isEmpty else { return nil }
        return url
    }

    /// 主機是這台 Mac：內容不會離開電腦（隱私說明用，design §19.3）
    static func isLocal(_ url: URL) -> Bool {
        let host = (url.host(percentEncoded: false) ?? "").lowercased().trimmingCharacters(in: CharacterSet(charactersIn: "[]"))
        return ["localhost", "127.0.0.1", "::1"].contains(host)
    }

    func generateJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                      onStart: (Subprocess) -> Void) async throws -> Data {
        try await run(system: system, prompt: prompt, format: format, images: images, onPartial: nil)
    }

    /// 邊產生邊顯示（design §136.2）：帶 stream，回應是 event-stream 時 choices[0].delta.content 接起來；
    /// 伺服器不支援串流、直接回 JSON 時照一般的回應讀。企業伺服器（EnterpriseAPI）在伺服器的 info 說支援時才用（R161.9）
    func streamJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                    onStart: (Subprocess) -> Void, onPartial: @escaping @Sendable (String) -> Void) async throws -> Data {
        try await run(system: system, prompt: prompt, format: format, images: images, onPartial: onPartial)
    }

    private func run(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                     onPartial: (@Sendable (String) -> Void)?) async throws -> Data {
        guard !baseURL.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            throw LLMError.notConfigured(String(localized: "還沒有填 OpenAI 相容 API 的網址，請到設定 → 整理工具填寫"))
        }
        guard let base = Self.normalized(baseURL) else {
            throw LLMError.notConfigured(String(localized: "OpenAI 相容 API 的網址不對，要以 http:// 或 https:// 開頭"))
        }
        guard !model.isEmpty || !requiresModel else {
            throw LLMError.notConfigured(String(localized: "還沒有填 OpenAI 相容 API 的模型名稱，請到設定 → 整理工具填寫"))
        }
        let provider = name ?? base.host(percentEncoded: false) ?? "OpenAI 相容 API"   // l10n-skip
        let schema = try JSONSerialization.jsonObject(with: Data(format.schema.utf8))
        let strict: [String: Any] = ["type": "json_schema",
                                     "json_schema": ["name": format.toolName, "schema": schema, "strict": true]]
        var completion = try await complete(base, provider: provider, system: system, prompt: prompt, images: images, responseFormat: strict,
                                            onPartial: onPartial)
        var rejected: APIRequest.Response?
        if case .response(let first) = completion, Self.mayRejectSchema(first) {
            // 可能是模型不支援 json_schema：改用 JSON 模式，schema 放進系統提示詞（D24）
            rejected = first
            let fallback = system + "\n\nRespond with only a JSON object that matches this JSON schema, with no other text:\n"  // l10n-skip
                + format.schema
            completion = try await complete(base, provider: provider, system: fallback, prompt: prompt, images: images,
                                            responseFormat: ["type": "json_object"], onPartial: onPartial)
        }
        let response: APIRequest.Response
        switch completion {
        case .response(let r): response = r
        case .streamed(let text, let finish):
            if finish == "length" { throw LLMError.failed(String(localized: "回應不完整（可能超過長度上限）"), cause: .incomplete) }
            guard !text.isEmpty else {
                throw LLMError.badOutput(String(localized: "回應裡沒有文字（status：\(finish ?? String(localized: "未知"))）"))
            }
            let json = Self.extractJSON(text)
            guard (try? JSONSerialization.jsonObject(with: Data(json.utf8))) is [String: Any] else {
                throw LLMError.badOutput(String(localized: "回應不是 JSON。") + (cloudNeutral ? "" : LLMProvider.openaiCompatible.badOutputHint))
            }
            return Data(json.utf8)
        }
        guard response.status == 200 else {
            // 伺服器帶 kind 的訊息照用（拾音雲端那邊也是中性的說法）
            if plainServerErrors, let error = APIRequest.serverError(response) { throw error }
            // 拾音雲端沒有 kind 的錯誤（經過的代理、Cloudflare 回的）：中性的說法，不帶 HTTP 代碼和原文（R164）。
            // 沒有 kind 的 401、403 是路上擋下的，不是登入失效（D299）
            if cloudNeutral {
                log.info("cloud llm request failed: HTTP \(response.status, privacy: .public)")
                switch response.status {
                case 429: throw LLMError.limited(EnterpriseServer.cloudBusy)
                default: throw LLMError.failed(EnterpriseServer.cloudFallback(response.status), cause: .http(response.status))
                }
            }
            if plainServerErrors, [401, 403].contains(response.status) {
                throw LLMError.failed(String(localized: "企業伺服器回傳錯誤（HTTP \(response.status)）"), cause: .http(response.status))
            }
            if response.status == 400, !plainServerErrors, await rejectsKey(base) { throw APIRequest.error(response, provider: provider, keyRejected: true) }
            // 兩種 JSON 格式都被拒絕：第一次的才是平常會看到的原因（LM Studio 不收 json_object，第二次的訊息只說這個），第二次的附在後面
            if let rejected, Self.mayRejectSchema(response), rejected.message != response.message {
                let again = String(localized: "改用一般的 JSON 格式再試也不行：\(response.message)")
                throw APIRequest.error(rejected, provider: provider, note: again)
            }
            throw APIRequest.error(response, provider: provider)
        }
        let choice = (response.object["choices"] as? [[String: Any]])?.first
        let finish = choice?["finish_reason"] as? String
        if finish == "length" { throw LLMError.failed(String(localized: "回應不完整（可能超過長度上限）"), cause: .incomplete) }
        guard let text = (choice?["message"] as? [String: Any])?["content"] as? String, !text.isEmpty else {
            throw LLMError.badOutput(String(localized: "回應裡沒有文字（status：\(finish ?? String(localized: "未知"))）"))
        }
        let json = Self.extractJSON(text)
        guard (try? JSONSerialization.jsonObject(with: Data(json.utf8))) is [String: Any] else {
            throw LLMError.badOutput(String(localized: "回應不是 JSON。") + (cloudNeutral ? "" : LLMProvider.openaiCompatible.badOutputHint))
        }
        return Data(json.utf8)
    }

    /// 問模型清單：不帶內容、不花額度。有存 key 卻讀不到（macOS 沒允許）時是 nil，不送出：不帶 key 送出只會換來看不懂的錯誤（design §22.1）
    private func modelsRequest(_ base: URL) async -> URLRequest? {
        var request = URLRequest(url: base.appendingPathComponent("models"), timeoutInterval: 15)
        let key: String?
        do { key = try await currentKey() } catch { return nil }
        if let key, !key.isEmpty {
            request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        }
        return request
    }

    /// 有些服務（xAI、Gemini 的相容網址）key 錯誤是 400、代號只說「參數不對」，看不出是哪個參數。再問一次模型清單：
    /// 那個請求除了 key 沒有別的參數，還是說參數不對就是 key（design §149.3）
    private func rejectsKey(_ base: URL) async -> Bool {
        guard let request = await modelsRequest(base), let (data, response) = try? await session.data(for: request),
              let status = (response as? HTTPURLResponse)?.statusCode, status == 400 else { return false }
        return !APIRequest.parse(data, status: status).codes.isDisjoint(with: ["INVALID_ARGUMENT", "invalid-argument"])
    }

    func listModels() async -> [String] {
        guard let base = Self.normalized(baseURL), let request = await modelsRequest(base),
              let (data, _) = try? await session.data(for: request),
              let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let list = object["data"] as? [[String: Any]] else { return [] }
        return list.compactMap { $0["id"] as? String }.sorted()
    }

    private enum Completion {
        case response(APIRequest.Response)
        /// event-stream 接起來的內容和最後的 finish_reason
        case streamed(String, finish: String?)
    }

    private func complete(_ base: URL, provider: String, system: String, prompt: String, images: [LLMImage],
                          responseFormat: [String: Any], onPartial: (@Sendable (String) -> Void)?) async throws -> Completion {
        // 會議中的畫面（design §83.5）：提示詞，再來每張的說明和圖片（data URL）
        var content: [[String: Any]] = [["type": "text", "text": prompt]]
        for image in images {
            content.append(["type": "text", "text": image.label])
            content.append(["type": "image_url", "image_url": ["url": "data:image/jpeg;base64," + image.jpeg.base64EncodedString()]])
        }
        var body: [String: Any] = [
            "model": model,
            "messages": [["role": "system", "content": system], ["role": "user", "content": images.isEmpty ? prompt as Any : content]],
            "response_format": responseFormat,
        ]
        if onPartial != nil { body["stream"] = true }
        var request = URLRequest(url: base.appendingPathComponent("chat/completions"), timeoutInterval: LLMClient.timeout)
        request.httpMethod = "POST"
        if let key = try await currentKey(), !key.isEmpty {
            request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        }
        if self.key != nil { EnterpriseServer.addLanguage(&request) }
        if let extraHeaders { for (name, value) in await extraHeaders() { request.setValue(value, forHTTPHeaderField: name) } }
        request.setValue("application/json", forHTTPHeaderField: "content-type")
        request.httpBody = try JSONSerialization.data(withJSONObject: body)
        do {
            guard let onPartial else {
                return .response(try await APIRequest.fetch(request, provider: provider, session: session, busyRetries: plainServerErrors ? 1 : nil))
            }
            return try await stream(request, provider: provider, onPartial: onPartial)
        } catch LLMError.unreachable(let detail) where cloudNeutral {
            // 拾音雲端連不上：中性的說法，系統的錯誤只進 log（R164）
            log.info("cloud llm request unreachable: \(detail, privacy: .public)")
            throw LLMError.unreachable(EnterpriseServer.cloudBusy)
        }
    }

    private func stream(_ request: URLRequest, provider: String, onPartial: @escaping @Sendable (String) -> Void) async throws -> Completion {
        var text = "", finish: String?
        let result = try await APIRequest.stream(request, provider: provider, session: session, allowErrors: true,
                                                 busyRetries: plainServerErrors ? 1 : nil) { line in
            guard line != "[DONE]", let chunk = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any] else { return }
            if let error = chunk["error"] as? [String: Any] {
                // 公司的伺服器、拾音雲端自己的錯誤（有 kind，design §36.2）：只顯示伺服器的訊息（R51.6）
                if plainServerErrors, error["kind"] is String, let message = error["message"] as? String, !message.isEmpty {
                    throw LLMError.failed(message, cause: .httpOther)
                }
                // 拾音雲端沒有 kind 的錯誤事件：中性的說法（R164）
                if cloudNeutral { throw LLMError.failed(EnterpriseServer.cloudBusy, cause: .httpOther) }
                throw LLMError.failed(String(localized: "\(provider) 回傳錯誤：\(error["message"] as? String ?? line)"), cause: .httpOther)
            }
            guard let choice = (chunk["choices"] as? [[String: Any]])?.first else { return }
            if let more = (choice["delta"] as? [String: Any])?["content"] as? String, !more.isEmpty {
                text += more
                onPartial(text)
            }
            if let reason = choice["finish_reason"] as? String { finish = reason }
        }
        switch result {
        case .streamed: return .streamed(text, finish: finish)
        case .response(let response): return .response(response)
        }
    }

    private func currentKey() async throws -> String? {
        if let key { return try await key() }
        return try Keychain.read("openaiCompatible")
    }

    /// 400、422：可能是模型不支援 JSON schema，不看訊息，改成 JSON 模式再送一次就知道（design §149.3）。
    /// 公司的伺服器、拾音雲端自己的錯誤（有 kind）是它的答覆，不再送
    static func mayRejectSchema(_ response: APIRequest.Response) -> Bool {
        (response.status == 400 || response.status == 422) && !APIRequest.hasServerKind(response)
    }

    /// 模型在 JSON 前後加了說明或 ```json 圍欄時，取第一個「{」到最後一個「}」
    static func extractJSON(_ text: String) -> String {
        guard let start = text.firstIndex(of: "{"), let end = text.lastIndex(of: "}"), start < end else { return text }
        return String(text[start...end])
    }
}
