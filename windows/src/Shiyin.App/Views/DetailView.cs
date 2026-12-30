using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Shiyin.Services.Export;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services;
using Shiyin.Transcribe;
using Shiyin.Services.Capture;

namespace Shiyin.App.Views;

/// <summary>
/// 會議內容（同 Mac 的 MeetingDetailView）：上方標題、資訊列、狀態或垃圾桶提示、草稿提示、猜到的名字；
/// 中間六個分頁（錄音中換成錄音的畫面）；下方播放列
/// </summary>
public sealed class DetailView
{
    readonly AppHost host;
    readonly MainWindow window;
    public Grid Root { get; } = new();
    readonly StackPanel top = new() { Spacing = 12, Padding = new Thickness(32, 20, 32, 10) };
    readonly SelectorBar tabs = new() { Margin = new Thickness(24, 0, 24, 0) };
    /// <summary>標題那一塊、分頁列放的內容欄（R175、W§11.93）：跟下面的內容左右對齊</summary>
    readonly ReadingColumn topColumn, tabsColumn;
    readonly Border content = new();
    readonly Border player = new();
    readonly Border status = new();
    MeetingDetail? detail;
    readonly TranscriptTab transcript;
    readonly RecordingPanel recording;
    readonly PlayerBar playerBar;
    readonly NotesTabs notes;

    /// <summary>會議紀錄的編輯器、逐字稿的一段正在改（雲端紀錄：這時別台的版本先不套用，M§117.3）</summary>
    public bool Editing => notes.Editing || transcript.Editing || notes.UnsavedNotes;
    /// <summary>紀錄分頁（DEBUG 的控制通道：就地改一條紀錄）</summary>
    public NotesTabs Notes => notes;
    readonly ReviewTab review;
    readonly AskTab ask;
    /// <summary>錄音中提問（M§129）：錄音畫面的「提問」和會議頁的「提問」分頁共用</summary>
    public LiveAsk LiveAsk { get; }
    /// <summary>會議頁的提問（DEBUG 的控制通道：ask、askstop、askretry、reanswer，M§136.7）</summary>
    public AskTab AskTab => ask;
    /// <summary>錄音中的畫面（DEBUG 的控制通道：右欄的分頁、錄音中提問）</summary>
    public RecordingPanel Recording => recording;
    /// <summary>待確認的回答（M§31.2）：待確認分頁和紀錄旁的就地回答共用；跟著目前的會議（Show 時同步）</summary>
    public ReviewDraft ReviewDraft { get; }
    /// <summary>心智圖的縮放（R91，DEBUG 的 state 讀）</summary>
    public MindMapZoom MindMapZoom => notes.MindMapZoom;
    /// <summary>逐字稿分頁（DEBUG 的 state 讀播放跟隨，W§11.97）</summary>
    public TranscriptTab Transcript => transcript;
    bool switchingTabs;

    public DetailView(AppHost host, MainWindow window)
    {
        this.host = host;
        this.window = window;
        ReviewDraft = new ReviewDraft(host, window);
        transcript = new TranscriptTab(host, window);
        LiveAsk = new LiveAsk(host, window);
        recording = new RecordingPanel(host, window, LiveAsk);
        playerBar = new PlayerBar(host);
        notes = new NotesTabs(host, window, ReviewDraft);
        review = new ReviewTab(host, window, ReviewDraft);
        ask = new AskTab(host, window, LiveAsk);
        playerBar.Tick += t => { if (window.State.Tab == DetailTab.Transcript) transcript.Follow(t); };
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            Root.RowDefinitions.Add(new RowDefinition { Height = h });
        // 錄音中下面是左右兩欄、佔整個視窗：標題照舊靠左、不設上限
        topColumn = new ReadingColumn(top, () => IsRecordingThis ? double.PositiveInfinity : PageColumn.ContentWidth(Ui.ContentScale, 0), centered: true);
        tabsColumn = Ui.Page(tabs);
        Add(topColumn, 0);
        Add(tabsColumn, 1);
        Add(content, 2);
        Add(player, 3);
        foreach (var tab in Enum.GetValues<DetailTab>()) tabs.Items.Add(new SelectorBarItem { Text = tab.Label(), Tag = tab });
        tabs.SelectionChanged += (_, _) =>
        {
            if (switchingTabs || tabs.SelectedItem?.Tag is not DetailTab tab) return;
            FlushDrafts();
            window.State.SetTab(tab);
        };
    }

    void Add(FrameworkElement element, int row)
    {
        Grid.SetRow(element, row);
        Root.Children.Add(element);
    }

    MeetingDetail Detail => detail!;
    bool IsRecordingThis => host.Recorder.IsRecording && host.Recorder.MeetingId == detail?.Meeting.Id;
    bool IsTrashed => detail?.Meeting.DeletedAt is not null;

    public void Clear()
    {
        FlushDrafts();
        detail = null;
    }

    /// <summary>換分頁、換會議、關視窗、結束、更新前：編輯中的東西存草稿（M§21.15、R20.6）；錄音中的「我的筆記」也是</summary>
    public void FlushDrafts()
    {
        recording.SaveNotes();
        transcript.FlushDraft();
        ReviewDraft.Flush();
        notes.FlushEditor();
        if (detail is not null) notes.SaveUserNotes();
    }

    public void Show(MeetingDetail value)
    {
        var changed = detail?.Meeting.Id != value.Meeting.Id;
        if (changed) FlushDrafts();
        // 「一起改逐字稿」的建議是那一場的（R163.4）：換了會議就收起來（重畫中，不再發通知）
        if (changed && host.Controller.TermFix?.MeetingId != value.Meeting.Id) host.Controller.ClearTermFix(notify: false);
        // 心智圖的縮放：換一場會議、切到逐字稿或提問時回到預設（R91.3）
        if (changed || window.State.Tab != DetailTab.Summary) notes.ResetMindMapZoom();
        detail = value;
        // 分享的狀態（D212）：打開會議頁時問一次伺服器；沒分享過不會連網
        if (changed && value.Meeting.Id is long shared) _ = host.Controller.LoadShareDetail(shared);
        ReviewDraft.Sync(value);
        notes.SettleEditing(value);
        BuildTop();
        // 欄寬看文字大小、是不是錄音中：這兩個元件一直留著，每次重畫重新量一次
        topColumn.InvalidateMeasure();
        tabsColumn.InvalidateMeasure();
        if (IsRecordingThis)
        {
            tabs.Visibility = Visibility.Collapsed;
            player.Child = null;
            recording.Show(value);
            Reuse.Show(content, recording.Root);
            return;
        }
        tabs.Visibility = Visibility.Visible;
        switchingTabs = true;
        foreach (var item in tabs.Items)
            if ((DetailTab)item.Tag == window.State.Tab) tabs.SelectedItem = item;
        switchingTabs = false;
        // 分頁是文字按鈕的樣子（M§102.1、R128.1）：選到的淡灰底，不用強調色的底線；深淺色換了也跟著換
        Ui.QuietTabs(tabs);
        // 三個分頁（R44.1）：待確認的題數顯示在紀錄頂部的那一條，不放分頁名稱；我的筆記在逐字稿頂部
        // 看以前的某一版會議紀錄時（R115.2），紀錄分頁和播放條的議題帶用那一版
        var shown = window.State.ViewingNotes is { } viewing ? value.ShowingNotesVersion(viewing.Notes) : value;
        Reuse.Show(content, window.State.Tab switch
        {
            DetailTab.Summary => notes.Page(shown, review),
            DetailTab.Transcript => transcript.Show(value, notes.UserNotesDisclosure(value)),
            _ => ask.Show(value, changed),
        });
        Reuse.Show(player, host.Paths.HasAudio(value.Meeting) ? playerBar.Show(shown) : AudioDownloading(value, changed) ?? AudioOffloaded(value));
    }

    /// <summary>
    /// 播放條的位置：這場的錄音還在從雲端紀錄下載（同 Mac，M§117.3）；打開時馬上同步一輪（這場排最前面），下載好就換成播放條。
    /// 連不上（離線、伺服器出錯）時不要一直轉圈：寫「要連上網路才能下載錄音」和「再試一次」（R152.4）
    /// </summary>
    UIElement? AudioDownloading(MeetingDetail value, bool changed)
    {
        if (value.Meeting.Id is not long id || host.Cloud.Status(id) is not { AudioPending: true }) return null;
        if (changed) _ = Task.Run(host.Cloud.Sync);
        if (host.Cloud.Current is CloudRecords.Phase.Failed)
            return PlayerRow(Ui.Row(8, Glyph("\uE7BA"), Centered(Ui.Text(L.T("要連上網路才能下載錄音"), 13, color: Ui.Secondary)),
                Ui.Button(L.T("再試一次"), host.Cloud.RetrySkipped)));
        return PlayerRow(Ui.Row(8, new ProgressRing { Width = 16, Height = 16, IsActive = true }, Ui.Text(L.T("正在從雲端下載錄音…"), 13, color: Ui.Secondary)));
    }

    /// <summary>
    /// 播放條的位置：這台沒有留錄音、在雲端（本機只留最近的錄音，R152、M§127，同 Mac 的 CloudAudioOffloaded）。
    /// 按「下載」拉回來（下載中換成上面的「正在從雲端下載錄音…」）；這個帳號沒登入、雲端紀錄沒打開時只說明
    /// </summary>
    UIElement? AudioOffloaded(MeetingDetail value)
    {
        if (!value.AudioInCloud || value.Meeting.Id is not long id) return null;
        if (host.Cloud.Status(id) is null) return PlayerRow(Ui.Row(8, Glyph("\uE753"), Centered(Ui.Text(LocalAudio.NeedsSignIn, 13, color: Ui.Secondary))));
        return PlayerRow(Ui.Row(8, Glyph("\uE753"), Centered(Ui.Text(L.T("錄音在雲端，這台電腦沒有留"), 13, color: Ui.Secondary)),
            Ui.Button(L.T("下載"), () => host.Controller.DownloadCloudAudio([id]))));
    }

    static StackPanel PlayerRow(StackPanel row)
    {
        row.HorizontalAlignment = HorizontalAlignment.Center;
        row.Margin = new Thickness(0, 12, 0, 12);
        // 橫排裡的字不會自己換行：英文的說明比較長，限制寬度讓它換行，不要超出會議頁
        foreach (var text in row.Children.OfType<TextBlock>()) text.MaxWidth = 520;
        return row;
    }

