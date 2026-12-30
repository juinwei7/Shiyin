using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Shiyin.App;

/// <summary>
/// 重建時焦點給新的同一顆（design-windows §11.91）：會議頁、人物頁很多按鈕是每次重畫都新建的（會議頁上方那排、提示條、紀錄的每一條、
/// 逐字稿的每一句、提問的卡片、就地編輯框的按鈕），有焦點的那顆被拆掉時 WinUI 把焦點移到「播放」（接著按空白鍵就開始播）。
/// 建的時候給每一顆一個 id（<see cref="Same{T}"/>、<see cref="SameAll"/>）；有焦點的那顆被拆掉時，等這次重建做完，焦點給 id 一樣的新的那顆、照原本的方式；
/// 滑鼠點的例外，給「播放」（<see cref="PlayId"/>，空白鍵是播放／暫停）。
/// 視窗在背景時拆掉的（焦點這時是 null），等 WinUI 啟用時重新給焦點的那一下再換（同 <see cref="RestoreFocusWhenPlaced"/>）。
/// 一直留著、重建時搬進新一格的輸入框照舊用 RestoreFocusWhenPlaced（要看打到一半的字、送出能不能按），這裡不給 id
/// </summary>
public static partial class Reuse
{
    /// <summary>
    /// id 記在元件上（WinUI 那邊的屬性），不用 C# 物件當鍵的表：一般的 WinUI 元件（new Button()）在 C# 這邊只是包裝，沒有 C# 的東西參照它時
    /// 會被收掉，下次從 WinUI 拿到的是新的包裝，表裡的 id 就不見了（2026-12-24 虛擬機：會議頁上方的「分享」「匯出」啟動後就認不出來；
    /// 「⋯」沒事是因為它自己的事件處理參照著它）。第一次用到才註冊（要在 WinUI 起來之後、介面的執行緒）
    /// </summary>
    static DependencyProperty SameIdProperty => sameIdProperty ??= DependencyProperty.RegisterAttached("SameId", typeof(string), typeof(Reuse), new PropertyMetadata(null));
    static DependencyProperty? sameIdProperty;
    static bool sameHooked;

    /// <summary>一個視窗（以視窗的內容為鍵）現在有焦點的那一顆有 id 時：它、它被拆掉時改給哪個 id、原本的焦點方式</summary>
    sealed class Holding
    {
        /// <summary>
        /// 強參照：背景時拆掉的，要等到下一次啟用才看得到（可能幾分鐘後），弱參照的話中間 GC 收掉就認不出它被拆了。
        /// 每個視窗只留最後一顆，換焦點就放掉
        /// </summary>
        public Control? Element;
        public string? TargetId;
        public FocusState State;
        /// <summary>
        /// 焦點真的停在它上面過：按的就是它、Tab 過去的、LeaveTo 指定的、之後輪到過一次（High、GotFocus）它還有焦點。
        /// 拆除途中路過的不算：沒有 id 的那個（輸入框、可以選字的段落）被拆掉時，焦點一路跳過舊頁裡有 id 的按鈕，從那顆開始的話
        /// 焦點會給了使用者沒去過的那顆（「拷貝這一段」，接著按空白鍵就蓋掉剪貼簿）
        /// </summary>
        public bool Settled;
    }
    static readonly ConditionalWeakTable<UIElement, Holding> holding = new();

    /// <summary>
    /// 視窗裡最後一次按下的地方：按到的那一個和它往上每一層，按下的那一下記（之後的重建會把拆掉的那顆裡面拆開，再往上找就找不到了）。
    /// 按鈕按下時就拿焦點（焦點先移、這裡後收到），分頁的項目放開時才拿（這裡先收到、焦點後移），兩邊都要看
    /// </summary>
    sealed class Press
    {
        public List<DependencyObject> Path = [];
        public long Tick;
    }
    static readonly ConditionalWeakTable<UIElement, Press> presses = new();

