import SwiftUI
import UniformTypeIdentifiers

/// 設定的每一頁（R108、design §82、D184）：側欄的順序、分組、圖示和顏色、搜尋用的關鍵字
enum SettingsPage: String, CaseIterable, Identifiable {
    case provider, templates, recording, transcription, models, speakers, glossary, general, ai, enterprise, status

    var id: String { rawValue }
    static let storageKey = "settingsPage"
    /// 設定視窗的 id（D185）
    static let windowID = "settings"

    var title: String {
        switch self {
        case .provider: String(localized: "整理工具")
        case .templates: MeetingLanguage.ui(zh: "範本", en: "Templates")
        case .recording: MeetingLanguage.ui(zh: "錄音", en: "Recording")
        case .transcription: MeetingLanguage.ui(zh: "轉錄", en: "Transcription")   // 「轉錄」在別處是動詞（Transcribing）
        case .models: String(localized: "模型與空間")
        case .speakers: MeetingLanguage.ui(zh: "說話者", en: "Speakers")
        case .glossary: String(localized: "詞彙表")
        case .general: String(localized: "一般")
        case .ai: String(localized: "AI 工具")
        case .enterprise: String(localized: "帳號")
        case .status: String(localized: "檢查與更新")
        }
    }

    var symbol: String {
        switch self {
        case .provider: "sparkles"
        case .templates: "doc.text.fill"
        case .recording: "mic.fill"
        case .transcription: "waveform"
        case .models: "internaldrive.fill"
        case .speakers: "person.2.fill"
        case .glossary: "character.book.closed.fill"
        case .general: "gearshape.fill"
        case .ai: "puzzlepiece.extension.fill"
        case .enterprise: "person.crop.circle.fill"
        case .status: "checkmark.seal.fill"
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
        case .speakers: Color(red: 0.11, green: 0.66, blue: 0.68)
        case .glossary: Color(red: 0.62, green: 0.44, blue: 0.28)
        case .ai: Color(red: 0.35, green: 0.35, blue: 0.86)
        case .enterprise: Color(red: 0.33, green: 0.45, blue: 0.62)
        case .status: Color(red: 0.2, green: 0.68, blue: 0.36)
        }
    }

    /// 側欄的分組（組和組之間空一點）
    static let groups: [[SettingsPage]] = [[.provider, .templates], [.recording, .transcription, .models], [.speakers, .glossary],
                                           [.general, .ai, .enterprise, .status]]

