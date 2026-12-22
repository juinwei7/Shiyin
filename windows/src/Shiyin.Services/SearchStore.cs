using Shiyin.Data;

namespace Shiyin.Services;

/// <summary>
/// 全文搜尋的狀態（同 Mac 的 SearchStore，R9.1、M§118.2）：打的字、結果、結果是哪一次查的。
/// 停 0.2 秒沒再打字才查、在背景查：中文一兩個字走全表的 LIKE，逐字稿多了每個按鍵都在 UI 執行緒查會頓。
/// 只認查的函式和怎麼回到 UI 執行緒（post），不認 AppController：可以單獨測。Set、Refresh 和 post 要在同一個執行緒
/// </summary>
public sealed class SearchStore(Func<string, List<SearchHit>> search, Action<Action> post)
{
    int generation;

    /// <summary>停多久沒再打字才查</summary>
    public TimeSpan Delay { get; init; } = TimeSpan.FromMilliseconds(200);

    public string Query { get; private set; } = "";
    public List<SearchHit> Results { get; private set; } = [];
    /// <summary>Results 是哪一次查的</summary>
    public string SearchedQuery { get; private set; } = "";
    public bool IsActive => Query.Trim().Length > 0;
    /// <summary>還在等、還在查：Results 是上一次的，畫面不說「找不到」</summary>
    public bool IsPending => IsActive && SearchedQuery != Query;

    /// <summary>背景查完、結果換了（在 post 的執行緒）；Set 當下的變化由呼叫的人自己重畫</summary>
    public event Action? Changed;

    /// <summary>打的字變了：清空馬上清，查到一半的結果不用</summary>
    public void Set(string query)
    {
        if (query == Query) return;
        Query = query;
        var current = Interlocked.Increment(ref generation);
        if (!IsActive)
        {
            Results = [];
            SearchedQuery = query;
            return;
        }
        _ = Run(query, current, Delay);
    }

    /// <summary>資料改了（改名、移到垃圾桶、轉錄好了）：同一個字在背景重查，結果一樣就不通知；還在等的那次本來就會查到新的</summary>
    public void Refresh()
    {
        if (!IsActive || IsPending) return;
        _ = Run(Query, Interlocked.Increment(ref generation), TimeSpan.Zero);
    }

    async Task Run(string query, int current, TimeSpan delay)
    {
        if (delay > TimeSpan.Zero) await Task.Delay(delay).ConfigureAwait(false);
        if (Volatile.Read(ref generation) != current) return;
        var hits = await Task.Run(() =>
        {
            try { return search(query); }
            catch (Microsoft.Data.Sqlite.SqliteException e)
            {
                Log.Error($"search failed: {e.SqliteErrorCode}");
                return [];
            }
        }).ConfigureAwait(false);
        post(() =>
        {
            if (generation != current) return;
            var same = SearchedQuery == query && Results.SequenceEqual(hits);
            (Results, SearchedQuery) = (hits, query);
            if (!same) Changed?.Invoke();
        });
    }
}
