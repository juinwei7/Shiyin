using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services;

namespace Shiyin.App.Views;

/// <summary>待確認分頁（同 Mac 的 ReviewTab，R6）：每題可以回答或略過，送出後由整理工具依回答修正。
/// 是非題給「是」「不是」（R32）；最上面是說話者的題目（聲紋沒把握的、AI 猜的，R33），送出時直接改名字，不經過整理工具（M§27）。
/// 回答存在 ReviewDraft（M§31.2），跟紀錄旁的就地回答（R41.2）共用同一份</summary>
public sealed class ReviewTab
{
    readonly AppHost host;
    readonly MainWindow window;
    readonly ReviewDraft draft;
    MeetingDetail? detail;

    public ReviewTab(AppHost host, MainWindow window, ReviewDraft draft)
    {
        this.host = host;
        this.window = window;
        this.draft = draft;
    }

    List<MeetingNotes.ReviewItem> Items => detail?.Notes?.ReviewItems ?? [];
    /// <summary>列出來的題號：修正中的題目不列（R41.3、M§31.2），題號照紀錄裡的順序，送出時對得上</summary>
    List<int> ShownIndexes => Enumerable.Range(0, Items.Count).Where(i => detail?.RevisingReviewItems.Contains(i) != true).ToList();
    List<SpeakerNaming.Suggestion> SpeakerItems => detail?.SpeakerSuggestions.OrderBy(p => p.Key).Select(p => p.Value).ToList() ?? [];
    MeetingLanguage Language => detail?.Meeting.MeetingLanguage ?? MeetingLanguage.Zh;

    /// <summary>待確認的題目（R41.5、R44.2）：放在紀錄頂部「還有 N 題待確認」展開的地方（沒有待確認時那一條不會出現），
    /// 說明和「全部略過」在上面、題目在中間、註腳和「送出」在下面；沒有自己的捲動，跟著紀錄捲</summary>
    public FrameworkElement Embedded(MeetingDetail value)
    {
        detail = value;
        var speakerItems = SpeakerItems;
        var column = new StackPanel { Spacing = 22, Margin = new Thickness(0, 6, 0, 6) };
        // 同彈窗的按鈕、小一號（R106.4）
        // 明寫 id：字是「送出 N 題回答」，跟著題數變，靠字認的話會跟就地回答那張卡片的「送出」對到（design-windows §11.91）
        var submit = Reuse.Same(Sheet.Pill("", Sheet.Kind.Primary, compact: true, click: () => { draft.Submit(); window.Refresh(); }), "review.submit");
        var submitHost = Ui.Reasoned(submit, null);
        void UpdateSubmit()
        {
            submit.Content = draft.SubmitTitle();
            var busy = window.State.DetailStatus?.IsActive == true;
            submit.IsEnabled = draft.HasSomethingToSubmit && !busy;
            // 停用時寫原因（R160.7）
            Ui.SetReason(submitHost, ReviewRows.SubmitBlockedReason(busy, draft.HasSomethingToSubmit));
        }
        var shown = ShownIndexes;
        var intro = Ui.Text(shown.Any(i => Items[i].YesNo) || speakerItems.Count > 0
            ? L.T("以下是整理時不確定的地方。按「是」「不是」或直接回答就好；看不懂或不重要的可以略過。")
            : L.T("以下是整理時不確定的地方。直接回答就好；看不懂或不重要的可以略過。"), color: Ui.Secondary);
        // 全部略過（R41.5）：還沒回答的都標成略過，已經有回答的不動
        // 按了之後它就不能按了：焦點給「待確認 N 題」，不要給「送出」（再按一次空白鍵就全部送出）
        Button skipAll = null!;
        skipAll = Sheet.Pill(Ui.Button(L.T("全部略過"), () => Reuse.LeaveTo(column, "notes.review", InlineEditor.How(skipAll),
                () => { draft.SkipAllUnanswered(value); draft.Flush(); window.Refresh(); }),
            tooltip: L.T("還沒回答的題目都標成略過，送出後直接移除")), compact: true);
        skipAll.IsEnabled = draft.HasUnanswered(value);
        skipAll.VerticalAlignment = VerticalAlignment.Top;
        column.Children.Add(Ui.Bar(null, intro, skipAll, 12));
        foreach (var suggestion in speakerItems) column.Children.Add(SpeakerRow(value, suggestion, UpdateSubmit));
        foreach (var i in shown)
            column.Children.Add(ReviewRows.Question(i, value.ReviewNumber(i), Items[i], Language, draft, host.Player.IsLoaded ? s => host.Player.Seek(s) : null, window.Refresh, UpdateSubmit));
        UpdateSubmit();
        column.Children.Add(Ui.Bar(null, Ui.Text(Footnote(speakerItems.Count > 0), 13, color: Ui.Secondary), submitHost, 12));
        return column;
    }

