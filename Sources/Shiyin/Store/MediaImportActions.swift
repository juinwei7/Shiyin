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
                // 直接的連結標題是檔名：同匯入錄音不鎖，整理後換成整理工具給的標題（5.8.0 發版前的 code review）
                title: title, titleLocked: !title.isEmpty && !link.isDirect, meetingDate: info.uploadDate ?? DateText.string(Date()),
                sourceFilename: title, templateId: templateId, source: "url", sourceUrl: link.url.absoluteString,
                folderId: currentFolder, language: language.rawValue, languageSource: LanguageSource.choice(language).rawValue), audioExtension: nil)
            do {
                try db.enqueue(meeting.id!, kind: .download, payload: String(decoding: try JSONEncoder().encode(payload), as: UTF8.self))
            } catch {
                // 排不進下載工作：收掉這場空的會議，不然側欄留一場沒有錄音、也不能重新下載的（同匯入錄音，design §20.6）
                try? db.deleteMeeting(meeting.id!)
                throw error
            }
            created = meeting.id
        }) else { return }
        log.info("media import from \(info.site, privacy: .public)")
        runner.wake()
        showTrash = false
        selection = created
    }

    /// 撤回同意後按「重新下載」（R156.3）：彈窗重新同意、預覽，按「匯入」重新下載原本那一場，範本、語言照彈窗選的
    /// （彈窗一開始是這場原本的）；網址改過的話來源也跟著改
    func retryDownload(_ meetingId: Int64, link: MediaLink, templateId: String, language: MeetingLanguage) {
        guard AppSettings.mediaImportConsented else { return }
        let payload = MediaImport.Payload(url: link.url.absoluteString, direct: link.isDirect)
        guard perform(.all, {
            try db.setTemplate(meetingId, templateId: templateId)
            // 對話框一開始是這場原本的語言：沒改就不動（照舊可以整場確認語言），改了是使用者選的
            if try db.meeting(meetingId)?.meetingLanguage != language { try db.setLanguage(meetingId, language, source: .manual) }
            try db.setSourceUrl(meetingId, link.url.absoluteString)
            try db.enqueue(meetingId, kind: .download, payload: String(decoding: try JSONEncoder().encode(payload), as: UTF8.self))
        }) else { return }
        runner.wake()
    }

    /// 撤回同意（R156.3）：排著的、下載中的下載都取消，之後要「重新下載」再同意一次
    func withdrawMediaImportConsent() {
        AppSettings.setMediaImportConsent(false)
        let meetings = Set(((try? db.activeJobs()) ?? []).filter { $0.kind == .download }.map(\.meetingId))
        meetings.forEach { runner.cancel(meetingId: $0) }
        log.info("media import consent withdrawn, \(meetings.count) downloads cancelled")
    }
}
