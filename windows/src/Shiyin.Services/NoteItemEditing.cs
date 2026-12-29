using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Text;

namespace Shiyin.Services;

/// <summary>正在就地改的那一條紀錄（R100、M§74，同 Mac 的 NoteItemEdit）：哪一場、第幾條、原文，和那時的整份紀錄（紀錄變了照它們找現在在哪）</summary>
/// <param name="Id">編輯框的身分：換了就重建</param>
public sealed record NoteItemEdit(int Id, long MeetingId, NoteItemRef Item, string Original, MeetingNotes Notes)
{
    /// <summary>前幾個字，提示裡說是哪一條用</summary>
    public string Preview => SwiftText.Prefix(Original, 12) is var start && start.Length < Original.Length ? start + "…" : Original;

    /// <summary>就是人物頁的這一條待辦</summary>
    public bool IsItem(PersonActionItem entry) => MeetingId == entry.Meeting.Id && Item == NoteItemRef.ActionItems(entry.Index);
}

/// <summary>改到一半、那一條已經不在了（重新整理過）：打的字放在提示條，可以拷貝</summary>
/// <param name="PersonPage">在哪個人的人物頁發現的：那一頁也顯示</param>
public sealed record LostNoteText(long MeetingId, string Text, long? PersonPage);

/// <summary>
/// 就地改一條紀錄（R100、R85.9、M§74、M§60.2，同 Mac 的 ObjectEdits）。會議頁和人物頁的待辦是同一份：在一邊改到一半，到另一邊看得到、接著改。
/// 改到一半的存成草稿（R20.6）：拾音結束過、中間改過別場的，回到那一場接著改；那一條不在了，打的字放在提示條
/// </summary>
public sealed class NoteItemEditing(AppController controller)
{
    const string DraftKey = "note-item";
    /// <summary>不能用上面那個開頭：草稿照 key 的開頭刪</summary>
    const string LostKey = "lost-note-item";

    int lastId;
    bool focusNext;

    public NoteItemEdit? Current { get; private set; }
    /// <summary>打到一半的字（換行是 \n）</summary>
    public string Text { get; private set; } = "";
    public LostNoteText? Lost { get; private set; }
    /// <summary>右邊開著哪個人的人物頁；不是人物頁時 null</summary>
    public long? PersonPage { get; set; }

    /// <summary>打的字跟原文不一樣，還沒存</summary>
    bool Unsaved => Current is { } edit && Text != edit.Original;

    /// <summary>剛出現的框要不要焦點：按了「編輯這一條」的要，打開會議看到上次改到一半的不要。只給一次</summary>
    public bool TakeFocus()
    {
        var focus = focusNext;
        focusNext = false;
        return focus;
    }

    // MARK: 開始、打字、存草稿

    /// <summary>
    /// 開始就地改（雙擊、右鍵「編輯這一條」）。回傳 false 是沒有換過去：已經在改這一條，或同一場的別條改到一半還沒存
    ///（打的字不能不見；說是哪一條，畫面帶回那一條，同逐字稿，R105.4）
    /// </summary>
    public bool Begin(long meetingId, NoteItemRef item, MeetingNotes notes)
    {
        if (notes.TextAt(item) is not { } original) return false;
        if (Current is { } edit && edit.MeetingId == meetingId)
        {
            if (edit.Item == item) return false;
            if (Unsaved)
            {
                controller.Say(L.F("「%@」那一條改到一半，先儲存或取消", edit.Preview));
                return false;
            }
        }
        Start(meetingId, item, original, notes, original, focus: true);
        return true;
    }

    /// <summary>人物頁開始就地改一條待辦（R85.9）；listed 是那一頁列的待辦。回傳 false 是沒有換過去（同 <see cref="Begin"/>）</summary>
    public bool BeginPerson(PersonActionItem entry, IReadOnlyList<PersonActionItem> listed)
    {
        if (entry.Meeting.Id is not long id || controller.PersonItemNotes(entry) is not { } notes || KeepsUnsaved(entry, listed)) return false;
        // 那一場有改到一半的（在會議頁、別人的那一頁）：拿回來，同打開那場會議
        if (Current?.MeetingId != id)
        {
            Resume(id, notes);
            if (Current?.MeetingId == id && KeepsUnsaved(entry, listed)) return false;
        }
        Start(id, NoteItemRef.ActionItems(entry.Index), entry.Item.Task, notes, entry.Item.Task, focus: true);
        return true;
    }

