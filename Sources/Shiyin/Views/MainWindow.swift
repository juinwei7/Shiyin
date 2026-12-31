import SwiftUI
import UniformTypeIdentifiers

struct RootView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    @AppStorage("hasCompletedOnboarding") private var hasCompletedOnboarding = false

    var body: some View {
        @Bindable var model = model
        MainView()
            .tint(.celadon)
            .onAppear {
                let open = openWindow
                model.openMainWindow = {
                    open(id: "main")
                    NSApp.activate()
                }
                model.openWindowById = { open(id: $0) }
                // 第一次使用：打開引導（R10.2）
                if !hasCompletedOnboarding { openWindow(id: "onboarding") }
                model.promptAccountIfNeeded()
            }
            // 錄音中不跳帳號的彈窗（R136.4），錄完再跳
            .onChange(of: model.recorder.isRecording) { _, recording in if !recording { model.promptAccountIfNeeded() } }
            .fileImporter(isPresented: $model.showFileImporter,
                          allowedContentTypes: Importer.contentTypes + Importer.otherTypes,
                          allowsMultipleSelection: true) { result in
                if case .success(let urls) = result { model.requestImport(urls) }
            }
            .sheet(isPresented: $model.showImportSheet) { ImportSheet(urls: model.pendingImport) }
            .sheet(isPresented: $model.showExportSheet) { ExportSheet() }
            .sheet(item: $model.shareTarget) { ShareSheet(meetingId: $0.meetingId, startWithEmail: $0.email) }
            .sheet(item: $model.linkImport, onDismiss: { model.linkImport = nil }) { ImportLinkSheet(state: $0) }
            .sheet(isPresented: $model.showAccountSheet) { AccountSheet() }
            .sheet(isPresented: $model.showRediarizeSheet) { RediarizeSheet() }
            .sheet(isPresented: $model.showStopTimerSheet) { StopTimerSheet() }
            // 錯誤、麥克風權限、錄音的提醒（R160.1、design §135.1）：拾音樣式的彈窗，疊在最上層的彈窗上（匯出、分享開著時也看得到）。
            // initial：主視窗關著時發生的，打開時才出現（同原本的警告框）
            .onChange(of: model.errorMessage, initial: true) { _, message in
                guard let message else { return AppDialog.dismiss("error") }
                AppDialog.presentOnMain(ConfirmRequest(id: "error", title: String(localized: "出了一點問題"), message: message,
                                                 confirmTitle: String(localized: "好"), destructive: false, cancelTitle: nil) {
                    if model.errorMessage == message { model.errorMessage = nil }
                })
            }
            .onChange(of: model.recorder.permissionDenied, initial: true) { _, denied in
                guard denied else { return AppDialog.dismiss("microphone") }
                AppDialog.presentOnMain(ConfirmRequest(id: "microphone", title: String(localized: "拾音沒有麥克風權限"),
                                                 message: String(localized: "請到「系統設定 → 隱私權與安全性 → 麥克風」打開「拾音」，再重新開始錄音。"),
                                                 confirmTitle: String(localized: "打開系統設定"), destructive: false,
                                                 onCancel: { model.recorder.permissionDenied = false }) {
                    model.recorder.permissionDenied = false
                    Recorder.openPrivacySettings()
                })
            }
            .onChange(of: model.recorder.failureMessage, initial: true) { _, message in
                guard let message else { return AppDialog.dismiss("recording") }
                AppDialog.presentOnMain(ConfirmRequest(id: "recording", title: String(localized: "錄音的提醒"), message: message,
                                                 confirmTitle: String(localized: "好"), destructive: false, cancelTitle: nil) {
                    if model.recorder.failureMessage == message { model.recorder.failureMessage = nil }
                })
            }
            .overlay(alignment: .bottom) {
                VStack(spacing: 8) {
                    DeveloperIDNotice()
                    UpdateProgressToast()
                    NoticeToast()
                }
                .padding(.bottom, 72 + model.noticeLift)
            }
    }
}

