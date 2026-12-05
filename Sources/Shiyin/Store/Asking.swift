import Foundation
import GRDB

/// 一組問答（design §21.8）：meeting_id 是 NULL 時是問所有會議
struct QuestionRecord: SnakeCaseRecord, Identifiable, Hashable {
    static let databaseTableName = "questions"
    var id: Int64?
    var meetingId: Int64?
    var scope: String = ""
    var question: String
    var answer: String          // AskPrompt.Answer 的 JSON
    var provider: String
    var createdAt: String = Clock.now()

    /// 錄音中問的（design §129.2、R154）：scope 是這個字；單場是空字串、跨會議是範圍
    static let liveScope = "live"
    var isLive: Bool { scope == Self.liveScope }
    /// 會議頁「提問」分頁裡錄音中問的，結論上方一行灰字（R154.4）
    var liveCaption: String? { isLive ? String(localized: "錄音中問的") : nil }

    var decoded: AskPrompt.Answer? { try? JSONDecoder().decode(AskPrompt.Answer.self, from: Data(answer.utf8)) }

    mutating func didInsert(_ inserted: InsertionSuccess) { id = inserted.rowID }
}

enum AskTarget: Equatable {
    case meeting(Int64)
    /// 錄音中對這場會議提問（design §129）
    case live(Int64)
    case all

    /// 問的是哪一場會議（問所有會議沒有）
    var meetingId: Int64? {
        switch self {
        case .meeting(let id), .live(let id): id
        case .all: nil
        }
    }
}

/// 問所有會議的範圍
enum AskScope: String, CaseIterable, Identifiable {
    case all, folder, recent
    var id: String { rawValue }
    var label: String {
        switch self {
        case .all: return String(localized: "所有會議")
        case .folder: return String(localized: "目前的資料夾")
        case .recent: return String(localized: "最近 30 天")
        }
    }
}

extension AppDatabase {
    func questions(meetingId: Int64?) throws -> [QuestionRecord] {
        try pool.read { db in
            if let meetingId {
                return try QuestionRecord.filter(Column("meeting_id") == meetingId).order(Column("id")).fetchAll(db)
            }
            return try QuestionRecord.filter(Column("meeting_id") == nil).order(Column("id")).fetchAll(db)
        }
    }

    func saveQuestion(_ record: QuestionRecord) throws {
        try pool.write { db in
            var record = record
            try record.insert(db)
        }
    }

    func deleteQuestions(meetingId: Int64?) throws {
        try pool.write { db in
            if let meetingId {
                try db.execute(sql: "DELETE FROM questions WHERE meeting_id = ?", arguments: [meetingId])
            } else {
                try db.execute(sql: "DELETE FROM questions WHERE meeting_id IS NULL")
            }
        }
    }
}

/// 對會議提問（design §21.8、R19.6、D32）：不排進工作佇列，使用者在等；同時只問一題
extension AppModel {
    /// 跨會議時最多帶幾場會議、總共多少字
    static let askMeetingLimit = 8
    static let askCharacterLimit = 40_000

    func loadMeetingQuestions(_ meetingId: Int64) {
        meetingQuestions = (try? db.questions(meetingId: meetingId)) ?? []
    }

    func loadAllQuestions() {
        allQuestions = (try? db.questions(meetingId: nil)) ?? []
    }

    func clearQuestions(meetingId: Int64?) {
        try? db.deleteQuestions(meetingId: meetingId)
        if let meetingId { loadMeetingQuestions(meetingId) } else { loadAllQuestions() }
    }

    /// 不能問時的原因（還沒設定整理工具、設定為不整理、沒登入…）。讀觀察得到的 `summarizerProblem`（設定改了、登入了、回到 app 時重算），
    /// 開著的「問所有會議」、會議頁的提問、錄音中的提問區才會跟著更新；原本直接讀 AppSettings，畫面一直寫打開時的原因、「提問」停用（2026-12-06）
    var askUnavailableReason: String? {
        switch summarizerProblem {
        case nil: return nil
        case .notChosen?: return String(localized: "還沒設定整理工具，沒辦法提問；請到設定選擇 Claude、Codex 或 API")
        case .off?: return String(localized: "整理工具設定為「不整理」，沒辦法提問；請到設定改成 Claude、Codex 或 API")
        case let problem?: return problem.message   // 沒登入、沒有 key…（R45.4）
        }
    }

