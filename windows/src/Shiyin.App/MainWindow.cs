using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Shiyin.App.Views;
using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;

namespace Shiyin.App;

/// <summary>
/// 主視窗（同 Mac 的 MainWindow.swift，design-windows §11.1）：左邊側欄（錄音、提問、搜尋、資料夾、會議列表、垃圾桶、匯入），右邊會議內容。
/// 關掉視窗 app 不結束（錄音和工作照常進行，R13.3），從系統匣再打開
/// </summary>
public sealed partial class MainWindow : Window
{
    readonly AppHost host;
    public MainState State { get; }
    readonly Grid root = new();
    /// <summary>側欄上方那一排（錄音、提問、設定）：錄音狀態一變就重建；動態的鈴鐺在它右邊，不跟著重建（Flyout 開著時按鈕不能被拿掉）</summary>
    readonly StackPanel toolbar = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    /// <summary>動態的鈴鐺（R146、design-windows §11.73）</summary>
    readonly ActivityBell bell;
    /// <summary>拿伺服器的公告（R146.5）：每 15 分鐘（還有打開時、回到前景）</summary>
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer announcementTimer;
    readonly AutoSuggestBox search = new() { PlaceholderText = L.T("搜尋所有會議"), Margin = new Thickness(12, 0, 12, 8), QueryIcon = new SymbolIcon(Symbol.Find) };
    readonly ListView list = new() { SelectionMode = ListViewSelectionMode.Single, Padding = new Thickness(4, 0, 4, 0) };
    /// <summary>
    /// 側欄的導覽（M§60.2、R85.1）：所有會議、人物、資料夾都是同一種列，用平台的 ListView 項目（同 Outlook、檔案總管的資料夾窗格），
    /// 選到的那一列是平台的選取樣子（強調色＝青瓷綠）。下面一段的標題在 sectionTitle
    /// </summary>
    readonly ListView scopes = new() { SelectionMode = ListViewSelectionMode.Single, Padding = new Thickness(4, 0, 4, 0) };
    /// <summary>會議列表的標題（「其他會議」）：跟列一樣大的灰字、不加粗（R101.4）</summary>
    readonly TextBlock sectionTitle = Ui.Text("", 14, color: Ui.Secondary, wrap: false);
    /// <summary>
    /// 會議那一段的標題列（R97.1、M§71）：左邊「所有會議」（或資料夾、定期會議的名稱）・分組方式，右邊「顯示方式」（排序、分組、篩選）；
    /// 篩選中下面一列「篩選：…」＋✕，篩選後沒有會議時說明＋「清除篩選」。都放在列表外面（停用的 ListViewItem 裡的按鈕按不了）
    /// </summary>
    readonly Button viewOptions = new();
    /// <summary>標題列左邊的名稱：點了收起、展開會議列表（人物模式是人物列表，R101、design-windows §11.34）</summary>
    readonly Button sectionToggle = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    readonly FontIcon sectionChevron = ChevronIcon(true);
    bool? sectionOpenShown;
    bool sectionHovering;

    void UpdateSectionChevron() =>
        sectionChevron.Opacity = sectionOpenShown == false || sectionHovering || sectionToggle.FocusState == FocusState.Keyboard ? 1 : 0;
    readonly Grid sectionHeader;
    readonly Grid filterBar;
    readonly FontIcon filterFunnel = new() { Glyph = "\uE71C", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>
    /// 建構時就做好、之後不重建的元件（側欄的標題列、篩選列、垃圾桶那一行）：換深淺色時重新給顏色。
    /// 文字的灰色是 app 主題的資源，拿到的是當時那一份，開著 app 換成淺色時還是深色用的淺灰（看不見）；
    /// 青瓷綠看 Ui.SetTheme，建構時還沒設（深色模式開 app 時漏斗是淺色用的深綠）。2026-11-16 虛擬機的深色巡檢
    /// </summary>
    readonly List<Action> restyle = [];
    readonly TextBlock filterText = Ui.Text("", 13, maxLines: 2);
    readonly StackPanel filterEmpty;
    /// <summary>看著共用資料夾時列表最上面一行（R151.3）：「還有 N 場是同事放的・在網頁上看」</summary>
    readonly Border sharedOthersBar = new() { Margin = new Thickness(16, 2, 12, 4), Visibility = Visibility.Collapsed };
    readonly StackPanel folders = new() { Spacing = 2, Margin = new Thickness(0, 0, 0, 2) };
    /// <summary>垃圾桶裡列表上方的一行：說明和「清空垃圾桶…」（R88.3）。放在列表外面：停用的 ListViewItem 裡的按鈕按不了</summary>
    readonly Grid trashHeader;
    readonly Button emptyTrash;
    readonly PersonPage personPage;
    /// <summary>側欄「詞彙」的頁面（R129、M§103）</summary>
    readonly GlossaryPage glossaryPage;
    public GlossaryEditor GlossaryEditor => glossaryPage.Editor;
    readonly StackPanel footer = new() { Spacing = 6, Margin = new Thickness(12, 6, 12, 10) };
    readonly Border detailHost = new();
    readonly InfoBar toast = new() { IsClosable = true, Severity = InfoBarSeverity.Informational, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 80), MaxWidth = 560 };
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly DispatcherTimer progressTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    /// <summary>查新的分享（R125.5）：每 15 分鐘（還有打開時、回到前景）</summary>
    readonly DispatcherTimer shareTimer = new() { Interval = TimeSpan.FromMinutes(15) };
    bool wasBusy;
    readonly DetailView detailView;
    /// <summary>待確認的回答（M§31.2）：DEBUG 的控制通道用</summary>
    public Views.ReviewDraft ReviewDraft => detailView.ReviewDraft;
    public MindMapZoom MindMapZoom => detailView.MindMapZoom;
    public TranscriptTab TranscriptTab => detailView.Transcript;
    public NotesTabs NotesTabs => detailView.Notes;
    public PersonPage PersonPage => personPage;
    /// <summary>會議頁的狀態列現在就更新（不等下一秒）；「用拾音雲端轉錄…」的確認（控制通道也用）</summary>
    public void RefreshStatus() => detailView.UpdateStatus();
    public Task ConfirmCloudSpeed(long meetingId) => detailView.ConfirmCloudSpeed(meetingId);
    /// <summary>錄音中的畫面、錄音中提問（M§129；DEBUG 的控制通道）</summary>
    public RecordingPanel Recording => detailView.Recording;
    public Views.LiveAsk LiveAsk => detailView.LiveAsk;
    public Views.AskTab AskTab => detailView.AskTab;
    /// <summary>
    /// 使用者正在用的就是主視窗（R42.1：在前景時收音提醒不送通知，只有畫面和系統匣的提示）。直接問 Windows，不看 Activated：
    /// 在別的 app 時背景重建清單，WinUI 會自己給焦點、來一次 Activated，看它的話之後的提醒都不送（2026-12-30 虛擬機）
    /// </summary>
    public bool IsForeground => Reuse.IsForeground(this);
    /// <summary>自動開始錄之前在看哪一場（R184.4）</summary>
    long? beforeAutomatic;
    bool updatingSelection;

