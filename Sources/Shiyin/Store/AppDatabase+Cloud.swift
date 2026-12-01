import Foundation
import GRDB

/// 雲端紀錄的本機資料（design §117.2、R144）：哪場存到哪個帳號、雲端的 id 和版本、要不要上傳（trigger 標的 cloud_dirty）、衝突、錄音
extension AppDatabase {
    struct CloudState: Equatable {
        var account: String
        var enabledAt: String?
        var cursor: String?
        var foldersRevision: Int
        var foldersSynced: String?
        var enabled: Bool { enabledAt != nil }
    }

    /// 一場會議的同步狀態
    struct CloudMeeting: Equatable {
        var id: Int64
        var account: String?
        var cloudId: String?
        var revision: Int?
        /// 0 已同步、1 改過要上傳、2 上傳中
        var dirty: Int
        /// 衝突時雲端的版本（雲端刪掉了是 -1）
        var conflict: Int?
        var audioSha: String?
        var audioLocal: String?

        var synced: Bool { account.map { !$0.isEmpty } == true && revision != nil }
        var audioPending: Bool { audioLocal == AppDatabase.cloudAudioPending }
    }

    nonisolated static let cloudAudioPending = "pending"

    nonisolated private static func cloudMeeting(_ row: Row) -> CloudMeeting {
        CloudMeeting(id: row["id"], account: row["cloud_account"], cloudId: row["cloud_id"], revision: row["cloud_revision"],
                     dirty: row["cloud_dirty"], conflict: row["cloud_conflict"], audioSha: row["cloud_audio_sha"], audioLocal: row["cloud_audio_local"])
    }

    private static let cloudColumns = "id, cloud_account, cloud_id, cloud_revision, cloud_dirty, cloud_conflict, cloud_audio_sha, cloud_audio_local"

    // MARK: 帳號的狀態

    func cloudState(_ account: String) throws -> CloudState? {
        try pool.read { db in
            try Row.fetchOne(db, sql: "SELECT * FROM cloud_state WHERE account = ?", arguments: [account]).map {
                CloudState(account: $0["account"], enabledAt: $0["enabled_at"], cursor: $0["cursor"],
                           foldersRevision: $0["folders_revision"], foldersSynced: $0["folders_synced"])
            }
        }
    }

    /// 打開（R144.1）：since 是「這個時間以後建的會議才存上去」（只存之後的）；全部存上去是 nil（從頭）
    func enableCloud(_ account: String, since: String?) throws {
        try pool.write { db in
            try db.execute(sql: """
                INSERT INTO cloud_state (account, enabled_at) VALUES (?, ?)
                ON CONFLICT(account) DO UPDATE SET enabled_at = excluded.enabled_at
                """, arguments: [account, since ?? "0000"])
        }
    }

    /// 關掉（R144.8）：不再同步；這台的會議、雲端上的都留著，再打開時接著同步
    func disableCloud(_ account: String) throws {
        try pool.write { db in try db.execute(sql: "UPDATE cloud_state SET enabled_at = NULL WHERE account = ?", arguments: [account]) }
    }

    /// 雲端上的全部刪掉了：這台的會議不再算這個帳號的（要再存上去重新打開）
    func forgetCloud(_ account: String) throws {
        try pool.write { db in
            try db.execute(sql: """
                UPDATE meetings SET cloud_account = NULL, cloud_id = NULL, cloud_revision = NULL, cloud_dirty = 0, cloud_conflict = NULL,
                    cloud_audio_sha = NULL, cloud_audio_local = NULL WHERE cloud_account = ?
                """, arguments: [account])
            try db.execute(sql: "DELETE FROM cloud_deletes WHERE account = ?", arguments: [account])
            try db.execute(sql: "DELETE FROM cloud_state WHERE account = ?", arguments: [account])
            try db.execute(sql: "UPDATE folders SET cloud_id = NULL")
        }
    }

    func setCloudCursor(_ account: String, _ cursor: String) throws {
        try pool.write { db in try db.execute(sql: "UPDATE cloud_state SET cursor = ? WHERE account = ?", arguments: [cursor, account]) }
    }

