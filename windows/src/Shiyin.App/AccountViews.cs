using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// 登入拾音雲端或公司的伺服器（R136、M§109.3、design-windows §11.67，同 Mac 的 AccountSignIn）：引導、舊用戶的對話框、設定的帳號頁共用。
/// Windows 的登入頁用預設瀏覽器打開，登入完瀏覽器轉回 shiyin://auth（AppHost.CompleteEnterpriseSignIn）：正在登入哪一列、每一列的錯誤
/// 放在這裡（不跟著畫面），畫面在 Changed 時重畫
/// </summary>
public static class AccountSignIn
{
    public enum Target { Cloud, Company }
    /// <summary>
    /// 從哪裡開始登入的：登入完設定頁的才打開設定，引導、對話框的留在原地；CloudOffer 是會議頁的「用拾音雲端整理」（R148.3），
    /// 登入完回到主視窗、整理記下的那場；OnboardingProvider 是引導選整理工具時的「拾音雲端」（R177.2），登入完接著選雲端；
    /// CloudSpeed 是轉得慢時的「用拾音雲端轉錄…」（R176.3），登入完把那場換到雲端轉
    /// </summary>
    public enum Origin { Settings, Onboarding, Prompt, CloudOffer, OnboardingProvider, CloudSpeed }

    /// <summary>正在登入哪一個（按鈕換成「在瀏覽器登入中…」、其他停用）</summary>
    public static Target? Busy { get; private set; }
    static Origin from = Origin.Settings;
    /// <summary>最近一次登入是從哪裡開始的</summary>
    public static Origin From => from;
    static readonly Dictionary<Target, string> errors = [];
    /// <summary>電腦數超過方案時官網「已登入的電腦」：錯誤下面放「管理已登入的電腦…」</summary>
    static readonly Dictionary<Target, Uri> devicesPages = [];
    /// <summary>公司那一列的網址欄位（重畫時留著）</summary>
    public static string CompanyUrl { get; set; } = "";
    public static event Action? Changed;

    public static string? Error(Target target) => errors.GetValueOrDefault(target);
    public static Uri? DevicesPage(Target target) => devicesPages.GetValueOrDefault(target);

    /// <summary>「管理已登入的電腦…」：有官網的網頁才有按鈕</summary>
    public static Button? DevicesButton(Target target) => DevicesPage(target) is { } page
        ? Sheet.Pill(L.T("管理已登入的電腦…"), compact: true, click: () => _ = Windows.System.Launcher.LaunchUriAsync(page))
        : null;

    // MARK: 會議頁的「用拾音雲端整理」（R148、M§125.1）

    /// <summary>「用拾音雲端整理」確認之後要整理的那場：登入中換了會議也照樣整理按下去的那場</summary>
    static long? offerMeeting;

    /// <summary>雲端的登入是從會議頁的「用拾音雲端整理」開始的（那一排換成「在瀏覽器登入中…」、下面寫這次的錯誤；設定頁開始的不算）</summary>
    public static bool FromCloudOffer => from == Origin.CloudOffer;

    /// <summary>確認之後還沒登入：記下這場，在瀏覽器登入拾音雲端（同 R136.3）</summary>
    public static void StartCloudOffer(AppHost host, long meetingId)
    {
        if (Busy is not null) return;
        offerMeeting = meetingId;
        Start(host, Target.Cloud, Origin.CloudOffer);
    }

    /// <summary>
    /// 登入了拾音雲端（本來就登入、或剛從瀏覽器回來）：雲端提供整理就改用雲端、整理這場；不提供時那一排寫原因，設定不動（R148.3、R148.4）
    /// </summary>
    public static void UseCloud(AppHost host, long? meetingId = null)
    {
        var id = meetingId ?? offerMeeting;
        offerMeeting = null;
        if (id is not long meeting) return;
        var switched = host.Controller.UseCloudSummarizer(meeting);
        host.Usage.CloudOffer(switched ? UsageStats.CloudOfferStep.Switched : UsageStats.CloudOfferStep.Failed);   // R168.2
        if (switched) return;
        from = Origin.CloudOffer;
        errors[Target.Cloud] = ServerNames.CloudBusy;
        Changed?.Invoke();
    }

    /// <summary>引導選了「拾音雲端」、登入了但雲端不提供整理（R177.2）：寫原因，設定不動</summary>
    public static void CloudUnavailable()
    {
        errors[Target.Cloud] = ServerNames.CloudBusy;
        Changed?.Invoke();
    }

