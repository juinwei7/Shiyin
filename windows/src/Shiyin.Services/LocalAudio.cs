using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>
/// 本機只留最近的錄音（R152、M§127、design-windows §11.75，同 Mac 的 LocalAudio.swift）：雲端紀錄已經有一份的錄音，
/// 超過天數、也這麼久沒用到的，這台就不留；要聽、要用到錄音時再從雲端下載
/// </summary>
public sealed partial class AppController
{
    /// <summary>這場的錄音正在用（編輯會議的畫面開著、正在播）：主視窗回答，這時不移走</summary>
    public Func<long, bool>? AudioInUse { get; set; }

    /// <summary>
    /// 跑一次（跟公司的資料保留同一個計時：啟動後、之後每 6 小時；打開、改短了設定時）。now 是 DEBUG 的 offloadnow 假裝幾天後用的。
    /// 回傳移走了哪幾場
    /// </summary>
    public async Task<List<long>> OffloadLocalAudio(DateTimeOffset? now = null)
    {
        var removed = new List<long>();
        RestoreLeftovers();
        var days = Settings.LocalAudioDays;
        if (days <= 0) return removed;
        try
        {
            foreach (var (meeting, signature) in Db.OffloadCandidates((now ?? DateTimeOffset.Now).AddDays(-days)))
            {
                // 有工作在排或在跑、正在錄、正在套用編輯、編輯畫面開著、正在播的那場不動；
                // 檔案的簽章要跟雲端記的一樣（雲端那份就是這個檔）
                if (meeting.Id is not long id || Db.HasActiveJobs(id) || IsRecordingMeeting(id) || IsApplyingEdit(id) || AudioInUse?.Invoke(id) == true) continue;
                var path = Paths.AudioPath(meeting);
                var aside = path + ".offloading";
                if (CloudRecords.Signature(path) != signature) continue;
                // 播放器開著這個檔時 Windows 動不了：先放掉。錄音檔先改名移開，移不開（被別的程式開著）就不動這場；
                // 資料庫改不成（這之間又改了）就移回來、會議頁重讀。原本先改資料庫再刪、刪不掉只記 log，
                // 留下資料庫沒記的錄音檔（5.7.0 發布前的 code review；Mac 在同一個交易裡刪，刪不掉整筆退回）
                ReleasingAudio?.Invoke(id);
                try { await MoveWithRetry(path, aside); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"local audio move failed: {e.GetType().Name}"); continue; }
                // 資料庫寫不進去（忙、磁碟滿）也要把錄音檔移回來：不然檔案留在 .offloading、資料庫還指著原本的路徑，這場在這台等於沒有錄音
                bool offloaded;
                try { offloaded = Db.SetCloudAudioOffloaded(id, signature); }
                catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Error($"local audio offload failed: {e.SqliteErrorCode}"); offloaded = false; }
                if (!offloaded)
                {
                    RestoreAside(aside, path);
                    Changed?.Invoke(id);
                    continue;
                }
                try { File.Delete(aside); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"local audio delete failed: {e.GetType().Name}"); }
                removed.Add(id);
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Error($"local audio failed: {e.SqliteErrorCode}"); }
        if (removed.Count == 0) return removed;
        Log.Info($"local audio: kept {removed.Count} recordings only in the cloud");
        Cloud?.RefreshCounts();
        Changed?.Invoke(null);
        return removed;
    }

    /// <summary>
    /// 上一次移開之後沒改成資料庫（中途結束了）留下的 .offloading：每一輪開始時先全部移回來。不管這場現在還符不符合移走的條件
    /// （設定關了、有工作、正在用），不然那場在這台一直找不到錄音（code review 2026-12-08）
    /// </summary>
    void RestoreLeftovers()
    {
        if (!Directory.Exists(Paths.Audio)) return;
        foreach (var aside in Directory.EnumerateFiles(Paths.Audio, "*.offloading"))
        {
            var path = aside[..^".offloading".Length];
            if (!File.Exists(path)) RestoreAside(aside, path);
        }
    }

    /// <summary>移開的錄音檔移回原本的位置；移不回來只記 log（下一輪開始時會再試）</summary>
    static void RestoreAside(string aside, string path)
    {
        try { File.Move(aside, path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"local audio restore failed: {e.GetType().Name}"); }
    }

    /// <summary>
    /// 壓縮好了、原本的 wav 卻還在 audio\ 的：啟動時刪掉（6.4.1 以前停在會議頁時刪不掉，之後沒有地方再清；M§6.4）。
    /// 排在 RecoverEditedAudio 後面，編輯停在一半的先放好
    /// </summary>
    public void RemoveLeftoverOriginals()
    {
        if (!Directory.Exists(Paths.Audio)) return;
        foreach (var wav in Directory.EnumerateFiles(Paths.Audio, "*.wav").ToList())
        {
            try { if (IsLeftoverOriginal(wav)) Log.Info(LocalFiles.TryDelete(wav) ? "local audio: removed a leftover original" : "local audio: a leftover original is in use"); }
            catch (Exception e) { Log.Error($"local audio leftover check failed: {e.GetType().Name}"); }   // 一個壞掉的檔案不擋後面的
        }
    }

    /// <summary>
    /// 只認跟壓縮時一樣核對過長度的，或錄音只留在雲端的（本機只留最近的錄音移走了壓好的那份）；公司規定清掉的由 CompanyPolicy 連這些一起刪。
    /// 編輯過的、編輯或還原停在一半的不算：那份可能是唯一的原始錄音（R107.13）；沒有錄音又不知道為什麼的也不算。會議已經永久刪除的，錄音也不該在了
    /// </summary>
    bool IsLeftoverOriginal(string wav)
    {
        if (MeetingOf(wav) is not { } owner || Path.GetFileName(wav) != $"{owner.Id}.wav") return false;
        if (owner.Meeting is not { } meeting) return Db.HadMeeting(owner.Id);
        // 沒開壓縮的每一場都是 wav：先看檔名，後面的要查資料庫、整個資料夾找一遍
        var compressed = meeting.AudioFile == $"{owner.Id}.m4a";
        if (!compressed && (meeting.AudioFile.Length > 0 || !Db.AudioInCloud(owner.Id))) return false;
        if (Db.EditRecord(owner.Id) is not null || IsApplyingEdit(owner.Id) || Db.HasActiveJobs(owner.Id)
            || SwapFiles().Any(f => f.Id == owner.Id) || EditsFiles($"{owner.Id}.*").Count > 0) return false;
        return !compressed || Runner.SameLength(wav, Paths.AudioPath(meeting));
    }

    /// <summary>
    /// 要聽了（會議頁的「下載」、帳號頁的「全部下載」、要用到錄音的動作）：改成等著下載，馬上同步一輪（打開的那場排第一）。
    /// 那個帳號沒登入、雲端紀錄沒打開的不改（改了也下載不到）
    /// </summary>
    public void DownloadCloudAudio(IReadOnlyCollection<long> ids)
    {
        if (Cloud is not { } cloud) return;
        var reachable = ids.Where(id => cloud.Status(id) is not null).ToList();
        if (!Db.RequestCloudAudio(reachable)) return;
        cloud.RefreshCounts();
        Changed?.Invoke(reachable.Count == 1 ? reachable[0] : null);
        _ = Task.Run(cloud.Sync);
    }

    /// <summary>雲端的錄音換過（別台剪過）、這台的還是舊的，新的正在下載：照舊的重新轉錄、辨識說話者，會把剪掉的內容帶回來（M§117.4）</summary>
    public bool AudioOutdated(long id) =>
        Cloud is { Enabled: true, Account: { } account } && Db.CloudMeetingOf(id, account)?.AudioPending == true;

    /// <summary>要用到錄音的動作（編輯會議、重新轉錄、重新辨識說話者、不再同步這場）：錄音只在雲端時先開始下載、回傳要顯示的說明；有錄音是 null</summary>
    public string? CloudAudioProblem(IEnumerable<long> ids)
    {
        var inCloud = ids.Distinct().Where(Db.AudioInCloud).ToList();
        if (inCloud.Count == 0) return null;
        if (!inCloud.All(id => Cloud?.Status(id) is not null)) return LocalAudio.NeedsSignIn;
        DownloadCloudAudio(inCloud);
        return L.T("錄音在雲端，正在下載，好了再試一次");
    }

    /// <summary>雲端紀錄那邊要說的話（「不再同步這場」先下載，R152.6）</summary>
    internal void Announce(string message) => Notice?.Invoke(message);
}

/// <summary>本機只留最近的錄音的文字、估算（畫面和控制器共用）</summary>
public static class LocalAudio
{
    /// <summary>錄音只在雲端、這個帳號沒登入或雲端紀錄沒打開</summary>
    public static string NeedsSignIn => L.T("錄音在雲端，登入同一個帳號、打開同步才能下載");

    /// <summary>錄音只在雲端的會議估計有多大（R152.1）：照長度和聲道算，同雲端的 AAC（單聲道一小時約 14 MB、雙聲道約 29 MB，M§117.3）</summary>
    public static long EstimatedBytes(IEnumerable<(long Id, int Seconds, string Channels)> meetings) =>
        meetings.Sum(m => (long)m.Seconds * (m.Channels == "both" ? 29_000_000 : 14_000_000) / 3600);
}
