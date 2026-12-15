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

        override class func canInit(with request: URLRequest) -> Bool { true }
        override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

        override func startLoading() {
            let index = Self.requests
            Self.requests += 1
            let status = Self.statuses.isEmpty ? 200 : Self.statuses[min(index, Self.statuses.count - 1)]
            let body = Self.bodies[status] ?? (status == 200 ? #"{"ok": true}"# : #"{"error": {"message": "busy"}}"#)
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
        StubProtocol.bodies[429] = #"{"error": {"message": "Your credit balance is too low"}}"#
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
}
