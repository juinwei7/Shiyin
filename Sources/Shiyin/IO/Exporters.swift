import AVFoundation
import AppKit
import Foundation
import WebKit

/// 匯出用的完整資料
struct ExportBundle {
    var meeting: Meeting
    var segments: [Segment]
    var speakers: [Int: String]
    var bookmarks: [Bookmark]
    var notes: MeetingNotes?
    /// 參考文件（design §39.5）：只有 .shiyin 封包用到
    var documents: [MeetingDocument] = []
    /// 會議中的畫面（design §83.6）：匯出的會議紀錄最後一節、逐字稿插在時間點、封包
    var screens: [MeetingDocument] = []
    /// 會議所在資料夾的名字（R118：封包對外照舊寫名字）；不在資料夾是空字串
    var folderName: String = ""
    /// 資料夾的完整路徑（R153.8：封包的 folderPath）；不在資料夾是空的
    var folderPath: [String] = []

    func speakerName(_ idx: Int?) -> String? { idx.map { speakers[$0] ?? text.speaker($0) } }

    /// 匯出內容的標題、欄位名稱：跟著會議語言，不是介面語言（design §16.6）
    var text: ExportText { ExportText(meeting.meetingLanguage) }
}

/// 匯出檔裡的固定文字（design §16.6）
struct ExportText {
    let language: MeetingLanguage
    init(_ language: MeetingLanguage) { self.language = language }

    var transcriptSuffix: String { language.text(zh: "（逐字稿）", en: " (transcript)", ja: "（文字起こし）") }
    var date: String { language.text(zh: "日期", en: "Date", ja: "日付") }
    var participants: String { language.text(zh: "與會者", en: "Participants", ja: "参加者") }
    var speakers: String { language.text(zh: "說話者", en: "Speakers", ja: "話者") }
    var duration: String { language.text(zh: "長度", en: "Duration", ja: "所要時間") }
    var noNotes: String { language.text(zh: "（尚未整理成會議紀錄）", en: "(No meeting notes yet)", ja: "（議事録はまだありません）") }
    var details: String { language.text(zh: "詳細", en: "Details", ja: "詳細") }
    var review: String { language.text(zh: "待確認", en: "To confirm", ja: "要確認") }
    var screens: String { language.text(zh: "會議中的畫面", en: "Screens shown during the meeting", ja: "会議中の画面") }
    /// 本地 MCP 的會議紀錄接在後面的「我的筆記」（design §44.2）
    var userNotes: String { language.text(zh: "我的筆記", en: "My notes", ja: "メモ") }
    var owner: String { language.text(zh: "負責人", en: "Owner", ja: "担当") }
    var task: String { language.text(zh: "事項", en: "Item", ja: "内容") }
    var due: String { language.text(zh: "期限", en: "Due", ja: "期限") }
    var time: String { language.text(zh: "時間點", en: "Time", ja: "時刻") }
    var unassigned: String { language.text(zh: "未指定", en: "Unassigned", ja: "未定") }
    var colon: String { language.text(zh: "：", en: ": ", ja: "：") }
    var listSeparator: String { language.text(zh: "、", en: ", ", ja: "、") }
    func speaker(_ idx: Int) -> String { language.defaultSpeaker(idx) }
    func section(_ id: String) -> String { TemplateDefinition.sectionLabel(id, language: language) }
    /// 括號：中文用全形、英文用半形加空白
    func paren(_ inner: String) -> String { language.format(zh: "（%@）", en: " (%@)", ja: "（%@）", inner) }
    func dateLine(_ meetingDate: String) -> String { meetingDate + paren(DateText.weekday(meetingDate, language: language)) }
}

