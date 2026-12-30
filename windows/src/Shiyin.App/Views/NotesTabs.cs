using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services;

namespace Shiyin.App.Views;

/// <summary>
/// 「紀錄」分頁和逐字稿頂部的「我的筆記」（同 Mac 的 NotesPage、ReviewChip、UserNotesDisclosure，R44.1～R44.3、R128.4）：
/// 閱讀的欄位寬度上限約 680；可以切換成編輯模式（R6.6），按「完成」存成新的版本，切到別的分頁、別場會議時自動存
/// </summary>
public sealed class NotesTabs
{
    readonly AppHost host;
    readonly MainWindow window;
    readonly ReviewDraft draft;
    NotesEditor? editor;

    /// <summary>會議紀錄的編輯器開著（雲端紀錄：這時別台的版本先不套用，M§117.3）。只改一條的不算，會跟上新的版本（<see cref="NoteItemEditing.Settle"/>）</summary>
    public bool Editing => editor is not null;
    readonly TextBox userNotes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    readonly UserNotesBox notesBox;
    /// <summary>心智圖的縮放（R91、design-windows §11.24）：整頁重畫時留著；mindMapMeeting 是哪一場的</summary>
    public MindMapZoom MindMapZoom { get; } = new();
    long? mindMapMeeting;
    ScrollViewer? mindMapPage;

    public NotesTabs(AppHost host, MainWindow window, ReviewDraft draft)
    {
        this.host = host;
        this.window = window;
        this.draft = draft;
        itemBox = new NoteItemBox(window, NoteItems, "notes.editor");
        notesBox = new UserNotesBox(window.State, userNotes, () => host.Player.IsPlaying ? host.Player.CurrentTime : null);
        // 點了別的時間點、在播放條上換位置、換會議（M§101.2）：那兩列就地換樣子，不整頁重畫（重畫會捲回最上面）
        host.Player.AnchorChanged += () => Ui.Guard(UpdateAnchor);
        repaint = new AfterTyping(() => page, window.Refresh);
    }

    void Seek(double seconds) => host.Player.Seek(seconds);
    Action<double>? SeekIfLoaded => host.Player.IsLoaded ? Seek : null;

    /// <summary>切到別的分頁、別場會議、結束拾音：編輯中的會議紀錄自動存，改到一半的那一條存成草稿，不丟掉打的字</summary>
    public void FlushEditor()
    {
        itemBox.Flush();
        // 存不進去（空間滿了）：留在編輯器裡，打的字不會不見
        if (editor is not { } e || !host.Controller.FinishNotesEdit(e.Notes, e.Base, e.MeetingId, automatically: true)) return;
        editor = null;
        // 沒改過的不用存、也就沒有人重畫：收到系統匣再打開還是那個編輯器，之後打的字不會存。這裡常常是在重畫裡叫的，晚一輪再畫
        window.DispatcherQueue.TryEnqueue(() => Ui.Guard(window.Refresh));
    }

    /// <summary>放棄改動的確認開著：再按一次取消、Esc 不理（同時只能開一個 ContentDialog）</summary>
    bool discarding;

    /// <summary>按「完成」「取消」、Esc。改過之後取消要先確認，不然整份改的字一下就不見（R160.21、M§140）；沒改過直接關</summary>
    async Task FinishEditor(NotesEditor e, bool save)
    {
        if (discarding) return;
        if (!save && !MeetingNotes.Same(e.Notes, e.Base))
        {
            discarding = true;
            try
            {
                if (!await Dialogs.Confirm(window, L.T("放棄這些改動？"), L.T("會議紀錄會回到編輯前的樣子。"), L.T("放棄"), destructive: true)) return;
            }
            finally { discarding = false; }
        }
        // 確認開著時換了會議：已經照「換會議自動存」收好了
        if (editor != e || (save && !host.Controller.FinishNotesEdit(e.Notes, e.Base, e.MeetingId))) return;
        editor = null;
        window.Refresh();
    }

    public void SaveUserNotes() => notesBox.Save();

    /// <summary>「我的筆記」有還沒存的字</summary>
    public bool UnsavedNotes => notesBox.Unsaved;

    /// <summary>心智圖回到預設的倍數（R91.3）：換會議、換分頁、切回條列、編輯</summary>
    public void ResetMindMapZoom() => MindMapZoom.Value = null;

    static StackPanel Column() => new() { Spacing = 26 };

    /// <summary>上一次畫的那一頁：哪一場、條列還是人物、哪一版、文字大小</summary>
    (long Meeting, string View, long? Version, double Width)? readingKey;
    ReadingColumn? readingColumn;
    ScrollViewer? readingScroll;

    /// <summary>
    /// 閱讀的欄位就是內容欄（`Ui.Page`，R175）：跟著視窗變寬、太寬就置中，文字放大時跟著變寬（R59.2）。同一頁重畫（背景的工作做完、改了一條）時用同一個捲動區、
    /// 只換裡面的內容：每次都建新的會跳回最上面（design-windows §11.89）
    /// </summary>
    ScrollViewer Reading(MeetingDetail detail, string view, UIElement column)
    {
        var key = (detail.Meeting.Id!.Value, view, window.State.ViewingNotes?.VersionId, Ui.ContentScale);
        if (readingScroll is not null && readingColumn is not null && readingKey == key)
        {
            readingColumn.Replace(column);
            return readingScroll;
        }
        readingKey = key;
        readingColumn = Ui.Page(column, 32);   // 內容欄（R175、W§11.93）
        return readingScroll = Ui.Scroll(readingColumn, 32);
    }

