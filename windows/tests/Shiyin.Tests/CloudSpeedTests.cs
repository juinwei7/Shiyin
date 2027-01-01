using System.Text.Json.Nodes;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Transcribe;
using Xunit;

namespace Shiyin.Tests;

/// <summary>轉得慢時推薦雲端、引導的「先不用」（R176、R177，M§148、design-windows §11.95）：純函式的判斷表</summary>
public class CloudSpeedTests
{
    static TimeSpan Min(double m) => TimeSpan.FromMinutes(m);

    /// <summary>還要 15 分鐘以上才出現；出現之後剩不到 5 分鐘才收，不在門檻上下閃</summary>
    [Fact]
    public void AppearsWhenSlowAndStaysUntilAlmostDone()
    {
        Assert.False(CloudSpeedOffer.IsSlow(null, shown: false, CloudSpeedOffer.DefaultThreshold));
        Assert.False(CloudSpeedOffer.IsSlow(null, shown: true, CloudSpeedOffer.DefaultThreshold));
        Assert.False(CloudSpeedOffer.IsSlow(Min(14.9), shown: false, CloudSpeedOffer.DefaultThreshold));
        Assert.True(CloudSpeedOffer.IsSlow(Min(15), shown: false, CloudSpeedOffer.DefaultThreshold));
        Assert.True(CloudSpeedOffer.IsSlow(Min(5), shown: true, CloudSpeedOffer.DefaultThreshold));
        Assert.False(CloudSpeedOffer.IsSlow(Min(4.9), shown: true, CloudSpeedOffer.DefaultThreshold));
    }

    /// <summary>每個條件少一個就不出現</summary>
    [Fact]
    public void EveryConditionIsNeeded()
    {
        Assert.True(CloudSpeedOffer.Wanted(here: true, slow: true, dismissed: false, cloud: true, offline: false));
        Assert.False(CloudSpeedOffer.Wanted(here: false, slow: true, dismissed: false, cloud: true, offline: false));
        Assert.False(CloudSpeedOffer.Wanted(here: true, slow: false, dismissed: false, cloud: true, offline: false));
        Assert.False(CloudSpeedOffer.Wanted(here: true, slow: true, dismissed: true, cloud: true, offline: false));
        Assert.False(CloudSpeedOffer.Wanted(here: true, slow: true, dismissed: false, cloud: false, offline: false));
        Assert.False(CloudSpeedOffer.Wanted(here: true, slow: true, dismissed: false, cloud: true, offline: true));
    }

    /// <summary>雲端收不收得下：不知道的一律不出現；null 是不限；剛好放得下的收</summary>
    [Theory]
    [InlineData(3600, 60L, 120L, CloudSpeedOffer.Fit.Fits)]
    [InlineData(3601, 60L, 120L, CloudSpeedOffer.Fit.TooLong)]
    [InlineData(3600, null, 60L, CloudSpeedOffer.Fit.Fits)]
    [InlineData(3601, null, 60L, CloudSpeedOffer.Fit.NotEnough)]
    [InlineData(3600, null, 59L, CloudSpeedOffer.Fit.NotEnough)]
    [InlineData(1, null, 0L, CloudSpeedOffer.Fit.NotEnough)]
    [InlineData(99999, null, null, CloudSpeedOffer.Fit.Fits)]
    [InlineData(7200, 60L, 30L, CloudSpeedOffer.Fit.TooLong)]
    public void FitsThePlan(double seconds, long? longest, long? left, CloudSpeedOffer.Fit fit)
    {
        var room = new CloudSpeedOffer.Room(longest, left);
        Assert.Equal(fit, CloudSpeedOffer.FitOf(seconds, room));
        Assert.Equal(fit == CloudSpeedOffer.Fit.Fits, CloudSpeedOffer.Accepts(seconds, true, room));
    }

