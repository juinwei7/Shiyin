using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 換錄音檔停在一半、之後又遇到別的事（R107.13、design-windows §11.40）：新的先放進 audio\、現在的移開、改資料庫、最後放好。
/// 停在哪一步都接得下去；還沒放好的時候不編輯、不還原、不傳；到期、雲端換錄音、公司規定都不會弄丟唯一的錄音
/// </summary>
public sealed partial class MeetingEditTests
{
    const string Later = "。錄音檔正在使用中，下次打開拾音時會換好";

    /// <summary>還沒換好的檔案（移開的、編輯好還沒放的）</summary>
    string[] Swaps() => Directory.GetFiles(paths.Audio).Where(f => RecordingFiles.ParseSwap(f) is not null).ToArray();

    string Swap(long id, string stamp, string kind) => Path.Combine(paths.Audio, RecordingFiles.SwapName(id, "wav", stamp, kind));

    static byte[] Read(string path) => File.ReadAllBytes(path);

    /// <summary>檔案放不進這個位置（那裡有一個同名的資料夾）：同被別的程式開著，搬不過去</summary>
    sealed class Blocked : IDisposable
    {
        readonly string path;
        public Blocked(string path) => Directory.CreateDirectory(this.path = path);
        public void Dispose() => Directory.Delete(path);
    }

    /// <summary>只有這個檔刪不掉、搬不動，旁邊的檔案照常：Windows 是被別的程式開著，Mac 用「已鎖定」的標記</summary>
    sealed class Pinned : IDisposable
    {
        readonly FileStream? file;
        readonly string path;

        public Pinned(string path)
        {
            this.path = path;
            if (OperatingSystem.IsWindows()) file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            else Flag("uchg");
        }

        void Flag(string flag)
        {
            using var chflags = System.Diagnostics.Process.Start("/usr/bin/chflags", [flag, path]);
            chflags.WaitForExit();
            Assert.Equal(0, chflags.ExitCode);
        }

        public void Dispose()
        {
            file?.Dispose();
            if (!OperatingSystem.IsWindows()) Flag("nouchg");
        }
    }

