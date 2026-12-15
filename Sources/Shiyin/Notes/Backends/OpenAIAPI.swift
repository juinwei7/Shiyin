import Foundation

/// OpenAI API（design §8.4）：Responses API，text.format 用 strict json_schema
struct OpenAIAPI: LLMBackend {
    let model: String

    private var base: String { LLMClient.apiBase(.openai, "https://api.openai.com") }

    func generateJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                      onStart: (Subprocess) -> Void) async throws -> Data {
        let request = try makeRequest(system: system, prompt: prompt, format: format, images: images, stream: false)
        return try Self.outputText(try await APIRequest.send(request, provider: "OpenAI"))
    }

    /// 邊產生邊顯示（design §136.2）：response.output_text.delta 一小段一小段接起來
    func streamJSON(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage],
                    onStart: (Subprocess) -> Void, onPartial: @escaping @Sendable (String) -> Void) async throws -> Data {
        let request = try makeRequest(system: system, prompt: prompt, format: format, images: images, stream: true)
        var text = "", status: String?
        let result = try await APIRequest.stream(request, provider: "OpenAI") { line in
            guard let event = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any] else { return }
            switch event["type"] as? String {
            case "response.output_text.delta":
                if let more = event["delta"] as? String, !more.isEmpty {
                    text += more
                    onPartial(text)
                }
            case "response.completed":
                status = "completed"
            case "response.incomplete":
                throw LLMError.failed(String(localized: "回應不完整（可能超過長度上限）"), cause: .incomplete)
            case "response.failed", "error":
                let error = ((event["response"] as? [String: Any])?["error"] as? [String: Any]) ?? (event["error"] as? [String: Any])
                let message = error?["message"] as? String ?? event["message"] as? String ?? line
                throw LLMError.failed(String(localized: "OpenAI 回傳錯誤：\(message)"), cause: .httpOther)
            default:
                break
            }
        }
        if case .response(let response) = result { return try Self.outputText(response.object) }
        guard !text.isEmpty else { throw LLMError.badOutput(String(localized: "回應裡沒有文字（status：\(status ?? String(localized: "未知"))）")) }
        return Data(text.utf8)
    }

    private func makeRequest(system: String, prompt: String, format: LLMClient.OutputFormat, images: [LLMImage], stream: Bool) throws -> URLRequest {
        guard let key = try Keychain.read("openai"), !key.isEmpty else { throw LLMError.missingKey("OpenAI") }
        let schemaObject = try JSONSerialization.jsonObject(with: Data(format.schema.utf8))
        var body: [String: Any] = [
            "model": model,
            "instructions": system,
            "input": images.isEmpty ? prompt as Any : Self.input(prompt, images: images),
            "text": ["format": ["type": "json_schema", "name": format.toolName, "schema": schemaObject, "strict": true]],
        ]
        if stream { body["stream"] = true }
        var request = URLRequest(url: URL(string: base + "/v1/responses")!, timeoutInterval: LLMClient.timeout)
        request.httpMethod = "POST"
        request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        request.setValue("application/json", forHTTPHeaderField: "content-type")
        request.httpBody = try JSONSerialization.data(withJSONObject: body)
        return request
    }

    private static func outputText(_ object: [String: Any]) throws -> Data {
        let outputs = object["output"] as? [[String: Any]] ?? []
        let text = outputs.flatMap { ($0["content"] as? [[String: Any]]) ?? [] }
            .first { $0["type"] as? String == "output_text" }?["text"] as? String
        guard let text else { throw LLMError.badOutput(String(localized: "回應裡沒有文字（status：\(object["status"] as? String ?? String(localized: "未知"))）")) }
        return Data(text.utf8)
    }

    func listModels() async -> [String] {
        guard let key = Keychain.get("openai") else { return [] }
        var request = URLRequest(url: URL(string: base + "/v1/models")!)
        request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        guard let (data, _) = try? await URLSession.shared.data(for: request),
              let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let list = object["data"] as? [[String: Any]] else { return [] }
        let ids = list.compactMap { $0["id"] as? String }
        return ids.filter { $0.hasPrefix("gpt-") || $0.hasPrefix("o") }.sorted(by: >)
    }

    /// 提示詞，再來每張畫面的說明和圖片（design §83.5）
    static func input(_ prompt: String, images: [LLMImage]) -> [[String: Any]] {
        var content: [[String: Any]] = [["type": "input_text", "text": prompt]]
        for image in images {
            content.append(["type": "input_text", "text": image.label])
            content.append(["type": "input_image", "image_url": "data:image/jpeg;base64," + image.jpeg.base64EncodedString()])
        }
        return [["role": "user", "content": content]]
    }
}
