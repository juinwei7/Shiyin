import AppKit
import XCTest
@testable import Shiyin

/// 自己畫的選單的按鍵、信箱輸入框收進名單（design §140）
@MainActor
final class MenuAndDraftTests: XCTestCase {
    private func key(_ code: UInt16, _ characters: String, _ flags: NSEvent.ModifierFlags = []) -> NSEvent {
        NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: flags, timestamp: 0, windowNumber: 0, context: nil,
                         characters: characters, charactersIgnoringModifiers: characters, isARepeat: false, keyCode: code)!
    }

    /// 選單開著時 Delete、字母、空白鍵不能漏到後面的視窗（Delete 會把選到的會議丟進垃圾桶）；⌘ 開頭的照舊
    func testOpenMenuSwallowsPlainKeys() {
        var closed = 0, chosen = 0
        let state = FloatingMenuState(entries: [.action("一") { chosen += 1 }, .divider, .action("二") { chosen += 10 }]) { closed += 1 }
        XCTAssertTrue(state.handleKey(key(51, "\u{7F}")))
        XCTAssertTrue(state.handleKey(key(0, "a")))
        XCTAssertTrue(state.handleKey(key(49, " ")))
        XCTAssertFalse(state.handleKey(key(12, "q", .command)))
        XCTAssertEqual(closed, 0)
        XCTAssertTrue(state.handleKey(key(125, "")))
        XCTAssertTrue(state.handleKey(key(125, "")))
        XCTAssertEqual(state.highlighted, 2)
        XCTAssertTrue(state.handleKey(key(53, "\u{1B}")))
        XCTAssertEqual(closed, 1)
        XCTAssertEqual(chosen, 0)
    }

    /// 直接按「分享」時，打好的信箱收進名單，不像信箱的字留在輸入框（原本無聲不見、沒收件人照樣分享）
    func testDraftKeepsNamesThatAreNotEmails() {
        var draft = "Amy@example.com, 王小明；bob@example.com amy@example.com", emails = ["amy@example.com"]
        ColleagueEmailsField.take(&draft, into: &emails)
        XCTAssertEqual(emails, ["amy@example.com", "bob@example.com"])
        XCTAssertEqual(draft, "王小明")
    }
}
