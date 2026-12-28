using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>主視窗：「與我分享」（R125.5）的列、預覽、匯入，shiyin:share 和「從網址匯入」（R125.6、R135）</summary>
public sealed partial class MainWindow
{
    bool SharedSelected(string id) => State.Selection is null && State.SelectedShared == id && !State.ShowTrash;

    /// <summary>
    /// 「與我分享」的一列（R125.5，同 Mac 的 SharedRow）：圖示、標題、分享者・日期；沒匯入過或已更新的有圓點。
    /// 點了右邊顯示預覽；右鍵和「⋯」同一份（匯入、從清單移除）
    /// </summary>
    SidebarItem SharedRow(EnterpriseShares.SharedItem item)
    {
        var id = item.Id;
        var icon = new FontIcon { Glyph = "\uE896", FontSize = 16, Foreground = Ui.Secondary, Width = IconWidth, VerticalAlignment = VerticalAlignment.Center };
        var title = Ui.Text(item.Title, 14, wrap: false);
        // 分享者的名字（沒有名字時是信箱）長的時候截名字、日期留著（原本一整句一起截，日期整個不見，同 Mac）
        var caption = new ShrinkRow(0, 0, Ui.Text(item.From.Display, 12, color: Ui.Secondary, wrap: false),
                                    Ui.Text($" · {item.Meeting?.MeetingDate ?? ""}", 12, color: Ui.Secondary, wrap: false));
        var more = RowMore.Button(menu => FillSharedMenu(menu, id));
        FrameworkElement right = more;
        if (item.IsNew)
        {
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, Fill = Ui.Celadon, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(dot, item.ImportedVersion is null ? L.T("還沒匯入") : L.T("已更新"));
            right = Ui.Row(6, dot, more);
        }
        var bar = Ui.Bar(icon, Ui.Column(1, title, caption), right, 10);
        bar.VerticalAlignment = VerticalAlignment.Center;
        var row = SidebarLook.Row(new SidebarItem(() => { detailView.FlushDrafts(); State.SelectShared(id); })
        {
            Content = Ui.FollowForeground(bar), MinHeight = 44,
        });
        AutomationProperties.SetName(row, item.Title);
        AutomationProperties.SetAutomationId(row, "shared:" + id);
        AutomationProperties.SetHelpText(row, $"{item.From.Display} · {item.Meeting?.MeetingDate ?? ""}");
        if (item.IsNew) AutomationProperties.SetItemStatus(row, item.ImportedVersion is null ? L.T("還沒匯入") : L.T("已更新"));
        row.ContextFlyout = RowMore.Context(menu => FillSharedMenu(menu, id));
        var update = RowMore.Attach(row, more, () => SharedSelected(id));
        sharedViews.Add(new SharedView(id, row, update));
        return row;
    }