/// 短暫的提示訊息
struct NoticeToast: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let message = model.noticeMessage {
            Text(message)
                .font(.callout)
                .padding(.horizontal, 14)
                .padding(.vertical, 8)
                .background(.regularMaterial, in: Capsule())
                .task(id: message) {
                    try? await Task.sleep(for: .seconds(3))
                    if model.noticeMessage == message { model.noticeMessage = nil }
                }
        }
    }
}

/// 換成 Developer ID 簽章後第一次打開（design §112.5）：macOS 會再問一次權限，先說一聲。按「知道了」或開始錄音時收起，只顯示一次；
/// 新的使用者走引導，不顯示（走完引導時一起記下）
struct DeveloperIDNotice: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.developerIDNoticeShownKey) private var shown = false
    @AppStorage("hasCompletedOnboarding") private var hasCompletedOnboarding = false

    static var applies: Bool {
        #if DEBUG
        if UserDefaults.standard.bool(forKey: "debugDeveloperIDNotice") { return true }
        #endif
        return CodeSignature.isDeveloperID
    }

    var body: some View {
        if Self.applies, hasCompletedOnboarding, !shown {
            HStack(spacing: 10) {
                Image(systemName: "checkmark.seal").foregroundStyle(.secondary)
                Text("拾音改用 Apple 認證的簽章，macOS 會再問一次麥克風、錄製系統音訊等權限，按「允許」就好。")
                Button("知道了") { shown = true }
            }
            .font(.callout)
            .padding(.horizontal, 14)
            .padding(.vertical, 10)
            .frame(maxWidth: 520)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 12))
            .onChange(of: model.recorder.isRecording) { _, recording in if recording { shown = true } }
        }
    }
}

/// 更新的兩種詢問（design §142.3）
@MainActor
enum UpdatePrompt {
    static func request(_ prompt: Updater.Prompt, model: AppModel) -> ConfirmRequest {
        let manifest = prompt.manifest
        // 更新內容只列前幾項（R10.6、design §12）：tag 的說明中英各一段、每段好幾條，整段放進對話框太長
        let notes = ReleaseNotes.text(manifest.notes, english: MeetingLanguage.interface == .en)
        let later = {
            model.updater.prompt = nil
            UsageStats.shared.updateEvent("later")
        }
        switch prompt {
        case .available:
            let message = [notes, String(localized: "目前是 \(Updater.currentVersion)。更新時拾音會結束並重新打開，會議資料都會保留。")]
                .filter { !$0.isEmpty }.joined(separator: "\n\n")
            return ConfirmRequest(id: "update", title: String(localized: "拾音 \(manifest.version) 可以更新了"), message: message,
                                  confirmTitle: String(localized: "下載並更新"), destructive: false, cancelTitle: String(localized: "稍後"),
                                  onCancel: later) {
                model.updater.prompt = nil
                model.noticeMessage = String(localized: "正在下載更新，完成後拾音會自動重新打開")
                Task { await model.updater.install(manifest, model: model) }
            }
        case .ready:
            let message = [notes, String(localized: "現在重新開啟就會換成新版，會議資料都會保留。也可以先繼續用，下次結束拾音時會自動更新。")]
                .filter { !$0.isEmpty }.joined(separator: "\n\n")
            return ConfirmRequest(id: "update", title: String(localized: "拾音 \(manifest.version) 準備好了"), message: message,
                                  confirmTitle: String(localized: "重新開啟並更新"), destructive: false, cancelTitle: String(localized: "稍後"),
                                  onCancel: later, waitWhile: { model.updater.holdReadyPrompt }) {
                model.updater.restartNow()
            }
        }
    }
}

