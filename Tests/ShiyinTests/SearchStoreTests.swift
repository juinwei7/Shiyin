import XCTest
@testable import Shiyin

/// 全文搜尋的狀態（design §118.2、§120.2）：延後、放背景、只留最後一次的結果
@MainActor
final class SearchStoreTests: ShiyinTestCase {
    private func makeStore() throws -> SearchStore {
        let db = try makeDatabase()
        let id = try insertMeeting(db, title: "產品規劃週會")
        let texts = ["今天討論下一季的產品規劃", "匯出功能先做", "測試的時程下週三開始"]
        try db.saveTranscript(id, segments: texts.enumerated().map { i, text in
            Segment(meetingId: id, seq: i, start: Double(i), end: Double(i) + 1, text: text, lowConfidence: false, speaker: nil)
        }, duration: 3, speakerCount: 0, voices: [:], transcribedWith: "breeze")
        let store = SearchStore(db: db)
        store.delay = .milliseconds(50)
        return store
    }

    /// 等到這一次查完（searchedQuery 追上 query）
    private func settle(_ store: SearchStore) async throws {
        for _ in 0..<200 where store.searchedQuery != store.query { try await Task.sleep(for: .milliseconds(10)) }
        XCTAssertEqual(store.searchedQuery, store.query)
    }

    func testSearchesAfterDelay() async throws {
        let store = try makeStore()
        store.query = "匯出"
        // 剛打完：還沒查，結果是上一次的（空的），searchedQuery 還沒跟上（畫面靠這個不說「找不到」）
        XCTAssertTrue(store.results.isEmpty)
        XCTAssertNotEqual(store.searchedQuery, store.query)
        try await settle(store)
        XCTAssertEqual(store.results.map(\.kind), [.segment])
        XCTAssertTrue(store.results[0].snippet.contains("匯出功能"))
    }

    /// 連著打：只留最後一次的結果，中間的不會晚到蓋上來
    func testOnlyLastQueryWins() async throws {
        let store = try makeStore()
        for text in ["產", "產品", "產品規", "測試的時程"] { store.query = text }
        try await settle(store)
        XCTAssertEqual(store.results.count, 1)
        XCTAssertTrue(store.results[0].snippet.contains("測試的時程"))
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertEqual(store.searchedQuery, "測試的時程")
        XCTAssertEqual(store.results.count, 1)
    }

    /// 清空馬上清，查到一半的結果不會再冒出來
    func testClearingIsImmediate() async throws {
        let store = try makeStore()
        store.query = "產品"
        try await settle(store)
        XCTAssertFalse(store.results.isEmpty)
        store.query = "規劃"
        store.query = ""
        XCTAssertTrue(store.results.isEmpty)
        XCTAssertEqual(store.searchedQuery, "")
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertTrue(store.results.isEmpty)
    }

    /// 找不到：查完之後 searchedQuery 跟上、結果是空的
    func testNoMatch() async throws {
        let store = try makeStore()
        store.query = "完全沒有這個詞"
        try await settle(store)
        XCTAssertTrue(store.results.isEmpty)
    }
}
