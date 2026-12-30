using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Transcribe;

namespace Shiyin.App.Views;

/// <summary>
/// 主視窗側欄的「詞彙」（R129、R138、M§103、§110、design-windows §11.62、§11.68，同 Mac 的 GlossaryPage）：清單為主——
/// 頁首、找或新增的框、群組那一排、詞的清單（自動分欄），整頁一起捲；最寬 1040、靠左（清單是分欄的格子，寬的視窗排到 4 欄）
/// </summary>
public sealed class GlossaryPage
{
    readonly ScrollViewer scroll;

    public GlossaryEditor Editor { get; }
    public FrameworkElement Root => scroll;

    /// <summary>頁面和設定頁共用的說明（同 Mac 的 GlossaryPage.description）</summary>
    public static string Description => L.T("系統名、產品名、人名的正確寫法。轉錄時當成提示，整理時也會參考。");

    public GlossaryPage(AppHost host, MainWindow window)
    {
        Editor = new GlossaryEditor(host, window);
        scroll = new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(28, 24, 28, 32), Child = new ReadingColumn(Editor.Root, 1040, centered: true) },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    /// <summary>主視窗重畫時：資料沒變就不重建（捲動位置、框裡的字、焦點留著）</summary>
    public void Show() => Editor.Refresh();
}

/// <summary>
/// 詞彙表的內容（R94、R117、R124、R126、R138）：頁首（標題、N 個詞、「⋯」放匯入匯出和群組的改名刪除）、找或新增的一個框
/// （打字篩選、Enter 加入、框下面說按 Enter 會做什麼）、群組那一排（選了兩個以上時換成「已選 N 個」那一排）、建議加入的詞、
/// 詞的清單（ListView Extended 加 ItemsWrapGrid 自動分 1～4 欄、先直後橫：點選、Ctrl／Shift 多選、方向鍵、雙擊／F2／Enter 就地改、Delete、Ctrl+A、Esc；
/// 每格詞和後面灰色小字的群組，滑過或選到那一格才有「⋯」）、
/// 公司的詞彙、轉錄提示。打字只重畫清單那一塊、選取只重畫群組那一排（整頁重畫時焦點會跑掉）
/// </summary>
public sealed class GlossaryEditor
{
    readonly AppHost host;
    readonly MainWindow window;
    readonly Border root = new();
    readonly AfterTyping afterTyping;
    /// <summary>重建之後焦點給新的同一顆，清單的一列照詞的 id</summary>
    readonly RepaintFocus focus;
    AppSettings S => host.Settings;

    public FrameworkElement Root => root;

    /// <summary>框裡的字、選到的詞（R138.2、R138.4）：整頁重畫時留著</summary>
    string query = "";
    readonly HashSet<long> selected = [];
    List<GlossaryTerm> glossaryTerms = [];
    List<GlossaryTerm> glossaryAll = [];
    List<GlossaryGroup> glossaryGroups = [];
    Dictionary<long, List<long>> glossaryMemberships = [];
    /// <summary>群組那一排、清單：每次重建都換新的（舊的還在舊的版面裡，再放進新的版面 WinUI 會丟例外）</summary>
    Border toolbarHost = new();
    Border listHost = new();
    /// <summary>清單照卡片的寬度重排（FillList 換清單時換掉）</summary>
    Action? layoutList;
    TextBlock? hint;
    TextBox? findBox;
    ListView? listView;
    /// <summary>清單上現在列的詞（FillList）</summary>
    List<long> listed = [];
    readonly Dictionary<long, Button> moreButtons = [];
    long? hovered;
    bool settingSelection;
    /// <summary>剛匯入、匯出的說明：框下面寫一次</summary>
    string? glossaryNotice;
    long? scrollTo;
    /// <summary>群組的新增、改名、刪除，刪除好幾個的確認開著（同時只能開一個 ContentDialog）</summary>
    bool dialogOpen;
    /// <summary>正在就地改的詞（R100）</summary>
    long? editingTerm;
    /// <summary>詞彙表看哪一組（R126.2、M§100.3）：0 全部、-1 未分類、其他是群組 id；不記住，DEBUG 的 glossaryfilter 也改這裡</summary>
    public long GlossaryFilter { get; set; }

    public GlossaryEditor(AppHost host, MainWindow window)
    {
        this.host = host;
        this.window = window;
        // 公司詞彙表更新了（R53.3）：看著這一頁時重畫
        host.Enterprise.Glossary.Changed += () => host.Post(() => { if (root.XamlRoot is not null) Refresh(); });
        afterTyping = new AfterTyping(() => root, Refresh);
        focus = new RepaintFocus(window, root, item: control => control is ListViewItem { Content: FrameworkElement { Tag: long id } } ? () => ItemOf(id) : null);
    }

    /// <summary>清單上這個詞的那一列（剛換的清單要先排一次才有）</summary>
    ListViewItem? ItemOf(long id)
    {
        if (listView is not { } list || list.Items.OfType<FrameworkElement>().FirstOrDefault(row => row.Tag is long term && term == id) is not { } row) return null;
        list.UpdateLayout();
        return list.ContainerFromItem(row) as ListViewItem;
    }

    /// <summary>看著的群組 id；群組被刪掉了當成「全部」</summary>
    long? GlossaryGroupId => GlossaryFilter > 0 && glossaryGroups.Any(g => g.Id == GlossaryFilter) ? GlossaryFilter : null;
    long EffectiveGlossaryFilter => GlossaryFilter > 0 && GlossaryGroupId is null ? 0 : GlossaryFilter;
    List<long> GroupsOf(GlossaryTerm term) => term.Id is long id && glossaryMemberships.TryGetValue(id, out var g) ? g : [];
    string? GroupName(long id) => glossaryGroups.FirstOrDefault(g => g.Id == id)?.Name;

