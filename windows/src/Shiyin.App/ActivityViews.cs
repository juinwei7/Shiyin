using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Shapes;
using Shiyin.Localization;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// 動態（R146、M§123.4、design-windows §11.73，同 Mac 的 ActivityBellButton、ActivityPanel）：側欄上方設定鈕右邊的鈴鐺，有新的時一個紅點；
/// 點了開 Flyout（寬 380）：「動態」＋「全部清除」，新的在上，這次打開時新的那幾條粗體。點會議類的打開那場、公告在原地展開；
/// 右鍵：打開、打開連結、刪除
/// </summary>
public sealed class ActivityBell
{
    const double PanelWidth = 380;
    /// <summary>清單最高 460（同 Mac），加上頂部約 520</summary>
    const double ListMaxHeight = 460;

    readonly AppHost host;
    readonly MainWindow window;
    readonly Flyout flyout;
    readonly Ellipse dot;
    readonly StackPanel list = new() { Spacing = 2, Padding = new Thickness(8, 0, 8, 8) };
    readonly Button clear;
    /// <summary>每一列的按鈕（重建後焦點回到同一列、展開的那一列捲到看得到）</summary>
    readonly Dictionary<string, Button> buttons = [];
    HashSet<string> fresh = [];
    string? expanded;
    string? pendingFocus;
    IReadOnlyList<ActivityLog.Item>? shown;

    public Button Button { get; }
    public bool IsOpen => flyout.IsOpen;

    public ActivityBell(AppHost host, MainWindow window)
    {
        this.host = host;
        this.window = window;
        dot = new Ellipse
        {
            Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -1, -2, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAccessibilityView(dot, AccessibilityView.Raw);
        var panel = new StackPanel { Width = PanelWidth };
        flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft, FlyoutPresenterStyle = PresenterStyle(), Content = panel };
        // 同設定鈕的樣子（Ui.IconButton）：Segoe Fluent Icons 的 Ringer
        Button = new Button { Content = new Grid { Children = { new FontIcon { Glyph = "" }, dot } }, Padding = new Thickness(8, 6, 8, 6), Flyout = flyout };
        ToolTipService.SetToolTip(Button, L.T("動態"));
        AutomationProperties.SetName(Button, L.T("動態"));

        var heading = Ui.Text(L.T("動態"), 15, bold: true, wrap: false);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        clear = new Button { Content = L.T("全部清除"), FontSize = 13 };
        Ui.Borderless(clear, Ui.Secondary);
        clear.Click += (_, _) => host.Activity.Clear();
        heading.VerticalAlignment = clear.VerticalAlignment = VerticalAlignment.Center;
        var header = Ui.Bar(heading, null, clear);
        header.Margin = new Thickness(16, 12, 10, 6);
        panel.Children.Add(header);
        panel.Children.Add(new ScrollViewer
        {
            Content = list, MaxHeight = ListMaxHeight,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });

        // 打開時：先記下哪幾條是新的（這次照樣粗體），之後都算看過（R146.3）
        flyout.Opening += (_, _) => Ui.Guard(() =>
        {
            fresh = host.Activity.Opened();
            expanded = pendingFocus;
            pendingFocus = null;
            Build(force: true);
            BringExpandedIntoView();
        });
        // 開著時有新的動態進來、刪了、清了：重建清單（內容一樣就不動，焦點留著）
        host.Activity.Changed += () => host.Post(() =>
        {
            Update();
            if (flyout.IsOpen) Build();
        });
        Update();
    }

