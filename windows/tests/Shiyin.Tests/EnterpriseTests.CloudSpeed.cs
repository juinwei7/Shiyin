using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Transcribe;
using Xunit;

namespace Shiyin.Tests;

/// <summary>轉到一半改用拾音雲端（R176、M§148.2、design-windows §11.95）：這台電腦的轉錄用假的引擎慢慢跑，雲端是假伺服器</summary>
public sealed partial class EnterpriseTests
{
    /// <summary>這台電腦轉得很慢：報一點進度，等到被停下來，或 Finish 之後轉好</summary>
    sealed class SlowEngines : ISpeechEngines
    {
        public readonly ManualResetEventSlim Finish = new();
        /// <summary>被停下來時丟的不是「取消」（子程序被結束的連線錯誤）</summary>
        public bool ThrowsOther;
        public int Runs;

        public List<TranscribedSegment> Fast(Whisper.IAudioStream audio, MeetingLanguage language, Action<double> progress, CancellationToken cancel)
        {
            Interlocked.Increment(ref Runs);
            List<float> samples = [];
            audio.Fill(samples, int.MaxValue / 2);
            progress(0.1);
            progress(0.2);
            WaitHandle.WaitAny([Finish.WaitHandle, cancel.WaitHandle], TimeSpan.FromSeconds(20));
            if (cancel.IsCancellationRequested) throw ThrowsOther ? new IOException("連線斷了") : new OperationCanceledException(cancel);
            return [new TranscribedSegment(0, 1, "這台電腦轉的", false)];
        }

        public List<TranscribedSegment> Qwen(float[] samples, IReadOnlyList<(int Start, int End)> chunks, MeetingLanguage language,
            IReadOnlyList<string> glossary, bool retry, bool guard, Whisper.WhisperControl control) => throw new NotSupportedException();
        public (List<TranscribedSegment> Segments, List<int> Seams, int SampleCount) WhisperFile(Whisper.IAudioStream audio, double chunkSeconds,
            string model, string prompt, string language, Whisper.WhisperControl control) => throw new NotSupportedException();
        public List<TranscribedSegment> WhisperSamples(float[] samples, IReadOnlyList<(int Start, int End)> chunks, string model, string prompt,
            string language, Whisper.WhisperControl control) => throw new NotSupportedException();
        public Speakers.Diarizer.Output Diarize(float[] samples, int? minSpeakers, Action<double> progress, CancellationToken cancel) => throw new NotSupportedException();
        public List<float[]?> Embed(float[] samples, IReadOnlyList<(double Start, double End)> spans, CancellationToken cancel) => throw new NotSupportedException();
    }

    /// <summary>快速辨識的模型當成裝好了（一個小檔案），不等下載</summary>
    ModelStore FastReady(ShiyinPaths paths)
    {
        var info = ModelStore.Info(ModelStore.Model.FastRecognition) with { Files = [new ModelStore.ModelFile("fast.bin", NowhereUrl + "fast.bin", 4, "")] };
        Directory.CreateDirectory(paths.Models);
        File.WriteAllBytes(Path.Combine(paths.Models, "fast.bin"), [1, 2, 3, 4]);
        return new ModelStore(paths.Models, http, OfflineModels(new Dictionary<ModelStore.Model, ModelStore.ModelInfo> { [ModelStore.Model.FastRecognition] = info }));
    }

    static JsonObject FreePlan(long minutes = 120, long longest = 60) => new() { ["transcribeMinutes"] = minutes, ["maxMeetingMinutes"] = longest, ["summaries"] = 10 };

    static JsonObject Limits(long left = 108, long longest = 60) => new() { ["maxMeetingMinutes"] = longest, ["transcribeMinutesLeft"] = left };

    /// <summary>會給上限的雲端；正式轉錄用這台電腦（快速辨識）</summary>
    void SlowComputer()
    {
        fake.Cloud = true;
        fake.Languages = new JsonArray("zh", "en", "ja");
        fake.FreePlan = FreePlan();
        fake.AccountLimits = Limits();
        fake.Minutes = (12, 120);
        settings.Set(AppSettings.TranscriptionEngineKey, "system");
        settings.Set(AppSettings.ProviderKey, "none");
        settings.Set(AppSettings.DiarizeKey, false);
    }

