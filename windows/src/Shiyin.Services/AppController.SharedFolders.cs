using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>
/// 共用資料夾的操作（R151、M§126.2，同 Mac 的 SharedFolderActions）：共用、加人、移除、改名、停止共用、離開；移進共用資料夾時同事還看不到的說明。
/// 對伺服器做的事都先送到伺服器、成功才改這台
/// </summary>
public sealed partial class AppController
{
    /// <summary>
    /// 移進共用資料夾、同事還看不到（雲端紀錄沒打開、這幾場不同步）時：主視窗跳說明（ids、資料夾 id）。沒有（測試、MCP）時照樣移過去
    /// </summary>
    public Action<IReadOnlyList<long>, long>? SharedMovePrompt { get; set; }

    /// <summary>這個帳號有共用資料夾（公司的伺服器、公司打開了這個模組和雲端紀錄）：沒有時看不到「共用…」（R151.7）</summary>
    public bool CanShareFolders => Enterprise is { IsCloud: false, Account: { SharedFolders: true, Records: true } };

    /// <summary>「共用…」停用時的說明（R153.7）</summary>
    public static string SubfolderShareHelp => L.T("子資料夾、有子資料夾的資料夾不能共用");

    /// <summary>0 一般、1 我建立的、2 我加入的</summary>
    public int FolderSharing(long? id) => Db.FolderById(id)?.Shared ?? 0;

    /// <summary>上一次同步拿到的成員、場數、網頁版</summary>
    public SharedFolders.Remote? SharedFolderInfo(long? id) =>
        Db.FolderById(id)?.CloudId is { } cloudId && Cloud?.Shared.TryGetValue(cloudId, out var remote) == true ? remote : null;

    /// <summary>網頁版的這個資料夾（同雲端紀錄的「在網頁上看」）</summary>
    public Uri? SharedFolderWebUrl(long? id)
    {
        if (Db.FolderById(id) is not { Shared: not 0, CloudId: { } cloudId } || Enterprise?.SavedUrl is not { } baseUrl) return null;
        return SharedFolders.WebUrl(baseUrl, SharedFolderInfo(id)?.WebPath ?? $"/records/shared/{cloudId}");
    }

    /// <summary>側欄滑過去看的：「共用資料夾・王小明 建立的・3 位成員」</summary>
    public string SharedFolderHelp(long id)
    {
        if (SharedFolderInfo(id) is not { } info) return L.T("共用資料夾");
        var owner = info.IsOwner ? L.T("你建立的") : L.F("%@ 建立的", info.Owner.Display);
        return L.F("共用資料夾・%@・%lld 位成員", owner, info.Members.Count + 1);
    }

    SharedFolders Api => new(Enterprise ?? throw EnterpriseException.Of(EnterpriseFailure.LoginExpired));

    // MARK: 對伺服器做的事

    /// <summary>共用（R151.1）：用資料夾的雲端 id 建共用資料夾、成員是選的人；裡面已經同步過的會議重新推一次（帶 sharedFolder）。失敗時丟出（視窗寫出來）</summary>
    public async Task ShareFolder(long id, IReadOnlyList<string> emails)
    {
        if (Db.FolderById(id) is not { } folder) return;
        // 子資料夾、有子資料夾的不能共用（R153.7）：選單停用了，這裡是控制通道、共用視窗開著時剛好移動了
        if (!CanShareFolder(id)) throw new InvalidOperationException(SubfolderShareHelp);
        var cloudId = Db.EnsureFolderCloudId(id);
        Cloud?.SharedEdit();
        SharedFolders.Remote remote;
        try { remote = await Api.Create(cloudId, folder.Name, emails); }
        catch (EnterpriseException e) when (e.ServerKind == "exists")
        {
            // 這個 id 是以前加入的共用資料夾留下的（離開、被移除之後留在這台的同名資料夾）：換一個自己的再建
            cloudId = Db.RenewFolderCloudId(id);
            remote = await Api.Create(cloudId, folder.Name, emails);
        }
        Db.MarkFolderShared(id, Cloud?.Account);
        Cloud?.SharedEdit();
        Cloud?.RememberShared(cloudId, remote);
        Cloud?.RefreshCounts();
        Changed?.Invoke(null);
        Notice?.Invoke(L.F("已共用「%@」給 %lld 位同事", folder.Name, remote.Members.Count));
        if (Cloud is { } cloud) _ = Task.Run(cloud.Sync);
    }

