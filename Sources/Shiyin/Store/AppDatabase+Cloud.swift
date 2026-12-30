import Foundation
import GRDB

/// 雲端紀錄、iCloud 同步的本機資料（design §117.2、§124.7）：每場會議對每個帳號一列 cloud_links
/// （雲端的 id 和版本、要不要上傳（trigger 標的 dirty）、衝突、錄音）；meetings.cloud_excluded 是「不再同步這場」，
/// meetings.cloud_version 是內容版本
extension AppDatabase {
    struct CloudState: Equatable {
        var account: String
        var enabledAt: String?
        var cursor: String?
        var foldersRevision: Int
        var foldersSynced: String?
        var enabled: Bool { enabledAt != nil }
    }

    /// 一場會議在一個帳號的同步狀態
    struct CloudMeeting: Equatable {
        var id: Int64
        var account: String
        var cloudId: String?
        var revision: Int?
        /// 0 已同步、1 改過要上傳、2 上傳中
        var dirty: Int
        /// 衝突時雲端的版本（雲端刪掉了是 -1）
        var conflict: Int?
        var audioSha: String?
        var audioLocal: String?

        var synced: Bool { revision != nil }
        var audioPending: Bool { audioLocal == AppDatabase.cloudAudioPending }
        /// 這台不留錄音、要聽再下載（R152、design §127）
        var audioOffloaded: Bool { audioLocal == AppDatabase.cloudAudioOffloaded }
        /// 雲端的這一版會不會把這台的錄音換掉（audioLocal 是套用之後的狀態）：本來就在等同一份（移走之後要聽、上次還沒下載好）的不算
        func replaces(audioSha: String?, audioLocal: String?) -> Bool {
            audioLocal == AppDatabase.cloudAudioPending && (self.audioSha != audioSha || !audioPending)
        }
    }

    nonisolated static let cloudAudioPending = "pending"
    nonisolated static let cloudAudioOffloaded = "offloaded"

    nonisolated private static func cloudMeeting(_ row: Row) -> CloudMeeting {
        CloudMeeting(id: row["meeting_id"], account: row["account"], cloudId: row["cloud_id"], revision: row["revision"],
                     dirty: row["dirty"], conflict: row["conflict"], audioSha: row["audio_sha"], audioLocal: row["audio_local"])
    }

    private static let linkColumns = "meeting_id, account, cloud_id, revision, dirty, conflict, audio_sha, audio_local"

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
            try db.execute(sql: "DELETE FROM cloud_links WHERE account = ?", arguments: [account])
            try db.execute(sql: "DELETE FROM cloud_deletes WHERE account = ?", arguments: [account])
            try db.execute(sql: "DELETE FROM cloud_state WHERE account = ?", arguments: [account])
            // 資料夾的雲端 id 別的帳號還在用就留著（兩邊用同一個 id）
            try db.execute(sql: "UPDATE folders SET cloud_id = NULL WHERE NOT EXISTS (SELECT 1 FROM cloud_state)")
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

    /// 打開之後建的會議（這個帳號還沒決定的、不是「不再同步這場」的）算這個帳號的、要上傳
    @discardableResult
    func assignCloudMeetings(_ account: String, since: String) throws -> Int {
        try pool.write { db in
            try db.execute(sql: """
                INSERT INTO cloud_links (meeting_id, account, dirty)
                SELECT id, ?, 1 FROM meetings m WHERE cloud_excluded = 0 AND created_at >= ?
                  AND NOT EXISTS (SELECT 1 FROM cloud_links l WHERE l.meeting_id = m.id AND l.account = ?)
                """, arguments: [account, since, account])
            return db.changesCount
        }
    }

    /// 這台現有、這個帳號還沒決定的會議（第一次打開時問要不要全部存上去）
    func unassignedMeetings(_ account: String) throws -> [Meeting] {
        try pool.read { db in
            try Meeting.fetchAll(db, sql: """
                SELECT * FROM meetings m WHERE cloud_excluded = 0
                  AND NOT EXISTS (SELECT 1 FROM cloud_links l WHERE l.meeting_id = m.id AND l.account = ?)
                """, arguments: [account])
        }
    }

    // MARK: 會議

