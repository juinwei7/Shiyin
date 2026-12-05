using Shiyin.Text;

namespace Shiyin.Model;

/// <summary>移動、建立、合併資料夾不行的原因（R153.4、M§128.2）</summary>
public enum FolderProblem
{
    /// <summary>資料夾（或要放進去的上層）不在了</summary>
    Missing,
    /// <summary>放進自己或自己的子資料夾</summary>
    IntoItself,
    /// <summary>放完、建完超過三層</summary>
    TooDeep,
    /// <summary>新的那一層已經有同名的（移動不合併）</summary>
    NameTaken,
    /// <summary>共用資料夾不能移進別的資料夾（R153.7）</summary>
    Shared,
    /// <summary>共用資料夾裡不能放資料夾（R153.7）</summary>
    ParentShared,
    /// <summary>改名撞到同一層的資料夾，兩個裡面任一個有子資料夾：不合併（R153.2）</summary>
    HasSubfolders,
}

/// <summary>資料庫擋下來的資料夾操作（建立、移動、合併；R153、M§128.2）</summary>
public sealed class FolderException(FolderProblem problem) : InvalidOperationException($"folder: {problem}")
{
    public FolderProblem Problem { get; } = problem;
}

/// <summary>
/// 資料夾的層次（R153、M§128.2）：最多三層，名字只在同一層裡不重複（區分大小寫，同資料庫的 folders_sibling_name）。
/// 從資料夾清單算：路徑、深度、子樹的高度、子孫、照路徑的順序，移動、建立能不能做。資料庫、畫面、測試共用（純函式）。
/// 上層不在清單裡、繞成圈的（不該有，同步出錯時）當成第一層
/// </summary>
public sealed class FolderTree
{
    /// <summary>最多幾層（第一層是 1，同 Mac 的 AppDatabase.maxFolderDepth）</summary>
    public const int MaxDepth = 3;

    /// <summary>完整路徑的寫法：「產品 / 客戶 / 2026-12」（R153.6）</summary>
    public const string Separator = " / ";

    readonly Dictionary<long, Folder> byId = [];
    readonly Dictionary<long, long?> parents = [];
    /// <summary>每一層的資料夾（鍵 0 是第一層；id 從 1 開始），照 id</summary>
    readonly Dictionary<long, List<Folder>> children = [];

    public IReadOnlyList<Folder> All { get; }

    public FolderTree(IEnumerable<Folder> folders)
    {
        All = folders.ToList();
        foreach (var f in All) byId[f.Id] = f;
        foreach (var f in All)
        {
            var parent = EffectiveParent(f);
            parents[f.Id] = parent;
            if (!children.TryGetValue(parent ?? 0, out var list)) children[parent ?? 0] = list = [];
            list.Add(f);
        }
    }

    /// <summary>上層：不在清單裡、往上走會繞回自己（或超過清單的長度）時當成第一層</summary>
    long? EffectiveParent(Folder folder)
    {
        if (folder.ParentId is not long parent || !byId.ContainsKey(parent)) return null;
        var seen = new HashSet<long> { folder.Id };
        for (long? current = parent; current is long c; current = byId.TryGetValue(c, out var f) ? f.ParentId : null)
        {
            if (!seen.Add(c)) return null;
            if (!byId.ContainsKey(c)) break;
        }
        return parent;
    }

    public Folder? Get(long? id) => id is long folder && byId.TryGetValue(folder, out var f) ? f : null;

    public bool Contains(long id) => byId.ContainsKey(id);

    /// <summary>上層的 id；第一層、不在清單裡是 null</summary>
    public long? Parent(long id) => parents.GetValueOrDefault(id);

    /// <summary>這一層的資料夾（parent 是 null：第一層），照 id</summary>
    public IReadOnlyList<Folder> Children(long? parent) => children.TryGetValue(parent ?? 0, out var list) ? list : [];

    /// <summary>這一層的資料夾照名稱（同 Finder 的排法），一樣時照 id</summary>
    public List<Folder> SortedChildren(long? parent) =>
        Children(parent).OrderBy(f => f.Name, NaturalComparer.Instance).ThenBy(f => f.Id).ToList();

    public bool HasChildren(long id) => Children(id).Count > 0;

    /// <summary>名稱，從第一層到這一層；不在清單裡是空的</summary>
    public List<string> Path(long id)
    {
        var names = new List<string>();
        for (long? current = id; current is long c && byId.TryGetValue(c, out var f); current = Parent(c)) names.Insert(0, f.Name);
        return names;
    }

    /// <summary>完整路徑「A / B / C」；null、不在清單裡是空字串</summary>
    public string PathText(long? id) => id is long folder ? string.Join(Separator, Path(folder)) : "";

