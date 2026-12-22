import SwiftUI
import UniformTypeIdentifiers

// MARK: 進階：環境檢查

struct AdvancedSettings: View {
    /// 一般一頁（顯示、引導、搜尋索引、匿名統計）、檢查與更新一頁（更新、環境檢查），同一份狀態（R108）
    enum Part { case general, status }
    let part: Part
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.textSizeKey) private var textSize = 0
    @AppStorage(AppSettings.hideFromScreenSharingKey) private var hideFromScreenSharing = false
    @AppStorage(AppSettings.showDockIconKey) private var showDockIcon = true
    @AppStorage("hasCompletedOnboarding") private var hasCompletedOnboarding = false
    @AppStorage(Updater.urlKey) private var updateURL = ""
    @State private var showingUsageStats = false
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        Form {
            switch part {
            case .general:
                // 會議內容的文字大小（design §38.5、R59）
                Section("顯示") {
                    Picker("會議內容的文字大小", selection: $textSize) {
                        ForEach(TextSize.levels, id: \.self) { Text(TextSize.label($0)).tag($0) }
                    }
                    Text("紀錄、逐字稿、提問、即時逐字稿和我的筆記的文字。也可以用 ⌘＋、⌘－ 調整，⌘0 回到標準大小。")
                        .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    // 分享畫面時藏起拾音的視窗（design §53、R77）
                    Toggle("分享畫面時藏起拾音的視窗", isOn: $hideFromScreenSharing)
                    Text("打開後，用 Zoom、Teams、Google Meet 分享整個螢幕時，別人看不到拾音（例如其他會議的紀錄）。截圖、螢幕錄影也拍不到拾音。")
                        .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    // 只在選單列（design §113、R141）
                    Toggle("在 Dock 顯示拾音", isOn: $showDockIcon)
                    Text("關掉後，沒有開著拾音的視窗時 Dock 上不會有拾音，從選單列的圖示打開；打開主視窗或設定時才暫時出現在 Dock。")
                        .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
                Section {
                    Button("重新顯示首次使用引導") {
                        hasCompletedOnboarding = false
                        openWindow(id: "onboarding")
                    }
                    Button("重建搜尋索引") { model.rebuildSearchIndex() }
                        .disabled(model.rebuildingSearch)
                }
                MediaImportConsentSection()
                // 匿名使用統計（design §30.5、R40.4）：有統計網址的版本才有。放在最下面、只留一行，開關收在「詳細…」裡
                if UsageStats.isOffered {
                    Section {
                        LabeledContent("匿名使用統計") {
                            Button("詳細…") { showingUsageStats = true }
                        }
                    }
                }
            case .status:
                // app 內更新（R10.6）
                Section("更新") {
                    LabeledContent("目前版本", value: Updater.currentVersion)
                    TextField("更新網址", text: $updateURL,
                              prompt: Text(Bundle.main.object(forInfoDictionaryKey: "ShiyinUpdateURL") as? String ?? "https://…/shiyin-update.json"))
                    Text("發布拾音的人會給你這個網址（shiyin-update.json）。留空就用安裝版本內建的網址；都沒有的話不會檢查更新。")
                        .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    HStack {
                        Button("檢查更新") { Task { await model.updater.check(userInitiated: true) } }
                            .disabled(model.updater.state == .checking || model.updater.state == .downloading || model.updater.state == .installing)
                        if case .available(let manifest) = model.updater.state {
                            Button("下載並更新到 \(manifest.version)") { Task { await model.updater.install(manifest, model: model) } }
                                .primaryActionStyle()
                        }
                        // 背景下載好了（R169.7、design §142.3）
                        if case .ready = model.updater.state {
                            Button("重新開啟並更新") { model.updater.restartNow() }
                                .primaryActionStyle()
                        }
                        Text(model.updater.progress?.text ?? model.updater.state.label)
                            .font(.callout)
                            .foregroundStyle(isFailure ? .red : .secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    // 下載的進度（design §12，4.7.1）
                    if let progress = model.updater.progress {
                        if let fraction = progress.fraction { ProgressView(value: fraction).tint(.signal) } else { ProgressView().progressViewStyle(.linear) }
                    }
                }
                Section("環境檢查") {
                    ForEach(model.environment.items) { item in
                        HStack(alignment: .firstTextBaseline) {
                            Image(systemName: item.ok ? "checkmark.circle.fill" : "minus.circle")
                                .foregroundStyle(item.ok ? Color.celadon : .secondary)
                            VStack(alignment: .leading) {
                                Text(item.name)
                                Text(item.ok ? item.detail : item.fix).font(.caption).foregroundStyle(.secondary)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                        }
                    }
                    Button("重新檢查") { model.refreshEnvironment() }
                }
            }
        }
        .formStyle(.grouped)
        .onAppear { model.refreshEnvironment() }
        .sheet(isPresented: $showingUsageStats) {
            UsageStatsSheet { showingUsageStats = false }
        }
    }

    private var isFailure: Bool {
        if case .failed = model.updater.state { return true }
        return false
    }
}

/// 「匿名使用統計」的「詳細…」（design §30.5、R40.4）：開關、說明、重設匿名 ID。不顯示送出的 JSON（使用者決定）
private struct UsageStatsSheet: View {
    let done: () -> Void
    @AppStorage(UsageStats.enabledKey) private var usageStats = true
    @State private var didReset = false

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("匿名使用統計").font(.headline)
            Toggle("分享匿名使用統計", isOn: $usageStats)
                .onChange(of: usageStats) { _, on in
                    // 關掉時清掉還沒送的資料（R40.4），打開時建立今天的匯總
                    if on { UsageStats.shared.touch() } else { UsageStats.shared.clearPending() }
                }
            Text("每天送一份匿名的使用統計給拾音的開發者：版本、系統、錄音和轉錄了幾分鐘、用了哪些功能和設定、失敗幾次和哪一種失敗。不會送會議標題、逐字稿、會議紀錄、人名、聲紋或任何檔案。")
                .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            HStack {
                Button("重設匿名 ID") {
                    UsageStats.shared.resetInstallId()
                    didReset = true
                }
                if didReset { Text("已重設匿名 ID").font(.callout).foregroundStyle(.secondary) }
                Spacer()
                Button("完成", action: done).keyboardShortcut(.defaultAction)
            }
        }
        .padding(20)
        .frame(width: 460)
    }
}

/// 從網址匯入的使用說明（R156.3、design §131.2）：同意的時間、撤回
private struct MediaImportConsentSection: View {
    @Environment(AppModel.self) private var model
    @State private var consented = AppSettings.mediaImportConsented

    var body: some View {
        Section("從網址匯入") {
            if consented, let date = AppSettings.mediaImportConsentDate {
                LabeledContent("已同意使用說明（\(DateText.string(date))）") {
                    Button("撤回同意") {
                        model.withdrawMediaImportConsent()
                        consented = false
                    }
                    .help("排著的、下載中的也會取消")
                }
            } else {
                Text("第一次從網址匯入影片、音檔時會先說明，同意後才能用。")
                    .foregroundStyle(.secondary)
            }
        }
        .onAppear { consented = AppSettings.mediaImportConsented }
    }
}
