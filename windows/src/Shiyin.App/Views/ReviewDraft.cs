using Microsoft.UI.Xaml;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App.Views;

/// <summary>待確認的回答（M§31.2、R41.2，同 Mac 的 ReviewDraft）：待確認分頁和紀錄旁的就地回答共用同一份，兩邊看到的一樣。
/// 草稿存在資料庫（M§21.15、R20.6）：打字停 0.8 秒存一次；換分頁、換會議、結束拾音都還在，直到送出。
/// 回答是照題號存的：題目換了（前一題依回答修正好了、改了說話者的名字、重新整理、復原上一版）跟著換到新的題號，不在了的清掉（Sync）</summary>
public sealed class ReviewDraft
{
    readonly AppHost host;
    readonly DispatcherTimer save = new() { Interval = TimeSpan.FromMilliseconds(800) };
    /// <summary>題號 → 回答（是非題是 YesNoAnswer 的文字）</summary>
    public Dictionary<int, string> Answers { get; } = [];
    public HashSet<int> Dismissed { get; } = [];
    /// <summary>說話者編號 → 回答（「是」「不是，名字」）</summary>
    public Dictionary<int, string> SpeakerAnswers { get; } = [];
    public HashSet<int> SpeakerSkipped { get; } = [];
    /// <summary>就地回答展開中的那一條紀錄（R41.2），同時只展開一條；那一條挪了位置跟著走（Sync）</summary>
    public NoteItemRef? Expanded { get; set; }
    /// <summary>回答的輸入框：重畫時一直是同一個</summary>
    public AnswerBoxes Boxes { get; }
    public long? MeetingId { get; private set; }
    /// <summary>上次對過的紀錄：題目、展開的那一條從它找到新的位置</summary>
    MeetingNotes? notes;
    /// <summary>每一題的編號，題號變了也不變（KeyOf）</summary>
    List<int> keys = [];
    int lastKey;
    /// <summary>說話者編號 → 草稿的 key（建議換了人就是新的題目）</summary>
    Dictionary<int, string> speakerKeys = [];

    public ReviewDraft(AppHost host, Window window)
    {
        this.host = host;
        Boxes = new AnswerBoxes(window);
        save.Tick += (_, _) => { save.Stop(); Ui.Guard(Save); };
    }

    /// <summary>這一題的編號：畫面上的輸入框、按鈕認這個，不認題號（前一題整理好、後面的往前移時會對到別題）、也不認題目的字（改了說話者的名字會變）</summary>
    public int KeyOf(int index) => index >= 0 && index < keys.Count ? keys[index] : -1;

    /// <summary>這個編號的回答；那一題不在了是空的</summary>
    public string Answer(int key) => keys.IndexOf(key) is >= 0 and var index ? Answers.GetValueOrDefault(index) ?? "" : "";

    public void SetAnswer(int key, string answer)
    {
        if (keys.IndexOf(key) is >= 0 and var index) Answers[index] = answer;
    }

    static List<string> Questions(MeetingNotes? n) => [.. (n?.ReviewItems ?? []).Select(r => r.Question)];