    /// <summary>
    /// 已經在改這一條，或有別條改到一半還沒存：不換過去。別條在這一頁（不一定是同一場）就帶回那一條；
    /// 同一場的別條這一頁看不到（摘要、別人的待辦）就說在哪一場
    /// </summary>
    bool KeepsUnsaved(PersonActionItem entry, IReadOnlyList<PersonActionItem> listed)
    {
        if (Current is not { } edit) return false;
        if (edit.IsItem(entry)) return true;
        var here = listed.Any(edit.IsItem);
        if (!Unsaved || (!here && edit.MeetingId != entry.Meeting.Id)) return false;
        controller.Say(here ? L.F("「%@」那一條改到一半，先儲存或取消", edit.Preview)
            : L.F("「%@」那一條在「%@」的會議紀錄裡改到一半，先到那裡儲存或取消", edit.Preview, entry.Meeting.DisplayTitle));
        return true;
    }

    void Start(long meetingId, NoteItemRef item, string original, MeetingNotes notes, string text, bool focus)
    {
        SaveDraft();   // 別場改到一半的先存起來，回到那一場時接著改
        Current = new NoteItemEdit(++lastId, meetingId, item, original, notes);
        (Text, focusNext) = (text, focus);
    }

    /// <summary>編輯框裡打的字；畫面停 0.8 秒叫 <see cref="SaveDraft"/>（同逐字稿、待確認，M§21.15）</summary>
    public void Typed(string text) => Text = Normalized(text);

