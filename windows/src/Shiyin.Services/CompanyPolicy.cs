using System.Globalization;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>公司伺服器的模組（R142、M§114）：品牌、員工端的資料保留、匯出浮水印；模組沒開、舊的伺服器是 null</summary>
public sealed record CompanyBranding(string Name, string? Logo);
public sealed record DeviceRetention(int? AudioDays, int? MeetingDays);
/// <summary>Text 是範本：{company}、{name}、{email}、{time}</summary>
public sealed record CompanyWatermark(string Text, bool Diagonal);

/// <summary>伺服器把轉錄交給外部服務（R143、M§116）：Provider 是 openai、gemini、compatible（公司自架）</summary>
public sealed record ExternalTranscription(string Provider, string? Model)
{
    /// <summary>隱私說明裡的名稱：「OpenAI（gpt-transcribe）」</summary>
    public string Label
    {
        get
        {
            var name = Provider switch { "openai" => "OpenAI", "gemini" => "Google Gemini", _ => L.T("公司自架的轉錄服務") };
            return string.IsNullOrEmpty(Model) ? name : MeetingLanguages.Ui($"{name}（{Model}）", $"{name} ({Model})");  // l10n-skip
        }
    }

    /// <summary>接在中文句子裡：開頭、結尾是英文字時前後加空白（「送到 OpenAI（gpt-transcribe）轉錄」「送到公司自架的轉錄服務轉錄」）</summary>
    public string Phrase => (char.IsAscii(Label[0]) ? " " : "") + Label + (char.IsAscii(Label[^1]) ? " " : "");
}

/// <summary>照公司伺服器的設定做（R142、M§114，同 Mac 的 CompanyPolicy）：公司規定的文字、員工端的資料保留、匯出浮水印的文字</summary>
public static class CompanyPolicy
{
    public static CompanyBranding? ParseBranding(JsonNode? node) =>
        node is JsonObject o && o["name"] is JsonValue v && v.TryGetValue<string>(out var name)
            ? new CompanyBranding(name, o["logo"] is JsonValue l && l.TryGetValue<string>(out var logo) ? logo : null) : null;

    public static DeviceRetention? ParseRetention(JsonNode? node) =>
        node is JsonObject o ? new DeviceRetention(Int(o["audioDays"]), Int(o["meetingDays"])) : null;

    public static CompanyWatermark? ParseWatermark(JsonNode? node) =>
        node is JsonObject o && o["text"] is JsonValue v && v.TryGetValue<string>(out var text)
            ? new CompanyWatermark(text, !(o["diagonal"] is JsonValue d && d.TryGetValue<bool>(out var diagonal) && !diagonal)) : null;

    public static ExternalTranscription? ParseExternal(JsonNode? node) =>
        node is JsonObject o && o["provider"] is JsonValue v && v.TryGetValue<string>(out var provider)
            ? new ExternalTranscription(provider, o["model"] is JsonValue m && m.TryGetValue<string>(out var model) ? model : null) : null;

    static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    public static JsonObject Save(CompanyBranding b) { var o = new JsonObject { ["name"] = b.Name }; if (b.Logo is { } logo) o["logo"] = logo; return o; }
    public static JsonObject Save(DeviceRetention r) => new() { ["audioDays"] = r.AudioDays, ["meetingDays"] = r.MeetingDays };
    public static JsonObject Save(CompanyWatermark w) => new() { ["text"] = w.Text, ["diagonal"] = w.Diagonal };
    public static JsonObject Save(ExternalTranscription e) { var o = new JsonObject { ["provider"] = e.Provider }; if (e.Model is { } model) o["model"] = model; return o; }

    /// <summary>設定「帳號」頁的公司規定（R142.3）</summary>
    public static List<string> Lines(EnterpriseAccount account)
    {
        var lines = new List<string>();
        if (account.Cloud) return lines;
        if (account.Retention?.AudioDays is int audio and > 0) lines.Add(L.F("錄音保留 %lld 天，之後自動刪除錄音檔", audio));
        if (account.Retention?.MeetingDays is int meeting and > 0) lines.Add(L.F("會議保留 %lld 天，之後移到垃圾桶", meeting));
        if (account.Watermark is not null) lines.Add(L.T("匯出的 PDF、Word 會加上浮水印"));
        return lines;
    }

    // MARK: 員工端的資料保留（R142.2、M§114.3）

