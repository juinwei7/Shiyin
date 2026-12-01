namespace Shiyin.Services;

/// <summary>
/// 合併重讀的時機（主視窗的 MainState，M§21.12）：變動進來後安靜 quiet 才重讀；一直有新的變動進來時，從第一個算起最多等 maxWait
/// （原本每個變動都把計時器往後延，變動來得比 quiet 密的時候畫面一直不重讀）。
/// 這裡只算時間，計時器在 MainState；時間是毫秒（Environment.TickCount64）
/// </summary>
public sealed class ReloadDebounce(long quietMs = 150, long maxWaitMs = 500)
{
    long? since;

    /// <summary>有變動進來。true：計時器重新開始等 quiet；false：再延就超過 maxWait，讓已經在跑的計時器照原本的時間到</summary>
    public bool Extend(long nowMs)
    {
        if (since is not long first)
        {
            since = nowMs;
            return true;
        }
        return nowMs + quietMs <= first + maxWaitMs;
    }

    /// <summary>重讀了：下一個變動重新算</summary>
    public void Flushed() => since = null;
}
