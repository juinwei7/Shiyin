using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// 共用資料夾的視窗（R151.1、R151.2、M§126.2、design-windows §11.75，同 Mac 的 SharedFolderSheet；照 Sheet 的樣子）：
/// 一般的資料夾是「共用」（選同事、第一次的說明；雲端紀錄沒打開時先說明、接打開的流程再回來）；我建立的看得到成員、加人、移除、在網頁上看、「停止共用…」；
/// 我加入的看得到成員、「離開…」。同時只能開一個 ContentDialog：停止共用、離開的確認、打開雲端紀錄都在這個視窗關掉之後才開
/// </summary>
public sealed class SharedFolderDialog
{
    /// <summary>開著的共用視窗（DEBUG 的 sharedfolder state）</summary>
    public static SharedFolderDialog? Current { get; private set; }

    readonly MainWindow window;
    readonly AppHost host;
    readonly long folderId;
    readonly SheetDialog sheet;
    readonly StackPanel body = new() { Spacing = 18 };
    readonly ColleagueEmailsField field;
    bool busy;
    string? problem;
    Button? primary;
    /// <summary>共用了之後的「完成」：一直是同一顆（打開時焦點給它，重畫不會掉）</summary>
    readonly Button done;
    /// <summary>關掉之後接著做的事</summary>
    enum After { None, Stop, Leave, EnableCloud }
    After after;

    public long FolderId => folderId;
    /// <summary>DEBUG 的 state：視窗裡寫出來的錯誤</summary>
    public string? Problem => problem;

    Folder? Folder => host.Db.FolderById(folderId);
    int Sharing => Folder?.Shared ?? 0;
    SharedFolders.Remote? Info => host.Controller.SharedFolderInfo(folderId);
    bool CloudOn => host.Cloud.Enabled;

    SharedFolderDialog(MainWindow window, long folderId)
    {
        this.window = window;
        host = window.Host;
        this.folderId = folderId;
        sheet = new SheetDialog(window, Title(host, folderId), 460, 18);
        field = new ColleagueEmailsField(host, () => Sharing == 0
            ? [host.Enterprise.Account?.Email ?? ""]
            : [Info?.Owner.Email ?? "", .. Info?.Members.Select(m => m.Email) ?? []]);
        field.Changed += UpdateButtons;
        done = Sheet.Pill(L.T("完成"), Sheet.Kind.Primary, click: () => sheet.Close());
        sheet.Form.Children.Add(body);
        // Enter：輸入框裡有字時變成一顆；空著時是主要按鈕（共用、加入、完成），同 Mac
        sheet.Submit = Submit;
        sheet.SelectOnFocus = false;
    }

    static string Title(AppHost host, long folderId)
    {
        var name = host.Db.FolderName(folderId);
        return host.Controller.FolderSharing(folderId) == 0 ? L.F("共用「%@」", name) : L.F("「%@」的共用設定", name);
    }

    /// <summary>打開這個資料夾的共用視窗（「共用…」「共用設定…」）；已經開著時不理</summary>
    public static async Task Show(MainWindow window, long folderId)
    {
        var host = window.Host;
        if (window.XamlRoot is null || Current is not null || host.Db.FolderById(folderId) is not { } folder) return;
        // 子資料夾、有子資料夾的不能共用（R153.7）：選單停用了，這裡是控制通道
        if (folder.Shared == 0 && !host.Controller.CanShareFolder(folderId))
        {
            window.ShowNotice(AppController.SubfolderShareHelp);
            return;
        }
        var dialog = new SharedFolderDialog(window, folderId);
        Current = dialog;
        dialog.Rebuild();
        // 打開時的焦點（ContentDialog 自己會給第一個能 Tab 的元件：成員的 ✕，Enter 就把人移除了）：
        // 要打字的給輸入框（共用、加人），成員給「完成」；兩個都不會因為重畫換掉
        if (dialog.Sharing == 0 && dialog.CloudOn || dialog.Sharing == 1) dialog.sheet.Focus = dialog.field.Box;
        else if (dialog.Sharing == 2) dialog.sheet.Focus = dialog.done;
        _ = dialog.Refresh();
        try { await dialog.sheet.Show(); }
        finally { if (Current == dialog) Current = null; }
        switch (dialog.after)
        {
            case After.Stop: await ConfirmStop(window, folderId); break;
            case After.Leave: await ConfirmLeave(window, folderId); break;
            // R144.1 的打開流程，打開後回到這裡
            case After.EnableCloud:
                if (await CloudRecordsUi.Enable(window, host)) await Show(window, folderId);
                break;
        }
    }

