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
    func start(language: MeetingLanguage, enabled: Bool) async {
        stop()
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
            queue = []
            downloadConfiguration = nil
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
        let wanted = queued.isEmpty ? Array(fresh.suffix(3)) : fresh
        for line in fresh { queued.insert(line.id) }
        queue.append(contentsOf: wanted.map { ($0.id, $0.text) })
        if queue.count > Self.maxQueue { queue.removeFirst(queue.count - Self.maxQueue) }
        if worker == nil { worker = Task { await drain() } }
    }

    /// 照順序一句一句翻
    private func drain() async {
        while !queue.isEmpty, !Task.isCancelled {
            let item = queue.removeFirst()
            do {
                let text = try await translate(item.text)
                guard !Task.isCancelled else { break }
                translations[item.id] = text
            } catch is CancellationError {
                break
            } catch {
                status = .failed(error.localizedDescription)
                queue = []
                break
            }
        }
        worker = nil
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

    /// 錄音結束、離開錄音畫面：清掉，不留譯文
    func stop() {
        worker?.cancel()
        worker = nil
        queue = []
        queued = []
        translations = [:]
        session = nil
        pair = nil
        downloadConfiguration = nil
        status = .unavailable
    }

    #if DEBUG
    var pendingCount: Int { queue.count }
    #endif
}
