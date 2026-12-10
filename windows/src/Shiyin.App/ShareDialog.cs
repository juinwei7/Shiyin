using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Shiyin.App;

/// <summary>
/// 分享對話框（R125.2～R125.4、M§99.4、design-windows §11.58；照 Sheet 的樣子，同 Mac 的 ShareSheet）：
/// 沒有伺服器的分享時只有「用檔案分享…」；還沒分享時是名單、連結、期限、要帶的內容；分享了之後是名單的狀態、連結、期限、更新、停止。
/// 同時只能開一個 ContentDialog：第一次分享的說明、停止分享的確認在同一個對話框裡換頁
/// </summary>
public sealed class ShareDialog
{
    /// <summary>開著的分享對話框（DEBUG 的 state、控制通道）</summary>
    public static ShareDialog? Current { get; private set; }

    readonly MainWindow window;
    readonly AppHost host;
    readonly long meetingId;
    readonly SheetDialog sheet;
    readonly StackPanel body = new() { Spacing = 16 };
    readonly List<string> emails = [];
    readonly TextBox draftBox;
    readonly FlowPanel chips = new() { Spacing = 6, LineSpacing = 6 };
    readonly StackPanel suggestionList = new() { Spacing = 2 };
    readonly Border suggestions;
    readonly StackPanel recipientsInput;
    List<EnterpriseShares.Person> suggested = [];
    bool withLink;
    string access = "company";
    /// <summary>密碼連結的密碼（R137.1）：只在這個對話框，不存</summary>
    string password = "";
    /// <summary>密碼欄位在顯示字（眼睛、「產生」）：重畫對話框時照舊</summary>
    bool passwordVisible;
    /// <summary>上次畫的時候這場的分享資料、上傳進度：別的分享變了（與我分享重新整理）不用重畫，不然密碼欄位、焦點會被重設</summary>
    (EnterpriseShares.Detail? Detail, bool Busy, double? Progress) rendered;
    /// <summary>已分享的連結要換成密碼連結、改密碼時打開密碼欄位</summary>
    bool editingPassword;
    bool viewOnly;
    /// <summary>密碼還不夠長時不能按的按鈕（「分享」「建立連結」「儲存」）：打字時直接換，不重畫整個對話框（焦點會跑掉）</summary>
    readonly List<Button> needsPassword = [];
    int? days = 30;
    EnterpriseShares.Contents contents = new();
    bool loaded;
    /// <summary>「用 email 寄出」那一頁（R125.11）：沒有伺服器的分享時一直是這一頁</summary>
    bool emailPage;
    readonly HashSet<EmailAttachment> emailItems;
    /// <summary>正在做附件（關掉對話框時一起取消，做完也不開郵件程式）</summary>
    bool emailing;
    /// <summary>打開時算一次：有沒有會議紀錄、.shiyin 那一項的字（錄音的大小）</summary>
    readonly bool hasNotes;
    /// <summary>這場會議、錄音是不是只在雲端：打開時讀一次，錄音下載回來時再讀（R160.13：上傳進度每變一次就重畫，不要每次都查資料庫）</summary>
    Meeting? meeting;
    bool audioInCloud;

    void LoadMeeting()
    {
        meeting = host.Db.Meeting(meetingId);
        audioInCloud = host.Db.AudioInCloud(meetingId);
    }
    readonly string packageLabel;
    /// <summary>同一個對話框裡的確認頁：第一次分享的說明、停止分享、附件太大</summary>
    (string Title, string Message, string Action, bool Destructive, Action Run)? confirm;
    int lookupVersion;

    public long MeetingId => meetingId;
    public string Mode => confirm is { } c ? "confirm:" + c.Title : ShowsEmail ? "email" : Detail is not null ? "shared" : loaded ? "new" : "loading";
    bool ShowsEmail => host.Controller.Sharing is null || emailPage;
    public IReadOnlyList<string> Emails => emails;

    EnterpriseShares.Detail? Detail => host.Controller.ShareDetail(meetingId);

    ShareDialog(MainWindow window, long meetingId)
    {
        this.window = window;
        host = window.Host;
        this.meetingId = meetingId;
        emailItems = host.Controller.SavedEmailItems;
        LoadMeeting();
        hasNotes = !string.IsNullOrEmpty(meeting?.Notes);
        packageLabel = PackageLabel(meeting);
        var title = L.F("分享「%@」", meeting?.DisplayTitle ?? "");
        sheet = new SheetDialog(window, title, 472, 16);
        draftBox = Sheet.TextField("", L.T("同事的信箱"));
        draftBox.TextChanged += (_, _) => Ui.Guard(DraftChanged);
        suggestions = new Border { Child = suggestionList, Padding = new Thickness(8), CornerRadius = new CornerRadius(8), Background = SidebarLook.Gray(0.04), Visibility = Visibility.Collapsed };
        recipientsInput = Ui.Column(8, Sheet.Label(L.T("傳給同事")), chips, draftBox, suggestions);
        sheet.Form.Children.Add(Sheet.Header(title, sheet.Cancel, Sheet.Subtitle(Subtitle)));
        sheet.Form.Children.Add(body);
        // Enter：欄位裡有字時變成一顆；沒有字時是「分享」（還沒分享時）
        sheet.Submit = () =>
        {
            if (confirm is { } c) { c.Run(); return; }
            if (ShowsEmail) { if (!host.Controller.ShareBusy && ChosenAttachments.Count > 0) WriteEmail(); return; }
            if (draftBox.Text.Trim().Length > 0) { AddDraft(); return; }
            if (host.Controller.Sharing is not null && Detail is null && loaded && !host.Controller.ShareBusy) Share();
        };
        sheet.SelectOnFocus = false;
    }