    /// <summary>「用拾音雲端轉錄…」確認之後還沒登入（R176.4）：在瀏覽器登入，這段時間這台電腦照樣在轉</summary>
    public static void StartCloudSpeed(AppHost host, long meetingId, bool always)
    {
        if (Busy is not null) return;
        host.CloudSpeed.SignIn(meetingId, always);
        Start(host, Target.Cloud, Origin.CloudSpeed);
    }

#if DEBUG
    /// <summary>控制通道的 cloudoffer &lt;會議 id&gt; &lt;信箱&gt;：這次的雲端登入用伺服器開發用的登入（同 enterprise login），不開瀏覽器</summary>
    public static string? DebugDevEmail { get; set; }
#endif

    /// <summary>檢查網址 → 用預設瀏覽器打開伺服器的登入頁（雲端的網址是內建的）。async void：任何例外都接住，不能讓 app 當掉</summary>
    public static async void Start(AppHost host, Target target, Origin origin)
    {
        if (Busy is not null) return;
        if (target == Target.Company && CompanyUrl.Trim().Length == 0) return;
        try
        {
            Busy = target;
            from = origin;
            errors.Remove(target);
            devicesPages.Remove(target);
            Changed?.Invoke();
#if DEBUG
            if (target == Target.Cloud && DebugDevEmail is { } email)
            {
                DebugDevEmail = null;
                await host.Enterprise.DebugDevSignIn(host.Enterprise.CloudUrl.ToString(), email);
                if (Busy != target) return;
                host.ApplyEnterpriseDefaults();
                App.Current.EnterpriseSignedIn(null);
                return;
            }
#endif
            var attempt = await host.Enterprise.BeginSignIn(target == Target.Cloud ? host.Enterprise.CloudUrl.ToString() : CompanyUrl);
            if (Busy != target) return;   // 等的時候按了「取消」
            await Windows.System.Launcher.LaunchUriAsync(attempt.LoginUrl);
        }
        catch (EnterpriseException e) { Ui.Guard(() => Fail(host, target, e.Message, e.Quota?.DevicesPage)); }
        catch (Exception e)
        {
            Log.Error($"account sign-in failed: {e.GetType().Name}");
            Ui.Guard(() => Fail(host, target, EnterpriseException.Of(EnterpriseFailure.NotShiyin, cloud: target == Target.Cloud).Message));
        }
    }

    static void Fail(AppHost host, Target target, string message, Uri? devicesPage = null)
    {
        if (Busy != target) return;
        if (from == Origin.CloudOffer) host.Usage.CloudOffer(UsageStats.CloudOfferStep.Failed);   // R168.2
        if (from == Origin.CloudSpeed) host.CloudSpeed.SignInFailed(message, devicesPage is not null);
        Busy = null;
        offerMeeting = null;
        errors[target] = message;
        if (devicesPage is not null) devicesPages[target] = devicesPage;
        Changed?.Invoke();
    }

    /// <summary>「取消」：之後瀏覽器才轉回來的也不算（EnterpriseServer 忘掉這次的 state）</summary>
    public static void Cancel(AppHost host)
    {
        if (Busy is null) return;
        if (from == Origin.CloudOffer) host.Usage.CloudOffer(UsageStats.CloudOfferStep.Cancelled);   // R168.2
        if (from == Origin.CloudSpeed) host.CloudSpeed.SignInCancelled();
        host.Enterprise.CancelSignIn();
        Busy = null;
        // 取消了就不整理（R148.4）
        offerMeeting = null;
        Changed?.Invoke();
    }

    /// <summary>瀏覽器登入完回到拾音（App 呼叫）：error 是 null 時成功。回傳這次是從哪裡開始的；加入連結（沒按這裡的按鈕）算設定頁</summary>
    public static Origin Finished(string? error, Uri? devicesPage = null)
    {
        var origin = Busy is null ? Origin.Settings : from;
        var target = Busy ?? Target.Company;
        Busy = null;
        if (error is not null)
        {
            errors[target] = error;
            if (devicesPage is not null) devicesPages[target] = devicesPage;
        }
        else
        {
            errors.Clear();
            devicesPages.Clear();
        }
        Changed?.Invoke();
        return origin;
    }

