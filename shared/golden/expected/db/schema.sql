CREATE UNIQUE INDEX cloud_links_cloud ON cloud_links(account, cloud_id) WHERE cloud_id IS NOT NULL;
CREATE INDEX corrections_meeting ON corrections(meeting_id);
CREATE INDEX documents_meeting ON documents(meeting_id, id);
CREATE INDEX folders_parent ON folders (parent_id);
CREATE UNIQUE INDEX folders_sibling_name ON folders (COALESCE(parent_id, 0), name);
CREATE INDEX glossary_group_terms_term ON glossary_group_terms(term_id);
CREATE INDEX jobs_meeting ON jobs(meeting_id, id);
CREATE INDEX jobs_status ON jobs(status, id);
CREATE INDEX meeting_shares_meeting ON meeting_shares(meeting_id);
CREATE INDEX meetings_folder ON meetings(folder_id);
CREATE INDEX meetings_series ON meetings(series_id);
CREATE INDEX mic_pauses_meeting ON mic_pauses(meeting_id);
CREATE INDEX questions_meeting ON questions(meeting_id, id);
CREATE INDEX segments_meeting ON segments(meeting_id, seq);
CREATE INDEX voiceprints_person ON voiceprints(person_id);
CREATE TABLE bookmarks (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
  time       REAL NOT NULL,
  label      TEXT NOT NULL DEFAULT ''
);
CREATE TABLE clean_lines (
  segment_id INTEGER PRIMARY KEY REFERENCES segments(id) ON DELETE CASCADE,
  text       TEXT NOT NULL
);
CREATE TABLE cloud_deletes (
    account       TEXT NOT NULL,
    cloud_id      TEXT NOT NULL,
    base_revision INTEGER NOT NULL,
    PRIMARY KEY (account, cloud_id)
);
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
CREATE TABLE cloud_state (
    account          TEXT PRIMARY KEY,
    enabled_at       TEXT,
    cursor           TEXT,
    folders_revision INTEGER NOT NULL DEFAULT 0,
    folders_synced   TEXT
);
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
CREATE TABLE documents (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
  name       TEXT NOT NULL,
  file       TEXT NOT NULL,
  kind       TEXT NOT NULL,
  pages      TEXT NOT NULL,
  ocr        INTEGER NOT NULL DEFAULT 0,
  created_at TEXT NOT NULL
, at REAL);
CREATE TABLE drafts (
  meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
  key        TEXT NOT NULL,
  text       TEXT NOT NULL,
  updated_at TEXT NOT NULL,
  PRIMARY KEY (meeting_id, key)
);
CREATE TABLE folder_rules (
  folder_id   INTEGER PRIMARY KEY REFERENCES folders(id) ON DELETE CASCADE,
  keywords    TEXT NOT NULL DEFAULT '[]',
  people      TEXT NOT NULL DEFAULT '[]',
  template_id TEXT,
  series_id   INTEGER REFERENCES series(id) ON DELETE SET NULL,
  created_at  TEXT NOT NULL
);
CREATE TABLE "folders" (
  id            INTEGER PRIMARY KEY AUTOINCREMENT,
  name          TEXT NOT NULL,
  created_at    TEXT NOT NULL,
  cloud_id      TEXT,
  shared        INTEGER NOT NULL DEFAULT 0,
  shared_others INTEGER NOT NULL DEFAULT 0,
  parent_id     INTEGER REFERENCES folders(id) ON DELETE CASCADE
);
CREATE TABLE glossary (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  term       TEXT NOT NULL UNIQUE,
  created_at TEXT NOT NULL
);
CREATE TABLE glossary_dismissed (term TEXT PRIMARY KEY COLLATE NOCASE);
CREATE TABLE glossary_group_terms (
  group_id INTEGER NOT NULL REFERENCES glossary_groups(id) ON DELETE CASCADE,
  term_id  INTEGER NOT NULL REFERENCES glossary(id) ON DELETE CASCADE,
  PRIMARY KEY (group_id, term_id)
);
CREATE TABLE glossary_groups (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  name       TEXT NOT NULL UNIQUE COLLATE NOCASE,
  created_at TEXT NOT NULL
);
CREATE TABLE grdb_migrations (identifier TEXT NOT NULL PRIMARY KEY);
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
, crashes INTEGER NOT NULL DEFAULT 0, error_kind TEXT, priority INTEGER NOT NULL DEFAULT 0);
CREATE TABLE meeting_edits (
  meeting_id  INTEGER PRIMARY KEY REFERENCES meetings(id) ON DELETE CASCADE,
  snapshot    TEXT NOT NULL,
  audio_file  TEXT NOT NULL,
  split_into  TEXT NOT NULL DEFAULT '[]',
  merged_from TEXT NOT NULL DEFAULT '[]',
  created_at  TEXT NOT NULL,
  edited_at   TEXT NOT NULL
);
CREATE TABLE meeting_shares (
  meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
  server     TEXT NOT NULL,
  share_id   TEXT NOT NULL,
  created_at TEXT NOT NULL,
  PRIMARY KEY (server, share_id)
);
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
, template_id TEXT NOT NULL DEFAULT 'general', user_notes  TEXT NOT NULL DEFAULT '', source      TEXT NOT NULL DEFAULT 'import', channels    TEXT NOT NULL DEFAULT 'mic', deleted_at  TEXT, language TEXT NOT NULL DEFAULT 'zh', notes_draft INTEGER NOT NULL DEFAULT 0, transcribed_with TEXT NOT NULL DEFAULT '', min_speakers INTEGER, speaker_check REAL, speaker_hint_dismissed INTEGER NOT NULL DEFAULT 0, folder_decided INTEGER NOT NULL DEFAULT 0, series_id INTEGER REFERENCES series(id) ON DELETE SET NULL, notes_template TEXT, folder_id INTEGER REFERENCES folders(id) ON DELETE SET NULL, shared_from TEXT, shared_id TEXT, cloud_excluded INTEGER NOT NULL DEFAULT 0, cloud_version TEXT, cloud_edited_at TEXT, audio_used_at TEXT, source_url TEXT NOT NULL DEFAULT '', language_source TEXT NOT NULL DEFAULT 'default', detected_from TEXT);
CREATE TABLE mic_pauses (
    id         INTEGER PRIMARY KEY AUTOINCREMENT,
    meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
    start      REAL NOT NULL,
    end        REAL NOT NULL
);
CREATE TABLE notes_versions (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
  notes      TEXT NOT NULL,
  reason     TEXT NOT NULL,
  created_at TEXT NOT NULL
, template_id TEXT);
CREATE TABLE people (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  name       TEXT NOT NULL UNIQUE COLLATE NOCASE,
  created_at TEXT NOT NULL
);
CREATE TABLE questions (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  meeting_id INTEGER REFERENCES meetings(id) ON DELETE CASCADE,
  scope      TEXT NOT NULL DEFAULT '',
  question   TEXT NOT NULL,
  answer     TEXT NOT NULL,
  provider   TEXT NOT NULL,
  created_at TEXT NOT NULL
);
CREATE VIRTUAL TABLE search USING fts5(meeting_id UNINDEXED, kind UNINDEXED, ref UNINDEXED, text, tokenize = 'trigram');
CREATE TABLE 'search_config'(k PRIMARY KEY, v) WITHOUT ROWID;
CREATE TABLE 'search_content'(id INTEGER PRIMARY KEY, c0, c1, c2, c3);
CREATE TABLE 'search_data'(id INTEGER PRIMARY KEY, block BLOB);
CREATE TABLE 'search_docsize'(id INTEGER PRIMARY KEY, sz BLOB);
CREATE TABLE 'search_idx'(segid, term, pgno, PRIMARY KEY(segid, term)) WITHOUT ROWID;
CREATE TABLE segments (
  id             INTEGER PRIMARY KEY AUTOINCREMENT,
  meeting_id     INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
  seq            INTEGER NOT NULL,
  start          REAL NOT NULL,
  end            REAL NOT NULL,
  text           TEXT NOT NULL,
  low_confidence INTEGER NOT NULL DEFAULT 0
, speaker INTEGER, kind TEXT NOT NULL DEFAULT 'final', channel INTEGER, speaker_manual INTEGER NOT NULL DEFAULT 0);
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
CREATE TABLE speaker_undo (
  meeting_id INTEGER PRIMARY KEY REFERENCES meetings(id) ON DELETE CASCADE,
  snapshot   TEXT NOT NULL,
  label      TEXT NOT NULL,
  created_at TEXT NOT NULL
);
CREATE TABLE speakers (
  meeting_id INTEGER NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
  idx        INTEGER NOT NULL,
  name       TEXT NOT NULL, name_source TEXT NOT NULL DEFAULT 'default', person_id INTEGER REFERENCES people(id) ON DELETE SET NULL, embedding BLOB, speech_seconds REAL NOT NULL DEFAULT 0, audio_source TEXT NOT NULL DEFAULT 'mix', suggested_name TEXT, suggestion_reason TEXT, suggestion_time TEXT, learn_voice INTEGER NOT NULL DEFAULT 1,
  PRIMARY KEY (meeting_id, idx)
);
CREATE TABLE sqlite_sequence(name,seq);
CREATE TABLE templates (
  id         TEXT PRIMARY KEY,
  name       TEXT NOT NULL,
  builtin    INTEGER NOT NULL,
  definition TEXT NOT NULL,
  updated_at TEXT NOT NULL
);
CREATE TABLE voiceprints (
  id           INTEGER PRIMARY KEY AUTOINCREMENT,
  person_id    INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
  embedding    BLOB NOT NULL,
  audio_source TEXT NOT NULL,
  meeting_id   INTEGER REFERENCES meetings(id) ON DELETE SET NULL,
  speaker_idx  INTEGER,
  created_at   TEXT NOT NULL
);
CREATE TRIGGER clean_lines_text AFTER UPDATE OF text ON segments
BEGIN
  DELETE FROM clean_lines WHERE segment_id = NEW.id;
