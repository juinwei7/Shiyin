import XCTest
@testable import Shiyin

/// 設定的預設值（design §119.2）：同一個鍵在畫面（@AppStorage）各處、在 AppSettings 讀的預設值要一樣。
/// SwiftUI 的 @AppStorage 每個用到的地方都要寫一次預設值，這裡讀原始碼把它們對起來，寫錯一個就紅
final class SettingsDefaultsTests: ShiyinTestCase {
    private var sources: URL {
        URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("Sources/Shiyin")
    }

    /// 每個 @AppStorage：鍵（原始碼裡的寫法）→ 預設值（原始碼裡的寫法）和出現的地方
    private func appStorageDefaults() throws -> [String: [(value: String, place: String)]] {
        var found: [String: [(String, String)]] = [:]
        let pattern = #/@AppStorage\(([^)]+)\)\s+(?:private\s+)?var\s+\w+(?::\s*[\w.]+)?\s*=\s*([^\n/]+)/#
        let files = FileManager.default.enumerator(at: sources, includingPropertiesForKeys: nil)?.compactMap { $0 as? URL } ?? []
        for file in files where file.pathExtension == "swift" {
            let text = try String(contentsOf: file, encoding: .utf8).replacingOccurrences(of: "\r\n", with: "\n")
            for match in text.matches(of: pattern) {
                found[String(match.1).trimmingCharacters(in: .whitespaces), default: []]
                    .append((String(match.2).trimmingCharacters(in: .whitespaces), file.lastPathComponent))
            }
        }
        return found
    }

    func testSameDefaultEverywhere() throws {
        let found = try appStorageDefaults()
        XCTAssertGreaterThan(found.count, 30, "沒讀到 @AppStorage，樣式可能變了")
        for (key, uses) in found {
            let values = Set(uses.map(\.value))
            XCTAssertEqual(values.count, 1, "\(key) 的預設值不一致：\(uses.map { "\($0.place) = \($0.value)" }.joined(separator: "、"))")
        }
    }

    /// AppSettings 裡 `flag(xxxKey, default: …)` 的預設值跟畫面上的 @AppStorage 一樣
    func testMatchesAppSettings() throws {
        let found = try appStorageDefaults()
        let settings = try String(contentsOf: sources.appendingPathComponent("Services/AppSettings.swift"), encoding: .utf8)
        var compared = 0
        for match in settings.matches(of: #/flag\((\w+Key), default: (true|false)\)/#) {
            guard let uses = found["AppSettings.\(match.1)"] else { continue }
            compared += 1
            for use in uses {
                XCTAssertEqual(use.value, String(match.2), "AppSettings.\(match.1)：AppSettings 是 \(match.2)，\(use.place) 是 \(use.value)")
            }
        }
        XCTAssertGreaterThan(compared, 15, "沒對到幾個，樣式可能變了")
    }

    /// 正式轉錄引擎沒選過時照「中文的字」（design §138.1、D265）：簡體 Qwen3-ASR、繁體 Breeze；選過的照選的
    func testTranscriptionEngineDefault() {
        XCTAssertEqual(AppSettings.transcriptionEngine(stored: nil, chineseScript: "simplified"), "qwen")
        XCTAssertEqual(AppSettings.transcriptionEngine(stored: "breeze", chineseScript: "simplified"), "breeze")
        XCTAssertEqual(AppSettings.transcriptionEngine(stored: nil, chineseScript: "traditional"), "breeze")
        XCTAssertEqual(AppSettings.transcriptionEngine(stored: "qwen", chineseScript: "traditional"), "qwen")
        XCTAssertEqual(AppSettings.transcriptionEngine(stored: "server", chineseScript: "simplified"), "server")
        // 不認得的值當沒選過
        XCTAssertEqual(AppSettings.transcriptionEngine(stored: "whisper", chineseScript: "simplified"), "qwen")
    }

    /// 送伺服器轉錄時的引擎偏好（design §36.2、§138.1）：用伺服器轉錄時看改用之前記的本機引擎，是 Qwen3-ASR 才帶
    func testServerEnginePreference() {
        XCTAssertEqual(AppSettings.serverEngine(stored: "server", localEngine: nil, chineseScript: "simplified"), "qwen")
        XCTAssertNil(AppSettings.serverEngine(stored: "server", localEngine: nil, chineseScript: "traditional"))
        XCTAssertNil(AppSettings.serverEngine(stored: "server", localEngine: "breeze", chineseScript: "simplified"))
        XCTAssertEqual(AppSettings.serverEngine(stored: "server", localEngine: "qwen", chineseScript: "traditional"), "qwen")
        XCTAssertEqual(AppSettings.serverEngine(stored: "qwen", localEngine: nil, chineseScript: "traditional"), "qwen")
        XCTAssertNil(AppSettings.serverEngine(stored: "system", localEngine: "qwen", chineseScript: "simplified"))
    }
}
