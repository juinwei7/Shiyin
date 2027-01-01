using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Platform;
using Shiyin.Services;
using Shiyin.Text;
using Shiyin.Services.Capture;

namespace Shiyin.App;

public static class Program
{
    /// <summary>
    /// 進入點（design-windows §12.1）：Velopack 的安裝、更新 hook 先跑；已經開著拾音的話，把參數（要開的檔案）轉給它再結束
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
#if DEBUG
        // 驗證用：啟動時丟出的例外都記下來（%TEMP%\shiyin-exceptions.log），WinUI 在啟動中當掉時只看得到 0xc000027b
        var trace = Path.Combine(Path.GetTempPath(), "shiyin-exceptions.log");
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            try { File.AppendAllText(trace, $"{DateTime.Now:HH:mm:ss.fff} {e.Exception.GetType().FullName} 0x{e.Exception.HResult:X8}: {e.Exception.Message}\n{Environment.StackTrace}\n\n"); }
            catch (IOException) { }
        };
#endif
        // 不在啟動時自動套用下載好的更新（M§142.6）：背景下載完、還沒驗證簽章時結束的話，那個更新檔沒驗證過。
        // 驗證過的版本由 Updater 記著，結束時（WaitExitThenApplyUpdates）或「重新開啟並更新」才套用
        Velopack.VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnAfterInstallFastCallback(_ =>
            {
                AppHost.UseSavedInterfaceLanguage();
                FileAssociations.Register();
                Shortcuts.Create(L.T("拾音"));
            })
            .OnAfterUpdateFastCallback(_ =>
            {
                AppHost.UseSavedInterfaceLanguage();
                Shortcuts.Rename(L.T("拾音"));
            })
            .OnBeforeUninstallFastCallback(_ =>
            {
                FileAssociations.Unregister();
                Notifier.Unregister();
                Shortcuts.Remove();
            })
            .Run();
        // 結束後馬上又打開、上次結束交給 Velopack 的更新還在套用：交給 Update.exe 等它套完再打開，這次不打開（不然套用時會被結束掉）
        if (PendingApply.HandOff(args)) return 0;
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var instance = AppInstance.FindOrRegisterForKey("ShiyinMain");
        if (!instance.IsCurrent)
        {
            // 在別的執行緒等轉送完成（直接在 STA 的主執行緒上 Wait 可能卡住）
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Task.Run(() => instance.RedirectActivationToAsync(activation).AsTask()).Wait(TimeSpan.FromSeconds(10));
            return 0;
        }
        instance.Activated += (_, e) => App.Current?.Activated(e);
        Application.Start(p =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App(args);
        });
        return 0;
    }
}

/// <summary>
/// app（同 Mac 的 ShiyinApp、AppDelegate）：主視窗、設定、引導、說明、回報問題、問所有會議、系統匣、偵測會議的提醒、結束
/// </summary>
public sealed class App : Application, Microsoft.UI.Xaml.Markup.IXamlMetadataProvider
{
    public static new App Current { get; private set; } = null!;

    // 畫面全部用 C# 建（D59），沒有 XAML 編譯器產生的型別資訊：WinUI 讀控制項的主題（XamlControlsResources）時
    // 要靠這個找到控制項程式庫的型別，不然讀到一半就失敗（「Cannot find a resource with the given key」，啟動就當掉）
    readonly Microsoft.UI.Xaml.XamlTypeInfo.XamlControlsXamlMetaDataProvider xamlTypes = new();
    public Microsoft.UI.Xaml.Markup.IXamlType GetXamlType(Type type) => xamlTypes.GetXamlType(type);
    public Microsoft.UI.Xaml.Markup.IXamlType GetXamlType(string fullName) => xamlTypes.GetXamlType(fullName);
    public Microsoft.UI.Xaml.Markup.XmlnsDefinition[] GetXmlnsDefinitions() => xamlTypes.GetXmlnsDefinitions();

    readonly string[] args;
    readonly DispatcherQueue ui = DispatcherQueue.GetForCurrentThread();
    /// <summary>讀不到設定檔的視窗，和它開著時轉過來的檔案、連結</summary>
    Window? unreadable;
    readonly List<AppActivationArguments> early = [];
    AppHost? host;
    MainWindow? main;
    SettingsWindow? settings;
    Window? onboarding, guide, report, about, askAll;
    MeetingPromptWindow? prompt;
    /// <summary>右下角的小視窗（DEBUG 的 state、meetingaction）</summary>
    public MeetingPromptWindow? PromptWindow => prompt;
    /// <summary>錄音島（R81.9、design-windows §11.21）</summary>
    IslandWindow? island;
    public IslandWindow? Island => island;
    /// <summary>主視窗的 HWND（錄音島的「打開拾音」拉到前面用）</summary>
    public IntPtr? MainHandle => main?.Handle;
    WinUIEx.TrayIcon? tray;
    /// <summary>系統匣現在是斜線麥克風的圖示（R116.6；DEBUG 的 state 讀）</summary>
    public bool TrayMicPaused => trayMicPaused;
    bool trayMicPaused;

    public App(string[] args)
    {
        Current = this;
        this.args = args;
        // 對比主題（高對比）：不要讓 WinUI 自動在字後面加底板、把字換成文字的顏色（預設 Auto）。拾音的顏色在對比主題時自己換成系統色
        //（Ui 的 Celadon、Secondary…，design-windows §11.3）；自動調整時選到的列、強調色的按鈕上每段字都是一塊黑底（2026-11-16 虛擬機「夜空」）
        HighContrastAdjustment = ApplicationHighContrastAdjustment.None;
        UnhandledException += (_, e) => { Log.Error($"unhandled: {e.Exception.GetType().Name}"); e.Handled = true; };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs launch)
    {
        // 畫面全部用 C# 建，WinUI 控制項的樣式要自己加進資源（沒有 App.xaml）
        Ui.ApplyAccent(Resources);
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        Open();
    }

