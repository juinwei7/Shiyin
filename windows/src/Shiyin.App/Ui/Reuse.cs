using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Shiyin.App;

/// <summary>
/// 重畫時一直用同一個元件（打到一半的輸入框、正在出字的回答卡片）：放進新的地方之前要先從上一個地方拿下來，
/// 同一個元件放進第二個地方 WinUI 會丟 0x800F1000。只看 <c>element.Parent</c> 不夠：上一個地方已經離開畫面（換到人物、詞彙）時
/// Parent 是 null，但它還在那裡面（2026-12-22 虛擬機：在「提問」切到人物再切回來，畫面停在人物頁、提問頁出不來）。
/// 所以放的時候記著放在哪
/// </summary>
public static partial class Reuse
{
    // 鍵還在時值也留著：上一個 Panel 的 C# 物件不會先被回收
    static readonly ConditionalWeakTable<FrameworkElement, Panel> holders = new();

    /// <summary>
    /// 一直留著的輸入框換深淺色後重畫字（design-windows §11.90）：輸入框建好、還沒放進過畫面就換了主題，之後才填字
    ///（錄音中換了深淺色，錄完帶著草稿回到會議頁的提問），Foreground 已經是新主題的，框裡的字卻照舊主題的顏色畫
    ///（深色換淺色後是白字），換字或點進去才會好（2026-12-23 虛擬機）。
    /// 試過沒用的：再設一次同一個筆刷、同色的新筆刷（值沒變不會重畫）、換了顏色在同一輪或下一輪就放回原本的
    ///（還沒畫過，裡面看到的前後是同一個顏色）。有用的：Foreground 換成看不出差別的另一個顏色（透明度少 1），畫面畫過之後
    ///（數兩次 Rendering，中間至少畫過一格）再放回原本的（沒設過就清掉，回到主題的顏色）。放回畫面、在畫面上換了主題時都這樣做一次。
    /// 呼叫的地方不要自己給 Foreground：給的是 Binding 這類的不換；換顏色的那兩格裡別人給了新的，留著不放回
    /// </summary>
    public static T RedrawsTextOnThemeChange<T>(T box) where T : TextBox
    {
        var busy = false;
        var again = false;
        void Redraw()
        {
            if (!box.IsLoaded) return;
            // 換顏色的那兩格裡又放回畫面、換了主題：做完再來一次（放回的是之前讀到的值）
            if (busy)
            {
                again = true;
                return;
            }
            var local = box.ReadLocalValue(Control.ForegroundProperty);
            if (local != DependencyProperty.UnsetValue && local is not Microsoft.UI.Xaml.Media.Brush) return;
            if (box.Foreground is not Microsoft.UI.Xaml.Media.SolidColorBrush current) return;
            var c = current.Color;
            var nudge = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(c.A > 0 ? (byte)(c.A - 1) : (byte)1, c.R, c.G, c.B));
            box.Foreground = nudge;
            busy = true;
            AfterFrames(2, () =>
            {
                try
                {
                    if (ReferenceEquals(box.ReadLocalValue(Control.ForegroundProperty), nudge))
                    {
                        if (local == DependencyProperty.UnsetValue) box.ClearValue(Control.ForegroundProperty);
                        else box.Foreground = (Microsoft.UI.Xaml.Media.Brush)local;
                    }
                }
                finally { busy = false; }
                if (!again) return;
                again = false;
                AfterFrames(2, Redraw);
            });
        }
        box.Loaded += (_, _) => AfterFrames(2, Redraw);
        box.ActualThemeChanged += (_, _) => { if (box.IsLoaded) AfterFrames(2, Redraw); };
        return box;
    }

    /// <summary>
    /// 第 count 次 CompositionTarget.Rendering 時做 action（Rendering 在每一格畫之前來，所以中間畫過 count - 1 格以上）。
    /// 這裡的例外 WinUI 不會走 UnhandledException、直接結束程式，用 Ui.Guard 接住
    /// </summary>
    static void AfterFrames(int count, Action action)
    {
        var frames = 0;
        void Rendering(object? sender, object e)
        {
            if (++frames < count) return;
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Rendering;
            Ui.Guard(action);
        }
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Rendering;
    }

    /// <summary>還沒還的焦點，以 anchor（等它放回畫面的那個元件）為鍵</summary>
    sealed class PendingFocus(Window window, Control anchor)
    {
        public Window Window = window;
        public readonly Control Anchor = anchor;
        public FocusState State;
        public Func<Control?>? Target;
        public bool Hooked;    // 等 anchor 的 Loaded
        public bool Waiting;   // 視窗在背景：等下一次啟用
        public long Since;     // 記下的時候（Environment.TickCount64）
        public Action? Cancel; // 不等了（等啟用時才有）
    }
    static readonly ConditionalWeakTable<Control, PendingFocus> pendingFocus = new();
    // 每個視窗只留最新的一筆在等：同一時間只有一個元件有焦點，後來記的才是使用者最後在的地方
    static readonly ConditionalWeakTable<Window, PendingFocus> waitingIn = new();

    /// <summary>
    /// 重建（換主題、文字大小、能不能問變了）之前有焦點的：放回畫面後還，照原本的方式（鍵盤的話焦點框照樣在）。原本沒有焦點的不搶
    ///（design-windows §11.90：會議頁換主題後焦點跑到「播放」，接著按空白鍵就開始播）。
    /// - 視窗是前景：anchor 放回畫面（Loaded）就還；同步放回去的地方放完叫 <see cref="RestoreFocus"/>，馬上還（中間按的鍵不會跑到別的元件上）。
    /// - 視窗在背景、或正在啟用（Activated 裡重建，activating）：這時 Focus 會把視窗叫到前面（2026-12-23 虛擬機：問所有會議在前面時主視窗重建，前景被搶走），
    ///   改成等下一次啟用時 WinUI 自己還焦點的那一下（GettingFocus，舊的是 null；元件已經不在了它會給「播放」），給完之後換成要還的那個。
    ///   鍵盤、程式、點標題列叫回來都會還；點的是別的元件就不還（焦點已經是點到的那個）。那一下給的是對話框裡的也不還
    /// </summary>
    /// <param name="anchor">等它放回畫面的元件（一直留著、搬進新一格的那個，或新建的那個）</param>
    /// <param name="state">原本的焦點方式；Unfocused 時不記，前一次重建還沒還完的繼續等（同一格連續重建兩次，第二次讀到的已經沒有焦點）</param>
    /// <param name="target">還的時候才決定給誰（重建後是新的一顆的送出：停用了就給框）；沒給是 anchor</param>
    public static void RestoreFocusWhenPlaced(Window window, Control anchor, FocusState state, Func<Control?>? target = null, bool activating = false)
    {
        if (state == FocusState.Unfocused) return;
        var p = pendingFocus.GetValue(anchor, a => new PendingFocus(window, a));
        (p.Window, p.State, p.Target, p.Since) = (window, state, target, Environment.TickCount64);
        if (p.Waiting) return;
        if (activating || !IsForeground(window))
        {
            WaitForActivation(p, activating);
            return;
        }
        if (p.Hooked) return;
        p.Hooked = true;
        void Loaded(object sender, RoutedEventArgs e)
        {
            anchor.Loaded -= Loaded;
            p.Hooked = false;
            Ui.Guard(() => RestoreFocus(anchor));
            // 放回畫面了還是還不了（停用、看不到）就不再等：不然之後別的重建放完叫 RestoreFocus，會把焦點拉過來
            if (!p.Waiting && pendingFocus.TryGetValue(anchor, out var now) && now == p) pendingFocus.Remove(anchor);
        }
        anchor.Loaded += Loaded;
    }

    /// <summary>
    /// 重建時換成新的元件（就地編輯框、常用問題每次重建都是新的）：舊的那個還沒還的焦點拿掉，回傳記下的焦點方式（沒有、過期了是 Unfocused），
    /// 呼叫的人改記在新的上。背景連續重建兩次時（對比主題關掉時會換兩次），第二次讀舊的 FocusState 是 Unfocused（它在背景放進畫面、從沒拿到焦點），只看它會還不回去
    /// </summary>
    public static FocusState ForgetPendingFocus(Control old)
    {
        if (!pendingFocus.TryGetValue(old, out var p)) return FocusState.Unfocused;
        var live = p.Waiting || Environment.TickCount64 - p.Since <= 2000;
        pendingFocus.Remove(old);
        p.Cancel?.Invoke();
        return live ? p.State : FocusState.Unfocused;
    }

    /// <summary>放回畫面了：現在就還（視窗在背景時改成等下一次啟用）；沒有要還的不做事</summary>
    public static void RestoreFocus(Control anchor)
    {
        if (!pendingFocus.TryGetValue(anchor, out var p) || p.Waiting) return;
        // 重建跟放回畫面在同一次重畫裡；記了兩秒還沒放回去的（那一頁之後才顯示）不還，不然之後切回來、別的重建放完時把焦點拉過去
        if (Environment.TickCount64 - p.Since > 2000)
        {
            pendingFocus.Remove(anchor);
            return;
        }
        if (!IsForeground(p.Window))
        {
            WaitForActivation(p, false);
            return;
        }
        if (TargetOf(p) is { } target && target.Focus(p.State)) pendingFocus.Remove(anchor);
    }

    static void WaitForActivation(PendingFocus p, bool activating)
    {
        var window = p.Window;
        if (waitingIn.TryGetValue(window, out var older) && older != p) older.Cancel?.Invoke();
        waitingIn.AddOrUpdate(window, p);
        p.Waiting = true;
        var activated = activating;
        DispatcherQueueTimer? timer = null;
        void Done()
        {
            p.Waiting = false;
            p.Cancel = null;
            if (pendingFocus.TryGetValue(p.Anchor, out var now) && now == p) pendingFocus.Remove(p.Anchor);
            if (waitingIn.TryGetValue(window, out var waiting) && waiting == p) waitingIn.Remove(window);
            window.Activated -= Activated;
            window.Closed -= Closed;
            FocusManager.GettingFocus -= Getting;
            timer?.Stop();
        }
        p.Cancel = Done;
        // WinUI 還焦點的那一下緊接在啟用之後；一秒內沒來（沒有要還的）就不等了，不會留到以後的哪一次
        void StartTimer()
        {
            timer ??= window.DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(1);
            timer.IsRepeating = false;
            timer.Tick -= Tick;
            timer.Tick += Tick;
            timer.Start();
        }
        void Tick(DispatcherQueueTimer sender, object args) => Done();
        void Activated(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated || activated) return;
            activated = true;
            StartTimer();
        }
        void Getting(object? sender, GettingFocusEventArgs e)
        {
            if (!activated || e.OldFocusedElement is not null) return;
            if (e.NewFocusedElement is not UIElement next || next.XamlRoot is null || next.XamlRoot != (window.Content as UIElement)?.XamlRoot) return;
            Done();
            if (InDialog(next)) return;
            // 這一下不能直接換（TrySetNewFocusedElement 回 false，2026-12-23 虛擬機）：等它給完、叫回來的那一下點擊也處理完（Low），
            // 焦點還在 WinUI 給的那個上（點的不是別的元件：標題列、空白的地方）才還。
            // 點的就是 WinUI 給的那個（「播放」）不還：它已經有焦點，不會再來一次 GettingFocus；Low 在按下、放開之間，這時拿走焦點按鈕會取消這一下
            var root = next.XamlRoot;
            var content = window.Content as UIElement;
            var pressedNext = false;
            PointerEventHandler pressed = (_, args) => pressedNext |= args.OriginalSource is DependencyObject source && Contains(next, source);
            content?.AddHandler(UIElement.PointerPressedEvent, pressed, true);
            window.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Ui.Guard(() =>
            {
                content?.RemoveHandler(UIElement.PointerPressedEvent, pressed);
                if (!pressedNext && ReferenceEquals(FocusManager.GetFocusedElement(root), next) && TargetOf(p) is { } target) target.Focus(p.State);
            }));
        }
        void Closed(object sender, WindowEventArgs e) => Done();
        window.Activated += Activated;
        window.Closed += Closed;
        FocusManager.GettingFocus += Getting;
        if (activating) StartTimer();
    }

    /// <summary>要還的元件：在這個視窗的畫面上、可以用；不然 null</summary>
    static Control? TargetOf(PendingFocus p)
    {
        var target = p.Target?.Invoke() ?? p.Anchor;
        return target.IsEnabled && Contains(p.Window.Content, target) ? target : null;
    }

    static bool Contains(UIElement? root, DependencyObject element)
    {
        for (DependencyObject? x = element; x is not null; x = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(x))
            if (ReferenceEquals(x, root)) return true;
        return false;
    }

    static bool InDialog(DependencyObject element)
    {
        for (DependencyObject? x = element; x is not null; x = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(x))
            if (x is ContentDialog) return true;
        return false;
    }

    static bool IsForeground(Window window) => GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(window);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    /// <summary>從上一個地方拿下來（沒放過就什麼都不做）</summary>
    public static T TakenOut<T>(T element) where T : FrameworkElement
    {
        if (element.Parent is Panel parent) parent.Children.Remove(element);
        if (holders.TryGetValue(element, out var holder))
        {
            holder.Children.Remove(element);
            holders.Remove(element);
        }
        return element;
    }

    /// <summary>已經放進 panel 了，記著</summary>
    public static T PlacedIn<T>(T panel, FrameworkElement element) where T : Panel
    {
        holders.AddOrUpdate(element, panel);
        return panel;
    }

    /// <summary>
    /// 換掉框裡的內容；已經是同一個就不動。再設一次同一個，WinUI 會拿下來再放回去：
    /// 裡面的清單捲回最上面（2026-12-22 虛擬機：逐字稿捲到一半，背景的工作做完重畫就跳回開頭）
    /// </summary>
    public static void Show(Border holder, UIElement? element)
    {
        if (!ReferenceEquals(holder.Child, element)) holder.Child = element;
    }

    /// <summary>
    /// 正在 root 裡的輸入框打字。輸入框拆下來再放回去會掉焦點、輸入法打到一半的字也會斷，後面打的字全部不見
    ///（2026-12-22 虛擬機：在「我的筆記」打字時，別場會議剛好轉錄完）：這時能不重畫就先不重畫
    /// </summary>
    public static bool IsTyping(FrameworkElement? root)
    {
        if (root is not { IsLoaded: true, XamlRoot: { } xaml } 
            || Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(xaml) is not { } box || box is not (TextBox or PasswordBox)) return false;
        for (var at = box as DependencyObject; at is not null; at = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(at))
            if (ReferenceEquals(at, root)) return true;
        return false;
    }

    /// <summary>從上一個地方拿下來、放進 panel 最後面</summary>
    public static void Move(FrameworkElement element, Panel panel)
    {
        panel.Children.Add(TakenOut(element));
        PlacedIn(panel, element);
    }
}

