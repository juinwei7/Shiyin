using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Shiyin.App.Views;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Platform;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>首次使用引導、使用說明、回報問題、問所有會議（同 Mac 的 OnboardingView、GuideView、ReportProblemView、AskAllView）</summary>
public static class OtherWindows
{
    // MARK: 首次使用引導（R10.2、R44.6、M§33.4）：權限 → 整理工具 → 開始，三步；模型從引導打開就在背景下載，不佔一步。
    // 拾音雲端開放時在整理工具前多一步「帳號」（R136.3、M§109.3）

    enum OnboardingPage { Welcome, Account, Providers, Done }

    public static Window Onboarding(AppHost host, Action close)
    {
        var window = new Window { Title = L.T("歡迎使用拾音") };
        // 帳號那一步一律有（R136.8：拾音雲端還沒開放時雲端那一格停用）
        OnboardingPage[] pages = [OnboardingPage.Welcome, OnboardingPage.Account, OnboardingPage.Providers, OnboardingPage.Done];
        var titles = pages.Select(p => p switch
        {
            OnboardingPage.Welcome => L.T("歡迎使用拾音"),
            OnboardingPage.Account => L.T("帳號"),
            OnboardingPage.Providers => L.T("整理工具"),
            _ => L.T("準備好了"),
        }).ToArray();
        var step = 0;
        var providerStep = new ProviderStep();
        var body = new Border();
        var scroll = new ScrollViewer { Content = body };
        // 換了整理工具、檢查完登入狀態、測試完都整塊重畫：焦點給新的同一顆，不然跑到「上一步」，再按空白鍵就退回前一步（design-windows §11.91）
        var focus = new RepaintFocus(window, scroll);
        // 帳號的事件不能現在畫的，晚一點再畫（NotNow）
        AfterTyping later = null!;
        var progress = new Grid { ColumnSpacing = 6, Margin = new Thickness(0, 0, 0, 24) };
        var title = Ui.Heading("", MeetingLanguage.Zh, 28);
        Button back = null!, skip = null!, next = null!, start = null!;
        back = Ui.Button(L.T("上一步"), () => { step--; Render(); });
        skip = Ui.Button(L.T("略過"), () => { step++; Render(); });
        next = Ui.Button(L.T("下一步"), () => { step++; Render(); }, accent: true);
        start = Ui.Button(L.T("開始使用"), () =>
        {
            host.Settings.Set(AppSettings.OnboardingKey, true);
            // 引導裡已經有帳號那一步：之後不用再跳舊用戶的對話框（R136.4；雲端開放後沒看過的再跳一次，R136.8）
            App.MarkAccountPrompt(host);
            close();
            if (!host.Settings.Flag(AppSettings.GuideKey, false))
            {
                host.Settings.Set(AppSettings.GuideKey, true);
                App.Current.ShowGuide();
            }
        }, accent: true);
        // 模型在背景下載（R44.6）：快速辨識先（小、下載好就能錄音），再正式轉錄的模型（design-windows §8）；正式轉錄選了快速辨識就不用
        var models = host.Models;
        models.AutoStart(ModelStore.Model.FastRecognition);
        models.AutoStart(ModelStore.Model.Diarization);
        if (!host.Settings.UseFastTranscriber) models.AutoStart(ModelStore.Transcription(host.Settings.DefaultMeetingLanguage, host.Settings.TranscriptionEngine));
        models.AutoStart(ModelStore.Model.LanguageDetection);
        for (var i = 0; i < titles.Length; i++) progress.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Render()
        {
            later.Stop();
            progress.Children.Clear();
            for (var i = 0; i < titles.Length; i++)
            {
                var bar = new Microsoft.UI.Xaml.Shapes.Rectangle { Height = 4, RadiusX = 2, RadiusY = 2, Fill = i <= step ? Ui.Celadon : Ui.Track };
                Grid.SetColumn(bar, i);
                progress.Children.Add(bar);
            }
            title.Text = titles[step];
            var page = pages[Math.Min(step, pages.Length - 1)];
            focus.Run(body, () => body.Child = page switch
            {
                OnboardingPage.Welcome => Permissions(host),
                // 帳號（R136.3）：拾音雲端、公司的伺服器、只用這台電腦三個一樣大；「只用這台電腦」＝下一步
                OnboardingPage.Account => Ui.Column(14, Ui.Text(L.T("要不要登入？之後可以在「設定 → 帳號」改。"), color: Ui.Secondary),
                    AccountChooser.Build(host, AccountChooser.Mode.Onboarding, () => { step++; Render(); })),
                OnboardingPage.Providers => Providers(host, providerStep, Render),
                _ => Done(host),
            });
            var last = step == titles.Length - 1;
            // 走到最後一步：「略過」「下一步」收起來，焦點接到「開始使用」
            var from = next.FocusState != FocusState.Unfocused ? next.FocusState : skip.FocusState;
            start.Visibility = last ? Visibility.Visible : Visibility.Collapsed;
            if (last && from != FocusState.Unfocused) start.Focus(from);
            back.Visibility = step > 0 && !last ? Visibility.Visible : Visibility.Collapsed;
            skip.Visibility = next.Visibility = last ? Visibility.Collapsed : Visibility.Visible;
        }
        var root = new Grid { Padding = new Thickness(32) };
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = h });
        root.Children.Add(progress);
        Grid.SetRow(title, 1);
        title.Margin = new Thickness(0, 0, 0, 12);
        root.Children.Add(title);
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);
        var buttons = Ui.Bar(back, null, Ui.Row(8, skip, next, start));
        Grid.SetRow(buttons, 3);
        root.Children.Add(buttons);
        window.Content = Ui.WindowBackground(root);
        // 最後一步顯示模型下載的狀態
        Action<ModelStore.Model> modelsChanged = _ => host.Post(() => { if (step == titles.Length - 1) Render(); });
        host.Models.Changed += modelsChanged;
        // 下載速度（R159）：卡住時沒有進度事件，最後一步有模型在下載時每秒重畫
        var speedTimer = window.DispatcherQueue.CreateTimer();
        speedTimer.Interval = TimeSpan.FromSeconds(1);
        speedTimer.Tick += (_, _) =>
        {
            if (step == titles.Length - 1 && Enum.GetValues<ModelStore.Model>().Any(m => host.Models.StateOf(m) is ModelStore.State.Downloading)) Render();
        };
        speedTimer.Start();
        // 帳號那一步：登入中、登入成功、失敗、登出時重畫（整理工具那一步的「拾音雲端」也跟著登入）
        later = new AfterTyping(NotNow, AccountRepaint);
        // 帳號那一步不等打完：在網址那一格按 Enter 登入時，「在瀏覽器登入中…」、錯誤、登入好了都要馬上看到（公司的網址另外記著、游標會還，同設定的「帳號」）。
        // 整理工具那一步貼到一半的 API key 重畫就不見了，才等
        bool NotNow() => Reuse.InHand(body) || pages[step] is OnboardingPage.Providers && Reuse.IsTyping(body);
        void AccountRepaint()
        {
            if (pages[step] is not (OnboardingPage.Account or OnboardingPage.Providers)) return;
            if (NotNow()) later.Wait();
            else Render();
        }
        void AccountChanged() => host.Post(AccountRepaint);
        AccountSignIn.Changed += AccountChanged;
        host.Enterprise.Changed += AccountChanged;
        // 選了「拾音雲端」、在瀏覽器登入好了（R177.2）：第一段換到它自己的那一段（R136.6），照 R45.2 寫進設定、測一次。
        // 登入中改選了別的（從帳號那一步開始的登入）就不動。登入中按了「下一步」照樣要寫，不看現在在哪一頁（同 Mac）
        OnboardingCloudSignedIn = () =>
        {
            if (providerStep.Pending != LLMProvider.Enterprise) return;
            if (host.Enterprise.Account?.Llm != true) { AccountSignIn.CloudUnavailable(); return; }
            providerStep.Usual = "cloud";  // l10n-skip
            Pick(host, providerStep, LLMProvider.Enterprise);
            Render();
            _ = Evaluate(host, providerStep, LLMProvider.Enterprise, Render);
        };
        window.Closed += (_, _) =>
        {
            speedTimer.Stop();
            later.Stop();
            host.Models.Changed -= modelsChanged;
            AccountSignIn.Changed -= AccountChanged;
            host.Enterprise.Changed -= AccountChanged;
            OnboardingCloudSignedIn = null;
        };
        Render();
        return window;
    }

    /// <summary>第一步（R44.6）：原歡迎頁的重點三行，加上麥克風、電腦聲音、通知</summary>
    static FrameworkElement Permissions(AppHost host)
    {
        FrameworkElement Line(string glyph, string text) =>
            Ui.Split(new FontIcon { Glyph = glyph, FontSize = 16, Foreground = Ui.Secondary, Margin = new Thickness(0, 2, 0, 0) }, Ui.Text(text), 10);   // 灰色的圖示（R128.6）
        FrameworkElement Row(string title, string detail, FrameworkElement? trailing) =>
            Ui.Bar(null, Ui.Column(4, Ui.Text(title, 15, bold: true), Ui.Text(detail, 13, color: Ui.Secondary)), trailing, 14);
        var intro = Ui.Column(6,
            Line("\uE9D9", L.T("錄下來：現場會議或線上會議，錄音時就有即時逐字稿。")),
            Line("\uE72E", L.T("轉成逐字稿：在這台電腦上轉錄、分辨說話者，不會上傳。")),
            Line("\uE8BD", L.T("整理成紀錄：用你選的 AI 整理成摘要、決議和待辦，只送逐字稿文字。")));
        intro.Margin = new Thickness(0, 0, 0, 4);
        FrameworkElement notifications = host.Notifier.Enabled
            ? Ui.Row(6, new FontIcon { Glyph = "\uE73E", FontSize = 14, Foreground = Ui.Celadon }, Ui.Text(L.T("已允許"), 14, color: Ui.Celadon, wrap: false))
            : Ui.Button(L.T("打開設定"), () => Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:notifications")).AsTask());
        return Ui.Column(18, intro,
            Row(L.T("麥克風"), L.T("錄現場會議或你自己的聲音。Windows 的「隱私權與安全性 → 麥克風」要允許桌面 app 使用麥克風。"), Ui.Button(L.T("打開設定"), Shell.OpenMicrophonePrivacy)),
            Row(L.T("電腦聲音"), L.T("錄線上會議（Zoom、Meet、Teams）對方的聲音。Windows 不用另外允許，錄音時選「麥克風＋電腦聲音」就好。"), null),
            Row(L.T("通知"), host.Notifier.Enabled ? L.T("轉錄完成、會議紀錄整理好時通知你。") : L.T("轉錄完成、會議紀錄整理好時通知你。通知被關掉時，可以在 Windows 的「系統 → 通知」打開。"), notifications));
    }

    /// <summary>引導開著時：在瀏覽器登入拾音雲端成功了，接著選雲端（R177.2）；引導關了是 null</summary>
    public static Action? OnboardingCloudSignedIn { get; private set; }

    /// <summary>還沒選第一段時：照目前的整理工具推回去（有 claude CLI 就是 Claude…），沒有就「先不用」；登入了拾音雲端、雲端有提供整理時是拾音雲端（R136.6）</summary>
    static string GuessedUsual(LLMProvider? stored, LLMProvider? detected, bool cloudLlm) =>
        cloudLlm && stored is null or LLMProvider.Enterprise ? "cloud" : (stored ?? detected ?? LLMProvider.None) switch
        {
            LLMProvider.Claude or LLMProvider.Anthropic => "claude",
            LLMProvider.Codex or LLMProvider.OpenAI => "chatgpt",
            LLMProvider.Antigravity or LLMProvider.Gemini => "gemini",
            LLMProvider.Grok or LLMProvider.OpenAICompatible => "other",
            _ => "none",
        };

    /// <summary>第二段的選項：每個一行寫要不要錢（D111）；這台電腦有 claude、codex、agy、grok 時才列 CLI</summary>
    static List<OnboardingProvider.Option> ProviderOptions(AppHost host, string usual, bool hasClaude, bool hasCodex, bool hasAgy, bool hasGrok)
    {
        // 沒有對應的 CLI、還沒登入時，API 上面多「拾音雲端」（R177.2）
        List<OnboardingProvider.Option> Cloud(bool hasCli) =>
            OnboardingProvider.OffersCloud(usual, hasCli, host.Enterprise.CloudAvailable, host.Enterprise.Kind)
                ? [new(LLMProvider.Enterprise, L.T("拾音雲端"), L.T("免費註冊，每個月有整理的次數，不用 API key"), NeedsSignIn: true)] : [];
        var subscription = L.T("用你的訂閱，不另外收費");
        var api = L.T("要 API key，依用量計費，一小時的會議通常不到台幣 10 元（2026-10 估）");
        switch (usual)
        {
            case "cloud": return [new(LLMProvider.Enterprise, L.T("拾音雲端"), L.T("不用自己的 API key，扣方案的整理次數"))];
            case "claude":
            {
                var list = Cloud(hasClaude);
                if (hasClaude) list.Add(new(LLMProvider.Claude, L.T("Claude Code（這台電腦已經裝了 claude CLI）"), subscription));
                list.Add(new(LLMProvider.Anthropic, L.T("Anthropic API"), api));
                return list;
            }
            case "chatgpt":
            {
                var list = Cloud(hasCodex);
                // 桌面版附的 codex（R55.3）
                if (hasCodex) list.Add(new(LLMProvider.Codex, DesktopApps.CodexAppName() is { } app ? L.F("Codex（使用 %@ 附的 codex）", app)
                    : L.T("Codex（這台電腦已經裝了 codex CLI）"), subscription));
                list.Add(new(LLMProvider.OpenAI, L.T("OpenAI API"), api));
                return list;
            }
            case "gemini":
            {
                // 裝了 agy 就排在 Gemini API 前面（R121.2）
                var list = Cloud(hasAgy);
                if (hasAgy) list.Add(new(LLMProvider.Antigravity, L.T("Antigravity（這台電腦已經裝了 agy CLI）"), L.T("用你的 Google 帳號，不另外收費（每週有用量額度）")));
                list.Add(new(LLMProvider.Gemini, L.T("Gemini API"), api));
                return list;
            }
            case "other":
            {
                var list = new List<OnboardingProvider.Option>();
                // 裝了 grok 才有（R185.1）
                if (hasGrok) list.Add(new(LLMProvider.Grok, L.T("Grok（這台電腦已經裝了 grok CLI）"), L.T("用你的 Grok 帳號，不另外收費（有用量額度）")));
                list.Add(new(LLMProvider.OpenAICompatible, L.T("OpenAI 相容 API"), L.T("Groq、OpenRouter、Ollama、LM Studio；網址和 key 到設定填")));
                return list;
            }
            default: return [new(LLMProvider.None, L.T("不整理，只要逐字稿"), L.T("隨時可以到設定選"))];
        }
    }

    /// <summary>整理工具那一步的狀態（R45.2、M§34.3）：第一段的答案（不存）、第二段選的、登入／key／測試的進度</summary>
    sealed class ProviderStep
    {
        public string? Usual;
        public LLMProvider? Pending;
        public ProviderSetup State;
        public string Message = "";
    }

    enum ProviderSetup { Idle, CheckingLogin, NotLoggedIn, NeedsKey, NeedsCompat, Testing, TestedOk, TestedFailed }

    /// <summary>整理工具（R44.6、D111）：先問「你平常用哪個 AI？」，選了才列對應的一到兩個選項。
    /// 選了不等於設定好（R45.2）：準備好（登入了、存了 key）才寫進設定，寫進去時測一次</summary>
    static FrameworkElement Providers(AppHost host, ProviderStep step, Action render)
    {
        var settings = host.Settings;
        var hasClaude = host.Tools.Find("claude") is not null;
        var hasCodex = host.Tools.Find("codex") is not null;
        var hasAgy = host.Tools.Find("agy") is not null;
        var hasGrok = host.Tools.Find("grok") is not null;
        // 沒選過時自動選到的 CLI：claude、codex、agy、grok 的順序（R35.1、R121.3、R185.2）
        LLMProvider? detected = hasClaude ? LLMProvider.Claude : hasCodex ? LLMProvider.Codex : hasAgy ? LLMProvider.Antigravity
            : hasGrok ? LLMProvider.Grok : null;
        var stored = settings.DebugProvider ?? settings.ChosenProvider;
        // 登入了拾音雲端、雲端有提供整理：排第一個（R136.6）
        var cloudLlm = host.Enterprise.Kind == EnterpriseKind.Cloud && host.Enterprise.Account?.Llm == true;
        var chosenUsual = step.Usual ?? GuessedUsual(stored, detected, cloudLlm);
        if (chosenUsual == "cloud" && !cloudLlm) chosenUsual = GuessedUsual(stored == LLMProvider.Enterprise ? null : stored, detected, false);
        var options = ProviderOptions(host, chosenUsual, hasClaude, hasCodex, hasAgy, hasGrok);
        // 還沒選第二段時顯示設定裡的（沒選過就是自動選到的 CLI）；沒選過也沒有 CLI 時不選（不是「不整理」）
        // 選的已經不在這幾個選項裡（登入、登出了雲端）：照設定裡的顯示（同 Mac）
        LLMProvider? Offered(LLMProvider? provider) => options.Any(o => o.Provider == provider) ? provider : null;
        var current = Offered(step.Pending) ?? Offered(stored ?? detected);
        // 還沒登入的拾音雲端：先在瀏覽器登入（R177.2）
        var offersCloud = options.Any(o => o.NeedsSignIn);
        void Choose(LLMProvider provider)
        {
            Pick(host, step, provider);
            render();
            if (provider == LLMProvider.Enterprise && host.Enterprise.Kind == EnterpriseKind.None)
                AccountSignIn.Start(host, AccountSignIn.Target.Cloud, AccountSignIn.Origin.OnboardingProvider);
            else _ = Evaluate(host, step, provider, render);
        }
        var column = Ui.Column(14, Ui.Text(L.T("會議紀錄要用哪個 AI 整理？之後可以在設定裡更改。"), color: Ui.Secondary));
        // 第一段：平常用的 AI，只篩第二段的選項（不直接寫設定，R45.2）
        var segments = new SelectorBar();
        var usualOptions = new List<(string, string)> { ("claude", "Claude"), ("chatgpt", "ChatGPT"), ("gemini", "Gemini"), ("other", L.T("其他")), ("none", L.T("先不用")) };  // l10n-skip
        if (cloudLlm) usualOptions.Insert(0, ("cloud", L.T("拾音雲端")));
        foreach (var (code, label) in usualOptions)
        {
            var item = new SelectorBarItem { Text = label, Tag = code };
            segments.Items.Add(item);
            if (code == chosenUsual) segments.SelectedItem = item;
        }
        Ui.QuietTabs(segments);   // 同會議頁的文字按鈕樣子（R128.6）
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(segments, L.T("你平常用哪個 AI？"));
        segments.SelectionChanged += (_, _) =>
        {
            Ui.QuietTabs(segments);
            // 等焦點移完再重畫：方向鍵換的選取是在焦點移動的途中改的，這時拆掉有焦點的那一項，WinUI 直接結束程式（同會議頁的「條列｜心智圖｜人物」）
            segments.DispatcherQueue.TryEnqueue(() => Ui.Guard(() =>
            {
                if (segments.SelectedItem?.Tag is not string code || code == (step.Usual ?? chosenUsual)) return;
                step.Usual = code;
                // 本來就不會整理的電腦點「先不用」只是跳過（R177.1）：不寫設定，按了「不整理，只要逐字稿」才算
                if (code == "none" && !OnboardingProvider.SkipTurnsOff(settings.DebugProvider ?? settings.ChosenProvider, detected))  // l10n-skip
                {
                    Pick(host, step, null);
                    render();
                }
                else if (OnboardingProvider.Automatic(ProviderOptions(host, code, hasClaude, hasCodex, hasAgy, hasGrok)) is { } first) Choose(first.Provider);
            }));
        };
        Reuse.SameAll(segments, "onboarding.usual");   // 重畫後焦點在同一項，方向鍵可以接著按（design-windows §11.91）
        column.Children.Add(segments);
        // 只有 Claude 桌面版：說明怎麼裝 Claude Code（R56.2）
        if (chosenUsual == "claude" && !hasClaude && DesktopApps.HasClaude())
            column.Children.Add(ClaudeCodeHint.Build(() => { host.ForgetTools(); render(); }));
        // 第二段：對應的整理工具，每個一行寫要不要錢
        var radios = Ui.Column(6);
        foreach (var option in options)
        {
            var radio = new RadioButton
            {
                GroupName = "provider", IsChecked = option.Provider == current,
                Content = Ui.Column(2, Ui.Text(option.Title, 14), Ui.Caption(option.Cost)),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(radio, option.Title);
            radio.Checked += (_, _) => { if (option.Provider != current) Choose(option.Provider); };
            radios.Children.Add(radio);
        }
        column.Children.Add(radios);
        var state = current is { } c && step.Pending == c ? step.State : ProviderSetup.Idle;
        if (offersCloud && current == LLMProvider.Enterprise) column.Children.Add(CloudSignIn(host, () => Choose(LLMProvider.Enterprise)));
        // 登入了，但雲端現在不能整理：選項已經拿掉，原因留著
        else if (current is null && step.Pending == LLMProvider.Enterprise && AccountSignIn.Error(AccountSignIn.Target.Cloud) is not null) column.Children.Add(CloudSignIn(host, null));
        else if (current == LLMProvider.OpenAICompatible)
            column.Children.Add(Ui.Text(L.T("網址、API key 和模型請在完成引導後，到「設定 → 整理工具」填寫。填好之前不會整理。"), color: Ui.Secondary));
        else if (current is { } api && api.UsesApiKey())
        {
            var key = new PasswordBox { PlaceholderText = L.T("貼上 API key") };
            var saved = host.Keys.Exists(api.KeyAccount());
            var status = Ui.Text(saved ? L.T("已儲存在認證管理員") : state == ProviderSetup.NeedsKey
                ? offersCloud ? L.F("貼上 API key 並按「儲存」後才會用 %@ 整理；沒有 key 的話，可以選拾音雲端，或先跳過，之後到設定再選。", api.ShortLabel())
                    : L.F("貼上 API key 並按「儲存」後才會用 %@ 整理；沒有 key 的話可以先跳過，之後到設定再選。", api.ShortLabel()) : "", 12,
                color: saved ? Ui.Celadon : Ui.Secondary);
            column.Children.Add(Ui.Bar(null, key, Ui.Button(L.T("儲存"), () =>
            {
                if (key.Password.Trim().Length == 0) return;
                try
                {
                    SummarizerSetup.SaveKey(host, api.KeyAccount(), key.Password.Trim());
                    if (step.Pending == api) _ = Commit(host, step, api, render); else Choose(api);
                }
                catch (InvalidOperationException e) { status.Text = e.Message; status.Foreground = Ui.Danger; }
            })));
            column.Children.Add(SummarizerSetup.KeyHint(key, api, () => null).Hint);
            column.Children.Add(status);
            if (api.ApiKeyUrl() is { } url)
                column.Children.Add(Ui.Link(L.T("取得 API key"), () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri(url))));
        }
        else if (current is { } cli && cli.IsCli())
        {
            var name = cli.CliProductName();
            if (state == ProviderSetup.CheckingLogin) column.Children.Add(Ui.Text(L.T("檢查登入狀態…"), 13, color: Ui.Secondary));
            else if (state == ProviderSetup.NotLoggedIn)
            {
                column.Children.Add(Ui.Text(L.F("%@ 還沒登入，登入之後才會用它整理。", name), 13, color: Ui.Danger));
                // 桌面版附的 codex：打開那個 app 登入（R55.3）
                var loginTitle = cli == LLMProvider.Codex && DesktopApps.CodexAppName() is { } app ? L.F("打開 %@ 登入", app) : L.F("登入 %@", name);
                column.Children.Add(Ui.Row(8, Ui.Button(loginTitle, () => CliLogin.Open(host, cli)), Ui.Button(L.T("重新檢查"), () => Choose(cli))));
            }
        }
        if (state == ProviderSetup.Testing)
            column.Children.Add(Ui.Row(8, new ProgressRing { IsActive = true, Width = 16, Height = 16 }, Ui.Text(L.T("測試中…"), 13, color: Ui.Secondary)));
        else if (state is ProviderSetup.TestedOk or ProviderSetup.TestedFailed)
        {
            var ok = state == ProviderSetup.TestedOk;
            column.Children.Add(Ui.Split(new FontIcon { Glyph = ok ? "\uE73E" : "\uE7BA", FontSize = 14, Foreground = ok ? Ui.Celadon : Ui.Danger, Margin = new Thickness(0, 2, 0, 0) },
                Ui.Text(step.Message, 13, color: ok ? Ui.Celadon : Ui.Danger), 8));
        }
        return column;
    }

    /// <summary>換了暫時選的：前一個的狀態清掉；還在等瀏覽器登入雲端的話不等了，不然登入成功時會把後來選的換掉</summary>
    static void Pick(AppHost host, ProviderStep step, LLMProvider? provider)
    {
        if (provider != LLMProvider.Enterprise && AccountSignIn.Busy == AccountSignIn.Target.Cloud && AccountSignIn.From == AccountSignIn.Origin.OnboardingProvider)
            AccountSignIn.Cancel(host);
        step.Pending = provider;
        step.State = ProviderSetup.Idle;
        step.Message = "";
    }

    /// <summary>選了還沒登入的拾音雲端（R177.2）：在瀏覽器登入中；取消、失敗時設定不動，寫原因、給再登入一次的按鈕（again 是 null 時只寫原因）</summary>
    static FrameworkElement CloudSignIn(AppHost host, Action? again)
    {
        if (AccountSignIn.Busy == AccountSignIn.Target.Cloud)
        {
            var waiting = Ui.Text(L.T("在瀏覽器登入中…"), 13, color: Ui.Secondary, wrap: false);
            waiting.VerticalAlignment = VerticalAlignment.Center;
            return Ui.Row(8, new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center }, waiting,
                Ui.Button(L.T("取消"), () => AccountSignIn.Cancel(host)));
        }
        var column = Ui.Column(8);
        if (AccountSignIn.Error(AccountSignIn.Target.Cloud) is { } error)
            column.Children.Add(Ui.Split(new FontIcon { Glyph = "\uE7BA", FontSize = 13, Foreground = Ui.Secondary, Margin = new Thickness(0, 2, 0, 0) },
                Ui.Text(error, 13, color: Ui.Secondary, select: true), 6, GridLength.Auto));
        else column.Children.Add(Ui.Text(L.T("還沒登入拾音雲端，登入之後才會用它整理。"), 13, color: Ui.Secondary));
        var buttons = Ui.Row(8);
        if (again is not null)
        {
            var login = Ui.Button(L.T("登入或註冊"), again);
            login.IsEnabled = AccountSignIn.Busy is null;
            buttons.Children.Add(login);
        }
        if (AccountSignIn.DevicesButton(AccountSignIn.Target.Cloud) is { } devices) buttons.Children.Add(devices);
        if (buttons.Children.Count > 0) column.Children.Add(buttons);
        return column;
    }

    /// <summary>準備好了才寫進設定（R45.2、M§34.3）</summary>
    static async Task Evaluate(AppHost host, ProviderStep step, LLMProvider provider, Action render)
    {
        var settings = host.Settings;
        switch (provider)
        {
            case LLMProvider.None:
                settings.Set(AppSettings.ProviderKey, provider.Code());
                render();
                break;
            case LLMProvider.Claude or LLMProvider.Codex or LLMProvider.Antigravity or LLMProvider.Grok:
                step.State = ProviderSetup.CheckingLogin;
                render();
                var status = await CliLogin.Refresh(provider);
                if (step.Pending != provider) return;
                if (status is { LoggedIn: false }) { step.State = ProviderSetup.NotLoggedIn; render(); }
                else await Commit(host, step, provider, render);
                break;
            case LLMProvider.Anthropic or LLMProvider.OpenAI or LLMProvider.Gemini:
                if (host.Keys.Exists(provider.KeyAccount())) await Commit(host, step, provider, render);
                else { step.State = ProviderSetup.NeedsKey; render(); }
                break;
            case LLMProvider.OpenAICompatible:
                if (OpenAICompatibleApi.Normalized(settings.CompatibleBaseUrl) is not null && (settings.String(provider.ModelKey()) ?? "").Length > 0)
                    await Commit(host, step, provider, render);
                else { step.State = ProviderSetup.NeedsCompat; render(); }
                break;
            // 拾音雲端（公司）：已經登入，寫進設定、測一次
            case LLMProvider.Enterprise:
                await Commit(host, step, provider, render);
                break;
        }
    }

    /// <summary>寫進設定並測一次；失敗是設定問題（key 錯誤、沒登入…）就改回原本的設定（R45.2）</summary>
    static async Task Commit(AppHost host, ProviderStep step, LLMProvider provider, Action render)
    {
        var settings = host.Settings;
        var previous = settings.String(AppSettings.ProviderKey);
        ServerUse.Choose(settings, provider);
        step.State = ProviderSetup.Testing;
        render();
        try
        {
            var seconds = await SummarizerSetup.Test(host, provider, SummarizerSetup.ModelFor(host, provider));
            if (step.Pending != provider) return;
            step.State = ProviderSetup.TestedOk;
            step.Message = L.F("可以使用（%lld 秒）", seconds);
        }
        catch (Exception e) when (SummarizerSetup.IsTestFailure(e))
        {
            var setupProblem = e is LLMException { IsSetupProblem: true };
            if (setupProblem && settings.String(AppSettings.ProviderKey) == provider.Code())
            {
                if (previous is null) settings.Remove(AppSettings.ProviderKey); else settings.Set(AppSettings.ProviderKey, previous);
            }
            if (step.Pending != provider) return;
            step.State = ProviderSetup.TestedFailed;
            // 加在原因後面，不要接在工具自己的訊息後面
            var reason = LLMException.Reason(e.Message);
            step.Message = (setupProblem ? L.F("%@（還沒改用 %@）", reason, provider.ShortLabel()) : L.F("%@（之後可以在設定 → 整理工具重新測試）", reason)) + e.Message[reason.Length..];
        }
        render();
    }

    /// <summary>最後一步（R44.6）：使用說明會接著打開；模型在背景下載的狀態一行；系統匣</summary>
    static FrameworkElement Done(AppHost host)
    {
        var column = Ui.Column(14, Ui.Text(L.T("按「開始使用」後會打開使用說明，介紹錄音、即時逐字稿、會議紀錄和匯出的用法。")));
        if (!host.Settings.UseFastTranscriber)
        {
            var model = ModelStore.Transcription(host.Settings.DefaultMeetingLanguage, host.Settings.TranscriptionEngine);
            var state = host.Models.StateOf(model);
            // 下載速度（R159、design-windows §11.81）
            var speed = host.Models.Speed(model);
            var (glyph, text, color) = state switch
            {
                ModelStore.State.Installed => ("\uE73E", L.T("轉錄模型已經就緒。"), Ui.Celadon),
                ModelStore.State.Downloading d when speed is double rate =>
                    ("\uE896", L.F("轉錄模型下載中 %lld%%（%@），下載好之前先用快速辨識轉錄。", d.Total > 0 ? (long)(d.Received * 100.0 / d.Total) : 0, DownloadRate.Text(rate)), Ui.Signal),
                ModelStore.State.Downloading d => ("\uE896", L.F("轉錄模型下載中 %lld%%，下載好之前先用快速辨識轉錄。", d.Total > 0 ? (long)(d.Received * 100.0 / d.Total) : 0), Ui.Signal),
                _ => ("\uE896", L.T("轉錄模型還沒下載好，會先用快速辨識轉錄；可以到「設定 → 模型與空間」下載，用模型轉錄比較準。"), Ui.Signal),
            };
            column.Children.Add(Ui.Split(new FontIcon { Glyph = glyph, FontSize = 16, Foreground = color, Margin = new Thickness(0, 2, 0, 0) }, Ui.Text(text, color: color), 10));
        }
        column.Children.Add(Ui.Text(L.T("拾音會常駐在工作列右下角的系統匣，關掉視窗也會繼續錄音和整理。")));
        column.Children.Add(Ui.Text(L.T("之後可以在「設定 → 一般」重新顯示這個引導。"), color: Ui.Secondary));
        return column;
    }

    // MARK: 使用說明（R10.4）：提到的按鈕、分頁、選單名稱都要和介面上的文字一致

    public static Window Guide()
    {
        var window = new Window { Title = L.T("拾音使用說明") };
        (string Title, string Body)[] steps =
        [
            (L.T("錄音或匯入"), L.T("按側欄上方的「錄音」（Ctrl+R）開始錄；點按鈕旁的箭頭可以選錄音來源和麥克風，線上會議請選「麥克風＋電腦聲音（線上會議）」，對方的聲音也會錄進來。錄音畫面會寫出正在用哪一支麥克風，點一下可以換；藍牙耳機連著時 Windows 可能自動改用耳機的麥克風，拾音會提醒你。已經有錄音檔的話，拖進視窗、按側欄下面的「匯入」（Ctrl+O），或在檔案總管按右鍵用拾音開啟都可以。影片、音檔在網路上的話，按「匯入」選「從網址匯入…」（Ctrl+Shift+O）貼上網址，或把瀏覽器的網址拖進視窗：只用在你有權使用的內容（自己的、公司內部的、取得授權的），拾音只下載聲音再轉錄，第一次用會先說明、要你同意。")),
            (L.T("邊錄邊看、邊記"), L.T("錄音中畫面左邊是即時逐字稿，講完幾秒內就會出現；右邊「我的筆記」每換一行會自動記下當時的錄音時間（錄完在逐字稿分頁頂部的「我的筆記」還能改）。重要的地方按「標記重點」（Ctrl+B），在其他 app 裡也可以按 Ctrl+Alt+Shift+B。需要中斷時按「暫停」（Ctrl+Shift+P），暫停的時間不會錄進去。")
                // 只暫停麥克風（R116.6、design-windows §11.70）；會議中的畫面（R109）Windows 還沒做，不寫
                + "\n\n" + L.T("錄「麥克風＋電腦聲音」時，用喇叭開會或在會議軟體按了靜音，按麥克風圖示、Ctrl+Shift+M 或在其他 app 裡按 Ctrl+Alt+Shift+M，只暫停拾音的麥克風，電腦聲音照錄；暫停中系統匣是斜線的麥克風，逐字稿會標出暫停的時段。")
                // 錄音島（R81.10、design-windows §11.21）
                + "\n\n" + L.T("錄音中螢幕上方正中間會有一個小小的錄音島，顯示錄音的時間；收音有問題（麥克風沒收到聲音、用的是藍牙耳機的麥克風、好像沒人在說話）時會往下展開那一句提醒和按鈕。滑鼠移上去可以看音量和最新一句逐字稿，直接按「暫停」「標記重點」「打開拾音」「停止並轉錄」，不用切回拾音。全螢幕開會、分享畫面時也看得到，分享畫面拍不到它；偵測到線上會議時的「要開始錄音嗎？」也在這裡。不想要的話，到「設定 → 錄音 → 提醒與快捷鍵」關掉「在螢幕上方顯示錄音島」。")),
            (L.T("正式轉錄、分辨說話者"), L.F("按「停止並轉錄」後，拾音會在這台電腦上重新轉錄（中文、英文用 Breeze ASR 25，%@用 Whisper large-v3-turbo，%@用 Qwen3-ASR），並分辨不同的說話者。等待的時候，會議紀錄會先用即時逐字稿整理一份草稿，正式版好了會自動換掉。逐字稿上點「說話者 1」可以改成人名，整場都會跟著改；拾音會記住這個人的聲音，之後的會議自動帶入名字（標「自動」，認錯了點一下就能改）。", MeetingLanguages.UiNames("turbo"), MeetingLanguages.UiNames("qwen"))),
            (L.T("看會議紀錄"), L.T("轉錄完會自動整理。「紀錄」分頁由上而下是摘要、決議、待辦、未決問題和依議題分段的討論；每一條後面的時間點點一下，就從錄音那裡開始播放。上方的「條列｜心智圖」可以把紀錄畫成心智圖，一眼看出有哪些議題。範本選單可以換成一對一、訪談、課堂／演講、腦力激盪等格式，換完從「更多 → 重新處理」選「重新整理會議紀錄」。想找某件事，可以在「提問」分頁直接問，回答先給結論，再條列重點，每一點後面的編號點了就從錄音那裡播放；側欄上方的提問按鈕可以一次問所有會議，問「上週決定了什麼」也會照日期找。")),
            (L.T("回答待確認、修改"), L.T("整理時沒把握的人名、專有名詞、負責人和期限會列成待確認的題目。紀錄裡有疑問的那一條旁邊會有「？」，點了就能當場回答；紀錄上方右邊的「待確認 N」點開可以一次看完。能用是或否回答的直接按「是」「不是」（按「是」不用等整理工具），其他的在「你的回答」欄位回答，按「送出」，會議紀錄就會依你的答案修正；看不懂或不重要的按「略過」，或一次「全部略過」。也可以按鉛筆圖示直接改。改錯了按鉛筆旁的「復原上一版」圖示。")),
            (L.T("匯出、分享"), L.T("按右上角的「匯出」（Ctrl+E）：會議紀錄可以存成 Markdown、PDF、Word，心智圖可以存成 PNG、PDF、SVG；逐字稿可以存成 txt、srt、vtt、Word；錄音可以存成 m4a、wav；「整場會議（.shiyin）」可以傳給同事，對方雙擊就能匯入（Mac 版也可以）。「匯出」旁邊的箭頭可以直接複製會議紀錄或心智圖的圖片，貼到 Notion、Slack 或郵件。會議標題旁的「分享」按鈕：登入公司的伺服器時可以傳給同事、建立連結（對方在側欄的「與我分享」匯入，或把網址貼到「匯入」裡的「從網址匯入…」）；沒有的話用「用 email 寄出…」，拾音做好 PDF、Word 或整場會議的附件，打開你的郵件程式的新郵件。")),
        ];
        var column = Ui.Column(26, Ui.Column(8, Ui.Heading(L.T("拾音使用說明"), MeetingLanguage.Zh, 30),
            Ui.Text(L.T("拾音把會議變成逐字稿和會議紀錄。錄音、轉錄、說話者辨識都在這台電腦上完成。"), color: Ui.Secondary)));
        for (var i = 0; i < steps.Length; i++)
        {
            var number = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = Ui.Celadon, VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = $"{i + 1}", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.HighContrast ? Ui.OnCeladon : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White) },
            };
            column.Children.Add(Ui.Split(number, Ui.Column(6, Ui.Heading(steps[i].Title, MeetingLanguage.Zh), Ui.Text(steps[i].Body, select: true)), 14));
        }
        // 沒有的項目給 null（例如沒有統計網址的版本不寫匿名使用統計）
        FrameworkElement Section(string title, params string?[] bullets)
        {
            var s = Ui.Column(10, Ui.Heading(title, MeetingLanguage.Zh));
            foreach (var b in bullets.OfType<string>()) s.Children.Add(Ui.Split(Ui.Text("•", color: Ui.Secondary), Ui.Text(b, select: true), 8));
            return s;
        }
        column.Children.Add(Section(L.T("找會議、播放"),
            L.T("側欄上方的「搜尋所有會議」會同時搜標題、逐字稿、會議紀錄和你的筆記，點結果就跳到那一段。"),
            L.T("點任何時間點或視窗底部的時間軸就從那裡播放，空白鍵播放或暫停；播放列右邊可以選 0.75×～2× 的速度。"),
            L.T("逐字稿裡琥珀色的段落辨識信心比較低，值得回頭聽；時間軸上的三角形是待確認題目、圓點是你標的重點；時間軸上面的色塊是議題，點了從那個議題開始聽。"),
            L.T("會議可以分資料夾：在會議上按右鍵（或「更多」）選「移到資料夾」→「新資料夾…」。側欄的資料夾點一下就在原地展開最近 5 場，下面的「其他會議」只列不在資料夾裡的會議。展開後點「顯示全部」，下面的列表就只看這個資料夾，這時新錄的和匯入的會議都會放進去（共用資料夾除外，要自己移進去）。資料夾按右鍵可以重新命名或刪除（會議會保留）。"),
            L.T("刪除的會議會先放進側欄最下面的「垃圾桶」，30 天內都可以還原。"),
            // 排序、分組、篩選，資料夾自動歸類，直接改刪（R97、R98、R100、design-windows §11.30、§11.31、§11.33；定期會議 D177 拿掉）
            L.T("會議多了可以整理：會議列表上方那一行右邊的漏斗按鈕可以照日期、標題、長度排序，依月份或資料夾分組，只看有待確認、有你的待辦、某個人參加或某個範本的會議。資料夾按右鍵選「自動加入的條件…」，例如標題有「週會」、某幾個人都參加，新的會議整理完就自動放進去。"),
            // 側欄的收合（R101、design-windows §11.34）
            L.T("側欄太長時可以收起來：點「資料夾」「其他會議」這些標題就收起或展開；展開的會議點一下直接打開。"),
            L.T("每一種東西都可以直接改：側欄的會議、資料夾、人物按右鍵，或滑鼠移上去時右邊的「⋯」；選到時按 Enter 或 F2 重新命名、按 Delete 刪除。會議紀錄的每一條按兩下就能改，按右鍵可以刪掉那一條（改錯了按紀錄分頁鉛筆旁的「復原上一版」圖示）。會議頁上方的說話者點名字就能重新命名。"),
            // 人物頁（R85、design-windows §11.22）
            L.T("側欄上方切到「人物」，可以看拾音認識的每個人：一起開過的會議（每場他說了多久）、所有會議紀錄裡他負責的待辦，點了打開那場會議、從那個時間點播放。人物頁的名字下面可以重新命名、把被記成兩個名字的同一個人合併，或移除這個人；側欄的人按右鍵或滑過時右邊的「⋯」也一樣。"),
            // 詞彙表放在側欄（R129.3、M§103，同 Mac 的使用說明）
            L.T("詞彙表在主視窗側欄的「詞彙」：加入系統名、產品名、人名的正確寫法，這對專有名詞的正確率影響很大。在上面的框打字就能找，沒有的詞按 Enter 加入（可以一次貼上好幾個）；點一下選、Ctrl 或 Shift 點選好幾個一起加到群組或刪除，按兩下或 F2 直接改；匯入匯出在右上角的「⋯」。轉錄時會先放跟這場會議有關的詞。"),
            L.T("說話者分得太少（人多、吵雜、手機放在桌上遠距收音）時，從「更多 → 重新處理」選「重新辨識說話者…」，告訴拾音大約幾個人。"),
            L.T("說話者分錯了：同一個人被分成兩位，點說話者的名字選「合併到…」；某幾句分錯人，在逐字稿按右鍵選「這句是誰說的」。改錯了，點說話者的名字或按右鍵選「復原」。"),
            // 我的聲音（R80.6、design-windows §11.20）
            L.T("到「設定 → 轉錄」的「我的聲音」錄一段自己的聲音（照著畫面上的文字唸約 20 秒），第一場會議就認得你：聲音像你的說話者會直接帶入你的名字，沒把握時在待確認問你。錄音只用來算聲音特徵，算完就刪掉。"),
            // 聲紋不被帶歪（R130、M§104，同 Mac 的使用說明）
            L.T("幫說話者取名時，「用這段聲音認得他」預設是勾的，之後的會議會自動認出他；這位說話者其實混了別人、或收音很差時取消勾選，名字照改、但不記這段聲音。人物頁的「會議」裡，拿來認他的那幾場後面有聲音圖示，按右鍵（或「⋯」）可以「不要用這場的聲音認他」或改回來。"),
            // 分享畫面時藏起拾音的視窗（R77.2、design-windows §11.19）
            L.T("「設定 → 一般」的「分享畫面時藏起拾音的視窗」：打開後，用 Zoom、Teams、Google Meet 分享整個螢幕時別人看不到拾音，截圖、螢幕錄影也拍不到。"),
            L.T("開 Zoom、Teams、Google Meet 等線上會議時，拾音會提醒你開始錄音；會議好像結束時提醒停止。"),
            // 匯出的進度（R120、design-windows §11.53）
            L.T("匯出錄音、整場會議封包時，側欄下方看得到完成的百分比，可以中途取消。"),
            L.T("遇到問題，可以到「設定 → 一般」選「回報問題…」，會附上版本和環境（不含會議內容）。")));
        // 會議的參考文件（M§39.6、R61.10）
        column.Children.Add(Section(L.T("會議的參考文件"),
            L.T("會議中一起討論的文件（簡報、規格書、報價單、白板照片）可以加進會議：會議標題下迴紋針圖示的選單（還沒有文件時寫「加入文件」）選「加入文件…」，或把 PDF、Word、PowerPoint、圖片拖進視窗。純文字、Markdown 要從「加入文件…」選（拖進來的 txt 會當成逐字稿、md 會當成筆記）。"),
            L.T("整理會議紀錄、提問時，文件讀出來的文字會一起送給整理工具，幫忙看懂討論、寫對數字和名稱。紀錄還是以會議中講的為準，用到文件的地方會註明出處，會議說的跟文件不一樣時會列成待確認。已經整理好的會議加了文件，按紀錄上方的「重新整理會議紀錄」。"),
            L.T("掃描的 PDF、圖片用 Windows 的文字辨識讀出文字（要有會議語言的辨識：設定 → 時間與語言 → 語言與地區）。一場會議的文件合計最多 4 萬字，太長的只送前面的部分。Keynote、Pages 請先匯出成 PDF。")));
        // 讓 AI 工具讀取會議（本地 MCP，M§44.4、design-windows §11.12）
        column.Children.Add(Section(L.T("讓 AI 工具讀取會議"),
            L.T("Claude Code、Codex、Claude Desktop、Cursor（Grok Build）、GitHub Copilot 等支援 MCP 的 AI 工具可以直接讀拾音的會議：到「設定 → AI 工具」打開「讓 AI 工具讀取會議」，在「加到 AI 工具」找到你用的工具按「加入」（只列出這台電腦上有的）；不用了按那一列的「⋯」選「從…移除」。清單裡沒有的工具用「其他工具」的「複製」，自己貼到那個工具的設定裡。拾音不用開著。"),
            L.T("加好之後在 AI 工具裡直接問，例如「列出我這週的會議」「上週所有會議的待辦有哪些」「找出提到預算的會議，整理成一段給主管」，也可以跟其他工具一起用（把待辦開成工單、寫週報）。回答裡的會議連結點了會打開拾音、跳到那個時間點。"),
            // 修改、刪除（M§133.5、R158）
            L.T("預設只能讀。在「AI 工具可以做的事」選「可以修改」，AI 工具也能幫你改會議紀錄（例如回答待確認）、標題、日期、參與者、資料夾、說話者的名字，或取代聽錯的字；選「可以修改和刪除」還能把會議移到垃圾桶（30 天內可以還原）。改過的會議紀錄可以從版本紀錄復原；正在錄音、轉錄或整理的會議不能改。"),
            L.T("垃圾桶裡的會議、正在錄的會議讀不到。讀到的會議內容會交給那個 AI 工具處理，跟整理會議紀錄一樣會離開這台電腦；關掉開關就讀不到了。")));
        column.Children.Add(Section(L.T("資料與隱私"),
            L.T("錄音、逐字稿和會議紀錄都只存在這台電腦上（%LOCALAPPDATA%\\Shiyin），不會跟著帳號漫遊。"),
            L.T("即時逐字稿、正式轉錄、說話者辨識都在本機進行，不需要網路。"),
            L.T("整理、回答待確認、提問、猜說話者時，會把逐字稿文字、你的筆記、加入的文件讀出來的文字和詞彙表送到你選的整理工具，錄音檔和文件的原始檔不會送出。選「不整理」就完全離線。"),
            L.T("聲紋（說話者的聲音特徵，一組數字，不是錄音）只存在這台電腦，不會放進匯出的 .shiyin 封包。"),
            L.T("API key 存在 Windows 的認證管理員，不會寫進任何檔案。"),
            // 企業伺服器（R52.1）、拾音雲端（R136.9）：登入了才寫，沒登入的人照原本的說明
            AppHost.Current.Enterprise.Kind switch
            {
                EnterpriseKind.Cloud => L.T("登入拾音雲端時：選「用拾音雲端轉錄」才會把錄音上傳到拾音雲端轉錄和辨識說話者，轉完就刪，聲紋不存在伺服器；選拾音雲端整理時，逐字稿送到拾音雲端整理。帳號、用量（分鐘、次數，不含會議內容）存在拾音雲端。"),
                // 公司關掉伺服器轉錄（R50.9）：錄音不會上傳
                EnterpriseKind.Company when !AppHost.Current.Enterprise.Transcribes => L.T("登入公司的企業伺服器時：公司的伺服器沒有提供轉錄，錄音在這台電腦上轉錄、辨識說話者，不會上傳；選「公司」整理時，逐字稿送到公司的伺服器，由公司選的模型整理（公司機房裡的模型，或公司接的 AI 服務）。公司的後台只看得到用量的數字（幾分鐘、幾次），看不到會議內容。你分享的會議存在公司的伺服器，直到你停止分享或到期。"),
                EnterpriseKind.Company => L.T("登入公司的企業伺服器時：錄音會上傳到公司自己的伺服器轉錄和辨識說話者，不經過其他雲端服務，轉完就刪，聲紋不存在伺服器；選「公司」整理時，逐字稿送到公司的伺服器，由公司選的模型整理（公司機房裡的模型，或公司接的 AI 服務）。公司的後台只看得到用量的數字（幾分鐘、幾次），看不到會議內容。你分享的會議存在公司的伺服器，直到你停止分享或到期。"),
                _ => null,
            },
            // 匿名使用統計（M§30.5）：有統計網址的版本才寫
            AppHost.Current.Usage.IsOffered ? L.T("每天送一份匿名的使用統計（版本、系統、錄音和轉錄的分鐘數、用了哪些功能和設定、失敗的次數和種類），不含任何會議內容。在設定 → 一般可以關掉。") : null));
        column.Children.Add(Section(L.T("快捷鍵"),
            L.F("%@：%@", "Ctrl+R", L.T("開始或停止錄音")),
            L.F("%@：%@", "Ctrl+Alt+Shift+R", L.T("在其他 app 裡也能開始或停止錄音（可以在設定 → 錄音關掉）")),
            L.F("%@：%@", "Ctrl+Shift+P", L.T("暫停或繼續錄音")),
            L.F("%@：%@", "Ctrl+B", L.T("錄音中標記重點")),
            L.F("%@：%@", "Ctrl+Alt+Shift+B", L.T("錄音中在其他 app 裡也能標記重點")),
            L.F("%@：%@", "Ctrl+Shift+M／Ctrl+Alt+Shift+M", L.T("錄音中暫停或繼續錄麥克風（Ctrl+Alt+Shift+M 在其他 app 裡也能按）")),  // l10n-skip：只有快捷鍵
            L.F("%@：%@", "Ctrl+O", L.T("匯入")), L.F("%@：%@", "Ctrl+Shift+O", L.T("從網址匯入")), L.F("%@：%@", "Ctrl+E", L.T("匯出")),
            L.F("%@：%@", L.T("空白鍵"), L.T("播放或暫停")),
            L.F("%@：%@", "Ctrl+1～Ctrl+3", L.T("切換紀錄、逐字稿、提問")),  // l10n-skip
            L.F("%@：%@", "Ctrl+F", L.T("搜尋逐字稿（在「逐字稿」）")),
            L.F("%@：%@", "F3／Shift+F3", L.T("搜尋逐字稿時跳到下一個、上一個（也可以按 Enter、Shift+Enter）")),  // l10n-skip：只有快捷鍵
            L.F("%@：%@", "Ctrl+＋／Ctrl+－", L.T("放大、縮小會議內容的文字")),  // l10n-skip：只有快捷鍵
            L.F("%@：%@", "Ctrl+0", L.T("會議內容的文字回到實際大小"))));
        window.Content = Ui.WindowBackground(Ui.Scroll(new ReadingColumn(column, 680), 36));
        return window;
    }

    // MARK: 回報問題（M§21.9、R19.7）：先讓使用者看會附上的資訊，按「在 GitHub 回報」才打開瀏覽器

    public static Window Report(AppHost host)
    {
        var window = new Window { Title = L.T("回報問題") };
        var text = ProblemReport.Text(host.Db, host.Settings, SystemInfo.Collect(host.Version, host.Version, host.Gpu.WhisperBackend(Whisper.WhisperEngine.GpuDevice)),
            host.Enterprise.Account, host.Enterprise.IsSignedIn);
        // AcceptsReturn 要在 Text 之前設：單行的 TextBox 設 Text 時只留第一行
        var content = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = text, IsReadOnly = true, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(content, L.T("回報問題"));
        var copied = Ui.Text("", 13, color: Ui.Secondary);
        var buttons = Ui.Row(8,
            Ui.Button(L.T("關閉"), window.Close),
            // 「複製」在範本是 Duplicate，這裡是 Copy（說明文字也寫 "Copy"）
            Ui.Button(MeetingLanguages.Ui("複製", "Copy"), () => { Copy.Text(text); copied.Text = L.T("已複製"); }),
            Ui.Button(L.T("在 GitHub 回報"), () => { Shell.OpenUrl(ProblemReport.Url(text)); window.Close(); }, accent: true));
        var grid = new Grid { Padding = new Thickness(20), RowSpacing = 12 };
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            grid.RowDefinitions.Add(new RowDefinition { Height = h });
        grid.Children.Add(Ui.Heading(L.T("回報問題"), MeetingLanguage.Zh, 20));
        var intro = Ui.Text(L.T("按「在 GitHub 回報」會用瀏覽器打開新的 issue，並帶入下面的內容，你可以在瀏覽器裡修改後再送出。內容只有版本、環境和錯誤的種類，不包含會議內容、檔名或 API key。沒有 GitHub 帳號的話，可以按「複製」用其他方式寄給維護的人。"), 13, color: Ui.Secondary);
        Grid.SetRow(intro, 1);
        grid.Children.Add(intro);
        Grid.SetRow(content, 2);
        grid.Children.Add(content);
        var bar = Ui.Bar(copied, null, buttons);
        Grid.SetRow(bar, 3);
        grid.Children.Add(bar);
        window.Content = Ui.WindowBackground(grid);
        return window;
    }

    // MARK: 關於拾音（R13.1、R27 R13.1）：版本、用到的軟體和模型；完整的授權條款很長（約 80 萬字元），用預設的文字編輯器打開

    /// <summary>scripts/windows/make-third-party-licenses.py 產生，安裝資料夾裡也是這個檔名</summary>
    public static string LicensesPath => Path.Combine(AppContext.BaseDirectory, "Third-Party Licenses.txt");

    public static Window About(AppHost host)
    {
        var window = new Window { Title = L.T("關於拾音") };
        var licenses = File.Exists(LicensesPath) ? File.ReadAllText(LicensesPath) : null;
        // 開頭的清單到第一段條文前（「====」那一行）
        var end = licenses?.IndexOf("\n" + new string('=', 80), StringComparison.Ordinal) ?? -1;
        var summary = licenses is null ? L.T("找不到授權條款的檔案，請重新安裝拾音。") : end > 0 ? licenses[..end].TrimEnd() : licenses;
        var full = Ui.Button(L.T("完整的授權條款"), () => Shell.OpenFile(LicensesPath));
        full.IsEnabled = licenses is not null;
        var grid = new Grid { Padding = new Thickness(24), RowSpacing = 14 };
        foreach (var h in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            grid.RowDefinitions.Add(new RowDefinition { Height = h });
        grid.Children.Add(Ui.Column(4,
            Ui.Heading(L.T("拾音"), MeetingLanguage.Zh, 26),
            Ui.Text(L.F("版本 %@", host.Version), 14, color: Ui.Secondary),
            Ui.Text(L.T("拾音是 AGPL-3.0 授權的開源軟體，不提供任何保證，原始碼在 GitHub。用到下列軟體和模型："), 13, color: Ui.Secondary)));
        var list = new ScrollViewer { Content = new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 12 } };
        Grid.SetRow(list, 1);
        grid.Children.Add(list);
        var buttons = Ui.Bar(Ui.Row(8, Ui.Button("GitHub", () => Shell.OpenUrl(ProblemReport.RepositoryUrl)), full), null,  // l10n-skip
            Ui.Button(L.T("關閉"), window.Close, accent: true));
        Grid.SetRow(buttons, 2);
        grid.Children.Add(buttons);
        window.Content = Ui.WindowBackground(grid);
        return window;
    }

    // MARK: 問所有會議（M§21.8）：可以一邊看會議一邊問；出處點了打開那場會議

    public static Window AskAll(AppHost host, MainWindow main)
    {
        var window = new Window { Title = L.T("問所有會議") };
        var input = new TextBox { PlaceholderText = L.T("問所有會議，例如：寄信的機制最後怎麼決定的？"), TextWrapping = TextWrapping.Wrap };
        // 打到一半的字：關掉視窗再打開還在（R160.22、M§140）
        var draft = new AskDrafts.Field(host.Ask.Drafts, () => input.Text, text => input.Text = text);
        draft.Show(AskDrafts.All);
        input.TextChanged += (_, _) => draft.Save();
        Reuse.RedrawsTextOnThemeChange(input);
        var scope = AskScope.All;
        var list = new StackPanel { Spacing = 18, Padding = new Thickness(24) };
        var scroll = new ScrollViewer { Content = Ui.Page(list) };   // 視窗拉得很寬時同主視窗的內容欄（R175、W§11.93）
        // 這個視窗的提問（M§136.4）：正在回答的卡片、失敗的那一題、停止時放回輸入框的問題；出字時跟著捲
        var flow = new AskFlow(host);
        var follow = new AskFollow();
        follow.Attach(scroll);
        // 問到哪一步（R133.2、M§107）：想要找什麼、找到幾場正在整理回答
        AskPhase? phase = null;
        var scopes = new SelectorBar();
        foreach (var s in Enum.GetValues<AskScope>())
            if (s != AskScope.Folder || main.State.FolderFilter is not null)
                scopes.Items.Add(new SelectorBarItem { Text = s.Label(), Tag = s, IsSelected = s == scope });
        // 範圍的分頁同會議頁的文字按鈕樣子（R128.6）
        Ui.QuietTabs(scopes);
        scopes.SelectionChanged += (_, _) => { if (scopes.SelectedItem?.Tag is AskScope s) scope = s; Ui.QuietTabs(scopes); };
        string? Title(long id) => main.State.Meetings.FirstOrDefault(m => m.Id == id)?.Meeting.DisplayTitle;
        Meeting? MeetingOf(long id) => main.State.Meetings.FirstOrDefault(m => m.Id == id)?.Meeting;
        void OpenCitation(long id, string time)
        {
            main.Reveal(id);
            main.State.SetTab(DetailTab.Transcript);
            if (TimeFormat.Seconds(time) is double s) host.Player.Seek(s, play: false);
        }
        // 回答上方的「N 場會議」（R133.1）：不在垃圾桶的才列，點了打開那場、停在紀錄
        void OpenMeeting(long id)
        {
            App.Current.ShowMain();
            main.Reveal(id);
            main.State.SetTab(DetailTab.Summary);
        }
        // 重新回答、例子、「提問」不能按的原因（正在回答、整理工具不能用）
        string? Blocked() => AskSuggestions.BlockedReason(host.Ask.UnavailableReason, flow.Busy || host.Ask.Busy);
        void Reanswer(Data.QuestionRecord record)
        {
            if (Blocked() is not null || record.Id is not long id) return;
            // 原本的範圍和資料夾（記在回答裡；舊的紀錄沒記時用現在選的），那個資料夾刪掉了、沒選資料夾時用所有會議（同 Mac）
            var s = record.Scope switch { "folder" => AskScope.Folder, "recent" => AskScope.Recent, _ => AskScope.All };
            long? folder = null;
            if (s == AskScope.Folder)
            {
                folder = Shiyin.Notes.AskPrompt.Answer.Decode(record.Answer)?.Folder ?? main.State.FolderFilter;
                if (host.Db.FolderById(folder) is null) { s = AskScope.All; folder = null; }
            }
            Submit(record.Question, id, s, folder);
        }
        void Delete(Data.QuestionRecord record)
        {
            if (record.Id is not long id || flow.Run?.Replacing == id) return;
            host.Db.DeleteQuestion(id);
            Render();
        }
        void Retry()
        {
            if (flow.Failure is not { } failure || Blocked() is not null) return;
            flow.ClearFailure();
            Submit(failure.Run.Question, failure.Run.Replacing, failure.Run.Scope, failure.Run.Folder);
        }
        string PhaseText() => phase is AskPhase.Answering a
            ? a.Count == 0 ? L.F("用%@找過，沒有相關的會議", AskTab.WordList(a.Words))
                : L.F("用%@找到 %lld 場會議，正在用 %@ 整理回答…", AskTab.WordList(a.Words), (long)a.Count, host.Settings.Provider.ShortLabel())
            : L.T("正在想要找什麼…");
        void Render()
        {
            list.Children.Clear();
            if (flow.Restore is { } restore)
            {
                draft.PutBack(restore);
                flow.Restore = null;
            }
            var records = host.Db.Questions(null);
            var failure = flow.Failure;
            if (records.Count == 0 && !flow.Busy && failure is null)
                list.Children.Add(Ui.Column(10,
                    Ui.Text(L.T("拾音會先找出相關的會議片段，再請整理工具回答，回答附上是哪一場會議、哪個時間點。"), color: Ui.Secondary),
                    // 例子做成可以點的問題（R160.10）
                    AskTab.Suggestions(AskSuggestions.ForAll, Blocked(), q => Submit(q))));
            var last = records.LastOrDefault()?.Id;
            foreach (var record in records)
            {
                if (flow.Busy && flow.Run?.Replacing == record.Id && flow.Card is { } replacing) replacing.MoveTo(list);
                else if (failure is { } f && f.Run.Replacing == record.Id) list.Children.Add(AskCards.FailedCard(f.Run.Question, f.Message, Retry, Blocked()));
                else list.Children.Add(AskTab.QuestionCard(record, Title, _ => { }, OpenCitation, MeetingOf, OpenMeeting,
                    actions: new AskCardActions(Reanswer, Delete, Blocked), isLast: record.Id == last));
            }
            if (flow.Busy && flow.Run?.Replacing is null && flow.Card is { } card)
            {
                card.MoveTo(list);
                card.UpdateStatus();
                follow.Follow(scroll, card.Root, list);
            }
            else
            {
                if (failure is { } f && f.Run.Replacing is null) list.Children.Add(AskCards.FailedCard(f.Run.Question, f.Message, Retry, Blocked()));
                if (!flow.Busy) scroll.ChangeView(null, double.MaxValue, null, true);
            }
        }
        flow.Changed += () => Ui.Guard(Render);
        // suggested：點了的例子（R160.10）、重新回答、重試的問題；null 是輸入框裡的字。replacing：重新回答時換掉哪一題
        // folderOverride：重新回答、重試時用原本的資料夾（null 用現在選的）
        void Submit(string? suggested = null, long? replacing = null, AskScope? scopeOverride = null, long? folderOverride = null)
        {
            var question = (suggested ?? input.Text).Trim();
            // 同時只問一題：錄音中問的那一題還在回答時不送（M§129.1）
            if (question.Length == 0 || Blocked() is not null) return;
            if (suggested is null) input.Text = "";
            var s = scopeOverride ?? scope;
            var folder = folderOverride ?? main.State.FolderFilter;
            phase = new AskPhase.Keywords();
            follow.Following = true;
            flow.Start(new AskRun { Question = question, Replacing = replacing, Scope = s, Folder = folder }, (run, token) =>
            {
                void Report(AskPhase p) => window.DispatcherQueue.TryEnqueue(() => { if (flow.Run == run && !token.IsCancellationRequested) { phase = p; Ui.Guard(() => flow.Card?.UpdateStatus()); } });
                return host.Ask.AskAll(question, s, folder, token, Report, run);
            }, (run, stop) =>
            {
                var card = new StreamingCard(run.Question, null, run.StartedAt, PhaseText, stop,
                    (panel, answer) => AskTab.AnswerBody(panel, answer, true, Title, _ => { }, OpenCitation, MeetingOf, OpenMeeting));
                card.Grew = () => follow.Follow(scroll, card.Root, list);
                return card;
            });
        }
        input.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { Submit(); e.Handled = true; } };
        void Clear() => _ = Dialogs.ClearQuestions(window, host, null, Render);
        var head = Ui.Bar(Ui.Heading(L.T("問所有會議"), MeetingLanguage.Zh, 20), null, scopes);
        head.Padding = new Thickness(24, 14, 24, 14);
        var (bar, _) = AskTab.InputBar(input, () => Submit(), Clear, host, window);
        var grid = new Grid();
        foreach (var h in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            grid.RowDefinitions.Add(new RowDefinition { Height = h });
        grid.Children.Add(Ui.Page(head));
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        Grid.SetRow(bar, 2);
        grid.Children.Add(bar);
        // 整理工具的狀態變了（開著這個視窗去設定、登入）：回到這個視窗時重建輸入列。輸入列只在建的時候看能不能問，
        // 不重建的話一直寫舊的原因、「提問」停用，要關掉重開（2026-12-06 虛擬機）
        var barReason = host.Ask.UnavailableReason;
        // 原本在框裡打字的，重建後焦點還給它（design-windows §11.90）；activating：在 Activated 裡重建的，等 WinUI 啟用時還焦點的那一下
        void RebuildBar(bool activating = false)
        {
            barReason = host.Ask.UnavailableReason;
            var (fresh, _) = AskTab.InputBar(input, () => Submit(), Clear, host, window, activating);
            grid.Children.Remove(bar);
            bar = fresh;
            Grid.SetRow(bar, 2);
            grid.Children.Add(bar);
            Reuse.RestoreFocus(input);
            // 空白時的例子也跟著換能不能按（R160.10）
            Render();
        }
        window.Activated += (_, e) => Ui.Guard(() =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated || host.Ask.UnavailableReason == barReason) return;
            RebuildBar(activating: true);
        });
        // 換了深淺色：輸入框、送出的顏色是建的時候給的（AskComposer），重建（同會議頁的 inputBarKey 帶 Ui.ThemeKey）
        //（主視窗的 ActualThemeChanged 不一定先來：同設定視窗，自己先 Ui.SetTheme）
        // 上面的範圍（所有會議｜最近 30 天）的字色是給的時候決定的，也重給（design-windows §11.90：淺色換深色後是深字，幾乎看不到）
        grid.ActualThemeChanged += (_, _) => Ui.Guard(() => { Ui.SetTheme(grid.ActualTheme); Ui.QuietTabs(scopes); RebuildBar(); });
        // 對比主題開關、換一個對比主題（ActualTheme 不會變）：同樣重給（同主視窗、設定視窗，design-windows §11.3）
        Ui.OnContrastChanged(grid, () => { Ui.QuietTabs(scopes); RebuildBar(); });
        window.Content = Ui.WindowBackground(grid);
        Render();
        return window;
    }
}