    /// <summary>焦點的一次移動：舊的（啟用視窗時是 null）、那時舊的往上每一層（舊的在視窗裡的話）、新的、方向、焦點方式</summary>
    sealed record FocusMove(DependencyObject? Old, List<DependencyObject>? OldPath, DependencyObject New, FocusNavigationDirection Direction, FocusState State)
    {
        public long Tick { get; } = Environment.TickCount64;
        /// <summary>
        /// 按的就是新的那顆。要在移動的那一下看：重建做完時被拆掉的那顆裡面已經拆開了（分頁的項目拆下來後，按到的那段字往上找不到它，12/24 虛擬機）
        /// </summary>
        public bool Pressed { get; set; }
        /// <summary>
        /// 這次的事做完時（High）舊的還在原地：程式、方向鍵移過去的，不是拆掉造成的。只在最後看不夠，接著的重建會把舊的也拆掉
        ///（方向鍵把「條列」換到「心智圖」，移完才重畫整頁：只在最後看的話會還給「條列」，選取跟著焦點又換回去）
        /// </summary>
        public bool Stayed { get; set; }
    }

    /// <summary>
    /// 有 id 的那顆失去焦點後的一連串移動，等重建做完（Low）再看該還給誰（<see cref="Wanted"/>）。每個視窗最多一筆，多久見 <see cref="Fresh"/>。
    /// 不能在移動的那一下判斷：拆的那一下舊的常常還算在畫面裡（ContentControl 換內容、Children.Clear()、Border.Child = null 正在拆，
    /// 往上還找得到視窗、IsLoaded 也還是 true），一整頁拆掉時焦點一路往下跳好幾次，每一下看起來都還在（12/24 虛擬機量的）
    /// </summary>
    sealed class Burst(UIElement root, Control from, string fromId, FocusState fromState)
    {
        public readonly UIElement Root = root;
        public readonly Control From = from;
        public readonly string FromId = fromId;
        public readonly FocusState FromState = fromState;
        public readonly List<FocusMove> Moves = [];
        public readonly long Since = Environment.TickCount64;
        /// <summary>重建做完了（Detect 排的 Low 跑了）的時間：之後新的那顆還沒建好的話，再等一秒</summary>
        public long? Settled;
        /// <summary>上一次算出來要還的 id（還沒算過是 FromId）：新的那顆建好時（Same）再試</summary>
        public string? TargetId;
    }
    static readonly List<Burst> bursts = [];

    /// <summary>
    /// 重建後的同一顆：以 id 認（同一個視窗裡不能重複）。名字會跟著狀態變的（「待確認 3」「顯示全部 8 條」「收起」）、
    /// 要從別的地方指到它的（就地編輯關掉後回到那一條的「⋯」）、範本裡的（Expander 的展開鈕）用這個明寫；其他的用 <see cref="SameAll"/>
    /// </summary>
    public static T Same<T>(T control, string id) where T : Control
    {
        HookSame();
        control.SetValue(SameIdProperty, id);
        // 舊的先拆、新的後建：重建做完時（Low）還沒建好的，放進畫面時再試
        foreach (var burst in bursts.ToList())
            if (Fresh(burst) && (burst.TargetId ?? burst.FromId) == id) WhenLoaded(control, () => TryRestore(burst, control));
        return control;
    }

    static string? IdOf(DependencyObject element) => element.GetValue(SameIdProperty) as string;

