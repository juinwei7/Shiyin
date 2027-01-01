import AppKit
import SwiftUI

/// 逐字稿文字上的點擊：雙擊進編輯（design §79）、⌥ 點一下從那個字播放、右鍵選單知道點在哪個字上（R183、design §152）。
///
/// 可以選取的文字自己處理點擊（選一個詞），SwiftUI 的手勢收不到：蓋一層不接事件的透明 view，app 層級的事件監看收到時
/// 交給游標下面的那一個；第一下、拖曳選字照舊給文字
extension View {
    /// 放在 Text 上（文字從這個 view 的左上角開始排）。text 是畫面上的字
    /// - double：沒按修飾鍵的雙擊，回傳 false（沒做事）時這一下也給文字，照平常選一個詞
    /// - option：⌥ 點一下，點在哪個字上（不在字上是 nil）
    func textClicks(_ text: String, double: @escaping () -> Bool, option: @escaping (ClickedWord?) -> Void) -> some View {
        modifier(TextClicksModifier(text: text, double: double, option: option))
    }
}

/// 點到的字：畫面上的那一段文字、第幾個字（UTF-16 的位置）
struct ClickedWord: Equatable {
    let text: String
    let at: Int
}

private struct TextClicksModifier: ViewModifier {
    let text: String
    let double: () -> Bool
    let option: (ClickedWord?) -> Void
    @State private var question: Question?

    /// 問「這一點（文字左上角算起）是哪個字」
    private final class Question {
        let point: CGPoint
        let answer: (ClickedWord?) -> Void
        init(_ point: CGPoint, _ answer: @escaping (ClickedWord?) -> Void) { (self.point, self.answer) = (point, answer) }
    }

    func body(content: Content) -> some View {
        content
            // 問的時候才在底下排一份看不見的，看每一行、每個字在哪裡：同樣的字、字型、寬度，換行的地方才一樣（自己用別的方法排會差幾個字）。
            // 每一列一直備著的話，兩千句的會議捲動多做 5% 的工作
            .background {
                if let question {
                    content.hidden().accessibilityHidden(true)
                        .onPreferenceChange(Text.LayoutKey.self) { layouts in
                            let at = layouts.first?.layout.character(at: question.point, in: text)
                            DispatchQueue.main.async {
                                guard self.question === question else { return }
                                self.question = nil
                                question.answer(at.map { ClickedWord(text: text, at: $0) })
                            }
                        }
                        .id(ObjectIdentifier(question))
                }
            }
            .overlay(NotInSnapshot { TextClickCatcher(double: double, option: option) { question = Question($0, $1) } })
    }
}

extension Text.Layout {
    /// 這一點是第幾個字（UTF-16 的位置）；在字的右邊、下面的空白是 nil。text 是排的那一段文字
    func character(at point: CGPoint, in text: String) -> Int? {
        guard let first = lazy.compactMap({ $0.first?.characterIndices.first }).first else { return nil }
        // 行和行中間的空隙算比較近的那一行
        func distance(_ rect: CGRect) -> CGFloat { Swift.max(rect.minY - point.y, point.y - rect.maxY, 0) }
        guard let (n, line) = enumerated().min(by: { distance($0.element.typographicBounds.rect) < distance($1.element.typographicBounds.rect) }) else { return nil }
        let rect = line.typographicBounds.rect
        guard distance(rect) <= rect.height / 2, point.x >= rect.minX - 2, point.x <= rect.maxX + 2 else { return nil }
        // 字的位置每一段（換行分開的）從 0 重算：這一行是第幾段，就加上那一段在文字裡的開頭。一段的第一行從 0 開始，空的一段是沒有字的一行
        let paragraph = prefix(n + 1).count { line in line.first?.characterIndices.first.map { first.distance(to: $0) == 0 } ?? true } - 1
        let starts = Self.paragraphStarts(text)
        guard starts.indices.contains(paragraph) else { return nil }
        for run in line {
            for glyph in run {
                let box = glyph.typographicBounds.rect
                if point.x < box.maxX, let index = glyph.characterIndices.first { return starts[paragraph] + first.distance(to: index) }
            }
        }
        return line.last?.last?.characterIndices.first.map { starts[paragraph] + first.distance(to: $0) }
    }

