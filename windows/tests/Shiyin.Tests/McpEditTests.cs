using System.Globalization;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Services.Mcp;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// AI 工具的修改、刪除（R158、M§133、design-windows §11.80）：權限、共用資料夾、有工作時不能改、通知的代號、寫入後資料庫的樣子。
/// 輸出的文字由標準答案（mcp/calls.json，McpTests.ToolsMatchMac）比對；這裡測標準答案沒涵蓋的情況（同 Mac 的 MCPEditTests）
/// </summary>
public sealed class McpEditTests : IDisposable
{
    readonly TempHome home = new();
    readonly ShiyinPaths paths;
    readonly AppDatabase db;

    public McpEditTests()
    {
        paths = new ShiyinPaths(home.Path);
        db = new AppDatabase(paths.Database);
    }

    public void Dispose()
    {
        db.Dispose();
        home.Dispose();
    }

    static readonly string[] ReadTools = ["list_meetings", "search_meetings", "get_meeting_notes", "get_transcript", "list_action_items"];

    [Fact]
    public void AccessLevels()
    {
        Assert.Equal(McpAccess.Read, McpPermissions.Parse(null));
        Assert.Equal(McpAccess.Read, McpPermissions.Parse("xyz"));
        Assert.Equal(McpAccess.Read, McpPermissions.Parse("Edit"));
        Assert.Equal(McpAccess.Edit, McpPermissions.Parse("edit"));
        Assert.Equal(McpAccess.Delete, McpPermissions.Parse("delete"));
        foreach (var tool in ReadTools) Assert.True(McpAccess.Read.Allows(tool), tool);
        foreach (var tool in McpPermissions.EditTools)
        {
            Assert.False(McpAccess.Read.Allows(tool), tool);
            Assert.True(McpAccess.Edit.Allows(tool), tool);
            Assert.True(McpAccess.Delete.Allows(tool), tool);
        }
        Assert.False(McpAccess.Edit.Allows("delete_meeting"));
        Assert.True(McpAccess.Delete.Allows("delete_meeting"));
        Assert.Contains("可以修改 / Can edit", McpPermissions.Denied("replace_text"));
        Assert.Contains("可以修改和刪除 / Can edit and delete", McpPermissions.Denied("delete_meeting"));
        // 工具清單：讀的工具唯讀，修改、刪除的不是
        var definitions = McpTools.Definitions();
        foreach (var definition in definitions)
        {
            var name = definition!["name"]!.GetValue<string>();
            Assert.Equal(McpPermissions.Required(name) == McpAccess.Read, definition["annotations"]!["readOnlyHint"]!.GetValue<bool>());
            Assert.Equal(McpPermissions.Required(name) != McpAccess.Read, definition["annotations"]!["destructiveHint"]?.GetValue<bool>() ?? false);
        }
        Assert.Equal(McpTools.Names.Length, definitions.Count);
        Assert.Equal(McpTools.Names, definitions.Select(d => d!["name"]!.GetValue<string>()));
    }

    [Fact]
    public void ChangeNoticeCode()
    {
        // 同 Mac 的 MCPEditTests.testChangeNoticeCode
        Assert.Equal("0a85c4d606cf", McpChangeNotice.Code("/Users/test/Library/Application Support/Shiyin"));
        Assert.StartsWith(@"Local\Shiyin.Changed.", McpChangeNotice.Name(home.Path));
        Assert.Equal(@"Local\Shiyin.Changed.".Length + 12, McpChangeNotice.Name(home.Path).Length);
        // SHIYIN_HOME 寫法差一個結尾的斜線還是同一個；不同的資料夾不同
        Assert.Equal(McpChangeNotice.Name(home.Path), McpChangeNotice.Name(home.Path + Path.DirectorySeparatorChar));
        Assert.NotEqual(McpChangeNotice.Name(home.Path), McpChangeNotice.Name(Path.Combine(home.Path, "other")));
    }

