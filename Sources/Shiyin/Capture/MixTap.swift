import Foundation

/// 錄音的單聲道混音要同時送給即時逐字稿和語言偵測；寫檔的執行緒呼叫 handler，主執行緒換掉接收端
final class MixTap: @unchecked Sendable {
    private let lock = NSLock()
    private var live: (([Float]) -> Void)?
    private var detector: LanguageDetector.Collector?

    func setLive(_ handler: (([Float]) -> Void)?) { lock.withLock { live = handler } }
    func setDetector(_ collector: LanguageDetector.Collector?) { lock.withLock { detector = collector } }

    var handler: ([Float]) -> Void {
        { [weak self] samples in
            guard let self else { return }
            let (live, detector) = self.lock.withLock { (self.live, self.detector) }
            live?(samples)
            detector?.feed(samples)
        }
    }
}