    static FontIcon Glyph(string glyph) => Centered(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Ui.Secondary });

    static T Centered<T>(T element) where T : FrameworkElement
    {
        element.VerticalAlignment = VerticalAlignment.Center;
        return element;
    }

    /// <summary>文字大小改了（R59）：逐字稿看得到的那幾段、錄音中的即時逐字稿重建（其他分頁由主視窗重畫）</summary>
    public void Rescale()
    {
        transcript.Rescale();
        recording.Rescale();
    }

    public void UpdateRecording()
    {
        if (detail is null) return;
        if (IsRecordingThis) recording.Update();
    }

    /// <summary>
    /// 轉錄、整理中每秒呼叫一次。狀態列的樣子（狀態、階段、在跑的工作）沒變時只改文字和進度條：
    /// 整塊換掉時會閃，滑鼠停在「取消」上也會一直被重設
    /// </summary>
    public void UpdateStatus()
    {
        if (detail is null || IsTrashed) return;
        // 逐字稿「精簡」產生中的進度（R96）
        if (window.State.Tab == DetailTab.Transcript && !IsRecordingThis) transcript.UpdateClean();
        if (StatusKey() == statusKey)
        {
            if (statusLiveText is not null && host.Controller.Status(Detail) is MeetingStatus.Transcribing t)
            {
                var running = host.Runner.ShownJob(Detail.Meeting.Id!.Value);
                var text = ServerText(running) ?? TranscribingText(t.Progress, t.Stage, running?.Remaining) + NoteSuffix(running);
                if (statusLiveText.Text != text) statusLiveText.Text = text;
                if (statusLiveProgress is not null && t.Progress is double p) statusLiveProgress.Value = p * 100;
            }
            return;
        }
        status.Child = StatusBanner();
        Reuse.SameAll(status.Child, "detail.status");
    }

    string? statusKey;
    TextBlock? statusLiveText;
    ProgressBar? statusLiveProgress;

    /// <summary>狀態列的樣子：一樣時不重建（轉錄的百分比、剩幾分鐘不算）</summary>
    string StatusKey()
    {
        var id = Detail.Meeting.Id!.Value;
        var state = host.Controller.Status(Detail);
        var running = host.Runner.ShownJob(id);
        var helpers = string.Join(",", Enum.GetValues<JobLane>().Select(l => host.Runner.Running(l)).Where(h => h is not null && h.Job.MeetingId == id).Select(h => h!.Job.Kind));
        if (host.Controller.ApplyingEdit == id) return "applyingEdit";
        return state switch
        {
            MeetingStatus.Transcribing t => $"transcribing|{t.Stage}|{t.Progress is null}|{running?.Server is not null}|{running?.Server?.Waiting}|{running?.Server?.Queued}|{running?.Server?.Upgrade}",
            MeetingStatus.Failed f => $"failed|{f.Kind}|{f.Error}",
            _ => $"{state.GetType().Name}|{running?.Job.Kind}|{running?.Provider}|{Detail.LatestJob?.Kind}|{window.State.QueuePosition(id)}",
        } + "|" + helpers + "|" + CloudSpeedKey(id) + "|" + (window.State.HelperResult is { } result && result.MeetingId == id ? result.Text : "");
    }

    public void FocusSearch() => transcript.FocusSearch();

    /// <summary>F3、Shift+F3（R111.2）：逐字稿搜尋的下一個、上一個</summary>
    public void StepSearch(int delta) => transcript.Step(delta);

    /// <summary>捲到這一段並暫時加底色（搜尋結果、出處、校正的「跳到第一處」）</summary>
    public void Flash(long segmentId, bool seek = false)
    {
        transcript.Flash(segmentId);
        if (seek && detail?.Segments.FirstOrDefault(s => s.Id == segmentId) is { } segment) host.Player.Seek(segment.Start, play: false);
    }

    // MARK: 上方

    void BuildTop()
    {
        top.Children.Clear();
        var meeting = Detail.Meeting;
        var title = Ui.Heading(meeting.DisplayTitle, meeting.MeetingLanguage, 26);
        title.IsTextSelectionEnabled = true;
        title.MaxLines = 2;
        // 標題旁灰色的鉛筆、分享圖示（M§102.2、R128.2）：滑過有說明，無障礙名稱是原本的「編輯」「分享」
        var edit = Ui.QuietIcon("\uE70F", L.T("編輯"), L.T("編輯會議資訊（名稱、日期、與會者…）"), () => _ = Dialogs.EditInfo(window, meeting));
        // 「匯出」在「更多」左邊（R60.1）；垃圾桶、錄音中的那場都不顯示（R60.3）
        var actions = IsTrashed || IsRecordingThis ? null : Ui.Row(4, ExportMenu(), MoreMenu());
        // 分享（R125.1）：透過企業伺服器或用檔案；垃圾桶、錄音中的那場不放。圖示同 Mac 的 person.badge.plus（「匯出」已經是分享的箭頭）
        var links = Ui.Row(2, edit);
        if (!IsTrashed && !IsRecordingThis)
            links.Children.Add(Ui.QuietIcon("\uE8FA", L.T("分享"), L.T("傳給同事、建立連結，或存成 .shiyin 檔案傳給別人"), () => _ = ShareDialog.Show(window, meeting.Id!.Value)));
        // 標題長的時候換行（最多兩行），圖示接在後面：放在橫的 StackPanel 裡不會換行，視窗窄時圖示會被切掉
        links.Margin = new Thickness(0, 5, 0, 0);   // 對齊標題的第一行（26 號字的行高約 35）
        top.Children.Add(Ui.Bar(null, Ui.Inline(title, links, 12), actions));
        top.Children.Add(InfoRow());
        if (IsTrashed) top.Children.Add(TrashBanner());
        else
        {
            status.Child = StatusBanner();
            top.Children.Add(status);
        }
        // 公司規定的錄音保留（R142.3）：3 天內會被刪時提醒，可以先匯出
        if (!IsTrashed && !IsRecordingThis && host.Paths.HasAudio(meeting)
            && CompanyPolicy.AudioDaysLeft(meeting, host.Enterprise.Account is { Cloud: false } a ? a.Retention : null, DateTimeOffset.Now) is int left and <= 3)
            top.Children.Add(Banner(Ui.Text(left == 0 ? L.T("錄音今天會依公司規定刪除，逐字稿和會議紀錄會留著。")
                    : L.F("錄音會在 %lld 天後依公司規定刪除，逐字稿和會議紀錄會留著。", left), 13),
                Ui.Button(L.T("匯出錄音…"), () => _ = Dialogs.Export(window, meeting.Id!.Value, ExportItem.Audio)), Ui.Subtle));
        if (meeting.NotesDraft != 0 && Detail.Notes is not null && !IsRecordingThis && !IsTrashed)
            top.Children.Add(Banner(Ui.Text(L.T("草稿：用錄音中的即時逐字稿整理的，正式轉錄完成後會自動更新"), 13, color: Ui.Secondary), null, Ui.Subtle));
        if (Detail.SpeakerSuggestions.Count > 0 && !IsRecordingThis && !IsTrashed) top.Children.Add(SuggestionsBanner());
        if (host.Controller.NoteItems.Lost is { } lost && lost.MeetingId == meeting.Id && !IsRecordingThis && !IsTrashed) top.Children.Add(LostTextBanner(window, lost.Text));
        if (host.Controller.TermFix is { } fix && fix.MeetingId == meeting.Id && !IsRecordingThis && !IsTrashed) top.Children.Add(TermFixBanner(fix));
        // 正式轉錄前整場確認語言換了語言（M§138.3、R166.3）：轉完才顯示；偵測前的語言跟現在一樣（同步回原本的語言）不顯示
        if (!IsRecordingThis && !IsTrashed && meeting.DetectedFrom is { } detectedFrom && MeetingLanguages.Parse(detectedFrom) is { } from
            && from != meeting.MeetingLanguage && !host.Controller.Status(Detail).IsActive && Detail.Segments.Any(s => s.Kind == "final"))
            top.Children.Add(DetectedLanguageBanner(meeting.Id!.Value, from, meeting.MeetingLanguage));
        // 每次重畫（背景的工作做完、資料改了）都整排重建：焦點在上面的按鈕上時給新的同一顆，不然跑到「播放」（design-windows §11.91）。
        // 狀態列另外給（每秒的更新也會單獨換掉它）
        Reuse.SameAll(status.Child, "detail.status");
        Reuse.SameAll(top, "detail.top");
    }

    /// <summary>
    /// 整場確認語言換了語言（M§138.3，同 Mac 的 DetectedLanguageBanner）：「改回」用原本的語言重新轉錄，✕ 收起來。同一起改逐字稿那一條的樣子
    /// </summary>
    UIElement DetectedLanguageBanner(long id, MeetingLanguage from, MeetingLanguage now)
    {
        var text = Ui.Text(L.F("這場聽起來是%@，已經用%@轉錄", now.UiName(), now.UiName()), 13, wrap: false);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        var revert = Sheet.Pill(L.F("改回%@", from.UiName()), compact: true, click: () => host.Controller.RevertDetectedLanguage(id));
        ToolTipService.SetToolTip(revert, L.F("用%@重新轉錄這場會議", from.UiName()));
        var close = Ui.Borderless(new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 11 }, Padding = new Thickness(6, 4, 6, 4) }, Ui.Secondary);
        ToolTipService.SetToolTip(close, L.T("不用"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, L.T("不用"));
        close.Click += (_, _) => host.Controller.DismissDetectedLanguage(id);
        Reuse.Same(close, "detail.banner.detectedLanguage.close");   // 三條提示的 ✕ 都叫「不用」：以那一條為鍵（design-windows §11.91）
        var icon = new FontIcon { Glyph = "\uE774", FontSize = 14, Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Center };
        return Banner(Ui.Split(icon, text, 8), Ui.Row(6, revert, close), new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(20, 0x2D, 0x6A, 0x5D)));
    }

    /// <summary>
    /// 就地改到一半、那一條已經不在了（M§74，同 Mac 的 LostNoteDraftBanner）：打的字留著，可以拷貝到別的地方；✕ 收掉。人物頁的待辦也用（R85.9）
    /// </summary>
    public static FrameworkElement LostTextBanner(MainWindow window, string typed)
    {
        void Close() { window.Host.Controller.NoteItems.DismissLost(); window.Refresh(); }
        var text = Ui.Text(L.F("會議紀錄已經變了，你正在改的那一條不在了。還沒存的字：「%@」", typed.Replace('\n', ' ')), 13, wrap: false);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(text, typed);
        var copy = Sheet.Pill(L.T("拷貝"), compact: true, click: () => { Copy.Text(typed); Close(); window.ShowNotice(L.T("已拷貝")); });
        var close = Ui.Borderless(new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 11 }, Padding = new Thickness(6, 4, 6, 4) }, Ui.Secondary);
        ToolTipService.SetToolTip(close, L.T("不用"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, L.T("不用"));
        close.Click += (_, _) => Close();
        Reuse.Same(close, "banner.lostText.close");
        var icon = new FontIcon { Glyph = "\uE70F", FontSize = 14, Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Center };
        return Banner(Ui.Split(icon, text, 8), Ui.Row(6, copy, close), new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(20, 0x2D, 0x6A, 0x5D)));
    }

    /// <summary>
    /// 在紀錄、標題改字之後，建議一起改逐字稿（R163、M§137，同 Mac 的 TermFixBanner）：「一起改…」打開帶好字的用詞修正，✕ 收起來。
    /// 同猜到說話者那一條的底色
    /// </summary>
    UIElement TermFixBanner(TermFixOffer fix)
    {
        var id = fix.MeetingId;
        var text = Ui.Text(L.F("逐字稿還有 %lld 段寫成「%@」，要一起改成「%@」嗎？", fix.Offer.Segments, fix.Offer.From, fix.Offer.To), 13, wrap: false);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        var open = Sheet.Pill(L.T("一起改…"), compact: true, click: () =>
        {
            host.Controller.ClearTermFix();
            _ = Dialogs.Replace(window, id, fix.Offer.From, fix.Offer.To);
        });
        ToolTipService.SetToolTip(open, L.F("打開用詞修正，把「%@」換成「%@」", fix.Offer.From, fix.Offer.To));
        var close = Ui.Borderless(new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 11 }, Padding = new Thickness(6, 4, 6, 4) }, Ui.Secondary);
        ToolTipService.SetToolTip(close, L.T("不用"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, L.T("不用"));
        close.Click += (_, _) => host.Controller.ClearTermFix();
        Reuse.Same(close, "detail.banner.termFix.close");
        var icon = new FontIcon { Glyph = "\uE8AC", FontSize = 14, Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Center };
        return Banner(Ui.Split(icon, text, 8), Ui.Row(6, open, close), new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(20, 0x2D, 0x6A, 0x5D)));
    }

    FrameworkElement InfoRow()
    {
        var meeting = Detail.Meeting;
        // 每一項上下置中（名字是按鈕時比一般的文字高一點）。放不下時換行，不切掉：資料夾、日期、長度加上四位與會者和「自動」，
        // 英文介面在一般的視窗寬度會超出、最後一位被切一半（2026-11-16 英文巡檢；Mac 的 HStack 是把字縮成省略號）
        var info = new FlowPanel { Spacing = 16, LineSpacing = 6 };
        // 資料夾寫完整路徑（子資料夾不同層可以同名，R153.3）
        if (window.State.FolderPathText(meeting.FolderId) is { Length: > 0 } folderName)
            info.Children.Add(Ui.Row(4, new SymbolIcon(Symbol.Folder) { Foreground = Ui.Secondary }, Ui.Text(folderName, 13, color: Ui.Secondary, wrap: false)));
        // 分享（R125.4、R125.5）：分享出去的寫幾個人、有沒有連結（點了打開分享對話框）；匯入的分享寫是誰分享的
        if (meeting.Id is long meetingId && host.Controller.ShareDetail(meetingId) is { } share)
        {
            var text = share.Recipients.Count == 0 ? L.T("已建立連結")
                : share.Link is null ? L.F("已分享給 %lld 人", share.Recipients.Count) : L.F("已分享給 %lld 人・連結", share.Recipients.Count);
            var shared = new HyperlinkButton
            {
                Content = Ui.FollowForeground(Ui.Row(4, new FontIcon { Glyph = "\uE716", FontSize = 14 }, Ui.Text(text, 13, wrap: false))),
                Padding = new Thickness(0), MinHeight = 0, Foreground = Ui.Secondary,
            };
            shared.Click += (_, _) => _ = ShareDialog.Show(window, meetingId);
            ToolTipService.SetToolTip(shared, L.T("看名單、連結，或停止分享"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(shared, text);
            info.Children.Add(shared);
        }
        if (meeting.SharedFrom is { Length: > 0 } from)
            info.Children.Add(Ui.Row(4, new FontIcon { Glyph = "\uE896", FontSize = 14, Foreground = Ui.Secondary }, Ui.Text(L.F("來自 %@ 的分享", from), 13, color: Ui.Secondary, wrap: false)));
        info.Children.Add(Ui.Text($"{meeting.MeetingDate} {DateText.Weekday(meeting.MeetingDate, MeetingLanguages.Interface)}", 13, color: Ui.Secondary, wrap: false));
        if (meeting.DurationSeconds is not null) info.Children.Add(Ui.Text(L.Ui(TimeFormat.Duration(meeting.DurationSeconds, MeetingLanguages.Interface)), 13, color: Ui.Secondary, wrap: false));
        // 從網址匯入的來源（R156.8、M§131.8）：網站名稱，點了用瀏覽器打開
        if (meeting.SourceUrl is { Length: > 0 } sourceUrl && Uri.TryCreate(sourceUrl, UriKind.Absolute, out var sourceUri))
        {
            var source = new HyperlinkButton
            {
                Content = Ui.FollowForeground(Ui.Row(4, new FontIcon { Glyph = "\uE71B", FontSize = 14 }, Ui.Text(MediaLink.SiteName(sourceUri), 13, wrap: false))),
                Padding = new Thickness(0), MinHeight = 0, Foreground = Ui.Secondary, NavigateUri = sourceUri,
            };
            ToolTipService.SetToolTip(source, sourceUrl);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(source, MediaLink.SiteName(sourceUri));
            info.Children.Add(source);
        }
        // 雲端紀錄（R144、M§117.5）：已存到雲端、等著上傳
        if (meeting.Id is long cloudId && CloudRecordsUi.Badge(window, host, cloudId) is { } badge) info.Children.Add(badge);
        if (Detail.UntranscribedMinutes is int minutes)
        {
            // 自動停止的錄音（M§35.3、R48.3）：後面沒人說話的部分沒有轉錄
            var note = Ui.Text(L.F("最後 %lld 分鐘沒有人說話，沒有轉錄", minutes), 13, color: Ui.Secondary, wrap: false);
            ToolTipService.SetToolTip(note, L.T("錄音中很久沒人說話，拾音自動停止了錄音。要轉錄全部的話，用「更多 → 重新處理 → 重新轉錄」。"));
            info.Children.Add(note);
        }
        if (Detail.Speakers.Count > 0)
        {
            // 與會者：頭像加名字，最多 4 位，其他收成「+N」（M§59、R84.1）
            var speakers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var ids = Detail.Speakers.Keys.Order().ToList();
            foreach (var idx in ids.Take(VisibleSpeakers)) speakers.Children.Add(SpeakerChip(idx));
            if (ids.Count > VisibleSpeakers)
            {
                var plus = new HyperlinkButton
                {
                    Content = Ui.Text($"+{ids.Count - VisibleSpeakers}", 13, color: Ui.Secondary, wrap: false), Padding = new Thickness(2, 0, 2, 0),
                    MinHeight = 0, VerticalAlignment = VerticalAlignment.Center,
                };
                // 其他人每一位一個子選單，內容同點他的名字（M§59、R84.1；GitHub #50）；「重新命名…」打開同一個對話框（R160.2）
                var more = new MenuFlyout();
                foreach (var idx in ids.Skip(VisibleSpeakers))
                {
                    // 聲紋自動帶入的名字照樣標「自動」（同外面的名字，GitHub #61）；子選單只能放文字
                    var name = Detail.Speakers[idx];
                    var person = new MenuFlyoutSubItem { Text = Detail.SpeakerSources.GetValueOrDefault(idx) == "voiceprint" ? L.F("%@（自動）", name) : name };
                    AddNameMenu(person.Items, idx);
                    more.Items.Add(person);
                }
                plus.Click += (_, _) => more.ShowAt(plus);
                ToolTipService.SetToolTip(plus, L.T("其他與會者"));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(plus, L.T("其他與會者"));
                speakers.Children.Add(plus);
            }
            info.Children.Add(speakers);
        }
        else if (meeting.ParticipantList.Count > 0) info.Children.Add(Ui.Text(string.Join(L.T("、"), meeting.ParticipantList), 13, color: Ui.Secondary, wrap: false));

        var menus = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        menus.Children.Add(MeetingSettingsMenu());
        // 會議的參考文件（M§39.4、design-windows §11.8）：垃圾桶裡的會議不放
        if (!IsTrashed) menus.Children.Add(DocumentsMenu());
        foreach (var child in info.Children.OfType<FrameworkElement>()) child.VerticalAlignment = VerticalAlignment.Center;
        // 放得下時同一列、選單靠右；放不下時選單換到下一行（同 Mac 的 ViewThatFits）
        return new LeadingTrailing(info, menus);
    }

    /// <summary>會議頁上方最多顯示幾位與會者（M§59）</summary>
    const int VisibleSpeakers = 4;

    /// <summary>
    /// 一位與會者：頭像加名字（M§58.2）。聲紋自動帶入的名字（M§21.4，同 Mac 的 AutoSpeakerName）：名字本身可以點（沒有框和箭頭），
    /// 後面接一個小膠囊「自動」。點名字直接選是別人（最像的幾位認識的人，一次改名、記住聲音、改會議紀錄，R33.4），或說不是他。
    /// 其他的點名字打開重新命名說話者的對話框（R160.2，同逐字稿點名字）
    /// </summary>
    FrameworkElement SpeakerChip(int idx)
    {
        var avatar = Ui.Avatar(Detail.Speakers[idx], Ui.Speaker(idx), 20, idx == Detail.SelfIdx);
        avatar.VerticalAlignment = VerticalAlignment.Center;
        // 名字是灰字（跟著按鈕的字色，滑過一般字色），說話者的顏色只留在頭像（M§102.2、R128.3）
        var name = Ui.Text(Detail.Speakers[idx], 13, wrap: false);
        if (Detail.SpeakerSources.GetValueOrDefault(idx) != "voiceprint")
        {
            // 點名字重新命名、右鍵：重新命名…、合併到 ▸（R100）
            name.VerticalAlignment = VerticalAlignment.Center;
            var chip = Ui.PlainLink(new HyperlinkButton { Content = Ui.FollowForeground(Ui.Row(5, avatar, name)), Padding = new Thickness(0), MinHeight = 0, VerticalAlignment = VerticalAlignment.Center }, Ui.Secondary);
            chip.Click += (_, _) => RenameSpeaker(idx);
            chip.ContextFlyout = SpeakerMenu(idx);
            ToolTipService.SetToolTip(chip, L.F("重新命名「%@」，整場的逐字稿和會議紀錄都會跟著改", Detail.Speakers[idx]));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, Detail.Speakers[idx]);
            return chip;
        }
        // 頭像也放進按鈕裡：點頭像、點名字都打開同一個選單（R83.2）
        var button = Ui.PlainLink(new HyperlinkButton { Content = Ui.FollowForeground(Ui.Row(5, avatar, name)), Padding = new Thickness(0), MinHeight = 0, VerticalAlignment = VerticalAlignment.Center }, Ui.Secondary);
        var menu = new MenuFlyout();
        AddNameMenu(menu.Items, idx);
        button.Click += (_, _) => menu.ShowAt(button);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, L.F("%@（自動）", Detail.Speakers[idx]));
        var badge = new Border
        {
            Child = Ui.Text(L.T("自動"), 10, color: Ui.Secondary, wrap: false), Background = Ui.Subtle,
            CornerRadius = new CornerRadius(7), Padding = new Thickness(5, 0, 5, 1), VerticalAlignment = VerticalAlignment.Center,
        };
        var auto = Ui.Row(4, button, badge);
        ToolTipService.SetToolTip(auto, L.T("拾音認出這個人的聲音，自動帶入名字。不對的話點名字"));
        // 右鍵（R100）：重新命名…、合併到 ▸（點名字照舊是「是別人／不是他」的選單）
        button.ContextFlyout = SpeakerMenu(idx);
        return auto;
    }

    /// <summary>重新命名說話者（R160.2）：頁首的名字、「+N」、右鍵都打開同一個對話框（同逐字稿點名字）</summary>
    void RenameSpeaker(int idx)
    {
        if (detail is { } d) _ = Dialogs.RenameSpeaker(window, d, idx);
    }

    /// <summary>
    /// 點名字的選單：聲紋自動帶入的是「是別人／不是他」（R33.4）；其他的同右鍵（重新命名…、合併到 ▸）。
    /// 「+N」裡每一位的子選單也用這份（同 Mac 的 MeetingHeader.nameMenu）。「其他人…」打開重新命名的對話框（R160.2）
    /// </summary>
    void AddNameMenu(IList<MenuFlyoutItemBase> items, int idx)
    {
        var meetingId = Detail.Meeting.Id!.Value;
        if (Detail.SpeakerSources.GetValueOrDefault(idx) != "voiceprint")
        {
            AddSpeakerMenu(items, idx);
            return;
        }
        var others = Detail.SpeakerCandidates.GetValueOrDefault(idx) ?? [];
        if (others.Count > 0)
        {
            items.Add(Ui.Item(L.T("是別人："), () => { }, enabled: false));
            foreach (var other in others)
                items.Add(Ui.Item(other, () => host.Controller.RenameSpeaker(meetingId, idx, other)));
            items.Add(new MenuFlyoutSeparator());
        }
        items.Add(Ui.Item(L.T("其他人…"), () => RenameSpeaker(idx)));
        items.Add(new MenuFlyoutSeparator());
        items.Add(Ui.Item(L.F("不是%@（不知道是誰）", Detail.Speakers[idx]), () => host.Controller.RejectVoiceprintMatch(meetingId, idx)));
        AddDeleteLines(items, idx);
    }

    /// <summary>會議頁上方說話者的右鍵（R100、M§74）：重新命名…、合併到 ▸（其他說話者，同逐字稿的合併 R36）</summary>
    MenuFlyout SpeakerMenu(int idx)
    {
        var menu = new MenuFlyout();
        AddSpeakerMenu(menu.Items, idx);
        return menu;
    }

    void AddSpeakerMenu(IList<MenuFlyoutItemBase> items, int idx)
    {
        var meetingId = Detail.Meeting.Id!.Value;
        items.Add(Ui.Item(L.T("重新命名…"), () => RenameSpeaker(idx), icon: Symbol.Rename));
        var others = Detail.Speakers.Keys.Order().Where(k => k != idx).ToList();
        if (others.Count > 0)
        {
            var merge = new MenuFlyoutSubItem { Text = L.T("合併到"), Icon = new SymbolIcon(Symbol.People) };
            foreach (var other in others) merge.Items.Add(Ui.Item(Detail.Speakers[other], () => host.Controller.MergeSpeaker(meetingId, idx, other)));
            items.Add(merge);
        }
        AddDeleteLines(items, idx);
    }

    /// <summary>「刪除「X」說的所有句子…」（R171.1、M§144）：放最後、前面分隔線、紅字；只有一位說話者時不放</summary>
    void AddDeleteLines(IList<MenuFlyoutItemBase> items, int idx)
    {
        var detail = Detail;
        if (!detail.CanDeleteLines(idx)) return;
        items.Add(new MenuFlyoutSeparator());
        items.Add(Ui.DangerItem(L.F("刪除「%@」說的所有句子…", detail.Speakers[idx]), () => _ = window.ConfirmDeleteSpeakerSegments(detail, idx)));
    }

    /// <summary>
    /// 「會議設定」（M§59、R84.2）：範本、會議語言、大約幾個人（只在錄這場時）放在一個選單，分三段、打勾目前的選項；
    /// 標題寫「&lt;範本&gt;・&lt;語言&gt;」
    /// </summary>
    DropDownButton MeetingSettingsMenu()
    {
        var meeting = Detail.Meeting;
        var id = meeting.Id!.Value;
        var templates = window.State.Templates;
        var template = templates.FirstOrDefault(t => t.Id == meeting.TemplateId)?.DisplayName() ?? L.T("一般會議");
        var recordingThis = IsRecordingThis;
        var menu = new MenuFlyout();
        menu.Items.Add(Ui.Item(L.T("範本"), () => { }, enabled: false));
        foreach (var t in templates) menu.Items.Add(Ui.Check(t.DisplayName(), t.Id == meeting.TemplateId, () => host.Controller.SetTemplate(id, t.Id)));
        // 會議語言（M§16.3）
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.Item(L.T("會議語言"), () => { }, enabled: false));
        foreach (var l in MeetingLanguages.All) menu.Items.Add(Ui.Check(l.Name(), l == meeting.MeetingLanguage, () => host.Controller.SetMeetingLanguage(id, l)));
        // 錄音中先填人數（M§26.2）：錄完轉錄時用
        if (recordingThis)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Ui.Item(L.T("大約幾個人"), () => { }, enabled: false));
            menu.Items.Add(Ui.Check(L.T("自動判斷"), meeting.MinSpeakers is null, () => host.Controller.SetMinSpeakers(id, null)));
            for (var i = 2; i <= 12; i++)
            {
                var value = i;
                menu.Items.Add(Ui.Check(L.F("%lld 人", value), meeting.MinSpeakers == value, () => host.Controller.SetMinSpeakers(id, value)));
            }
        }
        else if (meeting.DeletedAt is null)
        {
            // 錄完才發現人數不對（R22.5、GitHub #57）：同一個地方打開重新辨識說話者，在那裡選大約幾個人
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Ui.Item(L.T("大約幾個人…"), () => { if (host.Controller.RequestRediarize(id)) _ = Dialogs.Rediarize(window, id); }, icon: Symbol.People));
        }
        var label = recordingThis && meeting.MinSpeakers is int n
            ? L.F("%@・%@・大約 %lld 人", template, meeting.MeetingLanguage.Name(), n)
            : L.F("%@・%@", template, meeting.MeetingLanguage.Name());
        // 沒有框：跟資訊列同一層，不比標題搶眼（M§59，2026-11-15 照 Mac 改）
        // 灰字（M§102.2、R128.3）
        var button = Ui.Borderless(new DropDownButton { Content = Ui.Row(6, new FontIcon { Glyph = "\uE9E9", FontSize = 14 }, Ui.Text(label, wrap: false)), Flyout = menu }, Ui.Secondary);
        // 內容是圖示加文字時，無障礙名稱不會自動帶出來
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, recordingThis
            ? L.T("範本、會議語言、大約幾個人。人多、吵雜或手機放在桌上錄音時，先告訴拾音大約幾個人，說話者會分得比較準")
            : L.T("範本和會議語言。換了之後，從「更多 → 重新處理」重新轉錄或重新整理會議紀錄"));
        return button;
    }

    /// <summary>
    /// 會議的參考文件（R61.1、R61.4，同 Mac 的 DocumentsMenu）：標籤「加入文件」「N 份文件」「正在讀取文件…」，
    /// 每一份是子選單（打開、移除），最後「加入文件…」
    /// </summary>
    DropDownButton DocumentsMenu()
    {
        var id = Detail.Meeting.Id!.Value;
        var reading = host.Controller.ReadingDocuments.GetValueOrDefault(id) ?? [];
        var label = reading.Count > 0 ? L.T("正在讀取文件…") : Detail.Documents.Count == 0 ? L.T("加入文件") : L.F("%lld 份文件", Detail.Documents.Count);
        var button = Ui.Borderless(new DropDownButton { Content = Ui.Row(6, new SymbolIcon(Symbol.Attach), Ui.Text(label, wrap: false)) }, Ui.Secondary);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, L.T("會議中一起討論的文件（簡報、規格書、報價單…）。整理會議紀錄、提問時會一起參考；也可以把文件拖進視窗"));
        var menu = new MenuFlyout();
        foreach (var document in Detail.Documents)
        {
            var sub = new MenuFlyoutSubItem { Text = DocumentTitle(document) };
            sub.Items.Add(Ui.Item(L.T("打開"), () => { if (host.Controller.DocumentFile(document) is { } path) Shiyin.Platform.Shell.OpenFile(path); }));
            sub.Items.Add(Ui.Item(L.T("移除"), () => host.Controller.RemoveDocument(document.Id!.Value)));
            menu.Items.Add(sub);
        }
        foreach (var name in reading) menu.Items.Add(Ui.Item(L.F("正在讀取「%@」…", name), () => { }, enabled: false));
        if (Detail.Documents.Count > 0 || reading.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.Item(L.T("加入文件…"), () => _ = window.PickDocuments(id)));
        button.Flyout = menu;
        return button;
    }

    /// <summary>「報價單.pdf（3 頁）」；照長度分配後被截掉的接「，太長，只用前 N 頁」（M§39.3）</summary>
    string DocumentTitle(MeetingDocument document)
    {
        var use = Detail.DocumentUse.GetValueOrDefault(document.Id ?? 0);
        var pages = use?.Document.Pages.Count ?? 0;
        var text = document.DocumentKind switch
        {
            DocumentKind.Pdf => L.F("%@（%lld 頁）", document.Name, pages),
            DocumentKind.Pptx => L.F("%@（%lld 張投影片）", document.Name, pages),
            _ => document.Name,
        };
        if (use is { Truncated: true })
            text += (use.CutByPages ? document.DocumentKind : DocumentKind.Text) switch
            {
                DocumentKind.Pdf => L.F("，太長，只用前 %lld 頁", use.IncludedPages),
                DocumentKind.Pptx => L.F("，太長，只用前 %lld 張", use.IncludedPages),
                _ => L.T("，太長，只用前面的部分"),
            };
        return text;
    }

    /// <summary>狀態列：左邊的說明放中間那欄（長的會換行），跟右邊的按鈕上下置中</summary>
    /// <param name="lines">說明在幾行內放不下，按鈕就換到下一行（BannerPanel）；0 是只在說明太窄時才換</param>
    /// <param name="below">同一個底色下面再一行（轉得慢時推薦雲端，R176）</param>
    static Border Banner(UIElement left, UIElement? right, Brush background, int lines = 0, UIElement? below = null)
    {
        if (left is FrameworkElement l) l.VerticalAlignment = VerticalAlignment.Center;
        if (right is FrameworkElement rr) rr.VerticalAlignment = VerticalAlignment.Center;
        // 說明太窄時按鈕換到下面一行（BannerPanel，M§22.2）
        var bar = right is FrameworkElement r ? new BannerPanel(left, r, 12, lines) : (FrameworkElement)left;
        // 對比主題時沒有底色、一圈細框（Ui.Tinted）
        if (below is not null) bar = Ui.Column(8, bar, below);
        return Ui.Tinted(new Border { Child = bar, Padding = new Thickness(14, 8, 14, 8), CornerRadius = new CornerRadius(8) }, background);
    }

    Border TrashBanner()
    {
        var id = Detail.Meeting.Id!.Value;
        return Banner(Ui.Text(L.T("這場會議在垃圾桶裡，30 天後會永久刪除"), 13),
            // 會開確認的加「…」（R160.8）
            Ui.Row(8, Ui.Button(L.T("還原"), () => host.Controller.Restore(id)), Ui.Button(L.T("永久刪除…"), () => _ = window.ConfirmPurge(id))), Ui.Subtle);
    }

    /// <summary>工作進度、失敗原因；背景的輔助工作（校正、猜說話者、重新辨識說話者）也顯示一行</summary>
    UIElement? StatusBanner()
    {
        statusKey = StatusKey();
        statusLiveText = null;
        statusLiveProgress = null;
        var id = Detail.Meeting.Id!.Value;
        var state = host.Controller.Status(Detail);
        var running = host.Runner.ShownJob(id);
        Button Cancel() => Ui.Button(L.T("取消"), () => { window.State.ManualChecks.Remove(id); host.Controller.CancelJobs(id); });
        // 編輯會議、分成兩場、還原：接錄音要幾秒（M§81.5）
        if (host.Controller.ApplyingEdit == id)
            return Banner(Ui.Row(10, new ProgressRing { IsActive = true, Width = 16, Height = 16 }, Ui.Text(L.T("正在套用編輯…"), 13, color: Ui.Secondary)), null, Ui.Subtle);
        // 企業伺服器在排隊、連不上時，可以改在這台電腦轉錄（R50.5）
        Button Local() => Ui.Button(L.T("改在這台電腦轉錄"), () => host.Runner.TranscribeLocally(id));
        var warm = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(30, 0xB9, 0x7F, 0x06));
        // 會議的狀態：說明兩行內放不下（失敗的原因三行）按鈕就換到下一行（同 Mac 的 BannerLayout，M§22.2）
        Border StatusRow(UIElement left, UIElement? right, Brush background, int lines = 2, UIElement? below = null) => Banner(left, right, background, lines, below);
        switch (state)
        {
            case MeetingStatus.Queued when Detail.LatestJob?.Kind == JobKind.Download:
                return StatusRow(Ui.Text(L.T("排隊等待下載"), 13), Cancel(), warm);
            case MeetingStatus.Queued when Detail.LatestJob?.Kind == JobKind.Transcribe:
                // 排第幾、先轉錄這場（R122.3、M§96.3）：不算正在轉的那場；已經是下一個時不放按鈕
                return window.State.QueuePosition(id) switch
                {
                    0 => StatusRow(Ui.Text(L.T("排隊等待轉錄，下一個就輪到這場"), 13), Cancel(), warm),
                    int ahead => StatusRow(Ui.Text(L.F("排隊等待轉錄，前面還有 %lld 場在排隊", ahead), 13),
                        Ui.Row(8, Ui.Button(L.T("先轉錄這場"), () => host.Controller.PrioritizeTranscription([id], announce: false)), Cancel()), warm),
                    null => StatusRow(Ui.Text(L.T("排隊等待轉錄"), 13), Cancel(), warm),
                };
            case MeetingStatus.Queued:
                return StatusRow(Ui.Text(L.T("排隊等待整理"), 13), Cancel(), warm);
            case MeetingStatus.Transcribing when running?.Server is { Waiting: true } waiting:
                // 在等企業伺服器（連不上、登入失效，R50.5）：不顯示百分比，可以改在這台電腦轉錄
                statusLiveText = Ui.Text(waiting.Text, 13, maxLines: 2);
                // 雲端的額度用完（R136.7）：多「升級方案…」
                // 兩欄（不是橫的 StackPanel）：說明才拿得到寬度、長的換到第二行（額度用完的說明比較長）
                return StatusRow(Ui.Split(new SymbolIcon(Symbol.Clock) { VerticalAlignment = VerticalAlignment.Top }, statusLiveText, 10),
                    Ui.Row(8, Local(), waiting.Quota ? Ui.Button(L.T("升級方案…"), () => AccountSignIn.OpenPricing(host)) : null, Cancel()), warm);
            case MeetingStatus.Transcribing when running?.Server is { Queued: true } queued:
                // 在伺服器上排隊：進度不會動，不顯示百分比、剩餘時間（同上面的排隊等待轉錄，M§36.3）
                statusLiveText = Ui.Text(ServerText(running)!, 13, maxLines: 2);
                // 免費方案在拾音雲端排隊、前面有人（R167.2）：多「訂閱優先轉錄…」
                return StatusRow(Ui.Split(new SymbolIcon(Symbol.Clock) { VerticalAlignment = VerticalAlignment.Top }, statusLiveText, 10),
                    Ui.Row(8, Local(), queued.Upgrade ? Ui.Button(L.T("訂閱優先轉錄…"), () => AccountSignIn.OpenPricing(host)) : null, Cancel()), warm);
            case MeetingStatus.Transcribing when host.CloudSpeed.For(id) == CloudSpeed.Row.Switching:
                // 按了改用雲端，等這台電腦停下來（R176.4）：還寫「轉錄中 14%」像按了沒反應
                return StatusRow(Ui.Split(new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center },
                    Ui.Text(L.T("正在改用拾音雲端轉錄…"), 13), 10), Cancel(), warm);
            case MeetingStatus.Transcribing t:
                // 說明拿得到寬度（放不下時換行）、進度條先從 160 縮到 60（同 Mac，M§22.2）。原本是橫的 StackPanel：
                // 英文「Transcribing on the enterprise server 15%, about 15 min left」直接被切掉，進度條整個看不到
                statusLiveProgress = t.Progress is double p ? new ProgressBar { Value = p * 100, MinWidth = 60, MaxWidth = 160, Foreground = Ui.Signal } : null;
                statusLiveText = Ui.Text(TranscribingText(t.Progress, t.Stage, running?.Remaining) + NoteSuffix(running), 13);
                return StatusRow(new ShrinkRow(10, 0, statusLiveText, (UIElement?)statusLiveProgress ?? new ProgressRing { IsActive = true, Width = 16, Height = 16 })
                              { Elastic = statusLiveProgress is null ? -1 : 1 },
                    running?.Server is not null ? Ui.Row(8, Local(), Cancel()) : Cancel(), warm, below: CloudSpeedRow(id));
            case MeetingStatus.Summarizing:
                var provider = running?.Provider?.ShortLabel() ?? "";
                var text = running?.Job.Kind == JobKind.Revise ? L.F("正在用 %@ 依你的回答修正會議紀錄…", provider) : L.F("正在用 %@ 整理會議紀錄…", provider);
                return StatusRow(Ui.Row(10, new ProgressRing { IsActive = true, Width = 16, Height = 16 }, Ui.Text(text, 13)), Cancel(), warm);
            case MeetingStatus.Failed { Kind: JobKind.Download } downloadFailed:
                // 從網址匯入的下載（R156.7）：同一個網址再排一次
                return StatusRow(Ui.Split(new SymbolIcon(Symbol.Important) { Foreground = Ui.Danger, VerticalAlignment = VerticalAlignment.Top },
                        Ui.Text(L.F("下載失敗：%@", L.Ui(downloadFailed.Error)), 13, maxLines: 3, select: true), 8),
                    Ui.Button(L.T("重新下載"), () => host.Controller.Retry(id)), new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(30, 0xC0, 0x39, 0x2B)), lines: 3);
            case MeetingStatus.Failed f:
                var actions = Ui.Row(8);
                if (f.Kind != JobKind.Transcribe && LLMException.IsSetupProblemKind(Detail.LatestJob?.ErrorKind) && host.Settings.SummarizerProblem is { } problem)
                {
                    // 設定問題（沒登入、key 錯誤…）而且還沒修好（R46.2、M§34.4）：給修的按鈕，不放「重試」（重試也一樣會失敗）
                    actions.Children.Add(Ui.Button(problem.ActionTitle, () =>
                    {
                        if (problem.OffersLogin) CliLogin.Open(host, problem.Provider); else App.Current.ShowSettings(problem.SettingsPage);
                    }));
                }
                else
                {
                    // 登入問題（3.1.2）：先引導重新登入，登入完再按重試
                    if (f.Kind != JobKind.Transcribe && LLMException.NeedsLogin(Detail.LatestJob?.ErrorKind, host.Settings.Provider))
                    {
                        // 桌面版附的 codex：打開那個 app 登入（R55.3）
                        var app = host.Settings.Provider == LLMProvider.Codex ? DesktopApps.CodexAppName() : null;
                        actions.Children.Add(Ui.Button(app is not null ? L.F("打開 %@ 登入", app) : L.F("重新登入 %@", host.Settings.Provider.ShortLabel()),
                            () => CliLogin.Open(host, host.Settings.Provider)));
                    }
                    // 雲端的整理次數用完（R136.7）
                    if (f.Kind != JobKind.Transcribe && Detail.LatestJob?.ErrorKind == "LLMError.quota")
                        actions.Children.Add(Ui.Button(L.T("升級方案…"), () => AccountSignIn.OpenPricing(host)));
                    // 比雲端方案的單場上限長（R136.7）：改在這台電腦轉，或升級後重試
                    if (f.Kind == JobKind.Transcribe && Detail.LatestJob?.ErrorKind == ServerTranscriber.TooLongException.Kind)
                    {
                        actions.Children.Add(Ui.Button(L.T("改在這台電腦轉錄"), () => _ = window.RequestRetry(id, host.Controller.RetryLocally)));
                        actions.Children.Add(Ui.Button(L.T("升級方案…"), () => AccountSignIn.OpenPricing(host)));
                    }
                    // 字和按下去做的事一起決定：畫好之後才在「我的筆記」打了字，寫著「開始轉錄」的還是要轉錄（R174.1）
                    var transcribes = host.Controller.RetryTranscribes(Detail);
                    actions.Children.Add(Ui.Button(transcribes ? L.T("開始轉錄") : L.T("重試"),
                        () => _ = transcribes ? window.RequestRetranscribe(id) : window.RequestRetry(id, host.Controller.Retry)));
                }
                var message = Ui.Text(f.Kind == JobKind.Transcribe ? L.F("轉錄失敗：%@", L.Ui(f.Error)) : L.F("整理失敗：%@", L.Ui(f.Error)), 13, maxLines: 3, select: true);
                return StatusRow(Ui.Split(new SymbolIcon(Symbol.Important) { Foreground = Ui.Danger, VerticalAlignment = VerticalAlignment.Top }, message, 8), actions,
                    new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(30, 0xC0, 0x39, 0x2B)), lines: 3);
            case MeetingStatus.Cancelled:
                var cancelledDownload = Detail.LatestJob?.Kind == JobKind.Download;
                return StatusRow(Ui.Text(cancelledDownload ? L.T("已取消下載") : L.T("已取消轉錄"), 13),
                    Ui.Button(cancelledDownload ? L.T("重新下載") : L.T("重新轉錄"), () => _ = window.RequestRetry(id, host.Controller.Retry)), warm);
        }
        foreach (var lane in Enum.GetValues<JobLane>())
        {
            if (host.Runner.Running(lane) is not { } helper || helper.Job.MeetingId != id) continue;
            if (helper.Job.Kind is not (JobKind.Correct or JobKind.NameSpeakers or JobKind.Rediarize)) continue;
            var provider = helper.Provider?.ShortLabel() ?? "";
            var text = helper.Job.Kind switch
            {
                JobKind.Correct => L.F("正在用 %@ 檢查可能聽錯的字…", provider),
                JobKind.Rediarize => L.T("正在重新辨識說話者…"),
                _ => L.F("正在用 %@ 猜說話者的名字…", provider),
            };
            return Banner(Ui.Row(10, new ProgressRing { IsActive = true, Width = 16, Height = 16 }, Ui.Text(text, 13, color: Ui.Secondary)), Cancel(), Ui.Subtle);
        }
        // 做完的結果留在同一個位置（GitHub #67，同 Mac），按「知道了」收起
        if (window.State.HelperResult is { } result && result.MeetingId == id)
            return Banner(Ui.Split(new SymbolIcon(Symbol.Accept) { Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Top }, Ui.Text(result.Text, 13, color: Ui.Secondary, maxLines: 3), 10),
                Ui.Button(L.T("知道了"), () => { window.State.HelperResult = null; UpdateStatus(); }), Ui.Subtle);
        return null;
    }

    // MARK: 轉得慢時推薦用拾音雲端轉錄（R176、M§148、W§11.95）

    /// <summary>這一行的樣子變了才重畫狀態列</summary>
    string CloudSpeedKey(long id)
    {
        var row = host.CloudSpeed.For(id);
        return row == CloudSpeed.Row.None ? "" : $"speed:{row}|{host.CloudSpeed.Current?.Text}|{AccountSignIn.Busy}";
    }

    /// <summary>轉錄中那一條的第二行：推薦、在瀏覽器登入中、改不過去的原因；沒有要說的是 null</summary>
    FrameworkElement? CloudSpeedRow(long id)
    {
        static TextBlock Line(string text) => Ui.Text(text, 13, color: Ui.Secondary);
        static BannerPanel Row(FrameworkElement left, FrameworkElement right)
        {
            left.VerticalAlignment = right.VerticalAlignment = VerticalAlignment.Center;
            return new BannerPanel(left, right, 12, 2);
        }
        switch (host.CloudSpeed.For(id))
        {
            case CloudSpeed.Row.Offer:
                host.Usage.CloudSpeedShown();   // R176.10：一天只記一次
                var use = Ui.Button(L.T("用拾音雲端轉錄…"), () => _ = ConfirmCloudSpeed(id));
                use.IsEnabled = AccountSignIn.Busy is null;
                return Row(Line(L.T("這台電腦轉得比較慢，拾音雲端通常幾分鐘就好。")),
                    // 別的地方的「不用」是這次不用（Not Now），這裡是之後都不再出現
                    Ui.Row(8, use, Ui.Button(MeetingLanguages.Ui("不用", "No Thanks"), () => { host.CloudSpeed.Dismiss(); UpdateStatus(); })));
            case CloudSpeed.Row.SigningIn:
                var ring = new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
                // 登入完、問方案還剩多少的那一兩秒沒有東西可以取消
                if (AccountSignIn.Busy is null) return Ui.Split(ring, Line(L.T("正在確認方案的用量…")), 8, GridLength.Auto);
                return Row(Ui.Split(ring, Line(L.T("在瀏覽器登入中…這台電腦會先接著轉。")), 8, GridLength.Auto),
                    // 上面一行的「取消」是取消轉錄，這裡寫清楚只取消登入
                    Ui.Button(L.T("取消登入"), () => AccountSignIn.Cancel(host)));
            case CloudSpeed.Row.Problem when host.CloudSpeed.Current is { } problem:
                return Row(Line(problem.Text), Ui.Row(8,
                    problem.Upgrade ? Ui.Button(L.T("升級方案…"), () => AccountSignIn.OpenPricing(host)) : null,
                    problem.Devices && AccountSignIn.DevicesPage(AccountSignIn.Target.Cloud) is { } page
                        ? Ui.Button(L.T("管理已登入的電腦…"), () => _ = Windows.System.Launcher.LaunchUriAsync(page)) : null,
                    Ui.Button(L.T("知道了"), () => { host.CloudSpeed.Acknowledge(id); UpdateStatus(); })));
            default: return null;
        }
    }

    /// <summary>
    /// 「用拾音雲端轉錄…」的確認（R176.3）：字少；確認之前什麼都不送。勾了「之後的會議也用」的，等雲端真的收了這場才改設定。
    /// 確認之後這台電腦照樣在轉，登入、方案都過了才換過去（R176.4）；控制通道的 cloudspeed 也用這個
    /// </summary>
    public async Task ConfirmCloudSpeed(long meetingId)
    {
        if (host.CloudSpeed.For(meetingId) != CloudSpeed.Row.Offer || AccountSignIn.Busy is not null || host.Runner.ShownJob(meetingId)?.AudioSeconds is not double seconds) return;
        host.Usage.CloudSpeed(UsageStats.CloudSpeedStep.Tapped);
        bool SignedIn() => host.Enterprise.IsCloud && host.Enterprise.IsSignedIn;
        var signedIn = SignedIn();
        var left = host.CloudSpeed.Room()?.MinutesLeft;
        var plan = signedIn
            ? left is long minutes ? L.F("會用掉方案的 %lld 分鐘，這個月還剩 %lld 分鐘。", CloudSpeedOffer.Minutes(seconds), minutes) : null
            : left is long free ? L.F("免費註冊，每個月有 %lld 分鐘。接下來會在瀏覽器登入。", free) : L.T("接下來會在瀏覽器登入，沒有帳號可以免費註冊。");
        var confirmed = await Dialogs.ConfirmCloudSpeed(window, plan, signedIn);
        if (confirmed is not bool always) return;
        host.Usage.CloudSpeed(UsageStats.CloudSpeedStep.Confirmed);
        // 看確認視窗的時候這台電腦剛好轉完、被取消了：用轉好的，不要再開瀏覽器叫人登入
        if (host.Runner.ShownJob(meetingId) is not { Here: true }) { UpdateStatus(); return; }
        try
        {
            // 看確認視窗的時候登入狀態可能變了：照現在的
            if (SignedIn())
            {
                var switching = host.CloudSpeed.Use(meetingId, always);
                UpdateStatus();
                await switching;
            }
            else AccountSignIn.StartCloudSpeed(host, meetingId, always);
        }
        catch (Exception e) { Log.Error($"cloud speed: switch failed: {e.GetType().Name}"); }   // 沒有人等這個 Task
        UpdateStatus();
    }

    /// <summary>在等企業伺服器、在伺服器上排隊時的說明（不顯示百分比、剩餘時間，M§36.3）；都不是是 null</summary>
    static string? ServerText(RunningJob? running) => running?.Server switch
    {
        { Waiting: true } s => s.Text,
        { Queued: true } => L.F("%@中", running!.Stage) + NoteSuffix(running),
        _ => null,
    };

    /// <summary>企業伺服器的說明（排隊第幾）接在百分比後面</summary>
    static string NoteSuffix(RunningJob? running) => running?.Server is { Text.Length: > 0, Waiting: false } s ? L.F("，%@", s.Text) : "";

    static string TranscribingText(double? progress, string stage, TimeSpan? remaining)
    {
        if (progress is not double p) return stage.Length == 0 ? L.T("準備轉錄…") : stage + "…";
        var text = L.F("%@中 %lld%%", stage.Length == 0 ? L.T("轉錄") : stage, (long)(p * 100));
        if (remaining is { TotalSeconds: > 0 } r)
            text += r.TotalSeconds < 60 ? L.T("，快好了") : L.F("，約剩 %lld 分鐘", (long)Math.Ceiling(r.TotalMinutes));
        return text;
    }

    /// <summary>AI 猜到的說話者名字（M§21.5、R19.2）：按「套用」才改名</summary>
    UIElement SuggestionsBanner()
    {
        var id = Detail.Meeting.Id!.Value;
        var suggestions = Detail.SpeakerSuggestions.OrderBy(p => p.Key).ToList();
        var view = new Button { Content = L.T("查看") };
        var panel = Ui.Column(12, Ui.Text(L.T("猜到的說話者名字"), 15, bold: true));
        foreach (var (idx, s) in suggestions)
        {
            var row = Ui.Bar(Ui.Row(8, Ui.Text(Detail.Speakers.GetValueOrDefault(idx) ?? "", 14, color: Ui.Speaker(idx)), new SymbolIcon(Symbol.Forward), Ui.Text(s.Name, 14, bold: true)),
                null, Ui.Row(8, Ui.Link(L.T("忽略"), () => host.Controller.DismissSpeakerSuggestion(id, idx)), Ui.Link(L.T("套用"), () => host.Controller.ApplySpeakerSuggestion(id, idx))));
            panel.Children.Add(Ui.Column(4, row, Ui.Row(6, Ui.Time(s.Time, Seek), Ui.Caption(s.Reason))));
        }
        panel.Children.Add(Ui.Bar(Ui.Caption(L.T("套用後，逐字稿和會議紀錄都會換成名字。")), null,
            Ui.Button(L.T("全部套用"), () => host.Controller.ApplyAllSpeakerSuggestions(id), accent: true)));
        panel.Width = 420;
        view.Flyout = new Flyout { Content = panel };
        return Banner(Ui.Text(L.F("猜到 %lld 位說話者的名字", suggestions.Count), 13), view,
            new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(20, 0x2D, 0x6A, 0x5D)));
    }

    void Seek(double seconds) => host.Player.Seek(seconds);

    /// <summary>「匯出」（R60.1、M§38.6）：按下打開匯出對話框（同 Ctrl+E），箭頭是複製會議紀錄的三種格式</summary>
    FrameworkElement ExportMenu()
    {
        var id = Detail.Meeting.Id!.Value;
        var menu = new MenuFlyout();
        menu.Items.Add(Ui.Item(L.T("複製會議紀錄：保留格式（貼到 Word、Notion、郵件）"), () => CopyNotes(id, "rich")));
        menu.Items.Add(Ui.Item(L.T("複製會議紀錄：Markdown"), () => CopyNotes(id, "markdown")));
        menu.Items.Add(Ui.Item(L.T("複製會議紀錄：純文字（貼到 Slack、訊息）"), () => CopyNotes(id, "plain")));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.Item(L.T("複製心智圖（圖片）"), () => _ = CopyMindMap(id)));
        // 透明底、灰字灰圖示（M§102.1、R128.1），照舊圖示加文字和右邊的箭頭（R60.1）
        var button = Ui.QuietSplit(Ui.IgnoreStrayKeyUp(new SplitButton { Content = Ui.Row(6, new SymbolIcon(Symbol.Share), Ui.Text(L.T("匯出"), wrap: false)), Flyout = menu }));
        button.Click += (_, _) => _ = Dialogs.Export(window, id);
        // 內容是圖示加文字時，無障礙名稱不會自動帶出來
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, L.T("匯出"));
        ToolTipService.SetToolTip(button, L.T("匯出會議紀錄、逐字稿或錄音（Ctrl+E）；箭頭可以直接複製會議紀錄"));
        return button;
    }

    /// <summary>「更多」選單（同 Mac 的 MoreMenu）：按下時由 AppController 檢查目前的會議，不能做就說明原因。
    /// 三項（R44.4、R60.2，M§33.2）：重新處理的四個動作收成子選單、移到資料夾、移到垃圾桶；匯出、複製會議紀錄在旁邊的「匯出」</summary>
    FrameworkElement MoreMenu()
    {
        var id = Detail.Meeting.Id!.Value;
        var c = host.Controller;
        var menu = new MenuFlyout();
        void Fill()
        {
            menu.Items.Clear();
            var redo = Ui.Sub(L.T("重新處理"),
                Ui.Item(L.T("重新整理會議紀錄"), () => c.Resummarize(id), icon: Symbol.Refresh),
                Ui.Item(L.T("檢查可能聽錯的字"), () =>
                {
                    // 再檢查一次時先收起上次的結果；記下是手動按的（GitHub #67）
                    if (window.State.HelperResult?.MeetingId == id) window.State.HelperResult = null;
                    window.State.ManualChecks.Add(id);
                    c.CheckTranscript(id);
                }, icon: Symbol.Find),
                Ui.Item(L.T("再找不確定的地方"), () => c.FindMoreReview(id), glyph: "\uE9CE"),
                Ui.Item(L.T("重新轉錄（含說話者辨識）…"), () => _ = window.RequestRetranscribe(id), icon: Symbol.Microphone),
                Ui.Item(L.T("重新辨識說話者…"), () => { if (c.RequestRediarize(id)) _ = Dialogs.Rediarize(window, id); }, icon: Symbol.People));
            redo.Icon = new SymbolIcon(Symbol.Sync);
            menu.Items.Add(redo);
            // 編輯會議（R107.1）、編輯過的會議多「還原成編輯前的樣子…」（R107.8）。Windows 的選單每次打開時重建，沒編輯過的不列「還原」
            foreach (var item in window.EditMenuItems(id)) menu.Items.Add(item);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(window.FolderMenu(id, Detail.Meeting.FolderId));
            menu.Items.Add(Ui.DangerItem(L.T("移到垃圾桶"), () => host.Controller.MoveToTrash(id)));
        }
        Fill();
        menu.Opening += (_, _) => Ui.Guard(Fill);
        var button = Ui.Borderless(new DropDownButton { Content = Ui.Row(6, new SymbolIcon(Symbol.More), Ui.Text(L.T("更多"), wrap: false)), Flyout = menu }, Ui.Secondary);
        // 內容是圖示加文字時，無障礙名稱不會自動帶出來（螢幕閱讀器、UI Automation 都讀不到）
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, L.T("更多"));
        ToolTipService.SetToolTip(button, L.T("更多動作"));
        return button;
    }

    /// <summary>複製心智圖（M§42.4）：PNG 放進剪貼簿</summary>
    public async Task CopyMindMap(long id)
    {
        try
        {
            var b = host.Controller.Bundle(id);
            if (AppController.MindMapLayout(b, host.Settings) is not { } layout)
            {
                window.ShowNotice(L.T("還沒有會議紀錄可以畫成心智圖"));
                return;
            }
            await Copy.Image(await MindMapImage.Png(layout, b.Meeting.MeetingLanguage));
            window.ShowNotice(L.T("已複製心智圖"));
        }
        catch (Exception e) when (e is AppController.ExportException or IOException or System.Runtime.InteropServices.COMException)
        {
            window.ShowError(e.Message);
        }
    }

    void CopyNotes(long id, string style)
    {
        var b = host.Controller.Bundle(id);
        if (b.Notes is null)
        {
            window.ShowNotice(L.T("還沒有會議紀錄可以複製"));
            return;
        }
        switch (style)
        {
            // 中文會議用簡體時整份轉成簡體（M§47.2）
            case "plain": Copy.Text(ExportScript.Text(host.Settings, b, IO.NotesExporter.Plain(b))); break;
            case "markdown": Copy.Text(ExportScript.Text(host.Settings, b, IO.NotesExporter.Markdown(b))); break;
            default:
                Copy.Rich(ExportScript.Text(host.Settings, b, IO.NotesExporter.Plain(b)), ExportScript.Html(host.Settings, b, IO.NotesExporter.Html(b, IO.ExportFonts.Windows)));
                break;
        }
        window.ShowNotice(L.T("已複製會議紀錄"));
    }
}