    /// <summary>
    /// 一段：標題（宋體、小一號，M§101.1）在上面，內容放進卡片（R127.1）。copyText 給了的話標題旁有「拷貝這一段」（R155、GitHub #53，同 Mac）：
    /// 滑過整段、鍵盤移到它時才看得到（看不到時也留著位置），標題那一行的右鍵也有
    /// </summary>
    FrameworkElement Section(string title, MeetingLanguage language, UIElement content, string? copyText = null)
    {
        var heading = Ui.Heading(title, language, Ui.C(16));
        if (copyText is null) return Ui.Column(8, heading, Ui.NotesCard(content));
        var copy = Ui.QuietIcon("\uE8C8", L.T("拷貝這一段"), L.T("拷貝這一段"), () => Copy.Text(copyText), 13);
        copy.Opacity = 0;
        var header = Ui.Row(6, heading, copy);
        header.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);   // 整行都收得到右鍵
        var menu = new MenuFlyout();
        menu.Items.Add(Ui.Item(L.T("拷貝這一段"), () => Copy.Text(copyText), icon: Symbol.Copy));
        header.ContextFlyout = menu;
        var section = Ui.Column(8, header, Ui.NotesCard(content));
        var pointerInside = false;
        void Update() => copy.Opacity = pointerInside || copy.FocusState != FocusState.Unfocused ? 1 : 0;
        section.PointerEntered += (_, _) => { pointerInside = true; Update(); };
        section.PointerExited += (_, _) => { pointerInside = false; Update(); };
        copy.GotFocus += (_, _) => Update();
        copy.LostFocus += (_, _) => Update();
        return section;
    }

    // MARK: 時間點那一欄、正在播放的那一條（M§101.1、§101.2、R127.2、R127.3）

    /// <summary>「⋯」的寬度加欄距：沒有「⋯」的列（待辦表格的時間點、議題名稱）右邊補這麼多，時間點才跟條目的上下對齊（同 Mac 的 menuInset）</summary>
    const double MoreInset = 24 + 10;

    /// <summary>這一頁的條目、議題：anchor → 那一列、時間點（Player.Anchor 變了時就地換樣子）。每次建頁重來</summary>
    readonly Dictionary<string, List<(Grid Row, UIElement? Time)>> anchorRows = [];
    string? shownAnchor;

    /// <summary>
    /// 時間點那一欄（R127.2）：靠右、最小寬度 44×文字大小，沒有時間點的列也留同樣的寬，內容的右緣才對齊。
    /// 按了記住是從這一條播的（anchor），那一條的時間點變強調色、整列淡淡的底
    /// </summary>
    FrameworkElement TimeColumn(string time, string? anchor, out UIElement? button, bool menuInset = false)
    {
        var cell = new Grid { MinWidth = Ui.C(44), Margin = new Thickness(0, 0, menuInset ? MoreInset : 0, 0), VerticalAlignment = VerticalAlignment.Top };
        button = null;
        if (time.Length > 0)
        {
            Action<double>? seek = host.Player.IsLoaded ? s => host.Player.Seek(s, true, anchor) : null;
            var element = (FrameworkElement)Ui.Time(time, seek, size: Ui.C(13), active: anchor is not null && anchor == host.Player.Anchor);
            element.HorizontalAlignment = HorizontalAlignment.Right;
            element.VerticalAlignment = VerticalAlignment.Top;
            cell.Children.Add(element);
            button = element;
        }
        return cell;
    }

    /// <summary>正在播放的那一列（R127.3）：淡淡的青瓷綠圓角底（左右多 6、上下多 3，負的外距吃掉，字的位置不動）。對比主題時是反白顏色的細框</summary>
    void RegisterAnchor(string anchor, Grid row, UIElement? time)
    {
        row.Padding = new Thickness(6, 3, 6, 3);
        row.Margin = new Thickness(-6, -3, -6, -3);
        row.CornerRadius = new CornerRadius(6);
        if (!anchorRows.TryGetValue(anchor, out var list)) anchorRows[anchor] = list = [];
        list.Add((row, time));
        if (anchor == host.Player.Anchor) MarkPlaying(row, time, true);
    }

    static void MarkPlaying(Grid row, UIElement? time, bool on)
    {
        if (Ui.HighContrast)
        {
            row.BorderBrush = on ? Ui.Celadon : null;
            row.BorderThickness = new Thickness(on ? 1 : 0);
        }
        row.Background = on && !Ui.HighContrast ? Ui.Tint(Ui.CeladonColor, 0.10) : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        if (time is not null) Ui.SetTimeActive(time, on);
    }

    void UpdateAnchor()
    {
        if (shownAnchor is { } old && anchorRows.TryGetValue(old, out var before))
            foreach (var (row, time) in before) MarkPlaying(row, time, false);
        shownAnchor = host.Player.Anchor;
        if (shownAnchor is { } now && anchorRows.TryGetValue(now, out var after))
            foreach (var (row, time) in after) MarkPlaying(row, time, true);
    }

    // MARK: 紀錄的條目：雙擊就地改、右鍵、「⋯」（R100、M§74）

    /// <summary>正在改的那一條、打到一半的字：人物頁的待辦也是這一份（R85.9）</summary>
    NoteItemEditing NoteItems => host.Controller.NoteItems;
    readonly NoteItemBox itemBox;
    /// <summary>這次重畫有放編輯框：沒有就是現在的顯示方式（條列、人物、心智圖）看不到那一條</summary>
    bool itemShown;
    /// <summary>就地編輯框關掉時焦點給哪一顆「⋯」：框放在哪一列就是那一列的（人物檢視裡同一條待辦可能在好幾張卡片，框在動手的那一張，見 editingSuffix）</summary>
    string? editorReturnId;
    /// <summary>
    /// 就地編輯是從哪一張人物卡片開始的（「⋯」id 後面的那段；不是卡片是空字串）。有好幾位負責人的待辦每張卡片都有，
    /// 編輯框只放在動手的那一張（共用的編輯框放進一張就從另一張拿走，原本會跑到最後一張）
    /// </summary>
    string editingSuffix = "";
    /// <summary>這次重畫時人物檢視把編輯框放在哪一張（<see cref="editingSuffix"/> 那張不在了時是第一張）</summary>
    string? editorCard;

    /// <summary>正在就地改的那一條（只算目前這場會議、目前的版本；在垃圾桶裡不能改，還原了再接著改）</summary>
    public NoteItemRef? EditingItem(MeetingDetail? detail) =>
        NoteItems.Current is { } edit && edit.MeetingId == detail?.Meeting.Id && detail.Meeting.DeletedAt is null && window.State.ViewingNotes is null ? edit.Item : null;

    /// <summary>會議頁重畫的一開始（提示條在分頁上面）：剛打的字先收進來，再接上次改到一半的、跟上新的紀錄</summary>
    public void SettleEditing(MeetingDetail detail)
    {
        itemBox.Flush();
        NoteItems.Settle(detail.Meeting.Id!.Value, detail.Notes);
        NoteItems.Restore(detail.Meeting, detail.Notes);
    }

    /// <summary>能不能就地改：有紀錄、不在垃圾桶、沒在錄這場、沒在處理（同「編輯」按鈕）、沒有在看以前的版本（R115.2，改到的會是目前的版本）</summary>
    bool CanEdit(MeetingDetail detail) => detail.Notes is not null && detail.Meeting.DeletedAt is null && host.Recorder.MeetingId != detail.Meeting.Id
        && !host.Controller.NotesLocked(detail) && editor is null && window.State.ViewingNotes is null;

    /// <summary>不能就地改的原因（R160.7，同 Mac 的 noteEditBlockedReason）；能改、或不用說（沒有紀錄、編輯器開著）時 null</summary>
    string? EditBlockedReason(MeetingDetail detail)
    {
        if (CanEdit(detail)) return null;
        if (detail.Meeting.DeletedAt is not null) return L.T("垃圾桶裡的會議不能編輯，先還原");
        if (host.Recorder.MeetingId == detail.Meeting.Id) return L.T("錄音中不能編輯");
        if (host.Controller.NotesLocked(detail)) return L.T("正在處理這場會議，完成後才能編輯");
        if (window.State.ViewingNotes is not null) return L.T("正在看以前的版本，回到目前的版本才能編輯");
        return null;
    }

    /// <summary>開始就地改一條（雙擊、右鍵「編輯這一條」、DEBUG 的 noteitem editui）</summary>
    public void BeginEdit(MeetingDetail detail, NoteItemRef item, string suffix = "")
    {
        if (!CanEdit(detail)) return;
        itemBox.Flush();
        if (NoteItems.Begin(detail.Meeting.Id!.Value, item, detail.Notes!))
        {
            editorReturnId = null;
            editingSuffix = suffix;
            window.Refresh();
            return;
        }
        // 沒有換過去：帶回正在改的那一條。每個人的重點只在「人物」、其他的在「條列」，看不到的換過去，不然沒有地方按「儲存」「取消」
        if (EditingItem(detail) is not { } kept) return;
        if (!itemShown)
        {
            host.Settings.Set(AppSettings.NotesViewKey, kept.Section == NoteSection.Person ? "people" : "list");
            window.Refresh();
        }
        itemBox.BringBack();
    }

    public void CancelEdit()
    {
        NoteItems.Cancel();
        window.Refresh();
    }

    /// <summary>「儲存」、Enter（DEBUG 的 noteitem save）</summary>
    public void SaveEdit(string text)
    {
        // 正在整理、錄音中：框留著，等能存的時候再存，打的字不會不見
        if (window.State.Detail is { } now && EditBlockedReason(now) is { } reason)
        {
            window.ShowNotice(reason);
            return;
        }
        NoteItems.Save(text);
        window.Refresh();
    }

    /// <summary>就地改的輸入框：Enter 儲存、Esc 取消；待辦只改事項</summary>
    FrameworkElement ItemEditor(MeetingLanguage language)
    {
        itemShown = true;
        return itemBox.Show(NoteItems.Current!, language, SaveEdit, CancelEdit, () => NoteItems.Current is { } edit ? editorReturnId ?? MoreId(edit.Item) : null);
    }

    /// <summary>一條紀錄的「⋯」重建後認得出是同一顆（design-windows §11.91）：就地編輯關掉後焦點回到它</summary>
    static string MoreId(NoteItemRef r) => $"notes.more:{r.Section}:{r.Index}:{r.Sub}";

    /// <summary>一條紀錄的選單（同 Mac 的 NoteItemMenuItems）：拷貝、從這裡播放（有時間點、有錄音時）、編輯這一條、刪除這一條（不確認，可以復原上一版）</summary>
    void FillItemMenu(MenuFlyout menu, MeetingDetail detail, NoteItemRef r, string text, string time, string suffix = "")
    {
        menu.Items.Add(Ui.Item(L.T("拷貝"), () => Copy.Text(text), icon: Symbol.Copy));
        if (TimeFormat.Seconds(time) is double seconds && host.Player.IsLoaded)
            menu.Items.Add(Ui.Item(L.T("從這裡播放"), () => host.Player.Seek(seconds, true), icon: Symbol.Play));
        menu.Items.Add(new MenuFlyoutSeparator());
        var editable = CanEdit(detail);
        var reason = EditBlockedReason(detail);
        var original = detail.Notes?.TextAt(r);
        menu.Items.Add(MenuLook.Reason(Ui.Item(L.T("編輯這一條"), () => BeginEdit(detail, r, suffix), editable, Symbol.Edit), reason));
        menu.Items.Add(MenuLook.Reason(Ui.DangerItem(L.T("刪除這一條"), () =>
            // 照原文找（M§74）。不能用 text：人物檢視的待辦是「事項（期限…）」
            host.Controller.DeleteNoteItem(detail.Meeting.Id!.Value, r, original), editable), reason));
    }

    /// <summary>
    /// 右鍵、雙擊就地改、滑過時的「⋯」。能直接改的條目不開文字選取（同 Mac a8a59e8，M§74）：開了的話右鍵是系統的文字選單（拷貝、全選）、
    /// 雙擊只選到一個詞；拷貝用右鍵的「拷貝」。整行（含行尾空白）都要收得到，列的背景設成透明（沒有背景的 Panel 空白處點不到）
    /// </summary>
    void ItemActions(Panel row, Button more, MeetingDetail detail, NoteItemRef r, string itemText, string time, string suffix = "")
    {
        row.Background ??= new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        row.ContextFlyout = RowMore.Context(menu => FillItemMenu(menu, detail, r, itemText, time, suffix));
        row.AddHandler(UIElement.DoubleTappedEvent, new Microsoft.UI.Xaml.Input.DoubleTappedEventHandler((_, e) => { if (!RowMore.IsFrom(e.OriginalSource, more)) BeginEdit(detail, r, suffix); }), true);
        RowMore.Attach(row, more);
    }

    FrameworkElement? ExpandedCard(MeetingDetail detail, NoteItemRef r, string idSuffix = "") =>
        draft.Expanded == r && detail.ReviewLinks.TryGetValue(r, out var indexes)
            ? ReviewRows.Card(detail, indexes, draft, host, window, "review.card.item" + idSuffix, MarkerId(r) + idSuffix, MoreId(r) + idSuffix) : null;

    /// <summary>一條紀錄的「？」（同 <see cref="MoreId"/>）</summary>
    static string MarkerId(NoteItemRef r) => $"notes.marker:{r.Section}:{r.Index}:{r.Sub}";

    /// <summary>
    /// 一條一列（M§101.1）：內容撐滿、待確認的「？」、時間點那一欄靠右、滑過才出現的「⋯」。卡片裡一條一條本來就分得開，不放圓點
    /// </summary>
    /// <param name="idSuffix">「⋯」的 id 後面加的（design-windows §11.91）：人物檢視裡有好幾位負責人的待辦每張卡片都有，加上是哪一張，同一個視窗裡才不會重複</param>
    UIElement Items(IEnumerable<MeetingNotes.Item> items, MeetingLanguage language, MeetingDetail detail, Func<int, NoteItemRef> refOf, string idSuffix = "")
    {
        var panel = new StackPanel { Spacing = 9 };
        var index = 0;
        foreach (var item in items)
        {
            var r = refOf(index++);
            // 就地改這一條（R100）；好幾張卡片都有這一條時只放在 editorCard 那一張
            if (EditingItem(detail) == r && (idSuffix.Length == 0 || idSuffix == editorCard))
            {
                panel.Children.Add(ItemEditor(language));
                editorReturnId = MoreId(r) + idSuffix;
                continue;
            }
            var text = Ui.Text(item.Text, Ui.C(14));   // 不開文字選取（見 ItemActions）
            text.Language = Ui.ContentLanguage(language);
            var more = Reuse.Same(RowMore.Button(menu => FillItemMenu(menu, detail, r, item.Text, item.Time, idSuffix)), MoreId(r) + idSuffix);
            more.VerticalAlignment = VerticalAlignment.Top;
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(text);
            if (ReviewRows.Marker(detail, r, draft, window, MarkerId(r) + idSuffix) is FrameworkElement marker)
            {
                marker.VerticalAlignment = VerticalAlignment.Top;
                Grid.SetColumn(marker, 1);
                row.Children.Add(marker);
            }
            var time = TimeColumn(item.Time, r.Anchor, out var button);
            Grid.SetColumn(time, 2);
            row.Children.Add(time);
            Grid.SetColumn(more, 3);
            row.Children.Add(more);
            ItemActions(row, more, detail, r, item.Text, item.Time, idSuffix);
            RegisterAnchor(r.Anchor, row, button);
            panel.Children.Add(ExpandedCard(detail, r, idSuffix) is { } card ? Ui.Column(8, row, card) : row);
        }
        return panel;
    }

    UIElement ActionItems(List<MeetingNotes.ActionItem> items, MeetingLanguage language, MeetingDetail detail)
    {
        // 四欄：負責人、事項、期限、時間點（靠右，M§101.1、R127.2）；「？」和「⋯」留在事項那一欄的最後
        var grid = new Grid { ColumnSpacing = 18, RowSpacing = 9 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var rows = 0;
        void Add(FrameworkElement e, int row, int column, int span = 1)
        {
            while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(e, row);
            Grid.SetColumn(e, column);
            if (span > 1) Grid.SetColumnSpan(e, span);
            grid.Children.Add(e);
        }
        Add(Ui.Text(L.T("負責人"), Ui.C(12), color: Ui.Secondary), rows, 0);
        Add(Ui.Text(L.T("事項"), Ui.C(12), color: Ui.Secondary), rows, 1);
        Add(Ui.Text(L.T("期限"), Ui.C(12), color: Ui.Secondary), rows++, 2);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var r = NoteItemRef.ActionItems(i);
            var owner = Ui.Text(item.Owner.Length == 0 ? L.T("未指定") : item.Owner, Ui.C(14), color: item.Owner.Length == 0 ? Ui.Signal : null, wrap: false);
            owner.Language = Ui.ContentLanguage(language);
            var task = Ui.Text(item.Task, Ui.C(14));   // 不開文字選取（見 ItemActions）
            task.Language = Ui.ContentLanguage(language);
            var more = Reuse.Same(RowMore.Button(menu => FillItemMenu(menu, detail, r, item.Task, item.Time)), MoreId(r));
            // 負責人是這場的說話者時放他的頭像（M§58.2、R83.2）
            if (detail.SpeakerIdx(item.Owner) is int speaker)
            {
                var avatar = Ui.Avatar(item.Owner, Ui.Speaker(speaker), Ui.C(18), speaker == detail.SelfIdx);
                avatar.VerticalAlignment = VerticalAlignment.Center;
                owner.VerticalAlignment = VerticalAlignment.Center;
                var chip = Ui.Row(6, avatar, owner);
                chip.VerticalAlignment = VerticalAlignment.Top;
                Add(chip, rows, 0);
            }
            else Add(owner, rows, 0);
            var time = TimeColumn(item.Time, r.Anchor, out var button, menuInset: true);
            // 就地改只改事項（R100）：負責人、期限照舊用「編輯」
            if (EditingItem(detail) == r)
            {
                Add(ItemEditor(language), rows, 1);
                editorReturnId = MoreId(r);
            }
            else
            {
                // 外面包一層撐滿事項那一欄：行尾的空白也能右鍵、雙擊
                var cell = new Grid { ColumnSpacing = 8 };
                cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                cell.Children.Add(task);
                if (ReviewRows.Marker(detail, r, draft, window, MarkerId(r)) is FrameworkElement marker)
                {
                    marker.VerticalAlignment = VerticalAlignment.Top;
                    Grid.SetColumn(marker, 1);
                    cell.Children.Add(marker);
                }
                more.VerticalAlignment = VerticalAlignment.Top;
                Grid.SetColumn(more, 2);
                cell.Children.Add(more);
                ItemActions(cell, more, detail, r, item.Task, item.Time);
                RegisterAnchor(r.Anchor, cell, button);
                Add(cell, rows, 1);
            }
            Add(Ui.Text(item.Due.Length == 0 ? "—" : item.Due, Ui.C(14), color: item.Due.Length == 0 ? Ui.Secondary : null, wrap: false), rows, 2);
            Add(time, rows++, 3);
            if (ExpandedCard(detail, r) is { } card) Add(card, rows++, 0, 4);
        }
        return grid;
    }

    /// <summary>
    /// 人物（R92、M§66、design-windows §11.25，同 Mac 的 PeopleNotes）：每位說話者一張，頭像、名字、說了多久，重點（時間點、待確認的標記）、
    /// 負責的待辦。這場的紀錄還沒有每個人的重點時說明原因；有兩位以上說話者時可以只補上這一段（其他段落不動）
    /// </summary>
    FrameworkElement PeopleNotes(MeetingDetail detail, MeetingNotes notes, MeetingLanguage language)
    {
        if (!notes.People.Any(p => p.Points.Count > 0))
        {
            var panel = Ui.Column(12);
            panel.Margin = new Thickness(0, 10, 0, 0);
            if (detail.Speakers.Count < 2)
                panel.Children.Add(Ui.Text(L.T("這場會議只有一位說話者（或沒有辨識說話者），沒有依人物整理的重點。"), Ui.C(14), color: Ui.Secondary));
            else
            {
                panel.Children.Add(Ui.Text(L.T("這場的會議紀錄還沒有每個人的重點。"), Ui.C(14), color: Ui.Secondary));
                var title = L.T("產生每個人的重點");
                var button = new Button { Content = Ui.Row(8, new SymbolIcon(Symbol.People), Ui.Text(title, wrap: false)), HorizontalAlignment = HorizontalAlignment.Left };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title);
                button.IsEnabled = window.State.DetailStatus?.IsActive != true;
                var id = detail.Meeting.Id!.Value;
                button.Click += (_, _) => host.Controller.GeneratePeopleNotes(id);
                // 停用時寫原因（R160.7）
                panel.Children.Add(Ui.Reasoned(button, L.T("正在處理這場會議，完成後才能產生"),
                    L.T("用整理工具依說話者整理每個人的重點；摘要、決議、待辦這些段落不會變")));
            }
            return panel;
        }
        // 每個人一張卡片（M§101.1）
        var cards = new StackPanel { Spacing = 16, Margin = new Thickness(0, 10, 0, 0) };
        var peopleCards = detail.PeopleCards(notes);
        // 正在改的待辦在好幾張卡片：放在動手的那一張；那張不在了（改了負責人、從別的檢視開始的）放第一張
        var holders = EditingItem(detail) is { } editing
            ? peopleCards.Where(c => c.Owned.Exists(o => NoteItemRef.ActionItems(o.Index) == editing)).Select(c => $"@{c.Index}").ToList()
            : [];
        editorCard = holders.Contains(editingSuffix) ? editingSuffix : holders.FirstOrDefault();
        foreach (var card in peopleCards) cards.Children.Add(Ui.NotesCard(PersonCard(card, language, detail)));
        return cards;
    }

    /// <summary>
    /// 一個人：頭像（顏色跟逐字稿的說話者一樣，對不到說話者時照名字算，同人物頁；「我」有外圈）、名字、「說了 N 分鐘（P%）」，
    /// 下面是重點，再下面是負責的待辦（「事項（期限 日期）」，待確認的標記連到原本的待辦）
    /// </summary>
    FrameworkElement PersonCard(MeetingDetail.PersonCard card, MeetingLanguage language, MeetingDetail detail)
    {
        var name = card.Person.Name;
        var avatar = Ui.Avatar(name, card.Speaker is int idx ? Ui.Speaker(idx) : Ui.Person(name), Ui.C(30), card.Speaker is not null && card.Speaker == detail.SelfIdx);
        avatar.VerticalAlignment = VerticalAlignment.Center;
        var spoke = card.Seconds is int seconds
            ? Ui.Text(L.F("說了 %@（%lld%%）", L.Ui(TimeFormat.Duration(seconds, MeetingLanguages.Interface)), card.Percent ?? 0), Ui.C(12), color: Ui.Secondary)
            : null;
        var info = Ui.Column(2, Ui.Heading(name, language, Ui.C(16)), spoke);
        info.VerticalAlignment = VerticalAlignment.Center;
        var column = Ui.Column(10, Ui.Split(avatar, info, 10), Items(card.Person.Points, language, detail, i => NoteItemRef.Person(card.Index, i)));
        if (card.Owned.Count > 0)
        {
            var label = Ui.Text(L.T("負責的待辦"), Ui.C(13), color: Ui.Secondary);
            label.Margin = new Thickness(0, 4, 0, 0);
            column.Children.Add(label);
            var items = card.Owned.Select(o => new MeetingNotes.Item(o.Item.Due.Length == 0 ? o.Item.Task : L.F("%@（期限 %@）", o.Item.Task, o.Item.Due), o.Item.Time));
            column.Children.Add(Items(items, language, detail, i => NoteItemRef.ActionItems(card.Owned[i].Index), $"@{card.Index}"));
        }
        return column;
    }

    /// <summary>沒有會議紀錄時的說明與動作</summary>
    FrameworkElement Placeholder(MeetingDetail detail)
    {
        var status = window.State.DetailStatus;
        var panel = Ui.Column(12);
        panel.Padding = new Thickness(32);
        if (status is MeetingStatus.Recording) panel.Children.Add(Ui.Text(L.T("錄音結束、轉錄完成後，會議紀錄會出現在這裡。"), color: Ui.Secondary));
        else if (status?.IsActive == true) panel.Children.Add(Ui.Text(L.T("轉錄和整理完成後，會議紀錄會出現在這裡。"), color: Ui.Secondary));
        else if (detail.Segments.Count == 0 && detail.Meeting.UserNotes.Length == 0)
        {
            panel.Children.Add(Ui.Text(L.T("還沒有逐字稿。"), color: Ui.Secondary));
            if (host.Controller.OffersTranscription(detail))
                panel.Children.Add(Ui.Button(L.T("開始轉錄"), () => _ = window.RequestRetranscribe(detail.Meeting.Id!.Value)));
        }
        else if (host.Settings.NeedsProviderSetup)
        {
            // 沒選過整理工具、也沒有 claude、codex（R35.2）：說還沒設定，給打開設定的按鈕（打開整理工具那一頁）
            panel.Children.Add(Ui.Text(L.T("還沒設定整理工具。選好之後，就能把逐字稿整理成摘要、決議和待辦；之後的會議轉錄完會自動整理。"), color: Ui.Secondary));
            panel.Children.Add(SummarizerChoices(detail.Meeting.Id!.Value));
        }
        else if (host.Settings.Provider != LLMProvider.None && host.Settings.SummarizerProblem is { } problem)
        {
            // 選了整理工具但還沒準備好（沒登入、沒有 key…，R45.4）：說原因，給修的按鈕
            panel.Children.Add(Ui.Text(L.F("整理工具還沒設定好：%@", problem.Message), color: Ui.Secondary));
            panel.Children.Add(Ui.Button(problem.ActionTitle, () =>
            {
                if (problem.OffersLogin) CliLogin.Open(host, problem.Provider); else App.Current.ShowSettings(problem.SettingsPage);
            }));
        }
        else if (host.Settings.Provider == LLMProvider.None)
        {
            // 設成「不整理」（R177.3）：說明照舊，給回頭的路；放法同上面的「還沒設定」
            panel.Children.Add(Ui.Text(L.T("整理工具目前設定為「不整理」。要產生會議紀錄，請到設定選擇 Claude、Codex 或 API。"), color: Ui.Secondary));
            panel.Children.Add(SummarizerChoices(detail.Meeting.Id!.Value));
        }
        else
        {
            panel.Children.Add(Ui.Text(L.T("這場會議還沒整理成會議紀錄。"), color: Ui.Secondary));
            panel.Children.Add(Ui.Button(L.T("整理成會議紀錄"), () => host.Controller.Resummarize(detail.Meeting.Id!.Value)));
        }
        // 還沒有會議紀錄時的說明也跟會議頁上方同一欄（R175、W§11.93）
        return Ui.Page(panel);
    }

    /// <summary>還沒設定、設成「不整理」時的按鈕：拾音雲端開放、沒登入公司時多一條不用設定的路（R148、R177.3、M§125.1）</summary>
    FrameworkElement SummarizerChoices(long meetingId) =>
        host.Enterprise.CloudAvailable && host.Enterprise.Kind != EnterpriseKind.Company ? CloudOffer(meetingId)
            : Ui.Button(L.T("設定整理工具"), () => App.Current.ShowSettings(SettingsPages.Provider));

    /// <summary>
    /// 「用拾音雲端整理」（R148.1、M§125.1，同 Mac 的 CloudSummarizeOffer）：一排「用拾音雲端整理」「設定整理工具」，下面一行灰字；
    /// 從這裡開始的雲端登入進行中，那一排換成「在瀏覽器登入中…」和「取消」（同 R136.3）；登入失敗、雲端不提供整理時再下面一行原因
    /// </summary>
    FrameworkElement CloudOffer(long meetingId)
    {
        // 匿名統計（R168.2）：出現過，一天只記一次
        host.Usage.CloudOfferShown();
        var offering = AccountSignIn.FromCloudOffer;
        FrameworkElement row;
        if (offering && AccountSignIn.Busy == AccountSignIn.Target.Cloud)
        {
            var waiting = Ui.Text(L.T("在瀏覽器登入中…"), color: Ui.Secondary, wrap: false);
            waiting.VerticalAlignment = VerticalAlignment.Center;
            row = Ui.Row(8, new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center },
                waiting, Ui.Button(L.T("取消"), () => AccountSignIn.Cancel(host)));
        }
        else
        {
            var use = Ui.Button(L.T("用拾音雲端整理"), () => _ = ConfirmCloudOffer(meetingId));
            use.IsEnabled = AccountSignIn.Busy is null;
            row = Ui.Row(8, use, Ui.Button(L.T("設定整理工具"), () => App.Current.ShowSettings(SettingsPages.Provider)));
        }
        // 登入過的（例如剛用雲端轉錄過這場）不再寫「免費註冊」
        var note = host.Enterprise.IsCloud && host.Enterprise.IsSignedIn ? L.T("會把這場的逐字稿送到拾音雲端整理，扣方案的整理次數。") : L.T("會把這場的逐字稿送到拾音雲端整理。免費註冊，每個月有整理的次數。");
        var column = Ui.Column(8, row, Ui.Text(note, 13, color: Ui.Secondary));
        if (offering && AccountSignIn.Error(AccountSignIn.Target.Cloud) is { } error)
            column.Children.Add(Ui.Split(new FontIcon { Glyph = "\uE7BA", FontSize = 13, Foreground = Ui.Secondary, Margin = new Thickness(0, 2, 0, 0) },
                Ui.Text(error, 13, color: Ui.Secondary), 6, GridLength.Auto));
        // 電腦數超過方案（R136.3）：同設定的帳號頁
        if (offering && AccountSignIn.DevicesButton(AccountSignIn.Target.Cloud) is { } devices)
        {
            devices.HorizontalAlignment = HorizontalAlignment.Left;
            column.Children.Add(devices);
        }
        return column;
    }

    /// <summary>
    /// 「用拾音雲端整理」的確認（R148.2）：寫清楚會送出什麼、之後的會議也會用雲端、還沒登入時接下來要登入。
    /// 確認之後才登入、改設定、整理這場（R148.4）；控制通道的 cloudoffer 也用這個
    /// </summary>
    public async Task ConfirmCloudOffer(long meetingId)
    {
        if (!host.Enterprise.CloudAvailable || host.Enterprise.Kind == EnterpriseKind.Company) return;
        // 匿名統計記走到哪一步（R168.2、M§139.2）
        host.Usage.CloudOffer(UsageStats.CloudOfferStep.Tapped);
        bool SignedIn() => host.Enterprise.IsCloud && host.Enterprise.IsSignedIn;
        var signedIn = SignedIn();
        var lines = new List<string>
        {
            L.T("・整理、提問、猜說話者時，會把逐字稿文字、你的筆記、參考文件的文字、詞彙表和會議基本資料送到拾音雲端整理，整理完不會留著。錄音檔不會送出。"),
            L.T("・之後的會議轉錄完也會自動用拾音雲端整理，可以在「設定 → 整理工具」換掉。"),
        };
        if (!signedIn) lines.Add(L.T("・接下來會在瀏覽器登入，沒有帳號可以免費註冊。"));
        if (!await Dialogs.Confirm(window, L.T("用拾音雲端整理會議紀錄？"), string.Join("\n", lines), signedIn ? L.T("用拾音雲端整理") : L.T("登入並整理"))) return;
        host.Usage.CloudOffer(UsageStats.CloudOfferStep.Confirmed);
        // 確認的時候登入狀態可能變了（登出、失效）：照現在的
        if (SignedIn()) AccountSignIn.UseCloud(host, meetingId);
        else AccountSignIn.StartCloudOffer(host, meetingId);
    }

    /// <summary>
    /// 編輯列（M§102.3、§102.4）：左邊是「條列｜心智圖｜人物」（R67、R92，文字按鈕的樣子）；右邊有待確認時「待確認 N」（R128.4），
    /// 再來版本紀錄、復原上一版（R44.4）、編輯，只放灰色圖示（R128.5，滑過有說明，無障礙名稱照舊）
    /// </summary>
    FrameworkElement EditBar(MeetingDetail detail, bool showsReview)
    {
        var viewing = window.State.ViewingNotes is not null;
        var busy = host.Controller.NotesLocked(detail) || viewing;   // 看以前的版本時不能編輯（R115.2）
        var row = Ui.Row(2);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        row.VerticalAlignment = VerticalAlignment.Center;
        var mode = new SelectorBar();
        foreach (var (code, label) in new[] { ("list", L.T("條列")), ("mindMap", L.T("心智圖")), ("people", L.T("人物")) })
        {
            var item = new SelectorBarItem { Text = label, Tag = code };
            mode.Items.Add(item);
            if (code == host.Settings.NotesView) mode.SelectedItem = item;
        }
        Ui.QuietTabs(mode);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(mode, L.T("顯示方式"));
        ToolTipService.SetToolTip(mode, L.T("把會議紀錄切換成條列、心智圖或依人物整理"));
        // 等焦點移完再重畫：方向鍵換的選取是在焦點移動的途中改的（SelectorBar 在 GettingFocus 裡選），這時把有焦點的那一項拆掉，WinUI 直接結束程式（12/24 虛擬機）。
        // 要做的時候才看現在選到哪一個：忙的時候 → ← 兩下都排在重畫前面，先看的話後一下會被當成沒變
        mode.SelectionChanged += (_, _) => mode.DispatcherQueue.TryEnqueue(() => Ui.Guard(() =>
        {
            if (mode.SelectedItem?.Tag is not string code || code == host.Settings.NotesView) return;
            host.Settings.Set(AppSettings.NotesViewKey, code);
            window.Refresh();
        }));
        if (showsReview) row.Children.Add(ReviewChip(detail.ReviewCount));
        if (detail.CanUndoNotes) row.Children.Add(VersionsButton(detail.Meeting.Id!.Value));
        if (detail.CanUndoNotes && !viewing)
        {
            var undo = Ui.QuietIcon("\uE7A7", L.T("復原上一版"), L.T("換回上一版會議紀錄（再按一次換回更早的）"), () => host.Controller.UndoNotes(detail.Meeting.Id!.Value));
            undo.IsEnabled = !busy;
            // 停用時寫原因（R160.7）
            row.Children.Add(Ui.Reasoned(undo, L.T("正在處理這場會議，完成後才能復原"), L.T("換回上一版會議紀錄（再按一次換回更早的）")));
        }
        var edit = Ui.QuietIcon("\uE70F", L.T("編輯"), busy ? L.T("正在處理這場會議，完成後才能編輯") : L.T("直接修改會議紀錄，存檔時會留一個版本"), () =>
        {
            editor = new NotesEditor(window, detail.Notes!, detail.Meeting.Id!.Value, detail.Meeting.MeetingLanguage);
            var opened = editor;
            opened.Finished += save => _ = FinishEditor(opened, save);
            window.Refresh();
        });
        edit.IsEnabled = !busy;
        // 停用的按鈕自己的工具提示不會出現：掛在外層（R160.7）
        row.Children.Add(Ui.Reasoned(edit, L.T("正在處理這場會議，完成後才能編輯"), L.T("直接修改會議紀錄，存檔時會留一個版本")));
        var bar = new Grid();
        bar.Children.Add(mode);
        bar.Children.Add(row);
        mode.HorizontalAlignment = HorizontalAlignment.Left;
        return bar;
    }

    /// <summary>
    /// 編輯列右邊的「待確認 N」（M§102.3、R128.4，同 Mac 的 ReviewChip）：「？」保留琥珀色，字是灰的，後面小箭頭；
    /// 點了在編輯列下面展開待確認（同一份 ReviewTab，放在卡片裡），再點收起。展開的狀態換會議就重設（MainState）
    /// </summary>
    Button ReviewChip(int count)
    {
        var state = window.State;
        var expanded = state.ReviewExpanded;
        var content = Ui.Row(5,
            new FontIcon { Glyph = "\uE9CE", FontSize = 13, Foreground = Ui.Signal, VerticalAlignment = VerticalAlignment.Center },
            Ui.Text(L.F("待確認 %lld", count), 13, wrap: false),
            new FontIcon { Glyph = expanded ? "\uE70E" : "\uE70D", FontSize = 9, Foreground = Ui.Tertiary, VerticalAlignment = VerticalAlignment.Center });
        foreach (var child in content.Children.OfType<FrameworkElement>()) child.VerticalAlignment = VerticalAlignment.Center;
        var button = Ui.Borderless(new Button { Content = content }, Ui.Secondary);
        button.Padding = new Thickness(8, 4, 8, 4);
        button.MinHeight = 0;
        button.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(button, expanded ? L.T("收起待確認") : L.T("整理時有不確定的地方，點了展開回答"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, L.F("待確認 %lld 題", count));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button, expanded ? L.T("已展開") : L.T("已收起"));
        Reuse.Same(button, "notes.review");   // 名字有題數，回答一題後重建也是同一顆
        button.Click += (_, _) =>
        {
            state.ReviewExpanded = !state.ReviewExpanded;
            window.Refresh();
        };
        return button;
    }

    /// <summary>紀錄（R44.1）：摘要、決議、待辦、未決問題、議題、自訂段落由上而下一頁；有待確認時編輯列右邊的「待確認 N」點了在下面展開（R44.2、R128.4）。
    /// 也可以切換成心智圖（R67）、人物（R92：條列、心智圖不變，依人整理的另外一頁）</summary>
    public FrameworkElement Page(MeetingDetail detail, ReviewTab review)
    {
        var key = PageKey(detail);
        if (page is not null && pageKey == key && Reuse.IsTyping(page))
        {
            // 打完再重畫（橫幅這些晚一點換沒關係）
            repaint.Wait();
            return page;
        }
        repaint.Stop();
        pageKey = key;
        page = BuildPage(detail, review);
        // 重建時焦點給新的同一顆（design-windows §11.91）：點「待確認」「條列｜心智圖｜人物」、換主題、紀錄改了都整頁重建。手動編輯的那一頁不算（一直是同一個）
        if (!ReferenceEquals(page, editor?.Root)) Reuse.SameAll(page, "notes");
        return page;
    }

    FrameworkElement? page;
    string? pageKey;
    readonly AfterTyping repaint;

    /// <summary>
    /// 這一頁的輸入框（就地改一條、回答待確認）對著的內容：一樣時才可以先不重畫，題號、第幾條才不會對錯；按了「略過」「是」「不是」也要馬上看到
    /// （用語音、輔助工具按時焦點還在輸入框裡）。是非題只看選了哪個：「正確的是…」打的字不算，不然每打一個字就重畫
    /// </summary>
    string PageKey(MeetingDetail detail)
    {
        var language = detail.Meeting.MeetingLanguage;
        string Picked(string? answer) => YesNoAnswer.Parse(answer ?? "", language) is { } choice ? $"{choice.IsYes}" : "-";
        return string.Join('\u001F', detail.Meeting.Id, detail.Meeting.Notes, window.State.ViewingNotes?.VersionId,
            string.Join(',', draft.Dismissed.Order()), string.Join(',', draft.SpeakerSkipped.Order()),
            string.Join(',', (detail.Notes?.ReviewItems ?? []).Select((r, i) => r.YesNo ? Picked(draft.Answers.GetValueOrDefault(i)) : "")),
            string.Join(',', detail.SpeakerSuggestions.Keys.Order().Select(k => Picked(draft.SpeakerAnswers.GetValueOrDefault(k)))),
            string.Join(',', detail.RevisingReviewItems.Order()), string.Join(',', detail.SpeakerSuggestions.OrderBy(p => p.Key).Select(p => p.Value)),
            string.Join(',', detail.Speakers.OrderBy(p => p.Key)), window.State.DetailStatus?.IsActive, host.Controller.NotesLocked(detail), window.State.ReviewExpanded, host.Settings.NotesView,
            Ui.ThemeKey, Ui.ContentScale, NoteItems.Current?.Id, NoteItems.Current?.Item, draft.Expanded, editor is null);
    }

    FrameworkElement BuildPage(MeetingDetail detail, ReviewTab review)
    {
        itemShown = false;
        if (editor is { } e && e.MeetingId == detail.Meeting.Id)
        {
            ResetMindMapZoom();
            e.Restyle(window);
            return e.Root;
        }
        if (detail.Notes is not { IsEmpty: false } notes)
        {
            readingKey = null;   // 重新整理之後是新的紀錄，從最上面開始
            return Placeholder(detail);
        }
        anchorRows.Clear();
        shownAnchor = host.Player.Anchor;
        var language = detail.Meeting.MeetingLanguage;
        var column = Column();
        // 加入、移除文件之後還沒重新整理（R61.8）：提示列不跟著文字大小（R59.2）
        if (host.Controller.DocumentsChanged.Contains(detail.Meeting.Id!.Value)) column.Children.Add(DocumentsBanner(detail.Meeting.Id!.Value));
        // 這場很像某個資料夾裡的會議（R98.3、M§72）：待確認條的上面
        if (Organizing.Suggestion(detail.Meeting, window.State.Meetings, window.State.MeetingPeople, host.Recorder.MeetingId, window.State.FolderPathText) is { } suggestion)
            column.Children.Add(FolderSuggestionBanner(detail.Meeting.Id!.Value, suggestion));
        if (window.State.ViewingNotes is { } viewing) column.Children.Add(VersionBanner(detail.Meeting.Id!.Value, viewing));
        else if (detail.ReviewCount == 0 && host.Controller.ReviewFinished.Contains(detail.Meeting.Id!.Value) && window.State.DetailStatus?.IsActive != true)
            column.Children.Add(ReviewDoneBanner(detail.Meeting.Id!.Value));
        // 待確認不再是整條橫幅：編輯列右邊的「待確認 N」，點了在下面的卡片展開（M§102.3、R128.4）；看以前的版本時不顯示
        var showsReview = window.State.ViewingNotes is null && detail.ReviewCount > 0;
        column.Children.Add(EditBar(detail, showsReview));
        if (showsReview && window.State.ReviewExpanded) column.Children.Add(Ui.NotesCard(review.Embedded(detail)));
        if (host.Settings.NotesView == "mindMap") return MindMapPage(detail, notes, column);
        ResetMindMapZoom();
        if (host.Settings.NotesView == "people")
        {
            column.Children.Add(PeopleNotes(detail, notes, language));
            return Reading(detail, "people", column);
        }
        if (notes.Summary.Count > 0) column.Children.Add(Section(L.T("摘要"), language, Items(notes.Summary, language, detail, NoteItemRef.Summary), MeetingNotes.CopyText(notes.Summary)));
        if (notes.Decisions.Count > 0) column.Children.Add(Section(L.T("決議"), language, Items(notes.Decisions, language, detail, NoteItemRef.Decisions), MeetingNotes.CopyText(notes.Decisions)));
        if (notes.ActionItems.Count > 0) column.Children.Add(Section(L.T("待辦"), language, ActionItems(notes.ActionItems, language, detail), MeetingNotes.CopyText(notes.ActionItems)));
        if (notes.OpenQuestions.Count > 0) column.Children.Add(Section(L.T("未決問題"), language, Items(notes.OpenQuestions, language, detail, NoteItemRef.OpenQuestions), MeetingNotes.CopyText(notes.OpenQuestions)));
        if (notes.Topics.Count > 0)
        {
            // 整個議題一張卡片，議題之間一條線；開始時間在議題名稱那一行的最右邊（M§101.1）
            var topics = new StackPanel { Spacing = 12 };
            for (var t = 0; t < notes.Topics.Count; t++)
            {
                var topic = notes.Topics[t];
                var index = t;
                if (t > 0) topics.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Height = 1, Fill = Ui.Divider });
                var title = Ui.Heading(topic.Title, language, Ui.C(15));
                var anchor = $"topic:{t}";
                var time = TimeColumn(topic.Start, anchor, out var button, menuInset: true);
                var header = new Grid { ColumnSpacing = 10 };
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                header.Children.Add(title);
                Grid.SetColumn(time, 1);
                header.Children.Add(time);
                RegisterAnchor(anchor, header, button);
                topics.Children.Add(Ui.Column(9, header, Items(topic.Points, language, detail, i => NoteItemRef.TopicPoint(index, i))));
            }
            column.Children.Add(Section(L.T("議題"), language, topics, MeetingNotes.CopyText(notes.Topics)));
        }
        for (var c = 0; c < notes.Custom.Count; c++)
        {
            var section = notes.Custom[c];
            var index = c;
            if (section.Items.Count > 0) column.Children.Add(Section(section.Title, language, Items(section.Items, language, detail, i => NoteItemRef.Custom(index, i)), MeetingNotes.CopyText(section.Items)));
        }
        if (detail.Meeting.NotesBy is { } by)
        {
            var template = window.State.Templates.FirstOrDefault(t => t.Id == detail.Meeting.TemplateId)?.DisplayName() ?? L.T("一般會議");
            column.Children.Add(Ui.Text(L.F("由 %@ 整理．%@", LLMProviders.Parse(by)?.ShortLabel() ?? by, L.T("範本：") + template), Ui.C(12), color: Ui.Tertiary));
        }
        return Reading(detail, "list", column);
    }

    /// <summary>
    /// 心智圖模式（M§42.4）：上面照舊是提示條、編輯列，下面是心智圖；段落名稱跟著介面語言（同條列）。
    /// 整頁一起上下捲（同條列、同 Mac）：待確認展開時很高，心智圖不會被擠掉
    /// </summary>
    FrameworkElement MindMapPage(MeetingDetail detail, MeetingNotes notes, StackPanel header)
    {
        var layout = MindMap.LayoutOf(MindMap.Tree(notes, detail.Meeting.DisplayTitle, MindMap.Labels.For(MeetingLanguages.Interface, L.Ui)));
        var offset = mindMapMeeting == detail.Meeting.Id ? mindMapPage?.VerticalOffset ?? 0 : 0;
        if (mindMapMeeting != detail.Meeting.Id)
        {
            mindMapMeeting = detail.Meeting.Id;
            ResetMindMapZoom();
        }
        var page = new StackPanel();
        var scroller = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        mindMapPage = scroller;
        if (offset > 0) scroller.Loaded += (_, _) => scroller.ChangeView(null, offset, null, true);   // 同一場重畫：停在原來的位置
        page.Children.Add(new Border { Child = Ui.Page(header, 32), Padding = new Thickness(32, 24, 32, 16) });
        // Ctrl＋滾輪在整頁都能縮放、滑鼠在圖上時一般的滾輪捲整頁（design-windows §11.24）
        page.Children.Add(MindMapView.Scrolling(layout, detail.Meeting.MeetingLanguage, SeekIfLoaded, MindMapZoom, page: scroller));
        return scroller;
    }

    /// <summary>
    /// 這場很像某個資料夾裡的會議（R98.3、同 Mac 的 FolderSuggestionBanner）：「這場很像「客戶」裡的會議：陳家豪、Bob 都參加（2 場）」，
    /// 「不用」（之後不再建議這場）、「放進去」。提示列不跟著文字大小（R59.2），底色是淡淡的青瓷綠
    /// </summary>
    FrameworkElement FolderSuggestionBanner(long id, FolderSuggestion suggestion) =>
        SuggestionBanner("\uE8F4", Organizing.SuggestionText(suggestion, window.State.People),
            // 兩條提示都有「不用」：以那一條為鍵（design-windows §11.91）
            Reuse.Same(Ui.Button(L.T("不用"), () => host.Controller.DismissFolderSuggestion(id)), "notes.folderSuggestion.dismiss"),
            Ui.Button(L.T("放進去"), () => host.Controller.AcceptFolderSuggestion(id, suggestion.FolderId), accent: true));

    /// <summary>紀錄分頁頂端的建議（資料夾）：青瓷綠的圖示、最多兩行的說明、右邊兩顆按鈕；底色是淡淡的青瓷綠（淺色 8%、深色 14%）</summary>
    static Border SuggestionBanner(string glyph, string message, Button dismiss, Button accept)
    {
        var text = Ui.Text(message, 13, maxLines: 2);
        var left = Ui.Split(new FontIcon { Glyph = glyph, FontSize = 15, Foreground = Ui.Celadon, VerticalAlignment = VerticalAlignment.Center }, text);
        var right = Ui.Row(8, dismiss, accept);
        left.VerticalAlignment = VerticalAlignment.Center;
        right.VerticalAlignment = VerticalAlignment.Center;
        // 對比主題時沒有底色、一圈細框（Ui.Tinted）
        return Ui.Tinted(new Border { Child = Ui.Bar(null, left, right, 12), Padding = new Thickness(14, 8, 14, 8), CornerRadius = new CornerRadius(8) },
            Ui.Tint(Ui.CeladonColor, (Ui.IsDark ? 36 : 20) / 255.0));
    }

    /// <summary>「版本紀錄」（R115.1、M§89）：打開時才列；目前的在最上面，再來由新到舊，正在顯示的那一項打勾</summary>
    FrameworkElement VersionsButton(long id)
    {
        var flyout = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            foreach (var entry in host.Db.NotesHistory(id))
            {
                var label = entry.IsCurrent ? L.F("%@（目前）", VersionLabel(entry)) : VersionLabel(entry);
                if (VersionTime(entry) is { } time) label += "　" + time;  // l10n-skip：全形空白加時間
                var item = new ToggleMenuFlyoutItem
                {
                    Text = label,
                    IsChecked = window.State.ViewingNotes is { } v ? v.VersionId == entry.VersionId : entry.IsCurrent,
                };
                item.Click += (_, _) => { window.State.ViewingNotes = entry.IsCurrent ? null : entry; window.Refresh(); };
                flyout.Items.Add(item);
            }
        };
        // 只放灰色圖示（M§102.4、R128.5）：按下打開選單
        var button = Ui.QuietIcon("\uE81C", L.T("版本紀錄"), L.T("看以前的版本、改用某一版（換範本整理前的紀錄都在這裡）"), null);
        button.Flyout = flyout;
        return button;
    }

    /// <summary>
    /// 一版的說明：用的範本（知道的話；不在了寫「已刪除的範本」）・怎麼來的（最舊的一版寫「第一版」）。
    /// 怎麼來的是存檔當時的文字（資料庫裡的原因）：簡體介面轉成簡體（M§48.2）
    /// </summary>
    string VersionLabel(NotesHistoryEntry entry)
    {
        var template = entry.TemplateId is { } id ? host.Db.Templates().FirstOrDefault(t => t.Id == id)?.DisplayName() ?? L.T("已刪除的範本") : null;
        return string.Join("・", new[] { template, entry.Origin is { } origin ? L.Ui(origin) : L.T("第一版") }.OfType<string>());
    }

    /// <summary>一版是什麼時候的（本機時間的月/日 時:分），最舊的一版不知道</summary>
    static string? VersionTime(NotesHistoryEntry entry) =>
        entry.Time is { } time && DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToLocalTime().ToString("M/d HH:mm", CultureInfo.InvariantCulture) : null;

    /// <summary>正在看以前的版本（R115.2、M§89，同 Mac 的 NotesVersionBanner）：哪一版、什麼時候；「回到目前的版本」「改用這一版」</summary>
    FrameworkElement VersionBanner(long id, NotesHistoryEntry entry)
    {
        var time = VersionTime(entry) is { } at ? "　" + at : "";  // l10n-skip：全形空白加時間
        var text = L.F("正在看以前的版本：%@", VersionLabel(entry)) + time;
        var left = Ui.Split(new FontIcon { Glyph = "\uE81C", FontSize = 14 }, Ui.Text(text, 13, maxLines: 2));
        var back = Ui.Button(L.T("回到目前的版本"), () => { window.State.ViewingNotes = null; window.Refresh(); });
        var use = Ui.Button(L.T("改用這一版"), () =>
        {
            if (entry.VersionId is not long versionId) return;
            window.State.ViewingNotes = null;
            host.Controller.UseNotesVersion(id, versionId);
            window.Refresh();
        }, accent: true);
        use.IsEnabled = window.State.Detail is not { } detail || !host.Controller.NotesLocked(detail);
        // 停用時寫原因（R160.7）
        var right = Ui.Row(8, back, Ui.Reasoned(use, L.T("正在處理這場會議，完成後才能改用這一版"),
            L.T("這一版變成目前的會議紀錄，原本的留在版本紀錄裡，可以再換回來")));
        left.VerticalAlignment = VerticalAlignment.Center;
        right.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Tinted(new Border { Child = Ui.Bar(null, left, right, 12), Padding = new Thickness(14, 8, 14, 8), CornerRadius = new CornerRadius(8) },
            Ui.Tint(Ui.CeladonColor, (Ui.IsDark ? 36 : 20) / 255.0));
    }

    /// <summary>待確認都處理完了（R114.5、M§88，同 Mac 的 ReviewDoneBanner）：可以接著再找不確定的地方；✕ 收起</summary>
    FrameworkElement ReviewDoneBanner(long id)
    {
        var left = Ui.Split(new FontIcon { Glyph = "\uE73E", FontSize = 14 }, Ui.Text(L.T("待確認都處理完了"), 13));
        var close = Ui.Borderless(new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 11 }, Padding = new Thickness(6) }, Ui.Secondary);
        ToolTipService.SetToolTip(close, L.T("不用了"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, L.T("不用了"));
        close.Click += (_, _) => { host.Controller.ReviewFinished.Remove(id); window.Refresh(); };
        var right = Ui.Row(8, Ui.Button(L.T("再找不確定的地方"), () => host.Controller.FindMoreReview(id)), close);
        left.VerticalAlignment = VerticalAlignment.Center;
        right.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Tinted(new Border { Child = Ui.Bar(null, left, right, 12), Padding = new Thickness(14, 8, 14, 8), CornerRadius = new CornerRadius(8) },
            Ui.Tint(Ui.CeladonColor, (Ui.IsDark ? 36 : 20) / 255.0));
    }

    /// <summary>文件有變動（R61.8，同 Mac 的 DocumentsBanner）：不用、重新整理會議紀錄</summary>
    FrameworkElement DocumentsBanner(long id)
    {
        var left = Ui.Split(new SymbolIcon(Symbol.Attach), Ui.Text(L.T("文件有變動，會議紀錄還沒用上。"), 13));
        var right = Ui.Row(8, Reuse.Same(Ui.Button(L.T("不用"), () => host.Controller.DismissDocumentsChanged(id)), "notes.documentsChanged.dismiss"),
            Ui.Button(L.T("重新整理會議紀錄"), () => host.Controller.Resummarize(id), accent: true));
        left.VerticalAlignment = VerticalAlignment.Center;
        right.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Tinted(new Border { Child = Ui.Bar(null, left, right, 12), Padding = new Thickness(14, 8, 14, 8), CornerRadius = new CornerRadius(8) }, Ui.Subtle);
    }

    /// <summary>逐字稿頂部的「我的筆記」（R44.3，同 Mac 的 UserNotesDisclosure）：收起時一行（幾行筆記、重點標記），展開是輸入框；
    /// 播放錄音時換行，會自動加上當下的播放時間（R2.4）。重畫時用同一個，只換標題的字和重點標記：打到一半時搬動輸入框，後面的字會不見</summary>
    public FrameworkElement UserNotesDisclosure(MeetingDetail detail)
    {
        var state = window.State;
        notesBox.Load(detail.Meeting.Id!.Value, detail.Meeting.UserNotes);
        userNotes.Language = Ui.ContentLanguage(detail.Meeting.MeetingLanguage);
        userNotes.FontSize = Ui.C(14);   // 我的筆記跟著會議內容的文字大小（R59.2）
        var lines = detail.Meeting.UserNotes.Split('\n').Count(l => l.Trim().Length > 0);
        var label = lines > 0 ? L.F("我的筆記（%lld 行）", lines) : L.T("寫筆記");
        var look = $"{Ui.ThemeKey} {Ui.ContentScale}";
        if (disclosure is null || disclosure.Look != look) disclosure = BuildDisclosure(look);
        disclosure.Label.Text = label;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(disclosure.Expander, label);
        if (disclosure.Expander.IsExpanded != state.UserNotesExpanded) disclosure.Expander.IsExpanded = state.UserNotesExpanded;
        disclosure.Marks.Child = BookmarksButton(detail);
        return disclosure.Root;
    }

    /// <summary>逐字稿頂部的「我的筆記」：同一個主題、文字大小時一直用同一個</summary>
    sealed record Disclosure(string Look, FrameworkElement Root, Expander Expander, TextBlock Label, Border Marks);
    Disclosure? disclosure;

    Disclosure BuildDisclosure(string look)
    {
        var state = window.State;
        var icon = new FontIcon { Glyph = "\uE70B", FontSize = 14, Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Center };
        var title = Ui.Text("", 14, wrap: false);
        var expander = new Expander
        {
            Header = Ui.Row(8, icon, title), IsExpanded = state.UserNotesExpanded,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        FrameworkElement Body()
        {
            // 換主題、文字大小時整個重建、輸入框搬過來：原本在裡面打字的，放回去之後焦點還給它（design-windows §11.90）
            Reuse.RestoreFocusWhenPlaced(window, userNotes, userNotes.FocusState);
            Reuse.TakenOut(userNotes).Height = Ui.C(180);
            return Reuse.PlacedIn(Ui.Column(8,
                Ui.Caption(L.T("播放錄音時換行，會自動加上當下的播放時間。整理時 AI 會參考這些筆記；改完之後可以從「更多 → 重新處理」選「重新整理會議紀錄」。")),
                userNotes), userNotes);
        }
        if (state.UserNotesExpanded) expander.Content = Body();
        // 展開鈕在範本裡，放進畫面後才找得到：給它 id，換主題、文字大小重建後焦點給新的同一顆（design-windows §11.91）
        expander.Loaded += (_, _) =>
        {
            if (SheetDialog.Descendant(expander, "ExpanderHeader") is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton header) Reuse.Same(header, "transcript.notes");
        };
        expander.Expanding += (_, _) => { state.UserNotesExpanded = true; expander.Content ??= Body(); };
        expander.Collapsed += (_, _) => state.UserNotesExpanded = false;
        var marks = new Border();
        var bar = Ui.Bar(null, expander, marks, 0);
        return new Disclosure(look, new Border { Child = Ui.Page(bar, 20), Padding = new Thickness(20, 8, 20, 0) }, expander, title, marks);
    }

    /// <summary>「重點標記 N」：每個標記跳到這裡、重新命名…、刪除（R100）；沒有標記時沒有這顆</summary>
    DropDownButton? BookmarksButton(MeetingDetail detail)
    {
        if (detail.Bookmarks.Count == 0) return null;
        var menu = new MenuFlyout();
        foreach (var b in detail.Bookmarks)
        {
            var bookmark = b;
            var sub = new MenuFlyoutSubItem { Text = $"{TimeFormat.String(b.Time)} {b.Label}" };
            sub.Items.Add(Ui.Item(L.T("跳到這裡"), () => Seek(bookmark.Time), icon: Symbol.Play));
            sub.Items.Add(Ui.Item(L.T("重新命名…"), () => window.RenameUi(new RenameTarget.Bookmark(bookmark.Id ?? 0)), icon: Symbol.Edit));
            sub.Items.Add(new MenuFlyoutSeparator());
            sub.Items.Add(Ui.DangerItem(L.T("刪除"), () => host.Controller.DeleteBookmark(bookmark.MeetingId, bookmark.Id ?? 0)));
            menu.Items.Add(sub);
        }
        // 每次重畫都是新的一顆、字有個數：給 id，重畫後焦點給新的同一顆（design-windows §11.91）
        return Reuse.Same(new DropDownButton
        {
            Content = L.F("重點標記 %lld", detail.Bookmarks.Count), Flyout = menu, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 0, 0, 0),
        }, "transcript.marks");
    }
}

