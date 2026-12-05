using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Shiyin.Localization;
using Shiyin.Model;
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
        /// <summary>資料夾那一列：別的資料夾拖到中間放進去（R153.4）</summary>
        public long? Folder { get; init; }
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
        if (DraggingItem(e) is { } key)
        {
            if (key == drop.Key) return null;
            var (y, height) = (e.GetPosition(item).Y, item.ActualHeight);
            // 資料夾拖到另一個資料夾（R153.4、M§128.3）：上下四分之一是排序（放在它前面、後面，那一層），中間一半是放進去；
            // 第三層、共用資料夾的列本來就不能有子資料夾，只有排序（同 Mac）
            if (drop.Folder is long row && State.FolderTree.CreateProblem(row) is null && SidebarCollapse.FolderId(key) is not null
                && y >= height / 4 && y <= height * 3 / 4) return DropKind.Into;
            return y < height / 2 ? DropKind.Before : DropKind.After;
        }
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
            // 拖到自己的上層中間：已經在裡面，不做事
            if (kind == DropKind.Into && FolderDrop(e, drop, kind.Value) is { Moves: false, Problem: null })
            {
                ShowDropRow(item, drop, null);
                e.AcceptedOperation = DataPackageOperation.None;
                Caption(e, null);
                e.Handled = true;
                return;
            }
            // 資料夾放不進去、移不到那一層（R153.4）：不顯示放進去的樣子、放開不做事，說明原因同「移到…」
            if (kind is not null && FolderDrop(e, drop, kind.Value) is { Problem: { } problem } blocked)
            {
                ShowDropRow(item, drop, null);
                e.AcceptedOperation = DataPackageOperation.None;
                Caption(e, AppController.FolderProblemText(problem, State.FolderName(blocked.Id)));
                e.DragUIOverride.IsGlyphVisible = false;
                e.Handled = true;
                return;
            }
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
            // 資料夾換一層（放進去、排到別層的資料夾旁邊）：說明移到哪裡；同一層的排序只有插入線，不要說明和圖示
            var moving = FolderDrop(e, drop, kind.Value);
            Caption(e, moving is { Moves: true } ? (moving.Target is long to ? L.F("移到「%@」", State.FolderPathText(to)) : L.T("移到第一層"))
                : kind switch { DropKind.Into => drop.MeetingCaption, DropKind.Files => drop.FilesCaption, _ => null });
            e.DragUIOverride.IsGlyphVisible = kind is DropKind.Into or DropKind.Files || moving is { Moves: true };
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
                var moving = FolderDrop(e, drop, kind.Value);
                if (moving is not null && !CanDropFolder(moving, kind.Value)) return;
                switch (kind)
                {
                    case DropKind.Into or DropKind.Before or DropKind.After when moving is not null:
                        EndDrag();
                        RememberScroll();
                        if (!DropFolder(moving, drop.Key, kind.Value)) pendingScroll = null;
                        break;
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

    /// <summary>
    /// 拖的資料夾要放到哪一層（R153.4、M§128.3）：Id 是拖的資料夾，Target 是新的上層（放進去：這一列；排序：這一列的上層），
    /// Moves：換了一層，Problem：不能放的原因。拖的不是資料夾、這一列不是資料夾時 null
    /// </summary>
    sealed record FolderMove(long Id, long? Target, bool Moves, FolderProblem? Problem);

    FolderMove? FolderDrop(DragEventArgs e, RowDrop drop, DropKind kind) =>
        DraggingItem(e) is { } key && SidebarCollapse.FolderId(key) is long id && drop.Folder is long row ? FolderDrop(id, row, kind) : null;

    /// <summary>資料夾 id 放到資料夾 row 那一列（拖曳、DEBUG 的 folderdrop 共用同一個判斷，同 Mac 的 canDropSidebarItem）</summary>
    FolderMove? FolderDrop(long id, long row, DropKind kind)
    {
        if (kind is not (DropKind.Into or DropKind.Before or DropKind.After) || id == row) return null;
        var tree = State.FolderTree;
        var target = kind == DropKind.Into ? row : tree.Parent(row);
        if (tree.Parent(id) == target) return new FolderMove(id, target, false, null);
        return new FolderMove(id, target, true, tree.MoveProblem(id, target));
    }

    /// <summary>能不能放：不行的原因是 null；放進去時已經在裡面的不算（不做事）</summary>
    static bool CanDropFolder(FolderMove move, DropKind kind) => move.Problem is null && !(kind == DropKind.Into && !move.Moves);

    /// <summary>
    /// 放下去（R153.4、M§128.3）：放進去是移到那個資料夾；排到別層的資料夾旁邊先移到那一層、再照那一層排順序。回傳有沒有改（設定或資料夾）
    /// </summary>
    bool DropFolder(FolderMove move, string rowKey, DropKind kind)
    {
        if (kind == DropKind.Into) return host.Controller.MoveFolder(move.Id, move.Target) is null;
        if (move.Moves && host.Controller.MoveFolder(move.Id, move.Target, announce: false) is not null) return false;
        return SidebarDrag.Move(host.Settings, SidebarKeys(), SidebarCollapse.FolderKey(move.Id), rowKey, kind == DropKind.Before) || move.Moves;
    }

    /// <summary>DEBUG 的 folderdrop &lt;id&gt; &lt;目標 id&gt; &lt;into|before|after&gt;（同 Mac）：跟真的拖曳同一個判斷、同一個動作；不能放時回傳 false</summary>
    public bool DebugFolderDrop(long id, long target, string where)
    {
        var kind = where switch { "into" => DropKind.Into, "before" => DropKind.Before, _ => DropKind.After };
        if (kind == DropKind.Into && State.FolderTree.CreateProblem(target) is not null) return false;
        if (FolderDrop(id, target, kind) is not { } move || !CanDropFolder(move, kind)) return false;
        DropFolder(move, SidebarCollapse.FolderKey(target), kind);
        return true;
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

    /// <summary>「資料夾」那一段的鍵，照側欄的順序（同一層照拖曳排好的，新的在後面，預設照名稱；子資料夾接在上層後面，R153.3）</summary>
    public List<string> SidebarKeys() => [.. SidebarDrag.Tree(host.Settings, State.FolderTree).Select(x => SidebarCollapse.FolderKey(x.Folder.Id))];

    /// <summary>Alt+↑／↓：在同一層裡往上、往下移一格，焦點留在這一列（設定改了才重畫；到頭了不動）</summary>
    void MoveFolderRow(string key, int offset)
    {
        RememberFocus();
        RememberScroll();
        var siblings = SidebarCollapse.FolderId(key) is long id ? SidebarDrag.Siblings(host.Settings, State.FolderTree, id) : null;
        if (SidebarDrag.MoveBy(host.Settings, SidebarKeys(), key, offset, siblings)) return;
        pendingFocus = null;
        pendingScroll = null;
    }
}
