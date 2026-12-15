import XCTest
@testable import Shiyin

/// 紀錄頁分批畫的塊（design §21.12）：第一次畫幾塊、每一段在第幾塊、空的段落不算。算錯的話後面的段落不會出現
final class NotesBlocksTests: XCTestCase {
    private func items(_ n: Int) -> [MeetingNotes.Item] { (0..<n).map { .init(text: "第 \($0) 條") } }

    private func topics(_ points: [Int]) -> [MeetingNotes.Topic] {
        points.enumerated().map { .init(title: "議題 \($0.offset)", start: "", points: items($0.element)) }
    }

    func testInitialFillsAboutOneScreen() {
        // 摘要 13 條不夠 24 條，加上決議 18 條：先畫兩塊（沒有待辦，不算一塊）
        let blocks = NotesBlocks(MeetingNotes(summary: items(13), decisions: items(18), actionItems: [], openQuestions: items(8)))
        XCTAssertEqual(blocks.kinds, [.summary, .decisions, .openQuestions])
        XCTAssertEqual(blocks.initial, 2)
        // 摘要就超過：只畫摘要
        XCTAssertEqual(NotesBlocks(MeetingNotes(summary: items(30), decisions: items(18))).initial, 1)
        // 只有議題：每個議題 6 條（名稱算一條），四個一組是 24 條
        var notes = MeetingNotes()
        notes.topics = topics([5, 5, 5, 5, 5, 5])
        XCTAssertEqual(NotesBlocks(notes).kinds, [.topics(0), .topics(1)])
        XCTAssertEqual(NotesBlocks(notes).initial, 1)
        // 很短的紀錄：全部一次畫完
        let short = NotesBlocks(MeetingNotes(summary: items(3), decisions: items(2)))
        XCTAssertEqual(short.initial, short.count)
    }

    func testEverySectionHasABlockInOrder() {
        var notes = MeetingNotes(summary: items(2))
        notes.topics = topics(Array(repeating: 2, count: 9))
        notes.custom = [.init(title: "風險", items: items(2)), .init(title: "空的", items: []), .init(title: "下次", items: items(1))]
        let blocks = NotesBlocks(notes)
        // 9 個議題分成 4、4、1 三組；空的自訂段落不算
        XCTAssertEqual(blocks.kinds, [.summary, .topics(0), .topics(1), .topics(2), .custom(0), .custom(2)])
        XCTAssertEqual((0..<9).map(NotesBlocks.topic), [.topics(0), .topics(0), .topics(0), .topics(0), .topics(1), .topics(1), .topics(1), .topics(1), .topics(2)])
        // 畫到第 3 塊：摘要、前兩組議題
        XCTAssertTrue(blocks.shows(.summary, within: 3))
        XCTAssertTrue(blocks.shows(.topics(1), within: 3))
        XCTAssertFalse(blocks.shows(.topics(2), within: 3))
        XCTAssertFalse(blocks.shows(.custom(0), within: 3))
        // 畫到全部：每一段都畫，空的、沒有的段落不畫
        for kind in blocks.kinds { XCTAssertTrue(blocks.shows(kind, within: blocks.count)) }
        XCTAssertFalse(blocks.shows(.custom(1), within: .max))
        XCTAssertFalse(blocks.shows(.decisions, within: .max))
    }

    func testEmptyNotes() {
        let blocks = NotesBlocks(MeetingNotes())
        XCTAssertEqual(blocks.count, 0)
        // 第一次畫的塊數不小於總數：迴圈不會跑、頁尾照常出現
        XCTAssertGreaterThanOrEqual(blocks.initial, blocks.count)
        XCTAssertFalse(blocks.shows(.summary, within: .max))
    }
}
