import Foundation

/// 詞彙頁「找或新增」的框（R138.2、design §110）：打字篩選，Return 加入新的詞、已經有的選到它
extension AppModel {
    /// 框下面那一行：按 Return 會做什麼；框是空的時沒有
    func glossaryFindHint(_ text: String) -> String? {
        let terms = GlossaryInput.split(text)
        guard !terms.isEmpty else { return nil }
        let existing = Set(glossary.map { $0.term.lowercased() })
        let fresh = terms.filter { !existing.contains($0.lowercased()) }
        if fresh.isEmpty {
            return terms.count == 1 ? String(localized: "已經有「\(spelling(terms[0]))」，按 Return 選到它")
                                    : String(localized: "這 \(terms.count) 個都已經有了，按 Return 選到它們")
        }
        let add = fresh.count == 1 ? String(localized: "按 Return 加入「\(fresh[0])」") : String(localized: "按 Return 加入 \(fresh.count) 個詞")
        let skipped = terms.count - fresh.count
        return skipped > 0 ? add + String(localized: "（已經有 \(skipped) 個，會跳過）") : add
    }

    /// 詞彙表裡的寫法（打「redis」時寫「Redis」）
    private func spelling(_ text: String) -> String {
        glossary.first { $0.term.lowercased() == text.lowercased() }?.term ?? text
    }

    /// 這個詞是不是框裡打的字要找的（打了好幾個詞時，含其中一個就算）
    func glossaryMatches(_ term: GlossaryTerm, query: String) -> Bool {
        let terms = GlossaryInput.split(query)
        let words = terms.count > 1 ? terms : [query.trimmingCharacters(in: .whitespacesAndNewlines)]
        return words.contains { !$0.isEmpty && term.term.range(of: $0, options: .caseInsensitive) != nil }
    }

    /// 按 Return：有新的詞就加進去（看著群組時放進那一組），清空框；回傳要捲過去的詞。
    /// 只加一個、或全部都已經有時選到它們；一次加好幾個時不選（整張清單變灰、跳出「已選 N 個」太重），只捲到第一個
    @discardableResult
    func submitGlossaryFind(group: Int64?) -> [Int64] {
        let text = glossaryQuery
        let terms = GlossaryInput.split(text)
        guard !terms.isEmpty else { return [] }
        let existing = Set(glossary.map { $0.term.lowercased() })
        let wanted = Set(terms.map { $0.lowercased() })
        let before = Set(glossary.compactMap(\.id))
        let hasFresh = terms.contains { !existing.contains($0.lowercased()) }
        if hasFresh { addTerms(text, group: group) }
        glossaryQuery = ""
        let added = glossary.filter { !before.contains($0.id ?? -1) }.compactMap(\.id)
        let matched = glossary.filter { wanted.contains($0.term.lowercased()) }.compactMap(\.id)
        glossarySelection = added.isEmpty ? Set(matched) : added.count == 1 ? Set(added) : []
        if !hasFresh { noticeMessage = String(localized: "已經有「\(spelling(terms[0]))」") }
        return added.isEmpty ? matched : added
    }
}
