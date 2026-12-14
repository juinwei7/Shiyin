import AVFoundation
import Foundation
import os

/// 輔助線的工作：猜說話者、逐字稿校正、精簡逐字稿（JobRunner 照工作的種類分檔，2026-12-01）
extension JobRunner {
    // MARK: 猜說話者（design §21.5、R19.2）

    /// 從對話內容猜還沒有名字的說話者，存成建議。輔助功能：失敗只記 log
    func nameSpeakers(_ job: Job, lane: JobLane) async {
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
            var suggestions = try await callLLM(lane, use: LLMUse(meeting: job.meetingId, purpose: "names")) { onStart in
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
    func correct(_ job: Job, lane: JobLane) async {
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
            let suggestions = try await callLLM(lane, use: LLMUse(meeting: job.meetingId, purpose: "correct")) { onStart in
                try await TranscriptCorrection.suggest(
                    context, provider: provider, model: AppSettings.model, onStart: onStart,
                    onProgress: { [weak self] value in self?.setProgress(value, lane: lane) })
            }
            guard isStillRunning(job) else { return }
            // 中文會議用簡體時，建議和原因轉成簡體（原文照逐字稿，已經對過，design §47.2）
            let script = { (text: String) in AppSettings.script(text, for: language) }
            let corrections = suggestions.compactMap { s in
                segments[s.segment].id.map {
                    Correction(meetingId: job.meetingId, segmentId: $0, original: s.original, suggestion: script(s.suggestion), reason: script(s.reason))
                }
            }
            try db.saveCorrections(job.meetingId, corrections)
            onCorrected?(job.meetingId, .success(corrections.count))
        } catch {
            log.error("transcript correction failed: \(error.logSummary, privacy: .public)")
            // 輔助工作不發通知，但正在看這場時要說（GitHub #60：失敗了畫面上什麼都沒有，「沒有反應」）
            // 按了取消、結束 app 時（工作已經不是執行中）不說：CLI 被結束時丟的是一般的失敗，不是 CancellationError（design §17.4「取消的不說」）
            if !(error is CancellationError), isStillRunning(job) { onCorrected?(job.meetingId, .failure(error)) }
        }
    }

    // MARK: 精簡逐字稿（R96、design §70）

    /// 每一句都存：整理工具改過的用改過的，沒改的存原文（有沒有產生過看有沒有這份）；中文會議用簡體時轉成簡體
    func clean(_ job: Job, lane: JobLane) async throws {
        guard let meeting = try db.meeting(job.meetingId) else { return }
        let provider = AppSettings.provider
        guard provider != .none else { throw LLMError.notConfigured(String(localized: "還沒設定整理工具，請到設定選擇 Claude、Codex 或 API")) }
        let segments = try db.segments(job.meetingId)
        guard !segments.isEmpty else { return }
        running[lane]?.provider = provider
        running[lane]?.stage = String(localized: "產生精簡版")
        let language = meeting.meetingLanguage
        let context = TranscriptCleanup.Context(language: language, segments: segments.map(\.text),
                                                simplified: AppSettings.simplifiedChinese(for: language))
        let changed = try await callLLM(lane, use: LLMUse(meeting: job.meetingId, purpose: "cleanup")) { onStart in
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
}
