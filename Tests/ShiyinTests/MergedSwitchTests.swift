import XCTest
@testable import Shiyin

/// 好幾個設定合成一個開關（R181.4、design §150.3）。例子同 Windows 的 MergedSwitchTests
final class MergedSwitchTests: ShiyinTestCase {
    func testOnWhenAnyIsOn() {
        XCTAssertTrue(MergedSwitch.isOn([true, true, true]))
        XCTAssertTrue(MergedSwitch.isOn([false, true, false]))
        XCTAssertFalse(MergedSwitch.isOn([false, false]))
        XCTAssertFalse(MergedSwitch.isOn([]))
    }

    /// 只列「只關掉一部分」的；全開、全關時開關自己就說得清楚
    func testListsOnlyThePartsTurnedOff() {
        XCTAssertEqual(MergedSwitch.off([true, true, false, true, true]), [2])
        XCTAssertEqual(MergedSwitch.off([false, true, false]), [0, 2])
        XCTAssertEqual(MergedSwitch.off([true, true]), [])
        XCTAssertEqual(MergedSwitch.off([false, false]), [])
        XCTAssertEqual(MergedSwitch.off([false]), [])
    }
}
