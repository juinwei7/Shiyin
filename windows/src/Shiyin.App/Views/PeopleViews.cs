using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App.Views;

/// <summary>
/// 人物頁（M§60.2、R85，design-windows §11.22；同 Mac 的 Views/PeopleViews.swift）：大頭像、名字、一起開過幾場，
/// 重新命名、合併到…、刪除聲音特徵；負責的待辦（點了打開那場、從那裡播放）；一起開過的會議（他說了多久）。
/// Windows 沒有「加到提醒事項」
/// </summary>
public sealed class PersonPage(AppHost host, MainWindow window)
{
    string? shownKey;
    FrameworkElement? shown;
    /// <summary>兩段先列最近幾條（R85.8、M§60.2、D271）：換一個人時收回、不存設定</summary>
    public const int PreviewCount = 5;
    long? shownPerson;
    bool showAllItems, showAllMeetings;
    /// <summary>正在就地改的待辦（R85.9）：跟會議頁的紀錄是同一份，在一邊改到一半，到另一邊看得到、接著改</summary>
    NoteItemEditing NoteItems => host.Controller.NoteItems;
    readonly NoteItemBox itemBox = new(window, host.Controller.NoteItems, "people.editor");
    /// <summary>這一頁列的待辦（含收起來的）</summary>
    List<PersonActionItem> listed = [];
    int? shownEdit;
    (string Theme, double Scale) shownLook;
    AfterTyping? afterTyping;

    /// <summary>
    /// 右邊的人物頁；沒選人時是說明（同 Mac 的 PeopleEmptyView）。主視窗每次資料改了都會重畫：內容一樣時留著原本的
    ///（不然轉錄、整理的進度一直更新時，捲動位置會一直跳回最上面）
    /// </summary>
    public FrameworkElement Show(PersonOverview? person)
    {
        if (person is null)
        {
            Leave();
            return Empty();
        }
        itemBox.Flush();
        NoteItems.PersonPage = person.Id;
        // 刪掉一條，後面的位置會往前移：改到一半的編輯框不能跑到別條上
        NoteItems.SettlePerson();
        var meetings = host.Db.PersonMeetings(person.Id);
        var items = listed = host.Db.PersonActionItems(person.Name);
        if (person.Id != shownPerson)
        {
            shownPerson = person.Id;
            showAllItems = showAllMeetings = false;
            NoteItems.RestorePerson(items);
            // 上次改到一半的在比較後面：直接展開，存好之後那一條還看得到
            if (items.Skip(PreviewCount).Any(IsEditing)) showAllItems = true;
        }
        var key = string.Join('\u001F', person, Ui.ThemeKey, showAllItems, showAllMeetings, NoteItems.Current?.Id, NoteItems.Current?.Item, NoteItems.Lost, Ui.ContentScale, string.Join(',', window.State.People.Select(p => p.Id + p.Name)),
            string.Join(',', meetings.Select(m => $"{m.Id}|{m.Meeting.DisplayTitle}|{m.Meeting.MeetingDate}|{m.Seconds}|{m.UsesVoice}|{m.CanUseVoice}")), host.Settings.Voiceprints,
            string.Join(',', items.Select(i => $"{i.Meeting.Id}|{i.Meeting.DisplayTitle}|{i.Index}|{i.Item}")));
        if (key == shownKey && shown is not null) return shown;
        // 正在就地改一條待辦（開著的還是同一條）：打完再重畫。換了深淺色、文字大小時馬上換
        var look = (Ui.ThemeKey, Ui.ContentScale);
        if (NoteItems.Current is { } edit && edit.Id == shownEdit && look == shownLook && Reuse.IsTyping(shown))
        {
            itemBox.Sync();
            (afterTyping ??= new AfterTyping(() => shown, window.Refresh)).Wait();
            return shown!;
        }
        shownEdit = NoteItems.Current?.Id;
        shownLook = look;
        shownKey = key;
        return shown = Page(person, meetings, items);
    }

    /// <summary>
    /// 沒選人、離開人物頁（主視窗換到會議、詞彙）時：下次打開回到各 5 條（同 Mac：主視窗照人重建這一頁，R85.8）
    /// </summary>
    public void Leave()
    {
        FlushDrafts();
        NoteItems.PersonPage = null;
        shownKey = null;
        shownPerson = null;
        showAllItems = showAllMeetings = false;
    }