    public void Close() => sheet.Close();

    // MARK: 說明（R151.1、R151.6）

    static string Explanation => L.T("這個資料夾的會議（含錄音）會讓選的同事看得到；他們也可以把自己的會議放進來。誰放的會議只有他自己能改、移出。");
    static string Difference => L.T("跟「分享」不同：分享是給一場、對方匯入成自己的一份；共用資料夾是同一份，放的人改了大家看到新的。");
    string NeedsCloud => L.F("共用資料夾建在雲端紀錄上：要先打開雲端紀錄，資料夾裡的會議才會存到 %@，讓選的同事看得到。", host.Enterprise.Host);

    string SettingsSubtitle
    {
        get
        {
            if (Sharing == 1) return L.T("你建立的共用資料夾。成員看得到放進來的會議（含錄音），誰放的只有他自己能改、移出。");
            var owner = Info?.Owner.Display ?? "";
            return owner.Length == 0 ? L.T("你加入的共用資料夾。你放進來的會議成員都看得到，只有你能改、移出。")
                : L.F("%@ 建立的共用資料夾。你放進來的會議成員都看得到，只有你能改、移出。", owner);
        }
    }

    // MARK: 畫面

    void Rebuild()
    {
        // 重建時輸入框會先拿下來再放回去：打字中的焦點留在欄位裡
        var typing = field.Box.FocusState != FocusState.Unfocused;
        // 一直留著的輸入框、「完成」：還掛在上一次的欄位裡，清掉之前先拿下來（同一個元件不能有兩個上層，再放進去會丟例外）
        Detach(body, field.Root);
        Detach(body, done);
        body.Children.Clear();
        addButton = null;
        var name = Folder?.Name ?? "";
        if (Sharing == 0)
        {
            body.Children.Add(Sheet.Header(L.F("共用「%@」", name), sheet.Cancel, Sheet.Subtitle(CloudOn ? Explanation : NeedsCloud)));
            if (CloudOn)
            {
                body.Children.Add(Ui.Column(8, Sheet.Label(L.T("成員")), field.Root));
                body.Children.Add(Ui.Text(Difference, 13, color: Ui.Secondary));
            }
        }
        else
        {
            body.Children.Add(Sheet.Header(L.F("「%@」的共用設定", name), sheet.Cancel, Sheet.Subtitle(SettingsSubtitle)));
            body.Children.Add(Members());
            if (Sharing == 1)
            {
                var add = Sheet.Pill(L.T("加入"), click: Add);
                add.VerticalAlignment = VerticalAlignment.Top;
                addButton = add;
                body.Children.Add(Ui.Column(8, Sheet.Label(L.T("加人")), Ui.Bar(null, field.Root, add, 8)));
            }
            if (OthersLine() is { } others) body.Children.Add(others);
        }
        if (problem is { } message)
        {
            var text = Ui.Text(message, 13, color: Ui.Danger, select: true);
            AutomationProperties.SetLiveSetting(text, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
            body.Children.Add(text);
        }
        body.Children.Add(Footer());
        UpdateButtons();
        if (typing) field.Box.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(() =>
        {
            if (field.Box.XamlRoot is not null) field.Box.Focus(FocusState.Programmatic);
        }));
    }

    Button? addButton;

