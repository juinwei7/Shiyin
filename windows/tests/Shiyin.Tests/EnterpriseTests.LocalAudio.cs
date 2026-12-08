using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 本機只留最近的錄音（R152、M§127、design-windows §11.75）接假的伺服器：存上雲端的錄音超過天數就移走（不重傳、不算改過），
/// 改了只傳文字、雲端的錄音照留；「不再同步這場」、重新轉錄、編輯會議、轉錄失敗的重試先下載；下載回來算剛用過；連不上時等著下載的留著、再試一次
/// </summary>
public sealed partial class EnterpriseTests
{
    [Fact]
    public async Task OffloadedRecordingStaysInTheCloudAndComesBack()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        var notices = new List<string>();
        a.Controller.Notice += notices.Add;
        var source = Wav(2).Wav;
        var created = a.Db.InsertMeeting(new Meeting { Title = "週會", TitleLocked = true, MeetingDate = "2026-12-01", Source = "import" }, "wav");
        var path = a.Paths.AudioPath(created);
        File.Copy(source, path);
        var id = created.Id!.Value;
        a.Cloud.Enable(all: true);
        await a.Cloud.Sync();
        await Eventually(() => a.Cloud.Current is CloudRecords.Phase.Idle && !a.Cloud.Running);
        Assert.Equal(1, fake.AudioUploads);
        var account = a.Cloud.Account!;
        AppDatabase.CloudMeeting Link() => a.Db.CloudMeetingOf(id, account)!;
        var later = DateTimeOffset.Now.AddDays(30);

        // 設定關著、還沒超過天數、畫面說正在用（編輯畫面開著、正在播）：都不動
        Assert.Empty(await a.Controller.OffloadLocalAudio(later));
        settings.Set(AppSettings.LocalAudioDaysKey, 7);
        Assert.Empty(await a.Controller.OffloadLocalAudio());
        a.Controller.AudioInUse = _ => true;
        Assert.Empty(await a.Controller.OffloadLocalAudio(later));
        a.Controller.AudioInUse = null;

