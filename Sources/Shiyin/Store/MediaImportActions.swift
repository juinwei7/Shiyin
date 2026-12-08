import Foundation

/// 從網址匯入影片、音檔（R156、design §131.5）
extension AppModel {
    /// 「從網址匯入」的預覽按了「匯入」：建好這場會議（還沒有錄音）、排下載工作，選到它
    func importMedia(_ link: MediaLink, info: MediaInfo, templateId: String, language: MeetingLanguage) {
        guard AppSettings.mediaImportConsented else { return }
        let payload = MediaImport.Payload(url: link.url.absoluteString, direct: link.isDirect)
        var created: Int64?
        guard perform(.all, {
            let title = info.title.trimmingCharacters(in: .whitespacesAndNewlines)
            let meeting = try db.insertMeeting(Meeting(
                title: title, titleLocked: !title.isEmpty, meetingDate: info.uploadDate ?? DateText.string(Date()),
                sourceFilename: title, templateId: templateId, source: "url", sourceUrl: link.url.absoluteString,
                folderId: currentFolder, language: language.rawValue), audioExtension: nil)
            try db.enqueue(meeting.id!, kind: .download, payload: String(decoding: try JSONEncoder().encode(payload), as: UTF8.self))
            created = meeting.id
        }) else { return }
        log.info("media import from \(info.site, privacy: .public)")
        runner.wake()
        showTrash = false
        selection = created
    }
}
