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
public sealed class LiveAsk
{
    readonly AppHost host;
    long? flowMeeting;

    public LiveAsk(AppHost host, MainWindow window)
    {
        this.host = host;
        Flow = new AskFlow(host);
        Flow.Changed += () =>
        {
            Changed?.Invoke();
            // 已經停止錄音、在看這場時，會議頁的「提問」分頁換成回答
            if (!Flow.Busy) window.Refresh();
        };
    }

    /// <summary>錄音中的提問（M§136.4）：正在回答的卡片、失敗的那一題、停止時放回輸入框的問題</summary>
    public AskFlow Flow { get; }
    /// <summary>正在問的那場；沒在問是 null</summary>
    public long? MeetingId => Flow.Busy ? flowMeeting : null;
    /// <summary>最後一次問的那場（失敗、停止的那一題是哪一場）</summary>
    public long? FlowMeeting => flowMeeting;
    /// <summary>UI 執行緒發</summary>
    public event Action? Changed;
    /// <summary>建正在回答的卡片（LiveAskPanel 給：灰字說明、出處捲即時逐字稿、出字時跟著捲）</summary>
    public Func<AskRun, Action, StreamingCard>? CardFactory { get; set; }

    /// <summary>停止（R161.3，同 Mac 的 stopAsk）</summary>
    public void Stop() => Flow.Stop();

    /// <summary>送出（UI 執行緒）；能不能問由呼叫的地方先看過（LiveAskPanel.Send）。replacing：重新回答時換掉哪一題</summary>
    public void Submit(long id, string question, IReadOnlyList<Recorder.LiveLine> lines, long? replacing = null)
    {
        if (Flow.Busy) return;
        flowMeeting = id;
        Flow.Start(new AskRun { Question = question, Replacing = replacing }, (run, token) => host.Ask.AskLive(id, question, lines, token, run),
            (run, stop) => CardFactory?.Invoke(run, stop) ?? new StreamingCard(run.Question, null, run.StartedAt,
                () => L.F("正在用 %@ 回答…", host.Settings.Provider.ShortLabel()), stop, (panel, answer) => AskTab.AnswerBody(panel, answer, false, null, _ => { }, null)));
    }

    /// <summary>還在錄這場時重新回答錄音中問的那一題（用現在的即時逐字稿）</summary>
    public void Reanswer(Data.QuestionRecord record)
    {
        var r = host.Recorder;
        if (Flow.Busy || host.Ask.Busy || record.MeetingId is not long id || !r.IsRecording || r.MeetingId != id) return;
        Submit(id, record.Question, r.LiveLines, record.Id);
    }

    /// <summary>失敗的那一題按「重試」：還在錄那場才能重試</summary>
    public void Retry()
    {
        var r = host.Recorder;
        if (Flow.Failure is not { } failure || Flow.Busy || host.Ask.Busy || flowMeeting is not long id || !r.IsRecording || r.MeetingId != id) return;
        Flow.ClearFailure();
        Submit(id, failure.Run.Question, r.LiveLines, failure.Run.Replacing);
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
    readonly MainWindow window;
    readonly LiveAsk ask;
    readonly Action saveNotes;
    readonly Action<string> jump;
    public Grid Root { get; } = new() { RowSpacing = 8 };
    readonly StackPanel list = new() { Spacing = 12 };
    readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    // 輸入框、按鈕一直用同一個、不換位置（重畫時打到一半的字還在；同一個元件放進第二個地方 WinUI 會丟 0x800F1000）
    readonly TextBox input = new() { AcceptsReturn = false, TextWrapping = TextWrapping.Wrap };
    /// <summary>打到一半的字（R160.22）：跟會議頁的提問同一格，停止錄音後在會議頁接著打</summary>
    readonly AskDrafts.Field draft;
    readonly Button send;
    /// <summary>輸入框和送出疊在一起的那一格、它所在的輸入列（換主題時整格換新的，Restyle）</summary>
    Grid composer;
    readonly StackPanel bar;
    /// <summary>不看輸入框的字、送出能不能按（不能問、正在回答時不行）；空的另外看（AskComposer.Bind）</summary>
    bool sendAllowed;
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
    /// <summary>常用的問題（R162.4）：輸入框上面一排，點了直接問</summary>
    readonly FlowPanel quick = new() { Spacing = 6, LineSpacing = 6 };
    readonly List<(Button Button, Border Host, string Question)> quickButtons = [];
    readonly AskFollow follow = new();
    bool hasLines;
    int shownCount;
    /// <summary>上一次給顏色時的深淺色、對比主題（Ui.ThemeKey）：一直留著的輸入框、按鈕、問答換了主題要重新給（同會議頁每次重建）</summary>
    string? themeKey;
    /// <summary>這場錄音（最後一次錄的那場）；DEBUG 的 state 用</summary>
    public long? MeetingId { get; private set; }

    public LiveAskPanel(AppHost host, MainWindow window, LiveAsk ask, Action saveNotes, Action<string> jump)
    {
        this.host = host;
        this.window = window;
        this.ask = ask;
        this.saveNotes = saveNotes;
        this.jump = jump;
        input.PlaceholderText = L.T("問到目前為止的內容");
        draft = new AskDrafts.Field(host.Ask.Drafts, () => input.Text, text => input.Text = text);
        input.TextChanged += (_, _) => draft.Save();
        input.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { Send(); e.Handled = true; } };
        Reuse.RedrawsTextOnThemeChange(input);
        send = new Button();
        send.Click += (_, _) => Send();
        // 同會議頁的提問（R105.5）：「⋯」清除這場的問答紀錄
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(more, L.T("更多"));
        ToolTipService.SetToolTip(more, L.T("更多"));
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(Ui.DangerItem(L.T("清除問答紀錄…"), Clear, icon: null));
        more.Flyout = MenuLook.Apply(menu);
        reasonRow = Ui.Split(reasonIcon, reasonText, 4);
        reasonRow.Visibility = Visibility.Collapsed;
        scroll.Content = list;
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.Children.Add(scroll);
        // 右欄窄：輸入框獨佔一行、兩行起，送出是框內的 ↑（R154.8）
        composer = AskComposer.Wrap(input, send, 2);
        bar = Ui.Column(6, quick, reasonRow, composer);
        AskComposer.Bind(input, send, () => sendAllowed);
        Grid.SetRow(bar, 1);
        Root.Children.Add(bar);
        follow.Attach(scroll);
        // 正在回答的卡片（M§136.5）：灰字說明、出處捲即時逐字稿、出字時跟著捲
        ask.CardFactory = (run, stop) =>
        {
            var card = new StreamingCard(run.Question, Caption, run.StartedAt, () => L.F("正在用 %@ 回答…", host.Settings.Provider.ShortLabel()), stop,
                (panel, answer) => AskTab.AnswerBody(panel, answer, false, null, jump, null));
            card.Grew = () => follow.Follow(scroll, card.Root, list);
            return card;
        };
        ask.Changed += () => Ui.Guard(() =>
        {
            Rebuild();
            UpdateReason();
        });
    }

