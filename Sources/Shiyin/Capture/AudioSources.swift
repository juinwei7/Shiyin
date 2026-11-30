import AVFoundation
import CoreAudio
import Foundation
import Observation
import os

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

/// Core Audio 屬性的監聽（design §50.6）：用函式指標的 API。區塊版的在 Swift 裡拿不掉：`AudioObjectRemovePropertyListenerBlock`
/// 回傳成功、通知照來（連同一個 `let` 常數也一樣，2026-11-30 實測），重新開始後舊裝置的監聽還在，會對已經換掉的裝置送「裝置變了」。
/// 通知在 HAL 自己的執行緒上。註冊期間自己留著（HAL 拿著指向它的指標），`remove()` 之後才放掉
final class PropertyListener {
    private let object: AudioObjectID
    private var address: AudioObjectPropertyAddress
    private let action: () -> Void
    private var registered = false

    init?(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector, scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal,
          action: @escaping () -> Void) {
        self.object = object
        address = AudioObjectPropertyAddress(mSelector: selector, mScope: scope, mElement: kAudioObjectPropertyElementMain)
        self.action = action
        let context = Unmanaged.passRetained(self)
        guard AudioObjectAddPropertyListener(object, &address, Self.proc, context.toOpaque()) == noErr else {
            context.release()
            return nil
        }
        registered = true
    }

    func remove() {
        guard registered else { return }
        registered = false
        let context = Unmanaged.passUnretained(self)
        AudioObjectRemovePropertyListener(object, &address, Self.proc, context.toOpaque())
        // 拿掉的同時 HAL 的執行緒可能正在跑這個監聽：等一下才放掉，不然回呼跑到一半物件就沒了
        DispatchQueue.global().asyncAfter(deadline: .now() + 2) { context.release() }
    }

    private static let proc: AudioObjectPropertyListenerProc = { _, _, _, data in
        if let data { Unmanaged<PropertyListener>.fromOpaque(data).takeUnretainedValue().action() }
        return noErr
    }
}

/// 麥克風：用 Core Audio 的 IO proc 直接向那支麥克風收（design §50.6、D228）。可以指定輸入裝置的 UID，空字串表示系統預設。
/// 不用 AVAudioEngine：engine 跟系統預設時收的是「預設輸入＋預設輸出」的聚合裝置，輸出一變、別的 app 開關語音處理（線上會議）
/// 都會讓它停下來，只能整個重開，麥克風一直關掉又打開（GitHub #8、#34、#37）。IO proc 在格式變了時照樣送資料：
/// 聲道數照每次收到的 buffer、取樣率聽裝置的變化；只有裝置不在了、跟著的系統預設換了才要重新開始
final class MicrophoneSource: MicrophoneInput {
    /// IO proc 和監聽的回呼只拿這個、不拿 MicrophoneSource 本身：回呼不會暫時留住它，`deinit` 不會跑在 IO 佇列或 HAL 的執行緒上
    private final class Callbacks {
        var onSamples: (([Float]) -> Void)?
        var onInterruption: (() -> Void)?

        func interrupted(_ reason: String) {
            log.info("microphone interrupted: \(reason, privacy: .public)")
            onInterruption?()
        }
    }

    private let callbacks = Callbacks()
    var onSamples: (([Float]) -> Void)? {
        get { callbacks.onSamples }
        set { callbacks.onSamples = newValue }
    }
    var onInterruption: (() -> Void)? {
        get { callbacks.onInterruption }
        set { callbacks.onInterruption = newValue }
    }
    var deviceUID: String
    private(set) var current: AudioDevices.Device?
    private var deviceID = AudioObjectID(kAudioObjectUnknown)
    private var procID: AudioDeviceIOProcID?
    /// 輸入串流的格式、取樣率換成裝置現在的；聲道數照每次 IO 實際的 buffer。每次開始都換一個新的：
    /// 舊裝置的監聽在拿掉的同時可能還在跑，不會把舊裝置的格式寫進新的這一份
    private var format = OSAllocatedUnfairLock<AudioStreamBasicDescription?>(initialState: nil)
    private var listeners: [PropertyListener] = []
    private let queue = DispatchQueue(label: "com.weiwei.shiyin.microphone", qos: .userInitiated)

    init(deviceUID: String) {
        self.deviceUID = deviceUID
    }

    /// IO proc 不會跟著物件消失（engine 會），沒停的話麥克風一直開著
    deinit {
        stop()
    }

