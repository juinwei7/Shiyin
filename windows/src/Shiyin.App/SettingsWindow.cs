using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Shiyin.Data;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Platform;
using Shiyin.Services;
using Shiyin.Services.Capture;
using Shiyin.Services.Mcp;
using Shiyin.Transcribe;
using Shiyin.Whisper;

namespace Shiyin.App;

/// <summary>
/// 設定視窗（R108、M§82、design-windows §11.41）：左邊導覽（NavigationView）十一頁分四組、上方搜尋，右邊那一頁（標題、捲動的內容）。
/// 原本四頁的段落照搬（R108.6），設定存在 SHIYIN_HOME\settings.json，改了馬上生效；上次停在哪一頁存在 settingsPage
/// </summary>
public sealed class SettingsWindow : Window
{
    readonly AppHost host;
    readonly NavigationView nav;
    readonly AutoSuggestBox search;
    readonly Dictionary<string, NavigationViewItem> items = [];
    /// <summary>組和組之間的分隔線，跟著後面那一組（第 1～3 組）</summary>
    readonly List<(NavigationViewItemSeparator Line, int Group)> separators = [];
    readonly TextBlock heading = Ui.Text("", 24, bold: true, wrap: false);
    readonly Border body = new();
    readonly Grid root = new();
    string current;

