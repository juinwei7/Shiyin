using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>主視窗：會議列表。顯示方式（R97、M§71）、會議和人物的列表、每一列的狀態、右鍵選單、移到資料夾的選單</summary>
public sealed partial class MainWindow
{
    // MARK: 顯示方式（R97、M§71）

    /// <summary>「顯示方式」按鈕：細線的滑桿圖示（SidebarLook.HeaderIcon），打開時才建選單（篩選的人、範本會變）</summary>
    Button ViewOptionsButton(bool trash)
    {
        var button = new Button();
        ConfigureViewOptions(button, trash);
        return button;
    }

    void ConfigureViewOptions(Button button, bool trash)
    {
        ToolTipService.SetToolTip(button, trash ? L.T("排序方式") : L.T("排序、分組、篩選會議"));
        AutomationProperties.SetName(button, L.T("顯示方式"));
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Opening += (_, _) => Ui.Guard(() => FillViewOptions(menu, trash));
        button.Flyout = menu;
        StyleViewOptions(button, force: true);
    }

    /// <summary>
    /// 「顯示方式」（R97、M§75 的 SidebarHeaderIcon，7fb4224）：跟「資料夾」的「+」同一種細線的圖示，Segoe Fluent 的 Equalizer（E9E9，橫的三條滑桿）
    ///（同 Mac 的 slider.horizontal.3）；沒篩選時灰色、滑過變亮，篩選中是強調色的字（原本有圈的漏斗、實心的強調色按鈕）。垃圾桶裡不篩選，一直是灰的
    /// </summary>
    void StyleViewOptions(Button button, bool force = false)
    {
        var active = button != viewOptions ? false : State?.Filter.IsActive == true;
        if (!force && button.Tag is bool shown && shown == active) return;
        button.Tag = active;
        SidebarLook.HeaderIcon(button, "\uE9E9", active);
    }

