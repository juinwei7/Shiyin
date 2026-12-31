import SwiftUI

/// 設定 → 一般（R108、R181.7）：顯示、更新、環境檢查、疑難排解、匿名使用統計
struct GeneralSettings: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    @AppStorage(AppSettings.textSizeKey) private var textSize = 0
    @AppStorage(AppSettings.hideFromScreenSharingKey) private var hideFromScreenSharing = false
    @AppStorage(AppSettings.showDockIconKey) private var showDockIcon = true
    @AppStorage("hasCompletedOnboarding") private var hasCompletedOnboarding = false
    @State private var showingUsageStats = false

    var body: some View {
        Form {
            Section("顯示") { displayRows }
            Section("更新") { UpdateRows() }
            Section("環境檢查") { EnvironmentRows() }
            Section("疑難排解") {
                Button("重新顯示首次使用引導") {
                    hasCompletedOnboarding = false
                    openWindow(id: "onboarding")
                }
                Button("重建搜尋索引") { model.rebuildSearchIndex() }
                    .disabled(model.rebuildingSearch)
            }
            // 匿名使用統計（design §30.5、R40.4）：有統計網址的版本才有。放在最下面、只留一行，開關收在「詳細…」裡
            if UsageStats.isOffered {
                Section {
                    LabeledContent("匿名使用統計") {
                        Button("詳細…") { showingUsageStats = true }
                    }
                }
            }
        }
        .formStyle(.grouped)
        .onAppear { model.refreshEnvironment() }
        .sheet(isPresented: $showingUsageStats) {
            UsageStatsSheet { showingUsageStats = false }
        }
    }

    @ViewBuilder
    private var displayRows: some View {
        // 會議內容的文字大小（design §38.5、R59）
        Picker(selection: $textSize) {
            ForEach(TextSize.levels, id: \.self) { Text(TextSize.label($0)).tag($0) }
        } label: {
            Text("會議內容的文字大小")
            Text("紀錄、逐字稿、提問、即時逐字稿和我的筆記的文字。也可以用 ⌘＋、⌘－ 調整，⌘0 回到標準大小。")
        }
        // 分享畫面時藏起拾音的視窗（design §53、R77）
        Toggle(isOn: $hideFromScreenSharing) {
            Text("分享畫面時藏起拾音的視窗")
            Text("打開後，用 Zoom、Teams、Google Meet 分享整個螢幕時，別人看不到拾音（例如其他會議的紀錄）。截圖、螢幕錄影也拍不到拾音。")
        }
        // 只在選單列（design §113、R141）
        Toggle(isOn: $showDockIcon) {
            Text("在 Dock 顯示拾音")
            Text("關掉後，沒有開著拾音的視窗時 Dock 上不會有拾音，從選單列的圖示打開；打開主視窗或設定時才暫時出現在 Dock。")
        }
    }
}

/// app 內更新（R10.6、design §12、§142）
private struct UpdateRows: View {
    @Environment(AppModel.self) private var model
    @AppStorage(Updater.urlKey) private var updateURL = ""