    static string Caption => L.T("根據即時逐字稿：錯字還沒校正、還沒分說話者");

    /// <summary>常用的問題的按鈕（主題換了重建，Pill 的顏色是建的時候給的）</summary>
    void BuildQuick()
    {
        quick.Children.Clear();
        quickButtons.Clear();
        foreach (var (label, question) in AskService.QuickQuestions)
        {
            var button = Sheet.Pill(label, compact: true, click: () => Send(question));
            var host = Ui.Reasoned(button, null, question);
            quickButtons.Add((button, host, question));
            quick.Children.Add(host);
        }
    }

    /// <summary>卡片的動作（R161.5）：重新回答用現在的即時逐字稿；刪除這一題</summary>
    AskCardActions Actions => new(record => ask.Reanswer(record), record =>
    {
        if (record.Id is not long id || ask.Flow.Run?.Replacing == id) return;
        host.Db.DeleteQuestion(id);
        Rebuild();
    }, () => Reason ?? (ask.Flow.Busy || host.Ask.Busy ? L.T("正在回答上一個問題") : null));

    /// <summary>
    /// 深淺色、對比主題換了（或第一次）：輸入框、按鈕重新給顏色，問答重建（卡片的底色是建的時候給的）。
    /// 要在換主題的當下做（右欄在我的筆記、這頁收著時也是，RecordingPanel 叫）：過了才換資源裡的顏色，框、送出的範本還拿著上一個主題的
    ///（淺色時看不到框、停用的送出是黑的，design-windows §11.90）
    /// </summary>
    public void Restyle()
    {
        var key = Ui.ThemeKey;
        if (key == themeKey) return;
        themeKey = key;
        // 常用問題整排重建：有焦點的那顆（用 Tab 移過去的；背景時上一次重建還沒還到的也算），焦點還給新的同一顆（design-windows §11.90）。
        // 在動輸入框之前讀：拆下輸入框時 WinUI 會把焦點移到別的地方
        var quickAt = -1;
        var quickFocus = FocusState.Unfocused;
        for (var i = 0; i < quickButtons.Count; i++)
        {
            var button = quickButtons[i].Button;
            var state = Reuse.ForgetPendingFocus(button) is var waiting && waiting != FocusState.Unfocused ? waiting : button.FocusState;
            if (state != FocusState.Unfocused && quickAt < 0) (quickAt, quickFocus) = (i, state);
        }
        // 上一個主題留下的覆寫先拿掉：對比主題時 Field、Pill 照平台的樣子、不覆寫，留著的話是淺色、深色的框和底（2026-12-05 虛擬機）
        input.Resources.Clear();
        send.Resources.Clear();
        send.ClearValue(FrameworkElement.StyleProperty);
        send.ClearValue(Control.BackgroundProperty);
        send.ClearValue(Control.ForegroundProperty);
        send.ClearValue(Control.BorderBrushProperty);
        // 輸入框、送出拿下來放進新的一格（同會議頁的 InputBar）：留在原地只換資源的話，收著時換了主題（對比主題關掉時會先後換兩次），
        // 屬性已經是新的、畫出來卻是上一次的框和底（深色時是淺色主題的，design-windows §11.90）。原本有焦點的（框或送出）照原本的方式還給它
        var inputFocus = input.FocusState;
        if (inputFocus != FocusState.Unfocused) Reuse.RestoreFocusWhenPlaced(window, input, inputFocus);
        else Reuse.RestoreFocusWhenPlaced(window, input, send.FocusState, () => send.IsEnabled ? send : input);
        var at = bar.Children.IndexOf(composer);
        composer.Children.Clear();
        composer = AskComposer.Wrap(input, send, 2);
        if (at >= 0) bar.Children[at] = composer;
        else bar.Children.Add(composer);
        Reuse.RestoreFocus(input);
        BuildQuick();
        if (quickAt >= 0 && quickAt < quickButtons.Count)
        {
            Reuse.RestoreFocusWhenPlaced(window, quickButtons[quickAt].Button, quickFocus);
            Reuse.RestoreFocus(quickButtons[quickAt].Button);
        }
        Ui.Borderless(more, Ui.Secondary);
        more.Padding = new Thickness(5, 4, 5, 4);
        more.MinWidth = 0;
        more.VerticalAlignment = VerticalAlignment.Center;
        if (MeetingId is not null) Rebuild();
    }

