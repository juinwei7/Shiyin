using System.Collections.ObjectModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App.Views;

/// <summary>
/// 逐字稿分頁（同 Mac 的 TranscriptTab，R4）：時間點跳播、播放時高亮跟隨、搜尋、篩選說話者、單段編輯（草稿存資料庫）、
/// 用詞修正、校正建議、改說話者（重新命名、合併、這句是誰說的）。長的逐字稿用 ListView 的虛擬化，只建出看得到的那幾段（R20.3）。
/// 一次選好幾句、從那個字開始播在 TranscriptTab.Selection.cs
/// </summary>
public sealed partial class TranscriptTab
{
    readonly AppHost host;
    readonly MainWindow window;
    readonly Grid root = new();
    readonly TextBox search = new() { PlaceholderText = L.T("搜尋逐字稿"), MinWidth = 120 };
    readonly TextBlock matchLabel = Ui.Text("", 12, color: null, wrap: false);
    /// <summary>上一個、下一個（R111.1、design-windows §11.44）：有搜尋字時才顯示</summary>
    readonly Button previousMatch = MatchButton("\uE70E", L.T("上一個"), L.T("上一個（Shift+Enter）"));
    readonly Button nextMatch = MatchButton("\uE70D", L.T("下一個"), L.T("下一個（Enter）"));
    readonly StackPanel matchButtons = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly ComboBox speakerFilter = new() { Width = 160 };
    /// <summary>原文｜精簡（R96、M§70、design-windows §11.29）：存在設定的 transcriptView</summary>
    readonly SelectorBar viewBar = new();
    readonly StackPanel bars = new();
    readonly ListView list = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = false };
    // 搜尋框最寬 300、視窗窄時跟著縮，後面的篩選和「用詞修正…」照內容寬，不會被擠出畫面（2026-10-22 介面巡檢，760 寬的視窗）
    readonly Grid searchRow = new() { ColumnSpacing = 10 };
    /// <summary>頂部的「我的筆記」（R44.3）：同一個元件，DetailView 每次 Show 更新（NotesTabs.UserNotesDisclosure）</summary>
    readonly Border top = new();
    readonly DispatcherTimer draftTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    MeetingDetail? detail;
    List<Segment> visible = [];
    /// <summary>清單裡的一列：重讀會議時是同一個物件、換裡面的段落，捲動位置才不會跳</summary>
    sealed class Line(Segment segment) { public Segment Segment = segment; }
    ObservableCollection<Line> lines = [];
    /// <summary>麥克風暫停的時段（R116.7、M§90.2）：放在哪一段的前面、最後一段的後面；只放在原文（精簡不放，同 Mac）</summary>
    Dictionary<Segment, List<MicPause>> pausesBefore = new(ReferenceEqualityComparer.Instance);
    List<MicPause> pausesAfter = [];
    List<long> matches = [];
    int matchCursor;
    /// <summary>
    /// 列出來的內容是照什麼排的（會議、篩選、原文／精簡、能不能改、深淺色）：重畫時都一樣就不重排、不重找搜尋的字（M§140）。
    /// 重排會換掉清單，篩選、精簡時捲動位置會跳回最上面，打到一半的搜尋框也會掉焦點
    /// </summary>
    (MeetingDetail Detail, int? Filter, bool Clean, bool Busy, string Theme)? bound;
    int? filter;
    long? editingId;

    /// <summary>正在改某一段（清單不跟著播放捲、雲端紀錄別台的版本先不套用，M§117.3）。那一句刪掉了（打過的字留著，等按「復原」）不算</summary>
    public bool Editing => editingId is long id && detail?.Segments.Any(s => s.Id == id) == true;
    readonly SegmentEdit edit = new();
    long? currentId;
    readonly PlaybackFollow follow = new();
    /// <summary>「回到播放位置」（R20.3.2、W§11.97）：播放中把正在播的那一句捲出畫面才出現，樣子同錄音畫面的「回到最新」</summary>
    readonly Border returnToPlaying;
    long? highlightId;
    bool showGroups;
    bool updating;
    /// <summary>還沒有精簡版時那一塊的樣子（產生中、進度）：一樣時不重建（每秒看一次）</summary>
    string? cleanKey;

    static readonly Lazy<DataTemplate> RowTemplate = new(() => (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
        "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><ContentControl IsTabStop=\"False\" HorizontalContentAlignment=\"Stretch\" HorizontalAlignment=\"Stretch\"/></DataTemplate>"));

    public TranscriptTab(AppHost host, MainWindow window)
    {
        this.host = host;
        this.window = window;
        Reuse.RedrawsTextOnThemeChange(search);
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            root.RowDefinitions.Add(new RowDefinition { Height = h });
        searchRow.Padding = new Thickness(20, 10, 20, 10);
        // 篩選說話者的下拉選單沒有標題，螢幕閱讀器只會讀「下拉式方塊」
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(speakerFilter, L.T("說話者"));
        // 原文｜精簡（R96）：同紀錄分頁的「條列｜心智圖｜人物」用平台的 SelectorBar
        foreach (var (code, label) in new[] { ("original", L.T("原文")), ("clean", L.T("精簡")) })
            viewBar.Items.Add(new SelectorBarItem { Text = label, Tag = code });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(viewBar, L.T("逐字稿"));
        ToolTipService.SetToolTip(viewBar, L.T("精簡：用整理工具去掉贅字、重複和改口的版本；播放、搜尋、匯出照舊用原文"));
        viewBar.SelectionChanged += (_, _) =>
        {
            if (updating || viewBar.SelectedItem?.Tag is not string code || code == host.Settings.TranscriptView) return;
            host.Settings.Set(AppSettings.TranscriptViewKey, code);
            Ui.QuietTabs(viewBar);
            if (detail is not null) Rebind();
        };
        root.Children.Add(top);
        // 搜尋列、提示條、每一段跟會議頁上方同一欄（R175、W§11.93）
        var searchColumn = Ui.Page(searchRow);
        Grid.SetRow(searchColumn, 1);
        root.Children.Add(searchColumn);
        Grid.SetRow(bars, 2);
        root.Children.Add(bars);
        Grid.SetRow(list, 3);
        root.Children.Add(list);
        list.SizeChanged += (_, _) => follow.Relayout(Environment.TickCount64);
        returnToPlaying = Ui.Floating(Ui.Button(L.T("回到播放位置"), () => { follow.Return(Environment.TickCount64); Follow(host.Player.CurrentTime); }));
        Grid.SetRow(returnToPlaying, 3);
        root.Children.Add(returnToPlaying);
        selectionBar = new SelectionBar(CopySelected, menu => { foreach (var item in SelectedSpeakerItems(SelectedSegments)) menu.Items.Add(item); }, DeleteSelected, EndSelection);
        Grid.SetRow(selectionBar.Root, 3);
        root.Children.Add(selectionBar.Root);
        // 換分頁、看人物或詞彙：選取就結束（換會議在 Show）
        root.Unloaded += (_, _) => { if (!root.IsLoaded) Ui.Guard(EndSelection); };
        // 清單照舊整個寬（捲軸在視窗邊上、兩邊的空白也捲得動），欄寬用左右的內距做：視窗寬度、文字大小變了重算
        ApplyColumn();
        root.SizeChanged += (_, _) => ApplyColumn();
        // 每一列放在範本根元素（ContentControl）裡：直接換掉 ListViewItem 的 Content 會被 WinUI 用預設的樣子蓋掉
        //（只看到空白的列，2026-10-21 在虛擬機看到）；範本用 XamlReader 在執行時建，不用 XAML 編譯器（D59）
        list.ItemTemplate = RowTemplate.Value;
        list.ContainerContentChanging += (_, e) =>
        {
            if (e.ItemContainer.ContentTemplateRoot is not ContentControl slot) return;
            if (e.InRecycleQueue) (slot.Content, slot.Tag) = (null, null);
            else Bind(e.ItemContainer, slot, ((Line)e.Item).Segment);
            e.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            e.Handled = true;
        };
        search.TextChanged += (_, _) => { matches = []; UpdateMatches(); RefreshRows(); ScrollToMatch(); };
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            // Shift+Enter 是上一個（R111.2）
            var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            Step(shift ? -1 : 1);
        };
        matchButtons.Children.Add(previousMatch);
        matchButtons.Children.Add(nextMatch);
        previousMatch.Click += (_, _) => Step(-1);
        nextMatch.Click += (_, _) => Step(1);
        speakerFilter.SelectionChanged += (_, _) =>
        {
            if (updating || detail is null) return;
            var keys = detail.Speakers.Keys.Order().ToList();
            filter = speakerFilter.SelectedIndex <= 0 ? null : keys[speakerFilter.SelectedIndex - 1];
            Rebind();
        };
        draftTimer.Tick += (_, _) => { draftTimer.Stop(); Ui.Guard(SaveDraft); };
        window.State.Changed += () => { };
    }

    public void FocusSearch() => Reuse.Give(search, FocusState.Programmatic);

    /// <summary>跳到上一個（-1）、下一個（1）符合的段落，到頭繞回（R111.1）；F3、Shift+F3 也走這裡</summary>
    public void Step(int delta)
    {
        if (matches.Count == 0) return;
        matchCursor = ((matchCursor + delta) % matches.Count + matches.Count) % matches.Count;
        UpdateMatchLabel();
        RefreshRows();
        ScrollToMatch();
    }

    static Button MatchButton(string glyph, string name, string tooltip)
    {
        var b = Ui.Borderless(new Button { Content = new FontIcon { Glyph = glyph, FontSize = 11 }, Padding = new Thickness(6) }, Ui.Secondary);
        ToolTipService.SetToolTip(b, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }

    /// <summary>文字大小改了（R59）：看得到的那幾段重建；其他的捲到時才建，本來就會用新的大小</summary>
    public void Rescale()
    {
        ApplyColumn();
        follow.Relayout(Environment.TickCount64);
        if (detail is not null) RefreshRows();
    }

    /// <summary>逐字稿清單左右的內距：原本的 10，加上視窗比內容欄寬的那一半（R175.3）；選取中最後多留一點，最後幾句捲得到下面那一條的上面</summary>
    void ApplyColumn()
    {
        var side = 10 + Math.Round(Math.Max(0, root.ActualWidth - PageColumn.ContentWidth(Ui.ContentScale, 0)) / 2);
        var padding = new Thickness(side, 4, side, selection.IsOn ? 14 + SelectionBar.Space : 14);
        if (list.Padding != padding) list.Padding = padding;
    }

    public FrameworkElement Show(MeetingDetail value, FrameworkElement? notes = null)
    {
        // 看這一頁上次畫的是哪一場，不看會議頁換了沒：在「紀錄」換會議、錄音中換過來時這一頁沒有重畫，
        // 之後才打開會留著前一場的搜尋、說話者篩選（2026-12-22 虛擬機）
        var changed = detail?.Meeting.Id != value.Meeting.Id;
        if (changed)
        {
            FlushDraft();
            EndSelection();
            editingId = null;
            filter = null;
            search.Text = "";
            currentId = null;
            follow.Reset();
            ShowReturn(false);
        }
        detail = value;
        // 正在改的那一句在別的地方被改了（用詞修正、接受校正建議）、不見了（刪掉、重新轉錄）
        if (editingId is long editing)
        {
            if (value.Segments.FirstOrDefault(s => s.Id == editing) is { } edited) edit.Follow(edited.Text);
            else if (!edit.Changed)   // 打過字的留著：按「復原」時那一句會回來
            {
                ClearDraft();
                editingId = null;
            }
        }
        Reuse.Show(top, notes);
        BuildBars();
        // 沒有列出句子時（還沒轉錄、還沒有精簡版）寫的是處理的狀態，每次都重排
        if (changed || list.ItemsSource is null || bound != Layout)
        {
            var restyle = bound is { } last && last.Theme != Ui.ThemeKey;
            BuildSearchRow();
            Rebind();
            // 換了深淺色：清單還是同一份時不會重建，看得到的那幾段、一直留著的上一個／下一個按鈕重新給顏色
            if (restyle)
            {
                RefreshRows();
                Ui.Borderless(previousMatch, Ui.Secondary);
                Ui.Borderless(nextMatch, Ui.Secondary);
            }
        }
        if (changed) RestoreDraft();
        return root;
    }

    (MeetingDetail Detail, int? Filter, bool Clean, bool Busy, string Theme) Layout => (detail!, filter, Clean, Busy, Ui.ThemeKey);

    /// <summary>重新轉錄會用的模型（M§41.3）</summary>
    string UpgradeText(MeetingLanguage language) => ModelStore.Transcription(language, host.Settings.TranscriptionEngine) switch
    {
        ModelStore.Model.Japanese => L.F("這場會議是在模型下載好之前，用快速辨識轉錄的。可以用%@轉錄模型重新轉錄，通常比較準。", MeetingLanguages.UiNames("turbo")),
        ModelStore.Model.Qwen => L.T("這場會議是在模型下載好之前，用快速辨識轉錄的。可以用 Qwen3-ASR 重新轉錄，通常比較準。"),
        _ => L.T("這場會議是在模型下載好之前，用快速辨識轉錄的。可以用 Breeze 重新轉錄，通常比較準。"),
    };

    MeetingLanguage Language => detail?.Meeting.MeetingLanguage ?? MeetingLanguage.Zh;
    bool Busy => window.State.DetailStatus?.IsActive == true;

    void AddToSearchRow(FrameworkElement element, GridLength width, double maxWidth = double.PositiveInfinity)
    {
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = width, MaxWidth = maxWidth });
        Grid.SetColumn(element, searchRow.ColumnDefinitions.Count - 1);
        element.VerticalAlignment = VerticalAlignment.Center;
        searchRow.Children.Add(element);
    }

    void BuildSearchRow()
    {
        // 搜尋框和旁邊的「第幾個」一直放著，只換後面的：拆下來再放回去會掉焦點，打到一半的字接不下去（design-windows §11.89）。
        // 說話者篩選、原文｜精簡也一直是同一個：還在同一格就不拿下來（拿下來再放回同一格，焦點跳走了卻看起來沒動過，還不回去，§11.91）
        if (searchRow.Children.Count == 0)
        {
            AddToSearchRow(search, new GridLength(1, GridUnitType.Star), 300);
            AddToSearchRow(matchLabel, GridLength.Auto);
            AddToSearchRow(matchButtons, GridLength.Auto);
        }
        List<UIElement> kept = [search, matchLabel, matchButtons];
        if (detail!.Speakers.Count > 0) kept.Add(speakerFilter);
        kept.Add(viewBar);
        var same = 0;
        while (same < kept.Count && same < searchRow.Children.Count && ReferenceEquals(searchRow.Children[same], kept[same])) same++;
        while (searchRow.Children.Count > same)
        {
            searchRow.Children.RemoveAt(searchRow.Children.Count - 1);
            searchRow.ColumnDefinitions.RemoveAt(searchRow.ColumnDefinitions.Count - 1);
        }
        if (detail.Speakers.Count > 0)
        {
            updating = true;
            speakerFilter.Items.Clear();
            speakerFilter.Items.Add(L.T("所有說話者"));
            var keys = detail.Speakers.Keys.Order().ToList();
            foreach (var idx in keys) speakerFilter.Items.Add(detail.SpeakerName(idx));
            // 合併、改說話者後篩選的那位不見了：回到所有說話者
            if (filter is int f && !keys.Contains(f)) filter = null;
            speakerFilter.SelectedIndex = filter is int s ? keys.IndexOf(s) + 1 : 0;
            ToolTipService.SetToolTip(speakerFilter, L.T("只看某一位說話者的內容"));
            updating = false;
            if (!searchRow.Children.Contains(speakerFilter)) AddToSearchRow(speakerFilter, GridLength.Auto);
        }
        updating = true;
        foreach (var item in viewBar.Items) if ((string)item.Tag == host.Settings.TranscriptView) viewBar.SelectedItem = item;
        Ui.QuietTabs(viewBar);   // 同「條列｜心智圖｜人物」的文字按鈕樣子（R128.6）
        updating = false;
        viewBar.IsEnabled = detail.Segments.Count > 0;
        if (!searchRow.Children.Contains(viewBar)) AddToSearchRow(viewBar, GridLength.Auto);
        var replace = Ui.Button(L.T("用詞修正…"), () => _ = Dialogs.Replace(window, detail.Meeting.Id!.Value, search.Text));
        // 轉錄或整理中不能改：工作完成時會整份寫回逐字稿或會議紀錄。停用時寫原因（R160.7）
        replace.IsEnabled = detail.Segments.Count > 0 && !Busy;
        AddToSearchRow(Ui.Reasoned(replace, detail.Segments.Count == 0 ? L.T("還沒有逐字稿") : L.T("正在處理這場會議，完成後才能修正用詞"),
            L.T("把逐字稿和會議紀錄裡的同一個詞一起改掉")), GridLength.Auto);
        // 「用詞修正…」每次是新的：焦點在上面時給新的同一顆；說話者篩選、原文｜精簡換了位置（說話者出現、不見）時也還給它（design-windows §11.91）
        Reuse.Same(speakerFilter, "transcript.filter");
        Reuse.SameAll(searchRow, "transcript.search");
    }

    void BuildBars()
    {
        bars.Children.Clear();
        var d = detail!;
        var warm = Ui.Tint(Ui.SignalColor, 20 / 255.0);
        // 對比主題時沒有底色、一圈細框（Ui.Tinted）
        // 底色整個視窗寬，裡面的字和按鈕在內容欄裡
        Border Bar(FrameworkElement content) => Ui.Tinted(new Border { Child = Ui.Page(content, 20), Padding = new Thickness(20, 8, 20, 8) }, warm);
        var id = d.Meeting.Id!.Value;
        // 信心低的圖例自己一行（放在搜尋列裡，視窗窄時會把「用詞修正…」擠出畫面，2026-10-21 在虛擬機看到）
        if (d.Segments.Any(s => s.LowConfidence))
            bars.Children.Add(new Border
            {
                Padding = new Thickness(22, 0, 20, 6),
                Child = Ui.Page(Ui.Row(5, new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 3, Height = 12, Fill = Ui.Signal },
                    Ui.Text(L.T("琥珀色是辨識信心低的段落"), 12, color: Ui.Secondary, wrap: false)), 21),
            });
        // 模型下載好之前用快速辨識轉錄的會議（M§21.17）
        if (host.Controller.CanUpgradeTranscript(d.Meeting) && !Busy)
            bars.Children.Add(Bar(Ui.Bar(null, Ui.Text(UpgradeText(d.Meeting.MeetingLanguage), 13),
                Ui.Button(L.T("重新轉錄…"), () => _ = window.RequestRetranscribe(id), accent: true, tooltip: L.T("逐字稿裡改過的文字會換成新的逐字稿，說話者的名字會留著")))));
        // 說話者可能分得不夠（M§24.5）
        if (d.ShowsSpeakerHint && !Busy)
            bars.Children.Add(Bar(Ui.Bar(null, Ui.Text(L.T("說話者可能分得不夠：有些不同的人可能被當成同一位。人多、吵雜或手機放在桌上錄音時常發生，告訴拾音大約幾個人會分得比較準。"), 13),
                Ui.Row(8, Ui.Button(L.T("不用了"), () => host.Controller.DismissSpeakerHint(id), tooltip: L.T("這場會議不再提示")),
                    Ui.Button(L.T("重新辨識說話者…"), () => { if (host.Controller.RequestRediarize(id)) _ = Dialogs.Rediarize(window, id); }, accent: true)))));
        var pending = d.Corrections.Count(c => c.Status == "pending");
        if (pending > 0)
        {
            var groups = d.CorrectionGroups;
            // 字會在「依詞處理」「收起」之間換：明寫 id，按了重建後焦點還在它上面（design-windows §11.91）
            var toggle = Reuse.Same(Ui.Link(showGroups ? L.T("收起") : L.F("依詞處理（%lld 組）", groups.Count), () => { showGroups = !showGroups; BuildBars(); }), "transcript.bars.groups");
            ToolTipService.SetToolTip(toggle, L.T("同一個詞的每一處一起接受或忽略"));
            var count = Ui.Text(L.F("%lld 處可能聽錯的字，已標在逐字稿裡", pending), 13);
            count.VerticalAlignment = VerticalAlignment.Center;
            // 視窗窄、英文時一行放不下：按鈕換到下一行（原本「Accept All」被切掉）
            var head = new BannerPanel(Ui.Row(10, count, toggle),
                Ui.Row(8, Ui.Button(L.T("全部忽略"), () => host.Controller.RejectAllCorrections(id)),
                    Ui.Button(L.T("全部接受"), () => host.Controller.AcceptAllCorrections(id), accent: true, tooltip: L.T("把所有建議套用到逐字稿，之後還能逐條還原"))), 12, 1);
            var panel = Ui.Column(6, head);
            if (showGroups)
            {
                var rows = Ui.Column(6);
                foreach (var group in groups)
                {
                    var first = group[0];
                    var ids = group.Where(c => c.Id is not null).Select(c => c.Id!.Value).ToList();
                    var jump = Ui.Link(L.F("「%@」→「%@」", first.Original, first.Suggestion), () => Flash(first.SegmentId));
                    ToolTipService.SetToolTip(jump, L.T("跳到第一處"));
                    rows.Children.Add(Ui.Bar(Ui.Row(8, jump, Ui.Text(L.F("%lld 處", group.Count), 12, color: Ui.Secondary, wrap: false)),
                        Ui.Text(first.Reason, 12, color: Ui.Secondary, wrap: false),
                        Ui.Row(8, Keyed(Ui.Link(L.T("忽略"), () => host.Controller.RejectCorrections(id, ids)), "/reject"),
                            Keyed(Ui.Link(group.Count > 1 ? L.F("接受 %lld 處", group.Count) : L.T("接受"), () => host.Controller.AcceptCorrections(id, ids)), "/accept"))));
                    // 每一組都有「忽略」「接受」：以那一組（第一處）為鍵（design-windows §11.91）
                    Control Keyed(Control link, string action) => first.Id is long key ? Reuse.Same(link, $"transcript.group:{key}{action}") : link;
                }
                panel.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 220 });
            }
            bars.Children.Add(Bar(panel));
        }
        // 每次重畫都重建：焦點在提示條的按鈕上時給新的同一顆（design-windows §11.91）
        Reuse.SameAll(bars, "transcript.bars");
    }

    void Rebind()
    {
        var d = detail!;
        var sameMeeting = bound is { } last && last.Detail.Meeting.Id == d.Meeting.Id;
        // 精簡：整句都是贅字的那句不顯示（R96.1）；正在改的那一句留著，不然改到一半找不到
        var segments = CleanShown
            ? d.Segments.Where(s => s.Id is not long id || id == editingId || !d.CleanLines.TryGetValue(id, out var t) || t.Length > 0).ToList() : d.Segments;
        visible = filter is int f ? segments.Where(s => s.Speaker == f).ToList() : segments;
        var (before, after) = MicPausePlacement.Place(Clean ? [] : d.MicPauses, [.. visible.Select(s => s.Start)]);
        pausesBefore = new(before.Select(p => KeyValuePair.Create(visible[p.Key], p.Value)), ReferenceEqualityComparer.Instance);
        pausesAfter = after;
        UpdateMatches();
        bound = Layout;
        cleanKey = null;
        if (d.Segments.Count == 0)
        {
            list.ItemsSource = null;
            var buttons = Ui.Row(8);
            // 整份刪掉了：句子、說話者的選單都沒了，復原放在這裡（R182.5）
            if (d.SpeakerUndoLabel is { } undo && !Busy && d.Meeting.DeletedAt is null)
                buttons.Children.Add(Reuse.Same(Ui.Button(L.F("復原：%@", undo), () => host.Controller.UndoSpeakerEdit(d.Meeting.Id!.Value)), "transcript.undo"));
            if (host.Controller.OffersTranscription(d))
                buttons.Children.Add(Reuse.Same(Ui.Button(L.T("開始轉錄"), () => _ = window.RequestRetranscribe(d.Meeting.Id!.Value)), "transcript.transcribe"));
            var empty = Ui.Column(12, Ui.Text(Busy ? L.T("轉錄完成後，逐字稿會出現在這裡。") : L.T("沒有逐字稿。"), color: Ui.Secondary), buttons);
            list.Header = new Border { Padding = new Thickness(22), Child = empty };
            KeepSelection();
            return;
        }
        // 還沒有精簡版（R96.2）：說明和「產生精簡版」；產生中顯示進度；上次失敗寫原因
        if (Clean && d.CleanLines.Count == 0)
        {
            list.ItemsSource = null;
            list.Header = CleanPlaceholder();
            KeepSelection();
            return;
        }
        list.Header = null;
        ShowLines(sameMeeting);
        KeepSelection();
        follow.Relayout(Environment.TickCount64);
    }

    /// <summary>
    /// 列出 visible：同一場只換有變的那幾列（背景的工作做完、改一段、改名都會重讀會議，不能跳回最上面）；
    /// 換了一大半（換說話者、原文／精簡）整份換掉，捲回原本看的那一段附近
    /// </summary>
    void ShowLines(bool sameMeeting)
    {
        if (sameMeeting && ReferenceEquals(list.ItemsSource, lines))
        {
            var top = list.ItemsPanelRoot is ItemsStackPanel { FirstVisibleIndex: > 0 and var first } && first < lines.Count ? lines[first].Segment : null;
            if (ListSync.Apply(lines, visible, (line, s) => s.Id is not null && line.Segment.Id == s.Id, s => new Line(s), (line, s) => line.Segment = s))
            {
                RefreshRows();
                return;
            }
            list.ItemsSource = lines = new(visible.Select(s => new Line(s)));
            if (top is not null && lines.FirstOrDefault(l => l.Segment.Start >= top.Start) is { } near) list.ScrollIntoView(near, ScrollIntoViewAlignment.Leading);
            return;
        }
        list.ItemsSource = lines = new(visible.Select(s => new Line(s)));
    }

    bool Clean => host.Settings.TranscriptView == "clean";
    /// <summary>精簡而且這場已經有精簡版</summary>
    bool CleanShown => Clean && detail is { CleanLines.Count: > 0 };

    /// <summary>畫面上這一句的文字：精簡時是精簡版（改過、拆開的句子沒有精簡版，照原文）</summary>
    string DisplayText(Segment segment) =>
        CleanShown && segment.Id is long id && detail!.CleanLines.TryGetValue(id, out var clean) ? clean : segment.Text;

    (bool Active, double? Progress) CleaningState() => host.Controller.CleaningProgress(detail!.Meeting.Id!.Value);

    static string CleanStateKey((bool Active, double? Progress) state) =>
        state.Active ? $"active|{(state.Progress is double p ? (int)(p * 100) : -1)}" : "idle";

    /// <summary>
    /// 還沒有精簡版時（同 Mac 的 cleanPlaceholder）：說明、上次失敗的原因、「產生精簡版」（失敗過是「再試一次」）；產生中是進度。
    /// 字跟著文字大小，按鈕不跟（R59.2）
    /// </summary>
    FrameworkElement CleanPlaceholder()
    {
        var d = detail!;
        var state = CleaningState();
        cleanKey = CleanStateKey(state);
        var column = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Left };   // 寬度就是內容欄（R175）
        if (state.Active)
        {
            var progress = state.Progress is double p ? L.F("正在產生精簡版 %lld%%", (long)(p * 100)) : L.T("正在產生精簡版…");
            column.Children.Add(Ui.Row(10, new ProgressRing { IsActive = true, Width = 16, Height = 16 }, Ui.Text(progress, Ui.C(14))));
        }
        else
        {
            column.Children.Add(Ui.Text(L.T("精簡版用整理工具去掉「嗯、呃、那個」這類贅字、重複的字詞和說到一半改口的部分，不改意思、不摘要。每一句的時間和說話者不變。"),
                Ui.C(14), color: Ui.Secondary));
            if (d.CleanFailure is { } failure)
                column.Children.Add(Ui.Text(failure.Length == 0 ? L.T("上次產生精簡版失敗。") : L.F("上次產生精簡版失敗：%@", L.Ui(failure)), Ui.C(14), color: Ui.Signal, select: true));
            var label = d.CleanFailure is null ? L.T("產生精簡版") : L.T("再試一次");
            var button = new Button { Content = Ui.Row(8, new SymbolIcon(Symbol.Filter), Ui.Text(label, wrap: false)) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
            button.IsEnabled = !Busy;
            var id = d.Meeting.Id!.Value;
            button.Click += (_, _) => host.Controller.GenerateCleanTranscript(id);
            // 停用時寫原因（R160.7）
            var generate = Ui.Reasoned(button, L.T("正在處理這場會議，完成後才能產生精簡版"), L.T("會用整理工具的額度；長的會議要幾分鐘"));
            generate.HorizontalAlignment = HorizontalAlignment.Left;
            column.Children.Add(generate);
        }
        return new Border { Padding = new Thickness(22), Child = column };
    }

    /// <summary>產生精簡版的進度（轉錄、整理中每秒呼叫一次）：還沒有精簡版、樣子變了才重建那一塊</summary>
    public void UpdateClean()
    {
        if (detail is null || !Clean || detail.CleanLines.Count > 0 || detail.Segments.Count == 0) return;
        if (CleanStateKey(CleaningState()) != cleanKey) list.Header = CleanPlaceholder();
    }

    void UpdateMatches()
    {
        var q = search.Text.Trim();
        // 字沒變、列出來的段落變了（換篩選、原文／精簡、改了一段）：還在的話停在同一段，不在了回到第一個
        long? current = matchCursor < matches.Count ? matches[matchCursor] : null;
        matches = q.Length == 0 ? [] : visible.Where(s => s.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase) && s.Id is not null).Select(s => s.Id!.Value).ToList();
        matchCursor = current is long id ? Math.Max(matches.IndexOf(id), 0) : 0;
        UpdateMatchLabel();
    }

    void UpdateMatchLabel()
    {
        matchLabel.Foreground = Ui.Secondary;
        matchLabel.Text = search.Text.Trim().Length == 0 ? "" : matches.Count == 0 ? L.T("找不到") : L.F("%lld／%lld 段", Math.Min(matchCursor + 1, matches.Count), matches.Count);
        previousMatch.Visibility = nextMatch.Visibility = search.Text.Trim().Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        previousMatch.IsEnabled = nextMatch.IsEnabled = matches.Count > 0;
    }

    void ScrollToMatch()
    {
        if (matchCursor < matches.Count) Look(matches[matchCursor]);
    }

    /// <summary>帶使用者去看這一段，播放跟隨先不要捲回正在播的那一句（W§11.97）</summary>
    void Look(long id)
    {
        follow.Look(Environment.TickCount64, host.Player.Seeks);
        ScrollTo(id);
    }

    void ScrollTo(long id)
    {
        if (lines.FirstOrDefault(l => l.Segment.Id == id) is { } line) list.ScrollIntoView(line, ScrollIntoViewAlignment.Default);
    }

    /// <summary>
    /// 重畫看得到的那幾段（搜尋、高亮換了、播到下一句）。正在改的那一段只換底色，說話者、深淺色、文字大小變了才重建：
    /// 重建會換掉輸入框，邊聽邊改時每播一句游標就跳回最前面、注音打到一半會斷
    /// </summary>
    void RefreshRows()
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var segment = lines[i].Segment;
            if (list.ContainerFromIndex(i) is not ListViewItem { ContentTemplateRoot: ContentControl { Content: not null } slot } container) continue;
            if (segment.Id is not null && segment.Id == editingId && editorRow is { } row && row.Look == EditorLook(segment))
            {
                Mark(row.Row, row.Time, segment);
                continue;
            }
            Bind(container, slot, segment);
        }
    }

    /// <summary>正在改的那一段：那一列、時間點、建的時候的樣子</summary>
    (Grid Row, UIElement Time, string Look)? editorRow;
    TextBox? editorBox;
    /// <summary>剛打開編輯：游標放進框裡（捲出去再捲回來時不搶焦點）</summary>
    bool focusEditor;

    string EditorLook(Segment segment) => string.Join('\u001F', segment.Id, segment.Start, segment.Text, segment.Speaker, segment.Speaker is int idx ? detail?.SpeakerName(idx) : null,
        Ui.ThemeKey, Ui.ContentScale);

    /// <summary>選起來的（灰底，同側欄的選取，不用強調色）、正在播放、剛跳過來的那一段的底色（對比主題是一圈框）、時間點的顏色、信心低的左邊線</summary>
    void Mark(Grid row, UIElement time, Segment segment)
    {
        var selected = IsSelected(segment);
        var current = segment.Id == currentId;
        var highlighted = segment.Id == highlightId;
        // 沒底色的給透明的底：整列都要收得到滑鼠（滑過出現「⋯」、點一下選取）
        row.Background = selected && !Ui.HighContrast ? SidebarLook.Selected : current ? Ui.Tint(Ui.CeladonColor, 34 / 255.0)
            : highlighted ? Ui.Tint(Ui.SignalColor, 46 / 255.0) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // 對比主題：目前播放、跳過來的段落沒有底色（Ui.Tint 透明），改成一圈框（目前播放的是反白的顏色）；信心低的左邊照樣粗一點。
        // 選取中只框選起來的，不然分不出來
        var framed = Ui.HighContrast && (selection.IsOn ? selected : current || highlighted);
        row.BorderBrush = framed ? (selected || current ? Ui.Celadon : Ui.Primary) : segment.LowConfidence ? Ui.Signal : null;
        row.BorderThickness = framed ? new Thickness(segment.LowConfidence ? 3 : 2, 2, 2, 2) : new Thickness(segment.LowConfidence ? 3 : 0, 0, 0, 0);
        Ui.SetTimeActive(time, current);
    }

    /// <summary>一列的內容，加上螢幕閱讀器、UI Automation 讀的名稱（沒設時是資料的型別名稱「Shiyin.Model.Segment」）</summary>
    void Bind(Microsoft.UI.Xaml.Controls.Primitives.SelectorItem container, ContentControl slot, Segment segment)
    {
        slot.Content = WithPauses(segment, Row(segment, out var parts));
        slot.Tag = parts;
        if (parts is not null) MarkSelected(container, parts);
        var speaker = segment.Speaker is int idx ? detail?.SpeakerName(idx) : null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(container,
            string.Join(" ", new[] { TimeFormat.String(segment.Start), speaker, DisplayText(segment) }.Where(t => !string.IsNullOrEmpty(t))));
    }

    /// <summary>捲到這一段並暫時加底色；要跳到的段落被說話者篩選藏起來時，先取消篩選</summary>
    public void Flash(long id)
    {
        if (detail is null) return;
        if (!visible.Any(s => s.Id == id) && filter is not null)
        {
            filter = null;
            BuildSearchRow();
            Rebind();
        }
        highlightId = id;
        RefreshRows();
        Look(id);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += (_, _) => { timer.Stop(); if (highlightId == id) { highlightId = null; Ui.Guard(() => RefreshRows()); } };
        timer.Start();
    }

    /// <summary>播放跟隨（M§21.12、W§11.97）：播放中每 0.2 秒一次。換段時換底色、捲過去；使用者捲走了就先不跟，出現「回到播放位置」</summary>
    public void Follow(double time)
    {
        if (detail is null) return;
        var playing = host.Player.IsPlaying;
        var id = playing || time > 0 ? detail.SegmentId(time) : null;
        var now = Environment.TickCount64;
        var jumped = follow.Jumped(now, id, time, host.Player.Seeks, host.Player.Sought);
        if (id != currentId)
        {
            currentId = id;
            RefreshRows();
        }
        // 剛切回這一頁時清單還沒排好，留到下一次。選取中不捲：一捲就點到別句
        var ready = playing && !Editing && !selection.IsOn && list is { IsLoaded: true, ActualHeight: > 0 };
        if (follow.Step(now, ready ? id : null, jumped, IsShown)) ScrollTo(id!.Value);
        ShowReturn(follow.Away);
    }

    void ShowReturn(bool shown)
    {
        if (shown == (returnToPlaying.Visibility == Visibility.Visible)) return;
        if (!shown) Reuse.LeaveToPlay(returnToPlaying);
        returnToPlaying.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>這一句看不看得到；沒列在清單裡（說話者篩選、精簡版藏起來、還沒有精簡版）是 null</summary>
    bool? IsShown(long id)
    {
        if (!ReferenceEquals(list.ItemsSource, lines)) return null;
        var index = 0;
        while (index < lines.Count && lines[index].Segment.Id != id) index++;
        if (index == lines.Count) return null;
        // 離畫面遠的那幾列沒有建出來
        if (list.ContainerFromIndex(index) is not ListViewItem row) return false;
        return PlaybackFollow.IsShown(row.TransformToVisual(list).TransformPoint(default).Y, row.ActualHeight, list.ActualHeight);
    }

#if DEBUG
    /// <summary>控制通道的 state 讀（W§11.97）：正在播的那一句、看不看得到、「回到播放位置」出現了沒</summary>
    public (long? Playing, bool? Shown, bool Away) DebugFollow =>
        (currentId, currentId is long id && list.IsLoaded ? IsShown(id) : null, returnToPlaying.Visibility == Visibility.Visible);
#endif

    // MARK: 一段

    /// <summary>這一段前面（最後一段還有後面）的麥克風暫停（R116.7）：時間欄跟段落對齊</summary>
    FrameworkElement WithPauses(Segment segment, FrameworkElement row)
    {
        var before = pausesBefore.GetValueOrDefault(segment) ?? [];
        var after = visible.Count > 0 && ReferenceEquals(segment, visible[^1]) ? pausesAfter : [];
        if (before.Count == 0 && after.Count == 0) return row;
        var panel = new StackPanel();
        foreach (var pause in before) panel.Children.Add(MicPauseRow.Make(pause, 58, 14, new Thickness(10, 4, 10, 4)));
        panel.Children.Add(row);
        foreach (var pause in after) panel.Children.Add(MicPauseRow.Make(pause, 58, 14, new Thickness(10, 4, 10, 4)));
        return panel;
    }

    FrameworkElement Row(Segment segment, out RowParts? parts)
    {
        parts = null;
        var d = detail!;
        var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(6) };
        // 時間、說話者的欄寬跟著文字大小（R59.2），放大時不會被擠掉
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Ui.C(58)) });
        // 說話者欄放頭像加名字（M§58.2），比原本寬一點（同 Mac 的 72 → 96）
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(d.Speakers.Count > 0 || segment.Speaker is not null ? Ui.C(104) : 0) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // 滑過時右邊的「⋯」（R160.16）：沒顯示時透明、照樣佔位，列寬不跳
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (segment.LowConfidence) ToolTipService.SetToolTip(grid, L.T("辨識信心低，建議對照錄音確認"));
        // 正在播放的那一段，時間點用強調色（M§101.2、R127.4）；其他段灰字
        var time = (FrameworkElement)Ui.Time(TimeFormat.String(segment.Start), host.Player.IsLoaded ? s => host.Player.Seek(s) : null, segment.Start, Ui.C(13),
            active: segment.Id == currentId);
        time.HorizontalAlignment = HorizontalAlignment.Right;
        // 時間、說話者對齊第一行（同 Mac 的 firstTextBaseline）：預設是上下置中，長的段落、有校正建議時會對不齊
        time.VerticalAlignment = VerticalAlignment.Top;
        // 每播一句、搜尋、換主題都重建看得到的那幾列：焦點在列裡的按鈕上時給新的同一顆（design-windows §11.91）
        var rowId = $"transcript.row:{segment.Id?.ToString() ?? segment.Start.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        if (time is Control timeButton) Reuse.Same(timeButton, rowId + "/time");
        grid.Children.Add(time);
        Mark(grid, time, segment);
        if (segment.Id is not null && segment.Id == editingId) editorRow = (grid, time, EditorLook(segment));
        // 標成重點的句子（R8.5、M§74）：星號放在時間欄左邊的內距，跟第一行對齊
        if (segment.Id is long markedId && d.Bookmarks.Any(b => d.BookmarkSegmentId(b.Time) == markedId))
        {
            var star = new FontIcon
            {
                Glyph = "\uE735", FontSize = Ui.C(10), Foreground = Ui.Celadon, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-9, Ui.C(4), 0, 0),
            };
            ToolTipService.SetToolTip(star, L.T("已標記"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(star, L.T("已標記"));
            grid.Children.Add(star);
        }
        if (segment.Speaker is int idx)
        {
            // 頭像加名字（M§58.2、R83.2）：名字太長時切掉，頭像一直看得到
            var avatar = Ui.Avatar(d.SpeakerName(idx) ?? "", Ui.Speaker(idx), Ui.C(18), idx == d.SelfIdx);
            avatar.VerticalAlignment = VerticalAlignment.Center;
            var speaker = new HyperlinkButton
            {
                Content = Ui.FollowForeground(Ui.Split(avatar, Ui.Text(d.SpeakerName(idx) ?? "", Ui.C(13), bold: true, color: Ui.Speaker(idx), wrap: false), 6)), Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(speaker, d.SpeakerName(idx) ?? "");
            ToolTipService.SetToolTip(speaker, L.T("點一下重新命名這位說話者"));
            // 重新命名說話者（R160.2）：會議頁上方的名字、「+N」也打開同一個對話框
            speaker.Click += (_, _) => { if (detail is { } current) _ = Dialogs.RenameSpeaker(window, current, idx); };
            Reuse.Same(speaker, rowId + "/speaker");   // 改了名字也是同一顆
            Grid.SetColumn(speaker, 1);
            grid.Children.Add(speaker);
        }
        // 右鍵點在哪個字上（R183.1）；鍵盤打開的、「⋯」、空白的地方是 null，從句子的開頭播
        ClickedWord? word = null;
        var menu = RowMore.Context(m => FillMenu(m, segment, word));
        TextBlock? text = null;
        FrameworkElement body = segment.Id == editingId ? Editor(segment) : Text(segment, menu, out text);
        Grid.SetColumn(body, 2);
        grid.Children.Add(body);
        grid.ContextFlyout = menu;
        // 滑過這一句時右邊出現「⋯」，內容同右鍵（R160.16，同紀錄的條目）；正在改的那一句不放
        if (text is { } shown)
        {
            // 有 ContextFlyout 的元件收不到 ContextRequested（平台先開了選單，2027-01-01 虛擬機）：記右鍵點、長按的位置，選單關掉就忘掉；鍵盤打開的沒有這兩個
            grid.AddHandler(UIElement.RightTappedEvent, new RightTappedEventHandler((_, e) => word = WordAt(shown, e.GetPosition(shown))), true);
            grid.AddHandler(UIElement.HoldingEvent, new HoldingEventHandler((_, e) => word = WordAt(shown, e.GetPosition(shown))), true);
            menu.Closed += (_, _) => word = null;
            var cover = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            Grid.SetColumn(cover, 1);
            Grid.SetColumnSpan(cover, 2);
            grid.Children.Add(cover);
            var more = Reuse.Same(RowMore.Button(m => FillMenu(m, segment)), rowId + "/more");
            more.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(more, 3);
            grid.Children.Add(more);
            RowMore.Attach(grid, more);
            AttachClicks(grid, segment, shown, more);
            parts = new(segment, grid, time, shown, cover);
        }
        Reuse.SameAll(grid, rowId);   // 校正建議的「接受」「忽略」「還原」
        return grid;
    }

    FrameworkElement Text(Segment segment, MenuFlyout menu, out TextBlock text)
    {
        // 精簡（R96）：顯示精簡版的文字，不標校正建議、搜尋（校正、搜尋對的是原文）；改過的句子沒有精簡版，照原文
        string? clean = CleanShown && segment.Id is long cleanId && detail!.CleanLines.TryGetValue(cleanId, out var cleanText) ? cleanText : null;
        var corrections = clean is null && segment.Id is long id && detail!.CorrectionsBySegment.TryGetValue(id, out var list) ? list : [];
        text = Ui.Text(clean ?? segment.Text, Ui.C(14), select: true);
        text.Language = Ui.ContentLanguage(Language);
        // 可以選取的文字有自己的右鍵選單（只有拷貝、全選），會蓋掉這一段的選單：文字上按右鍵也開這一段的（裡面有「拷貝」）
        text.ContextFlyout = menu;
        // 待確認的校正建議：原文加底色；搜尋到的字也加底色
        foreach (var c in corrections.Where(c => c.Status == "pending"))
        {
            var at = segment.Text.IndexOf(c.Original, StringComparison.Ordinal);
            if (at >= 0) text.TextHighlighters.Add(Highlighter(at, c.Original.Length, Microsoft.UI.ColorHelper.FromArgb(52, 0xB9, 0x7F, 0x06)));
        }
        var q = clean is null ? search.Text.Trim() : "";
        // 目前跳到的那一段底色深一點（R111.3）
        var current = segment.Id is long sid && matchCursor < matches.Count && matches[matchCursor] == sid;
        if (q.Length > 0)
            for (var at = segment.Text.IndexOf(q, StringComparison.CurrentCultureIgnoreCase); at >= 0; at = segment.Text.IndexOf(q, at + q.Length, StringComparison.CurrentCultureIgnoreCase))
                text.TextHighlighters.Add(Highlighter(at, q.Length, Microsoft.UI.ColorHelper.FromArgb((byte)(current ? 170 : 90), 0xB9, 0x7F, 0x06)));
        // 雙擊進編輯（R105.4）：可以選取的文字自己吃掉雙擊（選一個詞），要連處理過的也收。按著 Ctrl、Shift、Alt 的是選取、從那個字播
        text.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler((_, _) =>
        {
            if (!Down(Windows.System.VirtualKey.Control) && !Down(Windows.System.VirtualKey.Shift) && !Down(Windows.System.VirtualKey.Menu)) StartEdit(segment);
        }), true);
        var panel = Ui.Column(4, text);
        foreach (var c in corrections) panel.Children.Add(CorrectionLine(c));
        return panel;
    }

    static TextHighlighter Highlighter(int start, int length, Windows.UI.Color color)
    {
        // 字的顏色要給：預設是黑色，深色模式下標起來的字幾乎看不見（2026-10-22 介面巡檢）
        var h = new TextHighlighter { Background = new SolidColorBrush(color), Foreground = Ui.Primary };
        if (Ui.HighContrast)
        {
            // 對比主題：反白的底、反白的字（系統色成對用）
            h.Background = Ui.SystemBrush(Windows.UI.ViewManagement.UIElementType.Highlight);
            h.Foreground = Ui.SystemBrush(Windows.UI.ViewManagement.UIElementType.HighlightText);
        }
        h.Ranges.Add(new TextRange(start, length));
        return h;
    }

    UIElement CorrectionLine(Correction c)
    {
        var meeting = detail!.Meeting.Id!.Value;
        // 一句可能有好幾條「忽略」「接受」：以那一條為鍵（design-windows §11.91）。接受、還原是同一個 id：按了之後焦點在同一條的另一顆
        Control Keyed(Control link, string action) => c.Id is long key ? Reuse.Same(link, $"transcript.fix:{key}{action}") : link;
        if (c.Status == "accepted")
            return Ui.Row(8, Ui.Text(L.F("已改成「%@」（原本是「%@」）", c.Suggestion, c.Original), Ui.C(12), color: Ui.Secondary),
                Keyed(Ui.Link(L.T("還原"), () => { if (c.Id is long id) host.Controller.RevertCorrection(meeting, id); }), ""));
        return Ui.Bar(Ui.Text(L.F("「%@」→「%@」", c.Original, c.Suggestion), Ui.C(12), bold: true, wrap: false), Ui.Text(c.Reason, Ui.C(12), color: Ui.Secondary, maxLines: 2),
            Ui.Row(8, Keyed(Ui.Link(L.T("忽略"), () => { if (c.Id is long id) host.Controller.RejectCorrection(meeting, id); }), "/reject"),
                Keyed(Ui.Link(L.T("接受"), () => { if (c.Id is long id) host.Controller.AcceptCorrection(meeting, id); }), "")));
    }

    /// <summary>一句的選單：右鍵和滑過時的「⋯」同一份（R160.16），打開時才建。word：右鍵點在哪個字上</summary>
    void FillMenu(MenuFlyout menu, Segment segment, ClickedWord? word = null)
    {
        menu.Items.Clear();
        if (IsSelected(segment) && SelectedSegments is { Count: > 1 } chosen)
        {
            FillSelectedMenu(menu, chosen);
            return;
        }
        var play = Ui.Item(L.T("從這裡播放"), () => Play(segment, word), enabled: host.Player.IsLoaded);
        menu.Items.Add(word is null ? play : MenuLook.Hint(play, L.T("Alt＋點一下")));
        // 同「拆成兩句…」「刪除這句」用「句」（R160.8）
        menu.Items.Add(Ui.Item(L.T("編輯這一句"), () => StartEdit(segment, fromMenu: true)));
        menu.Items.Add(Ui.Item(L.T("拷貝"), () => Copy.Text(DisplayText(segment))));
        if (segment is { Id: long pick, Kind: "final" } && !IsSelected(segment))
            menu.Items.Add(MenuLook.Hint(Ui.Item(selection.IsOn ? L.T("加入選取") : L.T("選取多句"), () => StartSelecting(pick), glyph: "\uE762"), L.T("Ctrl＋點一下")));
        // 標成重點（R8.5）：用重點標記；落在這一句的標記都算
        if (segment.Id is long markId && detail is { Meeting.Id: long markMeeting } md)
        {
            var marks = md.Bookmarks.Where(b => b.Id is not null && md.BookmarkSegmentId(b.Time) == markId).Select(b => b.Id!.Value).ToList();
            menu.Items.Add(marks.Count == 0
                ? Ui.Item(L.T("標記重點"), () => host.Controller.AddBookmark(markMeeting, segment.Start, Bookmark.SentenceLabel(segment.Text)), glyph: "\uE734")
                : Ui.Item(L.T("取消重點"), () => { foreach (var mark in marks) host.Controller.DeleteBookmark(markMeeting, mark); }, glyph: "\uE735"));
        }
        if (segment.Id is long id && segment.Kind == "final")
        {
            var d = detail!;
            var meeting = d.Meeting.Id!.Value;
            menu.Items.Add(new MenuFlyoutSeparator());
            // 改這句的說話者（M§24.3、R23.2）：有辨識說話者才有
            if (d.Speakers.Count > 0)
            {
                menu.Items.Add(Ui.Item(L.T("拆成兩句…"), () =>   // R70
                {
                    EndSelection();
                    _ = Dialogs.SplitSegment(window, d, segment);
                }));
                menu.Items.Add(SpeakerChoices(L.T("這句是誰說的"), [id], segment.Speaker));
                var run = d.SpeakerRun(id);
                if (run.Count > 1) menu.Items.Add(SpeakerChoices(L.F("這段連續的話是誰說的（%lld 句）", run.Count), run, segment.Speaker));
            }
            // 分割會議（R90、M§64）：第一句之前沒有東西，不能從第一句分
            if (d.Segments.FirstOrDefault(s => s.Kind == "final")?.Id != id)
                menu.Items.Add(Ui.Item(L.T("從這裡分成兩場…"), () => _ = window.ConfirmSplitMeeting(meeting, segment)));
            // 復原最近一次說話者的調整、刪除（R44.4、R89）：有東西可復原才出現，放在刪除前面（R160.8）
            if (d.SpeakerUndoLabel is { } label)
                menu.Items.Add(Ui.Item(L.F("復原：%@", label), () => host.Controller.UndoSpeakerEdit(meeting), icon: Symbol.Undo));
            // 刪除這句（R89、M§63）：不用確認，可以復原（D171）；沒辨識說話者的會議也有。放最後、前面分隔線（R160.8；
            // 第一句、沒辨識說話者時上面已經是分隔線，不再加一條）
            if (menu.Items[^1] is not MenuFlyoutSeparator) menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Ui.DangerItem(L.T("刪除這句"), () => host.Controller.DeleteSegment(meeting, id)));
            // 這句的說話者說的所有句子（R171.1、M§144）：只有一位說話者、這句沒有說話者時不放
            if (segment.Speaker is int speaker && d.CanDeleteLines(speaker))
                menu.Items.Add(Ui.DangerItem(L.F("刪除「%@」說的所有句子…", d.Speakers[speaker]), () => _ = window.ConfirmDeleteSpeakerSegments(d, speaker)));
        }
    }

    MenuFlyoutSubItem SpeakerChoices(string title, List<long> ids, int? current)
    {
        var sub = new MenuFlyoutSubItem { Text = title };
        foreach (var item in SpeakerItems(ids, current)) sub.Items.Add(item);
        return sub;
    }

    IEnumerable<MenuFlyoutItemBase> SpeakerItems(List<long> ids, int? current)
    {
        var meeting = detail!.Meeting.Id!.Value;
        void Reassign(int? to)
        {
            // 改的是選起來的那幾句：做完就結束選取（不能改的時候留著）
            if (host.Controller.ReassignSegments(meeting, ids, to) && selection.Ids.SetEquals(ids)) EndAfterMenu();
        }
        foreach (var idx in detail.Speakers.Keys.Order().Where(k => k != current)) yield return Ui.Item(detail.SpeakerName(idx) ?? "", () => Reassign(idx));
        yield return new MenuFlyoutSeparator();
        yield return Ui.Item(L.T("新的說話者"), () => Reassign(null));
    }

    // MARK: 單段編輯（草稿存資料庫，M§21.15、R20.6）

    FrameworkElement Editor(Segment segment)
    {
        // 同彈窗的框（R106.4）：字照會議內容的文字大小，按鈕小一號
        var box = Sheet.Field(new TextBox { Text = edit.Text, AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, Language = Ui.ContentLanguage(Language) });
        box.FontSize = Ui.C(14);
        // 全部刪掉不是取消（R160.22）：留在編輯，「儲存」停用、滑過寫原因
        // 換主題、文字大小時整格重建：焦點在按鈕上時給新的同一顆（design-windows §11.91）
        Button save = null!;
        save = Reuse.Same(Sheet.Pill(L.T("儲存"), Sheet.Kind.Primary, compact: true, click: () => SaveEdit(InlineEditor.How(save))), "transcript.editor.save");
        save.IsEnabled = !edit.IsEmpty;
        var saveHost = Ui.Reasoned(save, L.T("這一段不能是空的"));
        box.TextChanged += (_, _) =>
        {
            edit.Text = box.Text;
            save.IsEnabled = !edit.IsEmpty;
            Ui.SetReason(saveHost, L.T("這一段不能是空的"));
            draftTimer.Stop();
            draftTimer.Start();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { SaveEdit(FocusState.Keyboard); e.Handled = true; }
            // 游標已經在最前面、最後面時輸入框用不到的方向鍵、Home、End、Page Up、Page Down：不要漏給清單，焦點會跑到別句去
            else if (e.Key is >= Windows.System.VirtualKey.PageUp and <= Windows.System.VirtualKey.Down) e.Handled = true;
        };
        // 換了說話者、深淺色重建時，焦點原本在框裡就還給它
        // 背景時重建過、還沒還到的也算（每次都是新的框，Reuse.ForgetPendingFocus）
        var pending = editorBox is { } previous ? Reuse.ForgetPendingFocus(previous) : FocusState.Unfocused;
        var focus = focusEditor || pending != FocusState.Unfocused || editorBox is { } old && old.FocusState != FocusState.Unfocused;
        focusEditor = false;
        editorBox = box;
        box.SelectionStart = box.Text.Length;
        // 視窗在背景時（設定視窗改文字大小）不叫到前面，等回來再還（Reuse.RestoreFocusWhenPlaced）
        if (focus) Reuse.RestoreFocusWhenPlaced(window, box, FocusState.Programmatic);
        Button cancel = null!;
        cancel = Reuse.Same(Sheet.Pill(L.T("取消"), compact: true, click: () => CancelEdit(InlineEditor.How(cancel))), "transcript.editor.cancel");
        var buttons = Ui.Row(8, cancel, saveHost);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        return InlineEditor.EscapeCancels(Ui.Column(6, box, buttons), () => CancelEdit(FocusState.Keyboard));
    }

    /// <summary>fromMenu：右鍵「編輯這一句」，不是雙擊</summary>
    void StartEdit(Segment segment, bool fromMenu = false)
    {
        if (Busy)
        {
            window.ShowNotice(L.T("正在處理這場會議，完成後才能編輯逐字稿"));
            return;
        }
        // 選取中從選單編輯就結束選取
        EndSelection();
        // 已經在改這一句了、別句改到一半：不重來、不換過去
        if (editingId is not null && (editingId == segment.Id || KeepsUnsavedEdit(fromMenu))) return;
        edit.Start(segment.Text);
        editingId = segment.Id;
        (editorRow, focusEditor) = (null, true);
        RefreshEditing();
    }

    /// <summary>換了正在改的那一句：精簡版時，整句都是贅字的那句改完就不列了</summary>
    void RefreshEditing()
    {
        if (CleanShown) Rebind();
        else RefreshRows();
    }

    /// <summary>
    /// 有一句改到一半還沒存：打的字不能不見，說是哪一句（R105.4）。沒打字的不用留。
    /// show：帶到那一句（可能捲遠了、被說話者篩選藏起來）；雙擊也可能是在選詞、拷貝，不動畫面
    /// </summary>
    bool KeepsUnsavedEdit(bool show)
    {
        if (!edit.Changed || detail?.Segments.FirstOrDefault(s => s.Id == editingId) is not { Id: long id } other)
        {
            ClearDraft();
            return false;
        }
        window.ShowNotice(L.F("%@ 那一句改到一半，先儲存或取消", TimeFormat.String(other.Start)));
        if (show) Flash(id);
        return true;
    }

    void SaveEdit(FocusState how)
    {
        if (editingId is not long id || edit.IsEmpty) return;
        ReturnToRow(how);
        ClearDraft();
        editingId = null;
        if (edit.TextToSave is { } text) host.Controller.UpdateSegment(detail!.Meeting.Id!.Value, id, text);
        else RefreshEditing();
    }

    void CancelEdit(FocusState how)
    {
        ReturnToRow(how);
        ClearDraft();
        editingId = null;
        RefreshEditing();
    }

    /// <summary>
    /// 關掉這一句的編輯（存了、取消了）時焦點在框、按鈕上：給這一句那一列（ListViewItem，一直是同一個，接著用上下鍵走），照怎麼關的（鍵盤的話焦點框照樣在）。
    /// 不然拆掉框後焦點跑到「播放」，接著按空白鍵就開始播（design-windows §11.91）。存的時候要等重讀會議才拆掉框，所以先給
    /// </summary>
    void ReturnToRow(FocusState how)
    {
        if (editingId is not long id || editorRow is not { } row || row.Row.XamlRoot is not { } xaml
            || FocusManager.GetFocusedElement(xaml) is not DependencyObject focused || !Reuse.IsInside(row.Row, focused)) return;
        if (lines.FirstOrDefault(l => l.Segment.Id == id) is { } line && list.ContainerFromItem(line) is ListViewItem item) Reuse.Give(item, how);
    }

    void ClearDraft()
    {
        draftTimer.Stop();
        if (detail is not null) host.Controller.DeleteDrafts(detail.Meeting.Id!.Value, "segment:");
    }

    public void FlushDraft()
    {
        draftTimer.Stop();
        SaveDraft();
    }

    /// <summary>跟原本一樣（剛開始編輯、改回原樣）就不留草稿</summary>
    void SaveDraft()
    {
        if (editingId is not long id || detail is null) return;
        host.Controller.SaveDraft(detail.Meeting.Id!.Value, $"segment:{id}", edit.Changed ? edit.Text : "");
    }

    /// <summary>上次沒存的編輯：回到編輯狀態，內容是草稿</summary>
    void RestoreDraft()
    {
        if (editingId is not null || detail is null) return;
        if (host.Controller.LatestDraft(detail.Meeting.Id!.Value, "segment:") is not var (key, text)) return;
        if (!long.TryParse(key["segment:".Length..], out var id) || detail.Segments.FirstOrDefault(s => s.Id == id) is not { } segment) return;
        edit.Start(segment.Text, draft: text);
        editingId = id;
        (editorRow, focusEditor) = (null, true);
        RefreshEditing();
        Flash(id);
    }
}