/// <summary>
/// 錄音中的畫面（同 Mac 的 RecordingPanel）：狀態、計時、音量條、暫停、標記重點、停止；語言切換、收音提醒；
/// 即時逐字稿和右欄的「我的筆記｜提問」（M§129.1）
/// </summary>
public sealed class RecordingPanel
{
    readonly AppHost host;
    readonly MainWindow window;
    public Grid Root { get; } = new();
    readonly TextBlock state = Ui.Text("", 18, wrap: false);
    readonly TextBlock clock = Ui.Text("", 18, color: null, wrap: false);
    readonly Ellipse dot = new() { Width = 10, Height = 10 };
    readonly LevelMeter mic = new(), system = new();
    readonly FitRow meters = new() { Spacing = 14 };
    /// <summary>正在收音的麥克風（R58.2）：點了從清單換一支，錄音不中斷</summary>
    readonly DropDownButton micName = new() { MaxWidth = 180, Padding = new Thickness(8, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock micNameText = Ui.Text("", 13, wrap: false);
    /// <summary>定時停止（R110、M§84）：計時旁邊，沒設定時寫「定時停止」，設定了寫「15:30 停止」</summary>
    readonly DropDownButton stopTimer = new() { Padding = new Thickness(8, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock stopTimerText = Ui.Text("", 13, wrap: false);
    string? stopTimerTip;
    /// <summary>
    /// 定時停止的倒數（R110.3）：提示列的那一條一開始就建好、只換字（每秒自己換秒數）。
    /// 其他提示每次更新都重建，按鈕按到一半被換掉會按不到（同錄音島的倒數）
    /// </summary>
    readonly Border countdownRow;
    readonly TextBlock countdownText = Ui.Text("", 13);
    readonly DispatcherTimer countdownTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    // 音量條各自一列，一開始就建好，之後只切換顯示：每次更新都重建 Row 的話，音量條還在舊的 Row 裡，
    // 再放進新的 Row 會丟出「已經是別的元件的子元件」（0x800F1000，2026-10-21 在虛擬機錄音時當掉）
    readonly StackPanel micRow, systemRow;
    /// <summary>單獨暫停麥克風（R116、M§90）：麥克風＋電腦聲音時麥克風圖示是按鈕；暫停時圖示有斜線、音量條換成「麥克風已暫停」</summary>
    readonly Button micToggle = new()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(4, 2, 4, 2),
        VerticalAlignment = VerticalAlignment.Center,
    };
    readonly FontIcon micGlyph = new() { Glyph = MicrophoneMenu.MicGlyph, FontSize = 16 };
    readonly TextBlock micPausedText = Ui.Text(L.T("麥克風已暫停"), 13, color: Ui.Secondary, wrap: false);
    readonly Button pause = new();
    readonly TextBlock warning = Ui.Text("", 12, maxLines: 2);
    readonly StackPanel hints = new();
    /// <summary>提示列現在顯示的是什麼（BuildHints）</summary>
    string? hintsSignature;
    readonly StackPanel lines = new() { Spacing = 8, Padding = new Thickness(20) };
    readonly TextBlock volatileText = Ui.Text("", 14);
    readonly TextBlock volatileMark = Ui.Text("…", 13, color: Ui.Secondary, wrap: false);
    // 正在講的那句：「…」放在時間那欄，文字跟定稿的句子對齊（同 Mac）
    readonly Grid volatileRow;
    readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly Border latest;
    readonly TextBox userNotes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    readonly UserNotesBox notesBox;
    /// <summary>右欄的分頁「我的筆記｜提問」（M§129.1，同 Mac 的 RecordingSideTabs）：選哪一個跟著這場錄音，下一場回到我的筆記</summary>
    readonly SelectorBar pane = new() { Margin = new Thickness(-8, -4, 0, 0) };
    readonly SelectorBarItem notesItem = new() { Text = L.T("我的筆記") }, askItem = new() { Text = L.T("提問") };
    readonly Grid notesContent = new() { RowSpacing = 8 };
    readonly TextBlock notesHint = Ui.Caption(L.T("每換一行會自動加上當下的錄音時間；整理時會優先納入這些內容。"));
    readonly Grid body;
    /// <summary>右欄（R154.7）：寬度跟著設定，左邊緣的分隔線可以拖、雙擊切換；分頁那一列右邊的「加寬右欄／還原寬度」同雙擊</summary>
    readonly Grid notesPanel = new() { Padding = new Thickness(16), RowSpacing = 8 };
    readonly Border sideLine = new() { Width = 1, HorizontalAlignment = HorizontalAlignment.Left };
    readonly ColumnResizeHandle sideHandle = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-2, 0, 0, 0) };
    readonly FontIcon widenGlyph = new() { FontSize = 13 };
    readonly Button widen = new() { VerticalAlignment = VerticalAlignment.Center };
    /// <summary>拖的期間的寬度（放開才存）；按著分隔線、移動超過 4 才算拖（同 Mac 的 3 點；只是點一下不改存的寬度）；開始拖時的位置和寬度</summary>
    double? dragWidth;
    bool sidePressed, sideMoved;
    double dragStartX, dragStartWidth;
    /// <summary>錄音中提問（M§129）</summary>
    public LiveAskPanel Ask { get; }
    bool switchingPane;
    /// <summary>右欄目前的分頁（DEBUG 的 state 的 sideTab，同 Mac 的 RecordingSideTab）：notes、ask</summary>
    public string SideTab => askItem.IsSelected ? "ask" : "notes";

    /// <summary>「我的筆記」還沒存的字（打完 0.8 秒才存）</summary>
    public void SaveNotes() => notesBox.Save();
    /// <summary>即時逐字稿有沒有跟著最新（DEBUG 的 state）</summary>
    public bool FollowLatest => follow.Following;
    /// <summary>點了回答的出處，最後一次捲到的那一句的開始秒數（DEBUG 的 state 的 liveJump，同 Mac）；沒有是 -1</summary>
    public double LiveJump { get; private set; } = -1;
    /// <summary>點了出處亮著的那一句（3 秒，同 Mac 的 liveHighlight）</summary>
    Grid? highlighted;
    readonly DispatcherTimer highlightTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    /// <summary>即時逐字稿的句子是用哪一個主題建的（Ui.ThemeKey）</summary>
    string? linesTheme;
    int shownLines;
    readonly LiveFollow follow = new();
    long? meetingId;
    // 標記重點的那一句後面的星號（同 Mac：每個標記落在它之前最後一句），跟已經出現的句子一一對應
    readonly List<FontIcon> stars = [];
    List<double> bookmarkTimes = [];
    /// <summary>已經出現的句子那一列（跟 stars 一一對應）：麥克風暫停那一列插在哪一句前面</summary>
    readonly List<FrameworkElement> lineRows = [];
    /// <summary>麥克風暫停的那幾列（R116.7、M§90.2）：每次更新拿掉再照時間插回去；時段沒變就用同一個元件</summary>
    readonly Dictionary<MicPause, FrameworkElement> pauseRows = [];

    public RecordingPanel(AppHost host, MainWindow window, LiveAsk liveAsk)
    {
        this.host = host;
        this.window = window;
        notesBox = new UserNotesBox(window.State, userNotes, () => host.Recorder.Elapsed);
        Ask = new LiveAskPanel(host, window, liveAsk, notesBox.Save, Jump);
        highlightTimer.Tick += (_, _) => Ui.Guard(() => { highlightTimer.Stop(); Highlight(null); });
        volatileMark.TextAlignment = TextAlignment.Right;
        volatileRow = Ui.Split(volatileMark, volatileText, 12);
        ApplyScale();
        micToggle.Content = micGlyph;
        micToggle.Click += (_, _) => host.Recorder.SetMicPaused(!host.Recorder.MicPaused);
        micPausedText.VerticalAlignment = VerticalAlignment.Center;
        micRow = Ui.Row(4, micToggle, mic.Root, micPausedText);
        systemRow = Ui.Row(4, new SymbolIcon(Symbol.Volume), system.Root);
        micName.Content = micNameText;
        ToolTipService.SetToolTip(micName, L.T("正在用這支麥克風收音，點一下可以換"));
        var micMenu = new MenuFlyout();
        // 打開時才列：接上、拔掉耳機後就是當下的清單；勾選的是正在收音的那支
        micMenu.Opening += (_, _) => Ui.Guard(() =>
        {
            micMenu.Items.Clear();
            var r = host.Recorder;
            if (r.CanPauseMic)
            {
                micMenu.Items.Add(Ui.Item(r.MicPaused ? L.T("繼續錄麥克風") : L.T("暫停麥克風（只錄電腦聲音）"), () => r.SetMicPaused(!r.MicPaused)));
                micMenu.Items.Add(new MenuFlyoutSeparator());
            }
            foreach (var item in MicrophoneMenu.Items(host, id => r.MicDevice?.Id == id, id =>
            {
                r.SwitchMicrophone(id);
                window.ShowNotice(L.F("已改用 %@，之後的錄音也用這支", r.MicDevice?.Name ?? MicrophoneMenu.Name(host, id)));
            })) micMenu.Items.Add(item);
        });
        micName.Flyout = micMenu;
        countdownRow = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(30, 0xB9, 0x7F, 0x06)), Padding = new Thickness(16, 8, 16, 8),
            Child = Ui.Bar(null, countdownText, Ui.Row(8,
                Ui.Button(L.T("繼續錄"), () => host.Recorder.SetStopTimer(null), tooltip: L.T("取消定時停止，照常錄下去")),
                Ui.Button(L.T("停止並轉錄"), host.Recorder.Stop))),
        };
        countdownTimer.Tick += (_, _) => Ui.Guard(UpdateCountdown);
        stopTimer.Content = Ui.Row(6, new FontIcon { Glyph = "\uE916", FontSize = 14 }, stopTimerText);
        var stopTimerMenu = new MenuFlyout();
        // 打開時才列：設定了時多了最上面幾點停、最下面取消
        stopTimerMenu.Opening += (_, _) => Ui.Guard(() =>
        {
            stopTimerMenu.Items.Clear();
            foreach (var item in StopTimerMenu.Items(host, () => _ = Dialogs.PickStopTime(window))) stopTimerMenu.Items.Add(item);
        });
        stopTimer.Flyout = stopTimerMenu;
        meters.Children.Add(micRow);
        meters.Children.Add(micName);
        meters.Children.Add(systemRow);
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            Root.RowDefinitions.Add(new RowDefinition { Height = h });
        pause.Click += (_, _) => { if (host.Recorder.IsPaused) host.Recorder.Resume(); else host.Recorder.Pause(); };
        var bookmark = Ui.Button(L.T("標記重點"), () =>
        {
            if (host.Controller.BookmarkRecording()) window.ShowNotice(L.F("已標記 %@ 為重點", TimeFormat.String(host.Recorder.Elapsed)));
        }, tooltip: L.T("標記這個時間點（Ctrl+B），整理時會被當成重點"));
        var stop = Ui.Button(L.T("停止並轉錄"), () => host.Recorder.Stop(), accent: true, tooltip: L.T("停止錄音，開始正式轉錄"));
        // 音量條放中間那欄：視窗不夠寬時截掉音量條，按鈕一直看得到（英文的「Stop & Transcribe」比較寬，原本會被擠出視窗，2026-10-22 介面巡檢）
        meters.HorizontalAlignment = HorizontalAlignment.Left;
        meters.VerticalAlignment = VerticalAlignment.Center;
        var controls = Ui.Bar(Ui.Row(8, dot, state, clock, stopTimer), meters, Ui.Row(10, pause, bookmark, stop), 14);
        var head = Ui.Column(4, controls, warning);
        head.Padding = new Thickness(20, 12, 20, 8);
        Grid.SetRow(head, 0);
        Root.Children.Add(head);
        Grid.SetRow(hints, 1);
        Root.Children.Add(hints);

