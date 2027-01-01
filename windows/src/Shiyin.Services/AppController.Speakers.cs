using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Text;

namespace Shiyin.Services;

/// <summary>說話者的修正（M§24、R23）：刪一句、分成兩場、合併說話者、改這句是誰說的、拆成兩句、復原、改名、聲紋對錯了、猜到的名字</summary>
public sealed partial class AppController
{
    // MARK: 說話者的修正（M§24、R23）

    /// <summary>轉錄或重新辨識說話者時不能改：完成時會整份寫回段落的說話者</summary>
    string? SpeakerEditProblem(long id, MeetingDetail detail, bool transcript = false)
    {
        if (detail.Meeting.DeletedAt is not null) return L.T("垃圾桶裡的會議要先還原才能操作");
        if (Status(detail).IsActive || Db.HasActiveJob(id, JobKind.Rediarize))
            return transcript ? L.T("正在處理這場會議，完成後才能修改逐字稿") : L.T("正在處理這場會議，完成後才能改說話者");
        return null;
    }

    /// <summary>「刪除這句」（R89、M§63）：不用確認，跟說話者的調整共用「復原」（D171）。回傳有沒有刪</summary>
    public bool DeleteSegment(long id, long segmentId)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail || detail.Segments.FirstOrDefault(s => s.Id == segmentId) is not { } segment) return false;
        if (SpeakerEditProblem(id, detail, transcript: true) is { } problem) { Notice?.Invoke(problem); return false; }
        // 復原的說明：前 12 個字（Swift 的字形叢集）
        var preview = SwiftText.Count(segment.Text) > 12 ? SwiftText.Prefix(segment.Text, 12) + "…" : segment.Text;
        var deleted = false;
        Perform(id, () =>
        {
            deleted = Db.DeleteSegment(id, segmentId, L.F("刪除一句「%@」", preview));
            // 刪光了：「復原」就在畫面上，沒有句子可以按右鍵
            if (deleted && detail.Segments.Count != 1) Notice?.Invoke(L.T("已刪除這句。要復原的話，在逐字稿按右鍵選「復原」。"));
        });
        return deleted;
    }

    /// <summary>刪除選起來的句子（R182、M§151）：不用確認，跟說話者的調整共用「復原」。回傳有沒有刪（不能改的時候選取留著）</summary>
    public bool DeleteSegments(long id, IReadOnlyList<long> ids)
    {
        if (ids.Count == 1) return DeleteSegment(id, ids[0]);
        if (ids.Count == 0 || MeetingDetail.Load(Db, id) is not { } detail) return false;
        if (SpeakerEditProblem(id, detail, transcript: true) is { } problem) { Notice?.Invoke(problem); return false; }
        var deleted = 0;
        Perform(id, () =>
        {
            deleted = Db.DeleteSegments(id, ids, L.F("刪除 %lld 句", ids.Count));
            if (deleted > 0 && detail.Segments.Count != deleted) Notice?.Invoke(L.F("已刪除 %lld 句。要復原的話，在逐字稿按右鍵選「復原」。", deleted));
        });
        return deleted > 0;
    }

    /// <summary>「刪除「X」說的所有句子…」打開確認前（R171.6）：正在處理、在垃圾桶裡就提示、回傳 false（同 Mac 先看 speakerEditProblem 再問）</summary>
    public bool CanDeleteSpeakerSegments(long id)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail) return false;
        if (SpeakerEditProblem(id, detail, transcript: true) is not { } problem) return true;
        Notice?.Invoke(problem);
        return false;
    }

    /// <summary>
    /// 「刪除「X」說的所有句子…」確認之後（R171、M§144）：句數照目前的逐字稿，跟確認、復原的說明一致；跟說話者的修正共用「復原」。
    /// expecting：確認時的名字，這個編號現在不是那一位（確認開著時被合併、重新編號）就不刪（同 Mac）
    /// </summary>
    public void DeleteSpeakerSegments(long id, int idx, string? expecting = null)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail || !detail.Speakers.TryGetValue(idx, out var name)) return;
        if (expecting is not null && expecting != name) return;
        if (SpeakerEditProblem(id, detail, transcript: true) is { } problem) { Notice?.Invoke(problem); return; }
        var count = detail.LineCount(idx);
        if (count == 0) return;
        Perform(id, () =>
        {
            if (Db.DeleteSpeakerSegments(id, idx, L.F("刪除「%@」的 %lld 句", name, count)) > 0)
                Notice?.Invoke(L.F("已刪除「%@」的 %lld 句。會議紀錄沒有改，要的話按「重新整理」。", name, count));
        });
    }

    /// <summary>
    /// 從某一句分成兩場（R90、M§64）：走編輯會議的套用（整場保留、在這句切開，M§81.6），所以一樣能還原（D180）。
    /// 片段是整場（會議長度、錄音長度、最後一句的結尾取大的）、切點是那一句的開始（四捨五入到 0.01 秒）。選取留在原本那場
    /// </summary>
    public async Task SplitMeeting(long id, long segmentId)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail || detail.Segments.FirstOrDefault(s => s.Id == segmentId) is not { } segment) return;
        var cut = Math.Round(segment.Start * 100, MidpointRounding.AwayFromZero) / 100;
        if (cut <= 0) return;
        var meeting = detail.Meeting;
        var audio = Paths.HasAudio(meeting) ? AudioSeconds(Paths.AudioPath(meeting)) ?? 0 : 0;
        var end = new[] { meeting.DurationSeconds ?? 0, audio, Db.Segments(id).Select(s => s.End).DefaultIfEmpty(0).Max(),
            Db.Segments(id, "live").Select(s => s.End).DefaultIfEmpty(0).Max() }.Max();
        await ApplyMeetingEdit(id, new EditPlan([new EditPlan.Piece(id, 0, end)]), cut);
    }

    /// <summary>搬檔案、取代舊的；播放器剛放掉的檔案可能還被系統開著一下子：遇到 IOException 每 0.2 秒重試，最多 2 秒</summary>
    static async Task MoveWithRetry(string source, string destination)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && attempt < 10) { await Task.Delay(200); }
        }
    }

    /// <summary>「合併到…」（R23.1）：from 說的話全部算 into 的；會議紀錄裡的名字跟著換</summary>
    public void MergeSpeaker(long id, int from, int into)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail) return;
        if (SpeakerEditProblem(id, detail) is { } problem) { Notice?.Invoke(problem); return; }
        var fromName = detail.SpeakerName(from)!;
        var intoName = detail.SpeakerName(into)!;
        var source = detail.SpeakerSources.GetValueOrDefault(into);
        // 「不要用這段聲音認他」照舊（R130.1）
        var learn = Db.Speakers(id).FirstOrDefault(s => s.Idx == into)?.LearnVoice ?? true;
        Perform(id, () =>
        {
            if (Db.MergeSpeakers(id, from, into, L.F("把「%@」合併到「%@」", fromName, intoName)) is null) return;
            // 使用者取的名字：用合併後的聲紋重新學（自動帶入的名字不學，M§21.4）
            if (Settings.Voiceprints && source is "manual" or "suggestion") Db.LearnVoiceprint(id, into, intoName, source, learn);
            Notice?.Invoke(L.F("已把「%@」合併到「%@」。要復原的話，點說話者的名字選「復原」。", fromName, intoName));
        });
    }

    /// <summary>「這句是誰說的」（R23.2）：to 是 null 時新增一位說話者。回傳有沒有改（不能改的時候選取留著，R182）</summary>
    public bool ReassignSegments(long id, IReadOnlyList<long> ids, int? to)
    {
        if (ids.Count == 0 || MeetingDetail.Load(Db, id) is not { } detail) return false;
        if (SpeakerEditProblem(id, detail) is { } problem) { Notice?.Invoke(problem); return false; }
        var target = to is int t ? detail.SpeakerName(t)! : L.T("新的說話者");
        var label = ids.Count == 1 ? L.F("把一句改成「%@」說的", target) : L.F("把 %lld 句改成「%@」說的", ids.Count, target);
        return Perform(id, () => Db.ReassignSegments(id, ids, to, label));
    }

    /// <summary>「拆成兩句…」（R70、M§46）：at 是 UTF-16 的位置，to 是後半句的說話者（null 是新的說話者）；headTo 是前半句換成誰說的（R70.9），不給照舊。
    /// seen 是選位置時看到的字：之後改過（校正、全部取代）、這一句不在了就不拆，不然會拆在別的地方</summary>
    public void SplitSegment(long id, long segmentId, int at, int? to, AppDatabase.HeadSpeaker? headTo = null, string? seen = null)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail) return;
        if (SpeakerEditProblem(id, detail) is { } problem) { Notice?.Invoke(problem); return; }
        if (detail.Segments.FirstOrDefault(s => s.Id == segmentId) is not { } segment || (seen is not null && segment.Text != seen))
        {
            Notice?.Invoke(L.T("這一句已經改過，沒有拆開"));
            return;
        }
        string Name(int? idx) => idx is int t ? detail.SpeakerName(t)! : L.T("新的說話者");
        var label = headTo is { } h ? L.F("把一句拆成兩句（前半句是「%@」、後半句是「%@」說的）", Name(h.Idx), Name(to))
            : L.F("把一句拆成兩句（後半句是「%@」說的）", Name(to));
        Perform(id, () =>
        {
            if (Db.SplitSegment(id, segmentId, at, to, label, headTo) is not null)
                Notice?.Invoke(L.T("已拆成兩句。要復原的話，在逐字稿按右鍵選「復原」。"));
        });
    }

    /// <summary>說話者改名視窗、右鍵選單的「復原：…」（R44.4）：只復原最近一次合併或改句子</summary>
    public void UndoSpeakerEdit(long id)
    {
        if (MeetingDetail.Load(Db, id) is not { } detail) return;
        if (SpeakerEditProblem(id, detail) is { } problem) { Notice?.Invoke(problem); return; }
        if (Db.SpeakerUndoLabel(id) is not { } label)
        {
            Notice?.Invoke(L.T("沒有可以復原的說話者調整（改名、重新辨識說話者之後就不能復原之前的調整）"));
            return;
        }
        Perform(id, () => { if (Db.UndoSpeakerEdit(id)) Notice?.Invoke(L.F("已復原：%@", label)); });
    }

    public void DismissSpeakerHint(long id) => Perform(id, () => Db.DismissSpeakerHint(id));

    /// <summary>source：manual（使用者改名）或 suggestion（套用 AI 猜的名字，M§21.5）。
    /// learnVoice：要不要用這段聲音認他（R130.1）；null 照這位說話者上次的選擇（套用建議、待確認傳 true，R130.3）</summary>
    public void RenameSpeaker(long id, int idx, string name, string source = "manual", bool? learnVoice = null)
    {
        if (Db.Meeting(id) is not { } meeting) return;
        var trimmed = name.Trim();
        // 清空就回到預設名稱，用會議語言（會帶進會議紀錄和匯出），不是介面語言
        var fallback = meeting.MeetingLanguage.DefaultSpeaker(idx);  // l10n-skip
        var newName = trimmed.Length == 0 ? fallback : trimmed;
        var speaker = Db.Speakers(id).FirstOrDefault(s => s.Idx == idx);
        var old = speaker?.Name;
        // 記住這個人的聲音（M§21.4；改回預設名稱就忘掉這場會議的這一份）、紀錄裡的舊名字換成新名字（M§21.6）
        var learn = learnVoice ?? speaker?.LearnVoice ?? true;
        Perform(id, () => Db.RenameSpeakerEverywhere(id, idx, newName, old, Settings.Voiceprints, source, learn));
    }

    /// <summary>「不是他」：聲紋自動帶入的名字不對，回到預設名稱（M§21.4）；會議紀錄裡的名字也換回去</summary>
    public void RejectVoiceprintMatch(long id, int idx)
    {
        if (Db.Meeting(id) is not { } meeting) return;
        var fallback = meeting.MeetingLanguage.DefaultSpeaker(idx);  // l10n-skip
        var old = Db.Speakers(id).FirstOrDefault(s => s.Idx == idx)?.Name;
        Perform(id, () =>
        {
            Db.RejectVoiceprintMatch(id, idx, fallback);
            if (old is not null) Db.ReplaceSpeakerNameInNotes(id, old, fallback);
        });
    }

    public void ApplySpeakerSuggestion(long id, int idx)
    {
        if (Db.Speakers(id).FirstOrDefault(s => s.Idx == idx) is { NameSource: "default", SuggestedName: { } name })
            RenameSpeaker(id, idx, name, "suggestion", learnVoice: true);
    }

    public void ApplyAllSpeakerSuggestions(long id)
    {
        foreach (var s in Db.Speakers(id).Where(s => s.NameSource == "default" && s.SuggestedName is not null).OrderBy(s => s.Idx))
            ApplySpeakerSuggestion(id, s.Idx);
    }

    public void DismissSpeakerSuggestion(long id, int idx) => Perform(id, () => Db.ClearSpeakerSuggestion(id, idx));

    /// <summary>待確認的說話者題目送出（R33.2、M§27）：回答是 YesNoAnswer 的文字（依會議語言）。
    /// 是 = 套用建議；不是而且有名字 = 改成那個名字；不是沒填、略過 = 清掉建議；還沒選的不動</summary>
    public void AnswerSpeakerQuestions(long id, IReadOnlyDictionary<int, string> answers, IReadOnlySet<int> skipped)
    {
        if (Db.Meeting(id) is not { } meeting) return;
        foreach (var s in Db.Speakers(id).Where(s => s.NameSource == "default" && s.SuggestedName is not null).OrderBy(s => s.Idx))
        {
            if (skipped.Contains(s.Idx))
            {
                DismissSpeakerSuggestion(id, s.Idx);
                continue;
            }
            if (YesNoAnswer.Parse(answers.GetValueOrDefault(s.Idx) ?? "", meeting.MeetingLanguage) is not { IsYes: { } yes } choice) continue;
            var name = choice.Correction.Trim();
            if (yes) ApplySpeakerSuggestion(id, s.Idx);
            else if (name.Length > 0) RenameSpeaker(id, s.Idx, name, learnVoice: true);   // 待確認回答的照舊會學（R130.3）
            else DismissSpeakerSuggestion(id, s.Idx);
        }
    }
}