    /// <summary>載入會議、會議紀錄或說話者換掉時呼叫（DetailView.Show）：換會議就先存舊的再從資料庫讀草稿；
    /// 題目換了，還在的題目把回答帶過去，不在了的清掉；說話者的建議被套用或清掉（例如從「猜到幾位說話者」那邊）就不留那位的回答</summary>
    public void Sync(MeetingDetail detail)
    {
        var id = detail.Meeting.Id!.Value;
        var newKeys = detail.SpeakerSuggestions.ToDictionary(p => p.Key, p => $"{p.Key}:{p.Value.Name}");
        if (MeetingId != id)
        {
            Flush();
            Boxes.Clear();
            MeetingId = id;
            notes = detail.Notes;
            var questions = Questions(notes);
            keys = [.. questions.Select(_ => ++lastKey)];
            speakerKeys = newKeys;
            Expanded = null;
            Answers.Clear();
            Dismissed.Clear();
            SpeakerAnswers.Clear();
            SpeakerSkipped.Clear();
            var drafts = host.Controller.Drafts(id);
            for (var i = 0; i < questions.Count; i++)
            {
                if (drafts.TryGetValue("review:" + questions[i], out var answer)) Answers[i] = answer;
                if (drafts.ContainsKey("review-skip:" + questions[i])) Dismissed.Add(i);
            }
            foreach (var (idx, key) in speakerKeys)
            {
                if (drafts.TryGetValue("speaker-review:" + key, out var answer)) SpeakerAnswers[idx] = answer;
                if (drafts.ContainsKey("speaker-review-skip:" + key)) SpeakerSkipped.Add(idx);
            }
            return;
        }
        Boxes.Collect();   // 還照舊的題號
        var old = notes;
        notes = detail.Notes;
        var (before, now) = (Questions(old), Questions(notes));
        if (!before.SequenceEqual(now))
        {
            // 題目換了：草稿是照題目的字存的，不在了、字換了的刪掉舊的，還在的照新的字存（M§31.2）
            save.Stop();
            var moved = old is null || notes is null ? [] : notes.ReviewItemsMoved(old);
            for (var i = 0; i < before.Count; i++)
            {
                if (moved.TryGetValue(i, out var to) && now[to] == before[i]) continue;
                host.Controller.SaveDraft(id, "review:" + before[i], "");
                host.Controller.SaveDraft(id, "review-skip:" + before[i], "");
            }
            var answers = Answers.Where(p => moved.ContainsKey(p.Key)).ToDictionary(p => moved[p.Key], p => p.Value);
            var dismissed = Dismissed.Where(moved.ContainsKey).Select(i => moved[i]).ToList();
            var kept = moved.ToDictionary(p => p.Value, p => keys[p.Key]);
            keys = [.. now.Select((_, i) => kept.TryGetValue(i, out var key) ? key : ++lastKey)];
            Answers.Clear();
            Dismissed.Clear();
            foreach (var (index, answer) in answers) Answers[index] = answer;
            Dismissed.UnionWith(dismissed);
            Save();
        }
        // 卡片跟著那一條走（前面多了、少了一條）；那一條不在了、題目都處理完了就收起來
        if (Expanded is { } r)
        {
            var at = old is not null && old.TextAt(r) is { } text ? notes?.Follow(r, text, old)?.Item : null;
            Expanded = at is { } x && detail.ReviewLinks.ContainsKey(x) ? x : null;
        }
        if (newKeys.Count != speakerKeys.Count || newKeys.Any(p => speakerKeys.GetValueOrDefault(p.Key) != p.Value))
        {
            speakerKeys = newKeys;
            foreach (var idx in SpeakerAnswers.Keys.Where(k => !speakerKeys.ContainsKey(k)).ToList()) SpeakerAnswers.Remove(idx);
            SpeakerSkipped.RemoveWhere(k => !speakerKeys.ContainsKey(k));
        }
    }

    /// <summary>打字停 0.8 秒存一次</summary>
    public void ScheduleSave()
    {
        save.Stop();
        save.Start();
    }

    /// <summary>按了「是」「不是」「略過」：剛打的字先收，不然晚一步會蓋掉這次按的</summary>
    public void Set(Action change)
    {
        Boxes.Collect();
        change();
        Flush();
    }

    /// <summary>馬上存（按了按鈕、換會議、關視窗）</summary>
    public void Flush()
    {
        Boxes.Collect();
        save.Stop();
        Save();
    }

    /// <summary>送出後：草稿刪掉、回答清空</summary>
    public void Clear()
    {
        save.Stop();
        if (MeetingId is long id)
        {
            host.Controller.DeleteDrafts(id, "review");
            host.Controller.DeleteDrafts(id, "speaker-review");
        }
        Answers.Clear();
        Dismissed.Clear();
        SpeakerAnswers.Clear();
        SpeakerSkipped.Clear();
        Expanded = null;
    }

    /// <summary>「全部略過」（R41.5）：還沒回答的題目都標成略過，已經有回答的不動；修正中的題目看不到，不算（R41.3）</summary>
    public void SkipAllUnanswered(MeetingDetail detail)
    {
        Boxes.Collect();
        var count = detail.Notes?.ReviewItems.Count ?? 0;
        for (var i = 0; i < count; i++)
            if (!detail.RevisingReviewItems.Contains(i) && (Answers.GetValueOrDefault(i) ?? "").Trim().Length == 0) Dismissed.Add(i);
        foreach (var idx in detail.SpeakerSuggestions.Keys) if ((SpeakerAnswers.GetValueOrDefault(idx) ?? "").Length == 0) SpeakerSkipped.Add(idx);
    }

