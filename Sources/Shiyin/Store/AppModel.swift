import AppKit
import Foundation
import GRDB
import Observation

/// 列表與標題列顯示的狀態
enum MeetingStatus: Equatable {
    case recording
    case queued
    case transcribing(Double?, String)
    case summarizing
    case failed(JobKind, String)
    case cancelled
    case review(Int)
    case done

    var label: String {
        let parts = labelParts
        return parts.percent.map { "\(parts.name) \($0)" } ?? parts.name
    }

    /// 狀態的名稱、後面的百分比（轉錄中才有）。側欄的列分開放：放不下時截名稱、百分比留著
    /// （英文「Transcribing on the enterprise server 10%」在最窄的側欄會把 10% 截掉，design §22.2）
    var labelParts: (name: String, percent: String?) {
        switch self {
        case .recording: return (String(localized: "錄音中"), nil)
        case .queued: return (String(localized: "排隊中"), nil)
        case .transcribing(_, let stage) where stage == ServerTranscriber.waitingStage:
            // 在等企業伺服器（R50.5）：不接「中」、不顯示百分比
            return (stage, nil)
        case .transcribing(let p, let stage):
            let name = stage.isEmpty || stage == String(localized: "轉錄") ? String(localized: "轉錄中") : String(localized: "\(stage)中")
            return (name, p.map { "\(Int($0 * 100))%" })
        case .summarizing: return (String(localized: "整理中"), nil)
        case .failed(let kind, _):
            switch kind {
            case .transcribe: return (String(localized: "轉錄失敗"), nil)
            case .download: return (String(localized: "下載失敗"), nil)
            default: return (String(localized: "整理失敗"), nil)
            }
        case .cancelled: return (String(localized: "已取消"), nil)
        case .review(let n): return (String(localized: "待確認 \(n) 題"), nil)
        case .done: return (String(localized: "完成"), nil)
        }
    }

    var isActive: Bool {
        switch self {
        case .queued, .transcribing, .summarizing, .recording: return true
        default: return false
        }
    }
}

/// 會議頁的三個分頁（R44.1，design §33.1）：紀錄（摘要、決議、待辦、未決問題、議題、自訂段落，頂部一條待確認）、逐字稿（頂部可收合的我的筆記）、提問
enum DetailTab: String, CaseIterable, Identifiable {
    case summary, transcript, ask
    var id: String { rawValue }
    var label: String {
        switch self {
        case .summary: return String(localized: "紀錄")
        case .transcript: return String(localized: "逐字稿")
        case .ask: return String(localized: "提問")
        }
    }

    /// 4.0 以前的分頁名稱（topics、review、notes）當別名：DEBUG 的 tab 指令、舊腳本。回傳分頁，和要不要順便展開待確認、我的筆記
    static func resolve(_ name: String) -> (tab: DetailTab, expandReview: Bool, expandNotes: Bool)? {
        switch name {
        case "topics": return (.summary, false, false)
        case "review": return (.summary, true, false)
        case "notes": return (.transcript, false, true)
        default: return DetailTab(rawValue: name).map { ($0, false, false) }
        }
    }
}

/// 選取中的會議的完整資料
struct MeetingDetail: Equatable {
    var meeting: Meeting
    var segments: [Segment]
    var notes: MeetingNotes?
    var versionCount: Int
    var latestJob: Job?
    var speakers: [Int: String]
    var bookmarks: [Bookmark]
    /// 逐字稿校正建議（design §17.4）
    var corrections: [Correction] = []
    /// 會議的參考文件（design §39.1）和照長度分配後每一份用了多少（§39.3，選單顯示「太長，只用前 N 頁」）
    var documents: [MeetingDocument] = []
    var documentUse: [Int64: DocumentPrompt.Allocated] = [:]
    /// 會議中的畫面（design §83.1），照時間排
    var screens: [MeetingDocument] = []
    /// 麥克風暫停的時段（design §90.2、R116.7）
    var micPauses: [Recorder.MicPause] = []
    /// 逐字稿分頁用的索引，載入時算一次，不要每次畫面更新都重算（design §21.12）：
    /// 每段的校正（不含已忽略的）、依開始時間排好的段落
    var correctionsBySegment: [Int64: [Correction]] = [:]
    var timelineStarts: [Double] = []
    var timelineIds: [Int64] = []
    /// 段落 id → 在 segments 裡的位置（找連續的同一位說話者，design §24.3）
    var segmentIndex: [Int64: Int] = [:]
    /// 說話者名字的來源（default / manual / voiceprint / suggestion），聲紋帶入的顯示「自動」（design §21.4）
    var speakerSources: [Int: String] = [:]
    /// AI 猜的名字（design §21.5）、聲紋沒把握的（§21.4、R33）：還是預設名稱的說話者才有
    var speakerSuggestions: [Int: SpeakerNaming.Suggestion] = [:]
    /// 每位說話者最像的幾位認識的人（R33）：「是別人」的選單、待確認的「不是」
    var speakerCandidates: [Int: [String]] = [:]
    /// 精簡逐字稿（R96、design §70）：段落 id → 精簡後的文字；空的是還沒產生。最後一次產生失敗的原因
    var cleanLines: [Int64: String] = [:]
    var cleanFailure: String?
    /// 「我」是哪一位說話者（design §58.2）
    var selfIdx: Int?
    /// 每位說話者的聲音能不能拿來認人（說話夠長、有聲紋）、要不要拿來認人（design §104.3、R130.1）
    var speakerVoice: [Int: SpeakerVoiceState] = [:]
    /// 錄音只在雲端（這台移走了、或等著下載，R152、design §127）
    var audioInCloud = false
    /// 這台還留著舊的錄音、新的還沒下載好（別台剪過，design §117.4）：不能分享、匯出
    var audioOutdated = false

    /// 有錄音可以轉，還沒有正式逐字稿（`segments` 只放正式的，R174、design §146）。錄音只在雲端的也算：按下去先下載
    var missingTranscript: Bool { segments.isEmpty && (audioInCloud || meeting.hasAudio) }
    /// 整理失敗是因為沒有逐字稿、也沒有筆記可以整理（R174.1）：再整理幾次都一樣，「重試」要先轉錄
    var retryTranscribes: Bool {
        latestJob?.kind == .summarize && latestJob?.status == .failed && meeting.userNotes.isEmpty && missingTranscript
    }
    /// 沒有逐字稿的分頁放「開始轉錄」（R174.2）：不在垃圾桶、沒有工作在跑，上面那一條也沒有轉錄的按鈕（轉錄失敗、取消、`retryTranscribes`）
    func offersTranscription(_ status: MeetingStatus) -> Bool {
        guard missingTranscript, !retryTranscribes, meeting.deletedAt == nil, !status.isActive else { return false }
        switch status {
        case .failed(.transcribe, _), .cancelled: return false
        default: return true
        }
    }

    /// 名字（不分大小寫）是這場哪一位說話者：待辦的負責人放頭像用（design §58.2）
    func speakerIdx(named name: String) -> Int? {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        return speakers.first { $0.value.caseInsensitiveCompare(trimmed) == .orderedSame }?.key
    }
    /// 看以前的某一版會議紀錄時，畫面用的副本（R115.2、design §89）：紀錄換成那一版，不帶待確認的標記、說話者的建議
    func showingNotesVersion(_ notes: MeetingNotes) -> MeetingDetail {
        var copy = self
        copy.notes = notes
        copy.reviewLinks = [:]
        copy.revisingReviewItems = []
        copy.speakerSuggestions = [:]
        return copy
    }

    /// 待確認的題數：會議紀錄的待確認＋說話者的建議（R33.3），不算正在依回答修正的題目（R41.3）
    var reviewCount: Int { (notes?.reviewItems.count ?? 0) - revisingReviewItems.count + speakerSuggestions.count }
    /// 可以復原的說話者調整（合併、改句子）的說明，沒有就是 nil；顯示在改名小視窗和逐字稿右鍵選單（R44.4）
    var speakerUndoLabel: String? = nil
    /// 有上一版會議紀錄可以復原（R44.4）：紀錄分頁的編輯列才顯示「復原上一版」
    var canUndoNotes: Bool { versionCount > 0 }
    /// 最後幾分鐘沒人說話、沒有轉錄（design §35.3、R48.3）：自動停止的錄音，錄音比轉錄的範圍長 1 分鐘以上才有
    var untranscribedMinutes: Int? = nil
    /// 待確認的題目對應到哪一條紀錄（R41.1，design §31.1）：載入時算一次，會議紀錄換了就重算（`linkReviewItems`）
    var reviewLinks: [NoteItemRef: [Int]] = [:]
    /// 送去依回答修正、整理工具還沒改好的題號（R41.3、design §31.2；GitHub #32）：題目要等改完才從紀錄移除，
    /// 這段期間待確認條不列、不標記、不算題數；工作失敗或取消就再出現
    var revisingReviewItems: Set<Int> = []
    /// 排隊中、進行中的依回答修正送了哪些題目（`AppDatabase.revisingQuestions`，可能好幾批，GitHub #41）
    var revisingQuestions: Set<String> = []
    /// 正在依回答修正（排隊中或進行中）：這時送出的回答排在後面接著改，不擋（design §31.2、GitHub #41）
    var isRevising: Bool { !revisingQuestions.isEmpty }

    /// 這一條紀錄對到幾題待確認
    func reviewCount(_ ref: NoteItemRef) -> Int { reviewLinks[ref]?.count ?? 0 }

    /// 畫面上的題號：跳過修正中的題目，待確認條和卡片一致
    func reviewNumber(_ index: Int) -> Int { index + 1 - revisingReviewItems.filter { $0 < index }.count }

    /// 會議紀錄或最新的工作換了就重算（載入時、紀錄更新時）
    mutating func linkReviewItems() {
        revisingReviewItems = []
        if !revisingQuestions.isEmpty, let items = notes?.reviewItems {
            revisingReviewItems = Set(items.indices.filter { revisingQuestions.contains(items[$0].question) })
        }
        let hidden = revisingReviewItems
        reviewLinks = (notes?.reviewLinks() ?? [:]).compactMapValues { indexes in
            let shown = indexes.filter { !hidden.contains($0) }
            return shown.isEmpty ? nil : shown
        }
    }

    mutating func loadDocuments(_ rows: [MeetingDocument]) {
        documents = rows
        let allocated = DocumentPrompt.allocate(rows.map(DocumentText.init))
        documentUse = Dictionary(uniqueKeysWithValues: zip(rows, allocated).compactMap { row, use in row.id.map { ($0, use) } })
    }

    mutating func loadSpeakers(_ rows: [SpeakerName]) {
        speakers = Dictionary(uniqueKeysWithValues: rows.map { ($0.idx, $0.name) })
        speakerSources = Dictionary(uniqueKeysWithValues: rows.map { ($0.idx, $0.nameSource) })
        speakerVoice = Dictionary(uniqueKeysWithValues: rows.map {
            ($0.idx, SpeakerVoiceState(learnable: $0.embedding != nil && $0.speechSeconds >= AppDatabase.voiceprintMinimumSeconds, learn: $0.learnVoice))
        })
        speakerSuggestions = Dictionary(uniqueKeysWithValues: rows.compactMap { row in
            guard row.nameSource == "default", let name = row.suggestedName else { return nil }
            return (row.idx, SpeakerNaming.Suggestion(speaker: row.idx, name: name, reason: row.suggestionReason ?? "",
                                                      time: row.suggestionTime ?? ""))
        })
    }