    int GlossaryCount(long filter) => filter switch
    {
        0 => glossaryAll.Count,
        -1 => glossaryAll.Count(t => GroupsOf(t).Count == 0),
        _ => glossaryAll.Count(t => GroupsOf(t).Contains(filter)),
    };

    /// <summary>這一組的詞，照選的排序（R126.5）</summary>
    List<GlossaryTerm> GlossaryInFilter()
    {
        var filter = EffectiveGlossaryFilter;
        var terms = filter switch
        {
            0 => glossaryAll,
            -1 => glossaryAll.Where(t => GroupsOf(t).Count == 0).ToList(),
            _ => glossaryAll.Where(t => GroupsOf(t).Contains(filter)).ToList(),
        };
        return S.GlossarySort switch
        {
            "recent" => Enumerable.Reverse(terms).ToList(),
            "alpha" => terms.OrderBy(t => t.Term, StringComparer.CurrentCultureIgnoreCase).ToList(),
            _ => terms,
        };
    }

    /// <summary>目前列出來的詞（框裡有字時只有符合的）</summary>
    List<GlossaryTerm> ShownTerms() => query.Trim().Length == 0 ? glossaryTerms : glossaryTerms.Where(t => AppController.GlossaryMatches(t.Term, query)).ToList();

    /// <summary>選取裡列在清單上的（被刪掉的、篩選掉的不算，動作只作用在看得到的，同 Mac）</summary>
    public List<long> CheckedTerms() => ShownTerms().Select(t => t.Id!.Value).Where(selected.Contains).ToList();

    // DEBUG 的控制通道（M§110）：選幾個詞、在框裡打字、按 Enter
    public string Query => query;
    public IReadOnlyList<string> SelectedTermNames => ShownTerms().Where(t => selected.Contains(t.Id!.Value)).Select(t => t.Term).ToList();
    public void DebugSelect(IEnumerable<long> ids) { selected.Clear(); selected.UnionWith(ids); Rebuild(); }
    public void DebugFind(string text) { query = text; if (findBox is not null) findBox.Text = text; UpdateHint(); FillList(); }
    public void DebugSubmit() => Submit();

    /// <summary>Ctrl+F（R129.4）：找或新增的框</summary>
    public void FocusSearch() => findBox?.Focus(FocusState.Keyboard);

