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
        }
        try migrator.migrate(pool)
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

    private static var migrator: DatabaseMigrator { makeMigrator() }

    /// sidebarKeys：v18 要不要換 UserDefaults 裡側欄的鍵（標準答案在記憶體裡跑 migration 時不能動使用者的設定）
    static func makeMigrator(sidebarKeys: Bool = true) -> DatabaseMigrator {
        var migrator = DatabaseMigrator()
        migrator.registerMigration("v1") { db in
            try db.execute(sql: """
            CREATE TABLE meetings (
              id               INTEGER PRIMARY KEY AUTOINCREMENT,
              title            TEXT NOT NULL DEFAULT '',
              title_locked     INTEGER NOT NULL DEFAULT 0,
              meeting_date     TEXT NOT NULL,
              participants     TEXT NOT NULL DEFAULT '',
              source_filename  TEXT NOT NULL,
              audio_file       TEXT NOT NULL,
              duration_seconds INTEGER,
              notes            TEXT,
              notes_by         TEXT,
              created_at       TEXT NOT NULL,
              updated_at       TEXT NOT NULL
            );
            CREATE TABLE segments (
              id             INTEGER PRIMARY KEY AUTOINCREMENT,
              meeting_id     INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
              seq            INTEGER NOT NULL,
              start          REAL NOT NULL,
              end            REAL NOT NULL,
              text           TEXT NOT NULL,
              low_confidence INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX segments_meeting ON segments(meeting_id, seq);
            CREATE TABLE notes_versions (
              id         INTEGER PRIMARY KEY AUTOINCREMENT,
              meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
              notes      TEXT NOT NULL,
              reason     TEXT NOT NULL,
              created_at TEXT NOT NULL
            );
            CREATE TABLE jobs (
              id          INTEGER PRIMARY KEY AUTOINCREMENT,
              meeting_id  INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
              kind        TEXT NOT NULL,
              status      TEXT NOT NULL,
              payload     TEXT,
              error       TEXT,
              created_at  TEXT NOT NULL,
              started_at  TEXT,
              finished_at TEXT
            );
            CREATE INDEX jobs_status ON jobs(status, id);
            CREATE INDEX jobs_meeting ON jobs(meeting_id, id);
            CREATE TABLE glossary (
              id         INTEGER PRIMARY KEY AUTOINCREMENT,
              term       TEXT NOT NULL UNIQUE,
              created_at TEXT NOT NULL
            );
            """)
        }
        // 第三版（design §4）
        migrator.registerMigration("v2") { db in
            try db.execute(sql: """
            ALTER TABLE meetings ADD COLUMN template_id TEXT NOT NULL DEFAULT 'general';
            ALTER TABLE meetings ADD COLUMN user_notes  TEXT NOT NULL DEFAULT '';
            ALTER TABLE meetings ADD COLUMN source      TEXT NOT NULL DEFAULT 'import';
            ALTER TABLE meetings ADD COLUMN channels    TEXT NOT NULL DEFAULT 'mic';
            ALTER TABLE meetings ADD COLUMN deleted_at  TEXT;
            ALTER TABLE meetings ADD COLUMN folder      TEXT NOT NULL DEFAULT '';
            ALTER TABLE segments ADD COLUMN speaker INTEGER;
            ALTER TABLE segments ADD COLUMN kind TEXT NOT NULL DEFAULT 'final';
            CREATE TABLE speakers (
              meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
              idx        INTEGER NOT NULL,
              name       TEXT NOT NULL,
              PRIMARY KEY (meeting_id, idx)
            );
            CREATE TABLE bookmarks (
              id         INTEGER PRIMARY KEY AUTOINCREMENT,
              meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
              time       REAL NOT NULL,
              label      TEXT NOT NULL DEFAULT ''
            );
            CREATE TABLE templates (
              id         TEXT PRIMARY KEY,
              name       TEXT NOT NULL,
              builtin    INTEGER NOT NULL,
              definition TEXT NOT NULL,
              updated_at TEXT NOT NULL
            );
            CREATE VIRTUAL TABLE search USING fts5(meeting_id UNINDEXED, kind UNINDEXED, ref UNINDEXED, text, tokenize = 'trigram');
            """)
            // 會議紀錄轉成 v2 格式（字串陣列 → 帶時間點的條目，時間點先留空）
            for row in try Row.fetchAll(db, sql: "SELECT id, notes FROM meetings WHERE notes IS NOT NULL") {
                let id: Int64 = row["id"]
                guard let json: String = row["notes"], let notes = try? JSONDecoder().decode(MeetingNotes.self, from: Data(json.utf8))
                else { continue }
                try db.execute(sql: "UPDATE meetings SET notes = ? WHERE id = ?", arguments: [notes.jsonString(), id])
            }
            try Self.rebuildSearch(db)
        }
        // v3（design §16.3）：會議語言，舊會議都是中文
        migrator.registerMigration("v3") { db in
            try db.execute(sql: "ALTER TABLE meetings ADD COLUMN language TEXT NOT NULL DEFAULT 'zh'")
        }
        // 3.2：分聲道轉錄記錄每段來自哪個聲道（design §17.3）
        migrator.registerMigration("v4") { db in
            try db.execute(sql: "ALTER TABLE segments ADD COLUMN channel INTEGER")
        }
        // 3.2：逐字稿校正建議（design §17.4），段落重新轉錄時一起刪掉；詞彙表建議被忽略的詞（§17.5）
        migrator.registerMigration("v5") { db in
            try db.execute(sql: """
                CREATE TABLE corrections (
                  id         INTEGER PRIMARY KEY AUTOINCREMENT,
                  meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                  segment_id INTEGER NOT NULL REFERENCES segments(id) ON DELETE CASCADE,
                  original   TEXT NOT NULL,
                  suggestion TEXT NOT NULL,
                  reason     TEXT NOT NULL DEFAULT '',
                  status     TEXT NOT NULL DEFAULT 'pending',
                  created_at TEXT NOT NULL
                );
                CREATE INDEX corrections_meeting ON corrections(meeting_id);
                CREATE TABLE glossary_dismissed (term TEXT PRIMARY KEY COLLATE NOCASE);
                """)
        }
        // 3.4.1：工作執行時拾音意外結束的次數（design §20.5）；搜尋表的 rowid 改成可以推算，重建索引（§20.11）
        migrator.registerMigration("v6") { db in
            try db.execute(sql: "ALTER TABLE jobs ADD COLUMN crashes INTEGER NOT NULL DEFAULT 0")
            try Self.rebuildSearch(db)
        }
        // 3.5（design §21.1）：草稿紀錄、聲紋、猜說話者、提問、編輯草稿、回報問題用的錯誤種類
        migrator.registerMigration("v7") { db in
            try db.execute(sql: """
                ALTER TABLE meetings ADD COLUMN notes_draft INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE meetings ADD COLUMN transcribed_with TEXT NOT NULL DEFAULT '';
                ALTER TABLE jobs ADD COLUMN error_kind TEXT;
                CREATE TABLE people (
                  id         INTEGER PRIMARY KEY AUTOINCREMENT,
                  name       TEXT NOT NULL UNIQUE COLLATE NOCASE,
                  created_at TEXT NOT NULL
                );
                ALTER TABLE speakers ADD COLUMN name_source TEXT NOT NULL DEFAULT 'default';
                ALTER TABLE speakers ADD COLUMN person_id INTEGER REFERENCES people(id) ON DELETE SET NULL;
                ALTER TABLE speakers ADD COLUMN embedding BLOB;
                ALTER TABLE speakers ADD COLUMN speech_seconds REAL NOT NULL DEFAULT 0;
                ALTER TABLE speakers ADD COLUMN audio_source TEXT NOT NULL DEFAULT 'mix';
                ALTER TABLE speakers ADD COLUMN suggested_name TEXT;
                ALTER TABLE speakers ADD COLUMN suggestion_reason TEXT;
                ALTER TABLE speakers ADD COLUMN suggestion_time TEXT;
                UPDATE speakers SET name_source = 'manual'
                  WHERE name NOT GLOB '說話者 [0-9]*' AND name NOT GLOB 'Speaker [0-9]*' AND name NOT GLOB '話者 [0-9]*';
                CREATE TABLE voiceprints (
                  id           INTEGER PRIMARY KEY AUTOINCREMENT,
                  person_id    INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
                  embedding    BLOB NOT NULL,
                  audio_source TEXT NOT NULL,
                  meeting_id   INTEGER REFERENCES meetings(id) ON DELETE SET NULL,
                  speaker_idx  INTEGER,
                  created_at   TEXT NOT NULL
                );
                CREATE INDEX voiceprints_person ON voiceprints(person_id);
                CREATE TABLE questions (
                  id         INTEGER PRIMARY KEY AUTOINCREMENT,
                  meeting_id INTEGER REFERENCES meetings(id) ON DELETE CASCADE,
                  scope      TEXT NOT NULL DEFAULT '',
                  question   TEXT NOT NULL,
                  answer     TEXT NOT NULL,
                  provider   TEXT NOT NULL,
                  created_at TEXT NOT NULL
                );
                CREATE INDEX questions_meeting ON questions(meeting_id, id);
                CREATE TABLE drafts (
                  meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                  key        TEXT NOT NULL,
                  text       TEXT NOT NULL,
                  updated_at TEXT NOT NULL,
                  PRIMARY KEY (meeting_id, key)
                );
                """)
        }
        // 說話者辨識至少分出幾個人（design §23.2、R22.3）
        migrator.registerMigration("v8") { db in
            try db.execute(sql: "ALTER TABLE meetings ADD COLUMN min_speakers INTEGER")
        }
        // 說話者的修正、分不準的提示（design §24.1）
        migrator.registerMigration("v9") { db in
            try db.execute(sql: """
                ALTER TABLE segments ADD COLUMN speaker_manual INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE meetings ADD COLUMN speaker_check REAL;
                ALTER TABLE meetings ADD COLUMN speaker_hint_dismissed INTEGER NOT NULL DEFAULT 0;
                CREATE TABLE speaker_undo (
                  meeting_id INTEGER PRIMARY KEY REFERENCES meetings(id) ON DELETE CASCADE,
                  snapshot   TEXT NOT NULL,
                  label      TEXT NOT NULL,
                  created_at TEXT NOT NULL
                );
                """)
        }
        // 會議的參考文件（design §39.1、R61）
        migrator.registerMigration("v10") { db in
            try db.execute(sql: """
                CREATE TABLE documents (
                  id         INTEGER PRIMARY KEY AUTOINCREMENT,
                  meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                  name       TEXT NOT NULL,
                  file       TEXT NOT NULL,
                  kind       TEXT NOT NULL,
                  pages      TEXT NOT NULL,
                  ocr        INTEGER NOT NULL DEFAULT 0,
                  created_at TEXT NOT NULL
                );
                CREATE INDEX documents_meeting ON documents(meeting_id, id);
                """)
        }
        // 精簡逐字稿（R96、design §70）：一句一列；句子刪掉（重新轉錄、刪除一句）時跟著刪，
        // 句子的文字改了（編輯、校正、用詞修正、拆句）時刪掉那一句的精簡版，畫面上回到原文
        migrator.registerMigration("v11") { db in
            try db.execute(sql: """
                CREATE TABLE clean_lines (
                  segment_id INTEGER PRIMARY KEY REFERENCES segments(id) ON DELETE CASCADE,
                  text       TEXT NOT NULL
                );
                CREATE TRIGGER clean_lines_text AFTER UPDATE OF text ON segments
                BEGIN
                  DELETE FROM clean_lines WHERE segment_id = NEW.id;
                END;
                """)
        }
        // 資料夾自動歸類、定期會議（design §72、§73；定期會議 v14 拿掉）
        migrator.registerMigration("v12") { db in
            try db.execute(sql: """
                CREATE TABLE series (
                  id             INTEGER PRIMARY KEY AUTOINCREMENT,
                  name           TEXT NOT NULL,
                  weekday        INTEGER NOT NULL,
                  minute         INTEGER,
                  interval_weeks INTEGER NOT NULL DEFAULT 1,
                  people         TEXT NOT NULL DEFAULT '[]',
                  created_at     TEXT NOT NULL
                );
                CREATE TABLE series_rejected (
                  key        TEXT PRIMARY KEY,
                  created_at TEXT NOT NULL
                );
                CREATE TABLE folder_rules (
                  folder      TEXT PRIMARY KEY,
                  keywords    TEXT NOT NULL DEFAULT '[]',
                  people      TEXT NOT NULL DEFAULT '[]',
                  template_id TEXT,
                  series_id   INTEGER REFERENCES series(id) ON DELETE SET NULL,
                  created_at  TEXT NOT NULL
                );
                ALTER TABLE meetings ADD COLUMN folder_decided INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE meetings ADD COLUMN series_id INTEGER REFERENCES series(id) ON DELETE SET NULL;
                CREATE INDEX meetings_series ON meetings(series_id);
                """)
        }
        // 資料夾自己存在，可以是空的（R104、design §78）：現有會議的資料夾、有自動加入條件的資料夾都放進去
        migrator.registerMigration("v13") { db in
            try db.execute(sql: """
                CREATE TABLE folders (
                  name       TEXT PRIMARY KEY,
                  created_at TEXT NOT NULL
                );
                INSERT OR IGNORE INTO folders (name, created_at) SELECT DISTINCT folder, ? FROM meetings WHERE folder <> '';
                INSERT OR IGNORE INTO folders (name, created_at) SELECT folder, created_at FROM folder_rules;
                """, arguments: [Clock.now()])
        }
        // 拿掉定期會議（R99、design §73、D177）：每個定期會議換成同名的資料夾，裡面不在資料夾的會議移進去；
        // 資料夾條件的定期會議拿掉（條件都空了就刪掉）。表、欄位留著不用（拿掉有外鍵的欄位要重建整張 meetings）
        migrator.registerMigration("v14") { db in
            var names: [Int64: String] = [:]
            for row in try Row.fetchAll(db, sql: "SELECT id, name FROM series ORDER BY id") {
                let id: Int64 = row["id"]
                let name = (row["name"] as String? ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                guard !name.isEmpty else { continue }
                names[id] = name
                try db.execute(sql: "INSERT OR IGNORE INTO folders (name, created_at) VALUES (?, ?)", arguments: [name, Clock.now()])
                try db.execute(sql: "UPDATE meetings SET folder = ?, folder_decided = 1 WHERE series_id = ? AND folder = ''",
                               arguments: [name, id])
            }
            try db.execute(sql: """
                UPDATE folder_rules SET series_id = NULL;
                DELETE FROM folder_rules WHERE keywords = '[]' AND people = '[]' AND template_id IS NULL;
                UPDATE meetings SET series_id = NULL WHERE series_id IS NOT NULL;
                DELETE FROM series;
                DELETE FROM series_rejected;
                """)
            if !names.isEmpty { Self.replaceSeriesKeys(names) }
        }
        // 編輯會議的快照（R107.8、design §81.3）：第一次編輯前的樣子，最後一次編輯後留 30 天
        migrator.registerMigration("v15") { db in
            try db.execute(sql: """
                CREATE TABLE meeting_edits (
                  meeting_id  INTEGER PRIMARY KEY REFERENCES meetings(id) ON DELETE CASCADE,
                  snapshot    TEXT NOT NULL,
                  audio_file  TEXT NOT NULL,
                  split_into  TEXT NOT NULL DEFAULT '[]',
                  merged_from TEXT NOT NULL DEFAULT '[]',
                  created_at  TEXT NOT NULL,
                  edited_at   TEXT NOT NULL
                );
                """)
        }
        // 會議中的畫面（R109、design §83.1）：有錄音時間的文件
        migrator.registerMigration("v16") { db in
            try db.execute(sql: "ALTER TABLE documents ADD COLUMN at REAL")
        }
        // 版本紀錄記下用的範本（R115、design §89）
        migrator.registerMigration("v17") { db in
            try db.execute(sql: "ALTER TABLE meetings ADD COLUMN notes_template TEXT")
            try db.execute(sql: "ALTER TABLE notes_versions ADD COLUMN template_id TEXT")
        }
        // 資料夾用 id 辨識（R118、design §92.1、D200）：會議、條件記 folder_id，名字只在 folders；兩平台同一段 SQL
        migrator.registerMigration("v18") { db in
            try db.execute(sql: Self.folderIdsSQL)
            let ids = try Row.fetchAll(db, sql: "SELECT id, name FROM folders")
                .reduce(into: [String: Int64]()) { $0[$1["name"]] = $1["id"] }
            if sidebarKeys && !ids.isEmpty { Self.replaceFolderKeys(ids) }
        }
        // 先轉錄這場（design §96.1、R122）：排隊的順序，大的先、一樣的照 id
        migrator.registerMigration("v19") { db in
            try db.execute(sql: Self.jobPrioritySQL)
        }
        // 詞彙表的群組（design §100.1、R126）：像標籤，一個詞可以在好幾組
        migrator.registerMigration("v20") { db in
            try db.execute(sql: Self.glossaryGroupsSQL)
        }
        // 透過企業伺服器分享會議（design §99.3、R125）：匯入的分享是誰分享的、這場分享過的 id
        migrator.registerMigration("v21") { db in
            try db.execute(sql: Self.meetingSharesSQL)
        }
        // 匯入的是哪一個分享（design §99.3、R125.5）：再匯入時找之前那份
        migrator.registerMigration("v22") { db in
            try db.execute(sql: Self.sharedIdSQL)
        }
        // 不要用這場這位說話者的聲音認人（design §104.1、R130）
        migrator.registerMigration("v23") { db in
            try db.execute(sql: Self.learnVoiceSQL)
        }
        // 麥克風暫停的時段（design §90.2、R116.7）：逐字稿標示用
        migrator.registerMigration("v24") { db in
            try db.execute(sql: Self.micPausesSQL)
        }
        return migrator
    }

    /// migration v23 的 SQL（design §104.1；Windows 的 MigrationSql.V23 逐字相同）
    nonisolated static let micPausesSQL = """
        CREATE TABLE mic_pauses (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
            start      REAL NOT NULL,
            end        REAL NOT NULL
        );
        CREATE INDEX mic_pauses_meeting ON mic_pauses(meeting_id);
        """

    /// 這場麥克風暫停的時段（R116.7）：整場換掉
    func setMicPauses(_ meetingId: Int64, _ pauses: [Recorder.MicPause]) throws {
        try pool.write { db in
            try db.execute(sql: "DELETE FROM mic_pauses WHERE meeting_id = ?", arguments: [meetingId])
            for pause in pauses {
                try db.execute(sql: "INSERT INTO mic_pauses (meeting_id, start, end) VALUES (?, ?, ?)",
                               arguments: [meetingId, pause.start, pause.end ?? pause.start])
            }
        }
    }

    func micPauses(_ meetingId: Int64) throws -> [Recorder.MicPause] {
        try pool.read { db in
            try Row.fetchAll(db, sql: "SELECT start, end FROM mic_pauses WHERE meeting_id = ? ORDER BY start", arguments: [meetingId])
                .map { Recorder.MicPause(start: $0["start"], end: $0["end"]) }
        }
    }

    nonisolated static let learnVoiceSQL = """
        ALTER TABLE speakers ADD COLUMN learn_voice INTEGER NOT NULL DEFAULT 1;
        """

    /// migration v21 的 SQL（design §99.3；Windows 的 MigrationSql.V21 逐字相同）
    nonisolated static let meetingSharesSQL = """
        ALTER TABLE meetings ADD COLUMN shared_from TEXT;
        CREATE TABLE meeting_shares (
          meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
          server     TEXT NOT NULL,
          share_id   TEXT NOT NULL,
          created_at TEXT NOT NULL,
          PRIMARY KEY (server, share_id)
        );
        CREATE INDEX meeting_shares_meeting ON meeting_shares(meeting_id);
        """

    /// migration v22 的 SQL（design §99.3；Windows 的 MigrationSql.V22 逐字相同）
    nonisolated static let sharedIdSQL = "ALTER TABLE meetings ADD COLUMN shared_id TEXT;"

    /// migration v20 的 SQL（design §100.1；Windows 的 MigrationSql.V20 逐字相同）
    nonisolated static let glossaryGroupsSQL = """
        CREATE TABLE glossary_groups (
          id         INTEGER PRIMARY KEY AUTOINCREMENT,
          name       TEXT NOT NULL UNIQUE COLLATE NOCASE,
          created_at TEXT NOT NULL
        );
        CREATE TABLE glossary_group_terms (
          group_id INTEGER NOT NULL REFERENCES glossary_groups(id) ON DELETE CASCADE,
          term_id  INTEGER NOT NULL REFERENCES glossary(id) ON DELETE CASCADE,
          PRIMARY KEY (group_id, term_id)
        );
        CREATE INDEX glossary_group_terms_term ON glossary_group_terms(term_id);
        """

    /// migration v19 的 SQL（design §96.1；Windows 的 MigrationSql.V19 逐字相同）
    nonisolated static let jobPrioritySQL = "ALTER TABLE jobs ADD COLUMN priority INTEGER NOT NULL DEFAULT 0"

    /// migration v18 的 SQL（design §92.1；Windows 的 MigrationSql.V18 逐字相同）
    nonisolated static let folderIdsSQL = """
        ALTER TABLE folders RENAME TO folders_old;
        ALTER TABLE folder_rules RENAME TO folder_rules_old;
        CREATE TABLE folders (
          id         INTEGER PRIMARY KEY AUTOINCREMENT,
          name       TEXT NOT NULL UNIQUE,
          created_at TEXT NOT NULL
        );
        -- id 的順序要兩平台一樣：先資料夾表，再會議用到的、條件的（照建立時間、名字）；用 NOT IN 跳過已經有的（INSERT OR IGNORE 會把 id 用掉，留下空號）
        INSERT INTO folders (name, created_at) SELECT name, created_at FROM folders_old ORDER BY created_at, name;
        INSERT INTO folders (name, created_at)
          SELECT folder, MIN(created_at) FROM meetings WHERE folder <> '' AND folder NOT IN (SELECT name FROM folders)
          GROUP BY folder ORDER BY MIN(created_at), folder;
        INSERT INTO folders (name, created_at)
          SELECT folder, created_at FROM folder_rules_old WHERE folder NOT IN (SELECT name FROM folders) ORDER BY created_at, folder;
        CREATE TABLE folder_rules (
          folder_id   INTEGER PRIMARY KEY REFERENCES folders(id) ON DELETE CASCADE,
          keywords    TEXT NOT NULL DEFAULT '[]',
          people      TEXT NOT NULL DEFAULT '[]',
          template_id TEXT,
          series_id   INTEGER REFERENCES series(id) ON DELETE SET NULL,
          created_at  TEXT NOT NULL
        );
        INSERT INTO folder_rules (folder_id, keywords, people, template_id, series_id, created_at)
          SELECT f.id, r.keywords, r.people, r.template_id, r.series_id, r.created_at FROM folder_rules_old r JOIN folders f ON f.name = r.folder;
        ALTER TABLE meetings ADD COLUMN folder_id INTEGER REFERENCES folders(id) ON DELETE SET NULL;
        UPDATE meetings SET folder_id = (SELECT id FROM folders WHERE name = meetings.folder) WHERE folder <> '';
        ALTER TABLE meetings DROP COLUMN folder;
        DROP TABLE folders_old;
        DROP TABLE folder_rules_old;
        CREATE INDEX meetings_folder ON meetings(folder_id);
        """

    /// 側欄展開、排序的鍵（UserDefaults）：folder:<名稱> 換成 folderid:<id>（migration v18、design §92.1）；
    /// 找不到的名字留著不動（可能是別的 SHIYIN_HOME 的資料夾），換完重複的留前面的
    nonisolated static func replaceFolderKeys(_ ids: [String: Int64]) {
        let defaults = UserDefaults.standard
        for key in [AppSettings.sidebarExpandedKey, AppSettings.sidebarOrderKey] {
            guard let list = defaults.stringArray(forKey: key), list.contains(where: { $0.hasPrefix("folder:") }) else { continue }
            var seen = Set<String>()
            let replaced = list.map { item -> String in
                guard item.hasPrefix("folder:"), let id = ids[String(item.dropFirst("folder:".count))] else { return item }
                return "folderid:\(id)"
            }.filter { seen.insert($0).inserted }
            defaults.set(replaced, forKey: key)
        }
        // 依資料夾分組時每一組的收合（group:folder-<名稱> → group:folder-<id>；不在資料夾的那組 group:folder- → group:folder-none）
        if let list = defaults.stringArray(forKey: AppSettings.sidebarCollapsedKey), list.contains(where: { $0.hasPrefix("group:folder-") }) {
            let replaced = list.map { item -> String in
                guard item.hasPrefix("group:folder-") else { return item }
                let name = String(item.dropFirst("group:folder-".count))
                if name.isEmpty { return "group:folder-none" }
                return ids[name].map { "group:folder-\($0)" } ?? item
            }
            defaults.set(Array(Set(replaced)).sorted(), forKey: AppSettings.sidebarCollapsedKey)
        }
    }

    /// 側欄展開、排序的鍵（UserDefaults）：series:<id> 換成 folder:<名稱>（migration v14）；換完跟原本的資料夾重複時留前面的
    nonisolated static func replaceSeriesKeys(_ names: [Int64: String]) {
        let defaults = UserDefaults.standard
        for key in [AppSettings.sidebarExpandedKey, AppSettings.sidebarOrderKey] {
            guard let list = defaults.stringArray(forKey: key), list.contains(where: { $0.hasPrefix("series:") }) else { continue }
            var seen = Set<String>()
            let replaced = list.compactMap { item -> String? in
                guard item.hasPrefix("series:") else { return item }
                return Int64(item.dropFirst("series:".count)).flatMap { names[$0] }.map { "folder:" + $0 }
            }.filter { seen.insert($0).inserted }
            defaults.set(replaced, forKey: key)
        }
    }

    // MARK: 會議

    func meetingRows(trash: Bool = false) throws -> [MeetingRow] {
        try pool.read { db in
            let meetings = try Meeting
                .filter(trash ? Column("deleted_at") != nil : Column("deleted_at") == nil)
                .order(sql: "meeting_date DESC, id DESC").fetchAll(db)
            // 背景的輔助工作（壓縮、逐字稿校正、猜說話者、重新辨識說話者）不算會議的狀態（design §21.2、§23.3）
            let auxiliary = JobKind.allCases.filter(\.isAuxiliary).map { "'\($0.rawValue)'" }.joined(separator: ", ")
            let latest = try Job.fetchAll(db, sql: "SELECT * FROM jobs WHERE id IN (SELECT MAX(id) FROM jobs WHERE kind NOT IN (\(auxiliary)) GROUP BY meeting_id)")
            let byMeeting = Dictionary(uniqueKeysWithValues: latest.map { ($0.meetingId, $0) })
            // 待確認的題數也算說話者的建議（R33.3）
            let speakerQuestions = Dictionary(uniqueKeysWithValues: try Row.fetchAll(db, sql: """
                SELECT meeting_id, COUNT(*) AS n FROM speakers WHERE name_source = 'default' AND suggested_name IS NOT NULL GROUP BY meeting_id
                """).map { (Int64($0["meeting_id"] as Int64), Int($0["n"] as Int64)) })
            return meetings.map { m in
                MeetingRow(meeting: m, latestJob: byMeeting[m.id ?? 0],
                           reviewCount: (m.decodedNotes?.reviewItems.count ?? 0) + (speakerQuestions[m.id ?? 0] ?? 0))
            }
        }
    }

    /// 清單上的一列（同 meetingRows 的算法）：只改了一場的說話者、紀錄時換掉那一列，不用整份重讀
    func meetingRow(_ id: Int64) throws -> MeetingRow? {
        try pool.read { db in
            guard let meeting = try Meeting.fetchOne(db, key: id) else { return nil }
            let auxiliary = JobKind.allCases.filter(\.isAuxiliary).map { "'\($0.rawValue)'" }.joined(separator: ", ")
            let latest = try Job.fetchOne(db, sql: "SELECT * FROM jobs WHERE meeting_id = ? AND kind NOT IN (\(auxiliary)) ORDER BY id DESC LIMIT 1",
                                          arguments: [id])
            let speakerQuestions = try Int.fetchOne(db, sql: """
                SELECT COUNT(*) FROM speakers WHERE meeting_id = ? AND name_source = 'default' AND suggested_name IS NOT NULL
                """, arguments: [id]) ?? 0
            return MeetingRow(meeting: meeting, latestJob: latest,
                              reviewCount: (meeting.decodedNotes?.reviewItems.count ?? 0) + speakerQuestions)
        }
    }

    func meeting(_ id: Int64) throws -> Meeting? {
        try pool.read { db in try Meeting.fetchOne(db, key: id) }
    }

    func segments(_ meetingId: Int64, kind: String = "final") throws -> [Segment] {
        try pool.read { db in
            try Segment.filter(Column("meeting_id") == meetingId && Column("kind") == kind).order(Column("seq")).fetchAll(db)
        }
    }

    /// 只讀這幾段（改一段文字、接受校正之後，design §21.12）
    func segments(ids: [Int64]) throws -> [Segment] {
        try pool.read { db in try Segment.filter(ids.contains(Column("id"))).fetchAll(db) }
    }

    func versionCount(_ meetingId: Int64) throws -> Int {
        try pool.read { db in try NotesVersion.filter(Column("meeting_id") == meetingId).fetchCount(db) }
    }

    func latestJob(_ meetingId: Int64) throws -> Job? {
        try pool.read { db in
            try Job.filter(Column("meeting_id") == meetingId && !JobKind.allCases.filter(\.isAuxiliary).map(\.rawValue).contains(Column("kind")))
                .order(Column("id").desc).fetchOne(db)
        }
    }

    /// 最後一次完成的轉錄只做到第幾秒（沒人說話太久而自動停止，design §35.3）；轉錄了全部是 nil
    func transcribedUntil(_ meetingId: Int64) throws -> Double? {
        try pool.read { db in
            let payload = try String.fetchOne(db, sql: """
                SELECT payload FROM jobs WHERE meeting_id = ? AND kind = 'transcribe' AND status = 'done' ORDER BY id DESC LIMIT 1
                """, arguments: [meetingId])
            return payload.flatMap { try? JSONDecoder().decode(TranscribePayload.self, from: Data($0.utf8)) }?.until
        }
    }

    /// 建立會議並給定錄音檔名（需要先拿到 id 才能命名，所以在同一個交易裡做兩步）
    func insertMeeting(_ meeting: Meeting, audioExtension: String?) throws -> Meeting {
        try pool.write { db in
            var m = meeting
            try m.insert(db)
            if let audioExtension { m.audioFile = "\(m.id!).\(audioExtension)" }
            try m.update(db)
            try Self.index(db, meetingId: m.id!, kind: .title, ref: 0, text: m.displayTitle)
            return m
        }
    }

    func updateMeeting(_ meeting: Meeting) throws {
        try pool.write { db in
            var m = meeting
            m.updatedAt = Clock.now()
            try m.update(db)
            try Self.index(db, meetingId: m.id!, kind: .title, ref: 0, text: m.displayTitle)
            try Self.index(db, meetingId: m.id!, kind: .userNotes, ref: 0, text: m.userNotes)
        }
    }

    /// 移進資料夾（R9.2）；folderId 是 nil 時移出資料夾
    func setFolder(_ ids: [Int64], folderId: Int64?) throws {
        guard !ids.isEmpty else { return }
        try pool.write { db in
            for id in ids {
                // 自己移進、移出資料夾後不再自動放、不再建議（design §72）
                try db.execute(sql: "UPDATE meetings SET folder_id = ?, folder_decided = 1, updated_at = ? WHERE id = ?", arguments: [folderId, Clock.now(), id])
            }
        }
    }

    /// 建一個資料夾（R104）：已經有這個名字就回傳那一個的 id
    @discardableResult
    func createFolder(_ name: String) throws -> Int64 {
        try pool.write { db in try Self.folderId(db, creating: name) }
    }

    nonisolated static func folderId(_ db: Database, creating name: String) throws -> Int64 {
        if let id = try Int64.fetchOne(db, sql: "SELECT id FROM folders WHERE name = ?", arguments: [name]) { return id }
        try db.execute(sql: "INSERT INTO folders (name, created_at) VALUES (?, ?)", arguments: [name, Clock.now()])
        return db.lastInsertedRowID
    }

    /// 資料夾的名字（MCP、背景工作用；畫面用 AppModel.folderName）；nil、找不到時 nil
    func folderName(_ id: Int64?) throws -> String? {
        guard let id else { return nil }
        return try pool.read { db in try String.fetchOne(db, sql: "SELECT name FROM folders WHERE id = ?", arguments: [id]) }
    }

    /// 所有資料夾（會議都移走了也還在，R104）
    func folders() throws -> [Folder] {
        try pool.read { db in try Folder.order(Column("id")).fetchAll(db) }
    }

    /// 重新命名（design §92.2）：跟別的資料夾同名時合併進那一個（會議移過去；那一個沒有條件就帶過去，有就用它的），
    /// 回傳最後留下的資料夾 id
    @discardableResult
    func renameFolder(_ id: Int64, to name: String) throws -> Int64 {
        guard !name.isEmpty else { return id }
        return try pool.write { db in
            guard let target = try Int64.fetchOne(db, sql: "SELECT id FROM folders WHERE name = ? AND id <> ?", arguments: [name, id]) else {
                try db.execute(sql: "UPDATE folders SET name = ? WHERE id = ?", arguments: [name, id])
                return id
            }
            try db.execute(sql: "UPDATE meetings SET folder_id = ?, updated_at = ? WHERE folder_id = ?", arguments: [target, Clock.now(), id])
            let targetHasRule = try Bool.fetchOne(db, sql: "SELECT 1 FROM folder_rules WHERE folder_id = ?", arguments: [target]) ?? false
            if !targetHasRule {
                try db.execute(sql: "UPDATE folder_rules SET folder_id = ? WHERE folder_id = ?", arguments: [target, id])
            }
            // 條件還掛在這個資料夾上的話跟著刪（ON DELETE CASCADE）
            try db.execute(sql: "DELETE FROM folders WHERE id = ?", arguments: [id])
            return target
        }
    }

    /// 刪除資料夾：會議留著、移回「不在資料夾」（垃圾桶裡的也是），條件一起刪
    func deleteFolder(_ id: Int64) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET folder_id = NULL, updated_at = ? WHERE folder_id = ?", arguments: [Clock.now(), id])
            try db.execute(sql: "DELETE FROM folders WHERE id = ?", arguments: [id])
        }
    }

    /// 錄音中途當掉、連錄音檔都沒有的會議（design §20.6）
    func emptyRecordingMeetings() throws -> [Int64] {
        try pool.read { db in
            try Int64.fetchAll(db, sql: "SELECT id FROM meetings WHERE source = 'recording' AND audio_file = '' AND deleted_at IS NULL")
        }
    }

    /// 永久刪除（垃圾桶清除或使用者確認）；參考文件的原始檔一起刪（design §39.1）
    func deleteMeeting(_ id: Int64) throws {
        let files = try pool.write { db -> [String] in
            let documents = try MeetingDocument.filter(Column("meeting_id") == id).fetchAll(db)
            let files = documents.map(\.file)
            // 段落、畫面會跟著會議刪掉（ON DELETE CASCADE），所以先刪索引
            try Self.unindexSegments(db, meetingId: id)
            try Self.unindexMeeting(db, meetingId: id)
            for screen in documents where screen.isScreen {
                try db.execute(sql: "DELETE FROM search WHERE rowid = ?", arguments: [Self.screenRowidBase + screen.id!])
            }
            _ = try Meeting.deleteOne(db, key: id)
            return files
        }
        files.forEach(removeDocumentFile)
    }

    /// 從 cut 秒分成兩場（R90、design §64）：開始時間 ≥ cut 的段落、標記重點搬到新的一場，時間減 cut；說話者兩邊各留有段落的，
    /// 只在新的一場說話的人，聲紋改指新的一場。audioExtension 是切好的錄音的副檔名（兩場相同，原本那場的檔名跟著換，D172）。
    /// 回傳新的一場（錄音檔名已經給好，檔案由呼叫的人搬）
    func splitMeeting(_ id: Int64, at cut: Double, title: String, audioExtension: String?) throws -> Meeting? {
        try pool.write { db in try Self.splitMeeting(db, id, at: cut, title: title, audioExtension: audioExtension) }
    }

    /// 同上，在呼叫的人的交易裡（編輯會議套用時一起分，design §81.1）
    static func splitMeeting(_ db: Database, _ id: Int64, at cut: Double, title: String, audioExtension: String?) throws -> Meeting? {
        guard var original = try Meeting.fetchOne(db, key: id) else { return nil }
        // 麥克風暫停的標示（design §90.2）：分成兩場後時間對不上，拿掉
        try db.execute(sql: "DELETE FROM mic_pauses WHERE meeting_id = ?", arguments: [id])
        var meeting = original
        meeting.id = nil
        meeting.sharedId = nil   // 分出來的是自己做的，再匯入時「取代」不碰它（design §99.4）
        meeting.title = title
        meeting.audioFile = ""
        meeting.notes = nil
        meeting.notesBy = nil
        meeting.notesDraft = 0
        meeting.userNotes = ""
        meeting.speakerHintDismissed = false
        meeting.durationSeconds = original.durationSeconds.map { max(0, $0 - Int(cut.rounded())) }
        let started = ISO8601DateFormatter().date(from: original.createdAt) ?? Date()
        meeting.createdAt = ISO8601DateFormatter().string(from: started.addingTimeInterval(cut))
        meeting.updatedAt = Clock.now()
        try meeting.insert(db)
        let newId = meeting.id!
        if let audioExtension {
            meeting.audioFile = "\(newId).\(audioExtension)"
            try meeting.update(db)
        }
        try index(db, meetingId: newId, kind: .title, ref: 0, text: meeting.displayTitle)

        let moved = try Segment.filter(Column("meeting_id") == id && Column("start") >= cut).order(Column("seq")).fetchAll(db).compactMap(\.id)
        for (seq, segmentId) in moved.enumerated() {
            try db.execute(sql: "UPDATE segments SET meeting_id = ?, seq = ?, start = MAX(0, start - ?), end = MAX(0, end - ?) WHERE id = ?",
                           arguments: [newId, seq, cut, cut, segmentId])
        }
        for chunk in stride(from: 0, to: moved.count, by: 500).map({ Array(moved[$0..<min($0 + 500, moved.count)]) }) {
            let marks = chunk.map { _ in "?" }.joined(separator: ",")
            try db.execute(sql: "UPDATE corrections SET meeting_id = ? WHERE segment_id IN (\(marks))", arguments: StatementArguments([newId] + chunk))
            try db.execute(sql: "UPDATE search SET meeting_id = ? WHERE rowid IN (\(marks))", arguments: StatementArguments([newId] + chunk))
        }
        try db.execute(sql: "UPDATE bookmarks SET meeting_id = ?, time = MAX(0, time - ?) WHERE meeting_id = ? AND time >= ?",
                       arguments: [newId, cut, id, cut])
        // 會議中的畫面（design §83.7）：切點之後的搬到新的一場（檔案在 documents/<id>/，id 不變不用搬）
        try db.execute(sql: "UPDATE documents SET meeting_id = ?, at = MAX(0, at - ?) WHERE meeting_id = ? AND at IS NOT NULL AND at >= ?",
                       arguments: [newId, cut, id, cut])
        try db.execute(sql: "UPDATE search SET meeting_id = ? WHERE rowid IN (SELECT ? + id FROM documents WHERE meeting_id = ? AND at IS NOT NULL)",
                       arguments: [newId, screenRowidBase, newId])

        func speaks(_ meetingId: Int64, _ idx: Int) throws -> Bool {
            try Bool.fetchOne(db, sql: "SELECT EXISTS (SELECT 1 FROM segments WHERE meeting_id = ? AND speaker = ?)", arguments: [meetingId, idx]) ?? false
        }
        for var speaker in try SpeakerName.filter(Column("meeting_id") == id).fetchAll(db) {
            if try !speaks(id, speaker.idx), try speaks(newId, speaker.idx) {
                try db.execute(sql: "UPDATE voiceprints SET meeting_id = ? WHERE meeting_id = ? AND speaker_idx = ?", arguments: [newId, id, speaker.idx])
            }
            speaker.meetingId = newId
            try speaker.insert(db)
        }
        try removeEmptySpeakers(db, meetingId: id)
        try removeEmptySpeakers(db, meetingId: newId)

        original.durationSeconds = Int(cut.rounded())
        if let audioExtension { original.audioFile = "\(id).\(audioExtension)" }
        original.updatedAt = Clock.now()
        try original.update(db)
        // 段落換了，說話者的復原對不上（design §24.2）
        try db.execute(sql: "DELETE FROM speaker_undo WHERE meeting_id = ?", arguments: [id])
        return meeting
    }

    /// 這場會議有沒有排隊中或執行中的工作（任何種類，含壓縮、校正這些輔助工作）
    func hasActiveJobs(_ meetingId: Int64) throws -> Bool {
        try pool.read { db in
            try Job.filter(Column("meeting_id") == meetingId
                           && [JobStatus.queued.rawValue, JobStatus.running.rawValue].contains(Column("status"))).fetchCount(db) > 0
        }
    }

    /// 移到垃圾桶或還原（R9.3）
    func setTrashed(_ id: Int64, _ trashed: Bool) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET deleted_at = ? WHERE id = ?", arguments: [trashed ? Clock.now() : nil, id])
        }
    }

    func expiredTrash(olderThan days: Int) throws -> [Meeting] {
        let cutoff = ISO8601DateFormatter().string(from: Date().addingTimeInterval(-Double(days) * 86_400))
        return try pool.read { db in
            try Meeting.filter(Column("deleted_at") != nil && Column("deleted_at") < cutoff).fetchAll(db)
        }
    }

    /// 只改一個欄位（範本、會議語言）。不要用 updateMeeting 整列寫回：畫面上的 Meeting 可能是舊的（例如筆記另外存過），會把別的欄位蓋回去
    func setTemplate(_ id: Int64, templateId: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET template_id = ?, updated_at = ? WHERE id = ?", arguments: [templateId, Clock.now(), id])
        }
    }

    func setLanguage(_ id: Int64, _ language: MeetingLanguage) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET language = ?, updated_at = ? WHERE id = ?", arguments: [language.rawValue, Clock.now(), id])
        }
    }

    func updateInfo(_ id: Int64, title: String, date: String, participants: String) throws {
        try pool.write { db in
            guard var m = try Meeting.fetchOne(db, key: id) else { return }
            if m.title != title { m.titleLocked = true }
            m.title = title
            m.meetingDate = date
            m.participants = participants
            m.updatedAt = Clock.now()
            try m.update(db)
            try Self.index(db, meetingId: id, kind: .title, ref: 0, text: m.displayTitle)
        }
    }

    // MARK: 逐字稿

    /// 「說話者 1」「Speaker 1」「話者 1」這種預設名稱
    static func isDefaultSpeakerName(_ name: String) -> Bool {
        (try? defaultSpeakerPattern.wholeMatch(in: name)) != nil
    }

    /// 語言檔裡每種語言的預設說話者名稱（design §41.1）：「說話者 %lld」→「說話者 \d+」，接成一個樣式
    private static let defaultSpeakerPattern: Regex<AnyRegexOutput> = {
        // 每種語言的寫法，加上中文用簡體時的寫法（「说话者 %lld」，design §47.2）
        let speakers = LanguageProfiles.all.flatMap { [$0.speaker, ChineseScript.toSimplified($0.speaker)] }
        let forms = Array(Set(speakers)).sorted().map { speaker -> String in
            let parts = speaker.components(separatedBy: "%lld")
            return parts.map { NSRegularExpression.escapedPattern(for: $0) }.joined(separator: "\\d+")
        }
        return try! Regex("^(?:" + forms.joined(separator: "|") + ")$")
    }()

    /// 寫入正式逐字稿：取代舊的正式版，並刪掉即時預覽（design §5.3）
    /// voices：每位說話者的聲紋、說話秒數、收音（design §21.4），寫進 speakers
    /// transcribedWith：用哪個引擎轉錄的（breeze、japanese、system，design §21.17）；匯入的逐字稿不寫
    func saveTranscript(_ meetingId: Int64, segments: [Segment], duration: Int, speakerCount: Int,
                        voices: [Int: SpeakerVoice] = [:], transcribedWith: String? = nil) throws {
        try pool.write { db in
            try Self.unindexSegments(db, meetingId: meetingId)
            try Segment.filter(Column("meeting_id") == meetingId).deleteAll(db)
            // 逐字稿換掉了，說話者的復原資料對不上（design §24.2）
            try db.execute(sql: "DELETE FROM speaker_undo WHERE meeting_id = ?", arguments: [meetingId])
            for var s in segments {
                try s.insert(db)
                try Self.indexSegment(db, meetingId: meetingId, id: s.id!, text: s.text)
            }
            // 說話者：保留已改過的名字，新的編號補上預設名字（跟著會議語言）
            let language = try Meeting.fetchOne(db, key: meetingId)?.meetingLanguage ?? .zh
            let existing = try SpeakerName.filter(Column("meeting_id") == meetingId).fetchAll(db)
            // 預設名稱（任何語言的「說話者 1」）不算改過，換了會議語言後要用新語言的預設名稱
            let named = Dictionary(uniqueKeysWithValues: existing.filter { !Self.isDefaultSpeakerName($0.name) }.map { ($0.idx, $0) })
            try SpeakerName.filter(Column("meeting_id") == meetingId).deleteAll(db)
            for idx in stride(from: 1, through: speakerCount, by: 1) {
                var speaker = SpeakerName(meetingId: meetingId, idx: idx,
                                          name: language.defaultSpeaker(idx))
                if let old = named[idx] {
                    speaker.name = old.name
                    speaker.nameSource = old.nameSource == "default" ? "manual" : old.nameSource
                    speaker.personId = old.personId
                    speaker.learnVoice = old.learnVoice   // 「不要用這段聲音」跟著名字保留（design §104.1）
                }
                if let voice = voices[idx] {
                    speaker.embedding = Voiceprint.data(voice.embedding)
                    speaker.speechSeconds = voice.seconds
                    speaker.audioSource = voice.source
                }
                try speaker.insert(db)
            }
            if var m = try Meeting.fetchOne(db, key: meetingId) {
                m.durationSeconds = duration
                if let transcribedWith { m.transcribedWith = transcribedWith }
                m.updatedAt = Clock.now()
                try m.update(db)
            }
        }
    }

    /// 錄音中的即時預覽段落（kind = live）
    func appendLiveSegment(_ meetingId: Int64, start: Double, end: Double, text: String) throws {
        try pool.write { db in
            let seq = try Int.fetchOne(db, sql: "SELECT COALESCE(MAX(seq), -1) + 1 FROM segments WHERE meeting_id = ?",
                                       arguments: [meetingId]) ?? 0
            var segment = Segment(meetingId: meetingId, seq: seq, start: start, end: end, text: text, lowConfidence: false,
                                  speaker: nil, kind: "live")
            try segment.insert(db)
        }
    }

    /// 某種工作最後一次的紀錄（輔助工作也算；精簡逐字稿失敗時要說明，R96）
    func lastJob(_ meetingId: Int64, kind: JobKind) throws -> Job? {
        try pool.read { db in
            try Job.filter(Column("meeting_id") == meetingId && Column("kind") == kind.rawValue).order(Column("id").desc).fetchOne(db)
        }
    }

    /// 精簡逐字稿（R96）：段落 id → 精簡後的文字（空字串是整句都是贅字）；沒產生過是空的
    func cleanLines(_ meetingId: Int64) throws -> [Int64: String] {
        try pool.read { db in
            let rows = try Row.fetchAll(db, sql: """
                SELECT c.segment_id, c.text FROM clean_lines c JOIN segments s ON s.id = c.segment_id WHERE s.meeting_id = ?
                """, arguments: [meetingId])
            return Dictionary(uniqueKeysWithValues: rows.map { (Int64.fromDatabaseValue($0[0]) ?? 0, String.fromDatabaseValue($0[1]) ?? "") })
        }
    }

    /// 存精簡逐字稿：這場會議原本的精簡版整份換掉；段落已經不在（整理期間被刪、重新轉錄）的跳過
    func saveCleanLines(_ meetingId: Int64, _ lines: [Int64: String]) throws {
        try pool.write { db in
            try db.execute(sql: "DELETE FROM clean_lines WHERE segment_id IN (SELECT id FROM segments WHERE meeting_id = ?)", arguments: [meetingId])
            for (id, text) in lines {
                try db.execute(sql: """
                    INSERT INTO clean_lines (segment_id, text) SELECT id, ? FROM segments WHERE id = ? AND meeting_id = ?
                    """, arguments: [text, id, meetingId])
            }
        }
    }

    func updateSegmentText(_ id: Int64, text: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE segments SET text = ? WHERE id = ?", arguments: [text, id])
            try db.execute(sql: "UPDATE search SET text = ? WHERE rowid = ?", arguments: [text, id])
        }
    }

    // MARK: 編輯中的草稿（design §21.15、R20.6）

    /// key：review:<題目>、review-skip:<題目>、segment:<段落 id>
    func drafts(_ meetingId: Int64) throws -> [String: String] {
        try pool.read { db in
            Dictionary(try Row.fetchAll(db, sql: "SELECT key, text FROM drafts WHERE meeting_id = ?", arguments: [meetingId])
                .map { ($0["key"] as String, $0["text"] as String) }, uniquingKeysWith: { a, _ in a })
        }
    }

    /// 最近改過、key 以 prefix 開頭的草稿
    func latestDraft(_ meetingId: Int64, prefix: String) throws -> (key: String, text: String)? {
        try pool.read { db in
            try Row.fetchOne(db, sql: "SELECT key, text FROM drafts WHERE meeting_id = ? AND substr(key, 1, ?) = ? ORDER BY updated_at DESC LIMIT 1",
                             arguments: [meetingId, prefix.count, prefix]).map { ($0["key"], $0["text"]) }
        }
    }

    /// 存草稿；text 是空的就刪掉
    func setDraft(_ meetingId: Int64, key: String, text: String) throws {
        try pool.write { db in
            if text.isEmpty {
                try db.execute(sql: "DELETE FROM drafts WHERE meeting_id = ? AND key = ?", arguments: [meetingId, key])
            } else {
                try db.execute(sql: """
                    INSERT INTO drafts (meeting_id, key, text, updated_at) VALUES (?, ?, ?, ?)
                    ON CONFLICT (meeting_id, key) DO UPDATE SET text = excluded.text, updated_at = excluded.updated_at
                    """, arguments: [meetingId, key, text, Clock.now()])
            }
        }
    }

    func deleteDrafts(_ meetingId: Int64, prefix: String) throws {
        try pool.write { db in
            try db.execute(sql: "DELETE FROM drafts WHERE meeting_id = ? AND substr(key, 1, ?) = ?", arguments: [meetingId, prefix.count, prefix])
        }
    }

    // MARK: 逐字稿校正（design §17.4）

    func corrections(_ meetingId: Int64) throws -> [Correction] {
        try pool.read { db in try Correction.filter(Column("meeting_id") == meetingId).order(Column("id")).fetchAll(db) }
    }

    /// 存一次校正的結果：之前還沒處理的建議換成這次的，已接受、已拒絕的保留
    func saveCorrections(_ meetingId: Int64, _ items: [Correction]) throws {
        try pool.write { db in
            try db.execute(sql: "DELETE FROM corrections WHERE meeting_id = ? AND status = 'pending'", arguments: [meetingId])
            for var item in items { try item.insert(db) }
        }
    }

    /// 接受：改段落文字（含搜尋索引）。段落之後被改過、找不到原文時回傳 false
    @discardableResult
    func acceptCorrection(_ id: Int64) throws -> Bool {
        try pool.write { db in try Self.acceptCorrection(db, id) }
    }

    /// 一次接受多則（同一個詞的每一處，或全部，design §21.11）：同一個交易；回傳沒套用的數量（段落之後改過）
    func acceptCorrections(_ ids: [Int64]) throws -> Int {
        try pool.write { db in try ids.filter { try !Self.acceptCorrection(db, $0) }.count }
    }

    private static func acceptCorrection(_ db: Database, _ id: Int64) throws -> Bool {
        guard var correction = try Correction.fetchOne(db, key: id), correction.status == "pending",
              let segment = try Segment.fetchOne(db, key: correction.segmentId),
              let text = TranscriptCorrection.apply(correction.suggestionValue, to: segment.text) else { return false }
        try db.execute(sql: "UPDATE segments SET text = ? WHERE id = ?", arguments: [text, segment.id])
        try db.execute(sql: "UPDATE search SET text = ? WHERE rowid = ?", arguments: [text, segment.id])
        correction.status = "accepted"
        try correction.update(db)
        return true
    }

    /// 還原已接受的建議：改回原文，回到待確認
    @discardableResult
    func revertCorrection(_ id: Int64) throws -> Bool {
        try pool.write { db in
            guard var correction = try Correction.fetchOne(db, key: id), correction.status == "accepted",
                  let segment = try Segment.fetchOne(db, key: correction.segmentId),
                  let text = TranscriptCorrection.revert(correction.suggestionValue, in: segment.text) else { return false }
            try db.execute(sql: "UPDATE segments SET text = ? WHERE id = ?", arguments: [text, segment.id])
            try db.execute(sql: "UPDATE search SET text = ? WHERE rowid = ?", arguments: [text, segment.id])
            correction.status = "pending"
            try correction.update(db)
            return true
        }
    }

    func rejectCorrection(_ id: Int64) throws {
        try rejectCorrections([id])
    }

    func rejectCorrections(_ ids: [Int64]) throws {
        try pool.write { db in
            for id in ids {
                try db.execute(sql: "UPDATE corrections SET status = 'rejected' WHERE id = ? AND status = 'pending'", arguments: [id])
            }
        }
    }

    func speakers(_ meetingId: Int64) throws -> [SpeakerName] {
        try pool.read { db in try SpeakerName.filter(Column("meeting_id") == meetingId).order(Column("idx")).fetchAll(db) }
    }

    /// 只改名字和名字的來源，不動聲紋等其他欄位（design §21.1）
    func renameSpeaker(_ meetingId: Int64, idx: Int, name: String) throws {
        try pool.write { db in
            try db.execute(sql: """
                INSERT INTO speakers (meeting_id, idx, name, name_source) VALUES (?, ?, ?, ?)
                ON CONFLICT (meeting_id, idx) DO UPDATE SET name = excluded.name, name_source = excluded.name_source
                """, arguments: [meetingId, idx, name, Self.isDefaultSpeakerName(name) ? "default" : "manual"])
            // 改名之後不能再復原合併、改句子（復原會把名字一起換回去，跟會議紀錄對不上，design §24.4）
            try db.execute(sql: "DELETE FROM speaker_undo WHERE meeting_id = ?", arguments: [meetingId])
        }
    }

    // MARK: 重點與筆記

    // MARK: 參考文件（design §39.1、R61）

    func document(_ id: Int64) throws -> MeetingDocument? {
        try pool.read { db in try MeetingDocument.fetchOne(db, key: id) }
    }

    /// 一般的參考文件（不含會議中的畫面，design §83.1）
    func documents(_ meetingId: Int64) throws -> [MeetingDocument] {
        try pool.read { db in
            try MeetingDocument.filter(Column("meeting_id") == meetingId && Column("at") == nil).order(Column("id")).fetchAll(db)
        }
    }

    // MARK: 會議中的畫面（design §83.1、R109）

    /// 照時間排，同一個時間照加入的順序
    func screens(_ meetingId: Int64) throws -> [MeetingDocument] {
        try pool.read { db in
            try MeetingDocument.filter(Column("meeting_id") == meetingId && Column("at") != nil)
                .order(Column("at"), Column("id")).fetchAll(db)
        }
    }

    /// 先插入、再用 id 填 file（documents/<id>/screen.jpg）；文字辨識之後用 setScreenText 補上。
    /// 畫面上的名稱照時間現算（「畫面 12:34」），時間改了檔名不用跟著改
    func addScreen(_ meetingId: Int64, at: Double) throws -> MeetingDocument {
        try pool.write { db in
            var screen = MeetingDocument(meetingId: meetingId, name: MeetingDocument.screenFileName, kind: DocumentKind.image.rawValue,
                                         pages: MeetingDocument.encodePages([]), ocr: true, at: max(0, at))
            try screen.insert(db)
            screen.file = "\(screen.id!)/\(MeetingDocument.screenFileName)"
            try screen.update(db)
            return screen
        }
    }

    /// 辨識出的文字：寫回 pages、更新搜尋索引
    func setScreenText(_ id: Int64, text: String) throws {
        try pool.write { db in
            guard var screen = try MeetingDocument.fetchOne(db, key: id) else { return }
            screen.pages = MeetingDocument.encodePages(text.isEmpty ? [] : [text])
            try screen.update(db)
            try Self.indexScreen(db, screen)
        }
    }

    func setScreenTime(_ id: Int64, at: Double) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE documents SET at = ? WHERE id = ? AND at IS NOT NULL", arguments: [max(0, at), id])
        }
    }

    /// 先插入、再用 id 填 file（documents/<id>/<檔名>），同一個交易
    func addDocument(_ meetingId: Int64, name: String, kind: DocumentKind, pages: [String], ocr: Bool) throws -> MeetingDocument {
        try pool.write { db in
            var document = MeetingDocument(meetingId: meetingId, name: name, kind: kind.rawValue,
                                           pages: MeetingDocument.encodePages(pages), ocr: ocr)
            try document.insert(db)
            document.file = "\(document.id!)/\(name)"
            try document.update(db)
            return document
        }
    }

    /// 刪掉一份文件，連同原始檔；回傳刪掉的那筆
    @discardableResult
    func deleteDocument(_ id: Int64) throws -> MeetingDocument? {
        let document = try pool.write { db -> MeetingDocument? in
            guard let document = try MeetingDocument.fetchOne(db, key: id) else { return nil }
            _ = try MeetingDocument.deleteOne(db, key: id)
            try db.execute(sql: "DELETE FROM search WHERE rowid = ?", arguments: [Self.screenRowidBase + id])
            return document
        }
        if let document { removeDocumentFile(document.file) }
        return document
    }

    /// 原始檔放在 documents/<id>/ 底下，整個資料夾刪掉。標準答案的暫存資料庫不碰檔案（documentsRoot 是 nil）
    func removeDocumentFile(_ file: String) {
        guard let documentsRoot, let folder = file.split(separator: "/").first, Int64(folder) != nil else { return }
        try? FileManager.default.removeItem(at: documentsRoot.appendingPathComponent(String(folder), isDirectory: true))
    }

    func bookmarks(_ meetingId: Int64) throws -> [Bookmark] {
        try pool.read { db in try Bookmark.filter(Column("meeting_id") == meetingId).order(Column("time")).fetchAll(db) }
    }

    func addBookmark(_ meetingId: Int64, time: Double, label: String = "") throws {
        try pool.write { db in
            var bookmark = Bookmark(meetingId: meetingId, time: time, label: label)
            try bookmark.insert(db)
        }
    }

    func renameBookmark(_ id: Int64, label: String) throws {
        try pool.write { db in try db.execute(sql: "UPDATE bookmarks SET label = ? WHERE id = ?", arguments: [label, id]) }
    }

    func deleteBookmark(_ id: Int64) throws {
        _ = try pool.write { db in try Bookmark.deleteOne(db, key: id) }
    }

    func updateUserNotes(_ meetingId: Int64, _ text: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET user_notes = ?, updated_at = ? WHERE id = ?",
                           arguments: [text, Clock.now(), meetingId])
            try Self.index(db, meetingId: meetingId, kind: .userNotes, ref: 0, text: text)
        }
    }

    // MARK: 會議紀錄

    /// 寫入新的會議紀錄，舊的那一版存進 notes_versions（R6.7）
    /// 會議紀錄怎麼來的，決定草稿狀態和要不要留版本（design §21.3）
    enum NotesSource {
        case edit        // 手動編輯、取代、略過待確認、匯入：草稿被改過就標成 2（改過的草稿）
        case draft       // 用即時逐字稿整理的草稿：notes_draft = 1，不留版本
        case generated   // 正式整理：取代沒改過的草稿不留版本；取代改過的草稿留一版（原因「草稿（改過）」）
        case revised     // 校稿：在草稿上校稿，結果仍然是草稿（2）
    }

    /// 回傳是否取代了使用者改過的草稿（畫面要提示，design §21.3）
    @discardableResult
    func saveNotes(_ meetingId: Int64, notes: MeetingNotes, by provider: String?, reason: String, source: NotesSource = .edit,
                   template: String? = nil) throws -> Bool {
        try pool.write { db in try Self.saveNotes(db, meetingId, notes: notes, by: provider, reason: reason, source: source, template: template) }
    }

    /// template：整理、草稿用的範本（design §89），記在會議上；舊的那一版帶著它原本的範本存進版本紀錄
    @discardableResult
    static func saveNotes(_ db: Database, _ meetingId: Int64, notes: MeetingNotes, by provider: String?, reason: String,
                                  source: NotesSource = .edit, template: String? = nil) throws -> Bool {
        guard var m = try Meeting.fetchOne(db, key: meetingId) else { return false }
        let wasDraft = m.notesDraft
        var keepVersion = true
        var versionReason = reason
        switch source {
        case .edit: if wasDraft != 0 { m.notesDraft = 2 }
        case .draft:
            keepVersion = false
            m.notesDraft = 1
        case .generated:
            if wasDraft == 1 { keepVersion = false }
            if wasDraft == 2 { versionReason = String(localized: "草稿（改過）") }
            m.notesDraft = 0
        case .revised: if wasDraft != 0 { m.notesDraft = 2 }
        }
        if keepVersion, let old = m.notes {
            var version = NotesVersion(meetingId: meetingId, notes: old, reason: versionReason, templateId: m.notesTemplate)
            try version.insert(db)
        }
        if source == .generated || source == .draft { m.notesTemplate = template }
        m.notes = notes.jsonString()
        if let provider { m.notesBy = provider }
        if !m.titleLocked && !notes.title.trimmingCharacters(in: .whitespaces).isEmpty {
            m.title = notes.title.trimmingCharacters(in: .whitespaces)
        }
        m.updatedAt = Clock.now()
        try m.update(db)
        try index(db, meetingId: meetingId, kind: .notes, ref: 0, text: notes.plainText)
        try index(db, meetingId: meetingId, kind: .title, ref: 0, text: m.displayTitle)
        return source == .generated && wasDraft == 2
    }

    /// 版本紀錄（R115、design §89）：目前的在最前面，再來由新到舊。
    /// notes_versions 的一列是「被換掉的那一版」，reason、created_at 是換掉它的那次存檔，
    /// 所以每一版怎麼來的、什麼時候，看比它舊的那一列；最舊的一版不知道（nil）
    func notesHistory(_ meetingId: Int64) throws -> [NotesHistoryEntry] {
        try pool.read { db in
            guard let meeting = try Meeting.fetchOne(db, key: meetingId), let current = meeting.decodedNotes else { return [] }
            let rows = try NotesVersion.filter(Column("meeting_id") == meetingId).order(Column("id")).fetchAll(db)
            var entries: [NotesHistoryEntry] = []
            for (k, row) in rows.enumerated() {
                guard let notes = try? JSONDecoder().decode(MeetingNotes.self, from: Data(row.notes.utf8)) else { continue }
                entries.append(NotesHistoryEntry(versionId: row.id, notes: notes, templateId: row.templateId,
                                                 origin: k > 0 ? rows[k - 1].reason : nil, time: k > 0 ? rows[k - 1].createdAt : nil))
            }
            entries.append(NotesHistoryEntry(versionId: nil, notes: current, templateId: meeting.notesTemplate,
                                             origin: rows.last?.reason, time: rows.last?.createdAt))
            return entries.reversed()
        }
    }

    /// 改用以前的某一版（R115.3）：目前的存成一版（原因「改用以前的版本」），那一版變成目前的紀錄（不刪，可以再換回來）；
    /// 會議的範本換成那一版的範本（範本還在的話）。回傳是否換了
    @discardableResult
    func useNotesVersion(_ meetingId: Int64, versionId: Int64) throws -> Bool {
        try pool.write { db in
            guard let version = try NotesVersion.fetchOne(db, key: versionId), version.meetingId == meetingId,
                  var m = try Meeting.fetchOne(db, key: meetingId) else { return false }
            if let old = m.notes {
                var archived = NotesVersion(meetingId: meetingId, notes: old, reason: String(localized: "改用以前的版本"), templateId: m.notesTemplate)
                try archived.insert(db)
            }
            m.notes = version.notes
            m.notesTemplate = version.templateId
            m.notesDraft = 0
            if let template = version.templateId, try TemplateRecord.fetchOne(db, key: template) != nil { m.templateId = template }
            if !m.titleLocked, let title = m.decodedNotes?.title.trimmingCharacters(in: .whitespaces), !title.isEmpty { m.title = title }
            m.updatedAt = Clock.now()
            try m.update(db)
            try Self.index(db, meetingId: meetingId, kind: .notes, ref: 0, text: m.decodedNotes?.plainText ?? "")
            try Self.index(db, meetingId: meetingId, kind: .title, ref: 0, text: m.displayTitle)
            return true
        }
    }

    /// 已經問過的待確認題目（design §88）：版本紀錄（舊到新）和目前紀錄的題目，去掉前後空白、去重複，最多最近的 60 題
    func askedReviewQuestions(_ meetingId: Int64) throws -> [String] {
        try pool.read { db in
            let versions = try NotesVersion.filter(Column("meeting_id") == meetingId).order(Column("id")).fetchAll(db)
            let current = try Meeting.fetchOne(db, key: meetingId)?.decodedNotes
            var seen = Set<String>()
            var asked: [String] = []
            for notes in versions.compactMap({ try? JSONDecoder().decode(MeetingNotes.self, from: Data($0.notes.utf8)) }) + [current].compactMap({ $0 }) {
                for item in notes.reviewItems {
                    let question = item.question.trimmingCharacters(in: .whitespacesAndNewlines)
                    if !question.isEmpty, seen.insert(MeetingNotes.questionKey(question)).inserted { asked.append(question) }
                }
            }
            return Array(asked.suffix(60))
        }
    }

    /// 復原上一版：成功回傳 true
    func undoNotes(_ meetingId: Int64) throws -> Bool {
        try pool.write { db in try Self.undoNotes(db, meetingId) }
    }

    static func undoNotes(_ db: Database, _ meetingId: Int64) throws -> Bool {
        guard let version = try NotesVersion.filter(Column("meeting_id") == meetingId).order(Column("id").desc).fetchOne(db),
              var m = try Meeting.fetchOne(db, key: meetingId) else { return false }
        m.notes = version.notes
        m.notesTemplate = version.templateId
        m.notesDraft = 0   // 復原的是之前的某一版，不再當草稿自動更新
        if !m.titleLocked, let title = m.decodedNotes?.title, !title.isEmpty { m.title = title }
        m.updatedAt = Clock.now()
        try m.update(db)
        _ = try version.delete(db)
        try index(db, meetingId: meetingId, kind: .notes, ref: 0, text: m.decodedNotes?.plainText ?? "")
        try index(db, meetingId: meetingId, kind: .title, ref: 0, text: m.displayTitle)
        return true
    }

    /// 全文取代：逐字稿＋會議紀錄（沿用第二版）
    func replace(_ meetingId: Int64, find: String, with replacement: String) throws -> ReplaceResult {
        try pool.write { db in
            var changed = 0
            for var s in try Segment.filter(Column("meeting_id") == meetingId).fetchAll(db) where s.text.contains(find) {
                s.text = s.text.replacingOccurrences(of: find, with: replacement)
                try s.update(db)
                try db.execute(sql: "UPDATE search SET text = ? WHERE rowid = ?", arguments: [s.text, s.id])
                changed += 1
            }
            var notesChanged = false
            if let m = try Meeting.fetchOne(db, key: meetingId), let notes = m.decodedNotes {
                let updated = notes.replacing(find, with: replacement)
                if updated != notes {
                    try Self.saveNotes(db, meetingId, notes: updated, by: nil, reason: String(localized: "取代「\(find)」→「\(replacement)」"))
                    notesChanged = true
                }
            }
            return ReplaceResult(segmentsChanged: changed, notesChanged: notesChanged)
        }
    }

    /// 只略過、不需要 LLM 的待確認題目：直接從會議紀錄移除
    func dismissReviewItems(_ meetingId: Int64, indexes: Set<Int>) throws {
        try resolveReviewItems(meetingId, confirmed: [], dismissed: indexes)
    }

    /// 確認（是非題回答「是」）和略過的題目直接從紀錄移除（R41.4、design §31.3），留一個版本；兩種都沒有就不動
    func resolveReviewItems(_ meetingId: Int64, confirmed: Set<Int>, dismissed: Set<Int>) throws {
        let indexes = confirmed.union(dismissed)
        guard !indexes.isEmpty else { return }
        let reason = dismissed.isEmpty ? String(localized: "確認待確認")
            : confirmed.isEmpty ? String(localized: "略過待確認") : String(localized: "確認、略過待確認")
        try pool.write { db in
            guard let m = try Meeting.fetchOne(db, key: meetingId), var notes = m.decodedNotes else { return }
            notes.reviewItems = notes.reviewItems.enumerated().filter { !indexes.contains($0.offset) }.map(\.element)
            try Self.saveNotes(db, meetingId, notes: notes, by: nil, reason: reason)
        }
    }

    // MARK: 搜尋（R9.1）

    /// 搜尋表的 rowid（design §20.11、D27）：段落用段落的 id；標題、會議紀錄、筆記用 2^50 + 會議 id × 4 + 種類，
    /// 會議中的畫面用 2^51 + 文件 id（design §83.1），不會跟段落重疊。FTS5 只能用 MATCH 或 rowid 找列，用其他欄位刪改每次都要掃整張表，所以一律用 rowid。
    /// 新增時一定要指定 rowid：自動編號會接在最大的 rowid 後面，之後可能跟推算出來的值撞在一起
    private static let metaRowidBase: Int64 = 1 << 50
    static let screenRowidBase: Int64 = 1 << 51

    private static func searchRowid(meetingId: Int64, kind: SearchHit.Kind) -> Int64 {
        let code: Int64 = switch kind {
        case .title: 1
        case .notes: 2
        case .userNotes: 3
        case .segment, .screen: preconditionFailure("段落、畫面的 rowid 用自己的 id")   // l10n-skip
        }
        return metaRowidBase + meetingId * 4 + code
    }

    static func indexSegment(_ db: Database, meetingId: Int64, id: Int64, text: String) throws {
        try db.execute(sql: "INSERT INTO search (rowid, meeting_id, kind, ref, text) VALUES (?, ?, 'segment', ?, ?)",
                       arguments: [id, meetingId, id, text])
    }

    /// 刪掉這場會議所有段落的索引（段落還在資料庫裡的時候呼叫）
    static func unindexSegments(_ db: Database, meetingId: Int64) throws {
        try db.execute(sql: "DELETE FROM search WHERE rowid IN (SELECT id FROM segments WHERE meeting_id = ?)", arguments: [meetingId])
    }

    /// 刪掉這場會議的標題、會議紀錄、筆記的索引
    static func unindexMeeting(_ db: Database, meetingId: Int64) throws {
        let ids = [SearchHit.Kind.title, .notes, .userNotes].map { searchRowid(meetingId: meetingId, kind: $0) }
        try db.execute(sql: "DELETE FROM search WHERE rowid IN (?, ?, ?)", arguments: StatementArguments(ids))
    }

    /// 畫面辨識出的文字（ref 是文件 id）；沒有字時只刪掉舊的
    static func indexScreen(_ db: Database, _ screen: MeetingDocument) throws {
        guard let id = screen.id else { return }
        try db.execute(sql: "DELETE FROM search WHERE rowid = ?", arguments: [screenRowidBase + id])
        let text = screen.screenText
        guard screen.isScreen, !text.isEmpty else { return }
        try db.execute(sql: "INSERT INTO search (rowid, meeting_id, kind, ref, text) VALUES (?, ?, 'screen', ?, ?)",
                       arguments: [screenRowidBase + id, screen.meetingId, id, text])
    }

    /// 標題、會議紀錄、筆記（ref 是 0）
    static func index(_ db: Database, meetingId: Int64, kind: SearchHit.Kind, ref: Int64, text: String) throws {
        let rowid = searchRowid(meetingId: meetingId, kind: kind)
        try db.execute(sql: "DELETE FROM search WHERE rowid = ?", arguments: [rowid])
        guard !text.isEmpty else { return }
        try db.execute(sql: "INSERT INTO search (rowid, meeting_id, kind, ref, text) VALUES (?, ?, ?, ?, ?)",
                       arguments: [rowid, meetingId, kind.rawValue, ref, text])
    }

    private static func rebuildSearch(_ db: Database) throws {
        try db.execute(sql: "DELETE FROM search")
        try db.execute(sql: "INSERT INTO search (rowid, meeting_id, kind, ref, text) SELECT id, meeting_id, 'segment', id, text FROM segments")
        // 只讀需要的欄位，不要整筆解碼成 Meeting：migration 裡呼叫時，後面版本才加的欄位還不存在（design §21.1）
        let rows = try Row.fetchAll(db, sql: "SELECT id, title, source_filename, user_notes, notes FROM meetings")
        for row in rows {
            let m = Meeting(id: row["id"], title: row["title"], meetingDate: "", sourceFilename: row["source_filename"],
                            notes: row["notes"], userNotes: row["user_notes"])
            try index(db, meetingId: m.id!, kind: .title, ref: 0, text: m.displayTitle)
            try index(db, meetingId: m.id!, kind: .userNotes, ref: 0, text: m.userNotes)
            if let notes = m.decodedNotes { try index(db, meetingId: m.id!, kind: .notes, ref: 0, text: notes.plainText) }
        }
        // 畫面（v16 起才有 at 欄位；更早的 migration 裡重建時還沒有）
        if try db.tableExists("documents"), try db.columns(in: "documents").contains(where: { $0.name == "at" }) {
            let rows = try Row.fetchAll(db, sql: "SELECT id, meeting_id, pages FROM documents WHERE at IS NOT NULL")
            for row in rows {
                let id: Int64 = row["id"]
                let pages: String = row["pages"]
                let text = ((try? JSONDecoder().decode([String].self, from: Data(pages.utf8))) ?? []).joined(separator: "\n")
                guard !text.isEmpty else { continue }
                try db.execute(sql: "INSERT INTO search (rowid, meeting_id, kind, ref, text) VALUES (?, ?, 'screen', ?, ?)",
                               arguments: [screenRowidBase + id, row["meeting_id"], id, text])
            }
        }
    }

    func rebuildSearchIndex() throws {
        try pool.write { try Self.rebuildSearch($0) }
    }

    /// trigram 至少要 3 個字；1～2 個字改用 LIKE
    func search(_ query: String, limit: Int = 200) throws -> [SearchHit] {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !q.isEmpty else { return [] }
        return try pool.read { db in
            let rows: [Row]
            if q.count >= 3 {
                let phrase = "\"" + q.replacingOccurrences(of: "\"", with: "\"\"") + "\""
                rows = try Row.fetchAll(db, sql: """
                    SELECT s.meeting_id, s.kind, s.ref, s.text FROM search s
                    JOIN meetings m ON m.id = s.meeting_id AND m.deleted_at IS NULL
                    WHERE search MATCH ? ORDER BY m.meeting_date DESC, s.meeting_id DESC, s.ref LIMIT ?
                    """, arguments: [phrase, limit])
            } else {
                rows = try Row.fetchAll(db, sql: """
                    SELECT s.meeting_id, s.kind, s.ref, s.text FROM search s
                    JOIN meetings m ON m.id = s.meeting_id AND m.deleted_at IS NULL
                    WHERE s.text LIKE ? ESCAPE '\\' ORDER BY m.meeting_date DESC, s.meeting_id DESC, s.ref LIMIT ?
                    """, arguments: ["%" + q.replacingOccurrences(of: "%", with: "\\%").replacingOccurrences(of: "_", with: "\\_") + "%", limit])
            }
            return rows.compactMap { row in
                guard let kind = SearchHit.Kind(rawValue: row["kind"]) else { return nil }
                let text: String = row["text"]
                return SearchHit(meetingId: row["meeting_id"], kind: kind, ref: row["ref"], snippet: Self.snippet(text, around: q))
            }
        }
    }

    private static func snippet(_ text: String, around query: String) -> String {
        guard let range = text.range(of: query, options: .caseInsensitive) else { return String(text.prefix(80)) }
        let start = text.index(range.lowerBound, offsetBy: -30, limitedBy: text.startIndex) ?? text.startIndex
        let end = text.index(range.upperBound, offsetBy: 50, limitedBy: text.endIndex) ?? text.endIndex
        return (start > text.startIndex ? "…" : "") + text[start..<end].replacingOccurrences(of: "\n", with: " ")
            + (end < text.endIndex ? "…" : "")
    }

    // MARK: 範本

    /// 內建範本依固定順序（一般會議在最前面），自訂範本接在後面依名稱排序
    func templates() throws -> [TemplateRecord] {
        let order = BuiltinTemplates.all.map(\.id)
        return try pool.read { db in try TemplateRecord.fetchAll(db) }.sorted { a, b in
            switch (order.firstIndex(of: a.id), order.firstIndex(of: b.id)) {
            case let (x?, y?): return x < y
            case (_?, nil): return true
            case (nil, _?): return false
            default: return a.name < b.name
            }
        }
    }

    func saveTemplate(_ template: TemplateRecord) throws {
        try pool.write { db in
            var t = template
            t.updatedAt = Clock.now()
            try t.save(db)
        }
    }

    func deleteTemplate(_ id: String) throws {
        _ = try pool.write { db in try TemplateRecord.deleteOne(db, key: id) }
    }

    // MARK: 工作

    @discardableResult
    func enqueue(_ meetingId: Int64, kind: JobKind, payload: String? = nil) throws -> Job {
        #if DEBUG
        // 啟動參數 -debugFailEnqueue YES：排工作失敗，驗證失敗時不會刪掉錄音（design §20.6）
        if UserDefaults.standard.bool(forKey: "debugFailEnqueue") {
            throw DatabaseError(resultCode: .SQLITE_FULL, message: "debugFailEnqueue")
        }
        #endif
        return try pool.write { db in
            var job = Job(meetingId: meetingId, kind: kind, payload: payload)
            try job.insert(db)
            return job
        }
    }

    /// 這條線排隊中的工作，照拿的順序：priority 大的先，一樣的照 id（design §96.1）
    private static func queued(_ lane: JobLane) -> QueryInterfaceRequest<Job> {
        let kinds = JobKind.allCases.filter { $0.lane == lane }.map(\.rawValue)
        return Job.filter(Column("status") == JobStatus.queued.rawValue && kinds.contains(Column("kind")))
            .order(Column("priority").desc, Column("id"))
    }

    /// 取出下一個排隊的工作，改成 running。模型還沒下載好的語言也照樣轉錄（先用 macOS 內建辨識，design §21.17）
    func claimNext(lane: JobLane) throws -> Job? {
        try pool.write { db in
            guard var job = try Self.queued(lane).fetchOne(db) else { return nil }
            job.status = .running
            job.startedAt = Clock.now()
            try job.update(db)
            return job
        }
    }

    /// 轉錄線排隊中的工作（轉錄、壓縮、重新辨識說話者），照拿的順序（design §96.1）
    func transcriptionQueue() throws -> [Job] {
        try pool.read { db in try Self.queued(.transcribe).fetchAll(db) }
    }

    /// 先轉錄這場（design §96.1、R122）：這幾場會議排隊中的轉錄排到轉錄線最前面，彼此照原本的先後；
    /// 執行中的不動。回傳挑出的工作 id（新的順序），沒有排隊的轉錄時是空的
    @discardableResult
    func prioritizeTranscription(_ meetingIds: [Int64]) throws -> [Int64] {
        let wanted = Set(meetingIds)
        return try pool.write { db in
            let queue = try Self.queued(.transcribe).fetchAll(db)
            let picked = queue.filter { $0.kind == .transcribe && wanted.contains($0.meetingId) }.compactMap(\.id)
            guard !picked.isEmpty else { return [] }
            let top = queue.map(\.priority).max() ?? 0
            for (i, id) in picked.enumerated() {
                try db.execute(sql: "UPDATE jobs SET priority = ? WHERE id = ?", arguments: [top + picked.count - i, id])
            }
            return picked
        }
    }

    /// 執行中的工作改回排隊，排在所有排隊中的工作前面：下次打開先跑它（design §96.1、R122.4）
    private static func requeue(_ db: Database) throws {
        let top = try Int.fetchOne(db, sql: "SELECT COALESCE(MAX(priority), 0) FROM jobs WHERE status = 'queued'") ?? 0
        try db.execute(sql: "UPDATE jobs SET status = 'queued', started_at = NULL, priority = ? WHERE status = 'running'", arguments: [top + 1])
    }

    /// errorKind：錯誤的種類（Error.logSummary），回報問題時用，不含內容（design §21.9）
    func finish(_ jobId: Int64, status: JobStatus, error: String? = nil, errorKind: String? = nil) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE jobs SET status = ?, error = ?, error_kind = ?, finished_at = ? WHERE id = ?",
                           arguments: [status.rawValue, error, errorKind, Clock.now(), jobId])
        }
    }

    /// 工作的 payload 換掉（企業伺服器的工作 id，design §36.3）
    func setJobPayload(_ jobId: Int64, _ payload: String?) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE jobs SET payload = ? WHERE id = ?", arguments: [payload, jobId])
        }
    }

    /// app 啟動時：上次沒跑完的工作改回排隊
    /// 啟動時：還是 running 的工作表示上次執行時拾音意外結束（design §20.5、D26）。
    /// 意外結束累計 2 次就標成失敗，不再自動重跑；不到 2 次才改回排隊
    func requeueRunning() throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE jobs SET crashes = crashes + 1 WHERE status = 'running'")
            try db.execute(sql: "UPDATE jobs SET status = 'failed', error = ?, finished_at = ? WHERE status = 'running' AND crashes >= 2",
                           arguments: [String(localized: "執行這個工作時拾音意外結束了 2 次，已經停止自動重試。可以按「重試」再試一次。"), Clock.now()])
            try Self.requeue(db)
        }
    }

    /// 正常結束拾音時：執行中的工作改回排隊，下次開啟從頭重跑，不算意外結束（design §20.5）
    func releaseRunning() throws {
        try pool.write { db in try Self.requeue(db) }
    }

    /// 取消這場會議所有排隊中、執行中的工作，回傳原本執行中的工作 id
    func cancelJobs(_ meetingId: Int64) throws -> [Int64] {
        try pool.write { db in
            let running = try Int64.fetchAll(db, sql: "SELECT id FROM jobs WHERE meeting_id = ? AND status = 'running'",
                                              arguments: [meetingId])
            try db.execute(sql: """
                UPDATE jobs SET status = 'cancelled', finished_at = ?
                WHERE meeting_id = ? AND status IN ('queued', 'running')
                """, arguments: [Clock.now(), meetingId])
            return running
        }
    }

    /// 這場會議有沒有排隊中或執行中的某種工作
    func hasActiveJob(_ meetingId: Int64, kind: JobKind) throws -> Bool {
        try pool.read { db in
            try Job.filter(Column("meeting_id") == meetingId && Column("kind") == kind.rawValue
                           && [JobStatus.queued.rawValue, JobStatus.running.rawValue].contains(Column("status"))).fetchCount(db) > 0
        }
    }

    /// 有沒有某個語言的會議在排隊等轉錄
    func hasQueuedTranscribe(language: MeetingLanguage) throws -> Bool {
        try pool.read { db in
            try Bool.fetchOne(db, sql: """
                SELECT EXISTS (SELECT 1 FROM jobs j JOIN meetings m ON m.id = j.meeting_id
                               WHERE j.status = 'queued' AND j.kind = 'transcribe' AND m.language = ?)
                """, arguments: [language.rawValue]) ?? false
        }
    }

    func jobStatus(_ jobId: Int64) throws -> JobStatus? {
        try pool.read { db in try Job.fetchOne(db, key: jobId)?.status }
    }

    func activeJobs() throws -> [Job] {
        try pool.read { db in
            try Job.filter(["queued", "running"].contains(Column("status"))).order(Column("id")).fetchAll(db)
        }
    }

    // MARK: 詞彙表

    func glossary() throws -> [GlossaryTerm] {
        try pool.read { db in try GlossaryTerm.order(Column("id")).fetchAll(db) }
    }

    /// 轉錄排詞彙用的文字（R124、design §98.2）：這場、同資料夾之前最近 5 場、之前最近 10 場（不算垃圾桶）
    func glossaryContext(_ meetingId: Int64) throws -> GlossaryContext {
        try pool.read { db in
            guard let meeting = try Meeting.fetchOne(db, key: meetingId) else { return GlossaryContext() }
            var context = GlossaryContext(meeting: try Self.glossaryText(db, meeting))
            let before = "deleted_at IS NULL AND id != ? AND (meeting_date < ? OR (meeting_date = ? AND id < ?))"
            let arguments: [any DatabaseValueConvertible] = [meetingId, meeting.meetingDate, meeting.meetingDate, meetingId]
            if let folderId = meeting.folderId {
                context.folder = try Meeting.fetchAll(db, sql: "SELECT * FROM meetings WHERE \(before) AND folder_id = ? ORDER BY meeting_date DESC, id DESC LIMIT 5",
                                                      arguments: StatementArguments(arguments + [folderId])).map { try Self.glossaryText(db, $0) }
            }
            context.recent = try Meeting.fetchAll(db, sql: "SELECT * FROM meetings WHERE \(before) ORDER BY meeting_date DESC, id DESC LIMIT 10",
                                                  arguments: StatementArguments(arguments)).map { try Self.glossaryText(db, $0) }
            return context
        }
    }

    /// 一場會議的標題、參加者、筆記、會議紀錄、參考文件和畫面的字、即時和正式的逐字稿
    private static func glossaryText(_ db: Database, _ meeting: Meeting) throws -> String {
        var parts = [meeting.displayTitle, meeting.participants, meeting.userNotes, meeting.decodedNotes?.plainText ?? ""]
        for pages in try String.fetchAll(db, sql: "SELECT pages FROM documents WHERE meeting_id = ? ORDER BY id", arguments: [meeting.id]) {
            parts += (try? JSONDecoder().decode([String].self, from: Data(pages.utf8))) ?? []
        }
        parts += try String.fetchAll(db, sql: "SELECT text FROM segments WHERE meeting_id = ? ORDER BY kind, seq", arguments: [meeting.id])
        return parts.filter { !$0.isEmpty }.joined(separator: "\n")
    }

    func addTerm(_ term: String) throws {
        let trimmed = term.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        try pool.write { db in
            try db.execute(sql: "INSERT OR IGNORE INTO glossary (term, created_at) VALUES (?, ?)", arguments: [trimmed, Clock.now()])
        }
    }

    func deleteTerm(_ id: Int64) throws {
        _ = try pool.write { db in try GlossaryTerm.deleteOne(db, key: id) }
    }

    /// 一次加好幾個（R94.1）：回傳實際加進去的個數（已經有的跳過，不分大小寫）。
    /// group 不是 nil 時新加的和已經有的詞都放進這一組（R126.4、design §100.1）
    @discardableResult
    func addTerms(_ terms: [String], group: Int64? = nil) throws -> Int {
        try pool.write { db in
            var added = 0
            for term in terms {
                let trimmed = term.trimmingCharacters(in: .whitespacesAndNewlines)
                guard !trimmed.isEmpty else { continue }
                try db.execute(sql: "INSERT OR IGNORE INTO glossary (term, created_at) VALUES (?, ?)", arguments: [trimmed, Clock.now()])
                added += db.changesCount
                if let group {
                    try db.execute(sql: "INSERT OR IGNORE INTO glossary_group_terms (group_id, term_id) SELECT ?, id FROM glossary WHERE term = ?",
                                   arguments: [group, trimmed])
                }
            }
            return added
        }
    }

    /// 改一個詞（R100）：改成已經有的詞時合併（刪掉這一個，群組關係搬到留下的那個，R126.7）
    func renameTerm(_ id: Int64, to term: String) throws {
        let trimmed = term.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        try pool.write { db in
            if let other = try Int64.fetchOne(db, sql: "SELECT id FROM glossary WHERE term = ? AND id != ?", arguments: [trimmed, id]) {
                try db.execute(sql: "INSERT OR IGNORE INTO glossary_group_terms (group_id, term_id) SELECT group_id, ? FROM glossary_group_terms WHERE term_id = ? ORDER BY group_id",
                               arguments: [other, id])
                try db.execute(sql: "DELETE FROM glossary WHERE id = ?", arguments: [id])
            } else {
                try db.execute(sql: "UPDATE glossary SET term = ? WHERE id = ?", arguments: [trimmed, id])
            }
        }
    }

    /// 批次刪除（R94.3）
    func deleteTerms(_ ids: [Int64]) throws {
        _ = try pool.write { db in try GlossaryTerm.deleteAll(db, keys: ids) }
    }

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

    // MARK: 詞彙表的群組（design §100.1、R126）

    func glossaryGroups() throws -> [GlossaryGroup] {
        try pool.read { db in try GlossaryGroup.order(Column("id")).fetchAll(db) }
    }

    /// 詞的 id → 它在的群組 id（照群組 id 排）
    func glossaryMemberships() throws -> [Int64: [Int64]] {
        try pool.read { db in
            try Row.fetchAll(db, sql: "SELECT term_id, group_id FROM glossary_group_terms ORDER BY term_id, group_id")
                .reduce(into: [Int64: [Int64]]()) { $0[$1["term_id"], default: []].append($1["group_id"]) }
        }
    }

    /// 轉錄排序用（design §100.2）：每個詞在哪些群組；自己的詞照完全相同的字對，公司的詞沒有群組
    func glossaryGroups(of terms: [String]) throws -> [[Int64]] {
        let ids = Dictionary(try glossary().compactMap { t in t.id.map { (t.term, $0) } }, uniquingKeysWith: { a, _ in a })
        let memberships = try glossaryMemberships()
        return terms.map { ids[$0].flatMap { memberships[$0] } ?? [] }
    }

    /// 同名（不分大小寫）的已經有就回傳那一個
    @discardableResult
    func createGlossaryGroup(_ name: String) throws -> Int64 {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return try pool.write { db in
            if let id = try Int64.fetchOne(db, sql: "SELECT id FROM glossary_groups WHERE name = ?", arguments: [trimmed]) { return id }
            try db.execute(sql: "INSERT INTO glossary_groups (name, created_at) VALUES (?, ?)", arguments: [trimmed, Clock.now()])
            return db.lastInsertedRowID
        }
    }

    /// 跟別的群組同名（不分大小寫）時合併進那一組（同 §92.2 的資料夾），回傳留下的 id
    @discardableResult
    func renameGlossaryGroup(_ id: Int64, to name: String) throws -> Int64 {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return id }
        return try pool.write { db in
            if let other = try Int64.fetchOne(db, sql: "SELECT id FROM glossary_groups WHERE name = ? AND id != ?", arguments: [trimmed, id]) {
                try db.execute(sql: "INSERT OR IGNORE INTO glossary_group_terms (group_id, term_id) SELECT ?, term_id FROM glossary_group_terms WHERE group_id = ? ORDER BY term_id",
                               arguments: [other, id])
                try db.execute(sql: "DELETE FROM glossary_groups WHERE id = ?", arguments: [id])
                return other
            }
            try db.execute(sql: "UPDATE glossary_groups SET name = ? WHERE id = ?", arguments: [trimmed, id])
            return id
        }
    }

    /// 刪掉群組（詞不刪，關係跟著刪）
    func deleteGlossaryGroup(_ id: Int64) throws {
        try pool.write { db in try db.execute(sql: "DELETE FROM glossary_groups WHERE id = ?", arguments: [id]) }
    }

    /// 把詞加進（on）或移出一組
    func setGroup(_ groupId: Int64, terms: [Int64], on: Bool) throws {
        try pool.write { db in
            for term in terms {
                try db.execute(sql: on ? "INSERT OR IGNORE INTO glossary_group_terms (group_id, term_id) VALUES (?, ?)"
                                       : "DELETE FROM glossary_group_terms WHERE group_id = ? AND term_id = ?", arguments: [groupId, term])
            }
        }
    }

    /// 詞彙表建議（design §17.5、R14.5）：從參加者、改過名字的說話者、接受過的校正、中文會議標題裡的英文詞找。
    /// 已經在詞彙表裡、被忽略過的不建議；出現越多次排越前面
    func glossarySuggestions(limit: Int = 12) throws -> [GlossarySuggestion] {
        try pool.read { db in
            var found: [String: (term: String, source: GlossarySuggestion.Source, count: Int)] = [:]
            func add(_ raw: String, _ source: GlossarySuggestion.Source) {
                let term = raw.trimmingCharacters(in: .whitespacesAndNewlines)
                guard (2...40).contains(term.count) else { return }
                let key = term.lowercased()
                if let existing = found[key] { found[key]?.count = existing.count + 1 } else { found[key] = (term, source, 1) }
            }
            let meetings = try Meeting.filter(Column("deleted_at") == nil).fetchAll(db)
            for meeting in meetings { meeting.participantList.forEach { add($0, .participant) } }
            let names = try String.fetchAll(db, sql: """
                SELECT s.name FROM speakers s JOIN meetings m ON m.id = s.meeting_id WHERE m.deleted_at IS NULL
                """)
            for name in names where !Self.isDefaultSpeakerName(name) { add(name, .speaker) }
            let accepted = try String.fetchAll(db, sql: "SELECT suggestion FROM corrections WHERE status = 'accepted'")
            for term in accepted where term.contains(where: { $0.isASCII && $0.isLetter }) { add(term, .correction) }
            // 中文、日文會議標題裡的英文詞通常是產品名、專案名；英文會議的標題就不拆了
            let word = #/[A-Za-z][A-Za-z0-9.+\-]{2,}/#
            for meeting in meetings where !meeting.meetingLanguage.profile.spaced {
                for match in meeting.title.matches(of: word) { add(String(match.output), .title) }
            }
            let existing = Set(try String.fetchAll(db, sql: "SELECT term FROM glossary").map { $0.lowercased() })
            let dismissed = Set(try String.fetchAll(db, sql: "SELECT term FROM glossary_dismissed").map { $0.lowercased() })
            return found.filter { !existing.contains($0.key) && !dismissed.contains($0.key) }
                .values.sorted { $0.count != $1.count ? $0.count > $1.count : $0.term < $1.term }
                .prefix(limit).map { GlossarySuggestion(term: $0.term, source: $0.source) }
        }
    }

    func dismissGlossarySuggestion(_ term: String) throws {
        try pool.write { db in
            try db.execute(sql: "INSERT OR IGNORE INTO glossary_dismissed (term) VALUES (?)", arguments: [term])
        }
    }

    // MARK: 儲存空間

    func setAudioFile(_ meetingId: Int64, _ filename: String) throws {
        try pool.write { db in
            try db.execute(sql: "UPDATE meetings SET audio_file = ? WHERE id = ?", arguments: [filename, meetingId])
        }
    }
}