    /// 這場在這個帳號的狀態（沒有、整個清掉而停掉的是 nil）
    func cloudMeeting(_ id: Int64, account: String) throws -> CloudMeeting? {
        try pool.read { db in
            try Row.fetchOne(db, sql: "SELECT \(Self.linkColumns) FROM cloud_links WHERE meeting_id = ? AND account = ? AND excluded = 0",
                             arguments: [id, account]).map(Self.cloudMeeting)
        }
    }

    /// 這場在所有帳號的狀態
    func cloudLinks(_ id: Int64) throws -> [CloudMeeting] {
        try pool.read { db in
            try Row.fetchAll(db, sql: "SELECT \(Self.linkColumns) FROM cloud_links WHERE meeting_id = ? AND excluded = 0", arguments: [id])
                .map(Self.cloudMeeting)
        }
    }

    func cloudMeetings(_ account: String) throws -> [CloudMeeting] {
        try pool.read { db in
            try Row.fetchAll(db, sql: "SELECT \(Self.linkColumns) FROM cloud_links WHERE account = ? AND excluded = 0", arguments: [account])
                .map(Self.cloudMeeting)
        }
    }

    func meetingId(cloudId: String, account: String) throws -> Int64? {
        try pool.read { db in
            try Int64.fetchOne(db, sql: "SELECT meeting_id FROM cloud_links WHERE account = ? AND cloud_id = ? AND excluded = 0",
                               arguments: [account, cloudId])
        }
    }

    /// 別的帳號用這個雲端 id 的那場（同一場會議在雲端紀錄和 iCloud 用同一個 id，design §124.7）
    func meetingId(cloudId: String) throws -> Int64? {
        try pool.read { db in
            try Int64.fetchOne(db, sql: "SELECT meeting_id FROM cloud_links WHERE cloud_id = ? AND excluded = 0 LIMIT 1", arguments: [cloudId])
        }
    }

    /// 這場在這個帳號記上雲端 id（別的帳號已經有這場：拉到同一個 id 時接起來，design §124.7）
    func linkCloudId(_ id: Int64, account: String, cloudId: String) throws {
        try pool.write { db in
            try db.execute(sql: """
                INSERT INTO cloud_links (meeting_id, account, cloud_id, dirty) VALUES (?, ?, ?, 1)
                ON CONFLICT(meeting_id, account) DO UPDATE SET cloud_id = excluded.cloud_id, excluded = 0
                """, arguments: [id, account, cloudId])
        }
    }

    /// 要上傳的：改過、沒有衝突、沒有排隊或執行中的工作（照最近改的先）。
    /// ignoringJobs：工作只是在等、不會動（iPhone 關掉雲端處理時，design §124.3）也照傳，讓 Mac 轉錄
    func cloudMeetingsToPush(_ account: String, ignoringJobs: Bool = false) throws -> [Int64] {
        try pool.read { db in
            try Int64.fetchAll(db, sql: """
                SELECT m.id FROM cloud_links l JOIN meetings m ON m.id = l.meeting_id
                WHERE l.account = ? AND l.excluded = 0 AND l.dirty = 1 AND l.conflict IS NULL
                  AND (? OR NOT EXISTS (SELECT 1 FROM jobs j WHERE j.meeting_id = m.id AND j.status IN ('queued', 'running')))
                ORDER BY m.updated_at DESC
                """, arguments: [account, ignoringJobs])
        }
    }

    /// 開始上傳：沒有雲端的 id 就給一個（別的帳號已經有這場就用同一個，別台從兩邊拉到時認得是同一場，design §124.7），
    /// 標成上傳中（上傳中又改了 trigger 會改回 1）。回傳 id 和要帶的 baseRevision
    func beginCloudUpload(_ id: Int64, account: String) throws -> (cloudId: String, baseRevision: Int) {
        try pool.write { db in
            let row = try Row.fetchOne(db, sql: "SELECT cloud_id, revision FROM cloud_links WHERE meeting_id = ? AND account = ?", arguments: [id, account])
            let shared = try String.fetchOne(db, sql: """
                SELECT cloud_id FROM cloud_links l WHERE meeting_id = ? AND account <> ? AND cloud_id IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM cloud_links o WHERE o.account = ? AND o.cloud_id = l.cloud_id)
                LIMIT 1
                """, arguments: [id, account, account])
            let cloudId: String = (row?["cloud_id"] as String?) ?? shared ?? UUID().uuidString.lowercased()
            try db.execute(sql: "UPDATE cloud_links SET cloud_id = ?, dirty = 2 WHERE meeting_id = ? AND account = ?", arguments: [cloudId, id, account])
            return (cloudId, (row?["revision"] as Int?) ?? 0)
        }
    }