    /// <summary>離開人物頁、關主視窗、結束拾音：改到一半的那一條存成草稿</summary>
    public void FlushDrafts() => itemBox.Flush();

    bool IsEditing(PersonActionItem entry) => NoteItems.Current?.IsItem(entry) == true;

    /// <summary>
    /// 沒選人時（同 Mac 的 PeopleEmptyView）：「選一個人」。還沒有人時說明怎麼讓拾音認得人，放「錄一段我的聲音…」（R160.10）：
    /// 打開設定的「說話者」頁、直接開錄聲音的對話框；聲紋功能關著、錄音中時停用並寫原因（同設定頁）
    /// </summary>
    FrameworkElement Empty()
    {
        var icon = new FontIcon { Glyph = "\uE716", FontSize = 34, Foreground = Ui.Tertiary };
        TextBlock Centered(TextBlock text)
        {
            text.TextAlignment = TextAlignment.Center;
            text.HorizontalAlignment = HorizontalAlignment.Center;
            return text;
        }
        StackPanel content;
        if (window.State.People.Count == 0)
        {
            var voiceprints = host.Settings.Voiceprints;
            var recording = host.Recorder.IsRecording;
            var record = Ui.Button(L.T("錄一段我的聲音…"), () => App.Current.RecordMyVoice());
            record.IsEnabled = voiceprints && !recording;
            var reason = Ui.Reasoned(record, !voiceprints ? L.T("先到「設定 → 說話者」打開「記住說話者的聲音」") : L.T("錄音中不能錄（麥克風在用）"));
            reason.HorizontalAlignment = HorizontalAlignment.Center;
            reason.Margin = new Thickness(0, 6, 0, 0);
            var description = Centered(Ui.Text(L.T("在逐字稿點「說話者 1」改成名字，拾音就會記住他的聲音。先錄一段自己的聲音，第一場會議就認得你。"), color: Ui.Secondary));
            description.MaxWidth = 340;
            content = Ui.Column(10, icon, Centered(Ui.Text(L.T("還沒有認識的人"), 20, bold: true)), description, reason);
        }
        else content = Ui.Column(10, icon, Centered(Ui.Text(L.T("選一個人"), 20, bold: true)), Centered(Ui.Text(L.T("看一起開過的會議和負責的待辦。"), color: Ui.Secondary)));
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        content.Padding = new Thickness(24);
        return new Grid { Children = { content } };
    }

