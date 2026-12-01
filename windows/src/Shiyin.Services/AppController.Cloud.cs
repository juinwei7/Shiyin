using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>雲端紀錄（R144、M§117）要用到的會議操作：打包內容、套用別台的版本、換錄音、同步刪除；同步本身在 CloudRecords</summary>
public sealed partial class AppController
{
    /// <summary>雲端紀錄的同步（登入、開關、畫面讀它的狀態）；AppHost 建好後設</summary>
    public CloudRecords? Cloud { get; set; }

    /// <summary>雲端的變更套用完：畫面重讀（同 Mac 的 model.reload()）</summary>
    public void CloudChanged(long? meetingId = null) => Changed?.Invoke(meetingId);

    public bool IsRecordingMeeting(long id) => Recorder.IsRecording && Recorder.MeetingId == id;

    /// <summary>內容封包（不帶錄音，M§117.3）</summary>
    public void ExportCloudContent(long id, string destination) =>
        MeetingPackage.Export(Bundle(id), destination, Paths, appVersion, includeAudio: false);

    /// <summary>別台新增的那場：匯入成新的一場；inTransaction 在同一個交易的最後叫（記資料夾、垃圾桶、雲端的版本）</summary>
    public Meeting ImportCloudContent(string file, long? folder, Action<long>? inTransaction = null) =>
        MeetingPackage.Import(file, Db, Paths, folder, folderFromPackage: false, inTransaction: inTransaction);

    /// <summary>別台改過的那場：套用到這台的（錄音另外下載）；also 在同一個交易的最後叫</summary>
    public void ApplyCloudContent(string file, long id, Action? also = null) => MeetingPackage.Apply(file, id, Db, Paths, also);

    /// <summary>別台刪掉的那場：這台也永久刪除（不用再通知雲端）</summary>
    public void DeleteFromCloudSync(long id, string account, string cloudId)
    {
        DeletePermanently(id);
        Db.RemoveCloudDelete(account, cloudId);
    }

    /// <summary>「兩份都留」：這台的版本另存成新的一場（標題加「（這台電腦的版本）」）</summary>
    public long DuplicateForCloud(long id)
    {
        var bundle = Bundle(id);
        var file = Path.Combine(Path.GetTempPath(), $"shiyin-copy-{Guid.NewGuid()}.shiyin");
        try
        {
            MeetingPackage.Export(bundle, file, Paths, appVersion);
            var copy = MeetingPackage.Import(file, Db, Paths, bundle.Meeting.FolderId);
            copy.Title = L.F("%@（這台電腦的版本）", bundle.Meeting.DisplayTitle);
            copy.TitleLocked = true;
            Db.UpdateMeeting(copy);
            return copy.Id!.Value;
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    /// <summary>
    /// 雲端紀錄要傳的錄音（M§117.3、design-windows §11.72）：m4a 直接傳；WAV 用錄完壓縮的同一個壓縮器；其他格式（匯入的 mp3、影片）
    /// 用編輯錄音的 Media Foundation 轉成 m4a。回傳要傳的檔（directory 裡的暫存或原檔），轉不了是 null
    /// </summary>
    public async Task<string?> CloudAudioFile(Meeting meeting, IAudioCompressor compressor, string directory, CancellationToken cancel)
    {
        var path = Paths.AudioPath(meeting);
        switch (Importer.Extension(meeting.AudioFile))
        {
            case "m4a": return path;
            case "wav":
                var output = Path.Combine(directory, "audio.m4a");
                await compressor.Compress(path, output, cancel);
                return output;
            default:
                double seconds;
                using (var reader = AudioEditor.Open(path)) seconds = reader.Seconds;
                var id = meeting.Id!.Value;
                var composed = await AudioEditor.Compose(new EditPlan([new EditPlan.Piece(id, 0, seconds)]), new Dictionary<long, string> { [id] = path }, directory, cancel);
                return composed is not null && Importer.Extension(composed) == "m4a" ? composed : null;
        }
    }

    /// <summary>錄音檔有幾個聲道（1 或 2；讀不出來當 1）</summary>
    public int AudioChannels(string path)
    {
        try
        {
            using var reader = AudioEditor.Open(path);
            return Math.Clamp(reader.Channels, 1, 2);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return 1; }
    }

    /// <summary>雲端的錄音下載好了：換成這場的錄音檔（&lt;id&gt;.m4a），播放器先放開舊檔</summary>
    public async Task ReplaceAudioFromCloud(long id, string downloaded)
    {
        if (Db.Meeting(id) is not { } meeting) return;
        ReleasingAudio?.Invoke(id);
        var target = Path.Combine(Paths.Audio, $"{id}.m4a");
        Paths.EnsureDirectories();
        if (Paths.HasAudio(meeting) && Paths.AudioPath(meeting) != target) await DeleteWithRetry(Paths.AudioPath(meeting));
        if (File.Exists(target)) await DeleteWithRetry(target);
        await MoveWithRetry(downloaded, target);
        Db.SetAudioFile(id, $"{id}.m4a");
        AudioReplaced?.Invoke(id);
    }
}
