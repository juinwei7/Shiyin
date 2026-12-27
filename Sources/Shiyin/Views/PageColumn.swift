import SwiftUI

/// 內容欄（R175、design §147）：右邊每一頁的內容跟著視窗變寬，整欄（含左右內距）最寬 `maxWidth` × 文字大小；
/// 視窗再寬就置中，兩邊留一樣的空白。同一頁的標題、工具列、提示條、內容都放進同一欄，左右兩邊才對得齊。
/// 沒有設定：寬度就是跟著視窗（GitHub #72）
enum PageColumn {
    /// 整欄最寬多少（文字大小是「標準」時）。這時逐字稿一行約 56 個中文字、紀錄約 62 個，再寬一行太長不好讀（D291）
    static let maxWidth: CGFloat = 1000

    /// 整頁的座標空間的名字（`pageColumnSpace()` 設在整頁的最外層）
    static let space = "pageColumn"

    /// 這一列比整頁窄最多這麼多才算「少一條捲軸」：系統的捲軸寬 15 點，留一點餘裕。
    /// 窄更多就不是捲軸造成的（左右分開的窗格、縮排過的列），不動。補的是一半，欄內的內距都比它大，內容不會跑到捲軸底下
    static let widestScroller: CGFloat = 24

    /// 欄裡的內容（不含左右內距）最寬多少：內距算在欄寬裡，所以內距不同的列外緣是同一條線
    static func contentWidth(scale: CGFloat, padding: CGFloat, maxWidth: CGFloat = PageColumn.maxWidth) -> CGFloat {
        max(0, maxWidth * scale - padding * 2)
    }

    /// 捲軸一直顯示時（接一般滑鼠的 Mac）捲動區裡面比外面少一條捲軸寬，裡面的欄置中之後比外面的欄偏左半條捲軸：
    /// 回傳這一列要往右補多少，欄的左緣才跟外面的同一條線。視窗不比欄寬時兩邊本來就都貼左，不補。
    /// 只補「從整頁的左緣開始、右邊少一條捲軸」的列；左緣不在整頁的左緣、比整頁窄很多、比整頁寬的都不是捲軸造成的，不動。
    /// - rowWidth: 這一列拿到的寬度
    /// - page: 整頁在這一列的座標裡的左緣和寬度；外面沒有設整頁的座標空間就是 nil
    /// - column: 整欄的寬度（含內距，已經乘文字大小）；不設上限是無限大
    /// - pixel: 一個像素是幾點（一般螢幕 1、Retina 0.5）。兩邊的左緣各自對到像素再相減（排版也是這樣對的，半個像素往上），
    ///   補的量才是整數個像素：一般螢幕上半條捲軸是 7.5 點，直接補的話整頁的字都落在半個像素上、變模糊
    static func scrollerNudge(rowWidth: CGFloat, page: (minX: CGFloat, width: CGFloat)?, column: CGFloat, pixel: CGFloat) -> CGFloat {
        guard let page, pixel > 0 else { return 0 }
        let missing = page.width - rowWidth
        guard abs(page.minX) < pixel / 2, missing > 0, missing <= widestScroller else { return 0 }
        func snap(_ x: CGFloat) -> CGFloat { (x / pixel + 0.5).rounded(.down) * pixel }
        let outside = snap(max(0, (page.width - column) / 2))   // 外面那一欄（整頁寬的列）的左緣
        let inside = snap(max(0, (rowWidth - column) / 2))      // 這一列自己置中的左緣
        return max(0, outside - inside)
    }
}

private struct PageColumnNestedKey: EnvironmentKey {
    static let defaultValue = false
}

extension EnvironmentValues {
    /// 已經在一個內容欄裡面（待確認的卡片裡「沒有待確認的項目」）：外面那一欄補過了，裡面的不再補
    var pageColumnNested: Bool {
        get { self[PageColumnNestedKey.self] }
        set { self[PageColumnNestedKey.self] = newValue }
    }
}

private struct PageColumnModifier: ViewModifier {
    @Environment(\.textScale) private var scale
    @Environment(\.pageColumnNested) private var isNested
    @Environment(\.pixelLength) private var pixel
    let padding: CGFloat
    let maxWidth: CGFloat

    func body(content: Content) -> some View {
        let column = maxWidth * scale
        let nested = isNested
        let pixel = pixel
        return content
            .environment(\.pageColumnNested, true)
            .frame(maxWidth: PageColumn.contentWidth(scale: scale, padding: padding, maxWidth: maxWidth), alignment: .leading)
            .padding(.horizontal, padding)
            .frame(maxWidth: .infinity)
            // 捲動區裡的欄補半條捲軸：只在畫的時候挪，不動排版。不能把整頁的寬度放進 environment 讓每一欄自己算左邊的空白：
            // 拉視窗的每一步整頁的元件都要重新確認一次 environment，工作是純置中的將近兩倍（design §147）
            .visualEffect { view, proxy in
                let page = nested ? nil : proxy.bounds(of: .named(PageColumn.space))
                return view.offset(x: PageColumn.scrollerNudge(rowWidth: proxy.size.width,
                                                               page: page.map { ($0.minX, $0.width) }, column: column, pixel: pixel))
            }
    }
}

extension View {
    /// 放進內容欄。`padding` 是欄內左右的內距（算在欄寬裡，內距不同的列外緣還是對齊）；
    /// 欄寬跟著文字大小放大（design §38.5：一行的字數不變）。底色、分隔線加在這個之後就是整個視窗寬
    func pageColumn(padding: CGFloat, maxWidth: CGFloat = PageColumn.maxWidth) -> some View {
        modifier(PageColumnModifier(padding: padding, maxWidth: maxWidth))
    }

    /// 整頁的座標空間：設在整頁的最外層（主視窗右邊那一欄、「問所有會議」），裡面捲動區的 `pageColumn` 靠它對齊外面的欄。
    /// 這裡開始是新的一頁：從某一欄裡打開的視窗（sheet、popover 會帶著那一欄的 environment）自己設了整頁，裡面的欄照樣補
    func pageColumnSpace() -> some View {
        environment(\.pageColumnNested, false).coordinateSpace(.named(PageColumn.space))
    }
}
