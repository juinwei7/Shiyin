import AVFoundation
import Foundation
import Observation
import os

let log = Logger(subsystem: "com.weiwei.shiyin", category: "app")

/// 設定（UserDefaults）。介面用 @AppStorage 讀寫同樣的 key。
enum AppSettings {
    static let providerKey = "llmProvider"
    /// 舊用戶的「帳號」彈窗跳過了（R136.4）
    static let accountPromptShownKey = "accountPromptShown"
    static let accountPromptCloudKey = "accountPromptCloud"   // 跳舊用戶彈窗（或走完引導）時拾音雲端開放了沒（R136.8）
    static let autoSummarizeKey = "autoSummarize"
    static let compressAudioKey = "compressAudio"
    static let diarizeKey = "diarize"
    static let diarizationModelKey = "diarizationModel"
    static let splitChannelsKey = "splitChannels"
    static let echoCancellationKey = "echoCancellation"
    static let correctTranscriptKey = "correctTranscript"
    static let liveTranscriptionKey = "liveTranscription"
    static let liveTranslationKey = "liveTranslation"   // 逐字稿翻譯成介面語言（錄音中、會議頁、匯出，design §106.2、R132.1），預設關
    static let liveTranslationAskedKey = "liveTranslationAsked"   // 第一次錄外語會議時問過了沒（R132.6）
    static let translationDisplayKey = "translationDisplay"   // 翻譯在上／原文在上／只看翻譯（R132.3）
    static let subtitleWindowKey = "subtitleWindow"   // 字幕視窗開著（R132.7）
    static let subtitleFontSizeKey = "subtitleFontSize"
    static let autoDetectLanguageKey = "autoDetectLanguage"
    static let recordSourceKey = "recordSource"          // mic / system / both
    static let inputDeviceKey = "inputDeviceUID"
    static let defaultTemplateKey = "defaultTemplate"
    static let globalHotKeyKey = "globalHotKey"
    static let transcriptionEngineKey = "transcriptionEngine"   // breeze / qwen / system（沒有值 = breeze，design §32.6）
    static let defaultMeetingLanguageKey = "defaultMeetingLanguage"   // zh / en / ja
    static let voiceprintsKey = "voiceprints"
    static let meetingDetectionKey = "meetingDetection"
    static let bookmarkHotKeyKey = "bookmarkHotKey"
    static let screenshotHotKeyKey = "screenshotHotKey"
    static let subtitleHotKeyKey = "subtitleHotKey"   // 錄音中 ⌃⌥⌘T 打開或收起字幕視窗（R132.7）
    static let micHotKeyKey = "micHotKey"   // 錄音中 ⌃⌥⌘M 暫停或繼續錄麥克風（R116.6）
    static let compatibleSendsImagesKey = "compatibleSendsImages"
    static let idleStopKey = "idleStop"
    static let textSizeKey = "contentTextSize"   // 會議內容的文字大小，−1～5，0 是 100%（design §38.5）
    static let notesViewKey = "notesView"   // 紀錄分頁：list（條列）／mindMap（心智圖，design §42.4）
    static let mcpEnabledKey = "mcpEnabled"   // 讓 AI 工具讀取會議（本地 MCP，design §44.1），預設關
    static let chineseScriptKey = "chineseScript"   // 中文的字：traditional／simplified（沒有值 = traditional，design §47.2）
    static let hideFromScreenSharingKey = "hideFromScreenSharing"   // 分享畫面時藏起拾音的視窗，預設關（design §53）
    static let showDockIconKey = "showDockIcon"   // 在 Dock 顯示拾音，預設開；關掉時沒有開著的視窗就只留選單列（design §113）
    static let remindersListKey = "remindersListId"   // 提醒事項裡「拾音」列表的 id（design §52.1）
    static let recordingIslandKey = "recordingIsland"   // 在螢幕上方顯示錄音島，預設開（design §57.2）
    static let autoStopOnMeetingEndKey = "autoStopOnMeetingEnd"   // 會議結束時倒數後自動停止錄音，預設開（design §69）
    static let transcriptViewKey = "transcriptView"   // 逐字稿：original（原文）／clean（精簡，design §70）
    static let seenSharesKey = "seenShares"            // 看過的「與我分享」：id → 版本（新的、更新過的才通知，design §99.4）
    static let shareNoticeShown = "shareNoticeShown"   // 第一次透過伺服器分享時的說明看過了（R125.3）
    static let emailShareItems = "emailShareItems"     // 「用 email 寄出」上次勾的附件：pdf、docx、shiyin（R125.11）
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
    static var compressAudio: Bool { flag(compressAudioKey, default: true) }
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
    /// OpenAI 相容 API 整理時附上會議中的畫面（design §83.5），預設關
    static var compatibleSendsImages: Bool { flag(compatibleSendsImagesKey, default: false) }
    /// 很久沒人說話時提醒，30 分鐘後自動停止（design §35、R48.5）
    static var idleStop: Bool { flag(idleStopKey, default: true) }
    /// 正式轉錄用 macOS 內建辨識（design §6.2.1）
    static var useSystemTranscriber: Bool { d.string(forKey: transcriptionEngineKey) == "system" }
    /// 正式轉錄引擎（design §32.6）：breeze（預設，聯發科）、qwen（阿里巴巴，可選）、system；不認得的值當 breeze
    static var transcriptionEngine: String {
        let value = d.string(forKey: transcriptionEngineKey) ?? ""
        return ["breeze", "qwen", "system", "server"].contains(value) ? value : "breeze"
    }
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

struct RevisePayload: Codable {
    var answers: [ReviewAnswer]
}

/// 整理工作的 payload：draft 是用即時逐字稿整理草稿（design §21.3）；people 是只補上每個人的重點，其他段落不動（design §66）；
/// review 是再找不確定的地方，只加待確認（design §88）
struct SummarizePayload: Codable {
    var draft = false
    var people = false
    var review = false