/// 更新下載中、準備安裝時一直顯示（design §12，4.7.1）：網路慢的時候看得出來還在下載。
/// 背景下載的不顯示（R169.1），只有使用者按的（design §142.3）
struct UpdateProgressToast: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        switch model.updater.download?.foreground == true ? model.updater.state : .idle {
        case .downloading:
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 8) {
                    Image(systemName: "arrow.down.circle")
                    Text(model.updater.progress?.text ?? model.updater.state.label).monospacedDigit()
                    if model.updater.download?.relaunch == true {
                        Text("下載好會自動重新開啟").foregroundStyle(.secondary)
                    }
                }
                if let fraction = model.updater.progress?.fraction { ProgressView(value: fraction).tint(.signal) } else { ProgressView().progressViewStyle(.linear) }
            }
            .font(.callout)
            .padding(.horizontal, 14)
            .padding(.vertical, 10)
            .frame(maxWidth: 520)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 12))
        case .installing:
            HStack(spacing: 8) {
                ProgressView().controlSize(.small)
                Text(model.updater.state.label)
            }
            .font(.callout)
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
            .background(.regularMaterial, in: Capsule())
        default:
            EmptyView()
        }
    }
}

struct MainView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    @AppStorage("hasSeenGuide") private var hasSeenGuide = false
    @State private var dropTargeted = false

    /// 右邊那一欄：人物頁、多選、會議頁或空白頁
    @ViewBuilder
    private var detailContent: some View {
        if model.sidebarMode == .glossary && !model.showTrash && model.searchQuery.trimmingCharacters(in: .whitespaces).isEmpty {
            // 詞彙表（R129、design §103）
            GlossaryPage()
        } else if model.sidebarMode == .people && !model.showTrash && model.searchQuery.trimmingCharacters(in: .whitespaces).isEmpty {
            // 人物頁（design §60.2）
            if let person = model.peopleOverview.first(where: { $0.id == model.selectedPerson }) {
                PersonPage(person: person).id(person.id)
            } else {
                PeopleEmptyView().toolbar { SettingsToolbarItem() }
            }
        } else if model.multiSelected.count > 1 {
            MultiSelectionView(ids: model.multiSelected).toolbar { SettingsToolbarItem() }
        } else if model.selection == nil, let id = model.selectedShared, let item = model.sharedWithMe.first(where: { $0.id == id }) {
            // 與我分享的預覽（R125.5、design §99.4）
            SharedPreview(item: item).id(item.id).toolbar { SettingsToolbarItem() }
        } else if let detail = model.detail {
            // 換會議時不整頁重建（GitHub #66）：工具列照舊更新內容就好，整頁拆掉重建每次要多卡 0.1 秒以上；
            // 每場會議自己的狀態（頁首、紀錄的編輯、逐字稿和提問的草稿、播放列、錄音畫面）在各自的 view 用 .id 換
            MeetingDetailView(detail: detail)
        } else {
            EmptyDetailView().toolbar { SettingsToolbarItem() }
        }
    }

    var body: some View {
        @Bindable var model = model
        NavigationSplitView {
            SidebarView()
                // 最窄 264：側欄的工具列只有側欄那麼寬（收起時系統也只給最窄的寬度），再窄就有東西被收進「»」：
                // 平常的四顆（錄音、箭頭、提問、側欄開關）要 254；錄音超過一小時的「● 1:01:59」＋停止要 258（design §22.2）
                .navigationSplitViewColumnWidth(min: 264, ideal: 280, max: 380)
        } detail: {
            ColumnFill { detailContent }
                .pageColumnSpace()   // 捲動區裡的內容欄靠這個對齊外面的（design §147）
        }
        .dropDestination(for: URL.self) { urls, _ in
            // 瀏覽器拖過來的網址（網址列、頁面上的連結）：打開「從網址匯入」（R156.12）；檔案照舊匯入
            model.handleDrop(urls)
            return true
        } isTargeted: { dropTargeted = $0 }
        .overlay {
            if dropTargeted {
                RoundedRectangle(cornerRadius: 12)
                    .strokeBorder(Color.celadon, style: StrokeStyle(lineWidth: 3, dash: [8, 6]))
                    .padding(8)
                    .allowsHitTesting(false)
            }
        }
        .onAppear {
            // 完成引導後才自動打開使用說明（只一次）
            if !hasSeenGuide && UserDefaults.standard.bool(forKey: "hasCompletedOnboarding") {
                hasSeenGuide = true
                openWindow(id: "guide")
            }
        }
        // 重新命名、新資料夾的彈窗（R102、design §76）
        .sheet(item: Binding(get: { model.renameTarget }, set: { model.renameTarget = $0 })) { RenameSheet(target: $0) }
        // 資料夾的自動加入條件（design §72）
        .sheet(item: Binding(get: { model.editingFolderRule.map(EditingFolder.init) }, set: { model.editingFolderRule = $0?.id })) {
            FolderRuleSheet(folderId: $0.id)
        }
        // 共用資料夾（R151、design §126.2）：拆成自己的修飾器，這一串太長時 CI 的編譯器型別檢查會逾時
        .modifier(SharedFolderSheets())
        // 重新命名說話者（R160.2）
        .modifier(SpeakerRenameSheets())
        // 有新版時詢問（R10.6）、背景下載好了問要不要重新開啟（R169.2、design §142.3）：拾音樣式的彈窗（R160.1、design §135.1）
        .onChange(of: model.updater.prompt, initial: true) { _, prompt in
            guard let prompt else { return AppDialog.dismiss("update") }
            AppDialog.presentOnMain(UpdatePrompt.request(prompt, model: model))
        }
        // 刪除、移除、分成兩場的確認（R106、design §80）：同一種彈窗，取代系統的確認對話框
        .sheet(item: Binding(get: { model.activeConfirmation }, set: { if $0 == nil { model.clearConfirmations() } })) { ConfirmSheet(request: $0) }
        .sheet(item: Binding(get: { model.editingMeeting.map(EditingMeeting.init) }, set: { model.editingMeeting = $0?.id })) {
            MeetingEditSheet(meetingId: $0.id)
        }
        .modifier(ScreenSheets())
    }
}