    /// <summary>
    /// 三段（同 Mac 的 MeetingListMenu）：排序方式（單選）、分組方式（單選，看某個資料夾時沒有「依資料夾」）、篩選（打勾、可以多選；
    /// 有誰參加、範本是子選單），篩選中最後多「清除篩選」。垃圾桶裡只有排序
    /// </summary>
    void FillViewOptions(MenuFlyout menu, bool trash)
    {
        menu.Items.Clear();
        menu.Items.Add(Ui.Item(L.T("排序方式"), () => { }, enabled: false));
        foreach (var sort in MeetingSorts.All)
            menu.Items.Add(Radio(sort.Label(), "sort", State.Sort == sort, () => State.SetSort(sort)));
        if (trash) return;
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.Item(L.T("分組方式"), () => { }, enabled: false));
        var effective = State.EffectiveGrouping;
        foreach (var grouping in MeetingList.Available(State.FolderFilter))
            menu.Items.Add(Radio(grouping.Label(), "group", effective == grouping, () => State.SetGrouping(grouping)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.Item(L.T("篩選"), () => { }, enabled: false));
        var f = State.Filter;
        menu.Items.Add(Ui.Check(L.T("有待確認的"), f.NeedsReview, () => State.SetFilter(State.Filter with { NeedsReview = !State.Filter.NeedsReview })));
        // 沒有設定「我」時不出現（R97.3）
        if (State.MyName is not null)
            menu.Items.Add(Ui.Check(L.T("有我的待辦的"), f.MyActionItems, () => State.SetFilter(State.Filter with { MyActionItems = !State.Filter.MyActionItems })));
        if (State.People.Count > 0)
        {
            var who = new MenuFlyoutSubItem { Text = L.T("有誰參加"), Icon = new SymbolIcon(Symbol.People) };
            who.Items.Add(Radio(L.T("不限"), "person", f.PersonId is null, () => State.SetFilter(State.Filter with { PersonId = null })));
            who.Items.Add(new MenuFlyoutSeparator());
            foreach (var person in State.People)
            {
                var id = person.Id;
                who.Items.Add(Radio(person.IsMe ? L.F("%@（我）", person.Name) : person.Name, "person", f.PersonId == id,
                    () => State.SetFilter(State.Filter with { PersonId = id })));
            }
            menu.Items.Add(who);
        }
        var templates = new MenuFlyoutSubItem { Text = L.T("範本"), Icon = new SymbolIcon(Symbol.Document) };
        templates.Items.Add(Radio(L.T("不限"), "template", f.TemplateId is null, () => State.SetFilter(State.Filter with { TemplateId = null })));
        templates.Items.Add(new MenuFlyoutSeparator());
        foreach (var t in State.Templates)
        {
            var id = t.Id;
            templates.Items.Add(Radio(t.DisplayName(), "template", f.TemplateId == id, () => State.SetFilter(State.Filter with { TemplateId = id })));
        }
        menu.Items.Add(templates);
        if (f.IsActive)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Ui.Item(L.T("清除篩選"), () => State.SetFilter(new MeetingFilter()), icon: Symbol.Clear));
        }
    }

    static RadioMenuFlyoutItem Radio(string text, string group, bool on, Action click)
    {
        var item = new RadioMenuFlyoutItem { Text = text, GroupName = group, IsChecked = on };
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>一列會議：狀態文字、進度條直接改，不用整個列表重建</summary>
    sealed class RowView(ListViewItem item, StackPanel column, TextBlock status, TextBlock percent)
    {
        public ListViewItem Item { get; } = item;
        public StackPanel Column { get; } = column;
        /// <summary>狀態的名稱（放不下時加刪節號）、後面的百分比（轉錄中才有，一直留著）</summary>
        public TextBlock Status { get; } = status;
        public TextBlock Percent { get; } = percent;
        /// <summary>現在顯示的整句狀態：變了才重設</summary>
        public string Label { get; set; } = "";
        public ProgressBar? Progress { get; set; }
    }

    readonly Dictionary<long, RowView> rowViews = [];
    string? listSignature;

    /// <summary>
    /// 會議列表。哪幾場、順序、標題、日期、資料夾都沒變時，只更新每一列的狀態和進度（轉錄、整理中每秒一次）：
    /// 整個清掉重建會一直閃（2026-10-21 使用者在虛擬機看到），捲動位置、滑鼠停留的效果也會重來
    /// </summary>
    void BuildList()
    {
        var signature = ListSignature();
        if (signature == listSignature)
        {
            UpdateRows();
            return;
        }
        listSignature = signature;
        // 還是同一個清單（只是標題、日期變了，多一場、少一場）：捲到哪裡、焦點在哪一列都留著
        var kind = ListKind();
        var place = kind == listKind ? KeepPlace(list) : null;
        listKind = kind;
        rowViews.Clear();
        var selectedHit = (list.SelectedItem as ListViewItem)?.Tag as SearchHit;
        updatingSelection = true;
        list.Items.Clear();
        // 會議列表可以多選（Ctrl、Shift 點選，R88.1）；搜尋結果、人物只能選一個
        var mode = State.ShowsPeople || State.SearchActive ? ListViewSelectionMode.Single : ListViewSelectionMode.Extended;
        if (list.SelectionMode != mode) list.SelectionMode = mode;
        // 會議可以拖到資料夾、定期會議、標題、垃圾桶（R103.1）；垃圾桶裡、搜尋結果、人物不能拖
        list.CanDragItems = !State.ShowsPeople && !State.SearchActive && !State.ShowTrash;
        // 會議列表、人物列表收起來時只剩上面的標題列（R101.1）；垃圾桶、搜尋結果不收合
        var collapsed = SidebarCollapse.Collapsed(host.Settings);
        if (State.ShowsPeople)
        {
            if (!collapsed.Contains("people")) BuildPeopleList();
        }
        else if (State.SearchActive)
        {
            // 還在查的時候不說「找不到」（M§118.2）
            if (State.SearchResults.Count == 0 && !State.SearchPending)
                list.Items.Add(new ListViewItem { Content = Ui.Text(L.F("找不到「%@」", State.SearchQuery), color: Ui.Secondary), IsEnabled = false });
            var meetings = State.Meetings.ToDictionary(m => m.Id, m => m.Meeting);
            foreach (var group in State.SearchResults.GroupBy(h => h.MeetingId))
            {
                // 剛移到垃圾桶、背景還沒重查的先不列
                if (meetings.GetValueOrDefault(group.Key) is not { } meeting) continue;
                list.Items.Add(new ListViewItem { Content = Ui.Text(meeting.DisplayTitle, 13, bold: true), IsEnabled = false });
                foreach (var hit in group)
                {
                    var snippet = Ui.Text(hit.Snippet, 13, maxLines: 3);
                    snippet.Language = Ui.ContentLanguage(meeting.MeetingLanguage);
                    // 右邊的「⋯」和右鍵跟會議列一樣（R160.9，同 Mac 的 meetingMenu）：只對這一場，不管多選
                    var meetingId = hit.MeetingId;
                    var more = RowMore.Button(menu => FillRowMenu(menu, meetingId, single: true));
                    var content = Ui.Split(Ui.Column(2, Ui.Caption(KindLabel(hit.Kind)), snippet), more, 4, new GridLength(1, GridUnitType.Star));
                    content.ColumnDefinitions[1].Width = GridLength.Auto;
                    var hitItem = SidebarLook.Row(new ListViewItem { Tag = hit, Content = Ui.FollowForeground(content), HorizontalContentAlignment = HorizontalAlignment.Stretch });
                    hitItem.ContextFlyout = RowMore.Context(menu => FillRowMenu(menu, meetingId, single: true));
                    RowMore.Attach(hitItem, more, () => hitItem.IsSelected);
                    AutomationProperties.SetName(hitItem, KindLabel(hit.Kind) + MeetingLanguages.Ui("：", ": ") + hit.Snippet);
                    // 已經選到的那一筆再點一次：選取沒變、不會有 SelectionChanged，照樣再跳過去
                    var opened = hit;
                    hitItem.AddHandler(UIElement.TappedEvent, new Microsoft.UI.Xaml.Input.TappedEventHandler((_, e) =>
                    {
                        if (!RowMore.IsFrom(e.OriginalSource, more) && Environment.TickCount64 - hitOpenedAt > 500) OpenSearchHit(opened);
                    }), true);
                    list.Items.Add(hitItem);
                    if (hit == selectedHit) list.SelectedItem = hitItem;
                }
            }
        }
        else
        {
            // 排序、篩選過的列表；分組時每組一段，標題是月份或資料夾名稱（R97.2、M§71）
            var groups = State.Groups;
            var grouped = State.EffectiveGrouping != MeetingGrouping.None;
            if (State.ShowTrash && State.Trash.Count == 0) list.Items.Add(new ListViewItem { Content = Ui.Text(L.T("垃圾桶是空的"), color: Ui.Secondary), IsEnabled = false });
            var open = State.ShowTrash || !collapsed.Contains("meetings");
            // 「其他會議」是空的（會議都在資料夾裡，R101.6）
            if (open && State.ListShowsOthersOnly && State.FilteredMeetings.Count == 0)
                list.Items.Add(new ListViewItem
                {
                    Content = Ui.Text(L.T("不在資料夾裡的會議會列在這裡"), 13, color: Ui.Secondary), IsEnabled = false, IsTabStop = false, Padding = new Thickness(16, 8, 12, 4),
                });
            foreach (var group in open ? groups : [])
            {
                if (grouped)
                {
                    // 每一組的標題可以收起（R101.1）：SidebarItem，上下鍵走得到但選不到
                    var key = SidebarCollapse.GroupKey(group);
                    var groupOpen = !collapsed.Contains(key);
                    list.Items.Add(SectionItem(key, group.Title, groupOpen, top: 10));
                    if (!groupOpen) continue;
                }
                foreach (var row in group.Rows)
                {
                    var view = MeetingRow(row);
                    rowViews[row.Id] = view;
                    SetStatus(view, row);
                    view.Item.ContextFlyout = RowMenu(row.Id);
                    list.Items.Add(view.Item);
                }
            }
            SyncSelection();
        }
        updatingSelection = false;
        place?.Invoke();
    }

    /// <summary>現在列的是哪一個清單：換資料夾、搜尋別的字、換排序或篩選都是另一個，從最上面開始</summary>
    string ListKind() => State.SearchActive ? "search\u001F" + State.SearchQuery
        : State.ShowsPeople ? "people"
        : State.ShowTrash ? "trash"
        : string.Join('\u001F', "meetings", State.FolderFilter, State.ListShowsOthersOnly, State.EffectiveGrouping.Code(), State.Sort.Code(), State.Filter.IsActive ? State.FilterSummary : "");
    string? listKind;

    /// <summary>列表的選取跟著 State：多選時是那幾場，不然是目前這場；一樣時不動（滑鼠、鍵盤焦點不會跳）</summary>
    void SyncSelection()
    {
        var multi = State.MultiSelected;
        // 看著詞彙表時列表沒有選到的（R129）：點哪一場（包括原本那場）都會回到會議
        var wanted = State.ShowsGlossary ? [] : multi.Count > 1 ? multi.ToHashSet() : State.Selection is long id && rowViews.ContainsKey(id) ? [id] : new HashSet<long>();
        var current = list.SelectedItems.OfType<ListViewItem>().Select(i => i.Tag).OfType<long>().ToHashSet();
        if (current.SetEquals(wanted)) return;
        var was = updatingSelection;
        updatingSelection = true;
        if (wanted.Count == 1 && rowViews.TryGetValue(wanted.First(), out var only)) list.SelectedItem = only.Item;
        else
        {
            list.SelectedItems.Clear();
            foreach (var row in State.FilteredMeetings)
                if (wanted.Contains(row.Id) && rowViews.TryGetValue(row.Id, out var view)) list.SelectedItems.Add(view.Item);
        }
        updatingSelection = was;
    }

    /// <summary>人物列表（M§60.2、R85.1）：頭像、名字（我的話後面「（我）」）、「N 場會議・最近 &lt;日期&gt;」</summary>
    void BuildPeopleList()
    {
        if (State.People.Count == 0)
        {
            // 一行說怎麼做（R160.10）：長的說明、「錄一段我的聲音…」在右邊的空白頁
            var empty = Ui.Text(L.T("點逐字稿裡的說話者來認人"), 13, color: Ui.Secondary);
            empty.TextAlignment = TextAlignment.Center;
            list.Items.Add(new ListViewItem { Content = empty, IsEnabled = false, Padding = new Thickness(16, 24, 16, 0) });
            return;
        }
        foreach (var person in State.People)
        {
            var name = person.IsMe ? L.F("%@（我）", person.Name) : person.Name;
            var summary = Views.PersonPage.SummaryLine(person);
            var avatar = Ui.Avatar(person.Name, Ui.Person(person.Name), 26, person.IsMe);
            avatar.VerticalAlignment = VerticalAlignment.Center;
            var text = Ui.Column(2, Ui.Text(name, 14, wrap: false), Ui.Text(summary, 12, color: Ui.Secondary, wrap: false));
            // 右鍵和右邊的「⋯」（R85.7、R100）：跟人物頁的「更多」同一份（重新命名…、合併到 ▸、移除這個人…），打開時才建
            var personId = person.Id;
            void Fill(MenuFlyout menu)
            {
                if (State.People.FirstOrDefault(p => p.Id == personId) is { } current)
                    foreach (var entry in personPage.MenuItems(current, sidebar: true)) menu.Items.Add(entry);
            }
            var more = RowMore.Button(Fill);
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(text, 1);
            Grid.SetColumn(more, 2);
            row.Children.Add(avatar);
            row.Children.Add(text);
            row.Children.Add(more);
            var item = SidebarLook.Row(new ListViewItem { Tag = person, Content = Ui.FollowForeground(row), HorizontalContentAlignment = HorizontalAlignment.Stretch });
            // 列裡是好幾個元件：螢幕閱讀器、UI Automation 讀的名稱
            AutomationProperties.SetName(item, name + MeetingLanguages.Ui("，", ", ") + summary);
            item.ContextFlyout = RowMore.Context(Fill);
            RowMore.Attach(item, more, () => item.IsSelected);
            list.Items.Add(item);
            if (person.Id == State.SelectedPerson) list.SelectedItem = item;
        }
    }

    /// <summary>列表的樣子：一樣就不重建</summary>
    string ListSignature()
    {
        if (State.SearchActive)
        {
            // 搜尋結果：每一筆、那場的標題（轉錄中每秒、點一筆結果時都會來，重建會捲回最上面、選到的那筆不見）
            var hits = new System.Text.StringBuilder("search");
            if (State.SearchResults.Count == 0) return hits.Append(State.SearchPending ? "" : '\u001D' + State.SearchQuery).ToString();
            var titles = State.Meetings.ToDictionary(m => m.Id, m => m.Meeting);
            foreach (var hit in State.SearchResults)
                if (titles.GetValueOrDefault(hit.MeetingId) is { } meeting)
                    hits.Append('\u001E').Append(hit.Id).Append('\u001F').Append(hit.Snippet).Append('\u001F').Append(meeting.DisplayTitle).Append('\u001F').Append(meeting.Language);
            return hits.ToString();
        }
        if (State.ShowsPeople)
        {
            // 人物：名字、場數、日期（選了誰只換選取，UpdateRows；每秒的進度更新不會重建）
            var people = new System.Text.StringBuilder("people").Append(SidebarCollapse.IsSectionExpanded(host.Settings, "people"));
            foreach (var p in State.People)
                people.Append('\u001E').Append(p.Id).Append('\u001F').Append(p.Name).Append('\u001F').Append(p.MeetingCount)
                    .Append('\u001F').Append(p.LastMeetingDate).Append('\u001F').Append(p.IsMe);
            return people.ToString();
        }
        var text = new System.Text.StringBuilder(State.ShowTrash ? "trash" : "meetings");
        // 分組（R97.2）：每組的標題跟著分組方式、語言
        text.Append('\u001D').Append(State.EffectiveGrouping.Code()).Append('\u001D').Append(State.Sort.Code()).Append('\u001D').Append(State.ListShowsOthersOnly);
        // 收起來的段落（會議列表、分組的每一組，R101）
        text.Append('\u001D').Append(string.Join(',', SidebarCollapse.Collapsed(host.Settings).Order(StringComparer.Ordinal)));
        // 右鍵選單的「移到資料夾」列出所有資料夾：資料夾變了也要重建
        foreach (var folder in State.FolderList) text.Append('\u001D').Append(folder.Id).Append('\u001F').Append(folder.Name).Append('\u001F').Append(folder.ParentId);
        foreach (var row in State.FilteredMeetings)
            text.Append('\u001E').Append(row.Id).Append('\u001F').Append(row.Meeting.DisplayTitle).Append('\u001F').Append(row.Meeting.MeetingDate)
                .Append('\u001F').Append(row.Meeting.FolderId).Append('\u001F').Append(row.Meeting.Language);
        return text.ToString();
    }

    void UpdateRows()
    {
        // 資料夾裡展開的會議的狀態（R101.7）：人物模式上面也有資料夾，所以放最前面
        UpdatePeekStatuses();
        // 搜尋結果沒有狀態，選到的那筆照舊
        if (State.SearchActive) return;
        if (State.ShowsPeople)
        {
            // 選的人換了只換選取，不重建列表（重建時焦點離開列表，按 Delete 移除收不到，R85.7）
            var wanted = list.Items.OfType<ListViewItem>().FirstOrDefault(i => i.Tag is PersonOverview p && p.Id == State.SelectedPerson);
            if (!ReferenceEquals(list.SelectedItem, wanted))
            {
                updatingSelection = true;
                list.SelectedItem = wanted;
                updatingSelection = false;
            }
            return;
        }
        updatingSelection = true;
        foreach (var row in State.FilteredMeetings)
            if (rowViews.TryGetValue(row.Id, out var view)) SetStatus(view, row);
        SyncSelection();
        updatingSelection = false;
    }

    static string KindLabel(SearchKind kind) => kind switch
    {
        SearchKind.Title => L.T("標題"),
        SearchKind.Segment => L.T("逐字稿"),
        SearchKind.Notes => L.T("會議紀錄"),
        _ => L.T("我的筆記"),
    };

    RowView MeetingRow(MeetingRow row)
    {
        var title = Ui.Text(row.Meeting.DisplayTitle, 14, wrap: false);
        title.Language = Ui.ContentLanguage(row.Meeting.MeetingLanguage);
        var (status, percent, info) = StatusLine(row.Meeting.MeetingDate);
        var column = Ui.Column(3, title, info);
        column.Padding = new Thickness(0, 3, 0, 3);
        // 右邊的「⋯」（R100）：滑過、選到時顯示，跟右鍵同一份選單
        var id = row.Id;
        var more = RowMore.Button(menu => FillRowMenu(menu, id));
        var content = Ui.Split(column, more, 4, new GridLength(1, GridUnitType.Star));
        Grid.SetColumn(column, 0);
        content.ColumnDefinitions[1].Width = GridLength.Auto;
        var item = SidebarLook.Row(new ListViewItem { Tag = row.Id, Content = Ui.FollowForeground(content), HorizontalContentAlignment = HorizontalAlignment.Stretch });
        RowMore.Attach(item, more, () => item.IsSelected);
        return new RowView(item, column, status, percent);
    }

    /// <summary>
    /// 會議列「日期＋狀態」那一行（清單、資料夾展開的會議）：日期照自己的寬度；狀態放不下時截名稱、加刪節號，後面的百分比留著（同 Mac，M§22.2）。
    /// 原本是橫的 StackPanel：英文「Transcribing on the enterprise server 10%」直接被切掉、沒有刪節號
    /// </summary>
    static (TextBlock Status, TextBlock Percent, ShrinkRow Line) StatusLine(string meetingDate)
    {
        var status = Ui.Text("", 12, wrap: false);
        var percent = Ui.Text("", 12, wrap: false);
        percent.Visibility = Visibility.Collapsed;
        // 3：一個空白的寬度，沒被截的時候看起來就是原本的一句
        var line = new ShrinkRow(8, 1, Ui.Text(ShortDate(meetingDate), 12, color: Ui.Secondary, wrap: false), new ShrinkRow(3, 0, status, percent));
        return (status, percent, line);
    }

    /// <summary>狀態的兩段文字和顏色（color 是 null：跟著列的前景色）</summary>
    static void SetStatusText(TextBlock status, TextBlock percent, MeetingStatus? value, Microsoft.UI.Xaml.Media.Brush? color)
    {
        var parts = value?.LabelParts ?? ("", null);
        status.Text = parts.Name;
        percent.Text = parts.Percent ?? "";
        percent.Visibility = parts.Percent is null ? Visibility.Collapsed : Visibility.Visible;
        foreach (var text in new[] { status, percent })
        {
            if (color is null) text.ClearValue(TextBlock.ForegroundProperty);
            else text.Foreground = color;
        }
    }

    /// <summary>狀態、顏色、轉錄的進度條，只在值變了才設（每秒呼叫一次）</summary>
    void SetStatus(RowView view, MeetingRow row)
    {
        var status = host.Controller.Status(row);
        if (view.Label != status.Label)
        {
            view.Label = status.Label;
            // 對比主題：跟著列的前景色（選到、滑過時是反白的字），不用自己的顏色（Ui.FollowForeground）
            SetStatusText(view.Status, view.Percent, status, Ui.HighContrast ? null : status switch
            {
                MeetingStatus.Recording or MeetingStatus.Failed => Ui.Danger,
                MeetingStatus.Queued or MeetingStatus.Transcribing or MeetingStatus.Summarizing or MeetingStatus.Review => Ui.Signal,
                _ => Ui.Secondary,
            });
            // 螢幕閱讀器、UI Automation 讀的名稱（列裡是好幾個文字元件，ListViewItem 本身沒有名稱）
            AutomationProperties.SetName(view.Item, string.Join(MeetingLanguages.Ui("，", ", "),
                row.Meeting.DisplayTitle, ShortDate(row.Meeting.MeetingDate), status.Label));
        }
        if (status is MeetingStatus.Transcribing { Progress: double p })
        {
            if (view.Progress is null)
            {
                view.Progress = new ProgressBar { Maximum = 100, Foreground = Ui.Signal };
                view.Column.Children.Add(view.Progress);
            }
            view.Progress.Value = p * 100;
        }
        else if (view.Progress is not null)
        {
            view.Column.Children.Remove(view.Progress);
            view.Progress = null;
        }
    }

    static string ShortDate(string date)
    {
        var parts = date.Split('-');
        if (parts.Length != 3) return date;
        return parts[0] == DateTime.Now.Year.ToString() ? $"{parts[1]}/{parts[2]}" : $"{parts[0]}/{parts[1]}/{parts[2]}";
    }

    /// <summary>
    /// 一列會議的右鍵選單（R88.1、M§62）：打開時才決定是哪幾場：在多選裡的列是全部，不在多選裡只有那一列（WinUI 的右鍵不改選取）
    /// </summary>
    MenuFlyout RowMenu(long id)
    {
        // 打開時才建（FillRowMenu 每場查一次資料庫、列出所有資料夾），同「⋯」；樣子見 R105、design-windows §11.38
        return RowMore.Context(menu => FillRowMenu(menu, id));
    }

    /// <param name="single">只這一場、不管多選（資料夾展開的會議，R101，同 Mac 的 MeetingMenuItems(ids: [id])）</param>
    void FillRowMenu(MenuFlyout menu, long id, bool single = false)
    {
        menu.Items.Clear();
        var multi = State.MultiSelected;
        List<long> ids = !single && multi.Count > 1 && multi.Contains(id) ? multi : [id];
        // 開著垃圾桶去搜尋時，找到的是還在的會議：照這幾場真的在不在垃圾桶裡決定，不然會出現「永久刪除…」（同 Mac）
        if (State.ShowTrash && ids.All(i => State.Trash.Any(m => m.Id == i)))
        {
            menu.Items.Add(Ui.Item(L.T("還原"), () => host.Controller.Restore(ids), icon: Symbol.Undo));
            menu.Items.Add(MenuLook.Hint(Ui.DangerItem(L.T("永久刪除…"), () => _ = ConfirmPurge(ids)), MenuLook.Delete));
            return;
        }
        // 先轉錄這場（R122、M§96.3）：有排隊等轉錄、還不在最前面時才有，放第一項
        if (PrioritizeTitle(ids) is { } prioritize)
        {
            menu.Items.Add(Ui.Item(prioritize, () => host.Controller.PrioritizeTranscription(ids, announce: true), icon: Symbol.Up));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        // 一場：重新命名…（重新命名的對話框，R100、R102）
        if (ids.Count == 1)
        {
            menu.Items.Add(MenuLook.Hint(Ui.Item(L.T("重新命名…"), () => RenameMeetingUi(id), icon: Symbol.Edit), MenuLook.Rename));
            // 編輯會議（R107.1）；編輯過的會議多一項還原，右邊寫還剩幾天（R107.8）
            foreach (var item in EditMenuItems(id)) menu.Items.Add(item);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        menu.Items.Add(FolderSubMenu(ids, CommonFolder(ids)));
        menu.Items.Add(new MenuFlyoutSeparator());
        // 一場、好幾場都直接移（可以還原的不確認、不加「…」，R160.3、D252）
        menu.Items.Add(MenuLook.Hint(ids.Count == 1 ? Ui.DangerItem(L.T("移到垃圾桶"), () => Trash(ids))
            : Ui.DangerItem(L.F("把 %lld 場會議移到垃圾桶", ids.Count), () => Trash(ids)), MenuLook.Delete));
    }

    /// <summary>「先轉錄這場」的字（選單、多選畫面的按鈕，同 Mac 的 prioritizeTitle）；不能做（沒有排隊的、已經在最前面）是 null</summary>
    string? PrioritizeTitle(IReadOnlyList<long> ids)
    {
        var targets = AppController.PrioritizeTargets(State.TranscribeQueue, ids);
        if (targets.Count == 0) return null;
        if (ids.Count == 1) return L.T("先轉錄這場");
        return targets.Count == ids.Count ? L.F("先轉錄這 %lld 場", targets.Count) : L.F("先轉錄其中排隊的 %lld 場", targets.Count);
    }

    /// <summary>「編輯會議…」、編輯過的會議多「還原成編輯前的樣子…」（右邊「還有 N 天」）：右鍵、「⋯」、會議頁的「更多」共用</summary>
    public List<MenuFlyoutItem> EditMenuItems(long id)
    {
        var items = new List<MenuFlyoutItem>
        {
            Ui.Item(L.T("編輯會議…"), () => OpenEditor(id), icon: Symbol.Cut),
            // 分享（R125.1）：透過企業伺服器或用檔案
            Ui.Item(L.T("分享…"), () => _ = ShareDialog.Show(this, id), icon: Symbol.Share),
        };
        // 雲端紀錄（R144）：存到雲端／不再同步這場…
        items.AddRange(CloudRecordsUi.MenuItems(this, host, id));
        if (host.Db.EditRecord(id) is { } record)
            items.Add(MenuLook.Hint(Ui.Item(L.T("還原成編輯前的樣子…"), () => _ = ConfirmRestoreEdit(id), icon: Symbol.Undo), L.F("還有 %lld 天", record.DaysLeft())));
        return items;
    }

    /// <summary>
    /// 這幾場會議都在同一個資料夾時是那個資料夾（FolderId 是 null：都不在資料夾裡），不一樣時是 null。
    /// 照 id 找，不看現在是不是垃圾桶：開著垃圾桶去搜尋時，選的是還在的會議（同 FillRowMenu）
    /// </summary>
    CommonFolder? CommonFolder(IReadOnlyList<long> ids) => AppController.CommonFolderOf(State.Meetings.Concat(State.Trash), ids);

    /// <summary>「移到資料夾」選單：既有的資料夾、新資料夾、移出資料夾（R9.2）；current 是這場會議的資料夾（null 是不在資料夾）</summary>
    public MenuFlyoutSubItem FolderMenu(long id, long? current) => FolderSubMenu([id], new CommonFolder(current));

    MenuFlyoutSubItem FolderSubMenu(IReadOnlyList<long> ids, CommonFolder? current)
    {
        var sub = new MenuFlyoutSubItem { Text = L.T("移到資料夾"), Icon = new SymbolIcon(Symbol.Folder) };
        foreach (var item in FolderMenuItems(ids, current)) sub.Items.Add(item);
        return sub;
    }

    /// <summary>
    /// 「移到資料夾」的項目（同 Mac 的 FolderMenu，M§62）：都在同一個資料夾（current）時最後是「移出「名稱」」；
    /// 在不同的資料夾（current 是 null，多選時）最後是「移出資料夾」；都不在資料夾裡時沒有「移出」。
    /// 子資料夾（R153.6、M§128.3）：照路徑順序列出所有資料夾，子資料夾縮排一層一格，無障礙名稱是完整路徑；
    /// 都在的那個資料夾打勾停用（不拿掉，不然它的子資料夾看起來像接在上一個資料夾底下）
    /// </summary>
    List<MenuFlyoutItemBase> FolderMenuItems(IReadOnlyList<long> ids, CommonFolder? current)
    {
        var items = new List<MenuFlyoutItemBase>();
        // 有自動加入條件的資料夾、空的資料夾沒有會議也列出來（M§72、§78）
        var tree = State.FolderTree;
        foreach (var (folder, level) in tree.Ordered())
        {
            var folderId = folder.Id;
            var here = current?.FolderId == folderId;
            var item = Ui.Item(folder.Name, () => host.Controller.MoveToFolder(ids, folderId), enabled: !here, icon: here ? Symbol.Accept : Symbol.Folder);
            IndentMenuItem(item, level);
            AutomationProperties.SetName(item, tree.PathText(folderId));
            items.Add(item);
        }
        if (items.Count > 0) items.Add(new MenuFlyoutSeparator());
        items.Add(Ui.Item(L.T("新資料夾…"), () => { if (ids.Count > 0) RenameUi(new RenameTarget.NewFolder([.. ids])); }, icon: Symbol.NewFolder));
        if (current is null) items.Add(Ui.Item(L.T("移出資料夾"), () => host.Controller.MoveToFolder(ids, null), icon: Symbol.Remove));
        else if (current.FolderId is long folder)
            items.Add(Ui.Item(L.F("移出「%@」", State.FolderPathText(folder)), () => host.Controller.MoveToFolder(ids, null), icon: Symbol.Remove));
        return items;
    }
}
