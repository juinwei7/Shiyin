using Shiyin.Data;

namespace Shiyin.Services;

/// <summary>
/// 提問打到一半、還沒送出的字（R160.22、M§140，同 Mac 的 askDrafts）：每場會議一格，「問所有會議」是 0。
/// 錄音中的提問和會議頁的提問是同一格，停止錄音後接著打。拾音要結束時存起來（<see cref="Flush"/>），下次打開還在（R20.6）
/// </summary>
public sealed class AskDrafts(AppDatabase? db = null, AppSettings? settings = null)
{
    public const long All = 0;
    const string DraftKey = "ask";
    /// <summary>這次打開之後動過的（送出、清掉的是空字串）</summary>
    readonly Dictionary<long, string> texts = [];

    public string this[long meeting]
    {
        get => texts.GetValueOrDefault(meeting)
            ?? (meeting == All ? settings?.String(AppSettings.AskAllDraftKey) : db?.LatestDraft(meeting, DraftKey)?.Text) ?? "";
        set => texts[meeting] = value;
    }

    /// <summary>拾音要結束了：還沒送出的存起來，送出、清掉的拿掉</summary>
    public void Flush()
    {
        foreach (var (meeting, text) in texts)
        {
            if (meeting == All)
            {
                settings?.Set(AppSettings.AskAllDraftKey, text.Length > 0 ? text : null);
                continue;
            }
            // 那場已經永久刪除的存不進去，其他的照樣存
            try { db?.SetDraft(meeting, DraftKey, text); }
            catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Error($"save draft failed: {e.SqliteErrorCode}"); }
        }
    }

    /// <summary>
    /// 一個輸入框跟草稿接起來。輸入框的「字變了」是之後才通知，換會議時不能只靠它：Show 先把上一場打的存起來，再換成這一場的
    /// </summary>
    public sealed class Field(AskDrafts drafts, Func<string> read, Action<string> write)
    {
        long? meeting;
        /// <summary>上次對過的字：輸入框沒有自己改過就不寫回去（這一場在另一個輸入框接著打過了）</summary>
        string synced = "";

        /// <summary>打的字存起來（字變了、送出、放回問題之後）</summary>
        public void Save()
        {
            if (meeting is not long id || read() == synced) return;
            drafts[id] = synced = read();
        }

        /// <summary>還沒出字就停止的那一題放回來（R161.3）；已經在打下一題的留著打的，不蓋掉（R160.22）</summary>
        public void PutBack(string question)
        {
            if (read().Trim().Length > 0) return;
            write(question);
            Save();
        }

        /// <summary>輸入框換成這一場的</summary>
        public void Show(long id)
        {
            Save();
            meeting = id;
            synced = drafts[id];
            if (read() != synced) write(synced);
        }
    }
}
