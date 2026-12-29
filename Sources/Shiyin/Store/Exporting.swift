import AppKit
import Foundation
import GRDB
import os

/// 匯出、複製（R7；AppModel 照功能分檔，2026-12-01）
extension AppModel {
    // MARK: 匯出（R7）

    /// meetingId：從「分享…」來的帶著那一場（右鍵分享的不一定是正在看的那一場）；沒給是正在看的
    func openExportSheet(_ meetingId: Int64? = nil) {
        exportMeetingId = meetingId ?? selection
        showExportSheet = true
    }

    /// 依會議 id 從資料庫讀要匯出的資料；會議已經被永久刪除時丟出錯誤（design §20.9）
    func exportBundle(meetingId: Int64) throws -> ExportBundle {
        guard let meeting = try db.meeting(meetingId) else { throw ExportError.meetingGone }
        return ExportBundle(meeting: meeting, segments: try db.segments(meetingId),
                            speakers: Dictionary(uniqueKeysWithValues: try db.speakers(meetingId).map { ($0.idx, $0.name) }),
                            bookmarks: try db.bookmarks(meetingId), notes: meeting.decodedNotes, documents: try db.documents(meetingId),
                            screens: try db.screens(meetingId), folderName: folderName(meeting.folderId), folderPath: folderTree.path(meeting.folderId))
    }

    /// 分享、匯出用的（design §117.4）：別台剪過、新的錄音還沒下載好時，這台的還是沒剪過的那一份，不帶，不然剪掉的內容會跟著出去
    func outgoingBundle(meetingId: Int64) throws -> ExportBundle {
        var bundle = try exportBundle(meetingId: meetingId)
        if bundle.meeting.hasAudio, audioOutdated(meetingId) { bundle.meeting.audioFile = "" }
        return bundle
    }

    func exportBundle() -> ExportBundle? {
        guard let d = detail else { return nil }
        return ExportBundle(meeting: d.meeting, segments: d.segments, speakers: d.speakers, bookmarks: d.bookmarks, notes: d.notes,
                            documents: d.documents, screens: d.screens, folderName: folderName(d.meeting.folderId), folderPath: folderTree.path(d.meeting.folderId))
    }

    /// 寫出檔案。
    /// progress：完成的比例（R120、design §94），只有錄音、封包會回報，在背景的執行緒呼叫。
    /// 取消（Task.cancel）時刪掉寫到一半的檔案（md 連同旁邊的畫面資料夾），丟 CancellationError
    /// translations：逐字稿附上翻譯（R132.10，原文 → 譯文）；nil 時輸出不變
    func export(_ item: ExportItem, format: String, times: Bool, speakers: Bool, meetingId: Int64, to url: URL,
                translations: [String: String]? = nil, progress: (@Sendable (Double) -> Void)? = nil) async throws {
        let b = try outgoingBundle(meetingId: meetingId)
        let before = ExportFileStamp(url)
        do {
            try await exportItem(item, b, format: format, times: times, speakers: speakers, translations: translations, to: url,
                                 progress: progress)
            try Task.checkCancellation()
        } catch {
            if error is CancellationError || Task.isCancelled {
                // 這次寫的才刪：存檔時選了取代的原本那份還沒被換掉就留著，連同它旁邊的畫面資料夾（圖片的檔名跟這次的一樣）
                if ExportFileStamp(url) != before {
                    try? FileManager.default.removeItem(at: url)
                    if format == "md" && (item == .notes || item == .transcript) {
                        ScreenExport.removeFolder(b.screens, next: url, language: b.meeting.meetingLanguage)
                    }
                }
                throw CancellationError()
            }
            throw error
        }
    }