/// <summary>
/// 背景的事件要重畫 root、但使用者正在裡面打字：每 1.5 秒看一次，打完再畫。不在離開輸入框的當下畫，那時可能正按著按鈕，換掉它就按不到了
/// </summary>
public sealed class AfterTyping
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1.5) };

    public AfterTyping(Func<FrameworkElement?> root, Action repaint) => timer.Tick += (_, _) => Ui.Guard(() =>
    {
        if (Reuse.IsTyping(root())) return;
        timer.Stop();
        repaint();
    });

    public void Wait() { if (!timer.IsEnabled) timer.Start(); }
    public void Stop() => timer.Stop();
}

/// <summary>
/// 就地改一條的編輯框（<see cref="InlineEditor"/>）：同一條重畫時用同一個，打到一半的字才不會變回原本的（2026-12-22）。
/// 換了深淺色、文字大小時照新的樣子重建，字帶過去。存了、取消了要 Clear
/// </summary>
public sealed class KeptEditor<TKey> where TKey : struct
{
    TKey? key;
    (string Theme, double Scale) look;
    FrameworkElement? element;
    TextBox? box;
    Border? holder;

    /// <summary>框裡現在的字（換行是 \n，TextBox 自己用 \r）；沒有打開時是 null</summary>
    public string? Text => box?.Text.Replace('\r', '\n');