        // 即時逐字稿：往回捲時不拉回最新，「回到最新」（R2）
        latest = Ui.Floating(Ui.Button(L.T("回到最新"), () => { follow.Resume(); scroll.ChangeView(null, scroll.ScrollableHeight, null); ShowLatest(); }));
        scroll.Content = lines;
        // 還在捲（IsIntermediate）就算，不等捲完（W§11.98）
        scroll.ViewChanged += (_, _) => { follow.Moved(scroll.VerticalOffset, scroll.ExtentHeight, scroll.ViewportHeight); ShowLatest(); };
        scroll.AddHandler(UIElement.PointerWheelChangedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(scroll).Properties.MouseWheelDelta > 0) follow.Touched(Environment.TickCount64);
        }), true);
        scroll.DirectManipulationStarted += (_, _) => follow.Touched(Environment.TickCount64);
        var live = new Grid { Children = { scroll, latest } };
        // 右欄：「我的筆記｜提問」兩個安靜的分頁（同會議頁的分頁，M§102.1），切換只換右欄的內容；字同原本的「我的筆記」標題
        foreach (var item in new[] { notesItem, askItem })
        {
            item.FontFamily = Ui.TitleFont(MeetingLanguage.Zh);
            item.FontSize = 16;
            pane.Items.Add(item);
        }
        pane.SelectedItem = notesItem;
        pane.SelectionChanged += (_, _) => { if (!switchingPane) Ui.Guard(() => SetPane(askItem.IsSelected)); };
        Ui.QuietTabs(pane);
        notesContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        notesContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        notesContent.Children.Add(notesHint);
        Grid.SetRow(userNotes, 1);
        notesContent.Children.Add(userNotes);
        Ask.Root.Visibility = Visibility.Collapsed;
        var paneContent = new Grid { Children = { notesContent, Ask.Root } };
        notesPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        notesPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // 分頁那一列的右邊：提問那頁的「⋯」（清除問答紀錄）、加寬右欄（R154.7）
        widen.Content = widenGlyph;
        widen.Click += (_, _) => ToggleSideWidth();
        notesPanel.Children.Add(Ui.Bar(pane, null, Ui.Row(2, Ask.More, widen), 0));
        Grid.SetRow(paneContent, 1);
        notesPanel.Children.Add(paneContent);
        body = new Grid { BorderThickness = new Thickness(0, 1, 0, 0) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.Children.Add(live);
        Grid.SetColumn(notesPanel, 1);
        body.Children.Add(notesPanel);
        // 右欄左邊的分隔線（1 的線）和疊在上面 8 寬的拖曳區（往左多 2，不擋到即時逐字稿的捲軸）
        Grid.SetColumn(sideLine, 1);
        body.Children.Add(sideLine);
        Grid.SetColumn(sideHandle, 1);
        body.Children.Add(sideHandle);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sideHandle, L.T("右欄寬度"));
        sideHandle.PointerPressed += (_, e) => Ui.Guard(() =>
        {
            if (!e.GetCurrentPoint(sideHandle).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            var at = e.GetCurrentPoint(body).Position;
            // 雙擊切換一般、寬（DoubleTapped 在搶了指標之後不會來，自己判斷）
            if (sideHandle.IsSecondPress(at))
            {
                ToggleSideWidth();
                return;
            }
            sideHandle.CapturePointer(e.Pointer);
            dragStartX = at.X;
            dragStartWidth = notesPanel.Width;
            sidePressed = true;
            sideMoved = false;
        });
        sideHandle.PointerMoved += (_, e) => Ui.Guard(() =>
        {
            if (!sidePressed) return;
            // 萬一沒收到放開（按鍵已經放了）：當成放開
            if (!e.Pointer.IsInContact)
            {
                EndSideDrag();
                return;
            }
            // 右欄在右邊：往左拖是變寬
            var moved = e.GetCurrentPoint(body).Position.X - dragStartX;
            if (!sideMoved && Math.Abs(moved) <= 4) return;
            sideMoved = true;
            sideHandle.ForgetPress();
            dragWidth = RecordingSideWidth.Clamped(dragStartWidth - moved, body.ActualWidth);
            ApplySideWidth();
        });
        sideHandle.PointerReleased += (_, _) => Ui.Guard(EndSideDrag);
        sideHandle.PointerCaptureLost += (_, _) => Ui.Guard(EndSideDrag);
        body.SizeChanged += (_, _) => Ui.Guard(ApplySideWidth);
        ApplySideWidth();
        Grid.SetRow(body, 2);
        Root.Children.Add(body);
        mic.Read = () => host.Recorder.MicLevel;
        system.Read = () => host.Recorder.SystemLevel;
    }

    public void Show(MeetingDetail detail)
    {
        if (meetingId != detail.Meeting.Id)
        {
            meetingId = detail.Meeting.Id;
            lines.Children.Clear();
            stars.Clear();
            lineRows.Clear();
            pauseRows.Clear();
            highlighted = null;
            LiveJump = -1;
            shownLines = 0;
            follow.Resume();
            ShowLatest();
            notesBox.Load(detail.Meeting.Id!.Value, detail.Meeting.UserNotes);
            volatileText.Language = Ui.ContentLanguage(detail.Meeting.MeetingLanguage);
            // 下一場錄音回到「我的筆記」（M§129.1）
            SetPane(false);
            Ask.Load(detail.Meeting.Id!.Value);
        }
        // 換了深淺色、對比主題時跟著換（同會議頁的分頁）；主視窗重讀時設定可能改了，提問那頁重新看能不能問
        Ui.QuietTabs(pane);
        // 已經出現的句子是建的時候給的顏色（時間點的灰字）：錄音中換了主題就重建，不然淺色換深色後時間點看不見（2026-12-05 虛擬機）
        if (linesTheme != Ui.ThemeKey)
        {
            if (linesTheme is not null) Rescale();
            Restyle();
            // 提問那頁收著（右欄在我的筆記）時也一起換，不等切回去（design-windows §11.90）
            Ask.Restyle();
            linesTheme = Ui.ThemeKey;
        }
        if (askItem.IsSelected) Ask.Refresh();
        bookmarkTimes = [.. detail.Bookmarks.Select(b => b.Time)];
        Update();
    }

    /// <summary>
    /// 這個面板建一次、一直留著，字的顏色是建的時候給的那一份：開始錄音、換了深淺色時重新給
    ///（2026-12-22 虛擬機：淺色換成深色後，「每換一行會自動加上…」是深灰的字在黑底上）
    /// </summary>
    void Restyle()
    {
        micPausedText.Foreground = volatileMark.Foreground = notesHint.Foreground = Ui.Secondary;
        warning.Foreground = Ui.Signal;
        body.BorderBrush = Ui.Divider;
        sideLine.Background = Ui.Divider;
        Ui.Borderless(widen, Ui.Secondary);
        widen.Padding = new Thickness(5, 4, 5, 4);
        widen.MinWidth = 0;
    }

    /// <summary>右欄現在的寬度（DEBUG 的 state）、左右兩欄加起來的寬度</summary>
    public double SideWidth => notesPanel.Width;
    public double ColumnsWidth => body.ActualWidth;

    double StoredSideWidth => host.Settings.Double(AppSettings.RecordingSideWidthKey) ?? RecordingSideWidth.Standard;

    /// <summary>照存的寬度（拖的期間照游標）排右欄；視窗變窄時跟著變窄、不改存的值。按鈕的圖示、說明跟著寬或一般</summary>
    void ApplySideWidth()
    {
        var width = RecordingSideWidth.Clamped(dragWidth ?? StoredSideWidth, body.ActualWidth);
        if (notesPanel.Width != width) notesPanel.Width = width;
        var wide = RecordingSideWidth.IsWide(width);
        widenGlyph.Glyph = wide ? "\uE73F" : "\uE740";
        var name = wide ? L.T("還原寬度") : L.T("加寬右欄");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(widen, name);
        ToolTipService.SetToolTip(widen, wide ? L.T("還原寬度（也可以拖左邊的分隔線，或雙擊它）") : L.T("加寬右欄（也可以拖左邊的分隔線，或雙擊它）"));
        widen.IsEnabled = wide || RecordingSideWidth.CanWiden(body.ActualWidth);
    }

    /// <summary>
    /// 存右欄的寬度（DEBUG 的 recordingside 也用）。錄音畫面還沒排版、已經換掉（寬度量到 0）時只夾最窄：
    /// 不然會被夾成一般寬（例如拖到一半定時停止換掉了錄音畫面）
    /// </summary>
    public void SetSideWidth(double width)
    {
        var columns = body.ActualWidth;
        host.Settings.Set(AppSettings.RecordingSideWidthKey, columns > 0 ? RecordingSideWidth.Clamped(width, columns) : Math.Max(width, RecordingSideWidth.Minimum));
        ApplySideWidth();
    }

    /// <summary>雙擊分隔線、按「加寬右欄／還原寬度」：寬的回一般，不然變寬。放不寬時（按鈕是停用的）雙擊也不做事：不然會把存的寬度改成照窄視窗夾過的值</summary>
    public void ToggleSideWidth()
    {
        if (!RecordingSideWidth.IsWide(notesPanel.Width) && !RecordingSideWidth.CanWiden(body.ActualWidth)) return;
        SetSideWidth(RecordingSideWidth.Toggled(notesPanel.Width, body.ActualWidth));
    }

    /// <summary>放開、指標被拿走：拖過才存（只是點一下不改存的寬度：大螢幕存的寬度在筆電上照視窗夾，點一下不會把它改小）</summary>
    void EndSideDrag()
    {
        if (!sidePressed) return;
        sidePressed = false;
        var width = dragWidth;
        dragWidth = null;
        sideHandle.ReleasePointerCaptures();
        if (sideMoved && width is double moved) SetSideWidth(moved);
        else ApplySideWidth();
    }

    /// <summary>右欄切到「提問」或「我的筆記」（M§129.1）；左邊的即時逐字稿不動</summary>
    public void SetPane(bool ask)
    {
        switchingPane = true;
        pane.SelectedItem = ask ? askItem : notesItem;
        switchingPane = false;
        Ui.QuietTabs(pane);
        notesContent.Visibility = ask ? Visibility.Collapsed : Visibility.Visible;
        Ask.Root.Visibility = ask ? Visibility.Visible : Visibility.Collapsed;
        // 切到提問時筆記先存好（同 Mac：筆記的編輯器收起時存檔；提問帶的是存好的筆記）
        if (ask)
        {
            notesBox.Save();
            Ask.Shown();
        }
        else Ask.Hidden();
    }

    /// <summary>
    /// 點了錄音中回答的出處（M§129.1，同 Mac 的 jumpLive）：AskPrompt.LiveLineIndex 找到那一句，即時逐字稿停止跟著最新（同使用者往上捲，
    /// 「回到最新」照舊）、把那一句捲到中間，那一句亮 3 秒（琥珀色 18% 的底，往外多 4 不改排版；對比主題是一圈文字顏色的細框）
    /// </summary>
    public void Jump(string time)
    {
        if (TimeFormat.Seconds(time) is not double seconds) return;
        var all = host.Recorder.LiveLines;
        var index = AskPrompt.LiveLineIndex([.. all.Select(l => (l.Start, l.End))], seconds);
        // 錄音畫面不在主視窗上時（看著別場會議）不捲：那一句還沒排版，算不出位置
        if (index < 0 || index >= lineRows.Count || lineRows[index] is not Grid { IsLoaded: true } row) return;
        LiveJump = all[index].Start;
        Highlight(row);
        highlightTimer.Stop();
        highlightTimer.Start();
        follow.Stop();
        ShowLatest();
        var y = row.TransformToVisual(lines).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        scroll.ChangeView(null, Math.Max(0, y + row.ActualHeight / 2 - scroll.ViewportHeight / 2), null);
    }

    void Highlight(Grid? row)
    {
        if (highlighted is { } old)
            foreach (var property in new[] { Panel.BackgroundProperty, Grid.BorderBrushProperty, Grid.BorderThicknessProperty, Grid.PaddingProperty,
                                             FrameworkElement.MarginProperty, Grid.CornerRadiusProperty })
                old.ClearValue(property);
        highlighted = row;
        if (row is null) return;
        row.CornerRadius = new CornerRadius(6);
        row.Margin = new Thickness(-4);
        if (Ui.HighContrast)
        {
            row.BorderBrush = Ui.Primary;
            row.BorderThickness = new Thickness(1);
            row.Padding = new Thickness(3);
        }
        else
        {
            row.Background = Ui.Tint(Ui.Signal.Color, 0.18);
            row.Padding = new Thickness(4);
        }
    }

    public void Update()
    {
        var r = host.Recorder;
        dot.Fill = r.IsPaused ? Ui.Secondary : Ui.Danger;
        state.Text = r.IsPaused ? L.T("已暫停") : L.T("錄音中");
        clock.Text = TimeFormat.String(r.ElapsedSeconds);
        clock.Foreground = Ui.Secondary;
        pause.Content = r.IsPaused ? L.T("繼續") : L.T("暫停");
        ToolTipService.SetToolTip(pause, r.IsPaused ? L.T("繼續錄音（Ctrl+Shift+P）") : L.T("暫停錄音（Ctrl+Shift+P）"));
        micRow.Visibility = r.HasMic ? Visibility.Visible : Visibility.Collapsed;
        // 只錄麥克風時圖示不能按（用「暫停」）
        micToggle.IsHitTestVisible = micToggle.IsTabStop = r.CanPauseMic;
        micGlyph.Glyph = r.MicPaused ? MicrophoneMenu.MicOffGlyph : MicrophoneMenu.MicGlyph;
        ToolTipService.SetToolTip(micToggle, !r.CanPauseMic ? L.T("麥克風音量") : r.MicPaused ? L.T("繼續錄麥克風（Ctrl+Shift+M）")
            : L.T("暫停麥克風：只錄電腦聲音（Ctrl+Shift+M）。用喇叭開會時避免錄到回音，同一個房間的人說話也不會錄到"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(micToggle, !r.CanPauseMic ? L.T("麥克風音量") : r.MicPaused ? L.T("繼續錄麥克風") : L.T("暫停麥克風"));
        mic.Root.Visibility = r.MicPaused ? Visibility.Collapsed : Visibility.Visible;
        micPausedText.Visibility = r.MicPaused ? Visibility.Visible : Visibility.Collapsed;
        micName.Visibility = r.HasMic && r.MicDevice is not null ? Visibility.Visible : Visibility.Collapsed;
        var name = r.MicDevice?.Name ?? "";
        if (micNameText.Text != name)
        {
            micNameText.Text = name;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(micName, L.F("麥克風：%@", name));
        }
        systemRow.Visibility = r.HasSystem ? Visibility.Visible : Visibility.Collapsed;
        UpdateStopTimer(r);
        mic.Running = r.HasMic;
        system.Running = r.HasSystem;
        warning.Text = r.DeviceWarning
            // 錄不到電腦聲音的提示（R75.3）出現時不再講一次
            ?? (r.HasSystem && r.SystemSilent && r.Hint is not (Recorder.LevelHint.SystemElsewhere or Recorder.LevelHint.SystemMissing)
                ? L.T("超過 15 秒沒有收到電腦的聲音：請確認線上會議有聲音在播") : r.LiveStatus);
        warning.Visibility = warning.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        BuildHints(r);

        var all = r.LiveLines;
        // 提問那頁：有沒有定稿的句子變了才重新看能不能問（只看這一件事，不重建問答）
        if (askItem.IsSelected) Ask.LinesChanged(all.Count > 0);
        foreach (var row in pauseRows.Values) lines.Children.Remove(row);
        if (all.Count < shownLines) { lines.Children.Clear(); stars.Clear(); lineRows.Clear(); highlighted = null; shownLines = 0; }
        if (lines.Children.Count == 0 && all.Count == 0 && r.VolatileText.Length == 0)
            lines.Children.Add(Ui.Text(host.Settings.LiveTranscription ? L.T("開始說話後，逐字稿會即時出現在這裡。") : L.T("即時逐字稿已在設定中關閉，錄音結束後會正式轉錄。"), color: Ui.Secondary));
        else if (shownLines == 0 && lines.Children.Count > 0 && all.Count > 0) lines.Children.Clear();
        lines.Children.Remove(volatileRow);
        var language = window.State.Detail?.Meeting.MeetingLanguage ?? MeetingLanguage.Zh;
        for (; shownLines < all.Count; shownLines++)
        {
            var line = all[shownLines];
            var text = Ui.Text(line.Text, Ui.C(14), select: true);
            text.Language = Ui.ContentLanguage(language);
            var time = Ui.Text(TimeFormat.String(line.Start), Ui.C(13), color: Ui.Secondary, wrap: false);   // 時間點一律灰色（R127.4）
            time.Width = Ui.C(52);
            time.TextAlignment = TextAlignment.Right;
            // 星號跟文字在同一格：收起來時不佔寬度（左邊的間距只在出現時算），沒標記的句子照樣用滿整行（同 Mac）
            var star = new FontIcon { Glyph = "\uE735", FontSize = Ui.C(11), Foreground = Ui.Signal, VerticalAlignment = VerticalAlignment.Top,
                                      Margin = new Thickness(12, 4, 0, 0), Visibility = Visibility.Collapsed };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(star, L.T("標記重點"));
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(star, 1);
            body.Children.Add(text);
            body.Children.Add(star);
            stars.Add(star);
            var lineRow = Ui.Split(time, body, 12);
            lineRows.Add(lineRow);
            lines.Children.Add(lineRow);
        }
        PlacePauses(r.MicPauses, all);
        var starred = bookmarkTimes.Select(t => { var i = all.Count - 1; while (i >= 0 && all[i].Start > t) i--; return i; }).ToHashSet();
        for (var i = 0; i < stars.Count; i++) stars[i].Visibility = starred.Contains(i) ? Visibility.Visible : Visibility.Collapsed;
        volatileText.Text = r.VolatileText;
        volatileText.Foreground = Ui.Secondary;
        volatileMark.Foreground = Ui.Secondary;
        if (r.VolatileText.Length > 0) lines.Children.Add(volatileRow);
        if (follow.ShouldScroll(Environment.TickCount64)) scroll.ChangeView(null, double.MaxValue, null, disableAnimation: true);
    }

    /// <summary>「回到最新」：沒有跟著最新時才有</summary>
    void ShowLatest() => latest.Visibility = follow.Following ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>
    /// 提示列（換了語言、沒人說話、定時停止、收音、麥克風）：要顯示的跟上次一樣就不重建。
    /// 這裡一秒被叫好幾次，每次都換成新的按鈕的話，按到一半按鈕被換掉會按不到
    /// </summary>
    void BuildHints(Recorder r)
    {
        var signature = string.Join('\u001F', Ui.ThemeKey, r.LanguageSwitch?.ToString(), r.IdlePrompt, r.StopCountdown is not null,
            r.Hint is Recorder.LevelHint shown ? r.HintText(shown) : null, r.MicHint?.Text, r.MicHint?.BuiltIn?.Id);
        UpdateCountdown();
        if (signature == hintsSignature) return;
        hintsSignature = signature;
        hints.Children.Clear();
        var warm = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(30, 0xB9, 0x7F, 0x06));
        if (r.LanguageSwitch is var (from, to))
            hints.Children.Add(new Border
            {
                Background = warm, Padding = new Thickness(16, 8, 16, 8),
                Child = Ui.Bar(null, Ui.Text(L.F("聽起來是%@，即時逐字稿和會議語言已經改成%@", to.UiName(), to.UiName()), 13),
                    Ui.Button(L.F("改回%@", from.UiName()), () => r.SwitchLanguage(from, LanguageSource.Manual))),
            });
        if (r.IdlePrompt)
            // 忘了停止錄音（M§35.2、R48.1）
            hints.Children.Add(new Border
            {
                Background = warm, Padding = new Thickness(16, 8, 16, 8),
                Child = Ui.Bar(null, Ui.Text(L.T("好像沒人在說話了，要停止錄音嗎？再 15 分鐘沒人說話會自動停止。"), 13),
                    Ui.Row(8, Ui.Button(L.T("繼續錄"), r.ContinueAfterIdle), Ui.Button(L.T("停止錄音"), r.Stop))),
            });
        if (r.StopCountdown is not null)
            // 定時停止的時間到了、倒數中（M§84、R110.3）
            hints.Children.Add(countdownRow);
        if (r.Hint is Recorder.LevelHint hint)
            hints.Children.Add(new Border
            {
                Background = warm, Padding = new Thickness(16, 8, 16, 8),
                Child = Ui.Bar(null, Ui.Text(r.HintText(hint), 13), Ui.Button(L.T("知道了"), r.DismissLevelHint, tooltip: L.T("這場錄音不再提示這件事"))),
            });
        if (r.MicHint is { } micHint)
        {
            // 用藍牙耳機的麥克風錄現場會議（R58.3）：可以一鍵改用內建麥克風；不自動換（D104）
            var builtIn = micHint.BuiltIn;
            var use = builtIn is null ? null : Ui.Button(L.F("改用 %@", builtIn.Name), () =>
            {
                r.SwitchMicrophone(builtIn.Id);
                window.ShowNotice(L.F("已改用 %@，之後的錄音也用這支", builtIn.Name));
            });
            hints.Children.Add(new Border
            {
                Background = warm, Padding = new Thickness(16, 8, 16, 8),
                Child = Ui.Bar(null, Ui.Text(micHint.Text, 13),
                    Ui.Row(8, use, Ui.Button(L.T("知道了"), r.DismissMicHint, tooltip: L.T("這場錄音不再提示這件事")))),
            });
        }
    }

    /// <summary>
    /// 麥克風暫停的時段（R116.7、M§90.2）：同正式逐字稿的放法，插在第一句開始時間不早於暫停開始的句子前面，都沒有就放最後；
    /// 還沒繼續的那段寫「麥克風暫停中，只錄電腦聲音」
    /// </summary>
    void PlacePauses(IReadOnlyList<MicPause> pauses, IReadOnlyList<Recorder.LiveLine> all)
    {
        foreach (var gone in pauseRows.Keys.Except(pauses).ToList()) pauseRows.Remove(gone);
        if (pauses.Count == 0) return;
        var (before, trailing) = MicPausePlacement.Place(pauses, [.. all.Select(l => l.Start)]);
        FrameworkElement Row(MicPause pause) => pauseRows.TryGetValue(pause, out var row) ? row
            : pauseRows[pause] = MicPauseRow.Make(pause, 52, 12, new Thickness(0));
        foreach (var (index, list) in before.OrderBy(p => p.Key))
        {
            if (index >= lineRows.Count) continue;
            var at = lines.Children.IndexOf(lineRows[index]);
            foreach (var pause in list) lines.Children.Insert(at++, Row(pause));
        }
        foreach (var pause in trailing) lines.Children.Add(Row(pause));
    }

    /// <summary>倒數的那一句換成剩下的秒數；沒在倒數時停掉計時器</summary>
    void UpdateCountdown()
    {
        if (host.Recorder.StopCountdown is not DateTime end)
        {
            countdownTimer.Stop();
            return;
        }
        var text = IslandWindow.StopTimerText(Math.Max(0, (int)Math.Ceiling((end - DateTime.Now).TotalSeconds)));
        if (countdownText.Text != text) countdownText.Text = text;
        if (!countdownTimer.IsEnabled) countdownTimer.Start();
    }

    /// <summary>定時停止的按鈕：字、無障礙名稱、滑過提示（還有幾分鐘）只在變了時才設，打開著的提示不會閃</summary>
    void UpdateStopTimer(Recorder r)
    {
        var now = DateTime.Now;
        var at = r.StopAt;
        var label = at is DateTime a ? L.F("%@ 停止", StopTimer.Label(a, now)) : L.T("定時停止");
        if (stopTimerText.Text != label)
        {
            stopTimerText.Text = label;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(stopTimer, at is DateTime b ? StopTimerMenu.Status(b) : L.T("定時停止"));
        }
        var tip = at is DateTime c ? L.F("%@ 自動停止錄音（還有 %@），點一下可以改或取消", StopTimer.Label(c, now), StopTimer.Remaining(c, now))
            : L.T("時間到自動停止錄音並轉錄");
        if (tip == stopTimerTip) return;
        stopTimerTip = tip;
        ToolTipService.SetToolTip(stopTimer, tip);
    }

    /// <summary>文字大小改了（R59）：即時逐字稿、正在講的那句、我的筆記換成新的大小，已經出現的句子重建</summary>
    public void Rescale()
    {
        ApplyScale();
        lines.Children.Clear();
        stars.Clear();
        lineRows.Clear();
        pauseRows.Clear();
        highlighted = null;
        shownLines = 0;
        if (meetingId is not null) Update();
    }

    void ApplyScale()
    {
        volatileText.FontSize = Ui.C(14);
        volatileMark.FontSize = Ui.C(13);
        volatileMark.Width = Ui.C(52);
        userNotes.FontSize = Ui.C(14);
    }
}

