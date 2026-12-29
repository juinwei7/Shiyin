import Foundation
import XCTest
@testable import Shiyin

/// API 整理工具的重試（R150、design §125.3）：伺服器忙最多重試 3 次、529 也重試、沒有額度的 429 不重試
@MainActor
final class APIRequestTests: ShiyinTestCase {
    /// 依序回這些狀態碼（用完了一直回最後一個），記下收到幾個請求
    final class StubProtocol: URLProtocol {
        nonisolated(unsafe) static var statuses: [Int] = []
        nonisolated(unsafe) static var bodies: [Int: String] = [:]
        nonisolated(unsafe) static var requests = 0
        /// GET …/models 回的（不算在 requests 裡）
        nonisolated(unsafe) static var models = (status: 404, body: "")
        nonisolated(unsafe) static var modelRequests = 0

        override class func canInit(with request: URLRequest) -> Bool { true }
        override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

        override func startLoading() {
            let status: Int, body: String
            if request.url?.lastPathComponent == "models" {
                Self.modelRequests += 1
                (status, body) = Self.models
            } else {
                let index = Self.requests
                Self.requests += 1
                status = Self.statuses.isEmpty ? 200 : Self.statuses[min(index, Self.statuses.count - 1)]
                body = Self.bodies[status] ?? (status == 200 ? #"{"ok": true}"# : #"{"error": {"message": "busy"}}"#)
            }
            let response = HTTPURLResponse(url: request.url!, statusCode: status, httpVersion: nil, headerFields: ["Content-Type": "application/json"])!
            client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
            client?.urlProtocol(self, didLoad: Data(body.utf8))
            client?.urlProtocolDidFinishLoading(self)
        }

        override func stopLoading() {}
    }

    private var session: URLSession!
    private var savedDelays: [Double] = []

    override func setUp() async throws {
        try await super.setUp()
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [StubProtocol.self]
        session = URLSession(configuration: configuration)
        StubProtocol.statuses = []
        StubProtocol.bodies = [:]
        StubProtocol.requests = 0
        StubProtocol.models = (404, "")
        StubProtocol.modelRequests = 0
        savedDelays = APIRequest.retryDelays
        APIRequest.retryDelays = [0, 0, 0]
    }

    override func tearDown() async throws {
        APIRequest.retryDelays = savedDelays
        try await super.tearDown()
    }

    private func fetch() async throws -> APIRequest.Response {
        try await APIRequest.fetch(URLRequest(url: URL(string: "https://api.example.com/v1/messages")!), provider: "Test", session: session)
    }

    private func response(_ status: Int, _ message: String = "busy", kind: String? = nil) -> APIRequest.Response {
        var error: [String: Any] = ["message": message]
        if let kind { error["kind"] = kind }
        return APIRequest.Response(status: status, object: ["error": error], message: message)
    }

    /// 等的時間：第幾次等幾秒、retry-after 比較久時照它的（最多 60 秒）、看不懂的 retry-after 不管；次數用完就不重試
    func testRetryDelays() {
        APIRequest.retryDelays = [5, 15, 30]
        var retry = APIRequest.Retry("request", busyRetries: nil)
        XCTAssertEqual(retry.delay(after: response(503), retryAfter: nil), 5)
        XCTAssertEqual(retry.delay(after: response(529), retryAfter: "20"), 20)
        XCTAssertEqual(retry.delay(after: response(429), retryAfter: "90"), 60)
        XCTAssertNil(retry.delay(after: response(503), retryAfter: nil))

        var once = APIRequest.Retry("stream", busyRetries: 1)
        XCTAssertEqual(once.delay(after: response(503), retryAfter: "Wed, 21 Oct 2026 07:28:00 GMT"), 5)
        XCTAssertNil(once.delay(after: response(503), retryAfter: nil))
    }

