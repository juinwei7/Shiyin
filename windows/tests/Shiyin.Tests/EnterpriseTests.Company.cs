using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Services.Export;
using Xunit;

namespace Shiyin.Tests;

/// <summary>照公司伺服器的設定做（R142、M§114）：品牌、員工端的資料保留、匯出浮水印</summary>
public sealed partial class EnterpriseTests
{
    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0];

    [Fact]
    public async Task CompanyBrandingRetentionAndWatermarkComeFromInfo()
    {
        fake.Branding = new JsonObject { ["name"] = "範例金控", ["logo"] = "/branding/logo?v=abc123" };
        fake.Logo = Png;
        fake.Retention = new JsonObject { ["audioDays"] = 30, ["meetingDays"] = 365 };
        fake.Watermark = new JsonObject { ["text"] = "{company}・{name}（{email}）・{time} 匯出", ["diagonal"] = true };
        var cache = Path.Combine(home.Path, "cache");
        var server = new EnterpriseServer(settings, http, secrets, "5.5.2", "測試的筆電") { AllowLocalHttp = true, LogoDirectory = cache };
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");

        var account = server.Account!;
        Assert.Equal("範例金控", account.CompanyName);
        Assert.Equal("企業伺服器（範例金控）", server.DisplayName);
        Assert.Equal(new DeviceRetention(30, 365), account.Retention);
        Assert.Equal(["錄音保留 30 天，之後自動刪除錄音檔", "會議保留 365 天，之後移到垃圾桶", "匯出的 PDF、Word 會加上浮水印"], CompanyPolicy.Lines(account));
        // logo 下載到快取，帳號頁用它
        Assert.Equal(Path.Combine(cache, "company-logo-abc123"), server.CompanyLogoPath);
        Assert.Equal(Png, File.ReadAllBytes(server.CompanyLogoPath!));
        // 浮水印的字在這台電腦組
        var mark = CompanyPolicy.Watermark(account, new DateTime(2026, 11, 30, 14, 5, 0))!;
        Assert.Equal("範例金控・Amy（amy@example.com）・2026-11-30 14:05 匯出", mark.Text);
        Assert.True(mark.Diagonal);

        // 存著的帳號讀回來一樣（app 重開）
        var reopened = new EnterpriseServer(settings, http, secrets, "5.5.2", "測試的筆電") { AllowLocalHttp = true, LogoDirectory = cache };
        Assert.Equal(account, reopened.Account);

        // 公司關掉這些模組：帳號不再有，logo 刪掉，公司規定沒有了
        fake.Branding = fake.Retention = fake.Watermark = null;
        await server.RefreshInfo();
        Assert.Null(server.Account!.Branding);
        Assert.Null(server.CompanyLogoPath);
        Assert.Empty(Directory.GetFiles(cache, "company-logo-*"));
        Assert.Empty(CompanyPolicy.Lines(server.Account));
        Assert.Null(CompanyPolicy.Watermark(server.Account, DateTime.Now));
    }

    [Fact]
    public async Task ExternalTranscriptionComesFromInfo()
    {
        // 伺服器把轉錄交給 OpenAI（R143、M§116）：帳號記下來，隱私說明用它的名稱
        fake.External = new JsonObject { ["provider"] = "openai", ["model"] = "gpt-transcribe" };
        var server = new EnterpriseServer(settings, http, secrets, "5.5.2", "測試的筆電") { AllowLocalHttp = true };
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        Assert.Equal(new ExternalTranscription("openai", "gpt-transcribe"), server.Account!.External);
        Assert.Equal("OpenAI（gpt-transcribe）", server.Account.External!.Label);
        Assert.Equal(" OpenAI（gpt-transcribe）", server.Account.External.Phrase);
        Assert.Equal("openai", server.Account.Engine);
        // app 重開讀回來一樣
        Assert.Equal(server.Account, new EnterpriseServer(settings, http, secrets, "5.5.2", "測試的筆電") { AllowLocalHttp = true }.Account);

        // 公司自架、沒有模型名稱
        fake.External = new JsonObject { ["provider"] = "compatible" };
        await server.RefreshInfo();
        Assert.Equal("公司自架的轉錄服務", server.Account!.External!.Label);
        Assert.Equal("公司自架的轉錄服務", server.Account.External.Phrase);
        Assert.Equal("Google Gemini（gemini-3.5-transcribe）", new ExternalTranscription("gemini", "gemini-3.5-transcribe").Label);

        // 改回在伺服器自己轉：沒有了，說明換回引擎的名稱
        fake.External = null;
        await server.RefreshInfo();
        Assert.Null(server.Account!.External);
        Assert.Equal("breeze", server.Account.Engine);
    }

    [Fact]
    public async Task LogoMustBeAnImage()
    {
        fake.Branding = new JsonObject { ["name"] = "範例金控", ["logo"] = "/branding/logo?v=svg1" };
        fake.Logo = "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray();
        var server = new EnterpriseServer(settings, http, secrets, "5.5.2", "測試的筆電") { AllowLocalHttp = true, LogoDirectory = Path.Combine(home.Path, "cache") };
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        Assert.Null(server.CompanyLogoPath);
        // 版本號裡有怪字元：不當檔名用
        Assert.Null(server.LogoFile("/branding/logo?v=../../x"));
    }

    [Fact]
    public void DeviceRetentionRemovesOldAudioAndTrashesOldMeetings()
    {
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        long Add(string date, bool audio, string source = "import")
        {
            var meeting = new Meeting { Title = date, MeetingDate = date, SourceFilename = "x.m4a", Source = source };
            var id = db.InsertMeeting(meeting, null).Id!.Value;
            if (audio)
            {
                db.SetAudioFile(id, $"{id}.m4a");
                File.WriteAllBytes(Path.Combine(paths.Audio, $"{id}.m4a"), [1, 2, 3]);
            }
            return id;
        }
        // 這台電腦的時區的中午：會議日期是照這台電腦的時區算的，「現在」寫死成 +08:00 的話，在時區偏西的機器上
        //（CI 的 windows-11-arm 是美國時區）剩幾天會多算一天
        var now = new DateTimeOffset(new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Local));
        var old = Add("2026-10-01", true);          // 60 天：刪錄音
        var ancient = Add("2025-10-01", true);      // 超過一年：移到垃圾桶，錄音也刪
        var recent = Add("2026-11-28", true);       // 2 天：不動
        var recording = Add("2025-01-01", false, "recording");   // 錄音中（還沒有錄音檔）：不動
        var trashedBefore = Add("2026-09-01", true);
        db.SetTrashed(trashedBefore, true);         // 自己丟進垃圾桶的：錄音照規定刪

        var result = CompanyPolicy.Apply(db, paths, new DeviceRetention(30, 365), new HashSet<long>(), now);
        Assert.Equal([ancient], result.Trashed);
        Assert.Equal(new[] { old, ancient, trashedBefore }.Order(), result.AudioRemoved.Order());
        Assert.Equal("", db.Meeting(old)!.AudioFile);
        Assert.False(File.Exists(Path.Combine(paths.Audio, $"{old}.m4a")));
        Assert.NotNull(db.Meeting(ancient)!.DeletedAt);
        Assert.Equal($"{recent}.m4a", db.Meeting(recent)!.AudioFile);
        Assert.Null(db.Meeting(recording)!.DeletedAt);
        // 快到期的提示（3 天內）
        Assert.Equal(28, CompanyPolicy.AudioDaysLeft(db.Meeting(recent)!, new DeviceRetention(30, null), now));
        Assert.Equal(2, CompanyPolicy.AudioDaysLeft(db.Meeting(recent)!, new DeviceRetention(4, null), now));
        Assert.Null(CompanyPolicy.AudioDaysLeft(db.Meeting(recent)!, null, now));
    }

    [Fact]
    public void WatermarkInWordAndPdf()
    {
        var path = Path.Combine(home.Path, "notes.docx");
        DocxWriter.Write("<html><body><h1>週會</h1><p>內容</p></body></html>", path, MeetingLanguage.Zh, watermark: "範例金控・amy・2026-11-30 14:05 匯出");
        using (var doc = WordprocessingDocument.Open(path, false))
        {
            var main = doc.MainDocumentPart!;
            Assert.Contains("範例金控・amy", main.HeaderParts.Single().Header!.InnerText);
            Assert.Contains("範例金控・amy", main.FooterParts.Single().Footer!.InnerText);
            var section = main.Document!.Body!.Elements<DocumentFormat.OpenXml.Wordprocessing.SectionProperties>().Single();
            Assert.IsType<DocumentFormat.OpenXml.Wordprocessing.HeaderReference>(section.FirstChild);
        }
        // 沒有浮水印：跟原本一樣，沒有頁首頁尾
        DocxWriter.Write("<html><body><p>內容</p></body></html>", path, MeetingLanguage.Zh);
        using (var doc = WordprocessingDocument.Open(path, false)) Assert.Empty(doc.MainDocumentPart!.HeaderParts);

        var html = ExportWatermark.Html("<!doctype html><html><head><meta charset=\"utf-8\"></head><body><p>內容</p></body></html>",
            new CompanyPolicy.Mark("範例 \"金控\"・<amy>", true));
        Assert.Contains("@bottom-center { content: \"範例 \\\"金控\\\"・<amy>\"", html);
        Assert.Contains("<body><div class=\"shiyin-watermark\" aria-hidden=\"true\">範例 &quot;金控&quot;・&lt;amy&gt;</div><p>", html);
        Assert.DoesNotContain("shiyin-watermark\" aria", ExportWatermark.Html("<html><head></head><body></body></html>", new CompanyPolicy.Mark("x", false)));
        // 很長的字縮小，短的最大 36 pt
        Assert.Equal(36, ExportWatermark.DiagonalSize("範例"));
        Assert.InRange(ExportWatermark.DiagonalSize(new string('字', 40)), 10, 15);
    }
}
