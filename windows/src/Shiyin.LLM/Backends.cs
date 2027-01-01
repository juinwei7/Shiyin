using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.Localization;
using Shiyin.Notes;

namespace Shiyin.LLM;

/// <summary>Anthropic API（M§8.4）：強制呼叫一個 tool，input_schema 就是要的格式</summary>
sealed class AnthropicApi(LLMClient client, string model) : ILLMBackend
{
    string Base => client.Base(LLMProvider.Anthropic, "https://api.anthropic.com");

    public async Task<string> GenerateJson(string system, string prompt, OutputFormat format, CancellationToken cancel)
    {
        var obj = await ApiRequest.Send(client.Http, Request(system, prompt, format, stream: false), "Anthropic", cancel);
        return ToolInput(obj);
    }

    /// <summary>邊產生邊顯示（M§136.2）：stream 的事件裡，工具輸入的 JSON 一小段一小段在 input_json_delta</summary>
    public async Task<string> StreamJson(string system, string prompt, OutputFormat format, Action<string> onPartial, CancellationToken cancel)
    {
        var text = new System.Text.StringBuilder();
        string? stopReason = null;
        var response = await ApiRequest.Stream(client.Http, Request(system, prompt, format, stream: true), "Anthropic", line =>
        {
            if (Json(line) is not { } e) return;
            switch (e["type"]?.GetValue<string>())
            {
                case "content_block_start":
                    if ((e["content_block"] as JsonObject)?["type"]?.GetValue<string>() == "tool_use") text.Clear();
                    break;
                case "content_block_delta":
                    if (e["delta"] is JsonObject d && d["type"]?.GetValue<string>() == "input_json_delta" && d["partial_json"]?.GetValue<string>() is { Length: > 0 } more)
                    {
                        text.Append(more);
                        onPartial(text.ToString());
                    }
                    break;
                case "message_delta":
                    stopReason = (e["delta"] as JsonObject)?["stop_reason"]?.GetValue<string>() ?? stopReason;
                    break;
                case "error":
                    var error = e["error"] as JsonObject;
                    throw LLMException.Failed(L.F("Anthropic 回傳錯誤：%@", error?["message"]?.GetValue<string>() ?? line),
                        error?["type"]?.GetValue<string>() == "overloaded_error" ? FailureCause.Http529 : FailureCause.HttpOther);
            }
        }, cancel);
        if (response is not null) return ToolInput(response.Object);   // 不是串流（保險起見照一般的回應讀）
        if (stopReason == "max_tokens") throw LLMException.Failed(L.T("回應不完整（可能超過長度上限）"), FailureCause.Incomplete);
        if (text.Length == 0 || Json(text.ToString()) is null)
            throw LLMException.BadOutput(L.F("回應裡沒有會議紀錄（stop_reason：%@）", stopReason ?? L.T("未知")));
        return text.ToString();
    }

    Func<HttpRequestMessage> Request(string system, string prompt, OutputFormat format, bool stream)
    {
        var key = client.Keys.Read("anthropic");
        if (string.IsNullOrEmpty(key)) throw LLMException.MissingKey("Anthropic");
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = 16_000,
            ["system"] = system,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
            ["tools"] = new JsonArray(new JsonObject { ["name"] = format.ToolName, ["description"] = format.ToolDescription, ["input_schema"] = JsonNode.Parse(format.Schema) }),
            ["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = format.ToolName },
        };
        if (stream) body["stream"] = true;
        return () =>
        {
            var r = new HttpRequestMessage(HttpMethod.Post, Base + "/v1/messages") { Content = ApiRequest.Json(body) };
            r.Headers.Add("x-api-key", key);
            r.Headers.Add("anthropic-version", "2023-06-01");
            return r;
        };
    }

    static string ToolInput(JsonObject obj)
    {
        var input = (obj["content"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => c["type"]?.GetValue<string>() == "tool_use")?["input"];
        if (input is null)
            throw LLMException.BadOutput(L.F("回應裡沒有會議紀錄（stop_reason：%@）", obj["stop_reason"]?.GetValue<string>() ?? L.T("未知")));
        return input.ToJsonString();
    }

    /// <summary>JSON 物件；不是的話 null</summary>
    internal static JsonObject? Json(string text)
    {
        try { return JsonNode.Parse(text) as JsonObject; } catch (JsonException) { return null; }
    }

    public async Task<List<string>> ListModels(CancellationToken cancel)
    {
        string? key;
        try { key = client.Keys.Read("anthropic"); } catch { return []; }
        if (string.IsNullOrEmpty(key)) return [];
        try
        {
            using var r = new HttpRequestMessage(HttpMethod.Get, Base + "/v1/models?limit=100");
            r.Headers.Add("x-api-key", key);
            r.Headers.Add("anthropic-version", "2023-06-01");
            using var response = await client.Http.SendAsync(r, cancel);
            var obj = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancel)) as JsonObject;
            return (obj?["data"] as JsonArray)?.OfType<JsonObject>().Select(m => m["id"]?.GetValue<string>()).OfType<string>().ToList() ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException) { return []; }
    }
}

/// <summary>OpenAI API（M§8.4）：Responses API，text.format 用 strict json_schema</summary>
sealed class OpenAIApi(LLMClient client, string model) : ILLMBackend
{
    string Base => client.Base(LLMProvider.OpenAI, "https://api.openai.com");

    public async Task<string> GenerateJson(string system, string prompt, OutputFormat format, CancellationToken cancel) =>
        OutputText(await ApiRequest.Send(client.Http, Request(system, prompt, format, stream: false), "OpenAI", cancel));

    /// <summary>邊產生邊顯示（M§136.2）：response.output_text.delta 一小段一小段接起來</summary>
    public async Task<string> StreamJson(string system, string prompt, OutputFormat format, Action<string> onPartial, CancellationToken cancel)
    {
        var text = new System.Text.StringBuilder();
        string? status = null;
        var response = await ApiRequest.Stream(client.Http, Request(system, prompt, format, stream: true), "OpenAI", line =>
        {
            if (AnthropicApi.Json(line) is not { } e) return;
            switch (e["type"]?.GetValue<string>())
            {
                case "response.output_text.delta":
                    if (e["delta"]?.GetValue<string>() is { Length: > 0 } more)
                    {
                        text.Append(more);
                        onPartial(text.ToString());
                    }
                    break;
                case "response.completed":
                    status = "completed";
                    break;
                case "response.incomplete":
                    throw LLMException.Failed(L.T("回應不完整（可能超過長度上限）"), FailureCause.Incomplete);
                case "response.failed" or "error":
                    var error = (e["response"] as JsonObject)?["error"] as JsonObject ?? e["error"] as JsonObject;
                    throw LLMException.Failed(L.F("OpenAI 回傳錯誤：%@", error?["message"]?.GetValue<string>() ?? e["message"]?.GetValue<string>() ?? line),
                        FailureCause.HttpOther);
            }
        }, cancel);
        if (response is not null) return OutputText(response.Object);
        if (text.Length == 0) throw LLMException.BadOutput(L.F("回應裡沒有文字（status：%@）", status ?? L.T("未知")));
        return text.ToString();
    }

    Func<HttpRequestMessage> Request(string system, string prompt, OutputFormat format, bool stream)
    {
        var key = client.Keys.Read("openai");
        if (string.IsNullOrEmpty(key)) throw LLMException.MissingKey("OpenAI");
        var body = new JsonObject
        {
            ["model"] = model,
            ["instructions"] = system,
            ["input"] = prompt,
            ["text"] = new JsonObject { ["format"] = new JsonObject { ["type"] = "json_schema", ["name"] = format.ToolName, ["schema"] = JsonNode.Parse(format.Schema), ["strict"] = true } },
        };
        if (stream) body["stream"] = true;
        return () =>
        {
            var r = new HttpRequestMessage(HttpMethod.Post, Base + "/v1/responses") { Content = ApiRequest.Json(body) };
            r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            return r;
        };
    }

