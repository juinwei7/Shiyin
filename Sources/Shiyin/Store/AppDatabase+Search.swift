import Foundation
import GRDB

/// 全文搜尋（FTS5）（AppDatabase 照功能分檔，2026-12-01）
extension AppDatabase {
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

    static func rebuildSearch(_ db: Database) throws {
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
}