/// <summary>
/// 手動編輯會議紀錄（同 Mac 的 NotesEditor，R6.6）：每一條都是可以改的欄位，可以新增、刪除、上下移動；議題也在同一份（R44.1）；按「完成」才存成新版本
/// </summary>
public sealed class NotesEditor
{
    public Grid Root { get; } = new();
    public MeetingNotes Base { get; }
    public long MeetingId { get; }
    readonly MeetingLanguage language;
    readonly StackPanel body = new() { Spacing = 22 };
    readonly RepaintFocus repaint;
    /// <summary>每一列的輸入框、往上移、往下移（哪個清單的第幾條）：按了之後整份重建，焦點給新的那一列</summary>
    readonly Dictionary<(object Items, int Index), (Control Field, Button? Up, Button? Down)> rows = [];
    /// <summary>每個清單的「新增」：那一段刪光時焦點給它</summary>
    readonly Dictionary<object, Control> adds = [];
    /// <summary>打開時有每個人的重點才顯示那一段（刪光了也留著，可以再新增；R92.5、M§66）</summary>
    readonly bool showsPeople;
    MeetingNotes notes;
    /// <summary>建的時候的主題、文字大小</summary>
    (string Theme, double Scale) look = (Ui.ThemeKey, Ui.ContentScale);
    public event Action<bool>? Finished;

