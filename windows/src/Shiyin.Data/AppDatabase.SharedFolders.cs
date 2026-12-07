using Shiyin.Model;

namespace Shiyin.Data;

/// <summary>
/// 共用資料夾的本機資料（R151、M§126.2，同 Mac 的 AppDatabase+SharedFolders）：folders.shared（0 一般、1 我建立的、2 我加入的）、
/// shared_others（同事放的場數）。共用資料夾的 id 就是資料夾的雲端 id（folders.cloud_id）。我加入的（2）不進自己的資料夾清單（CloudFolders），由 GET shared 決定
/// </summary>
public sealed partial class AppDatabase
{
    /// <summary>GET shared 的一筆，套用到本機要的部分；FallbackName：名稱被這台別的資料夾用掉時改用的（「專案（王小明）」）</summary>
    public sealed record SharedFolderState(string CloudId, string Name, bool IsOwner, int Others, string FallbackName);

    /// <summary>
    /// 套用的結果：Stopped 是不再共用的（被移除、停止共用、別台停止的）原本的名稱，通知一次；Joined 是這一輪新加入的（這台第一次看到）；
    /// Changed：有改到資料夾（畫面要重讀）
    /// </summary>
    public sealed record SharedFolderChanges(List<string> Stopped, List<string> Joined, bool Changed)
    {
        public bool IsEmpty => Stopped.Count == 0 && Joined.Count == 0 && !Changed;
    }

    /// <summary>
    /// 套用 GET shared（M§126.2），同一個交易：
    /// 本機沒有的 → 建一個資料夾（雲端 id 是那個 uuid、shared 照 role、名稱用伺服器的；被別的資料夾用掉時用 FallbackName）；
    /// 已經有的 → shared 照 role（管理者改建立的人時 1、2 互換）、同事放的場數、名稱照伺服器的（改名都先送到伺服器、成功才改這台，伺服器的名稱就是最新的）；
    /// 本機是共用的、伺服器上沒有了 → 變回一般的資料夾（裡面自己的會議留著）；
    /// 本機一般的資料夾變成共用的（又被加回來、別台共用了）→ 裡面已經同步過的會議在這個帳號標成要上傳，帶 sharedFolder 再推一次
    /// （伺服器上那幾場是移出共用時清掉的；內容一樣，伺服器不用再收檔）。名稱直接改那一列，不跟同名的合併（共用資料夾不能被合併掉）
    /// </summary>
    public SharedFolderChanges ApplySharedFolders(IReadOnlyList<SharedFolderState> remote, string? account = null) => Write(db =>
    {
        var (stopped, joined, changed) = (new List<string>(), new List<string>(), false);
        foreach (var folder in remote)
        {
            var role = folder.IsOwner ? 1 : 2;
            if (db.QueryOne("SELECT id, name, shared, shared_others, parent_id FROM folders WHERE cloud_id = ?", folder.CloudId) is { } row)
            {
                var id = row.Long("id");

                if (row.Int("shared") != role || row.Int("shared_others") != folder.Others)
                {
                    db.Execute("UPDATE folders SET shared = ?, shared_others = ? WHERE id = ?", role, folder.Others, id);
                    changed = true;
                }
                if (row.Int("shared") == 0 && account is not null) MarkFolderMeetingsForPush(db, id, account);
                // 共用資料夾只能在第一層（R153.7、M§128.4）：這台剛好是子資料夾時（同步還沒跟上）移到第一層，名字照第一層的檢查（同 Mac）
                var wanted = SharedFolderName(db, folder, id);
                if (wanted != row.Str("name") || row.LongOrNull("parent_id") is not null)
                {
                    db.Execute("UPDATE folders SET name = ?, parent_id = NULL WHERE id = ?", wanted, id);
                    changed = true;
                }
                // 共用資料夾裡不分層（R153.7）：這台在裡面建了子資料夾（別台共用出去時還沒同步過來）的，子資料夾連同裡面的移到第一層，
                // 名字在第一層撞到的加數字；裡面的會議是自己的、不跟著共用（同 Mac）
                foreach (var child in db.Query("SELECT id, name FROM folders WHERE parent_id = ? ORDER BY id", id))
                {
                    var name = child.Str("name");
                    db.Execute("UPDATE folders SET name = ?, parent_id = NULL WHERE id = ?", FreeTopLevelName(db, [name], name), child.Long("id"));
                    changed = true;
                }
            }
            else
            {
                var name = SharedFolderName(db, folder, null);
                db.Execute("INSERT INTO folders (name, created_at, cloud_id, shared, shared_others) VALUES (?, ?, ?, ?, ?)",
                    name, Clock.Now(), folder.CloudId, role, folder.Others);
                changed = true;
                if (!folder.IsOwner) joined.Add(name);
            }
        }
        var ids = remote.Select(f => f.CloudId).ToHashSet();
        foreach (var row in db.Query("SELECT id, name, cloud_id FROM folders WHERE shared <> 0"))
        {
            if (ids.Contains(row.Str("cloud_id"))) continue;
            db.Execute("UPDATE folders SET shared = 0, shared_others = 0 WHERE id = ?", row.Long("id"));
            stopped.Add(row.Str("name"));
            changed = true;
        }
        return new SharedFolderChanges(stopped, joined, changed);
    });

