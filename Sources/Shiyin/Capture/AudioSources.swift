import AVFoundation
import Foundation

/// 所有音源輸出的統一格式：16 kHz、單聲道、Float32（design §5.1）
enum CaptureFormat {
    static let sampleRate: Double = 16_000
    static let mono = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: sampleRate, channels: 1, interleaved: false)!
}

/// 「錄製系統音訊」的權限（design §51.1、D161）：系統沒有公開的查法，用私有的 TCCAccessPreflight
/// （0 允許、1 拒絕、其他還沒問過）。符號找不到（系統改了做法）時是 nil，不提示
enum SystemAudioPermission: String {
    case granted, denied, notDetermined

    static func status() -> SystemAudioPermission? {
        #if DEBUG
        if let debugOverride { return debugOverride }
        #endif
        guard let preflight else { return nil }
        switch preflight("kTCCServiceAudioCapture" as CFString, nil) {
        case 0: return .granted
        case 1: return .denied
        default: return .notDetermined
        }
    }

    #if DEBUG
    /// -debugSystemAudioPermission、shiyinctl systempermission 蓋掉查到的權限（design §51.1）
    nonisolated(unsafe) static var debugOverride = UserDefaults.standard.string(forKey: "debugSystemAudioPermission").flatMap(SystemAudioPermission.init)
    #endif

    private static let preflight: (@convention(c) (CFString, CFDictionary?) -> Int32)? = {
        guard let handle = dlopen("/System/Library/PrivateFrameworks/TCC.framework/Versions/A/TCC", RTLD_NOW),
              let symbol = dlsym(handle, "TCCAccessPreflight") else { return nil }
        // 回傳的是 32 位元的列舉，讀成更寬的型別會讀到暫存器高位的垃圾
        return unsafeBitCast(symbol, to: (@convention(c) (CFString, CFDictionary?) -> Int32).self)
    }()
}

/// 音源：把收到的音訊轉成 16 kHz 單聲道後交給 `onSamples`。callback 在音訊執行緒上，不能做重的事。
protocol AudioSource: AnyObject {
    var onSamples: (([Float]) -> Void)? { get set }
    /// 音源發現裝置變了（design §20.2），任何執行緒都可能呼叫；Recorder 收到後會 `restart()`
    var onInterruption: (() -> Void)? { get set }
    func start() throws
    func stop()
    func restart() throws
}

extension AudioSource {
    func restart() throws {
        stop()
        try start()
    }
}

/// 麥克風那一聲道的音源（design §38.3）：可以換裝置，看得到實際在收音的是哪一支
protocol MicrophoneInput: AudioSource {
    /// 指定的輸入裝置 UID，空字串是系統預設；改了之後 `restart()` 才生效
    var deviceUID: String { get set }
    /// 實際在收音的裝置（指定的不在時是系統預設）；`start()` 成功後才有
    var current: AudioDevices.Device? { get }
}

/// 音源的 IO proc 和 Core Audio 監聽的回呼只拿這個、不拿音源本身（design §50.6）：回呼不會暫時留住音源，
/// 音源的 deinit 不會跑在 IO 佇列或 HAL 的執行緒上、在自己的回呼裡停掉自己
final class SourceCallbacks {
    var onSamples: (([Float]) -> Void)?
    var onInterruption: (() -> Void)?
    /// log 裡的名字（microphone、system audio）
    private let name: String

    init(_ name: String) { self.name = name }

    /// 裝置變了、要重新開始：log 寫原因（只有裝置編號）
    func interrupted(_ reason: String) {
        log.info("\(self.name, privacy: .public) interrupted: \(reason, privacy: .public)")
        onInterruption?()
    }
}

/// 把任意格式的 buffer 持續轉成 16 kHz 單聲道（保留重取樣的狀態，適合串流）。
/// buffer 的格式跟上一個不同（裝置在收音中換了取樣率、聲道數）就重建（design §50.3）
final class StreamConverter {
    private var converter: AVAudioConverter?

    /// 從第一個 buffer 的格式開始
    init() {}

    /// 先確認這個格式轉得過去
    init?(from format: AVAudioFormat) {
        guard let converter = Self.make(format) else { return nil }
        self.converter = converter
    }

    private static func make(_ format: AVAudioFormat) -> AVAudioConverter? {
        let converter = AVAudioConverter(from: format, to: CaptureFormat.mono)
        converter?.downmix = true
        return converter
    }

    func convert(_ buffer: AVAudioPCMBuffer) -> [Float] {
        if converter?.inputFormat != buffer.format { converter = Self.make(buffer.format) }
        guard let converter, buffer.format.sampleRate > 0 else { return [] }
        let ratio = CaptureFormat.sampleRate / buffer.format.sampleRate
        let capacity = AVAudioFrameCount(Double(buffer.frameLength) * ratio + 64)
        guard let output = AVAudioPCMBuffer(pcmFormat: CaptureFormat.mono, frameCapacity: capacity) else { return [] }
        var fed = false
        var error: NSError?
        converter.convert(to: output, error: &error) { _, status in
            if fed {
                status.pointee = .noDataNow
                return nil
            }
            fed = true
            status.pointee = .haveData
            return buffer
        }
        guard error == nil, let data = output.floatChannelData else { return [] }
        return Array(UnsafeBufferPointer(start: data[0], count: Int(output.frameLength)))
    }
}

enum CaptureError: LocalizedError {
    case noInput
    case noOutputDevice
    case unsupportedFormat
    case coreAudio(String, OSStatus)
    /// 麥克風的 IO proc 建不起來、開始不了（design §50.6）
    case microphone(OSStatus)

    var errorDescription: String? {
        switch self {
        case .noInput: return String(localized: "找不到可以用的麥克風")
        case .noOutputDevice: return String(localized: "找不到輸出裝置，沒辦法擷取系統聲音")
        case .unsupportedFormat: return String(localized: "不支援這個音訊格式")
        case .coreAudio(let step, let status): return String(localized: "\(step)失敗（錯誤代碼 \(status)）。請確認已允許拾音「錄製系統音訊」")
        case .microphone(let status): return String(localized: "麥克風沒辦法開始收音（錯誤代碼 \(status)）")
        }
    }
}
