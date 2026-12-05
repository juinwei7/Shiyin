using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Services.Capture;

namespace Shiyin.App.Views;

/// <summary>
/// 錄音中提問的狀態（M§129、R154，同 Mac 的 AskTarget.live）：同時只問一題、可以取消。錄音畫面右欄的「提問」和會議頁的「提問」分頁
///（停止錄音後才回來的那一題）共用這一份。只在送出、回答回來、取消時發 Changed：提問不讓錄音畫面多重排（M§25）
/// </summary>
public sealed class LiveAsk(AppHost host, MainWindow window)
{
    CancellationTokenSource? source;
    /// <summary>正在問的那場；沒在問是 null</summary>
    public long? MeetingId { get; private set; }
    /// <summary>UI 執行緒發</summary>
    public event Action? Changed;

    /// <summary>取消（同 Mac 的 cancelAsk）</summary>
    public void Cancel() => source?.Cancel();

    /// <summary>送出（UI 執行緒）；能不能問由呼叫的地方先看過（LiveAskPanel.Send）</summary>
    public async void Submit(long id, string question, IReadOnlyList<Recorder.LiveLine> lines)
    {
        // async void：沒接到的例外會直接結束 app，最外層都接住
        try
        {
            if (source is not null) return;
            var current = source = new CancellationTokenSource();
            MeetingId = id;
            Changed?.Invoke();
            try { await Task.Run(() => host.Ask.AskLive(id, question, lines, current.Token)); }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (e is not (LLMException or HttpRequestException or IOException or TimeoutException)) Log.Error($"live ask failed: {e.GetType().Name}");
                if (!current.IsCancellationRequested) window.ShowError(e.Message);
            }
            finally
            {
                source = null;
                MeetingId = null;
                current.Dispose();
                Changed?.Invoke();
                // 已經停止錄音、在看這場時，會議頁的「提問」分頁換成回答
                window.Refresh();
            }
        }
        catch (Exception e) { Log.Error($"live ask failed: {e.GetType().Name} 0x{e.HResult:X8}"); }
    }
}

