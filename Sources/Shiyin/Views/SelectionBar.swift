import AppKit
import SwiftUI

/// 逐字稿選了哪幾句（R182、design §151）。只有每一列的底、下面那一條讀它：點一句不用重算整份逐字稿（同 PlayingSegment）
@MainActor @Observable
final class SentencePicker {
    var selection = SentenceSelection()
    #if DEBUG
    /// 控制通道的 state 看選了哪幾句
    static weak var debugCurrent: SentencePicker?
    #endif
}

/// 選取中下面那一條：已選幾句、拷貝、是誰說的、刪除、結束（R182.3）
struct SelectionBar: View {
    @Environment(AppModel.self) private var model
    let picker: SentencePicker
    let meetingId: Int64
    /// 沒有辨識說話者的會議不放「是誰說的」
    let hasSpeakers: Bool
    /// ⌘A：畫面上列出來的全部
    let listed: () -> [Int64]
    let copy: () -> Void
    let speakers: () -> [MenuEntry]
    let delete: () -> Void
    @State private var copied = false
    @State private var box = MenuAnchorBox()

    /// 提示（NoticeToast）平常就在這個位置：這一條出現時往上讓
    private static let lift: CGFloat = 60

    var body: some View {
        if picker.selection.isOn {
            let count = picker.selection.ids.count
            HStack(spacing: 2) {
                Group {
                    if count == 0 { Text("點一下要選的句子").foregroundStyle(.secondary) } else { Text("已選 \(count) 句").monospacedDigit() }
                }
                .font(.system(size: 13, weight: .medium))
                .padding(.leading, 10)
                .padding(.trailing, 6)
                Divider().frame(height: 18)
                Group {
                    SelectionBarButton(title: copied ? String(localized: "已拷貝") : String(localized: "拷貝"),
                                       icon: copied ? "checkmark" : "doc.on.doc", help: String(localized: "拷貝選取的句子（⌘C）"), action: performCopy)
                    if hasSpeakers {
                        SelectionBarButton(title: String(localized: "是誰說的"), icon: "person", chevron: true,
                                           help: String(localized: "把選取的句子改成別人說的")) {
                            if let view = box.view { FloatingMenuController.shared.show(speakers(), below: view) }
                        }
                        .background(MenuAnchor(box: box))
                    }
                    SelectionBarButton(title: String(localized: "刪除"), icon: "trash", destructive: true,
                                       help: String(localized: "刪除選取的句子（Delete），可以復原"), action: delete)
                }
                .disabled(count == 0)
                SelectionBarButton(title: String(localized: "結束選取"), icon: "xmark", iconOnly: true, help: String(localized: "結束選取（Esc）")) {
                    picker.selection.end()
                }
            }
            .padding(5)
            .floatingPanelChrome()
            .background(NotInSnapshot { ClickShield() })
            .background(NotInSnapshot { SelectionKeys(end: { picker.selection.end() }, delete: { if count > 0 { delete() } },
                                                      copy: { if count > 0 { performCopy() } }, all: { picker.selection.selectAll(listed()) }) })
            .fixedSize()
            .accessibilityElement(children: .contain)
            .accessibilityLabel(Text("選取的句子"))
            .padding(.bottom, 14)
            // 選到一半：別台的版本先不套用，不然句子換掉、選好的都不見
            .holdsCloudUpdates(meetingId, while: true)
            .onAppear { model.noticeLift = Self.lift }
            .onDisappear { model.noticeLift = 0 }
        }
    }

    private func performCopy() {
        copy()
        copied = true
        Task {
            try? await Task.sleep(for: .seconds(1.5))
            copied = false
        }
    }
}

/// 「回到播放位置」：選取中不出現（這時不跟著播放捲，一捲就會點到別句）
struct ReturnToPlayback: View {
    let picker: SentencePicker
    let action: () -> Void

    var body: some View {
        if !picker.selection.isOn {
            Button("回到播放位置", systemImage: "scope", action: action)
                .background(NotInSnapshot { ClickShield() })
                .padding(12)
        }
    }
}

private struct SelectionBarButton: View {
    @Environment(\.isEnabled) private var isEnabled
    let title: String
    let icon: String
    var iconOnly = false
    var chevron = false
    var destructive = false
    var help = ""
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 5) {
                Image(systemName: icon).font(.system(size: 12.5, weight: .regular)).frame(width: 16)
                if !iconOnly { Text(verbatim: title).font(.system(size: 13)) }
                if chevron { Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold)).foregroundStyle(.secondary) }
            }
            .foregroundStyle(destructive ? Color.red : Color.primary)
            .padding(.horizontal, iconOnly ? 6 : 9)
            .frame(height: 28)
            .background(Color.primary.opacity(hovering && isEnabled ? 0.07 : 0), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
            .contentShape(Rectangle())
            .opacity(isEnabled ? 1 : 0.35)
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .help(help)
        .accessibilityLabel(Text(verbatim: title))
    }
}

/// 選取中的鍵盤（R182.4）：Esc 結束、Delete 刪除、⌘C 拷貝、⌘A 全選。選取的句子不是第一回應者，用 app 層級的事件監看；
/// 只在這一條出現時裝著、只看這個視窗的，游標在輸入框（搜尋、筆記）時照舊給它
private struct SelectionKeys: NSViewRepresentable {
    let end: () -> Void
    let delete: () -> Void
    let copy: () -> Void
    let all: () -> Void

    func makeNSView(context: Context) -> KeyView { KeyView() }
    func updateNSView(_ view: KeyView, context: Context) { view.keys = self }

    final class KeyView: NSView {
        var keys: SelectionKeys?
        private var monitor: Any?

        override func hitTest(_ point: NSPoint) -> NSView? { nil }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if let monitor { NSEvent.removeMonitor(monitor) }
            monitor = nil
            guard window != nil else { return }
            monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
                self?.handle(event) == true ? nil : event
            }
        }

        private func handle(_ event: NSEvent) -> Bool {
            // 選單開著時 Esc、方向鍵是選單的
            guard let keys, let window, event.window === window, !(window.firstResponder is NSText), !FloatingMenuController.shared.isOpen else { return false }
            let flags = event.modifierFlags.intersection([.command, .shift, .option, .control])
            switch (event.keyCode, flags) {
            case (53, []): keys.end()
            case (51, []), (51, .command), (117, []):
                keys.delete()
                DeleteKey.deletedSentences = .now
            default:
                guard flags == .command else { return false }
                switch event.characters?.lowercased() {   // 按著 ⌘ 的字元：注音、Dvorak 的鍵盤也是 c、a
                case "c": keys.copy()
                case "a": keys.all()
                default: return false
                }
            }
            return true
        }
    }
}

/// 會把會議移到垃圾桶的 Delete、⌘⌫：按住不放的不算（移走一場會接著選下一場，一直移下去）；剛用鍵盤刪掉句子的一秒內也不算
/// （選取結束了，多按的那一下會落到側欄、選單列）
@MainActor
enum DeleteKey {
    static var deletedSentences = Date.distantPast

    static var isExtra: Bool {
        guard let event = NSApp.currentEvent, event.type == .keyDown else { return false }
        return event.isARepeat || Date.now.timeIntervalSince(deletedSentences) < 1
    }
}

/// 選取中蓋在句子上：游標是箭頭，不是選字的工字游標；點擊由 RowClicks 接
struct SelectingCover: View {
    let picker: SentencePicker

    var body: some View {
        if picker.selection.isOn { Color.clear.contentShape(Rectangle()).pointerStyle(.default) }
    }
}