    init(draft: Bool = false, people: Bool = false, review: Bool = false) { (self.draft, self.people, self.review) = (draft, people, review) }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        draft = (try? c.decode(Bool.self, forKey: .draft)) ?? false
        people = (try? c.decode(Bool.self, forKey: .people)) ?? false
        review = (try? c.decode(Bool.self, forKey: .review)) ?? false
    }

    /// people、review 是 false 時不寫：草稿的 payload 跟以前一字不差
    func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(draft, forKey: .draft)
        if people { try c.encode(true, forKey: .people) }
        if review { try c.encode(true, forKey: .review) }
    }

    private enum CodingKeys: String, CodingKey { case draft, people, review }
}

/// 轉錄工作的 payload（design §35.3）：until 是只轉錄到第幾秒（沒人說話太久而自動停止的錄音）；
/// remoteId 是企業伺服器上還沒拿到結果的工作（design §36.3），app 重開時接著傳、接著等
struct TranscribePayload: Codable {
    var until: Double?
    var remoteId: String?
}

/// 工作佇列：轉錄線、整理線各跑一個迴圈，互不等待（沿用 v2 §4）
@MainActor
@Observable
final class JobRunner {
    struct Running {
        var job: Job
        var startedAt = Date()
        var stage = ""                 // 目前階段，顯示用
        var progress: Double?
        /// 轉錄交給企業伺服器時的狀態：有值就顯示「改在這台電腦轉錄」（R50.3、R50.5）
        var server: ServerNote?
        var provider: LLMProvider?
        @ObservationIgnored var cancelAction: (() -> Void)?

        /// 預估剩餘秒數：已經過時間 ÷ 目前進度
        var remaining: TimeInterval? {
            guard let progress, progress > 0.03 else { return nil }
            let elapsed = Date().timeIntervalSince(startedAt)
            return elapsed / progress - elapsed
        }
    }

    private(set) var running: [JobLane: Running] = [:]
    @ObservationIgnored private let db: AppDatabase
    @ObservationIgnored private var sleepers: [JobLane: Task<Void, Never>] = [:]
    /// 正在結束 app：不再領工作（terminateAll 剛放回排隊的不能被下一圈又領走）
    @ObservationIgnored private var terminating = false
    @ObservationIgnored var onChange: (() -> Void)?
    @ObservationIgnored var onFinished: ((Job, Error?) -> Void)?
    /// 自動放進資料夾了（design §72）：會議 id、資料夾
    @ObservationIgnored var onOrganized: ((Int64, Int64?) -> Void)?
    @ObservationIgnored var onAudioReplaced: ((Int64) -> Void)?
    /// 正式版取代了使用者改過的草稿（design §21.3）
    @ObservationIgnored var onEditedDraftReplaced: ((Int64) -> Void)?
    /// 重新辨識說話者做完（分出幾位）或失敗（design §23.3）
    @ObservationIgnored var onRediarized: ((Int64, Result<Int, Error>) -> Void)?
    /// 再找不確定的地方做完：會議 id、多找到幾題（design §88）
    @ObservationIgnored var onMoreReview: ((Int64, Int) -> Void)?

    /// 使用者按了「改在這台電腦轉錄」的工作（R50.5）：只在記憶體，app 重開後照設定
    @ObservationIgnored private var localJobs: Set<Int64> = []

    init(db: AppDatabase) {
        self.db = db
    }

    /// 這場會議正在等企業伺服器的轉錄改在這台 Mac 轉（R50.5）
    func transcribeLocally(meetingId: Int64) {
        guard let job = running[.transcribe]?.job, job.meetingId == meetingId, let id = job.id else { return }
        localJobs.insert(id)
        log.info("job \(id) switched to local transcription")
    }

    func start() {
        do { try db.requeueRunning() } catch { log.error("requeue failed: \(error.localizedDescription)") }
        for lane in JobLane.allCases {
            Task { await loop(lane) }
        }
    }

    func wake() {
        sleepers.values.forEach { $0.cancel() }
    }

    var isBusy: Bool { !running.isEmpty }

    /// 畫面上顯示的執行中工作：轉錄優先，其次是整理（使用者在等的）；背景的輔助工作（壓縮、校正、猜說話者）不算
    func runningJob(for meetingId: Int64) -> Running? {
        JobLane.allCases.lazy.compactMap { self.running[$0] }
            .first { $0.job.meetingId == meetingId && !$0.job.kind.isAuxiliary }
    }

    func cancel(meetingId: Int64) {
        do {
            let ids = try db.cancelJobs(meetingId)
            for state in running.values where ids.contains(state.job.id ?? -1) {
                state.cancelAction?()
            }
        } catch {
            log.error("cancel failed: \(error.localizedDescription)")
        }
        onChange?()
    }

    /// 結束 app 時：執行中的工作先改回排隊（不算意外結束，design §20.5），再停止，下次開啟會從頭重跑
    func terminateAll() {
        terminating = true
        do { try db.releaseRunning() } catch { log.error("release running jobs failed: \(error.localizedDescription)") }
        running.values.forEach { $0.cancelAction?() }
    }