    /// <summary>說話者的題目（R33.2）：「『說話者 3』是 weiwei 嗎？」，下面是原因；選「不是」可以挑最像的人或打名字，也可以不填。
    /// 略過的收成一行（R41.5）</summary>
    FrameworkElement SpeakerRow(MeetingDetail value, SpeakerNaming.Suggestion suggestion, Action updateSubmit)
    {
        var idx = suggestion.Speaker;
        var skipped = draft.SpeakerSkipped.Contains(idx);
        var current = value.Speakers.GetValueOrDefault(idx) ?? "";
        var question = Ui.Text(Language.Format("「%@」是%@嗎？", "Is “%@” %@?", "「%@」は%@ですか？", current, suggestion.Name), Ui.C(14), select: true);  // l10n-skip：會議語言的題目
        question.Language = Ui.ContentLanguage(Language);
        if (skipped) { question.Foreground = Ui.Secondary; question.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough; }
        var icon = new FontIcon { Glyph = "", FontSize = 14, Foreground = Ui.Speaker(idx), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) };
        if (skipped)
            return Ui.Bar(icon, question, ReviewRows.SkipButton(true, () => { draft.Set(() => draft.SpeakerSkipped.Remove(idx)); window.Refresh(); }, $"review.speaker:{idx}:{suggestion.Name}"), 10);
        var parts = Ui.Column(8, Ui.Bar(icon, question, null, 10));
        if (suggestion.Reason.Length > 0 || suggestion.Time.Length > 0)
        {
            var reason = Ui.Text(suggestion.Reason, Ui.C(13), color: Ui.Secondary);
            reason.Language = Ui.ContentLanguage(Language);
            var line = Ui.Bar(suggestion.Time.Length > 0 ? (FrameworkElement)Ui.Time(suggestion.Time, host.Player.IsLoaded ? s => host.Player.Seek(s) : null, size: Ui.C(13)) : null, reason, null, 6);
            line.Margin = new Thickness(22, 0, 0, 0);
            parts.Children.Add(line);
        }
        var choice = YesNoAnswer.Parse(draft.SpeakerAnswers.GetValueOrDefault(idx) ?? "", Language) ?? new YesNoAnswer((bool?)null);
        var skip = ReviewRows.SkipButton(false, () => { draft.Set(() => draft.SpeakerSkipped.Add(idx)); window.Refresh(); }, $"review.speaker:{idx}:{suggestion.Name}");
        var row = Ui.Bar(ReviewRows.YesNo(choice, yes => { draft.Set(() => draft.SpeakerAnswers[idx] = ReviewRows.Picked(yes, draft.SpeakerAnswers.GetValueOrDefault(idx), Language)); window.Refresh(); }, $"review.speaker:{idx}:{suggestion.Name}"), null, skip, 12);
        row.Margin = new Thickness(22, 0, 0, 0);
        parts.Children.Add(row);
        if (choice.IsYes == false)
        {
            var name = draft.Boxes.Show($"review.speaker:{idx}:{suggestion.Name}", L.T("是誰？（可以不填）"), () => ReviewRows.Correction(draft.SpeakerAnswers.GetValueOrDefault(idx), Language), text =>
            {
                draft.SpeakerAnswers[idx] = new YesNoAnswer(false, text).Text(Language);
                updateSubmit();
                draft.ScheduleSave();
            });
            var others = (value.SpeakerCandidates.GetValueOrDefault(idx) ?? []).Where(n => !string.Equals(n, suggestion.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            FrameworkElement? pick = null;
            if (others.Count > 0)
            {
                var menu = new MenuFlyout();
                foreach (var other in others)
                    menu.Items.Add(Ui.Item(other, () => { draft.Set(() => draft.SpeakerAnswers[idx] = new YesNoAnswer(false, other).Text(Language)); window.Refresh(); }));
                pick = new DropDownButton { Content = L.T("是…"), Flyout = menu };
            }
            var line = Ui.Bar(pick, name, null, 10);
            line.Margin = new Thickness(22, 0, 0, 0);
            parts.Children.Add(line);
        }
        return parts;
    }

    string Footnote(bool hasSpeakers)
    {
        var speakers = L.T("說話者的題目不會送給整理工具，送出後直接換名字。");
        if (Items.Count == 0) return speakers;
        var provider = host.Settings.Provider == LLMProvider.None ? "LLM" : host.Settings.Provider.Label();
        // 整理工具的名字放括號裡（同 Mac）：公司的伺服器叫「公司」，直接接在句子中間會變成「交給 公司 依答案…」。
        // 回答「是」跟略過一樣直接移除、不送整理工具（R41.4）：有是非題時要講清楚，不然會以為沒有修正（GitHub #52，同 Mac）
        var notes = Items.Any(i => i.YesNo)
            ? L.F("打字的回答、「不是」加上正確答案會交給整理工具（%@）修正會議紀錄；回答「是」和略過的題目直接移除，不用等。改錯了可以按「編輯」旁的「復原上一版」。", provider)
            : L.F("有回答的題目會交給整理工具（%@）依答案修正會議紀錄；略過的題目直接移除。改錯了可以按「編輯」旁的「復原上一版」。", provider);
        return hasSpeakers ? notes + " " + speakers : notes;
    }
}

/// <summary>一題待確認和就地回答的卡片（M§31.2）：紀錄頂部展開的待確認和紀錄旁共用（同 Mac 的 ReviewQuestionRow、InlineReviewCard）</summary>
public static class ReviewRows
{
    /// <summary>一題：題號、時間點、題目；是非題（R32）給「是」「不是」，選了「不是」才要填正確的答案；舊的草稿認不出來時照舊用輸入框。
    /// 略過的收成一行加「取消略過」（R41.5）。number 是畫面上的題號（修正中的題目不算，MeetingDetail.ReviewNumber）。
    /// refresh：整個畫面重畫（按鈕）；changed：只更新送出鈕（打字）</summary>
    /// <param name="idPrefix">按鈕的鍵（design-windows §11.91）：待確認那一頁和就地回答的卡片可能同時看得到同一題，各用各的</param>
    public static FrameworkElement Question(int index, int number, MeetingNotes.ReviewItem item, MeetingLanguage language, ReviewDraft draft,
                                            Action<double>? seek, Action refresh, Action changed, string idPrefix = "review.item")
    {
        var dismissed = draft.Dismissed.Contains(index);
        // 按鈕、輸入框以那一題為鍵（design-windows §11.91）：用題號的話，前面的題目修正完拿掉、後面往前移時，焦點會給了另一題的同一顆
        //（接著按空白鍵就略過、回答了沒看過的題目），打到一半的字會接到另一題
        var key = draft.KeyOf(index);
        var id = $"{idPrefix}:{key}";
        void Typed(string text)
        {
            draft.SetAnswer(key, text);
            changed();
            draft.ScheduleSave();
        }
        var question = Ui.Text(item.Question, Ui.C(14), select: true);
        question.Language = Ui.ContentLanguage(language);
        if (dismissed) { question.Foreground = Ui.Secondary; question.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough; }
        // 題目放中間那欄才會換行（放在橫的 StackPanel 裡不會換行，長的題目會被切掉）
        var lead = Ui.Row(10, Ui.Text($"{number}", Ui.C(14), bold: true, color: Ui.Signal, wrap: false), Ui.Time(item.Time, seek, size: Ui.C(13)));
        lead.VerticalAlignment = VerticalAlignment.Top;   // 題號、時間對齊題目的第一行
        if (dismissed)
            return Ui.Bar(lead, question, SkipButton(true, () => { draft.Set(() => draft.Dismissed.Remove(index)); refresh(); }, id), 10);
        var head = Ui.Bar(lead, question, null, 10);
        var skip = SkipButton(false, () => { draft.Set(() => draft.Dismissed.Add(index)); refresh(); }, id);
        if (item.YesNo && YesNoAnswer.Parse(draft.Answers.GetValueOrDefault(index) ?? "", language) is { } choice)
        {
            var row = Ui.Bar(YesNo(choice, yes => { draft.Set(() => draft.SetAnswer(key, Picked(yes, draft.Answer(key), language))); refresh(); }, id), null, skip, 12);
            row.Margin = new Thickness(22, 0, 0, 0);
            var parts = Ui.Column(8, head, row);
            if (choice.IsYes == false)
            {
                var correction = draft.Boxes.Show(id, L.T("正確的是…（可以不填）"), () => Correction(draft.Answer(key), language),
                    text => Typed(new YesNoAnswer(false, text).Text(language)));
                correction.Margin = new Thickness(22, 0, 0, 0);
                parts.Children.Add(correction);
            }
            return parts;
        }
        var answer = draft.Boxes.Show(id, L.T("你的回答"), () => draft.Answer(key), Typed);
        var answerRow = Ui.Bar(null, answer, skip, 12);
        answerRow.Margin = new Thickness(22, 0, 0, 0);
        return Ui.Column(8, head, answerRow);
    }

