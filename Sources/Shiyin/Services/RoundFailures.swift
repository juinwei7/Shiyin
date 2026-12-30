import Foundation

/// 雲端紀錄同步時，某一場失敗了不擋其他場（design §117.3，Windows 的 RoundFailures 同一套）：記住是哪幾場（側欄的「N 場沒辦法同步」），
/// 下一輪排最後、最久沒試的先；再試也一樣的，三次之後不再試；同一段連三場都失敗，這一輪那一段就停（多半是伺服器整個有問題，不要一直打）
struct RoundFailures {
    /// 一輪裡一場一場做的四段：送出刪除、拉內容、推、下載錄音。同一場每一段分開記：錄音下載不了，改的字照樣上傳
    enum Stage: String { case delete, pull, push, audio }

    struct Item: Hashable {
        var stage: Stage
        var id: String
    }

    private static let limit = 3
    /// 上一次試是失敗的：turn 是第幾次失敗（小的是比較久沒試的），hopeless 是再試也一樣的有幾次（三次就不再試），reason 是給使用者看的原因
    private var failures: [Item: (turn: Int, hopeless: Int, reason: String)] = [:]
    private var turn = 0
    private var streak = 0

    /// 上一次試是失敗的（連同不再試的）
    var failing: Set<Item> { Set(failures.keys) }
    /// 還沒好的裡面最近一次失敗的原因（設定頁寫出來）
    var reason: String { failures.values.max { $0.turn < $1.turn }?.reason ?? "" }

    /// 不再試了（到按「重試」、重開拾音，或 begin 時已經不用做）
    func givenUp(_ stage: Stage, _ id: String) -> Bool { failures[Item(stage: stage, id: id)].map { $0.hopeless >= Self.limit } ?? false }

    /// 開始一段。回傳要試的（不含不再試的）：照原本的順序，上次失敗的排最後、最久沒試的先。不然一直壞的那幾場每一輪都排在前面，
    /// 後面的（好的、後來修好的）輪不到。
    /// whole：這就是全部要做的（拉的時候是一頁一頁來），不在裡面的不再算失敗：刪了，或是正在重新轉錄、整理，做完內容換了要重新試
    mutating func begin<T>(_ stage: Stage, _ items: [T], whole: Bool = true, id: (T) -> String) -> [T] {
        streak = 0
        if whole {
            let ids = Set(items.map(id))
            failures = failures.filter { $0.key.stage != stage || ids.contains($0.key.id) }
        }
        let todo = items.filter { !givenUp(stage, id($0)) }.map { (item: $0, turn: failures[Item(stage: stage, id: id($0))]?.turn) }
        return todo.filter { $0.turn == nil }.map(\.item) + todo.filter { $0.turn != nil }.sorted { $0.turn! < $1.turn! }.map(\.item)
    }

    mutating func succeeded(_ stage: Stage, _ id: String) {
        streak = 0
        failures[Item(stage: stage, id: id)] = nil
    }

    /// 這一場失敗了。retry：下一輪再試可能就好了（不是的話，三次之後不再試）。
    /// true：接著做下一場；false：連三場都失敗，這一輪這一段停
    mutating func failed(_ stage: Stage, _ id: String, retry: Bool, reason: String = "") -> Bool {
        turn += 1
        failures[Item(stage: stage, id: id)] = (turn, (failures[Item(stage: stage, id: id)]?.hopeless ?? 0) + (retry ? 0 : 1), reason)
        streak += 1
        return streak < Self.limit
    }

    /// 不用做了（別台刪掉了、這台已經是新的）、換了一份（雲端的錄音）：不再算失敗，不算這一段做成了一場
    mutating func forget(_ stage: Stage, _ id: String) {
        failures[Item(stage: stage, id: id)] = nil
    }
}