    public MeetingNotes Notes => notes;

    public NotesEditor(Window window, MeetingNotes notes, long meetingId, MeetingLanguage language)
    {
        Base = notes;
        this.notes = Copy(notes);
        MeetingId = meetingId;
        this.language = language;
        showsPeople = notes.People.Count > 0;
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.Children.Add(Bar());
        var scroll = Ui.Scroll(Ui.Page(body, 32), 32);
        repaint = new RepaintFocus(window, scroll);
        Grid.SetRow(scroll, 1);
        Root.Children.Add(scroll);
        // Esc 同「取消」（同 Mac）
        Root.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape || e.Handled) return;
            e.Handled = true;
            Finished?.Invoke(false);
        };
        Rebuild();
    }

    /// <summary>上面那一條：同彈窗的按鈕、小一號（R106.4）</summary>
    UIElement Bar()
    {
        var bar = Ui.Bar(Ui.Text(L.T("編輯會議紀錄"), 18, bold: true), null,
            Ui.Row(8, Sheet.Pill(L.T("取消"), compact: true, click: () => Finished?.Invoke(false)),
                Sheet.Pill(L.T("完成"), Sheet.Kind.Primary, compact: true, click: () => Finished?.Invoke(true))));
        bar.VerticalAlignment = VerticalAlignment.Center;
        bar.Padding = new Thickness(32, 10, 32, 10);
        return Ui.Page(bar);
    }

    /// <summary>
    /// 開著時換了深淺色、文字大小：顏色和字級是建的時候給的，用同一份內容重建（不然深色裡「取消」「新增一條」是黑字），游標留在原來那一格
    /// </summary>
    public void Restyle(Window window)
    {
        if (look == (Ui.ThemeKey, Ui.ContentScale)) return;
        look = (Ui.ThemeKey, Ui.ContentScale);
        var boxes = Boxes(body).ToList();
        var typing = boxes.FindIndex(b => b.FocusState != FocusState.Unfocused);
        var (focus, caret) = typing < 0 ? (FocusState.Unfocused, 0) : (boxes[typing].FocusState, boxes[typing].SelectionStart);
        Root.Children[0] = Bar();
        Rebuild();
        if (typing < 0) return;
        var box = Boxes(body).ElementAt(typing);
        box.SelectionStart = caret;
        Reuse.RestoreFocusWhenPlaced(window, box, focus);
    }

    static IEnumerable<TextBox> Boxes(UIElement element) => element switch
    {
        TextBox box => [box],
        Panel panel => panel.Children.SelectMany(Boxes),
        _ => [],
    };

    static MeetingNotes Copy(MeetingNotes n) => n with
    {
        Summary = [.. n.Summary], Decisions = [.. n.Decisions], ActionItems = [.. n.ActionItems], OpenQuestions = [.. n.OpenQuestions],
        Topics = n.Topics.Select(t => t with { Points = [.. t.Points] }).ToList(), Custom = n.Custom.Select(c => c with { Items = [.. c.Items] }).ToList(),
        ReviewItems = [.. n.ReviewItems], People = n.People.Select(p => p with { Points = [.. p.Points] }).ToList(),
    };

    /// <summary>
    /// 按了一列的按鈕、「新增」：整份重建，焦點留在那一列。不給的話 WinUI 交給後面的播放列（2026-12-30 虛擬機）：
    /// 再按空白鍵就跳去播別的地方，Esc 也不再是「取消」
    /// </summary>
    /// <param name="next">重建之後給誰（按的時候的焦點方式）；null 是停在捲動區，空白鍵、Esc 照平常的</param>
    void Rebuild(Func<FocusState, Control?> next) => repaint.Run(body, Rebuild, next);

    /// <summary>
    /// 刪掉一列之後，用鍵盤的到補上來的那一列（刪的是最後一列就是上一列）的輸入框，刪光了是那一段的「新增」：
    /// 不給它的「刪除」，再按一下空白鍵就又刪了一條。用滑鼠的不用給誰
    /// </summary>
    Func<FocusState, Control?> AfterDelete(object items, int index) => state =>
        state != FocusState.Keyboard ? null
        : rows.TryGetValue((items, index), out var row) || rows.TryGetValue((items, index - 1), out row) ? row.Field
        : adds.GetValueOrDefault(items);

    /// <summary>一段最下面的「新增」：加一列空的，焦點到它的輸入框</summary>
    HyperlinkButton Add<T>(string title, List<T> items, Func<T> make)
    {
        var link = Ui.Link(title, () => { items.Add(make()); Rebuild(_ => rows[(items, items.Count - 1)].Field); });
        adds[items] = link;
        return link;
    }

    void Rebuild()
    {
        rows.Clear();
        adds.Clear();
        body.Children.Clear();
        var titleBox = Field(new TextBox { Text = notes.Title, PlaceholderText = L.T("標題"), FontFamily = Ui.TitleFont(language), FontSize = Ui.C(18) });
        titleBox.TextChanged += (_, _) => notes = notes with { Title = titleBox.Text };
        body.Children.Add(titleBox);
        body.Children.Add(Section(L.T("摘要"), ItemsEditor(notes.Summary)));
        body.Children.Add(Section(L.T("決議"), ItemsEditor(notes.Decisions)));
        body.Children.Add(Section(L.T("待辦"), ActionsEditor(notes.ActionItems)));
        body.Children.Add(Section(L.T("未決問題"), ItemsEditor(notes.OpenQuestions)));
        body.Children.Add(Section(L.T("議題"), TopicsEditor()));
        foreach (var section in notes.Custom) body.Children.Add(Section(section.Title, ItemsEditor(section.Items)));
        // 每個人的重點（「人物」顯示的那一段）：有這一段時才出現，放在自訂段落後面（原本的編輯器不變）
        if (showsPeople) body.Children.Add(Section(L.T("每個人的重點"), PeopleEditor()));
        if (notes.ReviewItems.Count > 0)
        {
            var list = Ui.Column(6);
            for (var i = 0; i < notes.ReviewItems.Count; i++)
            {
                var index = i;
                var item = notes.ReviewItems[i];
                var delete = Ui.IconButton(Symbol.Delete, L.T("刪除這一題"), () => { notes.ReviewItems.RemoveAt(index); Rebuild(AfterDelete(notes.ReviewItems, index)); });
                rows[(notes.ReviewItems, index)] = (delete, null, null);   // 這一列能按的只有它
                list.Children.Add(Ui.Bar(Ui.Text(item.Time, Ui.C(13), color: Ui.Secondary, wrap: false), Ui.Text(item.Question, Ui.C(14)), delete));
            }
            body.Children.Add(Section(L.T("待確認"), list));
        }
    }

    UIElement Section(string title, UIElement content) => Ui.Column(8, Ui.Heading(title, language, Ui.C(16)), content);

    /// <summary>編輯器的欄位：同彈窗的框、小一號（R106.4）</summary>
    static TextBox Field(TextBox box) => Sheet.Field(box, compact: true);

    /// <summary>議題（原本自己一個「詳細」分頁，R44.1）：每個議題有時間、標題和幾條重點</summary>
    UIElement TopicsEditor()
    {
        var panel = Ui.Column(14);
        for (var i = 0; i < notes.Topics.Count; i++)
        {
            var index = i;
            var topic = notes.Topics[i];
            var start = Field(new TextBox { Text = topic.Start, Width = 70, PlaceholderText = L.T("時間") });
            start.TextChanged += (_, _) => notes.Topics[index] = notes.Topics[index] with { Start = start.Text };
            var title = Field(new TextBox { Text = topic.Title, PlaceholderText = L.T("議題"), FontFamily = Ui.TitleFont(language), FontSize = Ui.C(14) });
            title.TextChanged += (_, _) => notes.Topics[index] = notes.Topics[index] with { Title = title.Text };
            var delete = Ui.IconButton(Symbol.Delete, L.T("刪除這個議題"), () => { notes.Topics.RemoveAt(index); Rebuild(AfterDelete(notes.Topics, index)); });
            rows[(notes.Topics, index)] = (title, null, null);
            panel.Children.Add(Ui.Column(8, Ui.Bar(start, title, delete), ItemsEditor(notes.Topics[index].Points)));
        }
        panel.Children.Add(Add(L.T("新增議題"), notes.Topics, () => new MeetingNotes.Topic("", "", [])));
        return panel;
    }

    /// <summary>每個人的重點（R92、design-windows §11.25）：同議題的編輯器，每個人有名字和幾條重點</summary>
    UIElement PeopleEditor()
    {
        var panel = Ui.Column(14);
        for (var i = 0; i < notes.People.Count; i++)
        {
            var index = i;
            var name = Field(new TextBox { Text = notes.People[i].Name, PlaceholderText = L.T("名字"), FontFamily = Ui.TitleFont(language), FontSize = Ui.C(14) });
            name.TextChanged += (_, _) => notes.People[index] = notes.People[index] with { Name = name.Text };
            var delete = Ui.IconButton(Symbol.Delete, L.T("刪除這個人的重點"), () => { notes.People.RemoveAt(index); Rebuild(AfterDelete(notes.People, index)); });
            rows[(notes.People, index)] = (name, null, null);
            panel.Children.Add(Ui.Column(8, Ui.Bar(null, name, delete), ItemsEditor(notes.People[index].Points)));
        }
        panel.Children.Add(Add(L.T("新增一個人"), notes.People, () => new MeetingNotes.Person("", [])));
        return panel;
    }

    UIElement ItemsEditor(List<MeetingNotes.Item> items)
    {
        var panel = Ui.Column(6);
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var text = Field(InlineEditor.SetText(new TextBox { PlaceholderText = L.T("內容"), TextWrapping = TextWrapping.Wrap, Language = Ui.ContentLanguage(language), FontSize = Ui.C(14) }, items[i].Text));
            text.TextChanged += (_, _) => items[index] = items[index] with { Text = text.Text.Replace('\r', '\n') };
            var time = Field(new TextBox { Text = items[i].Time, PlaceholderText = L.T("時間"), Width = 70 });
            time.TextChanged += (_, _) => items[index] = items[index] with { Time = time.Text };
            panel.Children.Add(Ui.Bar(null, text, Ui.Row(6, time, RowButtons(items, index, text)), 6));
        }
        panel.Children.Add(Add(L.T("新增一條"), items, () => new MeetingNotes.Item("")));
        return panel;
    }

    UIElement ActionsEditor(List<MeetingNotes.ActionItem> items)
    {
        var panel = Ui.Column(6);
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var owner = Field(new TextBox { Text = items[i].Owner, PlaceholderText = L.T("負責人"), Width = 90 });
            owner.TextChanged += (_, _) => items[index] = items[index] with { Owner = owner.Text };
            var task = Field(InlineEditor.SetText(new TextBox { PlaceholderText = L.T("事項"), TextWrapping = TextWrapping.Wrap, Language = Ui.ContentLanguage(language), FontSize = Ui.C(14) }, items[i].Task));
            task.TextChanged += (_, _) => items[index] = items[index] with { Task = task.Text.Replace('\r', '\n') };
            var due = Field(new TextBox { Text = items[i].Due, PlaceholderText = "yyyy-MM-dd", Width = 110 });
            due.TextChanged += (_, _) => items[index] = items[index] with { Due = due.Text };
            var time = Field(new TextBox { Text = items[i].Time, PlaceholderText = L.T("時間"), Width = 70 });
            time.TextChanged += (_, _) => items[index] = items[index] with { Time = time.Text };
            panel.Children.Add(Ui.Bar(owner, task, Ui.Row(6, due, time, RowButtons(items, index, task))));
        }
        panel.Children.Add(Add(L.T("新增待辦"), items, () => new MeetingNotes.ActionItem("", "", "")));
        return panel;
    }

    FrameworkElement RowButtons<T>(List<T> items, int index, TextBox box)
    {
        var up = Ui.GlyphButton("\uE74A", L.T("往上移"), () => Move(-1));
        up.IsEnabled = index > 0;
        var down = Ui.GlyphButton("\uE74B", L.T("往下移"), () => Move(1));
        down.IsEnabled = index < items.Count - 1;
        rows[(items, index)] = (box, up, down);
        return Ui.Row(2, up, down, Ui.IconButton(Symbol.Delete, L.T("刪除"), () => { items.RemoveAt(index); Rebuild(AfterDelete(items, index)); }));

        void Move(int by)
        {
            var to = index + by;
            (items[to], items[index]) = (items[index], items[to]);
            // 同一列的同一顆，可以一直按；到頭了（停用）給另一個方向的
            Rebuild(_ => rows[(items, to)] is var row && (by < 0 ? row.Up : row.Down) is { IsEnabled: true } same ? same : by < 0 ? row.Down : row.Up);
        }
    }
}

