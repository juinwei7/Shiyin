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
    /// <summary>收件人（同共用資料夾的視窗）：打名字或信箱、從名單補完，Enter 或逗號變成一顆；不像信箱的留在輸入框（R160.22）</summary>
    readonly ColleagueEmailsField recipients;
    readonly StackPanel recipientsInput;
    /// <summary>「分享」和包著它、寫停用原因的外層；分享好之後的「加入名單」</summary>
    Button? share;
    Border? shareHost;
    Border? addHost;
    /// <summary>這個對話框正在建立分享（打包、上傳）：關掉就取消，不會關了還在分享（R160.24）</summary>
    bool creating;
    /// <summary>正在建立連結</summary>
    bool linking;
    bool withLink;
    string access = "company";
    /// <summary>密碼連結的密碼（R137.1）：只在這個對話框，不存</summary>
    string password = "";
    /// <summary>密碼欄位在顯示字（眼睛、「產生」）：重畫對話框時照舊</summary>
    bool passwordVisible;
    /// <summary>上次畫的時候這場的分享資料、上傳進度：別的分享變了（與我分享重新整理）不用重畫，不然密碼欄位、焦點會被重設</summary>
    (EnterpriseShares.Detail? Detail, bool Unread, bool Busy, double? Progress) rendered;
    /// <summary>已分享的連結要換成密碼連結、改密碼時打開密碼欄位</summary>
    bool editingPassword;
    bool viewOnly;
    /// <summary>密碼還不夠長時不能按的按鈕（「建立連結」「儲存」）：打字時直接換，不重畫整個對話框（焦點會跑掉）</summary>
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
        // 別台剪過、新的錄音還沒下載好：這台的是舊的那一份，不能帶（同 OutgoingBundle）
        if (meeting is not null && host.Controller.AudioOutdated(meetingId)) meeting.AudioFile = "";
        audioInCloud = host.Db.AudioInCloud(meetingId);
    }
    readonly string packageLabel;
    /// <summary>同一個對話框裡的確認頁：第一次分享的說明、停止分享、附件太大（<see cref="AskFirst"/>）</summary>
    (string Title, string Message, string Action, bool Destructive, Action Run)? confirm;
    /// <summary>確認的那一頁按「取消」回來時焦點給誰：打開它的那一顆</summary>
    Func<Control?>? opener;
    /// <summary>畫面上的密碼欄位</summary>
    PasswordBox? passwordBox;
    /// <summary>正在打密碼、手上正按著東西時先不重畫，等一下再畫（<see cref="Refresh"/>）</summary>
    readonly AfterTyping later;
    /// <summary>有要重畫、畫面還沒跟上的（錄音下載回來了、錯誤）；分享資料、進度看 <see cref="Snapshot"/></summary>
    bool stale;

    public long MeetingId => meetingId;
    public string Mode => confirm is { } c ? "confirm:" + c.Title : ShowsEmail ? "email" : Detail is not null ? "shared" : Unread ? "unread" : loaded ? "new" : "loading";
    bool ShowsEmail => host.Controller.Sharing is null || emailPage;
    public IReadOnlyList<string> Emails => recipients.Emails;

    EnterpriseShares.Detail? Detail => host.Controller.ShareDetail(meetingId);
    /// <summary>分享過、讀不到狀態（R160.25）</summary>
    bool Unread => loaded && host.Controller.ShareUnread(meetingId);   // 這次還在讀時不拿上一次的失敗當結果
    bool retrying;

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
        recipients = new ColleagueEmailsField(host, () => Detail?.Recipients.Select(r => r.Email) ?? []);
        recipients.Changed += () => Ui.Guard(UpdateButtons);
        later = new AfterTyping(() => TypingPassword || Reuse.InHand(body), Refresh);
        recipientsInput = Ui.Column(8, Sheet.Label(L.T("傳給同事")), recipients.Root);
        sheet.Form.Children.Add(Sheet.Header(title, sheet.Cancel, Sheet.Subtitle(Subtitle)));
        sheet.Form.Children.Add(body);
        // Enter：欄位裡有字時變成一顆；沒有字時是主要的動作（「分享」；分享好之後是「加入名單」）
        sheet.Submit = () =>
        {
            if (confirm is { } c) { c.Run(); return; }
            if (ShowsEmail) { if (!host.Controller.ShareBusy && ChosenAttachments.Count > 0) WriteEmail(); return; }
            if (recipients.HasDraft) { recipients.AddDraft(); return; }
            if (host.Controller.Sharing is null || !loaded) return;
            if (Detail is not null) AddRecipients(); else StartSharing();
        };
        sheet.SelectOnFocus = false;
    }

    string Subtitle => host.Controller.Sharing is null
        ? host.Enterprise.CloudAvailable && host.Enterprise.Kind != EnterpriseKind.Company ? L.T("登入拾音雲端或公司的伺服器後，也可以直接傳給同事或建立連結。")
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
        void Changed() => dialog.host.Post(dialog.Refresh);
        // 錄音從雲端下載回來了（本機只留最近的錄音，R152.3）：「錄音」那一項可以選了
        void AudioArrived(long id) => dialog.host.Post(() =>
        {
            if (Current != dialog || id != dialog.meetingId) return;
            dialog.LoadMeeting();
            dialog.stale = true;
            dialog.Refresh();
        });
        dialog.host.Controller.SharesChanged += Changed;
        dialog.host.Controller.AudioReplaced += AudioArrived;
        dialog.Rebuild();
        // 會議頁打開時就讀過分享狀態了：一打開就是名單（Load）
        if (dialog.Mode == "shared") dialog.sheet.Focus = dialog.recipients.Box;
        _ = dialog.Load();
        try { await dialog.sheet.Show(); }
        finally
        {
            // 第一次分享還在打包、上傳時關掉（取消、✕、Esc）：不分享了。分享好之後的「更新內容」關掉照樣傳完（R160.24）
            if (dialog.emailing || dialog.creating && dialog.Detail is null) dialog.host.Controller.CancelShare();
            dialog.later.Stop();
            dialog.host.Controller.SharesChanged -= Changed;
            dialog.host.Controller.AudioReplaced -= AudioArrived;
            if (Current == dialog) Current = null;
        }
    }

    async Task Load()
    {
        var shown = Detail is not null;
        await host.Controller.LoadShareDetail(meetingId);
        loaded = true;
        // 本來就看得到名單：同背景的更新，沒變就不重畫；這段時間可能已經按了「改密碼…」在打，游標不能搶走
        if (shown && Detail is not null)
        {
            Refresh();
            return;
        }
        Rebuild();
        // 打開時游標在信箱欄位（欄位要等問完伺服器才放進來，不能交給 SheetDialog.Focus）。已經分享的也是：ContentDialog 自己給的是第一個人的「移除」，按到 Enter 就把人拿掉了
        if (Mode is "new" or "shared") sheet.FocusOn(recipients.Box);
    }

    /// <summary>出錯時寫在對話框裡（同時只能開一個 ContentDialog，錯誤的對話框要等這個關掉才出得來）</summary>
    public void ShowError(string message)
    {
        error = message;
        stale = true;
        Refresh();
    }

    string? error;

    public void Close() => sheet.Close();

    // 別場的進度不畫，也不用跟著重畫
    (EnterpriseShares.Detail? Detail, bool Unread, bool Busy, double? Progress) Snapshot =>
        (Detail, Unread, host.Controller.ShareBusy, host.Controller.ShareBusyMeeting == meetingId ? host.Controller.ShareProgress : null);

    bool TypingPassword => Reuse.IsTyping(passwordBox);

    /// <summary>
    /// 伺服器回來、傳完、錄音下載回來：重畫。正在打密碼時先等——密碼欄位每次重畫都是新的、游標只能在最前面（PasswordBox 設不了），
    /// 接著打的字會跑到前面，是圓點看不出來，存下去的密碼就是錯的；手上正按著按鈕、選單開著時也等，不然那一下沒反應、選單被收掉
    /// </summary>
    void Refresh()
    {
        if (Current != this || !stale && (rendered == Snapshot || UpdateInPlace())) return;
        if (TypingPassword || Reuse.InHand(body))
        {
            if (Snapshot.Progress is null && shownProgress is { } done) done.Row.Visibility = Visibility.Collapsed;
            UpdateButtons();
            later.Wait();
            return;
        }
        Rebuild();
    }

    /// <summary>同一個對話框裡先確認（同時只能開一個 ContentDialog）：焦點在確認的按鈕（同 Dialogs.Confirm），按「取消」回到打開它的那一顆</summary>
    void AskFirst(string title, string message, string action, bool destructive, Action run)
    {
        opener = sheet.Remember();
        confirm = (title, message, action, destructive, run);
        Rebuild(_ => sheet.Primary);
    }

    void Rebuild(Func<FocusState, Control?>? next = null) => sheet.Repaint(body, () =>
    {
        later.Stop();
        stale = false;
        rendered = Snapshot;
        passwordBox = null;
        body.Children.Clear();
        needsPassword.Clear();
        (share, shareHost, addHost) = (null, null, null);
        shownProgress = null;
        if (error is { } message)
        {
            var text = Ui.Text(message, 13, color: Ui.Danger, select: true);
            AutomationProperties.SetLiveSetting(text, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
            body.Children.Add(text);
        }
        Build();
    }, next);

    /// <summary>畫面上的進度那一列</summary>
    (FrameworkElement Row, ProgressBar Bar, TextBlock Percent)? shownProgress;
    static string Percent(double progress) => $"{(int)(progress * 100)}%";

    /// <summary>
    /// 不用整塊重畫的。只有上傳的進度變了：就地換數字，一秒好幾次，整塊重畫的話正在打的信箱、注音一直被打斷；
    /// 確認的那一頁沒有會變的東西（按「取消」回來時會重畫）：上傳中按「停止連結…」，按下到放開之間換掉就按不到
    /// </summary>
    bool UpdateInPlace()
    {
        var now = Snapshot;
        if (confirm is not null)
        {
            rendered = now;
            return true;
        }
        if (shownProgress is not { } shown || now.Progress is not double progress || (now.Detail, now.Unread, now.Busy) != (rendered.Detail, rendered.Unread, rendered.Busy)) return false;
        rendered = now;
        shown.Bar.Value = progress * 100;
        shown.Percent.Text = Percent(progress);
        return true;
    }

    void Build()
    {
        if (confirm is { } c)
        {
            body.Children.Add(Ui.Column(8, Ui.Text(c.Title, 16, bold: true), Sheet.Subtitle(c.Message)));
            var action = Sheet.Pill(c.Action, c.Destructive ? Sheet.Kind.Destructive : Sheet.Kind.Primary, click: c.Run);
            sheet.Primary = action;
            body.Children.Add(Sheet.Buttons(null, Sheet.Pill(L.T("取消"), click: () => { confirm = null; Rebuild(_ => opener?.Invoke()); }), action));
            return;
        }
        var controller = host.Controller;
        if (ShowsEmail) EmailView();
        else if (Detail is { } detail) SharedView(detail);
        else if (Unread) UnreadView();
        else if (loaded) NewShareView();
        else body.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center });
        if (controller.ShareBusy && controller.ShareBusyMeeting != meetingId)
            // 傳的是別場（按了「更新內容」就關掉、又打開這一場）：說現在為什麼不能分享，不給那一場的「取消」（同 Mac）
            body.Children.Add(Ui.Text(L.T("正在傳另一場會議，等它完成再試一次"), 13, color: Ui.Secondary));
        else if (controller.ShareBusy && controller.ShareProgress is double progress)
        {
            var bar = new ProgressBar { Value = progress * 100, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
            var percent = Ui.Text(Percent(progress), 12, color: Ui.Secondary, wrap: false);
            var row = Ui.Bar(null, bar, Ui.Row(10, percent, Ui.Link(L.T("取消"), controller.CancelShare)), 10);
            shownProgress = (row, bar, percent);
            body.Children.Add(row);
        }
        body.Children.Add(Footer());
        UpdateButtons();
    }

    /// <summary>分享過、讀不到狀態（R160.25）：說清楚，不給「分享」（再分享一份，原本那份就看不到、停不掉了）</summary>
    void UnreadView()
    {
        var again = Sheet.Pill(L.T("再試一次"), click: () => Ask(busy => retrying = busy, () => host.Controller.LoadShareDetail(meetingId)));
        again.IsEnabled = !retrying;
        again.HorizontalAlignment = HorizontalAlignment.Left;
        body.Children.Add(Ui.Column(12, Ui.Text(L.T("已經分享了，但現在讀不到名單和連結，請確認網路後再試。"), 13), again));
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
                AskFirst(L.F("附件有 %@，很多信箱收不了超過 20 MB 的信", Shiyin.Services.Capture.Recorder.ByteCount(ready.Bytes)),
                    L.T("可以不附 .shiyin（錄音在裡面），或用公司的伺服器分享。"), L.T("照樣寫 email"), false, () => { confirm = null; Send(); });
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
            body.Children.Add(Ui.Column(8, link, withLink ? AccessPicker(access, PickAccess) : null,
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

    /// <summary>還沒建立的連結換了誰打得開；要密碼的話，游標在剛出現的密碼欄位</summary>
    void PickAccess(string value)
    {
        access = value;
        Rebuild(value == "password" ? _ => passwordBox : null);
    }

    /// <summary>設、改連結的密碼：按「儲存」才送。按的那一顆換成了密碼欄位，游標在裡面</summary>
    void EditPassword()
    {
        (password, editingPassword) = ("", true);
        Rebuild(_ => passwordBox);
    }

    /// <summary>
    /// 連結的密碼（R137.1，同 Mac 的 SharePasswordField）：眼睛圖示切換顯示、「產生」填一組 8 個字的隨機密碼並顯示出來。
    /// 打字時只換「分享」「建立連結」「儲存」能不能按
    /// </summary>
    FrameworkElement PasswordField()
    {
        var box = passwordBox = new PasswordBox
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
            UpdateButtons();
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
            UpdateButtons();
        });
        foreach (var element in new FrameworkElement[] { box, eye, generate }) element.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Row(8, box, eye, generate);
    }

    /// <summary>「分享」不能按的原因（R160.7、R160.22）；正在傳、還沒問完伺服器時另外停用、不寫原因</summary>
    string? ShareBlocked => ShareRecipients.Blocked(recipients.Box.Text, recipients.Emails.Count, withLink && CanLink, PasswordMissing, CanLink);

    /// <summary>打字、打密碼時只換按鈕能不能按，不重畫整個對話框（焦點會跑掉）</summary>
    void UpdateButtons()
    {
        var busy = host.Controller.ShareBusy;
        var ok = EnterpriseShares.ValidPassword(password);
        foreach (var button in needsPassword) button.IsEnabled = ok && !busy;
        if (share is not null && shareHost is not null)
        {
            var blocked = ShareBlocked;
            share.IsEnabled = !busy && loaded && blocked is null;
            Ui.SetReason(shareHost, busy || !loaded ? null : blocked);
            // 輸入框有字時 Enter 是變成一顆：主要按鈕停用時 SheetDialog 不做 Submit，這時先不當主要按鈕
            sheet.Primary = recipients.HasDraft ? null : share;
        }
        // 「加入名單」：有收件人、打了字才出現
        if (addHost is { Child: Button add })
        {
            var name = ShareRecipients.Unfinished(recipients.Box.Text);
            addHost.Visibility = recipients.Emails.Count > 0 || recipients.HasDraft ? Visibility.Visible : Visibility.Collapsed;
            add.IsEnabled = name is null;
            Ui.SetReason(addHost, name is null ? null : ShareRecipients.UnfinishedReason(name));
        }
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
        var add = Sheet.Pill(L.T("加入名單"), click: AddRecipients);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        body.Children.Add(addHost = Ui.Reasoned(add, null));
        body.Children.Add(new Border { Height = 1, Background = Ui.Divider });
        if (detail.Link is { } link)
        {
            var url = Ui.Text(link.Url, 13, wrap: false, select: true);
            url.FontFamily = new FontFamily("Consolas");
            url.VerticalAlignment = VerticalAlignment.Center;
            var copy = Sheet.Pill(L.T("拷貝"), compact: true);
            copy.Click += async (_, _) =>
            {
                // 事件裡的 async 同 async void：沒接到的例外會直接結束 app（剪貼簿被別的程式佔著時會丟）
                try
                {
                    var package = new DataPackage();
                    package.SetText(link.Url);
                    Clipboard.SetContent(package);
                    // 主視窗的提示被這個對話框蓋住：按鈕寫「已拷貝」一下（M§140）
                    copy.Content = L.T("已拷貝");
                    await Task.Delay(1500);
                    copy.Content = L.T("拷貝");
                }
                catch (Exception e) { Log.Error($"copy share link failed: {e.GetType().Name} 0x{e.HResult:X8}"); }
            };
            // 停止之後再建立是另一個網址，已經傳出去的救不回來：先確認（R160.21；同一個對話框裡換頁，同「停止分享…」）
            var stop = Ui.Link(L.T("停止連結…"), () =>
                AskFirst(L.T("停止這個連結？"), L.T("已經拿到連結的人都會打不開；之後再建立連結，網址會不一樣。名單上的人不受影響。"), L.T("停止連結"), true, () =>
                {
                    (confirm, editingPassword) = (null, false);
                    Rebuild();
                    _ = host.Controller.SetShareLink(meetingId, null);
                }));
            stop.VerticalAlignment = VerticalAlignment.Center;
            var picker = AccessPicker(editingPassword && link.Access != "password" ? "password" : link.Access, value =>
            {
                // 換成密碼連結要先設密碼（R137.1）：打開密碼欄位，按「儲存」才送
                if (value == "password" && link.Access != "password") { EditPassword(); return; }
                editingPassword = false;
                _ = host.Controller.SetShareLink(meetingId, value);
            });
            var linkColumn = Ui.Column(6, Sheet.Label(L.T("連結")), Ui.Bar(null, url, copy, 8), Ui.Bar(picker, null, stop, 8));
            if (link.Access == "password" && !editingPassword)
            {
                var changePassword = Ui.Link(L.T("改密碼…"), EditPassword);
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
            // 建好換成連結那一段之前停用：連按兩下不要送兩次（同 Mac）
            var create = Sheet.Pill(L.T("建立連結"), compact: true, click: () =>
                Ask(busy => linking = busy, () => host.Controller.SetShareLink(meetingId, access, access == "password" ? password : null)));
            create.IsEnabled = !linking;
            if (access == "password" && !linking) needsPassword.Add(create);
            body.Children.Add(Ui.Column(8, Ui.Row(10, AccessPicker(access, PickAccess), create),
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

    /// <summary>按了之後等伺服器：等的時候那一顆停用。async void：沒預期的例外在這裡接住，寫在對話框裡，不然整個 app 會結束</summary>
    async void Ask(Action<bool> waiting, Func<Task> action)
    {
        string? failure = null;
        try
        {
            waiting(true);
            error = null;
            Rebuild();
            await action();
        }
        catch (Exception e)
        {
            Log.Error($"share dialog failed: {e.GetType().Name}");
            failure = e.Message;
        }
        waiting(false);
        Ui.Guard(() =>
        {
            error = failure ?? error;   // 伺服器說不行的已經寫在上面（ShowError）
            Rebuild();
        });
    }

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
        var buttons = new List<FrameworkElement>();
        if (controller.Sharing is not null && (Detail is not null || Unread))
        {
            var stop = Ui.Link(L.T("停止分享…"), () =>
                AskFirst(L.T("停止分享這場會議？"), host.Enterprise.Named(L.T("公司的伺服器會刪掉這場，名單上的人和連結都打不開；別人已經匯入的那份不受影響。"),
                    L.T("拾音雲端會刪掉這場，名單上的人和連結都打不開；別人已經匯入的那份不受影響。")), L.T("停止分享"), true, () =>
                {
                    confirm = null;
                    Rebuild();
                    _ = controller.StopSharing(meetingId);
                }));
            if (!Ui.HighContrast) stop.Foreground = Ui.Danger;
            stop.IsEnabled = !busy;
            stop.VerticalAlignment = VerticalAlignment.Center;
            left = Ui.Row(16, file, stop);
        }
        if (controller.Sharing is not null && Detail is not null)
        {
            // 不看 Detail.Uploading：取消、斷線後伺服器上那半份要隔天才清，再按一次就從頭傳、換掉它
            var update = Sheet.Pill(L.T("更新內容"), click: () => _ = controller.UpdateShareContents(meetingId));
            update.IsEnabled = !busy;
            ToolTipService.SetToolTip(update, L.T("改過會議之後重新上傳（名單、連結不變），收到的人會看到「已更新」"));
            buttons.Add(update);
        }
        var newShare = Detail is null && !Unread && controller.Sharing is not null;
        buttons.Add(Sheet.Pill(newShare ? L.T("取消") : L.T("完成"), click: sheet.Close));
        if (newShare)
        {
            share = Sheet.Pill(L.T("分享"), Sheet.Kind.Primary, click: StartSharing);
            buttons.Add(shareHost = Ui.Reasoned(share, null));
        }
        else sheet.Primary = null;
        return Sheet.Buttons(left, [.. buttons]);
    }

    /// <summary>「分享」、輸入框空著時按 Enter：打好的信箱先收進名單；第一次先在同一個對話框裡說明</summary>
    void StartSharing()
    {
        if (!loaded || Detail is not null || Unread || host.Controller.ShareBusy || ShareBlocked is not null) return;
        recipients.TakeDraft();
        if (host.Settings.Flag(AppController.ShareNoticeShownKey, false))
        {
            Share();
            return;
        }
        AskFirst(host.Enterprise.Named(L.T("透過公司的伺服器分享？"), L.T("透過拾音雲端分享？")),
            host.Enterprise.IsCloud ? L.T("這場會議會存在拾音雲端，直到你停止分享或到期。收到的人匯入後是他自己的一份，停止分享不會刪掉別人已經匯入的。")
                : L.F("這場會議會存在 %@（公司的伺服器），直到你停止分享或到期。收到的人匯入後是他自己的一份，停止分享不會刪掉別人已經匯入的。", host.Enterprise.Host),
            L.T("分享"), false, () =>
            {
                host.Settings.Set(AppController.ShareNoticeShownKey, true);
                confirm = null;
                Share();
            });
    }

    /// <summary>送出：信箱先拿出來，伺服器沒收下的放回欄位</summary>
    public async void Share()
    {
        if (PasswordMissing || creating) return;
        var list = recipients.Emails.ToList();
        // async void：沒預期的例外在這裡接住，寫在對話框裡；信箱放回欄位
        try
        {
            error = null;
            creating = true;
            var (link, secret) = (withLink && CanLink ? access : null, password);
            recipients.Clear();
            Rebuild();
            list = await host.Controller.ShareMeeting(meetingId, list, link, days, contents, link == "password" ? secret : null, viewOnly);
            creating = false;
            recipients.AddEmails(list);
            Rebuild();
        }
        catch (Exception e)
        {
            creating = false;
            Log.Error($"share failed: {e.GetType().Name}");
            Ui.Guard(() =>
            {
                recipients.AddEmails(list);
                ShowError(e.Message);
            });
        }
    }

    /// <summary>「加入名單」：伺服器沒收下的放回欄位</summary>
    async void AddRecipients()
    {
        if (ShareRecipients.Unfinished(recipients.Box.Text) is not null) return;
        recipients.TakeDraft();
        var added = recipients.Emails.ToList();
        if (added.Count == 0) return;
        // async void：沒預期的例外在這裡接住，寫在對話框裡；信箱放回欄位
        try
        {
            recipients.Clear();
            error = null;
            Rebuild();
            added = await host.Controller.AddShareRecipients(meetingId, added);
            recipients.AddEmails(added);
            Rebuild();
        }
        catch (Exception e)
        {
            Log.Error($"add share recipients failed: {e.GetType().Name}");
            Ui.Guard(() =>
            {
                recipients.AddEmails(added);
                ShowError(e.Message);
            });
        }
    }

    // MARK: DEBUG

    /// <summary>控制通道：信箱放進欄位（同打字後按 Enter）</summary>
    public void DebugAddEmails(IEnumerable<string> list)
    {
        recipients.AddEmails(list);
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
