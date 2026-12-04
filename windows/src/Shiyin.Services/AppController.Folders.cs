using Shiyin.Data;
using Shiyin.Localization;

namespace Shiyin.Services;

/// <summary>資料夾（R9.2；R118 起用 id 辨識，名字只用來顯示）：移進移出（多選一起）、新資料夾、重新命名、刪除</summary>
public sealed partial class AppController
{
    // MARK: 資料夾（R9.2；R118 起用 id 辨識，名字只用來顯示）

    public void MoveToFolder(long id, long? folderId) => MoveToFolder([id], folderId);

    /// <summary>
    /// 移到資料夾（R9.2）；folderId 是 null 時移出資料夾。多選時一起移（R88、M§62），已經在那裡的跳過。
    /// 移進共用資料夾、同事還看不到（雲端紀錄沒打開、這場不同步）時先說明（M§126.2），checkShared 是 false 時不問
    /// </summary>
    public void MoveToFolder(IReadOnlyList<long> ids, long? folderId, bool checkShared = true)
    {
        var name = Db.FolderName(folderId);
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
    /// 重新命名（R118：只改資料夾那一筆）；改成已經有的名字時合併進那一個（M§92.2）。合併時側欄拿掉原本那個的鍵（留下的那個照舊的位置）。
    /// 回傳最後留下的資料夾 id（正在看原本那個時，畫面換成看留下的那個）。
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
        Perform(null, () => kept = Db.RenameFolder(id, name));
        if (kept != id)
        {
            SidebarCollapse.SetRow(Settings, SidebarCollapse.FolderKey(id), false);
            SidebarDrag.Remove(Settings, SidebarCollapse.FolderKey(id));
        }
        return kept;
    }

    /// <summary>
    /// 建一個空的資料夾（R104、M§78，「資料夾」標題的「+」、DEBUG 的 foldernew）：已經有同名的資料夾時不建。回傳新資料夾的 id
    /// </summary>
    public long? CreateFolder(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0 || Db.Folders().Any(f => f.Name == trimmed)) return null;
        long? id = null;
        Perform(null, () => id = Db.CreateFolder(trimmed));
        Notice?.Invoke(L.F("已建立資料夾「%@」", trimmed));
        return id;
    }

    /// <summary>刪除資料夾：會議留著，移回「不在資料夾」，條件一起刪；側欄展開、排序的鍵拿掉（R101、R103）</summary>
    public void DeleteFolder(long id)
    {
        SidebarCollapse.SetRow(Settings, SidebarCollapse.FolderKey(id), false);
        SidebarDrag.Remove(Settings, SidebarCollapse.FolderKey(id));
        Perform(null, () => Db.DeleteFolder(id));
    }
}