    /// <summary>登出（R49.5）：送不出去、伺服器回得怪也照樣清掉本機的登入</summary>
    public static async Task SignOut(AppHost host)
    {
        try { await host.Enterprise.SignOut(); }
        catch (Exception e) { Log.Error($"enterprise sign-out failed: {e.GetType().Name}"); }
        host.Runner.Wake();
        Changed?.Invoke();
    }

    /// <summary>「升級方案…」（R136.5、R136.7）：雲端給的方案頁；還沒拿到帳號資料時用雲端網址的 /pricing</summary>
    public static void OpenPricing(AppHost host) => Open(host.Enterprise.CloudAccount?.PricingUrl, host, "pricing");

    /// <summary>「管理帳號…」：雲端的帳號頁（名字、密碼、兩步驟驗證、付款、刪除帳號）</summary>
    public static void OpenAccountPage(AppHost host) => Open(host.Enterprise.CloudAccount?.AccountUrl, host, "account");

    static void Open(string? link, AppHost host, string path)
    {
        var url = link is { } text && Uri.TryCreate(text, UriKind.Absolute, out var given) ? given : new Uri(host.Enterprise.SavedUrl ?? host.Enterprise.CloudUrl, path);
        _ = Windows.System.Launcher.LaunchUriAsync(url);
    }
}

/// <summary>
/// 三個選項（R136.3，同 Mac 的 AccountChooser）：拾音雲端、公司的伺服器、只用這台電腦三列一樣大。登入了就只剩登入的那一列：已登入誰、轉錄放哪裡、登出。
/// 雲端還沒開放（R136.8）時雲端那一列照樣在、停用；對話框、設定沒有「只用這台電腦」
/// </summary>
public static class AccountChooser
{
    public enum Mode { Onboarding, Prompt, Settings }

    public static FrameworkElement Build(AppHost host, Mode mode, Action? onLocal = null)
    {
        var server = host.Enterprise;
        var origin = mode switch { Mode.Onboarding => AccountSignIn.Origin.Onboarding, Mode.Prompt => AccountSignIn.Origin.Prompt, _ => AccountSignIn.Origin.Settings };
        var rows = new List<FrameworkElement>();
        if (server.Kind != EnterpriseKind.None) rows.Add(SignedInRow(host));
        else
        {
            rows.Add(CloudRow(host, origin));
            rows.Add(CompanyRow(host, origin));
            if (mode == Mode.Onboarding) rows.Add(LocalRow(onLocal));
        }
        var column = new StackPanel();
        for (var i = 0; i < rows.Count; i++)
        {
            if (i > 0) column.Children.Add(new Border { Height = 1, Background = Ui.Divider, Margin = new Thickness(54, 0, 0, 0) });
            column.Children.Add(rows[i]);
        }
        return new Border
        {
            Child = column, CornerRadius = new CornerRadius(12), Background = Ui.HighContrast ? null : Ui.CardBackground,
            BorderBrush = Ui.CardStroke, BorderThickness = new Thickness(1),
        };
    }

