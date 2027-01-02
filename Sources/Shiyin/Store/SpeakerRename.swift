import Foundation

/// 重新命名說話者彈窗的人物建議（R160.2）：只看 people 的名字。純函式，畫面和測試共用
enum SpeakerRename {
    /// 建議列表裡的認識的人
    struct PersonSuggestion: Identifiable, Equatable {
        let id: Int64
        let name: String
        let isMe: Bool

        init(id: Int64, name: String, isMe: Bool = false) {
            self.id = id
            self.name = name
            self.isMe = isMe
        }
    }

    /// 依 query 過濾並排序人物建議
    ///
    /// - Parameters:
    ///   - people: 建議列表裡的人
    ///   - query: 去頭尾空白後用來過濾的子字串；空的列出全部，否則名字含子字串、不分大小寫
    /// - Returns: 符合的人，照名字不分大小寫排序，同名字時 id 小的在前
    static func peopleSuggestions(_ people: [PersonSuggestion], query: String) -> [PersonSuggestion] {
        let needle = query.trimmingCharacters(in: .whitespacesAndNewlines)
        let matched = needle.isEmpty ? people : people.filter { $0.name.range(of: needle, options: .caseInsensitive) != nil }
        return matched.sorted { a, b in
            let order = a.name.compare(b.name, options: [.caseInsensitive])
            if order != .orderedSame { return order == .orderedAscending }
            return a.id < b.id
        }
    }
}
