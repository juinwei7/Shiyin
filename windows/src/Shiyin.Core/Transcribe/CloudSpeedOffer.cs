namespace Shiyin.Transcribe;

/// <summary>
/// 這台電腦轉得慢時推薦用拾音雲端轉錄（R176、M§148.1、design-windows §11.95）：什麼時候出現、收不收得下。純函式，判斷表在單元測試。
/// 只看實際的剩餘時間，不看處理器、顯示卡的型號（同樣是 Intel 內顯，有的用得上、有的只能用 CPU）
/// </summary>
public static class CloudSpeedOffer
{
    /// <summary>還要這麼久才推薦</summary>
    public static readonly TimeSpan DefaultThreshold = TimeSpan.FromMinutes(15);

    /// <summary>
    /// 方案收不收得下：一場最長幾分鐘、這個月還剩幾分鐘，null 是不限。整個是 null 表示不知道（舊的雲端沒給、還沒問到）：不推薦按了會被退回的東西
    /// </summary>
    public sealed record Room(long? MaxMeetingMinutes, long? MinutesLeft);

    public enum Fit { Fits, TooLong, NotEnough }

    public static Fit FitOf(double seconds, Room room)
    {
        if (room.MaxMeetingMinutes is long max && seconds > max * 60) return Fit.TooLong;
        if (room.MinutesLeft is long left && seconds > left * 60) return Fit.NotEnough;
        return Fit.Fits;
    }

    /// <summary>這場會用掉幾分鐘（不滿一分鐘算一分鐘）</summary>
    public static long Minutes(double seconds) => Math.Max(1, (long)Math.Ceiling(seconds / 60));

    /// <summary>
    /// 慢到要推薦（R176.1）：還要 threshold 以上才出現；出現之後剩不到三分之一（預設 5 分鐘）才收，不在門檻上下閃。
    /// 進度還算不出剩餘時間時（載入模型、檢查顯示卡、走不到 3%）沒有
    /// </summary>
    public static bool IsSlow(TimeSpan? remaining, bool shown, TimeSpan threshold) =>
        remaining is { } left && left >= (shown ? threshold / 3 : threshold);

    /// <summary>
    /// 出現的條件，全部成立才顯示。這幾個先看（不用問雲端）：在這台電腦轉錄、夠慢、沒按過「不用」、不是公司的帳號、有網路
    /// </summary>
    /// <param name="here">正在這台電腦轉錄，而且這場沒有從雲端改回來過</param>
    /// <param name="cloud">拾音雲端開放、沒登入公司的伺服器、登入沒有失效</param>
    public static bool Wanted(bool here, bool slow, bool dismissed, bool cloud, bool offline) => here && slow && !dismissed && cloud && !offline;

    /// <summary>再看雲端收不收得下：長度知道、會議語言雲端支援、方案放得下</summary>
    public static bool Accepts(double? seconds, bool? language, Room? room) =>
        seconds is > 0 and double length && language == true && room is not null && FitOf(length, room) == Fit.Fits;
}
