using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>資料多了之後的效能（M§118，同 Mac 的 PerformanceTests）：留著的題數跟著紀錄變、升級前的備份只留三份、領工作</summary>
public sealed class PerformanceTests : IDisposable
{
    readonly TempHome home = new();
    readonly AppDatabase db;

    public PerformanceTests()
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

    [Fact]
    public void ReviewCountsFollowTheNotes()
    {
        var id = db.InsertMeeting(new Meeting { Title = "週會", MeetingDate = "2026-12-01" }, null).Id!.Value;
        int Count() => db.MeetingRows().Single(r => r.Id == id).ReviewCount;
        Assert.Equal(0, Count());
        db.SaveNotes(id, new MeetingNotes { Title = "週會", ReviewItems = [new("00:01", "省多少？"), new("00:02", "誰負責？")] }, "claude", "整理", NotesSource.Generated);
        Assert.Equal(2, Count());
        Assert.Equal(2, Count());
        db.SaveNotes(id, new MeetingNotes { Title = "週會", ReviewItems = [new("00:02", "誰負責？")] }, null, "校稿", NotesSource.Edit);
        Assert.Equal(1, Count());
        // 紀錄的 JSON 壞掉：當作沒有
        db.Write(d => d.Execute("UPDATE meetings SET notes = '{' WHERE id = ?", id));
        Assert.Equal(0, Count());
        db.Write(d => d.Execute("UPDATE meetings SET notes = NULL WHERE id = ?", id));
        Assert.Equal(0, Count());
    }

    [Fact]
    public void GlossarySuggestionsReadParticipantsTitlesAndLanguage()
    {
        db.InsertMeeting(new Meeting { Title = "Kubernetes 遷移", Participants = "王小明、Amy", MeetingDate = "2026-12-01" }, null);
        db.InsertMeeting(new Meeting { Title = "Roadmap review", Language = "en", MeetingDate = "2026-12-02" }, null);
        // 英文標題不拆字
        Assert.Equal(["Amy", "Kubernetes", "王小明"], db.GlossarySuggestions().Select(s => s.Term).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void OnlyTheLastThreeBackupsAreKept()
    {
        var folder = Path.Combine(home.Path, "old-backups");
        Directory.CreateDirectory(folder);
        var backups = Enumerable.Range(1, 5).Select(i => $"shiyin-2026-0{i}-01T000000Z-before-v{i}.sqlite").ToList();
        foreach (var name in backups.Concat(["notes.txt", "shiyin-manual-copy.sqlite"])) File.WriteAllText(Path.Combine(folder, name), "");
        AppDatabase.PruneBackups(folder);
        // 再跑一次不會多刪
        AppDatabase.PruneBackups(folder);
        Assert.Equal(backups.TakeLast(3).Concat(["notes.txt", "shiyin-manual-copy.sqlite"]).Order(StringComparer.Ordinal),
            Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        AppDatabase.PruneBackups(Path.Combine(home.Path, "沒有這個資料夾"));
    }

    [Fact]
    public void ClaimingTakesEachJobOnce()
    {
        var id = db.InsertMeeting(new Meeting { Title = "週會", MeetingDate = "2026-12-01" }, null).Id!.Value;
        Assert.Null(db.ClaimNext(JobLane.Transcribe));
        db.Enqueue(id, JobKind.Transcribe);
        var claimed = new System.Collections.Concurrent.ConcurrentBag<Job>();
        Parallel.For(0, 8, _ => { if (db.ClaimNext(JobLane.Transcribe) is { } job) claimed.Add(job); });
        Assert.Single(claimed);
        Assert.Equal(JobStatus.Running, db.JobStatusOf(claimed.Single().Id!.Value));
    }
}