    /// 指定的裝置不在了就用系統預設（design §20.2）。重新開始在 Recorder 的背景佇列（design §50.2）
    func start() throws {
        let chosen = deviceUID.isEmpty ? nil : AudioDevices.deviceID(forUID: deviceUID)
        guard let id = chosen ?? AudioDevices.defaultInputID(), let initial = Self.inputFormat(id) else { throw CaptureError.noInput }
        deviceID = id
        let shared = OSAllocatedUnfairLock<AudioStreamBasicDescription?>(initialState: initial)
        format = shared
        let callbacks = self.callbacks
        let reader = InputReader()
        try check(AudioDeviceCreateIOProcIDWithBlock(&procID, id, queue) { _, input, _, _, _ in
            guard let format = shared.withLock({ $0 }) else { return }
            let samples = reader.read(input, format: format)
            if !samples.isEmpty { callbacks.onSamples?(samples) }
        })
        if let procID { Self.inputOnly(id, procID) }
        try check(AudioDeviceStart(id, procID))
        // 取樣率、聲道數變了（別的 app 開關語音處理時內建麥克風 1 聲道⇄3 聲道、在「音訊 MIDI 設定」改）：照新的格式解讀，不重新開始。
        // 裝置的通知可能比串流的格式早到，串流的也聽
        let refresh = { Self.refreshFormat(id, into: shared) }
        listen(id, kAudioDevicePropertyNominalSampleRate, refresh)
        listen(id, kAudioDevicePropertyStreamConfiguration, scope: kAudioDevicePropertyScopeInput, refresh)
        let stream = Self.inputStream(id)
        if let stream { listen(stream, kAudioStreamPropertyVirtualFormat, refresh) }
        // 裝置不在了、輸入的串流換了或沒了（藍牙耳機換回聽音樂的協定）：重新開始，接上現在的系統預設
        listen(id, kAudioDevicePropertyDeviceIsAlive) {
            if !AudioDevices.isAlive(id) { callbacks.interrupted("device \(id) gone") }
        }
        listen(id, kAudioDevicePropertyStreams, scope: kAudioDevicePropertyScopeInput) {
            if Self.inputStream(id) != stream { callbacks.interrupted("device \(id) input streams changed") }
        }
        // 同一個裝置換了輸入來源（插上有線耳機，內建的換成「外接麥克風」）：重新開始，正在收音的是哪一支（內建、藍牙的判斷）跟著更新
        listen(id, kAudioDevicePropertyDataSource, scope: kAudioDevicePropertyScopeInput) {
            callbacks.interrupted("device \(id) data source changed")
        }
        // 跟著系統預設時，預設的輸入換了（接上耳機、藍牙耳機切換）
        if chosen == nil {
            listen(AudioObjectID(kAudioObjectSystemObject), kAudioHardwarePropertyDefaultInputDevice) {
                if AudioDevices.defaultInputID() != id { callbacks.interrupted("default input changed from \(id)") }
            }
        }
        current = AudioDevices.device(id: id)
        log.info("microphone started: device \(id), \(Int(initial.mSampleRate)) Hz \(initial.mChannelsPerFrame) ch")
    }

    func stop() {
        listeners.forEach { $0.remove() }
        listeners = []
        if deviceID != kAudioObjectUnknown, let procID {
            AudioDeviceStop(deviceID, procID)
            AudioDeviceDestroyIOProcID(deviceID, procID)
        }
        procID = nil
        deviceID = AudioObjectID(kAudioObjectUnknown)
    }

    private func listen(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector, scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal,
                        _ action: @escaping () -> Void) {
        if let listener = PropertyListener(object, selector, scope: scope, action: action) { listeners.append(listener) }
    }

    /// 格式跟正在用的不同就換掉
    private static func refreshFormat(_ id: AudioObjectID, into format: OSAllocatedUnfairLock<AudioStreamBasicDescription?>) {
        guard let updated = inputFormat(id) else { return }
        let previous = format.withLock { (current: inout AudioStreamBasicDescription?) -> AudioStreamBasicDescription? in
            guard let old = current, old.mSampleRate != updated.mSampleRate || old.mChannelsPerFrame != updated.mChannelsPerFrame
                    || old.mFormatFlags != updated.mFormatFlags || old.mBitsPerChannel != updated.mBitsPerChannel
                    || old.mBytesPerFrame != updated.mBytesPerFrame else { return nil }
            current = updated
            return old
        }
        if let previous {
            log.info("microphone format changed: \(Int(previous.mSampleRate)) Hz \(previous.mChannelsPerFrame) ch → \(Int(updated.mSampleRate)) Hz \(updated.mChannelsPerFrame) ch")
        }
    }

