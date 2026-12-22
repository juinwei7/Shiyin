using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 本機只留最近的錄音（R152、M§127、design-windows §11.75，同 Mac 的 LocalAudioTests）：哪些可以移走、移走時不標成要上傳、
/// 要聽時改回等著下載、最後用到的時間。接假的伺服器整個走一次的在 EnterpriseTests.LocalAudio
/// </summary>
public sealed class LocalAudioTests : IDisposable
{
    const string Account = "http://127.0.0.1:8791 it@example.com";
    const string ICloud = "icloud someone";
    const string Signature = "597137:1796399593";
    static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_796_400_000);   // 2026-12-04
    static DateTimeOffset Cutoff => Now.AddDays(-7);

    readonly TempHome home = new();
    readonly AppDatabase db;

    public LocalAudioTests()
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

    /// <summary>一場 20 天前的會議，有錄音、已經傳到雲端（雲端記的就是這個簽章）</summary>
    long OldSyncedMeeting()
    {
        var id = db.InsertMeeting(new Meeting { Title = "週會", MeetingDate = "2026-11-14", CreatedAt = "2026-11-14T02:00:00Z" }, "m4a").Id!.Value;
        db.MarkCloudSynced(id, Account, Guid.NewGuid().ToString().ToLowerInvariant(), 1, "sha", Signature);
        return id;
    }

    /// <summary>啟動時會永久刪除的空會議（M§20.6，同 Mac）：錄音移到雲端、照公司規定刪掉的不能算進來，當掉時留下任何內容的也不算</summary>
    [Fact]
    public void OnlyTrulyEmptyRecordingsAreDeletedAtLaunch()
    {
        long Recorded(int? seconds = null, string? extension = null, string notes = "") => db.InsertMeeting(new Meeting
            { Title = "錄音", MeetingDate = "2026-11-14", CreatedAt = "2026-11-14T02:00:00Z", Source = "recording", DurationSeconds = seconds, UserNotes = notes }, extension).Id!.Value;
        var empty = Recorded();
        Assert.Equal([empty], db.EmptyRecordingMeetings());

        // 錄完、錄音移到雲端（R152）；照公司規定刪掉錄音（R142.2）
        var offloaded = Recorded(600, "m4a");
        db.MarkCloudSynced(offloaded, Account, "c", 1, "sha", Signature);
        Assert.True(db.SetCloudAudioOffloaded(offloaded, Signature));
        var cleared = Recorded(600, "m4a");
        db.ClearAudio(cleared);
        // 以前復原的錄音沒寫長度，一直沒轉錄成功、錄音又照規定刪掉的
        var unknown = Recorded(null, "wav");
        db.ClearAudio(unknown);
        Assert.False(db.Meeting(unknown)!.IsUnfinishedRecording);
        // 當掉時留下筆記的；長度沒寫到、但雲端有這一場的
        Recorded(notes: "[00:10] 重點");
        db.MarkCloudSynced(Recorded(), Account, "d", 1, null, null);
        Assert.Equal([empty], db.EmptyRecordingMeetings());

        Assert.True(db.Meeting(empty)!.IsUnfinishedRecording);
        Assert.False(db.Meeting(offloaded)!.IsUnfinishedRecording);
        Assert.False(db.Meeting(cleared)!.IsUnfinishedRecording);
    }

    [Fact]
    public void CandidatesNeedEveryRemoteToHaveThisRecording()
    {
        var id = OldSyncedMeeting();
        Assert.Equal([id], db.OffloadCandidates(Cutoff).Select(c => c.Meeting.Id!.Value));
        Assert.Equal(Signature, db.OffloadCandidates(Cutoff).Single().Signature);

        // 另一邊（Mac 的 iCloud，資料一樣）還沒傳上去：不能移走
        db.MarkCloudSynced(id, ICloud, "i", 1, null, null);
        Assert.Empty(db.OffloadCandidates(Cutoff));
        // 兩邊都有同一份：可以
        db.MarkCloudSynced(id, ICloud, "i", 1, "sha", Signature);
        Assert.Single(db.OffloadCandidates(Cutoff));
        // 一邊記的是別的檔（錄音換過還沒傳）：不能
        db.MarkCloudSynced(id, ICloud, "i", 1, "sha", "1:2");
        Assert.Empty(db.OffloadCandidates(Cutoff));
        db.MarkCloudSynced(id, ICloud, "i", 1, "sha", Signature);

        // 改過還沒上傳：不能
        db.RenameSpeaker(id, 1, "Amy");
        Assert.Empty(db.OffloadCandidates(Cutoff));
    }

    [Fact]
    public void CandidatesWaitForDaysSinceMeetingAndLastUse()
    {
        var id = OldSyncedMeeting();
        // 會議還在天數內（照這台的日期比）
        Assert.Empty(db.OffloadCandidates(new DateTimeOffset(new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Local))));
        // 最近聽過
        db.TouchAudio(id, Now.AddDays(-1));
        Assert.Empty(db.OffloadCandidates(Cutoff));
        Assert.Equal([id], db.OffloadCandidates(Now).Select(c => c.Meeting.Id!.Value));
        // 不再同步這場、沒有錄音的不算
        db.ExcludeFromCloud(id);
        Assert.Empty(db.OffloadCandidates(Now));
    }

    [Fact]
    public void OffloadKeepsTheCloudVersionAndDoesNotUpload()
    {
        var id = OldSyncedMeeting();
        db.SetCloudVersion(id, "v1", "2026-11-14T03:00:00Z");
        Assert.False(db.SetCloudAudioOffloaded(id, "1:2"));   // 簽章不對不動
        Assert.True(db.SetCloudAudioOffloaded(id, Signature));

        Assert.Equal("", db.Meeting(id)!.AudioFile);
        var link = db.CloudMeetingOf(id, Account)!;
        Assert.Equal(0, link.Dirty);
        Assert.True(link.AudioOffloaded);
        Assert.Equal("sha", link.AudioSha);
        Assert.Equal("v1", db.CloudVersion(id));
        Assert.Equal("2026-11-14T03:00:00Z", db.CloudEditedAt(id));
        Assert.True(db.AudioInCloud(id));
        Assert.Equal([id], db.OffloadedMeetings().Select(m => m.Id));
        Assert.Equal([id], db.OffloadedMeetings(Account).Select(m => m.Id));
        Assert.Empty(db.OffloadedMeetings("https://other.example.com x@example.com"));
        Assert.Empty(db.OffloadCandidates(Cutoff));   // 已經移走的不再算
        Assert.True(MeetingDetail.Load(db, id)!.AudioInCloud);

        // 要聽了：改成等著下載（背景下載會拉回來）；再按一次沒有要改的
        Assert.True(db.RequestCloudAudio([id]));
        Assert.True(db.CloudMeetingOf(id, Account)!.AudioPending);
        Assert.True(db.AudioInCloud(id));
        Assert.False(db.RequestCloudAudio([id]));
        Assert.False(db.RequestCloudAudio([]));
        Assert.Equal(0, db.CloudMeetingOf(id, Account)!.Dirty);
    }

    [Fact]
    public void TouchAudioWritesAtMostOncePerDay()
    {
        var id = OldSyncedMeeting();
        static string Stamp(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        db.TouchAudio(id, Now);
        db.TouchAudio(id, Now.AddHours(1));
        Assert.Equal(Stamp(Now), db.AudioUsedAt(id));
        Assert.Equal(0, db.CloudMeetingOf(id, Account)!.Dirty);   // 用到錄音不算改了會議
        // 下載回來一定寫
        db.TouchAudio(id, Now.AddHours(2), always: true);
        Assert.Equal(Stamp(Now.AddHours(2)), db.AudioUsedAt(id));
        Assert.Equal(0, db.CloudMeetingOf(id, Account)!.Dirty);
    }

    [Fact]
    public void SettingDefaultsToOffAndEstimatesBytesByChannels()
    {
        var settings = AppSettings.InMemory();
        Assert.Equal(0, settings.LocalAudioDays);
        settings.Set(AppSettings.LocalAudioDaysKey, 30);
        Assert.Equal(30, settings.LocalAudioDays);
        Assert.Equal(7, AppSettings.InMemory(new Dictionary<string, string> { [AppSettings.LocalAudioDaysKey] = "7" }).LocalAudioDays);
        // 單聲道一小時約 14 MB、雙聲道約 29 MB（同 Mac 的 offloadedBytes）
        Assert.Equal(14_000_000 + 14_500_000, LocalAudio.EstimatedBytes([(1, 3600, "mic"), (2, 1800, "both")]));
    }
}
