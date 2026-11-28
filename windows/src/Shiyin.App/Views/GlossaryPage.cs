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
/// 主視窗側欄的「詞彙」（R129、M§103、D217、design-windows §11.62，同 Mac 的 GlossaryPage）：標題「詞彙表」和一行灰字說明，
/// 下面是詞彙表的內容（GlossaryEditor），整頁一起捲；最寬 820、靠左
/// </summary>
public sealed class GlossaryPage
{
    readonly ScrollViewer scroll;
    /// <summary>標題和說明：深淺色換了跟著重建（顏色是建的時候決定的）</summary>
    readonly Border header = new();

    public GlossaryEditor Editor { get; }
    public FrameworkElement Root => scroll;

    /// <summary>頁面和設定頁共用的說明（同 Mac 的 GlossaryPage.description）</summary>
    public static string Description => L.T("系統名、產品名、人名的正確寫法。轉錄時會當成提示（最多約 150 字），整理時也會參考。實驗顯示，有沒有詞彙提示，專有名詞的正確率差很多。");

    public GlossaryPage(AppHost host, MainWindow window)
    {
        Editor = new GlossaryEditor(host, window);
        var column = Ui.Column(18, header, Editor.Root);
        scroll = new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(32, 20, 32, 32), Child = new ReadingColumn(column, 820) },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        // Delete（R129.4）：有勾選時同「刪除勾選的 N 個…」；焦點在輸入框時是刪字
        scroll.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Delete || e.OriginalSource is TextBox) return;
            if (Editor.DeleteChecked()) e.Handled = true;
        };
    }

    string? headerTheme;

    /// <summary>
    /// 主視窗重畫時（資料一改就重畫，轉錄、整理中很頻繁）：詞、群組、公司的詞這些沒變就不重建（不然輸入框打到一半的字、焦點會不見），
    /// 標題只在深淺色換了時重建。捲動位置留著（外面那一層 ScrollViewer 不換）
    /// </summary>
    public void Show()
    {
        Editor.Refresh();
        if (headerTheme == Ui.ThemeKey && header.Child is not null) return;
        headerTheme = Ui.ThemeKey;
        var title = Ui.Heading(L.T("詞彙表"), MeetingLanguage.Zh, 26);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        header.Child = Ui.Column(6, title, Ui.Text(Description, 13, color: Ui.Secondary));
    }
}

/// <summary>
/// 詞彙表的內容（R94、R117、R124、R126，原本在設定視窗的「詞彙表」頁，R129 搬到主視窗，兩邊共用的程式只剩這一份）：
/// 新增欄位（一次貼上好幾個）、匯入匯出、群組（膠囊、右鍵、新增）、建議加入的詞、搜尋、排序、勾選（全選、加到群組、移出、刪除）、
/// 每個詞（雙擊就地改、右鍵、鉛筆、垃圾桶）、公司的詞彙、轉錄提示。打字搜尋、勾選只重畫列表那一塊（整頁重畫時焦點會跑掉）
/// </summary>
public sealed class GlossaryEditor
{
    readonly AppHost host;
    readonly MainWindow window;
    readonly Border root = new();
    AppSettings S => host.Settings;

    public FrameworkElement Root => root;