    static string OutputText(JsonObject obj)
    {
        var text = (obj["output"] as JsonArray)?.OfType<JsonObject>().SelectMany(o => (o["content"] as JsonArray)?.OfType<JsonObject>() ?? [])
            .FirstOrDefault(c => c["type"]?.GetValue<string>() == "output_text")?["text"]?.GetValue<string>();
        return text ?? throw LLMException.BadOutput(L.F("回應裡沒有文字（status：%@）", obj["status"]?.GetValue<string>() ?? L.T("未知")));
    }

    public async Task<List<string>> ListModels(CancellationToken cancel)
    {
        string? key;
        try { key = client.Keys.Read("openai"); } catch { return []; }
        if (string.IsNullOrEmpty(key)) return [];
        try
        {
            using var r = new HttpRequestMessage(HttpMethod.Get, Base + "/v1/models");
            r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await client.Http.SendAsync(r, cancel);
            var obj = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancel)) as JsonObject;
            var ids = (obj?["data"] as JsonArray)?.OfType<JsonObject>().Select(m => m["id"]?.GetValue<string>()).OfType<string>() ?? [];
            return ids.Where(i => i.StartsWith("gpt-", StringComparison.Ordinal) || i.StartsWith('o')).OrderByDescending(i => i, StringComparer.Ordinal).ToList();
        }
        catch (Exception e) when (e is HttpRequestException or JsonException) { return []; }
    }
}

/// <summary>Gemini API（M§19.2、D23）：Interactions API；store: false，不讓 Google 保存會議內容</summary>
sealed class GeminiApi(LLMClient client, string model) : ILLMBackend
{
    string Base => client.Base(LLMProvider.Gemini, "https://generativelanguage.googleapis.com");

    public async Task<string> GenerateJson(string system, string prompt, OutputFormat format, CancellationToken cancel)
    {
        var key = client.Keys.Read("gemini");
        if (string.IsNullOrEmpty(key)) throw LLMException.MissingKey("Gemini");
        var body = new JsonObject
        {
            ["model"] = model,
            ["system_instruction"] = system,
            ["input"] = prompt,
            ["response_format"] = new JsonObject { ["type"] = "text", ["mime_type"] = "application/json", ["schema"] = JsonNode.Parse(format.Schema) },
            ["store"] = false,
        };
        var obj = await ApiRequest.Send(client.Http, () =>
        {
            var r = new HttpRequestMessage(HttpMethod.Post, Base + "/v1beta/interactions") { Content = ApiRequest.Json(body) };
            r.Headers.Add("x-goog-api-key", key);
            return r;
        }, "Gemini", cancel);
        var status = obj["status"]?.GetValue<string>() ?? L.T("未知");
        switch (status)
        {
            case "completed": break;
            case "incomplete": throw LLMException.Failed(L.T("回應不完整（可能超過長度上限）"), FailureCause.Incomplete);
            default: throw LLMException.Failed(L.F("Gemini 沒有完成整理（status：%@）", status));
        }
        // steps 裡還有思考過程（thought），只取模型的輸出
        var text = string.Concat((obj["steps"] as JsonArray)?.OfType<JsonObject>()
            .Where(s => s["type"]?.GetValue<string>() == "model_output")
            .SelectMany(s => (s["content"] as JsonArray)?.OfType<JsonObject>() ?? [])
            .Where(c => c["type"]?.GetValue<string>() == "text")
            .Select(c => c["text"]?.GetValue<string>()).OfType<string>() ?? []);
        if (text.Length == 0) throw LLMException.BadOutput(L.F("回應裡沒有文字（status：%@）", status));
        return text;
    }

    static readonly string[] Excluded = ["embedding", "tts", "image", "live", "audio", "banana", "robotics", "computer-use", "transcribe", "customtools", "omni"];

    public async Task<List<string>> ListModels(CancellationToken cancel)
    {
        string? key;
        try { key = client.Keys.Read("gemini"); } catch { return []; }
        if (string.IsNullOrEmpty(key)) return [];
        try
        {
            using var r = new HttpRequestMessage(HttpMethod.Get, Base + "/v1beta/models?pageSize=1000");
            r.Headers.Add("x-goog-api-key", key);
            using var response = await client.Http.SendAsync(r, cancel);
            var obj = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancel)) as JsonObject;
            // 只留能整理文字的 Gemini 模型：圖片、語音、機器人等模型也支援 generateContent，要再依名稱排除
            return (obj?["models"] as JsonArray)?.OfType<JsonObject>()
                .Where(m => (m["supportedGenerationMethods"] as JsonArray)?.Any(x => x?.GetValue<string>() == "generateContent") == true)
                .Select(m => m["name"]?.GetValue<string>()).OfType<string>()
                .Where(n => n.StartsWith("models/gemini-", StringComparison.Ordinal))
                .Select(n => n["models/".Length..])
                .Where(n => !Excluded.Any(n.Contains)).ToList() ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException) { return []; }
    }
}

/// <summary>OpenAI 相容 API（M§19.3、D24）：Chat Completions；模型不支援 json_schema 時退回 JSON 模式</summary>
public sealed class OpenAICompatibleApi(LLMClient client, string model, string baseUrl) : ILLMBackend
{
    /// <summary>企業伺服器（M§36.3）：key 換成登入拿到的 access token、模型可以留空（伺服器用公司的預設模型）、錯誤訊息裡的名稱</summary>
    public Func<CancellationToken, Task<string?>>? Key { get; init; }
    public bool RequiresModel { get; init; } = true;
    public string? Name { get; init; }
    public string? Language { get; init; }
    /// <summary>企業伺服器自己擋下的（額度、暫停、格式）只顯示伺服器的訊息（R51.6）</summary>
    public bool PlainServerErrors { get; init; }
    /// <summary>拾音雲端：連線、伺服器的問題用中性的說法（R164、M§109.8）；公司的伺服器照舊</summary>
    public bool CloudNeutral { get; init; }
    /// <summary>企業伺服器用不跟著轉址的 HttpClient（M§36.2、D126）；null 用整理工具共用的</summary>
    public HttpClient? Http { get; init; }
    /// <summary>每次送出時多帶的標頭（拾音雲端的 X-Shiyin-Workspace，M§109.2）</summary>
    public Func<IReadOnlyDictionary<string, string>?>? Headers { get; init; }

    public const string BaseUrlKey = "openaiCompatibleBaseURL";

    /// <summary>模型不支援 JSON schema 時寫進提示詞的說明，後面接 schema（D24）；agy 也用（M§95.1）</summary>
    public const string SchemaInstruction = "Respond with only a JSON object that matches this JSON schema, with no other text:\n";

    /// <summary>設定頁「常用」選單</summary>
    public static readonly (string Name, string Url)[] Presets =
    [
        ("Groq", "https://api.groq.com/openai/v1"),
        ("OpenRouter", "https://openrouter.ai/api/v1"),
        ("Ollama", "http://localhost:11434/v1"),
        ("LM Studio", "http://localhost:1234/v1"),
    ];

    /// <summary>整理過的網址：只接受 http、https；去掉結尾的「/」和使用者多貼的「/chat/completions」</summary>
    public static Uri? Normalized(string text)
    {
        var s = text.Trim();
        while (s.EndsWith('/')) s = s[..^1];
        if (s.EndsWith("/chat/completions", StringComparison.Ordinal)) s = s[..^"/chat/completions".Length];
        while (s.EndsWith('/')) s = s[..^1];
        if (!Uri.TryCreate(s, UriKind.Absolute, out var url)) return null;
        if (url.Scheme is not ("http" or "https") || url.IdnHost.Length == 0) return null;
        return url;
    }

