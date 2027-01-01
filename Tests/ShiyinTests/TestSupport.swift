import Foundation
import XCTest
@testable import Shiyin

/// 所有測試的基底：測試不能碰使用者的資料（同 Windows 的 TempHome）。
/// `Paths.home` 是第一次用到時才讀 SHIYIN_HOME，所以要在任何測試開始前設好；每個測試類別都繼承這個，class setUp 最先跑
class ShiyinTestCase: XCTestCase {
    static let home: URL = {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("ShiyinTests-\(UUID().uuidString)", isDirectory: true)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        setenv("SHIYIN_HOME", url.path, 1)
        atexit { try? FileManager.default.removeItem(at: ShiyinTestCase.home) }   // 跑完整份刪掉，不然一次留幾 MB
        return url
    }()

    override class func setUp() {
        super.setUp()
        _ = home
        // 測試的主程式（xctest）沒有拾音的語系：固定當成繁體中文介面（標準答案是這樣產生的）
        MeetingLanguage.testInterface = "zh-Hant"
        // 萬一有人在設環境變數之前就用到 Paths（例如測試檔最上層的全域變數）：直接停，不要寫進真的資料夾
        precondition(Paths.home.standardizedFileURL.path == home.standardizedFileURL.path, "Paths.home 不在測試的暫存資料夾：\(Paths.home.path)")
    }

    /// 一個全新的暫存資料庫（跑完所有 migration）
    func makeDatabase() throws -> AppDatabase {
        let folder = Self.home.appendingPathComponent("db-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return try AppDatabase(path: folder.appendingPathComponent("shiyin.sqlite").path)
    }

    func insertMeeting(_ db: AppDatabase, title: String = "測試會議") throws -> Int64 {
        try db.insertMeeting(Meeting(meetingDate: "2026-12-01", sourceFilename: title, templateId: "general", source: "import"),
                             audioExtension: nil).id!
    }
}
