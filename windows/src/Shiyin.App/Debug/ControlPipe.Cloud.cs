#if DEBUG
using System.Text.Json.Nodes;
using Shiyin.Services;

namespace Shiyin.App.Debug;

/// <summary>
/// 控制通道：雲端紀錄（M§117、design-windows §11.72）。名稱同 Mac 的 DebugControl 的 cloud；Mac 寫到檔案的這裡直接回 JSON（sync 等一輪做完才回）
/// </summary>
public static partial class ControlPipe
{
    /// <summary>
    /// cloud enable [all]、disable、sync（跑一輪再回狀態）、state、resolve &lt;會議 id&gt; &lt;remote|local|both&gt;、add &lt;會議 id&gt;、exclude &lt;會議 id&gt;、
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
            case "resolve" when args.Length > 3:
                var choice = args[3] switch { "remote" => CloudRecords.Resolution.UseRemote, "local" => CloudRecords.Resolution.KeepLocal, _ => CloudRecords.Resolution.KeepBoth };
                return Later(async () => { await cloud.Resolve(Id(2), choice); return cloud.DebugState(); });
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
}
#endif