    /// <summary>一列：圖示（跟字同色）、標題（15 粗體）、一行灰字說明、右邊的按鈕；below 是說明下面多的東西（網址欄位、轉錄選單）；錯誤在最下面（⚠ 一行灰字）</summary>
    /// <param name="enabled">false：停用（雲端還沒開放，R136.8），圖示和字變淡</param>
    static FrameworkElement Row(string glyph, string title, string detail, string? error, FrameworkElement? trailing, FrameworkElement? below = null, bool enabled = true,
        FrameworkElement? errorAction = null)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = 20, Foreground = Ui.Primary, Width = 28, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        var text = Ui.Column(3, Ui.Text(title, 15, bold: true), Ui.Text(detail, 13, color: Ui.Secondary));
        if (!enabled) icon.Opacity = text.Opacity = 0.45;
        if (trailing is not null) trailing.VerticalAlignment = VerticalAlignment.Top;
        var column = Ui.Column(6, TwoColumns(text, trailing, 12), below);
        if (error is not null)
            column.Children.Add(Ui.Row(6, new FontIcon { Glyph = "", FontSize = 12, Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) },
                Ui.Text(error, 12, color: Ui.Secondary, select: true)));
        // 電腦數超過方案：「管理已登入的電腦…」
        if (errorAction is not null)
        {
            errorAction.HorizontalAlignment = HorizontalAlignment.Left;
            column.Children.Add(errorAction);
        }
        var row = new Border { Child = Ui.Split(icon, column, 12), Padding = new Thickness(14, 12, 14, 12) };
        AutomationProperties.SetName(row, title);
        return row;
    }

    /// <summary>
    /// 左邊佔滿、右邊照內容寬的兩欄。不用 Ui.Bar(null, …)：空的左欄也會留間距，標題、網址欄位、轉錄選單的左邊會對不齊
    /// （2026-11-29 虛擬機）
    /// </summary>
    static Grid TwoColumns(FrameworkElement main, FrameworkElement? side, double spacing)
    {
        var grid = new Grid { ColumnSpacing = spacing };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(main);
        if (side is not null) { Grid.SetColumn(side, 1); grid.Children.Add(side); }
        return grid;
    }

    /// <summary>登入的按鈕；正在登入這一列時換成「在瀏覽器登入中…」和「取消」，其他列停用</summary>
    static FrameworkElement SignInButton(AppHost host, AccountSignIn.Target target, string title, AccountSignIn.Origin origin, Func<bool>? ready = null)
    {
        if (AccountSignIn.Busy == target)
            return Ui.Row(8, new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center },
                Centered(Ui.Text(L.T("在瀏覽器登入中…"), 13, color: Ui.Secondary, wrap: false)), Sheet.Pill(L.T("取消"), compact: true, click: () => AccountSignIn.Cancel(host)));
        var button = Sheet.Pill(title, compact: true, click: () => AccountSignIn.Start(host, target, origin));
        button.IsEnabled = AccountSignIn.Busy is null && (ready?.Invoke() ?? true);
        return button;
    }

    static T Centered<T>(T element) where T : FrameworkElement
    {
        element.VerticalAlignment = VerticalAlignment.Center;
        return element;
    }

    /// <summary>雲端還沒開放（R136.8）：淡色、按鈕「即將推出」不能按</summary>
    static FrameworkElement CloudRow(AppHost host, AccountSignIn.Origin origin)
    {
        if (host.Enterprise.CloudAvailable)
            return Row("", L.T("拾音雲端"), L.T("分享會議給同事、雲端轉錄和整理。免費註冊。"), AccountSignIn.Error(AccountSignIn.Target.Cloud),
                SignInButton(host, AccountSignIn.Target.Cloud, L.T("登入或註冊"), origin), below: SlowComputerHint(host, origin), errorAction: AccountSignIn.DevicesButton(AccountSignIn.Target.Cloud));
        var soon = Sheet.Pill(L.T("即將推出"), compact: true);
        soon.IsEnabled = false;
        AutomationProperties.SetHelpText(soon, L.T("拾音雲端還沒開放"));
        return Row("", L.T("拾音雲端"), L.T("分享會議給同事、雲端轉錄和整理。免費註冊。"), null, soon, enabled: false);
    }

    /// <summary>引導的帳號那一步、這台電腦沒有 NVIDIA、AMD 顯示卡（R176.9）：自己轉會比較久，選之前先說；三個選項照舊一樣大、不預先選</summary>
    static FrameworkElement? SlowComputerHint(AppHost host, AccountSignIn.Origin origin) =>
        origin == AccountSignIn.Origin.Onboarding && (host.Gpu.Kind == GpuAcceleration.Pack.None || host.Gpu.CheckFirst)
            ? Ui.Text(L.T("這台電腦沒有獨立顯示卡，自己轉一小時的會議可能要將近一小時；雲端通常幾分鐘。"), 13, color: Ui.Secondary) : null;

    static FrameworkElement CompanyRow(AppHost host, AccountSignIn.Origin origin)
    {
        var url = Sheet.Field(new TextBox { Text = AccountSignIn.CompanyUrl, PlaceholderText = "https://shiyin.example.com" }, compact: true);   // l10n-skip
        AutomationProperties.SetName(url, L.T("網址"));
        url.IsEnabled = AccountSignIn.Busy is null;
        var slot = new Border();
        void Button() => slot.Child = SignInButton(host, AccountSignIn.Target.Company, L.T("登入"), origin, () => AccountSignIn.CompanyUrl.Trim().Length > 0);
        Button();
        url.TextChanged += (_, _) =>
        {
            var had = AccountSignIn.CompanyUrl.Trim().Length > 0;
            AccountSignIn.CompanyUrl = url.Text;
            if (had != url.Text.Trim().Length > 0) Button();
        };
        // Enter＝登入（同 Mac 的 onSubmit）
        url.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            AccountSignIn.Start(host, AccountSignIn.Target.Company, origin);
        };
        return Row("", L.T("公司的伺服器"), L.T("公司架好的拾音伺服器，輸入公司給你的網址。"), AccountSignIn.Error(AccountSignIn.Target.Company), null,
            TwoColumns(url, slot, 8), errorAction: AccountSignIn.DevicesButton(AccountSignIn.Target.Company));
    }

    static FrameworkElement LocalRow(Action? onLocal)
    {
        var button = Sheet.Pill(L.T("只用這台電腦"), compact: true, click: () => onLocal?.Invoke());
        button.IsEnabled = AccountSignIn.Busy is null;
        return Row("", L.T("只用這台電腦"), L.T("錄音、轉錄、整理都在這台電腦，不用帳號。之後可以在「設定 → 帳號」登入。"), null, button);
    }

    /// <summary>登入之後：已登入誰（雲端加方案）、轉錄放哪裡（R136.6）、登出</summary>
    static FrameworkElement SignedInRow(AppHost host)
    {
        var server = host.Enterprise;
        var cloud = server.Kind == EnterpriseKind.Cloud;
        var plan = cloud ? server.CloudAccount?.PlanName : null;
        var who = string.Join(" · ", new[] { server.Account?.Email ?? "", plan is { Length: > 0 } ? L.F("%@ 方案", plan) : "" }.Where(t => t.Length > 0));
        var signOut = Sheet.Pill(L.T("登出"), compact: true, click: () => _ = AccountSignIn.SignOut(host));
        return Row(cloud ? "" : "", server.DisplayName, L.F("已登入 %@", who), null, signOut, server.Transcribes ? TranscriptionPlace(host) : null);   // 公司關掉伺服器轉錄時不給選（R50.9）
    }

    /// <summary>「轉錄：在這台電腦／用拾音雲端（企業伺服器）」（R136.6）：用伺服器時記住原本的本機引擎，改回來時用它</summary>
    public static FrameworkElement TranscriptionPlace(AppHost host)
    {
        var server = host.Enterprise;
        var options = new List<(bool, string)> { (false, L.T("在這台電腦")), (true, server.Named(L.T("用企業伺服器"), L.T("用拾音雲端"))) };
        var box = Sheet.Combo(Ui.Combo(options, ServerUse.UsesServerTranscription(host.Settings), useServer =>
        {
            ServerUse.SetTranscription(host.Settings, useServer);
            host.Runner.Wake();
        }));
        box.MinWidth = 0;
        box.HorizontalAlignment = HorizontalAlignment.Left;
        var title = MeetingLanguages.Ui("轉錄", "Transcription");   // 「轉錄」在別處是動詞（Transcribing）
        AutomationProperties.SetName(box, title);
        return Ui.Row(8, Centered(Ui.Text(title, 13, color: Ui.Secondary, wrap: false)), box);
    }
}

