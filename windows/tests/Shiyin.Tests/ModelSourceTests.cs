using System.Net;
using System.Security.Cryptography;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 模型的下載來源（R157、M§132、design-windows §11.79）：網址對應、設定值、連線錯誤的分類、要不要提示改用鏡像，
/// 換來源時下載中、失敗、暫停的模型各自怎麼做。網址的例子同 Mac 的單元測試
/// </summary>
public sealed class ModelSourceTests : IDisposable
{
    readonly TempHome home = new();
    readonly ShiyinPaths paths;

    public ModelSourceTests()
    {
        paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
    }

    public void Dispose() => home.Dispose();

    /// <summary>「下載來源」平常不出現（R181.10，例子同 Mac 的 testShowsPicker）</summary>
    [Theory]
    [InlineData(ModelSource.HuggingFace, false, false)]
    [InlineData(ModelSource.HuggingFace, true, true)]
    [InlineData(ModelSource.Mirror, false, true)]
    [InlineData(ModelSource.Mirror, true, true)]
    public void ShowsPicker(string source, bool connectivityFailed, bool shown) => Assert.Equal(shown, ModelSource.ShowsPicker(source, connectivityFailed));

    // MARK: 網址、設定

    [Fact]
    public void MirrorReplacesOnlyTheHuggingFaceHost()
    {
        const string official = "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base-q5_1.bin";
        Assert.Equal("https://hf-mirror.com/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base-q5_1.bin",
            ModelSource.Url(official, ModelSource.Mirror));
        // GitHub 的不換；只換完全符合 https://huggingface.co/ 開頭的（長得像的主機、http 都不換）
        foreach (var other in new[]
                 {
                     "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx",
                     "https://huggingface.co.evil.com/x",
                     "http://huggingface.co/x",
                     "https://huggingface.com/x",
                     "https://hf-mirror.com/x",
                 })
            Assert.Equal(other, ModelSource.Url(other, ModelSource.Mirror));
        // 來源是 Hugging Face（或不認得的值）時全部不變
        foreach (var source in new[] { ModelSource.HuggingFace, "", "xyz" })
        {
            Assert.Equal(official, ModelSource.Url(official, source));
            Assert.Equal("https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx",
                ModelSource.Url("https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx", source));
        }
    }

    [Fact]
    public void SettingDefaultsToHuggingFace()
    {
        Assert.Equal("modelDownloadSource", AppSettings.ModelDownloadSourceKey);   // 鍵同 Mac
        Assert.Equal(ModelSource.HuggingFace, ModelSource.Parse(null));
        Assert.Equal(ModelSource.HuggingFace, ModelSource.Parse(""));
        Assert.Equal(ModelSource.HuggingFace, ModelSource.Parse("xyz"));
        Assert.Equal(ModelSource.HuggingFace, ModelSource.Parse("HF-MIRROR"));
        Assert.Equal(ModelSource.Mirror, ModelSource.Parse("hf-mirror"));

        var file = Path.Combine(home.Path, "settings.json");
        var settings = AppSettings.Load(file);
        Assert.Equal(ModelSource.HuggingFace, settings.ModelDownloadSource);
        foreach (var value in new[] { "", "xyz" })
        {
            settings.Set(AppSettings.ModelDownloadSourceKey, value);
            Assert.Equal(ModelSource.HuggingFace, settings.ModelDownloadSource);
        }
        settings.Set(AppSettings.ModelDownloadSourceKey, ModelSource.Mirror);
        Assert.Equal(ModelSource.Mirror, AppSettings.Load(file).ModelDownloadSource);
        // 啟動參數（--set modelDownloadSource=hf-mirror）只在這次有效
        File.Delete(file);
        var overridden = AppSettings.Load(file, AppSettings.ParseOverrides(["--set", "modelDownloadSource=hf-mirror"]));
        Assert.Equal(ModelSource.Mirror, overridden.ModelDownloadSource);
        Assert.Equal(ModelSource.HuggingFace, AppSettings.Load(file).ModelDownloadSource);
    }

