import AppKit
import SwiftUI
import XCTest
@testable import Shiyin

/// 編輯中的清單（整份紀錄的編輯器、範本的自訂段落，design §74）：往上移、刪掉別條時，正在打字的還是同一列
@MainActor
final class EditableRowsTests: XCTestCase {
    func testIDsFollowTheItems() {
        let ids = EditableRowIDs()
        XCTAssertEqual(ids.rows(3).map(\.id), [0, 1, 2])
        ids.swap(1, 0)
        XCTAssertEqual(ids.rows(3).map(\.id), [1, 0, 2])
        ids.remove(0)
        XCTAssertEqual(ids.rows(2).map(\.id), [0, 2])
        XCTAssertEqual(ids.rows(3).map(\.id), [0, 2, 3], "新增的用新的編號，不能跟刪掉的一樣")
        XCTAssertEqual(ids.rows(1).map(\.id), [0])
        XCTAssertEqual(ids.rows(0).map(\.id), [])
    }

    @Observable final class Box {
        var items = ["第一條", "第二條", "第三條"]
        @ObservationIgnored var rows: [Int: EditableRow] = [:]
    }

    struct Rows: View {
        @Bindable var box: Box
        var body: some View {
            VStack {
                EditableRows(items: $box.items, fallback: "") { item, row in
                    let _ = (box.rows[row.index] = row)
                    TextField("內容", text: item)
                }
            }
            .frame(width: 300)
        }
    }

    func testTypingStaysInTheSameRow() throws {
        let box = Box()
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 300, height: 200), styleMask: [.titled], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.contentView = NSHostingView(rootView: Rows(box: box))
        defer { window.contentView = nil }
        func settle() { for _ in 0..<5 { RunLoop.main.run(until: .now + 0.03); window.contentView?.layoutSubtreeIfNeeded() } }
        func fields(_ view: NSView?) -> [NSTextField] { (view as? NSTextField).map { [$0] } ?? (view?.subviews ?? []).flatMap(fields) }
        func type(_ text: String) throws {
            let editor = try XCTUnwrap(window.firstResponder as? NSTextView, "輸入框的焦點不見了")
            editor.insertText(text, replacementRange: NSRange(location: NSNotFound, length: 0))
            settle()
        }
        settle()
        let third = try XCTUnwrap(fields(window.contentView).first { $0.stringValue == "第三條" })
        XCTAssertTrue(window.makeFirstResponder(third))
        (window.firstResponder as? NSTextView)?.setSelectedRange(NSRange(location: 3, length: 0))
        try type("甲")
        XCTAssertEqual(box.items, ["第一條", "第二條", "第三條甲"])
        // 往上移：接著打的還是這一條
        box.rows[2]?.move(1)
        settle()
        try type("乙")
        XCTAssertEqual(box.items, ["第一條", "第三條甲乙", "第二條"])
        // 刪掉前面一條
        box.rows[0]?.delete()
        settle()
        try type("丙")
        XCTAssertEqual(box.items, ["第三條甲乙丙", "第二條"])
    }
}