    mutating func buildIndexes() {
        correctionsBySegment = Dictionary(grouping: corrections.filter { $0.status != "rejected" }, by: \.segmentId)
        let ordered = segments.compactMap { s in s.id.map { (start: s.start, id: $0) } }.sorted { $0.start < $1.start }
        timelineStarts = ordered.map(\.start)
        timelineIds = ordered.map(\.id)
        segmentIndex = Dictionary(segments.enumerated().compactMap { i, s in s.id.map { ($0, i) } }, uniquingKeysWith: { a, _ in a })
    }

    /// 跟這段同一位說話者、在逐字稿裡前後連在一起的段落（「這段連續的話是誰說的」，design §24.3）
    func speakerRun(around id: Int64) -> [Int64] {
        guard let i = segmentIndex[id], let speaker = segments[i].speaker else { return [id] }
        var low = i, high = i
        while low > 0, segments[low - 1].speaker == speaker { low -= 1 }
        while high + 1 < segments.count, segments[high + 1].speaker == speaker { high += 1 }
        return segments[low...high].compactMap(\.id)
    }

    /// 說話者可能分得不夠的提示（design §24.5）：自我檢查覺得可能把人併在一起、使用者沒選過人數、沒按過「不用了」
    var showsSpeakerHint: Bool {
        meeting.mayHaveMergedSpeakers && meeting.minSpeakers == nil && !meeting.speakerHintDismissed
            && segments.contains { $0.kind == "final" && $0.channel == nil }
    }

    /// 播放到 time 時的段落：開始時間不晚於 time + 0.05 的最後一段（二分搜尋）
    func segmentId(at time: Double) -> Int64? { segmentId(startingBy: time + 0.05) }

    /// 重點標記落在哪一句（R8.5、design §74）：開始時間不晚於標記時間的最後一段，不加播放用的 0.05 秒。
    /// 「標記重點」存的是那一句的開始時間；在很短的句子前面拆開時，後半句的開頭可能離前半句不到 0.05 秒，加了會算到後半句
    func bookmarkSegmentId(at time: Double) -> Int64? { segmentId(startingBy: time) }

    private func segmentId(startingBy limit: Double) -> Int64? {
        var low = 0, high = timelineStarts.count
        while low < high {
            let mid = (low + high) / 2
            if timelineStarts[mid] <= limit { low = mid + 1 } else { high = mid }
        }
        return low > 0 ? timelineIds[low - 1] : nil
    }

    /// 待確認的校正依「原文 → 建議」分組，處數多的在前；組內依逐字稿的順序（design §21.11、R20.2）
    var correctionGroups: [[Correction]] {
        let pending = corrections.filter { $0.status == "pending" }
        let order = Dictionary(segments.enumerated().compactMap { i, s in s.id.map { ($0, i) } }, uniquingKeysWith: { a, _ in a })
        return Dictionary(grouping: pending) { "\($0.original)\u{1F}\($0.suggestion)" }.values
            .map { $0.sorted { (order[$0.segmentId] ?? 0) < (order[$1.segmentId] ?? 0) } }
            .sorted { $0.count != $1.count ? $0.count > $1.count : (order[$0[0].segmentId] ?? 0) < (order[$1[0].segmentId] ?? 0) }
    }

    func speakerName(_ idx: Int?) -> String? {
        guard let idx else { return nil }
        return speakers[idx] ?? meeting.meetingLanguage.defaultSpeaker(idx)  // l10n-skip
    }
}

@MainActor
@Observable
final class AppModel {
    static let shared = AppModel()

    let db: AppDatabase
    let runner: JobRunner
    let models = ModelStore()
    let player = Player()
    let recorder = Recorder()
    /// 即時逐字稿翻譯（design §106、R132）
    let liveTranslator = LiveTranslator()
    /// 會議頁逐字稿的翻譯（design §106.6、R132.9）：看的那一場
    let transcriptTranslation = TranscriptTranslation()
    let notifier = Notifier()
    let updater = Updater()

    var environment: EnvironmentStatus
    /// 整理工具準備好了沒（design §34.1）：會議頁的提示、失敗橫幅跟著變。只在值真的變了才設（重排整個視窗很貴，§21.12）
    private(set) var summarizerProblem: SummarizerProblem?
    @ObservationIgnored private var summarizerObservers: [NSObjectProtocol] = []
    @ObservationIgnored private var summarizerRefreshedAt = Date.distantPast
    @ObservationIgnored private var summarizerRefreshPending = false
    /// 上一次記「錄音用過」的那場和時間（player.onPlay；design §127）
    @ObservationIgnored private var lastAudioTouch: (id: Int64, at: Date)?
    /// 員工端的資料保留（R142.2）：啟動後 10 秒、之後每 6 小時
    @ObservationIgnored private var retentionTask: Task<Void, Never>?
    var meetings: [MeetingRow] = [] {
        // 資料夾建議只用 id、資料夾、標題：工作換階段（latestJob）、待確認的題數變了不算
        didSet { if !FolderSuggester.sameInputs(oldValue, meetings) { folderSuggestionInputs &+= 1 } }
    }
    var trash: [MeetingRow] = []
    var showTrash = false { didSet { if oldValue != showTrash { selectedMeetings = [] } } }
    var selection: Int64? {
        didSet {
            // 程式換到多選以外的會議（還原、錄音停止後跳到那場）時，多選換成那一場
            if selectedMeetings.count > 1, selection.map({ !selectedMeetings.contains($0) }) ?? true { selectedMeetings = [] }
            if oldValue != selection {
                // 選了會議就不是看「與我分享」的預覽（design §99.4）
                if selection != nil { selectedShared = nil }
                // 重新命名說話者的彈窗是這一場的（R160.2）：換了會議（例如錄音停止後跳到新的那場）就收起來，不會改到別場
                renamingSpeaker = nil
                // 「一起改逐字稿」的建議是那一場的（R163.4）
                if termFix?.meetingId != selection { termFix = nil }
                if helperResult?.meetingId != selection { helperResult = nil }
                reviewExpanded = false
                userNotesExpanded = false
                reviewFinished = []
                viewingNotes = nil
                reloadDetailAfterMouseUp()
            }
        }
    }
    @ObservationIgnored private var pendingDetailReload: Timer?
    #if DEBUG
    /// 驗證用：當成左鍵按著（`mousehold on|off`）
    @ObservationIgnored var debugMouseHeld = false
    /// 驗證用：當成滑過議題帶的第幾段（`topichover <第幾段|off>`，design §87）
    var debugTopicHover: Int?
    #endif

    /// 側欄的列按下去就選取，接著可能是拖曳：按著滑鼠時先不換右邊的會議頁，放開才載入（design §77）。
    /// 長會議載入、重畫要 0.3 秒左右，主執行緒卡住時拖曳會頓一下、拖不太動（2026-11-17 使用者回報）。
    /// 計時器排在一般模式：拖曳中（事件追蹤模式）不會跑，放開後才換
    private func reloadDetailAfterMouseUp() {
        pendingDetailReload?.invalidate()
        pendingDetailReload = nil
        guard leftMouseHeld else { reloadDetail(); return }
        pendingDetailReload = Timer.scheduledTimer(withTimeInterval: 0.05, repeats: true) { [weak self] timer in
            MainActor.assumeIsolated {
                guard let self, !self.leftMouseHeld else { return }
                timer.invalidate()
                self.pendingDetailReload = nil
                self.reloadDetail()
            }
        }
    }

