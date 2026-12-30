using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Notes;
using Shiyin.Text;
using Xunit;

namespace Shiyin.Tests;

/// <summary>整理工具（design-windows §10、R17）：小工具跟 Mac 相同；請求的格式、重試、取消用假伺服器測</summary>
public sealed class LLMTests : IDisposable
{
    static IEnumerable<JsonElement> Items(string path) => Golden.ExpectedJson(path).EnumerateArray();

    [Fact]
    public void HelpersMatchMac()
    {
        foreach (var item in Items("util/openai-url.json"))
        {
            var text = item.Str("text")!;
            var normalized = OpenAICompatibleApi.NormalizedText(text);
            Assert.Equal(item.Str("normalized"), normalized);
            if (normalized is not null) Assert.Equal(item.Bool("isLocal"), OpenAICompatibleApi.IsLocal(OpenAICompatibleApi.Normalized(text)!));
        }
        foreach (var item in Items("util/extract-json.json"))
            Assert.Equal(item.Str("json"), OpenAICompatibleApi.ExtractJson(item.Str("text")!));
    }

    // MARK: 假伺服器

    sealed record Captured(string Method, string Path, Dictionary<string, string> Headers, JsonNode? Body);

    sealed class FakeServer : IDisposable
    {
        readonly HttpListener listener = new();
        public string Url { get; }
        public ConcurrentQueue<Captured> Requests { get; } = new();
        public Func<Captured, (int Status, string Body, Dictionary<string, string>? Headers)> Respond { get; set; } = _ => (200, "{}", null);

        public FakeServer()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            Url = $"http://127.0.0.1:{port}";
            listener.Prefixes.Add(Url + "/");
            listener.Start();
            _ = Loop();
        }

