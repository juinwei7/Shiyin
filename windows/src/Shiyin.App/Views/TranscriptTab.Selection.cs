using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Transcribe;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace Shiyin.App.Views;

/// <summary>一次選好幾句（R182、M§151、design-windows §11.102）、從那個字開始播（R183、M§152、§11.103）</summary>
public sealed partial class TranscriptTab
{
    readonly SentenceSelection selection = new();
    public bool Selecting => selection.IsOn;
    readonly SelectionBar selectionBar;
    /// <summary>最近點的那一句：結束選取時焦點還給它</summary>
    long? lastPicked;

    /// <summary>一列裡選取要用到的（放在 slot.Tag）：蓋在說話者和文字上、選取中才接點擊的那一層</summary>
    sealed record RowParts(Segment Segment, Grid Row, UIElement Time, TextBlock Text, Border Cover);

    /// <summary>點到的字：畫面上的那一段文字、第幾個字（UTF-16 的位置）</summary>
    sealed record ClickedWord(string Text, int At);

    static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    /// <summary>畫面上列出來的句子</summary>
    List<long> Listed => [.. visible.Where(s => s.Id is not null).Select(s => s.Id!.Value)];

    /// <summary>選起來的句子，照逐字稿的順序。看不到的（剛換了篩選）不算，不會動到看不見的</summary>
    List<Segment> SelectedSegments => [.. visible.Where(s => s.Id is long id && selection.Ids.Contains(id))];

    // MARK: 點在一列上

