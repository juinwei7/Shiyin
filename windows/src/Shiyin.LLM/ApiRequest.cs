using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.LLM;

/// <summary>API 整理工具共用的 HTTP 送出與錯誤處理（M§8.4、§19.1、§21.14）</summary>
public static class ApiRequest
{
    public sealed record Response(int Status, JsonNode? Body, string Message)
    {
        public JsonObject Object => Body as JsonObject ?? [];
    }

    /// <summary>網路錯誤重試前等的時間：測試可以改短</summary>
    public static TimeSpan NetworkRetryDelay { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>伺服器忙時第幾次重試前等多久（R150.1、M§125.3）；測試改成 0</summary>
    public static TimeSpan[] RetryDelays { get; set; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];
    /// <summary>伺服器的 retry-after 最多照它等這麼久</summary>
    public static double MaxRetryAfterSeconds { get; set; } = 60;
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

    /// <summary>不檢查 HTTP 狀態（OpenAI 相容 API 要看錯誤內容決定要不要退回 JSON 模式）。
    /// 網路暫時出錯時自動重試一次（R20.5）；伺服器忙（429、5xx、529）最多重試 3 次，等得越來越久（R150、M§125.3）。
    /// 取消時馬上丟出 OperationCanceledException（等的時候也是）。
    /// maxBusyRetries：伺服器忙最多重試幾次；公司的伺服器、拾音雲端只重試一次（它們自己會重試上游的模型，app 再多送會重跑長的整理、多扣用量）</summary>
    public static async Task<Response> Fetch(HttpClient http, Func<HttpRequestMessage> makeRequest, string provider, CancellationToken cancel, int? maxBusyRetries = null)
    {
        var networkRetried = false;
        var busyRetries = 0;
        var busyLimit = Math.Min(maxBusyRetries ?? RetryDelays.Length, RetryDelays.Length);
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
                if (!networkRetried && IsRetryable(e))
                {
                    networkRetried = true;
                    LogInfo?.Invoke($"API request retry after network error {e.GetType().Name}");
                    await Task.Delay(NetworkRetryDelay, cancel);
                    continue;
                }
                throw LLMException.Unreachable(L.F("連不到 %@：%@", provider, e.Message));
            }
            using (message)
            {
                var data = await message.Content.ReadAsByteArrayAsync(cancel);
                var result = Parse(data, (int)message.StatusCode);
                // 429 是帳戶沒有額度時，等多久都不會好，不重試；伺服器自己的錯誤（有 kind，例如額度用完）是它的答覆，也不重試
                if (busyRetries < busyLimit && RetryableStatuses.Contains(result.Status) && !IsNoCredit(result) && !HasServerKind(result))
                {
                    // 伺服器說要等更久時照它的（最多 MaxRetryAfterSeconds）
                    var header = message.Headers.TryGetValues("retry-after", out var values) ? values.FirstOrDefault() : null;
                    var asked = double.TryParse(header, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
                        && seconds > 0 ? Math.Min(MaxRetryAfterSeconds, seconds) : 0;
                    var wait = Math.Max(RetryDelays[busyRetries].TotalSeconds, asked);
                    busyRetries++;
                    LogInfo?.Invoke($"API request retry {busyRetries} after HTTP {result.Status}, wait {wait:0}s");
                    await Task.Delay(TimeSpan.FromSeconds(wait), cancel);
                    continue;
                }
                return result;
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
        var networkRetried = false;
        var busyRetries = 0;
        // 同 Fetch：公司的伺服器、拾音雲端只重試一次
        var busyLimit = Math.Min(maxBusyRetries ?? RetryDelays.Length, RetryDelays.Length);
        using var timeout = new CancellationTokenSource(LLMClient.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeout.Token);
        while (true)
        {
            HttpResponseMessage message;
            try { message = await http.SendAsync(makeRequest(), HttpCompletionOption.ResponseHeadersRead, linked.Token); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
            {
                if (!networkRetried && IsRetryable(e))
                {
                    networkRetried = true;
                    LogInfo?.Invoke($"API stream retry after network error {e.GetType().Name}");
                    await Task.Delay(NetworkRetryDelay, cancel);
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
                if (busyRetries < busyLimit && RetryableStatuses.Contains(result.Status) && !IsNoCredit(result) && !HasServerKind(result))
                {
                    var header = message.Headers.TryGetValues("retry-after", out var values) ? values.FirstOrDefault() : null;
                    var asked = double.TryParse(header, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
                        && seconds > 0 ? Math.Min(MaxRetryAfterSeconds, seconds) : 0;
                    var wait = Math.Max(RetryDelays[busyRetries].TotalSeconds, asked);
                    busyRetries++;
                    LogInfo?.Invoke($"API stream retry {busyRetries} after HTTP {result.Status}, wait {wait:0}s");
                    await Task.Delay(TimeSpan.FromSeconds(wait), cancel);
                    continue;
                }
                if (result.Status != 200 && !allowErrors) throw Error(result, provider);
                return result;
            }
        }
    }

    /// <summary>公司的伺服器、拾音雲端自己的錯誤（M§36.2 的 {"error": {"kind", …}}）：只看有沒有</summary>
    static bool HasServerKind(Response response) => (response.Object["error"] as JsonObject)?["kind"] is JsonValue kind && kind.TryGetValue<string>(out _);

    /// <summary>網路暫時出錯（逾時、斷線、連不到主機、DNS）才重試</summary>
    static bool IsRetryable(Exception e) => e switch
    {
        OperationCanceledException => true,
        HttpRequestException { InnerException: SocketException s } => s.SocketErrorCode is SocketError.TimedOut or SocketError.ConnectionRefused
            or SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.HostNotFound or SocketError.HostUnreachable
            or SocketError.NetworkUnreachable or SocketError.NetworkDown or SocketError.TryAgain,
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError } => true,
        _ => false,
    };

    static Response Parse(byte[] data, int status)
    {
        JsonNode? parsed = null;
        try { parsed = JsonNode.Parse(data); } catch (JsonException) { }
        // Gemini 的 Interactions API 把錯誤包在陣列裡：[{"error": {...}}]（M§19.2）
        var error = (parsed as JsonObject)?["error"] as JsonObject ?? ((parsed as JsonArray)?.FirstOrDefault() as JsonObject)?["error"] as JsonObject;
        var message = error?["message"]?.GetValue<string>() ?? Encoding.UTF8.GetString(data, 0, Math.Min(300, data.Length));
        return new Response(status, parsed, message);
    }

    static bool IsNoCredit(Response r)
    {
        var message = r.Message.ToLowerInvariant();
        return r.Status == 429 && new[] { "credit", "quota", "billing" }.Any(message.Contains);
    }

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

    public static LLMException Error(Response r, string provider)
    {
        var status = r.Status;
        // Gemini 的 key 錯誤是 HTTP 400 加上「API key not valid」
        var keyProblem = status == 401 || (status == 400 && r.Message.Contains("API key", StringComparison.OrdinalIgnoreCase));
        var noCredit = IsNoCredit(r);
        var hint = keyProblem ? L.T("（API key 錯誤或已失效）")
            : noCredit ? L.T("（帳戶沒有額度，要到服務的網站加值）")
            : status == 429 ? L.T("（超過用量限制，請稍後再試）") : "";
        var text = L.F("%@ 回傳 HTTP %lld%@：%@", provider, (long)status, hint, r.Message);
        // 設定問題和用量上限分開（M§34.4）：key 錯誤或沒權限要改設定，429 等一下或加值
        if (keyProblem || status == 403) return LLMException.Rejected(text);
        if (status == 429) return LLMException.Limited(text);
        return LLMException.Failed(text, FailureCauses.Http(status));
    }

    public static StringContent Json(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");
}
