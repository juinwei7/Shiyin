import Foundation

/// 在紀錄、標題改字之後，建議一起改逐字稿（R163、design §137）：判斷改的是不是「換掉一個詞」、要建議的寫法。
/// 純函式，Mac、Windows 一致（共用例子 shared/fixtures/term-fix.json）
enum TermFix {
    struct Offer: Equatable {
        var from: String
        var to: String
        /// 逐字稿有幾段寫成 from
        var segments: Int
    }

    /// 換掉的部分最多幾個字；超過改前整段的這個比例時是改寫、不算
    static let maxLength = 20
    static let maxShare = 0.6

    /// count：逐字稿有幾段含有這個字（規則同取代：區分大小寫、子字串）。不是「換掉一個詞」、逐字稿都找不到時回 nil
    static func offer(old: String, new: String, count: (String) -> Int) -> Offer? {
        let a = Array(old), b = Array(new)
        var prefix = 0
        while prefix < a.count, prefix < b.count, a[prefix] == b[prefix] { prefix += 1 }
        var suffix = 0
        while suffix < a.count - prefix, suffix < b.count - prefix, a[a.count - 1 - suffix] == b[b.count - 1 - suffix] { suffix += 1 }
        let from = Array(a[prefix..<(a.count - suffix)]), to = Array(b[prefix..<(b.count - suffix)])
        // 只加字、只刪字、換行、太長、改寫都不算
        guard !from.isEmpty, !to.isEmpty, from.count <= maxLength, to.count <= maxLength,
              !from.contains(where: \.isNewline), !to.contains(where: \.isNewline),
              Double(from.count) <= Double(a.count) * maxShare else { return nil }
        let before = a[..<prefix], after = a[(a.count - suffix)...]
        // 英文、數字：前後緊接著的也是英文字母或數字時擴到整個單字
        if isWordChar(from.first!) || isWordChar(to.first!) || isWordChar(from.last!) || isWordChar(to.last!) {
            let left = String(before.reversed().prefix { isWordChar($0) }.reversed())
            let right = String(after.prefix { isWordChar($0) })
            let word = left + String(from) + right
            let fixed = left + String(to) + right
            let found = count(word)
            return found > 0 ? Offer(from: word, to: fixed, segments: found) : nil
        }
        // 中文：換掉兩個字以上時它本身就是詞，直接用（帶字的候選都含有它，它找不到時帶字的也找不到）；
        // 只差一個字時往前後帶字（只換「佳」會改到不相干的字）：前後各帶一個、只帶前一個、只帶後一個，帶的字要是字母或數字；取逐字稿找得到的第一個
        let l = before.last.flatMap { isLetter($0) ? String($0) : nil }
        let r = after.first.flatMap { isLetter($0) ? String($0) : nil }
        var candidates: [(String, String)] = []
        if from.count >= 2 {
            candidates.append(("", ""))
        } else {
            if let l, let r { candidates.append((l, r)) }
            if let l { candidates.append((l, "")) }
            if let r { candidates.append(("", r)) }
        }
        for (left, right) in candidates {
            let word = left + String(from) + right
            let found = count(word)
            if found > 0 { return Offer(from: word, to: left + String(to) + right, segments: found) }
        }
        return nil
    }

    /// 英文字母、數字（ASCII）：擴到整個單字用
    private static func isWordChar(_ c: Character) -> Bool { c.isASCII && (c.isLetter || c.isNumber) }

    /// 字母、數字（含中文）：中文往前後帶的字要是這種，標點、空白不帶
    private static func isLetter(_ c: Character) -> Bool { c.isLetter || c.isNumber }
}

/// 這場會議的「一起改逐字稿」建議（R163）
struct TermFixOffer: Equatable {
    var meetingId: Int64
    var offer: TermFix.Offer
}

/// 輔助工作做完的結果（GitHub #67）：哪一場、要說的話
struct HelperResult: Equatable {
    var meetingId: Int64
    var text: String
}

/// 帶好字的用詞修正（R163.2）
struct ReplacePrefill: Identifiable, Equatable {
    let id = UUID()
    var find: String
    var replacement: String
}

extension AppModel {
    /// 存好改過的紀錄、標題之後：改的是換掉一個詞、逐字稿還有舊的寫法時出現提示條；不是就清掉（R163.1）
    func offerTermFix(meetingId: Int64, old: String, new: String) {
        // 逐字稿讀一次、候選在記憶體裡數（最多三個候選，長會議不要每個都讀一次資料庫）；規則同 countOccurrences 的段數
        var texts: [String]?
        let offer = TermFix.offer(old: old, new: new) { word in
            if texts == nil { texts = (try? db.segmentTexts(meetingId)) ?? [] }
            return texts!.count { $0.contains(word) }
        }
        termFix = offer.map { TermFixOffer(meetingId: meetingId, offer: $0) }
    }

    /// 「一起改…」：打開帶好字的用詞修正，提示條收起來（R163.2）
    func openTermFix() {
        guard let fix = termFix else { return }
        termFix = nil
        replacePrefill = ReplacePrefill(find: fix.offer.from, replacement: fix.offer.to)
    }
}
