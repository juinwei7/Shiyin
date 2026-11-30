import Foundation
import Observation
import Translation

/// 會議頁逐字稿的翻譯（R132.9、design §106.6、D222）：外語會議的逐字稿在這台 Mac 上逐段翻成介面語言，
/// 翻好的存在 SHIYIN_HOME/translations/<會議 id>-<目標語言>.json（用原文當鍵：改過的段落自然重翻，精簡版也用同一份）。
/// 只在這台 Mac 上翻，不寫資料庫、不寫 log 的內容
@MainActor
@Observable
final class TranscriptTranslation {
    enum Status: Equatable {
        /// 這組語言不翻（同一種語言、系統不支援）
        case unavailable
        /// 系統支援但語言還沒下載：打開翻譯時跳出系統的下載確認
        case needsDownload
        case ready
        case failed(String)
    }

    enum TranslationError: LocalizedError {
        case unavailable, needsDownload
        var errorDescription: String? {
            switch self {
            case .unavailable: String(localized: "這場會議的語言沒辦法翻譯")
            case .needsDownload: String(localized: "要先下載翻譯用的語言：在逐字稿上方的「翻譯」打開一次，照系統的提示下載")
            }
        }
    }

    private(set) var meetingId: Int64?
    /// 原文 → 譯文；一批翻完改一次（不是一直在變的值，design §21.12）
    private(set) var texts: [String: String] = [:]
    /// 顯示中的那一份裡翻好幾段、總共幾段（上方的「正在翻譯 N%」）
    private(set) var done = 0
    private(set) var total = 0
    private(set) var status: Status = .unavailable
    /// 要下載語言時給逐字稿分頁的 translationTask
    private(set) var downloadConfiguration: TranslationSession.Configuration?

    @ObservationIgnored private var session: TranslationSession?
    @ObservationIgnored private var pair: (source: Locale.Language, target: Locale.Language)?
    @ObservationIgnored private var worker: Task<Void, Never>?
    /// 最近一次要顯示的那一份（下載好之後接著翻）
    @ObservationIgnored private var wanted: [String] = []

    /// 一次送給系統幾段
    static let batch = 20

    var isTranslating: Bool { worker != nil && done < total }

    /// 看這場會議、開關或顯示的內容換了：換會議時載入快取、看語言能不能翻；打開時把快取沒有的排隊翻
    func update(meetingId: Int64, language: MeetingLanguage, sources: [String], enabled: Bool) async {
        guard let pair = LiveTranslator.pair(for: language) else {
            stop()
            self.meetingId = meetingId
            return
        }
        if meetingId != self.meetingId || pair.source != self.pair?.source || pair.target != self.pair?.target {
            stop()
            self.meetingId = meetingId
            self.pair = pair
            texts = Self.loadCache(meetingId: meetingId, pair: pair)
            status = await Self.availability(pair)
            guard self.meetingId == meetingId else { return }
            if status == .ready { session = Self.makeSession(pair) }
        }
        let unique = Self.unique(sources)
        wanted = unique
        total = unique.count
        let missing = unique.filter { texts[$0] == nil }
        done = total - missing.count
        guard enabled, !missing.isEmpty else {
            worker?.cancel()
            worker = nil
            downloadConfiguration = nil
            return
        }
        switch status {
        case .needsDownload:
            downloadConfiguration = TranslationSession.Configuration(source: pair.source, target: pair.target)
        case .ready:
            worker?.cancel()
            worker = Task { await translate(missing, meetingId: meetingId) }
        default:
            break
        }
    }

    /// 系統的下載確認結束：translationTask 給的 session 只在畫面活著時能用，下載好之後自己開一個再接著翻
    func downloadFinished(_ ok: Bool) {
        downloadConfiguration = nil
        guard let pair, let meetingId else { return }
        guard ok else {
            AppSettings.setLiveTranslation(false)   // 使用者取消就把開關關掉
            return
        }
        status = .ready
        session = Self.makeSession(pair)
        let missing = wanted.filter { texts[$0] == nil }
        if !missing.isEmpty { worker = Task { await translate(missing, meetingId: meetingId) } }
    }

    /// 匯出時翻好的（同一場）：併進來，畫面跟著有譯文
    func merge(_ more: [String: String], meetingId: Int64) {
        guard meetingId == self.meetingId, !more.isEmpty else { return }
        texts.merge(more) { _, new in new }
        done = wanted.filter { texts[$0] != nil }.count
    }

    /// 換會議、離開：取消，不留譯文
    func stop() {
        worker?.cancel()
        worker = nil
        texts = [:]
        wanted = []
        done = 0
        total = 0
        session = nil
        pair = nil
        meetingId = nil
        downloadConfiguration = nil
        status = .unavailable
    }

    private func translate(_ missing: [String], meetingId: Int64) async {
        guard let pair else { return }
        for start in stride(from: 0, to: missing.count, by: Self.batch) {
            let chunk = Array(missing[start..<min(start + Self.batch, missing.count)])
            do {
                let results = try await Self.translateBatch(chunk, session: session)
                guard !Task.isCancelled, self.meetingId == meetingId else { return }
                var updated = texts
                for (source, target) in zip(chunk, results) { if let target { updated[source] = target } }
                texts = updated
                done = wanted.filter { updated[$0] != nil }.count
                Self.saveCache(updated, meetingId: meetingId, pair: pair)
            } catch {
                guard !Task.isCancelled, !(error is CancellationError), self.meetingId == meetingId else { return }
                status = .failed(error.localizedDescription)
                break
            }
        }
        if self.meetingId == meetingId { worker = nil }
    }
}

// MARK: - 翻譯、快取