    FrameworkElement Members()
    {
        if (Info is not { } info)
        {
            var ring = new ProgressRing { IsActive = true, Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Center };
            return Ui.Column(8, Sheet.Label(L.T("成員")), ring);
        }
        var self = host.Enterprise.Account?.Email ?? "";
        var rows = Ui.Column(0, MemberRow(info.Owner, L.T("建立的人"), removable: false));
        foreach (var person in info.Members)
        {
            rows.Children.Add(new Border { Height = 1, Background = Ui.Divider, Opacity = 0.5 });
            rows.Children.Add(MemberRow(person, string.Equals(person.Email, self, StringComparison.OrdinalIgnoreCase) ? L.T("你") : null, removable: Sharing == 1));
        }
        var box = new Border
        {
            Child = rows, Padding = new Thickness(12, 4, 12, 4), CornerRadius = new CornerRadius(10),
            Background = Ui.HighContrast ? null : SidebarLook.Gray(0.04), BorderBrush = Ui.HighContrast ? Ui.Divider : SidebarLook.Gray(0.12),
            BorderThickness = new Thickness(1),
        };
        return Ui.Column(8, Sheet.Label(L.F("成員（%lld 人）", info.Members.Count + 1)), box);
    }

    FrameworkElement MemberRow(EnterpriseShares.Person person, string? note, bool removable)
    {
        var name = Ui.Column(1, Ui.Text(person.Display, 14, wrap: false),
            person.Name is { Length: > 0 } ? Ui.Text(person.Email, 12, color: Ui.Secondary, wrap: false) : null);
        name.VerticalAlignment = VerticalAlignment.Center;
        var right = Ui.Row(8);
        if (note is not null)
        {
            var text = Ui.Text(note, 13, color: Ui.Secondary, wrap: false);
            text.VerticalAlignment = VerticalAlignment.Center;
            right.Children.Add(text);
        }
        if (removable)
        {
            // 每個人右邊的 ✕：不用確認，可以再加回來（M§126.2）
            var remove = SidebarLook.HeaderIcon(new Button(), "");
            remove.Padding = new Thickness(2);
            remove.IsEnabled = !busy;
            remove.VerticalAlignment = VerticalAlignment.Center;
            ToolTipService.SetToolTip(remove, L.F("移除 %@", person.Display));
            AutomationProperties.SetName(remove, L.F("移除 %@", person.Display));
            remove.Click += (_, _) => Remove(person.Email);
            right.Children.Add(remove);
        }
        var row = Ui.Bar(name, null, right);
        row.Padding = new Thickness(0, 7, 0, 7);
        return row;
    }

    /// <summary>「你放了 3 場、同事放了 12 場・在網頁上看」（同側欄那一行：灰字底線，不用強調色）</summary>
    FrameworkElement? OthersLine()
    {
        if (Info is not { } info) return null;
        var text = Ui.Text(L.F("你放了 %lld 場、同事放了 %lld 場", info.Mine, info.Others), 13, color: Ui.Secondary, wrap: false);
        text.VerticalAlignment = VerticalAlignment.Center;
        var line = Ui.Row(6, text);
        if (host.Controller.SharedFolderWebUrl(folderId) is { } web)
        {
            var dot = Ui.Text("・", 13, color: Ui.Tertiary, wrap: false);  // l10n-skip
            dot.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(dot);
            line.Children.Add(WebLink(web, 13));
        }
        return line;
    }

    /// <summary>「在網頁上看」：灰字底線（側欄、共用的視窗同一個樣子），用預設瀏覽器打開</summary>
    public static HyperlinkButton WebLink(Uri web, double size)
    {
        var label = new TextBlock { FontSize = size, TextDecorations = Windows.UI.Text.TextDecorations.Underline };
        label.Inlines.Add(new Run { Text = L.T("在網頁上看") });
        var link = Ui.PlainLink(new HyperlinkButton { Content = label, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center }, Ui.Secondary);
        AutomationProperties.SetName(link, L.T("在網頁上看"));
        ToolTipService.SetToolTip(link, web.ToString());
        link.Click += (_, _) => _ = Windows.System.Launcher.LaunchUriAsync(web);
        return link;
    }

