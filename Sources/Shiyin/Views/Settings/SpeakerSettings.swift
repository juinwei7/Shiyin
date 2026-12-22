import SwiftUI
import UniformTypeIdentifiers

// MARK: 說話者、詞彙表（各自一頁，R108）

/// 說話者（design §21.4、R19.3）：記住說話者的聲音，之後的會議自動帶入名字；認識的人可以改名、刪除。
/// 是 Form 的一個 Section 的內容（R44.5）：認識的人一人一列，不用 List
struct SpeakerSettings: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.voiceprintsKey) private var voiceprints = true
    /// 重新命名用同側欄人物的彈窗（R160.8）
    @State private var renameTarget: RenameTarget?

    var body: some View {
        Toggle("記住說話者的聲音，之後的會議自動帶入名字", isOn: $voiceprints)
        Text("替說話者取名時，拾音會記下這個人的聲音特徵。之後的會議認出同一個人，就自動帶入名字並標「自動」，不對可以改。聲音特徵只存在這台 Mac 的資料庫，不會上傳，也不會放進匯出的 .shiyin 封包。")
            .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        MyVoiceRow()
        HStack {
            Text("認識的人").font(.headline)
            Spacer()
            Button("全部刪除…") {
                // 拾音樣式的確認（R160.1）
                AppDialog.present(ConfirmRequest(id: "deleteAllPeople", title: String(localized: "刪除所有認識的人的聲音特徵？"),
                                                 message: String(localized: "已經帶入的名字會留著，之後的會議不會再自動帶入。"),
                                                 confirmTitle: String(localized: "全部刪除")) { model.deleteAllPeople() })
            }
            .disabled(model.people.isEmpty)
            .help(model.people.isEmpty ? String(localized: "還沒有認識的人") : "")
        }
        // 掛在一定會出現的這一列：原本掛在下面的 ForEach 上，名單是空的時候 ForEach 沒有任何一列、onAppear 不會跑，
        // 名單就永遠讀不進來，一直顯示「還沒有認識的人」（GitHub #40）
        .onAppear { model.reloadPeople() }
        // 同一列：掛在下面的 ForEach 上等於每一個人各掛一個彈窗
        .sheet(item: $renameTarget) { RenameSheet(target: $0).onDisappear { model.reloadPeople() } }
        if model.people.isEmpty {
            Text("還沒有認識的人。在逐字稿點「說話者 1」改成名字，拾音就會記住這個人。")
                .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
        ForEach(model.people) { person in
            HStack(spacing: 10) {
                VStack(alignment: .leading, spacing: 2) {
                    // 錄過「我的聲音」的人（design §56.3、R80.4）
                    Text(person.enrolledAt != nil ? String(localized: "\(person.name)（我）") : person.name)
                    Text(detailLine(person)).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                }
                Spacer()
                Button("重新命名…") { renameTarget = .person(person.id) }.buttonStyle(.link)
                Button { confirmRemove(person) } label: { Image(systemName: "trash") }
                    .buttonStyle(.borderless)
                    .help("移除「\(person.name)」（會議裡的名字留著）")
                    .accessibilityLabel(Text("移除「\(person.name)」"))
            }
            .contextMenu {
                Button("重新命名…") { renameTarget = .person(person.id) }
                Divider()
                Button("移除這個人…", role: .destructive) { confirmRemove(person) }
            }
        }
        // 人物頁（R85.5）
        if !model.people.isEmpty {
            Text("也可以在側欄的「人物」管理").font(.caption).foregroundStyle(.secondary)
        }
    }

    /// 移除一個人（R100：會丟聲音特徵，要確認；同人物頁、R160.1 拾音樣式）
    private func confirmRemove(_ person: PersonSummary) {
        AppDialog.present(ConfirmRequest(id: "removePerson:\(person.id)", title: String(localized: "移除「\(person.name)」？"),
                                         message: String(localized: "會從「人物」拿掉，也會刪掉他的聲音特徵。會議裡已經帶入的名字會留著，之後的會議不會再自動認出他。"),
                                         confirmTitle: String(localized: "移除")) { model.deletePerson(person.id) })
    }

    private func detailLine(_ person: PersonSummary) -> String {
        let prints = String(localized: "\(person.voiceprintCount) 份聲音特徵")
        guard let title = person.lastMeetingTitle, let date = person.lastMeetingDate else { return prints }
        return String(localized: "\(prints)・最近：\(date) \(title)")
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
        HStack(alignment: .firstTextBaseline, spacing: 10) {
            VStack(alignment: .leading, spacing: 2) {
                Text("我的聲音")
                Group {
                    if let me, let at = me.enrolledAt {
                        Text("\(me.name)・已錄（\(String(at.prefix(10)))）")
                    } else if !voiceprints {
                        Text("先打開上面的「記住說話者的聲音」")
                    } else if recording {
                        Text("錄音中不能錄（麥克風在用）")
                    } else {
                        Text("錄一段你自己的聲音，第一場會議就認得你。")
                    }
                }
                .font(.caption).foregroundStyle(.secondary)
            }
            Spacer()
            if me != nil {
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
            } else {
                Button("錄一段我的聲音…") { showingSheet = true }.disabled(!voiceprints || recording)
            }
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
