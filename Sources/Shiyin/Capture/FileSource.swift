import Foundation

#if DEBUG
/// 只在 DEBUG：用音訊檔模擬音源，speed 是播放倍速（驗證錄音流程用，見 design §13 of v2）
final class FileSource: MicrophoneInput {
    var onSamples: (([Float]) -> Void)?
    var onInterruption: (() -> Void)?
    /// 模擬錄音的麥克風（design §38.7）：照 `MicrophoneMonitor` 的清單（含 `fakemic` 的假裝置）決定是哪一支
    var deviceUID = ""
    private(set) var current: AudioDevices.Device?
    /// 模擬「麥克風＋電腦聲音」時，同一段音訊在同一個迴圈裡也送給第二個聲道。
    /// 兩個聲道各開一個 FileSource 的話，高倍速時兩邊的速度會不一樣，造成真實裝置不會有的「晚到」
    var mirror: MirroredSource?
    /// 檔案送完了：之後沒有資料是正常的，不是裝置停了
    var onEnded: (() -> Void)?
    private let url: URL
    private let speed: Double
    /// 雙聲道的音檔：左邊送麥克風、右邊送 mirror（design §97.5）；false 時混成單聲道兩邊送一樣的
    private let stereo: Bool
    private var task: Task<Void, Never>?
    private let lock = NSLock()
    private var samples: [Float]?
    private var right: [Float]?
    private var position = 0
    private var stalledUntil: [Int: Double] = [:]   // 聲道 → 恢復送資料的時間（systemUptime）
    /// recordflap（design §50.4）：接下來幾次開始收音後 0.5 秒送出「裝置變了」；在背景重新開始時要花幾秒（模擬藍牙）
    private var flapsLeft = 0
    private var slowStart: Double = 0
    /// recordzero：麥克風那一聲道照常送資料、但全是 0，直到下一次 start()（模擬裝置那頭斷了、重新連接才好）
    private var zeroMic = false

    init(url: URL, speed: Double, stereo: Bool = false) {
        self.url = url
        self.speed = speed
        self.stereo = stereo
    }

    /// 從上次停下的位置接著送，所以 restart()（stop 再 start）等於繼續送
    func start() throws {
        let uid = deviceUID
        // 重新開始在 Recorder 的背景佇列（design §50.2）：那裡讀麥克風清單的快照
        current = Thread.isMainThread ? MainActor.assumeIsolated { MicrophoneMonitor.shared.resolve(uid) } : MicrophoneMonitor.resolveSnapshot(uid)
        let (flap, slow) = lock.withLock { () -> (Bool, Double) in
            defer { flapsLeft = max(0, flapsLeft - 1) }
            zeroMic = false
            return (flapsLeft > 0, slowStart)
        }
        if slow > 0 && !Thread.isMainThread { Thread.sleep(forTimeInterval: slow) }
        if flap {
            DispatchQueue.global().asyncAfter(deadline: .now() + 0.5) { [weak self] in self?.onInterruption?() }
        }
        let url = url, speed = speed, stereo = stereo
        task = Task.detached { [weak self] in
            guard let self else { return }
            var (decoded, right) = self.lock.withLock { (self.samples, self.right) }
            if decoded == nil {
                if stereo, let channels = try? await AudioDecoder.decodeChannels(url), channels.count == 2 {
                    (decoded, right) = (channels[0], channels[1])
                } else {
                    decoded = try? await AudioDecoder.decode(url)
                }
            }
            guard let samples = decoded else { return }
            self.lock.withLock { (self.samples, self.right) = (samples, right) }
            let chunk = Int(CaptureFormat.sampleRate / 10)    // 0.1 秒一段
            while !Task.isCancelled {
                let (start, stalled, zeroMic) = self.lock.withLock { () -> (Int, Set<Int>, Bool) in
                    let now = ProcessInfo.processInfo.systemUptime
                    return (self.position, Set(self.stalledUntil.filter { $0.value > now }.keys), self.zeroMic)
                }
                guard start < samples.count else {
                    self.onEnded?()
                    return
                }
                let end = min(samples.count, start + chunk)
                let chunk = Array(samples[start..<end])
                // 先記下位置再送：restart() 時新的 task 不會重送同一段
                self.lock.withLock { self.position = end }
                // 停住的聲道照樣往前走（時間在過），只是沒有送出資料，跟真的裝置停了一樣
                if !stalled.contains(0) { self.onSamples?(zeroMic ? [Float](repeating: 0, count: chunk.count) : chunk) }
                if !stalled.contains(1), let mirror = self.mirror {
                    // 電腦聲音那一聲道全是 0：模擬「錄製系統音訊」被拒絕（design §51.1）
                    mirror.onSamples?(mirror.silent ? [Float](repeating: 0, count: chunk.count) : right.map { Array($0[start..<min($0.count, end)]) } ?? chunk)
                }
                try? await Task.sleep(for: .seconds(0.1 / speed))
            }
        }
    }

    func stop() {
        task?.cancel()
        task = nil
    }

    /// recordstall：這個聲道停止送資料幾秒（nil 是馬上恢復）。restart() 不會提早恢復，模擬裝置真的停了（design §20.2）
    func stall(channel: Int, seconds: Double?) {
        lock.withLock { stalledUntil[channel] = seconds.map { ProcessInfo.processInfo.systemUptime + $0 } }
    }

    /// recordzero：麥克風那一聲道從現在起全是 0，下一次 start()（重新連接）才恢復
    func sendZeros() {
        lock.withLock { zeroMic = true }
    }

    /// recordflap：接下來 times 次開始收音後都送出「裝置變了」，每次在背景重新開始花 seconds 秒；馬上先送一次（design §50.4）
    func flap(times: Int, seconds: Double) {
        lock.withLock { (flapsLeft, slowStart) = (times, seconds) }
        onInterruption?()
    }
}

/// 只負責接收 FileSource 轉送的音訊，自己不產生資料
final class MirroredSource: AudioSource {
    var onSamples: (([Float]) -> Void)?
    /// 送全是 0 的音訊（record-sim 的第三個參數 2）
    var silent = false
    var onInterruption: (() -> Void)?
    func start() throws {}
    func stop() {}
}
#endif
