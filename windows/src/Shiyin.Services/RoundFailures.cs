namespace Shiyin.Services;

/// <summary>
/// 雲端紀錄同步時，某一場失敗了不擋其他場（M§117.3，同 Mac 的 RoundFailures）：記住是哪幾場（側欄的「N 場沒辦法同步」），
/// 下一輪排最後、最久沒試的先；再試也一樣的，三次之後不再試；同一段連三場都失敗，這一輪那一段就停（多半是伺服器整個有問題，不要一直打）
/// </summary>
public sealed class RoundFailures
{
    /// <summary>一輪裡一場一場做的四段：送出刪除、拉內容、推、下載錄音。同一場每一段分開記：錄音下載不了，改的字照樣上傳</summary>
    public enum Stage { Delete, Pull, Push, Audio }

    const int Limit = 3;
    /// <summary>
    /// 上一次試是失敗的：Turn 是第幾次失敗（小的是比較久沒試的），Hopeless 是再試也一樣的有幾次（三次就不再試），Reason 是給使用者看的原因。
    /// 同步在背景寫、畫面在讀：都鎖著
    /// </summary>
    readonly Dictionary<(Stage Stage, string Id), (long Turn, int Hopeless, string Reason)> failing = [];
    long turn;
    int streak;

    /// <summary>上一次試是失敗的有幾場（連同不再試的）；推、下載錄音都失敗的算一場</summary>
    public int Count { get { lock (failing) return failing.Keys.Select(f => f.Id).Distinct().Count(); } }

    /// <summary>還沒好的裡面最近一次失敗的原因（設定頁寫出來）；都好了是空的</summary>
    public string Reason { get { lock (failing) return failing.Count == 0 ? "" : failing.Values.MaxBy(f => f.Turn).Reason; } }

    public bool Contains(Stage stage, string id) { lock (failing) return failing.ContainsKey((stage, id)); }

    /// <summary>不再試了（到按「重試」、重開拾音，或 Begin 時已經不用做）</summary>
    public bool GivenUp(Stage stage, string id) { lock (failing) return GaveUp((stage, id)); }

    bool GaveUp((Stage, string) key) => failing.GetValueOrDefault(key).Hopeless >= Limit;

    /// <summary>
    /// 開始一段。回傳要試的（不含不再試的）：照原本的順序，上次失敗的排最後、最久沒試的先。不然一直壞的那幾場每一輪都排在前面，
    /// 後面的（好的、後來修好的）輪不到。
    /// whole：這就是全部要做的（拉的時候是一頁一頁來），不在裡面的不再算失敗：刪了，或是正在重新轉錄、整理，做完內容換了要重新試
    /// </summary>
    public List<T> Begin<T>(Stage stage, IEnumerable<T> items, Func<T, string> id, bool whole = true)
    {
        var list = items.ToList();
        lock (failing)
        {
            streak = 0;
            if (whole)
            {
                var ids = list.Select(id).ToHashSet();
                foreach (var gone in failing.Keys.Where(f => f.Stage == stage && !ids.Contains(f.Id)).ToList()) failing.Remove(gone);
            }
            return [.. list.Where(item => !GaveUp((stage, id(item)))).OrderBy(item => failing.GetValueOrDefault((stage, id(item))).Turn)];   // 沒失敗的是 0
        }
    }

    public void Succeeded(Stage stage, string id)
    {
        lock (failing)
        {
            streak = 0;
            failing.Remove((stage, id));
        }
    }

    /// <summary>
    /// 這一場失敗了。retry：下一輪再試可能就好了（不是的話，三次之後不再試）。
    /// true：接著做下一場；false：連三場都失敗，這一輪這一段停
    /// </summary>
    public bool Failed(Stage stage, string id, bool retry, string reason = "")
    {
        lock (failing)
        {
            failing[(stage, id)] = (++turn, failing.GetValueOrDefault((stage, id)).Hopeless + (retry ? 0 : 1), reason);
            return ++streak < Limit;
        }
    }

    /// <summary>不用做了（別台刪掉了、這台已經是新的）、換了一份（雲端的錄音）：不再算失敗，不算這一段做成了一場</summary>
    public void Forget(Stage stage, string id) { lock (failing) failing.Remove((stage, id)); }

    public void Clear()
    {
        lock (failing)
        {
            streak = 0;
            failing.Clear();
        }
    }
}