    /// <summary>
    /// 上面是頁面的標題列（同會議頁：左邊頭像、名字、摘要，右上角「更多」，不跟著捲動），下面是負責的待辦和會議。
    /// 內容跟標題列同樣的左右邊距、整欄寬：負責的待辦那張表右邊跟「更多」對齊（M§60.2）
    /// </summary>
    FrameworkElement Page(PersonOverview person, List<PersonMeeting> meetings, List<PersonActionItem> items)
    {
        var column = new StackPanel { Spacing = 26 };
        // 按「儲存」才發現那一條不在了（重新整理過）：打的字在這裡
        if (NoteItems.Lost is { } lost && lost.PersonPage == person.Id) column.Children.Add(DetailView.LostTextBanner(window, lost.Text));
        column.Children.Add(Section(L.T("負責的待辦"), items.Count == 0
            ? Ui.Text(L.T("會議紀錄裡還沒有這個人負責的待辦。"), Ui.C(14), color: Ui.Secondary)
            // 正在改的那一條收起清單時也留著，不然打的字像是不見了
            : WithShowAll("people.showAllItems", ItemsGrid(showAllItems ? items : items.Where((entry, i) => i < PreviewCount || IsEditing(entry)).ToList()), items.Count,
                showAllItems ? L.F("只顯示最近 %lld 條", PreviewCount) : L.F("顯示全部 %lld 條", items.Count), () => showAllItems = !showAllItems)));
        // 英文是複數（「會議」這個鍵在別處是單數的 Meeting）
        column.Children.Add(Section(MeetingLanguages.Ui("會議", "Meetings"),
            WithShowAll("people.showAllMeetings", MeetingList(person, showAllMeetings ? meetings : meetings.Take(PreviewCount).ToList()), meetings.Count,
                showAllMeetings ? L.F("只顯示最近 %lld 場", PreviewCount) : L.F("顯示全部 %lld 場", meetings.Count), () => showAllMeetings = !showAllMeetings)));
        var scroll = new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(32, 14, 32, 32), Child = Ui.Page(column, 32) },   // 內容欄（R175、W§11.93）
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.Children.Add(Ui.Page(Header(person)));
        Grid.SetRow(scroll, 1);
        page.Children.Add(scroll);
        // 資料改了、換主題、「顯示全部」都整頁重建：焦點在按鈕上時給新的同一顆（design-windows §11.91）
        Reuse.SameAll(page, "people");
        return page;
    }

    /// <summary>超過 PreviewCount 條時清單下面一顆灰色文字按鈕：「顯示全部 N 條」／「只顯示最近 5 條」（R85.8）</summary>
    /// <param name="id">按了字會換、整頁重建：明寫 id，焦點還在它上面（design-windows §11.91）</param>
    FrameworkElement WithShowAll(string id, FrameworkElement list, int count, string text, Action toggle)
    {
        if (count <= PreviewCount) return list;
        var button = Reuse.Same(Ui.Borderless(new Button { Content = Ui.Text(text, Ui.C(13), color: Ui.Secondary, wrap: false), Padding = new Thickness(0, 2, 0, 2) }, Ui.Secondary), id);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => { toggle(); window.Refresh(); };
        return Ui.Column(8, list, button);
    }

    static FrameworkElement Section(string title, UIElement content) =>
        Ui.Column(10, Ui.Heading(title, MeetingLanguage.Zh, Ui.C(18)), content);

    /// <summary>頭像（我的話外圈細的青瓷綠）、名字（我的話旁邊灰字「我」）、摘要；改名、合併、刪除收在右上角的「更多」</summary>
    FrameworkElement Header(PersonOverview person)
    {
        var name = Ui.Heading(person.Name, MeetingLanguage.Zh, 26);
        name.IsTextSelectionEnabled = true;
        name.MaxLines = 1;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(name);
        // 名字旁的鉛筆（R85.6、M§60.2）：打開重新命名的對話框（R102，「更多」、側欄右鍵的「重新命名…」也是這一個）
        // 灰色的鉛筆（R128.6，同會議頁標題旁的鉛筆）
        var personId = person.Id;
        var pencil = Ui.QuietIcon("\uE70F", L.T("重新命名"), L.T("重新命名"), () => window.RenameUi(new RenameTarget.Person(personId)));
        title.Children.Add(pencil);
        if (person.IsMe)
        {
            var me = Ui.Text(L.T("我"), 14, color: Ui.Secondary, wrap: false);
            me.VerticalAlignment = VerticalAlignment.Bottom;
            me.Margin = new Thickness(0, 0, 0, 5);
            title.Children.Add(me);
        }
        var info = Ui.Column(4, title, Ui.Text(SummaryLine(person, longForm: true) + VoiceLine(person), 14, color: Ui.Secondary), Actions(person));
        info.VerticalAlignment = VerticalAlignment.Center;
        var avatar = Ui.Avatar(person.Name, Ui.Person(person.Name), 52, person.IsMe);
        avatar.VerticalAlignment = VerticalAlignment.Center;
        var more = MoreMenu(person);
        more.VerticalAlignment = VerticalAlignment.Top;
        var header = Ui.Bar(avatar, info, more, 16);
        header.Margin = new Thickness(32, 20, 32, 10);
        return header;
    }

    /// <summary>
    /// 「更多」（同會議頁的「更多」：DropDownButton＋MenuFlyout，無障礙名稱「更多」）：項目跟側欄人物列的右鍵選單同一份（R85.7）
    /// </summary>
    DropDownButton MoreMenu(PersonOverview person)
    {
        var menu = new MenuFlyout();
        var button = new DropDownButton { Content = Ui.Row(6, new SymbolIcon(Symbol.More), Ui.Text(L.T("更多"), wrap: false)), Flyout = menu };
        AutomationProperties.SetName(button, L.T("更多"));
        ToolTipService.SetToolTip(button, L.T("重新命名、跟另一個名字合併（同一個人被記成兩個名字時）、移除這個人"));
        foreach (var item in MenuItems(person)) menu.Items.Add(item);
        // 打開時重建：人物可能改了（合併到的名單）
        menu.Opening += (_, _) => Ui.Guard(() =>
        {
            menu.Items.Clear();
            foreach (var item in MenuItems(person)) menu.Items.Add(item);
        });
        return button;
    }

    /// <summary>
    /// 一個人的動作（R85.7，同 Mac 的 PersonMenuItems）：人物頁的「更多」和側欄人物列的右鍵選單共用。
    /// 重新命名…（選那個人、打開重新命名的對話框，R102）、合併到（子選單：其他認識的人）、分隔線、移除這個人…（確認對話框）
    /// </summary>
    /// <param name="sidebar">側欄人物列的右鍵、「⋯」：右邊標 F2、Delete（R105，側欄的鍵盤；人物頁的「更多」焦點不在側欄，不標）</param>
    public List<MenuFlyoutItemBase> MenuItems(PersonOverview person, bool sidebar = false)
    {
        var rename = Ui.Item(L.T("重新命名…"), () => window.RenamePersonUi(person.Id), icon: Symbol.Edit);
        if (sidebar) MenuLook.Hint(rename, MenuLook.Rename);
        var items = new List<MenuFlyoutItemBase> { rename };
        var others = window.State.People.Where(p => p.Id != person.Id).ToList();
        if (others.Count > 0)
        {
            // 同一個人被記成兩個名字時，合併成一個（聲音特徵、會議裡的名字一起改成那個名字）
            var merge = new MenuFlyoutSubItem { Text = L.T("合併到"), Icon = new SymbolIcon(Symbol.People) };
            foreach (var other in others)
                merge.Items.Add(Ui.Item(other.Name, () => _ = window.ConfirmMergePerson(person.Id, other)));
            items.Add(merge);
        }
        items.Add(new MenuFlyoutSeparator());
        var remove = Ui.DangerItem(L.T("移除這個人…"), () => _ = window.ConfirmRemovePerson(person.Id), icon: null, glyph: Ui.RemovePersonGlyph);
        if (sidebar) MenuLook.Hint(remove, MenuLook.Delete);
        items.Add(remove);
        return items;
    }

    /// <summary>
    /// 標題下面看得到的動作（R100、M§74）：「合併到 ▸」（沒有別人時不放）、「移除這個人…」（紅字）；重新命名是名字旁的鉛筆，右上角「更多」照舊
    /// </summary>
    FrameworkElement Actions(PersonOverview person)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(-6, 2, 0, 0) };
        var others = window.State.People.Where(p => p.Id != person.Id).ToList();
        if (others.Count > 0)
        {
            var menu = new MenuFlyout();
            foreach (var other in others)
                menu.Items.Add(Ui.Item(other.Name, () => _ = window.ConfirmMergePerson(person.Id, other)));
            var merge = Ui.Borderless(new DropDownButton { Content = Ui.Row(6, new SymbolIcon(Symbol.People), Ui.Text(L.T("合併到"), 13, wrap: false)), Flyout = menu });
            ToolTipService.SetToolTip(merge, L.T("同一個人被記成兩個名字時，合併成一個"));
            AutomationProperties.SetName(merge, L.T("合併到"));
            row.Children.Add(merge);
        }
        // 圖示同右鍵、「⋯」選單的「移除這個人…」（R160.8）
        var remove = Ui.Borderless(new Button { Content = Ui.Row(6, new FontIcon { Glyph = Ui.RemovePersonGlyph }, Ui.Text(L.T("移除這個人…"), 13, wrap: false)) }, Ui.Danger);
        AutomationProperties.SetName(remove, L.T("移除這個人…"));
        remove.Click += (_, _) => _ = window.ConfirmRemovePerson(person.Id);
        row.Children.Add(remove);
        return row;
    }

    /// <summary>負責的待辦：事項、期限、哪一場會議和時間點（點了打開那場、從那裡播放）。事項雙擊就地改、右鍵和「⋯」改刪（R85.9）</summary>
    FrameworkElement ItemsGrid(List<PersonActionItem> items)
    {
        var grid = new Grid { ColumnSpacing = 18, RowSpacing = 9 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = Ui.C(260) });
        var row = 0;
        void Add(FrameworkElement e, int column)
        {
            while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(e, row);
            Grid.SetColumn(e, column);
            grid.Children.Add(e);
        }
        Add(Ui.Text(L.T("事項"), Ui.C(12), color: Ui.Secondary), 0);
        Add(Ui.Text(L.T("期限"), Ui.C(12), color: Ui.Secondary), 1);
        Add(Ui.Text(L.T("會議"), Ui.C(12), color: Ui.Secondary), 2);
        row++;
        foreach (var entry in items)
        {
            var due = Ui.Text(entry.Item.Due.Length == 0 ? "—" : entry.Item.Due, Ui.C(14), color: entry.Item.Due.Length == 0 ? Ui.Secondary : null, wrap: false);
            Add(ItemCell(entry), 0);
            Add(due, 1);
            Add(MeetingLink(entry), 2);
            row++;
        }
        return grid;
    }

    /// <summary>
    /// 事項那一格：右鍵和滑過時右邊的「⋯」同一份選單、雙擊就地改（同會議頁的紀錄條目）。能直接改的不開文字選取（要拷貝用右鍵）；
    /// 整格（含行尾空白）都要收得到，背景設成透明
    /// </summary>
    FrameworkElement ItemCell(PersonActionItem entry)
    {
        var language = entry.Meeting.MeetingLanguage;
        if (IsEditing(entry))
            return itemBox.Show(NoteItems.Current!, language, SaveEdit, CancelEdit, () => NoteItems.Current is { } edit ? MoreId(edit.MeetingId, edit.Item.Index) : null);
        var task = Ui.Text(entry.Item.Task, Ui.C(14));
        task.Language = Ui.ContentLanguage(language);
        var more = RowMore.Button(menu => FillItemMenu(menu, entry));
        if (entry.Meeting.Id is long meeting) Reuse.Same(more, MoreId(meeting, entry.Index));
        more.VerticalAlignment = VerticalAlignment.Top;
        var cell = new Grid { ColumnSpacing = 4, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cell.Children.Add(task);
        Grid.SetColumn(more, 1);
        cell.Children.Add(more);
        cell.ContextFlyout = RowMore.Context(menu => FillItemMenu(menu, entry));
        cell.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler((_, e) => { if (!RowMore.IsFrom(e.OriginalSource, more)) BeginEdit(entry); }), true);
        RowMore.Attach(cell, more);
        return cell;
    }

    /// <summary>一條待辦的「⋯」重建後認得出是同一顆（design-windows §11.91）：就地編輯關掉後焦點回到它</summary>
    static string MoreId(long meeting, int index) => $"people.more:{meeting}:{index}";

    /// <summary>
    /// 開始就地改一條待辦（雙擊、右鍵「編輯這一條」、DEBUG 的 personitem edit）：在垃圾桶、錄音中、正在處理那場時說原因（R160.7）。
    /// 別條改到一半還沒存：帶回那一條
    /// </summary>
    public void BeginEdit(PersonActionItem entry)
    {
        itemBox.Flush();
        var began = NoteItems.BeginPerson(entry, listed);
        window.Refresh();
        if (!began && listed.Any(IsEditing)) itemBox.BringBack();
    }

    /// <summary>「儲存」、Enter：改的是那場會議的紀錄，存成一個版本（同會議頁）。那場這時不能改就說原因、框留著，打的字不會不見</summary>
    public void SaveEdit(string text)
    {
        if (NoteItems.Current is { } edit && host.Controller.PersonItemBlockedReason(edit.MeetingId) is { } reason)
        {
            window.ShowNotice(reason);
            return;
        }
        // 「一起改逐字稿」的提示條在會議頁，這時看不到
        NoteItems.Save(text, offersTermFix: false);
        window.Refresh();
    }

    public void CancelEdit()
    {
        NoteItems.Cancel();
        window.Refresh();
    }

    /// <summary>這一頁的第幾條待辦（DEBUG 的 personitem）</summary>
    public PersonActionItem? ItemAt(int index) => listed.ElementAtOrDefault(index);

    /// <summary>一條待辦的選單（同 Mac 的 itemMenu）：拷貝、打開這場會議、分隔線、編輯這一條、刪除這一條（不確認；停用時寫原因）</summary>
    void FillItemMenu(MenuFlyout menu, PersonActionItem entry)
    {
        var id = entry.Meeting.Id ?? 0;
        menu.Items.Add(Ui.Item(L.T("拷貝"), () => Copy.Text(entry.Item.Task), icon: Symbol.Copy));
        menu.Items.Add(Ui.Item(L.T("打開這場會議"), () => Open(id, TimeFormat.Seconds(entry.Item.Time)), glyph: Ui.OpenGlyph));
        menu.Items.Add(new MenuFlyoutSeparator());
        var reason = host.Controller.PersonItemBlockedReason(id);
        menu.Items.Add(MenuLook.Reason(Ui.Item(L.T("編輯這一條"), () => BeginEdit(entry), reason is null, Symbol.Edit), reason));
        menu.Items.Add(MenuLook.Reason(Ui.DangerItem(L.T("刪除這一條"), () =>
        {
            host.Controller.DeletePersonActionItem(entry);
            window.Refresh();
        }, reason is null), reason));
    }

    /// <summary>會議的標題和時間點：點了切回「會議」、選那場、從那裡播放（M§60.2）</summary>
    FrameworkElement MeetingLink(PersonActionItem entry)
    {
        var id = entry.Meeting.Id ?? 0;
        var title = Ui.Text(entry.Meeting.DisplayTitle, Ui.C(13), wrap: false);
        title.Language = Ui.ContentLanguage(entry.Meeting.MeetingLanguage);
        var content = new Grid { ColumnSpacing = 6 };
        // 標題放得下時照內容寬，放不下時切掉（時間點一直看得到）
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(title);
        if (entry.Item.Time.Length > 0)
        {
            var time = Ui.Text(entry.Item.Time, Ui.C(13), color: Ui.Secondary, wrap: false);   // 時間點一律灰色（R127.4）
            Grid.SetColumn(time, 1);
            content.Children.Add(time);
        }
        // 對比主題：字跟著超連結的顏色（自己給的文字顏色、反白的顏色會讓它看起來不像連結，滑過去也不會反白）
        var button = new HyperlinkButton { Content = Ui.FollowForeground(content), Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top };
        if (!Ui.HighContrast) button.Foreground = Ui.Primary;
        ToolTipService.SetToolTip(button, L.T("打開這場會議，跳到這裡"));
        AutomationProperties.SetName(button, entry.Item.Time.Length > 0 ? $"{entry.Meeting.DisplayTitle} {entry.Item.Time}" : entry.Meeting.DisplayTitle);
        button.Click += (_, _) => Open(id, TimeFormat.Seconds(entry.Item.Time));
        return button;
    }

    /// <summary>一起開過的會議：日期、標題、他說了多久；點了打開那場</summary>
    FrameworkElement MeetingList(PersonOverview person, List<PersonMeeting> meetings)
    {
        var list = new StackPanel { Spacing = 4 };
        foreach (var entry in meetings)
        {
            var date = Ui.Text(entry.Meeting.MeetingDate, Ui.C(14), color: Ui.Secondary, wrap: false);
            var title = Ui.Text(entry.Meeting.DisplayTitle, Ui.C(14), wrap: false);
            title.Language = Ui.ContentLanguage(entry.Meeting.MeetingLanguage);
            var spoke = Ui.Text(Spoke(entry.Seconds), Ui.C(13), color: Ui.Secondary, wrap: false);
            // 這場的聲音拿來認他（R130.4）：沒有的列留同樣的寬度（透明），說了多久那一欄才對齊
            var voice = new FontIcon { Glyph = VoiceGlyph, FontSize = Ui.C(12), Foreground = Ui.Secondary, Opacity = entry.UsesVoice ? 1 : 0, VerticalAlignment = VerticalAlignment.Center };
            if (entry.UsesVoice) ToolTipService.SetToolTip(voice, L.T("用這場的聲音認得他"));
            var row = Ui.Bar(date, title, Ui.Row(8, spoke, voice), 14);
            var button = new Button
            {
                // 對比主題：字跟著按鈕的前景色（滑過去是反白的字，Ui.FollowForeground）
                Content = Ui.FollowForeground(row), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(6, 4, 6, 4),
            };
            ToolTipService.SetToolTip(button, L.T("打開這場會議"));
            string[] parts = entry.UsesVoice
                ? [entry.Meeting.MeetingDate, entry.Meeting.DisplayTitle, Spoke(entry.Seconds), L.T("用這場的聲音認得他")]
                : [entry.Meeting.MeetingDate, entry.Meeting.DisplayTitle, Spoke(entry.Seconds)];
            AutomationProperties.SetName(button, string.Join(MeetingLanguages.Ui("，", ", "), parts));
            var id = entry.Id;
            button.Click += (_, _) => Open(id, null);
            list.Children.Add(MeetingLinkRow(button, menu => FillMeetingMenu(menu, person, entry)));
        }
        return list;
    }

    /// <summary>Segoe Fluent 的 Microphone、MicOff（Mac 的 waveform、waveform.slash）</summary>
    const string VoiceGlyph = "\uE720";
    const string NoVoiceGlyph = "\uEC54";

    /// <summary>會議列的右鍵和「⋯」（R130.4、同 Mac 的 meetingMenu）：用／不要用這場的聲音認他、分隔線、打開這場會議</summary>
    void FillMeetingMenu(MenuFlyout menu, PersonOverview person, PersonMeeting entry)
    {
        if (host.Settings.Voiceprints)
        {
            if (entry.UsesVoice)
                menu.Items.Add(Ui.Item(L.T("不要用這場的聲音認他"), () => host.Controller.SetMeetingVoice(person.Id, entry.Meeting, on: false), glyph: NoVoiceGlyph));
            else if (entry.CanUseVoice)
                menu.Items.Add(Ui.Item(L.T("用這場的聲音認他"), () => host.Controller.SetMeetingVoice(person.Id, entry.Meeting, on: true), glyph: VoiceGlyph));
            if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        }
        var id = entry.Id;
        menu.Items.Add(Ui.Item(L.T("打開這場會議"), () => Open(id, null), glyph: Ui.OpenGlyph));
    }

    /// <summary>
    /// 人物頁、系列頁裡的一場會議（R100、同 Mac 的 MeetingLinkMenuItems）：右鍵和滑過時右邊的「⋯」同一份選單（打開；系列頁多「移出」）
    /// </summary>
    public static FrameworkElement MeetingLinkRow(Button button, Action<MenuFlyout> fill)
    {
        var more = RowMore.Button(fill);
        more.HorizontalAlignment = HorizontalAlignment.Right;
        more.Margin = new Thickness(0, 0, -30, 0);
        var row = new Grid { Padding = new Thickness(0, 0, 30, 0) };
        row.Children.Add(button);
        row.Children.Add(more);
        button.ContextFlyout = RowMore.Context(fill);
        RowMore.Attach(row, more);
        return row;
    }

    /// <summary>從人物頁打開一場會議（切回「會議」）；有時間點時切到逐字稿、從那裡播放</summary>
    void Open(long meetingId, double? seconds)
    {
        if (seconds is double at && host.ShowMeetingAt is { } show) show(meetingId, at);
        else window.Reveal(meetingId);
    }

    /// <summary>「N 場會議・最近 &lt;日期&gt;」；人物頁上方用長的寫法</summary>
    public static string SummaryLine(PersonOverview person, bool longForm = false)
    {
        if (person.LastMeetingDate is not { } date)
            return person.IsMe ? L.T("錄過你的聲音，還沒有一起開過會議") : L.T("還沒有一起開過會議");
        return longForm ? L.F("一起開過 %lld 場會議，最近 %@", person.MeetingCount, date) : L.F("%lld 場會議・最近 %@", person.MeetingCount, date);
    }

    /// <summary>「・用 M 場的聲音認得他」（R130.5、同 Mac 的 voiceLine）；錄過我的聲音的加「和錄的聲音」；都沒有不寫</summary>
    public static string VoiceLine(PersonOverview person) => (person.VoiceMeetings, person.IsMe) switch
    {
        (0, false) => "",
        (0, true) => L.T("・用錄的聲音認得他"),
        (var n, false) => L.F("・用 %lld 場的聲音認得他", n),
        (var n, true) => L.F("・用 %lld 場的聲音和錄的聲音認得他", n),
    };

    static string Spoke(double seconds)
    {
        var minutes = (long)Math.Round(seconds / 60, MidpointRounding.AwayFromZero);
        return minutes < 1 ? L.T("說了不到 1 分鐘") : L.F("說了 %lld 分鐘", minutes);
    }
}