    /// 不重試的答覆不算次數；連線出錯只重試一次，跟伺服器忙的次數分開算
    func testRetryDecisions() {
        APIRequest.retryDelays = [5, 15, 30]
        var retry = APIRequest.Retry("request", busyRetries: nil)
        XCTAssertNil(retry.delay(after: response(200), retryAfter: nil))
        XCTAssertNil(retry.delay(after: response(401), retryAfter: "3"))
        XCTAssertNil(retry.delay(after: APIRequest.parse(Data(#"{"error": {"message": "x", "code": "insufficient_quota"}}"#.utf8), status: 429), retryAfter: nil))
        XCTAssertNil(retry.delay(after: response(503, kind: "busy"), retryAfter: nil))
        // 說要等的時間比三次加起來還久：用太多（429）一定等不到，不試；伺服器忙的只是估計，照樣試
        XCTAssertNil(retry.delay(after: response(429), retryAfter: "181"))
        var busy = APIRequest.Retry("request", busyRetries: nil)
        XCTAssertEqual(busy.delay(after: response(503), retryAfter: "3600"), 60)
        XCTAssertNil(retry.delay(after: URLError(.badServerResponse)))
        XCTAssertEqual(retry.delay(after: URLError(.networkConnectionLost)), APIRequest.networkRetryDelay)
        XCTAssertNil(retry.delay(after: URLError(.timedOut)))
        XCTAssertEqual(retry.delay(after: response(503), retryAfter: nil), 5)
    }

    /// 503 三次之後成功：拿到成功的回應，共 4 個請求
    func testRetriesBusyThreeTimes() async throws {
        StubProtocol.statuses = [503, 503, 503, 200]
        let response = try await fetch()
        XCTAssertEqual(response.status, 200)
        XCTAssertEqual(StubProtocol.requests, 4)
    }

    /// 一直 503：第 4 個請求的回應回去（由呼叫的地方變成錯誤），不再多送
    func testGivesUpAfterThreeRetries() async throws {
        StubProtocol.statuses = [503]
        let response = try await fetch()
        XCTAssertEqual(response.status, 503)
        XCTAssertEqual(StubProtocol.requests, 4)
    }

    /// 串流的請求伺服器忙時同 fetch：預設重試 3 次；公司的伺服器、拾音雲端（busyRetries: 1）只重試一次（2026-12-15 code review）
    func testStreamBusyRetriesFollowTheLimit() async throws {
        let request = URLRequest(url: URL(string: "https://api.example.com/v1/chat/completions")!)
        StubProtocol.statuses = [503]
        guard case .response(let first) = try await APIRequest.stream(request, provider: "Test", session: session, allowErrors: true, onData: { _ in }) else {
            return XCTFail("不是 event-stream 應該回 .response")
        }
        XCTAssertEqual(first.status, 503)
        XCTAssertEqual(StubProtocol.requests, 4)
        StubProtocol.requests = 0
        _ = try await APIRequest.stream(request, provider: "Test", session: session, allowErrors: true, busyRetries: 1, onData: { _ in })
        XCTAssertEqual(StubProtocol.requests, 2)
    }

    /// Anthropic 的 529（伺服器過載）也重試（R150.2）
    func testRetriesOverloaded529() async throws {
        StubProtocol.statuses = [529, 200]
        let response = try await fetch()
        XCTAssertEqual(response.status, 200)
        XCTAssertEqual(StubProtocol.requests, 2)
    }

    /// 帳戶沒有額度的 429：等多久都不會好，不重試
    func testNoCreditIsNotRetried() async throws {
        StubProtocol.statuses = [429]
        StubProtocol.bodies[429] = #"{"error": {"message": "x", "type": "insufficient_quota", "code": "insufficient_quota"}}"#
        let response = try await fetch()
        XCTAssertEqual(response.status, 429)
        XCTAssertEqual(StubProtocol.requests, 1)
    }

    /// 公司的伺服器、拾音雲端（busyRetries: 1）：伺服器忙只重試一次，不重跑長的整理、不多扣用量
    func testEnterpriseRetriesOnce() async throws {
        StubProtocol.statuses = [503]
        let response = try await APIRequest.fetch(URLRequest(url: URL(string: "https://api.example.com/v1/llm/chat/completions")!),
                                                  provider: "Test", session: session, busyRetries: 1)
        XCTAssertEqual(response.status, 503)
        XCTAssertEqual(StubProtocol.requests, 2)
    }

    /// 伺服器自己的錯誤（有 kind，例如額度用完）是它的答覆：不重試
    func testServerKindIsNotRetried() async throws {
        StubProtocol.statuses = [429]
        StubProtocol.bodies[429] = #"{"error": {"kind": "quota_exceeded", "message": "這個月的雲端整理用完了"}}"#
        let response = try await fetch()
        XCTAssertEqual(response.status, 429)
        XCTAssertEqual(StubProtocol.requests, 1)
    }

    /// 400 這類不是伺服器忙的錯誤不重試
    func testClientErrorIsNotRetried() async throws {
        StubProtocol.statuses = [400]
        let response = try await fetch()
        XCTAssertEqual(response.status, 400)
        XCTAssertEqual(StubProtocol.requests, 1)
    }

    /// 錯誤只認代號（R180.5、design §149.3），訊息寫什麼都不影響；回應是各家實際的格式
    func testErrorsReadCodes() {
        func error(_ status: Int, _ body: String) -> LLMError { APIRequest.error(APIRequest.parse(Data(body.utf8), status: status), provider: "Test") }
        // Gemini 的 key 錯誤是 400，代號在 details 的 reason（interactions 的錯誤包在陣列裡）
        let gemini = #"{"error": {"code": 400, "message": "API key not valid. Please pass a valid API key.", "status": "INVALID_ARGUMENT", "details": [{"@type": "type.googleapis.com/google.rpc.ErrorInfo", "reason": "API_KEY_INVALID", "domain": "googleapis.com"}]}}"#
        XCTAssertEqual(error(400, gemini).logSummary, "LLMError.rejected")
        XCTAssertEqual(error(400, "[\(gemini)]").logSummary, "LLMError.rejected")
        XCTAssertEqual(error(400, #"{"error": {"message": "the API key field is not allowed in the body", "status": "INVALID_ARGUMENT"}}"#).logSummary, "LLMError.failed.http400")
        XCTAssertEqual(error(401, #"{"error": {"message": "x", "code": "invalid_api_key"}}"#).logSummary, "LLMError.rejected")
        XCTAssertEqual(error(403, "{}").logSummary, "LLMError.rejected")
        // 沒有額度
        for (status, body) in [(429, #"{"error": {"message": "x", "type": "insufficient_quota", "code": "insufficient_quota"}}"#), (402, "{}"), (402, #"{"error": {"code": 402, "message": "x"}}"#),
                               (403, #"{"type": "error", "error": {"type": "billing_error", "message": "x"}}"#)] {
            XCTAssertEqual(error(status, body).logSummary, "LLMError.limited")
            XCTAssertTrue(error(status, body).localizedDescription.contains("（帳戶沒有額度，要到服務的網站加值）"), body)
        }
        // 一分鐘用太多（Gemini 的訊息也提到 quota、billing）：等一下就好
        XCTAssertTrue(error(429, Self.geminiPerMinute).localizedDescription.contains("（超過用量限制，請稍後再試）"))
    }

    private static let geminiPerMinute = #"{"error": {"code": 429, "message": "You exceeded your current quota, please check your plan and billing details.", "status": "RESOURCE_EXHAUSTED", "details": [{"@type": "type.googleapis.com/google.rpc.QuotaFailure"}, {"@type": "type.googleapis.com/google.rpc.RetryInfo", "retryDelay": "34.07s"}]}}"#

    /// Gemini 一分鐘用太多：照它說的秒數等、再試；以前看到 quota 就當成沒有額度，不試
    func testPerMinuteLimitIsRetried() {
        APIRequest.retryDelays = [5, 15, 30]
        var retry = APIRequest.Retry("request", busyRetries: nil)
        XCTAssertEqual(retry.delay(after: APIRequest.parse(Data(Self.geminiPerMinute.utf8), status: 429), retryAfter: nil), 34.07)
        XCTAssertEqual(retry.delay(after: response(429), retryAfter: nil), 15)
    }

    /// Gemini 一天的用量用完：retryDelay 只寫 1 秒，等了也不會好，不試，說明天再試（2025 年起論壇上的真實回應）
    func testPerDayLimitIsNotRetried() async throws {
        let body = #"{"error": {"code": 429, "message": "You exceeded your current quota", "status": "RESOURCE_EXHAUSTED", "details": [{"@type": "type.googleapis.com/google.rpc.QuotaFailure", "violations": [{"quotaMetric": "generativelanguage.googleapis.com/generate_content_free_tier_requests", "quotaId": "GenerateRequestsPerDayPerProjectPerModel-FreeTier", "quotaDimensions": {"model": "gemini-2.5-flash", "location": "global"}, "quotaValue": "250"}]}, {"@type": "type.googleapis.com/google.rpc.RetryInfo", "retryDelay": "1s"}]}}"#
        StubProtocol.statuses = [429]
        StubProtocol.bodies[429] = body
        let response = try await fetch()
        XCTAssertEqual(StubProtocol.requests, 1)
        let error = APIRequest.error(response, provider: "Gemini")
        XCTAssertEqual(error.logSummary, "LLMError.limited")
        XCTAssertEqual(error.localizedDescription, "Gemini 回傳 HTTP 429（今天的用量用完了，明天再試，或換一個模型）：You exceeded your current quota")
        // 一分鐘的額度照樣等一下再試
        StubProtocol.requests = 0
        StubProtocol.bodies[429] = body.replacingOccurrences(of: "PerDay", with: "PerMinute")
        _ = try await fetch()
        XCTAssertEqual(StubProtocol.requests, 4)
    }

    /// 有些服務的 key 錯誤是 400，代號只說參數不對（xAI、Gemini 的相容網址，2026-12-29 實測）：
    /// 再問模型清單，那裡除了 key 沒有別的參數，還是說參數不對才是 key 的問題
    func testKeyErrorWithoutCode() async throws {
        func failure(server: Bool = false) async -> LLMError? {
            StubProtocol.modelRequests = 0
            let api = OpenAICompatibleAPI(model: "m", baseURL: "https://api.example.com/v1", key: { "k" }, plainServerErrors: server, session: session)
            do { _ = try await api.generateJSON(system: "S", prompt: "P", format: .meetingNotes, images: [], onStart: { _ in }) } catch { return error as? LLMError }
            return nil
        }
        let xai = #"{"code":"invalid-argument","error":"Incorrect API key provided."}"#
        StubProtocol.statuses = [400]
        StubProtocol.bodies[400] = xai
        StubProtocol.models = (400, xai)
        let rejected = await failure()
        XCTAssertEqual(rejected?.logSummary, "LLMError.rejected")
        XCTAssertEqual(rejected?.localizedDescription, "api.example.com 回傳 HTTP 400（API key 錯誤或已失效）：" + xai)
        XCTAssertEqual(StubProtocol.modelRequests, 1)
        // Gemini：整理的錯誤包在陣列裡，模型清單的沒有
        let gemini = #"{"error": {"code": 400, "message": "Please pass a valid API key", "status": "INVALID_ARGUMENT"}}"#
        StubProtocol.bodies[400] = "[\(gemini)]"
        StubProtocol.models = (400, gemini)
        let wrapped = await failure()
        XCTAssertEqual(wrapped?.logSummary, "LLMError.rejected")
        // key 是好的（清單拿得到）、清單回別的錯誤：是這次送的內容的問題
        for models in [(200, #"{"data": []}"#), (400, #"{"error": {"message": "unknown path"}}"#), (401, gemini), (404, gemini)] {
            StubProtocol.models = models
            let other = await failure()
            XCTAssertEqual(other?.logSummary, "LLMError.failed.http400", "\(models)")
        }
        // 每個路徑都回一樣的錯誤、但不是參數的問題：地區不支援、http 送到 https 的埠、代理擋下什麼都沒說
        for same in [#"{"error": {"code": 400, "message": "User location is not supported for the API use.", "status": "FAILED_PRECONDITION"}}"#,
                     "<html><head><title>400 The plain HTTP request was sent to HTTPS port</title></head></html>", ""] {
            StubProtocol.bodies[400] = same
            StubProtocol.models = (400, same)
            let other = await failure()
            XCTAssertEqual(other?.logSummary, "LLMError.failed.http400", same)
        }
        // 不是 400 的不用問；公司的伺服器、拾音雲端有自己的說法
        StubProtocol.statuses = [401]
        _ = await failure()
        XCTAssertEqual(StubProtocol.modelRequests, 0)
        StubProtocol.statuses = [400]
        _ = await failure(server: true)
        XCTAssertEqual(StubProtocol.modelRequests, 0)
    }

    /// OpenAI 相容 API 的 400、422：不看訊息，改用一般的 JSON 格式再送一次；伺服器自己的答覆（有 kind）不再送
    func testSchemaFallback() async throws {
        let api = OpenAICompatibleAPI(model: "m", baseURL: "https://api.example.com/v1", key: { "k" }, session: session)
        func ask() async throws -> String {
            StubProtocol.requests = 0
            return String(decoding: try await api.generateJSON(system: "S", prompt: "P", format: .meetingNotes, images: [], onStart: { _ in }), as: UTF8.self)
        }
        StubProtocol.bodies = [200: #"{"choices": [{"message": {"content": "{\"title\": \"週會\"}"}, "finish_reason": "stop"}]}"#,
                               400: #"{"error": {"message": "the request is not valid"}}"#, 422: #"{"error": {"message": "還是不行"}}"#]
        for status in [400, 422] {
            StubProtocol.statuses = [status, 200]
            let output = try await ask()
            XCTAssertEqual(output, #"{"title": "週會"}"#)
            XCTAssertEqual(StubProtocol.requests, 2)
        }
        func failure() async throws -> String {
            do { _ = try await ask() } catch let error as LLMError { return error.localizedDescription }
            XCTFail("要失敗")
            return ""
        }
        // 兩次都被拒絕：先寫第一次的，第二次的不一樣時附在下一行
        StubProtocol.statuses = [400, 422]
        let both = try await failure()
        XCTAssertEqual(both, "api.example.com 回傳 HTTP 400：the request is not valid\n改用一般的 JSON 格式再試也不行：還是不行")
        StubProtocol.statuses = [400]
        let same = try await failure()
        XCTAssertEqual(same, "api.example.com 回傳 HTTP 400：the request is not valid")
        // 第二次是別的問題：照第二次的
        StubProtocol.statuses = [400, 401]
        let other = try await failure()
        XCTAssertTrue(other.contains("HTTP 401"))
        StubProtocol.statuses = [400]
        StubProtocol.bodies[400] = #"{"error": {"kind": "bad_request", "message": "太長了"}}"#
        _ = try await failure()
        XCTAssertEqual(StubProtocol.requests, 1)
    }
}
