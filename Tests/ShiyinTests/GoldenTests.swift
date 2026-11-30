import XCTest
@testable import Shiyin

/// 標準答案的自我比對（design-windows §4、design §115）：用現在的 Mac 程式重算一次 shared/golden/expected，逐檔比對。
/// Mac 改了提示詞、範本、匯出、migration、轉錄的規則卻忘了重跑 dump-golden 時，這裡會紅；
/// Windows 的測試比的是同一份，所以這裡過就表示提交的標準答案是最新的
final class GoldenTests: ShiyinTestCase {
    /// expected/ 裡不是 dump-golden 產生的（要用 fake-llm-server.py 另外錄）
    private static let notGenerated: Set<String> = ["llm/mac-requests.jsonl"]

    @MainActor func testExpectedIsUpToDate() throws {
        let golden = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("shared/golden", isDirectory: true)
        let expected = golden.appendingPathComponent("expected", isDirectory: true)
        let output = Self.home.appendingPathComponent("golden-\(UUID().uuidString)", isDirectory: true)
        GoldenDump.run(fixtures: golden.appendingPathComponent("fixtures.json").path, output: output.path)

        let result = try XCTUnwrap(try JSONSerialization.jsonObject(with: Data(contentsOf: output.appendingPathComponent("result.json"))) as? [String: Any])
        XCTAssertEqual(result["ok"] as? Bool, true, "dump-golden 失敗：\(result["error"] ?? "")")

        let produced = Self.files(under: output).subtracting(["result.json"])
        let committed = Self.files(under: expected).subtracting(Self.notGenerated)
        XCTAssertEqual(produced.subtracting(committed).sorted(), [], "多出來、還沒提交的檔案")
        XCTAssertEqual(committed.subtracting(produced).sorted(), [], "expected 裡有、現在產生不出來的檔案")
        let changed = produced.intersection(committed).sorted().filter {
            (try? Data(contentsOf: output.appendingPathComponent($0))) != (try? Data(contentsOf: expected.appendingPathComponent($0)))
        }
        XCTAssertEqual(changed, [], "跟提交的標準答案不同：改了規則要重跑 dump-golden 並提交 shared/golden/expected（Windows 跟著改）")
    }

    private static func files(under root: URL) -> Set<String> {
        let base = root.standardizedFileURL.path + "/"
        let all = FileManager.default.enumerator(at: root, includingPropertiesForKeys: [.isRegularFileKey])?.allObjects as? [URL] ?? []
        return Set(all.filter { (try? $0.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile) == true }
            .map { String($0.standardizedFileURL.path.dropFirst(base.count)) }.filter { !$0.hasSuffix(".DS_Store") })
    }
}
