import SwiftUI

/// 視窗的一欄（design §141.1）：給多大就多大，不問裡面的內容要多大。
/// SwiftUI 每次有東西變了（一列滑過多一顆「⋯」、捲動換了列、打一個字）都會從視窗最外層重算最小、理想大小，
/// 一路問到頁首、資訊列、播放列；內容本來就是填滿整欄、自己會捲動，問了也用不到。捲動時這一段佔了一半以上的時間
struct ColumnFill: Layout {
    /// 沒說給多大（問理想大小）時的回答；視窗的最小大小由視窗自己的 `.frame(minWidth:minHeight:)` 決定
    static let ideal = CGSize(width: 900, height: 620)

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        proposal.replacingUnspecifiedDimensions(by: Self.ideal)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        for view in subviews {
            view.place(at: CGPoint(x: bounds.midX, y: bounds.midY), anchor: .center, proposal: ProposedViewSize(bounds.size))
        }
    }

    // 對齊線也不問內容：預設會把每一個子 view 的都問一遍再合起來
    func explicitAlignment(of guide: HorizontalAlignment, in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGFloat? { nil }
    func explicitAlignment(of guide: VerticalAlignment, in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGFloat? { nil }
}