    public MainWindow(AppHost host)
    {
        this.host = host;
        State = new MainState(host);
        Title = L.T("拾音");
        WindowPlacement.Center(this, 1180, 780);
        WindowPlacement.MinimumSize(this, 960, 620);
        Ui.ContentScale = TextSizes.Scale(host.Settings.TextSize);   // 會議內容的文字大小（R59）
        detailView = new DetailView(host, this);
        // 雲端紀錄（M§117.3）：正在看的那場的編輯器、編輯會議的畫面、「拆成兩句」開著時，別台的版本先不套用（同步的那條執行緒來問，只讀幾個欄位）
        host.Cloud.Editing = id => EditingMeeting == id || Dialogs.SplittingMeeting == id || (State.Selection == id && detailView.Editing);
        // 自動開始的那場要不要丟（M§153.4）：筆記打到一半、正在回答錄音中的提問，都還沒進資料庫
        host.Controller.InUse = id => (State.Selection == id && detailView.Editing) || host.Ask.LiveBusy;
        // 移進共用資料夾、同事還看不到時（M§126.2）：說明＋照樣移過去／打開雲端紀錄
        host.Controller.SharedMovePrompt = (ids, folder) => _ = SharedFolderDialog.MovePrompt(this, ids, folder);
        // 本機只留最近的錄音（M§127）：編輯畫面開著、正在播的那場不移走
        host.Controller.AudioInUse = id => EditingMeeting == id || (State.Selection == id && host.Player.IsPlaying);
        personPage = new PersonPage(host, this);
        glossaryPage = new GlossaryPage(host, this);
        emptyTrash = Ui.Button(L.T("清空垃圾桶…"), () => _ = ConfirmEmptyTrash());
        emptyTrash.VerticalAlignment = VerticalAlignment.Center;
        // 垃圾桶裡也照排序（R97.4）：「顯示方式」只有排序那一段（Windows 沒有選單列，放在說明那一行）
        var trashOptions = ViewOptionsButton(trash: true);
        // 英文用短的說法：這一格只有側欄扣掉右邊兩顆按鈕的寬度，整句「Meetings in Trash are deleted permanently after 30 days」會折成四行
        var trashNote = Ui.Caption(MeetingLanguages.Ui("垃圾桶裡的會議 30 天後會永久刪除", "Deleted after 30 days"));
        trashHeader = Ui.Bar(null, trashNote, Ui.Row(4, trashOptions, emptyTrash));
        ConfigureViewOptions(viewOptions, trash: false);
        sectionTitle.VerticalAlignment = VerticalAlignment.Center;
        sectionTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        sectionTitle.TextWrapping = TextWrapping.NoWrap;
        // 名稱和後面的箭頭是一顆沒有框的按鈕（R101）：短的時候箭頭緊接在字後面，長的時候名稱省略號、箭頭留著；右邊的「顯示方式」不動
        sectionToggle.Content = Ui.Inline(sectionTitle, sectionChevron, 4, VerticalAlignment.Center);
        sectionToggle.Click += (_, _) => ToggleSection(State.Sidebar == SidebarMode.People ? "people" : "meetings");
        // 箭頭只在滑過、有鍵盤焦點或收起來時出現（R101.1）
        sectionToggle.PointerEntered += (_, _) => { sectionHovering = true; UpdateSectionChevron(); };
        sectionToggle.PointerExited += (_, _) => { sectionHovering = false; UpdateSectionChevron(); };
        sectionToggle.GotFocus += (_, _) => UpdateSectionChevron();
        sectionToggle.LostFocus += (_, _) => UpdateSectionChevron();
        sectionHeader = Ui.Bar(null, sectionToggle, viewOptions, 4);
        // 按鈕的左右內距 6：名稱跟原本（沒有按鈕時）的位置對齊
        sectionHeader.Margin = new Thickness(10, 6, 10, 2);
        // 篩選中（R97.3）：漏斗、「篩選：有待確認、王小明 有參加」、✕
        var clear = Ui.Borderless(new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 11 } }, Ui.Secondary);
        clear.Padding = new Thickness(6);
        ToolTipService.SetToolTip(clear, L.T("清除篩選"));
        AutomationProperties.SetName(clear, L.T("清除篩選"));
        clear.Click += (_, _) => State.SetFilter(new MeetingFilter());
        filterText.VerticalAlignment = VerticalAlignment.Center;
        clear.VerticalAlignment = VerticalAlignment.Center;
        filterBar = Ui.Bar(filterFunnel, filterText, clear, 6);
        filterBar.Margin = new Thickness(16, 2, 10, 2);
        var clearLink = Ui.Link(L.T("清除篩選"), () => State.SetFilter(new MeetingFilter()));
        var emptyNote = Ui.Text(L.T("沒有符合篩選的會議"), 13, color: Ui.Secondary);
        filterEmpty = Ui.Column(4, emptyNote, clearLink);
        filterEmpty.Margin = new Thickness(16, 4, 12, 4);
        trashHeader.Margin = new Thickness(16, 0, 12, 6);
        trashHeader.Visibility = Visibility.Collapsed;
        bell = new ActivityBell(host, this);
        restyle.Add(bell.Restyle);
        restyle.Add(() =>
        {
            trashNote.Foreground = emptyNote.Foreground = Ui.Secondary;
            // 名稱、箭頭跟著按鈕的前景色（對比主題時是平台的按鈕色，滑過去反白）
            sectionTitle.ClearValue(TextBlock.ForegroundProperty);
            Ui.Borderless(sectionToggle, Ui.Secondary);
            sectionToggle.Padding = new Thickness(6, 2, 6, 2);
            // 標題不是按鈕的樣子：滑過去沒有底色、只出現箭頭（R101.1）；對比主題時照平台的按鈕
            if (!Ui.HighContrast)
                foreach (var resource in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed" })
                    sectionToggle.Resources[resource] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Ui.Borderless(clear, Ui.Secondary);
            filterFunnel.Foreground = Ui.Celadon;
            StyleViewOptions(viewOptions, force: true);
            StyleViewOptions(trashOptions, force: true);
        });
        Build();
        // 關掉主視窗只是藏起來（R13.3）
        AppWindow.Closing += (_, e) =>
        {
            e.Cancel = true;
            FlushDrafts();
            AppWindow.Hide();
        };
        State.Changed += Refresh;
        State.RecorderChanged += () => { BuildToolbar(); detailView.UpdateRecording(); };
        // 模型下載的進度只重畫側欄底部（同更新下載的進度）
        State.ModelProgress += BuildFooter;
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) return;
            // 回到前景時更新 claude、codex、agy、grok 的登入狀態（使用者可能剛在終端機登入，M§34.1）
            _ = CliLogin.RefreshIfStale();
            // 回到前景時查新的分享（R125.5、M§99.4）
            _ = host.Controller.RefreshSharedWithMe();
            // 回到前景時拿伺服器的公告（R146.5、M§123.2；60 秒內不重拿）
            _ = host.Announcements.Refresh();
        };
        shareTimer.Tick += (_, _) => _ = host.Controller.RefreshSharedWithMe();
        shareTimer.Start();
        announcementTimer = DispatcherQueue.CreateTimer();
        announcementTimer.Interval = TimeSpan.FromMinutes(15);
        announcementTimer.Tick += (_, _) => _ = host.Announcements.Refresh();
        announcementTimer.Start();
        // 整理工具準備好了沒變了（登入狀態、key、暫停、設定）：會議頁的提示和失敗橫幅跟著變（M§34.2）
        host.Settings.SummarizerChanged += () => host.Post(Refresh);
        // 會議頁的「用拾音雲端整理」（R148.3）：登入中、登入失敗那一排跟著變
        AccountSignIn.Changed += () => host.Post(Refresh);
        host.Settings.Changed += key =>
        {
            if (key is AppSettings.ProviderKey or AppSettings.CompatibleBaseUrlKey || key.EndsWith("Model", StringComparison.Ordinal)) host.Post(Refresh);
            // 文字大小（R59）：快捷鍵、設定頁、控制通道改的都一樣，整個會議內容重畫
            if (key == AppSettings.TextSizeKey) host.Post(ApplyTextSize);
            // 側欄的收合（R101）：畫面上點的、控制通道、資料夾改名刪除都一樣；用鍵盤收合時焦點回到同一列
            // 拖曳排序（R103.2）：Alt+↑／↓ 移動時焦點留在同一列
            if (key is AppSettings.SidebarCollapsedKey or AppSettings.SidebarExpandedKey or AppSettings.SidebarOrderKey)
                host.Post(() => { Refresh(); RestoreFocus(); RestoreScroll(); });
        };
        // 工作進度不發事件：轉錄、整理中每秒更新一次列表的狀態和會議頁的進度（轉得慢時推薦雲端的那一行也是，R176）
        progressTimer.Tick += (_, _) => Ui.Guard(() =>
        {
            if (!host.Runner.IsBusy && !wasBusy) return;
            wasBusy = host.Runner.IsBusy;
            BuildList();
            detailView.UpdateStatus();
        });
        progressTimer.Start();
        host.Notifier.Toast += ShowNotice;
        host.Controller.Notice += m => host.Post(() => ShowNotice(m));
        host.Controller.Error += m => host.Post(() => ShowError(m));
        // 撤回同意後按「重新下載」（R156.3）：打開「從網址匯入」重新同意，按「匯入」重新下載那一場
        host.Controller.DownloadNeedsConsent += (id, url) => host.Post(() => ShowLinkImport(url, id));
        host.Controller.Reveal += id => host.Post(() => Reveal(id));
        // 偵測到開會、自己開始錄了（R184、M§153.3）：切到那一場，但不把視窗叫出來（人在會議裡）；正在用主視窗（可能打字打到一半）就不換
        host.Controller.StartedAutomatically += id => host.Post(() =>
        {
            beforeAutomatic = State.Selection;
            if (!IsForeground) State.Reveal(id);
        });
        // 不到 1 分鐘就結束、放到垃圾桶了（M§153.4）：還停在那一場的話回到原本看的
        host.Controller.Discarded += id => host.Post(() =>
        {
            if (State.Selection == id) State.Select(State.Meetings.Any(m => m.Id == beforeAutomatic) ? beforeAutomatic : null);
        });
        // 再找不確定的地方找到了（M§88）：選取中的那場展開待確認（紀錄存檔後畫面會跟著重畫）
        host.Controller.MoreReviewFound += (id, count) => host.Post(() => { if (count > 0 && State.Selection == id) State.ReviewExpanded = true; });
        // 檢查可能聽錯的字做完、失敗（GitHub #60，同 Mac）：輔助工作不發通知，正在看這場時才說
        host.Controller.Corrected += (id, count, error) => host.Post(() =>
        {
            var manual = State.ManualChecks.Remove(id);
            if (State.Selection != id) return;
            if (State.HelperResult?.MeetingId == id) State.HelperResult = null;
            // 找到的話逐字稿上方有一直在的那一條，提示一下就好；手動檢查沒找到要留著（GitHub #67），自動的照舊用提示
            if (count is 0 && manual) State.HelperResult = new(id, L.T("沒有找到可能聽錯的字"));
            else if (count is 0) ShowNotice(L.T("沒有找到可能聽錯的字"));
            else if (count is int n) ShowNotice(L.F("找到 %lld 個可能聽錯的地方，標在逐字稿上", n));
            else if (error is not null) ShowError(L.F("檢查可能聽錯的字失敗：%@", error.Message));
            detailView.UpdateStatus();
        });
        // 重新辨識說話者做完（M§23.3）：正在看這場時留在狀態列（GitHub #67），看別場時用提示
        host.Controller.Rediarized += (id, count) => host.Post(() =>
        {
            // 失敗、取消（錯誤另外說）：收起上次的結果，不跟錯誤訊息矛盾
            if (count is not int n)
            {
                if (State.HelperResult?.MeetingId == id) { State.HelperResult = null; detailView.UpdateStatus(); }
                return;
            }
            var text = L.F("已重新辨識說話者：分出 %lld 位。名字請再確認一下；會議紀錄要更新的話，請重新整理會議紀錄。", n);
            if (State.Selection != id) { ShowNotice(text); return; }
            State.HelperResult = new(id, text);
            detailView.UpdateStatus();
        });
        // 重新轉錄完：上次檢查、重新辨識的結果已經不是這份逐字稿的了
        host.Runner.Finished += (job, _) => host.Post(() =>
        {
            if (job.Kind == JobKind.Transcribe && State.HelperResult?.MeetingId == job.MeetingId) { State.HelperResult = null; detailView.UpdateStatus(); }
        });
        // 一次還原好幾場（R88）：回到會議列表、選取那幾場
        host.Controller.RevealMany += ids => host.Post(() => State.RevealMany(ids));
        host.Recorder.Changed += () => host.Post(ShowRecorderAlerts);
        // 更新下載的進度只重畫側欄底部（R10.6）
        if (host.Updater is { } updater) updater.Changed += () => host.Post(BuildFooter);
        toastTimer.Tick += (_, _) => { toast.IsOpen = false; toastTimer.Stop(); };
        // 換深淺色：列表的顏色是建列時給的，要重建
        root.ActualThemeChanged += (_, _) => { Ui.SetTheme(root.ActualTheme); restyle.ForEach(a => a()); listSignature = null; Refresh(); };
        // 對比主題開關、換一個對比主題（ActualTheme 不會變）：同樣重新給顏色、重畫（design-windows §11.3）
        Ui.OnContrastChanged(root, () => { restyle.ForEach(a => a()); listSignature = null; Refresh(); });
        Ui.SetTheme(root.ActualTheme);
        restyle.ForEach(a => a());
        State.Reload();
        _ = host.Controller.RefreshSharedWithMe();
        _ = host.Announcements.Refresh();
    }

    /// <summary>動態的鈴鐺（DEBUG 控制通道的 activity open|close 用）</summary>
    public ActivityBell Activity => bell;

    /// <summary>打開動態（點了公告的通知，M§123.2）：focus 是要展開的那一條；順便重拿一次公告</summary>
    public void OpenActivity(string? focus)
    {
        bell.Show(focus);
        _ = host.Announcements.Refresh(force: true);
    }

    public XamlRoot? XamlRoot => root.XamlRoot;
    public AppHost Host => host;
    public IntPtr Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    void Build()
    {
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300), MinWidth = 240 });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var sidebar = Ui.SidebarBackground(new Grid { BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 0, 1, 0) });
        restyle.Add(() => sidebar.BorderBrush = Ui.Divider);
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            sidebar.RowDefinitions.Add(new RowDefinition { Height = h });
        // 鈴鐺在設定鈕的右邊（R146.1）；錄音中在停止鈕的右邊
        var toolbarRow = Ui.Row(6, toolbar, bell.Button);
        toolbarRow.Margin = new Thickness(12, 10, 12, 6);
        Place(sidebar, toolbarRow, 0);
        Place(sidebar, search, 1);
        folders.Children.Add(scopes);
        folders.Children.Add(sectionHeader);
        folders.Children.Add(sharedOthersBar);
        folders.Children.Add(filterBar);
        folders.Children.Add(filterEmpty);
        Place(sidebar, folders, 2);
        Place(sidebar, trashHeader, 2);
        AutomationProperties.SetName(scopes, L.T("資料夾"));
        scopes.SelectionChanged += (_, _) =>
        {
            if (updatingSelection) return;
            // 段落標題、展開的會議、「顯示全部」不是地方（R101、design-windows §11.34）：上下鍵、點到時選取回到原本那一列，動作在 SidebarItem 自己做
            if (scopes.SelectedItem is SidebarItem)
            {
                SyncScopeSelection();
                return;
            }
            if (scopes.SelectedItem is not ListViewItem { Tag: Scope scope }) return;
            detailView.FlushDrafts();
            if (scope.People) State.SetSidebar(SidebarMode.People);
            else if (scope.Glossary) State.ShowGlossary();
            else State.ShowMeetings(scope.Folder);
        };
        Place(sidebar, list, 3);
        Place(sidebar, footer, 4);
        // 上面的導覽最高佔側欄的 60%，超過時自己捲動（R101）：展開的會議、資料夾多的時候不會把會議列表擠掉、超出的被切掉
        sidebar.SizeChanged += (_, e) => scopes.MaxHeight = Math.Max(120, Math.Round(e.NewSize.Height * 0.6));
        Grid.SetColumn(sidebar, 0);
        root.Children.Add(sidebar);
        Grid.SetColumn(detailHost, 1);
        root.Children.Add(detailHost);
        Grid.SetColumnSpan(toast, 2);
        root.Children.Add(toast);

        search.TextChanged += (_, e) => { if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) State.SetSearch(search.Text); };
        list.SelectionChanged += (_, e) =>
        {
            if (updatingSelection) return;
            // 分組的標題（R101）不是會議：被選到時拿掉；只選到標題（上下鍵、點標題）時還原原本選的會議，Shift 點選跨過標題時照舊選那一段
            if (e.AddedItems.OfType<SidebarItem>().ToList() is { Count: > 0 } headers)
            {
                var onlyHeaders = headers.Count == e.AddedItems.Count;
                updatingSelection = true;
                try
                {
                    foreach (var header in headers) list.SelectedItems.Remove(header);
                    if (onlyHeaders)
                        foreach (var removed in e.RemovedItems.OfType<ListViewItem>())
                            if (list.Items.Contains(removed) && !list.SelectedItems.Contains(removed)) list.SelectedItems.Add(removed);
                }
                finally { updatingSelection = false; }
                if (onlyHeaders) return;
            }
            // 會議列表可以多選（R88.1、design-windows §11.23）：Ctrl、Shift 點選
            if (list.SelectionMode == ListViewSelectionMode.Extended)
            {
                State.SetListSelection(list.SelectedItems.OfType<ListViewItem>().Select(i => i.Tag).OfType<long>().ToList());
                return;
            }
            if (list.SelectedItem is ListViewItem { Tag: long id }) State.Select(id);
            else if (list.SelectedItem is ListViewItem { Tag: SearchHit hit }) OpenSearchHit(hit);
            else if (list.SelectedItem is ListViewItem { Tag: PersonOverview person }) State.SelectPerson(person.Id);
        };
        // 側欄的鍵盤（R88.2、R85.7、R100，同 Mac 的 sidebarReturn、sidebarDelete）：照選到、亮起來的東西。
        // Enter 或 F2（Windows 的慣例）重新命名、Delete 刪除或移除，都先確認；Ctrl+Delete 是整個視窗的快捷鍵
        // ListView 自己會把列上的 Enter 標成處理過（2026-11-16 虛擬機：F2 打得開、Enter 沒反應），所以 handledEventsToo；
        // 只管焦點在列本身時（列裡的「⋯」按 Enter 是打開選單）
        list.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            // 焦點在分組的標題上時不處理（Enter、空白鍵是收合，SidebarItem 自己做）
            if (e.OriginalSource is not ListViewItem || e.OriginalSource is SidebarItem || Down(VirtualKey.Control) || Down(VirtualKey.Menu)) return;
            if (e.Key is VirtualKey.Enter or VirtualKey.F2) { if (SidebarRename()) e.Handled = true; }
            else if (e.Key == VirtualKey.Delete) { if (SidebarDelete()) e.Handled = true; }
        }), true);
        // 定期會議、資料夾那幾列的按鍵（F2 重新命名、Delete 刪除、→ ← 展開收起，R100、R101）在那一列自己處理（FolderRow），不是右邊選的會議

        // 拖曳（R103、design-windows §11.36）：下面列表的會議拖到資料夾、定期會議、列表的標題、垃圾桶。拖的是選到的列時 ListView 帶整個多選
        list.DragItemsStarting += (_, e) =>
        {
            // 項目直接是 ListViewItem 時，e.Items 是它的 Content（同 scopes 的 ClickedItem，2026-11-16 虛擬機：拖不動）：找回那一列
            var ids = e.Items.Select(x => x as ListViewItem ?? list.Items.OfType<ListViewItem>().FirstOrDefault(i => ReferenceEquals(i.Content, x)))
                .Select(i => i?.Tag).OfType<long>().ToList();
            if (ids.Count == 0)
            {
                e.Cancel = true;
                return;
            }
            if (ids.Count == 1) ids = SidebarDrag.DragIds(ids[0], State.MultiSelected);
            BeginMeetingDrag(e.Data, ids);
        };
        list.DragItemsCompleted += (_, _) => EndDrag();
        // 列表的標題：在看資料夾＝移進去、定期會議＝加進去、「其他會議」＝移出資料夾和定期會議
        sectionHeader.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        sectionHeader.AllowDrop = true;
        sectionHeader.DragOver += (_, e) =>
        {
            var accepts = DraggingMeetings(e) is not null && SidebarDrag.HeaderAccepts(State.ShowTrash, State.ShowsPeople, State.FolderFilter, State.ListShowsOthersOnly);
            if (accepts) ClearDropTargets();
            ShowHeaderDrop(accepts);
            if (!accepts) return;
            e.AcceptedOperation = DataPackageOperation.Move;
            Caption(e, State.FolderFilter is long folder ? L.F("移到「%@」", State.FolderName(folder)) : L.T("移出資料夾"));
            e.Handled = true;
        };
        sectionHeader.DragLeave += (_, _) => ShowHeaderDrop(false);
        sectionHeader.Drop += (_, e) =>
        {
            ShowHeaderDrop(false);
            if (DraggingMeetings(e) is not { } ids) return;
            e.Handled = true;
            EndDrag();
            host.Controller.DropOnListHeader(ids, State.FolderFilter, State.ListShowsOthersOnly);
        };

        // 拖放匯入（R3.1）
        root.AllowDrop = true;
        root.DragOver += (_, e) =>
        {
            // 拖到沒有收東西的地方：亮著的列、標題、垃圾桶收掉（列的 DragLeave 不一定來，2026-11-16 虛擬機：拖過去的列一直亮著）
            ClearDropTargets();
            // 檔案照舊匯入；瀏覽器拖過來的網址（WebLink、文字）打開「從網址匯入」（R156.12）
            if (e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Contains(StandardDataFormats.WebLink)
                || e.DataView.Contains(StandardDataFormats.Text))
                e.AcceptedOperation = DataPackageOperation.Copy;
        };
        root.DragLeave += (_, _) => ClearDropTargets();
        root.Drop += async (_, e) =>
        {
            // 事件裡的 async 同 async void：沒接到的例外會直接結束 app（拿不到拖進來的檔案時 GetStorageItemsAsync 會丟 COMException）
            try
            {
                // 瀏覽器拖連結時常常多附一個 .url 捷徑檔（Chromium 的虛擬檔案）：有 http、https 的網址連結就當網址，不當檔案匯入；
                // 網址連結是 file:// 這類的照舊看檔案
                if (e.DataView.Contains(StandardDataFormats.WebLink)
                    && MediaLink.DroppedUrl(await e.DataView.GetWebLinkAsync(), null) is { } web)
                {
                    ShowLinkImport(web);
                    return;
                }
                if (e.DataView.Contains(StandardDataFormats.StorageItems))
                {
                    var items = await e.DataView.GetStorageItemsAsync();
                    RequestImport(items.OfType<StorageFile>().Select(f => f.Path).ToList());
                    return;
                }
                if (e.DataView.Contains(StandardDataFormats.Text)) DropUrl(null, await e.DataView.GetTextAsync());
            }
            catch (Exception ex) { Log.Error($"drop failed: {ex.GetType().Name} 0x{ex.HResult:X8}"); }
        };

        // 鍵盤快捷鍵（同 Mac 的選單，⌘ 換成 Ctrl）。掛在整個視窗上，所以不顯示 WinUI 的快捷鍵提示：
        // 不然滑鼠停在視窗裡任何地方，上方都會跳出「Ctrl+O」（2026-10-21 在虛擬機看到）
        root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        Accelerator(VirtualKey.O, VirtualKeyModifiers.Control, () => _ = PickAndImport());
        Accelerator(VirtualKey.O, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => ShowLinkImport());
        Accelerator(VirtualKey.R, VirtualKeyModifiers.Control, () => host.Controller.ToggleRecording(State.CurrentFolder));
        Accelerator(VirtualKey.P, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
        {
            if (host.Recorder.IsPaused) host.Recorder.Resume(); else host.Recorder.Pause();
        });
        // 單獨暫停麥克風（R116、M§90）
        Accelerator(VirtualKey.M, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => host.Recorder.SetMicPaused(!host.Recorder.MicPaused));
        Accelerator(VirtualKey.B, VirtualKeyModifiers.Control, () =>
        {
            if (host.Controller.BookmarkRecording()) ShowNotice(L.F("已標記 %@ 為重點", TimeFormat.String(host.Recorder.Elapsed)));
        });
        Accelerator(VirtualKey.E, VirtualKeyModifiers.Control, () => { if (State.Detail is { } d) _ = Dialogs.Export(this, d.Meeting.Id!.Value); });
        // Ctrl+F：看著詞彙表時搜尋詞彙（R129.4），不然是逐字稿的搜尋
        Accelerator(VirtualKey.F, VirtualKeyModifiers.Control, () => { if (State.ShowsGlossary) glossaryPage.Editor.FocusSearch(); else detailView.FocusSearch(); });
        // F3、Shift+F3：逐字稿搜尋的下一個、上一個（R111.2），在逐字稿分頁才有作用
        Accelerator(VirtualKey.F3, VirtualKeyModifiers.None, () => { if (State.Detail is not null && State.Tab == DetailTab.Transcript) detailView.StepSearch(1); });
        Accelerator(VirtualKey.F3, VirtualKeyModifiers.Shift, () => { if (State.Detail is not null && State.Tab == DetailTab.Transcript) detailView.StepSearch(-1); });
        foreach (var tab in Enum.GetValues<DetailTab>())
        {
            var i = (int)tab;
            Accelerator(VirtualKey.Number1 + i, VirtualKeyModifiers.Control, () => { if (State.Detail is not null) State.SetTab(tab); });
        }
        // Ctrl+Delete：選取的會議（多選時是全部，R88.1）移到垃圾桶，不確認（R160.3）
        Accelerator(VirtualKey.Delete, VirtualKeyModifiers.Control, () =>
        {
            if (!State.ShowTrash && !State.ShowsPeople && !State.ShowsGlossary && SelectedMeetings() is { Count: > 0 } ids) Trash(ids);
        });
        // 逐字稿選取中的 Esc、Delete、Ctrl+C、Ctrl+A（R182.4）：要比加速鍵先收到（Ctrl+Delete 平常是把會議移到垃圾桶）。
        // 游標在輸入框、焦點在側欄時照舊給它們；選單、對話框開著時按鍵不會到這裡
        root.PreviewKeyDown += (_, e) =>
        {
            if (FocusManager.GetFocusedElement(root.XamlRoot) is not DependencyObject focused || focused is TextBox or PasswordBox or RichEditBox) return;
            var transcript = detailView.Transcript;
            if (transcript.Selecting && Reuse.IsInside(detailHost, focused) && transcript.HandleKey(e.Key)) e.Handled = true;
            // 按住不放的 Delete 不算：移走一場會接著選下一場，一直移下去
            else if (e.Key == VirtualKey.Delete && (e.KeyStatus.WasKeyDown || transcript.JustDeleted)) e.Handled = true;
        };
        // 會議內容的文字大小（R59.1）：Ctrl+=（加號那顆，按不按 Shift 都算）、數字鍵盤的 +；Ctrl+-；Ctrl+0。
        // 不用 KeyboardAccelerator：游標在輸入框（搜尋框、筆記）時，TextBox 會把 Ctrl+- 當成「插入選擇性連字號」吃掉，
        // 加速鍵收不到（2026-11-02 虛擬機：Ctrl+=、Ctrl+0 有用，只有 Ctrl+- 沒反應）。PreviewKeyDown 比輸入框先收到
        root.PreviewKeyDown += (_, e) =>
        {
            static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
            if (!Down(VirtualKey.Control) || Down(VirtualKey.Menu)) return;   // 右 Alt（AltGr）在某些鍵盤是 Ctrl+Alt，不算
            int? step = (int)e.Key switch
            {
                187 or (int)VirtualKey.Add => 1,          // VK_OEM_PLUS
                189 or (int)VirtualKey.Subtract => -1,    // VK_OEM_MINUS
                (int)VirtualKey.Number0 or (int)VirtualKey.NumberPad0 => 0,
                _ => null,
            };
            if (step is not int s) return;
            if (s != 1 && Down(VirtualKey.Shift)) return;   // Shift 只在加號那顆算（Ctrl+Shift+= 就是 Ctrl++）
            ChangeTextSize(s == 0 ? null : s);
            e.Handled = true;
        };
        // 空白鍵播放／暫停；游標在輸入框時不攔截（M§9.4）
        root.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Space || FocusManager.GetFocusedElement(root.XamlRoot) is TextBox or AutoSuggestBox or RichEditBox) return;
            if (!host.Player.IsLoaded) return;
            host.Player.Toggle();
            e.Handled = true;
        };
        // 編輯會議的覆蓋層（R107、design-windows §11.40）：蓋住整個視窗、中間一張卡片；跟 root 同一層，root 的快捷鍵、空白鍵不會收到裡面的按鍵
        editorLayer.Children.Add(editorCard);
        editorLayer.TabFocusNavigation = KeyboardNavigationMode.Cycle;
        editorLayer.SizeChanged += (_, _) => Ui.Guard(SizeEditorCard);
        editorLayer.PointerPressed += (_, e) => e.Handled = true;
        editorCard.Shadow = new ThemeShadow();
        editorCard.Translation = new System.Numerics.Vector3(0, 0, 32);
        restyle.Add(StyleEditorLayer);
        restyle.Add(RestyleEditor);
        var outer = new Grid();
        outer.Children.Add(root);
        outer.Children.Add(editorLayer);
        Content = Ui.WindowBackground(outer);
    }

    /// <summary>放大、縮小一級，null 是實際大小（R59.1）；到頭了不動。Windows 沒有選單列，下方提示目前的大小</summary>
    void ChangeTextSize(int? delta)
    {
        var current = host.Settings.TextSize;
        var level = delta is int d ? TextSizes.Clamp(current + d) : 0;
        if (level == current) return;
        host.Settings.Set(AppSettings.TextSizeKey, (double)level);
        ShowNotice(L.F("會議內容的文字大小：%@", TextSizes.Label(level)));
    }

    /// <summary>文字大小改了：會議內容整個重畫（R59.2）</summary>
    void ApplyTextSize()
    {
        var scale = TextSizes.Scale(host.Settings.TextSize);
        if (scale == Ui.ContentScale) return;
        Ui.ContentScale = scale;
        Refresh();
        // 編輯會議開著時等關掉再做（CloseEditor）：那時會議頁才重建。只靠重建不夠，逐字稿看得到的那幾段是留著用的，
        // 字和左右的留白會停在舊的大小（2026-12-27 虛擬機）
        if (editor is null) detailView.Rescale();
        else rescalePending = true;
    }

    static void Place(Grid grid, FrameworkElement element, int row)
    {
        Grid.SetRow(element, row);
        grid.Children.Add(element);
    }

    void Accelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var a = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        a.Invoked += (_, e) => { action(); e.Handled = true; };
        root.KeyboardAccelerators.Add(a);
    }

    // MARK: 畫面

    /// <summary>
    /// 結束拾音、更新重開之前（不經過 AppWindow.Closing）：編輯中的內容、我的筆記、還沒按確定的回答存起來。
    /// 存不了不能擋著結束
    /// </summary>
    public void FlushDrafts()
    {
        Ui.Guard(detailView.FlushDrafts);
        Ui.Guard(personPage.FlushDrafts);
    }

    public void Refresh()
    {
        using var held = FullCollections.Hold();
        BuildToolbar();
        BuildFolders();
        BuildList();
        BuildFooter();
        // 編輯會議開著時不重建右邊的會議頁，關掉時補一次（design-windows §11.40）：覆蓋層底下重建的分頁列（SelectorBar）
        // 會畫到覆蓋層上面、跟著每次重建跳來跳去（2026-11-17 虛擬機：下載模型時每個進度都重讀會議、重建會議頁）
        if (editor is not null)
        {
            detailStale = true;
            return;
        }
        // 離開人物頁：下次打開那個人回到各 5 條（R85.8，同 Mac 重建人物頁）
        if (!State.ShowsPeople) personPage.Leave();
        if (State.ShowsGlossary)
        {
            // 詞彙表（R129、M§103）：會議的內容先收起來（編輯中的存草稿），播放照常；捲動位置留著
            if (ReferenceEquals(detailHost.Child, detailView.Root)) detailView.FlushDrafts();
            glossaryPage.Show();
            if (!ReferenceEquals(detailHost.Child, glossaryPage.Root)) detailHost.Child = glossaryPage.Root;
            return;
        }
        if (State.ShowsPeople)
        {
            // 人物頁（M§60.2）：會議的內容先收起來（編輯中的存草稿），播放照常
            if (ReferenceEquals(detailHost.Child, detailView.Root)) detailView.FlushDrafts();
            var page = personPage.Show(State.People.FirstOrDefault(p => p.Id == State.SelectedPerson));
            if (!ReferenceEquals(detailHost.Child, page)) detailHost.Child = page;
            return;
        }
        // 選了兩場以上（R88.1）：右邊是「已選取 N 場會議」和能一起做的事
        if (!State.SearchActive && State.MultiSelected is { Count: > 1 } multi)
        {
            if (ReferenceEquals(detailHost.Child, detailView.Root)) detailView.FlushDrafts();
            // 「先轉錄這幾場」出不出現、字（M§96.3）變了也重建
            var signature = $"{State.ShowTrash}\u001F{string.Join(',', multi)}\u001F{PrioritizeTitle(multi)}";
            if (signature != multiSignature || multiPane is null)
            {
                multiSignature = signature;
                multiPane = MultiSelectionPane(multi);
            }
            if (!ReferenceEquals(detailHost.Child, multiPane)) detailHost.Child = multiPane;
            return;
        }
        multiPane = null;
        // 「與我分享」選到的一場（R125.5）：右邊是預覽
        if (State.Detail is null && !State.SearchActive && State.SelectedShared is { } sharedId
            && host.Controller.SharedWithMe.FirstOrDefault(i => i.Id == sharedId) is { } shared)
        {
            detailView.Clear();
            detailHost.Child = SharedPreview(shared);
            return;
        }
        if (State.Detail is { } detail) detailView.Show(detail);
        else detailView.Clear();
        Reuse.Show(detailHost, State.Detail is null ? EmptyDetail() : detailView.Root);
    }

    string? multiSignature;
    FrameworkElement? multiPane;

    /// <summary>選取的會議：多選時是那幾場（列表的順序），不然是目前這場（要在列表裡）</summary>
    public List<long> SelectedMeetings()
    {
        if (State.MultiSelected is { Count: > 1 } multi) return multi;
        return State.Selection is long id && State.FilteredMeetings.Any(m => m.Id == id) ? [id] : [];
    }

    /// <summary>
    /// 選了兩場以上的會議（R88、M§62、design-windows §11.23）：置中的圖示、「已選取 N 場會議」、說明、能一起做的事
    /// （移到資料夾、移到垃圾桶；垃圾桶裡是還原、永久刪除…）。排法同沒選會議時的畫面
    /// </summary>
    FrameworkElement MultiSelectionPane(List<long> ids)
    {
        var icon = new FontIcon { Glyph = "", FontSize = 40, Foreground = Ui.Secondary, HorizontalAlignment = HorizontalAlignment.Center };
        var title = Ui.Text(L.F("已選取 %lld 場會議", ids.Count), 20, bold: true);
        title.TextAlignment = TextAlignment.Center;
        var hint = Ui.Text(L.T("按住 Ctrl 點選可以加入或取消，按住 Shift 點選一次選一段。"), color: Ui.Secondary);
        hint.TextAlignment = TextAlignment.Center;
        StackPanel buttons;
        if (State.ShowTrash)
            buttons = Ui.Row(8, Ui.Button(L.T("還原"), () => host.Controller.Restore(ids)), Ui.Button(L.T("永久刪除…"), () => _ = ConfirmPurge(ids)));
        else
        {
            var folder = new DropDownButton { Content = Ui.Row(8, new SymbolIcon(Symbol.Folder), Ui.Text(L.T("移到資料夾"), wrap: false)) };
            AutomationProperties.SetName(folder, L.T("移到資料夾"));
            var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom };
            void Fill()
            {
                menu.Items.Clear();
                foreach (var item in FolderMenuItems(ids, CommonFolder(ids))) menu.Items.Add(item);
            }
            Fill();
            // 打開時才重建：資料夾可能改了
            menu.Opening += (_, _) => Ui.Guard(Fill);
            folder.Flyout = menu;
            // 可以還原的不確認、不加「…」（R160.3、D252），做完提示
            buttons = Ui.Row(8, folder, Ui.Button(L.T("移到垃圾桶"), () => Trash(ids)));
            // 先轉錄這幾場（R122.3、M§96.3）：同選單的第一項
            if (PrioritizeTitle(ids) is { } prioritize)
                buttons.Children.Insert(0, Ui.Button(prioritize, () => host.Controller.PrioritizeTranscription(ids, announce: true)));
        }
        buttons.HorizontalAlignment = HorizontalAlignment.Center;
        buttons.Margin = new Thickness(0, 8, 0, 0);
        var content = Ui.Column(10, icon, title, hint, buttons);
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        content.MaxWidth = 440;
        content.Padding = new Thickness(24);
        return new Grid { Children = { content } };
    }

    /// <summary>
    /// 錄音中的工具列：● 經過時間、停止。只建一次、之後只換字和顏色：錄音的狀態有人說話時一秒來好幾次，每次都換成新的按鈕的話，
    /// 按下到放開之間按鈕已經不是同一個，「停止」按不到，鍵盤焦點也會掉（同錄音畫面的 countdownRow）
    /// </summary>
    sealed record RecordingBar(Button Open, Microsoft.UI.Xaml.Shapes.Ellipse Dot, TextBlock Clock, string Theme)
    {
        public bool? Paused { get; set; }
    }

    RecordingBar? recordingBar;

    void BuildRecordingBar(Services.Capture.Recorder recorder)
    {
        if (recordingBar is null || recordingBar.Theme != Ui.ThemeKey)
        {
            toolbar.Children.Clear();
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8 };
            var clock = Ui.Text("", 14, wrap: false);
            var open = new Button { Content = Ui.Row(6, dot, clock) };
            open.Click += (_, _) => { if (recorder.MeetingId is long id) Reveal(id); };
            toolbar.Children.Add(open);
            toolbar.Children.Add(Ui.Button(L.T("停止"), recorder.Stop, tooltip: L.T("停止錄音並開始轉錄（Ctrl+R）")));
            recordingBar = new RecordingBar(open, dot, clock, Ui.ThemeKey);
        }
        var bar = recordingBar;
        var elapsed = TimeFormat.String(recorder.ElapsedSeconds);
        if (bar.Clock.Text != elapsed) bar.Clock.Text = elapsed;
        if (bar.Paused == recorder.IsPaused) return;
        bar.Paused = recorder.IsPaused;
        bar.Dot.Fill = recorder.IsPaused ? Ui.Secondary : Ui.Danger;
        var tip = recorder.IsPaused ? L.T("已暫停，點一下打開錄音中的會議") : L.T("錄音中，點一下打開這場會議");
        ToolTipService.SetToolTip(bar.Open, tip);
        // 按鈕上只有紅點和時間：螢幕閱讀器唸提示的字（R160.14）
        AutomationProperties.SetName(bar.Open, tip);
    }

    void BuildToolbar()
    {
        // 錄音中（側邊欄很窄）
        if (host.Recorder.IsRecording)
        {
            BuildRecordingBar(host.Recorder);
            return;
        }
        recordingBar = null;
        toolbar.Children.Clear();
        var settings = host.Settings;
        var record = Ui.IgnoreStrayKeyUp(new SplitButton { Content = Ui.Row(6, new SymbolIcon(Symbol.Microphone), Ui.Text(MeetingLanguages.Ui("錄音", "Record"), wrap: false)) });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(record, MeetingLanguages.Ui("錄音", "Record"));
        ToolTipService.SetToolTip(record, L.F("開始錄音（Ctrl+R），用%@辨識；點右邊的箭頭可以改錄音來源、麥克風和語言", settings.DefaultMeetingLanguage.UiName()));
        record.Click += (_, _) => host.Controller.StartRecording(State.CurrentFolder);
        var menu = new MenuFlyout();
        FillRecordMenu(menu);
        // 打開時才重建：麥克風的清單是當下的裝置（接上、拔掉耳機後，R58.1）
        menu.Opening += (_, _) => Ui.Guard(() => FillRecordMenu(menu));
        record.Flyout = menu;
        toolbar.Children.Add(record);
        toolbar.Children.Add(Ui.IconButton(Symbol.Message, L.T("問所有會議，回答附上是哪一場會議、哪個時間點"), () => App.Current.ShowAskAll()));
        toolbar.Children.Add(Ui.IconButton(Symbol.Setting, L.T("設定"), () => App.Current.ShowSettings()));
    }

