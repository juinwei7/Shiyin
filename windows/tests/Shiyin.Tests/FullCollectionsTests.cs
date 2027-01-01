using System.Runtime;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>換畫面的那一小段時間不做完整回收（design-windows §11.106、D310）</summary>
public class FullCollectionsTests
{
    /// <summary>別的執行緒要 10 塊 8 MB 的記憶體（同上傳錄音的緩衝），這段時間做了幾次完整回收</summary>
    static int CollectionsWhileAllocating()
    {
        var before = GC.CollectionCount(2);
        Task.Run(() => { for (var i = 0; i < 10; i++) GC.KeepAlive(new byte[8 * 1024 * 1024]); }).Wait();
        return GC.CollectionCount(2) - before;
    }

    /// <summary>電腦很忙、停超過半秒會自己先放開：三次裡有一次成立就算</summary>
    static void OnceInThree(Func<bool> check) => Assert.Contains(Enumerable.Range(0, 3), _ => check());

    [Fact]
    public void LargeBlocksOnAnotherThreadWaitUntilTheScreenIsDone()
    {
        Assert.True(CollectionsWhileAllocating() > 0);
        OnceInThree(() =>
        {
            using var held = FullCollections.Hold();
            return CollectionsWhileAllocating() == 0;
        });
        Assert.True(CollectionsWhileAllocating() > 0);
    }

    [Fact]
    public void OnlyTheOutermostOneLetsGo()
    {
        var usual = GCSettings.LatencyMode;
        OnceInThree(() =>
        {
            using var outer = FullCollections.Hold();
            using (FullCollections.Hold()) { }
            return GCSettings.LatencyMode == GCLatencyMode.LowLatency;
        });
        Assert.Equal(usual, GCSettings.LatencyMode);
        // 畫到一半丟例外也要放開
        void Fails()
        {
            using var held = FullCollections.Hold();
            throw new InvalidOperationException();
        }
        Assert.Throws<InvalidOperationException>(Fails);
        Assert.Equal(usual, GCSettings.LatencyMode);
    }

    /// <summary>放太久（畫面卡住、很重的一頁）自己先放開：一直不做，別的執行緒會把記憶體用完（2027-01-01 放大測試時 OutOfMemory）</summary>
    [Fact]
    public void LetsGoByItselfWhenHeldTooLong()
    {
        var usual = GCSettings.LatencyMode;
        using (FullCollections.Hold())
        {
            Assert.True(SpinWait.SpinUntil(() => GCSettings.LatencyMode == usual, TimeSpan.FromSeconds(10)));
            // 已經放開了，裡面又來一層也不會再擋
            using (FullCollections.Hold()) Assert.Equal(usual, GCSettings.LatencyMode);
        }
        Assert.Equal(usual, GCSettings.LatencyMode);
        OnceInThree(() =>
        {
            using var again = FullCollections.Hold();
            return GCSettings.LatencyMode == GCLatencyMode.LowLatency;
        });
    }
}