    /// <summary>
    /// 確認語言、載入模型的時間不算進剩餘時間（R176.1）：一小時的會議 6 分鐘就轉得完、前面準備了 100 秒，剛過 3% 時照整段算會以為還要一小時
    /// </summary>
    [Fact]
    public void PreparingIsNotTranscribing()
    {
        var now = DateTime.UtcNow;
        var running = new RunningJob(new Job { MeetingId = 1, Kind = JobKind.Transcribe });
        running.Advance(0);   // 還在載入模型
        Assert.Null(running.EstimateFrom);
        Assert.Null(running.Remaining);
        running.Advance(0.01);   // 第一段轉好了：從這裡開始算
        Assert.Equal(0.01, running.EstimateFrom!.Value.Progress);
        Assert.InRange((running.EstimateFrom.Value.At - now).TotalSeconds, 0, 5);
        running.EstimateFrom = (DateTime.UtcNow.AddSeconds(-14.4), 0.01);   // 走 4% 花了 14.4 秒
        running.Advance(0.05);
        Assert.InRange(running.Remaining!.Value.TotalMinutes, 5.5, 6);
        Assert.False(CloudSpeedOffer.IsSlow(running.Remaining, shown: false, CloudSpeedOffer.DefaultThreshold));
        // 顯示卡轉到一半出錯、改用處理器從頭來：從新的起點算，不會等到超過原本的進度才有剩餘時間
        running.Advance(0.5);
        running.Advance(0);
        Assert.Null(running.EstimateFrom);
        running.Advance(0.02);
        Assert.Equal(0.02, running.EstimateFrom!.Value.Progress);
        running.EstimateFrom = (DateTime.UtcNow.AddMinutes(-4), 0.02);
        running.Advance(0.1);
        Assert.InRange(running.Remaining!.Value.TotalMinutes, 44, 46);
        Assert.True(CloudSpeedOffer.IsSlow(running.Remaining, shown: false, CloudSpeedOffer.DefaultThreshold));
    }

    [Fact]
    public void UnknownsAreNotOffered()
    {
        var room = new CloudSpeedOffer.Room(null, null);
        Assert.True(CloudSpeedOffer.Accepts(60, true, room));
        Assert.False(CloudSpeedOffer.Accepts(null, true, room));
        Assert.False(CloudSpeedOffer.Accepts(0, true, room));
        Assert.False(CloudSpeedOffer.Accepts(60, null, room));
        Assert.False(CloudSpeedOffer.Accepts(60, false, room));
        Assert.False(CloudSpeedOffer.Accepts(60, true, null));
        Assert.Equal(1, CloudSpeedOffer.Minutes(3));
        Assert.Equal(60, CloudSpeedOffer.Minutes(3600));
        Assert.Equal(61, CloudSpeedOffer.Minutes(3601));
    }