    (AppDatabase Db, JobRunner Runner, long Id) Transcribing(EnterpriseServer server, ISpeechEngines engines, double seconds = 4)
    {
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        var db = new AppDatabase(paths.Database, paths.Backups);
        opened.Add(db);
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http);
        var runner = new JobRunner(db, settings, paths, FastReady(paths), llm, new WavDecoder(), engines, new NoCompressor(), NoPower.Instance)
        {
            IdleDelay = TimeSpan.FromMilliseconds(100), Enterprise = server, ServerAutoLocalAfter = TimeSpan.FromMilliseconds(400),
        };
        var source = Path.Combine(home.Path, "會議.wav");
        File.Copy(Wav(seconds).Wav, source, overwrite: true);
        var id = Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
        runner.Start();
        return (db, runner, id);
    }

    /// <summary>「還要 15 分鐘」改成馬上：假引擎報 20% 之後就算慢</summary>
    CloudSpeed Offer(EnterpriseServer server, JobRunner runner, bool offline = false) =>
        new(settings, server, runner) { Threshold = TimeSpan.FromMilliseconds(1), Offline = () => offline };

    TranscribePayload Payload(AppDatabase db, long id) => JobRunner.Decode<TranscribePayload>(db.LastTranscribePayload(id)) ?? new TranscribePayload(null);

    /// <summary>沒登入：看免費方案收不收得下；確認、登入之後才停這台電腦的，換過去接著同一個工作；沒勾「之後也用」的設定不動</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task SlowTranscriptionMovesToTheCloud(bool always, bool throwsOther)
    {
        SlowComputer();
        var server = CloudServer();
        var engines = new SlowEngines { ThrowsOther = throwsOther };
        var (db, runner, id) = Transcribing(server, engines);
        try
        {
            var offer = Offer(server, runner);
            await Eventually(() => offer.For(id) == CloudSpeed.Row.Offer, 15);
            // 一直問也只問一次 info
            for (var i = 0; i < 20; i++) offer.For(id);
            Assert.Equal(1, fake.InfoRequests);
            var job = db.LatestJob(id)!.Id;

            offer.SignIn(id, always);
            Assert.Equal(CloudSpeed.Row.SigningIn, offer.For(id));
            await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
            ServerUse.AfterSignIn(settings, server);
            // 登入本身不會停這台電腦的，也不改設定（R136.6）
            Assert.True(runner.ShownJob(id)!.Here);
            Assert.True(await offer.SignedIn());
            // 等這台電腦停下來的時候是 Switching（會議頁寫「正在改用拾音雲端轉錄…」），停好了就沒有這一行
            Assert.True(offer.For(id) is CloudSpeed.Row.Switching or CloudSpeed.Row.None);
            await Eventually(() => db.Segments(id).Count > 0, 15);
            Assert.Equal(["大家好", "開始開會"], db.Segments(id).Select(s => s.Text));
            await Eventually(() => fake.JobStatus == "none", 10);
            // 同一個工作接著做，沒有重新排
            Assert.Equal(job, db.LatestJob(id)!.Id);
            Assert.Equal(1, engines.Runs);
            Assert.Equal(always ? "server" : "system", settings.String(AppSettings.TranscriptionEngineKey));
            if (always)
            {
                // 改回來時是原本的引擎
                ServerUse.SetTranscription(settings, false);
                Assert.Equal("system", settings.String(AppSettings.TranscriptionEngineKey));
            }
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>登入之後分鐘不夠、比單場上限長、雲端回得怪：這台電腦照樣接著轉，說原因；按「知道了」就不再推薦這一次</summary>
    [Theory]
    [InlineData("minutes")]
    [InlineData("long")]
    [InlineData("old")]
    public async Task KeepsTranscribingHereWhenTheCloudCannotTakeIt(string problem)
    {
        SlowComputer();
        var server = await CloudSignedIn();
        await server.RefreshCloudAccount(force: true);
        var engines = new SlowEngines();
        var (db, runner, id) = Transcribing(server, engines);
        try
        {
            var offer = Offer(server, runner);
            await Eventually(() => offer.For(id) == CloudSpeed.Row.Offer, 15);
            switch (problem)
            {
                // 用量還是 12／120，但別台正在轉的把剩的都佔走了：照雲端說的「剩幾分鐘」，不自己算
                case "minutes": fake.AccountLimits = Limits(left: 0); break;
                case "long": fake.AccountLimits = Limits(longest: 0); break;
                default: fake.AccountLimits = null; break;
            }
            Assert.False(await offer.Use(id, always: true));
            Assert.Equal(CloudSpeed.Row.Problem, offer.For(id));
            Assert.Equal(problem != "old", offer.Current!.Upgrade);
            Assert.True(runner.ShownJob(id)!.Here);
            Assert.False(Payload(db, id).Cloud);
            Assert.Equal("system", settings.String(AppSettings.TranscriptionEngineKey));
            offer.Acknowledge(id);
            fake.AccountLimits = Limits();
            await server.RefreshCloudAccount(force: true);
            Assert.Equal(CloudSpeed.Row.None, offer.For(id));
            engines.Finish.Set();
            await Eventually(() => db.Segments(id).Count > 0, 15);
            Assert.Equal(["這台電腦轉的"], db.Segments(id).Select(s => s.Text));
            Assert.Equal("none", fake.JobStatus);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>不推薦的情況（R176.5、R176.7、R176.8）：收不下、語言不支援、舊的雲端、沒有網路、按過「不用」、登入公司的伺服器、設成完全離線</summary>
    [Theory]
    [InlineData("long")]
    [InlineData("minutes")]
    [InlineData("language")]
    [InlineData("old")]
    [InlineData("offline")]
    [InlineData("dismissed")]
    [InlineData("company")]
    [InlineData("fast")]
    [InlineData("local")]
    public async Task NotOffered(string why)
    {
        SlowComputer();
        switch (why)
        {
            case "long": fake.FreePlan = FreePlan(longest: 0); break;
            case "minutes": fake.FreePlan = FreePlan(minutes: 0); break;
            case "language": fake.Languages = new JsonArray("en"); break;
            case "old": fake.FreePlan = null; break;
            // 「不整理」（SlowComputer 設的）加上關掉匿名統計＝說明裡的完全離線
            case "local": settings.Set(UsageStats.EnabledKey, false); break;
        }
        EnterpriseServer server;
        if (why == "company")
        {
            fake.Cloud = false;
            server = await SignedIn();
            settings.Set(AppSettings.TranscriptionEngineKey, "system");
        }
        else server = CloudServer();
        var before = fake.InfoRequests;
        var engines = new SlowEngines();
        var (_, runner, id) = Transcribing(server, engines);
        try
        {
            var offer = why == "fast" ? new CloudSpeed(settings, server, runner) { Offline = () => false } : Offer(server, runner, offline: why == "offline");
            if (why == "dismissed") offer.Dismiss();
            await Eventually(() => runner.ShownJob(id)?.Remaining is not null, 15);
            Assert.Equal(CloudSpeed.Row.None, offer.For(id));
            await Task.Delay(300);
            Assert.Equal(CloudSpeed.Row.None, offer.For(id));
            // 不會推薦的不去問雲端
            if (why is "offline" or "dismissed" or "company" or "fast" or "local") Assert.Equal(before, fake.InfoRequests);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>取消登入、登入失敗：這台電腦照樣接著轉；取消的回到推薦</summary>
    [Fact]
    public async Task CancelledSignInKeepsTranscribingHere()
    {
        SlowComputer();
        var server = CloudServer();
        var engines = new SlowEngines();
        var (db, runner, id) = Transcribing(server, engines);
        try
        {
            var offer = Offer(server, runner);
            await Eventually(() => offer.For(id) == CloudSpeed.Row.Offer, 15);
            offer.SignIn(id, always: true);
            offer.SignInCancelled();
            Assert.Equal(CloudSpeed.Row.Offer, offer.For(id));
            offer.SignIn(id, always: true);
            offer.SignInFailed("連不上");
            Assert.Equal((CloudSpeed.Row.Problem, "連不上"), (offer.For(id), offer.Current?.Text));
            Assert.False(await offer.SignedIn());
            engines.Finish.Set();
            await Eventually(() => db.Segments(id).Count > 0, 15);
            Assert.Equal(["這台電腦轉的"], db.Segments(id).Select(s => s.Text));
            Assert.Equal(CloudSpeed.Row.None, offer.For(id));
            Assert.Equal("system", settings.String(AppSettings.TranscriptionEngineKey));
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>看確認視窗、登入的時候這台電腦轉完了：用轉好的，不上傳、不改設定；按兩次只換一次</summary>
    [Fact]
    public async Task JustFinishedHereIsNotUploaded()
    {
        SlowComputer();
        var server = await CloudSignedIn();
        var engines = new SlowEngines();
        var (db, runner, id) = Transcribing(server, engines);
        try
        {
            var offer = Offer(server, runner);
            await Eventually(() => offer.For(id) == CloudSpeed.Row.Offer, 15);
            engines.Finish.Set();
            await Eventually(() => db.LatestJob(id)?.Status is not (JobStatus.Queued or JobStatus.Running), 15);
            Assert.False(await offer.Use(id, always: true));
            Assert.Equal((CloudSpeed.Row.None, (CloudSpeed.Problem?)null), (offer.For(id), offer.Current));
            Assert.False(runner.TranscribeOnCloud(id, always: true));
            Assert.Equal(["這台電腦轉的"], db.Segments(id).Select(s => s.Text));
            Assert.Equal("none", fake.JobStatus);
            Assert.Equal("system", settings.String(AppSettings.TranscriptionEngineKey));
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>換過去之後連不上：自動改回這台電腦（R176.6），記在工作裡的雲端清掉，不再推薦這一場</summary>
    [Fact]
    public async Task ReturnsHereWhenTheCloudIsUnreachable()
    {
        SlowComputer();
        var server = await CloudSignedIn();
        _ = await server.AccessToken();
        await server.RefreshCloudAccount(force: true);
        var engines = new SlowEngines();
        var (db, runner, id) = Transcribing(server, engines);
        try
        {
            var offer = Offer(server, runner);
            await Eventually(() => offer.For(id) == CloudSpeed.Row.Offer, 15);
            settings.Set(EnterpriseServer.UrlKey, "http://127.0.0.1:9");
            Assert.True(runner.TranscribeOnCloud(id));
            Assert.False(runner.TranscribeOnCloud(id));
            await Eventually(() => engines.Runs == 2, 20);
            await Eventually(() => runner.ShownJob(id) is { Here: true, LeftCloud: true, Remaining: not null }, 15);
            Assert.False(Payload(db, id).Cloud);
            Assert.Equal(CloudSpeed.Row.None, offer.For(id));
            engines.Finish.Set();
            await Eventually(() => db.Segments(id).Count > 0, 15);
            Assert.Equal(["這台電腦轉的"], db.Segments(id).Select(s => s.Text));
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>失敗後按「改在這台電腦轉錄」重試的，之後又改用雲端：那個記號不算了，不會一上去又跳回這台電腦、從頭轉</summary>
    [Fact]
    public async Task RetriedHereStillMovesToTheCloud()
    {
        SlowComputer();
        var server = await CloudSignedIn();
        await server.RefreshCloudAccount(force: true);
        var engines = new SlowEngines();
        var (db, runner, id) = Transcribing(server, engines);
        try
        {
            await Eventually(() => runner.ShownJob(id)?.Here == true, 15);
            runner.MarkLocal(db.LatestJob(id)!.Id!.Value);
            Assert.True(runner.TranscribeOnCloud(id));
            await Eventually(() => db.Segments(id).Count > 0, 15);
            Assert.Equal(["大家好", "開始開會"], db.Segments(id).Select(s => s.Text));
            Assert.Equal(1, engines.Runs);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>換過去之後 app 重開：照樣在雲端轉，設定不用是伺服器；登出了就回到這台電腦，後來登入公司的伺服器也不會送過去</summary>
    [Theory]
    [InlineData("restart")]
    [InlineData("signedOut")]
    [InlineData("company")]
    public async Task ReopenedAppKeepsTheChoice(string after)
    {
        SlowComputer();
        EnterpriseServer server;
        if (after == "restart") server = await CloudSignedIn();
        else if (after == "company")
        {
            fake.Cloud = false;
            server = await SignedIn();
        }
        else server = CloudServer();
        settings.Set(AppSettings.TranscriptionEngineKey, "system");
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        long id;
        using (var before = new AppDatabase(paths.Database, paths.Backups))
        {
            var source = Path.Combine(home.Path, "會議.wav");
            File.Copy(Wav(4).Wav, source);
            id = Importer.ImportFile(source, new ImportOptions(), before, paths, settings).Id!.Value;
            before.SetJobPayload(before.LatestJob(id)!.Id!.Value, JobRunner.Encode(new TranscribePayload(null, Cloud: true)));
        }
        using var db = new AppDatabase(paths.Database, paths.Backups);
        var engines = new SlowEngines();
        engines.Finish.Set();
        var runner = new JobRunner(db, settings, paths, FastReady(paths), new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http),
            new WavDecoder(), engines, new NoCompressor(), NoPower.Instance) { IdleDelay = TimeSpan.FromMilliseconds(100), Enterprise = server };
        runner.Start();
        try
        {
            await Eventually(() => db.Segments(id).Count > 0, 15);
            Assert.Equal(after == "restart" ? ["大家好", "開始開會"] : ["這台電腦轉的"], db.Segments(id).Select(s => s.Text));
            Assert.Equal(after == "restart" ? 0 : 1, engines.Runs);
            if (after != "restart") Assert.False(Payload(db, id).Cloud);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>轉到一半按「取消」：是取消，不是改用雲端</summary>
    [Fact]
    public async Task CancelIsStillCancel()
    {
        SlowComputer();
        var server = await CloudSignedIn();
        var engines = new SlowEngines();
        var (db, runner, id) = Transcribing(server, engines);
        try
        {
            await Eventually(() => runner.ShownJob(id)?.Here == true, 15);
            runner.Cancel(id);
            Assert.False(runner.TranscribeOnCloud(id));
            await Eventually(() => !runner.IsBusy, 15);
            Assert.Equal(JobStatus.Cancelled, db.LatestJob(id)!.Status);
            Assert.Empty(db.Segments(id));
            Assert.Equal("none", fake.JobStatus);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>「不整理」的人用了雲端整理再登出（R177.5）：回到「不整理」，不會變成沒選過、自動用 CLI 送出去；沒選過的照舊回到沒選過</summary>
    [Theory]
    [InlineData("none", "none")]
    [InlineData("claude", null)]
    [InlineData(null, null)]
    public async Task SignOutRestoresNoSummaries(string? before, string? after)
    {
        var server = await CloudSignedIn();
        settings.Set(ServerUse.PreviousProviderKey, "none");   // 之前留下來的
        if (before is null) settings.Remove(AppSettings.ProviderKey); else settings.Set(AppSettings.ProviderKey, before);
        ServerUse.SetSummarizer(settings, true);
        await server.SignOut();
        Assert.Equal(after, settings.String(AppSettings.ProviderKey));
        // 設定的選單、引導選了「拾音雲端」也一樣記得住
        await CloudSignedIn();
        settings.Set(ServerUse.PreviousProviderKey, "none");
        if (before is null) settings.Remove(AppSettings.ProviderKey); else settings.Set(AppSettings.ProviderKey, before);
        ServerUse.Choose(settings, LLMProvider.Enterprise);
        ServerUse.ForgetSummarizer(settings);
        Assert.Equal(after, settings.String(AppSettings.ProviderKey));
        // 選的不是伺服器的：不動
        ServerUse.Choose(settings, LLMProvider.Codex);
        ServerUse.ForgetSummarizer(settings);
        Assert.Equal("codex", settings.String(AppSettings.ProviderKey));
    }
}
