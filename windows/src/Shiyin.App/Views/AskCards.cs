using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Shiyin.Data;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Notes;
using Shiyin.Services;

namespace Shiyin.App.Views;

/// <summary>
/// 一處提問（會議頁、問所有會議、錄音中）進行中的狀態（M§136.4、design-windows §11.83，同 Mac 的 askStream、askFailure、askRestore）：
/// 正在問的那一題和正在回答的卡片、失敗的那一題、還沒出字就停止時要放回輸入框的問題。Changed 在 UI 執行緒發（開始、結束、失敗、停止）
/// </summary>
public sealed class AskFlow(AppHost host)
{
    CancellationTokenSource? source;
    /// <summary>正在問的那一題；沒在問是 null</summary>
    public AskRun? Run { get; private set; }
    /// <summary>正在回答的卡片（只有它在出字時重畫）</summary>
    public StreamingCard? Card { get; private set; }
    /// <summary>回答失敗的那一題（R161.4）：留在畫面上、可以重試；不存進問答紀錄</summary>
    public (AskRun Run, string Message)? Failure { get; private set; }
    /// <summary>還沒出字就停止的問題（R161.3）：輸入框拿回去後清掉</summary>
    public string? Restore { get; set; }
    public bool Busy => source is not null;
    public event Action? Changed;

    /// <summary>notify：重畫時（AskTab.Show 裡）清掉不能再發 Changed，不然重畫裡又叫重畫</summary>
    public void ClearFailure(bool notify = true)
    {
        if (Failure is null) return;
        Failure = null;
        if (notify) Changed?.Invoke();
    }

    /// <summary>送出（UI 執行緒）。ask 在背景執行緒問；card 建正在回答的卡片（問題、開始的時間、停止）</summary>
    public async void Start(AskRun template, Func<AskRun, CancellationToken, Task> ask, Func<AskRun, Action, StreamingCard> card)
    {
        // async void：沒接到的例外會直接結束 app，最外層都接住
        try
        {
            if (source is not null) return;
            var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            var current = source = new CancellationTokenSource();
            AskRun? run = null;
            run = Run = new AskRun
            {
                Question = template.Question, Replacing = template.Replacing, Scope = template.Scope, Folder = template.Folder,
                Partial = answer => dispatcher.TryEnqueue(() => { if (Run == run) Ui.Guard(() => Card?.Update(answer)); }),
            };
            Failure = null;
            Restore = null;
            Card = card(run, Stop);
            Changed?.Invoke();
            try { await Task.Run(() => ask(run, current.Token)); }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (e is not (LLMException or HttpRequestException or IOException or TimeoutException)) Log.Error($"ask failed: {e.GetType().Name}");
                if (!current.IsCancellationRequested) Failure = (run, e.Message);
            }
            finally
            {
                if (Run == run)
                {
                    source = null;
                    Run = null;
                    Card?.Close();
                    Card = null;
                }
                current.Dispose();
                Changed?.Invoke();
            }
        }
        catch (Exception e) { Log.Error($"ask failed: {e.GetType().Name} 0x{e.HResult:X8}"); }
    }

    /// <summary>「停止」（R161.3）：已經出現的內容存成一題、標「已停止」；還沒出字時不留，問題放回輸入框</summary>
    public void Stop()
    {
        if (Run is not { } run || source is null) return;
        var saved = host.Ask.SaveStopped(run);
        if (saved is null)
        {
            AskService.Discard(run);
            if (run.Replacing is null) Restore = run.Question;
        }
        source.Cancel();
        source = null;
        Run = null;
        Card?.Close();
        Card = null;
        Changed?.Invoke();
    }
}

/// <summary>卡片上的動作（R161.5）：拷貝、重新回答、刪除這一題；Blocked 是重新回答不能按的原因（正在回答、整理工具不能用）</summary>
public sealed record AskCardActions(Action<QuestionRecord> Reanswer, Action<QuestionRecord> Delete, Func<string?> Blocked);

public static class AskCards
{
    /// <summary>拷貝（DEBUG 的 --set debugCaptureClipboard=YES 時不寫剪貼簿，存在 Captured 給 askcopy）</summary>
    public static void Copy(string text)
    {
#if DEBUG
        if (CaptureClipboard) { Captured = text; return; }
#endif
        Shiyin.App.Copy.Text(text);
    }

#if DEBUG
    public static bool CaptureClipboard { get; set; }
    public static string? Captured { get; set; }
#endif

