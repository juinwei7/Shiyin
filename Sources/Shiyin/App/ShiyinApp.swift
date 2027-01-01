import SwiftUI

/// 進入點在 main.swift（`--mcp` 要在 SwiftUI 啟動前分流，design §44.1）
struct ShiyinApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var delegate

    var body: some Scene {
        Window("拾音", id: "main") {
            RootView()
                .environment(AppModel.shared)
                .frame(minWidth: 960, minHeight: 620)
                .chineseGlyphs()
                .dockIconWindow()
        }
        .defaultSize(width: 1180, height: 780)
        .defaultLaunchBehavior(.presented)
        .commands { AppCommands(model: AppModel.shared) }

        Window("歡迎使用拾音", id: "onboarding") {
            OnboardingView()
                .environment(AppModel.shared)
                .chineseGlyphs()
                .dockIconWindow()
        }
        .windowResizability(.contentSize)
        .defaultLaunchBehavior(.suppressed)

        Window("拾音使用說明", id: "guide") {
            GuideView()
                .tint(.celadon)
                .frame(minWidth: 520, minHeight: 480)
                .chineseGlyphs()
                .dockIconWindow()
        }
        .defaultSize(width: 680, height: 780)
        .defaultLaunchBehavior(.suppressed)

        // 回報問題（design §21.9）
        Window("回報問題", id: "report") {
            ReportProblemView()
                .environment(AppModel.shared)
                .chineseGlyphs()
                .dockIconWindow()
        }
        .windowResizability(.contentSize)
        .defaultLaunchBehavior(.suppressed)

        // 問所有會議（design §21.8）
        Window("問所有會議", id: "ask") {
            AskAllView()
                .environment(AppModel.shared)
                .chineseGlyphs()
                .dockIconWindow()
        }
        .defaultSize(width: 680, height: 720)
        .defaultLaunchBehavior(.suppressed)

        // 設定（R108、design §82）：一般視窗才拉得大，SwiftUI 的 Settings 視窗固定大小（D185）
        Window("設定", id: SettingsPage.windowID) {
            SettingsView()
                .environment(AppModel.shared)
                .chineseGlyphs()
                .dockIconWindow()
        }
        .windowResizability(.contentMinSize)
        .defaultSize(width: 820, height: 620)
        .restorationBehavior(.disabled)
        .defaultLaunchBehavior(.suppressed)

        MenuBarExtra {
            MenuBarContent()
                .environment(AppModel.shared)
                .chineseGlyphs()
        } label: {
            MenuBarLabel()
                .environment(AppModel.shared)
        }
        .menuBarExtraStyle(.window)
    }
}

struct AppCommands: Commands {
    let model: AppModel
    @Environment(\.openWindow) private var openWindow
    @AppStorage(AppSettings.textSizeKey) private var textSize = 0

