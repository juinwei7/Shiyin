using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.LLM;

/// <summary>API 整理工具共用的 HTTP 送出與錯誤處理（M§8.4、§19.1、§21.14）</summary>
public static class ApiRequest
{
    /// <summary>Message：錯誤回應裡的訊息，沒有的話是回應開頭的原文；只給使用者看，不拿來判斷（R180）</summary>
    public sealed record Response(int Status, JsonNode? Body, string Message)
    {
        public JsonObject Object => Body as JsonObject ?? [];
        /// <summary>錯誤的代號（M§149.3）：error 的 code、type、status，和 details 裡的 reason</summary>
        public IReadOnlySet<string> Codes { get; init; } = new HashSet<string>();
        /// <summary>伺服器在回應裡說幾秒後再試（Google 的 details[].retryDelay）</summary>
        public double? RetryDelay { get; init; }
        /// <summary>滿的是一天的用量（Google 的 details[].violations[].quotaId）：等一下不會好，RetryDelay 這時也不準</summary>
        public bool DailyLimit { get; init; }
    }

    /// <summary>網路錯誤重試前等的時間：測試可以改短</summary>
    public static TimeSpan NetworkRetryDelay { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>伺服器忙時第幾次重試前等多久（R150.1、M§125.3）；測試改成 0</summary>
    public static TimeSpan[] RetryDelays { get; set; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];
    /// <summary>伺服器的 retry-after 最多照它等這麼久</summary>
    public static double MaxRetryAfterSeconds { get; set; } = 60;
    /// <summary>429 說要等超過這麼久（三次、每次最多 60 秒）就不試了</summary>
    const double HopelessSeconds = 3 * 60;
    /// <summary>重試時寫一行 log（這個專案沒有 Log，AppHost 接到 Services 的 Log.Info）；只寫狀態碼、次數、秒數</summary>
    public static Action<string>? LogInfo { get; set; }

    /// <summary>送出請求，HTTP 狀態不是 200 時丟出看得懂的錯誤</summary>
    public static async Task<JsonObject> Send(HttpClient http, Func<HttpRequestMessage> request, string provider, CancellationToken cancel)
    {
        var response = await Fetch(http, request, provider, cancel);
        if (response.Status != 200) throw Error(response, provider);
        return response.Object;
    }

    /// <summary>529：Anthropic 的伺服器過載（R150.2）</summary>
    static readonly int[] RetryableStatuses = [429, 500, 502, 503, 504, 529];

    /// <summary>
    /// 一次請求要不要重試、等多久（M§21.14、§125.3，同 Mac 的 APIRequest.Retry）：Fetch、Stream 共用，規則只寫在這裡。
    /// 網路暫時出錯重試一次；伺服器忙（429、5xx、529）最多重試 3 次，等得越來越久，伺服器說要等更久時照它的（最多 MaxRetryAfterSeconds）
    /// </summary>
    internal sealed class Retry(string label, int? maxBusyRetries)
    {
        readonly int busyLimit = Math.Min(maxBusyRetries ?? RetryDelays.Length, RetryDelays.Length);
        bool networkRetried;
        int busyRetries;

        /// <summary>連線出錯：等多久再送；null 是不重試</summary>
        public TimeSpan? DelayAfter(Exception e)
        {
            if (networkRetried || !NetworkStatus.IsUnreachable(e)) return null;
            networkRetried = true;
            LogInfo?.Invoke($"API {label} retry after network error {e.GetType().Name}");
            return NetworkRetryDelay;
        }

        /// <summary>伺服器的答覆：等多久再送；null 是照這個答覆處理。
        /// 429 是帳戶沒有額度、一天的用量用完時，等一下不會好，不重試；伺服器自己的錯誤（有 kind，例如額度用完）是它的答覆，也不重試</summary>
        public TimeSpan? DelayAfter(Response response, string? retryAfter)
        {
            if (busyRetries >= busyLimit || !RetryableStatuses.Contains(response.Status) || IsNoCredit(response) || response.DailyLimit
                || HasServerKind(response)) return null;
            var asked = Math.Max(Seconds(retryAfter), response.RetryDelay ?? 0);
            // 用太多，而且它說要等的時間比三次加起來還久：一定等不到，直接回失敗
            if (response.Status == 429 && asked > HopelessSeconds) return null;
            var wait = Math.Max(RetryDelays[busyRetries].TotalSeconds, Math.Min(MaxRetryAfterSeconds, asked));
            busyRetries++;
            LogInfo?.Invoke($"API {label} retry {busyRetries} after HTTP {response.Status}, wait {wait:0}s");
            return TimeSpan.FromSeconds(wait);
        }
    }

    static string? RetryAfter(HttpResponseMessage message) => message.Headers.TryGetValues("retry-after", out var values) ? values.FirstOrDefault() : null;

    /// <summary>不檢查 HTTP 狀態（OpenAI 相容 API 要看錯誤內容決定要不要退回 JSON 模式）。
    /// 網路暫時出錯時自動重試一次（R20.5）；伺服器忙（429、5xx、529）最多重試 3 次，等得越來越久（R150、M§125.3）。
    /// 取消時馬上丟出 OperationCanceledException（等的時候也是）。
    /// maxBusyRetries：伺服器忙最多重試幾次；公司的伺服器、拾音雲端只重試一次（它們自己會重試上游的模型，app 再多送會重跑長的整理、多扣用量）</summary>
    public static async Task<Response> Fetch(HttpClient http, Func<HttpRequestMessage> makeRequest, string provider, CancellationToken cancel, int? maxBusyRetries = null)
    {
        var retry = new Retry("request", maxBusyRetries);
        while (true)
        {
            HttpResponseMessage message;
            try
            {
                using var timeout = new CancellationTokenSource(LLMClient.Timeout);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeout.Token);
                message = await http.SendAsync(makeRequest(), linked.Token);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
            {
                if (retry.DelayAfter(e) is { } wait)
                {
                    await Task.Delay(wait, cancel);
                    continue;
                }
                throw LLMException.Unreachable(L.F("連不到 %@：%@", provider, e.Message));
            }
            using (message)
            {
                var data = await message.Content.ReadAsByteArrayAsync(cancel);
                var result = Parse(data, (int)message.StatusCode);
                if (retry.DelayAfter(result, RetryAfter(message)) is not { } wait) return result;
                await Task.Delay(wait, cancel);
            }
        }
    }

    /// <summary>
    /// 送出要串流的請求（M§136.2，同 Mac 的 APIRequest.stream）：HTTP 200 而且是 text/event-stream 時，一行一行把 data: 後面的字交給 onData（[DONE] 也交），回 null。
    /// 不是 200 時照 Fetch 的規則重試，最後丟同樣的錯誤（allowErrors 時回 Response 給呼叫的人看）；200 但不是 event-stream 時讀完、回 Response。
    /// 還沒收到任何資料前的網路錯誤照 Fetch 重試一次，收到之後斷線丟 Unreachable；取消丟 OperationCanceledException
    /// </summary>
    public static async Task<Response?> Stream(HttpClient http, Func<HttpRequestMessage> makeRequest, string provider, Action<string> onData,
                                               CancellationToken cancel, bool allowErrors = false, int? maxBusyRetries = null)
    {
        var retry = new Retry("stream", maxBusyRetries);   // 同 Fetch：公司的伺服器、拾音雲端只重試一次
        using var timeout = new CancellationTokenSource(LLMClient.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeout.Token);
        while (true)
        {
            HttpResponseMessage message;
            try { message = await http.SendAsync(makeRequest(), HttpCompletionOption.ResponseHeadersRead, linked.Token); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
            {
                if (retry.DelayAfter(e) is { } wait)
                {
                    await Task.Delay(wait, cancel);
                    continue;
                }
                throw LLMException.Unreachable(L.F("連不到 %@：%@", provider, e.Message));
            }
            using (message)
            {
                var status = (int)message.StatusCode;
                var eventStream = message.Content.Headers.ContentType?.MediaType?.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase) == true;
                if (status == 200 && eventStream)
                {
                    try
                    {
                        using var reader = new StreamReader(await message.Content.ReadAsStreamAsync(linked.Token), Encoding.UTF8);
                        while (await reader.ReadLineAsync(linked.Token) is { } line)
                        {
                            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                            var payload = line[5..].Trim();
                            onData(payload);
                            // OpenAI 相容的結束記號：交出去之後就結束，不等連線關掉（同 Mac）
                            if (payload == "[DONE]") break;
                        }
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
                    catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
                    {
                        throw LLMException.Unreachable(L.F("連不到 %@：%@", provider, e.Message));
                    }
                    return null;
                }
                // 不是串流：讀完整個回應，照 Fetch 的規則處理
                var result = Parse(await message.Content.ReadAsByteArrayAsync(linked.Token), status);
                if (retry.DelayAfter(result, RetryAfter(message)) is { } wait)
                {
                    await Task.Delay(wait, cancel);
                    continue;
                }
                if (result.Status != 200 && !allowErrors) throw Error(result, provider);
                return result;
            }
        }
    }

    /// <summary>公司的伺服器、拾音雲端自己的錯誤（M§36.2 的 {"error": {"kind", …}}）：只看有沒有</summary>
    internal static bool HasServerKind(Response response) => (response.Object["error"] as JsonObject)?["kind"] is JsonValue kind && kind.TryGetValue<string>(out _);

    internal static Response Parse(byte[] data, int status)
    {
        JsonNode? parsed = null;
        try { parsed = JsonNode.Parse(data); } catch (JsonException) { }
        // Gemini 的 Interactions API 把錯誤包在陣列裡：[{"error": {...}}]（M§19.2）
        var error = (parsed as JsonObject)?["error"] as JsonObject ?? ((parsed as JsonArray)?.FirstOrDefault() as JsonObject)?["error"] as JsonObject;
        var message = Text(error?["message"]) ?? Encoding.UTF8.GetString(data, 0, Math.Min(300, data.Length));
        var details = (error?["details"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        // xAI 的代號在最外層：{"code": "invalid-argument", "error": "一句話"}（M§149.3）
        var source = error ?? parsed as JsonObject;
        var codes = new[] { "code", "type", "status" }.Select(k => Text(source?[k])).Concat(details.Select(d => Text(d["reason"]))).OfType<string>();
        // Google 的 QuotaFailure：滿的是哪一種額度，例如 GenerateRequestsPerDayPerProjectPerModel-FreeTier
        var quotas = details.SelectMany(d => d["violations"] as JsonArray ?? []).OfType<JsonObject>().Select(v => Text(v["quotaId"])).OfType<string>();
        // 「34s」「34.07s」
        var delays = details.Select(d => Text(d["retryDelay"])).Where(t => t?.EndsWith('s') == true).Select(t => Seconds(t![..^1])).ToList();
        return new Response(status, parsed, message)
        {
            Codes = codes.ToHashSet(), RetryDelay = delays.Count > 0 ? delays.Max() : null,
            DailyLimit = quotas.Any(q => q.Contains("PerDay", StringComparison.Ordinal)),
        };
    }

    static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>秒數；看不懂、不是正的都是 0</summary>
    static double Seconds(string? text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 0;

    /// <summary>帳戶沒有額度（要加值，等多久都不會好）：HTTP 402、OpenAI 的 insufficient_quota、Anthropic 的 billing_error。
    /// Gemini 一分鐘用太多是 429 RESOURCE_EXHAUSTED，等一下就好，不算</summary>
    static bool IsNoCredit(Response r) => r.Status == 402 || r.Codes.Contains("insufficient_quota") || r.Codes.Contains("billing_error");

    /// <summary>
    /// 企業伺服器自己的錯誤（M§36.2 的 {"error": {"kind", "message"}}）：只用伺服器的訊息（R51.6）；
    /// 轉送的模型回的錯誤沒有 kind，回傳 null 照一般的寫法
    /// </summary>
    public static LLMException? ServerError(Response r)
    {
        if (r.Object["error"] is not JsonObject error || error["kind"] is not JsonValue kind || !kind.TryGetValue<string>(out var kindText)
            || error["message"] is not JsonValue m || !m.TryGetValue<string>(out var message) || message.Length == 0) return null;
        // 拾音雲端的額度用完（M§109.4）：自己組字（用了多少、哪天重算），不是 key 的問題
        if (kindText == "quota_exceeded") return new LLMException(LLMErrorKind.Quota, CloudQuota.Parse(error).Text) { ServerKind = kindText };
        return r.Status switch
        {
            401 or 403 => new LLMException(LLMErrorKind.Rejected, message) { ServerKind = kindText },
            429 => new LLMException(LLMErrorKind.Limited, message) { ServerKind = kindText },
            _ => new LLMException(LLMErrorKind.Failed, message, FailureCauses.Http(r.Status)) { ServerKind = kindText },
        };
    }

    /// <summary>note：接在後面另起一行的說明；keyRejected：呼叫的人已經確定是 key 的問題（回 400、代號只說參數不對的服務）</summary>
    public static LLMException Error(Response r, string provider, string? note = null, bool keyRejected = false)
    {
        var status = r.Status;
        // Gemini 的 key 錯誤是 HTTP 400，代號 API_KEY_INVALID
        var keyProblem = keyRejected || status == 401 || r.Codes.Contains("API_KEY_INVALID");
        // 額度用完（等多久都不會好，要加值）和短時間內用太多是兩件事
        var noCredit = IsNoCredit(r);
        var hint = keyProblem ? L.T("（API key 錯誤或已失效）")
            : noCredit ? L.T("（帳戶沒有額度，要到服務的網站加值）")
            : r.DailyLimit ? L.T("（今天的用量用完了，明天再試，或換一個模型）")
            : status == 429 ? L.T("（超過用量限制，請稍後再試）") : "";
        var text = L.F("%@ 回傳 HTTP %lld%@：%@", provider, (long)status, hint, r.Message) + (note is null ? "" : "\n" + note);
        // 設定問題和用量上限分開（M§34.4）：key 錯誤或沒權限要改設定，429 等一下或加值
        if (keyProblem) return LLMException.Rejected(text);
        if (noCredit || status == 429) return LLMException.Limited(text);
        if (status == 403) return LLMException.Rejected(text);
        return LLMException.Failed(text, FailureCauses.Http(status));
    }

    public static StringContent Json(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");
}