    /// <summary>
    /// root 裡每一顆按鈕類的（按鈕、超連結、下拉按鈕、分割按鈕（匯出；不是 ButtonBase）、分頁的項目、下拉選單、開關）照「種類＋名字（無障礙名稱，沒有就是按鈕上的字）」給 id，
    /// 已經給過的（<see cref="Same{T}"/> 明寫的）不動。同一個 root 裡同名的不給：用「第幾個」認的話，原本那顆不見時（按了「不用」「略過」，那一項收起來）
    /// 會對到下一項的同名按鈕，焦點默默落在沒碰過的按鈕上，接著按空白鍵就按了它；一項一顆的要以那一項為鍵明寫。
    /// 只走程式建的那幾層（Panel、Border、內容、SelectorBar 的項目），範本裡的不算
    /// </summary>
    public static void SameAll(DependencyObject? root, string prefix)
    {
        var found = new List<(Control Control, string Key)>();
        void Visit(DependencyObject? node)
        {
            switch (node)
            {
                case null: return;
                case Panel panel:
                    foreach (var child in panel.Children) Visit(child);
                    return;
                case Border border:
                    Visit(border.Child);
                    return;
                case Viewbox box:
                    Visit(box.Child);
                    return;
                case UserControl user:
                    Visit(user.Content);
                    return;
                case SelectorBar bar:
                    foreach (var item in bar.Items) Visit(item);
                    return;
            }
            // 之前給過的（一直留著的）也算進同名裡：新的那顆跟它同名時不給，不然兩顆同一個 id
            if (node is Control control && (control is ButtonBase or SplitButton or SelectorBarItem or ComboBox or ToggleSwitch)
                && (IdOf(control) is not { } given || given.StartsWith(prefix + "/", StringComparison.Ordinal)))
                found.Add((control, $"{control.GetType().Name}:{NameOf(control)}"));
            if (node is Expander expander) Visit(expander.Header as DependencyObject);
            if (node is ContentControl content) Visit(content.Content as DependencyObject);
        }
        Visit(root);
        foreach (var group in found.GroupBy(f => f.Key, StringComparer.Ordinal))
            if (group.Count() == 1 && IdOf(group.First().Control) is null) Same(group.First().Control, $"{prefix}/{group.Key}");
    }

    /// <summary>整塊重畫後的同一顆（<see cref="RepaintFocus"/>）：種類＋名字（沒有就是欄位的標題）；都沒有的是 null</summary>
    public static string? KeyOf(Control control)
    {
        var name = NameOf(control) is { Length: > 0 } text ? text : control switch
        {
            TextBox box => box.Header as string,
            PasswordBox box => box.Header as string,
            ComboBox box => box.Header as string,
            ToggleSwitch toggle => toggle.Header as string,
            _ => null,
        };
        return name is { Length: > 0 } ? $"{control.GetType().Name}:{name}" : null;
    }

    /// <summary>root 裡種類＋名字一樣的那一顆；有兩顆以上時不猜，回 null（同 <see cref="SameAll"/>）</summary>
    public static Control? FindKey(UIElement root, string key)
    {
        Control? found = null;
        foreach (var control in ControlsIn(root))
        {
            if (KeyOf(control) != key) continue;
            if (found is not null) return null;
            found = control;
        }
        return found;
    }

    /// <summary>root 裡 Tag 一樣的那一顆：名字會跟著狀態變的（模型的「下載」「暫停」「繼續下載」）</summary>
    public static Control? FindTag(UIElement root, string tag) => ControlsIn(root).FirstOrDefault(c => c.Tag is string t && t == tag);

    /// <summary>root 裡正開著選單的那一顆（下拉選單、按了跳出選單的按鈕）</summary>
    public static Control? OpenMenu(UIElement root) => ControlsIn(root).FirstOrDefault(c => c is ComboBox { IsDropDownOpen: true } or Button { Flyout.IsOpen: true });

    /// <summary>
    /// 使用者手上正有東西：按著滑鼠、按鈕按下去還沒放開、選單開著（含右鍵選單）。這時換掉 root 裡的元件，那一下就沒反應、選單被收掉
    /// </summary>
    public static bool InHand(UIElement root) =>
        GetAsyncKeyState(LeftButton) < 0 || GetAsyncKeyState(RightButton) < 0 || MenuOpen(root) || ControlsIn(root).Any(c => c is ButtonBase { IsPressed: true });