/// <summary>
/// 舊用戶的「帳號」對話框（R136.4、M§109.3，同 Mac 的 AccountSheet）：更新後第一次打開跳一次；沒登入時右下是「先不要」，登入後是「完成」
/// </summary>
public static class AccountDialog
{
    /// <summary>開著（DEBUG 的 account、不重複開）</summary>
    public static bool IsOpen { get; private set; }

    public static async Task Show(MainWindow window, AppHost host)
    {
        if (window.XamlRoot is null || IsOpen) return;
        var title = L.T("帳號");
        var sheet = new SheetDialog(window, title, 492, 18);
        var chooser = new Border();
        var footer = new Border();
        void Build()
        {
            chooser.Child = AccountChooser.Build(host, AccountChooser.Mode.Prompt);
            var signedIn = host.Enterprise.Kind != EnterpriseKind.None;
            var caption = Ui.Text(L.T("之後可以在「設定 → 帳號」登入或登出。"), 12, color: Ui.Secondary);
            caption.VerticalAlignment = VerticalAlignment.Center;
            var button = signedIn ? Sheet.Pill(L.T("完成"), Sheet.Kind.Primary, click: sheet.Close)
                : Sheet.Pill(L.T("先不要"), click: () => { AccountSignIn.Cancel(host); sheet.Close(); });
            sheet.Primary = signedIn ? button : null;
            footer.Child = Sheet.Buttons(caption, button);
        }
        sheet.Form.Children.Add(Sheet.Header(title, () => { AccountSignIn.Cancel(host); sheet.Close(); },
            Sheet.Subtitle(host.Enterprise.CloudAvailable
                ? L.T("拾音現在可以登入了：分享會議給同事、在雲端轉錄和整理。不登入也照舊能用所有本機的功能。")
                : L.T("可以登入公司架好的拾音伺服器；拾音雲端即將推出。不登入也照舊能用所有本機的功能。"))));
        sheet.Form.Children.Add(chooser);
        sheet.Form.Children.Add(footer);
        sheet.Escape = () => { AccountSignIn.Cancel(host); sheet.Close(); };
        // Enter：登入後是「完成」；還沒登入、公司的網址欄位有字時是「登入」（對話框自己先接住 Enter，欄位收不到）
        sheet.Submit = () =>
        {
            if (host.Enterprise.Kind != EnterpriseKind.None) sheet.Close();
            else if (AccountSignIn.CompanyUrl.Trim().Length > 0) AccountSignIn.Start(host, AccountSignIn.Target.Company, AccountSignIn.Origin.Prompt);
        };
        // 登入中、登入好了整塊重畫：焦點給新的同一顆（design-windows §11.91）
        void Changed() => host.Post(() => sheet.Repaint(sheet.Form, Build));
        AccountSignIn.Changed += Changed;
        host.Enterprise.Changed += Changed;
        Build();
        IsOpen = true;
        try { await sheet.Show(); }
        finally
        {
            IsOpen = false;
            AccountSignIn.Changed -= Changed;
            host.Enterprise.Changed -= Changed;
        }
    }
}

