using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Text;

namespace Shiyin.Services.Mcp;

/// <summary>
/// 本地 MCP 的修改、刪除工具（M§133.2、R158、design-windows §11.80）：使用者在設定允許後才叫得到（McpAccess，檢查在 Run）。
/// 寫入都經過 AppDatabase 原本的函式（版本、搜尋索引、雲端同步的標記照舊）；沒改到東西時回 No changes、不寫入。
/// 跟 Mac 的 MCPTools+Edit 同一份輸出（標準答案 mcp/calls.json）
/// </summary>
public static partial class McpTools
{
    // MARK: tools/list

    static IEnumerable<JsonObject> EditDefinitions(Func<JsonObject> meetingId, Func<string, string, string, JsonObject, string[], JsonObject> tool)
    {
        const string permission = "Needs the user's permission in Shiyin's settings.";
        JsonObject Str(string description) => new() { ["type"] = "string", ["description"] = description };
        return
        [
            tool("update_meeting_notes", "Change meeting notes",
                "Change sections of a meeting's AI notes. First read them with get_meeting_notes(format: \"json\"), then send only the sections to change, in the same JSON shape; sections you leave out stay as they are, and [] empties a section. To resolve open review questions (reviewItems), fix the notes and leave those questions out of reviewItems. The previous version stays in Shiyin's version history. " + permission,
                new JsonObject
                {
                    ["meeting_id"] = meetingId(),
                    ["notes"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["description"] = "Only the sections to change: title, summary, decisions, actionItems, openQuestions, topics, custom, reviewItems, people (same shape as get_meeting_notes format json).",
                    },
                },
                ["meeting_id", "notes"]),
            tool("update_meeting_info", "Change meeting details",
                "Change a meeting's title, date, participants or folder; leave out what stays the same. Meetings can't be moved into or out of a shared folder this way. " + permission,
                new JsonObject
                {
                    ["meeting_id"] = meetingId(),
                    ["title"] = Str("New title."),
                    ["date"] = Str("Meeting date, like 2026-11-05."),
                    ["participants"] = new JsonObject
                    {
                        ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Participant names; an empty list clears them.",
                    },
                    ["folder"] = new JsonObject
                    {
                        ["type"] = new JsonArray("string", "null"),
                        ["description"] = "Folder name or full path like Product / Client (as in list_meetings); null takes the meeting out of its folder.",
                    },
                },
                ["meeting_id"]),
            tool("rename_speaker", "Rename a speaker",
                "Rename a speaker in a meeting, the same as renaming in Shiyin: the transcript and the notes use the new name, and Shiyin learns the voice if voice recognition is on. " + permission,
                new JsonObject
                {
                    ["meeting_id"] = meetingId(),
                    ["speaker"] = new JsonObject
                    {
                        ["type"] = new JsonArray("integer", "string"),
                        ["description"] = "Speaker number, or the name shown now (as in list_meetings or get_transcript).",
                    },
                    ["name"] = Str("The speaker's new name."),
                },
                ["meeting_id", "speaker", "name"]),
            tool("replace_text", "Replace text",
                "Replace text everywhere in a meeting's transcript and notes, the same as Shiyin's Replace, to fix misheard words or names. Matching is exact and case-sensitive. " + permission,
                new JsonObject { ["meeting_id"] = meetingId(), ["find"] = Str("The exact text to replace."), ["replace"] = Str("The new text (can be empty).") },
                ["meeting_id", "find", "replace"]),
            tool("delete_meeting", "Delete a meeting",
                "Move a meeting to Shiyin's trash; the user can restore it within 30 days. Only works if the user allowed deleting in Shiyin's settings. Always confirm with the user first.",
                new JsonObject { ["meeting_id"] = meetingId() }, ["meeting_id"]),
        ];
    }

    // MARK: 共用

    /// <summary>要改的會議：找得到（同讀的工具），而且沒有排隊、進行中的工作（轉錄、整理會整份換掉）</summary>
    static Meeting Editable(JsonObject args, AppDatabase db)
    {
        var m = FindMeeting(args, db);
        if (db.HasActiveJobs(m.Id ?? 0))
            throw new ArgumentError($"Meeting {m.Id ?? 0} is still being transcribed or summarized in Shiyin. Try again after it finishes.");
        return m;
    }

    static Result ChangedResult(string text) => new(text + "\n", false, Changed: true);
    static Result Unchanged(string text) => new(text + "\n", false);

    // MARK: update_meeting_notes

    public static readonly string[] NotesSections = ["title", "summary", "decisions", "actionItems", "openQuestions", "topics", "custom", "reviewItems", "people"];

