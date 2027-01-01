using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Shiyin.Data;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Platform;
using Shiyin.Services;
using Shiyin.Services.Capture;
using Shiyin.Speech;
using Shiyin.Transcribe;
using Shiyin.Whisper;

namespace Shiyin.App;

/// <summary>
/// 組裝 app 的服務（同 Mac 的 AppModel.init）：路徑、設定、資料庫、模型、整理工具、轉錄、工作佇列、錄音、偵測會議、快捷鍵、更新。
/// 服務的事件在背景執行緒觸發，這裡統一用 Post 切回 UI 執行緒
/// </summary>
public sealed class AppHost
{
    public static AppHost Current { get; private set; } = null!;

    public ShiyinPaths Paths { get; }
    public AppSettings Settings { get; }
    public AppDatabase Db { get; }
    public HttpClient Http { get; } = new() { Timeout = TimeSpan.FromMinutes(20) };
    /// <summary>企業伺服器專用：不跟著轉址（M§36.2、D126）；下載模型、更新用上面那個（要跟著轉址）</summary>
    public HttpClient EnterpriseHttp { get; } = EnterpriseServer.NoRedirectClient();
    public ModelStore Models { get; }
    public GpuAcceleration Gpu { get; }
    public IKeyStore Keys { get; }
    /// <summary>企業伺服器（M§36、design-windows §12.11）</summary>
    public EnterpriseServer Enterprise { get; }
    public LLMClient Llm { get; }
    public JobRunner Runner { get; }
    /// <summary>「這台電腦轉得比較慢」的推薦（R176）</summary>
    public CloudSpeed CloudSpeed { get; }
    public Recorder Recorder { get; }
    public AppController Controller { get; }
    /// <summary>雲端紀錄的同步（R144、M§117）</summary>
    public CloudRecords Cloud { get; }
    /// <summary>動態（鈴鐺，R146、M§123、design-windows §11.73）：SHIYIN_HOME\activity.json</summary>
    public ActivityLog Activity { get; }
    /// <summary>伺服器的公告（R146.5、M§123.2）</summary>
    public Announcements Announcements { get; }
    public MeetingDetector Detector { get; }
    /// <summary>會議結束時倒數自動停止錄音（R95、design-windows §11.28）</summary>
    public MeetingEndCountdown MeetingEnd { get; }
    /// <summary>偵測到開會、自動開始錄音的倒數（R184、M§153.3）</summary>
    public MeetingStartCountdown MeetingStart { get; }
    public GlobalHotKeys HotKeys { get; }
    public Updater? Updater { get; }
    public VelopackUpdates? Updates { get; }
    public AskService Ask { get; }
    public UsageStats Usage { get; }
    public Player Player { get; } = new();
    public Notifier Notifier { get; }
    public MediaFoundationDecoder Decoder { get; } = new();
    public MediaFoundationCompressor Compressor { get; } = new();
    public string Version { get; } = typeof(AppHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";
    public bool Debug { get; }

    readonly DispatcherQueue dispatcher;

    /// <summary>熱鍵、通知、偵測會議要開主視窗、提醒時呼叫（App 設定）</summary>
    public Action<long?>? ShowMain { get; set; }
    /// <summary>打開「與我分享」的那一場（點了分享的通知，R125.5）</summary>
    public Action<string>? ShowShared { get; set; }
    /// <summary>打開主視窗和動態，展開這一條（點了公告的通知，M§123.2）；null 只打開動態</summary>
    public Action<string?>? ShowActivity { get; set; }
    /// <summary>打開那場會議的逐字稿、從這個秒數開始（本地 MCP 的會議連結，M§44.5）</summary>
    public Action<long, double>? ShowMeetingAt { get; set; }
    public Action<MeetingDetector.Prompt>? ShowMeetingPrompt { get; set; }

    /// <param name="settingsWait">設定檔被別的程式開著時等多久（沒給是 5 秒）</param>
    public AppHost(DispatcherQueue dispatcher, IReadOnlyList<string> args, TimeSpan? settingsWait = null)
    {
        Current = this;
        this.dispatcher = dispatcher;
#if DEBUG
        Debug = true;
#endif
        Paths = ShiyinPaths.FromEnvironment();
        Paths.EnsureDirectories();
        Log.Configure(Paths.Logs);
        UseInterfaceLanguage(null);   // 讀不到設定時的視窗照 Windows 的顯示語言
        Settings = AppSettings.Open(Paths.Settings, AppSettings.ParseOverrides(args), settingsWait);
        WindowCapture.Set(Settings.HideFromScreenSharing);   // 分享畫面時藏起拾音的視窗（R77），之後開的視窗照這個值
        UseInterfaceLanguage(Settings.String(AppSettings.InterfaceLanguageKey));
        // 中文會議用簡體時，新增的預設說話者名稱也是簡體（M§48.2）
        MeetingLanguages.SimplifiedChineseContent = () => Settings.SimplifiedChinese(MeetingLanguage.Zh);
        // 換了介面語言時，開始功能表、桌面的捷徑和檔案類型的名稱跟著換（R27 R12.3）
        if (Shortcuts.IsInstalledApp)
        {
            Shortcuts.Rename(L.T("拾音"));
            FileAssociations.UpdateNames();
        }
        // 遷移在交易裡進行，失敗時原本的資料不會被改到（N3）；App 顯示原因後結束
        Db = new AppDatabase(Paths.Database, Paths.Backups, Paths.Documents);
        // 拿掉定期會議（D177）：migration v14 換成資料夾的定期會議，側欄展開、排序的鍵跟著換（同 Mac 的 replaceSeriesKeys）
        if (Db.MigratedSeries.Count > 0) SidebarCollapse.ReplaceSeriesKeys(Settings, Db.MigratedSeries);
        // 資料夾改用 id（R118、M§92.1）：migration v18 之後側欄展開、排序、收合的鍵從名字換成 id（同 Mac 的 replaceFolderKeys）；
        // 同一次升級跑了 v14 時，上一行換出來的 folder:名稱 也在這裡換掉
        if (Db.MigratedFolders.Count > 0) SidebarCollapse.ReplaceFolderKeys(Settings, Db.MigratedFolders);
        // 模型的下載來源（R157）：每個檔案送出要求前讀設定（--set modelDownloadSource=hf-mirror 只在這次有效）
        Models = new ModelStore(Paths.Models, Http) { Source = () => Settings.ModelDownloadSource };
        // 顯示卡加速：NVIDIA 用官方的 CUDA 版（R27 R4.6）、AMD 用拾音的 Vulkan 版（R4.7）、只有 Intel 時也用 Vulkan 版但先檢查（R4.8），都只有 x64。
        // DEBUG 的 --set debugNvidia=YES、--set debugAmd=YES、--set debugIntel=YES 當作有那張顯示卡（虛擬機測自動下載）
        var nvidia = SystemInfo.HasNvidiaGpu() || (Debug && Settings.Flag("debugNvidia", false));
        var amd = SystemInfo.HasAmdGpu() || (Debug && Settings.Flag("debugAmd", false));
        var intel = SystemInfo.HasIntelGpu() || (Debug && Settings.Flag("debugIntel", false));
        var x64 = RuntimeInformation.ProcessArchitecture == Architecture.X64;
        Gpu = new GpuAcceleration(Models, Settings, GpuAcceleration.PackFor(x64, nvidia, amd, intel), AppContext.BaseDirectory,
            checkFirst: GpuAcceleration.NeedsCheck(x64, nvidia, amd, intel));
        // DEBUG 預設不讀真的認證管理員（同 Mac 3.4.1）：key 只放記憶體，要測時加 --set debugRealKeychain=YES
        Keys = Debug && !Settings.Flag("debugRealKeychain", false) ? new MemoryKeyStore() : new CredentialStore();
#if DEBUG
        // 拷貝不寫剪貼簿，存在記憶體給控制通道的 askcopy（M§136.7）
        Views.AskCards.CaptureClipboard = Settings.Flag("debugCaptureClipboard", false);
#endif
        var children = new ChildProcesses();
        var runner = new ProcessRunner { OnStarted = children.Add };
        Processes = runner;
        // 找 claude、codex、agy、grok：DEBUG 加 --set debugNoCli=YES 當成沒有安裝（M§19.6）；
        // debugOnlyDesktopCli、debugCodexApp、debugClaudeDesktop 測桌面版（R55、R56，M§37.4）
        Locator = new WindowsToolLocator
        {
            SkipInstalled = Debug && Settings.Flag("debugOnlyDesktopCli", false),
            CodexAppOverride = Debug ? Settings.String("debugCodexApp") : null,
            ClaudeDesktopOverride = Debug ? Settings.String("debugClaudeDesktop")?.ToLowerInvariant() switch { "yes" => true, "no" => false, _ => null } : null,
        };
        Tools = Debug && Settings.Flag("debugNoCli", false) ? new NoCliTools(Locator) : Locator;
        DesktopApps.CodexAppName = () => Tools.Find("codex")?.DesktopApp;
        DesktopApps.HasClaude = Locator.HasClaudeDesktop;
        // 企業伺服器：refresh token 跟 API key 存在同一個地方（認證管理員；DEBUG 只放記憶體）；DEBUG 可以連本機的 http
        Enterprise = new EnterpriseServer(Settings, EnterpriseHttp, new KeySecrets(Keys), Version, Environment.MachineName)
        {
            AllowLocalHttp = Debug,
            // DEBUG 的 --set debugEnterpriseUnreachable=YES：假裝登入了一台連不上的伺服器，只在記憶體（R93、design-windows §11.26）
            DebugUnreachable = Debug && Settings.Flag("debugEnterpriseUnreachable", false),
            // 公司詞彙表（R53）存在 SHIYIN_HOME
            Glossary = new CompanyGlossary(Path.Combine(Paths.Home, "enterprise-glossary.json")),
            // 換 token 時帶的這台電腦的代號（M§36.2、D272）：電腦改名稱也還是同一台
            DeviceSeed = MachineSeed(),
            // 公司的 logo（R142.1）快取在 SHIYIN_HOME/cache
            LogoDirectory = Path.Combine(Paths.Home, "cache"),
            // DEBUG 的 --set cloudServerURL=<網址>：打開拾音雲端、接本機的假伺服器（M§109.6、design-windows §11.67）
            CloudDebugUrl = Debug && Settings.String(CloudService.DebugUrlKey) is { Length: > 0 } cloudUrl ? EnterpriseServer.Normalized(cloudUrl, allowLocalHttp: true) : null,
        };
        // 錯誤訊息、整理工具的名稱照登入的是哪一種寫（R136.9）
        ServerNames.IsCloud = () => Enterprise.IsCloud;
        // DEBUG 的 --set debugToday=2026-11-29：固定提問的「今天」（驗證日期範圍，M§111，同 Mac 的 -debugToday）
        if (Debug && Settings.String("debugToday") is { } fixedToday && DateText.Date(fixedToday) is not null) AskPrompt.Today = () => fixedToday;
        Llm = new LLMClient(Keys, Tools, runner, Http) { CompatibleBaseUrl = () => Settings.CompatibleBaseUrl, Enterprise = Enterprise };
        // API 伺服器忙時的重試寫進 log（R150，只有狀態碼、第幾次、等幾秒）
        ApiRequest.LogInfo = Log.Info;
        Settings.EnterpriseSignedIn = () => Enterprise.IsSignedIn;
        Settings.EnterpriseHasModels = () => Enterprise.Account?.Llm == true;
        // 沒選過整理工具時用找得到的 CLI（R35.1）：要掃過 PATH 的每個資料夾，快取 30 秒
        Settings.DetectCli = CachedCliDetector(Tools);
        // 整理工具準備好了沒（R45.1、M§34.1）：有沒有 CLI（快取 30 秒）、有沒有 key（只看有沒有）、登入狀態的快取
        Settings.HasTool = HasTool;
        Settings.HasKey = account => Keys.Exists(account);
        Settings.CliLoggedIn = CliLogin.Cached;
        // 匿名使用統計（design-windows §12.10）：正式版用打包時寫進 app 的網址；DEBUG 不讀，只用控制通道的 usageurl
        Usage = new UsageStats(Paths.Usage, Settings, Http,
            () => new UsageStats.AppInfo(Version, SystemInfo.UsageOs(), SystemInfo.CpuName(), MeetingLanguages.InterfaceCode))
        {
            Url = Debug ? null : BuiltUsageUrl, AlwaysOffered = Debug,
        };
        var engines = new SpeechEngines(Models, () => Gpu.QwenRuntime, Gpu);
        var power = new PowerRequests();
        // 企業伺服器連不上多久自動改本機（R93）：DEBUG 用 --set serverAutoLocalSeconds=20 縮短
        var autoLocal = Debug && double.TryParse(Settings.String("serverAutoLocalSeconds"), NumberStyles.Float, CultureInfo.InvariantCulture, out var autoLocalSeconds) && autoLocalSeconds > 0
            ? TimeSpan.FromSeconds(autoLocalSeconds) : ServerTranscriber.DefaultAutoLocalAfter;
        Runner = new JobRunner(Db, Settings, Paths, Models, Llm, Decoder, engines, Compressor, power)
        {
            Usage = Usage, Enterprise = Enterprise, ServerAutoLocalAfter = autoLocal, Http = Http, DetectLanguage = DetectLanguage,
            Acceleration = Gpu.AccelerationOf,
        };
        // 轉得慢時推薦用拾音雲端轉錄（R176）；DEBUG 用 --set cloudSpeedMinutes=1 把 15 分鐘的門檻改短
        CloudSpeed = new CloudSpeed(Settings, Enterprise, Runner, Usage)
        {
            Threshold = Debug && double.TryParse(Settings.String("cloudSpeedMinutes"), NumberStyles.Float, CultureInfo.InvariantCulture, out var slow) && slow > 0
                ? TimeSpan.FromMinutes(slow) : CloudSpeedOffer.DefaultThreshold,
        };
        Recorder = new Recorder(Settings, Paths, power, new Recorder.Hooks(MakeSources, MakeLive, DetectLanguage, Shell.AvailableBytes, MicrophoneList, DefaultMicrophone, PlayingApps));
        // 忘了停止錄音（M§35.2）：DEBUG 用 --set idleRemindSeconds=60 --set idleStopSeconds=180 縮短
        if (Debug)
        {
            if (double.TryParse(Settings.String("idleRemindSeconds"), System.Globalization.CultureInfo.InvariantCulture, out var remind) && remind > 0) Recorder.IdleRemindSeconds = remind;
            if (double.TryParse(Settings.String("idleStopSeconds"), System.Globalization.CultureInfo.InvariantCulture, out var stop) && stop > 0) Recorder.IdleStopSeconds = stop;
            // 定時停止的倒數（R110.3）：--set stopTimerCountdownSeconds=8（同 Mac 的 -stopTimerCountdownSeconds）
            if (double.TryParse(Settings.String("stopTimerCountdownSeconds"), System.Globalization.CultureInfo.InvariantCulture, out var stopCountdown) && stopCountdown > 0)
                Recorder.StopCountdownSeconds = stopCountdown;
        }
        // 動態（R146、D234）：存在 SHIYIN_HOME，不進資料庫
        Activity = new ActivityLog(Path.Combine(Paths.Home, "activity.json"));
        Announcements = new Announcements(Enterprise, Activity);
        Detector = new MeetingDetector(new WindowsMicrophoneUsage(), Settings) { IsRecording = () => Recorder.IsRecording };
        Controller = new AppController(Db, Settings, Paths, Models, Runner, Recorder, Decoder, new ExportPlatform(this), Version)
        {
            Usage = Usage, Ocr = new WindowsOcr(), AudioEditor = new MediaFoundationAudioEditor(), Enterprise = Enterprise, Activity = Activity, Detector = Detector,
        };
        Cloud = new CloudRecords(Controller, Enterprise, Compressor);
        // 會議結束的倒數（R95）：時間到時停止錄音，通知「會議結束，已自動停止錄音」（內文是會議標題，停止前先拿）
        MeetingEnd = new MeetingEndCountdown(() => Recorder.IsRecording ? Recorder.MeetingId : null, () => Detector.MeetingAppActive, id =>
        {
            var title = Db.Meeting(id)?.DisplayTitle ?? "";
            // 動態的「錄音完成」寫原因（M§123.1）
            Controller.MeetingEndStopped = id;
            Recorder.Stop();
            Post(() => Notifier.MeetingEndStopped(id, title));
        });
        MeetingEnd.Allowed = () => Settings.AutoStopOnMeetingEnd && Detector.Setting != MeetingDetector.Mode.Off;
        MeetingStart = new MeetingStartCountdown(Detector, () => Recorder.IsRecording, app => Post(() => Controller.StartRecording(null, app.Id, automatic: true)));
        // DEBUG 用 --set meetingEndCountdownSeconds=8、meetingStartCountdownSeconds=20 改（同 Mac 的 -meetingEndCountdownSeconds、-meetingStartCountdownSeconds）
        int Countdown(string key, int seconds) => Debug && int.TryParse(Settings.String(key), out var changed) && changed > 0 ? changed : seconds;
        MeetingEnd.Seconds = Countdown("meetingEndCountdownSeconds", MeetingEnd.Seconds);
        MeetingStart.Seconds = Countdown("meetingStartCountdownSeconds", MeetingStart.Seconds);
        HotKeys = new GlobalHotKeys();
        Ask = new AskService(Db, Settings, Llm) { Usage = Usage };
        Notifier = new Notifier(this);
        string? updateSource = null;
        var updateKey = UpdateKey.Public;
#if UPDATE_TEST
        // 測試更新的建置（pack.ps1 -UpdateTest，design-windows §14.2）：更新來源和公鑰從環境變數讀，正式版不會編進來
        updateSource = Environment.GetEnvironmentVariable("SHIYIN_UPDATE_SOURCE");
        updateKey = Environment.GetEnvironmentVariable("SHIYIN_UPDATE_PUBLIC_KEY") ?? updateKey;
#endif
        if (!Debug && updateKey.Length > 0)
        {
            Updates = new VelopackUpdates(Http, updateSource);
            Updater = new Updater(Updates, updateKey, Settings, () => Recorder.IsRecording || Runner.IsBusy, Usage.UpdateEvent, () => Recorder.IsRecording);
        }
    }

    /// <summary>
    /// 這台電腦不會變的值（換 token 時帶的代號由它算，M§36.2、D272）：Windows 的 MachineGuid（重灌才會變）；
    /// 讀不到（不該發生）時用存在設定裡的隨機值
    /// </summary>
    string MachineSeed()
    {
        try
        {
            using var key = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            if (key?.GetValue("MachineGuid") is string guid && guid.Length > 0) return guid;
        }
        catch (Exception e) { Log.Error($"machine guid not readable: {e.GetType().Name}"); }
        if (Settings.String("deviceKeySeed") is { Length: > 0 } saved) return saved;   // l10n-skip
        var seed = Guid.NewGuid().ToString();
        Settings.Set("deviceKeySeed", seed);   // l10n-skip
        return seed;
    }

    /// <summary>
    /// 瀏覽器登入完回到拾音（shiyin://auth?code=…&amp;state=…，design-windows §12.11）：換 token；登入公司後預設轉錄、整理都用企業伺服器（R49.3），
    /// 設定頁可以再取消；登入雲端時轉錄留在這台電腦、整理不動（R136.6）。state 對不上（網頁裡的連結、舊的登入、按了取消）就忽略
    /// </summary>
    public async Task CompleteEnterpriseSignIn(string url)
    {
        var cloud = Enterprise.PendingIsCloud;
        try
        {
            await Enterprise.CompleteSignIn(new Uri(url));
            ApplyEnterpriseDefaults();
            Post(() => App.Current.EnterpriseSignedIn(null));
        }
        catch (EnterpriseException e) when (e.Kind == EnterpriseFailure.Cancelled) { Log.Info("enterprise callback ignored"); }
        catch (Exception e) when (e is EnterpriseException or UriFormatException)
        {
            // 電腦數超過方案：那一列多「管理已登入的電腦…」
            Post(() => App.Current.EnterpriseSignedIn(e.Message, (e as EnterpriseException)?.Quota?.DevicesPage));
        }
        catch (Exception e)
        {
            // 伺服器的回應再怎麼怪都不能讓登入默默失敗：log 只寫型別，畫面說不是拾音的伺服器
            Log.Error($"enterprise sign-in failed: {e.GetType().Name}");
            Post(() => App.Current.EnterpriseSignedIn(EnterpriseException.Of(EnterpriseFailure.NotShiyin, cloud: cloud).Message));
        }
    }

    /// <summary>登入之後：公司預設轉錄、整理都用企業伺服器（R49.3），設定頁可以再取消；雲端讓使用者自己選（R136.6，ServerUse.AfterSignIn）</summary>
    public void ApplyEnterpriseDefaults()
    {
        ServerUse.AfterSignIn(Settings, Enterprise);
        Runner.Wake();
    }

    /// <summary>EnterpriseServer 存 refresh token 的地方：跟 API key 一樣（SummarizerSetup.SaveKey 的規則）</summary>
    sealed class KeySecrets(IKeyStore keys) : ISecretStore
    {
        public string? Read(string account) => keys.Read(account);
        public void Save(string account, string value)
        {
            if (keys is CredentialStore store) store.Save(account, value);
            else if (keys is MemoryKeyStore memory) memory.Keys[account] = value;
        }
        public void Delete(string account)
        {
            if (keys is CredentialStore store) store.Delete(account);
            else if (keys is MemoryKeyStore memory) memory.Keys.Remove(account);
        }
    }

    /// <summary>打包時寫進 app 的統計網址（pack.ps1 的 SHIYIN_USAGE_URL → AssemblyMetadata）；沒有就是不送統計的版本</summary>
    static string? BuiltUsageUrl => typeof(AppHost).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "ShiyinUsageURL")?.Value;

