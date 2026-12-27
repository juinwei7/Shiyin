import XCTest
@testable import Shiyin

/// 內容欄的寬度（R175、design §147）
final class PageColumnTests: XCTestCase {
    /// 內距不同的列（會議頁上方 32、逐字稿 20）加上內距後一樣寬：外緣對得齊
    func testRowsWithDifferentPaddingShareOuterEdge() {
        for padding: CGFloat in [0, 20, 24, 32] {
            XCTAssertEqual(PageColumn.contentWidth(scale: 1, padding: padding) + padding * 2, PageColumn.maxWidth)
        }
        XCTAssertEqual(PageColumn.contentWidth(scale: 1, padding: 32), 936)
        XCTAssertEqual(PageColumn.contentWidth(scale: 1, padding: 20), 960)
    }

    /// 文字放大，整欄跟著放大（一行的字數不變）；內距不放大
    func testScalesWithTextSize() {
        XCTAssertEqual(PageColumn.contentWidth(scale: 1.5, padding: 32), 1500 - 64)
        XCTAssertEqual(PageColumn.contentWidth(scale: 0.9, padding: 20), 900 - 40)
    }

    /// 錄音中的標題、嵌在卡片裡的那一列不設上限：照舊佔滿
    func testUnlimitedStaysUnlimited() {
        XCTAssertEqual(PageColumn.contentWidth(scale: 1.2, padding: 32, maxWidth: .infinity), .infinity)
    }

    /// 上限比內距還小時不會變成負的（負的寬度 SwiftUI 會警告）
    func testNeverNegative() {
        XCTAssertEqual(PageColumn.contentWidth(scale: 1, padding: 32, maxWidth: 40), 0)
    }

    /// 左邊的空白照整頁的寬度算：比欄寬就是多出來的一半，不夠寬、不設上限的欄不留；跟著文字大小
    func testSideMarginFromPageWidth() {
        XCTAssertEqual(PageColumn.sideMargin(pageWidth: 1400, scale: 1), 200)
        XCTAssertEqual(PageColumn.sideMargin(pageWidth: 1683, scale: 1), 341)   // 半點往下取，每一列同一條線
        XCTAssertEqual(PageColumn.sideMargin(pageWidth: 1000, scale: 1), 0)
        XCTAssertEqual(PageColumn.sideMargin(pageWidth: 720, scale: 1), 0)
        XCTAssertEqual(PageColumn.sideMargin(pageWidth: 1700, scale: 1.5), 100)
        XCTAssertEqual(PageColumn.sideMargin(pageWidth: 1700, scale: 1, maxWidth: .infinity), 0)
    }
}