    const string ItemShape = """an object like {"text": "…", "time": "05:20"}""";
    static readonly Dictionary<string, string> Shapes = new()
    {
        ["actionItems"] = """an object like {"owner": "…", "task": "…", "due": "…", "time": "05:20"}""",
        ["topics"] = """an object like {"title": "…", "start": "05:20", "points": [{"text": "…", "time": "05:20"}]}""",
        ["custom"] = """an object like {"title": "…", "items": [{"text": "…", "time": "05:20"}]}""",
        ["reviewItems"] = """an object like {"question": "…", "time": "05:20", "yesNo": false}""",
        ["people"] = """an object like {"name": "…", "points": [{"text": "…", "time": "05:20"}]}""",
    };

    static Result UpdateMeetingNotes(JsonObject args, AppDatabase db)
    {
        var m = Editable(args, db);
        var id = m.Id ?? 0;
        if (args["notes"] is not JsonObject given)
            throw new ArgumentError($$"""notes is required: an object with only the sections to change, like {"actionItems": [...]}. Read the current notes with get_meeting_notes(meeting_id: {{id}}, format: "json").""");
        // 不認得的鍵：照鍵排序的第一個（同 Mac 的 keys.sorted()）
        foreach (var key in given.Select(p => p.Key).Order(StringComparer.Ordinal))
            if (!NotesSections.Contains(key)) throw new ArgumentError($"Unknown notes section \"{key}\". Sections: {string.Join(", ", NotesSections)}.");
        foreach (var section in NotesSections)
            if (given.TryGetPropertyValue(section, out var value)) CheckSection(section, value);
        var current = m.DecodedNotes ?? new MeetingNotes();
        // 目前的紀錄換掉給的段落，再照讀紀錄的規則解回來（同 Mac：jsonString → 換鍵 → JSONDecoder）
        var merged = JsonNode.Parse(current.JsonString())!.AsObject();
        foreach (var (key, value) in given) merged[key] = value?.DeepClone();
        var updated = Model.MeetingNotes.Decode(merged.ToJsonString()) ?? new MeetingNotes();
        var before = JsonNode.Parse(current.JsonString())!.AsObject();
        var after = JsonNode.Parse(updated.JsonString())!.AsObject();
        var sections = NotesSections.Where(s => before[s]?.ToJsonString() != after[s]?.ToJsonString()).ToList();
        if (sections.Count == 0) return Unchanged($"No changes: the notes of meeting {id} already look like that.");
        db.SaveNotes(id, updated, null, L.T("AI 工具修改"));
        return ChangedResult($"Saved the notes of meeting {id}: {string.Join(", ", sections)}. The previous version is kept in Shiyin's version history.");
    }

    /// <summary>一個段落的格式：型別不對、少了必填的欄位就丟出「路徑 must be 樣子」（第一個錯就停）</summary>
    static void CheckSection(string section, JsonNode? value)
    {
        if (section == "title")
        {
            if (!IsString(value)) throw new ArgumentError("title must be a string.");
            return;
        }
        if (value is not JsonArray list) throw new ArgumentError($"{section} must be a list.");
        var shape = Shapes.GetValueOrDefault(section, ItemShape);
        for (var i = 0; i < list.Count; i++)
        {
            var path = $"{section}[{i}]";
            var o = list[i] as JsonObject;
            switch (section)
            {
                case "actionItems":
                    if (o is null || !Filled(o["task"]) || !Optional(o, "owner") || !Optional(o, "due") || !Optional(o, "time")) throw ShapeError(path, shape);
                    break;
                case "reviewItems":
                    if (o is null || !Filled(o["question"]) || !Optional(o, "time") || (o.TryGetPropertyValue("yesNo", out var yesNo) && !IsBool(yesNo)))
                        throw ShapeError(path, shape);
                    break;
                case "topics" or "custom" or "people":
                    var (titleKey, listKey) = section == "topics" ? ("title", "points") : section == "custom" ? ("title", "items") : ("name", "points");
                    if (o is null || !Filled(o[titleKey]) || (section == "topics" && !Optional(o, "start")) || o[listKey] is not JsonArray points)
                        throw ShapeError(path, shape);
                    for (var j = 0; j < points.Count; j++) CheckItem(points[j], $"{path}.{listKey}[{j}]");
                    break;
                default:
                    CheckItem(list[i], path);
                    break;
            }
        }
    }

    static void CheckItem(JsonNode? value, string path)
    {
        if (value is not JsonObject o || !Filled(o["text"]) || !Optional(o, "time")) throw ShapeError(path, ItemShape);
    }

    static ArgumentError ShapeError(string path, string shape) => new($"{path} must be {shape}.");

