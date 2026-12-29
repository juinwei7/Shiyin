import AVFoundation
import Foundation
import os

/// 整理會議紀錄（JobRunner 照工作的種類分檔，2026-12-01）
extension JobRunner {
    // MARK: 整理（design §8）

    /// 回傳要不要發通知：草稿沒做（正式逐字稿已經好了）、正式版取代了草稿時不發
    func summarize(_ job: Job, lane: JobLane, answers: [ReviewAnswer]?, draft: Bool = false, peopleOnly: Bool = false,
                           review: Bool = false) async throws -> Bool {
        guard let meeting = try db.meeting(job.meetingId) else { return false }
        // 草稿（design §21.3）：正式逐字稿已經好了就不做（短的會議轉錄比較快）
        if try draft && !db.segments(job.meetingId).isEmpty { return false }
        let provider = AppSettings.provider
        guard provider != .none else {
            throw LLMError.notConfigured(AppSettings.needsProviderSetup
                ? String(localized: "還沒設定整理工具，請到設定選擇 Claude、Codex 或 API")
                : String(localized: "整理工具設定為「不整理」，請到設定改成 Claude、Codex 或 API"))
        }
        running[lane]?.provider = provider
        running[lane]?.stage = draft ? String(localized: "整理草稿") : review ? String(localized: "找不確定的地方")
            : answers == nil ? String(localized: "整理") : String(localized: "校稿")
        let segments = try db.segments(job.meetingId, kind: draft ? "live" : "final")
        guard !segments.isEmpty || !meeting.userNotes.isEmpty else { throw LLMError.failed(String(localized: "還沒有逐字稿，請先完成轉錄")) }
        let templates = try db.templates()
        let template = templates.first { $0.id == meeting.templateId } ?? templates.first { $0.id == "general" }
        var definition = template?.definition(for: meeting.meetingLanguage) ?? TemplateDefinition.decode("{}")
        // 只補上每個人的重點（design §66）：範本只要 people，整理完只換掉 people，其他段落不動
        if peopleOnly {
            guard meeting.decodedNotes != nil else { return false }
            definition = TemplateDefinition(description: definition.description, sections: ["people"], custom: [], instruction: definition.instruction)
        }
        // 再找不確定的地方（design §88）：範本不要任何段落，只剩待確認
        if review {
            guard meeting.decodedNotes != nil else { return false }
            definition = TemplateDefinition(description: definition.description, sections: [], custom: [], instruction: definition.instruction)
        }
        let asked = review ? try db.askedReviewQuestions(job.meetingId) : []
        let context = NotesContext(
            meeting: meeting, segments: segments,
            speakers: Dictionary(uniqueKeysWithValues: try db.speakers(job.meetingId).map { ($0.idx, $0.name) }),
            bookmarks: try db.bookmarks(job.meetingId), glossary: try glossaryTerms(),
            template: definition,
            documents: try db.documents(job.meetingId).map(DocumentText.init),
            screens: try db.screens(job.meetingId).map(ScreenText.init))
        let prompt: String
        if let answers {
            guard let notes = meeting.decodedNotes else { return false }
            prompt = NotesPrompt.revise(context, notes: notes, answers: answers)
        } else if review, let notes = meeting.decodedNotes {
            prompt = NotesPrompt.moreReview(context, notes: notes, asked: asked)
        } else {
            prompt = NotesPrompt.summarize(context)
        }
        let system = NotesPrompt.system(meeting.meetingLanguage, documents: !context.documents.isEmpty, screens: !context.screens.isEmpty)
        // 會議中的畫面的圖片本身（design §83.5、D188）：能看圖的整理工具才送，縮圖在背景做
        let screens = context.screens, language = meeting.meetingLanguage
        let images = provider.sendsScreenImages && !screens.isEmpty
            ? await Task.detached(priority: .userInitiated) { ScreenPrompt.images(screens, language: language) }.value : []
        let purpose = draft ? "draft" : review ? "review" : peopleOnly ? "people" : answers == nil ? "summarize" : "revise"
        var notes = try await callLLM(lane, use: LLMUse(meeting: job.meetingId, purpose: purpose)) { onStart in
            try await LLMClient.generate(provider: provider, model: AppSettings.model, system: system, prompt: prompt, images: images, onStart: onStart)
        }
        guard isStillRunning(job) else { return false }
        // 中文會議用簡體時，整理完才轉（提示詞照舊，design §47.2、D154）
        let simplified = AppSettings.simplifiedChinese(for: meeting.meetingLanguage)
        if simplified { notes = notes.simplified() }
        /// 存紀錄：整理的期間改了說話者的名字時，整理工具寫的還是開始時的名字，先換成現在的（design §21.6、D296）。
        /// 讀名字和存紀錄在同一個交易裡，中間不會又被改名。save 拿到換好的紀錄
        func saving<T>(_ save: (MeetingNotes) throws -> T) throws -> T {
            try db.transaction {
                let names = Dictionary(uniqueKeysWithValues: try db.speakers(job.meetingId).map { ($0.idx, $0.name) })
                let renamed = context.renamedSpeakers(now: names, segments: try db.segments(job.meetingId, kind: draft ? "live" : "final"), simplified: simplified)
                var written = notes
                // 修正的期間確認過、略過的題目：整理工具照開始時的紀錄回，換名字之前比
                if answers != nil, let start = meeting.decodedNotes, let current = try db.meeting(job.meetingId)?.decodedNotes {
                    written.dropReviewItems(resolvedBetween: start, and: current, renamed: renamed, speakers: context.speakerNames(now: names),
                                            simplified: simplified, isDefaultName: AppDatabase.isDefaultSpeakerName)
                }
                return try save(written.replacingSpeakerNames(renamed, simplified: simplified, isDefaultName: AppDatabase.isDefaultSpeakerName))
            }
        }
        if peopleOnly {
            // 整理的期間紀錄可能被改過：用現在的紀錄，只換掉 people
            try saving { notes in
                guard var current = try db.meeting(job.meetingId)?.decodedNotes else { return }
                current.people = notes.people
                try db.saveNotes(job.meetingId, notes: current, by: nil, reason: String(localized: "補上每個人的重點"), source: .edit)
            }
            return false
        }
        if review {
            // 去掉空的、問過的（同一題只留一次），接在現在的紀錄後面；其他段落不動。問過的題目寫的是開始時的名字，換名字之前比；
            // 簡體時名字可能是繁體，轉過再比
            var seen = Set((simplified ? asked.map(ChineseScript.toSimplified) : asked).map(MeetingNotes.questionKey))
            let isNew = notes.reviewItems.map { item in
                let key = MeetingNotes.questionKey(item.question)
                return !key.isEmpty && seen.insert(key).inserted
            }
            try saving { notes in
                let found = zip(notes.reviewItems, isNew).filter(\.1).map(\.0)
                guard !found.isEmpty, var current = try db.meeting(job.meetingId)?.decodedNotes else { return }
                current.reviewItems += found
                try db.saveNotes(job.meetingId, notes: current, by: nil, reason: String(localized: "再找不確定的地方"), source: .edit)
            }
            onMoreReview?(job.meetingId, isNew.count { $0 })
            return false
        }
        if draft {
            return try saving { notes in
                // 整理草稿的期間正式逐字稿好了、或已經有會議紀錄：丟掉草稿
                guard try db.segments(job.meetingId).isEmpty, try db.meeting(job.meetingId)?.notes == nil else { return false }
                try db.saveNotes(job.meetingId, notes: notes, by: provider.rawValue, reason: String(localized: "草稿"), source: .draft, template: template?.id)
                return true
            }
        }
        let hadDraft = try db.meeting(job.meetingId)?.notesDraft ?? 0
        let replacedEdited = try saving { notes in
            try db.saveNotes(job.meetingId, notes: notes, by: provider.rawValue,
                             reason: answers == nil ? String(localized: "重新整理") : String(localized: "校稿"),
                             source: answers == nil ? .generated : .revised, template: template?.id)
        }
        if replacedEdited { onEditedDraftReplaced?(job.meetingId) }
        // 整理完有標題了，照資料夾的條件放（design §72）
        if let folder = try db.autoFile(job.meetingId) { onOrganized?(job.meetingId, folder) }
        return answers != nil || hadDraft == 0
    }
}
