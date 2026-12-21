import ActivityKit
import SwiftUI
import WidgetKit

/// 錄音中的系統即時動態（R81.13、design §57.5）：小工具 extension，只有一個 ActivityConfiguration。
/// build-app.sh 在 macOS 27.3 以上的 SDK 才編（跟 RecordingControlIntent.swift、Sources/Shiyin/LiveActivity/RecordingActivityAttributes.swift 一起），包成 PlugIns/ShiyinLiveActivity.appex。
/// 樣子照錄音島（design §57.2）；字是主程式翻好放在 attributes.labels 的
@main
struct ShiyinLiveActivityBundle: WidgetBundle {
    var body: some Widget {
        RecordingLiveActivity()
    }
}

struct RecordingLiveActivity: Widget {
    var body: some WidgetConfiguration {
        ActivityConfiguration(for: RecordingActivityAttributes.self) { context in
            // 動態島以外的地方（選單列的面板）：同展開的版面，底色固定黑色，白字和白 14% 的膠囊才看得到
            VStack(alignment: .leading, spacing: 12) {
                HStack(spacing: 7) {
                    StatusLabel(state: context.state, labels: context.attributes.labels)
                    Spacer(minLength: 8)
                    ElapsedText(state: context.state).font(.system(size: 13, weight: .semibold).monospacedDigit())
                }
                RecordingControls(state: context.state, attributes: context.attributes)
            }
            .padding(16)
            .foregroundStyle(.white)
            .activityBackgroundTint(.black)
            .activitySystemActionForegroundColor(.white)
        } dynamicIsland: { context in
            let state = context.state
            return DynamicIsland {
                DynamicIslandExpandedRegion(.leading) {
                    StatusLabel(state: state, labels: context.attributes.labels).padding(.leading, 8)
                }
                DynamicIslandExpandedRegion(.trailing) {
                    ElapsedText(state: state).font(.system(size: 13, weight: .semibold).monospacedDigit())
                        .frame(maxWidth: .infinity, alignment: .trailing).padding(.trailing, 8)
                }
                DynamicIslandExpandedRegion(.bottom) {
                    RecordingControls(state: state, attributes: context.attributes).padding(.horizontal, 8).padding(.top, 6)
                }
            } compactLeading: {
                StatusDot(state: state)
            } compactTrailing: {
                ElapsedText(state: state).font(.system(size: 12, weight: .semibold).monospacedDigit())
            } minimal: {
                StatusDot(state: state)
            }
        }
    }
}

/// 同錄音島的琥珀色（深色的 Color.signal）
private let signal = Color(red: 0xE2 / 255, green: 0xAD / 255, blue: 0x3B / 255)

/// 錄音中紅點、暫停是暫停圖示、有提醒是琥珀色的點（同錄音島，design §57.2）
private struct StatusDot: View {
    let state: RecordingActivityAttributes.ContentState

    var body: some View {
        if state.paused {
            Image(systemName: "pause.fill").font(.system(size: 10)).foregroundStyle(.white.opacity(0.8))
        } else {
            Circle().fill(state.hint == nil ? Color.red : signal).frame(width: 8, height: 8)
        }
    }
}

/// 展開的左上：紅點＋「錄音中」或「已暫停」
private struct StatusLabel: View {
    let state: RecordingActivityAttributes.ContentState
    let labels: RecordingActivityAttributes.Labels

    var body: some View {
        HStack(spacing: 7) {
            StatusDot(state: state)
            Text(state.paused ? labels.paused : labels.recording)
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(.white)
                .lineLimit(1)
        }
    }
}

/// 經過的時間：錄音中由系統自己跳秒，暫停時停在那裡
private struct ElapsedText: View {
    let state: RecordingActivityAttributes.ContentState

    var body: some View {
        Group {
            if state.paused {
                Text(Self.format(state.elapsedWhenPaused))
            } else {
                Text(timerInterval: state.timerStart...Date.distantFuture, countsDown: false)
            }
        }
        .foregroundStyle(.white)
    }

    static func format(_ seconds: Int) -> String {
        let h = seconds / 3600, m = seconds / 60 % 60, s = seconds % 60
        return h > 0 ? String(format: "%d:%02d:%02d", h, m, s) : String(format: "%d:%02d", m, s)
    }
}

/// 展開的下半：提醒那一句和按鈕（同錄音島滑過去的那一排）。
/// 排法固定成錄音島放不下時的那一種（「暫停」「打開拾音」只留圖示）：外面包 ViewThatFits 時，系統的島點下去會對到別的按鈕（2026-12-21 實測按「打開拾音」跑成「停止」）
private struct RecordingControls: View {
    let state: RecordingActivityAttributes.ContentState
    let attributes: RecordingActivityAttributes

    var body: some View {
        let labels = attributes.labels, token = attributes.token
        VStack(alignment: .leading, spacing: 10) {
            if let hint = state.hint {
                Label(hint, systemImage: state.hintSymbol ?? "exclamationmark.triangle")
                    .font(.system(size: 12))
                    .foregroundStyle(signal)
                    .lineLimit(2)
            }
            HStack(spacing: 8) {
                ActivityButton(title: state.paused ? labels.resume : labels.pause, symbol: state.paused ? "play.fill" : "pause.fill",
                               iconOnly: true, action: state.paused ? .resume : .pause, token: token)
                ActivityButton(title: state.bookmarked ? labels.bookmarked : labels.bookmark,
                               symbol: state.bookmarked ? "star.fill" : "star", action: .bookmark, token: token)
                ActivityButton(title: labels.open, symbol: "macwindow", iconOnly: true, action: .open, token: token)
                Spacer(minLength: 0)
                ActivityButton(title: labels.stop, symbol: "stop.fill", destructive: true, action: .stop, token: token)
            }
        }
    }
}

/// 錄音島的膠囊按鈕（IslandButton）：11 點圖示＋12 點 medium 白字、白 14% 底，停止是紅底
private struct ActivityButton: View {
    let title: String
    let symbol: String
    var destructive = false
    var iconOnly = false
    let action: RecordingActivityAttributes.Action
    let token: String

    var body: some View {
        Button(intent: RecordingControlIntent(action, token: token)) {
            HStack(spacing: 5) {
                Image(systemName: symbol).font(.system(size: 11))
                if !iconOnly { Text(title).lineLimit(1) }
            }
            .font(.system(size: 12, weight: .medium))
            .foregroundStyle(.white)
            .padding(.horizontal, iconOnly ? 9 : 11)
            .padding(.vertical, 6)
            .background(Capsule().fill(destructive ? Color(red: 0.75, green: 0.2, blue: 0.2) : .white.opacity(0.14)))
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(Text(title))
    }
}