    /// <summary>打開（服務、主視窗、系統匣）。讀不到設定檔時按「再試一次」會再叫一次，這時只等 1 秒：等的時候畫面不會動</summary>
    void Open(TimeSpan? settingsWait = null)
    {
        try { host = new AppHost(DispatcherQueue.GetForCurrentThread(), args, settingsWait); }
        catch (SettingsUnreadableException e)
        {
            // 別的程式一直開著設定檔（防毒、備份）：先不開，不用預設值往下跑（design-windows §11.87）
            ShowSettingsUnreadable(e.Path);
            return;
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // 遷移在交易裡進行，失敗時原本的資料不會被改到（N3）；說明清楚後結束，不要直接閃退
            ShowFatal(e.Message);
            return;
        }
        // 上次下載、驗證好卻沒套用成（關機、登出、當機）：先套用、重新打開（M§142.6）。
        // 打開檔案、連結、點通知開的不套用：Velopack 重開時不帶參數，要打開的東西會不見；這次照舊結束時套用
        if (!LaunchedToOpenSomething() && host.Updater?.ApplyLeftoverAtStartup() == true) return;
        host.ShowMain = id => { if (id is long m) ShowMeeting(m); else ShowMain(); };
        host.ShowMeetingAt = (id, seconds) =>
        {
            if (!ShowMeeting(id)) return;
            main?.State.SetTab(DetailTab.Transcript);
            host.Player.Seek(seconds, play: false);
        };
        host.ShowMeetingPrompt = ShowMeetingPrompt;
        // 點了分享的通知（R125.5）：打開「與我分享」的那一場
        host.ShowShared = id =>
        {
            ShowMain();
            main?.ShowShared(id);
        };
        // 點了公告的通知（R146.5、M§123.2）：打開主視窗和動態、展開那一則
        host.ShowActivity = id =>
        {
            ShowMain();
            main?.OpenActivity(id);
        };
        // 倒數收起了（時間到、錄音先停了、會議還在）：島上、小視窗的「會議好像結束了」跟著收起（R95）；自動開始錄的倒數也是（R184）
        host.MeetingEnd.Ended += () => host.Post(() => ClosePrompts(p => p is MeetingDetector.Prompt.Stop));
        host.MeetingStart.Ended += () => host.Post(() => ClosePrompts(p => p is MeetingDetector.Prompt.AutoStart));
        // 開始錄音（不管從哪裡）時，「要開始錄音嗎？」、自動開始的倒數不用了（島自己收）
        host.Recorder.Started += () => host.Post(() => { if (prompt?.Prompt is MeetingDetector.Prompt.Start or MeetingDetector.Prompt.AutoStart) prompt.Close(); });
        main = new MainWindow(host);
        Pdf.Window = main.Handle;
        MindMapImage.Root = () => main?.XamlRoot;
        main.Activate();
        host.Start();
        island = new IslandWindow(host);
        BuildTray();
        if (!host.Settings.Flag(AppSettings.OnboardingKey, false)) ShowOnboarding();
        else if (!host.Settings.Flag(AppSettings.GuideKey, false))
        {
            host.Settings.Set(AppSettings.GuideKey, true);
            ShowGuide();
        }
        // 舊用戶跳一次「帳號」（R136.4）；錄音中不跳，錄完再跳
        PromptAccountIfNeeded();
        host.Recorder.Finished += _ => host.Post(PromptAccountIfNeeded);
        OpenFiles(args);
        foreach (var activation in early) Handle(activation);
        early.Clear();
#if DEBUG
        Debug.ControlPipe.Start(host, this);
        Debug.DebugMetrics.Start(DispatcherQueue.GetForCurrentThread());
#endif
        if (host.Updater is { } forRestart) forRestart.BeforeRestart = async () => { await host.OnUI(FlushDrafts); await Task.Run(host.Settings.Flush); };
        // 登出、關機、Windows 更新重開（WM_ENDSESSION，wParam 不是 0 才是真的要結束）：不走「結束拾音」，這一下回去之後系統就會結束拾音
        WinUIEx.WindowManager.Get(main).WindowMessageReceived += (_, e) =>
        {
            if (e.Message is not { MessageId: 0x0016, WParam: not 0 }) return;
            FlushDrafts();
            host.Settings.Flush();
        };
        if (host.Updater is { } updater)
        {
            // 照 R10.6 先問（行動網路、手動檢查遇到錄音中）、背景下載好了問要不要重新開啟（R169.2、M§142.3）
            updater.AskToInstall += (version, notes) => host.Post(() => _ = AskToUpdate(version, notes));
            updater.ReadyToRestart += (version, notes) => host.Post(() => _ = AskToRestart(version, notes));
            // 從設定頁開始下載時，主視窗還開著的詢問收起來：同時只能開一個 ContentDialog，開著的話結束時的確認出不來
            updater.Changed += () => host.Post(() =>
            {
                if (updater.Current is Updater.State.Downloading or Updater.State.Installing && updater.DownloadInForeground) askDialog?.Hide();
            });
        }
    }

    void ShowSettingsUnreadable(string path)
    {
        var window = new Window { Title = L.T("拾音讀不到設定檔") };
        var text = Ui.Text(L.F("別的程式正開著設定檔（例如防毒、備份），拾音先不打開。你的會議和設定都沒有被改動，過一下再試一次就好。\n\n檔案在：%@", path), select: true);
        // 先開好新的再關這個：最後一個視窗關掉時 app 會結束
        var again = Ui.Button(L.T("再試一次"), () => { Open(TimeSpan.FromSeconds(1)); window.Close(); }, accent: true);
        unreadable = window;
        window.Content = Ui.WindowBackground(Ui.Scroll(Ui.Column(16, Ui.Text(L.T("拾音讀不到設定檔"), 20, bold: true), text,
            Ui.Row(8, again, Ui.Button(L.T("結束拾音"), () => Exit())))));
        WindowPlacement.Center(window, 620, 330);
        window.Activate();
    }

