using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// 從連結匯入（R135、M§99.4、design-windows §11.66，同 Mac 的 ImportLinkSheet）：貼上分享的網址，字改了 0.4 秒後解析、問伺服器是哪一場
/// （再改就取消上一次），先看預覽再按「匯入」
/// </summary>
public static class ImportLinkDialog
{
    /// <summary>DEBUG 的 importlinkstate：狀態（empty、waiting、invalid、loading、ready、failed）、預覽、錯誤；沒開是 null</summary>
    internal static System.Text.Json.Nodes.JsonObject? DebugState { get; private set; }

    public static async Task Show(MainWindow window, AppHost host, string text = "")
    {
        if (window.XamlRoot is null) return;
        var title = L.T("從連結匯入");
        var sheet = new SheetDialog(window, title);
        var box = Sheet.TextField(text, "https://…/s/…");  // l10n-skip
        var status = new StackPanel { Spacing = 6, MinHeight = 112 };
        var primary = Sheet.Pill(L.T("匯入"), Sheet.Kind.Primary);
        sheet.Form.Children.Add(Sheet.Header(title, sheet.Cancel,
            Sheet.Subtitle(L.T("貼上同事給你的分享網址（瀏覽器打開是網頁版的那一個），拾音先顯示是哪一場，再按「匯入」。"))));
        sheet.Form.Children.Add(Sheet.Labeled(L.T("網址"), box));
        sheet.Form.Children.Add(status);
        sheet.Form.Children.Add(Sheet.Buttons(null, Sheet.Pill(L.T("取消"), click: sheet.Cancel), primary));

        (EnterpriseShares.ShareLink Link, EnterpriseShares.Summary Summary)? ready = null, accepted = null;
        CancellationTokenSource? pending = null;

        void Set(string state, UIElement? content, (EnterpriseShares.ShareLink, EnterpriseShares.Summary)? value = null, string? message = null)
        {
            ready = value;
            primary.IsEnabled = value is not null;
            status.Children.Clear();
            if (content is not null) status.Children.Add(content);
            DebugState = new() { ["status"] = state, ["text"] = box.Text, ["message"] = message ?? "" };
            if (value is var (link, summary))
            {
                DebugState["title"] = summary.Title;
                DebugState["from"] = summary.From.Display;
                DebugState["link"] = new System.Text.Json.Nodes.JsonObject { ["server"] = link.Server.ToString().TrimEnd('/'), ["id"] = link.Id, ["token"] = link.Token ?? "" };
            }
        }
        UIElement Hint() => Ui.Text(L.T("連結的網址、通知信裡的網址都可以，整段訊息貼進來也行。"), 13, color: Ui.Secondary);
        UIElement Note(string glyph, string message) =>
            Ui.Row(8, new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Ui.Secondary, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) },
                   Ui.Text(message, 13, color: Ui.Secondary));

        async void Refresh(int delay)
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
                    Set("invalid", Note("", L.T("這不是拾音分享的網址：要是瀏覽器打開分享時，網址列上的那一個（…/s/…）。")));
                    return;
                }
                var hostName = EnterpriseServer.DisplayHost(pasted.Server);
                Set("loading", Ui.Row(8, new ProgressRing { Width = 16, Height = 16, IsActive = true }, Ui.Text(L.F("正在讀取 %@ 上的分享…", hostName), 13, color: Ui.Secondary)));
                var resolved = await host.Controller.ResolvePastedLink(pasted, cancel.Token);
                if (cancel.IsCancellationRequested) return;
                Set("ready", Preview(host, resolved.Link, resolved.Summary), resolved);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is EnterpriseException or HttpRequestException)
            {
                if (!cancel.IsCancellationRequested) Set("failed", Note("", e.Message), message: e.Message);
            }
        }

        void Accept()
        {
            if (ready is null) return;
            accepted = ready;
            sheet.Close();
        }
        box.TextChanged += (_, _) => Refresh(400);
        primary.Click += (_, _) => Accept();
        sheet.Submit = Accept;
        sheet.Primary = primary;
        sheet.Focus = box;
        Refresh(0);
        try { await sheet.Show(); }
        finally
        {
            pending?.Cancel();
            DebugState = null;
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
        if (host.Controller.PreviousImports(link.Id).Count > 0)
            column.Children.Add(Ui.Text(L.T("之前匯入過，匯入時會問要取代還是另存一份。"), 13, color: Ui.Secondary));
        var card = Ui.Card(column, 14);
        card.CornerRadius = new CornerRadius(10);
        AutomationProperties.SetName(card, summary.Title);
        return card;
    }

    /// <summary>「逐字稿、紀錄、錄音、我的筆記、參考文件」：分享帶了哪些內容（「與我分享」的預覽、「從連結匯入」）</summary>
    public static string ShareContentsText(EnterpriseShares.Contents contents)
    {
        var parts = new List<string> { L.T("逐字稿、紀錄") };
        if (contents.Audio) parts.Add(L.T("錄音"));
        if (contents.UserNotes) parts.Add(L.T("我的筆記"));
        if (contents.Documents) parts.Add(L.T("參考文件"));
        return string.Join(MeetingLanguages.Ui("、", ", "), parts);
    }
}
