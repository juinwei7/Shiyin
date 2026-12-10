import SwiftUI

// 重新命名說話者的彈窗、「用這段聲音認得他」（從 TranscriptTab.swift 分出來，2026-12-01；R160.2 改成彈窗，2026-12-10）

/// 重新命名說話者（R160.2、design §135.2）：頁首的名字、「+N」、逐字稿點名字、右鍵都打開這一個，樣子同其他彈窗
struct RenameSpeakerSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let idx: Int
    @State private var name = ""
    @State private var learn = true

    var body: some View {
        if let detail = model.detail {
            let current = detail.speakerName(idx) ?? ""
            let automatic = detail.speakerSources[idx] == "voiceprint"
            let voice = detail.speakerVoice[idx]
            let learnable = voice?.learnable == true && LearnVoiceToggle.shows(for: name)
            let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
            // 名字沒改、只改了「用這段聲音認得他」也要存（R130.2）
            let canSave = !trimmed.isEmpty && (trimmed != current || (learnable && learn != voice?.learn))
            let others = detail.speakers.keys.sorted().filter { $0 != idx }
            VStack(alignment: .leading, spacing: 18) {
                SheetHeader(title: String(localized: "重新命名說話者"), subtitle: hint(automatic: automatic, learnable: learnable, empty: trimmed.isEmpty))
                VStack(alignment: .leading, spacing: 10) {
                    SheetTextField(placeholder: String(localized: "例如：小明"), text: $name, focusOnAppear: true) { if canSave { save(trimmed, learnable) } }
                    if learnable { LearnVoiceToggle(isOn: $learn) }
                    if let undo = detail.speakerUndoLabel {
                        Button("復原：\(undo)", systemImage: "arrow.uturn.backward") {
                            dismiss()
                            model.undoSpeakerEdit()
                        }
                        .buttonStyle(.borderless)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .help("復原最近一次合併或改句子的說話者")
                    }
                }
                HStack(spacing: 10) {
                    if automatic {
                        Button("不是他") {
                            dismiss()
                            model.rejectVoiceprintMatch(idx)
                        }
                        .buttonStyle(SheetPillButtonStyle(.secondary))
                        .help("拾音認錯人了：拿掉自動帶入的名字，這段聲音也不會再拿來認他")
                    }
                    if !others.isEmpty {
                        // 打開子選單，不加「…」（R160.8）；自己畫的選單（R105.5）
                        MenuPillButton(title: String(localized: "合併到"), help: String(localized: "同一個人被分成兩位時，把這位說的話全部算到另一位")) {
                            others.map { other in .action(detail.speakerName(other) ?? "", icon: "person") {
                                dismiss()
                                model.mergeSpeaker(idx, into: other)
                            } }
                        }
                    }
                    Spacer()
                    Button("取消") { dismiss() }
                        .buttonStyle(SheetPillButtonStyle(.secondary))
                        .keyboardShortcut(.cancelAction)
                    Button("儲存") { save(trimmed, learnable) }
                        .buttonStyle(SheetPillButtonStyle(.primary))
                        .keyboardShortcut(.defaultAction)
                        .disabled(!canSave)
                }
            }
            .sheetChrome(width: 480)
            .onAppear {
                name = current
                learn = voice?.learn ?? true
            }
        }
    }

    private func hint(automatic: Bool, learnable: Bool, empty: Bool) -> String {
        if empty { return String(localized: "名字不能是空的。") }
        let usage = learnable ? String(localized: "整場逐字稿和之後的會議紀錄都會用這個名字。")
            : String(localized: "整場逐字稿和之後的會議紀錄都會用這個名字；拾音也會記住這個人的聲音，之後的會議自動帶入。")
        return automatic ? String(localized: "這個名字是拾音認出聲音後自動帶入的，不對的話直接改，或按「不是他」。") + usage : usage
    }

    private func save(_ trimmed: String, _ learnable: Bool) {
        dismiss()
        model.renameSpeaker(idx, to: trimmed, learnVoice: learnable ? learn : nil)
    }
}

/// 主視窗打開重新命名說話者的彈窗（R160.2）：拆成自己的修飾器，主視窗那一串太長時 CI 的編譯器型別檢查會逾時
struct SpeakerRenameSheets: ViewModifier {
    @Environment(AppModel.self) private var model

    private struct Target: Identifiable { let id: Int }

    func body(content: Content) -> some View {
        content.sheet(item: Binding(get: { model.renamingSpeaker.map(Target.init) }, set: { model.renamingSpeaker = $0?.id })) {
            RenameSpeakerSheet(idx: $0.id)
        }
    }
}

/// 改名時的「用這段聲音認得他」（R130.1、design §104.3）：預設勾；取消就只改名字、不記這段聲音
struct LearnVoiceToggle: View {
    @Binding var isOn: Bool

    /// 聲紋功能打開、名字不是空的或預設的「說話者 N」時才顯示
    static func shows(for name: String) -> Bool {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return AppSettings.voiceprints && !trimmed.isEmpty && !AppDatabase.isDefaultSpeakerName(trimmed)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            Toggle("用這段聲音認得他", isOn: $isOn)
                .toggleStyle(.checkbox)
                .font(.callout)
            Text("之後的會議會自動認出他。這段聲音混了別人或收音很差時取消勾選。")
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.leading, 20)
        }
    }
}