extension TranscriptTranslation {
    #if DEBUG
    /// -debugFakeTranslation YES：不叫系統，譯文是「[譯] 原文」（同 LiveTranslator）
    static var fake: Bool { UserDefaults.standard.bool(forKey: "debugFakeTranslation") }
    #endif

    /// 匯出用（R132.10）：把這些文字都翻好（快取有的直接用），回傳原文 → 譯文；progress 是翻好的比例
    static func translateAll(meetingId: Int64, language: MeetingLanguage, sources: [String],
                             progress: @escaping @Sendable (Double) -> Void) async throws -> [String: String] {
        guard let pair = LiveTranslator.pair(for: language) else { throw TranslationError.unavailable }
        var texts = loadCache(meetingId: meetingId, pair: pair)
        let missing = unique(sources).filter { texts[$0] == nil }
        if missing.isEmpty { return texts }
        switch await availability(pair) {
        case .ready: break
        case .needsDownload: throw TranslationError.needsDownload
        default: throw TranslationError.unavailable
        }
        let session = makeSession(pair)
        for start in stride(from: 0, to: missing.count, by: batch) {
            try Task.checkCancellation()
            let chunk = Array(missing[start..<min(start + batch, missing.count)])
            let results = try await translateBatch(chunk, session: session)
            for (source, target) in zip(chunk, results) { if let target { texts[source] = target } }
            saveCache(texts, meetingId: meetingId, pair: pair)
            progress(Double(min(start + batch, missing.count)) / Double(missing.count))
        }
        return texts
    }

    static func availability(_ pair: (source: Locale.Language, target: Locale.Language)) async -> Status {
        #if DEBUG
        if fake { return .ready }
        #endif
        switch await LanguageAvailability().status(from: pair.source, to: pair.target) {
        case .installed: return .ready
        case .supported: return .needsDownload
        default: return .unavailable
        }
    }

    static func makeSession(_ pair: (source: Locale.Language, target: Locale.Language)) -> TranslationSession? {
        #if DEBUG
        if fake { return nil }
        #endif
        return TranslationSession(installedSource: pair.source, target: pair.target)
    }

    /// 一批送給系統，照送進去的順序拿回譯文
    /// 系統沒回的那一段是 nil：不寫進譯文和快取，下次打開再翻
    static func translateBatch(_ chunk: [String], session: TranslationSession?) async throws -> [String?] {
        #if DEBUG
        if fake {
            try await Task.sleep(for: .milliseconds(120))
            return chunk.map { "[譯] " + $0 }   // l10n-skip
        }
        #endif
        guard let session else { throw CancellationError() }
        let requests = chunk.enumerated().map { TranslationSession.Request(sourceText: $1, clientIdentifier: String($0)) }
        let responses = try await session.translations(from: requests)
        var byIndex: [Int: String] = [:]
        for response in responses { if let index = response.clientIdentifier.flatMap(Int.init) { byIndex[index] = response.targetText } }
        return chunk.indices.map { byIndex[$0] }
    }

    /// 空白的不翻，重複的只翻一次（照出現的順序）
    static func unique(_ sources: [String]) -> [String] {
        var seen = Set<String>()
        return sources.filter { !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && seen.insert($0).inserted }
    }

    // MARK: 快取檔（D222）

    private struct CacheFile: Codable {
        var version = 1
        var source: String
        var target: String
        var items: [String: String]
    }

    /// 「zh-Hant」「en」「ja」：語言代碼加上文字（有的話）
    static func code(_ language: Locale.Language) -> String {
        [language.languageCode?.identifier, language.script?.identifier].compactMap { $0 }.joined(separator: "-")
    }

    static func cacheURL(meetingId: Int64, target: Locale.Language) -> URL {
        Paths.translationsDir.appendingPathComponent("\(meetingId)-\(code(target)).json")
    }

    /// 快取的來源語言不同（會議語言改過）就當作沒有
    static func loadCache(meetingId: Int64, pair: (source: Locale.Language, target: Locale.Language)) -> [String: String] {
        guard let data = try? Data(contentsOf: cacheURL(meetingId: meetingId, target: pair.target)),
              let file = try? JSONDecoder().decode(CacheFile.self, from: data), file.source == code(pair.source) else { return [:] }
        return file.items
    }

    /// 整份覆寫（寫到暫存檔再搬過去）
    static func saveCache(_ items: [String: String], meetingId: Int64, pair: (source: Locale.Language, target: Locale.Language)) {
        let file = CacheFile(source: code(pair.source), target: code(pair.target), items: items)
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys]
        guard let data = try? encoder.encode(file) else { return }
        try? FileManager.default.createDirectory(at: Paths.translationsDir, withIntermediateDirectories: true)
        try? data.write(to: cacheURL(meetingId: meetingId, target: pair.target), options: .atomic)
    }

    /// 永久刪除會議時刪掉這場的翻譯（每種目標語言一個檔）
    static func removeCache(meetingId: Int64) {
        let fm = FileManager.default
        guard let names = try? fm.contentsOfDirectory(atPath: Paths.translationsDir.path) else { return }
        for name in names where name.hasPrefix("\(meetingId)-") && name.hasSuffix(".json") {
            try? fm.removeItem(at: Paths.translationsDir.appendingPathComponent(name))
        }
    }
}

extension AppModel {
    /// 匯出逐字稿附上翻譯（R132.10）：還沒翻的先翻完；正在看這場時畫面也跟著有譯文
    func exportTranslations(meetingId: Int64, progress: @escaping @Sendable (Double) -> Void) async throws -> [String: String] {
        let b = try exportBundle(meetingId: meetingId)
        let result = try await TranscriptTranslation.translateAll(meetingId: meetingId, language: b.meeting.meetingLanguage,
                                                                  sources: b.segments.map(\.text), progress: progress)
        transcriptTranslation.merge(result, meetingId: meetingId)
        return result
    }
}
