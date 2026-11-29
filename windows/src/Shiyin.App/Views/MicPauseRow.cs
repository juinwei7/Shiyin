using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.App.Views;

/// <summary>
/// 逐字稿裡麥克風暫停的一列（R116.7、M§90.2）：時間欄是暫停開始的時間，接斜線的麥克風和灰字；
/// 寬度、間距跟著那一份逐字稿的時間欄（逐字稿 58、14，即時逐字稿 52、12）
/// </summary>
public static class MicPauseRow
{
    public static FrameworkElement Make(MicPause pause, double timeWidth, double spacing, Thickness padding)
    {
        var time = Ui.Text(TimeFormat.String(pause.Start), Ui.C(13), color: Ui.Tertiary, wrap: false);
        time.Width = Ui.C(timeWidth);
        time.TextAlignment = TextAlignment.Right;
        // 視窗窄時字換行，圖示對齊第一行
        var icon = new FontIcon { Glyph = MicrophoneMenu.MicOffGlyph, FontSize = Ui.C(13), Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) };
        var label = Ui.Split(icon, Ui.Text(Text(pause), Ui.C(13), color: Ui.Secondary), 6);
        var row = Ui.Split(time, label, spacing);
        row.Padding = padding;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{TimeFormat.String(pause.Start)} {Text(pause)}");
        return row;
    }

    /// <summary>已經繼續的寫到幾點（同一行的時間欄已經有開始時間）；錄音中還沒繼續的只寫暫停中</summary>
    public static string Text(MicPause pause) => pause.End is double end
        ? L.F("到 %@ 麥克風暫停中，只錄電腦聲音", TimeFormat.String(end))
        : L.T("麥克風暫停中，只錄電腦聲音");
}
