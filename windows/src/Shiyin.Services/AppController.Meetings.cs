using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services.Capture;

namespace Shiyin.Services;

/// <summary>會議操作：改資訊、語言、人數、範本；垃圾桶、還原、永久刪除、照公司的規定清掉舊的；取消工作、先轉錄這場（R122、M§96.2）、重試、重新轉錄、重新辨識說話者</summary>
public sealed partial class AppController
{
    // MARK: 會議操作

    /// <summary>改標題、日期、與會者；沒動過的給 null，照資料庫現在的（編輯會議資訊開著時整理剛好取好標題，R160.5）</summary>
    public void UpdateInfo(long id, string? title = null, string? date = null, string? participants = null)
    {
        // 舊的標題用存的 Title：還沒有標題時畫面上是檔名，第一次取名不是「換掉一個詞」（R163.3）
        var oldTitle = Db.Meeting(id)?.Title;
        var saved = Perform(id, () => Db.UpdateInfo(id, title, date, participants));
        // 改了標題：換掉一個詞、逐字稿還有舊的寫法時建議一起改（R163；重新命名也走這裡）
        if (saved && oldTitle is { Length: > 0 } && title?.Trim() is { Length: > 0 } newTitle && newTitle != oldTitle) OfferTermFix(id, oldTitle, newTitle);
    }

    /// <summary>改會議語言（M§16.3）：之後的轉錄、整理、匯出都用新的語言，已經有的逐字稿和紀錄不會自動重做</summary>
    public void SetMeetingLanguage(long id, MeetingLanguage language)
    {
        if (Db.Meeting(id) is not { } meeting || meeting.MeetingLanguage == language) return;
        if (Recorder.IsRecording && Recorder.MeetingId == id)
        {
            // 錄音中：即時逐字稿也要換語言（跟自動偵測換語言同一條路，會一起更新資料庫）
            Recorder.SwitchLanguage(language, LanguageSource.Manual);
            Notice?.Invoke(L.F("會議語言改成 %@，即時逐字稿也跟著換了", language.Name()));
            return;
        }
        Perform(id, () => Db.SetLanguage(id, language, LanguageSource.Manual));
        Notice?.Invoke(L.F("會議語言改成 %@，要重新轉錄或整理的話，從「更多 → 重新處理」選", language.Name()));
    }

    /// <summary>錄音中選「大約幾個人」（M§26.2）：錄完轉錄時用</summary>
    public void SetMinSpeakers(long id, int? count) => Perform(id, () => Db.SetMinSpeakers(id, count));

    public void SetTemplate(long id, string templateId) => Perform(id, () => Db.SetTemplate(id, templateId));

    public void MoveToTrash(long id) => MoveToTrash([id]);

    /// <summary>
    /// 移到垃圾桶（R9.3）；多選時一起移（R88.2），正在錄音的那場跳過、說明原因。所有入口都不確認，做完提示可以還原（R160.3、D252）
    /// </summary>
    public void MoveToTrash(IReadOnlyList<long> ids)
    {
        long? recording = Recorder.IsRecording ? Recorder.MeetingId : null;
        if (recording is long r && ids.Contains(r))
        {
            // 只有這一場：是「不能做的原因」，底部的提示就好（R160.3，同 Mac 的 noticeMessage）；多選時其他場照樣移，這句要留著讓人注意到
            if (ids.Count == 1) Notice?.Invoke(L.T("這場會議還在錄音，請先停止錄音再移到垃圾桶"));
            else Error?.Invoke(L.T("還在錄音的那場會議沒有移到垃圾桶，請先停止錄音"));
        }
        // 已經在垃圾桶裡就不再處理，不然 30 天的期限會重新計算
        var targets = ids.Where(id => id != recording && Db.Meeting(id) is { DeletedAt: null }).ToList();
        if (targets.Count == 0) return;
        foreach (var id in targets) Runner.Cancel(id);
        Perform(null, () => { foreach (var id in targets) Db.SetTrashed(id, true); });
        Notice?.Invoke(targets.Count == 1 ? L.T("已移到垃圾桶，30 天內都可以還原") : L.F("已把 %lld 場會議移到垃圾桶，30 天內都可以還原", targets.Count));
    }

    public void Restore(long id) => Restore([id]);

