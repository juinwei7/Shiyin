import Foundation
import GRDB

/// 重點、參考文件、會議中的畫面（AppDatabase 照功能分檔，2026-12-01）
extension AppDatabase {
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

    /// 只刪資料庫裡的那一列（連搜尋索引），原始檔由呼叫的人在交易成功之後刪（雲端紀錄的套用，design §117.3）
    func deleteDocumentRow(_ id: Int64) throws -> MeetingDocument? {
        try pool.write { db -> MeetingDocument? in
            guard let document = try MeetingDocument.fetchOne(db, key: id) else { return nil }
            _ = try MeetingDocument.deleteOne(db, key: id)
            try db.execute(sql: "DELETE FROM search WHERE rowid = ?", arguments: [Self.screenRowidBase + id])
            return document
        }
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
}