    /// <summary>會議的日期（當天 0 點，本機時區）；沒有日期的用建立的時間</summary>
    public static DateTimeOffset? Date(Meeting meeting)
    {
        if (DateTime.TryParseExact(meeting.MeetingDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date))
            return new DateTimeOffset(date);
        return DateTimeOffset.TryParse(meeting.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var created) ? created : null;
    }

    public static bool Older(Meeting meeting, int days, DateTimeOffset now) => Date(meeting) is { } date && date.AddDays(days) <= now;

    /// <summary>錄音還剩幾天會被刪（0 是今天）；沒有規定、沒有錄音是 null</summary>
    public static int? AudioDaysLeft(Meeting meeting, DeviceRetention? policy, DateTimeOffset now)
    {
        if (policy?.AudioDays is not int days || days <= 0 || meeting.AudioFile.Length == 0 || Date(meeting) is not { } date) return null;
        return Math.Max(0, (int)Math.Ceiling((date.AddDays(days) - now).TotalDays));
    }

    public sealed record RetentionResult(List<long> AudioRemoved, List<long> Trashed);

    /// <summary>
    /// 照天數處理（同 Mac）：超過 meetingDays 的移到垃圾桶；超過 audioDays 的刪錄音檔（垃圾桶裡的也算；編輯前的、壓縮前沒刪掉的也一起刪），
    /// 逐字稿、紀錄留著。skip：錄音中、正在用錄音的會議；有工作還沒完成的也跳過。releasing：要刪這場的錄音檔了（播放器先放掉）
    /// </summary>
    public static RetentionResult Apply(AppDatabase db, ShiyinPaths paths, DeviceRetention policy, Func<long, bool> skip, DateTimeOffset now, Action<long>? releasing = null)
    {
        var result = new RetentionResult([], []);
        // 還沒錄完的會議不動：錄音檔可能剛搬到 audio\、還沒記進資料庫
        bool Busy(Meeting m) => m.Id is not long id || m.IsUnfinishedRecording || skip(id) || db.HasActiveJobs(id);
        var all = db.AllMeetingsIncludingTrash();
        if (policy.MeetingDays is int meetingDays and > 0)
            foreach (var meeting in all.Where(m => m.DeletedAt is null && Older(m, meetingDays, now)))
            {
                if (Busy(meeting)) continue;
                db.SetTrashed(meeting.Id!.Value, true);
                result.Trashed.Add(meeting.Id.Value);
            }
        if (policy.AudioDays is not int audioDays || audioDays <= 0) return result;
        var files = RecordingFiles.ByMeeting(paths);
        foreach (var meeting in all.Where(m => Older(m, audioDays, now)))
        {
            if (Busy(meeting)) continue;
            var id = meeting.Id!.Value;
            // 資料庫說沒有錄音的也看檔案：這台只留最近的錄音時編輯前的還在、以前沒刪掉的
            if (meeting.AudioFile.Length == 0 && !files[id].Any()) continue;
            releasing?.Invoke(id);
            // 每一份都刪掉了才記成沒有錄音：有一份刪不掉（被別的程式開著）就先不記，下一輪再刪。先記的話就沒有人記得那個檔案了
            if (files[id].Count(file => !LocalFiles.TryDelete(file)) is var left and > 0)
            {
                Log.Error($"retention: {left} recording files are in use");
                continue;
            }
            db.DeleteEditRecord(id);
            db.ClearAudio(id);
            result.AudioRemoved.Add(id);
        }
        return result;
    }

    // MARK: 匯出浮水印（R142.4、M§114.4）

    public sealed record Mark(string Text, bool Diagonal);

    /// <summary>浮水印的字：範本換成公司名稱、自己的名字、信箱、匯出時間（本機時區，yyyy-MM-dd HH:mm）</summary>
    public static string WatermarkText(string template, string company, string name, string email, DateTime localTime) =>
        template.Replace("{company}", company).Replace("{name}", name.Length == 0 ? email : name).Replace("{email}", email)
            .Replace("{time}", localTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));

    public static Mark? Watermark(EnterpriseAccount? account, DateTime localTime) =>
        account is { Cloud: false, Watermark: { } w }
            ? new Mark(WatermarkText(w.Text, account.CompanyName, account.Name, account.Email, localTime), w.Diagonal) : null;
}
