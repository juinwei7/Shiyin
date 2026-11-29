import SwiftUI

/// 不用強調色的分段選擇（R139.4、design §111）：淡灰的底，選到的那一段是灰色的圓角塊、字是一般的顏色。
/// 系統的分段控制在視窗是前景時一定塗成 app 的強調色（青瓷綠），內容區的分段一律用這個
struct QuietSegmentedPicker<Value: Hashable>: View {
    /// 輔助使用唸的名字（原本 Picker 的標題）
    var name: String = ""
    let options: [(Value, String)]
    @Binding var selection: Value

    var body: some View {
        HStack(spacing: 2) {
            ForEach(options, id: \.0) { value, title in
                let on = selection == value
                Button { selection = value } label: {
                    Text(title)
                        .padding(.horizontal, 10)
                        .padding(.vertical, 3)
                        .foregroundStyle(on ? Color.primary : Color.secondary)
                        .background(on ? Color.primary.opacity(0.12) : .clear, in: RoundedRectangle(cornerRadius: 5))
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(on ? .isSelected : [])
            }
        }
        .padding(2)
        .background(Color.primary.opacity(0.05), in: RoundedRectangle(cornerRadius: 7))
        .fixedSize()
        .accessibilityElement(children: .contain)
        .accessibilityLabel(Text(name))
    }
}
