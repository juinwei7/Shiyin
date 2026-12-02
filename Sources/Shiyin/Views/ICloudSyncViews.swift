import SwiftUI
#if os(macOS)
import AppKit
#endif

/// 設定 → 帳號的「iCloud 雲碟同步」（R147、design §124.4）：選資料夾、打開同步、狀態、不用這個資料夾
struct ICloudSyncSettings: View {
    @Environment(AppModel.self) private var model
    @State private var enabling = false
    @State private var confirm: ConfirmRequest?

    private var folder: FolderSync { .shared }
    private var cloud: CloudRecords { .shared }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            if let root = folder.root, folder.account != nil {
                Toggle("同步這台的會議", isOn: Binding(get: { cloud.enabled }, set: { on in
                    if on { enabling = true } else { cloud.disable() }
                }))
                LabeledContent("資料夾") {
                    HStack(spacing: 8) {
                        Text(Self.display(root)).lineLimit(1).truncationMode(.middle)
                        #if os(macOS)
                        Button("在 Finder 顯示") { NSWorkspace.shared.activateFileViewerSelecting([root]) }
                            .buttonStyle(.link)
                        #endif
                    }
                }
                if cloud.enabled {
                    LabeledContent("狀態") { Text(CloudRecordsText.status(cloud)).multilineTextAlignment(.trailing) }
                }
                HStack {
                    Spacer()
                    Button("不用這個資料夾…") {
                        confirm = ConfirmRequest(id: "folderSyncStop", title: String(localized: "不用這個資料夾同步？"),
                                                 message: String(localized: "這台的會議和資料夾裡的都留著，只是不再同步。之後可以再選同一個資料夾接著同步。"),
                                                 confirmTitle: String(localized: "不用這個資料夾"), destructive: false) {
                            cloud.disable()
                            folder.clear()
                            cloud.refreshCounts()
                        }
                    }
                }
            } else {
                if let problem = folder.problem {
                    Text(problem).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                }
                #if os(macOS)
                HStack(spacing: 10) {
                    Button("使用 iCloud 雲碟的「拾音」資料夾") { useSuggested() }
                        .disabled(FolderSync.suggestedICloudFolder == nil)
                    Button("選擇別的資料夾…") { pick() }
                }
                if FolderSync.suggestedICloudFolder == nil {
                    Text("這台 Mac 沒有打開 iCloud 雲碟：到「系統設定 → Apple 帳號 → iCloud」打開 iCloud 雲碟。")
                        .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
                #endif
            }
            Text(Self.explanation)
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
        .sheet(isPresented: $enabling) { CloudEnableSheet() }
        .sheet(item: $confirm) { ConfirmSheet(request: $0) }
    }

    nonisolated static var explanation: String {
        String(localized: "會議（含錄音）存在你自己的 iCloud 雲碟，拾音的伺服器看不到。其他 Mac、iPhone 選同一個資料夾就會同步，兩台都能改。資料夾裡的檔案不要手動改。打開時「雲端紀錄」會停下來，兩個只能用一個。")
    }

    /// 「iCloud 雲碟／拾音」；不在 iCloud 雲碟的寫路徑
    static func display(_ url: URL) -> String {
        guard FolderSync.isInICloudDrive(url), let range = url.path.range(of: "com~apple~CloudDocs") else { return url.path }
        let inside = url.path[range.upperBound...].trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        return ([String(localized: "iCloud 雲碟")] + inside.split(separator: "/").map(String.init)).joined(separator: "／")  // l10n-skip
    }

    #if os(macOS)
    private func useSuggested() {
        guard let url = FolderSync.suggestedICloudFolder else { return }
        choose(url)
    }

    private func pick() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.prompt = String(localized: "用這個資料夾同步")
        panel.message = String(localized: "選 iCloud 雲碟裡的資料夾；其他 Mac、iPhone 要選同一個")
        panel.directoryURL = FolderSync.suggestedICloudFolder?.deletingLastPathComponent()
        guard panel.runModal() == .OK, let url = panel.url else { return }
        choose(url)
    }
    #endif

    /// 選好資料夾：記下來、接著問要不要把這台現有的也放進去
    func choose(_ url: URL) {
        do {
            try folder.choose(url)
            cloud.refreshCounts()
            enabling = true
        } catch {
            model.errorMessage = String(localized: "沒辦法用這個資料夾同步：\(error.localizedDescription)")
        }
    }
}