    /// <summary>
    /// 我加入的資料夾在這台的名稱：伺服器的名稱，被第一層別的資料夾用掉時用 FallbackName，再不行加數字
    /// （共用資料夾一定在第一層，名字只要同一層不重複，R153.7）
    /// </summary>
    static string SharedFolderName(Db db, SharedFolderState folder, long? id) =>
        FreeTopLevelName(db, [folder.Name, folder.FallbackName], folder.FallbackName, id);

    /// <summary>
    /// 第一層沒人用的名字（共用資料夾都在第一層，名字只要第一層裡不重複，M§128）：照順序試 candidates，都用掉了就試「base 2」「base 3」…。
    /// id：自己那一筆不算；onlyShared：只有共用資料夾算用掉（「名字 2」已經是自己的資料夾時直接用它）。
    /// 原本這種迴圈寫了四份（code review 2026-12-07），同 Mac 的 freeTopLevelName
    /// </summary>
    internal static string FreeTopLevelName(Db db, IReadOnlyList<string> candidates, string baseName, long? id = null, bool onlyShared = false)
    {
        bool Taken(string name) => db.Scalar("SELECT EXISTS (SELECT 1 FROM folders WHERE name = ? AND parent_id IS NULL AND id IS NOT ?"
            + (onlyShared ? " AND shared <> 0)" : ")"), name, id) is long v && v != 0;
        foreach (var candidate in candidates) if (!Taken(candidate)) return candidate;
        var n = 2;
        while (Taken($"{baseName} {n}")) n++;
        return $"{baseName} {n}";
    }

    /// <summary>雲端紀錄拉到自己的資料夾、封包匯入的資料夾要建一個（M§117.3、§126.2、§128.4）：見 OwnFolderId</summary>
    public long CreateOwnFolder(string name, long? parent = null) => Write(db => OwnFolderId(db, name, parent));

    /// <summary>
    /// 自己的資料夾（同 Mac 的 ownFolderId）：建在 parent 底下（null 是第一層），同一層同名的一般資料夾就用那個。
    /// 同名的是共用資料夾（只會在第一層）時不併進去，不然自己的會議沒經過確認就變成同事看得到：
    /// 我加入的那個先換一個名字（下一輪 GET shared 照 FallbackName 改）再建自己的；我共用出去的那個名字不動，自己的改用「名字 2」
    /// （已經是自己的「名字 2」就用那個，是共用資料夾才往下數）
    /// </summary>
    internal static long OwnFolderId(Db db, string name, long? parent)
    {
        if (db.QueryOne("SELECT id, shared FROM folders WHERE name = ? AND parent_id IS ?", name, parent) is not { } row) return FolderId(db, name, parent);
        var shared = row.Int("shared");
        if (shared == 0) return row.Long("id");
        if (shared == 1) return FolderId(db, FreeTopLevelName(db, [], name, onlyShared: true), parent);
        db.Execute("UPDATE folders SET name = ? WHERE id = ?", FreeTopLevelName(db, [], name), row.Long("id"));
        return FolderId(db, name, parent);
    }

