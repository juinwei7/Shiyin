#if DEBUG
using System.Text;
using System.Text.Json.Nodes;
using Shiyin.Services;

namespace Shiyin.App.Debug;

/// <summary>
/// 控制通道：雲端紀錄（M§117、design-windows §11.72）。名稱同 Mac 的 DebugControl 的 cloud；Mac 寫到檔案的這裡直接回 JSON（sync 等一輪做完才回）
/// </summary>
public static partial class ControlPipe
{
    /// <summary>
    /// cloud enable [all]、disable、sync（跑一輪再回狀態）、state、add &lt;會議 id&gt;、exclude &lt;會議 id&gt;、
    /// wipe（刪掉雲端上的全部）；模擬編輯：title &lt;會議 id&gt; &lt;標題&gt;、segment &lt;會議 id&gt; &lt;第幾段，從 0&gt; &lt;文字&gt;、folder &lt;會議 id&gt; &lt;資料夾名稱&gt;
    /// </summary>
    static JsonNode? Cloud(AppHost host, string[] args)
    {
        if (args.Length < 2 || args[0] != "cloud") return null;
        var cloud = host.Cloud;
        var controller = host.Controller;
        long Id(int i) => args.Length > i && long.TryParse(args[i], out var v) ? v : -1;
        switch (args[1])
        {
            case "enable": cloud.Enable(all: args.Length > 2 && args[2] == "all"); break;
            case "disable": cloud.Disable(); break;
            case "sync": return Later(async () => { await cloud.Sync(); return cloud.DebugState(); });
            case "state": return cloud.DebugState();
            case "add": cloud.Add(Id(2)); break;
            case "exclude": return Later(async () => { await cloud.Exclude(Id(2)); return cloud.DebugState(); });
            case "wipe": return Later(async () => { await cloud.DeleteRemote(); return cloud.DebugState(); });
            case "title" when args.Length > 3:
                if (controller.Db.Meeting(Id(2)) is { } meeting) controller.UpdateInfo(Id(2), args[3], meeting.MeetingDate, meeting.Participants);
                break;
            case "segment" when args.Length > 4:
                if (controller.Db.Segments(Id(2)).Skip(int.TryParse(args[3], out var n) ? n : 0).FirstOrDefault() is { Id: { } segment })
                    controller.UpdateSegment(Id(2), segment, args[4]);
                break;
            case "folder" when args.Length > 3:
                controller.MoveToFolder(Id(2), controller.Db.CreateFolder(args[3]));
                break;
            default: return null;
        }
        return Ok;
    }