    /// <summary>選單開著：下拉選單、按鈕跳出的、右鍵的</summary>
    public static bool MenuOpen(UIElement root) => OpenMenu(root) is not null
        || root.XamlRoot is { } xaml && VisualTreeHelper.GetOpenPopupsForXamlRoot(xaml).Any(p => p.Child is MenuFlyoutPresenter or FlyoutPresenter);

    /// <summary>
    /// 手上正有東西時等放開、那一下做完再做。離開輸入框就存的：離開多半是因為點了別的，按下和放開之間換掉畫面，點的那一個就沒反應、接著打的字不見
    /// </summary>
    public static void WhenFree(UIElement root, Action action) => root.DispatcherQueue.TryEnqueue(() => Ui.Guard(() =>
    {
        if (!InHand(root))
        {
            action();
            return;
        }
        var timer = root.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(50);
        timer.Tick += (_, _) => Ui.Guard(() =>
        {
            if (InHand(root)) return;
            timer.Stop();
            root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Ui.Guard(action));
        });
        timer.Start();
    }));

    const int LeftButton = 1, RightButton = 2;

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);

    /// <summary>程式建的那幾層裡的控制項（Panel、Border、內容；範本裡的不算）：剛加進去、還沒排版的也找得到</summary>
    static IEnumerable<Control> ControlsIn(DependencyObject? node)
    {
        IEnumerable<DependencyObject?> children = node switch
        {
            Panel panel => panel.Children,
            Border border => [border.Child],
            Viewbox box => [box.Child],
            UserControl user => [user.Content],
            ContentControl content => [content.Content as DependencyObject],
            ListViewBase list => list.Items.OfType<DependencyObject>(),
            _ => [],
        };
        if (node is Control control) yield return control;
        foreach (var child in children)
            foreach (var inner in ControlsIn(child)) yield return inner;
    }

    static string NameOf(Control control) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(control) is { Length: > 0 } name ? name
        : control switch
        {
            ContentControl { Content: string text } => text,
            SelectorBarItem item => item.Text ?? "",
            _ => "",
        };

    /// <summary>
    /// 關掉 inside（就地編輯框：存了、取消了）時焦點在它裡面：拿掉之後焦點給 id 是 targetId 的那一顆（那一條的「⋯」），照 state。
    /// act 沒有拿掉 inside（正在整理、錄音中，框留著等能存）時照舊
    /// </summary>
    public static void LeaveTo(FrameworkElement inside, string? targetId, FocusState state, Action act)
    {
        if (targetId is null || inside.XamlRoot is not { Content: UIElement root } xaml || FocusManager.GetFocusedElement(xaml) is not Control focused || !Contains(inside, focused))
        {
            act();
            return;
        }
        HookSame();
        // 明說了焦點要給誰：還沒看完的那一筆不用看了。焦點在「儲存」（Tab 過去的、重建後還回來的）時點「取消」，按下那一下從「儲存」移過來就開了一筆，
        // 留著的話接下來拆掉時的跳動會併進那一筆，最後找的是已經不在的「取消」，焦點留在「播放」（12/24 虛擬機）
        bursts.RemoveAll(b => ReferenceEquals(b.Root, root));
        var h = holding.GetOrCreateValue(root);
        var before = (h.Element, h.TargetId, h.State, h.Settled);
        (h.Element, h.TargetId, h.State, h.Settled) = (focused, targetId, state, true);
        act();
        if (Contains(root, focused) && ReferenceEquals(h.Element, focused)) (h.Element, h.TargetId, h.State, h.Settled) = before;
    }

    /// <summary>播放列的「播放」：滑鼠點的按鈕被重建掉時焦點給它（<see cref="TryRestore"/>）</summary>
    public const string PlayId = "player.play";

    static Control? giving;

    /// <summary>
    /// 程式明給的焦點（還給新的同一顆、§11.90 還給輸入框、逐字稿關掉編輯框回到那一句、⌃F 到搜尋框）都從這裡給：這一下不是「從記著的那顆移走」，
    /// 不開新的一筆，還沒看完的那一筆也不用看了（同 <see cref="LeaveTo"/>）。不然拆掉時焦點最後落到的那顆（有 id、輪到過一次）會被當成起點，
    /// 緊接著的重建（存了之後馬上重畫一次、Changed 再重畫一次）又拆到它時，焦點從剛還好的那顆被搬走；或是還輸入框那一下併進還沒看完的那一筆，被拉出正在打字的框。
    /// 真的拿到了才算：對話框開著時給對話框外面的，對話框會取消這次移動，Focus 照樣回 true
    /// </summary>
    public static bool Give(Control target, FocusState state)
    {
        giving = target;
        bool ok;
        try { ok = target.Focus(state); }
        finally { giving = null; }
        if (!ok || target.XamlRoot is not { Content: UIElement root } xaml || FocusManager.GetFocusedElement(xaml) is not DependencyObject now || !Contains(target, now)) return ok;
        bursts.RemoveAll(b => ReferenceEquals(b.Root, root));
        var h = holding.GetOrCreateValue(root);
        if (now is Control given && IdOf(given) is { } id) (h.Element, h.TargetId, h.State, h.Settled) = (given, id, state, true);
        else (h.Element, h.TargetId, h.Settled) = (null, null, false);
        return true;
    }

    /// <summary>
    /// inside 要收起來了（按了就不見的「回到播放位置」），焦點還在它裡面就先給「播放」：放著的話 WinUI 給後面的下一個，
    /// 那是時間軸的議題，接著按空白鍵就跳到別的地方去了
    /// </summary>
    public static void LeaveToPlay(FrameworkElement inside)
    {
        if (inside.XamlRoot is not { Content: UIElement root } xaml || FocusManager.GetFocusedElement(xaml) is not Control focused || !Contains(inside, focused)) return;
        if (Find(root, PlayId, null) is { IsEnabled: true } play) Give(play, focused.FocusState);
    }

    /// <summary>element 在 root 裡面（往上找得到 root；拆下來的找不到）</summary>
    public static bool IsInside(UIElement root, DependencyObject element) => Contains(root, element);

    /// <summary>
    /// 還在等：重建還沒做完時（很重的重建、慢的電腦，Low 可能一秒多才輪到，12/24 虛擬機連換兩次字級 1.1 秒）最多十秒；
    /// 做完之後新的那顆一秒內要出現
    /// </summary>
    static bool Fresh(Burst burst) => burst.Settled is long settled ? Environment.TickCount64 - settled <= 1000 : Environment.TickCount64 - burst.Since <= 10_000;

    static void HookSame()
    {
        if (sameHooked) return;
        sameHooked = true;
        FocusManager.GotFocus += (_, e) => Ui.Guard(() => Track(e.NewFocusedElement));
        FocusManager.GettingFocus += (_, e) => Ui.Guard(() => Detect(e));
    }

    /// <summary>每個視窗記最後一次按下的地方（包括已經被按鈕處理掉的）：分辨焦點是使用者點過去的、還是拆掉造成的</summary>
    static void HookPresses(UIElement root)
    {
        if (presses.TryGetValue(root, out _)) return;
        var press = presses.GetOrCreateValue(root);
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) => Ui.Guard(() =>
        {
            if (args.OriginalSource is not DependencyObject source) return;
            (press.Path, press.Tick) = ([source, .. Ancestors(source)], Environment.TickCount64);
            // 按的就是有焦點的那顆：它是使用者要的（按鈕按下時才拿到焦點，GettingFocus 那時還不知道是按的）；
            // 原本用 Tab 過去的，這一下是滑鼠點的（已經有焦點，不會再來一次 GettingFocus）
            if (holding.TryGetValue(root, out var h) && h.Element is { } held && press.Path.Exists(x => ReferenceEquals(x, held)))
                (h.State, h.Settled) = (FocusState.Pointer, true);
            // 按下就拿焦點的（按鈕）：焦點剛移過去，記在那一下
            var burst = bursts.Find(b => ReferenceEquals(b.Root, root) && Fresh(b));
            if (burst is not null && burst.Moves[^1] is var last && press.Tick - last.Tick <= 200 && PressedOn(press, last.New, last.Old)) last.Pressed = true;
        })), true);
    }

    /// <summary>
    /// 按的是 next：按到的地方在 next 裡，而且比 old 更靠近按到的地方（按的是舊的那顆、拆掉後焦點跑到包著它的那一層，不算；
    /// 舊的包著新的（一列裡的按鈕）時按的是新的）
    /// </summary>
    static bool PressedOn(Press press, DependencyObject next, DependencyObject? old)
    {
        var i = press.Path.FindIndex(x => ReferenceEquals(x, next));
        if (i < 0) return false;
        var j = old is null ? -1 : press.Path.FindIndex(x => ReferenceEquals(x, old));
        return j < 0 || i < j;
    }

    /// <summary>
    /// 焦點到了哪一顆（GotFocus 是非同步的，比 GettingFocus 晚來）：有 id 的記著，沒有的清掉。平常 GettingFocus 已經記了，這裡補別的程式改過去的。
    /// 跑進彈出的選單、對話框時（不在視窗的內容裡）留著原本的：關掉時 WinUI 把焦點還給它，它被重建掉了才換成新的同一顆
    /// </summary>
    static void Track(DependencyObject? focused)
    {
        if (focused is not UIElement element || element.XamlRoot is not { Content: UIElement root } xaml || !Contains(root, element)) return;
        // 晚到的（焦點已經又移走了）不算
        if (!ReferenceEquals(FocusManager.GetFocusedElement(xaml), element)) return;
        var h = holding.GetOrCreateValue(root);
        // 同一顆：留著（LeaveTo 剛改了要給誰，晚到的 GotFocus 不能蓋掉）；它真的拿著焦點，算停過
        if (ReferenceEquals(h.Element, element))
        {
            h.Settled = true;
            return;
        }
        if (element is Control control && IdOf(control) is { } id) (h.Element, h.TargetId, h.State, h.Settled) = (control, id, control.FocusState, true);
        else (h.Element, h.TargetId, h.Settled) = (null, null, false);
    }

    /// <summary>
    /// 焦點要換到 next：記下這一下。從有 id 的那顆移走時開始一筆 <see cref="Burst"/>，之後的移動都記進去；等這次重建做完、
    /// 叫回視窗的那一下點擊也處理完（Low）再看（同 RestoreFocusWhenPlaced：這一下不能直接換）
    /// </summary>
    static void Detect(GettingFocusEventArgs e)
    {
        if (e.NewFocusedElement is not UIElement next || next.XamlRoot?.Content is not UIElement root || !Contains(root, next)) return;
        HookPresses(root);
        // 程式明給的：拿到了才記（Give）
        if (giving is { } target && Contains(target, next)) return;
        var h = holding.GetOrCreateValue(root);
        var (old, oldId, oldState, oldSettled) = (h.Element, h.TargetId, h.State, h.Settled);
        var from = e.OldFocusedElement as DependencyObject;
        // 放開時才拿焦點的（分頁的項目）：剛才按下的地方在新的那顆裡
        var pressed = presses.TryGetValue(root, out var press) && Environment.TickCount64 - press.Tick <= 1500 && PressedOn(press, next, from);
        // 焦點要到的那一顆現在就記：GotFocus 是非同步的，按下、放開連在一起時（觸控板輕點、UI Automation 的點擊）放開那一下的重建比它早。
        // 同一顆（啟用視窗時 WinUI 還給它）照舊；按的、Tab 過去的算停過，其他的等這次的事做完（High）還在它上面才算
        if (next is Control control && IdOf(control) is { } id)
        {
            if (!ReferenceEquals(h.Element, control))
            {
                (h.Element, h.TargetId, h.State, h.Settled) = (control, id, e.FocusState, pressed || e.Direction != FocusNavigationDirection.None);
                if (!h.Settled)
                    root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () => Ui.Guard(() =>
                    {
                        if (ReferenceEquals(h.Element, control) && root.XamlRoot is { } xaml && ReferenceEquals(FocusManager.GetFocusedElement(xaml), control)) h.Settled = true;
                    }));
            }
        }
        else (h.Element, h.TargetId, h.Settled) = (null, null, false);
        var move = new FocusMove(from, from is not null && Contains(root, from) ? Ancestors(from) : null, next, e.Direction, e.FocusState) { Pressed = pressed };
        void Record(Burst to)
        {
            to.Moves.Add(move);
            root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () => Ui.Guard(() => move.Stayed = InPlace(root, move)));
        }
        if (bursts.Find(b => ReferenceEquals(b.Root, root) && Fresh(b)) is { } waiting)
        {
            // 這次重建還沒做完：同一串
            if (waiting.Settled is null)
            {
                Record(waiting);
                return;
            }
            // 做完了、還在等新的那顆出現時又移動了（使用者點了別的、又一次重建）：那一筆不等了，這一下照新的看
            bursts.Remove(waiting);
        }
        // Tab、方向鍵是使用者自己移的：不用等。焦點只是路過的（拆除途中跳過去的）不算
        if (e.Direction != FocusNavigationDirection.None || old is null || oldId is null || !oldSettled || ReferenceEquals(old, next)) return;
        // 記著的那顆不是現在有焦點的（別的程式改過焦點）：不算
        if (from is not null && !ReferenceEquals(from, old) && Contains(root, from)) return;
        var burst = new Burst(root, old, oldId, oldState);
        Record(burst);
        bursts.RemoveAll(b => ReferenceEquals(b.Root, root) || !Fresh(b));
        bursts.Add(burst);
        root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Ui.Guard(() =>
        {
            burst.Settled = Environment.TickCount64;
            TryRestore(burst, null);
        }));
    }

    static List<DependencyObject> Ancestors(DependencyObject element)
    {
        var path = new List<DependencyObject>();
        for (var x = VisualTreeHelper.GetParent(element); x is not null; x = VisualTreeHelper.GetParent(x)) path.Add(x);
        return path;
    }

    /// <summary>
    /// 一路看下來使用者、程式要的是哪一顆：一開始是失去焦點的那顆。之後每一下，按的就是新的那顆、Tab／方向鍵、舊的還在原地沒動（程式給了別的）
    /// 都換成新的那顆；舊的不在了、被搬走了（拆掉、重建造成的）、啟用視窗時 WinUI 給的，都不換。
    /// 只看「舊的還在不在」不夠：點一下的放開馬上重建時（「心智圖」叫整頁重畫，連上方那排也重建），原本有焦點的那顆也不在了（12/24 虛擬機）
    /// </summary>
    static (DependencyObject Element, string? Id, FocusState State) Wanted(Burst burst)
    {
        (DependencyObject element, string? id, FocusState state) = (burst.From, burst.FromId, burst.FromState);
        foreach (var m in burst.Moves)
            if (m.Direction != FocusNavigationDirection.None || m.Pressed || m.Stayed || InPlace(burst.Root, m))
                (element, id, state) = (m.New, m.New is Control c ? IdOf(c) : null, m.State);
        return (element, id, state);
    }

    /// <summary>舊的還在原地：在 root 裡、往上每一層跟移動那時一樣</summary>
    static bool InPlace(UIElement root, FocusMove m) =>
        m.Old is not null && m.OldPath is not null && Contains(root, m.Old) && m.OldPath.SequenceEqual(Ancestors(m.Old), ReferenceEqualityComparer.Instance);

    /// <summary>root 裡 id 是 id 的那一顆（重建後新的那顆；拆下來的找不到）。hint 是剛建好、放進畫面的那顆（Same 叫的），先看它</summary>
    static Control? Find(UIElement root, string id, Control? hint)
    {
        if (hint is not null && IdOf(hint) == id && Contains(root, hint)) return hint;
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is Control control && IdOf(control) == id) return control;
            for (var i = VisualTreeHelper.GetChildrenCount(node) - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(node, i));
        }
        return null;
    }

    static void TryRestore(Burst burst, Control? hint)
    {
        if (!bursts.Contains(burst)) return;
        var root = burst.Root;
        var end = burst.Moves[^1].New;
        var (wanted, id, state) = Wanted(burst);
        burst.TargetId = id;
        // 要的就是最後落到的那顆、要的那顆沒有 id：不動
        if (!Fresh(burst) || ReferenceEquals(wanted, end) || id is null)
        {
            bursts.Remove(burst);
            return;
        }
        // 重建之後、還之前使用者切到別的 app 了：背景的 Focus 會把視窗叫到前面。
        // 記回要還的那顆，等啟用時 WinUI 給焦點的那一下照背景的做法再看
        if (!InForeground(root))
        {
            bursts.Remove(burst);
            var h = holding.GetOrCreateValue(root);
            if (wanted is Control keep) (h.Element, h.TargetId, h.State, h.Settled) = (keep, id, state, true);
            return;
        }
        // 焦點不在最後落到的那顆（跑進選單、對話框了）：不動
        if (root.XamlRoot is not { } xaml || !ReferenceEquals(FocusManager.GetFocusedElement(xaml), end))
        {
            bursts.Remove(burst);
            return;
        }
        // 滑鼠點的（看不到焦點框）：給「播放」，空白鍵照 M§9.4 是播放／暫停（同 Mac）。給新的同一顆的話，邊聽邊校稿時點「接受」再按空白鍵，會把剛接受的還原；
        // 點編輯框的「儲存」「取消」也是，不然空白鍵會打開那一條看不到的「⋯」。沒有播放列（人物頁、沒有錄音的會議）才給新的同一顆、LeaveTo 指定的，不然會落到「錄音」
        if (state == FocusState.Pointer && Find(root, PlayId, null) is { IsEnabled: true } play && (ReferenceEquals(play, end) || Give(play, state)))
        {
            bursts.Remove(burst);
            return;
        }
        // 新的還沒放進畫面：Same 看到它時（放進畫面後）再試
        if (Find(root, id, hint) is not { IsEnabled: true } target) return;
        bursts.Remove(burst);
        if (!ReferenceEquals(target, end)) FocusOn(target, state);
    }

    /// <summary>
    /// 給焦點。收著時不在 Tab 順序裡的（列的「⋯」滑過才看得到）要先放進去才拿得到（IsTabStop 是 false 時 Focus 回 false）；
    /// 拿到之後 RowMore 會顯示它、失去焦點時收回去
    /// </summary>
    static void FocusOn(Control target, FocusState state)
    {
        var tabStop = target.IsTabStop;
        target.IsTabStop = true;
        var ok = Give(target, state == FocusState.Unfocused ? FocusState.Programmatic : state);
        if (!ok) target.IsTabStop = tabStop;
    }

    /// <summary>現在給 root 裡的焦點不會把視窗叫到前面（<see cref="CanFocus(Window)"/>；拿不到視窗時當作可以，照舊還）</summary>
    static bool InForeground(UIElement root) =>
        root.XamlRoot?.ContentIslandEnvironment is not { } environment || CanFocus(Microsoft.UI.Win32Interop.GetWindowFromWindowId(environment.AppWindowId));

    /// <summary>放進畫面之後做（已經在畫面上的等這一輪做完）</summary>
    public static void WhenLoaded(Control control, Action action)
    {
        if (control.IsLoaded)
        {
            control.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Ui.Guard(action));
            return;
        }
        void Loaded(object sender, RoutedEventArgs e)
        {
            control.Loaded -= Loaded;
            Ui.Guard(action);
        }
        control.Loaded += Loaded;
    }
}