    var body: some Commands {
        CommandGroup(after: .appInfo) {
            Button("檢查更新…") { Task { await model.checkForUpdatesFromMenu() } }
        }
        // 設定是一般視窗（D185），選單列的「設定⋯」、⌘, 自己接
        CommandGroup(replacing: .appSettings) {
            Button("設定⋯") { openWindow.settings() }
                .keyboardShortcut(",")
        }
        CommandGroup(replacing: .newItem) {
            // 主視窗關著時先打開，不然對話框要等到下次打開主視窗才會跳出來
            Button("匯入…") { model.openMainWindow?(); model.showFileImporter = true }
                .keyboardShortcut("o")
            // 貼上分享的網址、影片和音檔的網址匯入（R135、R156）
            Button("從網址匯入…") { model.showLinkImport() }
                .keyboardShortcut("o", modifiers: [.command, .shift])
            // 建一個空的資料夾（R104、design §78）
            Button("新資料夾…") { model.openMainWindow?(); model.renameTarget = .newFolder([]) }
                .keyboardShortcut("n", modifiers: [.command, .shift])
            Button(model.recorder.isRecording ? "停止錄音" : "開始錄音") { model.toggleRecording() }
                .keyboardShortcut("r")
            Button(model.recorder.isPaused ? "繼續錄音" : "暫停錄音") {
                model.recorder.isPaused ? model.recorder.resume() : model.recorder.pause()
            }
            .keyboardShortcut("p", modifiers: [.command, .shift])
            .disabled(!model.recorder.isRecording)
            // 單獨暫停麥克風、電腦聲音照錄（design §90、R116）
            Button(model.recorder.micPaused ? "繼續錄麥克風" : "暫停麥克風") {
                model.recorder.setMicPaused(!model.recorder.micPaused)
            }
            .keyboardShortcut("m", modifiers: [.command, .shift])
            .disabled(!model.recorder.canPauseMic)
            Button("標記重點") {
                model.addBookmark(at: model.recorder.elapsed, meetingId: model.recorder.meetingId)
                model.noticeMessage = String(localized: "已標記 \(TimeFormat.string(model.recorder.elapsed)) 為重點")
            }
            .keyboardShortcut("b")
            .disabled(!model.recorder.isRecording)
            // 會議中的畫面（R109.1、design §83.2）
            Button("截圖") { model.captureScreen() }
                .keyboardShortcut("s", modifiers: [.command, .shift])
                .disabled(!model.recorder.isRecording)
            // 定時停止（design §84、R110）
            Menu("定時停止") { StopTimerMenuItems(model: model) }
                .disabled(!model.recorder.isRecording)
            Divider()
            Button("匯出…") { model.openMainWindow?(); model.openExportSheet() }
                .keyboardShortcut("e")
                .disabled(model.detail == nil)
        }
        // 會議內容的文字大小（design §38.5、R59）：「顯示」選單；⌘= 不用按 Shift 也算放大（AppDelegate 攔下來）
        CommandGroup(after: .toolbar) {
            Divider()
            // 會議列表的排序、分組、篩選（R97、design §71）；人物模式時用不到
            MeetingListMenu(model: model, submenus: true)
                .disabled(model.sidebarMode == .people && !model.showTrash)
            Divider()
            Button("放大文字") { TextSize.change(1) }
                .keyboardShortcut("+")
                .disabled(textSize >= TextSize.levels.upperBound)
            Button("縮小文字") { TextSize.change(-1) }
                .keyboardShortcut("-")
                .disabled(textSize <= TextSize.levels.lowerBound)
            Button("實際大小") { TextSize.change(nil) }
                .keyboardShortcut("0")
                .disabled(textSize == 0)
        }
        CommandGroup(replacing: .help) {
            Button("拾音使用說明") { openWindow(id: "guide") }
                .keyboardShortcut("?", modifiers: .command)
            Button("回報問題…") { openWindow(id: "report") }
        }
        CommandMenu("會議") {
            ForEach(Array(DetailTab.allCases.enumerated()), id: \.element) { index, tab in
                Button(tab.label) { model.tab = tab }
                    .keyboardShortcut(KeyEquivalent(Character("\(index + 1)")))
                    .disabled(model.detail == nil)
            }
            Divider()
            Button("播放／暫停") { model.player.toggle() }
                .disabled(!model.player.isLoaded)
            Divider()
            // 條件跟「更多」選單一樣；按下時 AppModel 會再檢查一次
            Button("重新整理會議紀錄") { model.resummarize() }
                .disabled(model.detail.map { ($0.segments.isEmpty && $0.meeting.userNotes.isEmpty) || $0.meeting.deletedAt != nil } ?? true
                          || model.detailStatus?.isActive == true)
            Button("復原上一版會議紀錄") { model.undoNotes() }
                .disabled((model.detail?.versionCount ?? 0) == 0 || model.detail?.meeting.deletedAt != nil
                          || model.notesLocked)
            Divider()
            Button("複製會議紀錄（保留格式）") { model.copyNotes(.rich) }
                .disabled(model.detail == nil)
            Button("複製會議紀錄（Markdown）") { model.copyNotes(.markdown) }
                .disabled(model.detail == nil)
            Divider()
            Button("移到垃圾桶") {
                // ⌘⌫ 在輸入框裡是「刪到行首」，但選單的快捷鍵會比輸入框先收到，要交回給輸入框
                if NSApp.currentEvent?.type == .keyDown, let text = NSApp.keyWindow?.firstResponder as? NSTextView {
                    text.deleteToBeginningOfLine(nil)
                    return
                }
                // 移到垃圾桶不確認了（R160.3）：按鍵來自彈窗（編輯會議、匯出…）、設定這類別的視窗時不動背後那場
                if NSApp.currentEvent?.type == .keyDown, NSApp.keyWindow !== AppDialog.mainWindow { return }
                if DeleteKey.isExtra { return }
                model.openMainWindow?()
                model.requestDelete()
            }
                .keyboardShortcut(.delete)
                // 人物頁、詞彙頁看不到會議（selection 還留著）：停用，⌘⌫ 交給那一頁（詞彙清單的刪除，design §103）
                .disabled(model.detail == nil || model.showTrash || model.sidebarMode != .meetings)
        }
        // 選到資料夾時的鍵盤選單（R100、design §126.2）：同資料夾的「⋯」、右鍵那一組（重新命名、共用、條件、刪除…）
        CommandMenu("資料夾") {
            if let folder = model.folderFilter, model.sidebarMode == .meetings, !model.showTrash, model.folderRecord(folder) != nil {
                MenuEntryItems(entries: model.folderMenu(folder))
                    .menuIcons()
            } else {
                Button("在側欄選一個資料夾") {}.disabled(true)
            }
        }
    }
}

extension View {
    /// 介面上的中文用繁體中文的字形（design §16.2）：英文介面時系統會改用簡體的字型，
    /// 全形逗號、問號的位置跟繁體不同。簡體介面用簡體的字形（§48.2）。只影響中文字的字形，英文不受影響
    func chineseGlyphs() -> some View {
        typesettingLanguage(Locale.Language(identifier: MeetingLanguage.simplifiedInterface ? "zh-Hans" : "zh-Hant"))  // l10n-skip
    }

    /// 單獨一段會議內容（會議列表的標題、搜尋結果）的字形跟著會議語言（design §18.6）
    func contentGlyphs(_ language: MeetingLanguage) -> some View {
        environment(\.meetingLanguage, language).meetingText()
    }
}