/// <summary>
/// 麥克風的選項（R58.1、R58.2，同 Mac 的 §38.2）：系統預設（後面寫出現在是哪一支）、每一支、存的 ID 不在時的「之前選的麥克風」。
/// 錄音按鈕的下拉選單和錄音列共用；isChecked 決定勾哪一個（下拉選單勾設定，錄音列勾正在收音的那支）
/// </summary>
public static class MicrophoneMenu
{
    /// <summary>麥克風、暫停的麥克風（Segoe Fluent Icons）</summary>
    public const string MicGlyph = "\uE720", MicOffGlyph = "\uF781";

    public static List<MenuFlyoutItemBase> Items(AppHost host, Func<string, bool> isChecked, Action<string> select)
    {
        var devices = host.MicrophoneList();
        var fallback = host.DefaultMicrophone();
        var saved = host.Settings.InputDevice;
        var items = new List<MenuFlyoutItemBase> { Ui.Check(DefaultLabel(fallback), isChecked(""), () => select("")) };
        foreach (var device in devices) items.Add(Ui.Check(device.Name, isChecked(device.Id), () => select(device.Id)));
        if (saved.Length > 0 && devices.All(d => d.Id != saved))
            items.Add(Ui.Check(L.T("之前選的麥克風（沒有接上，會用系統預設）"), isChecked(saved), () => select(saved)));
        return items;
    }