    /// <summary>Mac 的 URL.absoluteString：照使用者寫的樣子（不補結尾的斜線）</summary>
    public static string? NormalizedText(string text)
    {
        if (Normalized(text) is null) return null;
        var s = text.Trim();
        while (s.EndsWith('/')) s = s[..^1];
        if (s.EndsWith("/chat/completions", StringComparison.Ordinal)) s = s[..^"/chat/completions".Length];
        while (s.EndsWith('/')) s = s[..^1];
        return s;
    }

    /// <summary>主機是這台電腦：內容不會離開電腦（隱私說明用）</summary>
    public static bool IsLocal(Uri url) => url.Host.Trim('[', ']').ToLowerInvariant() is "localhost" or "127.0.0.1" or "::1";

    public Task<string> GenerateJson(string system, string prompt, OutputFormat format, CancellationToken cancel) =>
        Run(system, prompt, format, null, cancel);

    /// <summary>邊產生邊顯示（M§136.2）：帶 stream，回應是 event-stream 時 choices[0].delta.content 接起來；
    /// 伺服器不支援串流、直接回 JSON 時照一般的回應讀。企業伺服器（EnterpriseApi）不用這個</summary>
    public Task<string> StreamJson(string system, string prompt, OutputFormat format, Action<string> onPartial, CancellationToken cancel) =>
        Run(system, prompt, format, onPartial, cancel);

    async Task<string> Run(string system, string prompt, OutputFormat format, Action<string>? onPartial, CancellationToken cancel)
    {
        if (baseUrl.Trim().Length == 0) throw LLMException.NotConfigured(L.T("還沒有填 OpenAI 相容 API 的網址，請到設定 → 整理工具填寫"));
        if (NormalizedText(baseUrl) is not { } baseText || Normalized(baseUrl) is not { } url)
            throw LLMException.NotConfigured(L.T("OpenAI 相容 API 的網址不對，要以 http:// 或 https:// 開頭"));
        if (model.Length == 0 && RequiresModel) throw LLMException.NotConfigured(L.T("還沒有填 OpenAI 相容 API 的模型名稱，請到設定 → 整理工具填寫"));
        var provider = Name ?? (url.Host.Length > 0 ? url.Host : L.T("OpenAI 相容 API"));
        var strict = new JsonObject
        {
            ["type"] = "json_schema",
            ["json_schema"] = new JsonObject { ["name"] = format.ToolName, ["schema"] = JsonNode.Parse(format.Schema), ["strict"] = true },
        };
        var (response, streamed, finished) = await Complete(baseText, provider, system, prompt, strict, onPartial, cancel);
        ApiRequest.Response? rejected = null;
        if (response is not null && MayRejectSchema(response))
        {
            // 可能是模型不支援 json_schema：改用 JSON 模式，schema 放進系統提示詞（D24）
            rejected = response;
            var fallback = system + "\n\n" + SchemaInstruction + format.Schema;
            (response, streamed, finished) = await Complete(baseText, provider, fallback, prompt, new JsonObject { ["type"] = "json_object" }, onPartial, cancel);
        }
        if (response is null)
        {
            // event-stream 接起來的內容
            if (finished == "length") throw LLMException.Failed(L.T("回應不完整（可能超過長度上限）"), FailureCause.Incomplete);
            if (string.IsNullOrEmpty(streamed)) throw LLMException.BadOutput(L.F("回應裡沒有文字（status：%@）", finished ?? L.T("未知")));
            var streamedJson = ExtractJson(streamed);
            if (AnthropicApi.Json(streamedJson) is not null) return streamedJson;
            throw LLMException.BadOutput(L.T("回應不是 JSON。") + (CloudNeutral ? "" : LLMProvider.OpenAICompatible.BadOutputHint()));
        }
        if (response.Status != 200)
        {
            // 伺服器帶 kind 的訊息照用（拾音雲端那邊也是中性的說法）
            if ((PlainServerErrors ? ApiRequest.ServerError(response) : null) is { } serverError) throw serverError;
            // 拾音雲端沒有 kind 的錯誤（經過的代理、Cloudflare 回的）：中性的說法，不帶 HTTP 代碼和原文（R164）。
            // 沒有 kind 的 401、403 是路上擋下的，不是登入失效（同 Mac，D299）
            if (CloudNeutral)
            {
                ApiRequest.LogInfo?.Invoke($"cloud llm request failed: HTTP {response.Status}");
                throw response.Status switch
                {
                    429 => LLMException.Limited(ServerNames.CloudBusy),
                    _ => LLMException.Failed(ServerNames.CloudFallback(response.Status), FailureCauses.Http(response.Status)),
                };
            }
            if (PlainServerErrors && response.Status is 401 or 403)
                throw LLMException.Failed(L.F("企業伺服器回傳錯誤（HTTP %lld）", response.Status), FailureCauses.Http(response.Status));
            if (response.Status == 400 && !PlainServerErrors && await RejectsKey(baseText, cancel)) throw ApiRequest.Error(response, provider, keyRejected: true);
            // 兩種 JSON 格式都被拒絕：第一次的才是平常會看到的原因（LM Studio 不收 json_object，第二次的訊息只說這個），第二次的附在後面
            if (rejected is not null && MayRejectSchema(response) && rejected.Message != response.Message)
                throw ApiRequest.Error(rejected, provider, L.F("改用一般的 JSON 格式再試也不行：%@", response.Message));
            throw ApiRequest.Error(response, provider);
        }
        var choice = (response.Object["choices"] as JsonArray)?.FirstOrDefault() as JsonObject;
        var finish = choice?["finish_reason"]?.GetValue<string>();
        if (finish == "length") throw LLMException.Failed(L.T("回應不完整（可能超過長度上限）"), FailureCause.Incomplete);
        var text = (choice?["message"] as JsonObject)?["content"]?.GetValue<string>();
        if (string.IsNullOrEmpty(text)) throw LLMException.BadOutput(L.F("回應裡沒有文字（status：%@）", finish ?? L.T("未知")));
        var json = ExtractJson(text);
        try
        {
            if (JsonNode.Parse(json) is JsonObject) return json;
        }
        catch (JsonException) { }
        throw LLMException.BadOutput(L.T("回應不是 JSON。") + LLMProvider.OpenAICompatible.BadOutputHint());
    }

    /// <summary>問模型清單：不帶內容、不花額度。連不到、有存 key 卻讀不到時是 null，不帶 key 送出只會換來看不懂的錯誤（M§22.1）</summary>
    async Task<ApiRequest.Response?> Models(string baseText, CancellationToken cancel)
    {
        string? key;
        try { key = await CurrentKey(cancel); } catch { return null; }
        try
        {
            using var r = new HttpRequestMessage(HttpMethod.Get, baseText + "/models");
            if (!string.IsNullOrEmpty(key)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            AddHeaders(r);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeout.Token);
            using var response = await (Http ?? client.Http).SendAsync(r, linked.Token);
            return ApiRequest.Parse(await response.Content.ReadAsByteArrayAsync(linked.Token), (int)response.StatusCode);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return null; }
    }

    /// <summary>有些服務（xAI、Gemini 的相容網址）key 錯誤是 400、代號只說「參數不對」，看不出是哪個參數。再問一次模型清單：
    /// 那個請求除了 key 沒有別的參數，還是說參數不對就是 key（M§149.3）</summary>
    async Task<bool> RejectsKey(string baseText, CancellationToken cancel)
    {
        var models = await Models(baseText, cancel);
        cancel.ThrowIfCancellationRequested();
        return models?.Status == 400 && (models.Codes.Contains("INVALID_ARGUMENT") || models.Codes.Contains("invalid-argument"));
    }