    /// <summary>詞彙表從檔案匯入（R117.2）：.txt、.csv、.tsv，一律合併；結果寫在輸入框下面</summary>
    async Task ImportGlossaryFile()
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary };
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            foreach (var ext in new[] { ".txt", ".csv", ".tsv" }) picker.FileTypeFilter.Add(ext);
            if (await picker.PickSingleFileAsync() is not { } file) return;
            glossaryNotice = host.Controller.ImportGlossary(file.Path, GlossaryGroupId);
        }
        catch (System.Runtime.InteropServices.COMException e) { glossaryNotice = e.Message; }
        Rebuild();
    }

    /// <summary>詞彙表匯出成文字檔（R117.1）</summary>
    async Task ExportGlossaryFile()
    {
        try
        {
            // 看著某一組時只匯出那一組，檔名帶群組名（R126.4）
            var group = EffectiveGlossaryFilter switch { 0 => null, -1 => L.T("未分類"), var id => GroupName(id) };
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedFileName = group is null ? L.T("拾音詞彙表") : Path.GetFileNameWithoutExtension(L.F("拾音詞彙表 - %@.txt", group)),
            };
            picker.FileTypeChoices.Add(L.T("純文字（txt）"), [".txt"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            if (await picker.PickSaveFileAsync() is not { } file) return;
            glossaryNotice = host.Controller.ExportGlossary(file.Path, EffectiveGlossaryFilter == 0 ? null : [.. glossaryTerms.Select(t => t.Term)]);
        }
        catch (System.Runtime.InteropServices.COMException e) { glossaryNotice = e.Message; }
        Rebuild();
    }

    string? shownSignature;
    /// <summary>上次比對時的樣子：清單沒重讀過、設定沒變時連比對都不用（算簽名要讀四張表，「建議加入」還要掃所有會議）</summary>
    (int Lists, string Theme, string Sort, long Filter, MeetingLanguage Language, IReadOnlyList<string> Company, string? Server)? compared;
    /// <summary>公司的詞用參考比對：換了一定是另一份清單（這一頁沒在畫面上時換的也看得出來）</summary>
    (int, string, string, long, MeetingLanguage, IReadOnlyList<string>, string?) Inputs => (window.State.ListsLoaded, Ui.ThemeKey, S.GlossarySort, GlossaryFilter,
        S.DefaultMeetingLanguage, host.Enterprise.Glossary.Terms, host.Enterprise.Account?.ServerName);

    /// <summary>畫面用到的資料：一樣時主視窗的重畫不用重建</summary>
    string Signature() => string.Join('\u001F', Ui.ThemeKey, S.GlossarySort, GlossaryFilter, S.DefaultMeetingLanguage,
        string.Join(',', host.Db.Glossary().Select(t => $"{t.Id}:{t.Term}")), string.Join(',', host.Db.GlossaryGroups().Select(g => $"{g.Id}:{g.Name}")),
        string.Join(';', host.Db.GlossaryMemberships().OrderBy(p => p.Key).Select(p => $"{p.Key}:{string.Join(',', p.Value)}")),
        string.Join(',', host.Db.GlossarySuggestions().Select(s => s.Term)), string.Join(',', host.Enterprise.Glossary.Terms), host.Enterprise.Account?.ServerName);

    /// <summary>主視窗重畫時：資料變了才重建。改了詞彙、會議都會讓主視窗重讀清單；公司的詞彙更新時自己重建（上面的 Changed）</summary>
    public void Refresh()
    {
        if (root.Child is not null)
        {
            var inputs = Inputs;
            if (compared == inputs) return;
            if (Signature() == shownSignature)
            {
                compared = inputs;
                return;
            }
            // 正在找詞、改一個詞：重建會換掉輸入框，組字到一半的不見（2026-12-22）。換了深淺色時不等；
            // 正在就地改一個詞時照樣等，那個框失去焦點就存，換掉會把半個詞存進去
            // 正按著按鈕、選單開著時也等（Reuse.InHand）
            if ((compared?.Theme == Ui.ThemeKey || editingTerm is not null) && Reuse.IsTyping(root) || Reuse.InHand(root)) { afterTyping.Wait(); return; }
        }
        Rebuild();
    }

    /// <summary>整個內容重建（加了、刪了詞，換了群組、排序，公司的詞更新了）</summary>
    /// <param name="next">焦點給誰，同 <see cref="RepaintFocus.Run"/></param>
    public void Rebuild(Func<FocusState, Control?>? next = null)
    {
        // 從選單選的（右鍵、「⋯」、排序）：等選單收起來、焦點回到原本那一列再換，不然 WinUI 找不到回去的地方，焦點跑到「錄音」
        if (root.Child is not null && Reuse.MenuOpen(root))
        {
            Reuse.WhenFree(root, () => Rebuild(next));
            return;
        }
        focus.Run(root, () =>
        {
            afterTyping.Stop();
            compared = Inputs;
            shownSignature = Signature();
            root.Child = Build();
        }, next);
    }

    void LoadTerms()
    {
        glossaryAll = host.Db.Glossary();
        glossaryGroups = host.Db.GlossaryGroups();
        glossaryMemberships = host.Db.GlossaryMemberships();
        glossaryTerms = GlossaryInFilter();
        // 被刪掉的詞：選取裡拿掉
        selected.IntersectWith(glossaryAll.Select(t => t.Id).OfType<long>());
    }

    FrameworkElement Build()
    {
        LoadTerms();
        toolbarHost = new Border();
        listHost = new Border();
        listHost.SizeChanged += (_, _) => layoutList?.Invoke();
        var column = Ui.Column(14, Header(), FindField(), toolbarHost);
        UpdateToolbar();
        if (glossaryNotice is { } notice)
        {
            glossaryNotice = null;
            column.Children.Add(Ui.Text(notice, 12, color: Ui.Secondary));
        }
        var suggestions = host.Db.GlossarySuggestions();
        if (suggestions.Count > 0) column.Children.Add(SuggestionsCard(suggestions));
        column.Children.Add(listHost);
        FillList();
        // 公司詞彙表（R53.3）：唯讀，接在自己的詞後面；打開這頁時更新
        var company = host.Enterprise.Glossary.Terms;
        if (company.Count > 0)
        {
            var server = host.Enterprise.Account?.ServerName is { Length: > 0 } name ? name : L.T("公司");
            column.Children.Add(new Expander
            {
                Header = Ui.Column(2, Ui.Text(L.F("公司的詞彙（%lld 個）", company.Count), 14),
                    Ui.Caption(L.F("由%@的管理者維護，接在你的詞後面一起用。", server))),
                Content = Ui.Text(string.Join(L.English ? ", " : "、", company), 13, select: true), // l10n-skip
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            });
        }
        _ = host.Enterprise.RefreshGlossary();
        var merged = CompanyGlossary.Merge(glossaryAll.Select(t => t.Term), company);
        if (merged.Count > 0)
        {
            var prompt = WhisperRules.Prompt(merged, S.DefaultMeetingLanguage);
            var fitting = WhisperRules.FittingTermCount(merged, S.DefaultMeetingLanguage);
            // 放不下時說明轉錄會先放跟那場會議有關的詞（R124.4、M§98.4）
            if (fitting < merged.Count)
            {
                column.Children.Add(Ui.Text(L.F("共 %lld 個詞，轉錄一次只放得下約 %lld 個，會先放跟那場會議有關的詞。", merged.Count, fitting), 12, color: Ui.Secondary));
                column.Children.Add(Ui.Text(L.F("沒有相關的詞時的轉錄提示：%@", prompt), 12, color: Ui.Tertiary, select: true));
            }
            else column.Children.Add(Ui.Text(L.F("目前的轉錄提示：%@", prompt), 12, color: Ui.Tertiary, select: true));
        }
        return column;
    }

    // MARK: 頁首（R138.1）

    FrameworkElement Header()
    {
        var title = Ui.Heading(MeetingLanguages.Ui("詞彙", "Glossary"), MeetingLanguage.Zh, 26);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        var more = Ui.QuietIcon("\uE712", L.T("更多"), L.T("匯入、匯出、群組"), null, 16);
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) => FillMoreMenu(flyout.Items);
        more.Flyout = flyout;
        var right = Ui.Row(10);
        if (glossaryAll.Count > 0) right.Children.Add(Ui.Text(L.F("%lld 個詞", (long)glossaryAll.Count), 13, color: Ui.Secondary, wrap: false));
        right.Children.Add(more);
        right.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Column(6, Ui.Bar(title, null, right), Ui.Text(GlossaryPage.Description, 13, color: Ui.Secondary));
    }

    /// <summary>頁首的「⋯」：匯入、匯出；看著群組時多改名、刪除群組</summary>
    void FillMoreMenu(IList<MenuFlyoutItemBase> items)
    {
        items.Clear();
        items.Add(Ui.Item(L.T("從檔案匯入…"), () => _ = ImportGlossaryFile(), glyph: "\uE8B5"));
        var exportTitle = GlossaryGroupId is long g && GroupName(g) is { } name ? L.F("匯出「%@」…", name) : L.T("匯出…");
        items.Add(Ui.Item(exportTitle, () => _ = ExportGlossaryFile(), enabled: glossaryTerms.Count > 0, glyph: "\uEDE1"));
        if (GlossaryGroupId is long id)
        {
            items.Add(new MenuFlyoutSeparator());
            items.Add(Ui.Item(L.T("重新命名群組…"), () => _ = GroupNameDialog(id, []), icon: Symbol.Edit));
            items.Add(Ui.DangerItem(L.T("刪除群組…"), () => _ = ConfirmDeleteGroup(id)));
        }
    }

    // MARK: 找或新增（R138.2）

    FrameworkElement FindField()
    {
        // 一次貼上好幾個也可以（R94.1）：多行的輸入框（貼上好幾行才不會只留第一行），Enter 送出、Shift+Enter 換行
        var box = Sheet.TextField(query, L.T("找詞，或打新的詞按 Enter 加入"));
        box.AcceptsReturn = true;
        box.TextWrapping = TextWrapping.Wrap;
        box.MaxHeight = 120;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, L.T("找詞或新增"));
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        findBox = box;
        box.TextChanged += (_, _) =>
        {
            if (box.Text == query) return;
            query = box.Text;
            UpdateHint();
            // 多打一個字、列出來的詞還是同一批：清單（每個詞一格）不用重建（M§140）
            if (listView is null || !ShownTerms().Select(t => t.Id!.Value).SequenceEqual(listed)) FillList();
            UpdateToolbar();
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape && box.Text.Length > 0) { e.Handled = true; box.Text = ""; return; }
            if (e.Key != Windows.System.VirtualKey.Enter
                || Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            Submit();
        };
        hint = Ui.Text("", 12, color: Ui.Secondary);
        UpdateHint();
        return Ui.Column(6, box, hint);
    }

    void UpdateHint()
    {
        if (hint is null) return;
        var text = host.Controller.GlossaryFindHint(query);
        hint.Text = text ?? "";
        hint.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Enter：加入新的詞（看著群組時放進那一組）；只加一個或都已經有時選到它們，一次加好幾個時不選、只捲到第一個（同 Mac）</summary>
    void Submit()
    {
        var (select, target) = host.Controller.SubmitGlossaryFind(query, GlossaryGroupId);
        if (target is null && select.Count == 0) return;
        query = "";
        selected.Clear();
        selected.UnionWith(select);
        scrollTo = target;
        Rebuild();   // 焦點留在框裡，可以接著打下一個
    }

    // MARK: 群組那一排、選了好幾個時的那一排（R138.3、R138.4）

    void UpdateToolbar()
    {
        var checkedIds = CheckedTerms();
        FrameworkElement? left;
        if (checkedIds.Count > 1) left = SelectionBar(checkedIds);
        else if (glossaryGroups.Count == 0)
            left = glossaryAll.Count > 0 ? Ui.Link(L.T("新增群組…"), () => _ = GroupNameDialog(null, [])) : null;   // 還沒有詞時用不到群組
        else left = GroupChips();
        FrameworkElement? right = checkedIds.Count <= 1 && glossaryAll.Count > 1 ? SortButton() : null;
        toolbarHost.Child = left is null && right is null ? null : Ui.Bar(null, left, right, 12);
    }

    FrameworkElement SelectionBar(List<long> ids)
    {
        var groupFlyout = new MenuFlyout();
        groupFlyout.Opening += (_, _) => FillGroupMenu(groupFlyout.Items, CheckedTerms());
        var row = Ui.Row(14, Ui.Text(L.F("已選 %lld 個", (long)ids.Count), 13, color: Ui.Secondary, wrap: false),
            new DropDownButton { Content = L.T("加到群組"), Flyout = groupFlyout });
        if (GlossaryGroupId is long gid && GroupName(gid) is { } name)
            row.Children.Add(Ui.Link(L.F("從「%@」移出", name), () => { host.Controller.SetGroup(gid, CheckedTerms(), false); Rebuild(); }));
        var delete = Ui.Link(L.T("刪除…"), () => _ = ConfirmDeleteTerms(CheckedTerms()));
        delete.Foreground = Ui.Danger;
        row.Children.Add(delete);
        row.Children.Add(Ui.Link(L.T("取消"), ClearSelection));
        row.VerticalAlignment = VerticalAlignment.Center;
        return row;
    }

    /// <summary>
    /// 建議加入（M§17.5）：跟字同色的卡片（不用琥珀色，R138.5）。預設只列前 5 條，「再看 N 條」／「收起」記住在設定（R160.18，鍵同 Mac）；
    /// 兩條以上時標題列右邊「全部忽略」（灰字）、「全部加入」
    /// </summary>
    FrameworkElement SuggestionsCard(List<GlossarySuggestion> all)
    {
        var (shown, hidden) = AppController.GlossarySuggestionPage(all, S.GlossarySuggestionsExpanded);
        var title = Ui.Column(2, Ui.Text(L.T("建議加入"), 14), Ui.Caption(L.T("從參加者、說話者名字、校正過的字、會議標題找到的")));
        FrameworkElement? actions = null;
        if (all.Count > 1)
        {
            var terms = all.Select(s => s.Term).ToList();
            var dismissAll = Ui.PlainLink(Ui.Link(L.T("全部忽略"), () => { host.Controller.DismissGlossarySuggestions(terms); Rebuild(); }), Ui.Secondary);
            ToolTipService.SetToolTip(dismissAll, L.F("這 %lld 個建議都不加，之後也不再建議", all.Count));
            var addAll = Ui.Link(L.T("全部加入"), () => { host.Controller.AddTerms(string.Join("\n", terms), GlossaryGroupId); Rebuild(); });
            ToolTipService.SetToolTip(addAll, L.F("把這 %lld 個詞都加進詞彙表", all.Count));
            actions = Ui.Row(12, dismissAll, addAll);
            actions.VerticalAlignment = VerticalAlignment.Top;
        }
        var list = Ui.Column(6, Ui.Bar(null, title, actions, 12));
        foreach (var s in shown)
            list.Children.Add(Ui.Bar(Ui.Row(8, Ui.Text(s.Term, 14), Ui.Caption(s.SourceLabel)), null,
                Ui.Row(8, Ui.Link(L.T("忽略"), () => { host.Controller.DismissGlossarySuggestion(s.Term); Rebuild(); }), Ui.Link(L.T("加入"), () => { host.Controller.AddTerms(s.Term, GlossaryGroupId); Rebuild(); }))));
        var expanded = S.GlossarySuggestionsExpanded;
        if (hidden > 0 || expanded && all.Count > AppController.GlossarySuggestionsShown)
        {
            var toggle = Ui.PlainLink(Ui.Link(expanded ? L.T("收起") : L.F("再看 %lld 條", hidden), () =>
            {
                S.Set(AppSettings.GlossarySuggestionsExpandedKey, !expanded);
                Rebuild();
            }), Ui.Secondary);
            toggle.FontSize = 13;
            list.Children.Add(toggle);
        }
        return Ui.Card(new ScrollViewer { Content = list, MaxHeight = expanded ? 280 : double.PositiveInfinity }, 12);
    }

    /// <summary>「全部」「未分類」、每個群組（右鍵改名、刪除；選到的群組旁邊一顆「⋯」，同右鍵，R160.17）、最後一顆「＋」新增群組</summary>
    FrameworkElement GroupChips()
    {
        var bar = new FlowPanel { Spacing = 6, LineSpacing = 6 };
        var filter = EffectiveGlossaryFilter;
        Button Chip(string title, long target)
        {
            var on = filter == target;
            var chip = new Button
            {
                Content = Ui.Row(4, Ui.Text(title, 13, bold: on, wrap: false), Ui.Text(GlossaryCount(target).ToString(System.Globalization.CultureInfo.InvariantCulture), 13, color: Ui.Secondary, wrap: false)),
                CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 3), MinHeight = 0,
                Background = on ? Ui.Subtle : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderBrush = Ui.Divider, BorderThickness = new Thickness(on ? 0 : 1),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, title);
            chip.Click += (_, _) => { GlossaryFilter = target; Rebuild(); };
            return chip;
        }
        bar.Children.Add(Chip(L.T("全部"), 0));
        bar.Children.Add(Chip(L.T("未分類"), -1));
        foreach (var group in glossaryGroups)
        {
            var chip = Chip(group.Name, group.Id);
            var id = group.Id;
            void Fill(MenuFlyout menu)
            {
                menu.Items.Clear();
                menu.Items.Add(Ui.Item(L.T("重新命名…"), () => _ = GroupNameDialog(id, []), icon: Symbol.Edit));
                menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(Ui.DangerItem(L.T("刪除群組…"), () => _ = ConfirmDeleteGroup(id)));
            }
            chip.ContextFlyout = RowMore.Context(Fill);
            if (filter != id)
            {
                bar.Children.Add(chip);
                continue;
            }
            // 選到的群組：旁邊一顆「⋯」一直看得到（同側欄選到的列）
            var more = RowMore.Button(Fill);
            RowMore.Attach(chip, more, () => true);
            more.Margin = new Thickness(2, 0, 0, 0);
            var pair = Ui.Row(0, chip, more);
            chip.VerticalAlignment = VerticalAlignment.Center;
            bar.Children.Add(pair);
        }
        bar.Children.Add(Ui.QuietIcon("\uE710", L.T("新增群組…"), L.T("新增群組…"), () => _ = GroupNameDialog(null, []), 14));
        return bar;
    }

    /// <summary>排序的下拉（R126.5）：字寫目前的排序，不加底</summary>
    FrameworkElement SortButton()
    {
        (string Value, string Title)[] sorts = [("added", L.T("加入順序")), ("recent", L.T("最近加入")), ("alpha", L.T("字母順序"))];
        var current = sorts.FirstOrDefault(s => s.Value == S.GlossarySort).Title ?? sorts[0].Title;
        var flyout = new MenuFlyout();
        foreach (var (value, title) in sorts)
        {
            var item = new RadioMenuFlyoutItem { Text = title, GroupName = "glossarySort", IsChecked = value == S.GlossarySort };
            item.Click += (_, _) => { S.Set(AppSettings.GlossarySortKey, value); Rebuild(); };
            flyout.Items.Add(item);
        }
        var button = new DropDownButton
        {
            Content = Ui.Text(current, 13, color: Ui.Secondary, wrap: false), Flyout = flyout,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(6, 2, 6, 2),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, L.T("排序"));
        button.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }

    // MARK: 清單（R138.4）

    void FillList()
    {
        moreButtons.Clear();
        listView = null;
        layoutList = null;
        var shown = ShownTerms();
        listed = [.. shown.Select(t => t.Id!.Value)];
        if (glossaryAll.Count == 0)
        {
            listHost.Child = Ui.Text(L.T("還沒有詞彙。在上面的框打字按 Enter 加入；用詞修正時勾選「加進詞彙表」也會加到這裡。"), 13, color: Ui.Secondary);
            return;
        }
        if (shown.Count == 0)
        {
            listHost.Child = Ui.Text(query.Trim().Length == 0 ? L.T("這一組還沒有詞彙") : L.F("沒有含「%@」的詞彙", query.Trim()), 13, color: Ui.Secondary);
            return;
        }
        var list = new ListView { SelectionMode = ListViewSelectionMode.Extended, Padding = new Thickness(0), ItemContainerStyle = CellStyle };
        // 自動分欄（R138.4、M§110）：ItemsWrapGrid 直的排，每欄最多 rows 格（MaximumRowsOrColumns），先由上往下排滿一欄再換下一欄（同字典）；
        // 欄數照卡片的寬度（每 190 一欄，1～4 欄），寬度變了重算。多選、方向鍵照 ListView
        list.ItemsPanel = (ItemsPanelTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            "<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsWrapGrid Orientation='Vertical'/></ItemsPanelTemplate>");
        // 外面那一層整頁一起捲：清單自己不捲（不然滾輪被清單吃掉）
        ScrollViewer.SetVerticalScrollMode(list, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var count = shown.Count;
        void Layout()
        {
            if (list.ItemsPanelRoot is not ItemsWrapGrid panel || listHost.ActualWidth <= 0) return;
            var width = listHost.ActualWidth - 2 * CardPadding - 2;   // 卡片的內距、框線
            var columns = Math.Clamp((int)(width / ColumnWidth), 1, 4);
            var rows = (count + columns - 1) / columns;
            panel.MaximumRowsOrColumns = Math.Max(rows, 1);
            panel.ItemWidth = Math.Floor(width / columns);
            panel.ItemHeight = CellHeight;
        }
        list.Loaded += (_, _) => Layout();
        layoutList = Layout;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, MeetingLanguages.Ui("詞彙", "Glossary"));
        FrameworkElement? target = null;
        foreach (var term in shown)
        {
            var row = Row(term);
            list.Items.Add(row);
            if (term.Id == scrollTo) target = row;
        }
        settingSelection = true;
        foreach (var item in list.Items.OfType<FrameworkElement>())
            if (item.Tag is long id && selected.Contains(id)) list.SelectedItems.Add(item);
        settingSelection = false;
        list.SelectionChanged += (_, _) =>
        {
            if (settingSelection) return;
            // 看得到的照清單的選取；篩選掉的留著（框清空後還在，同 Mac）
            var visible = shown.Select(t => t.Id!.Value).ToHashSet();
            selected.ExceptWith(visible);
            selected.UnionWith(list.SelectedItems.OfType<FrameworkElement>().Select(e => e.Tag).OfType<long>());
            UpdateMoreButtons();
            UpdateToolbar();
        };
        list.KeyDown += (_, e) =>
        {
            if (editingTerm is not null) return;
            switch (e.Key)
            {
                case Windows.System.VirtualKey.F2:
                case Windows.System.VirtualKey.Enter:
                    if (CheckedTerms() is [var only]) { e.Handled = true; StartEditing(only); }
                    break;
                case Windows.System.VirtualKey.Delete:
                    e.Handled = DeleteChecked();
                    break;
                case Windows.System.VirtualKey.Escape:
                    if (list.SelectedItems.Count > 0) { e.Handled = true; ClearSelection(); }
                    break;
            }
        };
        // 雙擊就地改（R100）。第二下按下去就來了，放開時清單會把焦點給這一列：先打開的話輸入框馬上沒了焦點、又收掉
        //（2026-12-30 虛擬機：照真人的速度，按五次有四次進不去），等放開再打開
        list.DoubleTapped += (_, e) =>
        {
            if (editingTerm is not null) return;
            for (var element = e.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
                if (element is FrameworkElement { Tag: long id }) { e.Handled = true; Reuse.WhenFree(root, () => StartEditing(id)); return; }
        };
        listView = list;
        listHost.Child = Ui.Card(list, CardPadding);
        if (target is not null)
        {
            scrollTo = null;
            target.Loaded += (_, _) => target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
        }
    }

    /// <summary>分欄：每 190 一欄、每格高 30（同 Mac）；卡片內距 6</summary>
    const double ColumnWidth = 190, CellHeight = 32, CardPadding = 6;

    /// <summary>格子：沒有最小高度、左右內距小一點，內容撐滿格子（「⋯」靠右）</summary>
    static Style CellStyle
    {
        get
        {
            var style = new Style(typeof(ListViewItem));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 0, 4, 0)));
            style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0d));
            style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0d));
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            return style;
        }
    }

    /// <summary>一格：詞、後面灰色小字的群組名（一行，太長從尾巴截），滑過或選到時右邊「⋯」；就地改時整格是輸入框（不放按鈕）</summary>
    FrameworkElement Row(GlossaryTerm term)
    {
        var id = term.Id!.Value;
        var grid = new Grid { Tag = id, ColumnSpacing = 4, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, term.Term);
        if (editingTerm == id)
        {
            // 就地改一個詞（R100、M§110）：格子窄，不放「取消」「儲存」；Enter 存、Esc 取消、失去焦點也存；改成已經有的詞時合併
            var edit = Sheet.TextField(term.Term, L.T("詞彙"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(edit, L.F("修改「%@」", term.Term));   // 跟清單的名字分開
            edit.MinHeight = 0;
            edit.Padding = new Thickness(6, 2, 6, 2);
            edit.FontSize = 14;
            var done = false;
            // keys：按 Enter、Esc 的，焦點回到這個詞那一列（接著用方向鍵）；點了別的地方的留在點的那裡
            void Close(bool save, bool keys)
            {
                if (done) return;
                done = true;
                editingTerm = null;
                if (save && edit.Text.Trim().Length > 0 && edit.Text.Trim() != term.Term) host.Controller.RenameTerm(id, edit.Text);
                // 先只換清單：離開這一格多半是點了別的（「找詞或新增」、上面的群組），整頁重建會把剛點的換掉、接著打的字不見。數目、建議加入照資料變了的規則換（Refresh）
                LoadTerms();
                // 改成已經有的詞會合併：焦點到留下的那一個
                var kept = glossaryAll.Any(t => t.Id == id) ? id : glossaryAll.FirstOrDefault(t => t.Term == edit.Text.Trim())?.Id ?? 0;
                focus.Run(listHost, FillList, keys ? _ => ItemOf(kept) : null);
            }
            edit.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Close(save: true, keys: true); }
                else if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Close(save: false, keys: true); }
            };
            // 開了右鍵選單（貼上、全選）也算離開：選單關掉後焦點回到這一格，還在改
            edit.LostFocus += (_, _) => Reuse.WhenFree(root, () => { if (edit.FocusState == FocusState.Unfocused) Close(save: true, keys: false); });
            edit.Loaded += (_, _) => { edit.Focus(FocusState.Programmatic); edit.SelectAll(); };
            Grid.SetColumnSpan(edit, 2);
            grid.Children.Add(edit);
            return grid;
        }
        var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        label.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = term.Term, FontSize = 14 });
        // 在哪些群組（R126.3）：詞後面的灰色小字
        var names = GroupsOf(term).Select(GroupName).OfType<string>().ToList();
        if (names.Count > 0)
            label.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "  " + string.Join(L.English ? ", " : "、", names), FontSize = 12, Foreground = Ui.Secondary });   // l10n-skip
        ToolTipService.SetToolTip(label, names.Count > 0 ? $"{term.Term}（{string.Join(L.English ? ", " : "、", names)}）" : term.Term);   // l10n-skip
        grid.Children.Add(label);
        // 滑過或選到那一格才有「⋯」（內容同右鍵）
        var more = Ui.QuietIcon("\uE712", L.T("更多動作"), L.T("更多動作"), null, 13);
        more.Padding = new Thickness(4, 2, 4, 2);
        more.MinHeight = 0;
        var moreMenu = new MenuFlyout();
        moreMenu.Opening += (_, _) => FillTermMenu(moreMenu.Items, id);
        more.Flyout = moreMenu;
        Grid.SetColumn(more, 1);
        grid.Children.Add(more);
        moreButtons[id] = more;
        SetMoreVisible(id);
        grid.PointerEntered += (_, _) => { hovered = id; SetMoreVisible(id); };
        grid.PointerExited += (_, _) => { if (hovered == id) hovered = null; SetMoreVisible(id); };
        // 右鍵：同「⋯」
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => FillTermMenu(menu.Items, id);
        grid.ContextFlyout = menu;
        return grid;
    }

    void SetMoreVisible(long id)
    {
        if (!moreButtons.TryGetValue(id, out var more)) return;
        var on = hovered == id || selected.Contains(id);
        more.Opacity = on ? 1 : 0;
        more.IsHitTestVisible = on;
        more.IsTabStop = on;
    }

    void UpdateMoreButtons() { foreach (var id in moreButtons.Keys) SetMoreVisible(id); }

    /// <summary>右鍵、「⋯」：在選取裡而且選了好幾個時是整組的選單，不然是這一個詞的（重新命名、加到群組、從這一組移出、刪除）</summary>
    void FillTermMenu(IList<MenuFlyoutItemBase> items, long id)
    {
        items.Clear();
        var checkedIds = CheckedTerms();
        var many = checkedIds.Count > 1 && checkedIds.Contains(id);
        var ids = many ? checkedIds : [id];
        if (!many) items.Add(MenuLook.Hint(Ui.Item(L.T("重新命名…"), () => StartEditing(id), icon: Symbol.Edit), MenuLook.Rename));
        var groups = new MenuFlyoutSubItem { Text = L.T("加到群組") };
        FillGroupMenu(groups.Items, ids);
        items.Add(groups);
        if (GlossaryGroupId is long current && GroupName(current) is { } currentName)
            items.Add(Ui.Item(L.F("從「%@」移出", currentName), () => { host.Controller.SetGroup(current, ids, false); Rebuild(); }));
        items.Add(new MenuFlyoutSeparator());
        items.Add(many ? Ui.DangerItem(L.F("刪除 %lld 個…", (long)ids.Count), () => _ = ConfirmDeleteTerms(ids))
            : MenuLook.Hint(Ui.DangerItem(L.T("刪除"), () => DeleteOne(id)), MenuLook.Delete));
    }

    void StartEditing(long id)
    {
        // 從選單選的：等選單收起來，不然它會把焦點還給已經拆掉的那一列
        if (Reuse.MenuOpen(root))
        {
            Reuse.WhenFree(root, () => StartEditing(id));
            return;
        }
        editingTerm = id;
        focus.Run(listHost, FillList, _ => null);   // 輸入框載入後自己拿焦點、全選
    }

    void ClearSelection()
    {
        selected.Clear();
        if (listView is { } list)
        {
            settingSelection = true;
            list.SelectedItems.Clear();
            settingSelection = false;
        }
        UpdateMoreButtons();
        focus.Run(toolbarHost, UpdateToolbar);   // 按的可能是這一排的「取消」
    }

    /// <summary>Delete 鍵（R129.4、R138.4）：一個直接刪（同原本的垃圾桶），好幾個要確認；回傳有沒有處理</summary>
    public bool DeleteChecked()
    {
        var ids = CheckedTerms();
        if (ids.Count == 0 || editingTerm is not null) return false;
        if (ids.Count == 1) DeleteOne(ids[0]);
        else _ = ConfirmDeleteTerms(ids);
        return true;
    }

    /// <summary>刪掉一個詞：焦點到補上來的那一列，可以接著用方向鍵</summary>
    void DeleteOne(long id)
    {
        var at = listed.IndexOf(id);
        var beside = at + 1 < listed.Count ? listed[at + 1] : at > 0 ? listed[at - 1] : 0;
        host.Controller.DeleteTerm(id);
        selected.Remove(id);
        Rebuild(_ => ItemOf(beside));
    }

    /// <summary>「加到群組 ▸」：每個群組一項，這幾個詞都在裡面的打勾（點了全部移出），否則點了全部加入；最後「新增群組…」</summary>
    void FillGroupMenu(IList<MenuFlyoutItemBase> items, List<long> ids)
    {
        items.Clear();
        foreach (var group in glossaryGroups)
        {
            var all = ids.Count > 0 && ids.All(t => glossaryMemberships.TryGetValue(t, out var g) && g.Contains(group.Id));
            var item = new ToggleMenuFlyoutItem { Text = group.Name, IsChecked = all };
            var gid = group.Id;
            item.Click += (_, _) => { host.Controller.SetGroup(gid, ids, !all); Rebuild(); };
            items.Add(item);
        }
        if (glossaryGroups.Count > 0) items.Add(new MenuFlyoutSeparator());
        items.Add(Ui.Item(L.T("新增群組…"), () => _ = GroupNameDialog(null, ids)));
    }

    /// <summary>
    /// 新增（renameId 是 null；terms 是建好要加進去的詞）或重新命名群組：同名時合併（新增的空群組不能建），同 Mac 的 RenameSheet。
    /// 照 Sheet 樣子的對話框（R106、design-windows §11.39），開在主視窗上
    /// </summary>
    async Task GroupNameDialog(long? renameId, List<long> terms)
    {
        if (dialogOpen || window.XamlRoot is null) return;
        dialogOpen = true;
        var saved = false;
        var original = renameId is long rid ? GroupName(rid) ?? "" : "";
        var heading = renameId is null ? L.T("新增群組") : L.T("重新命名群組");
        var sheet = new SheetDialog(window, heading);
        var hint = Sheet.Subtitle("");
        var box = Sheet.TextField(original, L.T("群組名稱"));
        var primary = Sheet.Pill(renameId is not null ? L.T("儲存") : terms.Count == 0 ? L.T("建立") : L.T("建立並加入"), Sheet.Kind.Primary);
        sheet.Form.Children.Add(Sheet.Header(heading, sheet.Cancel, hint));
        sheet.Form.Children.Add(box);
        sheet.Form.Children.Add(Sheet.Buttons(null, Sheet.Pill(L.T("取消"), click: sheet.Cancel), primary));
        string? Conflict() => glossaryGroups.FirstOrDefault(g => g.Id != renameId && string.Equals(g.Name, box.Text.Trim(), StringComparison.OrdinalIgnoreCase))?.Name;
        bool CanSave()
        {
            var trimmed = box.Text.Trim();
            var conflict = trimmed.Length == 0 ? null : Conflict();
            return trimmed.Length > 0 && (renameId is null || trimmed != original) && !(renameId is null && terms.Count == 0 && conflict is not null);
        }
        void Update()
        {
            var trimmed = box.Text.Trim();
            var conflict = trimmed.Length == 0 ? null : Conflict();
            hint.Text = conflict is null ? L.T("例如專案、客戶或部門。一個詞可以在好幾個群組。")
                : renameId is not null ? L.F("已經有「%@」，儲存後會合併成一個。", conflict)
                : terms.Count == 0 ? L.F("已經有「%@」。", conflict) : L.F("已經有「%@」，詞彙會加進那一組。", conflict);
            primary.IsEnabled = CanSave();
        }
        void Save()
        {
            if (!CanSave()) return;
            saved = true;
            sheet.Close();
        }
        primary.Click += (_, _) => Save();
        box.TextChanged += (_, _) => Update();
        sheet.Submit = Save;
        sheet.Primary = primary;
        sheet.Focus = box;
        Update();
        try { await sheet.Show(); }
        finally { dialogOpen = false; }
        if (!saved) return;
        var name = box.Text.Trim();
        if (renameId is long id)
        {
            var kept = host.Controller.RenameGlossaryGroup(id, name);
            if (GlossaryFilter == id) GlossaryFilter = kept;
        }
        else
        {
            var created = host.Controller.CreateGlossaryGroup(name, terms);
            if (terms.Count == 0) GlossaryFilter = created;
        }
        Rebuild();
    }

    async Task ConfirmDeleteGroup(long id)
    {
        if (dialogOpen || GroupName(id) is not { } name) return;
        dialogOpen = true;
        bool ok;
        try { ok = await Dialogs.Confirm(window, L.F("刪除群組「%@」？", name), L.F("裡面的 %lld 個詞彙不會被刪除。", (long)GlossaryCount(id)), L.T("刪除群組"), destructive: true); }
        finally { dialogOpen = false; }
        if (!ok) return;
        host.Controller.DeleteGlossaryGroup(id);
        if (GlossaryFilter == id) GlossaryFilter = 0;
        Rebuild();
    }

    /// <summary>刪除好幾個詞：確認（沒辦法還原）</summary>
    async Task ConfirmDeleteTerms(List<long> ids)
    {
        if (ids.Count == 0 || dialogOpen) return;
        dialogOpen = true;
        bool ok;
        try { ok = await Dialogs.Confirm(window, L.F("刪除 %lld 個詞彙？", (long)ids.Count), L.T("刪掉的詞不能復原，之後的轉錄、整理不會再用到它們。"), L.T("刪除"), destructive: true); }
        finally { dialogOpen = false; }
        if (!ok) return;
        host.Controller.DeleteTerms(ids);
        selected.ExceptWith(ids);
        Rebuild();
    }
}