        // 錄音檔移不開（Windows 是被別的程式開著；其他系統用唯讀的資料夾）：這場不動，資料庫照舊記著這個檔（5.7.0 發布前的 code review）
        var dir = Path.GetDirectoryName(path)!;
        var locked = OperatingSystem.IsWindows() ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try { Assert.Empty(await a.Controller.OffloadLocalAudio(later)); }
        finally
        {
            locked?.Dispose();
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Assert.True(File.Exists(path));
        Assert.NotEqual("", a.Db.Meeting(id)!.AudioFile);
        Assert.False(Link().AudioOffloaded);

        // 上一次移開之後沒改成資料庫（中途結束、資料庫寫不進去）：錄音檔留在 .offloading，下一輪一開始就移回來，
        // 這場現在不符合移走的條件（設定關了）也一樣（code review 2026-12-07、12-08）
        File.Move(path, path + ".offloading");
        Assert.False(a.Paths.HasAudio(a.Db.Meeting(id)!));
        settings.Set(AppSettings.LocalAudioDaysKey, 0);
        Assert.Empty(await a.Controller.OffloadLocalAudio(later));
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".offloading"));
        settings.Set(AppSettings.LocalAudioDaysKey, 7);
        File.Move(path, path + ".offloading");

        // 移走：錄音檔刪了、這台記成只在雲端；不算改過、內容版本不變（不會重傳）
        var version = a.Db.CloudVersion(id);
        Assert.Equal([id], await a.Controller.OffloadLocalAudio(later));
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".offloading"));
        Assert.Equal("", a.Db.Meeting(id)!.AudioFile);
        Assert.True(Link().AudioOffloaded);
        Assert.Equal(0, Link().Dirty);
        Assert.Equal(version, a.Db.CloudVersion(id));
        Assert.Equal([id], a.Cloud.OffloadedIds);
        Assert.True(MeetingDetail.Load(a.Db, id)!.AudioInCloud);
        Assert.Empty(await a.Controller.OffloadLocalAudio(later));   // 移走過的不再算

        // 改了標題：只傳文字（"keep"），雲端的錄音照留，這台還是只在雲端
        a.Controller.UpdateInfo(id, "週會（改）", "2026-12-01", "");
        await a.Cloud.Sync();
        Assert.Equal(1, fake.AudioUploads);
        Assert.NotNull(fake.StoredRecords.Values.Single().AudioSha);
        Assert.True(Link().AudioOffloaded);
        Assert.Equal(0, Link().Dirty);

        async Task Downloaded()
        {
            await Eventually(() => a.Paths.HasAudio(a.Db.Meeting(id)!) && Link().AudioLocal is not (null or AppDatabase.CloudAudioPending or AppDatabase.CloudAudioOffloaded));
            await Eventually(() => !a.Cloud.Running);
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(a.Paths.AudioPath(a.Db.Meeting(id)!)));
            Assert.Equal(0, Link().Dirty);
            Assert.False(a.Db.AudioInCloud(id));
        }

        // 不再同步這場（R152.6）：雲端那份刪了錄音就沒了，改成先下載、不刪雲端
        var deletes = fake.Requests.Count(r => r.StartsWith("DELETE", StringComparison.Ordinal));
        await a.Cloud.Exclude(id);
        Assert.Equal("這場的錄音只在雲端，先下載回來，好了再選「不再同步這場」", notices.Last());
        await Downloaded();
        Assert.Equal(deletes, fake.Requests.Count(r => r.StartsWith("DELETE", StringComparison.Ordinal)));
        Assert.NotNull(a.Db.CloudMeetingOf(id, account));
        Assert.Equal(1, fake.AudioUploads);   // 下載回來的不會再傳
        // 下載回來算剛用過：照天數再算，不會馬上又被移走
        Assert.NotNull(a.Db.AudioUsedAt(id));
        Assert.Empty(await a.Controller.OffloadLocalAudio(DateTimeOffset.Now.AddDays(3)));

        // 重新轉錄、編輯會議：先下載、說明，不排工作、不打開編輯
        Assert.Equal([id], await a.Controller.OffloadLocalAudio(later));
        a.Controller.Retranscribe(id);
        Assert.Equal("錄音在雲端，正在下載，好了再試一次", notices.Last());
        Assert.False(a.Db.HasActiveJobs(id));
        Assert.False(a.Controller.RequestEditMeeting(id));
        await Downloaded();
        Assert.True(a.Controller.RequestEditMeeting(id));

        // 連不上（R152.4）：那一輪沒同步成功、等著下載的留著；連得上了按「再試一次」拉回來
        Assert.Equal([id], await a.Controller.OffloadLocalAudio(later));
        var changes = 0;
        a.Cloud.StateChanged += () => Interlocked.Increment(ref changes);
        fake.Down = true;
        // 轉錄失敗的「重試」「改在這台電腦轉錄」：要用到錄音的工作先下載、不排（連不上，這時下載不回來，不會搶在前面）
        var failed = a.Db.Enqueue(id, JobKind.Transcribe);
        a.Db.Finish(failed.Id!.Value, JobStatus.Failed, "逾時");
        var before = notices.Count;
        a.Controller.Retry(id);
        a.Controller.RetryLocally(id);
        Assert.Equal(["錄音在雲端，正在下載，好了再試一次", "錄音在雲端，正在下載，好了再試一次"], notices.Skip(before));
        Assert.False(a.Db.HasActiveJobs(id));
        await Eventually(() => a.Cloud.Current is CloudRecords.Phase.Failed && !a.Cloud.Running);
        Assert.True(Link().AudioPending);
        a.Controller.DownloadCloudAudio([id]);   // 已經在等著下載：不重複排
        Assert.True(Link().AudioPending);
        Assert.True(changes > 0);   // 畫面收得到「沒有同步成功」
        fake.Down = false;
        a.Cloud.RetrySkipped();
        await Downloaded();

        // 登出（雲端紀錄這一邊看不到）：只說明，不改成等著下載
        Assert.Equal([id], await a.Controller.OffloadLocalAudio(later));
        a.Cloud.Disable();
        Assert.Equal(LocalAudio.NeedsSignIn, a.Controller.CloudAudioProblem([id]));
        Assert.True(Link().AudioOffloaded);
        Assert.Empty(a.Cloud.OffloadedIds);
    }
}
