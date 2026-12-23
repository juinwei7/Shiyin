namespace Shiyin.Model;

/// <summary>
/// 錄音畫面右欄「我的筆記｜提問」的寬度（R154.7，同 Mac 的 RecordingSideWidth、M§129.1）：DIP；available 是左右兩欄加起來的寬度
/// </summary>
public static class RecordingSideWidth
{
    public const double Standard = 300;
    public const double Minimum = 260;
    /// <summary>即時逐字稿至少留這麼寬</summary>
    public const double TranscriptMinimum = 360;
    /// <summary>即時逐字稿最窄（左欄的 MinWidth）：視窗窄到一般寬也放不下時，右欄縮到逐字稿剩這麼寬</summary>
    public const double TranscriptFloor = 300;
    /// <summary>比一般寬這麼多才算「寬」（按鈕、雙擊回一般）</summary>
    public const double WideThreshold = 20;

    /// <summary>
    /// 視窗放得下的最寬：即時逐字稿留 360；兩欄加起來放不下逐字稿 300＋一般寬時，右欄縮到放得下（最窄 260）。
    /// 還沒量到兩欄的寬度時最多一般寬（同 Mac：Mac 照存的寬度排會先把視窗撐大，Windows 是先畫超出）
    /// </summary>
    public static double Maximum(double available) =>
        available > 0 ? Math.Max(Minimum, Math.Min(Math.Max(Standard, available - TranscriptMinimum - 1), available - TranscriptFloor - 1)) : Standard;

    public static double Clamped(double width, double available) => Math.Min(Math.Max(width, Minimum), Maximum(available));

    /// <summary>「寬」：兩欄各一半，至少比一般寬 120；放不下就最寬</summary>
    public static double Wide(double available) => Clamped(Math.Max(available / 2, Standard + 120), available);

    public static bool IsWide(double width) => width > Standard + WideThreshold;

    /// <summary>視窗窄到放不寬</summary>
    public static bool CanWiden(double available) => IsWide(Wide(available));

    /// <summary>雙擊分隔線、按標題列的按鈕：寬的回一般，不然變寬</summary>
    public static double Toggled(double width, double available) => IsWide(width) ? Standard : Wide(available);
}
