using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Localization;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// 偵測會議的提醒、倒數（R81.3、R95、R110.3、R184）寫什麼、有哪些按鈕、數到什麼時候：錄音島和右下角的小視窗共用。
/// Prompt 是 null：定時停止的倒數；Deadline（UTC）是 null：一般的提醒，30 秒沒按就收起
/// </summary>
public sealed record PromptContent(MeetingDetector.Prompt? Prompt, string Message, List<PromptContent.Choice> Actions, DateTime? Deadline = null,
                                   Func<int, string>? Countdown = null)
{
    public sealed record Choice(string Id, string Title, Action Run);

    /// <summary>自己收起的時間：倒數的是到期限後 2 秒（倒數收起時 App 會先收）</summary>
    public DateTime Expires { get; } = Deadline?.AddSeconds(2) ?? DateTime.UtcNow.AddSeconds(30);

    /// <summary>現在該寫的字：倒數時是剩下的秒數</summary>
    public string Text => Deadline is DateTime d && Countdown is { } text ? text(Math.Max(0, (int)Math.Ceiling((d - DateTime.UtcNow).TotalSeconds))) : Message;

    public static PromptContent For(AppHost host, MeetingDetector.Prompt prompt)
    {
        var app = prompt.App;
        void Mute() => host.Detector.Mute(app.Id);
        void Record() => host.Controller.StartRecording(null, app.Id);
        switch (prompt)
        {
            case MeetingDetector.Prompt.Start:
                return new(prompt, L.F("%@ 正在開會，要開始錄音嗎？", app.Name),
                    [new("later", L.T("這次不用"), () => { }), new("mute", L.T("不要再提醒這個 app"), Mute), new("start", L.T("開始錄音"), Record)]);
            case MeetingDetector.Prompt.AutoStart:
                string Starting(int seconds) => L.F("%@ 正在開會，%lld 秒後開始錄音", app.Name, (long)seconds);
                void Then(Action action) { host.MeetingStart.Cancel(); action(); }
                return new(prompt, Starting(host.MeetingStart.Seconds),
                    [new("later", L.T("這次不用"), () => Then(() => { })), new("mute", L.T("不要再提醒這個 app"), () => Then(Mute)),
                     new("start", L.T("馬上開始"), () => Then(Record))], host.MeetingStart.Deadline, Starting);
            case MeetingDetector.Prompt.StartFailed:
                return new(prompt, L.T("沒辦法開始錄音，打開拾音看原因"), [new("open", L.T("打開拾音"), () => IslandWindow.OpenShiyin(host, null))]);
            default:
                // 「繼續錄」「停止並轉錄」都取消倒數（R95）；「繼續錄」之後這場只提醒
                string Ending(int seconds) => L.F("會議好像結束了，%lld 秒後自動停止錄音", (long)seconds);
                var deadline = host.MeetingEnd.Deadline;
                return new(prompt, deadline is null ? L.T("會議好像結束了，要停止錄音嗎？") : Ending(host.MeetingEnd.Seconds),
                    [new("continue", L.T("繼續錄"), host.MeetingEnd.Continue), new("stop", L.T("停止並轉錄"), () => { host.MeetingEnd.Cancel(); host.Recorder.Stop(); })],
                    deadline, Ending);
        }
    }

    /// <summary>
    /// 定時停止的時間到了、倒數中（R110.3、M§84，同 Mac 的 showStopTimerPrompt）：「已到設定的時間，N 秒後停止錄音」，
    /// 「繼續錄」取消定時、「停止並轉錄」馬上停；沒在倒數是 null
    /// </summary>
    public static PromptContent? StopTimer(AppHost host)
    {
        var recorder = host.Recorder;
        return recorder.StopCountdown is not DateTime end ? null
            : new(null, IslandWindow.StopTimerText((int)recorder.StopCountdownSeconds),
                [new("continue", L.T("繼續錄"), () => recorder.SetStopTimer(null)), new("stop", L.T("停止並轉錄"), recorder.Stop)],
                end.ToUniversalTime(), IslandWindow.StopTimerText);
    }
}

/// <summary>
/// 錄音島關著、沒有通知權限時的提醒（同 Mac 的 MeetingPromptPanel）：不搶焦點的小視窗，右下角，30 秒後自己收起，倒數的到期限才收起。
/// 自動開始錄的倒數一律用它，不用通知：5 秒內要按得到按鈕（M§153.3）
/// </summary>
public sealed class MeetingPromptWindow : Window
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly StackPanel content;
    public PromptContent Shown { get; }
    public MeetingDetector.Prompt? Prompt => Shown.Prompt;

    public MeetingPromptWindow(PromptContent shown)
    {
        Shown = shown;
        Title = L.T("拾音");
        WindowPlacement.SetIcon(this);
        var message = Ui.Text(shown.Text, 14);
        var buttons = Ui.Row(8, [.. shown.Actions.Select((a, i) => (UIElement)Ui.Button(a.Title, () => Perform(a.Id), accent: i == shown.Actions.Count - 1))]);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        content = Ui.Column(12, message, buttons);
        content.VerticalAlignment = VerticalAlignment.Top;
        content.SizeChanged += (_, _) => Ui.Guard(Fit);
        Content = Ui.WindowBackground(new Border { Padding = new Thickness(Inset), Child = content });
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }
        timer.Tick += (_, _) => Ui.Guard(() =>
        {
            if (DateTime.UtcNow >= shown.Expires) Close();
            else if (message.Text != shown.Text) message.Text = shown.Text;
        });
        Closed += (_, _) => timer.Stop();
        // 使用者自己按 ✕、Alt+F4（程式的 Close() 不會觸發）：還沒開始錄的當成「這次不用」，不能關掉了還照樣開始錄。會議結束的倒數照舊跑完
        AppWindow.Closing += (_, _) => shown.Actions.FirstOrDefault(a => a.Id == "later")?.Run();
    }

    /// <summary>按其中一個按鈕（DEBUG 的 meetingaction 也走這裡）</summary>
    public void Perform(string id)
    {
        if (Shown.Actions.FirstOrDefault(a => a.Id == id) is not { } action) return;
        Close();
        action.Run();
    }

    const double Inset = 16;

    /// <summary>右下角、不搶焦點。寬度放得下英文的三個按鈕，高度照內容（字變大、換行時跟著長）</summary>
    public void Show()
    {
        WindowPlacement.FollowTheme(this);
        WindowCapture.Track(this);
        Place((int)(460 * WindowPlacement.Scale(this)), (int)(144 * WindowPlacement.Scale(this)));
        AppWindow.Show(activateWindow: false);
        timer.Start();
    }

    void Fit()
    {
        AppWindow.ResizeClient(new(AppWindow.ClientSize.Width, (int)Math.Ceiling((content.ActualHeight + Inset * 2) * WindowPlacement.Scale(this))));
        Place(AppWindow.Size.Width, AppWindow.Size.Height);
    }

    void Place(int width, int height)
    {
        var area = DisplayArea.Primary.WorkArea;
        var margin = (int)(20 * WindowPlacement.Scale(this));
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + area.Width - width - margin, area.Y + area.Height - height - margin, width, height));
    }
}
