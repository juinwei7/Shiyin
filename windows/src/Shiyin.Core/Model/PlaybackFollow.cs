namespace Shiyin.Model;

/// <summary>
/// 播放跟隨（R20.3.2、M§21.12、W§11.97）：播到下一句就捲過去；使用者把正在播的那一句捲出畫面（往前、往後看）就先不跟，
/// 右下角出現「回到播放位置」，按了、自己捲回來、換了播放位置再繼續跟。規則同 Mac 的 PlaybackFollow
/// </summary>
public sealed class PlaybackFollow
{
    /// <summary>捲過去之後這段時間內不判斷：清單還沒排好，那一句還量不到</summary>
    const long Settle = 600;
    /// <summary>
    /// 跳過去之後這段時間內開始播，都捲過去：按了時間點，MediaPlayer 晚一點才開始播（中間是「緩衝中」）；切回這一頁時清單還沒排好。
    /// 跳了這麼久還沒到那裡就不等了（在別的分頁跳的，切過來時已經播過去）
    /// </summary>
    const long Pending = 2000;
    /// <summary>播放時間跟上次差這麼多秒，就不是播到下一句</summary>
    const double Gap = 1.5;

    /// <summary>上次問的時候：播放時間、那時的那一句</summary>
    double? lastTime;
    long? lastId;
    /// <summary>Player 跳了幾次：上次看到的（和那時的時間）、已經處理好的</summary>
    int seenSeeks, handledSeeks;
    long seenAt;
    /// <summary>上一次跟的那一句</summary>
    long? followed;
    /// <summary>什麼時候換了播放位置、自己捲過去、帶使用者去看別的地方（還沒處理的）</summary>
    long? jumpedAt, scrolledAt, lookedAt;
    /// <summary>使用者捲走了：暫停、改字的時候留著，回來照舊不跟</summary>
    bool away;
    /// <summary>現在有一句可以跟（在播、沒在改字、列在清單裡）</summary>
    bool active;

    /// <summary>出現「回到播放位置」</summary>
    public bool Away => active && away;

    /// <summary>這一列算不算看得到：三成以上（同 Mac 的 threshold: 0.3）；比清單還高的長句佔到清單的三成就算</summary>
    public static bool IsShown(double top, double height, double viewport) =>
        height > 0 && viewport > 0 && Math.Min(top + height, viewport) - Math.Max(top, 0) >= 0.3 * Math.Min(height, viewport);

    /// <summary>換了會議</summary>
    public void Reset() => (lastTime, lastId, followed, jumpedAt, scrolledAt, lookedAt, away, active) = (null, null, null, null, null, null, false, false);

    /// <summary>
    /// 是不是換了播放位置（時間軸、時間點），不是播到下一句。id：time 那時的那一句；seeks、target：Player 跳了幾次、最後一次跳到幾秒。
    /// 跳到正在播的同一句也算（再按一次同一個重點標記，那一句可能已經被捲出畫面，GitHub #68）；MediaPlayer 晚一點才到新的位置，還沒到先不算，不然會先捲回原本那一句。
    /// 換到別句時也看時間差（播完從頭播、剛切回這一頁）；同一句不看：畫面卡一下也會差很多，不能把使用者捲走的拉回來（同 Mac 的 PlaybackFollower）。
    /// 沒有那一句（沒在播、時間是 0）不記：錄音壓縮好換檔案時會先歸零，再接回原本的位置
    /// </summary>
    public bool Jumped(long now, long? id, double time, int seeks, double target)
    {
        if (seeks != seenSeeks) (seenSeeks, seenAt) = (seeks, now);
        var sought = seeks != handledSeeks && Math.Abs(time - target) <= Gap;
        if (sought || now - seenAt > Pending) handledSeeks = seeks;
        if (id is null) return sought;
        var jumped = sought || (!Looking(now) && id != lastId && (lastTime is not double last || Math.Abs(time - last) > Gap));
        (lastId, lastTime) = (id, time);
        return jumped;
    }

    /// <summary>
    /// 帶使用者去看別的地方（點出處、「跳到第一處」、搜尋的上一個、下一個）：不要馬上又捲回正在播的那一句，就算剛切到這一頁、為了露出那一句取消了篩選。
    /// 之前的跳轉都不算了；之後再跳才算（搜尋結果點進來，接著會跳到那一句的時間）
    /// </summary>
    public void Look(long now, int seeks) => (lookedAt, jumpedAt, seenSeeks, handledSeeks) = (now, null, seeks, seeks);

    /// <summary>剛帶去看別的地方，還沒看正在播的那一句在不在畫面上</summary>
    bool Looking(long now) => lookedAt is long at && now - at <= Pending;

    /// <summary>
    /// 不是使用者捲的，是清單自己變了（視窗大小、打開「我的筆記」、文字大小、換篩選、原文／精簡）：正在跟的照樣跟。
    /// 清單捲到剛好露出正在播的那一句（在最下面），矮一點就看不到，不能當成使用者捲走的
    /// </summary>
    public void Relayout(long now)
    {
        if (active && !away && !Looking(now)) jumpedAt = now;
    }

    /// <summary>按了「回到播放位置」</summary>
    public void Return(long now) => (away, jumpedAt) = (false, now);

    /// <summary>
    /// 播放中每 0.2 秒一次，回傳要不要捲到那一句。now：毫秒；playing：正在播的那一句，沒在播、正在改字、清單還沒排好是 null；
    /// jumped：換了播放位置（時間軸、時間點），不是播到下一句；isShown：看不看得到，沒列在清單裡（說話者篩選、精簡版藏起來）是 null
    /// </summary>
    public bool Step(long now, long? playing, bool jumped, Func<long, bool?> isShown)
    {
        if (jumped) jumpedAt = now;
        active = false;
        if (playing is not long id) return false;
        if (isShown(id) is not bool shown)
        {
            // 跳到沒列出來的句子：記著，播到列著的那一句再捲過去（同 Mac）
            if (jumpedAt is long hidden && now - hidden <= Pending) jumpedAt = now;
            return false;
        }
        active = true;
        var jump = jumpedAt is long at && now - at <= Pending;
        jumpedAt = null;
        if (!jump && Looking(now))
        {
            // 等清單排好再看：正在播的那一句也在畫面上就接著跟，不在就是捲走了
            if (now - lookedAt < Settle) return false;
            (lookedAt, followed, away) = (null, id, !shown);
            return false;
        }
        lookedAt = null;
        var previous = followed;
        followed = id;
        // 播到下一句時，上一句、這一句都不在畫面上，就是使用者捲走了。上一句已經不在清單裡（換了篩選）就照原本的
        var left = previous is long last && !(isShown(last) ?? !away);
        if (jump || (id != previous && (shown || !left)))
        {
            away = false;
            scrolledAt = now;
            return true;
        }
        if (id == previous && scrolledAt is long scrolled && now - scrolled < Settle) return false;
        away = !shown;
        return false;
    }
}