enum ExportItem: String, CaseIterable, Identifiable {
    case notes, mindMap, transcript, audio, package
    var id: String { rawValue }
    var label: String {
        switch self {
        case .notes: return String(localized: "會議紀錄")
        case .mindMap: return String(localized: "心智圖")
        case .transcript: return String(localized: "逐字稿")
        case .audio: return String(localized: "錄音")
        case .package: return String(localized: "整場會議（.shiyin）")
        }
    }
    var formats: [String] {
        switch self {
        case .notes: return ["md", "pdf", "docx"]
        case .mindMap: return ["png", "pdf", "svg"]   // design §42.4
        case .transcript: return ["txt", "md", "srt", "vtt", "docx"]
        case .audio: return ["m4a", "wav"]
        case .package: return ["shiyin"]
        }
    }
}

enum ExportError: LocalizedError {
    case noAudio, failed(String)
    var errorDescription: String? {
        switch self {
        case .noAudio: return String(localized: "這場會議沒有錄音檔")
        case .failed(let reason): return String(localized: "匯出失敗：\(reason)")
        }
    }
}

// MARK: - 逐字稿（R7.2）

enum TranscriptExporter {
    /// screenFolder：md 旁邊放畫面的資料夾（design §83.6）；nil 時不放畫面（跟以前一字不差）。
    /// translations：附上翻譯（R132.10、design §106.7，原文 → 譯文）：每段後面一行譯文，字幕檔是雙語字幕；nil 時跟以前一字不差
    static func text(_ b: ExportBundle, format: String, times: Bool, speakers: Bool, screenFolder: String? = nil,
                     translations: [String: String]? = nil) -> String {
        /// 這一段的文字後面接譯文（換行接在 separator 後面；md 用行尾兩個空白強制換行）
        func withTranslation(_ text: String, _ s: Segment, separator: String = "\n") -> String {
            guard let translated = translations?[s.text], !translated.isEmpty else { return text }
            return text + separator + translated
        }
        switch format {
        case "srt":
            return b.segments.enumerated().map { i, s in
                "\(i + 1)\n\(TimeFormat.subtitle(s.start, separator: ",")) --> \(TimeFormat.subtitle(max(s.end, s.start + 0.5), separator: ","))\n\(withTranslation(line(b, s, times: false, speakers: speakers), s))\n"
            }.joined(separator: "\n")
        case "vtt":
            return "WEBVTT\n\n" + b.segments.map { s in
                "\(TimeFormat.subtitle(s.start, separator: ".")) --> \(TimeFormat.subtitle(max(s.end, s.start + 0.5), separator: "."))\n\(withTranslation(line(b, s, times: false, speakers: speakers), s))\n"
            }.joined(separator: "\n")
        case "md":
            let x = b.text
            var blocks = b.segments.map { withTranslation(line(b, $0, times: times, speakers: speakers, markdown: true), $0, separator: "  \n") }
            if let screenFolder, !b.screens.isEmpty {
                blocks = interleave(blocks, starts: b.segments.map(\.start), b.screens) { index, screen in
                    "![\(TimeFormat.string(screen.at ?? 0))](\(markdownPath(screenFolder, ScreenExport.fileNames(b.screens)[index])))"
                }
            }
            return "# \(b.meeting.displayTitle)\(x.transcriptSuffix)\n\n- \(x.date)\(x.colon)\(x.dateLine(b.meeting.meetingDate))\n\n"
                + blocks.joined(separator: "\n\n") + "\n"
        default:
            return b.segments.map { withTranslation(line(b, $0, times: times, speakers: speakers), $0) }.joined(separator: "\n") + "\n"
        }
    }

    static func line(_ b: ExportBundle, _ s: Segment, times: Bool, speakers: Bool, markdown: Bool = false) -> String {
        var prefix = ""
        if times { prefix += markdown ? "`\(TimeFormat.string(s.start))` " : "[\(TimeFormat.string(s.start))] " }
        if speakers, let name = b.speakerName(s.speaker) { prefix += markdown ? "**\(name)**\(b.text.colon)" : "\(name)\(b.text.colon)" }
        return prefix + s.text
    }