    /// <summary>介面語言（design-windows §11.4、§11.15、D57）：設定的 zh、zh-Hans、en，沒設定時跟著 Windows 的顯示語言（InterfaceLanguages，shiyin-mcp.exe 共用）</summary>
    public static string InterfaceLanguage(string? setting) => InterfaceLanguages.Resolve(setting);

    /// <summary>Velopack 的安裝、更新 hook 用（這時還沒有 AppHost）：照設定的介面語言，捷徑、檔案類型的名稱才會對</summary>
    public static void UseSavedInterfaceLanguage()
    {
        try { UseInterfaceLanguage(AppSettings.Load(ShiyinPaths.FromEnvironment().Settings).String(AppSettings.InterfaceLanguageKey)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    /// <summary>翻譯表嵌在 Shiyin.App（Localizable.xcstrings、Windows.xcstrings）</summary>
    static void UseInterfaceLanguage(string? setting) => InterfaceLanguages.Use(setting, typeof(AppHost).Assembly);

    /// <summary>切回 UI 執行緒（服務的事件都在背景執行緒）</summary>
    /// <summary>
    /// 丟到 UI 執行緒。DispatcherQueue 的回呼丟出例外時 WinUI 不會走 UnhandledException，直接結束程式（CoreMessagingXP 0xc000027b，
    /// 2026-10-21 在虛擬機錄音時看到）：錄音中的 app 不能因為畫面更新的一個錯誤就消失，接住、寫進 log
    /// </summary>
    public void Post(Action action) => dispatcher.TryEnqueue(() =>
    {
        // 結束中：服務一個一個關掉了，畫面不再跟著更新（不然會用到關掉的播放器、資料庫）
        if (shuttingDown) return;
        using var held = FullCollections.Hold();
        try { action(); }
        catch (Exception e) { Log.Error($"ui callback failed: {e.GetType().Name} 0x{e.HResult:X8}"); }
    });

    /// <summary>在 UI 執行緒做完才回來（已經在 UI 執行緒就直接做）；排不進去、失敗都不丟例外</summary>
    public Task OnUI(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Run()
        {
            using (FullCollections.Hold())
            {
                try { action(); }
                catch (Exception e) { Log.Error($"ui callback failed: {e.GetType().Name} 0x{e.HResult:X8}"); }
            }
            done.TrySetResult();
        }
        if (dispatcher.HasThreadAccess) Run();
        else if (!dispatcher.TryEnqueue(Run)) done.TrySetResult();
        return done.Task;
    }

    volatile bool shuttingDown;
    /// <summary>AI 工具改了資料庫的具名事件（留著，app 結束時才放掉）</summary>
    EventWaitHandle? mcpChanged;

    /// <summary>照公司伺服器的規定清掉舊的錄音、會議（拾音雲端、沒登入時不做）</summary>
    public CompanyPolicy.RetentionResult? ApplyDeviceRetention(DateTimeOffset? now = null) =>
        Controller.ApplyDeviceRetention(Enterprise.Account is { Cloud: false } account ? account.Retention : null, now ?? DateTimeOffset.Now);

    public void Start()
    {
        // 在任何轉錄之前（Controller.Start 會接著做當掉前沒做完的工作）：決定 whisper 從哪裡載入
        Gpu.RestartNeeded += () => Post(() => Notifier.Notice(Gpu.Kind == GpuAcceleration.Pack.Cuda
            ? L.T("NVIDIA 顯示卡加速下載好了，重新開啟拾音後，轉錄就會用顯示卡")
            : Gpu.CheckFirst
                ? L.T("Intel 顯示卡加速下載好了，重新開啟拾音後，下一次轉錄會先檢查顯示卡是不是比較快，是的話就改用顯示卡")
                : L.T("AMD 顯示卡加速下載好了，重新開啟拾音後，轉錄就會用顯示卡")));
        Gpu.Start();
        // Intel 還沒檢查：先在這裡載入一次 Vulkan 版，載入時當掉下次就改用 CPU（R4.8）
        Gpu.ProbeFirstLoad(() => WhisperEngine.GpuDevice);
        Controller.Start();
        Cloud.Start();
        // AI 工具（本地 MCP）改了資料庫（M§133.4、design-windows §11.80）：shiyin-mcp.exe 寫完叫醒這個事件，回 UI 執行緒重新載入
        mcpChanged = Shiyin.Services.Mcp.McpChangeNotice.Observe(Paths.Home, () => Post(Controller.ExternalChange));
        Detector.Prompted += p => Post(() => ShowMeetingPrompt?.Invoke(p));
        // 自動開始的那場不到 1 分鐘（R184.4）：先停掉，同一次的「會議好像結束了」排在後面、看到沒在錄就不顯示
        Detector.Brief += _ => Post(Controller.DiscardBrief);
        // 開始不了（R184.2）：錯誤的對話框在主視窗上，人在會議裡看不到
        Controller.StartFailed += app => Post(() => ShowMeetingPrompt?.Invoke(new MeetingDetector.Prompt.StartFailed(app)));
        // 自己開始錄了：自動開始的倒數不用了
        Recorder.Started += MeetingStart.Cancel;
        Detector.Start();
        HotKeys.Pressed += key => Post(() =>
        {
            switch (key)
            {
                case HotKey.Record: Controller.ToggleRecording(null); break;
                case HotKey.Bookmark:
                    if (Controller.BookmarkRecording()) Notifier.Notice(L.F("已標記 %@ 為重點", TimeFormat.String(Recorder.Elapsed)));
                    break;
                // 暫停或繼續錄麥克風（R116.6、design-windows §11.70）：系統匣看得到暫停中；只有一個音源時不暫停。
                // 不出聲：電腦聲音錄的是整個輸出裝置，提示音會被錄進去（GitHub #47、M D243）
                case HotKey.Mic when Recorder.IsRecording && Recorder.CanPauseMic: Recorder.SetMicPaused(!Recorder.MicPaused); break;
            }
        });
        Recorder.Started += () => Post(() =>
        {
            ApplyHotKeys();
            // 一開始先暫停麥克風（R116.8）：提示一次，怕忘了打開
            if (Recorder.MicPaused)
                Notifier.Notice(Settings.MicHotKey ? L.T("麥克風先暫停了：要說話時按麥克風圖示或 Ctrl+Alt+Shift+M 繼續錄") : L.T("麥克風先暫停了：要說話時按麥克風圖示繼續錄"));
        });
        Recorder.Finished += _ => Post(ApplyHotKeys);
        ApplyHotKeys();
        Runner.Finished += (job, error) => Post(() => Notifier.JobFinished(job, error));
        // 企業伺服器連不上太久，自動改在這台電腦轉錄了（R93）
        Runner.ServerFallback += id => Post(() => Notifier.ServerFallback(id));
        // 帳號變了（公司關掉伺服器轉錄時轉錄改回本機，R50.9）：等著的工作照新的設定接著做、該下載的模型開始下載
        Enterprise.Changed += () => Runner.Wake();
        // 登入、登出、換帳號、公司打開或關掉雲端紀錄（R144）：狀態重算，打開著就馬上同步
        Enterprise.Changed += () => Cloud.AccountChanged();
        // 登入、登出、換帳號：與我分享換成新帳號的（M§99.4）
        Enterprise.Changed += () => Post(Controller.SharedAccountChanged);
        // 有人分享了會議、分享者更新過（R125.5）
        Controller.SharedMeetingArrived += item => Post(() => Notifier.SharedMeeting(item));
        // 共用資料夾被移除、停止共用（R151、M§126.2）：app 裡的提示和系統通知各一次
        Cloud.SharedFolderStopped += name => Post(() =>
        {
            Notifier.Notice(L.F("「%@」已經停止共用，你放的會議留在這台電腦的同名資料夾", name));
            Notifier.SharedFolderStopped(name);
        });
        // 伺服器的公告（R146.5、M§123.2）：登入、登出、換伺服器時馬上拿，原本那台的拿掉；新的跳 toast
        Enterprise.Changed += () => Announcements.AccountChanged();
        Announcements.Arrived += item => Post(() => Notifier.Announcement(item));
        // claude、codex、agy、grok 的登入狀態（M§34.1）：沒登入時不自動整理
        Post(() => _ = CliLogin.RefreshIfStale());
        // 企業伺服器：公司在後台加了模型、改了設定，不用重新登入（R51.5）
        _ = Enterprise.RefreshInfo();
        // 公司規定的資料保留（R142.2、M§114.3）：10 秒後、之後每 6 小時
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            while (true)
            {
                Post(() =>
                {
                    ApplyDeviceRetention();
                    // 本機只留最近的錄音（R152、M§127）：同一個計時
                    _ = Controller.OffloadLocalAudio();
                });
                await Task.Delay(TimeSpan.FromHours(6));
            }
        });
        if (Updater is not null) _ = Updater.RunAutomaticChecks(CancellationToken.None);
        // 匿名統計記那一天最後的整理工具和帳號（R168.1、M§139.1）：設定、key、登入狀態、暫停變了就重算，跟今天存著的一樣不寫檔。
        // 設定的 Changed 什麼鍵都會來（視窗位置也是），0.3 秒內接著來的合成一次（同 Mac 的 settingsChanged）
        var stateTimer = usageStateTimer = new System.Threading.Timer(_ => ReportUsageState());
        Settings.Changed += _ => stateTimer.Change(300, Timeout.Infinite);
        Settings.SummarizerChanged += () => stateTimer.Change(300, Timeout.Infinite);
        Enterprise.Changed += () => stateTimer.Change(300, Timeout.Infinite);
        ReportUsageState();
        // 打開 app 就建立今天的空白匯總（沒有用量的日子也算活躍，M§30.3），60 秒後開始送
        Usage.Touch();
        _ = Usage.RunAutomaticSends(CancellationToken.None);
    }

    /// <summary>合成設定變了的重算（留著參照，不讓計時器被回收）</summary>
    System.Threading.Timer? usageStateTimer;

    /// <summary>在計時器的執行緒上跑：例外不能跑出去（會結束 app），統計失敗不影響其他功能（R40.5）</summary>
    void ReportUsageState()
    {
        try { Usage.SetState(UsageStats.StateOf(Settings.SummarizerProblem, Usage.ProviderKind(Settings.Provider), Enterprise.Kind)); }
        catch (Exception e) { Log.Error($"usage state failed: {e.GetType().Name}"); }
    }

    /// <summary>找工具的本體：桌面版的快取、有沒有 Claude 桌面版（R55、R56）</summary>
    public WindowsToolLocator Locator { get; }
    /// <summary>執行 claude、codex、agy、grok 等外部程式（子程序放進 Job Object）</summary>
    public ProcessRunner Processes { get; }

    /// <summary>找 claude、codex、agy、grok（設定頁、引導、整理工具共用；DEBUG 的 debugNoCli 會換掉）</summary>
    public IToolLocator Tools { get; }

    /// <summary>找這台電腦上的 CLI，先 claude、再 codex、最後 agy（R35.1、R121.3）；30 秒內不重找</summary>
    static Func<LLMProvider?> CachedCliDetector(IToolLocator tools)
    {
        var gate = new object();
        LLMProvider? found = null;
        var checkedAt = DateTime.MinValue;
        return () =>
        {
            lock (gate)
            {
                if (DateTime.UtcNow - checkedAt > TimeSpan.FromSeconds(30))
                {
                    found = Detect(tools);
                    checkedAt = DateTime.UtcNow;
                }
                return found;
            }
        };
    }

    /// <summary>找得到的第一個 CLI：claude、codex、agy、grok 的順序（R35.1、R121.3、R185.2）</summary>
    static LLMProvider? Detect(IToolLocator tools)
    {
        foreach (var provider in new[] { LLMProvider.Claude, LLMProvider.Codex, LLMProvider.Antigravity, LLMProvider.Grok })
            if (tools.Find(provider.CliName()!) is not null) return provider;
        return null;
    }

    /// <summary>某個 CLI 在不在（claude、codex、agy、grok）；30 秒內不重找</summary>
    bool HasTool(string name)
    {
        lock (toolsFound)
        {
            if (!toolsFound.TryGetValue(name, out var v) || DateTime.UtcNow - v.At > TimeSpan.FromSeconds(30))
                toolsFound[name] = v = (Tools.Find(name) is not null, DateTime.UtcNow);
            return v.Found;
        }
    }

    readonly Dictionary<string, (bool Found, DateTime At)> toolsFound = [];

    /// <summary>使用者按「重新檢查」：剛裝好的 CLI 馬上找得到，不等 30 秒（HasTool、桌面版附的 CLI 兩邊都忘掉）</summary>
    public void ForgetTools()
    {
        Locator.ClearCache();
        lock (toolsFound) toolsFound.Clear();
    }

    /// <summary>設定裡打開的快捷鍵</summary>
    IEnumerable<HotKey> EnabledHotKeys => Enum.GetValues<HotKey>().Where(key => key switch
    {
        HotKey.Bookmark => Settings.BookmarkHotKey,
        HotKey.Mic => Settings.MicHotKey,
        _ => Settings.GlobalHotKey,
    });

    /// <summary>現在該註冊著的：開始或停止錄音的一直註冊著，其他兩組錄音中才註冊，不錄音時不佔用（同 Mac 的 GlobalHotKey）</summary>
    IEnumerable<HotKey> WantedHotKeys => EnabledHotKeys.Where(key => key == HotKey.Record || Recorder.IsRecording);

    /// <summary>照設定註冊、放掉快捷鍵</summary>
    public void ApplyHotKeys() => HotKeys.Apply(WantedHotKeys);

    /// <summary>打開了卻被別的 app 佔用的快捷鍵（設定頁列出來）</summary>
    public List<HotKey> HotKeyConflicts() => HotKeys.Conflicts(EnabledHotKeys, WantedHotKeys);

    /// <summary>DEBUG 的 fakemic（M§38.7）：假的麥克風只在記憶體，第一支當成系統預設，排在真的裝置前面</summary>
    public IReadOnlyList<MicrophoneDevice> FakeMicrophones { get; set; } = [];

    /// <summary>這台電腦的麥克風（R58）：錄音按鈕的下拉選單、錄音列、設定頁、Recorder 都用這裡</summary>
    public IReadOnlyList<MicrophoneDevice> MicrophoneList()
    {
        List<MicrophoneDevice> real;
        try { real = Microphones.All(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException) { real = []; }
        return [.. FakeMicrophones, .. real];
    }

    /// <summary>系統預設的麥克風；DEBUG 的 fakemic 時是第一支假的</summary>
    public MicrophoneDevice? DefaultMicrophone()
    {
        if (FakeMicrophones.Count > 0) return FakeMicrophones[0];
        try { return Microphones.Default(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>DEBUG 的 playingapp（design-windows §11.18）：假的「正在出聲的 app」，蓋掉真的（虛擬機沒有音效裝置）</summary>
    public IReadOnlyList<Recorder.PlayingApp>? FakePlayingApps { get; set; }

    /// <summary>正在出聲的 app（R75.3）：Recorder 在電腦聲音全是 0 時才來問；讀不到時是空的</summary>
    public IReadOnlyList<Recorder.PlayingApp> PlayingApps()
    {
        if (FakePlayingApps is { } fake) return fake;
        try { return AudioOutputs.Playing(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException) { return []; }
    }

    IReadOnlyList<(int Channel, IAudioSource Source)> MakeSources(string source, string device) => source switch
    {
        "system" => [(0, new WasapiSource(WasapiSource.Kind.SystemAudio))],
        "both" => [(0, new WasapiSource(WasapiSource.Kind.Microphone, device)), (1, new WasapiSource(WasapiSource.Kind.SystemAudio))],
        _ => [(0, new WasapiSource(WasapiSource.Kind.Microphone, device))],
    };

    /// <summary>即時逐字稿：快速辨識的模型還沒下載好時這場不做（模型在背景下載），錄完照常正式轉錄</summary>
    ILiveTranscriber? MakeLive(MeetingLanguage language)
    {
        if (!Models.IsInstalled(ModelStore.Model.FastRecognition))
        {
            Models.AutoStart(ModelStore.Model.FastRecognition);
            throw new InvalidOperationException(L.T("快速辨識的模型還在下載"));
        }
        var files = ModelStore.FastRecognition.Files;
        return new LiveTranscriber(new SenseVoiceModels(Models.PathOf(files[0]), Models.PathOf(files[1]), Models.PathOf(files[2])), language);
    }

    /// <summary>自動偵測語言（M§18.8）：模型還沒下載就這次不偵測、開始下載，下次錄音就能用</summary>
    Dictionary<MeetingLanguage, double> DetectLanguage(float[] samples)
    {
        if (!Models.IsInstalled(ModelStore.Model.LanguageDetection))
        {
            Models.AutoStart(ModelStore.Model.LanguageDetection);
            return [];
        }
        return WhisperEngine.DetectLanguage(samples, Models.PathOf(ModelStore.Model.LanguageDetection));
    }

    /// <summary>
    /// 結束拾音（M§20.12）的第一步，在背景執行緒：錄音先存好、工作改回排隊，等 whisper 收尾最多 10 秒。
    /// 從這裡開始畫面不再更新（停止錄音會觸發選取那場會議、重畫播放列）
    /// </summary>
    public void StopWork()
    {
        shuttingDown = true;
        if (Recorder.IsRecording) Recorder.Stop();
        Runner.TerminateAll(TimeSpan.FromSeconds(10));
        var waited = 0;
        while (WhisperEngine.OpenContexts > 0 && waited < 10_000) { Thread.Sleep(100); waited += 100; }
    }

    /// <summary>
    /// 第二步，回到 UI 執行緒再關：播放器（MediaPlayer）、快捷鍵是在 UI 執行緒建的，在背景執行緒關會跟畫面互等
    ///（2026-10-21 在虛擬機錄音中按「結束」，畫面讀播放速度、背景關播放器，兩邊卡住，程式結束不了）
    /// </summary>
    public void Close()
    {
        Detector.Stop();
        HotKeys.Dispose();
        mcpChanged?.Dispose();
        Player.Dispose();
        Db.Dispose();
    }
}

/// <summary>當成沒有安裝 claude、codex、agy、grok（DEBUG 的 debugNoCli，M§19.6）</summary>
sealed class NoCliTools(IToolLocator inner) : IToolLocator
{
    public ToolCommand? Find(string name) => name is "claude" or "codex" or "agy" or "grok" ? null : inner.Find(name);
}

/// <summary>更新金鑰的公鑰（design-windows §14.2）：scripts/windows/update-key.cs keygen 產生（2026-10-22）；空的時候不檢查更新。
/// 私鑰在 GitHub secrets 的 SHIYIN_UPDATE_KEY，備份在使用者的登入鑰匙圈（com.weiwei.shiyin.update-key）</summary>
public static class UpdateKey
{
    public const string Public = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEg37C581Do8y5IvsVofw2YXfoH0Hi
        UxR3xgLs84CLNcSjvALzm4wXVClOMZ4Y2lwFhwPDYSu21mwNIpyYC6Euog==
        -----END PUBLIC KEY-----
        """;
}