    #if DEBUG
    /// 驗證用（design §50.6）：正在用的格式
    var debugFormat: [String: Double] {
        let format = format.withLock { $0 }
        return ["rate": format?.mSampleRate ?? 0, "channels": Double(format?.mChannelsPerFrame ?? 0)]
    }
    #endif

    /// 第一個輸入串流；沒有是 nil
    private static func inputStream(_ id: AudioObjectID) -> AudioObjectID? {
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyStreams, mScope: kAudioDevicePropertyScopeInput,
                                                 mElement: kAudioObjectPropertyElementMain)
        var stream = AudioObjectID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        // 只要第一個：空間只給一個時 HAL 照樣回傳第一個
        guard AudioObjectGetPropertyData(id, &address, 0, nil, &size, &stream) == noErr, size > 0, stream != kAudioObjectUnknown else { return nil }
        return stream
    }

    /// 第一個輸入串流的格式（IO proc 收到的就是這個），取樣率照裝置現在的；沒有輸入串流是 nil
    private static func inputFormat(_ id: AudioObjectID) -> AudioStreamBasicDescription? {
        guard let stream = inputStream(id) else { return nil }
        var asbd = AudioStreamBasicDescription()
        var size = UInt32(MemoryLayout<AudioStreamBasicDescription>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioStreamPropertyVirtualFormat, mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        guard AudioObjectGetPropertyData(stream, &address, 0, nil, &size, &asbd) == noErr, asbd.mFormatID == kAudioFormatLinearPCM else { return nil }
        if let rate = AudioDevices.nominalRate(id), rate > 0 { asbd.mSampleRate = rate }
        return asbd.mSampleRate > 0 ? asbd : nil
    }

    /// 只收輸入：輸入輸出在同一個裝置上時（USB 耳機、藍牙耳機的通話模式），這個 IO proc 不用輸出那一端，不讓它跟著跑。
    /// `kAudioDevicePropertyIOProcStreamUsage` 是不定長度的結構：前面是 IO proc 和串流數，後面每個串流一個開關
    private static func inputOnly(_ id: AudioObjectID, _ proc: AudioDeviceIOProcID) {
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyIOProcStreamUsage, mScope: kAudioObjectPropertyScopeOutput,
                                                 mElement: kAudioObjectPropertyElementMain)
        var size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(id, &address, 0, nil, &size) == noErr,
              Int(size) >= MemoryLayout<AudioHardwareIOProcStreamUsage>.size else { return }
        let raw = UnsafeMutableRawPointer.allocate(byteCount: Int(size), alignment: MemoryLayout<AudioHardwareIOProcStreamUsage>.alignment)
        defer { raw.deallocate() }
        let usage = raw.bindMemory(to: AudioHardwareIOProcStreamUsage.self, capacity: 1)
        usage.pointee.mIOProc = unsafeBitCast(proc, to: UnsafeMutableRawPointer.self)
        guard AudioObjectGetPropertyData(id, &address, 0, nil, &size, raw) == noErr, usage.pointee.mNumberStreams > 0,
              let offset = MemoryLayout<AudioHardwareIOProcStreamUsage>.offset(of: \.mStreamIsOn) else { return }
        let count = Int(usage.pointee.mNumberStreams)
        raw.advanced(by: offset).bindMemory(to: UInt32.self, capacity: count).update(repeating: 0, count: count)
        let status = AudioObjectSetPropertyData(id, &address, 0, nil, size, raw)
        log.info("microphone: output streams off for device \(id) (\(count), status \(status))")
    }

    private func check(_ status: OSStatus) throws {
        if status != noErr {
            stop()
            throw CaptureError.microphone(status)
        }
    }
}

/// 把麥克風 IO proc 收到的 buffer 轉成 16 kHz 單聲道（只在麥克風的 IO 佇列上用）。聲道數照這次的 buffer：一個 buffer 是交錯的
/// N 聲道；好幾個單聲道的 buffer（不交錯，或裝置有好幾個單聲道的輸入串流）都當成這支麥克風的聲道；好幾個多聲道的串流只用第一個。
/// 自己混成單聲道再交給 StreamConverter：超過 2 聲道時 AVAudioFormat 要另外給聲道配置，AVAudioConverter 的 downmix 也只輸出 0
/// （別的 app 開語音處理時內建麥克風是 3 聲道）。不是 32 位元浮點的（少見）先轉成同樣聲道數的浮點
private final class InputReader {
    private typealias Channel = (data: UnsafePointer<Float>, stride: Int)
    private let converter = StreamConverter()
    /// 兩個單聲道 buffer 輪流用（IO 大約每 10 毫秒一次，不要每次配記憶體）：轉換器還沒讀完上一個時不會被這一次覆寫
    private var monos: [AVAudioPCMBuffer?] = [nil, nil]
    private var slot = 0
    /// 超過 2 聲道時每個聲道平滑後的音量、正在平均的聲道（louder）
    private var power: [Float] = []
    private var included: Set<Int> = []
    /// 整數格式換成浮點用的轉換器（輸入格式變了才重建）
    private var toFloat: (input: AVAudioFormat, converter: AVAudioConverter)?

