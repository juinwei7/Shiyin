import ActivityKit
import SwiftUI
import WidgetKit

/// 錄音中的系統即時動態（R81.13、design §57.5）：小工具 extension，只有一個 ActivityConfiguration。
/// build-app.sh 在 macOS 27.3 以上的 SDK 才編（跟 Sources/Shiyin/LiveActivity/RecordingActivityAttributes.swift 一起），包成 PlugIns/ShiyinLiveActivity.appex。
/// 畫面上沒有固定的字（介面語言跟著主程式送來的提醒），按鈕只有圖示
@main
struct ShiyinLiveActivityBundle: WidgetBundle {
    var body: some Widget {
        RecordingLiveActivity()
    }
}

struct RecordingLiveActivity: Widget {
    var body: some WidgetConfiguration {
        ActivityConfiguration(for: RecordingActivityAttributes.self) { context in
            // 動態島以外的地方（選單列展開、通知中心）
            RecordingPanel(state: context.state, meetingId: context.attributes.meetingId)
                .padding(14)
                .widgetURL(RecordingActivityAttributes.openLink(context.attributes.meetingId))
        } dynamicIsland: { context in
            let state = context.state
            let meetingId = context.attributes.meetingId
            return DynamicIsland {
                DynamicIslandExpandedRegion(.leading) { StatusDot(state: state).padding(.leading, 6) }
                DynamicIslandExpandedRegion(.trailing) { ElapsedText(state: state).font(.title3.monospacedDigit()).padding(.trailing, 6) }
                DynamicIslandExpandedRegion(.bottom) { RecordingControls(state: state, meetingId: meetingId) }
            } compactLeading: {
                StatusDot(state: state)
            } compactTrailing: {
                ElapsedText(state: state).monospacedDigit()
            } minimal: {
                StatusDot(state: state)
            }
            .widgetURL(RecordingActivityAttributes.openLink(meetingId))
        }
    }
}

/// 錄音中紅點、暫停是暫停圖示、有提醒是琥珀色的點（同錄音島，design §57.2）
private struct StatusDot: View {
    let state: RecordingActivityAttributes.ContentState

    var body: some View {
        if state.paused {
            Image(systemName: "pause.fill").foregroundStyle(.secondary)
        } else {
            Circle().fill(state.hint == nil ? Color.red : Color.orange).frame(width: 9, height: 9)
        }
    }
}

/// 經過的時間：錄音中由系統自己跳秒，暫停時停在那裡
private struct ElapsedText: View {
    let state: RecordingActivityAttributes.ContentState

    var body: some View {
        if state.paused {
            Text(Self.format(state.elapsedWhenPaused))
        } else {
            Text(timerInterval: state.timerStart...Date.distantFuture, countsDown: false)
        }
    }

    static func format(_ seconds: Int) -> String {
        let h = seconds / 3600, m = seconds / 60 % 60, s = seconds % 60
        return h > 0 ? String(format: "%d:%02d:%02d", h, m, s) : String(format: "%d:%02d", m, s)
    }
}

/// 展開：提醒那一句和三個按鈕（暫停／繼續、標記重點、停止並轉錄）
private struct RecordingControls: View {
    let state: RecordingActivityAttributes.ContentState
    let meetingId: Int64

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if let hint = state.hint {
                Label(hint, systemImage: state.hintSymbol ?? "exclamationmark.triangle")
                    .font(.caption)
                    .foregroundStyle(.orange)
                    .lineLimit(2)
            }
            HStack(spacing: 10) {
                control(state.paused ? "play.fill" : "pause.fill", state.paused ? "resume" : "pause", label: state.paused ? "繼續" : "暫停")
                control("star", "bookmark", label: "標記重點")
                Spacer(minLength: 0)
                control("stop.fill", "stop", label: "停止並轉錄", tint: .red)
            }
        }
    }

    private func control(_ symbol: String, _ action: String, label: String, tint: Color = .primary) -> some View {
        Link(destination: RecordingActivityAttributes.actionLink(action, meetingId: meetingId)) {
            Image(systemName: symbol)
                .font(.body.weight(.semibold))
                .foregroundStyle(tint)
                .frame(width: 34, height: 28)
                .background(Capsule().fill(.white.opacity(0.14)))
        }
        .accessibilityLabel(label)
    }
}

private struct RecordingPanel: View {
    let state: RecordingActivityAttributes.ContentState
    let meetingId: Int64

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 8) {
                StatusDot(state: state)
                ElapsedText(state: state).font(.title3.monospacedDigit())
                Spacer(minLength: 0)
            }
            RecordingControls(state: state, meetingId: meetingId)
        }
    }
}