    /// <summary>方案的上限（M§148.4）：null 是不限，沒有這個鍵、看不懂的是不知道</summary>
    [Fact]
    public void ReadsPlanLimits()
    {
        static CloudAccount? Account(string limits, string minutes = """{"used":12,"limit":120}""") => CloudAccount.Parse(JsonNode.Parse(
            $$"""{"email":"amy@example.com","workspaces":[{"id":"1","kind":"personal","name":"Amy","role":"owner"}],"workspace":"1","usage":{"transcribeMinutes":{{minutes}}}{{limits}}}"""));
        // 剩幾分鐘用雲端算好的（正在轉、排隊的也扣掉了），不自己用「上限 − 用了幾分鐘」算
        Assert.Equal(new CloudSpeedOffer.Room(60, 48), Account(""","limits":{"maxMeetingMinutes":60,"transcribeMinutesLeft":48}""")!.Room);
        Assert.Equal(new CloudSpeedOffer.Room(null, 48), Account(""","limits":{"maxMeetingMinutes":null,"transcribeMinutesLeft":48}""")!.Room);
        Assert.Equal(new CloudSpeedOffer.Room(60, null), Account(""","limits":{"maxMeetingMinutes":60,"transcribeMinutesLeft":null}""", """{"used":12,"limit":null}""")!.Room);
        Assert.Equal(new CloudSpeedOffer.Room(60, 0), Account(""","limits":{"maxMeetingMinutes":60,"transcribeMinutesLeft":0}""")!.Room);
        Assert.Null(Account("")!.Room);
        Assert.Null(Account(""","limits":{}""")!.Room);
        Assert.Null(Account(""","limits":{"maxMeetingMinutes":60}""")!.Room);
        Assert.Null(Account(""","limits":{"transcribeMinutesLeft":48}""")!.Room);
        Assert.Null(Account(""","limits":{"maxMeetingMinutes":"60","transcribeMinutesLeft":48}""")!.Room);
        Assert.Null(Account(""","limits":7""")!.Room);

        static CloudSpeedOffer.Room? Free(string json) => CloudAccount.ParseFreePlan(JsonNode.Parse(json));
        Assert.Equal(new CloudSpeedOffer.Room(60, 120), Free("""{"transcribeMinutes":120,"maxMeetingMinutes":60,"summaries":10}"""));
        Assert.Equal(new CloudSpeedOffer.Room(null, null), Free("""{"transcribeMinutes":null,"maxMeetingMinutes":null}"""));
        Assert.Null(Free("""{"transcribeMinutes":120}"""));
        Assert.Null(Free("""{"transcribeMinutes":120,"maxMeetingMinutes":-1}"""));
        Assert.Null(CloudAccount.ParseFreePlan(null));
    }

    /// <summary>
    /// 這一場改用雲端記在工作裡（M§148.2）：重開 app、失敗重試照樣在雲端；取消過的回到設定，不會不問就又上傳；改在這台電腦轉就清掉
    /// </summary>
    [Fact]
    public void PayloadRemembersTheCloud()
    {
        var json = JobRunner.Encode(new TranscribePayload(600, "job1", Cloud: true));
        Assert.Equal(new TranscribePayload(600, "job1", Cloud: true), JobRunner.Decode<TranscribePayload>(json));
        Assert.DoesNotContain("cloud", JobRunner.Encode(new TranscribePayload(600)));
        Assert.False(JobRunner.Decode<TranscribePayload>("""{"until":600}""")!.Cloud);
        Assert.True(JobRunner.Decode<TranscribePayload>(TranscribePayload.Retrying(json, cancelled: false, languageChosen: false))!.Cloud);
        var chosen = JobRunner.Decode<TranscribePayload>(TranscribePayload.Retrying(json, cancelled: false, languageChosen: true))!;
        Assert.Equal((true, (string?)null), (chosen.Cloud, chosen.RemoteId));
        Assert.Equal(new TranscribePayload(600), JobRunner.Decode<TranscribePayload>(TranscribePayload.Retrying(json, cancelled: true, languageChosen: false)));
        Assert.Equal(new TranscribePayload(600), JobRunner.Decode<TranscribePayload>(TranscribePayload.Locally(json)));
        // 不是改用雲端的照舊：伺服器上的 id 留著（重試時接著拿）
        var server = JobRunner.Encode(new TranscribePayload(null, "job1"));
        Assert.Equal(server, TranscribePayload.Locally(server));
        Assert.Null(TranscribePayload.Locally(null));
    }

    // MARK: 引導的整理工具（R177，案例同 Mac 的 OnboardingProviderTests）

    /// <summary>「先不用」：有整理工具在用才寫成「不整理」</summary>
    [Fact]
    public void SkipTurnsOffOnlyWhenSomethingWouldSummarize()
    {
        Assert.False(OnboardingProvider.SkipTurnsOff(null, null));
        Assert.False(OnboardingProvider.SkipTurnsOff(null, LLMProvider.None));
        foreach (var cli in new[] { LLMProvider.Claude, LLMProvider.Codex, LLMProvider.Antigravity, LLMProvider.Grok }) Assert.True(OnboardingProvider.SkipTurnsOff(null, cli));
        foreach (var chosen in Enum.GetValues<LLMProvider>())
        {
            Assert.True(OnboardingProvider.SkipTurnsOff(chosen, null));
            Assert.True(OnboardingProvider.SkipTurnsOff(chosen, LLMProvider.Claude));
        }
    }