    string Subtitle => host.Controller.Sharing is null
        ? host.Enterprise.CloudAvailable && host.Enterprise.Kind == EnterpriseKind.None ? L.T("登入拾音雲端或公司的伺服器後，也可以直接傳給同事或建立連結。")
            : L.T("登入企業伺服器、公司有開分享時，也可以直接傳給同事或建立連結。")
        : host.Enterprise.IsCloud ? L.T("透過拾音雲端分享，收到的人匯入成自己的一份。")
            : L.F("透過 %@（公司的伺服器）分享，收到的人匯入成自己的一份。", host.Enterprise.Host);

    /// <summary>伺服器沒有允許任何連結權限時不能建連結（R137.3）</summary>
    bool CanLink => host.Controller.Sharing?.AllowedAccess.Count > 0;

    /// <summary>選了「知道連結和密碼的人」而且密碼還不夠長</summary>
    bool PasswordMissing => withLink && access == "password" && !EnterpriseShares.ValidPassword(password);

    /// <summary>打開這場會議的分享對話框（已經開著時不理）；email 是直接打開「用 email 寄出」那一頁（控制通道）</summary>
    public static async Task Show(MainWindow window, long meetingId, bool email = false)
    {
        if (window.XamlRoot is null || Current is not null) return;
        var dialog = new ShareDialog(window, meetingId) { emailPage = email };
        Current = dialog;
        if (dialog.host.Controller.Sharing is { MaxDays: int max }) dialog.days = Math.Min(30, max);
        if (dialog.host.Controller.Sharing?.AllowedAccess.FirstOrDefault() is { } first) dialog.access = first;
        void Changed() => dialog.host.Post(() => { if (Current == dialog && dialog.rendered != dialog.Snapshot) dialog.Rebuild(); });
        // 錄音從雲端下載回來了（本機只留最近的錄音，R152.3）：「錄音」那一項可以選了
        void AudioArrived(long id) => dialog.host.Post(() =>
        {
            if (Current != dialog || id != dialog.meetingId) return;
            dialog.LoadMeeting();
            dialog.Rebuild();
        });
        dialog.host.Controller.SharesChanged += Changed;
        dialog.host.Controller.AudioReplaced += AudioArrived;
        dialog.Rebuild();
        _ = dialog.Load();
        try { await dialog.sheet.Show(); }
        finally
        {
            if (dialog.emailing) dialog.host.Controller.CancelShare();
            dialog.host.Controller.SharesChanged -= Changed;
            dialog.host.Controller.AudioReplaced -= AudioArrived;
            if (Current == dialog) Current = null;
        }
    }

    async Task Load()
    {
        await host.Controller.LoadShareDetail(meetingId);
        loaded = true;
        Rebuild();
        // 還沒分享：打開時游標在信箱欄位（欄位要等問完伺服器才放進來，不能交給 SheetDialog.Focus）
        if (Mode == "new") FocusDraft();
    }

