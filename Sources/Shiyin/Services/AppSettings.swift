import Foundation

/// 設定（UserDefaults）。介面用 @AppStorage 讀寫同樣的 key。
enum AppSettings {
    static let providerKey = "llmProvider"
    /// 舊用戶的「帳號」彈窗跳過了（R136.4）
    static let accountPromptShownKey = "accountPromptShown"
    /// 換成 Developer ID 簽章的提示看過了（design §112.5）
    static let developerIDNoticeShownKey = "developerIDNoticeShown"
    static let accountPromptCloudKey = "accountPromptCloud"   // 跳舊用戶彈窗（或走完引導）時拾音雲端開放了沒（R136.8）
    static let autoSummarizeKey = "autoSummarize"
    static let compressAudioKey = "compressAudio"
    static let localAudioDaysKey = "localAudioDays"   // 雲端有一份的錄音，本機只留最近幾天（R152、design §127）；0 是關
    static let diarizeKey = "diarize"
    static let diarizationModelKey = "diarizationModel"
    static let splitChannelsKey = "splitChannels"
    static let echoCancellationKey = "echoCancellation"
    static let correctTranscriptKey = "correctTranscript"
    static let liveTranscriptionKey = "liveTranscription"
    static let liveTranslationKey = "liveTranslation"   // 逐字稿翻譯成介面語言（錄音中、會議頁、匯出，design §106.2、R132.1），預設關
    static let liveTranslationAskedKey = "liveTranslationAsked"   // 第一次錄外語會議時問過了沒（R132.6）
    static let translationDisplayKey = "translationDisplay"   // 翻譯在上／原文在上／只看翻譯（R132.3）
    static let recordingSideWidthKey = "recordingSideWidth"   // 錄音畫面右欄「我的筆記｜提問」的寬度（點數，R154.7、design §129.1）
    static let subtitleWindowKey = "subtitleWindow"   // 字幕視窗開著（R132.7）
    static let subtitleFontSizeKey = "subtitleFontSize"
    static let autoDetectLanguageKey = "autoDetectLanguage"
    static let recordSourceKey = "recordSource"          // mic / system / both
    static let inputDeviceKey = "inputDeviceUID"
    static let defaultTemplateKey = "defaultTemplate"
    static let globalHotKeyKey = "globalHotKey"
    static let transcriptionEngineKey = "transcriptionEngine"   // breeze / qwen / system（沒有值 = breeze，design §32.6）
    static let modelSourceKey = "modelDownloadSource"   // huggingface / hf-mirror（沒有值 = huggingface，design §132.1）
    static let defaultMeetingLanguageKey = "defaultMeetingLanguage"   // zh / en / ja
    static let voiceprintsKey = "voiceprints"
    static let meetingDetectionKey = "meetingDetection"
    static let bookmarkHotKeyKey = "bookmarkHotKey"
    static let screenshotHotKeyKey = "screenshotHotKey"
    static let subtitleHotKeyKey = "subtitleHotKey"   // 錄音中 ⌃⌥⌘T 打開或收起字幕視窗（R132.7）
    static let micHotKeyKey = "micHotKey"   // 錄音中 ⌃⌥⌘M 暫停或繼續錄麥克風（R116.6）
    static let micPausedAtStartKey = "micPausedAtStart"   // 錄「麥克風＋電腦聲音」時一開始先暫停麥克風（R116.8）
    static let mediaImportConsentKey = "mediaImportConsent"   // 從網址匯入的使用說明同意的版本（R156.3、design §131.2）
    static let mediaImportConsentAtKey = "mediaImportConsentAt"
    static let mediaToolCheckedAtKey = "mediaToolCheckedAt"   // 上次檢查 yt-dlp 新版的時間（design §131.3）
    static let compatibleSendsImagesKey = "compatibleSendsImages"
    static let idleStopKey = "idleStop"
    static let textSizeKey = "contentTextSize"   // 會議內容的文字大小，−1～5，0 是 100%（design §38.5）
    static let askAllDraftKey = "askAllDraft"   // 「問所有會議」打到一半的字（沒有會議 id，放不進 drafts 表，R20.6）
    static let notesViewKey = "notesView"   // 紀錄分頁：list（條列）／mindMap（心智圖，design §42.4）
    static let mcpEnabledKey = "mcpEnabled"   // 讓 AI 工具讀取會議（本地 MCP，design §44.1），預設關
    static let mcpAccessKey = "mcpAccess"     // AI 工具可以做的事：read / edit / delete（沒有值 = read，design §133.1）
    static let chineseScriptKey = "chineseScript"   // 中文的字：traditional／simplified（沒有值 = traditional，design §47.2）
    static let hideFromScreenSharingKey = "hideFromScreenSharing"   // 分享畫面時藏起拾音的視窗，預設關（design §53）
    static let showDockIconKey = "showDockIcon"   // 在 Dock 顯示拾音，預設開；關掉時沒有開著的視窗就只留選單列（design §113）
    static let remindersListKey = "remindersListId"   // 提醒事項裡「拾音」列表的 id（design §52.1）
    static let recordingIslandKey = "recordingIsland"   // 在螢幕上方顯示錄音島，預設開（design §57.2）
    static let liveActivityKey = "liveActivity"   // 用系統的即時動態顯示錄音，預設開（macOS 27.3 以上，design §57.5）
    static let autoStopOnMeetingEndKey = "autoStopOnMeetingEnd"   // 會議結束時倒數後自動停止錄音，預設開（design §69）
    static let transcriptViewKey = "transcriptView"   // 逐字稿：original（原文）／clean（精簡，design §70）
    static let seenSharesKey = "seenShares"            // 看過的「與我分享」：id → 版本（新的、更新過的才通知，design §99.4）
    static let shareNoticeShown = "shareNoticeShown"   // 第一次透過伺服器分享時的說明看過了（R125.3）
    static let emailShareItems = "emailShareItems"     // 「用 email 寄出」上次勾的附件：pdf、docx、shiyin（R125.11）
    static let glossarySuggestionsExpandedKey = "glossarySuggestionsExpanded"   // 詞彙的「建議加入」展開全部（R160.18）
    static let glossarySortKey = "glossarySort"       // 詞彙表的排序：added（加入順序）／recent（最近加入）／alpha（字母順序，design §100.3）
    static let meetingSortKey = "meetingSort"   // 會議列表的排序（design §71）
    static let meetingGroupingKey = "meetingGrouping"   // 會議列表的分組（design §71）
    static let sidebarCollapsedKey = "sidebarCollapsed"   // 側欄收起來的段落（design §75）
    static let sidebarExpandedKey = "sidebarExpanded"   // 側欄在原地展開的資料夾（design §75）
    static let sidebarOrderKey = "sidebarOrder"   // 側欄資料夾拖曳排好的順序（design §77）

