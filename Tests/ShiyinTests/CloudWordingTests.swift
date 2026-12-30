import Foundation
import XCTest
@testable import Shiyin

/// 拾音雲端的問題用中性的說法（R164、design §109.8）：連不上、5xx、沒有訊息的錯誤是「忙碌中」，沒有網路時照實說；企業伺服器照舊
@MainActor
final class CloudWordingTests: ShiyinTestCase {
    /// 依序回這些回應（用完了一直回最後一個）
    final class StubProtocol: URLProtocol {
        nonisolated(unsafe) static var replies: [(status: Int, body: String)] = []
        nonisolated(unsafe) static var requests = 0

        override class func canInit(with request: URLRequest) -> Bool { true }
        override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

        override func startLoading() {
            let reply = Self.replies[min(Self.requests, Self.replies.count - 1)]
            Self.requests += 1
            let response = HTTPURLResponse(url: request.url!, statusCode: reply.status, httpVersion: nil, headerFields: ["Content-Type": "application/json"])!
            client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
            client?.urlProtocol(self, didLoad: Data(reply.body.utf8))
            client?.urlProtocolDidFinishLoading(self)
        }

        override func stopLoading() {}
    }

    /// 固定的名字：以前每個測試方法用不同的名字（UUID），removePersistentDomain 之後系統還是留下空的 plist，跑一次多好幾個（2026-12-21 清出 111 個）。
    /// 整套一起跑時登入的設定在程序結束才寫回，最後可能還是留一個空的 com.weiwei.shiyin.tests.cloud-wording.plist，但只會有這一個
    private let suite = "com.weiwei.shiyin.tests.cloud-wording"
    private var savedDelays: [Double] = []
    private var savedNetworkDelay: Double = 0

    override func setUp() async throws {
        try await super.setUp()
        // 登入的帳號存在測試自己的一份設定（同 DEBUG 的 SHIYIN_DEBUG_LOGIN_SUITE），不碰使用者的
        setenv("SHIYIN_DEBUG_LOGIN_SUITE", suite, 1)
        // 不看這台電腦真的網路狀態（沒有網路的環境照樣過）
        NetworkStatus.testOverride = false
        savedDelays = APIRequest.retryDelays
        APIRequest.retryDelays = [0, 0, 0]
        savedNetworkDelay = APIRequest.networkRetryDelay
        APIRequest.networkRetryDelay = 0
    }

    override func tearDown() async throws {
        APIRequest.retryDelays = savedDelays
        APIRequest.networkRetryDelay = savedNetworkDelay
        NetworkStatus.testOverride = nil
        UserDefaults(suiteName: suite)?.removePersistentDomain(forName: suite)
        try? FileManager.default.removeItem(atPath: NSHomeDirectory() + "/Library/Preferences/\(suite).plist")
        unsetenv("SHIYIN_DEBUG_LOGIN_SUITE")
        try await super.tearDown()
    }

    private func signIn(cloud: Bool) throws {
        let account = EnterpriseServer.Account(email: "amy@example.com", name: "Amy", serverName: cloud ? "拾音雲端" : "公司", engine: "breeze", llm: true, cloud: cloud)
        EnterpriseServer.loginDefaults.set(try JSONEncoder().encode(account), forKey: EnterpriseServer.accountKey)
    }

    private func response(_ status: Int) -> HTTPURLResponse {
        HTTPURLResponse(url: URL(string: "https://cloud.test/api/v1/x")!, statusCode: status, httpVersion: nil, headerFields: nil)!
    }

    func testFailureTextIsNeutralForTheCloud() {
        let unreachable = EnterpriseServer.Failure.unreachable("要求逾時。")
        XCTAssertEqual(unreachable.text(cloud: true), "拾音雲端忙碌中，請稍後再試")
        XCTAssertEqual(unreachable.text(cloud: false), "連不到企業伺服器（要求逾時）。請確認網址，在公司外面要先連 VPN。")
        XCTAssertEqual(EnterpriseServer.Failure.serverTooOld.text(cloud: true), "拾音雲端忙碌中，請稍後再試")
        // 使用者自己能處理的照舊（R164.3）
        XCTAssertEqual(EnterpriseServer.Failure.loginExpired.text(cloud: true), "拾音雲端的登入已失效，請重新登入")
        NetworkStatus.testOverride = true
        XCTAssertEqual(unreachable.text(cloud: true), "目前沒有網路，請連上網路後再試")
    }

