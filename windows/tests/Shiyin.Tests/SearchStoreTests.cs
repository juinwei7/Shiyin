using Shiyin.Data;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>全文搜尋的狀態（M§118.2，同 Mac 的 SearchStoreTests）：延後、放背景、只留最後一次的結果</summary>
public sealed class SearchStoreTests
{
    readonly Lock gate = new();
    readonly List<string> asked = [];
    int posts;
    string text = "匯出功能先做";

    List<SearchHit> Find(string query)
    {
        lock (gate)
        {
            asked.Add(query);
            return text.Contains(query, StringComparison.Ordinal) ? [new SearchHit(1, SearchKind.Segment, 7, text)] : [];
        }
    }

    // 測試沒有 UI 執行緒：查完在背景直接換，用 gate 擋著
    SearchStore Store(int delay = 50) => new(Find, action => { lock (gate) { action(); posts++; } }) { Delay = TimeSpan.FromMilliseconds(delay) };

    T Locked<T>(Func<T> read) { lock (gate) return read(); }

    [Fact]
    public async Task SearchesAfterTheDelayAndKeepsOnlyTheLastQuery()
    {
        var store = Store();
        foreach (var query in new[] { "匯", "沒有這個", "匯出" }) lock (gate) store.Set(query);
        // 剛打完：還沒查，結果是上一次的（空的），畫面靠 IsPending 不說「找不到」
        Assert.True(Locked(() => store.IsPending));
        await Eventually(() => Locked(() => !store.IsPending));
        Assert.Equal(["匯出"], Locked(() => asked.ToList()));
        Assert.Equal(7, Locked(() => store.Results.Single().Ref));
        Assert.Equal("匯出", store.SearchedQuery);
    }

    [Fact]
    public async Task ClearingIsImmediateAndDropsTheRunningSearch()
    {
        var store = Store(delay: 0);
        lock (gate) store.Set("匯出");
        await Eventually(() => Locked(() => store.Results.Count == 1));
        lock (gate)
        {
            store.Set("功能");
            store.Set("");
            Assert.Empty(store.Results);
            Assert.False(store.IsActive);
            Assert.False(store.IsPending);
        }
        await Task.Delay(150);
        Assert.Empty(Locked(() => store.Results));
    }

    [Fact]
    public async Task RefreshOnlyNotifiesWhenTheResultsChange()
    {
        var store = Store(delay: 0);
        var changes = 0;
        store.Changed += () => changes++;
        lock (gate) store.Set("匯出");
        await Eventually(() => Locked(() => posts == 1 && changes == 1));
        lock (gate) store.Refresh();
        await Eventually(() => Locked(() => posts == 2));
        Assert.Equal(1, Locked(() => changes));
        lock (gate)
        {
            text = "匯出功能晚點做";
            store.Refresh();
            // 還在重查的時候照舊顯示原本的，不說「找不到」
            Assert.False(store.IsPending);
            Assert.Single(store.Results);
        }
        await Eventually(() => Locked(() => changes == 2));
        Assert.Equal("匯出功能晚點做", store.Results.Single().Snippet);
    }
}
