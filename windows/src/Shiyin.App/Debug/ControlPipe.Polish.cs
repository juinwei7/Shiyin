#if DEBUG
using System.Text.Json.Nodes;

namespace Shiyin.App.Debug;

/// <summary>
/// 控制通道：聲紋不被帶歪（M§104.4、design-windows §11.63）。名稱、參數同 Mac 的 DebugControl；Mac 寫到檔案的（personmeetings）這裡直接回傳 JSON
/// </summary>
public static partial class ControlPipe
{
    static JsonNode? Polish(AppHost host, MainWindow? main, string[] args)
    {
        if (args.Length == 0) return null;
        long? Id(int i) => args.Length > i && long.TryParse(args[i], out var v) ? v : null;
        switch (args[0])
        {
            // speaker <會議 id> <說話者> <名字> [learn=0|1]：改說話者的名字；learn 是「用這段聲音認得他」（M§104.4），沒給時照上次的選擇
            case "speaker" when args.Length > 3 && Id(1) is long meetingId && int.TryParse(args[2], out var idx):
            {
                var learn = args.Skip(4).FirstOrDefault(a => a.StartsWith("learn=", StringComparison.Ordinal)) is { } flag ? flag == "learn=1" : (bool?)null;
                host.Controller.RenameSpeaker(meetingId, idx, args[3], learnVoice: learn);
                return Ok;
            }
            // meetingvoice <人的 id> <會議 id> on|off：人物頁的「用／不要用這場的聲音認他」（R130.4）
            case "meetingvoice" when args.Length > 3 && Id(1) is long personId && Id(2) is long voiceMeeting && host.Db.Meeting(voiceMeeting) is { } meeting:
                host.Controller.SetMeetingVoice(personId, meeting, args[3] == "on");
                return Ok;
            // personmeetings <人的 id>：人物頁的會議，含 usesVoice、canUseVoice 和 voiceMeetings
            case "personmeetings" when Id(1) is long person:
            {
                var overview = host.Db.PeopleOverview().FirstOrDefault(p => p.Id == person);
                return new JsonObject
                {
                    ["voiceMeetings"] = overview?.VoiceMeetings ?? -1,
                    ["meetings"] = new JsonArray([.. host.Db.PersonMeetings(person).Select(m => (JsonNode)new JsonObject
                    {
                        ["meetingId"] = m.Id, ["usesVoice"] = m.UsesVoice, ["canUseVoice"] = m.CanUseVoice,
                    })]),
                };
            }
        }
        return null;
    }
}
#endif
