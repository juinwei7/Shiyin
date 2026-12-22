using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>資料夾自動歸類的動作（R98、M§72，同 Mac 的 Store/OrganizeActions.swift）。定期會議（R99、M§73）D177 拿掉</summary>
public sealed partial class AppController
{
    // MARK: 資料夾的條件

    /// <summary>儲存條件（都空時移除）；applyNow：現在不在資料夾裡的會議也套用</summary>
    public void SaveFolderRule(FolderRule rule, bool applyNow)
    {
        Perform(null, () =>
        {
            Db.SaveFolderRule(rule);
            if (!applyNow || rule.IsEmpty) return;
            var ids = Db.MeetingsMatching(rule);
            if (ids.Count == 0) return;
            Db.SetFolder(ids, rule.FolderId);
            // 共用資料夾、同事還看不到時提示一下（自動放的不跳彈窗，M§126.2）
            Notice?.Invoke(L.F("已把 %lld 場會議放進「%@」", ids.Count, Db.FolderPathText(rule.FolderId)) + SharedFolderHint(ids, rule.FolderId));
        });
    }

    // MARK: 建議放進資料夾（R98.3）

    public void AcceptFolderSuggestion(long meetingId, long folderId) => MoveToFolder([meetingId], folderId);

    /// <summary>「不用」：之後不再建議這場</summary>
    public void DismissFolderSuggestion(long meetingId) => Perform(meetingId, () => Db.SetFolderDecided(meetingId));

    // MARK: 每一種東西都能直接改、刪（R100、M§74）

    /// <summary>就地改一條紀錄（雙擊、右鍵「編輯這一條」）：存成一個版本，同手動編輯；空的、沒改的不存</summary>
    /// <param name="original">開始改的時候的原文：紀錄後來變了（刪掉前面一條、重新整理）時照它找；不在了就不動、說原因</param>
    public void EditNoteItem(long meetingId, NoteItemRef item, string text, string? original = null)
    {
        var trimmed = text.Replace('\r', '\n').Trim();
        if (trimmed.Length == 0 || Db.Meeting(meetingId)?.DecodedNotes is not { } notes || Located(notes, item, original) is not { } at) return;
        if (notes.TextAt(at) is not { } current || current == trimmed) return;
        SaveEditedNotes(notes.WithText(at, trimmed), meetingId);
        // 換掉一個詞、逐字稿還有舊的寫法時建議一起改（R163）
        OfferTermFix(meetingId, current, trimmed);
    }

    /// <summary>在紀錄、標題改字之後的「一起改逐字稿」建議（R163、M§137）；會議頁的提示條讀它</summary>
    public TermFixOffer? TermFix { get; private set; }

    /// <summary>存好改過的紀錄、標題之後：改的是換掉一個詞、逐字稿還有舊的寫法時出現提示條；不是就清掉</summary>
    void OfferTermFix(long meetingId, string oldText, string newText)
    {
        // 逐字稿讀一次、候選在記憶體裡數（同 Mac；規則同 CountOccurrences 的段數）
        List<string>? texts = null;
        var offer = Model.TermFix.For(oldText, newText, word => (texts ??= Db.SegmentTexts(meetingId)).Count(t => t.Contains(word, StringComparison.Ordinal)));
        TermFix = offer is null ? null : new TermFixOffer(meetingId, offer);
        Changed?.Invoke(meetingId);
    }

    /// <summary>收起提示條（按 ✕、「一起改…」、換了會議）。notify：重畫時清掉不能再發 Changed（不然重畫裡又叫重畫）</summary>
    public void ClearTermFix(bool notify = true)
    {
        if (TermFix is null) return;
        TermFix = null;
        if (notify) Changed?.Invoke(null);
    }

    /// <summary>刪除一條紀錄：不確認，存成一個版本，提示怎麼復原（Windows 是紀錄分頁「編輯」旁的「復原上一版」）</summary>
    /// <param name="original">打開選單時那一條的字（同 EditNoteItem）</param>
    public void DeleteNoteItem(long meetingId, NoteItemRef item, string? original = null)
    {
        if (Db.Meeting(meetingId)?.DecodedNotes is not { } notes || Located(notes, item, original) is not { } at || notes.TextAt(at) is null) return;
        SaveEditedNotes(notes.Removing(at), meetingId);
        Notice?.Invoke(L.T("已刪除一條紀錄，可以按紀錄分頁「編輯」旁的「復原上一版」還原"));
    }