    private func loop(_ lane: JobLane) async {
        while !Task.isCancelled && !terminating {
            let job: Job?
            // 模型還沒下載好的語言先用 macOS 內建辨識轉錄（design §21.17），模型在背景下載；
            // 日文模型在日文會議第一次要轉錄時才下載（design §18.2）
            if lane == .transcribe && !AppSettings.useSystemTranscriber && !AppSettings.usesEnterpriseTranscription {
                for language in MeetingLanguage.allCases where !ModelStore.hasTranscriptionModel(for: language)
                    && (try? db.hasQueuedTranscribe(language: language)) == true {
                    AppModel.shared.models.autoStartTranscription(for: language)
                }
            }
            do { job = try db.claimNext(lane: lane) } catch {
                log.error("claim failed: \(error.localizedDescription)")
                job = nil
            }
            if let job {
                await execute(job, lane: lane)
                continue
            }
            let sleeper = Task<Void, Never> { try? await Task.sleep(for: .seconds(2)) }
            sleepers[lane] = sleeper
            await sleeper.value
            sleepers[lane] = nil
        }
    }

    private func execute(_ job: Job, lane: JobLane) async {
        running[lane] = Running(job: job)
        let activity = ProcessInfo.processInfo.beginActivity(
            options: [.idleSystemSleepDisabled, .userInitiated], reason: String(localized: "拾音正在轉錄或整理會議紀錄"))
        onChange?()
        log.info("job \(job.id ?? 0) \(job.kind.rawValue) started")
        var failure: Error?
        var notify = true
        do {
            switch job.kind {
            case .transcribe: try await transcribe(job, lane: lane)
            case .summarize:
                let payload = (try? JSONDecoder().decode(SummarizePayload.self, from: Data((job.payload ?? "{}").utf8))) ?? SummarizePayload()
                notify = try await summarize(job, lane: lane, answers: nil, draft: payload.draft, peopleOnly: payload.people, review: payload.review)
            case .revise:
                let payload = try JSONDecoder().decode(RevisePayload.self, from: Data((job.payload ?? "{}").utf8))
                notify = try await summarize(job, lane: lane, answers: payload.answers)
            case .compress: try await compress(job, lane: lane)
            case .correct: await correct(job, lane: lane)
            case .clean: try await clean(job, lane: lane)
            case .nameSpeakers: await nameSpeakers(job, lane: lane)
            case .rediarize: try await rediarize(job, lane: lane)
            }
        } catch {
            failure = error
        }
        ProcessInfo.processInfo.endActivity(activity)
        // 這個工作用的整理工具：跑的這段時間使用者可能已經換了一家，暫停和統計要記在當時用的那家
        let provider = running[lane]?.provider ?? AppSettings.provider
        running[lane] = nil

        let jobId = job.id!
        if (try? db.jobStatus(jobId)) == .running {
            do {
                if let failure {
                    try db.finish(jobId, status: .failed, error: failure.localizedDescription, errorKind: failure.logSummary)
                    log.error("job \(jobId) failed: \(failure.logSummary, privacy: .public)")
                    // 設定問題（沒登入、key 錯誤…）：暫停自動整理，設定改了、登入了、測試成功才再排（R46.3、design §34.4）
                    if job.kind == .summarize || job.kind == .revise, (failure as? LLMError)?.isSetupProblem == true,
                       provider != .none {
                        SummarizerPause.pause(provider, message: failure.localizedDescription)
                        log.info("summarizer paused after setup problem")
                    }
                } else {
                    try db.finish(jobId, status: .done)
                    log.info("job \(jobId) done")
                    if job.kind == .summarize || job.kind == .revise { SummarizerPause.clear() }
                }
                countUsage(job, failure: failure, provider: provider)
            } catch {
                log.error("finish failed: \(error.localizedDescription)")
            }
            // 壓縮、逐字稿校正是背景的輔助工作，不發通知；有草稿時正式版不再發（design §21.3）
            if !job.kind.isAuxiliary && (notify || failure != nil) { onFinished?(job, failure) }
        }
        onChange?()
    }

    private func isStillRunning(_ job: Job) -> Bool { (try? db.jobStatus(job.id!)) == .running }

    /// 進度：整數的百分比變了才設。running 每改一次，讀工作狀態的畫面（側欄每一列、逐字稿、會議頁、選單列）都跟著重算，
    /// 引擎的回呼比 1% 密得多（值真的變了才設，CLAUDE.md 的坑）
    private func setProgress(_ value: Double, lane: JobLane) {
        guard let current = running[lane] else { return }
        if let old = current.progress, Int(old * 100) == Int(value * 100) { return }
        running[lane]?.progress = value
    }

    /// 匿名使用統計（design §30.1）：只算真的跑完的工作（取消的不算）；轉錄成功在 transcribe 裡算（要用到長度）
    private func countUsage(_ job: Job, failure: Error?, provider: LLMProvider) {
        switch (job.kind, failure) {
        case (.transcribe, .some): UsageStats.shared.failed(.transcribe)
        case (.rediarize, .none): UsageStats.shared.rediarized()
        case (.rediarize, .some): UsageStats.shared.failed(.diarize)
        case (.summarize, .none), (.revise, .none): UsageStats.shared.summarized(with: provider)
        case (.summarize, .some(let error)), (.revise, .some(let error)):
            // 種類、整理工具、是不是草稿另外記（R47、design §34.5）
            let draft = job.kind == .summarize
                && ((try? JSONDecoder().decode(SummarizePayload.self, from: Data((job.payload ?? "{}").utf8)))?.draft ?? false)
            UsageStats.shared.summarizeFailed(error, provider: provider, draft: draft)
        default: break
        }
    }

    /// 呼叫整理工具，按「取消」時 CLI 結束子程序、API 取消請求（design §21.14、R20.5）
    private func callLLM<T>(_ lane: JobLane, _ work: @escaping @MainActor (_ onStart: @escaping (Subprocess) -> Void) async throws -> T) async throws -> T {
        var process: Subprocess?
        let task = Task { @MainActor in try await work { process = $0 } }
        running[lane]?.cancelAction = { process?.terminate(); task.cancel() }
        return try await task.value
    }

