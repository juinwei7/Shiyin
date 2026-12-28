using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Transcribe;

namespace Shiyin.Services;

/// <summary>列表與標題列顯示的狀態（同 Mac 的 MeetingStatus）</summary>
public abstract record MeetingStatus
{
    public sealed record Recording : MeetingStatus;
    public sealed record Queued : MeetingStatus;
    public sealed record Transcribing(double? Progress, string Stage) : MeetingStatus;
    public sealed record Summarizing : MeetingStatus;
    public sealed record Failed(JobKind Kind, string Error) : MeetingStatus;
    public sealed record Cancelled : MeetingStatus;
    public sealed record Review(int Count) : MeetingStatus;
    public sealed record Done : MeetingStatus;

    public string Label => this switch
    {
        Recording => L.T("錄音中"),
        Queued => L.T("排隊中"),
        Transcribing t when IsWaitingForServer(t.Stage) => t.Stage,
        Transcribing t => Name(t) + (t.Progress is double p ? $" {(int)(p * 100)}%" : ""),
        Summarizing => L.T("整理中"),
        Failed f => f.Kind switch { JobKind.Transcribe => L.T("轉錄失敗"), JobKind.Download => L.T("下載失敗"), _ => L.T("整理失敗") },
        Cancelled => L.T("已取消"),
        Review r => L.F("待確認 %lld 題", r.Count),
        _ => L.T("完成"),
    };

    /// <summary>
    /// 狀態的名稱、後面的百分比（轉錄中才有，同 Mac 的 labelParts）。側欄的列分開放：放不下時截名稱、百分比留著
    /// （英文「Transcribing on the enterprise server 10%」在側欄放不下，M§22.2）
    /// </summary>
    public (string Name, string? Percent) LabelParts => this switch
    {
        Transcribing t when IsWaitingForServer(t.Stage) => (t.Stage, null),
        Transcribing t => (Name(t), t.Progress is double p ? $"{(int)(p * 100)}%" : null),
        _ => (Label, null),
    };

    static string Name(Transcribing t) =>
        t.Stage.Length == 0 || t.Stage == L.T("轉錄") ? L.T("轉錄中") : L.F("%@中", t.Stage);

    /// <summary>在等企業伺服器、拾音雲端（R50.5）：不接「中」、不顯示百分比</summary>
    public static bool IsWaitingForServer(string stage) => stage == L.T("等企業伺服器") || stage == L.T("等拾音雲端");

    public bool IsActive => this is Queued or Transcribing or Summarizing or Recording;
}

/// <summary>會議頁的三個分頁（R44.1、M§33.1）：紀錄（摘要＋議題，待確認在頂部展開）、逐字稿（我的筆記在頂部展開）、提問</summary>
public enum DetailTab { Summary, Transcript, Ask }

public static class DetailTabs
{
    public static string Label(this DetailTab tab) => tab switch
    {
        DetailTab.Summary => L.T("紀錄"),
        DetailTab.Transcript => L.T("逐字稿"),
        _ => L.T("提問"),
    };

    /// <summary>控制通道、搜尋結果用的名稱（同 Mac 的 DetailTab.resolve）：舊的分頁名稱當別名，
    /// topics → 紀錄，review → 紀錄並展開待確認，notes → 逐字稿並展開我的筆記</summary>
    public static (DetailTab Tab, bool ExpandReview, bool ExpandNotes)? Resolve(string name) => name.ToLowerInvariant() switch
    {
        "summary" => (DetailTab.Summary, false, false),
        "topics" => (DetailTab.Summary, false, false),
        "review" => (DetailTab.Summary, true, false),
        "transcript" => (DetailTab.Transcript, false, false),
        "notes" => (DetailTab.Transcript, false, true),
        "ask" => (DetailTab.Ask, false, false),
        _ => null,
    };
}