/// <summary>
/// 對這場會議提問（同 Mac 的 AskTab，M§21.8、R19.6）：回答附上錄音時間點，點了跳過去；問答紀錄留在會議裡。
/// 錄音中問的（M§129）也列在這裡，結論上方標「錄音中問的」；錄完時還在回答的那一題在這裡顯示「正在回答…」和取消
/// </summary>
public sealed class AskTab
{
    readonly AppHost host;
    readonly MainWindow window;
    readonly LiveAsk liveAsk;
    readonly TextBox input = new() { AcceptsReturn = false, TextWrapping = TextWrapping.Wrap };
    /// <summary>打到一半的字跟著會議走（R160.22、M§140）：換會議再回來還在，錄音中打的接著打</summary>
    readonly AskDrafts.Field draft;
    /// <summary>這一頁的提問（M§136.4）：正在回答的卡片、失敗的那一題、停止時放回輸入框的問題</summary>
    readonly AskFlow flow;
    readonly AskFollow follow = new();
    /// <summary>正在問（或失敗、停止的那一題）是哪一場</summary>
    long? flowMeeting;
    ScrollViewer? scroll;
    StackPanel? list;
    MeetingDetail? detail;
    /// <summary>上一次畫的是哪一場、幾題、是不是正在回答</summary>
    (long Meeting, int Count, bool Answering)? shownRecords;
    /// <summary>這一頁和下面的輸入列一直是同一個，重畫時只換上面的問答：搬動輸入框會掉焦點、打到一半的字接不下去（design-windows §11.89）</summary>
    readonly Grid page = new();
    readonly Border answers = new();
    readonly Border inputBar = new();
    string? inputBarKey;
    DropDownButton? clearButton;

