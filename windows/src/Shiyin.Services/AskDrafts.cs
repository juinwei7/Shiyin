namespace Shiyin.Services;

/// <summary>
/// 提問打到一半、還沒送出的字（R160.22、M§140，同 Mac 的 askDrafts）：每場會議一格，「問所有會議」是 0；只在記憶體。
/// 錄音中的提問和會議頁的提問是同一格，停止錄音後接著打
/// </summary>
public sealed class AskDrafts
{
    public const long All = 0;
    readonly Dictionary<long, string> texts = [];

    public string this[long meeting]
    {
        get => texts.GetValueOrDefault(meeting, "");
        set { if (value.Length == 0) texts.Remove(meeting); else texts[meeting] = value; }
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