    private var leftMouseHeld: Bool {
        #if DEBUG
        if debugMouseHeld { return true }
        #endif
        return NSEvent.pressedMouseButtons & 1 != 0
    }
    /// 會議列表的多選（R88、design §62）：兩場以上時右邊顯示「已選取 N 場會議」；`selection` 照舊是目前這場
    var selectedMeetings: Set<Int64> = []
    /// 列表綁的選取：選了兩場以上是多選，不然是 `selection`
    var listSelection: Set<Int64> {
        get { selectedMeetings.count > 1 ? selectedMeetings : Set([selection].compactMap { $0 }) }
        set {
            selectedMeetings = newValue
            if newValue.count <= 1 { selection = newValue.first }
        }
    }
    /// ⇧ 點選的起點：上一次（沒按 ⇧）點的那場（design §77）
    @ObservationIgnored var selectionAnchor: Int64?
    /// 選了兩場以上時的那幾場（列表的順序），不然是空的
    var multiSelected: [Int64] {
        selectedMeetings.count > 1 ? filteredMeetings.map(\.id).filter { selectedMeetings.contains($0) } : []
    }
    var detail: MeetingDetail?
    /// 字幕視窗現在開著（R132.7、design §106.5）
    var subtitlesVisible = false
    /// 待確認的回答（design §31.2）：待確認分頁和紀錄旁的就地回答共用；換會議就換一份（`syncReviewDraft`）
    var reviewDraft: ReviewDraft?
    var tab: DetailTab = .summary
    /// 紀錄頂部「還有 N 題待確認」、逐字稿頂部「我的筆記」展開了沒（design §33.1）：只記這次選取期間，換會議就收起
    var reviewExpanded = false
    var userNotesExpanded = false
    /// 這次選取期間送出過待確認的會議（R114.5、design §88）：題目都處理完時紀錄頂部顯示「再找不確定的地方」，換會議就清掉
    var reviewFinished: Set<Int64> = []
    /// 正在看以前的哪一版會議紀錄（R115.2、design §89）：nil 是目前的；換會議、紀錄變了就回到目前的
    var viewingNotes: NotesHistoryEntry?
    /// 正在讀取的參考文件：會議 id → 檔名（design §39.4）
    var readingDocuments: [Int64: [String]] = [:]
    /// 已經有會議紀錄、之後才加入或移除文件的會議（R61.8）：紀錄分頁頂部提示重新整理。只記在記憶體
    var documentsChanged: Set<Int64> = []
    /// 會議中的畫面（design §83）：同上，畫面加入、刪除、改時間後
    var screensChanged: Set<Int64> = []
    /// 正在文字辨識的畫面（文件 id）
    var readingScreens: Set<Int64> = []
    /// 用快捷鍵截圖後，選單列圖示換成相機 1 秒
    var screenFlash = false
    /// 截圖失敗的原因（沒有權限、要重新打開拾音）：錄音畫面的提示列、錄音島顯示；下次截成功就清掉
    var screenshotProblem: ScreenShot.Failure?
    /// 搜尋結果點到的畫面：逐字稿捲過去、亮一下
    var highlightScreen: Int64?
    /// 要改時間的畫面（彈窗）
    var movingScreen: Int64?
    /// 放大（Quick Look）：目前這張、可以 ← → 的全部
    var screenPreview: URL?
    var screenPreviewItems: [URL] = []
    var filter = ""
    /// 列表的排序、分組（R97、design §71）：記住；篩選只記這次，換篩選時取消多選
    var meetingSort = MeetingSort(rawValue: UserDefaults.standard.string(forKey: AppSettings.meetingSortKey) ?? "") ?? .dateDesc {
        didSet { UserDefaults.standard.set(meetingSort.rawValue, forKey: AppSettings.meetingSortKey) }
    }
    var meetingGrouping = MeetingGrouping(rawValue: UserDefaults.standard.string(forKey: AppSettings.meetingGroupingKey) ?? "") ?? .none {
        didSet { UserDefaults.standard.set(meetingGrouping.rawValue, forKey: AppSettings.meetingGroupingKey) }
    }
    var meetingFilter = MeetingFilter() { didSet { if oldValue != meetingFilter { selectedMeetings = [] } } }
    /// 側欄的收合（R101、design §75）：收起來的段落、在原地展開的資料夾；記住
    var sidebarCollapsed = Set(UserDefaults.standard.stringArray(forKey: AppSettings.sidebarCollapsedKey) ?? []) {
        didSet { if oldValue != sidebarCollapsed { UserDefaults.standard.set(sidebarCollapsed.sorted(), forKey: AppSettings.sidebarCollapsedKey) } }
    }
    var sidebarExpanded = Set(UserDefaults.standard.stringArray(forKey: AppSettings.sidebarExpandedKey) ?? []) {
        didSet { if oldValue != sidebarExpanded { UserDefaults.standard.set(sidebarExpanded.sorted(), forKey: AppSettings.sidebarExpandedKey) } }
    }
    /// 資料夾拖曳排好的順序（R103.2、design §77），鍵同 sidebarExpanded
    var sidebarOrder = UserDefaults.standard.stringArray(forKey: AppSettings.sidebarOrderKey) ?? [] {
        didSet { if oldValue != sidebarOrder { UserDefaults.standard.set(sidebarOrder, forKey: AppSettings.sidebarOrderKey) } }
    }
    /// 從 Finder 拖到資料夾上的檔案要匯入到哪個資料夾（R103.3）：逐字稿、封包當下就用，錄音等匯入的對話框按下去才用
    var importFolderOverride: Int64?
    var pendingImportFolder: Int64?
    /// 每場會議連到哪些人物（「有誰參加」篩選），跟人物總覽一起讀
    var meetingPeople: [Int64: Set<Int64>] = [:] { didSet { folderSuggestionInputs &+= 1 } }
    /// 資料夾建議（folderSuggestion）用到的資料（會議清單的 id／資料夾／標題、誰參加、資料夾）變了幾次，和記住的那一次結果。
    /// 會議頁每次重畫都會問，2,000 場時重算一次要 50 毫秒（2026-12-15 量到，design §21.12）。
    /// 版本號要讓畫面觀察：用記住的結果時畫面讀的就只有它，不觀察的話之後會議放進資料夾、資料夾刪掉時提示條不會更新
    /// （2026-12-15 code review）；它只在這幾個屬性的 didSet 改，不在畫面重畫時改。記住的結果在重畫時寫入，不讓畫面觀察
    var folderSuggestionInputs = 0
    @ObservationIgnored var folderSuggestionMemo: (key: FolderSuggestionKey, value: FolderSuggestion?)?
    /// 側欄目前只看的資料夾（id，R118）；nil 是所有會議（R9.2）
    var folderFilter: Int64? {
        didSet { if oldValue != folderFilter { selectedMeetings = [] } }
    }
    /// 資料夾的自動加入條件（R98、design §72）；正在編輯哪個資料夾的條件
    var folderRules: [FolderRule] = []
    /// 所有資料夾（R104：空的也在；R118：其他地方都記 id，名字問 folderName）
    var folderList: [Folder] = [] {
        didSet { if oldValue != folderList { folderTree = FolderTree(folderList); folderSuggestionInputs &+= 1 } }
    }
    /// 資料夾的層次（R153、design §128），跟著 folderList 換；操作在 FolderActions.swift
    private(set) var folderTree = FolderTree()
    var editingFolderRule: Int64?
    /// 共用資料夾（R151、design §126.2）：共用的視窗開著的資料夾；移進共用資料夾、雲端紀錄沒打開或這場不同步時的說明；
    /// 打開雲端紀錄的說明（共用、移進共用資料夾時接 R144.1 的流程，打開後接著做的事）
    var sharingFolder: SharingFolder?
    var sharedMovePrompt: SharedMovePrompt?
    var cloudEnablePrompt: CloudEnablePrompt?
    /// 重新命名的彈窗（R102、design §76）：會議、資料夾、新資料夾、人物、標記都用這一個
    var renameTarget: RenameTarget?
    var glossary: [GlossaryTerm] = []
    /// 詞彙表的群組（design §100、R126）：群組、詞的 id → 群組的 id
    var glossaryGroups: [GlossaryGroup] = []
    var glossaryMemberships: [Int64: [Int64]] = [:]
    /// 設定的詞彙表看哪一組（不記住；DEBUG 的 glossaryfilter 也改這裡）
    var glossaryFilter: GlossaryFilter = .all
    /// 詞彙頁「找或新增」框裡的字、選到的詞（R138.2、R138.4；換頁回來照舊）
    var glossaryQuery = ""
    var glossarySelection: Set<Int64> = []
    var glossarySuggestions: [GlossarySuggestion] = []
    /// 分享會議（design §99.4、R125）：與我分享、側欄選到的那一場、分享視窗開著的會議、會議頁的「已分享給 N 人」、上傳下載的進度
    var sharedWithMe: [EnterpriseShares.SharedItem] = []
    var selectedShared: String?
    var shareTarget: ShareTarget?
    /// 「從網址匯入」的彈窗（R135）：不是 nil 時打開
    var linkImport: LinkImport?
    /// 舊用戶的「帳號」彈窗（R136.4）
    var showAccountSheet = false
    var shareDetails: [Int64: EnterpriseShares.Detail] = [:]
    /// 分享過、但讀不到伺服器上的狀態（連不上）：不能當成還沒分享，再分享一份會把原本那份藏起來（R160.25）
    var unreadShares: Set<Int64> = []
    var shareProgress: Double?
    var shareBusy = false
    /// 正在傳的是哪一場（匯入別人分享的是 nil）：打開別場的分享時不畫它的進度，「取消」才不會取消到別場
    var shareBusyMeeting: Int64?
    /// 分享、更新內容的上傳（分享視窗的「取消」停掉它）
    var shareTask: Task<Void, Never>?
    /// 匯出對話框打開時先選好的項目（分享視窗的「用檔案分享…」選封包）
    var exportInitialItem: ExportItem?
    /// 公司詞彙表（R53）：設定頁顯示、建議的新詞要排除
    var companyGlossary: [String] = CompanyGlossary.terms
    var templates: [TemplateRecord] = []

    /// 全文搜尋（SearchStore；下面三個是它的別名，畫面照原本的名字用）
    @ObservationIgnored let search: SearchStore
    var searchQuery: String {
        get { search.query }
        set { search.query = newValue }
    }
    var searchResults: [SearchHit] { search.results }
    var searchedQuery: String { search.searchedQuery }
    /// 搜尋結果點進來時要高亮的逐字稿段落
    var highlightSegment: Int64?
    /// 逐字稿要進入拆成兩句的模式（design §46.2）：右鍵選單、DEBUG 的 splitmode 設，逐字稿分頁接手後清掉
    var splitRequest: Int64?
    /// 編輯會議的畫面（R107、design §81.5）打開的那場
    var editingMeeting: Int64?
    /// 正在重新命名的說話者（目前這場會議的編號，R160.2、design §135.2）：頁首、「+N」、逐字稿、右鍵都設這個，主視窗打開同一個彈窗
    var renamingSpeaker: Int?
    /// 人物頁的「錄一段我的聲音…」（R160.10）：設定的「轉錄」頁看到就打開錄聲音的彈窗
    var requestEnrollVoice = false
    /// 正在套用編輯、分成兩場、還原的那場（錄音接檔要幾秒）
    var applyingEdit: Int64?
    /// 正在等使用者確認的事（R106、design §80、§120.1）：同時只有一件。各種確認的名字（confirmDeleteFolder、confirmPurge…）
    /// 是它的別名，在 Confirmations.swift
    var confirmation: Confirmation?
    /// 會議頁「用拾音雲端整理」正在確認的那場（R148.2、design §125.1）：確認彈窗由預留位置自己開（要用畫面的登入工作階段）
    var cloudOfferRequest: Int64? {
        // 按了「用拾音雲端整理」（R168.2）：按鈕、shiyinctl cloudoffer 都走這裡
        didSet { if cloudOfferRequest != nil, oldValue == nil { UsageStats.shared.cloudOffer(.tapped) } }
    }
    /// 「用拾音雲端整理」的登入（R148.3）：放在這裡，登入中換了會議、預留位置重建，狀態和登入完要做的事都還在
    @ObservationIgnored let cloudOfferSignIn = AccountSignIn()

    var pendingImport: [URL] = []
    var showImportSheet = false
    var showFileImporter = false
    var showExportSheet = false
    /// 重新辨識說話者的小視窗（design §23.4）和它要處理的會議
    var showRediarizeSheet = false
    var rediarizeMeetingId: Int64?
    /// 匯出對話框要匯出的會議：打開時記下，對話框開著時選取的會議換了也不變（design §20.9、R18.9）
    var exportMeetingId: Int64?
    var queuedCount = 0
    /// 排隊等轉錄的會議 id，照轉錄的順序（design §96.2）
    var transcribeQueue: [Int64] = []
    var errorMessage: String?
    var noticeMessage: String?
    /// 提示往上讓多少：逐字稿選取中下面有一條（design §151），不要疊在一起
    var noticeLift: CGFloat = 0
    /// 正在算從哪一秒開始播（design §152）：再點一次就不要上一次的
    @ObservationIgnored var wordPlayback: Task<Void, Never>?
    /// 背景的輔助工作做完的結果（沒有找到可能聽錯的字、重新辨識說話者分出幾位）：留在會議頁原本顯示「正在…」的那一行，
    /// 按「知道了」才收起（GitHub #67：3 秒的提示一下就不見，以為 AI 沒反應）；換會議、再做一次時收起
    var helperResult: HelperResult?
    /// 手動按「檢查可能聽錯的字」的會議：轉錄完自動跑的檢查沒找到時不留結果（每場都要按「知道了」太吵），照舊用提示
    @ObservationIgnored var manualChecks: Set<Int64> = []
    /// 在紀錄、標題改字之後，建議一起改逐字稿（R163、design §137）；這場會議的提示條讀它（Store/TermFix.swift）
    var termFix: TermFixOffer?
    /// 「一起改…」打開的用詞修正，錯誤寫法、正確寫法帶好
    var replacePrefill: ReplacePrefill?
    /// 目前這場會議的待辦哪些在提醒事項裡：item 鍵 → 完成了沒（design §52.2）
    var reminderStatus: [String: Bool] = [:]
    var addingReminders = false
    /// 第二版留下的 Python 環境、mlx 模型（R10.5）
    var legacyBytes: Int64 = 0
    /// 正在重建搜尋索引（設定頁的按鈕先關掉）
    var rebuildingSearch = false