    [Fact]
    public void ChangeNoticeWakesTheApp()
    {
        // 沒有拾音在等（事件不存在）：不送、不出錯
        McpChangeNotice.Post(home.Path);
        using var woke = new SemaphoreSlim(0);
        using var handle = McpChangeNotice.Observe(home.Path, () => woke.Release());
        if (!OperatingSystem.IsWindows())
        {
            // 具名事件只有 Windows：其他系統不建、不送
            Assert.Null(handle);
            return;
        }
        Assert.NotNull(handle);
        McpChangeNotice.Post(home.Path);
        Assert.True(woke.Wait(TimeSpan.FromSeconds(5)));
        // 別的資料夾的通知收不到
        McpChangeNotice.Post(Path.Combine(home.Path, "other"));
        Assert.False(woke.Wait(TimeSpan.FromMilliseconds(300)));
        McpChangeNotice.Post(home.Path);
        Assert.True(woke.Wait(TimeSpan.FromSeconds(5)));
    }

    long MeetingWithNotes()
    {
        var id = db.InsertMeeting(new Meeting { Title = "週會", MeetingDate = "2026-11-05" }, "m4a").Id!.Value;
        db.SaveTranscript(id,
        [
            new Segment { MeetingId = id, Seq = 0, Start = 0, End = 2, Text = "預算先抓五萬", Speaker = 1 },
            new Segment { MeetingId = id, Seq = 1, Start = 2, End = 4, Text = "好，五萬可以", Speaker = 2 },
        ], 4, 2);
        db.SaveNotes(id, new MeetingNotes { Summary = [new("預算五萬", "00:00")] }, null, "整理");  // l10n-skip
        return id;
    }

    static JsonObject Args(long id, JsonObject? more = null)
    {
        var args = more ?? [];
        args["meeting_id"] = id;
        return args;
    }

    McpTools.Result Call(string tool, JsonObject args, bool voiceprints = true) => McpTools.Call(tool, args, db, voiceprints: voiceprints)!;

    // MARK: 權限（M§133.1）：Run 的檢查順序同 Mac：公司 → 開關 → 權限 → 打開資料庫

    McpTools.Result Run(string tool, JsonObject args, string? access, Dictionary<string, string>? more = null)
    {
        var overrides = new Dictionary<string, string> { [AppSettings.McpEnabledKey] = "YES" };
        if (access is not null) overrides[AppSettings.McpAccessKey] = access;
        foreach (var (k, v) in more ?? []) overrides[k] = v;
        var result = McpTools.Run(tool, args, paths, overrides);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        return result;
    }

    [Fact]
    public void RunChecksAccessBeforeOpeningTheDatabase()
    {
        var id = MeetingWithNotes();
        var replace = new JsonObject { ["find"] = "五萬", ["replace"] = "六萬" };
        // 只能讀取（沒有值、不認得的值）：修改、刪除都擋，讀的照舊
        foreach (var access in new string?[] { null, "read", "xyz" })
        {
            var denied = Run("replace_text", Args(id, replace.DeepClone().AsObject()), access);
            Assert.True(denied.IsError);
            Assert.Equal(McpPermissions.Denied("replace_text"), denied.Text);
            Assert.Equal(McpPermissions.Denied("delete_meeting"), Run("delete_meeting", Args(id), access).Text);
            Assert.False(Run("get_transcript", Args(id), access).IsError);
        }
        Assert.Equal("預算先抓五萬", db.Segments(id)[0].Text);
        // 可以修改：刪除還是擋
        var edit = Run("replace_text", Args(id, replace.DeepClone().AsObject()), "edit");
        Assert.False(edit.IsError, edit.Text);
        Assert.True(edit.Changed);
        Assert.Equal("預算先抓六萬", db.Segments(id)[0].Text);
        Assert.Equal(McpPermissions.Denied("delete_meeting"), Run("delete_meeting", Args(id), "edit").Text);
        Assert.Null(db.Meeting(id)!.DeletedAt);
        // 可以修改和刪除：拾音開著（這個測試的 db 一直開著）也寫得進去
        var delete = Run("delete_meeting", Args(id), "delete");
        Assert.False(delete.IsError, delete.Text);
        Assert.True(delete.Changed);
        Assert.NotNull(db.Meeting(id)!.DeletedAt);
        // 公司關掉、開關關掉時先回那兩個（不看權限）
        var company = new Dictionary<string, string>
        {
            [EnterpriseServer.AccountKey] = "{\"email\":\"t@example.com\",\"name\":\"T\",\"serverName\":\"Test\",\"engine\":\"breeze\",\"llm\":false,\"mcp\":false}",
        };
        Assert.StartsWith("Your company's Shiyin server has turned off", Run("replace_text", Args(id, replace.DeepClone().AsObject()), null, company).Text);
        Assert.StartsWith("Reading meetings is turned off in Shiyin.",
            Run("replace_text", Args(id, replace.DeepClone().AsObject()), "delete", new() { [AppSettings.McpEnabledKey] = "NO" }).Text);
    }