    // 搜尋、勾選（R94.2、R94.3、design-windows §11.27）：整頁重畫時留著
    string glossaryQuery = "";
    readonly HashSet<long> glossaryChecked = [];
    readonly Dictionary<long, CheckBox> glossaryBoxes = [];
    List<GlossaryTerm> glossaryTerms = [];
    StackPanel? glossaryList;
    HyperlinkButton? glossarySelect;
    Button? glossaryDelete;
    /// <summary>剛加完詞彙、匯入匯出的說明（主視窗下面的提示也有）：輸入框下面寫一次</summary>
    string? glossaryNotice;
    bool focusGlossaryInput;
    bool settingGlossaryChecks;
    /// <summary>群組的新增、改名、刪除，刪除勾選的確認開著（同時只能開一個 ContentDialog）</summary>
    bool dialogOpen;
    /// <summary>正在就地改的詞（R100）</summary>
    long? editingTerm;
    /// <summary>詞彙表看哪一組（R126.2、M§100.3）：0 全部、-1 未分類、其他是群組 id；不記住，DEBUG 的 glossaryfilter 也改這裡</summary>
    public long GlossaryFilter { get; set; }
    List<GlossaryTerm> glossaryAll = [];
    List<GlossaryGroup> glossaryGroups = [];
    Dictionary<long, List<long>> glossaryMemberships = [];
    DropDownButton? glossaryGroupMenu;
    HyperlinkButton? glossaryUngroup;
    TextBox? input;
    TextBox? search;