    /// <summary>「不是」後面填的答案；沒填、不是「不是」的是空的</summary>
    public static string Correction(string? answer, MeetingLanguage language) => YesNoAnswer.Parse(answer ?? "", language)?.Correction ?? "";

    /// <summary>按了「是」「不是」之後的回答：選「是」就清掉填過的答案；「不是」留著現在填的（current），再按一次「不是」不會清掉</summary>
    public static string Picked(bool yes, string? current, MeetingLanguage language) => new YesNoAnswer(yes, yes ? "" : Correction(current, language)).Text(language);

    /// <summary>「是」「不是」兩個按鈕（M§27）；pick 之後由呼叫的人存草稿、重畫（「不是」才出現輸入框）</summary>
    /// <param name="id">那一題的鍵：每一題都有「是」「不是」，按了整個重畫後焦點給同一題的同一顆（design-windows §11.91）</param>
    public static FrameworkElement YesNo(YesNoAnswer choice, Action<bool> pick, string? id = null)
    {
        Microsoft.UI.Xaml.Controls.Primitives.ToggleButton Choice(string label, bool yes)
        {
            var button = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = label, IsChecked = choice.IsYes == yes, MinWidth = 56 };
            button.Click += (_, _) => pick(yes);
            return button;
        }
        var yesButton = Choice(L.T("是"), true);
        var noButton = Choice(L.T("不是"), false);
        if (id is not null)
        {
            Reuse.Same(yesButton, id + "/yes");
            Reuse.Same(noButton, id + "/no");
        }
        return Ui.Row(4, yesButton, noButton);
    }