    func read(_ input: UnsafePointer<AudioBufferList>, format: AudioStreamBasicDescription) -> [Float] {
        let list = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: input))
        guard let first = list.first, first.mNumberChannels > 0, first.mDataByteSize > 0 else { return [] }
        let separate = list.count > 1 && list.allSatisfy { $0.mNumberChannels == 1 }
        let buffers = separate ? Array(list) : [first]
        let channels = separate ? buffers.count : Int(first.mNumberChannels)
        // 每個聲道：資料的開頭和樣本之間的間隔（不交錯是各自的 buffer、間隔 1；交錯是同一個 buffer、間隔聲道數）
        var sources: [Channel] = []
        let frames: Int
        var floats: AVAudioPCMBuffer?   // 整數格式換成的浮點，用完才能放掉
        if format.mFormatFlags & kAudioFormatFlagIsFloat != 0, format.mBitsPerChannel == 32 {
            if separate {
                for item in buffers { if let data = item.mData { sources.append((UnsafePointer(data.assumingMemoryBound(to: Float.self)), 1)) } }
            } else if let data = first.mData {
                let base = UnsafePointer(data.assumingMemoryBound(to: Float.self))
                for c in 0..<channels { sources.append((base + c, channels)) }
            }
            frames = buffers.map { Int($0.mDataByteSize) / MemoryLayout<Float>.size / (separate ? 1 : channels) }.min() ?? 0
        } else {
            floats = floatCopy(buffers, channels: channels, format: format)
            guard let floats, let data = floats.floatChannelData else { return [] }
            for c in 0..<channels { sources.append((UnsafePointer(data[c]), 1)) }
            frames = Int(floats.frameLength)
        }
        guard frames > 0, !sources.isEmpty, let buffer = monoBuffer(rate: format.mSampleRate, frames: frames),
              let out = buffer.floatChannelData?[0] else { return [] }
        let used = sources.count > 2 ? louder(sources, frames: frames) : sources
        let scale = 1 / Float(used.count)
        out.update(repeating: 0, count: frames)
        for source in used {
            for i in 0..<frames { out[i] += source.data[i * source.stride] * scale }
        }
        withExtendedLifetime(floats) {}
        return converter.convert(buffer)
    }

    /// 超過 2 聲道時只平均跟最大聲的差 20 dB 以內的聲道：多輸入的錄音介面只有一個孔接麥克風時，不會被其他沒接的聲道稀釋；
    /// 別的 app 開語音處理時內建麥克風的 3 個收音孔差不多大聲，照樣平均。音量平滑約 0.2 秒、加上遲滯（低於最大的 1/300 才拿掉，
    /// 回到 1/100 以上才加回來），不會每個 buffer 換一次、大小聲一跳一跳
    private func louder(_ sources: [Channel], frames: Int) -> [Channel] {
        if power.count != sources.count {
            power = Array(repeating: 0, count: sources.count)
            included = Set(sources.indices)
        }
        for (c, source) in sources.enumerated() {
            var sum: Float = 0
            for i in 0..<frames {
                let v = source.data[i * source.stride]
                sum += v * v
            }
            power[c] += (sum / Float(frames) - power[c]) * 0.05
        }
        guard let peak = power.max(), peak > 0 else { return sources }
        for c in sources.indices {
            if power[c] < peak / 300 { included.remove(c) } else if power[c] >= peak / 100 { included.insert(c) }
        }
        let chosen = sources.indices.filter { included.contains($0) }.map { sources[$0] }
        return chosen.isEmpty ? sources : chosen
    }

    private func monoBuffer(rate: Double, frames: Int) -> AVAudioPCMBuffer? {
        slot ^= 1
        if let mono = monos[slot], mono.format.sampleRate == rate, Int(mono.frameCapacity) >= frames {
            mono.frameLength = AVAudioFrameCount(frames)
            return mono
        }
        guard let format = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: rate, channels: 1, interleaved: false),
              let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(max(frames, 4096))) else { return nil }
        buffer.frameLength = AVAudioFrameCount(frames)
        monos[slot] = buffer
        return buffer
    }

    /// 整數格式（少見）：用 AVAudioConverter 換成同樣聲道數、不交錯的 32 位元浮點（不混音）。超過 2 聲道給「依序的獨立聲道」配置
    private func floatCopy(_ buffers: [AudioBuffer], channels: Int, format: AudioStreamBasicDescription) -> AVAudioPCMBuffer? {
        var asbd = format
        let separate = buffers.count > 1
        let sampleBytes = format.mFormatFlags & kAudioFormatFlagIsNonInterleaved != 0
            ? format.mBytesPerFrame : format.mBytesPerFrame / max(1, format.mChannelsPerFrame)
        asbd.mChannelsPerFrame = UInt32(channels)
        if separate { asbd.mFormatFlags |= kAudioFormatFlagIsNonInterleaved } else { asbd.mFormatFlags &= ~kAudioFormatFlagIsNonInterleaved }
        asbd.mBytesPerFrame = separate ? sampleBytes : sampleBytes * UInt32(channels)
        asbd.mFramesPerPacket = 1
        asbd.mBytesPerPacket = asbd.mBytesPerFrame
        let layout = channels > 2 ? AVAudioChannelLayout(layoutTag: kAudioChannelLayoutTag_DiscreteInOrder | UInt32(channels)) : nil
        guard let input = layout.map({ AVAudioFormat(streamDescription: &asbd, channelLayout: $0) }) ?? AVAudioFormat(streamDescription: &asbd) else { return nil }
        if toFloat?.input != input {
            let output = layout.map { AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: asbd.mSampleRate, interleaved: false, channelLayout: $0) }
                ?? AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: asbd.mSampleRate, channels: AVAudioChannelCount(channels), interleaved: false)
            guard let output, let converter = AVAudioConverter(from: input, to: output) else { return nil }
            toFloat = (input, converter)
        }
        guard let (input, converter) = toFloat else { return nil }
        let list = AudioBufferList.allocate(maximumBuffers: buffers.count)
        defer { free(list.unsafeMutablePointer) }
        for (i, item) in buffers.enumerated() { list[i] = item }
        guard let source = AVAudioPCMBuffer(pcmFormat: input, bufferListNoCopy: list.unsafePointer, deallocator: nil),
              let output = AVAudioPCMBuffer(pcmFormat: converter.outputFormat, frameCapacity: source.frameLength) else { return nil }
        do { try converter.convert(to: output, from: source) } catch { return nil }
        return output
    }
}