/// <summary>
/// 設定的「帳號」（R136.5、M§109.3，原本的企業伺服器那一頁）：沒登入時是拾音雲端、公司的伺服器兩個選項；公司照舊（帳號、轉錄和整理要不要用、登出）；
/// 雲端是帳號、工作區、方案、這個月的用量、升級方案、管理帳號、兩個開關、隱私說明、登出
/// </summary>
public static class AccountSettings
{
    /// <summary>window：設定視窗（雲端紀錄的對話框開在它上面）</summary>
    public static FrameworkElement Build(AppHost host, Window window) => host.Enterprise.Kind switch
    {
        EnterpriseKind.Company => Ui.Card(Company(host, window)),
        EnterpriseKind.Cloud => Cloud(host, window),
        _ => Ui.Column(12, AccountChooser.Build(host, AccountChooser.Mode.Settings),
            Ui.Text(L.T("不登入也能用所有本機的功能：錄音、轉錄、說話者辨識都在這台電腦，整理用你選的 AI。"), 12, color: Ui.Secondary)),
    };

    static TextBlock Note(string text) => Ui.Text(text, 12, color: Ui.Secondary);

    /// <summary>帳號（信箱、已登入／登入已失效）；失效時說原因、「重新登入」</summary>
    static void AccountRows(AppHost host, StackPanel column, AccountSignIn.Target target)
    {
        var server = host.Enterprise;
        column.Children.Add(Ui.Bar(Ui.Text(L.T("帳號"), 14), null, Ui.Row(8, Ui.Text(server.Account?.Email ?? "", 14, color: Ui.Secondary, select: true),
            Ui.Text(server.IsSignedIn ? L.T("已登入") : L.T("登入已失效"), 14, color: server.IsSignedIn ? Ui.Celadon : Ui.Danger))));
        if (server.ExpiredMessage is not { } message) return;
        column.Children.Add(Ui.Text(message, 12, color: Ui.Danger));
        var busy = AccountSignIn.Busy is not null;
        var again = Ui.Button(busy ? L.T("登入中…") : L.T("重新登入"), () =>
        {
            if (target == AccountSignIn.Target.Company) AccountSignIn.CompanyUrl = server.SavedUrl?.ToString() ?? "";
            AccountSignIn.Start(host, target, AccountSignIn.Origin.Settings);
        });
        again.IsEnabled = !busy;
        if (AccountSignIn.Error(target) is { } error)
        {
            // 錯誤說明長的時候在按鈕右邊換行（Ui.Row 會切掉）
            var why = Ui.Text(error, 12, color: Ui.Danger);
            why.VerticalAlignment = VerticalAlignment.Center;
            column.Children.Add(Ui.Split(again, why, 10));
        }
        else column.Children.Add(again);
        if (AccountSignIn.DevicesButton(target) is { } devices) column.Children.Add(devices);
    }

