import Foundation

/// Anthropic API（design §8.4）：強制呼叫一個 tool，input_schema 就是要的格式
struct AnthropicAPI: LLMBackend {
    let model: String

    private var base: String { LLMClient.apiBase(.anthropic, "https://api.anthropic.com") }

    func generateJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                      onStart: (Subprocess) -> Void) async throws -> Data {
        let request = try makeRequest(system: system, prompt: prompt, format: format, images: images, stream: false)
        let object = try await APIRequest.send(request, provider: "Anthropic")
        guard let content = object["content"] as? [[String: Any]],
              let input = content.first(where: { $0["type"] as? String == "tool_use" })?["input"] else {
            throw LLMError.badOutput(String(localized: "回應裡沒有會議紀錄（stop_reason：\(object["stop_reason"] as? String ?? String(localized: "未知"))）"))
        }
        return try JSONSerialization.data(withJSONObject: input)
    }

    /// 邊產生邊顯示（design §136.2）：stream 的事件裡，工具輸入的 JSON 一小段一小段在 input_json_delta
    func streamJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                    onStart: (Subprocess) -> Void, onPartial: @escaping @Sendable (String) -> Void) async throws -> Data {
        let request = try makeRequest(system: system, prompt: prompt, format: format, images: images, stream: true)
        var text = "", stopReason: String?
        let result = try await APIRequest.stream(request, provider: "Anthropic") { line in
            guard let event = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any] else { return }
            switch event["type"] as? String {
            case "content_block_start":
                if (event["content_block"] as? [String: Any])?["type"] as? String == "tool_use" { text = "" }
            case "content_block_delta":
                if let delta = event["delta"] as? [String: Any], delta["type"] as? String == "input_json_delta",
                   let more = delta["partial_json"] as? String, !more.isEmpty {
                    text += more
                    onPartial(text)
                }
            case "message_delta":
                stopReason = (event["delta"] as? [String: Any])?["stop_reason"] as? String ?? stopReason
            case "error":
                let error = event["error"] as? [String: Any]
                let message = error?["message"] as? String ?? line
                throw LLMError.failed(String(localized: "Anthropic 回傳錯誤：\(message)"),
                                      cause: error?["type"] as? String == "overloaded_error" ? .http529 : .httpOther)
            default:
                break
            }
        }
        if case .response(let response) = result {
            // 不是串流（不會發生在 Anthropic；保險起見照一般的回應讀）
            guard let content = response.object["content"] as? [[String: Any]],
                  let input = content.first(where: { $0["type"] as? String == "tool_use" })?["input"] else {
                throw LLMError.badOutput(String(localized: "回應裡沒有會議紀錄（stop_reason：\(response.object["stop_reason"] as? String ?? String(localized: "未知"))）"))
            }
            return try JSONSerialization.data(withJSONObject: input)
        }
        if stopReason == "max_tokens" { throw LLMError.failed(String(localized: "回應不完整（可能超過長度上限）"), cause: .incomplete) }
        guard !text.isEmpty, (try? JSONSerialization.jsonObject(with: Data(text.utf8))) is [String: Any] else {
            throw LLMError.badOutput(String(localized: "回應裡沒有會議紀錄（stop_reason：\(stopReason ?? String(localized: "未知"))）"))
        }
        return Data(text.utf8)
    }

    private func makeRequest(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage], stream: Bool) throws -> URLRequest {
        guard let key = try Keychain.read("anthropic"), !key.isEmpty else { throw LLMError.missingKey("Anthropic") }
        let schema = try JSONSerialization.jsonObject(with: Data(format.schema.utf8))
        var body: [String: Any] = [
            "model": model,
            "max_tokens": 16_000,
            "system": system,
            "messages": [["role": "user", "content": images.isEmpty ? prompt as Any : Self.content(prompt, images: images)]],
            "tools": [["name": format.toolName, "description": format.toolDescription, "input_schema": schema]],
            "tool_choice": ["type": "tool", "name": format.toolName],
        ]
        if stream { body["stream"] = true }
        var request = URLRequest(url: URL(string: base + "/v1/messages")!, timeoutInterval: LLMClient.timeout)
        request.httpMethod = "POST"
        request.setValue(key, forHTTPHeaderField: "x-api-key")
        request.setValue("2023-06-01", forHTTPHeaderField: "anthropic-version")
        request.setValue("application/json", forHTTPHeaderField: "content-type")
        request.httpBody = try JSONSerialization.data(withJSONObject: body)
        return request
    }

    /// 提示詞，再來每張畫面的說明和圖片（design §83.5）
    static func content(_ prompt: String, images: [LLMImage]) -> [[String: Any]] {
        var content: [[String: Any]] = [["type": "text", "text": prompt]]
        for image in images {
            content.append(["type": "text", "text": image.label])
            content.append(["type": "image", "source": ["type": "base64", "media_type": "image/jpeg", "data": image.jpeg.base64EncodedString()]])
        }
        return content
    }

    func listModels() async -> [String] {
        guard let key = Keychain.get("anthropic") else { return [] }
        var request = URLRequest(url: URL(string: base + "/v1/models?limit=100")!)
        request.setValue(key, forHTTPHeaderField: "x-api-key")
        request.setValue("2023-06-01", forHTTPHeaderField: "anthropic-version")
        guard let (data, _) = try? await URLSession.shared.data(for: request),
              let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let list = object["data"] as? [[String: Any]] else { return [] }
        return list.compactMap { $0["id"] as? String }
    }
}
