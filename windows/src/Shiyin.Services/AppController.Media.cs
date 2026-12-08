using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>從網址匯入影片、音檔（R156、M§131.5，同 Mac 的 MediaImportActions）</summary>
public sealed partial class AppController
{
    /// <summary>「從網址匯入」的預覽按了「匯入」：建好這場會議（還沒有錄音）、排下載工作；回傳新會議的 id</summary>
    public long? ImportMedia(MediaLink link, MediaInfo info, string templateId, MeetingLanguage language, long? folder)
    {
        if (!MediaImport.Consented(Settings)) return null;
        long? created = null;
        if (!Perform(null, () =>
        {
            var title = info.Title.Trim();
            var meeting = Db.InsertMeeting(new Meeting
            {
                Title = title, TitleLocked = title.Length > 0, MeetingDate = info.UploadDate ?? DateText.String(Importer.Today),
                SourceFilename = title, TemplateId = templateId, Source = "url", SourceUrl = link.Url.AbsoluteUri, FolderId = folder,
                Language = language.Code(),
            }, null);
            Db.Enqueue(meeting.Id!.Value, JobKind.Download, new MediaImport.Payload(link.Url.AbsoluteUri, link.Direct).Encode());
            created = meeting.Id;
        })) return null;
        Log.Info($"media import from {info.Site}");
        Runner.Wake();
        return created;
    }
}