    /// <summary>
    /// 這一列收滑鼠：Ctrl 點一句加入或拿掉、Shift 選一段、選取中直接點也是；Alt 點一個字從那裡播（R183.2）。
    /// 可以選取的文字、名字和時間的按鈕自己處理按下，所以連處理過的也收，用掉的再叫它們放手（Take）。
    /// 觸控、筆用 Tapped：手指按下也可能是要捲
    /// </summary>
    void AttachClicks(Grid row, Segment segment, TextBlock text, Button more)
    {
        void Click(DependencyObject? source, Point at, Point inText, bool mouse)
        {
            if (RowMore.IsFrom(source, more)) return;
            bool control = Down(VirtualKey.Control), shift = Down(VirtualKey.Shift), alt = Down(VirtualKey.Menu);
            if (mouse && alt && !control && !shift)
            {
                if (WordAt(text, inText) is not { } word) return;
                Take(source, row, text);
                Play(segment, word);
            }
            // 右 Alt（AltGr）在某些鍵盤是 Ctrl+Alt，不算
            else if (!alt && Pick(segment, at.X, control, shift)) Take(source, row, text);
        }
        row.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) => Ui.Guard(() =>
        {
            var point = e.GetCurrentPoint(row);
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
                Click(e.OriginalSource as DependencyObject, point.Position, e.GetCurrentPoint(text).Position, mouse: true);
        })), true);
        row.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) => Ui.Guard(() =>
        {
            if (e.PointerDeviceType != PointerDeviceType.Mouse) Click(e.OriginalSource as DependencyObject, e.GetPosition(row), default, mouse: false);
        })), true);
    }

    /// <summary>這一下用掉了：文字不要開始選字、按鈕（時間、名字、「接受」）放開時不要算按下</summary>
    static void Take(DependencyObject? source, Grid row, TextBlock text)
    {
        for (var node = source; node is not null && !ReferenceEquals(node, row); node = VisualTreeHelper.GetParent(node))
            if (node is ButtonBase or TextBlock) ((UIElement)node).ReleasePointerCaptures();
        Unmark(text);
    }

    /// <summary>文字裡反白的字不要了</summary>
    static void Unmark(TextBlock text)
    {
        if (text.SelectedText.Length > 0) text.Select(text.ContentStart, text.ContentStart);
    }

    /// <summary>點在一句上，回傳有沒有用掉。x：從這一列的左邊算起</summary>
    bool Pick(Segment segment, double x, bool control, bool shift)
    {
        if (segment.Id is not long id || segment.Kind != "final" || id == editingId) return false;
        // 還沒開始選時 Shift 點照舊給文字（延伸選起來的字）
        if (!selection.IsOn && !control) return false;
        // 選取中點時間照樣播放：要聽才知道是誰說的
        if (!control && !shift && x < 10 + Ui.C(58) + 7) return false;
        if (!selection.IsOn && !ReadyToSelect()) return true;
        if (shift && selection.IsOn) selection.Extend(id, Listed);
        else selection.Toggle(id, endsWhenEmpty: control);
        lastPicked = id;
        // 之後的 Delete、Ctrl+C 是給選取的句子，不是搜尋框的字
        FocusRow(id, FocusState.Pointer);
        SelectionChanged();
        return true;
    }

    /// <summary>右鍵「選取多句」：先選這一句，接著直接點別句</summary>
    void StartSelecting(long id)
    {
        if (!selection.IsOn && !ReadyToSelect()) return;
        selection.Start(id);
        lastPicked = id;
        SelectionChanged();
        // 選單關掉時 WinUI 把焦點還給打開之前的那個（可能是搜尋框）：等它還完
        list.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(() =>
        {
            if (selection.IsOn) FocusRow(id, FocusState.Programmatic);
        }));
    }

    /// <summary>有一句改到一半還沒存就不開始選（說是哪一句）；沒打字的收起來</summary>
    bool ReadyToSelect()
    {
        if (editingId is null) return true;
        if (KeepsUnsavedEdit(show: false)) return false;
        editingId = null;
        RefreshEditing();
        return true;
    }

    void FocusRow(long id, FocusState how)
    {
        if (RowOf(id) is { } row) Reuse.Give(row, how);
    }

    ListViewItem? RowOf(long id) => lines.FirstOrDefault(l => l.Segment.Id == id) is { } line ? list.ContainerFromItem(line) as ListViewItem : null;

    // MARK: 選取變了

    /// <summary>換了分頁、會議，按了 Esc、✕，做完一件事</summary>
    public void EndSelection()
    {
        if (!selection.IsOn) return;
        // 焦點在這一條的按鈕上：收起來之前給最近點的那一句（已經刪掉的話是看得到的第一句），不然跑到「播放」，接著按空白鍵就開始播
        if (selectionBar.Root.XamlRoot is { } xaml && FocusManager.GetFocusedElement(xaml) is Control focused && Reuse.IsInside(selectionBar.Root, focused)
            && ((lastPicked is long id ? RowOf(id) : null) ?? FirstShownRow()) is { } row) Reuse.Give(row, focused.FocusState);
        selection.End();
        SelectionChanged();
    }

    /// <summary>從「是誰說的」選單選的：選單關掉時 WinUI 把焦點還給打開它的按鈕，等它還完再收這一條。
    /// 先收的話那顆按鈕已經不在了，焦點落到「錄音」，接著按空白鍵就開始錄</summary>
    void EndAfterMenu() => list.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(EndSelection));

    ListViewItem? FirstShownRow() =>
        list.ItemsPanelRoot is ItemsStackPanel { FirstVisibleIndex: >= 0 and var first } ? list.ContainerFromIndex(first) as ListViewItem : null;

    /// <summary>列出來的換了（說話者篩選、原文／精簡、逐字稿變了）：看不到的不算選著</summary>
    void KeepSelection()
    {
        if (!selection.IsOn) return;
        selection.Keep(list.ItemsSource is null ? new HashSet<long>() : Listed.ToHashSet());
        SelectionChanged();
    }

    /// <summary>每一列的底、下面那一條、清單最後的空白、提示的位置</summary>
    void SelectionChanged()
    {
        if (selection.IsOn) selectionBar.Show(selection.Ids.Count, detail!.Speakers.Count > 0);
        else selectionBar.Hide();
        if (selection.IsOn) ShowReturn(false);
        ApplyColumn();
        window.LiftNotices(selection.IsOn);
        if (list.ItemsPanelRoot is not ItemsStackPanel { FirstCacheIndex: >= 0 } panel) return;
        for (var i = panel.FirstCacheIndex; i <= panel.LastCacheIndex && i < lines.Count; i++)
        {
            if (list.ContainerFromIndex(i) is not ListViewItem { ContentTemplateRoot: ContentControl { Tag: RowParts parts } } container) continue;
            Mark(parts.Row, parts.Time, parts.Segment);
            MarkSelected(container, parts);
        }
    }

    /// <summary>選取中蓋一層在說話者和文字上：點一下是選這一句，不是改名、選字；游標是箭頭，原本反白的字也不留。選起來的告訴螢幕閱讀器（畫面上是灰底）</summary>
    void MarkSelected(SelectorItem container, RowParts parts)
    {
        parts.Cover.IsHitTestVisible = selection.IsOn;
        if (selection.IsOn) Unmark(parts.Text);
        AutomationProperties.SetItemStatus(container, parts.Segment.Id is long id && selection.Ids.Contains(id) ? L.T("已選取") : "");
    }

    bool IsSelected(Segment segment) => segment.Id is long id && selection.Ids.Contains(id);

    // MARK: 拷貝、是誰說的、刪除

    void CopySelected()
    {
        if (SelectedSegments is not { Count: > 0 } chosen) return;
        var colon = new ExportText(Language).Colon;
        Copy.Text(SentenceSelection.Copied([.. chosen.Select(s => (s.Speaker is int idx ? detail!.SpeakerName(idx) : null, DisplayText(s)))], colon));
        selectionBar.Copied();
    }

    void DeleteSelected()
    {
        if (SelectedSegments is not { Count: > 0 } chosen) return;
        if (host.Controller.DeleteSegments(detail!.Meeting.Id!.Value, [.. chosen.Select(s => s.Id!.Value)])) EndSelection();
    }

    /// <summary>「是誰說的」：選起來的都是同一位說的時不列那一位</summary>
    IEnumerable<MenuFlyoutItemBase> SelectedSpeakerItems(List<Segment> chosen) =>
        SpeakerItems([.. chosen.Select(s => s.Id!.Value)], chosen.Select(s => s.Speaker).Distinct().Count() == 1 ? chosen[0].Speaker : null);

    /// <summary>選起來的有兩句以上時，在上面按右鍵是整批的選單，同下面那一條</summary>
    void FillSelectedMenu(MenuFlyout menu, List<Segment> chosen)
    {
        menu.Items.Add(MenuLook.Hint(Ui.Item(L.F("拷貝 %lld 句", chosen.Count), CopySelected, glyph: "\uE8C8"), "Ctrl+C"));
        if (detail!.Speakers.Count > 0)
        {
            var who = new MenuFlyoutSubItem { Text = L.F("這 %lld 句是誰說的", chosen.Count), Icon = new FontIcon { Glyph = "\uE77B" } };
            foreach (var item in SelectedSpeakerItems(chosen)) who.Items.Add(item);
            menu.Items.Add(who);
        }
        menu.Items.Add(MenuLook.Hint(Ui.Item(L.T("結束選取"), EndSelection, glyph: "\uE711"), "Esc"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuLook.Hint(Ui.DangerItem(L.F("刪除 %lld 句", chosen.Count), DeleteSelected), MenuLook.Delete));
    }

    /// <summary>
    /// 選取中的鍵盤（R182.4）：Esc 結束、Delete 刪除、Ctrl+C 拷貝、Ctrl+A 全選；用掉了回傳 true。
    /// 主視窗在輸入框、側欄之外的地方按鍵時先問這裡（Ctrl+Delete 平常是把會議移到垃圾桶，選取中是刪句子）
    /// </summary>
    public bool HandleKey(VirtualKey key)
    {
        if (!selection.IsOn || !root.IsLoaded || Down(VirtualKey.Shift) || Down(VirtualKey.Menu)) return false;
        var control = Down(VirtualKey.Control);
        switch (key)
        {
            case VirtualKey.Escape when !control: EndSelection(); return true;
            case VirtualKey.Delete:
                DeleteSelected();
                deletedAt = Environment.TickCount64;
                return true;
            case VirtualKey.C when control: CopySelected(); return true;
            case VirtualKey.A when control:
                selection.SelectAll(Listed);
                SelectionChanged();
                return true;
            default: return false;
        }
    }

    long? deletedAt;
    /// <summary>剛用鍵盤刪掉句子的一秒內：選取結束了，多按的那一下 Delete 會落到側欄、Ctrl+Delete 會把整場會議移到垃圾桶</summary>
    public bool JustDeleted => deletedAt is long at && Environment.TickCount64 - at < 1000;

    // MARK: 從那個字開始播（R183）

    /// <summary>
    /// 這一點（文字左上角算起）是第幾個字；在句子右邊、下面的空白是 null。TextBlock 沒有「這一點是哪個字」，
    /// 用每個字前面那條線的位置（GetCharacterRect 給的框寬度是 0）二分找
    /// </summary>
    static ClickedWord? WordAt(TextBlock text, Point point)
    {
        if (text.Text.Length is not (> 0 and var length) || text.Inlines is not [Run run]) return null;
        Rect Box(int i, LogicalDirection side = LogicalDirection.Forward) => run.ContentStart.GetPositionAtOffset(i, side).GetCharacterRect(side);
        // from 到 to 裡第一個符合的（後面的都符合）；都不符合是 to
        static int First(int from, int to, Func<int, bool> matches)
        {
            while (from < to)
            {
                var middle = (from + to) / 2;
                if (matches(middle)) to = middle;
                else from = middle + 1;
            }
            return from;
        }
        // 哪一行：第一個底部在這一點下面的字；比最後一行還低時看最後一行
        var start = First(0, length, i => Box(i).Bottom > point.Y);
        if (start == length) start = First(0, length, i => Box(i).Bottom >= Box(length - 1).Bottom);
        var line = Box(start);
        if (Math.Max(line.Top - point.Y, point.Y - line.Bottom) > line.Height / 2 || point.X < line.Left - 2) return null;
        var end = First(start, length, i => Box(i).Top >= line.Bottom - line.Height / 2);
        var at = Math.Max(start, First(start, end, i => Box(i).Left > point.X) - 1);
        // 表情、罕用字是兩個 UTF-16：點在右半邊也算這個字
        if (at > start && char.IsLowSurrogate(text.Text[at])) at--;
        // 這一行最後一個字的右邊：下一個位置往回看（往前看的話已經是下一行的開頭）
        return point.X <= Box(end, LogicalDirection.Backward).Right + 2 ? new(text.Text, at) : null;
    }

    int wordPlays;

    /// <summary>「從這裡播放」、Alt 點一個字：從那個字開始；不在字上（null）、讀不到錄音時從句子的開頭</summary>
    async void Play(Segment segment, ClickedWord? word)
    {
        var turn = ++wordPlays;
        var player = host.Player;
        if (word is null || !player.IsLoaded || WordTiming.Fraction(word.Text, word.At) <= 0)
        {
            player.Seek(segment.Start);
            return;
        }
        try
        {
            // 讀這一句的聲音（幾十毫秒）；這段時間又跳到別的地方、換了會議就不管這一次
            var (meeting, seeks) = (detail!.Meeting, player.Seeks);
            var time = await host.Controller.WordStart(meeting, segment, word.Text, word.At);
            if (turn != wordPlays || player.Seeks != seeks || window.State.Detail?.Meeting.Id != meeting.Id) return;
#if DEBUG
            DebugWordPlay = (word.At, time);
#endif
            player.Seek(time);
        }
        catch (Exception e) { Services.Log.Error($"word play failed: {e.GetType().Name} 0x{e.HResult:X8}"); }
    }

#if DEBUG
    /// <summary>控制通道的 state 讀：最近一次從字播的是第幾個字、第幾秒；選了哪幾句、下面那一條的字</summary>
    public (int At, double Time)? DebugWordPlay { get; private set; }
    public (bool On, IEnumerable<long> Ids, string? Bar) DebugSelection => (selection.IsOn, selection.Ids.Order(), selectionBar.DebugText);
    /// <summary>列出幾句、正在改哪一句、可以復原什麼、清單在螢幕上的上下緣（實際像素）、看得到的第一句、文字裡選起來（反白）的字</summary>
    public (int Listed, long? Editing, string? Undo, int Top, int Bottom, long? First, string Marked) DebugLines
    {
        get
        {
            var box = list.IsLoaded ? root.XamlRoot.CoordinateConverter.ConvertLocalToScreen(list.TransformToVisual(null).TransformBounds(new Rect(0, 0, list.ActualWidth, list.ActualHeight))) : default;
            var marked = string.Concat(lines.Select(l => list.ContainerFromItem(l) is ListViewItem { ContentTemplateRoot: ContentControl { Tag: RowParts parts } } ? parts.Text.SelectedText : null));
            var first = list.ItemsPanelRoot is ItemsStackPanel { FirstVisibleIndex: >= 0 and var at } && at < lines.Count ? lines[at].Segment.Id : null;
            return (list.ItemsSource is null ? 0 : lines.Count, editingId, detail?.SpeakerUndoLabel, box.Y, box.Y + box.Height, first, marked);
        }
    }

    /// <summary>控制通道的 charat：那一句第幾個字在螢幕上的框（實際像素）。沒建出來是 null</summary>
    public Windows.Graphics.RectInt32? DebugCharacter(long id, int at)
    {
        if (RowOf(id) is not { ContentTemplateRoot: ContentControl { Tag: RowParts { Text: { Inlines: [Run run] } text } } }) return null;
        // 平台給的框寬度是 0：到下一個位置（往回看，行尾才不會跑到下一行的開頭）
        var box = run.ContentStart.GetPositionAtOffset(at, LogicalDirection.Forward).GetCharacterRect(LogicalDirection.Forward);
        box.Width = Math.Max(0, run.ContentStart.GetPositionAtOffset(at + 1, LogicalDirection.Backward).GetCharacterRect(LogicalDirection.Backward).Left - box.Left);
        return root.XamlRoot.CoordinateConverter.ConvertLocalToScreen(text.TransformToVisual(null).TransformBounds(box));
    }
#endif
}
