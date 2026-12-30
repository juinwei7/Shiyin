import XCTest
@testable import Shiyin

/// 雲端紀錄同步時某一場失敗了（design §117.3）：排最後、連三場才停、不用做了的不算。Windows 的 RoundFailuresTests 同樣的情況
final class RoundFailuresTests: XCTestCase {
    private func begin(_ failures: inout RoundFailures, _ ids: String...) -> [String] { failures.begin(.audio, ids) { $0 } }

    func testFailedOnesGoLastKeepingTheirOrder() {
        var f = RoundFailures()
        XCTAssertEqual(begin(&f, "a", "b", "c", "d"), ["a", "b", "c", "d"])
        XCTAssertTrue(f.failed(.audio, "a", retry: true))
        f.succeeded(.audio, "b")
        XCTAssertTrue(f.failed(.audio, "c", retry: true))
        XCTAssertEqual(begin(&f, "a", "b", "c", "d"), ["b", "d", "a", "c"])
        XCTAssertEqual(f.failing.count, 2)
        f.succeeded(.audio, "a")
        XCTAssertEqual(begin(&f, "a", "c"), ["a", "c"])
        XCTAssertEqual(f.failing.count, 1)
    }

    /// 前三場一直壞：下一輪換最久沒試的先，後面那幾場修好了輪得到
    func testFailedOnesTakeTurns() {
        var f = RoundFailures()
        let all = ["a", "b", "c", "d", "e", "f"]
        for expected in [all, ["d", "e", "f", "a", "b", "c"], all, ["d", "e", "f", "a", "b", "c"]] {
            let order = f.begin(.audio, all) { $0 }
            XCTAssertEqual(order, expected)
            for id in order.prefix(3) { _ = f.failed(.audio, id, retry: true) }
        }
    }

    func testStopsAfterThreeInARowOnly() {
        var f = RoundFailures()
        _ = begin(&f, "a", "b", "c", "d", "e", "f")
        XCTAssertTrue(f.failed(.audio, "a", retry: true))
        XCTAssertTrue(f.failed(.audio, "b", retry: true))
        f.succeeded(.audio, "c")
        XCTAssertTrue(f.failed(.audio, "d", retry: true))
        XCTAssertTrue(f.failed(.audio, "e", retry: true))
        XCTAssertFalse(f.failed(.audio, "f", retry: true))
        // 下一段重新數
        _ = f.begin(.push, ["x"]) { $0 }
        XCTAssertTrue(f.failed(.push, "x", retry: true))
    }

    func testForgetsWhatNoLongerNeedsDoing() {
        var f = RoundFailures()
        _ = begin(&f, "a", "b")
        _ = f.failed(.audio, "a", retry: true)
        _ = f.failed(.audio, "b", retry: true)
        _ = f.failed(.pull, "a", retry: true)
        _ = begin(&f, "b", "c")   // a 刪掉了
        XCTAssertFalse(f.failing.contains(.init(stage: .audio, id: "a")))
        XCTAssertTrue(f.failing.contains(.init(stage: .audio, id: "b")))
        XCTAssertTrue(f.failing.contains(.init(stage: .pull, id: "a")))   // 別段的不動
        // 拉的時候一頁一頁來：這一頁沒有的不是不用做了
        _ = f.begin(.pull, ["z"], whole: false) { $0 }
        XCTAssertTrue(f.failing.contains(.init(stage: .pull, id: "a")))
        f.forget(.pull, "a")
        XCTAssertFalse(f.failing.contains(.init(stage: .pull, id: "a")))
    }

    /// 再試也一樣的，三次之後不再試（還算沒辦法同步）；伺服器、連線的問題一直試。每一段分開記
    func testGivesUpOnlyWhenTryingAgainIsHopeless() {
        var f = RoundFailures()
        for _ in 0..<3 {
            XCTAssertTrue(begin(&f, "a", "b").contains("a"))
            XCTAssertFalse(f.givenUp(.audio, "a"))
            _ = f.failed(.audio, "a", retry: false)
        }
        XCTAssertTrue(f.givenUp(.audio, "a"))
        XCTAssertEqual(begin(&f, "a", "b"), ["b"])
        XCTAssertEqual(f.failing, [.init(stage: .audio, id: "a")])
        // 只有錄音不再試：改的字照樣上傳
        XCTAssertEqual(f.begin(.push, ["a"]) { $0 }, ["a"])
        for _ in 0..<5 { _ = f.failed(.audio, "d", retry: true) }
        XCTAssertFalse(f.givenUp(.audio, "d"))
    }

    /// 設定頁寫的原因：還沒好的裡面最近一次失敗的；那一場好了就換成別場的，不會留著已經好了的原因
    func testReasonIsTheLatestOneStillFailing() {
        var f = RoundFailures()
        XCTAssertEqual(f.reason, "")
        _ = f.failed(.push, "a", retry: true, reason: "甲")
        _ = f.failed(.audio, "b", retry: true, reason: "乙")
        XCTAssertEqual(f.reason, "乙")
        _ = f.failed(.push, "a", retry: true, reason: "丙")
        XCTAssertEqual(f.reason, "丙")
        f.succeeded(.push, "a")
        XCTAssertEqual(f.reason, "乙")
        f.forget(.audio, "b")
        XCTAssertEqual(f.reason, "")
    }

    /// 不再試的那一場，這一段一度不用做（正在重新轉錄）、換了一份錄音：重新算三次
    func testStartsOverWhenTheWorkChanged() {
        let changes: [(inout RoundFailures) -> Void] = [{ _ = $0.begin(.audio, ["b"]) { $0 } }, { $0.forget(.audio, "a") }]
        for change in changes {
            var f = RoundFailures()
            for _ in 0..<3 { _ = f.failed(.audio, "a", retry: false) }
            XCTAssertEqual(begin(&f, "a", "b"), ["b"])
            change(&f)
            XCTAssertEqual(begin(&f, "a", "b"), ["a", "b"])
            _ = f.failed(.audio, "a", retry: false)
            XCTAssertFalse(f.givenUp(.audio, "a"))
        }
    }
}