    // 下面幾樣的操作在別的檔（extension 不能放狀態）
    /// 用全域快捷鍵標記重點後，選單列圖示換成星號 1 秒（design §21.10；RecordingActions.swift）
    var bookmarkFlash = false
    /// 「指定時間…」的彈窗（design §84）：從選單列、「檔案」選單打開時先打開主視窗（RecordingActions.swift）
    var showStopTimerSheet = false
    /// 正在匯入的檔案數，側邊欄下方顯示（design §21.13、R20.4；Importing.swift）
    var importingCount = 0
    /// 偵測線上會議（design §21.7；MeetingDetection.swift）
    @ObservationIgnored let meetingDetector = MeetingDetector()
    /// 偵測到開會、自動開始錄音的倒數（R184、design §153.3）
    @ObservationIgnored var meetingStartTask: Task<Void, Never>?
    var meetingStartDeadline: Date?
    /// 因為會議 app 在開會才開始的那一場：哪個 app、是不是倒數完自己開始的、原本在看哪一場、是不是不到 1 分鐘就結束了（§153.4）
    @ObservationIgnored var meetingAppRecording: (id: Int64, app: MeetingDetector.MeetingApp, automatic: Bool, before: Int64?, brief: Bool)?
    /// 會議結束的倒數（R95）：時間到時還在錄同一場、會議 app 沒有又開始用麥克風，就停止並轉錄
    @ObservationIgnored var meetingEndTask: Task<Void, Never>?
    var meetingEndDeadline: Date?
    /// 按過「繼續錄」的那場（R184.8）
    @ObservationIgnored var meetingEndDeclined: Int64?
    /// 因為會議結束而自動停止的那場（動態的「錄音完成」寫原因，design §123.1）
    @ObservationIgnored var meetingEndStopped: Int64?
    /// 動態（鈴鐺，design §123.4）：打開著、要展開的那一條（點了公告的通知）
    var showActivity = false
    var activityFocus: String?

    @ObservationIgnored var openMainWindow: (() -> Void)?
    @ObservationIgnored var openWindowById: ((String) -> Void)?