END;
CREATE TRIGGER cloud_bookmarks_delete AFTER DELETE ON bookmarks
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = OLD.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = OLD.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = OLD.meeting_id AND excluded = 0);
    END;
CREATE TRIGGER cloud_bookmarks_insert AFTER INSERT ON bookmarks
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = NEW.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = NEW.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = NEW.meeting_id AND excluded = 0);
    END;
CREATE TRIGGER cloud_bookmarks_update AFTER UPDATE OF time, label ON bookmarks
    WHEN OLD.time IS NOT NEW.time OR OLD.label IS NOT NEW.label
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = NEW.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = NEW.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = NEW.meeting_id AND excluded = 0);
    END;
CREATE TRIGGER cloud_documents_delete AFTER DELETE ON documents
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = OLD.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = OLD.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = OLD.meeting_id AND excluded = 0);
    END;
CREATE TRIGGER cloud_documents_insert AFTER INSERT ON documents
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = NEW.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = NEW.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = NEW.meeting_id AND excluded = 0);
    END;
CREATE TRIGGER cloud_documents_update AFTER UPDATE OF name, pages, at ON documents
    WHEN OLD.name IS NOT NEW.name OR OLD.pages IS NOT NEW.pages OR OLD.at IS NOT NEW.at
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = NEW.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = NEW.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = NEW.meeting_id AND excluded = 0);
    END;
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
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = NEW.id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = NEW.id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = NEW.id AND excluded = 0);
    END;
