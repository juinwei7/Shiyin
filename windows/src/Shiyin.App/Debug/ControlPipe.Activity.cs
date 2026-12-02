#if DEBUG
using System.Text.Json.Nodes;
using Shiyin.Services;

namespace Shiyin.App.Debug;

/// <summary>
/// 控制通道：動態、公告（R146、M§123.5、design-windows §11.73）。名稱同 Mac 的 DebugControl：Mac 寫到檔案的這裡直接回 JSON，給了路徑也寫檔
/// </summary>
public static partial class ControlPipe
{
    /// <summary>activity [輸出.json]（內容、紅點、開著沒）、activity open|close（打開、關掉鈴鐺的動態）、announcements fetch（馬上拿一次公告，不管 60 秒，拿完再回）</summary>
    static JsonNode? Activity(AppHost host, MainWindow? main, string[] args)
    {
        switch (args.FirstOrDefault())
        {
            case "activity" when args.Length > 1 && args[1] == "open":
                main?.Activity.Show(null);
                return Ok;
            case "activity" when args.Length > 1 && args[1] == "close":
                main?.Activity.Close();
                return Ok;
            case "activity":
                var state = ActivityState(host, main);
                if (args.Length > 1) File.WriteAllText(args[1], state.ToJsonString());
                return state;
            case "announcements" when args.Length > 1 && args[1] == "fetch":
                return Later(async () =>
                {
                    await host.Announcements.Refresh(force: true);
                    return ActivityState(host, main);
                });
            default:
                return null;
        }
    }

    static JsonObject ActivityState(AppHost host, MainWindow? main)
    {
        var activity = host.Activity;
        var lastSeen = activity.LastSeen;
        return new JsonObject
        {
            ["hasUnseen"] = activity.HasUnseen,
            ["open"] = main?.Activity.IsOpen ?? false,
            ["lastSeen"] = lastSeen is { } seen ? ActivityLog.DateString(seen) : "",
            ["server"] = host.Announcements.ServerKey,
            ["items"] = new JsonArray([.. activity.Items.Select(item =>
            {
                var meeting = item.MeetingId is long id ? host.Db.Meeting(id) : null;
                var (title, detail) = ActivityLog.Display(item, meeting, host.Enterprise.IsCloud);
                return (JsonNode)new JsonObject
                {
                    ["id"] = item.Id, ["kind"] = ActivityLog.KindName(item.Kind), ["title"] = title, ["detail"] = detail, ["when"] = ActivityLog.When(item.Date),
                    ["meetingId"] = item.MeetingId ?? 0, ["unseen"] = lastSeen is not { } s || item.Date > s,
                    ["level"] = item.Announcement is { } a ? ActivityLog.LevelName(a.Level) : "", ["url"] = item.Announcement?.Url ?? "",
                };
            })]),
        };
    }
}
#endif