    FrameworkElement Footer()
    {
        Button? left = null;
        if (Sharing == 1) left = Sheet.DangerText(Sheet.Pill(L.T("停止共用…"), click: () => CloseThen(After.Stop)));
        else if (Sharing == 2) left = Sheet.DangerText(Sheet.Pill(L.T("離開…"), click: () => CloseThen(After.Leave)));
        FrameworkElement? leftSide = left;
        if (busy) leftSide = Ui.Row(10, left, new ProgressRing { IsActive = true, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
        if (Sharing == 0)
        {
            primary = CloudOn ? Sheet.Pill(L.T("共用"), Sheet.Kind.Primary, click: Share)
                : Sheet.Pill(L.T("打開雲端紀錄…"), Sheet.Kind.Primary, click: () => CloseThen(After.EnableCloud));
            return Sheet.Buttons(leftSide, Sheet.Pill(L.T("取消"), click: sheet.Close), primary);
        }
        primary = done;
        return Sheet.Buttons(leftSide, done);
    }

    /// <summary>
    /// 從 root 往下找到 element、從那一層拿下來。不用 element.Parent 往上找：上一層已經離開畫面（先清掉了、視窗關了）時
    /// WinUI 的 Parent 是 null，拿不下來，放回去就丟 0x800F1000（2026-12-05 虛擬機：按「共用」後只剩標題、共用設定沒有按鈕）
    /// </summary>
    static bool Detach(UIElement root, UIElement element)
    {
        switch (root)
        {
            case Panel panel:
                return panel.Children.Remove(element) || panel.Children.Any(child => Detach(child, element));
            case Border border:
                if (border.Child == element) { border.Child = null; return true; }
                return border.Child is { } child && Detach(child, element);
            case ContentControl control:
                if (control.Content == element) { control.Content = null; return true; }
                return control.Content is UIElement content && Detach(content, element);
            default: return false;
        }
    }

    void UpdateButtons()
    {
        var ready = field.Emails.Count > 0 || field.Box.Text.Contains('@');
        if (Sharing == 0 && CloudOn && primary is not null) primary.IsEnabled = ready && !busy;
        if (addButton is not null) addButton.IsEnabled = ready && !busy;
    }

    void CloseThen(After next)
    {
        after = next;
        sheet.Close();
    }

    void Submit()
    {
        if (field.HasDraft)
        {
            field.AddDraft();
            return;
        }
        switch (Sharing)
        {
            case 0 when CloudOn: Share(); break;
            case 0: CloseThen(After.EnableCloud); break;
            case 1 when field.Emails.Count > 0: Add(); break;
            default: sheet.Close(); break;
        }
    }

    // MARK: 動作

    /// <summary>打開時重拿一次成員、場數（別人剛加、剛放的）</summary>
    async Task Refresh()
    {
        try
        {
            if (Sharing == 0 || Folder?.CloudId is not { } cloudId || await new SharedFolders(host.Enterprise).List() is not { } list) return;
            foreach (var remote in list.Where(r => r.Id == cloudId)) host.Cloud.RememberShared(remote.Id, remote);
            if (Current == this) Rebuild();
        }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException)
        {
            Log.Error($"shared folder refresh failed: {e.GetType().Name}");
        }
    }

    void Share()
    {
        field.TakeDraft();
        if (field.Emails.Count == 0 || busy) return;
        Run(async () =>
        {
            await host.Controller.ShareFolder(folderId, [.. field.Emails]);
            sheet.Close();
        });
    }

    void Add()
    {
        field.TakeDraft();
        if (field.Emails.Count == 0 || busy) return;
        Run(async () =>
        {
            await host.Controller.AddSharedFolderMembers(folderId, [.. field.Emails]);
            field.Clear();
        });
    }

    void Remove(string email) => Run(() => host.Controller.RemoveSharedFolderMember(folderId, email));

    /// <summary>
    /// 送到伺服器：不在員工名單的信箱放回輸入框、寫出伺服器的訊息（伺服器整筆退回，其他人留成一顆，改好再按一次）；
    /// 其他錯誤寫出伺服器的訊息（not_owner 這類不會登出）
    /// </summary>
    async void Run(Func<Task> work)
    {
        // async void：沒接到的例外會直接結束 app
        busy = true;
        problem = null;
        Rebuild();
        try { await work(); }
        catch (SharedFolders.UnknownMembersException e)
        {
            field.Reject(e.Emails);
            problem = e.Message;
        }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException) { problem = e.Message; }
        catch (Exception e)
        {
            Log.Error($"shared folder action failed: {e.GetType().Name}");
            problem = e.Message;
        }
        finally
        {
            busy = false;
            if (Current == this) Rebuild();
        }
    }

