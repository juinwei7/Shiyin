import Foundation

/// 本地 MCP 的修改、刪除工具（design §133.2、R158）：使用者在設定允許後才叫得到（MCPAccess，檢查在 MCPTools.run）。
/// 寫入都經過 AppDatabase 原本的函式（版本、搜尋索引、雲端同步的標記照舊）；沒改到東西時回 No changes、不寫入。
/// Mac、Windows 同一份輸出（標準答案 mcp/calls.json）
extension MCPTools {
    // MARK: tools/list

    static func editDefinitions(meetingId: [String: Any],
                                tool: (String, String, String, [String: Any], [String]) -> [String: Any]) -> [[String: Any]] {
        let permission = "Needs the user's permission in Shiyin's settings."
        return [
            tool("update_meeting_notes", "Change meeting notes",
                 "Change sections of a meeting's AI notes. First read them with get_meeting_notes(format: \"json\"), then send only the sections to change, in the same JSON shape; sections you leave out stay as they are, and [] empties a section. To resolve open review questions (reviewItems), fix the notes and leave those questions out of reviewItems. The previous version stays in Shiyin's version history. \(permission)",
                 ["meeting_id": meetingId,
                  "notes": ["type": "object",
                            "description": "Only the sections to change: title, summary, decisions, actionItems, openQuestions, topics, custom, reviewItems, people (same shape as get_meeting_notes format json)."] as [String: Any]],
                 ["meeting_id", "notes"]),
            tool("update_meeting_info", "Change meeting details",
                 "Change a meeting's title, date, participants or folder; leave out what stays the same. Meetings can't be moved into or out of a shared folder this way. \(permission)",
                 ["meeting_id": meetingId,
                  "title": ["type": "string", "description": "New title."] as [String: Any],
                  "date": ["type": "string", "description": "Meeting date, like 2026-11-05."] as [String: Any],
                  "participants": ["type": "array", "items": ["type": "string"], "description": "Participant names; an empty list clears them."] as [String: Any],
                  "folder": ["type": ["string", "null"], "description": "Folder name or full path like Product / Client (as in list_meetings); null takes the meeting out of its folder."] as [String: Any]],
                 ["meeting_id"]),
            tool("rename_speaker", "Rename a speaker",
                 "Rename a speaker in a meeting, the same as renaming in Shiyin: the transcript and the notes use the new name, and Shiyin learns the voice if voice recognition is on. \(permission)",
                 ["meeting_id": meetingId,
                  "speaker": ["type": ["integer", "string"], "description": "Speaker number, or the name shown now (as in list_meetings or get_transcript)."] as [String: Any],
                  "name": ["type": "string", "description": "The speaker's new name."] as [String: Any]],
                 ["meeting_id", "speaker", "name"]),
            tool("replace_text", "Replace text",
                 "Replace text everywhere in a meeting's transcript and notes, the same as Shiyin's Replace, to fix misheard words or names. Matching is exact and case-sensitive. \(permission)",
                 ["meeting_id": meetingId,
                  "find": ["type": "string", "description": "The exact text to replace."] as [String: Any],
                  "replace": ["type": "string", "description": "The new text (can be empty)."] as [String: Any]],
                 ["meeting_id", "find", "replace"]),
            tool("delete_meeting", "Delete a meeting",
                 "Move a meeting to Shiyin's trash; the user can restore it within 30 days. Only works if the user allowed deleting in Shiyin's settings. Always confirm with the user first.",
                 ["meeting_id": meetingId], ["meeting_id"]),
        ]
    }

    // MARK: 共用

    /// 要改的會議：找得到（同讀的工具），而且沒有排隊、進行中的工作（轉錄、整理會整份換掉）
    private static func editable(_ args: [String: Any], _ db: AppDatabase) throws -> Meeting {
        let m = try meeting(args, db)
        if try db.hasActiveJobs(m.id ?? 0) {
            throw ArgumentError("Meeting \(m.id ?? 0) is still being transcribed or summarized in Shiyin. Try again after it finishes.")
        }
        return m
    }

    private static func changed(_ text: String) -> Result { Result(text: text + "\n", isError: false, changed: true) }
    private static func unchanged(_ text: String) -> Result { Result(text: text + "\n", isError: false) }

