using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Speakers;
using Shiyin.Transcribe;
using Shiyin.Whisper;
using Xunit;

namespace Shiyin.Tests;

/// <summary>不碰畫面的 app 邏輯（design-windows §1）：設定、模型下載、匯入、封包、轉錄流程、工作佇列</summary>
public sealed class ServicesTests : IDisposable
{
    readonly TempHome home = new();
    readonly ShiyinPaths paths;
    readonly AppDatabase db;
    readonly HttpClient http = new();
    readonly TestServer server = new();

    public ServicesTests()
    {
        paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        db = new AppDatabase(paths.Database, paths.Backups);
        db.SeedTemplates();
    }

    public void Dispose()
    {
        server.Dispose();
        http.Dispose();
        db.Dispose();
        home.Dispose();
    }

    static void WriteWav(string path, int channels, double seconds, float amplitude = 0.1f)
    {
        var count = (int)(seconds * 16000);
        var data = Enumerable.Range(0, channels).Select(c => Enumerable.Range(0, count).Select(i => amplitude * MathF.Sin(i * 0.05f * (c + 1))).ToArray()).ToList();
        using var writer = new WavWriter(path, channels);
        writer.Write(data, count);
    }

    // MARK: 設定

    [Fact]
    public void SettingsPersistAndOverridesStayInMemory()
    {
        var file = Path.Combine(home.Path, "settings.json");
        var settings = AppSettings.Load(file, AppSettings.ParseOverrides(["--set", "llmProvider=none", "--set", "autoSummarize=NO", "other"]));
        Assert.Equal(LLMProvider.None, settings.Provider);
        Assert.False(settings.AutoSummarize);
        Assert.True(settings.CompressAudio);
        settings.Set(AppSettings.CompressAudioKey, false);
        settings.Set(AppSettings.ProviderKey, "gemini");          // 被啟動參數覆蓋的設定：只在記憶體
        settings.Set(AppSettings.RecordSourceKey, "both");
        var again = AppSettings.Load(file);
        Assert.False(again.CompressAudio);
        Assert.Equal("both", again.RecordSource);
        // 沒選過整理工具、也沒有 claude、codex（測試裡沒給找 CLI 的方法）：先不整理（R35.1）
        Assert.Null(again.ChosenProvider);
        Assert.Equal(LLMProvider.None, again.Provider);
        Assert.True(again.NeedsProviderSetup);
        Assert.True(again.AutoSummarize);
        Assert.Equal(LLMProvider.Gemini, settings.Provider);
        // 壞掉的檔案當成沒有設定
        File.WriteAllText(file, "{not json");
        Assert.Equal("mic", AppSettings.Load(file).RecordSource);
    }

    [Fact]
    public void ProviderFallsBackToInstalledCli()
    {
        // 沒選過：找得到的 CLI（R35.1）；找不到是「還沒設定」，跟使用者選的「不整理」分開（R35.2）
        var settings = AppSettings.InMemory();
        LLMProvider? installed = LLMProvider.Codex;
        settings.DetectCli = () => installed;
        Assert.Equal((LLMProvider.Codex, false), (settings.Provider, settings.NeedsProviderSetup));
        installed = null;
        Assert.Equal((LLMProvider.None, true), (settings.Provider, settings.NeedsProviderSetup));
        settings.Set(AppSettings.ProviderKey, "none");
        Assert.Equal((LLMProvider.None, false), (settings.Provider, settings.NeedsProviderSetup));
        settings.Set(AppSettings.ProviderKey, "gemini");
        Assert.Equal((LLMProvider.Gemini, false), (settings.Provider, settings.NeedsProviderSetup));
        // 清掉設定（選「之後再設定」）就回到沒選過
        settings.Remove(AppSettings.ProviderKey);
        Assert.Equal((LLMProvider.None, true), (settings.Provider, settings.NeedsProviderSetup));
        settings.DebugProvider = LLMProvider.Anthropic;
        Assert.Equal((LLMProvider.Anthropic, false), (settings.Provider, settings.NeedsProviderSetup));
    }

    [Fact]
    public void SummarizerReadinessFollowsSettings()
    {
        // 準備好了沒（R45.1、M§34.1）：不送請求，只看有沒有 CLI、登入狀態、key、網址和模型
        var settings = AppSettings.InMemory();
        var tools = new HashSet<string>();
        var keys = new HashSet<string>();
        bool? loggedIn = null;
        settings.HasTool = tools.Contains;
        settings.HasKey = keys.Contains;
        settings.CliLoggedIn = _ => loggedIn;
        SummarizerProblemKind? Kind() => settings.SummarizerProblem?.Kind;
        Assert.Equal(SummarizerProblemKind.NotChosen, Kind());
        settings.Set(AppSettings.ProviderKey, "none");
        Assert.Equal(SummarizerProblemKind.Off, Kind());
        settings.Set(AppSettings.ProviderKey, "claude");
        Assert.Equal(SummarizerProblemKind.NotInstalled, Kind());
        tools.Add("claude");
        Assert.True(settings.SummarizerReady);   // 看不出登入狀態：當作準備好（D112）
        loggedIn = false;
        Assert.Equal(SummarizerProblemKind.NotLoggedIn, Kind());
        Assert.True(settings.SummarizerProblem!.OffersLogin);
        Assert.Equal("登入 Claude Code", settings.SummarizerProblem!.ActionTitle);
        loggedIn = true;
        Assert.True(settings.SummarizerReady);
        settings.Set(AppSettings.ProviderKey, "gemini");
        Assert.Equal(SummarizerProblemKind.MissingKey, Kind());
        Assert.Equal("打開設定", settings.SummarizerProblem!.ActionTitle);
        keys.Add("gemini");
        Assert.True(settings.SummarizerReady);
        settings.Set(AppSettings.ProviderKey, "openaiCompatible");
        Assert.Equal(SummarizerProblemKind.Incomplete, Kind());
        settings.Set(AppSettings.CompatibleBaseUrlKey, "http://localhost:11434/v1");
        Assert.Equal(SummarizerProblemKind.Incomplete, Kind());   // 還沒有模型
        settings.Set(LLMProvider.OpenAICompatible.ModelKey(), "llama3");
        Assert.True(settings.SummarizerReady);

        // 暫停（R46.3、M§34.4）：指紋（工具、模型、網址、key）變了就解除
        settings.Set(AppSettings.ProviderKey, "gemini");
        var changes = 0;
        settings.SummarizerChanged += () => changes++;
        settings.PauseSummarizer(LLMProvider.Gemini, LLMException.Rejected("Gemini 回傳 HTTP 401（API key 錯誤或已失效）：Invalid API Key"));
        Assert.Equal(SummarizerProblemKind.Paused, Kind());
        Assert.StartsWith("Gemini 回傳 HTTP 401", settings.SummarizerProblem!.Message);
        settings.NotifyKeysChanged();
        Assert.True(settings.SummarizerReady);
        settings.PauseSummarizer(LLMProvider.Gemini, LLMException.Rejected("x"));
        settings.Set(LLMProvider.Gemini.ModelKey(), "gemini-pro");
        Assert.True(settings.SummarizerReady);
        settings.PauseSummarizer(LLMProvider.Gemini, LLMException.Rejected("x"));
        settings.Set(AppSettings.ProviderKey, "anthropic");
        keys.Add("anthropic");
        Assert.True(settings.SummarizerReady);   // 換了工具
        settings.Set(AppSettings.ProviderKey, "gemini");
        Assert.Equal(SummarizerProblemKind.Paused, Kind());   // 換回來、設定都沒變：還是暫停
        settings.ClearSummarizerPause();
        Assert.True(settings.SummarizerReady);
        Assert.True(changes >= 5);
    }

    /// <summary>Grok（grok CLI，R185、M§154）：跟其他 CLI 一樣的準備狀態、訊息、登入按鈕</summary>
    [Fact]
    public void GrokIsACliLikeTheOthers()
    {
        Assert.Equal(LLMProvider.Grok, LLMProviders.Parse("grok"));
        Assert.Equal(("Grok（grok CLI）", "grok", true, "Grok", "Grok", "grokModel", "", false),
            (LLMProvider.Grok.Label(), LLMProvider.Grok.CliName(), LLMProvider.Grok.IsCli(), LLMProvider.Grok.ShortLabel(), LLMProvider.Grok.CliProductName(),
             LLMProvider.Grok.ModelKey(), LLMProvider.Grok.DefaultModel(), LLMProvider.Grok.UsesApiKey()));
        var settings = AppSettings.InMemory();
        var installed = false;
        bool? loggedIn = null;
        settings.HasTool = name => name == "grok" && installed;
        settings.CliLoggedIn = p => p == LLMProvider.Grok ? loggedIn : null;
        settings.Set(AppSettings.ProviderKey, "grok");
        Assert.Equal((SummarizerProblemKind.NotInstalled, "這台電腦找不到 grok。沒有在用 Grok 的話，請到設定 → 整理工具改用 API（填 API key）或選「不整理」"),
            (settings.SummarizerProblem!.Kind, settings.SummarizerProblem.Message));
        installed = true;
        Assert.Null(settings.SummarizerProblem);
        loggedIn = false;
        Assert.Equal((SummarizerProblemKind.NotLoggedIn, "Grok 還沒登入，登入之後才能整理（終端機指令：grok login）。", "登入 Grok"),
            (settings.SummarizerProblem!.Kind, settings.SummarizerProblem.Message, settings.SummarizerProblem.ActionTitle));
        Assert.Equal("Grok 還沒登入或登入已過期，請重新登入後再試一次（終端機指令：grok login）。", LLMException.NotLoggedIn("grok").Message);
        Assert.Equal("Grok 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 API 或其他整理工具。", LLMException.CliLimited(LLMProvider.Grok, null, "").Message);
    }

    /// <summary>Antigravity（agy CLI，R121、M§95）：跟另外兩個 CLI 一樣的準備狀態、訊息、登入按鈕（R121.2）</summary>
    [Fact]
    public void AntigravityIsACliLikeTheOthers()
    {
        Assert.Equal(LLMProvider.Antigravity, LLMProviders.Parse("antigravity"));
        Assert.Equal(("antigravity", "agy", true, "Antigravity", "Antigravity", "antigravityModel"),
            (LLMProvider.Antigravity.Code(), LLMProvider.Antigravity.CliName(), LLMProvider.Antigravity.IsCli(),
             LLMProvider.Antigravity.ShortLabel(), LLMProvider.Antigravity.CliProductName(), LLMProvider.Antigravity.ModelKey()));
        Assert.Equal("Antigravity（agy CLI）", LLMProvider.Antigravity.Label());
        Assert.Equal("", LLMProvider.Antigravity.DefaultModel());   // 不填用 agy 自己的預設（R121.6）
        Assert.False(LLMProvider.Antigravity.UsesApiKey());
        // 選單的順序：Codex 後面（同 Mac 的 allCases）
        Assert.Equal(["claude", "codex", "antigravity", "grok", "anthropic"], LLMProviders.All.Take(5).Select(p => p.Code()));
        Assert.Equal(["claude", "codex", "agy", "grok"], LLMProviders.All.Select(p => p.CliName()).OfType<string>());
        Assert.Equal("Claude Code", LLMProvider.Claude.CliProductName());

        var settings = AppSettings.InMemory();
        var tools = new HashSet<string>();
        bool? loggedIn = null;
        settings.HasTool = tools.Contains;
        settings.CliLoggedIn = p => p == LLMProvider.Antigravity ? loggedIn : null;
        settings.Set(AppSettings.ProviderKey, "antigravity");
        var problem = settings.SummarizerProblem!;
        Assert.Equal(SummarizerProblemKind.NotInstalled, problem.Kind);
        Assert.Equal("這台電腦找不到 agy。沒有在用 Antigravity 的話，請到設定 → 整理工具改用 API（填 API key）或選「不整理」", problem.Message);
        Assert.Equal("打開設定", problem.ActionTitle);
        tools.Add("agy");
        Assert.True(settings.SummarizerReady);   // 看不出登入狀態：當作準備好（D112）
        loggedIn = false;
        problem = settings.SummarizerProblem!;
        Assert.Equal(SummarizerProblemKind.NotLoggedIn, problem.Kind);
        Assert.Equal("Antigravity 還沒登入，登入之後才能整理（終端機指令：agy）。", problem.Message);
        Assert.Equal("登入 Antigravity", problem.ActionTitle);
        loggedIn = true;
        Assert.True(settings.SummarizerReady);
        // 整理時發現沒登入：暫停、按鈕是登入（看錯誤的種類，不看說明的文字，M§149.4）
        var notLoggedIn = LLMException.NotLoggedIn("agy");
        Assert.Equal("Antigravity 還沒登入或登入已過期，請重新登入後再試一次（終端機指令：agy）。", notLoggedIn.Message);
        Assert.Equal("LLMError.notLoggedIn(agy)", notLoggedIn.LogSummary);
        settings.PauseSummarizer(LLMProvider.Antigravity, notLoggedIn);
        Assert.True(settings.SummarizerProblem!.OffersLogin);
        Assert.Equal("登入 Antigravity", settings.SummarizerProblem!.ActionTitle);
        settings.PauseSummarizer(LLMProvider.Antigravity, LLMException.NotConfigured("請重新登入"));
        Assert.False(settings.SummarizerProblem!.OffersLogin);

        // 額度用完：說是 Antigravity、建議先換 Gemini API 或其他整理工具，下一行附原文（R62）
        Assert.Equal("Antigravity 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Gemini API 或其他整理工具。",
            LLMException.CliLimited(LLMProvider.Antigravity, null, "").Message);
        Assert.Equal("Antigravity 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Gemini API 或其他整理工具。\n"
            + "Antigravity 的訊息：429 Too Many Requests: quota exhausted",
            LLMException.CliLimited(LLMProvider.Antigravity, null, "429 Too Many Requests: quota exhausted\n").Message);
    }

    [Fact]
    public void LLMErrorKindsSeparateSetupProblems()
    {
        // 設定問題（R46.1）：重試也不會好；error_kind 的字串同 Mac 的 logSummary
        Assert.True(LLMException.Rejected("x").IsSetupProblem);
        Assert.True(LLMException.NotConfigured("x").IsSetupProblem);
        Assert.False(LLMException.Limited("x").IsSetupProblem);
        Assert.False(LLMException.Unreachable("x").IsSetupProblem);
        Assert.Equal("LLMError.rejected", LLMException.Rejected("x").LogSummary);
        Assert.True(LLMException.IsSetupProblemKind("LLMError.missingKey(Gemini)"));
        Assert.True(LLMException.IsSetupProblemKind("LLMError.rejected"));
        Assert.False(LLMException.IsSetupProblemKind("LLMError.limited"));
        Assert.False(LLMException.IsSetupProblemKind(null));
    }

    [Fact]
    public void ErrorKindsSayWhichTranscriptionFailure()
    {
        // 回報問題、log 寫出轉錄失敗是哪一種（R54.4、design-windows §12.7）：原本只看得到「WhisperException」
        Assert.Equal("WhisperError.modelMissing", new WhisperException(WhisperErrorKind.ModelMissing).LogSummary());
        Assert.Equal("WhisperError.loadFailed", new WhisperException(WhisperErrorKind.LoadFailed).LogSummary());
        Assert.Equal("WhisperError.failed(-6)", new WhisperException(WhisperErrorKind.Failed, -6).LogSummary());
        Assert.Equal("WhisperError.cancelled", new WhisperException(WhisperErrorKind.Cancelled).LogSummary());
        Assert.Equal("WhisperError.empty", new WhisperException(WhisperErrorKind.Empty).LogSummary());
        Assert.Equal("WhisperError.qwenFailed", new WhisperException(WhisperErrorKind.QwenFailed).LogSummary());
        Assert.Equal("WhisperError.qwenFailed(500)", new WhisperException(WhisperErrorKind.QwenFailed, 500).LogSummary());
        // Windows 系統元件（COM、Media Foundation）的錯誤寫 HRESULT，不寫訊息
        Assert.Equal("COMException 0xC00D36C4", new System.Runtime.InteropServices.COMException("機密", unchecked((int)0xC00D36C4)).LogSummary());
        Assert.Equal("LLMError.rejected", ((Exception)LLMException.Rejected("x")).LogSummary());
        Assert.Equal("InvalidOperationException", new InvalidOperationException("機密").LogSummary());
    }