    private func exportItem(_ item: ExportItem, _ b: ExportBundle, format: String, times: Bool, speakers: Bool,
                            translations: [String: String]?, to url: URL, progress: (@Sendable (Double) -> Void)?) async throws {
        // 匯出浮水印（R142.4、design §114.4）：公司沒打開時是 nil，檔案跟原本一字不差
        let mark = ["pdf", "docx"].contains(format) ? CompanyPolicy.watermark() : nil
        switch item {
        case .notes:
            // 會議中的畫面（design §83.6）：最後一節；沒有畫面時跟以前一字不差
            switch format {
            case "pdf":
                try await HTML.pdf(ScreenExport.inlineImages(ExportScript.html(NotesExporter.html(b, screens: true), b), b.screens), to: url)
                if let mark { try PDFWatermark.apply(url, mark: mark) }
            case "docx":
                let data = try await Self.docxWithScreens(ExportScript.html(NotesExporter.html(b, screens: true), b), b.screens)
                try (mark.map { try DocxWatermark.apply(data, mark: $0) } ?? data).write(to: url)
            default:
                let folder = ScreenExport.folderName(for: url, language: b.meeting.meetingLanguage)
                try ExportScript.text(NotesExporter.markdown(b, screenFolder: folder), b).write(to: url, atomically: true, encoding: .utf8)
                try ScreenExport.writeFolder(b.screens, next: url, language: b.meeting.meetingLanguage)
            }
        case .mindMap:
            // 心智圖（design §42.4）：段落名稱跟著會議語言，同其他匯出
            guard let layout = MindMapExport.layout(b) else { throw ExportError.noNotes }
            let language = b.meeting.meetingLanguage
            switch format {
            case "svg": try MindMap.svg(layout, language: language).write(to: url, atomically: true, encoding: .utf8)
            case "pdf": try MindMapExport.pdf(layout, language: language, to: url)
            default:
                guard let data = MindMapExport.png(layout, language: language) else { throw ExportError.noNotes }
                try data.write(to: url)
            }
        case .transcript:
            if format == "docx" {
                let data = try await Self.docxWithScreens(ExportScript.html(TranscriptExporter.html(b, times: times, speakers: speakers, screens: true,
                                                                                                    translations: translations), b), b.screens)
                try (mark.map { try DocxWatermark.apply(data, mark: $0) } ?? data).write(to: url)
            } else {
                // 文字格式、封包在背景寫，長會議不卡住畫面（design §21.13）；Word、PDF 用非同步的 HTML 轉換。
                // md 在時間點插畫面、圖片放旁邊的資料夾（design §83.6）；txt、srt、vtt 不放
                let folder = format == "md" ? ScreenExport.folderName(for: url, language: b.meeting.meetingLanguage) : nil
                try await Task.detached(priority: .userInitiated) {
                    try ExportScript.text(TranscriptExporter.text(b, format: format, times: times, speakers: speakers, screenFolder: folder,
                                                                  translations: translations), b)
                        .write(to: url, atomically: true, encoding: .utf8)
                    if folder != nil { try ScreenExport.writeFolder(b.screens, next: url, language: b.meeting.meetingLanguage) }
                }.value
            }
        case .audio:
            try await AudioExporter.export(b, format: format, to: url, progress: progress)
        case .package:
            // 在背景的 Task 裡做：外面取消時把取消傳進去（ditto 會被停掉）
            let work = Task.detached(priority: .userInitiated) { try MeetingPackage.export(b, to: url, progress: progress) }
            try await withTaskCancellationHandler { try await work.value } onCancel: { work.cancel() }
        }
    }

    /// 檔案的修改時間和大小：匯出取消時分得出是不是這次寫的（R120.2）
    private struct ExportFileStamp: Equatable {
        let date: Date?
        let size: Int64?
        init?(_ url: URL) {
            guard let attributes = try? FileManager.default.attributesOfItem(atPath: url.path) else { return nil }
            date = attributes[.modificationDate] as? Date
            size = (attributes[.size] as? NSNumber)?.int64Value
        }
    }

    /// Word：照常轉，有畫面時再把位置標記換成圖片（DocxImages，design §83.6）
    private static func docxWithScreens(_ html: String, _ screens: [MeetingDocument]) async throws -> Data {
        let data = try await HTML.docx(html)
        guard !screens.isEmpty else { return data }
        let markers = screens.indices.map(ScreenExport.marker)
        return try await Task.detached(priority: .userInitiated) {
            try DocxImages.embed(data, markers: markers, images: screens.map { (try? Data(contentsOf: $0.fileURL)) ?? Data() })
        }.value
    }

    func suggestedFilename(_ item: ExportItem, format: String, meeting: Meeting?) -> String {
        guard let m = meeting else { return String(localized: "會議.\(format)") }
        let base = "\(m.meetingDate) \(m.displayTitle)".replacingOccurrences(of: "/", with: "／").replacingOccurrences(of: ":", with: "：")  // l10n-skip
        switch item {
        case .transcript: return String(localized: "\(base)（逐字稿）.\(format)")
        case .mindMap: return String(localized: "\(base)（心智圖）.\(format)")
        case .audio: return "\(base).\(format)"
        default: return "\(base).\(format)"
        }
    }

    enum ExportError: LocalizedError {
        case meetingGone, noNotes
        var errorDescription: String? {
            switch self {
            case .meetingGone: return String(localized: "這場會議已經被刪除，沒辦法匯出")
            case .noNotes: return String(localized: "這場會議還沒有會議紀錄，畫不出心智圖")
            }
        }
    }

    enum CopyStyle { case plain, markdown, rich }

    func copyNotes(_ style: CopyStyle) {
        guard let b = exportBundle() else { return }
        guard b.notes != nil else {
            noticeMessage = String(localized: "還沒有會議紀錄可以複製")
            return
        }
        switch style {
        case .plain:
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(ExportScript.text(NotesExporter.plain(b), b), forType: .string)
        case .markdown:
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(ExportScript.text(NotesExporter.markdown(b), b), forType: .string)
        case .rich:
            HTML.copy(plain: ExportScript.text(NotesExporter.plain(b), b), html: ExportScript.html(NotesExporter.html(b), b))
        }
        noticeMessage = String(localized: "已複製會議紀錄")
    }

    /// 複製心智圖（design §42.4）：PNG 放進剪貼簿，貼到聊天軟體、簡報
    func copyMindMap() {
        guard let b = exportBundle() else { return }
        guard let layout = MindMapExport.layout(b), let png = MindMapExport.png(layout, language: b.meeting.meetingLanguage) else {
            noticeMessage = String(localized: "還沒有會議紀錄可以畫成心智圖")
            return
        }
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setData(png, forType: .png)
        noticeMessage = String(localized: "已複製心智圖")
    }
}
