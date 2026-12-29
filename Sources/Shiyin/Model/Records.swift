import Foundation
import os
import GRDB

/// 資料表對應（design §3）。欄位名稱在資料庫是 snake_case。
protocol SnakeCaseRecord: Codable, FetchableRecord, MutablePersistableRecord {}

extension SnakeCaseRecord {
    static var databaseColumnDecodingStrategy: DatabaseColumnDecodingStrategy { .convertFromSnakeCase }
    static var databaseColumnEncodingStrategy: DatabaseColumnEncodingStrategy { .convertToSnakeCase }
}

enum Clock {
    /// 格式同 ISO8601DateFormatter 的預設（2026-11-17T01:02:03Z）。不要每次新建 ISO8601DateFormatter：
    /// 資料表的預設值（createdAt = Clock.now()）讀每一筆都會跑一次，長會議的校正建議光建格式器就要 0.1 秒（2026-11-17 量到）
    static func now() -> String { Date().ISO8601Format() }
}

/// 會議語言是誰定的（design §138.3）：default 照預設、detected 偵測換的、manual 使用者選的（正式轉錄前的整場確認不動 manual）
enum LanguageSource: String {
    case `default`, detected, manual

    /// 建會議時（匯入、從網址匯入）：選的跟預設的會議語言一樣是 default，改過的是 manual
    static func choice(_ language: MeetingLanguage) -> LanguageSource { language == AppSettings.defaultMeetingLanguage ? .default : .manual }
}

struct Meeting: SnakeCaseRecord, Identifiable, Hashable {
    static let databaseTableName = "meetings"
    var id: Int64?
    var title: String = ""
    var titleLocked: Bool = false
    var meetingDate: String
    var participants: String = ""
    var sourceFilename: String
    var audioFile: String = ""
    var durationSeconds: Int?
    var notes: String?
    var notesBy: String?
    /// 目前的會議紀錄是用哪個範本整理的（migration v17、design §89）：整理、草稿時記下，舊的紀錄是 nil
    var notesTemplate: String?
    var createdAt: String = Clock.now()
    var updatedAt: String = Clock.now()
    // v2（design §4）
    var templateId: String = "general"
    var userNotes: String = ""
    var source: String = "import"        // recording / import / package / transcript / url
    /// 從網址匯入的來源網址（R156.8、design §131.6）；其他來源是空的
    var sourceUrl: String = ""
    var channels: String = "mic"         // mic / system / both
    var deletedAt: String?
    // v18（design §92、R118）：在哪個資料夾，nil 是不在資料夾；名字問 AppModel.folderName
    var folderId: Int64?
    // v3（design §16.3）
    var language: String = "zh"
    // v31（design §138.3）：會議語言是誰定的（default、detected、manual）、整場確認語言換掉之前的語言
    var languageSource: String = "default"
    var detectedFrom: String?
    // v7（design §21.1）：1 是用即時逐字稿整理的草稿，2 是使用者改過的草稿；轉錄引擎（breeze / japanese / system）
    var notesDraft: Int = 0
    var transcribedWith: String = ""
    // v8（design §23.2）：說話者辨識至少分出幾個人，nil 是自動判斷
    var minSpeakers: Int?
    // v9（design §24.1）：說話者辨識的自我檢查分數（越大越可能把不同的人併在一起），nil 是沒算過；使用者按了「不用了」
    var speakerCheck: Double?
    var speakerHintDismissed: Bool = false
    // v12（design §72）：資料夾已經決定了（自動放過、自己移過、建議按了不用）。定期會議的 series_id 欄位留著不用（D177）
    var folderDecided: Bool = false
    // v21（design §99.3）：匯入的分享是誰分享的（顯示用）、哪一個分享（再匯入時找之前那份）；不是分享來的是 nil
    var sharedFrom: String?
    var sharedId: String?

    var meetingLanguage: MeetingLanguage { MeetingLanguage(rawValue: language) ?? .zh }

    /// 說話者辨識的自我檢查覺得可能把不同的人併在一起（design §24.5）
    var mayHaveMergedSpeakers: Bool { (speakerCheck ?? 0) >= Diarizer.Quality.hintThreshold }

    mutating func didInsert(_ inserted: InsertionSuccess) { id = inserted.rowID }

    var displayTitle: String {
        if !title.isEmpty { return title }
        return (sourceFilename as NSString).deletingPathExtension
    }

    /// 標題是使用者取的，整理時不換。清空的不算：6.6.2 以前清空也會鎖住，之後怎麼整理都沒有標題
    var keepsTitle: Bool { titleLocked && !title.isEmpty }