    /// screens：畫面在時間點放一段位置標記（design §83.6），簡繁轉換之後才換成圖片。
    /// translations：每段後面一段灰色、小一號的譯文（R132.10）；nil 時跟以前一字不差
    static func html(_ b: ExportBundle, times: Bool, speakers: Bool, screens: Bool = false, translations: [String: String]? = nil) -> String {
        var paragraphs = b.segments.map { s -> String in
            var prefix = ""
            if times { prefix += "<span class=\"time\">\(TimeFormat.string(s.start))</span> " }
            if speakers, let name = b.speakerName(s.speaker) { prefix += "<b>\(HTML.escape(name))</b>\(b.text.colon)" }
            let paragraph = "<p>\(prefix)\(HTML.escape(s.text))</p>"
            guard let translated = translations?[s.text], !translated.isEmpty else { return paragraph }
            return paragraph + "\n<p style=\"color:#666666;font-size:90%\">\(HTML.escape(translated))</p>"
        }
        if screens && !b.screens.isEmpty {
            paragraphs = interleave(paragraphs, starts: b.segments.map(\.start), b.screens) { index, screen in
                "<p><span class=\"time\">\(TimeFormat.string(screen.at ?? 0))</span></p>\n<p class=\"screen\">\(ScreenExport.marker(index))</p>"
            }
        }
        let body = paragraphs.joined(separator: "\n")
        let x = b.text
        return HTML.document(title: b.meeting.displayTitle + x.transcriptSuffix,
                             body: "<h1>\(HTML.escape(b.meeting.displayTitle + x.transcriptSuffix))</h1>\n<p class=\"meta\">\(b.meeting.meetingDate)</p>\n" + body,
                             language: x.language)
    }
}

extension TranscriptExporter {
    /// 畫面放在第一個「開始時間不早於它」的段落前面，比最後一段晚的放最後（同畫面上的逐字稿，design §83.4）
    static func interleave(_ blocks: [String], starts: [Double], _ screens: [MeetingDocument],
                           render: (Int, MeetingDocument) -> String) -> [String] {
        var out: [String] = []
        var next = 0
        for (i, block) in blocks.enumerated() {
            while next < screens.count, (screens[next].at ?? 0) <= starts[i] {
                out.append(render(next, screens[next]))
                next += 1
            }
            out.append(block)
        }
        while next < screens.count {
            out.append(render(next, screens[next]))
            next += 1
        }
        return out
    }

    /// md 的圖片路徑：資料夾名稱有空白，用 <…> 包起來
    static func markdownPath(_ folder: String, _ name: String) -> String { "<\(folder)/\(name)>" }
}

// MARK: - 會議紀錄（R7.3）