    void ShowFatal(string reason)
    {
        var window = new Window { Title = L.T("拾音沒辦法開啟資料庫") };
        var paths = ShiyinPaths.FromEnvironment();
        var text = Ui.Text(L.F("原因：%@\n\n你的資料沒有被改動。升級前的備份在：%@\n請把這個訊息截圖給維護拾音的人。", reason, paths.Backups), select: true);
        window.Content = Ui.WindowBackground(Ui.Scroll(Ui.Column(16, Ui.Text(L.T("拾音沒辦法開啟資料庫"), 20, bold: true), text, Ui.Button(L.T("結束拾音"), () => Exit(), accent: true))));
        WindowPlacement.Center(window, 680, 420);
        window.Activate();
    }

    /// <summary>第二次啟動轉過來的參數（檔案總管「開啟檔案」、拖到圖示上，R3.1）</summary>
    public void Activated(AppActivationArguments e) => ui.TryEnqueue(() =>
    {
        if (host is not null) { Handle(e); return; }
        // 還沒打開（讀不到設定檔的視窗開著）：先記著，打開之後再處理
        early.Add(e);
        unreadable?.Activate();
    });

    void Handle(AppActivationArguments e)
    {
        host?.Post(() =>
        {
            IReadOnlyList<string> arguments = e.Data switch
            {
                Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs protocol => [protocol.Uri.AbsoluteUri],
                Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch => CommandLine.Split(launch.Arguments),
                _ => [],
            };
            // 點通知、按通知的按鈕（shiyin: 網址，D62）：交給 Notifier，按「不要再提醒」時不用打開主視窗
            if (arguments.Any(NotificationLinks.IsLink)) { OpenLinks(arguments); return; }
            ShowMain();
            OpenFiles(arguments);
        });
    }

    /// <summary>DEBUG 控制通道：等於點了這個 shiyin: 網址</summary>
    public void OpenLink(string link) => OpenLinks([link]);

    void OpenLinks(IEnumerable<string> arguments)
    {
        if (host is null) return;
        foreach (var link in arguments.Where(NotificationLinks.IsLink))
        {
            // 企業伺服器的登入回呼（shiyin://auth，design-windows §12.11）、加入連結（shiyin://join，R49.7）
            if (EnterpriseServer.IsCallback(link)) _ = host.CompleteEnterpriseSignIn(link);
            else if (EnterpriseServer.IsJoin(link)) Join(EnterpriseServer.JoinServer(link));
            // 分享的網頁上的「用拾音打開」（shiyin:share，R125.6）：先問再匯入
            else if (EnterpriseShares.IsShareLink(link))
            {
                ShowMain();
                main?.OpenShareLink(link);
            }
            else host.Notifier.Open(link);
        }
    }

