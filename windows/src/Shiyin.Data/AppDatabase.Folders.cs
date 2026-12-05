using Shiyin.Model;

namespace Shiyin.Data;

/// <summary>
/// 資料夾（R9.2、R104、R118、M§92；子資料夾 R153、M§128.2，同 Mac 的 AppDatabase+Meetings 的資料夾部分）：用 id 辨識，名字只用來顯示、
/// 同一層裡不重複；最多三層。建立、移動、合併不行時丟 FolderException（介面先用 FolderTree 判斷、不給那個選項，資料庫這一層也擋）
/// </summary>
public sealed partial class AppDatabase
{
    /// <summary>最多幾層（同 Mac 的 AppDatabase.maxFolderDepth）</summary>
    public const int MaxFolderDepth = FolderTree.MaxDepth;

    const string FolderColumns = "id, name, created_at, cloud_id, shared, shared_others, parent_id";

    internal static Folder ToFolder(Row r) =>
        new(r.Long("id"), r.Str("name"), r.Str("created_at"), r.StrOrNull("cloud_id"), r.Int("shared"), r.Int("shared_others"), r.LongOrNull("parent_id"));

    static List<Folder> AllFolders(Db db) => db.Query($"SELECT {FolderColumns} FROM folders ORDER BY id").Select(ToFolder).ToList();

    static FolderTree Tree(Db db) => new(AllFolders(db));

    /// <summary>所有資料夾（會議都移走了也還在，R104），依 id</summary>
    public List<Folder> Folders() => Read(AllFolders);

    /// <summary>資料夾的層次（路徑、子孫、能不能移）</summary>
    public FolderTree LoadFolderTree() => Read(Tree);

    /// <summary>
    /// 建一個資料夾（R104、M§78、§92.2、§128.2）：這一層（parent 是 null：第一層）已經有這個名字（區分大小寫）就回傳那一個的 id。
    /// 上層已經是第三層、是共用資料夾、不在了時丟 FolderException
    /// </summary>
    public long CreateFolder(string name, long? parent = null) => Write(db => FolderId(db, name, parent));

    internal static long FolderId(Db db, string name, long? parent = null)
    {
        if (db.Scalar("SELECT id FROM folders WHERE name = ? AND parent_id IS ?", name, parent) is long id) return id;
        if (parent is not null && Tree(db).CreateProblem(parent) is { } problem) throw new FolderException(problem);
        db.Execute("INSERT INTO folders (name, created_at, parent_id) VALUES (?, ?, ?)", name, Clock.Now(), parent);
        return db.LastInsertRowId;
    }

    /// <summary>
    /// 照路徑一層一層找、沒有就建（封包的 folderPath，R153.8、M§128.4）：名字去掉前後空白（同 Mac），每一層照「同一層同名就用那個」，
    /// 同名的是共用資料夾時不放進去（OwnFolderId：封包不能不經確認就把會議放進共用資料夾）；超過三層的放在第三層。路徑是空的回傳 null
    /// </summary>
    public long? EnsureFolderPath(IReadOnlyList<string> path) => Write(db =>
    {
        long? current = null;
        foreach (var name in path.Select(n => n.Trim()).Where(n => n.Length > 0).Take(MaxFolderDepth)) current = OwnFolderId(db, name, current);
        return current;
    });

    /// <summary>資料夾的名字（封包、MCP、提示用；畫面上問 MainState.FolderName）：null、找不到時是空字串</summary>
    public string FolderName(long? id) =>
        id is long folderId ? Read(db => db.Scalar("SELECT name FROM folders WHERE id = ?", folderId) as string) ?? "" : "";

    /// <summary>名稱，從第一層到這一層（同 Mac 的 folderPath）；null、找不到時是空的</summary>
    public List<string> FolderPath(long? id) => id is long folderId ? Read(db => Tree(db).Path(folderId)) : [];

    /// <summary>完整路徑「產品 / 客戶 / 2026-12」（MCP、匯出、依資料夾分組，R153.6、R153.8）；null、找不到時是空字串</summary>
    public string FolderPathText(long? id) => string.Join(FolderTree.Separator, FolderPath(id));