    private static var d: UserDefaults { .standard }

    /// 開關類的設定。不能用 `object(forKey:) as? Bool`：啟動參數（`-autoSummarize NO`）讀進來是字串 "NO"，
    /// 轉不成 Bool 會落回預設值；`bool(forKey:)` 認得字串的 YES、NO
    private static func flag(_ key: String, default value: Bool) -> Bool {
        d.object(forKey: key) == nil ? value : d.bool(forKey: key)
    }

    #if DEBUG
    /// shiyinctl llmprovider：只在記憶體換整理工具，不改跟使用者共用的設定（design §19.5）
    nonisolated(unsafe) static var debugProvider: LLMProvider?
    nonisolated(unsafe) static var debugModel: String?
    #endif

    /// 使用者選過的整理工具；沒選過（或不是認得的值）是 nil（R35）
    static var chosenProvider: LLMProvider? { LLMProvider(rawValue: d.string(forKey: providerKey) ?? "") }

    /// 整理工具改用公司、拾音雲端之前的選擇（登出、取消「用拾音雲端整理會議紀錄」時改回去）
    static let previousProviderKey = "accountPreviousProvider"

    /// 要改用公司、拾音雲端整理之前先呼叫：記住現在選的；沒選過的不留之前記的舊值（改回時回到沒選過）
    static func rememberLocalProvider(_ defaults: UserDefaults = .standard) {
        let provider = defaults.string(forKey: providerKey) ?? ""
        guard provider != LLMProvider.enterprise.rawValue else { return }
        if provider.isEmpty { defaults.removeObject(forKey: previousProviderKey) } else { defaults.set(provider, forKey: previousProviderKey) }
    }

