import Foundation
import GRDB

/// 照公司伺服器的設定做（R142、design §114）：公司規定的文字、員工端的資料保留、匯出浮水印的文字。
/// 只看登入公司伺服器的帳號（拾音雲端、沒登入時什麼都不做）
enum CompanyPolicy {
    /// 現在套用的帳號：公司的伺服器才算
    @MainActor static var account: EnterpriseServer.Account? {
        guard let account = EnterpriseServer.shared.account, account.cloud != true else { return nil }
        return account
    }

    /// 帳號頁「公司規定」的每一條（R142.3）
    static func lines(_ account: EnterpriseServer.Account) -> [String] {
        guard account.cloud != true else { return [] }
        var lines: [String] = []
        if let days = account.deviceRetention?.audioDays, days > 0 {
            lines.append(String(localized: "錄音保留 \(days) 天，之後自動刪除錄音檔"))
        }
        if let days = account.deviceRetention?.meetingDays, days > 0 {
            lines.append(String(localized: "會議保留 \(days) 天，之後移到垃圾桶"))
        }
        if account.watermark != nil { lines.append(String(localized: "匯出的 PDF、Word 會加上浮水印")) }
        return lines
    }

    // MARK: 員工端的資料保留（R142.2、design §114.3）

    /// 會議的日期（當天的 0 點）；沒有日期的用建立的時間
    static func date(_ meeting: Meeting) -> Date? { DateText.date(meeting.meetingDate) ?? ISO8601DateFormatter().date(from: meeting.createdAt) }

    /// 會議日期超過 days 天了沒（會議日期 + days 天 ≤ now）
    static func older(_ meeting: Meeting, than days: Int, now: Date) -> Bool {
        guard let date = date(meeting) else { return false }
        return date.addingTimeInterval(Double(days) * 86_400) <= now
    }

    /// 錄音還剩幾天會被刪（0 是今天）；沒有規定、沒有錄音是 nil
    static func audioDaysLeft(_ meeting: Meeting, policy: EnterpriseServer.DeviceRetention?, now: Date = Date()) -> Int? {
        guard let days = policy?.audioDays, days > 0, !meeting.audioFile.isEmpty, let date = date(meeting) else { return nil }
        let deadline = date.addingTimeInterval(Double(days) * 86_400)
        return max(0, Int((deadline.timeIntervalSince(now) / 86_400).rounded(.up)))
    }

    struct RetentionResult: Equatable {
        var audioRemoved: [Int64] = []
        var trashed: [Int64] = []
    }

    /// 照天數處理：超過 audioDays 的刪錄音檔（逐字稿、紀錄留著；編輯前的快照有錄音，一起刪），超過 meetingDays 的移到垃圾桶。
    /// skip：錄音中、正在編輯的會議；有轉錄或整理工作還沒完成的也跳過
    static func applyRetention(db: AppDatabase, policy: EnterpriseServer.DeviceRetention, skip: Set<Int64>, now: Date = Date()) throws -> RetentionResult {
        var result = RetentionResult()
        let busy = skip.union(try db.meetingsWithPendingJobs())
        let meetings = try db.meetingsNotTrashed()
        if let days = policy.meetingDays, days > 0 {
            for meeting in meetings where older(meeting, than: days, now: now) {
                // 還沒錄完的會議不動
                guard let id = meeting.id, !busy.contains(id), !meeting.isUnfinishedRecording else { continue }
                try db.setTrashed(id, true)
                result.trashed.append(id)
            }
        }
        // 錄音的規則也管垃圾桶裡的會議：不然移到垃圾桶的錄音還會多留 30 天
        if let days = policy.audioDays, days > 0 {
            for meeting in try db.meetingsIncludingTrash() where older(meeting, than: days, now: now) {
                guard let id = meeting.id, !busy.contains(id) else { continue }
                // 錄音只留在雲端的（§127）這台沒有現在的錄音，編輯前的那份還在，一樣要刪
                let edit = try db.editRecord(id)
                guard !meeting.audioFile.isEmpty || edit?.audioFile.isEmpty == false else { continue }
                if !meeting.audioFile.isEmpty { try? FileManager.default.removeItem(at: meeting.audioURL) }
                if let edit {
                    if !edit.audioFile.isEmpty { try? FileManager.default.removeItem(at: Paths.audioDir.appendingPathComponent(edit.audioFile)) }
                    try db.deleteEditRecord(id)
                }
                try db.clearAudio(id)
                result.audioRemoved.append(id)
            }
        }
        return result
    }

    // MARK: 匯出浮水印（R142.4、design §114.4）

    /// 浮水印的字：範本換成公司名稱、自己的名字、信箱、匯出時間（本機時區）
    static func watermarkText(_ template: String, company: String, name: String, email: String, date: Date = Date()) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HH:mm"
        return template.replacingOccurrences(of: "{company}", with: company)
            .replacingOccurrences(of: "{name}", with: name.isEmpty ? email : name)
            .replacingOccurrences(of: "{email}", with: email)
            .replacingOccurrences(of: "{time}", with: formatter.string(from: date))
    }

    /// 這次匯出要加的浮水印（公司打開時）；沒有是 nil
    struct Mark: Equatable {
        var text: String
        var diagonal: Bool
    }

    @MainActor static func watermark(date: Date = Date()) -> Mark? {
        guard let account, let mark = account.watermark else { return nil }
        return Mark(text: watermarkText(mark.text, company: account.companyName, name: account.name, email: account.email, date: date),
                    diagonal: mark.diagonal != false)
    }
}

extension AppDatabase {
    /// 有轉錄、整理工作還沒完成的會議（資料保留不動它們）
    func meetingsWithPendingJobs() throws -> Set<Int64> {
        try pool.read { db in Set(try Int64.fetchAll(db, sql: "SELECT DISTINCT meeting_id FROM jobs WHERE status IN ('queued', 'running')")) }
    }

    /// 不在垃圾桶裡的會議
    func meetingsNotTrashed() throws -> [Meeting] {
        try pool.read { db in try Meeting.filter(Column("deleted_at") == nil).fetchAll(db) }
    }

    func meetingsIncludingTrash() throws -> [Meeting] {
        try pool.read { db in try Meeting.fetchAll(db) }
    }

    #if DEBUG
    func debugSetMeetingDate(_ id: Int64, _ date: String) throws {
        try pool.write { db in try db.execute(sql: "UPDATE meetings SET meeting_date = ? WHERE id = ?", arguments: [date, id]) }
    }
    #endif

    /// 錄音檔刪掉之後：會議變成沒有錄音（同匯入純文字的會議，沒有播放器）
    /// 長度沒寫到的（以前復原的錄音、一直沒轉錄成功）補 0：不然看起來跟錄到一半的空會議一樣，下次啟動會整場刪掉（design §20.6）
    func clearAudio(_ id: Int64) throws {
        try pool.write { db in try db.execute(sql: "UPDATE meetings SET audio_file = '', duration_seconds = COALESCE(duration_seconds, 0) WHERE id = ?", arguments: [id]) }
    }
}
