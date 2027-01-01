using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Shiyin.App;

/// <summary>
/// 一塊內容整塊重畫時的焦點（對話框、設定的一頁、整份紀錄的編輯器、詞彙表；design-windows §11.91）。每次都是新的元件，有焦點的那一顆被拆掉後 WinUI 把焦點給別的：
/// 對話框是後面的主視窗（Esc 關不掉、空白鍵按到後面）、設定是「搜尋設定」（接著打的字在搜尋）、編輯器是播放列（空白鍵跳去播）、詞彙表是「錄音」（空白鍵就開始錄音）。
/// 拆之前先停在 rest（外面那一層，不會換掉的），做完給新的同一顆（種類＋名字）、照原本的方式；停用了（等伺服器）、不見了、有好幾顆同名的就留在 rest，
/// 之後重畫時它回來了再給。視窗在背景時不給（會把視窗叫到前面），回到前面再給。主視窗的按鈕是 <see cref="Reuse.SameAll"/>
/// </summary>
public sealed class RepaintFocus
{
    /// <summary>還沒給出去的：新的那一顆怎麼找、原本的焦點方式、打到一半的字和游標、要不要捲到看得到</summary>
    sealed record Held(Func<Control?> Find, FocusState State, (string Text, int Start, int Length)? Typed = null, bool Reveal = false);

    readonly Window window;
    readonly UIElement rest;
    readonly Func<bool> closed;
    readonly Func<Control, Func<Control?>?>? item;
    Held? held;
    /// <summary>第幾次重畫：給之前又重畫了的，前一次的不給</summary>
    int round;
    /// <summary>等視窗回到前面</summary>
    bool waiting;

    /// <param name="closed">關掉了（對話框）：不要再給</param>
    /// <param name="item">不是照名字認的（清單的一列照它的 id）：重畫之後怎麼找，不是這種的回 null</param>
    public RepaintFocus(Window window, UIElement rest, Func<bool>? closed = null, Func<Control, Func<Control?>?>? item = null)
    {
        this.item = item;
        this.window = window;
        this.rest = rest;
        this.closed = closed ?? (() => false);
        // 停在上面時沒有焦點框；離開了就不再是 Tab 會停的地方
        rest.UseSystemFocusVisuals = false;
        rest.LostFocus += (_, e) => Ui.Guard(() =>
        {
            if (ReferenceEquals(e.OriginalSource, rest) && rest.FocusState == FocusState.Unfocused) rest.IsTabStop = false;
        });
    }

    DependencyObject? Focused => rest.XamlRoot is { } xaml ? FocusManager.GetFocusedElement(xaml) as DependencyObject : null;

    /// <summary>現在有焦點的那一顆，重畫之後怎麼找；沒有名字、有好幾顆同名的（每一列的「移除」，少了一列之後會對到別列的）是 null</summary>
    public Func<Control?>? Remember() => Focused is Control now ? Finder(now) : null;

    Func<Control?>? Finder(Control control) =>
        item?.Invoke(control) is { } find ? find : Reuse.KeyOf(control) is { } key && ReferenceEquals(Reuse.FindKey(rest, key), control) ? () => Reuse.FindKey(rest, key) : null;

    /// <param name="content">會整塊換掉的那一塊（在 rest 裡）</param>
    /// <param name="next">做完要給誰（加了一列：它的輸入框），參數是按的時候的焦點方式，回 null 是停在 rest；沒給就是新的同一顆</param>
    public void Run(UIElement content, Action build, Func<FocusState, Control?>? next = null)
    {
        using var drawing = Services.FullCollections.Hold();   // 對話框、編輯器、詞彙表的整塊重畫都走這裡
        round++;
        var now = Focused;
        var state = FocusState.Programmatic;
        // 還停在 rest 上：上一次的還沒給
        if (!ReferenceEquals(now, rest))
        {
            // 選單正開著時焦點在它的選項上（另一個 popup），算打開它的那一顆；選取著網址這種文字時不是 Control，停在 rest 就好
            var inside = now is not null && Reuse.Contains(content, now);
            var from = inside ? now as Control : Reuse.OpenMenu(content);
            if (!inside && from is null)
            {
                build();   // 焦點不在要重畫的裡面（✕、搜尋、還沒打開）：不用動
                return;
            }
            if (from is { FocusState: not FocusState.Unfocused }) state = from.FocusState;
            held = from is not null && Finder(from) is { } same
                ? new(same, state, from is TextBox box ? (box.Text, box.SelectionStart, box.SelectionLength) : null) : null;
        }
        // 視窗在背景（邊上傳邊用別的 app、模型下載好了、換深淺色）：GetFocusedElement 照樣是原本的那一顆，但這時給焦點會把視窗叫到前面（2026-12-30 虛擬機）
        var front = Reuse.CanFocus(window);
        if (front) Park();
        try { build(); }
        finally
        {
            if (next is not null) held = next(state) is { } target ? new(() => target, state, Reveal: true) : null;
            if (front) GiveHeld();
            else if (Reuse.CanFocus(window))
            {
                // 在背景重建時 WinUI 自己把焦點給了別的，視窗算啟用了：回來時不會再通知，現在就給
                Park();
                GiveHeld();
            }
            else WaitForReturn();
        }
    }