    /// 上傳好了：記新的版本、錄音；上傳中沒有再改才算同步好。
    /// started 是開始上傳時的 audio_local：上傳中變了（按了還原、另一邊下載好了、錄音移走了）就照現在的。
    /// 把開始時的「等著下載」寫回去的話，剛還原的原始錄音下一輪會被雲端剪過的那份換掉
    func finishCloudUpload(_ id: Int64, account: String, revision: Int, audioSha: String?, audioLocal: String?, started: String?) throws {
        try pool.write { db in
            try db.execute(sql: """
                UPDATE cloud_links SET revision = ?, audio_sha = ?, audio_local = CASE WHEN audio_local IS ? THEN ? ELSE audio_local END,
                    conflict = NULL, conflict_version = NULL,
                    dirty = CASE WHEN dirty = 2 THEN 0 ELSE dirty END WHERE meeting_id = ? AND account = ?
                """, arguments: [revision, audioSha, started, audioLocal, id, account])
        }
    }

    /// 沒傳成（網路、伺服器）：下一輪再傳
    func failCloudUpload(_ id: Int64, account: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE cloud_links SET dirty = 1 WHERE meeting_id = ? AND account = ? AND dirty = 2", arguments: [id, account])
        }
    }

    /// 上傳到一半 app 被關掉，還標著上傳中的：重新傳。一輪開始時叫（同時只有一輪，這時還標著的都是上次留下的）
    func restartCloudUploads(_ account: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE cloud_links SET dirty = 1 WHERE account = ? AND dirty = 2", arguments: [account])
        }
    }

    /// v27 之前記的衝突（design §117.4）：清掉、維持要上傳，回傳清了幾場（有的話呼叫的人從頭拉一次，照時間重新比）
    func clearCloudConflicts(_ account: String) throws -> Int {
        try pool.write { db in
            try db.execute(sql: """
                UPDATE cloud_links SET conflict = NULL, conflict_version = NULL, dirty = 1 WHERE account = ? AND conflict IS NOT NULL
                """, arguments: [account])
            return db.changesCount
        }
    }

    /// 兩台都改了、這台的比較晚（design §117.4）：版本、錄音記成雲端的、維持要上傳，推的時候蓋掉雲端的。
    /// 雲端的錄音也換過了（別台編輯過）：這台的錄音一起重傳，不能沿用雲端那一份
    func keepLocalVersion(_ id: Int64, account: String, remoteRevision: Int, remoteAudioSha: String?) throws {
        try pool.write { db in
            try db.execute(sql: """
                UPDATE cloud_links SET revision = ?, conflict = NULL, conflict_version = NULL, dirty = 1,
                    audio_local = CASE WHEN audio_sha IS ? THEN audio_local END, audio_sha = ? WHERE meeting_id = ? AND account = ?
                """, arguments: [remoteRevision, remoteAudioSha, remoteAudioSha, id, account])
        }
    }

    /// 從雲端下載、套用好（新增或更新）：同步好了；錄音的狀態另外給。這場這個帳號還沒有 link 就建一列。
    /// 這台的錄音要換掉了（別台編輯過，或這台的不算、照雲端的）：這台沒轉成的轉錄記的是換掉之前的那一份，一起清掉（design §81.1）；
    /// 回傳還留在伺服器上的，交易之後請伺服器刪掉
    @discardableResult
    func markCloudSynced(_ id: Int64, account: String, cloudId: String, revision: Int, audioSha: String?, audioLocal: String?) throws -> [String] {
        try pool.write { db in
            let replaced = try cloudMeeting(id, account: account)?.replaces(audioSha: audioSha, audioLocal: audioLocal)
                ?? (audioLocal == Self.cloudAudioPending)
            try db.execute(sql: """
                INSERT INTO cloud_links (meeting_id, account, cloud_id, revision, dirty, conflict, audio_sha, audio_local, excluded)
                VALUES (?, ?, ?, ?, 0, NULL, ?, ?, 0)
                ON CONFLICT(meeting_id, account) DO UPDATE SET cloud_id = excluded.cloud_id, revision = excluded.revision, dirty = 0,
                    conflict = NULL, conflict_version = NULL, audio_sha = excluded.audio_sha, audio_local = excluded.audio_local, excluded = 0
                """, arguments: [id, account, cloudId, revision, audioSha, audioLocal])
            return replaced ? try Self.forgetTranscriptions(db, id) : []
        }
    }

    /// 套用別台的版本時留了這台才有的東西（design §117.4）：這個帳號要再傳一次
    func markCloudChanged(_ id: Int64, account: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE cloud_links SET dirty = 1 WHERE meeting_id = ? AND account = ?", arguments: [id, account])
        }
    }

    /// 這場的內容版本（推的時候放 meta 的 version，design §124.7）
    func cloudVersion(_ id: Int64) throws -> String? {
        try pool.read { db in try String.fetchOne(db, sql: "SELECT cloud_version FROM meetings WHERE id = ?", arguments: [id]) }
    }

    /// 這場最後改的時間（design §117.4）：內容版本換了時 trigger 記的；v27 之前改的用 updated_at
    func cloudEditedAt(_ id: Int64) throws -> String {
        try pool.read { db in
            try String.fetchOne(db, sql: "SELECT coalesce(cloud_edited_at, updated_at) FROM meetings WHERE id = ?", arguments: [id]) ?? ""
        }
    }

    /// 套用遠端的版本時：內容版本、改的時間設成遠端的（套用時 trigger 換的那個蓋掉）；推的時候補一個內容版本，改的時間給 updated_at。
    /// 分兩句：換內容版本的那句 trigger 會把改的時間記成現在，第二句再蓋掉
    func setCloudVersion(_ id: Int64, _ version: String?, editedAt: String?) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET cloud_version = ? WHERE id = ?", arguments: [version, id])
            try db.execute(sql: "UPDATE meetings SET cloud_edited_at = ? WHERE id = ?", arguments: [editedAt, id])
        }
    }

    /// 錄音下載好了（design §117.3、§124.7）：換錄音檔名、這一邊記成同步好，在同一個交易裡。下載不是新的修改：trigger 換掉的內容版本、改的時間改回來；
    /// 別的帳號錄音是同一份的記成有了、照原本要不要上傳，不是同一份的照 trigger 標的要上傳（把這份錄音轉過去）。
    /// 這一邊也照原本要不要上傳：下載的這幾分鐘使用者改過這場的話，那次的修改還沒傳上去，不能清掉
    func setCloudAudioFile(_ id: Int64, file: String, account: String, cloudId: String, revision: Int, sha: String, local: String?) throws {
        try pool.write { db in
            let row = try Row.fetchOne(db, sql: "SELECT cloud_version, cloud_edited_at FROM meetings WHERE id = ?", arguments: [id])
            let before = try Row.fetchAll(db, sql: "SELECT account, dirty FROM cloud_links WHERE meeting_id = ? AND account <> ? AND audio_sha = ?",
                                          arguments: [id, account, sha])
            let dirty = try Int.fetchOne(db, sql: "SELECT dirty FROM cloud_links WHERE meeting_id = ? AND account = ?", arguments: [id, account]) ?? 0
            try db.execute(sql: "UPDATE meetings SET audio_file = ?, audio_used_at = ? WHERE id = ?", arguments: [file, Date().ISO8601Format(), id])
            try db.execute(sql: "UPDATE meetings SET cloud_version = ? WHERE id = ?", arguments: [row?["cloud_version"] as String?, id])
            try db.execute(sql: "UPDATE meetings SET cloud_edited_at = ? WHERE id = ?", arguments: [row?["cloud_edited_at"] as String?, id])
            // 別的帳號也在等錄音，或錄音只留在那邊的雲端：現在這份就是，跟著內容傳過去。還記著的話會沿用那邊舊的，
            // 之後要編輯、重新轉錄時再把舊的下載回來、蓋掉這一份
            try db.execute(sql: "UPDATE cloud_links SET audio_local = NULL WHERE meeting_id = ? AND account <> ? AND audio_local IN (?, ?)",
                           arguments: [id, account, Self.cloudAudioPending, Self.cloudAudioOffloaded])
            for row in before {
                try db.execute(sql: "UPDATE cloud_links SET audio_local = ?, dirty = ? WHERE meeting_id = ? AND account = ?",
                               arguments: [local, row["dirty"] as Int, id, row["account"] as String])
            }
            try db.execute(sql: """
                UPDATE cloud_links SET cloud_id = ?, revision = ?, dirty = ?, conflict = NULL, conflict_version = NULL, audio_sha = ?, audio_local = ?
                WHERE meeting_id = ? AND account = ?
                """, arguments: [cloudId, revision, dirty, sha, local, id, account])
        }
    }

    /// 存到雲端（還沒同步的這場，「⋯」的「存到雲端」）
    func addToCloud(_ id: Int64, account: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET cloud_excluded = 0 WHERE id = ?", arguments: [id])
            try db.execute(sql: """
                INSERT INTO cloud_links (meeting_id, account, dirty) VALUES (?, ?, 1)
                ON CONFLICT(meeting_id, account) DO UPDATE SET dirty = 1, conflict = NULL, conflict_version = NULL, excluded = 0
                """, arguments: [id, account])
        }
    }

    /// 不再同步這場（雲端上刪掉，這台留著）：每個帳號都不同步，之後也不會自動存上去
    func excludeFromCloud(_ id: Int64) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET cloud_excluded = 1 WHERE id = ?", arguments: [id])
            try db.execute(sql: "DELETE FROM cloud_links WHERE meeting_id = ?", arguments: [id])
        }
    }

    /// 「不再同步這場」（design §117.5）：每一邊雲端上的那份排進刪除的佇列（cloud_deletes，各自那一輪刪、刪不成下一輪再來），
    /// 這場停止同步、之後也不會自動放上去；同一個交易
    func excludeFromCloudQueuingDeletes(_ id: Int64) throws {
        try pool.write { db in
            try db.execute(sql: """
                INSERT OR REPLACE INTO cloud_deletes (account, cloud_id, base_revision)
                    SELECT account, cloud_id, revision FROM cloud_links
                    WHERE meeting_id = ? AND excluded = 0 AND cloud_id IS NOT NULL AND revision IS NOT NULL
                """, arguments: [id])
            try db.execute(sql: "UPDATE meetings SET cloud_excluded = 1 WHERE id = ?", arguments: [id])
            try db.execute(sql: "DELETE FROM cloud_links WHERE meeting_id = ?", arguments: [id])
        }
    }

    /// 這個帳號的雲端整個清掉了：這場只停這一邊（別的帳號照常），之後也不會自動存上去這一邊
    func excludeFromCloud(_ id: Int64, account: String) throws {
        try pool.write { db in
            try db.execute(sql: """
                UPDATE cloud_links SET excluded = 1, cloud_id = NULL, revision = NULL, dirty = 0, conflict = NULL, conflict_version = NULL,
                    audio_sha = NULL, audio_local = NULL WHERE meeting_id = ? AND account = ?
                """, arguments: [id, account])
        }
    }

    /// 這場在這個帳號換一個新的雲端 id（雲端刪掉後「留著（重新上傳）」）：直接給新的，不沿用別的帳號的
    /// （那個 id 在這一邊是刪掉的，沿用會一直衝突）
    func newCloudIdentity(_ id: Int64, account: String) throws {
        try pool.write { db in
            try db.execute(sql: """
                UPDATE cloud_links SET cloud_id = ?, revision = NULL, dirty = 1, conflict = NULL, conflict_version = NULL, audio_sha = NULL,
                    audio_local = NULL WHERE meeting_id = ? AND account = ?
                """, arguments: [UUID().uuidString.lowercased(), id, account])
        }
    }

    /// 錄音還沒下載的（新電腦、雲端換了錄音）
    func cloudAudioPending(_ account: String) throws -> [Int64] {
        try pool.read { db in
            try Int64.fetchAll(db, sql: """
                SELECT m.id FROM cloud_links l JOIN meetings m ON m.id = l.meeting_id
                WHERE l.account = ? AND l.excluded = 0 AND l.audio_local = ? ORDER BY m.meeting_date DESC
                """, arguments: [account, Self.cloudAudioPending])
        }
    }

    // MARK: 本機只留最近的錄音（R152、design §127）

    /// 可以移走錄音的會議：同步中的每個帳號都已經有這台的這份錄音（沒有要上傳的、雲端有錄音、記的簽章都一樣），
    /// 會議日期和最後一次用到錄音都早於 cutoff。回傳會議和記的簽章；呼叫的人再比對檔案的簽章
    func offloadCandidates(before cutoff: Date) throws -> [(meeting: Meeting, signature: String)] {
        let date = DateText.string(cutoff), time = cutoff.ISO8601Format()
        return try pool.read { db in
            try Row.fetchAll(db, sql: """
                SELECT m.*, MIN(l.audio_local) AS link_signature FROM meetings m
                JOIN cloud_links l ON l.meeting_id = m.id AND l.excluded = 0
                WHERE m.audio_file <> '' AND m.cloud_excluded = 0 AND m.meeting_date < ? AND COALESCE(m.audio_used_at, m.created_at) < ?
                GROUP BY m.id
                HAVING SUM(l.dirty <> 0) = 0 AND SUM(l.audio_sha IS NULL) = 0 AND SUM(l.audio_local IS NULL) = 0
                   AND MIN(l.audio_local) = MAX(l.audio_local) AND MIN(l.audio_local) NOT IN (?, ?)
                """, arguments: [date, time, Self.cloudAudioPending, Self.cloudAudioOffloaded]).map { (try Meeting(row: $0), $0["link_signature"]) }
        }
    }

    /// 移走這場的錄音。audio_file 清空會被 trigger 標成要上傳、換內容版本：
    /// 這是雲端已經有的那份，不用再傳，同 setCloudAudioFile 還原。這之間又改了、簽章不對就不動，回傳 false。
    /// removing：錄音檔，在同一個交易裡刪；刪不掉（檔案被鎖住、沒有權限）時整筆退回、丟錯誤，不會留下資料庫沒記的錄音檔（code review）
    func setCloudAudioOffloaded(_ id: Int64, signature: String, removing file: URL? = nil) throws -> Bool {
        try pool.write { db in
            let links = try Row.fetchAll(db, sql: "SELECT dirty, audio_sha, audio_local FROM cloud_links WHERE meeting_id = ? AND excluded = 0",
                                         arguments: [id])
            guard !links.isEmpty, links.allSatisfy({ ($0["dirty"] as Int) == 0 && ($0["audio_sha"] as String?) != nil
                                                      && ($0["audio_local"] as String?) == signature }) else { return false }
            let row = try Row.fetchOne(db, sql: "SELECT cloud_version, cloud_edited_at FROM meetings WHERE id = ?", arguments: [id])
            try db.execute(sql: "UPDATE meetings SET audio_file = '' WHERE id = ?", arguments: [id])
            try db.execute(sql: "UPDATE meetings SET cloud_version = ? WHERE id = ?", arguments: [row?["cloud_version"] as String?, id])
            try db.execute(sql: "UPDATE meetings SET cloud_edited_at = ? WHERE id = ?", arguments: [row?["cloud_edited_at"] as String?, id])
            try db.execute(sql: "UPDATE cloud_links SET dirty = 0, audio_local = ? WHERE meeting_id = ? AND excluded = 0",
                           arguments: [Self.cloudAudioOffloaded, id])
            if let file, FileManager.default.fileExists(atPath: file.path) { try FileManager.default.removeItem(at: file) }
            return true
        }
    }

    /// 這場的錄音只在雲端（移走了，或等著下載）
    func audioInCloud(_ id: Int64) throws -> Bool {
        try pool.read { db in
            try Bool.fetchOne(db, sql: "SELECT EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = ? AND excluded = 0 AND audio_local IN (?, ?))",
                              arguments: [id, Self.cloudAudioOffloaded, Self.cloudAudioPending]) ?? false
        }
    }

    /// 錄音只在雲端的會議（id、長度、聲道）：省了多少空間、刪除雲端上的紀錄前列出來
    func offloadedMeetings(_ account: String? = nil) throws -> [(id: Int64, seconds: Int, channels: String)] {
        try pool.read { db in
            try Row.fetchAll(db, sql: """
                SELECT m.id, COALESCE(m.duration_seconds, 0) AS seconds, m.channels FROM meetings m
                WHERE EXISTS (SELECT 1 FROM cloud_links l WHERE l.meeting_id = m.id AND l.excluded = 0 AND l.audio_local = ?
                              AND (? IS NULL OR l.account = ?))
                """, arguments: [Self.cloudAudioOffloaded, account, account]).map { ($0["id"], $0["seconds"], $0["channels"]) }
        }
    }

    /// 要聽了：移走的錄音改成等著下載（背景下載會照「打開的那場先」拉回來）；回傳有沒有要下載的
    @discardableResult
    func requestCloudAudio(_ ids: [Int64]) throws -> Bool {
        guard !ids.isEmpty else { return false }
        return try pool.write { db in
            try db.execute(sql: "UPDATE cloud_links SET audio_local = ? WHERE audio_local = ? AND meeting_id IN (\(ids.map { _ in "?" }.joined(separator: ",")))",  // l10n-skip
                           arguments: StatementArguments([Self.cloudAudioPending, Self.cloudAudioOffloaded] + ids.map { $0 as DatabaseValueConvertible }))
            return db.changesCount > 0
        }
    }

    /// 這台用到這場的錄音（播放、下載回來）：本機只留最近的錄音從這時候算；一天最多寫一次
    func touchAudio(_ id: Int64, now: Date = Date()) throws {
        let time = now.ISO8601Format(), dayAgo = now.addingTimeInterval(-86_400).ISO8601Format()
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET audio_used_at = ? WHERE id = ? AND (audio_used_at IS NULL OR audio_used_at < ?)",
                           arguments: [time, id, dayAgo])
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

    // MARK: 資料夾

    struct CloudFolder: Equatable { var id: Int64; var name: String; var cloudId: String?; var parentId: Int64? = nil }

    /// 自己的資料夾（推上去的清單）：我加入的共用資料夾不算（別人的，由 GET shared 決定，design §126.2）
    func cloudFolders() throws -> [CloudFolder] {
        try pool.read { db in
            try Row.fetchAll(db, sql: "SELECT id, name, cloud_id, parent_id FROM folders WHERE shared <> 2 ORDER BY id")
                .map { CloudFolder(id: $0["id"], name: $0["name"], cloudId: $0["cloud_id"], parentId: $0["parent_id"]) }
        }
    }

    /// 推上去的資料夾清單（design §117.1、§128.4）：自己的資料夾，還沒有雲端 id 的先給一個（上層也要有 id）；
    /// parent 是上層的雲端 id，第一層寫 ""。順序：synced（上一次同步的清單）裡有的照它的順序，新的接在後面照 id——
    /// 每台的 id 順序不同（拉到時上層先建），照 id 排的話兩台會一直互相推
    func cloudFolderList(synced: [RecordFolder] = []) throws -> [RecordFolder] {
        var folders = try cloudFolders()
        for i in folders.indices where folders[i].cloudId == nil {
            let cloudId = UUID().uuidString.lowercased()
            try setFolderCloudId(folders[i].id, cloudId)
            folders[i].cloudId = cloudId
        }
        let known = Dictionary(synced.map { ($0.id, $0.order) }, uniquingKeysWith: { first, _ in first })
        folders.sort { a, b in
            let x = known[a.cloudId!] ?? .max, y = known[b.cloudId!] ?? .max
            return x != y ? x < y : a.id < b.id
        }
        let cloudIds = Dictionary(uniqueKeysWithValues: folders.map { ($0.id, $0.cloudId!) })
        return folders.enumerated().map { order, folder in
            RecordFolder(id: folder.cloudId!, name: folder.name, order: order, parent: folder.parentId.flatMap { cloudIds[$0] } ?? "")
        }
    }

    /// 套用拉到的資料夾清單（design §117.3、§126.2、§128.4）。previous：上一次同步的清單裡的 id（上次有、這次沒有＝別台刪掉的）
    /// - 新的：照 parent 建在對的上層（上層先建；parent 指到清單裡沒有的 id、沒有這個欄位的是第一層）
    /// - 已經有的：名稱照清單（同一層撞名、有子資料夾不能合併的先不改）；有 parent 欄位、跟本機不同時移過去
    ///   （規則不允許的不動，下一輪推的時候照本機的覆蓋）；沒有 parent 欄位＝舊版的拾音推的，本機的層次不動
    /// - 同一層已經有同名的：就是那個。它的雲端 id 不在清單裡時改用清單的（replaceFolderCloudId）；共用的不換
    /// - 共用資料夾的名稱、位置照 GET shared，不動
    /// - 別台刪掉的：這台也刪（會議留著、移出資料夾）；子資料夾還在清單裡的（舊版的拾音只刪了上層）先移到上一層，不跟著刪
    func applyCloudFolders(_ list: [RecordFolder], previous: Set<String>) throws {
        let remoteIds = Set(list.map(\.id))
        let byCloudId = Dictionary(list.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        // 清單裡的深度（繞圈的停在繞回來的地方）：上層先處理
        func remoteDepth(_ folder: RecordFolder) -> Int {
            var depth = 0
            var seen: Set<String> = [folder.id]
            var current = folder.parent
            while let parent = current, !parent.isEmpty, let next = byCloudId[parent], seen.insert(parent).inserted {
                depth += 1
                current = next.parent
            }
            return depth
        }
        let ordered = list.enumerated().map { (depth: remoteDepth($0.element), index: $0.offset, folder: $0.element) }
            .sorted { ($0.depth, $0.index) < ($1.depth, $1.index) }.map(\.folder)
        for folder in ordered {
            // 清單要的上層：nil 是沒有這個欄位（不動層次），.some(nil) 是第一層
            var wanted: Int64?? = nil
            if let parent = folder.parent {
                wanted = .some(parent.isEmpty || byCloudId[parent] == nil || parent == folder.id ? nil : try folderId(cloudId: parent))
            }
            if let local = try folderId(cloudId: folder.id) {
                guard try !folderIsShared(local) else { continue }
                if let wanted, try folderTree().parent(local) != wanted {
                    do { try moveFolder(local, parent: wanted) } catch is FolderError {}
                }
                if try folderName(local) != folder.name {
                    do { try renameFolder(local, to: folder.name) } catch is FolderError {}
                }
            } else {
                // 同名的是我加入的共用資料夾時不併進去（design §126.2）；上層放不下（第三層、共用的）時放第一層
                let local: Int64
                do { local = try createOwnFolder(folder.name, parent: wanted ?? nil) } catch is FolderError { local = try createOwnFolder(folder.name) }
                if let current = try folderCloudId(local) {
                    // 我分享出去的那個：id 是 GET shared 給的，換掉就跟共用的對不上了
                    if current != folder.id, !remoteIds.contains(current), try !folderIsShared(local) { try replaceFolderCloudId(local, with: folder.id) }
                } else {
                    try setFolderCloudId(local, folder.id)
                }
            }
        }
        // 別台刪掉的資料夾：這台也刪。共用的不刪：還在共用就是 GET shared 說的（被移除、停止共用的這一輪已經變回一般的）
        for gone in previous.subtracting(remoteIds) {
            guard let local = try folderId(cloudId: gone), try !folderIsShared(local) else { continue }
            let tree = try folderTree()
            for child in tree.childIds(local) {
                guard let cloudId = tree.folder(child)?.cloudId, remoteIds.contains(cloudId) else { continue }
                do { try moveFolder(child, parent: tree.parent(local)) } catch is FolderError { try? moveFolder(child, parent: nil) }
            }
            try deleteFolder(local)
        }
    }

    /// 這個資料夾是不是共用的（拉到別台刪掉的資料夾時，共用的不刪：由 GET shared 決定）
    func folderIsShared(_ id: Int64) throws -> Bool {
        try pool.read { db in try Bool.fetchOne(db, sql: "SELECT shared <> 0 FROM folders WHERE id = ?", arguments: [id]) ?? false }
    }

    func setFolderCloudId(_ id: Int64, _ cloudId: String) throws {
        try pool.write { db in try db.execute(sql: "UPDATE folders SET cloud_id = ? WHERE id = ?", arguments: [cloudId, id]) }
    }

    /// 兩台各自替同一個資料夾給了不同的雲端 id（一台先開了 iCloud、另一台先登入公司的伺服器）：照清單的改。
    /// 不改的話這台把自己的 id 推上去，另一台會當成「原本那個被刪了」，整個資料夾刪掉、裡面的會議都移出來（2026-12-22 code review）。
    /// 裡面的會議傳上去時帶的是舊的 id，標成要重傳（內容版本、改的時間不變，不算新的修改）
    func replaceFolderCloudId(_ id: Int64, with cloudId: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE folders SET cloud_id = ? WHERE id = ?", arguments: [cloudId, id])
            try db.execute(sql: """
                UPDATE cloud_links SET dirty = 1 WHERE excluded = 0 AND meeting_id IN (SELECT id FROM meetings WHERE folder_id = ?)
                """, arguments: [id])
        }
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
