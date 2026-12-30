import AVFoundation
import XCTest
@testable import Shiyin

/// 播放錄音（R4.2）
@MainActor
final class PlayerTests: ShiyinTestCase {
    /// 一段沒有聲音的錄音
    private func silence(_ seconds: Double) throws -> URL {
        let url = Self.home.appendingPathComponent("\(UUID().uuidString).wav")
        let file = try AVAudioFile(forWriting: url, settings: [AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: 16_000, AVNumberOfChannelsKey: 1,
                                                              AVLinearPCMBitDepthKey: 16, AVLinearPCMIsFloatKey: false])
        let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: AVAudioFrameCount(seconds * 16_000)))
        buffer.frameLength = buffer.frameCapacity
        for i in 0..<Int(buffer.frameLength) { buffer.floatChannelData![0][i] = 0 }
        try file.write(from: buffer)
        return url
    }

    private func wait(_ seconds: Double, until done: () -> Bool) async throws -> Bool {
        let limit = Date.now.addingTimeInterval(seconds)
        while !done() {
            guard Date.now < limit else { return false }
            try await Task.sleep(for: .milliseconds(20))
        }
        return true
    }

    /// 播到最後：停下來（按鈕回到「播放」）；再按一次從頭播
    func testStopsAtTheEnd() async throws {
        let player = Player()
        defer { player.unload() }
        player.load(try silence(0.8))
        player.seek(to: 0)
        XCTAssertTrue(player.isPlaying)
        // 沒有可以出聲的裝置（CI 的虛擬機）時不會前進
        guard try await wait(5, until: { player.currentTime > 0.3 }) else { throw XCTSkip("這台播不了聲音") }
        let stopped = try await wait(5) { !player.isPlaying }
        XCTAssertTrue(stopped, "播完了還在「播放中」")
        XCTAssertEqual(player.currentTime, 0.8, accuracy: 0.15)
        player.toggle()
        XCTAssertTrue(player.isPlaying)
        XCTAssertLessThan(player.currentTime, 0.3)
    }
}
