using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>編輯會議資訊（R160.5、M§135.4）：沒動過的欄位不寫，標題清空之後整理時會取名。跟 Mac 的 MeetingInfoTests 是同樣的情況</summary>
public sealed class MeetingInfoTests : IDisposable
{
    readonly TempHome home = new();
    readonly AppDatabase db;

    public MeetingInfoTests()
    {
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        db = new AppDatabase(paths.Database, paths.Backups);
    }

    public void Dispose()
    {
        db.Dispose();
        home.Dispose();
    }

    long Insert(string title = "") => db.InsertMeeting(new Meeting { SourceFilename = "錄音 2026-12-30 14:00.wav", Title = title, MeetingDate = "2026-12-01" }, null).Id!.Value;
    void Organize(long id, string title = "v3.6 上線會議") => db.SaveNotes(id, new MeetingNotes { Title = title, Summary = [new("上線時程照舊", "00:05")] }, "claude", "整理", NotesSource.Generated);

    /// <summary>開著「編輯會議資訊」只填與會者，整理剛好取好標題：標題照整理取的，也沒有鎖住</summary>
    [Fact]
    public void UntouchedFieldsKeepWhatOrganizingWrote()
    {
        var id = Insert();
        Organize(id);
        db.UpdateInfo(id, participants: "王小明");
        var meeting = db.Meeting(id)!;
        Assert.Equal(("v3.6 上線會議", false, "王小明", "2026-12-01"), (meeting.Title, meeting.TitleLocked, meeting.Participants, meeting.MeetingDate));
    }

    /// <summary>自己取的標題整理時不換；清空就交給整理取</summary>
    [Fact]
    public void ClearedTitleIsNamedAgain()
    {
        var id = Insert();
        db.UpdateInfo(id, "產品週會");
        Organize(id);
        Assert.Equal("產品週會", db.Meeting(id)!.Title);
        db.UpdateInfo(id, "");
        Assert.Equal(("", false), (db.Meeting(id)!.Title, db.Meeting(id)!.TitleLocked));
        Organize(id);
        Assert.Equal("v3.6 上線會議", db.Meeting(id)!.Title);
    }

    /// <summary>6.6.2 以前清空標題也會鎖住：那些會議再整理一次也要有標題</summary>
    [Fact]
    public void MeetingsClearedByOlderVersions()
    {
        var id = Insert();
        db.Write(d => d.Execute("UPDATE meetings SET title = '', title_locked = 1 WHERE id = ?", id));
        Organize(id);
        Assert.Equal(("v3.6 上線會議", false), (db.Meeting(id)!.Title, db.Meeting(id)!.TitleLocked));
        // 這個標題不是使用者取的：再整理一次照樣換
        Organize(id, "v3.6 上線與測試");
        Assert.Equal("v3.6 上線與測試", db.Meeting(id)!.Title);
    }
}