    public async Task<List<string>> ListModels(CancellationToken cancel) =>
        NormalizedText(baseUrl) is not { } baseText ? [] :
        ((await Models(baseText, cancel))?.Object["data"] as JsonArray)?.OfType<JsonObject>().Select(m => ModelList.Text(m["id"])).OfType<string>()
            .OrderBy(x => x, StringComparer.Ordinal).ToList() ?? [];

    async Task<string?> CurrentKey(CancellationToken cancel) => Key is not null ? await Key(cancel) : client.Keys.Read("openaiCompatible");

    /// <summary>Response：一般的回應（或不是串流的回應）；是 null 時 Streamed、Finish 是 event-stream 接起來的內容和最後的 finish_reason</summary>
    async Task<(ApiRequest.Response? Response, string? Streamed, string? Finish)> Complete(string baseText, string provider, string system, string prompt,
        JsonObject responseFormat, Action<string>? onPartial, CancellationToken cancel)
    {
        try { return await CompleteOnce(baseText, provider, system, prompt, responseFormat, onPartial, cancel); }
        catch (LLMException e) when (CloudNeutral && e.Kind == LLMErrorKind.Unreachable)
        {
            // 拾音雲端連不上：中性的說法，系統的錯誤只進 log（R164）
            ApiRequest.LogInfo?.Invoke($"cloud llm request unreachable: {e.Message}");
            throw LLMException.Unreachable(ServerNames.CloudBusy);
        }
    }

    async Task<(ApiRequest.Response? Response, string? Streamed, string? Finish)> CompleteOnce(string baseText, string provider, string system, string prompt,
        JsonObject responseFormat, Action<string>? onPartial, CancellationToken cancel)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = prompt }),
            ["response_format"] = responseFormat,
        };
        if (onPartial is not null) body["stream"] = true;
        var key = await CurrentKey(cancel);
        HttpRequestMessage Make()
        {
            var r = new HttpRequestMessage(HttpMethod.Post, baseText + "/chat/completions") { Content = ApiRequest.Json(body) };
            if (!string.IsNullOrEmpty(key)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (Language is not null) r.Headers.AcceptLanguage.ParseAdd(Language);
            AddHeaders(r);
            return r;
        }
        if (onPartial is null) return (await ApiRequest.Fetch(Http ?? client.Http, Make, provider, cancel, PlainServerErrors ? 1 : null), null, null);
        var text = new System.Text.StringBuilder();
        string? finish = null;
        var response = await ApiRequest.Stream(Http ?? client.Http, Make, provider, line =>
        {
            if (line == "[DONE]" || AnthropicApi.Json(line) is not { } chunk) return;
            if (chunk["error"] is JsonObject error)
            {
                // 公司的伺服器、拾音雲端自己的錯誤（有 kind，M§36.2）：只顯示伺服器的訊息（R51.6）
                if (PlainServerErrors && error["kind"] is JsonValue && error["message"]?.GetValue<string>() is { Length: > 0 } message)
                    throw LLMException.Failed(message, FailureCause.HttpOther);
                // 拾音雲端沒有 kind 的錯誤事件：中性的說法（R164）
                if (CloudNeutral) throw LLMException.Failed(ServerNames.CloudBusy, FailureCause.HttpOther);
                throw LLMException.Failed(L.F("%@ 回傳錯誤：%@", provider, error["message"]?.GetValue<string>() ?? line), FailureCause.HttpOther);
            }
            if ((chunk["choices"] as JsonArray)?.FirstOrDefault() is not JsonObject choice) return;
            if ((choice["delta"] as JsonObject)?["content"] is JsonValue content && content.TryGetValue<string>(out var more) && more.Length > 0)
            {
                text.Append(more);
                onPartial(text.ToString());
            }
            if (choice["finish_reason"] is JsonValue reason && reason.TryGetValue<string>(out var f)) finish = f;
        }, cancel, allowErrors: true, maxBusyRetries: PlainServerErrors ? 1 : null);
        return (response, text.ToString(), finish);
    }

    void AddHeaders(HttpRequestMessage request)
    {
        foreach (var (name, value) in Headers?.Invoke() ?? new Dictionary<string, string>()) request.Headers.TryAddWithoutValidation(name, value);
    }

    /// <summary>拾音雲端的工作區標頭（M§109.2）：沒選過、公司的伺服器是空的</summary>
    public static IReadOnlyDictionary<string, string>? WorkspaceHeaders(IEnterpriseAccess access) =>
        access.Workspace is { Length: > 0 } workspace ? new Dictionary<string, string> { ["X-Shiyin-Workspace"] = workspace } : null;

    /// <summary>400、422：可能是模型不支援 JSON schema，不看訊息，改成 JSON 模式再送一次就知道（M§149.3）。
    /// 公司的伺服器、拾音雲端自己的錯誤（有 kind）是它的答覆，不再送</summary>
    internal static bool MayRejectSchema(ApiRequest.Response response) => response.Status is 400 or 422 && !ApiRequest.HasServerKind(response);

    /// <summary>模型在 JSON 前後加了說明或 ```json 圍欄時，取第一個「{」到最後一個「}」</summary>
    public static string ExtractJson(string text)
    {
        int start = text.IndexOf('{'), end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : text;
    }
}

/// <summary>問 CLI 有哪些模型時共用的：看不懂、執行不了都當成沒有清單，設定頁照舊可以自己輸入（R179.3）</summary>
static class ModelList
{
    internal static bool CannotRun(Exception e) => e is IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException
        or System.ComponentModel.Win32Exception or InvalidOperationException;

    internal static JsonObject? Object(string json)
    {
        try { return JsonNode.Parse(json) as JsonObject; } catch (JsonException) { return null; }
    }

    internal static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

/// <summary>claude CLI（M§8.4）。工作目錄是一個空的暫存資料夾：不會讀到任何專案的 CLAUDE.md，用完就刪</summary>
public sealed class ClaudeCli(LLMClient client, string model) : ILLMBackend
{
    public Task<string> GenerateJson(string system, string prompt, OutputFormat format, CancellationToken cancel) =>
        Run(system, prompt, format, null, cancel);

    /// <summary>邊產生邊顯示（M§136.2）：stream-json 加 --include-partial-messages，一半的 JSON 在 input_json_delta 裡</summary>
    public Task<string> StreamJson(string system, string prompt, OutputFormat format, Action<string> onPartial, CancellationToken cancel) =>
        Run(system, prompt, format, onPartial, cancel);

    /// <summary>
    /// 這種整理工具怎麼加快（M§136.2，同 Mac）：使用者在等（LLMUse.UserWaiting）時用 Claude Code 自己那層的 --effort low，跟模型無關
    ///（模型照設定；不支援的值 claude 只會警告、照預設）
    /// </summary>
    public const string WaitingEffort = "low";

    Task<string> Run(string system, string prompt, OutputFormat format, Action<string>? onPartial, CancellationToken cancel)
    {
        var effort = LLMUse.Current?.UserWaiting == true ? WaitingEffort : null;
        return CliRun.Retrying(LLMProvider.Claude, ask: async failure =>
            // 一個代號都沒有（舊版）：問它登入了沒有
            !failure.Coded && await client.LoginStatus(LLMProvider.Claude, cancel) is { LoggedIn: false } ? LLMException.NotLoggedIn("claude") : null,
            // 舊版不認得 --effort 時一行 JSON 都沒有：再試的那一次不帶
            attempt: bare => Attempt(system, prompt, format, onPartial, bare ? null : effort, cancel), cancel);
    }

