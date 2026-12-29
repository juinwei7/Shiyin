import XCTest
@testable import Shiyin

/// 逐字稿改一句（R105.4、design §79）：那一句在別的地方被改了時框裡的字、存回去的字。例子同 Windows 的 SegmentEditTests
@MainActor
final class SegmentEditTests: ShiyinTestCase {
    private func editing(_ text: String, draft: String? = nil) -> SegmentEditBuffer {
        let edit = SegmentEditBuffer()
        edit.start(text, draft: draft)
        return edit
    }

    func testUntouchedBoxFollowsTheSentence() {
        let edit = editing("今天講進度")
        XCTAssertFalse(edit.isChanged)
        XCTAssertNil(edit.textToSave)
        // 接受了校正建議：框裡換成新的字，直接按儲存不寫
        edit.follow("今天講近度")
        XCTAssertEqual(edit.text, "今天講近度")
        XCTAssertFalse(edit.isChanged)
        XCTAssertNil(edit.textToSave)
        // 接著打
        edit.text = "今天講近度。再補一句"
        XCTAssertTrue(edit.isChanged)
        XCTAssertEqual(edit.textToSave, "今天講近度。再補一句")
    }

    /// 接受之後想改回原本的字：要寫回去，不能因為跟打開編輯時一樣就當成沒改
    func testTypingTheOldTextBackIsAChange() {
        let edit = editing("今天講進度")
        edit.follow("今天講近度")
        edit.text = "今天講進度"
        XCTAssertTrue(edit.isChanged)
        XCTAssertEqual(edit.textToSave, "今天講進度")
    }

    /// 打過字才被改到：留著打的字；刪回原本的樣子也是要存的
    func testTypedTextIsKept() {
        let edit = editing("今天講進度")
        edit.text = "今天講進度x"
        edit.follow("今天講近度")
        XCTAssertEqual(edit.text, "今天講進度x")
        XCTAssertEqual(edit.textToSave, "今天講進度x")
        edit.text = "今天講進度"
        XCTAssertTrue(edit.isChanged)
        XCTAssertEqual(edit.textToSave, "今天講進度")
        // 打的跟現在的字一樣了：沒有東西要存，之後又被改到就跟著換
        edit.text = "今天講近度"
        XCTAssertFalse(edit.isChanged)
        edit.follow("今天講進度")
        XCTAssertEqual(edit.text, "今天講進度")
    }

    /// 上次沒存的草稿：跟那一句現在的字比
    func testDraft() {
        let edit = editing("今天講進度", draft: "今天講進度和預算")
        XCTAssertTrue(edit.isChanged)
        edit.follow("今天講近度")
        XCTAssertEqual(edit.textToSave, "今天講進度和預算")
        XCTAssertFalse(editing("今天講進度", draft: "今天講進度").isChanged)
    }

    /// 頭尾的空白不寫；全部刪掉不能存
    func testBlanks() {
        let edit = editing("今天講進度")
        edit.text = " 今天講進度 "
        XCTAssertTrue(edit.isChanged)
        XCTAssertNil(edit.textToSave)
        edit.text = " 今天講預算 "
        XCTAssertEqual(edit.textToSave, "今天講預算")
        edit.text = "  "
        XCTAssertTrue(edit.isEmpty)
        XCTAssertNil(edit.textToSave)
    }
}
