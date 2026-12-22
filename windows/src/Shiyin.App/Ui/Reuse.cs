using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Shiyin.App;

/// <summary>
/// 重畫時一直用同一個元件（打到一半的輸入框、正在出字的回答卡片）：放進新的地方之前要先從上一個地方拿下來，
/// 同一個元件放進第二個地方 WinUI 會丟 0x800F1000。只看 <c>element.Parent</c> 不夠：上一個地方已經離開畫面（換到人物、詞彙）時
/// Parent 是 null，但它還在那裡面（2026-12-22 虛擬機：在「提問」切到人物再切回來，畫面停在人物頁、提問頁出不來）。
/// 所以放的時候記著放在哪
/// </summary>
public static class Reuse
{
    // 鍵還在時值也留著：上一個 Panel 的 C# 物件不會先被回收
    static readonly ConditionalWeakTable<FrameworkElement, Panel> holders = new();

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
    public FrameworkElement Show(TKey item, Func<string?, (FrameworkElement Root, TextBox Box)> build)
    {
        var now = (Ui.ThemeKey, Ui.ContentScale);
        var same = box is not null && Nullable.Equals(key, item);
        // 剛打開、或拆下來之前焦點就在框裡：放回去之後焦點還給它。使用者在別的地方打字時不搶
        var focus = !same || box!.FocusState != FocusState.Unfocused;
        if (holder is not null) holder.Child = null;
        if (!same || look != now)
        {
            (element, box) = build(same ? box!.Text : null);
            box.SelectionStart = box.Text.Length;
            (key, look) = (item, now);
        }
        if (focus) FocusWhenLoaded(box!);
        return holder = new Border { Child = element };
    }

    static void FocusWhenLoaded(TextBox box)
    {
        void Loaded(object sender, RoutedEventArgs e)
        {
            box.Loaded -= Loaded;
            box.Focus(FocusState.Programmatic);
        }
        box.Loaded += Loaded;
    }

    public void Clear()
    {
        if (holder is not null) holder.Child = null;
        (key, element, box, holder) = (null, null, null, null);
    }
}
