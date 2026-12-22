using System.Collections.ObjectModel;

namespace Shiyin;

/// <summary>
/// 畫面上的長清單換成新的內容，只動有變的那幾列：還在的列是同一個物件，清單的捲動位置、選取、焦點都留著。
/// 整份換掉（換 ItemsSource）會捲回最上面（design-windows §11.89）
/// </summary>
public static class ListSync
{
    /// <summary>
    /// 前後一樣的不動（只更新內容），中間不一樣的拿掉、放新的。要動的超過 <paramref name="limit"/> 列時不做、回 false，
    /// 由呼叫的人整份換掉（一列一列通知比重建還慢；重新轉錄後每一列都不一樣）
    /// </summary>
    public static bool Apply<TRow, TItem>(ObservableCollection<TRow> rows, IReadOnlyList<TItem> items,
        Func<TRow, TItem, bool> same, Func<TItem, TRow> make, Action<TRow, TItem> update, int limit = 200)
    {
        var common = Math.Min(rows.Count, items.Count);
        var start = 0;
        while (start < common && same(rows[start], items[start])) start++;
        var end = 0;
        while (end < common - start && same(rows[rows.Count - 1 - end], items[items.Count - 1 - end])) end++;
        var removed = rows.Count - start - end;
        var inserted = items.Count - start - end;
        if (removed + inserted > limit) return false;
        for (var i = 0; i < removed; i++) rows.RemoveAt(start);
        for (var i = 0; i < inserted; i++) rows.Insert(start + i, make(items[start + i]));
        for (var i = 0; i < rows.Count; i++) update(rows[i], items[i]);
        return true;
    }
}
