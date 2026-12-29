namespace Shiyin.Model;

/// <summary>
/// 錄音中的即時逐字稿跟著最新（R2.2），規則同 Mac 的 LiveFollow（M§25.4）：往上捲就不跟，捲回最底下再跟；字變多、變少、重新換行造成的位移不算。
/// 還在捲就要算，不能等捲完：有人一直在講話時一秒好幾次新的字，捲到一半剛好進來一次就被拉回最新（W§11.98）
/// </summary>
public sealed class LiveFollow
{
    /// <summary>離底部多少以內還算在最底下</summary>
    const double Slack = 40;
    /// <summary>剛開始捲之後這段時間（毫秒）先不拉：畫面下一格才開始動，這時拉一次，那一下就不見了</summary>
    const long Grace = 300;

    (double Offset, double Content)? last;
    long? touched;

    public bool Following { get; private set; } = true;

    /// <summary>捲動位置變了（還在捲也算）。offset：捲了多少；content：內容多高；viewport：看得到多高</summary>
    public void Moved(double offset, double content, double viewport)
    {
        var up = last is var (before, height) && offset < before - 1 && content >= height;
        // 正往上離開最底下的前幾格不算「回到最底下」：點出處捲上去時已經說好不跟了
        if (offset + viewport >= content - Slack) Following |= !up;
        else if (up) Following = false;
        last = (offset, content);
    }

    /// <summary>使用者剛開始捲：往上滾一格滾輪、手指或觸控板開始拖。now：毫秒</summary>
    public void Touched(long now) => touched = now;

    /// <summary>有新的字進來：要不要捲到最底下</summary>
    public bool ShouldScroll(long now) => Following && !(touched is long at && now - at < Grace);

    /// <summary>按了「回到最新」、換了一場錄音</summary>
    public void Resume() => (Following, touched) = (true, null);

    /// <summary>點了錄音中回答的出處：捲到那一句，先不跟</summary>
    public void Stop() => Following = false;
}
