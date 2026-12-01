using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Shiyin.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Shiyin.App;

/// <summary>主視窗：側欄的拖曳（R103、design-windows §11.36）。會議拖進資料夾和垃圾桶、資料夾拖曳排序、檔案總管的檔案拖到資料夾，拖過去時的回饋</summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// 資料夾、定期會議那一列收什麼（R103）：Meetings（拖來的會議）、Files（檔案總管的檔案，資料夾才有）和各自的說明文字；
    /// 別的資料夾、定期會議（排序）一定收。Glyph、Line、Expanded 是畫回饋用的
    /// </summary>
    sealed record RowDrop(string Key, Action<List<long>>? Meetings, string? MeetingCaption, Action<List<string>>? Files, string? FilesCaption)
    {
        public FontIcon? Glyph { get; init; }
        public Microsoft.UI.Xaml.Shapes.Rectangle? Line { get; init; }
        public bool Expanded { get; init; }
    }

    enum DropKind { Into, Before, After, Files }

    /// <summary>拖曳中的東西（這個 app 裡）：DragOver 要知道是不是拖到自己上面，DataPackageView 只能非同步讀。拖曳結束時清掉</summary>
    List<long>? draggingMeetings;
    string? draggingItem;

    void BeginMeetingDrag(DataPackage data, List<long> ids)
    {
        draggingMeetings = ids;
        draggingItem = null;
        data.SetData(SidebarDrag.MeetingFormat, SidebarDrag.Encode(ids));
        data.RequestedOperation = DataPackageOperation.Move;
    }

    void BeginItemDrag(DataPackage data, string key)
    {
        draggingItem = key;
        draggingMeetings = null;
        data.SetData(SidebarDrag.ItemFormat, key);
        data.RequestedOperation = DataPackageOperation.Move;
    }

    void EndDrag()
    {
        ClearDropTargets();
        draggingMeetings = null;
        draggingItem = null;
    }

    /// <summary>拖過來的是會議（這個 app 裡拖的）：那幾場；不是時 null</summary>
    List<long>? DraggingMeetings(DragEventArgs e) => draggingMeetings is { Count: > 0 } ids && e.DataView.Contains(SidebarDrag.MeetingFormat) ? ids : null;

    string? DraggingItem(DragEventArgs e) => draggingItem is { } key && e.DataView.Contains(SidebarDrag.ItemFormat) ? key : null;

    static void Caption(DragEventArgs e, string? caption)
    {
        e.DragUIOverride.IsCaptionVisible = caption is not null;
        if (caption is not null) e.DragUIOverride.Caption = caption;
    }

    DropKind? RowDropKind(DragEventArgs e, SidebarItem item, RowDrop drop)
    {
        if (DraggingItem(e) is { } key) return key == drop.Key ? null : e.GetPosition(item).Y < item.ActualHeight / 2 ? DropKind.Before : DropKind.After;
        if (DraggingMeetings(e) is not null) return drop.Meetings is null ? null : DropKind.Into;
        if (e.DataView.Contains(StandardDataFormats.StorageItems)) return drop.Files is null ? null : DropKind.Files;
        return null;
    }

    /// <summary>
    /// 拖到這一列上：會議、檔案是整列亮起來、圖示換成打開的資料夾；排序是上緣或下緣一條線（看放開的位置在上半或下半）。
    /// 處理了就 Handled，不然往上到整個視窗（拖檔案進來匯入）
    /// </summary>
    void AttachRowDrop(SidebarItem item, RowDrop drop)
    {
        item.AllowDrop = true;
        void Over(DragEventArgs e)
        {
            var kind = RowDropKind(e, item, drop);
            ShowDropRow(item, drop, kind);
            if (kind is null)
            {
                // 拖到自己上面、定期會議收不到的檔案：不能放（不交給整個視窗匯入）
                if (DraggingItem(e) is not null || DraggingMeetings(e) is not null || e.DataView.Contains(StandardDataFormats.StorageItems))
                {
                    e.AcceptedOperation = DataPackageOperation.None;
                    e.Handled = true;
                }
                return;
            }
            e.AcceptedOperation = kind == DropKind.Files ? DataPackageOperation.Copy : DataPackageOperation.Move;
            Caption(e, kind switch { DropKind.Into => drop.MeetingCaption, DropKind.Files => drop.FilesCaption, _ => null });
            // 排序：只有插入線，不要說明和圖示
            e.DragUIOverride.IsGlyphVisible = kind is DropKind.Into or DropKind.Files;
            e.Handled = true;
        }
        item.DragEnter += (_, e) => Over(e);
        item.DragOver += (_, e) => Over(e);
        item.DragLeave += (_, _) => ShowDropRow(item, drop, null);
        item.Drop += async (_, e) =>
        {
            // 事件裡的 async 同 async void：沒接到的例外會直接結束 app
            try
            {
                var kind = RowDropKind(e, item, drop);
                ClearDropTargets();
                if (kind is null) return;
                e.Handled = true;
                switch (kind)
                {
                    case DropKind.Before or DropKind.After when DraggingItem(e) is { } key:
                        EndDrag();
                        RememberScroll();
                        if (!SidebarDrag.Move(host.Settings, SidebarKeys(), key, drop.Key, kind == DropKind.Before)) pendingScroll = null;
                        break;
                    case DropKind.Into when DraggingMeetings(e) is { } ids:
                        EndDrag();
                        drop.Meetings?.Invoke(ids);
                        break;
                    case DropKind.Files:
                    {
                        var deferral = e.GetDeferral();
                        List<string> paths;
                        try { paths = (await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().Select(f => f.Path).ToList(); }
                        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { paths = []; }
                        finally { deferral.Complete(); }
                        if (paths.Count > 0) Ui.Guard(() => drop.Files?.Invoke(paths));
                        break;
                    }
                }
            }
            catch (Exception ex) { Log.Error($"sidebar drop failed: {ex.GetType().Name} 0x{ex.HResult:X8}"); }
        };
    }

    /// <summary>亮著的那一列（拖東西進來、排序的線）：同時只有一列，換到別列時前一列收掉</summary>
    (SidebarItem Item, RowDrop Drop)? dropRow;
    /// <summary>亮著的垃圾桶連結（側欄底部，BuildFooter 每次重建）</summary>
    HyperlinkButton? dropTrash;

    void ShowDropRow(SidebarItem item, RowDrop drop, DropKind? kind)
    {
        if (dropRow is { } old && !ReferenceEquals(old.Item, item)) ShowRowDrop(old.Item, old.Drop, null);
        if (kind is not null)
        {
            ShowHeaderDrop(false);
            ShowTrashDrop(null);
        }
        ShowRowDrop(item, drop, kind);
        dropRow = kind is null ? null : (item, drop);
    }

    /// <summary>拖曳離開、放下、結束時：亮著的列、標題、垃圾桶都收掉</summary>
    void ClearDropTargets()
    {
        if (dropRow is { } old) ShowRowDrop(old.Item, old.Drop, null);
        dropRow = null;
        ShowHeaderDrop(false);
        ShowTrashDrop(null);
    }

    void ShowTrashDrop(HyperlinkButton? trash)
    {
        if (dropTrash is { } old && !ReferenceEquals(old, trash)) old.ClearValue(Control.ForegroundProperty);
        dropTrash = trash;
        if (trash is not null) trash.Foreground = Ui.AccentText;
    }

    void ShowRowDrop(SidebarItem item, RowDrop drop, DropKind? kind)
    {
        var into = kind is DropKind.Into or DropKind.Files;
        if (Ui.HighContrast)
        {
            // 對比主題：沒有淡淡的底色，一圈反白顏色的框（同 §11.3 的做法）
            item.BorderBrush = into ? Ui.Celadon : null;
            item.BorderThickness = new Thickness(into ? 2 : 0);
        }
        else item.Backplate(into ? new SolidColorBrush(Windows.UI.Color.FromArgb(46, Ui.Celadon.Color.R, Ui.Celadon.Color.G, Ui.Celadon.Color.B)) : null);
        if (drop.Glyph is { } glyph) glyph.Glyph = into || drop.Expanded ? FolderOpenGlyph : FolderGlyph;
        if (drop.Line is { } line)
        {
            line.Visibility = kind is DropKind.Before or DropKind.After ? Visibility.Visible : Visibility.Collapsed;
            line.VerticalAlignment = kind == DropKind.After ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            line.Fill = Ui.Celadon;
        }
    }

    /// <summary>拖到列表的標題上時字換成青瓷綠（R103.4）</summary>
    void ShowHeaderDrop(bool on)
    {
        if (on) sectionTitle.Foreground = Ui.AccentText;
        else sectionTitle.ClearValue(TextBlock.ForegroundProperty);
    }

    /// <summary>「資料夾」那一段的鍵，照拖曳排好的順序（新的在後面，預設照名稱）</summary>
    public List<string> SidebarKeys() => SidebarDrag.Sorted(host.Settings, [.. State.Folders.Select(f => SidebarCollapse.FolderKey(f.Id))]);

    /// <summary>Alt+↑／↓：往上、往下移一格，焦點留在這一列（設定改了才重畫；到頭了不動）</summary>
    void MoveFolderRow(string key, int offset)
    {
        RememberFocus();
        RememberScroll();
        if (SidebarDrag.MoveBy(host.Settings, SidebarKeys(), key, offset)) return;
        pendingFocus = null;
        pendingScroll = null;
    }
}
