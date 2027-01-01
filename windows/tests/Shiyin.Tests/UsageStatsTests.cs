using System.Text.Json.Nodes;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>匿名使用統計（design-windows §12.10、M§30）：累計、送出的格式、送出和保留的規則，用本機的假後台</summary>
public sealed class UsageStatsTests : IDisposable
{
    readonly TempHome home = new();
    readonly TestServer server = new();
    readonly HttpClient http = new();
    readonly List<(string Path, string ContentType, string UserAgent, JsonObject Body)> requests = [];
    int reply = 204;
    DateTime now = new(2026, 10, 22, 15, 0, 0);

    public UsageStatsTests()
    {
        server.Handle = async c =>
        {
            using var reader = new StreamReader(c.Request.InputStream);
            var body = JsonNode.Parse(await reader.ReadToEndAsync())!.AsObject();
            lock (requests) requests.Add((c.Request.Url!.AbsolutePath, c.Request.ContentType ?? "", c.Request.UserAgent ?? "", body));
            c.Response.StatusCode = reply;
            c.Response.Close();
        };
    }

    public void Dispose()
    {
        server.Dispose();
        http.Dispose();
        home.Dispose();
    }

    string File => Path.Combine(home.Path, "usage.json");

    UsageStats Make(AppSettings? settings = null, string? url = "", string chip = "Intel(R) Core(TM) i7-12700H") =>
        new(File, settings ?? AppSettings.InMemory(), http, () => new UsageStats.AppInfo("4.0.0", "Windows 11 24H2 (26100.4652)", chip, "zh-Hant"))
        {
            Url = url == "" ? server.Url + "/v1/usage" : url,
            Now = () => now,
        };

    static JsonObject Preview(UsageStats usage) => JsonNode.Parse(usage.PreviewJson())!.AsObject();