/// 電腦播放的聲音（Core Audio process tap，macOS 14.4+，design §5.1）
final class SystemAudioSource: AudioSource {
    var onSamples: (([Float]) -> Void)?
    var onInterruption: (() -> Void)?
    private var tapID = AudioObjectID(kAudioObjectUnknown)
    private var aggregateID = AudioObjectID(kAudioObjectUnknown)
    private var procID: AudioDeviceIOProcID?
    /// 預設輸出、取樣率、tap 格式的監聽
    private var listeners: [PropertyListener] = []
    /// IO 收到的資料照這個格式解讀。輸出裝置換了取樣率（藍牙耳機切換成通話模式、在「音訊 MIDI 設定」改）時 tap 的格式跟著變，
    /// 監聽到就換成新的；不換的話資料被當成舊的取樣率，電腦聲音錄起來會變快或變慢（design §50.5；GitHub #33）
    private let format = OSAllocatedUnfairLock<AVAudioFormat?>(initialState: nil)
    private let queue = DispatchQueue(label: "com.weiwei.shiyin.systemaudio", qos: .userInitiated)

    func start() throws {
        // 排除自己（播放錄音時不要錄進去）
        let own = AudioDevices.processObject(pid: ProcessInfo.processInfo.processIdentifier)
        let description = CATapDescription(stereoGlobalTapButExcludeProcesses: own.map { [$0] } ?? [])
        description.uuid = UUID()
        description.muteBehavior = .unmuted
        description.isPrivate = true
        try check(AudioHardwareCreateProcessTap(description, &tapID), String(localized: "建立系統聲音擷取"))

        guard let outputUID = AudioDevices.defaultOutputUID() else { throw CaptureError.noOutputDevice }
        let aggregate: [String: Any] = [
            kAudioAggregateDeviceNameKey: String(localized: "拾音系統聲音"),
            kAudioAggregateDeviceUIDKey: UUID().uuidString,
            kAudioAggregateDeviceMainSubDeviceKey: outputUID,
            kAudioAggregateDeviceIsPrivateKey: true,
            kAudioAggregateDeviceIsStackedKey: false,
            kAudioAggregateDeviceTapAutoStartKey: true,
            kAudioAggregateDeviceSubDeviceListKey: [[kAudioSubDeviceUIDKey: outputUID]],
            kAudioAggregateDeviceTapListKey: [[kAudioSubTapDriftCompensationKey: true,
                                               kAudioSubTapUIDKey: description.uuid.uuidString]],
        ]
        try check(AudioHardwareCreateAggregateDevice(aggregate as CFDictionary, &aggregateID), String(localized: "建立聚合裝置"))

        var asbd = AudioStreamBasicDescription()
        var size = UInt32(MemoryLayout<AudioStreamBasicDescription>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioTapPropertyFormat, mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        try check(AudioObjectGetPropertyData(tapID, &address, 0, nil, &size, &asbd), String(localized: "讀取系統聲音格式"))
        let tapRate = asbd.mSampleRate
        // 資料照聚合裝置的取樣率送來（跟著輸出裝置），tap 的格式不一定跟著變（design §50.5）
        if let rate = AudioDevices.nominalRate(aggregateID), rate > 0 { asbd.mSampleRate = rate }
        guard let format = AVAudioFormat(streamDescription: &asbd), let converter = StreamConverter(from: format) else {
            throw CaptureError.unsupportedFormat
        }
        log.info("system audio format: tap \(Int(tapRate)) Hz, device \(Int(asbd.mSampleRate)) Hz")
        self.format.withLock { $0 = format }
        let current = self.format
        try check(AudioDeviceCreateIOProcIDWithBlock(&procID, aggregateID, queue) { [weak self] _, input, _, _, _ in
            // 格式換了時 converter 自己重建（StreamConverter 看每個 buffer 的格式）
            guard let format = current.withLock({ $0 }),
                  let buffer = AVAudioPCMBuffer(pcmFormat: format, bufferListNoCopy: input, deallocator: nil) else { return }
            let samples = converter.convert(buffer)
            if !samples.isEmpty { self?.onSamples?(samples) }
        }, String(localized: "建立系統聲音的 IO"))
        try check(AudioDeviceStart(aggregateID, procID), String(localized: "開始擷取系統聲音"))
        // 預設輸出換了（接上耳機、換成藍牙喇叭）：聚合裝置還綁著舊的輸出，要用新的重建（design §20.2）
        let output = PropertyListener(AudioObjectID(kAudioObjectSystemObject), kAudioHardwarePropertyDefaultOutputDevice) { [weak self] in
            self?.onInterruption?()
        }
        // 輸出裝置換了取樣率：聚合裝置的取樣率跟著變，照新的取樣率解讀（不用重新連接，錄音不中斷）。tap 的格式也聽，哪個先到都一樣
        let (tap, device) = (tapID, aggregateID)
        let refresh: () -> Void = { [weak self] in self?.refreshFormat(tap: tap, aggregate: device) }
        listeners = [output, PropertyListener(tapID, kAudioTapPropertyFormat, action: refresh),
                     PropertyListener(aggregateID, kAudioDevicePropertyNominalSampleRate, action: refresh)].compactMap { $0 }
    }

    /// tap 的格式配上聚合裝置現在的取樣率，跟正在用的不同就換掉
    private func refreshFormat(tap: AudioObjectID, aggregate: AudioObjectID) {
        guard var asbd = Self.tapFormat(tap) else { return }
        let tapRate = asbd.mSampleRate
        if let rate = AudioDevices.nominalRate(aggregate), rate > 0 { asbd.mSampleRate = rate }
        guard let updated = AVAudioFormat(streamDescription: &asbd) else { return }
        let previous = format.withLock { (current: inout AVAudioFormat?) -> Double? in
            guard current != updated else { return nil }
            defer { current = updated }
            return current?.sampleRate ?? 0
        }
        if let previous { log.info("system audio format changed: \(Int(previous)) Hz → \(Int(updated.sampleRate)) Hz (tap \(Int(tapRate)) Hz)") }
    }

    #if DEBUG
    /// 驗證用（design §50.4）：正在用的取樣率。不在主執行緒讀 HAL 的屬性（重新連接時會等很久）
    var debugFormat: [String: Double] { ["rate": format.withLock { $0?.sampleRate } ?? 0] }
    #endif

    /// tap 現在的格式
    private static func tapFormat(_ tap: AudioObjectID) -> AudioStreamBasicDescription? {
        guard tap != kAudioObjectUnknown else { return nil }
        var asbd = AudioStreamBasicDescription()
        var size = UInt32(MemoryLayout<AudioStreamBasicDescription>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioTapPropertyFormat, mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        return AudioObjectGetPropertyData(tap, &address, 0, nil, &size, &asbd) == noErr ? asbd : nil
    }

    /// 一定要依序清乾淨，否則 HAL 可能卡住（design §5.1）
    func stop() {
        listeners.forEach { $0.remove() }
        listeners = []
        if aggregateID != kAudioObjectUnknown {
            if let procID {
                AudioDeviceStop(aggregateID, procID)
                AudioDeviceDestroyIOProcID(aggregateID, procID)
            }
            AudioHardwareDestroyAggregateDevice(aggregateID)
        }
        if tapID != kAudioObjectUnknown { AudioHardwareDestroyProcessTap(tapID) }
        procID = nil
        aggregateID = AudioObjectID(kAudioObjectUnknown)
        tapID = AudioObjectID(kAudioObjectUnknown)
    }

    private func check(_ status: OSStatus, _ step: String) throws {
        if status != noErr {
            stop()
            throw CaptureError.coreAudio(step, status)
        }
    }
}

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

/// Core Audio 裝置查詢
enum AudioDevices {
    struct Device: Identifiable, Hashable {
        var id: String { uid }
        var uid: String
        var name: String
        /// 連接方式（`kAudioDevicePropertyTransportType`）：藍牙、內建、USB…
        var transport: UInt32 = 0
        /// 輸入的 data source（`kAudioDevicePropertyDataSource`）：內建的麥克風是 imic，耳機孔的「外接麥克風」是 emic
        var dataSource: UInt32 = 0

        var isBluetooth: Bool { transport == kAudioDeviceTransportTypeBluetooth || transport == kAudioDeviceTransportTypeBluetoothLE }
        /// 這台 Mac 本身的麥克風。耳機孔的輸入連接方式也是內建，要用 data source 排除（2026-11-02：插著有線耳機時，
        /// 藍牙提示的按鈕變成「改用 外接麥克風」）
        var isBuiltIn: Bool { transport == kAudioDeviceTransportTypeBuiltIn && dataSource != AudioDevices.externalMicSource }
    }

    /// 四字碼 emic（外接麥克風）
    static let externalMicSource: UInt32 = 0x656D_6963

    static func inputDevices() -> [Device] {
        allDevices().compactMap { id in hasInputStreams(id) ? device(id: id) : nil }
    }

    static func device(id: AudioDeviceID) -> Device? {
        guard id != kAudioObjectUnknown, let uid = string(id, kAudioDevicePropertyDeviceUID),
              let name = string(id, kAudioObjectPropertyName) else { return nil }
        var transport: UInt32 = 0
        var size = UInt32(MemoryLayout<UInt32>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyTransportType, mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        _ = AudioObjectGetPropertyData(id, &address, 0, nil, &size, &transport)
        var source: UInt32 = 0
        address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyDataSource, mScope: kAudioDevicePropertyScopeInput,
                                             mElement: kAudioObjectPropertyElementMain)
        size = UInt32(MemoryLayout<UInt32>.size)
        _ = AudioObjectGetPropertyData(id, &address, 0, nil, &size, &source)
        return Device(uid: uid, name: name, transport: transport, dataSource: source)
    }

    /// 裝置還在（沒有拔掉、藍牙沒有斷）
    static func isAlive(_ id: AudioObjectID) -> Bool {
        var alive: UInt32 = 0
        var size = UInt32(MemoryLayout<UInt32>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyDeviceIsAlive, mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        return AudioObjectGetPropertyData(id, &address, 0, nil, &size, &alive) == noErr && alive != 0
    }

    /// 系統預設的輸入裝置
    static func defaultInput() -> Device? {
        defaultInputID().flatMap(device(id:))
    }

    /// 裝置現在的取樣率
    static func nominalRate(_ id: AudioObjectID) -> Double? {
        guard id != kAudioObjectUnknown else { return nil }
        var rate = Float64(0)
        var size = UInt32(MemoryLayout<Float64>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyNominalSampleRate, mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        return AudioObjectGetPropertyData(id, &address, 0, nil, &size, &rate) == noErr ? rate : nil
    }

    static func defaultInputID() -> AudioDeviceID? {
        var id = AudioDeviceID(0)
        var size = UInt32(MemoryLayout<AudioDeviceID>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultInputDevice,
                                                 mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        guard AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &size, &id) == noErr,
              id != kAudioObjectUnknown else { return nil }
        return id
    }

    static func deviceID(forUID uid: String) -> AudioDeviceID? {
        allDevices().first { string($0, kAudioDevicePropertyDeviceUID) == uid }
    }

    static func defaultOutputUID() -> String? {
        var id = AudioDeviceID(0)
        var size = UInt32(MemoryLayout<AudioDeviceID>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultOutputDevice,
                                                 mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        guard AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &size, &id) == noErr else { return nil }
        return string(id, kAudioDevicePropertyDeviceUID)
    }

    static func processObject(pid: pid_t) -> AudioObjectID? {
        var pid = pid
        var object = AudioObjectID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyTranslatePIDToProcessObject,
                                                 mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        let status = AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address,
                                                UInt32(MemoryLayout<pid_t>.size), &pid, &size, &object)
        return status == noErr && object != kAudioObjectUnknown ? object : nil
    }

    private static func allDevices() -> [AudioDeviceID] {
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDevices,
                                                 mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        var size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &size) == noErr else { return [] }
        var ids = [AudioDeviceID](repeating: 0, count: Int(size) / MemoryLayout<AudioDeviceID>.size)
        guard AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &size, &ids) == noErr else { return [] }
        return ids
    }

    private static func hasInputStreams(_ id: AudioDeviceID) -> Bool {
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyStreams, mScope: kAudioDevicePropertyScopeInput,
                                                 mElement: kAudioObjectPropertyElementMain)
        var size: UInt32 = 0
        return AudioObjectGetPropertyDataSize(id, &address, 0, nil, &size) == noErr && size > 0
    }

