using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>「用 email 寄出」的附件（R125.11、M§99.4、D225）：會議紀錄 PDF、Word，整場會議 .shiyin</summary>
public enum EmailAttachment { Pdf, Docx, Shiyin }

/// <summary>郵件的主旨、內文（跟著介面語言；同 Mac 的 EmailDraft）</summary>
public static class EmailDraft
{
    public const string SiteUrl = "https://shiyin.weibuilds.com";   // l10n-skip
    /// <summary>附件太大的提醒（很多信箱收不了超過 20 MB 的信）</summary>
    public const long WarnBytes = 20 * 1_000_000;

    public static string Subject(Meeting meeting) => meeting.DisplayTitle;

    public static string Body(Meeting meeting, bool package)
    {
        var text = L.F("附件是「%@」（%@）的會議紀錄。", meeting.DisplayTitle, meeting.MeetingDate);
        if (package) text += "\n\n" + L.F(".shiyin 用拾音打開可以匯入整場會議（逐字稿、錄音、說話者）。還沒有拾音：%@", SiteUrl);
        return text;
    }

    public static string Key(EmailAttachment item) => item switch { EmailAttachment.Pdf => "pdf", EmailAttachment.Docx => "docx", _ => "shiyin" };

    public static EmailAttachment? Parse(string key) => key switch
    {
        "pdf" => EmailAttachment.Pdf,
        "docx" => EmailAttachment.Docx,
        "shiyin" => EmailAttachment.Shiyin,
        _ => null,
    };
}

public sealed partial class AppController
{
    /// <summary>上次勾的附件（settings.json 的 emailShareItems；沒存過是只有 PDF，同 Mac 的 AppSettings.emailShareItems）</summary>
    public const string EmailShareItemsKey = "emailShareItems";

    public HashSet<EmailAttachment> SavedEmailItems
    {
        get => Settings.String(EmailShareItemsKey) is null
            ? [EmailAttachment.Pdf]
            : [.. Settings.StringList(EmailShareItemsKey).Select(EmailDraft.Parse).OfType<EmailAttachment>()];
        set => Settings.Set(EmailShareItemsKey, Enum.GetValues<EmailAttachment>().Where(value.Contains).Select(EmailDraft.Key));
    }

    /// <summary>做附件：tmp/email-&lt;guid&gt;/ 裡用匯出的檔名；會議紀錄 PDF、Word、封包都同匯出（同 Mac 的 emailAttachments）</summary>
    public async Task<List<string>> EmailAttachments(long meetingId, IReadOnlySet<EmailAttachment> items, CancellationToken cancel = default,
        IProgress<double>? progress = null)
    {
        var meeting = Db.Meeting(meetingId) ?? throw new ExportException(L.T("這場會議已經被刪除，沒辦法匯出"));
        var dir = Path.Combine(Paths.Tmp, $"email-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var ordered = Enum.GetValues<EmailAttachment>().Where(items.Contains).ToList();
        var files = new List<string>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var (item, format) = ordered[i] switch
            {
                EmailAttachment.Pdf => (ExportItem.Notes, "pdf"),
                EmailAttachment.Docx => (ExportItem.Notes, "docx"),
                _ => (ExportItem.Package, "shiyin"),
            };
            var path = Path.Combine(dir, SuggestedFilename(item, format, meeting));
            var (start, span) = ((double)i / ordered.Count, 1.0 / ordered.Count);
            await Export(item, format, true, true, meetingId, path, cancel, progress is null ? null : new Progress<double>(v => progress.Report(start + span * v)));
            files.Add(path);
        }
        progress?.Report(1);
        return files;
    }

    /// <summary>
    /// 「寫 email…」的第一步：做附件（分享的進度、「取消」照用）。取消、失敗回傳 null（失敗時送 Error）；
    /// 太大的提醒、開郵件 app 由 App 做（MAPI、分享視窗）
    /// </summary>
    public async Task<(List<string> Files, long Bytes)?> PrepareEmail(long meetingId, IReadOnlySet<EmailAttachment> items)
    {
        if (items.Count == 0 || IsShareBusy()) return null;
        var cancel = BeginShare(meetingId);
        try
        {
            var files = await EmailAttachments(meetingId, items, cancel, new Progress<double>(v => SetShareProgress(v)));
            return (files, files.Sum(f => new FileInfo(f).Length));
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception e) when (e is ExportException or IOException or UnauthorizedAccessException or MeetingPackage.PackageException)
        {
            Error?.Invoke(e.Message);
            return null;
        }
        finally { EndShare(); }
    }
}