    /// <summary>claude -p 的參數（同 Mac 的 ClaudeCLI.arguments）：輸出一律用 stream-json，錯誤的代號在 assistant 那一行（M§149.2）；
    /// partial 是邊產生邊顯示，effort 是使用者在等時加的</summary>
    public static List<string> Arguments(string system, string schema, string model, bool partial, string? effort)
    {
        var args = new List<string> { "-p", "--output-format", "stream-json", "--verbose" };
        if (partial) args.Add("--include-partial-messages");
        args.AddRange(["--tools", "", "--no-session-persistence", "--strict-mcp-config", "--system-prompt", system, "--json-schema", schema]);
        if (model.Length > 0) args.AddRange(["--model", model]);
        if (effort is not null) args.AddRange(["--effort", effort]);
        return args;
    }

    /// <summary>stream-json 的一行（--include-partial-messages，同 Mac 的 ClaudeCLI.partialDelta）：工具輸入的一小段 JSON（Reset 是
    /// 結構化輸出重新開始：模型呼叫 StructuredOutput 工具，重試時會再開一個）；其他的行是 null</summary>
    public static (bool Reset, string Text)? PartialDelta(string line)
    {
        if (!line.Contains("\"stream_event\"", StringComparison.Ordinal) || AnthropicApi.Json(line) is not { } obj
            || obj["type"]?.GetValue<string>() != "stream_event" || obj["event"] is not JsonObject e) return null;
        switch (e["type"]?.GetValue<string>())
        {
            case "content_block_start":
                return (e["content_block"] as JsonObject)?["type"]?.GetValue<string>() == "tool_use" ? (true, "") : null;
            case "content_block_delta":
                if (e["delta"] is JsonObject d && d["type"]?.GetValue<string>() == "input_json_delta" && d["partial_json"] is JsonValue v
                    && v.TryGetValue<string>(out var text) && text.Length > 0) return (false, text);
                return null;
            default:
                return null;
        }
    }

    async Task<string> Attempt(string system, string prompt, OutputFormat format, Action<string>? onPartial, string? effort, CancellationToken cancel)
    {
        var tool = client.Tools.Find("claude") ?? throw LLMException.NotInstalled("claude");
        var dir = TempDirectory.Create();
        try
        {
            // 不能加 --bare：--bare 不讀 OAuth 登入資訊
            var args = Arguments(system, format.Schema, model, onPartial is not null, effort);
            var partial = new System.Text.StringBuilder();
            var result = await client.Runner.Run(tool, args, prompt, dir, LLMClient.Timeout, cancel, onPartial is null ? null : line =>
            {
                if (PartialDelta(line) is not { } delta) return;
                string text;
                lock (partial)
                {
                    if (delta.Reset) partial.Clear(); else partial.Append(delta.Text);
                    text = partial.ToString();
                }
                if (text.Length > 0) onPartial(text);
            });
            return Output(result.Stdout) ?? throw Failure(result, model);
        }
        finally { TempDirectory.Delete(dir); }
    }

    /// <summary>最後那一行 result 的結果；失敗、沒有結果是 null</summary>
    internal static string? Output(string stdout)
    {
        foreach (var line in stdout.Split('\n').Reverse())
        {
            if (!line.Contains("\"result\"", StringComparison.Ordinal) || ModelList.Object(line) is not { } o || ModelList.Text(o["type"]) != "result") continue;
            return o["is_error"]?.GetValueKind() != JsonValueKind.True && o["structured_output"] is JsonObject or JsonArray ? o["structured_output"]!.ToJsonString() : null;
        }
        return null;
    }

    /// <summary>沒有結果的原因（M§149.2）：assistant 那一行的 error、result 的 api_error_status、rate_limit_event 的 resetsAt</summary>
    internal static CliAttemptException Failure(ProcessResult result, string model)
    {
        string? error = null, message = null, used = null;
        int? status = null;
        DateTimeOffset? resetsAt = null;
        var answered = false;
        foreach (var line in result.Stdout.Split('\n'))
        {
            if (ModelList.Object(line) is not { } o) continue;
            answered = true;
            switch (ModelList.Text(o["type"]))
            {
                case "system" when ModelList.Text(o["subtype"]) == "init": used = ModelList.Text(o["model"]); break;
                case "assistant": error = ModelList.Text(o["error"]) ?? error; break;
                case "rate_limit_event" when o["rate_limit_info"] is JsonObject info && ModelList.Text(info["status"]) == "rejected":
                    resetsAt = info["resetsAt"] is JsonValue v && v.TryGetValue<double>(out var seconds) ? LLMException.UnixTime(seconds) : null;
                    break;
                case "result":
                    status = o["api_error_status"] is JsonValue code && code.TryGetValue<int>(out var number) ? number : null;
                    message = ModelList.Text(o["result"]);
                    break;
            }
        }
        var text = message is { Length: > 0 } ? message : result.StderrTail(500);
        var reason = (error, status) switch
        {
            ("authentication_failed" or "oauth_org_not_allowed", _) or (_, 401 or 403) => LLMException.NotLoggedIn("claude"),
            ("rate_limit" or "billing_error", _) or (_, 402 or 429) => LLMException.CliLimited(LLMProvider.Claude, resetsAt, text),
            ("model_not_found", _) or (_, 404) => LLMException.ModelUnavailable(LLMProvider.Claude, model.Length > 0 ? model : used ?? "", model.Length > 0, text),
            _ => null,
        };
        // 有 result 那一行：claude 自己說失敗了（結束代碼 1），統計照舊記 cliError
        return new CliAttemptException(message is null ? FailureCauses.Cli(result) : FailureCause.CliError)
        {
            Reason = reason, Coded = error is not null || status is not null, ToolMessage = text, Answered = answered,
        };
    }

    public async Task<List<string>> ListModels(CancellationToken cancel) => [.. (await ListChoices(cancel)).Select(c => c.Id)];

    /// <summary>問 Claude Code 自己有哪些模型的參數（R179、M§19.7，同 Mac）：不給工具、不連 MCP、不跑使用者的 hooks（打開選單不是在用它工作）</summary>
    internal static readonly string[] ModelArguments = ["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
        "--no-session-persistence", "--tools", "", "--strict-mcp-config", "--settings", """{"disableAllHooks":true}"""];

    /// <summary>stream-json 的 initialize：回應裡有 models，不送提示詞、不花額度</summary>
    internal const string ModelRequest = """{"type":"control_request","request_id":"models","request":{"subtype":"initialize"}}""" + "\n";

    public async Task<List<LLMModelChoice>> ListChoices(CancellationToken cancel)
    {
        if (client.Tools.Find("claude") is not { } tool) return [];
        string? dir = null;
        try
        {
            dir = TempDirectory.Create();
            var result = await client.Runner.Run(tool, ModelArguments, ModelRequest, dir, TimeSpan.FromSeconds(30), cancel);
            return Choices(result.Stdout);
        }
        catch (Exception e) when (ModelList.CannotRun(e)) { return []; }
        finally { if (dir is not null) TempDirectory.Delete(dir); }
    }

    /// <summary>control_response 那一行的 models：value 是 --model 收的代號（opus、sonnet 這種會一直指到最新的），overflow 是較舊的，
    /// 不是的就是 Claude Code 自己主推的，當成建議（都沒標 overflow 時分不出來，不建議）。default 不列：留空就是預設</summary>
    internal static List<LLMModelChoice> Choices(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            if (!line.Contains("\"control_response\"") || ModelList.Object(line) is not { } obj) continue;
            if (((obj["response"] as JsonObject)?["response"] as JsonObject)?["models"] is not JsonArray models) continue;
            static bool Older(JsonObject m) => m["overflow"]?.GetValueKind() == JsonValueKind.True;
            var all = models.OfType<JsonObject>().ToList();
            var marksOlder = all.Any(Older);
            return [.. all.Select(m => (Id: ModelList.Text(m["value"]), Model: m)).Where(x => x.Id is { Length: > 0 } and not "default")
                .Select(x => new LLMModelChoice(x.Id!, ModelList.Text(x.Model["displayName"]) ?? x.Id!, marksOlder && !Older(x.Model)))];
        }
        return [];
    }
}