    /// <summary>紀錄變了、那一條不在了的說明（會議頁收起就地改的框時也用）</summary>
    public static string NoteItemGone => L.T("會議紀錄已經變了，這一條沒有改動");

    NoteItemRef? Located(MeetingNotes notes, NoteItemRef item, string? original)
    {
        if (original is null) return item;
        var at = notes.Locate(item, original);
        if (at is null) Notice?.Invoke(NoteItemGone);
        return at;
    }

    // MARK: 人物頁的待辦（R85.9、M§60.2）

    /// <summary>人物頁的待辦不能改的原因（說法同會議頁的紀錄）：在垃圾桶（這頁讀了之後才丟的）、錄音中、正在處理那場；能改是 null</summary>
    public string? PersonItemBlockedReason(long meetingId)
    {
        if (Db.Meeting(meetingId)?.DeletedAt is not null) return L.T("垃圾桶裡的會議不能編輯，先還原");
        if (Recorder.MeetingId == meetingId) return L.T("錄音中不能編輯");
        if (ApplyingEdit == meetingId || Db.HasActiveJobs(meetingId) || Runner.RunningJob(meetingId) is not null) return L.T("正在處理這場會議，完成後才能編輯");
        return null;
    }

    /// <summary>
    /// 改人物頁的一條待辦：改的是那場會議的紀錄，存成一個版本（同會議頁）。
    /// 不出「一起改逐字稿」的提示條（在會議頁，這時看不到）。回傳有沒有改
    /// </summary>
    public bool EditPersonActionItem(PersonActionItem entry, string text)
    {
        var trimmed = text.Replace('\r', '\n').Trim();
        if (entry.Meeting.Id is not long id || trimmed.Length == 0 || trimmed == entry.Item.Task || PersonItemNotes(entry) is not { } notes) return false;
        SaveEditedNotes(notes.WithText(NoteItemRef.ActionItems(entry.Index), trimmed), id);
        return true;
    }

    /// <summary>刪除人物頁的一條待辦：不確認，可以到那場會議「復原上一版」。回傳有沒有刪</summary>
    public bool DeletePersonActionItem(PersonActionItem entry)
    {
        if (entry.Meeting.Id is not long id || PersonItemNotes(entry) is not { } notes) return false;
        SaveEditedNotes(notes.Removing(NoteItemRef.ActionItems(entry.Index)), id);
        Notice?.Invoke(L.T("已刪除一條待辦，打開那場會議、按「編輯」旁的「復原上一版」可以還原"));
        return true;
    }

    /// <summary>那場現在的紀錄。不能改、那一條已經不是原本的事項（這頁讀了之後重新整理過）時不動，提示原因（打的字不會默默不見）</summary>
    MeetingNotes? PersonItemNotes(PersonActionItem entry)
    {
        if (entry.Meeting.Id is not long id) return null;
        if (PersonItemBlockedReason(id) is { } reason)
        {
            Notice?.Invoke(reason);
            return null;
        }
        if (Db.Meeting(id)?.DecodedNotes is { } notes && notes.TextAt(NoteItemRef.ActionItems(entry.Index)) == entry.Item.Task) return notes;
        Notice?.Invoke(L.T("那場會議的紀錄已經變了，這條待辦沒有改動"));
        return null;
    }

    public void RenameBookmark(long meetingId, long id, string label) => Perform(meetingId, () => Db.RenameBookmark(id, label.Trim()));

    /// <summary>改一個詞：改成已經有的詞時合併</summary>
    public void RenameTerm(long id, string term) => Perform(null, () => Db.RenameTerm(id, term));

    // MARK: 自動（轉錄完、整理完）

    /// <summary>自動放進資料夾之後的提示（M§72）；DEBUG 的 autofile 也走這裡</summary>
    public void Organized(long meetingId, long? folderId)
    {
        Changed?.Invoke(null);
        var title = Db.Meeting(meetingId)?.DisplayTitle ?? "";
        // 共用資料夾、同事還看不到時提示一下（自動放的不跳彈窗，M§126.2）
        if (folderId is not null) Notice?.Invoke(L.F("「%@」已放進「%@」", title, Db.FolderPathText(folderId)) + SharedFolderHint([meetingId], folderId));
    }
}

/// <summary>這場會議的「一起改逐字稿」建議（R163）</summary>
public sealed record TermFixOffer(long MeetingId, TermFix.Offer Offer);