    public SettingsWindow(AppHost host)
    {
        this.host = host;
        Title = L.T("設定");
        // R108.5：比原本的四頁（760×640）大、可以拉大；最小同 Mac（720×500）
        WindowPlacement.Center(this, 900, 660);
        WindowPlacement.MinimumSize(this, 720, 500);
        current = SettingsPages.Stored(S);
        search = new AutoSuggestBox { PlaceholderText = L.T("搜尋設定"), QueryIcon = new SymbolIcon(Symbol.Find) };
        AutomationProperties.SetName(search, L.T("搜尋設定"));
        // 打字留下名稱或關鍵字對得上的頁面，只剩一頁時直接選它（R108.4）；Enter 選第一頁
        search.TextChanged += (_, _) => Filter();
        search.QuerySubmitted += (_, _) => { if (ListedPages().FirstOrDefault() is { } first) Select(first); };
        nav = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left, IsPaneToggleButtonVisible = false, IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false, IsTitleBarAutoPaddingEnabled = false, AlwaysShowHeader = false, OpenPaneLength = 248, AutoSuggestBox = search,
            // ↑ ↓ 換頁（同 Windows 設定、Mac 的側欄）；預設只移焦點，要再按 Enter 或空白鍵
            SelectionFollowsFocus = NavigationViewSelectionFollowsFocus.Enabled,
        };
        for (var g = 0; g < SettingsPages.Groups.Count; g++)
        {
            if (g > 0)
            {
                var line = new NavigationViewItemSeparator();
                separators.Add((line, g));
                nav.MenuItems.Add(line);
            }
            foreach (var id in SettingsPages.Groups[g])
            {
                var item = new NavigationViewItem { Content = SettingsPages.Title(id), Tag = id, Icon = new FontIcon { Glyph = Look(id).Glyph } };
                AutomationProperties.SetName(item, SettingsPages.Title(id));
                items[id] = item;
                nav.MenuItems.Add(item);
            }
        }
        ColorIcons();
        nav.SelectedItem = items[current];
        nav.SelectionChanged += (_, e) => { if (e.SelectedItem is NavigationViewItem { Tag: string id }) Select(id); };
        // 右邊：標題固定在上面，下面的內容捲動（同 Windows 設定）
        heading.Margin = new Thickness(28, 20, 28, 10);
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.Children.Add(heading);
        Grid.SetRow(body, 1);
        page.Children.Add(body);
        nav.Content = page;
        // 導覽的底色同主視窗的側欄（淺色 #F7F7F7、深色 #2B2B2B），右邊是 NavigationView 自己的內容層（左上角圓角、細框）
        root.Children.Add(nav);
        Content = Ui.SidebarBackground(Ui.InterfaceLanguage(root));
        // 開著設定時換了深淺色、對比主題：圖示的顏色、這一頁重畫
        root.ActualThemeChanged += (_, _) => { Ui.SetTheme(root.ActualTheme); ColorIcons(); Show(); };
        root.Loaded += (_, _) =>
        {
            ColorIcons();   // 放進視窗之前 ActualTheme 不一定是視窗的
            // 記住的頁面在導覽的下面（視窗矮、150% 縮放時「檢查與更新」在捲動範圍外）：捲到看得到選到的那一項
            items[current].StartBringIntoView();
        };
        Ui.OnContrastChanged(root, () => { ColorIcons(); Show(); });
        // 服務的事件在視窗關掉時都要取消訂閱：設定視窗每次打開都是新的，不取消的話關掉的視窗一直被留著，
        // 模型下載時（每 0.25 秒一次事件）每個關掉的視窗都在重畫整頁，開關越多次越卡
        Action<ModelStore.Model> modelsChanged = _ => host.Post(ModelsChanged);
        // 企業伺服器、拾音雲端的登入狀態變了（登入、失效、登出、雲端的帳號資料）：整理工具的選單、正式轉錄的選單、AI 工具（公司可以關掉）
        Action enterpriseChanged = () => host.Post(() => { if (current is "enterprise") Update(always: true); else if (current is "provider" or "transcription" or "ai") Update(); });
        // 更新的進度、結果：只重畫更新那一塊（整頁重畫會捲回頂端）
        Action? updaterChanged = host.Updater is { } updater ? () => host.Post(() => { if (current == "status") FillUpdate(updater); }) : null;
        // 雲端紀錄的狀態（開關、同步的結果）：帳號頁跟著重畫
        Action cloudChanged = () => host.Post(() => { if (current == "enterprise") Update(); });
        host.Models.Changed += modelsChanged;
        // 下載速度（R159、design-windows §11.81）：卡住時沒有進度事件、速度不會降，有模型在下載時每秒看一次
        var speedTimer = DispatcherQueue.CreateTimer();
        speedTimer.Interval = TimeSpan.FromSeconds(1);
        speedTimer.Tick += (_, _) =>
        {
            if (current is "models" && Enum.GetValues<ModelStore.Model>().Any(m => host.Models.StateOf(m) is ModelStore.State.Downloading)) ModelsChanged();
        };
        speedTimer.Start();
        afterTyping = new AfterTyping(() => body, () => Update());
        host.Enterprise.Changed += enterpriseChanged;
        host.Cloud.StateChanged += cloudChanged;
        // 帳號頁的登入中、登入失敗（R136.3）
        AccountSignIn.Changed += AccountChanged;
        if (updaterChanged is not null) host.Updater!.Changed += updaterChanged;
        Closed += (_, _) =>
        {
            speedTimer.Stop();
            afterTyping.Stop();
            host.Models.Changed -= modelsChanged;
            host.Enterprise.Changed -= enterpriseChanged;
            host.Cloud.StateChanged -= cloudChanged;
            AccountSignIn.Changed -= AccountChanged;
            if (updaterChanged is not null) host.Updater!.Changed -= updaterChanged;
            FlushTemplate();
        };
        Show();
    }

    /// <summary>
    /// 側欄的圖示（同 Windows 11 設定：彩色的圖示，沒有底色的方塊）：Segoe Fluent Icons 的字對應 Mac 的 SF Symbol，顏色是 Mac 的那一色，
    /// 淺色調深、深色調亮（在側欄的底色上對比 3.8:1 以上）。對比主題時不上色，跟著項目的文字顏色（選到、滑過時是反白的字）
    /// </summary>
    static (string Glyph, uint Light, uint Dark) Look(string id) => id switch
    {
        "provider" => ("\uE8BD", 0x7B49C9, 0xA585E8),        // Message（同引導的「整理成紀錄」）；Mac sparkles、紫
        "templates" => ("\uE8A5", 0xC0650E, 0xF5A04D),       // Document；doc.text.fill、橘
        "recording" => ("\uE720", 0xD13438, 0xF06A6A),       // Microphone；mic.fill、紅
        "transcription" => ("\uE9D9", 0x1F6FD8, 0x5C9BF5),   // Diagnostic（波形）；waveform、藍
        "models" => ("\uEDA2", 0x6E7079, 0xA3A5AD),          // HardDrive；internaldrive.fill、灰
        "speakers" => ("\uE716", 0x0E8A8F, 0x3CC4C9),        // People；person.2.fill、青
        "glossary" => ("\uE82D", 0x8A5D36, 0xC29A72),        // Dictionary；character.book.closed.fill、棕
        "general" => ("\uE713", 0x6E7079, 0xA3A5AD),         // Setting；gearshape.fill、灰
        "ai" => ("\uEA86", 0x4F4FCF, 0x8C8CEB),              // Puzzle；puzzlepiece.extension.fill、靛
        "enterprise" => ("\uE77B", 0x4A6890, 0x8AA3C7),      // Contact（帳號，R136.5）；person.crop.circle.fill、藍灰
        _ => ("\uE895", 0x23884A, 0x4CC777),                 // Sync（同 Windows Update）；checkmark.seal.fill、綠
    };

    void ColorIcons()
    {
        foreach (var (id, item) in items)
        {
            if (item.Icon is not FontIcon icon) continue;
            if (Ui.HighContrast) { icon.ClearValue(IconElement.ForegroundProperty); continue; }
            var (_, light, dark) = Look(id);
            icon.Foreground = new SolidColorBrush(Ui.HexColor((root.ActualTheme == ElementTheme.Dark ? dark : light).ToString("X6")));
        }
    }

    /// <summary>換到這一頁、記住（R108.5）</summary>
    void Select(string id)
    {
        if (!items.TryGetValue(id, out var item)) return;
        SettingsPages.Remember(S, id);
        var changed = id != current;
        current = id;
        if (!ReferenceEquals(nav.SelectedItem, item)) nav.SelectedItem = item;
        if (changed)
        {
            Show();
            // 從別的地方指定頁面（App.ShowSettings、搜尋只剩一項）：導覽捲到看得到那一項
            if (item.IsLoaded) item.StartBringIntoView();
        }
    }

    /// <summary>搜尋（R108.4）：留下對得上的頁面，分隔線只留在兩組看得到的項目中間；只剩一頁時直接選它</summary>
    void Filter()
    {
        var found = SettingsPages.Find(search.Text);
        var wasHidden = items[current].Visibility == Visibility.Collapsed;
        foreach (var (id, item) in items) item.Visibility = found.Contains(id) ? Visibility.Visible : Visibility.Collapsed;
        // 選到的那一項藏起來過：再出現時 NavigationView 的選取條（左邊那一小條）不見了（2026-11-17 虛擬機），排好之後重新選一次
        if (wasHidden && found.Contains(current))
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (items[current].Visibility != Visibility.Visible) return;
                nav.SelectedItem = null;
                nav.SelectedItem = items[current];
            });
        var shownBefore = false;
        for (var g = 0; g < SettingsPages.Groups.Count; g++)
        {
            var any = SettingsPages.Groups[g].Any(found.Contains);
            foreach (var (line, group) in separators)
                if (group == g) line.Visibility = any && shownBefore ? Visibility.Visible : Visibility.Collapsed;
            shownBefore |= any;
        }
        if (search.Text.Trim().Length > 0 && found.Count == 1) Select(found[0]);
    }

    List<string> ListedPages() => [.. SettingsPages.All.Where(id => items[id].Visibility == Visibility.Visible)];

    /// <summary>重畫目前這一頁</summary>
    public void Refresh() => Show();

    void AccountChanged() => host.Post(() => { if (current == "enterprise") Update(always: true); });

    /// <summary>打開某一頁：十一頁的代號、0～10、4.8 以前的頁名（Resolve）。認不得就不換</summary>
    public void Open(string name)
    {
        if (SettingsPages.Resolve(name) is { } id) Select(id);
    }

    /// <summary>DEBUG 的 state：目前的頁面、搜尋的字、側欄看得到的頁面</summary>
    public string CurrentPage => current;
    public string SearchText => search.Text;
    public List<string> VisiblePages => ListedPages();

    /// <summary>DEBUG 的 settingssearch：等於在搜尋框打字（AutoSuggestBox 的 TextChanged 晚一點才發，這裡先篩，回傳的才是篩好的）</summary>
    public void Search(string text)
    {
        search.Text = text;
        Filter();
    }

    /// <summary>下載中的模型那幾列：進度條、下面的大小和速度</summary>
    readonly Dictionary<ModelStore.Model, (ProgressBar Bar, TextBlock Caption)> downloading = [];
    /// <summary>畫這一頁時的 <see cref="ModelsKey"/></summary>
    string modelsKey = "";

    /// <summary>模型的狀態，不含下載的進度（加上停用「刪除…」、出現鏡像提示的原因）：一樣就只換數字</summary>
    string ModelsKey() => string.Join("\n", Enum.GetValues<ModelStore.Model>().Select(host.Models.StateOf)
            .Select(state => state is ModelStore.State.Downloading { Total: > 0 } ? "downloading" : state.ToString()))
        + $"\n{host.Models.ConnectivityFailed} {host.Runner.Running(JobLane.Transcribe) is not null} {host.Recorder.IsRecording}";

    /// <summary>
    /// 模型有動靜：下載中每 0.25 秒一次進度，只換數字，狀態變了（下載好、暫停、出錯）才重畫這一頁。每次都整頁重畫的話，
    /// 按下到放開之間「暫停」被換掉就沒反應、下拉選單一打開就被收掉、剛好這時按 Tab 會跳回第一顆（2026-12-30 虛擬機）
    /// </summary>
    void ModelsChanged()
    {
        if (current is not ("models" or "transcription")) return;
        if (ModelsKey() != modelsKey) { Update(); return; }
        foreach (var (model, row) in downloading) FillDownload(model, row.Bar, row.Caption);
    }

    void FillDownload(ModelStore.Model model, ProgressBar bar, TextBlock caption)
    {
        if (host.Models.StateOf(model) is not ModelStore.State.Downloading { Total: > 0 } d) return;
        bar.Maximum = d.Total;
        bar.Value = d.Received;
        var size = L.F("%@／%@", Recorder.ByteCount(d.Received), Recorder.ByteCount(d.Total));
        // 下載速度（R159、design-windows §11.81）
        caption.Text = host.Models.Speed(model) is double rate ? L.F("%@・%@", size, DownloadRate.Text(rate)) : size;
    }

    /// <summary>
    /// 背景的事件（登入狀態、模型的狀態、雲端紀錄）：正在打字時打完再換。always：登入中、登入失敗要馬上看到（公司的網址另外記著，不會不見）。
    /// 按著按鈕、選單開著時一律先等：按下到放開之間換掉那一顆就沒反應，選單會被收掉（2026-12-30）
    /// </summary>
    void Update(bool always = false)
    {
        if (Reuse.InHand(body) || !always && Reuse.IsTyping(body)) { afterTyping?.Wait(); return; }
        Show();
    }

    /// <summary>畫面上的這一頁：代號、換內容的那一格、重畫時的焦點</summary>
    (string Id, Border Holder, RepaintFocus Focus)? onScreen;
    AfterTyping? afterTyping;
    /// <summary>貼了還沒按「儲存 key」的 API key：重畫時放回去，只在這個視窗的記憶體裡</summary>
    (LLMProvider Provider, string Text)? typedKey;

    // 每一頁的段落（R108.6：原本四頁的段落照搬，項目、存的鍵、說明文字不變）。只有一段的頁面不再放段落標題（同 Mac）
    /// <summary>
    /// 畫目前這一頁。同一頁重畫（按了頁裡的按鈕、背景的事件、換深淺色）只換內容：停在原來的捲動位置、焦點給新的同一顆。
    /// 每次都換一整頁的話，按「新增自訂段落」會跳回最上面、游標跑到「搜尋設定」（2026-12-30 虛擬機，原本就有）
    /// </summary>
    /// <param name="next">重畫後焦點給誰（加了一段：它的輸入框），同 <see cref="RepaintFocus.Run"/></param>
    void Show(Func<FocusState, Control?>? next = null)
    {
        afterTyping?.Stop();
        downloading.Clear();
        modelsKey = ModelsKey();   // 先記再畫：畫到一半又變了，下一次的事件看得出來
        heading.Text = SettingsPages.Title(current);
        if (onScreen is { } same && same.Id == current)
        {
            same.Focus.Run(same.Holder, () => same.Holder.Child = PageContent(current), next);
            return;
        }
        // 靠上：只有一張卡片的頁面（說話者、詞彙表…），卡片照內容的高度，不要被拉到視窗底
        var holder = new Border { Padding = new Thickness(28, 4, 28, 28), Child = PageContent(current), VerticalAlignment = VerticalAlignment.Top };
        var scroll = new ScrollViewer { Content = holder, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        onScreen = (current, holder, new RepaintFocus(this, scroll, item: control => control.Tag is string tag ? () => Reuse.FindTag(scroll, tag) : null));
        body.Child = scroll;
    }

    FrameworkElement PageContent(string id)
    {
        FlushTemplate();   // 換範本、換頁、換深淺色都會重建這一頁
        saveTemplate = null;
        return PageBody(id);
    }

    FrameworkElement PageBody(string id) => id switch
    {
        // 範本原本在整理工具的下面（R44.5、D110），R108.3 自己一頁
        "templates" => Ui.Card(Templates()),
        "recording" => Ui.Column(16, Section(L.T("錄音來源"), RecordingSource()), Section(L.T("提醒與快捷鍵"), Alerts())),
        "transcription" => Ui.Column(16, Section(MeetingLanguages.Ui("轉錄", "Transcription"), Transcription()), Section(L.T("語言"), Languages())),
        // 模型清單原本在「錄音與轉錄 → 轉錄」、儲存空間原本在「進階」
        "models" => MediaToolSection() is { } tool
            ? Ui.Column(16, Section(L.T("模型"), ModelRows()), tool, Section(L.T("儲存空間"), StorageRows()))
            : Ui.Column(16, Section(L.T("模型"), ModelRows()), Section(L.T("儲存空間"), StorageRows())),
        "speakers" => Ui.Card(Speakers()),
        "glossary" => Ui.Card(Glossary()),
        "general" => General(),
        "ai" => Ui.Card(Mcp()),
        // 帳號（R136.5）：原本的企業伺服器那一頁，內容在 AccountViews
        "enterprise" => AccountSettings.Build(host, this),
        "status" => Status(),
        _ => Ui.Card(Provider()),
    };

    AppSettings S => host.Settings;

    static TextBlock Note(string text) => Ui.Text(text, 12, color: Ui.Secondary);

    StackPanel? updateRows;
    TextBlock? updateLabel;
    ProgressBar? updateBar;

    /// <summary>「檢查與更新」的更新那一行：狀態、檢查、下載並更新；下載中加進度條（R10.6、design-windows §14.2，Velopack 只給百分比）</summary>
    void FillUpdate(Updater updater)
    {
        if (updateRows is null) return;
        // 下載中只換百分比：整行重畫的話，焦點會跳到下面的開關（再按空白鍵就改到設定）
        if (updater.Current is Updater.State.Downloading d && updateBar is { IsIndeterminate: false } && updateLabel is not null)
        {
            updateLabel.Text = d.Label;
            updateBar.Value = d.Percent;
            if (updateBar.IsTabStop) AutomationProperties.SetName(updateBar, d.Label);
            return;
        }
        // 第一次畫（Status() 裡）還沒放進視窗，XamlRoot 是 null
        if (updateRows.XamlRoot is null || onScreen is not { } page)
        {
            FillUpdateRows(updateRows, updater);
            return;
        }
        // 按「下載並更新到」之後那顆按鈕不見了：焦點留在這一行（進度條），不要掉到別的設定
        Control? target = null;
        page.Focus.Run(updateRows, () => target = FillUpdateRows(updateRows, updater), _ => target);
    }

    /// <summary>回傳重畫後焦點停在哪：「檢查更新」，下載中是進度條</summary>
    Control? FillUpdateRows(StackPanel updateRows, Updater updater)
    {
        updateRows.Children.Clear();
        updateLabel = Ui.Text(updater.Current.Label, 13, color: updater.Current is Updater.State.Failed ? Ui.Danger : Ui.Secondary);
        var check = Ui.Button(L.T("檢查更新"), () => _ = updater.Check(userInitiated: true));
        check.IsEnabled = updater.Current is not (Updater.State.Downloading or Updater.State.Installing);
        var row = Ui.Row(10, check, updateLabel);
        if (updater.Current is Updater.State.Available a)
            row.Children.Insert(1, Ui.Button(L.F("下載並更新到 %@", a.Version), () => _ = updater.Install(a.Version), accent: true));
        // 背景下載好了（R169.7、M§142.3）
        if (updater.Current is Updater.State.Ready)
            row.Children.Insert(1, Ui.Button(L.T("重新開啟並更新"), () => _ = App.Current.RestartForUpdate(), accent: true));
        updateRows.Children.Add(row);
        updateBar = updater.Current switch
        {
            Updater.State.Downloading p => new ProgressBar { Maximum = 100, Value = p.Percent },
            Updater.State.Installing => new ProgressBar { IsIndeterminate = true },
            _ => null,
        };
        if (updateBar is not null) updateRows.Children.Add(updateBar);
        if (check.IsEnabled || updateBar is null) return check;
        updateBar.IsTabStop = true;
        AutomationProperties.SetName(updateBar, updater.Current.Label);
        return updateBar;
    }

    /// <summary>不跟著「正式轉錄」設定的語言（M§41.3）：「日文和韓文會議改用 Whisper large-v3-turbo（574 MB）。廣東話會議一律用 Qwen3-ASR。」</summary>
    static string OtherEngines()
    {
        var space = MeetingLanguages.Ui("", " ");
        var text = space + L.F("%@會議改用 Whisper large-v3-turbo（574 MB）。", MeetingLanguages.UiNames("turbo"));
        var qwen = MeetingLanguages.UiNames("qwen");
        return qwen.Length == 0 ? text : text + space + L.F("%@會議一律用 Qwen3-ASR。", qwen);
    }

    static FrameworkElement Section(string title, params UIElement[] children)
    {
        var column = Ui.Column(10, Ui.Text(title, 15, bold: true));
        foreach (var c in children) column.Children.Add(c);
        return Ui.Card(column);
    }

    // MARK: 整理工具與金鑰（R6.1）

    FrameworkElement Provider()
    {
        var provider = S.Provider;
        var column = Ui.Column(14);
        // 選單顯示實際用的整理工具；這台電腦沒有 claude、codex、agy 時多「之後再設定」，選它等於清掉設定（R35.3、M§19.6）
        // 沒安裝的 CLI 不能選（R45.3）；目前選的就是它時照樣顯示
        bool Missing(LLMProvider p) => p.CliName() is { } name && !S.HasTool(name);
        // 公司、拾音雲端：登入了、伺服器有提供整理才出現（R51.1、R136.6、M D124；登入在「帳號」那一頁）
        var options = LLMProviders.All.Where(p => p != LLMProvider.Enterprise || host.Enterprise.Account?.Llm == true || p == provider)
            .Select(p => ((LLMProvider?)p, Missing(p) ? L.F("%@（沒有安裝）", p.Label()) : p == LLMProvider.Enterprise ? CompanyLabel() : p.Label())).ToList();
        if (S.DetectedProvider == LLMProvider.None) options.Insert(0, (null, L.T("之後再設定（先不整理）")));
        column.Children.Add(Ui.Combo(options, S.NeedsProviderSetup ? null : provider, p =>
        {
            if (p is { } chosen) ServerUse.Choose(S, chosen);
            else S.Remove(AppSettings.ProviderKey);
            Show();
        }, L.T("整理工具"), p => p is not { } item || !Missing(item) || item == provider));
        // 網址、模型變了要跟著變的：邊打邊就地改。離開那一格才整頁重畫的話，剛點的那一格、那顆按鈕被拆掉：接著貼的 API key 會進到「搜尋設定」，
        // Tab 出不了網址那一格（2026-12-30 虛擬機，一直都有）。離開才就地改也不行：上面的紅字收起來，正在按的「測試整理工具」往上跳，那一下沒按到
        List<Action> follow = [];
        void Follow() { foreach (var update in follow) update(); }
        // 還沒準備好：說原因，設定好之前不會自動整理（R45.3、M§34.3）
        if (provider != LLMProvider.None)
        {
            var notice = Ui.Text("", 12, color: Ui.Danger);
            void Notice() => notice.Visibility = (notice.Text = ProblemNotice(S.SummarizerProblem) ?? "").Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Notice();
            follow.Add(Notice);
            column.Children.Add(notice);
        }

        // 公司：模型由公司的後台決定，這裡只顯示（R51.1）；公司後來才提供整理時，選單就多「公司」（R51.5）
        if (provider == LLMProvider.Enterprise && host.Enterprise.IsSignedIn && host.Enterprise.Account?.Llm == true)
            column.Children.Add(CompanyModels());
        _ = host.Enterprise.RefreshInfo();

        // 只有 Claude 桌面版：說明怎麼裝 Claude Code（R56.2、R56.3）；已經在用別的整理工具的人不顯示
        var claudeHint = (provider == LLMProvider.Claude || S.NeedsProviderSetup) && ClaudeCodeHint.Applies(host);
        if (provider.CliName() is { } cliName)
        {
            // 桌面版附的 codex：寫出來，登入是打開那個 app（R55.3）
            var desktopApp = provider == LLMProvider.Codex ? host.Tools.Find("codex")?.DesktopApp : null;
            var status = Ui.Text(L.T("檢查登入狀態…"), 13, color: Ui.Secondary);
            var login = Ui.Button(desktopApp is not null ? L.F("打開 %@ 登入", desktopApp) : L.F("登入 %@", provider.ShortLabel()), () => CliLogin.Open(host, provider));
            login.Visibility = Visibility.Collapsed;
            // 畫這一頁時還沒裝（選單寫「沒有安裝」、沒有「選擇」）。按「重新檢查」才問的話不準：HasTool 只記 30 秒，可能已經找得到了
            var wasMissing = Missing(provider);
            async void Check(bool userInitiated)
            {
                // async void：沒接到的例外會直接結束 app。查不出來就照「看不出登入狀態」顯示
                try
                {
                    if (userInitiated) host.ForgetTools();
                    if (host.Tools.Find(cliName) is null)
                    {
                        status.Text = provider == LLMProvider.Codex ? L.T("這台電腦沒有安裝 codex：沒有在用 Codex 的話，請改選 API")
                            : provider == LLMProvider.Antigravity ? L.T("這台電腦沒有安裝 agy：沒有在用 Antigravity 的話，請改選 API")
                            : claudeHint ? L.T("這台電腦沒有安裝 Claude Code（命令列版），安裝方法在下面")
                            : L.T("這台電腦沒有安裝 claude：沒有在用 Claude Code 的話，請改選 API");
                        if (userInitiated) Show();
                        return;
                    }
                    var result = await CliLogin.Refresh(provider);
                    if (S.Provider != provider) return;   // 查的時候換了整理工具
                    // 使用者按了「重新檢查」、查到已登入就測一次（R45.3）；打開設定頁時的自動檢查不測（不花額度）
                    // 剛裝好的也重畫：選單的「沒有安裝」、「模型」旁邊的「選擇」要跟著變
                    if (userInitiated && (wasMissing || result is { LoggedIn: true })) { autoTest = result is { LoggedIn: true }; Show(); return; }
                    status.Text = result is null ? L.T("已安裝，看不出登入狀態") : !result.LoggedIn ? L.T("沒有登入") : result.Detail.Length == 0 ? L.T("已登入") : L.F("已登入 %@", result.Detail);
                    status.Foreground = result is null ? Ui.Secondary : result.LoggedIn ? Ui.Celadon : Ui.Danger;
                    login.Visibility = result is { LoggedIn: false } ? Visibility.Visible : Visibility.Collapsed;
                }
                catch (Exception e)
                {
                    Log.Error($"cli login check failed: {e.GetType().Name}");
                    Ui.Guard(() => status.Text = L.T("已安裝，看不出登入狀態"));
                }
            }
            Check(false);
            // 說明長的時候換行（英文的「沒有安裝」會把按鈕擠出畫面）；靠左排，短的時候按鈕還是緊跟在文字後面
            var label = Ui.Text(L.T("狀態"), 13);
            label.VerticalAlignment = status.VerticalAlignment = VerticalAlignment.Center;
            var state = Ui.Bar(label, status, Ui.Row(8, login, Ui.IconButton(Symbol.Refresh, L.T("重新檢查登入狀態"), () => Check(true))));
            state.HorizontalAlignment = HorizontalAlignment.Left;
            column.Children.Add(state);
            if (desktopApp is not null)
                column.Children.Add(Ui.Caption(L.F("使用 %@ 附的 codex（這台電腦沒有另外安裝 Codex CLI）", desktopApp)));
        }
        if (claudeHint)
            column.Children.Add(ClaudeCodeHint.Build(() => { host.ForgetTools(); Show(); }));

        // OpenAI 相容 API 的網址（M§19.3）
        if (provider == LLMProvider.OpenAICompatible)
        {
            var url = new TextBox { Header = L.T("網址"), Text = S.CompatibleBaseUrl, PlaceholderText = "https://api.groq.com/openai/v1" };
            url.TextChanged += (_, _) =>
            {
                if (url.Text == S.CompatibleBaseUrl) return;   // 剛放進畫面時也會來一次
                S.Set(AppSettings.CompatibleBaseUrlKey, url.Text);
                Follow();
            };
            // 左邊那一格是空的、間距照算：用自己的外距，「網址」才跟上下對齊
            var presets = new DropDownButton { Content = L.T("常用"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 0) };
            var menu = new MenuFlyout();
            foreach (var (name, address) in OpenAICompatibleApi.Presets)
                menu.Items.Add(Ui.Item($"{name}  {address}", () => { S.Set(AppSettings.CompatibleBaseUrlKey, address); url.Text = address; Follow(); }));
            presets.Flyout = menu;
            column.Children.Add(Ui.Bar(null, url, presets, spacing: 0));
            // 還在打的不算錯：離開那一格才說，改對了馬上收起來
            bool Wrong() => S.CompatibleBaseUrl.Trim().Length > 0 && OpenAICompatibleApi.Normalized(S.CompatibleBaseUrl) is null;
            var wrong = Ui.Text(L.T("網址要以 http:// 或 https:// 開頭"), 12, color: Ui.Danger);
            wrong.Visibility = Wrong() ? Visibility.Visible : Visibility.Collapsed;
            url.LostFocus += (_, _) => { if (Wrong()) wrong.Visibility = Visibility.Visible; };
            follow.Add(() => { if (!Wrong()) wrong.Visibility = Visibility.Collapsed; });
            column.Children.Add(wrong);
        }

        if (provider.UsesApiKey())
        {
            // 只看有沒有存，不讀出 key（R18.7）
            var saved = host.Keys.Exists(provider.KeyAccount());
            var key = new PasswordBox
            {
                Header = "API key",
                PlaceholderText = saved ? L.T("已儲存在認證管理員（輸入新的會取代）") : provider.KeyOptional() ? L.T("可以不填（本機的 Ollama、LM Studio 不需要）") : L.T("貼上 API key"),
            };
            // 換了整理工具，還沒存的 key 不放回去；換到的就是這把 key 那一家才留著（看了提醒改選的，R173.5）
            if (typedKey is { } typed && (typed.Provider == provider || ApiKeyHint.Keeps(typed.Text, provider)))
            {
                key.Password = typed.Text;
                typedKey = (provider, typed.Text);
            }
            key.PasswordChanged += (_, _) => typedKey = (provider, key.Password);
            var (hint, updateHint) = SummarizerSetup.KeyHint(key, provider, () => S.CompatibleBaseUrl);
            follow.Add(updateHint);
            var error = Ui.Text("", 12, color: Ui.Danger);
            error.Visibility = Visibility.Collapsed;
            var buttons = Ui.Row(8, Ui.Button(L.T("儲存 key"), () =>
            {
                if (key.Password.Trim().Length == 0) return;
                try
                {
                    SummarizerSetup.SaveKey(host, provider.KeyAccount(), key.Password.Trim());
                    typedKey = null;
                    autoTest = S.SummarizerReady;   // 存好 key 就測一次（R45.3）
                    Show();
                }
                catch (InvalidOperationException e)
                {
                    error.Text = e.Message;
                    error.Visibility = Visibility.Visible;
                }
            }));
            if (saved)
                buttons.Children.Add(Ui.Button(L.T("刪除 key…"), () => _ = ConfirmDeleteKey(provider)));
            column.Children.Add(Ui.Column(6, key, hint, buttons, error));
            if (provider.ApiKeyUrl() is { } url)
                column.Children.Add(Ui.Link(L.T("取得 API key"), () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri(url))));
        }

        if (provider != LLMProvider.None && provider != LLMProvider.Enterprise)
        {
            var model = new TextBox
            {
                Header = L.T("模型"), Text = S.String(provider.ModelKey()) ?? "",
                PlaceholderText = provider == LLMProvider.OpenAICompatible ? L.T("必填") : provider == LLMProvider.Enterprise ? L.T("留空使用公司設定的預設模型")
                    : provider.DefaultModel().Length == 0 ? L.T("留空使用預設模型") : L.F("預設：%@", provider.DefaultModel()),
            };
            model.TextChanged += (_, _) =>
            {
                if (model.Text == (S.String(provider.ModelKey()) ?? "")) return;
                S.Set(provider.ModelKey(), model.Text);
                Follow();
            };
            bool CanList() => provider switch
            {
                LLMProvider.OpenAICompatible => OpenAICompatibleApi.Normalized(S.CompatibleBaseUrl) is not null,
                LLMProvider.Enterprise => host.Enterprise.IsSignedIn,
                // CLI 的模型清單問它自己（R121.6、R179）
                LLMProvider.Claude or LLMProvider.Codex or LLMProvider.Antigravity => S.HasTool(provider.CliName()!),
                _ => provider.UsesApiKey() && host.Keys.Exists(provider.KeyAccount()),
            };
            if (CanList() || provider == LLMProvider.OpenAICompatible)
            {
                var pick = new DropDownButton { Content = L.T("選擇"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 0) };
                // 網址填好才問得到
                void Pick() => pick.Visibility = CanList() ? Visibility.Visible : Visibility.Collapsed;
                Pick();
                follow.Add(Pick);
                var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
                void Header(string text) => menu.Items.Add(new MenuFlyoutItem { Text = text, IsEnabled = false });
                Header(L.T("正在取得模型清單…"));
                pick.Flyout = MenuLook.Apply(menu);
                // 每次打開都重新問（R179.2），問的時候先顯示上次的。連開兩次時只用最後一次問到的；這次沒問到就留著上次的，
                // 一樣的也不重畫（鍵盤正停在哪一項會跳掉）。換整理工具、key 會重畫整頁，清單跟著清掉；換了網址是別家的，從頭問
                int request = 0;
                List<LLMModelChoice> shown = [];
                var listed = S.CompatibleBaseUrl;
                CancellationTokenSource? asking = null;
                menu.Closed += (_, _) => asking?.Cancel();   // 選單關了就不用問了，不留著還在跑的 CLI
                menu.Opening += async (_, _) =>
                {
                    var mine = ++request;
                    // 還沒問到過（含上次問不到）：從「正在取得」開始，不要先看到上次的「取得不到」
                    Ui.Guard(() =>
                    {
                        if (listed != S.CompatibleBaseUrl) (shown, listed) = ([], S.CompatibleBaseUrl);
                        if (shown.Count == 0) { menu.Items.Clear(); Header(L.T("正在取得模型清單…")); }
                        MenuLook.Apply(menu);
                    });
                    asking = new CancellationTokenSource();
                    // 事件裡的 async 同 async void：沒接到的例外會直接結束 app。拿不到就照「取得不到模型清單」顯示
                    List<LLMModelChoice> models;
                    try { models = await host.Llm.ListModelChoices(provider, asking.Token); }
                    catch (Exception e)
                    {
                        Log.Error($"list models failed: {e.GetType().Name}");
                        models = [];
                    }
                    Ui.Guard(() =>
                    {
                        if (mine != request || (shown.Count > 0 && (models.Count == 0 || models.SequenceEqual(shown)))) return;
                        shown = models;
                        menu.Items.Clear();
                        if (models.Count == 0) Header(L.T("取得不到模型清單，可以直接輸入模型名稱。"));
                        // 顯示名稱，右邊是代號（快捷鍵的位置）；選了填代號
                        void Add(LLMModelChoice choice)
                        {
                            // 直接存：選單開著時整頁剛好重畫的話，這個輸入框已經不在畫面上
                            var item = Ui.Item(choice.Name, () => { model.Text = choice.Id; S.Set(provider.ModelKey(), choice.Id); Follow(); });
                            menu.Items.Add(choice.Name == choice.Id ? item : MenuLook.Hint(item, choice.Id));
                        }
                        // Claude Code 主推的列在「建議」，下面的「其他」不重複列（R179.1）
                        List<LLMModelChoice> suggested = [.. models.Where(m => m.Recommended)], others = [.. models.Where(m => !m.Recommended)];
                        if (suggested.Count > 0) Header(L.T("建議"));
                        suggested.ForEach(Add);
                        if (suggested.Count > 0 && others.Count > 0) { menu.Items.Add(new MenuFlyoutSeparator()); Header(L.T("其他")); }
                        others.ForEach(Add);
                        MenuLook.Apply(menu);
                    });
                };
                // 左邊那一格是空的、間距照算：用 pick 自己的外距，「模型」才跟上下對齊
                column.Children.Add(Ui.Bar(null, model, pick, spacing: 0));
            }
            else column.Children.Add(model);
        }
        if (provider != LLMProvider.None && (provider != LLMProvider.Enterprise || host.Enterprise.IsSignedIn))
        {
            // 測試：送一個很短的請求，確認登入、key、模型都能用
            var result = Ui.Text("", 13);
            var test = Ui.Button(L.T("測試整理工具"), () => { });
            (string?, string?) Setup() => (S.CompatibleBaseUrl, S.String(provider.ModelKey()));
            async void RunTest()
            {
                // async void：沒接到的例外會直接結束 app，沒預期的也當成測試失敗顯示（log 只寫型別），按鈕要恢復
                try
                {
                    // 測的時候改了網址、模型：結果是舊的那一組的，不寫（不然新的旁邊寫著「可以使用」）
                    var tested = Setup();
                    void Report(string text, Brush color) { if (Setup() == tested) (result.Text, result.Foreground) = (text, color); }
                    Ui.Busy(test, true);
                    test.Content = L.T("測試中…");
                    try
                    {
                        var seconds = await SummarizerSetup.Test(host, provider, S.Model);
                        Report(L.F("可以使用（%lld 秒）", seconds), Ui.Celadon);
                    }
                    catch (Exception e)
                    {
                        if (!SummarizerSetup.IsTestFailure(e)) Log.Error($"summarizer test failed: {e.GetType().Name}");
                        Report(e.Message, Ui.Danger);
                    }
                    Ui.Busy(test, false);
                    test.Content = L.T("測試整理工具");
                }
                catch (Exception e) { Log.Error($"summarizer test failed: {e.GetType().Name} 0x{e.HResult:X8}"); }
            }
            test.Click += (_, _) => RunTest();
            // 橫的 StackPanel 不換行，失敗的說明（加上工具自己的訊息）會被切掉
            test.VerticalAlignment = VerticalAlignment.Top;
            result.VerticalAlignment = VerticalAlignment.Center;
            column.Children.Add(Ui.Bar(test, result, null, spacing: 10));
            follow.Add(() => result.Text = "");   // 剛才測的是舊的網址、模型
            if (autoTest) { autoTest = false; RunTest(); }
        }
        var auto = Ui.Toggle(L.T("轉錄完成後自動整理成會議紀錄"), S.AutoSummarize, on => S.Set(AppSettings.AutoSummarizeKey, on));
        auto.IsEnabled = provider != LLMProvider.None;
        var correct = Ui.Toggle(L.T("轉錄完成後檢查可能聽錯的字"), S.CorrectTranscript, on => S.Set(AppSettings.CorrectTranscriptKey, on));
        correct.IsEnabled = provider != LLMProvider.None;
        column.Children.Add(auto);
        column.Children.Add(correct);
        column.Children.Add(Note(L.T("依詞彙表和上下文找出可能聽錯的字，標在逐字稿裡，你決定要不要改。不會自動改掉原文。")));
        var privacy = Ui.Text(Privacy(provider), 13, color: Ui.Secondary);
        follow.Add(() => privacy.Text = Privacy(provider));
        column.Children.Add(Ui.Card(privacy));
        return column;
    }

    /// <summary>「刪除 key…」（R160.21、M§140）：認證管理員裡的刪掉就沒了，先確認；刪完整欄重建，剛才的測試結果一起清掉</summary>
    async Task ConfirmDeleteKey(LLMProvider provider)
    {
        if (!await Dialogs.Confirm(this, L.F("刪除 %@ 的 API key？", provider.Label()), L.T("會從認證管理員刪掉，之後要用得再貼一次。"), L.T("刪除"), destructive: true)) return;
        try { SummarizerSetup.DeleteKey(host, provider.KeyAccount()); }
        catch (InvalidOperationException e)
        {
            await Dialogs.Alert(this, L.T("出了一點問題"), e.Message);
            return;
        }
        Show();
    }

    /// <summary>存好 key、按「重新檢查」查到已登入之後，重畫時自動測一次（R45.3）</summary>
    bool autoTest;

    /// <summary>選單上的「公司（範例公司）」</summary>
    string CompanyLabel() => host.Enterprise.IsCloud ? L.T("拾音雲端")
        : host.Enterprise.Account?.ServerName is { Length: > 0 } name ? L.F("公司（%@）", name) : LLMProvider.Enterprise.Label();

    /// <summary>
    /// 公司提供的模型（R51.1、M§36.3）：「公司的預設」存空字串；只有一個時只顯示名稱。
    /// 選過的不在清單裡了就當成預設，設定不清掉（伺服器恢復後照舊）
    /// </summary>
    FrameworkElement CompanyModels()
    {
        var slot = Ui.Column(6);
        slot.Children.Add(Ui.Bar(Ui.Text(L.T("模型"), 14), null, Ui.Text(L.T("正在取得公司的模型…"), 14, color: Ui.Secondary)));
        slot.Children.Add(Note(L.T("模型和 API key 由公司在伺服器的後台設定。")));
        async void Load()
        {
            // async void：沒接到的例外會直接結束 app。拿不到就照「公司的預設」顯示
            List<EnterpriseModel>? models = null;
            try { models = await host.Llm.EnterpriseModels(CancellationToken.None); }
            catch (Exception e) { Log.Error($"enterprise models failed: {e.GetType().Name}"); }
            Ui.Guard(() => Fill(models));
        }
        void Fill(List<EnterpriseModel>? models)
        {
            if (S.Provider != LLMProvider.Enterprise) return;
            slot.Children.RemoveAt(0);
            FrameworkElement row;
            if (models is not { Count: > 0 })
                row = Ui.Bar(Ui.Text(L.T("模型"), 14), null, Ui.Text(L.T("公司的預設"), 14, color: Ui.Secondary));
            else
            {
                var fallback = models.FirstOrDefault(m => m.IsDefault) ?? models[0];
                if (models.Count == 1) row = Ui.Bar(Ui.Text(L.T("模型"), 14), null, Ui.Text(fallback.Name, 14, color: Ui.Secondary));
                else
                {
                    var options = new List<(string, string)> { ("", L.F("公司的預設（%@）", fallback.Name)) };
                    options.AddRange(models.Select(m => (m.Id, m.Name)));
                    var chosen = S.String(LLMProvider.Enterprise.ModelKey()) ?? "";
                    row = Ui.Combo(options, models.Any(m => m.Id == chosen) ? chosen : "", id => S.Set(LLMProvider.Enterprise.ModelKey(), id), L.T("模型"));
                }
            }
            slot.Children.Insert(0, row);
        }
        Load();
        return slot;
    }

    /// <summary>選單下面的紅字（M§34.3）：沒安裝、沒登入在「狀態」那一列已經寫了原因</summary>
    string? ProblemNotice(SummarizerProblem? problem) => problem?.Kind switch
    {
        null or SummarizerProblemKind.NotChosen or SummarizerProblemKind.Off => null,
        SummarizerProblemKind.NotInstalled or SummarizerProblemKind.NotLoggedIn => L.T("設定好之前不會自動整理。"),
        SummarizerProblemKind.MissingKey => L.T("還沒有存 API key：貼上之後按「儲存 key」。設定好之前不會自動整理。"),
        SummarizerProblemKind.Incomplete => L.T("還沒有填網址或模型。設定好之前不會自動整理。"),
        SummarizerProblemKind.EnterpriseSignedOut => host.Enterprise.Named(L.T("公司的伺服器還沒登入或登入已失效：到「帳號」那一頁登入。設定好之前不會自動整理。"),
            L.T("拾音雲端還沒登入或登入已失效：到「帳號」那一頁登入。設定好之前不會自動整理。")),
        SummarizerProblemKind.EnterpriseNoModels => L.T("公司的伺服器還沒有提供整理用的模型：請管理者在伺服器後台的「整理模型」加上模型。"),
        _ => L.F("上次整理失敗：%@。改好設定，或按「測試整理工具」成功之後，才會再自動整理。", L.Ui(LLMException.Reason(problem!.Detail).TrimEnd('。', '.', ' '))),
    };

    string Privacy(LLMProvider provider) => provider switch
    {
        LLMProvider.None => S.NeedsProviderSetup
            ? L.T("還沒設定整理工具：錄音、轉錄、逐字稿全部留在這台電腦。選好整理工具之後，才會整理成會議紀錄。")
            : L.T("目前不整理：錄音、轉錄、逐字稿全部留在這台電腦。"),
        LLMProvider.Claude or LLMProvider.Anthropic => L.T("整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 Anthropic（Claude）。錄音檔不會送出。"),
        LLMProvider.Codex or LLMProvider.OpenAI => L.T("整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 OpenAI。錄音檔不會送出。"),
        LLMProvider.Gemini => L.T("整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 Google（Gemini）。錄音檔不會送出。"),
        LLMProvider.Antigravity => L.T("整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 Google（Antigravity）。錄音檔不會送出。"),
        // 送到公司的伺服器，再由公司設定的模型整理（R51.4、M§36.5）；拾音雲端另一句（R136.9）
        LLMProvider.Enterprise when host.Enterprise.IsCloud =>
            L.T("整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到拾音雲端整理，不會留著。錄音檔不會因為整理而送出。"),
        LLMProvider.Enterprise => host.Enterprise.Host.Length == 0
            ? L.T("整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到公司的伺服器，再由公司設定的模型整理。錄音檔不會因為整理而送出。")
            : L.F("整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 %@（公司的伺服器），再由公司設定的模型整理。錄音檔不會因為整理而送出。", host.Enterprise.Host),
        _ => OpenAICompatibleApi.Normalized(S.CompatibleBaseUrl) is not { } url
            ? L.T("整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到你填的網址。錄音檔不會送出。")
            : OpenAICompatibleApi.IsLocal(url)
                ? L.F("整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到這台電腦上的服務（%@），不會離開電腦。錄音檔不會送出。", url.Host)
                : url.Scheme == "http"
                    ? L.F("整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 %@。錄音檔不會送出。用 http 傳送沒有加密，建議改用 https。", url.Host)
                    : L.F("整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 %@。錄音檔不會送出。", url.Host),
    };

    // MARK: 範本（R6.2）

    string? templateId;
    /// <summary>畫面上每個自訂段落的「段落名稱」、「新增自訂段落」：加一段、移除一段之後焦點給它們</summary>
    readonly List<TextBox> customTitles = [];
    Control? addCustom;
    /// <summary>畫面上那一份自訂範本有改過就存；不在範本頁、看的是內建的時是 null</summary>
    Action? saveTemplate;

    /// <summary>自訂範本沒按「儲存」的修改也存起來，不要無聲丟掉（R112.8，同 Mac 的 saveIfChanged）：換範本、換設定頁、關掉設定、結束拾音</summary>
    public void FlushTemplate() => Ui.Guard(() => saveTemplate?.Invoke());

    FrameworkElement Templates()
    {
        var templates = host.Db.Templates();
        templateId ??= templates.FirstOrDefault()?.Id;
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, Width = 200 };
        foreach (var t in templates)
        {
            // 名字放在撐滿的那一欄、太長時省略號：英文的「General meeting (copy)」會把右邊的「Default」擠出列表（2026-11-16 英文巡檢）
            var item = new ListViewItem
            {
                Tag = t.Id, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                // 對比主題：「預設」跟著列的前景色（選到時是反白的字，次要文字的顏色在反白的底上看不見）
                Content = Ui.FollowForeground(Ui.Bar(null, Ui.Text(t.DisplayName(), 14, wrap: false), t.Id == S.DefaultTemplate ? Ui.Caption(L.T("預設")) : null)),
            };
            ToolTipService.SetToolTip(item, t.DisplayName());
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, t.DisplayName());
            // 右鍵（R100）：複製、設為預設範本、刪除（自訂的才有）
            var record = t;
            var menu = new MenuFlyout();
            menu.Items.Add(Ui.Item(L.T("複製"), () => CreateTemplate(record), icon: Symbol.Copy));
            menu.Items.Add(Ui.Item(L.T("設為預設範本"), () => { S.Set(AppSettings.DefaultTemplateKey, record.Id); Show(); }, S.DefaultTemplate != record.Id));
            if (!record.Builtin)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(Ui.DangerItem(L.T("刪除…"), () => _ = DeleteTemplate(record)));
            }
            item.ContextFlyout = menu;
            list.Items.Add(item);
            if (t.Id == templateId) list.SelectedItem = item;
        }
        list.SelectionChanged += (_, _) => { if (list.SelectedItem is ListViewItem { Tag: string id }) { templateId = id; Show(); } };
        var create = Ui.Button(L.T("新增"), () => CreateTemplate(null));
        var copy = Ui.Button(L.T("複製"), () => CreateTemplate(templates.FirstOrDefault(t => t.Id == templateId)));
        var left = Ui.Column(8, list, Ui.Row(8, create, copy));
        var right = templates.FirstOrDefault(t => t.Id == templateId) is { } template ? TemplateEditor(template) : Ui.Text(L.T("選一個範本"), color: Ui.Secondary);
        return Ui.Split(left, right, 16);
    }

    /// <summary>
    /// 刪掉一個自訂範本：會丟資料，先確認（R160.4，紅底的確認鍵，同 Mac）。是預設範本的話預設改回一般會議，不然新會議會指到不存在的範本
    /// </summary>
    async Task DeleteTemplate(TemplateRecord template)
    {
        if (template.Builtin || confirmingTemplate) return;
        confirmingTemplate = true;
        try
        {
            if (!await Dialogs.Confirm(this, L.F("刪除範本「%@」？", template.DisplayName()), L.T("已經整理好的會議紀錄不會變。刪掉的範本不能復原。"),
                    L.T("刪除"), destructive: true)) return;
        }
        catch (Exception e)
        {
            Log.Error($"delete template dialog failed: {e.GetType().Name} 0x{e.HResult:X8}");
            return;
        }
        finally { confirmingTemplate = false; }
        if (S.DefaultTemplate == template.Id) S.Set(AppSettings.DefaultTemplateKey, "general");
        host.Controller.DeleteTemplate(template.Id);
        if (templateId == template.Id) (templateId, saveTemplate) = (null, null);   // 不然重畫時又存回來
        Show();
    }

    /// <summary>刪除範本的確認開著（同時只能開一個 ContentDialog）</summary>
    bool confirmingTemplate;

    void CreateTemplate(TemplateRecord? source)
    {
        // 複製的可能就是正在改的這一份：先存起來，名字、內容都拿改過的
        FlushTemplate();
        if (source is not null) source = host.Db.Templates().FirstOrDefault(t => t.Id == source.Id) ?? source;
        var id = "custom-" + Guid.NewGuid().ToString("N")[..8];
        // 複製內建範本：跟畫面上看到的一樣（簡體介面是簡體，同 Mac 的「複製」按鈕用畫面上的 draft）
        // 新範本預設有議題（R113.1）：沒有議題時播放條上沒有議題帶
        var definition = source is null ? new TemplateDefinition("", ["summary", "decisions", "actionItems", "topics"], [], "") : Shown(source);
        host.Controller.SaveTemplate(new TemplateRecord
        {
            Id = id, Name = source is null ? L.T("新範本") : L.F("%@（副本）", source.DisplayName()), Builtin = false, Definition = definition.JsonString(),
        });
        templateId = id;
        Show();
    }

    /// <summary>畫面上顯示的範本內容：內建範本不能改、不會存檔，簡體介面顯示簡體（M§48.2）</summary>
    static TemplateDefinition Shown(TemplateRecord template)
    {
        var definition = template.DefinitionFor(MeetingLanguages.Interface);
        if (!template.Builtin || !L.Simplified) return definition;
        return definition with { Description = L.Ui(definition.Description), Instruction = L.Ui(definition.Instruction),
                                 Custom = [.. definition.Custom.Select(c => c with { Title = L.Ui(c.Title), Instruction = L.Ui(c.Instruction) })] };
    }

    FrameworkElement TemplateEditor(TemplateRecord template)
    {
        var definition = Shown(template);
        var sections = definition.Sections.ToList();
        var custom = definition.Custom.ToList();
        var saved = (Name: template.DisplayName(), Json: definition.JsonString());
        var name = new TextBox { Header = L.T("名稱"), PlaceholderText = L.T("範本名稱"), Text = template.DisplayName(), IsEnabled = !template.Builtin };
        var description = MultiLine(L.T("用途說明"), L.T("例如：週會、專案會議用"), definition.Description, !template.Builtin);
        var instruction = MultiLine(L.T("額外指示（選填）"), L.T("給整理工具的其他要求，例如：金額、數字照原文寫。可以分行。"), definition.Instruction, !template.Builtin);
        var column = Ui.Column(12);
        // 內建範本不能改：說明放最上面、給一顆複製的按鈕（R112.1、design-windows §11.45；原本在最下面）
        if (template.Builtin)
        {
            var copy = Ui.Button(L.T("複製一份來改"), () => CreateTemplate(template));
            copy.VerticalAlignment = VerticalAlignment.Center;
            var text = Ui.Text(L.T("內建範本不能修改。按「複製一份來改」，就能改段落、加自訂段落。"), 13, color: Ui.Secondary);
            text.VerticalAlignment = VerticalAlignment.Center;
            var lockIcon = new FontIcon { Glyph = "\uE72E", FontSize = 14, Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Center };
            column.Children.Add(Ui.Card(Ui.Bar(lockIcon, text, copy, 10), 12));
        }
        column.Children.Add(name);
        column.Children.Add(description);
        var toggles = Ui.Column(4, Ui.Text(L.T("要產生的段落"), 14, bold: true));
        foreach (var id in TemplateDefinition.BuiltinSectionIds)
        {
            var box = new CheckBox { Content = L.Ui(TemplateDefinition.SectionLabel(id, MeetingLanguages.Interface)), IsChecked = sections.Contains(id), IsEnabled = !template.Builtin };
            box.Click += (_, _) => { if (box.IsChecked == true) { if (!sections.Contains(id)) sections.Add(id); } else sections.Remove(id); };
            toggles.Children.Add(box);
        }
        toggles.Children.Add(Note(L.T("關掉「議題詳細」時，紀錄裡沒有議題：播放條上沒有議題帶，心智圖改用摘要。")));
        column.Children.Add(toggles);
        // 自訂段落一個一塊（R112.4）：段落名稱、要寫什麼（多行）、右上角移除
        var customs = Ui.Column(8, Ui.Text(L.T("自訂段落"), 14, bold: true),
            Ui.Text(L.T("每個自訂段落是會議紀錄裡的一節，整理工具照「要寫什麼」寫成條列；負責人、期限這類待辦，請打開上面的「待辦」。"), 12, color: Ui.Secondary));
        if (custom.Count == 0) customs.Children.Add(Ui.Text(L.T("還沒有自訂段落。"), 13, color: Ui.Secondary));
        customTitles.Clear();
        addCustom = null;
        for (var i = 0; i < custom.Count; i++)
        {
            var index = i;
            var title = new TextBox { Header = L.T("段落名稱"), PlaceholderText = L.T("例如：風險"), Text = custom[i].Title, IsEnabled = !template.Builtin };
            title.TextChanged += (_, _) => custom[index] = custom[index] with { Title = title.Text };
            customTitles.Add(title);
            var what = MultiLine(L.T("要寫什麼"), L.T("例如：列出討論中提到的風險、負責人和期限。可以分行，用 - 條列。"), custom[i].Instruction, !template.Builtin);
            what.TextChanged += (_, _) => custom[index] = custom[index] with { Instruction = Lines(what.Text) };
            // 用鍵盤移除的，焦點到補上來的那一段（沒有了是「新增自訂段落」）：不給它的「移除」，再按一下空白鍵就又少一段、馬上存了
            var delete = Ui.IconButton(Symbol.Delete, L.T("移除這個段落"), () =>
            {
                custom.RemoveAt(index);
                Save();
                Show(state => state != FocusState.Keyboard ? null : customTitles.Count == 0 ? addCustom : customTitles[Math.Min(index, customTitles.Count - 1)]);
            });
            delete.IsEnabled = !template.Builtin;
            delete.VerticalAlignment = VerticalAlignment.Top;
            customs.Children.Add(Ui.Card(Ui.Bar(null, Ui.Column(8, title, what), delete, 10), 12));
        }
        if (!template.Builtin)
            customs.Children.Add(addCustom = Ui.Link(L.T("新增自訂段落"), () => { custom.Add(new TemplateDefinition.CustomSpec("", "")); Save(); Show(_ => customTitles.LastOrDefault()); }));
        column.Children.Add(customs);
        column.Children.Add(instruction);
        void Save()
        {
            var now = (Name: name.Text.Length == 0 ? L.T("未命名範本") : name.Text, Json: new TemplateDefinition(Lines(description.Text), sections, custom, Lines(instruction.Text)).JsonString());
            if (now == saved) return;
            if (host.Controller.SaveTemplate(new TemplateRecord { Id = template.Id, Name = now.Name, Builtin = false, Definition = now.Json })) saved = now;
        }
        if (!template.Builtin) saveTemplate = Save;
        // 說明放中間那欄（長的會換行），按鈕照內容寬放右邊：都放在橫的 StackPanel 裡時，英文的按鈕會被擠出視窗（2026-10-22 介面巡檢）
        var actions = Ui.Row(8);
        var setDefault = Ui.Button(L.T("設為預設範本"), () => { S.Set(AppSettings.DefaultTemplateKey, template.Id); Show(); });
        setDefault.IsEnabled = S.DefaultTemplate != template.Id;
        actions.Children.Add(setDefault);
        if (!template.Builtin)
        {
            actions.Children.Add(Ui.Button(L.T("刪除…"), () => _ = DeleteTemplate(template)));
            actions.Children.Add(Ui.Button(L.T("儲存"), () => { Save(); Show(); }, accent: true));
        }
        column.Children.Add(Ui.Bar(null, null, actions, 12));
        return column;
    }

    /// <summary>
    /// 多行的輸入框（用途說明、要寫什麼、額外指示，R112.3）：Enter 換行，約 3～6 行高、超過的捲動。
    /// AcceptsReturn 要在 Text 之前設：單行的 TextBox 設 Text 時只留第一行（多行的說明會被截掉，存檔就不見了）
    /// </summary>
    static TextBox MultiLine(string header, string placeholder, string text, bool enabled)
    {
        var box = new TextBox
        {
            Header = header, PlaceholderText = placeholder, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 72, MaxHeight = 140, Text = text, IsEnabled = enabled,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        return box;
    }

    /// <summary>WinUI 的 TextBox 把換行存成 \r：範本會放進提示詞，跟 Mac 一樣存成 \n</summary>
    static string Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    // MARK: 詞彙表

    /// <summary>認識的人的重新命名、移除、刪除我的聲音的對話框開著（同時只能開一個 ContentDialog）</summary>
    bool confirmingPerson;

    /// <summary>一次只開一個說話者頁的對話框；事件裡的 async 同 async void，沒接到的例外會直接結束 app，這裡都接住</summary>
    async Task ConfirmPerson(Func<Task> work)
    {
        if (confirmingPerson) return;
        confirmingPerson = true;
        try { await work(); }
        catch (Exception e) { Log.Error($"speaker settings dialog failed: {e.GetType().Name} 0x{e.HResult:X8}"); }
        finally { confirmingPerson = false; }
    }

    /// <summary>
    /// 設定的「詞彙表」頁（R129.2、M§103，同 Mac 的 GlossarySettings）：只留說明、「共 N 個詞」和「打開詞彙表」（主視窗拿到前景、側欄選到「詞彙」）；
    /// 內容在主視窗側欄的「詞彙」（Views/GlossaryPage.cs）
    /// </summary>
    FrameworkElement Glossary()
    {
        var count = host.Db.Glossary().Count;
        var open = Ui.Button(L.T("打開詞彙表"), () => App.Current.ShowGlossary());
        open.VerticalAlignment = VerticalAlignment.Center;
        var label = Ui.Column(2, Ui.Text(count == 0 ? L.T("還沒有詞彙") : L.F("共 %lld 個詞", (long)count), 14),
            Ui.Caption(L.T("詞彙表在主視窗側欄的「詞彙」，可以新增、分群組、匯入匯出。")));
        return Ui.Column(12, Ui.Text(Views.GlossaryPage.Description, 13, color: Ui.Secondary), Ui.Bar(null, label, open, 12));
    }

    // MARK: 說話者（M§21.4、R19.3）

    FrameworkElement Speakers()
    {
        var column = Ui.Column(12);
        column.Children.Add(Ui.Toggle(L.T("記住說話者的聲音，之後的會議自動帶入名字"), S.Voiceprints, on => S.Set(AppSettings.VoiceprintsKey, on)));
        column.Children.Add(Ui.Text(L.T("替說話者取名時，拾音會記下這個人的聲音特徵。之後的會議認出同一個人，就自動帶入名字並標「自動」，不對可以改。聲音特徵只存在這台電腦的資料庫，不會上傳，也不會放進匯出的 .shiyin 封包。"), 13, color: Ui.Secondary));
        var people = host.Db.PeopleSummaries();
        column.Children.Add(MyVoice(people));
        // 確認同一種彈窗（R106.2、R160.1）：紅底的確認鍵
        var deleteAll = Ui.Button(L.T("全部刪除…"), () => _ = ConfirmPerson(async () =>
        {
            if (await Dialogs.Confirm(this, L.T("刪除所有認識的人的聲音特徵？"), L.T("已經帶入的名字會留著，之後的會議不會再自動帶入。"), L.T("全部刪除"), destructive: true))
            {
                host.Controller.DeleteAllPeople();
                Show();
            }
        }));
        deleteAll.IsEnabled = people.Count > 0;
        column.Children.Add(Ui.Bar(Ui.Text(L.T("認識的人"), 15, bold: true), null, Ui.Reasoned(deleteAll, L.T("還沒有認識的人"))));
        if (people.Count == 0) column.Children.Add(Ui.Text(L.T("還沒有認識的人。在逐字稿點「說話者 1」改成名字，拾音就會記住這個人。"), 13, color: Ui.Secondary));
        foreach (var person in people)
        {
            var prints = L.F("%lld 份聲音特徵", person.VoiceprintCount);
            var detail = person.LastMeetingTitle is { } title && person.LastMeetingDate is { } date ? L.F("%@・最近：%@ %@", prints, date, title) : prints;
            // 用詞同人物頁（R100、R160.8）：重新命名…（同側欄人物的重新命名對話框）；移除前確認
            Task Rename() => ConfirmPerson(async () =>
            {
                if (App.Current.Main is not { } main) return;
                await Dialogs.Rename(this, main.State, new RenameTarget.Person(person.Id));
                Show();
            });
            Task Remove() => ConfirmPerson(async () =>
            {
                if (await Dialogs.Confirm(this, L.F("移除「%@」？", person.Name),
                        L.T("會從「人物」拿掉，也會刪掉他的聲音特徵。會議裡已經帶入的名字會留著，之後的會議不會再自動認出他。"), L.T("移除"), destructive: true))
                {
                    host.Controller.DeletePerson(person.Id);
                    Show();
                }
            });
            var rename = Ui.Link(L.T("重新命名…"), () => _ = Rename());
            // 錄過「我的聲音」的人標「（我）」（R80.4）
            var label = person.EnrolledAt is null ? person.Name : L.F("%@（我）", person.Name);
            var remove = Ui.IconButton(Symbol.Delete, L.F("移除「%@」（會議裡的名字留著）", person.Name), () => _ = Remove());
            // 螢幕閱讀器唸短的（R160.14，同 Mac 的 accessibilityLabel）；滑過照舊是完整的說明
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, L.F("移除「%@」", person.Name));
            var row = Ui.Bar(null, Ui.Column(2, Ui.Text(label, 14), Ui.Caption(detail)), Ui.Row(8, rename, remove));
            var menu = new MenuFlyout();
            menu.Items.Add(Ui.Item(L.T("重新命名…"), () => _ = Rename(), icon: Symbol.Edit));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Ui.DangerItem(L.T("移除這個人…"), () => _ = Remove(), icon: null, glyph: Ui.RemovePersonGlyph));
            row.ContextFlyout = menu;
            column.Children.Add(row);
        }
        // 人物頁（R85.5）：一起開過的會議、負責的待辦、改名和合併也在那裡
        if (people.Count > 0) column.Children.Add(Ui.Text(L.T("也可以在側欄的「人物」管理"), 13, color: Ui.Secondary));
        return column;
    }

    // MARK: 我的聲音（R80、design-windows §11.20、M§56.3）

    FrameworkElement MyVoice(List<PersonSummary> people)
    {
        var me = people.FirstOrDefault(p => p.EnrolledAt is not null);
        var recording = host.Recorder.IsRecording;
        var caption = me is { EnrolledAt: { } at } ? L.F("%@・已錄（%@）", me.Name, at[..Math.Min(10, at.Length)])
            : !S.Voiceprints ? L.T("先打開上面的「記住說話者的聲音」")
            : recording ? L.T("錄音中不能錄（麥克風在用）")
            : L.T("錄一段你自己的聲音，第一場會議就認得你。");
        var record = Ui.Button(me is null ? L.T("錄一段我的聲音…") : L.T("重錄…"), () => _ = RecordMyVoice(me?.Name));
        record.IsEnabled = S.Voiceprints && !recording;
        var actions = Ui.Row(8, record);
        if (me is not null)
        {
            // 會丟資料：紅字、先確認（R160.4，同 Mac）
            var delete = Ui.PlainLink(Ui.Link(L.T("刪除…"), () => _ = ConfirmPerson(async () =>
            {
                if (await Dialogs.Confirm(this, L.T("刪除我的聲音？"), L.T("只刪這份聲音特徵，會議裡的名字照舊；之後要重錄，拾音才能在第一場會議就認得你。"),
                        L.T("刪除"), destructive: true))
                {
                    host.Controller.DeleteEnrollment();
                    Show();
                }
            })), Ui.Danger);
            ToolTipService.SetToolTip(delete, L.T("只刪這份聲音特徵，會議裡的名字照舊"));
            actions.Children.Add(delete);
        }
        return Ui.Bar(null, Ui.Column(2, Ui.Text(L.T("我的聲音"), 14), Ui.Caption(caption)), actions);
    }

    /// <summary>
    /// 人物頁的「錄一段我的聲音…」（R160.10、M§135.4）：直接開錄聲音的對話框。設定視窗剛建好時內容還沒進視窗（XamlRoot 是 null，對話框開不起來），
    /// 等載入完再開；聲紋功能關著、錄音中時不開（這一頁照樣寫原因）
    /// </summary>
    public void RecordMyVoiceWhenReady()
    {
        void Open()
        {
            if (!S.Voiceprints || host.Recorder.IsRecording) return;
            _ = RecordMyVoice(host.Db.PeopleSummaries().FirstOrDefault(p => p.EnrolledAt is not null)?.Name);
        }
        if (Content is not FrameworkElement content) return;
        if (content.IsLoaded && content.XamlRoot is not null)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(Open));
            return;
        }
        void Loaded(object sender, RoutedEventArgs e)
        {
            content.Loaded -= Loaded;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(Open));
        }
        content.Loaded += Loaded;
    }

    /// <summary>錄音的對話框（M§56.3）：名字、要唸的文字、秒數；「開始」→「完成」（有聲音的部分 10 秒以上才能按）→ 算聲紋</summary>
    async Task RecordMyVoice(string? name)
    {
        var enrollment = new VoiceEnrollment(() => new WasapiSource(WasapiSource.Kind.Microphone, S.InputDevice));
        var nameBox = new TextBox { Header = L.T("名字"), Text = name ?? Environment.UserName };
        var status = Ui.Text("", 13, color: Ui.Secondary);
        var warning = Ui.Text("", 13, color: Ui.Signal);
        var passage = Ui.Tinted(new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(14),
            Child = new TextBlock { Text = MyVoicePassage, TextWrapping = TextWrapping.Wrap, FontSize = 17, LineHeight = 28 },
        }, Ui.Subtle);
        var content = Ui.Column(12,
            Ui.Text(L.T("按「開始」，用平常開會說話的音量唸下面這段（約 20～30 秒），唸完按「完成」。拾音只用這段聲音算出你的聲音特徵，算完就刪掉錄音。"), 13, color: Ui.Secondary),
            nameBox, passage, status, warning);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, Title = Ui.DialogTitle(L.T("錄一段我的聲音")), Content = content,
            PrimaryButtonText = L.T("開始"), CloseButtonText = L.T("取消"),
        };
        var computing = false;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(200);
        timer.Tick += (_, _) =>
        {
            if (computing) return;
            if (enrollment.Recording)
            {
                status.Text = L.F("已錄 %lld 秒・有聲音的部分 %lld 秒（要 10 秒以上）", (long)enrollment.Seconds, (long)enrollment.VoicedSeconds);
                dialog.IsPrimaryButtonEnabled = enrollment.CanFinish && nameBox.Text.Trim().Length > 0;
            }
            else if (dialog.PrimaryButtonText == L.T("完成"))
            {
                // 到 40 秒自動停了：還是可以按「完成」
                dialog.IsPrimaryButtonEnabled = enrollment.CanFinish && nameBox.Text.Trim().Length > 0;
            }
            if (enrollment.MicSilent) warning.Text = L.T("麥克風沒有收到聲音：可能被靜音、被其他 app 佔用，或選錯了麥克風。");
        };
        timer.Start();
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            // 事件裡的 async 同 async void：沒接到的例外會直接結束 app；deferral 要放掉，不然對話框關不掉
            ContentDialogButtonClickDeferral? deferral = null;
            try
            {
                e.Cancel = true;
                if (dialog.PrimaryButtonText != L.T("完成"))
                {
                    warning.Text = "";
                    try { enrollment.Start(); }
                    catch (Exception ex) when (ex is CaptureException or System.Runtime.InteropServices.COMException)
                    {
                        warning.Text = L.F("沒辦法開始錄音：%@", ex.Message);
                        return;
                    }
                    dialog.PrimaryButtonText = L.T("完成");
                    dialog.IsPrimaryButtonEnabled = false;
                    return;
                }
                deferral = e.GetDeferral();
                var samples = enrollment.Stop();
                computing = true;
                dialog.IsPrimaryButtonEnabled = false;
                status.Text = L.T("正在算聲音特徵…第一次要先下載說話者辨識的模型");
                var error = await host.Controller.EnrollVoice(nameBox.Text.Trim(), samples);
                computing = false;
                deferral.Complete();
                deferral = null;
                if (error is null)
                {
                    dialog.Hide();
                    App.Current.Notice(L.F("已記住你的聲音：之後的會議聽到像你的聲音，會帶入「%@」或在待確認問你", nameBox.Text.Trim()));
                    return;
                }
                warning.Text = error;
                dialog.PrimaryButtonText = L.T("重新開始");
                dialog.IsPrimaryButtonEnabled = true;
            }
            catch (Exception ex)
            {
                Log.Error($"my voice failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                computing = false;
                Ui.Guard(() => deferral?.Complete());
            }
        };
        // 對話框開不起來（視窗正在關）也要收掉計時器、停掉麥克風
        try { await Dialogs.Show(dialog); }
        catch (Exception e) { Log.Error($"my voice dialog failed: {e.GetType().Name} 0x{e.HResult:X8}"); }
        timer.Stop();
        enrollment.Stop();
        Show();
    }

    /// <summary>要唸的文字（R80.1，同 Mac 的 VoiceEnrollment.passage，「Mac」換成「電腦」）</summary>
    static string MyVoicePassage => L.T("拾音會在這台電腦上把會議錄下來，轉成逐字稿，再整理成會議紀錄。我現在唸這一段，是要讓拾音記住我的聲音。之後開會的時候，拾音聽到這個聲音，就會在逐字稿上標出我的名字。聲音特徵只存在這台電腦裡，不會上傳。下午三點，我們要討論下一季的計畫，請大家先看一下上週的數字。");

    // MARK: 錄音（R1、R108）：錄音來源、提醒與快捷鍵（原本「錄音與轉錄」的第一、四組）

    FrameworkElement RecordingSource()
    {
        var source = Ui.Column(12);
        source.Children.Add(Ui.Combo(new[] { "mic", "both", "system" }.Select(s => (s, MainWindow.SourceLabel(s))), S.RecordSource,
            s => { S.Set(AppSettings.RecordSourceKey, s); Show(); }, L.T("錄音來源")));
        // 同錄音按鈕的下拉選單（R58.1）：系統預設後面寫出現在是哪一支
        var fallback = host.DefaultMicrophone();
        var microphones = host.MicrophoneList().Select(d => (d.Id, d.Name));
        var mic = Ui.Combo(new[] { ("", fallback is null ? L.T("系統預設") : L.F("系統預設（%@）", fallback.Name)) }.Concat(microphones), S.InputDevice,
            id => S.Set(AppSettings.InputDeviceKey, id.Length == 0 ? null : id), L.T("麥克風"));
        mic.IsEnabled = S.RecordSource != "system";
        source.Children.Add(mic);
        // 一開始先暫停麥克風（R116.8、M§90.3）：預設的來源不是「麥克風＋電腦聲音」也可以開（錄音按鈕旁可以換這一場的來源）
        source.Children.Add(Ui.Toggle(L.T("錄「麥克風＋電腦聲音」時，一開始先暫停麥克風"), S.MicPausedAtStart, on => S.Set(AppSettings.MicPausedAtStartKey, on)));
        source.Children.Add(Note(L.T("大部分時間是別人說話時用：開始錄音後只錄電腦聲音，要說話時按麥克風圖示或 Ctrl+Alt+Shift+M 繼續錄麥克風。")));
        source.Children.Add(Note(L.T("錄線上會議時選「麥克風＋電腦聲音」：你的聲音和對方的聲音會分別錄在左右聲道。")));
        source.Children.Add(Note(L.T("錄音按鈕旁的箭頭、錄音畫面的麥克風名稱也可以換麥克風。藍牙耳機連著時，Windows 可能自動改用耳機的麥克風，人不在旁邊就錄不到現場的聲音。")));
        source.Children.Add(Ui.Button(L.T("麥克風權限設定"), Shell.OpenMicrophonePrivacy));
        return source;
    }

    // MARK: 轉錄（R4、R12.4、R108）：正式轉錄、說話者辨識、即時逐字稿；語言（原本「錄音與轉錄」的第三、二組，模型清單搬到「模型與空間」）

    FrameworkElement Languages()
    {
        var language = Ui.Column(12);
        language.Children.Add(Ui.Combo(MeetingLanguages.All.Select(l => (l, l.Name())), S.DefaultMeetingLanguage, l => S.Set(AppSettings.DefaultMeetingLanguageKey, l.Code()), L.T("預設會議語言")));
        language.Children.Add(Note(L.T("新的錄音和匯入預設用這個語言轉錄、整理會議紀錄；錄音選單、匯入時和會議頁都可以改。")));
        // 中文的字（R71、M§47.3）
        language.Children.Add(Ui.Combo(new[] { ("traditional", L.T("繁體（台灣）")), ("simplified", L.T("簡體")) },
            S.ChineseScript, v => S.Set(AppSettings.ChineseScriptKey, v), L.T("中文的字")));
        language.Children.Add(Note(L.T("只影響中文會議的逐字稿、會議紀錄和匯出，介面文字不變。已經做好的會議不會變，重新轉錄或重新整理後才會換。")));
        language.Children.Add(Ui.Toggle(L.T("自動偵測會議語言"), S.AutoDetectLanguage, on =>
        {
            S.Set(AppSettings.AutoDetectLanguageKey, on);
            if (on) host.Models.AutoStart(ModelStore.Model.LanguageDetection);
            Show();
        }));
        if (S.AutoDetectLanguage && !host.Models.IsInstalled(ModelStore.Model.LanguageDetection))
        {
            var busy = host.Models.StateOf(ModelStore.Model.LanguageDetection).IsBusy;
            language.Children.Add(Ui.Bar(null, Ui.Text(busy ? L.T("正在下載語言偵測模型…") : L.T("語言偵測模型還沒下載，下載好之前錄音不會自動偵測"), 12, color: Ui.Signal),
                busy ? null : Ui.Button(L.T("下載"), () => host.Models.Start(ModelStore.Model.LanguageDetection))));
        }
        language.Children.Add(Note(L.F("開始錄音後聽約 10 秒，判斷是哪一種語言（%@）；跟會議語言不同而且有把握時會自動切換，錄音畫面可以改回來。需要 60 MB 的語言偵測模型。", MeetingLanguages.UiNames(MeetingLanguages.Detectable))));
        return language;
    }

    FrameworkElement Transcription()
    {
        var transcription = Ui.Column(12);
        // 正式轉錄引擎（R4.1、M§32.3；Qwen3-ASR 見 design-windows §8.4）
        var engine = S.TranscriptionEngine;
        // 「建議」跟著預設（「中文的字」是簡體的建議 Qwen3-ASR，M§138.1）
        var simplified = S.ChineseScript == "simplified";  // l10n-skip
        var engines = new List<(string, string)>
        {
            ("breeze", simplified ? L.T("Breeze ASR 25（聯發科）") : L.T("Breeze ASR 25（聯發科，建議）")),
            ("qwen", simplified ? L.T("Qwen3-ASR 1.7B（阿里巴巴，建議）") : L.T("Qwen3-ASR 1.7B（阿里巴巴）")), ("system", L.T("快速辨識")),
        };
        // 企業伺服器（R50.1）：登入過、公司沒有關掉伺服器轉錄（R50.9）才有。存著 server、公司卻不提供時顯示實際會用的 Breeze
        if (host.Enterprise.Transcribes) engines.Insert(0, ("server", host.Enterprise.DisplayName));
        var shown = engine is "qwen" or "system" || engine == "server" && host.Enterprise.Transcribes ? engine : "breeze";
        transcription.Children.Add(Ui.Combo(engines, shown, e =>
        {
            S.Set(AppSettings.TranscriptionEngineKey, e);
            if (e == "qwen") host.Models.AutoStart(ModelStore.Model.Qwen);
            host.Gpu.OfferQwenGpu();
            host.Runner.Wake();
            Show();
        }, L.T("正式轉錄")));
        transcription.Children.Add(Note(engine switch
        {
            "server" => host.Enterprise.Named(
                L.F("錄音會送到 %@（公司的伺服器）轉錄，轉完就刪；說話者辨識也在伺服器上做，聲紋只存在這台電腦。會參考詞彙表。連不上時會等，也可以改在這台電腦轉錄。", host.Enterprise.Host),
                L.T("錄音會送到拾音雲端轉錄，轉完就刪，扣方案的雲端轉錄分鐘；說話者辨識也在伺服器上做，聲紋只存在這台電腦。會參考詞彙表。忙碌時會等，也可以改在這台電腦轉錄。")),
            "system" => L.T("速度快很多，下載也小；但不參考詞彙表，英文專有名詞、人名比較容易錯。"),
            // 簡體的逐字稿本來就不轉繁體（M§32.5）
            "qwen" => (simplified
                ? L.T("會參考詞彙表，大陸口音、多人會議的漏字和同音字比 Breeze 少；阿里巴巴開源的模型，全程在這台電腦上跑、不連網；需要下載約 2.5 GB 的模型和 llama.cpp 的執行檔。")
                : L.T("會參考詞彙表，多人會議的漏字和同音字比 Breeze 少；阿里巴巴開源的模型，全程在這台電腦上跑、不連網，輸出會轉成台灣繁體；需要下載約 2.5 GB 的模型和 llama.cpp 的執行檔。")) + OtherEngines(),
            _ => L.T("會參考詞彙表，中英夾雜、專有名詞比較準；聯發科開源的台灣模型，需要下載約 1.7 GB。") + OtherEngines(),
        }));
        transcription.Children.Add(Ui.Toggle(L.T("轉錄時辨識說話者"), S.Diarize, on => S.Set(AppSettings.DiarizeKey, on)));
        // 喇叭的回音（R123、M§97）
        transcription.Children.Add(Ui.Toggle(L.T("轉錄前消除喇叭的回音"), S.EchoCancellation, on => S.Set(AppSettings.EchoCancellationKey, on)));
        transcription.Children.Add(Note(L.T("錄「麥克風＋電腦聲音」時，用喇叭開會的話麥克風也會收到對方的聲音。轉錄前先拿電腦聲音把這些回音扣掉，對方說的話比較不會聽錯；戴耳機、沒有回音時不會改動。錄音檔保留原本的聲音。")));
        transcription.Children.Add(Ui.Toggle(L.T("錄音中顯示即時逐字稿"), S.LiveTranscription, on => S.Set(AppSettings.LiveTranscriptionKey, on)));
        return transcription;
    }

    FrameworkElement Alerts()
    {
        var alerts = Ui.Column(12);
        // 會議結束時倒數自動停止（R95、M§69）：偵測會議關掉時停用
        var autoStop = Ui.Toggle(L.T("會議結束時自動停止錄音"), S.AutoStopOnMeetingEnd, on => S.Set(AppSettings.AutoStopOnMeetingEndKey, on));
        autoStop.IsEnabled = S.MeetingDetection;
        alerts.Children.Add(Ui.Toggle(L.T("偵測到線上會議時提醒錄音"), S.MeetingDetection, on =>
        {
            S.Set(AppSettings.MeetingDetectionKey, on);
            autoStop.IsEnabled = on;
        }));
        alerts.Children.Add(autoStop);
        alerts.Children.Add(Note(L.T("Zoom、Teams、Webex、Google Meet（瀏覽器）等開始用麥克風、拾音沒在錄音時提醒你，不會自動開始錄音。會議 app 停止用麥克風時倒數 60 秒，沒按「繼續錄」就停止並轉錄；關掉「自動停止」時只問要不要停止。")));
        foreach (var app in host.Detector.Muted)
            alerts.Children.Add(Ui.Bar(null, Ui.Text(L.F("不提醒：%@", MeetingDetector.DisplayName(app)), 13), Ui.Link(L.T("恢復提醒"), () => { host.Detector.Unmute(app); Show(); })));
        // 錄音島（M§57、R81.8、design-windows §11.21）
        alerts.Children.Add(Ui.Toggle(L.T("在螢幕上方顯示錄音島"), S.RecordingIsland, on => S.Set(AppSettings.RecordingIslandKey, on)));
        alerts.Children.Add(Note(L.T("錄音中在螢幕上方正中間顯示錄音的時間和提醒，全螢幕開會、分享畫面時也看得到，分享畫面拍不到它。偵測到線上會議時的「要開始錄音嗎？」也在這裡。")));
        // 忘了停止錄音（M§35、R48.5）
        alerts.Children.Add(Ui.Toggle(L.T("很久沒人說話時提醒，30 分鐘後自動停止"), S.IdleStop, on => S.Set(AppSettings.IdleStopKey, on)));
        alerts.Children.Add(Note(L.T("錄音中 15 分鐘沒人說話時提醒你；再 15 分鐘還是沒人說話就自動停止，只轉錄到最後有人說話的地方，錄音檔完整保留。")));
        alerts.Children.Add(Ui.Toggle(L.T("全域快捷鍵 Ctrl+Alt+Shift+R：在其他 app 裡也能開始或停止錄音"), S.GlobalHotKey, on =>
        {
            S.Set(AppSettings.GlobalHotKeyKey, on);
            host.HotKeyError = host.HotKeys.SetRecordEnabled(on);
            Show();
        }));
        if (S.GlobalHotKey && host.HotKeyError is { } error) alerts.Children.Add(Ui.Text(L.F("沒辦法註冊 Ctrl+Alt+Shift+R：%@", error), 12, color: Ui.Danger));
        alerts.Children.Add(Ui.Toggle(L.T("錄音中按 Ctrl+Alt+Shift+B 標記重點（在其他 app 裡也能用）"), S.BookmarkHotKey, on =>
        {
            S.Set(AppSettings.BookmarkHotKeyKey, on);
            host.HotKeys.SetBookmarkEnabled(on && host.Recorder.IsRecording);
        }));
        // 暫停麥克風（R116.6、M§90.1）
        alerts.Children.Add(Ui.Toggle(L.T("錄音中按 Ctrl+Alt+Shift+M 暫停或繼續錄麥克風（在其他 app 裡也能用）"), S.MicHotKey, on =>
        {
            S.Set(AppSettings.MicHotKeyKey, on);
            host.HotKeys.SetMicEnabled(on && host.Recorder.IsRecording);
        }));
        return alerts;
    }

    // MARK: 模型與空間（R9.4、R10.3、R108）：模型清單、儲存空間

    FrameworkElement ModelRows()
    {
        var transcribing = host.Runner.Running(JobLane.Transcribe) is not null;
        var models = Ui.Column(12);
        foreach (var (model, note) in new[]
                 {
                     (ModelStore.Model.Breeze, ""),
                     (ModelStore.Model.Qwen, MeetingLanguages.UiNames("qwen").Length == 0
                         ? L.T("中文、英文可選的引擎（阿里巴巴開源），約 2.5 GB，含 llama.cpp 的執行檔；「正式轉錄」選了它才會用。")
                         : L.F("中文、英文可選的引擎（阿里巴巴開源），約 2.5 GB，含 llama.cpp 的執行檔；「正式轉錄」選了它才會用，%@會議一律用。", MeetingLanguages.UiNames("qwen"))),
                     (ModelStore.Model.Japanese, L.F("%@會議用，574 MB。第一次轉錄這些語言的會議時會自動下載。", MeetingLanguages.UiNames("turbo"))),
                     (ModelStore.Model.FastRecognition, L.T("即時逐字稿和快速辨識用，約 240 MB。")),
                     (ModelStore.Model.Diarization, L.T("說話者辨識用，約 46 MB。")),
                     (ModelStore.Model.LanguageDetection, L.T("自動偵測會議語言用，60 MB。")),
                 })
        {
            // 語言偵測是錄音中在用的，其他的是轉錄在用：停用的原因分開寫（R160.7、M§140）
            models.Children.Add(model == ModelStore.Model.LanguageDetection
                ? ModelRow(model, host.Recorder.IsRecording, L.T("正在錄音，錄完才能刪除模型")) : ModelRow(model, transcribing));
            if (note.Length > 0) models.Children.Add(Note(note));
        }
        // Qwen 的 CUDA 版（design-windows §8.4）：有 NVIDIA 顯示卡或已經下載過才顯示
        if (host.Gpu.Kind == GpuAcceleration.Pack.Cuda || host.Models.StateOf(ModelStore.Model.QwenCuda) is not ModelStore.State.Missing)
        {
            models.Children.Add(ModelRow(ModelStore.Model.QwenCuda, transcribing));
            models.Children.Add(Note(L.T("有 NVIDIA 顯示卡、選了 Qwen3-ASR 時自動下載，Qwen 的轉錄會快很多。272 MB，解開約 610 MB（llama.cpp 官方的 CUDA 版，要先有上面的 NVIDIA 顯示卡加速）。刪除後不會再自動下載。")));
        }
        // NVIDIA 顯示卡加速（R27 R4.6）：只在有 NVIDIA 顯示卡的 x64 電腦（或已經下載過）顯示
        if (host.Gpu.Kind == GpuAcceleration.Pack.Cuda || host.Models.StateOf(ModelStore.Model.GpuCuda) is not ModelStore.State.Missing)
        {
            var inUse = PackInUse(ModelStore.Model.GpuCuda);
            models.Children.Add(ModelRow(ModelStore.Model.GpuCuda, transcribing || inUse,
                inUse ? L.T("轉錄正在用這個元件，重新開啟拾音後才能刪除") : null));
            models.Children.Add(Note(L.T("有 NVIDIA 顯示卡時自動下載，轉錄會快很多。685 MB，解開約 1.1 GB（whisper.cpp 官方的 CUDA 版）。刪除後不會再自動下載。")));
        }
        // AMD 顯示卡加速（R27 R4.7）：只在有 AMD 顯示卡（沒有 NVIDIA）的 x64 電腦（或已經下載過）顯示；Qwen 的 Intel 版先不做（R4.8）
        if ((host.Gpu.Kind == GpuAcceleration.Pack.Vulkan && !host.Gpu.CheckFirst) || host.Models.StateOf(ModelStore.Model.QwenVulkan) is not ModelStore.State.Missing)
        {
            models.Children.Add(ModelRow(ModelStore.Model.QwenVulkan, transcribing));
            models.Children.Add(Note(L.F("有 AMD 顯示卡、選了 Qwen3-ASR 時自動下載，Qwen 改用顯示卡轉錄。%@，解開約 %@（llama.cpp 官方的 Vulkan 版）。刪除後不會再自動下載。",
                Recorder.ByteCount(ModelStore.QwenVulkan.Size), Recorder.ByteCount(Unpacked(ModelStore.QwenVulkan)))));
        }
        if (host.Gpu.Kind == GpuAcceleration.Pack.Vulkan || host.Models.StateOf(ModelStore.Model.GpuVulkan) is not ModelStore.State.Missing)
        {
            var inUse = PackInUse(ModelStore.Model.GpuVulkan);
            models.Children.Add(ModelRow(ModelStore.Model.GpuVulkan, transcribing || inUse,
                inUse ? L.T("轉錄正在用這個元件，重新開啟拾音後才能刪除") : null));
            // Intel：先檢查才用顯示卡，寫出規則和結果（R4.8）
            models.Children.Add(Note(host.Gpu.CheckFirst
                ? L.F("有 Intel 顯示卡時自動下載。第一次正式轉錄時，先用這場錄音的一段比對顯示卡和 CPU，結果一樣、顯示卡又比較快才改用顯示卡。%@，解開約 %@（拾音用同一版 whisper.cpp 建的 Vulkan 版）。刪除後不會再自動下載。",
                    Recorder.ByteCount(ModelStore.GpuVulkan.Size), Recorder.ByteCount(Unpacked(ModelStore.GpuVulkan)))
                : L.F("有 AMD 顯示卡時自動下載，正式轉錄改用顯示卡。%@，解開約 %@（拾音用同一版 whisper.cpp 建的 Vulkan 版）。刪除後不會再自動下載。",
                    Recorder.ByteCount(ModelStore.GpuVulkan.Size), Recorder.ByteCount(Unpacked(ModelStore.GpuVulkan)))));
            if (host.Gpu.CheckFirst && host.Models.IsInstalled(ModelStore.Model.GpuVulkan))
                models.Children.Add(Note(host.Gpu.CheckState switch
                {
                    GpuAcceleration.CheckGpu => L.T("檢查通過：正式轉錄用顯示卡。"),
                    GpuAcceleration.CheckCpu => L.T("這台電腦的顯示卡沒有通過檢查（沒有比 CPU 快、結果跟 CPU 不一樣，或出錯）：正式轉錄用 CPU。"),
                    GpuAcceleration.CheckRunning => L.T("正在檢查顯示卡。"),
                    _ => L.T("還沒檢查：下一次正式轉錄時檢查。"),
                }));
        }
        // 下載來源（R157、M§132.4）：連不到 Hugging Face、而且是簡體介面或地區是中國大陸時，上面加一列提示（同模型列的兩行：標題、小字）和「改用 hf-mirror.com」
        var source = S.ModelDownloadSource;
        if (ModelSource.SuggestsMirror(source, host.Models.ConnectivityFailed, L.Simplified, System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName))
            models.Children.Add(Ui.Bar(null,
                Ui.Column(4, Ui.Text(L.T("連不到 Hugging Face"), 14), Ui.Caption(L.T("在中國大陸的話，可以改從 hf-mirror.com 下載。"))),
                Ui.Button(L.T("改用 hf-mirror.com"), () => ChooseModelSource(ModelSource.Mirror)), 12));
        models.Children.Add(Ui.Combo(new[] { (ModelSource.HuggingFace, L.T("Hugging Face（官方）")), (ModelSource.Mirror, L.T("hf-mirror.com（鏡像）")) },
            source, ChooseModelSource, L.T("下載來源")));
        models.Children.Add(Note(L.T("hf-mirror.com 是第三方架設的鏡像，給連不到 Hugging Face 的地區（例如中國大陸）用。不管從哪裡下載，每個檔案都會比對拾音內建的 SHA-256，跟官方的不一樣就不使用。")));
        return models;
    }

    /// <summary>選了下載來源（R157.3）：存起來，下載中、失敗的模型改從新的來源下載</summary>
    void ChooseModelSource(string source)
    {
        if (source == S.ModelDownloadSource) return;
        S.Set(AppSettings.ModelDownloadSourceKey, source);
        host.Models.SourceChanged();
        Show();
    }

    /// <summary>元件已經載入時刪不掉（DLL 在用），重新開啟拾音之後才能刪</summary>
    bool PackInUse(ModelStore.Model pack) =>
        WhisperEngine.LoadedDirectory is { } loaded && string.Equals(loaded, host.Models.Directory(pack), StringComparison.OrdinalIgnoreCase);

    /// <summary>壓縮檔解開之後的大小（解出來的檔案加起來）</summary>
    static long Unpacked(ModelStore.ModelInfo info) => info.Files.Sum(f => f.Extract?.Sum(e => e.Size) ?? f.Size);

    FrameworkElement StorageRows()
    {
        var audio = Size(host.Paths.Audio);
        var modelBytes = Size(host.Paths.Models);
        var place = Ui.Link(host.Paths.Home, () => Shell.Reveal(host.Paths.Database));
        return Ui.Column(10,
            Ui.Bar(Ui.Text(MeetingLanguages.Ui("錄音", "Recordings"), 14), null, Ui.Text(Recorder.ByteCount(audio), 14, color: Ui.Secondary)),
            Ui.Bar(Ui.Text(L.T("模型"), 14), null, Ui.Text(Recorder.ByteCount(modelBytes), 14, color: Ui.Secondary)),
            Ui.Toggle(L.T("轉錄完成後把錄音壓縮成 m4a（約每小時 43 MB）"), S.CompressAudio, on => S.Set(AppSettings.CompressAudioKey, on)),
            Ui.Bar(Ui.Text(L.T("資料位置"), 14), null, place));
    }

    static long Size(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        try { return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length); }
        catch (IOException) { return 0; }
    }

    FrameworkElement ModelRow(ModelStore.Model model, bool deleteDisabled, string? disabledReason = null)
    {
        var state = host.Models.StateOf(model);
        var info = ModelStore.Info(model);
        var left = Ui.Column(4, Ui.Text(info.Name, 14));
        switch (state)
        {
            case ModelStore.State.Downloading { Total: > 0 }:
                var (bar, caption) = downloading[model] = (new ProgressBar(), Ui.Caption(""));
                FillDownload(model, bar, caption);
                left.Children.Add(bar);
                left.Children.Add(caption);
                break;
            case ModelStore.State.Downloading: left.Children.Add(new ProgressBar { IsIndeterminate = true }); break;
            case ModelStore.State.Paused p:
                left.Children.Add(Ui.Caption(p.Received > 0 ? L.F("已暫停（%@）", Recorder.ByteCount(p.Received)) : L.T("已暫停，可以接著下載")));
                break;
            case ModelStore.State.Verifying: left.Children.Add(Ui.Caption(L.T("正在驗證檔案…"))); break;
            case ModelStore.State.Installed: left.Children.Add(Ui.Text(L.T("已下載"), 12, color: Ui.Celadon)); break;
            case ModelStore.State.Failed f: left.Children.Add(Ui.Text(f.Message, 12, color: Ui.Danger)); break;
            default: left.Children.Add(Ui.Caption(L.T("還沒下載"))); break;
        }
        // 下載、暫停、繼續下載是同一個位置的同一顆：按了焦點留著
        Button Download(Button button)
        {
            button.Tag = $"model.{model}";
            return button;
        }
        FrameworkElement? right = state switch
        {
            ModelStore.State.Downloading => Download(Ui.Button(L.T("暫停"), () => host.Models.Pause(model))),
            ModelStore.State.Verifying => null,
            ModelStore.State.Installed => DeleteButton(model, info.Name, deleteDisabled, disabledReason),
            ModelStore.State.Paused or ModelStore.State.Failed => Download(Ui.Button(L.T("繼續下載"), () => host.Models.Start(model))),
            _ => Download(Ui.Button(L.T("下載"), () => host.Models.Start(model), accent: true)),
        };
        return Ui.Bar(null, left, right, 12);
    }

    /// <summary>模型的「刪除…」（R160.8：會開確認的加「…」）：確認同一種彈窗（R106.2）；正在轉錄時停用，滑過寫原因（R160.7）</summary>
    FrameworkElement DeleteButton(ModelStore.Model model, string name, bool disabled, string? reason = null)
    {
        var button = Ui.Button(L.T("刪除…"), () => { });
        button.Tag = $"model.{model}.delete";   // 每個模型一顆同名的：別的模型下載好、暫停時重畫，照名字認不出是哪一顆
        button.IsEnabled = !disabled;
        button.Click += async (_, _) =>
        {
            // 事件裡的 async 同 async void：沒接到的例外會直接結束 app
            try
            {
                if (await Dialogs.Confirm(this, L.F("刪除「%@」？", name), L.T("之後要用的時候需要重新下載。"), L.T("刪除"), destructive: true))
                {
                    host.Models.Delete(model);
                    Show();
                }
            }
            catch (Exception e) { Log.Error($"delete model dialog failed: {e.GetType().Name} 0x{e.HResult:X8}"); }
        };
        return Ui.Reasoned(button, reason ?? L.T("正在轉錄，完成後才能刪除模型"));
    }

    // MARK: 一般（R108）：介面語言、顯示、引導和搜尋索引、匿名使用統計（原本「進階」的一部分）

    FrameworkElement General()
    {
        var column = Ui.Column(16);
        // 介面語言（D57）：Windows 沒有替桌面 app 個別設定語言的地方
        // 語言的名稱用各自的語言寫
        var language = Ui.Combo(new[] { ("", L.T("跟著 Windows")), ("zh", "繁體中文"), ("zh-Hans", "简体中文"), ("en", "English") }, S.String(AppSettings.InterfaceLanguageKey) ?? "",  // l10n-skip
            v => { S.Set(AppSettings.InterfaceLanguageKey, v.Length == 0 ? null : v); App.Current.Notice(L.T("重新打開拾音後換成新的介面語言")); }, L.T("介面語言"));
        column.Children.Add(Section(L.T("介面"), language));
        // 會議內容的文字大小（R59.1）：快捷鍵改的也是這個設定
        var levels = Enumerable.Range(TextSizes.Min, TextSizes.Max - TextSizes.Min + 1);
        var textSize = Ui.Combo(levels.Select(l => (l, TextSizes.Label(l))), S.TextSize, l => S.Set(AppSettings.TextSizeKey, (double)l), L.T("會議內容的文字大小"));
        // 分享畫面時藏起拾音的視窗（R77、design-windows §11.19）
        var hide = Ui.Toggle(L.T("分享畫面時藏起拾音的視窗"), S.HideFromScreenSharing, on => { S.Set(AppSettings.HideFromScreenSharingKey, on); WindowCapture.Set(on); });
        column.Children.Add(Section(L.T("顯示"), textSize, Note(L.T("紀錄、逐字稿、提問、即時逐字稿和我的筆記的文字。也可以用 Ctrl+加號、Ctrl+減號調整，Ctrl+0 回到標準大小。")),
            hide, Note(L.T("打開後，用 Zoom、Teams、Google Meet 分享整個螢幕時，別人看不到拾音（例如其他會議的紀錄）。截圖、螢幕錄影也拍不到拾音。"))));
        rebuildSearch = Ui.Button(L.T("重建搜尋索引"), () => _ = RebuildSearchIndex());
        Ui.Busy(rebuildSearch, rebuildingSearch);
        column.Children.Add(Section(L.T("其他"),
            Ui.Button(L.T("重新顯示首次使用引導"), () => { S.Set(AppSettings.OnboardingKey, false); App.Current.ShowOnboarding(); }),
            rebuildSearch));
        // 從網址匯入的使用說明（R156.3、M§131.2）：同意的時間、撤回
        if (MediaImport.Consented(S) && MediaImport.ConsentDate(S) is { } agreed)
            column.Children.Add(Section(L.T("從網址匯入"), Ui.Bar(Ui.Text(L.F("已同意使用說明（%@）", DateText.String(DateOnly.FromDateTime(agreed.LocalDateTime))), 14), null,
                Ui.Button(L.T("撤回同意"), () => { host.Controller.WithdrawMediaImportConsent(); Show(); }, tooltip: L.T("排著的、下載中的也會取消")))));
        else
            column.Children.Add(Section(L.T("從網址匯入"), Note(L.T("第一次從網址匯入影片、音檔時會先說明，同意後才能用。"))));
        // 匿名使用統計（M§30.5、R40.4）：有統計網址的版本才有。放在最下面、只留一行，開關收在「詳細…」裡
        if (host.Usage.IsOffered)
            column.Children.Add(Ui.Card(Ui.Bar(Ui.Text(L.T("匿名使用統計"), 14), null, Ui.Button(L.T("詳細…"), ShowUsageStats))));
        return column;
    }

    bool rebuildingSearch;
    /// <summary>設定頁會重建：做完時打開的是現在畫面上的那一顆</summary>
    Button? rebuildSearch;

    /// <summary>重建搜尋索引（M§118.3）：整張表重寫，逐字稿多了要好幾秒，在背景做，做的時候按鈕關掉</summary>
    async Task RebuildSearchIndex()
    {
        if (rebuildingSearch) return;
        rebuildingSearch = true;
        if (rebuildSearch is { } button) Ui.Busy(button, true);
        try
        {
            await Task.Run(host.Db.RebuildSearchIndex);
            App.Current.Notice(L.T("搜尋索引已重建"));
        }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Log.Error($"rebuild search index failed: {e.SqliteErrorCode}");
            App.Current.Notice(e.Message);
        }
        finally
        {
            rebuildingSearch = false;
            if (rebuildSearch is { } now) Ui.Busy(now, false);
        }
    }

    /// <summary>yt-dlp（從網址匯入用，R156.4、M§131.3）：裝了才列，版本、大小、刪除（下次用到再下載）</summary>
    FrameworkElement? MediaToolSection()
    {
        if (!MediaTool.IsInstalled(host.Paths, S)) return null;
        var detail = Ui.Text(Shiyin.Services.Capture.Recorder.ByteCount(MediaTool.InstalledSize(host.Paths, S)), 12, color: Ui.Secondary);
        _ = FillVersion();
        async Task FillVersion()
        {
            if (await MediaTool.InstalledVersion(host.Paths, S) is { } version) detail.Text = version + " · " + detail.Text;
        }
        var delete = Ui.Button(L.T("刪除"), () => { MediaTool.Remove(host.Paths, S); Show(); });
        delete.IsEnabled = host.Runner.Running(JobLane.Download) is null;
        return Section(L.T("從網址匯入"), Ui.Bar(Ui.Column(2, Ui.Text("yt-dlp", 14), detail), null, delete),  // l10n-skip
            Note(L.T("從網址匯入影片、音檔時用的開源下載工具，每天檢查一次新版。刪掉的話下次用到再下載。")));
    }

    // MARK: 檢查與更新（R10.6、R108）：目前版本、更新；回報問題、關於拾音（原本「進階」的更新、其他）

    FrameworkElement Status()
    {
        var column = Ui.Column(16);
        var update = Ui.Column(8, Ui.Bar(Ui.Text(L.T("目前版本"), 14), null, Ui.Text(host.Version, 14, color: Ui.Secondary)));
        if (host.Updater is { } updater)
        {
            (updateRows, updateLabel, updateBar) = (Ui.Column(8), null, null);
            FillUpdate(updater);
            update.Children.Add(updateRows);
        }
        else update.Children.Add(Note(L.T("這個版本沒有更新金鑰（開發版），不會檢查更新。")));
        column.Children.Add(Section(L.T("更新"), update));
        column.Children.Add(Section(L.T("其他"),
            Ui.Button(L.T("回報問題…"), () => App.Current.ShowReport()),
            Ui.Button(L.T("關於拾音"), () => App.Current.ShowAbout())));
        return column;
    }

    // MARK: 讓 AI 工具讀取會議（本地 MCP，R69、M§44.4、design-windows §11.12）、AI 工具可以做的事（R158、M§133.5、design-windows §11.80）

    FrameworkElement Mcp()
    {
        var blocked = host.Enterprise.Account?.Mcp == false;
        var enabled = S.McpEnabled && !blocked;
        var toggle = Ui.Toggle(L.T("讓 AI 工具讀取會議"), enabled, on => { if (on) S.Set(AppSettings.McpEnabledKey, true); else S.Remove(AppSettings.McpEnabledKey); Show(); });
        toggle.IsEnabled = !blocked;
        var column = Ui.Column(10, toggle, Note(blocked ? L.T("公司的企業伺服器關掉了這個功能。")
            : L.T("Claude Code、Claude Desktop、Codex 等支援 MCP 的 AI 工具可以搜尋、讀你的會議紀錄和逐字稿，拾音不用開著。讀到的內容會交給那個 AI 工具處理，跟整理會議紀錄一樣會離開這台電腦。")));
        if (!enabled) return column;
        column.Children.Add(McpAccessChoice());
        column.Children.Add(McpClientList());
        return column;
    }

    // AI 工具的清單（R170、M§143.3、design-windows §11.12）：這台電腦上有的工具一列一個；狀態、結果留在這頁的欄位，重畫時照舊
    readonly Dictionary<McpClient, McpClientState> mcpStates = [];
    (McpClient? Client, McpSetup.Outcome Result)? mcpOutcome;
    McpClient? mcpBusy;
    // 最新一次畫的清單：加入、移除跑到一半時這頁可能重畫過，跑完要更新畫面上那一份（不是開始時那份已經拿下來的）
    Action? mcpRender;
    // 每次加入、移除加一：比它早開始的檢查結果是舊的，回來時不用（不然會把剛加好的那一列蓋回「加入」）
    readonly Dictionary<McpClient, int> mcpGeneration = [];
    // CLI 的檢查（claude、codex 的 mcp get 要跑幾秒）：同一個工具同時只跑一個，10 秒內問過的不再問（Enterprise.Changed 很常讓這頁重畫）
    readonly HashSet<McpClient> mcpChecking = [];
    readonly Dictionary<McpClient, DateTime> mcpCheckedAt = [];

    FrameworkElement McpClientList()
    {
        var env = McpEnvironment();
        var server = McpServerPath();
        var home = McpSetup.CustomHome();
        var installed = McpClients.All.Where(c => McpClients.Installed(c, env)).ToList();
        var list = Ui.Column(12, Ui.Text(L.T("加到 AI 工具"), 14, bold: true));
        if (installed.Count == 0) list.Children.Add(Note(L.T("這台電腦上沒有找到支援的 AI 工具，可以用「其他工具」複製設定自己貼上。")));
        var holders = installed.Select(_ => new Border()).ToList();
        var other = new Border();
        void RenderAll()
        {
            for (var i = 0; i < installed.Count; i++) holders[i].Child = McpRow(installed[i]);
            other.Child = OtherTools();
        }
        mcpRender = RenderAll;
        // expected：這個動作成功後應該是什麼狀態（之後問不出來時用）
        async Task Run(McpClient client, McpClientStatus expected, Func<Task<McpSetup.Outcome>> action)
        {
            if (mcpBusy is not null) return;
            mcpBusy = client;
            mcpGeneration[client] = mcpGeneration.GetValueOrDefault(client) + 1;
            mcpOutcome = null;
            RenderAll();
            McpSetup.Outcome result;
            // 事件裡的 async 同 async void：沒接到的例外會直接結束 app
            try { result = await action(); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Log.Error($"mcp setup failed: {e.GetType().Name}");
                result = new McpSetup.Outcome(false, e.Message);
            }
            mcpStates[client] = (await McpStatus(client, env)).Resolved(mcpStates.GetValueOrDefault(client), result.Ok ? expected : null);
            mcpCheckedAt[client] = DateTime.UtcNow;
            mcpOutcome = (client, result);
            mcpBusy = null;
            Ui.Guard(() => mcpRender?.Invoke());
        }
        MenuFlyout RemoveMenu(McpClient client)
        {
            var menu = new MenuFlyout();
            menu.Items.Add(Ui.DangerItem(L.F("從 %@ 移除", McpClients.ShortName(client)), () => _ = Run(client, McpClientStatus.NotAdded, () => McpRemove(client, env)),
                enabled: mcpBusy is null, icon: null, glyph: "\uE738"));
            return menu;
        }
        TextBlock? Message(McpClient? client) => mcpOutcome is { } o && o.Client == client
            ? Ui.Text(o.Result.Message, 12, color: o.Result.Ok ? Ui.Secondary : Ui.Danger, select: true) : null;
        FrameworkElement McpRow(McpClient client)
        {
            var name = McpClients.Name(client);
            var state = mcpStates.GetValueOrDefault(client) ?? new McpClientState(McpClientStatus.Checking);
            var left = Ui.Column(2, Ui.Text(name, 14));
            if (state.Status == McpClientStatus.Unreadable) left.Children.Add(Ui.Text(state.Reason ?? "", 12, color: Ui.Danger, select: true));
            else if (Message(client) is { } message) left.Children.Add(message);
            FrameworkElement? right = null;
            if (mcpBusy == client || state.Status == McpClientStatus.Checking)
                right = new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            else if (state.Status is McpClientStatus.NotAdded or McpClientStatus.Unknown)
            {
                var add = Ui.Button(L.T("加入"), () => _ = Run(client, McpClientStatus.Added, () => McpAdd(client, env, server, home)));
                add.IsEnabled = mcpBusy is null;
                AutomationProperties.SetName(add, $"{L.T("加入")} {name}");
                right = add;
            }
            else if (state.Status == McpClientStatus.Added)
            {
                var more = Ui.QuietIcon("\uE712", L.T("更多"), L.F("從 %@ 移除", McpClients.ShortName(client)), null, 16);
                more.Flyout = RemoveMenu(client);
                more.IsEnabled = mcpBusy is null;
                AutomationProperties.SetName(more, $"{L.T("更多")} {name}");
                right = Ui.Row(8, new FontIcon { Glyph = "\uE73E", FontSize = 13, Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Center,
                    RenderTransform = new TranslateTransform { Y = -3 } },   // 打勾的字形偏下，對齊「已加入」的字
                    Ui.Text(L.T("已加入"), 13, color: Ui.Secondary, wrap: false), more);
                ((StackPanel)right).VerticalAlignment = VerticalAlignment.Center;
            }
            // 左欄空著，間距設 0（不然整列比標題往右縮），按鈕自己留距離
            if (right is not null) right.Margin = new Thickness(12, 0, 0, 0);
            var row = Ui.Bar(null, left, right, spacing: 0);
            // 右鍵整列都算（透明的底才點得到空白處），同「⋯」
            row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            if (state.Status == McpClientStatus.Added) row.ContextFlyout = RemoveMenu(client);
            return row;
        }
        FrameworkElement OtherTools()
        {
            // 「複製」在翻譯表是 Duplicate（複製一份範本），這裡是 Copy（同 Mac）
            var copy = new DropDownButton { Content = MeetingLanguages.Ui("複製", "Copy"), VerticalAlignment = VerticalAlignment.Center, Flyout = new MenuFlyout
            {
                Items =
                {
                    Ui.Item(L.T("複製 Claude Code 指令"), () => { Copy.Text(McpSetup.ClaudeCodeCommand(server, home)); Copied(); }),
                    Ui.Item(L.T("複製設定（JSON）"), () => { Copy.Text(McpSetup.ConfigJson(server, home)); Copied(); }),
                },
            } };
            var left = Ui.Column(2, Ui.Text(L.T("其他工具"), 14), Note(L.T("其他支援 MCP 的工具：複製設定，自己貼到那個工具的設定裡。")));
            if (Message(null) is { } message) left.Children.Add(message);
            copy.Margin = new Thickness(12, 0, 0, 0);
            return Ui.Bar(null, left, copy, spacing: 0);
        }
        void Copied()
        {
            mcpOutcome = (null, new McpSetup.Outcome(true, L.T("已複製")));
            RenderAll();
        }
        foreach (var holder in holders) list.Children.Add(holder);
        list.Children.Add(other);
        // 每次畫這頁時看一次：JSON 的馬上看設定檔；CLI 的在背景問，第一次跑完前那一列轉圈，之後先顯示上次的
        foreach (var client in installed)
        {
            if (McpClients.ConfigPath(client, env) is { } path) mcpStates[client] = McpSetup.ConfigStatus(client, path);
            else if (mcpBusy != client && !mcpChecking.Contains(client)
                && !(mcpStates.ContainsKey(client) && DateTime.UtcNow - mcpCheckedAt.GetValueOrDefault(client) < TimeSpan.FromSeconds(10)))
                _ = Refresh(client);
        }
        async Task Refresh(McpClient client)
        {
            mcpChecking.Add(client);
            var started = mcpGeneration.GetValueOrDefault(client);
            var state = await McpStatus(client, env);
            mcpChecking.Remove(client);
            mcpCheckedAt[client] = DateTime.UtcNow;
            if (mcpBusy == client || mcpGeneration.GetValueOrDefault(client) != started) return;
            mcpStates[client] = state.Resolved(mcpStates.GetValueOrDefault(client));
            Ui.Guard(() => mcpRender?.Invoke());
        }
        RenderAll();
        return list;
    }

    /// <summary>DEBUG 版不碰使用者真的 AI 工具設定（M§143.2，同 Mac 的 debugRefusal）：JSON 的要 SHIYIN_MCP_CLIENT_HOME，
    /// Claude Code 要 CLAUDE_CONFIG_DIR、Codex 要 CODEX_HOME 指到暫存資料夾，不然加入、移除回錯誤</summary>
    static McpSetup.Outcome? McpDebugRefusal(McpClient client)
    {
#if DEBUG
        var name = client switch { McpClient.ClaudeCode => "CLAUDE_CONFIG_DIR", McpClient.Codex => "CODEX_HOME", _ => "SHIYIN_MCP_CLIENT_HOME" };
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)))
            return new McpSetup.Outcome(false, $"DEBUG: set {name} to a scratch folder");   // l10n-skip