    public GlossaryEditor(AppHost host, MainWindow window)
    {
        this.host = host;
        this.window = window;
        // 公司詞彙表更新了（R53.3）：看著這一頁時重畫
        host.Enterprise.Glossary.Changed += () => host.Post(() => { if (root.XamlRoot is not null) Rebuild(); });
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

    /// <summary>Ctrl+F（R129.4）：詞多的時候是搜尋框，不然是新增的輸入框</summary>
    public void FocusSearch() => ((Control?)search ?? input)?.Focus(FocusState.Keyboard);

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

    /// <summary>畫面用到的資料：一樣時主視窗的重畫不用重建</summary>
    string Signature() => string.Join('\u001F', Ui.ThemeKey, S.GlossarySort, GlossaryFilter, S.DefaultMeetingLanguage,
        string.Join(',', host.Db.Glossary().Select(t => $"{t.Id}:{t.Term}")), string.Join(',', host.Db.GlossaryGroups().Select(g => $"{g.Id}:{g.Name}")),
        string.Join(';', host.Db.GlossaryMemberships().OrderBy(p => p.Key).Select(p => $"{p.Key}:{string.Join(',', p.Value)}")),
        string.Join(',', host.Db.GlossarySuggestions().Select(s => s.Term)), string.Join(',', host.Enterprise.Glossary.Terms), host.Enterprise.Account?.ServerName);

    /// <summary>主視窗重畫時：資料變了才重建</summary>
    public void Refresh()
    {
        if (root.Child is not null && Signature() == shownSignature) return;
        Rebuild();
    }

    /// <summary>整個內容重建（加了、刪了詞，換了群組、排序，公司的詞更新了）</summary>
    public void Rebuild()
    {
        shownSignature = Signature();
        root.Child = Build();
    }

    FrameworkElement Build()
    {
        glossaryAll = host.Db.Glossary();
        glossaryGroups = host.Db.GlossaryGroups();
        glossaryMemberships = host.Db.GlossaryMemberships();
        glossaryTerms = GlossaryInFilter();
        var column = Ui.Column(12);
        // 一次貼上好幾個也可以（R94.1）：換行、逗號、頓號、分號分開。多行的輸入框（最多約 4 行高，貼上好幾行才不會只留第一行），
        // Enter 送出、Shift+Enter 換行（同 Mac 的 Return 送出）
        var box = new TextBox
        {
            Header = L.T("新增詞彙"), PlaceholderText = L.T("產品名、人名；可以一次貼上好幾個"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MaxHeight = 140,
        };
        input = box;
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        var add = Ui.Button(L.T("新增"), () => { });
        add.IsEnabled = false;
        add.VerticalAlignment = VerticalAlignment.Bottom;
        box.TextChanged += (_, _) => add.IsEnabled = box.Text.Trim().Length > 0;
        void Add(bool focus)
        {
            if (box.Text.Trim().Length == 0) return;
            glossaryNotice = host.Controller.AddTerms(box.Text, GlossaryGroupId);
            focusGlossaryInput = focus;
            Rebuild();
        }
        add.Click += (_, _) => Add(focus: false);
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter
                || Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            Add(focus: true);
        };
        // 按 Enter 加完之後焦點留在輸入框，可以接著打下一個
        if (focusGlossaryInput)
        {
            focusGlossaryInput = false;
            box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        }
        column.Children.Add(Ui.Bar(null, box, add));
        // 匯入、匯出（R117、M§91）：匯入一律合併
        var importLink = Ui.Link(L.T("從檔案匯入…"), () => _ = ImportGlossaryFile());
        ToolTipService.SetToolTip(importLink, L.T("加進文字檔裡的詞（.txt、.csv），已經有的跳過，原本的詞不會被刪掉"));
        var exportLink = Ui.Link(L.T("匯出…"), () => _ = ExportGlossaryFile());
        var hasTerms = glossaryTerms.Count > 0;
        exportLink.IsEnabled = hasTerms;
        ToolTipService.SetToolTip(exportLink, hasTerms ? L.T("存成文字檔，一行一個詞") : L.T("還沒有詞彙可以匯出"));
        column.Children.Add(Ui.Row(14, importLink, exportLink));
        AddGroupBar(column);
        if (glossaryNotice is { } notice)
        {
            glossaryNotice = null;
            column.Children.Add(Ui.Text(notice, 12, color: Ui.Secondary));
        }
        var suggestions = host.Db.GlossarySuggestions();
        if (suggestions.Count > 0)
        {
            var list = Ui.Column(6, Ui.Caption(L.T("建議加入：從參加者、說話者名字、校正過的字、會議標題找到的")));
            foreach (var s in suggestions)
                list.Children.Add(Ui.Bar(Ui.Row(8, Ui.Text(s.Term, 14), Ui.Caption(s.SourceLabel)), null,
                    Ui.Row(8, Ui.Link(L.T("忽略"), () => { host.Controller.DismissGlossarySuggestion(s.Term); Rebuild(); }), Ui.Link(L.T("加入"), () => { host.Controller.AddTerms(s.Term, GlossaryGroupId); Rebuild(); }))));
            column.Children.Add(Ui.Card(new ScrollViewer { Content = list, MaxHeight = 160 }));
        }
        var terms = glossaryAll;
        if (terms.Count == 0) column.Children.Add(Ui.Text(L.T("還沒有詞彙。用詞修正時勾選「加進詞彙表」也會加到這裡。"), 13, color: Ui.Secondary));
        // 搜尋（R94.2）：超過 10 個才出現，不分大小寫
        search = null;
        if (terms.Count > 10)
        {
            var field = new TextBox { Header = L.T("搜尋詞彙"), PlaceholderText = L.T("輸入要找的字"), Text = glossaryQuery };
            field.TextChanged += (_, _) =>
            {
                if (field.Text == glossaryQuery) return;
                glossaryQuery = field.Text;
                FillGlossaryList();
            };
            search = field;
            column.Children.Add(field);
        }
        else glossaryQuery = "";
        // 排序（R126.5）：2 個以上
        if (terms.Count > 1)
            column.Children.Add(Ui.Combo([("added", L.T("加入順序")), ("recent", L.T("最近加入")), ("alpha", L.T("字母順序"))], S.GlossarySort,
                value => { S.Set(AppSettings.GlossarySortKey, value); Rebuild(); }, L.T("排序")));
        glossaryList = Ui.Column(6);
        column.Children.Add(glossaryList);
        FillGlossaryList();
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
        var merged = CompanyGlossary.Merge(terms.Select(t => t.Term), company);
        var prompt = WhisperRules.Prompt(merged, S.DefaultMeetingLanguage);
        var fitting = WhisperRules.FittingTermCount(merged, S.DefaultMeetingLanguage);
        // 放不下時說明轉錄會先放跟那場會議有關的詞（R124.4、M§98.4）
        if (fitting < merged.Count)
        {
            column.Children.Add(Ui.Text(L.F("共 %lld 個詞，轉錄一次只放得下約 %lld 個，會先放跟那場會議有關的詞。", merged.Count, fitting), 12, color: Ui.Secondary));
            column.Children.Add(Ui.Text(L.F("沒有相關的詞時的轉錄提示：%@", prompt), 12, color: Ui.Tertiary, select: true));
        }
        else column.Children.Add(Ui.Text(L.F("目前的轉錄提示：%@", prompt), 12, color: Ui.Tertiary, select: true));
        return column;
    }

    /// <summary>目前列出來的詞（搜尋時只有搜到的，不分大小寫）</summary>
    List<GlossaryTerm> ShownTerms()
    {
        var q = glossaryQuery.Trim();
        return q.Length == 0 ? glossaryTerms : glossaryTerms.Where(t => t.Term.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>勾選裡還在詞彙表的（勾了之後被單獨刪掉的不算，同 Mac）</summary>
    List<long> CheckedTerms() => glossaryTerms.Where(t => t.Id is long id && glossaryChecked.Contains(id)).Select(t => t.Id!.Value).ToList();

    /// <summary>
    /// 詞彙的列表（R94.3）：上面一列「全選」（搜尋時「全選搜到的 N 個」；都勾了變「取消勾選」）和「刪除勾選的 N 個…」，
    /// 每個詞前面是勾選框、右邊是修改、刪除這一個（灰色圖示，R128.6）
    /// </summary>
    void FillGlossaryList()
    {
        if (glossaryList is null) return;
        glossaryList.Children.Clear();
        glossaryBoxes.Clear();
        glossarySelect = null;
        glossaryDelete = null;
        glossaryGroupMenu = null;
        glossaryUngroup = null;
        var shown = ShownTerms();
        if (shown.Count > 0)
        {
            glossarySelect = Ui.PlainLink(new HyperlinkButton { Padding = new Thickness(0) });
            glossarySelect.Click += (_, _) =>
            {
                var ids = ShownTerms().Select(t => t.Id!.Value).ToList();
                SetGlossaryChecks(ids, !ids.All(glossaryChecked.Contains));
            };
            glossaryDelete = Ui.Button("", () => _ = ConfirmDeleteTerms());
            // 勾了之後「加到群組」（R126.3）、看著某一組時「從「X」移出」
            var groupFlyout = new MenuFlyout();
            groupFlyout.Opening += (_, _) => FillGroupMenu(groupFlyout.Items, CheckedTerms());
            glossaryGroupMenu = new DropDownButton { Content = L.T("加到群組"), Flyout = groupFlyout };
            glossaryUngroup = GlossaryGroupId is long gid && GroupName(gid) is { } gname
                ? Ui.Link(L.F("從「%@」移出", gname), () => { host.Controller.SetGroup(gid, CheckedTerms(), false); Rebuild(); }) : null;
            var actions = Ui.Row(10, glossaryGroupMenu);
            if (glossaryUngroup is not null) actions.Children.Add(glossaryUngroup);
            actions.Children.Add(glossaryDelete);
            glossaryList.Children.Add(Ui.Bar(glossarySelect, null, actions));
            UpdateGlossaryBar();
        }
        foreach (var term in shown)
        {
            var id = term.Id!.Value;
            // 就地改一個詞（R100）：Enter 儲存、Esc 取消；改成已經有的詞時合併
            if (editingTerm == id)
            {
                var edit = new TextBox { Text = term.Term, MinWidth = 200 };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(edit, L.T("詞彙"));
                void Save()
                {
                    editingTerm = null;
                    if (edit.Text.Trim().Length > 0 && edit.Text.Trim() != term.Term) host.Controller.RenameTerm(id, edit.Text);
                    Rebuild();
                }
                void Cancel() { editingTerm = null; FillGlossaryList(); }
                edit.KeyDown += (_, e) =>
                {
                    if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Save(); }
                    else if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Cancel(); }
                };
                edit.Loaded += (_, _) => { edit.Focus(FocusState.Programmatic); edit.SelectAll(); };
                glossaryList.Children.Add(Ui.Bar(null, edit, Ui.Row(8, Ui.Link(L.T("取消"), Cancel), Ui.Link(L.T("儲存"), Save))));
                continue;
            }
            var label = Ui.Text(term.Term, 14, wrap: false);
            ToolTipService.SetToolTip(label, L.T("雙擊可以修改"));
            // 在哪些群組（R126.3）
            var content = Ui.Row(6, label);
            foreach (var gid in GroupsOf(term))
                if (GroupName(gid) is { } gname)
                    content.Children.Add(new Border
                    {
                        Background = Ui.Subtle, CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 0, 6, 1), VerticalAlignment = VerticalAlignment.Center,
                        Child = Ui.Text(gname, 11, color: Ui.Secondary, wrap: false),
                    });
            var box = new CheckBox { Content = content, IsChecked = glossaryChecked.Contains(id) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, term.Term);
            box.Checked += (_, _) => CheckTerm(id, true);
            box.Unchecked += (_, _) => CheckTerm(id, false);
            glossaryBoxes[id] = box;
            void StartEditing() { editingTerm = id; FillGlossaryList(); }
            // 雙擊詞改字（兩下點擊各切換一次勾選，剛好切回原本的）。CheckBox 自己處理指標、不會發 DoubleTapped
            // （掛在字上、掛在 CheckBox 加 handledEventsToo 都收不到，2026-11-16 虛擬機上按兩下沒反應），
            // 改成自己看兩次按下的間隔；第二次放開、勾選切回去之後才進入修改
            long lastPress = 0;
            var secondPress = false;
            box.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) =>
            {
                var now = Environment.TickCount64;
                secondPress = now - lastPress <= 500;
                lastPress = secondPress ? 0 : now;
            }), true);
            box.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) =>
            {
                if (!secondPress) return;
                secondPress = false;
                root.DispatcherQueue.TryEnqueue(StartEditing);
            }), true);
            // 鉛筆、垃圾桶灰色（R128.6，同 Mac）
            var row = Ui.Bar(null, box, Ui.Row(2,
                Ui.QuietIcon("", L.F("修改「%@」", term.Term), L.F("修改「%@」", term.Term), StartEditing, 14),
                Ui.QuietIcon("", L.F("刪除「%@」", term.Term), L.F("刪除「%@」", term.Term), () => { host.Controller.DeleteTerm(id); Rebuild(); }, 14)));
            // 右鍵（R100）：重新命名…、加到群組、移出、刪除
            var menu = new MenuFlyout();
            menu.Items.Add(Ui.Item(L.T("重新命名…"), StartEditing, icon: Symbol.Edit));
            var groups = new MenuFlyoutSubItem { Text = L.T("加到群組") };
            FillGroupMenu(groups.Items, [id]);
            menu.Items.Add(groups);
            if (GlossaryGroupId is long current && GroupName(current) is { } currentName)
                menu.Items.Add(Ui.Item(L.F("從「%@」移出", currentName), () => { host.Controller.SetGroup(current, [id], false); Rebuild(); }));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Ui.DangerItem(L.T("刪除"), () => { host.Controller.DeleteTerm(id); Rebuild(); }));
            row.ContextFlyout = menu;
            row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);   // 整列的空白處也能右鍵
            glossaryList.Children.Add(row);
        }
        if (shown.Count == 0 && glossaryAll.Count > 0)
            glossaryList.Children.Add(Ui.Text(glossaryQuery.Trim().Length == 0 ? L.T("這一組還沒有詞彙") : L.F("沒有含「%@」的詞彙", glossaryQuery.Trim()), 13, color: Ui.Secondary));
    }

    /// <summary>勾選改了：只換上面那一列的字（勾選框留著，焦點不會跑掉）</summary>
    void UpdateGlossaryBar()
    {
        if (glossarySelect is null || glossaryDelete is null) return;
        var ids = ShownTerms().Select(t => t.Id!.Value).ToList();
        glossarySelect.Content = ids.All(glossaryChecked.Contains) ? L.T("取消勾選")
            : glossaryQuery.Trim().Length == 0 ? L.T("全選") : L.F("全選搜到的 %lld 個", (long)ids.Count);
        var count = CheckedTerms().Count;
        glossaryDelete.Content = L.F("刪除勾選的 %lld 個…", (long)count);
        glossaryDelete.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (glossaryGroupMenu is not null) glossaryGroupMenu.Visibility = glossaryDelete.Visibility;
        if (glossaryUngroup is not null) glossaryUngroup.Visibility = glossaryDelete.Visibility;
    }

    void CheckTerm(long id, bool on)
    {
        if (settingGlossaryChecks) return;
        if (on) glossaryChecked.Add(id); else glossaryChecked.Remove(id);
        UpdateGlossaryBar();
    }

    /// <summary>「全選」「取消勾選」：列出來的那幾個一起勾或取消</summary>
    void SetGlossaryChecks(List<long> ids, bool on)
    {
        if (on) glossaryChecked.UnionWith(ids); else glossaryChecked.ExceptWith(ids);
        settingGlossaryChecks = true;
        foreach (var id in ids) if (glossaryBoxes.TryGetValue(id, out var box)) box.IsChecked = on;
        settingGlossaryChecks = false;
        UpdateGlossaryBar();
    }

    /// <summary>Delete 鍵（R129.4）：有勾選時同「刪除勾選的 N 個…」；回傳有沒有處理</summary>
    public bool DeleteChecked()
    {
        if (CheckedTerms().Count == 0) return false;
        _ = ConfirmDeleteTerms();
        return true;
    }

    // MARK: 詞彙表的群組（R126、M§100.3、design-windows §11.59）

    /// <summary>「全部」「未分類」、每個群組、「新增群組…」；選到群組時下一行是改名、刪除</summary>
    void AddGroupBar(StackPanel column)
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
            var menu = new MenuFlyout();
            menu.Items.Add(Ui.Item(L.T("重新命名…"), () => _ = GroupNameDialog(group.Id, []), icon: Symbol.Edit));
            menu.Items.Add(Ui.DangerItem(L.T("刪除群組…"), () => _ = ConfirmDeleteGroup(group.Id)));
            chip.ContextFlyout = menu;
            bar.Children.Add(chip);
        }
        bar.Children.Add(Ui.Link(L.T("新增群組…"), () => _ = GroupNameDialog(null, [])));
        column.Children.Add(bar);
        if (GlossaryGroupId is long id && GroupName(id) is { } name)
            column.Children.Add(Ui.Row(14, Ui.Text(L.F("%@・%lld 個詞", name, (long)GlossaryCount(id)), 13, color: Ui.Secondary),
                Ui.Link(L.T("重新命名…"), () => _ = GroupNameDialog(id, [])), Ui.Link(L.T("刪除群組…"), () => _ = ConfirmDeleteGroup(id))));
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

    /// <summary>「刪除勾選的 N 個…」：確認（沒辦法還原）</summary>
    async Task ConfirmDeleteTerms()
    {
        var ids = CheckedTerms();
        if (ids.Count == 0 || dialogOpen) return;
        dialogOpen = true;
        bool ok;
        try { ok = await Dialogs.Confirm(window, L.F("刪除勾選的 %lld 個詞彙？", (long)ids.Count), "", L.T("刪除"), destructive: true); }
        finally { dialogOpen = false; }
        if (!ok) return;
        host.Controller.DeleteTerms(ids);
        glossaryChecked.Clear();
        Rebuild();
    }
}
