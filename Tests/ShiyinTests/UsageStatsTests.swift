import XCTest
@testable import Shiyin

/// 匿名統計的整理工具設定、「用拾音雲端整理」（R168、design §139）。對照表同 Windows 的 UsageStatsTests.StateTable
final class UsageStatsTests: ShiyinTestCase {
    private final class Clock: @unchecked Sendable { var date: Date; init(_ date: Date) { self.date = date } }

    func testStateTable() {
        let cases: [(SummarizerProblem?, String?, EnterpriseServer.Kind, UsageStats.State)] = [
            (.notChosen, nil, .none, .init(summarizer: "notChosen", summarizerProblem: nil, account: "none")),
            (.off, nil, .company, .init(summarizer: "off", summarizerProblem: nil, account: "company")),
            (nil, "claudeCode", .none, .init(summarizer: "claudeCode", summarizerProblem: nil, account: "none")),
            (.notInstalled(.codex), "codex", .none, .init(summarizer: "codex", summarizerProblem: "notInstalled", account: "none")),
            (.notLoggedIn(.antigravity), "antigravity", .none, .init(summarizer: "antigravity", summarizerProblem: "notLoggedIn", account: "none")),
            (.notInstalled(.grok), "grok", .none, .init(summarizer: "grok", summarizerProblem: "notInstalled", account: "none")),
            (.missingKey(.gemini), "api", .cloud, .init(summarizer: "api", summarizerProblem: "missingKey", account: "cloud")),
            (.incomplete, "local", .none, .init(summarizer: "local", summarizerProblem: "incomplete", account: "none")),
            (nil, "enterprise", .cloud, .init(summarizer: "cloud", summarizerProblem: nil, account: "cloud")),
            (nil, "enterprise", .company, .init(summarizer: "enterprise", summarizerProblem: nil, account: "company")),
            (.enterpriseNoModels, "enterprise", .cloud, .init(summarizer: "cloud", summarizerProblem: "noModels", account: "cloud")),
            (.enterpriseSignedOut, "enterprise", .none, .init(summarizer: "enterprise", summarizerProblem: "signedOut", account: "none")),
            (.paused(.claude, "x"), "claudeCode", .none, .init(summarizer: "claudeCode", summarizerProblem: "paused", account: "none")),
        ]
        for (problem, key, account, expected) in cases {
            XCTAssertEqual(UsageStats.state(problem: problem, providerKey: key, account: account), expected, "\(String(describing: problem))")
        }
    }

    /// 那一天最後的設定、過午夜沿用、沒有值不送；「用拾音雲端整理」的出現一天最多 1
    func testStateAndCloudOfferPerDay() throws {
        UsageStats.debugURL = "http://127.0.0.1:9/v1/usage"
        try? FileManager.default.removeItem(at: UsageStats.fileURL)
        defer {
            UsageStats.debugURL = nil
            try? FileManager.default.removeItem(at: UsageStats.fileURL)
        }
        let clock = Clock(Calendar.current.date(from: DateComponents(year: 2026, month: 12, day: 18, hour: 10))!)
        let stats = UsageStats(now: { clock.date })
        func stored() throws -> UsageStats.Store {
            try JSONDecoder().decode(UsageStats.Store.self, from: Data(contentsOf: UsageStats.fileURL))
        }
        func payload() throws -> [String: Any] {
            try XCTUnwrap(JSONSerialization.jsonObject(with: Data(stats.previewJSON().utf8)) as? [String: Any])
        }

        // 還沒算過設定：不送 state
        stats.touch()
        XCTAssertNil(try payload()["state"])
        XCTAssertEqual((try payload()["usage"] as? [String: Any])?["cloudOffer"] as? [String: Int],
                       ["shown": 0, "tapped": 0, "confirmed": 0, "switched": 0, "cancelled": 0, "failed": 0])

        let notChosen = UsageStats.State(summarizer: "notChosen", summarizerProblem: nil, account: "none")
        let cloud = UsageStats.State(summarizer: "cloud", summarizerProblem: nil, account: "cloud")
        stats.setState(notChosen)
        stats.cloudOfferShown()
        stats.cloudOfferShown()
        stats.cloudOffer(.tapped)
        stats.cloudOffer(.confirmed)
        stats.cloudOffer(.cancelled)
        stats.cloudOffer(.tapped)
        stats.cloudOffer(.confirmed)
        stats.cloudOffer(.switched)
        stats.setState(cloud)   // 同一天後來改了：記最後的
        let today = try payload()
        XCTAssertEqual(today["state"] as? [String: String], ["summarizer": "cloud", "account": "cloud"])
        XCTAssertEqual((today["usage"] as? [String: Any])?["cloudOffer"] as? [String: Int],
                       ["shown": 1, "tapped": 2, "confirmed": 2, "switched": 1, "cancelled": 1, "failed": 0])
        XCTAssertEqual(Array(today.keys).sorted(), ["app", "date", "errorDetail", "errors", "installId", "schema", "state", "usage"])

        // 過午夜、設定沒變：新的一天沿用上一次的值；出現又可以記一次
        clock.date = clock.date.addingTimeInterval(86_400)
        stats.touch()
        stats.cloudOfferShown()
        var days = try stored().days
        XCTAssertEqual(days["2026-12-19"]?.state, cloud)
        XCTAssertEqual(days["2026-12-19"]?.cloudOffer["shown"], 1)
        XCTAssertEqual(days["2026-12-18"]?.cloudOffer["tapped"], 2)
        stats.setState(notChosen)
        days = try stored().days
        XCTAssertEqual(days["2026-12-18"]?.state, cloud)
        XCTAssertEqual(days["2026-12-19"]?.state, notChosen)
        // 送出的是已經過完的那天
        XCTAssertEqual(try payload()["date"] as? String, "2026-12-18")
        XCTAssertEqual(try payload()["state"] as? [String: String], ["summarizer": "cloud", "account": "cloud"])

        // 存檔再讀回來（新的一份，像重新打開 app）：值都在；沒算過設定前新的一天不會有 state
        let reopened = UsageStats(now: { clock.date.addingTimeInterval(86_400) })
        reopened.touch()
        days = try stored().days
        XCTAssertEqual(days["2026-12-19"]?.state, notChosen)
        XCTAssertNil(days["2026-12-20"]?.state)
        XCTAssertNotNil(days["2026-12-20"])
        // 統計關著時出現不標記：同一天打開之後再出現，照樣記得到
        UsageStats.debugURL = nil
        reopened.cloudOfferShown()
        UsageStats.debugURL = "http://127.0.0.1:9/v1/usage"
        reopened.cloudOfferShown()
        XCTAssertEqual(try stored().days["2026-12-20"]?.cloudOffer["shown"], 1)
    }

    /// 舊版存的 usage.json 沒有這兩項：讀得進來、當成沒有值
    func testOldCountersDecode() throws {
        let old = #"{"meetingsRecorded":1,"recordedSeconds":30,"summarizer":{"claudeCode":1}}"#
        let counters = try JSONDecoder().decode(UsageStats.Counters.self, from: Data(old.utf8))
        XCTAssertNil(counters.state)
        XCTAssertEqual(counters.cloudOffer, UsageStats.Counters().cloudOffer)
        XCTAssertEqual(counters.recordedSeconds, 30)
    }
}