    /// <summary>還原（多選時一起，R88）：回到會議列表，選取還原的那幾場</summary>
    public void Restore(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0) return;
        Perform(null, () => { foreach (var id in ids) Db.SetTrashed(id, false); });
        if (ids.Count == 1) Reveal?.Invoke(ids[0]);
        else RevealMany?.Invoke(ids);
    }

    public void DeletePermanently(long id) => DeletePermanently([id]);

    /// <summary>永久刪除（垃圾桶裡的「永久刪除」，多選時一起，R88）；正在錄音的那場不刪</summary>
    public void DeletePermanently(IReadOnlyList<long> ids)
    {
        if (Purge(ids).Count > 0) Notice?.Invoke(AudioBusy().Message);
    }

    /// <summary>永久刪除。回傳這次先不刪的：從它分出去的那場，錄音還放不上去（被別的程式開著，HoldsSplitAudio）</summary>
    List<long> Purge(IReadOnlyList<long> ids)
    {
        var meetings = ids.Select(Db.Meeting).OfType<Meeting>().Where(m => !(Recorder.IsRecording && Recorder.MeetingId == m.Id)).ToList();
        if (meetings.Count == 0) return [];
        foreach (var meeting in meetings)
        {
            Runner.Cancel(meeting.Id!.Value);
            ReleasingAudio?.Invoke(meeting.Id!.Value);
        }
        List<long> held = [];
        Perform(null, () =>
        {
            // 分出去的那場的錄音還沒放好的，照這場的紀錄才認得出來（正在套用編輯時不能動，見 RecoverEditedAudio）
            if (ApplyingEdit is null) RecoverEditedAudio();
            held = meetings.Select(m => m.Id!.Value).Where(id => HoldsSplitAudio(id, ids)).ToList();
            foreach (var meeting in meetings.Where(m => !held.Contains(m.Id!.Value)))
            {
                Db.DeleteMeeting(meeting.Id!.Value);
                DeleteAudio(meeting);
            }
            // 編輯前的錄音（M§81.3）跟著快照刪掉
            PurgeExpiredEdits();
        });
        // 播放器先放掉了錄音：沒刪的重新載入
        held.ForEach(id => AudioReplaced?.Invoke(id));
        return held;
    }

    /// <summary>清空垃圾桶（R88.3）</summary>
    public void EmptyTrash() => DeletePermanently(Db.MeetingRows(trash: true).Select(r => r.Id).ToList());

    void DeleteAudio(Meeting meeting)
    {
        if (Paths.HasAudio(meeting) && !LocalFiles.TryDelete(Paths.AudioPath(meeting))) Log.Error($"delete recording of meeting {meeting.Id} failed");
    }

    /// <summary>垃圾桶滿 30 天的（啟動時）：一場刪不掉不能影響其他場，也不能讓啟動後面的事（復原錄音、工作佇列）沒做</summary>
    void PurgeExpiredTrash()
    {
        foreach (var meeting in Db.ExpiredTrash(30))
        {
            try
            {
                if (HoldsSplitAudio(meeting.Id!.Value)) continue;
                Db.DeleteMeeting(meeting.Id!.Value);
                DeleteAudio(meeting);
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
            {
                Log.Error($"purge trash failed: {e.GetType().Name}");
            }
        }
    }

    /// <summary>照公司規定清掉舊的錄音、會議（R142.2、M§114.3）：錄音中的不動；有變動時重畫</summary>
    public CompanyPolicy.RetentionResult? ApplyDeviceRetention(DeviceRetention? policy, DateTimeOffset now)
    {
        if (policy is null) return null;
        List<long> released = [];
        var result = CompanyPolicy.Apply(Db, Paths, policy, id => Recorder.MeetingId == id || IsApplyingEdit(id) || AudioInUse?.Invoke(id) == true, now, id =>
        {
            released.Add(id);
            ReleasingAudio?.Invoke(id);
        });
        released.ForEach(id => AudioReplaced?.Invoke(id));
        if (result.AudioRemoved.Count > 0 || result.Trashed.Count > 0)
        {
            Log.Info($"device retention: {result.AudioRemoved.Count} audio removed, {result.Trashed.Count} meetings trashed");
            Changed?.Invoke(null);
        }
        return result;
    }

    public void CancelJobs(long id) => Runner.Cancel(id);

    // MARK: 先轉錄這場（R122、M§96.2）

    /// <summary>排隊等轉錄的會議 id，照轉錄的順序（不含正在轉的那場）</summary>
    public List<long> TranscribeQueue() => Db.TranscriptionQueue().Where(j => j.Kind == JobKind.Transcribe).Select(j => j.MeetingId).ToList();

    /// <summary>選到的會議裡排隊等轉錄的那幾場（照隊伍的順序）；它們已經是隊伍最前面那幾場（按了也不會變）時是空的（同 Mac 的 prioritizeTargets）</summary>
    public static List<long> PrioritizeTargets(IReadOnlyList<long> queue, IEnumerable<long> ids)
    {
        var wanted = ids.ToHashSet();
        var targets = queue.Where(wanted.Contains).ToList();
        return queue.Take(targets.Count).ToHashSet().SetEquals(targets) ? [] : targets;
    }

    /// <summary>
    /// 選到的會議排隊中的轉錄排到最前面：目前正在轉的不中斷，轉完接著轉這幾場。
    /// announce：選單來的才提示（會議頁那一條本身會變）
    /// </summary>
    public void PrioritizeTranscription(IReadOnlyList<long> ids, bool announce)
    {
        var targets = PrioritizeTargets(TranscribeQueue(), ids);
        if (targets.Count == 0) return;
        try { Db.PrioritizeTranscription(targets); }
        catch (Microsoft.Data.Sqlite.SqliteException e) { Error?.Invoke(e.Message); return; }
        Changed?.Invoke(null);
        Runner.Wake();
        if (!announce) return;
        Notice?.Invoke(targets.Count == 1 && Db.Meeting(targets[0]) is { } meeting
            ? L.F("「%@」排在下一個轉錄", meeting.DisplayTitle) : L.F("這 %lld 場排到最前面，接著轉錄", targets.Count));
    }

    public void Retry(long id)
    {
        if (Db.LatestJob(id) is not { Status: JobStatus.Failed or JobStatus.Cancelled } job) return;
        // 沒有逐字稿可以整理：先轉錄，轉好會自己整理（R174.1）。在檢查整理工具之前，轉錄用不到它
        if (job.Kind == JobKind.Summarize && MeetingDetail.Load(Db, id) is { } detail && RetryTranscribes(detail)) { Retranscribe(id); return; }
        // 整理工具還沒準備好時重試也一樣會失敗（R46.2）：說原因
        if (job.Kind.UsesSummarizer() && Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        // 要用到錄音的工作、錄音只在雲端（本機只留最近的錄音，R152、M§127）：先下載
        if ((job.Kind is JobKind.Transcribe or JobKind.Compress or JobKind.Rediarize) && CloudAudioProblem([id]) is { } inCloud) { Notice?.Invoke(inCloud); return; }
        // 撤回了從網址匯入的同意（R156.3）：先在「從網址匯入」重新同意、預覽，按「匯入」才重新下載這一場
        if (job.Kind == JobKind.Download && !MediaImport.Consented(Settings) && MediaImport.Payload.Decode(job.Payload) is { } payload)
        {
            DownloadNeedsConsent?.Invoke(id, payload.Url);
            return;
        }
        var again = job.Kind == JobKind.Summarize ? SummarizePayload.Retrying(job.Payload)
            : job.Kind != JobKind.Transcribe ? job.Payload
            : TranscribePayload.Retrying(job.Payload, job.Status == JobStatus.Cancelled, Db.Meeting(id)?.LanguageSource == LanguageSource.Manual.Code());
        Perform(id, () => Db.Enqueue(id, job.Kind, again));
        Runner.Wake();
    }

    /// <summary>比拾音雲端方案的單場上限長而轉錄失敗的會議（R136.7，同 Mac）：重新排，這一次在這台電腦轉</summary>
    public void RetryLocally(long id)
    {
        if (Db.LatestJob(id) is not { Status: JobStatus.Failed, Kind: JobKind.Transcribe } job) return;
        if (CloudAudioProblem([id]) is { } inCloud) { Notice?.Invoke(inCloud); return; }
        Perform(id, () => { var queued = Db.Enqueue(id, JobKind.Transcribe, TranscribePayload.Locally(job.Payload)); if (queued.Id is long jobId) Runner.MarkLocal(jobId); });
        Runner.Wake();
    }

    /// <summary>
    /// 重新轉錄、重新整理、檢查聽錯的字、復原上一版之前再擋一次：選單的停用狀態可能沒有更新，
    /// 不擋的話會在處理中重複排工作（多花整理工具的額度），或替垃圾桶裡的會議跑。
    /// editingNotes：只改會議紀錄的（復原上一版、改用某一版），跟「編輯」一樣看 NotesLocked（同 Mac）
    /// </summary>
    bool ReadyForAction(long id, bool editingNotes = false)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail) return false;
        if (detail.Meeting.DeletedAt is not null) { Notice?.Invoke(L.T("垃圾桶裡的會議要先還原才能操作")); return false; }
        if (Recorder.IsRecording && Recorder.MeetingId == id) { Notice?.Invoke(L.T("這場會議還在錄音")); return false; }
        // 正在套用編輯會議（接錄音要幾秒到幾十秒）也算：這時重新轉錄會用舊的錄音跑完，把編輯後的逐字稿蓋回去（同 Mac）
        if (IsApplyingEdit(id) || (editingNotes ? NotesLocked(detail) : Status(detail).IsActive)) { Notice?.Invoke(L.T("這場會議還在處理中，完成後再試一次")); return false; }
        return true;
    }

    /// <summary>
    /// 只有草稿、還沒有正式逐字稿（轉錄失敗、取消）：整理工具讀的是正式逐字稿，排了只會失敗、把「轉錄失敗」和「重試」蓋掉，
    /// 有筆記時還會只拿筆記整理、換掉草稿（M§21.3，同 Mac）。回傳 true 是已經說明原因、不要排
    /// </summary>
    bool NeedsTranscriptFirst(long id)
    {
        if (Db.Meeting(id) is not { NotesDraft: not 0 } || Db.Segments(id).Count > 0) return false;
        Notice?.Invoke(L.T("還沒有逐字稿，請先完成轉錄"));
        return true;
    }

    /// <summary>
    /// 「重新轉錄…」（選單、升級的提示列）要不要先確認（R160.21、M§140）：會換掉正式逐字稿、不能復原時 true；
    /// 還沒有正式逐字稿（只有即時的、轉錄失敗）、沒有錄音（或還在下載新的）時 false，直接 Retranscribe。現在不能轉是 null（原因已經提示了）
    /// </summary>
    public bool? RetranscribeReplaces(long id)
    {
        if (!ReadyForAction(id)) return null;
        return Db.Meeting(id) is { } meeting && Paths.HasAudio(meeting) && !AudioOutdated(id) && Db.Segments(id).Count > 0;
    }

    public void Retranscribe(long id)
    {
        if (!ReadyForAction(id)) return;
        if (Db.Meeting(id) is not { } meeting || !Paths.HasAudio(meeting) || AudioOutdated(id))
        {
            // 錄音只在雲端（本機只留最近的錄音，R152.3）：先開始下載、說明
            Notice?.Invoke(CloudAudioProblem([id]) ?? L.T("這場會議沒有錄音，沒辦法重新轉錄"));
            return;
        }
        if (StillImporting(meeting)) { Notice?.Invoke(L.T("這場會議還在處理中，完成後再試一次")); return; }
        Perform(id, () => Db.Enqueue(id, JobKind.Transcribe));
        Runner.Wake();
    }

    /// <summary>整場確認語言換了語言的提示（M§138.3、R166.3）按「改回」：用原本的語言重新轉錄，之後不再偵測（算使用者選的，同 Mac 的 revertDetectedLanguage）</summary>
    public void RevertDetectedLanguage(long id)
    {
        if (Db.Meeting(id) is not { DetectedFrom: { } code } meeting || MeetingLanguages.Parse(code) is not { } from || !ReadyForAction(id)) return;
        // 沒有錄音就重新轉錄不了：語言、提示都不動（不然語言改了、逐字稿還是偵測到的語言）
        if (!Paths.HasAudio(meeting) || AudioOutdated(id))
        {
            Notice?.Invoke(CloudAudioProblem([id]) ?? L.T("這場會議沒有錄音，沒辦法重新轉錄"));
            return;
        }
        if (!Perform(id, () => Db.SetLanguage(id, from, LanguageSource.Manual))) return;
        Retranscribe(id);
    }

    /// <summary>收掉那條提示：語言照偵測到的</summary>
    public void DismissDetectedLanguage(long id) => Perform(id, () => Db.ClearDetectedFrom(id));

    /// <summary>「更多 → 重新處理 → 重新辨識說話者…」（M§23.4）：能做的話回傳 true，畫面打開選人數的視窗（R22.4）</summary>
    public bool RequestRediarize(long id)
    {
        if (!ReadyForAction(id)) return false;
        if (RediarizeProblem(id) is { } problem)
        {
            Notice?.Invoke(problem);
            return false;
        }
        return true;
    }

    string? RediarizeProblem(long id)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail) return null;
        if (!Paths.HasAudio(detail.Meeting) || AudioOutdated(id)) return CloudAudioProblem([id]) ?? L.T("這場會議沒有錄音，沒辦法重新辨識說話者");
        if (!detail.Segments.Any(s => s.Kind == "final")) return L.T("還沒有正式逐字稿，轉錄完成後再試一次");
        if (detail.Segments.Any(s => s.Channel is not null)) return L.T("這場會議是分聲道轉錄的，請用「重新轉錄」");
        if (Db.HasActiveJob(id, JobKind.Rediarize)) return L.T("已經在重新辨識說話者了");
        if (!Models.IsInstalled(ModelStore.Model.Diarization))
        {
            Models.AutoStart(ModelStore.Model.Diarization);
            return L.T("說話者辨識的模型還在下載，下載好後再試一次");
        }
        return null;
    }

    /// <summary>選人數的視窗按「開始」：記住人數（R22.3），排重新辨識的工作</summary>
    public void Rediarize(long id, int? minSpeakers)
    {
        Perform(id, () =>
        {
            Db.SetMinSpeakers(id, minSpeakers);
            Db.Enqueue(id, JobKind.Rediarize);
        });
        Runner.Wake();
    }
}