enum NotesExporter {
    /// screenFolder：md 旁邊放畫面的資料夾（design §83.6），最後加一節；nil 時不放（跟以前一字不差）
    static func markdown(_ b: ExportBundle, screenFolder: String? = nil) -> String {
        let m = b.meeting
        let x = b.text
        var out = ["# \(m.displayTitle)", ""]
        func screens() {
            guard let screenFolder, !b.screens.isEmpty else { return }
            out += ["", "## \(x.screens)"]
            for (screen, name) in zip(b.screens, ScreenExport.fileNames(b.screens)) {
                let time = TimeFormat.string(screen.at ?? 0)
                out += ["", "### \(time)", "", "![\(time)](\(TranscriptExporter.markdownPath(screenFolder, name)))"]
            }
        }
        out.append("- \(x.date)\(x.colon)\(x.dateLine(m.meetingDate))")
        if !m.participantList.isEmpty { out.append("- \(x.participants)\(x.colon)\(m.participantList.joined(separator: x.listSeparator))") }
        let speakerNames = b.speakers.sorted { $0.key < $1.key }.map(\.value)
        if !speakerNames.isEmpty { out.append("- \(x.speakers)\(x.colon)\(speakerNames.joined(separator: x.listSeparator))") }
        if m.durationSeconds != nil { out.append("- \(x.duration)\(x.colon)\(TimeFormat.duration(m.durationSeconds, language: x.language))") }
        guard let notes = b.notes, !notes.isEmpty else {
            out += ["", x.noNotes]
            screens()
            return out.joined(separator: "\n") + "\n"
        }
        func t(_ time: String) -> String { time.isEmpty ? "" : x.paren(time) }
        func section(_ title: String, _ items: [MeetingNotes.Item]) {
            guard !items.isEmpty else { return }
            out += ["", "## \(title)"] + items.map { "- \($0.text)\(t($0.time))" }
        }
        section(x.section("summary"), notes.summary)
        section(x.section("decisions"), notes.decisions)
        if !notes.actionItems.isEmpty {
            out += ["", "## \(x.section("actionItems"))", "| \(x.owner) | \(x.task) | \(x.due) | \(x.time) |", "|---|---|---|---|"]
            for item in notes.actionItems {
                out.append("| \(cell(item.owner)) | \(cell(item.task)) | \(cell(item.due)) | \(cell(item.time)) |")
            }
        }
        section(x.section("openQuestions"), notes.openQuestions)
        for custom in notes.custom { section(custom.title, custom.items) }
        if !notes.topics.isEmpty {
            out += ["", "## \(x.details)"]
            for topic in notes.topics {
                out += ["", "### [\(topic.start)] \(topic.title)"] + topic.points.map { "- \($0.text)\(t($0.time))" }
            }
        }
        if !notes.reviewItems.isEmpty { out += ["", "## \(x.review)"] + notes.reviewItems.map { "- [\($0.time)] \($0.question)" } }
        screens()
        return out.joined(separator: "\n") + "\n"
    }

    /// 純文字（貼到 Slack、訊息）
    static func plain(_ b: ExportBundle) -> String {
        markdown(b).replacingOccurrences(of: "## ", with: "").replacingOccurrences(of: "### ", with: "").replacingOccurrences(of: "# ", with: "")
    }

    /// screens：最後一節放畫面的位置標記（design §83.6），簡繁轉換之後才換成圖片
    static func html(_ b: ExportBundle, screens: Bool = false) -> String {
        let m = b.meeting
        let x = b.text
        func screenSection() -> String {
            guard screens, !b.screens.isEmpty else { return "" }
            return "<h2>\(x.screens)</h2>\n" + b.screens.enumerated().map { index, screen in
                "<h3><span class=\"time\">\(TimeFormat.string(screen.at ?? 0))</span></h3>\n<p class=\"screen\">\(ScreenExport.marker(index))</p>\n"
            }.joined()
        }
        var body = "<h1>\(HTML.escape(m.displayTitle))</h1>\n<p class=\"meta\">\(x.dateLine(m.meetingDate))"
        if !m.participantList.isEmpty {
            body += x.language.text(zh: "　", en: " · ", ja: "　") + "\(x.participants)\(x.colon)\(HTML.escape(m.participantList.joined(separator: x.listSeparator)))"
        }
        body += "</p>\n"
        guard let notes = b.notes, !notes.isEmpty else {
            let section = screenSection()
            return HTML.document(title: m.displayTitle, body: body + "<p>\(x.noNotes)</p>" + (section.isEmpty ? "" : "\n" + section), language: x.language)
        }
        func t(_ time: String) -> String { time.isEmpty ? "" : " <span class=\"time\">\(time)</span>" }
        func list(_ title: String, _ items: [MeetingNotes.Item]) {
            guard !items.isEmpty else { return }
            body += "<h2>\(HTML.escape(title))</h2>\n<ul>" + items.map { "<li>\(HTML.escape($0.text))\(t($0.time))</li>" }.joined() + "</ul>\n"
        }
        list(x.section("summary"), notes.summary)
        list(x.section("decisions"), notes.decisions)
        if !notes.actionItems.isEmpty {
            body += "<h2>\(x.section("actionItems"))</h2>\n<table><tr><th class=\"nowrap\">\(x.owner)</th><th>\(x.task)</th><th class=\"nowrap\">\(x.due)</th></tr>"
            body += notes.actionItems.map { "<tr><td class=\"nowrap\">\(HTML.escape($0.owner.isEmpty ? x.unassigned : $0.owner))</td><td>\(HTML.escape($0.task))\(t($0.time))</td><td class=\"nowrap\">\(HTML.escape($0.due.isEmpty ? "—" : $0.due))</td></tr>" }.joined()
            body += "</table>\n"
        }
        list(x.section("openQuestions"), notes.openQuestions)
        for custom in notes.custom { list(custom.title, custom.items) }
        if !notes.topics.isEmpty {
            body += "<h2>\(x.details)</h2>\n"
            for topic in notes.topics {
                body += "<h3><span class=\"time\">\(topic.start)</span> \(HTML.escape(topic.title))</h3>\n<ul>"
                    + topic.points.map { "<li>\(HTML.escape($0.text))\(t($0.time))</li>" }.joined() + "</ul>\n"
            }
        }
        if !notes.reviewItems.isEmpty {
            body += "<h2>\(x.review)</h2>\n<ul>" + notes.reviewItems.map { "<li><span class=\"time\">\($0.time)</span> \(HTML.escape($0.question))</li>" }.joined() + "</ul>\n"
        }
        return HTML.document(title: m.displayTitle, body: body + screenSection(), language: x.language)
    }