    /// 用整理工具在會議紀錄裡取的標題；使用者自己取過的不動
    mutating func adoptTitle(_ generated: String?) {
        guard !keepsTitle, let generated = generated?.trimmingCharacters(in: .whitespaces), !generated.isEmpty else { return }
        title = generated
        titleLocked = false   // 以前清空時鎖住的：這個標題不是使用者取的，再整理時照樣換
    }

    /// 解開的會議紀錄。同一場、同一份 JSON 只解一次（`NotesCache`）：清單每次重讀都要每一場的待確認題數，
    /// 幾百場各解一次要幾十毫秒，而且都在主執行緒（design §118.1）
    var decodedNotes: MeetingNotes? {
        guard let notes else { return nil }
        return NotesCache.decode(notes, meetingId: id)
    }

    var audioURL: URL { Paths.audioDir.appendingPathComponent(audioFile) }
    var hasAudio: Bool { !audioFile.isEmpty && FileManager.default.fileExists(atPath: audioURL.path) }

    /// 還沒錄完的：錄音檔、長度都是停止錄音時才寫。只看「沒有錄音檔」不夠：錄音移到雲端（R152）、照公司規定刪掉（R142.2）的會議也沒有錄音檔，
    /// 當成還在錄的話 AI 工具讀不到、資料保留不處理，下次開啟還會被當成空的會議刪掉（2026-12-22 code review）
    var isUnfinishedRecording: Bool { source == "recording" && audioFile.isEmpty && durationSeconds == nil }
    /// 同 isUnfinishedRecording，給 SQL 用
    static let unfinishedRecordingSQL = "(source = 'recording' AND audio_file = '' AND duration_seconds IS NULL)"

    var participantList: [String] {
        participants.split(whereSeparator: { $0 == "," || $0 == "，" || $0 == "、" })  // l10n-skip
            .map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
    }

    /// 「編輯會議資訊」的與會者預先填的（GitHub #50）：原本填的，加上會議頁上方看得到名字的說話者（預設的「說話者 N」不算），
    /// 大小寫不分去掉重複。沒有要加的就照原本的字串（分隔符號不變）
    func participantsWithSpeakers(_ speakers: [String], separator: String) -> String {
        var list = participantList
        for name in speakers where !AppDatabase.isDefaultSpeakerName(name)
            && !list.contains(where: { $0.caseInsensitiveCompare(name) == .orderedSame }) {
            list.append(name)
        }
        return list.count == participantList.count ? participants : list.joined(separator: separator)
    }
}

extension Meeting {
    /// 手寫的讀取（同 Segment）：GRDB 用 Codable 逐筆解碼時每一筆都要把 30 個欄位名稱從 snake_case 轉一次、重建對照，
    /// 會議清單每次重讀都讀全部的會議，2,000 場時光解碼就要 130 毫秒（2026-12-15 量到，design §21.12）。
    /// 加欄位時這裡也要加；MeetingRowDecodingTests 檢查測試資料的每個欄位都不是預設值，再存進去讀出來比對（漏了會失敗）。
    /// 用會丟錯誤的 `decode(forColumn:)`：缺欄位、型別轉不過去時跟原本的 Codable 一樣丟錯誤，不是讓整個 app 當掉
    init(row: Row) throws {
        id = try row.decode(forColumn: "id")
        title = try row.decode(forColumn: "title")
        titleLocked = try row.decode(forColumn: "title_locked")
        meetingDate = try row.decode(forColumn: "meeting_date")
        participants = try row.decode(forColumn: "participants")
        sourceFilename = try row.decode(forColumn: "source_filename")
        audioFile = try row.decode(forColumn: "audio_file")
        durationSeconds = try row.decode(forColumn: "duration_seconds")
        notes = try row.decode(forColumn: "notes")
        notesBy = try row.decode(forColumn: "notes_by")
        notesTemplate = try row.decode(forColumn: "notes_template")
        createdAt = try row.decode(forColumn: "created_at")
        updatedAt = try row.decode(forColumn: "updated_at")
        templateId = try row.decode(forColumn: "template_id")
        userNotes = try row.decode(forColumn: "user_notes")
        source = try row.decode(forColumn: "source")
        sourceUrl = try row.decode(forColumn: "source_url")
        channels = try row.decode(forColumn: "channels")
        deletedAt = try row.decode(forColumn: "deleted_at")
        folderId = try row.decode(forColumn: "folder_id")
        language = try row.decode(forColumn: "language")
        languageSource = try row.decode(forColumn: "language_source")
        detectedFrom = try row.decode(forColumn: "detected_from")
        notesDraft = try row.decode(forColumn: "notes_draft")
        transcribedWith = try row.decode(forColumn: "transcribed_with")
        minSpeakers = try row.decode(forColumn: "min_speakers")
        speakerCheck = try row.decode(forColumn: "speaker_check")
        speakerHintDismissed = try row.decode(forColumn: "speaker_hint_dismissed")
        folderDecided = try row.decode(forColumn: "folder_decided")
        sharedFrom = try row.decode(forColumn: "shared_from")
        sharedId = try row.decode(forColumn: "shared_id")
    }
}

