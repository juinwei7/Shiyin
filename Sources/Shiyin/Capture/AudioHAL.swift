import CoreAudio
import Foundation

/// Core Audio 物件的屬性（AudioObjectGetPropertyData 的樣板）：讀不到是 nil
enum AudioHAL {
    static let system = AudioObjectID(kAudioObjectSystemObject)

    static func address(_ selector: AudioObjectPropertySelector, _ scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: selector, mScope: scope, mElement: kAudioObjectPropertyElementMain)
    }

    /// 固定大小、可以直接複製的值（UInt32、Float64、AudioObjectID、AudioStreamBasicDescription）。
    /// 陣列的屬性只給一個的空間時 HAL 回傳第一個（例如第一個輸入串流）
    static func value<T>(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector,
                         scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal, as type: T.Type = T.self) -> T? {
        guard object != kAudioObjectUnknown else { return nil }
        var address = address(selector, scope)
        var size = UInt32(MemoryLayout<T>.size)
        let raw = UnsafeMutableRawPointer.allocate(byteCount: MemoryLayout<T>.size, alignment: MemoryLayout<T>.alignment)
        defer { raw.deallocate() }
        guard AudioObjectGetPropertyData(object, &address, 0, nil, &size, raw) == noErr, Int(size) == MemoryLayout<T>.size else { return nil }
        return raw.load(as: T.self)
    }

    /// 物件編號，0（kAudioObjectUnknown）當成沒有
    static func object(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector,
                       scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal) -> AudioObjectID? {
        value(object, selector, scope: scope, as: AudioObjectID.self).flatMap { $0 == kAudioObjectUnknown ? nil : $0 }
    }

    static func string(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector) -> String? {
        var address = address(selector)
        var value: Unmanaged<CFString>?
        var size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        guard AudioObjectGetPropertyData(object, &address, 0, nil, &size, &value) == noErr, let value else { return nil }
        return value.takeRetainedValue() as String
    }

    /// 長度不定的物件編號陣列（裝置、串流）
    static func objects(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector,
                        scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal) -> [AudioObjectID] {
        var address = address(selector, scope)
        var size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(object, &address, 0, nil, &size) == noErr, size > 0 else { return [] }
        var ids = [AudioObjectID](repeating: 0, count: Int(size) / MemoryLayout<AudioObjectID>.size)
        guard AudioObjectGetPropertyData(object, &address, 0, nil, &size, &ids) == noErr else { return [] }
        return Array(ids.prefix(Int(size) / MemoryLayout<AudioObjectID>.size))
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
        address = AudioHAL.address(selector, scope)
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