/// <summary>codex CLI（M§8.4）：沒有獨立的系統提示詞參數，放在使用者提示詞前面</summary>
sealed class CodexCli(LLMClient client, string model) : ILLMBackend
{
    public async Task<string> GenerateJson(string system, string prompt, OutputFormat format, CancellationToken cancel)
    {
        var tool = client.Tools.Find("codex") ?? throw LLMException.NotInstalled("codex");
        return await CliRun.Retrying(LLMProvider.Codex, ask: failure => CodexStatus.Reason(client.Runner, tool, model, failure.ToolMessage, cancel),
            attempt: _ => Attempt(tool, system, prompt, format, cancel), cancel);
    }

    async Task<string> Attempt(ToolCommand tool, string system, string prompt, OutputFormat format, CancellationToken cancel)
    {
        var dir = TempDirectory.Create();
        try
        {
            var schemaFile = Path.Combine(dir, "schema.json");
            var output = Path.Combine(dir, "out.json");
            await File.WriteAllTextAsync(schemaFile, format.Schema, cancel);
            // --json：錯誤訊息從事件拿。不帶時 codex 把收到的提示詞（含逐字稿）照抄在 stderr（GitHub #60）
            var args = new List<string> { "exec", "--skip-git-repo-check", "--ephemeral", "--sandbox", "read-only", "--color", "never", "--json",
                "--output-schema", schemaFile, "-o", output };
            if (model.Length > 0) args.AddRange(["-m", model]);
            args.Add("-");
            ProcessResult result;
            try
            {
                result = await client.Runner.Run(tool, args, system + "\n\n" + prompt, dir, LLMClient.Timeout, cancel);
            }
            catch (System.ComponentModel.Win32Exception e) when (tool.DesktopApp is { } desktop)
            {
                // 桌面版附的 codex 有些電腦執行不了（拒絕存取，openai/codex #40867、#42645）：說原因、建議另外裝 CLI（R55.4）
                throw LLMException.Failed(L.F("沒辦法執行 %@ 附的 codex（%@）。可以另外安裝 Codex CLI（npm install -g @openai/codex）再試。", desktop, e.Message));
            }
            var data = File.Exists(output) ? await File.ReadAllTextAsync(output, cancel) : "";
            if (result.Succeeded && data.Length > 0) return data;
            var message = ErrorMessage(result.Stdout);
            throw new CliAttemptException(FailureCauses.Cli(result))
            {
                // 還沒開始就失敗（設定檔壞掉、舊版不認得參數）時沒有事件，錯誤在 stderr
                ToolMessage = message ?? result.StderrTail(300), Answered = message is not null,
                // 桌面版附的 codex 出錯：建議另外裝 CLI（R55.4）
                Note = tool.DesktopApp is { } app ? L.F("這是 %@ 附的 codex，也可以另外安裝 Codex CLI（npm install -g @openai/codex）再試。", app) : null,
            };
        }
        finally { TempDirectory.Delete(dir); }
    }

    /// <summary>codex exec --json 的錯誤訊息（同 Mac 的 CodexCLI.errorMessage）：turn.failed 的，沒有的話最後一個 error 的</summary>
    internal static string? ErrorMessage(string stdout)
    {
        string? failed = null, last = null;
        foreach (var line in stdout.Split('\n'))
        {
            if (ModelList.Object(line) is not { } o) continue;
            switch (ModelList.Text(o["type"]))
            {
                case "turn.failed": failed = ModelList.Text((o["error"] as JsonObject)?["message"]); break;
                case "error": last = ModelList.Text(o["message"]); break;
            }
        }
        return failed ?? last;
    }

    public async Task<List<string>> ListModels(CancellationToken cancel) => [.. (await ListChoices(cancel)).Select(c => c.Id)];

    /// <summary>問 Codex 自己有哪些模型（R179、M§19.7，同 Mac）：codex debug models 印出目前的模型目錄（需要時 Codex 自己更新），不花額度</summary>
    public async Task<List<LLMModelChoice>> ListChoices(CancellationToken cancel)
    {
        if (client.Tools.Find("codex") is not { } tool) return [];
        try
        {
            var result = await client.Runner.Run(tool, ["debug", "models"], null, Path.GetTempPath(), TimeSpan.FromSeconds(30), cancel);
            return result.Succeeded ? Choices(result.Stdout) : [];
        }
        catch (Exception e) when (ModelList.CannotRun(e)) { return []; }
    }

    /// <summary>只列 visibility 是 list 的（hide 是 Codex 自己用的、收起來的舊模型），順序照 Codex 的</summary>
    internal static List<LLMModelChoice> Choices(string output) =>
        ModelList.Object(output)?["models"] is not JsonArray models ? []
            : [.. models.OfType<JsonObject>().Where(m => ModelList.Text(m["visibility"]) == "list" && ModelList.Text(m["slug"]) is { Length: > 0 })
                .Select(m => new LLMModelChoice(ModelList.Text(m["slug"])!, ModelList.Text(m["display_name"]) ?? ModelList.Text(m["slug"])!))];
}

/// <summary>
/// Antigravity CLI（agy，R121、M§95、design-windows §11.54）。agy 是會自己讀寫檔案、執行指令的代理：每次用 --settings 帶只在這次有效的設定，
/// 把讀寫檔案、指令、連網、MCP 都擋掉（D204），使用者自己的設定檔不動；工作目錄是空的暫存資料夾，用完就刪
/// </summary>
public sealed class AgyCli(LLMClient client, string model) : ILLMBackend
{
    /// <summary>只在這次有效的設定（--settings，不會存檔）：每個工具動作都要核准，拒絕規則擋掉所有會碰到檔案、指令、網路、MCP 的動作；
    /// 背景模式沒有人核准，等於全部不能用（M§95.2）。跟 Mac 一字不差</summary>
    public const string SessionSettings = """{"toolPermission":"strict","agentMode":"","permissions":{"deny":["read_file(*)","write_file(*)","command(*)","unsandboxed(*)","read_url(*)","execute_url(*)","download_url(*)","mcp(*)"]}}""";

    public async Task<string> GenerateJson(string system, string prompt, OutputFormat format, CancellationToken cancel)
    {
        var tool = client.Tools.Find("agy") ?? throw LLMException.NotInstalled("agy");
        return await CliRun.Retrying(LLMProvider.Antigravity, ask: failure => Reason(tool, failure.ToolMessage, cancel),
            attempt: _ => Attempt(tool, system, prompt, format, cancel), cancel);
    }

    async Task<string> Attempt(ToolCommand tool, string system, string prompt, OutputFormat format, CancellationToken cancel)
    {
        var dir = TempDirectory.Create();
        // 第一行就帶 conversation_id：先記下來，逾時、取消、沒有 result 那一行時也刪得到這次的對話（M§95.4）
        string? conversation = null;
        try
        {
            // 設定、schema 放在工作目錄外面；工作目錄是空的
            var workspace = Path.Combine(dir, "workspace");
            Directory.CreateDirectory(workspace);
            var schemaFile = Path.Combine(dir, "schema.json");
            var settingsFile = Path.Combine(dir, "settings.json");
            await File.WriteAllTextAsync(schemaFile, format.Schema, cancel);
            await File.WriteAllTextAsync(settingsFile, SessionSettings, cancel);
            // 提示詞從 stdin 送（stream-json 一行一則），不放在命令列參數（R121.4）
            var result = await client.Runner.Run(tool, Arguments(schemaFile, settingsFile, model), Message(system, prompt, format.Schema),
                workspace, LLMClient.Timeout, cancel, line => conversation ??= ConversationIdIn(line));
            var parsed = Parse(result.Stdout);
            conversation ??= parsed.ConversationId;
            if (parsed.Output is { } output) return output;
            throw new CliAttemptException(parsed.Error is null ? FailureCauses.Cli(result) : FailureCause.CliError)
            {
                ToolMessage = parsed.Error ?? result.StderrTail(500), Answered = parsed.Answered,
            };
        }
        finally
        {
            if (conversation is { } id) RemoveConversation(client.AgyDataDirectory, id);
            TempDirectory.Delete(dir);
        }
    }

