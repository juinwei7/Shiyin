import AVFoundation
import CoreAudio
import os

/// 電腦播放的聲音（Core Audio process tap，macOS 14.4+，design §5.1）
final class SystemAudioSource: AudioSource {
    private let callbacks = SourceCallbacks("system audio")
    var onSamples: (([Float]) -> Void)? {
        get { callbacks.onSamples }
        set { callbacks.onSamples = newValue }
    }
    var onInterruption: (() -> Void)? {
        get { callbacks.onInterruption }
        set { callbacks.onInterruption = newValue }
    }
    private var tapID = AudioObjectID(kAudioObjectUnknown)
    private var aggregateID = AudioObjectID(kAudioObjectUnknown)
    private var procID: AudioDeviceIOProcID?
    /// 預設輸出、取樣率、tap 格式的監聽
    private var listeners: [PropertyListener] = []
    /// IO 收到的資料照這個格式解讀。輸出裝置換了取樣率（藍牙耳機切換成通話模式、在「音訊 MIDI 設定」改）時 tap 的格式跟著變，
    /// 監聽到就換成新的；不換的話資料被當成舊的取樣率，電腦聲音錄起來會變快或變慢（design §50.5；GitHub #33）。
    /// 每次開始都換一個新的（同麥克風）
    private var format = OSAllocatedUnfairLock<AVAudioFormat?>(initialState: nil)
    private let queue = DispatchQueue(label: "com.weiwei.shiyin.systemaudio", qos: .userInitiated)

    /// 沒停的話 tap 和聚合裝置一直留著（同麥克風）
    deinit {
        stop()
    }

    func start() throws {
        // 排除自己（播放錄音時不要錄進去）
        let own = AudioDevices.processObject(pid: ProcessInfo.processInfo.processIdentifier)
        let description = CATapDescription(stereoGlobalTapButExcludeProcesses: own.map { [$0] } ?? [])
        description.uuid = UUID()
        description.muteBehavior = .unmuted
        description.isPrivate = true
        try check(AudioHardwareCreateProcessTap(description, &tapID), String(localized: "建立系統聲音擷取"))

        guard let outputUID = AudioDevices.defaultOutputUID() else {
            stop()
            throw CaptureError.noOutputDevice
        }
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
        var address = AudioHAL.address(kAudioTapPropertyFormat)
        try check(AudioObjectGetPropertyData(tapID, &address, 0, nil, &size, &asbd), String(localized: "讀取系統聲音格式"))
        let tapRate = asbd.mSampleRate
        // 資料照聚合裝置的取樣率送來（跟著輸出裝置），tap 的格式不一定跟著變（design §50.5）
        if let rate = AudioDevices.nominalRate(aggregateID), rate > 0 { asbd.mSampleRate = rate }
        guard let format = AVAudioFormat(streamDescription: &asbd), let converter = StreamConverter(from: format) else {
            stop()
            throw CaptureError.unsupportedFormat
        }
        log.info("system audio format: tap \(Int(tapRate)) Hz, device \(Int(asbd.mSampleRate)) Hz")
        let shared = OSAllocatedUnfairLock<AVAudioFormat?>(initialState: format)
        self.format = shared
        let callbacks = self.callbacks
        try check(AudioDeviceCreateIOProcIDWithBlock(&procID, aggregateID, queue) { _, input, _, _, _ in
            // 格式換了時 converter 自己重建（StreamConverter 看每個 buffer 的格式）
            guard let format = shared.withLock({ $0 }),
                  let buffer = AVAudioPCMBuffer(pcmFormat: format, bufferListNoCopy: input, deallocator: nil) else { return }
            let samples = converter.convert(buffer)
            if !samples.isEmpty { callbacks.onSamples?(samples) }
        }, String(localized: "建立系統聲音的 IO"))
        try check(AudioDeviceStart(aggregateID, procID), String(localized: "開始擷取系統聲音"))
        // 預設輸出換了（接上耳機、換成藍牙喇叭）：聚合裝置還綁著舊的輸出，要用新的重建（design §20.2）
        let output = PropertyListener(AudioHAL.system, kAudioHardwarePropertyDefaultOutputDevice) {
            callbacks.interrupted("default output changed")
        }
        // 輸出裝置換了取樣率：聚合裝置的取樣率跟著變，照新的取樣率解讀（不用重新連接，錄音不中斷）。tap 的格式也聽，哪個先到都一樣
        let (tap, device) = (tapID, aggregateID)
        let refresh = { Self.refreshFormat(tap: tap, aggregate: device, into: shared) }
        listeners = [output, PropertyListener(tapID, kAudioTapPropertyFormat, action: refresh),
                     PropertyListener(aggregateID, kAudioDevicePropertyNominalSampleRate, action: refresh)].compactMap { $0 }
    }

    /// tap 的格式配上聚合裝置現在的取樣率，跟正在用的不同就換掉
    private static func refreshFormat(tap: AudioObjectID, aggregate: AudioObjectID, into format: OSAllocatedUnfairLock<AVAudioFormat?>) {
        guard var asbd = tapFormat(tap) else { return }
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
        AudioHAL.value(tap, kAudioTapPropertyFormat, as: AudioStreamBasicDescription.self)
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