    /// <summary>
    /// 資料夾變成共用（我建立的）：shared = 1（還沒有雲端 id 的先給一個），裡面已經同步過的會議在這個帳號標成要上傳，
    /// 重新推一次帶 sharedFolder（M§126.2）。回傳雲端 id
    /// </summary>
    public string MarkFolderShared(long id, string? account) => Write(db =>
    {
        var cloudId = EnsureCloudId(db, id);
        db.Execute("UPDATE folders SET shared = 1 WHERE id = ?", id);
        if (account is not null) MarkFolderMeetingsForPush(db, id, account);
        return cloudId;
    });

    /// <summary>資料夾裡已經同步過的會議在這個帳號標成要上傳（帶 sharedFolder 重推）；內容版本不換</summary>
    static void MarkFolderMeetingsForPush(Db db, long folderId, string account) => db.Execute("""
        UPDATE cloud_links SET dirty = 1 WHERE account = ? AND excluded = 0 AND dirty = 0
          AND meeting_id IN (SELECT id FROM meetings WHERE folder_id = ?)
        """, account, folderId);

    /// <summary>這台還沒有雲端 id 的資料夾先給一個（共用要用它當共用資料夾的 id）</summary>
    public string EnsureFolderCloudId(long id) => Write(db => EnsureCloudId(db, id));

    static string EnsureCloudId(Db db, long id)
    {
        if (db.Scalar("SELECT cloud_id FROM folders WHERE id = ?", id) is string current) return current;
        var cloudId = Guid.NewGuid().ToString().ToLowerInvariant();
        db.Execute("UPDATE folders SET cloud_id = ? WHERE id = ?", cloudId, id);
        return cloudId;
    }

    /// <summary>
    /// 換一個新的雲端 id：共用時伺服器說這個 id 是別人的共用資料夾（以前加入的，離開、被移除之後留在這台的同名資料夾
    /// 沿用了那個 id，M§126.2）。回傳新的 id
    /// </summary>
    public string RenewFolderCloudId(long id) => Write(db =>
    {
        var cloudId = Guid.NewGuid().ToString().ToLowerInvariant();
        db.Execute("UPDATE folders SET cloud_id = ? WHERE id = ?", cloudId, id);
        return cloudId;
    });

    /// <summary>停止共用、離開、被移除：變回一般的資料夾（裡面自己的會議留著）</summary>
    public void MarkFolderNotShared(long id) => Write(db => db.Execute("UPDATE folders SET shared = 0, shared_others = 0 WHERE id = ?", id));

    /// <summary>這場會議上傳時要帶的 sharedFolder：所在的資料夾是共用的才有（M§126.1）</summary>
    public string? SharedFolderCloudId(long? folderId) =>
        folderId is long id ? Read(db => db.Scalar("SELECT cloud_id FROM folders WHERE id = ? AND shared <> 0", id) as string) : null;

    /// <summary>本機的資料夾名稱改了（我建立的共用資料夾送 PATCH 成功之後）：直接改那一列，不合併</summary>
    public void SetFolderName(long id, string name) => Write(db => db.Execute("UPDATE folders SET name = ? WHERE id = ?", name, id));

    /// <summary>一個資料夾（共用的狀態、雲端 id）；找不到是 null</summary>
    public Folder? FolderById(long? id) =>
        id is long folderId ? Read(db => db.QueryOne($"SELECT {FolderColumns} FROM folders WHERE id = ?", folderId) is { } r ? ToFolder(r) : null) : null;
}
