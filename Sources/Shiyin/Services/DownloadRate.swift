import Foundation

/// 下載速度（design §134.1、R159）：記每次進度回報的時間和已經收到的位元組，用「現在往前 3 秒」算平均；
/// 卡住沒有新資料時會降到 0，剛開始不到 1 秒不給
struct DownloadRate: Sendable {
    static let window: TimeInterval = 3
    static let minimum: TimeInterval = 1

    private var samples: [(time: TimeInterval, bytes: Int64)] = []

    mutating func record(_ bytes: Int64, at time: TimeInterval) {
        // 比上一筆少：重新下載了，從頭算
        if let last = samples.last, bytes < last.bytes { samples.removeAll() }
        samples.append((time, bytes))
        // 只留起點（3 秒前以前的最後一筆）和之後的
        while samples.count > 1, samples[1].time <= time - Self.window { samples.removeFirst() }
    }

    /// 每秒幾個位元組；第一筆到現在不到 1 秒是 nil
    func bytesPerSecond(at now: TimeInterval) -> Double? {
        guard let first = samples.first, let last = samples.last, now - first.time >= Self.minimum else { return nil }
        let start = samples.last { $0.time <= now - Self.window } ?? first
        let span = now - start.time
        return span > 0 ? Double(max(0, last.bytes - start.bytes)) / span : nil
    }

    /// 「3.4 MB/s」（0 是「0 bytes/s」，不要「Zero KB」）
    static func text(_ bytesPerSecond: Double) -> String {
        let formatter = ByteCountFormatter()
        formatter.countStyle = .file
        formatter.allowsNonnumericFormatting = false
        return formatter.string(fromByteCount: Int64(bytesPerSecond.rounded())) + "/s"   // l10n-skip
    }
}
