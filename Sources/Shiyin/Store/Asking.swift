import AppKit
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

    func question(id: Int64) throws -> QuestionRecord? {
        try pool.read { db in try QuestionRecord.fetchOne(db, key: id) }
    }

    /// 重新回答（R161.5）：同一個 id 換掉回答，清單裡的位置不變；回答中那一題被刪掉（清除問答紀錄）時新加一題，回答不會不見
    func replaceQuestion(id: Int64, with record: QuestionRecord) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE questions SET scope = ?, answer = ?, provider = ?, created_at = ? WHERE id = ?",
                           arguments: [record.scope, record.answer, record.provider, record.createdAt, id])
            if db.changesCount == 0 {
                var fresh = record
                try fresh.insert(db)
            }
        }
    }

    func deleteQuestion(id: Int64) throws {
        try pool.write { db in try db.execute(sql: "DELETE FROM questions WHERE id = ?", arguments: [id]) }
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

    /// 「清除問答紀錄…」（會議頁、錄音中、問所有會議）：整串刪掉、沒有復原，先確認（R160.4）；一題一題刪的不用
    func confirmClearQuestions(meetingId: Int64?, count: Int, then done: (() -> Void)? = nil) {
        AppDialog.present(ConfirmRequest(
            id: "clearQuestions", title: String(localized: "清除問答紀錄？"),
            message: meetingId == nil ? String(localized: "問所有會議的 \(count) 題問答都會刪掉，不能復原。")
                                      : String(localized: "這場會議的 \(count) 題問答都會刪掉，不能復原。"),
            confirmTitle: String(localized: "清除")) { [weak self] in
                self?.clearQuestions(meetingId: meetingId)
                done?()
            })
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

    /// meetingId：沒給是目前選的那一場；replacing：重新回答時換掉哪一題（R161.5）。
    /// 回傳送出了沒；沒送出（不能問、正在問別的）時輸入框的字要留著（R160.22）
    @discardableResult
    func askMeeting(_ question: String, meetingId: Int64? = nil, replacing: Int64? = nil) -> Bool {
        let question = question.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !question.isEmpty, asking == nil, let id = meetingId ?? selection, let meeting = try? db.meeting(id) else { return false }
        refreshSummarizerProblem()   // 送出前照當下的設定再算一次
        if let reason = askUnavailableReason { errorMessage = reason; return false }
        let provider = AppSettings.provider, model = AppSettings.model
        let language = meeting.meetingLanguage
        let names = Dictionary(uniqueKeysWithValues: ((try? db.speakers(id)) ?? []).map { ($0.idx, $0.name) })
        let lines = ((try? db.segments(id)) ?? []).map { s in
            let speaker = s.speaker.map { (names[$0] ?? language.defaultSpeaker($0)) + language.text(zh: "：", en: ": ", ja: "：") } ?? ""
            return "[\(TimeFormat.string(s.start))] \(speaker)\(s.text)"
        }
        // 追問用的之前的問答：重新回答時只取這一題前面的
        let earlier = ((try? db.questions(meetingId: id)) ?? []).filter { q in replacing.map { (q.id ?? 0) < $0 } ?? true }
        let history = earlier.suffix(3).compactMap { q in q.decoded.map { (q.question, AskPrompt.historyText($0, language: language)) } }
        let documents = ((try? db.documents(id)) ?? []).map(DocumentText.init)
        let screens = ((try? db.screens(id)) ?? []).map(ScreenText.init)
        let prompt = AskPrompt.meetingPrompt(meeting: meeting, notes: meeting.decodedNotes, lines: lines, history: history, question: question,
                                             today: AskPrompt.today, documents: documents, screens: screens)
        let system = AskPrompt.meetingSystem(language, documents: !documents.isEmpty, screens: !screens.isEmpty)
        let request = AskRequest(target: .meeting(id), question: question, provider: provider, replacing: replacing)
        run(request, record: { answer in
            QuestionRecord(meetingId: id, question: question, answer: Self.json(answer), provider: provider.rawValue)
        }) { context in
            context.documentCitations = !documents.isEmpty
            let raw = try await AskPrompt.generate(AskPrompt.Answer.self, provider: provider, model: model, system: system,
                                                   prompt: prompt, format: AskPrompt.meetingFormat, onStart: { self.askProcess = $0 },
                                                   onPartial: self.askPartial(context))
            return AskPrompt.validate(raw, meetingIds: nil, documentCitations: !documents.isEmpty)
        }
        return true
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
    /// 回傳送出了沒，同 askMeeting
    @discardableResult
    func askLive(_ question: String, replacing: Int64? = nil) -> Bool {
        let question = question.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !question.isEmpty, asking == nil, recorder.isRecording, let id = recorder.meetingId, let meeting = try? db.meeting(id) else { return false }
        refreshSummarizerProblem()   // 送出前照當下的設定再算一次
        if let reason = liveAskUnavailableReason { errorMessage = reason; return false }
        let provider = AppSettings.provider, model = AppSettings.model
        let lines = LiveAsk.transcript(recorder.liveLines)
        let earlier = liveQuestions.filter { q in replacing.map { (q.id ?? 0) < $0 } ?? true }
        let history = earlier.suffix(3).compactMap { q in q.decoded.map { (q.question, AskPrompt.historyText($0, language: meeting.meetingLanguage)) } }
        let documents = ((try? db.documents(id)) ?? []).map(DocumentText.init)
        let screens = ((try? db.screens(id)) ?? []).map(ScreenText.init)
        let prompt = AskPrompt.livePrompt(meeting: meeting, lines: lines, bookmarks: (try? db.bookmarks(id)) ?? [], history: history,
                                          question: question, today: AskPrompt.today, documents: documents, screens: screens)
        let system = AskPrompt.liveSystem(meeting.meetingLanguage, documents: !documents.isEmpty, screens: !screens.isEmpty)
        let request = AskRequest(target: .live(id), question: question, provider: provider, replacing: replacing)
        run(request, record: { answer in
            QuestionRecord(meetingId: id, scope: QuestionRecord.liveScope, question: question, answer: Self.json(answer), provider: provider.rawValue)
        }) { context in
            context.documentCitations = !documents.isEmpty
            let raw = try await AskPrompt.generate(AskPrompt.Answer.self, provider: provider, model: model, system: system,
                                                   prompt: prompt, format: AskPrompt.meetingFormat, onStart: { self.askProcess = $0 },
                                                   onPartial: self.askPartial(context))
            return AskPrompt.validate(raw, meetingIds: nil, documentCitations: !documents.isEmpty)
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

    /// fixedFolder：重新回答、重試時用原本的資料夾（nil 用現在選的）。回傳送出了沒，同 askMeeting
    @discardableResult
    func askAll(_ question: String, scope: AskScope, folder fixedFolder: Int64? = nil, replacing: Int64? = nil) -> Bool {
        let question = question.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !question.isEmpty, asking == nil else { return false }
        refreshSummarizerProblem()   // 送出前照當下的設定再算一次
        if let reason = askUnavailableReason { errorMessage = reason; return false }
        let provider = AppSettings.provider, model = AppSettings.model
        let language = MeetingLanguage.interface
        let folder = fixedFolder ?? folderFilter
        let today = AskPrompt.today
        askPhase = .keywords
        let request = AskRequest(target: .all, question: question, provider: provider, scope: scope, folder: scope == .folder ? folder : nil,
                                 replacing: replacing)
        run(request, record: { answer in
            var answer = answer
            answer.folder = scope == .folder ? folder : nil
            return QuestionRecord(meetingId: nil, scope: scope.rawValue, question: question, answer: Self.json(answer), provider: provider.rawValue)
        }) { context in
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
            // 存成一題之前補上用了哪些詞、送了哪些會議、哪段期間（停止時也補）
            let ids = blocks.map(\.id)
            context.meetingIds = Set(ids)
            context.complete = { answer in
                answer.keywords = keywords
                answer.meetingIds = ids
                answer.dateFrom = range?.lowerBound
                answer.dateTo = range?.upperBound
            }
            guard !blocks.isEmpty else {
                return AskPrompt.Answer(answer: range == nil ? String(localized: "找不到跟這個問題有關的會議。可以換個說法，或用會議裡實際講的詞再問一次。")
                                                             : String(localized: "\(range!.lowerBound)～\(range!.upperBound) 沒有會議，也找不到跟這個問題有關的會議。"),
                                        found: false, citations: [])
            }
            // 3. 回答（邊產生邊顯示，design §136.4）
            let raw = try await AskPrompt.generate(AskPrompt.Answer.self, provider: provider, model: model, system: AskPrompt.allSystem(language),
                                                   prompt: AskPrompt.allPrompt(language, blocks: blocks, question: question, today: today),
                                                   format: AskPrompt.allFormat, onStart: { self.askProcess = $0 },
                                                   onPartial: self.askPartial(context))
            return AskPrompt.validate(raw, meetingIds: Set(ids))
        }
        return true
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

    /// 共用的流程：標記正在問、可以停止、存問答（重新回答時換掉那一題）、更新畫面；失敗時留下這一題可以重試（R161.4）。
    /// record：把回答存成一題；work：問、回傳 validate 過的回答
    private func run(_ request: AskRequest, record: @escaping @MainActor (AskPrompt.Answer) -> QuestionRecord,
                     work: @escaping @MainActor (AskRun) async throws -> AskPrompt.Answer) {
        let context = AskRun(request: request, record: record)
        askRun = context
        asking = request.target
        askFailure = nil
        askRestore = nil
        askStream.start(request)
        askTask = Task {
            defer {
                // 停止後馬上又問了別的：那一題的狀態不能清掉
                if askRun === context { endAsk(context) } else { context.throttle?.close() }
            }
            do {
                // 送到雲端時帶這是哪一場的提問（LLMUse）；問所有會議沒有會議編號
                var answer = try await LLMUse.$current.withValue(LLMUse(meeting: request.target.meetingId, purpose: "ask")) { try await work(context) }
                guard !Task.isCancelled, askRun === context else { return }
                context.complete(&answer)
                saveAnswer(context.record(answer), for: request)
                UsageStats.shared.asked()
            } catch is CancellationError {
            } catch {
                // CLI 被結束（按了停止）時也會丟錯誤
                if !Task.isCancelled && askRun === context { askFailure = AskFailure(request: request, message: error.localizedDescription) }
            }
        }
    }

    /// 給 AskPrompt.generate 的 onPartial（design §136.4）：節流後在主執行緒讀一半的回答，只有還在問這一題時才更新
    func askPartial(_ context: AskRun) -> @Sendable (String) -> Void {
        let throttle = LLMStreamThrottle { [weak self, weak context] text in
            guard let self, let context, self.askRun === context else { return }
            self.askStream.draft = AskPrompt.partialAnswer(text, meetingIds: context.meetingIds, documentCitations: context.documentCitations)
        }
        context.throttle = throttle
        return throttle.onPartial
    }

    /// 存一題，重讀看得到的清單：等回答的時候可能已經換到別場，只在還看著這一場時重讀（meetingQuestions 整個 app 只有一份；回到這一場時分頁出現會再讀）
    private func saveAnswer(_ record: QuestionRecord, for request: AskRequest) {
        do {
            if let id = request.replacing { try db.replaceQuestion(id: id, with: record) } else { try db.saveQuestion(record) }
        } catch {
            errorMessage = error.localizedDescription
            return
        }
        reloadQuestions(meetingId: record.meetingId)
    }

    private func reloadQuestions(meetingId: Int64?) {
        guard let meetingId else { loadAllQuestions(); return }
        // 錄音中問的：錄音畫面的清單；已經停止錄音、在看這場時是會議頁的「提問」分頁
        if recorder.meetingId == meetingId { loadLiveQuestions() }
        if selection == meetingId { loadMeetingQuestions(meetingId) }
    }

    // MARK: 停止、重試、重新回答、刪除、拷貝（R161.3～R161.5）

    /// 「停止」：已經出現的內容存成一題、標「已停止」；還沒出字時不留，問題放回輸入框。
    /// 重新回答中停止：原本的回答留著、寫到一半的不存（成功才換掉，R161.5；2026-12-15 發版前的 code review）
    func stopAsk() {
        guard let context = askRun else { return }
        let draft = askStream.draft
        cancelAsk()
        endAsk(context)
        guard context.request.replacing == nil else { return }
        if var answer = draft, !answer.answer.isEmpty || !(answer.points ?? []).isEmpty || !(answer.suggestions ?? []).isEmpty {
            answer.stopped = true
            context.complete(&answer)
            saveAnswer(context.record(answer), for: context.request)
        } else {
            askRestore = AskRestore(target: context.request.target, question: context.request.question)
        }
    }

    /// 一題結束（答完、失敗、停止）時清掉進行中的狀態；正常結束和停止共用，加新的狀態時只改這裡
    private func endAsk(_ context: AskRun) {
        context.throttle?.close()
        askRun = nil
        asking = nil
        askPhase = nil
        askTask = nil
        askProcess = nil
        askStream.finish()
    }

    /// 失敗的那一題按「重試」
    func retryAsk() {
        guard let failure = askFailure, asking == nil else { return }
        askFailure = nil
        let request = failure.request
        switch request.target {
        case .meeting(let id): askMeeting(request.question, meetingId: id, replacing: request.replacing)
        // 錄音中問的：還在錄這場時照舊用即時逐字稿；已經停止錄音（在會議頁的提問分頁按重試）時改用這場的逐字稿問（同 reanswer）
        case .live(let id):
            if recorder.isRecording, recorder.meetingId == id { askLive(request.question, replacing: request.replacing) }
            else { askMeeting(request.question, meetingId: id, replacing: request.replacing) }
        case .all: askAll(request.question, scope: request.scope, folder: request.folder, replacing: request.replacing)
        }
    }

    /// 同一題再問一次，成功後換掉原本的回答。還在錄這場而且是錄音中問的用即時逐字稿，其他用正式逐字稿（存成一般的提問）；
    /// 問所有會議用原本的範圍和資料夾（記在回答裡；舊的紀錄沒記時用現在選的），那個資料夾刪掉了、或沒選資料夾時用所有會議
    func reanswer(_ record: QuestionRecord) {
        guard asking == nil, let id = record.id else { return }
        if let meetingId = record.meetingId {
            if record.isLive, recorder.isRecording, recorder.meetingId == meetingId { askLive(record.question, replacing: id) }
            else { askMeeting(record.question, meetingId: meetingId, replacing: id) }
        } else {
            var scope = AskScope(rawValue: record.scope) ?? .all
            var folder: Int64?
            if scope == .folder {
                folder = record.decoded?.folder ?? folderFilter
                if folderTree.folder(folder) == nil { scope = .all; folder = nil }
            }
            askAll(record.question, scope: scope, folder: folder, replacing: id)
        }
    }

    /// 這一題不能重新回答、刪除的原因（正在回答、整理工具不能用）；可以是 nil
    var questionActionBlocked: String? {
        if asking != nil { return String(localized: "正在回答上一個問題") }
        return askUnavailableReason
    }

    func deleteQuestion(_ record: QuestionRecord) {
        guard let id = record.id, askStream.request?.replacing != id else { return }
        try? db.deleteQuestion(id: id)
        reloadQuestions(meetingId: record.meetingId)
    }

    /// 離開那一頁時清掉失敗的那一題（R161.4）
    func clearAskFailure(_ target: AskTarget) {
        if askFailure?.request.target == target { askFailure = nil }
    }

    /// 拷貝回答（純文字，介面語言）
    func copyAnswer(_ record: QuestionRecord) {
        guard let answer = record.decoded else { return }
        let content = AnswerContent(answer, meetingTitle: { id in self.meetings.first { $0.id == id }?.meeting.displayTitle },
                                    meetingDate: { id in self.meetings.first { $0.id == id }?.meeting.meetingDate })
        copyText(content.plainText)
    }

    func copyText(_ text: String) {
        #if DEBUG
        if UserDefaults.standard.bool(forKey: "debugCaptureClipboard") { debugClipboard = text; return }
        #endif
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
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
        sidebarMode = .meetings
        selection = id
        tab = .summary
    }

    func openCitation(meetingId: Int64, time: String) {
        openMainWindow?()
        showTrash = false
        sidebarMode = .meetings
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

    /// 常用的問題（R162.4）：按鈕上的短名字、送出的問題
    static var quickQuestions: [(label: String, question: String)] {
        [(String(localized: "剛剛在講什麼"), String(localized: "最近幾分鐘在討論什麼？重點是什麼？")),
         (String(localized: "決定了什麼"), String(localized: "到目前為止決定了什麼？還有什麼還沒定案？")),
         (String(localized: "幫我想一句回覆"), String(localized: "針對剛剛的討論，幫我想一句現在可以說的回覆。")),
         (String(localized: "我可以問什麼"), String(localized: "有哪些地方還沒講清楚、我可以提出來問？"))]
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

/// 正在問的那一題（design §136.4）
struct AskRequest: Equatable {
    var target: AskTarget
    var question: String
    var provider: LLMProvider
    /// 問所有會議的範圍；範圍是「目前的資料夾」時是哪個資料夾（重試用同一個）
    var scope: AskScope = .all
    var folder: Int64?
    /// 重新回答：換掉哪一題（問答的 id）
    var replacing: Int64?
    var startedAt = Date()
}

/// 回答失敗的那一題（R161.4）
struct AskFailure: Equatable {
    var request: AskRequest
    var message: String
}

/// 還沒出字就停止的那一題（R161.3）：問題放回輸入框
struct AskRestore: Equatable {
    var target: AskTarget
    var question: String

    /// 放回去之後輸入框裡的字：已經在打下一題的留著打的，不蓋掉（R160.22）
    func putBack(over typed: String) -> String {
        typed.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? question : typed
    }
}

/// 正在回答的那一塊讀的（design §136.4）：出字時只有它重畫
@Observable @MainActor
final class AskStream {
    private(set) var request: AskRequest?
    /// 一半的回答（節流後才設）；還沒出字是 nil
    var draft: AskPrompt.Answer?

    func start(_ request: AskRequest) {
        self.request = request
        draft = nil
    }

    func finish() {
        request = nil
        draft = nil
    }
}

/// 一次提問進行中的東西（design §136.4）：節流、驗證出處要的、停止時怎麼存
@MainActor
final class AskRun {
    let request: AskRequest
    let record: (AskPrompt.Answer) -> QuestionRecord
    /// 驗證出處用：問所有會議是送出的會議；單場 nil
    var meetingIds: Set<Int64>?
    var documentCitations = false
    /// 存成一題之前補上的（問所有會議的關鍵詞、找到的會議、日期）
    var complete: (inout AskPrompt.Answer) -> Void = { _ in }
    var throttle: LLMStreamThrottle?

    init(request: AskRequest, record: @escaping (AskPrompt.Answer) -> QuestionRecord) {
        self.request = request
        self.record = record
    }
}
