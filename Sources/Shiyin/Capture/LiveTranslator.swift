import Foundation
import Observation
import Translation

/// 即時逐字稿翻譯（R132、design §106、D219）：每一句定稿的即時逐字稿用 macOS 內建的翻譯翻成介面語言，
/// 在這台 Mac 上翻、只顯示，不寫資料庫也不寫 log
@MainActor
@Observable
final class LiveTranslator {
    enum Status: Equatable {
        /// 這組語言不翻（同一種語言、系統不支援）
        case unavailable
        /// 系統支援但語言還沒下載：打開開關時跳出系統的下載確認
        case needsDownload
        case ready
        case failed(String)
    }

    /// LiveLine.id → 譯文；一句翻完改一次（不是一直在變的值，design §21.12）
    private(set) var translations: [UUID: String] = [:]
    /// 辨識中那一行的譯文（R132.4、design §106.3）：source 是翻的那一份原文；最多每 0.6 秒改一次
    struct Volatile: Equatable { var source: String; var text: String }
    private(set) var volatile: Volatile?
    private(set) var status: Status = .unavailable
    /// 要下載語言時給錄音畫面的 translationTask（design §106.2）
    private(set) var downloadConfiguration: TranslationSession.Configuration?

    @ObservationIgnored private var session: TranslationSession?
    @ObservationIgnored private var pair: (source: Locale.Language, target: Locale.Language)?
    @ObservationIgnored private var queue: [(id: UUID, text: String)] = []
    @ObservationIgnored private var worker: Task<Void, Never>?
    /// 已經排進來過的句子（只翻一次）
    @ObservationIgnored private var queued: Set<UUID> = []
    @ObservationIgnored private var enabled = false
    /// 辨識中那一行最多每 0.8 秒翻一次最新的那一份（一直在說話時字一直變，等不到停下來）；佇列裡定稿的句子優先
    @ObservationIgnored private var volatileRequest: String?
    @ObservationIgnored private var volatileLatest = ""
    @ObservationIgnored private var volatileWait: Task<Void, Never>?
    @ObservationIgnored private var volatileLastSent = Date.distantPast
    static let volatileInterval: TimeInterval = 0.8
    /// 新的一句定稿就加一：翻完時辨識中的那一行已經定稿了就丟掉
    @ObservationIgnored private var lineGeneration = 0
    /// 每開一個翻譯工作、每次停下來就加一：被取消的舊工作不改狀態、結束時不清掉新開的工作
    @ObservationIgnored private var workerGeneration = 0

    /// 同時最多排幾句：說得很快、翻不完時丟掉最舊的（那幾句就沒有翻譯），不擋錄音（R132.5）
    static let maxQueue = 30

    #if DEBUG
    /// -debugFakeTranslation YES：不叫系統，譯文是「[譯] 原文」（design §106.4）
    static var fake: Bool { UserDefaults.standard.bool(forKey: "debugFakeTranslation") }
    #endif

    /// 翻成介面語言（R132.4）：簡體介面翻成簡體
    nonisolated static var target: Locale.Language {
        if MeetingLanguage.interface == .en { return Locale.Language(identifier: "en") }
        return Locale.Language(identifier: MeetingLanguage.simplifiedInterface ? "zh-Hans" : "zh-Hant")
    }

    /// 這場會議的語言翻不翻：語言檔沒寫（粵語）或跟介面同一種語言時不翻
    nonisolated static func pair(for language: MeetingLanguage) -> (source: Locale.Language, target: Locale.Language)? {
        guard var code = language.profile.translation else { return nil }
        if AppSettings.simplifiedChinese(for: language) { code = "zh-Hans" }   // 中文會議用簡體時（R71）
        let source = Locale.Language(identifier: code), target = Self.target
        guard source.languageCode != target.languageCode else { return nil }
        return (source, target)
    }

    /// 開關旁邊的名字：「翻成中文」「Translate to English」
    static var targetName: String { MeetingLanguage.ui(zh: "中文", en: "English") }

    /// 錄音開始、開關打開、會議語言換了（R16）：看這組語言能不能翻
    /// keepTranslations：錄音中換了會議語言（R16），已經翻好的句子留著，不重翻也不清掉
    func start(language: MeetingLanguage, enabled: Bool, keepTranslations: Bool = false) async {
        stop(keepTranslations: keepTranslations)
        self.enabled = enabled
        guard let pair = Self.pair(for: language) else { status = .unavailable; return }
        self.pair = pair
        #if DEBUG
        if Self.fake { status = .ready; return }
        #endif
        switch await LanguageAvailability().status(from: pair.source, to: pair.target) {
        case .installed:
            session = TranslationSession(installedSource: pair.source, target: pair.target)
            status = .ready
        case .supported:
            status = .needsDownload
            if enabled { downloadConfiguration = TranslationSession.Configuration(source: pair.source, target: pair.target) }
        default:
            status = .unavailable
        }
    }