    /// <summary>加入連結（R49.7）：打開設定的「帳號」，等畫面好了再問要不要加入</summary>
    void Join(string server)
    {
        ShowSettings("enterprise");
        var window = settings;
        window?.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => window.ConfirmJoin(server));
    }

    /// <summary>
    /// 瀏覽器登入完回到拾音：從設定頁、加入連結開始的拉到前面、打開設定的「帳號」，失敗時說明原因；
    /// 從引導、「帳號」對話框開始的回到那裡（那一列換成已登入，失敗的原因寫在那一列，R136.3）；
    /// 從會議頁的「用拾音雲端整理」開始的回到主視窗，成功就改用雲端、整理那場，失敗的原因寫在那一排，不打開設定（R148.3）
    /// </summary>
    public void EnterpriseSignedIn(string? error, Uri? devicesPage = null)
    {
        switch (AccountSignIn.Finished(error, devicesPage))
        {
            case AccountSignIn.Origin.Onboarding:
                onboarding?.Activate();
                // 從帳號那一步開始登入、等的時候到整理工具選了「拾音雲端」（R177.2）
                if (error is null) OtherWindows.OnboardingCloudSignedIn?.Invoke();
                return;
            case AccountSignIn.Origin.OnboardingProvider:
                // 引導選整理工具時的「拾音雲端」（R177.2）；登入的時候關掉了引導：照他選的改用雲端整理
                if (onboarding is not null)
                {
                    onboarding.Activate();
                    if (error is null) OtherWindows.OnboardingCloudSignedIn?.Invoke();
                    return;
                }
                ShowMain();
                if (error is null && host?.Enterprise.LlmReady == true) ServerUse.SetSummarizer(host.Settings, true);
                return;
            case AccountSignIn.Origin.CloudSpeed:
                ShowMain();
                if (host is null) return;
                if (error is null) _ = SwitchToCloud(host);
                else host.CloudSpeed.SignInFailed(error, devicesPage is not null);
                return;
            case AccountSignIn.Origin.Prompt:
                ShowMain();
                return;
            case AccountSignIn.Origin.CloudOffer:
                ShowMain();
                if (error is null && host is not null) AccountSignIn.UseCloud(host);
                else host?.Usage.CloudOffer(UsageStats.CloudOfferStep.Failed);   // 匿名統計（R168.2）
                return;
        }
        ShowSettings("enterprise");
        settings?.Refresh();
        Notice(error ?? (host?.Enterprise.IsCloud == true ? L.T("已登入拾音雲端") : L.T("已登入企業伺服器")));
    }

    /// <summary>登入好了，把那場換到拾音雲端轉（R176.4）；收不收得下由 CloudSpeed 再確認一次。沒有人等這個 Task：例外要記下來</summary>
    async Task SwitchToCloud(AppHost current)
    {
        try { await current.CloudSpeed.SignedIn(); }
        catch (Exception e) { Log.Error($"cloud speed: switch failed: {e.GetType().Name}"); }
        main?.RefreshStatus();
    }

    /// <summary>
    /// 舊用戶更新後跳一次「帳號」對話框（R136.4、R136.8、M§109.3，同 Mac 的 promptAccountIfNeeded）：完成過引導、沒登入、不在錄音，
    /// 而且還沒跳過（或跳的時候雲端還沒開放、現在開放了，再跳一次）；已經登入公司伺服器的人直接記成跳過了。打開時就記，當掉也不會一直跳
    /// </summary>
    public void PromptAccountIfNeeded()
    {
        if (host is null || main is null) return;
        var s = host.Settings;
        if (!CloudService.ShouldPromptAccount(s.Flag(AppSettings.OnboardingKey, false), s.Flag(CloudService.AccountPromptShownKey, false),
                s.Flag(CloudService.AccountPromptCloudKey, false), host.Enterprise.CloudAvailable)) return;
        if (host.Enterprise.Kind != EnterpriseKind.None) { MarkAccountPrompt(host); return; }
        if (host.Recorder.IsRecording || AccountDialog.IsOpen) return;
        MarkAccountPrompt(host);
        _ = ShowAccountPromptWhenReady();
    }

    /// <summary>
    /// 主視窗出來（有 XamlRoot）再等一秒才開：剛啟動時 XamlRoot 還是 null，AccountDialog.Show 會直接返回、什麼都沒跳
    /// （2026-11-30 虛擬機：啟動時記了「跳過了」卻沒看到對話框）。等不到、或開始錄音了就改回沒跳過，之後再跳
    /// </summary>
    async Task ShowAccountPromptWhenReady()
    {
        if (host is null) return;
        var waited = 0;
        for (; waited < 30 && main?.XamlRoot is null; waited++) await Task.Delay(500);
        await Task.Delay(TimeSpan.FromSeconds(1));
        Log.Info($"account prompt: window ready after {waited * 500} ms, {(main?.XamlRoot is null ? "no window" : host.Recorder.IsRecording ? "recording" : "showing")}");
        if (main?.XamlRoot is null || host.Recorder.IsRecording)
        {
            host.Settings.Set(CloudService.AccountPromptShownKey, false);
            return;
        }
        await ShowAccountDialog();
    }

    /// <summary>帳號那一步看過了（舊用戶的對話框、走完引導）：記下當時雲端開放了沒，開放後沒看過的再跳一次（R136.8）</summary>
    public static void MarkAccountPrompt(AppHost host)
    {
        host.Settings.Set(CloudService.AccountPromptShownKey, true);
        host.Settings.Set(CloudService.AccountPromptCloudKey, host.Enterprise.CloudAvailable);
    }

    /// <summary>「帳號」對話框（DEBUG 的 accountprompt 也用）</summary>
    public async Task ShowAccountDialog()
    {
        if (host is null || main is null) return;
        try { await AccountDialog.Show(main, host); }
        catch (Exception e) { Log.Error($"account dialog failed: {e.GetType().Name}"); }
    }

    /// <summary>這次是為了打開什麼才啟動的（檔案、shiyin:// 連結、通知、轉過來的啟動），不是單純打開拾音</summary>
    bool LaunchedToOpenSomething()
    {
        if (args.Any(a => !a.StartsWith("--")) || early.Count > 0) return true;
        try { return AppInstance.GetCurrent().GetActivatedEventArgs().Kind != ExtendedActivationKind.Launch; }
        catch (Exception) { return true; }
    }

    void OpenFiles(IEnumerable<string> arguments)
    {
        if (host is null || main is null) return;
        OpenLinks(arguments);
        var files = arguments.Where(a => !a.StartsWith("--") && File.Exists(a) && !a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList();
        if (files.Count > 0) _ = host.Controller.ImportDirectly(files, main.State.CurrentFolder, main.State.Selection);
    }

    public void Notice(string message) => main?.ShowNotice(message);

    /// <summary>offerPending：順便問還沒問成的「準備好了」。結束時打開主視窗問要不要結束的不問（不然先跳更新的詢問）</summary>
    public void ShowMain() => ShowMain(offerPending: true);

    void ShowMain(bool offerPending)
    {
        if (main is null) return;
        main.AppWindow.Show();
        main.Activate();
        if (offerPending && pendingRestartOffer is { } offer && host?.Updater?.StagedVersion == offer.Version) _ = AskToRestart(offer.Version, offer.Notes);
    }

    /// <summary>還沒問成的「準備好了」（R169.2）</summary>
    (string Version, string? Notes)? pendingRestartOffer;

    /// <summary>打開詞彙表（R129.2、R129.3，同 Mac 的 showGlossary）：主視窗拿到前景、側欄選到「詞彙」。設定頁的「打開詞彙表」用</summary>
    public void ShowGlossary()
    {
        if (main is null) return;
        ShowMain();
        main.ShowGlossary();
    }

    /// <summary>打開那場會議；會議已經永久刪掉了（舊的通知、AI 工具給的舊連結，M§44.5）就打開主視窗、提示，回傳 false</summary>
    public bool ShowMeeting(long id)
    {
        if (host?.Db.Meeting(id) is null)
        {
            ShowMain();
            Notice(L.T("找不到這場會議，可能已經刪掉了"));
            return false;
        }
        main?.Reveal(id);
        return true;
    }

    static void Bring(Window window, int width, int height)
    {
        WindowPlacement.Center(window, width, height);
        // 同 Mac 的使用說明、回報問題、問所有會議（520～560 × 440～480）
        WindowPlacement.MinimumSize(window, Math.Min(width, 520), Math.Min(height, 440));
        window.Activate();
    }

    /// <summary>開著的設定視窗（DEBUG 控制通道的 state、settingssearch 用）</summary>
    public SettingsWindow? Settings => settings;

    /// <summary>
    /// 打開設定（R108）。page：要直接打開的那一頁（SettingsPages 的代號、0～7、以前的頁名）；沒給時停在上次那一頁（R108.5）。
    /// 從會議頁「設定整理工具」「打開設定」來的給整理工具（或企業伺服器），不然會停在上次看的別頁
    /// </summary>
    public void ShowSettings(string? page = null)
    {
        if (host is null) return;
        if (settings is null)
        {
            settings = new SettingsWindow(host);
            settings.Closed += (_, _) => settings = null;
        }
        if (page is not null) settings.Open(page);
        settings.Activate();
    }

    /// <summary>
    /// 人物頁的「錄一段我的聲音…」（R160.10、M§135.4）：打開設定的「轉錄」頁，直接開錄聲音的對話框（聲紋功能關著、錄音中時不開，設定頁寫原因）
    /// </summary>
    public void RecordMyVoice()
    {
        ShowSettings("transcription");
        settings?.RecordMyVoiceWhenReady();
    }

    /// <summary>DEBUG 控制通道的 closewindow settings</summary>
    public void CloseSettings() => settings?.Close();

    public void ShowOnboarding()
    {
        if (host is null) return;
        onboarding ??= OtherWindows.Onboarding(host, () => { onboarding?.Close(); });
        onboarding.Closed += (_, _) => onboarding = null;
        Bring(onboarding, 640, 600);
    }

    public void ShowGuide()
    {
        guide ??= OtherWindows.Guide();
        guide.Closed += (_, _) => guide = null;
        Bring(guide, 720, 800);
    }

    public void ShowReport()
    {
        if (host is null) return;
        report ??= OtherWindows.Report(host);
        report.Closed += (_, _) => report = null;
        Bring(report, 600, 520);
    }

    public void ShowAbout()
    {
        if (host is null) return;
        about ??= OtherWindows.About(host);
        about.Closed += (_, _) => about = null;
        Bring(about, 620, 560);
    }

    public void ShowAskAll()
    {
        if (host is null || main is null) return;
        askAll ??= OtherWindows.AskAll(host, main);
        askAll.Closed += (_, _) => askAll = null;
        Bring(askAll, 720, 740);
    }

    /// <summary>偵測會議（M§21.7、M§153.3，同 Mac 的 showMeetingPrompt）</summary>
    void ShowMeetingPrompt(MeetingDetector.Prompt p)
    {
        if (host is null) return;
        switch (p)
        {
            // 正在倒數要開始錄了：別的 app 不能蓋掉它（先倒數的那場會整場沒錄到）。倒數取消的話，下一次看的時候再問
            case MeetingDetector.Prompt.Start or MeetingDetector.Prompt.AutoStart when host.MeetingStart.Active: host.Detector.AskLater(p.App.Id); return;
            // 設定是自動開始（R184.2）：先開始倒數，島、小視窗才寫得出秒數
            case MeetingDetector.Prompt.AutoStart: host.MeetingStart.Start(p.App); break;
            // 開始不了：正在用拾音的話，主視窗上已經有寫原因的對話框
            case MeetingDetector.Prompt.StartFailed when main?.IsForeground == true: return;
            // 不到 1 分鐘的那場剛停掉、放到垃圾桶了（M§153.4）：沒有在錄，不用再說會議結束
            case MeetingDetector.Prompt.Stop when !host.Recorder.IsRecording: return;
            // 會議好像結束了：倒數完自動停止錄音（R95、M§69）；設定關著、這場按過「繼續錄」的不倒數，只提醒
            case MeetingDetector.Prompt.Stop: host.MeetingEnd.Start(); break;
        }
        // 自動開始的倒數不用通知：5 秒內要按得到按鈕，而且分享畫面、全螢幕時 Windows 會先收起通知。開始不了也寫在同一個地方
        Show(PromptContent.For(host, p), notify: () => p is not (MeetingDetector.Prompt.AutoStart or MeetingDetector.Prompt.StartFailed) && host.Notifier.MeetingPrompt(p));
    }

    /// <summary>定時停止的倒數（R110.3、M§84）</summary>
    void ShowStopTimerPrompt()
    {
        if (host?.Recorder is not { StopCountdown: not null, MeetingId: long id } recorder || PromptContent.StopTimer(host) is not { } content) return;
        Show(content, notify: () => host.Notifier.StopTimerPrompt(id, (int)recorder.StopCountdownSeconds));
    }

    /// <summary>
    /// 錄音島打開時由島顯示（R81.3，取代右下角的小視窗和通知）；關掉時有通知權限就發通知（帶按鈕），
    /// 沒有就用不搶焦點的小視窗（同 Mac）
    /// </summary>
    void Show(PromptContent content, Func<bool> notify)
    {
        if (host is null) return;
        if (island is { Enabled: true })
        {
            prompt?.Close();
            island.ShowPrompt(content);
            return;
        }
        if (notify()) return;
        prompt?.Close();
        var window = new MeetingPromptWindow(content);
        window.Closed += (_, _) => { if (prompt == window) prompt = null; };
        prompt = window;
        window.Show();
    }

    void ClosePrompts(Func<MeetingDetector.Prompt?, bool> which)
    {
        if (which(island?.Prompt?.Prompt)) island!.ClosePrompt();
        if (which(prompt?.Prompt)) prompt!.Close();
    }

    ContentDialog? askDialog;

#if DEBUG
    /// <summary>
    /// shiyinctl updateprompt：直接跳出更新詢問（開發版沒有更新器、也沒有真的新版；驗證它會排在開著的對話框後面）。
    /// 按「下載並更新」什麼都不做
    /// </summary>
    internal Task DebugAskToUpdate(string version, string? notes) => AskToUpdate(version, notes, forDebug: true);
#endif

    async Task AskToUpdate(string version, string? notes, bool forDebug = false)
    {
        if (main?.XamlRoot is null || host is null || askDialog is not null) return;
        var updater = host.Updater;
        if (updater is null && !forDebug) return;
        // 更新內容只列前幾項（R10.6、M§12）：tag 的說明中英各一段、每段好幾條，整段放進對話框太長
        var (items, more) = ReleaseNotes.Brief(notes ?? "", L.English);
        // 簡體介面：說明只有繁體、英文兩段，中文那段執行時轉（M§48.3）
        var brief = string.Join("\n", items.Select(i => "• " + (L.English ? i : L.Ui(i))).Concat(more > 0 ? [L.F("……還有 %lld 項，完整說明在官網。", more)] : []));
        var text = string.Join("\n\n", new[] { brief, L.F("目前是 %@。更新時拾音會結束並重新打開，會議資料都會保留。", host.Version) }.Where(t => t.Length > 0));
        var dialog = new ContentDialog
        {
            XamlRoot = main.XamlRoot, Title = Ui.DialogTitle(L.F("拾音 %@ 可以更新了", version)), Content = Ui.Text(text), PrimaryButtonText = L.T("下載並更新"), CloseButtonText = L.T("稍後"),
        };
        askDialog = dialog;
        // 匿名統計（R149、M§125.2）：跳出詢問、沒按「下載並更新」各記一次
        host.Usage.UpdateEvent("prompted");
        ContentDialogResult result;
        // 走同一個閘門（同時只能開一個 ContentDialog）：主視窗有別的對話框開著時排在它後面。直接 ShowAsync 會丟例外，
        // askDialog 沒清掉，這次執行之後就再也不會詢問更新
        try { result = await Dialogs.Show(dialog); }
        catch (Exception e) { Log.Error($"update dialog failed: {e.GetType().Name}"); return; }
        finally { askDialog = null; }
        // 設定頁開始下載時這裡的詢問被收起來（不是按了「稍後」）
        if (result != ContentDialogResult.Primary && updater?.Current is not (Updater.State.Downloading or Updater.State.Installing))
            host.Usage.UpdateEvent("later");
        if (result != ContentDialogResult.Primary || updater is null) return;
        main.ShowNotice(L.T("正在下載更新，完成後拾音會自動重新打開"));
        if (await updater.Install(version) is { } reason) main.ShowError(L.F("更新失敗：%@", reason));
    }

    /// <summary>背景下載好了（R169.2、M§142.3）：「重新開啟並更新」或「稍後」（結束拾音時自動套用）</summary>
    async Task AskToRestart(string version, string? notes)
    {
        if (host?.Updater is not { } updater) return;
        // 主視窗還沒準備好、收在系統匣（關掉只是藏起來，XamlRoot 還在，對話框會開在看不到的視窗上，打開時已經在會議中也照樣蓋著，
        // 第十八次 code review）、別的更新詢問開著：等主視窗打開時再問（ShowMain，那時再看忙不忙），不然這次執行就不會再問
        if (main?.XamlRoot is null || !main.AppWindow.IsVisible || askDialog is not null) { pendingRestartOffer = (version, notes); return; }
        pendingRestartOffer = null;
        // 主視窗收著的期間開始了錄音、轉錄（打開時才問到這裡）：會議中不問，等結束（R169.2）
        if (updater.HoldReadyPrompt) { updater.OfferWhenIdle(version); return; }
        var (items, more) = ReleaseNotes.Brief(notes ?? "", L.English);
        var brief = string.Join("\n", items.Select(i => "• " + (L.English ? i : L.Ui(i))).Concat(more > 0 ? [L.F("……還有 %lld 項，完整說明在官網。", more)] : []));
        var text = string.Join("\n\n", new[] { brief, L.T("現在重新開啟就會換成新版，會議資料都會保留。也可以先繼續用，下次結束拾音時會自動更新。") }.Where(t => t.Length > 0));
        var dialog = new ContentDialog
        {
            XamlRoot = main.XamlRoot, Title = Ui.DialogTitle(L.F("拾音 %@ 準備好了", version)), Content = Ui.Text(text),
            PrimaryButtonText = L.T("重新開啟並更新"), CloseButtonText = L.T("稍後"),
        };
        askDialog = dialog;
        ContentDialogResult result;
        try { result = await Dialogs.Show(dialog); }
        catch (Exception e)
        {
            // 問不成：留著，下次打開主視窗再問
            Log.Error($"update dialog failed: {e.GetType().Name}");
            pendingRestartOffer = (version, notes);
            return;
        }
        finally { askDialog = null; }
        if (result != ContentDialogResult.Primary) { updater.Later(); return; }
        await RestartForUpdate();
    }

    /// <summary>「重新開啟並更新」（主視窗的詢問、設定頁）：錄音、工作中不重開，提示原因</summary>
    internal async Task RestartForUpdate()
    {
        if (host?.Updater is not { } updater) return;
        if (await updater.RestartNow() is { } notice) main?.ShowNotice(notice);
    }

    // MARK: 系統匣（R27 R1.7、R11.1）

    void BuildTray()
    {
        if (host is null) return;
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Shiyin.ico");
        tray = new WinUIEx.TrayIcon(1, icon, L.T("拾音"));
        tray.IsVisible = true;
        tray.Selected += (_, _) => ShowMain();
        tray.ContextMenu += (_, e) => e.Flyout = TrayMenu();
        host.Recorder.Changed += () => host.Post(UpdateTray);
        host.Recorder.HintAppeared += hint => host.Post(() => HintAppeared(hint));
        // 藍牙耳機的提醒（R58.3）：同收音提醒，拾音不在前景才送通知（每場最多一次由 Recorder 管）
        host.Recorder.MicHintAppeared += hint => host.Post(() =>
        {
            if (host.Recorder.MeetingId is not long id || (main is { IsForeground: true } && main.AppWindow.IsVisible) || IslandShowsAlerts) return;
            host.Notifier.MicHint(hint, id);
        });
        // 忘了停止錄音（R48.1、R48.2）：提醒一出現就送通知（人多半不在電腦前）；自動停止了也通知（錄音已經停了，島打開時也送）
        host.Recorder.IdlePromptAppeared += () => host.Post(() => { if (host.Recorder.MeetingId is long id && !IslandShowsAlerts) host.Notifier.IdlePrompt(id); });
        host.Controller.IdleStopped += (id, title) => host.Post(() => host.Notifier.IdleStopped(id, title));
        host.Controller.TimerStopped += (id, title) => host.Post(() => host.Notifier.TimerStopped(id, title));
        // 定時停止的時間到了、開始倒數（R110.3）；倒數沒了（繼續錄、改了定時、錄音停了）右下角的小視窗跟著收起（島自己收）
        host.Recorder.StopTimerDue += () => host.Post(ShowStopTimerPrompt);
        host.Recorder.Changed += () => host.Post(() => { if (prompt is { Prompt: null } && host.Recorder.StopCountdown is null) prompt.Close(); });
    }

    void UpdateTray()
    {
        if (tray is null || host is null) return;
        var recorder = host.Recorder;
        // 收音提醒還在時系統匣的提示文字跟著變（R42.2；錄音中圖示照舊，只改提示文字）
        tray.Tooltip = recorder.IsRecording
            ? recorder.IdlePrompt ? L.F("拾音：錄音中 %@，%@", TimeFormat.String(recorder.ElapsedSeconds), L.T("好像沒人在說話了"))
            : recorder.Hint is not null || recorder.MicHint is not null ? L.F("拾音：錄音中 %@，%@", TimeFormat.String(recorder.ElapsedSeconds), L.T("收音提醒"))
            : recorder.MicPaused ? L.F("拾音：錄音中 %@，%@", TimeFormat.String(recorder.ElapsedSeconds), L.T("麥克風已暫停"))
            : L.F("拾音：錄音中 %@", TimeFormat.String(recorder.ElapsedSeconds))
            : host.Runner.IsBusy ? L.T("拾音：處理中") : L.T("拾音");
        // 麥克風暫停中（R116.6、design-windows §11.70）：圖示換成斜線的麥克風，在別的 app 裡也看得到
        var micPaused = recorder.IsRecording && recorder.MicPaused;
        if (micPaused == trayMicPaused) return;
        trayMicPaused = micPaused;
        tray.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", micPaused ? "MicPaused.ico" : "Shiyin.ico"));
    }

    /// <summary>錄音島打開時，錄音中的提醒在島上，不另外送通知（R81.4、M§57.2）：島在全螢幕、分享畫面時都看得到，兩邊都跳很吵</summary>
    bool IslandShowsAlerts => island is { Enabled: true };

    /// <summary>收音提醒第一次出現（R42.3、M§31.5）：拾音的視窗不是前景時送通知，點了打開那場會議；每場每種一次由 Recorder 管</summary>
    void HintAppeared(Recorder.LevelHint hint)
    {
        if (host is null || host.Recorder.MeetingId is not long id) return;
        if ((main is { IsForeground: true } && main.AppWindow.IsVisible) || IslandShowsAlerts) return;
        host.Notifier.LevelHint(host.Recorder.HintText(hint), id);
    }

    MenuFlyout TrayMenu()
    {
        var menu = new MenuFlyout();
        var recorder = host!.Recorder;
        if (recorder.IsRecording)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = (recorder.IsPaused ? L.T("已暫停") : L.T("錄音中")) + " " + TimeFormat.String(recorder.ElapsedSeconds), IsEnabled = false });
            menu.Items.Add(Ui.Item(recorder.IsPaused ? L.T("繼續") : L.T("暫停"), () => { if (recorder.IsPaused) recorder.Resume(); else recorder.Pause(); }));
            // 單獨暫停麥克風（R116、M§90）
            if (recorder.CanPauseMic)
                menu.Items.Add(Ui.Item(recorder.MicPaused ? L.T("繼續錄麥克風") : L.T("暫停麥克風"), () => recorder.SetMicPaused(!recorder.MicPaused)));
            menu.Items.Add(Ui.Item(L.T("停止"), recorder.Stop));
            // 定時停止（R110、M§84）：設定了時子選單的標題寫幾點停
            var stopTimer = new MenuFlyoutSubItem { Text = recorder.StopAt is DateTime at ? Views.StopTimerMenu.Status(at) : L.T("定時停止") };
            foreach (var item in Views.StopTimerMenu.Items(host, () =>
            {
                ShowMain();
                if (main is not null) _ = Dialogs.PickStopTime(main);
            })) stopTimer.Items.Add(item);
            menu.Items.Add(stopTimer);
            if (recorder.StopCountdown is DateTime countdown)
            {
                // 定時停止的倒數（R110.3）：同錄音畫面
                menu.Items.Add(new MenuFlyoutItem { Text = IslandWindow.StopTimerText(Math.Max(0, (int)Math.Ceiling((countdown - DateTime.Now).TotalSeconds))), IsEnabled = false });
                menu.Items.Add(Ui.Item(L.T("繼續錄"), () => recorder.SetStopTimer(null)));
                menu.Items.Add(Ui.Item(L.T("停止並轉錄"), recorder.Stop));
            }
            // 正在收音的麥克風（R58.2、M§38.3）
            if (recorder.MicDevice is { } device) menu.Items.Add(new MenuFlyoutItem { Text = L.F("麥克風：%@", device.Name), IsEnabled = false });
            if (recorder.IdlePrompt)
            {
                // 忘了停止錄音（R48.1）：同錄音畫面
                menu.Items.Add(new MenuFlyoutItem { Text = L.T("好像沒人在說話了，要停止錄音嗎？"), IsEnabled = false });
                menu.Items.Add(Ui.Item(L.T("繼續錄"), recorder.ContinueAfterIdle));
                menu.Items.Add(Ui.Item(L.T("停止錄音"), recorder.Stop));
            }
            if (recorder.Hint is { } hint)
            {
                // 收音提醒（R42.2）：跟錄音畫面同一句，「知道了」這場不再提示
                menu.Items.Add(new MenuFlyoutItem { Text = recorder.HintText(hint), IsEnabled = false });
                menu.Items.Add(Ui.Item(L.T("知道了"), recorder.DismissLevelHint));
            }
            if (recorder.MicHint is { } micHint)
            {
                // 藍牙耳機的提醒（R58.3）：同錄音畫面
                menu.Items.Add(new MenuFlyoutItem { Text = micHint.Text, IsEnabled = false });
                if (micHint.BuiltIn is { } builtIn) menu.Items.Add(Ui.Item(L.F("改用 %@", builtIn.Name), () => recorder.SwitchMicrophone(builtIn.Id)));
                menu.Items.Add(Ui.Item(L.T("知道了"), recorder.DismissMicHint));
            }
        }
        else menu.Items.Add(Ui.Item(L.T("開始錄音"), () => host.Controller.StartRecording(main?.State.CurrentFolder)));
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var lane in Enum.GetValues<JobLane>())
            if (host.Runner.Running(lane) is { } running)
            {
                var title = host.Db.Meeting(running.Job.MeetingId)?.DisplayTitle ?? "";
                var stage = running.Job.Kind switch
                {
                    JobKind.Compress => L.T("壓縮錄音"),
                    JobKind.Revise => L.T("依回答修正"),
                    JobKind.Correct => L.T("檢查可能聽錯的字"),
                    JobKind.NameSpeakers => L.T("猜說話者"),
                    // 精簡逐字稿（R96）：同 Mac 的選單列，寫「整理中」
                    JobKind.Summarize or JobKind.Clean => L.T("整理"),
                    _ => running.Stage.Length == 0 ? L.T("轉錄") : running.Stage,
                };
                var progress = running.ShownProgress is double p ? $" {(int)(p * 100)}%" : "";
                menu.Items.Add(new MenuFlyoutItem { Text = L.F("%@中：%@", stage, title) + progress, IsEnabled = false });
            }
        if (!host.Runner.IsBusy) menu.Items.Add(new MenuFlyoutItem { Text = L.T("目前沒有進行中的工作"), IsEnabled = false });
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.Item(L.T("打開拾音"), ShowMain));
        menu.Items.Add(Ui.Item(L.T("使用說明"), ShowGuide));
        menu.Items.Add(Ui.Item(L.T("關於拾音"), ShowAbout));
        menu.Items.Add(Ui.Item(L.T("設定"), () => ShowSettings()));
        menu.Items.Add(Ui.Item(L.T("結束拾音"), () => _ = Quit()));
        return menu;
    }

    /// <summary>拾音要結束了（結束、更新重開、登出、關機）：改到一半的都存起來（R20.6、M§21.15）。存不了不能擋著結束</summary>
    void FlushDrafts()
    {
        main?.FlushDrafts();
        settings?.FlushTemplate();
        if (host is not null) Ui.Guard(host.Ask.Drafts.Flush);
    }

    /// <summary>錄音中、有工作在跑、更新還在下載時先確認（R11.7、R13.4、R10.6）；結束前讓編輯器存草稿（M§21.15）</summary>
    public async Task Quit(bool confirmed = false)
    {
        if (host is null) { Exit(); return; }
        var recording = host.Recorder.IsRecording;
        var busy = host.Runner.IsBusy;
        // 更新下載中（R10.6）：下載好之後的「準備安裝」是更新器自己要結束重開，不問；背景下載的也不問（R169.8，下次打開再下載）
        var updating = host.Updater is { Current: Updater.State.Downloading, DownloadInForeground: true };
        if ((recording || busy || updating) && !confirmed && main?.XamlRoot is not null)
        {
            ShowMain(offerPending: false);
            var info = new List<string>();
            if (recording) info.Add(L.T("錄音會先存好，下次開啟拾音時開始轉錄。"));
            if (busy) info.Add(L.T("進行中的轉錄或整理會中斷，下次開啟時從頭重跑。"));
            if (updating) info.Add(L.T("更新的下載會中斷，之後再按一次「下載並更新」就好。"));
            var title = recording ? L.T("正在錄音，要結束拾音嗎？") : busy ? L.T("還有工作在進行，要結束拾音嗎？") : L.T("更新還在下載，要結束拾音嗎？");
            var dialog = new ContentDialog
            {
                XamlRoot = main.XamlRoot, Title = Ui.DialogTitle(title),
                Content = string.Join("\n", info), PrimaryButtonText = L.T("結束"), CloseButtonText = L.T("取消"),
            };
            // 走同一個閘門：主視窗有別的對話框開著時直接 ShowAsync 會丟例外，從系統匣按「結束拾音」就沒有反應
            try { if (await Dialogs.Show(dialog) != ContentDialogResult.Primary) return; }
            catch (Exception e) { Log.Error($"quit dialog failed: {e.GetType().Name}"); return; }
        }
        FlushDrafts();
        main?.Refresh();
        await Task.Run(host.StopWork);
        // 等工作停下來的時候（最多十幾秒）又打的字
        FlushDrafts();
        await Task.Run(host.Settings.Flush);
        // 背景下載好的新版（R169.3、M§142.6）：交給 Velopack 在結束後套用
        host.Updater?.ApplyOnExit();
        host.Close();
        tray?.Dispose();
        island?.Close();
        Exit();
    }
}

/// <summary>啟動參數的切法（ILaunchActivatedEventArgs.Arguments 是一整串命令列）</summary>
public static class CommandLine
{
    public static List<string> Split(string line)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in line)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) { result.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) result.Add(current.ToString());
        return result;
    }
}
