import Foundation

/// 逐字稿一次選好幾句（R182、design §151）：選了哪幾句、⇧ 從哪一句算起。規則同 Windows 的 SentenceSelection
struct SentenceSelection: Equatable {
    /// 選取中：點一句就是加入、拿掉。右鍵「選取多句」或 ⌘ 點一句開始，Esc、✕、做完一件事結束
    private(set) var isOn = false
    private(set) var ids: Set<Int64> = []
    /// ⇧ 從這一句算起（最近一次單獨點的），那時候選著的
    private var anchor: Int64?
    private var base: Set<Int64> = []

    /// 開始選，先選這一句
    mutating func start(with id: Int64) {
        isOn = true
        set(ids.union([id]), anchor: id)
    }

    /// 點一句：加入或拿掉。拿掉最後一句時，⌘ 點的（還沒開始選之前的操作）就結束，直接點的留在選取中（要換別句）
    mutating func toggle(_ id: Int64, endsWhenEmpty: Bool = false) {
        isOn = true
        set(ids.symmetricDifference([id]), anchor: id)
        if ids.isEmpty, endsWhenEmpty { end() }
    }

    /// ⇧ 點：從上一次單獨點的那一句選到這一句（照畫面上的順序）。接著再 ⇧ 點別句是換掉這一段，不是一直加
    mutating func extend(to id: Int64, listed: [Int64]) {
        guard let anchor, let a = listed.firstIndex(of: anchor), let b = listed.firstIndex(of: id) else { return start(with: id) }
        isOn = true
        ids = base.union(listed[min(a, b)...max(a, b)])
    }

    /// 畫面上列出來的全部
    mutating func selectAll(_ listed: [Int64]) {
        guard !listed.isEmpty else { return }
        isOn = true
        set(ids.union(listed), anchor: anchor)
    }

    /// 列出來的換了（說話者篩選、原文／精簡、刪掉、重新轉錄）：看不到的不算選著，不然會動到看不見的句子
    mutating func keep(only listed: Set<Int64>) {
        guard isOn else { return }
        guard !listed.isEmpty else { return end() }
        ids.formIntersection(listed)
        base.formIntersection(listed)
        if let anchor, !listed.contains(anchor) { self.anchor = nil }
    }

    mutating func end() { self = SentenceSelection() }

    private mutating func set(_ new: Set<Int64>, anchor id: Int64?) {
        ids = new
        base = new
        anchor = id
    }

    /// 拷貝（R182.6）：一句一行，前面寫說話者的名字（沒有辨識說話者的只有字）；只有一句時只有字
    static func copied(_ lines: [(speaker: String?, text: String)], colon: String) -> String {
        guard lines.count > 1 else { return lines.first?.text ?? "" }
        return lines.map { line in line.speaker.map { $0 + colon + line.text } ?? line.text }.joined(separator: "\n")
    }
}