    /// <summary>拷貝回答的純文字（同 Mac 的 AnswerContent.plainText）</summary>
    public static string PlainText(QuestionRecord record, Func<long, string?>? meetingTitle, Func<long, string?>? meetingDate) =>
        record.Decoded is { } answer ? new AskAnswerContent(answer, meetingTitle, meetingDate).PlainText : "";

    /// <summary>「⋯」和右鍵同一份（R100）：拷貝回答、拷貝問題、重新回答、分隔線、刪除這一題</summary>
    public static MenuFlyout Menu(QuestionRecord record, AskCardActions actions, Func<string> plainText)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => Ui.Guard(() =>
        {
            menu.Items.Clear();
            var blocked = actions.Blocked();
            menu.Items.Add(Ui.Item(L.T("拷貝回答"), () => Copy(plainText()), icon: Symbol.Copy));
            menu.Items.Add(Ui.Item(L.T("拷貝問題"), () => Copy(record.Question), glyph: ""));
            var again = Ui.Item(L.T("重新回答"), () => actions.Reanswer(record), blocked is null, Symbol.Refresh);
            if (blocked is not null) ToolTipService.SetToolTip(again, blocked);
            menu.Items.Add(again);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Ui.DangerItem(L.T("刪除這一題"), () => actions.Delete(record)));
        });
        return menu;
    }

    /// <summary>
    /// 卡片底列（R161.5）：停止過的灰字「已停止」、拷貝回答（按了換打勾 1.5 秒）、重新回答、「⋯」。visible 是 false 時透明、不能按、位置留著
    /// </summary>
    public static (FrameworkElement Row, Action<bool> SetVisible) Footer(QuestionRecord record, bool stopped, AskCardActions actions, Func<string> plainText)
    {
        var copy = Quiet(CopyGlyph, L.T("拷貝回答"));
        copy.Click += async (_, _) =>
        {
            Copy(plainText());
            copy.Content = Glyph(CheckGlyph, 14);
            await Task.Delay(1500);
            copy.Content = Glyph(CopyGlyph, 14);
        };
        var blocked = actions.Blocked();
        var again = Quiet("\uE72C", L.T("重新回答"));
        again.IsEnabled = blocked is null;
        again.Click += (_, _) => actions.Reanswer(record);
        var more = Quiet("\uE712", L.T("更多"));
        more.Flyout = Menu(record, actions, plainText);
        var buttons = Ui.Row(2, copy, Ui.Reasoned(again, blocked, L.T("重新回答")), more);
        var row = Ui.Row(6);
        if (stopped)
        {
            var label = Ui.Text(L.T("已停止"), Ui.C(12), color: Ui.Secondary);
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
        }
        row.Children.Add(buttons);
        void SetVisible(bool on)
        {
            buttons.Opacity = on ? 1 : 0;
            buttons.IsHitTestVisible = on;
        }
        return (row, SetVisible);
    }

    /// <summary>Segoe Fluent 的拷貝、打勾（拷貝之後換 1.5 秒）</summary>
    public const string CopyGlyph = "\uE8C8";
    public const string CheckGlyph = "\uE73E";

    /// <summary>灰色的細線圖示（同 Mac 的 13 點 light，不用 SymbolIcon 的 20 點）</summary>
    public static FontIcon Glyph(string glyph, double size) => new() { Glyph = glyph, FontSize = size, Foreground = Ui.Secondary };

    /// <summary>灰色、沒有框的小圖示按鈕（滑過才有淡底）</summary>
    static Button Quiet(string glyph, string name)
    {
        var button = Ui.Borderless(new Button { Content = Glyph(glyph, 14), Padding = new Thickness(6, 5, 6, 5) });
        ToolTipService.SetToolTip(button, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>回答失敗的那一題（R161.4）：問題、警示圖示加原因、「重試」（正在回答、整理工具不能用時停用寫原因）</summary>
    public static FrameworkElement FailedCard(string question, string message, Action retry, string? blocked)
    {
        var icon = new FontIcon { Glyph = "", FontSize = Ui.C(14), Foreground = Ui.Signal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        var reason = Ui.Text(message, Ui.C(13), color: Ui.Signal, select: true);
        var button = Sheet.Pill(L.T("重試"), compact: true, click: retry);
        button.IsEnabled = blocked is null;
        var panel = Ui.Column(10, Ui.Text(question, Ui.C(14), bold: true, select: true), Ui.Split(icon, reason, 6),
            Ui.Reasoned(button, blocked, L.T("再問一次")));
        return Ui.Tinted(new Border { Child = panel, Padding = new Thickness(14), CornerRadius = new CornerRadius(10) }, Ui.Subtle);
    }
}

/// <summary>
/// 正在回答的卡片（R161.1、R161.2、M§136.5）：問題、一半的回答（收到 Partial 時只重建這張卡片的內容）、
/// 底列「正在用 X 回答…（N 秒）」（第 2 秒起；出字後「正在回答…」）和「停止」
/// </summary>
public sealed class StreamingCard
{
    public Border Root { get; }
    readonly StackPanel body = Ui.Column(10);
    readonly TextBlock status;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DateTime started;
    readonly Func<string> phase;
    readonly Action<StackPanel, AskPrompt.Answer> fill;
    bool writing;
    /// <summary>一半的回答變長時（清單跟著捲）</summary>
    public Action? Grew { get; set; }

    /// <param name="phase">還沒出字時正在做什麼（「正在用 Claude 回答…」，問所有會議是兩段的字）</param>
    /// <param name="fill">把一半的回答排進卡片（同 QuestionCard 的回答內容）</param>
    public StreamingCard(string question, string? caption, DateTime started, Func<string> phase, Action stop, Action<StackPanel, AskPrompt.Answer> fill)
    {
        (this.started, this.phase, this.fill) = (started, phase, fill);
        status = Ui.Text("", Ui.C(13), color: Ui.Secondary);
        status.VerticalAlignment = VerticalAlignment.Center;
        var ring = new ProgressRing { IsActive = true, Width = 16, Height = 16 };
        var stopButton = Sheet.Pill(L.T("停止"), compact: true, click: stop);
        ToolTipService.SetToolTip(stopButton, L.T("停止回答，已經出現的內容會留下來"));
        var panel = Ui.Column(10, Ui.Text(question, Ui.C(14), bold: true, select: true));
        if (caption is not null) panel.Children.Add(Ui.Text(caption, Ui.C(12), color: Ui.Secondary));
        panel.Children.Add(body);
        panel.Children.Add(Ui.Bar(ring, status, stopButton, 8));
        Root = Ui.Tinted(new Border { Child = panel, Padding = new Thickness(14), CornerRadius = new CornerRadius(10) }, Ui.Subtle);
        timer.Tick += (_, _) => Ui.Guard(UpdateStatus);
        timer.Start();
        UpdateStatus();
    }

    public void Update(AskPrompt.Answer answer)
    {
        writing = true;
        body.Children.Clear();
        fill(body, answer);
        UpdateStatus();
        Grew?.Invoke();
    }

    public void UpdateStatus()
    {
        var seconds = (int)(DateTime.Now - started).TotalSeconds;
        var text = writing ? L.T("正在回答…") : seconds >= 2 ? phase() + L.F("（%lld 秒）", (long)seconds) : phase();
        if (status.Text != text) status.Text = text;
    }

    /// <summary>結束了：停掉計時</summary>
    public void Close() => timer.Stop();

    /// <summary>從上一個畫面拿下來（重畫時同一張卡片放進新的清單；放進第二個地方 WinUI 會丟 0x800F1000）</summary>
    public Border Detached()
    {
        if (Root.Parent is Panel old) old.Children.Remove(Root);
        return Root;
    }
}

/// <summary>
/// 回答出字時清單跟著捲（M§136.5）：卡片頂端捲到畫面最上面為止（還不夠高時捲到最下面）；使用者自己捲動（滾輪、觸控）過這一題就不跟
/// </summary>
public sealed class AskFollow
{
    public bool Following { get; set; } = true;

    public void Attach(ScrollViewer scroll)
    {
        scroll.PointerWheelChanged += (_, _) => Following = false;
        scroll.DirectManipulationStarted += (_, _) => Following = false;
    }

    public void Follow(ScrollViewer scroll, FrameworkElement card, Panel list)
    {
        if (!Following || !card.IsLoaded) return;
        scroll.UpdateLayout();
        var y = card.TransformToVisual(list).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        scroll.ChangeView(null, Math.Min(y, scroll.ScrollableHeight), null, true);
    }
}