    [Fact]
    public void RunWithoutDatabaseOrOnOldDatabase()
    {
        using var other = new TempHome();
        var otherPaths = new ShiyinPaths(other.Path);
        var overrides = new Dictionary<string, string> { [AppSettings.McpEnabledKey] = "YES", [AppSettings.McpAccessKey] = "delete" };
        // 沒有資料庫：權限夠時同讀的工具
        Assert.Equal(new McpTools.Result("Shiyin has no meetings yet.", false), McpTools.Run("delete_meeting", Args(1), otherPaths, overrides));
        // 權限不夠時先回權限（不打開資料庫）
        Assert.Equal(McpPermissions.Denied("delete_meeting"),
            McpTools.Run("delete_meeting", Args(1), otherPaths, new Dictionary<string, string> { [AppSettings.McpEnabledKey] = "YES" }).Text);
        // 少一個 migration（更新後還沒開過拾音）：可以寫的連線也不寫
        var id = MeetingWithNotes();
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={paths.Database}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM grdb_migrations WHERE identifier = 'v10'";
            cmd.ExecuteNonQuery();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Assert.StartsWith("Shiyin was updated and its meeting database needs a one-time upgrade.", Run("delete_meeting", Args(id), "delete").Text);
        Assert.Null(db.Meeting(id)!.DeletedAt);
    }

    // MARK: 套件身分（design-windows §11.80）：MSIX 的 AI 工具叫起來的不寫

