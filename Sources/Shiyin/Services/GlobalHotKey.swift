import Carbon.HIToolbox
import Foundation

/// 全域快捷鍵（R11.3、R19.5、design §12、§21.10）：在其他 app 裡也能用。
/// ⌃⌥⌘R 一直註冊著，其他四組（標記重點、截圖 §83.2、暫停麥克風 §90.1、字幕視窗 §106.5）錄音中才註冊，不錄音時不佔用。
/// 設定頁是一個開關，存的鍵各自一個（design §150.3）。用 Carbon 的 RegisterEventHotKey，不需要輔助使用權限。
@MainActor
final class GlobalHotKey {
    static let shared = GlobalHotKey()

    /// 宣告的順序就是設定頁列出來的順序；數字是註冊時的編號
    enum Key: UInt32, CaseIterable {
        case record = 1, bookmark = 2, screenshot = 3, mic = 5, subtitle = 4

        var display: String {
            switch self {
            case .record: "⌃⌥⌘R"
            case .bookmark: "⌃⌥⌘B"
            case .screenshot: "⌃⌥⌘S"
            case .mic: "⌃⌥⌘M"
            case .subtitle: "⌃⌥⌘T"
            }
        }

        /// 設定頁說「以前關掉的」是哪幾組時用
        var name: String {
            switch self {
            case .record: MeetingLanguage.ui(zh: "錄音", en: "Record")
            case .bookmark: String(localized: "標記重點")
            case .screenshot: String(localized: "截圖")
            case .mic: String(localized: "暫停麥克風")
            case .subtitle: MeetingLanguage.ui(zh: "字幕", en: "Subtitles")
            }
        }

        fileprivate var code: Int {
            switch self {
            case .record: kVK_ANSI_R
            case .bookmark: kVK_ANSI_B
            case .screenshot: kVK_ANSI_S
            case .mic: kVK_ANSI_M
            case .subtitle: kVK_ANSI_T
            }
        }

        fileprivate var isOn: Bool {
            switch self {
            case .record: AppSettings.globalHotKey
            case .bookmark: AppSettings.bookmarkHotKey
            case .screenshot: AppSettings.screenshotHotKey
            case .mic: AppSettings.micHotKey
            case .subtitle: AppSettings.subtitleHotKey
            }
        }
    }

    var onPress: ((Key) -> Void)?

    private var hotKeys: [Key: EventHotKeyRef] = [:]
    private var handler: EventHandlerRef?

    func isRegistered(_ key: Key) -> Bool { hotKeys[key] != nil }

    /// 照設定註冊、放掉：打開拾音、錄音開始和停止、設定改了的時候叫
    func apply(recording: Bool) {
        for key in Key.allCases {
            if isNeeded(key, recording: recording) { _ = register(key) } else { unregister(key) }
        }
    }

    /// 打開了卻註冊不了的（被別的 app 佔用），設定頁列出來。現在該註冊著的試成功就留著（那個 app 後來放掉了，
    /// 拿回來才按得動）；沒在錄音時另外四組本來就不註冊，試一下馬上放掉
    func conflicts(recording: Bool) -> [Key] {
        Key.allCases.filter { key in
            guard key.isOn, hotKeys[key] == nil else { return false }
            guard register(key) == noErr else { return true }
            if !isNeeded(key, recording: recording) { unregister(key) }
            return false
        }
    }

    private func isNeeded(_ key: Key, recording: Bool) -> Bool { key.isOn && (key == .record || recording) }

    /// 按下快捷鍵；DEBUG 指令也用這個模擬
    func fire(_ key: Key) { onPress?(key) }

    private func register(_ key: Key) -> OSStatus {
        guard hotKeys[key] == nil else { return noErr }
        if handler == nil {
            var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
            InstallEventHandler(GetApplicationEventTarget(), { _, event, _ in
                var hotKeyID = EventHotKeyID()
                GetEventParameter(event, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID), nil,
                                  MemoryLayout<EventHotKeyID>.size, nil, &hotKeyID)
                let id = hotKeyID.id
                Task { @MainActor in
                    if let key = Key(rawValue: id) { GlobalHotKey.shared.fire(key) }
                }
                return noErr
            }, 1, &spec, nil, &handler)
        }
        let hotKeyID = EventHotKeyID(signature: OSType(0x5348_5949), id: key.rawValue)   // 'SHYI'
        var ref: EventHotKeyRef?
        // 獨佔註冊：別的 app 已經獨佔這組按鍵時會失敗（設定裡會顯示），也避免兩個 app 同時被觸發
        let result = RegisterEventHotKey(UInt32(key.code), UInt32(cmdKey | optionKey | controlKey), hotKeyID,
                                         GetApplicationEventTarget(), OptionBits(kEventHotKeyExclusive), &ref)
        if result == noErr, let ref { hotKeys[key] = ref }
        else { log.error("global hot key \(key.rawValue) registration failed: \(result)") }
        return result
    }

    private func unregister(_ key: Key) {
        if let ref = hotKeys.removeValue(forKey: key) { UnregisterEventHotKey(ref) }
    }
}
