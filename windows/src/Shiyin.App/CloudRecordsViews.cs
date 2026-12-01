using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// 雲端紀錄的畫面（R144、M§117.5、design-windows §11.72，同 Mac 的 CloudRecordsViews）：帳號頁的一段、第一次打開的說明、側欄的同步狀態、
/// 會議頁的雲朵和衝突提示條、「⋯」和右鍵的兩項、確認
/// </summary>
public static class CloudRecordsUi
{
    // MARK: 字

    public static string Explanation(EnterpriseServer server) => server.Named(
        L.F("雲端紀錄：會議（含錄音）會加密存在 %@。你在其他電腦登入同一個帳號、或用瀏覽器打開網頁版，就看得到。公司的管理者只看得到你存了幾場、佔多少空間，看不到標題和內容。", server.Host),
        L.T("雲端紀錄：會議（含錄音）會加密存在拾音雲端。你在其他電腦登入同一個帳號、或用瀏覽器打開網頁版，就看得到。"));

    /// <summary>網頁版（R144.7）：公司的伺服器是伺服器網址的 /records；拾音雲端的網頁在官網，網址由帳號資料給（沒給就不顯示）</summary>
    public static Uri? WebUrl(EnterpriseServer server) => server.IsCloud
        ? server.CloudAccount?.RecordsUrl is { } page ? new Uri(page) : null
        : server.SavedUrl is { } url ? new Uri(url, "records") : null;

    /// <summary>方案沒有雲端紀錄的空間（R144.10）：還沒打開時說這個方案沒有；打開過的說新的不再上傳、雲端上的留到哪一天</summary>
    public static string NoPlan(CloudAccount? account, bool enabled)
    {
        var plan = account?.PlanName ?? "";
        if (!enabled) return L.F("目前的方案（%@）沒有雲端紀錄", plan);
        return account?.RecordsExpiresAt is { } stamp
            ? L.F("目前的方案（%@）沒有雲端紀錄，新的會議只存在這台電腦。雲端上的紀錄保留到 %@，之後會刪除；這台電腦的會議不受影響。", plan, DateText.ServerDay(stamp))
            : L.F("目前的方案（%@）沒有雲端紀錄，新的會議只存在這台電腦。", plan);
    }

    public static string Status(CloudRecords cloud)
    {
        switch (cloud.Current)
        {
            case CloudRecords.Phase.Syncing s: return L.F("同步中（%lld／%lld）", s.Done, s.Total);
            case CloudRecords.Phase.Full { Quota: 0 } when cloud.IsCloud: return L.T("目前的方案沒有雲端紀錄，新的會議只存在這台電腦");
            case CloudRecords.Phase.Full f: return L.F("雲端紀錄的空間滿了（%@／%@），新的會議只存在這台電腦", Bytes(f.Used), Bytes(f.Quota));
            case CloudRecords.Phase.Failed f: return L.F("上次沒有同步成功：%@", f.Message);
        }
        // 場數照雲端上的（衝突、等著上傳的也算在雲端上）；還沒問過伺服器時用這台已同步的
        var parts = new List<string> { cloud.CloudUsage is { } usage ? L.F("雲端上有 %lld 場", usage.Count) : L.F("已同步 %lld 場", cloud.Counts.Synced) };
        if (cloud.CloudUsage is { } u) parts.Add(u.Quota is { } quota ? $"{Bytes(u.Used)}／{Bytes(quota)}" : Bytes(u.Used));  // l10n-skip
        if (cloud.Counts.Pending > 0) parts.Add(L.F("%lld 場等著上傳", cloud.Counts.Pending));
        if (cloud.Counts.Conflicts > 0) parts.Add(L.F("%lld 場有衝突", cloud.Counts.Conflicts));
        if (cloud.LastSynced is { } last) parts.Add(When(last));
        return string.Join("・", parts);  // l10n-skip
    }

    /// <summary>位元組（同 Mac 的 ByteCountFormatter：1000 進位）</summary>
    public static string Bytes(long value) => value switch
    {
        < 1000 => $"{value} bytes",  // l10n-skip
        < 1_000_000 => $"{Math.Round(value / 1e3)} KB",  // l10n-skip
        < 1_000_000_000 => $"{value / 1e6:0.#} MB",  // l10n-skip
        _ => $"{value / 1e9:0.##} GB",  // l10n-skip
    };

