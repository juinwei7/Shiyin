import XCTest
@testable import Shiyin

/// 拾音雲端排隊時看得到方案的優先（R167、design §36.3）：照工作的 prioritized（伺服器看工作本身的優先序），
/// 舊的雲端沒有時看帳號的方案；公司的伺服器、什麼都不知道時照舊
final class CloudQueueNoteTests: XCTestCase {
    private let plain = ServerNote(text: "前面還有 2 場", queued: true)
    private let priority = ServerNote(text: "訂閱優先，前面還有 2 場", queued: true)
    private let upgrade = ServerNote(text: "前面還有 2 場", queued: true, upgrade: true)

    private func note(_ plan: String?, _ prioritized: Bool?, cloud: Bool = true) -> ServerNote {
        ServerTranscriber.queueNote(ahead: 2, cloud: cloud, plan: plan, prioritized: prioritized)
    }

    func testTheJobsOwnPriorityWins() {
        // 剛升級（帳號還記得 free）、換到免費的工作區（這場跟著原本付費的工作區）：照伺服器說的
        XCTAssertEqual(note("free", true), priority)
        XCTAssertEqual(note(nil, true), priority)
        // 剛到期、從付費的工作區換過來（這場是免費的）：給升級
        XCTAssertEqual(note(nil, false), upgrade)
        XCTAssertEqual(note("free", false), upgrade)
        // 付費的方案但這場沒有優先（後台把方案的優先序設成 0）：不叫他升級
        XCTAssertEqual(note("pro", false), plain)
    }

    func testOlderCloudsFallBackToThePlan() {
        for plan in ["standard", "pro"] { XCTAssertEqual(note(plan, nil), priority, plan) }
        XCTAssertEqual(note("free", nil), upgrade)
        XCTAssertEqual(note(nil, nil), plain)
        XCTAssertEqual(note("", nil), plain)
    }

    func testCompanyServersStayAsBefore() {
        XCTAssertEqual(note("pro", true, cloud: false), plain)
        XCTAssertEqual(note("free", false, cloud: false), plain)
    }
}
