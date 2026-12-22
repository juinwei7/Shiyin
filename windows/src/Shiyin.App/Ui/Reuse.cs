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

    /// <summary>從上一個地方拿下來、放進 panel 最後面</summary>
    public static void Move(FrameworkElement element, Panel panel)
    {
        panel.Children.Add(TakenOut(element));
        PlacedIn(panel, element);
    }
}