/// <summary>
/// 錄音畫面右欄的「提問」（M§129.1，同 Mac 的 LiveAskPanel）：這場錄音中問過的問答（新的在下面；每個回答的結論上方一行灰字說明根據即時逐字稿），
/// 還沒有問答時一段說明；下面輸入框、「提問」、有問答時「⋯」（清除問答紀錄）。不能問時輸入框停用、寫原因（整理工具的問題用警示的樣子）。
/// 出處點了把左邊的即時逐字稿捲過去（jump）。問答的清單只在換一場錄音、送出、回答回來、取消、清除時重建；
/// 錄音畫面每次更新只看「有沒有定稿的句子」變了沒（Recorder.HasLiveLines，第一句定稿時才變）
/// </summary>
public sealed class LiveAskPanel
{
    readonly AppHost host;
    readonly LiveAsk ask;
    readonly Action saveNotes;
    readonly Action<string> jump;
    public Grid Root { get; } = new() { RowSpacing = 8 };
    readonly StackPanel list = new() { Spacing = 12 };
    readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    // 輸入框、按鈕一直用同一個、不換位置（重畫時打到一半的字還在；同一個元件放進第二個地方 WinUI 會丟 0x800F1000）
    readonly TextBox input = new() { AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MaxHeight = 110 };
    readonly Button send;
    /// <summary>
    /// 「⋯」（清除問答紀錄）：放在右欄分頁那一列的右邊（RecordingPanel 放），不跟輸入框同一列。右欄只有 300 寬，
    /// 輸入框旁邊再放「⋯」時提示字會折成兩行（2026-12-05 虛擬機；Mac 放在「提問」旁邊）
    /// </summary>
    public Button More { get; } = new() { Content = new FontIcon { Glyph = "\uE712", FontSize = 14 }, Visibility = Visibility.Collapsed };
    Button more => More;
    bool shown;
    readonly FontIcon reasonIcon = new() { Glyph = "", FontSize = 12, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
    readonly TextBlock reasonText = Ui.Text("", 12);
    readonly Grid reasonRow;
    bool hasLines;
    int shownCount;
    /// <summary>上一次給顏色時的深淺色、對比主題（Ui.ThemeKey）：一直留著的輸入框、按鈕、問答換了主題要重新給（同會議頁每次重建）</summary>
    string? themeKey;
    /// <summary>這場錄音（最後一次錄的那場）；DEBUG 的 state 用</summary>
    public long? MeetingId { get; private set; }

    public LiveAskPanel(AppHost host, LiveAsk ask, Action saveNotes, Action<string> jump)
    {
        this.host = host;
        this.ask = ask;
        this.saveNotes = saveNotes;
        this.jump = jump;
        input.PlaceholderText = L.T("問到目前為止的內容");
        input.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { Send(); e.Handled = true; } };
        send = new Button { Content = L.T("提問") };
        send.Click += (_, _) => Send();
        // 同會議頁的提問（R105.5）：「⋯」清除這場的問答紀錄
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, L.T("更多"));
        ToolTipService.SetToolTip(more, L.T("更多"));
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(Ui.DangerItem(L.T("清除問答紀錄"), Clear, icon: null));
        more.Flyout = MenuLook.Apply(menu);
        reasonRow = Ui.Split(reasonIcon, reasonText, 4);
        reasonRow.Visibility = Visibility.Collapsed;
        scroll.Content = list;
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.Children.Add(scroll);
        var bar = Ui.Column(6, reasonRow, Ui.Bar(null, input, send, 8));
        Grid.SetRow(bar, 1);
        Root.Children.Add(bar);
        ask.Changed += () => Ui.Guard(() =>
        {
            Rebuild();
            UpdateReason();
        });
    }

    /// <summary>深淺色、對比主題換了（或第一次）：輸入框、按鈕重新給顏色，問答重建（卡片的底色是建的時候給的）</summary>
    void Restyle()
    {
        var key = Ui.ThemeKey;
        if (key == themeKey) return;
        themeKey = key;
        // 上一個主題留下的覆寫先拿掉：對比主題時 Field、Pill 照平台的樣子、不覆寫，留著的話是淺色、深色的框和底（2026-12-05 虛擬機）
        input.Resources.Clear();
        send.Resources.Clear();
        Sheet.Field(input);
        send.ClearValue(FrameworkElement.StyleProperty);
        send.ClearValue(Control.BackgroundProperty);
        send.ClearValue(Control.ForegroundProperty);
        send.ClearValue(Control.BorderBrushProperty);
        Sheet.Pill(send, Sheet.Kind.Primary);
        Ui.Borderless(more, Ui.Secondary);
        more.Padding = new Thickness(5, 4, 5, 4);
        more.MinWidth = 0;
        more.VerticalAlignment = VerticalAlignment.Center;
        if (MeetingId is not null) Rebuild();
    }

    /// <summary>換一場錄音：清掉打到一半的字，重建問答</summary>
    public void Load(long id)
    {
        Restyle();
        if (MeetingId == id) return;
        MeetingId = id;
        input.Text = "";
        shownCount = 0;
        hasLines = host.Recorder.HasLiveLines;
        Rebuild();
        UpdateReason();
    }

    /// <summary>主視窗重讀時（設定可能改了）：重新看能不能問</summary>
    public void Refresh()
    {
        Restyle();
        hasLines = host.Recorder.HasLiveLines;
        UpdateReason();
    }

    /// <summary>切到這一頁：重新看能不能問、捲到最新的問答</summary>
    public void Shown()
    {
        shown = true;
        Refresh();
        UpdateMore();
        ScrollToLatest();
    }

    /// <summary>切到我的筆記：分頁列的「⋯」收起來</summary>
    public void Hidden()
    {
        shown = false;
        UpdateMore();
    }

    void UpdateMore() => more.Visibility = shown && shownCount > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>錄音畫面更新時：有沒有定稿的句子變了才重新看（第一句定稿、新的錄音開始時）</summary>
    public void LinesChanged(bool has)
    {
        if (has == hasLines) return;
        hasLines = has;
        UpdateReason();
    }

    /// <summary>不能問的原因（DEBUG 的 state 另外算一次）</summary>
    public string? Reason => AskService.LiveUnavailableReason(host.Settings.LiveTranscription, hasLines, host.Ask.UnavailableReason);

    void UpdateReason()
    {
        var provider = host.Ask.UnavailableReason;
        var reason = AskService.LiveUnavailableReason(host.Settings.LiveTranscription, hasLines, provider);
        // 整理工具的問題同會議頁用警示的樣子（琥珀色＋圖示），其他是一般的灰字（同 Mac）
        var providerProblem = reason is not null && reason == provider;
        if (reasonText.Text != (reason ?? "")) reasonText.Text = reason ?? "";
        reasonText.Foreground = providerProblem ? Ui.Signal : Ui.Secondary;
        reasonIcon.Foreground = Ui.Signal;
        reasonIcon.Visibility = providerProblem ? Visibility.Visible : Visibility.Collapsed;
        reasonRow.Visibility = reason is null ? Visibility.Collapsed : Visibility.Visible;
        input.IsEnabled = reason is null;
        send.IsEnabled = reason is null && ask.MeetingId is null && !host.Ask.Busy;
    }

    /// <summary>
    /// 按「提問」（DEBUG 的 liveask 給 question）：不能問、空的、已經在問（這裡、會議頁、問所有會議）時回傳原因。
    /// 送出前先存我的筆記（同 Mac：切到提問時筆記的編輯器存檔），送出時讀一次即時逐字稿（已定稿的句子）
    /// </summary>
    public string? Send(string? question = null)
    {
        var text = (question ?? input.Text).Trim();
        var r = host.Recorder;
        if (MeetingId is not long id || !r.IsRecording || r.MeetingId != id) return "not recording";
        if (text.Length == 0) return "empty";
        if (ask.MeetingId is not null || host.Ask.Busy) return "busy";
        hasLines = r.HasLiveLines;
        UpdateReason();
        if (Reason is { } reason) return reason;
        if (question is null) input.Text = "";
        saveNotes();
        ask.Submit(id, text, r.LiveLines);
        return null;
    }

    void Clear()
    {
        if (MeetingId is not long id) return;
        host.Db.DeleteQuestions(id);
        Rebuild();
    }

    void Rebuild()
    {
        list.Children.Clear();
        if (MeetingId is not long id) return;
        var records = host.Db.Questions(id).Where(q => q.IsLive).ToList();
        var answering = ask.MeetingId == id;
        if (records.Count == 0 && !answering)
            list.Children.Add(Ui.Text(L.T("問這場會議到目前為止說過的內容，例如「剛剛決定了什麼？」「上線日期講到哪一天？」回答根據即時逐字稿，點時間點就捲到那一句。"),
                Ui.C(13), color: Ui.Secondary));
        foreach (var record in records)
            list.Children.Add(AskTab.QuestionCard(record, null, jump, null, caption: L.T("根據即時逐字稿：錯字還沒校正、還沒分說話者")));
        if (answering)
        {
            var cancel = Ui.Link(L.T("取消"), ask.Cancel);
            cancel.VerticalAlignment = VerticalAlignment.Center;
            var ring = new ProgressRing { IsActive = true, Width = 16, Height = 16 };
            list.Children.Add(Ui.Bar(ring, Ui.Text(L.F("正在用 %@ 回答…", host.Settings.Provider.ShortLabel()), Ui.C(13), color: Ui.Secondary), cancel));
        }
        // 回答中捲到最下面（「正在回答…」）；多了一題時那一題的開頭捲到上面（同 Mac）
        if (answering || records.Count != shownCount) ScrollToLatest();
        shownCount = records.Count;
        UpdateMore();
    }

    void ScrollToLatest()
    {
        scroll.UpdateLayout();
        var last = list.Children.LastOrDefault();
        // 錄音畫面不在主視窗上（看著別場會議）、這一頁收著時還沒排版，算不出位置：捲到最下面就好
        if (last is FrameworkElement { IsLoaded: true, ActualHeight: > 0 } card && ask.MeetingId != MeetingId)
        {
            var y = card.TransformToVisual(list).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            scroll.ChangeView(null, Math.Min(y, scroll.ScrollableHeight), null, true);
        }
        else scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
    }
}
