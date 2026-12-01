import Foundation
import GRDB

/// 列表用：會議加上推算狀態所需的資料
struct MeetingRow: Identifiable, Hashable {
    var meeting: Meeting
    var latestJob: Job?
    var reviewCount: Int
    var id: Int64 { meeting.id ?? 0 }
}

struct ReplaceResult {
    var segmentsChanged: Int
    var notesChanged: Bool
}

/// 全文搜尋的一筆結果（R9.1）
struct SearchHit: Identifiable, Hashable {
    enum Kind: String { case title, segment, notes, userNotes = "user_notes", screen }
    var meetingId: Int64
    var kind: Kind
    var ref: Int64            // segment 的 id；screen 是文件 id；其他種類是 0
    var snippet: String
    var id: String { "\(meetingId)-\(kind.rawValue)-\(ref)" }
}

final class AppDatabase: @unchecked Sendable {
    let pool: DatabasePool
    /// 參考文件原始檔的資料夾（design §39.1）；nil 時刪除會議、文件不碰檔案（標準答案的暫存資料庫）
    let documentsRoot: URL?

    /// 開啟資料庫；有待執行的 migration 時，先把舊檔備份到 backups/（N3）
    init(path: String, documentsRoot: URL? = nil) throws {
        self.documentsRoot = documentsRoot
        var config = Configuration()
        config.foreignKeysEnabled = true
        pool = try DatabasePool(path: path, configuration: config)
        let migrator = Self.migrator
        let applied = try pool.read { try migrator.appliedIdentifiers($0) }
        let pending = migrator.migrations.filter { !applied.contains($0) }
        if !applied.isEmpty && !pending.isEmpty {
            _ = try pool.writeWithoutTransaction { try $0.checkpoint(.truncate) }
            try FileManager.default.createDirectory(at: Paths.backupsDir, withIntermediateDirectories: true)
            let stamp = ISO8601DateFormatter().string(from: Date()).replacingOccurrences(of: ":", with: "")
            let backup = Paths.backupsDir.appendingPathComponent("shiyin-\(stamp)-before-\(pending[0]).sqlite")
            try FileManager.default.copyItem(at: URL(fileURLWithPath: path), to: backup)
            log.info("database backed up before migration \(pending[0])")
            Self.pruneBackups(in: Paths.backupsDir)
        }
        try migrator.migrate(pool)
    }

    /// 升級前的備份只留最近幾份（design §118.4）：每一份都是整個資料庫，每次有新 migration 的更新就多一份，一直留著會越佔越多。
    /// 檔名開頭是時間（`shiyin-<ISO 時間>-before-…`），照檔名排就是照時間排；不是這個樣子的檔案不動
    static let backupsKept = 3

    static func pruneBackups(in folder: URL) {
        let names = ((try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? [])
            .filter { $0.hasPrefix("shiyin-") && $0.contains("-before-") && $0.hasSuffix(".sqlite") }.sorted()
        for name in names.dropLast(backupsKept) {
            do { try FileManager.default.removeItem(at: folder.appendingPathComponent(name)) }
            catch { log.error("remove old backup failed: \(error.logSummary, privacy: .public)") }
        }
    }

    enum ReadOnlyError: Error {
        /// 還有沒跑的 migration：更新後還沒開過拾音
        case needsUpgrade
        /// 資料庫比這版程式新
        case newerDatabase
    }

    /// 只讀（本地 MCP，design §44.1）：不跑 migration、不備份；資料庫的版本跟這版程式不同就丟出錯誤。
    /// 旁邊沒有 -wal、-shm（拾音上次正常關閉）時唯讀連線打不開（SQLite 14），改用一般連線：一樣只讀，SQLite 自己建那兩個檔
    init(readOnlyPath path: String) throws {
        documentsRoot = nil
        var config = Configuration()
        config.readonly = true
        do {
            pool = try DatabasePool(path: path, configuration: config)
        } catch let error as DatabaseError where error.resultCode == .SQLITE_CANTOPEN {
            config.readonly = false
            pool = try DatabasePool(path: path, configuration: config)
        }
        let migrator = Self.migrator
        let (superseded, completed) = try pool.read { db in
            (try migrator.hasBeenSuperseded(db), try migrator.hasCompletedMigrations(db))
        }
        if superseded { throw ReadOnlyError.newerDatabase }
        if !completed { throw ReadOnlyError.needsUpgrade }
    }

    // MARK: 儲存空間

    func setAudioFile(_ meetingId: Int64, _ filename: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET audio_file = ? WHERE id = ?", arguments: [filename, meetingId])
        }
    }
}
