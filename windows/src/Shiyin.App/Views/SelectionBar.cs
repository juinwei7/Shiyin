using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Shiyin.Localization;

namespace Shiyin.App.Views;

/// <summary>
/// 選取中浮在逐字稿下面的那一條（R182.3、M§151.3、design-windows §11.102）：已選幾句、拷貝、是誰說的、刪除、結束。
/// 樣子同自己畫的選單（MenuLook）：不透明的底、圓角 14、細框、陰影
/// </summary>
public sealed class SelectionBar(Action copy, Action<MenuFlyout> speakers, Action delete, Action end)
{
    /// <summary>這一條和它上下的空白：清單最後要多留這麼多，最後幾句才捲得到它上面</summary>
    public const double Space = 52;

    readonly Border root = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 14),
        CornerRadius = new CornerRadius(14), Padding = new Thickness(5), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed,
        Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 24),
    };
    readonly DispatcherTimer copiedTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    TextBlock label = new();
    List<Button> actions = [];
    (TextBlock Text, FontIcon Icon)? copying;
    /// <summary>上次照什麼建的（有沒有說話者、深淺色）：一樣就只換數字</summary>
    string? look;

    public FrameworkElement Root => root;

    public void Show(int count, bool hasSpeakers)
    {
        var key = $"{hasSpeakers}|{Ui.ThemeKey}";
        if (key != look) Build(hasSpeakers);
        look = key;
        var text = count == 0 ? L.T("點一下要選的句子") : L.F("已選 %lld 句", count);
        if (label.Text != text)
        {
            label.Text = text;
            label.Foreground = count == 0 ? Ui.Secondary : Ui.Primary;
            // 點的是句子，螢幕閱讀器不會唸到這裡變了
            if (FrameworkElementAutomationPeer.FromElement(label) is { } peer) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        foreach (var button in actions) button.IsEnabled = count > 0;
        root.Visibility = Visibility.Visible;
    }

    public void Hide()
    {
        root.Visibility = Visibility.Collapsed;
        root.Child = null;
        (look, copying) = (null, null);
        copiedTimer.Stop();
    }

    /// <summary>按了「拷貝」：「已拷貝」1.5 秒，這一條的寬度不變</summary>
    public void Copied()
    {
        if (copying is not var (text, icon)) return;
        text.MinWidth = text.ActualWidth;
        (text.Text, icon.Glyph) = (L.T("已拷貝"), "\uE73E");
        copiedTimer.Stop();
        copiedTimer.Start();
    }

    void Build(bool hasSpeakers)
    {
        copiedTimer.Stop();
        copiedTimer.Tick -= CopiedEnded;
        copiedTimer.Tick += CopiedEnded;
        label = Ui.Text("", 14, wrap: false);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(10, 0, 6, 1);
        AutomationProperties.SetLiveSetting(label, AutomationLiveSetting.Polite);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        row.Children.Add(label);
        row.Children.Add(new Border { Width = 1, Height = 18, Background = Ui.Divider, Margin = new Thickness(0, 0, 2, 0) });
        var copyButton = Action(L.T("拷貝"), "\uE8C8", L.T("拷貝選取的句子（Ctrl+C）"), out var copyText, out var copyIcon);
        copyButton.Click += (_, _) => copy();
        copying = (copyText, copyIcon);
        actions = [copyButton];
        if (hasSpeakers)
        {
            var who = Action(L.T("是誰說的"), "\uE77B", L.T("把選取的句子改成別人說的"), out _, out _, chevron: true);
            // 這一條在視窗最下面，往上開
            var menu = RowMore.Context(speakers);
            menu.Placement = FlyoutPlacementMode.TopEdgeAlignedLeft;
            who.Flyout = menu;
            actions.Add(who);
        }
        var remove = Action(L.T("刪除"), "\uE74D", L.T("刪除選取的句子（Delete），可以復原"), out _, out _, color: Ui.Danger);
        remove.Click += (_, _) => delete();
        actions.Add(remove);
        foreach (var button in actions) row.Children.Add(button);
        var close = Action(L.T("結束選取"), "\uE711", L.T("結束選取（Esc）"), out _, out _, iconOnly: true);
        close.Click += (_, _) => end();
        row.Children.Add(close);
        root.Background = Ui.HighContrast ? Ui.CardBackground : new SolidColorBrush(Ui.IsDark ? Ui.HexColor("#323232") : Microsoft.UI.Colors.White);
        root.BorderBrush = Ui.HighContrast ? Ui.CardStroke : SidebarLook.Gray(0.10);
        root.Child = row;
        Reuse.SameAll(root, "transcript.selection");
    }

    void CopiedEnded(object? sender, object e)
    {
        copiedTimer.Stop();
        if (copying is var (text, icon)) (text.Text, icon.Glyph) = (L.T("拷貝"), "\uE8C8");
    }

    static Button Action(string title, string glyph, string tooltip, out TextBlock text, out FontIcon icon, bool iconOnly = false, bool chevron = false, Brush? color = null)
    {
        // 字和圖示不給顏色，跟著按鈕（停用時變淡、刪除是紅的）
        icon = new FontIcon { Glyph = glyph, FontSize = 14 };
        text = Ui.Text(title, 14, wrap: false);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        content.Children.Add(icon);
        if (!iconOnly) content.Children.Add(text);
        if (chevron) content.Children.Add(new FontIcon { Glyph = "\uE70D", FontSize = 9 });
        var button = Ui.Borderless(new Button { Content = content }, color);
        button.Padding = iconOnly ? new Thickness(8, 6, 8, 7) : new Thickness(10, 5, 10, 6);
        button.CornerRadius = new CornerRadius(8);
        button.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(button, tooltip);
        AutomationProperties.SetName(button, title);
        return button;
    }

#if DEBUG
    /// <summary>控制通道的 state 讀：這一條上看得到的字（沒出現是 null），停用的後面加「（停用）」</summary>
    public string? DebugText => root.Visibility != Visibility.Visible ? null
        : string.Join(" ", ((Panel)root.Child).Children.Select(c => c switch
        {
            TextBlock t => t.Text,
            Button b => ((Panel)b.Content).Children.OfType<TextBlock>().FirstOrDefault()?.Text is { } title ? title + (b.IsEnabled ? "" : "（停用）") : "✕",   // l10n-skip
            _ => "|",
        }));
#endif
}