    /// <summary>還有沒回答也沒略過的題目（「全部略過」才有東西可以略）</summary>
    public bool HasUnanswered(MeetingDetail detail)
    {
        var count = detail.Notes?.ReviewItems.Count ?? 0;
        return Enumerable.Range(0, count).Any(i => !detail.RevisingReviewItems.Contains(i) && !Dismissed.Contains(i) && (Answers.GetValueOrDefault(i) ?? "").Trim().Length == 0)
            || detail.SpeakerSuggestions.Keys.Any(idx => !SpeakerSkipped.Contains(idx) && (SpeakerAnswers.GetValueOrDefault(idx) ?? "").Length == 0);
    }

    /// <summary>已回答的題數；only 給了就只算這幾題（卡片）</summary>
    public int AnsweredCount(IReadOnlySet<int>? only = null) =>
        Answers.Count(p => (only?.Contains(p.Key) ?? true) && !Dismissed.Contains(p.Key) && p.Value.Trim().Length > 0);
    public int DismissedCount(IReadOnlySet<int>? only = null) => only is null ? Dismissed.Count : Dismissed.Count(only.Contains);
    public int Answered => AnsweredCount();
    public int SpeakerAnswered => SpeakerAnswers.Count(p => !SpeakerSkipped.Contains(p.Key) && p.Value.Length > 0);

    /// <summary>待確認分頁：全部的題目（含說話者題目）；卡片（only）：只有這幾題</summary>
    public bool CanSubmit(IReadOnlySet<int>? only = null) => only is null
        ? Answered + SpeakerAnswered > 0 || Dismissed.Count + SpeakerSkipped.Count > 0
        : AnsweredCount(only) + DismissedCount(only) > 0;
    public bool HasSomethingToSubmit => CanSubmit();

    public string SubmitTitle(IReadOnlySet<int>? only = null)
    {
        var answered = AnsweredCount(only) + (only is null ? SpeakerAnswered : 0);
        var skipped = DismissedCount(only) + (only is null ? SpeakerSkipped.Count : 0);
        return (answered, skipped) switch
        {
            (0, 0) => L.T("送出"),
            (0, var d) => L.F("略過 %lld 題", d),
            (var a, 0) => L.F("送出 %lld 題回答", a),
            var (a, d) => L.F("送出 %lld 題回答、略過 %lld 題", a, d),
        };
    }

    /// <summary>送出（同 Mac 的 submitReviewDraft）：待確認分頁送全部（先送整理工具要處理的題目，題目文字可能有說話者的名字，
    /// 改名後會變，失敗時全部留著；再處理說話者的題目，M§27）。卡片（only）只送這一條對到的題目，其他題目的回答留著（R41.2）</summary>
    public void Submit(IReadOnlySet<int>? only = null)
    {
        if (MeetingId is not long id) return;
        Boxes.Collect();
        if (only is not null)
        {
            var answers = Answers.Where(p => only.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            var dismissed = Dismissed.Where(only.Contains).ToHashSet();
            if (answers.Count == 0 && dismissed.Count == 0) return;
            if (!host.Controller.SubmitReview(id, answers, dismissed)) return;
            foreach (var index in only) Answers.Remove(index);
            Dismissed.ExceptWith(only);
            Expanded = null;   // 題目消失後 Sync 會把它們的草稿刪掉
            return;
        }
        if ((Answered > 0 || Dismissed.Count > 0) && !host.Controller.SubmitReview(id, new Dictionary<int, string>(Answers), new HashSet<int>(Dismissed))) return;
        host.Controller.AnswerSpeakerQuestions(id, new Dictionary<int, string>(SpeakerAnswers), new HashSet<int>(SpeakerSkipped));
        Clear();
    }

    void Save()
    {
        if (MeetingId is not long id) return;
        var questions = Questions(notes);
        for (var i = 0; i < questions.Count; i++)
        {
            host.Controller.SaveDraft(id, "review:" + questions[i], Answers.GetValueOrDefault(i) ?? "");
            host.Controller.SaveDraft(id, "review-skip:" + questions[i], Dismissed.Contains(i) ? "1" : "");
        }
        foreach (var (idx, key) in speakerKeys)
        {
            host.Controller.SaveDraft(id, "speaker-review:" + key, SpeakerAnswers.GetValueOrDefault(idx) ?? "");
            host.Controller.SaveDraft(id, "speaker-review-skip:" + key, SpeakerSkipped.Contains(idx) ? "1" : "");
        }
    }
}