    static string DefaultLabel(MicrophoneDevice? fallback) => fallback is null ? L.T("系統預設") : L.F("系統預設（%@）", fallback.Name);

    /// <summary>設定裡選的那支的名稱（下拉選單的子選單標題）</summary>
    public static string SelectedLabel(AppHost host)
    {
        var saved = host.Settings.InputDevice;
        if (saved.Length == 0) return DefaultLabel(host.DefaultMicrophone());
        return host.MicrophoneList().FirstOrDefault(d => d.Id == saved)?.Name ?? L.T("之前選的麥克風（沒有接上，會用系統預設）");
    }

    /// <summary>某一支的名稱；空的是系統預設的那支</summary>
    public static string Name(AppHost host, string id) =>
        id.Length == 0 ? host.DefaultMicrophone()?.Name ?? L.T("系統預設") : host.MicrophoneList().FirstOrDefault(d => d.Id == id)?.Name ?? id;
}

/// <summary>
/// 定時停止的選單（R110、M§84，同 Mac 的 StopTimerMenuItems）：錄音畫面的下拉按鈕、系統匣的子選單共用。
/// 設定了時最上面是不能按的「15:30 自動停止錄音」、最下面「取消定時停止」；選了選項就從現在算起，取代原本的
/// </summary>
public static class StopTimerMenu
{
    public static List<MenuFlyoutItemBase> Items(AppHost host, Action pickTime)
    {
        var recorder = host.Recorder;
        var items = new List<MenuFlyoutItemBase>();
        if (recorder.StopAt is DateTime at)
        {
            items.Add(new MenuFlyoutItem { Text = Status(at), IsEnabled = false });
            items.Add(new MenuFlyoutSeparator());
        }
        foreach (var (minutes, title) in StopTimer.Presets) items.Add(Ui.Item(title, () => recorder.SetStopTimer(DateTime.Now.AddMinutes(minutes))));
        items.Add(Ui.Item(L.T("指定時間…"), pickTime));
        if (recorder.StopAt is not null)
        {
            items.Add(new MenuFlyoutSeparator());
            items.Add(Ui.Item(L.T("取消定時停止"), () => recorder.SetStopTimer(null)));
        }
        return items;
    }

