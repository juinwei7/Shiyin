import AVFoundation
import Foundation
import os

/// 轉錄（JobRunner 照工作的種類分檔，2026-12-01）
extension JobRunner {
    // MARK: 轉錄（design §6）

    /// 正式轉錄前用整場確認語言（design §138.3、R166.3）：語言不是使用者選的、偵測的模型已經有了（不為這個等下載）、
    /// 還沒送上伺服器才叫（送上去的語言記在工作裡）；平均最有把握的語言跟現在的語系不同才換（同錄音時，粵語的會議偵測到中文不換）。只回傳，存不存由轉錄決定
    func checkLanguage(_ meeting: Meeting, audio: URL) async -> MeetingLanguage? {
        guard meeting.languageSource != LanguageSource.manual.rawValue,
              ModelStore.isDownloaded(.languageDetection) else { return nil }
        let current = meeting.meetingLanguage
        do {
            guard let probabilities = try await LanguageDetector.wholeFile(audio, modelPath: ModelStore.path(.languageDetection).path),
                  let (best, p) = probabilities.max(by: { $0.value < $1.value }).map({ ($0.key, $0.value) }) else { return nil }
            let summary = probabilities.sorted { $0.key.rawValue < $1.key.rawValue }
                .map { "\($0.key.rawValue) \(String(format: "%.2f", $0.value))" }.joined(separator: ", ")
            log.info("whole-file language check: \(summary, privacy: .public)")
            guard best.profile.family != current.profile.family, p >= LanguageDetector.threshold else { return nil }
            return best
        } catch {
            log.error("whole-file language check failed: \(error.localizedDescription, privacy: .public)")
            return nil
        }
    }

