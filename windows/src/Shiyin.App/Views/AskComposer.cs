using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Localization;

namespace Shiyin.App.Views;

/// <summary>
/// 提問的輸入框（R154.8，同 Mac 的 AskComposer、M§129.1）：錄音中、會議頁、問所有會議共用。輸入框獨佔一行，
/// 送出是框內右下角的圓形 ↑（Enter 送出）；minLines 是最少幾行高（錄音中的右欄窄，兩行起），字多時長到 8 行再捲動
/// </summary>
static class AskComposer
{
    /// <summary>字 15 的一行高（Sheet.Field）</summary>
    const double LineHeight = 21;
    /// <summary>Sheet.Field 的上下內距加框</summary>
    const double Chrome = 8 + 8 + 2;

    /// <summary>輸入框的樣子：同一種框（Sheet.Field），右邊留出送出的位置；主題換了重給（Sheet.Field 會蓋掉內距）</summary>
    public static void StyleInput(TextBox input, int minLines)
    {
        Sheet.Field(input);
        input.TextWrapping = TextWrapping.Wrap;
        input.AcceptsReturn = false;
        var p = input.Padding;
        input.Padding = new Thickness(p.Left, p.Top, 40, p.Bottom);
        input.MinHeight = minLines > 1 ? minLines * LineHeight + Chrome : 0;
        input.MaxHeight = 8 * LineHeight + Chrome;
    }

    /// <summary>送出的樣子：主要按鈕的顏色（Sheet.Pill），26 的圓形、↑；主題換了重給（Pill 是給的時候決定顏色）</summary>
    public static void StyleSend(Button send)
    {
        send.Content = new FontIcon { Glyph = "\uE74A", FontSize = 12 };
        Sheet.Pill(send, Sheet.Kind.Primary);
        send.MinWidth = 0;
        send.MinHeight = 0;
        send.Width = 26;
        send.Height = 26;
        send.Padding = new Thickness(0);
        send.CornerRadius = new CornerRadius(13);
        send.HorizontalAlignment = HorizontalAlignment.Right;
        send.VerticalAlignment = VerticalAlignment.Bottom;
        send.Margin = new Thickness(0, 0, 7, 6);
        AutomationProperties.SetName(send, L.T("提問"));
        ToolTipService.SetToolTip(send, L.T("提問"));
    }

    sealed class Binding
    {
        public Button? Send;
        public Func<bool> Allowed = () => true;
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, Binding> bindings = new();

    /// <summary>
    /// 送出能不能按（同 Mac：空的、不能問、正在回答時停用）：allowed 是空白以外的條件。同一個輸入框只掛一次 TextChanged
    ///（會議頁的輸入列會重建、送出換新的，輸入框一直是同一個）
    /// </summary>
    public static void Bind(TextBox input, Button send, Func<bool> allowed)
    {
        if (!bindings.TryGetValue(input, out var binding))
        {
            binding = new Binding();
            bindings.Add(input, binding);
            input.TextChanged += (_, _) => Update(input, binding);
        }
        binding.Send = send;
        binding.Allowed = allowed;
        Update(input, binding);
    }

    /// <summary>這個輸入框現在配的送出（Bind 給的，還沒有是 null）：輸入列重建前看焦點在不在它上面</summary>
    public static Button? SendOf(TextBox input) => bindings.TryGetValue(input, out var binding) ? binding.Send : null;

    /// <summary>allowed 的條件變了（不能問的原因、正在回答）：重新算一次</summary>
    public static void Refresh(TextBox input)
    {
        if (bindings.TryGetValue(input, out var binding)) Update(input, binding);
    }

    static void Update(TextBox input, Binding binding)
    {
        if (binding.Send is { } send) send.IsEnabled = binding.Allowed() && !string.IsNullOrWhiteSpace(input.Text);
    }

    /// <summary>框和右下角的送出疊在一起（輸入框、送出一直用同一個的話，先從上一個地方拿下來再給）</summary>
    public static Grid Wrap(TextBox input, Button send, int minLines)
    {
        StyleInput(input, minLines);
        StyleSend(send);
        return new Grid { Children = { input, send } };
    }
}

/// <summary>右欄左邊的分隔線上的拖曳區（R154.7）：滑過游標是左右箭頭（ProtectedCursor 只有子類別能設）</summary>
sealed partial class ColumnResizeHandle : Grid
{
    public ColumnResizeHandle()
    {
        Width = 8;
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
    }

    long lastPress = -1;
    Windows.Foundation.Point lastPoint;

    /// <summary>
    /// 這一下是不是雙擊的第二下：按下就搶指標（拖曳要），系統的 DoubleTapped 不會來，自己看兩下的間隔（系統的雙擊時間）和位置（差 4 以內）。
    /// 第三下重新算
    /// </summary>
    public bool IsSecondPress(Windows.Foundation.Point at)
    {
        var now = Environment.TickCount64;
        var second = lastPress >= 0 && now - lastPress <= GetDoubleClickTime() && Math.Abs(at.X - lastPoint.X) <= 4 && Math.Abs(at.Y - lastPoint.Y) <= 4;
        lastPress = second ? -1 : now;
        lastPoint = at;
        return second;
    }

    /// <summary>拖動了：下一下不算雙擊</summary>
    public void ForgetPress() => lastPress = -1;

    [LibraryImport("user32.dll")]
    private static partial uint GetDoubleClickTime();
}