struct Segment: SnakeCaseRecord, Identifiable, Hashable {
    static let databaseTableName = "segments"
    var id: Int64?
    var meetingId: Int64
    var seq: Int
    var start: Double
    var end: Double
    var text: String
    var lowConfidence: Bool
    var speaker: Int?
    var kind: String = "final"           // live（即時預覽）/ final
    var channel: Int? = nil              // 分聲道轉錄時：0 麥克風、1 電腦聲音（design §17.3）
    var speakerManual: Bool = false      // v9：使用者改過這句的說話者（design §24.2）

    mutating func didInsert(_ inserted: InsertionSuccess) { id = inserted.rowID }
}

extension Segment {
    /// 手寫的讀取：GRDB 用 Codable 逐筆解碼時每一筆都要重建欄位對照，2,000 段以上的會議光讀逐字稿就要上百毫秒（design §21.12）
    init(row: Row) throws {
        id = row["id"]
        meetingId = row["meeting_id"]
        seq = row["seq"]
        start = row["start"]
        end = row["end"]
        text = row["text"]
        lowConfidence = row["low_confidence"]
        speaker = row["speaker"]
        kind = row["kind"]
        channel = row["channel"]
        speakerManual = row["speaker_manual"]
    }
}

/// 說話者名字（R5.2），沒改過名字時顯示「說話者 n」
struct SpeakerName: SnakeCaseRecord, Hashable {
    static let databaseTableName = "speakers"
    var meetingId: Int64
    var idx: Int
    var name: String
    // v7（design §21.1）
    var nameSource: String = "default"     // default / manual / voiceprint / suggestion
    var personId: Int64?
    var embedding: Data?                   // 聲紋，Float32×256
    var speechSeconds: Double = 0
    var audioSource: String = "mix"        // mic / system / mix
    var suggestedName: String?
    var suggestionReason: String?
    var suggestionTime: String?
    // v23（design §104.1）：false 是使用者說不要用這場這位說話者的聲音認人（R130.2）
    var learnVoice: Bool = true
}

extension SpeakerName {
    /// v23 以前存的編輯快照（EditSnapshot，§81.3）沒有 learnVoice：沒有這個鍵當成 true，舊的快照照樣還原得了（design §104.1）。
    /// 其他欄位照自動產生的規則（寫在 extension 裡，逐欄的初始化照舊能用）
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        meetingId = try c.decode(Int64.self, forKey: .meetingId)
        idx = try c.decode(Int.self, forKey: .idx)
        name = try c.decode(String.self, forKey: .name)
        nameSource = try c.decode(String.self, forKey: .nameSource)
        personId = try c.decodeIfPresent(Int64.self, forKey: .personId)
        embedding = try c.decodeIfPresent(Data.self, forKey: .embedding)
        speechSeconds = try c.decode(Double.self, forKey: .speechSeconds)
        audioSource = try c.decode(String.self, forKey: .audioSource)
        suggestedName = try c.decodeIfPresent(String.self, forKey: .suggestedName)
        suggestionReason = try c.decodeIfPresent(String.self, forKey: .suggestionReason)
        suggestionTime = try c.decodeIfPresent(String.self, forKey: .suggestionTime)
        learnVoice = try c.decodeIfPresent(Bool.self, forKey: .learnVoice) ?? true
    }
}

/// 錄音中按 ⌘B 標的重點（R2.4）
struct Bookmark: SnakeCaseRecord, Identifiable, Hashable {
    static let databaseTableName = "bookmarks"
    var id: Int64?
    var meetingId: Int64
    var time: Double
    var label: String = ""

    mutating func didInsert(_ inserted: InsertionSuccess) { id = inserted.rowID }

    /// 逐字稿的一句標成重點時的名稱（R8.5）：前後空白去掉，超過 30 個字取前 30 個加「…」（同 Windows 的 Bookmark.SentenceLabel）
    nonisolated static func sentenceLabel(_ text: String) -> String {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.count > 30 ? String(trimmed.prefix(30)) + "…" : trimmed
    }
}

