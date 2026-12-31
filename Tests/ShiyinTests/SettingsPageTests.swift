import XCTest
@testable import Shiyin

/// 設定的頁面（R181.7、R181.8、design §150.6）：以前停在的頁面、分組、搜尋
final class SettingsPageTests: ShiyinTestCase {
    func testOldPagesOpenWhereTheyWereMergedInto() {
        XCTAssertEqual(SettingsPage(stored: "speakers"), .transcription)
        XCTAssertEqual(SettingsPage(stored: "status"), .general)
        XCTAssertEqual(SettingsPage(stored: "glossary"), .provider)
        XCTAssertEqual(SettingsPage(stored: nil), .provider)
        XCTAssertEqual(SettingsPage(stored: "xyz"), .provider)
        for page in SettingsPage.allCases { XCTAssertEqual(SettingsPage(stored: page.rawValue), page) }
    }

    func testEveryPageIsInOneGroup() {
        XCTAssertEqual(SettingsPage.groups.flatMap { $0 }, SettingsPage.allCases)
        XCTAssertEqual(SettingsPage.allCases.count, 8)
    }

    private func pages(_ query: String) -> [SettingsPage] { SettingsPage.allCases.filter { $0.matches(query) } }

    /// 搬走的項目打原本的名稱，找到現在的那一頁
    func testMovedItemsAreFoundOnTheirNewPage() {
        XCTAssertEqual(pages("說話者"), [.transcription])
        XCTAssertEqual(pages("我的聲音"), [.transcription])
        XCTAssertEqual(pages("檢查更新"), [.general])
        XCTAssertEqual(pages("環境檢查"), [.general])
        XCTAssertEqual(pages("聽錯"), [.provider])
        XCTAssertEqual(pages("快捷鍵"), [.recording])
        XCTAssertEqual(pages(""), SettingsPage.allCases)
    }

    /// 平常不出現的、拿掉的不能搜到：搜到了那一頁卻看不到
    func testHiddenOrRemovedItemsAreNotFound() {
        for query in ["下載來源", "Hugging Face", "hf-mirror", "更新網址", "Nemotron", "回音", "翻譯", "顯示方式", "權限", "即時動態", "詞彙表", "自動偵測"] {
            XCTAssertEqual(pages(query), [], query)
        }
    }

    /// 更新網址（R181.10）：存著的跟內建的不一樣才列出來
    func testCustomUpdateFeed() {
        let builtIn = "https://example.com/shiyin-update.json"
        XCTAssertTrue(Updater.usesCustomFeed("https://intra.example.com/shiyin-update.json", builtIn: builtIn))
        XCTAssertFalse(Updater.usesCustomFeed(" \(builtIn) ", builtIn: builtIn))
        XCTAssertFalse(Updater.usesCustomFeed("", builtIn: builtIn))
        XCTAssertFalse(Updater.usesCustomFeed("  ", builtIn: builtIn))
    }
}
