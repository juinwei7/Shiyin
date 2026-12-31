namespace Shiyin.Services;

/// <summary>
/// 好幾個設定合成一個開關時怎麼顯示（R181.4、M§150.3，同 Mac 的 MergedSwitch）。每個設定存的鍵都不變，畫面上只有一個開關：
/// 按下去全部一起開、一起關；以前只關掉其中幾個的人照舊，開關下面寫出關掉的是哪幾個
/// </summary>
public static class MergedSwitch
{
    /// <summary>有任何一個開著就顯示開</summary>
    public static bool IsOn(IReadOnlyList<bool> values) => values.Contains(true);

    /// <summary>只關掉一部分時，關著的是第幾個；全開、全關都沒有（開關自己就說得清楚）</summary>
    public static List<int> Off(IReadOnlyList<bool> values) => IsOn(values) ? [.. Enumerable.Range(0, values.Count).Where(i => !values[i])] : [];
}
