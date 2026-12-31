import Foundation

/// 一句裡的某個字大約在第幾秒（R183、design §152）：不存每個字的時間，按下去時用那一句的聲音估。
/// 規則、數字同 Windows 的 WordTiming（兩邊的測試是同樣的案例）
enum WordTiming {
    /// 提早這麼多開始播：估的差多半在這之內，晚了那個字的開頭會被切掉，早一點只是多聽到前一兩個字
    static let lead = 0.35
    /// 每 10 毫秒的音量，連續這麼多格（0.25 秒）安靜才算停頓：字和字中間、塞音前面本來就有一點空
    static let shortestPause = 25
    /// 算有聲音：比這一句大聲的地方（第 90 百分位）小不到 20 dB，而且比最安靜的地方（第 5 百分位）大 6 dB 以上
    static let belowLoud: Float = 20
    static let aboveQuiet: Float = 6

    /// 第 at 個字（UTF-16 的位置）從這一句開始之後幾秒開始播。levels：這一句每 10 毫秒的音量（dB），讀不到就給空的，只照字數分
    static func start(of at: Int, in text: String, duration: Double, levels: [Float]) -> Double {
        let part = fraction(of: text, before: at)
        guard part > 0, duration > 0 else { return 0 }
        return max(0, time(at: part, duration: duration, levels: levels) - lead)
    }

    /// 說了 part（0～1）這麼多的時候是第幾秒：只數有聲音的地方；剛好落在停頓上時取停頓之後
    static func time(at part: Double, duration: Double, levels: [Float]) -> Double {
        guard let talking = talking(levels) else { return duration * part }
        let target = part * Double(talking.lazy.filter { $0 }.count)
        var passed = 0.0
        for (i, on) in talking.enumerated() where on {
            if passed + 1 > target { return min(duration, Double(i) / 100) }
            passed += 1
        }
        return duration * part
    }

    /// at 前面的字佔整句多少（照每個字大約說多久）。點在英文單字、數字中間時從那個單字的開頭算
    static func fraction(of text: String, before at: Int) -> Double {
        let units = Array(text.utf16)
        let end = wordStart(units, min(max(at, 0), units.count))
        let total = weight(units[...])
        return total > 0 ? weight(units[..<end]) / total : 0
    }

    /// 往回找到英文單字、數字的開頭；中文、日文一個字就是一個字
    private static func wordStart(_ units: [UInt16], _ at: Int) -> Int {
        var i = at
        guard i < units.count else { return i }
        if UTF16.isTrailSurrogate(units[i]), i > 0 { i -= 1 }
        while i > 0, isPartOfWord(units[i]), isPartOfWord(units[i - 1]) { i -= 1 }
        return i
    }

    private static func isPartOfWord(_ unit: UInt16) -> Bool { (0.01..<1).contains(weight(unit)) }

    private static func weight(_ units: ArraySlice<UInt16>) -> Double { units.reduce(0) { $0 + weight($1) } }

    /// 一個字大約說多久（中文一個字是 1）：數字、英文字母比較短，標點、空白不佔時間。
    /// 看 UTF-16 就夠：罕用字（兩個一組）前半算 1、後半算 0
    static func weight(_ unit: UInt16) -> Double {
        switch unit {
        case 0x3400...0x9FFF, 0x3041...0x30FF, 0xAC00...0xD7A3, 0xF900...0xFAFF, 0xD840...0xD88F: 1   // 漢字、假名、韓文、罕用字的前半
        case 0x30...0x39, 0xFF10...0xFF19: 0.8
        case 0x41...0x5A, 0x61...0x7A, 0xC0...0x24F, 0xFF21...0xFF3A, 0xFF41...0xFF5A: 0.28
        default: 0
        }
    }

    /// 每一格有沒有聲音；太短、幾乎沒有聲音（分不出來）是 nil
    static func talking(_ levels: [Float]) -> [Bool]? {
        guard levels.count >= 5 else { return nil }
        // 前後各 2 格的平均：一格一格的音量跳得很厲害
        let smooth = levels.indices.map { i -> Float in
            let near = levels[max(0, i - 2)...min(levels.count - 1, i + 2)]
            return near.reduce(0, +) / Float(near.count)
        }
        let sorted = smooth.sorted()
        let threshold = max(percentile(sorted, 0.9) - belowLoud, percentile(sorted, 0.05) + aboveQuiet)
        var on = smooth.map { $0 >= threshold }
        guard Double(on.lazy.filter { $0 }.count) >= 0.15 * Double(on.count) else { return nil }
        // 太短的安靜不算停頓（最前面、最後面的不管多短都算）
        var i = 0
        while i < on.count {
            guard !on[i] else { i += 1; continue }
            let first = i
            while i < on.count, !on[i] { i += 1 }
            if first > 0, i < on.count, i - first < shortestPause { for k in first..<i { on[k] = true } }
        }
        return on
    }

    private static func percentile(_ sorted: [Float], _ p: Double) -> Float {
        let at = p * Double(sorted.count - 1)
        let low = Int(at)
        let high = min(low + 1, sorted.count - 1)
        return sorted[low] + (sorted[high] - sorted[low]) * Float(at - Double(low))
    }
}