    private init() {
        do {
            try Paths.ensureDirectories()
            db = try AppDatabase(path: Paths.database.path, documentsRoot: Paths.documentsDir)
            // migration v14 可能把側欄的鍵換過（定期會議換成資料夾，design §73）：重讀
            sidebarExpanded = Set(UserDefaults.standard.stringArray(forKey: AppSettings.sidebarExpandedKey) ?? [])
            sidebarOrder = UserDefaults.standard.stringArray(forKey: AppSettings.sidebarOrderKey) ?? []
        } catch {
            // 遷移在交易裡進行，失敗時原本的資料不會被改到（N3）；說明清楚後結束，不要直接閃退
            let alert = NSAlert()
            alert.alertStyle = .critical
            alert.messageText = String(localized: "拾音沒辦法開啟資料庫")
            let reason = (error as? DatabaseError)?.message ?? error.localizedDescription
            log.error("open database failed: \(reason, privacy: .public)")
            alert.informativeText = String(localized: "原因：\(reason)\n\n你的資料沒有被改動。升級前的備份在：\(Paths.backupsDir.path)\n請把這個訊息截圖給維護拾音的人。")
            alert.addButton(withTitle: String(localized: "結束拾音"))
            alert.runModal()
            exit(1)
        }
        runner = JobRunner(db: db)
        search = SearchStore(db: db)
        environment = EnvironmentStatus(items: [])
        runner.onChange = { [weak self] in self?.reload() }
        // 拾音要結束了：改到一半的那一條紀錄、打到一半的提問存成草稿（R20.6；待確認、逐字稿各自聽同一個通知）
        _ = NotificationCenter.default.addObserver(forName: .flushDrafts, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.saveNoteItemDraft()
                self?.saveAskDrafts()
            }
        }
        // 服務層不直接找 AppModel（design §119.3）：要別的服務幫忙的事用回呼，在這裡接起來
        runner.onModelNeeded = { [weak self] in self?.models.autoStartTranscription(for: $0) }
        // 錄音中不下載：約 190 MB，會跟線上會議搶網路（下一場再試）
        runner.onDiarizationModelNeeded = { [weak self] in
            guard let self, !recorder.isRecording else { return }
            models.fetchNemotronIfNeeded(for: $0)
        }
        runner.onServerFallback = { [weak self] in self?.notifier.serverFallback(meeting: $0) }
        models.onInstalled = { [weak self] _ in self?.runner.wake() }
        recorder.onLanguageModelNeeded = { [weak self] in self?.models.autoStart(.languageDetection) }
        EnterpriseServer.shared.onServerTranscriptionOff = { [weak self] in self?.setServerTranscription(false) }
        EnterpriseJoin.onJoined = { [weak self] llm in self?.applyEnterpriseDefaults(llm: llm) }
        runner.onFinished = { [weak self] job, error in self?.jobFinished(job, error: error) }
        player.onPlay = { [weak self] in
            guard let self, let id = selection, detail?.meeting.id == id else { return }
            // 一直點時間點時每一下都會來：同一場一小時內記過就不再寫資料庫（只記到哪一天，§127）
            let now = Date()
            if let last = lastAudioTouch, last.id == id, now.timeIntervalSince(last.at) < 3600 { return }
            lastAudioTouch = (id, now)
            try? db.touchAudio(id, now: now)
        }
        runner.onOrganized = { [weak self] id, folder in self?.organized(id, folderId: folder) }
        recorder.onLiveFinished = { [weak self] id, duration in self?.enqueueDraftNotes(meetingId: id, duration: duration) }
        runner.onRediarized = { [weak self] id, result in
            guard let self, self.selection == id else { return }
            if self.helperResult?.meetingId == id { self.helperResult = nil }
            switch result {
            case .success(let count):
                self.helperResult = HelperResult(meetingId: id, text: String(localized: "已重新辨識說話者：分出 \(count) 位。名字請再確認一下；會議紀錄要更新的話，請重新整理會議紀錄。"))
            case .failure(let error):
                if !(error is CancellationError) { self.errorMessage = String(localized: "重新辨識說話者失敗：\(error.localizedDescription)") }
            }
        }
        runner.onCorrected = { [weak self] id, result in
            guard let self else { return }
            let manual = self.manualChecks.remove(id) != nil
            guard self.selection == id else { return }
            if self.helperResult?.meetingId == id { self.helperResult = nil }
            switch result {
            case .success(let count):
                // 找到的話逐字稿上方有一直在的那一條（design §17.4），提示一下就好；沒找到要留著（GitHub #67）
                if count > 0 {
                    self.noticeMessage = String(localized: "找到 \(count) 個可能聽錯的地方，標在逐字稿上")
                } else if manual {
                    self.helperResult = HelperResult(meetingId: id, text: String(localized: "沒有找到可能聽錯的字"))
                } else {
                    self.noticeMessage = String(localized: "沒有找到可能聽錯的字")
                }
            case .failure(let error):
                self.errorMessage = String(localized: "檢查可能聽錯的字失敗：\(error.localizedDescription)")
            }
        }
        runner.onMoreReview = { [weak self] id, count in
            guard let self, self.selection == id else { return }
            if count > 0 {
                self.noticeMessage = String(localized: "多找到 \(count) 個不確定的地方")
                self.reviewExpanded = true
            } else {
                self.noticeMessage = String(localized: "沒有找到其他不確定的地方")
            }
        }
        runner.onEditedDraftReplaced = { [weak self] id in
            guard let self, self.selection == id else { return }
            self.noticeMessage = String(localized: "正式版的會議紀錄好了；你改過的草稿留在版本紀錄裡，按紀錄分頁「編輯」旁的「復原上一版」可以找回")
        }
        runner.onAudioReplaced = { [weak self] id in
            guard let self, self.selection == id else { return }
            // 錄音壓縮成 m4a 後換檔案：接著原本的位置，正在播的繼續播
            self.player.replaceFile { self.reloadDetail(forceAudio: true) }
        }
        recorder.onFinished = { [weak self] result in self?.recordingFinished(result) }
        recorder.onLiveFinal = { [weak self] id, start, end, text in
            guard let self else { return }
            try? self.db.appendLiveSegment(id, start: start, end: end, text: text)
            self.liveTranslator.enqueue(self.recorder.liveLines)
        }
        recorder.onLiveTail = { [weak self] id, text in try? self?.db.setLastLiveSegment(id, text: text) }
        recorder.onLanguageChange = { [weak self] id, language, source in
            guard let self else { return }
            self.perform { try self.db.setLanguage(id, language, source: source) }
            // 換了會議語言（R16）：已經翻好的句子留著
            Task { await self.liveTranslator.start(language: language, enabled: AppSettings.liveTranslation, keepTranslations: true) }
        }
        notifier.onOpen = { [weak self] id in self?.reveal(id) }
        notifier.isRecording = { [weak self] in self?.recorder.isRecording == true }
    }

    private var started = false

    func start() {
        guard !started else { return }
        started = true
        notifier.activate()
        // 與我分享（design §99.4）：啟動、回到前景、每 15 分鐘查一次
        startSharePolling()
        // 動態的公告（design §123.2）：同上
        startActivityPolling()
        // 偵測線上會議、提醒錄音（design §21.7、R19.4）
        meetingDetector.isRecording = { [weak self] in self?.recorder.isRecording ?? false }
        meetingDetector.onPrompt = { [weak self] in self?.showMeetingPrompt($0) }
        meetingDetector.onBrief = { [weak self] in self?.discardBriefRecording($0) }
        notifier.onMeetingAction = { [weak self] action, bundle in self?.handleMeetingAction(action, bundle: bundle) }
        notifier.onIdleAction = { [weak self] action in
            guard let self else { return }
            if action == "stop" { self.recorder.stop() } else if action == "continue" { self.recorder.continueAfterIdle() }
        }
        // 定時停止倒數的通知按鈕（R110.3）
        notifier.onStopTimerAction = { [weak self] action in
            guard let self else { return }
            if action == "stop" { self.recorder.stop() } else if action == "continue" { self.continueAfterStopTimer() }
        }
        meetingDetector.start()
        // 拾音雲端的說法要知道這台裝置有沒有網路（R164.2）
        NetworkStatus.start()
        BuiltinTemplates.seed(db)
        // 本地 MCP 的啟動檔指到目前這份拾音（design §44.3）：搬家、更新後 AI 工具的設定不用動
        if AppSettings.mcpEnabled { _ = try? MCPSetup.installLauncher() }
        // claude、codex 的登入狀態（design §34.1）：沒登入時不自動整理
        Task { await CLILogin.refreshIfStale() }
        // 企業伺服器：公司在後台加了模型、改了設定，不用重新登入（R51.5）
        Task {
            await EnterpriseServer.shared.refreshInfo()
            refreshSummarizerProblem()
        }
        // 雲端紀錄（R144、design §117.3）、iCloud 同步（R147、design §124）：打開了才同步
        CloudRecords.all.forEach { $0.start(model: self) }
        // 公司規定的資料保留（R142.2、design §114.3）
        retentionTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(10))
            while !Task.isCancelled {
                self?.applyDeviceRetention()
                // 本機只留最近的錄音（R152、design §127）：同一個計時
                self?.offloadLocalAudio()
                try? await Task.sleep(for: .seconds(6 * 3600))
            }
        }
        refreshSummarizerProblem()
        // 設定（整理工具、模型、網址）、key、登入狀態、暫停變了就重算
        summarizerObservers.append(NotificationCenter.default.addObserver(forName: .summarizerStateChanged, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { AppModel.shared.refreshSummarizerProblem() }
        })
        summarizerObservers.append(NotificationCenter.default.addObserver(forName: UserDefaults.didChangeNotification, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { AppModel.shared.settingsChanged() }
        })
        summarizerObservers.append(NotificationCenter.default.addObserver(forName: .companyGlossaryChanged, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated {
                AppModel.shared.companyGlossary = CompanyGlossary.terms
                AppModel.shared.reload()
            }
        })
        cleanUpPreviousRun()
        purgeExpiredTrash()
        purgeExpiredEdits()
        recoverRecordings()
        runner.start()
        // AI 工具（本地 MCP）在另一個程序改了資料庫（design §133.4）
        MCPChangeNotice.observe { AppModel.shared.externalChange() }
        models.autoStart(.languageDetection)   // 語言偵測模型很小（60 MB），先下載好
        GlobalHotKey.shared.onPress = { [weak self] key in
            switch key {
            case .record: self?.toggleRecording()
            case .bookmark: self?.bookmarkFromHotKey()
            case .screenshot: self?.captureScreen()
            case .mic: self?.micFromHotKey()
            case .subtitle: self?.toggleSubtitles()
            }
        }
        recorder.onStarted = { [weak self] in
            GlobalHotKey.shared.apply(recording: true)
            self?.recordingStartedTranslation()
            // 一開始先暫停麥克風（R116.8）：提示一次，怕忘了打開
            if self?.recorder.micPaused == true {
                self?.noticeMessage = AppSettings.micHotKey
                    ? String(localized: "麥克風先暫停了：要說話時按麥克風圖示或 \(GlobalHotKey.Key.mic.display) 繼續錄")
                    : String(localized: "麥克風先暫停了：要說話時按麥克風圖示繼續錄")
            }
            // 錄音中提問（design §129.1）：右欄回到「我的筆記」，提問區列這場的問答
            self?.recordingSideTab = .notes
            self?.liveJump = nil
            self?.liveHighlight = nil
            self?.loadLiveQuestions()
        }
        recorder.onVolatileText = { [weak self] text in self?.liveTranslator.noteVolatile(text) }
        recorder.onLevelHint = { [weak self] hint in self?.levelHintAppeared(hint) }
        recorder.microphoneUser = { [weak self] in self?.meetingDetector.microphoneUser() }
        recorder.onMicHint = { [weak self] hint in self?.micHintAppeared(hint) }
        // 忘了停止錄音（design §35、R48）：提醒一出現就送通知（人多半不在電腦前）
        recorder.onIdlePrompt = { [weak self] in
            guard let self, let id = self.recorder.meetingId, !RecordingIsland.isEnabled else { return }
            self.notifier.idlePrompt(meetingId: id)
        }
        // 定時停止的時間到了，開始倒數（R110.3）
        recorder.onStopTimerDue = { [weak self] in self?.showStopTimerPrompt() }
        GlobalHotKey.shared.apply(recording: false)
        updater.scheduleAutomaticChecks(model: self)
        UsageStats.shared.touch()
        UsageStats.shared.scheduleAutomaticSends()
        refreshEnvironment()
        // 第二版留下的資料夾有多大（設定頁才看得到）：幾 GB 的 Python 環境一個檔一個檔算要一陣子，不擋啟動
        Task { [weak self] in
            let bytes = await Task.detached(priority: .utility) { Paths.legacyItems.reduce(0) { $0 + AppModel.directorySize($1) } }.value
            if bytes > 0 { self?.legacyBytes = bytes }
        }
        reload()
    }

    // MARK: 讀取

    private func assign<Value: Equatable>(_ keyPath: ReferenceWritableKeyPath<AppModel, Value>, _ value: Value) {
        if self[keyPath: keyPath] != value { self[keyPath: keyPath] = value }
    }

    /// AI 工具（本地 MCP）在另一個程序改了資料庫（design §133.4）：重新載入（雲端紀錄跟著排同步）；
    /// 正在看的那場被移到垃圾桶了（沒在看垃圾桶）就停止播放、取消選取
    func externalChange() {
        reload()
        if let id = selection, !showTrash, (try? db.meeting(id))?.deletedAt != nil {
            player.unload()
            selection = nil
        }
    }

    func reload() {
        #if DEBUG
        DebugMetrics.bump("reloadList")
        let started = Date()
        defer { DebugMetrics.time("reloadList", since: started) }
        #endif
        // 資料改過了：雲端紀錄 30 秒後、iCloud 5 秒後同步（沒打開時什麼都不做）
        CloudRecords.all.forEach { $0.changed() }
        do {
            // 值真的變了才設（@Observable 設了就通知，不比較）：工作佇列每換一個階段都會來重讀，
            // 大部分時候清單、詞彙、範本都沒變，設了會讓側欄和每一列白白重算（design §118.1）
            assign(\.meetings, try db.meetingRows())
            assign(\.trash, try db.meetingRows(trash: true))
            assign(\.glossary, try db.glossary())
            assign(\.glossaryGroups, try db.glossaryGroups())
            assign(\.glossaryMemberships, try db.glossaryMemberships())
            // 公司已經有的詞不再建議（R53.3）
            assign(\.glossarySuggestions, try db.glossarySuggestions().filter { !CompanyGlossary.contains($0.term) })
            assign(\.templates, try db.templates())
            assign(\.meetingPeople, try db.meetingPeople())
            // 人物的清單跟著（轉錄完聲紋自動認出人、猜出名字之後側欄「人物」的數字要對）
            assign(\.peopleOverview, try db.peopleOverview())
            assign(\.folderRules, try db.folderRules())
            assign(\.folderList, try db.folders())
            // 一次查完：排隊中的數量、轉錄線的順序（同 claimNext：priority 大的先，再照 id）
            let queued = try db.activeJobs().filter { $0.status == .queued }
            assign(\.queuedCount, queued.count)
            assign(\.transcribeQueue, queued.filter { $0.kind == .transcribe }
                .sorted { $0.priority != $1.priority ? $0.priority > $1.priority : ($0.id ?? 0) < ($1.id ?? 0) }
                .map(\.meetingId))
        } catch {
            errorMessage = error.localizedDescription
        }
        if let selection, !meetings.contains(where: { $0.id == selection }), !trash.contains(where: { $0.id == selection }) {
            self.selection = nil
        }
        // 看的資料夾被刪掉、合併掉了：回到所有會議
        if let folderFilter, !folderList.contains(where: { $0.id == folderFilter }) { self.folderFilter = nil }
        reloadDetail()
    }

    /// 這場會議是用 macOS 內建辨識（模型下載好之前）或 Breeze 轉的，現在目前引擎的模型下載好了，可以重新轉錄（design §21.17、§32.6）
    func canUpgradeTranscript(_ meeting: Meeting) -> Bool {
        guard !AppSettings.useSystemTranscriber, !AppSettings.usesEnterpriseTranscription, meeting.hasAudio, meeting.deletedAt == nil,
              models.isInstalled(transcriptionFor: meeting.meetingLanguage) else { return false }
        let older = ModelStore.transcription(for: meeting.meetingLanguage) == .qwen ? ["system", "breeze"] : ["system"]
        return older.contains(meeting.transcribedWith)
    }

    // MARK: 更新（R10.6）

    /// 從選單檢查：結果一定要讓使用者看到
    func checkForUpdatesFromMenu() async {
        await updater.check(userInitiated: true)
        switch updater.state {
        case .upToDate: noticeMessage = String(localized: "已是最新版本（\(Updater.currentVersion)）")
        case .failed(let reason): errorMessage = String(localized: "檢查更新失敗：\(reason)")
        // 準備好、要問、下載中（R169.6）：彈窗和進度都在主視窗
        case .available, .ready, .downloading, .installing: openMainWindow?()
        default: break
        }
    }

    func reloadDetail(forceAudio: Bool = false) {
        #if DEBUG
        DebugMetrics.bump("reloadDetail")
        let started = Date()
        defer { DebugMetrics.time("reloadDetail", since: started) }
        #endif
        func clear() {
            detail = nil
            syncReviewDraft()
            player.unload()
        }
        guard let id = selection else { return clear() }
        // 會議本身、逐字稿讀不到（資料庫忙、解不開）不能當成「沒有」：畫面會變成沒有逐字稿，讓人以為資料不見了而去按重新轉錄
        //（那會真的蓋掉原本的逐字稿和手動的修改）。留著畫面上原本的、說出錯誤；換到別場時讀不到就空白，不顯示上一場
        let meeting: Meeting?, segments: [Segment]
        do {
            meeting = try db.meeting(id)
            segments = meeting == nil ? [] : try db.segments(id)
        } catch {
            log.error("reload detail failed: \(error.logSummary, privacy: .public)")
            errorMessage = error.localizedDescription
            if detail?.meeting.id != id { clear() }
            return
        }
        guard let meeting else { return clear() }
        let previous = detail?.meeting
        let speakerRows = (try? db.speakers(id)) ?? []
        var loaded = MeetingDetail(
            meeting: meeting, segments: segments, notes: meeting.decodedNotes,
            versionCount: (try? db.versionCount(id)) ?? 0, latestJob: try? db.latestJob(id),
            speakers: Dictionary(uniqueKeysWithValues: speakerRows.map { ($0.idx, $0.name) }),
            bookmarks: (try? db.bookmarks(id)) ?? [], corrections: (try? db.corrections(id)) ?? [])
        loaded.loadSpeakers(speakerRows)
        loaded.loadDocuments((try? db.documents(id)) ?? [])
        loaded.screens = (try? db.screens(id)) ?? []
        loaded.micPauses = (try? db.micPauses(id)) ?? []
        loaded.speakerCandidates = (try? db.voiceprintCandidates(id)) ?? [:]
        loaded.cleanLines = TranscriptCleanup.stripEchoes((try? db.cleanLines(id)) ?? [:], segments: segments, names: loaded.speakers,
                                                          language: meeting.meetingLanguage)
        loaded.cleanFailure = ((try? db.lastJob(id, kind: .clean)) ?? nil).flatMap { $0.status == .failed ? ($0.error ?? "") : nil }
        // 「我」（R80）：連到有 enroll 聲紋的那個人的說話者，頭像加一圈青瓷綠（design §58.2）
        if let me = (try? db.enrollment()) ?? nil { loaded.selfIdx = speakerRows.first { $0.personId == me.personId }?.idx }
        loaded.speakerUndoLabel = try? db.speakerUndoLabel(id)
        loaded.audioInCloud = !meeting.hasAudio && (try? db.audioInCloud(id)) == true
        loaded.audioOutdated = meeting.hasAudio && audioOutdated(id)
        if let until = try? db.transcribedUntil(id), let duration = meeting.durationSeconds, Double(duration) - until >= 60 {
            loaded.untranscribedMinutes = Int(((Double(duration) - until) / 60).rounded())
        }
        loaded.buildIndexes()
        loaded.revisingQuestions = (try? db.revisingQuestions(id)) ?? []
        loaded.linkReviewItems()
        // 紀錄變了（整理完、改用某一版、編輯）：回到目前的版本（R115.6）
        if viewingNotes != nil, previous?.id != meeting.id || detail?.notes != loaded.notes { viewingNotes = nil }
        settleNoteItemEdit(in: loaded)
        if previous?.id != meeting.id || previous?.deletedAt != meeting.deletedAt { restoreNoteItemEdit(in: loaded) }
        // 沒變就不設：整份重讀常常只是別場的工作換了階段，設了這一場的每個分頁都要重算
        if detail != loaded { detail = loaded }
        syncReviewDraft()
        if previous?.id != meeting.id { refreshReminderStatus() }
        if forceAudio || previous?.id != meeting.id || previous?.audioFile != meeting.audioFile {
            if meeting.hasAudio { player.load(meeting.audioURL, mixChannels: meeting.channels == "both") } else { player.unload() }
        }
    }

    /// 列表上的會議：資料夾、篩選（垃圾桶不篩選）、排序（R97、design §71）
    var filteredMeetings: [MeetingRow] {
        var source = showTrash ? trash : meetings
        if listShowsOthersOnly { source = source.filter { $0.meeting.folderId == nil } }
        // 看某個資料夾：包含所有子資料夾的會議（R153.3）
        if !showTrash, let folderFilter {
            let scope = folderScope(folderFilter)
            source = source.filter { $0.meeting.folderId.map(scope.contains) == true }
        }
        if !showTrash, meetingFilter.isActive { source = source.filter { matches($0, meetingFilter) } }
        let keyword = filter.trimmingCharacters(in: .whitespaces)
        if !keyword.isEmpty { source = source.filter { $0.meeting.displayTitle.localizedCaseInsensitiveContains(keyword) } }
        return sorted(source)
    }

    func status(_ row: MeetingRow) -> MeetingStatus {
        status(meetingId: row.id, latestJob: row.latestJob, reviewCount: row.reviewCount)
    }

    func status(meetingId: Int64, latestJob: Job?, reviewCount: Int) -> MeetingStatus {
        if recorder.meetingId == meetingId { return .recording }
        if let running = runner.runningJob(for: meetingId) {
            // 從網址匯入的下載同轉錄顯示進度（「下載中 45%」，design §131.5）
            return [.transcribe, .download].contains(running.job.kind) ? .transcribing(running.shownProgress, running.stage) : .summarizing
        }
        if let job = latestJob {
            switch job.status {
            case .queued, .running: return .queued
            case .failed: return .failed(job.kind, job.error ?? "")
            case .cancelled where job.kind == .transcribe || job.kind == .download: return .cancelled
            default: break
            }
        }
        return reviewCount > 0 ? .review(reviewCount) : .done
    }

    var detailStatus: MeetingStatus? {
        guard let detail else { return nil }
        return status(meetingId: detail.meeting.id!, latestJob: detail.latestJob, reviewCount: detail.reviewCount)
    }

    func refreshEnvironment() {
        models.refresh()
        environment = EnvironmentStatus.check(models: models)
        // 登入、登出、換帳號之後：雲端紀錄的狀態重算，打開著就馬上同步一次
        CloudRecords.server.accountChanged()
        // 動態的公告：拿新的伺服器的、拿掉原本那台的（design §123.2）
        ActivityLog.shared.accountChanged()
        sharedAccountChanged()   // 與我分享（design §99.4）
    }

    // MARK: 編輯中的草稿（design §21.15、R20.6）：會議內容，存在資料庫，不放 UserDefaults

    func drafts(_ meetingId: Int64) -> [String: String] { (try? db.drafts(meetingId)) ?? [:] }

    func latestDraft(_ meetingId: Int64, prefix: String) -> (key: String, text: String)? {
        try? db.latestDraft(meetingId, prefix: prefix)
    }

    func saveDraft(_ meetingId: Int64, key: String, text: String) {
        do { try db.setDraft(meetingId, key: key, text: text) } catch { log.error("save draft failed: \(error.localizedDescription)") }
    }

    func deleteDrafts(_ meetingId: Int64, prefix: String) {
        try? db.deleteDrafts(meetingId, prefix: prefix)
    }

    #if DEBUG
    /// shiyinctl editsegment：等於點那一段開始編輯（逐字稿分頁看到就開始）
    var debugEditSegment: Int64?
    /// shiyinctl settingsaction：等於在設定的整理工具頁按「選擇」（pickmodel）或貼上 key 按「儲存 key」（savekey）
    var debugSettingsAction: [String]?
    #endif

    /// 捲到這一段並暫時加底色。先清掉再設，同一段點第二次也會捲過去；幾秒後拿掉底色，不要一直留著
    func flashSegment(_ id: Int64) {
        highlightSegment = nil
        Task { @MainActor in
            highlightSegment = id
            try? await Task.sleep(for: .seconds(6))
            if highlightSegment == id { highlightSegment = nil }
        }
    }

    // MARK: 對會議提問的狀態（design §21.8；流程在 Asking.swift）

    /// 正在問哪裡：一場會議或所有會議
    var asking: AskTarget?
    /// 問所有會議問到哪一步（R133.2、design §107）：想要找什麼、找到幾場正在回答
    var askPhase: AskPhase?
    /// 目前會議的問答紀錄、問所有會議的問答紀錄
    var meetingQuestions: [QuestionRecord] = []
    var allQuestions: [QuestionRecord] = []
    @ObservationIgnored var askTask: Task<Void, Never>?
    @ObservationIgnored var askProcess: Subprocess?
    /// 正在回答的那一題和一半的回答（design §136.4）：只有正在回答的那一塊讀它，出字時清單、錄音畫面不重排
    let askStream = AskStream()
    /// 正在進行的這一次提問（停止時怎麼存）
    @ObservationIgnored var askRun: AskRun?
    /// 回答失敗的那一題（R161.4）：留在畫面上、可以重試；不存進問答紀錄
    var askFailure: AskFailure?
    /// 還沒出字就停止的那一題（R161.3）：輸入框看到是自己的就把問題放回去
    var askRestore: AskRestore?
    #if DEBUG
    /// -debugCaptureClipboard YES 時拷貝不寫進剪貼簿，存在這裡（design §136.7；DEBUG 的拷貝會蓋掉使用者的剪貼簿）
    @ObservationIgnored var debugClipboard: String?
    /// 上一次從哪個字、哪一秒開始播（design §152）
    @ObservationIgnored var debugWordPlay: [String: Double] = [:]
    #endif
    /// 錄音中提問（design §129、R154）：這場錄音中問過的問答（錄音開始、回答回來時才變，錄音畫面的提問區只看這個）
    var liveQuestions: [QuestionRecord] = []
    /// 提問打到一半、還沒送出的字（會議 id；「問所有會議」是 0）：換分頁、換會議、停止錄音再回來都還在。
    /// 不讓畫面觀察（打字時不重畫別的地方）；拾音要結束時存起來（saveAskDrafts），下次打開還在（R20.6）
    @ObservationIgnored var askDrafts: [Int64: String] = [:]

    func askDraft(_ id: Int64) -> String {
        askDrafts[id] ?? (id == 0 ? UserDefaults.standard.string(forKey: AppSettings.askAllDraftKey) : latestDraft(id, prefix: Self.askDraftKey)?.text) ?? ""
    }

    private static let askDraftKey = "ask"

    private func saveAskDrafts() {
        for (id, text) in askDrafts {
            if id != 0 { saveDraft(id, key: Self.askDraftKey, text: text) } else { UserDefaults.standard.set(text.isEmpty ? nil : text, forKey: AppSettings.askAllDraftKey) }
        }
    }
    /// 錄音畫面右欄目前的分頁（我的筆記｜提問）：跟著這場錄音，錄音開始時回到筆記
    var recordingSideTab: RecordingSideTab = .notes
    /// 點了錄音中回答的出處：即時逐字稿捲到的那一句、亮一下的那一句（點的時候才變）
    var liveJump: LiveJump?
    var liveHighlight: UUID?

    // MARK: 認識的人（設定頁，design §21.4）

    var people: [PersonSummary] = []
    /// 側欄是會議還是人物、選了哪個人、人物列表（design §60.2）。不記在設定：每次打開拾音都從會議開始
    var sidebarMode: SidebarMode = .meetings
    var selectedPerson: Int64?
    var peopleOverview: [PersonOverview] = []
    /// 每一種東西都能直接改、刪（R100、design §74）：正在就地改的那一條紀錄（ObjectEdits.swift）
    var noteItemEdit: NoteItemEdit?
    /// 打到一半的字：看以前的版本再回來、切換「條列｜人物」時編輯框會重建，放回去用；「負責的待辦」同一條在好幾張卡片都有框時，在一張打字別張跟著
    var noteItemDraft = ""
    @ObservationIgnored var noteItemSaveTask: Task<Void, Never>?
    @ObservationIgnored let noteItemBoxes = NoteItemBoxes()
    /// 改到一半又去改別條：帶回還沒存的那一條、給焦點
    var noteItemFocusRequest = 0
    /// 人物頁的待辦改了、刪了，或正在改的那一條挪了位置：那一頁重讀
    var personItemsChanged = 0
    /// 右邊現在是哪個人的人物頁（design §60.2）；不是人物頁時 nil
    var openPersonPage: Int64? {
        sidebarMode == .people && !showTrash && searchQuery.trimmingCharacters(in: .whitespaces).isEmpty ? selectedPerson : nil
    }
    var lostNoteDraft: LostNoteDraft?

    func reloadPeople() {
        people = (try? db.peopleSummaries()) ?? []
        reloadPeopleOverview()
    }

    func renamePerson(_ id: Int64, to name: String) {
        perform { try db.renamePerson(id, to: name) }
        reloadPeople()
    }

    /// 「合併到」（人物頁、側欄的選單）：兩個人的聲音、會議併成一個，分不回來，先確認（R160.4）
    func confirmMergePerson(_ id: Int64, into other: PersonOverview) {
        guard let person = peopleOverview.first(where: { $0.id == id }) else { return }
        AppDialog.present(ConfirmRequest(
            id: "mergePerson", title: String(localized: "把「\(person.name)」合併到「\(other.name)」？"),
            message: String(localized: "「\(person.name)」的會議、認得的聲音都改成「\(other.name)」，合併之後分不回來。"),
            confirmTitle: String(localized: "合併")) { [weak self] in
                self?.renamePerson(id, to: other.name)
                self?.selectedPerson = other.id
            }, in: AppDialog.mainWindow)
    }

    func deletePerson(_ id: Int64) {
        perform { try db.deletePerson(id) }
        reloadPeople()
    }

    func deleteAllPeople() {
        perform { try db.deleteAllPeople() }
        reloadPeople()
    }

    func updateUserNotes(_ text: String) {
        guard let id = selection ?? recorder.meetingId else { return }
        perform { try db.updateUserNotes(id, text) }
    }

    /// 筆記編輯器存檔（design §20.4）：畫面上是同一場會議時只更新它的筆記，不整份重新讀取。
    /// 編輯器切分頁後重新出現時，讀到的就是剛存的內容，不會用舊的蓋回去
    func saveUserNotes(_ id: Int64, _ text: String) {
        do {
            try db.updateUserNotes(id, text)
            if detail?.meeting.id == id { detail?.meeting.userNotes = text }
        } catch {
            log.error("save user notes failed: \(error.localizedDescription)")
        }
    }

    func addBookmark(at time: Double, meetingId: Int64? = nil, label: String = "") {
        guard let id = meetingId ?? selection else { return }
        perform(.detail([.bookmarks])) { try db.addBookmark(id, time: time, label: label) }
    }

    func deleteBookmark(_ id: Int64) {
        perform(.detail([.bookmarks])) { try db.deleteBookmark(id) }
    }

    func replace(find: String, with replacement: String, addToGlossary: Bool) -> ReplaceResult? {
        guard let id = selection, !find.isEmpty, find != replacement else { return nil }
        var result: ReplaceResult?
        perform {
            result = try db.replace(id, find: find, with: replacement)
            if addToGlossary { try db.addTerm(replacement) }
        }
        return result
    }

    func addTerm(_ term: String) { perform { try db.addTerm(term) } }
    func dismissGlossarySuggestion(_ term: String) { perform { try db.dismissGlossarySuggestion(term) } }
    func deleteTerm(_ id: Int64) { perform { try db.deleteTerm(id) } }

    /// 新增詞彙（R94.1）：一次貼上好幾個時用換行、逗號、頓號、分號分開，已經有的跳過。
    /// 看著某一組時新加的和已經有的都放進這一組（R126.4）
    func addTerms(_ text: String, group: Int64? = nil) {
        let terms = GlossaryInput.split(text)
        guard !terms.isEmpty else { return }
        var added = 0
        guard perform(.all, { added = try db.addTerms(terms, group: group) }) else { return }
        if let group, let name = glossaryGroupName(group) {
            noticeMessage = added == terms.count ? String(localized: "已加入 \(added) 個詞彙到「\(name)」")
                : String(localized: "已把 \(terms.count) 個詞彙放進「\(name)」，其中 \(added) 個是新加的")
        } else if terms.count == 1 && added == 0 {
            noticeMessage = String(localized: "「\(terms[0])」已經在詞彙表裡了")
        } else if terms.count > 1 {
            noticeMessage = added == terms.count ? String(localized: "已加入 \(added) 個詞彙")
                : String(localized: "已加入 \(added) 個詞彙，\(terms.count - added) 個已經有了")
        }
    }

    // MARK: 詞彙表的群組（design §100.3、R126）

    enum GlossaryFilter: Hashable { case all, ungrouped, group(Int64) }

    func glossaryGroupName(_ id: Int64) -> String? { glossaryGroups.first { $0.id == id }?.name }

    @discardableResult
    func createGlossaryGroup(_ name: String, terms: [Int64] = []) -> Int64? {
        var id: Int64?
        perform {
            id = try db.createGlossaryGroup(name)
            if let id, !terms.isEmpty { try db.setGroup(id, terms: terms, on: true) }
        }
        return id
    }

    /// 改成已經有的名字時合併過去；看著這一組時改看留下的那一組
    @discardableResult
    func renameGlossaryGroup(_ id: Int64, to name: String) -> Int64 {
        var kept = id
        perform { kept = try db.renameGlossaryGroup(id, to: name) }
        if glossaryFilter == .group(id) { glossaryFilter = .group(kept) }
        return kept
    }

    func deleteGlossaryGroup(_ id: Int64) {
        perform { try db.deleteGlossaryGroup(id) }
        if glossaryFilter == .group(id) { glossaryFilter = .all }
    }

    func setGroup(_ id: Int64, terms: [Int64], on: Bool) { perform { try db.setGroup(id, terms: terms, on: on) } }

    /// 詞彙表匯出成文字檔（R117.1、design §91）：只有自己的詞，順序同畫面；看著某一組時只有那一組（R126.4）
    func exportGlossary(to url: URL, terms: [GlossaryTerm]? = nil) {
        let terms = (terms ?? glossary).map(\.term)
        do {
            try GlossaryFile.export(terms).write(to: url, atomically: true, encoding: .utf8)
            noticeMessage = String(localized: "已匯出 \(terms.count) 個詞彙")
        } catch {
            errorMessage = error.localizedDescription
        }
    }

    /// 從文字檔匯入詞彙（R117.2、R117.3）：一律合併，已經有的跳過，不刪原本的；看著某一組時都放進這一組（R126.4）
    func importGlossary(from url: URL, group: Int64? = nil) {
        let data: Data
        do {
            let size = try url.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
            guard size <= GlossaryFile.maxBytes else {
                errorMessage = String(localized: "檔案太大：詞彙表的文字檔通常只有幾 KB")
                return
            }
            data = try Data(contentsOf: url)
        } catch {
            errorMessage = error.localizedDescription
            return
        }
        guard let text = GlossaryFile.decode(data) else {
            errorMessage = String(localized: "讀不懂這個檔案的文字編碼，請另存成 UTF-8 的文字檔再匯入")
            return
        }
        let terms = GlossaryFile.terms(fromFile: text)
        guard !terms.isEmpty else {
            errorMessage = String(localized: "檔案裡沒有詞彙")
            return
        }
        var added = 0
        guard perform(.all, { added = try db.addTerms(terms, group: group) }) else { return }
        if let group, let name = glossaryGroupName(group) {
            noticeMessage = added == terms.count ? String(localized: "已從檔案加入 \(added) 個詞彙到「\(name)」")
                : String(localized: "已從檔案把 \(terms.count) 個詞彙放進「\(name)」，其中 \(added) 個是新加的")
            return
        }
        noticeMessage = added == 0 ? String(localized: "檔案裡的 \(terms.count) 個詞彙都已經在詞彙表裡了")
            : added == terms.count ? String(localized: "已從檔案加入 \(added) 個詞彙")
            : String(localized: "已從檔案加入 \(added) 個詞彙，\(terms.count - added) 個已經有了")
    }

    func deleteTerms(_ ids: [Int64]) { perform { try db.deleteTerms(ids) } }

    func saveTemplate(_ template: TemplateRecord) { perform { try db.saveTemplate(template) } }
    func deleteTemplate(_ id: String) { perform { try db.deleteTemplate(id) } }

    // MARK: 搜尋（R9.1）

    func openSearchHit(_ hit: SearchHit) {
        showTrash = false
        sidebarMode = .meetings
        selection = hit.meetingId
        switch hit.kind {
        case .segment:
            tab = .transcript
            flashSegment(hit.ref)
            if let segment = detail?.segments.first(where: { $0.id == hit.ref }) { player.seek(to: segment.start, play: false) }
        case .notes, .title: tab = .summary
        case .userNotes: tab = .transcript; userNotesExpanded = true
        case .screen:
            // 會議中的畫面（design §83.1）：逐字稿捲到那張、跳到那個時間
            tab = .transcript
            flashScreen(hit.ref)
            if let screen = detail?.screens.first(where: { $0.id == hit.ref }), let at = screen.at { player.seek(to: at, play: false) }
        }
    }

    // MARK: 第二版留下的檔案（R10.5）

    /// 重建搜尋索引（設定「一般」）：整張表重寫，逐字稿多了要好幾秒，在背景做
    func rebuildSearchIndex() {
        guard !rebuildingSearch else { return }
        rebuildingSearch = true
        let db = self.db
        Task {
            defer { rebuildingSearch = false }
            do {
                try await Task.detached(priority: .userInitiated) { try db.rebuildSearchIndex() }.value
                noticeMessage = String(localized: "搜尋索引已重建")
            } catch {
                errorMessage = error.localizedDescription
                log.error("rebuild search index failed: \(error.logSummary, privacy: .public)")
            }
        }
    }

    func deleteLegacyItems() {
        for url in Paths.legacyItems { try? FileManager.default.removeItem(at: url) }
        legacyBytes = 0
        noticeMessage = String(localized: "已刪除第二版的 Python 環境和舊模型")
    }

    nonisolated static func directorySize(_ url: URL) -> Int64 {
        guard let enumerator = FileManager.default.enumerator(at: url, includingPropertiesForKeys: [.totalFileAllocatedSizeKey])
        else { return 0 }
        var total: Int64 = 0
        for case let file as URL in enumerator {
            total += Int64((try? file.resourceValues(forKeys: [.totalFileAllocatedSizeKey]))?.totalFileAllocatedSize ?? 0)
        }
        return total
    }

    // MARK: 內部

    /// 操作完要重讀什麼（design §21.12）：全部（會議列表和目前的會議），或只重讀目前這場會議的某幾樣
    enum ReloadScope {
        case all
        case detail(DetailParts)
        /// 只重讀改到的這幾段（長會議整份重讀要幾十毫秒），以及其他幾樣
        case segments([Int64], DetailParts = [])
    }

    struct DetailParts: OptionSet {
        let rawValue: Int
        static let speakers = DetailParts(rawValue: 1 << 0)
        static let bookmarks = DetailParts(rawValue: 1 << 1)
        static let segments = DetailParts(rawValue: 1 << 2)
        static let corrections = DetailParts(rawValue: 1 << 3)
        static let meeting = DetailParts(rawValue: 1 << 4)   // 會議本身、會議紀錄、版本數
        static let documents = DetailParts(rawValue: 1 << 5)
    }

    /// 做一件會改資料的事、重讀畫面。失敗時顯示錯誤、回傳 false：後面要顯示「已經…」、改選取的呼叫端先看結果，
    /// 不然寫不進去（磁碟滿了）時會同時跳出錯誤和成功的訊息
    @discardableResult
    func perform(_ scope: ReloadScope = .all, _ work: () throws -> Void) -> Bool {
        #if DEBUG
        let started = Date()
        defer { DebugMetrics.recordPerform(Date().timeIntervalSince(started) * 1000) }
        #endif
        var succeeded = true
        do { try work() } catch {
            succeeded = false
            errorMessage = error.localizedDescription
            log.error("perform failed: \(error.logSummary, privacy: .public)")
        }
        switch scope {
        case .all: reload()
        case .detail(let parts): reloadDetail(parts)
        case .segments(let ids, let parts): reloadDetail(parts, segmentIds: ids)
        }
        return succeeded
    }

    /// 只重讀目前這場會議的某幾樣（segmentIds：只換掉這幾段）；目前沒有顯示這場會議時整個重讀
    func reloadDetail(_ parts: DetailParts, segmentIds: [Int64] = []) {
        guard let id = selection, var updated = detail, updated.meeting.id == id else { return reloadDetail() }
        if !segmentIds.isEmpty, let fresh = try? db.segments(ids: segmentIds) {
            let index = Dictionary(updated.segments.enumerated().compactMap { i, s in s.id.map { ($0, i) } }, uniquingKeysWith: { a, _ in a })
            for segment in fresh { if let id = segment.id, let i = index[id] { updated.segments[i] = segment } }
            // 改了文字的句子，精簡版被觸發器刪掉了（R96）：拿掉畫面上的那幾句，回到原文
            if !updated.cleanLines.isEmpty { segmentIds.forEach { updated.cleanLines[$0] = nil } }
        }
        #if DEBUG
        DebugMetrics.bump("reloadDetailParts")
        #endif
        if parts.contains(.speakers) {
            updated.loadSpeakers((try? db.speakers(id)) ?? [])
            updated.speakerCandidates = (try? db.voiceprintCandidates(id)) ?? [:]
            updated.speakerUndoLabel = try? db.speakerUndoLabel(id)
        }
        if parts.contains(.bookmarks) { updated.bookmarks = (try? db.bookmarks(id)) ?? [] }
        if parts.contains(.segments) {
            updated.segments = (try? db.segments(id)) ?? []
            updated.cleanLines = TranscriptCleanup.stripEchoes((try? db.cleanLines(id)) ?? [:], segments: updated.segments, names: updated.speakers,
                                                               language: updated.meeting.meetingLanguage)
        }
        if parts.contains(.corrections) { updated.corrections = (try? db.corrections(id)) ?? [] }
        if parts.contains(.documents) {
            updated.loadDocuments((try? db.documents(id)) ?? [])
            updated.screens = (try? db.screens(id)) ?? []
        }
        if parts.contains(.meeting), let meeting = try? db.meeting(id) {
            updated.meeting = meeting
            updated.notes = meeting.decodedNotes
            updated.versionCount = (try? db.versionCount(id)) ?? 0
            updated.linkReviewItems()
            settleNoteItemEdit(in: updated)
        }
        if !parts.isDisjoint(with: [.segments, .corrections]) || !segmentIds.isEmpty { updated.buildIndexes() }
        detail = updated
        syncReviewDraft()
        // 側欄那一列的「待確認 N 題」算了說話者的建議和紀錄的題目（R33.3），人物的清單看說話者的名字：這兩樣變了要跟著換，
        // 不然套用、略過建議或改名之後，側欄的題數、「有待確認」的篩選、人物都停在舊的，要等別的操作整份重讀
        if !parts.isDisjoint(with: [.speakers, .meeting]) { refreshRow(id) }
        if parts.contains(.speakers) { reloadPeopleOverview() }
    }

    /// 重查清單上的一列換掉（值真的變了才設）
    private func refreshRow(_ id: Int64) {
        guard let row = try? db.meetingRow(id) else { return }
        if let i = meetings.firstIndex(where: { $0.id == id }) {
            if meetings[i] != row { meetings[i] = row }
        } else if let i = trash.firstIndex(where: { $0.id == id }), trash[i] != row {
            trash[i] = row
        }
    }

    /// 待確認的回答跟著目前的會議（design §31.2）：換會議就換一份（舊的先存），題目或說話者的建議變了就同步
    private func syncReviewDraft() {
        guard let detail, let id = detail.meeting.id else {
            reviewDraft?.flush()
            reviewDraft = nil
            return
        }
        if reviewDraft?.meetingId != id {
            reviewDraft?.flush()
            reviewDraft = ReviewDraft(meetingId: id, model: self)
        }
        reviewDraft?.sync(notes: detail.notes, links: detail.reviewLinks, suggestions: detail.speakerSuggestions)
    }

    /// 送出待確認的回答（待確認分頁和就地回答共用，R41.2）：先送整理工具要處理的題目（題目文字可能有說話者的名字，
    /// 改名後會變），失敗時全部留著；再處理說話者的題目（design §27）
    func submitReviewDraft(only indexes: Set<Int>? = nil) {
        guard let draft = reviewDraft, detail?.meeting.id == draft.meetingId else { return }
        if let indexes {
            // 卡片只送這一條對到的題目（R41.2），說話者題目不算，其他題目的回答留著
            let answers = draft.answers.filter { indexes.contains($0.key) }
            let dismissed = draft.dismissed.intersection(indexes)
            // 送出時就重讀了，略過的那一題拿掉、後面的往前移：先記下是哪幾題，不能再照題號清
            let sent = draft.rows(indexes.sorted())
            guard !answers.isEmpty || !dismissed.isEmpty, submitReview(answers: answers, dismissed: dismissed) else { return }
            draft.clear(sent)
            return
        }
        if draft.answeredCount > 0 || !draft.dismissed.isEmpty {
            guard submitReview(answers: draft.answers, dismissed: draft.dismissed) else { return }
        }
        answerSpeakerQuestions(draft.speakerAnswers, skipped: draft.speakerSkipped)
        draft.clear()
    }

    private func jobFinished(_ job: Job, error: Error?) {
        // 重新轉錄完：上次檢查、重新辨識的結果已經不是這份逐字稿的了
        if job.kind == .transcribe, helperResult?.meetingId == job.meetingId { helperResult = nil }
        // 用了雲端的方案（轉錄的分鐘、整理的次數）：設定頁的用量跟著更新（design §109.3）
        if EnterpriseServer.shared.kind == .cloud { Task { await EnterpriseServer.shared.refreshCloudAccount(force: true) } }
        guard let meeting = try? db.meeting(job.meetingId) else { return }
        notifier.jobFinished(job, meeting: meeting, error: error)
    }
}

