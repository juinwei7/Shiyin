@preconcurrency import AVFoundation
import CryptoKit
import Foundation

/// 雲端紀錄的錄音（design §117.3）：轉成 AAC 再傳。錄音是 16 kHz，每聲道 32 kbps（單聲道一小時約 14 MB、雙聲道約 29 MB）；
/// 編碼器不收這個位元率時降一級，都不行就用系統的 M4A 匯出
enum CloudAudio {
    struct Encoded { var url: URL; var bytes: Int64; var sha256: String; var channels: Int }

    enum Failure: Error { case noAudioTrack, cannotEncode }

    static func encode(_ source: URL, to destination: URL) async throws -> Encoded {
        try? FileManager.default.removeItem(at: destination)
        let asset = AVURLAsset.precise(source)
        guard let track = try await asset.loadTracks(withMediaType: .audio).first else { throw Failure.noAudioTrack }
        let descriptions = try await track.load(.formatDescriptions)
        let basic = descriptions.first.flatMap { CMAudioFormatDescriptionGetStreamBasicDescription($0)?.pointee }
        let channels = min(2, max(1, Int(basic?.mChannelsPerFrame ?? 1)))
        let rate = basic?.mSampleRate ?? 16_000
        var encoded = false
        for perChannel in rate >= 32_000 ? [48_000, 32_000] : [32_000, 24_000] {
            if (try? await write(asset: asset, track: track, to: destination, channels: channels, rate: rate, bitRate: perChannel * channels)) == true {
                encoded = true
                break
            }
            try? FileManager.default.removeItem(at: destination)
        }
        if !encoded {
            guard let session = AVAssetExportSession(asset: asset, presetName: AVAssetExportPresetAppleM4A) else { throw Failure.cannotEncode }
            try await session.export(to: destination, as: .m4a)
        }
        let bytes = Int64((try destination.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
        return Encoded(url: destination, bytes: bytes, sha256: try sha256(destination), channels: channels)
    }

    /// 讀成 PCM、寫成 AAC；編碼器不收設定時回 false
    private static func write(asset: AVAsset, track: AVAssetTrack, to destination: URL, channels: Int, rate: Double, bitRate: Int) async throws -> Bool {
        let reader = try AVAssetReader(asset: asset)
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: [
            AVFormatIDKey: kAudioFormatLinearPCM, AVLinearPCMBitDepthKey: 16, AVLinearPCMIsFloatKey: false,
            AVLinearPCMIsBigEndianKey: false, AVLinearPCMIsNonInterleaved: false, AVNumberOfChannelsKey: channels, AVSampleRateKey: rate,
        ])
        guard reader.canAdd(output) else { return false }
        reader.add(output)
        let writer = try AVAssetWriter(outputURL: destination, fileType: .m4a)
        let settings: [String: Any] = [
            AVFormatIDKey: kAudioFormatMPEG4AAC, AVNumberOfChannelsKey: channels, AVSampleRateKey: rate, AVEncoderBitRateKey: bitRate,
        ]
        guard writer.canApply(outputSettings: settings, forMediaType: .audio) else { return false }
        let input = AVAssetWriterInput(mediaType: .audio, outputSettings: settings)
        input.expectsMediaDataInRealTime = false
        guard writer.canAdd(input) else { return false }
        writer.add(input)
        guard reader.startReading(), writer.startWriting() else { return false }
        writer.startSession(atSourceTime: .zero)
        let queue = DispatchQueue(label: "shiyin.cloud-audio")
        let finished: Bool = await withCheckedContinuation { continuation in
            input.requestMediaDataWhenReady(on: queue) {
                while input.isReadyForMoreMediaData {
                    if Task.isCancelled { reader.cancelReading() }
                    if let buffer = output.copyNextSampleBuffer() {
                        if !input.append(buffer) {
                            reader.cancelReading()
                            input.markAsFinished()
                            continuation.resume(returning: false)
                            return
                        }
                    } else {
                        input.markAsFinished()
                        continuation.resume(returning: reader.status == .completed)
                        return
                    }
                }
            }
        }
        if !finished {
            writer.cancelWriting()
            try Task.checkCancellation()
            return false
        }
        await writer.finishWriting()
        return writer.status == .completed
    }

    static func sha256(_ url: URL) throws -> String {
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        var hasher = SHA256()
        while let chunk = try handle.read(upToCount: 4 * 1024 * 1024), !chunk.isEmpty { hasher.update(data: chunk) }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }

    /// 這台的錄音檔（大小:修改時間）：跟上次傳上去的那份比，換了才重傳
    /// 錄音的聲道數（讀不到算 1）
    static func channels(_ url: URL) -> Int {
        (try? AVAudioFile(forReading: url)).map { max(1, Int($0.fileFormat.channelCount)) } ?? 1
    }

    static func signature(_ url: URL) -> String? {
        guard let values = try? url.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey]), let size = values.fileSize else { return nil }
        return "\(size):\(Int(values.contentModificationDate?.timeIntervalSince1970 ?? 0))"
    }
}