    func cancelAsk() {
        askProcess?.terminate()
        askTask?.cancel()
    }

    // MARK: 一場會議

    func askMeeting(_ question: String) {
        let question = question.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !question.isEmpty, asking == nil, let id = selection, let meeting = try? db.meeting(id) else { return }
        refreshSummarizerProblem()   // 送出前照當下的設定再算一次
        if let reason = askUnavailableReason { errorMessage = reason; return }
        let provider = AppSettings.provider, model = AppSettings.model
        let language = meeting.meetingLanguage
        let names = Dictionary(uniqueKeysWithValues: ((try? db.speakers(id)) ?? []).map { ($0.idx, $0.name) })
        let lines = ((try? db.segments(id)) ?? []).map { s in
            let speaker = s.speaker.map { (names[$0] ?? language.defaultSpeaker($0)) + language.text(zh: "：", en: ": ", ja: "：") } ?? ""
            return "[\(TimeFormat.string(s.start))] \(speaker)\(s.text)"
        }
        let history = meetingQuestions.suffix(3).compactMap { q in q.decoded.map { (q.question, AskPrompt.historyText($0)) } }
        let documents = ((try? db.documents(id)) ?? []).map(DocumentText.init)
        let screens = ((try? db.screens(id)) ?? []).map(ScreenText.init)
        let prompt = AskPrompt.meetingPrompt(meeting: meeting, notes: meeting.decodedNotes, lines: lines, history: history, question: question,
                                             today: AskPrompt.today, documents: documents, screens: screens)
        let system = AskPrompt.meetingSystem(language, documents: !documents.isEmpty, screens: !screens.isEmpty)
        run(.meeting(id)) {
            let raw = try await AskPrompt.generate(AskPrompt.Answer.self, provider: provider, model: model, system: system,
                                                   prompt: prompt, format: AskPrompt.meetingFormat, onStart: { self.askProcess = $0 })
            return QuestionRecord(meetingId: id, question: question,
                                  answer: Self.json(AskPrompt.validate(raw, meetingIds: nil, documentCitations: !documents.isEmpty)),
                                  provider: provider.rawValue)
        }
    }

    // MARK: 錄音中（design §129、R154）

    /// 這場錄音中問過的問答（錄音開始、回答回來時讀）
    func loadLiveQuestions() {
        guard let id = recorder.meetingId else { liveQuestions = []; return }
        liveQuestions = ((try? db.questions(meetingId: id)) ?? []).filter(\.isLive)
    }

    /// 錄音中不能問的原因（R154.3）
    var liveAskUnavailableReason: String? {
        LiveAsk.unavailableReason(liveTranscription: AppSettings.liveTranscription, hasLines: recorder.hasLiveLines, provider: askUnavailableReason)
    }

    /// 錄音中提問（R154.1）：用到目前為止定稿的即時逐字稿（還在變的那一句不送）、我的筆記、標記重點、參考文件、畫面的文字
    /// 回傳送出了沒；沒送出（不能問、正在問別的）時輸入框的字要留著
    @discardableResult
    func askLive(_ question: String) -> Bool {
        let question = question.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !question.isEmpty, asking == nil, recorder.isRecording, let id = recorder.meetingId, let meeting = try? db.meeting(id) else { return false }
        refreshSummarizerProblem()   // 送出前照當下的設定再算一次
        if let reason = liveAskUnavailableReason { errorMessage = reason; return false }
        let provider = AppSettings.provider, model = AppSettings.model
        let lines = LiveAsk.transcript(recorder.liveLines)
        let history = liveQuestions.suffix(3).compactMap { q in q.decoded.map { (q.question, AskPrompt.historyText($0)) } }
        let documents = ((try? db.documents(id)) ?? []).map(DocumentText.init)
        let screens = ((try? db.screens(id)) ?? []).map(ScreenText.init)
        let prompt = AskPrompt.livePrompt(meeting: meeting, lines: lines, bookmarks: (try? db.bookmarks(id)) ?? [], history: history,
                                          question: question, today: AskPrompt.today, documents: documents, screens: screens)
        let system = AskPrompt.liveSystem(meeting.meetingLanguage, documents: !documents.isEmpty, screens: !screens.isEmpty)
        run(.live(id)) {
            let raw = try await AskPrompt.generate(AskPrompt.Answer.self, provider: provider, model: model, system: system,
                                                   prompt: prompt, format: AskPrompt.meetingFormat, onStart: { self.askProcess = $0 })
            return QuestionRecord(meetingId: id, scope: QuestionRecord.liveScope, question: question,
                                  answer: Self.json(AskPrompt.validate(raw, meetingIds: nil, documentCitations: !documents.isEmpty)),
                                  provider: provider.rawValue)
        }
        return true
    }