    /// 自己的詞＋公司的詞（R53.2）：轉錄、猜說話者、校正、整理共用
    private func glossaryTerms() throws -> [String] { CompanyGlossary.merged(try db.glossary().map(\.term)) }

    /// 轉錄用的詞彙表（R124、design §98.3）：跟這場有關的詞排前面，提示放不下的才是不相關的詞。
    /// 要讀之前十幾場的逐字稿、逐詞比對，在背景做；log 不寫詞
    private func transcriptionGlossary(_ meetingId: Int64) async throws -> [String] {
        let terms = try glossaryTerms()
        guard terms.count > 1 else { return terms }
        let db = self.db, started = Date()
        let ranked = try await Task.detached(priority: .userInitiated) {
            GlossaryOrder.rank(terms, try db.glossaryContext(meetingId), groups: try db.glossaryGroups(of: terms))
        }.value
        log.info("transcribe glossary: \(terms.count) terms, \(ranked.related) related, \(Int(Date().timeIntervalSince(started) * 1000)) ms")
        return ranked.terms
    }

    // MARK: 轉錄（design §6）

    private func transcribe(_ job: Job, lane: JobLane) async throws {
        guard let meeting = try db.meeting(job.meetingId) else { return }
        let startedAt = Date()
        let payload = (try? JSONDecoder().decode(TranscribePayload.self, from: Data((job.payload ?? "{}").utf8))) ?? TranscribePayload()
        let glossary = try await transcriptionGlossary(job.meetingId)
        func makePipeline(local: Bool) throws -> TranscriptionPipeline {
            var pipeline = TranscriptionPipeline(options: .current(language: meeting.meetingLanguage,
                                                                    glossary: glossary,
                                                                    channels: meeting.channels, minSpeakers: meeting.minSpeakers, local: local,
                                                                    uploaded: payload.remoteId != nil))
            pipeline.stage = { [weak self] in self?.running[lane]?.stage = $0 }
            pipeline.progress = { [weak self] value in Task { @MainActor in self?.setProgress(value, lane: lane) } }
            pipeline.setCancel = { [weak self] in self?.running[lane]?.cancelAction = $0 }
            pipeline.shouldContinue = { [weak self] in self?.isStillRunning(job) ?? false }
            // 企業伺服器（design §36.3）：記下伺服器上的工作，app 重開時接著傳；等伺服器時畫面可以改在這台 Mac 轉
            pipeline.remoteId = payload.remoteId
            pipeline.onRemoteId = { [weak self] remoteId in
                var updated = payload
                updated.remoteId = remoteId
                if let id = job.id, let data = try? JSONEncoder().encode(updated) {
                    try? self?.db.setJobPayload(id, String(decoding: data, as: UTF8.self))
                }
            }
            pipeline.onServer = { [weak self] note in
                if self?.running[lane]?.server != note { self?.running[lane]?.server = note }
            }
            pipeline.switchToLocal = { [weak self] in job.id.map { self?.localJobs.contains($0) ?? false } ?? false }
            return pipeline
        }
        var pipeline = try makePipeline(local: false)
        if pipeline.options.engine == .system && !AppSettings.useSystemTranscriber {
            log.info("transcription model not ready, using the system recognizer")
        }
        // 沒人說話太久而自動停止的錄音：只轉錄到最後說話後 15 秒，錄音檔不動（design §35.3、R48.3）
        let until = payload.until
        let trimmed = try until.flatMap { try AudioTrim.prefix(of: meeting.audioURL, seconds: $0) }
        defer { if let trimmed { try? FileManager.default.removeItem(at: trimmed.deletingLastPathComponent()) } }
        if let until, trimmed != nil { log.info("transcribing only the first \(Int(until))s (idle auto-stop)") }
        let result: TranscriptionResult
        do {
            guard let value = try await pipeline.run(trimmed ?? meeting.audioURL) else { return }
            result = value
        } catch let switched as ServerTranscriber.SwitchToLocal {
            // 改在這台 Mac 轉（R50.5）：用本機的引擎，模型還沒下載好就先下載、先用 macOS 內建（同 D35）；
            // 連不上太久自動改的（R93）發通知
            running[lane]?.server = nil
            if switched.automatic { AppModel.shared.notifier.serverFallback(meeting: meeting) }
            pipeline = try makePipeline(local: true)
            if !AppSettings.useSystemTranscriber { AppModel.shared.models.autoStartTranscription(for: meeting.meetingLanguage) }
            guard let value = try await pipeline.run(trimmed ?? meeting.audioURL) else { return }
            result = value
        }
        if let id = job.id { localJobs.remove(id) }
        // 最後一段（說話者辨識、短句再確認）跑的時候被取消、會議被丟掉：不存逐字稿、不排後面的整理（每個引擎都經過這裡）
        guard isStillRunning(job) else { return }
        let transcribedWith = result.transcribedWith ?? pipeline.options.transcribedWith
        let (transcribed, speakers, duration) = (result.segments, result.speakers, result.duration)
        // 只轉錄前段時，會議長度維持整個錄音（播放、資訊列用）
        let savedDuration = trimmed != nil ? max(Double(meeting.durationSeconds ?? 0), duration) : duration
        // 中文會議用簡體時，存檔前才轉（design §47.2、D154）
        let simplified = AppSettings.simplifiedChinese(for: meeting.meetingLanguage)
        let segments = transcribed.enumerated().map { i, s in
            Segment(meetingId: job.meetingId, seq: i, start: s.start, end: s.end, text: simplified ? ChineseScript.toSimplified(s.text) : s.text,
                    lowConfidence: s.lowConfidence, speaker: speakers[i], kind: "final", channel: result.channels[i])
        }
        try db.saveTranscript(job.meetingId, segments: segments, duration: Int(savedDuration.rounded()),
                              speakerCount: speakers.compactMap { $0 }.max() ?? 0, voices: result.voices,
                              transcribedWith: transcribedWith)
        // 匿名使用統計（design §30.1）：語音長度、實際花的時間、引擎；說話者辨識跟 pipeline 的條件一樣
        UsageStats.shared.transcribed(seconds: duration, wallSeconds: Date().timeIntervalSince(startedAt),
                                      engine: pipeline.options.engine == .server ? "server" : transcribedWith, language: meeting.meetingLanguage,
                                      imported: meeting.source == "import", diarized: pipeline.options.diarize && duration > 5)
        // 說話者辨識的碰撞率（design §24.3）：可能把人併在一起時，逐字稿分頁會提示
        try db.setSpeakerCheck(job.meetingId, result.diarizationQuality?.mergeRisk)
        // 聲紋比對（design §21.4）：在整理之前，會議紀錄裡就會是名字
        if AppSettings.voiceprints {
            let matched = try db.matchVoiceprints(job.meetingId)
            if matched > 0 { log.info("voiceprints matched \(matched) speakers") }
        }
        // 說話者對到人物之後：照資料夾的條件放（design §72）
        if let filed = try db.autoFile(job.meetingId) { onOrganized?(job.meetingId, filed) }
        if AppSettings.compressAudio && meeting.audioURL.pathExtension.lowercased() == "wav" {
            try db.enqueue(job.meetingId, kind: .compress)
        }
        // 校正在輔助線、整理在整理線，兩個同時開始（design §21.2、R20.1）。
        // 整理工具還沒準備好（沒登入、沒有 key…）就都不排，不會「整理失敗」（R45.4、§34.2）
        let summarizerReady = AppSettings.summarizerReady
        if !summarizerReady { log.info("summarizer not ready, skip auto jobs") }
        if AppSettings.correctTranscript && summarizerReady {
            try db.enqueue(job.meetingId, kind: .correct)
        }
        if AppSettings.autoSummarize && summarizerReady {
            try db.enqueue(job.meetingId, kind: .summarize)
            // 還有預設名稱的說話者就猜名字（design §21.5）：在輔助線、校正後面，不擋整理
            if try db.speakers(job.meetingId).contains(where: { $0.nameSource == "default" }) {
                try db.enqueue(job.meetingId, kind: .nameSpeakers)
            }
        }
        wake()
    }

