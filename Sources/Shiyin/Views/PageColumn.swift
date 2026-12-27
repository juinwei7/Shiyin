import SwiftUI

/// 內容欄（R175、design §147）：右邊每一頁的內容跟著視窗變寬，整欄（含左右內距）最寬 `maxWidth` × 文字大小；
/// 視窗再寬就置中，兩邊留一樣的空白。同一頁的標題、工具列、提示條、內容都放進同一欄，左右兩邊才對得齊。
/// 沒有設定：寬度就是跟著視窗（GitHub #72）
enum PageColumn {
    /// 整欄最寬多少（文字大小是「標準」時）。這時逐字稿一行約 56 個中文字、紀錄約 62 個，再寬一行太長不好讀（D291）
    static let maxWidth: CGFloat = 1000

    /// 欄裡的內容（不含左右內距）最寬多少：內距算在欄寬裡，所以內距不同的列外緣是同一條線
    static func contentWidth(scale: CGFloat, padding: CGFloat, maxWidth: CGFloat = PageColumn.maxWidth) -> CGFloat {
        max(0, maxWidth * scale - padding * 2)
    }
}

private struct PageColumnModifier: ViewModifier {
    @Environment(\.textScale) private var scale
    let padding: CGFloat
    let maxWidth: CGFloat

    func body(content: Content) -> some View {
        content
            .frame(maxWidth: PageColumn.contentWidth(scale: scale, padding: padding, maxWidth: maxWidth), alignment: .leading)
            .padding(.horizontal, padding)
            .frame(maxWidth: .infinity)
    }
}

extension View {
    /// 放進內容欄。`padding` 是欄內左右的內距（算在欄寬裡，內距不同的列外緣還是對齊）；
    /// 欄寬跟著文字大小放大（design §38.5：一行的字數不變）。底色、分隔線加在這個之後就是整個視窗寬
    func pageColumn(padding: CGFloat, maxWidth: CGFloat = PageColumn.maxWidth) -> some View {
        modifier(PageColumnModifier(padding: padding, maxWidth: maxWidth))
    }
}
