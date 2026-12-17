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
                // 直接的連結標題是檔名：同匯入錄音不鎖，整理後換成整理工具給的標題（同 Mac，5.8.0 發版前的 code review）
                Title = title, TitleLocked = title.Length > 0 && !link.Direct, MeetingDate = info.UploadDate ?? DateText.String(Importer.Today),
                SourceFilename = title, TemplateId = templateId, Source = "url", SourceUrl = link.Url.AbsoluteUri, FolderId = folder,
                Language = language.Code(), LanguageSource = LanguageSources.Choice(language, Settings.DefaultMeetingLanguage).Code(),
            }, null);
            try { Db.Enqueue(meeting.Id!.Value, JobKind.Download, new MediaImport.Payload(link.Url.AbsoluteUri, link.Direct).Encode()); }
            catch
            {
                // 排不進下載工作：收掉這場空的會議，不然側欄留一場沒有錄音、也不能重新下載的（同匯入錄音，M§20.6）
                try { Db.DeleteMeeting(meeting.Id!.Value); } catch (Exception e) { Log.Error($"cleanup failed: {e.GetType().Name}"); }
                throw;
            }
            created = meeting.Id;
        })) return null;
        Log.Info($"media import from {info.Site}");
        Runner.Wake();
        return created;
    }

    /// <summary>撤回同意後按「重新下載」：要先在「從網址匯入」重新同意（App 打開對話框，帶著這場會議和網址，R156.3）</summary>
    public event Action<long, string>? DownloadNeedsConsent;

    /// <summary>重新同意、預覽後按「匯入」：重新下載原本那一場，範本、語言照對話框選的（對話框一開始是這場原本的）；網址改過的話來源也跟著改（同 Mac 的 retryDownload）</summary>
    public void RetryDownload(long meetingId, MediaLink link, string templateId, MeetingLanguage language)
    {
        if (!MediaImport.Consented(Settings)) return;
        if (!Perform(meetingId, () =>
        {
            Db.SetTemplate(meetingId, templateId);
            // 對話框一開始是這場原本的語言：沒改就不動（照舊可以整場確認語言），改了是使用者選的
            if (Db.Meeting(meetingId)?.MeetingLanguage != language) Db.SetLanguage(meetingId, language, LanguageSource.Manual);
            Db.SetSourceUrl(meetingId, link.Url.AbsoluteUri);
            Db.Enqueue(meetingId, JobKind.Download, new MediaImport.Payload(link.Url.AbsoluteUri, link.Direct).Encode());
        })) return;
        Runner.Wake();
    }

    /// <summary>撤回同意（R156.3）：排著的、下載中的下載都取消，之後要「重新下載」再同意一次</summary>
    public void WithdrawMediaImportConsent()
    {
        MediaImport.SetConsent(Settings, false);
        var meetings = Db.ActiveJobs().Where(j => j.Kind == JobKind.Download).Select(j => j.MeetingId).Distinct().ToList();
        foreach (var id in meetings) Runner.Cancel(id);
        Log.Info($"media import consent withdrawn, {meetings.Count} downloads cancelled");
    }
}