    static string When(DateTimeOffset date)
    {
        var ago = DateTimeOffset.Now - date;
        return ago.TotalSeconds < 60 ? L.T("剛剛") : ago.TotalMinutes < 60 ? L.F("%lld 分鐘前", (long)ago.TotalMinutes) : L.F("%lld 小時前", (long)ago.TotalHours);
    }

    // MARK: 設定 → 帳號

    /// <summary>帳號頁的「雲端紀錄」一段（帳號可以用雲端紀錄時才有）：開關、狀態、在網頁上看、刪除雲端上的紀錄、說明</summary>
    public static void AddSettings(AppHost host, StackPanel column, Window window)
    {
        var cloud = host.Cloud;
        var server = host.Enterprise;
        // 拾音雲端的方案沒有雲端紀錄的空間（R144.10）：不給打開，寫出來、給「升級方案…」
        var noPlan = server.CloudAccount?.PlanHasNoRecords == true;
        if (noPlan && !cloud.Enabled)
        {
            var none = Ui.Text(NoPlan(server.CloudAccount, enabled: false), 14, color: Ui.Secondary);
            none.VerticalAlignment = VerticalAlignment.Center;
            column.Children.Add(Ui.Bar(Ui.Text(L.T("雲端紀錄"), 14), null, Ui.Row(10, none, Ui.Button(L.T("升級方案…"), () => AccountSignIn.OpenPricing(host)))));
        }
        else
        {
            column.Children.Add(Ui.Toggle(L.T("把會議存到雲端"), cloud.Enabled, on =>
            {
                if (on) _ = Enable(window, host);
                else cloud.Disable();
            }));
        }
        if (cloud.Enabled)
        {
            // 方案沒有空間、有會議等著上傳時，狀態那一行跟下面的說明是同一句：只留說明
            if (!(noPlan && cloud.Current is CloudRecords.Phase.Full))
            {
                var status = Ui.Text(Status(cloud), 14, color: Ui.Secondary);
                status.TextAlignment = TextAlignment.Right;
                column.Children.Add(Ui.Bar(Ui.Text(L.T("雲端紀錄"), 14), null, status));
            }
            // 打開之後方案降回沒有空間的：新的不再上傳，雲端上的留到哪一天寫出來
            if (noPlan)
                column.Children.Add(Ui.Bar(Ui.Text(NoPlan(server.CloudAccount, enabled: true), 13, color: Ui.Secondary), null,
                    Ui.Button(L.T("升級方案…"), () => AccountSignIn.OpenPricing(host))));
            var web = WebUrl(server) is { } url ? Ui.Link(L.T("在網頁上看"), () => _ = Windows.System.Launcher.LaunchUriAsync(url)) : null;
            var delete = Ui.Button(L.T("刪除雲端上的紀錄…"), () => _ = DeleteRemote(window, host));
            if (!Ui.HighContrast) delete.Foreground = Ui.Danger;
            column.Children.Add(Ui.Bar(web, null, delete));
        }
        column.Children.Add(Ui.Text(Explanation(server), 12, color: Ui.Secondary));
    }

    /// <summary>第一次打開（R144.1）：說明存什麼、存在哪裡、誰看得到；這台現有的會議要不要也存上去</summary>
    static async Task Enable(Window window, AppHost host)
    {
        var cloud = host.Cloud;
        var existing = cloud.UnassignedSummary();
        var title = L.T("把會議存到雲端？");
        var sheet = new SheetDialog(window, title, spacing: 22);
        bool? all = null;
        void Pick(bool value)
        {
            all = value;
            sheet.Close();
        }
        sheet.Form.Children.Add(Sheet.Header(title, sheet.Cancel, Sheet.Subtitle(Explanation(host.Enterprise))));
        if (existing.Count > 0)
            sheet.Form.Children.Add(Ui.Text(L.F("這台電腦現有 %lld 場會議（錄音壓縮後約 %@）。要一起存上去，還是只存之後的會議？", existing.Count, Bytes(existing.Bytes)), 14, color: Ui.Secondary));
        var primary = Sheet.Pill(existing.Count > 0 ? L.T("全部存上去") : L.T("打開"), Sheet.Kind.Primary, click: () => Pick(true));
        sheet.Form.Children.Add(existing.Count > 0
            ? Sheet.Buttons(null, Sheet.Pill(L.T("取消"), click: sheet.Cancel), Sheet.Pill(L.T("只存之後的"), click: () => Pick(false)), primary)
            : Sheet.Buttons(null, Sheet.Pill(L.T("取消"), click: sheet.Cancel), primary));
        sheet.Submit = () => Pick(true);
        sheet.Primary = primary;
        sheet.Focus = primary;
        await sheet.Show();
        if (all is { } choice) cloud.Enable(choice);
        else cloud.RefreshCounts();   // 取消：開關回到關著（設定頁跟著重畫）
    }

