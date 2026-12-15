import XCTest
@testable import Shiyin

/// 紀錄頁分批畫的塊（design §21.12）：第一次畫幾塊、每個議題和自訂段落在第幾塊。算錯的話後面的段落不會出現
final class NotesBlocksTests: XCTestCase {
    private func items(_ n: Int) -> [MeetingNotes.Item] { (0..<n).map { .init(text: "第 \($0) 條") } }

    private func topics(_ points: [Int]) -> [MeetingNotes.Topic] {
        points.enumerated().map { .init(title: "議題 \($0.offset)", start: "", points: items($0.element)) }
    }

    func testInitialFillsAboutOneScreen() {
        // 摘要 13 條不夠 24 條，加上決議 18 條：先畫兩塊
        XCTAssertEqual(NotesBlocks(MeetingNotes(summary: items(13), decisions: items(18), actionItems: [], openQuestions: items(8))).initial, 2)
        // 摘要就超過：只畫摘要
        XCTAssertEqual(NotesBlocks(MeetingNotes(summary: items(30), decisions: items(18))).initial, 1)
        // 沒有摘要、決議（空的段落也算一塊）：累積到議題
        var notes = MeetingNotes()
        notes.topics = topics([5, 5, 5, 5, 5, 5])   // 每個議題 6 條（名稱算一條），四個一塊是 24 條
        XCTAssertEqual(NotesBlocks(notes).initial, 5)
        // 很短的紀錄：全部一次畫完
        let short = NotesBlocks(MeetingNotes(summary: items(3), decisions: items(2)))
        XCTAssertEqual(short.initial, short.count)
    }

    func testEveryTopicAndCustomSectionHasABlock() {
        var notes = MeetingNotes(summary: items(2))
        notes.topics = topics(Array(repeating: 2, count: 9))
        notes.custom = [.init(title: "風險", items: items(2)), .init(title: "下次", items: items(1))]
        let blocks = NotesBlocks(notes)
        // 9 個議題：4、4、1 三塊；自訂段落各一塊
        XCTAssertEqual(blocks.topicBlocks, 3)
        XCTAssertEqual(blocks.count, 4 + 3 + 2)
        XCTAssertEqual((0..<9).map(blocks.topic), [4, 4, 4, 4, 5, 5, 5, 5, 6])
        XCTAssertEqual(blocks.custom(0), 7)
        XCTAssertEqual(blocks.custom(1), 8)
        // 最後一塊的編號比總數小：畫到 count 塊時每一段都畫了
        XCTAssertLessThan(blocks.custom(1), blocks.count)
        XCTAssertLessThan(blocks.topic(8), blocks.count)
    }

    func testEmptyNotes() {
        let blocks = NotesBlocks(MeetingNotes())
        XCTAssertEqual(blocks.count, 4)
        XCTAssertEqual(blocks.initial, 4)
    }
}