    [Fact]
    public void EveryHuggingFaceFileInTheCatalogHasAMirrorUrl()
    {
        var mirrored = 0;
        foreach (var model in Enum.GetValues<ModelStore.Model>())
            foreach (var file in ModelStore.Info(model).Files)
            {
                var url = ModelSource.Url(file.Url, ModelSource.Mirror);
                if (file.Url.StartsWith("https://huggingface.co/", StringComparison.Ordinal))
                {
                    Assert.StartsWith("https://hf-mirror.com/", url);
                    Assert.Equal(new Uri(file.Url).PathAndQuery, new Uri(url).PathAndQuery);
                    Assert.True(ModelSource.Mirrored(file.Url));
                    mirrored++;
                }
                else
                {
                    // GitHub 的元件（Silero VAD、顯示卡加速、llama.cpp）不換
                    Assert.StartsWith("https://github.com/", file.Url);
                    Assert.Equal(file.Url, url);
                    Assert.False(ModelSource.Mirrored(file.Url));
                }
                Assert.Equal(file.Url, ModelSource.Url(file.Url, ModelSource.HuggingFace));
            }
        // 至少有 Breeze、turbo、語言偵測、SenseVoice 兩個、說話者辨識兩個、Qwen 兩個
        Assert.True(mirrored >= 9, $"{mirrored}");
    }

    // MARK: 連線錯誤、提示

