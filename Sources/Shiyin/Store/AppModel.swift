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
        switch self {
        case .recording: return String(localized: "錄音中")
        case .queued: return String(localized: "排隊中")
        case .transcribing(_, let stage) where stage == ServerTranscriber.waitingStage:
            // 在等企業伺服器（R50.5）：不接「中」、不顯示百分比
            return stage
        case .transcribing(let p, let stage):
            let name = stage.isEmpty || stage == String(localized: "轉錄") ? String(localized: "轉錄中") : String(localized: "\(stage)中")
            return p.map { "\(name) \(Int($0 * 100))%" } ?? name
        case .summarizing: return String(localized: "整理中")
        case .failed(let kind, _): return kind == .transcribe ? String(localized: "轉錄失敗") : String(localized: "整理失敗")
        case .cancelled: return String(localized: "已取消")
        case .review(let n): return String(localized: "待確認 \(n) 題")
        case .done: return String(localized: "完成")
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

    /// 這一條紀錄對到幾題待確認
    func reviewCount(_ ref: NoteItemRef) -> Int { reviewLinks[ref]?.count ?? 0 }

    /// 畫面上的題號：跳過修正中的題目，待確認條和卡片一致
    func reviewNumber(_ index: Int) -> Int { index + 1 - revisingReviewItems.filter { $0 < index }.count }

    /// 會議紀錄或最新的工作換了就重算（載入時、紀錄更新時）
    mutating func linkReviewItems() {
        revisingReviewItems = []
        if let job = latestJob, job.kind == .revise, job.status == .queued || job.status == .running, let items = notes?.reviewItems,
           let payload = try? JSONDecoder().decode(RevisePayload.self, from: Data((job.payload ?? "{}").utf8)) {
            let asked = Set(payload.answers.map(\.question))
            revisingReviewItems = Set(items.indices.filter { asked.contains(items[$0].question) })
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
    func segmentId(at time: Double) -> Int64? {
        var low = 0, high = timelineStarts.count
        while low < high {
            let mid = (low + high) / 2
            if timelineStarts[mid] <= time + 0.05 { low = mid + 1 } else { high = mid }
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
    /// 員工端的資料保留（R142.2）：啟動後 10 秒、之後每 6 小時
    @ObservationIgnored private var retentionTask: Task<Void, Never>?
    var meetings: [MeetingRow] = []
    var trash: [MeetingRow] = []
    var showTrash = false { didSet { if oldValue != showTrash { selectedMeetings = [] } } }
    var selection: Int64? {
        didSet {
            // 程式換到多選以外的會議（還原、錄音停止後跳到那場）時，多選換成那一場
            if selectedMeetings.count > 1, selection.map({ !selectedMeetings.contains($0) }) ?? true { selectedMeetings = [] }
            if oldValue != selection {
                // 選了會議就不是看「與我分享」的預覽（design §99.4）
                if selection != nil { selectedShared = nil }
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
    /// 要刪除的畫面（確認彈窗）、要改時間的畫面（彈窗）
    var confirmDeleteScreen: Int64?
    /// 詞彙頁（R138、design §110）：刪除好幾個詞、刪除群組的確認
    var confirmDeleteTerms: [Int64]?
    var confirmDeleteGlossaryGroup: Int64?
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
    var meetingPeople: [Int64: Set<Int64>] = [:]
    /// 側欄目前只看的資料夾（id，R118）；nil 是所有會議（R9.2）
    var folderFilter: Int64? {
        didSet { if oldValue != folderFilter { selectedMeetings = [] } }
    }
    /// 資料夾的自動加入條件（R98、design §72）；正在編輯哪個資料夾的條件
    var folderRules: [FolderRule] = []
    /// 所有資料夾（R104：空的也在；R118：其他地方都記 id，名字問 folderName）
    var folderList: [Folder] = []
    var editingFolderRule: Int64?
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
    /// 「從連結匯入」的彈窗（R135）：不是 nil 時打開
    var linkImport: LinkImport?
    /// 舊用戶的「帳號」彈窗（R136.4）
    var showAccountSheet = false
    var shareDetails: [Int64: EnterpriseShares.Detail] = [:]
    var shareProgress: Double?
    var shareBusy = false
    /// 分享、更新內容的上傳（分享視窗的「取消」停掉它）
    var shareTask: Task<Void, Never>?
    /// 匯出對話框打開時先選好的項目（分享視窗的「用檔案分享…」選封包）
    var exportInitialItem: ExportItem?
    /// 公司詞彙表（R53）：設定頁顯示、建議的新詞要排除
    var companyGlossary: [String] = CompanyGlossary.terms
    var templates: [TemplateRecord] = []

    var searchQuery = "" { didSet { if searchQuery != oldValue { runSearch() } } }
    var searchResults: [SearchHit] = []
    /// searchResults 是哪一次查的：還在等、還在查的時候畫面不說「找不到」
    var searchedQuery = ""
    @ObservationIgnored private var searchTask: Task<Void, Never>?
    /// 搜尋結果點進來時要高亮的逐字稿段落
    var highlightSegment: Int64?
    /// 逐字稿要進入拆成兩句的模式（design §46.2）：右鍵選單、DEBUG 的 splitmode 設，逐字稿分頁接手後清掉
    var splitRequest: Int64?
    /// 「從這裡分成兩場…」要確認的段落（R90、design §64）
    var splitMeetingRequest: Int64?
    /// 編輯會議的畫面（R107、design §81.5）打開的那場
    var editingMeeting: Int64?
    /// 正在套用編輯、分成兩場、還原的那場（錄音接檔要幾秒）
    var applyingEdit: Int64?
    /// 「還原成編輯前的樣子…」要確認的那場（R107.8）
    var confirmRestoreEdit: Int64?

    var pendingImport: [URL] = []
    var showImportSheet = false
    var showFileImporter = false
    var showExportSheet = false
    /// 重新辨識說話者的小視窗（design §23.4）和它要處理的會議
    var showRediarizeSheet = false
    var rediarizeMeetingId: Int64?
    /// 匯出對話框要匯出的會議：打開時記下，對話框開著時選取的會議換了也不變（design §20.9、R18.9）
    var exportMeetingId: Int64?
    var confirmDelete = false
    /// 垃圾桶裡「永久刪除」要確認的會議（多選時是好幾場，R88）
    var confirmPurge: [Int64]?
    /// 「清空垃圾桶…」的確認（R88.3）
    var confirmEmptyTrash = false
    /// 確認對話框要刪的會議：按下 ⌘⌫ 時就決定，不然確認前選取的會議變了（例如錄音停止後跳到那場）會刪到別場
    var deleteTargets: [Int64] = []
    var queuedCount = 0
    /// 排隊等轉錄的會議 id，照轉錄的順序（design §96.2）
    var transcribeQueue: [Int64] = []
    var errorMessage: String?
    var noticeMessage: String?
    /// 目前這場會議的待辦哪些在提醒事項裡：item 鍵 → 完成了沒（design §52.2）
    var reminderStatus: [String: Bool] = [:]
    var addingReminders = false
    /// 第二版留下的 Python 環境、mlx 模型（R10.5）
    var legacyBytes: Int64 = 0
    /// 正在重建搜尋索引（設定頁的按鈕先關掉）
    var rebuildingSearch = false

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
        environment = EnvironmentStatus(items: [])
        runner.onChange = { [weak self] in self?.reload() }
        runner.onFinished = { [weak self] job, error in self?.jobFinished(job, error: error) }
        runner.onOrganized = { [weak self] id, folder in self?.organized(id, folderId: folder) }
        recorder.onLiveFinished = { [weak self] id, duration in self?.enqueueDraftNotes(meetingId: id, duration: duration) }
        runner.onRediarized = { [weak self] id, result in
            guard let self, self.selection == id else { return }
            switch result {
            case .success(let count):
                self.noticeMessage = String(localized: "已重新辨識說話者：分出 \(count) 位。名字請再確認一下；會議紀錄要更新的話，請重新整理會議紀錄。")
            case .failure(let error):
                if !(error is CancellationError) { self.errorMessage = String(localized: "重新辨識說話者失敗：\(error.localizedDescription)") }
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
            let (time, playing) = (self.player.currentTime, self.player.isPlaying)
            self.player.unload()
            self.reloadDetail(forceAudio: true)
            if time > 0 || playing { self.player.seek(to: time, play: playing) }
        }
        recorder.onFinished = { [weak self] result in self?.recordingFinished(result) }
        recorder.onLiveFinal = { [weak self] id, start, end, text in
            guard let self else { return }
            try? self.db.appendLiveSegment(id, start: start, end: end, text: text)
            self.liveTranslator.enqueue(self.recorder.liveLines)
        }
        recorder.onLanguageChange = { [weak self] id, language in
            guard let self else { return }
            self.perform { try self.db.setLanguage(id, language) }
            // 換了會議語言（R16）：已經翻好的句子留著
            Task { await self.liveTranslator.start(language: language, enabled: AppSettings.liveTranslation, keepTranslations: true) }
        }
        notifier.onOpen = { [weak self] id in self?.reveal(id) }
    }

    private var started = false

    func start() {
        guard !started else { return }
        started = true
        notifier.activate()
        // 與我分享（design §99.4）：啟動、回到前景、每 15 分鐘查一次
        startSharePolling()
        // 偵測線上會議、提醒錄音（design §21.7、R19.4）
        meetingDetector.isRecording = { [weak self] in self?.recorder.isRecording ?? false }
        meetingDetector.onPrompt = { [weak self] in self?.showMeetingPrompt($0) }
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
        // 公司規定的資料保留（R142.2、design §114.3）
        retentionTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(10))
            while !Task.isCancelled {
                self?.applyDeviceRetention()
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
        // 語言偵測模型很小（60 MB），開著自動偵測就先下載好
        if AppSettings.autoDetectLanguage { models.autoStart(.languageDetection) }
        GlobalHotKey.shared.onPress = { [weak self] in self?.toggleRecording() }
        GlobalHotKey.shared.onBookmark = { [weak self] in self?.bookmarkFromHotKey() }
        GlobalHotKey.shared.onScreenshot = { [weak self] in self?.captureScreen() }
        GlobalHotKey.shared.onSubtitle = { [weak self] in self?.toggleSubtitles() }
        GlobalHotKey.shared.onMic = { [weak self] in self?.micFromHotKey() }
        recorder.onStarted = { [weak self] in
            GlobalHotKey.shared.setBookmarkEnabled(AppSettings.bookmarkHotKey)
            GlobalHotKey.shared.setScreenshotEnabled(AppSettings.screenshotHotKey)
            GlobalHotKey.shared.setSubtitleEnabled(AppSettings.subtitleHotKey)
            GlobalHotKey.shared.setMicEnabled(AppSettings.micHotKey)
            self?.recordingStartedTranslation()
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
        GlobalHotKey.shared.setEnabled(AppSettings.globalHotKey)
        updater.scheduleAutomaticChecks()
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

    func reload() {
        #if DEBUG
        DebugMetrics.bump("reloadList")
        let started = Date()
        defer { DebugMetrics.time("reloadList", since: started) }
        #endif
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
        case .available: openMainWindow?()
        default: break
        }
    }

    // MARK: 資料夾（R9.2）

    /// 現有的資料夾（資料夾表裡的每一個，R104 的空資料夾也在）和各自的場數（不含垃圾桶），依名稱排序
    var folders: [(id: Int64, name: String, count: Int)] {
        let counts = Dictionary(grouping: meetings.compactMap(\.meeting.folderId), by: { $0 }).mapValues(\.count)
        return folderList.compactMap { f in f.id.map { (id: $0, name: f.name, count: counts[$0] ?? 0) } }
            .sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    /// 資料夾的名字（R118：只用來顯示）；nil、找不到是空字串
    func folderName(_ id: Int64?) -> String {
        guard let id else { return "" }
        return folderList.first { $0.id == id }?.name ?? ""
    }

    /// 新會議要放進的資料夾：正在看某個資料夾時就放那裡
    var currentFolder: Int64? { importFolderOverride ?? (showTrash ? nil : folderFilter) }

    func moveToFolder(_ id: Int64, folderId: Int64?) { moveToFolder([id], folderId: folderId) }

    /// 建一個空的資料夾（R104，「資料夾」標題的「+」、⇧⌘N）；回傳新資料夾的 id
    @discardableResult
    func createFolder(_ name: String) -> Int64? {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, !folders.contains(where: { $0.name == name }) else { return nil }
        var id: Int64?
        guard perform(.all, { id = try db.createFolder(name) }) else { return nil }
        noticeMessage = String(localized: "已建立資料夾「\(name)」")
        return id
    }

    /// 「新資料夾…」建好後把會議移進去（R102）
    func moveToNewFolder(_ ids: [Int64], name: String) {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return }
        var id: Int64?
        perform { id = try db.createFolder(name) }
        if let id { moveToFolder(ids, folderId: id) }
    }

    /// 移到資料夾（R9.2）；folderId 是 nil 時移出資料夾。多選時一起移（R88），已經在那裡的跳過
    func moveToFolder(_ ids: [Int64], folderId: Int64?) {
        let name = folderName(folderId)
        let targets = ids.filter { (try? db.meeting($0))?.folderId != folderId }
        if targets.isEmpty {
            if ids.count == 1 {
                noticeMessage = name.isEmpty ? String(localized: "這場會議沒有在任何資料夾裡") : String(localized: "這場會議已經在「\(name)」")
            } else {
                noticeMessage = name.isEmpty ? String(localized: "這些會議都沒有在資料夾裡") : String(localized: "這些會議都已經在「\(name)」")
            }
            return
        }
        guard perform(.all, { try db.setFolder(targets, folderId: folderId) }) else { return }
        if targets.count == 1 {
            noticeMessage = name.isEmpty ? String(localized: "已移出資料夾") : String(localized: "已移到「\(name)」")
        } else {
            noticeMessage = name.isEmpty ? String(localized: "已把 \(targets.count) 場會議移出資料夾") : String(localized: "已把 \(targets.count) 場會議移到「\(name)」")
        }
    }

    /// 這幾場會議所在的資料夾：都一樣時是 `.same(資料夾 id，nil 是都不在資料夾)`，不一樣時是 `.mixed`
    func commonFolder(_ ids: [Int64]) -> CommonFolder {
        let folders = Set((showTrash ? trash : meetings).filter { ids.contains($0.id) }.map(\.meeting.folderId))
        return folders.count == 1 ? .same(folders.first!) : .mixed
    }

    /// 重新命名（R118：只改資料夾那一筆）；改成已經有的名字時合併進那一個（design §92.2）
    func renameFolder(_ id: Int64, to newName: String) {
        let name = newName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, name != folderName(id) else { return }
        let wasFiltering = folderFilter == id
        var kept = id
        perform { kept = try db.renameFolder(id, to: name) }
        guard kept != id else { return }
        // 合併：看的是原本那個時換成留下的那個；側欄拿掉原本那個（留下的那個照舊的位置）
        if wasFiltering { folderFilter = kept }
        setRow(Self.folderKey(id), expanded: false)
        sidebarOrder.removeAll { $0 == Self.folderKey(id) }
    }

    /// 刪除資料夾：會議留著，移回「不在資料夾」，條件一起刪
    func deleteFolder(_ id: Int64) {
        perform { try db.deleteFolder(id) }
        if folderFilter == id { folderFilter = nil }
        setRow(Self.folderKey(id), expanded: false)
        sidebarOrder.removeAll { $0 == Self.folderKey(id) }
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
        loaded.cleanLines = (try? db.cleanLines(id)) ?? [:]
        loaded.cleanFailure = ((try? db.lastJob(id, kind: .clean)) ?? nil).flatMap { $0.status == .failed ? ($0.error ?? "") : nil }
        // 「我」（R80）：連到有 enroll 聲紋的那個人的說話者，頭像加一圈青瓷綠（design §58.2）
        if let me = (try? db.enrollment()) ?? nil { loaded.selfIdx = speakerRows.first { $0.personId == me.personId }?.idx }
        loaded.speakerUndoLabel = try? db.speakerUndoLabel(id)
        if let until = try? db.transcribedUntil(id), let duration = meeting.durationSeconds, Double(duration) - until >= 60 {
            loaded.untranscribedMinutes = Int(((Double(duration) - until) / 60).rounded())
        }
        loaded.buildIndexes()
        loaded.linkReviewItems()
        // 紀錄變了（整理完、改用某一版、編輯）：回到目前的版本（R115.6）
        if viewingNotes != nil, previous?.id != meeting.id || detail?.notes != loaded.notes { viewingNotes = nil }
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
        if !showTrash, let folderFilter { source = source.filter { $0.meeting.folderId == folderFilter } }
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
            return running.job.kind == .transcribe ? .transcribing(running.progress, running.stage) : .summarizing
        }
        if let job = latestJob {
            switch job.status {
            case .queued, .running: return .queued
            case .failed: return .failed(job.kind, job.error ?? "")
            case .cancelled where job.kind == .transcribe: return .cancelled
            default: break
            }
        }
        return reviewCount > 0 ? .review(reviewCount) : .done
    }

    var detailStatus: MeetingStatus? {
        guard let detail else { return nil }
        return status(meetingId: detail.meeting.id!, latestJob: detail.latestJob, reviewCount: detail.reviewCount)
    }

    /// 用全域快捷鍵標記重點後，選單列圖示換成星號 1 秒（design §21.10）
    var bookmarkFlash = false

    /// ⌃⌥⌘B：在其他 app 裡標記重點，有音效和選單列圖示的回饋
    func bookmarkFromHotKey() {
        guard recorder.isRecording, let id = recorder.meetingId else { return }
        addBookmark(at: recorder.elapsed, meetingId: id)
        NSSound(named: "Tink")?.play()
        bookmarkFlash = true
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(1))
            bookmarkFlash = false
        }
    }

    /// ⌃⌥⌘M（R116.6、design §90.1）：在別的 app 裡暫停或繼續錄麥克風；只有一個音源時響一聲錯誤提示
    func micFromHotKey() {
        guard recorder.isRecording else { return }
        guard recorder.canPauseMic else { NSSound.beep(); return }
        recorder.setMicPaused(!recorder.micPaused)
        NSSound(named: "Pop")?.play()
    }

    var menuBarSymbol: String {
        if bookmarkFlash { return "star.circle.fill" }
        if screenFlash { return "camera.circle.fill" }
        // 收音提醒還在時換成警示的樣子（R42.2），按「知道了」或提示消失就換回來。
        // 圖示同提示列（mic.badge.exclamationmark 不是系統有的 SF Symbol，4.1～4.8.1 選單列在這時是空白的）
        if recorder.isRecording {
            if let hint = recorder.levelHint { return hint.symbol }
            if recorder.micHint != nil || recorder.idlePrompt { return "mic.badge.xmark" }
            // 麥克風暫停中（R116.6）：在別的 app 裡也看得到
            return recorder.micPaused ? "mic.slash.circle.fill" : "record.circle.fill"
        }
        if runner.isBusy || queuedCount > 0 { return "waveform.circle.fill" }
        return "waveform"
    }

    /// 收音提醒第一次出現（R42.1、design §31.5）：拾音不是最前面的 app、或主視窗沒開時送通知，點了打開錄音中的會議。
    /// 每場每種最多一次由 Recorder 管；拾音在前面時只有錄音畫面和選單列的提示
    private func levelHintAppeared(_ hint: Recorder.LevelHint) {
        // 錄音島打開時提醒在島上，不另外送通知（design §57.2、R81.4）
        guard let id = recorder.meetingId, !mainWindowInFront, !RecordingIsland.isEnabled else { return }
        notifier.levelHint(recorder.text(for: hint), kind: hint.rawValue, meetingId: id)
    }

    /// 用藍牙耳機的麥克風錄現場會議（design §38.4、R58.3）：通知的規則同收音提醒
    private func micHintAppeared(_ hint: Recorder.MicHint) {
        guard let id = recorder.meetingId, !mainWindowInFront, !RecordingIsland.isEnabled else { return }
        notifier.levelHint(hint.text, kind: "bluetooth", meetingId: id)
    }

    private var mainWindowInFront: Bool {
        NSApp.isActive && NSApp.windows.contains { $0.isVisible && $0.identifier?.rawValue.hasPrefix("main") == true }
    }

    /// 換麥克風（design §38.2、§38.3、R58）：錄音中就接著用新的這支錄；沒在錄音時只改設定。提示讓人知道選到了
    func switchMicrophone(_ uid: String) {
        let monitor = MicrophoneMonitor.shared
        recorder.switchMicrophone(uid: uid)
        let name = monitor.resolve(uid)?.name ?? ""
        if recorder.isRecording {
            noticeMessage = uid.isEmpty ? String(localized: "已改用系統預設的麥克風（\(name)），之後的錄音也用系統預設")
                : String(localized: "已改用 \(name)，之後的錄音也用這支")
        } else {
            noticeMessage = uid.isEmpty ? String(localized: "之後的錄音用系統預設的麥克風（\(name)）")
                : String(localized: "之後的錄音用 \(name)")
        }
    }

    func refreshEnvironment() {
        models.refresh()
        environment = EnvironmentStatus.check(models: models)
    }

    // MARK: 匯入（R3）

    func requestImport(_ urls: [URL]) {
        // 文件加到選取中的會議（R61.1、R61.3）；其他照舊匯入
        let documents = urls.filter(DocumentReader.isDroppedDocument)
        if !documents.isEmpty { addDroppedDocuments(documents) }
        let urls = urls.filter { !DocumentReader.isDroppedDocument($0) }
        guard !urls.isEmpty else { return }
        let packages = urls.filter { $0.pathExtension.lowercased() == "shiyin" }
        let transcripts = urls.filter { ["srt", "vtt", "txt"].contains($0.pathExtension.lowercased()) }
        let markdown = urls.filter { ["md", "markdown"].contains($0.pathExtension.lowercased()) }
        packages.forEach(importPackage)
        transcripts.forEach { importTranscript($0) }
        if !markdown.isEmpty { importMarkdownNotes(markdown) }
        let media = urls.filter(Self.isMedia)
        guard !media.isEmpty else {
            if packages.isEmpty && transcripts.isEmpty && markdown.isEmpty { errorMessage = String(localized: "只能匯入錄音、影片、逐字稿（srt、vtt、txt）、Markdown 或 .shiyin 檔") }
            return
        }
        pendingImport = media
        showImportSheet = true
    }

    func confirmImport(_ options: ImportOptions) {
        let urls = pendingImport
        pendingImport = []
        showImportSheet = false
        var options = options
        if let folder = pendingImportFolder, options.folderId == nil { options.folderId = folder }
        pendingImportFolder = nil
        importFiles(urls, options: urls.count == 1 ? options : ImportOptions(participants: options.participants, templateId: options.templateId,
                                                                              folderId: options.folderId, language: options.language))
    }

    /// 從 Dock 或 Finder 匯入：不跳對話框，直接用預設值
    func importDirectly(_ urls: [URL]) {
        let other = urls.filter { !Self.isMedia($0) }
        if !other.isEmpty { requestImport(other) }
        importFiles(urls.filter(Self.isMedia), options: ImportOptions())
        openMainWindow?()
    }

    /// 正在匯入的檔案數，側邊欄下方顯示（design §21.13、R20.4）
    var importingCount = 0

    /// 複製檔案在背景做，大檔案（或從外接硬碟複製）時不卡住畫面（design §21.13、R20.4）
    private func importFiles(_ urls: [URL], options: ImportOptions) {
        guard !urls.isEmpty else { return }
        var options = options
        if options.folderId == nil { options.folderId = currentFolder }
        let db = db
        importingCount += urls.count
        Task {
            var last: Meeting?
            var failures: [String] = []
            for url in urls {
                do {
                    last = try await Task.detached(priority: .userInitiated) { [options] in
                        try Importer.importFile(url, options: options, db: db)
                    }.value
                    runner.wake()
                    reload()
                } catch { failures.append(error.localizedDescription) }
                importingCount -= 1
            }
            if !failures.isEmpty { errorMessage = failures.joined(separator: "\n") }
            if let last { showTrash = false; selection = last.id }
        }
    }

    static func isMedia(_ url: URL) -> Bool {
        guard let type = (try? url.resourceValues(forKeys: [.contentTypeKey]))?.contentType else {
            return ["m4a", "mp3", "wav", "aac", "flac", "mp4", "mov", "caf", "aiff", "aif", "m4v"].contains(url.pathExtension.lowercased())
        }
        return Importer.contentTypes.contains { type.conforms(to: $0) }
    }

    // MARK: 錄音（R1、R2）

    func toggleRecording() {
        if recorder.isRecording { recorder.stop() } else { startRecording() }
    }

    func startRecording() {
        guard !recorder.isRecording, !recorder.isAskingPermission else { return }
        MeetingPromptPanel.shared.close()
        RecordingIsland.shared.closePrompt()
        #if DEBUG
        // 啟動參數 -debugRecordFile <音檔>：開始錄音改用模擬錄音，驗證時不要真的用使用者的麥克風錄（design §21.7）
        if let file = UserDefaults.standard.string(forKey: "debugRecordFile") {
            startSimulatedRecording(file: URL(fileURLWithPath: file), speed: 1, both: false)
            return
        }
        #endif
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyy-MM-dd HH:mm"
        let now = Date()
        do {
            let meeting = try db.insertMeeting(Meeting(
                meetingDate: DateText.string(now), sourceFilename: String(localized: "錄音 \(formatter.string(from: now))"),
                templateId: AppSettings.defaultTemplate, source: "recording", channels: AppSettings.recordSource,
                folderId: currentFolder, language: AppSettings.defaultMeetingLanguage.rawValue),
                audioExtension: nil)
            recorder.start(meetingId: meeting.id!, language: meeting.meetingLanguage)
            reload()
            showTrash = false
            selection = meeting.id
            tab = .transcript
        } catch {
            errorMessage = String(localized: "沒辦法開始錄音：\(error.localizedDescription)")
        }
    }

    /// 定時停止（design §84、R110）：從現在起幾分鐘後
    func setStopTimer(minutes: Int) {
        setStopTimer(Date().addingTimeInterval(TimeInterval(minutes * 60)))
    }

    /// 設定、取消（nil）定時停止；倒數中改了時間也收起倒數的提醒
    func setStopTimer(_ date: Date?) {
        recorder.setStopTimer(date)
        closeStopTimerPrompt()
    }

    /// 倒數中的「繼續錄」（R110.3）：取消定時，照常錄下去
    func continueAfterStopTimer() { setStopTimer(nil) }

    /// 時間到了、開始倒數（R110.3、design §84）：分流同 showMeetingPrompt。錄音島打開時由島倒數；
    /// 島關掉時有通知權限用通知（帶按鈕），沒有用右上角的小視窗（不倒數）
    private func showStopTimerPrompt() {
        guard let deadline = recorder.stopCountdown, let meetingId = recorder.meetingId else { return }
        let actions: [(id: String, title: String, action: () -> Void)] = [
            ("continue", String(localized: "繼續錄"), { [weak self] in self?.continueAfterStopTimer() }),
            ("stop", String(localized: "停止並轉錄"), { [weak self] in self?.recorder.stop() }),
        ]
        let countdown: (Int) -> String = { String(localized: "已到設定的時間，\($0) 秒後停止錄音") }
        let seconds = Int(Recorder.stopCountdownSeconds)
        if RecordingIsland.isEnabled {
            RecordingIsland.shared.showPrompt(nil, actions: actions, message: countdown(seconds), deadline: deadline, countdown: countdown)
            return
        }
        Task {
            if await notifier.isAuthorized() {
                notifier.stopTimerPrompt(meetingId: meetingId, seconds: seconds)
            } else if recorder.stopCountdown != nil {
                MeetingPromptPanel.shared.show(nil, actions: actions, message: countdown(seconds))
            }
        }
    }

    /// 收起島上、小視窗裡定時停止的提醒（會議 app 的提醒不動）
    private func closeStopTimerPrompt() {
        if let prompt = RecordingIsland.shared.state.prompt, prompt.prompt == nil { RecordingIsland.shared.closePrompt() }
        if MeetingPromptPanel.shared.showsStopTimer { MeetingPromptPanel.shared.close() }
    }

    /// 「指定時間…」的彈窗（design §84）：從選單列、「檔案」選單打開時先打開主視窗
    var showStopTimerSheet = false

    func openStopTimerSheet() {
        guard recorder.isRecording else { return }
        openMainWindow?()
        showStopTimerSheet = true
    }

    #if DEBUG
    /// 只在 DEBUG：用音訊檔模擬錄音（shiyinctl record-sim）
    func startSimulatedRecording(file: URL, speed: Double, both: Bool, systemSilent: Bool = false, stereo: Bool = false, systemOnly: Bool = false) {
        guard !recorder.isRecording, let meeting = try? db.insertMeeting(Meeting(
            meetingDate: DateText.string(Date()), sourceFilename: String(localized: "模擬錄音"), source: "recording",
            channels: both ? "both" : systemOnly ? "system" : "mic", folderId: currentFolder, language: AppSettings.defaultMeetingLanguage.rawValue),
            audioExtension: nil) else { return }
        recorder.startSimulated(meetingId: meeting.id!, file: file, speed: speed, both: both, systemSilent: systemSilent, stereo: stereo,
                                systemOnly: systemOnly, language: meeting.meetingLanguage)
        reload()
        selection = meeting.id
    }
    #endif

    /// 錄音結束：把錄音檔接到會議上並排轉錄（R2.5）
    private func recordingFinished(_ result: Recorder.Result) {
        MeetingPromptPanel.shared.close()   // 還開著的「要停止錄音嗎？」不用了
        closeStopTimerPrompt()   // 定時停止的倒數（按了停止、倒數完）
        GlobalHotKey.shared.setBookmarkEnabled(false)   // 不錄音時不佔用 ⌃⌥⌘B、⌃⌥⌘S、⌃⌥⌘T
        GlobalHotKey.shared.setScreenshotEnabled(false)
        GlobalHotKey.shared.setSubtitleEnabled(false)
        GlobalHotKey.shared.setMicEnabled(false)
        // 麥克風暫停的時段（R116.7）：逐字稿標示用
        if !result.micPauses.isEmpty { try? db.setMicPauses(result.meetingId, result.micPauses) }
        liveTranslator.stop()
        syncSubtitles()
        do {
            if let error = result.error {
                errorMessage = error
                UsageStats.shared.failed(.recording)
            }
            guard var meeting = try db.meeting(result.meetingId) else { return }
            // 只有檔案本身確實幾乎是空的（不到 0.5 秒的音訊）才當作沒錄到東西；
            // 不能只看 duration，萬一計算出錯會把整場錄音刪掉
            let bytes = (result.file.flatMap { try? FileManager.default.attributesOfItem(atPath: $0.path)[.size] as? Int }) ?? 0
            guard let file = result.file, bytes > 44 + Int(CaptureFormat.sampleRate) else {
                if let file = result.file { try? FileManager.default.removeItem(at: file) }
                try db.deleteMeeting(result.meetingId)
                reload()
                return
            }
            let destination = Paths.audioDir.appendingPathComponent("\(result.meetingId).wav")
            try? FileManager.default.removeItem(at: destination)
            try FileManager.default.moveItem(at: file, to: destination)
            let original = meeting
            do {
                meeting.audioFile = destination.lastPathComponent
                if result.duration > 0 { meeting.durationSeconds = Int(result.duration.rounded()) }
                try db.updateMeeting(meeting)
                // 沒人說話太久而自動停止：只轉錄到最後說話後 15 秒（design §35.3、R48.3）
                let until = result.idleSince.map { $0 + 15 }.flatMap { $0 < result.duration ? $0 : nil }
                let payload = until.flatMap { try? JSONEncoder().encode(TranscribePayload(until: $0)) }.map { String(decoding: $0, as: UTF8.self) }
                try db.enqueue(result.meetingId, kind: .transcribe, payload: payload)
                if result.idleSince != nil { notifier.idleStopped(meetingId: result.meetingId, title: meeting.displayTitle) }
                if result.scheduled { notifier.timerStopped(meetingId: result.meetingId, title: meeting.displayTitle) }
                UsageStats.shared.recorded(seconds: result.duration)
            } catch {
                // 資料庫寫不進去（磁碟滿時常一起發生）：搬回 recording/，下次開啟由復原流程接回（design §20.3）。
                // 會議已經改到一半的話改回去，不要指向搬走的檔案
                try? FileManager.default.moveItem(at: destination, to: file)
                try? db.updateMeeting(original)
                throw error
            }
            runner.wake()
            reload()
            selection = result.meetingId
        } catch {
            errorMessage = String(localized: "錄音存檔失敗：\(error.localizedDescription)（檔案還在 \(result.file?.path ?? "")）")
        }
    }

    /// 草稿紀錄（design §21.3、R19.1）：即時辨識收尾後，錄音夠長、即時逐字稿夠多、會自動整理時，
    /// 轉錄的同時先用即時逐字稿整理一份草稿
    private func enqueueDraftNotes(meetingId: Int64, duration: Double) {
        guard duration >= Self.draftMinimumSeconds, AppSettings.autoSummarize, AppSettings.summarizerReady,
              let meeting = try? db.meeting(meetingId), meeting.hasAudio, meeting.notes == nil,
              let live = try? db.segments(meetingId, kind: "live"),
              live.reduce(0, { $0 + $1.text.count }) >= 100 else { return }
        let payload = String(decoding: (try? JSONEncoder().encode(SummarizePayload(draft: true))) ?? Data(), as: UTF8.self)
        do {
            try db.enqueue(meetingId, kind: .summarize, payload: payload)
            runner.wake()
        } catch { log.error("enqueue draft notes failed: \(error.localizedDescription)") }
    }

    /// 錄音太短就不整理草稿：轉錄很快，等正式版就好
    static var draftMinimumSeconds: Double {
        #if DEBUG
        // 啟動參數 -debugDraftMinimumSeconds 10：驗證時不用真的錄 3 分鐘
        if UserDefaults.standard.object(forKey: "debugDraftMinimumSeconds") != nil {
            return UserDefaults.standard.double(forKey: "debugDraftMinimumSeconds")
        }
        #endif
        return 180
    }

    /// 啟動時處理上次沒正常結束的錄音（R1.5）
    private func recoverRecordings() {
        let files = (try? FileManager.default.contentsOfDirectory(at: Paths.recordingDir, includingPropertiesForKeys: nil)) ?? []
        for file in files where file.pathExtension.lowercased() == "wav" {
            do {
                try WAVRepair.repair(file)
                // 檔名是 <會議id>-<uuid>.wav；找不到會議就建一場新的
                let id = Int64(file.deletingPathExtension().lastPathComponent.split(separator: "-").first ?? "")
                if let id, var meeting = try db.meeting(id) {
                    let destination = Paths.audioDir.appendingPathComponent("\(id).wav")
                    try? FileManager.default.removeItem(at: destination)
                    try FileManager.default.moveItem(at: file, to: destination)
                    let original = meeting
                    do {
                        meeting.audioFile = destination.lastPathComponent
                        if meeting.title.isEmpty { meeting.title = String(localized: "復原的錄音") }
                        try db.updateMeeting(meeting)
                        try db.enqueue(id, kind: .transcribe)
                    } catch {
                        // 搬回 recording/、會議改回去，下次開啟再試（design §20.6）
                        try? FileManager.default.moveItem(at: destination, to: file)
                        try? db.updateMeeting(original)
                        throw error
                    }
                } else {
                    try Importer.importFile(file, options: ImportOptions(title: String(localized: "復原的錄音"), sourceName: String(localized: "復原的錄音.wav")),
                                            db: db, move: true)
                }
                noticeMessage = String(localized: "找到上次沒有正常結束的錄音，已經復原並開始轉錄。")
            } catch {
                log.error("recover recording failed: \(error.localizedDescription)")
            }
        }
        // 錄音中途當掉、連錄音檔都沒有的空會議（design §20.6）。直接查資料庫（這時 meetings 還沒載入）；
        // recording/ 裡還有錄音檔的會議是這次沒復原成功的，留著下次再試
        let remaining = Set(((try? FileManager.default.contentsOfDirectory(at: Paths.recordingDir, includingPropertiesForKeys: nil)) ?? [])
            .compactMap { Int64($0.deletingPathExtension().lastPathComponent.split(separator: "-").first ?? "") })
        for id in (try? db.emptyRecordingMeetings()) ?? [] where !remaining.contains(id) && recorder.meetingId != id {
            try? db.deleteMeeting(id)
        }
    }

    private func cleanUpPreviousRun() {
        if let leftovers = try? FileManager.default.contentsOfDirectory(at: Paths.tmpDir, includingPropertiesForKeys: nil) {
            leftovers.forEach { try? FileManager.default.removeItem(at: $0) }
        }
    }

    // MARK: 會議操作

    func reveal(_ id: Int64) {
        reload()
        showTrash = trash.contains { $0.id == id }
        selection = id
        expandToShow(id)
        openMainWindow?()
    }

    /// 會議連結 shiyin://open?meeting=…&t=…（design §44.5）：有時間點時切到逐字稿、從那裡開始，沒有時看紀錄
    func openMeetingLink(_ id: Int64, seconds: Double?, activate: Bool = true) {
        if activate { NSApp.activate() }
        guard (try? db.meeting(id)) != nil else {
            openMainWindow?()
            noticeMessage = String(localized: "找不到這場會議，可能已經刪掉了")
            return
        }
        reveal(id)
        guard let seconds else {
            tab = .summary
            return
        }
        tab = .transcript
        player.seek(to: seconds, play: false)
        if let segment = detail?.segmentId(at: seconds) { flashSegment(segment) }
    }

    func updateInfo(title: String, date: String, participants: String) {
        guard let id = selection else { return }
        perform { try db.updateInfo(id, title: title, date: date, participants: participants) }
    }

    /// 改會議語言（design §16.3）：之後的轉錄、整理、匯出都用新的語言，已經有的逐字稿和紀錄不會自動重做
    func setMeetingLanguage(_ language: MeetingLanguage) {
        guard let meeting = detail?.meeting, let id = meeting.id, meeting.meetingLanguage != language else { return }
        if recorder.isRecording && recorder.meetingId == id {
            // 錄音中：即時逐字稿也要換語言（跟自動偵測換語言同一條路，會一起更新資料庫）
            recorder.switchLanguage(to: language)
            noticeMessage = String(localized: "會議語言改成 \(language.name)，即時逐字稿也跟著換了")
            return
        }
        guard perform(.all, { try db.setLanguage(id, language) }) else { return }
        noticeMessage = String(localized: "會議語言改成 \(language.name)，要重新轉錄或整理的話，從「更多 → 重新處理」選")
    }

    /// 錄音中選「大約幾個人」（design §26.2）：錄完轉錄時用
    func setMinSpeakers(_ count: Int?) {
        guard let id = selection else { return }
        perform(.detail([.meeting])) { try db.setMinSpeakers(id, count) }
    }

    func setTemplate(_ templateId: String) {
        guard let id = detail?.meeting.id else { return }
        perform { try db.setTemplate(id, templateId: templateId) }
    }

    /// 「會議 → 移到垃圾桶…」：先記住是哪幾場（多選時是全部，R88），再問要不要刪
    func requestDelete() {
        let ids = multiSelected.isEmpty ? [selection].compactMap { $0 } : multiSelected
        guard !ids.isEmpty else { return }
        deleteTargets = ids
        confirmDelete = true
    }

    /// 照公司規定清掉舊的錄音、會議（R142.2）：錄音中、還有工作的會議不動；正在看的那場錄音被刪時停止播放
    @discardableResult
    func applyDeviceRetention(now: Date = Date()) -> CompanyPolicy.RetentionResult? {
        guard let policy = CompanyPolicy.account?.deviceRetention else { return nil }
        let skip: Set<Int64> = recorder.isRecording ? Set([recorder.meetingId].compactMap { $0 }) : []
        guard let result = try? CompanyPolicy.applyRetention(db: db, policy: policy, skip: skip, now: now) else { return nil }
        guard !result.audioRemoved.isEmpty || !result.trashed.isEmpty else { return result }
        log.info("device retention: \(result.audioRemoved.count) audio removed, \(result.trashed.count) meetings trashed")
        if let current = selection, result.audioRemoved.contains(current) || result.trashed.contains(current) { player.unload() }
        if let current = selection, result.trashed.contains(current) { selection = nil }
        reload()
        return result
    }

    func moveToTrash(_ id: Int64) { moveToTrash([id]) }

    /// 移到垃圾桶（R9.3）；多選時一起移（R88.2），正在錄音的那場跳過
    func moveToTrash(_ ids: [Int64]) {
        let recording = recorder.isRecording ? recorder.meetingId : nil
        if let recording, ids.contains(recording) {
            errorMessage = ids.count == 1 ? String(localized: "這場會議還在錄音，請先停止錄音再移到垃圾桶")
                                          : String(localized: "還在錄音的那場會議沒有移到垃圾桶，請先停止錄音")
        }
        // 已經在垃圾桶裡就不再處理，不然 30 天的期限會重新計算
        let targets = ids.filter { $0 != recording && (try? db.meeting($0))?.deletedAt == nil }
        guard !targets.isEmpty else { return }
        let order = meetingGroups.flatMap(\.rows).map(\.id)
        targets.forEach { runner.cancel(meetingId: $0) }
        // 沒寫進去（例如磁碟滿了）：會議還在原處，不停止播放、不換選取、不說已經移走
        guard perform(.all, { for id in targets { try db.setTrashed(id, true) } }) else { return }
        selectedMeetings = []
        // 正在看的那場移走了：停止播放、改選側欄的下一場（R9.3）
        if let current = selection, targets.contains(current) {
            player.unload()
            selection = MeetingNeighbor.after(current, in: order, removing: Set(targets))
        }
        noticeMessage = targets.count == 1 ? String(localized: "已移到垃圾桶，30 天內都可以還原")
                                           : String(localized: "已把 \(targets.count) 場會議移到垃圾桶，30 天內都可以還原")
    }

    func restore(_ id: Int64) { restore([id]) }

    /// 還原（多選時一起，R88）：回到會議列表，選取還原的那幾場
    func restore(_ ids: [Int64]) {
        guard let first = ids.first else { return }
        perform { for id in ids { try db.setTrashed(id, false) } }
        showTrash = false
        selection = first
        if ids.count > 1 { selectedMeetings = Set(ids) }
    }

    func deletePermanently(_ id: Int64) { deletePermanently([id]) }

    /// 永久刪除（垃圾桶裡的「永久刪除」，多選時一起，R88）
    func deletePermanently(_ ids: [Int64]) {
        let meetings = ids.compactMap { try? db.meeting($0) }.filter { !(recorder.isRecording && recorder.meetingId == $0.id) }
        guard !meetings.isEmpty else { return }
        for meeting in meetings {
            runner.cancel(meetingId: meeting.id!)
            if selection == meeting.id { player.unload() }
        }
        perform {
            for meeting in meetings {
                try db.deleteMeeting(meeting.id!)
                if meeting.hasAudio { try? FileManager.default.removeItem(at: meeting.audioURL) }
                TranscriptTranslation.removeCache(meetingId: meeting.id!)
            }
            purgeExpiredEdits()
        }
        selectedMeetings = []
    }

    /// 清空垃圾桶（R88.3）
    func emptyTrash() {
        deletePermanently(trash.map(\.id))
    }

    private func purgeExpiredTrash() {
        for meeting in (try? db.expiredTrash(olderThan: 30)) ?? [] {
            try? db.deleteMeeting(meeting.id!)
            if meeting.hasAudio { try? FileManager.default.removeItem(at: meeting.audioURL) }
            TranscriptTranslation.removeCache(meetingId: meeting.id!)
        }
    }

    func cancelJobs() {
        guard let id = selection else { return }
        runner.cancel(meetingId: id)
    }

    // MARK: 先轉錄這場（design §96.2、R122）

    /// 這場會議排在轉錄隊伍的第幾個（0 是下一個；不算正在轉的那場）；沒有在排隊等轉錄是 nil
    func queuePosition(_ meetingId: Int64) -> Int? { transcribeQueue.firstIndex(of: meetingId) }

    /// 選到的會議裡排隊等轉錄的那幾場；它們已經是隊伍最前面那幾場（按了也不會變）時是空的
    func prioritizeTargets(_ ids: [Int64]) -> [Int64] {
        let wanted = Set(ids)
        let targets = transcribeQueue.filter { wanted.contains($0) }
        return Set(transcribeQueue.prefix(targets.count)) == Set(targets) ? [] : targets
    }

    /// 選單、多選畫面的按鈕上的字（design §96.3）；不能做（沒有排隊的、已經在最前面）是 nil
    func prioritizeTitle(_ ids: [Int64]) -> String? {
        let targets = prioritizeTargets(ids)
        if targets.isEmpty { return nil }
        if ids.count == 1 { return String(localized: "先轉錄這場") }
        return targets.count == ids.count ? String(localized: "先轉錄這 \(targets.count) 場") : String(localized: "先轉錄其中排隊的 \(targets.count) 場")
    }

    /// 選到的會議排隊中的轉錄排到最前面：目前正在轉的不中斷，轉完接著轉這幾場。announce：選單來的才提示（會議頁那一條本身會變）
    func prioritizeTranscription(_ ids: [Int64], announce: Bool) {
        let targets = prioritizeTargets(ids)
        guard !targets.isEmpty else { return }
        do {
            try db.prioritizeTranscription(targets)
        } catch {
            errorMessage = error.localizedDescription
            return
        }
        reload()
        runner.wake()
        guard announce else { return }
        if targets.count == 1, let meeting = meetings.first(where: { $0.id == targets[0] })?.meeting {
            noticeMessage = String(localized: "「\(meeting.displayTitle)」排在下一個轉錄")
        } else {
            noticeMessage = String(localized: "這 \(targets.count) 場排到最前面，接著轉錄")
        }
    }

    func retry() {
        guard let id = selection, let job = detail?.latestJob, job.status == .failed || job.status == .cancelled else { return }
        // 整理工具還沒準備好時重試也一樣會失敗（R46.2）：說原因
        if job.kind.usesSummarizer, let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        perform { try db.enqueue(id, kind: job.kind, payload: job.payload) }
        runner.wake()
    }

    /// 重新轉錄、重新整理、檢查聽錯的字、復原上一版之前再擋一次：工具列和選單的停用狀態可能沒有更新，
    /// 不擋的話會在處理中重複排工作（多花整理工具的額度），或替垃圾桶裡的會議跑
    private func readyForAction(_ id: Int64) -> Bool {
        if detail?.meeting.deletedAt != nil {
            noticeMessage = String(localized: "垃圾桶裡的會議要先還原才能操作")
            return false
        }
        if recorder.isRecording && recorder.meetingId == id {
            noticeMessage = String(localized: "這場會議還在錄音")
            return false
        }
        // 正在套用編輯會議（接錄音要幾秒到幾十秒）也算：這時重新轉錄會用舊的錄音跑完，把編輯後的逐字稿蓋回去
        if detailStatus?.isActive == true || applyingEdit == id {
            noticeMessage = String(localized: "這場會議還在處理中，完成後再試一次")
            return false
        }
        return true
    }

    func retranscribe() {
        guard let id = selection, readyForAction(id) else { return }
        guard detail?.meeting.hasAudio == true else {
            noticeMessage = String(localized: "這場會議沒有錄音，沒辦法重新轉錄")
            return
        }
        perform { try db.enqueue(id, kind: .transcribe) }
        runner.wake()
    }

    /// 「更多 → 重新辨識說話者…」（design §23.4）：按下時檢查能不能做（R22.4），可以才打開選人數的視窗
    func requestRediarize() {
        guard let id = selection, readyForAction(id) else { return }
        if let problem = rediarizeProblem(id) {
            noticeMessage = problem
            return
        }
        rediarizeMeetingId = id
        showRediarizeSheet = true
    }

    private func rediarizeProblem(_ id: Int64) -> String? {
        guard let detail, detail.meeting.id == id else { return nil }
        if !detail.meeting.hasAudio { return String(localized: "這場會議沒有錄音，沒辦法重新辨識說話者") }
        if !detail.segments.contains(where: { $0.kind == "final" }) { return String(localized: "還沒有正式逐字稿，轉錄完成後再試一次") }
        if detail.segments.contains(where: { $0.channel != nil }) { return String(localized: "這場會議是分聲道轉錄的，請用「重新轉錄」") }
        if (try? db.hasActiveJob(id, kind: .rediarize)) == true { return String(localized: "已經在重新辨識說話者了") }
        return nil
    }

    /// 選人數的視窗按「開始」（DEBUG 的 rediarize 也用這個）：記住人數（R22.3），排重新辨識的工作
    func rediarize(meetingId: Int64, minSpeakers: Int?) {
        perform { try db.setMinSpeakers(meetingId, minSpeakers); try db.enqueue(meetingId, kind: .rediarize) }
        runner.wake()
    }

    // MARK: 說話者的修正（design §24、R23）

    /// 轉錄或重新辨識說話者時不能改：完成時會整份寫回段落的說話者
    private func speakerEditProblem(_ id: Int64, transcript: Bool = false) -> String? {
        if detail?.meeting.deletedAt != nil { return String(localized: "垃圾桶裡的會議要先還原才能操作") }
        if detailStatus?.isActive == true || (try? db.hasActiveJob(id, kind: .rediarize)) == true {
            return transcript ? String(localized: "正在處理這場會議，完成後才能修改逐字稿") : String(localized: "正在處理這場會議，完成後才能改說話者")
        }
        return nil
    }

    /// 從某一句分成兩場（R90、design §64）：走編輯會議的套用（整場保留、在這句切開），所以一樣能還原（D180）
    func splitMeeting(at segmentId: Int64) {
        guard let id = selection, let detail, let segment = detail.segments.first(where: { $0.id == segmentId }) else { return }
        let cut = (segment.start * 100).rounded() / 100
        guard cut > 0 else { return }
        let end = max(Double(detail.meeting.durationSeconds ?? 0), player.duration,
                      detail.segments.map(\.end).max() ?? 0, ((try? db.segments(id, kind: "live")) ?? []).map(\.end).max() ?? 0)
        applyMeetingEdit(id, plan: EditPlan(pieces: [.init(meetingId: id, start: 0, end: end)]), cut: cut)
    }

    /// 「刪除這句」（R89、design §63）：不用確認，跟說話者的調整共用「復原」
    func deleteSegment(_ segmentId: Int64) {
        guard let id = selection, let segment = detail?.segments.first(where: { $0.id == segmentId }) else { return }
        if let problem = speakerEditProblem(id, transcript: true) {
            noticeMessage = problem
            return
        }
        let preview = segment.text.count > 12 ? String(segment.text.prefix(12)) + "…" : segment.text
        perform(.detail([.speakers, .segments, .corrections])) {
            if try db.deleteSegment(id, id: segmentId, label: String(localized: "刪除一句「\(preview)」")) {
                noticeMessage = String(localized: "已刪除這句。要復原的話，在逐字稿按右鍵選「復原」。")
            }
        }
    }

    /// 「合併到…」（R23.1）：from 說的話全部算 into 的；會議紀錄裡的名字跟著換
    func mergeSpeaker(_ from: Int, into: Int) {
        guard let id = selection else { return }
        if let problem = speakerEditProblem(id) {
            noticeMessage = problem
            return
        }
        guard let fromName = detail?.speakerName(from), let intoName = detail?.speakerName(into) else { return }
        let source = detail?.speakerSources[into]
        perform(.detail([.speakers, .segments, .meeting])) {
            guard try db.mergeSpeakers(id, from: from, into: into,
                                       label: String(localized: "把「\(fromName)」合併到「\(intoName)」")) != nil else { return }
            // 使用者取的名字：用合併後的聲紋重新學（自動帶入的名字不學，design §21.4）
            if AppSettings.voiceprints, source == "manual" || source == "suggestion" {
                try db.learnVoiceprint(id, idx: into, name: intoName, source: source ?? "manual")
            }
            noticeMessage = String(localized: "已把「\(fromName)」合併到「\(intoName)」。要復原的話，點說話者的名字選「復原」。")
        }
    }

    /// 「這句是誰說的」（R23.2）：to 是 nil 時新增一位說話者
    func reassignSegments(_ ids: [Int64], to idx: Int?) {
        guard let id = selection, !ids.isEmpty else { return }
        if let problem = speakerEditProblem(id) {
            noticeMessage = problem
            return
        }
        let target = idx.flatMap { detail?.speakerName($0) } ?? String(localized: "新的說話者")
        let label = ids.count == 1 ? String(localized: "把一句改成「\(target)」說的")
                                   : String(localized: "把 \(ids.count) 句改成「\(target)」說的")
        perform(.detail([.speakers, .segments])) {
            try db.reassignSegments(id, ids: ids, to: idx, label: label)
        }
    }

    /// 「拆成兩句…」（R70、design §46）：at 是 UTF-16 的位置，to 是後半句的說話者（nil 是新的說話者）
    func splitSegment(_ segmentId: Int64, at: Int, to idx: Int?) {
        guard let id = selection else { return }
        if let problem = speakerEditProblem(id) {
            noticeMessage = problem
            return
        }
        let target = idx.flatMap { detail?.speakerName($0) } ?? String(localized: "新的說話者")
        perform(.detail([.speakers, .segments, .corrections])) {
            if try db.splitSegment(id, id: segmentId, at: at, to: idx, label: String(localized: "把一句拆成兩句（後半句是「\(target)」說的）")) != nil {
                noticeMessage = String(localized: "已拆成兩句。要復原的話，在逐字稿按右鍵選「復原」。")
            }
        }
    }

    /// 「復原說話者的調整」（改名小視窗、逐字稿右鍵選單）：只復原最近一次合併或改句子
    func undoSpeakerEdit() {
        guard let id = selection else { return }
        if let problem = speakerEditProblem(id) {
            noticeMessage = problem
            return
        }
        guard let label = try? db.speakerUndoLabel(id) else {
            noticeMessage = String(localized: "沒有可以復原的說話者調整（改名、重新辨識說話者之後就不能復原之前的調整）")
            return
        }
        perform(.detail([.speakers, .segments, .meeting, .corrections])) {
            if try db.undoSpeakerEdit(id) { noticeMessage = String(localized: "已復原：\(label)") }
        }
    }

    /// 說話者可能分得不夠的提示（design §24.5）
    func dismissSpeakerHint() {
        guard let id = selection else { return }
        perform(.detail([.meeting])) { try db.dismissSpeakerHint(id) }
    }

    func resummarize() {
        guard let id = selection, readyForAction(id) else { return }
        if let detail, detail.segments.isEmpty && detail.meeting.userNotes.isEmpty {
            noticeMessage = String(localized: "還沒有逐字稿或筆記可以整理")
            return
        }
        guard AppSettings.provider != .none else {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API")
            return
        }
        // 沒登入、沒有 key…：不排，說原因（R45.4、design §34.2）
        if let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        documentsChanged.remove(id)
        screensChanged.remove(id)
        perform { try db.enqueue(id, kind: .summarize) }
        runner.wake()
    }

    /// 逐字稿「精簡」的「產生精簡版」（R96、design §70）：在輔助線跑，不發通知
    func generateCleanTranscript() {
        guard let id = selection, readyForAction(id) else { return }
        guard AppSettings.provider != .none else {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API")
            return
        }
        if let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        if (try? db.hasActiveJob(id, kind: .clean)) == true { return }
        perform { try db.enqueue(id, kind: .clean) }
        runner.wake()
    }

    /// 正在產生這場會議的精簡版：進度（0～1，還沒開始是 nil）
    func cleaningProgress(_ meetingId: Int64) -> Double?? {
        if let running = runner.running[.assist], running.job.kind == .clean, running.job.meetingId == meetingId { return .some(running.progress) }
        if (try? db.hasActiveJob(meetingId, kind: .clean)) == true { return .some(nil) }
        return nil
    }

    /// 「人物」的「產生每個人的重點」（R92、design §66）：只補上這一段，摘要、決議、待辦這些段落不動
    func generatePeopleNotes() {
        guard let id = selection, readyForAction(id) else { return }
        guard AppSettings.provider != .none else {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API")
            return
        }
        if let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        let payload = String(decoding: (try? JSONEncoder().encode(SummarizePayload(people: true))) ?? Data(), as: UTF8.self)
        perform { try db.enqueue(id, kind: .summarize, payload: payload) }
        runner.wake()
    }

    /// 「再找不確定的地方」（R114、design §88）：整理工具再找一次要確認的地方，只加待確認，其他段落不動
    func findMoreReview() {
        guard let id = selection, readyForAction(id) else { return }
        guard detail?.notes != nil else {
            noticeMessage = String(localized: "還沒有會議紀錄，整理完才能再找不確定的地方")
            return
        }
        guard AppSettings.provider != .none else {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API")
            return
        }
        if let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        reviewFinished.remove(id)
        let payload = String(decoding: (try? JSONEncoder().encode(SummarizePayload(review: true))) ?? Data(), as: UTF8.self)
        perform { try db.enqueue(id, kind: .summarize, payload: payload) }
        runner.wake()
    }

    // MARK: 版本紀錄（R115、design §89）

    /// 「版本紀錄」選單：目前的在最上面，再來由新到舊；正在看的那一版打勾
    func notesVersionMenu() -> [MenuEntry] {
        guard let id = selection else { return [] }
        return ((try? db.notesHistory(id)) ?? []).map { entry in
            let shown = viewingNotes.map { $0.versionId == entry.versionId } ?? entry.isCurrent
            let label = entry.isCurrent ? String(localized: "\(notesVersionLabel(entry))（目前）") : notesVersionLabel(entry)
            return MenuEntry.action(label, icon: shown ? "checkmark" : nil, shortcut: notesVersionTime(entry)) { [weak self] in
                self?.viewingNotes = entry.isCurrent ? nil : entry
            }
        }
    }

    /// 一版的說明：用的範本（知道的話）・怎麼來的（最舊的一版寫「第一版」）。
    /// 怎麼來的是存檔當時的文字（資料庫裡的原因）：簡體介面轉成簡體（design §48.2）
    func notesVersionLabel(_ entry: NotesHistoryEntry) -> String {
        let template = entry.templateId.map { id in templates.first { $0.id == id }?.displayName ?? String(localized: "已刪除的範本") }
        let origin = entry.origin.map { MeetingLanguage.simplifiedInterface ? ChineseScript.toSimplifiedUI($0) : $0 } ?? String(localized: "第一版")
        return [template, origin].compactMap { $0 }.joined(separator: "・")
    }

    /// 一版是什麼時候的：「11月24日 下午3:30」這類（系統的格式），最舊的一版不知道
    func notesVersionTime(_ entry: NotesHistoryEntry) -> String? {
        entry.time.flatMap { try? Date($0, strategy: .iso8601) }?.formatted(.dateTime.month().day().hour().minute())
    }

    /// 「改用這一版」（R115.3）：那一版變成目前的紀錄，原本的留成一版
    func useViewedNotesVersion() {
        guard let id = selection, let versionId = viewingNotes?.versionId, readyForAction(id) else { return }
        viewingNotes = nil
        perform {
            if try db.useNotesVersion(id, versionId: versionId) { noticeMessage = String(localized: "已改用這一版，原本的版本留在版本紀錄裡") }
        }
    }

    func undoNotes() {
        guard let id = selection, readyForAction(id) else { return }
        perform {
            if try !db.undoNotes(id) { noticeMessage = String(localized: "沒有上一版可以復原") }
        }
    }

    /// 手動編輯會議紀錄（R6.6）
    /// 編輯器按「完成」或關掉時存檔。編輯期間會議紀錄被別的工作改過的話提醒一下：舊的那一版還在版本紀錄裡
    func finishNotesEdit(_ draft: MeetingNotes, base: MeetingNotes?, meetingId: Int64, automatically: Bool = false) {
        guard draft != base else { return }
        if let base, let current = try? db.meeting(meetingId)?.decodedNotes, current != base {
            noticeMessage = String(localized: "編輯期間會議紀錄有更新，已用你改的版本存檔；按「編輯」旁的「復原上一版」可以找回更新的內容")
        } else if automatically {
            noticeMessage = String(localized: "已儲存剛才編輯的會議紀錄")
        }
        saveEditedNotes(draft, meetingId: meetingId)
    }

    /// meetingId 要明確給：編輯器關掉時（切到別場會議、錄音停止後自動跳到那場），selection 可能已經是別場
    func saveEditedNotes(_ notes: MeetingNotes, meetingId: Int64) {
        guard let current = try? db.meeting(meetingId)?.decodedNotes, notes != current else { return }
        perform { try db.saveNotes(meetingId, notes: notes, by: nil, reason: String(localized: "手動編輯")) }
    }

    /// 回傳是否送出成功；失敗時畫面上的回答要留著
    @discardableResult
    func submitReview(answers: [Int: String], dismissed: Set<Int>) -> Bool {
        guard let id = selection, let detail, let notes = detail.notes, readyForAction(id) else { return false }
        let language = detail.meeting.meetingLanguage
        // 回答分三類（design §31.3）：確認（是非題回答「是」、沒填答案）和略過直接從紀錄移除，不送整理工具（R41.4、D103）；
        // 只有要改內容的回答（打字的、「不是」）才送整理工具依回答修正
        var confirmed: Set<Int> = []
        var dismissed = dismissed
        var modified: [(Int, ReviewAnswer)] = []
        for (index, text) in answers {
            let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty, !dismissed.contains(index), notes.reviewItems.indices.contains(index) else { continue }
            let item = notes.reviewItems[index]
            if let choice = YesNoAnswer(trimmed, language: language), choice.isYes == true {
                confirmed.insert(index)
            } else if let choice = YesNoAnswer(trimmed, language: language), choice.isYes == false, choice.correction.isEmpty {
                dismissed.insert(index)   // 「不是」沒填答案：有問題但不知道對的是什麼，跟略過一樣（R41.4）
            } else {
                modified.append((index, ReviewAnswer(time: item.time, question: item.question, answer: trimmed)))
            }
        }
        let answered = modified.sorted { $0.0 < $1.0 }.map(\.1)
        if !answered.isEmpty && AppSettings.provider == .none {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，沒辦法依回答修正。請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，沒辦法依回答修正。請先到設定改成 Claude、Codex 或 API")
            return false
        }
        if !answered.isEmpty, let problem = AppSettings.summarizerProblem {
            errorMessage = problem.message
            return false
        }
        perform {
            if !confirmed.isEmpty || !dismissed.isEmpty { try db.resolveReviewItems(id, confirmed: confirmed, dismissed: dismissed) }
            if !answered.isEmpty {
                let payload = String(decoding: try JSONEncoder().encode(RevisePayload(answers: answered)), as: UTF8.self)
                try db.enqueue(id, kind: .revise, payload: payload)
            }
        }
        runner.wake()
        // 題目都處理完時紀錄頂部可以接著再找（R114.5）；還有題目、校稿還沒好時畫面不顯示
        reviewFinished.insert(id)
        // 匿名統計（R41.7）：只記題數
        UsageStats.shared.reviewed(answered: answered.count, confirmed: confirmed.count,
                                   skipped: dismissed.filter { notes.reviewItems.indices.contains($0) }.count)
        return true
    }

    func updateSegment(_ segmentId: Int64, text: String) {
        perform(.segments([segmentId])) { try db.updateSegmentText(segmentId, text: text) }
    }

    // MARK: 逐字稿校正（design §17.4）

    /// 手動檢查可能聽錯的字（「更多」選單）
    func checkTranscript() {
        guard let id = selection, readyForAction(id) else { return }
        if detail?.segments.isEmpty != false {
            noticeMessage = String(localized: "還沒有逐字稿可以檢查")
            return
        }
        guard AppSettings.provider != .none else {
            errorMessage = AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API")
            return
        }
        if let problem = AppSettings.summarizerProblem { errorMessage = problem.message; return }
        perform { try db.enqueue(id, kind: .correct) }
        runner.wake()
    }

    /// 這幾則校正改到的段落（只重讀這幾段，design §21.12）
    private func segmentIds(ofCorrections ids: [Int64]) -> [Int64] {
        let wanted = Set(ids)
        return Array(Set(detail?.corrections.filter { $0.id.map(wanted.contains) ?? false }.map(\.segmentId) ?? []))
    }

    func acceptCorrection(_ id: Int64) {
        perform(.segments(segmentIds(ofCorrections: [id]), [.corrections])) {
            if try !db.acceptCorrection(id) {
                noticeMessage = String(localized: "這一段已經改過，找不到建議要改的文字")
            }
        }
    }

    func rejectCorrection(_ id: Int64) {
        perform(.detail([.corrections])) { try db.rejectCorrection(id) }
    }

    func revertCorrection(_ id: Int64) {
        perform(.segments(segmentIds(ofCorrections: [id]), [.corrections])) {
            if try !db.revertCorrection(id) {
                noticeMessage = String(localized: "這一段已經改過，沒辦法還原")
            }
        }
    }

    func acceptAllCorrections() {
        guard let pending = detail?.corrections.filter({ $0.status == "pending" }) else { return }
        acceptCorrections(pending.compactMap(\.id))
    }

    func rejectAllCorrections() {
        guard let pending = detail?.corrections.filter({ $0.status == "pending" }) else { return }
        rejectCorrections(pending.compactMap(\.id))
    }

    /// 同一個詞的每一處一起接受或忽略（design §21.11、R20.2）
    func acceptCorrections(_ ids: [Int64]) {
        perform(.segments(segmentIds(ofCorrections: ids), [.corrections])) {
            let failed = try db.acceptCorrections(ids)
            if failed > 0 { noticeMessage = String(localized: "有 \(failed) 則建議的段落已經改過，沒有套用") }
        }
    }

    func rejectCorrections(_ ids: [Int64]) {
        perform(.detail([.corrections])) { try db.rejectCorrections(ids) }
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

    /// source：manual（使用者改名）或 suggestion（套用 AI 猜的名字，design §21.5）。
    /// learnVoice：要不要用這段聲音認他（R130.1）；nil 照這位說話者上次的選擇（套用建議、待確認傳 true，R130.3）
    func renameSpeaker(_ idx: Int, to name: String, source: String = "manual", learnVoice: Bool? = nil) {
        guard let id = selection else { return }
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        // 清空就回到預設名稱，用會議語言（會帶進會議紀錄和匯出），不是介面語言
        let language = detail?.meeting.meetingLanguage ?? .zh
        let fallback = language.defaultSpeaker(idx)  // l10n-skip
        let name = trimmed.isEmpty ? fallback : trimmed
        let old = detail?.speakers[idx]
        perform(.detail([.speakers, .meeting])) {
            try db.renameSpeaker(id, idx: idx, name: name)
            // 記住這個人的聲音（design §21.4）；改回預設名稱就忘掉這場會議的這一份
            if AppSettings.voiceprints {
                try db.learnVoiceprint(id, idx: idx, name: name, source: source, learn: learnVoice ?? (detail?.speakerVoice[idx]?.learn ?? true))
            }
            try db.clearSpeakerSuggestion(id, idx: idx)
            // 會議紀錄裡的舊名字換成新名字（design §21.6）
            if let old { try db.replaceSpeakerNameInNotes(id, from: old, to: name) }
        }
    }

    /// 「不是他」：聲紋自動帶入的名字不對，回到預設名稱（design §21.4）；會議紀錄裡的名字也換回去
    func rejectVoiceprintMatch(_ idx: Int) {
        guard let id = selection else { return }
        let language = detail?.meeting.meetingLanguage ?? .zh
        let fallback = language.defaultSpeaker(idx)  // l10n-skip
        let old = detail?.speakers[idx]
        perform(.detail([.speakers, .meeting])) {
            try db.rejectVoiceprintMatch(id, idx: idx, defaultName: fallback)
            if let old { try db.replaceSpeakerNameInNotes(id, from: old, to: fallback) }
        }
    }

    // MARK: 猜說話者的建議（design §21.5、R19.2）

    func applySpeakerSuggestion(_ idx: Int) {
        guard let suggestion = detail?.speakerSuggestions[idx] else { return }
        renameSpeaker(idx, to: suggestion.name, source: "suggestion", learnVoice: true)
    }

    func applyAllSpeakerSuggestions() {
        for idx in (detail?.speakerSuggestions.keys.sorted() ?? []) { applySpeakerSuggestion(idx) }
    }

    func dismissSpeakerSuggestion(_ idx: Int) {
        guard let id = selection else { return }
        perform(.detail([.speakers])) { try db.clearSpeakerSuggestion(id, idx: idx) }
    }

    /// 待確認的說話者題目送出（R33.2、design §27）：回答是 YesNoAnswer 的文字（依會議語言）。
    /// 是 = 套用建議；不是而且有名字 = 改成那個名字；不是沒填、略過 = 清掉建議；還沒選的不動
    func answerSpeakerQuestions(_ answers: [Int: String], skipped: Set<Int>) {
        guard let detail else { return }
        let language = detail.meeting.meetingLanguage
        for idx in detail.speakerSuggestions.keys.sorted() {
            if skipped.contains(idx) {
                dismissSpeakerSuggestion(idx)
                continue
            }
            guard let choice = YesNoAnswer(answers[idx] ?? "", language: language), let yes = choice.isYes else { continue }
            let name = choice.correction.trimmingCharacters(in: .whitespacesAndNewlines)
            if yes {
                applySpeakerSuggestion(idx)
            } else if !name.isEmpty {
                renameSpeaker(idx, to: name, learnVoice: true)   // 待確認回答的照舊會學（R130.3）
            } else {
                dismissSpeakerSuggestion(idx)
            }
        }
    }

    // MARK: 偵測線上會議（design §21.7、R19.4）

    @ObservationIgnored let meetingDetector = MeetingDetector()

    /// 有通知權限就發通知（帶按鈕），沒有就用不搶焦點的浮動視窗
    func showMeetingPrompt(_ prompt: MeetingDetector.Prompt) {
        // 會議好像結束了：倒數完自動停止錄音（R95、design §69）
        if case .stop = prompt, AppSettings.autoStopOnMeetingEnd { startMeetingEndCountdown() }
        // 錄音島打開時由島顯示，取代右上角的浮動視窗和通知（design §57.2、R81.3）
        if RecordingIsland.isEnabled {
            showMeetingPanel(prompt, island: true)
            return
        }
        Task {
            if await notifier.isAuthorized() {
                notifier.meetingPrompt(prompt)
            } else {
                showMeetingPanel(prompt)
            }
        }
    }

    private func showMeetingPanel(_ prompt: MeetingDetector.Prompt, island: Bool = false) {
        let show: (MeetingDetector.Prompt, [(id: String, title: String, action: () -> Void)], String) -> Void = island
            ? { RecordingIsland.shared.showPrompt($0, actions: $1, message: $2) }
            : { MeetingPromptPanel.shared.show($0, actions: $1, message: $2) }
        switch prompt {
        case .start(let app):
            show(prompt, [
                ("later", String(localized: "這次不用"), {}),
                // 名稱長的 app（Microsoft Teams）放進按鈕會被截掉；訊息裡已經有 app 的名字
                ("mute", String(localized: "不要再提醒這個 app"), { MeetingDetector.mute(app.bundleID) }),
                ("start", String(localized: "開始錄音"), { [weak self] in self?.startRecording() }),
            ], String(localized: "\(app.name) 正在開會，要開始錄音嗎？"))
        case .stop:
            let actions: [(id: String, title: String, action: () -> Void)] = [
                ("continue", String(localized: "繼續錄"), { [weak self] in self?.cancelMeetingEndCountdown() }),
                ("stop", String(localized: "停止並轉錄"), { [weak self] in self?.cancelMeetingEndCountdown(); self?.recorder.stop() }),
            ]
            if let deadline = meetingEndDeadline {
                let countdown: (Int) -> String = { String(localized: "會議好像結束了，\($0) 秒後自動停止錄音") }
                if island {
                    RecordingIsland.shared.showPrompt(prompt, actions: actions, message: countdown(AppSettings.meetingEndCountdown),
                                                      deadline: deadline, countdown: countdown)
                } else {
                    MeetingPromptPanel.shared.show(prompt, actions: actions, message: countdown(AppSettings.meetingEndCountdown))
                }
            } else {
                show(prompt, actions, String(localized: "會議好像結束了，要停止錄音嗎？"))
            }
        }
    }

    /// 會議結束的倒數（R95）：時間到時還在錄同一場、會議 app 沒有又開始用麥克風，就停止並轉錄
    @ObservationIgnored private var meetingEndTask: Task<Void, Never>?
    private(set) var meetingEndDeadline: Date?

    private func startMeetingEndCountdown() {
        meetingEndTask?.cancel()
        let seconds = AppSettings.meetingEndCountdown
        let meetingId = recorder.meetingId
        meetingEndDeadline = Date().addingTimeInterval(TimeInterval(seconds))
        meetingEndTask = Task { [weak self] in
            // 每秒看一次：錄音已經停了（按了停止、別的原因）就收起倒數
            for _ in 0..<seconds {
                try? await Task.sleep(for: .seconds(1))
                guard !Task.isCancelled, let self else { return }
                if !self.recorder.isRecording || self.recorder.meetingId != meetingId { break }
            }
            guard !Task.isCancelled, let self else { return }
            self.meetingEndDeadline = nil
            RecordingIsland.shared.closePrompt()
            MeetingPromptPanel.shared.close()
            guard self.recorder.isRecording, self.recorder.meetingId == meetingId, !self.meetingDetector.meetingAppActive,
                  let id = meetingId else { return }
            let title = (try? self.db.meeting(id))?.displayTitle ?? ""
            log.info("meeting ended, auto-stopping the recording after \(seconds)s")
            self.recorder.stop()
            self.notifier.meetingEndStopped(meetingId: id, title: title)
        }
    }

    private func cancelMeetingEndCountdown() {
        meetingEndTask?.cancel()
        meetingEndTask = nil
        meetingEndDeadline = nil
    }

    /// 通知上的按鈕
    func handleMeetingAction(_ action: String, bundle: String) {
        switch action {
        case "start": startRecording()
        case "mute": MeetingDetector.mute(bundle)
        case "stop": cancelMeetingEndCountdown(); recorder.stop()
        case "continue": cancelMeetingEndCountdown()
        default: break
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

    // MARK: 認識的人（設定頁，design §21.4）

    var people: [PersonSummary] = []
    /// 側欄是會議還是人物、選了哪個人、人物列表（design §60.2）。不記在設定：每次打開拾音都從會議開始
    var sidebarMode: SidebarMode = .meetings
    var selectedPerson: Int64?
    var peopleOverview: [PersonOverview] = []
    /// 移除一個人的確認（R85.7、design §60.2）
    var confirmRemovePerson: Int64?
    /// 每一種東西都能直接改、刪（R100、design §74）：刪除資料夾的確認、正在就地改的那一條紀錄
    var confirmDeleteFolder: Int64?
    var editingNoteItem: NoteItemRef?

    func reloadPeople() {
        people = (try? db.peopleSummaries()) ?? []
        reloadPeopleOverview()
    }

    func renamePerson(_ id: Int64, to name: String) {
        perform { try db.renamePerson(id, to: name) }
        reloadPeople()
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

    // MARK: 匯入其他格式（R3.3～R3.5）

    /// 解開封包、複製錄音在背景做（design §21.13、R20.4）
    func importPackage(_ url: URL) {
        let (db, folder) = (db, currentFolder)
        importingCount += 1
        Task {
            defer { importingCount -= 1 }
            do {
                let meeting = try await Task.detached(priority: .userInitiated) {
                    try MeetingPackage.importPackage(url, db: db, folder: folder)
                }.value
                reload()
                showTrash = false
                selection = meeting.id
                noticeMessage = String(localized: "已匯入「\(meeting.displayTitle)」")
            } catch {
                errorMessage = error.localizedDescription
            }
        }
    }

    func importTranscript(_ url: URL) {
        let accessing = url.startAccessingSecurityScopedResource()
        defer { if accessing { url.stopAccessingSecurityScopedResource() } }
        guard let text = (try? String(contentsOf: url, encoding: .utf8)) ?? (try? String(contentsOf: url, encoding: .utf16)) else {
            errorMessage = String(localized: "讀不到「\(url.lastPathComponent)」")
            return
        }
        let parsed = TranscriptImporter.parse(text, ext: url.pathExtension.lowercased())
        guard !parsed.segments.isEmpty else {
            errorMessage = String(localized: "「\(url.lastPathComponent)」裡沒有可以用的逐字稿內容")
            return
        }
        do {
            let meeting = try db.insertMeeting(Meeting(
                meetingDate: Importer.inferDate(filename: url.lastPathComponent, modified: Importer.modificationDate(url)),
                sourceFilename: url.lastPathComponent, templateId: AppSettings.defaultTemplate, source: "transcript",
                folderId: currentFolder, language: AppSettings.defaultMeetingLanguage.rawValue),
                audioExtension: nil)
            let id = meeting.id!
            try db.saveTranscript(id, segments: parsed.segments.enumerated().map { i, s in
                Segment(meetingId: id, seq: i, start: s.start, end: s.end, text: s.text, lowConfidence: false, speaker: nil, kind: "final")
            }, duration: Int(parsed.segments.last?.end ?? 0), speakerCount: 0)
            if AppSettings.autoSummarize && AppSettings.summarizerReady { try db.enqueue(id, kind: .summarize) }
            runner.wake()
            reload()
            showTrash = false
            selection = id
        } catch {
            errorMessage = error.localizedDescription
        }
    }

    /// Markdown 當成使用者筆記：有選會議就加到那場，沒有就建一場新的（R3.5）
    func importMarkdownNotes(_ urls: [URL]) {
        for url in urls {
            let accessing = url.startAccessingSecurityScopedResource()
            defer { if accessing { url.stopAccessingSecurityScopedResource() } }
            guard let text = try? String(contentsOf: url, encoding: .utf8) else { continue }
            if let id = selection, let meeting = try? db.meeting(id) {
                let merged = meeting.userNotes.isEmpty ? text : meeting.userNotes + "\n\n" + text
                perform { try db.updateUserNotes(id, merged) }
                tab = .transcript
                userNotesExpanded = true
            } else if let meeting = try? db.insertMeeting(Meeting(
                meetingDate: DateText.string(Date()), sourceFilename: url.lastPathComponent, userNotes: text, source: "transcript",
                folderId: currentFolder, language: AppSettings.defaultMeetingLanguage.rawValue),
                audioExtension: nil) {
                perform { try db.updateUserNotes(meeting.id!, text) }
                selection = meeting.id
                tab = .transcript
                userNotesExpanded = true
            }
        }
    }

    // MARK: 匯出（R7）

    func openExportSheet() {
        exportMeetingId = selection
        showExportSheet = true
    }

    /// 依會議 id 從資料庫讀要匯出的資料；會議已經被永久刪除時丟出錯誤（design §20.9）
    func exportBundle(meetingId: Int64) throws -> ExportBundle {
        guard let meeting = try db.meeting(meetingId) else { throw ExportError.meetingGone }
        return ExportBundle(meeting: meeting, segments: try db.segments(meetingId),
                            speakers: Dictionary(uniqueKeysWithValues: try db.speakers(meetingId).map { ($0.idx, $0.name) }),
                            bookmarks: try db.bookmarks(meetingId), notes: meeting.decodedNotes, documents: try db.documents(meetingId),
                            screens: try db.screens(meetingId), folderName: folderName(meeting.folderId))
    }

    func exportBundle() -> ExportBundle? {
        guard let d = detail else { return nil }
        return ExportBundle(meeting: d.meeting, segments: d.segments, speakers: d.speakers, bookmarks: d.bookmarks, notes: d.notes,
                            documents: d.documents, screens: d.screens, folderName: folderName(d.meeting.folderId))
    }

    /// 寫出檔案。
    /// progress：完成的比例（R120、design §94），只有錄音、封包會回報，在背景的執行緒呼叫。
    /// 取消（Task.cancel）時刪掉寫到一半的檔案（md 連同旁邊的畫面資料夾），丟 CancellationError
    /// translations：逐字稿附上翻譯（R132.10，原文 → 譯文）；nil 時輸出不變
    func export(_ item: ExportItem, format: String, times: Bool, speakers: Bool, meetingId: Int64, to url: URL,
                translations: [String: String]? = nil, progress: (@Sendable (Double) -> Void)? = nil) async throws {
        let b = try exportBundle(meetingId: meetingId)
        let before = ExportFileStamp(url)
        do {
            try await exportItem(item, b, format: format, times: times, speakers: speakers, translations: translations, to: url,
                                 progress: progress)
            try Task.checkCancellation()
        } catch {
            if error is CancellationError || Task.isCancelled {
                // 這次寫的才刪：存檔時選了取代的原本那份還沒被換掉就留著，連同它旁邊的畫面資料夾（圖片的檔名跟這次的一樣）
                if ExportFileStamp(url) != before {
                    try? FileManager.default.removeItem(at: url)
                    if format == "md" && (item == .notes || item == .transcript) {
                        ScreenExport.removeFolder(b.screens, next: url, language: b.meeting.meetingLanguage)
                    }
                }
                throw CancellationError()
            }
            throw error
        }
    }

    private func exportItem(_ item: ExportItem, _ b: ExportBundle, format: String, times: Bool, speakers: Bool,
                            translations: [String: String]?, to url: URL, progress: (@Sendable (Double) -> Void)?) async throws {
        // 匯出浮水印（R142.4、design §114.4）：公司沒打開時是 nil，檔案跟原本一字不差
        let mark = ["pdf", "docx"].contains(format) ? CompanyPolicy.watermark() : nil
        switch item {
        case .notes:
            // 會議中的畫面（design §83.6）：最後一節；沒有畫面時跟以前一字不差
            switch format {
            case "pdf":
                try await HTML.pdf(ScreenExport.inlineImages(ExportScript.html(NotesExporter.html(b, screens: true), b), b.screens), to: url)
                if let mark { try PDFWatermark.apply(url, mark: mark) }
            case "docx":
                let data = try await Self.docxWithScreens(ExportScript.html(NotesExporter.html(b, screens: true), b), b.screens)
                try (mark.map { try DocxWatermark.apply(data, mark: $0) } ?? data).write(to: url)
            default:
                let folder = ScreenExport.folderName(for: url, language: b.meeting.meetingLanguage)
                try ExportScript.text(NotesExporter.markdown(b, screenFolder: folder), b).write(to: url, atomically: true, encoding: .utf8)
                try ScreenExport.writeFolder(b.screens, next: url, language: b.meeting.meetingLanguage)
            }
        case .mindMap:
            // 心智圖（design §42.4）：段落名稱跟著會議語言，同其他匯出
            guard let layout = MindMapExport.layout(b) else { throw ExportError.noNotes }
            let language = b.meeting.meetingLanguage
            switch format {
            case "svg": try MindMap.svg(layout, language: language).write(to: url, atomically: true, encoding: .utf8)
            case "pdf": try MindMapExport.pdf(layout, language: language, to: url)
            default:
                guard let data = MindMapExport.png(layout, language: language) else { throw ExportError.noNotes }
                try data.write(to: url)
            }
        case .transcript:
            if format == "docx" {
                let data = try await Self.docxWithScreens(ExportScript.html(TranscriptExporter.html(b, times: times, speakers: speakers, screens: true,
                                                                                                    translations: translations), b), b.screens)
                try (mark.map { try DocxWatermark.apply(data, mark: $0) } ?? data).write(to: url)
            } else {
                // 文字格式、封包在背景寫，長會議不卡住畫面（design §21.13）；Word、PDF 用非同步的 HTML 轉換。
                // md 在時間點插畫面、圖片放旁邊的資料夾（design §83.6）；txt、srt、vtt 不放
                let folder = format == "md" ? ScreenExport.folderName(for: url, language: b.meeting.meetingLanguage) : nil
                try await Task.detached(priority: .userInitiated) {
                    try ExportScript.text(TranscriptExporter.text(b, format: format, times: times, speakers: speakers, screenFolder: folder,
                                                                  translations: translations), b)
                        .write(to: url, atomically: true, encoding: .utf8)
                    if folder != nil { try ScreenExport.writeFolder(b.screens, next: url, language: b.meeting.meetingLanguage) }
                }.value
            }
        case .audio:
            try await AudioExporter.export(b, format: format, to: url, progress: progress)
        case .package:
            // 在背景的 Task 裡做：外面取消時把取消傳進去（ditto 會被停掉）
            let work = Task.detached(priority: .userInitiated) { try MeetingPackage.export(b, to: url, progress: progress) }
            try await withTaskCancellationHandler { try await work.value } onCancel: { work.cancel() }
        }
    }

    /// 檔案的修改時間和大小：匯出取消時分得出是不是這次寫的（R120.2）
    private struct ExportFileStamp: Equatable {
        let date: Date?
        let size: Int64?
        init?(_ url: URL) {
            guard let attributes = try? FileManager.default.attributesOfItem(atPath: url.path) else { return nil }
            date = attributes[.modificationDate] as? Date
            size = (attributes[.size] as? NSNumber)?.int64Value
        }
    }

    /// Word：照常轉，有畫面時再把位置標記換成圖片（DocxImages，design §83.6）
    private static func docxWithScreens(_ html: String, _ screens: [MeetingDocument]) async throws -> Data {
        let data = try await HTML.docx(html)
        guard !screens.isEmpty else { return data }
        let markers = screens.indices.map(ScreenExport.marker)
        return try await Task.detached(priority: .userInitiated) {
            try DocxImages.embed(data, markers: markers, images: screens.map { (try? Data(contentsOf: $0.fileURL)) ?? Data() })
        }.value
    }

    func suggestedFilename(_ item: ExportItem, format: String, meeting: Meeting?) -> String {
        guard let m = meeting else { return String(localized: "會議.\(format)") }
        let base = "\(m.meetingDate) \(m.displayTitle)".replacingOccurrences(of: "/", with: "／").replacingOccurrences(of: ":", with: "：")  // l10n-skip
        switch item {
        case .transcript: return String(localized: "\(base)（逐字稿）.\(format)")
        case .mindMap: return String(localized: "\(base)（心智圖）.\(format)")
        case .audio: return "\(base).\(format)"
        default: return "\(base).\(format)"
        }
    }

    enum ExportError: LocalizedError {
        case meetingGone, noNotes
        var errorDescription: String? {
            switch self {
            case .meetingGone: return String(localized: "這場會議已經被刪除，沒辦法匯出")
            case .noNotes: return String(localized: "這場會議還沒有會議紀錄，畫不出心智圖")
            }
        }
    }

    enum CopyStyle { case plain, markdown, rich }

    func copyNotes(_ style: CopyStyle) {
        guard let b = exportBundle() else { return }
        guard b.notes != nil else {
            noticeMessage = String(localized: "還沒有會議紀錄可以複製")
            return
        }
        switch style {
        case .plain:
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(ExportScript.text(NotesExporter.plain(b), b), forType: .string)
        case .markdown:
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(ExportScript.text(NotesExporter.markdown(b), b), forType: .string)
        case .rich:
            HTML.copy(plain: ExportScript.text(NotesExporter.plain(b), b), html: ExportScript.html(NotesExporter.html(b), b))
        }
        noticeMessage = String(localized: "已複製會議紀錄")
    }

    /// 複製心智圖（design §42.4）：PNG 放進剪貼簿，貼到聊天軟體、簡報
    func copyMindMap() {
        guard let b = exportBundle() else { return }
        guard let layout = MindMapExport.layout(b), let png = MindMapExport.png(layout, language: b.meeting.meetingLanguage) else {
            noticeMessage = String(localized: "還沒有會議紀錄可以畫成心智圖")
            return
        }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setData(png, forType: .png)
        noticeMessage = String(localized: "已複製心智圖")
    }

    // MARK: 搜尋（R9.1）

    /// 停 0.2 秒沒再打字才查、在背景查（design §118.2）：中文一兩個字走全表的 LIKE，逐字稿多了每個按鍵都在主執行緒查會頓。
    /// 清空馬上清；回來時字已經變了的結果不用
    private func runSearch() {
        searchTask?.cancel()
        let query = searchQuery
        guard !query.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            searchResults = []
            searchedQuery = query
            return
        }
        let db = self.db
        searchTask = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(200))
            guard !Task.isCancelled else { return }
            let hits = await Task.detached(priority: .userInitiated) { (try? db.search(query)) ?? [] }.value
            guard !Task.isCancelled, let self, self.searchQuery == query else { return }
            self.searchResults = hits
            self.searchedQuery = query
        }
    }

    func openSearchHit(_ hit: SearchHit) {
        showTrash = false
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

    /// 重建搜尋索引（設定「進階」）：整張表重寫，逐字稿多了要好幾秒，在背景做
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
            updated.cleanLines = (try? db.cleanLines(id)) ?? [:]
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
        reviewDraft?.sync(items: detail.notes?.reviewItems ?? [], suggestions: detail.speakerSuggestions)
    }

    /// 送出待確認的回答（待確認分頁和就地回答共用，R41.2）：先送整理工具要處理的題目（題目文字可能有說話者的名字，
    /// 改名後會變），失敗時全部留著；再處理說話者的題目（design §27）
    func submitReviewDraft(only indexes: Set<Int>? = nil) {
        guard let draft = reviewDraft, detail?.meeting.id == draft.meetingId else { return }
        if let indexes {
            // 卡片只送這一條對到的題目（R41.2），說話者題目不算，其他題目的回答留著
            let answers = draft.answers.filter { indexes.contains($0.key) }
            let dismissed = draft.dismissed.intersection(indexes)
            guard !answers.isEmpty || !dismissed.isEmpty, submitReview(answers: answers, dismissed: dismissed) else { return }
            draft.clear(indexes: indexes)
            return
        }
        if draft.answeredCount > 0 || !draft.dismissed.isEmpty {
            guard submitReview(answers: draft.answers, dismissed: draft.dismissed) else { return }
        }
        answerSpeakerQuestions(draft.speakerAnswers, skipped: draft.speakerSkipped)
        draft.clear()
    }

    private func jobFinished(_ job: Job, error: Error?) {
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
        let engine = defaults.string(forKey: AppSettings.transcriptionEngineKey) ?? "breeze"
        if on {
            if engine != "server" { defaults.set(engine, forKey: "accountLocalEngine") }  // l10n-skip
            defaults.set("server", forKey: AppSettings.transcriptionEngineKey)
        } else {
            let local = defaults.string(forKey: "accountLocalEngine") ?? "breeze"  // l10n-skip
            defaults.set(local == "server" ? "breeze" : local, forKey: AppSettings.transcriptionEngineKey)
        }
        runner.wake()
        refreshEnvironment()
    }

    func applyEnterpriseDefaults(llm: Bool) {
        // 記住登入前的設定：取消「用企業伺服器轉錄／整理」時改回去（ServerUseToggles）
        let defaults = UserDefaults.standard
        if let engine = defaults.string(forKey: AppSettings.transcriptionEngineKey), engine != "server" { defaults.set(engine, forKey: "accountLocalEngine") }
        if llm, let provider = defaults.string(forKey: AppSettings.providerKey), provider != LLMProvider.enterprise.rawValue {
            defaults.set(provider, forKey: "accountPreviousProvider")
        }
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