CREATE TRIGGER cloud_meetings_deleted AFTER DELETE ON meetings
    BEGIN
        INSERT OR REPLACE INTO cloud_deletes (account, cloud_id, base_revision)
            SELECT account, cloud_id, revision FROM cloud_links
            WHERE meeting_id = OLD.id AND excluded = 0 AND cloud_id IS NOT NULL AND revision IS NOT NULL;
        DELETE FROM cloud_links WHERE meeting_id = OLD.id;
    END;
CREATE TRIGGER cloud_meetings_edited AFTER UPDATE OF cloud_version ON meetings
    WHEN OLD.cloud_version IS NOT NEW.cloud_version
    BEGIN
        UPDATE meetings SET cloud_edited_at = strftime('%Y-%m-%dT%H:%M:%SZ', 'now') WHERE id = NEW.id;
    END;
CREATE TRIGGER cloud_segments_delete AFTER DELETE ON segments WHEN OLD.kind = 'final'
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = OLD.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = OLD.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = OLD.meeting_id AND excluded = 0);
    END;
CREATE TRIGGER cloud_segments_insert AFTER INSERT ON segments WHEN NEW.kind = 'final'
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = NEW.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = NEW.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = NEW.meeting_id AND excluded = 0);
    END;
CREATE TRIGGER cloud_segments_update AFTER UPDATE OF start, end, text, low_confidence, speaker ON segments
    WHEN OLD.start IS NOT NEW.start OR OLD.end IS NOT NEW.end OR OLD.text IS NOT NEW.text OR OLD.low_confidence IS NOT NEW.low_confidence
         OR OLD.speaker IS NOT NEW.speaker
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = NEW.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = NEW.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = NEW.meeting_id AND excluded = 0);
    END;
CREATE TRIGGER cloud_speakers_delete AFTER DELETE ON speakers
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = OLD.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = OLD.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = OLD.meeting_id AND excluded = 0);
    END;
CREATE TRIGGER cloud_speakers_insert AFTER INSERT ON speakers
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = NEW.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = NEW.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = NEW.meeting_id AND excluded = 0);
    END;
CREATE TRIGGER cloud_speakers_update AFTER UPDATE OF name ON speakers WHEN OLD.name IS NOT NEW.name
    BEGIN
        UPDATE cloud_links SET dirty = 1 WHERE meeting_id = NEW.meeting_id AND excluded = 0 AND dirty <> 1;
        UPDATE meetings SET cloud_version = lower(hex(randomblob(16)))
            WHERE id = NEW.meeting_id AND EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = NEW.meeting_id AND excluded = 0);
    END;