    /// <summary>「略過」「取消略過」（R41.5）：不用勾選框，按了那題收成一行</summary>
    /// <param name="id">那一題的鍵：每一題都有一顆，略過、取消略過是同一個 id，按了之後焦點在同一題（design-windows §11.91）</param>
    public static FrameworkElement SkipButton(bool skipped, Action click, string? id = null)
    {
        var button = Ui.Link(skipped ? L.T("取消略過") : L.T("略過"), click);
        button.Foreground = Ui.Secondary;
        button.VerticalAlignment = VerticalAlignment.Top;
        if (id is not null) Reuse.Same(button, id + "/skip");
        return button;
    }

    /// <summary>「送出」不能按的原因（R160.7，同 Mac）：正在處理這場會議、還沒回答任何一題；能按時 null</summary>
    public static string? SubmitBlockedReason(bool busy, bool hasSomething) =>
        busy ? L.T("正在處理這場會議，完成後才能送出") : hasSomething ? null : L.T("先回答至少一題");

    /// <summary>就地回答（R41.2）：展開在那一條紀錄下面，列出對應的題目；「收合」「送出」，送出走同一份草稿</summary>
    /// <param name="idPrefix">按鈕的 id 前綴：人物檢視裡同一條待辦每張卡片都有，加上是哪一張（design-windows §11.91）</param>
    /// <param name="markerId">那一條的「？」：鍵盤按「收合」後焦點回到它，不然卡片不見後跑到「播放」</param>
    /// <param name="moreId">那一條的「⋯」：鍵盤按「送出」後焦點給它（「？」可能跟著不見）</param>
    public static FrameworkElement Card(MeetingDetail detail, IReadOnlyList<int> indexes, ReviewDraft draft, AppHost host, MainWindow window,
        string idPrefix, string markerId, string moreId)
    {
        FrameworkElement? card = null;
        void Leave(Control from, string to, Action act)
        {
            if (card is null) act();
            else Reuse.LeaveTo(card, to, InlineEditor.How(from), act);
        }
        var items = detail.Notes?.ReviewItems ?? [];
        var shown = indexes.Where(i => i >= 0 && i < items.Count).ToHashSet();
        var column = Ui.Column(12);
        // 只送這一條對到的題目（R41.2），題數也只算這幾題
        Button submit = null!, collapse = null!;
        submit = Reuse.Same(Sheet.Pill("", Sheet.Kind.Primary, compact: true, click: () =>
        {
            draft.Submit(shown);
            // 沒送成（還沒設定整理工具）時卡片還開著：焦點留在「送出」
            Leave(submit, draft.Expanded is null ? moreId : markerId + "/submit", window.Refresh);
        }), markerId + "/submit");
        collapse = Reuse.Same(Sheet.Pill(L.T("收合"), compact: true, click: () => Leave(collapse, markerId, () => { draft.Expanded = null; window.Refresh(); })), markerId + "/collapse");
        var submitHost = Ui.Reasoned(submit, null);
        void UpdateSubmit()
        {
            submit.Content = draft.SubmitTitle(shown);
            var busy = window.State.DetailStatus?.IsActive == true;
            submit.IsEnabled = draft.CanSubmit(shown) && !busy;
            // 停用時寫原因（R160.7）
            Ui.SetReason(submitHost, SubmitBlockedReason(busy, draft.CanSubmit(shown)));
        }
        foreach (var index in shown.Order())
            column.Children.Add(Question(index, detail.ReviewNumber(index), items[index], detail.Meeting.MeetingLanguage, draft, host.Player.IsLoaded ? s => host.Player.Seek(s) : null, window.Refresh, UpdateSubmit, idPrefix));
        UpdateSubmit();
        // 回答「是」不送整理工具（R41.4、GitHub #52）
        var note = shown.Any(i => items[i].YesNo)
            ? L.T("只送這一條的題目；打字的回答、「不是」加答案交給整理工具修正，回答「是」和略過的直接移除。")
            : L.T("只送這一條的題目；有回答的交給整理工具依答案修正，略過的直接移除。");
        var footer = Ui.Bar(null, Ui.Text(note, 12, color: Ui.Secondary),
            Ui.Row(8, collapse, submitHost), 12);
        column.Children.Add(footer);
        // 對比主題時沒有底色、一圈細框（Ui.Tinted）
        return card = Ui.Tinted(new Border { Child = column, Padding = new Thickness(14), CornerRadius = new CornerRadius(8), Margin = new Thickness(14, 0, 0, 0) },
            Ui.Tint(Ui.SignalColor, 0.07));
    }

