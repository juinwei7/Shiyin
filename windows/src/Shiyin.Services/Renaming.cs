using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>
/// 重新命名的對話框要改的東西（R102、M§76、design-windows §11.35，同 Mac 的 Store/RenameTarget.swift）：
/// 會議、資料夾、新資料夾（建立後把這幾場會議移進去）、人物、重點標記（定期會議 D177 拿掉）
/// </summary>
public abstract record RenameTarget
{
    public sealed record Meeting(long Id) : RenameTarget;
    /// <summary>資料夾（id，R118）</summary>
    public sealed record Folder(long Id) : RenameTarget;
    /// <summary>新資料夾：Ids 是要移進去的會議（「+」建的是空的）；Parent 有給時是「新增子資料夾…」（R153.1），建在那個資料夾裡</summary>
    public sealed record NewFolder(IReadOnlyList<long> Ids, long? Parent = null) : RenameTarget;
    public sealed record Person(long Id) : RenameTarget;
    public sealed record Bookmark(long Id) : RenameTarget;

    /// <summary>DEBUG 的 state（renameTarget）：同 Mac 的 "\(self)"，例如 meeting(42)、folder(3)、newFolder([1, 2])、newSubfolder(3)（新增子資料夾）</summary>
    public string Key => this switch
    {
        Meeting m => $"meeting({m.Id})",
        Folder f => $"folder({f.Id})",
        NewFolder { Parent: long parent } => $"newSubfolder({parent})",
        NewFolder n => $"newFolder([{string.Join(", ", n.Ids)}])",
        Person p => $"person({p.Id})",
        Bookmark b => $"bookmark({b.Id})",
        _ => "",
    };
}

/// <summary>重新命名說話者建議列表裡的認識的人</summary>
public sealed record SpeakerPersonSuggestion(long Id, string Name, bool IsMe = false);

/// <summary>重新命名的規則（同 Mac 的 renameConflict、RenameSheet 的 canSave）：純函式，畫面和測試共用</summary>
public static class Renaming
{
    /// <summary>
    /// 名字空白不能存；沒改也不能存（新資料夾沒有原本的名字，有字就能建立）。「+」建空的資料夾時（沒有會議）同名的已經有就不能建（R104，conflict 是 Conflict 的結果）
    /// </summary>
    public static bool CanSave(RenameTarget target, string original, string name, string? conflict = null)
    {
        var trimmed = name.Trim();
        return trimmed.Length > 0 && (target is RenameTarget.NewFolder || trimmed != original) && !(IsEmptyNewFolder(target) && conflict is not null);
    }

    /// <summary>
    /// 重新命名說話者的「儲存」（R160.2、M§135.2，同 Mac 的 RenameSpeakerSheet 的 canSave）：名字空白不能存；沒改也不能存，
    /// 但「用這段聲音認得他」有顯示（learnShown）而且勾選改了時可以（只改勾選也要存，R130.2）。previousLearn 是這位說話者上次的選擇
    /// </summary>
    public static bool CanSaveSpeaker(string current, string name, bool learnShown, bool learn, bool? previousLearn)
    {
        var trimmed = name.Trim();
        return trimmed.Length > 0 && (trimmed != current || (learnShown && learn != previousLearn));
    }