    private static func string(_ id: AudioObjectID, _ selector: AudioObjectPropertySelector) -> String? {
        var address = AudioObjectPropertyAddress(mSelector: selector, mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        var value: Unmanaged<CFString>?
        var size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        guard AudioObjectGetPropertyData(id, &address, 0, nil, &size, &value) == noErr, let value else { return nil }
        return value.takeRetainedValue() as String
    }
}

/// 這台電腦的麥克風清單和系統預設（design §38.1）：接上、拔掉裝置或系統換了預設就更新。
/// 錄音按鈕的選單、錄音畫面、設定頁共用
@MainActor @Observable
final class MicrophoneMonitor {
    static let shared = MicrophoneMonitor()

    private(set) var inputs: [AudioDevices.Device] = []
    private(set) var defaultInput: AudioDevices.Device?
    #if DEBUG
    /// shiyinctl fakemic：假的麥克風（只在記憶體，模擬錄音用，design §38.7）；`fakeDefault` 是假裝的系統預設
    var fakes: [AudioDevices.Device] = [] { didSet { refresh() } }
    var fakeDefault: String? { didSet { refresh() } }
    #endif

    /// 錄音的音源在背景重新開始（design §50.2），模擬錄音的 FileSource 在那裡讀這份；`refresh()` 時更新
    private nonisolated static let snapshot = OSAllocatedUnfairLock<(inputs: [AudioDevices.Device], defaultInput: AudioDevices.Device?)>(
        initialState: ([], nil))