    /// <summary>沒有結果的原因（M§149.2）：登入看 agy login --status，額度看 agy usage --json，模型看 agy models；都不花額度</summary>
    async Task<LLMException?> Reason(ToolCommand tool, string message, CancellationToken cancel)
    {
        if (await client.LoginStatus(LLMProvider.Antigravity, cancel) is { LoggedIn: false }) return LLMException.NotLoggedIn("agy");
        if (await Query(tool, ["usage", "--json"], cancel) is { } usage && UsedUp(usage, model) is { } limit)
            return LLMException.CliLimited(LLMProvider.Antigravity, limit.ResetsAt, message);
        if (model.Length == 0 || await Query(tool, ["models"], cancel) is not { } list) return null;
        var models = Models(list);
        return models.Count == 0 || models.Contains(model) ? null : LLMException.ModelUnavailable(LLMProvider.Antigravity, model, chosen: true, message);
    }

    /// <summary>問 agy 一件事的輸出；失敗、執行不起來是 null</summary>
    async Task<string?> Query(ToolCommand tool, string[] arguments, CancellationToken cancel)
    {
        try
        {
            var result = await client.Runner.Run(tool, arguments, null, Path.GetTempPath(), TimeSpan.FromSeconds(20), cancel);
            return result.Succeeded ? result.Stdout : null;
        }
        catch (Exception e) when (ModelList.CannotRun(e)) { return null; }
    }

    internal readonly record struct Limit(DateTimeOffset? ResetsAt);

    /// <summary>agy usage --json 裡這個模型用的那一組有沒有用完、幾點恢復（好幾段都用完時取晚的，同 Mac 的 usedUp）；沒用完是 null。
    /// Gemini 的額度（每週、五小時）跟其他模型分開算；沒填模型時當成 Gemini</summary>
    internal static Limit? UsedUp(string output, string model)
    {
        if (((ModelList.Object(output)?["command"] as JsonObject)?["data"] as JsonObject)?["groups"] is not JsonArray groups) return null;
        var gemini = model.Length == 0 || model.StartsWith("gemini", StringComparison.Ordinal);
        var empty = groups.OfType<JsonObject>().SelectMany(g => (g["buckets"] as JsonArray ?? []).OfType<JsonObject>())
            .Where(b => (Str(b["id"]) ?? "").StartsWith("gemini", StringComparison.Ordinal) == gemini
                        && b["remaining_fraction"] is JsonValue v && v.TryGetValue<double>(out var left) && left <= 0).ToList();
        if (empty.Count == 0) return null;
        return new(empty.Select(b => DateTimeOffset.TryParse(Str(b["reset_time"]), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var date) ? date : (DateTimeOffset?)null).Max());
    }

    /// <summary>stream-json 一行裡的 conversation_id（step_update、result 都有）</summary>
    public static string? ConversationIdIn(string line) =>
        line.Contains("conversation_id") && ConversationIdPattern.Match(line) is { Success: true } m ? m.Groups[1].Value : null;

    static readonly System.Text.RegularExpressions.Regex ConversationIdPattern = new("\"conversation_id\"\\s*:\\s*\"([0-9A-Fa-f-]{36})\"");

    /// <summary>agy 的參數：stream-json 進出、schema 和這次的設定用檔案給、不認斜線指令；有填模型才加 --model</summary>
    public static List<string> Arguments(string schemaFile, string settingsFile, string model)
    {
        var args = new List<string> { "--input-format", "stream-json", "--output-format", "stream-json", "--json-schema", schemaFile,
            "--settings", settingsFile, "--disable-slash-commands" };
        if (model.Length > 0) args.AddRange(["--model", model]);
        return args;
    }

    /// <summary>stream-json 的一行使用者訊息。agy 沒有系統提示詞參數，放在前面；--json-schema 只在最後整理格式，
    /// 不在提示詞裡寫出 schema 時第一輪會自己發明格式（M§95.1 實測），所以照 OpenAI 相容 API 的退回做法把 schema 也寫進去（D24）。
    /// 非 ASCII 的字寫成 \uXXXX（JSON 的預設），標準輸入只有 ASCII</summary>
    public static string Message(string system, string prompt, string schema)
    {
        var text = system + "\n\n" + prompt + "\n\n" + OpenAICompatibleApi.SchemaInstruction + schema;
        return new JsonObject { ["event"] = "user", ["message"] = new JsonObject { ["content"] = text } }.ToJsonString() + "\n";
    }

    /// <summary>Output：結果的 JSON；Error：失敗的說明；ConversationId：這次的對話（要刪掉）；Answered：有 result 那一行</summary>
    public sealed record Parsed(string? Output = null, string? Error = null, string? ConversationId = null, bool Answered = true);

    /// <summary>最後一行 result：status 是 SUCCESS 時取 structured_output（沒有就從 response 取 JSON）；其他狀態取 error</summary>
    public static Parsed Parse(string stdout)
    {
        JsonObject? result = null;
        var lines = stdout.Split('\n');
        for (var i = lines.Length - 1; i >= 0 && result is null; i--)
            if (Json(lines[i].Trim()) is { } obj && Str(obj["event"]) == "result" && obj["result"] is JsonObject r) result = r;
        if (result is null) return new Parsed(Answered: false);
        var conversation = Str(result["conversation_id"]) is { Length: > 0 } c ? c : null;
        var status = Str(result["status"]);
        if (status != "SUCCESS")
            return new Parsed(Error: Str(result["error"]) is { Length: > 0 } e ? e : status, ConversationId: conversation);
        string? output = null;
        if (result["structured_output"] is JsonObject or JsonArray) output = result["structured_output"]!.ToJsonString();
        else if (Str(result["response"]) is { } response) output = FirstJsonObject(response);
        return new Parsed(output, output is null ? L.T("agy 沒有回傳 JSON") : null, conversation);
    }

    /// <summary>回應裡第一個完整的 JSON 物件（同 Mac 的 firstJSONObject，M§95.1）。agy 1.6.4 的 response 常是模型的回答後面再接一份結構化結果，
    /// 取第一個「{」到最後一個「}」會把兩份黏在一起。括號沒有收完（被截斷）是 null，不拿裡面的小物件充數；
    /// 空的 {} 不算（說明文字裡提到的，拿它當結果會存成空白的紀錄）</summary>
    internal static string? FirstJsonObject(string text)
    {
        for (var start = text.IndexOf('{'); start >= 0;)
        {
            int depth = 0, end = -1;
            bool inString = false, escaped = false;
            for (var i = start; i < text.Length && end < 0; i++)
            {
                var c = text[i];
                if (escaped) escaped = false;
                else if (inString) { if (c == '\\') escaped = true; else if (c == '"') inString = false; }
                else if (c == '"') inString = true;
                else if (c == '{') depth++;
                else if (c == '}' && --depth == 0) end = i;
            }
            if (end < 0) return null;
            var json = text[start..(end + 1)];
            if (Json(json) is { Count: > 0 }) return json;
            start = text.IndexOf('{', end + 1);
        }
        return null;
    }

