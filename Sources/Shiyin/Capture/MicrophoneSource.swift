import AVFoundation
import CoreAudio
import os

/// 麥克風：用 Core Audio 的 IO proc 直接向那支麥克風收（design §50.6、D228）。可以指定輸入裝置的 UID，空字串表示系統預設。
/// 不用 AVAudioEngine：engine 跟系統預設時收的是「預設輸入＋預設輸出」的聚合裝置，輸出一變、別的 app 開關語音處理（線上會議）
/// 都會讓它停下來，只能整個重開，麥克風一直關掉又打開（GitHub #8、#34、#37）。IO proc 在格式變了時照樣送資料：
/// 聲道數照每次收到的 buffer、取樣率聽裝置的變化；只有裝置不在了、跟著的系統預設換了才要重新開始
final class MicrophoneSource: MicrophoneInput {
    private let callbacks = SourceCallbacks("microphone")
    var onSamples: (([Float]) -> Void)? {
        get { callbacks.onSamples }
        set { callbacks.onSamples = newValue }
    }
    var onInterruption: (() -> Void)? {
        get { callbacks.onInterruption }
        set { callbacks.onInterruption = newValue }
    }
    /// 錄音畫面換麥克風時在主執行緒改，重新開始在 Recorder 的背景佇列讀（那時可能正好在重新連接）：用鎖
    private let chosenUID: OSAllocatedUnfairLock<String>
    var deviceUID: String {
        get { chosenUID.withLock { $0 } }
        set { chosenUID.withLock { $0 = newValue } }
    }
    private(set) var current: AudioDevices.Device?
    private var deviceID = AudioObjectID(kAudioObjectUnknown)
    private var procID: AudioDeviceIOProcID?
    /// 輸入串流的格式、取樣率換成裝置現在的；聲道數照每次 IO 實際的 buffer。每次開始都換一個新的：
    /// 舊裝置的監聽在拿掉的同時可能還在跑，不會把舊裝置的格式寫進新的這一份
    private var format = OSAllocatedUnfairLock<AudioStreamBasicDescription?>(initialState: nil)
    private var listeners: [PropertyListener] = []
    private let queue = DispatchQueue(label: "com.weiwei.shiyin.microphone", qos: .userInitiated)

    init(deviceUID: String) {
        chosenUID = OSAllocatedUnfairLock(initialState: deviceUID)
    }

    /// IO proc 不會跟著物件消失（engine 會），沒停的話麥克風一直開著
    deinit {
        stop()
    }

    /// 指定的裝置不在了就用系統預設（design §20.2）。重新開始在 Recorder 的背景佇列（design §50.2）
    func start() throws {
        let uid = deviceUID
        let chosen = uid.isEmpty ? nil : AudioDevices.deviceID(forUID: uid)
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
            listen(AudioHAL.system, kAudioHardwarePropertyDefaultInputDevice) {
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
        AudioHAL.object(id, kAudioDevicePropertyStreams, scope: kAudioDevicePropertyScopeInput)
    }

    /// 第一個輸入串流的格式（IO proc 收到的就是這個），取樣率照裝置現在的；沒有輸入串流是 nil
    private static func inputFormat(_ id: AudioObjectID) -> AudioStreamBasicDescription? {
        guard let stream = inputStream(id),
              var asbd = AudioHAL.value(stream, kAudioStreamPropertyVirtualFormat, as: AudioStreamBasicDescription.self),
              asbd.mFormatID == kAudioFormatLinearPCM else { return nil }
        if let rate = AudioDevices.nominalRate(id), rate > 0 { asbd.mSampleRate = rate }
        return asbd.mSampleRate > 0 ? asbd : nil
    }

    /// 只收輸入：輸入輸出在同一個裝置上時（USB 耳機、藍牙耳機的通話模式），這個 IO proc 不用輸出那一端，不讓它跟著跑。
    /// `kAudioDevicePropertyIOProcStreamUsage` 是不定長度的結構：前面是 IO proc 和串流數，後面每個串流一個開關
    private static func inputOnly(_ id: AudioObjectID, _ proc: AudioDeviceIOProcID) {
        var address = AudioHAL.address(kAudioDevicePropertyIOProcStreamUsage, kAudioObjectPropertyScopeOutput)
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