    var body: some View {
        let updater = model.updater
        LabeledContent("目前版本", value: Updater.currentVersion)
        // 以前自己填過更新網址的人才有（R181.10）：看得到用的是哪個，可以改回內建的
        if Updater.usesCustomFeed(updateURL) {
            LabeledContent {
                Button("改回內建的") { UserDefaults.standard.removeObject(forKey: Updater.urlKey) }
            } label: {
                Text("更新網址")
                Text(verbatim: updateURL).textSelection(.enabled)
            }
        }
        HStack {
            Button("檢查更新") { Task { await updater.check(userInitiated: true) } }
                .disabled(updater.state == .checking || updater.state == .downloading || updater.state == .installing)
            if case .available(let manifest) = updater.state {
                Button("下載並更新到 \(manifest.version)") { Task { await updater.install(manifest, model: model) } }
                    .primaryActionStyle()
            }
            // 背景下載好了（R169.7、design §142.3）
            if case .ready = updater.state {
                Button("重新開啟並更新") { updater.restartNow() }
                    .primaryActionStyle()
            }
            Text(updater.progress?.text ?? updater.state.label)
                .font(.callout)
                .foregroundStyle(failed ? .red : .secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        // 下載的進度（design §12，4.7.1）
        if let progress = updater.progress {
            if let fraction = progress.fraction { ProgressView(value: fraction).tint(.signal) } else { ProgressView().progressViewStyle(.linear) }
        }
    }

    private var failed: Bool {
        if case .failed = model.updater.state { return true }
        return false
    }
}

/// 環境檢查（R181.12、design §150.7）：有問題的直接列，正常的收成一行、點了看清單
private struct EnvironmentRows: View {
    @Environment(AppModel.self) private var model
    @State private var expanded = false

    var body: some View {
        let status = model.environment
        ForEach(status.problems, content: row)
        if !status.fine.isEmpty {
            Button { expanded.toggle() } label: {
                HStack {
                    Image(systemName: "checkmark.circle.fill").foregroundStyle(Color.celadon)
                    Text(status.problems.isEmpty ? "都正常" : "其他 \(status.fine.count) 項正常")
                    Spacer()
                    Image(systemName: "chevron.right")
                        .font(.caption.weight(.semibold)).foregroundStyle(.tertiary)
                        .rotationEffect(.degrees(expanded ? 90 : 0))
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityValue(expanded ? "已展開" : "已收起")
        }
        if expanded { ForEach(status.fine, content: row) }
        if expanded || !status.problems.isEmpty {
            Button("重新檢查") { model.refreshEnvironment() }
        }
    }

    private func row(_ item: EnvironmentStatus.Item) -> some View {
        HStack(alignment: .firstTextBaseline) {
            Image(systemName: item.ok ? "checkmark.circle.fill" : "exclamationmark.circle.fill")
                .foregroundStyle(item.ok ? Color.celadon : Color.signal)
                .accessibilityLabel(item.ok ? "正常" : "有問題")
            VStack(alignment: .leading, spacing: 2) {
                Text(item.name)
                Text(item.detail).font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}

/// 「匿名使用統計」的「詳細…」（design §30.5、R40.4）：開關、說明、重設匿名 ID。不顯示送出的 JSON（使用者決定）
private struct UsageStatsSheet: View {
    let done: () -> Void
    @AppStorage(UsageStats.enabledKey) private var usageStats = true
    @State private var didReset = false

    var body: some View {
        // 同其他彈窗的樣子（R106、design §80）
        VStack(alignment: .leading, spacing: 16) {
            SheetHeader(title: String(localized: "匿名使用統計"),
                        subtitle: String(localized: "每天送一份匿名的使用統計給拾音的開發者：版本、系統、錄音和轉錄了幾分鐘、用了哪些功能和設定、失敗幾次和哪一種失敗。不會送會議標題、逐字稿、會議紀錄、人名、聲紋或任何檔案。"),
                        onClose: done, escCloses: true)
            Toggle("分享匿名使用統計", isOn: $usageStats)
                .onChange(of: usageStats) { _, on in
                    // 關掉時清掉還沒送的資料（R40.4），打開時建立今天的匯總
                    if on { UsageStats.shared.touch() } else { UsageStats.shared.clearPending() }
                }
            HStack(spacing: 10) {
                Button("重設匿名 ID") {
                    UsageStats.shared.resetInstallId()
                    didReset = true
                }
                .buttonStyle(SheetPillButtonStyle(.secondary))
                if didReset { Text("已重設匿名 ID").font(.callout).foregroundStyle(.secondary) }
                Spacer()
                Button("完成", action: done)
                    .buttonStyle(SheetPillButtonStyle(.primary))
                    .keyboardShortcut(.defaultAction)
            }
        }
        .sheetChrome(width: 460)
    }
}
