import SwiftUI

/// 設定 → 轉錄的「說話者」那一段（design §21.4、R19.3、§150.4）：記住聲音、我的聲音、認識的人有幾位。
/// 一位一位改名、移除在側欄的「人物」。是 Form 的一個 Section 的內容
struct SpeakerSettings: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.voiceprintsKey) private var voiceprints = true

    var body: some View {
        Toggle(isOn: $voiceprints) {
            Text("記住說話者的聲音，之後的會議自動帶入名字")
            Text("聲音特徵只存在這台 Mac，不會上傳。")
        }
        MyVoiceRow()
        LabeledContent {
            if !model.people.isEmpty {
                Button("全部刪除…") {
                    // 拾音樣式的確認（R160.1）
                    AppDialog.present(ConfirmRequest(id: "deleteAllPeople", title: String(localized: "刪除所有認識的人的聲音特徵？"),
                                                     message: String(localized: "已經帶入的名字會留著，之後的會議不會再自動帶入。"),
                                                     confirmTitle: String(localized: "全部刪除")) { model.deleteAllPeople() })
                }
            }
        } label: {
            Text(model.people.isEmpty ? "認識的人" : "認識的人（\(model.people.count) 位）")
            Text(model.people.isEmpty ? "還沒有認識的人。在逐字稿點「說話者 1」改成名字，拾音就會記住這個人。" : "在側欄的「人物」改名、移除。")
        }
        // 掛在一定會出現的這一列：掛在會是空的清單上時 onAppear 不會跑，就永遠讀不進來（GitHub #40）
        .onAppear { model.reloadPeople() }
    }
}

/// 我的聲音（design §56.3、R80）：錄一段自己的聲音，第一場會議就認得自己
struct MyVoiceRow: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.voiceprintsKey) private var voiceprints = true
    @State private var showingSheet = false

    var body: some View {
        let me = model.people.first { $0.enrolledAt != nil }
        let recording = model.recorder.isRecording
        LabeledContent {
            if me != nil {
                HStack(spacing: 10) {
                    Button("重錄…") { showingSheet = true }.disabled(!voiceprints || recording)
                    // 會丟資料：紅字、先確認（R160.4）
                    Button("刪除…") {
                        AppDialog.present(ConfirmRequest(id: "deleteEnrollment", title: String(localized: "刪除我的聲音？"),
                                                         message: String(localized: "只刪這份聲音特徵，會議裡的名字照舊；之後要重錄，拾音才能在第一場會議就認得你。"),
                                                         confirmTitle: String(localized: "刪除")) { model.deleteEnrollment() })
                    }
                    .buttonStyle(.link)
                    .foregroundStyle(.red)
                    .help("只刪這份聲音特徵，會議裡的名字照舊")
                }
            } else {
                Button("錄一段我的聲音…") { showingSheet = true }.disabled(!voiceprints || recording)
            }
        } label: {
            Text("我的聲音")
            caption(me, recording: recording)
        }
        .sheet(isPresented: $showingSheet) { VoiceEnrollmentSheet() }
        // 人物頁的「錄一段我的聲音…」（R160.10）
        .onChange(of: model.requestEnrollVoice, initial: true) { _, requested in
            guard requested else { return }
            model.requestEnrollVoice = false
            if voiceprints && !model.recorder.isRecording { showingSheet = true }
        }
        #if DEBUG
        .onChange(of: model.debugSettingsAction) { _, action in
            if action?.first == "enrollsheet" { model.debugSettingsAction = nil; showingSheet = true }
        }
        #endif
    }

    private func caption(_ me: PersonSummary?, recording: Bool) -> Text {
        if let me, let at = me.enrolledAt { return Text("\(me.name)・已錄（\(String(at.prefix(10)))）") }
        if !voiceprints { return Text("先打開上面的「記住說話者的聲音」") }
        if recording { return Text("錄音中不能錄（麥克風在用）") }
        return Text("錄一段自己的聲音，第一場會議就認得你。")
    }
}

/// 錄「我的聲音」的視窗（design §56.3）：名字、要唸的文字、音量、秒數
struct VoiceEnrollmentSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var enrollment = VoiceEnrollment()
    @State private var name = ""

    var body: some View {
        // 同其他彈窗的樣子（R106、design §80）
        VStack(alignment: .leading, spacing: 16) {
            SheetHeader(title: String(localized: "錄一段我的聲音"),
                        subtitle: String(localized: "按「開始」，用平常開會說話的音量唸下面這段（約 20～30 秒），唸完按「完成」。拾音只用這段聲音算出你的聲音特徵，算完就刪掉錄音。"))
            VStack(alignment: .leading, spacing: 6) {
                SheetFieldLabel(String(localized: "名字"))
                SheetTextField(placeholder: String(localized: "名字"), text: $name)
            }
            Text(VoiceEnrollment.passage)
                .font(.title3)
                .lineSpacing(6)
                .padding(14)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(Color.primary.opacity(0.05), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 10) {
                LevelMeter { [enrollment] in enrollment.level }
                Text(status).font(.callout).monospacedDigit().foregroundStyle(.secondary)
            }
            if enrollment.micSilent {
                Text("麥克風沒有收到聲音：可能被靜音、被其他 app 佔用，或選錯了麥克風。")
                    .font(.callout).foregroundStyle(Color.signal).fixedSize(horizontal: false, vertical: true)
            }
            if case .failed(let message) = enrollment.phase {
                Text(message).font(.callout).foregroundStyle(Color.signal).fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 10) {
                Spacer()
                Button("取消") { enrollment.cancel(); dismiss() }
                    .buttonStyle(SheetPillButtonStyle(.secondary))
                    .keyboardShortcut(.cancelAction)
                switch enrollment.phase {
                case .recording:
                    finishButton
                case .recorded:
                    // 錄滿 40 秒自動停了：照樣按「完成」存，或重錄（原本「完成」不見了，唸完整段反而存不了）
                    Button("重新開始") { enrollment.start() }.buttonStyle(SheetPillButtonStyle(.secondary))
                    finishButton
                case .computing:
                    ProgressView().controlSize(.small).frame(minWidth: 68, minHeight: 34)
                case .idle, .failed:
                    Button(enrollment.seconds > 0 ? "重新開始" : "開始") { enrollment.start() }
                        .buttonStyle(SheetPillButtonStyle(.primary))
                        .keyboardShortcut(.defaultAction)
                }
            }
        }
        .sheetChrome(width: 520)
        .onAppear { name = model.enrollmentDefaultName }
        .onDisappear { enrollment.cancel() }
    }

    private var finishButton: some View {
        Button("完成") { save() }
            .buttonStyle(SheetPillButtonStyle(.primary))
            .keyboardShortcut(.defaultAction)
            .disabled(!enrollment.canFinish || name.trimmingCharacters(in: .whitespaces).isEmpty)
            .help(name.trimmingCharacters(in: .whitespaces).isEmpty ? String(localized: "先填名字")
                  : enrollment.canFinish ? "" : String(localized: "再多唸一點：有聲音的部分要 10 秒以上。"))
    }

    private var status: String {
        switch enrollment.phase {
        case .recording, .recorded:
            return String(localized: "已錄 \(Int(enrollment.seconds)) 秒・有聲音的部分 \(Int(enrollment.voicedSeconds)) 秒（要 10 秒以上）")
        case .computing:
            return String(localized: "正在算聲音特徵…第一次要先下載說話者辨識的模型")
        default:
            return ""
        }
    }

    private func save() {
        Task {
            if await enrollment.finish(name: name, model: model) { dismiss() }
        }
    }
}