    // MARK: 重新辨識說話者（design §23.3、R22）

    /// 只重跑說話者辨識，用這場記住的人數；逐字稿文字、校正、重點、會議紀錄都不動
    private func rediarize(_ job: Job, lane: JobLane) async throws {
        guard let meeting = try db.meeting(job.meetingId) else { return }
        do {
            running[lane]?.stage = String(localized: "重新辨識說話者")
            let samples = try await AudioDecoder.decode(meeting.audioURL)
            guard isStillRunning(job) else { return }
            let report: @Sendable (Double) -> Void = { [weak self] value in Task { @MainActor in self?.setProgress(value, lane: lane) } }
            let minSpeakers = meeting.minSpeakers
            let task = Task { try await Diarizer.diarize(samples: samples, minSpeakers: minSpeakers, onProgress: report) }
            running[lane]?.cancelAction = { task.cancel() }
            let output = try await task.value
            guard isStillRunning(job) else { return }

            let segments = try db.segments(job.meetingId)
            let transcribed = segments.map { TranscribedSegment(start: $0.start, end: $0.end, text: $0.text, lowConfidence: $0.lowConfidence) }
            var (speakers, numbering) = Diarizer.assignNumbering(output.turns, to: transcribed)
            // 短句再跟每位說話者比一次（R34、design §6.3.2）；使用者改過的句子下面另外處理，不用查
            let locked = Set(segments.indices.filter { segments[$0].speakerManual })
            if let refined = try? await SpeakerRecheck.refine(transcribed, speakers: speakers, samples: samples, locked: locked) { speakers = refined }
            let source = meeting.channels == "both" ? "mix" : meeting.channels
            var voices: [Int: SpeakerVoice] = [:]
            for (raw, number) in numbering {
                if let embedding = output.voiceprints[raw] {
                    voices[number] = SpeakerVoice(embedding: embedding, seconds: output.speechSeconds[raw] ?? 0, source: source)
                }
            }
            let old = try db.speakers(job.meetingId)
            // 使用者改過說話者的句子（design §24.2）不照新的結果，跟著原本那位說話者對應到的新說話者
            var assigned = speakers
            var inherited = Self.inheritNames(old: old, segments: segments.filter { !$0.speakerManual },
                                              newSpeakers: zip(segments, speakers).filter { !$0.0.speakerManual }.map(\.1))
            let mapping = Self.oldToNew(segments: segments, newSpeakers: speakers)
            var extra: [Int: Int] = [:]
            var next = (speakers.compactMap { $0 }.max() ?? 0) + 1
            for (i, segment) in segments.enumerated() where segment.speakerManual {
                guard let o = segment.speaker else { continue }
                if let n = mapping[o] {
                    assigned[i] = n
                } else {
                    if extra[o] == nil {
                        extra[o] = next
                        // 預設名稱不沿用（編號變了，用新編號的預設名稱）
                        if let speaker = old.first(where: { $0.idx == o }), speaker.nameSource != "default" {
                            inherited[next] = (speaker.name, speaker.nameSource, speaker.personId)
                        }
                        next += 1
                    }
                    assigned[i] = extra[o]
                }
            }
            try db.reassignSpeakers(job.meetingId, segmentSpeakers: zip(segments, assigned).compactMap { s, n in s.id.map { ($0, n) } },
                                    voices: voices, inherited: inherited)
            try db.setSpeakerCheck(job.meetingId, output.quality?.mergeRisk)
            // 沿用使用者取的名字：用新的、比較乾淨的分群重新學聲紋（自動帶入的名字本來就不學）。
            // 使用者說過不要用這個人的聲音（R130.2）：照名字沿用那個選擇，不偷偷學回去（design §104.1）
            let declined = Set(old.filter { !$0.learnVoice }.map { $0.name.lowercased() })
            for (idx, item) in inherited where item.source != "voiceprint" {
                try db.learnVoiceprint(job.meetingId, idx: idx, name: item.name, source: item.source,
                                       learn: !declined.contains(item.name.lowercased()))
            }
            if AppSettings.voiceprints { try db.matchVoiceprints(job.meetingId) }
            if AppSettings.summarizerReady, try db.speakers(job.meetingId).contains(where: { $0.nameSource == "default" }) {
                try db.enqueue(job.meetingId, kind: .nameSpeakers)
            }
            let count = Set(assigned.compactMap { $0 }).count
            log.info("rediarized meeting \(job.meetingId): \(count) speakers, \(inherited.count) names kept")
            onRediarized?(job.meetingId, .success(count))
            wake()
        } catch {
            onRediarized?(job.meetingId, .failure(error))
            throw error
        }
    }