    func testServerErrorsAreNeutralOnlyForTheCloud() throws {
        try signIn(cloud: true)
        XCTAssertEqual(EnterpriseServer.failure(Data("<html>Bad gateway</html>".utf8), response(502)).errorDescription, "拾音雲端忙碌中，請稍後再試")
        // 伺服器帶 kind 的訊息照用（伺服器那邊也是中性的說法，有的不是忙碌）；沒有附訊息的 413 照實說太大
        let refused = #"{"error": {"kind": "upstream_error", "message": "這場會議沒辦法用拾音雲端整理，可以改用其他整理工具"}}"#
        XCTAssertEqual(EnterpriseServer.failure(Data(refused.utf8), response(502)).errorDescription, "這場會議沒辦法用拾音雲端整理，可以改用其他整理工具")
        XCTAssertEqual(EnterpriseServer.failure(Data("<html>Too large</html>".utf8), response(413)).errorDescription, "內容太大，拾音雲端沒辦法處理")
        let wrongPassword = #"{"error": {"kind": "wrong_password", "message": "密碼不對"}}"#
        XCTAssertEqual(EnterpriseServer.failure(Data(wrongPassword.utf8), response(403)).errorDescription, "密碼不對")
        XCTAssertEqual(EnterpriseServer.redirected(302).errorDescription, "拾音雲端的連線被轉到別的網址：所在的網路可能攔截了連線，換一個網路再試。")
        try signIn(cloud: false)
        XCTAssertEqual(EnterpriseServer.failure(Data("<html>Bad gateway</html>".utf8), response(502)).errorDescription, "企業伺服器回傳錯誤（HTTP 502）")
    }