/// 選了兩場以上的會議（R88、design §62）：能一起做的事
/// 工具列最右邊的齒輪：打開設定（R108.1，同選單列的「設定⋯」、⌘,），左邊是動態的鈴鐺（R146.1）。每一種頁面在自己工具列的最後放一個：
/// 掛在外層的話會排到「匯出」「更多」前面
struct SettingsToolbarItem: ToolbarContent {
    var body: some ToolbarContent {
        // 動態的鈴鐺在齒輪左邊（R146.1）
        ToolbarItem(placement: .primaryAction) { ActivityBellButton() }
            .sharedBackgroundVisibility(.hidden)
        ToolbarItem(placement: .primaryAction) { SettingsButton() }
            .sharedBackgroundVisibility(.hidden)   // 不畫玻璃膠囊（design §102.1）
    }

    private struct SettingsButton: View {
        @Environment(\.openWindow) private var openWindow

        var body: some View {
            Button { openWindow.settings() } label: { Label("設定", systemImage: "gearshape") }
                .help("設定（⌘,）")
        }
    }
}

struct MultiSelectionView: View {
    @Environment(AppModel.self) private var model
    let ids: [Int64]

    /// 右鍵選單裡「移到資料夾 ›」的那幾項（別的資料夾、新資料夾、移出）
    private var folderEntries: [MenuEntry] {
        for entry in model.meetingMenu(ids) {
            if case .submenu(let items) = entry.kind, entry.title == String(localized: "移到資料夾") { return items }
        }
        return []
    }

    var body: some View {
        ContentUnavailableView {
            Label("已選取 \(ids.count) 場會議", systemImage: "square.stack")
        } description: {
            Text("按住 ⌘ 點選可以加入或取消，按住 ⇧ 點選一次選一段。")
        } actions: {
            HStack {
                if model.showTrash {
                    Button("還原") { model.restore(ids) }
                    Button("永久刪除…", role: .destructive) { model.confirmPurge = ids }
                } else {
                    // 先轉錄這幾場（R122.3、design §96.3）：同選單的第一項
                    if let title = model.prioritizeTitle(ids) {
                        Button(title) { model.prioritizeTranscription(ids, announce: true) }
                    }
                    // 同右鍵的「移到資料夾 ›」（自己畫的選單，R105.5）
                    FloatingMenuDropdown(String(localized: "移到資料夾"), systemImage: "folder", bordered: true) { folderEntries }
                        .foregroundStyle(Color.primary)   // 這個畫面的按鈕預設是強調色，不用（R128.6）
                    // 可以還原的不確認（R160.3、D252），做完提示
                    Button("移到垃圾桶", role: .destructive) { model.moveToTrash(ids) }
                }
            }
        }
    }
}

