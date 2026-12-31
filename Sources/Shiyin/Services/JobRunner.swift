import AVFoundation
import Foundation
import Observation
import os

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
        /// 算剩餘時間的起點（時間、當時的進度）：伺服器排完隊、等完開始轉的時候，排隊、等的時間不算進去；nil 是工作開始時、0
        var estimateFrom: (date: Date, progress: Double)?
        /// 按了取消、還沒停下來（載入模型時停不了，磁碟慢時要好幾秒）：畫面不再寫「轉錄中」
        var cancelled = false

        /// 畫面上的進度：在伺服器上排隊時進度不會動，不顯示百分比
        var shownProgress: Double? { server?.queued == true ? nil : progress }

        /// 預估剩餘秒數：從起點到現在的時間 ÷ 這段走了多少進度 × 還沒走的；在伺服器上排隊、等伺服器時沒有
        var remaining: TimeInterval? {
            guard let progress, server?.queued != true, server?.waiting != true else { return nil }
            let from = estimateFrom ?? (startedAt, 0)
            guard progress - from.progress > 0.03 else { return nil }
            return Date().timeIntervalSince(from.date) / (progress - from.progress) * (1 - progress)
        }
    }

    /// 只有 JobRunner 自己（含 JobRunner+*.swift）改；別的地方只讀
    var running: [JobLane: Running] = [:]
    @ObservationIgnored let db: AppDatabase
    @ObservationIgnored private var sleepers: [JobLane: Task<Void, Never>] = [:]
    /// 正在結束 app：不再領工作（terminateAll 剛放回排隊的不能被下一圈又領走）
    @ObservationIgnored private var terminating = false
    /// 擋住系統睡眠的 activity（每條線一個）：工作在跑時拿著，等企業伺服器（連不上、登入失效、額度用完）時放掉，
    /// 不然筆電會為了一個只是在等的工作整晚不睡（design §20.14）
    @ObservationIgnored private var activities: [JobLane: NSObjectProtocol] = [:]
    @ObservationIgnored var onChange: (() -> Void)?
    @ObservationIgnored var onFinished: ((Job, Error?) -> Void)?
    /// 自動放進資料夾了（design §72）：會議 id、資料夾
    @ObservationIgnored var onOrganized: ((Int64, Int64?) -> Void)?
    @ObservationIgnored var onAudioReplaced: ((Int64) -> Void)?
    /// 正式版取代了使用者改過的草稿（design §21.3）
    @ObservationIgnored var onEditedDraftReplaced: ((Int64) -> Void)?
    /// 重新辨識說話者做完（分出幾位）或失敗（design §23.3）
    @ObservationIgnored var onRediarized: ((Int64, Result<Int, Error>) -> Void)?
    /// 檢查可能聽錯的字做完（找到幾處）或失敗（GitHub #60）
    @ObservationIgnored var onCorrected: ((Int64, Result<Int, Error>) -> Void)?
    /// 再找不確定的地方做完：會議 id、多找到幾題（design §88）
    @ObservationIgnored var onMoreReview: ((Int64, Int) -> Void)?
    /// 有這個語言的會議要轉錄、模型還沒下載：開始下載（這一場先用 macOS 內建，design §21.17）。AppModel 接到 ModelStore
    @ObservationIgnored var onModelNeeded: ((MeetingLanguage) -> Void)?
    /// 要分說話者了：這個語言用的模型還沒下載就在背景下載（R181.2），這一場不等它。AppModel 接到 ModelStore
    @ObservationIgnored var onDiarizationModelNeeded: ((MeetingLanguage) -> Void)?
    /// 連不上企業伺服器太久，自動改在這台電腦轉錄了（R93）：AppModel 發通知
    @ObservationIgnored var onServerFallback: ((Meeting) -> Void)?

    /// 使用者按了「改在這台電腦轉錄」的工作（R50.5）：只在記憶體，app 重開後照設定
    @ObservationIgnored var localJobs: Set<Int64> = []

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
            .first { $0.job.meetingId == meetingId && !$0.job.kind.isAuxiliary && !$0.cancelled }
    }

    func cancel(meetingId: Int64) {
        do {
            stop(try db.cancelJobs(meetingId))
        } catch {
            log.error("cancel failed: \(error.localizedDescription)")
        }
        onChange?()
    }

    /// 已經在資料庫裡取消的工作（cancelJobs 的回傳）：正在跑的停下來
    func stop(_ ids: [Int64]) {
        for (lane, state) in running where ids.contains(state.job.id ?? -1) {
            running[lane]?.cancelled = true
            state.cancelAction?()
        }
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
                    onModelNeeded?(language)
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

    func keepAwake(_ lane: JobLane, _ awake: Bool) {
        if awake, activities[lane] == nil {
            activities[lane] = ProcessInfo.processInfo.beginActivity(
                options: [.idleSystemSleepDisabled, .userInitiated], reason: String(localized: "拾音正在轉錄或整理會議紀錄"))
        } else if !awake, let activity = activities.removeValue(forKey: lane) {
            ProcessInfo.processInfo.endActivity(activity)
        }
    }

    private func execute(_ job: Job, lane: JobLane) async {
        running[lane] = Running(job: job)
        keepAwake(lane, true)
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
            case .download: try await download(job, lane: lane)
            }
        } catch {
            failure = error
        }
        keepAwake(lane, false)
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
                        SummarizerPause.pause(provider, after: failure)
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

    func isStillRunning(_ job: Job) -> Bool { (try? db.jobStatus(job.id!)) == .running }

    /// 進度：整數的百分比變了才設。running 每改一次，讀工作狀態的畫面（側欄每一列、逐字稿、會議頁、選單列）都跟著重算，
    /// 引擎的回呼比 1% 密得多（值真的變了才設，CLAUDE.md 的坑）
    func setProgress(_ value: Double, lane: JobLane) {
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
    /// use：哪一場會議的哪一種工作（送到雲端時帶在標頭，LLMUse）
    func callLLM<T>(_ lane: JobLane, use: LLMUse, _ work: @escaping @MainActor (_ onStart: @escaping (Subprocess) -> Void) async throws -> T) async throws -> T {
        var process: Subprocess?
        let task = Task { @MainActor in try await LLMUse.$current.withValue(use) { try await work { process = $0 } } }
        running[lane]?.cancelAction = { process?.terminate(); task.cancel() }
        return try await task.value
    }

    /// 自己的詞＋公司的詞（R53.2）：轉錄、猜說話者、校正、整理共用
    func glossaryTerms() throws -> [String] { CompanyGlossary.merged(try db.glossary().map(\.term)) }

    /// 轉錄用的詞彙表（R124、design §98.3）：跟這場有關的詞排前面，提示放不下的才是不相關的詞。
    /// 要讀之前十幾場的逐字稿、逐詞比對，在背景做；log 不寫詞
    func transcriptionGlossary(_ meetingId: Int64) async throws -> [String] {
        let terms = try glossaryTerms()
        guard terms.count > 1 else { return terms }
        let db = self.db, started = Date()
        let ranked = try await Task.detached(priority: .userInitiated) {
            GlossaryOrder.rank(terms, try db.glossaryContext(meetingId), groups: try db.glossaryGroups(of: terms))
        }.value
        log.info("transcribe glossary: \(terms.count) terms, \(ranked.related) related, \(Int(Date().timeIntervalSince(started) * 1000)) ms")
        return ranked.terms
    }
}
