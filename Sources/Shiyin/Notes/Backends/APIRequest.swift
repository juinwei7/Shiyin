import Foundation

/// API 整理工具共用的 HTTP 送出與錯誤處理（design §8.4、§19.1）
@MainActor
enum APIRequest {
    struct Response {
        let status: Int
        let object: [String: Any]
        /// 錯誤回應裡的訊息；沒有的話是回應開頭的原文。只給使用者看，不拿來判斷（R180）
        let message: String
        /// 錯誤的代號（design §149.3）：error 的 code、type、status，和 details 裡的 reason
        var codes: Set<String> = []
        /// 伺服器在回應裡說幾秒後再試（Google 的 details[].retryDelay）
        var retryDelay: Double?
        /// 滿的是一天的用量（Google 的 details[].violations[].quotaId）：等一下不會好，retryDelay 這時也不準
        var dailyLimit = false
    }

    /// 送出請求，HTTP 狀態不是 200 時丟出看得懂的錯誤
    static func send(_ request: URLRequest, provider: String) async throws -> [String: Any] {
        let response = try await fetch(request, provider: provider)
        guard response.status == 200 else { throw error(response, provider: provider) }
        return response.object
    }

    /// 一次請求要不要重試、等幾秒（design §21.14、§125.3）：fetch、stream 共用，規則只寫在這裡。
    /// 網路暫時出錯重試一次；伺服器忙（429、5xx、529）最多重試 3 次，等得越來越久，伺服器說要等更久時照它的（最多 60 秒）
    struct Retry {
        /// 伺服器說要等更久時，一次最多照它等幾秒
        private static let longestWait: Double = 60
        /// log 裡的名字：request、stream
        let label: String
        private let busyLimit: Int
        private var networkRetried = false
        private var busyRetries = 0

        @MainActor init(_ label: String, busyRetries limit: Int?) {
            self.label = label
            busyLimit = min(limit ?? retryDelays.count, retryDelays.count)
        }

        /// 連線出錯：等幾秒再送；nil 是不重試
        @MainActor mutating func delay(after error: Error) -> Double? {
            guard !networkRetried, let code = (error as? URLError)?.code, retryableErrors.contains(code) else { return nil }
            networkRetried = true
            let label = label
            log.info("API \(label, privacy: .public) retry after network error \((error as NSError).code)")
            return networkRetryDelay
        }

        /// 伺服器的答覆：等幾秒再送；nil 是照這個答覆處理。
        /// 429 是帳戶沒有額度、一天的用量用完時，等一下不會好，不重試；伺服器自己的錯誤（有 kind，例如額度用完）是它的答覆，也不重試
        @MainActor mutating func delay(after response: Response, retryAfter: String?) -> Double? {
            guard busyRetries < busyLimit, retryableStatuses.contains(response.status), !isNoCredit(response), !response.dailyLimit,
                  !hasServerKind(response) else { return nil }
            let asked = max(Double(retryAfter ?? "") ?? 0, response.retryDelay ?? 0)
            // 用太多，而且它說要等的時間比三次加起來還久：一定等不到，直接回失敗
            if response.status == 429 && asked > 3 * Self.longestWait { return nil }
            let wait = max(retryDelays[busyRetries], min(Self.longestWait, asked))
            busyRetries += 1
            let (label, count) = (label, busyRetries)
            log.info("API \(label, privacy: .public) retry \(count) after HTTP \(response.status), wait \(Int(wait))s")
            return wait
        }
    }

    /// 連線、讀資料時丟出來的錯誤：取消是 CancellationError，其他是連不到
    private static func connectionError(_ error: Error, provider: String) -> Error {
        if Task.isCancelled || error is CancellationError || (error as? URLError)?.code == .cancelled { return CancellationError() }
        return LLMError.unreachable(String(localized: "連不到 \(provider)：\(error.localizedDescription)"))
    }

