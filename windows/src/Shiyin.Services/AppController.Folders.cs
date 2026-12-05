using Shiyin.Data;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>
/// 資料夾（R9.2；R118 起用 id 辨識，名字只用來顯示）：移進移出（多選一起）、新資料夾、重新命名、刪除；
/// 子資料夾（R153、M§128）：建在某個資料夾裡、移到別的資料夾底下或第一層、刪除連子孫
/// </summary>
public sealed partial class AppController
{
    // MARK: 資料夾（R9.2；R118 起用 id 辨識，名字只用來顯示）

    public void MoveToFolder(long id, long? folderId) => MoveToFolder([id], folderId);

    /// <summary>
    /// 移到資料夾（R9.2）；folderId 是 null 時移出資料夾。多選時一起移（R88、M§62），已經在那裡的跳過。
    /// 移進共用資料夾、同事還看不到（雲端紀錄沒打開、這場不同步）時先說明（M§126.2），checkShared 是 false 時不問。
    /// 提示寫完整路徑（子資料夾不同層可以同名，R153.6）
    /// </summary>
    public void MoveToFolder(IReadOnlyList<long> ids, long? folderId, bool checkShared = true)
    {
        var name = Db.FolderPathText(folderId);
        var targets = ids.Where(id => Db.Meeting(id)?.FolderId != folderId).ToList();
        if (checkShared && targets.Count > 0 && folderId is long shared && SharedMovePrompt is { } prompt && SharedMoveNeedsCloud(targets, shared))
        {
            prompt(targets, shared);
            return;
        }
        if (targets.Count == 0)
        {
            if (ids.Count == 1) Notice?.Invoke(folderId is null ? L.T("這場會議沒有在任何資料夾裡") : L.F("這場會議已經在「%@」", name));
            else if (ids.Count > 1) Notice?.Invoke(folderId is null ? L.T("這些會議都沒有在資料夾裡") : L.F("這些會議都已經在「%@」", name));
            return;
        }
        Perform(null, () => Db.SetFolder(targets, folderId));
        if (targets.Count == 1) Notice?.Invoke(folderId is null ? L.T("已移出資料夾") : L.F("已移到「%@」", name));
        else Notice?.Invoke(folderId is null ? L.F("已把 %lld 場會議移出資料夾", targets.Count) : L.F("已把 %lld 場會議移到「%@」", targets.Count, name));
    }

    /// <summary>「新資料夾…」（從會議的選單建的）：建好後把會議移進去；同名的已經有就移進那一個（R102）</summary>
    public void MoveToNewFolder(IReadOnlyList<long> ids, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return;
        long? id = null;
        Perform(null, () => id = Db.CreateFolder(trimmed));
        if (id is long folderId) MoveToFolder(ids, folderId);
    }

    /// <summary>
    /// 這幾場會議都在同一個資料夾時是那個資料夾（FolderId 是 null：都不在資料夾裡），不一樣時是 null（「移到資料夾」的選單，M§62）
    /// </summary>
    public static CommonFolder? CommonFolderOf(IEnumerable<MeetingRow> rows, IReadOnlyCollection<long> ids)
    {
        var folders = rows.Where(r => ids.Contains(r.Id)).Select(r => r.Meeting.FolderId).Distinct().ToList();
        return folders.Count == 1 ? new CommonFolder(folders[0]) : null;
    }

    /// <summary>
    /// 重新命名（R118：只改資料夾那一筆）；改成同一層已經有的名字時合併進那一個（M§92.2）。合併時側欄拿掉原本那個的鍵（留下的那個照舊的位置）。
    /// 回傳最後留下的資料夾 id（正在看原本那個時，畫面換成看留下的那個）。兩個裡面任一個有子資料夾時不合併（R153.2，對話框先擋；這裡是控制通道、同步中剛好建了同名的）。
    /// 共用資料夾（M§126.2）：我建立的先改伺服器的名稱、成功才改這台、不合併；我加入的不能改
    /// </summary>
    public long RenameFolder(long id, string newName)
    {
        var name = newName.Trim();
        if (name.Length == 0 || name == Db.FolderName(id)) return id;
        switch (FolderSharing(id))
        {
            case 1:
                _ = RenameSharedFolder(id, name);
                return id;
            case 2:
                return id;
        }
        var kept = id;
        try { kept = Db.RenameFolder(id, name); }
        catch (FolderException e) { Error?.Invoke(FolderProblemText(e.Problem, name)); }
        catch (Exception e) when (e is not OutOfMemoryException) { Error?.Invoke(e.Message); }
        Changed?.Invoke(null);
        if (kept != id)
        {
            SidebarCollapse.SetRow(Settings, SidebarCollapse.FolderKey(id), false);
            SidebarDrag.Remove(Settings, SidebarCollapse.FolderKey(id));
        }
        return kept;
    }