    // MARK: 確認（同時只開一個 ContentDialog：共用的視窗關掉之後才開）

    /// <summary>停止共用（建立的人）：成員看不到了，大家自己的會議留在自己的拾音裡</summary>
    public static async Task ConfirmStop(MainWindow window, long folderId)
    {
        var host = window.Host;
        if (!await Dialogs.Confirm(window, L.F("停止共用「%@」？", host.Db.FolderName(folderId)),
                L.T("成員看不到這個資料夾了，大家自己的會議留在自己的拾音裡。資料夾和你的會議留在這台電腦。"), L.T("停止共用"), destructive: true)) return;
        await host.Controller.StopSharingFolder(folderId);
    }

    /// <summary>離開（成員）：看不到同事放的了，自己放的留在這台電腦的同名資料夾</summary>
    public static async Task ConfirmLeave(MainWindow window, long folderId)
    {
        var host = window.Host;
        var owner = host.Controller.SharedFolderInfo(folderId)?.Owner.Display ?? "";
        if (!await Dialogs.Confirm(window, L.F("離開「%@」？", host.Db.FolderName(folderId)),
                owner.Length == 0 ? L.T("你看不到同事放的會議了；你放的會議留在這台電腦的同名資料夾，同事看不到。")
                    : L.F("你看不到同事放的會議了；你放的會議留在這台電腦的同名資料夾，同事看不到。要再加入請 %@ 加你。", owner),
                L.T("離開"), destructive: true)) return;
        await host.Controller.LeaveSharedFolder(folderId);
    }

    /// <summary>
    /// 移進共用資料夾、同事還看不到時（M§126.2）：雲端紀錄沒打開、這幾場不同步。「打開雲端紀錄…」「存到雲端並移過去」是移過去再接著存；
    /// 「照樣移過去」只在這台（同事看不到）
    /// </summary>
    public static async Task MovePrompt(MainWindow window, IReadOnlyList<long> ids, long folderId)
    {
        var host = window.Host;
        if (window.XamlRoot is null) return;
        var cloudOn = host.Cloud.Enabled;
        var only = ids.Count > 1 ? L.T("只移過去的話，這幾場只在這台電腦，同事看不到。") : L.T("只移過去的話，這場只在這台電腦，同事看不到。");
        var reason = !cloudOn ? L.T("要打開雲端紀錄（這場也要同步）同事才看得到。")
            : ids.Count > 1 ? L.T("有幾場不同步，要存到雲端同事才看得到。") : L.T("這場不同步，要存到雲端同事才看得到。");
        var heading = L.F("移到共用資料夾「%@」？", host.Db.FolderName(folderId));
        var sheet = new SheetDialog(window, heading, Sheet.WideWidth, 22);
        var choice = 0;   // 1 照樣移過去、2 存到雲端（打開雲端紀錄）並移過去
        var primary = Sheet.Pill(cloudOn ? L.T("存到雲端並移過去") : L.T("打開雲端紀錄…"), Sheet.Kind.Primary, click: () => { choice = 2; sheet.Close(); });
        sheet.Form.Children.Add(Sheet.Header(heading, sheet.Cancel, Sheet.Subtitle(reason + MeetingLanguages.Ui("", " ") + only)));
        sheet.Form.Children.Add(Sheet.Buttons(null, Sheet.Pill(L.T("取消"), click: sheet.Close),
            Sheet.Pill(L.T("照樣移過去"), click: () => { choice = 1; sheet.Close(); }), primary));
        sheet.Submit = () => { choice = 2; sheet.Close(); };
        sheet.Primary = primary;
        sheet.Focus = primary;
        MovePromptOpen = (ids, folderId);
        try { await sheet.Show(); }
        finally { MovePromptOpen = null; }
        if (choice == 0) return;
        host.Controller.MoveToFolder(ids, folderId, checkShared: false);
        if (choice == 1) return;
        // 雲端紀錄打開了：這幾場存上去；沒打開：走 R144.1 的打開流程，打開了再存
        if (!cloudOn && !await CloudRecordsUi.Enable(window, host)) return;
        foreach (var id in ids) host.Cloud.Add(id);
    }