extension AppModel {
    /// 登入企業伺服器後預設轉錄、整理都用它（R49.3）：設定頁的登入、加入連結共用
    /// 轉錄改用伺服器（公司或雲端）、改回這台電腦（R136.6）：改用伺服器前記住原本的本機引擎，改回時用它。
    /// 引導、彈窗的「轉錄」選單和設定頁的開關共用
    func setServerTranscription(_ on: Bool) {
        let defaults = UserDefaults.standard
        if on {
            Self.rememberLocalEngine(defaults)
            defaults.set("server", forKey: AppSettings.transcriptionEngineKey)
        } else if let local = defaults.string(forKey: "accountLocalEngine"), local != "server" {  // l10n-skip
            defaults.set(local, forKey: AppSettings.transcriptionEngineKey)
        } else {
            // 改用伺服器之前沒選過引擎：回到預設（簡體的人是 Qwen3-ASR，design §138.1），不寫死成 Breeze
            defaults.removeObject(forKey: AppSettings.transcriptionEngineKey)
        }
        runner.wake()
        refreshEnvironment()
    }

    /// 改用伺服器前記住本機的引擎；沒選過的（照預設）不記，改回時回到預設
    private static func rememberLocalEngine(_ defaults: UserDefaults) {
        let engine = defaults.string(forKey: AppSettings.transcriptionEngineKey)
        guard engine != "server" else { return }
        if let engine { defaults.set(engine, forKey: "accountLocalEngine") } else { defaults.removeObject(forKey: "accountLocalEngine") }  // l10n-skip
    }