    /// <summary>所有子孫（不含自己，同 Mac 的 folderDescendants）</summary>
    public List<long> FolderDescendants(long id) => Read(db => Tree(db).Descendants(id));

    /// <summary>第幾層（第一層是 1，同 Mac 的 folderDepth）；找不到是 0</summary>
    public int FolderDepth(long id) => Read(db => Tree(db).Depth(id));

    /// <summary>子樹的高度（自己算 1）</summary>
    public int FolderHeight(long id) => Read(db => Tree(db).Height(id));

    /// <summary>
    /// 重新命名（M§92.2、§128.2）：名字是空的不做；同一層沒有同名的就只改資料夾表。跟同一層的資料夾同名時合併進那一個：會議（垃圾桶裡的也是）移過去、
    /// 那一個沒有條件就把這個的條件帶過去，有就用它的（這個的條件跟著資料夾刪掉，ON DELETE CASCADE），最後刪掉這個資料夾。
    /// 兩個裡面任一個有子資料夾時不合併，丟 FolderException（HasSubfolders，R153.2）；同名的是共用資料夾時不合併（自己的會議會變成同事看得到；
    /// 介面先擋了，這裡擋雲端紀錄拉到的別台改名，M§126.2），丟 FolderException（NameTaken）。回傳最後留下的資料夾 id
    /// </summary>
    public long RenameFolder(long id, string name)
    {
        if (name.Length == 0) return id;
        return Write(db =>
        {
            var parent = db.Scalar("SELECT parent_id FROM folders WHERE id = ?", id) as long?;
            if (db.Scalar("SELECT id FROM folders WHERE name = ? AND parent_id IS ? AND id <> ?", name, parent, id) is not long target)
            {
                db.Execute("UPDATE folders SET name = ? WHERE id = ?", name, id);
                return id;
            }
            if (db.Scalar("SELECT shared FROM folders WHERE id = ?", target) is long shared && shared != 0) throw new FolderException(FolderProblem.NameTaken);
            if (db.Scalar("SELECT EXISTS (SELECT 1 FROM folders WHERE parent_id IN (?, ?))", id, target) is long v && v != 0)
                throw new FolderException(FolderProblem.HasSubfolders);
            db.Execute("UPDATE meetings SET folder_id = ?, updated_at = ? WHERE folder_id = ?", target, Clock.Now(), id);
            if (db.Scalar("SELECT 1 FROM folder_rules WHERE folder_id = ?", target) is null)
                db.Execute("UPDATE folder_rules SET folder_id = ? WHERE folder_id = ?", target, id);
            db.Execute("DELETE FROM folders WHERE id = ?", id);
            return target;
        });
    }

    /// <summary>
    /// 移到 parent 底下（null：第一層；R153.4、M§128.2）：不行的（放進自己或子孫、超過三層、新的那一層有同名的、共用資料夾）丟 FolderException。
    /// 移動不改名、不改會議；原本就在那裡的不做
    /// </summary>
    public void MoveFolder(long id, long? parent) => Write(db =>
    {
        var tree = Tree(db);
        if (tree.MoveProblem(id, parent) is { } problem) throw new FolderException(problem);
        if (tree.Parent(id) == parent) return;
        db.Execute("UPDATE folders SET parent_id = ? WHERE id = ?", parent, id);
    });

    /// <summary>
    /// 刪除資料夾（R153.5）：子孫跟著刪，所有層的會議留著、移回「不在資料夾」（垃圾桶裡的也是；folder_decided 不動），條件跟著刪（ON DELETE CASCADE）。
    /// 回傳刪掉的資料夾（自己和子孫，側欄的鍵跟著拿掉）
    /// </summary>
    public List<long> DeleteFolder(long id) => Write(db =>
    {
        var ids = new List<long> { id };
        ids.AddRange(Tree(db).Descendants(id));
        var list = string.Join(", ", ids);
        db.Execute($"UPDATE meetings SET folder_id = NULL, updated_at = ? WHERE folder_id IN ({list})", Clock.Now());
        db.Execute($"DELETE FROM folders WHERE id IN ({list})");
        return ids;
    });
}
