import XCTest
@testable import Shiyin

/// 字幕視窗往回看（R132.7、design §106.5）
final class SubtitleLineTests: ShiyinTestCase {
    private func lines(_ count: Int) -> [Recorder.LiveLine] {
        (0..<count).map { .init(start: Double($0) * 10, end: Double($0) * 10 + 9, text: "第 \($0) 句") }
    }

    func testKeepsTheLastFiveMinutes() {
        XCTAssertTrue(SubtitleLine.recent([]).isEmpty)
        XCTAssertEqual(SubtitleLine.recent(lines(5)).count, 5)
        let recent = SubtitleLine.recent(lines(100))
        XCTAssertEqual(recent.count, 31)
        XCTAssertEqual(recent.last?.text, "第 99 句")
    }

    /// 正在往回看：新的一直來，看到的第一句不變
    func testReadingBackKeepsTheTopLine() {
        let all = lines(100), since = SubtitleLine.recent(Array(all[..<60])).first!.id
        XCTAssertEqual(SubtitleLine.recent(all, since: since).first?.id, since)
        XCTAssertEqual(SubtitleLine.recent(all, since: UUID()).count, 31)   // 換了一場，那一句不在了
    }
}
