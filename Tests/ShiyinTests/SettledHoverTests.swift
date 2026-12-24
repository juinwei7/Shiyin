import XCTest
@testable import Shiyin

/// 捲動中不更新滑過效果（design §141.2）
@MainActor
final class SettledHoverTests: XCTestCase {
    override func setUp() async throws { ScrollActivity.note(at: -100) }

    /// 沒在捲動：跟 onHover 一樣，馬上有、離開馬上沒有
    func testWithoutScrollingIsImmediate() {
        let state = SettledHoverState()
        var seen: [Bool] = []
        state.update(inside: true) { seen.append($0) }
        state.update(inside: true) { seen.append($0) }
        state.update(inside: false) { seen.append($0) }
        XCTAssertEqual(seen, [true, false])
    }

    /// 捲動中從游標底下經過的列：什麼都不變；停下來才顯示游標底下那一列
    func testWaitsUntilScrollingStops() async throws {
        let passing = SettledHoverState(), final = SettledHoverState()
        var passed: [Bool] = [], stayed: [Bool] = []
        ScrollActivity.note()
        passing.update(inside: true) { passed.append($0) }
        passing.update(inside: false) { passed.append($0) }
        final.update(inside: true) { stayed.append($0) }
        XCTAssertEqual(stayed, [])
        // 還在捲：等的時間從最後一次捲動算起。機器太忙時（GitHub 上）睡 70 毫秒會睡過頭，早就算停下來了，驗不到這一段
        for _ in 0..<2 {
            ScrollActivity.note()
            try await Task.sleep(for: .milliseconds(70))
            try XCTSkipIf(ScrollActivity.remaining() == 0, "機器太忙，睡過頭了")
            XCTAssertEqual(stayed, [])
        }
        for _ in 0..<100 where stayed.isEmpty { try await Task.sleep(for: .milliseconds(10)) }
        XCTAssertEqual(stayed, [true])
        XCTAssertEqual(passed, [], "經過的列不更新")
        final.update(inside: false) { stayed.append($0) }
        XCTAssertEqual(stayed, [true, false])
    }

    func testRemaining() {
        ScrollActivity.note(at: 10)
        XCTAssertEqual(ScrollActivity.remaining(at: 10), ScrollActivity.settle, accuracy: 0.0001)
        XCTAssertEqual(ScrollActivity.remaining(at: 11), 0)
    }
}
