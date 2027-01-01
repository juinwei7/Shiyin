namespace Shiyin.Model;

/// <summary>逐字稿一次選好幾句（R182、M§151）：選了哪幾句、Shift 從哪一句算起。規則同 Mac 的 SentenceSelection（標準答案 util/selection.json）</summary>
public sealed class SentenceSelection
{
    HashSet<long> ids = [];
    /// <summary>Shift 從這一句算起（最近一次單獨點的），那時候選著的</summary>
    long? anchor;
    HashSet<long> before = [];

    /// <summary>選取中：點一句就是加入、拿掉。右鍵「選取多句」或 Ctrl 點一句開始，Esc、✕、做完一件事結束</summary>
    public bool IsOn { get; private set; }
    public IReadOnlySet<long> Ids => ids;

    /// <summary>開始選，先選這一句</summary>
    public void Start(long id)
    {
        IsOn = true;
        Set([.. ids, id], id);
    }

    /// <summary>點一句：加入或拿掉。拿掉最後一句時，Ctrl 點的（還沒開始選之前的操作）就結束，直接點的留在選取中（要換別句）</summary>
    public void Toggle(long id, bool endsWhenEmpty = false)
    {
        IsOn = true;
        var next = new HashSet<long>(ids);
        if (!next.Remove(id)) next.Add(id);
        Set(next, id);
        if (ids.Count == 0 && endsWhenEmpty) End();
    }

    /// <summary>Shift 點：從上一次單獨點的那一句選到這一句（照畫面上的順序）。接著再 Shift 點別句是換掉這一段，不是一直加</summary>
    public void Extend(long id, IReadOnlyList<long> listed)
    {
        int a = -1, b = -1;
        for (var i = 0; i < listed.Count; i++)
        {
            if (listed[i] == anchor) a = i;
            if (listed[i] == id) b = i;
        }
        if (a < 0 || b < 0)
        {
            Start(id);
            return;
        }
        IsOn = true;
        ids = [.. before, .. listed.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1)];
    }

    /// <summary>畫面上列出來的全部</summary>
    public void SelectAll(IReadOnlyList<long> listed)
    {
        if (listed.Count == 0) return;
        IsOn = true;
        Set([.. ids, .. listed], anchor);
    }

    /// <summary>列出來的換了（說話者篩選、原文／精簡、刪掉、重新轉錄）：看不到的不算選著，不然會動到看不見的句子</summary>
    public void Keep(IReadOnlySet<long> listed)
    {
        if (!IsOn) return;
        if (listed.Count == 0)
        {
            End();
            return;
        }
        ids.IntersectWith(listed);
        before.IntersectWith(listed);
        if (anchor is long id && !listed.Contains(id)) anchor = null;
    }

    public void End() => (IsOn, ids, before, anchor) = (false, [], [], null);

    void Set(HashSet<long> next, long? id) => (ids, before, anchor) = (next, [.. next], id);

    /// <summary>拷貝（R182.6）：一句一行，前面寫說話者的名字（沒有辨識說話者的只有字）；只有一句時只有字</summary>
    public static string Copied(IReadOnlyList<(string? Speaker, string Text)> lines, string colon) => lines.Count == 1 ? lines[0].Text
        : string.Join("\n", lines.Select(line => line.Speaker is { } speaker ? speaker + colon + line.Text : line.Text));
}
