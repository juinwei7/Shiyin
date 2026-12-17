import Foundation
import whisper

/// 自動偵測會議的主要語言（design §18.8、R16、D21）：開始錄音後收集約 10 秒有聲音的片段，
/// 用 Whisper base 在語言檔裡可以偵測的語言之間判斷（design §41.4）
enum LanguageDetector {
    /// 要收集幾秒有聲音的片段
    static let seconds: Double = 10
    /// 可以偵測的語言的機率加總成 1 之後，最高的超過這個才切換
    static let threshold = 0.7

    /// 回傳可以偵測的語言各自的機率（加總為 1）。blocking，在背景執行
    nonisolated static func detect(_ samples: [Float], modelPath: String) throws -> [MeetingLanguage: Double] {
        let probs = try rawProbabilities(samples, modelPath: modelPath)
        var result: [MeetingLanguage: Double] = [:]
        for language in MeetingLanguage.allCases {
            guard let code = language.profile.detect else { continue }
            let id = Int(whisper_lang_id(code))
            result[language] = probs.indices.contains(id) ? Double(probs[id]) : 0
        }
        let total = result.values.reduce(0, +)
        return total > 0 ? result.mapValues { $0 / total } : result
    }

    /// 指定的 whisper 語言代碼各自的機率（加總為 1）：評估換模型、看粵語用（design §138.4，DEBUG 的 detect-eval）
    nonisolated static func probabilities(_ samples: [Float], modelPath: String, codes: [String]) throws -> [String: Double] {
        let probs = try rawProbabilities(samples, modelPath: modelPath)
        var result: [String: Double] = [:]
        for code in codes {
            let id = Int(whisper_lang_id(code))
            result[code] = id >= 0 && probs.indices.contains(id) ? Double(probs[id]) : 0
        }
        let total = result.values.reduce(0, +)
        return total > 0 ? result.mapValues { $0 / total } : result
    }

    /// 正式轉錄前用整場確認語言（design §138.3、R166.3）：錄音平均分成 5 段，每段從開頭起跟錄音時一樣收集第一個湊滿的片段
    /// （`Collector`，最多讀 60 秒），湊到 3 段以上才判斷，回傳各段機率的平均；湊不到回 nil。只讀那 5 段附近，不整段解碼
    static func wholeFile(_ url: URL, modelPath: String) async throws -> [MeetingLanguage: Double]? {
        let total = try await AudioDecoder.Stream(url).estimatedCount
        let parts = 5
        let part = Double(total) / AudioDecoder.sampleRate / Double(parts)
        guard part > 0 else { return nil }
        var windows: [[Float]] = []
        for index in 0..<parts {
            let stream = try await AudioDecoder.Stream(url, start: Double(index) * part, duration: min(part, 60))
            let box = WindowBox()
            let collector = Collector { box.samples = $0 }
            var buffer: [Float] = []
            while box.samples == nil && !stream.finished {
                buffer.removeAll(keepingCapacity: true)
                try stream.fill(&buffer, upTo: 1600)
                if !buffer.isEmpty { collector.feed(buffer) }
            }
            if let samples = box.samples { windows.append(samples) }
        }
        guard windows.count >= 3 else { return nil }
        var sums: [MeetingLanguage: Double] = [:]
        for window in windows {
            let probabilities = try await Task.detached { try detect(window, modelPath: modelPath) }.value
            for (language, value) in probabilities { sums[language, default: 0] += value }
        }
        return sums.mapValues { $0 / Double(windows.count) }
    }

    private final class WindowBox: @unchecked Sendable { var samples: [Float]? }

    /// whisper.cpp 給每個語言的機率（索引是 whisper 的語言 id）
    nonisolated private static func rawProbabilities(_ samples: [Float], modelPath: String) throws -> [Float] {
        guard FileManager.default.fileExists(atPath: modelPath) else { throw WhisperError.modelMissing }
        var params = whisper_context_default_params()
        params.use_gpu = true
        guard let ctx = whisper_init_from_file_with_params(modelPath, params) else { throw WhisperError.loadFailed }
        WhisperContexts.opened()
        defer { whisper_free(ctx); WhisperContexts.closed() }
        let threads = Int32(max(2, min(4, ProcessInfo.processInfo.activeProcessorCount - 2)))
        let mel = samples.withUnsafeBufferPointer { whisper_pcm_to_mel(ctx, $0.baseAddress, Int32($0.count), threads) }
        guard mel == 0 else { throw WhisperError.failed(Int32(mel)) }
        var probs = [Float](repeating: 0, count: Int(whisper_lang_max_id()) + 1)
        let top = whisper_lang_auto_detect(ctx, 0, threads, &probs)
        guard top >= 0 else { throw WhisperError.failed(Int32(top)) }
        return probs
    }

    /// 錄音時收集有聲音的片段：每 0.1 秒一段，比背景噪音大 2.5 倍（至少 -54 dBFS）才算，湊滿 `seconds` 秒就交出去；
    /// 錄了 45 秒還湊不滿（小聲、遠距收音）但有 5 秒以上，也先交出去。只交一次。feed 在寫檔的執行緒上呼叫
    final class Collector: @unchecked Sendable {
        private let lock = NSLock()
        private var voiced: [Float] = []
        private var pending: [Float] = []
        private var seen = 0
        /// 背景噪音的估計：遇到更小的就馬上降下來，平常慢慢往上爬（換到比較吵的環境也跟得上）
        private var floor: Float?
        private var finished = false
        private let target = Int(LanguageDetector.seconds * CaptureFormat.sampleRate)
        private let window = Int(CaptureFormat.sampleRate / 10)
        private let onReady: @Sendable ([Float]) -> Void

        init(onReady: @escaping @Sendable ([Float]) -> Void) { self.onReady = onReady }

        func feed(_ samples: [Float]) {
            let ready: [Float]? = lock.withLock {
                guard !finished else { return nil }
                pending += samples
                while pending.count >= window {
                    let chunk = pending[..<window]
                    pending.removeFirst(window)
                    seen += window
                    var sum: Float = 0
                    for s in chunk { sum += s * s }
                    let rms = (sum / Float(window)).squareRoot()
                    let current = floor ?? rms
                    floor = rms < current ? rms : current + (rms - current) * 0.002
                    if rms > max(0.002, current * 2.5) { voiced += chunk }
                }
                let enough = voiced.count >= target
                    || (seen >= Int(45 * CaptureFormat.sampleRate) && voiced.count >= target / 2)
                guard enough else { return nil }
                finished = true
                return voiced
            }
            if let ready { onReady(ready) }
        }
    }
}