    [Fact]
    public async Task ConnectivityErrors()
    {
        Assert.True(ModelSource.IsConnectivityError(new HttpRequestException(HttpRequestError.NameResolutionError, "dns")));
        Assert.True(ModelSource.IsConnectivityError(new HttpRequestException(HttpRequestError.ConnectionError, "refused")));
        Assert.True(ModelSource.IsConnectivityError(new HttpRequestException(HttpRequestError.SecureConnectionError, "tls")));
        // 逾時（HttpClient 的逾時帶 TimeoutException；不是從取消的 token 來的）
        Assert.True(ModelSource.IsConnectivityError(new TaskCanceledException("timeout", new TimeoutException())));
        Assert.True(ModelSource.IsConnectivityError(new OperationCanceledException("timeout")));

        // 使用者取消的不算
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.False(ModelSource.IsConnectivityError(new OperationCanceledException(cts.Token)));
        Assert.False(ModelSource.IsConnectivityError(new TaskCanceledException("canceled", null, cts.Token)));
        // 伺服器回錯誤、連線中途斷掉、寫檔失敗、其他錯誤不算
        Assert.False(ModelSource.IsConnectivityError(new HttpRequestException("404", null, HttpStatusCode.NotFound)));
        Assert.False(ModelSource.IsConnectivityError(new HttpRequestException("x")));
        Assert.False(ModelSource.IsConnectivityError(new HttpRequestException(HttpRequestError.ResponseEnded, "ended")));
        Assert.False(ModelSource.IsConnectivityError(new HttpRequestException(HttpRequestError.InvalidResponse, "bad")));
        Assert.False(ModelSource.IsConnectivityError(new IOException("disk full")));
        Assert.False(ModelSource.IsConnectivityError(new InvalidOperationException()));

        // 真的 HttpClient：連不上的埠、逾時
        using var http = new HttpClient();
        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(NowhereUrl));
        Assert.True(ModelSource.IsConnectivityError(refused), refused.HttpRequestError.ToString());
        using var server = new TestServer();
        server.Handle = async c => { await Task.Delay(3000); c.Response.Close(); };
        using var slow = new HttpClient { Timeout = TimeSpan.FromMilliseconds(200) };
        var timeout = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow.GetAsync(server.Url + "/x"));
        Assert.True(ModelSource.IsConnectivityError(timeout));
        // 使用者取消同一個要求：不算
        using var user = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => http.GetAsync(server.Url + "/x", user.Token));
        Assert.False(ModelSource.IsConnectivityError(canceled));
    }

    [Fact]
    public void SuggestsMirrorOnlyForUnreachableHuggingFaceInChina()
    {
        // 來源、最近一次是不是連不上、簡體介面、地區 → 要不要提示
        (string Source, bool Failed, bool Simplified, string? Region, bool Expected)[] cases =
        [
            (ModelSource.HuggingFace, true, true, "TW", true),
            (ModelSource.HuggingFace, true, false, "CN", true),
            (ModelSource.HuggingFace, true, true, "CN", true),
            (ModelSource.HuggingFace, true, false, "cn", true),
            (ModelSource.HuggingFace, true, false, "TW", false),
            (ModelSource.HuggingFace, true, false, "HK", false),
            (ModelSource.HuggingFace, true, false, null, false),
            (ModelSource.HuggingFace, false, true, "CN", false),
            (ModelSource.Mirror, true, true, "CN", false),
            (ModelSource.Mirror, false, false, "TW", false),
            ("", true, true, "TW", true),      // 沒有值是 Hugging Face
            ("xyz", true, false, "CN", true),
        ];
        foreach (var (source, failed, simplified, region, expected) in cases)
            Assert.True(expected == ModelSource.SuggestsMirror(source, failed, simplified, region), $"{source} {failed} {simplified} {region}");
    }

    // MARK: 換來源

    static byte[] Bytes(int n, int seed) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }
    static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    /// <summary>假的網路：記下每個要求（網址、Range），照主機回應</summary>
    sealed class FakeNetwork(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        readonly List<(string Url, string? Range)> requests = [];
        public List<(string Url, string? Range)> Requests { get { lock (requests) return [.. requests]; } }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (requests) requests.Add((request.RequestUri!.ToString(), request.Headers.Range?.ToString()));
            return respond(request, cancellationToken);
        }
    }

    /// <summary>慢慢給資料的串流（每 4 KB 等 10 毫秒），取消時馬上停</summary>
    sealed class SlowStream(byte[] data) : Stream
    {
        int position;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(10, cancellationToken);
            var n = Math.Min(Math.Min(buffer.Length, 4096), data.Length - position);
            data.AsMemory(position, n).CopyTo(buffer);
            position += n;
            return n;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, default).GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    static HttpResponseMessage Serve(byte[] data, HttpRequestMessage request)
    {
        var start = (int)(request.Headers.Range?.Ranges.First().From ?? 0);
        var response = new HttpResponseMessage(start > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(data, start, data.Length - start),
        };
        return response;
    }

    static async Task<ModelStore.State> WaitFor(ModelStore store, ModelStore.Model model, Func<ModelStore.State, bool> done)
    {
        var state = store.StateOf(model);
        await Eventually(() => done(state = store.StateOf(model)));
        return state;
    }

    [Fact]
    public async Task SourceChangedRestartsDownloadingAndFailedFromTheMirror()
    {
        const string repo = "https://huggingface.co/test/models/resolve/0123456789abcdef";
        var breeze = Bytes(1_000_000, 1);       // 下載中（Hugging Face 很慢）
        var detection = Bytes(20_000, 2);       // 連不上 Hugging Face，失敗
        var japanese = Bytes(30_000, 3);        // 暫停
        var github = Bytes(10_000, 4);          // GitHub 的元件，失敗
        var debug = Bytes(8_000, 5);            // DEBUG 的 modelurl
        var data = new Dictionary<string, byte[]>
        {
            ["/test/models/resolve/0123456789abcdef/breeze.bin"] = breeze,
            ["/test/models/resolve/0123456789abcdef/detection.bin"] = detection,
            ["/test/models/resolve/0123456789abcdef/japanese.bin"] = japanese,
            ["/test/models/resolve/0123456789abcdef/diarization.bin"] = debug,
            ["/test/pack/releases/download/v1/pack.bin"] = github,
        };
        var network = new FakeNetwork((request, cancel) =>
        {
            var uri = request.RequestUri!;
            var body = data[uri.AbsolutePath];
            return uri.Host switch
            {
                // 只有 Breeze 連得上 Hugging Face（很慢），其他的連不上
                "huggingface.co" when body == breeze => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SlowStream(breeze)) }),
                "huggingface.co" or "github.com" => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ConnectionError, "unreachable")),
                _ => Task.FromResult(Serve(body, request)),
            };
        });
        using var http = new HttpClient(network);
        var catalog = OfflineModels(new Dictionary<ModelStore.Model, ModelStore.ModelInfo>
        {
            [ModelStore.Model.Breeze] = new("breeze", [new("breeze.bin", $"{repo}/breeze.bin", breeze.Length, Sha(breeze))]),
            [ModelStore.Model.LanguageDetection] = new("detection", [new("detection.bin", $"{repo}/detection.bin", detection.Length, Sha(detection))]),
            [ModelStore.Model.Japanese] = new("japanese", [new("japanese.bin", $"{repo}/japanese.bin", japanese.Length, Sha(japanese))]),
            [ModelStore.Model.GpuVulkan] = new("pack", [new("pack.bin", "https://github.com/test/pack/releases/download/v1/pack.bin", github.Length, Sha(github))]),
            [ModelStore.Model.Diarization] = new("diarization", [new("diarization.bin", $"{repo}/diarization.bin", debug.Length, Sha(debug))]),
        });
        // 暫停的：留著一半的 .part
        File.WriteAllBytes(Path.Combine(paths.Models, ".japanese.bin.part"), japanese[..5_000]);
        var store = new ModelStore(paths.Models, http, catalog);
        Assert.IsType<ModelStore.State.Paused>(store.StateOf(ModelStore.Model.Japanese));

        // Hugging Face 連不上：失敗、記下是連線的問題（簡體介面時會提示改用鏡像）
        store.Start(ModelStore.Model.GpuVulkan);
        Assert.IsType<ModelStore.State.Failed>(await WaitFor(store, ModelStore.Model.GpuVulkan, s => s is not ModelStore.State.Downloading));
        store.Start(ModelStore.Model.LanguageDetection);
        Assert.IsType<ModelStore.State.Failed>(await WaitFor(store, ModelStore.Model.LanguageDetection, s => s is not ModelStore.State.Downloading));
        Assert.True(store.ConnectivityFailed);
        Assert.True(ModelSource.SuggestsMirror(ModelSource.HuggingFace, store.ConnectivityFailed, simplified: true, region: "TW"));

        // Breeze 正在從 Hugging Face 下載
        store.Start(ModelStore.Model.Breeze);
        await WaitFor(store, ModelStore.Model.Breeze, s => s is ModelStore.State.Downloading { Received: > 20_000 });

        // 換成鏡像
        store.Source = () => ModelSource.Mirror;
        store.SourceChanged();
        Assert.False(store.ConnectivityFailed);
        var breezeState = await WaitFor(store, ModelStore.Model.Breeze, s => s is ModelStore.State.Installed or ModelStore.State.Failed);
        Assert.True(breezeState is ModelStore.State.Installed, breezeState.ToString());
        var detectionState = await WaitFor(store, ModelStore.Model.LanguageDetection, s => s is ModelStore.State.Installed or ModelStore.State.Failed);
        Assert.True(detectionState is ModelStore.State.Installed, detectionState.ToString());
        Assert.Equal(breeze, File.ReadAllBytes(Path.Combine(paths.Models, "breeze.bin")));
        Assert.Equal(detection, File.ReadAllBytes(Path.Combine(paths.Models, "detection.bin")));

        var requests = network.Requests;
        // 下載中的：.part 留著，從鏡像用 Range 接著下載
        var resumed = Assert.Single(requests, r => r.Url == "https://hf-mirror.com/test/models/resolve/0123456789abcdef/breeze.bin");
        Assert.Matches(@"^bytes=[1-9]\d*-$", resumed.Range);
        // 失敗的：從鏡像重新開始
        Assert.Contains(requests, r => r.Url == "https://hf-mirror.com/test/models/resolve/0123456789abcdef/detection.bin");
        // 暫停的維持暫停、沒有發出要求
        Assert.IsType<ModelStore.State.Paused>(store.StateOf(ModelStore.Model.Japanese));
        Assert.DoesNotContain(requests, r => r.Url.EndsWith("/japanese.bin"));
        // GitHub 的元件換來源也一樣：失敗的不重新開始
        Assert.IsType<ModelStore.State.Failed>(store.StateOf(ModelStore.Model.GpuVulkan));
        Assert.Single(requests, r => r.Url.EndsWith("/pack.bin"));
        // 沒下載過的不動
        Assert.IsType<ModelStore.State.Missing>(store.StateOf(ModelStore.Model.Diarization));
        Assert.DoesNotContain(requests, r => r.Url.EndsWith("/diarization.bin"));

        // 暫停的之後按「繼續下載」：從鏡像用 Range 接著下載
        store.Start(ModelStore.Model.Japanese);
        Assert.IsType<ModelStore.State.Installed>(await WaitFor(store, ModelStore.Model.Japanese, s => s is ModelStore.State.Installed or ModelStore.State.Failed));
        Assert.Contains(network.Requests, r => r.Url == "https://hf-mirror.com/test/models/resolve/0123456789abcdef/japanese.bin" && r.Range == "bytes=5000-");
        Assert.Equal(japanese, File.ReadAllBytes(Path.Combine(paths.Models, "japanese.bin")));

        // DEBUG 的 modelurl 優先（不換成鏡像）
        store.DebugUrls[ModelStore.Model.Diarization] = "https://debug.test/test/models/resolve/0123456789abcdef/diarization.bin";
        store.Start(ModelStore.Model.Diarization);
        Assert.IsType<ModelStore.State.Installed>(await WaitFor(store, ModelStore.Model.Diarization, s => s is ModelStore.State.Installed or ModelStore.State.Failed));
        Assert.Contains(network.Requests, r => r.Url.StartsWith("https://debug.test/"));
        Assert.DoesNotContain(network.Requests, r => r.Url.EndsWith("/diarization.bin") && !r.Url.StartsWith("https://debug.test/"));
    }

    [Fact]
    public async Task ConnectivityFailedFollowsTheLastFailure()
    {
        var good = Bytes(5_000, 7);
        var network = new FakeNetwork((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/unreachable.bin" => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.NameResolutionError, "dns")),
            "/missing.bin" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
            _ => Task.FromResult(Serve(good, request)),
        });
        using var http = new HttpClient(network);
        var catalog = OfflineModels(new Dictionary<ModelStore.Model, ModelStore.ModelInfo>
        {
            [ModelStore.Model.Breeze] = new("unreachable", [new("unreachable.bin", "https://huggingface.co/unreachable.bin", good.Length, Sha(good))]),
            [ModelStore.Model.Japanese] = new("missing", [new("missing.bin", "https://huggingface.co/missing.bin", good.Length, Sha(good))]),
            [ModelStore.Model.LanguageDetection] = new("good", [new("good.bin", "https://huggingface.co/good.bin", good.Length, Sha(good))]),
        });
        var store = new ModelStore(paths.Models, http, catalog);
        Assert.False(store.ConnectivityFailed);
        store.Start(ModelStore.Model.Breeze);
        await WaitFor(store, ModelStore.Model.Breeze, s => s is ModelStore.State.Failed);
        Assert.True(store.ConnectivityFailed);
        // 伺服器回錯誤（連得上）：不算
        store.Start(ModelStore.Model.Japanese);
        Assert.Contains("HTTP 404", Assert.IsType<ModelStore.State.Failed>(await WaitFor(store, ModelStore.Model.Japanese, s => s is ModelStore.State.Failed)).Message);
        Assert.False(store.ConnectivityFailed);
        store.Delete(ModelStore.Model.Breeze);
        store.Start(ModelStore.Model.Breeze);
        await WaitFor(store, ModelStore.Model.Breeze, s => s is ModelStore.State.Failed);
        Assert.True(store.ConnectivityFailed);
        // 有模型下載成功：清掉
        store.Start(ModelStore.Model.LanguageDetection);
        await WaitFor(store, ModelStore.Model.LanguageDetection, s => s is ModelStore.State.Installed);
        Assert.False(store.ConnectivityFailed);
    }
}
