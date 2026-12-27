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

    /// 捲軸一直顯示時，捲動區裡的那一列比整頁少一條捲軸（15 點）、靠左：補半條，跟外面的欄同一條線
    func testNudgesRowsNarrowedByAScroller() {
        // 整頁 1,682 寬：外面的欄左緣在 341；捲動區裡的列 1,667 寬，自己置中是 333.5
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: (0, 1682), column: 1000, pixel: 0.5), 7.5)
        // 文字大小放大，欄變寬，一樣補半條
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: (0, 1682), column: 1500, pixel: 0.5), 7.5)
        // 不在捲動區（或捲軸是疊在上面的）：這一列就是整頁寬，不動
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1682, page: (0, 1682), column: 1000, pixel: 0.5), 0)
        // 外面沒有設整頁的座標空間（預覽視窗）
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: nil, column: 1000, pixel: 0.5), 0)
    }

    /// 視窗只比欄寬一點點：整頁不超過欄寬＋一條捲軸時裡面的欄還貼左，外面的欄留多少空白就補多少；
    /// 再寬裡面自己也開始留空白，固定補半條。左緣一直是同一條線、跟著視窗慢慢變（不會跳）。
    /// 視窗不比欄寬、不設上限的欄：兩邊都貼左，不補
    func testNudgeFollowsTheOutsideColumnNearTheLimit() {
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 985, page: (0, 1000), column: 1000, pixel: 0.5), 0)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 995, page: (0, 1010), column: 1000, pixel: 0.5), 5)     // 外面 5、裡面 0
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1005, page: (0, 1020), column: 1000, pixel: 0.5), 7.5)  // 外面 10、裡面 2.5
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 900, page: (0, 915), column: 1000, pixel: 0.5), 0)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: (0, 1682), column: .infinity, pixel: 0.5), 0)
    }

    /// 只補「從整頁的左緣開始、右邊少一條捲軸」的列。比整頁窄很多（左右分開的窗格）、比整頁寬、
    /// 左緣不在整頁的左緣（縮排過、往左凸出去）都不是捲軸造成的，不動
    func testNudgeIgnoresRowsThatAreNotPageWide() {
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 800, page: (0, 1682), column: 400, pixel: 0.5), 0)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1700, page: (0, 1682), column: 1000, pixel: 0.5), 0)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1666, page: (-8, 1682), column: 1000, pixel: 0.5), 0)
        // 整頁只比欄寬一點、左邊一格窄的窗格
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 500, page: (0, 1010), column: 1000, pixel: 0.5), 0)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 500, page: (0, 1015), column: 1000, pixel: 1), 0)
        // 比整頁窄 48 點
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 976, page: (0, 1024), column: 1000, pixel: 0.5), 0)
        // 比整頁寬、往左凸出去 5 點（欄有沒有上限都一樣）
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 700, page: (5, 690), column: 1000, pixel: 0.5), 0)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 700, page: (5, 690), column: .infinity, pixel: 0.5), 0)
        // 左邊縮 8 點、右邊縮 15 點
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1659, page: (-8, 1682), column: 1000, pixel: 0.5), 0)
        // 往左凸出去 5 點、右邊少 7 點：整頁比欄寬，沒有左緣的條件會補 6
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1670, page: (5, 1682), column: 1000, pixel: 0.5), 0)
    }

    /// 「從整頁的左緣開始」容許不到半個像素的誤差（排版算出來的小數）；到半個像素就不算
    func testNudgeToleratesLessThanHalfAPixelAtTheLeftEdge() {
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: (0.2, 1682), column: 1000, pixel: 0.5), 7.5)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: (-0.2, 1682), column: 1000, pixel: 0.5), 7.5)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: (0.25, 1682), column: 1000, pixel: 0.5), 0)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: (0.4, 1682), column: 1000, pixel: 1), 7)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: (0.5, 1682), column: 1000, pixel: 1), 0)
    }

    /// 「少一條捲軸」最多算到 24 點：剛好 24 補一半，多一點就不補
    func testNudgeStopsAtTheWidestScroller() {
        XCTAssertEqual(PageColumn.widestScroller, 24)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1658, page: (0, 1682), column: 1000, pixel: 0.5), 12)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1657.5, page: (0, 1682), column: 1000, pixel: 0.5), 0)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1657, page: (0, 1682), column: 1000, pixel: 1), 0)
    }

    /// 一般螢幕（一個像素一點）：兩邊的左緣各自對到整數點再相減，補的是整數點，字不會落在半個像素上
    func testNudgeIsWholePixels() {
        // 整頁 1,683：外面 341.5 → 342；裡面的列 1,668：334。補 8
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1668, page: (0, 1683), column: 1000, pixel: 1), 8)
        // 整頁 1,682：外面 341；裡面的列 1,667：333.5 → 334。補 7
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: (0, 1682), column: 1000, pixel: 1), 7)
        // Retina：半點就是一個像素，照實補
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: (0, 1682), column: 1000, pixel: 0.5), 7.5)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1667, page: (0, 1682), column: 1000, pixel: 0), 0)
        // 視窗只比欄寬一點點：外面 5.5 → 6、7.5 → 8，裡面貼左
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 996, page: (0, 1011), column: 1000, pixel: 1), 6)
        XCTAssertEqual(PageColumn.scrollerNudge(rowWidth: 1000, page: (0, 1015), column: 1000, pixel: 1), 8)
    }
}
