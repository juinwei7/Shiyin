using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>
/// 用郵件分享匯出的檔案時預先填好的標題和內文（R134、M§108、design-windows §11.65）：字跟 Mac 的 ShareMailText 一樣，介面語言
/// </summary>
public static class ShareMailText
{
    /// <summary>官網（R134.4）：英文介面連到英文版</summary>
    public static string Website => L.English ? "https://shiyin.weibuilds.com/en/" : "https://shiyin.weibuilds.com/";

    /// <summary>「&lt;會議名稱&gt;（&lt;日期&gt;）」</summary>
    public static string Subject(Meeting meeting) => L.F("%@（%@）", meeting.DisplayTitle, meeting.MeetingDate);

    public static string Body(ExportItem item, Meeting meeting, bool hasAudio)
    {
        var (title, date) = (meeting.DisplayTitle, meeting.MeetingDate);
        switch (item)
        {
            case ExportItem.Package:
                var contents = hasAudio ? L.T("會議紀錄、逐字稿和錄音") : L.T("會議紀錄和逐字稿");
                return L.F("附件是「%@」（%@）的拾音會議檔。裝了拾音的話直接打開，%@都會匯入。", title, date, contents)
                    + "\n\n" + L.F("還沒有拾音：%@", Website);
            case ExportItem.Notes:
                var intro = L.F("附件是「%@」（%@）的會議紀錄。", title, date);
                var summary = (meeting.DecodedNotes?.Summary ?? []).Select(i => i.Text).Where(t => t.Length > 0).ToList();
                return summary.Count == 0 ? intro : intro + "\n\n" + L.T("摘要：") + "\n" + string.Join("\n", summary.Select(t => "・" + t));
            case ExportItem.MindMap:
                return L.F("附件是「%@」（%@）的心智圖。", title, date);
            case ExportItem.Transcript:
                return L.F("附件是「%@」（%@）的逐字稿。", title, date);
            default:
                return L.F("附件是「%@」（%@）的錄音。", title, date);
        }
    }
}