    static string Normalized(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>改到一半的存成草稿（R20.6）；沒有改、整條刪光的不用留</summary>
    public void SaveDraft()
    {
        if (Current is not { } edit) return;
        controller.SaveDraft(edit.MeetingId, DraftKey, Unsaved && Text.Trim().Length > 0 ? new Saved(edit.Item, edit.Original, edit.Notes, Text).Json : "");
    }

    // MARK: 接回來、跟上新的紀錄

    /// <summary>
    /// 打開一場、從垃圾桶還原、從人物頁回來：上次改到一半的那一條接著改，不搶焦點；沒存到的字放回提示條。在垃圾桶裡的先留著
    /// </summary>
    public void Restore(Meeting meeting, MeetingNotes? notes)
    {
        if (meeting.Id is not long id || meeting.DeletedAt is not null) return;
        if (Lost?.MeetingId != id && controller.LatestDraft(id, LostKey) is var (_, text)) Lost = new LostNoteText(id, text, null);
        Resume(id, notes);
    }

    /// <summary>打開人物頁：這一頁的待辦有上次改到一半的，接著改。好幾場都有時接最近的那一條，其他的留著（打開那場會議時再接）</summary>
    public void RestorePerson(IReadOnlyList<PersonActionItem> listed)
    {
        if (Current is { } edit && listed.Any(edit.IsItem)) return;
        foreach (var (id, json) in controller.Db.Drafts(DraftKey))
        {
            if (Saved.Parse(json) is not { } saved || listed.FirstOrDefault(e => e.Meeting.Id == id)?.Meeting.DecodedNotes is not { } notes
                || notes.Follow(saved.Item, saved.Original, saved.Notes) is not var (item, original)
                || !listed.Any(e => e.Meeting.Id == id && item == NoteItemRef.ActionItems(e.Index))) continue;
            Start(id, item, original, notes, saved.Text, focus: false);
            return;
        }
    }

    /// <summary>這一場存著的那一條接著改</summary>
    void Resume(long id, MeetingNotes? notes)
    {
        if (Current?.MeetingId == id || controller.LatestDraft(id, DraftKey) is not var (_, json) || Saved.Parse(json) is not { } saved) return;
        if (notes?.Follow(saved.Item, saved.Original, saved.Notes) is var (item, original))
        {
            Start(id, item, original, notes, saved.Text, focus: false);
            return;
        }
        Lose(id, saved.Text, saved.Original);
        controller.DeleteDrafts(id, DraftKey);
    }

    /// <summary>
    /// 那場的紀錄變了（刪掉前面一條、復原上一版、改了說話者的名字、重新整理完、別台改的）：找正在改的那一條現在在哪。
    /// 不在了就收起來；打過的字放在提示條，不會不見
    /// </summary>
    public void Settle(long meetingId, MeetingNotes? notes)
    {
        if (Current is not { } edit || edit.MeetingId != meetingId || ReferenceEquals(edit.Notes, notes) || MeetingNotes.Same(edit.Notes, notes)) return;
        if (notes?.Follow(edit.Item, edit.Original, edit.Notes) is not var (item, original))
        {
            Lose(meetingId, Text, edit.Original);
            Cancel();
            return;
        }
        // 還沒動過的框跟著換成新的字，不然按儲存會把舊的名字存回去
        if (!Unsaved) Text = original;
        Current = edit with { Item = item, Original = original, Notes = notes };
        SaveDraft();   // 存著的草稿也跟上新的位置、原文，不然下次打開接不回來
    }

    /// <summary>人物頁重畫時：那場不一定是正在看的會議，自己讀</summary>
    public void SettlePerson()
    {
        if (Current is { } edit && controller.Db.Meeting(edit.MeetingId) is { } meeting) Settle(edit.MeetingId, meeting.DecodedNotes);
    }

    /// <summary>那一條不在了：打的字放在提示條，也存起來（關掉拾音、去看別場回來都還在）。沒改過、全部刪掉的不用</summary>
    void Lose(long meetingId, string text, string original)
    {
        text = text.Trim();
        if (text.Length == 0 || text == original) return;
        // 上一次留下的還沒處理：接在後面
        if (controller.LatestDraft(meetingId, LostKey) is var (_, before)) text = before + "\n" + text;
        controller.SaveDraft(meetingId, LostKey, text);
        Lost = new LostNoteText(meetingId, text, PersonPage);
    }

    /// <summary>提示條的「拷貝」「不用」</summary>
    public void DismissLost()
    {
        if (Lost is { } lost) controller.DeleteDrafts(lost.MeetingId, LostKey);
        Lost = null;
    }

    // MARK: 儲存、取消

    /// <summary>按「儲存」：存成一個版本（同手動編輯）；沒改的、空的收起來。那一條不在了，打的字放在提示條；存不進去（空間滿了）框留著</summary>
    /// <param name="offersTermFix">換掉一個詞、逐字稿還有舊的寫法時建議一起改（R163）；提示條在會議頁，人物頁看不到</param>
    public void Save(string text, bool offersTermFix = true)
    {
        if (Current is not { } opened) return;
        Typed(text);
        // 畫面還沒跟上的（剛重新整理完、別台改的）：先找那一條現在在哪
        var notes = controller.Db.Meeting(opened.MeetingId)?.DecodedNotes;
        Settle(opened.MeetingId, notes);
        if (Current is not { } edit || notes is null) return;
        // 沒動過的框，這時已經換成新的字
        var typed = Text;
        var trimmed = typed.Trim();
        // 先收掉再存：存了會重讀，原文已經換掉，會被當成那一條不在了
        Cancel();
        if (trimmed.Length == 0 || trimmed == edit.Original) return;
        if (controller.SaveEditedNotes(notes.WithText(edit.Item, trimmed), edit.MeetingId))
        {
            if (offersTermFix) controller.OfferTermFix(edit.MeetingId, edit.Original, trimmed);
            return;
        }
        (Current, Text) = (edit, typed);
        SaveDraft();
    }

    public void Cancel()
    {
        if (Current is { } edit) controller.DeleteDrafts(edit.MeetingId, DraftKey);
        (Current, Text) = (null, "");
    }

    /// <summary>刪掉一條之前：正在改的就是這一條，一起收起來（改的是別條時，重讀時照原文找，<see cref="Settle"/>）</summary>
    public void Deleting(long meetingId, NoteItemRef item, MeetingNotes notes)
    {
        Settle(meetingId, notes);
        if (Current is { } edit && edit.MeetingId == meetingId && edit.Item == item) Cancel();
    }

    /// <summary>改到一半的那一條存成草稿的樣子：哪一條、那時的原文和整份紀錄（接回來時照它們找，說話者改過名字也找得到）、打到一半的字</summary>
    sealed record Saved(NoteItemRef Item, string Original, MeetingNotes Notes, string Text)
    {
        public string Json => SwiftJsonWriter.Write(new JNode.Obj().Add("section", Item.Section.ToString()).Add("index", new JNode.Int(Item.Index)).Add("sub", new JNode.Int(Item.Sub))
            .Add("original", Original).Add("notes", Notes.ToJson()).Add("text", Text), sortKeys: false, escapeSlashes: false);

        public static Saved? Parse(string json) => JsonRead.Parse(json) is { } root && Enum.TryParse<NoteSection>(root.Str("section"), out var section)
            && root.Long("index") is long index && root.Long("sub") is long sub && root.Str("original") is { } original && root.Get("notes") is { } notes && root.Str("text") is { } text
            ? new Saved(new NoteItemRef(section, (int)index, (int)sub), original, MeetingNotes.Decode(notes), text) : null;
    }
}