    /// 送出請求，不檢查 HTTP 狀態（OpenAI 相容 API 要看錯誤內容決定要不要退回 JSON 模式）。
    /// 網路暫時出錯時自動重試一次（design §21.14、R20.5）；伺服器忙（429、5xx、529）最多重試 3 次，等得越來越久（R150、design §125.3）。
    /// 取消（Task 被取消）時丟出 CancellationError。session：企業伺服器用不跟著轉址的那一個（design §36.2、D126）。
    /// busyRetries：伺服器忙最多重試幾次；公司的伺服器、拾音雲端只重試一次（它們自己會重試上游的模型，app 再多送會重跑長的整理、多扣用量）
    static func fetch(_ request: URLRequest, provider: String, session: URLSession = .shared,
                      busyRetries maxBusyRetries: Int? = nil) async throws -> Response {
        var retry = Retry("request", busyRetries: maxBusyRetries)
        while true {
            let (data, response): (Data, URLResponse)
            do { (data, response) = try await session.data(for: request) }
            catch {
                let failure = connectionError(error, provider: provider)
                guard !(failure is CancellationError), let wait = retry.delay(after: error) else { throw failure }
                try await Task.sleep(for: .seconds(wait))
                continue
            }
            let http = response as? HTTPURLResponse
            let result = parse(data, status: http?.statusCode ?? 0)
            guard let wait = retry.delay(after: result, retryAfter: http?.value(forHTTPHeaderField: "retry-after")) else { return result }
            try await Task.sleep(for: .seconds(wait))
        }
    }

    enum StreamResult {
        /// 回應是 event-stream，每一行 data 都交給 onData 了
        case streamed
        /// 不是 event-stream（伺服器不支援串流，直接回 JSON），或呼叫的人要自己看的錯誤（allowErrors）
        case response(Response)
    }

    /// 送出要串流的請求（design §136.2）：HTTP 200 而且是 text/event-stream 時，一行一行把 `data:` 後面的字交給 onData（`[DONE]` 也交）。
    /// 不是 200 時照 fetch 的規則重試，最後丟同樣的錯誤（allowErrors 時回 .response 給呼叫的人看）；200 但不是 event-stream 時讀完、回 .response。
    /// 還沒收到任何資料前的網路錯誤照 fetch 重試一次，收到之後斷線丟 unreachable；取消丟 CancellationError。
    /// busyRetries 同 fetch：公司的伺服器、拾音雲端只重試一次（R150，伺服器那邊重跑會多扣用量）
    static func stream(_ request: URLRequest, provider: String, session: URLSession = .shared, allowErrors: Bool = false,
                       busyRetries maxBusyRetries: Int? = nil, onData: (String) throws -> Void) async throws -> StreamResult {
        var retry = Retry("stream", busyRetries: maxBusyRetries)
        while true {
            let bytes: URLSession.AsyncBytes, response: URLResponse
            do { (bytes, response) = try await session.bytes(for: request) }
            catch {
                let failure = connectionError(error, provider: provider)
                guard !(failure is CancellationError), let wait = retry.delay(after: error) else { throw failure }
                try await Task.sleep(for: .seconds(wait))
                continue
            }
            let http = response as? HTTPURLResponse
            let status = http?.statusCode ?? 0
            let eventStream = (http?.value(forHTTPHeaderField: "content-type") ?? "").lowercased().contains("text/event-stream")
            if status == 200 && eventStream {
                do {
                    for try await line in bytes.lines {
                        guard line.hasPrefix("data:") else { continue }
                        let payload = String(line.dropFirst(5)).trimmingCharacters(in: .whitespaces)
                        try onData(payload)
                        // OpenAI 相容的結束記號：交出去之後就結束，不等連線關掉（伺服器、proxy 沒關好連線時不會一直等到逾時）
                        if payload == "[DONE]" { break }
                    }
                } catch let error as LLMError {
                    throw error
                } catch {
                    throw connectionError(error, provider: provider)
                }
                return .streamed
            }
            // 不是串流：讀完整個回應，照 fetch 的規則處理
            var data = Data()
            do { for try await byte in bytes { data.append(byte) } }
            catch { throw connectionError(error, provider: provider) }
            let result = parse(data, status: status)
            if let wait = retry.delay(after: result, retryAfter: http?.value(forHTTPHeaderField: "retry-after")) {
                try await Task.sleep(for: .seconds(wait))
                continue
            }
            if result.status != 200 && !allowErrors { throw error(result, provider: provider) }
            return .response(result)
        }
    }

    /// 伺服器忙時第幾次重試前等幾秒（R150.1）；測試改成 0
    static var retryDelays: [Double] = [5, 15, 30]
    static var networkRetryDelay: Double = 5
    /// 529：Anthropic 的伺服器過載（R150.2）
    private static let retryableStatuses: Set<Int> = [429, 500, 502, 503, 504, 529]
    private static let retryableErrors = NetworkStatus.unreachableCodes

