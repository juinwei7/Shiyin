import XCTest
@testable import Shiyin

final class TimeAndImportTests: ShiyinTestCase {
    func testTimeString() {
        XCTAssertEqual(TimeFormat.string(0), "00:00")
        XCTAssertEqual(TimeFormat.string(65.9), "01:05")
        XCTAssertEqual(TimeFormat.string(3725), "1:02:05")
    }

    /// 外面來的怪時間不能讓 Int() 當掉（design §20.13）
    func testOddTimesDoNotCrash() {
        XCTAssertEqual(TimeFormat.string(.infinity), "00:00")
        XCTAssertEqual(TimeFormat.string(.nan), "00:00")
        XCTAssertEqual(TimeFormat.string(-5), "00:00")
        XCTAssertEqual(TimeFormat.sane(1e300), 1e9)
        XCTAssertEqual(TimeFormat.subtitle(.infinity, separator: ","), "00:00:00,000")
        XCTAssertEqual(TimeFormat.subtitle(1e300, separator: ".").suffix(4), ".000")
        XCTAssertEqual(TimeFormat.subtitle(62.345, separator: ","), "00:01:02,345")
    }

    func testTimeParse() {
        XCTAssertEqual(TimeFormat.seconds("03:15"), 195)
        XCTAssertEqual(TimeFormat.seconds("[1:02:03]"), 3723)
        XCTAssertEqual(TimeFormat.seconds("03:15–05:20"), 195)
        XCTAssertNil(TimeFormat.seconds("不是時間"))
    }

    func testSubtitleImport() {
        let srt = "1\n00:00:01,000 --> 00:00:03,500\n大家好\n\n2\n00:00:04,000 --> 00:00:06,000\n開始\n開會\n"
        let parsed = TranscriptImporter.parse(srt, ext: "srt")
        XCTAssertEqual(parsed.segments.count, 2)
        XCTAssertEqual(parsed.segments[0].start, 1)
        XCTAssertEqual(parsed.segments[0].end, 3.5)
        XCTAssertEqual(parsed.segments[1].text, "開始 開會")
        XCTAssertEqual(TranscriptImporter.parse("第一行\n\n第二行", ext: "txt").segments.map(\.text), ["第一行", "第二行"])
    }

    /// 時間寫 inf、nan、負的那一段不算（原本 Double("inf") 解得出來，存檔時 Int() 當掉）
    func testSubtitleImportSkipsOddTimes() {
        XCTAssertNil(TranscriptImporter.seconds("inf"))
        XCTAssertNil(TranscriptImporter.seconds("nan"))
        XCTAssertNil(TranscriptImporter.seconds("-1:00"))
        XCTAssertEqual(TranscriptImporter.seconds("01:02.5"), 62.5)
        let vtt = "WEBVTT\n\ninf --> inf\n壞的\n\n00:01.000 --> 00:02.000\n好的\n"
        XCTAssertEqual(TranscriptImporter.parse(vtt, ext: "vtt").segments.map(\.text), ["好的"])
    }
}