    /// 每一段從第幾個字開始（UTF-16）。最後是換行時，後面還有空的一段
    private static func paragraphStarts(_ text: String) -> [Int] {
        let text = text as NSString
        var starts = [0], end = 0, contentsEnd = 0
        while end < text.length {
            text.getParagraphStart(nil, end: &end, contentsEnd: &contentsEnd, for: NSRange(location: end, length: 0))
            if contentsEnd < end { starts.append(end) }
        }
        return starts
    }
}

private struct TextClickCatcher: NSViewRepresentable {
    let double: () -> Bool
    let option: (ClickedWord?) -> Void
    let ask: (CGPoint, @escaping (ClickedWord?) -> Void) -> Void

    func makeNSView(context: Context) -> CatcherView { CatcherView() }
    func updateNSView(_ view: CatcherView, context: Context) { view.clicks = self }

    final class CatcherView: NSView {
        var clicks: TextClickCatcher?

        override var isFlipped: Bool { true }   // 左上原點，跟排好的文字一樣
        override func hitTest(_ point: NSPoint) -> NSView? { nil }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if window != nil { TextClickRegistry.shared.add(self) }
        }
    }
}

@MainActor
final class TextClickRegistry {
    static let shared = TextClickRegistry()
    private let views = NSHashTable<TextClickCatcher.CatcherView>.weakObjects()
    private var monitor: Any?

    fileprivate func add(_ view: TextClickCatcher.CatcherView) {
        views.add(view)
        guard monitor == nil else { return }
        monitor = NSEvent.addLocalMonitorForEvents(matching: .leftMouseDown) { [weak self] event in
            let flags = event.modifierFlags.intersection([.command, .shift, .option, .control])
            guard let self, flags == .option || (flags.isEmpty && event.clickCount == 2), !FloatingMenuController.shared.isOpen else { return event }
            // ⌥ 點別的 app 後面的視窗是「切過來、藏起原本的」，不是要播
            guard flags.isEmpty || NSApp.takesClicks, event.window?.attachedSheet == nil, !ClickShield.covers(event),
                  let clicks = self.view(at: event)?.clicks else { return event }
            guard flags.isEmpty else {
                self.word(at: event)?(clicks.option)
                event.window?.comeForward()
                return nil
            }
            return clicks.double() ? nil : event
        }
    }

    /// 這一下（⌥ 點、開右鍵選單的那一下）點在哪個字上：叫回傳的函式才去看，不在字上時給 nil。沒點在文字上回傳 nil
    func word(at event: NSEvent?) -> ((@escaping (ClickedWord?) -> Void) -> Void)? {
        guard let event, let view = view(at: event) else { return nil }
        let point = view.convert(event.locationInWindow, from: nil)
        return { [weak view] answer in view?.clicks?.ask(point, answer) }
    }

    private func view(at event: NSEvent) -> TextClickCatcher.CatcherView? {
        guard let window = event.window else { return nil }
        return views.allObjects.first { view in
            view.window === window && !view.isHiddenOrHasHiddenAncestor
                && view.showsPoint(view.convert(event.locationInWindow, from: nil))   // 捲出去的列不算（同 RightClickRegistry）
        }
    }
}

extension NSWindow {
    /// 點擊被事件監看用掉時，系統不會把後面的視窗（設定開在前面）叫上來：自己叫
    func comeForward() {
        if NSApp.isActive, !isKeyWindow { makeKeyAndOrderFront(nil) }
    }
}

extension NSApplication {
    /// 點一下是要做事，不是把後面的視窗叫過來
    var takesClicks: Bool {
        #if DEBUG
        if UserDefaults.standard.bool(forKey: "debugBackgroundClicks") { return true }   // 測試版不搶前景
        #endif
        return isActive
    }
}
