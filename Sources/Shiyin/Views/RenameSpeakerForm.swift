import SwiftUI

// 說話者改名的小視窗、「用這段聲音認得他」（從 TranscriptTab.swift 分出來，2026-12-01）

struct RenameSpeakerForm: View {
    @Binding var name: String
    /// 名字是聲紋自動帶入的：多一個「不是他」（design §21.4）
    var automatic = false
    /// 「用這段聲音認得他」（R130.1）；nil：這位說話者的聲音不能拿來認人（太短、沒有聲紋），不顯示
    var learnVoice: Binding<Bool>? = nil
    var onReject: (() -> Void)? = nil
    /// 「合併到…」（design §24.2）：其他說話者
    var mergeTargets: [(idx: Int, name: String)] = []
    var onMerge: ((Int) -> Void)? = nil
    /// 可以復原的說話者調整（R44.4）：有才顯示「復原」
    var undoLabel: String? = nil
    var onUndo: (() -> Void)? = nil
    let onSave: () -> Void

    var body: some View {
        // 同彈窗的元件（R106、design §80），小視窗裡小一號
        VStack(alignment: .leading, spacing: 12) {
            Text("說話者名字").font(.title3).fontWeight(.bold)
            SheetTextField(placeholder: String(localized: "例如：小明"), text: $name, focusOnAppear: true, onSubmit: onSave)
            if automatic {
                Text("這個名字是拾音認出聲音後自動帶入的。不對的話直接改名，或按「不是他」。")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if let learnVoice, LearnVoiceToggle.shows(for: name) {
                Text("整場逐字稿和之後的會議紀錄都會用這個名字。")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                LearnVoiceToggle(isOn: learnVoice)
            } else {
                Text("整場逐字稿和之後的會議紀錄都會用這個名字；拾音也會記住這個人的聲音，之後的會議自動帶入。")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 8) {
                if automatic, let onReject {
                    Button("不是他", action: onReject).buttonStyle(SheetPillButtonStyle(.secondary))
                }
                if !mergeTargets.isEmpty, let onMerge {
                    // 自己畫的選單（R105.5），按鈕照彈窗的次要按鈕
                    MenuPillButton(title: String(localized: "合併到…"), help: String(localized: "同一個人被分成兩位時，把這位說的話全部算到另一位")) { [mergeTargets] in
                        mergeTargets.map { target in .action(target.name, icon: "person") { onMerge(target.idx) } }
                    }
                }
                Spacer()
                Button("儲存", action: onSave)
                    .buttonStyle(SheetPillButtonStyle(.primary))
                    .keyboardShortcut(.defaultAction)
            }
            if let undoLabel, let onUndo {
                Button("復原：\(undoLabel)", systemImage: "arrow.uturn.backward", action: onUndo)
                    .buttonStyle(.borderless)
                    .font(.caption)
                    .help("復原最近一次合併或改句子的說話者")
            }
        }
        .padding(18)
        .frame(width: 320)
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