    /// <summary>Flyout 的外框：內距拿掉（列自己有內距），外框自己的捲動關掉（清單自己捲）</summary>
    static Style PresenterStyle()
    {
        var style = new Style(typeof(FlyoutPresenter));
        if (Application.Current.Resources.TryGetValue("DefaultFlyoutPresenterStyle", out var basedOn) && basedOn is Style b) style.BasedOn = b;
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, PanelWidth + 40));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollModeProperty, ScrollMode.Disabled));
        return style;
    }

    /// <summary>換深淺色、對比主題：灰字的按鈕、紅點重新給顏色，開著就重建</summary>
    public void Restyle()
    {
        Ui.Borderless(clear, Ui.Secondary);
        Update();
        if (flyout.IsOpen) Build(force: true);
    }

    /// <summary>紅點：有還沒看過的動態（開著時進來的也算）</summary>
    void Update()
    {
        var unseen = host.Activity.HasUnseen;
        dot.Fill = Ui.Danger;
        dot.Visibility = unseen ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(Button, unseen ? L.T("有新的動態") : "");
    }

    /// <summary>打開動態（點了公告的通知、控制通道）：focus 是要展開的那一條。主視窗剛拿到前景時等版面好了再開</summary>
    public void Show(string? focus)
    {
        if (flyout.IsOpen)
        {
            if (focus is null) return;
            expanded = focus;
            Build(force: true);
            BringExpandedIntoView();
            return;
        }
        pendingFocus = focus;
        Button.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Ui.Guard(() =>
        {
            if (Button.XamlRoot is not null && !flyout.IsOpen) flyout.ShowAt(Button);
        }));
    }

    public void Close() => flyout.Hide();

    void BringExpandedIntoView()
    {
        if (expanded is null || !buttons.TryGetValue(expanded, out var button)) return;
        button.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Ui.Guard(() => button.StartBringIntoView()));
    }

    void Build(bool force = false)
    {
        var items = host.Activity.Items;
        if (!force && shown is not null && shown.SequenceEqual(items)) return;
        shown = items;
        var focused = buttons.FirstOrDefault(p => p.Value.FocusState != FocusState.Unfocused).Key;
        list.Children.Clear();
        buttons.Clear();
        clear.IsEnabled = items.Count > 0;
        if (items.Count == 0) list.Children.Add(Empty());
        foreach (var item in items) list.Children.Add(Row(item));
        if (focused is not null && buttons.TryGetValue(focused, out var again)) again.Focus(FocusState.Programmatic);
    }

    /// <summary>沒有動態：「還沒有動態」＋灰字的說明</summary>
    static FrameworkElement Empty()
    {
        var title = Ui.Text(L.T("還沒有動態"), 14, color: Ui.Secondary);
        var hint = Ui.Text(L.T("錄音、轉錄、整理完成和伺服器的公告會列在這裡"), 13, color: Ui.Tertiary);
        foreach (var text in new[] { title, hint })
        {
            text.TextAlignment = TextAlignment.Center;
            text.HorizontalAlignment = HorizontalAlignment.Center;
        }
        var column = Ui.Column(6, title, hint);
        column.Padding = new Thickness(16, 20, 16, 32);
        return column;
    }

    /// <summary>
    /// 一列：圖示、標題（新的粗體）、說明（灰字）、右邊時間。上半是一顆沒有框的按鈕（滑過淡底、Tab、Enter）；
    /// 展開的公告在按鈕下面接維護時間、全文（可以選取）、「打開連結」
    /// </summary>
    FrameworkElement Row(ActivityLog.Item item)
    {
        var meeting = item.MeetingId is long id ? host.Db.Meeting(id) : null;
        var (title, detail) = ActivityLog.Display(item, meeting, host.Enterprise.IsCloud);
        var when = ActivityLog.When(item.Date);
        var isExpanded = expanded == item.Id && item.Announcement is not null;
        var icon = new FontIcon
        {
            Glyph = Glyph(item), FontSize = 15, Foreground = Ui.Secondary, Width = 22,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0),
        };
        var time = Ui.Text(when, 12, color: Ui.Tertiary, wrap: false);
        time.VerticalAlignment = VerticalAlignment.Top;
        time.Margin = new Thickness(0, 2, 0, 0);
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(Ui.Text(title, 14, bold: fresh.Contains(item.Id), maxLines: 2));
        Grid.SetColumn(time, 1);
        top.Children.Add(time);
        var text = Ui.Column(3, top);
        if (!isExpanded && detail.Length > 0)
            text.Children.Add(Ui.Text(detail, 13, color: Ui.Secondary, maxLines: item.Kind == ActivityLog.Kind.Recorded ? 3 : 2));
        var button = Ui.Borderless(new Button
        {
            Content = Ui.Split(icon, text, 10), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        });
        button.Padding = new Thickness(8);
        button.CornerRadius = new CornerRadius(8);
        button.Click += (_, _) => Ui.Guard(() => Tap(item));
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetHelpText(button, string.Join(" ", new[] { detail.Replace('\n', ' '), when }.Where(s => s.Length > 0)));
        buttons[item.Id] = button;
        var row = Ui.Column(0, button);
        if (isExpanded) row.Children.Add(Expansion(item.Announcement!));
        var hasMeeting = meeting is not null;
        row.ContextFlyout = RowMore.Context(menu => FillMenu(menu, item, hasMeeting));
        return row;
    }

    /// <summary>展開的公告：維護時間、全文（可以選取）、「打開連結」；跟標題對齊</summary>
    FrameworkElement Expansion(ActivityLog.Announcement announcement)
    {
        var column = Ui.Column(8);
        if (ActivityLog.Window(announcement) is { } period) column.Children.Add(Ui.Text(period, 13, color: Ui.Secondary, select: true));
        if (announcement.Body.Length > 0) column.Children.Add(Ui.Text(L.Ui(announcement.Body), 13, select: true));
        if (announcement.Url is { } url)
        {
            var link = Sheet.Pill(L.T("打開連結"), Sheet.Kind.Secondary, compact: true, click: () => OpenUrl(url));
            link.HorizontalAlignment = HorizontalAlignment.Left;
            column.Children.Add(link);
        }
        column.Margin = new Thickness(40, 0, 8, 10);
        return column;
    }

    /// <summary>點了一列：公告在原地展開（再點收起），其他的收起動態、打開那場</summary>
    void Tap(ActivityLog.Item item)
    {
        if (item.Kind == ActivityLog.Kind.Announcement)
        {
            expanded = expanded == item.Id ? null : item.Id;
            Build(force: true);
            return;
        }
        flyout.Hide();
        OpenItem(item);
    }

    /// <summary>會議的打開那場；分享的打開「與我分享」那一場（M§123.4）；會議刪掉了就不動</summary>
    void OpenItem(ActivityLog.Item item)
    {
        if (item.ShareId is { } share) host.ShowShared?.Invoke(share);
        else if (item.MeetingId is long id && host.Db.Meeting(id) is not null) window.Reveal(id);
    }

    static void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https") _ = Windows.System.Launcher.LaunchUriAsync(uri);
    }

    /// <summary>右鍵（同 Mac 的「⋯」和右鍵）：打開（會議、分享）、打開連結（公告有連結時）、刪除</summary>
    void FillMenu(MenuFlyout menu, ActivityLog.Item item, bool hasMeeting)
    {
        if (item.Kind != ActivityLog.Kind.Announcement && (item.ShareId is not null || hasMeeting))
            menu.Items.Add(Ui.Item(L.T("打開"), () => { flyout.Hide(); OpenItem(item); }, glyph: Ui.OpenGlyph));
        if (item.Announcement?.Url is { } url) menu.Items.Add(Ui.Item(L.T("打開連結"), () => OpenUrl(url), glyph: ""));
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.DangerItem(L.T("刪除"), () => host.Activity.Delete(item.Id)));
    }

    /// <summary>圖示（Mac 的 SF Symbols 換成 Segoe Fluent Icons 意思最近的，design-windows §11.73）</summary>
    public static string Glyph(ActivityLog.Item item) => item.Kind switch
    {
        ActivityLog.Kind.Recorded => "",                                                 // waveform → Diagnostic
        ActivityLog.Kind.Transcribed => "",                                              // text.quote → AlignLeft
        ActivityLog.Kind.Draft or ActivityLog.Kind.Summarized => "",                     // doc.text → Document
        ActivityLog.Kind.TranscribeFailed or ActivityLog.Kind.SummarizeFailed or ActivityLog.Kind.DownloadFailed => "",     // exclamationmark.triangle → Warning
        ActivityLog.Kind.ServerFallback => "",                                           // icloud.slash → CloudNotSynced
        ActivityLog.Kind.Shared => "",                                                   // person.2 → People
        _ => item.Announcement?.Level switch
        {
            ActivityLog.Level.Maintenance => "",                                         // wrench.and.screwdriver → Repair
            ActivityLog.Level.Important => "",                                           // exclamationmark.circle → Error
            _ => "",                                                                     // megaphone → Megaphone
        },
    };
}
