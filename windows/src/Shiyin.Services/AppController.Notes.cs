using Shiyin.Data;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services.Capture;

namespace Shiyin.Services;

/// <summary>
/// 會議紀錄和逐字稿的內容：整理（R6：重新整理、去掉贅字的逐字稿、依人物整理、改用某一版、再找不確定的地方）、編輯會議紀錄和回答待確認、
/// 改逐字稿的字、逐字稿校正（M§17.4）、編輯中的草稿、筆記、重點、取代、範本
/// </summary>
public sealed partial class AppController
{
    // MARK: 整理（R6）

    public void Resummarize(long id)
    {
        if (!ReadyForAction(id) || Db.Meeting(id) is not { } meeting || NeedsTranscriptFirst(id)) return;
        if (Db.Segments(id).Count == 0 && meeting.UserNotes.Length == 0)
        {
            Notice?.Invoke(L.T("還沒有逐字稿或筆記可以整理"));
            return;
        }
        if (Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"));
            return;
        }
        // 沒登入、沒有 key…：不排，說原因（R45.4、M§34.2）
        if (Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        DocumentsChanged.Remove(id);
        Perform(id, () => Db.Enqueue(id, JobKind.Summarize));
        Runner.Wake();
    }

    /// <summary>
    /// 會議頁「用拾音雲端整理」確認、登入之後（R148.3、M§125.1）：整理工具改成拾音雲端（企業伺服器，同登入公司時整理的那一半），
    /// 整理按下去的那場（登入的時候換到別場也一樣）。只在登入拾音雲端、雲端提供整理時才做，回傳有沒有改；
    /// 之前其他沒整理的會議不自動整理（同 R45.4）
    /// </summary>
    public bool UseCloudSummarizer(long meetingId)
    {
        if (Enterprise is not { IsCloud: true, LlmReady: true }) return false;
        ServerUse.SetSummarizer(Settings, true);
        Runner.Wake();
        Resummarize(meetingId);
        return true;
    }

    /// <summary>「人物」的「產生每個人的重點」（R92、M§66）：只補上這一段，摘要、決議、待辦這些段落不動</summary>
    /// <summary>
    /// 逐字稿「精簡」的「產生精簡版」（R96、M§70）：擋法和訊息同「產生每個人的重點」；在輔助線跑，不發通知。
    /// 已經在產生（排隊或進行中）時不再排
    /// </summary>
    public void GenerateCleanTranscript(long id)
    {
        if (!ReadyForAction(id)) return;
        if (Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"));
            return;
        }
        if (Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        if (Db.HasActiveJob(id, JobKind.Clean)) return;
        Perform(id, () => Db.Enqueue(id, JobKind.Clean));
        Runner.Wake();
    }

    /// <summary>正在產生這場會議的精簡版（Active）和進度（0～1，排隊中、第一批還沒回來是 null）</summary>
    public (bool Active, double? Progress) CleaningProgress(long meetingId)
    {
        if (Runner.Running(JobLane.Assist) is { } running && running.Job.Kind == JobKind.Clean && running.Job.MeetingId == meetingId)
            return (true, running.Progress);
        return (Db.HasActiveJob(meetingId, JobKind.Clean), null);
    }

    public void GeneratePeopleNotes(long id)
    {
        if (!ReadyForAction(id) || NeedsTranscriptFirst(id)) return;
        if (Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"));
            return;
        }
        if (Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        Perform(id, () => Db.Enqueue(id, JobKind.Summarize, JobRunner.Encode(new SummarizePayload(People: true))));
        Runner.Wake();
    }

    /// <summary>「改用這一版」（R115.3、M§89）：那一版變成目前的紀錄，原本的留成一版</summary>
    public void UseNotesVersion(long id, long versionId)
    {
        if (!ReadyForAction(id, editingNotes: true)) return;
        Perform(id, () => { if (Db.UseNotesVersion(id, versionId)) Notice?.Invoke(L.T("已改用這一版，原本的版本留在版本紀錄裡")); });
    }

    /// <summary>「再找不確定的地方」（R114、M§88）：整理工具再找一次要確認的地方，只加待確認，其他段落不動</summary>
    public void FindMoreReview(long id)
    {
        if (!ReadyForAction(id) || NeedsTranscriptFirst(id)) return;
        if (Db.Meeting(id)?.DecodedNotes is null) { Notice?.Invoke(L.T("還沒有會議紀錄，整理完才能再找不確定的地方")); return; }
        if (Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"));
            return;
        }
        if (Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        ReviewFinished.Remove(id);
        Perform(id, () => Db.Enqueue(id, JobKind.Summarize, JobRunner.Encode(new SummarizePayload(Review: true))));
        Runner.Wake();
    }

    public void UndoNotes(long id)
    {
        if (!ReadyForAction(id, editingNotes: true)) return;
        Perform(id, () => { if (!Db.UndoNotes(id)) Notice?.Invoke(L.T("沒有上一版可以復原")); });
    }

    /// <summary>
    /// 編輯器按「完成」或關掉時存檔（R6.6）。編輯期間會議紀錄被別的工作改過的話提醒一下：舊的那一版還在版本紀錄裡。
    /// 回傳 false 是存不進去（空間滿了）
    /// </summary>
    public bool FinishNotesEdit(MeetingNotes draft, MeetingNotes? baseline, long meetingId, bool automatically = false)
    {
        if (MeetingNotes.Same(draft, baseline)) return true;
        var current = Db.Meeting(meetingId)?.DecodedNotes;
        if (!SaveEditedNotes(draft, meetingId)) return false;
        if (baseline is not null && current is not null && !MeetingNotes.Same(current, baseline))
            Notice?.Invoke(L.T("編輯期間會議紀錄有更新，已用你改的版本存檔；按「編輯」旁的「復原上一版」可以找回更新的內容"));
        else if (automatically)
            Notice?.Invoke(L.T("已儲存剛才編輯的會議紀錄"));
        return true;
    }

    /// <summary>
    /// meetingId 要明確給：編輯器關掉時（切到別場會議、錄音停止後自動跳到那場），選的會議可能已經是別場。回傳 false 是存不進去
    /// </summary>
    public bool SaveEditedNotes(MeetingNotes notes, long meetingId) =>
        Db.Meeting(meetingId)?.DecodedNotes is not { } current || MeetingNotes.Same(notes, current)
        || Perform(meetingId, () => Db.SaveNotes(meetingId, notes, null, L.T("手動編輯")));

    /// <summary>回傳是否送出成功；失敗時畫面上的回答要留著</summary>
    public bool SubmitReview(long id, IReadOnlyDictionary<int, string> answers, IReadOnlySet<int> dismissed)
    {
        if (Db.Meeting(id) is not { DecodedNotes: { } notes } meeting) return false;
        // 前一批回答還在依回答修正（M§31.2、GitHub #41）：照樣送，排在後面接著改（每一批是一個工作，開始時讀當下的紀錄）。
        // 原本擋下來只跳一個提示、回答留在原處，看起來送了、AI 卻沒處理。轉錄、整理這些會整份換掉紀錄的工作照舊擋：
        // 還有修正以外的工作在排、在跑時走 ReadyForAction
        var revising = meeting.DeletedAt is null && ApplyingEdit != id && Db.RevisingPayloads(id).Count > 0 && !Db.HasActiveJobs(id, except: JobKind.Revise);
        if (!revising && !ReadyForAction(id)) return false;
        // 回答分三類（M§31.3）：確認（是非題回答「是」、沒填答案）和略過直接從紀錄移除，不送整理工具（R41.4、D103）；
        // 只有要改內容的回答（打字的、「不是」）才送整理工具依回答修正
        var confirmed = new HashSet<int>();
        var dismissedAll = dismissed.ToHashSet();
        var rejected = 0;
        var modified = new List<(int Index, string Text)>();
        foreach (var (index, raw) in answers)
        {
            var text = raw.Trim();
            if (text.Length == 0 || dismissed.Contains(index) || index < 0 || index >= notes.ReviewItems.Count) continue;
            var choice = YesNoAnswer.Parse(text, meeting.MeetingLanguage);
            if (choice is { IsYes: true, Correction.Length: 0 }) confirmed.Add(index);
            else if (choice is { IsYes: false, Correction.Length: 0 })
            {
                dismissedAll.Add(index);   // 「不是」沒填答案：跟略過一樣（R41.4）
                rejected++;
            }
            else modified.Add((index, text));
        }
        dismissed = dismissedAll;
        var answered = modified.OrderBy(a => a.Index)
            .Select(a => new ReviewAnswerJson(notes.ReviewItems[a.Index].Time, notes.ReviewItems[a.Index].Question, a.Text)).ToList();
        if (answered.Count > 0 && NeedsTranscriptFirst(id)) return false;
        if (answered.Count > 0 && Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，沒辦法依回答修正。請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，沒辦法依回答修正。請先到設定改成 Claude、Codex 或 API"));
            return false;
        }
        if (answered.Count > 0 && Settings.SummarizerProblem is { } problem)
        {
            Error?.Invoke(problem.Message);
            return false;
        }
        var skipped = dismissed.Count(i => i >= 0 && i < notes.ReviewItems.Count);
        // 寫不進資料庫時（Perform 已經顯示錯誤）不提示「已確認」、不清掉畫面上的回答
        if (!Perform(id, () =>
        {
            if (confirmed.Count > 0 || dismissed.Count > 0) Db.ResolveReviewItems(id, confirmed, dismissed);
            if (answered.Count > 0) Db.Enqueue(id, JobKind.Revise, JobRunner.Encode(new RevisePayload(answered)));
        })) return false;
        Runner.Wake();
        if (revising && answered.Count > 0) Notice?.Invoke(L.T("前面的回答還在修正，這次的回答排在後面接著改"));
        // 只有確認、略過（不用整理工具）：說清楚做了什麼，不然只看到「都處理完了」會以為 AI 沒處理（GitHub #52，同 Mac）
        if (answered.Count == 0 && ResolvedNotice(confirmed.Count, skipped, rejected) is { } notice) Notice?.Invoke(notice);
        // 題目都處理完時紀錄頂部可以接著再找（R114.5）；還有題目、校稿還沒好時畫面不顯示
        ReviewFinished.Add(id);
        Usage?.Reviewed(answered.Count, confirmed.Count, skipped);   // 匿名統計（R41.7）：只記題數
        return true;
    }

    /// <summary>
    /// 送出的題目都是確認、略過時的提示（同 Mac 的 resolvedNotice）。skipped 含 rejected（「不是」沒填正確答案）：
    /// 有 rejected 時不能說「不用修改」（使用者剛說了不對），照實說沒有修改、為什麼
    /// </summary>
    public static string? ResolvedNotice(int confirmed, int skipped, int rejected = 0) => (confirmed, skipped) switch
    {
        _ when rejected > 0 => L.F("已處理 %lld 題；回答「不是」的 %lld 題沒有填正確答案，會議紀錄沒有修改", (long)(confirmed + skipped), (long)rejected),
        (0, 0) => null,
        (_, 0) => L.F("已確認 %lld 題，會議紀錄不用修改", (long)confirmed),
        (0, _) => L.F("已略過 %lld 題，會議紀錄不用修改", (long)skipped),
        _ => L.F("已確認 %lld 題、略過 %lld 題，會議紀錄不用修改", (long)confirmed, (long)skipped),
    };

    public void UpdateSegment(long meetingId, long segmentId, string text) => Perform(meetingId, () => Db.UpdateSegmentText(segmentId, text));

    // MARK: 逐字稿校正（M§17.4）

    /// <summary>手動檢查可能聽錯的字（「更多 → 重新處理」）</summary>
    public void CheckTranscript(long id)
    {
        if (!ReadyForAction(id)) return;
        if (Db.Segments(id).Count == 0) { Notice?.Invoke(L.T("還沒有逐字稿可以檢查")); return; }
        if (Settings.Provider == LLMProvider.None)
        {
            Error?.Invoke(Settings.NeedsProviderSetup ? L.T("還沒設定整理工具，請先到設定選擇 Claude、Codex 或 API")
                : L.T("整理工具設定為「不整理」，請先到設定改成 Claude、Codex 或 API"));
            return;
        }
        if (Settings.SummarizerProblem is { } problem) { Error?.Invoke(problem.Message); return; }
        Perform(id, () => Db.Enqueue(id, JobKind.Correct));
        Runner.Wake();
    }

    public void AcceptCorrection(long meetingId, long id) =>
        Perform(meetingId, () => { if (!Db.AcceptCorrection(id)) Notice?.Invoke(L.T("這一段已經改過，找不到建議要改的文字")); });

    public void RejectCorrection(long meetingId, long id) => Perform(meetingId, () => Db.RejectCorrections([id]));

    public void RevertCorrection(long meetingId, long id) =>
        Perform(meetingId, () => { if (!Db.RevertCorrection(id)) Notice?.Invoke(L.T("這一段已經改過，沒辦法還原")); });

    /// <summary>同一個詞的每一處一起接受或忽略（M§21.11、R20.2）</summary>
    public void AcceptCorrections(long meetingId, IReadOnlyList<long> ids) => Perform(meetingId, () =>
    {
        var failed = Db.AcceptCorrections(ids);
        if (failed > 0) Notice?.Invoke(L.F("有 %lld 則建議的段落已經改過，沒有套用", failed));
    });

    public void RejectCorrections(long meetingId, IReadOnlyList<long> ids) => Perform(meetingId, () => Db.RejectCorrections(ids));

    public void AcceptAllCorrections(long meetingId) =>
        AcceptCorrections(meetingId, Db.Corrections(meetingId).Where(c => c.Status == "pending" && c.Id is not null).Select(c => c.Id!.Value).ToList());

    public void RejectAllCorrections(long meetingId) =>
        RejectCorrections(meetingId, Db.Corrections(meetingId).Where(c => c.Status == "pending" && c.Id is not null).Select(c => c.Id!.Value).ToList());

    // MARK: 編輯中的草稿（M§21.15、R20.6）

    public Dictionary<string, string> Drafts(long meetingId) => Db.Drafts(meetingId);
    public (string Key, string Text)? LatestDraft(long meetingId, string prefix) => Db.LatestDraft(meetingId, prefix);

    public void SaveDraft(long meetingId, string key, string text)
    {
        try { Db.SetDraft(meetingId, key, text); } catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Error($"save draft failed: {e.SqliteErrorCode}"); }
    }

    public void DeleteDrafts(long meetingId, string prefix)
    {
        try { Db.DeleteDrafts(meetingId, prefix); } catch (Microsoft.Data.Sqlite.SqliteException) { }
    }

    // MARK: 筆記、重點、取代、範本

    /// <summary>筆記編輯器存檔（M§20.4）：只更新筆記，不整份重新讀取。回傳有沒有存進去</summary>
    public bool SaveUserNotes(long id, string text)
    {
        try
        {
            Db.UpdateUserNotes(id, text);
            return true;
        }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Log.Error($"save user notes failed: {e.SqliteErrorCode}");
            return false;
        }
    }

    public void AddBookmark(long meetingId, double time, string label = "") => Perform(meetingId, () => Db.AddBookmark(meetingId, time, label));
    public void DeleteBookmark(long meetingId, long id) => Perform(meetingId, () => Db.DeleteBookmark(id));

    /// <summary>錄音中標記重點（全域快捷鍵、錄音畫面的按鈕）：回傳有沒有標</summary>
    public bool BookmarkRecording()
    {
        if (!Recorder.IsRecording || Recorder.MeetingId is not long id) return false;
        AddBookmark(id, Recorder.Elapsed);
        return true;
    }

    /// <summary>用詞修正按之前的說明（R160.11，字同 Mac 的 ReplaceSheet.previewText）：found 是 AppDatabase.CountOccurrences 的結果</summary>
    public static string ReplacePreviewText(ReplaceResult found, string find) => found switch
    {
        { SegmentsChanged: 0, NotesChanged: false } => L.F("這場會議裡沒有「%@」。", find),
        { SegmentsChanged: > 0, NotesChanged: true } => L.F("找到：逐字稿 %lld 段，會議紀錄也有。", found.SegmentsChanged),
        { SegmentsChanged: > 0 } => L.F("找到：逐字稿 %lld 段。", found.SegmentsChanged),
        _ => L.T("找到：只有會議紀錄裡有。"),
    };

    public ReplaceResult? Replace(long id, string find, string replacement, bool addToGlossary)
    {
        if (find.Length == 0 || find == replacement) return null;
        ReplaceResult? result = null;
        Perform(id, () =>
        {
            result = Db.Replace(id, find, replacement);
            if (addToGlossary) Db.AddTerm(replacement);
        });
        return result;
    }

    public bool SaveTemplate(TemplateRecord template) => Perform(null, () => Db.SaveTemplate(template));
    public void DeleteTemplate(string id) => Perform(null, () => Db.DeleteTemplate(id));
}
