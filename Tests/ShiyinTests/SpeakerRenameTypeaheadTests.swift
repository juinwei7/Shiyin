import XCTest
@testable import Shiyin

final class SpeakerRenameTypeaheadTests: ShiyinTestCase {
    private let people: [SpeakerRename.PersonSuggestion] = [
        .init(id: 3, name: "陳美玲"),
        .init(id: 1, name: "王小明"),
        .init(id: 4, name: "Amy"),
        .init(id: 2, name: "bob"),
        .init(id: 5, name: "Alice"),
    ]

    /// 重新命名說話者的人物建議（R160.2）：沒打字時列出全部，照名字不分大小寫排序
    func testEmptyQueryListsEveryoneSortedByName() {
        XCTAssertEqual(SpeakerRename.peopleSuggestions(people, query: "").map(\.name),
                       ["Alice", "Amy", "bob", "王小明", "陳美玲"])
        XCTAssertEqual(SpeakerRename.peopleSuggestions(people, query: "   ").map(\.name),
                       ["Alice", "Amy", "bob", "王小明", "陳美玲"])
    }

    /// 打字後依子字串過濾，比對前去頭尾空白，大小寫不分
    func testQueryFiltersByCaseInsensitiveSubstringAfterTrim() {
        XCTAssertEqual(SpeakerRename.peopleSuggestions(people, query: "  ALI  ").map(\.name), ["Alice"])
        XCTAssertEqual(SpeakerRename.peopleSuggestions(people, query: "明").map(\.name), ["王小明"])
        XCTAssertEqual(SpeakerRename.peopleSuggestions(people, query: "美").map(\.name), ["陳美玲"])
        XCTAssertEqual(SpeakerRename.peopleSuggestions(people, query: "a").map(\.name), ["Alice", "Amy"])
        XCTAssertEqual(SpeakerRename.peopleSuggestions(people, query: "xyz").map(\.name), [])
    }

    /// 沒有人物時是空的（畫面維持只有輸入框）
    func testEmptyPeopleYieldsNoSuggestions() {
        let none: [SpeakerRename.PersonSuggestion] = []
        XCTAssertEqual(SpeakerRename.peopleSuggestions(none, query: "").map(\.name), [])
        XCTAssertEqual(SpeakerRename.peopleSuggestions(none, query: "王").map(\.name), [])
    }
}