    /// <summary>DEBUG 的 state：開著的「移到共用資料夾」說明</summary>
    public static (IReadOnlyList<long> Ids, long Folder)? MovePromptOpen { get; private set; }
}

/// <summary>
/// 選同事（共用資料夾、分享，M§126.2，同 Mac 的 ColleagueEmailsField）：打名字或信箱，從公司的員工名單補完（同分享，R125.2），
/// Enter 或逗號變成一顆（顆粒上是名字），可以刪；只打名字、名單裡剛好一個人時用那個人；不像信箱的留在輸入框
/// </summary>
public sealed class ColleagueEmailsField
{
    readonly AppHost host;
    readonly Func<IEnumerable<string>> exclude;
    readonly Dictionary<string, string> names = [];
    readonly FlowPanel chips = new() { Spacing = 6, LineSpacing = 6 };
    readonly StackPanel suggestionList = new() { Spacing = 2 };
    readonly Border suggestions;
    List<EnterpriseShares.Person> suggested = [];
    int lookupVersion;

    public List<string> Emails { get; } = [];
    public TextBox Box { get; }
    public StackPanel Root { get; }
    /// <summary>名單、輸入框的字變了（按鈕能不能按）</summary>
    public event Action? Changed;
    public bool HasDraft => Box.Text.Trim().Length > 0;

    public ColleagueEmailsField(AppHost host, Func<IEnumerable<string>> exclude)
    {
        this.host = host;
        this.exclude = exclude;
        Box = Sheet.TextField("", L.T("同事的名字或信箱"));
        AutomationProperties.SetName(Box, L.T("同事的名字或信箱"));
        Box.TextChanged += (_, _) => Ui.Guard(DraftChanged);
        suggestions = new Border
        {
            Child = suggestionList, Padding = new Thickness(8), CornerRadius = new CornerRadius(8),
            Background = SidebarLook.Gray(0.04), Visibility = Visibility.Collapsed,
        };
        chips.Visibility = Visibility.Collapsed;
        Root = Ui.Column(8, chips, Box, suggestions);
    }

    void DraftChanged()
    {
        var text = Box.Text;
        if (text.Contains(',') || text.Contains('，')) { AddDraft(); return; }   // l10n-skip
        Lookup(text);
        Changed?.Invoke();
    }

    /// <summary>輸入框的字變成一顆：只打了一個名字、員工名單裡剛好一個人時用那個人；像信箱的都加，不像的留在輸入框</summary>
    public void AddDraft()
    {
        var text = Box.Text.Trim();
        if (!text.Contains('@') && suggested.Count == 1)
        {
            Add(suggested[0].Email, suggested[0].Name);
            Box.Text = "";
        }
        else TakeDraft();
        if (Box.Text.Length == 0) ShowSuggestions([]);
        RebuildChips();
        Changed?.Invoke();
    }

    /// <summary>直接按「共用」「加入」時：輸入框裡打好、還沒變成一顆的信箱也算</summary>
    public void TakeDraft()
    {
        Box.Text = ShareRecipients.Take(Box.Text, Emails);
        RebuildChips();
    }

    /// <summary>直接放進名單（伺服器沒收下的放回來、DEBUG 的控制通道）</summary>
    public void AddEmails(IEnumerable<string> list)
    {
        foreach (var email in list) Add(email, null);
        RebuildChips();
        Changed?.Invoke();
    }