    /// 開關換了：打開時語言還沒下載就要下載
    func setEnabled(_ on: Bool) {
        enabled = on
        if !on {
            worker?.cancel()
            worker = nil
            workerGeneration += 1
            queue = []
            downloadConfiguration = nil
            clearVolatile()
        } else if status == .needsDownload, let pair {
            downloadConfiguration = TranslationSession.Configuration(source: pair.source, target: pair.target)
        }
    }

    /// 系統的下載確認結束（design §106.2）：translationTask 給的 session 只在畫面活著時能用，下載好之後自己開一個
    func downloadFinished(_ ok: Bool) {
        downloadConfiguration = nil
        guard ok, let pair else {
            enabled = false
            AppSettings.setLiveTranslation(false)   // 使用者取消就把開關關掉
            return
        }
        session = TranslationSession(installedSource: pair.source, target: pair.target)
        status = .ready
    }

    /// 即時逐字稿多了幾句：沒排過的丟進佇列。剛打開時只補最後 3 句，不翻整場
    func enqueue(_ lines: [Recorder.LiveLine]) {
        guard enabled, status == .ready else { return }
        let fresh = lines.filter { !queued.contains($0.id) }
        if !fresh.isEmpty {
            lineGeneration += 1
            volatile = nil
        }
        let wanted = queued.isEmpty ? Array(fresh.suffix(3)) : fresh
        for line in fresh { queued.insert(line.id) }
        queue.append(contentsOf: wanted.map { ($0.id, $0.text) })
        if queue.count > Self.maxQueue { queue.removeFirst(queue.count - Self.maxQueue) }
        startWorker()
    }

    /// 辨識中的那一行變了（R132.4）：離上次送出滿 0.8 秒就翻最新的那一份
    func noteVolatile(_ text: String) {
        volatileLatest = text
        guard enabled, status == .ready, !text.isEmpty else {
            volatileWait?.cancel()
            volatileWait = nil
            volatileRequest = nil
            if text.isEmpty && volatile != nil { volatile = nil }
            return
        }
        guard volatileWait == nil else { return }
        let wait = max(0, Self.volatileInterval - Date().timeIntervalSince(volatileLastSent))
        volatileWait = Task { [weak self] in
            try? await Task.sleep(for: .seconds(wait))
            guard !Task.isCancelled, let self else { return }
            self.volatileWait = nil
            guard !self.volatileLatest.isEmpty, self.volatileLatest != self.volatile?.source else { return }
            self.volatileLastSent = Date()
            self.volatileRequest = self.volatileLatest
            self.startWorker()
        }
    }

    private func clearVolatile() {
        volatileWait?.cancel()
        volatileWait = nil
        volatileRequest = nil
        volatileLatest = ""
        volatile = nil
    }

    /// 照順序一句一句翻；定稿的都翻完了才翻辨識中的那一行
    private func startWorker() {
        guard worker == nil else { return }
        workerGeneration += 1
        let generation = workerGeneration
        worker = Task { await drain(generation) }
    }

    private func drain(_ generation: Int) async {
        // 被取消、或已經換了新的工作（stop、換語言）：不再碰狀態
        func current() -> Bool { !Task.isCancelled && generation == workerGeneration }
        while current() {
            do {
                if !queue.isEmpty {
                    let item = queue.removeFirst()
                    let text = try await translate(item.text)
                    guard current() else { break }
                    translations[item.id] = text
                } else if let source = volatileRequest {
                    volatileRequest = nil
                    let line = lineGeneration
                    let text = try await translate(source)
                    guard current() else { break }
                    if line == lineGeneration { volatile = Volatile(source: source, text: text) }
                } else {
                    break
                }
            } catch is CancellationError {
                break
            } catch {
                // 舊的工作被取消後 session 放掉了，丟的不一定是 CancellationError：不算失敗
                guard current() else { break }
                status = .failed(error.localizedDescription)
                queue = []
                volatileRequest = nil
                break
            }
        }
        if generation == workerGeneration { worker = nil }
    }

    private func translate(_ text: String) async throws -> String {
        #if DEBUG
        if Self.fake {
            try await Task.sleep(for: .milliseconds(150))
            return "[譯] " + text   // l10n-skip
        }
        #endif
        guard let session else { throw CancellationError() }
        return try await session.translate(text).targetText
    }

    /// 錄音結束：清掉，不留譯文。keepTranslations：換了會議語言，翻好的句子和「排過了」留著
    func stop(keepTranslations: Bool = false) {
        worker?.cancel()
        worker = nil
        workerGeneration += 1
        queue = []
        if !keepTranslations {
            queued = []
            translations = [:]
        }
        clearVolatile()
        session = nil
        pair = nil
        downloadConfiguration = nil
        status = .unavailable
    }

    #if DEBUG
    var pendingCount: Int { queue.count }
    #endif
}