/// <summary>選取中的會議的完整資料（同 Mac 的 MeetingDetail）。逐字稿分頁用的索引載入時算一次（M§21.12）</summary>
public sealed class MeetingDetail
{
    public required Meeting Meeting { get; set; }
    public required List<Segment> Segments { get; set; }
    public MeetingNotes? Notes { get; set; }
    public int VersionCount { get; set; }
    /// <summary>有上一版會議紀錄可以復原（R44.4）：紀錄的「編輯」旁顯示「復原上一版」</summary>
    public bool CanUndoNotes => VersionCount > 0;
    /// <summary>最近一次可以復原的說話者調整（合併、改句子）的說明（R44.4）；null 表示沒有，改名視窗和右鍵選單不顯示「復原」</summary>
    public string? SpeakerUndoLabel { get; set; }
    public Job? LatestJob { get; set; }
    /// <summary>最後幾分鐘沒人說話、沒有轉錄（M§35.3、R48.3）：自動停止的錄音，錄音比轉錄的範圍長 1 分鐘以上才有</summary>
    public int? UntranscribedMinutes { get; set; }
    public Dictionary<int, string> Speakers { get; set; } = [];
    public List<Bookmark> Bookmarks { get; set; } = [];
    /// <summary>麥克風暫停的時段（M§90.2、R116.7）：逐字稿在那段時間的位置插一列</summary>
    public List<MicPause> MicPauses { get; set; } = [];
    /// <summary>逐字稿校正建議（M§17.4）</summary>
    public List<Correction> Corrections { get; set; } = [];
    /// <summary>會議的參考文件（M§39.1）和照長度分配後每一份用了多少（M§39.3，選單顯示「太長，只用前 N 頁」）</summary>
    public List<MeetingDocument> Documents { get; private set; } = [];
    public Dictionary<long, DocumentPrompt.Allocated> DocumentUse { get; private set; } = [];

    public void LoadDocuments(List<MeetingDocument> rows)
    {
        Documents = rows;
        var allocated = DocumentPrompt.Allocate(rows.Select(DocumentText.From).ToList());
        DocumentUse = rows.Zip(allocated).Where(p => p.First.Id is not null).ToDictionary(p => p.First.Id!.Value, p => p.Second);
    }
    /// <summary>每段的校正（不含已忽略的）</summary>
    public Dictionary<long, List<Correction>> CorrectionsBySegment { get; private set; } = [];
    public double[] TimelineStarts { get; private set; } = [];
    public long[] TimelineIds { get; private set; } = [];
    /// <summary>段落 id → 在 Segments 裡的位置</summary>
    public Dictionary<long, int> SegmentIndex { get; private set; } = [];
    /// <summary>說話者名字的來源（default / manual / voiceprint / suggestion），聲紋帶入的顯示「自動」（M§21.4）</summary>
    public Dictionary<int, string> SpeakerSources { get; private set; } = [];
    /// <summary>AI 猜的名字（M§21.5）、聲紋沒把握的（M§21.4、R33）：還是預設名稱的說話者才有</summary>
    public Dictionary<int, SpeakerNaming.Suggestion> SpeakerSuggestions { get; private set; } = [];
    /// <summary>每位說話者的聲音能不能拿來認人（說話夠長、有聲紋）、要不要拿來認人（M§104.3、R130.1）</summary>
    public Dictionary<int, SpeakerVoiceState> SpeakerVoice { get; private set; } = [];
    /// <summary>每位說話者最像的幾位認識的人（R33）：「是別人」的選單、待確認的「不是」</summary>
    public Dictionary<int, List<string>> SpeakerCandidates { get; set; } = [];
    /// <summary>「我」是哪一位說話者（M§58.2）：載入時算一次</summary>
    public int? SelfIdx { get; set; }
    /// <summary>精簡逐字稿（R96、M§70）：段落 id → 精簡後的文字（空字串是整句都是贅字）；空的是還沒產生</summary>
    public Dictionary<long, string> CleanLines { get; set; } = [];
    /// <summary>最後一次產生精簡版失敗的原因（可能是空字串）；沒失敗是 null</summary>
    public string? CleanFailure { get; set; }
    /// <summary>錄音只在雲端（這台移走了、或等著下載，R152、M§127）</summary>
    public bool AudioInCloud { get; set; }

    /// <summary>名字（不分大小寫、去掉頭尾空白）是這場哪一位說話者：待辦的負責人放頭像用（M§58.2）</summary>
    public int? SpeakerIdx(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return null;
        foreach (var (idx, speaker) in Speakers.OrderBy(p => p.Key))
            if (string.Equals(speaker, trimmed, StringComparison.OrdinalIgnoreCase)) return idx;
        return null;
    }

    /// <summary>
    /// 「人物」的一張（R92、M§66）：Index 是第幾個人（待確認的標記 NoteItemRef.Person 用）、Speaker 是對到的說話者（頭像的顏色）、
    /// Seconds、Percent 是正式逐字稿裡說了幾秒、佔全部說話者的百分比（對不到說話者時 null，不顯示）、Owned 是負責的待辦和原本的位置
    /// </summary>
    public sealed record PersonCard(int Index, MeetingNotes.Person Person, int? Speaker, int? Seconds, int? Percent,
                                    List<(int Index, MeetingNotes.ActionItem Item)> Owned);