    /// <summary>「15:30 自動停止錄音」：選單最上面、系統匣的子選單標題、錄音島</summary>
    public static string Status(DateTime at) => L.F("%@ 自動停止錄音", StopTimer.Label(at, DateTime.Now));
}

/// <summary>
/// 音量條：模仿 VU 表的分段 LED，滿格的地方是琥珀色（M§9.3）。自己每 0.08 秒讀一次音量，不經過畫面的重新整理（design-windows §11.2）
/// </summary>
public sealed class LevelMeter
{
    readonly int segments;
    /// <summary>錄音島（一律深色）自己給顏色：沒亮、亮、滿格（M§57.2）；沒給時跟著主視窗的深淺色</summary>
    readonly (Brush Off, Brush On, Brush Peak)? colors;
    public StackPanel Root { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
    readonly Rectangle[] bars;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    public Func<float> Read { get; set; } = () => 0;
    bool running;
    /// <summary>要不要動。真的在跑的只有還在畫面上的時候：錄音停止、看別場會議、錄音島收起來時音量條已經離開畫面，
    /// DispatcherTimer 不會自己停，會一直每 0.08 秒叫醒 UI 執行緒</summary>
    public bool Running
    {
        set { running = value; Sync(); }
    }

    /// <summary>Loaded、Unloaded 會晚到（拿下來又馬上放回去時順序不一定），所以看當下的 IsLoaded，不看是哪個事件</summary>
    void Sync()
    {
        var on = running && Root.IsLoaded;
        if (on == timer.IsEnabled) return;
        if (on) timer.Start(); else timer.Stop();
    }

    public LevelMeter(int segments = 14, (Brush Off, Brush On, Brush Peak)? colors = null)
    {
        this.segments = segments;
        this.colors = colors;
        bars = new Rectangle[segments];
        for (var i = 0; i < segments; i++)
        {
            bars[i] = new Rectangle { Width = 4, Height = 12, RadiusX = 1, RadiusY = 1 };
            Root.Children.Add(bars[i]);
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Root, L.T("音量"));
        timer.Tick += (_, _) => Ui.Guard(() => Draw(Read()));
        Root.Loaded += (_, _) => Sync();
        Root.Unloaded += (_, _) => Sync();
        Draw(0);
    }

    void Draw(float level)
    {
        for (var i = 0; i < segments; i++)
        {
            var lit = i < level * segments;
            bars[i].Fill = !lit ? colors?.Off ?? Ui.Track : i >= segments - 3 ? colors?.Peak ?? Ui.Signal : colors?.On ?? Ui.Celadon;
        }
    }
}

/// <summary>
/// 我的筆記的輸入框（同 Mac 的 UserNotesEditor）：換行時自動加上當下的錄音（或播放）時間；打字停 0.8 秒存一次
/// </summary>
public sealed class UserNotesBox
{
    readonly MainState state;
    readonly TextBox box;
    readonly Func<double?> now;
    readonly DispatcherTimer save = new() { Interval = TimeSpan.FromMilliseconds(800) };
    long? meetingId;
    volatile bool unsaved;