    nonisolated static func resolveSnapshot(_ uid: String) -> AudioDevices.Device? {
        let (inputs, preset) = snapshot.withLock { $0 }
        return (uid.isEmpty ? nil : inputs.first { $0.uid == uid }) ?? preset
    }

    private init() {
        refresh()
        for selector in [kAudioHardwarePropertyDevices, kAudioHardwarePropertyDefaultInputDevice] {
            var address = AudioObjectPropertyAddress(mSelector: selector, mScope: kAudioObjectPropertyScopeGlobal,
                                                     mElement: kAudioObjectPropertyElementMain)
            AudioObjectAddPropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &address, .main) { [weak self] _, _ in
                MainActor.assumeIsolated { self?.refresh() }
            }
        }
    }

    /// 值真的變了才設（design §25）
    func refresh() {
        var list = AudioDevices.inputDevices()
        var preset = AudioDevices.defaultInput()
        #if DEBUG
        list += fakes
        if let fakeDefault { preset = list.first { $0.uid == fakeDefault } }
        #endif
        if list != inputs { inputs = list }
        if preset != defaultInput { defaultInput = preset }
        let current = (list, preset)
        Self.snapshot.withLock { $0 = current }
    }

    /// 這個設定實際會用哪一支：指定的在就用它，不在或沒指定就是系統預設
    func resolve(_ uid: String) -> AudioDevices.Device? {
        (uid.isEmpty ? nil : inputs.first { $0.uid == uid }) ?? defaultInput
    }

    /// 選單的 `.id`：清單或預設變了就換一個新的選單（工具列的選單建立一次就不更新）
    var signature: String { inputs.map(\.uid).joined(separator: ",") + "|" + (defaultInput?.uid ?? "") }
}