        async Task Loop()
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); } catch { return; }
                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                var text = await reader.ReadToEndAsync();
                var headers = context.Request.Headers.AllKeys.Where(k => k is not null).ToDictionary(k => k!.ToLowerInvariant(), k => context.Request.Headers[k]!);
                var captured = new Captured(context.Request.HttpMethod, context.Request.Url!.PathAndQuery, headers, text.Length > 0 ? JsonNode.Parse(text) : null);
                Requests.Enqueue(captured);
                var (status, body, extra) = Respond(captured);
                context.Response.StatusCode = status;
                if (extra is not null) foreach (var (k, v) in extra) context.Response.Headers[k] = v;
                var bytes = Encoding.UTF8.GetBytes(body);
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        public void Dispose() => listener.Stop();
    }

    sealed class MemoryKeys(Dictionary<string, string> keys) : IKeyStore
    {
        public string? Read(string account) => keys.GetValueOrDefault(account);
        public bool Exists(string account) => keys.ContainsKey(account);
    }

    sealed class NoTools : IToolLocator
    {
        public ToolCommand? Find(string name) => null;
    }

    readonly FakeServer server = new();
    readonly HttpClient http = new();
    /// <summary>每個測試 30 秒：送給假伺服器的請求都帶這個，假伺服器沒回應時是這個測試失敗，不是卡到整理工具自己的逾時（幾分鐘）</summary>
    readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
    CancellationToken Deadline => deadline.Token;

    public void Dispose()
    {
        server.Dispose();
        http.Dispose();
        deadline.Dispose();
    }

    LLMClient Client(Dictionary<string, string>? keys = null)
    {
        var client = new LLMClient(new MemoryKeys(keys ?? new() { ["anthropic"] = "sk-ant-test", ["openai"] = "sk-test", ["gemini"] = "g-test", ["openaiCompatible"] = "c-test" }),
            new NoTools(), new ProcessRunner(), http);
        client.BaseUrlOverrides[LLMProvider.Anthropic] = server.Url;
        client.BaseUrlOverrides[LLMProvider.OpenAI] = server.Url;
        client.BaseUrlOverrides[LLMProvider.Gemini] = server.Url;
        client.CompatibleBaseUrl = () => server.Url + "/v1/";
        return client;
    }

    static readonly string NotesJson = """{"title":"t","summary":[{"text":"s","time":"00:05"}],"decisions":[],"actionItems":[],"openQuestions":[],"topics":[],"custom":[],"reviewItems":[]}""";

    static string Reply(Captured c) => c.Path switch
    {
        "/v1/messages" => new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["input"] = JsonNode.Parse(NotesJson) }) }.ToJsonString(),
        "/v1/responses" => new JsonObject { ["output"] = new JsonArray(new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = NotesJson }) }) }.ToJsonString(),
        "/v1beta/interactions" => new JsonObject { ["status"] = "completed", ["steps"] = new JsonArray(
            new JsonObject { ["type"] = "thought", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "thinking" }) },
            new JsonObject { ["type"] = "model_output", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = NotesJson }) }) }.ToJsonString(),
        _ => new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["finish_reason"] = "stop", ["message"] = new JsonObject { ["content"] = "```json\n" + NotesJson + "\n```" } }) }.ToJsonString(),
    };

    /// <summary>四種 API 送出的請求：路徑、header、body 的結構跟 Mac 的程式一樣（M§19.5）</summary>
    [Fact]
    public async Task RequestsHaveTheSameShapeAsMac()
    {
        server.Respond = c => (200, Reply(c), null);
        var client = Client();
        var format = OutputFormat.MeetingNotes;
        foreach (var provider in new[] { LLMProvider.Anthropic, LLMProvider.OpenAI, LLMProvider.Gemini, LLMProvider.OpenAICompatible })
        {
            var model = provider == LLMProvider.OpenAICompatible ? "llama" : "";
            var notes = await client.Generate(provider, model, "SYSTEM", "PROMPT", Deadline);
            Assert.Equal("t", notes.Title);
        }
        var requests = server.Requests.ToList();
        Assert.Equal(4, requests.Count);
        var schema = JsonNode.Parse(format.Schema);

        var anthropic = requests[0];
        Assert.Equal(("POST", "/v1/messages"), (anthropic.Method, anthropic.Path));
        Assert.Equal("sk-ant-test", anthropic.Headers["x-api-key"]);
        Assert.Equal("2023-06-01", anthropic.Headers["anthropic-version"]);
        Assert.StartsWith("application/json", anthropic.Headers["content-type"]);
        Same(new JsonObject
        {
            ["model"] = "claude-sonnet-5-5", ["max_tokens"] = 16000, ["system"] = "SYSTEM",
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "PROMPT" }),
            ["tools"] = new JsonArray(new JsonObject { ["name"] = "save_meeting_notes", ["description"] = "儲存整理好的會議紀錄", ["input_schema"] = schema!.DeepClone() }),
            ["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = "save_meeting_notes" },
        }, anthropic.Body);

        var openai = requests[1];
        Assert.Equal(("POST", "/v1/responses"), (openai.Method, openai.Path));
        Assert.Equal("Bearer sk-test", openai.Headers["authorization"]);
        Same(new JsonObject
        {
            ["model"] = "gpt-5", ["instructions"] = "SYSTEM", ["input"] = "PROMPT",
            ["text"] = new JsonObject { ["format"] = new JsonObject { ["type"] = "json_schema", ["name"] = "save_meeting_notes", ["schema"] = schema.DeepClone(), ["strict"] = true } },
        }, openai.Body);

        var gemini = requests[2];
        Assert.Equal(("POST", "/v1beta/interactions"), (gemini.Method, gemini.Path));
        Assert.Equal("g-test", gemini.Headers["x-goog-api-key"]);
        Same(new JsonObject
        {
            ["model"] = "gemini-3.8-flash", ["system_instruction"] = "SYSTEM", ["input"] = "PROMPT",
            ["response_format"] = new JsonObject { ["type"] = "text", ["mime_type"] = "application/json", ["schema"] = schema.DeepClone() },
            ["store"] = false,
        }, gemini.Body);

        var compatible = requests[3];
        Assert.Equal(("POST", "/v1/chat/completions"), (compatible.Method, compatible.Path));
        Assert.Equal("Bearer c-test", compatible.Headers["authorization"]);
        Same(new JsonObject
        {
            ["model"] = "llama",
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = "SYSTEM" }, new JsonObject { ["role"] = "user", ["content"] = "PROMPT" }),
            ["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "save_meeting_notes", ["schema"] = schema.DeepClone(), ["strict"] = true } },
        }, compatible.Body);
    }

    /// <summary>Mac 實際送出的請求（Mac 的 DEBUG 版接假伺服器錄下來的，shared/golden/expected/llm/mac-requests.jsonl）：
    /// Windows 用同樣的提示詞、模型送出，body 解析後要完全相同（W1.7）</summary>
    [Fact]
    public async Task SameBodiesAsMacRequests()
    {
        server.Respond = c => (200, Reply(c), null);
        var client = Client();
        var lines = File.ReadAllLines(Path.Combine(Golden.Root, "expected", "llm", "mac-requests.jsonl")).Where(l => l.Length > 0).ToList();
        Assert.Equal(4, lines.Count);
        foreach (var line in lines)
        {
            var mac = JsonNode.Parse(line)!;
            var body = mac["body"]!;
            var path = mac["path"]!.GetValue<string>();
            var before = server.Requests.Count;
            switch (path)
            {
                case "/v1/messages":
                    await client.Generate(LLMProvider.Anthropic, body["model"]!.GetValue<string>(), body["system"]!.GetValue<string>(),
                        body["messages"]![0]!["content"]!.GetValue<string>(), Deadline);
                    break;
                case "/v1/responses":
                    await client.Generate(LLMProvider.OpenAI, body["model"]!.GetValue<string>(), body["instructions"]!.GetValue<string>(),
                        body["input"]!.GetValue<string>(), Deadline);
                    break;
                case "/v1beta/interactions":
                    await client.Generate(LLMProvider.Gemini, body["model"]!.GetValue<string>(), body["system_instruction"]!.GetValue<string>(),
                        body["input"]!.GetValue<string>(), Deadline);
                    break;
                default:
                    await client.Generate(LLMProvider.OpenAICompatible, body["model"]!.GetValue<string>(), body["messages"]![0]!["content"]!.GetValue<string>(),
                        body["messages"]![1]!["content"]!.GetValue<string>(), Deadline);
                    break;
            }
            var sent = server.Requests.ToList()[before];
            Assert.Equal(mac["method"]!.GetValue<string>(), sent.Method);
            Assert.Equal(path, sent.Path);
            Same(body, sent.Body);
            foreach (var header in new[] { "x-api-key", "authorization", "anthropic-version", "x-goog-api-key" })
                Assert.Equal(mac["headers"]?[header] is not null, sent.Headers.ContainsKey(header));
        }
    }

    static void Same(JsonNode expected, JsonNode? actual) =>
        Golden.SameJson(JsonDocument.Parse(expected.ToJsonString()).RootElement, JsonDocument.Parse(actual!.ToJsonString()).RootElement, "body");

    /// <summary>json_schema 被拒絕：退回 JSON 模式，schema 放進系統提示詞（D24）</summary>
    [Fact]
    public async Task CompatibleFallsBackToJsonMode()
    {
        server.Respond = c => (c.Body?["response_format"]?["type"]?.GetValue<string>() == "json_schema"
            ? (400, """{"error":{"message":"response_format json_schema is not supported"}}""", null)
            : (200, Reply(c), null));
        var json = await Client().GenerateJson(LLMProvider.OpenAICompatible, "m", "SYS", "P", SpeakerNaming.Format, Deadline);
        Assert.Equal(NotesJson, json);
        var second = server.Requests.Last();
        Assert.Equal("json_object", second.Body!["response_format"]!["type"]!.GetValue<string>());
        Assert.Equal("SYS\n\nRespond with only a JSON object that matches this JSON schema, with no other text:\n" + SpeakerNaming.JsonSchema,
            second.Body["messages"]![0]!["content"]!.GetValue<string>());
    }

    /// <summary>503 重試後成功（retry-after 照它的、有上限）；401、沒有額度的 429 不重試（R20.5、R150）</summary>
    [Fact]
    public async Task RetriesTemporaryErrors()
    {
        ApiRequest.RetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero];
        ApiRequest.MaxRetryAfterSeconds = 0.05;
        try
        {
            var calls = 0;
            server.Respond = c => Interlocked.Increment(ref calls) == 1 ? (503, "{}", new() { ["retry-after"] = "1" }) : (200, Reply(c), null);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await Client().Generate(LLMProvider.Anthropic, "", "S", "P", Deadline);
            Assert.Equal(2, calls);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(0.9), $"retry-after 沒有照上限，等了 {watch.Elapsed}");

            calls = 0;
            server.Respond = _ => { Interlocked.Increment(ref calls); return (401, """{"error":{"message":"invalid x-api-key"}}""", null); };
            var e = await Assert.ThrowsAsync<LLMException>(() => Client().Generate(LLMProvider.Anthropic, "", "S", "P", Deadline));
            Assert.Equal(1, calls);
            Assert.Contains("HTTP 401", e.Message);
            Assert.Contains("（API key 錯誤或已失效）", e.Message);
            Assert.Equal("LLMError.rejected", e.LogSummary);   // 設定問題（M§34.4）

            calls = 0;
            server.Respond = _ => { Interlocked.Increment(ref calls); return (429, """{"error":{"message":"x","type":"insufficient_quota"}}""", null); };
            e = await Assert.ThrowsAsync<LLMException>(() => Client().Generate(LLMProvider.Anthropic, "", "S", "P", Deadline));
            Assert.Equal(1, calls);
            Assert.Contains("（帳戶沒有額度，要到服務的網站加值）", e.Message);
            Assert.Equal("LLMError.limited", e.LogSummary);   // 用量上限不是設定問題（M§34.4）
        }
        finally
        {
            ApiRequest.RetryDelays = DefaultRetryDelays;
            ApiRequest.MaxRetryAfterSeconds = 60;
        }
    }

    // MARK: 伺服器忙時的重試（R150、M§125.3）：假的 HttpMessageHandler，請求數同 Mac 的 APIRequestTests

    static readonly TimeSpan[] DefaultRetryDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];

    /// <summary>照順序回 replies 裡的狀態碼和內容（用完了回最後一個），記下收到幾個請求</summary>
    sealed class ScriptedHandler(params (int Status, string Body)[] replies) : HttpMessageHandler
    {
        public int Requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var (status, body) = replies[Math.Min(Interlocked.Increment(ref Requests), replies.Length) - 1];
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    static async Task<(JsonObject? Result, LLMException? Error, int Requests)> FetchWith(params (int, string)[] replies)
    {
        var handler = new ScriptedHandler(replies);
        using var client = new HttpClient(handler);
        ApiRequest.RetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero];
        try
        {
            var result = await ApiRequest.Send(client, () => new HttpRequestMessage(HttpMethod.Post, "http://api.test/v1/messages"), "Anthropic", CancellationToken.None);
            return (result, null, handler.Requests);
        }
        catch (LLMException e) { return (null, e, handler.Requests); }
        finally { ApiRequest.RetryDelays = DefaultRetryDelays; }
    }

    static (int, string) Busy(int status, int n) => (status, new JsonObject { ["error"] = new JsonObject { ["message"] = $"busy {n}" } }.ToJsonString());

    /// <summary>串流的請求伺服器忙時同 Fetch：預設重試 3 次；公司的伺服器、拾音雲端（maxBusyRetries: 1）只重試一次（2026-12-15 code review）</summary>
    [Fact]
    public async Task StreamBusyRetriesFollowTheLimit()
    {
        ApiRequest.RetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero];
        try
        {
            foreach (var (limit, expected) in new[] { ((int?)null, 4), (1, 2) })
            {
                var handler = new ScriptedHandler(Busy(503, 1));
                using var client = new HttpClient(handler);
                var response = await ApiRequest.Stream(client, () => new HttpRequestMessage(HttpMethod.Post, "http://api.test/v1/chat/completions"), "Test", _ => { },
                    CancellationToken.None, allowErrors: true, maxBusyRetries: limit);
                Assert.Equal(503, response!.Status);
                Assert.Equal(expected, handler.Requests);
            }
        }
        finally { ApiRequest.RetryDelays = DefaultRetryDelays; }
    }

    [Fact]
    public async Task BusyServerRetriesThreeTimes()
    {
        // 503 三次後成功：共 4 個請求
        var (result, error, requests) = await FetchWith(Busy(503, 1), Busy(503, 2), Busy(503, 3), (200, """{"ok":true}"""));
        Assert.Null(error);
        Assert.True((bool)result!["ok"]!);
        Assert.Equal(4, requests);
        // 503 四次：放棄，丟第 4 個的錯誤，共 4 個請求
        (_, error, requests) = await FetchWith(Busy(503, 1), Busy(503, 2), Busy(503, 3), Busy(503, 4), (200, "{}"));
        Assert.Equal(4, requests);
        Assert.Contains("HTTP 503", error!.Message);
        Assert.Contains("busy 4", error.Message);
        // Anthropic 的 529（伺服器過載，R150.2）也重試
        (_, error, requests) = await FetchWith(Busy(529, 1), (200, "{}"));
        Assert.Null(error);
        Assert.Equal(2, requests);
        // 短時間用太多的 429 重試；沒有額度的 429 不重試（1 個請求）
        (_, error, requests) = await FetchWith((429, """{"error":{"message":"Rate limit reached"}}"""), (200, "{}"));
        Assert.Null(error);
        Assert.Equal(2, requests);
        (_, error, requests) = await FetchWith((429, """{"error":{"message":"x","code":"insufficient_quota"}}"""), (200, "{}"));
        Assert.Equal(1, requests);
        Assert.Equal(LLMErrorKind.Limited, error!.Kind);
    }

    /// <summary>公司的伺服器、拾音雲端只重試一次（不重跑長的整理、不多扣用量）；伺服器自己的錯誤（有 kind）不重試（M§125.3）</summary>
    [Fact]
    public async Task EnterpriseBusyRetriesOnceAndServerKindIsNotRetried()
    {
        var handler = new ScriptedHandler(Busy(503, 1), Busy(503, 2), (200, "{}"));
        using var client = new HttpClient(handler);
        ApiRequest.RetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero];
        try
        {
            var response = await ApiRequest.Fetch(client, () => new HttpRequestMessage(HttpMethod.Post, "http://api.test/api/v1/llm/chat/completions"),
                "公司的伺服器", CancellationToken.None, maxBusyRetries: 1);
            Assert.Equal(503, response.Status);
            Assert.Equal(2, handler.Requests);
        }
        finally { ApiRequest.RetryDelays = DefaultRetryDelays; }
        var (_, _, requests) = await FetchWith((429, """{"error":{"kind":"quota_exceeded","message":"這個月的雲端整理用完了"}}"""), (200, "{}"));
        Assert.Equal(1, requests);
    }

    /// <summary>等下一次重試的時候取消：馬上停，不等完（R150.4）</summary>
    [Fact]
    public async Task CancelDuringRetryWaitStopsQuickly()
    {
        var handler = new ScriptedHandler(Busy(503, 1));
        using var client = new HttpClient(handler);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ApiRequest.Send(client, () => new HttpRequestMessage(HttpMethod.Post, "http://api.test/v1/messages"), "Anthropic", cancel.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"取消花了 {watch.Elapsed}");
        Assert.Equal(1, handler.Requests);
    }

    /// <summary>連不到主機：重試一次後報錯</summary>
    [Fact]
    public async Task UnreachableHostRetriesOnce()
    {
        ApiRequest.NetworkRetryDelay = TimeSpan.FromMilliseconds(10);
        try
        {
            var client = Client();
            client.BaseUrlOverrides[LLMProvider.OpenAI] = "http://127.0.0.1:1";
            var e = await Assert.ThrowsAsync<LLMException>(() => client.Generate(LLMProvider.OpenAI, "", "S", "P", Deadline));
            Assert.StartsWith("連不到 OpenAI：", e.Message);
        }
        finally { ApiRequest.NetworkRetryDelay = TimeSpan.FromSeconds(5); }
    }

    /// <summary>
    /// 拾音雲端的整理（R164、M§109.8）：沒有 kind 的錯誤、連不上一律「拾音雲端忙碌中」，種類照舊（統計的分類不變）；
    /// 伺服器帶 kind 的訊息照用；公司的伺服器照原本的寫法
    /// </summary>
    [Fact]
    public async Task CloudSummarizeErrorsAreNeutral()
    {
        ApiRequest.RetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero];
        ApiRequest.NetworkRetryDelay = TimeSpan.FromMilliseconds(10);
        var probe = NetworkStatus.Probe;
        NetworkStatus.Probe = () => false;
        try
        {
            async Task<LLMException> Fail(bool cloud, string baseUrl, params (int, string)[] replies)
            {
                using var http = new HttpClient(new ScriptedHandler(replies));
                var api = new OpenAICompatibleApi(Client(), "", baseUrl)
                {
                    RequiresModel = false, Name = cloud ? "拾音雲端" : "公司的伺服器", PlainServerErrors = true, CloudNeutral = cloud,
                    Http = baseUrl.StartsWith("http://127.0.0.1:1") ? null : http, Key = _ => Task.FromResult<string?>("token"),
                };
                return await Assert.ThrowsAsync<LLMException>(() => api.GenerateJson("S", "P", OutputFormat.MeetingNotes, CancellationToken.None));
            }
            var busy = await Fail(true, "http://cloud.test/v1", (502, "<html>Bad gateway</html>"));
            Assert.Equal((LLMErrorKind.Failed, "拾音雲端忙碌中，請稍後再試"), (busy.Kind, busy.Message));
            var refused = await Fail(true, "http://cloud.test/v1", (502, """{"error":{"kind":"upstream_error","message":"這場會議沒辦法用拾音雲端整理，可以改用其他整理工具"}}"""));
            Assert.Equal("這場會議沒辦法用拾音雲端整理，可以改用其他整理工具", refused.Message);
            // 沒有 kind 的 401、403（代理、防火牆擋下的）不是帳號的問題（D299）、不露出 HTTP 代碼；伺服器自己說的才換 token 再送
            foreach (var status in new[] { 401, 403 })
            {
                var blocked = await Fail(true, "http://cloud.test/v1", (status, "<html>Blocked</html>"));
                Assert.Equal((LLMErrorKind.Failed, "拾音雲端忙碌中，請稍後再試"), (blocked.Kind, blocked.Message));
                var atWork = await Fail(false, "http://company.test/v1", (status, "<html>Blocked</html>"));
                Assert.Equal((LLMErrorKind.Failed, $"企業伺服器回傳錯誤（HTTP {status}）"), (atWork.Kind, atWork.Message));
                var expired = await Fail(true, "http://cloud.test/v1", (status, """{"error":{"kind":"unauthorized","message":"登入已失效，請重新登入"}}"""));
                Assert.Equal(LLMErrorKind.Rejected, expired.Kind);
            }
            var limited = await Fail(true, "http://cloud.test/v1", (429, "<html>Too many</html>"));
            Assert.Equal((LLMErrorKind.Limited, "拾音雲端忙碌中，請稍後再試"), (limited.Kind, limited.Message));
            var tooLarge = await Fail(true, "http://cloud.test/v1", (413, """{"error":{"kind":"too_large","message":"這場會議太長了"}}"""));
            Assert.Equal("這場會議太長了", tooLarge.Message);
            var unreachable = await Fail(true, "http://127.0.0.1:1/v1");
            Assert.Equal((LLMErrorKind.Unreachable, "拾音雲端忙碌中，請稍後再試"), (unreachable.Kind, unreachable.Message));
            var company = await Fail(false, "http://company.test/v1", (502, "<html>Bad gateway</html>"));
            Assert.StartsWith("公司的伺服器 回傳 HTTP 502", company.Message);
        }
        finally
        {
            NetworkStatus.Probe = probe;
            ApiRequest.RetryDelays = DefaultRetryDelays;
            ApiRequest.NetworkRetryDelay = TimeSpan.FromSeconds(5);
        }
    }

    /// <summary>取消在 1 秒內停下（R20.5）</summary>
    [Fact]
    public async Task CancelStopsQuickly()
    {
        server.Respond = c => { Thread.Sleep(5000); return (200, Reply(c), null); };
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client().Generate(LLMProvider.Gemini, "", "S", "P", cancel.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.3), $"取消花了 {watch.Elapsed}");
    }

    [Fact]
    public async Task MissingKeyAndBadUrl()
    {
        var e = await Assert.ThrowsAsync<LLMException>(() => Client([]).Generate(LLMProvider.Anthropic, "", "S", "P", Deadline));
        Assert.Equal(LLMErrorKind.MissingKey, e.Kind);
        var client = Client();
        client.CompatibleBaseUrl = () => "ftp://x";
        e = await Assert.ThrowsAsync<LLMException>(() => client.Generate(LLMProvider.OpenAICompatible, "m", "S", "P", Deadline));
        Assert.Contains("http://", e.Message);
        e = await Assert.ThrowsAsync<LLMException>(() => Client().Generate(LLMProvider.Claude, "", "S", "P", Deadline));
        Assert.Equal(LLMErrorKind.NotInstalled, e.Kind);
        e = await Assert.ThrowsAsync<LLMException>(() => Client().Generate(LLMProvider.None, "", "S", "P", Deadline));
        Assert.Contains("不整理", e.Message);
    }

    /// <summary>Gemini 的錯誤包在陣列裡、狀態不是 completed</summary>
    [Fact]
    public async Task GeminiErrorsAndStatus()
    {
        server.Respond = _ => (400, """[{"error":{"code":400,"message":"API key not valid. Please pass a valid API key.","status":"INVALID_ARGUMENT","details":[{"reason":"API_KEY_INVALID"}]}}]""", null);
        var e = await Assert.ThrowsAsync<LLMException>(() => Client().Generate(LLMProvider.Gemini, "", "S", "P", Deadline));
        Assert.Contains("（API key 錯誤或已失效）", e.Message);
        Assert.Contains("API key not valid", e.Message);
        server.Respond = _ => (200, """{"status":"incomplete"}""", null);
        e = await Assert.ThrowsAsync<LLMException>(() => Client().Generate(LLMProvider.Gemini, "", "S", "P", Deadline));
        Assert.Contains("回應不完整", e.Message);
    }

    static LLMException ApiError(int status, string body) => ApiRequest.Error(ApiRequest.Parse(Encoding.UTF8.GetBytes(body), status), "Test");

    /// <summary>錯誤只認代號（R180.5、M§149.3），訊息寫什麼都不影響；回應是各家實際的格式</summary>
    [Fact]
    public void ErrorsReadCodes()
    {
        // Gemini 的 key 錯誤是 400，代號在 details 的 reason（interactions 的錯誤包在陣列裡）
        const string gemini = """{"error":{"code":400,"message":"API key not valid. Please pass a valid API key.","status":"INVALID_ARGUMENT","details":[{"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"API_KEY_INVALID","domain":"googleapis.com"}]}}""";
        Assert.Equal("LLMError.rejected", ApiError(400, gemini).LogSummary);
        Assert.Equal("LLMError.rejected", ApiError(400, $"[{gemini}]").LogSummary);
        Assert.Equal("LLMError.failed.http400", ApiError(400, """{"error":{"message":"the API key field is not allowed in the body","status":"INVALID_ARGUMENT"}}""").LogSummary);
        Assert.Equal("LLMError.rejected", ApiError(401, """{"error":{"message":"x","code":"invalid_api_key"}}""").LogSummary);
        Assert.Equal("LLMError.rejected", ApiError(403, "{}").LogSummary);
        // 沒有額度
        foreach (var (status, body) in new[] { (429, """{"error":{"message":"x","type":"insufficient_quota","code":"insufficient_quota"}}"""), (402, "{}"),
                     (402, """{"error":{"code":402,"message":"x"}}"""), (403, """{"type":"error","error":{"type":"billing_error","message":"x"}}""") })
        {
            Assert.Equal("LLMError.limited", ApiError(status, body).LogSummary);
            Assert.Contains("（帳戶沒有額度，要到服務的網站加值）", ApiError(status, body).Message);
        }
        // 一分鐘用太多（Gemini 的訊息也提到 quota、billing）：等一下就好
        Assert.Contains("（超過用量限制，請稍後再試）", ApiError(429, GeminiPerMinute).Message);
        // 格式不對的錯誤也不會讓 app 丟出別的例外
        foreach (var odd in new[] { """{"error":"x"}""", """{"error":{"message":7,"code":null,"details":"x"}}""", """{"error":{"details":[1,{"retryDelay":5}]}}""", "[]", "<html>", "" })
            Assert.Equal("LLMError.failed.http500", ApiError(500, odd).LogSummary);
    }

    const string GeminiPerMinute = """{"error":{"code":429,"message":"You exceeded your current quota, please check your plan and billing details.","status":"RESOURCE_EXHAUSTED","details":[{"@type":"type.googleapis.com/google.rpc.QuotaFailure"},{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"34.07s"}]}}""";

    /// <summary>Gemini 一分鐘用太多：照它說的秒數等、再試；以前看到 quota 就當成沒有額度，不試</summary>
    [Fact]
    public void PerMinuteLimitIsRetried()
    {
        var retry = new ApiRequest.Retry("request", null);
        Assert.Equal(TimeSpan.FromSeconds(34.07), retry.DelayAfter(ApiRequest.Parse(Encoding.UTF8.GetBytes(GeminiPerMinute), 429), null));
        Assert.Equal(TimeSpan.FromSeconds(15), retry.DelayAfter(new ApiRequest.Response(429, null, ""), null));
        Assert.Equal(TimeSpan.FromSeconds(60), retry.DelayAfter(new ApiRequest.Response(503, null, "") { RetryDelay = 3600 }, "2"));
        // 說要等的時間比三次加起來還久：用太多（429）一定等不到，不試；伺服器忙的只是估計，照樣試（上一行）
        retry = new ApiRequest.Retry("request", null);
        Assert.Null(retry.DelayAfter(new ApiRequest.Response(429, null, ""), "181"));
        Assert.Equal(TimeSpan.FromSeconds(60), retry.DelayAfter(new ApiRequest.Response(429, null, ""), "90"));
    }

    /// <summary>Gemini 一天的用量用完：retryDelay 只寫 1 秒，等了也不會好，不試，說明天再試（論壇上的真實回應）</summary>
    [Fact]
    public async Task PerDayLimitIsNotRetried()
    {
        const string body = """{"error":{"code":429,"message":"You exceeded your current quota","status":"RESOURCE_EXHAUSTED","details":[{"@type":"type.googleapis.com/google.rpc.QuotaFailure","violations":[{"quotaMetric":"generativelanguage.googleapis.com/generate_content_free_tier_requests","quotaId":"GenerateRequestsPerDayPerProjectPerModel-FreeTier","quotaDimensions":{"model":"gemini-2.5-flash","location":"global"},"quotaValue":"250"}]},{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"1s"}]}}""";
        var (_, error, requests) = await FetchWith((429, body), (200, "{}"));
        Assert.Equal((1, "LLMError.limited"), (requests, error!.LogSummary));
        Assert.EndsWith("HTTP 429（今天的用量用完了，明天再試，或換一個模型）：You exceeded your current quota", error.Message);
        // 一分鐘的額度照樣等一下再試
        (_, error, requests) = await FetchWith((429, body.Replace("PerDay", "PerMinute")), (200, "{}"));
        Assert.Equal((2, null), (requests, error));
    }

    /// <summary>有些服務的 key 錯誤是 400，代號只說參數不對（xAI、Gemini 的相容網址，2026-12-29 實測）：
    /// 再問模型清單，那裡除了 key 沒有別的參數，還是說參數不對才是 key 的問題</summary>
    [Fact]
    public async Task KeyErrorWithoutCode()
    {
        async Task<(LLMException Error, int Models)> Fail(int status, string body, (int Status, string Body) models)
        {
            var asked = 0;
            server.Respond = c =>
            {
                if (!c.Path.EndsWith("/models", StringComparison.Ordinal)) return (status, body, null);
                asked++;
                return (models.Status, models.Body, null);
            };
            return (await Assert.ThrowsAsync<LLMException>(() => Client().GenerateJson(LLMProvider.OpenAICompatible, "m", "S", "P", OutputFormat.MeetingNotes, Deadline)), asked);
        }
        const string xai = """{"code":"invalid-argument","error":"Incorrect API key provided."}""";
        var (error, asked) = await Fail(400, xai, (400, xai));
        Assert.Equal(("LLMError.rejected", "127.0.0.1 回傳 HTTP 400（API key 錯誤或已失效）：" + xai, 1), (error.LogSummary, error.Message, asked));
        // Gemini：整理的錯誤包在陣列裡，模型清單的沒有
        const string gemini = """{"error":{"code":400,"message":"Please pass a valid API key","status":"INVALID_ARGUMENT"}}""";
        Assert.Equal("LLMError.rejected", (await Fail(400, $"[{gemini}]", (400, gemini))).Error.LogSummary);
        // key 是好的（清單拿得到）、清單回別的錯誤：是這次送的內容的問題
        foreach (var models in new[] { (200, """{"data":[]}"""), (400, """{"error":{"message":"unknown path"}}"""), (401, gemini), (404, gemini) })
            Assert.Equal("LLMError.failed.http400", (await Fail(400, gemini, models)).Error.LogSummary);
        // 每個路徑都回一樣的錯誤、但不是參數的問題：地區不支援、http 送到 https 的埠、代理擋下什麼都沒說
        foreach (var same in new[]
                 {
                     """{"error":{"code":400,"message":"User location is not supported for the API use.","status":"FAILED_PRECONDITION"}}""",
                     "<html><head><title>400 The plain HTTP request was sent to HTTPS port</title></head></html>", "",
                 })
            Assert.Equal("LLMError.failed.http400", (await Fail(400, same, (400, same))).Error.LogSummary);
        // 不是 400 的不用問
        Assert.Equal(0, (await Fail(401, gemini, (400, gemini))).Models);
    }

    /// <summary>OpenAI 相容 API 的 400、422：不看訊息，改用一般的 JSON 格式再送一次；伺服器自己的答覆（有 kind）不再送</summary>
    [Fact]
    public async Task SchemaFallback()
    {
        const string ok = """{"choices":[{"message":{"content":"{\"title\":\"t\"}"},"finish_reason":"stop"}]}""";
        const string first = """{"error":{"message":"the request is not valid"}}""";
        async Task<(string? Output, string? Error, int Requests)> Ask(params (int Status, string Body)[] replies)
        {
            var requests = 0;
            server.Respond = c =>
            {
                if (c.Path.EndsWith("/models", StringComparison.Ordinal)) return (404, "", null);
                var (status, body) = replies[Math.Min(requests++, replies.Length - 1)];
                return (status, body, null);
            };
            try { return (await Client().GenerateJson(LLMProvider.OpenAICompatible, "m", "S", "P", OutputFormat.MeetingNotes, Deadline), null, requests); }
            catch (LLMException e) { return (null, e.Message, requests); }
        }
        foreach (var status in new[] { 400, 422 })
        {
            var (output, error, requests) = await Ask((status, first), (200, ok));
            Assert.Equal(("""{"title":"t"}""", null, 2), (output, error, requests));
        }
        // 兩次都被拒絕：先寫第一次的，第二次的不一樣時附在下一行
        Assert.Equal("127.0.0.1 回傳 HTTP 400：the request is not valid\n改用一般的 JSON 格式再試也不行：還是不行",
            (await Ask((400, first), (422, """{"error":{"message":"還是不行"}}"""))).Error);
        Assert.Equal("127.0.0.1 回傳 HTTP 400：the request is not valid", (await Ask((400, first))).Error);
        // 第二次是別的問題：照第二次的
        Assert.Contains("HTTP 401", (await Ask((400, first), (401, "{}"))).Error);
        Assert.Equal(1, (await Ask((400, """{"error":{"kind":"bad_request","message":"太長了"}}"""))).Requests);
    }

    /// <summary>「其他」的種類（R86、M§61.1）：API 照 HTTP 狀態碼、回應不完整；不看錯誤的文字</summary>
    [Fact]
    public async Task FailureCausesFromApi()
    {
        foreach (var (status, key) in new[] { (404, "http404"), (400, "http400"), (413, "http413"), (418, "httpOther") })
        {
            server.Respond = _ => (status, """{"error":{"message":"model not found"}}""", null);
            var e = await Assert.ThrowsAsync<LLMException>(() => Client().Generate(LLMProvider.Anthropic, "", "S", "P", Deadline));
            Assert.Equal($"LLMError.failed.{key}", e.LogSummary);
        }
        server.Respond = _ => (200, """{"status":"incomplete"}""", null);
        var incomplete = await Assert.ThrowsAsync<LLMException>(() => Client().Generate(LLMProvider.Gemini, "", "S", "P", Deadline));
        Assert.Equal("LLMError.failed.incomplete", incomplete.LogSummary);
    }

    /// <summary>CLI 的種類（R86）：結束代碼、沒有輸出、被系統結束</summary>
    [Theory]
    [InlineData(1, "cliExit1")]
    [InlineData(2, "cliExit2")]
    [InlineData(127, "cliExit127")]
    [InlineData(3, "cliExitOther")]
    [InlineData(0, "cliNoOutput")]
    [InlineData(137, "cliSignal")]
    [InlineData(-1073741510, "cliSignal")]   // Windows 的 0xC000013A
    public void FailureCausesFromCli(int code, string key) => Assert.Equal(key, FailureCauses.Cli(new ProcessResult(code, "", "")).Key());

    /// <summary>CLI：用參數陣列、提示詞從 stdin 送（用一個假的 claude 腳本測，只在有 /bin/sh 的機器跑）</summary>
    [Fact]
    public async Task ClaudeCliArgumentsAndStdin()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("假的 CLI 是 sh 腳本，只在有 /bin/sh 的機器跑");
        var dir = TempDirectory.Create();
        try
        {
            var script = Path.Combine(dir, "claude");
            var log = Path.Combine(dir, "args.txt");
            await File.WriteAllTextAsync(script, $"#!/bin/sh\nfor a in \"$@\"; do printf '%s\\n' \"$a\" >> '{log}'; done\ncat > '{log}.stdin'\n"
                + "echo '{\"type\":\"result\",\"is_error\":false,\"structured_output\":" + NotesJson.Replace("'", "") + "}'\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var client = new LLMClient(new MemoryKeys([]), new FixedTool(script), new ProcessRunner(), http);
            var system = "系統 \"提示\" $HOME `x` & | ;" + new string('長', 12000);
            var notes = await client.Generate(LLMProvider.Claude, "opus", system, "使用者提示", Deadline);
            Assert.Equal("t", notes.Title);
            var args = (await File.ReadAllTextAsync(log)).Split('\n');
            Assert.Equal(["-p", "--output-format", "stream-json", "--verbose", "--tools", "", "--no-session-persistence", "--strict-mcp-config", "--system-prompt"], args[..9]);
            Assert.Equal(system, args[9]);
            Assert.Equal("--json-schema", args[10]);
            Assert.Equal(MeetingNotesSchema, args[11]);
            Assert.Equal(["--model", "opus"], args[12..14]);
            Assert.Equal("使用者提示", await File.ReadAllTextAsync(log + ".stdin"));
        }
        finally { TempDirectory.Delete(dir); }
    }

    /// <summary>agy 這次的設定（M§95.2、D204）跟 Mac 的 AntigravityCLI.sessionSettings 一字不差；參數、stdin 的那一行（M§95.1）</summary>
    [Fact]
    public void AgySettingsArgumentsAndMessage()
    {
        var swift = File.ReadAllText(Path.Combine(Golden.Root, "..", "..", "Sources", "Shiyin", "Notes", "Backends", "CLIBackends.swift")).Replace("\r\n", "\n");
        var mac = System.Text.RegularExpressions.Regex.Match(swift, "static let sessionSettings = #\"(.*?)\"#").Groups[1].Value;
        Assert.NotEmpty(mac);
        Assert.Equal(mac, AgyCli.SessionSettings);
        var settings = JsonNode.Parse(AgyCli.SessionSettings)!;
        Assert.Equal("strict", (string)settings["toolPermission"]!);
        Assert.Equal(8, settings["permissions"]!["deny"]!.AsArray().Count);

        Assert.Equal(["--input-format", "stream-json", "--output-format", "stream-json", "--json-schema", @"C:\t\schema.json",
            "--settings", @"C:\t\settings.json", "--disable-slash-commands"], AgyCli.Arguments(@"C:\t\schema.json", @"C:\t\settings.json", ""));
        Assert.Equal(["--model", "gemini-3.8-flash-high"], AgyCli.Arguments("a", "b", "gemini-3.8-flash-high")[^2..]);

        // 一行 JSON（結尾換行）；內容是系統提示詞、提示詞、schema 說明，中間空一行；只有 ASCII（中文寫成 \uXXXX）
        var line = AgyCli.Message("系統 \"提示\"\n第二行", "逐字稿", """{"type":"object"}""");
        Assert.EndsWith("\n", line);
        Assert.DoesNotContain("\n", line[..^1]);
        Assert.True(line.All(c => c < 128));
        var obj = JsonNode.Parse(line)!.AsObject();
        Assert.Equal(["event", "message"], obj.Select(p => p.Key));
        Assert.Equal("user", (string)obj["event"]!);
        Assert.Equal("系統 \"提示\"\n第二行\n\n逐字稿\n\nRespond with only a JSON object that matches this JSON schema, with no other text:\n{\"type\":\"object\"}",
            (string)obj["message"]!["content"]!);
    }

    /// <summary>agy 1.6.4 的 response 是兩份 JSON 接在一起、沒有 structured_output 時取第一份（同 Mac 的 testAgyResponseWithTwoObjectsUsesTheFirst）</summary>
    [Theory]
    [InlineData("""{"a":"ok"}""" + "\n" + """{"a":"{\"a\":\"ok\"}"}""" + "\n", """{"a":"ok"}""")]
    [InlineData("""好的：{"a":"字串裡的 } 和 \" 不算"} 完成""", """{"a":"字串裡的 } 和 \" 不算"}""")]
    [InlineData("""{不是 JSON} {"a":"b"}""", """{"a":"b"}""")]
    [InlineData("""{"list":[{"a":"b"}""", null)]   // 被截斷：不拿裡面的小物件
    [InlineData("""{"a":"b"}{"a":""", """{"a":"b"}""")]
    [InlineData("沒有 JSON", null)]
    public void AgyResponseWithTwoObjectsUsesTheFirst(string response, string? expected)
    {
        var line = new JsonObject { ["event"] = "result", ["result"] = new JsonObject { ["status"] = "SUCCESS", ["response"] = response } }.ToJsonString();
        Assert.Equal(expected, AgyCli.Parse(line).Output);
    }

    /// <summary>agy 的結果（M§95.1）：最後一行 result；SUCCESS 取 structured_output，沒有就從 response 取 JSON；其他狀態取 error</summary>
    [Fact]
    public void AgyParsesTheResultLine()
    {
        const string id = "0b5c6c9e-6f7e-4a59-9d2a-3f4f1f0c2b11";
        var success = AgyCli.Parse("{\"event\":\"start\"}\r\nnot json\n"
            + "{\"event\":\"result\",\"result\":{\"status\":\"ERROR\",\"error\":\"old\"}}\n"
            + "{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\",\"conversation_id\":\"" + id + "\",\"structured_output\":{\"title\":\"週會\"},\"response\":\"x\"}}\r\n");
        Assert.Equal(new AgyCli.Parsed("{\"title\":\"\\u9031\\u6703\"}", null, id), success);
        Assert.Equal("週會", (string)JsonNode.Parse(success.Output!)!["title"]!);
        // structured_output 沒有：從 response 取第一個完整的 JSON 物件
        var fromResponse = AgyCli.Parse("""{"event":"result","result":{"status":"SUCCESS","conversation_id":"","response":"好的：\n```json\n{\"title\":\"t\"}\n```"}}""");
        Assert.Equal(new AgyCli.Parsed("{\"title\":\"t\"}", null, null), fromResponse);
        // 不是 JSON 物件（字串、null）都不算
        Assert.Equal(new AgyCli.Parsed(null, "agy 沒有回傳 JSON", null),
            AgyCli.Parse("""{"event":"result","result":{"status":"SUCCESS","structured_output":"{}","response":"沒有 JSON"}}"""));
        Assert.Equal(new AgyCli.Parsed(null, "agy 沒有回傳 JSON", null),
            AgyCli.Parse("""{"event":"result","result":{"status":"SUCCESS","structured_output":null}}"""));
        // 失敗：error，空的時候是 status
        Assert.Equal(new AgyCli.Parsed(null, "authentication failed or timed out", id),
            AgyCli.Parse("{\"event\":\"result\",\"result\":{\"status\":\"ERROR\",\"error\":\"authentication failed or timed out\",\"conversation_id\":\"" + id + "\"}}"));
        Assert.Equal(new AgyCli.Parsed(null, "CANCELLED", null), AgyCli.Parse("""{"event":"result","result":{"status":"CANCELLED","error":""}}"""));
        Assert.Equal(new AgyCli.Parsed(), AgyCli.Parse("""{"event":"result","result":{"error":7}}"""));
        // 沒有 result 那一行、event 不是字串、result 不是物件
        foreach (var none in new[] { "", "Error: authentication required. Run 'agy' to log in, then retry.\n",
                     """{"event":1,"result":{"status":"SUCCESS"}}""" + "\n" + """{"event":"result","result":"x"}""" })
            Assert.Equal(new AgyCli.Parsed(Answered: false), AgyCli.Parse(none));
    }

    /// <summary>agy models（M§95.3）：一行「代號&lt;Tab&gt;名稱」，列代號；其他的行不算</summary>
    [Fact]
    public void AgyModelsAreTheSlugs()
    {
        Assert.Equal(["gemini-4-hydrogen-high", "claude-sonnet-4-6", "gpt-oss-120b-medium"],
            AgyCli.Models("gemini-4-hydrogen-high\tGemini 4 Hydrogen High\r\nclaude-sonnet-4-6\tClaude Sonnet 4.6\n\n"
                + "Available models:\n\tno slug\nslug-only\t\n gpt-oss-120b-medium \tGPT-OSS 120B (Medium)\n"));
        Assert.Empty(AgyCli.Models("Please sign in to view available models\n"));
        Assert.Empty(AgyCli.Models(""));
    }

    /// <summary>跑完刪掉這次的對話（M§95.4、D204）：只刪 conversations/&lt;id&gt;.db 和 brain/&lt;id&gt;/；id 不是 UUID 就不刪</summary>
    [Fact]
    public void AgyRemovesOnlyThisConversation()
    {
        var root = TempDirectory.Create();
        try
        {
            string Conversation(string id)
            {
                Directory.CreateDirectory(Path.Combine(root, "conversations"));
                Directory.CreateDirectory(Path.Combine(root, "brain", id));
                File.WriteAllText(Path.Combine(root, "brain", id, "note.md"), "x");
                var db = Path.Combine(root, "conversations", id + ".db");
                File.WriteAllText(db, "x");
                return db;
            }
            const string mine = "0b5c6c9e-6f7e-4a59-9d2a-3f4f1f0c2b11", other = "7d1f0a52-3c1b-4f0e-8a77-0c3d2e1b4a90";
            var mineDb = Conversation(mine);
            var otherDb = Conversation(other);
            foreach (var bad in new[] { "..", "../x", "conversations", "{" + other + "}", other.Replace("-", ""), "" })
                AgyCli.RemoveConversation(root, bad);
            Assert.True(File.Exists(otherDb) && Directory.Exists(Path.Combine(root, "brain", other)) && Directory.Exists(Path.Combine(root, "conversations")));
            AgyCli.RemoveConversation(root, mine);
            Assert.False(File.Exists(mineDb));
            Assert.False(Directory.Exists(Path.Combine(root, "brain", mine)));
            Assert.True(File.Exists(otherDb) && Directory.Exists(Path.Combine(root, "brain", other)));
            AgyCli.RemoveConversation(root, mine);   // 已經沒有了：不會丟例外
            AgyCli.RemoveConversation(Path.Combine(root, "沒有這個資料夾"), mine);
        }
        finally { TempDirectory.Delete(root); }
    }

    /// <summary>
    /// 假的 agy（只在有 /bin/sh 的機器跑）：參數陣列、stdin 一行、工作目錄是空的 workspace、schema 和設定檔在它外面、
    /// 跑完刪掉暫存資料夾和這次的對話（失敗的原因在 CliFailureTests）
    /// </summary>
    [Fact]
    public async Task AgyCliRunsLikeTheMac()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("假的 CLI 是 sh 腳本，只在有 /bin/sh 的機器跑");
        var dir = TempDirectory.Create();
        try
        {
            const string id = "0b5c6c9e-6f7e-4a59-9d2a-3f4f1f0c2b11";
            var data = Path.Combine(dir, "antigravity-cli");
            Directory.CreateDirectory(Path.Combine(data, "conversations"));
            Directory.CreateDirectory(Path.Combine(data, "brain", id));
            await File.WriteAllTextAsync(Path.Combine(data, "conversations", id + ".db"), "x");
            var log = Path.Combine(dir, "log");
            async Task<LLMClient> Agy(string body)
            {
                var script = Path.Combine(dir, $"agy-{Guid.NewGuid():N}");
                await File.WriteAllTextAsync(script, "#!/bin/sh\nprev=''\nfor a in \"$@\"; do printf '%s\\n' \"$a\" >> '" + log + "'\n"
                    + "  [ \"$prev\" = --json-schema ] && cp \"$a\" '" + log + ".schema'\n"
                    + "  [ \"$prev\" = --settings ] && cp \"$a\" '" + log + ".settings'\n  prev=\"$a\"\ndone\n"
                    + "pwd > '" + log + ".cwd'\nls -A > '" + log + ".ls'\n[ \"$1\" = models ] || cat > '" + log + ".stdin'\n" + body + "\n");
                File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return new LLMClient(new MemoryKeys([]), new FixedTool(script), new ProcessRunner(), http) { AgyDataDirectory = data };
            }

            var ok = await Agy("echo '{\"event\":\"assistant\",\"text\":\"…\"}'\n"
                + "echo '{\"event\":\"result\",\"result\":{\"status\":\"SUCCESS\",\"conversation_id\":\"" + id + "\",\"structured_output\":" + NotesJson + "}}'");
            var notes = await ok.Generate(LLMProvider.Antigravity, "gemini-3.8-flash-high", "系統", "逐字稿", Deadline);
            Assert.Equal("t", notes.Title);
            var args = (await File.ReadAllTextAsync(log)).TrimEnd('\n').Split('\n');
            Assert.Equal(["--input-format", "stream-json", "--output-format", "stream-json", "--json-schema"], args[..5]);
            Assert.Equal(["--settings"], args[6..7]);
            Assert.Equal(["--disable-slash-commands", "--model", "gemini-3.8-flash-high"], args[8..]);
            var temp = Path.GetDirectoryName(args[5])!;
            Assert.Equal((Path.Combine(temp, "schema.json"), Path.Combine(temp, "settings.json")), (args[5], args[7]));
            Assert.Equal(MeetingNotesSchema, await File.ReadAllTextAsync(log + ".schema"));
            Assert.Equal(AgyCli.SessionSettings, await File.ReadAllTextAsync(log + ".settings"));
            // 工作目錄是暫存資料夾裡空的 workspace（設定、schema 不在裡面）；用完整個刪掉
            Assert.EndsWith(Path.Combine(Path.GetFileName(temp), "workspace"), (await File.ReadAllTextAsync(log + ".cwd")).Trim());
            Assert.Equal("", await File.ReadAllTextAsync(log + ".ls"));
            Assert.False(Directory.Exists(temp));
            Assert.Equal(AgyCli.Message("系統", "逐字稿", MeetingNotesSchema), await File.ReadAllTextAsync(log + ".stdin"));
            // 這次的對話刪掉了
            Assert.False(File.Exists(Path.Combine(data, "conversations", id + ".db")));
            Assert.False(Directory.Exists(Path.Combine(data, "brain", id)));

            // 取消（逾時也一樣）：沒有 result 那一行，靠第一行的 conversation_id 照樣刪掉這次的對話
            await File.WriteAllTextAsync(Path.Combine(data, "conversations", id + ".db"), "x");
            Directory.CreateDirectory(Path.Combine(data, "brain", id));
            var hanging = await Agy("echo '{\"event\":\"step_update\",\"step_update\":{\"conversation_id\":\"" + id + "\",\"state\":\"ACTIVE\"}}'\nsleep 30");
            using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hanging.Generate(LLMProvider.Antigravity, "", "S", "P", cancel.Token));
            Assert.False(File.Exists(Path.Combine(data, "conversations", id + ".db")));
            Assert.False(Directory.Exists(Path.Combine(data, "brain", id)));

            // 模型清單：agy models；沒登入（結束代碼 1）是空的
            var models = await Agy("printf 'gemini-4-hydrogen-high\\tGemini 4 Hydrogen High\\nclaude-sonnet-4-6\\tClaude Sonnet 4.6\\n'");
            Assert.Equal(["gemini-4-hydrogen-high", "claude-sonnet-4-6"], await models.ListModels(LLMProvider.Antigravity, Deadline));
            Assert.Equal("models", (await File.ReadAllTextAsync(log)).TrimEnd('\n').Split('\n')[^1]);
            var signedOut = await Agy("echo 'Please sign in to view available models' >&2\nexit 1");
            Assert.Empty(await signedOut.ListModels(LLMProvider.Antigravity, Deadline));
        }
        finally { TempDirectory.Delete(dir); }
    }

    /// <summary>沒有 agy：NotInstalled("agy")（R35.4），訊息說怎麼辦</summary>
    [Fact]
    public async Task AgyNotInstalled()
    {
        var e = await Assert.ThrowsAsync<LLMException>(() => Client().Generate(LLMProvider.Antigravity, "", "S", "P", Deadline));
        Assert.Equal(("LLMError.notInstalled(agy)", "這台電腦找不到 agy。沒有在用 Antigravity 的話，請到設定 → 整理工具改用 API（填 API key）或選「不整理」"),
            (e.LogSummary, e.Message));
        Assert.Empty(await Client().ListModels(LLMProvider.Antigravity, Deadline));
    }

    // MARK: Claude Code、Codex 的模型清單（R179，同 Mac 的 PureLogicTests）

    [Fact]
    public void ClaudeModelChoicesComeFromTheInitializeResponse()
    {
        const string output = """
            {"type":"system","subtype":"hook_started"}
            {"type":"control_response","response":{"subtype":"success","request_id":"models","response":{"models":[{"value":"default","displayName":"Default"},{"value":"opus","displayName":"Opus 5.6"},{"value":"claude-opus-5-5","displayName":"Opus 5.5","overflow":true},{"value":"x"}]}}}
            """;
        Assert.Equal([new("opus", "Opus 5.6", true), new("claude-opus-5-5", "Opus 5.5"), new("x", "x", true)], ClaudeCli.Choices(output.Replace("\n", "\r\n")));
        // 沒標哪些較舊：不分建議
        Assert.Equal([new LLMModelChoice("opus", "Opus")],
            ClaudeCli.Choices("""{"type":"control_response","response":{"response":{"models":[{"value":"opus","displayName":"Opus"}]}}}"""));
        // 舊版沒有清單、格式變了、截斷
        foreach (var bad in new[] { """{"type":"control_response","response":{"subtype":"error"}}""", """{"type":"control_response","response":[]}""",
                                    """{"type":"control_response","response":{"response":{"models":{"a":1}}}}""", """{"type":"control_response","resp""", "" })
            Assert.Empty(ClaudeCli.Choices(bad));
    }

    [Fact]
    public void CodexModelChoicesSkipHiddenModels()
    {
        Assert.Equal([new("gpt-b", "GPT-B"), new("gpt-a", "gpt-a")], CodexCli.Choices(
            """{"models":[{"slug":"gpt-b","display_name":"GPT-B","visibility":"list"},{"slug":"gpt-hidden","display_name":"H","visibility":"hide"},{"slug":"gpt-a","visibility":"list"},{"slug":7,"visibility":"list"}]}"""));
        foreach (var bad in new[] { "error: unrecognized subcommand", "[]", """{"models":null}""", "" }) Assert.Empty(CodexCli.Choices(bad));
    }

    /// <summary>真的跑一次假的 claude、codex：參數、stdin 同 Mac；結束代碼不是 0、沒有安裝都是空的</summary>
    [Fact]
    public async Task CliModelListsAskTheTool()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("假的 CLI 是 sh 腳本，只在有 /bin/sh 的機器跑");
        var dir = TempDirectory.Create();
        try
        {
            var log = Path.Combine(dir, "log");
            async Task<LLMClient> Tool(string body)
            {
                var script = Path.Combine(dir, $"tool-{Guid.NewGuid():N}");
                await File.WriteAllTextAsync(script, "#!/bin/sh\nfor a in \"$@\"; do printf '%s\\n' \"$a\"; done > '" + log + "'\n[ \"$1\" = debug ] || cat > '" + log + ".stdin'\n" + body + "\n");
                File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return new LLMClient(new MemoryKeys([]), new FixedTool(script), new ProcessRunner(), http);
            }
            var claude = await Tool("""echo '{"type":"control_response","response":{"response":{"models":[{"value":"opus","displayName":"Opus 5.6"}]}}}'""");
            Assert.Equal([new LLMModelChoice("opus", "Opus 5.6")], await claude.ListModelChoices(LLMProvider.Claude, Deadline));
            Assert.Equal(["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--no-session-persistence", "--tools", "",
                "--strict-mcp-config", "--settings", """{"disableAllHooks":true}"""], (await File.ReadAllTextAsync(log)).Split('\n')[..^1]);
            Assert.Equal("""{"type":"control_request","request_id":"models","request":{"subtype":"initialize"}}""" + "\n", await File.ReadAllTextAsync(log + ".stdin"));
            Assert.Equal(["opus"], await claude.ListModels(LLMProvider.Claude, Deadline));
            var codex = await Tool("""echo '{"models":[{"slug":"gpt-b","display_name":"GPT-B","visibility":"list"}]}'""");
            Assert.Equal([new LLMModelChoice("gpt-b", "GPT-B")], await codex.ListModelChoices(LLMProvider.Codex, Deadline));
            Assert.Equal(["debug", "models"], (await File.ReadAllTextAsync(log)).Split('\n')[..^1]);
            var failing = await Tool("""echo '{"models":[{"slug":"gpt-b","visibility":"list"}]}'; exit 2""");
            Assert.Empty(await failing.ListModelChoices(LLMProvider.Codex, Deadline));
        }
        finally { TempDirectory.Delete(dir); }
        Assert.Empty(await Client().ListModelChoices(LLMProvider.Claude, Deadline));
        Assert.Empty(await Client().ListModelChoices(LLMProvider.Codex, Deadline));
    }

    static string MeetingNotesSchema => Model.MeetingNotes.JsonSchema;

    sealed class FixedTool(string path) : IToolLocator
    {
        public ToolCommand? Find(string name) => new(path, []);
    }
}