#if DEBUG
    /// <summary>gcstress：工具列後面多放 40 個錄音按鈕那種按鈕，馬上排版（箭頭是排版時才建的）；再一次拆掉</summary>
    public void DebugAddButtons()
    {
        var extra = new StackPanel();
        for (var i = 0; i < 40; i++) extra.Children.Add(new SplitButton { Content = "x" });
        toolbar.Children.Add(extra);
        toolbar.UpdateLayout();
    }

    public void DebugRemoveButtons() => toolbar.Children.RemoveAt(toolbar.Children.Count - 1);
#endif

    /// <summary>錄音按鈕的下拉選單：錄音來源、麥克風（R58.1）、會議語言</summary>
    void FillRecordMenu(MenuFlyout menu)
    {
        var settings = host.Settings;
        menu.Items.Clear();
        foreach (var source in new[] { "mic", "both", "system" })
            menu.Items.Add(Ui.Check(SourceLabel(source), settings.RecordSource == source, () =>
            {
                settings.Set(AppSettings.RecordSourceKey, source);
                ShowNotice(L.F("之後的錄音：%@", SourceLabel(source)));
                BuildToolbar();
            }));
        menu.Items.Add(new MenuFlyoutSeparator());
        // 麥克風（R58.1）：跟設定頁的「麥克風」同一個設定；只錄電腦聲音時不列
        if (settings.RecordSource != "system")
        {
            var mic = new MenuFlyoutSubItem { Text = L.F("麥克風：%@", MicrophoneMenu.SelectedLabel(host)), Icon = new SymbolIcon(Symbol.Microphone) };
            foreach (var item in MicrophoneMenu.Items(host, id => settings.InputDevice == id, id =>
            {
                settings.Set(AppSettings.InputDeviceKey, id.Length == 0 ? null : id);
                ShowNotice(id.Length == 0
                    ? L.F("之後的錄音用系統預設的麥克風（%@）", MicrophoneMenu.Name(host, ""))
                    : L.F("之後的錄音用 %@", MicrophoneMenu.Name(host, id)));
                BuildToolbar();
            })) mic.Items.Add(item);
            menu.Items.Add(mic);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        foreach (var language in MeetingLanguages.All)
            menu.Items.Add(Ui.Check(language.Name(), settings.DefaultMeetingLanguage == language, () =>
            {
                settings.Set(AppSettings.DefaultMeetingLanguageKey, language.Code());
                ShowNotice(L.F("之後的錄音都用%@", language.UiName()));
                BuildToolbar();
            }));
    }

    public static string SourceLabel(string source) => source switch
    {
        "both" => L.T("麥克風＋電腦聲音（線上會議）"),
        "system" => L.T("只錄電腦聲音"),
        _ => L.T("只錄麥克風"),
    };

    void BuildFooter()
    {
        footer.Children.Clear();
        if (exportRow is { } export)
        {
            if (export.Row.Parent is Panel old) old.Children.Remove(export.Row);
            footer.Children.Add(export.Row);
        }
        if (host.Controller.ImportingCount > 0)
            footer.Children.Add(Ui.Row(8, new ProgressRing { Width = 16, Height = 16, IsActive = true },
                Ui.Text(L.F("正在匯入 %lld 個檔案…", host.Controller.ImportingCount), 13, color: Ui.Secondary)));
        // 雲端紀錄（R144、M§117.5）：同步中、空間滿了、沒同步成功
        if (CloudRecordsUi.SidebarStatus(this, host) is { } cloud) footer.Children.Add(cloud);
        // 模型下載中（M§7）
        foreach (var model in Enum.GetValues<ModelStore.Model>())
            if (host.Models.StateOf(model) is ModelStore.State.Downloading { Total: > 0 } d)
                footer.Children.Add(Ui.Column(2, Ui.Text(L.F("正在下載%@", ModelStore.Info(model).Name), 12, color: Ui.Secondary, maxLines: 1),
                    new ProgressBar { Maximum = d.Total, Value = d.Received }));
        // 更新下載中（R10.6、design-windows §14.2）：Velopack 只給百分比；下載好、驗證、套用前是「正在準備安裝」
        // 背景下載的不顯示（R169.1），只有使用者按的（M§142.3）
        var update = host.Updater is { DownloadInForeground: true } updater ? updater.Current : null;
        if (update is Updater.State.Downloading u)
            footer.Children.Add(Ui.Column(2, Ui.Text(L.F("正在下載更新 %lld%%", (long)u.Percent), 12, color: Ui.Secondary, maxLines: 1),
                new ProgressBar { Maximum = 100, Value = u.Percent }));
        else if (update is Updater.State.Installing)
            footer.Children.Add(Ui.Row(8, new ProgressRing { Width = 16, Height = 16, IsActive = true }, Ui.Text(L.T("正在準備安裝…"), 13, color: Ui.Secondary)));
        var trash = Ui.Link(State.ShowTrash ? L.T("回到所有會議") : L.F("垃圾桶（%lld）", State.Trash.Count), () => State.ToggleTrash());
        // 會議拖到這裡＝移到垃圾桶（R103.1）：不確認，同右鍵的一場（可以還原，提示照舊）；拖過去時字換成青瓷綠
        if (!State.ShowTrash)
        {
            trash.AllowDrop = true;
            trash.DragOver += (_, e) =>
            {
                if (DraggingMeetings(e) is null) return;
                if (dropRow is { } old) ShowRowDrop(old.Item, old.Drop, null);
                dropRow = null;
                ShowHeaderDrop(false);
                ShowTrashDrop(trash);
                e.AcceptedOperation = DataPackageOperation.Move;
                Caption(e, L.T("移到垃圾桶"));
                e.Handled = true;
            };
            trash.DragLeave += (_, _) => ShowTrashDrop(null);
            trash.Drop += (_, e) =>
            {
                ShowTrashDrop(null);
                if (DraggingMeetings(e) is not { } ids) return;
                e.Handled = true;
                EndDrag();
                host.Controller.MoveToTrash(ids);
            };
        }
        FrameworkElement? import = null;
        if (!State.ShowTrash)
        {
            // 點了跳選單：匯入檔案、從網址匯入（R156.12、M§131.8、D249；原本點字直接選檔，網址匯入藏在箭頭裡找不到）
            var button = Ui.PlainLink(new HyperlinkButton
            {
                Content = Ui.Row(4, new TextBlock { Text = L.T("匯入") },
                    new FontIcon { Glyph = "\uE70D", FontSize = 10, VerticalAlignment = VerticalAlignment.Center }),
                Padding = new Thickness(0),
            });
            AutomationProperties.SetName(button, L.T("匯入"));
            ToolTipService.SetToolTip(button, L.T("匯入錄音、影片、逐字稿或 .shiyin 封包（Ctrl+O），或從網址匯入影片、音檔（Ctrl+Shift+O）"));
            var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight };
            menu.Items.Add(MenuLook.Hint(Ui.Item(L.T("匯入錄音或檔案…"), () => _ = PickAndImport(), glyph: "\uE8E5"), "Ctrl+O"));
            // MenuFlyoutItem 畫不了第二行：「影片、音檔、分享連結」放在滑過的說明（design-windows §11.78）
            var fromUrl = MenuLook.Hint(Ui.Item(L.T("從網址匯入…"), () => ShowLinkImport(), glyph: "\uE71B"), "Ctrl+Shift+O");
            ToolTipService.SetToolTip(fromUrl, L.T("影片、音檔、分享連結"));
            menu.Items.Add(fromUrl);
            button.Click += (_, _) => menu.ShowAt(button);
            import = button;
        }
        footer.Children.Add(Ui.Bar(trash, null, import));
    }

    /// <summary>拖進來的不是檔案：瀏覽器的網址打開「從網址匯入」、帶好網址（R156.12）；DEBUG 的 dropurl 也走這裡</summary>
    public void DropUrl(Uri? webLink, string? text)
    {
        if (MediaLink.DroppedUrl(webLink, text) is { } url) ShowLinkImport(url);
    }

    FrameworkElement EmptyDetail()
    {
        StackPanel content;
        if (State.ShowTrash)
            content = Ui.Column(8, Ui.Text(L.T("垃圾桶"), 20, bold: true), Ui.Text(L.T("選一場會議來還原或永久刪除。"), color: Ui.Secondary));
        else if (State.Meetings.Count == 0)
        {
            // 三種新增會議的方式（R156.12）；使用說明放下面一行連結字
            var guide = Ui.PlainLink(Ui.Link(L.T("看使用說明"), () => App.Current.ShowGuide()), Ui.Secondary);
            guide.HorizontalAlignment = HorizontalAlignment.Left;
            content = Ui.Column(12, Ui.Text(L.T("還沒有會議"), 20, bold: true),
                Ui.Text(L.T("按「錄音」開始、把錄音檔拖進來，或從網址匯入影片、音檔。"), color: Ui.Secondary),
                Ui.Row(8, Ui.Button(L.T("開始錄音"), () => host.Controller.StartRecording(State.CurrentFolder), accent: true),
                    Ui.Button(L.T("匯入檔案…"), () => _ = PickAndImport()), Ui.Button(L.T("從網址匯入…"), () => ShowLinkImport())),
                guide);
        }
        else
            content = Ui.Column(8, Ui.Text(L.T("從左邊選一場會議"), 20, bold: true), Ui.Text(L.T("也可以把錄音檔拖進來，或從網址匯入（Ctrl+Shift+O）。"), color: Ui.Secondary));
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        return new Grid { Children = { content } };
    }
}
