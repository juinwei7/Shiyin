import SwiftUI

/// 好幾個設定合成的一個開關（R181.4、design §150.3）：標題和一行小字；以前只關掉其中幾個的，下面寫出是哪幾個、可以全部打開。
/// 是 Form 的一個 Section 的內容。
struct MergedToggle: View {
    struct Part {
        /// 「以前關掉的：…」裡怎麼叫它
        let name: String
        /// 值由上一層讀好傳進來（不傳 Binding）：上一層的 body 讀到每一個 @AppStorage，別的地方改了才會跟著更新
        let isOn: Bool
        let set: (Bool) -> Void
    }

    let title: LocalizedStringKey
    let caption: LocalizedStringKey
    let parts: [Part]

    var body: some View {
        let values = parts.map(\.isOn)
        Toggle(isOn: Binding(get: { MergedSwitch.isOn(values) }, set: setAll)) {
            Text(title)
            Text(caption)
        }
        let off = MergedSwitch.off(values).map { parts[$0].name }
        if !off.isEmpty {
            SettingsNote(String(localized: "以前關掉的：\(MeetingLanguage.uiList(off))")) {
                Button("全部打開") { setAll(true) }
            }
        }
    }

    private func setAll(_ on: Bool) { parts.forEach { $0.set(on) } }
}

/// 上一列的補充：一行小字，右邊一顆文字按鈕（以前關掉的、不提醒的 app）
struct SettingsNote<Action: View>: View {
    let text: String
    @ViewBuilder let action: Action

    init(_ text: String, @ViewBuilder action: () -> Action) {
        self.text = text
        self.action = action()
    }

    var body: some View {
        HStack {
            Text(text).foregroundStyle(.secondary)
            Spacer()
            action.buttonStyle(.link)
        }
        .font(.callout)
    }
}
