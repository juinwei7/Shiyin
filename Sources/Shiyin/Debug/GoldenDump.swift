#if DEBUG
import AppKit
import FluidAudio
import Foundation
import GRDB
import SwiftUI

/// 產生 Windows 版用來比對的標準答案（design-windows §4）：讀 shared/golden/fixtures.json，用 Mac 的程式算出提示詞、範本、
/// 匯出、轉錄流程的規則、資料庫的結果，寫進輸出資料夾。只在 DEBUG 建置，不改任何正式的行為（R26.5）。
/// shiyinctl dump-golden <fixtures.json> <輸出資料夾>；做完寫 <輸出資料夾>/result.json
@MainActor
enum GoldenDump {
    private typealias Object = [String: Any]

    static func run(fixtures: String, output: String) {
        let out = URL(fileURLWithPath: output, isDirectory: true)
        var result: Object = [:]
        do {
            let data = try Data(contentsOf: URL(fileURLWithPath: fixtures))
            guard let root = try JSONSerialization.jsonObject(with: data) as? Object else { throw LLMError.badOutput("fixtures") }
            try? FileManager.default.removeItem(at: out)
            try FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)
            var dump = Writer(root: out)
            // 參考文件的測試檔放在 fixtures.json 旁邊的 documents/（design §39.7）
            let documentsFolder = URL(fileURLWithPath: fixtures).deletingLastPathComponent().appendingPathComponent("documents", isDirectory: true)
            let fixtures = Fixtures(root)
            prompts(fixtures, &dump)
            documents(fixtures, folder: documentsFolder, &dump)
            templates(&dump)
            exports(fixtures, &dump)
            mindMaps(fixtures, &dump)
            utilities(fixtures, &dump)
            organize(&dump)
            pipeline(fixtures, &dump)
            server(fixtures, &dump)
            shares(fixtures, &dump)
            cloud(fixtures, &dump)
            try database(fixtures, &dump)
            try migrateV18(fixtures, &dump)
            try mcp(fixtures, &dump)
            result["ok"] = true
            result["files"] = dump.count
        } catch {
            result["ok"] = false
            result["error"] = "\(error)"
        }
        try? FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)
        if let data = try? JSONSerialization.data(withJSONObject: result, options: [.prettyPrinted, .sortedKeys]) {
            try? data.write(to: out.appendingPathComponent("result.json"))
        }
    }

    // MARK: 輸出

    private struct Writer {
        let root: URL
        var count = 0

        mutating func text(_ path: String, _ text: String) {
            let url = root.appendingPathComponent(path)
            try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? Data(text.utf8).write(to: url)
            count += 1
        }

        mutating func json(_ path: String, _ object: Any) {
            let options: JSONSerialization.WritingOptions = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes, .fragmentsAllowed]
            // 不能轉成 JSON 的值（例如推論錯的型別）會丟 Objective-C 例外，先檢查
            guard object is NSNull || JSONSerialization.isValidJSONObject(object) else {
                text(path + ".error", "invalid JSON object: \(object)")
                return
            }
            guard let data = try? JSONSerialization.data(withJSONObject: object, options: options) else {
                text(path + ".error", "cannot encode")
                return
            }
            text(path, String(decoding: data, as: UTF8.self) + "\n")
        }
    }

    // MARK: 測試資料

    private struct MeetingFixture {
        var key: String
        var raw: Object
        var meeting: Meeting
        var segments: [Segment]
        var speakers: [Int: String]
        var voices: [Int: SpeakerVoice]
        var bookmarks: [Bookmark]
        var glossary: [String]
        var notes: MeetingNotes?
        var answers: [ReviewAnswer]
        var history: [(question: String, answer: String)]
        var question: String
        var knownPeople: [String]
        /// 會議所在資料夾的名字（R118：寫進資料庫時才建資料夾、拿 id）
        var folderName: String = ""
        /// 參考文件（design §39.7）：fixtures 的 meetingDocuments，name 含副檔名，直接給每頁的文字
        var documents: [MeetingDocument]
        /// 會議中的畫面（design §83.5）：fixtures 的 meetingScreens，直接給時間和辨識出的文字
        var screens: [ScreenText] = []
        var language: MeetingLanguage { meeting.meetingLanguage }

        /// 資料庫裡的說話者表：1 到最大編號，沒改名的是預設名稱（跟 saveTranscript 一樣）
        var speakerTable: [Int: String] {
            let count = segments.compactMap(\.speaker).max() ?? 0
            var table: [Int: String] = [:]
            for idx in stride(from: 1, through: count, by: 1) {
                table[idx] = speakers[idx] ?? language.defaultSpeaker(idx)
            }
            return table
        }
    }

    private struct Fixtures {
        let root: Object
        let meetings: [MeetingFixture]

        init(_ root: Object) {
            self.root = root
            // 參考文件放在 meetingDocuments（會議的 key → 文件），不動原本的會議資料
            let documents = root["meetingDocuments"] as? Object ?? [:]
            let screens = root["meetingScreens"] as? Object ?? [:]
            meetings = (root["meetings"] as? [Object] ?? []).map { o in
                var fx = GoldenDump.meetingFixture(o)
                fx.documents = (documents[fx.key] as? [Object] ?? []).map(GoldenDump.documentFixture)
                fx.screens = (screens[fx.key] as? [Object] ?? []).map { ScreenText(at: GoldenDump.double($0["at"]), text: $0["text"] as? String ?? "") }
                return fx
            }
        }

        func meeting(_ key: String) -> MeetingFixture { meetings.first { $0.key == key }! }
        subscript(_ key: String) -> Any? { root[key] }
    }

    nonisolated private static func meetingFixture(_ o: Object) -> MeetingFixture {
        let m = o["meeting"] as? Object ?? [:]
        var meeting = Meeting(meetingDate: m["meetingDate"] as? String ?? "", sourceFilename: m["sourceFilename"] as? String ?? "")
        meeting.title = m["title"] as? String ?? ""
        meeting.titleLocked = m["titleLocked"] as? Bool ?? false
        meeting.participants = m["participants"] as? String ?? ""
        meeting.durationSeconds = m["durationSeconds"] as? Int
        meeting.templateId = m["templateId"] as? String ?? "general"
        meeting.userNotes = m["userNotes"] as? String ?? ""
        meeting.language = m["language"] as? String ?? "zh"
        meeting.channels = m["channels"] as? String ?? "mic"
        meeting.createdAt = "2026-10-20T00:00:00Z"
        meeting.updatedAt = "2026-10-20T00:00:00Z"
        let segments = (o["segments"] as? [Object] ?? []).enumerated().map { i, s in
            Segment(meetingId: 0, seq: i, start: double(s["start"]), end: double(s["end"]), text: s["text"] as? String ?? "",
                    lowConfidence: s["lowConfidence"] as? Bool ?? false, speaker: s["speaker"] as? Int)
        }
        var speakers: [Int: String] = [:]
        for (k, v) in o["speakers"] as? Object ?? [:] { if let idx = Int(k), let name = v as? String { speakers[idx] = name } }
        var voices: [Int: SpeakerVoice] = [:]
        for (k, v) in o["voices"] as? Object ?? [:] {
            guard let idx = Int(k), let v = v as? Object else { continue }
            voices[idx] = SpeakerVoice(embedding: (v["embedding"] as? [Any] ?? []).map { Float(double($0)) },
                                       seconds: double(v["seconds"]), source: v["source"] as? String ?? "mix")
        }
        let bookmarks = (o["bookmarks"] as? [Object] ?? []).map {
            Bookmark(meetingId: 0, time: double($0["time"]), label: $0["label"] as? String ?? "")
        }
        let notes = (o["notes"] as? Object).flatMap { decodeNotes($0) }
        let answers = (o["answers"] as? [Object] ?? []).map {
            ReviewAnswer(time: $0["time"] as? String ?? "", question: $0["question"] as? String ?? "", answer: $0["answer"] as? String ?? "")
        }
        let history: [(question: String, answer: String)] = (o["history"] as? [Object] ?? []).map {
            (question: $0["question"] as? String ?? "", answer: $0["answer"] as? String ?? "")
        }
        return MeetingFixture(key: o["key"] as? String ?? "", raw: o, meeting: meeting, segments: segments, speakers: speakers,
                              voices: voices, bookmarks: bookmarks, glossary: o["glossary"] as? [String] ?? [], notes: notes,
                              answers: answers, history: history, question: o["question"] as? String ?? "",
                              knownPeople: o["knownPeople"] as? [String] ?? [], folderName: m["folder"] as? String ?? "", documents: [])
    }

    nonisolated private static func documentFixture(_ o: Object) -> MeetingDocument {
        MeetingDocument(meetingId: 0, name: o["name"] as? String ?? "", kind: o["kind"] as? String ?? "text",
                        pages: MeetingDocument.encodePages(o["pages"] as? [String] ?? []), ocr: o["ocr"] as? Bool ?? false)
    }

    nonisolated private static func double(_ value: Any?) -> Double {
        if let n = value as? NSNumber { return n.doubleValue }
        return 0
    }

    nonisolated private static func decodeNotes(_ object: Any) -> MeetingNotes? {
        guard let data = try? JSONSerialization.data(withJSONObject: object) else { return nil }
        return try? JSONDecoder().decode(MeetingNotes.self, from: data)
    }

    // MARK: 提示詞（R28.1）

    private static func prompts(_ f: Fixtures, _ w: inout Writer) {
        for fx in f.meetings {
            let l = fx.language
            let dir = "prompts/\(fx.key)/"
            w.text(dir + "notes-system.txt", NotesPrompt.system(l))
            func context(_ template: TemplateDefinition) -> NotesContext {
                NotesContext(meeting: fx.meeting, segments: fx.segments, speakers: fx.speakers, bookmarks: fx.bookmarks,
                             glossary: fx.glossary, template: template)
            }
            for builtin in BuiltinTemplates.all {
                let record = TemplateRecord(id: builtin.id, name: builtin.name, builtin: true, definition: builtin.definition.jsonString())
                w.text(dir + "summarize-\(builtin.id).txt", NotesPrompt.summarize(context(record.definition(for: l))))
            }
            if let custom = f["customTemplate"], let data = try? JSONSerialization.data(withJSONObject: custom),
               let json = String(data: data, encoding: .utf8) {
                let record = TemplateRecord(id: "custom-1", name: "客戶會議", builtin: false, definition: json)  // l10n-skip
                w.text(dir + "summarize-custom.txt", NotesPrompt.summarize(context(record.definition(for: l))))
            }
            let general = TemplateRecord(id: "general", name: "", builtin: true, definition: BuiltinTemplates.all[0].definition.jsonString())
            if let notes = fx.notes {
                w.text(dir + "revise.txt", NotesPrompt.revise(context(general.definition(for: l)), notes: notes, answers: fx.answers))
                // 再找不確定的地方（design §88）：範本只剩說明和額外指示，問過的題目用 answers 的題目
                let base = general.definition(for: l)
                w.text(dir + "review-more.txt", NotesPrompt.moreReview(
                    context(TemplateDefinition(description: base.description, sections: [], custom: [], instruction: base.instruction)),
                    notes: notes, asked: fx.answers.map(\.question)))
            }

            // 逐字稿校正：跟 JobRunner.correct 一樣組 Context
            let names = fx.speakerTable
            let speakerName = { (idx: Int?) -> String? in idx.map { names[$0] ?? l.defaultSpeaker($0) } }
            let correction = TranscriptCorrection.Context(
                language: l, title: fx.meeting.title, participants: fx.meeting.participantList,
                speakerNames: Array(Set(names.values)).sorted(), glossary: fx.glossary,
                segments: fx.segments.map { ($0.text, speakerName($0.speaker)) })
            w.text(dir + "correction-system.txt", TranscriptCorrection.system(l))
            w.text(dir + "correction-prompt.txt", TranscriptCorrection.prompt(correction, range: 0..<fx.segments.count))
            if let r = f["correctionRange"] as? [Int], r.count == 2, r[1] <= fx.segments.count {
                w.text(dir + "correction-prompt-range.txt", TranscriptCorrection.prompt(correction, range: r[0]..<r[1]))
            }
            // 精簡逐字稿（R96、design §70）：跟 JobRunner.clean 一樣組 Context
            let cleanup = TranscriptCleanup.Context(language: l, segments: fx.segments.map(\.text))
            w.text(dir + "clean-system.txt", TranscriptCleanup.system(l))
            w.text(dir + "clean-prompt.txt", TranscriptCleanup.prompt(cleanup, range: 0..<fx.segments.count))

            // 猜說話者：跟 JobRunner.nameSpeakers 一樣
            let unnamed = names.keys.sorted().filter { AppDatabase.isDefaultSpeakerName(names[$0]!) }
            let naming = SpeakerNaming.Context(
                language: l, meetingDate: fx.meeting.meetingDate, title: fx.meeting.title, participants: fx.meeting.participantList,
                knownPeople: fx.knownPeople, glossary: fx.glossary, unnamed: unnamed,
                speakerName: { names[$0] ?? l.defaultSpeaker($0) },
                segments: fx.segments.map { ($0.start, $0.speaker, $0.text) })
            w.text(dir + "naming-system.txt", SpeakerNaming.system(l))
            w.text(dir + "naming-prompt.txt", SpeakerNaming.prompt(naming))

            // 對一場會議提問：跟 AppModel.askMeeting 一樣組逐字稿
            let lines = fx.segments.map { s -> String in
                let speaker = s.speaker.map { (names[$0] ?? l.defaultSpeaker($0)) + l.text(zh: "：", en: ": ", ja: "：") } ?? ""
                return "[\(TimeFormat.string(s.start))] \(speaker)\(s.text)"
            }
            var meeting = fx.meeting
            meeting.notes = fx.notes?.jsonString()
            w.text(dir + "ask-meeting-system.txt", AskPrompt.meetingSystem(l))
            // 今天的日期（design §111）：fixtures 的 today
            let today = f["today"] as? String ?? "2026-10-20"
            w.text(dir + "ask-meeting-prompt.txt", AskPrompt.meetingPrompt(meeting: meeting, notes: meeting.decodedNotes, lines: lines,
                                                                           history: Array(fx.history.suffix(3)), question: fx.question, today: today))
            w.text(dir + "ask-all-system.txt", AskPrompt.allSystem(l))
            let blocks = (f["askAllBlocks"] as? [Object] ?? []).map {
                AskPrompt.MeetingBlock(id: Int64($0["id"] as? Int ?? 0), title: $0["title"] as? String ?? "", date: $0["date"] as? String ?? "",
                                       summary: $0["summary"] as? [String] ?? [], lines: $0["lines"] as? [String] ?? [])
            }
            w.text(dir + "ask-all-prompt.txt", AskPrompt.allPrompt(l, blocks: blocks, question: f["askAllQuestion"] as? String ?? "", today: today))
            w.text(dir + "keywords-system.txt", AskPrompt.keywordsSystem(l))
            w.text(dir + "keywords-prompt.txt", AskPrompt.keywordsPrompt(l, question: fx.question, today: today))

            // 有參考文件時（design §39.3）：沒有文件的檔案不變（R61.5）
            if !fx.documents.isEmpty {
                let texts = fx.documents.map(DocumentText.init)
                var withDocuments = context(general.definition(for: l))
                withDocuments.documents = texts
                w.text(dir + "notes-system-documents.txt", NotesPrompt.system(l, documents: true))
                w.text(dir + "summarize-general-documents.txt", NotesPrompt.summarize(withDocuments))
                if let notes = fx.notes {
                    w.text(dir + "revise-documents.txt", NotesPrompt.revise(withDocuments, notes: notes, answers: fx.answers))
                }
                w.text(dir + "ask-meeting-system-documents.txt", AskPrompt.meetingSystem(l, documents: true))
                w.text(dir + "ask-meeting-prompt-documents.txt", AskPrompt.meetingPrompt(
                    meeting: meeting, notes: meeting.decodedNotes, lines: lines, history: Array(fx.history.suffix(3)), question: fx.question,
                    today: today, documents: texts))
            }
            // 有會議中的畫面時（design §83.5）：沒有畫面的檔案不變（R109.6）；跟參考文件同時有時規則的編號接下去
            if !fx.screens.isEmpty {
                var withScreens = context(general.definition(for: l))
                withScreens.screens = fx.screens
                w.text(dir + "notes-system-screens.txt", NotesPrompt.system(l, screens: true))
                w.text(dir + "summarize-general-screens.txt", NotesPrompt.summarize(withScreens))
                if !fx.documents.isEmpty {
                    var both = withScreens
                    both.documents = fx.documents.map(DocumentText.init)
                    w.text(dir + "notes-system-documents-screens.txt", NotesPrompt.system(l, documents: true, screens: true))
                    w.text(dir + "summarize-general-documents-screens.txt", NotesPrompt.summarize(both))
                    w.text(dir + "ask-meeting-system-documents-screens.txt", AskPrompt.meetingSystem(l, documents: true, screens: true))
                }
                w.text(dir + "ask-meeting-system-screens.txt", AskPrompt.meetingSystem(l, screens: true))
                w.text(dir + "ask-meeting-prompt-screens.txt", AskPrompt.meetingPrompt(
                    meeting: meeting, notes: meeting.decodedNotes, lines: lines, history: Array(fx.history.suffix(3)), question: fx.question,
                    today: today, screens: fx.screens))
                w.json(dir + "screen-image-labels.json", fx.screens.map { ScreenPrompt.imageLabel($0.at, language: l) })
            }

            // 錄音中提問（design §129.2）：這場的段落當成即時逐字稿（只有開始時間和文字，沒有說話者）、筆記、標記重點、追問；
            // 有參考文件、畫面時另外一份（檔名接 -documents、-screens）
            let liveLines = AskPrompt.liveLines(fx.segments.map { ($0.start, $0.text) })
            func livePrompt(documents: [DocumentText] = [], screens: [ScreenText] = []) -> String {
                AskPrompt.livePrompt(meeting: fx.meeting, lines: liveLines, bookmarks: fx.bookmarks, history: Array(fx.history.suffix(3)),
                                     question: fx.question, today: today, documents: documents, screens: screens)
            }
            w.text(dir + "ask-live-system.txt", AskPrompt.liveSystem(l))
            w.text(dir + "ask-live-prompt.txt", livePrompt())
            if !fx.documents.isEmpty || !fx.screens.isEmpty {
                let suffix = (fx.documents.isEmpty ? "" : "-documents") + (fx.screens.isEmpty ? "" : "-screens")
                w.text(dir + "ask-live-system\(suffix).txt", AskPrompt.liveSystem(l, documents: !fx.documents.isEmpty, screens: !fx.screens.isEmpty))
                w.text(dir + "ask-live-prompt\(suffix).txt", livePrompt(documents: fx.documents.map(DocumentText.init), screens: fx.screens))
            }
        }

        w.text("schemas/notes.json", MeetingNotes.jsonSchema)
        w.text("schemas/ask-meeting.json", AskPrompt.meetingSchema)
        w.text("schemas/ask-all.json", AskPrompt.allSchema)
        w.text("schemas/keywords.json", AskPrompt.keywordsSchema)
        w.text("schemas/naming.json", SpeakerNaming.jsonSchema)
        w.text("schemas/correction.json", TranscriptCorrection.jsonSchema)
        w.text("schemas/clean.json", TranscriptCleanup.jsonSchema)
        let formats: [(String, LLMClient.OutputFormat)] = [
            ("notes", .meetingNotes), ("askMeeting", AskPrompt.meetingFormat), ("askAll", AskPrompt.allFormat),
            ("keywords", AskPrompt.keywordsFormat), ("naming", SpeakerNaming.format), ("correction", TranscriptCorrection.format), ("clean", TranscriptCleanup.format),
        ]
        w.json("schemas/formats.json", Dictionary(uniqueKeysWithValues: formats.map {
            ($0.0, ["toolName": $0.1.toolName, "toolDescription": $0.1.toolDescription, "schema": $0.1.schema])
        }))

        // whisper 的提示詞（design §16.4、§18.2）
        let glossaries = f["whisperGlossaries"] as? [[String]] ?? []
        var whisper: [Object] = []
        for language in MeetingLanguage.allCases {
            for (i, glossary) in glossaries.enumerated() {
                whisper.append(["language": language.rawValue, "glossary": i, "prompt": WhisperEngine.prompt(glossary: glossary, language: language)])
            }
        }
        w.json("whisper/prompts.json", whisper)
        var chunk: [Object] = []
        for fx in f.meetings {
            let transcribed = fx.segments.map { TranscribedSegment(start: $0.start, end: $0.end, text: $0.text, lowConfidence: $0.lowConfidence) }
            for count in [0, 1, transcribed.count] {
                let base = WhisperEngine.prompt(glossary: fx.glossary, language: fx.language)
                chunk.append(["key": fx.key, "previous": count,
                              "prompt": WhisperEngine.debugChunkPrompt(base: base, previous: Array(transcribed.prefix(count)), language: fx.language.whisperCode)])
            }
            // 很長的前一段：超過 120 字（英文 400 字）要截斷
            let long = (0..<40).map { TranscribedSegment(start: Double($0), end: Double($0) + 1, text: "第\($0)句 sentence number \($0)", lowConfidence: false) }  // l10n-skip
            chunk.append(["key": fx.key, "previous": "long",
                          "prompt": WhisperEngine.debugChunkPrompt(base: "P", previous: long, language: fx.language.whisperCode)])
        }
        w.json("whisper/chunk-prompts.json", chunk)
        w.json("whisper/hallucinations.json", WhisperEngine.hallucinationPhrases)
        let ratios = ["短", "this is a normal sentence without much repetition at all",  // l10n-skip
                      String(repeating: "重複", count: 40), String(repeating: "ha ", count: 30), "一二三四五六七八九十一二三四五六七八九十"]  // l10n-skip
        w.json("whisper/compression.json", ratios.map { ["text": $0, "ratio": WhisperEngine.compressionRatio($0)] })
        // 沒人講話時的輸出（design §6.2）：只是標記或標點、詞彙表被照抄
        let marks = ["[BLANK_AUDIO]", "[silence]", "(marker tapping)", "<|5.55|>", "-", "。", "（笑）", "【音樂】", "[音樂] 大家好",  // l10n-skip
                     "(1) 第一點", "好", "Hello (world)", "[a][b]", "<|0.00|>大家好", "()", "[ ]"]  // l10n-skip
        w.json("whisper/nonspeech.json", marks.map { ["text": $0, "nonSpeech": WhisperEngine.isNonSpeech($0)] })
        // 一次貼上好幾個詞彙（R94.1）
        let pasted = ["Redis", "Redis、Kubernetes、拾音", "Redis, kubernetes\nKubernetes；SendGrid;  \n\n  拾音 ", "  ", "A，B，a",  // l10n-skip
                      "Claude Code\r\nCodex", "第一行\n第二行、第三行"]  // l10n-skip
        w.json("util/glossary-split.json", pasted.map { ["input": $0, "terms": GlossaryInput.split($0)] as Object })
        // 轉錄時詞彙的順序（R124、§98.1）
        w.json("util/glossary-order.json", (f["glossaryOrderCases"] as? [Object] ?? []).map { c -> Object in
            let terms = c["terms"] as? [String] ?? []
            let context = GlossaryContext(meeting: c["meeting"] as? String ?? "", folder: c["folder"] as? [String] ?? [], recent: c["recent"] as? [String] ?? [])
            // 群組（design §100.2）：只有新的情況有，舊的情況結果不變
            let groups = (c["groups"] as? [[Int]])?.map { $0.map(Int64.init) }
            let ranked = GlossaryOrder.rank(terms, context, groups: groups ?? [])
            var out: Object = ["comment": c["comment"] as? String ?? "", "terms": terms, "meeting": context.meeting, "folder": context.folder,
                               "recent": context.recent, "ranked": ranked.terms, "related": ranked.related]
            if let groups { out["groups"] = groups }
            return out
        })
        // 詞彙表的檔案（R117、§91）：匯入的分法、匯出的格式、文字編碼
        let files = ["Redis\nKubernetes\n", "\u{FEFF}拾音\r\nClaude Code\r\n", "\"產品名\",\"客戶名\"\n\"Redis\",\"拾音\"", "甲\t乙\t丙\n丁", "", "  \n\n", "A；B、a，\"b\""]  // l10n-skip
        let exports: [[String]] = [[], ["Redis"], ["拾音", "Claude Code", "SendGrid"]]  // l10n-skip
        let big5 = String.Encoding(rawValue: CFStringConvertEncodingToNSStringEncoding(CFStringEncoding(CFStringEncodings.big5.rawValue)))
        let encoded: [Data] = [Data("Redis\n拾音\n".utf8), Data([0xEF, 0xBB, 0xBF]) + Data("拾音\n".utf8),  // l10n-skip
                               Data([0xFF, 0xFE]) + "拾音、詞彙表".data(using: .utf16LittleEndian)!, Data([0xFE, 0xFF]) + "拾音".data(using: .utf16BigEndian)!,  // l10n-skip
                               "拾音、詞彙表,Redis".data(using: big5)!, Data([0xA4])]  // l10n-skip
        w.json("util/glossary-file.json", [
            "parse": files.map { ["input": $0, "terms": GlossaryFile.terms(fromFile: $0)] as Object },
            "export": exports.map { ["terms": $0, "text": GlossaryFile.export($0)] as Object },
            "decode": encoded.map { ["base64": $0.base64EncodedString(), "text": GlossaryFile.decode($0).map { $0 as Any } ?? NSNull()] as Object },
        ] as Object)
        let abc = ["甲", "乙", "丙"], redis = glossaries.count > 1 ? glossaries[1] : [], claude = ["Claude", "Claude Code"]  // l10n-skip
        let echoes: [(String, [String], MeetingLanguage)] = [
            ("甲、乙、丙。", abc, .zh), ("詞彙：甲、乙、丙。", abc, .zh), ("甲。", abc, .zh), ("乙、丙", abc, .zh), ("丙、甲", abc, .zh),  // l10n-skip
            ("甲乙丙我們開始開會", abc, .zh), ("甲、乙、丙。", abc, .en), ("詞彙：", abc, .zh), ("", abc, .zh),  // l10n-skip
            ("Claude Code", claude, .en), ("Glossary: Claude, Claude Code.", claude, .en), ("claude claude code", claude, .en),
            ("Redis、Kubernetes、拾音", redis, .zh), ("我們用 Redis 和 Kubernetes", redis, .zh), ("拾音", redis, .zh),  // l10n-skip
            ("以下是繁體中文的工作會議錄音", [], .zh), ("用語：甲、乙", abc, .ja), ("용어: 甲, 乙", abc, MeetingLanguage(rawValue: "ko")!), ("詞彙：甲、乙", abc, MeetingLanguage(rawValue: "yue")!),  // l10n-skip
        ]
        w.json("whisper/echoes.json", echoes.map { text, glossary, language in
            let prompt = WhisperEngine.prompt(glossary: glossary, language: language)
            return ["text": text, "glossary": glossary, "language": language.rawValue, "prompt": prompt,
                    "echo": WhisperEngine.echoesGlossary(text, prompt: prompt, glossary: glossary)] as Object
        })
    }

    /// 沒有 sortedKeys 的 JSONEncoder 每次啟動鍵的順序都不同（範本的定義、說話者的復原資料）：重新排序後再寫，Windows 比對解析後的內容
    /// 說話者復原的快照裡刪掉的句子的校正建議、聲紋、人物的時間（design §144）：同資料表的時間欄位，寫成 <time>
    private static func scrubbingTimes(_ json: String) -> String {
        func scrub(_ value: Any) -> Any {
            if let object = value as? [String: Any] {
                return Dictionary(uniqueKeysWithValues: object.map { ($0.key, $0.key == "createdAt" ? "<time>" : scrub($0.value)) })
            }
            if let array = value as? [Any] { return array.map(scrub) }
            return value
        }
        guard let object = try? JSONSerialization.jsonObject(with: Data(json.utf8)),
              let data = try? JSONSerialization.data(withJSONObject: scrub(object)) else { return json }
        return String(decoding: data, as: UTF8.self)
    }

    private static func canonical(_ json: String) -> String {
        guard let object = try? JSONSerialization.jsonObject(with: Data(json.utf8), options: [.fragmentsAllowed]),
              let data = try? JSONSerialization.data(withJSONObject: object, options: [.sortedKeys, .withoutEscapingSlashes, .fragmentsAllowed])
        else { return json }
        return String(decoding: data, as: UTF8.self)
    }

    // MARK: 範本

    private static func templates(_ w: inout Writer) {
        var list: [Object] = []
        for t in BuiltinTemplates.all {
            var item: Object = ["id": t.id, "name": t.name, "jsonString": canonical(t.definition.jsonString())]
            if let english = BuiltinTemplates.english[t.id] {
                item["englishName"] = english.name
                item["englishJSON"] = canonical(english.definition.jsonString())
            }
            if let japanese = BuiltinTemplates.japanese[t.id] { item["japaneseJSON"] = canonical(japanese.jsonString()) }
            list.append(item)
        }
        w.json("templates/builtin.json", list)
        w.json("templates/section-labels.json", MeetingLanguage.allCases.map { l in
            ["language": l.rawValue, "labels": TemplateDefinition.builtinSectionIDs.map { TemplateDefinition.sectionLabel($0, language: l) }] as Object
        })
        w.json("templates/decode.json", ["{}", "{\"description\":\"d\"}", "not json",
                                         "{\"description\":\"d\",\"sections\":[\"summary\"],\"custom\":[],\"instruction\":\"i\"}"].map {
            ["input": $0, "output": canonical(TemplateDefinition.decode($0).jsonString())]
        })
    }

    // MARK: 匯出（R28.2、R28.3）

    private static func exports(_ f: Fixtures, _ w: inout Writer) {
        for fx in f.meetings {
            var meeting = fx.meeting
            meeting.notes = fx.notes?.jsonString()
            let bundle = ExportBundle(meeting: meeting, segments: fx.segments, speakers: fx.speakerTable, bookmarks: fx.bookmarks, notes: fx.notes)
            let dir = "export/\(fx.key)/"
            w.text(dir + "notes.md", NotesExporter.markdown(bundle))
            w.text(dir + "notes.txt", NotesExporter.plain(bundle))
            w.text(dir + "notes.html", NotesExporter.html(bundle))
            for (times, speakers) in [(true, true), (true, false), (false, true), (false, false)] {
                let suffix = "\(times ? "t" : "f")\(speakers ? "t" : "f")"
                w.text(dir + "transcript-\(suffix).txt", TranscriptExporter.text(bundle, format: "txt", times: times, speakers: speakers))
                w.text(dir + "transcript-\(suffix).md", TranscriptExporter.text(bundle, format: "md", times: times, speakers: speakers))
                w.text(dir + "transcript-\(suffix).html", TranscriptExporter.html(bundle, times: times, speakers: speakers))
            }
            w.text(dir + "transcript-t.srt", TranscriptExporter.text(bundle, format: "srt", times: true, speakers: true))
            w.text(dir + "transcript-f.srt", TranscriptExporter.text(bundle, format: "srt", times: true, speakers: false))
            w.text(dir + "transcript-t.vtt", TranscriptExporter.text(bundle, format: "vtt", times: true, speakers: true))
            w.text(dir + "transcript-f.vtt", TranscriptExporter.text(bundle, format: "vtt", times: true, speakers: false))
            // 中文會議用簡體（design §47.2）：整份轉，HTML 的字型各平台不同，只比文字格式
            if fx.key == "zh" {
                w.text(dir + "simplified/notes.md", ChineseScript.toSimplified(NotesExporter.markdown(bundle)))
                w.text(dir + "simplified/notes.txt", ChineseScript.toSimplified(NotesExporter.plain(bundle)))
                w.text(dir + "simplified/transcript-tt.txt", ChineseScript.toSimplified(TranscriptExporter.text(bundle, format: "txt", times: true, speakers: true)))
                w.text(dir + "simplified/transcript-t.srt", ChineseScript.toSimplified(TranscriptExporter.text(bundle, format: "srt", times: true, speakers: true)))
            }
            // 沒有會議紀錄、空的會議紀錄
            var empty = bundle
            empty.notes = MeetingNotes(title: "x")
            w.text(dir + "notes-empty.md", NotesExporter.markdown(empty))
            w.text(dir + "notes-empty.html", NotesExporter.html(empty))
            // 會議中的畫面（design §83.6）：會議紀錄最後一節、逐字稿插在時間點；HTML 是換成圖片之前的位置標記
            let screens = fx.screens.enumerated().map { i, screen in
                MeetingDocument(id: Int64(i + 1), meetingId: 0, name: MeetingDocument.screenFileName, file: "\(i + 1)/\(MeetingDocument.screenFileName)",
                                kind: DocumentKind.image.rawValue, pages: MeetingDocument.encodePages(screen.text.isEmpty ? [] : [screen.text]),
                                ocr: true, at: screen.at)
            }
            if !screens.isEmpty {
                var withScreens = bundle
                withScreens.screens = screens
                let folder = ScreenExport.folderName(for: URL(fileURLWithPath: "/tmp/notes.md"), language: fx.language)
                w.text(dir + "notes-screens.md", NotesExporter.markdown(withScreens, screenFolder: folder))
                w.text(dir + "notes-screens.html", NotesExporter.html(withScreens, screens: true))
                w.text(dir + "transcript-screens.md", TranscriptExporter.text(withScreens, format: "md", times: true, speakers: true, screenFolder: folder))
                w.text(dir + "transcript-screens.html", TranscriptExporter.html(withScreens, times: true, speakers: true, screens: true))
                w.json(dir + "screen-files.json", ScreenExport.fileNames(screens))
            }

            // .shiyin 封包的 JSON（design §10）：跟 MeetingPackage.export 一樣的編碼
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
            let m = meeting
            let info = MeetingPackage.MeetingJSON(
                title: m.title, titleLocked: m.titleLocked, meetingDate: m.meetingDate, participants: m.participants,
                sourceFilename: m.sourceFilename, durationSeconds: m.durationSeconds, templateId: m.templateId,
                userNotes: m.userNotes, channels: m.channels, folder: fx.folderName, folderPath: fx.folderName.isEmpty ? nil : [fx.folderName],
                language: m.language, notes: fx.notes, notesBy: "claude",
                speakers: bundle.speakers.map { MeetingPackage.SpeakerJSON(idx: $0.key, name: $0.value) }.sorted { $0.idx < $1.idx },
                bookmarks: fx.bookmarks.map { MeetingPackage.BookmarkJSON(time: $0.time, label: $0.label) })
            if let data = try? encoder.encode(info) { w.text("package/\(fx.key)/meeting.json", String(decoding: data, as: UTF8.self)) }
            let segments = fx.segments.map {
                MeetingPackage.SegmentJSON(start: $0.start, end: $0.end, text: $0.text, lowConfidence: $0.lowConfidence, speaker: $0.speaker)
            }
            if let data = try? encoder.encode(segments) { w.text("package/\(fx.key)/transcript.json", String(decoding: data, as: UTF8.self)) }
            let manifest = MeetingPackage.Manifest(format: MeetingPackage.formatVersion, app: "3.6.0", exportedAt: "2026-10-20T00:00:00Z",
                                                   audio: "audio.m4a")
            if let data = try? encoder.encode(manifest) { w.text("package/\(fx.key)/manifest.json", String(decoding: data, as: UTF8.self)) }
            // 參考文件（design §39.5）
            if !fx.documents.isEmpty, let data = try? encoder.encode(MeetingPackage.documentEntries(fx.documents)) {
                w.text("package/\(fx.key)/documents.json", String(decoding: data, as: UTF8.self))
            }
            // 會議中的畫面跟參考文件一起放，多一個 at（design §83.6）
            if !screens.isEmpty, let data = try? encoder.encode(MeetingPackage.documentEntries(fx.documents + screens)) {
                w.text("package/\(fx.key)/documents-screens.json", String(decoding: data, as: UTF8.self))
            }
        }
    }

    // MARK: 參考文件（design §39.7）

    private static func documents(_ f: Fixtures, folder: URL, _ w: inout Writer) {
        func texts(_ list: Any?) -> [DocumentText] {
            (list as? [Object] ?? []).map {
                DocumentText(name: $0["name"] as? String ?? "", kind: DocumentKind(rawValue: $0["kind"] as? String ?? "") ?? .text,
                             pages: $0["pages"] as? [String] ?? [])
            }
        }
        // 長度分配和組好的區塊
        // 會議中的畫面一次最多送幾張圖片、超過時挑哪幾張（design §83.5）
        w.json("screens/pick.json", (f["screenPickCounts"] as? [Int] ?? []).map { n -> Object in
            ["count": n, "picked": ScreenPrompt.pick((0..<n).map { ScreenText(at: Double($0), text: "") }).map { Int($0.at) }]
        })
        w.json("documents/budget.json", (f["documentBudget"] as? [Object] ?? []).map { c -> Object in
            let limit = c["limit"] as? Int ?? DocumentPrompt.limit
            let docs = texts(c["documents"])
            var blocks: Object = [:]
            for language in MeetingLanguage.allCases where !docs.isEmpty {
                blocks[language.rawValue] = DocumentPrompt.block(docs, language: language, limit: limit)
            }
            return ["limit": limit, "blocks": blocks,
                    "allocated": DocumentPrompt.allocate(docs, limit: limit).map {
                        ["pages": $0.pages, "includedPages": $0.includedPages, "includedChars": $0.includedChars,
                         "truncated": $0.truncated, "length": $0.document.length] as Object
                    }]
        })
        w.json("documents/normalize.json", (f["documentNormalize"] as? [String] ?? []).map {
            ["input": $0, "output": DocumentReader.normalize($0)]
        })
        // 檔名：種類、拖進來算不算文件、存的檔名；封包裡的位置安不安全
        w.json("documents/names.json", (f["documentNames"] as? [String] ?? []).map { name -> Object in
            let url = URL(fileURLWithPath: "/tmp/" + name)
            return ["name": name, "kind": DocumentReader.kind(of: url).map { $0.rawValue as Any } ?? NSNull(),
                    "dropped": DocumentReader.isDroppedDocument(url), "safeName": DocumentStore.safeName(name)]
        })
        w.json("documents/paths.json", (f["documentPaths"] as? [String] ?? []).map {
            ["path": $0, "safe": MeetingPackage.isSafeDocumentPath($0)] as Object
        })
        w.json("documents/pptx-targets.json", (f["pptxTargets"] as? [String] ?? []).map {
            ["target": $0, "path": OfficeText.resolve($0).map { $0 as Any } ?? NSNull()] as Object
        })
        // 測試檔讀出來的文字：docx、pptx、純文字（PDF、圖片兩邊的引擎不同，不比）
        let files = ((try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? []).filter { !$0.hasPrefix(".") }.sorted()
        for name in files where ["docx", "pptx", "txt", "md", "key", "doc"].contains((name as NSString).pathExtension.lowercased()) {
            let object: Object
            do {
                let r = try DocumentReader.read(folder.appendingPathComponent(name), language: .zh)
                object = ["kind": r.kind.rawValue, "pages": r.pages, "ocr": r.ocr]
            } catch let error as DocumentReader.DocumentError {
                object = ["error": error.code]
            } catch {
                object = ["error": "\(error)"]
            }
            w.json("documents/read/\(name).json", object)
        }
    }

    // MARK: 心智圖（design §42.5）：每場有紀錄的會議和 mindMapCases，段落名稱用會議語言（同匯出）

    private static func mindMaps(_ f: Fixtures, _ w: inout Writer) {
        var cases: [(key: String, notes: MeetingNotes, title: String, language: MeetingLanguage)] = []
        for fx in f.meetings { if let notes = fx.notes { cases.append((fx.key, notes, fx.meeting.displayTitle, fx.language)) } }
        for o in f["mindMapCases"] as? [Object] ?? [] {
            guard let notes = o["notes"].flatMap(decodeNotes) else { continue }
            cases.append((o["key"] as? String ?? "", notes, o["title"] as? String ?? "",
                          MeetingLanguage(rawValue: o["language"] as? String ?? "zh") ?? .zh))
        }
        func half(_ x: Double) -> Double { Double(MindMap.number(x))! }
        func node(_ n: MindMap.Node) -> Object { ["text": n.text, "time": n.time, "children": n.children.map(node)] }
        for c in cases {
            let tree = MindMap.tree(notes: c.notes, title: c.title, labels: .init(c.language))
            let layout = MindMap.layout(tree)
            let boxes: [Object] = layout.boxes.map { b in
                ["id": b.id, "level": b.level, "branch": b.branch, "side": b.side, "x": half(b.x), "y": half(b.y), "w": half(b.w),
                 "h": half(b.h), "lines": b.lines, "time": b.time, "timeWidth": half(b.timeWidth)]
            }
            let edges: [Object] = layout.edges.map { e in
                ["from": e.from, "to": e.to, "branch": e.branch, "x0": half(e.x0), "y0": half(e.y0), "x1": half(e.x1), "y1": half(e.y1)]
            }
            w.json("mindmap/\(c.key).json", ["tree": node(tree), "width": half(layout.width), "height": half(layout.height),
                                              "boxes": boxes, "edges": edges] as Object)
            w.text("mindmap/\(c.key).svg", MindMap.svg(layout, language: c.language))
        }
        // 議題時間軸（design §43.3）：有紀錄的會議用會議長度，mindMapCases 用 3600 秒，topicRangeCases 帶自己的長度
        var rangeCases: [(key: String, notes: MeetingNotes, duration: Double, language: MeetingLanguage)] = []
        for fx in f.meetings { if let notes = fx.notes { rangeCases.append((fx.key, notes, Double(fx.meeting.durationSeconds ?? 0), fx.language)) } }
        for c in cases.dropFirst(rangeCases.count) { rangeCases.append((c.key, c.notes, 3600, c.language)) }
        for o in f["topicRangeCases"] as? [Object] ?? [] {
            guard let notes = o["notes"].flatMap(decodeNotes) else { continue }
            rangeCases.append((o["key"] as? String ?? "", notes, double(o["duration"]),
                               MeetingLanguage(rawValue: o["language"] as? String ?? "zh") ?? .zh))
        }
        w.json("util/topic-ranges.json", rangeCases.map { c -> Object in
            let ranges = MindMap.topicRanges(notes: c.notes, duration: c.duration, untitled: MindMap.topicLabel(c.language))
            return ["key": c.key, "duration": c.duration,
                    "ranges": ranges.map { ["branch": $0.branch, "title": $0.title, "start": $0.start, "end": $0.end] as Object }]
        })
    }

    // MARK: 小工具

    private static func utilities(_ f: Fixtures, _ w: inout Writer) {
        // 編輯會議的片段（design §81.1）：時間對應、句子留不留、試聽的反查、分成兩場、我的筆記
        w.json("util/edit-plan.json", (f["editPlanCases"] as? [Object] ?? []).map { c -> Object in
            let plan = EditPlan(pieces: (c["pieces"] as? [[Any]] ?? []).map {
                EditPlan.Piece(meetingId: Int64(double($0[0])), start: double($0[1]), end: double($0[2]))
            })
            let points = (c["points"] as? [[Any]] ?? []).map { (Int64(double($0[0])), double($0[1])) }
            let sentences = (c["sentences"] as? [[Any]] ?? []).map { (Int64(double($0[0])), double($0[1]), double($0[2])) }
            let split = c["cut"].flatMap { plan.split(at: double($0)) }
            let pieces = { (p: EditPlan) in p.pieces.map { [$0.meetingId, $0.start, $0.end] as [Any] } }
            var out: Object = [
                "key": c["key"] as? String ?? "", "duration": plan.duration,
                "map": points.map { plan.map($0.0, $0.1).map { $0 as Any } ?? NSNull() },
                "snap": points.map { plan.snap($0.0, $0.1) },
                "sentences": sentences.map { s -> Any in plan.mapSentence(s.0, start: s.1, end: s.2).map { [$0.start, $0.end] } ?? NSNull() },
                "sources": (c["sources"] as? [Any] ?? []).map { t -> Any in plan.source(at: double(t)).map { [$0.meetingId, $0.time] as [Any] } ?? NSNull() },
                "split": split.map { ["head": pieces($0.head), "tail": pieces($0.tail)] as Object } ?? NSNull(),
            ]
            if let notes = c["userNotes"] as? Object {
                out["userNotes"] = plan.remapUserNotes(notes["text"] as? String ?? "", meetingId: Int64(double(notes["meetingId"])))
            }
            if let deleted = c["keeping"] as? Object {
                let kept = EditPlan.keeping(Int64(double(deleted["meetingId"])), start: double(deleted["start"]), end: double(deleted["end"]),
                                            deleted: (deleted["deleted"] as? [[Any]] ?? []).map { double($0[0])...double($0[1]) })
                out["keeping"] = kept.map { [$0.meetingId, $0.start, $0.end] as [Any] }
            }
            return out
        })
        // 語言檔推出來的東西（design §41.8）：每種語言的名稱、預設說話者、轉錄的參數、給人看的字、提示詞的字
        let glossarySample = ["Lumio", "Redis", "Kubernetes"]
        w.json("util/languages.json", MeetingLanguage.allCases.map { l -> Object in
            let p = l.profile
            return ["code": l.rawValue, "name": l.name, "uiName": [p.uiName.zh, p.uiName.en], "tier": p.tier.rawValue, "base": l.base.rawValue,
                    "speaker": [l.defaultSpeaker(1), l.defaultSpeaker(12)],
                    "isDefault": [AppDatabase.isDefaultSpeakerName(l.defaultSpeaker(3)), AppDatabase.isDefaultSpeakerName(l.defaultSpeaker(3) + "x")],
                    "whisper": l.whisperCode, "qwen": QwenEngine.languageName(l), "detect": p.detect ?? NSNull(), "family": p.family,
                    "usesTurbo": l.usesTurbo, "whisperPrompt": WhisperEngine.prompt(glossary: glossarySample, language: l),
                    "qwenContext": QwenEngine.context(glossary: glossarySample, language: l),
                    "duration": [TimeFormat.duration(65, language: l), TimeFormat.duration(3600, language: l), TimeFormat.duration(3900, language: l)],
                    "weekday": DateText.weekday("2026-11-04", language: l),
                    "text": [l.text(zh: "摘要", en: "Summary", ja: "要約"), l.text(zh: "沒有的字", en: "Not in table", ja: "ない")],
                    "prompt": [l.prompt(zh: "摘要", en: "Summary", ja: "要約")],
                    "format": [l.format(zh: "「%@」是%@嗎？", en: "Is “%@” %@?", ja: "「%@」は%@ですか？", "A", "B")],
                    "yesNo": [YesNoAnswer(isYes: true).text(l), YesNoAnswer(isYes: false, correction: "C").text(l)],
                    "sections": TemplateDefinition.builtinSectionIDs.map { TemplateDefinition.sectionLabel($0, language: l) },
                    "promptSections": TemplateDefinition.builtinSectionIDs.map { TemplateDefinition.sectionLabel($0, language: l, prompt: true) },
                    "script": p.fixScript(ChineseScript.toTaiwan("我系陈家豪，唔系好稳定，系统同关系都冇问题，唔该晒，联系我，晒太阳")),  // l10n-skip
                    "ocr": p.ocr.mac, "fonts": [p.fonts.typesetting, p.fonts.lang, p.fonts.titleMac]]
        })
        // 會議紀錄的寬鬆解碼、JSON 字串、純文字、改名
        var decode: [Object] = []
        for input in f["notesDecode"] as? [String] ?? [] {
            let notes = try? JSONDecoder().decode(MeetingNotes.self, from: Data(input.utf8))
            decode.append(["input": input, "jsonString": notes?.jsonString() ?? NSNull(), "plainText": notes?.plainText ?? NSNull(),
                           "isEmpty": notes?.isEmpty ?? NSNull()])
        }
        for fx in f.meetings {
            if let notes = fx.notes {
                decode.append(["input": fx.key, "jsonString": notes.jsonString(), "plainText": notes.plainText, "isEmpty": notes.isEmpty])
            }
        }
        w.json("util/notes-decode.json", decode)
        var renames: [Object] = []
        for item in f["speakerRenames"] as? [Object] ?? [] {
            let old = item["old"] as? String ?? "", new = item["new"] as? String ?? ""
            guard let notes = f.meeting(item["notesKey"] as? String ?? "zh").notes else { continue }
            renames.append(["old": old, "new": new,
                            "speakerName": notes.replacingSpeakerName(old, with: new, isDefaultName: AppDatabase.isDefaultSpeakerName(old)).jsonString(),
                            "replacing": notes.replacing(old, with: new).jsonString()])
        }
        w.json("util/renames.json", renames)

        w.json("util/time-string.json", (f["timeStrings"] as? [Any] ?? []).map { ["seconds": $0, "text": TimeFormat.string(double($0))] })
        w.json("util/time-parse.json", (f["timeParse"] as? [String] ?? []).map {
            ["text": $0, "clean": TimeFormat.clean($0), "seconds": TimeFormat.seconds($0) ?? NSNull()] as Object
        })
        w.json("util/durations.json", (f["durations"] as? [Any] ?? []).map { value -> Object in
            let seconds = value as? Int
            return ["seconds": value, "zh": TimeFormat.duration(seconds, language: .zh), "en": TimeFormat.duration(seconds, language: .en),
                    "ja": TimeFormat.duration(seconds, language: .ja)]
        })
        w.json("util/subtitle.json", (f["subtitleTimes"] as? [Any] ?? []).map {
            ["seconds": $0, "srt": TimeFormat.subtitle(double($0), separator: ","), "vtt": TimeFormat.subtitle(double($0), separator: ".")]
        })
        w.json("util/weekday.json", (f["weekdayDates"] as? [String] ?? []).map { date -> Object in
            ["date": date, "zh": DateText.weekday(date, language: .zh), "en": DateText.weekday(date, language: .en),
             "ja": DateText.weekday(date, language: .ja),
             "dateLine": MeetingLanguage.allCases.map { ExportText($0).dateLine(date) }]
        })
        let today = DateText.date(f["today"] as? String ?? "2026-10-20") ?? Date()
        w.json("util/infer-date.json", (f["inferDates"] as? [Object] ?? []).map { item -> Object in
            let modified = (item["modified"] as? String).flatMap(DateText.date)
            return ["filename": item["filename"] ?? "", "modified": item["modified"] ?? NSNull(),
                    "date": Importer.inferDate(filename: item["filename"] as? String ?? "", modified: modified, today: today)]
        })
        w.json("util/safe-extension.json", (f["safeExtensions"] as? [String] ?? []).map {
            ["name": $0, "ext": Importer.safeExtension(URL(fileURLWithPath: "/tmp/" + $0))]
        })
        w.json("util/display-title.json", (f["displayTitles"] as? [[String]] ?? []).map { pair -> Object in
            let m = Meeting(title: pair[0], meetingDate: "2026-10-20", sourceFilename: pair[1])
            return ["title": pair[0], "sourceFilename": pair[1], "displayTitle": m.displayTitle]
        })
        w.json("util/participants.json", (f["participants"] as? [String] ?? []).map {
            ["text": $0, "list": Meeting(meetingDate: "", participants: $0, sourceFilename: "").participantList] as Object
        })
        w.json("util/default-speaker-names.json", (f["defaultSpeakerNames"] as? [String] ?? []).map {
            ["name": $0, "isDefault": AppDatabase.isDefaultSpeakerName($0)] as Object
        })
        // 頭像的字和釉色（design §58）：人物照名字算的顏色、說話者照編號的顏色，寫淺色、深色的 sRGB
        w.json("util/avatars.json", [
            "people": (f["avatarNames"] as? [String] ?? []).map {
                ["name": $0, "initials": PersonAvatar.initials($0), "color": hexes(Color.person($0))] as Object
            },
            "speakers": (f["avatarSpeakers"] as? [Int] ?? []).map { ["idx": $0, "color": hexes(Color.speaker($0))] as Object },
        ] as Object)
        w.json("util/transcript-import.json", (f["transcriptImports"] as? [Object] ?? []).map { item -> Object in
            let parsed = TranscriptImporter.parse(item["text"] as? String ?? "", ext: item["ext"] as? String ?? "")
            return ["ext": item["ext"] ?? "", "segments": parsed.segments.map { ["start": $0.start, "end": $0.end, "text": $0.text] }]
        })
        w.json("util/openai-url.json", (f["openaiURLs"] as? [String] ?? []).map { text -> Object in
            let url = OpenAICompatibleAPI.normalized(text)
            return ["text": text, "normalized": url?.absoluteString ?? NSNull(), "isLocal": url.map(OpenAICompatibleAPI.isLocal) ?? NSNull()]
        })
        w.json("util/extract-json.json", (f["extractJSON"] as? [String] ?? []).map { ["text": $0, "json": OpenAICompatibleAPI.extractJSON($0)] })
        let vectors: [([Float], [Float])] = [([1, 0], [1, 0]), ([1, 0], [0, 1]), ([1, 2, 3], [3, 2, 1]), ([0, 0], [1, 1]), ([1], [1, 2]), ([], [])]
        w.json("util/similarity.json", vectors.map { ["a": $0.0, "b": $0.1, "similarity": Voiceprint.similarity($0.0, $0.1)] as Object })
        w.json("util/voiceprint-data.json", [["vector": [0.5, -1.25, 3.0], "base64": Voiceprint.data([0.5, -1.25, 3.0]).base64EncodedString()]])

        // 回傳結果的檢查
        // 提問的回答解析（design §21.8）：缺欄位用預設值，只有沒有 answer 才失敗（null）
        if let cases = f["answerDecodeCases"] as? [Any] {
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
            w.json("util/answer-decode.json", cases.map { item -> Any in
                guard let data = try? JSONSerialization.data(withJSONObject: item),
                      let answer = try? JSONDecoder().decode(AskPrompt.Answer.self, from: data),
                      let encoded = try? encoder.encode(answer) else { return NSNull() }
                return String(decoding: encoded, as: UTF8.self)
            })
        }
        // 錄音中提問的即時逐字稿（design §129.2）：[時間] 內容，前後空白去掉、空的句子不送
        if let lines = f["liveAskLines"] as? [Object] {
            w.json("util/live-ask-lines.json", AskPrompt.liveLines(lines.map { (double($0["start"]), $0["text"] as? String ?? "") }))
        }
        if let item = f["validateAnswers"] as? Object, let answer = item["answer"],
           let data = try? JSONSerialization.data(withJSONObject: answer),
           let decoded = try? JSONDecoder().decode(AskPrompt.Answer.self, from: data) {
            let ids = Set((item["meetingIds"] as? [Int] ?? []).map(Int64.init))
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
            w.json("util/validate-answer.json", [
                "single": String(decoding: (try? encoder.encode(AskPrompt.validate(decoded, meetingIds: nil))) ?? Data(), as: UTF8.self),
                "all": String(decoding: (try? encoder.encode(AskPrompt.validate(decoded, meetingIds: ids))) ?? Data(), as: UTF8.self),
            ])
        }
        let zh = f.meeting("zh")
        let names = zh.speakerTable
        let unnamed = names.keys.sorted().filter { AppDatabase.isDefaultSpeakerName(names[$0]!) }
        let naming = SpeakerNaming.Context(language: .zh, meetingDate: "", title: "", participants: [], knownPeople: [], glossary: [],
                                           unnamed: unnamed, speakerName: { names[$0] ?? "" }, segments: [])
        let suggestions = (f["validateNames"] as? [Object] ?? []).map {
            SpeakerNaming.Suggestion(speaker: $0["speaker"] as? Int ?? 0, name: $0["name"] as? String ?? "",
                                     reason: $0["reason"] as? String ?? "", time: $0["time"] as? String ?? "")
        }
        w.json("util/validate-names.json", SpeakerNaming.validate(suggestions, context: naming).map {
            ["speaker": $0.speaker, "name": $0.name, "reason": $0.reason, "time": $0.time] as Object
        })
        let correctionContext = TranscriptCorrection.Context(language: .zh, title: "", participants: [], speakerNames: [], glossary: [],
                                                             segments: zh.segments.map { ($0.text, nil) })
        let raw = (f["validateCorrections"] as? [Object] ?? []).map {
            CorrectionSuggestion(segment: $0["segment"] as? Int ?? 0, original: $0["original"] as? String ?? "",
                                 suggestion: $0["suggestion"] as? String ?? "", reason: $0["reason"] as? String ?? "")
        }
        // 精簡逐字稿的驗證（R96）：編號不在這一批、重複、跟原文一樣、比原文長太多的丟掉；空字串留著（整句都是贅字）
        let cleanContext = TranscriptCleanup.Context(language: .zh, segments: zh.segments.map(\.text))
        let cleanRaw = [TranscriptCleanup.Line(segment: 0, text: "  " + String(zh.segments[0].text.dropLast()) + " "),
                        TranscriptCleanup.Line(segment: 0, text: "重複的第二個"), TranscriptCleanup.Line(segment: 1, text: zh.segments[1].text),  // l10n-skip
                        TranscriptCleanup.Line(segment: 2, text: ""), TranscriptCleanup.Line(segment: 3, text: zh.segments[3].text + String(repeating: "補", count: 40)),  // l10n-skip
                        TranscriptCleanup.Line(segment: 9, text: "範圍外")]  // l10n-skip
        w.json("util/validate-clean.json", TranscriptCleanup.validate(cleanRaw, context: cleanContext, range: 0..<4).map {
            ["segment": $0.segment, "text": $0.text] as Object
        })
        // 精簡只能刪字、補標點（GitHub #42）：照抄的行首編號拿掉（拿掉後跟原文一樣的照樣丟）；加了原文沒有的字就丟
        // （說話者的名字、只換一個字的都算）
        let shorter = { (i: Int) in String(zh.segments[i].text.dropLast()) }
        let addedRaw = [TranscriptCleanup.Line(segment: 0, text: "[0] " + shorter(0)), TranscriptCleanup.Line(segment: 1, text: "[1]\u{3000}" + zh.segments[1].text),
                        TranscriptCleanup.Line(segment: 2, text: "王小明：" + shorter(2)),  // l10n-skip
                        TranscriptCleanup.Line(segment: 3, text: shorter(3).replacingOccurrences(of: "沒變", with: "不變"))]  // l10n-skip
        w.json("util/validate-clean-added.json", TranscriptCleanup.validate(addedRaw, context: cleanContext, range: 0..<4).map {
            ["segment": $0.segment, "text": $0.text] as Object
        })
        // 「加了幾個字」的算法：標點、空白、符號不算，英文不分大小寫，照順序對
        let addedPairs: [(String, String)] = [
            ("那個我們下週三上線", "嗯，那個，我們就是下週三，下週三上線。"), ("我們下週三上線。", "我們下週三上線"), ("", "嗯。"), ("好", ""),  // l10n-skip
            ("王小明：我們下週三上線", "我們下週三上線"), ("我們下周三上線", "我們下週三上線"), ("預算是 100 萬", "預算是一百萬"),  // l10n-skip
            ("We ship on Wednesday.", "um, we, we ship on wednesday"), ("We will ship on Wednesday", "we ship on wednesday"),
            ("Kubernetes の デプロイ は 来週 です", "えーと、kubernetesのデプロイは、来週です"), ("来週リリースします", "来週、リリースする予定です"),  // l10n-skip
            ("We launch next Wednesday.", "我們下週三上線"), ("café", "cafe\u{301}"), ("ＡＢＣ", "abc"),  // l10n-skip
        ]
        w.json("util/clean-added.json", addedPairs.map { ["cleaned": $0.0, "original": $0.1, "added": TranscriptCleanup.addedCount($0.0, original: $0.1)] as Object })
        let valid = TranscriptCorrection.validate(raw, context: correctionContext, range: 0..<4)
        w.json("util/validate-corrections.json", valid.map { s -> Object in
            let text = zh.segments[s.segment].text
            let applied = TranscriptCorrection.apply(s, to: text)
            return ["segment": s.segment, "original": s.original, "suggestion": s.suggestion, "reason": s.reason,
                    "applied": applied ?? NSNull(), "reverted": applied.flatMap { TranscriptCorrection.revert(s, in: $0) } ?? NSNull()]
        })
    }

    // MARK: 分類（design §72）：輸入和結果寫在同一個檔案，Windows 讀輸入算一次比對結果

    private static func organize(_ w: inout Writer) {
        let titleSets: [[String]] = [["產品週會 10/19", "產品週會 10/26"], ["11月3日 設計討論", "11月10日 設計討論"], ["Q3 Sync 1", "Q3 Sync 2"],  // l10n-skip
                                     ["A", "B"], ["週會", "週會"], ["Weekly Sync", "Sync with Bob", "Bob 1:1"], ["ab 1", "ab 2"],  // l10n-skip
                                     ["Remote Control Project Kickoff Meeting", "Remote Control Design: Recap", "Conceptual Design Meeting: Recap"],
                                     ["Sprint Review 3", "Sprint Review 4", "Sprint review"], ["產品週會A", "產品週會B"]]  // l10n-skip
        w.json("util/common-word.json", titleSets.map { ["titles": $0, "word": MeetingSimilarity.commonWord($0) ?? NSNull()] as Object })
        // 資料夾的條件、建議
        let rule = FolderRule(folderId: 1, keywords: ["週會", "sync"], people: [1, 2], templateId: "one-on-one")  // l10n-skip
        let ruleCases: [(String, [Int64], String)] = [
            ("產品週會", [], "general"), ("Weekly SYNC", [], "general"), ("x", [1], "general"), ("x", [1, 2, 5], "general"),  // l10n-skip
            ("x", [], "one-on-one"), ("x", [], "general")]
        w.json("util/folder-rule-match.json", ruleCases.map { title, people, template -> Object in
            ["title": title, "attended": people, "templateId": template,
             "matches": rule.matches(title: title, attended: Set(people), templateId: template)] as Object
        })
        // 資料夾的 id：客戶 1、設計 2、單場 3（R118）
        let suggestIds: [String: Int64] = ["客戶": 1, "設計": 2, "單場": 3]  // l10n-skip
        func folderInput(_ id: Int64, _ folder: String, _ title: String, _ people: [Int64]) -> FolderSuggester.Input {
            FolderSuggester.Input(id: id, folderId: suggestIds[folder], folder: folder, title: title, people: Set(people))
        }
        let others = [folderInput(1, "客戶", "客戶 A 需求訪談", [2, 3]), folderInput(2, "客戶", "客戶 A 追蹤", [1, 2, 3]),  // l10n-skip
                      folderInput(3, "設計", "設計評審 10/1", [4]), folderInput(4, "設計", "設計評審 10/8", [5]), folderInput(5, "設計", "Kickoff", [4]),  // l10n-skip
                      folderInput(6, "單場", "單場會議", [2, 3])]  // l10n-skip
        let suggestCases = [folderInput(10, "", "需求確認", [2, 3]), folderInput(11, "", "設計評審 11/5", [1]),  // l10n-skip
                            folderInput(12, "", "會議 11/5", [9]), folderInput(13, "", "客戶 A 結案", [2, 3])]  // l10n-skip
        w.json("util/folder-suggest.json", [
            "others": others.map { ["id": $0.id, "folderId": $0.folderId ?? NSNull(), "folder": $0.folder, "title": $0.title, "people": $0.people.sorted()] as Object },
            "cases": suggestCases.map { c -> Object in
                let s = FolderSuggester.best(for: c, among: others)
                var reason: Object = [:]
                switch s?.reason {
                case .people(let ids)?: reason = ["people": ids]
                case .title(let word)?: reason = ["title": word]
                case nil: break
                }
                return ["id": c.id, "title": c.title, "people": c.people.sorted(), "folder": s?.folder ?? NSNull(), "folderId": s?.folderId ?? NSNull(),
                        "count": s?.count ?? 0, "reason": reason]
            }] as Object)

    }

    // MARK: 轉錄流程的規則

    /// 跟 Windows 一樣的亂數：線性同餘，取高 16 位當 Int16
    /// 回音的合成訊號（Windows 的 PipelineTests 用同一個算法）：電腦聲音每 5 秒響 3 秒（1 秒以後）、本地的人每 7 秒的第 4～6 秒說話，
    /// 都是 LCG 的白噪音；回音是電腦聲音照 taps（[延遲, 大小]）疊起來乘 gain，晚 delay 個取樣點，jumpAt 秒以後再晚 jump 個
    static func echoSignal(_ c: [String: Any]) -> (mic: [Float], ref: [Float]) {
        let rate = EchoCanceller.rate
        let count = (c["seconds"] as? Int ?? 0) * rate
        var lcgRef = LCG(state: UInt32(c["seed"] as? Int ?? 1)), lcgNear = LCG(state: UInt32(c["seed"] as? Int ?? 1) &+ 1)
        let delay = c["delay"] as? Int ?? 0, jump = c["jump"] as? Int ?? 0
        let jumpAt = (c["jumpAt"] as? Int ?? 0) * rate
        let gain = Float(double(c["gain"]))
        let taps = (c["taps"] as? [[Any]] ?? []).map { (Int(double($0[0])), Float(double($0[1]))) }
        var ref = [Float](repeating: 0, count: count), mic = ref
        for i in 0..<count {
            let second = i / rate
            let a = lcgRef.next(), b = lcgNear.next()
            ref[i] = second >= 1 && second % 5 < 3 ? a * 0.3 : 0
            mic[i] = second % 7 >= 4 && second % 7 < 6 ? b * 0.15 : 0
        }
        for i in 0..<count {
            let shift = delay + (jumpAt > 0 && i >= jumpAt ? jump : 0)
            var echo: Float = 0
            for (lag, size) in taps where i - shift - lag >= 0 { echo += size * ref[i - shift - lag] }
            mic[i] += gain * echo
        }
        return (mic, ref)
    }

    private struct LCG {
        var state: UInt32
        mutating func next() -> Float {
            state = state &* 1_664_525 &+ 1_013_904_223
            return Float(Int16(truncatingIfNeeded: state >> 16)) / 32768
        }
    }

    /// 企業伺服器（design §36.7、E1）：建工作送的 settings、伺服器的結果換成段落（說話者 Mac 在本機辨識，Windows 另外比）
    private static func server(_ f: Fixtures, _ w: inout Writer) {
        w.json("server/settings.json", (f["serverSettings"] as? [Object] ?? []).map { item -> Object in
            let language = MeetingLanguage(rawValue: item["language"] as? String ?? "zh") ?? .zh
            return ["input": item, "settings": ServerTranscriber.settings(language: language, glossary: item["glossary"] as? [String] ?? [],
                                                                          audioSource: item["audioSource"] as? String ?? "mix",
                                                                          minSpeakers: item["minSpeakers"] as? Int, engine: item["engine"] as? String)]
        })
        w.json("server/result.json", (f["serverResults"] as? [Object] ?? []).map { item -> Object in
            do {
                let remote = try ServerTranscriber.parse(item)
                return ["segments": remote.segments.map { ["start": $0.start, "end": $0.end, "text": $0.text, "lowConfidence": $0.lowConfidence] as Object },
                        "seams": remote.seams, "engine": remote.engine]
            } catch {
                return ["error": error is WhisperError ? "empty" : "\(error)"]
            }
        })
        // 這一場走不走伺服器、是不是只去拿（R50.1、R50.5、R50.9）：每一種組合的答案，Windows 的 JobRunner.ServerDecision 照這份對（design §119.1）。
        // 伺服器有提供轉錄一定有帳號，沒有帳號又有提供的組合不列
        var decisions: [Object] = []
        for settingIsServer in [false, true] { for hasAccount in [false, true] { for transcribes in [false, true] where hasAccount || !transcribes {
            for local in [false, true] { for uploaded in [false, true] {
                let choice = TranscriptionOptions.resolve(.init(
                    setting: settingIsServer ? "server" : "breeze", wanted: .breeze, engineSetting: true, wantedDownloaded: true, breezeDownloaded: true,
                    hasAccount: hasAccount, serverTranscribes: transcribes, local: local, uploaded: uploaded))
                decisions.append(["input": ["settingIsServer": settingIsServer, "hasAccount": hasAccount, "serverTranscribes": transcribes,
                                            "local": local, "uploaded": uploaded] as Object,
                                  "server": choice.engine == .server, "collectOnly": choice.collectOnly])
            } }
        } } }
        w.json("server/decisions.json", decisions)
    }

    /// 分享會議（design §99.6）：建分享送的本體、伺服器回應的檢查（不合理的數字、日期、名單超過 500 人）、shiyin://share 連結
    /// 拾音雲端（design §109.2）：account 的解析、quota_exceeded 的解析和組出來的字（沒有重算日的才組，日期依這台電腦的時區）、
    /// 錯誤會不會登出（D221）
    private static func cloud(_ f: Fixtures, _ w: inout Writer) {
        guard let c = f["cloud"] as? Object else { return }
        func optional(_ value: Any?) -> Any { value ?? NSNull() }
        func meter(_ m: CloudAccount.Meter?) -> Any { m.map { ["used": $0.used, "limit": optional($0.limit)] as Object } ?? NSNull() }
        w.json("server/cloud.json", [
            "account": (c["account"] as? [Any] ?? []).map { input -> Object in
                guard let a = CloudAccount.parse(input) else { return ["input": input, "account": NSNull()] }
                return ["input": input, "account": [
                    "email": a.email, "name": a.name, "workspace": optional(a.workspace), "planId": a.planId, "planName": a.planName,
                    "workspaces": a.workspaces.map { ["id": $0.id, "kind": $0.kind, "name": $0.name, "role": $0.role] as Object },
                    "resetsAt": optional(a.resetsAt), "transcribeMinutes": meter(a.transcribeMinutes), "summaries": meter(a.summaries),
                    "pricing": optional(a.pricingURL?.absoluteString), "accountPage": optional(a.accountURL?.absoluteString),
                    // 雲端紀錄的空間（位元組，R144.10）：上限 0 是方案沒有
                    "records": meter(a.records), "recordsExpiresAt": optional(a.recordsExpiresAt), "recordsPage": optional(a.recordsURL?.absoluteString),
                    "planHasNoRecords": a.planHasNoRecords,
                ] as Object]
            },
            "errors": (c["errors"] as? [Object] ?? []).map { input -> Object in
                let body = (try? JSONSerialization.data(withJSONObject: input["body"] ?? [:])) ?? Data()
                let response = HTTPURLResponse(url: URL(string: "https://shiyin.example.com")!, statusCode: input["status"] as? Int ?? 403, httpVersion: nil, headerFields: nil)!
                let failure = EnterpriseServer.failure(body, response)
                var out: Object = ["input": input, "expiresLogin": failure.expiresLogin]
                switch failure {
                case .quotaExceeded(let q):
                    out["kind"] = "quota_exceeded"
                    out["quota"] = ["limit": q.limit, "used": optional(q.used), "max": optional(q.max), "resetsAt": optional(q.resetsAt),
                                    "devicesPage": optional(q.devicesPage?.absoluteString)] as Object
                    if q.resetsAt == nil { out["text"] = q.text }
                case .forbidden: out["kind"] = "forbidden"
                case .loginExpired: out["kind"] = "login_expired"
                case .server(let kind, _): out["kind"] = kind
                default: out["kind"] = "other"
                }
                return out
            },
        ] as Object)
    }

    private static func shares(_ f: Fixtures, _ w: inout Writer) {
        guard let c = f["shares"] as? Object else { return }
        func optional(_ value: Any?) -> Any { value ?? NSNull() }
        func meeting(_ m: EnterpriseShares.MeetingInfo?) -> Any {
            guard let m else { return NSNull() }
            return ["title": m.title, "meetingDate": m.meetingDate, "durationSeconds": optional(m.durationSeconds), "language": m.language] as Object
        }
        func contents(_ c: EnterpriseShares.Contents) -> Object { ["audio": c.audio, "userNotes": c.userNotes, "documents": c.documents] }
        func person(_ p: EnterpriseShares.Person) -> Object { ["email": p.email, "name": optional(p.name), "display": p.display] }
        w.json("server/shares.json", [
            "create": (c["create"] as? [Object] ?? []).map { item -> Object in
                let m = item["meeting"] as? Object ?? [:], k = item["contents"] as? [String: Bool] ?? [:]
                let info = EnterpriseShares.MeetingInfo(title: m["title"] as? String ?? "", meetingDate: m["meetingDate"] as? String ?? "",
                                                        durationSeconds: m["durationSeconds"] as? Int, language: m["language"] as? String ?? "zh")
                let body = EnterpriseShares.createBody(meeting: info, contents: .init(audio: k["audio"] ?? true, userNotes: k["userNotes"] ?? true, documents: k["documents"] ?? true),
                                                       bytes: Int64(item["bytes"] as? Int ?? 0), sha256: item["sha256"] as? String ?? "", expiresInDays: item["expiresInDays"] as? Int,
                                                       viewOnly: item["viewOnly"] as? Bool ?? false)
                return ["input": item, "body": body]
            },
            "sharing": (c["sharing"] as? [Any] ?? []).map { input -> Object in
                let s = EnterpriseShares.parseSharing(input)
                return ["input": input, "sharing": s.map { ["publicLinks": $0.publicLinks, "maxDays": optional($0.maxDays), "maxBytes": optional($0.maxBytes),
                                                            "linkAccess": $0.allowedAccess, "viewOnly": $0.supportsViewOnly] as Object } ?? NSNull()]
            },
            "detail": (c["detail"] as? [Any] ?? []).map { input -> Object in
                guard let d = EnterpriseShares.parseDetail(input) else { return ["input": input, "detail": NSNull()] }
                return ["input": input, "detail": [
                    "id": d.id, "status": d.status, "version": d.version, "expiresAt": optional(d.expiresAt), "meeting": meeting(d.meeting),
                    "contents": contents(d.contents), "bytes": d.bytes, "uploading": d.uploading,
                    "recipientCount": d.recipients.count,
                    "recipients": d.recipients.prefix(3).map { ["email": $0.email, "name": optional($0.name), "openedAt": optional($0.openedAt),
                                                                "importedAt": optional($0.importedAt), "importedVersion": optional($0.importedVersion)] as Object },
                    "link": d.link.map { ["url": $0.url, "access": $0.access] as Object } ?? NSNull(),
                    "viewOnly": d.viewOnly,
                ] as Object]
            },
            "sharedWithMe": (c["sharedWithMe"] as? [Any] ?? []).map { input -> Object in
                ["input": input, "items": EnterpriseShares.parseSharedWithMe(input).map { i -> Object in
                    ["id": i.id, "from": person(i.from), "meeting": meeting(i.meeting), "contents": contents(i.contents), "bytes": i.bytes,
                     "version": i.version, "updatedAt": i.updatedAt, "expiresAt": optional(i.expiresAt), "importedVersion": optional(i.importedVersion),
                     "isNew": i.isNew, "title": i.title, "viewOnly": i.viewOnly]
                }]
            },
            "summary": (c["summary"] as? [Any] ?? []).map { input -> Object in
                guard let s = EnterpriseShares.parseSummary(input) else { return ["input": input, "summary": NSNull()] }
                return ["input": input, "summary": ["from": person(s.from), "meeting": meeting(s.meeting), "contents": contents(s.contents),
                                                    "bytes": s.bytes, "version": s.version, "expiresAt": optional(s.expiresAt), "viewOnly": s.viewOnly] as Object]
            },
            "links": (c["links"] as? [String] ?? []).map { input -> Object in
                let link = URL(string: input).flatMap(EnterpriseShares.parseShareLink)
                return ["input": input, "link": link.map { ["server": $0.server.absoluteString, "id": $0.id, "token": optional($0.token)] as Object } ?? NSNull()]
            },
            // 貼上的網址（R135）：認得的種類、伺服器、id、代碼
            "pastedLinks": (c["pastedLinks"] as? [String] ?? []).map { input -> Object in
                let link: Any = switch EnterpriseShares.parsePastedLink(input) {
                case .share(let l): ["kind": "share", "server": l.server.absoluteString, "id": l.id, "token": optional(l.token)] as Object
                case .code(let server, let token): ["kind": "code", "server": server.absoluteString, "id": NSNull(), "token": token] as Object
                case nil: NSNull()
                }
                return ["input": input, "link": link]
            },
        ] as Object)
    }

    private static func pipeline(_ f: Fixtures, _ w: inout Writer) {
        // 長錄音分段（design §21.16）
        if let c = f["chunkSignal"] as? Object {
            let rate = Int(AudioDecoder.sampleRate)
            var lcg = LCG(state: UInt32(c["seed"] as? Int ?? 1))
            let quietAt = (c["quietAt"] as? [Any] ?? []).map(double)
            let loud = Float(double(c["loud"])), quiet = Float(double(c["quiet"]))
            let count = (c["seconds"] as? Int ?? 0) * rate
            var samples = [Float](repeating: 0, count: count)
            for i in 0..<count {
                let t = Double(i) / Double(rate)
                let amplitude = quietAt.contains { abs(t - $0) < 0.4 } ? quiet : loud
                samples[i] = lcg.next() * amplitude
            }
            let chunks = WhisperEngine.chunks(samples, seconds: double(c["chunkSeconds"]))
            let none = WhisperEngine.chunks(samples, seconds: 0)
            let pairs: [[Int]] = chunks.map { [$0.lowerBound, $0.upperBound] }
            let nonePairs: [[Int]] = none.map { [$0.lowerBound, $0.upperBound] }
            let first: [Double] = samples.prefix(8).map { Double($0) }
            w.json("pipeline/chunks.json", ["chunks": pairs, "noChunks": nonePairs, "first": first] as Object)
        }
        // 喇叭的回音（design §97）：合成的雙聲道（電腦聲音、本地的人各自隨機開關，回音延遲、中途跳一次）
        var echoCases: [Object] = []
        for c in f["echoCancelSignal"] as? [Object] ?? [] {
            let (mic, ref) = echoSignal(c)
            do {
                let (report, cleaned) = try EchoCanceller.process(mic: mic, ref: ref)
                func level(_ x: ArraySlice<Float>) -> Double {
                    let power = x.reduce(0.0) { $0 + Double($1) * Double($1) } / Double(max(1, x.count))
                    return (10 * log10(power + 1e-12) * 10).rounded() / 10
                }
                let rate = EchoCanceller.rate
                let seconds = mic.count / rate
                var item: Object = [
                    "name": c["name"] as? String ?? "", "echoFound": report.echoFound, "windows": report.windows, "confident": report.confident,
                    "segments": report.segments.map { ["start": $0.start, "end": $0.end, "slopePpm": ($0.slope * 1e9).rounded() / 1000,
                                                       "intercept": ($0.intercept * 100).rounded() / 100] as Object },
                    "zones": report.zones,
                    "micLevels": (0..<seconds).map { level(mic[($0 * rate)..<(($0 + 1) * rate)]) },
                ]
                if let cleaned { item["cleanedLevels"] = (0..<seconds).map { level(cleaned[($0 * rate)..<(($0 + 1) * rate)]) } }
                echoCases.append(item)
            } catch {
                echoCases.append(["name": c["name"] as? String ?? "", "error": "\(error)"])
            }
        }
        w.json("pipeline/echo-cancel.json", echoCases)
        // 語言偵測收集有聲音的片段（design §18.8）
        var collectors: [Object] = []
        for c in f["collectorSeeds"] as? [Object] ?? [] {
            let rate = Int(CaptureFormat.sampleRate)
            var lcg = LCG(state: UInt32(c["seed"] as? Int ?? 1))
            let from = double(c["voicedFrom"]), to = double(c["voicedTo"])
            let loud = Float(double(c["loud"])), quiet = Float(double(c["quiet"]))
            let count = (c["seconds"] as? Int ?? 0) * rate
            var samples = [Float](repeating: 0, count: count)
            for i in 0..<count {
                let t = Double(i) / Double(rate)
                samples[i] = lcg.next() * ((t >= from && t < to) ? loud : quiet)
            }
            final class Box: @unchecked Sendable { var value: [Float]? }
            let box = Box()
            var fed = 0
            let collector = LanguageDetector.Collector { box.value = $0 }
            var position = 0
            while position < samples.count && box.value == nil {
                let end = min(samples.count, position + 1234)
                collector.feed(Array(samples[position..<end]))
                fed = end
                position = end
            }
            let ready = box.value
            var sum = 0.0
            for s in ready ?? [] { sum += Double(s) }
            collectors.append(["seed": c["seed"] ?? 0, "ready": ready != nil, "count": ready?.count ?? 0, "fed": fed, "sum": sum])
        }
        w.json("pipeline/collector.json", collectors)

        // 簡體轉台灣繁體（design §32.5）：Windows 讀同一份字表、同一套最長匹配，要逐字相同
        w.json("util/s2tw.json", (f["s2twCases"] as? [String] ?? []).map { ["in": $0, "out": ChineseScript.toTaiwan($0)] as Object })
        // 繁轉簡（design §47.1）
        w.json("util/tw2s.json", (f["tw2sCases"] as? [String] ?? []).map { ["in": $0, "out": ChineseScript.toSimplified($0)] as Object })
        // 簡體介面的用語（design §48.1）：l10n.py 也拿這份核對
        w.json("util/ui-hans.json", (f["uiHansCases"] as? [String] ?? []).map { ["in": $0, "out": ChineseScript.toSimplifiedUI($0)] as Object })

        // 更新說明的摘要（R10.6、design §12）：詢問更新的視窗只列前幾項，取段落、取條目的規則兩邊相同
        w.json("util/release-notes.json", (f["releaseNotesCases"] as? [Object] ?? []).map { c -> Object in
            let r = ReleaseNotes.brief(c["notes"] as? String ?? "", english: c["english"] as? Bool ?? false)
            return ["notes": c["notes"] as? String ?? "", "english": c["english"] as? Bool ?? false, "items": r.items, "more": r.more] as Object
        })

        w.json("pipeline/similar.json", (f["similarPairs"] as? [[String]] ?? []).map {
            ["a": $0[0], "b": $0[1], "similar": TranscriptionPipeline.similar($0[0], $0[1])] as Object
        })
        func segment(_ o: Object) -> TranscribedSegment {
            TranscribedSegment(start: double(o["start"]), end: double(o["end"]), text: o["text"] as? String ?? "", lowConfidence: false)
        }
        w.json("pipeline/echo.json", (f["echoCases"] as? [Object] ?? []).map { c -> Object in
            let s = segment(c["segment"] as? Object ?? [:])
            return ["isEcho": TranscriptionPipeline.isEcho(s, of: (c["system"] as? [Object] ?? []).map(segment))]
        })
        w.json("pipeline/assign.json", (f["assignCases"] as? [Object] ?? []).map { c -> Object in
            let turns = (c["turns"] as? [Object] ?? []).map {
                Diarizer.Turn(speaker: $0["speaker"] as? Int ?? 0, start: double($0["start"]), end: double($0["end"]))
            }
            let segments = (c["segments"] as? [Object] ?? []).map(segment)
            let (speakers, numbering) = Diarizer.assignNumbering(turns, to: segments)
            let speakerList: [Any] = speakers.map { (s: Int?) -> Any in s ?? NSNull() }
            return ["speakers": speakerList,
                    "numbering": Dictionary(uniqueKeysWithValues: numbering.map { (String($0.key), $0.value) })]
        })
        w.json("pipeline/quality.json", (f["qualityCases"] as? [Object] ?? []).map { c -> Object in
            let chunks = (c["chunks"] as? [Object] ?? []).map {
                ChunkEmbedding(speakerId: $0["speakerId"] as? String ?? "", chunkIndex: $0["chunkIndex"] as? Int ?? 0,
                               speakerIndex: $0["speakerIndex"] as? Int ?? 0, startTimeSeconds: 0, endTimeSeconds: 0,
                               embedding256: ($0["embedding"] as? [Any] ?? []).map { Float(double($0)) })
            }
            let q = Diarizer.quality(chunks)
            return ["collisionRate": q.collisionRate, "multiSpeakerChunks": q.multiSpeakerChunks, "cohesion": q.cohesion,
                    "clusters": q.clusters, "chunks": q.chunks, "mergeRisk": q.mergeRisk]
        })
        let risks: [Diarizer.Quality] = [
            .init(collisionRate: 0.6, multiSpeakerChunks: 12, cohesion: 0.9, clusters: 1, chunks: 40),
            .init(collisionRate: 0, multiSpeakerChunks: 0, cohesion: 0.48, clusters: 2, chunks: 40),
            .init(collisionRate: 0, multiSpeakerChunks: 0, cohesion: 0.48, clusters: 2, chunks: 29),
            .init(collisionRate: 0, multiSpeakerChunks: 0, cohesion: 1.2, clusters: 3, chunks: 100),
        ]
        w.json("pipeline/merge-risk.json", risks.map { ["mergeRisk": $0.mergeRisk, "hint": $0.mergeRisk >= Diarizer.Quality.hintThreshold] as Object })
        // 點一個字從那裡播（R183、design §152）：這一句開始之後幾毫秒
        w.json("pipeline/word-times.json", (f["wordTimeCases"] as? [Object] ?? []).map { c -> Object in
            let text = c["text"] as? String ?? "", duration = double(c["duration"])
            let levels = (c["levels"] as? [[Any]] ?? []).flatMap { Array(repeating: Float(double($0[1])), count: Int(double($0[0]))) }
            return ["text": text, "starts": (c["at"] as? [Int] ?? []).map { at in
                ["at": at, "ms": Int((WordTiming.start(of: at, in: text, duration: duration, levels: levels) * 1000).rounded())] as Object
            }]
        })
        // 一次選好幾句（R182、design §151）：每一步之後選著哪幾句
        w.json("util/selection.json", (f["selectionCases"] as? [Object] ?? []).map { c -> Object in
            let listed = (c["listed"] as? [Int] ?? []).map(Int64.init)
            var s = SentenceSelection()
            return ["steps": (c["steps"] as? [[Any]] ?? []).map { step -> Object in
                let id = Int64(step.count > 1 ? step[1] as? Int ?? 0 : 0)
                switch step[0] as? String ?? "" {
                case "start": s.start(with: id)
                case "toggle": s.toggle(id)
                case "toggleEnds": s.toggle(id, endsWhenEmpty: true)
                case "extend": s.extend(to: id, listed: listed)
                case "selectAll": s.selectAll(listed)
                case "keep": s.keep(only: Set((step[1] as? [Int] ?? []).map(Int64.init)))
                default: s.end()
                }
                return ["step": step[0], "on": s.isOn, "ids": s.ids.sorted()]
            }]
        })
        // 誰在用麥克風 → 提醒、自動開始、不到 1 分鐘、會議結束（R184、design §153.2）。每 2 秒看一次；
        // using 是 [app, 從第幾秒, 到第幾秒]、recording 是 [從, 到]、started、automatic、forget、already、later 是 [app, 第幾秒]
        w.json("util/meeting-calls.json", (f["meetingCallCases"] as? [Object] ?? []).map { c -> Object in
            let using = (c["using"] as? [[Any]] ?? []).map { (app: $0[0] as? String ?? "", from: $0[1] as? Int ?? 0, to: $0[2] as? Int ?? 0) }
            let recording = c["recording"] as? [[Int]] ?? []
            func apps(_ key: String, _ at: Int) -> [String] { (c[key] as? [[Any]] ?? []).filter { $0[1] as? Int == at }.map { $0[0] as? String ?? "" } }
            var calls = MeetingCalls()
            var events: [[Any]] = [], active: [Int] = []
            for at in stride(from: 0, through: c["until"] as? Int ?? 0, by: 2) {
                apps("started", at).forEach { calls.startedRecording(for: $0, automatically: false) }
                apps("automatic", at).forEach { calls.startedRecording(for: $0, automatically: true) }
                apps("forget", at).forEach { calls.forget($0) }
                apps("later", at).forEach { calls.askLater($0) }
                calls.alreadyRunning(Set(apps("already", at)))
                for event in calls.update(now: Date(timeIntervalSince1970: Double(at)), using: Set(using.filter { $0.from <= at && at < $0.to }.map(\.app)),
                                          recording: recording.contains { $0[0] <= at && at < $0[1] }, muted: Set(c["muted"] as? [String] ?? [])) {
                    switch event {
                    case .start(let app, let recorded): events.append([at, recorded ? "startRecorded" : "start", app])
                    case .brief(let app, let others): events.append([at, "brief", ([app] + others).joined(separator: "+")])
                    case .stop(let app): events.append([at, "stop", app])
                    }
                }
                if calls.active { active.append(at) }
            }
            return ["name": c["name"] ?? "", "events": events, "active": active]
        })
        w.json("util/copy-lines.json", (f["copyLinesCases"] as? [Object] ?? []).map { c -> Object in
            let lines = (c["lines"] as? [[Any]] ?? []).map { (speaker: $0[0] as? String, text: $0[1] as? String ?? "") }
            return ["text": SentenceSelection.copied(lines, colon: c["colon"] as? String ?? "")]
        })
        w.json("pipeline/rediarize.json", (f["rediarizeCases"] as? [Object] ?? []).map { c -> Object in
            let old = (c["old"] as? [Object] ?? []).map { o -> SpeakerName in
                var s = SpeakerName(meetingId: 1, idx: o["idx"] as? Int ?? 0, name: o["name"] as? String ?? "")
                s.nameSource = o["nameSource"] as? String ?? "default"
                s.personId = (o["personId"] as? Int).map(Int64.init)
                return s
            }
            let segments = (c["segments"] as? [Object] ?? []).enumerated().map { i, o in
                Segment(meetingId: 1, seq: i, start: double(o["start"]), end: double(o["end"]), text: "", lowConfidence: false,
                        speaker: o["speaker"] as? Int, speakerManual: o["manual"] as? Bool ?? false)
            }
            let newSpeakers = (c["newSpeakers"] as? [Any] ?? []).map { $0 as? Int }
            let mapping = JobRunner.oldToNew(segments: segments, newSpeakers: newSpeakers)
            let kept = zip(segments, newSpeakers).filter { !$0.0.speakerManual }
            let inherited = JobRunner.inheritNames(old: old, segments: kept.map(\.0), newSpeakers: kept.map(\.1))
            return ["oldToNew": Dictionary(uniqueKeysWithValues: mapping.map { (String($0.key), $0.value) }),
                    "inherited": Dictionary(uniqueKeysWithValues: inherited.map {
                        (String($0.key), ["name": $0.value.name, "source": $0.value.source, "personId": $0.value.personId ?? NSNull() as Any] as Object)
                    })]
        })
    }

    // MARK: 資料庫（R28.5）

    /// shiyinctl seedfixtures <fixtures.json> [key…]：把 fixtures 的會議寫進目前的資料庫（暫存的 SHIYIN_HOME），測本地 MCP 用（design §44.6）
    static func seed(fixtures: String, keys: [String], into model: AppModel) {
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: fixtures)),
              let root = try? JSONSerialization.jsonObject(with: data) as? Object else { return }
        let f = Fixtures(root)
        for fx in f.meetings where keys.isEmpty || keys.contains(fx.key) { _ = try? insertFixture(model.db, fx) }
        model.reload()
    }

    /// 把一場 fixture 的會議寫進資料庫（逐字稿、說話者、重點、會議紀錄、筆記、詞彙），回傳會議 id
    private static func insertFixture(_ db: AppDatabase, _ fx: MeetingFixture, audioExtension: String? = "m4a") throws -> Int64 {
        var draft = fx.meeting
        if !fx.folderName.isEmpty { draft.folderId = try db.createFolder(fx.folderName) }
        let meeting = try db.insertMeeting(draft, audioExtension: audioExtension)
        let mid = meeting.id!
        let segments = fx.segments.map { s -> Segment in var s = s; s.meetingId = mid; return s }
        try db.saveTranscript(mid, segments: segments, duration: fx.meeting.durationSeconds ?? 0,
                              speakerCount: segments.compactMap(\.speaker).max() ?? 0, voices: fx.voices, transcribedWith: "breeze")
        for (idx, name) in fx.speakers.sorted(by: { $0.key < $1.key }) { try db.renameSpeaker(mid, idx: idx, name: name) }
        for b in fx.bookmarks { try db.addBookmark(mid, time: b.time, label: b.label) }
        if let notes = fx.notes { try db.saveNotes(mid, notes: notes, by: "claude", reason: "整理", source: .generated) }  // l10n-skip
        try db.updateUserNotes(mid, fx.meeting.userNotes)
        for term in fx.glossary { try db.addTerm(term) }
        return mid
    }

    /// 本地 MCP 的工具（design §44.6）：另一個資料庫放 fixtures 的會議，加一場在垃圾桶、一場正在錄的（都不該讀到），
    /// 照 mcp.calls 一個一個叫，寫出回傳的文字；工具的定義、instructions 寫進 mcp/tools.json
    private static func mcp(_ f: Fixtures, _ w: inout Writer) throws {
        guard let spec = f["mcp"] as? Object else { return }
        let dir = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: dir) }
        let db = try AppDatabase(path: dir.appendingPathComponent("mcp.sqlite").path)
        var ids: [String: Int64] = [:]
        for key in spec["meetings"] as? [String] ?? [] { ids[key] = try insertFixture(db, f.meeting(key)) }
        if let key = spec["trashed"] as? String {
            let id = try insertFixture(db, f.meeting(key))
            try db.setTrashed(id, true)
            ids["trashed"] = id
        }
        if let key = spec["recording"] as? String {
            var fx = f.meeting(key)
            fx.meeting.source = "recording"
            let id = try insertFixture(db, fx, audioExtension: nil)
            // 錄音中的會議沒有長度（錄完才寫；存逐字稿會寫成 0，就變成錄完的，design §20.6）
            try db.pool.write { try $0.execute(sql: "UPDATE meetings SET duration_seconds = NULL WHERE id = ?", arguments: [id]) }
            ids["recording"] = id
        }
        var calls: [Object] = []
        for call in spec["calls"] as? [Object] ?? [] {
            let name = call["name"] as? String ?? ""
            var args = call["args"] as? Object ?? [:]
            if let key = call["meeting"] as? String { args["meeting_id"] = ids[key] ?? 0 }
            let limit = call["maxChars"] as? Int ?? MCPTools.transcriptLimit
            var entry: Object = ["name": name, "args": args]
            if let r = try MCPTools.call(name, args, db: db, transcriptLimit: limit) {
                entry["text"] = r.text
                entry["isError"] = r.isError
            } else {
                entry["unknown"] = true
            }
            if call["maxChars"] != nil { entry["maxChars"] = limit }
            calls.append(entry)
        }
        w.json("mcp/calls.json", calls)
        w.json("mcp/tools.json", ["instructions": MCPTools.instructions, "tools": MCPTools.definitions] as Object)
    }

    private static func database(_ f: Fixtures, _ w: inout Writer) throws {
        let dir = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: dir) }
        let db = try AppDatabase(path: dir.appendingPathComponent("golden.sqlite").path)
        var ids: [String: Int64] = [:]
        func id(_ op: Object) -> Int64 { ids[op["key"] as? String ?? ""] ?? 0 }
        func segmentId(_ meetingId: Int64, seq: Int) throws -> Int64 {
            try db.segments(meetingId).first { $0.seq == seq }?.id ?? 0
        }
        for op in f["db"] as? [Object] ?? [] {
            let file = op["file"] as? String
            switch op["op"] as? String ?? "" {
            case "dumpSchema":
                let sql = try db.pool.read { d in
                    try String.fetchAll(d, sql: "SELECT sql FROM sqlite_master WHERE sql IS NOT NULL ORDER BY type, name")
                }
                w.text(file ?? "db/schema.sql", sql.joined(separator: ";\n") + ";\n")
            case "importFixture":
                let fx = f.meeting(op["key"] as? String ?? "")
                ids[fx.key] = try insertFixture(db, fx)
            case "dumpTables":
                var tables: Object = [:]
                for table in op["tables"] as? [String] ?? [] { tables[table] = try dumpTable(db, table) }
                w.json(file!, tables)
            case "search":
                var results: Object = [:]
                for query in op["queries"] as? [String] ?? [] {
                    results[query] = try db.search(query).map { hit -> Object in
                        ["meetingId": hit.meetingId, "kind": hit.kind.rawValue, "ref": hit.ref, "snippet": hit.snippet]
                    }
                }
                w.json(file!, results)
            case "glossarySuggestions":
                w.json(file!, try db.glossarySuggestions().map { s -> Object in
                    let source: String
                    switch s.source {
                    case .participant: source = "participant"
                    case .speaker: source = "speaker"
                    case .correction: source = "correction"
                    case .title: source = "title"
                    }
                    return ["term": s.term, "source": source]
                })
            case "learnVoiceprint":   // learn：false 是不要用這段聲音（design §104.2）
                try db.learnVoiceprint(id(op), idx: op["idx"] as? Int ?? 0, name: op["name"] as? String ?? "", learn: op["learn"] as? Bool ?? true)
            case "setMeetingVoice":   // 人物頁的「用／不要用這場的聲音認他」（design §104.2）；person 是名字
                let person = try db.peopleOverview().first { $0.name == op["person"] as? String }?.id ?? 0
                try db.setMeetingVoice(personId: person, meetingId: id(op), on: op["on"] as? Bool ?? true)
            case "matchVoiceprints":
                w.json(file!, ["matched": try db.matchVoiceprints(id(op))])
            case "mergeSpeakers":
                let r = try db.mergeSpeakers(id(op), from: op["from"] as? Int ?? 0, into: op["into"] as? Int ?? 0, label: op["label"] as? String ?? "")
                w.json(file!, r.map { ["from": $0.from, "into": $0.into] as Object } ?? NSNull())
            case "undoSpeakerEdit":
                w.json(file!, ["undone": try db.undoSpeakerEdit(id(op))])
            case "deleteSpeakerSegments":   // 刪除一位說話者的所有句子（design §144）
                w.json(file!, ["deleted": try db.deleteSpeakerSegments(id(op), speaker: op["speaker"] as? Int ?? 0, label: op["label"] as? String ?? "")])
            case "deleteSegments":   // 刪除選起來的句子（design §151）
                let mid = id(op)
                w.json(file!, ["deleted": try db.deleteSegments(mid, ids: try (op["seqs"] as? [Int] ?? []).map { try segmentId(mid, seq: $0) }, label: op["label"] as? String ?? "")])
            case "reassignSegments":
                let mid = id(op)
                let segmentIds = try (op["seqs"] as? [Int] ?? []).map { try segmentId(mid, seq: $0) }
                let target = try db.reassignSegments(mid, ids: segmentIds, to: op["to"] as? Int, label: op["label"] as? String ?? "")
                w.json(file!, ["speaker": target])
            case "splitSegment":   // 拆成兩句（design §46.1）；有 head 時前半句也換人（null 是新的說話者，R70.9）
                let mid = id(op)
                let head: Int?? = op.keys.contains("head") ? .some(op["head"] as? Int) : nil
                let newId = try db.splitSegment(mid, id: try segmentId(mid, seq: op["seq"] as? Int ?? 0), at: op["at"] as? Int ?? 0,
                                                to: op["to"] as? Int, headTo: head, label: op["label"] as? String ?? "")
                w.json(file!, ["segmentId": newId.map { $0 as Any } ?? NSNull()])
            case "replace":
                let r = try db.replace(id(op), find: op["find"] as? String ?? "", with: op["with"] as? String ?? "")
                w.json(file!, ["segmentsChanged": r.segmentsChanged, "notesChanged": r.notesChanged])
            case "saveNotes":
                let source: AppDatabase.NotesSource = switch op["source"] as? String ?? "" {
                case "draft": .draft
                case "generated": .generated
                case "revised": .revised
                default: .edit
                }
                let notes = decodeNotes(op["notes"] ?? [:]) ?? MeetingNotes()
                let replaced = try db.saveNotes(id(op), notes: notes, by: "claude", reason: op["reason"] as? String ?? "", source: source)
                if let file { w.json(file, ["replacedEditedDraft": replaced]) }
            case "undoNotes":
                w.json(file!, ["undone": try db.undoNotes(id(op))])
            case "dismissReviewItems":
                try db.dismissReviewItems(id(op), indexes: Set(op["indexes"] as? [Int] ?? []))
            case "resolveReviewItems":   // 確認（是）和略過一起移除（R41.4，design §31.3）
                try db.resolveReviewItems(id(op), confirmed: Set(op["confirmed"] as? [Int] ?? []), dismissed: Set(op["dismissed"] as? [Int] ?? []))
            case "reviewLinks":   // 待確認的題目對應到哪一條紀錄（R41.1，design §31.1）：段落、位置、對到的題號
                let notes = try db.meeting(id(op))?.decodedNotes ?? MeetingNotes()
                let links = notes.reviewLinks().map { ref, questions -> (key: (Int, Int, Int), object: Object) in
                    (ref.sortKey, ["section": ref.sectionName, "index": ref.sortKey.1, "sub": ref.sortKey.2, "questions": questions.sorted()])
                }.sorted { $0.key < $1.key }.map(\.object)
                w.json(file!, links)
            case "saveCorrections":
                let mid = id(op)
                let items = try (op["items"] as? [Object] ?? []).map {
                    Correction(meetingId: mid, segmentId: try segmentId(mid, seq: $0["seq"] as? Int ?? 0), original: $0["original"] as? String ?? "",
                               suggestion: $0["suggestion"] as? String ?? "", reason: $0["reason"] as? String ?? "")
                }
                try db.saveCorrections(mid, items)
            case "acceptCorrection":
                let list = try db.corrections(id(op))
                w.json(file!, ["accepted": try db.acceptCorrection(list[op["index"] as? Int ?? 0].id!)])
            case "acceptCorrections":
                let list = try db.corrections(id(op))
                w.json(file!, ["notApplied": try db.acceptCorrections((op["indexes"] as? [Int] ?? []).map { list[$0].id! })])
            case "revertCorrection":
                let list = try db.corrections(id(op))
                w.json(file!, ["reverted": try db.revertCorrection(list[op["index"] as? Int ?? 0].id!)])
            case "rejectCorrections":
                let list = try db.corrections(id(op))
                try db.rejectCorrections((op["indexes"] as? [Int] ?? []).map { list[$0].id! })
            // 詞彙表的群組（design §100.1）：群組、詞都用名字指
            case "createGlossaryGroup":
                let gid = try db.createGlossaryGroup(op["name"] as? String ?? "")
                if let file { w.json(file, ["id": gid]) }
            case "setGlossaryGroup":
                try db.setGroup(try glossaryGroupId(db, op["group"]), terms: try termIds(db, op["terms"]), on: op["on"] as? Bool ?? true)
            case "addTermsInGroup":
                let added = try db.addTerms(op["terms"] as? [String] ?? [], group: try glossaryGroupId(db, op["group"]))
                if let file { w.json(file, ["added": added]) }
            case "renameGlossaryGroup":
                let kept = try db.renameGlossaryGroup(try glossaryGroupId(db, op["group"]), to: op["to"] as? String ?? "")
                if let file { w.json(file, ["kept": kept]) }
            case "deleteGlossaryGroup":
                try db.deleteGlossaryGroup(try glossaryGroupId(db, op["group"]))
            case "renameTerm":
                try db.renameTerm(try termIds(db, [op["from"] as? String ?? ""]).first ?? 0, to: op["to"] as? String ?? "")
            case "addTerm":
                try db.addTerm(op["term"] as? String ?? "")
            case "dismissGlossary":
                try db.dismissGlossarySuggestion(op["term"] as? String ?? "")
            case "enqueue":
                try db.enqueue(id(op), kind: JobKind(rawValue: op["kind"] as? String ?? "") ?? .transcribe, payload: op["payload"] as? String)
            case "claimNext":
                let job = try db.claimNext(lane: JobLane(rawValue: op["lane"] as? String ?? "") ?? .transcribe)
                w.json(file!, job.map { ["id": $0.id ?? 0, "kind": $0.kind.rawValue, "meetingId": $0.meetingId] as Object } ?? NSNull())
            case "requeueRunning":
                try db.requeueRunning()
            case "setFolder":   // 移到資料夾（名稱，沒有就建一個）
                try db.setFolder([id(op)], folderId: try db.createFolder(op["folder"] as? String ?? ""))
            case "appendLiveSegment":   // 即時逐字稿的一句（接在最後，0～1 秒）
                try db.appendLiveSegment(id(op), start: 0, end: 1, text: op["text"] as? String ?? "")
            case "transcriptionGlossary":   // 轉錄這場時詞彙的順序（design §98.5）
                let context = try db.glossaryContext(id(op))
                let terms = try db.glossary().map(\.term)
                let ranked = GlossaryOrder.rank(terms, context, groups: try db.glossaryGroups(of: terms))
                w.json(file!, ["terms": ranked.terms, "related": ranked.related, "folderMeetings": context.folder.count, "recentMeetings": context.recent.count] as Object)
            case "prioritizeTranscription":   // 先轉錄這場（design §96.4）：keys 是會議
                w.json(file!, ["moved": try db.prioritizeTranscription((op["keys"] as? [String] ?? []).map { ids[$0] ?? 0 })])
            case "transcriptionQueue":
                w.json(file!, try db.transcriptionQueue().map { ["id": $0.id ?? 0, "kind": $0.kind.rawValue, "meetingId": $0.meetingId] as Object })
            case "cancelJobs":
                w.json(file!, ["running": try db.cancelJobs(id(op))])
            case "setTrashed":
                try db.setTrashed(id(op), op["trashed"] as? Bool ?? false)
            case "rebuildSearchIndex":
                try db.rebuildSearchIndex()
            case "addDocument":   // 參考文件（design §39.1）
                _ = try db.addDocument(id(op), name: op["name"] as? String ?? "", kind: DocumentKind(rawValue: op["kind"] as? String ?? "") ?? .text,
                                       pages: op["pages"] as? [String] ?? [], ocr: op["ocr"] as? Bool ?? false)
            case "deleteDocument":
                let list = try db.documents(id(op))
                let deleted = try db.deleteDocument(list[op["index"] as? Int ?? 0].id!)
                if let file { w.json(file, ["deleted": deleted.map { $0.name as Any } ?? NSNull()]) }
            case "deleteMeeting":
                try db.deleteMeeting(id(op))
            case "setMeeting":   // 直接改會議的欄位：語言（編輯後整場確認換掉的）、來自哪個分享
                var meeting = try db.meeting(id(op))!
                if let language = op["language"] as? String {
                    meeting.language = language
                    meeting.languageSource = op["languageSource"] as? String ?? "manual"
                    meeting.detectedFrom = op["detectedFrom"] as? String
                }
                if let shared = op["sharedId"] as? String { meeting.sharedId = shared }
                try db.updateMeeting(meeting)
            case "applyEdit":   // 編輯會議（design §81.1）：pieces 是 [會議的 key, 開始, 結束]，cut 是新時間軸上的切點
                let pieces = (op["pieces"] as? [[Any]] ?? []).map {
                    EditPlan.Piece(meetingId: ids[$0[0] as? String ?? ""] ?? 0, start: double($0[1]), end: double($0[2]))
                }
                let outcome = try db.applyEdit(id(op), plan: EditPlan(pieces: pieces), cut: op["cut"].flatMap { $0 is NSNull ? nil : double($0) },
                                               splitTitle: op["splitTitle"] as? String ?? "", audioExtension: nil)
                w.json(file!, ["created": outcome?.created?.id.map { $0 as Any } ?? NSNull(), "firstEdit": outcome?.firstEdit ?? false,
                               "documentCopies": outcome?.documentCopies.map { [$0.from, $0.to] } ?? [], "serverJobs": outcome?.serverJobs ?? [],
                               "resummarize": outcome?.resummarize ?? []] as Object)
            case "restoreEdit":   // 還原成編輯前的樣子（§81.3）
                let r = try db.restoreEdit(id(op))
                w.json(file!, r.map { ["trashed": $0.trashed, "untrashed": $0.untrashed, "removedDocuments": $0.removedDocuments,
                                       "editsAudio": $0.editsAudio, "restoredAudio": $0.restoredAudio, "serverJobs": $0.serverJobs] as Object } ?? NSNull())
            case "enrollVoiceprint":   // 我的聲音（design §56.1）：人物頁的「我」（§60.1）
                _ = try db.enrollVoiceprint(name: op["name"] as? String ?? "", embedding: (op["embedding"] as? [Double] ?? []).map { Float($0) })
            case "peopleOverview":   // 人物頁（design §60.1）：側欄的人物列表
                w.json(file!, try db.peopleOverview().map {
                    ["id": $0.id, "name": $0.name, "meetings": $0.meetingCount, "last": $0.lastMeetingDate ?? NSNull(), "me": $0.isMe,
                     "voiceMeetings": $0.voiceMeetings] as Object
                })
            case "personMeetings":   // 每個人出現過的會議、說了多久
                var result: Object = [:]
                for person in try db.peopleOverview() {
                    result[person.name] = try db.personMeetings(person.id).map {
                        ["meetingId": $0.id, "date": $0.meeting.meetingDate, "title": $0.meeting.displayTitle, "seconds": $0.seconds,
                         "usesVoice": $0.usesVoice, "canUseVoice": $0.canUseVoice] as Object
                    }
                }
                w.json(file!, result)
            case "personActionItems":   // 負責人是這個名字的待辦（R85.3）
                var result: Object = [:]
                for name in op["names"] as? [String] ?? [] {
                    result[name] = try db.personActionItems(name).map {
                        ["meetingId": $0.meeting.id ?? 0, "date": $0.meeting.meetingDate, "title": $0.meeting.displayTitle, "index": $0.index,
                         "owner": $0.item.owner, "task": $0.item.task, "due": $0.item.due, "time": $0.item.time] as Object
                    }
                }
                w.json(file!, result)
            default:
                throw LLMError.badOutput("unknown op \(op["op"] ?? "")")
            }
        }
    }

    /// 顏色在淺色、深色模式下的 sRGB（"3F5BA9"）：頭像的釉色（design §58.1）
    private static func hexes(_ color: Color) -> [String] {
        let ns = NSColor(color)
        return [NSAppearance.Name.aqua, .darkAqua].map { name in
            var hex = ""
            NSAppearance(named: name)?.performAsCurrentDrawingAppearance {
                guard let c = ns.usingColorSpace(.sRGB) else { return }
                hex = String(format: "%02X%02X%02X", Int((c.redComponent * 255).rounded()), Int((c.greenComponent * 255).rounded()),
                             Int((c.blueComponent * 255).rounded()))
            }
            return hex
        }
    }

    /// 資料夾用 id 辨識的 migration（R118、design §92.5）：只跑到 v17 的資料庫寫入 fixtures 的 migrateV18，再跑 v18
    private static func migrateV18(_ f: Fixtures, _ w: inout Writer) throws {
        guard let fx = f["migrateV18"] as? Object else { return }
        let queue = try DatabaseQueue()
        let migrator = AppDatabase.makeMigrator(sidebarKeys: false)
        try migrator.migrate(queue, upTo: "v17")
        try queue.write { db in
            for o in fx["folders"] as? [Object] ?? [] {
                try db.execute(sql: "INSERT INTO folders (name, created_at) VALUES (?, ?)", arguments: [o["name"] as? String, o["created_at"] as? String])
            }
            for o in fx["meetings"] as? [Object] ?? [] {
                let created = o["created_at"] as? String
                try db.execute(sql: """
                    INSERT INTO meetings (title, folder, deleted_at, created_at, meeting_date, updated_at, source_filename, audio_file)
                    VALUES (?, ?, ?, ?, ?, ?, '', '')
                    """, arguments: [o["title"] as? String, o["folder"] as? String, o["deleted_at"] as? String, created, created, created])
            }
            for o in fx["folder_rules"] as? [Object] ?? [] {
                try db.execute(sql: "INSERT INTO folder_rules (folder, keywords, people, template_id, created_at) VALUES (?, ?, ?, ?, ?)",
                               arguments: [o["folder"] as? String, o["keywords"] as? String, o["people"] as? String, o["template_id"] as? String, o["created_at"] as? String])
            }
        }
        try migrator.migrate(queue)
        func rows(_ sql: String) throws -> [Object] {
            try queue.read { db in
                try Row.fetchAll(db, sql: sql).map { row in
                    var object: Object = [:]
                    for (column, value) in row { object[column] = value.storage.value ?? NSNull() }
                    return object
                }
            }
        }
        w.json("db/migrate-v18.json", [
            "folders": try rows("SELECT id, name, created_at FROM folders ORDER BY id"),
            "folder_rules": try rows("SELECT folder_id, keywords, people, template_id, created_at FROM folder_rules ORDER BY folder_id"),
            "meetings": try rows("SELECT id, title, folder_id, deleted_at FROM meetings ORDER BY id"),
        ] as Object)
    }

    /// 一張表的所有列：時間欄位（每次跑都不同）有值時寫成 "<time>"，BLOB 寫成 base64
    /// 標準答案裡用名字指群組、詞（design §100.1）
    private static func glossaryGroupId(_ db: AppDatabase, _ name: Any?) throws -> Int64 {
        try db.glossaryGroups().first { $0.name.caseInsensitiveCompare(name as? String ?? "") == .orderedSame }?.id ?? 0
    }

    private static func termIds(_ db: AppDatabase, _ terms: Any?) throws -> [Int64] {
        let all = try db.glossary()
        return (terms as? [String] ?? []).compactMap { term in all.first { $0.term == term }?.id }
    }

    private static func dumpTable(_ db: AppDatabase, _ table: String) throws -> [Object] {
        let timeColumns: Set<String> = ["created_at", "updated_at", "started_at", "finished_at", "deleted_at", "edited_at"]
        let sql = table == "search" ? "SELECT rowid, meeting_id, kind, ref, text FROM search ORDER BY rowid"
            : "SELECT * FROM \(table) ORDER BY rowid"
        return try db.pool.read { d in
            try Row.fetchAll(d, sql: sql).map { row in
                var object: Object = [:]
                for (column, value) in row {
                    switch value.storage {
                    case .null: object[column] = NSNull()
                    case .int64(let n): object[column] = timeColumns.contains(column) ? "<time>" : n
                    case .double(let x): object[column] = x
                    case .string(let s):
                        // 編輯會議的快照是程式自己的格式（裡面還有時間），只比套用、還原之後的資料表
                        object[column] = timeColumns.contains(column) ? "<time>" : table == "meeting_edits" && column == "snapshot" ? "<snapshot>"
                            : table == "speaker_undo" && column == "snapshot" ? canonical(scrubbingTimes(s))
                            : ["snapshot", "definition"].contains(column) ? canonical(s) : s
                    case .blob(let data): object[column] = data.base64EncodedString()
                    }
                }
                return object
            }
        }
    }
}
#endif