    static async Task DeleteRemote(Window window, AppHost host)
    {
        var cloud = host.Cloud;
        var count = cloud.CloudUsage?.Count ?? cloud.Counts.Synced;
        if (!await Dialogs.Confirm(window, L.T("刪除雲端上的紀錄？"), L.F("雲端上的 %lld 場會議會刪掉，其他裝置不再同步、網頁上也看不到。這台電腦的會議不會刪。", count),
                L.T("刪除雲端上的紀錄"), destructive: true)) return;
        try { await cloud.DeleteRemote(); }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException) { host.Post(() => _ = Dialogs.Alert(window, L.T("刪除雲端上的紀錄失敗"), e.Message)); }
    }

    // MARK: 側欄

    /// <summary>側欄最下面（同「正在匯入 N 個檔案…」的位置）：同步中、空間滿了、沒同步成功、有衝突才出現</summary>
    public static FrameworkElement? SidebarStatus(MainWindow window, AppHost host)
    {
        var cloud = host.Cloud;
        if (!cloud.Enabled) return null;
        FrameworkElement Row(string text, string action, Action perform)
        {
            var label = Ui.Row(8, new FontIcon { Glyph = "\uE753", FontSize = 14, Foreground = Ui.Secondary }, Ui.Text(text, 13, color: Ui.Secondary, maxLines: 1));
            var link = Ui.Link(action, perform);
            label.VerticalAlignment = link.VerticalAlignment = VerticalAlignment.Center;
            return Ui.Bar(label, null, link);
        }
        return cloud.Current switch
        {
            CloudRecords.Phase.Syncing s => Ui.Row(8, new ProgressRing { Width = 16, Height = 16, IsActive = true }, Ui.Text(L.F("同步中（%lld／%lld）", s.Done, s.Total), 13, color: Ui.Secondary)),
            // 拾音雲端的方案沒有空間（上限 0，R144.10）不是「滿了」
            CloudRecords.Phase.Full { Quota: 0 } when cloud.IsCloud => Row(L.T("目前的方案沒有雲端紀錄"), L.T("管理…"), () => App.Current.ShowSettings("enterprise")),
            CloudRecords.Phase.Full => Row(L.T("雲端紀錄的空間滿了"), L.T("管理…"), () => App.Current.ShowSettings("enterprise")),
            CloudRecords.Phase.Failed => Row(L.T("雲端紀錄沒有同步成功"), L.T("重試"), () => _ = Task.Run(cloud.Sync)),
            _ when cloud.Counts.Conflicts > 0 => Row(L.F("%lld 場有衝突", cloud.Counts.Conflicts), L.T("看看"), () =>
            {
                if (cloud.Conflicted().FirstOrDefault() is var first and > 0) window.State.Select(first, keepSearch: false);
            }),
            // 一直失敗、跳過的（封包打不開、錄音轉不了，M§117.3）
            _ when cloud.Skipped.Count + cloud.SkippedRemote.Count > 0 => Row(L.F("%lld 場沒辦法同步", cloud.Skipped.Count + cloud.SkippedRemote.Count), L.T("重試"),
                cloud.RetrySkipped),
            _ => null,
        };
    }

    // MARK: 會議頁

    /// <summary>會議頁第二列的雲朵（M§117.5）：已同步、等著上傳、衝突；點了是這場的雲端動作（同「⋯」的那一項）</summary>
    public static FrameworkElement? Badge(MainWindow window, AppHost host, long id)
    {
        if (host.Cloud.Status(id) is not { } cloud || !(cloud.Synced || cloud.Dirty != 0)) return null;
        var (glyph, help) = cloud.Conflict is not null ? ("\uE7BA", L.T("這場在另一台裝置也改過，還沒決定用哪一份"))
            : cloud.Dirty != 0 || cloud.Revision is null ? ("\uE898", L.T("等著存到雲端"))
            : ("\uE753", L.T("已存到雲端"));
        var menu = new MenuFlyout();
        foreach (var item in MenuItems(window, host, id)) menu.Items.Add(item);
        var button = Ui.Borderless(new DropDownButton { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Flyout = menu }, Ui.Secondary);
        ToolTipService.SetToolTip(button, help);
        AutomationProperties.SetName(button, help);
        return button;
    }

    /// <summary>衝突的提示條（M§117.4）：三個選擇；雲端刪掉了、這台改過時兩個</summary>
    public static Border? ConflictBanner(AppHost host, long id)
    {
        if (host.Cloud.Status(id) is not { Conflict: { } remote }) return null;
        void Resolve(CloudRecords.Resolution resolution) => _ = Task.Run(() => host.Cloud.Resolve(id, resolution));
        var text = Ui.Row(8, new FontIcon { Glyph = "\uE7BA", FontSize = 14 },
            Ui.Text(remote < 0 ? L.T("另一台裝置刪掉了這場，你在這台改過。") : L.T("這場在另一台裝置也改過，要用哪一份？"), 13));
        var buttons = remote < 0
            ? Ui.Row(8, Ui.Button(L.T("刪掉"), () => Resolve(CloudRecords.Resolution.UseRemote)), Ui.Button(L.T("留著（重新存上去）"), () => Resolve(CloudRecords.Resolution.KeepLocal)))
            : Ui.Row(8, Ui.Button(L.T("用另一台的"), () => Resolve(CloudRecords.Resolution.UseRemote)), Ui.Button(L.T("保留這台的"), () => Resolve(CloudRecords.Resolution.KeepLocal)),
                Ui.Button(L.T("兩份都留"), () => Resolve(CloudRecords.Resolution.KeepBoth)));
        text.VerticalAlignment = buttons.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Tinted(new Border { Child = Ui.Bar(null, text, buttons, 12), Padding = new Thickness(14, 8, 14, 8), CornerRadius = new CornerRadius(8) }, Ui.Subtle);
    }

    // MARK: 選單、確認

    /// <summary>會議的「⋯」、右鍵、會議頁的雲朵：存到雲端／不再同步這場（雲端紀錄打開時才有）</summary>
    public static List<MenuFlyoutItem> MenuItems(MainWindow window, AppHost host, long id)
    {
        var cloud = host.Cloud;
        if (!cloud.Enabled || host.Controller.IsRecordingMeeting(id)) return [];
        // Status 只有算這個帳號的會議（記憶體裡的，不查資料庫）
        if (cloud.Status(id) is { } status && (status.Synced || status.Dirty != 0))
            return [Ui.Item(L.T("不再同步這場…"), () => _ = ConfirmExclude(window, host, id), glyph: "\uE8D8")];
        // 不在這個帳號的雲端上：還沒決定的（只存之後的）、不再同步的、別的帳號的
        return [Ui.Item(L.T("存到雲端"), () => cloud.Add(id), glyph: "\uE898")];
    }

    static async Task ConfirmExclude(MainWindow window, AppHost host, long id)
    {
        if (!await Dialogs.Confirm(window, L.T("不再同步這場？"), L.T("雲端上的這場會刪掉，其他裝置和網頁上看不到；這台電腦的會留著，之後也不會自動存上去。"), L.T("不再同步"))) return;
        try { await host.Cloud.Exclude(id); }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException) { host.Post(() => _ = Dialogs.Alert(window, L.T("不再同步這場失敗"), e.Message)); }
    }

    /// <summary>永久刪除、清空垃圾桶的說明：有存到雲端的多一句（同 Mac 的 cloudDeleteMessage）</summary>
    public static string DeleteMessage(AppHost host, IEnumerable<long> ids)
    {
        var message = L.T("會議紀錄、逐字稿和錄音都會刪掉，沒辦法還原。");
        return ids.Any(id => host.Cloud.Status(id)?.Synced == true) ? message + L.T("存到雲端的也會從其他裝置和網頁上刪掉。") : message;
    }
}