    /// <summary>打的字還沒存（0.8 秒）：這時別台的版本先不套用，不然剛打的會被換掉（M§117.3）。同步的那條執行緒來問，不能碰輸入框</summary>
    public bool Unsaved => unsaved;

    string saved = "";
    string previous = "";
    bool adjusting;

    public UserNotesBox(MainState state, TextBox box, Func<double?> now)
    {
        this.state = state;
        this.box = box;
        this.now = now;
        // 旁邊的標題是另一個元件，螢幕閱讀器、UI Automation 只會讀到「編輯」
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, L.T("我的筆記"));
        Reuse.RedrawsTextOnThemeChange(box);
        box.TextChanged += (_, _) => Changed();
        save.Tick += (_, _) => { save.Stop(); Save(); };
    }

    public void Load(long id, string text)
    {
        // 同一場還有沒存的字：留著使用者正在打的（等一下就存），不換掉、游標不跳
        if (meetingId == id && (text == saved || Text != saved)) return;
        Save();
        meetingId = id;
        adjusting = true;
        box.Text = text;
        adjusting = false;
        saved = previous = text;
        unsaved = false;
    }

    /// <summary>輸入框裡的字，換行一律是 \n（TextBox 給的是 \r）</summary>
    string Text => box.Text.Replace("\r\n", "\n").Replace('\r', '\n');

    void Changed()
    {
        if (adjusting) return;
        var text = Text;
        if (now() is double seconds)
        {
            var stamp = $"[{TimeFormat.String(seconds)}] ";
            string? replaced = null;
            if (previous.Length == 0 && text.Length > 0 && !text.StartsWith('[')) replaced = stamp + text;
            else if (text.Length == previous.Length + 1 && text.EndsWith('\n')) replaced = text + stamp;
            if (replaced is not null)
            {
                adjusting = true;
                box.Text = replaced;
                box.SelectionStart = replaced.Length;
                adjusting = false;
                text = replaced;
            }
        }
        previous = text;
        unsaved = text != saved;
        if (!unsaved) return;
        save.Stop();
        save.Start();
    }

    public void Save()
    {
        if (meetingId is not long id) return;
        var text = Text;
        if (text == saved)
        {
            unsaved = false;
            return;
        }
        saved = text;
        state.SaveUserNotes(id, text);
        unsaved = false;
    }
}
