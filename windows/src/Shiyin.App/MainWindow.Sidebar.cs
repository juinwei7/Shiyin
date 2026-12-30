using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;
using Windows.System;

namespace Shiyin.App;

/// <summary>
/// 主視窗：側欄的導覽（M§60.2、R85.1）和收合（R101、design-windows §11.34）。所有會議、人物、詞彙、資料夾的列，段落的收合、
/// 捲動位置和焦點，資料夾在原地展開的最近幾場，資料夾的選單
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>側欄導覽的一列：人物、詞彙（R129），或所有會議（Folder 是 null）、某個資料夾（id，R118）</summary>
    sealed record Scope(bool People, long? Folder, bool Glossary = false);

    string? scopesSignature;

    /// <summary>
    /// 側欄的導覽（M§60.2、R85.1，2026-11-15 照 Mac 改，拿掉 SelectorBar）：搜尋框下面一直有「所有會議」「人物」兩列（圖示、名字、數量），
    /// 下面是資料夾，最後是下面那一段的標題（選的那一項的名字）。點所有會議回到會議模式，點人物切到人物模式；
    /// 點資料夾是在原地展開、收起最近 5 場（R101、design-windows §11.34），只看它要用展開後的「顯示全部」。
    /// 「資料夾」一段一直顯示，標題右邊「+」建空的資料夾（R104、design-windows §11.37），可以收起（定期會議 D177 拿掉）。垃圾桶裡、搜尋中不顯示（搜尋的結果是會議）。名字、數量沒變時只換選取，不重建（滑鼠停留、鍵盤焦點不會跳）
    /// </summary>
    void BuildFolders()
    {
        var hidden = State.ShowTrash || State.SearchActive;
        folders.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        // 垃圾桶裡：說明和「清空垃圾桶…」，垃圾桶是空的時停用（R88.3）
        trashHeader.Visibility = State.ShowTrash && !State.SearchActive ? Visibility.Visible : Visibility.Collapsed;
        emptyTrash.IsEnabled = State.Trash.Count > 0;
        if (hidden) return;
        var people = State.Sidebar == SidebarMode.People;
        var all = State.Folders;
        var tree = State.FolderTree;
        var collapsed = SidebarCollapse.Collapsed(host.Settings);
        var expanded = SidebarCollapse.Expanded(host.Settings);
        // 在原地展開的資料夾：裡面的會議也要算進樣子（改名、新的會議）
        var peeks = new Dictionary<string, List<MeetingRow>>();
        foreach (var (id, _, _) in all)
            if (expanded.Contains(SidebarCollapse.FolderKey(id))) peeks[SidebarCollapse.FolderKey(id)] = SidebarCollapse.PeekRows(State.Meetings, id);
        // 「資料夾」那一段的順序（R103.2）：同一層照拖曳排過的 sidebarOrder，新的在後面；子資料夾接在上層底下（R153.3）
        var layout = SidebarDrag.Tree(host.Settings, tree);
        var glossaryCount = host.Db.Glossary().Count;
        var signature = string.Join('\u001F', [State.Meetings.Count.ToString(), State.People.Count.ToString(), glossaryCount.ToString(), Ui.ThemeKey, "order",
            .. layout.Select(x => $"{x.Folder.Id}\u001E{x.Level}\u001E{tree.Parent(x.Folder.Id)}"),
            .. all.Select(f => $"{f.Id}\u001E{f.Name}\u001E{f.Count}\u001E{(State.RuleFor(f.Id) is { } rule ? RuleTip(rule) : "")}\u001E{SharedSignature(f.Id)}"),
            "collapsed", collapsed.Contains("folders").ToString(), collapsed.Contains("shared").ToString(),
            .. host.Controller.SharedWithMe.Select(i => $"{i.Id}\u001E{i.Title}\u001E{i.From.Display}\u001E{i.Meeting?.MeetingDate}\u001E{i.IsNew}\u001E{i.ImportedVersion}"),
            .. peeks.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "\u001E" + p.Value.Count + "\u001E" + string.Join('\u001E',
                p.Value.Take(SidebarCollapse.PeekCount).Select(r => $"{r.Id}\u001D{r.Meeting.DisplayTitle}\u001D{r.Meeting.MeetingDate}\u001D{r.Meeting.Language}")))]);
        if (signature != scopesSignature)
        {
            scopesSignature = signature;
            updatingSelection = true;
            var place = KeepPlace(scopes);
            scopes.Items.Clear();
            peekViews.Clear();
            sharedViews.Clear();
            scopes.Items.Add(ScopeRow(L.T("所有會議"), State.Meetings.Count, new Scope(false, null), new SymbolIcon(Symbol.AllApps)));
            scopes.Items.Add(ScopeRow(L.T("人物"), State.People.Count, new Scope(true, null), new SymbolIcon(Symbol.People)));
            // 詞彙表（R129、M§103）：同一種列，下面的列表照舊是會議；「詞彙」在字串表是輸入框的 Term，英文另外給
            scopes.Items.Add(ScopeRow(MeetingLanguages.Ui("詞彙", "Glossary"), glossaryCount, new Scope(false, null, true), new FontIcon { Glyph = "\uE82D", FontSize = 18 }));
            // 「資料夾」一段（R101.3）：一直顯示，標題右邊「+」建空的資料夾（R104）
            {
                var open = !collapsed.Contains("folders");
                scopes.Items.Add(SectionItem("folders", L.T("資料夾"), open, trailing: NewFolderButton()));
                if (open)
                {
                    // 還沒有任何資料夾：一行說明（R104.2）
                    if (all.Count == 0)
                    {
                        var none = new ListViewItem
                        {
                            Content = Ui.Text(L.T("按 + 新增資料夾"), 13, color: Ui.Secondary, wrap: false), IsEnabled = false, IsTabStop = false,
                            MinHeight = 30, Padding = new Thickness(16, 0, 12, 0),
                        };
                        AutomationProperties.SetName(none, L.T("按 + 新增資料夾"));
                        scopes.Items.Add(none);
                    }
                    var byId = all.ToDictionary(f => f.Id);
                    // 子資料夾（R153.3、M§128.3）：排在上層底下、每一層縮排；展開時先列子資料夾、再列這一層最近的 5 場，收起時子資料夾一起藏起來
                    void AddFolders(long? parent, int level)
                    {
                        foreach (var (record, _) in layout.Where(x => tree.Parent(x.Folder.Id) == parent))
                        {
                            var folder = record.Id;
                            if (!byId.TryGetValue(folder, out var info)) continue;
                            var key = SidebarCollapse.FolderKey(folder);
                            var rows = peeks.GetValueOrDefault(key);
                            // 有自動加入條件的資料夾右下角一個小齒輪（同 Mac 的 folder.badge.gearshape），滑過去看條件（M§72）
                            var name = info.Name;
                            var path = tree.PathText(folder);
                            var rule = State.RuleFor(folder);
                            // 共用資料夾（R151.2、M§126.2）：名稱旁邊灰色的小 People，滑過去看誰建立的、幾位成員
                            var sharing = State.FolderSharing(folder);
                            // 會議拖到這裡＝移進去；從檔案總管拖來的錄音＝匯入到這個資料夾（R103.3），共用資料夾不收（同看著共用資料夾時匯入，R151.2）；
                            // 別的資料夾拖到中間＝放進去（R153.4）
                            var drop = new RowDrop(key, ids => host.Controller.MoveToFolder(ids, folder), L.F("移到「%@」", path),
                                sharing != 0 ? null : files => ImportInto(files, folder), sharing != 0 ? null : L.F("匯入到「%@」", path)) { Folder = folder };
                            var row = FolderRow(name, info.Count, new Scope(false, folder), key, rows is not null, rule is null ? null : RuleBadge, drop,
                                menu => FillFolderMenu(menu, folder), () => FolderRename(folder), () => FolderDelete(folder), sharing != 0, level);
                            var tip = string.Join("\n", new[] { sharing != 0 ? host.Controller.SharedFolderHelp(folder) : null, rule is null ? null : RuleTip(rule) }.OfType<string>());
                            if (tip.Length > 0) ToolTipService.SetToolTip(row, tip);
                            scopes.Items.Add(row);
                            if (rows is null) continue;
                            AddFolders(folder, level + 1);
                            // 「顯示全部 N 場」照這個資料夾連子資料夾的場數（只看它時列出的就是這些；會議大多在子資料夾時也要有入口）
                            var inTree = tree.WithDescendants(folder);
                            var total = State.Meetings.Count(m => m.Meeting.FolderId is long f && inTree.Contains(f));
                            AddPeek(rows, key, () => State.ShowMeetings(folder), sharing != 0 ? folder : null, level, tree.HasChildren(folder), total);
                        }
                    }
                    AddFolders(null, 0);
                }
            }
            // 「與我分享」（R125.5、M§99.4）：資料夾那一段下面，有東西時才出現
            if (host.Controller.SharedWithMe.Count > 0)
            {
                var open = !collapsed.Contains("shared");
                scopes.Items.Add(SectionItem("shared", L.T("與我分享"), open, top: 12));
                if (open) foreach (var item in host.Controller.SharedWithMe) scopes.Items.Add(SharedRow(item));
            }
            updatingSelection = false;
            place();
        }
        SyncScopeSelection();
        // 標題：「所有會議」（或資料夾的名稱），分組時接「・依月份」；人物模式沒有「顯示方式」
        // 下面只放資料夾以外的會議時叫「其他會議」（R101.6）
        var scope = State.FolderFilter is long current ? State.FolderPathText(current) : State.ListShowsOthersOnly ? L.T("其他會議") : L.T("所有會議");
        var grouping = State.EffectiveGrouping;
        sectionTitle.Text = people ? L.T("人物") : grouping == MeetingGrouping.None ? scope : scope + "・" + grouping.Label();
        // 名稱是收合的按鈕（R101）：會議列表（人物模式是人物列表）收起時只剩這一行
        var sectionKey = people ? "people" : "meetings";
        var sectionOpen = !collapsed.Contains(sectionKey);
        AutomationProperties.SetName(sectionToggle, sectionTitle.Text);
        AutomationProperties.SetAutomationId(sectionToggle, "section:" + sectionKey);
        if (sectionOpenShown != sectionOpen)
        {
            sectionOpenShown = sectionOpen;
            sectionChevron.Glyph = sectionOpen ? ChevronDown : ChevronRight;
            UpdateSectionChevron();
            AutomationProperties.SetItemStatus(sectionToggle, sectionOpen ? L.T("已展開") : L.T("已收起"));
            ToolTipService.SetToolTip(sectionToggle, sectionOpen ? L.T("收起這一段") : L.T("展開這一段"));
        }
        viewOptions.Visibility = people ? Visibility.Collapsed : Visibility.Visible;
        StyleViewOptions(viewOptions);
        UpdateSharedOthersBar(!people && sectionOpen);
        var filtering = !people && sectionOpen && State.Filter.IsActive;
        filterBar.Visibility = filtering ? Visibility.Visible : Visibility.Collapsed;
        filterText.Text = filtering ? L.F("篩選：%@", State.FilterSummary) : "";
        filterEmpty.Visibility = filtering && State.FilteredMeetings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 側欄的選取跟著 State：人物、資料夾或所有會議；一樣時不動。只看某個資料夾時（「顯示全部」）
    /// 那一列照舊是選到的樣子。展開的會議的「選到」樣子也在這裡換（R101）
    /// </summary>
    void SyncScopeSelection()
    {
        StylePeeks();
        var current = State.Sidebar switch
        {
            SidebarMode.People => new Scope(true, null),
            SidebarMode.Glossary => new Scope(false, null, true),
            _ => new Scope(false, State.FolderFilter),
        };
        var selected = scopes.Items.OfType<ListViewItem>().FirstOrDefault(i => i.Tag is Scope s && s == current);
        if (ReferenceEquals(scopes.SelectedItem, selected)) return;
        var was = updatingSelection;
        updatingSelection = true;
        scopes.SelectedItem = selected;
        updatingSelection = was;
    }

    string RuleTip(FolderRule rule) => Organizing.RuleSummary(rule, State.People, State.Templates);

    // MARK: 收合（R101、design-windows §11.34）

    const string ChevronDown = "\uE70D";
    const string ChevronRight = "\uE76C";
    /// <summary>側欄每一列圖示的寬度（SymbolIcon 20）：展開的會議留這個空位，名稱跟資料夾名稱對齊</summary>
    const double IconWidth = 20;
    /// <summary>資料夾圖示上的小標記：自動加入的條件（齒輪，右下角）</summary>
    const string RuleBadge = "\uE713";
    const string FolderGlyph = "\uE8B7";
    const string FolderOpenGlyph = "\uE838";

    static FontIcon ChevronIcon(bool expanded, Brush? color = null)
    {
        var icon = new FontIcon { Glyph = expanded ? ChevronDown : ChevronRight, FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
        if (color is not null) icon.Foreground = color;
        return icon;
    }

    /// <summary>
    /// 資料夾的圖示（R101.2）：收起時關著的資料夾（Segoe Fluent 的 Folder E8B7）、展開時打開的資料夾（FolderOpen E838）。
    /// 有自動加入條件的資料夾右下角一個小齒輪（M§72），放在側欄底色的小圓上，不跟資料夾的線疊在一起
    /// </summary>
    static FrameworkElement FolderIcon(bool open, string? badge, out FontIcon folder)
    {
        folder = new FontIcon { Glyph = open ? FolderOpenGlyph : FolderGlyph, FontSize = 20 };
        var grid = new Grid { Width = IconWidth, Height = 20, Children = { folder } };
        if (badge is null) return grid;
        var mark = new FontIcon
        {
            Glyph = badge, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        grid.Children.Add(new Border
        {
            Width = 13, Height = 13, CornerRadius = new CornerRadius(6.5), Child = mark, Background = Ui.SidebarColor,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -4, -4),
        });
        return grid;
    }

    /// <summary>展開的會議：哪一場、標題、框（對比主題時選到的樣子）、「⋯」重新判斷要不要顯示</summary>
    sealed record PeekView(long Id, SidebarItem Item, TextBlock Title, Border Frame, Action UpdateMore, TextBlock Status, TextBlock Percent, Ellipse Dot)
    {
        public bool? Selected { get; set; }
        /// <summary>現在顯示的整句狀態：變了才重設</summary>
        public string Note { get; set; } = "";
    }

    readonly List<PeekView> peekViews = [];
    /// <summary>「與我分享」的列：分享的 id、那一列、「⋯」重新判斷要不要顯示</summary>
    sealed record SharedView(string Id, SidebarItem Item, Action UpdateMore)
    {
        public bool? Selected { get; set; }
    }
    readonly List<SharedView> sharedViews = [];
    /// <summary>用鍵盤收合、展開時焦點所在那一列的 AutomationId 和焦點的樣子：清單重建、選取換了之後找回來</summary>
    string? pendingFocus;
    FocusState pendingFocusState = FocusState.Keyboard;

    void ToggleSection(string key)
    {
        RememberFocus();
        RememberScroll();
        SidebarCollapse.SetSection(host.Settings, key, !SidebarCollapse.IsSectionExpanded(host.Settings, key));
    }

    void SetRow(string key, bool expanded)
    {
        RememberFocus();
        RememberScroll();
        SidebarCollapse.SetRow(host.Settings, key, expanded);
    }

    /// <summary>收合前兩個清單捲到哪裡：清單重建後會回到最上面，排好版後捲回來（不然展開下面的資料夾時那一列被捲走）</summary>
    (double Scopes, double List)? pendingScroll;

    void RememberScroll() => pendingScroll = (Scroller(scopes)?.VerticalOffset ?? 0, Scroller(list)?.VerticalOffset ?? 0);

    void RestoreScroll()
    {
        if (pendingScroll is not { } offsets) return;
        pendingScroll = null;
        root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(() =>
        {
            Scroller(scopes)?.ChangeView(null, offsets.Scopes, null, true);
            Scroller(list)?.ChangeView(null, offsets.List, null, true);
        }));
    }

    /// <summary>
    /// 清單整個重建（標題、日期、資料夾變了，別台同步進來）前叫，建好之後叫回傳的那個：停在原來捲到的地方，焦點在某一列上的還給同一列。
    /// 不然 WinUI 捲回最上面、焦點跑到第一列（2026-12-30 虛擬機：鍵盤走到一半，別場整理好、標題換了）。那一列沒了、捲到看不到的地方時照 WinUI 的
    /// </summary>
    Action KeepPlace(ListView view)
    {
        var offset = Scroller(view)?.VerticalOffset ?? 0;
        ListViewItem? focused = null;
        if (root.XamlRoot is { } xamlRoot && FocusManager.GetFocusedElement(xamlRoot) is ListViewItem { FocusState: not FocusState.Unfocused } row
            && view.Items.Contains(row) && RowKey(row) is not null && ShowsRow(view, row)) focused = row;
        var state = focused?.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;
        return () =>
        {
            if (offset > 0)
                root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(() => Scroller(view)?.ChangeView(null, offset, null, true)));
            if (focused is null) return;
            var key = RowKey(focused);
            ListViewItem? Same() => view.Items.OfType<ListViewItem>().FirstOrDefault(i => Equals(RowKey(i), key));
            if (Same() is { } again) Reuse.RestoreFocusWhenPlaced(this, again, state, Same);
        };
    }

    /// <summary>重建之後認得出是同一列的：會議、人物、搜尋結果的 id，其他列的 AutomationId</summary>
    static object? RowKey(ListViewItem row) => row.Tag switch
    {
        PersonOverview person => (typeof(PersonOverview), person.Id),
        SearchHit hit => (typeof(SearchHit), hit.Id),
        long meeting => meeting,
        _ => AutomationProperties.GetAutomationId(row) is { Length: > 0 } id ? id : null,
    };

    /// <summary>這一列現在看得到</summary>
    static bool ShowsRow(ListView view, ListViewItem row)
    {
        if (!row.IsLoaded) return false;
        var top = row.TransformToVisual(view).TransformPoint(default).Y;
        return top + row.ActualHeight / 2 > 0 && top + row.ActualHeight / 2 < view.ActualHeight;
    }

    /// <summary>ListView 範本裡的 ScrollViewer</summary>
    static ScrollViewer? Scroller(DependencyObject element)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            if (child is ScrollViewer viewer) return viewer;
            if (Scroller(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>鍵盤的焦點在側欄的某一列（有 AutomationId）時記下來；滑鼠點的不用（any：滑鼠點的也記）</summary>
    void RememberFocus(bool any = false)
    {
        if (root.XamlRoot is { } xamlRoot && FocusManager.GetFocusedElement(xamlRoot) is Control focused
            && (any ? focused.FocusState != FocusState.Unfocused : focused.FocusState == FocusState.Keyboard)
            && AutomationProperties.GetAutomationId(focused) is { Length: > 0 } id)
            (pendingFocus, pendingFocusState) = (id, focused.FocusState);
    }

    /// <summary>收合後清單重建了：焦點回到同一列（新的列要排好版才拿得到焦點）</summary>
    void RestoreFocus()
    {
        if (pendingFocus is not { } id) return;
        pendingFocus = null;
        root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(() =>
        {
            Control? target = scopes.Items.Concat(list.Items).OfType<ListViewItem>().FirstOrDefault(i => AutomationProperties.GetAutomationId(i) == id);
            if (target is null && id == AutomationProperties.GetAutomationId(sectionToggle)) target = sectionToggle;
            target?.Focus(pendingFocusState);
        }));
    }

    /// <summary>
    /// 段落標題（定期會議、資料夾、分組的每一組）：標題後面一個小箭頭，點標題、Enter、空白鍵切換（R101.1）。
    /// 是 SidebarItem：上下鍵走得到但選不到；UI Automation 是有名字的項目（Invoke、ExpandCollapse）。
    /// trailing：標題右邊的按鈕（「資料夾」的「+」，R104）；點按鈕不會收合（SidebarItem 不管從按鈕來的點擊）
    /// </summary>
    SidebarItem SectionItem(string key, string title, bool expanded, double top = 8, FrameworkElement? trailing = null)
    {
        // 跟列一樣大的灰字、不加粗（R101.4）
        var text = Ui.Text(title, 14, color: Ui.Secondary, wrap: false);
        var chevron = ChevronIcon(expanded, Ui.Tertiary);
        var label = Ui.Row(6, text, chevron);
        label.VerticalAlignment = VerticalAlignment.Center;
        var item = new SidebarItem(() => ToggleSection(key), expanded)
        {
            Content = Ui.FollowForeground<FrameworkElement>(trailing is null ? label : Ui.Bar(label, null, trailing, 4)),
            MinHeight = 28, Padding = new Thickness(12, top, trailing is null ? 12 : 4, 0),
        };
        // 標題不是一列：滑過去沒有底色，箭頭出現（R101.1）。對比主題時照平台（滑過去反白，字是反白的字）
        if (!Ui.HighContrast)
            foreach (var resource in new[] { "ListViewItemBackgroundPointerOver", "ListViewItemBackgroundPressed" })
                item.Resources[resource] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ChevronOnHover(item, chevron, expanded);
        AutomationProperties.SetName(item, title);
        AutomationProperties.SetAutomationId(item, "section:" + key);
        AutomationProperties.SetItemStatus(item, expanded ? L.T("已展開") : L.T("已收起"));
        AutomationProperties.SetHeadingLevel(item, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        ToolTipService.SetToolTip(item, expanded ? L.T("收起這一段") : L.T("展開這一段"));
        return item;
    }

    /// <summary>「資料夾」標題右邊的「+」（R104、design-windows §11.37）：打開新資料夾的對話框，建一個空的資料夾</summary>
    Button NewFolderButton()
    {
        // 細線、灰色、滑過變亮加淡底，跟列的「⋯」對齊（SidebarLook.HeaderIcon，同 Mac 的 SidebarHeaderIcon）
        var button = SidebarLook.HeaderIcon(new Button(), "\uE710");
        ToolTipService.SetToolTip(button, L.T("新資料夾"));
        AutomationProperties.SetName(button, L.T("新資料夾"));
        button.Click += (_, _) => RenameUi(new RenameTarget.NewFolder([]));
        return button;
    }

    /// <summary>段落標題的箭頭：收起來時一直顯示，展開時只在滑過、有鍵盤焦點時出現（位置留著，R101.1）</summary>
    static void ChevronOnHover(Control owner, UIElement chevron, bool expanded)
    {
        if (!expanded) return;
        var hovering = false;
        void Update() => chevron.Opacity = hovering || owner.FocusState == FocusState.Keyboard ? 1 : 0;
        owner.PointerEntered += (_, _) => { hovering = true; Update(); };
        owner.PointerExited += (_, _) => { hovering = false; Update(); };
        owner.GotFocus += (_, _) => Update();
        owner.LostFocus += (_, _) => Update();
        Update();
    }

    /// <summary>每一層子資料夾縮排多少（R153.3、M§128.3：跟展開的會議縮排一樣，16 epx）</summary>
    const double LevelIndent = 16;

    /// <summary>
    /// 資料夾、定期會議的一列（R101.2）：圖示（關著／打開的資料夾）、名字、數量；點一下（Enter、空白鍵、UI Automation 的 Invoke）在原地展開、收起，
    /// 不換下面的列表。只看它的時候（「顯示全部」、右鍵）照舊是選到的樣子（SyncScopeSelection 選它）。
    /// 右鍵和右邊的「⋯」同一份（R100）；F2 重新命名、Delete 刪除、→ 展開、← 收起、Alt+↑／↓ 往上、往下移（R103.2）。
    /// 子資料夾（R153、M§128.3）：level 是第幾層（第一層 0），每一層縮排 16；Alt+← 移到上一層、Alt+→ 移進上面那個同一層的資料夾、
    /// Ctrl+Shift+N 新增子資料夾（Windows 沒有選單列，第三條路是鍵盤）。
    /// 可以拖曳排序，收拖過來的會議、檔案（資料夾）、別的資料夾（排序、拖到中間放進去，R103、R153.4、design-windows §11.36）
    /// </summary>
    SidebarItem FolderRow(string name, int count, Scope scope, string key, bool expanded, string? badge, RowDrop drop, Action<MenuFlyout> fill,
                          Action rename, Func<Task> delete, bool shared = false, int level = 0)
    {
        // 右邊不放場數（R101.4），滑過或選到時「⋯」；場數在無障礙的值
        var more = RowMore.Button(fill);
        more.HorizontalAlignment = HorizontalAlignment.Right;
        var icon = FolderIcon(expanded, badge, out var glyph);
        bool Key(VirtualKey k)
        {
            // Alt+↑／↓：往上、往下移一格（排序；UI Automation 沒有 VoiceOver 的自訂動作，design-windows §11.36）
            if (Down(VirtualKey.Menu) && !Down(VirtualKey.Control) && k is VirtualKey.Up or VirtualKey.Down)
            {
                MoveFolderRow(key, k == VirtualKey.Up ? -1 : 1);
                return true;
            }
            // Alt+←／→：移到上一層、移進上面那個資料夾（R153.4）
            if (Down(VirtualKey.Menu) && !Down(VirtualKey.Control) && k is VirtualKey.Left or VirtualKey.Right && scope.Folder is long moving)
            {
                MoveFolderLevel(moving, k == VirtualKey.Right);
                return true;
            }
            // Ctrl+Shift+N：新增子資料夾（Windows 新資料夾的慣用鍵，R153.1）
            if (Down(VirtualKey.Control) && Down(VirtualKey.Shift) && !Down(VirtualKey.Menu) && k == VirtualKey.N && scope.Folder is long parent)
            {
                NewSubfolderUi(parent);
                return true;
            }
            if (Down(VirtualKey.Control) || Down(VirtualKey.Menu)) return false;
            switch (k)
            {
                case VirtualKey.F2: rename(); return true;
                case VirtualKey.Delete: _ = delete(); return true;
                case VirtualKey.Right: if (!expanded) SetRow(key, true); return true;
                case VirtualKey.Left: if (expanded) SetRow(key, false); return true;
                default: return false;
            }
        }
        // 共用資料夾（R151.2）：名稱旁邊一個灰色的小 People（同其他狀態圖示）
        FrameworkElement label = Ui.Text(name, 14, wrap: false);
        if (shared)
        {
            var people = new FontIcon { Glyph = SharedGlyph, FontSize = 11, Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Center };
            label.VerticalAlignment = VerticalAlignment.Center;
            label = Ui.Row(5, label, people);
        }
        var bar = Ui.Bar(icon, label, more, 10);
        bar.VerticalAlignment = VerticalAlignment.Center;
        bar.Margin = new Thickness(LevelIndent * level, 0, 0, 0);
        // 排序時的插入線（上緣或下緣），伸到整列的寬（子資料夾從縮排的地方開始，看得出是哪一層）
        var line = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Height = 2, RadiusX = 1, RadiusY = 1, Fill = Ui.Celadon, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            Margin = new Thickness(LevelIndent * level - 8, -1, -8, -1),
        };
        var item = new SidebarItem(() => SetRow(key, !expanded), expanded, Key)
        {
            Tag = scope, MinHeight = 36, VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = Ui.FollowForeground(new Grid { Children = { bar, line } }),
        };
        SidebarLook.Row(item);
        AutomationProperties.SetName(item, name);
        AutomationProperties.SetAutomationId(item, "scope:" + key);
        SidebarLook.Status(item, expanded, shared ? L.F("共用資料夾、%@", L.F("%lld 場", count)) : L.F("%lld 場", count));
        // 第幾層（UI Automation 的 Level，從 1）：報讀器唸得出是子資料夾
        AutomationProperties.SetLevel(item, level + 1);
        AutomationProperties.SetHelpText(item, shared ? L.T("按 Alt+↑、Alt+↓ 可以往上移、往下移")
            : L.T("按 Alt+↑、Alt+↓ 可以往上移、往下移，Alt+← 移到上一層，Alt+→ 移進上面那個資料夾，Ctrl+Shift+N 新增子資料夾"));
        item.ContextFlyout = RowMore.Context(fill);
        RowMore.Attach(item, more, () => item.IsSelected);
        // 拖曳排序：拖的是這一列的鍵
        item.DragData = data => BeginItemDrag(data, key);
        item.DropCompleted += (_, _) => EndDrag();
        AttachRowDrop(item, drop with { Glyph = glyph, Line = line, Expanded = expanded });
        return item;
    }

    /// <summary>展開的會議、「顯示全部」「沒有會議」的一列：前面留圖示的空位，名稱跟資料夾名稱對齊；子資料夾裡的再縮排（level，R153.3）</summary>
    static Grid PeekLine(FrameworkElement text, FrameworkElement? right, int level = 0)
    {
        var line = Ui.Bar(new Border { Width = IconWidth }, text, right, 10);
        line.Margin = new Thickness(LevelIndent * level, 0, 0, 0);
        return line;
    }

    /// <summary>
    /// 資料夾、定期會議在原地展開的最近 5 場；連子資料夾的場數（total，沒給就是 rows 的）比列出來的多時，最後一列「顯示全部 N 場」
    /// （下面的列表只看它、含子資料夾，定期會議是打開系列頁）；沒有會議時一列「沒有會議」（R101.2）。子資料夾（R153.3、M§128.3，同 Mac）：
    /// rows 只算直接放在這一層的，子資料夾已經列在上面（hasChildren）時不寫「沒有會議」
    /// </summary>
    void AddPeek(List<MeetingRow> rows, string key, Action showAll, long? sharedFolder = null, int level = 0, bool hasChildren = false, int? total = null)
    {
        // 共用資料夾（R151.3）：最上面一行「還有 N 場是同事放的・在網頁上看」（有這一行時不寫「沒有會議」）
        if (sharedFolder is long shared && SharedOthersItem(shared, key) is { } others) scopes.Items.Add(others);
        else if (rows.Count == 0 && !hasChildren)
        {
            var none = new ListViewItem
            {
                Content = PeekLine(Ui.Text(L.T("沒有會議"), 13, color: Ui.Secondary, wrap: false), null, level), IsEnabled = false, IsTabStop = false,
                MinHeight = 30, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(none, L.T("沒有會議"));
            scopes.Items.Add(none);
            return;
        }
        foreach (var row in rows.Take(SidebarCollapse.PeekCount)) scopes.Items.Add(PeekRow(row, key, level));
        var all = total ?? rows.Count;
        if (all <= Math.Min(rows.Count, SidebarCollapse.PeekCount)) return;
        var text = L.F("顯示全部 %lld 場", all);
        var item = new SidebarItem(() =>
        {
            detailView.FlushDrafts();
            showAll();
        })
        {
            Content = Ui.FollowForeground(PeekLine(Ui.Text(text, 13, color: Ui.Secondary, wrap: false), null, level)), MinHeight = 30,
        };
        SidebarLook.Row(item);
        AutomationProperties.SetName(item, text);
        AutomationProperties.SetAutomationId(item, "showall:" + key);
        scopes.Items.Add(item);
    }

    /// <summary>
    /// 展開的一場：標題、下面一行日期；點了打開（人物模式換回會議、下面的列表不換）。選到時青瓷綠粗體（不用清單的選取：上面的選取是目前的範圍，
    /// 同一場也在下面的列表）；對比主題時粗體加一圈反白顏色的框。右鍵、「⋯」同會議列表（只這一場）
    /// </summary>
    SidebarItem PeekRow(MeetingRow row, string key, int level = 0)
    {
        var id = row.Id;
        var title = Ui.Text(row.Meeting.DisplayTitle, 13, wrap: false);
        title.Language = Ui.ContentLanguage(row.Meeting.MeetingLanguage);
        // 標題下面一行日期，同下面的會議列表（R101.7、GitHub #51，同 Mac）。錄音中、排隊、轉錄、整理、失敗時日期後面接狀態，
        // 錄音中前面加紅點（UpdatePeekStatuses 每秒更新）；完成、待確認不寫狀態
        var (status, percent, info) = StatusLine(row.Meeting.MeetingDate);
        status.Visibility = Visibility.Collapsed;
        var text = Ui.Column(1, title, info);
        text.VerticalAlignment = VerticalAlignment.Center;
        var dot = new Ellipse
        {
            Width = 7, Height = 7, Fill = Ui.Danger, Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var more = RowMore.Button(menu => FillRowMenu(menu, id, single: true));
        var line = Ui.Bar(new Border { Width = IconWidth, Child = dot }, text, more, 10);
        var frame = new Border { Child = line, CornerRadius = new CornerRadius(4), Padding = new Thickness(0, 1, 0, 1), Margin = new Thickness(LevelIndent * level, 0, 0, 0) };
        var item = SidebarLook.Row(new SidebarItem(() => OpenPeek(id), key: k => PeekKey(id, k)) { Content = Ui.FollowForeground(frame), MinHeight = 30 });
        AutomationProperties.SetName(item, row.Meeting.DisplayTitle);
        AutomationProperties.SetAutomationId(item, $"peek:{key}:{id}");
        var tip = $"{row.Meeting.MeetingDate}・{row.Meeting.DisplayTitle}";
        ToolTipService.SetToolTip(item, tip);
        AutomationProperties.SetHelpText(item, tip);
        item.ContextFlyout = RowMore.Context(menu => FillRowMenu(menu, id, single: true));
        // 拖到別的資料夾、定期會議、列表的標題、垃圾桶（R103.1）；在多選裡時拖整個多選
        item.DragData = data => BeginMeetingDrag(data, SidebarDrag.DragIds(id, State.MultiSelected));
        item.DropCompleted += (_, _) => EndDrag();
        var update = RowMore.Attach(item, more, () => PeekSelected(id));
        var view = new PeekView(id, item, title, frame, update, status, percent, dot);
        peekViews.Add(view);
        SetPeekStatus(view);
        return item;
    }

    /// <summary>展開的那一場是不是正在看的會議（會議模式、不在垃圾桶、沒有多選）</summary>
    bool PeekSelected(long id) => State.Sidebar == SidebarMode.Meetings && !State.ShowTrash && State.Selection == id && State.MultiSelected.Count < 2;

    void OpenPeek(long id)
    {
        detailView.FlushDrafts();
        // 人物模式換回會議時上面的選取換成「所有會議」，清單把焦點帶過去：焦點留在這一列，接著按 Enter 才是重新命名這場
        RememberFocus(any: true);
        State.OpenFromSidebar(id);
        RestoreFocus();
    }

    /// <summary>焦點在展開的會議時：Enter／F2 選到的那場重新命名、還沒選到的打開；Delete 選到的那場移到垃圾桶（不確認，R101、R100、R160.3）</summary>
    bool PeekKey(long id, VirtualKey key)
    {
        if (Down(VirtualKey.Control) || Down(VirtualKey.Menu)) return false;
        var selected = PeekSelected(id);
        if (key is VirtualKey.Enter or VirtualKey.F2)
        {
            if (selected) RenameMeetingUi(id);
            else OpenPeek(id);
            return true;
        }
        if (key == VirtualKey.Delete && selected)
        {
            Trash([id]);
            return true;
        }
        return false;
    }

    /// <summary>展開的會議的狀態（R101.7）：每秒跟會議列表一起更新，值變了才改</summary>
    void UpdatePeekStatuses()
    {
        foreach (var peek in peekViews) SetPeekStatus(peek);
    }

    /// <summary>
    /// 錄音中、失敗是紅字，排隊、轉錄（有百分比）、整理中是琥珀色（同會議列表的字和顏色）；完成、待確認、取消不寫，收起那一行。
    /// 狀態不放進 scopesSignature：每秒在變，放進去整段側欄會一直重建
    /// </summary>
    void SetPeekStatus(PeekView peek)
    {
        var row = State.Meetings.FirstOrDefault(m => m.Id == peek.Id);
        var status = row is null ? null : host.Controller.Status(row);
        var note = status is MeetingStatus.Recording or MeetingStatus.Failed or MeetingStatus.Queued or MeetingStatus.Transcribing or MeetingStatus.Summarizing
            ? status.Label : "";
        var recording = status is MeetingStatus.Recording;
        if (peek.Dot.Visibility == Visibility.Visible != recording) peek.Dot.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        if (peek.Note == note) return;
        peek.Note = note;
        // 對比主題：跟著列的前景色（選到、滑過時是反白的字），不用自己的顏色
        SetStatusText(peek.Status, peek.Percent, note.Length > 0 ? status : null,
                      Ui.HighContrast ? null : status is MeetingStatus.Recording or MeetingStatus.Failed ? Ui.Danger : Ui.Signal);
        peek.Status.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var title = peek.Title.Text;
        AutomationProperties.SetName(peek.Item, note.Length > 0 ? string.Join(MeetingLanguages.Ui("，", ", "), title, note) : title);
    }

    /// <summary>展開的會議的「選到」樣子：值變了才改（每次重畫都會呼叫）</summary>
    void StylePeeks()
    {
        foreach (var peek in peekViews)
        {
            var selected = PeekSelected(peek.Id);
            if (peek.Selected == selected) continue;
            peek.Selected = selected;
            if (Ui.HighContrast)
            {
                // 對比主題：字跟著列的前景色（滑過去是反白的底，反白的顏色的字會看不見），改成粗體加一圈反白顏色的框
                peek.Title.FontWeight = selected ? FontWeights.Bold : FontWeights.Normal;
                peek.Frame.BorderBrush = selected ? Ui.Celadon : null;
                peek.Frame.BorderThickness = new Thickness(selected ? 1 : 0);
            }
            // 選到時一塊灰底、字照常（R101.4；同下面列表選到的樣子）
            else peek.Item.Backplate(selected ? SidebarLook.Selected : null);
            peek.UpdateMore();
        }
        foreach (var view in sharedViews)
        {
            var selected = SharedSelected(view.Id);
            if (view.Selected == selected) continue;
            view.Selected = selected;
            view.Item.Backplate(selected && !Ui.HighContrast ? SidebarLook.Selected : null);
            view.UpdateMore();
        }
    }

    /// <summary>
    /// 一列：圖示、名字（所有會議、人物：點了換下面的列表）。右邊不放數量（R101.4），無障礙的值唸得到；
    /// 「所有會議」是回到預設的畫面，不畫選到的樣子，人物模式時「人物」亮
    /// </summary>
    ListViewItem ScopeRow(string name, int count, Scope scope, FrameworkElement icon)
    {
        var item = SidebarLook.Row(new ListViewItem
        {
            Tag = scope, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 36,
            Content = Ui.FollowForeground(Ui.Bar(icon, Ui.Text(name, 14, wrap: false), null, 10)),
        }, showSelected: scope.People || scope.Glossary);
        AutomationProperties.SetName(item, name);
        SidebarLook.Status(item, null, scope.People ? L.F("%lld 人", count) : scope.Glossary ? L.F("%lld 個詞", count) : L.F("%lld 場", count));
        AutomationProperties.SetAutomationId(item, "scope:" + (scope.People ? "people" : scope.Glossary ? "glossary" : "all"));
        return item;
    }

    /// <summary>
    /// 資料夾的動作（R100、同 Mac 的 folderMenu）：右鍵、「⋯」。共用資料夾（R151、M§126.2）：一般的多「共用…」（帳號有共用資料夾時），
    /// 我建立的「共用設定…」「在網頁上看」「停止共用…」，我加入的不能改名、刪除，換成「共用設定…」「在網頁上看」「離開…」；
    /// 鍵盤（F2、Delete）照同一組（FolderRename、FolderDelete）。
    /// 子資料夾（R153、M§128.3）：一般的加「新增子資料夾…」（第三層沒有）、「移到 ›」（第一層、可以放的資料夾照路徑縮排列出）；共用資料夾都沒有。
    /// 子資料夾、有子資料夾的「共用…」停用，右邊寫原因（R153.7）
    /// </summary>
    void FillFolderMenu(MenuFlyout menu, long folder)
    {
        // 點資料夾是在原地展開（R101.2）；只看它從展開後的「顯示全部」（選單不放「只看這個資料夾」，R101.2、M§75）
        // 每一項有圖示、刪除是紅字（R101.4，同 Mac 的 FolderMenuItems）
        var sharing = State.FolderSharing(folder);
        var tree = State.FolderTree;
        if (sharing != 2) menu.Items.Add(MenuLook.Hint(Ui.Item(L.T("重新命名…"), () => RenameUi(new RenameTarget.Folder(folder)), icon: Symbol.Edit), MenuLook.Rename));
        if (sharing == 0)
        {
            if (tree.CreateProblem(folder) is null)
                menu.Items.Add(MenuLook.Hint(Ui.Item(L.T("新增子資料夾…"), () => NewSubfolderUi(folder), icon: Symbol.NewFolder), NewSubfolderKeys));
            menu.Items.Add(MoveFolderMenu(folder));
        }
        if (sharing != 0)
        {
            var settings = Ui.Item(L.T("共用設定…"), () => _ = SharedFolderDialog.Show(this, folder), glyph: SharedGlyph);
            menu.Items.Add(sharing == 2 ? MenuLook.Hint(settings, MenuLook.Rename) : settings);
            if (host.Controller.SharedFolderWebUrl(folder) is { } web)
                menu.Items.Add(Ui.Item(L.T("在網頁上看"), () => _ = Windows.System.Launcher.LaunchUriAsync(web), glyph: "\uE774"));
        }
        else if (host.Controller.CanShareFolders)
        {
            var canShare = tree.CanShare(folder);
            var share = Ui.Item(L.T("共用…"), () => _ = SharedFolderDialog.Show(this, folder), enabled: canShare, glyph: SharedGlyph);
            if (!canShare)
            {
                // 停用的項目沒有工具提示：原因寫在右邊（快捷鍵的位置）、無障礙的說明
                share.KeyboardAcceleratorTextOverride = AppController.SubfolderShareHelp;
                AutomationProperties.SetHelpText(share, AppController.SubfolderShareHelp);
            }
            menu.Items.Add(share);
        }
        menu.Items.Add(Ui.Item(State.RuleFor(folder) is null ? L.T("自動加入的條件…") : L.T("編輯自動加入的條件…"),
            () => _ = Dialogs.FolderRule(this, folder), icon: Symbol.Setting));
        menu.Items.Add(new MenuFlyoutSeparator());
        switch (sharing)
        {
            case 1:
                menu.Items.Add(Ui.DangerItem(L.T("停止共用…"), () => _ = SharedFolderDialog.ConfirmStop(this, folder), icon: null, glyph: "\uE8D8"));
                menu.Items.Add(MenuLook.Hint(Ui.DangerItem(L.T("刪除資料夾…"), () => _ = ConfirmDeleteFolder(folder)), MenuLook.Delete));
                break;
            case 2:
                menu.Items.Add(MenuLook.Hint(Ui.DangerItem(L.T("離開…"), () => _ = SharedFolderDialog.ConfirmLeave(this, folder), icon: null, glyph: "\uF3B1"), MenuLook.Delete));
                break;
            default:
                menu.Items.Add(MenuLook.Hint(Ui.DangerItem(L.T("刪除資料夾…"), () => _ = ConfirmDeleteFolder(folder)), MenuLook.Delete));
                break;
        }
    }

    string? sharedOthersShown;

    /// <summary>看著共用資料夾（只看這個資料夾）時列表最上面一行：「還有 N 場是同事放的・在網頁上看」；值變了才重建</summary>
    void UpdateSharedOthersBar(bool listShown)
    {
        var record = listShown && State.FolderFilter is long folder ? State.FolderTree.Get(folder) : null;
        var web = record is { Shared: not 0, SharedOthers: > 0 } ? host.Controller.SharedFolderWebUrl(record.Id) : null;
        // 換深淺色、對比主題也要重建：字和連結拿的是建的時候的筆刷（上面的資料夾列也是照 ThemeKey 重建）
        var key = record is { Shared: not 0, SharedOthers: > 0 } ? $"{record.Id}\u001E{record.SharedOthers}\u001E{web}\u001E{Ui.ThemeKey}" : null;
        if (key == sharedOthersShown) return;
        sharedOthersShown = key;
        if (key is null)
        {
            sharedOthersBar.Child = null;
            sharedOthersBar.Visibility = Visibility.Collapsed;
            return;
        }
        var text = Ui.Text(L.F("還有 %lld 場是同事放的", record!.SharedOthers), 13, color: Ui.Secondary, wrap: false);
        // 放不下時（英文比側欄寬）連結換到下一行，不要被切掉（同 Mac）
        sharedOthersBar.Child = web is null
            ? new RowOrStack(text)
            : new RowOrStack(text, Ui.Text("・", 13, color: Ui.Tertiary, wrap: false), SharedFolderDialog.WebLink(web, 13));  // l10n-skip
        sharedOthersBar.Visibility = Visibility.Visible;
    }

    /// <summary>共用資料夾的圖示：Segoe Fluent 的 People（同 Mac 的 person.2）</summary>
    const string SharedGlyph = "\uE716";

    /// <summary>「新增子資料夾…」右邊的快捷鍵提示（FolderRow 的 Ctrl+Shift+N）</summary>
    const string NewSubfolderKeys = "Ctrl+Shift+N";

    /// <summary>新增子資料夾（R153.1，右鍵、「⋯」、Ctrl+Shift+N）：同「+」的輸入彈窗，標題「新增子資料夾」、說明「放在「X」裡」；第三層、共用資料夾不行時提示原因</summary>
    public void NewSubfolderUi(long parent)
    {
        if (State.FolderTree.CreateProblem(parent) is { } problem)
        {
            ShowNotice(AppController.FolderProblemText(problem, State.FolderName(parent)));
            return;
        }
        RenameUi(new RenameTarget.NewFolder([], parent));
    }

    /// <summary>
    /// 「移到 ›」（R153.4、M§128.3，同 Mac 的 FolderTree.moveTargets）：「第一層」、分隔線、資料夾照路徑順序縮排列出；
    /// 自己、自己的子孫、共用資料夾、第三層（本來就不能有子資料夾）不列；現在的位置打勾停用；
    /// 放完超過三層、那一層有同名的停用，原因寫在右邊（停用的項目沒有工具提示）、無障礙的說明
    /// </summary>
    MenuFlyoutSubItem MoveFolderMenu(long folder)
    {
        var tree = State.FolderTree;
        // 打開子選單，不加「…」（R160.8）
        var sub = new MenuFlyoutSubItem { Text = L.T("移到"), Icon = new FontIcon { Glyph = "\uE8DE" } };
        var current = tree.Parent(folder);
        sub.Items.Add(MoveFolderTarget(folder, null, L.T("第一層"), 0, current is null));
        var skip = tree.WithDescendants(folder);
        var targets = tree.Ordered().Where(x => !skip.Contains(x.Folder.Id) && tree.CreateProblem(x.Folder.Id) is null).ToList();
        if (targets.Count > 0) sub.Items.Add(new MenuFlyoutSeparator());
        foreach (var (target, level) in targets) sub.Items.Add(MoveFolderTarget(folder, target.Id, target.Name, level, current == target.Id));
        return sub;
    }

    MenuFlyoutItem MoveFolderTarget(long folder, long? target, string text, int level, bool here)
    {
        var tree = State.FolderTree;
        var problem = here ? null : tree.MoveProblem(folder, target);
        var item = Ui.Item(text, () => host.Controller.MoveFolder(folder, target), enabled: !here && problem is null,
            glyph: here ? "\uE73E" : target is null ? "\uE80F" : FolderGlyph);
        IndentMenuItem(item, level);
        AutomationProperties.SetName(item, target is long t ? tree.PathText(t) : text);
        if (here) AutomationProperties.SetItemStatus(item, L.T("現在的位置"));
        if (problem is { } p)
        {
            var reason = AppController.FolderProblemText(p, tree.Get(folder)?.Name ?? "");
            item.KeyboardAcceleratorTextOverride = reason;
            AutomationProperties.SetHelpText(item, reason);
        }
        return item;
    }

    /// <summary>
    /// 選單項目縮排（子資料夾，R153.6、M§128.3）：每一層 16，整項（圖示、字、滑過的底）往右，看起來像一棵樹。
    /// 不用 Padding：平台的範本用滑鼠打開時換成窄的內距（NarrowPadding 的 VisualState 直接設 LayoutRoot.Padding，StaticResource），
    /// 本機的 Padding、覆寫內距的資源都蓋不過（2026-12-05 虛擬機）；改外距，平台是 4,2（MenuLook）
    /// </summary>
    public static void IndentMenuItem(MenuFlyoutItem item, int level)
    {
        if (level <= 0) return;
        item.Margin = new Thickness(4 + LevelIndent * level, 2, 4, 2);
    }

    /// <summary>
    /// Alt+←、Alt+→（R153.4，資料夾那一列）：移到上一層（上層的上層；已經是第一層不動）、移進上面那個同一層的資料夾（沒有就不動）。
    /// 不行時提示原因；焦點留在這一列（移過去的上層會展開）
    /// </summary>
    void MoveFolderLevel(long folder, bool into)
    {
        var tree = State.FolderTree;
        long? target;
        if (into)
        {
            var siblings = SidebarDrag.Siblings(host.Settings, tree, folder);
            var index = siblings.IndexOf(SidebarCollapse.FolderKey(folder));
            if (index <= 0 || SidebarCollapse.FolderId(siblings[index - 1]) is not long above) return;
            target = above;
        }
        else
        {
            if (tree.Parent(folder) is not long parent) return;
            target = tree.Parent(parent);
        }
        // 一定是鍵盤按的：焦點的樣子不限鍵盤（UI Automation 給的焦點也記），移完回到同一列
        RememberFocus(any: true);
        RememberScroll();
        if (host.Controller.MoveFolder(folder, target) is not null)
        {
            pendingFocus = null;
            pendingScroll = null;
        }
    }

    /// <summary>資料夾的 F2（R100、M§126.2）：一般和我建立的重新命名；我加入的不能改名，打開共用設定</summary>
    void FolderRename(long folder)
    {
        if (State.FolderSharing(folder) == 2) _ = SharedFolderDialog.Show(this, folder);
        else RenameUi(new RenameTarget.Folder(folder));
    }

    /// <summary>資料夾的 Delete（R100、M§126.2）：一般的、我建立的刪除（確認）；我加入的是「離開…」</summary>
    Task FolderDelete(long folder) => State.FolderSharing(folder) == 2 ? SharedFolderDialog.ConfirmLeave(this, folder) : ConfirmDeleteFolder(folder);

    /// <summary>側欄要重建的共用資料夾狀態（共用了沒、同事放的場數、成員數）</summary>
    string SharedSignature(long folder)
    {
        var sharing = State.FolderSharing(folder);
        if (sharing == 0) return "";
        var info = host.Controller.SharedFolderInfo(folder);
        return $"{sharing}\u001D{State.FolderTree.Get(folder)?.SharedOthers}\u001D{info?.Members.Count}\u001D{info?.Owner.Display}";
    }

    /// <summary>
    /// 共用資料夾在原地展開時最上面一行（R151.3、M§126.2）：「還有 N 場是同事放的・在網頁上看」，點了用預設瀏覽器打開那個資料夾的網頁版。
    /// 同事沒放東西時沒有這一行
    /// </summary>
    SidebarItem? SharedOthersItem(long folder, string key)
    {
        if (State.FolderTree.Get(folder) is not { Shared: not 0, SharedOthers: > 0 } record) return null;
        var web = host.Controller.SharedFolderWebUrl(folder);
        var text = Ui.Text(L.F("還有 %lld 場是同事放的", record.SharedOthers), 13, color: Ui.Secondary, wrap: false);
        TextBlock? link = null;
        if (web is not null)
        {
            link = new TextBlock { FontSize = 13, Foreground = Ui.Secondary, TextDecorations = Windows.UI.Text.TextDecorations.Underline, TextTrimming = TextTrimming.CharacterEllipsis };
            link.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = L.T("在網頁上看") });
        }
        // 放不下時（英文比側欄寬）連結換到下一行（同 Mac）。一個元件只能放進一個排版：有連結、沒連結各建一次
        var line = link is null ? new RowOrStack(text)
            : new RowOrStack(text, Ui.Text("・", 13, color: Ui.Tertiary, wrap: false), link) { StackedPadding = 4 };  // l10n-skip
        var item = new SidebarItem(() => { if (web is not null) _ = Windows.System.Launcher.LaunchUriAsync(web); })
        {
            Content = Ui.FollowForeground(PeekLine(line, null)), MinHeight = 30,
        };
        SidebarLook.Row(item);
        var name = web is null ? text.Text : string.Join(MeetingLanguages.Ui("，", ", "), text.Text, L.T("在網頁上看"));
        AutomationProperties.SetName(item, name);
        AutomationProperties.SetAutomationId(item, "sharedothers:" + key);
        if (web is not null) ToolTipService.SetToolTip(item, web.ToString());
        return item;
    }
}
