import SwiftUI

/// 麥克風暫停的時段放在逐字稿的哪裡（R116.7、design §90.2）：同 ScreenPlacement，放在第一個開始時間不早於暫停開始的段落前面
enum MicPausePlacement {
    static func place(_ pauses: [Recorder.MicPause], starts: [Double]) -> (before: [Int: [Recorder.MicPause]], trailing: [Recorder.MicPause]) {
        var before: [Int: [Recorder.MicPause]] = [:]
        var trailing: [Recorder.MicPause] = []
        for pause in pauses {
            if let index = starts.firstIndex(where: { $0 >= pause.start }) { before[index, default: []].append(pause) }
            else { trailing.append(pause) }
        }
        return (before, trailing)
    }
}

/// 逐字稿裡的一列：時間欄是暫停開始的時間，接斜線的麥克風和灰字；寬度、間距跟著那一份逐字稿的時間欄
struct MicPauseRow: View {
    @Environment(\.textScale) private var scale
    let pause: Recorder.MicPause
    var timeWidth: CGFloat = 58
    var spacing: CGFloat = 14
    /// 段落那一列外面的左右內距（逐字稿 10、即時逐字稿 0）
    var inset: CGFloat = 10

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: spacing) {
            Text(TimeFormat.string(pause.start)).contentFont(.callout, monospacedDigit: true).foregroundStyle(.tertiary)
                .frame(width: timeWidth * scale, alignment: .trailing)
            Label { Text(text) } icon: { Image(systemName: "mic.slash") }
                .contentFont(.callout)
                .foregroundStyle(.secondary)
        }
        .padding(.vertical, 4)
        .padding(.horizontal, inset)
        .accessibilityElement(children: .combine)
    }

    private var text: String {
        if let end = pause.end { return String(localized: "到 \(TimeFormat.string(end)) 麥克風暫停中，只錄電腦聲音") }
        return String(localized: "麥克風暫停中，只錄電腦聲音")
    }
}