    /// <summary>第幾層（第一層是 1）；不在清單裡是 0</summary>
    public int Depth(long id) => Path(id).Count;

    /// <summary>子樹的高度：自己算 1，有子資料夾是 2…</summary>
    public int Height(long id) => 1 + Children(id).Select(c => Height(c.Id)).DefaultIfEmpty(0).Max();

    /// <summary>所有子孫（不含自己），照路徑的順序</summary>
    public List<long> Descendants(long id)
    {
        var result = new List<long>();
        void Walk(long parent)
        {
            foreach (var child in SortedChildren(parent))
            {
                result.Add(child.Id);
                Walk(child.Id);
            }
        }
        Walk(id);
        return result;
    }

    /// <summary>這個資料夾和所有子孫（看資料夾時的範圍，R153.3）</summary>
    public HashSet<long> WithDescendants(long id) => [id, .. Descendants(id)];

    /// <summary>
    /// 照路徑的順序（父在子前面，同一層照名稱；「移到…」「移到資料夾」的選單、依資料夾分組的組），Level 是縮排（第一層 0）
    /// </summary>
    public List<(Folder Folder, int Level)> Ordered()
    {
        var result = new List<(Folder, int)>();
        void Walk(long? parent, int level)
        {
            foreach (var child in SortedChildren(parent))
            {
                result.Add((child, level));
                Walk(child.Id, level + 1);
            }
        }
        Walk(null, 0);
        return result;
    }

    /// <summary>照完整路徑比（一層一層照名稱比，前面一樣時短的在前；自動加入照這個排，M§128.2）</summary>
    public int ComparePaths(long a, long b)
    {
        var (x, y) = (Path(a), Path(b));
        for (var i = 0; i < Math.Min(x.Count, y.Count); i++)
        {
            var c = NaturalComparer.Instance.Compare(x[i], y[i]);
            if (c != 0) return c;
        }
        return x.Count != y.Count ? x.Count.CompareTo(y.Count) : a.CompareTo(b);
    }

    public IComparer<long> PathComparer => Comparer<long>.Create(ComparePaths);

    /// <summary>
    /// 能不能在這裡建資料夾（parent 是 null：第一層，一定可以）：上層不在、已經是第三層、是共用資料夾時不行（R153.1、R153.7）
    /// </summary>
    public FolderProblem? CreateProblem(long? parent)
    {
        if (parent is not long p) return null;
        if (Get(p) is not { } folder) return FolderProblem.Missing;
        if (folder.Shared != 0) return FolderProblem.ParentShared;
        return Depth(p) >= MaxDepth ? FolderProblem.TooDeep : null;
    }

    /// <summary>
    /// 移到 parent 底下（null：第一層）不行的原因（R153.4、M§128.2）；可以（含原本就在那裡）是 null。
    /// 共用資料夾不能移、不能收；放進自己或自己的子孫；放完的深度＋子樹高度超過三層；新的那一層已經有同名的（不合併）
    /// </summary>
    public FolderProblem? MoveProblem(long id, long? parent)
    {
        if (Get(id) is not { } folder) return FolderProblem.Missing;
        if (parent == Parent(id)) return null;
        if (folder.Shared != 0) return FolderProblem.Shared;
        var depth = 0;
        if (parent is long p)
        {
            if (p == id || Descendants(id).Contains(p)) return FolderProblem.IntoItself;
            if (Get(p) is not { } target) return FolderProblem.Missing;
            if (target.Shared != 0) return FolderProblem.ParentShared;
            depth = Depth(p);
        }
        if (depth + Height(id) > MaxDepth) return FolderProblem.TooDeep;
        return Children(parent).Any(c => c.Id != id && c.Name == folder.Name) ? FolderProblem.NameTaken : null;
    }

    /// <summary>可以共用（R153.7、M§128.3 的 canShareFolder）：第一層、裡面沒有子資料夾</summary>
    public bool CanShare(long id) => Contains(id) && Parent(id) is null && !HasChildren(id);

    /// <summary>
    /// 照名稱或完整路徑找資料夾（MCP 的資料夾參數、控制通道；R153.8，同 Mac 的 MCPTools.folderScope）：先比名稱（同名的好幾個都算，照路徑排），
    /// 沒有同名的再照完整路徑「A / B」一層一層比（「/」前後的空白可有可無）
    /// </summary>
    public List<long> Find(string nameOrPath)
    {
        var wanted = nameOrPath.Trim();
        var named = All.Where(f => f.Name == wanted).Select(f => f.Id).OrderBy(id => id, PathComparer).ToList();
        if (named.Count > 0) return named;
        var parts = wanted.Split('/').Select(p => p.Trim()).ToList();
        return All.Where(f => Path(f.Id).SequenceEqual(parts)).Select(f => f.Id).OrderBy(id => id, PathComparer).ToList();
    }
}
