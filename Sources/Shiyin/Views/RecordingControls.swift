import SwiftUI
import UniformTypeIdentifiers

// 側欄下方的錄音按鈕和麥克風選項（從 MainWindow.swift 分出來，2026-12-01）

/// 工具列的錄音按鈕（R1）：可以選錄音來源
struct RecordingControls: View {
    static func sourceLabel(_ source: String) -> String {
        switch source {
        case "both": return String(localized: "麥克風＋電腦聲音（線上會議）")
        case "system": return String(localized: "只錄電腦聲音")
        default: return String(localized: "只錄麥克風")
        }
    }

    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.recordSourceKey) private var source = "mic"
    @AppStorage(AppSettings.defaultMeetingLanguageKey) private var language: MeetingLanguage = .systemDefault
    @AppStorage(AppSettings.liveTranslationKey) private var translating = false
    @AppStorage(AppSettings.inputDeviceKey) private var device = ""

    var body: some View {
        if model.recorder.isRecording {
            // 側邊欄上方的空間很窄，只放「● 經過時間」和停止，避免整組被收進工具列的「>>」
            HStack(spacing: 4) {
                Button {
                    if let id = model.recorder.meetingId { model.reveal(id) }
                } label: {
                    HStack(spacing: 6) {
                        Circle().fill(model.recorder.isPaused ? Color.secondary : .red).frame(width: 8, height: 8)
                        RecorderClock(recorder: model.recorder)
                    }
                }
                .help(model.recorder.isPaused ? "已暫停，點一下打開錄音中的會議" : "錄音中，點一下打開這場會議")
                .accessibilityLabel(model.recorder.isPaused ? "已暫停" : "錄音中")
                Button { model.recorder.stop() } label: { Label("停止", systemImage: "stop.fill") }
                    .help("停止錄音並開始轉錄（⌘R）")
            }
        } else {
            // 這兩個選項是之後錄音的設定，選完畫面不會變，跳一個提示讓人知道選到了。
            // 按鈕和箭頭分成兩個控制項（A11Y1）：分割選單（Menu 的 primaryAction）箭頭那一半在輔助使用裡沒有名字，VoiceOver 讀不出來
            ControlGroup {
                Button { model.startRecording() } label: {
                    Label(MeetingLanguage.ui(zh: "錄音", en: "Record"), systemImage: "record.circle")
                }
                .help("開始錄音（⌘R），用\(language.uiName)辨識；點右邊的箭頭可以改錄音來源和語言")
                Menu {
                    Picker("錄音來源", selection: Binding(get: { source }, set: { value in
                        source = value
                        model.noticeMessage = String(localized: "之後的錄音：\(Self.sourceLabel(value))")
                    })) {
                        ForEach(["mic", "both", "system"], id: \.self) { Text(Self.sourceLabel($0)).tag($0) }
                    }
                    .pickerStyle(.inline)
                    // 麥克風（R58.1、design §38.2）：跟設定頁同一個設定
                    if source != "system" {
                        Picker("麥克風", selection: Binding(get: { device }, set: { model.switchMicrophone($0) })) {
                            MicrophoneOptions(saved: device)
                        }
                        .pickerStyle(.inline)
                    }
                    Picker("會議語言", selection: Binding(get: { language }, set: { value in
                        language = value
                        model.noticeMessage = String(localized: "之後的錄音都用\(value.uiName)")
                    })) {
                        ForEach(MeetingLanguage.allCases) { Text($0.name).tag($0) }
                    }
                    .pickerStyle(.inline)
                    // 即時翻譯（R132.1、design §106.4）：選的會議語言能翻時才有
                    if LiveTranslator.pair(for: language) != nil {
                        Toggle("即時翻譯成\(LiveTranslator.targetName)", isOn: Binding(get: { translating }, set: { model.setTranslation($0) }))
                    }
                } label: {
                    Label("錄音選項", systemImage: "chevron.down")
                }
                .menuIndicator(.hidden)
                .help("錄音來源、麥克風、會議語言")
                .accessibilityLabel(Text("錄音選項"))
            }
            .controlGroupStyle(.navigation)
            // 工具列的選單建立一次就不會更新勾選，選項變了（含接上、拔掉麥克風）就換一個新的選單
            .id("\(source)-\(language.rawValue)-\(device)-\(MicrophoneMonitor.shared.signature)")
        }
    }
}

/// 麥克風的選項（R58、design §38.2）：系統預設（寫出現在是哪一支）、每一支麥克風；存的那支沒接上時也列出來，勾選才看得到。
/// tag 是 UID，系統預設是空字串
struct MicrophoneOptions: View {
    let saved: String

    var body: some View {
        let monitor = MicrophoneMonitor.shared
        if let name = monitor.defaultInput?.name {
            Text("系統預設（\(name)）").tag("")
        } else {
            Text("系統預設").tag("")
        }
        ForEach(monitor.inputs) { Text($0.name).tag($0.uid) }
        if !saved.isEmpty && !monitor.inputs.contains(where: { $0.uid == saved }) {
            Text("之前選的麥克風（沒有接上，會用系統預設）").tag(saved)
        }
    }
}
