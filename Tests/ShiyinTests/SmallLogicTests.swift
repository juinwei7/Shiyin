import XCTest
@testable import Shiyin

final class SmallLogicTests: ShiyinTestCase {
    /// 60 秒內重新連接 n 次後等多久（design §50.1）
    func testRestartDelay() {
        XCTAssertEqual([0, 1, 2, 3, 4, 5, 6, 7, 20].map(Recorder.restartDelay), [0.3, 0.3, 0.3, 2, 4, 8, 16, 30, 30])
    }

    @MainActor func testVersionCompare() {
        XCTAssertTrue(Updater.isNewer("3.0.10", than: "3.0.9"))
        XCTAssertTrue(Updater.isNewer("5.6", than: "5.5.2"))
        XCTAssertFalse(Updater.isNewer("5.5.2", than: "5.5.2"))
        XCTAssertFalse(Updater.isNewer("5.5", than: "5.5.0"))
        XCTAssertFalse(Updater.isNewer("5.5.1", than: "5.5.2"))
    }

    /// 正在看的那場移走後改選哪一場（R9.3）
    func testNeighborAfterRemoval() {
        XCTAssertEqual(MeetingNeighbor.after(2, in: [1, 2, 3, 4], removing: [2]), 3)
        XCTAssertEqual(MeetingNeighbor.after(2, in: [1, 2, 3, 4], removing: [2, 3]), 4)
        XCTAssertEqual(MeetingNeighbor.after(4, in: [1, 2, 3, 4], removing: [4]), 3)
        XCTAssertNil(MeetingNeighbor.after(1, in: [1], removing: [1]))
        XCTAssertNil(MeetingNeighbor.after(9, in: [1, 2], removing: [9]))
    }

    /// 企業伺服器的網址（R49.2、design §36.2）：加入連結、後台、API 的網址都認得
    func testEnterpriseURL() {
        XCTAssertEqual(EnterpriseServer.normalized("https://meet.example.com/join")?.absoluteString.trimmingCharacters(in: ["/"]), "https://meet.example.com")
        XCTAssertEqual(EnterpriseServer.normalized("meet.example.com")?.scheme, "https")
        XCTAssertNil(EnterpriseServer.normalized(""))
        let a = URL(string: "https://Meet.Example.com/")!, b = URL(string: "https://meet.example.com")!
        XCTAssertTrue(EnterpriseServer.sameServer(a, b))
        XCTAssertFalse(EnterpriseServer.sameServer(a, URL(string: "https://other.example.com")!))
    }
}