#endif
        return null;
    }

    /// <summary>找工具、設定檔的位置。DEBUG 的 SHIYIN_MCP_CLIENT_HOME 指到暫存資料夾時只看那裡（不碰使用者真的設定檔，M§143.4）</summary>
    McpClientEnvironment McpEnvironment()
    {
        string? debugHome = null;
#if DEBUG
        if (Environment.GetEnvironmentVariable("SHIYIN_MCP_CLIENT_HOME") is { Length: > 0 } debug) debugHome = debug;
#endif
        return new McpClientEnvironment(
            debugHome ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), debugHome is not null,
            ClaudeDesktopConfig(), host.Locator.HasClaudeDesktop(), host.Tools.Find("claude") is not null, host.Tools.Find("codex") is not null,
            Environment.GetEnvironmentVariable("COPILOT_HOME"), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
    }

    async Task<McpClientState> McpStatus(McpClient client, McpClientEnvironment env) =>
        McpClients.ConfigPath(client, env) is { } path ? McpSetup.ConfigStatus(client, path)
            : await McpSetup.CliStatus(host.Tools.Find(McpClients.Cli(client)!), host.Processes);

    Task<McpSetup.Outcome> McpAdd(McpClient client, McpClientEnvironment env, string server, string? home) => McpDebugRefusal(client) is { } refusal
        ? Task.FromResult(refusal) : client switch
    {
        McpClient.ClaudeCode => McpSetup.AddToClaudeCode(host.Tools.Find("claude"), host.Processes, server, home),
        McpClient.Codex => McpSetup.AddToCodex(host.Tools.Find("codex"), host.Processes, server, home),
        _ => Task.FromResult(McpSetup.AddToConfigFile(client, McpClients.ConfigPath(client, env)!, server, home)),
    };

    Task<McpSetup.Outcome> McpRemove(McpClient client, McpClientEnvironment env) =>
        McpDebugRefusal(client) is { } refusal ? Task.FromResult(refusal)
        : McpClients.ConfigPath(client, env) is { } path ? Task.FromResult(McpSetup.RemoveFromConfigFile(client, path))
            : McpSetup.RemoveFromCli(client, host.Tools.Find(McpClients.Cli(client)!), host.Processes);

    /// <summary>
    /// AI 工具可以做的事（R158.1、M§133.5、design-windows §11.80）：三個選項，下面一行說明照選的。
    /// 修改、刪除要使用者自己選；只能讀取時不留值（同 Mac）。shiyin-mcp.exe 每次叫工具都重讀設定，改了馬上生效
    /// </summary>
    FrameworkElement McpAccessChoice()
    {
        McpAccess[] options = [McpAccess.Read, McpAccess.Edit, McpAccess.Delete];
        var current = S.McpAccess;
        var choice = new RadioButtons { Header = L.T("AI 工具可以做的事") };
        foreach (var label in new[] { L.T("只能讀取"), L.T("可以修改"), L.T("可以修改和刪除") }) choice.Items.Add(label);
        choice.SelectedIndex = Array.IndexOf(options, current);
        var note = Note(McpAccessNote(current));
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedIndex < 0) return;
            var chosen = options[choice.SelectedIndex];
            // 載入時、選回原本的不寫設定
            if (chosen == S.McpAccess) return;
            if (chosen == McpAccess.Read) S.Remove(AppSettings.McpAccessKey); else S.Set(AppSettings.McpAccessKey, chosen.Code());
            note.Text = McpAccessNote(chosen);
        };
        return Ui.Column(6, choice, note);
    }

    /// <summary>選的權限能做什麼（同 Mac 的 MCPSettings.accessNote）</summary>
    static string McpAccessNote(McpAccess access) => access switch
    {
        McpAccess.Edit => L.T("AI 工具可以改會議紀錄、標題、日期、參與者、資料夾、說話者的名字，也可以取代逐字稿裡的字。改過的會議紀錄可以從版本紀錄復原。正在錄音、轉錄或整理的會議不能改。"),
        McpAccess.Delete => L.T("AI 工具可以改會議紀錄、標題、日期、參與者、資料夾、說話者的名字，也可以取代逐字稿裡的字，或把會議移到垃圾桶（30 天內可以還原）。改過的會議紀錄可以從版本紀錄復原。正在錄音、轉錄或整理的會議不能改。"),
        _ => L.T("AI 工具只能搜尋、讀會議，不能改。"),
    };

    /// <summary>shiyin-mcp.exe：安裝版跟 Shiyin.exe 同一個資料夾；DEBUG 可以用 SHIYIN_MCP_SERVER 指到 dotnet build 的輸出</summary>
    static string McpServerPath()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("SHIYIN_MCP_SERVER") is { Length: > 0 } debug) return debug;