    func setCloudFolders(_ account: String, revision: Int, synced: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE cloud_state SET folders_revision = ?, folders_synced = ? WHERE account = ?", arguments: [revision, synced, account])
        }
    }

    /// 打開之後建的會議（還沒決定的）算這個帳號的、要上傳
    @discardableResult
    func assignCloudMeetings(_ account: String, since: String) throws -> Int {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET cloud_account = ?, cloud_dirty = 1 WHERE cloud_account IS NULL AND created_at >= ?",
                           arguments: [account, since])
            return db.changesCount
        }
    }

    /// 這台現有、還沒決定的會議有幾場、錄音多大（第一次打開時問要不要全部存上去）
    func unassignedMeetings() throws -> [Meeting] {
        try pool.read { db in try Meeting.fetchAll(db, sql: "SELECT * FROM meetings WHERE cloud_account IS NULL") }
    }

    // MARK: 會議

    func cloudMeeting(_ id: Int64) throws -> CloudMeeting? {
        try pool.read { db in try Row.fetchOne(db, sql: "SELECT \(Self.cloudColumns) FROM meetings WHERE id = ?", arguments: [id]).map(Self.cloudMeeting) }
    }

    func cloudMeetings(_ account: String) throws -> [CloudMeeting] {
        try pool.read { db in
            try Row.fetchAll(db, sql: "SELECT \(Self.cloudColumns) FROM meetings WHERE cloud_account = ?", arguments: [account]).map(Self.cloudMeeting)
        }
    }

    func meetingId(cloudId: String, account: String) throws -> Int64? {
        try pool.read { db in
            try Int64.fetchOne(db, sql: "SELECT id FROM meetings WHERE cloud_account = ? AND cloud_id = ?", arguments: [account, cloudId])
        }
    }

    /// 要上傳的：改過、沒有衝突、沒有排隊或執行中的工作（照最近改的先）
    func cloudMeetingsToPush(_ account: String) throws -> [Int64] {
        try pool.read { db in
            try Int64.fetchAll(db, sql: """
                SELECT id FROM meetings m WHERE cloud_account = ? AND cloud_dirty = 1 AND cloud_conflict IS NULL
                  AND NOT EXISTS (SELECT 1 FROM jobs j WHERE j.meeting_id = m.id AND j.status IN ('queued', 'running'))
                ORDER BY updated_at DESC
                """, arguments: [account])
        }
    }

    /// 開始上傳：沒有雲端的 id 就給一個，標成上傳中（上傳中又改了 trigger 會改回 1）。回傳 id 和要帶的 baseRevision
    func beginCloudUpload(_ id: Int64) throws -> (cloudId: String, baseRevision: Int) {
        try pool.write { db in
            let row = try Row.fetchOne(db, sql: "SELECT cloud_id, cloud_revision FROM meetings WHERE id = ?", arguments: [id])
            let cloudId: String = (row?["cloud_id"] as String?) ?? UUID().uuidString.lowercased()
            try db.execute(sql: "UPDATE meetings SET cloud_id = ?, cloud_dirty = 2 WHERE id = ?", arguments: [cloudId, id])
            return (cloudId, (row?["cloud_revision"] as Int?) ?? 0)
        }
    }

    /// 上傳好了：記新的版本、錄音；上傳中沒有再改才算同步好
    func finishCloudUpload(_ id: Int64, revision: Int, audioSha: String?, audioLocal: String?) throws {
        try pool.write { db in
            try db.execute(sql: """
                UPDATE meetings SET cloud_revision = ?, cloud_audio_sha = ?, cloud_audio_local = ?, cloud_conflict = NULL,
                    cloud_dirty = CASE WHEN cloud_dirty = 2 THEN 0 ELSE cloud_dirty END WHERE id = ?
                """, arguments: [revision, audioSha, audioLocal, id])
        }
    }

    /// 沒傳成（網路、伺服器）：下一輪再傳
    func failCloudUpload(_ id: Int64) throws {
        try pool.write { db in try db.execute(sql: "UPDATE meetings SET cloud_dirty = 1 WHERE id = ? AND cloud_dirty = 2", arguments: [id]) }
    }

    /// 衝突（design §117.4）：記雲端的版本，不上傳也不覆蓋
    func setCloudConflict(_ id: Int64, remoteRevision: Int) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET cloud_conflict = ?, cloud_dirty = CASE WHEN cloud_dirty = 2 THEN 1 ELSE cloud_dirty END WHERE id = ?",
                           arguments: [remoteRevision, id])
        }
    }

    /// 「保留這台的」：用雲端的版本號重新上傳
    func keepLocalVersion(_ id: Int64, remoteRevision: Int) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET cloud_revision = ?, cloud_conflict = NULL, cloud_dirty = 1 WHERE id = ?", arguments: [remoteRevision, id])
        }
    }

    /// 從雲端下載、套用好（新增或更新）：同步好了；錄音的狀態另外給
    func markCloudSynced(_ id: Int64, account: String, cloudId: String, revision: Int, audioSha: String?, audioLocal: String?) throws {
        try pool.write { db in
            try db.execute(sql: """
                UPDATE meetings SET cloud_account = ?, cloud_id = ?, cloud_revision = ?, cloud_dirty = 0, cloud_conflict = NULL,
                    cloud_audio_sha = ?, cloud_audio_local = ? WHERE id = ?
                """, arguments: [account, cloudId, revision, audioSha, audioLocal, id])
        }
    }

    /// 錄音下載好了
    func setCloudAudioLocal(_ id: Int64, _ local: String?) throws {
        try pool.write { db in try db.execute(sql: "UPDATE meetings SET cloud_audio_local = ? WHERE id = ?", arguments: [local, id]) }
    }

    /// 存到雲端（還沒同步的這場，「⋯」的「存到雲端」）
    func addToCloud(_ id: Int64, account: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET cloud_account = ?, cloud_dirty = 1, cloud_conflict = NULL WHERE id = ?", arguments: [account, id])
        }
    }

    /// 不再同步這場（雲端上刪掉，這台留著）：cloud_account 改成空字串，之後也不會自動存上去
    func excludeFromCloud(_ id: Int64) throws {
        try pool.write { db in
            try db.execute(sql: """
                UPDATE meetings SET cloud_account = '', cloud_id = NULL, cloud_revision = NULL, cloud_dirty = 0, cloud_conflict = NULL,
                    cloud_audio_sha = NULL, cloud_audio_local = NULL WHERE id = ?
                """, arguments: [id])
        }
    }

    /// 這場換一個新的雲端 id（「兩份都留」的另一份、雲端刪掉後「留著（重新上傳）」）
    func newCloudIdentity(_ id: Int64) throws {
        try pool.write { db in
            try db.execute(sql: """
                UPDATE meetings SET cloud_id = NULL, cloud_revision = NULL, cloud_dirty = 1, cloud_conflict = NULL, cloud_audio_sha = NULL,
                    cloud_audio_local = NULL WHERE id = ?
                """, arguments: [id])
        }
    }

    /// 錄音還沒下載的（新電腦、雲端換了錄音）
    func cloudAudioPending(_ account: String) throws -> [Int64] {
        try pool.read { db in
            try Int64.fetchAll(db, sql: "SELECT id FROM meetings WHERE cloud_account = ? AND cloud_audio_local = ? ORDER BY meeting_date DESC",
                               arguments: [account, Self.cloudAudioPending])
        }
    }

    /// 這台永久刪掉的（trigger 記的），要通知雲端
    func cloudDeletes(_ account: String) throws -> [(cloudId: String, baseRevision: Int)] {
        try pool.read { db in
            try Row.fetchAll(db, sql: "SELECT cloud_id, base_revision FROM cloud_deletes WHERE account = ?", arguments: [account])
                .map { ($0["cloud_id"], $0["base_revision"]) }
        }
    }

    func removeCloudDelete(_ account: String, cloudId: String) throws {
        try pool.write { db in
            try db.execute(sql: "DELETE FROM cloud_deletes WHERE account = ? AND cloud_id = ?", arguments: [account, cloudId])
        }
    }

    /// 已同步、要上傳、衝突各幾場（設定頁、側欄）
    func cloudCounts(_ account: String) throws -> (synced: Int, pending: Int, conflicts: Int) {
        try pool.read { db in
            let row = try Row.fetchOne(db, sql: """
                SELECT SUM(CASE WHEN cloud_revision IS NOT NULL AND cloud_dirty = 0 AND cloud_conflict IS NULL THEN 1 ELSE 0 END) AS synced,
                       SUM(CASE WHEN cloud_dirty <> 0 AND cloud_conflict IS NULL THEN 1 ELSE 0 END) AS pending,
                       SUM(CASE WHEN cloud_conflict IS NOT NULL THEN 1 ELSE 0 END) AS conflicts
                FROM meetings WHERE cloud_account = ?
                """, arguments: [account])
            return ((row?["synced"] as Int?) ?? 0, (row?["pending"] as Int?) ?? 0, (row?["conflicts"] as Int?) ?? 0)
        }
    }

    // MARK: 資料夾

    struct CloudFolder: Equatable { var id: Int64; var name: String; var cloudId: String? }

    func cloudFolders() throws -> [CloudFolder] {
        try pool.read { db in
            try Row.fetchAll(db, sql: "SELECT id, name, cloud_id FROM folders ORDER BY id").map { CloudFolder(id: $0["id"], name: $0["name"], cloudId: $0["cloud_id"]) }
        }
    }

    func setFolderCloudId(_ id: Int64, _ cloudId: String) throws {
        try pool.write { db in try db.execute(sql: "UPDATE folders SET cloud_id = ? WHERE id = ?", arguments: [cloudId, id]) }
    }

    func folderId(cloudId: String) throws -> Int64? {
        try pool.read { db in try Int64.fetchOne(db, sql: "SELECT id FROM folders WHERE cloud_id = ?", arguments: [cloudId]) }
    }

    func folderCloudId(_ id: Int64?) throws -> String? {
        guard let id else { return nil }
        return try pool.read { db in try String.fetchOne(db, sql: "SELECT cloud_id FROM folders WHERE id = ?", arguments: [id]) }
    }

    /// 套用雲端的版本時：會議的資料夾直接設（不算使用者決定的，trigger 照樣會標，套用完再清）
    func setFolderForSync(_ id: Int64, folderId: Int64?) throws {
        try pool.write { db in try db.execute(sql: "UPDATE meetings SET folder_id = ? WHERE id = ?", arguments: [folderId, id]) }
    }

    /// 套用雲端的版本時：垃圾桶的狀態
    func setTrashedForSync(_ id: Int64, deletedAt: String?) throws {
        try pool.write { db in try db.execute(sql: "UPDATE meetings SET deleted_at = ? WHERE id = ?", arguments: [deletedAt, id]) }
    }
}
