using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// 雲端紀錄的畫面（R144、M§117.5、design-windows §11.72，同 Mac 的 CloudRecordsViews）：帳號頁的一段、第一次打開的說明、側欄的同步狀態、
/// 會議頁的雲朵、「⋯」和右鍵的兩項、確認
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
        // 場數照雲端上的（等著上傳的也算在雲端上）；還沒問過伺服器時用這台已同步的
        var parts = new List<string> { cloud.CloudUsage is { } usage ? L.F("雲端上有 %lld 場", usage.Count) : L.F("已同步 %lld 場", cloud.Counts.Synced) };
        if (cloud.CloudUsage is { } u) parts.Add(u.Quota is { } quota ? $"{Bytes(u.Used)}／{Bytes(quota)}" : Bytes(u.Used));  // l10n-skip
        if (cloud.Counts.Pending > 0) parts.Add(L.F("%lld 場等著上傳", cloud.Counts.Pending));
        if (cloud.LastSynced is { } last) parts.Add(When(last));
        return string.Join("・", parts);  // l10n-skip
    }

    /// <summary>有幾場失敗、其他的都好了（側欄的「N 場沒辦法同步」）：連原因一起寫。整輪失敗、空間滿了的 Status 已經寫了</summary>
    public static string? Stuck(CloudRecords cloud)
    {
        if (cloud.StuckCount is not (> 0 and var count) || cloud.Current is CloudRecords.Phase.Full or CloudRecords.Phase.Failed) return null;
        return cloud.StuckReason is { Length: > 0 } reason ? L.F("%lld 場沒辦法同步：%@", count, reason) : L.F("%lld 場沒辦法同步", count);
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

    /// <summary>左邊一段會換行的說明、右邊一顆按鈕（Ui.Bar 的左欄照內容的寬度：長的不換行、把按鈕擠出去）</summary>
    static Grid Note(string text, string action, Action perform)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = Ui.Text(text, 13, color: Ui.Secondary);
        var button = Ui.Button(action, perform);
        label.VerticalAlignment = button.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(button, 1);
        row.Children.Add(label);
        row.Children.Add(button);
        return row;
    }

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
                // 沒同步成功的原因、空間滿了的一句很長：右邊拿剩下的寬度才會換行（放在照內容寬度的那一欄會被切掉）
                var status = Ui.Text(Status(cloud), 14, color: Ui.Secondary);
                status.TextAlignment = TextAlignment.Right;
                column.Children.Add(Ui.Split(Ui.Text(L.T("雲端紀錄"), 14), status, spacing: 24));
            }
            if (Stuck(cloud) is { } stuck) column.Children.Add(Note(stuck, L.T("重試"), cloud.RetrySkipped));
            // 打開之後方案降回沒有空間的：新的不再上傳，雲端上的留到哪一天寫出來
            if (noPlan)
                column.Children.Add(Note(NoPlan(server.CloudAccount, enabled: true), L.T("升級方案…"), () => AccountSignIn.OpenPricing(host)));
            AddLocalAudio(host, column);
            var web = WebUrl(server) is { } url ? Ui.Link(L.T("在網頁上看"), () => _ = Windows.System.Launcher.LaunchUriAsync(url)) : null;
            var delete = Ui.Button(L.T("刪除雲端上的紀錄…"), () => _ = DeleteRemote(window, host));
            if (!Ui.HighContrast) delete.Foreground = Ui.Danger;
            column.Children.Add(Ui.Bar(web, null, delete));
        }
        column.Children.Add(Ui.Text(Explanation(server), 12, color: Ui.Secondary));
    }

    /// <summary>
    /// 第一次打開（R144.1）：說明存什麼、存在哪裡、誰看得到；這台現有的會議要不要也存上去。回傳打開了沒
    ///（共用資料夾接著回到共用的視窗、把移進去的幾場存上去，M§126.2）
    /// </summary>
    public static async Task<bool> Enable(Window window, AppHost host)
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
        return all is not null;
    }

    /// <summary>
    /// 「這台電腦只留最近的錄音」（R152.1、M§127，同 Mac 的 LocalAudioSetting）：開關一列、打開後天數一列、
    /// 有錄音只在雲端的會議時一列（場數、省了多少、「全部下載」），底下說明（公司有規定錄音保留幾天時才多一句）
    /// </summary>
    static void AddLocalAudio(AppHost host, StackPanel column)
    {
        var days = host.Settings.LocalAudioDays;
        // 天數那一列跟著開關就地出現、收起（整頁重畫會捲回頂端）
        var label = Ui.Text(L.T("只留最近"), 14);
        label.VerticalAlignment = VerticalAlignment.Center;
        var box = Ui.Combo(new (int, string)[] { (7, L.T("7 天")), (30, L.T("30 天")), (90, L.T("90 天")) }, days > 0 ? days : 30,
            value => ChangeLocalAudio(host, value));
        box.MinWidth = 140;
        AutomationProperties.SetName(box, L.T("只留最近"));
        var daysRow = Ui.Bar(label, null, box);
        daysRow.Visibility = days > 0 ? Visibility.Visible : Visibility.Collapsed;
        column.Children.Add(Ui.Toggle(L.T("這台電腦只留最近的錄音"), days > 0, on =>
        {
            daysRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            // 打開時從 30 天開始（同 Mac）
            if (on) box.SelectedIndex = 1;
            ChangeLocalAudio(host, on ? 30 : 0);
        }));
        column.Children.Add(daysRow);
        var offloaded = host.Cloud.OffloadedIds;
        if (offloaded.Count > 0)
        {
            var bytes = LocalAudio.EstimatedBytes(host.Db.OffloadedMeetings(host.Cloud.Account));
            var title = Ui.Text(L.T("只在雲端的錄音"), 14);
            var value = Ui.Text(L.F("%lld 場，這台省了約 %@", offloaded.Count, Bytes(bytes)), 14, color: Ui.Secondary);
            title.VerticalAlignment = value.VerticalAlignment = VerticalAlignment.Center;
            column.Children.Add(Ui.Bar(title, null, Ui.Row(10, value, Ui.Button(L.T("全部下載"), () => host.Controller.DownloadCloudAudio(offloaded)))));
        }
        // 公司有規定錄音保留幾天時才提（R152.5）；拾音雲端的個人使用者沒有
        var company = host.Enterprise.Account is { Cloud: false, Retention.AudioDays: not null }
            ? Gap + L.T("公司規定的錄音保留到期時，雲端的錄音一樣會刪除。") : "";
        column.Children.Add(Ui.Text(L.T("已經存到雲端的錄音，超過這個天數、也這麼久沒聽的，這台電腦就不留了；逐字稿和會議紀錄照樣留著，要聽時再從雲端下載。") + company,
            12, color: Ui.Secondary));
    }

    /// <summary>打開、改了天數馬上跑一次；關掉不會自動下載回來（要聽時照樣下載，M§127）</summary>
    static void ChangeLocalAudio(AppHost host, int days)
    {
        if (days == host.Settings.LocalAudioDays) return;
        host.Settings.Set(AppSettings.LocalAudioDaysKey, days);
        if (days > 0) _ = host.Controller.OffloadLocalAudio();
    }

    /// <summary>兩句接在一起：中文直接接，英文中間一個空格</summary>
    static string Gap => MeetingLanguages.Ui("", " ");

    /// <summary>刪除雲端上的紀錄前（R152.6）：這台有錄音只在雲端的會議時多一句；其他電腦只留在雲端的錄音一定提</summary>
    public static string DeleteRemoteWarning(int offloaded)
    {
        var others = L.T("其他電腦只留在雲端的錄音也會一起刪除。");
        return offloaded == 0 ? Gap + others
            : Gap + L.F("這台電腦有 %lld 場的錄音只在雲端，刪除後就沒有了；要留著請先在「只在雲端的錄音」那一列按「全部下載」。", offloaded) + Gap + others;
    }

    static async Task DeleteRemote(Window window, AppHost host)
    {
        var cloud = host.Cloud;
        var count = cloud.CloudUsage?.Count ?? cloud.Counts.Synced;
        if (!await Dialogs.Confirm(window, L.T("刪除雲端上的紀錄？"), L.F("雲端上的 %lld 場會議會刪掉，其他裝置不再同步、網頁上也看不到。這台電腦的會議不會刪。", count)
                + DeleteRemoteWarning(cloud.OffloadedIds.Count), L.T("刪除雲端上的紀錄"), destructive: true)) return;
        try { await cloud.DeleteRemote(); }
        catch (OperationCanceledException) { }   // 等的時候登出、換了帳號：不刪
        catch (Exception e) when (e is EnterpriseException or HttpRequestException) { host.Post(() => _ = Dialogs.Alert(window, L.T("刪除雲端上的紀錄失敗"), e.Message)); }
    }

    // MARK: 側欄

    /// <summary>側欄最下面（同「正在匯入 N 個檔案…」的位置）：同步中、空間滿了、沒同步成功才出現</summary>
    public static FrameworkElement? SidebarStatus(MainWindow window, AppHost host)
    {
        var cloud = host.Cloud;
        if (!cloud.Enabled) return null;
        // 圖示、訊息（最多兩行）、右邊的動作：訊息在中間拿剩下的寬度。原本圖示和訊息一起放在照內容寬度的那一欄，
        // 英文的訊息比側欄寬時不會換行、不會加刪節號，把右邊的「管理…」「重試」擠到側欄外面（同 Mac，M§22.2）
        FrameworkElement Row(string text, string action, Action perform)
        {
            var icon = new FontIcon { Glyph = "\uE753", FontSize = 14, Foreground = Ui.Secondary };
            var label = Ui.Text(text, 13, color: Ui.Secondary, maxLines: 2);
            var link = Ui.Link(action, perform);
            icon.VerticalAlignment = label.VerticalAlignment = link.VerticalAlignment = VerticalAlignment.Center;
            return Ui.Bar(icon, label, link);
        }
        return cloud.Current switch
        {
            CloudRecords.Phase.Syncing s => Ui.Row(8, new ProgressRing { Width = 16, Height = 16, IsActive = true }, Ui.Text(L.F("同步中（%lld／%lld）", s.Done, s.Total), 13, color: Ui.Secondary)),
            // 拾音雲端的方案沒有空間（上限 0，R144.10）不是「滿了」
            CloudRecords.Phase.Full { Quota: 0 } when cloud.IsCloud => Row(L.T("目前的方案沒有雲端紀錄"), L.T("管理…"), () => App.Current.ShowSettings("enterprise")),
            CloudRecords.Phase.Full => Row(L.T("雲端紀錄的空間滿了"), L.T("管理…"), () => App.Current.ShowSettings("enterprise")),
            CloudRecords.Phase.Failed => Row(L.T("雲端紀錄沒有同步成功"), L.T("重試"), () => _ = Task.Run(cloud.Sync)),
            // 有幾場失敗、其他的都好了（伺服器上的檔案壞了、封包打不開、錄音轉不了，M§117.3）
            _ when cloud.StuckCount > 0 => Row(L.F("%lld 場沒辦法同步", cloud.StuckCount), L.T("重試"), cloud.RetrySkipped),
            _ => null,
        };
    }

    // MARK: 錄音在雲端

    /// <summary>等著下載錄音的那場，現在下載不了的原因：連不上（離線、伺服器出錯）、這場下載失敗；正在下載是 null。有原因時不要一直轉圈（R152.4）</summary>
    public static string? AudioProblem(CloudRecords cloud, long id) =>
        cloud.Current is CloudRecords.Phase.Failed && cloud.Stopped is CloudRecords.StopReason.Connection ? L.T("要連上網路才能下載錄音")
        : cloud.Current is CloudRecords.Phase.Failed && cloud.Stopped is CloudRecords.StopReason.Computer || cloud.AudioFailed(id) ? L.T("錄音下載失敗") : null;

    /// <summary>下面那一列現在的樣子：變了才重畫（同步中一直有通知）</summary>
    public static (bool Waiting, string? Problem) AudioState(AppHost host, long id) =>
        host.Cloud.Status(id) is { AudioPending: true } ? (true, AudioProblem(host.Cloud, id)) : (false, null);

    /// <summary>
    /// 分享、匯出的視窗裡，錄音只在雲端時「錄音」底下那一列（R152.3、M§127，同 Mac 的 CloudAudioHint）：寫原因、可以先下載；
    /// 下載中轉圈；下載不了的寫原因、可以再試一次。這個帳號沒登入、雲端紀錄沒打開時只說明。
    /// clicked：按了之後（換成下載中的樣子）
    /// </summary>
    public static FrameworkElement AudioRow(AppHost host, long id, string reason, double size, Action clicked)
    {
        if (host.Cloud.Status(id) is not { } cloud) return Ui.Text(LocalAudio.NeedsSignIn, size, color: Ui.Secondary);
        var problem = cloud.AudioPending ? AudioProblem(host.Cloud, id) : reason;
        var text = Ui.Text(problem ?? L.T("正在從雲端下載錄音…"), size, color: Ui.Secondary);
        if (problem is null)
        {
            text.VerticalAlignment = VerticalAlignment.Center;
            var row = Ui.Split(new ProgressRing { Width = 14, Height = 14, IsActive = true, VerticalAlignment = VerticalAlignment.Center }, text);
            row.MinHeight = 32;   // 同有按鈕的時候一樣高：按了「下載」，對話框不會跳一下
            return row;
        }
        var button = Ui.Button(cloud.AudioPending ? L.T("再試一次") : L.T("下載"), () =>
        {
            if (cloud.AudioPending) host.Cloud.RetrySkipped();
            else host.Controller.DownloadCloudAudio([id]);
            clicked();
        });
        text.VerticalAlignment = button.VerticalAlignment = VerticalAlignment.Center;
        // 說明從最左邊開始、放不下時換行（Ui.Bar 左邊空著的那一欄也佔間距，會比上面的說明往右）
        return new BannerPanel(text, button, 8);
    }

    // MARK: 會議頁

    /// <summary>會議頁第二列的雲朵（M§117.5）：已同步、等著上傳；點了是這場的雲端動作（同「⋯」的那一項）</summary>
    public static FrameworkElement? Badge(MainWindow window, AppHost host, long id)
    {
        if (host.Cloud.Status(id) is not { } cloud || !(cloud.Synced || cloud.Dirty != 0)) return null;
        var (glyph, help) = cloud.Dirty != 0 || cloud.Revision is null ? ("\uE898", L.T("等著存到雲端"))
            : ("\uE753", L.T("已存到雲端"));
        var menu = new MenuFlyout();
        foreach (var item in MenuItems(window, host, id)) menu.Items.Add(item);
        var button = Ui.Borderless(new DropDownButton { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Flyout = menu }, Ui.Secondary);
        ToolTipService.SetToolTip(button, help);
        AutomationProperties.SetName(button, help);
        return button;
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
        if (host.Cloud.ExcludeBlocked(id)) return;
        if (!await Dialogs.Confirm(window, L.T("不再同步這場？"), L.T("雲端上的這場會刪掉，其他裝置和網頁上看不到；這台電腦的會留著，之後也不會自動存上去。"), L.T("不再同步"))) return;
        try { await host.Cloud.Exclude(id); }
        catch (OperationCanceledException) { }   // 途中登出、換了帳號：照舊同步
        catch (Exception e) when (e is EnterpriseException or HttpRequestException) { host.Post(() => _ = Dialogs.Alert(window, L.T("不再同步這場失敗"), e.Message)); }
    }

    /// <summary>永久刪除、清空垃圾桶的說明：有存到雲端的多一句（同 Mac 的 cloudDeleteMessage）</summary>
    public static string DeleteMessage(AppHost host, IEnumerable<long> ids)
    {
        var message = L.T("會議紀錄、逐字稿和錄音都會刪掉，沒辦法還原。");
        return ids.Any(id => host.Cloud.Status(id)?.Synced == true) ? message + Gap + L.T("存到雲端的也會從其他裝置和網頁上刪掉。") : message;
    }
}