    static bool IsString(JsonNode? value) => value is JsonValue v && v.GetValueKind() == JsonValueKind.String;

    /// <summary>必填的字串：有值、不是空白</summary>
    static bool Filled(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0;

    /// <summary>選填的字串：沒給，或是字串（null 也不行，同 Mac 的 NSNull）</summary>
    static bool Optional(JsonObject o, string key) => !o.TryGetPropertyValue(key, out var value) || IsString(value);

    /// <summary>JSON 的 true、false（不是數字）</summary>
    static bool IsBool(JsonNode? value) => value is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False;

    // MARK: update_meeting_info

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex WholeDate();

    static Result UpdateMeetingInfo(JsonObject args, AppDatabase db)
    {
        var m = Editable(args, db);
        var id = m.Id ?? 0;
        // 有給：有這個鍵而且不是 null；folder 的 null 也算有給（移出資料夾）
        bool Given(string key) => args.TryGetPropertyValue(key, out var value) && value is not null;
        if (!Given("title") && !Given("date") && !Given("participants") && !args.ContainsKey("folder"))
            throw new ArgumentError("Give at least one of title, date, participants or folder.");
        // 標題：沒給或跟顯示的一樣就留原本的值（不鎖標題，同會議資訊的表單）
        var title = m.Title;
        if (Given("title"))
        {
            if (Text(args["title"]) is not { } t) throw new ArgumentError("title can't be empty.");
            if (t != m.DisplayTitle) title = t;
        }
        var date = m.MeetingDate;
        if (Given("date"))
        {
            // 真的日期：解析再轉回來要一樣（同 Mac：DateFormatter 會把 2026-02-30 寬鬆地當成 3 月 2 日）
            if (Text(args["date"]) is not { } d || !WholeDate().IsMatch(d) || DateText.Date(d) is not { } parsed || DateText.String(parsed) != d)
                throw new ArgumentError("date must be a date like 2026-11-05.");
            date = d;
        }
        var participants = m.Participants;
        if (Given("participants"))
        {
            List<string> names;
            switch (args["participants"])
            {
                case JsonArray list:
                    if (!list.All(IsString)) throw new ArgumentError("participants must be a list of names.");
                    names = list.Select(n => n!.GetValue<string>().Trim()).Where(n => n.Length > 0).ToList();
                    break;
                case JsonValue v when v.TryGetValue<string>(out var single):
                    var parsed = m.Clone();
                    parsed.Participants = single;
                    names = parsed.ParticipantList;
                    break;
                default:
                    throw new ArgumentError("participants must be a list of names.");
            }
            if (!names.SequenceEqual(m.ParticipantList)) participants = string.Join("、", names);  // l10n-skip
        }
        var folderId = m.FolderId;
        if (args.ContainsKey("folder"))
        {
            var tree = db.LoadFolderTree();
            folderId = FolderArgument(Text(args["folder"]), tree);
            if (folderId != m.FolderId && new[] { m.FolderId, folderId }.Any(f => (tree.Get(f)?.Shared ?? 0) != 0))
                throw new ArgumentError("Moving meetings into or out of a shared folder shares or unshares them with other people, so the user needs to do it in Shiyin.");
        }
        var fields = new List<string>();
        if (title != m.Title) fields.Add("title");
        if (date != m.MeetingDate) fields.Add("date");
        if (participants != m.Participants) fields.Add("participants");
        if (folderId != m.FolderId) fields.Add("folder");
        if (fields.Count == 0) return Unchanged($"No changes: meeting {id} already has these details.");
        // 沒改的不寫：拾音同時在整理時，剛取好的標題不會被這裡讀到的舊的蓋掉
        if (title != m.Title || date != m.MeetingDate || participants != m.Participants)
            db.UpdateInfo(id, title == m.Title ? null : title, date == m.MeetingDate ? null : date, participants == m.Participants ? null : participants);
        if (folderId != m.FolderId) db.SetFolder([id], folderId);
        return ChangedResult($"Updated meeting {id}: {string.Join(", ", fields)}.");
    }

    /// <summary>資料夾參數：null（null、空的）是不放資料夾；完整路徑相同的優先，再找名稱相同的（只能一個）</summary>
    static long? FolderArgument(string? text, FolderTree tree)
    {
        if (text is null) return null;
        var all = tree.All.Select(f => f.Id).OrderBy(f => f, tree.PathComparer).ToList();
        var path = text.Split('/').Select(SwiftText.TrimSpaces).ToList();
        foreach (var f in all)
            if (tree.Path(f).SequenceEqual(path)) return f;
        var named = all.Where(f => tree.Get(f)?.Name == text).ToList();
        if (named.Count == 1) return named[0];
        if (named.Count == 0)
            throw new ArgumentError($"Folder \"{text}\" not found. Folders: {(all.Count == 0 ? "(none)" : FolderList(all, tree))}.");
        throw new ArgumentError($"There are {named.Count} folders named \"{text}\". Use the full path: {FolderList(named, tree)}.");
    }

    /// <summary>
    /// 訊息裡列資料夾的順序：照 Unicode 碼位（同 Mac 比 unicodeScalars），不跟系統語言（PathComparer 照語言排，
    /// CI 的英文環境韓文會排在漢字前面），Mac、Windows 才一樣
    /// </summary>
    static string FolderList(IEnumerable<long> ids, FolderTree tree) =>
        string.Join(", ", ids.Select(f => tree.PathText(f)).Order(Comparer<string>.Create((a, b) =>
            a.EnumerateRunes().Select(r => r.Value).ToArray().AsSpan().SequenceCompareTo(b.EnumerateRunes().Select(r => r.Value).ToArray()))));

    // MARK: rename_speaker

    static Result RenameSpeaker(JsonObject args, AppDatabase db, bool voiceprints)
    {
        var m = Editable(args, db);
        var id = m.Id ?? 0;
        var stored = SpeakerTable(db, id);
        var numbers = stored.Keys.Union(db.Segments(id).Where(s => s.Speaker is not null).Select(s => s.Speaker!.Value)).Order().ToList();
        var shown = numbers.Select(idx => (Idx: idx, Name: SpeakerName(stored.GetValueOrDefault(idx, ""), idx, m))).ToList();
        var wanted = SpeakerArgument(args["speaker"]);
        var found = shown.FindIndex(s => s.Idx.ToString(System.Globalization.CultureInfo.InvariantCulture) == wanted);
        if (found < 0) found = shown.FindIndex(s => s.Name == wanted);
        if (found < 0)
        {
            if (shown.Count == 0) throw new ArgumentError($"Meeting {id} has no speakers yet.");
            throw new ArgumentError($"Meeting {id} has no speaker \"{wanted}\". Speakers: {string.Join(", ", shown.Select(s => $"{s.Name} ({s.Idx})"))}.");
        }
        var target = shown[found];
        if (Text(args["name"]) is not { } name) throw new ArgumentError("name is required: the speaker's new name.");
        if (name == target.Name) return Unchanged($"No changes: speaker {target.Idx} is already {name}.");
        db.RenameSpeakerEverywhere(id, target.Idx, name, target.Name, voiceprints);
        return ChangedResult($"Renamed {target.Name} to {name} in meeting {id}, in the transcript and the notes.");
    }

    /// <summary>說話者參數：數字是編號（同 Mac 的 NSNumber.intValue：小數去掉、true 是 1），字串去掉前後空白；其他的是空字串</summary>
    static string SpeakerArgument(JsonNode? raw)
    {
        if (raw is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return v.GetValueKind() == JsonValueKind.True ? "1" : "0";
        if (Num(raw) is double number) return ((long)number).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Text(raw) ?? "";
    }

    // MARK: replace_text

    static Result ReplaceText(JsonObject args, AppDatabase db)
    {
        var m = Editable(args, db);
        var id = m.Id ?? 0;
        // 不去掉空白（同 Mac：要找的就是給的字）
        if (args["find"] is not JsonValue f || !f.TryGetValue<string>(out var find) || find.Length == 0)
            throw new ArgumentError("find is required: the exact text to replace (case-sensitive).");
        if (args["replace"] is not JsonValue r || !r.TryGetValue<string>(out var replacement))
            throw new ArgumentError("replace is required: the new text (can be empty).");
        var result = db.Replace(id, find, replacement);
        var parts = new List<string>();
        if (result.SegmentsChanged > 0) parts.Add(Count(result.SegmentsChanged, "transcript line", "transcript lines"));
        if (result.NotesChanged) parts.Add("the notes");
        if (parts.Count == 0) return Unchanged($"\"{find}\" isn't in meeting {id}'s transcript or notes (matching is case-sensitive).");
        return ChangedResult($"Replaced \"{find}\" with \"{replacement}\" in meeting {id}: {string.Join(" and ", parts)}.");
    }

    // MARK: delete_meeting

    static Result DeleteMeeting(JsonObject args, AppDatabase db)
    {
        var m = Editable(args, db);
        var id = m.Id ?? 0;
        db.SetTrashed(id, true);
        return ChangedResult($"Moved meeting {id} ({m.DisplayTitle}) to Shiyin's trash. The user can restore it there within 30 days.");
    }
}
