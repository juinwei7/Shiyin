import Foundation
import GRDB

/// 資料庫的 migration（v1 起，已經出貨的不能改；AppDatabase 照功能分檔，2026-12-01）
extension AppDatabase {
    static var migrator: DatabaseMigrator { makeMigrator() }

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
        // 雲端紀錄（design §117.2、R144）：哪個帳號的、雲端的 id 和版本、要不要上傳（trigger 標）、衝突、錄音；同步的狀態、刪掉的要通知雲端
        migrator.registerMigration("v25") { db in
            try db.execute(sql: Self.cloudRecordsSQL)
        }
        // 雲端紀錄和 iCloud 一起用（design §124.7、R147.5）：同步狀態改成每個帳號一列、內容版本、不再同步這場
        migrator.registerMigration("v26") { db in
            try db.execute(sql: Self.cloudLinksSQL)
        }
        migrator.registerMigration("v27") { db in
            try db.execute(sql: Self.cloudEditedSQL)
        }
        migrator.registerMigration("v28") { db in
            try db.execute(sql: Self.sharedFoldersSQL)
        }
        // 子資料夾（design §128.1、R153）：名字只在同一層裡不重複、上層
        migrator.registerMigration("v29") { db in
            try db.execute(sql: Self.subfoldersSQL)
        }
        // 從網址匯入的來源網址（design §131.6、R156.8）
        migrator.registerMigration("v30") { db in
            try db.execute(sql: Self.sourceURLSQL)
        }
        // 會議語言是誰定的、整場確認語言換掉之前的語言（design §138.3、R166.3）
        migrator.registerMigration("v31") { db in
            try db.execute(sql: Self.languageSourceSQL)
        }
        return migrator
    }

    /// migration v29 的 SQL（design §128.1；Windows 的 MigrationSql.V29 逐字相同）：子資料夾。
    /// 拿掉 name 的 UNIQUE 只能重建表：建新表、搬資料、刪舊表、新表改名（先把舊表改名的話，參照它的 meetings.folder_id、
    /// folder_rules.folder_id 會跟著改到舊表）。遷移時外鍵是關的（GRDB 的遷移），id 照搬、參照不用動；
    /// AUTOINCREMENT 的下一號：新表的 sqlite_sequence 設成舊表的下一號和現有最大 id 取大的（刪掉的最大號不會再被用，
    /// 側欄的展開、順序用 folderid:<id> 記），改名時那一列跟著改名
    nonisolated static let subfoldersSQL = """
        CREATE TABLE folders_new (
          id            INTEGER PRIMARY KEY AUTOINCREMENT,
          name          TEXT NOT NULL,
          created_at    TEXT NOT NULL,
          cloud_id      TEXT,
          shared        INTEGER NOT NULL DEFAULT 0,
          shared_others INTEGER NOT NULL DEFAULT 0,
          parent_id     INTEGER REFERENCES folders(id) ON DELETE CASCADE
        );
        INSERT INTO folders_new (id, name, created_at, cloud_id, shared, shared_others)
          SELECT id, name, created_at, cloud_id, shared, shared_others FROM folders;
        DELETE FROM sqlite_sequence WHERE name = 'folders_new';
        INSERT INTO sqlite_sequence (name, seq) SELECT 'folders_new', MAX(COALESCE((SELECT seq FROM sqlite_sequence WHERE name = 'folders'), 0), COALESCE((SELECT MAX(id) FROM folders_new), 0));
        DROP TABLE folders;
        ALTER TABLE folders_new RENAME TO folders;
        CREATE UNIQUE INDEX folders_sibling_name ON folders (COALESCE(parent_id, 0), name);
        CREATE INDEX folders_parent ON folders (parent_id);
        """

    /// migration v27 的 SQL（design §117.4；Windows 的 MigrationSql.V27 逐字相同）：兩台都改了以最後改的為準，
    /// 改的時間在內容版本換了時記下（套用遠端的版本、還原內容版本時由 setCloudVersion 另外蓋掉）
    nonisolated static let cloudEditedSQL = """
        ALTER TABLE meetings ADD COLUMN cloud_edited_at TEXT;
        CREATE TRIGGER cloud_meetings_edited AFTER UPDATE OF cloud_version ON meetings
            WHEN OLD.cloud_version IS NOT NEW.cloud_version
            BEGIN
                UPDATE meetings SET cloud_edited_at = strftime('%Y-%m-%dT%H:%M:%SZ', 'now') WHERE id = NEW.id;
            END;
        """

    /// migration v28 的 SQL（design §126.2、§127；Windows 的 MigrationSql.V28 逐字相同）：
    /// 共用資料夾（0 一般、1 我建立的、2 我加入的；同事放的場數只顯示用）、這台最後一次用到錄音的時間（本機只留最近的錄音）
    /// migration v30 的 SQL（design §131.6；Windows 的 MigrationSql.V30 逐字相同）：從網址匯入的來源網址
    nonisolated static let sourceURLSQL = """
        ALTER TABLE meetings ADD COLUMN source_url TEXT NOT NULL DEFAULT '';
        """

    /// migration v31 的 SQL（design §138.3；Windows 的 MigrationSql.V31 逐字相同）：會議語言是誰定的（default 照預設、detected 偵測換的、
    /// manual 使用者選的）、正式轉錄前整場確認語言換掉之前的語言（會議頁「改回」用，提示收掉就清掉）
    nonisolated static let languageSourceSQL = """
        ALTER TABLE meetings ADD COLUMN language_source TEXT NOT NULL DEFAULT 'default';
        ALTER TABLE meetings ADD COLUMN detected_from TEXT;
        """

    nonisolated static let sharedFoldersSQL = """
        ALTER TABLE folders ADD COLUMN shared INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE folders ADD COLUMN shared_others INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE meetings ADD COLUMN audio_used_at TEXT;
        """

    /// 改了要上傳（v26）：這場沒排除的 link 都標成 1、換一個新的內容版本（只有在同步的會議才換，沒同步的不動）
    nonisolated private static func cloudChanged(_ meeting: String) -> String {
        """
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = \(meeting) AND excluded = 0 AND dirty <> 1;
                UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
                    WHERE id = \(meeting) AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = \(meeting) AND excluded = 0);
        """
    }

    /// migration v26 的 SQL（design §124.7；Windows 的 MigrationSql.V26 逐字相同）。
    /// cloud_links：每場會議對每個帳號一列（v25 放在 meetings 的 cloud_* 搬過來，那些欄位、trigger、索引拿掉）；
    /// conflict_version：衝突時遠端那份的內容版本（這台變成同一份時衝突就消掉）；
    /// excluded：那個帳號的雲端整個清掉了（只停那一邊）；meetings.cloud_excluded：使用者選了「不再同步這場」（v25 的 cloud_account = ''）；
    /// meetings.cloud_version：內容版本，改了就換、套用遠端的版本時設成遠端的（同一份修改從兩邊到不算衝突）
    nonisolated static let cloudLinksSQL = """
        CREATE TABLE cloud_links (
            meeting_id  INTEGER NOT NULL,
            account     TEXT NOT NULL,
            cloud_id    TEXT,
            revision    INTEGER,
            dirty       INTEGER NOT NULL DEFAULT 0,
            conflict    INTEGER,
            conflict_version TEXT,
            audio_sha   TEXT,
            audio_local TEXT,
            excluded    INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (meeting_id, account)
        );
        CREATE UNIQUE INDEX cloud_links_cloud ON cloud_links(account, cloud_id) WHERE cloud_id IS NOT NULL;
        INSERT INTO cloud_links (meeting_id, account, cloud_id, revision, dirty, conflict, audio_sha, audio_local)
            SELECT id, cloud_account, cloud_id, cloud_revision, cloud_dirty, cloud_conflict, cloud_audio_sha, cloud_audio_local
            FROM meetings WHERE cloud_account IS NOT NULL AND cloud_account <> '';
        ALTER TABLE meetings ADD COLUMN cloud_excluded INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE meetings ADD COLUMN cloud_version TEXT;
        UPDATE meetings SET cloud_excluded = 1 WHERE cloud_account = '';
        DROP TRIGGER cloud_meetings_changed;
        DROP TRIGGER cloud_meetings_deleted;
        DROP TRIGGER cloud_segments_insert;
        DROP TRIGGER cloud_segments_update;
        DROP TRIGGER cloud_segments_delete;
        DROP TRIGGER cloud_speakers_insert;
        DROP TRIGGER cloud_speakers_update;
        DROP TRIGGER cloud_speakers_delete;
        DROP TRIGGER cloud_bookmarks_insert;
        DROP TRIGGER cloud_bookmarks_update;
        DROP TRIGGER cloud_bookmarks_delete;
        DROP TRIGGER cloud_documents_insert;
        DROP TRIGGER cloud_documents_update;
        DROP TRIGGER cloud_documents_delete;
        DROP INDEX meetings_cloud;
        ALTER TABLE meetings DROP COLUMN cloud_account;
        ALTER TABLE meetings DROP COLUMN cloud_id;
        ALTER TABLE meetings DROP COLUMN cloud_revision;
        ALTER TABLE meetings DROP COLUMN cloud_dirty;
        ALTER TABLE meetings DROP COLUMN cloud_conflict;
        ALTER TABLE meetings DROP COLUMN cloud_audio_sha;
        ALTER TABLE meetings DROP COLUMN cloud_audio_local;
        CREATE TRIGGER cloud_meetings_changed AFTER UPDATE OF title, title_locked, meeting_date, participants, duration_seconds, notes, notes_by,
            template_id, user_notes, channels, folder_id, language, deleted_at, audio_file ON meetings
            WHEN OLD.title IS NOT NEW.title OR OLD.title_locked IS NOT NEW.title_locked
                 OR OLD.meeting_date IS NOT NEW.meeting_date OR OLD.participants IS NOT NEW.participants
                 OR OLD.duration_seconds IS NOT NEW.duration_seconds OR OLD.notes IS NOT NEW.notes
                 OR OLD.notes_by IS NOT NEW.notes_by OR OLD.template_id IS NOT NEW.template_id
                 OR OLD.user_notes IS NOT NEW.user_notes OR OLD.channels IS NOT NEW.channels
                 OR OLD.folder_id IS NOT NEW.folder_id OR OLD.language IS NOT NEW.language
                 OR OLD.deleted_at IS NOT NEW.deleted_at OR OLD.audio_file IS NOT NEW.audio_file
            BEGIN
                \(cloudChanged("NEW.id"))
            END;
        CREATE TRIGGER cloud_meetings_deleted AFTER DELETE ON meetings
            BEGIN
                INSERT OR REPLACE INTO cloud_deletes (account, cloud_id, base_revision)
                    SELECT account, cloud_id, revision FROM cloud_links
                    WHERE meeting_id = OLD.id AND excluded = 0 AND cloud_id IS NOT NULL AND revision IS NOT NULL;
                DELETE FROM cloud_links WHERE meeting_id = OLD.id;
            END;
        CREATE TRIGGER cloud_segments_insert AFTER INSERT ON segments WHEN NEW.kind = 'final'
            BEGIN
                \(cloudChanged("NEW.meeting_id"))
            END;
        CREATE TRIGGER cloud_segments_update AFTER UPDATE OF start, end, text, low_confidence, speaker ON segments
            WHEN OLD.start IS NOT NEW.start OR OLD.end IS NOT NEW.end OR OLD.text IS NOT NEW.text OR OLD.low_confidence IS NOT NEW.low_confidence
                 OR OLD.speaker IS NOT NEW.speaker
            BEGIN
                \(cloudChanged("NEW.meeting_id"))
            END;
        CREATE TRIGGER cloud_segments_delete AFTER DELETE ON segments WHEN OLD.kind = 'final'
            BEGIN
                \(cloudChanged("OLD.meeting_id"))
            END;
        CREATE TRIGGER cloud_speakers_insert AFTER INSERT ON speakers
            BEGIN
                \(cloudChanged("NEW.meeting_id"))
            END;
        CREATE TRIGGER cloud_speakers_update AFTER UPDATE OF name ON speakers WHEN OLD.name IS NOT NEW.name
            BEGIN
                \(cloudChanged("NEW.meeting_id"))
            END;
        CREATE TRIGGER cloud_speakers_delete AFTER DELETE ON speakers
            BEGIN
                \(cloudChanged("OLD.meeting_id"))
            END;
        CREATE TRIGGER cloud_bookmarks_insert AFTER INSERT ON bookmarks
            BEGIN
                \(cloudChanged("NEW.meeting_id"))
            END;
        CREATE TRIGGER cloud_bookmarks_update AFTER UPDATE OF time, label ON bookmarks
            WHEN OLD.time IS NOT NEW.time OR OLD.label IS NOT NEW.label
            BEGIN
                \(cloudChanged("NEW.meeting_id"))
            END;
        CREATE TRIGGER cloud_bookmarks_delete AFTER DELETE ON bookmarks
            BEGIN
                \(cloudChanged("OLD.meeting_id"))
            END;
        CREATE TRIGGER cloud_documents_insert AFTER INSERT ON documents
            BEGIN
                \(cloudChanged("NEW.meeting_id"))
            END;
        CREATE TRIGGER cloud_documents_update AFTER UPDATE OF name, pages, at ON documents
            WHEN OLD.name IS NOT NEW.name OR OLD.pages IS NOT NEW.pages OR OLD.at IS NOT NEW.at
            BEGIN
                \(cloudChanged("NEW.meeting_id"))
            END;
        CREATE TRIGGER cloud_documents_delete AFTER DELETE ON documents
            BEGIN
                \(cloudChanged("OLD.meeting_id"))
            END;
        """

    /// migration v25 的 SQL（design §117.2；Windows 的 MigrationSql.V25 逐字相同）。
    /// cloud_account：這場存到哪個帳號（「伺服器網址 信箱」），null 是還沒決定、空字串是這場不同步；
    /// cloud_dirty：0 已同步、1 改過要上傳（trigger 標）、2 上傳中（上傳中又改了會變回 1）；
    /// cloud_conflict：衝突時雲端的版本（雲端刪掉了是 -1）；cloud_audio_local：雲端那份錄音在這台的檔（大小:修改時間），pending 是還沒下載
    nonisolated static let cloudRecordsSQL = """
        ALTER TABLE meetings ADD COLUMN cloud_account TEXT;
        ALTER TABLE meetings ADD COLUMN cloud_id TEXT;
        ALTER TABLE meetings ADD COLUMN cloud_revision INTEGER;
        ALTER TABLE meetings ADD COLUMN cloud_dirty INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE meetings ADD COLUMN cloud_conflict INTEGER;
        ALTER TABLE meetings ADD COLUMN cloud_audio_sha TEXT;
        ALTER TABLE meetings ADD COLUMN cloud_audio_local TEXT;
        ALTER TABLE folders ADD COLUMN cloud_id TEXT;
        CREATE UNIQUE INDEX meetings_cloud ON meetings(cloud_account, cloud_id) WHERE cloud_id IS NOT NULL;
        CREATE TABLE cloud_state (
            account          TEXT PRIMARY KEY,
            enabled_at       TEXT,
            cursor           TEXT,
            folders_revision INTEGER NOT NULL DEFAULT 0,
            folders_synced   TEXT
        );
        CREATE TABLE cloud_deletes (
            account       TEXT NOT NULL,
            cloud_id      TEXT NOT NULL,
            base_revision INTEGER NOT NULL,
            PRIMARY KEY (account, cloud_id)
        );
        CREATE TRIGGER cloud_meetings_changed AFTER UPDATE OF title, title_locked, meeting_date, participants, duration_seconds, notes, notes_by,
            template_id, user_notes, channels, folder_id, language, deleted_at, audio_file ON meetings
            WHEN NEW.cloud_account IS NOT NULL AND NEW.cloud_account <> '' AND NEW.cloud_dirty <> 1 AND (
                 OLD.title IS NOT NEW.title OR OLD.title_locked IS NOT NEW.title_locked
                 OR OLD.meeting_date IS NOT NEW.meeting_date OR OLD.participants IS NOT NEW.participants
                 OR OLD.duration_seconds IS NOT NEW.duration_seconds OR OLD.notes IS NOT NEW.notes
                 OR OLD.notes_by IS NOT NEW.notes_by OR OLD.template_id IS NOT NEW.template_id
                 OR OLD.user_notes IS NOT NEW.user_notes OR OLD.channels IS NOT NEW.channels
                 OR OLD.folder_id IS NOT NEW.folder_id OR OLD.language IS NOT NEW.language
                 OR OLD.deleted_at IS NOT NEW.deleted_at OR OLD.audio_file IS NOT NEW.audio_file)
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = NEW.id; END;
        CREATE TRIGGER cloud_meetings_deleted AFTER DELETE ON meetings
            WHEN OLD.cloud_account IS NOT NULL AND OLD.cloud_account <> '' AND OLD.cloud_id IS NOT NULL AND OLD.cloud_revision IS NOT NULL
            BEGIN INSERT OR REPLACE INTO cloud_deletes (account, cloud_id, base_revision) VALUES (OLD.cloud_account, OLD.cloud_id, OLD.cloud_revision); END;
        CREATE TRIGGER cloud_segments_insert AFTER INSERT ON segments WHEN NEW.kind = 'final'
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = NEW.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        CREATE TRIGGER cloud_segments_update AFTER UPDATE OF start, end, text, low_confidence, speaker ON segments
            WHEN OLD.start IS NOT NEW.start OR OLD.end IS NOT NEW.end OR OLD.text IS NOT NEW.text OR OLD.low_confidence IS NOT NEW.low_confidence
                 OR OLD.speaker IS NOT NEW.speaker
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = NEW.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        CREATE TRIGGER cloud_segments_delete AFTER DELETE ON segments WHEN OLD.kind = 'final'
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = OLD.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        CREATE TRIGGER cloud_speakers_insert AFTER INSERT ON speakers
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = NEW.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        CREATE TRIGGER cloud_speakers_update AFTER UPDATE OF name ON speakers WHEN OLD.name IS NOT NEW.name
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = NEW.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        CREATE TRIGGER cloud_speakers_delete AFTER DELETE ON speakers
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = OLD.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        CREATE TRIGGER cloud_bookmarks_insert AFTER INSERT ON bookmarks
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = NEW.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        CREATE TRIGGER cloud_bookmarks_update AFTER UPDATE OF time, label ON bookmarks
            WHEN OLD.time IS NOT NEW.time OR OLD.label IS NOT NEW.label
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = NEW.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        CREATE TRIGGER cloud_bookmarks_delete AFTER DELETE ON bookmarks
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = OLD.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        CREATE TRIGGER cloud_documents_insert AFTER INSERT ON documents
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = NEW.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        CREATE TRIGGER cloud_documents_update AFTER UPDATE OF name, pages, at ON documents
            WHEN OLD.name IS NOT NEW.name OR OLD.pages IS NOT NEW.pages OR OLD.at IS NOT NEW.at
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = NEW.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        CREATE TRIGGER cloud_documents_delete AFTER DELETE ON documents
            BEGIN UPDATE meetings SET cloud_dirty = 1 WHERE id = OLD.meeting_id AND cloud_account IS NOT NULL AND cloud_account <> '' AND cloud_dirty <> 1; END;
        """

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
}
