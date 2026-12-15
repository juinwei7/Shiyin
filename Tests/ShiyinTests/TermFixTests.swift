import XCTest
@testable import Shiyin

/// 在紀錄、標題改字之後建議一起改逐字稿（R163、design §137）：照共用的例子（shared/fixtures/term-fix.json，Windows 也照這份比）
final class TermFixTests: ShiyinTestCase {
    func testOffersMatchFixture() throws {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("shared/fixtures/term-fix.json")
        let root = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
        for item in try XCTUnwrap(root["cases"] as? [[String: Any]]) {
            let name = item["name"] as? String ?? ""
            let transcript = item["transcript"] as? [String] ?? []
            let got = TermFix.offer(old: item["old"] as? String ?? "", new: item["new"] as? String ?? "") { word in
                transcript.count { $0.contains(word) }
            }
            if let want = item["expected"] as? [String: Any] {
                XCTAssertEqual(got, TermFix.Offer(from: want["from"] as? String ?? "", to: want["to"] as? String ?? "",
                                                  segments: want["segments"] as? Int ?? -1), name)
            } else {
                XCTAssertNil(got, name)
            }
        }
    }
}