    /// <summary>每位說話者在正式逐字稿裡說了幾秒（end − start 的總和）</summary>
    public Dictionary<int, double> SpokenSeconds()
    {
        var seconds = new Dictionary<int, double>();
        foreach (var s in Segments)
            if (s.Kind == "final" && s.Speaker is int idx) seconds[idx] = seconds.GetValueOrDefault(idx) + Math.Max(0, s.End - s.Start);
        return seconds;
    }

    /// <summary>負責人跟名字一樣或包含名字（不分大小寫，同人物頁的待辦，R85.3）</summary>
    public static bool Owns(string owner, string name)
    {
        var target = name.Trim();
        return target.Length > 0 && owner.Contains(target, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>「人物」的每一張（同 Mac 的 PeopleNotes）：有重點的人才有，順序同會議紀錄</summary>
    public List<PersonCard> PeopleCards(MeetingNotes notes)
    {
        var spoken = SpokenSeconds();
        var total = spoken.Values.Sum();
        var cards = new List<PersonCard>();
        for (var p = 0; p < notes.People.Count; p++)
        {
            var person = notes.People[p];
            if (person.Points.Count == 0) continue;
            var speaker = SpeakerIdx(person.Name);
            int? seconds = null, percent = null;
            if (speaker is int idx && spoken.TryGetValue(idx, out var s) && total > 0)
            {
                seconds = (int)Shiyin.Text.SwiftText.Round(s);
                percent = (int)Shiyin.Text.SwiftText.Round(s / total * 100);
            }
            var owned = notes.ActionItems.Select((item, index) => (index, item)).Where(x => Owns(x.item.Owner, person.Name)).ToList();
            cards.Add(new PersonCard(p, person, speaker, seconds, percent, owned));
        }
        return cards;
    }

    /// <summary>待確認的題數：會議紀錄的待確認＋說話者的建議（R33.3），不算正在依回答修正的題目（R41.3）</summary>
    public int ReviewCount => (Notes?.ReviewItems.Count ?? 0) - RevisingReviewItems.Count + SpeakerSuggestions.Count;
    /// <summary>待確認的題目對應到哪一條紀錄（R41.1、M§31.1）：載入時算一次（Windows 每次都整份重讀）</summary>
    public Dictionary<NoteItemRef, List<int>> ReviewLinks { get; private set; } = [];
    /// <summary>送去依回答修正、整理工具還沒改好的題號（R41.3、M§31.2；GitHub #32）：題目要等改完才從紀錄移除，
    /// 這段期間待確認不列、不標記、不算題數；工作失敗或取消就再出現</summary>
    public HashSet<int> RevisingReviewItems { get; private set; } = [];
    /// <summary>排隊中、進行中的依回答修正送了哪些題目（可能好幾批，GitHub #41）</summary>
    public HashSet<string> RevisingQuestions { get; set; } = [];
    /// <summary>正在依回答修正（排隊中或進行中）：這時送出的回答排在後面接著改，不擋（M§31.2、GitHub #41）</summary>
    public bool IsRevising => RevisingQuestions.Count > 0;

    /// <summary>這一條紀錄對到幾題待確認</summary>
    public int ReviewCountOf(NoteItemRef r) => ReviewLinks.TryGetValue(r, out var list) ? list.Count : 0;

    /// <summary>畫面上的題號：跳過修正中的題目，待確認和卡片一致</summary>
    public int ReviewNumber(int index) => index + 1 - RevisingReviewItems.Count(i => i < index);

    /// <summary>載入時算（Windows 每次都整份重讀，最新的工作跟著換）</summary>
    public void LinkReviewItems()
    {
        RevisingReviewItems = [];
        if (RevisingQuestions.Count > 0 && Notes is { } notes)
            RevisingReviewItems = Enumerable.Range(0, notes.ReviewItems.Count).Where(i => RevisingQuestions.Contains(notes.ReviewItems[i].Question)).ToHashSet();
        var hidden = RevisingReviewItems;
        ReviewLinks = Notes is null ? [] : Model.ReviewLinks.Compute(Notes)
            .Select(p => (p.Key, Shown: p.Value.Where(i => !hidden.Contains(i)).ToList()))
            .Where(p => p.Shown.Count > 0).ToDictionary(p => p.Key, p => p.Shown);
    }

    /// <summary>看以前的某一版會議紀錄時，畫面用的副本（R115.2、M§89）：紀錄換成那一版，不帶待確認的對應、說話者的建議</summary>
    public MeetingDetail ShowingNotesVersion(MeetingNotes notes)
    {
        var copy = (MeetingDetail)MemberwiseClone();
        copy.Notes = notes;
        copy.ReviewLinks = [];
        copy.RevisingReviewItems = [];
        copy.SpeakerSuggestions = [];
        return copy;
    }

    public static MeetingDetail? Load(AppDatabase db, long id)
    {
        if (db.Meeting(id) is not { } meeting) return null;
        var detail = new MeetingDetail
        {
            Meeting = meeting, Segments = db.Segments(id), Notes = meeting.DecodedNotes, VersionCount = db.VersionCount(id),
            LatestJob = db.LatestJob(id), Bookmarks = db.Bookmarks(id), MicPauses = db.MicPauses(id), Corrections = db.Corrections(id),
            SpeakerUndoLabel = db.SpeakerUndoLabel(id),
        };
        var speakers = db.Speakers(id);
        detail.LoadSpeakers(speakers);
        // 「我」（R80）：連到有 enroll 聲紋的那個人的說話者，頭像加一圈青瓷綠（M§58.2）
        if (db.Enrollment() is { } me) detail.SelfIdx = speakers.FirstOrDefault(s => s.PersonId == me.PersonId)?.Idx;
        detail.LoadDocuments(db.Documents(id));
        detail.SpeakerCandidates = db.VoiceprintCandidates(id);
        // 修正前產生的精簡版可能帶著模型照抄的行首（說話者的名字，GitHub #42）：讀出來時拿掉。中文會議存的時候可能轉過簡體，兩種寫法都試
        var language = meeting.MeetingLanguage;
        var names = speakers.ToDictionary(s => s.Idx, s => s.Name);
        // 每個說話者的兩種寫法只算一次（一場會議只有幾個人，段落可能有幾千句）
        var spellings = new Dictionary<int, IReadOnlyList<string>>();
        IReadOnlyList<string> SpellingsOf(int idx)
        {
            if (spellings.TryGetValue(idx, out var known)) return known;
            var name = names.TryGetValue(idx, out var n) ? n : language.DefaultSpeaker(idx);
            return spellings[idx] = [name, Shiyin.Text.ChineseScript.ToSimplified(name)];
        }
        detail.CleanLines = TranscriptCleanup.StripEchoes(db.CleanLines(id), detail.Segments.Where(s => s.Id is not null && s.Speaker is not null)
            .Select(s => (s.Id!.Value, s.Text, SpellingsOf(s.Speaker!.Value))));
        detail.CleanFailure = db.LastJob(id, JobKind.Clean) is { Status: JobStatus.Failed } failed ? failed.Error ?? "" : null;
        detail.AudioInCloud = meeting.AudioFile.Length == 0 && db.AudioInCloud(id);
        if (JobRunner.TranscribedUntil(db.LastTranscribePayload(id)) is double until && meeting.DurationSeconds is int duration && duration - until >= 60)
            detail.UntranscribedMinutes = (int)Math.Round((duration - until) / 60, MidpointRounding.AwayFromZero);
        detail.BuildIndexes();
        detail.RevisingQuestions = db.RevisingPayloads(id).SelectMany(p => JobRunner.Decode<RevisePayload>(p)?.Answers.Select(a => a.Question) ?? []).ToHashSet();
        detail.LinkReviewItems();
        return detail;
    }

    public void LoadSpeakers(IReadOnlyList<SpeakerName> rows)
    {
        Speakers = rows.ToDictionary(r => r.Idx, r => r.Name);
        SpeakerSources = rows.ToDictionary(r => r.Idx, r => r.NameSource);
        SpeakerVoice = rows.ToDictionary(r => r.Idx,
            r => new SpeakerVoiceState(r.Embedding is not null && r.SpeechSeconds >= AppDatabase.VoiceprintMinimumSeconds, r.LearnVoice));
        SpeakerSuggestions = rows.Where(r => r.NameSource == "default" && r.SuggestedName is not null)
            .ToDictionary(r => r.Idx, r => new SpeakerNaming.Suggestion(r.Idx, r.SuggestedName!, r.SuggestionReason ?? "", r.SuggestionTime ?? ""));
    }

    public void BuildIndexes()
    {
        CorrectionsBySegment = Corrections.Where(c => c.Status != "rejected").GroupBy(c => c.SegmentId).ToDictionary(g => g.Key, g => g.ToList());
        var ordered = Segments.Where(s => s.Id is not null).Select(s => (s.Start, Id: s.Id!.Value)).OrderBy(x => x.Start).ToList();
        TimelineStarts = ordered.Select(x => x.Start).ToArray();
        TimelineIds = ordered.Select(x => x.Id).ToArray();
        SegmentIndex = [];
        for (var i = 0; i < Segments.Count; i++) if (Segments[i].Id is long id) SegmentIndex.TryAdd(id, i);
    }

    /// <summary>跟這段同一位說話者、在逐字稿裡前後連在一起的段落（「這段連續的話是誰說的」，M§24.3）</summary>
    public List<long> SpeakerRun(long id)
    {
        if (!SegmentIndex.TryGetValue(id, out var i) || Segments[i].Speaker is not int speaker) return [id];
        var (low, high) = (i, i);
        while (low > 0 && Segments[low - 1].Speaker == speaker) low--;
        while (high + 1 < Segments.Count && Segments[high + 1].Speaker == speaker) high++;
        return Segments.GetRange(low, high - low + 1).Where(s => s.Id is not null).Select(s => s.Id!.Value).ToList();
    }

    /// <summary>這位說話者在正式逐字稿說了幾句（R171.2 的句數，同 Mac 的 lineCount(of:)）</summary>
    public int LineCount(int idx) => Segments.Count(s => s.Kind == "final" && s.Speaker == idx);

    /// <summary>
    /// 「刪除「X」說的所有句子…」放不放（R171.1）：這位說話者有名字、有說話，而且不是這場唯一說話的人（等於刪掉整份逐字稿）。
    /// 算正式逐字稿裡有說話的，不算說話者表（同 Mac）
    /// </summary>
    public bool CanDeleteLines(int? idx)
    {
        if (idx is not int i || !Speakers.ContainsKey(i)) return false;
        var talking = Segments.Where(s => s.Kind == "final" && s.Speaker is not null).Select(s => s.Speaker!.Value).ToHashSet();
        return talking.Contains(i) && talking.Count > 1;
    }

    /// <summary>說話者可能分得不夠的提示（M§24.5）：自我檢查覺得可能把人併在一起、使用者沒選過人數、沒按過「不用了」</summary>
    public bool ShowsSpeakerHint =>
        (Meeting.SpeakerCheck ?? 0) >= SpeakerRules.Quality.HintThreshold && Meeting.MinSpeakers is null && !Meeting.SpeakerHintDismissed
        && Segments.Any(s => s.Kind == "final" && s.Channel is null);

    /// <summary>播放到 time 時的段落：開始時間不晚於 time + 0.05 的最後一段（二分搜尋）</summary>
    public long? SegmentId(double time) => SegmentStartingBy(time + 0.05);

    /// <summary>重點標記落在哪一句（R8.5、M§74）：開始時間不晚於標記時間的最後一段，不加播放用的 0.05 秒。
    /// 「標記重點」存的是那一句的開始時間；在很短的句子前面拆開時，後半句的開頭可能離前半句不到 0.05 秒，加了會算到後半句</summary>
    public long? BookmarkSegmentId(double time) => SegmentStartingBy(time);

    long? SegmentStartingBy(double limit)
    {
        var (low, high) = (0, TimelineStarts.Length);
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (TimelineStarts[mid] <= limit) low = mid + 1; else high = mid;
        }
        return low > 0 ? TimelineIds[low - 1] : null;
    }

    /// <summary>待確認的校正依「原文 → 建議」分組，處數多的在前；組內依逐字稿的順序（M§21.11、R20.2）</summary>
    public List<List<Correction>> CorrectionGroups
    {
        get
        {
            int Order(Correction c) => SegmentIndex.GetValueOrDefault(c.SegmentId);
            return Corrections.Where(c => c.Status == "pending").GroupBy(c => (c.Original, c.Suggestion))
                .Select(g => g.OrderBy(Order).ToList())
                .OrderByDescending(g => g.Count).ThenBy(g => Order(g[0])).ToList();
        }
    }

    public string? SpeakerName(int? idx) => idx is int i
        ? Speakers.TryGetValue(i, out var name) ? name : Meeting.MeetingLanguage.DefaultSpeaker(i)  // l10n-skip
        : null;
}

/// <summary>一位說話者的聲音能不能、要不要拿來認人（M§104.3、R130.1）：Learnable 說話夠長、有聲紋；Learn 使用者沒說不要（speakers.learn_voice）</summary>
public readonly record struct SpeakerVoiceState(bool Learnable, bool Learn);
