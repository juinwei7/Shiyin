import XCTest
@testable import Shiyin

/// 錄「我的聲音」（design §56.3）：錄滿 40 秒自動停了照樣可以按「完成」；沒唸滿 10 秒不行
@MainActor final class VoiceEnrollmentTests: XCTestCase {
    private func enrollment(seconds: Double, voiced: Double) async throws -> VoiceEnrollment {
        let rate = CaptureFormat.sampleRate
        let samples = (0..<Int(seconds * rate)).map { i in Double(i) < voiced * rate ? Float(0.2 * sin(Double(i) * 0.1)) : Float(0.0001) }
        let enrollment = VoiceEnrollment()
        enrollment.debugStart(samples)
        for _ in 0..<50 where enrollment.seconds == 0 { try await Task.sleep(for: .milliseconds(50)) }
        return enrollment
    }

    func testFullLengthCanStillBeSaved() async throws {
        let full = try await enrollment(seconds: 40, voiced: 30)
        XCTAssertEqual(full.phase, .recorded)
        XCTAssertTrue(full.canFinish)
        full.cancel()
        XCTAssertEqual(full.phase, .idle)
        XCTAssertFalse(full.canFinish)
    }

    func testTooLittleSpeechCannotBeSaved() async throws {
        let quiet = try await enrollment(seconds: 40, voiced: 5)
        XCTAssertEqual(quiet.phase, .recorded)
        XCTAssertFalse(quiet.canFinish)
    }

    func testStillRecordingBeforeTheLimit() async throws {
        let short = try await enrollment(seconds: 15, voiced: 12)
        XCTAssertEqual(short.phase, .recording)
        XCTAssertTrue(short.canFinish)
        short.cancel()
    }
}