    func transcribe(_ job: Job, lane: JobLane) async throws {
        guard var meeting = try db.meeting(job.meetingId) else { return }
        let startedAt = Date()
        var sent = (try? JSONDecoder().decode(TranscribePayload.self, from: Data((job.payload ?? "{}").utf8))) ?? TranscribePayload()
        // 偵測之後使用者自己選了別的語言：伺服器上那份是舊的語言，不接著拿，照他選的重新送
        if let language = sent.detected, language != meeting.language, meeting.languageSource == LanguageSource.manual.rawValue {
            let old = sent.remoteId
            Task { await ServerTranscriber.remove(old) }
            sent = sent.with(remoteId: nil, detected: nil, from: meeting.meetingLanguage)
            if let id = job.id, let data = try? JSONEncoder().encode(sent) { try db.setJobPayload(id, String(decoding: data, as: UTF8.self)) }
        }
        let payload = sent
        // 沒人說話太久而自動停止的錄音：只轉錄到最後說話後 15 秒，錄音檔不動（design §35.3、R48.3）
        let until = payload.until
        let audio = meeting.audioURL
        // 複製前段（幾小時的錄音幾百 MB）在背景做
        let trimmed = until == nil ? nil : try await Task.detached { try AudioTrim.prefix(of: audio, seconds: until!) }.value
        defer { if let trimmed { try? FileManager.default.removeItem(at: trimmed.deletingLastPathComponent()) } }
        if let until, trimmed != nil { log.info("transcribing only the first \(Int(until))s (idle auto-stop)") }
        // 正式轉錄前用整場確認語言（design §138.3）：只看要轉的那段，換了就用新的語言轉（那個語言的模型還沒有就開始下載，這一場同 D35）；
        // 轉完才存進會議（記下換掉之前的語言給會議頁「改回」），中途取消、失敗不留；送上伺服器之後記在工作裡，重開接著等的照那個語言
        let original = payload.detectedFrom.flatMap(MeetingLanguage.init(rawValue:)) ?? meeting.meetingLanguage
        let detected: MeetingLanguage? = payload.remoteId != nil ? payload.detected.flatMap(MeetingLanguage.init(rawValue:))
            : await checkLanguage(meeting, audio: trimmed ?? meeting.audioURL)
        if let detected {
            meeting.language = detected.rawValue
            // 用企業伺服器、拾音雲端轉的不用這台的模型
            if !AppSettings.useSystemTranscriber, !AppSettings.usesEnterpriseTranscription { onModelNeeded?(detected) }
        }
        guard isStillRunning(job) else { return }   // 確認語言要讀整個錄音，這段時間按了取消
        onDiarizationModelNeeded?(meeting.meetingLanguage)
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
                let updated = payload.with(remoteId: remoteId, detected: detected, from: original)
                if let id = job.id, let data = try? JSONEncoder().encode(updated) {
                    try? self?.db.setJobPayload(id, String(decoding: data, as: UTF8.self))
                }
            }
            pipeline.onServer = { [weak self] note in
                guard let self else { return }
                let old = running[lane]?.server
                if old != note { running[lane]?.server = note }
                // 排完隊、等完伺服器開始轉：剩餘時間從這時候算
                // 先讀出來再寫：寫 running[lane]?. 的同時又讀 running 會被當成同時存取，app 直接結束
                if let old, old.queued || old.waiting, note.map({ !$0.queued && !$0.waiting }) ?? true {
                    let from = (date: Date(), progress: running[lane]?.progress ?? 0)
                    running[lane]?.estimateFrom = from
                }
                keepAwake(lane, note?.waiting != true)
            }
            pipeline.switchToLocal = { [weak self] in job.id.map { self?.localJobs.contains($0) ?? false } ?? false }
            return pipeline
        }
        var pipeline = try makePipeline(local: false)
        if pipeline.options.engine == .system && !AppSettings.useSystemTranscriber {
            log.info("transcription model not ready, using the system recognizer")
        }
        let result: TranscriptionResult
        do {
            guard let value = try await pipeline.run(trimmed ?? meeting.audioURL) else { return }
            result = value
        } catch let switched as ServerTranscriber.SwitchToLocal {
            // 改在這台 Mac 轉（R50.5）：用本機的引擎，模型還沒下載好就先下載、先用 macOS 內建（同 D35）；
            // 連不上太久自動改的（R93）發通知
            running[lane]?.server = nil
            if switched.automatic { onServerFallback?(meeting) }
            pipeline = try makePipeline(local: true)
            if !AppSettings.useSystemTranscriber { onModelNeeded?(meeting.meetingLanguage) }
            guard let value = try await pipeline.run(trimmed ?? meeting.audioURL) else { return }
            result = value
        }
        if let id = job.id { localJobs.remove(id) }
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
        // 最後一段（說話者辨識、短句再確認）跑的時候被取消、會議被丟掉：不存逐字稿、不排後面的整理（每個引擎都經過這裡）。
        // 跟存在同一個交易裡看：雲端剛套用別台剪短的版本時會取消這個工作（design §117.3），看完才存的話會把它蓋掉。
        // 整場確認語言換的語言：轉錄成功了才跟逐字稿一起存（design §138.3），之後的整理照新的語言
        // 幾千段的逐字稿連搜尋索引一起寫要幾十到上百毫秒，在背景寫（design §118.3）
        let db = self.db
        let saved = try await Task.detached(priority: .userInitiated) {
            try db.transaction {
                guard try db.jobStatus(job.id!) == .running else { return false }
                try db.saveTranscript(job.meetingId, segments: segments, duration: Int(savedDuration.rounded()),
                                      speakerCount: speakers.compactMap { $0 }.max() ?? 0, voices: result.voices,
                                      transcribedWith: transcribedWith, detected: detected.map { ($0, original) })
                return true
            }
        }.value
        guard saved else { await ServerTranscriber.remove(result.serverJob); return }
        // 伺服器上那份（錄音、結果）存好了才刪（design §36.3）：之前結束 app 的話，下次直接再拿結果、不用重傳重轉
        if let serverJob = result.serverJob { Task { await ServerTranscriber.remove(serverJob) } }
        // 匿名使用統計（design §30.1）：語音長度、實際花的時間、引擎；說話者辨識跟 pipeline 的條件一樣
        UsageStats.shared.transcribed(seconds: duration, wallSeconds: Date().timeIntervalSince(startedAt),
                                      engine: pipeline.options.engine == .server ? "server" : transcribedWith, language: meeting.meetingLanguage,
                                      imported: ["import", "url"].contains(meeting.source), diarized: pipeline.options.diarize && duration > 5)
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
}