/// <summary>
/// 偵測到會議、沒有通知權限時的提醒（同 Mac 的 MeetingPromptPanel）：不搶焦點的小視窗，右下角，30 秒後自己收起
/// </summary>
public sealed class MeetingPromptWindow : Window
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(30) };
    /// <summary>null：定時停止的倒數（R110.3）</summary>
    public MeetingDetector.Prompt? Prompt { get; }

    public MeetingPromptWindow(AppHost host, MeetingDetector.Prompt? prompt)
    {
        Prompt = prompt;
        Title = L.T("拾音");
        string message;
        var buttons = Ui.Row(8);
        void Do(Action action) { Close(); action(); }
        if (prompt is null)
        {
            // 定時停止的倒數（R110.3、M§84）：寫同一句、不倒數（同 Mac 的浮動視窗）
            message = IslandWindow.StopTimerText((int)host.Recorder.StopCountdownSeconds);
            buttons.Children.Add(Ui.Button(L.T("繼續錄"), () => Do(() => host.Recorder.SetStopTimer(null))));
            buttons.Children.Add(Ui.Button(L.T("停止並轉錄"), () => Do(host.Recorder.Stop), accent: true));
        }
        else if (prompt is MeetingDetector.Prompt.Start)
        {
            message = L.F("%@ 正在開會，要開始錄音嗎？", prompt.App.Name);
            buttons.Children.Add(Ui.Button(L.T("這次不用"), () => Do(() => { })));
            buttons.Children.Add(Ui.Button(L.T("不要再提醒這個 app"), () => Do(() => host.Detector.Mute(prompt.App.Id))));
            buttons.Children.Add(Ui.Button(L.T("開始錄音"), () => Do(() => host.Controller.StartRecording(null)), accent: true));
        }
        else
        {
            // 會議結束在倒數時（R95、M§69）寫同一句、不倒數（同 Mac 的浮動視窗）；兩個按鈕都取消倒數
            message = host.MeetingEnd.Active ? L.F("會議好像結束了，%lld 秒後自動停止錄音", (long)host.MeetingEnd.Seconds) : L.T("會議好像結束了，要停止錄音嗎？");
            buttons.Children.Add(Ui.Button(L.T("繼續錄"), () => Do(host.MeetingEnd.Cancel)));
            buttons.Children.Add(Ui.Button(L.T("停止並轉錄"), () => Do(() => { host.MeetingEnd.Cancel(); host.Recorder.Stop(); }), accent: true));
        }
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Content = Ui.WindowBackground(new Border { Padding = new Thickness(16), Child = Ui.Column(12, Ui.Text(message, 14), buttons) });
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }
        timer.Tick += (_, _) => Close();
        Closed += (_, _) => timer.Stop();
    }

    /// <summary>右下角、不搶焦點</summary>
    public void Show()
    {
        var area = DisplayArea.Primary.WorkArea;
        var scale = WindowPlacement.Scale(this);
        WindowPlacement.FollowTheme(this);
        WindowCapture.Track(this);
        int w = (int)(400 * scale), h = (int)(160 * scale), margin = (int)(20 * scale);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + area.Width - w - margin, area.Y + area.Height - h - margin, w, h));
        AppWindow.Show(activateWindow: false);
        timer.Start();
    }
}