    func applyEnterpriseDefaults(llm: Bool) {
        // 記住登入前的設定：取消「用企業伺服器轉錄／整理」時改回去（ServerUseToggles）
        let defaults = UserDefaults.standard
        Self.rememberLocalEngine(defaults)
        if llm { AppSettings.rememberLocalProvider(defaults) }
        // 公司關掉伺服器轉錄時轉錄留在這台電腦（R50.9）
        if EnterpriseServer.shared.transcribes { defaults.set("server", forKey: AppSettings.transcriptionEngineKey) }
        if llm { defaults.set(LLMProvider.enterprise.rawValue, forKey: AppSettings.providerKey) }
        runner.wake()
        refreshEnvironment()
        NotificationCenter.default.post(name: .summarizerStateChanged, object: nil)
    }

    /// 舊用戶更新後跳一次「帳號」彈窗（R136.4、R136.8、design §109.3）：完成過引導、沒登入、不在錄音，而且還沒跳過
    /// （或跳的時候雲端還沒開放、現在開放了，再跳一次）；已經登入公司伺服器的人直接記成跳過了。打開時就記，當掉也不會一直跳
    func promptAccountIfNeeded() {
        let defaults = UserDefaults.standard
        let shown = defaults.bool(forKey: AppSettings.accountPromptShownKey)
        let sawCloud = defaults.bool(forKey: AppSettings.accountPromptCloudKey)
        guard defaults.bool(forKey: "hasCompletedOnboarding"), !shown || (!sawCloud && CloudService.isAvailable) else { return }
        if EnterpriseServer.shared.kind != .none { Self.markAccountPrompt(); return }
        guard !recorder.isRecording, !showAccountSheet else { return }
        Self.markAccountPrompt()
        Task { @MainActor in
            // 主視窗先出來
            try? await Task.sleep(for: .seconds(1))
            guard !self.recorder.isRecording else { defaults.set(false, forKey: AppSettings.accountPromptShownKey); return }
            self.showAccountSheet = true
        }
    }