    /// <summary>
    /// 本機只留最近的錄音（R152、M§127），名稱同 Mac：localaudio &lt;天數&gt;（0 是關；寫進這次 SHIYIN_HOME 的 settings.json，測試一律用暫存的）、
    /// offloadnow [往後幾天]（馬上跑一輪，可以假裝是幾天後；回移走了哪幾場）、requestaudio &lt;會議 id&gt;（等於按會議頁的「下載」）。
    /// 每場的 audioLocal、audioUsedAt 看 cloud state
    /// </summary>
    static JsonNode? LocalAudioCommand(AppHost host, string[] args)
    {
        switch (args.FirstOrDefault())
        {
            case "localaudio" when args.Length > 1 && int.TryParse(args[1], out var days):
                host.Settings.Set(AppSettings.LocalAudioDaysKey, Math.Max(0, days));
                return Ok;
            case "offloadnow":
                var ahead = args.Length > 1 && double.TryParse(args[1], System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
                return Later(async () =>
                {
                    var removed = await host.Controller.OffloadLocalAudio(DateTimeOffset.Now.AddDays(ahead));
                    return new JsonObject { ["ok"] = true, ["removed"] = new JsonArray(removed.Select(id => (JsonNode)id).ToArray()) };
                });
            case "requestaudio" when args.Length > 1 && long.TryParse(args[1], out var id):
                host.Controller.DownloadCloudAudio([id]);
                return Ok;
            default: return null;
        }
    }

    /// <summary>
    /// 共用資料夾（R151、M§126.4），名稱同 Mac 的 sharedfolder；資料夾用名稱，信箱用逗號分開，Mac 寫到檔案的這裡直接回 JSON（要等伺服器的等做完才回）：
    /// state、sync（雲端紀錄跑一輪再回 state）、ui &lt;資料夾&gt;（共用的視窗）、share &lt;資料夾&gt; &lt;信箱,…&gt;、add &lt;資料夾&gt; &lt;信箱,…&gt;、
    /// remove &lt;資料夾&gt; &lt;信箱&gt;、stop|leave &lt;資料夾&gt;（直接做）、stopui|leaveui &lt;資料夾&gt;（打開確認）、move &lt;會議 id&gt; &lt;資料夾&gt;（同拖進去，會跳說明）、
    /// rawput &lt;會議的雲端 id&gt; &lt;共用資料夾 id&gt;（直接 PUT 一場帶 sharedFolder，看 403 的處理）、rawpatch &lt;共用資料夾 id&gt; &lt;名稱&gt;（直接改名，成員送是 not_owner）
    /// </summary>
    static JsonNode? SharedFolderCommand(AppHost host, MainWindow? main, string[] args)
    {
        if (args.Length < 2 || args[0] != "sharedfolder") return null;
        var controller = host.Controller;
        long? Named(int i) => args.Length > i ? FolderNamed(host, args[i]) : null;
        string[] Emails(int i) => args.Length > i ? args[i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
        // 結果：成功沒、錯誤（伺服器的訊息）、還登入著沒（403 not_member、not_owner 不能登出）
        JsonNode Result(Exception? error) => new JsonObject
        {
            ["ok"] = error is null, ["error"] = error?.Message ?? "", ["kind"] = (error as EnterpriseException)?.ServerKind ?? "",
            ["unknown"] = error is SharedFolders.UnknownMembersException u ? new JsonArray([.. u.Emails.Select(e => (JsonNode)e)]) : null,
            ["signedIn"] = host.Enterprise.HasAccount && host.Enterprise.ExpiredMessage is null,
        };
        JsonNode Run(Func<Task> work) => Later(async () =>
        {
            try { await work(); return Result(null); }
            // 全部接住寫進結果（同共用視窗的 Run）：只接伺服器的那幾種時，規則擋下的（子資料夾不能共用的 InvalidOperationException）
            // 會在控制通道的執行緒上沒人接，整個 app 結束（2026-12-06 虛擬機 sharedfolder share 有子資料夾的資料夾）
            catch (Exception e) { return Result(e); }
        });
        switch (args[1])
        {
            case "state": return SharedFolderState(host);
            case "sync": return Later(async () => { await host.Cloud.Sync(); return SharedFolderState(host); });
            case "ui" when Named(2) is long folder && main is not null: _ = SharedFolderDialog.Show(main, folder); break;
            case "share" when Named(2) is long folder: return Run(() => controller.ShareFolder(folder, Emails(3)));
            case "add" when Named(2) is long folder: return Run(() => controller.AddSharedFolderMembers(folder, Emails(3)));
            case "remove" when Named(2) is long folder && args.Length > 3: return Run(() => controller.RemoveSharedFolderMember(folder, args[3]));
            case "stop" when Named(2) is long folder: return Later(async () => Result(await controller.StopSharingFolder(folder) ? null : new InvalidOperationException("stop failed")));
            case "leave" when Named(2) is long folder: return Later(async () => Result(await controller.LeaveSharedFolder(folder) ? null : new InvalidOperationException("leave failed")));
            case "stopui" when Named(2) is long folder && main is not null: _ = SharedFolderDialog.ConfirmStop(main, folder); break;
            case "leaveui" when Named(2) is long folder && main is not null: _ = SharedFolderDialog.ConfirmLeave(main, folder); break;
            case "move" when args.Length > 3 && long.TryParse(args[2], out var meeting) && Named(3) is long folder: controller.MoveToFolder([meeting], folder); break;
            case "rawput" when args.Length > 3:
                return Run(async () =>
                {
                    var body = new JsonObject
                    {
                        ["baseRevision"] = 0, ["meta"] = new JsonObject { ["title"] = "debug" },
                        ["content"] = new JsonObject { ["bytes"] = 1, ["sha256"] = CloudRecordsDebugSha }, ["audio"] = null, ["sharedFolder"] = args[3],
                    };
                    var response = await host.Enterprise.CallRaw(HttpMethod.Put, $"api/v1/records/{args[2]}",
                        new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), expireOnForbidden: false);
                    if (response.Status is < 200 or >= 300) throw EnterpriseServer.Failure(response.Status, response.Text, host.Enterprise.IsCloud);
                });
            case "rawpatch" when args.Length > 3: return Run(() => new SharedFolders(host.Enterprise).Update(args[2], name: args[3]));
            default: return null;
        }
        return Ok;
    }

    /// <summary>rawput 的內容（一個位元組 "x"）的 sha256</summary>
    const string CloudRecordsDebugSha = "2d711642b726b04401627ca9fbac32f5c8530fb1903cc4db02258717921a4881";

    /// <summary>sharedfolder state：資料夾（共用的狀態、同事放的場數、裡面的會議、網頁版）、上一次 GET shared、開著的視窗和說明、通知</summary>
    static JsonObject SharedFolderState(AppHost host)
    {
        var controller = host.Controller;
        var meetings = host.Db.MeetingRows();
        return new JsonObject
        {
            ["canShare"] = controller.CanShareFolders, ["cloudEnabled"] = host.Cloud.Enabled,
            ["folders"] = new JsonArray([.. host.Db.Folders().Select(f => (JsonNode)new JsonObject
            {
                ["id"] = f.Id, ["name"] = f.Name, ["cloudId"] = f.CloudId ?? "", ["shared"] = f.Shared, ["sharedOthers"] = f.SharedOthers,
                ["meetings"] = new JsonArray([.. meetings.Where(m => m.Meeting.FolderId == f.Id).Select(m => (JsonNode)m.Meeting.DisplayTitle)]),
                ["web"] = controller.SharedFolderWebUrl(f.Id)?.ToString() ?? "",
            })]),
            ["remote"] = new JsonArray([.. host.Cloud.Shared.Values.Select(r => (JsonNode)new JsonObject
            {
                ["id"] = r.Id, ["name"] = r.Name, ["owner"] = r.IsOwner, ["ownerEmail"] = r.Owner.Email,
                ["members"] = new JsonArray([.. r.Members.Select(m => (JsonNode)m.Email)]), ["mine"] = r.Mine, ["others"] = r.Others, ["webUrl"] = r.WebPath,
            })]),
            ["sharing"] = SharedFolderDialog.Current is { } dialog ? host.Db.FolderName(dialog.FolderId) : "",
            ["sharingProblem"] = SharedFolderDialog.Current?.Problem ?? "",
            ["movePrompt"] = SharedFolderDialog.MovePromptOpen is { } prompt
                ? new JsonObject { ["ids"] = new JsonArray([.. prompt.Ids.Select(i => (JsonNode)i)]), ["folder"] = host.Db.FolderName(prompt.Folder) } : null,
            ["sheet"] = Dialogs.OpenSheet ?? "",
            ["phase"] = host.Cloud.DebugState()["phase"]?.DeepClone(),
            ["signedIn"] = host.Enterprise.HasAccount && host.Enterprise.ExpiredMessage is null,
            ["lastToast"] = host.Notifier.LastShown is { } toast ? new JsonObject { ["title"] = toast.Title, ["body"] = toast.Body } : null,
        };
    }
}
#endif