    private static func cell(_ text: String) -> String {
        text.isEmpty ? "—" : text.replacingOccurrences(of: "|", with: "\\|").replacingOccurrences(of: "\n", with: " ")
    }
}

// MARK: - HTML → PDF、docx、剪貼簿（design §10）

/// 中文會議用簡體時，匯出整份轉成簡體（R71.3、design §47.2）：標題、欄位名稱、預設的說話者名稱也一起轉
enum ExportScript {
    static func text(_ text: String, _ b: ExportBundle) -> String {
        AppSettings.script(text, for: b.meeting.meetingLanguage)
    }

    /// HTML 另外把語言標記、繁體中文的字型換成簡體的
    static func html(_ html: String, _ b: ExportBundle) -> String {
        guard AppSettings.simplifiedChinese(for: b.meeting.meetingLanguage) else { return html }
        var out = ChineseScript.toSimplified(html)
        for (from, to) in [("lang=\"zh-Hant\"", "lang=\"zh-Hans\""), ("PingFang TC", "PingFang SC"), ("Songti TC", "Songti SC")] {   // l10n-skip
            out = out.replacingOccurrences(of: from, with: to)
        }
        return out
    }
}

enum HTML {
    static func escape(_ s: String) -> String {
        s.replacingOccurrences(of: "&", with: "&amp;").replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;").replacingOccurrences(of: "\"", with: "&quot;")
    }

    /// 字型、lang 寫在語言檔（design §16.6、§18.5、§41.5）：英文用系統字和襯線標題，中文用蘋方和宋體，日文用ヒラギノ角ゴ和明朝
    static func document(title: String, body: String, language: MeetingLanguage = .zh) -> String {
        let fonts = language.profile.fonts
        let bodyFont = fonts.htmlMac.body, headingFont = fonts.htmlMac.heading
        return """
        <!doctype html><html lang="\(fonts.lang)"><head><meta charset="utf-8"><title>\(escape(title))</title><style>
        body { font-family: \(bodyFont); font-size: 12pt; line-height: 1.6; color: #1E2625; }
        h1, h2, h3 { font-family: \(headingFont); font-weight: 600; }
        h1 { font-size: 22pt; margin-bottom: 4pt; } h2 { font-size: 15pt; margin-top: 18pt; } h3 { font-size: 13pt; }
        .meta { color: #68726F; font-size: 10pt; }
        .time { color: #2D6A5D; font-size: 9.5pt; }
        table { border-collapse: collapse; width: 100%; } th, td { border-bottom: 1px solid #DCE1DE; padding: 4pt 6pt; text-align: left; vertical-align: top; }
        th { color: #68726F; font-weight: normal; font-size: 10pt; }
        .nowrap { white-space: nowrap; }  /* 負責人、期限不拆行，內容欄自己換行（中日文可以在任何字之間換行，表格會把短欄擠到一個字寬） */
        </style></head><body>\(body)</body></html>
        """
    }

    @MainActor
    static func attributed(_ html: String) throws -> NSAttributedString {
        guard let data = html.data(using: .utf8),
              let string = NSAttributedString(html: data, options: [.characterEncoding: String.Encoding.utf8.rawValue],
                                              documentAttributes: nil)
        else { throw ExportError.failed(String(localized: "無法產生文件")) }
        return fitShortColumns(string)
    }

    /// 表格欄寬：中日文可以在任何字之間換行，HTML 轉換時算的欄寬又是照它自己假設的版面寬度，排進 A4 等比例縮小後，
    /// 負責人、期限這種短欄會被擠成「小／田／切」「2026-1／0-15」。改成用百分比：內容最寬的那一欄自動換行，
    /// 其他欄是內容加內距佔 PDF 版面的比例（最多三成）
    private static func fitShortColumns(_ source: NSAttributedString) -> NSAttributedString {
        let string = NSMutableAttributedString(attributedString: source)
        let whole = NSRange(location: 0, length: string.length)
        var widths: [ObjectIdentifier: [Int: CGFloat]] = [:]
        string.enumerateAttribute(.paragraphStyle, in: whole) { value, range, _ in
            guard let block = (value as? NSParagraphStyle)?.textBlocks.last as? NSTextTableBlock else { return }
            // 量一行排開的寬度：去掉表格的段落樣式，不然會照儲存格的寬度排版
            let text = NSMutableAttributedString(attributedString: string.attributedSubstring(from: range))
            text.removeAttribute(.paragraphStyle, range: NSRange(location: 0, length: text.length))
            let extra = [NSTextBlock.Layer.padding, .border, .margin].reduce(CGFloat(0)) {
                $0 + block.width(for: $1, edge: .minX) + block.width(for: $1, edge: .maxX)
            }
            let width = text.boundingRect(with: NSSize(width: 10_000, height: 100), options: [.usesLineFragmentOrigin]).width + extra + 2
            let table = ObjectIdentifier(block.table)
            widths[table, default: [:]][block.startingColumn] = max(widths[table]?[block.startingColumn] ?? 0, width)
        }
        var percents: [ObjectIdentifier: [Int: CGFloat]] = [:]
        for (table, columns) in widths {
            guard let widest = columns.max(by: { $0.value < $1.value })?.key else { continue }
            var result = columns.filter { $0.key != widest }.mapValues { min(30, ceil($0 / pageWidth * 100)) }
            result[widest] = max(30, 100 - result.values.reduce(0, +))
            percents[table] = result
        }
        string.enumerateAttribute(.paragraphStyle, in: whole) { value, _, _ in
            guard let block = (value as? NSParagraphStyle)?.textBlocks.last as? NSTextTableBlock,
                  let percent = percents[ObjectIdentifier(block.table)]?[block.startingColumn] else { return }
            block.setValue(percent, type: .percentageValueType, for: .width)
        }
        return string
    }

    /// PDF 的版面寬度：A4 減掉左右邊界
    private static let pageWidth: CGFloat = 595 - 56 * 2

    /// 非同步讀 HTML（design §21.13）：轉換在 WebKit 裡做，主執行緒不用等。
    /// 2,086 段的逐字稿：同步轉換主執行緒卡 665 ms，非同步最長卡 102 ms；產生的 Word 檔逐位元組相同
    @MainActor
    static func attributedAsync(_ html: String) async throws -> NSAttributedString {
        let string: NSAttributedString = try await withCheckedThrowingContinuation { continuation in
            NSAttributedString.loadFromHTML(string: html) { string, _, error in
                if let string { continuation.resume(returning: string) }
                else { continuation.resume(throwing: error ?? ExportError.failed(String(localized: "無法產生文件"))) }
            }
        }
        return fitShortColumns(string)
    }

    /// Word：讀 HTML 用 WebKit 非同步做，調整欄寬、轉成 Word 檔在背景做（design §21.13）
    @MainActor
    static func docx(_ html: String) async throws -> Data {
        let string: NSAttributedString = try await withCheckedThrowingContinuation { continuation in
            NSAttributedString.loadFromHTML(string: html) { string, _, error in
                if let string { continuation.resume(returning: string) }
                else { continuation.resume(throwing: error ?? ExportError.failed(String(localized: "無法產生文件"))) }
            }
        }
        let copy = NSAttributedString(attributedString: string)
        return try await Task.detached(priority: .userInitiated) { try docxData(fitShortColumns(copy)) }.value
    }

    static func docxData(_ string: NSAttributedString) throws -> Data {
        try string.data(from: NSRange(location: 0, length: string.length),
                        documentAttributes: [.documentType: NSAttributedString.DocumentType.officeOpenXML])
    }

    /// 用 NSTextView 排版後印成 PDF（自動分頁，A4）
    @MainActor
    static func pdf(_ html: String, to url: URL) async throws {
        let string = try await attributedAsync(html)
        let info = NSPrintInfo()
        info.paperSize = NSSize(width: 595, height: 842)
        info.topMargin = 56; info.bottomMargin = 56; info.leftMargin = 56; info.rightMargin = 56
        info.horizontalPagination = .fit
        info.verticalPagination = .automatic
        info.isVerticallyCentered = false
        info.jobDisposition = .save
        info.dictionary()[NSPrintInfo.AttributeKey.jobSavingURL] = url
        let width = info.paperSize.width - info.leftMargin - info.rightMargin
        let view = NSTextView(frame: NSRect(x: 0, y: 0, width: width, height: 100))
        // 會議中的畫面（design §83.6）：HTML 讀進來的圖片是原本的像素大小，縮到版面寬度、不超過半頁高
        view.textStorage?.setAttributedString(fitImages(string, width: width, height: (info.paperSize.height - info.topMargin - info.bottomMargin) / 2))
        view.isVerticallyResizable = true
        view.sizeToFit()
        view.layoutManager?.ensureLayout(for: view.textContainer!)
        let used = view.layoutManager?.usedRect(for: view.textContainer!).height ?? 100
        view.frame.size.height = used + 20
        let operation = NSPrintOperation(view: view, printInfo: info)
        operation.showsPrintPanel = false
        operation.showsProgressPanel = false
        guard operation.run() else { throw ExportError.failed(String(localized: "PDF 產生失敗")) }
    }

    /// 圖片縮到 width × height 以內（等比例），換成新的附件（HTML 讀進來的附件不一定照 bounds 畫）
    static func fitImages(_ string: NSAttributedString, width: CGFloat, height: CGFloat) -> NSAttributedString {
        let out = NSMutableAttributedString(attributedString: string)
        out.enumerateAttribute(.attachment, in: NSRange(location: 0, length: out.length)) { value, range, _ in
            guard let attachment = value as? NSTextAttachment,
                  let image = attachment.image ?? attachment.fileWrapper?.regularFileContents.flatMap(NSImage.init(data:)),
                  let rep = image.representations.first, rep.pixelsWide > 0, rep.pixelsHigh > 0 else { return }
            let ratio = min(width / CGFloat(rep.pixelsWide), height / CGFloat(rep.pixelsHigh), 1)
            let fitted = NSTextAttachment()
            fitted.image = image
            fitted.bounds = CGRect(x: 0, y: 0, width: (CGFloat(rep.pixelsWide) * ratio).rounded(), height: (CGFloat(rep.pixelsHigh) * ratio).rounded())
            out.addAttribute(.attachment, value: fitted, range: range)
        }
        return out
    }

    /// 同時放純文字、HTML、RTF，貼到哪裡都有合適的格式（R7.3）
    @MainActor
    static func copy(plain: String, html: String) {
        let board = NSPasteboard.general
        board.clearContents()
        board.setString(plain, forType: .string)
        board.setString(html, forType: .html)
        if let rtf = try? attributed(html).rtf(from: NSRange(location: 0, length: (try? attributed(html).length) ?? 0)) {
            board.setData(rtf, forType: .rtf)
        }
    }
}