    [Fact]
    public void PackagedAppCantWrite()
    {
        var id = MeetingWithNotes();
        var overrides = new Dictionary<string, string> { [AppSettings.McpEnabledKey] = "YES", [AppSettings.McpAccessKey] = "delete" };
        McpTools.Result RunAs(bool packaged, string tool, JsonObject args)
        {
            var result = McpTools.Run(tool, args, paths, overrides, packaged: () => packaged);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            return result;
        }
        var writes = new (string Tool, JsonObject Args)[]
        {
            ("update_meeting_notes", new() { ["notes"] = new JsonObject { ["summary"] = new JsonArray() } }),
            ("update_meeting_info", new() { ["title"] = "新的週會" }),
            ("rename_speaker", new() { ["speaker"] = 1, ["name"] = "阿傑" }),
            ("replace_text", new() { ["find"] = "五萬", ["replace"] = "六萬" }),
            ("delete_meeting", []),
        };
        string[] writeTools = [.. McpPermissions.EditTools, .. McpPermissions.DeleteTools];
        Assert.Equal(writeTools, writes.Select(w => w.Tool));
        // 有套件身分：五個寫入的工具都回同一句、不寫
        foreach (var (tool, args) in writes)
        {
            var result = RunAs(true, tool, Args(id, args.DeepClone().AsObject()));
            Assert.True(result.IsError, tool);
            Assert.False(result.Changed, tool);
            Assert.Equal(McpTools.PackagedAppMessage, result.Text);
        }
        var meeting = db.Meeting(id)!;
        Assert.Null(meeting.DeletedAt);
        Assert.Equal("週會", meeting.Title);
        Assert.Equal("預算五萬", meeting.DecodedNotes!.Summary[0].Text);
        Assert.Equal("預算先抓五萬", db.Segments(id)[0].Text);
        Assert.DoesNotContain(db.Speakers(id), s => s.Name == "阿傑");
        // 讀的工具不受影響
        Assert.StartsWith("1 meeting (newest first).", RunAs(true, "list_meetings", []).Text);
        Assert.Contains("預算五萬", RunAs(true, "get_meeting_notes", Args(id)).Text);
        Assert.Contains("預算先抓五萬", RunAs(true, "get_transcript", Args(id)).Text);
        // 權限不夠時先回權限
        Assert.Equal(McpPermissions.Denied("delete_meeting"),
            McpTools.Run("delete_meeting", Args(id), paths, new Dictionary<string, string> { [AppSettings.McpEnabledKey] = "YES" }, packaged: () => true).Text);
        // 沒有套件身分：照舊寫
        foreach (var (tool, args) in writes)
        {
            var result = RunAs(false, tool, Args(id, args.DeepClone().AsObject()));
            Assert.False(result.IsError, $"{tool}: {result.Text}");
            Assert.True(result.Changed, tool);
        }
        Assert.NotNull(db.Meeting(id)!.DeletedAt);
        // 測試的程序沒有套件身分（Mac 上一律沒有）
        Assert.False(PackageIdentity.Current());
    }

    // MARK: 版本紀錄的原因照介面語言（design-windows §11.80）

    [Fact]
    public void VersionReasonFollowsInterfaceLanguage()
    {
        var id = MeetingWithNotes();
        var resources = McpStrings.Assembly.GetManifestResourceNames();
        Assert.Contains("Localizable.xcstrings", resources);
        Assert.Contains("Windows.xcstrings", resources);
        var round = 0;
        string Edit()
        {
            round++;
            var result = Call("update_meeting_notes", Args(id, new() { ["notes"] = new JsonObject { ["decisions"] = new JsonArray(new JsonObject { ["text"] = $"第 {round} 次" }) } }));
            Assert.True(result.Changed, result.Text);
            return db.NotesHistory(id)[0].Origin!;
        }
        try
        {
            // 英文介面：英文（同 Mac 的 String(localized:)）；取代、說話者改名也是
            InterfaceLanguages.Use("en", McpStrings.Assembly, simplifiedTable: false);
            Assert.Equal("Edited by an AI tool", Edit());
            Assert.True(Call("replace_text", Args(id, new() { ["find"] = "預算", ["replace"] = "經費" })).Changed);
            Assert.Equal("Replace “預算” → “經費”", db.NotesHistory(id)[0].Origin);
            db.SaveNotes(id, new MeetingNotes { Summary = [new("說話者 1 說經費五萬", "00:00")] }, null, "整理");  // l10n-skip
            Assert.True(Call("rename_speaker", Args(id, new() { ["speaker"] = 1, ["name"] = "阿傑" })).Changed);
            Assert.Equal("Speaker renamed", db.NotesHistory(id)[0].Origin);
            // 簡體介面：存繁體，顯示時才轉
            InterfaceLanguages.Use("zh-Hans", McpStrings.Assembly, simplifiedTable: false);
            Assert.False(L.Simplified);
            Assert.Equal("AI 工具修改", Edit());  // l10n-skip
            // 繁體介面
            InterfaceLanguages.Use("zh", McpStrings.Assembly, simplifiedTable: false);
            Assert.Equal("AI 工具修改", Edit());  // l10n-skip
            // app 的簡體介面照舊載入簡體的表
            InterfaceLanguages.Use("zh-Hans", McpStrings.Assembly);
            Assert.True(L.Simplified);
            Assert.Equal("说话人改名", L.T("說話者改名"));
        }
        finally { L.Use(null); }
    }

