using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// 從網址匯入（R135、M§99.4、design-windows §11.66，同 Mac 的 ImportLinkSheet）：貼上分享的網址，字改了 0.4 秒後解析、問伺服器是哪一場
/// （再改就取消上一次），先看預覽再按「匯入」。密碼連結（R137.1）換成密碼欄位；只能看的分享（R137.2）主要按鈕換成「在網頁上看」。
/// 不是分享的網址當成影片、音檔的網址（R156、M§131、design-windows §11.78）：先同意使用說明、需要時下載 yt-dlp，再讀資訊預覽
/// </summary>
public static class ImportLinkDialog
{
    /// <summary>DEBUG 的 importlinkstate：狀態（empty、waiting、invalid、loading、ready、failed、password）、預覽、錯誤；沒開是 null</summary>
    internal static System.Text.Json.Nodes.JsonObject? DebugState { get; private set; }
    /// <summary>DEBUG 的 importlinkpassword：等於在密碼欄位輸入、按「確定」</summary>
    internal static Action<string>? DebugSubmitPassword { get; private set; }
    /// <summary>DEBUG 的 importlinkgo：等於勾「我了解並同意」再按「同意並繼續」，或在預覽按「匯入」（M§131.7）</summary>
    internal static Action? DebugGo { get; private set; }