struct MeetingRowView: View {
    let row: MeetingRow
    let status: MeetingStatus

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(row.meeting.displayTitle).lineLimit(1).contentGlyphs(row.meeting.meetingLanguage)
            HStack(spacing: 8) {
                Text(Self.shortDate(row.meeting.meetingDate)).monospacedDigit().foregroundStyle(.secondary).fixedSize()
                MeetingStatusLabel(status: status).foregroundStyle(color)
            }
            .font(.caption)
            if case .transcribing(let p?, _) = status {
                ProgressView(value: p).controlSize(.mini).tint(.signal)
            }
        }
        .padding(.vertical, 3)
    }

    /// 列上的日期：今年的只寫月日（12/07），其他年寫年月日；資料夾展開的會議也用（R101.7）
    static func shortDate(_ meetingDate: String) -> String {
        let parts = meetingDate.split(separator: "-")
        guard parts.count == 3 else { return meetingDate }
        let thisYear = String(Calendar.current.component(.year, from: Date()))
        return parts[0] == thisYear ? "\(parts[1])/\(parts[2])" : "\(parts[0])/\(parts[1])/\(parts[2])"
    }

    private var color: Color {
        switch status {
        case .recording, .failed: return .red
        case .queued, .transcribing, .summarizing, .review: return .signal
        default: return .secondary
        }
    }
}

/// 會議列「日期＋狀態」那一行的狀態（側欄的清單、資料夾展開的會議）：放不下時截名稱、後面的百分比留著
/// （英文「Transcribing on the enterprise server 10%」在最窄的側欄放不下，design §22.2）
struct MeetingStatusLabel: View {
    let status: MeetingStatus

    var body: some View {
        let parts = status.labelParts
        // 間距差不多是一個空白的寬度：沒被截的時候看起來跟原本的一句一樣（百分比的數字等寬，名稱被截時刪節號不會跟著進度左右跳）
        HStack(spacing: 3) {
            Text(parts.name).lineLimit(1)
            if let percent = parts.percent { Text(percent).monospacedDigit().fixedSize() }
        }
    }
}

struct EmptyDetailView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        if model.showTrash {
            ContentUnavailableView("垃圾桶", systemImage: "trash", description: Text("選一場會議來還原或永久刪除。"))
        } else if model.meetings.isEmpty {
            ContentUnavailableView {
                Label("還沒有會議", systemImage: "waveform")
            } description: {
                // 說明的寬度只放得下約 13 個字：自己在逗號後換行，不讓它斷在詞中間
                Text("按「錄音」開始，\n或匯入錄音檔、影片的網址。")
            } actions: {
                // 三種新增會議的方式（R156.12）；使用說明放下面一行連結字
                VStack(spacing: 12) {
                    HStack {
                        Button("開始錄音") { model.startRecording() }
                            .primaryActionStyle()
                        Button("匯入檔案…") { model.showFileImporter = true }
                        Button("從網址匯入…") { model.showLinkImport() }
                    }
                    // 英文的三顆按鈕比說明寬，不固定的話最後一顆被截斷（「Import from UR…」）
                    .fixedSize()
                    Button("看使用說明") { openWindow(id: "guide") }
                        .buttonStyle(.borderless)
                        .foregroundStyle(.secondary)
                }
            }
        } else {
            ContentUnavailableView("從左邊選一場會議", systemImage: "waveform",
                                   description: Text("也可以把錄音檔拖進來，或從網址匯入（⇧⌘O）。"))
        }
    }
}