    /// <summary>「與我分享」的右鍵和「⋯」（R125.5，同 Mac 的 sharedMenu）</summary>
    void FillSharedMenu(MenuFlyout menu, string id)
    {
        menu.Items.Clear();
        if (host.Controller.SharedWithMe.FirstOrDefault(i => i.Id == id) is not { } item) return;
        // 只能看的分享（R137.2）：第一項換成「在網頁上看」
        menu.Items.Add(item.ViewOnly ? Ui.Item(L.T("在網頁上看"), () => OpenSharedOnWeb(item), glyph: "\uE774")
            : Ui.Item(item.ImportedVersion is null ? L.T("匯入") : L.T("再匯入一次"), () => ImportShared(item), glyph: "\uE896"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.Item(L.T("從清單移除"), () => _ = host.Controller.HideShared(id), icon: Symbol.Remove));
    }

    /// <summary>
    /// 選到「與我分享」的一場時右邊的預覽（R125.5，同 Mac 的 SharedPreview）：標題、分享者、日期、長度、大小、帶了哪些內容、到期日；匯入、從清單移除
    /// </summary>
    FrameworkElement SharedPreview(EnterpriseShares.SharedItem item)
    {
        var controller = host.Controller;
        var language = MeetingLanguages.Parse(item.Meeting?.Language) ?? MeetingLanguage.Zh;
        var title = Ui.Heading(item.Title, language, 26);
        title.IsTextSelectionEnabled = true;
        var from = Ui.Text(L.F("%@（%@）分享", item.From.Display, item.From.Email), 14, color: Ui.Secondary);
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Row(string name, string value)
        {
            var label = Ui.Text(name, 13, color: Ui.Secondary, wrap: false);
            var text = Ui.Text(value, 13);
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(label, grid.RowDefinitions.Count - 1);
            Grid.SetRow(text, grid.RowDefinitions.Count - 1);
            Grid.SetColumn(text, 1);
            grid.Children.Add(label);
            grid.Children.Add(text);
        }
        if (item.Meeting?.MeetingDate is { Length: > 0 } date) Row(L.T("日期"), date);
        if (item.Meeting?.DurationSeconds is int seconds) Row(L.T("長度"), L.Ui(TimeFormat.Duration(seconds, MeetingLanguages.Interface)));
        Row(L.T("大小"), Shiyin.Services.Capture.Recorder.ByteCount(item.Bytes));
        Row(L.T("內容"), ImportLinkDialog.ShareContentsText(item.Contents));
        Row(L.T("到期"), item.ExpiresAt is { } stamp ? ShareDialog.Day(stamp) : L.T("不限期"));
        if (item.ImportedVersion is not null) Row(L.T("狀態"), item.IsNew ? L.T("分享者更新過，可以再匯入一次") : L.T("已匯入"));
        var note = Ui.Text(item.ViewOnly ? L.T("分享的人設定只能看，不能匯入；可以在網頁上看紀錄、逐字稿、聽錄音。")
            : L.T("匯入後是你自己的一份，可以編輯、重新整理，跟分享者那份無關。"), 12, color: Ui.Secondary);
        // 只能看（R137.2）：主要按鈕打開網頁版
        var import = item.ViewOnly ? Sheet.Pill(L.T("在網頁上看"), Sheet.Kind.Primary, click: () => OpenSharedOnWeb(item))
            : Sheet.Pill(item.ImportedVersion is null ? L.T("匯入") : L.T("再匯入一次"), Sheet.Kind.Primary, click: () => ImportShared(item));
        var hide = Sheet.Pill(L.T("從清單移除"), click: () => _ = controller.HideShared(item.Id));
        hide.IsEnabled = !controller.ShareBusy;
        import.IsEnabled = item.ViewOnly || !controller.ShareBusy;
        var buttons = Ui.Row(10, import, hide);
        if (controller.ShareBusy && controller.ShareProgress is double progress)
            buttons.Children.Add(new ProgressBar { Value = progress * 100, Maximum = 100, Width = 160, VerticalAlignment = VerticalAlignment.Center });
        var content = Ui.Column(14, title, from, grid, note, buttons);
        content.Padding = new Thickness(28);
        AutomationProperties.SetName(content, item.Title);
        // 視窗很寬時同會議頁置中（R175、W§11.93）。這一頁的字不跟文字大小，欄寬也不跟（同 Mac）
        return new ScrollViewer { Content = new ReadingColumn(content, PageColumn.MaxWidth, centered: true), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>點了分享的通知（R125.5）：重新查一次，選到那一場</summary>
    public async void ShowShared(string id)
    {
        // async void：沒接到的例外會直接結束 app。查不到就是不選，不另外顯示錯誤（同回到前景時的查詢）
        try
        {
            await host.Controller.RefreshSharedWithMe(notify: false);
            if (host.Controller.SharedWithMe.Any(i => i.Id == id)) State.SelectShared(id);
        }
        catch (Exception e) { Log.Error($"show shared failed: {e.GetType().Name}"); }
    }

    /// <summary>「匯入」「再匯入一次」（R125.5）：之前匯入的那份還在時先問取代或另存</summary>
    /// async void：沒預期的例外在這裡接住顯示（WinUI 不會把 UI 執行緒上的例外交給 UnhandledException，程序直接結束）
    public async void ImportShared(EnterpriseShares.SharedItem item)
    {
        try
        {
            if (item.ViewOnly) { OpenSharedOnWeb(item); return; }
            if (host.Controller.IsShareBusy()) return;
            var previous = host.Controller.PreviousImports(item.Id);
            List<long> replacing = [];
            if (previous.Count > 0)
            {
                if (await Dialogs.ChooseReimport(this, L.F("再匯入「%@」？", item.Title), null) is not { } replace) return;
                if (replace) replacing = previous;
            }
            await host.Controller.ImportShared(item, State.CurrentFolder, replacing);
        }
        catch (Exception e)
        {
            Log.Error($"import shared failed: {e.GetType().Name}");
            ShowError(e.Message);
        }
    }

    /// <summary>「在網頁上看」（R137.2）：名單上的人的網頁版 /shares/&lt;id&gt;（要登入）</summary>
    public void OpenSharedOnWeb(EnterpriseShares.SharedItem item)
    {
        if (host.Enterprise.SavedUrl is not { } server) return;
        _ = Windows.System.Launcher.LaunchUriAsync(new EnterpriseShares.ShareLink(server, item.Id, null).WebUrl);
    }

    /// <summary>shiyin:share（網頁的「用拾音打開」，R125.6）：先拿標題、分享者，問過再匯入</summary>
    public async void OpenShareLink(string url)
    {
        try { await OpenShareLinkAsync(url); }
        catch (Exception e)
        {
            Log.Error($"open share link failed: {e.GetType().Name}");
            ShowError(e.Message);
        }
    }

    async Task OpenShareLinkAsync(string url)
    {
        if (EnterpriseShares.ParseShareLink(url, host.Enterprise.AllowLocalHttp) is not { } link)
        {
            ShowError(L.T("這個分享的連結不對"));
            return;
        }
        if (host.Controller.IsShareBusy()) return;
        EnterpriseShares.Summary summary;
        try { summary = await host.Controller.ShareSummary(link); }
        catch (EnterpriseException e) when (AppController.NeedsPassword(e))
        {
            // 密碼連結（R137.1）：改開「從網址匯入」，在那裡輸入密碼
            ShowLinkImport(url);
            return;
        }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException)
        {
            ShowError(e.Message);
            return;
        }
        // 只能看（R137.2）：不能匯入，改開「從網址匯入」（寫原因、「在網頁上看」）
        if (summary.ViewOnly)
        {
            ShowLinkImport(url);
            return;
        }
        if (host.Controller.PreviousImports(link.Id).Count == 0)
        {
            var ok = await Dialogs.Confirm(this, LinkImportQuestion(summary), L.F("來自 %@。匯入後是你自己的一份，可以編輯、重新整理。", EnterpriseServer.DisplayHost(link.Server)), L.T("匯入"));
            if (!ok) return;
        }
        await ImportFromLink(link, summary);
    }

    /// <summary>連結的分享確認要匯入之後（shiyin:share 問過、「從網址匯入」按了「匯入」）：之前匯入的那份還在時問取代或另存（R125.5，同 Mac）</summary>
    public async Task ImportFromLink(EnterpriseShares.ShareLink link, EnterpriseShares.Summary summary)
    {
        if (host.Controller.IsShareBusy()) return;
        var previous = host.Controller.PreviousImports(link.Id);
        List<long> replacing = [];
        if (previous.Count > 0)
        {
            if (await Dialogs.ChooseReimport(this, LinkImportQuestion(summary), L.F("來自 %@。", EnterpriseServer.DisplayHost(link.Server))) is not { } replace) return;
            if (replace) replacing = previous;
        }
        await host.Controller.ImportShare(link, summary.From.Display, summary.Bytes, summary.Version, State.CurrentFolder, replacing, viaLink: true);
    }

    /// <summary>「匯入王小明分享的「週會」？」</summary>
    static string LinkImportQuestion(EnterpriseShares.Summary summary) => L.F("匯入%@分享的「%@」？", summary.From.Display, summary.Title);

    /// <summary>打開「從網址匯入」（R135）</summary>
    public async void ShowLinkImport(string text = "", long? retrying = null)
    {
        try { await ImportLinkDialog.Show(this, host, text, retrying); }
        catch (Exception e)
        {
            Log.Error($"import link failed: {e.GetType().Name}");
            ShowError(e.Message);
        }
    }
}