    /// 舊的說話者 → 新的說話者：舊的那位（沒被使用者改過的）段落分到最多的新說話者（design §24.2）
    nonisolated static func oldToNew(segments: [Segment], newSpeakers: [Int?]) -> [Int: Int] {
        var byOld: [Int: [Int: Double]] = [:]
        for (segment, new) in zip(segments, newSpeakers) where !segment.speakerManual {
            guard let new, let o = segment.speaker else { continue }
            byOld[o, default: [:]][new, default: 0] += max(0, segment.end - segment.start)
        }
        return byOld.compactMapValues { $0.max(by: { $0.value < $1.value })?.key }
    }

    /// 名字沿用（design §23.3）：新的說話者 n 的段落（依秒數）有 60% 以上原本是同一位取過名字的 o，
    /// 而且 o 原本的段落分到 n 最多，n 就沿用 o 的名字、名字來源、連到的人
    nonisolated static func inheritNames(old: [SpeakerName], segments: [Segment], newSpeakers: [Int?])
        -> [Int: (name: String, source: String, personId: Int64?)] {
        let named = Dictionary(old.filter { $0.nameSource != "default" }.map { ($0.idx, $0) }, uniquingKeysWith: { a, _ in a })
        var byNew: [Int: [Int: Double]] = [:]   // 新 → 舊 → 秒數
        var byOld: [Int: [Int: Double]] = [:]   // 舊 → 新 → 秒數
        for (segment, new) in zip(segments, newSpeakers) {
            guard let new, let oldSpeaker = segment.speaker else { continue }
            let seconds = max(0, segment.end - segment.start)
            byNew[new, default: [:]][oldSpeaker, default: 0] += seconds
            byOld[oldSpeaker, default: [:]][new, default: 0] += seconds
        }
        var result: [Int: (name: String, source: String, personId: Int64?)] = [:]
        for (new, shares) in byNew {
            let total = shares.values.reduce(0, +)
            guard total > 0, let top = shares.max(by: { $0.value < $1.value }), top.value / total >= 0.6,
                  let speaker = named[top.key],
                  byOld[top.key]?.max(by: { $0.value < $1.value })?.key == new else { continue }
            result[new] = (speaker.name, speaker.nameSource, speaker.personId)
        }
        return result
    }

    // MARK: 猜說話者（design §21.5、R19.2）

    /// 從對話內容猜還沒有名字的說話者，存成建議。輔助功能：失敗只記 log
    private func nameSpeakers(_ job: Job, lane: JobLane) async {
        do {
            guard let meeting = try db.meeting(job.meetingId) else { return }
            let provider = AppSettings.provider
            guard provider != .none else { return }
            let speakers = try db.speakers(job.meetingId)
            let unnamed = speakers.filter { $0.nameSource == "default" }.map(\.idx)
            let segments = try db.segments(job.meetingId)
            guard !unnamed.isEmpty, !segments.isEmpty else { return }
            running[lane]?.provider = provider
            running[lane]?.stage = String(localized: "猜說話者")
            let names = Dictionary(uniqueKeysWithValues: speakers.map { ($0.idx, $0.name) })
            let language = meeting.meetingLanguage
            let context = SpeakerNaming.Context(
                language: language, meetingDate: meeting.meetingDate, title: meeting.title, participants: meeting.participantList,
                knownPeople: try db.peopleNames(), glossary: try glossaryTerms(), unnamed: unnamed,
                speakerName: { names[$0] ?? language.defaultSpeaker($0) },
                segments: segments.map { ($0.start, $0.speaker, $0.text) })
            var suggestions = try await callLLM(lane) { onStart in
                try await SpeakerNaming.suggest(context, provider: provider, model: AppSettings.model, onStart: onStart)
            }
            guard isStillRunning(job) else { return }
            // 中文會議用簡體時，原因、名字轉成簡體（design §47.2）
            if AppSettings.simplifiedChinese(for: language) {
                suggestions = suggestions.map { s in
                    var s = s
                    s.name = ChineseScript.toSimplified(s.name)
                    s.reason = ChineseScript.toSimplified(s.reason)
                    return s
                }
            }
            try db.saveSpeakerSuggestions(job.meetingId, suggestions)
            log.info("speaker names suggested: \(suggestions.count)")
        } catch {
            log.error("speaker naming failed: \(error.logSummary, privacy: .public)")
        }
    }

    // MARK: 逐字稿校正（design §17.4）