    void FocusDraft() => draftBox.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(() =>
    {
        if (draftBox.XamlRoot is not null) draftBox.Focus(FocusState.Programmatic);
    }));

    /// <summary>出錯時寫在對話框裡（同時只能開一個 ContentDialog，錯誤的對話框要等這個關掉才出得來）</summary>
    public void ShowError(string message)
    {
        error = message;
        Rebuild();
    }

    string? error;

    public void Close() => sheet.Close();

    (EnterpriseShares.Detail? Detail, bool Busy, double? Progress) Snapshot => (Detail, host.Controller.ShareBusy, host.Controller.ShareProgress);

    void Rebuild()
    {
        rendered = Snapshot;
        // 重建時信箱欄位會先拿下來再放回去：打字中的焦點留在欄位裡
        var typing = draftBox.FocusState != FocusState.Unfocused;
        body.Children.Clear();
        needsPassword.Clear();
        if (error is { } message)
        {
            var text = Ui.Text(message, 13, color: Ui.Danger, select: true);
            AutomationProperties.SetLiveSetting(text, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
            body.Children.Add(text);
        }
        try { Build(); }
        finally { if (typing) FocusDraft(); }
    }

    void Build()
    {
        suggestions.Visibility = suggested.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildChips();
        if (confirm is { } c)
        {
            body.Children.Add(Ui.Column(8, Ui.Text(c.Title, 16, bold: true), Sheet.Subtitle(c.Message)));
            var action = Sheet.Pill(c.Action, c.Destructive ? Sheet.Kind.Destructive : Sheet.Kind.Primary, click: c.Run);
            sheet.Primary = action;
            body.Children.Add(Sheet.Buttons(null, Sheet.Pill(L.T("取消"), click: () => { confirm = null; Rebuild(); }), action));
            return;
        }
        var controller = host.Controller;
        if (ShowsEmail) EmailView();
        else if (Detail is { } detail) SharedView(detail);
        else if (loaded) NewShareView();
        else body.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center });
        if (controller.ShareBusy && controller.ShareProgress is double progress)
        {
            var bar = new ProgressBar { Value = progress * 100, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
            var percent = Ui.Text($"{(int)(progress * 100)}%", 12, color: Ui.Secondary, wrap: false);
            body.Children.Add(Ui.Bar(null, bar, Ui.Row(10, percent, Ui.Link(L.T("取消"), controller.CancelShare)), 10));
        }
        body.Children.Add(Footer());
        // 要密碼的按鈕（「分享」「建立連結」「儲存」）：密碼還不夠長時不能按
        if (needsPassword.Count > 0) UpdatePasswordButtons();
    }

    // MARK: 用 email 寄出（R125.11、M§99.4）

    bool Available(EmailAttachment item) => item == EmailAttachment.Shiyin || hasNotes;
    HashSet<EmailAttachment> ChosenAttachments => [.. emailItems.Where(Available)];

    void EmailView()
    {
        var column = Ui.Column(6,
            Sheet.Label(L.T("用 email 寄出")),
            Ui.Text(host.Enterprise.Named(L.T("拾音做好附件、打開你的郵件 app 的新郵件，收件人自己填、自己按寄出；不經過公司的伺服器。"),
                L.T("拾音做好附件、打開你的郵件 app 的新郵件，收件人自己填、自己按寄出；不經過拾音雲端。")), 12, color: Ui.Tertiary));
        foreach (var item in Enum.GetValues<EmailAttachment>())
        {
            var box = Check(item switch { EmailAttachment.Pdf => L.T("會議紀錄（PDF）"), EmailAttachment.Docx => L.T("會議紀錄（Word）"), _ => packageLabel },
                emailItems.Contains(item) && Available(item), on =>
            {
                if (on) emailItems.Add(item); else emailItems.Remove(item);
                host.Controller.SavedEmailItems = emailItems;
                Rebuild();
            });
            box.IsEnabled = Available(item);
            column.Children.Add(box);
        }
        if (!hasNotes) column.Children.Add(Ui.Text(L.T("這場還沒有會議紀錄"), 12, color: Ui.Secondary));
        body.Children.Add(column);
        body.Children.Add(Ui.Link(L.T("存成檔案或用其他方式分享…"), () =>
        {
            sheet.Close();
            _ = Dialogs.Export(window, meetingId, ExportItem.Package);
        }));
    }

    string PackageLabel(Meeting? meeting)
    {
        if (meeting is null || !host.Paths.HasAudio(meeting)) return L.T("整場會議（.shiyin，對方有拾音才能匯入）");
        try { return L.F("整場會議（.shiyin，約 %@，對方有拾音才能匯入）", Shiyin.Services.Capture.Recorder.ByteCount(new FileInfo(host.Paths.AudioPath(meeting)).Length)); }
        catch (IOException) { return L.T("整場會議（.shiyin，對方有拾音才能匯入）"); }
    }

    /// <summary>「寫 email…」：做附件，太大先在對話框裡問，再開郵件程式（MailCompose）</summary>
    public async void WriteEmail()
    {
        try
        {
            error = null;
            var controller = host.Controller;
            var items = ChosenAttachments;
            var meeting = host.Db.Meeting(meetingId);
            if (meeting is null || items.Count == 0) return;
            Rebuild();
            emailing = true;
            var prepared = await controller.PrepareEmail(meetingId, items);
            emailing = false;
            // 做附件時關掉了對話框（取消、✕、Esc）：不開郵件程式
            if (Current != this) return;
            if (prepared is not { } ready)
            {
                Rebuild();
                return;
            }
            var (subject, text) = (EmailDraft.Subject(meeting), EmailDraft.Body(meeting, items.Contains(EmailAttachment.Shiyin)));
            void Send()
            {
                sheet.Close();
                _ = MailCompose.Compose(window, subject, text, ready.Files);
            }
            if (ready.Bytes > EmailDraft.WarnBytes)
            {
                confirm = (L.F("附件有 %@，很多信箱收不了超過 20 MB 的信", Shiyin.Services.Capture.Recorder.ByteCount(ready.Bytes)),
                    L.T("可以不附 .shiyin（錄音在裡面），或用公司的伺服器分享。"), L.T("照樣寫 email"), false, () => { confirm = null; Send(); });
                Rebuild();
                return;
            }
            Send();
        }
        catch (Exception e)
        {
            Log.Error($"email share failed: {e.GetType().Name}");
            ShowError(e.Message);
        }
    }

    // MARK: 還沒分享

    void NewShareView()
    {
        body.Children.Add(recipientsInput);
        // 伺服器沒有允許任何連結權限時不能建連結（R137.3）
        if (CanLink)
        {
            var link = new CheckBox { Content = L.T("同時建立連結"), IsChecked = withLink };
            link.Checked += (_, _) => { withLink = true; Rebuild(); };
            link.Unchecked += (_, _) => { withLink = false; Rebuild(); };
            body.Children.Add(Ui.Column(8, link, withLink ? AccessPicker(access, value => { access = value; Rebuild(); }) : null,
                withLink && access == "password" ? PasswordField() : null));
        }
        body.Children.Add(ExpiryPicker());
        var hasAudio = meeting is not null && host.Paths.HasAudio(meeting);
        var audio = Check(AudioLabel(meeting, hasAudio), contents.Audio && hasAudio, on => contents = contents with { Audio = on });
        audio.IsEnabled = hasAudio;
        body.Children.Add(Ui.Column(6,
            Sheet.Label(L.T("要帶的內容")),
            Ui.Text(L.T("會議資訊、逐字稿、說話者名字、會議紀錄、重點標記一定會帶。"), 12, color: Ui.Tertiary),
            audio,
            !hasAudio && audioInCloud ? CloudAudioRow() : null,
            Check(L.T("我的筆記"), contents.UserNotes, on => contents = contents with { UserNotes = on }),
            Check(L.T("參考文件和會議中的畫面"), contents.Documents, on => contents = contents with { Documents = on })));
        if (host.Controller.Sharing?.SupportsViewOnly == true) body.Children.Add(ViewOnlyToggle(viewOnly, on => viewOnly = on));
    }

    /// <summary>
    /// 「錄音」底下那一列：錄音只在雲端（本機只留最近的錄音，R152.3、M§127，同 Mac 的 ShareSheet）時寫原因、可以先下載；
    /// 下載中寫「正在從雲端下載錄音…」，下載回來（AudioReplaced）整個重畫、「錄音」可以選。這個帳號沒登入、雲端紀錄沒打開時只說明
    /// </summary>
    FrameworkElement CloudAudioRow()
    {
        var cloud = host.Cloud.Status(meetingId);
        if (cloud is null) return Ui.Text(LocalAudio.NeedsSignIn, 12, color: Ui.Secondary);
        if (cloud.AudioPending)
            return Ui.Row(8, new ProgressRing { Width = 14, Height = 14, IsActive = true, VerticalAlignment = VerticalAlignment.Center },
                Ui.Text(L.T("正在從雲端下載錄音…"), 12, color: Ui.Secondary));
        var text = Ui.Text(L.T("這場的錄音在雲端，下載回來才能一起分享錄音"), 12, color: Ui.Secondary);
        text.VerticalAlignment = VerticalAlignment.Center;
        var download = Ui.Button(L.T("下載"), () =>
        {
            host.Controller.DownloadCloudAudio([meetingId]);
            Rebuild();
        });
        download.VerticalAlignment = VerticalAlignment.Center;
        // 文字放中間那欄：英文比較長，放不下時換行
        return Ui.Bar(null, text, download);
    }

    /// <summary>只能看，不能下載或匯入（R137.2）</summary>
    static FrameworkElement ViewOnlyToggle(bool on, Action<bool> changed) =>
        Ui.Column(4, Check(L.T("只能看，不能下載或匯入"), on, changed),
            Ui.Text(L.T("網頁上可以看紀錄、逐字稿、聽錄音，但不能下載 .shiyin 或匯入拾音。"), 12, color: Ui.Tertiary));

    /// <summary>
    /// 連結的密碼（R137.1，同 Mac 的 SharePasswordField）：眼睛圖示切換顯示、「產生」填一組 8 個字的隨機密碼並顯示出來。
    /// 打字時只換「分享」「建立連結」「儲存」能不能按
    /// </summary>
    FrameworkElement PasswordField()
    {
        var box = new PasswordBox
        {
            PlaceholderText = L.T("密碼（4 個字以上）"), Width = 240, CornerRadius = new CornerRadius(8),
            PasswordRevealMode = passwordVisible ? PasswordRevealMode.Visible : PasswordRevealMode.Hidden,
        };
        AutomationProperties.SetName(box, L.T("密碼（4 個字以上）"));
        // 重畫時的密碼等載入後才填回去：建立時塞的初始值載入後會被清掉（2026-11-29 虛擬機：按「產生」後一重畫，密碼就不見了）
        var restoring = password.Length > 0;
        box.Loaded += (_, _) =>
        {
            if (restoring && box.Password != password) box.Password = password;
            restoring = false;
        };
        box.PasswordChanged += (_, _) =>
        {
            if (restoring) return;
            password = box.Password;
            UpdatePasswordButtons();
        };
        Button eye = null!;
        void Eye()
        {
            var visible = box.PasswordRevealMode == PasswordRevealMode.Visible;
            ((FontIcon)eye.Content).Glyph = visible ? "\uED1A" : "\uE7B3";
            ToolTipService.SetToolTip(eye, visible ? L.T("隱藏密碼") : L.T("顯示密碼"));
            AutomationProperties.SetName(eye, visible ? L.T("隱藏密碼") : L.T("顯示密碼"));
        }
        eye = SidebarLook.HeaderIcon(new Button(), "\uE7B3");
        eye.Click += (_, _) =>
        {
            passwordVisible = box.PasswordRevealMode != PasswordRevealMode.Visible;
            box.PasswordRevealMode = passwordVisible ? PasswordRevealMode.Visible : PasswordRevealMode.Hidden;
            Eye();
        };
        Eye();
        var generate = Sheet.Pill(L.T("產生"), compact: true, click: () =>
        {
            // 不靠 PasswordChanged：程式改的值也直接記下來、換按鈕的狀態
            restoring = false;
            password = EnterpriseShares.GeneratePassword();
            box.Password = password;
            passwordVisible = true;
            box.PasswordRevealMode = PasswordRevealMode.Visible;
            Eye();
            UpdatePasswordButtons();
        });
        foreach (var element in new FrameworkElement[] { box, eye, generate }) element.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Row(8, box, eye, generate);
    }

    void UpdatePasswordButtons()
    {
        var ok = EnterpriseShares.ValidPassword(password);
        foreach (var button in needsPassword) button.IsEnabled = ok && !host.Controller.ShareBusy && (Detail is not null || loaded);
    }

    static CheckBox Check(string label, bool on, Action<bool> changed)
    {
        var box = new CheckBox { Content = label, IsChecked = on };
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return box;
    }

    string AudioLabel(Meeting? meeting, bool hasAudio)
    {
        if (meeting is null || !hasAudio) return L.T("錄音");
        try { return L.F("錄音（%@）", Shiyin.Services.Capture.Recorder.ByteCount(new FileInfo(host.Paths.AudioPath(meeting)).Length)); }
        catch (IOException) { return L.T("錄音"); }
    }

    /// <summary>信箱：打字時從員工名單補完，Enter 或逗號變成一顆，可以刪</summary>
    void RebuildChips()
    {
        chips.Children.Clear();
        chips.Visibility = emails.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var email in emails)
        {
            var remove = SidebarLook.HeaderIcon(new Button(), "");
            remove.Padding = new Thickness(2);
            ToolTipService.SetToolTip(remove, L.F("移除 %@", email));
            AutomationProperties.SetName(remove, L.F("移除 %@", email));
            remove.Click += (_, _) => { emails.Remove(email); Rebuild(); };
            var chip = new Border
            {
                Child = Ui.Row(4, Ui.Text(email, 13, wrap: false), remove), CornerRadius = new CornerRadius(12), Padding = new Thickness(8, 2, 4, 2),
                Background = SidebarLook.Gray(0.08),
            };
            foreach (var child in ((StackPanel)chip.Child).Children.OfType<FrameworkElement>()) child.VerticalAlignment = VerticalAlignment.Center;
            chips.Children.Add(chip);
        }
    }

    void DraftChanged()
    {
        var text = draftBox.Text;
        if (text.Contains(',') || text.Contains('，')) { AddDraft(); return; }   // l10n-skip
        Lookup(text);
    }

    void AddDraft()
    {
        foreach (var part in draftBox.Text.Split([',', '，', ';', '；', '\n', ' '], StringSplitOptions.RemoveEmptyEntries)) Add(part);   // l10n-skip
        draftBox.Text = "";
        suggested = [];
        Rebuild();
    }

    void Add(string email)
    {
        var trimmed = email.Trim().ToLowerInvariant();
        if (!trimmed.Contains('@') || emails.Contains(trimmed)) return;
        emails.Add(trimmed);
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
                if (suggested.Count > 0) { suggested = []; ShowSuggestions(); }
                return;
            }
            await Task.Delay(250);
            if (version != lookupVersion) return;
            List<EnterpriseShares.Person> people;
            try { people = await new EnterpriseShares(host.Enterprise).People(query); }
            catch (Exception e) when (e is EnterpriseException or HttpRequestException) { people = []; }
            if (version != lookupVersion) return;
            suggested = people.Where(p => !emails.Contains(p.Email.ToLowerInvariant())).ToList();
            ShowSuggestions();
        }
        catch (Exception e) { Log.Error($"share lookup failed: {e.GetType().Name}"); }
    }

    void ShowSuggestions()
    {
        suggestionList.Children.Clear();
        foreach (var person in suggested)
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
                Add(person.Email);
                draftBox.Text = "";
                suggested = [];
                Rebuild();
            };
            suggestionList.Children.Add(button);
        }
        suggestions.Visibility = suggested.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>誰打得開（R137.3）：照伺服器允許的（舊的伺服器：公司裡登入的人，後台允許時加知道連結的任何人）；現在的權限已經不允許時照樣列出來</summary>
    FrameworkElement AccessPicker(string value, Action<string> changed)
    {
        var allowed = host.Controller.Sharing?.AllowedAccess ?? ["company"];
        var options = (allowed.Contains(value) ? allowed : [.. allowed, value]).Select(a => (a, EnterpriseShares.AccessLabel(a))).ToList();
        var box = Sheet.Combo(Ui.Combo(options, value, changed));
        box.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(box, L.T("誰打得開"));
        var label = Ui.Text(L.T("誰打得開"), 14, wrap: false);
        label.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Row(10, label, box);
    }

    /// <summary>有效期限的選項：7、30 天（公司的上限以內）、公司的上限、公司沒有上限時「不限」</summary>
    List<(int? Days, string Label)> ExpiryOptions()
    {
        var max = host.Controller.Sharing?.MaxDays;
        var options = new List<(int?, string)>();
        foreach (var n in new[] { 7, 30 }.Where(n => max is null || n <= max)) options.Add((n, L.F("%lld 天", n)));
        if (max is int m && m != 7 && m != 30) options.Add((m, L.F("%lld 天", m)));
        if (max is null) options.Add((null, L.T("不限")));
        return options;
    }

    FrameworkElement ExpiryPicker()
    {
        var box = Sheet.Combo(Ui.Combo(ExpiryOptions(), days, value => days = value));
        box.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(box, L.T("有效期限"));
        var label = Ui.Text(L.T("有效期限"), 14, wrap: false);
        label.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Row(10, label, box);
    }

    // MARK: 分享了之後

    void SharedView(EnterpriseShares.Detail detail)
    {
        var list = Ui.Column(6, Sheet.Label(detail.Recipients.Count == 0 ? L.T("還沒有傳給任何人") : L.F("已傳給 %lld 人", detail.Recipients.Count)));
        foreach (var r in detail.Recipients)
        {
            var name = Ui.Column(1, Ui.Text(r.Name is { Length: > 0 } n ? n : r.Email, 14, wrap: false),
                r.Name is { Length: > 0 } ? Ui.Text(r.Email, 12, color: Ui.Secondary, wrap: false) : null);
            var status = Ui.Text(r.ImportedAt is not null ? L.T("已匯入") : r.OpenedAt is not null ? L.T("已打開") : L.T("還沒打開"), 12, color: Ui.Secondary, wrap: false);
            status.VerticalAlignment = VerticalAlignment.Center;
            var email = r.Email;
            var remove = SidebarLook.HeaderIcon(new Button(), "");
            ToolTipService.SetToolTip(remove, L.F("從名單移除 %@", email));
            AutomationProperties.SetName(remove, L.F("從名單移除 %@", email));
            remove.Click += (_, _) => _ = host.Controller.RemoveShareRecipient(meetingId, email);
            list.Children.Add(Ui.Bar(null, name, Ui.Row(8, status, remove), 8));
        }
        body.Children.Add(list);
        body.Children.Add(recipientsInput);
        if (emails.Count > 0)
            body.Children.Add(Sheet.Pill(L.T("加入名單"), click: async () =>
            {
                var added = emails.ToList();
                // 按鈕的 async 動作同 async void：沒預期的例外在這裡接住，寫在對話框裡；信箱放回欄位
                try
                {
                    emails.Clear();
                    error = null;
                    Rebuild();
                    added = await host.Controller.AddShareRecipients(meetingId, added);
                    foreach (var email in added) if (!emails.Contains(email)) emails.Add(email);
                    Rebuild();
                }
                catch (Exception e)
                {
                    Log.Error($"add share recipients failed: {e.GetType().Name}");
                    foreach (var email in added) if (!emails.Contains(email)) emails.Add(email);
                    Ui.Guard(() => ShowError(e.Message));
                }
            }));
        body.Children.Add(new Border { Height = 1, Background = Ui.Divider });
        if (detail.Link is { } link)
        {
            var url = Ui.Text(link.Url, 13, wrap: false, select: true);
            url.FontFamily = new FontFamily("Consolas");
            url.VerticalAlignment = VerticalAlignment.Center;
            var copy = Sheet.Pill(L.T("拷貝"), compact: true, click: () =>
            {
                var package = new DataPackage();
                package.SetText(link.Url);
                Clipboard.SetContent(package);
                window.ShowNotice(L.T("已拷貝連結"));
            });
            var stop = Ui.Link(L.T("停止連結"), () => { editingPassword = false; _ = host.Controller.SetShareLink(meetingId, null); });
            stop.VerticalAlignment = VerticalAlignment.Center;
            var picker = AccessPicker(editingPassword && link.Access != "password" ? "password" : link.Access, value =>
            {
                // 換成密碼連結要先設密碼（R137.1）：打開密碼欄位，按「儲存」才送
                if (value == "password" && link.Access != "password") { password = ""; editingPassword = true; Rebuild(); return; }
                editingPassword = false;
                _ = host.Controller.SetShareLink(meetingId, value);
            });
            var linkColumn = Ui.Column(6, Sheet.Label(L.T("連結")), Ui.Bar(null, url, copy, 8), Ui.Bar(picker, null, stop, 8));
            if (link.Access == "password" && !editingPassword)
            {
                var changePassword = Ui.Link(L.T("改密碼…"), () => { password = ""; editingPassword = true; Rebuild(); });
                changePassword.VerticalAlignment = VerticalAlignment.Center;
                linkColumn.Children.Add(Ui.Row(8, new FontIcon { Glyph = "\uE72E", FontSize = 13, Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Center },
                    Centered(Ui.Text(L.T("已設密碼"), 13, color: Ui.Secondary, wrap: false)), changePassword));
            }
            if (editingPassword)
            {
                var save = Sheet.Pill(L.T("儲存"), Sheet.Kind.Primary, compact: true, click: () =>
                {
                    var value = password;
                    editingPassword = false;
                    _ = host.Controller.SetShareLink(meetingId, "password", value);
                });
                needsPassword.Add(save);
                var cancel = Sheet.Pill(L.T("取消"), compact: true, click: () => { editingPassword = false; Rebuild(); });
                linkColumn.Children.Add(Ui.Row(8, PasswordField(), save, cancel));
                linkColumn.Children.Add(Ui.Text(L.T("密碼不會存在這台電腦，記得另外告訴收到的人；忘記了可以改一個新的。"), 12, color: Ui.Tertiary));
            }
            body.Children.Add(linkColumn);
        }
        else if (CanLink)
        {
            var create = Sheet.Pill(L.T("建立連結"), compact: true, click: () =>
                _ = host.Controller.SetShareLink(meetingId, access, access == "password" ? password : null));
            if (access == "password") needsPassword.Add(create);
            body.Children.Add(Ui.Column(8, Ui.Row(10, AccessPicker(access, value => { access = value; Rebuild(); }), create),
                access == "password" ? PasswordField() : null));
        }
        if (host.Controller.Sharing?.SupportsViewOnly == true)
            body.Children.Add(ViewOnlyToggle(detail.ViewOnly, on => _ = host.Controller.SetShareViewOnly(meetingId, on)));
        var expiry = Ui.Text(detail.ExpiresAt is { } stamp ? L.F("到期：%@", Day(stamp)) : L.T("不限期"), 13, color: Ui.Secondary, wrap: false);
        expiry.VerticalAlignment = VerticalAlignment.Center;
        var menu = new MenuFlyout();
        var max = host.Controller.Sharing?.MaxDays;
        foreach (var n in new[] { 7, 30 }.Where(n => max is null || n <= max))
            menu.Items.Add(Ui.Item(L.F("從今天起 %lld 天", n), () => _ = host.Controller.SetShareExpiry(meetingId, n)));
        if (max is int m && m != 7 && m != 30) menu.Items.Add(Ui.Item(L.F("從今天起 %lld 天", m), () => _ = host.Controller.SetShareExpiry(meetingId, m)));
        if (max is null) menu.Items.Add(Ui.Item(L.T("不限期"), () => _ = host.Controller.SetShareExpiry(meetingId, null)));
        var change = Ui.Borderless(new DropDownButton { Content = L.T("改期限"), Flyout = MenuLook.Apply(menu) });
        AutomationProperties.SetName(change, L.T("改期限"));
        body.Children.Add(Ui.Bar(expiry, null, change, 8));
    }

    /// <summary>伺服器給的時間（ISO 8601、UTC）換成這台電腦的日期</summary>
    public static string Day(string stamp) => DateText.ServerDay(stamp);

    static T Centered<T>(T element) where T : FrameworkElement
    {
        element.VerticalAlignment = VerticalAlignment.Center;
        return element;
    }

    // MARK: 按鈕

    FrameworkElement Footer()
    {
        var controller = host.Controller;
        var busy = controller.ShareBusy;
        if (ShowsEmail)
        {
            FrameworkElement? back = null;
            if (controller.Sharing is not null)
            {
                var link = Ui.Link(L.T("返回"), () => { emailPage = false; Rebuild(); });
                link.IsEnabled = !busy;
                link.VerticalAlignment = VerticalAlignment.Center;
                back = link;
            }
            var write = Sheet.Pill(L.T("寫 email…"), Sheet.Kind.Primary, click: WriteEmail);
            write.IsEnabled = !busy && ChosenAttachments.Count > 0;
            sheet.Primary = write;
            return Sheet.Buttons(back, Sheet.Pill(L.T("取消"), click: () => { if (emailing) controller.CancelShare(); sheet.Close(); }), write);
        }
        var file = Ui.Link(L.T("用 email 寄出…"), () => { emailPage = true; Rebuild(); });
        file.VerticalAlignment = VerticalAlignment.Center;
        FrameworkElement left = file;
        var buttons = new List<Button>();
        if (controller.Sharing is not null && Detail is { } detail)
        {
            var stop = Ui.Link(L.T("停止分享…"), () =>
            {
                confirm = (L.T("停止分享這場會議？"), host.Enterprise.Named(L.T("公司的伺服器會刪掉這場，名單上的人和連結都打不開；別人已經匯入的那份不受影響。"),
                    L.T("拾音雲端會刪掉這場，名單上的人和連結都打不開；別人已經匯入的那份不受影響。")), L.T("停止分享"), true, () =>
                {
                    confirm = null;
                    Rebuild();
                    _ = controller.StopSharing(meetingId);
                });
                Rebuild();
            });
            if (!Ui.HighContrast) stop.Foreground = Ui.Danger;
            stop.IsEnabled = !busy;
            stop.VerticalAlignment = VerticalAlignment.Center;
            left = Ui.Row(16, file, stop);
            var update = Sheet.Pill(L.T("更新內容"), click: () => _ = controller.UpdateShareContents(meetingId));
            update.IsEnabled = !busy && !detail.Uploading;
            ToolTipService.SetToolTip(update, L.T("改過會議之後重新上傳（名單、連結不變），收到的人會看到「已更新」"));
            buttons.Add(update);
        }
        var newShare = Detail is null && controller.Sharing is not null;
        buttons.Add(Sheet.Pill(newShare ? L.T("取消") : L.T("完成"), click: sheet.Close));
        if (newShare)
        {
            var share = Sheet.Pill(L.T("分享"), Sheet.Kind.Primary, click: () =>
            {
                AddDraft();
                if (host.Settings.Flag(AppController.ShareNoticeShownKey, false)) Share();
                else
                {
                    confirm = (host.Enterprise.Named(L.T("透過公司的伺服器分享？"), L.T("透過拾音雲端分享？")),
                        host.Enterprise.IsCloud ? L.T("這場會議會存在拾音雲端，直到你停止分享或到期。收到的人匯入後是他自己的一份，停止分享不會刪掉別人已經匯入的。")
                            : L.F("這場會議會存在 %@（公司的伺服器），直到你停止分享或到期。收到的人匯入後是他自己的一份，停止分享不會刪掉別人已經匯入的。", host.Enterprise.Host),
                        L.T("分享"), false, () =>
                        {
                            host.Settings.Set(AppController.ShareNoticeShownKey, true);
                            confirm = null;
                            Share();
                        });
                    Rebuild();
                }
            });
            share.IsEnabled = !busy && loaded && !PasswordMissing;
            if (withLink && access == "password") needsPassword.Add(share);
            sheet.Primary = share;
            buttons.Add(share);
        }
        else sheet.Primary = null;
        return Sheet.Buttons(left, [.. buttons]);
    }

    /// <summary>送出：信箱先拿出來，伺服器沒收下的放回欄位</summary>
    public async void Share()
    {
        if (PasswordMissing) return;
        var list = emails.ToList();
        // async void：沒預期的例外在這裡接住，寫在對話框裡；信箱放回欄位
        try
        {
            error = null;
            var (link, secret) = (withLink && CanLink ? access : null, password);
            emails.Clear();
            Rebuild();
            list = await host.Controller.ShareMeeting(meetingId, list, link, days, contents, link == "password" ? secret : null, viewOnly);
            foreach (var email in list) if (!emails.Contains(email)) emails.Add(email);
            Rebuild();
        }
        catch (Exception e)
        {
            Log.Error($"share failed: {e.GetType().Name}");
            foreach (var email in list) if (!emails.Contains(email)) emails.Add(email);
            Ui.Guard(() => ShowError(e.Message));
        }
    }

    // MARK: DEBUG

    /// <summary>控制通道：信箱放進欄位（同打字後按 Enter）</summary>
    public void DebugAddEmails(IEnumerable<string> list)
    {
        foreach (var email in list) Add(email);
        Rebuild();
    }

    /// <summary>控制通道：同時建立連結、誰打得開、密碼、只能看（還沒分享時）</summary>
    public void DebugLink(string? linkAccess, string? linkPassword, bool? onlyView)
    {
        if (linkAccess is not null) { withLink = linkAccess.Length > 0; if (withLink) access = linkAccess; }
        if (linkPassword is not null) password = linkPassword;
        if (onlyView is bool on) viewOnly = on;
        Rebuild();
    }

    /// <summary>DEBUG 的 state：密碼欄位開著沒、選的權限、只能看</summary>
    public System.Text.Json.Nodes.JsonObject DebugState => new()
    {
        ["access"] = access, ["withLink"] = withLink, ["editingPassword"] = editingPassword, ["passwordReady"] = EnterpriseShares.ValidPassword(password),
        ["viewOnly"] = viewOnly, ["canLink"] = CanLink,
    };
}
