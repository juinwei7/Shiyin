import AVFoundation
import Foundation
import os

/// 壓縮錄音（JobRunner 照工作的種類分檔，2026-12-01）
extension JobRunner {
    // MARK: 壓縮（design §6.4）

    func compress(_ job: Job, lane: JobLane) async throws {
        guard let meeting = try db.meeting(job.meetingId), meeting.hasAudio,
              meeting.audioURL.pathExtension.lowercased() == "wav" else { return }
        let output = Paths.audioDir.appendingPathComponent("\(job.meetingId).m4a")
        try? FileManager.default.removeItem(at: output)
        let source = AVURLAsset.precise(meeting.audioURL)
        guard let export = AVAssetExportSession(asset: source, presetName: AVAssetExportPresetAppleM4A)
        else { throw LLMError.failed(String(localized: "無法建立壓縮工作")) }
        running[lane]?.cancelAction = { export.cancelExport() }
        do { try await export.export(to: output, as: .m4a) } catch {
            try? FileManager.default.removeItem(at: output)
            throw error
        }
        // 壓縮的時候工作被取消、會議被永久刪除了：不能留下沒有會議的 m4a（使用者以為錄音已經刪掉）
        guard isStillRunning(job) else {
            try? FileManager.default.removeItem(at: output)
            return
        }
        // 刪掉唯一的原始錄音之前，確認壓好的檔案長度對得上
        let (original, compressed) = (try await source.load(.duration).seconds, try await AVURLAsset.precise(output).load(.duration).seconds)
        guard compressed.isFinite, abs(compressed - original) <= max(1, original * 0.01) else {
            try? FileManager.default.removeItem(at: output)
            log.error("compress: length mismatch (\(Int(original))s → \(Int(compressed))s), keeping the original")
            throw LLMError.failed(String(localized: "無法建立壓縮工作"))
        }
        try db.setAudioFile(job.meetingId, output.lastPathComponent)
        do { try FileManager.default.removeItem(at: meeting.audioURL) } catch {
            log.error("compress: could not remove the original recording: \(error.logSummary, privacy: .public)")
        }
        onAudioReplaced?(job.meetingId)
    }
}
