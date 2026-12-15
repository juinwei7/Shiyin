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
    public void EditNoteItem(long meetingId, NoteItemRef item, string text)
    {
        var trimmed = text.Replace('\r', '\n').Trim();
        if (trimmed.Length == 0 || Db.Meeting(meetingId)?.DecodedNotes is not { } notes || notes.TextAt(item) is not { } current || current == trimmed) return;
        SaveEditedNotes(notes.WithText(item, trimmed), meetingId);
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
    public void DeleteNoteItem(long meetingId, NoteItemRef item)
    {
        if (Db.Meeting(meetingId)?.DecodedNotes is not { } notes || notes.TextAt(item) is null) return;
        SaveEditedNotes(notes.Removing(item), meetingId);
        Notice?.Invoke(L.T("已刪除一條紀錄，可以按紀錄分頁「編輯」旁的「復原上一版」還原"));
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
