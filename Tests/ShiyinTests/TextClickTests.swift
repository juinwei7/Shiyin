import AppKit
import SwiftUI
import XCTest
@testable import Shiyin

/// ⌥ 點逐字稿的一個字（R183、design §152）：這一點是第幾個字
final class TextClickTests: ShiyinTestCase {
    private struct Probe: View {
        let text: String
        let done: (Text.Layout) -> Void
        var body: some View {
            Text(verbatim: text).font(.system(size: 14)).frame(width: 150, alignment: .leading)
                .onPreferenceChange(Text.LayoutKey.self) { layouts in
                    if let layout = layouts.first?.layout { done(layout) }
                }
        }
    }

    /// 同畫面上的排法（14 點、寬 150，長的會折行）
    @MainActor private func layout(_ text: String) throws -> Text.Layout {
        var found: Text.Layout?
        let host = NSHostingView(rootView: Probe(text: text) { found = $0 })
        host.frame = NSRect(x: 0, y: 0, width: 150, height: 600)
        host.layoutSubtreeIfNeeded()
        let end = Date().addingTimeInterval(2)
        while found == nil, Date() < end { RunLoop.main.run(until: Date().addingTimeInterval(0.01)) }
        return try XCTUnwrap(found)
    }

    /// 每一個字的正中間都問一次，照順序應該是每個字的開頭（換行不算；折行、換行分段、空行、表情）
    @MainActor func testEveryCharacterIsFoundWhereItIs() throws {
        for text in ["今天的會議先看上個月的進度，再討論下個月要做什麼", "第一行\n第二行有字", "甲\n\n乙丙", "\n\n開頭空行", "結尾\n\n",
                     "第一段很長很長很長很長很長很長很長會折行\n第二段也很長很長很長很長很長很長折行\n三", "👨‍👩‍👧家\n😀好", "甲\r\n乙丙", "甲\u{2028}乙丙"] {
            let layout = try layout(text)
            var found: [Int] = []
            for line in layout {
                for run in line {
                    for glyph in run {
                        let box = glyph.typographicBounds.rect
                        found.append(layout.character(at: CGPoint(x: box.midX, y: box.midY), in: text) ?? -1)
                    }
                }
            }
            var starts: [Int] = [], at = 0
            for character in text {
                if !character.isNewline { starts.append(at) }
                at += character.utf16.count
            }
            XCTAssertEqual(found, starts, text.debugDescription)
        }
    }

    /// 字的右邊、下面的空白不是點在字上
    @MainActor func testBlankSpaceIsNoCharacter() throws {
        let text = "短句\n第二行"
        let layout = try layout(text)
        XCTAssertNil(layout.character(at: CGPoint(x: 140, y: 8), in: text))
        XCTAssertNil(layout.character(at: CGPoint(x: 5, y: 200), in: text))
        XCTAssertEqual(layout.character(at: CGPoint(x: 1, y: 8), in: text), 0)
    }
}