    /// <summary>加人（建立的人）。失敗時丟出（視窗寫出來）</summary>
    public async Task AddSharedFolderMembers(long id, IReadOnlyList<string> emails)
    {
        if (Db.FolderById(id)?.CloudId is not { } cloudId) return;
        var remote = await Api.Update(cloudId, add: emails);
        Cloud?.RememberShared(cloudId, remote);
    }

    /// <summary>移除一個人（建立的人）：他放的會議回到他自己的雲端紀錄（伺服器處理）。失敗時丟出（視窗寫出來）</summary>
    public async Task RemoveSharedFolderMember(long id, string email)
    {
        if (Db.FolderById(id)?.CloudId is not { } cloudId) return;
        var remote = await Api.Update(cloudId, remove: [email]);
        Cloud?.RememberShared(cloudId, remote);
    }

    /// <summary>停止共用（建立的人，確認過）：成員看不到了，大家自己的會議留在自己的拾音裡。成功才把這台的資料夾變回一般的；回傳成功沒</summary>
    public async Task<bool> StopSharingFolder(long id, bool quiet = false)
    {
        if (Db.FolderById(id) is not { CloudId: { } cloudId } folder) return false;
        Cloud?.SharedEdit();
        try { await Api.Stop(cloudId); }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException)
        {
            Error?.Invoke(e.Message);
            return false;
        }
        Db.MarkFolderNotShared(id);
        Cloud?.SharedEdit();
        Cloud?.RememberShared(cloudId, null);
        Changed?.Invoke(null);
        if (!quiet) Notice?.Invoke(L.F("已停止共用「%@」", folder.Name));
        return true;
    }

    /// <summary>離開（成員，確認過）：這台的資料夾變回一般的，自己放的會議留著（伺服器把它們移出共用）</summary>
    public async Task<bool> LeaveSharedFolder(long id)
    {
        if (Db.FolderById(id) is not { CloudId: { } cloudId } folder) return false;
        Cloud?.SharedEdit();
        try { await Api.Leave(cloudId); }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException)
        {
            Error?.Invoke(e.Message);
            return false;
        }
        Db.MarkFolderNotShared(id);
        Cloud?.SharedEdit();
        Cloud?.RememberShared(cloudId, null);
        Changed?.Invoke(null);
        Notice?.Invoke(L.F("已離開「%@」，你放的會議留在這台電腦的同名資料夾", folder.Name));
        return true;
    }

    /// <summary>我建立的共用資料夾改名：先送到伺服器，成功才改這台（伺服器的名稱就是最新的，M§126.2）；送不出去時不改、說原因</summary>
    public async Task RenameSharedFolder(long id, string name)
    {
        if (Db.FolderById(id) is not { Shared: 1, CloudId: { } cloudId }) return;
        try
        {
            Cloud?.SharedEdit();
            var remote = await Api.Update(cloudId, name: name);
            Db.SetFolderName(id, name);
            Cloud?.SharedEdit();
            Cloud?.RememberShared(cloudId, remote);
            Changed?.Invoke(null);
        }
        // 名稱被這台別的資料夾用掉（改名的視窗會擋，控制通道、同步中剛好建了同名的）：資料庫不收，同樣說沒有改名
        catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException or Microsoft.Data.Sqlite.SqliteException)
        {
            Error?.Invoke(L.F("沒有改名：%@", e.Message));
        }
    }

    // MARK: 移進共用資料夾（M§126.2）

    /// <summary>這幾場移進共用資料夾，同事還看不到：雲端紀錄沒打開，或有一場不同步（只存之後的、不再同步這場）</summary>
    public bool SharedMoveNeedsCloud(IReadOnlyList<long> ids, long? folderId)
    {
        if (FolderSharing(folderId) == 0 || Cloud is not { Account: not null } cloud) return false;
        if (!cloud.Enabled) return true;
        return ids.Any(id => cloud.Status(id) is not { } status || !(status.Synced || status.Dirty != 0));
    }

    /// <summary>自動放進共用資料夾（條件、建議）時：同事還看不到的話接在提示後面（不跳彈窗，M§126.2）</summary>
    public string SharedFolderHint(IReadOnlyList<long> ids, long? folderId)
    {
        if (!SharedMoveNeedsCloud(ids, folderId)) return "";
        return Cloud?.Enabled == true ? L.T("。這場不同步，要存到雲端同事才看得到") : L.T("。要打開雲端紀錄（這場也要同步）同事才看得到");
    }
}
