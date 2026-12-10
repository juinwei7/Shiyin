import XCTest
@testable import Shiyin

/// 下載速度（R159、design §134.1）：固定的時間，數字同 Windows 的 DownloadRateTests
final class DownloadRateTests: ShiyinTestCase {
    func testAverageOverTheLastThreeSecondsAndStall() throws {
        var rate = DownloadRate()
        // 續傳：第一次回報就有 1 MB，只當起點
        rate.record(1_000_000, at: 10)
        XCTAssertNil(rate.bytesPerSecond(at: 10.5), "不到 1 秒不給")
        rate.record(2_000_000, at: 11)
        XCTAssertEqual(rate.bytesPerSecond(at: 11), 1_000_000)
        rate.record(3_000_000, at: 12)
        rate.record(4_000_000, at: 13)
        rate.record(5_000_000, at: 14)
        XCTAssertEqual(rate.bytesPerSecond(at: 14), 1_000_000)
        // 卡住：起點往後移，分母變大
        XCTAssertEqual(try XCTUnwrap(rate.bytesPerSecond(at: 15.5)), 2_000_000 / 3.5, accuracy: 0.001)
        XCTAssertEqual(rate.bytesPerSecond(at: 17), 0)
        XCTAssertEqual(rate.bytesPerSecond(at: 60), 0)
    }

    func testRestartClearsTheHistory() {
        var rate = DownloadRate()
        rate.record(0, at: 0)
        rate.record(4_000_000, at: 2)
        // 位元組變少：重新下載了
        rate.record(100, at: 3)
        XCTAssertNil(rate.bytesPerSecond(at: 3.5))
        rate.record(500_100, at: 4)
        XCTAssertEqual(rate.bytesPerSecond(at: 4), 500_000)
    }

    func testText() {
        XCTAssertEqual(DownloadRate.text(3_400_000), "3.4 MB/s")
        // 單位的字跟系統語言（byte、bytes），只確定是數字 0、不是「Zero KB」
        let zero = DownloadRate.text(0)
        XCTAssertTrue(zero.hasPrefix("0 ") && zero.hasSuffix("/s"), zero)
    }
}