    /// <summary>雲端選項：Claude、ChatGPT、Gemini，沒有對應的 CLI、雲端開放、沒登入任何帳號，四個都成立才有</summary>
    [Fact]
    public void CloudIsOfferedOnlyWithoutCliAndAccount()
    {
        foreach (var usual in new[] { "claude", "chatgpt", "gemini" })
        {
            Assert.True(OnboardingProvider.OffersCloud(usual, hasCli: false, cloudAvailable: true, EnterpriseKind.None));
            Assert.False(OnboardingProvider.OffersCloud(usual, hasCli: true, cloudAvailable: true, EnterpriseKind.None));
            Assert.False(OnboardingProvider.OffersCloud(usual, hasCli: false, cloudAvailable: false, EnterpriseKind.None));
            Assert.False(OnboardingProvider.OffersCloud(usual, hasCli: false, cloudAvailable: true, EnterpriseKind.Cloud));
            Assert.False(OnboardingProvider.OffersCloud(usual, hasCli: false, cloudAvailable: true, EnterpriseKind.Company));
        }
        foreach (var usual in new[] { "cloud", "other", "none" }) Assert.False(OnboardingProvider.OffersCloud(usual, hasCli: false, cloudAvailable: true, EnterpriseKind.None));
    }

    /// <summary>切換第一段時自動選的不是還沒登入的雲端（不然會自己跳出瀏覽器）</summary>
    [Fact]
    public void AutomaticChoiceNeverOpensTheBrowser()
    {
        static OnboardingProvider.Option Option(LLMProvider provider, bool needsSignIn = false) => new(provider, "", "", needsSignIn);
        Assert.Equal(LLMProvider.OpenAI, OnboardingProvider.Automatic([Option(LLMProvider.Enterprise, true), Option(LLMProvider.OpenAI)])?.Provider);
        Assert.Equal(LLMProvider.Codex, OnboardingProvider.Automatic([Option(LLMProvider.Codex), Option(LLMProvider.OpenAI)])?.Provider);
        Assert.Equal(LLMProvider.Enterprise, OnboardingProvider.Automatic([Option(LLMProvider.Enterprise)])?.Provider);
        Assert.Null(OnboardingProvider.Automatic([Option(LLMProvider.Enterprise, true)]));
        Assert.Null(OnboardingProvider.Automatic([]));
    }

    /// <summary>加速的種類（R176.10）：沒真的用上顯示卡的都算沒有；只有 Intel 的才算 Intel</summary>
    [Fact]
    public void AccelerationKinds()
    {
        Assert.Equal(UsageStats.Accel.Nvidia, GpuAcceleration.AccelerationFor(GpuAcceleration.Pack.Cuda, intelOnly: false, used: true));
        Assert.Equal(UsageStats.Accel.Amd, GpuAcceleration.AccelerationFor(GpuAcceleration.Pack.Vulkan, intelOnly: false, used: true));
        Assert.Equal(UsageStats.Accel.Intel, GpuAcceleration.AccelerationFor(GpuAcceleration.Pack.Vulkan, intelOnly: true, used: true));
        Assert.Equal(UsageStats.Accel.None, GpuAcceleration.AccelerationFor(GpuAcceleration.Pack.None, intelOnly: false, used: true));
        foreach (var pack in Enum.GetValues<GpuAcceleration.Pack>()) Assert.Equal(UsageStats.Accel.None, GpuAcceleration.AccelerationFor(pack, intelOnly: false, used: false));
    }
}