    /// <summary>
    /// 重新命名說話者的人物建議（R160.2，同 Mac 的 SpeakerRename.peopleSuggestions）：只看 people。
    /// 回傳照名字不分大小寫排序、同名字時 Id 小的在前
    /// </summary>
    /// <param name="people">認識的人</param>
    /// <param name="query">去頭尾空白後用來過濾的子字串；空的列出全部，否則名字含子字串、不分大小寫</param>
    public static List<SpeakerPersonSuggestion> SpeakerPeopleSuggestions(IEnumerable<SpeakerPersonSuggestion> people, string query)
    {
        var needle = query.Trim();
        var matched = needle.Length == 0
            ? people
            : people.Where(p => p.Name.Contains(needle, StringComparison.OrdinalIgnoreCase));
        return matched
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Id)
            .ToList();
    }

    /// <summary>
    /// 重新命名說話者的說明（R160.2，同 Mac 的 RenameSpeakerSheet.hint）：名字空白時說不能空；「用這段聲音認得他」有顯示時不再寫「記住聲音」；
    /// 聲紋自動帶入的名字前面加一句
    /// </summary>
    public static string SpeakerHint(bool automatic, bool learnShown, bool empty)
    {
        if (empty) return L.T("名字不能是空的。");
        var usage = learnShown ? L.T("整場逐字稿和之後的會議紀錄都會用這個名字。")
            : L.T("整場逐字稿和之後的會議紀錄都會用這個名字；拾音也會記住這個人的聲音，之後的會議自動帶入。");
        return automatic ? L.T("這個名字是拾音認出聲音後自動帶入的，不對的話直接改，或按「不是他」。") + usage : usage;
    }

    /// <summary>「資料夾」標題的「+」建的空資料夾（R104）、「新增子資料夾…」（R153.1）；從會議的選單建的新資料夾會把會議移進去</summary>
    public static bool IsEmptyNewFolder(RenameTarget target) => target is RenameTarget.NewFolder { Ids.Count: 0 };

    /// <summary>資料夾都在第一層（還沒有子資料夾時、測試）</summary>
    public static string? Conflict(RenameTarget target, string name, IEnumerable<(long Id, string Name)> folders, IEnumerable<(long Id, string Name)> people) =>
        Conflict(target, name, folders.Select(f => (f.Id, f.Name, (long?)null)), people);

    /// <summary>
    /// 改成這個名字會跟別的東西合併時，那個東西的名字（說明換成合併的提醒）：同一層別的資料夾同名（區分大小寫，同資料庫；子資料夾 R153.2，
    /// Parent 是上層）、人物同名（大小寫不分，同 AppDatabase.RenamePerson）。其他是 null
    /// </summary>
    public static string? Conflict(RenameTarget target, string name, IEnumerable<(long Id, string Name, long? Parent)> folders, IEnumerable<(long Id, string Name)> people)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return null;
        var list = folders.ToList();
        return target switch
        {
            RenameTarget.Folder f => list.Any(x => x.Name == trimmed && x.Id != f.Id && x.Parent == list.FirstOrDefault(y => y.Id == f.Id).Parent) ? trimmed : null,
            RenameTarget.NewFolder n => list.Any(x => x.Name == trimmed && x.Parent == n.Parent) ? trimmed : null,
            RenameTarget.Person p => people.Where(x => x.Id != p.Id && string.Equals(x.Name, trimmed, StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Name).FirstOrDefault(),
            _ => null,
        };
    }
}

public sealed partial class AppController
{
    /// <summary>
    /// 對話框打開時輸入框裡的字：從資料庫讀（人物、標記不靠畫面上的列表；Mac 驗收時人物列表沒打開過，輸入框是空的）。
    /// 會議沒取過標題時是顯示的標題（檔名）
    /// </summary>
    public string CurrentName(RenameTarget target) => target switch
    {
        RenameTarget.Meeting m => Db.Meeting(m.Id) is { } meeting ? (meeting.Title.Length == 0 ? meeting.DisplayTitle : meeting.Title) : "",
        RenameTarget.Folder f => Db.FolderName(f.Id),
        RenameTarget.Person p => Db.PeopleOverview().FirstOrDefault(x => x.Id == p.Id)?.Name ?? "",
        RenameTarget.Bookmark b => Db.Bookmark(b.Id)?.Label ?? "",
        _ => "",
    };

    /// <summary>
    /// 對話框按「儲存」（新資料夾是「建立並移入」）：走原本的動作。會議只改標題（日期、與會者照舊；改了會鎖住標題，整理時不再取名）；
    /// 資料夾改成已經有的名字時合併進那一個（M§92.2）；人物改成已經有的名字時合併過去（AppDatabase.RenamePerson）。空白、沒改的不存。
    /// 回傳資料夾改名後留下的資料夾 id（合併時不是原本的，正在看原本那個時畫面換過去）；其他是 null
    /// </summary>
    public long? CommitRename(RenameTarget target, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return null;
        switch (target)
        {
            case RenameTarget.Meeting m:
                if (Db.Meeting(m.Id) is null || trimmed == CurrentName(target)) return null;
                UpdateInfo(m.Id, trimmed);
                break;
            case RenameTarget.Folder f: return RenameFolder(f.Id, trimmed);
            // 「+」建的是空的資料夾（R104），「新增子資料夾…」建在那個資料夾裡（R153.1），從會議的選單建的會把會議移進去
            case RenameTarget.NewFolder n when n.Ids.Count == 0: CreateFolder(trimmed, n.Parent); break;
            case RenameTarget.NewFolder n: MoveToNewFolder(n.Ids, trimmed); break;
            case RenameTarget.Person p: RenamePerson(p.Id, trimmed); break;
            case RenameTarget.Bookmark b:
                if (Db.Bookmark(b.Id) is { } bookmark) RenameBookmark(bookmark.MeetingId, b.Id, trimmed);
                break;
        }
        return null;
    }
}
