import CoreAudio
import Foundation
import Observation
import os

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
        guard id != kAudioObjectUnknown, let uid = AudioHAL.string(id, kAudioDevicePropertyDeviceUID),
              let name = AudioHAL.string(id, kAudioObjectPropertyName) else { return nil }
        return Device(uid: uid, name: name, transport: AudioHAL.value(id, kAudioDevicePropertyTransportType, as: UInt32.self) ?? 0,
                      dataSource: AudioHAL.value(id, kAudioDevicePropertyDataSource, scope: kAudioDevicePropertyScopeInput, as: UInt32.self) ?? 0)
    }

    /// 裝置還在（沒有拔掉、藍牙沒有斷）
    static func isAlive(_ id: AudioObjectID) -> Bool {
        (AudioHAL.value(id, kAudioDevicePropertyDeviceIsAlive, as: UInt32.self) ?? 0) != 0
    }

    /// 系統預設的輸入裝置
    static func defaultInput() -> Device? {
        defaultInputID().flatMap(device(id:))
    }

    /// 裝置現在的取樣率
    static func nominalRate(_ id: AudioObjectID) -> Double? {
        AudioHAL.value(id, kAudioDevicePropertyNominalSampleRate, as: Float64.self)
    }

    static func defaultInputID() -> AudioDeviceID? {
        AudioHAL.object(AudioHAL.system, kAudioHardwarePropertyDefaultInputDevice)
    }

    static func deviceID(forUID uid: String) -> AudioDeviceID? {
        allDevices().first { AudioHAL.string($0, kAudioDevicePropertyDeviceUID) == uid }
    }

    static func defaultOutputUID() -> String? {
        AudioHAL.object(AudioHAL.system, kAudioHardwarePropertyDefaultOutputDevice).flatMap { AudioHAL.string($0, kAudioDevicePropertyDeviceUID) }
    }

    static func processObject(pid: pid_t) -> AudioObjectID? {
        var pid = pid
        var object = AudioObjectID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        var address = AudioHAL.address(kAudioHardwarePropertyTranslatePIDToProcessObject)
        let status = AudioObjectGetPropertyData(AudioHAL.system, &address,
                                                UInt32(MemoryLayout<pid_t>.size), &pid, &size, &object)
        return status == noErr && object != kAudioObjectUnknown ? object : nil
    }

    private static func allDevices() -> [AudioDeviceID] {
        AudioHAL.objects(AudioHAL.system, kAudioHardwarePropertyDevices)
    }

    private static func hasInputStreams(_ id: AudioDeviceID) -> Bool {
        !AudioHAL.objects(id, kAudioDevicePropertyStreams, scope: kAudioDevicePropertyScopeInput).isEmpty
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
            var address = AudioHAL.address(selector)
            AudioObjectAddPropertyListenerBlock(AudioHAL.system, &address, .main) { [weak self] _, _ in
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