// MARK: - 先寫暫存檔、成功才換掉（R120.2）

/// 錄音、封包先寫到同一個資料夾的隱藏暫存檔，寫完才換掉目的地：取消、失敗時，存檔時選了取代的原本那份照樣在（design §94）
enum ExportFile {
    static func temporary(for url: URL) -> URL {
        url.deletingLastPathComponent()
            .appendingPathComponent(".\(url.deletingPathExtension().lastPathComponent)-\(UUID().uuidString.prefix(8)).\(url.pathExtension)")
    }

    static func replacing(_ url: URL, write: (URL) async throws -> Void) async throws {
        let temp = temporary(for: url)
        do {
            try await write(temp)
            try Task.checkCancellation()
            try finish(temp, to: url)
        } catch {
            try? FileManager.default.removeItem(at: temp)
            throw error
        }
    }

    static func replacing(_ url: URL, write: (URL) throws -> Void) throws {
        let temp = temporary(for: url)
        do {
            try write(temp)
            try finish(temp, to: url)
        } catch {
            try? FileManager.default.removeItem(at: temp)
            throw error
        }
    }

    private static func finish(_ temp: URL, to url: URL) throws {
        if FileManager.default.fileExists(atPath: url.path) {
            _ = try FileManager.default.replaceItemAt(url, withItemAt: temp)
        } else {
            try FileManager.default.moveItem(at: temp, to: url)
        }
    }
}