    /// <summary>編輯停在每一步（第一次編輯、再編輯一次）：下次打開時逐字稿和錄音是同一份，編輯前的錄音都在、還原得回來</summary>
    [Theory]
    [InlineData("新的放進來了", false)]
    [InlineData("新的放進來了", true)]
    [InlineData("現在的移開了", false)]
    [InlineData("現在的移開了", true)]
    [InlineData("資料庫改了", false)]
    [InlineData("資料庫改了", true)]
    [InlineData("新的放好了", false)]
    [InlineData("新的放好了", true)]
    public async Task EditStoppedHalfway(string stop, bool again)
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var (before, original) = (Snapshot(id), Read(Current(id)));
        if (again) await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        var last = Read(Current(id));
        var stamp = RecordingFiles.Stamp(db.EditRecord(id));
        Assert.Equal(again, stamp != RecordingFiles.Never);
        var recorded = stop is "資料庫改了" or "新的放好了";
        if (recorded) await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 1, 40)]), null);
        else File.WriteAllText(Swap(id, stamp, RecordingFiles.Edited), "這次編輯的，沒有記進資料庫");
        var (now, current) = (Snapshot(id), Read(Current(id)));
        if (stop == "現在的移開了") File.Move(Current(id), Swap(id, stamp, RecordingFiles.Aside));
        if (stop == "資料庫改了") File.Move(Current(id), Swap(id, stamp, RecordingFiles.Edited));
        if (recorded)
        {
            if (again) File.WriteAllBytes(Swap(id, stamp, RecordingFiles.Aside), last);
            else File.Move(Kept(id), Swap(id, stamp, RecordingFiles.Aside));
        }

        Assert.Equal(stop is "現在的移開了" or "資料庫改了", controller.AudioUnsettled(id));
        controller.RecoverEditedAudio();
        controller.PurgeExpiredEdits();
        Assert.False(controller.AudioUnsettled(id));
        Assert.Empty(Swaps());
        Assert.Equal(now, Snapshot(id));
        Assert.Equal(current, Read(Current(id)));

        if (db.EditRecord(id) is not null)
        {
            Assert.Equal(original, Read(Kept(id)));
            await controller.RestoreMeetingEdit(id);
        }
        Assert.Empty(errors);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(original, Read(Current(id)));
        Assert.Equal([Current(id)], Directory.GetFiles(paths.Audio, "*", SearchOption.AllDirectories));
    }

    /// <summary>還原記進資料庫了，編輯過的已經移開、編輯前的還沒搬回來</summary>
    [Fact]
    public async Task RestoreStoppedHalfway()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var (before, original) = (Snapshot(id), Read(Current(id)));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        var stamp = RecordingFiles.Stamp(db.EditRecord(id));
        db.RestoreEdit(id);
        File.Move(Current(id), Swap(id, stamp, RecordingFiles.Aside));

        Assert.True(controller.AudioUnsettled(id));
        controller.RecoverEditedAudio();
        Assert.False(controller.AudioUnsettled(id));
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(original, Read(Current(id)));
        Assert.Empty(Swaps());
        Assert.Empty(Directory.GetFiles(paths.EditsAudio));
    }

    /// <summary>分成兩場，資料庫改了、三個檔都還沒放：前半、後半、編輯前的各自放好；這中間把原本那場永久刪除，分出去的錄音也要在</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SplitStoppedHalfway(bool deleteTheFirstHalf)
    {
        var controller = Controller();
        var id = SeedSplitMeeting();
        var original = Read(Current(id));
        await controller.SplitMeeting(id, db.Segments(id)[4].Id!.Value);
        var created = db.EditRecord(id)!.SplitIds.Single();
        var (head, tail) = (Read(Current(id)), Read(Current(created)));
        File.Move(Current(id), Swap(id, "0", RecordingFiles.Edited));
        File.Move(Current(created), Swap(id, "0", RecordingFiles.SplitOff));
        File.Move(Kept(id), Swap(id, "0", RecordingFiles.Aside));
        Assert.All([id, created], meeting => Assert.True(controller.AudioUnsettled(meeting)));

        if (deleteTheFirstHalf) controller.DeletePermanently(id);
        else controller.RecoverEditedAudio();
        Assert.Equal(tail, Read(Current(created)));
        Assert.Empty(Swaps());
        Assert.False(controller.AudioUnsettled(created));
        if (deleteTheFirstHalf) Assert.Equal([Current(created)], Directory.GetFiles(paths.Audio, "*", SearchOption.AllDirectories));
        else
        {
            Assert.Equal(head, Read(Current(id)));
            Assert.Equal(original, Read(Kept(id)));
        }
        Assert.Empty(errors);
    }

    /// <summary>
    /// 分出去的那場的錄音放不進去：編輯照樣完成、說之後會換好；這段時間兩場都不能編輯、還原（會變成沒有錄音），
    /// 到期也留著編輯前的；放得進去之後，下一次要編輯時就放好、播放器重新載入
    /// </summary>
    [Fact]
    public async Task RecordingThatCannotBePlacedYet()
    {
        var controller = Controller();
        var id = SeedSplitMeeting();
        var original = Read(Current(id));
        var created = id + 1;
        using (new Blocked(Path.Combine(paths.Audio, $"{created}.wav")))
        {
            await controller.SplitMeeting(id, db.Segments(id)[4].Id!.Value);
            Assert.Empty(errors);
            Assert.Equal(created, db.EditRecord(id)!.SplitIds.Single());
            Assert.EndsWith(Later, notices[^1]);
            Assert.Equal([Swap(id, "0", RecordingFiles.SplitOff)], Swaps());
            var now = Snapshot(id);
            foreach (var meeting in new[] { id, created })
            {
                Assert.True(controller.AudioUnsettled(meeting));
                Assert.False(controller.RequestEditMeeting(meeting));
                Assert.Equal(InUse, notices[^1]);
            }
            await controller.RestoreMeetingEdit(id);
            Assert.Equal([$"還原失敗：{InUse}"], errors);
            Assert.Equal(now, Snapshot(id));

            db.AgeEdit(id, 31);
            controller.PurgeExpiredEdits();
            Assert.NotNull(db.EditRecord(id));
            Assert.Equal(original, Read(Kept(id)));
        }
        List<long> replaced = [];
        controller.AudioReplaced += replaced.Add;
        Assert.True(controller.RequestEditMeeting(created));
        Assert.Equal([created], replaced);
        Assert.Equal(89, controller.AudioSeconds(Current(created))!.Value, 0);
        Assert.Empty(Swaps());
        Assert.False(controller.AudioUnsettled(id));
    }

    /// <summary>
    /// 上一次「分成兩場」沒做成，編輯好的後半段又刪不掉（防毒、備份正開著）：先不能再編輯。
    /// 照做的話，它會被當成這一次分出去的，放開之後蓋掉更早分出去那場的錄音
    /// </summary>
    [Fact]
    public async Task LeftoverOfAFailedSplitIsNotTakenForThisEdit()
    {
        var controller = Controller();
        var id = SeedSplitMeeting();
        await controller.SplitMeeting(id, db.Segments(id)[4].Id!.Value);
        var created = db.EditRecord(id)!.SplitIds.Single();
        var (now, second) = (Snapshot(id), Read(Current(created)));
        var leftover = Swap(id, RecordingFiles.Stamp(db.EditRecord(id)), RecordingFiles.SplitOff);
        File.WriteAllText(leftover, "上一次沒做成的後半段");
        using (new Pinned(leftover))
        {
            Assert.False(controller.RequestEditMeeting(id));
            Assert.Equal(InUse, notices[^1]);
            await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 1, 40)]), null);
            Assert.Equal([$"編輯會議失敗：{InUse}"], errors);
            Assert.Equal(now, Snapshot(id));
        }
        controller.RecoverEditedAudio();
        Assert.Equal(second, Read(Current(created)));
        Assert.Empty(Swaps());

        // 放開之後照常編輯，分出去那場的錄音沒有動
        Assert.True(controller.RequestEditMeeting(id));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 1, 40)]), null);
        Assert.Single(errors);
        Assert.Equal(39, db.Meeting(id)!.DurationSeconds);
        Assert.Equal(second, Read(Current(created)));
        Assert.Empty(Swaps());
    }

    /// <summary>
    /// 分出去的那場的錄音還放不上去時，不能永久刪除原本那場（手動、垃圾桶到期、別台刪掉）：照它的編輯紀錄才認得出那份錄音是誰的。
    /// 放得上去之後照樣刪；兩場一起刪的不用等
    /// </summary>
    [Theory]
    [InlineData("永久刪除")]
    [InlineData("兩場一起刪")]
    [InlineData("垃圾桶到期")]
    [InlineData("別台刪掉")]
    public async Task FirstHalfStaysUntilTheSecondHasItsRecording(string how)
    {
        var controller = Controller();
        var id = SeedSplitMeeting();
        var created = id + 1;
        var gone = false;
        void Delete()
        {
            if (how == "永久刪除") controller.DeletePermanently(id);
            if (how == "兩場一起刪") controller.DeletePermanently([id, created]);
            if (how == "別台刪掉") gone = controller.DeleteFromCloudSync(id, "帳號", "雲端的 id");
            if (how != "垃圾桶到期") return;
            db.Write(d => d.Execute("UPDATE meetings SET deleted_at = '2026-01-01T00:00:00Z' WHERE id = ?", id));
            controller.Start();
        }
        using (new Blocked(Path.Combine(paths.Audio, $"{created}.wav")))
        {
            await controller.SplitMeeting(id, db.Segments(id)[4].Id!.Value);
            notices.Clear();
            Delete();
            Assert.Equal(how == "兩場一起刪", db.Meeting(id) is null);
            Assert.False(gone);
            Assert.Equal(how == "永久刪除" ? [InUse] : [], notices);
        }
        if (how == "兩場一起刪")
        {
            controller.RecoverEditedAudio();
            Assert.Null(db.Meeting(created));
            Assert.Empty(Directory.GetFiles(paths.Audio, "*", SearchOption.AllDirectories));
            return;
        }
        controller.RecoverEditedAudio();
        Delete();
        Assert.Null(db.Meeting(id));
        Assert.Equal(how == "別台刪掉", gone);
        Assert.Equal(89, controller.AudioSeconds(Current(created))!.Value, 0);
        Assert.Equal([Current(created)], Directory.GetFiles(paths.Audio, "*", SearchOption.AllDirectories));
        Assert.Empty(errors);
    }

    /// <summary>
    /// 編輯過的 wav 壓縮成 m4a 之後還留在原位（刪掉之前 app 被關掉、被別的程式開著），剛好是編輯前那份要放回去的位置：
    /// 剪掉的很短、會議沒有記長度，看長度分不出是哪一份，還原照樣要換回編輯前的
    /// </summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(10, true)]
    [InlineData(10, false)]
    public async Task RestoreReplacesTheLeftoverRecording(int cut, bool knowsLength)
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        if (!knowsLength) db.Write(d => d.Execute("UPDATE meetings SET duration_seconds = NULL WHERE id = ?", id));
        var (before, original) = (Snapshot(id), Read(Current(id)));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 59 - cut)]), null);
        var wav = Current(id);
        File.WriteAllText(Path.Combine(paths.Audio, $"{id}.m4a"), "編輯過的，壓縮好了");
        db.SetAudioFile(id, $"{id}.m4a");
        var edited = Snapshot(id);

        // 那份被別的程式開著：說原因，什麼都沒動
        using (new Locked(wav)) await controller.RestoreMeetingEdit(id);
        Assert.Equal([$"還原失敗：{InUse}"], errors);
        Assert.Equal(edited, Snapshot(id));
        Assert.Equal(original, Read(Kept(id)));
        Assert.Empty(Swaps());

        await controller.RestoreMeetingEdit(id);
        Assert.Single(errors);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(original, Read(Current(id)));
        Assert.Equal([wav], Directory.GetFiles(paths.Audio, "*", SearchOption.AllDirectories));
    }

    /// <summary>
    /// 編輯前的收不進 audio\edits\（再編輯一次也一樣）：不刪、不換位置，到期也留著；還原先停下來。收得進去之後照樣還原得回來
    /// </summary>
    [Fact]
    public async Task OriginalThatCannotBeKeptYet()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var (before, original) = (Snapshot(id), Read(Current(id)));
        var stuck = Swap(id, RecordingFiles.Never, RecordingFiles.Aside);
        using (new Blocked(Kept(id)))
        {
            await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
            await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 1, 40)]), null);
            Assert.Empty(errors);
            Assert.False(controller.AudioUnsettled(id));   // 現在的錄音是好的：照樣聽、照樣存上雲端
            Assert.Equal(39, controller.AudioSeconds(Current(id))!.Value, 0);
            Assert.Equal(original, Read(stuck));
            db.AgeEdit(id, 31);
            controller.PurgeExpiredEdits();
            Assert.NotNull(db.EditRecord(id));
            Assert.Equal(original, Read(stuck));
            await controller.RestoreMeetingEdit(id);
            Assert.Equal([$"還原失敗：{InUse}"], errors);
        }
        await controller.RestoreMeetingEdit(id);
        Assert.Single(errors);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(original, Read(Current(id)));
        Assert.Empty(Swaps());
        Assert.Empty(Directory.GetFiles(paths.EditsAudio));
    }

    /// <summary>編輯後的錄音不見了（這場、分出去的那場）：編輯前的是唯一的一份，30 天到了也留著，還原得回來；錄音都在才清</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpiryKeepsTheOnlyRecording(bool splitOff)
    {
        var controller = Controller();
        var id = SeedSplitMeeting();
        var original = Read(Current(id));
        await controller.SplitMeeting(id, db.Segments(id)[4].Id!.Value);
        var missing = splitOff ? db.EditRecord(id)!.SplitIds.Single() : id;
        var recording = Read(Current(missing));
        File.Delete(Current(missing));
        db.AgeEdit(id, 31);
        controller.PurgeExpiredEdits();
        Assert.NotNull(db.EditRecord(id));
        Assert.Equal(original, Read(Kept(id)));

        File.WriteAllBytes(Current(missing), recording);
        controller.PurgeExpiredEdits();
        Assert.Null(db.EditRecord(id));
        Assert.False(File.Exists(Kept(id)));
    }

    /// <summary>雲端換錄音時（別台編輯過）編輯前的還在 audio\ 原位（6.4.0 以前編輯時搬不動）：收起來，不能刪；編輯前的收好了的，換掉的才刪</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloudRecordingKeepsTheOriginal(bool leftInPlace)
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var (before, original) = (Snapshot(id), Read(Current(id)));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        if (leftInPlace) File.Move(Kept(id), Current(id), overwrite: true);
        var downloaded = Path.Combine(home.Path, "downloaded");
        File.WriteAllText(downloaded, "別台編輯過的");
        await controller.ReplaceAudioFromCloud(id, downloaded, (name, _) => db.SetAudioFile(id, name));
        Assert.Equal($"{id}.m4a", db.Meeting(id)!.AudioFile);
        Assert.Equal("別台編輯過的", File.ReadAllText(Current(id)));
        Assert.Equal(original, Read(Kept(id)));
        Assert.Equal([Current(id)], Directory.GetFiles(paths.Audio));

        await controller.RestoreMeetingEdit(id);
        Assert.Empty(errors);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(original, Read(Current(id)));
    }

    /// <summary>每次編輯記的時間都往後（同一秒連續編輯也是）：靠它認這次編輯記進資料庫了沒</summary>
    [Fact]
    public void EveryEditHasItsOwnStamp()
    {
        var id = SeedTrimMeeting();
        List<string> stamps = [RecordingFiles.Stamp(null)];
        for (var end = 50; end > 44; end--)
        {
            db.ApplyEdit(id, new EditPlan([new(id, 0, end)]), null, "", "wav");
            stamps.Add(RecordingFiles.Stamp(db.EditRecord(id)));
        }
        Assert.Equal(stamps.Distinct().Count(), stamps.Count);
        Assert.Equal(stamps.Skip(1).Order(StringComparer.Ordinal), stamps.Skip(1));
        db.RestoreEdit(id);
        Assert.Equal(RecordingFiles.Never, RecordingFiles.Stamp(db.EditRecord(id)));
    }

    /// <summary>合併時，合併進來的那場也算正在編輯：不能重新轉錄，雲端、公司規定也不會在這時換掉它的錄音</summary>
    [Fact]
    public async Task MergedMeetingIsBusyWhileApplying()
    {
        var controller = Controller();
        var (id, other, unrelated) = (SeedTrimMeeting(), SeedTrimMeeting(), SeedTrimMeeting());
        bool[]? busy = null;
        controller.ReleasingAudio += _ =>
        {
            busy = [.. new[] { id, other, unrelated }.Select(controller.IsApplyingEdit)];
            controller.Retranscribe(other);
        };
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 50), new(other, 0, 50)]), null);
        Assert.Empty(errors);
        Assert.Equal([true, true, false], busy);
        Assert.False(db.HasActiveJobs(other));
        Assert.All([id, other, unrelated], meeting => Assert.False(controller.IsApplyingEdit(meeting)));
    }

    /// <summary>
    /// 公司規定刪錄音（R142.2）：編輯前的、壓縮前沒刪掉的 wav 一起刪；有一份刪不掉就先不記成沒有錄音，下一輪再刪，不會留下沒人記得的檔。
    /// 正在編輯、播放的先不動
    /// </summary>
    [Fact]
    public async Task CompanyRetentionRemovesEveryCopy()
    {
        var controller = Controller();
        var (edited, cleared, recent, playing) = (SeedTrimMeeting(), SeedTrimMeeting(), SeedTrimMeeting(), SeedTrimMeeting());
        await controller.ApplyMeetingEdit(edited, new EditPlan([new(edited, 2, 50)]), null);
        // 錄音清掉了、壓縮前的 wav 還在（6.4.1 以前壓縮完刪不掉）
        db.ClearAudio(cleared);
        db.Write(d => d.Execute("UPDATE meetings SET meeting_date = '2026-12-20' WHERE id = ?", recent));
        controller.AudioInUse = id => id == playing;
        List<long> released = [], replaced = [];
        controller.ReleasingAudio += released.Add;
        controller.AudioReplaced += replaced.Add;
        var now = new DateTimeOffset(new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Local));
        var policy = new DeviceRetention(30, null);

        using (new Locked(Kept(edited))) Assert.Equal([cleared], controller.ApplyDeviceRetention(policy, now)!.AudioRemoved);
        Assert.False(File.Exists(Path.Combine(paths.Audio, $"{cleared}.wav")));
        Assert.True(File.Exists(Kept(edited)));
        Assert.NotNull(db.EditRecord(edited));
        Assert.NotEqual("", db.Meeting(edited)!.AudioFile);

        Assert.Equal([edited], controller.ApplyDeviceRetention(policy, now)!.AudioRemoved);
        Assert.Null(db.EditRecord(edited));
        Assert.Equal("", db.Meeting(edited)!.AudioFile);
        Assert.Equal(new[] { recent, playing }.Select(id => $"{id}.wav").Order(),
            Directory.GetFiles(paths.Audio, "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!).Order());
        Assert.Equal(new[] { edited, cleared, edited }.Order(), released.Order());
        Assert.Equal(released, replaced);

        controller.AudioInUse = null;
        Assert.Equal([playing], controller.ApplyDeviceRetention(policy, now)!.AudioRemoved);
        Assert.Empty(controller.ApplyDeviceRetention(policy, now)!.AudioRemoved);
    }

    /// <summary>還沒錄完的會議：錄音檔可能剛搬進 audio\、還沒記進資料庫，公司規定不動它</summary>
    [Fact]
    public void CompanyRetentionLeavesUnfinishedRecordings()
    {
        var controller = Controller();
        var id = db.InsertMeeting(new Meeting { Title = "錄音中", MeetingDate = "2025-01-01", Source = "recording" }, null).Id!.Value;
        var file = Path.Combine(paths.Audio, $"{id}.wav");
        File.WriteAllText(file, "剛錄好的");
        Assert.Empty(controller.ApplyDeviceRetention(new DeviceRetention(30, 365), DateTimeOffset.Now)!.AudioRemoved);
        Assert.True(File.Exists(file));
        Assert.Null(db.Meeting(id)!.DeletedAt);
    }
}