    /// 找出可能聽錯的字，存成待確認的建議。這是輔助功能：失敗只記 log，不影響整理會議紀錄
    private func correct(_ job: Job, lane: JobLane) async {
        do {
            guard let meeting = try db.meeting(job.meetingId) else { return }
            let provider = AppSettings.provider
            guard provider != .none else { return }
            let segments = try db.segments(job.meetingId)
            guard !segments.isEmpty else { return }
            running[lane]?.provider = provider
            running[lane]?.stage = String(localized: "檢查可能聽錯的字")
            let language = meeting.meetingLanguage
            let names = Dictionary(uniqueKeysWithValues: try db.speakers(job.meetingId).map { ($0.idx, $0.name) })
            let speakerName = { (idx: Int?) -> String? in
                idx.map { names[$0] ?? language.defaultSpeaker($0) }
            }
            let context = TranscriptCorrection.Context(
                language: language, title: meeting.title, participants: meeting.participantList,
                speakerNames: Array(Set(names.values)).sorted(), glossary: try glossaryTerms(),
                segments: segments.map { ($0.text, speakerName($0.speaker)) })
            let suggestions = try await callLLM(lane) { onStart in
                try await TranscriptCorrection.suggest(
                    context, provider: provider, model: AppSettings.model, onStart: onStart,
                    onProgress: { [weak self] value in self?.setProgress(value, lane: lane) })
            }
            guard isStillRunning(job) else { return }
            // 中文會議用簡體時，建議和原因轉成簡體（原文照逐字稿，已經對過，design §47.2）
            let script = { (text: String) in AppSettings.script(text, for: language) }
            try db.saveCorrections(job.meetingId, suggestions.compactMap { s in
                segments[s.segment].id.map {
                    Correction(meetingId: job.meetingId, segmentId: $0, original: s.original, suggestion: script(s.suggestion), reason: script(s.reason))
                }
            })
        } catch {
            log.error("transcript correction failed: \(error.logSummary, privacy: .public)")
        }
    }

    // MARK: 精簡逐字稿（R96、design §70）

    /// 每一句都存：整理工具改過的用改過的，沒改的存原文（有沒有產生過看有沒有這份）；中文會議用簡體時轉成簡體
    private func clean(_ job: Job, lane: JobLane) async throws {
        guard let meeting = try db.meeting(job.meetingId) else { return }
        let provider = AppSettings.provider
        guard provider != .none else { throw LLMError.notConfigured(String(localized: "還沒設定整理工具，請到設定選擇 Claude、Codex 或 API")) }
        let segments = try db.segments(job.meetingId)
        guard !segments.isEmpty else { return }
        running[lane]?.provider = provider
        running[lane]?.stage = String(localized: "產生精簡版")
        let language = meeting.meetingLanguage
        let names = Dictionary(uniqueKeysWithValues: try db.speakers(job.meetingId).map { ($0.idx, $0.name) })
        let context = TranscriptCleanup.Context(language: language, segments: segments.map { segment in
            (segment.text, segment.speaker.map { names[$0] ?? language.defaultSpeaker($0) })
        })
        let changed = try await callLLM(lane) { onStart in
            try await TranscriptCleanup.clean(context, provider: provider, model: AppSettings.model, onStart: onStart,
                                              onProgress: { [weak self] value in self?.setProgress(value, lane: lane) })
        }
        guard isStillRunning(job) else { return }
        var lines: [Int64: String] = [:]
        for (index, segment) in segments.enumerated() {
            guard let id = segment.id else { continue }
            lines[id] = changed[index].map { AppSettings.script($0, for: language) } ?? segment.text
        }
        try db.saveCleanLines(job.meetingId, lines)
    }

    // MARK: 壓縮（design §6.4）

    private func compress(_ job: Job, lane: JobLane) async throws {
        guard let meeting = try db.meeting(job.meetingId), meeting.hasAudio,
              meeting.audioURL.pathExtension.lowercased() == "wav" else { return }
        let output = Paths.audioDir.appendingPathComponent("\(job.meetingId).m4a")
        try? FileManager.default.removeItem(at: output)
        let source = AVURLAsset(url: meeting.audioURL)
        guard let export = AVAssetExportSession(asset: source, presetName: AVAssetExportPresetAppleM4A)
        else { throw LLMError.failed(String(localized: "無法建立壓縮工作")) }
        running[lane]?.cancelAction = { export.cancelExport() }
        do { try await export.export(to: output, as: .m4a) } catch {
            try? FileManager.default.removeItem(at: output)
            throw error
        }
        // 壓縮的時候工作被取消、會議被永久刪除了：不能留下沒有會議的 m4a（使用者以為錄音已經刪掉）
        guard isStillRunning(job) else {
            try? FileManager.default.removeItem(at: output)
            return
        }
        // 刪掉唯一的原始錄音之前，確認壓好的檔案長度對得上
        let (original, compressed) = (try await source.load(.duration).seconds, try await AVURLAsset(url: output).load(.duration).seconds)
        guard compressed.isFinite, abs(compressed - original) <= max(1, original * 0.01) else {
            try? FileManager.default.removeItem(at: output)
            log.error("compress: length mismatch (\(Int(original))s → \(Int(compressed))s), keeping the original")
            throw LLMError.failed(String(localized: "無法建立壓縮工作"))
        }
        try db.setAudioFile(job.meetingId, output.lastPathComponent)
        do { try FileManager.default.removeItem(at: meeting.audioURL) } catch {
            log.error("compress: could not remove the original recording: \(error.logSummary, privacy: .public)")
        }
        onAudioReplaced?(job.meetingId)
    }

    // MARK: 整理（design §8）