// MARK: - 錄音（R7.1）

enum AudioExporter {
    /// progress：完成的比例 0～1（R120、design §94）；同格式直接複製時不回報
    static func export(_ b: ExportBundle, format: String, to url: URL, progress: ((Double) -> Void)? = nil) async throws {
        guard b.meeting.hasAudio else { throw ExportError.noAudio }
        let source = b.meeting.audioURL
        try Task.checkCancellation()
        // 「麥克風＋電腦聲音」的錄音（design §49.1、R73.2）：m4a 兩個聲道混在一起、wav 混成單聲道，原檔是同一種格式也要重新轉
        let both = b.meeting.channels == "both"
        let asset = AVURLAsset.precise(source)
        let mix = format == "m4a" && both ? await ChannelMix.audioMix(for: asset) : nil
        try await ExportFile.replacing(url) { url in
            if format == source.pathExtension.lowercased() && !both {
                try FileManager.default.copyItem(at: source, to: url)
            } else if format == "m4a" {
                guard let session = AVAssetExportSession(asset: asset, presetName: AVAssetExportPresetAppleM4A)
                else { throw ExportError.failed(String(localized: "無法建立轉檔")) }
                session.audioMix = mix
                // 進度跟轉檔同時跑（design §94）；轉檔本身會跟著 Task 取消
                let watcher = progress.map { report in
                    Task {
                        for await state in session.states(updateInterval: 0.2) {
                            if case .exporting(let p) = state { report(p.fractionCompleted) }
                        }
                    }
                }
                defer { watcher?.cancel() }
                try await session.export(to: url, as: .m4a)
                progress?(1)
            } else {
                // wav：解碼成 16 kHz 單聲道（轉錄用的格式，音質足夠聽清楚人聲）
                // 進度：解碼 0～70%、寫檔 70～100%（design §94）
                let samples = try await AudioDecoder.decode(source, progress: progress.map { p in { p($0 * 0.7) } })
                try AudioDecoder.writeWAV(samples, to: url, progress: progress.map { p in { p(0.7 + $0 * 0.3) } })
                progress?(1)
            }
        }
    }
}