    /// <summary>換一場錄音：輸入框換成這一場的，重建問答</summary>
    public void Load(long id)
    {
        Restyle();
        if (MeetingId == id) return;
        MeetingId = id;
        draft.Show(id);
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
        sendAllowed = reason is null && ask.MeetingId is null && !host.Ask.Busy;
        AskComposer.Refresh(input);
        // 常用的問題：不能問、正在回答時停用，滑鼠提示寫原因（R162.4、R160.7）
        var blocked = reason ?? (ask.MeetingId is not null || host.Ask.Busy ? L.T("正在回答上一個問題") : null);
        foreach (var (button, holder, question) in quickButtons)
        {
            button.IsEnabled = blocked is null;
            Ui.SetReason(holder, blocked, question);
        }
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
        follow.Following = true;
        ask.Submit(id, text, r.LiveLines);
        return null;
    }

    void Clear()
    {
        // 確認開著時可能換了一場錄音：Rebuild 照現在這場重建
        if (MeetingId is long id) _ = Dialogs.ClearQuestions(window, host, id, Rebuild);
    }

    void Rebuild()
    {
        list.Children.Clear();
        if (MeetingId is not long id) return;
        var records = host.Db.Questions(id).Where(q => q.IsLive).ToList();
        var here = ask.FlowMeeting == id;
        var answering = here && ask.Flow.Busy;
        var failure = here ? ask.Flow.Failure : null;
        // 還沒出字就停止：問題放回輸入框（R161.3）
        if (here && ask.Flow.Restore is { } restore)
        {
            input.Text = restore;
            draft.Save();
            ask.Flow.Restore = null;
        }
        if (records.Count == 0 && !answering && failure is null)
            list.Children.Add(Ui.Text(L.T("問這場會議到目前為止說過的內容。回答根據即時逐字稿，點時間點就捲到那一句。"), Ui.C(13), color: Ui.Secondary));
        var last = records.LastOrDefault()?.Id;
        var blocked = Actions.Blocked();
        foreach (var record in records)
        {
            if (answering && ask.Flow.Run?.Replacing == record.Id && ask.Flow.Card is { } replacing) replacing.MoveTo(list);
            else if (failure is { } f && f.Run.Replacing == record.Id) list.Children.Add(AskCards.FailedCard(f.Run.Question, f.Message, ask.Retry, blocked));
            else list.Children.Add(AskTab.QuestionCard(record, null, jump, null, caption: Caption, actions: Actions, isLast: record.Id == last));
        }
        if (answering && ask.Flow.Run?.Replacing is null && ask.Flow.Card is { } card) card.MoveTo(list);
        else if (failure is { } f && f.Run.Replacing is null) list.Children.Add(AskCards.FailedCard(f.Run.Question, f.Message, ask.Retry, blocked));
        // 開始回答時捲到正在回答的卡片（之後出字時跟著捲）；多了一題時那一題的開頭捲到上面（同 Mac）
        if (answering && ask.Flow.Card is { } streaming && ask.Flow.Run?.Replacing is null)
        {
            scroll.UpdateLayout();
            follow.Follow(scroll, streaming.Root, list);
        }
        else if (records.Count != shownCount) ScrollToLatest();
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