    [Fact]
    public void PathsRequireHomeOutsideWindows()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Windows 上沒有 SHIYIN_HOME 時用 %LOCALAPPDATA%，這條規則只管其他系統");
        var saved = Environment.GetEnvironmentVariable("SHIYIN_HOME");
        try
        {
            Environment.SetEnvironmentVariable("SHIYIN_HOME", null);
            Assert.Throws<InvalidOperationException>(ShiyinPaths.FromEnvironment);
            Environment.SetEnvironmentVariable("SHIYIN_HOME", home.Path);
            Assert.Equal(home.Path, ShiyinPaths.FromEnvironment().Home);
        }
        finally { Environment.SetEnvironmentVariable("SHIYIN_HOME", saved); }
    }

    // MARK: 模型下載

    sealed record Served(byte[] Data, bool SupportsRange = true, int Status = 200, int DelayPerChunkMs = 0);

    void Serve(Dictionary<string, Served> files, List<string>? ranges = null)
    {
        server.Handle = async c =>
        {
            var path = c.Request.Url!.AbsolutePath;
            if (!files.TryGetValue(path, out var file)) { c.Response.StatusCode = 404; c.Response.Close(); return; }
            if (file.Status != 200) { c.Response.StatusCode = file.Status; c.Response.Close(); return; }
            var start = 0;
            var range = c.Request.Headers["Range"];
            lock (files) ranges?.Add(range ?? "");
            if (range is not null && file.SupportsRange)
            {
                start = int.Parse(range["bytes=".Length..].TrimEnd('-'));
                if (start >= file.Data.Length) { c.Response.StatusCode = 416; c.Response.Close(); return; }
                c.Response.StatusCode = 206;
                c.Response.Headers["Content-Range"] = $"bytes {start}-{file.Data.Length - 1}/{file.Data.Length}";
            }
            c.Response.ContentLength64 = file.Data.Length - start;
            for (var i = start; i < file.Data.Length; i += 4096)
            {
                await c.Response.OutputStream.WriteAsync(file.Data.AsMemory(i, Math.Min(4096, file.Data.Length - i)));
                if (file.DelayPerChunkMs > 0) await Task.Delay(file.DelayPerChunkMs);
            }
            c.Response.Close();
        };
    }

    static byte[] Bytes(int n, int seed) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }
    static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    static async Task<ModelStore.State> WaitFor(ModelStore store, ModelStore.Model model, Func<ModelStore.State, bool> done, int seconds = 20)
    {
        var state = store.StateOf(model);
        await Eventually(() => done(state = store.StateOf(model)), seconds);
        return state;
    }

    [Fact]
    public async Task ModelDownloadResumesAndVerifies()
    {
        var a = Bytes(1_000_000, 1);
        var b = Bytes(5_000, 2);
        var ranges = new List<string>();
        Serve(new() { ["/a.bin"] = new(a, DelayPerChunkMs: 5), ["/b.txt"] = new(b) }, ranges);
        var catalog = OfflineModels(new Dictionary<ModelStore.Model, ModelStore.ModelInfo>
        {
            [ModelStore.Model.FastRecognition] = new("fast", [new("sensevoice/a.bin", server.Url + "/a.bin", a.Length, Sha(a)),
                                                              new("sensevoice/b.txt", server.Url + "/b.txt", b.Length, Sha(b))]),
        });
        var store = new ModelStore(paths.Models, http, catalog);
        var installed = new TaskCompletionSource();
        store.Installed += _ => installed.TrySetResult();
        store.Start(ModelStore.Model.FastRecognition);
        await WaitFor(store, ModelStore.Model.FastRecognition, s => s is ModelStore.State.Downloading { Received: > 20_000 });
        store.Pause(ModelStore.Model.FastRecognition);
        Assert.IsType<ModelStore.State.Paused>(store.StateOf(ModelStore.Model.FastRecognition));
        await store.Pending(ModelStore.Model.FastRecognition);
        // 重開 app：從 .part 判斷是暫停的
        var reopened = new ModelStore(paths.Models, http, catalog);
        reopened.Installed += _ => installed.TrySetResult();
        Assert.IsType<ModelStore.State.Paused>(reopened.StateOf(ModelStore.Model.FastRecognition));
        reopened.Start(ModelStore.Model.FastRecognition);
        var state = await WaitFor(reopened, ModelStore.Model.FastRecognition, s => s is ModelStore.State.Installed or ModelStore.State.Failed);
        Assert.True(state is ModelStore.State.Installed, state.ToString());
        await installed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(a, File.ReadAllBytes(Path.Combine(paths.Models, "sensevoice", "a.bin")));
        Assert.Equal(b, File.ReadAllBytes(Path.Combine(paths.Models, "sensevoice", "b.txt")));
        Assert.Empty(Directory.GetFiles(paths.Models, "*.part", SearchOption.AllDirectories));
        Assert.Contains(ranges, r => r.StartsWith("bytes=") && r != "bytes=0-");
        Assert.True(new ModelStore(paths.Models, http, catalog).IsInstalled(ModelStore.Model.FastRecognition));
    }

    [Fact]
    public async Task ModelDownloadFailures()
    {
        var a = Bytes(10_000, 3);
        Serve(new() { ["/bad.bin"] = new(a), ["/missing.bin"] = new(a, Status: 404), ["/norange.bin"] = new(a, SupportsRange: false) });
        var catalog = OfflineModels(new Dictionary<ModelStore.Model, ModelStore.ModelInfo>
        {
            [ModelStore.Model.Breeze] = new("bad", [new("bad.bin", server.Url + "/bad.bin", a.Length, new string('0', 64))]),
            [ModelStore.Model.Japanese] = new("missing", [new("missing.bin", server.Url + "/missing.bin", a.Length, Sha(a))]),
            [ModelStore.Model.LanguageDetection] = new("norange", [new("norange.bin", server.Url + "/norange.bin", a.Length, Sha(a))]),
        });
        var store = new ModelStore(paths.Models, http, catalog);
        store.Start(ModelStore.Model.Breeze);
        var bad = await WaitFor(store, ModelStore.Model.Breeze, s => s is ModelStore.State.Failed or ModelStore.State.Installed);
        Assert.Contains("SHA-256", Assert.IsType<ModelStore.State.Failed>(bad).Message);
        Assert.False(File.Exists(Path.Combine(paths.Models, ".bad.bin.part")));

        store.Start(ModelStore.Model.Japanese);
        var missing = await WaitFor(store, ModelStore.Model.Japanese, s => s is ModelStore.State.Failed or ModelStore.State.Installed);
        Assert.Contains("HTTP 404", Assert.IsType<ModelStore.State.Failed>(missing).Message);
        // 自動下載不會重試失敗過的
        store.AutoStart(ModelStore.Model.Japanese);
        Assert.IsType<ModelStore.State.Failed>(store.StateOf(ModelStore.Model.Japanese));

        // 伺服器不支援續傳：留下的一半從頭寫
        File.WriteAllBytes(Path.Combine(paths.Models, ".norange.bin.part"), a[..4000]);
        store.Refresh();
        Assert.IsType<ModelStore.State.Paused>(store.StateOf(ModelStore.Model.LanguageDetection));
        store.Start(ModelStore.Model.LanguageDetection);
        var norange = await WaitFor(store, ModelStore.Model.LanguageDetection, s => s is ModelStore.State.Failed or ModelStore.State.Installed);
        Assert.IsType<ModelStore.State.Installed>(norange);
        Assert.Equal(a, File.ReadAllBytes(Path.Combine(paths.Models, "norange.bin")));
        store.Delete(ModelStore.Model.LanguageDetection);
        Assert.False(File.Exists(Path.Combine(paths.Models, "norange.bin")));
    }

    static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in entries)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(data);
            }
        return memory.ToArray();
    }

    [Fact]
    public async Task ModelArchiveExtractsListedFiles()
    {
        var (a, b) = (Bytes(200_000, 5), Bytes(3_000, 6));
        var zip = Zip(("Release/a.dll", a), ("Release/b.dll", b), ("Release/extra.exe", Bytes(500, 7)));
        var broken = Zip(("Release/a.dll", a));
        Serve(new() { ["/pack.zip"] = new(zip), ["/broken.zip"] = new(broken) });
        ModelStore.ArchiveEntry[] entries = [new("Release/a.dll", "gpu/a.dll", a.Length), new("Release/b.dll", "gpu/b.dll", b.Length)];
        var catalog = OfflineModels(new Dictionary<ModelStore.Model, ModelStore.ModelInfo>
        {
            [ModelStore.Model.GpuCuda] = new("gpu", [new("gpu/pack.zip", server.Url + "/pack.zip", zip.Length, Sha(zip), entries)], Folder: "gpu"),
            [ModelStore.Model.Japanese] = new("broken", [new("broken/pack.zip", server.Url + "/broken.zip", broken.Length, Sha(broken),
                [new("Release/a.dll", "broken/a.dll", a.Length), new("Release/b.dll", "broken/b.dll", b.Length)])], Folder: "broken"),
        });
        var store = new ModelStore(paths.Models, http, catalog);
        store.Start(ModelStore.Model.GpuCuda);
        var state = await WaitFor(store, ModelStore.Model.GpuCuda, s => s is ModelStore.State.Installed or ModelStore.State.Failed);
        Assert.True(state is ModelStore.State.Installed, state.ToString());
        // 只解出列出來的檔案，壓縮檔刪掉
        Assert.Equal(a, File.ReadAllBytes(Path.Combine(paths.Models, "gpu", "a.dll")));
        Assert.Equal(b, File.ReadAllBytes(Path.Combine(paths.Models, "gpu", "b.dll")));
        Assert.Equal(["a.dll", "b.dll"], Directory.GetFiles(Path.Combine(paths.Models, "gpu")).Select(Path.GetFileName).Order().ToArray());
        Assert.True(new ModelStore(paths.Models, http, catalog).IsInstalled(ModelStore.Model.GpuCuda));
        // 少了一個解出來的檔案就不算裝好
        File.Delete(Path.Combine(paths.Models, "gpu", "b.dll"));
        Assert.False(new ModelStore(paths.Models, http, catalog).IsInstalled(ModelStore.Model.GpuCuda));
        store.Start(ModelStore.Model.GpuCuda);
        Assert.IsType<ModelStore.State.Installed>(await WaitFor(store, ModelStore.Model.GpuCuda, s => s is ModelStore.State.Installed or ModelStore.State.Failed));
        // 刪除時整個資料夾刪掉（裡面有拾音另外放的 shim）
        File.WriteAllBytes(Path.Combine(paths.Models, "gpu", "shiyin_whisper.dll"), [1]);
        store.Delete(ModelStore.Model.GpuCuda);
        Assert.False(Directory.Exists(Path.Combine(paths.Models, "gpu")));
        Assert.IsType<ModelStore.State.Missing>(store.StateOf(ModelStore.Model.GpuCuda));

        // 壓縮檔裡少了要的檔案：失敗、說明要重新下載
        store.Start(ModelStore.Model.Japanese);
        var failed = await WaitFor(store, ModelStore.Model.Japanese, s => s is ModelStore.State.Installed or ModelStore.State.Failed);
        Assert.Contains("重新下載", Assert.IsType<ModelStore.State.Failed>(failed).Message);
    }

    [Fact]
    public async Task GpuAccelerationDownloadsOnceAndPreparesPack()
    {
        var a = Bytes(1_000, 8);
        var zip = Zip(("Release/whisper.dll", a));
        Serve(new() { ["/pack.zip"] = new(zip) });
        var catalog = OfflineModels(new Dictionary<ModelStore.Model, ModelStore.ModelInfo>
        {
            [ModelStore.Model.GpuCuda] = new("gpu", [new("gpu/pack.zip", server.Url + "/pack.zip", zip.Length, Sha(zip),
                [new ModelStore.ArchiveEntry("Release/whisper.dll", "gpu/whisper.dll", a.Length)])], Folder: "gpu"),
        });
        var app = Path.Combine(home.Path, "app");
        Directory.CreateDirectory(app);
        File.WriteAllBytes(Path.Combine(app, "shiyin_whisper.dll"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(app, "msvcp140.dll"), [4]);
        var settings = AppSettings.InMemory();
        try
        {
            // 用不上（沒有 NVIDIA 或不是 x64）：不下載、不記成下載過
            var store = new ModelStore(paths.Models, http, catalog);
            new GpuAcceleration(store, settings, GpuAcceleration.Pack.None, app).Start();
            Assert.IsType<ModelStore.State.Missing>(store.StateOf(ModelStore.Model.GpuCuda));
            Assert.False(settings.GpuPackOffered);

            // 用得上：自動下載一次；裝好時 whisper 還沒載入，就改從元件資料夾載入，shim 和 VC++ 執行階段複製過去
            var gpu = new GpuAcceleration(store, settings, GpuAcceleration.Pack.Cuda, app);
            gpu.Start();
            Assert.True(settings.GpuPackOffered);
            Assert.IsType<ModelStore.State.Installed>(await WaitFor(store, ModelStore.Model.GpuCuda, s => s is ModelStore.State.Installed or ModelStore.State.Failed));
            var dir = Path.Combine(paths.Models, "gpu");
            await Eventually(() => Whisper.WhisperEngine.NativeDirectory == dir, 5);
            Assert.Equal(dir, Whisper.WhisperEngine.NativeDirectory);
            Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(dir, "shiyin_whisper.dll")));
            Assert.Equal([4], File.ReadAllBytes(Path.Combine(dir, "msvcp140.dll")));

            // app 更新後 shim 換了：下次啟動時複製新的
            Whisper.WhisperEngine.NativeDirectory = null;
            File.WriteAllBytes(Path.Combine(app, "shiyin_whisper.dll"), [9, 9]);
            new GpuAcceleration(new ModelStore(paths.Models, http, catalog), settings, GpuAcceleration.Pack.Cuda, app).Start();
            Assert.Equal(dir, Whisper.WhisperEngine.NativeDirectory);
            Assert.Equal([9, 9], File.ReadAllBytes(Path.Combine(dir, "shiyin_whisper.dll")));

            // 使用者刪掉之後不再自動下載
            Whisper.WhisperEngine.NativeDirectory = null;
            store.Delete(ModelStore.Model.GpuCuda);
            var after = new ModelStore(paths.Models, http, catalog);
            new GpuAcceleration(after, settings, GpuAcceleration.Pack.Cuda, app).Start();
            Assert.IsType<ModelStore.State.Missing>(after.StateOf(ModelStore.Model.GpuCuda));
            Assert.Null(Whisper.WhisperEngine.NativeDirectory);
        }
        finally { Whisper.WhisperEngine.NativeDirectory = null; }
    }

    [Fact]
    public void GpuPackDependsOnArchitectureAndVendor()
    {
        // R27 R4.6、R4.7：只有 x64；NVIDIA 和 AMD 都有時用 CUDA；都沒有（只有 Intel）不下載
        Assert.Equal(GpuAcceleration.Pack.Cuda, GpuAcceleration.PackFor(x64: true, nvidia: true, amd: false));
        Assert.Equal(GpuAcceleration.Pack.Cuda, GpuAcceleration.PackFor(x64: true, nvidia: true, amd: true));
        Assert.Equal(GpuAcceleration.Pack.Vulkan, GpuAcceleration.PackFor(x64: true, nvidia: false, amd: true));
        Assert.Equal(GpuAcceleration.Pack.None, GpuAcceleration.PackFor(x64: true, nvidia: false, amd: false));
        Assert.Equal(GpuAcceleration.Pack.None, GpuAcceleration.PackFor(x64: false, nvidia: true, amd: true));
        // R4.8：只有 Intel 也用 Vulkan 版，但要先檢查；有 AMD 或 NVIDIA 時照舊
        Assert.Equal(GpuAcceleration.Pack.Vulkan, GpuAcceleration.PackFor(x64: true, nvidia: false, amd: false, intel: true));
        Assert.Equal(GpuAcceleration.Pack.Cuda, GpuAcceleration.PackFor(x64: true, nvidia: true, amd: false, intel: true));
        Assert.Equal(GpuAcceleration.Pack.None, GpuAcceleration.PackFor(x64: false, nvidia: false, amd: false, intel: true));
        Assert.True(GpuAcceleration.NeedsCheck(x64: true, nvidia: false, amd: false, intel: true));
        Assert.False(GpuAcceleration.NeedsCheck(x64: true, nvidia: false, amd: true, intel: true));
        Assert.False(GpuAcceleration.NeedsCheck(x64: true, nvidia: true, amd: false, intel: true));
        Assert.False(GpuAcceleration.NeedsCheck(x64: false, nvidia: false, amd: false, intel: true));
        Assert.False(GpuAcceleration.NeedsCheck(x64: true, nvidia: false, amd: true, intel: false));
    }

    [Fact]
    public void GpuCheckRulesNeedSameTextAndFaster()
    {
        // R4.8、D138：CPU 聽出的字太少（沒人說話）判斷不了；文字差太多、或顯示卡沒有比較快就用 CPU
        var text = "今天討論下週的產品發布，先確認官網的截圖都換好了";
        Assert.Equal(GpuCheckRules.Verdict.Gpu, GpuCheckRules.Decide(text, text, 5, 20));
        Assert.Equal(GpuCheckRules.Verdict.Gpu, GpuCheckRules.Decide("今天討論下週的產品發佈，先確認官網的截圖都換好了", text, 5, 20));
        Assert.Equal(GpuCheckRules.Verdict.Gpu, GpuCheckRules.Decide("今天 討論下週的產品發布，\n先確認官網的截圖都換好了", text, 5, 20));
        Assert.Equal(GpuCheckRules.Verdict.Gpu, GpuCheckRules.Decide(text, text, 16, 20));
        // 只快一點點（不到 CPU 時間的 8 成以內）也用 CPU
        Assert.Equal(GpuCheckRules.Verdict.Cpu, GpuCheckRules.Decide(text, text, 17, 20));
        Assert.Equal(GpuCheckRules.Verdict.Cpu, GpuCheckRules.Decide(text, text, 20, 20));
        Assert.Equal(GpuCheckRules.Verdict.Cpu, GpuCheckRules.Decide(text, text, 25, 20));
        Assert.Equal(GpuCheckRules.Verdict.Cpu, GpuCheckRules.Decide("！！！！！！！！！！！！！！！！！！！！", text, 5, 20));
        Assert.Equal(GpuCheckRules.Verdict.Cpu, GpuCheckRules.Decide("", text, 5, 20));
        Assert.Equal(GpuCheckRules.Verdict.Cpu, GpuCheckRules.Decide("今天討論下週的產品發布今天討論下週的產品發布今天討論下週的產品發布今天討論下週", text, 5, 20));
        Assert.Equal(GpuCheckRules.Verdict.Inconclusive, GpuCheckRules.Decide("謝謝", "謝謝", 5, 20));
        Assert.Equal(GpuCheckRules.Verdict.Inconclusive, GpuCheckRules.Decide("亂七八糟的一長串文字一長串文字", "  ", 5, 20));
        Assert.Equal(1.0, GpuCheckRules.TextSimilarity("a b", "ab"));

        // 最大聲的一段：前 10 個取樣安靜、後面大聲，每 2 個取樣一個起點
        var samples = new float[30];
        for (var i = 14; i < 30; i++) samples[i] = 0.5f;
        Assert.Equal(14, GpuCheckRules.LoudestWindow(samples, 10, 2));
        Assert.Equal(0, GpuCheckRules.LoudestWindow(samples.AsSpan(0, 8), 10, 2));
        Assert.Equal(0, GpuCheckRules.LoudestWindow(new float[30], 10, 2));
    }

    [Fact]
    public async Task IntelPackWaitsForCheckBeforeUsingGpu()
    {
        var a = Bytes(1_000, 8);
        var b = Bytes(500, 9);
        var whisperZip = Zip(("whisper.dll", a));
        var llamaZip = Zip(("llama-server.exe", b));
        Serve(new() { ["/vulkan.zip"] = new(whisperZip), ["/llama.zip"] = new(llamaZip) });
        var catalog = OfflineModels(new Dictionary<ModelStore.Model, ModelStore.ModelInfo>
        {
            [ModelStore.Model.GpuVulkan] = new("vulkan", [new("gpu-vulkan/pack.zip", server.Url + "/vulkan.zip", whisperZip.Length, Sha(whisperZip),
                [new ModelStore.ArchiveEntry("whisper.dll", "gpu-vulkan/whisper.dll", a.Length)])], Folder: "gpu-vulkan"),
            [ModelStore.Model.QwenVulkan] = new("qwen vulkan", [new("qwen-runtime-vulkan/llama.zip", server.Url + "/llama.zip", llamaZip.Length, Sha(llamaZip),
                [new ModelStore.ArchiveEntry("llama-server.exe", "qwen-runtime-vulkan/llama-server.exe", b.Length)])], Folder: "qwen-runtime-vulkan"),
        });
        var app = Path.Combine(home.Path, "app");
        Directory.CreateDirectory(app);
        File.WriteAllBytes(Path.Combine(app, "shiyin_whisper.dll"), [1, 2, 3]);
        var settings = AppSettings.InMemory();
        try
        {
            // 只有 Intel：下載同一份 Vulkan 版；裝好之後從那裡載入，但檢查之前 whisper 用 CPU
            var store = new ModelStore(paths.Models, http, catalog);
            var gpu = new GpuAcceleration(store, settings, GpuAcceleration.Pack.Vulkan, app, checkFirst: true);
            Assert.True(gpu.CheckFirst);
            gpu.Start();
            Assert.True(settings.GpuVulkanOffered);
            Assert.IsType<ModelStore.State.Installed>(await WaitFor(store, ModelStore.Model.GpuVulkan, s => s is ModelStore.State.Installed or ModelStore.State.Failed));
            var dir = Path.Combine(paths.Models, "gpu-vulkan");
            await Eventually(() => Whisper.WhisperEngine.NativeDirectory == dir, 5);
            Assert.Equal(dir, Whisper.WhisperEngine.NativeDirectory);
            Assert.False(Whisper.WhisperEngine.UseGpu);
            Assert.Null(gpu.CheckState);
            Assert.True(gpu.CheckPending);
            Assert.Equal("CPU（Intel 顯示卡還沒檢查）", gpu.WhisperBackend("Vulkan0 (Intel(R) Arc(TM) Graphics)"));
            Assert.Equal("", gpu.WhisperBackend(""));

            // Qwen 的 Vulkan 版只給 AMD：選了 Qwen 也不下載、不用
            settings.Set(AppSettings.TranscriptionEngineKey, "qwen");
            gpu.OfferQwenGpu();
            Assert.False(settings.QwenVulkanOffered);
            Assert.IsType<ModelStore.State.Missing>(store.StateOf(ModelStore.Model.QwenVulkan));
            store.Start(ModelStore.Model.QwenVulkan);
            Assert.IsType<ModelStore.State.Installed>(await WaitFor(store, ModelStore.Model.QwenVulkan, s => s is ModelStore.State.Installed or ModelStore.State.Failed));
            Assert.Equal(GpuAcceleration.QwenGpu.None, gpu.QwenRuntime);
            Assert.Equal(GpuAcceleration.QwenGpu.Vulkan, new GpuAcceleration(new ModelStore(paths.Models, http, catalog), settings, GpuAcceleration.Pack.Vulkan, app).QwenRuntime);

            // 通過：這一場起用顯示卡；下次開啟照樣用
            gpu.BeginCheck();
            Assert.Equal(GpuAcceleration.CheckRunning, gpu.CheckState);
            Assert.False(gpu.CheckPending);
            gpu.FinishCheck(GpuCheckRules.Verdict.Gpu);
            Assert.True(Whisper.WhisperEngine.UseGpu);
            Assert.Equal("Vulkan0 (Intel)", gpu.WhisperBackend("Vulkan0 (Intel)"));
            Whisper.WhisperEngine.NativeDirectory = null;
            var again = new GpuAcceleration(new ModelStore(paths.Models, http, catalog), settings, GpuAcceleration.Pack.Vulkan, app, checkFirst: true);
            again.Start();
            Assert.Equal(dir, Whisper.WhisperEngine.NativeDirectory);
            Assert.True(Whisper.WhisperEngine.UseGpu);
            Assert.False(again.CheckPending);

            // 判斷不了：清回還沒檢查，下一場再試
            again.FinishCheck(GpuCheckRules.Verdict.Inconclusive);
            Assert.Null(again.CheckState);
            Assert.False(Whisper.WhisperEngine.UseGpu);
            Assert.True(again.CheckPending);

            // 檢查到一半當掉：下次開啟當成沒通過，不載入 Vulkan 版（用安裝資料夾的 CPU 版）
            again.BeginCheck();
            Whisper.WhisperEngine.NativeDirectory = null;
            Whisper.WhisperEngine.UseGpu = true;
            var crashed = new GpuAcceleration(new ModelStore(paths.Models, http, catalog), settings, GpuAcceleration.Pack.Vulkan, app, checkFirst: true);
            crashed.Start();
            Assert.Equal(GpuAcceleration.CheckCpu, crashed.CheckState);
            Assert.Null(Whisper.WhisperEngine.NativeDirectory);
            Assert.False(Whisper.WhisperEngine.UseGpu);
            Assert.False(crashed.CheckPending);
            Assert.Equal("CPU（Intel 顯示卡沒通過檢查）", crashed.WhisperBackend("Vulkan0 (Intel)"));

            // 重新下載：重新檢查（等 Installed 的處理做完：最後一步是改從元件資料夾載入）
            store.Delete(ModelStore.Model.GpuVulkan);
            Whisper.WhisperEngine.UseGpu = true;
            store.Start(ModelStore.Model.GpuVulkan);
            Assert.IsType<ModelStore.State.Installed>(await WaitFor(store, ModelStore.Model.GpuVulkan, s => s is ModelStore.State.Installed or ModelStore.State.Failed));
            await Eventually(() => Whisper.WhisperEngine.NativeDirectory == dir, 5);
            Assert.Equal(dir, Whisper.WhisperEngine.NativeDirectory);
            Assert.Null(gpu.CheckState);
            Assert.False(Whisper.WhisperEngine.UseGpu);

            // 啟動時先試載入一次 Vulkan 版：載入得了就清回還沒檢查；載入時丟出例外就改用 CPU；不用檢查時不載入
            var probes = 0;
            gpu.ProbeFirstLoad(() => { Assert.Equal(GpuAcceleration.CheckRunning, gpu.CheckState); probes++; return "Vulkan0 (Intel)"; });
            Assert.Equal(1, probes);
            Assert.Null(gpu.CheckState);
            gpu.ProbeFirstLoad(() => throw new DllNotFoundException());
            Assert.Equal(GpuAcceleration.CheckCpu, gpu.CheckState);
            gpu.ProbeFirstLoad(() => { probes++; return ""; });
            Assert.Equal(1, probes);

            // AMD 不檢查：照舊用顯示卡
            Whisper.WhisperEngine.NativeDirectory = null;
            Whisper.WhisperEngine.UseGpu = true;
            var amd = new GpuAcceleration(new ModelStore(paths.Models, http, catalog), settings, GpuAcceleration.Pack.Vulkan, app);
            amd.Start();
            Assert.False(amd.CheckFirst);
            Assert.False(amd.CheckPending);
            Assert.True(Whisper.WhisperEngine.UseGpu);
            Assert.Equal("Vulkan0 (AMD)", amd.WhisperBackend("Vulkan0 (AMD)"));
        }
        finally
        {
            Whisper.WhisperEngine.NativeDirectory = null;
            Whisper.WhisperEngine.UseGpu = true;
        }
    }

    sealed class FakeGpuCheck : IWhisperGpuCheck
    {
        public bool CheckPending { get; set; } = true;
        public List<string> Calls { get; } = [];
        public void BeginCheck() => Calls.Add("begin");
        public void FinishCheck(GpuCheckRules.Verdict verdict)
        {
            Calls.Add(verdict.ToString());
            CheckPending = false;
        }
    }

    [Fact]
    public void GpuCheckFlowComparesLoudestPartAndReplaysTheStart()
    {
        // 4 分鐘的錄音：前 60 秒安靜，60～90 秒大聲；檢查讀開頭 180 秒、挑最大聲的 30 秒，讀過的接回串流前面
        var rate = 16000;
        var audio = new float[240 * rate];
        for (var i = 0; i < audio.Length; i++) audio[i] = (float)(0.001 * Math.Sin(i * 0.01) + (i >= 60 * rate && i < 90 * rate ? 0.3 * Math.Sin(i * 0.05) : 0));
        var text = "今天討論下週的產品發布，先確認官網的截圖";
        var calls = new List<(bool Gpu, float[] Sample)>();
        var check = new FakeGpuCheck();
        var stream = GpuCheckFlow.Run(new SampleStream(audio), check, "Vulkan0 (Intel)", (sample, useGpu) =>
        {
            calls.Add((useGpu, sample));
            return (text, useGpu ? 4 : 30);
        });
        Assert.Equal(["begin", "Gpu"], check.Calls);
        // CPU 先、顯示卡後，同一段：最大聲的 60～90 秒
        Assert.Equal([false, true], calls.Select(c => c.Gpu));
        Assert.Equal(audio.AsSpan(60 * rate, 30 * rate).ToArray(), calls[0].Sample);
        Assert.Equal(calls[0].Sample, calls[1].Sample);
        // 正式轉錄照樣從頭讀到尾、一個取樣都不少（每次要的量不一樣也一樣）
        var replayed = new List<float>();
        foreach (var need in new[] { 1000, 50 * rate, 200 * rate, int.MaxValue })
        {
            var buffer = new List<float>();
            stream.Fill(buffer, need);
            replayed.AddRange(buffer);
        }
        Assert.True(stream.Finished);
        Assert.Equal(audio, replayed.ToArray());

        // 不用檢查：原本的串流，不比對
        var idle = new FakeGpuCheck { CheckPending = false };
        var source = new SampleStream(audio);
        Assert.Same(source, GpuCheckFlow.Run(source, idle, "Vulkan0 (Intel)", (_, _) => throw new InvalidOperationException()));
        Assert.Empty(idle.Calls);

        // 驅動沒有顯示卡：直接用 CPU，不比對
        var none = new FakeGpuCheck();
        GpuCheckFlow.Run(new SampleStream(audio), none, "", (_, _) => throw new InvalidOperationException());
        Assert.Equal(["Cpu"], none.Calls);

        // 顯示卡那次出錯（whisper 的錯誤，或驅動丟出的其他例外）：沒通過，串流照樣從頭讀完
        foreach (var error in new Exception[] { new WhisperException(WhisperErrorKind.Failed, -3), new System.Runtime.InteropServices.SEHException() })
        {
            var failed = new FakeGpuCheck();
            var rest = GpuCheckFlow.Run(new SampleStream(audio), failed, "Vulkan0 (Intel)", (_, useGpu) => useGpu ? throw error : (text, 30));
            Assert.Equal(["begin", "Cpu"], failed.Calls);
            var all = new List<float>();
            rest.Fill(all, int.MaxValue);
            Assert.Equal(audio, all.ToArray());
        }

        // CPU 那次出錯（例如模型壞了）：不是顯示卡的問題，清回還沒檢查、照原樣丟出，也不跑顯示卡
        var cpuFailed = new FakeGpuCheck();
        var gpuRuns = 0;
        Assert.Throws<WhisperException>(() => GpuCheckFlow.Run(new SampleStream(audio), cpuFailed, "Vulkan0 (Intel)",
            (_, useGpu) => { if (useGpu) gpuRuns++; throw new WhisperException(WhisperErrorKind.LoadFailed); }));
        Assert.Equal(["begin", "Inconclusive"], cpuFailed.Calls);
        Assert.Equal(0, gpuRuns);

        // 取消（不管在哪一邊）：清回還沒檢查、照樣取消
        foreach (var gpuSide in new[] { false, true })
        {
            var cancelled = new FakeGpuCheck();
            Assert.Throws<WhisperException>(() => GpuCheckFlow.Run(new SampleStream(audio), cancelled, "Vulkan0 (Intel)",
                (_, useGpu) => useGpu == gpuSide ? throw new WhisperException(WhisperErrorKind.Cancelled) : (text, 30)));
            Assert.Equal(["begin", "Inconclusive"], cancelled.Calls);
        }

        // 很短的錄音（不到 30 秒）：整段拿去比；判斷不了時清回還沒檢查
        var shortAudio = audio.AsSpan(60 * rate, 12 * rate).ToArray();
        float[]? shortCompared = null;
        var unsure = new FakeGpuCheck();
        GpuCheckFlow.Run(new SampleStream(shortAudio), unsure, "Vulkan0 (Intel)", (s, useGpu) => { shortCompared = s; return ("", useGpu ? 1 : 2); });
        Assert.Equal(shortAudio, shortCompared);
        Assert.Equal(["begin", "Inconclusive"], unsure.Calls);

        // 分聲道轉錄（已經解碼好的整段）：一樣挑最大聲的 30 秒
        var split = new FakeGpuCheck();
        float[]? splitSample = null;
        GpuCheckFlow.Run(audio, split, "Vulkan0 (Intel)", (s, useGpu) => { splitSample = s; return (text, useGpu ? 4 : 30); });
        Assert.Equal(["begin", "Gpu"], split.Calls);
        Assert.Equal(audio.AsSpan(60 * rate, 30 * rate).ToArray(), splitSample);
    }

    [Fact]
    public async Task VulkanPackDownloadsOnceAndQwenUsesVulkanServer()
    {
        var a = Bytes(1_000, 8);
        var b = Bytes(500, 9);
        var whisperZip = Zip(("whisper.dll", a));
        var llamaZip = Zip(("llama-server.exe", b));
        Serve(new() { ["/vulkan.zip"] = new(whisperZip), ["/llama.zip"] = new(llamaZip) });
        var catalog = OfflineModels(new Dictionary<ModelStore.Model, ModelStore.ModelInfo>
        {
            [ModelStore.Model.GpuVulkan] = new("vulkan", [new("gpu-vulkan/pack.zip", server.Url + "/vulkan.zip", whisperZip.Length, Sha(whisperZip),
                [new ModelStore.ArchiveEntry("whisper.dll", "gpu-vulkan/whisper.dll", a.Length)])], Folder: "gpu-vulkan"),
            [ModelStore.Model.QwenVulkan] = new("qwen vulkan", [new("qwen-runtime-vulkan/llama.zip", server.Url + "/llama.zip", llamaZip.Length, Sha(llamaZip),
                [new ModelStore.ArchiveEntry("llama-server.exe", "qwen-runtime-vulkan/llama-server.exe", b.Length)])], Folder: "qwen-runtime-vulkan"),
        });
        var app = Path.Combine(home.Path, "app");
        Directory.CreateDirectory(app);
        File.WriteAllBytes(Path.Combine(app, "shiyin_whisper.dll"), [1, 2, 3]);
        var settings = AppSettings.InMemory();
        try
        {
            // 有 AMD、沒有 NVIDIA：下載 Vulkan 版（只自動一次），CUDA 版不碰；沒選 Qwen 時不下載 Qwen 的 Vulkan 版
            var store = new ModelStore(paths.Models, http, catalog);
            var gpu = new GpuAcceleration(store, settings, GpuAcceleration.Pack.Vulkan, app);
            gpu.Start();
            Assert.True(settings.GpuVulkanOffered);
            Assert.False(settings.GpuPackOffered);
            Assert.IsType<ModelStore.State.Installed>(await WaitFor(store, ModelStore.Model.GpuVulkan, s => s is ModelStore.State.Installed or ModelStore.State.Failed));
            var dir = Path.Combine(paths.Models, "gpu-vulkan");
            await Eventually(() => Whisper.WhisperEngine.NativeDirectory == dir, 5);
            Assert.Equal(dir, Whisper.WhisperEngine.NativeDirectory);
            Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(dir, "shiyin_whisper.dll")));
            Assert.IsType<ModelStore.State.Missing>(store.StateOf(ModelStore.Model.GpuCuda));
            Assert.IsType<ModelStore.State.Missing>(store.StateOf(ModelStore.Model.QwenVulkan));
            Assert.False(settings.QwenVulkanOffered);

            // 選了 Qwen：自動下載一次 llama.cpp 的 Vulkan 版（不用 whisper 的 CUDA 元件）；裝好之後 llama-server 用 Vulkan 版、-ngl 999、不用另外的執行階段
            Assert.Equal(GpuAcceleration.QwenGpu.None, gpu.QwenRuntime);
            settings.Set(AppSettings.TranscriptionEngineKey, "qwen");
            gpu.OfferQwenGpu();
            Assert.True(settings.QwenVulkanOffered);
            Assert.IsType<ModelStore.State.Installed>(await WaitFor(store, ModelStore.Model.QwenVulkan, s => s is ModelStore.State.Installed or ModelStore.State.Failed));
            Assert.Equal(GpuAcceleration.QwenGpu.Vulkan, gpu.QwenRuntime);
            var options = new SpeechEngines(store, () => gpu.QwenRuntime).QwenOptions();
            Assert.Equal(store.PathIn(ModelStore.QwenVulkanServerPath), options.Executable);
            Assert.True(options.Gpu);
            Assert.Null(options.ExtraPath);

            // 刪掉之後不再自動下載；換成 NVIDIA 的電腦（或 x64 以外）不用 Vulkan 版的 Qwen
            store.Delete(ModelStore.Model.QwenVulkan);
            gpu.OfferQwenGpu();
            Assert.IsType<ModelStore.State.Missing>(store.StateOf(ModelStore.Model.QwenVulkan));
            Assert.Equal(GpuAcceleration.QwenGpu.None, new GpuAcceleration(store, settings, GpuAcceleration.Pack.Cuda, app).QwenRuntime);
            Assert.Equal(store.PathIn(ModelStore.QwenServerPath), new SpeechEngines(store).QwenOptions().Executable);
        }
        finally { Whisper.WhisperEngine.NativeDirectory = null; }
    }

    /// <summary>
    /// 外面分好的說話者段落（雲端的 Nemotron-3，design-windows §9）：照第一次出現的順序編號、說話秒數照段落加（重疊的各算各的），
    /// 只有算聲紋的那幾段（每人最長的、1 秒以上、加到 60 秒）切成約 3 秒的小段、一次 embed；分不準的提醒沒有
    /// </summary>
    [Fact]
    public void DiarizerTakesTurnsFromOutside()
    {
        var calls = new List<IReadOnlyList<(double Start, double End)>>();
        IReadOnlyList<float[]?> Embed(IReadOnlyList<(double Start, double End)> spans)
        {
            calls.Add(spans);
            // 0.5 秒以下的不算（同 SpeakerEmbedder）；聲紋照時間給，看得出平均了哪幾段
            return [.. spans.Select(s => s.End - s.Start < 0.5 ? null : new float[] { (float)s.Start, 1 })];
        }
        var output = Diarizer.FromTurns([(10, 12, 7), (0, 5, 3), (4, 9, 7), (20, 80, 3), (30, 31, 9), (40, 40.3, 7), (50, 50, 5)], Embed);
        Assert.Equal([(1, 0.0, 5.0), (2, 4.0, 9.0), (2, 10.0, 12.0), (1, 20.0, 80.0), (3, 30.0, 31.0), (2, 40.0, 40.3)],
                     output.Turns.Select(t => (t.Speaker, t.Start, t.End)));
        Assert.Equal(65.0, output.SpeechSeconds[1], 6);
        Assert.Equal(7.3, output.SpeechSeconds[2], 6);
        Assert.Equal(1.0, output.SpeechSeconds[3], 6);
        // 一次 embed：說話者 1 只用最長的 60 秒那段（20 小段），2 用 5 秒（2 小段）和 2 秒（1 小段），3 用 1 秒那段；不到 1 秒的不用
        var spans = Assert.Single(calls);
        Assert.Equal(24, spans.Count);
        Assert.Equal((20.0, 23.0), spans[0]);
        Assert.Contains((4.0, 6.5), spans);
        Assert.DoesNotContain(spans, s => s.Start >= 40 && s.Start < 41);
        Assert.Equal([1, 2, 3], output.Voiceprints.Keys.Order());
        Assert.Null(output.Quality);
        Assert.Empty(output.Chunks);
        // 沒有段落：不 embed
        calls.Clear();
        var empty = Diarizer.FromTurns([], Embed);
        Assert.Empty(empty.Turns);
        Assert.Empty(calls);
    }

    [Fact]
    public void VulkanPacksUnpackTheRightFiles()
    {
        // Qwen 的 Vulkan 版：ggml-vulkan 加上跟 CPU 版一樣的檔案；whisper 的 Vulkan 版：跟 CUDA 版同一組 whisper、ggml，ggml-cuda 換成 ggml-vulkan
        var qwen = Assert.Single(ModelStore.QwenVulkan.Files);
        Assert.Equal("qwen-runtime-vulkan", ModelStore.QwenVulkan.Folder);
        var names = qwen.Extract!.Select(e => e.Entry).ToHashSet();
        Assert.Contains("ggml-vulkan.dll", names);
        Assert.Contains("llama-server.exe", names);
        Assert.All(qwen.Extract!, e => Assert.StartsWith("qwen-runtime-vulkan/", e.Path));
        var cpu = ModelStore.Qwen.Files[2].Extract!.Select(e => e.Entry).ToHashSet();
        if (!cpu.Contains("ggml-cpu.dll")) Assert.Superset(cpu, names);   // x64 的 CPU 版（ARM64 的 CPU 版檔案不同）
        var whisper = Assert.Single(ModelStore.GpuVulkan.Files);
        Assert.Equal("gpu-vulkan", ModelStore.GpuVulkan.Folder);
        var files = whisper.Extract!.Select(e => e.Entry).ToList();
        Assert.Contains("ggml-vulkan.dll", files);
        Assert.Contains("whisper.dll", files);
        Assert.DoesNotContain("ggml-cuda.dll", files);
        Assert.DoesNotContain("shiyin_whisper.dll", files);   // shim 用安裝資料夾的（同 CUDA）
    }

    // MARK: 匯入、封包

    [Fact]
    public void ImportCopiesAndQueues()
    {
        var settings = AppSettings.InMemory();
        var source = Path.Combine(home.Path, "週會 2026-08-27.wav");
        WriteWav(source, 1, 2);
        var project = db.CreateFolder("專案");
        var meeting = Importer.ImportFile(source, new ImportOptions { Title = "  週會  ", FolderId = project, Language = MeetingLanguage.En, MinSpeakers = 3 },
            db, paths, settings);
        Assert.Equal("週會", meeting.Title);
        Assert.Equal(project, meeting.FolderId);
        Assert.True(meeting.TitleLocked);
        Assert.Equal("2026-08-27", meeting.MeetingDate);
        Assert.Equal("en", meeting.Language);
        Assert.Equal(3, meeting.MinSpeakers);
        Assert.Equal($"{meeting.Id}.wav", meeting.AudioFile);
        Assert.True(paths.HasAudio(meeting));
        Assert.True(File.Exists(source));
        Assert.Equal(JobKind.Transcribe, db.LatestJob(meeting.Id!.Value)!.Kind);

        // 搬不過去時刪掉剛建立的會議
        var before = db.MeetingRows().Count;
        Assert.Throws<ImportException>(() => Importer.ImportFile(Path.Combine(home.Path, "nothing.wav"), new ImportOptions(), db, paths, settings, move: true));
        Assert.Equal(before, db.MeetingRows().Count);

        // 搬過去了、排轉錄時寫不進資料庫：錄音搬回原處，會議刪掉
        db.Write(d => d.Execute("CREATE TRIGGER full BEFORE INSERT ON jobs BEGIN SELECT RAISE(ABORT, 'full'); END"));
        var audio = Directory.GetFiles(paths.Audio).Length;
        Assert.Throws<ImportException>(() => Importer.ImportFile(source, new ImportOptions(), db, paths, settings, move: true));
        Assert.Equal((before, audio, true), (db.MeetingRows().Count, Directory.GetFiles(paths.Audio).Length, File.Exists(source)));
    }

    [Fact]
    public void ImportTranscriptFile()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var file = Path.Combine(home.Path, "0827.srt");
        File.WriteAllText(file, "1\n00:00:01,000 --> 00:00:03,500\n大家好\n\n2\n00:00:04,000 --> 00:00:06,000\n開始吧\n");
        var meeting = Importer.ImportTranscript(file, null, db, settings);
        var segments = db.Segments(meeting.Id!.Value);
        Assert.Equal(["大家好", "開始吧"], segments.Select(s => s.Text));
        Assert.Equal(6, meeting.DurationSeconds);
        Assert.Null(db.LatestJob(meeting.Id!.Value));
        File.WriteAllText(file, "\n\n");
        Assert.Throws<ImportException>(() => Importer.ImportTranscript(file, null, db, settings));
    }

    Meeting SampleMeeting(bool audio = true)
    {
        var meeting = db.InsertMeeting(new Meeting
        {
            Title = "預算會議", TitleLocked = true, MeetingDate = "2026-10-01", Participants = "小明、小華", SourceFilename = "a.wav",
            FolderId = db.CreateFolder("財務"), Language = "zh", UserNotes = "記得帶發票", Channels = "both",
        }, audio ? "wav" : null);
        var id = meeting.Id!.Value;
        if (audio) WriteWav(paths.AudioPath(meeting), 2, 1);
        db.SaveTranscript(id, [
            new Segment { MeetingId = id, Seq = 0, Start = 0, End = 2.5, Text = "第一句", Speaker = 1 },
            new Segment { MeetingId = id, Seq = 1, Start = 2.5, End = 4, Text = "第二句", Speaker = 2, LowConfidence = true },
        ], 4, 2);
        db.RenameSpeaker(id, 1, "小明");
        db.AddBookmark(id, 1.5, "重點");
        db.SaveNotes(id, MeetingNotes.Decode("""{"title":"預算","summary":[{"text":"要省錢","time":"00:01"}],"decisions":[],"actionItems":[],"openQuestions":[],"topics":[],"custom":[],"reviewItems":[]}""")!,
            "claude", "重新整理", NotesSource.Generated);
        return db.Meeting(id)!;
    }

    ExportBundle Bundle(Meeting m) => new(m, db.Segments(m.Id!.Value), db.Speakers(m.Id!.Value).ToDictionary(s => s.Idx, s => s.Name),
        db.Bookmarks(m.Id!.Value), m.DecodedNotes) { FolderName = db.FolderName(m.FolderId) };

    /// <summary>封包的進度（R120）：一路往前、最後是 1；中途取消時丟 OperationCanceledException、不留下檔案</summary>
    [Fact]
    public void PackageProgressAndCancel()
    {
        var original = SampleMeeting();
        WriteWav(paths.AudioPath(original), 2, 60);   // 約 3.8 MB：錄音分好幾段放進 zip
        var file = Path.Combine(home.Path, "進度.shiyin");
        var values = new List<double>();
        MeetingPackage.Export(Bundle(original), file, paths, "3.6.0", new Reporter(values.Add));
        Assert.True(values.Count >= 4);
        Assert.True(values.Zip(values.Skip(1)).All(p => p.Second >= p.First));
        Assert.Equal(1, values[^1]);
        Assert.True(File.Exists(file));

        var cancelled = Path.Combine(home.Path, "取消.shiyin");
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            MeetingPackage.Export(Bundle(original), cancelled, paths, "3.6.0", new Reporter(v => { if (v > 0.3) cancel.Cancel(); }), cancel.Token));
        Assert.False(File.Exists(cancelled));
        Assert.False(File.Exists(cancelled + ".tmp"));
    }

    sealed class Reporter(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    /// <summary>
    /// 錄音的修改時間在 1980～2107 年以外（R120 起錄音自己一段一段放進 zip）：照 .NET 的 CreateEntryFromFile 記成 1980-01-01，
    /// 不丟例外（丟了的話匯出對話框接不到，匯出就無聲無息地不見了）
    /// </summary>
    [Fact]
    public void PackageClampsOddAudioTimestamp()
    {
        var original = SampleMeeting();
        foreach (var year in new[] { 1975, 2110 })
        {
            File.SetLastWriteTime(paths.AudioPath(original), new DateTime(year, 6, 1, 12, 0, 0));
            var file = Path.Combine(home.Path, $"{year}.shiyin");
            MeetingPackage.Export(Bundle(original), file, paths, "5.3.0");
            using var zip = ZipFile.OpenRead(file);
            Assert.Equal(new DateTime(1980, 1, 1), zip.GetEntry("audio.wav")!.LastWriteTime.DateTime);
        }
        // 範圍內的照原本的時間（zip 只記到 2 秒）
        File.SetLastWriteTime(paths.AudioPath(original), new DateTime(2026, 11, 27, 9, 30, 10));
        var normal = Path.Combine(home.Path, "2026.shiyin");
        MeetingPackage.Export(Bundle(original), normal, paths, "5.3.0");
        using (var zip = ZipFile.OpenRead(normal))
            Assert.Equal(new DateTime(2026, 11, 27, 9, 30, 10), zip.GetEntry("audio.wav")!.LastWriteTime.DateTime);
    }

    /// <summary>
    /// 側欄下方匯出那一條的規則（R120、design-windows §11.53）：同時只有一個；上一次晚到的進度、結束不動這一次；
    /// 只往前、變了 1% 以上或過了 0.2 秒才更新；按了取消換成「正在取消…」、之後的進度不算
    /// </summary>
    [Fact]
    public void ExportProgressRules()
    {
        var time = new DateTime(2026, 11, 27, 9, 0, 0, DateTimeKind.Utc);
        var exports = new ExportProgress(() => time);
        using var firstCancel = new CancellationTokenSource();
        var first = exports.TryStart("週會.m4a", firstCancel)!;
        Assert.Equal("正在匯出 週會.m4a…", ExportProgress.Status(first));
        // 第二個匯出：擋下來，目前的不變
        using var otherCancel = new CancellationTokenSource();
        Assert.Null(exports.TryStart("另一場.wav", otherCancel));
        Assert.Same(first, exports.Current);

        Assert.True(exports.Report(first.Id, 0.452));
        Assert.Equal("正在匯出 週會.m4a… 45%", ExportProgress.Status(first));
        Assert.False(exports.Report(first.Id, 0.455));   // 不到 1%、不到 0.2 秒
        Assert.False(exports.Report(first.Id, 0.3));     // 往回的不算
        Assert.Equal(0.452, first.Value);
        time = time.AddSeconds(0.3);
        Assert.True(exports.Report(first.Id, 0.455));    // 過了 0.2 秒
        Assert.True(exports.Report(first.Id, 1.5));
        Assert.Equal(1.0, first.Value);

        // 取消：只取消一次，字換成「正在取消…」，之後的進度不算；還沒停下來前不能開始下一個
        Assert.True(exports.Cancel(first.Id));
        Assert.True(firstCancel.IsCancellationRequested);
        Assert.False(exports.Cancel(first.Id));
        Assert.Equal("正在取消…", ExportProgress.Status(first));
        Assert.False(exports.Report(first.Id, 1));
        Assert.Null(exports.TryStart("另一場.wav", otherCancel));
        Assert.True(exports.End(first.Id));
        Assert.Null(exports.Current);

        // 下一次：編號不同，上一次晚到的進度、結束都不算
        using var secondCancel = new CancellationTokenSource();
        var second = exports.TryStart("另一場.wav", secondCancel)!;
        Assert.NotEqual(first.Id, second.Id);
        Assert.False(exports.Report(first.Id, 0.9));
        Assert.Null(second.Value);
        Assert.False(exports.Cancel(first.Id));
        Assert.False(secondCancel.IsCancellationRequested);
        Assert.False(exports.End(first.Id));
        Assert.Same(second, exports.Current);
        Assert.True(exports.Report(second.Id, 0.05));
        Assert.Equal("正在匯出 另一場.wav… 5%", ExportProgress.Status(second));
        Assert.True(exports.End(second.Id));
    }

    [Fact]
    public void PackageRoundTrip()
    {
        var original = SampleMeeting();
        var file = Path.Combine(home.Path, "會議.shiyin");
        MeetingPackage.Export(Bundle(original), file, paths, "3.6.0");
        using (var zip = ZipFile.OpenRead(file))
            Assert.Equal(["audio.wav", "manifest.json", "meeting.json", "transcript.json"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        // 封包寫的是資料夾的名字（R118.4）；匯入時用名字找（已經有就是同一個），沒有就建
        using (var zip = ZipFile.OpenRead(file))
        using (var reader = new StreamReader(zip.GetEntry("meeting.json")!.Open()))
            Assert.Equal("財務", IO.PackageJson.ReadMeeting(reader.ReadToEnd())!.Folder);
        var other = db.CreateFolder("別的資料夾");
        var imported = MeetingPackage.Import(file, db, paths, other);
        Assert.NotEqual(original.Id, imported.Id);
        Assert.Equal(("預算會議", true, "2026-10-01", "小明、小華", original.FolderId, "package", "both", "記得帶發票", "claude"),
            (imported.Title, imported.TitleLocked, imported.MeetingDate, imported.Participants, imported.FolderId, imported.Source, imported.Channels,
             imported.UserNotes, imported.NotesBy));
        using (var fresh = new AppDatabase(Path.Combine(home.Path, "fresh.sqlite")))
        {
            var elsewhere = MeetingPackage.Import(file, fresh, paths);
            Assert.Equal(["財務"], fresh.Folders().Select(f => f.Name));
            Assert.Equal("財務", fresh.FolderName(elsewhere.FolderId));
        }
        Assert.Equal(File.ReadAllBytes(paths.AudioPath(original)), File.ReadAllBytes(paths.AudioPath(imported)));
        var segments = db.Segments(imported.Id!.Value);
        Assert.Equal([("第一句", 1, false), ("第二句", 2, true)], segments.Select(s => (s.Text, s.Speaker ?? 0, s.LowConfidence)));
        Assert.Equal("小明", db.Speakers(imported.Id!.Value).Single(s => s.Idx == 1).Name);
        Assert.Equal([(1.5, "重點")], db.Bookmarks(imported.Id!.Value).Select(b => (b.Time, b.Label)));
        Assert.Equal("要省錢", imported.DecodedNotes!.Summary[0].Text);
    }

    static void WriteZip(string file, Dictionary<string, string> entries)
    {
        File.Delete(file);
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
        {
            using var s = zip.CreateEntry(name).Open();
            s.Write(Encoding.UTF8.GetBytes(text));
        }
    }

    [Fact]
    public void PackageRejectsBadInput()
    {
        var file = Path.Combine(home.Path, "bad.shiyin");
        const string meeting = """{"title":"t","titleLocked":false,"meetingDate":"2026-01-01","participants":"","sourceFilename":"x","templateId":"general","userNotes":"","channels":"mic","speakers":[],"bookmarks":[]}""";
        var before = db.MeetingRows().Count;
        void Rejects(Dictionary<string, string> entries, string message)
        {
            WriteZip(file, entries);
            var e = Assert.Throws<MeetingPackage.PackageException>(() => MeetingPackage.Import(file, db, paths));
            Assert.Contains(message, e.Message);
        }
        Rejects(new() { ["meeting.json"] = meeting }, "manifest.json");
        Rejects(new() { ["manifest.json"] = """{"format":2,"app":"9","exportedAt":"x"}""", ["meeting.json"] = meeting }, "格式 2");
        Rejects(new() { ["manifest.json"] = """{"format":1,"app":"9","exportedAt":"x"}""" }, "meeting.json");
        Rejects(new() { ["manifest.json"] = """{"format":1,"app":"9","exportedAt":"x"}""", ["meeting.json"] = meeting, ["transcript.json"] = "[{" }, "transcript.json");
        // 錄音的檔名不能是路徑；子資料夾裡的同名檔案不算
        Rejects(new() { ["manifest.json"] = """{"format":1,"app":"9","exportedAt":"x","audio":"../../evil.wav"}""", ["meeting.json"] = meeting, ["../../evil.wav"] = "x" }, "錄音檔");
        Rejects(new() { ["manifest.json"] = """{"format":1,"app":"9","exportedAt":"x","audio":"audio.wav"}""", ["meeting.json"] = meeting, ["sub/audio.wav"] = "x" }, "錄音檔");
        Assert.Equal(before, db.MeetingRows().Count);
        // 只有逐字稿的舊封包（沒有 language、folder）
        WriteZip(file, new() { ["manifest.json"] = """{"format":1,"app":"3.0.0","exportedAt":"x"}""", ["meeting.json"] = meeting });
        var current = db.CreateFolder("目前的資料夾");
        var imported = MeetingPackage.Import(file, db, paths, current);
        Assert.Equal(("zh", (long?)current, ""), (imported.Language, imported.FolderId, imported.AudioFile));
    }

    // MARK: 轉錄流程

    sealed class FakeEngines : ISpeechEngines
    {
        public List<TranscribedSegment> Qwen(float[] samples, IReadOnlyList<(int Start, int End)> chunks, MeetingLanguage language,
                                             IReadOnlyList<string> glossary, bool retry, bool guard, WhisperControl control) => throw new NotSupportedException();
        public List<TranscribedSegment> Segments { get; set; } = [new(0, 3, "大家好", false), new(3, 6, "今天討論預算", false), new(6, 9, "好的", true)];
        public Func<float[], List<TranscribedSegment>>? PerChannel { get; set; }
        /// <summary>whisper 失敗（例如顯示卡放不下模型）</summary>
        public WhisperException? WhisperFailure { get; set; }
        public List<SpeakerRules.Turn> Turns { get; set; } = [new(1, 0, 6), new(2, 6, 9)];
        public int? LastMinSpeakers { get; private set; }
        public bool FailDiarize { get; set; }
        /// <summary>辨識說話者時叫一次（轉錄的最後一段）</summary>
        public Action? Diarizing { get; set; }
        /// <summary>短句再確認用的每句聲紋（null：都算不出來，說話者不變）</summary>
        public Func<double, double, float[]?>? Embedding { get; set; }
        public List<(double Start, double End)> Embedded { get; } = [];
        public List<string> Calls { get; } = [];
        /// <summary>每次 whisper 拿到的 WhisperControl.GpuDevice（M§36.6）</summary>
        public List<int?> Devices { get; } = [];

        public (List<TranscribedSegment> Segments, List<int> Seams, int SampleCount) WhisperFile(IAudioStream audio, double chunkSeconds, string model,
            string prompt, string language, WhisperControl control)
        {
            Calls.Add($"whisper-file {language} {prompt}");
            Devices.Add(control.GpuDevice);
            if (WhisperFailure is { } failure) throw failure;
            var buffer = new List<float>();
            audio.Fill(buffer, int.MaxValue);
            control.OnProgress(1);
            return (Segments, [], buffer.Count);
        }

        public List<TranscribedSegment> WhisperSamples(float[] samples, IReadOnlyList<(int Start, int End)> chunks, string model, string prompt,
            string language, WhisperControl control)
        {
            Calls.Add("whisper-samples");
            Devices.Add(control.GpuDevice);
            var result = PerChannel?.Invoke(samples) ?? Segments;
            if (result.Count == 0) throw new WhisperException(WhisperErrorKind.Empty);
            return result;
        }

        public List<TranscribedSegment> Fast(IAudioStream audio, MeetingLanguage language, Action<double> progress, CancellationToken cancel)
        {
            Calls.Add($"fast {language.Code()}");
            var buffer = new List<float>();
            audio.Fill(buffer, int.MaxValue);
            return Segments;
        }

        public Diarizer.Output Diarize(float[] samples, int? minSpeakers, Action<double> progress, CancellationToken cancel)
        {
            Calls.Add($"diarize {samples.Length}");
            Diarizing?.Invoke();
            LastMinSpeakers = minSpeakers;
            if (FailDiarize) throw new InvalidOperationException("boom");
            var speakers = Turns.Select(t => t.Speaker).Distinct().ToList();
            return new Diarizer.Output(Turns, speakers.ToDictionary(s => s, s => new float[] { s, 1, 0 }),
                speakers.ToDictionary(s => s, s => Turns.Where(t => t.Speaker == s).Sum(t => t.End - t.Start)), null, []);
        }

        public List<float[]?> Embed(float[] samples, IReadOnlyList<(double Start, double End)> spans, CancellationToken cancel)
        {
            Embedded.AddRange(spans);
            return spans.Select(s => Embedding?.Invoke(s.Start, s.End)).ToList();
        }
    }

    /// <summary>
    /// 正式轉錄前整場確認語言（M§138.3）：平均分 5 段、每段從開頭取第一個湊滿的片段（最多看 60 秒）交給偵測，3 段以上才判斷、回傳平均；
    /// 安靜的段湊不到
    /// </summary>
    [Fact]
    public void LanguageCheckAveragesFiveParts()
    {
        const int rate = 16000;
        // 每 0.1 秒一格，4 格裡 3 格大聲、1 格很小聲（背景噪音的估計降得下來，大聲的才算說話）
        float[] Speech(int seconds)
        {
            var random = new Random(7);
            var samples = new float[seconds * rate];
            for (var i = 0; i < samples.Length; i++) samples[i] = (float)(random.NextDouble() - 0.5) * (i / (rate / 10) % 4 == 3 ? 0.002f : 0.6f);
            return samples;
        }
        var calls = 0;
        Dictionary<MeetingLanguage, double> Detect(float[] window)
        {
            calls++;
            Assert.True(window.Length >= 10 * rate);
            return calls % 2 == 1 ? new() { [MeetingLanguage.En] = 0.9, [MeetingLanguage.Zh] = 0.1 } : new() { [MeetingLanguage.En] = 0.7, [MeetingLanguage.Zh] = 0.3 };
        }
        // 100 秒：每段 20 秒，最後 20 秒沒有聲音 → 4 段
        var audio = Speech(100);
        Array.Clear(audio, 80 * rate, 20 * rate);
        var result = LanguageCheck.WholeFile(new SampleStream(audio), Detect)!;
        Assert.Equal(4, calls);
        Assert.Equal(0.8, result[MeetingLanguage.En], 6);
        Assert.Equal(0.2, result[MeetingLanguage.Zh], 6);
        // 只有前 2 段有聲音：不判斷
        calls = 0;
        var quiet = Speech(100);
        Array.Clear(quiet, 40 * rate, 60 * rate);
        Assert.Null(LanguageCheck.WholeFile(new SampleStream(quiet), Detect));
        Assert.Equal(0, calls);
        // 一段 2 分鐘：前 3 段的說話在那一段 70 秒之後（超過 60 秒不看），只湊到後 2 段 → 不判斷
        calls = 0;
        var late = new float[600 * rate];
        for (var part = 0; part < 5; part++) Array.Copy(Speech(30), 0, late, (part * 120 + (part < 3 ? 70 : 0)) * rate, 30 * rate);
        Assert.Null(LanguageCheck.WholeFile(new SampleStream(late), Detect));
        Assert.Equal(0, calls);
    }

    /// <summary>large-v3-turbo（日文、韓文）先辨識說話者、切短段再轉（M§138.5、D269）；中文照舊從檔案依序讀</summary>
    [Fact]
    public void PipelineTurboTranscribesByTurns()
    {
        var audio = Path.Combine(home.Path, "a.wav");
        WriteWav(audio, 1, 9);
        var model = Path.Combine(home.Path, "model.bin");
        File.WriteAllText(model, "x");
        var engines = new FakeEngines();
        var options = new TranscriptionOptions { Language = MeetingLanguage.Ja };
        Assert.True(options.WhisperByTurns);
        Assert.False((options with { Language = MeetingLanguage.Zh }).WhisperByTurns);
        Assert.False((options with { Model = "other.bin" }).WhisperByTurns);
        Assert.True((options with { Model = "other.bin", WhisperTurns = true }).WhisperByTurns);
        var result = new TranscriptionPipeline(options, new WavDecoder(), engines, model).Run(audio, default)!;
        Assert.Equal(["diarize 144000", "whisper-samples"], engines.Calls.Take(2));
        Assert.Equal(9, result.Duration, 3);
        Assert.Equal("japanese", options.TranscribedWith);
    }

    [Fact]
    public void PipelineTranscribesAndAssignsSpeakers()
    {
        var audio = Path.Combine(home.Path, "a.wav");
        WriteWav(audio, 1, 9);
        var model = Path.Combine(home.Path, "model.bin");
        File.WriteAllText(model, "x");
        var engines = new FakeEngines();
        var stages = new List<string>();
        var options = new TranscriptionOptions { Glossary = ["拾音"], MinSpeakers = 2, AudioSource = "mic" };
        var result = new TranscriptionPipeline(options, new WavDecoder(), engines, model) { Stage = stages.Add }.Run(audio, default)!;
        Assert.Equal([1, 1, 2], result.Speakers);
        Assert.Equal(9, result.Duration, 3);
        Assert.Equal("mic", result.Voices[1].Source);
        Assert.Equal(2, engines.LastMinSpeakers);
        Assert.StartsWith("whisper-file zh ", engines.Calls[0]);
        Assert.Contains("拾音", engines.Calls[0]);
        Assert.Contains("辨識說話者", stages);
        Assert.Equal("breeze", options.TranscribedWith);

        // 說話者辨識失敗不影響逐字稿
        engines.FailDiarize = true;
        result = new TranscriptionPipeline(options, new WavDecoder(), engines, model).Run(audio, default)!;
        Assert.Equal([null, null, null], result.Speakers);
        // 模型檔不在
        Assert.Throws<WhisperException>(() => new TranscriptionPipeline(options, new WavDecoder(), engines, model + "x").Run(audio, default));
        // 快速辨識不用模型檔；取消（ShouldContinue 回 false）回傳 null
        var fast = options with { Engine = TranscriptionOptions.EngineKind.Fast, Language = MeetingLanguage.Ja };
        Assert.Equal("system", fast.TranscribedWith);
        engines.FailDiarize = false;
        Assert.Equal([1, 1, 2], new TranscriptionPipeline(fast, new WavDecoder(), engines, "").Run(audio, default)!.Speakers);
        Assert.Contains("fast ja", engines.Calls);
        Assert.Null(new TranscriptionPipeline(fast, new WavDecoder(), engines, "") { ShouldContinue = () => false }.Run(audio, default));

        // 短句再確認（R34）：第二句的聲音比較像說話者 2（假的聲紋 1 是 [1,1,0]、2 是 [2,1,0]）；算聲紋失敗照原本的結果
        engines.Embedding = (start, _) => start == 3 ? [1, 0, 0] : [0, 1, 0];
        Assert.Equal([1, 2, 2], new TranscriptionPipeline(options, new WavDecoder(), engines, model).Run(audio, default)!.Speakers);
        engines.Embedding = (_, _) => throw new InvalidOperationException("boom");
        Assert.Equal([1, 1, 2], new TranscriptionPipeline(options, new WavDecoder(), engines, model).Run(audio, default)!.Speakers);

        // 企業伺服器指定的顯示卡傳到 whisper（M§36.6、D125）；app 不指定
        Assert.All(engines.Devices, d => Assert.Null(d));
        engines.Devices.Clear();
        new TranscriptionPipeline(options with { GpuDevice = 1 }, new WavDecoder(), engines, model).Run(audio, default);
        Assert.Equal([1], engines.Devices);
    }

    [Fact]
    public void PipelineSplitsChannelsAndRemovesEcho()
    {
        var audio = Path.Combine(home.Path, "both.wav");
        WriteWav(audio, 2, 9);
        var model = Path.Combine(home.Path, "model.bin");
        File.WriteAllText(model, "x");
        var engines = new FakeEngines();
        var call = 0;
        // 麥克風：自己說的話＋喇叭的回音；電腦聲音：對方說的話
        engines.PerChannel = _ => call++ == 0
            ? [new(0, 2, "我先報告", false), new(4, 6, "對方說的這一句話", false)]
            : [new(4, 6, "對方說的這一句話", false), new(7, 8, "了解", false)];
        engines.Turns = [new(1, 0, 9)];
        var options = new TranscriptionOptions { SplitChannels = true };
        var result = new TranscriptionPipeline(options, new WavDecoder(), engines, model).Run(audio, default)!;
        Assert.Equal(["我先報告", "對方說的這一句話", "了解"], result.Segments.Select(s => s.Text));
        Assert.Equal([0, 1, 1], result.Channels);
        Assert.Equal([1, 2, 2], result.Speakers);
        Assert.Equal(["mic", "system"], result.Voices.OrderBy(v => v.Key).Select(v => v.Value.Source));
    }

    // MARK: 工作佇列

    sealed class CopyCompressor : IAudioCompressor
    {
        /// <summary>壓好的檔案讀出來的長度（秒）；原檔一律 60 秒</summary>
        public double? Compressed { get; init; } = 60;
        /// <summary>壓好之後、回去之前做的事（這時工作被取消、會議被刪掉）</summary>
        public Action? Done { get; init; }
        public double? Seconds(string path) => !File.Exists(path) ? null : path.EndsWith(".m4a", StringComparison.Ordinal) ? Compressed : 60;
        public Task Compress(string wavPath, string m4aPath, CancellationToken cancel)
        {
            File.Copy(wavPath, m4aPath);
            Done?.Invoke();
            return Task.CompletedTask;
        }
    }

    sealed class MemoryKeys : IKeyStore
    {
        public string? Read(string account) => "sk-test";
        public bool Exists(string account) => true;
    }

    sealed class NoTools : IToolLocator
    {
        public ToolCommand? Find(string name) => null;
    }

    const string NotesJson = """{"title":"預算","summary":[{"text":"決定省錢","time":"00:03"}],"decisions":[],"actionItems":[],"openQuestions":[],"topics":[],"custom":[],"reviewItems":[]}""";

    /// <summary>假的 Anthropic API：依工具名稱回會議紀錄、校正、猜說話者</summary>
    void ServeLLM(List<string> tools)
    {
        server.Handle = async c =>
        {
            using var reader = new StreamReader(c.Request.InputStream);
            var body = JsonNode.Parse(await reader.ReadToEndAsync())!;
            var tool = body["tool_choice"]?["name"]?.GetValue<string>() ?? body["tools"]![0]!["name"]!.GetValue<string>();
            lock (tools) tools.Add(tool);
            var input = tool switch
            {
                "save_corrections" => JsonNode.Parse("""{"corrections":[{"segment":1,"original":"預算","suggestion":"豫算","reason":"測試"},{"segment":9,"original":"x","suggestion":"y","reason":"不在範圍"}]}"""),
                "save_speaker_names" => JsonNode.Parse("""{"speakerNames":[{"speaker":2,"name":"小華","reason":"被叫名字","time":"00:06"}]}"""),
                _ => JsonNode.Parse(NotesJson),
            };
            var reply = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = tool, ["input"] = input }) };
            var bytes = Encoding.UTF8.GetBytes(reply.ToJsonString());
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        };
    }

    (JobRunner Runner, FakeEngines Engines, ModelStore Models) Runner(AppSettings settings, UsageStats? usage = null, IAudioCompressor? compressor = null)
    {
        // 模型都「裝好了」：放跟目錄裡大小一樣的空檔案
        var catalog = Enum.GetValues<ModelStore.Model>().ToDictionary(m => m, m => new ModelStore.ModelInfo(m.ToString(), [new($"{m}.bin", NowhereUrl, 1, "")]));
        foreach (var m in catalog.Keys) File.WriteAllText(Path.Combine(paths.Models, $"{m}.bin"), "x");
        var models = new ModelStore(paths.Models, http, catalog);
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http);
        llm.BaseUrlOverrides[LLMProvider.Anthropic] = server.Url;
        var engines = new FakeEngines();
        var runner = new JobRunner(db, settings, paths, models, llm, new WavDecoder(), engines, compressor ?? new CopyCompressor(), NoPower.Instance)
        {
            IdleDelay = TimeSpan.FromMilliseconds(100), Usage = usage,
        };
        return (runner, engines, models);
    }

    [Fact]
    public async Task TranscriptionFailureKindReachesProblemReport()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var (runner, engines, _) = Runner(settings);
        engines.WhisperFailure = new WhisperException(WhisperErrorKind.LoadFailed);
        var source = Path.Combine(home.Path, "會議.wav");
        WriteWav(source, 1, 9);
        var id = Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
        runner.Start();
        try { await Eventually(() => db.LatestJob(id) is { Kind: JobKind.Transcribe, Status: JobStatus.Failed }); }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Equal("WhisperError.loadFailed", db.LatestJob(id)!.ErrorKind);
        var report = ProblemReport.Text(db, settings, new ProblemReport.Environment("4.2.1", "4.2.1", "Windows", "CPU", 16L << 30, "MX330", "CUDA0"));
        Assert.Contains("transcribe：WhisperError.loadFailed", report);
    }

    [Fact]
    public async Task JobsRunFromTranscriptionToNotes()
    {
        var tools = new List<string>();
        ServeLLM(tools);
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic" });
        // 匿名使用統計（design-windows §12.10）：網址指到不會用到的地方，只看累計
        var usage = new UsageStats(paths.Usage, settings, http, () => new UsageStats.AppInfo("4.0.0", "", "", "zh-Hant")) { Url = "http://127.0.0.1:9/v1/usage" };
        var (runner, engines, _) = Runner(settings, usage);
        var source = Path.Combine(home.Path, "會議.wav");
        WriteWav(source, 1, 9);
        var meeting = Importer.ImportFile(source, new ImportOptions(), db, paths, settings, usage: usage);
        var id = meeting.Id!.Value;
        var finished = new List<JobKind>();
        runner.Finished += (job, error) => { lock (finished) finished.Add(job.Kind); Assert.Null(error); };
        runner.Start();
        try
        {
            await Eventually(() => db.Meeting(id)?.Notes is not null && db.Corrections(id).Count > 0
                              && db.Speakers(id).Any(s => s.SuggestedName == "小華") && db.Meeting(id)!.AudioFile.EndsWith(".m4a")
                              && db.ActiveJobs().Count == 0);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        var m = db.Meeting(id)!;
        Assert.Equal("breeze", m.TranscribedWith);
        Assert.Equal(9, m.DurationSeconds);
        Assert.Equal("anthropic", m.NotesBy);
        Assert.Equal("決定省錢", m.DecodedNotes!.Summary[0].Text);
        Assert.Equal([1, 1, 2], db.Segments(id).Select(s => s.Speaker ?? 0));
        Assert.Equal(["豫算"], db.Corrections(id).Select(c => c.Suggestion));
        Assert.False(File.Exists(Path.Combine(paths.Audio, $"{id}.wav")));
        Assert.True(File.Exists(Path.Combine(paths.Audio, $"{id}.m4a")));
        Assert.Equal(["save_corrections", "save_meeting_notes", "save_speaker_names"], tools.Order(StringComparer.Ordinal));
        Assert.Equal([JobKind.Transcribe, JobKind.Summarize], finished.Order());
        // 匯入 1 場、轉錄 9 秒（Breeze、中文、有分說話者）、用 API 整理 1 次；校正、猜說話者、壓縮不算（M§30.1）
        var counted = JsonNode.Parse(usage.PreviewJson())!["usage"]!.AsObject();
        // 實際花的秒數看機器快慢，只確認有這一欄
        Assert.True(counted.Remove("transcribeWallSeconds"));
        // 只有 Windows 送的（R176.10）：在這台電腦轉的 9 秒，沒有顯示卡
        Assert.Equal(9, (int)counted["accel"]!["none"]!);
        Assert.True(counted.Remove("accel") && counted.Remove("cloudSpeed"));
        Assert.Equal("""{"cloudOffer":{"cancelled":0,"confirmed":0,"failed":0,"shown":0,"switched":0,"tapped":0},"diarizationRuns":1,"engines":{"breeze":9,"builtin":0,"qwen":0,"server":0,"whisperJa":0},"importedSeconds":9,"meetingLanguages":{"en":0,"ja":0,"zh":1},"meetingsImported":1,"meetingsRecorded":0,"questionsAsked":0,"recordedSeconds":0,"review":{"answered":0,"confirmed":0,"skipped":0},"shares":{"imported":0,"linkImported":0,"shared":0,"stopped":0},"summarizer":{"antigravity":0,"api":1,"claudeCode":0,"codex":0,"enterprise":0,"grok":0,"local":0},"transcribedSeconds":9,"updates":{"checkFailed":0,"failed":0,"failedBusy":0,"failedDownload":0,"failedOther":0,"failedPermission":0,"failedSignature":0,"later":0,"prompted":0,"started":0}}""",
            counted.ToJsonString());
    }

    /// <summary>轉完要存的那一刻，雲端紀錄剛好在套用別台剪短的版本、取消這個工作（M§117.3）：不能再把舊錄音的逐字稿蓋上去、也不排後面的整理</summary>
    [Fact]
    public async Task CancelledWhileSavingKeepsTheSyncedTranscript()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var (runner, engines, _) = Runner(settings);
        var source = Path.Combine(home.Path, "會議.wav");
        WriteWav(source, 1, 9);
        var id = Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
        using var holding = new ManualResetEventSlim();
        Task? applying = null;
        engines.Diarizing = () =>
        {
            // 套用的那個交易先拿到寫入的鎖、過一下才提交：這中間轉錄這一邊看到的工作還是「執行中」
            applying = Task.Run(() => db.Transaction(() =>
            {
                holding.Set();
                Thread.Sleep(500);
                db.CancelJobs(id);
                db.SaveTranscript(id, [new Segment { MeetingId = id, Start = 0, End = 3, Text = "別台剪短的", Speaker = 1, Kind = "final" }], 3, 1);
            }));
            holding.Wait();
        };
        runner.Start();
        try
        {
            await Eventually(() => applying is { IsCompleted: true } && !runner.IsBusy);
            await applying!;
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Equal(["別台剪短的"], db.Segments(id).Select(s => s.Text));
        Assert.Equal((JobKind.Transcribe, JobStatus.Cancelled), (db.LatestJob(id)!.Kind, db.LatestJob(id)!.Status));
    }

    /// <summary>匯入一份 WAV、排壓縮，回傳會議和原始錄音</summary>
    (long Id, string Wav) ReadyToCompress(AppSettings settings)
    {
        var source = Path.Combine(home.Path, "會議.wav");
        WriteWav(source, 1, 1);
        var id = Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
        db.CancelJobs(id);
        db.Enqueue(id, JobKind.Compress);
        return (id, Path.Combine(paths.Audio, $"{id}.wav"));
    }

    /// <summary>壓好的檔案長度對不上（編碼器只寫了一半、沒有丟例外）、讀不到長度：唯一的原始錄音留著（M§6.4，同 Mac）</summary>
    [Theory]
    [InlineData(30.0)]
    [InlineData(null)]
    public async Task CompressionKeepsTheOriginalWhenTheLengthDiffers(double? compressed)
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var (id, wav) = ReadyToCompress(settings);
        var (runner, _, _) = Runner(settings, compressor: new CopyCompressor { Compressed = compressed });
        runner.Start();
        try { await Eventually(() => db.ActiveJobs().Count == 0); }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Equal($"{id}.wav", db.Meeting(id)!.AudioFile);
        Assert.True(File.Exists(wav));
        Assert.False(File.Exists(Path.Combine(paths.Audio, $"{id}.m4a")));
    }

    /// <summary>停在會議頁時播放器開著 wav：先換成壓好的才刪；放手晚一點也等得到（Windows 刪不掉開著的檔案，M§6.4）</summary>
    [Fact]
    public async Task CompressionReplacesTheFileBeforeDeletingTheOriginal()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var (id, wav) = ReadyToCompress(settings);
        var (runner, _, _) = Runner(settings);
        // Windows 上真的開著；其他系統開著也刪得掉，只看順序
        var held = new FileStream(wav, FileMode.Open, FileAccess.Read, FileShare.Read);
        (string? File, bool OriginalStillThere) seen = default;
        runner.AudioReplaced += replaced =>
        {
            seen = (db.Meeting(replaced)!.AudioFile, File.Exists(wav));
            _ = Task.Delay(300).ContinueWith(_ => held.Dispose());
        };
        runner.Start();
        try { await Eventually(() => db.ActiveJobs().Count == 0 && !runner.IsBusy); }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); held.Dispose(); }
        Assert.Equal(($"{id}.m4a", true), seen);
        Assert.Equal([$"{id}.m4a"], Directory.GetFiles(paths.Audio, $"{id}.*").Select(Path.GetFileName));
    }

    /// <summary>剛壓完時會議被永久刪除：不能留下沒有會議的 m4a（使用者以為錄音已經刪掉）</summary>
    [Fact]
    public async Task CompressionLeavesNothingBehindWhenTheMeetingIsDeleted()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var (id, wav) = ReadyToCompress(settings);
        var (runner, _, _) = Runner(settings, compressor: new CopyCompressor { Done = () => { db.DeleteMeeting(id); File.Delete(wav); } });
        runner.Start();
        try { await Eventually(() => db.Meeting(id) is null && !runner.IsBusy); }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Empty(Directory.GetFiles(paths.Audio, $"{id}.*"));
    }

    /// <summary>
    /// 設定檔讀不到（被別的程式開著）：app 不用預設值往下開（丟例外，說明後結束）、放開了就讀得到；MCP 用預設值，不存檔，不能蓋掉原本的；
    /// 內容壞了的留一份
    /// </summary>
    [Fact]
    public void UnreadableSettingsAreNeverOverwritten()
    {
        var file = Path.Combine(home.Path, "settings-locked.json");
        const string original = "{\"interfaceLanguage\":\"en\",\"llmProvider\":\"none\"}";
        File.WriteAllText(file, original);
        FileStream? held = null;
        void Release()
        {
            held?.Dispose();
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        if (OperatingSystem.IsWindows()) held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        else File.SetUnixFileMode(file, UnixFileMode.None);
        try
        {
            Assert.Equal(file, Assert.Throws<SettingsUnreadableException>(() => AppSettings.Open(file, wait: TimeSpan.FromMilliseconds(150))).Path);
            var fallback = AppSettings.Load(file);
            Assert.False(fallback.McpEnabled);
            fallback.Set("interfaceLanguage", "zh-Hant");
            fallback.Flush();
            // 等的時候放開了：照常打開
            using var release = new Timer(_ => Release(), null, 300, Timeout.Infinite);
            var settings = AppSettings.Open(file);
            Assert.Equal(["en", "none"], new[] { settings.String("interfaceLanguage"), settings.String("llmProvider") });
        }
        finally { Release(); }
        Assert.Equal(original, File.ReadAllText(file));
        File.WriteAllText(file, "{壞掉");
        AppSettings.Open(file).Set("interfaceLanguage", "zh-Hant");
        Assert.Equal("zh-Hant", AppSettings.Load(file).String("interfaceLanguage"));
        Assert.Equal("{壞掉", File.ReadAllText(file + ".bad"));
    }

    /// <summary>存設定時寫不進去（防毒擋著、權限）：不丟例外，值留在記憶體、自己再試，結束前補寫</summary>
    [Fact]
    public async Task SettingsKeepWorkingWhenTheFileCannotBeWritten()
    {
        if (OperatingSystem.IsWindows()) return;   // 用資料夾的權限模擬，只有 Mac 上跑
        var folder = Directory.CreateDirectory(Path.Combine(home.Path, "settings-readonly")).FullName;
        var file = Path.Combine(folder, "settings.json");
        var settings = AppSettings.Load(file);
        settings.Set("a", "1");
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var writable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        try
        {
            // 一直改也不會把再試的時間往後延
            for (var i = 0; i < 20; i++) settings.Set("b", $"{i}");
            Assert.Equal("19", settings.String("b"));
        }
        finally { File.SetUnixFileMode(folder, writable); }
        // 不用再改設定：過一下自己寫進去
        await Eventually(() => AppSettings.Load(file).String("b") == "19", 5);
        Assert.Equal("1", AppSettings.Load(file).String("a"));
        // 結束前補寫，不等計時器
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try { settings.Set("c", "3"); }
        finally { File.SetUnixFileMode(folder, writable); }
        settings.Flush();
        Assert.Equal("3", AppSettings.Load(file).String("c"));
        // 刪暫存的資料夾：刪不掉回 false，不丟例外；沒有的算刪好了
        Assert.True(Shiyin.IO.LocalFiles.TryDeleteFolder(folder));
        Assert.True(Shiyin.IO.LocalFiles.TryDeleteFolder(folder));
    }

    /// <summary>從唯讀的來源匯入：複製進來的不能還是唯讀，之後才刪得掉</summary>
    [Fact]
    public void ImportedRecordingsAreNotReadOnly()
    {
        var settings = AppSettings.InMemory();
        var source = Path.Combine(home.Path, "光碟上的.wav");
        WriteWav(source, 1, 1);
        File.SetAttributes(source, File.GetAttributes(source) | FileAttributes.ReadOnly);
        try
        {
            var meeting = Importer.ImportFile(source, new ImportOptions(), db, paths, settings);
            Assert.False(File.GetAttributes(paths.AudioPath(meeting)).HasFlag(FileAttributes.ReadOnly));
        }
        finally { Shiyin.IO.LocalFiles.ClearReadOnly(source); }
        // 以前匯入、還是唯讀的也刪得掉；沒有的檔案不算失敗
        File.SetAttributes(source, File.GetAttributes(source) | FileAttributes.ReadOnly);
        Assert.True(Shiyin.IO.LocalFiles.TryDelete(source));
        Assert.False(File.Exists(source));
        Assert.True(Shiyin.IO.LocalFiles.TryDelete(source));
    }

    [Fact]
    public async Task FastRecognitionWhenModelMissingAndCancel()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var (runner, engines, models) = Runner(settings);
        // Breeze 還沒下載：這一場用快速辨識，Breeze 在背景開始下載（網址指到不存在的地方，會失敗）
        File.Delete(Path.Combine(paths.Models, "Breeze.bin"));
        models.Refresh();
        var source = Path.Combine(home.Path, "會議.wav");
        WriteWav(source, 1, 9);
        var meeting = Importer.ImportFile(source, new ImportOptions { Language = MeetingLanguage.En }, db, paths, settings);
        runner.Start();
        try
        {
            await Eventually(() => db.LatestJob(meeting.Id!.Value)?.Status == JobStatus.Done);
            Assert.Equal("system", db.Meeting(meeting.Id!.Value)!.TranscribedWith);
            Assert.Contains("fast en", engines.Calls);
            Assert.IsNotType<ModelStore.State.Missing>(models.StateOf(ModelStore.Model.Breeze));
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public async Task RediarizeRechecksShortSentencesExceptManualOnes()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var (runner, engines, _) = Runner(settings);
        var source = Path.Combine(home.Path, "會議.wav");
        WriteWav(source, 1, 9);
        var id = Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
        var rediarized = new TaskCompletionSource<int?>();
        runner.Rediarized += (_, count, error) => { if (error is null) rediarized.TrySetResult(count); else rediarized.TrySetException(error); };
        runner.Start();
        try
        {
            await Eventually(() => db.Segments(id).Count == 3 && db.ActiveJobs().Count == 0);
            Assert.Equal([1, 1, 2], db.Segments(id).Select(s => s.Speaker ?? 0));
            // 使用者把第一句改成說話者 2；重新辨識時前兩句的聲音都比較像說話者 2
            db.ReassignSegments(id, [db.Segments(id)[0].Id!.Value], 2, "x");
            engines.Embedded.Clear();
            engines.Embedding = (start, _) => start < 6 ? [1, 0, 0] : [0, 1, 0];
            db.Enqueue(id, JobKind.Rediarize);
            runner.Wake();
            await rediarized.Task.WaitAsync(TimeSpan.FromSeconds(20));
            // 改過的那句不查（跟著原本的說話者 2）；第二句改成說話者 2（沒有再確認的話是 [2, 1, 2]）
            Assert.Equal([(3.0, 6.0), (6.0, 9.0)], engines.Embedded);
            Assert.Equal([2, 2, 2], db.Segments(id).Select(s => s.Speaker ?? 0));
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>重新辨識說話者之後沿用名字重新學聲紋時，取名時說過「不要用這段聲音」的照樣不學（R130.2、M§104.1，同 Mac b226d3a）</summary>
    [Fact]
    public async Task RediarizeKeepsDeclinedVoice()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "none" });
        var (runner, engines, _) = Runner(settings);
        // 兩位都說得夠久（≥ 8 秒），聲音能拿來學
        engines.Segments = [new(0, 10, "大家好", false), new(10, 20, "今天討論預算", false), new(20, 30, "好的", false)];
        engines.Turns = [new(1, 0, 20), new(2, 20, 30)];
        var source = Path.Combine(home.Path, "會議.wav");
        WriteWav(source, 1, 30);
        var id = Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
        var rediarized = new TaskCompletionSource<int?>();
        runner.Rediarized += (_, count, error) => { if (error is null) rediarized.TrySetResult(count); else rediarized.TrySetException(error); };
        runner.Start();
        try
        {
            await Eventually(() => db.Segments(id).Count == 3 && db.ActiveJobs().Count == 0);
            db.RenameSpeaker(id, 1, "Alice");
            db.LearnVoiceprint(id, 1, "Alice", learn: false);
            db.RenameSpeaker(id, 2, "Bob");
            db.LearnVoiceprint(id, 2, "Bob");
            int Prints(string name) => db.PeopleOverview().FirstOrDefault(p => p.Name == name) is { } p ? db.PersonMeetings(p.Id).Count(m => m.UsesVoice) : -1;
            Assert.Equal((0, 1), (Prints("Alice"), Prints("Bob")));
            db.Enqueue(id, JobKind.Rediarize);
            runner.Wake();
            await rediarized.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var speakers = db.Speakers(id);
            Assert.False(speakers.Single(s => s.Name == "Alice").LearnVoice);
            Assert.True(speakers.Single(s => s.Name == "Bob").LearnVoice);
            // Alice 沒有偷偷學回去；Bob 用新的分群重新學
            Assert.Equal((0, 1), (Prints("Alice"), Prints("Bob")));
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    // MARK: 找新版（design-windows §14.3、D94）

    /// <summary>假的 GitHub：release 清單照 per_page 給前幾筆，下載說明檔給 Velopack 的更新說明</summary>
    sealed class FakeGitHub(string releases, string feed) : Velopack.Sources.IFileDownloader
    {
        public List<string> Requests { get; } = [];

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            Requests.Add(url);
            if (url.Contains("/releases?"))
            {
                var perPage = int.Parse(System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["per_page"]!);
                return Task.FromResult(new JsonArray(JsonNode.Parse(releases)!.AsArray().Take(perPage).Select(n => n!.DeepClone()).ToArray()).ToJsonString());
            }
            return Task.FromResult(feed);
        }

        public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30) =>
            DownloadString(url, headers, timeout).ContinueWith(t => Encoding.UTF8.GetBytes(t.Result));

        public Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers = null, double timeout = 30,
                                 CancellationToken cancelToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ReleaseSourceFindsWindowsBehindManyMacReleases()
    {
        // 最新的 12 個是 Mac 的 release（只有 DMG），後面才是 Windows 的
        var list = new JsonArray();
        for (var i = 0; i < 12; i++)
            list.Add(new JsonObject
            {
                ["name"] = $"拾音 3.{20 - i}.0", ["prerelease"] = false, ["published_at"] = $"2026-11-{30 - i:00}T00:00:00Z",
                ["assets"] = new JsonArray(new JsonObject { ["name"] = "Shiyin.dmg", ["browser_download_url"] = "https://example.invalid/Shiyin.dmg" }),
            });
        list.Add(new JsonObject
        {
            ["name"] = "拾音 Windows 3.6.1", ["prerelease"] = false, ["published_at"] = "2026-11-01T00:00:00Z",
            ["assets"] = new JsonArray(
                new JsonObject { ["name"] = "releases.win-x64.json", ["browser_download_url"] = "https://example.invalid/win/releases.win-x64.json" },
                new JsonObject { ["name"] = "ShiyinApp-3.6.1-win-x64-full.nupkg", ["browser_download_url"] = "https://example.invalid/win/full.nupkg" }),
        });
        var feed = """{"Assets":[{"PackageId":"ShiyinApp","Version":"3.6.1","Type":"Full","FileName":"ShiyinApp-3.6.1-win-x64-full.nupkg","SHA1":"00","SHA256":"00","Size":1}]}""";
        const string repo = "https://github.com/juinwei7/Shiyin";

        var github = new FakeGitHub(list.ToJsonString(), feed);
        var found = await new WindowsReleaseSource(repo, github).GetReleaseFeed(Velopack.Logging.NullVelopackLogger.Instance, "ShiyinApp", "win-x64");
        Assert.Equal(["3.6.1"], found.Assets.Select(a => a.Version.ToString()));
        Assert.Equal("https://api.github.com/repos/juinwei7/Shiyin/releases?per_page=100&page=1", github.Requests[0]);
        // Velopack 原本的只讀 10 筆：Windows 的那個不在裡面
        var original = await new Velopack.Sources.GithubSource(repo, null, false, new FakeGitHub(list.ToJsonString(), feed))
            .GetReleaseFeed(Velopack.Logging.NullVelopackLogger.Instance, "ShiyinApp", "win-x64");
        Assert.Empty(original.Assets);
    }

    /// <summary>
    /// 精簡逐字稿（R96、M§70）：每次 120 句、「[編號] 說話者：文字」；只用驗證過的改動（重複、跟原文一樣、範圍外的丟掉），
    /// 每一句都存（沒改的存原文、整句贅字存空字串），中文會議用簡體時改過的句子轉簡體；不發通知。
    /// 改了一句的文字（觸發器）那一句的精簡版刪掉；重新轉錄整份跟著刪
    /// </summary>
    [Fact]
    public async Task CleanTranscriptSavesEveryLine()
    {
        var prompts = new List<string>();
        var systems = new List<string>();
        server.Handle = async c =>
        {
            using var reader = new StreamReader(c.Request.InputStream);
            var body = JsonNode.Parse(await reader.ReadToEndAsync())!;
            var prompt = body["messages"]![0]!["content"]!.GetValue<string>();
            lock (prompts)
            {
                prompts.Add(prompt);
                systems.Add(body["system"]!.GetValue<string>());
            }
            // 第一批：0 改過、1 整句贅字、2 跟原文一樣（丟掉）、0 重複（丟掉）、130 不在這一批（丟掉）；第二批：121 改過
            var lines = prompt.Contains("[120]")
                ? """[{"segment":121,"text":"第二批改過的這個"}]"""
                : """[{"segment":0,"text":" 好，開始。 "},{"segment":1,"text":""},{"segment":2,"text":"第三句"},{"segment":0,"text":"重複"},{"segment":130,"text":"範圍外"},{"segment":3,"text":"小明：第 3 句"},{"segment":4,"text":"[4] 第4句。"}]""";
            var reply = new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = "save_clean_transcript", ["input"] = JsonNode.Parse($$"""{"lines":{{lines}}}""") }),
            };
            var bytes = Encoding.UTF8.GetBytes(reply.ToJsonString());
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        };
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic", ["chineseScript"] = "simplified" });
        var (runner, _, _) = Runner(settings);
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a", Title = "週會" }, null).Id!.Value;
        var segments = Enumerable.Range(0, 125).Select(i => new Segment
        {
            MeetingId = id, Seq = i, Start = i, End = i + 1, Text = i switch { 0 => "嗯，好，開始。", 1 => "嗯。", 2 => "第三句", 121 => "嗯，那個第二批改過的這個", _ => $"第 {i} 句" }, Speaker = i % 2 + 1,
        }).ToList();
        db.SaveTranscript(id, segments, 125, 2);
        db.RenameSpeaker(id, 1, "小明");
        db.Enqueue(id, JobKind.Clean);
        var finished = new List<JobKind>();
        runner.Finished += (job, _) => { lock (finished) finished.Add(job.Kind); };
        runner.Start();
        try { await Eventually(() => db.LastJob(id, JobKind.Clean)?.Status is JobStatus.Done or JobStatus.Failed); }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Equal(JobStatus.Done, db.LastJob(id, JobKind.Clean)!.Status);
        Assert.Equal(2, prompts.Count);
        // 只送文字，不送說話者的名字（GitHub #42：模型看不到名字就不會寫回來）
        Assert.StartsWith("逐字稿（每行開頭的數字是句子編號，segment 欄位填這個數字）：\n[0] 嗯，好，開始。\n[1] 嗯。\n", prompts[0]);
        Assert.EndsWith("[119] 第 119 句", prompts[0]);
        Assert.Contains("\n[120] 第 120 句\n", prompts[1]);
        Assert.All(prompts, text => Assert.DoesNotContain("小明", text));
        Assert.All(systems, s => Assert.Equal(Notes.TranscriptCleanup.System(MeetingLanguage.Zh), s));
        var ids = db.Segments(id).Select(s => s.Id!.Value).ToList();
        var clean = db.CleanLines(id);
        Assert.Equal(125, clean.Count);
        Assert.Equal("好，开始。", clean[ids[0]]);
        Assert.Equal("", clean[ids[1]]);
        Assert.Equal("第三句", clean[ids[2]]);
        Assert.Equal("第 3 句", clean[ids[3]]);    // 回來的多了「小明：」（原文沒有的字）：不用，照原文
        Assert.Equal("第4句。", clean[ids[4]]);     // 照抄的行首編號拿掉，剩下的只動了空白和標點
        Assert.Equal("第二批改过的这个", clean[ids[121]]);
        Assert.Empty(finished);
        var detail = MeetingDetail.Load(db, id)!;
        Assert.Equal(125, detail.CleanLines.Count);
        Assert.Null(detail.CleanFailure);
        // 改了一句的文字（編輯、接受校正、用詞修正、拆句）：那一句回到原文
        db.UpdateSegmentText(ids[0], "大家好");
        Assert.False(db.CleanLines(id).ContainsKey(ids[0]));
        Assert.Equal(124, db.CleanLines(id).Count);
        // 刪除一句：跟著刪；重新轉錄：整份跟著刪
        db.DeleteSegment(id, ids[5], "刪除一句");
        Assert.Equal(123, db.CleanLines(id).Count);
        db.SaveTranscript(id, [new Segment { MeetingId = id, Seq = 0, Start = 0, End = 1, Text = "重新轉錄" }], 1, 0);
        Assert.Empty(db.CleanLines(id));
    }

    /// <summary>精簡逐字稿失敗（R96.2）：工作記下原因，逐字稿的「精簡」寫「上次產生精簡版失敗：…」；精簡版不存</summary>
    [Fact]
    public async Task CleanTranscriptFailureIsRemembered()
    {
        server.Handle = async c =>
        {
            c.Response.StatusCode = 400;
            var bytes = Encoding.UTF8.GetBytes("""{"error":{"message":"prompt is too long"}}""");
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        };
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic" });
        var (runner, _, _) = Runner(settings);
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, Seq = 0, Start = 0, End = 1, Text = "嗯，好" }], 1, 0);
        db.Enqueue(id, JobKind.Clean);
        runner.Start();
        try { await Eventually(() => db.LastJob(id, JobKind.Clean)?.Status is JobStatus.Done or JobStatus.Failed); }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Equal(JobStatus.Failed, db.LastJob(id, JobKind.Clean)!.Status);
        var detail = MeetingDetail.Load(db, id)!;
        Assert.Empty(detail.CleanLines);
        Assert.False(string.IsNullOrEmpty(detail.CleanFailure));
        // 輔助工作失敗不改會議的狀態、不暫停自動整理
        Assert.Null(db.LatestJob(id));
        Assert.True(settings.SummarizerReady);
    }

    /// <summary>
    /// 會議結束的倒數（R95、M§69）：時間到還在錄同一場、會議 app 沒有又開始用麥克風就停止；錄音先停了、換了一場、
    /// 會議又開始了都不停；取消後不停；沒在錄音時不開始
    /// </summary>
    [Fact]
    public void MeetingEndCountdownStopsOnlyTheSameRecording()
    {
        long? recording = 7;
        var active = false;
        var stopped = new List<long>();
        var ended = 0;
        var countdown = new MeetingEndCountdown(() => recording, () => active, stopped.Add) { Seconds = 60 };
        countdown.Ended += () => ended++;
        var t0 = new DateTime(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);
        countdown.Start(t0);
        Assert.Equal(60, countdown.Remaining(t0));
        Assert.Equal(1, countdown.Remaining(t0.AddSeconds(59.2)));
        countdown.Tick(t0.AddSeconds(30));
        Assert.True(countdown.Active);
        countdown.Tick(t0.AddSeconds(60));
        Assert.Equal([7L], stopped);
        Assert.Equal(1, ended);
        Assert.False(countdown.Active);
        Assert.Equal(-1, countdown.Remaining(t0));
        // 會議 app 又開始用麥克風（斷線又連回來，R184.8）：馬上收起，不停
        countdown.Start(t0);
        active = true;
        countdown.Tick(t0.AddSeconds(3));
        Assert.False(countdown.Active);
        countdown.Tick(t0.AddSeconds(61));
        Assert.Single(stopped);
        Assert.Equal(2, ended);
        // 錄音先停了（或換了一場）：馬上收起，不停
        active = false;
        countdown.Start(t0);
        recording = null;
        countdown.Tick(t0.AddSeconds(5));
        Assert.Equal(3, ended);
        Assert.False(countdown.Active);
        recording = 8;
        countdown.Start(t0);
        recording = 9;
        countdown.Tick(t0.AddSeconds(61));
        Assert.Single(stopped);
        // 「繼續錄」：取消，時間到也不停
        recording = 9;
        countdown.Start(t0);
        countdown.Cancel();
        countdown.Tick(t0.AddSeconds(61));
        Assert.Single(stopped);
        Assert.Equal(4, ended);
        // 倒數到一半在設定關掉自動停止、改成「不用管」：收起，不停；關著時不倒數
        var allowed = true;
        countdown.Allowed = () => allowed;
        countdown.Start(t0);
        allowed = false;
        countdown.Tick(t0.AddSeconds(2));
        Assert.Equal((false, 5), (countdown.Active, ended));
        countdown.Start(t0);
        Assert.False(countdown.Active);
        allowed = true;
        // 按過「繼續錄」：這場之後只提醒、不再倒數（R184.8）；下一場照常
        countdown.Start(t0);
        countdown.Continue();
        Assert.False(countdown.Active);
        countdown.Start(t0);
        Assert.False(countdown.Active);
        recording = 10;
        countdown.Start(t0);
        countdown.Tick(t0.AddSeconds(60));
        Assert.Equal([7L, 10L], stopped);
        // 沒在錄音時不開始
        recording = null;
        countdown.Start(t0);
        Assert.False(countdown.Active);
    }

    /// <summary>
    /// 再找不確定的地方（R114、M§88）：提示詞的段落是空的、有目前的紀錄和問過的題目（版本紀錄舊到新、再來目前的）；
    /// 整理完去掉空的、問過的（不管空白），新題目接在目前的待確認後面，其他段落不動，存一版「再找不確定的地方」，發 MoreReviewFound、不發通知。
    /// 沒找到時不存
    /// </summary>
    [Fact]
    public async Task MoreReviewAppendsOnlyNewQuestions()
    {
        var prompts = new List<string>();
        var reply = """
            {"title":"別的標題","summary":[{"text":"不該出現","time":""}],"people":[],"decisions":[],"actionItems":[],"openQuestions":[],"topics":[],"custom":[],
             "reviewItems":[{"question":"預算 5 萬含稅嗎？","time":"00:02","yesNo":true},{"question":" 省 多少？","time":"00:01","yesNo":false},
                            {"question":"  ","time":"","yesNo":false},{"question":"預算5萬含稅嗎？","time":"00:02","yesNo":true}]}
            """;
        server.Handle = async c =>
        {
            using var reader = new StreamReader(c.Request.InputStream);
            var body = JsonNode.Parse(await reader.ReadToEndAsync())!;
            lock (prompts) prompts.Add(body["messages"]![0]!["content"]!.GetValue<string>());
            var answer = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = "save_meeting_notes", ["input"] = JsonNode.Parse(reply) }) };
            var bytes = Encoding.UTF8.GetBytes(answer.ToJsonString());
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        };
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic" });
        var (runner, _, _) = Runner(settings);
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a", Title = "週會" }, null).Id!.Value;
        db.SaveTranscript(id, [new Segment { MeetingId = id, Seq = 0, Start = 0, End = 2, Text = "預算抓五萬", Speaker = 1 }], 2, 1);
        db.SaveNotes(id, new MeetingNotes { Title = "週會", ReviewItems = [new("00:00", "王小明是負責人嗎？", true)] }, "codex", "整理", NotesSource.Generated);
        var before = new MeetingNotes { Title = "週會", Summary = [new("決定省錢", "00:01")], ReviewItems = [new("00:01", "省多少？")] };
        db.SaveNotes(id, before, "codex", "整理", NotesSource.Generated);
        var found = new List<(long, int)>();
        runner.MoreReviewFound += (m, n) => { lock (found) found.Add((m, n)); };
        var finished = new List<JobKind>();
        runner.Finished += (job, _) => { lock (finished) finished.Add(job.Kind); };
        db.Enqueue(id, JobKind.Summarize, JobRunner.Encode(new SummarizePayload(Review: true)));
        runner.Start();
        try
        {
            await Eventually(() => db.LatestJob(id)?.Status is JobStatus.Done or JobStatus.Failed);
            Assert.Equal(JobStatus.Done, db.LatestJob(id)!.Status);
            var prompt = Assert.Single(prompts);
            Assert.Contains("要產生的段落：\n", prompt);
            Assert.Contains("\n\n已經問過的題目（含使用者回答過、略過的）：\n- 王小明是負責人嗎？\n- 省多少？\n\n這次只要找出", prompt);
            var after = db.Meeting(id)!.DecodedNotes!;
            Assert.Equal((before with { ReviewItems = [.. before.ReviewItems, new("00:02", "預算 5 萬含稅嗎？", true)] }).JsonString(), after.JsonString());
            Assert.Equal("再找不確定的地方", db.Read(d => d.Scalar("SELECT reason FROM notes_versions WHERE meeting_id = ? ORDER BY id DESC LIMIT 1", id)));
            Assert.Equal([(id, 1)], found);
            Assert.Empty(finished);

            // 沒找到新的：不存、題數 0
            reply = reply.Replace("預算 5 萬含稅嗎？", "省多少？").Replace("預算5萬含稅嗎？", "王小明是負責人嗎？");
            var versions = db.VersionCount(id);
            db.Enqueue(id, JobKind.Summarize, JobRunner.Encode(new SummarizePayload(Review: true)));
            runner.Wake();
            await Eventually(() => found.Count == 2);
            Assert.Equal((id, 0), found[1]);
            Assert.Equal(versions, db.VersionCount(id));
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
    }

    /// <summary>
    /// 只補上每個人的重點（R92.4、M§66）：提示詞的段落只有 people、沒有自訂段落（範本的說明、額外指示照舊）；整理完只換掉 people，
    /// 標題、摘要、待辦這些段落和整理工具都不動，存一版「補上每個人的重點」，不發通知
    /// </summary>
    [Fact]
    public async Task PeopleOnlySummarizeReplacesOnlyPeople()
    {
        var prompts = new List<string>();
        server.Handle = async c =>
        {
            using var reader = new StreamReader(c.Request.InputStream);
            var body = JsonNode.Parse(await reader.ReadToEndAsync())!;
            lock (prompts) prompts.Add(body["messages"]![0]!["content"]!.GetValue<string>());
            // 整理工具回的其他段落也有東西：只能取 people
            var input = JsonNode.Parse("""
                {"title":"別的標題","summary":[{"text":"不該出現","time":""}],
                 "people":[{"name":"小明","points":[{"text":"回報進度","time":"00:01"}]},{"name":"說話者 2","points":[{"text":"提議延後","time":"00:03"}]}],
                 "decisions":[{"text":"不該出現","time":""}],"actionItems":[],"openQuestions":[],"topics":[],"custom":[],"reviewItems":[]}
                """);
            var reply = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = "save_meeting_notes", ["input"] = input }) };
            var bytes = Encoding.UTF8.GetBytes(reply.ToJsonString());
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        };
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic" });
        var (runner, _, _) = Runner(settings);
        db.SaveTemplate(new TemplateRecord
        {
            Id = "custom-1", Name = "客戶會議",
            Definition = """{"description":"客戶會議","sections":["summary","actionItems"],"custom":[{"title":"客戶需求","instruction":"列出客戶提的需求"}],"instruction":"用條列"}""",
        });
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a", Title = "週會" }, null).Id!.Value;
        db.SetTemplate(id, "custom-1");
        db.SaveTranscript(id, [
            new Segment { MeetingId = id, Seq = 0, Start = 0, End = 2, Text = "快取下週好", Speaker = 1 },
            new Segment { MeetingId = id, Seq = 1, Start = 2, End = 4, Text = "延後一週吧", Speaker = 2 },
        ], 4, 2);
        db.RenameSpeaker(id, 1, "小明");
        var before = new MeetingNotes
        {
            Title = "週會", Summary = [new("決定省錢", "00:01")], ActionItems = [new("小明", "寄信", "2026-11-20")],
            Custom = [new("近況", [new("部署 OK")])],
        };
        db.SaveNotes(id, before, "codex", "整理", NotesSource.Generated);
        db.Enqueue(id, JobKind.Summarize, JobRunner.Encode(new SummarizePayload(People: true)));
        var finished = new List<JobKind>();
        runner.Finished += (job, _) => { lock (finished) finished.Add(job.Kind); };
        runner.Start();
        try { await Eventually(() => db.LatestJob(id)?.Status is JobStatus.Done or JobStatus.Failed); }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Equal(JobStatus.Done, db.LatestJob(id)!.Status);
        var prompt = Assert.Single(prompts);
        Assert.Contains("範本：客戶會議\n要產生的段落：people（每個人的重點）\n額外指示：用條列\n", prompt);
        Assert.DoesNotContain("客戶需求", prompt);
        var meeting = db.Meeting(id)!;
        var after = meeting.DecodedNotes!;
        Assert.Equal((before with { People = after.People }).JsonString(), after.JsonString());
        Assert.Equal(["小明", "說話者 2"], after.People.Select(p => p.Name));
        Assert.Equal(("週會", "codex"), (meeting.Title, meeting.NotesBy));
        Assert.Equal("補上每個人的重點", db.Read(d => d.Scalar("SELECT reason FROM notes_versions WHERE meeting_id = ? ORDER BY id DESC LIMIT 1", id)));
        Assert.Equal(before.JsonString(), db.Read(d => d.Scalar("SELECT notes FROM notes_versions WHERE meeting_id = ? ORDER BY id DESC LIMIT 1", id)));
        Assert.Empty(finished);
    }

    /// <summary>
    /// 整理完照資料夾的條件放、發 Organized（M§72）。定期會議接上一場（R99.5、M§73）D177 拿掉：提示詞沒有上一場那一段，
    /// 整理工具還回 followUps 時也不存（R99.3）
    /// </summary>
    [Fact]
    public async Task SummarizeFilesIntoFolderWithoutFollowUps()
    {
        var prompts = new List<string>();
        server.Handle = async c =>
        {
            using var reader = new StreamReader(c.Request.InputStream);
            var body = JsonNode.Parse(await reader.ReadToEndAsync())!;
            lock (prompts) prompts.Add(body["messages"]![0]!["content"]!.GetValue<string>());
            var input = JsonNode.Parse("""
                {"title":"產品週會 11/09","summary":[{"text":"進度","time":"00:01"}],"people":[],
                 "followUps":[{"task":"寄信給客戶","owner":"小明","status":"done","time":"00:01"}],
                 "decisions":[],"actionItems":[],"openQuestions":[],"topics":[],"custom":[],"reviewItems":[]}
                """);
            var reply = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = "save_meeting_notes", ["input"] = input }) };
            var bytes = Encoding.UTF8.GetBytes(reply.ToJsonString());
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        };
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic" });
        var (runner, _, _) = Runner(settings);
        var previous = db.InsertMeeting(new Meeting { SourceFilename = "a", MeetingDate = "2026-11-02" }, null).Id!.Value;
        var current = db.InsertMeeting(new Meeting { SourceFilename = "b", MeetingDate = "2026-11-09" }, null).Id!.Value;
        db.SaveNotes(previous, new MeetingNotes { Title = "產品週會 11/02", ActionItems = [new("小明", "寄信給客戶", "2026-11-05")] },
            "claude", "整理", NotesSource.Generated);
        var product = db.CreateFolder("產品");
        db.SetFolder([previous], product);
        db.SaveFolderRule(new FolderRule { FolderId = product, Keywords = ["週會"] });
        db.SaveTranscript(current, [new Segment { MeetingId = current, Seq = 0, Start = 0, End = 2, Text = "信寄了", Speaker = 1 }], 2, 1);
        db.Enqueue(current, JobKind.Summarize, JobRunner.Encode(new SummarizePayload()));
        var organized = new List<(long, long?)>();
        runner.Organized += (id, folder) => { lock (organized) organized.Add((id, folder)); };
        runner.Start();
        try { await Eventually(() => db.LatestJob(current)?.Status is JobStatus.Done or JobStatus.Failed); }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        var prompt = Assert.Single(prompts);
        Assert.DoesNotContain("上次會議", prompt);
        Assert.DoesNotContain("followUps", prompt);
        Assert.DoesNotContain("followUps", db.Meeting(current)!.Notes!);
        // 標題有「週會」：整理完自動放進「產品」
        Assert.Equal(product, db.Meeting(current)!.FolderId);
        Assert.Equal([(current, (long?)product)], organized);
    }

    [Fact]
    public async Task SetupFailurePausesAutoSummarize()
    {
        // key 被拒（401，設定問題）：第一場整理失敗後暫停，下一場不排整理（R46.3）；存了新的 key 就恢復
        var calls = 0;
        server.Handle = async c =>
        {
            Interlocked.Increment(ref calls);
            c.Response.StatusCode = 401;
            var bytes = Encoding.UTF8.GetBytes("""{"error":{"message":"invalid x-api-key"}}""");
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        };
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = "anthropic", ["correctTranscript"] = "NO" });
        var usage = new UsageStats(paths.Usage, settings, http, () => new UsageStats.AppInfo("4.1.0", "", "", "zh-Hant")) { Url = "http://127.0.0.1:9/v1/usage" };
        var (runner, _, _) = Runner(settings, usage);
        var finished = new List<(JobKind Kind, Exception? Error)>();
        runner.Finished += (job, error) => { lock (finished) finished.Add((job.Kind, error)); };
        runner.Start();
        try
        {
            long Import(string name)
            {
                var source = Path.Combine(home.Path, name);
                WriteWav(source, 1, 9);
                return Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
            }
            var first = Import("一.wav");
            await Eventually(() => db.LatestJob(first) is { Kind: JobKind.Summarize, Status: JobStatus.Failed } && db.ActiveJobs().Count == 0);
            Assert.Equal("LLMError.rejected", db.LatestJob(first)!.ErrorKind);
            Assert.Equal(SummarizerProblemKind.Paused, settings.SummarizerProblem?.Kind);
            var second = Import("二.wav");
            await Eventually(() => db.Segments(second).Count == 3 && db.ActiveJobs().Count == 0);
            Assert.NotEqual(JobKind.Summarize, db.LatestJob(second)!.Kind);
            settings.NotifyKeysChanged();
            Assert.True(settings.SummarizerReady);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Single(finished, f => f.Kind == JobKind.Summarize);
        // 統計：原本的失敗次數照舊，另外記種類和整理工具（R47）
        var preview = JsonNode.Parse(usage.PreviewJson())!;
        Assert.Equal(1, (int)preview["errors"]!["summarize"]!);
        Assert.Equal(1, (int)preview["errorDetail"]!["summarize"]!["keyRejected"]!);
        Assert.Equal(1, (int)preview["errorDetail"]!["summarizeProvider"]!["api"]!);
    }

    [Fact]
    public async Task NoSummarizerSetUpOnlyTranscribes()
    {
        // 沒選過整理工具、也沒有 claude、codex（R35.1）：轉錄照常，不排整理、校正、猜說話者，也不會失敗
        var settings = AppSettings.InMemory();
        var (runner, _, _) = Runner(settings);
        var source = Path.Combine(home.Path, "會議.wav");
        WriteWav(source, 1, 9);
        var id = Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
        var finished = new List<(JobKind Kind, Exception? Error)>();
        runner.Finished += (job, error) => { lock (finished) finished.Add((job.Kind, error)); };
        runner.Start();
        try
        {
            await Eventually(() => db.Segments(id).Count == 3 && db.ActiveJobs().Count == 0);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.DoesNotContain(finished, f => f.Kind is JobKind.Summarize or JobKind.Correct or JobKind.NameSpeakers);
        Assert.All(finished, f => Assert.Null(f.Error));
        Assert.Contains(finished, f => f.Kind == JobKind.Transcribe);
        Assert.Null(db.Meeting(id)!.Notes);
    }

    /// <summary>剩餘時間（M§36.3）：在伺服器上排隊、等伺服器時沒有，也不顯示百分比；排完隊從開始轉的時候算</summary>
    [Fact]
    public void RemainingSkipsServerQueue()
    {
        var running = new RunningJob(new Job { Id = 1, MeetingId = 1, Kind = JobKind.Transcribe }) { Progress = 0.1 };
        // 伺服器上排隊：進度停在 0.1，不顯示百分比、沒有剩餘時間
        running.Server = new ServerNote("", Queued: true);
        Assert.Null(running.ShownProgress);
        Assert.Null(running.Remaining);
        running.Server = new ServerNote("拾音雲端忙碌中，30 秒後自動再試", Waiting: true);
        Assert.Null(running.Remaining);
        // 開始轉了一分鐘、走到 0.5：剩下 0.5 ÷（0.4 ÷ 60 秒）＝ 75 秒，排隊的時間不算
        running.Server = new ServerNote("");
        running.EstimateFrom = (DateTime.UtcNow.AddSeconds(-60), 0.1);
        running.Progress = 0.5;
        Assert.Equal(0.5, running.ShownProgress);
        Assert.InRange(running.Remaining!.Value.TotalSeconds, 74, 76);
    }
}