    /// 點了錄音中回答的出處（R154.2）：即時逐字稿捲到那一句、不再跟著最新，那一句亮一下
    func jumpLive(to time: String) {
        guard let seconds = TimeFormat.seconds(time), let line = LiveAsk.line(at: seconds, in: recorder.liveLines) else { return }
        liveJump = LiveJump(line: line, serial: (liveJump?.serial ?? 0) + 1)
        liveHighlight = line
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(3))
            if liveHighlight == line { liveHighlight = nil }
        }
    }

    // MARK: 所有會議

    func askAll(_ question: String, scope: AskScope) {
        let question = question.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !question.isEmpty, asking == nil else { return }
        refreshSummarizerProblem()   // 送出前照當下的設定再算一次
        if let reason = askUnavailableReason { errorMessage = reason; return }
        let provider = AppSettings.provider, model = AppSettings.model
        let language = MeetingLanguage.interface
        let folder = folderFilter
        let today = AskPrompt.today
        askPhase = .keywords
        run(.all) {
            // 1. 抽關鍵詞；問題有時間範圍時也抽日期（R139.3）
            struct Keywords: Decodable {
                var keywords: [String]
                var dateFrom: String?
                var dateTo: String?
            }
            let extracted = try await AskPrompt.generate(Keywords.self, provider: provider, model: model, system: AskPrompt.keywordsSystem(language),
                                                         prompt: AskPrompt.keywordsPrompt(language, question: question, today: today),
                                                         format: AskPrompt.keywordsFormat, onStart: { self.askProcess = $0 })
            let keywords = extracted.keywords.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { $0.count >= 2 }
            let range = AskPrompt.dateRange(from: extracted.dateFrom, to: extracted.dateTo)
            try Task.checkCancellation()
            // 2. 那段期間的會議和全文搜尋，挑會議和片段
            let blocks = self.askBlocks(keywords: keywords, scope: scope, folder: folder, range: range)
            self.askPhase = .answering(keywords: keywords, count: blocks.count)
            guard !blocks.isEmpty else {
                let answer = AskPrompt.Answer(answer: range == nil ? String(localized: "找不到跟這個問題有關的會議。可以換個說法，或用會議裡實際講的詞再問一次。")
                                                                   : String(localized: "\(range!.lowerBound)～\(range!.upperBound) 沒有會議，也找不到跟這個問題有關的會議。"),
                                              found: false, citations: [], keywords: keywords, meetingIds: [],
                                              dateFrom: range?.lowerBound, dateTo: range?.upperBound)
                return QuestionRecord(meetingId: nil, scope: scope.rawValue, question: question, answer: Self.json(answer), provider: provider.rawValue)
            }
            // 3. 回答
            let raw = try await AskPrompt.generate(AskPrompt.Answer.self, provider: provider, model: model, system: AskPrompt.allSystem(language),
                                                   prompt: AskPrompt.allPrompt(language, blocks: blocks, question: question, today: today),
                                                   format: AskPrompt.allFormat, onStart: { self.askProcess = $0 })
            var answer = AskPrompt.validate(raw, meetingIds: Set(blocks.map(\.id)))
            answer.keywords = keywords
            answer.meetingIds = blocks.map(\.id)
            answer.dateFrom = range?.lowerBound
            answer.dateTo = range?.upperBound
            return QuestionRecord(meetingId: nil, scope: scope.rawValue, question: question, answer: Self.json(answer), provider: provider.rawValue)
        }
    }

    /// 問題有時間範圍（R139.3）時那段期間的會議排前面（新到舊），再補用每個關鍵詞搜尋、依命中數和日期挑的；最多 8 場。
    /// 每場帶摘要、決議、待辦和命中的段落（前後各一段），總長 40,000 字以內
    func askBlocks(keywords: [String], scope: AskScope, folder: Int64?, range: ClosedRange<String>? = nil) -> [AskPrompt.MeetingBlock] {
        var hits: [Int64: [SearchHit]] = [:]
        for keyword in keywords {
            for hit in (try? db.search(keyword, limit: 300)) ?? [] { hits[hit.meetingId, default: []].append(hit) }
        }
        let cutoff = DateText.string(Date().addingTimeInterval(-30 * 86_400))
        // 「目前的資料夾」包含所有子資料夾（R153.3）
        let folders = folder.map(folderScope) ?? []
        func inScope(_ meeting: Meeting) -> Bool {
            guard meeting.deletedAt == nil else { return false }
            switch scope {
            case .all: return true
            case .folder: return meeting.folderId.map(folders.contains) == true
            case .recent: return meeting.meetingDate >= cutoff
            }
        }
        let searched: [(meeting: Meeting, hits: [SearchHit])] = hits.compactMap { id, list in
            guard let meeting = try? db.meeting(id), inScope(meeting) else { return nil }
            return (meeting, list)
        }
        .sorted { a, b in a.hits.count != b.hits.count ? a.hits.count > b.hits.count : a.meeting.meetingDate > b.meeting.meetingDate }
        var candidates: [(meeting: Meeting, hits: [SearchHit])] = []
        if let range {
            // 清單裡的會議沒有帶紀錄的內容：挑到的從資料庫重讀
            candidates = meetings.filter { range.contains($0.meeting.meetingDate) }.compactMap { try? db.meeting($0.id) }.filter(inScope)
                .sorted { $0.meetingDate != $1.meetingDate ? $0.meetingDate > $1.meetingDate : ($0.id ?? 0) > ($1.id ?? 0) }
                .map { meeting in (meeting, hits[meeting.id ?? -1] ?? []) }
        }
        let picked = Set(candidates.compactMap(\.meeting.id))
        candidates += searched.filter { !picked.contains($0.meeting.id ?? -1) }
        var blocks: [AskPrompt.MeetingBlock] = []
        var total = 0
        for (meeting, list) in candidates.prefix(Self.askMeetingLimit) {
            let id = meeting.id!
            let language = meeting.meetingLanguage
            let notes = meeting.decodedNotes
            let summary = ((notes?.summary ?? []) + (notes?.decisions ?? [])).map { $0.time.isEmpty ? $0.text : "[\($0.time)] \($0.text)" }
                + (notes?.actionItems ?? []).map { AskPrompt.actionLine($0, language: language) }
            let segments = (try? db.segments(id)) ?? []
            let names = Dictionary(uniqueKeysWithValues: ((try? db.speakers(id)) ?? []).map { ($0.idx, $0.name) })
            let index = Dictionary(segments.enumerated().compactMap { i, s in s.id.map { ($0, i) } }, uniquingKeysWith: { a, _ in a })
            var wanted = Set<Int>()
            for hit in list where hit.kind == .segment {
                if let i = index[hit.ref] { wanted.formUnion([i - 1, i, i + 1].filter { segments.indices.contains($0) }) }
            }
            let lines = wanted.sorted().map { i -> String in
                let s = segments[i]
                let speaker = s.speaker.map { (names[$0] ?? language.defaultSpeaker($0)) + language.text(zh: "：", en: ": ", ja: "：") } ?? ""
                return "[\(TimeFormat.string(s.start))] \(speaker)\(s.text)"
            }
            var block = AskPrompt.MeetingBlock(id: id, title: meeting.displayTitle, date: meeting.meetingDate, summary: summary, lines: lines)
            let size = (block.summary + block.lines).reduce(0) { $0 + $1.count }
            if total + size > Self.askCharacterLimit {
                // 放不下整場：只放到上限為止的段落
                let room = Self.askCharacterLimit - total - block.summary.reduce(0) { $0 + $1.count }
                guard room > 200 else { break }
                var used = 0
                block.lines = block.lines.prefix { used += $0.count; return used <= room }.map { $0 }
            }
            total += (block.summary + block.lines).reduce(0) { $0 + $1.count }
            blocks.append(block)
        }
        return blocks
    }

    /// 共用的流程：標記正在問、可以取消、存問答、更新畫面
    private func run(_ target: AskTarget, _ work: @escaping @MainActor () async throws -> QuestionRecord) {
        asking = target
        askTask = Task {
            defer {
                asking = nil
                askTask = nil
                askProcess = nil
            }
            do {
                // 送到雲端時帶這是哪一場的提問（LLMUse）；問所有會議沒有會議編號
                let record = try await LLMUse.$current.withValue(LLMUse(meeting: target.meetingId, purpose: "ask")) { try await work() }
                guard !Task.isCancelled else { return }
                try db.saveQuestion(record)
                UsageStats.shared.asked()
                // 等回答的時候可能已經換到別場：只在還看著這一場時重讀（meetingQuestions 整個 app 只有一份；回到這一場時分頁出現會再讀）
                switch target {
                case .meeting(let id):
                    if selection == id { loadMeetingQuestions(id) }
                case .live(let id):
                    // 錄音中問的：錄音畫面的清單；已經停止錄音、在看這場時是會議頁的「提問」分頁
                    if recorder.meetingId == id { loadLiveQuestions() }
                    if selection == id { loadMeetingQuestions(id) }
                case .all:
                    loadAllQuestions()
                }
            } catch is CancellationError {
            } catch {
                // CLI 被結束（按了取消）時也會丟錯誤
                if !Task.isCancelled { errorMessage = error.localizedDescription }
            }
        }
    }

    private static func json(_ answer: AskPrompt.Answer) -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        return String(decoding: (try? encoder.encode(answer)) ?? Data(), as: UTF8.self)
    }

    /// 點了回答裡的出處：打開那場會議、切到逐字稿、從那個時間點播放
    /// 問所有會議查到的那幾場（R133.1）：打開那場會議，停在紀錄
    func openSearchedMeeting(_ id: Int64) {
        openMainWindow?()
        showTrash = false
        selection = id
        tab = .summary
    }

    func openCitation(meetingId: Int64, time: String) {
        openMainWindow?()
        showTrash = false
        selection = meetingId
        tab = .transcript
        guard let seconds = TimeFormat.seconds(time) else { return }
        player.seek(to: seconds, play: false)
        if let id = detail?.segmentId(at: seconds) { flashSegment(id) }
    }
}

