import Foundation
import GRDB

/// 分享會議（AppDatabase 照功能分檔，2026-12-01）
extension AppDatabase {
    // MARK: 分享會議（design §99.3、R125）：名單、連結、期限以伺服器為準，這裡只記「這場分享過」

    func recordShare(_ meetingId: Int64, server: String, shareId: String) throws {
        try pool.write { db in
            try db.execute(sql: "INSERT OR REPLACE INTO meeting_shares (meeting_id, server, share_id, created_at) VALUES (?, ?, ?, ?)",
                           arguments: [meetingId, server, shareId, Clock.now()])
        }
    }

    /// 這場在這台伺服器分享過的（新的在前）
    func shareIds(_ meetingId: Int64, server: String) throws -> [String] {
        try pool.read { db in
            try String.fetchAll(db, sql: "SELECT share_id FROM meeting_shares WHERE meeting_id = ? AND server = ? ORDER BY created_at DESC, rowid DESC",
                                arguments: [meetingId, server])
        }
    }

    func forgetShare(server: String, shareId: String) throws {
        try pool.write { db in try db.execute(sql: "DELETE FROM meeting_shares WHERE server = ? AND share_id = ?", arguments: [server, shareId]) }
    }

    /// 匯入的分享是誰分享的（顯示用）
    /// 從這個分享匯入、還不在垃圾桶裡的會議（再匯入時問要不要取代，R125.5）
    func meetingsFromShare(_ shareId: String) throws -> [Int64] {
        try pool.read { db in
            try Int64.fetchAll(db, sql: "SELECT id FROM meetings WHERE shared_id = ? AND deleted_at IS NULL ORDER BY id", arguments: [shareId])
        }
    }
}