    /// <summary>「用 &lt;伺服器&gt; 轉錄」「用 &lt;伺服器&gt; 整理會議紀錄」（R49.3、R136.5）：取消時改回登入前的設定</summary>
    static void Toggles(AppHost host, StackPanel column)
    {
        var server = host.Enterprise;
        var settings = host.Settings;
        if (server.Transcribes)
            column.Children.Add(Ui.Toggle(server.Named(L.T("用企業伺服器轉錄"), L.T("用拾音雲端轉錄")), ServerUse.UsesServerTranscription(settings), on =>
            {
                ServerUse.SetTranscription(settings, on);
                host.Runner.Wake();
            }));
        if (server.Account?.Llm == true)
            column.Children.Add(Ui.Toggle(server.Named(L.T("用企業伺服器整理會議紀錄"), L.T("用拾音雲端整理會議紀錄")), settings.ChosenProvider == LLMProvider.Enterprise,
                on => ServerUse.SetSummarizer(settings, on)));
    }

    /// <summary>公司的伺服器（R49、design-windows §12.11）：伺服器、帳號、轉錄和整理要不要用、說明、登出</summary>
    static FrameworkElement Company(AppHost host, Window window)
    {
        var server = host.Enterprise;
        var account = server.Account!;
        var column = Ui.Column(10);
        // 公司的 logo（R142.1、M§114.2）：有就放在名稱前面
        var name = Ui.Text(L.F("%@（%@）", account.CompanyName, server.Host), 14, color: Ui.Secondary, select: true);
        FrameworkElement serverValue = server.CompanyLogoPath is { } logo
            ? Ui.Row(8, new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(5),
                Child = new Microsoft.UI.Xaml.Controls.Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(logo)), Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform },
            }, name)
            : name;
        column.Children.Add(Ui.Bar(Ui.Text(L.T("伺服器"), 14), null, serverValue));
        AccountRows(host, column, AccountSignIn.Target.Company);
        // 公司規定（R142.3）：資料保留、匯出浮水印
        if (CompanyPolicy.Lines(account) is { Count: > 0 } lines)
        {
            var list = Ui.Column(3);
            foreach (var line in lines) list.Children.Add(Ui.Text(line, 14, color: Ui.Secondary));
            list.HorizontalAlignment = HorizontalAlignment.Right;
            column.Children.Add(Ui.Bar(Ui.Text(L.T("公司規定"), 14), null, list));
        }
        Toggles(host, column);
        // 雲端紀錄（R144）：公司打開了模組時
        if (account.Records) CloudRecordsUi.AddSettings(host, column, window);
        // 公司關掉伺服器轉錄時（R50.9）：錄音不會送到伺服器；伺服器用外部服務轉錄時寫出送到哪裡（R143）
        column.Children.Add(Note(!server.Transcribes
            ? L.T("轉錄：公司的伺服器沒有提供轉錄，錄音在這台電腦上轉錄，不會送出。")
            : account.External is { } external
            ? L.F("轉錄：錄音會送到 %@（公司的伺服器），再由伺服器切成小段送到%@轉錄，轉完就刪。說話者辨識在伺服器上做，聲紋只存在這台電腦；筆記、會議紀錄不會因為轉錄送出。",
                server.Host, external.Phrase)
            : L.F("轉錄：錄音會送到 %@（公司的伺服器），轉完就刪。說話者辨識也在伺服器上做，聲紋只存在這台電腦；筆記、會議紀錄不會因為轉錄送出。伺服器用的轉錄引擎：%@。",
                server.Host, account.Engine == "qwen" ? L.T("Qwen3-ASR（阿里巴巴開源）") : L.T("Breeze ASR 25（聯發科）"))));
        // 分享（R125.8、M§99.5）：公司有開時
        if (account.Sharing is not null)
            column.Children.Add(Note(L.F("分享：你分享的會議（封包）存在 %@，直到你停止分享或到期；收到的人匯入後是他自己的一份。", server.Host)));
        column.Children.Add(Ui.Button(L.T("登出"), () => _ = AccountSignIn.SignOut(host)));
        return column;
    }

    /// <summary>登入雲端時（M§109.3）：拿不到帳號資料時顯示上次的、沒有就只顯示信箱</summary>
    static FrameworkElement Cloud(AppHost host, Window window)
    {
        var server = host.Enterprise;
        // 30 秒內不重拿；內容變了 EnterpriseServer.Changed 會讓這一頁重畫
        _ = server.RefreshCloudAccount();
        var cloud = server.CloudAccount;
        var first = Ui.Column(10);
        AccountRows(host, first, AccountSignIn.Target.Cloud);
        if (cloud is { Workspaces.Count: > 1 })
        {
            var options = cloud.Workspaces.Select(w => (w.Id, w.Kind == "personal" ? L.T("個人") : w.Name)).ToList();
            var box = Ui.Combo(options, cloud.CurrentWorkspace ?? "", id => _ = server.SelectWorkspace(id));
            AutomationProperties.SetName(box, L.T("算在"));
            first.Children.Add(Ui.Bar(Centered(Ui.Text(L.T("算在"), 14)), null, box));
        }
        first.Children.Add(Ui.Bar(Centered(Ui.Text(L.T("方案"), 14)), null, Ui.Row(10, Centered(Ui.Text(cloud?.PlanName ?? "—", 14, color: Ui.Secondary)),
            Ui.Button(L.T("升級方案…"), () => AccountSignIn.OpenPricing(host)))));
        var page = Ui.Column(16, Ui.Card(first));
        if (cloud is not null && (cloud.TranscribeMinutes is not null || cloud.Summaries is not null))
        {
            var usage = Ui.Column(10, Ui.Text(L.T("這個月"), 15, bold: true));
            if (cloud.TranscribeMinutes is { } minutes) usage.Children.Add(Meter(L.T("雲端轉錄"), minutes, L.T("分鐘")));
            if (cloud.Summaries is { } summaries) usage.Children.Add(Meter(L.T("雲端整理"), summaries, L.T("次")));
            if (cloud.ResetsAt is { } resetsAt) usage.Children.Add(Note(L.F("%@ 重算", Shiyin.Model.DateText.ServerDay(resetsAt))));
            page.Children.Add(Ui.Card(usage));
        }
        var use = Ui.Column(10);
        Toggles(host, use);
        use.Children.Add(Note(L.T("轉錄：選「用拾音雲端轉錄」時，錄音會送到拾音雲端，轉完就刪；說話者辨識也在拾音雲端做，聲紋只存在這台電腦。整理：選拾音雲端時，逐字稿送到拾音雲端整理，不會留著。帳號、用量（分鐘、次數，不含會議內容）存在拾音雲端。")));
        if (server.Account?.Sharing is not null)
            use.Children.Add(Note(L.T("分享：你分享的會議（封包）存在拾音雲端，直到你停止分享或到期；收到的人匯入後是他自己的一份。")));
        page.Children.Add(Ui.Card(use));
        // 雲端紀錄（R144）：方案有提供時
        if (server.Account?.Records == true)
        {
            var records = Ui.Column(10);
            CloudRecordsUi.AddSettings(host, records, window);
            page.Children.Add(Ui.Card(records));
        }
        var manage = Ui.Link(L.T("管理帳號…"), () => AccountSignIn.OpenAccountPage(host));
        manage.VerticalAlignment = VerticalAlignment.Center;
        var signOut = Ui.Button(L.T("登出"), () => _ = AccountSignIn.SignOut(host));
        if (!Ui.HighContrast) signOut.Foreground = Ui.Danger;
        page.Children.Add(Ui.Card(Ui.Bar(manage, null, signOut)));
        return page;
    }

    static T Centered<T>(T element) where T : FrameworkElement
    {
        element.VerticalAlignment = VerticalAlignment.Center;
        return element;
    }

    /// <summary>「12／60 分鐘」和細的進度條（用完了是紅的）；不限寫「不限」</summary>
    static FrameworkElement Meter(string title, CloudAccount.Meter meter, string unit)
    {
        FrameworkElement value;
        if (meter.Limit is long limit)
        {
            var bar = new ProgressBar { Value = Math.Min(meter.Used, limit), Maximum = Math.Max(limit, 1), Width = 160 };
            if (meter.Used >= limit) bar.Foreground = Ui.Danger;
            var column = Ui.Column(4, Ui.Text(L.F("%lld／%lld %@", meter.Used, limit, unit), 14, color: Ui.Secondary, wrap: false), bar);
            ((TextBlock)column.Children[0]).HorizontalAlignment = HorizontalAlignment.Right;
            value = column;
        }
        else value = Ui.Text(L.F("%lld %@ · 不限", meter.Used, unit), 14, color: Ui.Secondary, wrap: false);
        var row = Ui.Bar(Centered(Ui.Text(title, 14)), null, value);
        AutomationProperties.SetName(row, title);
        return row;
    }
}
