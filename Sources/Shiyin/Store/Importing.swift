import AppKit
import Foundation
import GRDB
import os

/// 匯入：錄音檔、封包、逐字稿、Markdown 筆記（R3；AppModel 照功能分檔，2026-12-01）
extension AppModel {
    // MARK: 匯入（R3）

    /// 拖進主視窗（R3.1、R156.12）：有檔案照舊匯入；只有網址（瀏覽器的網址列、頁面上的連結、shiyin://share）時打開「從網址匯入」、帶好網址
    func handleDrop(_ urls: [URL]) {
        let files = urls.filter(\.isFileURL)
        if !files.isEmpty { requestImport(files); return }
        if let link = urls.first(where: { ["http", "https", "shiyin"].contains($0.scheme?.lowercased() ?? "") }) {
            showLinkImport(link.absoluteString)
        }
    }

    func requestImport(_ urls: [URL]) {
        // 文件加到選取中的會議（R61.1、R61.3）；其他照舊匯入
        let documents = urls.filter(DocumentReader.isDroppedDocument)
        if !documents.isEmpty { addDroppedDocuments(documents) }
        let urls = urls.filter { !DocumentReader.isDroppedDocument($0) }
        guard !urls.isEmpty else { return }
        let packages = urls.filter { $0.pathExtension.lowercased() == "shiyin" }
        let transcripts = urls.filter { ["srt", "vtt", "txt"].contains($0.pathExtension.lowercased()) }
        let markdown = urls.filter { ["md", "markdown"].contains($0.pathExtension.lowercased()) }
        packages.forEach(importPackage)
        transcripts.forEach { importTranscript($0) }
        if !markdown.isEmpty { importMarkdownNotes(markdown) }
        let media = urls.filter(Self.isMedia)
        guard !media.isEmpty else {
            if packages.isEmpty && transcripts.isEmpty && markdown.isEmpty { errorMessage = String(localized: "只能匯入錄音、影片、逐字稿（srt、vtt、txt）、Markdown 或 .shiyin 檔") }
            return
        }
        pendingImport = media
        showImportSheet = true
    }

    func confirmImport(_ options: ImportOptions) {
        let urls = pendingImport
        pendingImport = []
        showImportSheet = false
        var options = options
        if let folder = pendingImportFolder, options.folderId == nil { options.folderId = folder }
        pendingImportFolder = nil
        importFiles(urls, options: urls.count == 1 ? options : ImportOptions(participants: options.participants, templateId: options.templateId,
                                                                              folderId: options.folderId, language: options.language,
                                                                              minSpeakers: options.minSpeakers))
    }

    /// 從 Dock 或 Finder 匯入：不跳對話框，直接用預設值
    func importDirectly(_ urls: [URL]) {
        let other = urls.filter { !Self.isMedia($0) }
        if !other.isEmpty { requestImport(other) }
        importFiles(urls.filter(Self.isMedia), options: ImportOptions())
        openMainWindow?()
    }

    /// 複製檔案在背景做，大檔案（或從外接硬碟複製）時不卡住畫面（design §21.13、R20.4）
    private func importFiles(_ urls: [URL], options: ImportOptions) {
        guard !urls.isEmpty else { return }
        var options = options
        if options.folderId == nil { options.folderId = currentFolder }
        let db = db
        importingCount += urls.count
        Task {
            var last: Meeting?
            var failures: [String] = []
            for url in urls {
                do {
                    last = try await Task.detached(priority: .userInitiated) { [options] in
                        try Importer.importFile(url, options: options, db: db)
                    }.value
                    runner.wake()
                    reload()
                } catch { failures.append(error.localizedDescription) }
                importingCount -= 1
            }
            if !failures.isEmpty { errorMessage = failures.joined(separator: "\n") }
            if let last { showTrash = false; selection = last.id }
        }
    }

    static func isMedia(_ url: URL) -> Bool {
        guard let type = (try? url.resourceValues(forKeys: [.contentTypeKey]))?.contentType else {
            return MediaLink.directExtensions.contains(url.pathExtension.lowercased())
        }
        return Importer.contentTypes.contains { type.conforms(to: $0) }
    }

    // MARK: 匯入其他格式（R3.3～R3.5）

    /// 解開封包、複製錄音在背景做（design §21.13、R20.4）
    func importPackage(_ url: URL) {
        let (db, folder) = (db, currentFolder)
        importingCount += 1
        Task {
            defer { importingCount -= 1 }
            do {
                let meeting = try await Task.detached(priority: .userInitiated) {
                    try MeetingPackage.importPackage(url, db: db, folder: folder)
                }.value
                reload()
                showTrash = false
                selection = meeting.id
                noticeMessage = String(localized: "已匯入「\(meeting.displayTitle)」")
            } catch {
                errorMessage = error.localizedDescription
            }
        }
    }

    func importTranscript(_ url: URL) {
        let accessing = url.startAccessingSecurityScopedResource()
        defer { if accessing { url.stopAccessingSecurityScopedResource() } }
        guard let text = (try? String(contentsOf: url, encoding: .utf8)) ?? (try? String(contentsOf: url, encoding: .utf16)) else {
            errorMessage = String(localized: "讀不到「\(url.lastPathComponent)」")
            return
        }
        let parsed = TranscriptImporter.parse(text, ext: url.pathExtension.lowercased())
        guard !parsed.segments.isEmpty else {
            errorMessage = String(localized: "「\(url.lastPathComponent)」裡沒有可以用的逐字稿內容")
            return
        }
        do {
            let meeting = try db.insertMeeting(Meeting(
                meetingDate: Importer.inferDate(filename: url.lastPathComponent, modified: Importer.modificationDate(url)),
                sourceFilename: url.lastPathComponent, templateId: AppSettings.defaultTemplate, source: "transcript",
                folderId: currentFolder, language: AppSettings.defaultMeetingLanguage.rawValue),
                audioExtension: nil)
            let id = meeting.id!
            try db.saveTranscript(id, segments: parsed.segments.enumerated().map { i, s in
                Segment(meetingId: id, seq: i, start: s.start, end: s.end, text: s.text, lowConfidence: false, speaker: nil, kind: "final")
            }, duration: Int(parsed.segments.last?.end ?? 0), speakerCount: 0)
            if AppSettings.autoSummarize && AppSettings.summarizerReady { try db.enqueue(id, kind: .summarize) }
            runner.wake()
            reload()
            showTrash = false
            selection = id
        } catch {
            errorMessage = error.localizedDescription
        }
    }

    /// Markdown 當成使用者筆記：有選會議就加到那場，沒有就建一場新的（R3.5）
    func importMarkdownNotes(_ urls: [URL]) {
        for url in urls {
            let accessing = url.startAccessingSecurityScopedResource()
            defer { if accessing { url.stopAccessingSecurityScopedResource() } }
            guard let text = try? String(contentsOf: url, encoding: .utf8) else { continue }
            if let id = selection, let meeting = try? db.meeting(id) {
                let merged = meeting.userNotes.isEmpty ? text : meeting.userNotes + "\n\n" + text
                perform { try db.updateUserNotes(id, merged) }
                tab = .transcript
                userNotesExpanded = true
            } else if let meeting = try? db.insertMeeting(Meeting(
                meetingDate: DateText.string(Date()), sourceFilename: url.lastPathComponent, userNotes: text, source: "transcript",
                folderId: currentFolder, language: AppSettings.defaultMeetingLanguage.rawValue),
                audioExtension: nil) {
                perform { try db.updateUserNotes(meeting.id!, text) }
                selection = meeting.id
                tab = .transcript
                userNotesExpanded = true
            }
        }
    }
}
