import SwiftUI

/// 設定的每一頁（R108、R181.7、design §82、D184）：側欄的順序、分組、圖示和顏色、搜尋用的關鍵字
enum SettingsPage: String, CaseIterable, Identifiable {
    case provider, templates, recording, transcription, models, general, ai, enterprise

    var id: String { rawValue }
    static let storageKey = "settingsPage"
    /// 設定視窗的 id（D185）
    static let windowID = "settings"

    /// 存著的頁面（R181.7）：以前單獨一頁、現在併進別頁的，開到併進去的那一頁；詞彙表那頁拿掉了、不認得的開第一頁
    init(stored: String?) {
        switch stored {
        case "speakers": self = .transcription  // l10n-skip
        case "status": self = .general  // l10n-skip
        default: self = SettingsPage(rawValue: stored ?? "") ?? .provider
        }
    }

    var title: String {
        switch self {
        case .provider: String(localized: "整理工具")
        case .templates: MeetingLanguage.ui(zh: "範本", en: "Templates")
        case .recording: MeetingLanguage.ui(zh: "錄音", en: "Recording")
        case .transcription: MeetingLanguage.ui(zh: "轉錄", en: "Transcription")   // 「轉錄」在別處是動詞（Transcribing）
        case .models: String(localized: "模型與空間")
        case .general: String(localized: "一般")
        case .ai: String(localized: "AI 工具")
        case .enterprise: String(localized: "帳號")
        }
    }

    var symbol: String {
        switch self {
        case .provider: "sparkles"
        case .templates: "doc.text.fill"
        case .recording: "mic.fill"
        case .transcription: "waveform"
        case .models: "internaldrive.fill"
        case .general: "gearshape.fill"
        case .ai: "puzzlepiece.extension.fill"
        case .enterprise: "person.crop.circle.fill"
        }
    }

    /// 圖示的底色（同系統設定的彩色方塊，深淺色都用同一個）
    var color: Color {
        switch self {
        case .provider: Color(red: 0.55, green: 0.36, blue: 0.85)
        case .templates: Color(red: 0.95, green: 0.55, blue: 0.16)
        case .recording: Color(red: 0.92, green: 0.26, blue: 0.26)
        case .transcription: Color(red: 0.16, green: 0.48, blue: 0.95)
        case .models, .general: Color(red: 0.52, green: 0.53, blue: 0.57)
        case .ai: Color(red: 0.35, green: 0.35, blue: 0.86)
        case .enterprise: Color(red: 0.33, green: 0.45, blue: 0.62)
        }
    }

    /// 側欄的分組（組和組之間空一點）
    static let groups: [[SettingsPage]] = [[.provider, .templates], [.recording, .transcription, .models], [.general, .ai, .enterprise]]

    /// 搜尋用（R108.4）：那一頁項目的名稱，加上常用的說法。平常不出現的（下載來源、更新網址…）不放，搜到了那一頁卻看不到（R181.8）
    var keywords: [String] {
        switch self {
        case .provider:
            [String(localized: "轉錄完成後自動整理"), String(localized: "檢查可能聽錯的字"), String(localized: "模型"),
             String(localized: "測試整理工具"), "Claude", "Codex", "Antigravity", "Grok", "ChatGPT", "OpenAI", "Gemini", "Anthropic", "API key"]
        case .templates: [String(localized: "要產生的段落"), String(localized: "自訂段落"), String(localized: "設為預設範本")]
        case .recording:
            [String(localized: "錄音來源"), String(localized: "麥克風"),
             String(localized: "偵測到線上會議時"), String(localized: "自動開始錄音"), String(localized: "自動停止錄音"),
             String(localized: "在螢幕上方顯示錄音島"),
             String(localized: "提醒與快捷鍵"), String(localized: "全域快捷鍵"), String(localized: "標記重點"), String(localized: "截圖"),
             String(localized: "字幕"), "Zoom", "Teams", "Google Meet"]
        case .transcription:
            [String(localized: "正式轉錄"), String(localized: "錄音中顯示即時逐字稿"), String(localized: "預設會議語言"), String(localized: "中文的字"),
             MeetingLanguage.ui(zh: "說話者", en: "Speakers"), String(localized: "記住說話者的聲音，之後的會議自動帶入名字"),
             String(localized: "我的聲音"), String(localized: "認識的人"), "Breeze", "Qwen", "Whisper"]
        case .models:
            [String(localized: "模型"), String(localized: "儲存空間"), String(localized: "資料位置"),
             String(localized: "轉錄完成後把錄音壓縮成 m4a（約每小時 10～30 MB）"), "Breeze", "Qwen", "Whisper"]
        case .general:
            [String(localized: "會議內容的文字大小"), String(localized: "分享畫面時藏起拾音的視窗"), String(localized: "在 Dock 顯示拾音"),
             String(localized: "選單列"), String(localized: "更新"), String(localized: "檢查更新"), String(localized: "目前版本"),
             String(localized: "環境檢查"), String(localized: "疑難排解"), String(localized: "重新顯示首次使用引導"),
             String(localized: "重建搜尋索引"), String(localized: "匿名使用統計")]
        case .ai: [String(localized: "讓 AI 工具讀取會議"), "MCP", "Claude Code", "Claude Desktop", "Codex", "Cursor", "Grok Build", "GitHub Copilot", "VS Code", "Antigravity", "LM Studio"]
        case .enterprise: [String(localized: "網址"), String(localized: "登入"), String(localized: "企業伺服器"), String(localized: "拾音雲端"), String(localized: "方案"), String(localized: "登出")]
        }
    }