/// 逐字稿校正建議（design §17.4、R14.4）：pending 待確認、accepted 已接受（段落文字已改）、rejected 已拒絕
struct Correction: SnakeCaseRecord, Identifiable, Hashable {
    static let databaseTableName = "corrections"
    var id: Int64?
    var meetingId: Int64
    var segmentId: Int64
    var original: String
    var suggestion: String
    var reason: String
    var status: String = "pending"
    var createdAt: String = Clock.now()

    var suggestionValue: CorrectionSuggestion {
        CorrectionSuggestion(segment: 0, original: original, suggestion: suggestion, reason: reason)
    }

    mutating func didInsert(_ inserted: InsertionSuccess) { id = inserted.rowID }
}

/// 詞彙表建議（design §17.5）：使用者確認才加進詞彙表
struct GlossarySuggestion: Hashable, Identifiable {
    enum Source { case participant, speaker, correction, title }
    var term: String
    var source: Source
    var id: String { term.lowercased() }

    var sourceLabel: String {
        switch source {
        case .participant: String(localized: "參加者")
        case .speaker: String(localized: "說話者名字")
        case .correction: String(localized: "校正過的字")
        case .title: String(localized: "會議標題")
        }
    }
}

/// 會議紀錄範本（R6.2、design §8.2）
struct TemplateRecord: SnakeCaseRecord, Identifiable, Hashable {
    static let databaseTableName = "templates"
    var id: String
    var name: String
    var builtin: Bool
    var definition: String
    var updatedAt: String = Clock.now()
}

/// 版本紀錄的一版（R115、design §89）：versionId 是 nil 的是目前的紀錄；origin、time 是這一版怎麼來的、什麼時候（最舊的一版不知道）
struct NotesHistoryEntry: Equatable {
    var versionId: Int64?
    var notes: MeetingNotes
    var templateId: String?
    var origin: String?
    var time: String?
    var isCurrent: Bool { versionId == nil }
}

struct NotesVersion: SnakeCaseRecord, Identifiable {
    static let databaseTableName = "notes_versions"
    var id: Int64?
    var meetingId: Int64
    var notes: String
    /// 換掉這一版的那次存檔是什麼（重新整理、校稿、手動編輯…）
    var reason: String
    var createdAt: String = Clock.now()
    /// 這一版是用哪個範本整理的（migration v17、design §89）；不知道是 nil
    var templateId: String?

    mutating func didInsert(_ inserted: InsertionSuccess) { id = inserted.rowID }
}

enum JobKind: String, Codable, CaseIterable {
    case transcribe, summarize, revise, compress
    case correct   // 逐字稿校正（design §17.4）
    case nameSpeakers   // 猜說話者（design §21.5）
    case rediarize   // 只重新辨識說話者（design §23）
    case clean   // 精簡逐字稿（design §70）
    case download   // 從網址匯入：下載影片、音檔的聲音（design §131.5）

    /// 轉錄線、整理線、輔助線（design §21.2）：校正、猜說話者在輔助線，跟整理同時跑
    var lane: JobLane {
        switch self {
        case .transcribe, .compress, .rediarize: return .transcribe
        case .summarize, .revise: return .llm
        case .correct, .nameSpeakers, .clean: return .assist
        case .download: return .download
        }
    }

    /// 要用整理工具的工作（design §34）
    var usesSummarizer: Bool { self == .summarize || self == .revise || self == .correct || self == .nameSpeakers || self == .clean }

    /// 背景的輔助工作：不發通知、不改會議的狀態
    var isAuxiliary: Bool { self == .compress || self == .correct || self == .nameSpeakers || self == .rediarize || self == .clean }
}

/// download：從網址匯入的下載（design §131.5），不排在轉錄後面、也不擋轉錄
enum JobLane: String, CaseIterable { case transcribe, llm, assist, download }

enum JobStatus: String, Codable {
    case queued, running, done, failed, cancelled
}

struct Job: SnakeCaseRecord, Identifiable, Hashable {
    static let databaseTableName = "jobs"
    var id: Int64?
    var meetingId: Int64
    var kind: JobKind
    var status: JobStatus = .queued
    var payload: String?
    var error: String?
    var createdAt: String = Clock.now()
    var startedAt: String?
    var finishedAt: String?
    /// 執行時拾音意外結束的次數（design §20.5）
    var crashes = 0
    /// 失敗的種類（Error.logSummary，design §21.9）
    var errorKind: String?
    /// 排隊的順序（migration v19、design §96.1）：大的先拿，一樣的照 id；平常是 0
    var priority = 0