/// 問所有會議的進度（R133.2、design §107）
enum AskPhase: Equatable {
    /// 請整理工具想要找什麼（抽關鍵詞）
    case keywords
    /// 用這些詞找到幾場，正在整理回答
    case answering(keywords: [String], count: Int)
}

/// 點了錄音中回答的出處（design §129.1）：捲到哪一句；序號讓同一句點第二次也捲
struct LiveJump: Equatable {
    var line: UUID
    var serial: Int
}

/// 錄音中提問的規則（design §129、R154）
enum LiveAsk {
    /// 送出的即時逐字稿：只有定稿的句子（liveLines；還在變的那一句在 volatileText，不送），「[時間] 內容」
    static func transcript(_ lines: [Recorder.LiveLine]) -> [String] {
        AskPrompt.liveLines(lines.map { ($0.start, $0.text) })
    }

    /// 不能問的原因：即時逐字稿關著（而且沒有句子）→ 整理工具還沒設定好 → 還沒有定稿的句子；可以問是 nil
    static func unavailableReason(liveTranscription: Bool, hasLines: Bool, provider: String?) -> String? {
        if !liveTranscription && !hasLines { return String(localized: "即時逐字稿關著，錄完才能提問") }
        if let provider { return provider }
        if !hasLines { return String(localized: "開始說話後才能提問") }
        return nil
    }

    /// 出處的時間點對到即時逐字稿的哪一句（R154.2）：畫面上的時間剛好是它的那一句優先，
    /// 再來是時間落在 start～end 裡的（start 照畫面上的寫法取整數秒），都沒有就最接近的
    static func line(at seconds: Double, in lines: [Recorder.LiveLine]) -> UUID? {
        let second = Int(TimeFormat.sane(seconds))
        if let exact = lines.first(where: { Int(TimeFormat.sane($0.start)) == second }) { return exact.id }
        if let inside = lines.last(where: { $0.start.rounded(.down) <= seconds && seconds <= $0.end }) { return inside.id }
        func distance(_ line: Recorder.LiveLine) -> Double {
            seconds < line.start ? line.start - seconds : seconds > line.end ? seconds - line.end : 0
        }
        return lines.min { distance($0) < distance($1) }?.id
    }
}