    static func parse(_ data: Data, status: Int) -> Response {
        let parsed = try? JSONSerialization.jsonObject(with: data)
        let object = parsed as? [String: Any] ?? [:]
        // Gemini 的 Interactions API 把錯誤包在陣列裡：[{"error": {...}}]（design §19.2）
        let errorObject = (object["error"] ?? (parsed as? [[String: Any]])?.first?["error"]) as? [String: Any]
        let message = (errorObject?["message"] as? String) ?? String(decoding: data.prefix(300), as: UTF8.self)
        let details = errorObject?["details"] as? [[String: Any]] ?? []
        // xAI 的代號在最外層：{"code": "invalid-argument", "error": "一句話"}（design §149.3）
        let codes = ["code", "type", "status"].compactMap { (errorObject ?? object)[$0] as? String } + details.compactMap { $0["reason"] as? String }
        // Google 的 QuotaFailure：滿的是哪一種額度，例如 GenerateRequestsPerDayPerProjectPerModel-FreeTier
        let quotas = details.flatMap { $0["violations"] as? [[String: Any]] ?? [] }.compactMap { $0["quotaId"] as? String }
        // 「34s」「34.07s」
        let delay = details.compactMap { ($0["retryDelay"] as? String).flatMap { $0.hasSuffix("s") ? Double($0.dropLast()) : nil } }.max()
        return Response(status: status, object: object, message: message, codes: Set(codes), retryDelay: delay,
                        dailyLimit: quotas.contains { $0.contains("PerDay") })
    }

    /// 公司的伺服器、拾音雲端自己的錯誤（design §36.2 的 `{"error": {"kind", …}}`）：只看有沒有，不做 serverError 的處理
    static func hasServerKind(_ response: Response) -> Bool {
        (response.object["error"] as? [String: Any])?["kind"] is String
    }

    /// 帳戶沒有額度（要加值，等多久都不會好）：HTTP 402、OpenAI 的 insufficient_quota、Anthropic 的 billing_error。
    /// Gemini 一分鐘用太多是 429 RESOURCE_EXHAUSTED，等一下就好，不算
    private static func isNoCredit(_ response: Response) -> Bool {
        response.status == 402 || !response.codes.isDisjoint(with: ["insufficient_quota", "billing_error"])
    }

    /// 企業伺服器自己的錯誤（design §36.2 的 `{"error": {"kind", "message"}}`）：只用伺服器的訊息（R51.6）；
    /// 轉送的模型回的錯誤沒有 kind，回傳 nil 照一般的寫法
    static func serverError(_ response: Response) -> LLMError? {
        guard let error = response.object["error"] as? [String: Any], error["kind"] is String,
              let message = error["message"] as? String, !message.isEmpty else { return nil }
        // 雲端的額度用完（design §109.4）：自己組字（用了多少、哪天重算），不是 key 的問題
        if error["kind"] as? String == "quota_exceeded" { return LLMError.quota(EnterpriseServer.Quota.parse(error).text) }
        // 不再是那個工作區的成員（design §109.2）：清掉選的工作區，EnterpriseAPI 收到 rejected 會再送一次
        if error["kind"] as? String == "workspace_forbidden" {
            EnterpriseServer.loginDefaults.removeObject(forKey: CloudService.workspaceKey)
            return LLMError.rejected(message)
        }
        switch response.status {
        case 401, 403: return LLMError.rejected(message)
        case 429: return LLMError.limited(message)
        default: return LLMError.failed(message, cause: .http(response.status))
        }
    }

    /// note：接在後面另起一行的說明；keyRejected：呼叫的人已經確定是 key 的問題（回 400、代號只說參數不對的服務）
    static func error(_ response: Response, provider: String, note: String? = nil, keyRejected: Bool = false) -> LLMError {
        let status = response.status
        // Gemini 的 key 錯誤是 HTTP 400，代號 API_KEY_INVALID
        let keyProblem = keyRejected || status == 401 || response.codes.contains("API_KEY_INVALID")
        // 額度用完（等多久都不會好，要加值）和短時間內用太多是兩件事
        let noCredit = isNoCredit(response)
        let hint = keyProblem ? String(localized: "（API key 錯誤或已失效）")
            : noCredit ? String(localized: "（帳戶沒有額度，要到服務的網站加值）")
            : response.dailyLimit ? String(localized: "（今天的用量用完了，明天再試，或換一個模型）")
            : status == 429 ? String(localized: "（超過用量限制，請稍後再試）") : ""
        let message = String(localized: "\(provider) 回傳 HTTP \(status)\(hint)：\(response.message)") + (note.map { "\n" + $0 } ?? "")
        // 設定問題和用量上限分開（design §34.4）：key 錯誤或沒權限要改設定，429 等一下或加值
        if keyProblem { return LLMError.rejected(message) }
        if noCredit || status == 429 { return LLMError.limited(message) }
        if status == 403 { return LLMError.rejected(message) }
        return LLMError.failed(message, cause: .http(status))
    }
}
