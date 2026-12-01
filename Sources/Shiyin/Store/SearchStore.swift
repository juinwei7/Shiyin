import Foundation
import Observation

/// 全文搜尋的狀態（R9.1、design §118.2、§120.2）：打的字、結果、結果是哪一次查的。
/// 自己一個 @Observable，只認資料庫，不認 AppModel：可以用暫存資料庫單獨測。AppModel 的 searchQuery、searchResults、searchedQuery 是它的別名
@MainActor
@Observable
final class SearchStore {
    var query = "" { didSet { if query != oldValue { run() } } }
    private(set) var results: [SearchHit] = []
    /// results 是哪一次查的：還在等、還在查的時候畫面不說「找不到」
    private(set) var searchedQuery = ""
    @ObservationIgnored private let db: AppDatabase
    @ObservationIgnored private var task: Task<Void, Never>?
    /// 停多久沒再打字才查
    @ObservationIgnored var delay: Duration = .milliseconds(200)

    init(db: AppDatabase) { self.db = db }

    /// 停 0.2 秒沒再打字才查、在背景查：中文一兩個字走全表的 LIKE，逐字稿多了每個按鍵都在主執行緒查會頓。
    /// 清空馬上清；回來時字已經變了的結果不用
    private func run() {
        task?.cancel()
        let query = query
        guard !query.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            results = []
            searchedQuery = query
            return
        }
        let (db, delay) = (db, delay)
        task = Task { [weak self] in
            try? await Task.sleep(for: delay)
            guard !Task.isCancelled else { return }
            let hits = await Task.detached(priority: .userInitiated) { (try? db.search(query)) ?? [] }.value
            guard !Task.isCancelled, let self, self.query == query else { return }
            self.results = hits
            self.searchedQuery = query
        }
    }
}