    /// <summary>agy 沒有不留紀錄的參數，每次都會把整段對話存進 %USERPROFILE%\.gemini\antigravity-cli（D204）：只刪這次的對話檔和 brain 資料夾。
    /// id 一定要是 UUID（8-4-4-4-12）才刪；agy 改了存放方式時這裡什麼都不做</summary>
    public static void RemoveConversation(string root, string id)
    {
        if (!Guid.TryParseExact(id, "D", out _)) return;
        try { File.Delete(Path.Combine(root, "conversations", id + ".db")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try { Directory.Delete(Path.Combine(root, "brain", id), recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>agy models：一行一個「代號&lt;Tab&gt;名稱」，沒登入時結束代碼 1</summary>
    public async Task<List<string>> ListModels(CancellationToken cancel)
    {
        if (client.Tools.Find("agy") is not { } tool) return [];
        try
        {
            var result = await client.Runner.Run(tool, ["models"], null, Path.GetTempPath(), TimeSpan.FromSeconds(30), cancel);
            return result.Succeeded ? Models(result.Stdout) : [];
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException
                                  or System.ComponentModel.Win32Exception or InvalidOperationException) { return []; }
    }

    /// <summary>「代號&lt;Tab&gt;名稱」的代號；Tab 前後是空的行不算（同 Mac 的 split）</summary>
    public static List<string> Models(string output) =>
        [.. output.Split('\n').Select(l => l.TrimEnd('\r')).Select(l => (Line: l, Tab: l.IndexOf('\t')))
            .Where(x => x.Tab > 0 && x.Tab < x.Line.Length - 1).Select(x => x.Line[..x.Tab].Trim())];

    static JsonObject? Json(string text)
    {
        if (text.Length == 0) return null;
        try { return JsonNode.Parse(text) as JsonObject; } catch (JsonException) { return null; }
    }

    static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

/// <summary>暫存資料夾（SHIYIN_HOME\tmp 下，用完即刪）</summary>
public static class TempDirectory
{
    /// <summary>暫存資料夾的根目錄；app 啟動時設成 SHIYIN_HOME\tmp</summary>
    public static string Root { get; set; } = Path.Combine(Path.GetTempPath(), "shiyin");

    public static string Create()
    {
        var dir = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void Delete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// 企業伺服器的整理（R51、M§36.3、D123）：伺服器轉送 OpenAI 相容格式給公司設定的模型。提示詞照舊在 app 組好；
/// key 是登入企業伺服器拿到的 access token；被拒絕（401、403）時換一次 token 再送，換不到就是登入失效
/// </summary>
public sealed class EnterpriseApi(LLMClient client, string model) : ILLMBackend
{
    OpenAICompatibleApi Inner(IEnterpriseAccess access)
    {
        var baseUrl = access.BaseUrl;
        return new(client, model, (baseUrl ?? "").TrimEnd('/') + "/api/v1/llm")
        {
            Key = async cancel =>
            {
                var token = await access.AccessToken(cancel);
                // 等 token 的時候換了伺服器（加入連結）：新伺服器的 token 不能送到舊的伺服器
                if (access.BaseUrl != baseUrl)
                    throw LLMException.NotConfigured(access.IsCloud ? L.T("拾音雲端的登入已失效，請重新登入") : L.T("企業伺服器的登入已失效，請重新登入"));
                return token;
            },
            RequiresModel = false, Name = access.IsCloud ? L.T("拾音雲端") : L.T("公司的伺服器"), Language = access.Language, PlainServerErrors = true, Http = access.Http,
            CloudNeutral = access.IsCloud,
            Headers = () => LLMUse.Headers(OpenAICompatibleApi.WorkspaceHeaders(access)),
        };
    }

    public Task<string> GenerateJson(string system, string prompt, OutputFormat format, CancellationToken cancel) =>
        Send(api => api.GenerateJson(system, prompt, format, cancel));

    /// <summary>提問邊產生邊顯示（R161.9、M§36.3）：伺服器的 info 說支援才帶 stream（舊的伺服器可能把 stream 轉給上游、回看不懂的東西，D261）</summary>
    public Task<string> StreamJson(string system, string prompt, OutputFormat format, Action<string> onPartial, CancellationToken cancel) =>
        client.Enterprise?.StreamsLlm == true
            ? Send(api => api.StreamJson(system, prompt, format, onPartial, cancel))
            : GenerateJson(system, prompt, format, cancel);

    /// <summary>送出、換工作區、換 token 重送、登入失效的處理（一般和串流共用）</summary>
    async Task<string> Send(Func<OpenAICompatibleApi, Task<string>> request)
    {
        if (client.Enterprise is not { BaseUrl: not null } access)
            // 同 Mac 的 SummarizerProblem.enterpriseSignedOut（設定頁 R136.5 改名叫「帳號」）
            throw LLMException.NotConfigured(client.Enterprise?.IsCloud == true
                ? L.T("拾音雲端還沒登入或登入已失效，請到設定 → 帳號登入")
                : L.T("公司的伺服器還沒登入或登入已失效，請到設定 → 帳號登入"));
        try
        {
            return await request(Inner(access));
        }
        catch (LLMException e) when (e.Kind == LLMErrorKind.Rejected && e.ServerKind == "workspace_forbidden" && access.Workspace is not null)
        {
            // 不再是選的那個工作區的成員（M§109.2）：改用帳號的預設工作區再送一次（清掉之後 Workspace 是 null，不會再進來）
            access.ForgetWorkspace();
            return await Send(request);
        }
        catch (LLMException e) when (e.Kind == LLMErrorKind.Rejected)
        {
            access.InvalidateAccess();
            try { return await request(Inner(access)); }
            catch (LLMException again) when (again.Kind == LLMErrorKind.Rejected)
            {
                throw LLMException.NotConfigured(access.IsCloud ? L.T("拾音雲端的登入已失效，請重新登入") : L.T("企業伺服器的登入已失效，請重新登入"));
            }
        }
    }

    /// <summary>伺服器提供的模型（GET /api/v1/llm/models）</summary>
    public async Task<List<string>> ListModels(CancellationToken cancel) => (await Models(cancel))?.Select(m => m.Id).ToList() ?? [];

    /// <summary>公司在後台設定的模型（R51.1）：id 給伺服器、name 給人看；取不到是 null</summary>
    public async Task<List<EnterpriseModel>?> Models(CancellationToken cancel)
    {
        if (client.Enterprise is not { BaseUrl: not null } access) return null;
        try
        {
            using var r = new HttpRequestMessage(HttpMethod.Get, access.BaseUrl.TrimEnd('/') + "/api/v1/llm/models");
            r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await access.AccessToken(cancel));
            foreach (var (name, value) in OpenAICompatibleApi.WorkspaceHeaders(access) ?? new Dictionary<string, string>()) r.Headers.TryAddWithoutValidation(name, value);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeout.Token);
            using var response = await access.Http.SendAsync(r, linked.Token);
            if (!response.IsSuccessStatusCode) return null;
            var obj = JsonNode.Parse(await response.Content.ReadAsStringAsync(linked.Token)) as JsonObject;
            if (obj?["data"] is not JsonArray list) return null;
            return [.. list.OfType<JsonObject>().Where(m => m["id"]?.GetValue<string>() is { Length: > 0 }).Select(m =>
            {
                var id = m["id"]!.GetValue<string>();
                var name = m["name"]?.GetValue<string>() is { Length: > 0 } n ? n : id;
                return new EnterpriseModel(id, name, m["default"]?.GetValue<bool>() ?? false);
            })];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException or LLMException or InvalidOperationException) { return null; }
    }
}

/// <summary>公司在後台設定的一個整理模型（R51.1）</summary>
public sealed record EnterpriseModel(string Id, string Name, bool IsDefault);
