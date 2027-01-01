using System.Runtime;

namespace Shiyin.Services;

/// <summary>
/// 主執行緒在換畫面的那一小段時間，請 .NET 先不要做完整回收（design-windows §11.106、D310）。
/// 完整回收時 WinUI 會把登記在案的元件走一遍；內建控制項裡包著另一個元件的那種（錄音按鈕的箭頭、選單按鈕、進度環）拆掉時，
/// 外層的記憶體已經還了、裡面那個還在名單上，別的執行緒剛好在這時候做完整回收（上傳錄音要一塊 8 MB 的緩衝就會）會走到它，
/// 整個 app 直接結束（0xc0000409，2027-01-01 在虛擬機同步雲端紀錄時）。
/// 這段時間裡的完整回收會降成小的，不走那份名單；放開之後照常。可以一層包一層，最外面那層結束才放開。
/// 最多半秒就先放開：一直不做完整回收，別的執行緒又一直要大塊的記憶體，會把記憶體用完
/// </summary>
public static class FullCollections
{
    static int depth;
    /// <summary>平常的模式。只讀一次：放開時讀當下的話，兩個執行緒錯開時會把「不做」當成平常的，之後就一直不做了</summary>
    static readonly GCLatencyMode usual = GCSettings.LatencyMode;
    public static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(500);
    static readonly Timer tooLong = new(_ => GCSettings.LatencyMode = usual);

#if DEBUG
    /// <summary>gcstress … off：不保護，對照用</summary>
    public static bool DebugOff;
#endif

    public static Scope Hold()
    {
#if DEBUG
        if (DebugOff) return new Scope(held: false);
#endif
        if (Interlocked.Increment(ref depth) == 1)
        {
            tooLong.Change(Longest, Timeout.InfiniteTimeSpan);
            GCSettings.LatencyMode = GCLatencyMode.LowLatency;
        }
        return new Scope(held: true);
    }

    public readonly struct Scope(bool held) : IDisposable
    {
        public void Dispose()
        {
            if (!held || Interlocked.Decrement(ref depth) != 0) return;
            tooLong.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            GCSettings.LatencyMode = usual;
        }
    }
}
