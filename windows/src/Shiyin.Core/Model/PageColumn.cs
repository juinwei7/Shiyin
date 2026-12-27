namespace Shiyin.Model;

/// <summary>
/// 內容欄（R175、W§11.93，同 Mac 的 PageColumn、M§147）：右邊每一頁的內容跟著視窗變寬，整欄（含左右內距）最寬 MaxWidth × 文字大小；
/// 視窗再寬就置中。同一頁的標題、分頁、搜尋列、提示條、內容都放進同一欄，左右兩邊才對得齊。DIP
/// </summary>
public static class PageColumn
{
    /// <summary>整欄最寬多少（文字大小是「標準」時）</summary>
    public const double MaxWidth = 1000;

    /// <summary>欄裡的內容（不含左右內距）最寬多少：內距算在欄寬裡，所以內距不同的列外緣是同一條線</summary>
    public static double ContentWidth(double scale, double padding, double maxWidth = MaxWidth) => Math.Max(0, maxWidth * scale - padding * 2);
}