    [Fact]
    public void InterfaceLanguageFollowsSettingThenWindows()
    {
        Assert.Equal("en", InterfaceLanguages.Resolve("en"));
        Assert.Equal("zh-Hans", InterfaceLanguages.Resolve("zh-Hans"));
        Assert.Equal("zh", InterfaceLanguages.Resolve("zh"));
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var (culture, expected) in new[] { ("zh-TW", "zh"), ("zh-HK", "zh"), ("zh-CN", "zh-Hans"), ("zh-SG", "zh-Hans"), ("ja-JP", "en"), ("en-US", "en") })
            {
                CultureInfo.CurrentUICulture = new CultureInfo(culture);
                Assert.Equal(expected, InterfaceLanguages.Resolve(null));
                Assert.Equal(expected, InterfaceLanguages.Resolve("xyz"));
            }
        }
        finally { CultureInfo.CurrentUICulture = saved; }
    }

    // MARK: 共用資料夾、有工作時（M§133.2）

    [Fact]
    public void SharedFolderCantBeEnteredOrLeft()
    {
        var id = MeetingWithNotes();
        var shared = db.CreateFolder("團隊");
        var plain = db.CreateFolder("自己");
        db.MarkFolderShared(shared, null);

        var into = Call("update_meeting_info", Args(id, new() { ["folder"] = "團隊" }));
        Assert.True(into.IsError);
        Assert.Contains("shared folder", into.Text);
        Assert.Null(db.Meeting(id)!.FolderId);

        var ok = Call("update_meeting_info", Args(id, new() { ["folder"] = "自己" }));
        Assert.False(ok.IsError, ok.Text);
        Assert.True(ok.Changed);
        Assert.Equal(plain, db.Meeting(id)!.FolderId);

        db.SetFolder([id], shared);
        var outOf = Call("update_meeting_info", Args(id, new() { ["folder"] = null }));
        Assert.True(outOf.IsError);
        Assert.Equal(shared, db.Meeting(id)!.FolderId);
        // 同一個資料夾（沒有移動）不算
        var same = Call("update_meeting_info", Args(id, new() { ["folder"] = "團隊", ["title"] = "新的週會" }));
        Assert.False(same.IsError, same.Text);
        Assert.Equal("Updated meeting " + id + ": title.\n", same.Text);
        Assert.Equal("新的週會", db.Meeting(id)!.Title);
    }

    [Fact]
    public void MeetingWithActiveJobsCantBeChanged()
    {
        var id = MeetingWithNotes();
        db.Enqueue(id, JobKind.Summarize);
        foreach (var (tool, args) in new (string, JsonObject)[]
                 {
                     ("delete_meeting", []), ("replace_text", new() { ["find"] = "五萬", ["replace"] = "六萬" }),
                     ("update_meeting_notes", new() { ["notes"] = new JsonObject { ["summary"] = new JsonArray() } }),
                     ("update_meeting_info", new() { ["title"] = "x" }), ("rename_speaker", new() { ["speaker"] = 1, ["name"] = "阿傑" }),
                 })
        {
            var result = Call(tool, Args(id, args));
            Assert.True(result.IsError, tool);
            Assert.Contains("still being transcribed or summarized", result.Text);
            Assert.False(result.Changed);
        }
        Assert.Null(db.Meeting(id)!.DeletedAt);
        Assert.Equal("預算先抓五萬", db.Segments(id)[0].Text);
    }

    // MARK: 寫入經過 AppDatabase（版本、搜尋索引、說話者改名的整套）

    [Fact]
    public void WritesGoThroughTheAppDatabase()
    {
        var id = MeetingWithNotes();
        JsonObject Task() => new() { ["notes"] = new JsonObject { ["actionItems"] = new JsonArray(new JsonObject { ["owner"] = "阿傑", ["task"] = "寄報價單" }) } };
        // 改紀錄：留一個版本（AI 工具修改）、搜尋得到、其他段落不動
        var notes = Call("update_meeting_notes", Args(id, Task()));
        Assert.True(notes.Changed, notes.Text);
        Assert.Equal("寄報價單", db.Meeting(id)!.DecodedNotes!.ActionItems[0].Task);
        Assert.Equal("預算五萬", db.Meeting(id)!.DecodedNotes!.Summary[0].Text);
        Assert.Equal("AI 工具修改", db.NotesHistory(id)[0].Origin);  // l10n-skip
        Assert.Equal(2, db.NotesHistory(id).Count);
        Assert.Contains(db.Search("報價單", 10), h => h.MeetingId == id);
        // 一樣的內容：不寫、不通知
        var again = Call("update_meeting_notes", Args(id, Task()));
        Assert.False(again.Changed);
        Assert.False(again.IsError);
        Assert.Equal(2, db.NotesHistory(id).Count);
        // 說話者改名：名字、紀錄裡的名字跟著換、建了認識的人（開著聲紋）
        db.SaveNotes(id, new MeetingNotes { Summary = [new("說話者 1 說預算五萬", "00:00")] }, null, "整理");  // l10n-skip
        var rename = Call("rename_speaker", Args(id, new() { ["speaker"] = 1, ["name"] = "阿傑" }));
        Assert.True(rename.Changed, rename.Text);
        Assert.Equal("Renamed 說話者 1 to 阿傑 in meeting " + id + ", in the transcript and the notes.\n", rename.Text);  // l10n-skip
        var speaker = db.Speakers(id).First(s => s.Idx == 1);
        Assert.Equal("阿傑", speaker.Name);
        Assert.NotNull(speaker.PersonId);
        Assert.Equal("阿傑 說預算五萬", db.Meeting(id)!.DecodedNotes!.Summary[0].Text);
        // 聲紋關著：改名、紀錄照換，不連到認識的人
        var noVoice = Call("rename_speaker", Args(id, new() { ["speaker"] = "說話者 2", ["name"] = "小美" }), voiceprints: false);  // l10n-skip
        Assert.True(noVoice.Changed, noVoice.Text);
        Assert.Null(db.Speakers(id).First(s => s.Idx == 2).PersonId);
        // 刪除：移到垃圾桶，之後找不到、也不能再改
        var delete = Call("delete_meeting", Args(id));
        Assert.True(delete.Changed);
        Assert.Equal("Moved meeting " + id + " (週會) to Shiyin's trash. The user can restore it there within 30 days.\n", delete.Text);
        Assert.NotNull(db.Meeting(id)!.DeletedAt);
        Assert.True(Call("get_transcript", Args(id)).IsError);
        Assert.True(Call("delete_meeting", Args(id)).IsError);
    }

    /// <summary>shiyin-mcp.exe 的「中文的字」：選過的照選的，沒選過時簡體介面才是（它的簡體介面照繁體載入，不能看 L.Simplified）</summary>
    [Theory]
    [InlineData("simplified", "zh", true)]
    [InlineData("traditional", "zh-Hans", false)]
    [InlineData(null, "zh-Hans", true)]
    [InlineData(null, "zh", false)]
    public void SimplifiedContentFollowsSettings(string? script, string language, bool expected)
    {
        var overrides = new Dictionary<string, string> { [AppSettings.InterfaceLanguageKey] = language };
        if (script is not null) overrides[AppSettings.ChineseScriptKey] = script;
        Assert.Equal(expected, InterfaceLanguages.SimplifiedContent(AppSettings.Load(Path.Combine(home.Path, "沒有這個檔案.json"), overrides)));
    }

    [Fact]
    public void AppRenameUsesTheSameSteps()
    {
        // app 的改名（AppController.RenameSpeaker）和 rename_speaker 共用 RenameSpeakerEverywhere：learn 沒給時照這位說話者上次的選擇
        var id = MeetingWithNotes();
        db.RenameSpeakerEverywhere(id, 1, "阿傑", "說話者 1", voiceprints: true, learn: false);  // l10n-skip
        Assert.False(db.Speakers(id).First(s => s.Idx == 1).LearnVoice);
        db.RenameSpeakerEverywhere(id, 1, "阿傑二", "阿傑", voiceprints: true);
        Assert.False(db.Speakers(id).First(s => s.Idx == 1).LearnVoice);
        Assert.Equal("阿傑二", db.Speakers(id).First(s => s.Idx == 1).Name);
    }

    [Fact]
    public void InvalidDatesAreRejected()
    {
        var id = MeetingWithNotes();
        foreach (var date in new[] { "2026-02-30", "2026-13-01", "26-1-1", "2026/12/01", "2026-1-05", "2026-01-01x" })
        {
            var result = Call("update_meeting_info", Args(id, new() { ["date"] = date }));
            Assert.True(result.IsError, date);
            Assert.Equal("date must be a date like 2026-11-05.", result.Text);
        }
        Assert.Equal("2026-11-05", db.Meeting(id)!.MeetingDate);
        var ok = Call("update_meeting_info", Args(id, new() { ["date"] = "2024-02-29" }));
        Assert.False(ok.IsError, ok.Text);
        Assert.Equal("2024-02-29", db.Meeting(id)!.MeetingDate);
    }

    [Fact]
    public void NotesShapeEdgeCases()
    {
        var id = MeetingWithNotes();
        // null 不是字串（同 Mac 的 NSNull）、yesNo 要是 true／false
        Assert.Equal("actionItems[0] must be an object like {\"owner\": \"…\", \"task\": \"…\", \"due\": \"…\", \"time\": \"05:20\"}.",
            Call("update_meeting_notes", Args(id, new() { ["notes"] = new JsonObject { ["actionItems"] = new JsonArray(new JsonObject { ["task"] = "x", ["owner"] = null }) } })).Text);
        Assert.Equal("title must be a string.", Call("update_meeting_notes", Args(id, new() { ["notes"] = new JsonObject { ["title"] = null } })).Text);
        Assert.Equal("summary must be a list.", Call("update_meeting_notes", Args(id, new() { ["notes"] = new JsonObject { ["summary"] = null } })).Text);
        var yes = Call("update_meeting_notes", Args(id, new() { ["notes"] = new JsonObject { ["reviewItems"] = new JsonArray(new JsonObject { ["question"] = "對嗎？", ["yesNo"] = true }) } }));
        Assert.True(yes.Changed, yes.Text);
        Assert.True(db.Meeting(id)!.DecodedNotes!.ReviewItems[0].YesNo);
        // 空白的必填、不是物件的條目
        Assert.StartsWith("summary[0] must be", Call("update_meeting_notes", Args(id, new() { ["notes"] = new JsonObject { ["summary"] = new JsonArray(new JsonObject { ["text"] = "  " }) } })).Text);
        Assert.StartsWith("people[0] must be", Call("update_meeting_notes", Args(id, new() { ["notes"] = new JsonObject { ["people"] = new JsonArray("x") } })).Text);
        // 改標題：紀錄的標題跟著會議（沒鎖標題，同 saveNotes）
        var title = Call("update_meeting_notes", Args(id, new() { ["notes"] = new JsonObject { ["title"] = "預算會議" } }));
        Assert.Equal("Saved the notes of meeting " + id + ": title. The previous version is kept in Shiyin's version history.\n", title.Text);
        Assert.Equal("預算會議", db.Meeting(id)!.Title);
    }
}