    // MARK: update_meeting_notes

    static let notesSections = ["title", "summary", "decisions", "actionItems", "openQuestions", "topics", "custom", "reviewItems", "people"]

    private static let itemShape = #"an object like {"text": "…", "time": "05:20"}"#
    private static let shapes: [String: String] = [
        "actionItems": #"an object like {"owner": "…", "task": "…", "due": "…", "time": "05:20"}"#,
        "topics": #"an object like {"title": "…", "start": "05:20", "points": [{"text": "…", "time": "05:20"}]}"#,
        "custom": #"an object like {"title": "…", "items": [{"text": "…", "time": "05:20"}]}"#,
        "reviewItems": #"an object like {"question": "…", "time": "05:20", "yesNo": false}"#,
        "people": #"an object like {"name": "…", "points": [{"text": "…", "time": "05:20"}]}"#,
    ]

    static func updateMeetingNotes(_ args: [String: Any], _ db: AppDatabase) throws -> Result {
        let m = try editable(args, db)
        let id = m.id ?? 0
        guard let given = args["notes"] as? [String: Any] else {
            throw ArgumentError(#"notes is required: an object with only the sections to change, like {"actionItems": [...]}. Read the current notes with get_meeting_notes(meeting_id: "# + "\(id), format: \"json\").")
        }
        for key in given.keys.sorted() where !notesSections.contains(key) {
            throw ArgumentError("Unknown notes section \"\(key)\". Sections: \(notesSections.joined(separator: ", ")).")
        }
        for section in notesSections { if let value = given[section] { try checkSection(section, value) } }
        let current = m.decodedNotes ?? MeetingNotes()
        var object = (try JSONSerialization.jsonObject(with: Data(current.jsonString().utf8)) as? [String: Any]) ?? [:]
        for (key, value) in given { object[key] = value }
        let updated = try JSONDecoder().decode(MeetingNotes.self, from: JSONSerialization.data(withJSONObject: object))
        let differs: [String: Bool] = [
            "title": current.title != updated.title, "summary": current.summary != updated.summary,
            "decisions": current.decisions != updated.decisions, "actionItems": current.actionItems != updated.actionItems,
            "openQuestions": current.openQuestions != updated.openQuestions, "topics": current.topics != updated.topics,
            "custom": current.custom != updated.custom, "reviewItems": current.reviewItems != updated.reviewItems,
            "people": current.people != updated.people,
        ]
        let sections = notesSections.filter { differs[$0] == true }
        guard !sections.isEmpty else { return unchanged("No changes: the notes of meeting \(id) already look like that.") }
        try db.saveNotes(id, notes: updated, by: nil, reason: String(localized: "AI 工具修改"))
        return changed("Saved the notes of meeting \(id): \(sections.joined(separator: ", ")). The previous version is kept in Shiyin's version history.")
    }

    /// 一個段落的格式：型別不對、少了必填的欄位就丟出「路徑 must be 樣子」（第一個錯就停）
    private static func checkSection(_ section: String, _ value: Any) throws {
        if section == "title" {
            guard value is String else { throw ArgumentError("title must be a string.") }
            return
        }
        guard let list = value as? [Any] else { throw ArgumentError("\(section) must be a list.") }
        for (i, element) in list.enumerated() {
            let path = "\(section)[\(i)]"
            let o = element as? [String: Any]
            let shape = shapes[section] ?? itemShape
            switch section {
            case "actionItems":
                guard let o, filled(o["task"]), optional(o["owner"]), optional(o["due"]), optional(o["time"]) else { throw shapeError(path, shape) }
            case "reviewItems":
                guard let o, filled(o["question"]), optional(o["time"]), o["yesNo"] == nil || isBool(o["yesNo"]) else { throw shapeError(path, shape) }
            case "topics", "custom", "people":
                let (titleKey, listKey) = section == "topics" ? ("title", "points") : section == "custom" ? ("title", "items") : ("name", "points")
                guard let o, filled(o[titleKey]), section != "topics" || optional(o["start"]), let points = o[listKey] as? [Any] else {
                    throw shapeError(path, shape)
                }
                for (j, point) in points.enumerated() { try checkItem(point, "\(path).\(listKey)[\(j)]") }
            default:
                try checkItem(element, path)
            }
        }
    }

    private static func checkItem(_ value: Any, _ path: String) throws {
        guard let o = value as? [String: Any], filled(o["text"]), optional(o["time"]) else { throw shapeError(path, itemShape) }
    }

    private static func shapeError(_ path: String, _ shape: String) -> ArgumentError { ArgumentError("\(path) must be \(shape).") }
    /// 必填的字串：有值、不是空白
    private static func filled(_ value: Any?) -> Bool { (value as? String).map { !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty } ?? false }
    /// 選填的字串：沒給，或是字串（null 也不行）
    private static func optional(_ value: Any?) -> Bool { value == nil || value is String }
    /// JSON 的 true、false（不是數字）
    private static func isBool(_ value: Any?) -> Bool { (value as? NSNumber).map { CFGetTypeID($0) == CFBooleanGetTypeID() } ?? false }

    // MARK: update_meeting_info

    static func updateMeetingInfo(_ args: [String: Any], _ db: AppDatabase) throws -> Result {
        let m = try editable(args, db)
        let id = m.id ?? 0
        let given = { (key: String) in args[key] != nil && !(args[key] is NSNull) }
        guard given("title") || given("date") || given("participants") || args["folder"] != nil else {
            throw ArgumentError("Give at least one of title, date, participants or folder.")
        }
        // 標題：沒給或跟顯示的一樣就留原本的值（不鎖標題，同會議資訊的表單）
        var title = m.title
        if given("title") {
            guard let t = text(args["title"]) else { throw ArgumentError("title can't be empty.") }
            if t != m.displayTitle { title = t }
        }
        var date = m.meetingDate
        if given("date") {
            // 真的日期：解析再轉回來要一樣（DateFormatter 會把 2026-02-30 寬鬆地當成 3 月 2 日）
            guard let d = text(args["date"]), d.wholeMatch(of: #/\d{4}-\d{2}-\d{2}/#) != nil, DateText.date(d).map(DateText.string) == d else {
                throw ArgumentError("date must be a date like 2026-11-05.")
            }
            date = d
        }
        var participants = m.participants
        if given("participants") {
            var names: [String]
            if let list = args["participants"] as? [Any] {
                guard list.allSatisfy({ $0 is String }) else { throw ArgumentError("participants must be a list of names.") }
                names = list.compactMap { ($0 as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty }
            } else if let single = args["participants"] as? String {
                var parsed = m
                parsed.participants = single
                names = parsed.participantList
            } else {
                throw ArgumentError("participants must be a list of names.")
            }
            if names != m.participantList { participants = names.joined(separator: "、") }  // l10n-skip
        }
        var folderId = m.folderId
        if args["folder"] != nil {
            let tree = try db.folderTree()
            folderId = try folder(text(args["folder"]), tree)
            if folderId != m.folderId, [m.folderId, folderId].contains(where: { (tree.folder($0)?.shared ?? 0) != 0 }) {
                throw ArgumentError("Moving meetings into or out of a shared folder shares or unshares them with other people, so the user needs to do it in Shiyin.")
            }
        }
        var fields: [String] = []
        if title != m.title { fields.append("title") }
        if date != m.meetingDate { fields.append("date") }
        if participants != m.participants { fields.append("participants") }
        if folderId != m.folderId { fields.append("folder") }
        guard !fields.isEmpty else { return unchanged("No changes: meeting \(id) already has these details.") }
        if title != m.title || date != m.meetingDate || participants != m.participants {
            // 沒改的不寫：拾音同時在整理時，剛取好的標題不會被這裡讀到的舊的蓋掉
            try db.updateInfo(id, title: title == m.title ? nil : title, date: date == m.meetingDate ? nil : date,
                              participants: participants == m.participants ? nil : participants)
        }
        if folderId != m.folderId { try db.setFolder([id], folderId: folderId) }
        return changed("Updated meeting \(id): \(fields.joined(separator: ", ")).")
    }

    /// 資料夾參數：nil（null、空的）是不放資料夾；完整路徑相同的優先，再找名稱相同的（只能一個）
    private static func folder(_ text: String?, _ tree: FolderTree) throws -> Int64? {
        guard let text else { return nil }
        let all = tree.sortedByPath()
        let path = text.components(separatedBy: "/").map { $0.trimmingCharacters(in: .whitespaces) }
        if let byPath = all.first(where: { tree.path($0) == path }) { return byPath }
        let named = all.filter { tree.folder($0)?.name == text }
        if named.count == 1 { return named[0] }
        if named.isEmpty {
            throw ArgumentError("Folder \"\(text)\" not found. Folders: \(all.isEmpty ? "(none)" : folderList(all, tree)).")
        }
        throw ArgumentError("There are \(named.count) folders named \"\(text)\". Use the full path: \(folderList(named, tree)).")
    }

    /// 訊息裡列資料夾的順序：照 Unicode 碼位，不跟系統語言（sortedByPath 照語言排，CI 的英文環境韓文會排在漢字前面），Mac、Windows 才一樣
    private static func folderList(_ ids: [Int64], _ tree: FolderTree) -> String {
        ids.map { tree.pathText($0) }.sorted { $0.unicodeScalars.lexicographicallyPrecedes($1.unicodeScalars) }.joined(separator: ", ")
    }

    // MARK: rename_speaker

    static func renameSpeaker(_ args: [String: Any], _ db: AppDatabase) throws -> Result {
        let m = try editable(args, db)
        let id = m.id ?? 0
        let stored = try speakerTable(db, id)
        let numbers = Set(stored.keys).union(try db.segments(id).compactMap(\.speaker)).sorted()
        let shown = numbers.map { ($0, speakerName(stored[$0] ?? "", idx: $0, m)) }
        let raw = args["speaker"]
        let wanted = (raw as? NSNumber).map { "\($0.intValue)" } ?? text(raw) ?? ""
        guard let target = shown.first(where: { "\($0.0)" == wanted }) ?? shown.first(where: { $0.1 == wanted }) else {
            guard !shown.isEmpty else { throw ArgumentError("Meeting \(id) has no speakers yet.") }
            throw ArgumentError("Meeting \(id) has no speaker \"\(wanted)\". Speakers: \(shown.map { "\($0.1) (\($0.0))" }.joined(separator: ", ")).")
        }
        guard let name = text(args["name"]) else { throw ArgumentError("name is required: the speaker's new name.") }
        guard name != target.1 else { return unchanged("No changes: speaker \(target.0) is already \(name).") }
        try db.renameSpeakerEverywhere(id, idx: target.0, name: name, old: target.1, learn: nil)
        return changed("Renamed \(target.1) to \(name) in meeting \(id), in the transcript and the notes.")
    }

    // MARK: replace_text

    static func replaceText(_ args: [String: Any], _ db: AppDatabase) throws -> Result {
        let m = try editable(args, db)
        let id = m.id ?? 0
        guard let find = args["find"] as? String, !find.isEmpty else {
            throw ArgumentError("find is required: the exact text to replace (case-sensitive).")
        }
        guard let replacement = args["replace"] as? String else { throw ArgumentError("replace is required: the new text (can be empty).") }
        let result = try db.replace(id, find: find, with: replacement)
        var parts: [String] = []
        if result.segmentsChanged > 0 { parts.append(count(result.segmentsChanged, "transcript line", "transcript lines")) }
        if result.notesChanged { parts.append("the notes") }
        guard !parts.isEmpty else { return unchanged("\"\(find)\" isn't in meeting \(id)'s transcript or notes (matching is case-sensitive).") }
        return changed("Replaced \"\(find)\" with \"\(replacement)\" in meeting \(id): \(parts.joined(separator: " and ")).")
    }

    // MARK: delete_meeting

    static func deleteMeeting(_ args: [String: Any], _ db: AppDatabase) throws -> Result {
        let m = try editable(args, db)
        let id = m.id ?? 0
        try db.setTrashed(id, true)
        return changed("Moved meeting \(id) (\(m.displayTitle)) to Shiyin's trash. The user can restore it there within 30 days.")
    }
}