    /// 帳號那一步看過了（舊用戶的彈窗、走完引導）：記下當時雲端開放了沒，開放後沒看過的再跳一次（R136.8）
    static func markAccountPrompt() {
        UserDefaults.standard.set(true, forKey: AppSettings.accountPromptShownKey)
        UserDefaults.standard.set(CloudService.isAvailable, forKey: AppSettings.accountPromptCloudKey)
    }

    /// 「升級方案…」（R136.5、R136.7）：雲端給的方案頁；還沒拿到帳號資料時用雲端網址的 /pricing
    func openCloudPricing() {
        let server = EnterpriseServer.shared
        NSWorkspace.shared.open(server.cloudAccount?.pricingURL ?? (server.savedURL ?? CloudService.url).appending(path: "pricing"))
    }

    /// 「管理帳號…」：雲端的帳號頁（名字、密碼、兩步驟驗證、付款、刪除帳號）
    func openCloudAccountPage() {
        let server = EnterpriseServer.shared
        NSWorkspace.shared.open(server.cloudAccount?.accountURL ?? (server.savedURL ?? CloudService.url).appending(path: "account"))
    }

    func refreshSummarizerProblem() {
        summarizerRefreshedAt = Date()
        let problem = AppSettings.summarizerProblem
        if problem != summarizerProblem { summarizerProblem = problem }
        // 匿名統計記那一天最後的整理工具和帳號（R168.1、design §139.1）；一樣就不寫檔
        UsageStats.shared.setState(UsageStats.state(problem: problem, providerKey: UsageStats.providerKind(AppSettings.provider),
                                                    account: EnterpriseServer.shared.kind))
    }

    /// UserDefaults 有任何一個鍵寫入（design §118.3）：整理工具「準備好了沒」可能要重算，但這個通知連視窗位置、側欄展開、
    /// 使用統計的寫入都會來，每次都去查鑰匙圈、找 CLI 太多。單獨的一次馬上算（設定頁改了要立刻反應），
    /// 0.3 秒內接著來的合成最後一次
    private func settingsChanged() {
        let wait = 0.3 - Date().timeIntervalSince(summarizerRefreshedAt)
        if wait <= 0 { return refreshSummarizerProblem() }
        guard !summarizerRefreshPending else { return }
        summarizerRefreshPending = true
        DispatchQueue.main.asyncAfter(deadline: .now() + wait) { [weak self] in
            self?.summarizerRefreshPending = false
            self?.refreshSummarizerProblem()
        }
    }
}

extension Notification.Name {
    /// 拾音要結束了：畫面上還開著的編輯器馬上存草稿（design §21.15）
    static let flushDrafts = Notification.Name("com.weiwei.shiyin.flushDrafts")
    /// 整理工具的登入狀態、key、暫停變了（design §34.1）
    static let summarizerStateChanged = Notification.Name("com.weiwei.shiyin.summarizerStateChanged")
}