    /// <summary>待確認的標記（R41.1、M§31.2）：這一條紀錄有幾題整理時不確定的地方，琥珀色跟側欄的「待確認 N 題」一樣；點了展開（同時一條），再點一次收合</summary>
    /// <param name="id">重建後認得出是同一顆（design-windows §11.91）：名字「待確認 N 題」跟著題數變，靠名字認的話會換到另一條</param>
    public static FrameworkElement? Marker(MeetingDetail detail, NoteItemRef r, ReviewDraft draft, MainWindow window, string id)
    {
        var count = detail.ReviewCountOf(r);
        if (count == 0) return null;
        var mark = MeetingLanguages.Ui("？", "?");
        var button = new Button
        {
            Content = count > 1 ? $"{mark}{count}" : mark, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Padding = new Thickness(count > 1 ? 6 : 0, 0, count > 1 ? 6 : 0, 0), MinWidth = 18, MinHeight = 18, Height = 18,
            CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Center,
        };
        // 對比主題：照平台的按鈕（按鈕的底色、字、框，滑過去反白）；琥珀的字和底不是系統色
        if (!Ui.HighContrast)
        {
            button.Foreground = Ui.Signal;
            button.BorderThickness = new Thickness(0);
            button.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Ui.Signal.Color) { Opacity = 0.16 };
        }
        ToolTipService.SetToolTip(button, count > 1 ? L.F("整理時有 %lld 題不確定的地方，點了就能回答", count) : L.T("整理時有一題不確定的地方，點了就能回答"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, L.F("待確認 %lld 題", count));
        button.Click += (_, _) => { draft.Expanded = draft.Expanded == r ? null : r; window.Refresh(); };
        return Reuse.Same(button, id);
    }
}