    func matches(_ query: String) -> Bool {
        let q = query.trimmingCharacters(in: .whitespaces)
        return q.isEmpty || ([title] + keywords).contains { $0.localizedCaseInsensitiveContains(q) }
    }
}

extension OpenWindowAction {
    /// 打開設定（R108；設定是一般視窗，D185）。給頁面就停在那一頁（設定會記住上次的頁面，R108.5；已經開著時跟著換頁）
    func settings(_ page: SettingsPage? = nil) {
        if let page { UserDefaults.standard.set(page.rawValue, forKey: SettingsPage.storageKey) }
        callAsFunction(id: SettingsPage.windowID)
    }
}

/// 設定視窗（R108、design §82）：左邊側欄、右邊那一頁
struct SettingsView: View {
    #if DEBUG
    /// shiyinctl preview settings <頁面>：預覽視窗一開始停在哪一頁（代號或 0～7）
    nonisolated(unsafe) static var previewPage: SettingsPage?
    /// shiyinctl preview settings <頁面> height=<點>：拉高看下面的段落（桌面層的預覽視窗捲不了）
    nonisolated(unsafe) static var previewHeight: CGFloat?
    #endif
    @AppStorage(SettingsPage.storageKey) private var storedPage = SettingsPage.provider.rawValue
    @State private var page: SettingsPage
    @State private var query = ""

    init() {
        // 上次停在哪一頁（R108.5）；DEBUG 的預覽指定起始頁，不寫進設定
        var start = SettingsPage(stored: UserDefaults.standard.string(forKey: SettingsPage.storageKey))
        #if DEBUG
        if let previewPage = Self.previewPage { start = previewPage }
        #endif
        _page = State(initialValue: start)
    }

    private func select(_ value: SettingsPage) {
        page = value
        storedPage = value.rawValue
    }

    var body: some View {
        NavigationSplitView {
            List(selection: Binding(get: { page }, set: { if let value = $0 { select(value) } })) {
                ForEach(Array(SettingsPage.groups.enumerated()), id: \.offset) { _, group in
                    let pages = group.filter { $0.matches(query) }
                    if !pages.isEmpty {
                        Section {
                            ForEach(pages) { item in
                                Label { Text(item.title) } icon: { SettingsIcon(page: item) }
                                    // 選到的列灰底、字照常（同主視窗的側欄，R101.4），不用系統青瓷綠的一整塊
                                    .frame(maxWidth: .infinity, alignment: .leading)
                                    .sidebarSelectableRow(selected: item == page)
                                    .tag(item)
                            }
                        }
                    }
                }
            }
            .listStyle(.sidebar)
            // 一頁都對不上：說找不到，不要整條空白
            .overlay {
                if !SettingsPage.allCases.contains(where: { $0.matches(query) }) {
                    Text("找不到「\(query)」").foregroundStyle(.secondary).multilineTextAlignment(.center).lineLimit(3).padding(.horizontal, 14)
                }
            }
            .searchable(text: $query, placement: .sidebar, prompt: Text("搜尋設定"))
            .onChange(of: query) { _, value in
                // 只剩一頁時直接選它（R108.4）
                let found = SettingsPage.allCases.filter { $0.matches(value) }
                if !value.isEmpty, found.count == 1, let only = found.first { select(only) }
            }
            .onChange(of: storedPage) { _, value in
                // 從會議頁的「打開設定」指定頁面時，開著的設定視窗跟著換
                // 側欄還留著搜尋的字、篩掉了要去的那頁時清掉搜尋
                let target = SettingsPage(stored: value)
                if target != page {
                    page = target
                    if !target.matches(query) { query = "" }
                }
            }
            .navigationSplitViewColumnWidth(min: 210, ideal: 220, max: 260)
            .frame(minWidth: 210)   // 欄寬有時候不生效（設定視窗第一次打開），清單自己也要撐開
            .toolbar(removing: .sidebarToggle)
        } detail: {
            SettingsPageView(page: page)
                .navigationTitle(page.title)
        }
        .frame(minWidth: 720, idealWidth: 820, minHeight: 500, idealHeight: Self.idealHeight)
        .tint(.celadon)
    }

    private static var idealHeight: CGFloat {
        #if DEBUG
        return previewHeight ?? 620
        #else
        return 620
        #endif
    }
}

/// 側欄的圖示：彩色圓角方塊加白色符號（同系統設定）
struct SettingsIcon: View {
    let page: SettingsPage

    var body: some View {
        Image(systemName: page.symbol)
            .font(.system(size: 11, weight: .semibold))
            .foregroundStyle(.white)
            .frame(width: 20, height: 20)
            .background(RoundedRectangle(cornerRadius: 5, style: .continuous).fill(page.color.gradient))
            .accessibilityHidden(true)
    }
}

/// 右邊的那一頁
struct SettingsPageView: View {
    let page: SettingsPage
    /// 範本頁外層 Form 的上下留白（量的：再多會出現外層的捲軸）
    static let templatePageInset: CGFloat = 60

    var body: some View {
        switch page {
        case .provider: ProviderSettings()
        case .templates:
            // 高度跟著視窗（R112.5）：減掉外層 Form 的上下留白，最少 460（原本固定最少 460，編輯區在小框裡捲）
            GeometryReader { page in
                Form { Section { TemplateSettings().frame(height: max(460, page.size.height - Self.templatePageInset)) } }.formStyle(.grouped)
            }
        case .recording: RecordingSettings()
        case .transcription: TranscriptionSettings()
        case .models: ModelsSettings()
        case .general: GeneralSettings()
        case .ai: Form { MCPSettings() }.formStyle(.grouped)
        case .enterprise: AccountSettings()
        }
    }
}