    /// 登出、公司不提供整理了，要存成什麼（nil 是清掉，等於沒選過）。saved、previous 是存著的值。
    /// 原本是「不整理」的改回「不整理」（R177.5）：清掉的話，有 claude、codex 的電腦會自動把逐字稿送出去。別的照舊清掉（R49.5）
    static func providerAfterServer(saved: String?, previous: String?) -> String? {
        guard saved == LLMProvider.enterprise.rawValue else { return saved }
        return previous == LLMProvider.none.rawValue ? previous : nil
    }

    /// 沒選過時自動用這台 Mac 上有的 CLI（先 claude、再 codex、最後 agy），都沒有就先不整理（R35.1、R121.3、design §19.6）。
    /// 每次都重新找：之後裝了 CLI 就自動用上
    static var detectedProvider: LLMProvider {
        if Paths.findTool("claude") != nil { return .claude }
        if Paths.findTool("codex") != nil { return .codex }
        if Paths.findTool("agy") != nil { return .antigravity }
        return .none
    }

    static var provider: LLMProvider {
        #if DEBUG
        if let debugProvider { return debugProvider }
        #endif
        return chosenProvider ?? detectedProvider
    }

    /// 還沒選過整理工具、也找不到 CLI：介面說「還沒設定整理工具」，不說「不整理」（R35.2）
    static var needsProviderSetup: Bool {
        #if DEBUG
        if debugProvider != nil { return false }
        #endif
        return chosenProvider == nil && provider == .none
    }
    static var model: String {
        #if DEBUG
        if let debugModel { return debugModel }
        #endif
        return d.string(forKey: provider.modelKey) ?? ""
    }
    static var autoSummarize: Bool { flag(autoSummarizeKey, default: true) }
    static var mcpEnabled: Bool { flag(mcpEnabledKey, default: false) }
    static var mcpAccess: MCPAccess { MCPAccess(setting: d.string(forKey: mcpAccessKey)) }
    static var compressAudio: Bool { flag(compressAudioKey, default: true) }
    /// 本機只留最近幾天的錄音（R152）：7、30、90；0 是關（預設）
    static var localAudioDays: Int { max(0, d.integer(forKey: localAudioDaysKey)) }
    static var diarize: Bool { flag(diarizeKey, default: true) }
    /// 說話者辨識的模型（design §61.2、R87）：standard（預設）、nemotron；不認得的值當 standard
    static var diarizationModel: Diarizer.Model { Diarizer.Model(rawValue: d.string(forKey: diarizationModelKey) ?? "") ?? .standard }
    /// 線上會議的麥克風、電腦聲音分開轉錄（design §17.3）；還在評估，設定裡沒有開關，測試時用 defaults 打開
    static var splitChannels: Bool { flag(splitChannelsKey, default: false) }
    /// 錄「麥克風＋電腦聲音」的會議，轉錄前消除喇叭的回音（design §97、R123）
    static var echoCancellation: Bool { flag(echoCancellationKey, default: true) }
    /// 轉錄完先找出可能聽錯的字（design §17.4）；評估後預設開啟（§17.6）
    static var correctTranscript: Bool { flag(correctTranscriptKey, default: true) }
    static var liveTranscription: Bool { flag(liveTranscriptionKey, default: true) }
    static var liveTranslation: Bool { flag(liveTranslationKey, default: false) }
    static func setLiveTranslation(_ on: Bool) {
        d.set(on, forKey: liveTranslationKey)
        d.set(true, forKey: liveTranslationAskedKey)
    }
    static var liveTranslationAsked: Bool { flag(liveTranslationAskedKey, default: false) }
    static var translationDisplay: TranslationDisplay { d.string(forKey: translationDisplayKey).flatMap(TranslationDisplay.init) ?? .translationFirst }
    static var subtitleWindow: Bool { flag(subtitleWindowKey, default: false) }
    static var subtitleFontSize: Double { d.object(forKey: subtitleFontSizeKey) == nil ? 22 : min(40, max(16, d.double(forKey: subtitleFontSizeKey))) }
    /// 錄音開始後自動偵測主要語言（design §18.8、R16）
    static var autoDetectLanguage: Bool { flag(autoDetectLanguageKey, default: true) }
    static var recordSource: String { d.string(forKey: recordSourceKey) ?? "mic" }
    static var inputDeviceUID: String { d.string(forKey: inputDeviceKey) ?? "" }
    static var defaultTemplate: String { d.string(forKey: defaultTemplateKey) ?? "general" }
    static var globalHotKey: Bool { flag(globalHotKeyKey, default: true) }
    /// 記住說話者的聲音，之後的會議自動帶入名字（design §21.4、R19.3）
    static var voiceprints: Bool { flag(voiceprintsKey, default: true) }
    /// 在螢幕上方顯示錄音島（design §57、R81.8）
    static var recordingIsland: Bool { flag(recordingIslandKey, default: true) }
    /// 用系統的即時動態顯示錄音（macOS 27.3 以上，design §57.5、R81.13.6）
    static var liveActivity: Bool { flag(liveActivityKey, default: true) }
    static var autoStopOnMeetingEnd: Bool { flag(autoStopOnMeetingEndKey, default: true) }
    /// 會議結束後倒數幾秒自動停止（R95）；DEBUG 可以用 -meetingEndCountdownSeconds 改短
    static var meetingEndCountdown: Int {
        #if DEBUG
        let seconds = UserDefaults.standard.integer(forKey: "meetingEndCountdownSeconds")
        if seconds > 0 { return seconds }
        #endif
        return 60
    }
    /// 分享畫面時藏起拾音的視窗（design §53、R77）
    static var hideFromScreenSharing: Bool { flag(hideFromScreenSharingKey, default: false) }
    /// 在 Dock 顯示拾音（design §113、R141）
    static var showDockIcon: Bool { flag(showDockIconKey, default: true) }
    /// 錄音中按 ⌃⌥⌘B 標記重點（design §21.10、R19.5）
    static var bookmarkHotKey: Bool { flag(bookmarkHotKeyKey, default: true) }
    /// 錄音中按 ⌃⌥⌘S 截圖（R109.1、design §83.2）
    static var screenshotHotKey: Bool { flag(screenshotHotKeyKey, default: true) }
    static var subtitleHotKey: Bool { flag(subtitleHotKeyKey, default: true) }
    static var micHotKey: Bool { flag(micHotKeyKey, default: true) }
    static var micPausedAtStart: Bool { flag(micPausedAtStartKey, default: false) }
    /// 從網址匯入：同意了現在這一版的使用說明才能用（R156.3）
    static var mediaImportConsented: Bool { d.integer(forKey: mediaImportConsentKey) >= MediaImport.consentVersion }
    static var mediaImportConsentDate: Date? { d.object(forKey: mediaImportConsentAtKey) as? Date }
    static func setMediaImportConsent(_ agreed: Bool) {
        if agreed {
            d.set(MediaImport.consentVersion, forKey: mediaImportConsentKey)
            d.set(Date(), forKey: mediaImportConsentAtKey)
        } else {
            d.removeObject(forKey: mediaImportConsentKey)
            d.removeObject(forKey: mediaImportConsentAtKey)
        }
    }
    /// OpenAI 相容 API 整理時附上會議中的畫面（design §83.5），預設關
    static var compatibleSendsImages: Bool { flag(compatibleSendsImagesKey, default: false) }
    /// 很久沒人說話時提醒，30 分鐘後自動停止（design §35、R48.5）
    static var idleStop: Bool { flag(idleStopKey, default: true) }
    /// 正式轉錄用 macOS 內建辨識（design §6.2.1）
    static var useSystemTranscriber: Bool { d.string(forKey: transcriptionEngineKey) == "system" }
    /// 正式轉錄引擎（design §32.6）：breeze（聯發科）、qwen（阿里巴巴）、system、server
    static var transcriptionEngine: String { transcriptionEngine(stored: d.string(forKey: transcriptionEngineKey), chineseScript: chineseScript) }
    /// 送伺服器轉錄時的引擎偏好（design §36.2、§138.1，雲端照它用 Qwen3-ASR）：用伺服器轉錄時存的是 server，看改用伺服器之前記的本機引擎
    static var serverEnginePreference: String? {
        serverEngine(stored: d.string(forKey: transcriptionEngineKey), localEngine: d.string(forKey: "accountLocalEngine"), chineseScript: chineseScript)  // l10n-skip
    }
    /// 沒記的照「中文的字」的預設；是 Qwen3-ASR 才帶（其他照伺服器的預設）
    static func serverEngine(stored: String?, localEngine: String?, chineseScript: String) -> String? {
        transcriptionEngine(stored: stored == "server" ? localEngine : stored, chineseScript: chineseScript) == "qwen" ? "qwen" : nil  // l10n-skip
    }
    /// 沒選過、不認得的值照「中文的字」（design §138.1、D265）：簡體的用 Qwen3-ASR（大陸口音比 Breeze 準），其他用 Breeze
    static func transcriptionEngine(stored: String?, chineseScript: String) -> String {
        if let stored, ["breeze", "qwen", "system", "server"].contains(stored) { return stored }
        return chineseScript == "simplified" ? "qwen" : "breeze"  // l10n-skip
    }
    /// 模型的下載來源（design §132.1、R157）：沒有值、不認得的值都是官方的 Hugging Face
    static var modelSource: ModelSource { ModelSource(setting: d.string(forKey: modelSourceKey)) }
    /// 正式轉錄用企業伺服器（design §36.3、R50.1）：選了而且登入過（登入失效也算，工作停著等重新登入）；公司關掉伺服器轉錄時照本機（R50.9）
    @MainActor static var usesEnterpriseTranscription: Bool {
        transcriptionEngine == "server" && EnterpriseServer.shared.transcribes
    }
    /// 中文會議用簡體（R71、design §47.2）：設定是簡體、會議語言是中文時。轉錄、整理、匯出各自在做的時候看
    static func simplifiedChinese(for language: MeetingLanguage) -> Bool {
        language == .zh && chineseScript == "simplified"
    }
    /// 「中文的字」：沒有選過時簡體介面是 simplified、其他 traditional（R72.5、D157）
    static var chineseScript: String { d.string(forKey: chineseScriptKey) ?? defaultChineseScript }
    static var defaultChineseScript: String { MeetingLanguage.simplifiedInterface ? "simplified" : "traditional" }  // l10n-skip
    /// 中文會議用簡體時轉成簡體，其他原樣
    static func script(_ text: String, for language: MeetingLanguage) -> String {
        simplifiedChinese(for: language) ? ChineseScript.toSimplified(text) : text
    }
    /// 新會議的會議語言（design §16.3）；沒設定時跟著介面語言
    static var defaultMeetingLanguage: MeetingLanguage {
        MeetingLanguage(rawValue: d.string(forKey: defaultMeetingLanguageKey) ?? "") ?? .systemDefault
    }
}