    /// <param name="retrying">撤回同意後按「重新下載」打開的（R156.3）：按「匯入」重新下載這一場，不另外建一場</param>
    public static async Task Show(MainWindow window, AppHost host, string text = "", long? retrying = null)
    {
        if (window.XamlRoot is null) return;
        var title = L.T("從網址匯入");
        var sheet = new SheetDialog(window, title);
        var box = Sheet.TextField(text, "https://…");  // l10n-skip
        var status = new StackPanel { Spacing = 6, MinHeight = 112 };
        var primary = Sheet.Pill(L.T("匯入"), Sheet.Kind.Primary);
        primary.AllowFocusWhenDisabled = true;   // 按了「同意並繼續」、等查完變成「匯入」：焦點留著，不會跑到「取消」
        sheet.Form.Children.Add(Sheet.Header(title, sheet.Cancel,
            Sheet.Subtitle(L.T("貼上影片、音檔的網址，或同事給你的分享網址，拾音先顯示是什麼，再按「匯入」。"))));
        sheet.Form.Children.Add(Sheet.Labeled(L.T("網址"), box));
        sheet.Form.Children.Add(status);
        sheet.Form.Children.Add(Sheet.Buttons(null, Sheet.Pill(L.T("取消"), click: sheet.Cancel), primary));

        (EnterpriseShares.ShareLink Link, EnterpriseShares.Summary Summary)? ready = null, accepted = null;
        // 影片、音檔（R156）：預覽好的、按了「匯入」的、使用說明的勾選框、範本和語言
        (MediaLink Link, MediaInfo Info)? media = null;
        (MediaLink Link, MediaInfo Info, string Template, MeetingLanguage Language)? acceptedMedia = null;
        var needsConsent = false;
        CheckBox? consentBox = null;
        ComboBox? templateBox = null, languageBox = null;
        var templates = window.State.Templates;
        CancellationTokenSource? pending = null;
        // 要密碼的時候 Enter 送密碼（對話框自己先接住 Enter，密碼欄位收不到）
        Action? submitPassword = null;

        void Set(string state, UIElement? content, (EnterpriseShares.ShareLink, EnterpriseShares.Summary)? value = null, string? message = null,
                 (MediaLink, MediaInfo)? mediaValue = null)
        {
            ready = value;
            media = mediaValue;
            needsConsent = state == "needsConsent";
            if (state != "password") submitPassword = null;
            sheet.Primary = state == "password" ? null : primary;
            primary.IsEnabled = value is not null || mediaValue is not null;
            // 只能看（R137.2）：換成打開網頁版；使用說明（R156.3）：「同意並繼續」，勾了才能按
            primary.Content = needsConsent ? L.T("同意並繼續") : value is { Item2.ViewOnly: true } ? L.T("在網頁上看") : L.T("匯入");
            // 送出密碼後那一格就換掉了：焦點停在對話框上（查到了按 Enter 是「匯入」），不會跑到「取消」（design-windows §11.91）
            sheet.Repaint(status, () =>
            {
                status.Children.Clear();
                if (content is not null) status.Children.Add(content);
            });
            DebugState = new()
            {
                ["status"] = state, ["text"] = box.Text, ["message"] = message ?? "", ["primary"] = primary.Content as string ?? "",
                ["consented"] = MediaImport.Consented(host.Settings),
            };
            if (mediaValue is var (mediaLink, info))
            {
                DebugState["direct"] = mediaLink.Direct;
                DebugState["media"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["title"] = info.Title, ["site"] = info.Site, ["uploader"] = info.Uploader ?? "", ["duration"] = info.Duration ?? -1,
                    ["uploadDate"] = info.UploadDate ?? "",
                };
                DebugState["templateId"] = templates.ElementAtOrDefault(templateBox?.SelectedIndex ?? -1)?.Id ?? "";
            }
            if (value is var (link, summary))
            {
                DebugState["title"] = summary.Title;
                DebugState["from"] = summary.From.Display;
                DebugState["viewOnly"] = summary.ViewOnly;
                DebugState["link"] = new System.Text.Json.Nodes.JsonObject { ["server"] = link.Server.ToString().TrimEnd('/'), ["id"] = link.Id, ["token"] = link.Token ?? "" };
            }
        }
        UIElement Hint() => Ui.Text(L.T("連結的網址、通知信裡的網址都可以，整段訊息貼進來也行。"), 13, color: Ui.Secondary);
        // 用 Split：長的說明（伺服器、yt-dlp 的訊息）才會換行，Ui.Row 會切掉（design-windows §11.99）
        UIElement Note(string glyph, string message) =>
            Ui.Split(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) },
                     Ui.Text(message, 13, color: Ui.Secondary));

        // 密碼連結（R137.1）：預覽區換成密碼欄位；Enter 或「確定」帶密碼再查（密碼只在這個對話框，不存）
        UIElement PasswordPrompt(string hostName, bool wrong)
        {
            var field = new PasswordBox { PlaceholderText = L.T("密碼"), Width = 260, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(field, L.T("密碼"));
            var ok = Sheet.Pill(L.T("確定"), compact: true);
            ok.IsEnabled = false;
            void Submit()
            {
                if (field.Password.Length > 0) Refresh(0, field.Password);
            }
            field.PasswordChanged += (_, _) => ok.IsEnabled = field.Password.Length > 0;
            submitPassword = Submit;
            ok.Click += (_, _) => Submit();
            sheet.FocusOn(field);   // 查的時候可能切去找密碼了
            return Ui.Column(8,
                wrong ? Note("\uE7BA", L.T("密碼不對，再試一次。")) : Note("\uE72E", L.F("這個連結要密碼（%@）。請向分享的人要密碼。", hostName)),
                Ui.Row(8, field, ok));
        }

        // async void：沒接到的例外會直接結束 app（貼上的網址誰都做得出來）
        async void Refresh(int delay, string? secret = null)
        {
            try { await Lookup(delay, secret); }
            catch (Exception e) { Log.Error($"import link lookup failed: {e.GetType().Name} 0x{e.HResult:X8}"); }
        }

        async Task Lookup(int delay, string? secret)
        {
            pending?.Cancel();
            var cancel = pending = new CancellationTokenSource();
            var value = box.Text;
            if (value.Trim().Length == 0) { Set("empty", Hint()); return; }
            Set("waiting", Hint());
            try
            {
                if (delay > 0) await Task.Delay(delay, cancel.Token);
                if (EnterpriseShares.ParsePastedLink(value, host.Enterprise.AllowLocalHttp) is not { } pasted)
                {
                    // 看起來是分享的網址卻認不得（複製不完整、伺服器不是 https）：說明，不當成影片網址交給 yt-dlp
                    if (EnterpriseShares.LooksLikeShareLink(value))
                    {
                        var incomplete = EnterpriseShares.IncompleteShareLinkMessage;
                        Set("failed", Note("", incomplete), message: incomplete);
                        return;
                    }
                    if (MediaLink.Parse(value) is not { } link)
                    {
                        Set("invalid", Note("", L.T("找不到網址：請貼上拾音分享的網址，或影片、音檔的網址。")));
                        return;
                    }
                    await LookupMedia(link, cancel);
                    return;
                }
                var hostName = EnterpriseServer.DisplayHost(pasted.Server);
                Set("loading", Ui.Row(8, new ProgressRing { Width = 16, Height = 16, IsActive = true }, Ui.Text(L.F("正在讀取 %@ 上的分享…", hostName), 13, color: Ui.Secondary)));
                try
                {
                    var resolved = await host.Controller.ResolvePastedLink(pasted, secret, cancel.Token);
                    if (cancel.IsCancellationRequested) return;
                    Set("ready", Preview(host, resolved.Link, resolved.Summary), resolved);
                }
                catch (EnterpriseException e) when (AppController.NeedsPassword(e))
                {
                    if (cancel.IsCancellationRequested) return;
                    var wrong = e.ServerKind == "wrong_password" && secret is not null;
                    Set("password", PasswordPrompt(hostName, wrong), message: wrong ? "wrong" : "");
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                // 沒預期的例外也照「讀不到」寫在對話框裡（log 只寫型別）
                if (e is not (EnterpriseException or HttpRequestException or MediaImportException)) Log.Error($"import link lookup failed: {e.GetType().Name}");
                // 下載 yt-dlp 時的網路錯誤說成「網路連不上」（R156.9）；分享的錯誤照伺服器的訊息
                var why = e is EnterpriseException ? e.Message : MediaTool.Describe(e);
                if (!cancel.IsCancellationRequested) Set("failed", Note("", why), message: why);
            }
        }

        // 影片、音檔的網址（M§131.2～§131.4）：同意 → 需要時下載 yt-dlp → 讀資訊
        async Task LookupMedia(MediaLink link, CancellationTokenSource cancel)
        {
            if (!MediaImport.Consented(host.Settings)) { Set("needsConsent", ConsentView(link)); return; }
            var site = MediaLink.SiteName(link.Url);
            UIElement Loading() => Ui.Row(8, new ProgressRing { Width = 16, Height = 16, IsActive = true },
                Ui.Text(L.F("正在讀取 %@ 上的內容…", site), 13, color: Ui.Secondary));
            MediaInfo info;
            if (link.Direct)
            {
                // 直接的連結：標題用檔名（網址解碼），不先連線
                var name = Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(link.Url.AbsolutePath));
                info = new MediaInfo(name.Length == 0 ? site : name, Site: site);
            }
            else
            {
                var bar = new ProgressBar { Minimum = 0, Maximum = 100, IsIndeterminate = true, Foreground = Ui.Signal };
                if (MediaTool.IsInstalled(host.Paths, host.Settings)) Set("loadingMedia", Loading());
                else Set("installingTool", Ui.Column(8, Ui.Text(L.T("第一次使用，正在下載開源的下載工具 yt-dlp…"), 13, color: Ui.Secondary), bar));
                await MediaTool.EnsureReady(host.Http, host.Paths, host.Settings, cancel: cancel.Token, progress: (received, total) =>
                    window.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (total <= 0) return;
                        bar.IsIndeterminate = false;
                        bar.Value = received * 100.0 / total;
                    }));
                if (cancel.IsCancellationRequested) return;
                Set("loadingMedia", Loading());
                info = await MediaTool.Probe(host.Http, host.Paths, host.Settings, link.Url, cancel.Token);
            }
            if (cancel.IsCancellationRequested) return;
            if (info.IsPlaylist) { var why = L.T("這是播放清單或頻道：請貼其中一支影片的網址"); Set("failed", Note("", why), message: why); return; }
            if (info.IsLive) { var why = L.T("直播中、還沒開始的影片不能匯入"); Set("failed", Note("", why), message: why); return; }
            Set("media", MediaPreview(link, info), mediaValue: (link, info));
        }

        // 使用說明（R156.3）：四句分行，勾「我了解並同意」才能按「同意並繼續」
        UIElement ConsentView(MediaLink link)
        {
            consentBox = new CheckBox { Content = L.T("我了解並同意") };
            consentBox.Checked += (_, _) => primary.IsEnabled = true;
            consentBox.Unchecked += (_, _) => primary.IsEnabled = false;
            var column = Ui.Column(6, Ui.Text(L.T("從網址下載影片、音檔之前"), 14, bold: true));
            foreach (var line in new[]
            {
                L.T("下載的影片、音檔可能受著作權保護，網站的服務條款也可能不允許下載。"),
                L.T("只用在你有權使用的內容：自己的、公司內部的、取得授權的，或法律允許的合理使用。"),
                L.T("拾音只在這台電腦下載和處理，不會上傳或分享。"),
                L.T("是否有權下載由你自己判斷、自行負責。"),
            })
                column.Children.Add(Ui.Split(Ui.Text("•", 13, color: Ui.Secondary), Ui.Text(line, 13), 6));  // l10n-skip
            if (!link.Direct && !MediaTool.IsInstalled(host.Paths, host.Settings))
                column.Children.Add(Ui.Text(L.T("第一次使用會下載開源的下載工具 yt-dlp（約 22 MB）。"), 12, color: Ui.Secondary));
            column.Children.Add(consentBox);
            return column;
        }

        // 影片、音檔的預覽（R156.5）：標題、網站・上傳者・長度・日期，下面是範本、會議語言（網站預設「課堂／演講」）
        UIElement MediaPreview(MediaLink link, MediaInfo info)
        {
            var detail = new[]
            {
                info.Site, info.Uploader ?? "", info.Duration is double d ? L.Ui(TimeFormat.Duration((int)d, MeetingLanguages.Interface)) : "", info.UploadDate ?? "",
            }.Where(t => t.Length > 0);
            var card = Ui.Card(Ui.Column(6,
                Ui.Text(info.Title, 15, bold: true, maxLines: 2),
                Ui.Text(string.Join(" · ", detail), 13, color: Ui.Secondary),
                Ui.Text(L.T("只下載聲音，下載和轉錄都在這台電腦。"), 13, color: Ui.Secondary)), 14);
            card.CornerRadius = new CornerRadius(10);
            AutomationProperties.SetName(card, info.Title);
            // 重新下載時從那一場原本的範本、語言開始，不換成網站預設的（同 Mac，5.8.0 發版前的 code review）
            var original = retrying is long id ? host.Db.Meeting(id) : null;
            var preferred = original?.TemplateId ?? (link.Direct ? host.Settings.DefaultTemplate : "lecture");
            if (templates.All(t => t.Id != preferred)) preferred = host.Settings.DefaultTemplate;
            templateBox = Sheet.Combo(Ui.Combo(templates.Select(t => (t.Id, t.DisplayName())), preferred, _ => { }));
            languageBox = Sheet.Combo(Ui.Combo(MeetingLanguages.All.Select(l => (l, l.Name())), original?.MeetingLanguage ?? host.Settings.DefaultMeetingLanguage, _ => { }));
            ToolTipService.SetToolTip(languageBox, L.T("決定轉錄和會議紀錄用的語言"));
            return Ui.Column(14, card, Sheet.Pair(Sheet.Labeled(L.T("範本"), templateBox), Sheet.Labeled(L.T("會議語言"), languageBox)));
        }

        void Accept()
        {
            if (needsConsent)
            {
                if (consentBox?.IsChecked != true) return;
                MediaImport.SetConsent(host.Settings, true);
                Log.Info("media import consent accepted");
                Refresh(0);
                return;
            }
            if (media is var (mediaLink, mediaInfo))
            {
                var template = templates.ElementAtOrDefault(templateBox?.SelectedIndex ?? -1)?.Id ?? host.Settings.DefaultTemplate;
                acceptedMedia = (mediaLink, mediaInfo, template, MeetingLanguages.All[Math.Max(0, languageBox?.SelectedIndex ?? 0)]);
                sheet.Close();
                return;
            }
            if (ready is not { } value) return;
            // 只能看（R137.2）：打開網頁版（貼上的那個網址；shiyin://share 的換成 /s/<代碼>）
            if (value.Summary.ViewOnly)
            {
                _ = Windows.System.Launcher.LaunchUriAsync(value.Link.WebUrl);
                sheet.Close();
                return;
            }
            accepted = ready;
            sheet.Close();
        }
        box.TextChanged += (_, _) => Refresh(400);
        DebugSubmitPassword = value => Refresh(0, value);
        DebugGo = () =>
        {
            if (needsConsent && consentBox is not null) consentBox.IsChecked = true;
            Accept();
        };
        primary.Click += (_, _) => Accept();
        sheet.Submit = () => { if (submitPassword is { } send) send(); else Accept(); };
        sheet.Primary = primary;
        sheet.Focus = box;
        Refresh(0);
        try { await sheet.Show(); }
        finally
        {
            pending?.Cancel();
            DebugState = null;
            DebugSubmitPassword = null;
            DebugGo = null;
        }
        if (acceptedMedia is var (link, info, templateId, language))
        {
            if (retrying is long meetingId) host.Controller.RetryDownload(meetingId, link, templateId, language);
            else if (host.Controller.ImportMedia(link, info, templateId, language, window.State.CurrentFolder) is long created) window.State.Select(created);
            return;
        }
        if (accepted is var (acceptedLink, acceptedSummary)) await window.ImportFromLink(acceptedLink, acceptedSummary);
    }

    /// <summary>預覽卡：標題、誰分享・日期・長度、帶了哪些內容、大小・來自哪台伺服器（同 Mac）</summary>
    static Border Preview(AppHost host, EnterpriseShares.ShareLink link, EnterpriseShares.Summary summary)
    {
        var first = new[]
        {
            L.F("%@ 分享", summary.From.Display), summary.Meeting?.MeetingDate ?? "",
            summary.Meeting?.DurationSeconds is int seconds ? L.Ui(TimeFormat.Duration(seconds, MeetingLanguages.Interface)) : "",
        }.Where(t => t.Length > 0);
        var second = new[] { Shiyin.Services.Capture.Recorder.ByteCount(summary.Bytes), L.F("來自 %@", EnterpriseServer.DisplayHost(link.Server)) };
        var column = Ui.Column(6,
            Ui.Text(summary.Title, 15, bold: true, maxLines: 2),
            Ui.Text(string.Join(" · ", first), 13, color: Ui.Secondary),
            Ui.Text(L.F("內容：%@", ShareContentsText(summary.Contents)), 13, color: Ui.Secondary),
            Ui.Text(string.Join(" · ", second), 13, color: Ui.Secondary));
        if (summary.ViewOnly)
            column.Children.Add(Ui.Text(L.T("分享的人設定只能看，不能匯入；可以在網頁上看紀錄、逐字稿、聽錄音。"), 13, color: Ui.Secondary));
        else if (host.Controller.PreviousImports(link.Id).Count > 0)
            column.Children.Add(Ui.Text(L.T("之前匯入過，匯入時會問要取代還是另存一份。"), 13, color: Ui.Secondary));
        var card = Ui.Card(column, 14);
        card.CornerRadius = new CornerRadius(10);
        AutomationProperties.SetName(card, summary.Title);
        return card;
    }

    /// <summary>「逐字稿、紀錄、錄音、我的筆記、參考文件」：分享帶了哪些內容（「與我分享」的預覽、「從網址匯入」）</summary>
    public static string ShareContentsText(EnterpriseShares.Contents contents)
    {
        var parts = new List<string> { L.T("逐字稿、紀錄") };
        if (contents.Audio) parts.Add(L.T("錄音"));
        if (contents.UserNotes) parts.Add(L.T("我的筆記"));
        if (contents.Documents) parts.Add(L.T("參考文件"));
        return string.Join(MeetingLanguages.Ui("、", ", "), parts);
    }
}