    [Fact]
    public void CountsAndFormatMatchTheMac()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["openaiCompatibleBaseURL"] = "http://localhost:11434/v1" });
        var usage = Make(settings);
        usage.Recorded(45.4);
        usage.Recorded(10.5);
        usage.Imported();
        usage.Transcribed(600, 30.2, "system", MeetingLanguage.En, imported: true, diarized: true);
        usage.Transcribed(100, 5, "japanese", MeetingLanguage.Ja, imported: false, diarized: false);
        usage.Transcribed(50, 4, "breeze", MeetingLanguage.Zh, imported: false, diarized: true);
        usage.Transcribed(70, 6, "server", MeetingLanguage.Zh, imported: false, diarized: false);   // 企業伺服器（R52.2）
        usage.Rediarized();
        foreach (var p in new[] { LLMProvider.Claude, LLMProvider.Codex, LLMProvider.Antigravity, LLMProvider.Grok, LLMProvider.Gemini, LLMProvider.OpenAICompatible, LLMProvider.Enterprise, LLMProvider.None }) usage.Summarized(p);
        usage.Asked();
        usage.Reviewed(answered: 1, confirmed: 3, skipped: 1);   // 待確認的題數（R41.7）
        usage.Reviewed(0, 0, 0);   // 沒有題目不算
        foreach (var key in new[] { "shared", "shared", "imported", "stopped", "linkImported" }) usage.ShareEvent(key);   // 分享會議（R125.10）
        foreach (var key in new[] { "prompted", "later", "later", "started", "failed", "failedBusy", "checkFailed" }) usage.UpdateEvent(key);   // app 內更新（R149）、失敗的原因（R149.4）
        usage.Failed(UsageStats.Failure.Recording);
        usage.Failed(UsageStats.Failure.Summarize);
        // 整理失敗的種類、整理工具、草稿（R47、M§34.5）
        usage.SummarizeFailed(LLMException.Rejected("x"), LLMProvider.Gemini, draft: false);
        usage.SummarizeFailed(new TimeoutException(), LLMProvider.Claude, draft: true);
        usage.SummarizeFailed(LLMException.NotLoggedIn("codex"), LLMProvider.Codex, draft: false);
        usage.SummarizeFailed(LLMException.NotLoggedIn("agy"), LLMProvider.Antigravity, draft: false);   // R121.8
        usage.SummarizeFailed(LLMException.Limited("本月的整理額度已用完"), LLMProvider.Enterprise, draft: false);

        var json = usage.PreviewJson();
        var payload = JsonNode.Parse(json)!.AsObject();
        // 鍵跟 Mac 送的一樣，依字母排序（M§30.4），沒有其他欄位（R40.2）
        Assert.Equal(["app", "date", "errorDetail", "errors", "installId", "schema", "usage"], payload.Select(p => p.Key));
        Assert.Equal(1, (int)payload["schema"]!);
        Assert.Equal("2026-10-22", (string)payload["date"]!);
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", (string)payload["installId"]!);
        Assert.Equal("""{"chip":"Intel(R) Core(TM) i7-12700H","os":"Windows 11 24H2 (26100.4652)","platform":"windows","uiLanguage":"zh-Hant","version":"4.0.0"}""",
            payload["app"]!.ToJsonString());
        // 只有 Windows 送的兩組（R176.10）：拿掉之後跟 Mac 一字不差
        Assert.Equal("""{"amd":0,"intel":0,"none":0,"nvidia":0}""", payload["usage"]!["accel"]!.ToJsonString());
        Assert.Equal("""{"cancelled":0,"confirmed":0,"dismissed":0,"failed":0,"shown":0,"switched":0,"tapped":0}""", payload["usage"]!["cloudSpeed"]!.ToJsonString());
        payload["usage"]!.AsObject().Remove("accel");
        payload["usage"]!.AsObject().Remove("cloudSpeed");
        Assert.Equal("""{"cloudOffer":{"cancelled":0,"confirmed":0,"failed":0,"shown":0,"switched":0,"tapped":0},"diarizationRuns":3,"engines":{"breeze":50,"builtin":600,"qwen":0,"server":70,"whisperJa":100},"importedSeconds":600,"meetingLanguages":{"en":1,"ja":1,"zh":2},"meetingsImported":1,"meetingsRecorded":2,"questionsAsked":1,"recordedSeconds":56,"review":{"answered":1,"confirmed":3,"skipped":1},"shares":{"imported":1,"linkImported":1,"shared":2,"stopped":1},"summarizer":{"antigravity":1,"api":1,"claudeCode":1,"codex":1,"enterprise":1,"grok":1,"local":1},"transcribeWallSeconds":45,"transcribedSeconds":820,"updates":{"checkFailed":1,"failed":1,"failedBusy":1,"failedDownload":0,"failedOther":0,"failedPermission":0,"failedSignature":0,"later":2,"prompted":1,"started":1}}""",
            payload["usage"]!.ToJsonString());
        Assert.Equal("""{"diarize":0,"recording":1,"summarize":6,"transcribe":0}""", payload["errors"]!.ToJsonString());
        Assert.Equal("""{"summarize":{"badOutput":0,"keyRejected":1,"limited":1,"missingKey":0,"notConfigured":0,"notInstalled":0,"notLoggedIn":2,"other":0,"timeout":1,"unreachable":0},"summarizeDraft":1,"summarizeOther":{},"summarizeProvider":{"antigravity":1,"api":1,"claudeCode":1,"codex":1,"enterprise":1,"grok":0,"local":0}}""",
            payload["errorDetail"]!.ToJsonString());

        // 存檔再讀回來：數字、安裝 ID 都在（同 Mac 的 usage.json 格式）
        var reloaded = Make(settings);
        Assert.Equal(json, reloaded.PreviewJson());
        var stored = JsonNode.Parse(System.IO.File.ReadAllText(File))!.AsObject();
        Assert.Equal(["days", "installId", "sent"], stored.Select(p => p.Key));
        Assert.Equal(56, (int)stored["days"]!["2026-10-22"]!["recordedSeconds"]!);
    }

    /// <summary>轉得慢時的推薦、用了哪一種顯示卡（R176.10）：出現過一天最多 1；關掉統計就不記</summary>
    [Fact]
    public void CloudSpeedAndAcceleration()
    {
        var settings = AppSettings.InMemory();
        var usage = Make(settings);
        usage.CloudSpeedShown();
        usage.CloudSpeedShown();
        foreach (var step in Enum.GetValues<UsageStats.CloudSpeedStep>()) usage.CloudSpeed(step);
        usage.CloudSpeed(UsageStats.CloudSpeedStep.Tapped);
        usage.Accelerated(600.4, UsageStats.Accel.Nvidia);
        usage.Accelerated(60, UsageStats.Accel.None);
        usage.Accelerated(30, UsageStats.Accel.None);
        var today = Preview(usage)["usage"]!;
        Assert.Equal("""{"cancelled":1,"confirmed":1,"dismissed":1,"failed":1,"shown":1,"switched":1,"tapped":2}""", today["cloudSpeed"]!.ToJsonString());
        Assert.Equal("""{"amd":0,"intel":0,"none":90,"nvidia":600}""", today["accel"]!.ToJsonString());
        // 重開 app 又出現：一樣是 1；隔天重新算
        var reopened = Make(settings);
        reopened.CloudSpeedShown();
        Assert.Equal(1, (int)Preview(reopened)["usage"]!["cloudSpeed"]!["shown"]!);
    }

    /// <summary>整理工具和帳號的設定（R168.1、M§139.1）：對照表同 Mac 的 UsageStatsTests.testStateTable</summary>
    [Fact]
    public void StateTable()
    {
        static SummarizerProblem P(SummarizerProblemKind kind, LLMProvider provider = LLMProvider.None) => new(kind, provider);
        var cases = new (SummarizerProblem? Problem, string? Key, EnterpriseKind Account, UsageStats.UsageState Expected)[]
        {
            (P(SummarizerProblemKind.NotChosen), null, EnterpriseKind.None, new("notChosen", null, "none")),
            (P(SummarizerProblemKind.Off), null, EnterpriseKind.Company, new("off", null, "company")),
            (null, "claudeCode", EnterpriseKind.None, new("claudeCode", null, "none")),
            (P(SummarizerProblemKind.NotInstalled, LLMProvider.Codex), "codex", EnterpriseKind.None, new("codex", "notInstalled", "none")),
            (P(SummarizerProblemKind.NotLoggedIn, LLMProvider.Antigravity), "antigravity", EnterpriseKind.None, new("antigravity", "notLoggedIn", "none")),
            (P(SummarizerProblemKind.NotLoggedIn, LLMProvider.Grok), "grok", EnterpriseKind.None, new("grok", "notLoggedIn", "none")),
            (P(SummarizerProblemKind.MissingKey, LLMProvider.Gemini), "api", EnterpriseKind.Cloud, new("api", "missingKey", "cloud")),
            (P(SummarizerProblemKind.Incomplete, LLMProvider.OpenAICompatible), "local", EnterpriseKind.None, new("local", "incomplete", "none")),
            (null, "enterprise", EnterpriseKind.Cloud, new("cloud", null, "cloud")),
            (null, "enterprise", EnterpriseKind.Company, new("enterprise", null, "company")),
            (P(SummarizerProblemKind.EnterpriseNoModels, LLMProvider.Enterprise), "enterprise", EnterpriseKind.Cloud, new("cloud", "noModels", "cloud")),
            (P(SummarizerProblemKind.EnterpriseSignedOut, LLMProvider.Enterprise), "enterprise", EnterpriseKind.None, new("enterprise", "signedOut", "none")),
            (new(SummarizerProblemKind.Paused, LLMProvider.Claude, "x"), "claudeCode", EnterpriseKind.None, new("claudeCode", "paused", "none")),
        };
        foreach (var (problem, key, account, expected) in cases)
            Assert.Equal(expected, UsageStats.StateOf(problem, key, account));
        // ProviderKind 同整理次數的分法（本機的 OpenAI 相容服務是 local）
        var usage = Make(AppSettings.InMemory(new Dictionary<string, string> { ["openaiCompatibleBaseURL"] = "http://127.0.0.1:1234/v1" }));
        Assert.Equal("local", usage.ProviderKind(LLMProvider.OpenAICompatible));
        Assert.Equal("enterprise", usage.ProviderKind(LLMProvider.Enterprise));
        Assert.Null(usage.ProviderKind(LLMProvider.None));
    }

    /// <summary>那一天最後的設定、過午夜沿用、沒有值不送；「用拾音雲端整理」的出現一天最多 1（R168、M§139）</summary>
    [Fact]
    public void StateAndCloudOfferPerDay()
    {
        var settings = AppSettings.InMemory();
        var usage = Make(settings);
        usage.Touch();
        var first = Preview(usage);
        Assert.Null(first["state"]);
        Assert.Equal("""{"cancelled":0,"confirmed":0,"failed":0,"shown":0,"switched":0,"tapped":0}""", first["usage"]!["cloudOffer"]!.ToJsonString());

        var notChosen = new UsageStats.UsageState("notChosen", null, "none");
        var cloud = new UsageStats.UsageState("cloud", null, "cloud");
        usage.SetState(notChosen);
        usage.CloudOfferShown();
        usage.CloudOfferShown();
        foreach (var step in new[] { UsageStats.CloudOfferStep.Tapped, UsageStats.CloudOfferStep.Confirmed, UsageStats.CloudOfferStep.Cancelled,
                     UsageStats.CloudOfferStep.Tapped, UsageStats.CloudOfferStep.Confirmed, UsageStats.CloudOfferStep.Switched }) usage.CloudOffer(step);
        usage.SetState(cloud);   // 同一天後來改了：記最後的
        var today = Preview(usage);
        Assert.Equal(["app", "date", "errorDetail", "errors", "installId", "schema", "state", "usage"], today.Select(p => p.Key));
        Assert.Equal("""{"account":"cloud","summarizer":"cloud"}""", today["state"]!.ToJsonString());
        Assert.Equal("""{"cancelled":1,"confirmed":2,"failed":0,"shown":1,"switched":1,"tapped":2}""", today["usage"]!["cloudOffer"]!.ToJsonString());
        Assert.Equal("""{"account":"none","summarizer":"api","summarizerProblem":"missingKey"}""", new UsageStats.UsageState("api", "missingKey", "none").Json().ToJsonString());

        // 過午夜、設定沒變：新的一天沿用上一次的值；出現又可以記一次
        now = now.AddDays(1);
        usage.Touch();
        usage.CloudOfferShown();
        JsonNode Day(string date) => JsonNode.Parse(System.IO.File.ReadAllText(File))!["days"]![date]!;
        Assert.Equal("""{"account":"cloud","summarizer":"cloud"}""", Day("2026-10-23")["state"]!.ToJsonString());
        Assert.Equal(1, (int)Day("2026-10-23")["cloudOffer"]!["shown"]!);
        usage.SetState(notChosen);
        Assert.Equal("cloud", (string)Day("2026-10-22")["state"]!["summarizer"]!);
        Assert.Equal("notChosen", (string)Day("2026-10-23")["state"]!["summarizer"]!);
        // 送出的是已經過完的那天
        var pending = Preview(usage);
        Assert.Equal("2026-10-22", (string)pending["date"]!);
        Assert.Equal("""{"account":"cloud","summarizer":"cloud"}""", pending["state"]!.ToJsonString());

        // 存檔再讀回來（像重新打開 app）：值都在；沒算過設定前新的一天不會有 state
        now = now.AddDays(1);
        var reopened = Make(settings);
        reopened.Touch();
        Assert.Equal("notChosen", (string)Day("2026-10-23")["state"]!["summarizer"]!);
        Assert.Null(Day("2026-10-24")["state"]);
        // 關掉統計時不寫
        settings.Set(UsageStats.EnabledKey, false);
        reopened.SetState(cloud);
        Assert.Null(Day("2026-10-24")["state"]);
        // 關著時出現不標記：同一天打開統計之後再出現，照樣記得到
        reopened.CloudOfferShown();
        settings.Set(UsageStats.EnabledKey, true);
        reopened.CloudOfferShown();
        Assert.Equal(1, (int)Day("2026-10-24")["cloudOffer"]!["shown"]!);
    }

    /// <summary>「其他」的種類（R86、M§61.1）：只記 Failed 有種類的，只送大於 0 的，存檔再讀回來還在</summary>
    [Fact]
    public void SummarizeOtherCauses()
    {
        var settings = AppSettings.InMemory();
        var usage = Make(settings);
        usage.SummarizeFailed(LLMException.Failed("x", FailureCause.Http404), LLMProvider.Anthropic, draft: false);
        usage.SummarizeFailed(LLMException.Failed("x", FailureCause.Http404), LLMProvider.OpenAI, draft: false);
        usage.SummarizeFailed(LLMException.Failed("x", FailureCause.CliExit1), LLMProvider.Claude, draft: false);
        usage.SummarizeFailed(LLMException.Failed("x"), LLMProvider.Claude, draft: false);
        usage.SummarizeFailed(LLMException.Rejected("x"), LLMProvider.Gemini, draft: false);

        var detail = Preview(usage)["errorDetail"]!;
        Assert.Equal(4, (int)detail["summarize"]!["other"]!);
        Assert.Equal("""{"cliExit1":1,"http404":2}""", detail["summarizeOther"]!.ToJsonString());
        Assert.Equal(detail.ToJsonString(), Preview(Make(settings))["errorDetail"]!.ToJsonString());
        Assert.Equal("LLMError.failed.http404", LLMException.Failed("x", FailureCause.Http404).LogSummary);
        Assert.Equal("LLMError.failed", LLMException.Failed("x").LogSummary);
    }

    [Fact]
    public async Task SendsFinishedDaysOnce()
    {
        var usage = Make();
        usage.Touch();
        usage.Recorded(30);
        // 今天的不送
        await usage.SendPending();
        Assert.Empty(requests);

        now = now.AddDays(1);
        usage.Touch();
        await usage.SendPending();
        var request = Assert.Single(requests);
        Assert.Equal("/v1/usage", request.Path);
        Assert.StartsWith("application/json", request.ContentType);
        Assert.Equal("Shiyin/4.0.0", request.UserAgent);
        Assert.Equal("2026-10-22", (string)request.Body["date"]!);
        Assert.Equal(30, (int)request.Body["usage"]!["recordedSeconds"]!);
        // 送過的那天記下來、從匯總拿掉，不會再送
        Assert.Equal("2026-10-23", (string)Preview(usage)["date"]!);
        await usage.SendPending();
        Assert.Single(requests);
        var stored = JsonNode.Parse(System.IO.File.ReadAllText(File))!.AsObject();
        Assert.Equal(["2026-10-22"], stored["sent"]!.AsArray().Select(x => (string)x!));
        Assert.Equal(["2026-10-23"], stored["days"]!.AsObject().Select(p => p.Key));
    }

    [Fact]
    public async Task ServerErrorsKeepTheDayAndRejectionsDropIt()
    {
        var usage = Make();
        usage.Asked();
        now = now.AddDays(1);
        // 5xx、429：留著下次再送
        reply = 500;
        await usage.SendPending();
        reply = 429;
        await usage.SendPending();
        Assert.Equal(2, requests.Count);
        reply = 204;
        await usage.SendPending();
        Assert.Equal(3, requests.Count);
        Assert.All(requests, r => Assert.Equal("2026-10-22", (string)r.Body["date"]!));

        // 4xx：格式被拒，丟掉那一天，不記成送過、不再送
        usage.Asked();
        now = now.AddDays(1);
        reply = 400;
        await usage.SendPending();
        Assert.Equal(4, requests.Count);
        await usage.SendPending();
        Assert.Equal(4, requests.Count);
        var stored = JsonNode.Parse(System.IO.File.ReadAllText(File))!.AsObject();
        Assert.Equal(["2026-10-22"], stored["sent"]!.AsArray().Select(x => (string)x!));
        Assert.Empty(stored["days"]!.AsObject());
    }

    [Fact]
    public async Task NetworkErrorsKeepTheDayAndOldDaysAreDropped()
    {
        // 連不上：留著
        var usage = Make(url: "http://127.0.0.1:9/v1/usage");
        usage.Recorded(10);
        now = now.AddDays(1);
        await usage.SendPending();
        Assert.Contains("2026-10-22", JsonNode.Parse(System.IO.File.ReadAllText(File))!["days"]!.AsObject().Select(p => p.Key));

        // 超過 3 天的不送；超過 4 天的從檔案刪掉
        var later = Make();
        now = now.AddDays(4);
        await later.SendPending();
        Assert.Empty(requests);
        later.Touch();
        Assert.Equal(["2026-10-27"], JsonNode.Parse(System.IO.File.ReadAllText(File))!["days"]!.AsObject().Select(p => p.Key));
    }

    [Fact]
    public void OffOrNoUrlCountsNothing()
    {
        // 沒有網址：不累計、不建檔，設定頁也不顯示
        var none = Make(url: null);
        none.Recorded(10);
        Assert.False(System.IO.File.Exists(File));
        Assert.False(none.IsOffered);
        // DEBUG 版一律顯示
        Assert.True(new UsageStats(File, AppSettings.InMemory(), http, () => new("", "", "", "")) { AlwaysOffered = true }.IsOffered);
        // 只接受 https，http 只給本機
        Assert.Null(Make(url: "http://example.com/v1/usage").Endpoint);
        Assert.NotNull(Make(url: "https://usage.weibuilds.com/v1/usage").Endpoint);

        // 關掉：不累計，還沒送的清掉
        var settings = AppSettings.InMemory();
        var usage = Make(settings);
        usage.Recorded(10);
        settings.Set(UsageStats.EnabledKey, false);
        usage.Recorded(20);
        usage.ClearPending();
        Assert.Empty(JsonNode.Parse(System.IO.File.ReadAllText(File))!["days"]!.AsObject());
        settings.Set(UsageStats.EnabledKey, true);
        usage.Recorded(5);
        Assert.Equal(5, (int)Preview(usage)["usage"]!["recordedSeconds"]!);
    }

    [Fact]
    public void ResetIdLongTextAndBrokenFile()
    {
        var usage = Make(chip: new string('x', 70) + "😀");
        usage.Touch();
        var before = (string)Preview(usage)["installId"]!;
        usage.ResetInstallId();
        var after = (string)Preview(usage)["installId"]!;
        Assert.NotEqual(before, after);
        Assert.Equal(after, (string)Preview(Make())["installId"]!);
        // 後台只收 64 字以內：截斷
        Assert.Equal(new string('x', 64), (string)Preview(usage)["app"]!["chip"]!);

        // 檔案壞掉：重新開始，不出錯
        System.IO.File.WriteAllText(File, "{ not json");
        var fresh = Make();
        fresh.Recorded(7);
        Assert.Equal(7, (int)Preview(fresh)["usage"]!["recordedSeconds"]!);
        Assert.NotEqual(after, (string)Preview(fresh)["installId"]!);
    }
}