    /// <param name="build">拿打到一半的字（剛打開時是 null，用原文）建編輯框</param>
    public FrameworkElement Show(Window window, TKey item, Func<string?, (FrameworkElement Root, TextBox Box)> build)
    {
        var now = (Ui.ThemeKey, Ui.ContentScale);
        var same = box is not null && Nullable.Equals(key, item);
        // 剛打開、或拆下來之前焦點就在框裡（背景時重建過、還沒還到的也算）：放回去之後焦點還給它。使用者在別的地方打字時不搶
        var pending = box is not null ? Reuse.ForgetPendingFocus(box) : FocusState.Unfocused;
        var focus = !same || pending != FocusState.Unfocused || box!.FocusState != FocusState.Unfocused;
        if (holder is not null) holder.Child = null;
        if (!same || look != now)
        {
            (element, box) = build(same ? box!.Text : null);
            box.SelectionStart = box.Text.Length;
            (key, look) = (item, now);
        }
        // 視窗在背景時（設定視窗改文字大小）不叫到前面，等回來再還（Reuse.RestoreFocusWhenPlaced）
        if (focus) Reuse.RestoreFocusWhenPlaced(window, box!, FocusState.Programmatic);
        return holder = new Border { Child = element };
    }

    public void Clear()
    {
        if (holder is not null) holder.Child = null;
        (key, element, box, holder) = (null, null, null, null);
    }
}