    public AskTab(AppHost host, MainWindow window, LiveAsk liveAsk)
    {
        this.host = host;
        this.window = window;
        this.liveAsk = liveAsk;
        flow = new AskFlow(host);
        flow.Changed += () => window.Refresh();
        draft = new AskDrafts.Field(host.Ask.Drafts, () => input.Text, text => input.Text = text);
        input.TextChanged += (_, _) => draft.Save();
        input.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { Submit(); e.Handled = true; } };
        // 錄音中換了深淺色，錄完帶著草稿回到這裡（design-windows §11.90）
        Reuse.RedrawsTextOnThemeChange(input);
    }

    /// <summary>DEBUG 的控制通道：停止、重試、重新回答、刪除（M§136.7）</summary>
    public AskFlow Flow => flow;

    /// <summary>重新回答、「提問」、例子不能按的原因（正在回答、整理工具不能用）</summary>
    string? Blocked() => AskSuggestions.BlockedReason(host.Ask.UnavailableReason, flow.Busy || host.Ask.Busy || liveAsk.MeetingId is not null);

    AskCardActions Actions => new(Reanswer, Delete, Blocked);

    /// <summary>同一題再問一次（R161.5）：還在錄這場而且是錄音中問的用即時逐字稿，其他用正式逐字稿（存成一般的提問）</summary>
    public void Reanswer(Data.QuestionRecord record)
    {
        if (Blocked() is not null || record.Id is not long id) return;
        if (record.IsLive && host.Recorder.IsRecording && host.Recorder.MeetingId == record.MeetingId) liveAsk.Reanswer(record);
        else Submit(record.Question, id, record.MeetingId);
    }

    public void Delete(Data.QuestionRecord record)
    {
        if (record.Id is not long id || flow.Run?.Replacing == id) return;
        host.Db.DeleteQuestion(id);
        window.Refresh();
    }

    /// <summary>失敗的那一題按「重試」</summary>
    public void Retry()
    {
        if (flow.Failure is not { } failure || Blocked() is not null) return;
        flow.ClearFailure();
        Submit(failure.Run.Question, failure.Run.Replacing, flowMeeting);
    }

    StreamingCard NewCard(AskRun run, Action stop)
    {
        var card = new StreamingCard(run.Question, null, run.StartedAt, () => L.F("正在用 %@ 回答…", host.Settings.Provider.ShortLabel()), stop,
            (panel, answer) => AnswerBody(panel, answer, false, null, Seek, null));
        card.Grew = () => { if (scroll is not null && list is not null) follow.Follow(scroll, card.Root, list); };
        return card;
    }

    void Seek(string time)
    {
        if (TimeFormat.Seconds(time) is double s) host.Player.Seek(s);
    }

    /// <summary>
    /// 提問頁空白時可以點的例子（R160.10、M§135.4，同 Mac 的 AskSuggestions）：小的次要按鈕，點了直接問。
    /// 整理工具不能用、正在回答時停用，滑過寫原因（同「提問」按鈕，R160.7）
    /// </summary>
    public static FrameworkElement Suggestions(IReadOnlyList<string> questions, string? blocked, Action<string> ask)
    {
        var panel = new FlowPanel { Spacing = 8, LineSpacing = 8 };
        foreach (var question in questions)
        {
            var button = Sheet.Pill(question, compact: true, click: () => ask(question));
            button.IsEnabled = blocked is null;
            panel.Children.Add(Ui.Reasoned(button, blocked, L.T("問這一題")));
        }
        return panel;
    }

    public FrameworkElement Show(MeetingDetail value, bool changed)
    {
        detail = value;
        var id = value.Meeting.Id!.Value;
        input.PlaceholderText = L.T("問這場會議，例如：誰負責寄信的部分？");
        // 換了一場：上一場失敗的那一題不留（R161.4）
        if (flowMeeting != id && !flow.Busy) flow.ClearFailure(notify: false);
        draft.Show(id);
        // 還沒出字就停止：問題放回輸入框（R161.3）
        if (flow.Restore is { } restore && flowMeeting == id)
        {
            draft.PutBack(restore);
            flow.Restore = null;
        }
        var records = host.Db.Questions(id);
        var here = flowMeeting == id;
        var answering = here && flow.Busy;
        var failure = here ? flow.Failure : null;
        var list = this.list = new StackPanel { Spacing = 18, Padding = new Thickness(32, 20, 32, 20) };
        if (records.Count == 0 && !answering && failure is null && liveAsk.MeetingId != id)
            list.Children.Add(Ui.Column(10, Ui.Heading(L.T("問這場會議"), MeetingLanguage.Zh, Ui.C(18)),
                Ui.Text(L.T("回答只根據這場會議的會議紀錄和逐字稿，每一點都附上時間，點了就能聽原話。"), Ui.C(14), color: Ui.Secondary),
                // 例子做成可以點的問題（R160.10）
                Suggestions(AskSuggestions.ForMeeting(value.Notes), Blocked(), q => Submit(q))));
        // 錄音中問的（M§129.1）：結論上方灰字「錄音中問的」；出處照一般的提問跳播放。重新回答的那一題畫正在回答的卡片、失敗時畫失敗的卡片
        var last = records.LastOrDefault()?.Id;
        foreach (var record in records)
        {
            if (answering && flow.Run?.Replacing == record.Id && flow.Card is { } replacing) replacing.MoveTo(list);
            else if (failure is { } f && f.Run.Replacing == record.Id) list.Children.Add(AskCards.FailedCard(f.Run.Question, f.Message, Retry, Blocked()));
            else
            {
                var questionCard = QuestionCard(record, null, Seek, null, caption: record.IsLive ? L.T("錄音中問的") : null, actions: Actions, isLast: record.Id == last);
                // 每張卡片都有「拷貝」「刪除」這些：以那一題為鍵（design-windows §11.91），刪了一題焦點不會落到下一題的同一顆
                Reuse.SameAll(questionCard, $"ask.card:{record.Id}");
                list.Children.Add(questionCard);
            }
        }
        if (answering && flow.Run?.Replacing is null && flow.Card is { } card) card.MoveTo(list);
        else if (failure is { } f && f.Run.Replacing is null) list.Children.Add(AskCards.FailedCard(f.Run.Question, f.Message, Retry, Blocked()));
        if (liveAsk.MeetingId == id)
            list.Children.Add(Ui.Row(10, new ProgressRing { IsActive = true, Width = 16, Height = 16 },
                Ui.Text(L.F("正在用 %@ 回答…", host.Settings.Provider.ShortLabel()), color: Ui.Secondary),
                Ui.Link(L.T("停止"), () => liveAsk.Stop())));
        // 每次重畫都整串重建：焦點在卡片的按鈕上時給新的同一顆（design-windows §11.91）
        Reuse.SameAll(list, "ask.list");
        // 同一場重畫、題數沒有變多（背景的工作做完、刪了一題）：停在原來看的位置，不捲到最下面
        var offset = shownRecords is { } shown && shown.Meeting == id && records.Count <= shown.Count && !shown.Answering && !answering ? this.scroll?.VerticalOffset : null;
        shownRecords = (id, records.Count, answering);
        var scroll = this.scroll = new ScrollViewer { Content = Ui.Page(list) };
        follow.Attach(scroll);
        if (page.RowDefinitions.Count == 0)
        {
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.Children.Add(answers);
            Grid.SetRow(inputBar, 1);
            page.Children.Add(inputBar);
        }
        answers.Child = scroll;
        // 輸入列留著，能不能問、深淺色換了才重建
        var barKey = $"{host.Ask.UnavailableReason}\u001F{Ui.ThemeKey}";
        var rebuilt = inputBarKey != barKey;
        if (rebuilt)
        {
            inputBarKey = barKey;
            (inputBar.Child, clearButton) = InputBar(input, () => Submit(), () => _ = detail?.Meeting.Id is long shownId ? Dialogs.ClearQuestions(window, host, shownId, window.Refresh) : Task.CompletedTask, host, window);
        }
        clearButton!.Visibility = records.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        // 重建了：放完、「更多」收不收起來也決定了，馬上還焦點（design-windows §11.90）
        if (rebuilt) Reuse.RestoreFocus(input);
        // 正在回答（新的一題）時捲到那張卡片、出字時跟著捲（AskFollow）；其他時候捲到最下面
        scroll.Loaded += (_, _) =>
        {
            if (answering && flow.Run?.Replacing is null && flow.Card is { } c) follow.Follow(scroll, c.Root, list);
            else if (!answering) scroll.ChangeView(null, Math.Min(offset ?? double.MaxValue, scroll.ScrollableHeight), null, true);
        };
        return page;
    }

    /// <param name="suggested">點了的例子（R160.10）、重新回答、重試的問題；null 是輸入框裡的字</param>
    /// <param name="replacing">重新回答：換掉哪一題</param>
    /// <param name="meeting">問哪一場；沒給是這一頁的那場（DEBUG 的 ask 選了會議馬上送，這一頁可能還沒換過去）</param>
    public void Submit(string? suggested = null, long? replacing = null, long? meeting = null)
    {
        var question = (suggested ?? input.Text).Trim();
        if (question.Length == 0 || (meeting ?? detail?.Meeting.Id) is not long id || Blocked() is not null) return;
        if (suggested is null) input.Text = "";
        flowMeeting = id;
        follow.Following = true;
        flow.Start(new AskRun { Question = question, Replacing = replacing }, (run, token) => host.Ask.AskMeeting(id, question, token, run), NewCard);
    }

    /// <summary>
    /// 提問的輸入列（單場和所有會議共用）和它的「更多」（清除問答紀錄；沒有問答時收起來）。
    /// 重建之前焦點在框裡、送出上的，放回畫面後在 window 裡還給框、新的送出（design-windows §11.90；同步放回去的地方放完叫 Reuse.RestoreFocus）；
    /// activating：在視窗的 Activated 裡重建（等 WinUI 啟用時還焦點的那一下）
    /// </summary>
    public static (FrameworkElement Bar, DropDownButton More) InputBar(TextBox input, Action submit, Action clear, AppHost host, Window window, bool activating = false)
    {
        var inputFocus = input.FocusState;
        var sendFocus = AskComposer.SendOf(input)?.FocusState ?? FocusState.Unfocused;
        var moreFocus = moreOf.TryGetValue(input, out var oldMore) ? oldMore.FocusState : FocusState.Unfocused;
        var column = Ui.Column(6);
        column.Padding = new Thickness(32, 12, 32, 12);
        if (host.Ask.UnavailableReason is { } reason) column.Children.Add(Ui.Text(reason, 12, color: Ui.Signal));
        // 同彈窗的框（R106.4，同 Mac 的 .textFieldStyle(.sheet)）；送出是框內右下角的 ↑（R154.8，同 Mac 的 AskComposer）
        var ask = new Button();
        ask.Click += (_, _) => submit();
        var allowed = host.Ask.UnavailableReason is null;
        var more = new DropDownButton { Content = new SymbolIcon(Symbol.More) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, L.T("更多"));
        var menu = new MenuFlyout();
        menu.Items.Add(Ui.DangerItem(L.T("清除問答紀錄…"), clear, icon: null));
        more.Flyout = menu;
        more.VerticalAlignment = VerticalAlignment.Bottom;
        more.Margin = new Thickness(0, 0, 0, 4);
        moreOf.AddOrUpdate(input, more);
        // 輸入框一直用同一個（重畫時打到一半的字還在）
        var box = Reuse.PlacedIn(AskComposer.Wrap(Reuse.TakenOut(input), ask, 1), input);
        AskComposer.Bind(input, ask, () => allowed);
        column.Children.Add(Ui.Bar(null, box, more, 10));
        // 還的時候新的送出停用了（變成不能問）、「更多」收起來了（沒有問答）就給框，不然焦點留在 WinUI 移過去的地方
        if (inputFocus != FocusState.Unfocused) Reuse.RestoreFocusWhenPlaced(window, input, inputFocus, activating: activating);
        else if (sendFocus != FocusState.Unfocused)
            Reuse.RestoreFocusWhenPlaced(window, input, sendFocus, () => AskComposer.SendOf(input) is { IsEnabled: true } send ? send : input, activating);
        else
            Reuse.RestoreFocusWhenPlaced(window, input, moreFocus, () => moreOf.TryGetValue(input, out var now) && now.Visibility == Visibility.Visible ? now : input, activating);
        // 跟上面的問答同一欄（R175、W§11.93）
        return (Ui.Page(column), more);
    }

    // 輸入列的「更多」（重建時是新的一顆）：重建之前有焦點就還給新的那顆
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, DropDownButton> moreOf = new();

    /// <summary>
    /// 一組問答（R139、M§111）：問題、結論、重點（右邊的 ①②）、來源（跨會議照會議分組，同一段原文只列一次）；
    /// 問所有會議（meetingOf 有給）時最下面一行「用哪些詞、哪段期間找到幾場會議」（R133.1、R139.4）：meetingOf 找不在垃圾桶的會議（已刪的不列），openMeeting 打開那場。
    /// caption：結論上方一行灰字（同 Mac 的 QuestionView.caption，M§129.1：錄音畫面寫根據即時逐字稿、錄完寫「錄音中問的」）。
    /// actions：底列和右鍵的動作（R161.5，M§136.5）；isLast：最後一題底列一直顯示
    /// </summary>
    public static FrameworkElement QuestionCard(Data.QuestionRecord record, Func<long, string?>? meetingTitle, Action<string> onCitation, Action<long, string>? onMeetingCitation,
        Func<long, Meeting?>? meetingOf = null, Action<long>? openMeeting = null, string? caption = null, AskCardActions? actions = null, bool isLast = false)
    {
        // 問答是會議內容，跟著文字大小（R59.2）
        var panel = Ui.Column(10, Ui.Text(record.Question, Ui.C(14), bold: true, select: true));
        if (caption is not null) panel.Children.Add(Ui.Text(caption, Ui.C(12), color: Ui.Secondary));
        var answer = AskPrompt.Answer.Decode(record.Answer);
        if (answer is not null) AnswerBody(panel, answer, record.MeetingId is null, meetingTitle, onCitation, onMeetingCitation, meetingOf, openMeeting);
        var card = Ui.Tinted(new Border { Child = panel, Padding = new Thickness(14), CornerRadius = new CornerRadius(10) }, Ui.Subtle);
        if (actions is null) return card;
        // 底列和右鍵（R161.5）：最後一題一直顯示，其他的滑過才顯示
        string Plain() => AskCards.PlainText(record, meetingTitle, id => meetingOf?.Invoke(id)?.MeetingDate);
        var (footer, setVisible) = AskCards.Footer(record, answer?.Stopped == true, actions, Plain);
        panel.Children.Add(footer);
        setVisible(isLast);
        card.PointerEntered += (_, _) => setVisible(true);
        card.PointerExited += (_, _) => setVisible(isLast);
        card.ContextFlyout = AskCards.Menu(record, actions, Plain);
        return card;
    }

    /// <summary>
    /// 回答的內容（R139、R162、M§111、§136.5）：結論、重點（右邊的 ①②）、AI 的建議、來源（跨會議照會議分組，同一段原文只列一次）；
    /// 問所有會議（crossMeeting、meetingOf 有給）時最下面一行「用哪些詞、哪段期間找到幾場會議」（R133.1、R139.4）。正在回答的一半的回答也用這個
    /// </summary>
    public static void AnswerBody(Panel panel, AskPrompt.Answer answer, bool crossMeeting, Func<long, string?>? meetingTitle, Action<string> onCitation,
        Action<long, string>? onMeetingCitation, Func<long, Meeting?>? meetingOf = null, Action<long>? openMeeting = null)
    {
        var content = new AskAnswerContent(answer, meetingTitle, id => meetingOf?.Invoke(id)?.MeetingDate);
        void Open(AskAnswerContent.Source source)
        {
            var c = source.Citation;
            if (c.Time.Length == 0) return;
            if (c.MeetingId is long m && onMeetingCitation is not null) onMeetingCitation(m, c.Time); else onCitation(c.Time);
        }
        // 結論（回答常用 **粗體**，畫面上拿掉記號；寫到一半只有開頭的記號時也拿掉）
        if (content.Conclusion.Length > 0)
            panel.Children.Add(Ui.Text(content.Conclusion.Replace("**", ""), Ui.C(14), color: answer.Found ? null : Ui.Secondary, select: true));
        if (content.Points.Count > 0) panel.Children.Add(PointsView(content, Open));
        if (content.Note.Length > 0) panel.Children.Add(Ui.Text(content.Note.Replace("**", ""), Ui.C(14), select: true));
        if (content.Suggestions.Count > 0) panel.Children.Add(SuggestionsView(content));
        if (content.Groups.Count > 0) panel.Children.Add(SourcesView(content, Open, openMeeting));
        // 問所有會議：用哪些詞、哪段期間找到哪幾場（R133.1、R139.4）；沒存關鍵詞的舊問答、單場的提問不顯示
        if (crossMeeting && meetingOf is not null && answer.Keywords is { } keywords && (keywords.Count > 0 || answer.DateFrom is not null))
            panel.Children.Add(SearchTrail(keywords, answer.MeetingIds ?? [], meetingOf, openMeeting, answer.DateFrom, answer.DateTo));
    }

    /// <summary>AI 的建議（R162.1、R162.5）：會議裡沒說過的想法；每條前面灰色燈泡，右邊拷貝這一條（按了換打勾 1.5 秒）</summary>
    static FrameworkElement SuggestionsView(AskAnswerContent content)
    {
        var title = SectionTitle(L.T("AI 的建議"));
        ToolTipService.SetToolTip(title, L.T("這些是 AI 依會議內容提出的想法，不是會議裡說過或決定的事"));
        var column = Ui.Column(5, title);
        foreach (var suggestion in content.Suggestions)
        {
            var grid = new Grid { ColumnSpacing = 6 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var bulb = new FontIcon { Glyph = "\uEA80", FontSize = Ui.C(12), Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(bulb, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var text = Ui.Text(suggestion.Replace("**", ""), Ui.C(14), select: true);
            var name = L.T("拷貝這一條建議");
            var copy = Ui.Borderless(new Button { Content = AskCards.Glyph(AskCards.CopyGlyph, 13), Padding = new Thickness(5, 3, 5, 3),
                VerticalAlignment = VerticalAlignment.Top });
            ToolTipService.SetToolTip(copy, name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(copy, name);
            var plain = suggestion.Replace("**", "");
            copy.Click += async (_, _) =>
            {
                AskCards.Copy(plain);
                copy.Content = AskCards.Glyph(AskCards.CheckGlyph, 13);
                await Task.Delay(1500);
                copy.Content = AskCards.Glyph(AskCards.CopyGlyph, 13);
            };
            Grid.SetColumn(text, 1);
            Grid.SetColumn(copy, 2);
            grid.Children.Add(bulb);
            grid.Children.Add(text);
            grid.Children.Add(copy);
            column.Children.Add(grid);
        }
        return column;
    }

    static TextBlock SectionTitle(string title)
    {
        var text = Ui.Text(title, Ui.C(13), color: Ui.Secondary);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(text, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        return text;
    }

    /// <summary>來源的序號按鈕（①）：灰色，點了同點那個來源</summary>
    static FrameworkElement NumberLink(AskAnswerContent.Source source, Action<AskAnswerContent.Source> open, string? label = null)
    {
        var link = Ui.Link(label ?? AskAnswerContent.Circled(source.Number), () => open(source));
        Ui.SetTimeActive(link, false);   // 灰色（R127.4）；對比主題時照平台的超連結顏色
        link.FontSize = Ui.C(13);
        var c = source.Citation;
        ToolTipService.SetToolTip(link, c.Time.Length == 0 ? L.T("出自這場會議的參考文件")
            : c.MeetingId is null ? L.F("從 %@ 開始播放", c.Time) : L.F("打開這場會議，從 %@ 開始", c.Time));
        return link;
    }

    /// <summary>重點：「•」、一句話、右邊依據的來源序號</summary>
    static FrameworkElement PointsView(AskAnswerContent content, Action<AskAnswerContent.Source> open)
    {
        var column = Ui.Column(5, SectionTitle(L.T("重點")));
        foreach (var point in content.Points)
        {
            var grid = new Grid { ColumnSpacing = 6 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var bullet = Ui.Text("•", Ui.C(14), color: Ui.Secondary);   // l10n-skip
            var text = Ui.Text(point.Text.Replace("**", ""), Ui.C(14), select: true);
            var numbers = Ui.Row(2, [.. point.Sources.Select(content.SourceOf).OfType<AskAnswerContent.Source>().Select(s => NumberLink(s, open))]);
            numbers.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(text, 1);
            Grid.SetColumn(numbers, 2);
            grid.Children.Add(bullet);
            grid.Children.Add(text);
            grid.Children.Add(numbers);
            column.Children.Add(grid);
        }
        return column;
    }

    /// <summary>來源：跨會議照會議分組（會議名字和日期，點了打開那場），下面每個「① 時間 原文」，點了跳到那一刻</summary>
    static FrameworkElement SourcesView(AskAnswerContent content, Action<AskAnswerContent.Source> open, Action<long>? openMeeting)
    {
        var column = Ui.Column(8, SectionTitle(L.T("來源")));
        foreach (var group in content.Groups)
        {
            var block = Ui.Column(4);
            if (group.MeetingId is long id)
            {
                var title = Ui.Text(group.Title, Ui.C(13), wrap: false);
                var header = group.Date.Length > 0 ? Ui.Row(0, title, Ui.Text(" · " + group.Date, Ui.C(13), color: Ui.Secondary, wrap: false)) : (FrameworkElement)title;   // l10n-skip
                var link = Ui.PlainLink(new HyperlinkButton { Content = Ui.FollowForeground(header), Padding = new Thickness(0) });
                ToolTipService.SetToolTip(link, L.T("打開這場會議"));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(link, $"{group.Title} {group.Date}");
                link.Click += (_, _) => openMeeting?.Invoke(id);
                block.Children.Add(link);
            }
            foreach (var source in group.Sources)
            {
                var c = source.Citation;
                FrameworkElement lead;
                if (c.Time.Length == 0)
                {
                    // 參考文件的出處（M§39.3）：沒有錄音的時間點，quote 開頭寫了文件名稱和頁數
                    var clip = new SymbolIcon(Symbol.Attach) { Foreground = Ui.Secondary };
                    ToolTipService.SetToolTip(clip, L.T("出自這場會議的參考文件"));
                    lead = Ui.Row(4, clip, Ui.Text(AskAnswerContent.Circled(source.Number), Ui.C(13), color: Ui.Secondary, wrap: false));
                }
                else lead = NumberLink(source, open, $"{AskAnswerContent.Circled(source.Number)} {c.Time}");
                var row = Ui.Split(lead, Ui.Text(c.Quote, Ui.C(13), color: Ui.Secondary, maxLines: 2), 8);
                if (group.MeetingId is not null) row.Margin = new Thickness(12, 0, 0, 0);
                block.Children.Add(row);
            }
            column.Children.Add(block);
        }
        return column;
    }

    /// <summary>「「A」「B」」（英文 “A”, “B”）；最多列 5 個，多的寫「等 N 個詞」（同 Mac 的 SearchTrail.wordList）</summary>
    public static string WordList(IReadOnlyList<string> keywords)
    {
        var shown = string.Join(MeetingLanguages.Ui("", ", "), keywords.Take(5).Select(k => MeetingLanguages.Ui($"「{k}」", $"“{k}”")));  // l10n-skip：引號
        return keywords.Count > 5 ? shown + L.F("等 %lld 個詞", (long)keywords.Count) : shown;
    }

    /// <summary>
    /// 問所有會議的回答上方（R133.1、M§107，同 Mac 的 SearchTrail）：灰字「用「A」「B」找到 N 場會議」，「N 場會議」可以點，在下面展開這幾場（日期、標題，點了打開那場的紀錄）。
    /// 已經刪掉、在垃圾桶的不算；找不到時「用…找過，沒有相關的會議」；當時找到的後來都刪了「用…找到的會議都已經刪除」
    /// </summary>
    static FrameworkElement SearchTrail(IReadOnlyList<string> keywords, IReadOnlyList<long> meetingIds, Func<long, Meeting?> meetingOf, Action<long>? openMeeting,
        string? dateFrom = null, string? dateTo = null)
    {
        // 「2026-11-16～2026-11-22 和「A」「B」」：日期範圍接關鍵詞（R139.4，同 Mac 的 SearchTrail.basis）；中文的日期前後空一格
        var range = dateFrom is null ? null : dateTo is null || dateTo == dateFrom ? dateFrom : $"{dateFrom}～{dateTo}";   // l10n-skip
        var words = string.Join(MeetingLanguages.Ui("和", " and "),
            new[] { range is null ? null : MeetingLanguages.Ui($" {range} ", range), keywords.Count > 0 ? WordList(keywords) : null }.OfType<string>());
        var rows = meetingIds.Select(meetingOf).OfType<Meeting>().Where(m => m.DeletedAt is null).ToList();
        if (rows.Count == 0)
            return Ui.Text(meetingIds.Count == 0 ? L.F("用%@找過，沒有相關的會議", words) : L.F("用%@找到的會議都已經刪除", words), Ui.C(13), color: Ui.Secondary);
        var list = Ui.Column(4);
        list.Margin = new Thickness(12, 0, 0, 0);
        list.Visibility = Visibility.Collapsed;
        foreach (var meeting in rows)
        {
            var title = Ui.Text(meeting.DisplayTitle, Ui.C(13), wrap: false);
            title.Language = Ui.ContentLanguage(meeting.MeetingLanguage);
            var row = Ui.PlainLink(new HyperlinkButton { Content = Ui.FollowForeground(Ui.Row(10, Ui.Text(meeting.MeetingDate, Ui.C(13), color: Ui.Secondary, wrap: false), title)), Padding = new Thickness(0) });
            ToolTipService.SetToolTip(row, L.T("打開這場會議"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{meeting.MeetingDate} {meeting.DisplayTitle}");
            var id = meeting.Id ?? 0;
            row.Click += (_, _) => openMeeting?.Invoke(id);
            list.Children.Add(row);
        }
        // 「N 場會議」加底線、後面小箭頭；點了展開、再點收起（就地換，不整頁重畫）
        var count = new TextBlock { Text = L.F("%lld 場會議", (long)rows.Count), FontSize = Ui.C(13), TextDecorations = Windows.UI.Text.TextDecorations.Underline };
        var chevron = new FontIcon { Glyph = "\uE70D", FontSize = 9, VerticalAlignment = VerticalAlignment.Center };
        var toggle = Ui.PlainLink(new HyperlinkButton { Content = Ui.Row(3, count, chevron), Padding = new Thickness(0) }, Ui.Secondary);
        void Update()
        {
            var open = list.Visibility == Visibility.Visible;
            chevron.Glyph = open ? "\uE70E" : "\uE70D";
            ToolTipService.SetToolTip(toggle, open ? L.T("收起") : L.T("列出這幾場會議"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, count.Text);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(toggle, open ? L.T("已展開") : L.T("已收起"));
        }
        toggle.Click += (_, _) =>
        {
            list.Visibility = list.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            Update();
        };
        Update();
        var line = Ui.Row(4, Ui.Text(L.F("用%@找到", words), Ui.C(13), color: Ui.Secondary, wrap: false), toggle);
        return Ui.Column(6, line, list);
    }
}
