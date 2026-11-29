import Foundation

/// 用郵件分享匯出的檔案時預先填好的標題和內文（R134、design §108）：介面語言
enum ShareMailText {
    /// 官網（R134.4）：英文介面連到英文版
    static var website: String {
        MeetingLanguage.interface == .en ? "https://shiyin.weibuilds.com/en/" : "https://shiyin.weibuilds.com/"  // l10n-skip
    }

    /// 「<會議名稱>（<日期>）」
    static func subject(meeting: Meeting) -> String {
        String(localized: "\(meeting.displayTitle)（\(meeting.meetingDate)）")
    }

    static func body(item: ExportItem, meeting: Meeting) -> String {
        let title = meeting.displayTitle, date = meeting.meetingDate
        switch item {
        case .package:
            let contents = meeting.hasAudio ? String(localized: "會議紀錄、逐字稿和錄音") : String(localized: "會議紀錄和逐字稿")
            return String(localized: "附件是「\(title)」（\(date)）的拾音會議檔。裝了拾音的話直接打開，\(contents)都會匯入。")
                + "\n\n" + String(localized: "還沒有拾音：\(website)")
        case .notes:
            let intro = String(localized: "附件是「\(title)」（\(date)）的會議紀錄。")
            let summary = (meeting.decodedNotes?.summary ?? []).map(\.text).filter { !$0.isEmpty }
            guard !summary.isEmpty else { return intro }
            return intro + "\n\n" + String(localized: "摘要：") + "\n" + summary.map { "・" + $0 }.joined(separator: "\n")  // l10n-skip
        case .mindMap:
            return String(localized: "附件是「\(title)」（\(date)）的心智圖。")
        case .transcript:
            return String(localized: "附件是「\(title)」（\(date)）的逐字稿。")
        case .audio:
            return String(localized: "附件是「\(title)」（\(date)）的錄音。")
        }
    }
}
