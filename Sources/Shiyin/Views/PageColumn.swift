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

    /// 整頁 `pageWidth` 寬時，欄的左邊留多少空白（取整數點，每一列算出來是同一條線）。不設上限的欄不留
    static func sideMargin(pageWidth: CGFloat, scale: CGFloat, maxWidth: CGFloat = PageColumn.maxWidth) -> CGFloat {
        let column = maxWidth * scale
        guard column.isFinite else { return 0 }
        return max(0, ((pageWidth - column) / 2).rounded(.down))
    }
}

private struct PageWidthKey: EnvironmentKey {
    static let defaultValue: CGFloat? = nil
}

extension EnvironmentValues {
    /// 這一頁整個多寬（`pageWidthSource()` 量的）；外面沒有量就是 nil
    var pageWidth: CGFloat? {
        get { self[PageWidthKey.self] }
        set { self[PageWidthKey.self] = newValue }
    }
}

private struct PageWidthSource: ViewModifier {
    @State private var width: CGFloat?

    func body(content: Content) -> some View {
        content
            .environment(\.pageWidth, width)
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
    }
}

private struct PageColumnModifier: ViewModifier {
    @Environment(\.textScale) private var scale
    @Environment(\.pageWidth) private var pageWidth
    let padding: CGFloat
    let maxWidth: CGFloat

    func body(content: Content) -> some View {
        // 知道整頁多寬時，左邊的空白照整頁算、不是照自己拿到的寬度置中：捲軸一直顯示時（接一般滑鼠的 Mac）
        // 捲動區裡面比外面少一條捲軸寬，各自置中的話裡面的內容會比上面的標題偏左半條捲軸。
        // 兩種寫成同一個結構（只換數字和對齊）：整頁的寬度是畫了才量到的，換結構會把裡面的狀態清掉
        let side = pageWidth.map { PageColumn.sideMargin(pageWidth: $0, scale: scale, maxWidth: maxWidth) }
        return content
            // 欄裡面再放一欄（待確認的卡片裡「沒有待確認的項目」）：外面這一欄已經留過空白，裡面的照自己拿到的寬度就好
            .environment(\.pageWidth, nil)
            .frame(maxWidth: PageColumn.contentWidth(scale: scale, padding: padding, maxWidth: maxWidth), alignment: .leading)
            .padding(.horizontal, padding)
            .padding(.leading, side ?? 0)
            .frame(maxWidth: .infinity, alignment: side == nil ? .center : .leading)
    }
}

extension View {
    /// 放進內容欄。`padding` 是欄內左右的內距（算在欄寬裡，內距不同的列外緣還是對齊）；
    /// 欄寬跟著文字大小放大（design §38.5：一行的字數不變）。底色、分隔線加在這個之後就是整個視窗寬
    func pageColumn(padding: CGFloat, maxWidth: CGFloat = PageColumn.maxWidth) -> some View {
        modifier(PageColumnModifier(padding: padding, maxWidth: maxWidth))
    }

    /// 量這一頁整個多寬，給裡面的 `pageColumn` 算左邊的空白。放在整頁的最外層（主視窗右邊那一欄、「問所有會議」）
    func pageWidthSource() -> some View {
        modifier(PageWidthSource())
    }
}
