import XCTest
@testable import Shiyin

/// 錄音畫面右欄的寬度（R154.7、design §129.1）
final class RecordingSideWidthTests: XCTestCase {
    func testClamped() {
        // 最窄 260；即時逐字稿至少留 360（加 1 點分隔線）
        XCTAssertEqual(RecordingSideWidth.clamped(100, available: 1100), 260)
        XCTAssertEqual(RecordingSideWidth.clamped(900, available: 1100), 739)
        XCTAssertEqual(RecordingSideWidth.clamped(420, available: 1100), 420)
        // 還沒量到兩欄的寬度：最多一般寬（不把視窗撐大）
        XCTAssertEqual(RecordingSideWidth.clamped(900, available: 0), 300)
        XCTAssertEqual(RecordingSideWidth.clamped(280, available: 0), 280)
        // 視窗很窄：最寬是一般寬；逐字稿 300＋一般寬也放不下時縮到放得下（最窄 260）
        XCTAssertEqual(RecordingSideWidth.clamped(500, available: 600), 299)
        XCTAssertEqual(RecordingSideWidth.clamped(300, available: 560), 260)
        XCTAssertEqual(RecordingSideWidth.clamped(500, available: 660), 300)
    }

    func testWideAndToggle() {
        // 寬是兩欄的一半
        XCTAssertEqual(RecordingSideWidth.wide(available: 1100), 550)
        // 一半太窄時至少比一般寬 120，放不下就最寬
        XCTAssertEqual(RecordingSideWidth.wide(available: 800), 420)
        XCTAssertEqual(RecordingSideWidth.wide(available: 700), 339)
        XCTAssertTrue(RecordingSideWidth.canWiden(available: 700))
        XCTAssertFalse(RecordingSideWidth.canWiden(available: 660))
        // 寬的回一般，不然變寬
        XCTAssertEqual(RecordingSideWidth.toggled(300, available: 1100), 550)
        XCTAssertEqual(RecordingSideWidth.toggled(310, available: 1100), 550)
        XCTAssertEqual(RecordingSideWidth.toggled(480, available: 1100), 300)
        XCTAssertFalse(RecordingSideWidth.isWide(320))
        XCTAssertTrue(RecordingSideWidth.isWide(321))
    }
}