    /// <summary>
    /// 建一個空的資料夾（R104、M§78，「資料夾」標題的「+」、DEBUG 的 foldernew）；parent 有給時是「新增子資料夾…」（R153.1）。
    /// 同一層已經有同名的資料夾、上層已經是第三層、是共用資料夾時不建。回傳新資料夾的 id；建子資料夾時展開上層，看得到新的那一個
    /// </summary>
    public long? CreateFolder(string name, long? parent = null)
    {
        var trimmed = name.Trim();
        var tree = Db.LoadFolderTree();
        if (trimmed.Length == 0 || tree.Children(parent).Any(f => f.Name == trimmed)) return null;
        if (tree.CreateProblem(parent) is { } problem)
        {
            Notice?.Invoke(FolderProblemText(problem, trimmed));
            return null;
        }
        long? id = null;
        Perform(null, () => id = Db.CreateFolder(trimmed, parent));
        if (id is null) return null;
        if (parent is long p)
        {
            SidebarCollapse.SetSection(Settings, "folders", true);
            foreach (var shown in new[] { p }.Concat(AncestorsOf(tree, p))) SidebarCollapse.SetRow(Settings, SidebarCollapse.FolderKey(shown), true);
        }
        // 提示寫完整路徑（同 Mac）
        Notice?.Invoke(L.F("已建立資料夾「%@」", Db.FolderPathText(id)));
        return id;
    }

    /// <summary>上層、上層的上層…（不含自己）</summary>
    static IEnumerable<long> AncestorsOf(FolderTree tree, long id)
    {
        for (var parent = tree.Parent(id); parent is long p; parent = tree.Parent(p)) yield return p;
    }

    /// <summary>
    /// 移動資料夾（R153.4，「移到…」、拖曳、Alt+←／→、DEBUG 的 foldermove）：parent 是 null 時回到第一層。不行時提示原因（底部的提示，不跳對話框）、不動（不合併），
    /// 回傳原因；可以（含原本就在那裡）是 null。移進去之後展開新的上層，看得到它
    /// </summary>
    public FolderProblem? MoveFolder(long id, long? parent, bool announce = true)
    {
        var tree = Db.LoadFolderTree();
        if (tree.Get(id) is not { } folder) return FolderProblem.Missing;
        if (tree.MoveProblem(id, parent) is { } problem)
        {
            if (announce) Notice?.Invoke(FolderProblemText(problem, folder.Name));
            return problem;
        }
        if (tree.Parent(id) == parent) return null;
        try { Db.MoveFolder(id, parent); }
        catch (FolderException e)
        {
            if (announce) Notice?.Invoke(FolderProblemText(e.Problem, folder.Name));
            Changed?.Invoke(null);
            return e.Problem;
        }
        if (parent is long target)
        {
            SidebarCollapse.SetSection(Settings, "folders", true);
            foreach (var shown in new[] { target }.Concat(AncestorsOf(tree, target))) SidebarCollapse.SetRow(Settings, SidebarCollapse.FolderKey(shown), true);
        }
        Changed?.Invoke(null);
        if (announce) Notice?.Invoke(parent is long to ? L.F("已把「%@」移到「%@」", folder.Name, tree.PathText(to)) : L.F("已把「%@」移到第一層", folder.Name));
        return null;
    }

    /// <summary>
    /// 資料夾不能這樣做的說明（R153.2、R153.4、R153.7；移到…、拖曳、新增子資料夾、改名合併共用一份，字同 Mac 的 FolderError）。
    /// name：那個資料夾的名稱（同名、不能合併時寫出來）
    /// </summary>
    public static string FolderProblemText(FolderProblem problem, string name) => problem switch
    {
        FolderProblem.IntoItself => L.T("不能放進自己或自己的子資料夾"),
        FolderProblem.TooDeep => L.T("資料夾最多三層"),
        FolderProblem.NameTaken => L.F("那裡已經有「%@」", name),
        FolderProblem.Shared or FolderProblem.ParentShared => L.T("共用資料夾只能在第一層，裡面不能有子資料夾"),
        FolderProblem.HasSubfolders => L.F("已經有「%@」。有子資料夾的資料夾不能合併，換一個名字。", name),
        _ => L.T("找不到這個資料夾"),
    };

    /// <summary>可以共用（R153.7、M§128.3 的 canShareFolder）：第一層、裡面沒有子資料夾；不行時「共用…」停用</summary>
    public bool CanShareFolder(long id) => Db.LoadFolderTree().CanShare(id);

    /// <summary>
    /// 刪除資料夾（R153.5）：子孫跟著刪，所有層的會議留著、移回「不在資料夾」，條件一起刪；側欄展開、排序的鍵拿掉（R101、R103）
    /// </summary>
    public void DeleteFolder(long id)
    {
        var removed = new List<long> { id };
        Perform(null, () => removed = Db.DeleteFolder(id));
        foreach (var folder in removed)
        {
            SidebarCollapse.SetRow(Settings, SidebarCollapse.FolderKey(folder), false);
            SidebarDrag.Remove(Settings, SidebarCollapse.FolderKey(folder));
        }
    }
}