#endif
        return Shiyin.Services.Mcp.McpSetup.ServerPath(AppContext.BaseDirectory);
    }

    /// <summary>
    /// Claude Desktop 的設定檔：MSIX 版（Store、官網的安裝檔）的 AppData 被虛擬化，只讀套件自己的 LocalCache\Roaming\Claude
    /// （寫到 %APPDATA%\Claude 它讀不到，連它自己的「Edit Config」都開錯檔，anthropics/claude-code#26073）。
    /// 裝了 MSIX 版（還沒開過、資料夾還不在也算）或有那個資料夾就寫那裡，都沒有才寫 %APPDATA%\Claude（舊的安裝方式）。
    /// DEBUG 測試用 SHIYIN_MCP_CLIENT_HOME（McpEnvironment）
    /// </summary>
    static string ClaudeDesktopConfig()
    {
        var msix = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", WindowsToolLocator.ClaudeFamily,
            "LocalCache", "Roaming", "Claude");
        var installed = Directory.Exists(msix) || Packages.ByFamily(WindowsToolLocator.ClaudeFamily).Count > 0;
        var folder = installed ? msix : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude");
        return Path.Combine(folder, "claude_desktop_config.json");
    }

    // MARK: 企業伺服器的加入連結（R49、design-windows §12.11；帳號那一頁在 AccountViews）

    /// <summary>
    /// 加入連結（R49.7、M§36.2）：讀伺服器的 info，問「加入 主機 的企業伺服器？」（伺服器給的名稱只當成自稱），加入就照「登入」
    /// （瀏覽器 → shiyin://auth）。已經登入同一台：說已經加入；登入的是別台：不先登出，新的登入成功了才換（EnterpriseServer.CompleteSignIn）。
    /// async void：連結誰都做得出來，任何例外都接住（log 只寫型別），不能讓 app 當掉
    /// </summary>
    public async void ConfirmJoin(string text)
    {
        try { await Join(text); }
        catch (Exception e)
        {
            Log.Error($"join failed: {e.GetType().Name}");
            await Message(L.T("沒辦法加入"), EnterpriseException.Of(EnterpriseFailure.NotShiyin, cloud: false).Message);
        }
    }

    async Task Join(string text)
    {
        var server = host.Enterprise;
        if (EnterpriseServer.Normalized(text, server.AllowLocalHttp) is not { } url)
        {
            await Message(L.T("沒辦法加入"), EnterpriseException.Of(EnterpriseFailure.InvalidUrl).Message);
            return;
        }
        var hostName = EnterpriseServer.DisplayHost(url);
        if (server.IsSignedIn && server.SavedUrl is { } saved && EnterpriseServer.SameServer(saved, url) && server.Account is { } account)
        {
            await Message(L.F("已經加入「%@」了", account.ServerName), L.F("這台電腦已經用 %@ 登入 %@。", account.Email, hostName));
            return;
        }
        EnterpriseInfo info;
        try { info = await server.FetchInfo(url); }
        catch (EnterpriseException e)
        {
            await Message(L.T("沒辦法加入"), e.Message);
            return;
        }
        var detail = L.F("這台伺服器自稱「%@」。", info.Name) + "\n\n"
            + JoinDetail(hostName, info);
        if (server.Account is { } current)
            detail += "\n\n" + L.F("登入成功之後，才會登出目前的「%@」（%@）；沒有登入成功就維持原本的登入。", current.ServerName, server.Host);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, Title = Ui.DialogTitle(L.F("加入 %@ 的企業伺服器？", hostName)),
            Content = Ui.Text(detail, 14), PrimaryButtonText = MeetingLanguages.Ui("加入", "Join"), CloseButtonText = L.T("取消"), DefaultButton = ContentDialogButton.Primary,
        };
        ContentDialogResult answer;
        try { answer = await Dialogs.Show(dialog); }
        catch (Exception e) { Log.Error($"join dialog failed: {e.GetType().Name}"); return; }
        if (answer != ContentDialogResult.Primary) return;
        try
        {
            var attempt = await server.BeginSignIn(url.ToString());
            await Windows.System.Launcher.LaunchUriAsync(attempt.LoginUrl);
        }
        catch (EnterpriseException e) { await Message(L.T("沒辦法登入"), e.Message); }
    }

    /// 加入前的說明：照伺服器提供的寫（公司可以關掉伺服器轉錄、整理，R50.9、R51；同 Mac 的 EnterpriseJoin.joinDetail）
    static string JoinDetail(string hostName, EnterpriseInfo info) => (info.TranscriptionEnabled != false, info.Llm) switch
    {
        (true, true) => L.F("會打開 %@ 的登入頁，用公司帳號登入。登入後錄音交給公司的伺服器轉錄，整理也用公司設定的模型。", hostName),
        (true, false) => L.F("會打開 %@ 的登入頁，用公司帳號登入。登入後錄音交給公司的伺服器轉錄。", hostName),
        (false, true) => L.F("會打開 %@ 的登入頁，用公司帳號登入。公司的伺服器沒有提供轉錄，錄音照樣在這台電腦上轉錄；登入後整理用公司設定的模型。", hostName),
        (false, false) => L.F("會打開 %@ 的登入頁，用公司帳號登入。公司的伺服器沒有提供轉錄，錄音照樣在這台電腦上轉錄。", hostName),
    };

    async Task Message(string title, string text)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, Title = Ui.DialogTitle(title), Content = Ui.Text(text, 14),
            CloseButtonText = L.T("好"), DefaultButton = ContentDialogButton.Close,
        };
        try { await Dialogs.Show(dialog); }
        catch (Exception e) { Log.Error($"message dialog failed: {e.GetType().Name}"); }
    }

    /// <summary>「匿名使用統計」的「詳細…」（M§30.5、R40.4）：開關、說明、重設匿名 ID。不顯示送出的 JSON（使用者決定）</summary>
    async void ShowUsageStats()
    {
        try { await UsageStatsDialog(); }
        catch (Exception e) { Log.Error($"usage dialog failed: {e.GetType().Name}"); }
    }

    async Task UsageStatsDialog()
    {
        var usage = host.Usage;
        var toggle = Ui.Toggle(L.T("分享匿名使用統計"), usage.IsEnabled, on =>
        {
            S.Set(Services.UsageStats.EnabledKey, on);
            // 關掉時立刻清掉還沒送的資料（R40.4），打開時建立今天的匯總
            if (on) usage.Touch(); else usage.ClearPending();
        });
        var reset = Ui.Text("", 13, color: Ui.Secondary);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, Title = Ui.DialogTitle(L.T("匿名使用統計")),
            Content = Ui.Column(12, toggle,
                // 顯示卡的種類只有 Windows 送（R176.10），所以跟 Mac 的字不一樣
                Ui.Text(L.T("每天送一份匿名的使用統計給拾音的開發者：版本、系統、處理器和顯示卡的種類、錄音和轉錄了幾分鐘、用了哪些功能和設定、失敗幾次和哪一種失敗。不會送會議標題、逐字稿、會議紀錄、人名、聲紋或任何檔案。"), 13, color: Ui.Secondary),
                Ui.Row(10, Ui.Button(L.T("重設匿名 ID"), () => { usage.ResetInstallId(); reset.Text = L.T("已重設匿名 ID"); }), reset)),
            CloseButtonText = L.T("完成"), DefaultButton = ContentDialogButton.Close,
        };
        await Dialogs.Show(dialog);
    }
}