    /// 回傳要不要發通知：草稿沒做（正式逐字稿已經好了）、正式版取代了草稿時不發
    private func summarize(_ job: Job, lane: JobLane, answers: [ReviewAnswer]?, draft: Bool = false, peopleOnly: Bool = false,
                           review: Bool = false) async throws -> Bool {
        guard let meeting = try db.meeting(job.meetingId) else { return false }
        // 草稿（design §21.3）：正式逐字稿已經好了就不做（短的會議轉錄比較快）
        if try draft && !db.segments(job.meetingId).isEmpty { return false }
        let provider = AppSettings.provider
        guard provider != .none else {
            throw LLMError.notConfigured(AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請到設定改成 Claude、Codex 或 API"))
        }
        running[lane]?.provider = provider
        running[lane]?.stage = draft ? String(localized: "整理草稿") : review ? String(localized: "找不確定的地方")
            : answers == nil ? String(localized: "整理") : String(localized: "校稿")
        let segments = try db.segments(job.meetingId, kind: draft ? "live" : "final")
        guard !segments.isEmpty || !meeting.userNotes.isEmpty else { throw LLMError.failed(String(localized: "還沒有逐字稿，請先完成轉錄")) }
        let templates = try db.templates()
        let template = templates.first { $0.id == meeting.templateId } ?? templates.first { $0.id == "general" }
        var definition = template?.definition(for: meeting.meetingLanguage) ?? TemplateDefinition.decode("{}")
        // 只補上每個人的重點（design §66）：範本只要 people，整理完只換掉 people，其他段落不動
        if peopleOnly {
            guard meeting.decodedNotes != nil else { return false }
            definition = TemplateDefinition(description: definition.description, sections: ["people"], custom: [], instruction: definition.instruction)
        }
        // 再找不確定的地方（design §88）：範本不要任何段落，只剩待確認
        if review {
            guard meeting.decodedNotes != nil else { return false }
            definition = TemplateDefinition(description: definition.description, sections: [], custom: [], instruction: definition.instruction)
        }
        let asked = review ? try db.askedReviewQuestions(job.meetingId) : []
        let context = NotesContext(
            meeting: meeting, segments: segments,
            speakers: Dictionary(uniqueKeysWithValues: try db.speakers(job.meetingId).map { ($0.idx, $0.name) }),
            bookmarks: try db.bookmarks(job.meetingId), glossary: try glossaryTerms(),
            template: definition,
            documents: try db.documents(job.meetingId).map(DocumentText.init),
            screens: try db.screens(job.meetingId).map(ScreenText.init))
        let prompt: String
        if let answers {
            guard let notes = meeting.decodedNotes else { return false }
            prompt = NotesPrompt.revise(context, notes: notes, answers: answers)
        } else if review, let notes = meeting.decodedNotes {
            prompt = NotesPrompt.moreReview(context, notes: notes, asked: asked)
        } else {
            prompt = NotesPrompt.summarize(context)
        }
        let system = NotesPrompt.system(meeting.meetingLanguage, documents: !context.documents.isEmpty, screens: !context.screens.isEmpty)
        // 會議中的畫面的圖片本身（design §83.5、D188）：能看圖的整理工具才送，縮圖在背景做
        let screens = context.screens, language = meeting.meetingLanguage
        let images = provider.sendsScreenImages && !screens.isEmpty
            ? await Task.detached(priority: .userInitiated) { ScreenPrompt.images(screens, language: language) }.value : []
        var notes = try await callLLM(lane) { onStart in
            try await LLMClient.generate(provider: provider, model: AppSettings.model, system: system, prompt: prompt, images: images, onStart: onStart)
        }
        guard isStillRunning(job) else { return false }
        // 中文會議用簡體時，整理完才轉（提示詞照舊，design §47.2、D154）
        if AppSettings.simplifiedChinese(for: meeting.meetingLanguage) { notes = notes.simplified() }
        if peopleOnly {
            // 整理的期間紀錄可能被改過：用現在的紀錄，只換掉 people
            guard var current = try db.meeting(job.meetingId)?.decodedNotes else { return false }
            current.people = notes.people
            try db.saveNotes(job.meetingId, notes: current, by: nil, reason: String(localized: "補上每個人的重點"), source: .edit)
            return false
        }
        if review {
            // 去掉空的、問過的（同一題只留一次），接在現在的紀錄後面；其他段落不動
            var seen = Set(asked.map(MeetingNotes.questionKey))
            let found = notes.reviewItems.filter { item in
                let key = MeetingNotes.questionKey(item.question)
                return !key.isEmpty && seen.insert(key).inserted
            }
            if !found.isEmpty, var current = try db.meeting(job.meetingId)?.decodedNotes {
                current.reviewItems += found
                try db.saveNotes(job.meetingId, notes: current, by: nil, reason: String(localized: "再找不確定的地方"), source: .edit)
            }
            onMoreReview?(job.meetingId, found.count)
            return false
        }
        if draft {
            // 整理草稿的期間正式逐字稿好了、或已經有會議紀錄：丟掉草稿
            guard try db.segments(job.meetingId).isEmpty, try db.meeting(job.meetingId)?.notes == nil else { return false }
            try db.saveNotes(job.meetingId, notes: notes, by: provider.rawValue, reason: String(localized: "草稿"), source: .draft, template: template?.id)
            return true
        }
        let hadDraft = try db.meeting(job.meetingId)?.notesDraft ?? 0
        let replacedEdited = try db.saveNotes(job.meetingId, notes: notes, by: provider.rawValue,
                                              reason: answers == nil ? String(localized: "重新整理") : String(localized: "校稿"),
                                              source: answers == nil ? .generated : .revised, template: template?.id)
        if replacedEdited { onEditedDraftReplaced?(job.meetingId) }
        // 整理完有標題了，照資料夾的條件放（design §72）
        if let folder = try db.autoFile(job.meetingId) { onOrganized?(job.meetingId, folder) }
        return answers != nil || hadDraft == 0
    }
}
