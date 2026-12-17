import XCTest
@testable import Shiyin

/// 拾音雲端排隊時看得到方案的優先（R167、design §36.3）：付費的寫「訂閱優先」，免費的多「訂閱優先轉錄…」；公司的伺服器、帳號還沒拿到照舊
final class CloudQueueNoteTests: XCTestCase {
    func testPaidPlansSeeTheirPriority() {
        for plan in ["standard", "pro", "team"] {
            let note = ServerTranscriber.queueNote(ahead: 2, cloud: true, plan: plan)
            XCTAssertEqual(note, ServerNote(text: "訂閱優先，前面還有 2 場", queued: true), plan)
        }
    }

    func testFreePlanGetsTheUpgradeButton() {
        XCTAssertEqual(ServerTranscriber.queueNote(ahead: 3, cloud: true, plan: "free"), ServerNote(text: "前面還有 3 場", queued: true, upgrade: true))
    }

    func testCompanyServersAndUnknownPlansStayAsBefore() {
        let plain = ServerNote(text: "前面還有 1 場", queued: true)
        XCTAssertEqual(ServerTranscriber.queueNote(ahead: 1, cloud: false, plan: "pro"), plain)
        XCTAssertEqual(ServerTranscriber.queueNote(ahead: 1, cloud: true, plan: nil), plain)
        XCTAssertEqual(ServerTranscriber.queueNote(ahead: 1, cloud: true, plan: ""), plain)
    }
}
