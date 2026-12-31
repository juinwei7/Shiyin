import AVFoundation
import Foundation
import os

/// 重新辨識說話者（JobRunner 照工作的種類分檔，2026-12-01）
extension JobRunner {
    // MARK: 重新辨識說話者（design §23.3、R22）

    /// 只重跑說話者辨識，用這場記住的人數；逐字稿文字、校正、重點、會議紀錄都不動
    func rediarize(_ job: Job, lane: JobLane) async throws {
        guard let meeting = try db.meeting(job.meetingId) else { return }
        do {
            running[lane]?.stage = String(localized: "重新辨識說話者")
            let samples = try await AudioDecoder.decode(meeting.audioURL)
            guard isStillRunning(job) else { return }
            let report: @Sendable (Double) -> Void = { [weak self] value in Task { @MainActor in self?.setProgress(value, lane: lane) } }
            let (language, minSpeakers) = (meeting.meetingLanguage, meeting.minSpeakers)
            onDiarizationModelNeeded?(language)
            let task = Task { try await Diarizer.diarize(samples: samples, language: language, minSpeakers: minSpeakers, onProgress: report) }
            running[lane]?.cancelAction = { task.cancel() }
            let output = try await task.value
            guard isStillRunning(job) else { return }

            let segments = try db.segments(job.meetingId)
            let transcribed = segments.map { TranscribedSegment(start: $0.start, end: $0.end, text: $0.text, lowConfidence: $0.lowConfidence) }
            var (speakers, numbering) = Diarizer.assignNumbering(output.turns, to: transcribed)
            // 短句再跟每位說話者比一次（R34、design §6.3.2）；使用者改過的句子下面另外處理，不用查
            let locked = Set(segments.indices.filter { segments[$0].speakerManual })
            if let refined = try? await SpeakerRecheck.refine(transcribed, speakers: speakers, samples: samples, locked: locked) { speakers = refined }
            let source = meeting.channels == "both" ? "mix" : meeting.channels
            var voices: [Int: SpeakerVoice] = [:]
            for (raw, number) in numbering {
                if let embedding = output.voiceprints[raw] {
                    voices[number] = SpeakerVoice(embedding: embedding, seconds: output.speechSeconds[raw] ?? 0, source: source)
                }
            }
            let old = try db.speakers(job.meetingId)
            // 使用者改過說話者的句子（design §24.2）不照新的結果，跟著原本那位說話者對應到的新說話者
            var assigned = speakers
            var inherited = Self.inheritNames(old: old, segments: segments.filter { !$0.speakerManual },
                                              newSpeakers: zip(segments, speakers).filter { !$0.0.speakerManual }.map(\.1))
            let mapping = Self.oldToNew(segments: segments, newSpeakers: speakers)
            var extra: [Int: Int] = [:]
            var next = (speakers.compactMap { $0 }.max() ?? 0) + 1
            for (i, segment) in segments.enumerated() where segment.speakerManual {
                guard let o = segment.speaker else { continue }
                if let n = mapping[o] {
                    assigned[i] = n
                } else {
                    if extra[o] == nil {
                        extra[o] = next
                        // 預設名稱不沿用（編號變了，用新編號的預設名稱）
                        if let speaker = old.first(where: { $0.idx == o }), speaker.nameSource != "default" {
                            inherited[next] = (speaker.name, speaker.nameSource, speaker.personId)
                        }
                        next += 1
                    }
                    assigned[i] = extra[o]
                }
            }
            try db.reassignSpeakers(job.meetingId, segmentSpeakers: zip(segments, assigned).compactMap { s, n in s.id.map { ($0, n) } },
                                    voices: voices, inherited: inherited)
            try db.setSpeakerCheck(job.meetingId, output.quality?.mergeRisk)
            // 沿用使用者取的名字：用新的、比較乾淨的分群重新學聲紋（自動帶入的名字本來就不學）。
            // 使用者說過不要用這個人的聲音（R130.2）：照名字沿用那個選擇，不偷偷學回去（design §104.1）
            let declined = Set(old.filter { !$0.learnVoice }.map { $0.name.lowercased() })
            for (idx, item) in inherited where item.source != "voiceprint" {
                try db.learnVoiceprint(job.meetingId, idx: idx, name: item.name, source: item.source,
                                       learn: !declined.contains(item.name.lowercased()))
            }
            if AppSettings.voiceprints { try db.matchVoiceprints(job.meetingId) }
            if AppSettings.summarizerReady, try db.speakers(job.meetingId).contains(where: { $0.nameSource == "default" }) {
                try db.enqueue(job.meetingId, kind: .nameSpeakers)
            }
            let count = Set(assigned.compactMap { $0 }).count
            log.info("rediarized meeting \(job.meetingId): \(count) speakers, \(inherited.count) names kept")
            onRediarized?(job.meetingId, .success(count))
            wake()
        } catch {
            onRediarized?(job.meetingId, .failure(error))
            throw error
        }
    }

    /// 舊的說話者 → 新的說話者：舊的那位（沒被使用者改過的）段落分到最多的新說話者（design §24.2）
    nonisolated static func oldToNew(segments: [Segment], newSpeakers: [Int?]) -> [Int: Int] {
        var byOld: [Int: [Int: Double]] = [:]
        for (segment, new) in zip(segments, newSpeakers) where !segment.speakerManual {
            guard let new, let o = segment.speaker else { continue }
            byOld[o, default: [:]][new, default: 0] += max(0, segment.end - segment.start)
        }
        return byOld.compactMapValues { $0.max(by: { $0.value < $1.value })?.key }
    }

    /// 名字沿用（design §23.3）：新的說話者 n 的段落（依秒數）有 60% 以上原本是同一位取過名字的 o，
    /// 而且 o 原本的段落分到 n 最多，n 就沿用 o 的名字、名字來源、連到的人
    nonisolated static func inheritNames(old: [SpeakerName], segments: [Segment], newSpeakers: [Int?])
        -> [Int: (name: String, source: String, personId: Int64?)] {
        let named = Dictionary(old.filter { $0.nameSource != "default" }.map { ($0.idx, $0) }, uniquingKeysWith: { a, _ in a })
        var byNew: [Int: [Int: Double]] = [:]   // 新 → 舊 → 秒數
        var byOld: [Int: [Int: Double]] = [:]   // 舊 → 新 → 秒數
        for (segment, new) in zip(segments, newSpeakers) {
            guard let new, let oldSpeaker = segment.speaker else { continue }
            let seconds = max(0, segment.end - segment.start)
            byNew[new, default: [:]][oldSpeaker, default: 0] += seconds
            byOld[oldSpeaker, default: [:]][new, default: 0] += seconds
        }
        var result: [Int: (name: String, source: String, personId: Int64?)] = [:]
        for (new, shares) in byNew {
            let total = shares.values.reduce(0, +)
            guard total > 0, let top = shares.max(by: { $0.value < $1.value }), top.value / total >= 0.6,
                  let speaker = named[top.key],
                  byOld[top.key]?.max(by: { $0.value < $1.value })?.key == new else { continue }
            result[new] = (speaker.name, speaker.nameSource, speaker.personId)
        }
        return result
    }
}