    /// 搜尋用（R108.4）：那一頁項目的名稱，加上常用的說法
    var keywords: [String] {
        switch self {
        case .provider:
            [String(localized: "轉錄完成後自動整理成會議紀錄"), String(localized: "轉錄完成後檢查可能聽錯的字"), String(localized: "模型"),
             String(localized: "測試整理工具"), "Claude", "Codex", "Antigravity", "ChatGPT", "OpenAI", "Gemini", "Anthropic", "API key"]
        case .templates: [String(localized: "要產生的段落"), String(localized: "自訂段落"), String(localized: "設為預設範本")]
        case .recording:
            [String(localized: "錄音來源"), String(localized: "麥克風"), String(localized: "麥克風權限設定"), String(localized: "系統錄音權限設定"),
             String(localized: "偵測到線上會議時提醒錄音"), String(localized: "會議結束時自動停止錄音"), String(localized: "在螢幕上方顯示錄音島"),
             String(localized: "提醒與快捷鍵"), String(localized: "字幕"), "Zoom", "Teams", "Google Meet"]
                + (LiveActivitySupport.isAvailable ? [String(localized: "用系統的即時動態顯示錄音")] : [])   // 這一版有、系統是 27.3 以上才有這個開關（R81.13.6）
        case .transcription:
            [String(localized: "正式轉錄"), String(localized: "轉錄時辨識說話者"), String(localized: "說話者辨識的模型"),
             String(localized: "轉錄前消除喇叭的回音"),
             String(localized: "錄音中顯示即時逐字稿"), String(localized: "預設會議語言"), String(localized: "中文的字"),
             String(localized: "自動偵測會議語言"), String(localized: "翻譯"), String(localized: "顯示方式"), "Breeze", "Qwen", "Whisper", "Nemotron"]
        case .models:
            [String(localized: "模型"), String(localized: "儲存空間"), String(localized: "資料位置"),
             String(localized: "轉錄完成後把錄音壓縮成 m4a（約每小時 10～30 MB）"), String(localized: "下載來源"), "Breeze", "Qwen", "Whisper",
             "Hugging Face", "hf-mirror"]
        case .speakers: [String(localized: "記住說話者的聲音，之後的會議自動帶入名字"), String(localized: "我的聲音"), String(localized: "認識的人")]
        case .glossary: [String(localized: "新增詞彙")]
        case .general:
            [String(localized: "會議內容的文字大小"), String(localized: "分享畫面時藏起拾音的視窗"), String(localized: "在 Dock 顯示拾音"),
             String(localized: "選單列"), String(localized: "重新顯示首次使用引導"),
             String(localized: "重建搜尋索引"), String(localized: "匿名使用統計")]
        case .ai: [String(localized: "讓 AI 工具讀取會議"), "MCP", "Claude Code", "Claude Desktop", "Codex", "Cursor", "Grok Build", "GitHub Copilot", "VS Code", "Antigravity", "LM Studio"]
        case .enterprise: [String(localized: "網址"), String(localized: "登入"), String(localized: "企業伺服器"), String(localized: "拾音雲端"), String(localized: "方案"), String(localized: "登出")]
        case .status: [String(localized: "更新"), String(localized: "檢查更新"), String(localized: "目前版本"), String(localized: "環境檢查")]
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
    /// shiyinctl preview settings <頁面>：預覽視窗一開始停在哪一頁（代號或 0～10）
    nonisolated(unsafe) static var previewPage: SettingsPage?
    /// shiyinctl preview settings <頁面> height=<點>：拉高看下面的段落（桌面層的預覽視窗捲不了）
    nonisolated(unsafe) static var previewHeight: CGFloat?
    #endif
    @AppStorage(SettingsPage.storageKey) private var storedPage = SettingsPage.provider.rawValue
    @State private var page: SettingsPage
    @State private var query = ""

    init() {
        // 上次停在哪一頁（R108.5）；DEBUG 的預覽指定起始頁，不寫進設定
        var start = SettingsPage(rawValue: UserDefaults.standard.string(forKey: SettingsPage.storageKey) ?? "") ?? .provider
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
            .searchable(text: $query, placement: .sidebar, prompt: Text("搜尋設定"))
            .onChange(of: query) { _, value in
                // 只剩一頁時直接選它（R108.4）
                let found = SettingsPage.allCases.filter { $0.matches(value) }
                if !value.isEmpty, found.count == 1, let only = found.first { select(only) }
            }
            .onChange(of: storedPage) { _, value in
                // 從會議頁的「打開設定」指定頁面時，開著的設定視窗跟著換
                // 側欄還留著搜尋的字、篩掉了要去的那頁時清掉搜尋
                if let target = SettingsPage(rawValue: value), target != page {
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

/// 右邊的那一頁：原本的段落照搬（R108.6，項目和存的鍵都沒變）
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
        case .recording: RecordingSettings(part: .recording)
        case .transcription: RecordingSettings(part: .transcription)
        case .models: ModelsSettings()
        case .speakers: Form { Section { SpeakerSettings() } }.formStyle(.grouped)
        case .glossary: Form { Section { GlossarySettings() } }.formStyle(.grouped)
        case .general: AdvancedSettings(part: .general)
        case .ai: Form { MCPSettings() }.formStyle(.grouped)
        case .enterprise: AccountSettings()
        case .status: AdvancedSettings(part: .status)
        }
    }
}
