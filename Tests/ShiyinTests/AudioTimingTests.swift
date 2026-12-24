import AVFoundation
import XCTest
@testable import Shiyin

/// 沒有索引的錄音（design §6.1、D281）：.aac 沒有地方記總長，流量前後差很多時，系統照開頭估的總長、位置都不對
final class AudioTimingTests: ShiyinTestCase {
    private static let seconds = 40.0

    /// 滑音的頻率＝400＋20×秒，聽到的頻率就等於真正的位置。loudFirst：前 10 秒加上雜音（流量大，總長會估太短）；不然是後 30 秒（估太長）
    private func recording(loudFirst: Bool) throws -> URL {
        let rate = 44_100.0
        let url = Self.home.appendingPathComponent("timing-\(UUID().uuidString).aac")
        let file = try AVAudioFile(forWriting: url, settings: [
            AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: rate, AVNumberOfChannelsKey: 1,
            AVEncoderBitRateStrategyKey: AVAudioBitRateStrategy_Variable, AVEncoderAudioQualityForVBRKey: AVAudioQuality.medium.rawValue,
        ])
        var generator = SystemRandomNumberGenerator()
        for second in 0..<Int(Self.seconds) {
            let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: AVAudioFrameCount(rate)))
            buffer.frameLength = AVAudioFrameCount(rate)
            let samples = try XCTUnwrap(buffer.floatChannelData)[0]
            let noisy = loudFirst ? second < 10 : second >= 10
            for i in 0..<Int(rate) {
                let t = Double(second) + Double(i) / rate
                let noise = noisy ? Float.random(in: -0.1...0.1, using: &generator) : 0
                samples[i] = Float(0.2 * sin(2 * .pi * (400 * t + 10 * t * t))) + noise
            }
            try file.write(from: buffer)
        }
        file.close()
        return url
    }

    /// 解碼好的聲音第 seconds 秒，是原本錄音的第幾秒（只看前後 0.1 秒：滑音一直在變，看太長會糊掉）
    private func position(_ samples: [Float], at seconds: Double) -> Double {
        let rate = AudioDecoder.sampleRate, center = Int(seconds * rate), half = Int(rate / 10)
        guard center >= half, center + half <= samples.count else { return -1 }
        let x = samples[(center - half)..<(center + half)]
        func power(_ frequency: Double) -> Double {
            let c = 2 * cos(2 * .pi * frequency / rate)
            var a = 0.0, b = 0.0
            for value in x { (a, b) = (Double(value) + c * a - b, a) }
            return a * a + b * b - c * a * b
        }
        let best = stride(from: 380.0, through: 1_240, by: 2).max { power($0) < power($1) } ?? 0
        return (best - 400) / 20
    }

    /// 整個讀得完：估太短的話，後面整段不會出現在逐字稿、匯出、上傳裡
    func testReadsTheWholeRecording() async throws {
        for loudFirst in [true, false] {
            let url = try recording(loudFirst: loudFirst)
            let duration = try await AVURLAsset.precise(url).load(.duration).seconds
            XCTAssertEqual(duration, Self.seconds, accuracy: 0.2)
            let samples = try await AudioDecoder.decode(url)
            XCTAssertEqual(Double(samples.count) / AudioDecoder.sampleRate, Self.seconds, accuracy: 0.2)
            let readable = await MediaImport.isReadable(url)
            XCTAssertTrue(readable)
        }
    }

    /// 編輯會議剪的是選的那一段（也用在分成兩場）
    @MainActor
    func testEditKeepsTheChosenRange() async throws {
        for loudFirst in [true, false] {
            let url = try recording(loudFirst: loudFirst)
            let plan = EditPlan(pieces: [EditPlan.Piece(meetingId: 1, start: 30, end: 34)])
            let edited = try await AudioEdit.compose(plan, sources: [1: url])
            let output = try XCTUnwrap(edited)
            let samples = try await AudioDecoder.decode(output)
            XCTAssertEqual(Double(samples.count) / AudioDecoder.sampleRate, 4, accuracy: 0.2)
            XCTAssertEqual(position(samples, at: 0.5), 30.5, accuracy: 0.25)
            XCTAssertEqual(position(samples, at: 3.5), 33.5, accuracy: 0.25)
        }
    }

    /// 只讀一段（整場確認會議語言）讀的是那一段
    func testStreamStartsAtTheAskedTime() async throws {
        for loudFirst in [true, false] {
            let stream = try await AudioDecoder.Stream(try recording(loudFirst: loudFirst), start: 25, duration: 2)
            var samples: [Float] = []
            try stream.fill(&samples, upTo: .max)
            XCTAssertEqual(Double(samples.count) / AudioDecoder.sampleRate, 2, accuracy: 0.2)
            XCTAssertEqual(position(samples, at: 0.5), 25.5, accuracy: 0.25)
        }
    }

    /// 開錄音只有一種開法：漏一個地方，那裡就會跳錯、讀不完，而且平常的 m4a、wav 看不出來
    func testEveryRecordingIsOpenedPrecisely() throws {
        let sources = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("Sources/Shiyin")
        let files = try XCTUnwrap(FileManager.default.enumerator(at: sources, includingPropertiesForKeys: nil)).compactMap { $0 as? URL }
            .filter { $0.pathExtension == "swift" }
        XCTAssertGreaterThan(files.count, 100)
        var found: [String] = []
        for file in files {
            for (i, line) in try String(contentsOf: file, encoding: .utf8).components(separatedBy: "\n").enumerated()
            where line.contains("AVURLAsset(url:") || line.contains("AVAsset(url:") || line.contains("AVPlayerItem(url:") || line.contains("AVPlayer(url:") {
                if line.contains("AVURLAssetPreferPreciseDurationAndTimingKey") { continue }
                found.append("\(file.lastPathComponent):\(i + 1)")
            }
        }
        XCTAssertEqual(found, [], "改用 AVURLAsset.precise(_:)")
    }
}
