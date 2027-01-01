using Microsoft.Data.Sqlite;
using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 雲端紀錄裡有一場壞掉（伺服器回錯誤、傳到一半斷線、這台寫不進來）時，其他場照常同步（M§117.3）：
/// 拉、推、下載錄音、送出刪除四段；連三場都失敗才不再試；網路斷了、登入失效照樣整輪停
/// </summary>
public sealed partial class EnterpriseTests
{
    /// <summary>打開雲端紀錄、不在背景另外跑一輪（Enable 會）：伺服器被要了幾次才數得準</summary>
    static void TurnOn(AppDatabase db, CloudRecords cloud)
    {
        db.EnableCloud(cloud.Account!, null);
        cloud.RefreshCounts();
    }

    /// <summary>A 有幾場有錄音的會議、全部存到雲端；日期一天比一天早（下載錄音是新的先，第一場最先）</summary>
    async Task<EnterpriseServer> UploadedFromA(params string[] titles)
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        for (var i = 0; i < titles.Length; i++) AddRecorded(a.Db, a.Paths, titles[i], $"2026-12-{20 - i:00}");
        TurnOn(a.Db, a.Cloud);
        await a.Cloud.Sync();
        Assert.Equal(titles.Length, a.Cloud.Counts.Synced);
        return server;
    }

    long AddRecorded(AppDatabase db, ShiyinPaths paths, string title, string date)
    {
        var meeting = db.InsertMeeting(new Meeting { Title = title, TitleLocked = true, MeetingDate = date, Source = "import" }, "wav");
        File.Copy(Wav(1).Wav, paths.AudioPath(meeting));
        db.SaveTranscript(meeting.Id!.Value, [new Segment { MeetingId = meeting.Id!.Value, Start = 0, End = 1, Text = title, Kind = "final" }], 1, 0);
        return meeting.Id!.Value;
    }

    static List<string> Titles(AppDatabase db, Func<Meeting, bool>? only = null) =>
        [.. db.MeetingRows(trash: false).Select(r => r.Meeting).Where(m => only?.Invoke(m) ?? true).Select(m => m.Title!).Order(StringComparer.Ordinal)];

    [Theory, InlineData(500), InlineData(0)]
    public async Task OneBrokenRecordingDoesNotBlockTheOthers(int status)
    {
        var server = await UploadedFromA("一", "三", "二");
        var b = Device(server, "b");
        fake.BrokenRecords["* audio"] = status;
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();

        // 第一場的錄音下載不了：另外兩場照樣下載好；這一輪算同步好了，側欄寫 1 場沒辦法同步
        Assert.Equal(["一", "三", "二"], Titles(b.Db));
        Assert.Equal(["三", "二"], Titles(b.Db, b.Paths.HasAudio));
        Assert.IsType<CloudRecords.Phase.Idle>(b.Cloud.Current);
        Assert.Equal(1, b.Cloud.StuckCount);
        var broken = b.Db.MeetingRows(trash: false).Single(r => r.Meeting.Title == "一").Id;
        Assert.True(b.Cloud.AudioFailed(broken));
        Assert.All(b.Db.MeetingRows(trash: false).Where(r => r.Id != broken), r => Assert.False(b.Cloud.AudioFailed(r.Id)));

        // 伺服器的問題每一輪都再試，不會放棄；修好了就自己補上
        for (var i = 0; i < 4; i++) await b.Cloud.Sync();
        Assert.Equal(5, fake.BrokenAsked.Count);
        fake.BrokenRecords.Clear();
        await b.Cloud.Sync();
        Assert.Equal(["一", "三", "二"], Titles(b.Db, b.Paths.HasAudio));
        Assert.Equal(0, b.Cloud.StuckCount);
        Assert.False(b.Cloud.AudioFailed(broken));
    }

    [Theory, InlineData(500), InlineData(0)]
    public async Task OneBrokenMeetingDoesNotBlockPullOrPush(int status)
    {
        var server = await UploadedFromA("一", "三", "二");
        var b = Device(server, "b");
        AddRecorded(b.Db, b.Paths, "這台的", "2026-12-25");
        fake.BrokenRecords["* content"] = status;
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();

        // 拉不下來的那一場不擋：其他的進來了（連錄音），這台的也存上去了
        Assert.Equal(3, Titles(b.Db, b.Paths.HasAudio).Count);
        Assert.Contains(fake.StoredRecords.Values, r => r.Meta["title"]!.GetValue<string>() == "這台的" && r.Audio is not null);
        Assert.IsType<CloudRecords.Phase.Idle>(b.Cloud.Current);
        Assert.Equal(1, b.Cloud.StuckCount);

        // 修好了：變更的位置沒有往前，那一場補得回來
        fake.BrokenRecords.Clear();
        await b.Cloud.Sync();
        Assert.Equal(4, Titles(b.Db, b.Paths.HasAudio).Count);
        Assert.Equal(0, b.Cloud.StuckCount);
    }

    [Theory, InlineData(500), InlineData(0)]
    public async Task OneRejectedUploadDoesNotBlockTheOthers(int status)
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        foreach (var title in new[] { "一", "二", "三" }) AddRecorded(a.Db, a.Paths, title, "2026-12-20");
        fake.BrokenRecords["* put"] = status;
        TurnOn(a.Db, a.Cloud);
        CloudRecords.Phase? seen = null;
        a.Cloud.StateChanged += () => seen = a.Cloud.Current;
        await a.Cloud.Sync();
        Assert.Equal((2, 1), a.Cloud.Counts);
        Assert.Equal(1, a.Cloud.StuckCount);
        Assert.IsType<CloudRecords.Phase.Idle>(seen);

        // 剩那一場、又失敗：什麼都沒變，但畫面看到的最後一個階段不能停在「同步中」
        seen = null;
        await a.Cloud.Sync();
        Assert.Equal((2, 1), a.Cloud.Counts);
        Assert.IsType<CloudRecords.Phase.Idle>(seen);

        fake.BrokenRecords.Clear();
        await a.Cloud.Sync();
        Assert.Equal((3, 0), a.Cloud.Counts);
        Assert.Equal(0, a.Cloud.StuckCount);
    }

    [Fact]
    public async Task OneFailedDeleteDoesNotBlockTheOthers()
    {
        fake.Records = true;
        var server = await SignedIn();
        var a = Device(server, "a");
        var ids = new[] { "一", "二", "三" }.Select(t => AddRecorded(a.Db, a.Paths, t, "2026-12-20")).ToList();
        TurnOn(a.Db, a.Cloud);
        await a.Cloud.Sync();
        foreach (var id in ids) a.Db.DeleteMeeting(id);
        fake.BrokenRecords["* delete"] = 500;
        await a.Cloud.Sync();
        Assert.Equal(2, fake.StoredRecords.Values.Count(r => r.Deleted));
        Assert.Equal(1, a.Cloud.StuckCount);
        Assert.Empty(Titles(a.Db));   // 雲端還沒刪成的那一場在變更裡，不能又下載回來
        fake.BrokenRecords.Clear();
        await a.Cloud.Sync();
        Assert.All(fake.StoredRecords.Values, r => Assert.True(r.Deleted));
        Assert.Equal(0, a.Cloud.StuckCount);
        Assert.Empty(Titles(a.Db));
    }

    /// <summary>刪除一直失敗，這時別台又改了那一場：刪不成了（同 409），照平常拿回別台改過的，不會一直等著刪</summary>
    [Fact]
    public async Task ChangedElsewhereWhileTheDeleteKeepsFailing()
    {
        var server = await UploadedFromA("一", "二");
        var b = Device(server, "b");
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();
        var c = Device(server, "c");
        TurnOn(c.Db, c.Cloud);
        await c.Cloud.Sync();
        foreach (var row in b.Db.MeetingRows(trash: false)) b.Db.DeleteMeeting(row.Id);
        foreach (var id in fake.StoredRecords.Keys) fake.BrokenRecords[$"{id} delete"] = 500;
        await b.Cloud.Sync();
        Assert.Empty(Titles(b.Db));
        Assert.Equal(2, b.Cloud.StuckCount);

        c.Db.UpdateInfo(c.Db.MeetingRows(trash: false).Single(r => r.Meeting.Title == "一").Id, "一改過");
        await c.Cloud.Sync();
        await b.Cloud.Sync();
        Assert.Equal(["一改過"], Titles(b.Db));
        Assert.Equal(1, b.Cloud.StuckCount);   // 沒人改過的那一場照樣等著刪
        fake.BrokenRecords.Clear();
        await b.Cloud.Sync();
        Assert.Equal(["一改過"], Titles(b.Db));
        Assert.Equal(0, b.Cloud.StuckCount);
        Assert.Equal(1, fake.StoredRecords.Values.Count(r => r.Deleted));
    }

    /// <summary>連三場都失敗：這一輪不再試（伺服器多半整個有問題）；下一輪沒試過的先，排在後面的好的那一場輪得到</summary>
    [Fact]
    public async Task ThreeInARowStopThatPartAndTheOthersComeFirstNextTime()
    {
        var server = await UploadedFromA("一", "二", "三", "四", "五");
        var b = Device(server, "b");
        foreach (var (id, record) in fake.StoredRecords)
            if (record.Meta["title"]!.GetValue<string>() != "五") fake.BrokenRecords[$"{id} audio"] = 500;
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();
        Assert.Equal(3, fake.BrokenAsked.Count);
        Assert.Empty(Titles(b.Db, b.Paths.HasAudio));
        Assert.Equal(3, b.Cloud.StuckCount);
        await b.Cloud.Sync();
        Assert.Equal(["五"], Titles(b.Db, b.Paths.HasAudio));
        Assert.Equal(4, b.Cloud.StuckCount);
        // 刪掉了的不再算
        b.Db.DeleteMeeting(b.Db.MeetingRows(trash: false).Single(r => r.Meeting.Title == "一").Id);
        await b.Cloud.Sync();
        Assert.Equal(3, b.Cloud.StuckCount);
    }

    /// <summary>下載到一半網路斷了：問一次伺服器還在不在，不在就整輪停，不要一場一場等到逾時；不算哪一場的錯</summary>
    [Fact]
    public async Task LostConnectionStopsTheRoundAtOnce()
    {
        var server = await UploadedFromA("一", "二", "三");
        var b = Device(server, "b");
        // 第一場的錄音斷在一半，接著什麼都連不上
        fake.BrokenRecords["* audio"] = 0;
        fake.AfterBroken = () => fake.RecordsUnreachable = true;
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();
        Assert.IsType<CloudRecords.Phase.Failed>(b.Cloud.Current);
        Assert.Single(fake.BrokenAsked);
        Assert.Equal(0, b.Cloud.StuckCount);
        Assert.Empty(Titles(b.Db, b.Paths.HasAudio));

        // 網路回來了：拉得到變更就不再寫「沒有同步成功」（不用等錄音都下載完）
        (fake.RecordsUnreachable, fake.AfterBroken) = (false, null);
        fake.BrokenRecords.Clear();
        CloudRecords.Phase? during = null;
        fake.OnRecordDownload = _ => { during ??= b.Cloud.Current; return Task.CompletedTask; };
        await b.Cloud.Sync();
        Assert.IsType<CloudRecords.Phase.Idle>(during);
        Assert.Equal(3, Titles(b.Db, b.Paths.HasAudio).Count);
    }

    /// <summary>登入失效：每一場都一樣，馬上停、不算哪一場的錯</summary>
    [Fact]
    public async Task ExpiredLoginStopsTheRoundAtOnce()
    {
        var server = await UploadedFromA("一", "二", "三");
        var b = Device(server, "b");
        fake.OnRecordDownload = part =>
        {
            if (part != "audio") return Task.CompletedTask;
            fake.RejectRefresh = true;
            fake.Access = Guid.NewGuid().ToString();   // 手上的憑證從這一刻起不能用
            return Task.CompletedTask;
        };
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();
        Assert.False(server.IsSignedIn);
        Assert.Equal(0, b.Cloud.StuckCount);   // 第二場就停了，沒有一場一場記成下載失敗
        Assert.Single(Titles(b.Db, b.Paths.HasAudio));
    }

    /// <summary>這台寫不進來的錄音：其他場照樣下載，三次之後不再試（不會每 5 分鐘重抓一次），按「重試」才再試</summary>
    [Fact]
    public async Task RecordingThatCannotBeSavedIsSkippedAfterThreeTries()
    {
        var server = await UploadedFromA("一", "二", "三");
        var b = Device(server, "b");
        var downloads = 0;
        fake.OnRecordDownload = part => { if (part == "audio") downloads++; return Task.CompletedTask; };
        // 第一場要放的位置被一個資料夾佔住，搬不進去（會議的 id 從 1 開始，拉的順序是存上去的順序）
        var blocked = Path.Combine(b.Paths.Audio, "1.m4a");
        Directory.CreateDirectory(Path.Combine(blocked, "x"));
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();
        Assert.Equal(3, downloads);
        Assert.Equal(2, b.Db.MeetingRows(trash: false).Count(r => File.Exists(b.Paths.AudioPath(r.Meeting)) && b.Paths.HasAudio(r.Meeting)));
        Assert.Equal(1, b.Cloud.StuckCount);
        Assert.True(b.Cloud.AudioFailed(1));
        for (var i = 0; i < 4; i++) await b.Cloud.Sync();
        Assert.Equal(5, downloads);   // 第一輪三場，之後只再試那一場兩次
        Assert.True(b.Cloud.Failures.GivenUp(RoundFailures.Stage.Audio, "1"));
        Assert.Equal(1, b.Cloud.StuckCount);
        Assert.True(b.Cloud.AudioFailed(1));

        Directory.Delete(blocked, recursive: true);
        b.Cloud.RetrySkipped();
        await Eventually(() => b.Cloud.StuckCount == 0 && !b.Cloud.Running && b.Db.MeetingRows(trash: false).All(r => b.Paths.HasAudio(r.Meeting)));
    }

    /// <summary>雲端的錄音檔本身壞了（下載完內容對不上）：錄音很大，不要每一輪都整個重新下載；三次之後等按「重試」</summary>
    [Fact]
    public async Task CorruptRecordingIsNotDownloadedEveryRound()
    {
        var server = await UploadedFromA("一", "三", "二");
        var b = Device(server, "b");
        fake.BrokenRecords["* audio"] = 200;
        TurnOn(b.Db, b.Cloud);
        for (var i = 0; i < 6; i++) await b.Cloud.Sync();
        Assert.Equal(3, fake.BrokenAsked.Count);
        Assert.Equal(["三", "二"], Titles(b.Db, b.Paths.HasAudio));
        Assert.IsType<CloudRecords.Phase.Idle>(b.Cloud.Current);
        Assert.Equal(1, b.Cloud.StuckCount);
        var broken = b.Db.MeetingRows(trash: false).Single(r => !b.Paths.HasAudio(r.Meeting)).Id;
        Assert.True(b.Cloud.AudioFailed(broken));
        Assert.True(b.Cloud.Failures.GivenUp(RoundFailures.Stage.Audio, $"{broken}"));

        fake.BrokenRecords.Clear();
        b.Cloud.RetrySkipped();
        await Eventually(() => b.Cloud.StuckCount == 0 && !b.Cloud.Running && b.Db.MeetingRows(trash: false).All(r => b.Paths.HasAudio(r.Meeting)));
    }

    /// <summary>不再試的只有那一份錄音：這場改的字照樣傳上去；雲端換了一份錄音（別台又剪過）就自己再試，不用按「重試」</summary>
    [Fact]
    public async Task GivingUpOnARecordingOnlyAffectsThatRecording()
    {
        var (a, b) = await TwoComputers();
        await a.Trim();
        await a.Sync();
        fake.BrokenRecords["* audio"] = 200;
        for (var i = 0; i < 4; i++) await b.Sync();
        Assert.Equal(3, fake.BrokenAsked.Count);
        Assert.True(b.Cloud.Failures.GivenUp(RoundFailures.Stage.Audio, $"{b.Id}"));

        b.Controller.UpdateInfo(b.Id, "B 改的", "2026-12-01", "");
        await b.Sync();
        Assert.Equal("B 改的", fake.StoredRecords.Values.Single().Meta["title"]!.GetValue<string>());
        Assert.Equal((0, "original"), (b.Link.Dirty, b.Audio));
        Assert.True(b.Cloud.AudioFailed(b.Id));

        await a.Sync();
        File.WriteAllText(a.Paths.AudioPath(a.Db.Meeting(a.Id)!), "edited again");
        a.Controller.UpdateInfo(a.Id, "A 又剪過", "2026-12-01", "");
        await a.Sync();
        fake.BrokenRecords.Clear();
        await b.Sync();
        Assert.Equal("edited again", b.Audio);
        Assert.Equal(0, b.Cloud.StuckCount);
    }

    sealed class BrokenCompressor : IAudioCompressor
    {
        public bool Broken = true;
        public int Tried;
        public double? Seconds(string path) => 60;
        public Task Compress(string wavPath, string m4aPath, CancellationToken cancel)
        {
            Tried++;
            if (Broken) throw new InvalidDataException("not audio");
            File.Copy(wavPath, m4aPath, overwrite: true);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// 傳不上去、不再試了的那一場，後來重新轉錄（有工作在跑的這段時間不在要傳的清單裡）：做完是新的內容，要重新試，
    /// 不能一直不傳、側欄又沒寫
    /// </summary>
    [Fact]
    public async Task MeetingWorkedOnSinceIsTriedAgain()
    {
        fake.Records = true;
        var compressor = new BrokenCompressor();
        var a = Device(await SignedIn(), "a", compressor: compressor);
        var id = AddRecorded(a.Db, a.Paths, "一", "2026-12-20");
        TurnOn(a.Db, a.Cloud);
        for (var i = 0; i < 5; i++) await a.Cloud.Sync();
        Assert.Equal((3, 1), (compressor.Tried, a.Cloud.StuckCount));
        Assert.True(a.Cloud.Failures.GivenUp(RoundFailures.Stage.Push, $"{id}"));

        a.Db.Enqueue(id, JobKind.Transcribe);
        await a.Cloud.Sync();
        Assert.Equal(0, a.Cloud.StuckCount);   // 正在轉錄，沒有要傳
        a.Db.CancelJobs(id);
        await a.Cloud.Sync();
        Assert.Equal((4, 1), (compressor.Tried, a.Cloud.StuckCount));
        compressor.Broken = false;
        await a.Cloud.Sync();
        Assert.Equal((1, 0), a.Cloud.Counts);
        Assert.Equal(0, a.Cloud.StuckCount);
    }

    /// <summary>磁碟滿了：不是哪一場的問題。整輪停、照實說，不會一場一場都變成不再試；空出空間之後自己接著下載</summary>
    [Fact]
    public async Task FullDiskStopsTheRoundAndSaysSo()
    {
        var server = await UploadedFromA("一", "二");
        var b = Device(server, "b");
        b.Controller.AudioInUse = _ => throw new IOException("磁碟空間不足", unchecked((int)0x80070070));
        TurnOn(b.Db, b.Cloud);
        for (var i = 0; i < 4; i++) await b.Cloud.Sync();
        Assert.Equal("磁碟空間不足", Assert.IsType<CloudRecords.Phase.Failed>(b.Cloud.Current).Message);
        Assert.Equal(CloudRecords.StopReason.Computer, b.Cloud.Stopped);
        Assert.Equal(0, b.Cloud.StuckCount);
        b.Controller.AudioInUse = null;
        await b.Cloud.Sync();
        Assert.Equal(["一", "二"], Titles(b.Db, b.Paths.HasAudio));
        Assert.IsType<CloudRecords.Phase.Idle>(b.Cloud.Current);

        // 連不上的不是這台電腦的問題
        fake.RecordsUnreachable = true;
        await b.Cloud.Sync();
        Assert.IsType<CloudRecords.Phase.Failed>(b.Cloud.Current);
        Assert.Equal(CloudRecords.StopReason.Connection, b.Cloud.Stopped);
    }

    /// <summary>
    /// 公司伺服器的授權到期：不收新的、拉和下載照常。上傳的那一段馬上停（不一場一場打包去試、不算哪一場的錯），
    /// 別台的會議和錄音照樣下載好，最後照實說原因；續約了自己接著傳
    /// </summary>
    [Fact]
    public async Task ExpiredLicenseStopsUploadsOnly()
    {
        fake.Records = true;
        var server = await SignedIn();
        var (a, b) = (Device(server, "a"), Device(server, "b"));
        TurnOn(a.Db, a.Cloud);
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();
        async Task FromA(string title)
        {
            fake.RecordsUnlicensed = false;
            AddRecorded(a.Db, a.Paths, title, "2026-12-26");
            await a.Cloud.Sync();
            (fake.RecordsUnlicensed, fake.RecordPuts) = (true, 0);
        }
        await FromA("一");
        foreach (var title in new[] { "三", "四", "五" }) AddRecorded(b.Db, b.Paths, title, "2026-12-25");
        await b.Cloud.Sync();
        Assert.Equal("授權到期了", Assert.IsType<CloudRecords.Phase.Failed>(b.Cloud.Current).Message);
        Assert.Equal(CloudRecords.StopReason.Uploads, b.Cloud.Stopped);
        Assert.Equal((1, 0), (fake.RecordPuts, b.Cloud.StuckCount));
        Assert.Equal(["一", "三", "五", "四"], Titles(b.Db, b.Paths.HasAudio));
        Assert.Equal((1, 3), b.Cloud.Counts);

        // 資料夾也改了：先傳的是資料夾，在那裡就被擋下；別台新的那場一樣連錄音下載得到
        b.Db.CreateFolder("專案");
        await FromA("二");
        await b.Cloud.Sync();
        Assert.Equal(CloudRecords.StopReason.Uploads, b.Cloud.Stopped);
        Assert.IsType<CloudRecords.Phase.Failed>(b.Cloud.Current);
        Assert.Equal((0, 0), (fake.RecordPuts, b.Cloud.StuckCount));
        Assert.Contains("二", Titles(b.Db, b.Paths.HasAudio));

        fake.RecordsUnlicensed = false;
        await b.Cloud.Sync();
        Assert.IsType<CloudRecords.Phase.Idle>(b.Cloud.Current);
        Assert.Equal((5, 0), b.Cloud.Counts);
    }

    /// <summary>傳不上去的那一場，錄音照樣下載得到：等著下載的是雲端那一份，不用等這台的修改傳完</summary>
    [Fact]
    public async Task RecordingArrivesEvenIfTheMeetingCannotBeUploaded()
    {
        var (a, b) = await TwoComputers();
        await a.Trim();
        await a.Sync();
        // 剪過的錄音還沒下載到，這台又改了標題、傳不上去
        fake.BrokenRecords["* audio"] = 500;
        await b.Sync();
        fake.BrokenRecords.Clear();
        b.Controller.UpdateInfo(b.Id, "B 改的", "2026-12-01", "");
        fake.BrokenRecords["* put"] = 500;
        Assert.Equal((true, "original"), (b.Link.AudioPending, b.Audio));
        var uploads = fake.AudioUploads;
        await b.Sync();
        Assert.Equal((false, "edited"), (b.Link.AudioPending, b.Audio));
        Assert.Equal((1, 1), (b.Link.Dirty, b.Cloud.StuckCount));   // 那次修改還留著要上傳
        Assert.False(b.Cloud.AudioFailed(b.Id));
        Assert.Equal("錯誤", b.Cloud.StuckReason);

        fake.BrokenRecords.Clear();
        await b.Sync();
        Assert.Equal((0, 0), (b.Link.Dirty, b.Cloud.StuckCount));
        Assert.Equal("", b.Cloud.StuckReason);
        Assert.Equal("B 改的", fake.StoredRecords.Values.Single().Meta["title"]!.GetValue<string>());
        Assert.Equal(uploads, fake.AudioUploads);   // 錄音是雲端那一份，不用再傳
    }

    /// <summary>
    /// 放不下的那一場：「空間滿了」要一直留著（伺服器不讓用量超過上限，不能看用量清掉），下一輪先傳別場、小的放得下；空出空間就好了
    /// </summary>
    [Fact]
    public async Task FullSpaceStaysFullAndSmallerOnesStillGo()
    {
        fake.Records = true;
        var a = Device(await SignedIn(), "a");
        AddRecorded(a.Db, a.Paths, "小", "2026-12-01");
        var big = AddRecorded(a.Db, a.Paths, "大", "2026-12-02");
        File.Copy(Wav(20).Wav, a.Paths.AudioPath(a.Db.Meeting(big)!), overwrite: true);
        a.Db.Write(d => d.Execute("UPDATE meetings SET updated_at = '2030-01-01 00:00:00' WHERE id = ?", big));
        TurnOn(a.Db, a.Cloud);
        fake.RecordsQuota = 400_000;
        // 大的先（最近改的先）：放不下，這一輪就不再試
        await a.Cloud.Sync();
        Assert.Equal(400_000, Assert.IsType<CloudRecords.Phase.Full>(a.Cloud.Current).Quota);
        Assert.Equal((1, 0), (fake.RecordPuts, fake.StoredRecords.Values.Count(r => r.Revision > 0)));
        for (var i = 0; i < 2; i++)
        {
            await a.Cloud.Sync();
            Assert.Equal("小", fake.StoredRecords.Values.Single(r => r.Revision > 0).Meta["title"]!.GetValue<string>());
            Assert.IsType<CloudRecords.Phase.Full>(a.Cloud.Current);
        }
        Assert.Equal(4, fake.RecordPuts);

        fake.RecordsQuota = 10_000_000;
        await a.Cloud.Sync();
        Assert.IsType<CloudRecords.Phase.Idle>(a.Cloud.Current);
        Assert.Equal(((2, 0), 0), (a.Cloud.Counts, a.Cloud.StuckCount));
    }

    /// <summary>放不下的那一場不用傳了（刪掉）：不再寫空間滿了</summary>
    [Fact]
    public async Task FullSpaceIsForgottenWithNothingLeftToUpload()
    {
        fake.Records = true;
        var a = Device(await SignedIn(), "a");
        var id = AddRecorded(a.Db, a.Paths, "大", "2026-12-02");
        TurnOn(a.Db, a.Cloud);
        fake.RecordsQuota = 10;
        await a.Cloud.Sync();
        Assert.IsType<CloudRecords.Phase.Full>(a.Cloud.Current);
        CloudRecords.Phase? shown = null;
        a.Cloud.StateChanged += () => shown = a.Cloud.Current;
        a.Db.DeleteMeeting(id);
        await a.Cloud.Sync();
        Assert.IsType<CloudRecords.Phase.Idle>(a.Cloud.Current);
        Assert.IsType<CloudRecords.Phase.Idle>(shown);
        Assert.Equal(0, a.Cloud.StuckCount);
    }

    /// <summary>拉完到下載之間別台又存了一版（409）：不是失敗，下一輪先拉下來再下載</summary>
    [Fact]
    public async Task NewerVersionMeanwhileIsNotAFailure()
    {
        var server = await UploadedFromA("一");
        var b = Device(server, "b");
        fake.OnRecordDownload = part =>
        {
            if (part == "audio") lock (fake.StoredRecords) fake.StoredRecords.Values.Single().Revision++;
            return Task.CompletedTask;
        };
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();
        Assert.Empty(Titles(b.Db, b.Paths.HasAudio));
        Assert.IsType<CloudRecords.Phase.Idle>(b.Cloud.Current);
        Assert.Equal(0, b.Cloud.StuckCount);
        // 內容也一樣（拉變更到下載內容之間）
        fake.OnRecordDownload = part =>
        {
            if (part == "content") lock (fake.StoredRecords) fake.StoredRecords.Values.Single().Revision++;
            return Task.CompletedTask;
        };
        lock (fake.StoredRecords) fake.StoredRecords.Values.Single().Seq += 10;
        await b.Cloud.Sync();
        Assert.Equal(0, b.Cloud.StuckCount);
        fake.OnRecordDownload = null;
        await b.Cloud.Sync();
        Assert.Equal(["一"], Titles(b.Db, b.Paths.HasAudio));
    }

    [Fact]
    public void ComputerTroubleIsNotOneMeetingsFault()
    {
        foreach (var code in new[] { 5, 6, 8, 10, 11, 13, 14, 26 }) Assert.True(CloudRecords.ComputerTrouble(new SqliteException("", code)), $"{code}");
        Assert.True(CloudRecords.ComputerTrouble(new IOException("", unchecked((int)0x80070070))));
        Assert.True(CloudRecords.ComputerTrouble(new IOException("", unchecked((int)0x80070027))));
        Assert.True(CloudRecords.ComputerTrouble(new System.Runtime.InteropServices.COMException("", unchecked((int)0x80070070))));   // 轉 AAC 時
        Assert.False(CloudRecords.ComputerTrouble(new SqliteException("", 11, 267)));   // 搜尋的索引壞了：只有那一場寫不進去
        Assert.False(CloudRecords.ComputerTrouble(new SqliteException("", 19)));   // 違反限制：只有那一筆寫不進去
        Assert.False(CloudRecords.ComputerTrouble(new IOException("", unchecked((int)0x80070020))));   // 檔案被別的程式開著
        Assert.False(CloudRecords.ComputerTrouble(new InvalidDataException()));
        Assert.False(CloudRecords.ComputerTrouble(new UnauthorizedAccessException()));
    }

    /// <summary>畫面馬上知道：那一場失敗時不用等其他場都下載完；按了「重試」「再試一次」不用等連上</summary>
    [Fact]
    public async Task ScreenHearsAboutFailuresAndRetriesAtOnce()
    {
        var server = await UploadedFromA("一", "三", "二");
        var b = Device(server, "b");
        fake.BrokenRecords["* audio"] = 500;
        var shown = 0;
        List<int> before = [];
        b.Cloud.StateChanged += () => shown = b.Cloud.StuckCount;
        fake.OnRecordDownload = part => { if (part == "audio") before.Add(shown); return Task.CompletedTask; };
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();
        Assert.Equal(1, before[^1]);   // 最後一場開始下載時已經寫著
        Assert.Equal(1, shown);

        fake.BrokenRecords.Clear();
        b.Cloud.RetrySkipped();
        Assert.Equal(0, shown);
        await Eventually(() => !b.Cloud.Running && b.Db.MeetingRows(trash: false).All(r => b.Paths.HasAudio(r.Meeting)));
    }

    /// <summary>換了帳號：上一個帳號沒辦法同步的那幾場不算在這個帳號</summary>
    [Fact]
    public async Task StuckMeetingsBelongToTheirAccount()
    {
        var server = await UploadedFromA("一", "二");
        var b = Device(server, "b");
        fake.BrokenRecords["* content"] = 500;
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();
        Assert.Equal(1, b.Cloud.StuckCount);
        fake.Email = "other@example.com";
        lock (fake.StoredRecords) fake.StoredRecords.Clear();
        await server.DebugDevSignIn(fake.Server.Url, fake.Email);
        TurnOn(b.Db, b.Cloud);
        await b.Cloud.Sync();
        Assert.Equal(0, b.Cloud.StuckCount);
    }
}

/// <summary>哪幾場失敗、下一輪的順序、連三場就停（純邏輯，同 Mac 的 RoundFailuresTests）</summary>
public sealed class RoundFailuresTests
{
    static List<string> Begin(RoundFailures f, params string[] ids) => f.Begin(RoundFailures.Stage.Audio, ids, id => id);

    [Fact]
    public void FailedOnesGoLastKeepingTheirOrder()
    {
        var f = new RoundFailures();
        Assert.Equal(["a", "b", "c", "d"], Begin(f, "a", "b", "c", "d"));
        Assert.True(f.Failed(RoundFailures.Stage.Audio, "a", retry: true));
        f.Succeeded(RoundFailures.Stage.Audio, "b");
        Assert.True(f.Failed(RoundFailures.Stage.Audio, "c", retry: true));
        Assert.Equal(["b", "d", "a", "c"], Begin(f, "a", "b", "c", "d"));
        Assert.Equal(2, f.Count);
        f.Succeeded(RoundFailures.Stage.Audio, "a");
        Assert.Equal(["a", "c"], Begin(f, "a", "c"));
        Assert.Equal(1, f.Count);
    }

    /// <summary>前三場一直壞：下一輪換最久沒試的先，後面那幾場修好了輪得到</summary>
    [Fact]
    public void FailedOnesTakeTurns()
    {
        var f = new RoundFailures();
        string[] all = ["a", "b", "c", "d", "e", "f"], turned = ["d", "e", "f", "a", "b", "c"];
        foreach (var expected in new[] { all, turned, all, turned })
        {
            var order = Begin(f, all);
            Assert.Equal(expected, order);
            foreach (var id in order.Take(3)) f.Failed(RoundFailures.Stage.Audio, id, retry: true);
        }
    }

    [Fact]
    public void StopsAfterThreeInARowOnly()
    {
        var f = new RoundFailures();
        Begin(f, "a", "b", "c", "d", "e", "f");
        Assert.True(f.Failed(RoundFailures.Stage.Audio, "a", retry: true));
        Assert.True(f.Failed(RoundFailures.Stage.Audio, "b", retry: true));
        f.Succeeded(RoundFailures.Stage.Audio, "c");
        Assert.True(f.Failed(RoundFailures.Stage.Audio, "d", retry: true));
        Assert.True(f.Failed(RoundFailures.Stage.Audio, "e", retry: true));
        Assert.False(f.Failed(RoundFailures.Stage.Audio, "f", retry: true));
        // 下一段重新數
        f.Begin(RoundFailures.Stage.Push, ["x"], id => id);
        Assert.True(f.Failed(RoundFailures.Stage.Push, "x", retry: true));
    }

    [Fact]
    public void ForgetsWhatNoLongerNeedsDoing()
    {
        var f = new RoundFailures();
        Begin(f, "a", "b");
        f.Failed(RoundFailures.Stage.Audio, "a", retry: true);
        f.Failed(RoundFailures.Stage.Audio, "b", retry: true);
        f.Failed(RoundFailures.Stage.Pull, "a", retry: true);
        Begin(f, "b", "c");   // a 刪掉了
        Assert.False(f.Contains(RoundFailures.Stage.Audio, "a"));
        Assert.True(f.Contains(RoundFailures.Stage.Audio, "b"));
        Assert.True(f.Contains(RoundFailures.Stage.Pull, "a"));   // 別段的不動
        // 拉的時候一頁一頁來：這一頁沒有的不是不用做了
        f.Begin(RoundFailures.Stage.Pull, ["z"], id => id, whole: false);
        Assert.True(f.Contains(RoundFailures.Stage.Pull, "a"));
        f.Forget(RoundFailures.Stage.Pull, "a");
        Assert.False(f.Contains(RoundFailures.Stage.Pull, "a"));
        f.Clear();
        Assert.Equal(0, f.Count);
    }

    /// <summary>再試也一樣的，三次之後不再試（還算沒辦法同步）；伺服器、連線的問題一直試。每一段分開記</summary>
    [Fact]
    public void GivesUpOnlyWhenTryingAgainIsHopeless()
    {
        var f = new RoundFailures();
        for (var i = 0; i < 3; i++)
        {
            Assert.Contains("a", Begin(f, "a", "b"));
            Assert.False(f.GivenUp(RoundFailures.Stage.Audio, "a"));
            f.Failed(RoundFailures.Stage.Audio, "a", retry: false);
        }
        Assert.True(f.GivenUp(RoundFailures.Stage.Audio, "a"));
        Assert.Equal(["b"], Begin(f, "a", "b"));
        Assert.True(f.Contains(RoundFailures.Stage.Audio, "a"));
        Assert.Equal(1, f.Count);
        // 只有錄音不再試：改的字照樣上傳。同一場在兩段都失敗算一場
        Assert.Equal(["a"], f.Begin(RoundFailures.Stage.Push, ["a"], id => id));
        f.Failed(RoundFailures.Stage.Push, "a", retry: true);
        Assert.Equal(1, f.Count);
        for (var i = 0; i < 5; i++) f.Failed(RoundFailures.Stage.Audio, "d", retry: true);
        Assert.False(f.GivenUp(RoundFailures.Stage.Audio, "d"));
    }

    /// <summary>設定頁寫的原因：還沒好的裡面最近一次失敗的；那一場好了就換成別場的，不會留著已經好了的原因</summary>
    [Fact]
    public void ReasonIsTheLatestOneStillFailing()
    {
        var f = new RoundFailures();
        Assert.Equal("", f.Reason);
        f.Failed(RoundFailures.Stage.Push, "a", retry: true, "甲");
        f.Failed(RoundFailures.Stage.Audio, "b", retry: true, "乙");
        Assert.Equal("乙", f.Reason);
        f.Failed(RoundFailures.Stage.Push, "a", retry: true, "丙");
        Assert.Equal("丙", f.Reason);
        f.Succeeded(RoundFailures.Stage.Push, "a");
        Assert.Equal("乙", f.Reason);
        f.Clear();
        Assert.Equal("", f.Reason);
    }

    /// <summary>不再試的那一場，這一段一度不用做（正在重新轉錄）、換了一份錄音：重新算三次</summary>
    [Fact]
    public void StartsOverWhenTheWorkChanged()
    {
        var f = new RoundFailures();
        foreach (var change in new Action[] { () => Begin(f, "b"), () => f.Forget(RoundFailures.Stage.Audio, "a"), f.Clear })
        {
            for (var i = 0; i < 3; i++) f.Failed(RoundFailures.Stage.Audio, "a", retry: false);
            Assert.Equal(["b"], Begin(f, "a", "b"));
            change();
            Assert.Equal(["a", "b"], Begin(f, "a", "b"));
            f.Failed(RoundFailures.Stage.Audio, "a", retry: false);
            Assert.False(f.GivenUp(RoundFailures.Stage.Audio, "a"));
            f.Clear();
        }
    }
}