    void Add(string email, string? name)
    {
        var trimmed = email.Trim().ToLowerInvariant();
        if (!trimmed.Contains('@') || Emails.Contains(trimmed)) return;
        Emails.Add(trimmed);
        if (name is { Length: > 0 }) names[trimmed] = name;
    }

    /// <summary>不在員工名單的信箱（unknown_member，伺服器整筆退回）：放回輸入框讓使用者改，其他人留成一顆（同 Mac）</summary>
    public void Reject(IReadOnlyList<string> unknown)
    {
        var rejected = Emails.Where(e => unknown.Any(u => string.Equals(u, e, StringComparison.OrdinalIgnoreCase))).ToList();
        Emails.RemoveAll(rejected.Contains);
        Box.Text = string.Join(" ", rejected.Append(Box.Text.Trim()).Where(t => t.Length > 0));
        RebuildChips();
        Changed?.Invoke();
    }

    public void Clear()
    {
        Emails.Clear();
        Box.Text = "";
        RebuildChips();
        Changed?.Invoke();
    }

    void RebuildChips()
    {
        chips.Children.Clear();
        chips.Visibility = Emails.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var email in Emails.ToList())
        {
            var remove = SidebarLook.HeaderIcon(new Button(), "");
            remove.Padding = new Thickness(2);
            ToolTipService.SetToolTip(remove, L.F("移除 %@", email));
            AutomationProperties.SetName(remove, L.F("移除 %@", email));
            remove.Click += (_, _) =>
            {
                Emails.Remove(email);
                RebuildChips();
                Changed?.Invoke();
            };
            var label = Ui.Text(names.GetValueOrDefault(email) ?? email, 13, wrap: false);
            ToolTipService.SetToolTip(label, email);
            var chip = new Border
            {
                Child = Ui.Row(4, label, remove), CornerRadius = new CornerRadius(12), Padding = new Thickness(8, 2, 4, 2),
                Background = SidebarLook.Gray(0.08),
            };
            foreach (var child in ((StackPanel)chip.Child).Children.OfType<FrameworkElement>()) child.VerticalAlignment = VerticalAlignment.Center;
            chips.Children.Add(chip);
        }
    }

    /// <summary>員工名單補完（打字停 0.25 秒才問；字改了就不用舊的結果）</summary>
    async void Lookup(string text)
    {
        // async void：沒接到的例外會直接結束 app。補完只是輔助，出錯就當成沒有結果
        try
        {
            var query = text.Trim();
            var version = ++lookupVersion;
            if (query.Length == 0)
            {
                ShowSuggestions([]);
                return;
            }
            await Task.Delay(250);
            if (version != lookupVersion) return;
            List<EnterpriseShares.Person> people;
            try { people = await new EnterpriseShares(host.Enterprise).People(query); }
            catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException) { people = []; }
            if (version != lookupVersion) return;
            var skip = Emails.Concat(exclude()).Select(e => e.ToLowerInvariant()).ToHashSet();
            ShowSuggestions(people.Where(p => !skip.Contains(p.Email.ToLowerInvariant())).ToList());
        }
        catch (Exception e) { Log.Error($"colleague lookup failed: {e.GetType().Name}"); }
    }

    void ShowSuggestions(List<EnterpriseShares.Person> people)
    {
        suggested = people;
        suggestionList.Children.Clear();
        foreach (var person in people)
        {
            var button = new HyperlinkButton
            {
                Content = Ui.Row(8, Ui.Text(person.Display, 13, wrap: false), person.Name is { Length: > 0 } ? Ui.Text(person.Email, 13, color: Ui.Secondary, wrap: false) : null),
                Padding = new Thickness(4, 2, 4, 2), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Foreground = Ui.Primary,
            };
            AutomationProperties.SetName(button, person.Display);
            button.Click += (_, _) =>
            {
                Add(person.Email, person.Name);
                Box.Text = "";
                ShowSuggestions([]);
                RebuildChips();
                Changed?.Invoke();
            };
            suggestionList.Children.Add(button);
        }
        suggestions.Visibility = people.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