    /// 登入失效、帳號被停用只認伺服器自己說的（帶 kind，D299）：路上的防火牆、代理、飯店網路的登入頁回的 401、403 是暫時連不上，不能登出
    func testOnlyTheServerCanEndTheLogin() throws {
        for cloud in [true, false] {
            try signIn(cloud: cloud)
            for status in [401, 403] {
                for body in ["<html>Blocked</html>", "{}", #"{"error": "forbidden"}"#, #"{"error": {"message": "blocked"}}"#, ""] {
                    let failure = EnterpriseServer.failure(Data(body.utf8), response(status))
                    XCTAssertTrue(failure.isTemporary, "\(status) \(body)：\(failure)")
                    XCTAssertFalse(failure.expiresLogin || failure.isSetupProblem || failure == .loginExpired, "\(status) \(body)：\(failure)")
                }
            }
            XCTAssertEqual(EnterpriseServer.failure(Data(#"{"error": {"kind": "unauthorized", "message": "x"}}"#.utf8), response(401)), .loginExpired)
            XCTAssertTrue(EnterpriseServer.failure(Data(#"{"error": {"kind": "forbidden", "message": "這個帳號已經停用"}}"#.utf8), response(403)).expiresLogin)
        }
        try signIn(cloud: true)
        XCTAssertEqual(EnterpriseServer.failure(Data("<html>Blocked</html>".utf8), response(403)).errorDescription, "拾音雲端忙碌中，請稍後再試")
        try signIn(cloud: false)
        XCTAssertEqual(EnterpriseServer.failure(Data("<html>Blocked</html>".utf8), response(403)).errorDescription, "企業伺服器回傳錯誤（HTTP 403）")
    }

    /// 登入的路上被擋（D299）：說明照要登入的那台寫，不是照存著的帳號。雲端的網址是內建的，不說「這個網址不是拾音的企業伺服器」
    func testBlockedSignInTellsWhichServer() throws {
        for signedInToCloud in [true, false] {
            try signIn(cloud: signedInToCloud)
            let page = Data("<html>Blocked</html>".utf8)
            XCTAssertEqual(EnterpriseServer.failure(page, response(403), cloud: true).text(cloud: true), "拾音雲端忙碌中，請稍後再試")
            XCTAssertEqual(EnterpriseServer.failure(page, response(403), cloud: false).text(cloud: false), "企業伺服器回傳錯誤（HTTP 403）")
            XCTAssertEqual(EnterpriseServer.Failure.notShiyin.text(cloud: true), "拾音雲端忙碌中，請稍後再試")
            XCTAssertEqual(EnterpriseServer.Failure.notShiyin.text(cloud: false), "這個網址不是拾音的企業伺服器")
        }
    }

    /// 雲端整理：沒有 kind 的錯誤、連不上一律忙碌中，種類照舊（匿名統計的分類不變）；伺服器帶 kind 的訊息照用；公司的伺服器照原本的寫法
    func testCloudSummarizeErrorsAreNeutral() async throws {
        func fail(cloud: Bool, baseURL: String = "https://cloud.test/v1", _ replies: [(Int, String)] = []) async throws -> LLMError {
            try signIn(cloud: cloud)
            StubProtocol.replies = replies.map { (status: $0.0, body: $0.1) }
            StubProtocol.requests = 0
            let configuration = URLSessionConfiguration.ephemeral
            configuration.protocolClasses = [StubProtocol.self]
            let api = OpenAICompatibleAPI(model: "", baseURL: baseURL, key: { "token" }, requiresModel: false, name: cloud ? "拾音雲端" : "公司的伺服器",
                                          plainServerErrors: true, session: replies.isEmpty ? .shared : URLSession(configuration: configuration))
            do {
                _ = try await api.generateJSON(system: "S", prompt: "P", format: .meetingNotes, images: [], onStart: { _ in })
            } catch let error as LLMError { return error }
            XCTFail("沒有丟出錯誤")
            return .failed("", cause: .unknown)
        }
        let busy = try await fail(cloud: true, [(502, "<html>Bad gateway</html>")])
        guard case .failed(let message, cause: .http502) = busy else { return XCTFail("\(busy)") }
        XCTAssertEqual(message, "拾音雲端忙碌中，請稍後再試")
        let refused = try await fail(cloud: true, [(502, #"{"error": {"kind": "upstream_error", "message": "這場會議沒辦法用拾音雲端整理，可以改用其他整理工具"}}"#)])
        XCTAssertEqual(refused.errorDescription, "這場會議沒辦法用拾音雲端整理，可以改用其他整理工具")
        // 沒有 kind 的 401、403（代理、防火牆擋下的）不是帳號的問題（D299）、不露出 HTTP 代碼；伺服器自己說的才換 token 再送
        for status in [401, 403] {
            let blocked = try await fail(cloud: true, [(status, "<html>Blocked</html>")])
            guard case .failed(let message, _) = blocked else { return XCTFail("\(blocked)") }
            XCTAssertEqual(message, "拾音雲端忙碌中，請稍後再試")
            let company = try await fail(cloud: false, [(status, "<html>Blocked</html>")])
            guard case .failed(let companyMessage, _) = company else { return XCTFail("\(company)") }
            XCTAssertEqual(companyMessage, "企業伺服器回傳錯誤（HTTP \(status)）")
            let expired = try await fail(cloud: true, [(status, #"{"error": {"kind": "unauthorized", "message": "登入已失效，請重新登入"}}"#)])
            guard case .rejected = expired else { return XCTFail("\(expired)") }
        }
        let limited = try await fail(cloud: true, [(429, "<html>Too many</html>")])
        guard case .limited(let limitedMessage) = limited else { return XCTFail("\(limited)") }
        XCTAssertEqual(limitedMessage, "拾音雲端忙碌中，請稍後再試")
        let tooLarge = try await fail(cloud: true, [(413, #"{"error": {"kind": "too_large", "message": "這場會議太長了"}}"#)])
        XCTAssertEqual(tooLarge.errorDescription, "這場會議太長了")
        let unreachable = try await fail(cloud: true, baseURL: "http://127.0.0.1:1/v1")
        guard case .unreachable(let unreachableMessage) = unreachable else { return XCTFail("\(unreachable)") }
        XCTAssertEqual(unreachableMessage, "拾音雲端忙碌中，請稍後再試")
        let company = try await fail(cloud: false, [(502, "<html>Bad gateway</html>")])
        XCTAssertTrue(company.errorDescription?.hasPrefix("公司的伺服器 回傳 HTTP 502") == true, company.errorDescription ?? "")
    }

    /// 已經登入拾音雲端時點公司的加入連結：公司那台連不到用公司的說法（先連 VPN），不是「拾音雲端忙碌中」；加入的是雲端時照雲端的說法
    func testJoiningCompanyWhileSignedInToCloud() throws {
        try signIn(cloud: true)
        let failure = EnterpriseServer.Failure.unreachable("要求逾時")
        XCTAssertEqual(failure.errorDescription, EnterpriseServer.cloudBusy)
        let company = EnterpriseJoin.errorText(failure, joining: URL(string: "https://shiyin.example.com")!)
        XCTAssertTrue(company.hasPrefix("連不到企業伺服器"), company)
        XCTAssertEqual(EnterpriseJoin.errorText(failure, joining: CloudService.url), EnterpriseServer.cloudBusy)
    }
}
