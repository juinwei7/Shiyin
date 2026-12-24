using Shiyin.IO;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 編輯會議、還原換錄音檔（R107.13、design-windows §11.40）：移得開才改資料庫，移不開就什麼都沒改；
/// 不管停在哪一步，原始錄音都留著、下次放回對的地方
/// </summary>
public sealed partial class MeetingEditTests
{
    const string InUse = "錄音檔正在使用中，等一下再試一次";

    string Current(long id) => paths.AudioPath(db.Meeting(id)!);
    string Aside(long id) => Current(id) + ".editing";
    string Kept(long id) => Path.Combine(paths.EditsAudio, $"{id}.wav");
    string[] Leftovers() => Directory.GetFiles(paths.Audio, "*.editing");

    /// <summary>這個檔搬不動、刪不掉：Windows 是被別的程式開著（File.OpenRead 的共用方式），其他系統用唯讀的資料夾</summary>
    sealed class Locked : IDisposable
    {
        readonly FileStream? file;
        readonly string folder;

        public Locked(string path)
        {
            folder = Path.GetDirectoryName(path)!;
            if (OperatingSystem.IsWindows()) file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            else File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose()
        {
            file?.Dispose();
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>錄音被別的程式開著：說原因、停下來，逐字稿和錄音都是原本的；放開之後照樣編輯、還原</summary>
    [Fact]
    public async Task RecordingInUseChangesNothing()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var (before, original) = (Snapshot(id), File.ReadAllBytes(Current(id)));
        List<long> released = [], replaced = [];
        controller.ReleasingAudio += released.Add;
        controller.AudioReplaced += replaced.Add;

        // 第一次編輯
        using (new Locked(Current(id))) await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        Assert.Equal([$"編輯會議失敗：{InUse}"], errors);
        Assert.Equal(before, Snapshot(id));
        Assert.Null(db.EditRecord(id));
        Assert.Equal(original, File.ReadAllBytes(Current(id)));
        Assert.Null(controller.ApplyingEdit);
        // 播放器先放掉了錄音：沒換成也要重新載入
        Assert.Equal([id], released);
        Assert.Equal([id], replaced);

        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        var (once, first) = (Snapshot(id), File.ReadAllBytes(Current(id)));
        Assert.Equal(48, db.Meeting(id)!.DurationSeconds);
        Assert.Equal(original, File.ReadAllBytes(Kept(id)));

        // 再編輯一次、還原：停在第一次編輯後的樣子，編輯前的錄音還在
        using (new Locked(Current(id))) await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 1, 40)]), null);
        using (new Locked(Current(id))) await controller.RestoreMeetingEdit(id);
        Assert.Equal([$"編輯會議失敗：{InUse}", $"還原失敗：{InUse}"], errors[1..]);
        Assert.Equal(once, Snapshot(id));
        Assert.NotNull(db.EditRecord(id));
        Assert.Equal(first, File.ReadAllBytes(Current(id)));
        Assert.Equal(original, File.ReadAllBytes(Kept(id)));
        Assert.Empty(Leftovers());

        await controller.RestoreMeetingEdit(id);
        Assert.Equal(3, errors.Count);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(original, File.ReadAllBytes(Current(id)));
        Assert.Empty(Directory.GetFiles(paths.EditsAudio));
        Assert.Empty(Leftovers());
    }

    /// <summary>編輯換到一半停下來（app 被關掉、搬檔失敗），每一步各停一次：原始錄音都在，還原得回來</summary>
    [Theory]
    [InlineData("移開了，資料庫還沒改")]
    [InlineData("資料庫改了，新的還沒放好")]
    [InlineData("新的放好了，原本的還沒收起來")]
    [InlineData("第二次：移開了，資料庫還沒改")]
    [InlineData("第二次：換好了，舊的還沒刪")]
    public async Task InterruptedEditKeepsTheOriginal(string stop)
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var (before, original) = (Snapshot(id), File.ReadAllBytes(Current(id)));
        if (stop != "移開了，資料庫還沒改") await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        var (now, edited) = (Snapshot(id), File.ReadAllBytes(Current(id)));
        switch (stop)
        {
            case "移開了，資料庫還沒改" or "第二次：移開了，資料庫還沒改":
                File.Move(Current(id), Aside(id));
                break;
            case "資料庫改了，新的還沒放好":
                File.Delete(Current(id));
                File.Move(Kept(id), Aside(id));
                break;
            case "新的放好了，原本的還沒收起來":
                File.Move(Kept(id), Aside(id));
                break;
            default:
                File.WriteAllText(Aside(id), "第一次編輯的");
                break;
        }

        // 跟啟動時同樣的順序
        controller.RecoverEditedAudio();
        controller.PurgeExpiredEdits();
        Assert.Empty(Leftovers());
        Assert.Equal(now, Snapshot(id));
        // 新的錄音不見了：先放回原本的，總比沒有錄音好
        Assert.Equal(stop == "資料庫改了，新的還沒放好" ? original : edited, File.ReadAllBytes(Current(id)));

        if (db.EditRecord(id) is not null) await controller.RestoreMeetingEdit(id);
        Assert.Empty(errors);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(original, File.ReadAllBytes(Current(id)));
        Assert.Empty(Leftovers());
    }

    /// <summary>還原換到一半停下來：逐字稿已經是編輯前的，錄音也要是編輯前的那份</summary>
    [Theory]
    [InlineData("移開了，資料庫還沒改")]
    [InlineData("資料庫改了，編輯前的還沒搬回來")]
    [InlineData("搬回來了，編輯過的還沒刪")]
    [InlineData("6.4.0：編輯過的刪不掉就停住")]
    public async Task InterruptedRestoreKeepsTheOriginal(string stop)
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var (before, original) = (Snapshot(id), File.ReadAllBytes(Current(id)));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        var edited = File.ReadAllBytes(Current(id));
        if (stop != "移開了，資料庫還沒改") db.RestoreEdit(id);
        if (stop != "6.4.0：編輯過的刪不掉就停住") File.Move(Current(id), Aside(id));
        if (stop == "搬回來了，編輯過的還沒刪") File.Move(Kept(id), Current(id));

        controller.RecoverEditedAudio();
        controller.PurgeExpiredEdits();
        Assert.Empty(Leftovers());
        if (stop == "移開了，資料庫還沒改")
        {
            Assert.Equal(edited, File.ReadAllBytes(Current(id)));
            await controller.RestoreMeetingEdit(id);
        }
        Assert.Empty(errors);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(original, File.ReadAllBytes(Current(id)));
        Assert.Empty(Directory.GetFiles(paths.EditsAudio));
    }

    /// <summary>
    /// 6.4.0 以前先改資料庫再搬檔，搬不動時逐字稿剪了、錄音還是原本那份：再編輯一次、直接還原都不能把它刪掉。
    /// 合併過的錄音副檔名會變（wav → m4a），資料庫記的那個檔不存在
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task OriginalLeftInPlaceSurvives(bool editAgain, bool renamed)
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var (before, original, path) = (Snapshot(id), File.ReadAllBytes(Current(id)), Current(id));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        File.Move(Kept(id), path, overwrite: true);
        if (renamed) db.Write(d => d.Execute("UPDATE meetings SET audio_file = ? WHERE id = ?", $"{id}.m4a", id));

        if (editAgain) await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 1, 40)]), null);
        await controller.RestoreMeetingEdit(id);
        Assert.Empty(errors);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(Leftovers());
    }

    /// <summary>
    /// 編輯停在一半、原始錄音還在原位，之後重新轉錄壓縮過（wav → m4a，這裡反過來）：副檔名跟紀錄記的不同，再編輯一次也不能把它刪掉。
    /// 收起來之前先改紀錄，停在中間下次接著做完
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalSurvivesAnotherExtension(bool interrupted)
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var (before, original) = (Snapshot(id), File.ReadAllBytes(Current(id)));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        File.Move(Kept(id), Current(id), overwrite: true);
        db.SetEditAudio(id, $"{id}.m4a");
        if (interrupted)
        {
            File.Move(Current(id), Aside(id));
            File.WriteAllText(Current(id), "edited");
            controller.RecoverEditedAudio();
        }
        else await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 1, 40)]), null);
        Assert.Equal(original, File.ReadAllBytes(Kept(id)));
        Assert.Equal($"edits/{id}.wav", db.EditRecord(id)!.AudioFile);
        Assert.Empty(Leftovers());

        await controller.RestoreMeetingEdit(id);
        Assert.Empty(errors);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(original, File.ReadAllBytes(Current(id)));
        Assert.Empty(Directory.GetFiles(paths.EditsAudio));
    }

    /// <summary>編輯前的錄音移開後被別的程式開著、收不起來：這時還原要停下來。只剪掉一秒的長度看起來一樣，不能把編輯過的當成編輯前的</summary>
    [Fact]
    public async Task RestoreWaitsForTheStuckOriginal()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var (before, original) = (Snapshot(id), File.ReadAllBytes(Current(id)));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 58)]), null);
        File.Move(Kept(id), Aside(id));
        var now = Snapshot(id);
        using (new Locked(Aside(id))) await controller.RestoreMeetingEdit(id);
        Assert.Equal([$"還原失敗：{InUse}"], errors);
        Assert.Equal(now, Snapshot(id));

        await controller.RestoreMeetingEdit(id);
        Assert.Single(errors);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(original, File.ReadAllBytes(Current(id)));
        Assert.Empty(Leftovers());
    }

    /// <summary>錄音檔自己刪掉了（編輯前就沒有、編輯後才刪）：沒有錄音可以對，照樣還原逐字稿</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestoreWithoutAnyRecording(bool missingBeforeEdit)
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var before = Snapshot(id);
        if (missingBeforeEdit) File.Delete(Current(id));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        Assert.NotEqual(before, Snapshot(id));
        if (!missingBeforeEdit) foreach (var file in new[] { Current(id), Kept(id) }) File.Delete(file);
        await controller.RestoreMeetingEdit(id);
        Assert.Empty(errors);
        Assert.Equal(before, Snapshot(id));
        Assert.Null(db.EditRecord(id));
    }

    /// <summary>編輯前的錄音真的不見了：說找不到、停下來，現在的逐字稿和錄音留著（原本會把現在的錄音刪掉）</summary>
    [Fact]
    public async Task RestoreWithoutTheOriginalChangesNothing()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        File.Delete(Kept(id));
        var (now, edited) = (Snapshot(id), File.ReadAllBytes(Current(id)));
        await controller.RestoreMeetingEdit(id);
        Assert.Equal(["還原失敗：找不到編輯前的錄音"], errors);
        Assert.Equal(now, Snapshot(id));
        Assert.Equal(edited, File.ReadAllBytes(Current(id)));
        Assert.NotNull(db.EditRecord(id));
    }

    /// <summary>移開的檔：會議永久刪除了才刪，認不出是哪一場的不動；30 天到期的刪不掉就留著紀錄，下次再刪</summary>
    [Fact]
    public async Task LeftoversOfOtherMeetings()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        string gone = Path.Combine(paths.Audio, "999.wav.editing"), unknown = Path.Combine(paths.Audio, "備份.wav.editing");
        File.WriteAllText(gone, "x");
        File.WriteAllText(unknown, "x");
        controller.RecoverEditedAudio();
        Assert.Equal([unknown], Leftovers());

        db.AgeEdit(id, 31);
        using (new Locked(Kept(id))) controller.PurgeExpiredEdits();
        Assert.NotNull(db.EditRecord(id));
        Assert.True(File.Exists(Kept(id)));
        controller.PurgeExpiredEdits();
        Assert.Null(db.EditRecord(id));
        Assert.False(File.Exists(Kept(id)));
    }

    /// <summary>正在套用編輯時不能重新轉錄（同 Mac）：會用舊的錄音跑完，把編輯後的逐字稿蓋回去</summary>
    [Fact]
    public async Task NoRetranscribingWhileAnEditIsApplied()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        bool? asked = true;
        controller.ReleasingAudio += meeting =>
        {
            asked = controller.RetranscribeReplaces(meeting);
            controller.Retranscribe(meeting);
        };
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        Assert.Null(asked);
        Assert.Equal(["這場會議還在處理中，完成後再試一次", "這場會議還在處理中，完成後再試一次"], notices[..2]);
        Assert.False(db.HasActiveJobs(id));
        Assert.True(controller.RetranscribeReplaces(id));
    }

    /// <summary>上傳錄音時檔案照樣能改名、刪除（Windows 上 File.OpenRead 不行），讀到的還是原本那一份</summary>
    [Fact]
    public void SharedReadersDoNotBlockMoves()
    {
        string path = Path.Combine(home.Path, "1.m4a"), aside = path + ".editing";
        File.WriteAllText(path, "original");
        using var reader = new StreamReader(LocalFiles.OpenShared(path));
        File.Move(path, aside);
        File.WriteAllText(path, "edited");
        File.Delete(aside);
        Assert.Equal("original", reader.ReadToEnd());
        Assert.Equal("edited", File.ReadAllText(path));
    }
}