    mutating func didInsert(_ inserted: InsertionSuccess) { id = inserted.rowID }
}

/// 資料夾（migration v18、design §92、R118）：其他地方都記 id，名字只用來顯示
struct Folder: SnakeCaseRecord, Identifiable, Hashable {
    static let databaseTableName = "folders"
    var id: Int64?
    var name: String
    var createdAt: String = Clock.now()
    /// 雲端紀錄的資料夾 id（design §117.2）；共用資料夾的 id 也是它（design §126）
    var cloudId: String? = nil
    /// 共用資料夾（migration v28、design §126.2）：0 一般、1 我建立的、2 我加入的
    var shared: Int = 0
    /// 同事放的場數（顯示用，GET shared 的 meetings.others）
    var sharedOthers: Int = 0
    /// 上層（migration v29、design §128）：nil 是第一層
    var parentId: Int64? = nil

    /// 我加入的共用資料夾（不進自己的資料夾清單、不能改名）
    var isJoined: Bool { shared == 2 }

    mutating func didInsert(_ inserted: InsertionSuccess) { id = inserted.rowID }
}

struct GlossaryTerm: SnakeCaseRecord, Identifiable, Hashable {
    static let databaseTableName = "glossary"
    var id: Int64?
    var term: String
    var createdAt: String = Clock.now()

    mutating func didInsert(_ inserted: InsertionSuccess) { id = inserted.rowID }
}

/// 詞彙表的群組（design §100.1、R126）：像標籤，一個詞可以在好幾組
struct GlossaryGroup: SnakeCaseRecord, Identifiable, Hashable {
    static let databaseTableName = "glossary_groups"
    var id: Int64?
    var name: String
    var createdAt: String = Clock.now()

    mutating func didInsert(_ inserted: InsertionSuccess) { id = inserted.rowID }
}

/// 會議的參考文件的種類（design §39.2）：PDF、投影片有頁碼
enum DocumentKind: String, Codable, CaseIterable {
    case pdf, docx, pptx, text, image

    var isPaged: Bool { self == .pdf || self == .pptx }
}

/// 會議的參考文件（design §39.1、R61）：原始檔在 documents/<file>，讀出來的文字每頁一項
struct MeetingDocument: SnakeCaseRecord, Identifiable, Hashable {
    static let databaseTableName = "documents"
    var id: Int64?
    var meetingId: Int64
    var name: String
    var file: String = ""
    var kind: String
    var pages: String                    // JSON 字串陣列
    var ocr: Bool = false
    var createdAt: String = Clock.now()
    /// 會議中的畫面（design §83.1、R109）：錄音時間（秒）；nil 是一般的參考文件
    var at: Double?

    mutating func didInsert(_ inserted: InsertionSuccess) { id = inserted.rowID }

    var isScreen: Bool { at != nil }
    static let screenFileName = "screen.jpg"
    /// 畫面辨識出的文字（沒有字是空字串）
    var screenText: String { pageTexts.joined(separator: "\n") }
    var documentKind: DocumentKind { DocumentKind(rawValue: kind) ?? .text }
    var pageTexts: [String] { (try? JSONDecoder().decode([String].self, from: Data(pages.utf8))) ?? [] }
    var fileURL: URL { Paths.documentsDir.appendingPathComponent(file) }

    /// 頁的文字存成 JSON（同會議紀錄的寫法，Windows 用 SwiftJson 寫出一樣的字串）
    static func encodePages(_ pages: [String]) -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.withoutEscapingSlashes]
        return String(data: (try? encoder.encode(pages)) ?? Data(), encoding: .utf8) ?? "[]"
    }
}

/// 會議紀錄 JSON 解開後的結果，每場會議留最近的一份（design §118.1）。JSON 一個字都沒變才用留著的
enum NotesCache {
    private struct Entry {
        var json: String
        var notes: MeetingNotes?
    }

    private static let entries = OSAllocatedUnfairLock<[Int64: Entry]>(initialState: [:])
    /// 留幾場：超過就整個清掉重來（用得到的馬上又會放回來）
    private static let limit = 3000

    static func decode(_ json: String, meetingId: Int64?) -> MeetingNotes? {
        if let meetingId, let cached = entries.withLock({ $0[meetingId] }), cached.json == json { return cached.notes }
        let notes = json.data(using: .utf8).flatMap { try? JSONDecoder().decode(MeetingNotes.self, from: $0) }
        if let meetingId {
            entries.withLock {
                if $0.count >= limit { $0.removeAll() }
                $0[meetingId] = Entry(json: json, notes: notes)
            }
        }
        return notes
    }
}
