import AVFoundation
import SwiftUI

/// 設定 → 錄音（R44.5、R181）：錄音來源；提醒、自動停止、錄音島、快捷鍵
struct RecordingSettings: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.recordSourceKey) private var source = "mic"
    @AppStorage(AppSettings.inputDeviceKey) private var device = ""
    @AppStorage(AppSettings.micPausedAtStartKey) private var micPausedAtStart = false
    @AppStorage(AppSettings.meetingDetectionKey) private var meetingDetection = true
    @AppStorage(AppSettings.meetingAutoRecordKey) private var meetingAutoRecord = false
    @AppStorage(AppSettings.autoStopOnMeetingEndKey) private var autoStopOnMeetingEnd = true
    @AppStorage(AppSettings.idleStopKey) private var idleStop = true
    @AppStorage(AppSettings.recordingIslandKey) private var recordingIsland = true
    @AppStorage(AppSettings.liveActivityKey) private var liveActivity = true
    @AppStorage(AppSettings.hideFromScreenSharingKey) private var hideFromScreenSharing = false
    @AppStorage(AppSettings.globalHotKeyKey) private var hotKey = true
    @AppStorage(AppSettings.bookmarkHotKeyKey) private var bookmarkHotKey = true
    @AppStorage(AppSettings.screenshotHotKeyKey) private var screenshotHotKey = true
    @AppStorage(AppSettings.micHotKeyKey) private var micHotKey = true
    @AppStorage(AppSettings.subtitleHotKeyKey) private var subtitleHotKey = true
    @State private var mutedApps: [String] = []
    /// 被別的 app 佔用、註冊不了的快捷鍵
    @State private var conflicts: [GlobalHotKey.Key] = []

    var body: some View {
        Form {
            Section { sourceRows }
            Section("提醒與快捷鍵") { reminderRows }
        }
        .formStyle(.grouped)
        .onAppear {
            conflicts = GlobalHotKey.shared.conflicts(recording: model.recorder.isRecording)
            mutedApps = MeetingDetector.muted
        }
    }

    @ViewBuilder
    private var sourceRows: some View {
        Picker(selection: $source) {
            Text("只錄麥克風").tag("mic")
            // 英文不寫 (online meetings)：下面的小字講了，寫進來會被截掉
            Text(verbatim: MeetingLanguage.ui(zh: "麥克風＋電腦聲音（線上會議）", en: "Microphone + computer audio")).tag("both")
            Text("只錄電腦聲音").tag("system")
        } label: {
            Text("錄音來源")
            Text("線上會議選「麥克風＋電腦聲音」，你和對方的聲音會分開錄。")
        }
        Picker(selection: $device) {
            MicrophoneOptions(saved: device)
        } label: {
            Text("麥克風")
            // 藍牙耳機會把系統預設換掉（R58.6）
            Text("藍牙耳機連著時，系統預設可能變成耳機的麥克風，現場會議請選這台 Mac 的麥克風。")
        }
        .disabled(source == "system")
        // 一開始先暫停麥克風（R116.8、design §90.3）：平常錄的是「麥克風＋電腦聲音」、或已經打開才有。
        // 已經打開但預設來源不是那種的（錄音按鈕旁可以換這一場的來源），標題寫出什麼時候用
        if source == "both" || micPausedAtStart {
            Toggle(isOn: $micPausedAtStart) {
                Text(source == "both" ? "一開始先暫停麥克風" : "錄「麥克風＋電腦聲音」時，一開始先暫停麥克風")
                Text("要說話時按麥克風圖示或 \(GlobalHotKey.Key.mic.display)。")
            }
        }
    }

    @ViewBuilder
    private var reminderRows: some View {
        // 偵測線上會議（design §21.7、§153.1、R184.1）
        Picker(selection: Binding(get: { meetingMode }, set: setMeetingMode)) {
            Text("提醒我").tag(MeetingDetector.Mode.remind)
            Text("自動開始錄音").tag(MeetingDetector.Mode.auto)
            Text("不用管").tag(MeetingDetector.Mode.off)
        } label: {
            Text("偵測到線上會議時")
            Text(verbatim: meetingCaption)
        }
        // 「不用管」時沒有提醒可以恢復
        ForEach(meetingMode == .off ? [] : mutedApps, id: \.self) { bundle in
            SettingsNote(String(localized: "不提醒：\(MeetingDetector.displayName(bundle))")) {
                Button("恢復提醒") {
                    MeetingDetector.unmute(bundle)
                    mutedApps = MeetingDetector.muted
                }
            }
        }
        // 會議結束（design §69、R95）、很久沒人說話（design §35、R48.5）。偵測會議的提醒關著時不知道會議什麼時候結束，
        // 只看有沒有人說話；兩個鍵還是一起寫（R181.5）
        MergedToggle(title: "自動停止錄音",
                     caption: meetingDetection ? "會議結束倒數 60 秒後停止，或 30 分鐘沒人說話時停止。停止前都會先提醒。" : "30 分鐘沒人說話時停止，停止前會先提醒。",
                     parts: meetingDetection ? [
                         .init(name: String(localized: "會議結束時"), isOn: autoStopOnMeetingEnd) { autoStopOnMeetingEnd = $0 },
                         .init(name: String(localized: "很久沒人說話時"), isOn: idleStop) { idleStop = $0 },
                     ] : [
                         .init(name: "", isOn: idleStop) { idleStop = $0; autoStopOnMeetingEnd = $0 },
                     ])
        // 錄音島（design §57、R81.8）
        Toggle(isOn: $recordingIsland) {
            Text("在螢幕上方顯示錄音島")
            Text("顯示錄音的時間和提醒，全螢幕開會時也看得到。")
        }
        // 系統的即時動態（design §57.5）：系統有就用，沒有開關；以前關掉的照舊關著，在這裡打開（R181.3）
        if LiveActivitySupport.isAvailable && !liveActivity && !hideFromScreenSharing {
            SettingsNote(String(localized: "以前關掉的：\(String(localized: "系統的即時動態"))")) {
                Button(MeetingLanguage.ui(zh: "打開", en: "Turn On")) { liveActivity = true }
            }
        }
        MergedToggle(title: "全域快捷鍵",
                     caption: """
                     在其他 app 裡也能用：\(GlobalHotKey.Key.record.display) 開始或停止、\(GlobalHotKey.Key.bookmark.display) 標記重點、\
                     \(GlobalHotKey.Key.screenshot.display) 截圖、\(GlobalHotKey.Key.mic.display) 暫停麥克風、\(GlobalHotKey.Key.subtitle.display) 字幕。
                     """,
                     parts: [
                         hotKeyPart(.record, hotKey) { hotKey = $0 },
                         hotKeyPart(.bookmark, bookmarkHotKey) { bookmarkHotKey = $0 },
                         hotKeyPart(.screenshot, screenshotHotKey) { screenshotHotKey = $0 },
                         hotKeyPart(.mic, micHotKey) { micHotKey = $0 },
                         hotKeyPart(.subtitle, subtitleHotKey) { subtitleHotKey = $0 },
                     ])
            .onChange(of: [hotKey, bookmarkHotKey, screenshotHotKey, micHotKey, subtitleHotKey]) { _, _ in
                GlobalHotKey.shared.apply(recording: model.recorder.isRecording)
                conflicts = GlobalHotKey.shared.conflicts(recording: model.recorder.isRecording)
            }
        if !conflicts.isEmpty {
            Text("被別的 app 佔用，按了沒有反應：\(MeetingLanguage.uiList(conflicts.map(\.display)))")
                .font(.callout).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
        }
    }

    private var meetingMode: MeetingDetector.Mode { MeetingDetector.mode(detects: meetingDetection, autoRecords: meetingAutoRecord) }

    private func setMeetingMode(_ mode: MeetingDetector.Mode) {
        meetingDetection = mode != .off
        meetingAutoRecord = mode == .auto
        // 還沒問過麥克風權限的先問，不要等到開會了才跳（「錄製系統音訊」沒有先問的方法，第一次錄時 macOS 會問）
        if mode == .auto, AVCaptureDevice.authorizationStatus(for: .audio) == .notDetermined { AVCaptureDevice.requestAccess(for: .audio) { _ in } }
    }

    private var meetingCaption: String {
        // 設定是只錄麥克風的人要知道這裡開始的不一樣（R184.6）
        let both = source == "mic" ? MeetingLanguage.ui(zh: "會連電腦聲音一起錄，才有對方的聲音。", en: " Computer audio is included, so you can hear the others.") : ""
        switch meetingMode {
        case .remind:
            return String(localized: "Zoom、Teams、Webex、Google Meet 這些開始用麥克風時，問你要不要錄。") + both
        case .auto:
            return String(localized: "Zoom、Teams、Webex 這些開始用麥克風時，倒數 5 秒就開始錄。") + both
                + MeetingLanguage.ui(zh: "瀏覽器裡的 Google Meet 還是會先問你。記得先讓與會者知道。",
                                     en: " Google Meet in a browser still asks first. Remember to tell everyone you're recording.")
        case .off:
            return String(localized: "開會時不提醒，也不會自動開始錄。")
        }
    }

    private func hotKeyPart(_ key: GlobalHotKey.Key, _ isOn: Bool, set: @escaping (Bool) -> Void) -> MergedToggle.Part {
        .init(name: "\(key.name) \(key.display)", isOn: isOn, set: set)   // l10n-skip
    }
}