    /// <summary>給這一顆（對話框打開時、資料回來才放進畫面的輸入框）；視窗在背景時等回到前面。select：輸入框全選</summary>
    public void To(Control target, bool select = false) => Reuse.WhenLoaded(target, () =>
    {
        if (closed()) return;
        round++;
        held = new(() => target, FocusState.Programmatic, select && target is TextBox box ? (box.Text, 0, box.Text.Length) : null, Reveal: true);
        if (!Reuse.CanFocus(window))
        {
            WaitForReturn();
            return;
        }
        Park();
        GiveHeld();
    });

    void Park()
    {
        rest.IsTabStop = true;
        rest.Focus(FocusState.Programmatic);
    }

    void GiveHeld()
    {
        if (held is not { } h || h.Find() is not { IsEnabled: true } target) return;
        var mine = round;
        Reuse.WhenLoaded(target, () =>
        {
            // 這中間又重畫了、使用者自己移走了：不給
            if (closed() || round != mine || !target.IsEnabled || !Reuse.Contains(rest, target) || !ReferenceEquals(Focused, rest)) return;
            // 這中間切到別的地方了
            if (!Reuse.CanFocus(window))
            {
                WaitForReturn();
                return;
            }
            // 給原本那一顆：使用者捲到哪就停在哪（背景的事件重畫時，那一顆捲到外面了不能捲回去）
            if (!h.Reveal && rest is ScrollViewer { BringIntoViewOnFocusChange: true } scroll)
            {
                scroll.BringIntoViewOnFocusChange = false;
                scroll.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Ui.Guard(() => scroll.BringIntoViewOnFocusChange = true));
            }
            if (h.Typed is { } typed && target is TextBox box && box.Text == typed.Text) box.Select(typed.Start, typed.Length);
            if (target.Focus(h.State)) held = null;
        });
    }

    /// <summary>
    /// 視窗在背景時重畫過：回到前面再給。拆掉的那一刻 WinUI 換了別的（對話框的話可能在後面的主視窗裡），回到前面時它給那一個，這一下不能直接換掉（§11.90）：
    /// 等它給完、叫回來的那一下點擊也處理完（Low）。點的就是現在有焦點的（按鈕、輸入框）：照使用者點的
    /// </summary>
    void WaitForReturn()
    {
        if (waiting) return;
        waiting = true;
        void Activated(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) return;
            Stop();
            Ui.Guard(Returned);
        }
        void Closed(object sender, WindowEventArgs e) => Stop();
        void Stop()
        {
            waiting = false;
            window.Activated -= Activated;
            window.Closed -= Closed;
        }
        window.Activated += Activated;
        window.Closed += Closed;
    }

    void Returned()
    {
        if (closed()) return;
        var mine = round;
        DependencyObject? pressed = null;
        PointerEventHandler press = (_, e) => pressed ??= e.OriginalSource as DependencyObject;
        // 對話框在自己的 popup 裡，不在 window.Content 底下
        UIElement[] layers = window.Content is { } main && !Reuse.Contains(main, rest) ? [rest, main] : [window.Content ?? rest];
        foreach (var layer in layers) layer.AddHandler(UIElement.PointerPressedEvent, press, true);
        var settled = false;
        var timer = window.DispatcherQueue.CreateTimer();
        // WinUI 給焦點的那一下緊接在啟用之後；沒來（沒有要給的）就不等了
        timer.Interval = TimeSpan.FromMilliseconds(300);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Settle();
        FocusManager.GettingFocus += Getting;
        timer.Start();

        void Getting(object? sender, GettingFocusEventArgs e)
        {
            if (e.OldFocusedElement is null) Settle();
        }
        void Settle()
        {
            if (settled) return;
            settled = true;
            FocusManager.GettingFocus -= Getting;
            timer.Stop();
            window.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Ui.Guard(() =>
            {
                foreach (var layer in layers) layer.RemoveHandler(UIElement.PointerPressedEvent, press);
                if (closed()) return;
                if (pressed is not null && Focused is UIElement now && Reuse.Contains(now, pressed))
                {
                    if (round == mine) held = null;
                    return;
                }
                // 又切走了：下次回來再給
                if (!Reuse.CanFocus(window))
                {
                    WaitForReturn();
                    return;
                }
                Park();
                GiveHeld();
            }));
        }
    }
}
