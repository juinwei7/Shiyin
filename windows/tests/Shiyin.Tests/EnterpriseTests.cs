using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Notes;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 企業伺服器（R49～R51、M§36、design-windows §12.11）：用本機的假伺服器（照 M§36.2 的 API）測登入、換 token、
/// 上傳續傳、等伺服器、改在這台電腦轉錄、整理
/// </summary>
public sealed partial class EnterpriseTests : IDisposable
{
    /// <summary>照 M§36.2 的假伺服器：一個工作、一個帳號，可以設定失敗</summary>
    sealed partial class FakeEnterprise : IDisposable
    {
        public readonly TestServer Server = new();
        public readonly List<string> Requests = [];
        /// <summary>換 token 的請求帶的電腦代號（M§36.2、D272）</summary>
        public readonly List<(string Grant, string? Key)> DeviceKeys = [];
        public string? Code;
        public string? Challenge;
        public string Refresh = "refresh-1";
        public string Access = "access-1";
        /// <summary>登入的是誰（換帳號時改）</summary>
        public string Email = "amy@example.com";
        public int AccessExpiresIn = 3600;
        public bool RejectRefresh;
        /// <summary>收到換 token 的要求、還沒回之前</summary>
        public Func<Task>? OnRefresh;
        public bool Disabled;
        public bool Down;
        /// <summary>路上的東西擋下來（防火牆、代理、飯店網路的登入頁）：每個請求都回這個狀態和一頁網頁，沒有伺服器的 kind（D299）</summary>
        public int? Blocked;
        /// <summary>只擋這幾個（方法、路徑），例如只擋上傳、查狀態照通；null 是全部都擋</summary>
        public Func<string, string, bool>? BlockedOnly;
        /// <summary>每個 PATCH 只收這麼多位元組就回 503（收到的留著）：網路很差、每次斷掉但有往前</summary>
        public int PatchBytes;
        public bool Llm = true;
        /// <summary>公司讓不讓 AI 工具讀取會議（R69.6）；null 是舊的伺服器（info 沒有這個欄位）</summary>
        public bool? Mcp;
        /// <summary>info 的 llmStream（R161.9）；LlmStreamBodies：收到的整理請求有沒有帶 stream</summary>
        public bool LlmStream;
        public readonly List<bool> LlmStreamRequested = [];
        /// <summary>串流到一半送伺服器自己的錯誤事件（M§36.2）</summary>
        public bool LlmStreamError;
        /// <summary>送完 [DONE] 不關連線（proxy 沒關好的情況）</summary>
        public bool LlmStreamKeepOpen;
        /// <summary>伺服器轉錄的模組（R50.9）：null 是舊的伺服器（沒有 enabled）</summary>
        public bool? TranscriptionEnabled;
        /// <summary>公司伺服器的模組（R142）：info 的 branding、deviceRetention、watermark；Logo 是 /branding/logo 回的圖</summary>
        public JsonObject? Branding, Retention, Watermark;
        /// <summary>伺服器用外部服務轉錄（R143）：info 的 transcription.external</summary>
        public JsonObject? External;
        public byte[]? Logo;
        /// <summary>公司詞彙表（R53）；null 是舊的伺服器（404）</summary>
        public List<string>? GlossaryTerms = [];
        // 工作
        public byte[] Received = [];
        public long Expected;
        public string? Sha;
        public string JobStatus = "none";
        public int StatusPolls;
        public bool Diarize;
        public string? LastSettings;
        public int CreateCount;
        /// <summary>查狀態時先照這裡回（伺服器回不認得的狀態、把工作清掉）；用完才照真的狀態</summary>
        public readonly Queue<string> StatusScript = new();
        /// <summary>查狀態一律回 404 not_found（伺服器留不住工作）</summary>
        public bool JobGone;
        /// <summary>回結果之前先做這件事（測試在這時候取消工作）</summary>
        public Action? OnResult;
        /// <summary>建好工作、回應之前先做這件事（測試在這時候改會議）</summary>
        public Action? OnCreate;
        /// <summary>問轉錄狀態時叫一次（測轉到一半的事）</summary>
        public Action? OnPoll;
        /// <summary>前幾個工作收齊之後狀態一直停在上傳中（驗證整個檔時連線斷了，M§36.2）</summary>
        public int StuckUploads;
        /// <summary>收到第一塊之後伺服器忙（代理、伺服器出狀況）：之後的請求都回 503，直到測試清掉 Busy</summary>
        public bool DropAfterFirstChunk;
        public bool Busy;
        /// <summary>轉完了、沒有任何段落</summary>
        public bool EmptyResult;
        /// <summary>之後的請求都回 500 server_error（伺服器出錯，R93 算「連不上」）</summary>
        public bool ServerError;
        public string? LastLlmAuth;
        public int LlmRejectsLeft;
        /// <summary>整理要回的錯誤（R51.6）：伺服器自己的（有 kind）或轉送的模型的</summary>
        public (int Status, JsonObject Body)? LlmReply;
        public string Name = "測試公司";
        /// <summary>info、換 token 回這段原文（型別不對的回應）</summary>
        public string? InfoBody;
        public string? TokenBody;
        /// <summary>這個路徑回 307 轉到 RedirectTo（同一個路徑）</summary>
        public string? RedirectPath;
        public string? RedirectTo;
        /// <summary>HEAD、PATCH 回這個 Upload-Offset（PATCH 不收）：不合理的位置</summary>
        public string? HeadOffset;
        public string? PatchOffset;
        public string? LastLogoutAuth;
        /// <summary>前幾個 PATCH 只收 64 KB 就不讀、不回（連線還在、送不出去，R165）；停多久</summary>
        public int StallPatches;
        public TimeSpan StallFor = TimeSpan.FromSeconds(15);

        public FakeEnterprise() => Server.Handle = Handle;

        async Task Handle(HttpListenerContext c)
        {
            var path = c.Request.Url!.AbsolutePath;
            var method = c.Request.HttpMethod;
            lock (Requests) Requests.Add($"{method} {path}");
            if (Down) { c.Response.Abort(); return; }
            if (method == "PATCH" && Interlocked.Decrement(ref StallPatches) >= 0)
            {
                var some = new byte[64 * 1024];
                await c.Request.InputStream.ReadAtLeastAsync(some, some.Length, throwOnEndOfStream: false);
                await Task.Delay(StallFor);
                c.Response.Abort();
                return;
            }
            using var reader = new MemoryStream();
            await c.Request.InputStream.CopyToAsync(reader);
            var body = reader.ToArray();
            if (Blocked is { } blocked && BlockedOnly?.Invoke(method, path) != false) { await Text(c, blocked, "<html>請先登入網路</html>"); return; }
            var auth = c.Request.Headers["Authorization"];
            bool Authorized() => auth == "Bearer " + Access && !Disabled;
            if (path == RedirectPath)
            {
                c.Response.StatusCode = 307;
                c.Response.RedirectLocation = RedirectTo + path;
                c.Response.Close();
                return;
            }
            switch (method, path)
            {
                case ("GET", "/api/v1/info") when InfoBody is not null:
                    await Text(c, 200, InfoBody);
                    return;
                case ("GET", "/api/v1/info"):
                    var info = new JsonObject
                    {
                        ["server"] = "shiyin", ["apiVersion"] = 1, ["minAppApi"] = 1, ["name"] = Name, ["version"] = "1.0.0",
                        ["maxAudioSeconds"] = 28800, ["transcription"] = new JsonObject { ["engine"] = "breeze" }, ["llm"] = Llm,
                    };
                    if (TranscriptionEnabled is bool enabled) info["transcription"]!["enabled"] = enabled;
                    if (External is not null) { info["transcription"]!["engine"] = External["provider"]!.DeepClone(); info["transcription"]!["external"] = External.DeepClone(); }
                    if (Mcp is bool mcp) info["mcp"] = mcp;
                    if (Sharing is not null) info["sharing"] = Sharing.DeepClone();
                    if (Cloud) info["cloud"] = true;
                    if (Languages is not null) info["transcription"]!["languages"] = Languages.DeepClone();
                    if (FreePlan is not null) info["freePlan"] = FreePlan.DeepClone();
                    InfoRequests++;
                    if (Branding is not null) info["branding"] = Branding.DeepClone();
                    if (Retention is not null) info["deviceRetention"] = Retention.DeepClone();
                    if (Watermark is not null) info["watermark"] = Watermark.DeepClone();
                    if (Records) info["records"] = new JsonObject { ["enabled"] = true };
                    if (LlmStream) info["llmStream"] = true;
                    await Json(c, 200, info);
                    return;
                case ("GET", "/branding/logo") when Logo is not null:
                    c.Response.StatusCode = 200;
                    c.Response.ContentType = "image/png";
                    await c.Response.OutputStream.WriteAsync(Logo);
                    c.Response.Close();
                    return;
                case ("GET", "/login"):
                    Challenge = c.Request.QueryString["code_challenge"];
                    await Text(c, 200, "<form>dev</form>");
                    return;
                case ("POST", "/login/dev"):
                {
                    var form = Encoding.UTF8.GetString(body).Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
                    Code = "code-" + Guid.NewGuid().ToString("N");
                    var url = $"shiyin://auth?code={Code}&state={Uri.EscapeDataString(form["state"])}";
                    await Text(c, 200, $"<script>window.location.replace(\"{url}\");</script>");
                    return;
                }
                case ("POST", "/api/v1/auth/token"):
                {
                    var o = JsonNode.Parse(body)!.AsObject();
                    lock (Requests) DeviceKeys.Add((o["grant_type"]!.GetValue<string>(), o["deviceKey"]?.GetValue<string>()));
                    if (o["grant_type"]!.GetValue<string>() == "refresh_token" && OnRefresh is { } refreshing) await refreshing();
                    if (o["grant_type"]!.GetValue<string>() == "authorization_code")
                    {
                        var verifier = o["code_verifier"]!.GetValue<string>();
                        var computed = EnterpriseServer.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
                        if (o["code"]!.GetValue<string>() != Code || computed != Challenge || o["platform"]!.GetValue<string>() != "windows")
                        { await Error(c, 400, "bad_request"); return; }
                    }
                    else if (RejectRefresh || o["refresh_token"]!.GetValue<string>() != Refresh) { await Error(c, 401, "unauthorized"); return; }
                    else if (Disabled) { await Error(c, 403, "forbidden", "這個帳號已經被管理者停用"); return; }
                    if (TokenBody is not null) { await Text(c, 200, TokenBody); return; }
                    Refresh = "refresh-" + Guid.NewGuid().ToString("N");
                    Access = "access-" + Guid.NewGuid().ToString("N");
                    await Json(c, 200, new JsonObject
                    {
                        ["access_token"] = Access, ["expires_in"] = AccessExpiresIn, ["refresh_token"] = Refresh,
                        ["user"] = new JsonObject { ["email"] = Email, ["name"] = "Amy" },
                    });
                    return;
                }
                case ("POST", "/api/v1/auth/logout"):
                    LastLogoutAuth = auth;
                    c.Response.StatusCode = 204;
                    c.Response.Close();
                    return;
            }
            // 拾音雲端的工作區（M§109.2）：記下帶了哪個；不是成員的回 403 workspace_forbidden
            if (Authorized() && Cloud)
            {
                var workspace = c.Request.Headers["X-Shiyin-Workspace"];
                lock (Requests) WorkspaceHeaders.Add($"{method} {path} {workspace ?? "-"}");
                if (path == "/api/v1/llm/chat/completions")
                    lock (Requests) UseHeaders.Add($"{c.Request.Headers["X-Shiyin-Purpose"] ?? "-"} {c.Request.Headers["X-Shiyin-Meeting"] ?? "-"}");
                if (workspace is not null && !Workspaces.Any(w => w.Id == workspace)) { await Error(c, 403, "workspace_forbidden", "你不是這個工作區的成員"); return; }
            }
            // 分享會議（M§99.2）：用連結打開的不用登入
            if (await HandleShare(c, method, path, body, Authorized())) return;
            if (!Authorized()) { await Error(c, Disabled ? 403 : 401, Disabled ? "forbidden" : "unauthorized"); return; }
            if (Busy) { await Error(c, 503, "busy", "伺服器忙"); return; }
            if (ServerError) { await Error(c, 500, "server_error", "伺服器出錯"); return; }
            if (await HandleCloud(c, method, path)) return;
            if (await HandleRecords(c, method, path, body)) return;
            if (await HandleAnnouncements(c, method, path)) return;
            if (method == "GET" && path == "/api/v1/glossary")
            {
                if (GlossaryTerms is null) { await Error(c, 404, "not_found"); return; }
                await Json(c, 200, new JsonObject { ["terms"] = new JsonArray([.. GlossaryTerms.Select(t => (JsonNode)t)]), ["updatedAt"] = "2026-10-27T12:00:00Z" });
                return;
            }
            if (method == "GET" && path == "/api/v1/llm/models")
            {
                await Json(c, 200, JsonNode.Parse("""{"object":"list","data":[{"id":"gemma-3-27b","name":"機房的 Gemma 3","default":true},{"id":"claude-sonnet-5-5","name":"Claude"}]}""")!.AsObject());
                return;
            }
            if (method == "POST" && path == "/api/v1/llm/chat/completions")
            {
                LastLlmAuth = auth;
                if (LlmRejectsLeft-- > 0) { await Error(c, 401, "unauthorized"); return; }
                if (LlmReply is { } reply) { await Json(c, reply.Status, reply.Body); return; }
                var streamed = JsonNode.Parse(body)?["stream"]?.GetValue<bool>() == true;
                lock (Requests) LlmStreamRequested.Add(streamed);
                if (streamed)
                {
                    // M§36.2：註解行、chat.completion.chunk 一段一段、最後 [DONE]；LlmStreamError 時中途改送錯誤事件
                    c.Response.StatusCode = 200;
                    c.Response.ContentType = "text/event-stream";
                    c.Response.SendChunked = true;
                    var lines = new List<string> { ": ping" };
                    foreach (var piece in new[] { "{\"answer\"", ":\"好", "的\"}" })
                        lines.Add("data: " + new JsonObject { ["object"] = "chat.completion.chunk", ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = new JsonObject { ["content"] = piece } }) }.ToJsonString());
                    if (LlmStreamError)
                        lines[^1] = "data: " + new JsonObject { ["error"] = new JsonObject { ["kind"] = "server_error", ["message"] = "整理的模型中途出錯了" } }.ToJsonString();
                    else
                    {
                        lines.Add("data: " + new JsonObject { ["object"] = "chat.completion.chunk", ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = new JsonObject(), ["finish_reason"] = "stop" }) }.ToJsonString());
                        lines.Add("data: [DONE]");
                    }
                    foreach (var line in lines)
                    {
                        await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n\n"));
                        await c.Response.OutputStream.FlushAsync();
                    }
                    if (LlmStreamKeepOpen) await Task.Delay(TimeSpan.FromSeconds(20));
                    c.Response.Close();
                    return;
                }
                await Json(c, 200, JsonNode.Parse("""{"choices":[{"message":{"content":"{\"answer\":\"好\"}"},"finish_reason":"stop"}]}""")!.AsObject());
                return;
            }
            if (method == "POST" && path == "/api/v1/transcriptions")
            {
                var o = JsonNode.Parse(body)!.AsObject();
                LastSettings = o["settings"]!.ToJsonString();
                Diarize = o["settings"]!["diarize"]!.GetValue<bool>();
                Expected = o["audio"]!["bytes"]!.GetValue<long>();
                Sha = o["audio"]!["sha256"]!.GetValue<string>();
                Received = [];
                JobStatus = "uploading";
                CreateCount++;
                OnCreate?.Invoke();
                await Json(c, 201, new JsonObject { ["id"] = "job1", ["status"] = "uploading" });
                return;
            }
            if (!path.StartsWith("/api/v1/transcriptions/job1", StringComparison.Ordinal) || JobStatus == "none") { await Error(c, 404, "not_found"); return; }
            switch (method, path)
            {
                case ("HEAD", "/api/v1/transcriptions/job1/audio"):
                    c.Response.Headers["Upload-Offset"] = HeadOffset ?? Received.Length.ToString();
                    c.Response.StatusCode = 200;
                    c.Response.Close();
                    return;
                case ("PATCH", "/api/v1/transcriptions/job1/audio"):
                {
                    var offset = long.Parse(c.Request.Headers["Upload-Offset"]!);
                    if (PatchOffset is not null)
                    {
                        c.Response.Headers["Upload-Offset"] = PatchOffset;
                        c.Response.StatusCode = 204;
                        c.Response.Close();
                        return;
                    }
                    if (offset != Received.Length)
                    {
                        c.Response.Headers["Upload-Offset"] = Received.Length.ToString();
                        await Error(c, 409, "conflict");
                        return;
                    }
                    if (PatchBytes > 0 && body.Length > PatchBytes)
                    {
                        Received = [.. Received, .. body[..PatchBytes]];
                        await Error(c, 503, "server_error", "連線斷了");
                        return;
                    }
                    Received = [.. Received, .. body];
                    if (DropAfterFirstChunk) { DropAfterFirstChunk = false; Busy = true; await Error(c, 503, "busy", "伺服器忙"); return; }
                    if (Received.Length == Expected)
                    {
                        if (Convert.ToHexStringLower(SHA256.HashData(Received)) != Sha) { Received = []; await Error(c, 400, "bad_request"); return; }
                        if (StuckUploads > 0) StuckUploads--;
                        else JobStatus = "queued";
                    }
                    c.Response.Headers["Upload-Offset"] = Received.Length.ToString();
                    c.Response.StatusCode = 204;
                    c.Response.Close();
                    return;
                }
                case ("GET", "/api/v1/transcriptions/job1") when JobGone:
                    await Error(c, 404, "not_found");
                    return;
                case ("GET", "/api/v1/transcriptions/job1") when StatusScript.TryDequeue(out var scripted):
                    await Json(c, 200, new JsonObject { ["id"] = "job1", ["status"] = scripted });
                    return;
                case ("GET", "/api/v1/transcriptions/job1"):
                    StatusPolls++;
                    OnPoll?.Invoke();
                    if (JobStatus == "queued" && StatusPolls > 2) JobStatus = "running";
                    else if (JobStatus == "running") JobStatus = "done";
                    await Json(c, 200, new JsonObject { ["id"] = "job1", ["status"] = JobStatus, ["queueAhead"] = JobStatus == "queued" ? 2 : null, ["progress"] = 0.5 });
                    return;
                case ("GET", "/api/v1/transcriptions/job1/result"):
                    OnResult?.Invoke();
                    if (EmptyResult) { await Json(c, 200, new JsonObject { ["engine"] = "breeze", ["segments"] = new JsonArray() }); return; }
                    await Json(c, 200, JsonNode.Parse("""
                        {"engine":"breeze","transcribedWith":"breeze","duration":4.0,"seams":[],
                         "segments":[{"start":0,"end":2,"text":"大家好","lowConfidence":false,"speaker":1,"channel":null},
                                     {"start":2,"end":4,"text":"開始開會","lowConfidence":true,"speaker":2,"channel":null}],
                         "voices":{"1":{"embedding":[0.1,0.2],"seconds":2,"source":"mix"},"2":{"embedding":[0.3,0.4],"seconds":2,"source":"mix"}},
                         "diarizationQuality":{"collisionRate":0.1,"multiSpeakerChunks":1,"cohesion":0.8,"clusters":2,"chunks":40,"mergeRisk":0.2}}
                        """)!.AsObject());
                    return;
                case ("DELETE", "/api/v1/transcriptions/job1"):
                    JobStatus = "none";
                    c.Response.StatusCode = 204;
                    c.Response.Close();
                    return;
            }
            await Error(c, 404, "not_found");
        }

        static async Task Json(HttpListenerContext c, int status, JsonObject body)
        {
            var bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
            c.Response.StatusCode = status;
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        }

        static async Task Text(HttpListenerContext c, int status, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            c.Response.StatusCode = status;
            c.Response.ContentType = "text/html; charset=utf-8";
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        }

        static Task Error(HttpListenerContext c, int status, string kind, string message = "錯誤") =>
            Json(c, status, new JsonObject { ["error"] = new JsonObject { ["kind"] = kind, ["message"] = message } });

        public void Dispose() => Server.Dispose();
    }

    sealed class MemorySecrets : ISecretStore
    {
        public readonly Dictionary<string, string> Values = [];
        public string? Read(string account) => Values.GetValueOrDefault(account);
        /// <summary>存好之後叫一次（測存 token 的當下別的執行緒來要 token）</summary>
        public Action? OnSaved;
        public void Save(string account, string value)
        {
            Values[account] = value;
            OnSaved?.Invoke();
        }
        public void Delete(string account) => Values.Remove(account);
    }

    sealed class MemoryKeys : IKeyStore
    {
        public string? Read(string account) => null;
        public bool Exists(string account) => false;
    }

    sealed class NoTools : IToolLocator
    {
        public ToolCommand? Find(string name) => null;
    }

    sealed class NoEngines : ISpeechEngines
    {
        public List<Transcribe.TranscribedSegment> Qwen(float[] samples, IReadOnlyList<(int Start, int End)> chunks, MeetingLanguage language,
            IReadOnlyList<string> glossary, bool retry, bool guard, Whisper.WhisperControl control) => throw new NotSupportedException();
        public (List<Transcribe.TranscribedSegment> Segments, List<int> Seams, int SampleCount) WhisperFile(Whisper.IAudioStream audio, double chunkSeconds,
            string model, string prompt, string language, Whisper.WhisperControl control) => throw new NotSupportedException();
        public List<Transcribe.TranscribedSegment> WhisperSamples(float[] samples, IReadOnlyList<(int Start, int End)> chunks, string model, string prompt,
            string language, Whisper.WhisperControl control) => throw new NotSupportedException();
        public List<Transcribe.TranscribedSegment> Fast(Whisper.IAudioStream audio, MeetingLanguage language, Action<double> progress, CancellationToken cancel) =>
            throw new NotSupportedException();
        public Speakers.Diarizer.Output Diarize(float[] samples, int? minSpeakers, Action<double> progress, CancellationToken cancel) =>
            throw new NotSupportedException();
        public List<float[]?> Embed(float[] samples, IReadOnlyList<(double Start, double End)> spans, CancellationToken cancel) =>
            throw new NotSupportedException();
    }

    sealed class NoCompressor : IAudioCompressor
    {
        public Task Compress(string wavPath, string m4aPath, CancellationToken cancel) => Task.CompletedTask;
        public double? Seconds(string path) => null;
    }

    readonly FakeEnterprise fake = new();
    // 跟 app 一樣用不跟著轉址的 HttpClient（M§36.2、D126）；每個請求最多 30 秒（app 的上傳、下載是 5 分鐘）
    readonly HttpClient http = TestHttp();
    /// <summary>
    /// 每個測試 30 秒：會等伺服器的呼叫（ServerTranscriber 遇到伺服器忙、登入失效是設計成一直等）都帶這個，
    /// 假伺服器沒照預期回應時是這個測試失敗，不是整個測試程序卡到 CI 的上限
    /// </summary>
    readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
    CancellationToken Deadline => deadline.Token;

    static HttpClient TestHttp()
    {
        var client = EnterpriseServer.NoRedirectClient();
        client.Timeout = TimeSpan.FromSeconds(30);
        return client;
    }
    readonly MemorySecrets secrets = new();
    readonly AppSettings settings = AppSettings.InMemory();
    readonly TempHome home = new();
    /// <summary>測試中途開的資料庫（ShareController）：測完關掉，暫存資料夾才刪得掉（Windows 上開著的檔案刪不了）</summary>
    readonly List<AppDatabase> opened = [];

    public void Dispose()
    {
        fake.Dispose();
        http.Dispose();
        deadline.Dispose();
        foreach (var db in opened) db.Dispose();
        home.Dispose();
    }

    EnterpriseServer Server() => new(settings, http, secrets, "4.2.0", "測試的筆電") { AllowLocalHttp = true };

    async Task<EnterpriseServer> SignedIn()
    {
        var server = Server();
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        return server;
    }

    [Fact]
    public void UrlRules()
    {
        Assert.Equal("https://shiyin.example.com/", EnterpriseServer.Normalized("shiyin.example.com")?.ToString());
        Assert.Equal("https://shiyin.example.com/base/", EnterpriseServer.Normalized("https://shiyin.example.com/base/api/v1/info")?.ToString());
        Assert.Equal("https://shiyin.example.com/", EnterpriseServer.Normalized("https://shiyin.example.com/join/")?.ToString());   // 邀請訊息裡的加入連結（R49.2）
        Assert.Null(EnterpriseServer.Normalized("http://shiyin.example.com"));
        Assert.Null(EnterpriseServer.Normalized("http://127.0.0.1:8787"));
        Assert.NotNull(EnterpriseServer.Normalized("http://127.0.0.1:8787", allowLocalHttp: true));
        Assert.Null(EnterpriseServer.Normalized("http://10.0.0.5:8787", allowLocalHttp: true));
        Assert.Null(EnterpriseServer.Normalized(""));
        // 有帳號密碼的不接受（加入連結用 good.com@evil.com 假裝成別的網站，M§36.2）
        Assert.Null(EnterpriseServer.Normalized("https://user:pass@shiyin.example.com"));
        Assert.Null(EnterpriseServer.Normalized("https://shiyin.example.com@evil.example.com"));
        // 國際化網域給人看的是 punycode：長得像別的網站的字元騙不了人
        Assert.Equal("xn--pple-43d.com", EnterpriseServer.DisplayHost(EnterpriseServer.Normalized("https://\u0430pple.com")!));
        Assert.True(EnterpriseServer.Normalized("https://%D0%B0pple.com") is not { } encoded || EnterpriseServer.DisplayHost(encoded).All(char.IsAscii));
        Assert.True(EnterpriseServer.SameServer(new Uri("https://Shiyin.example.com/"), new Uri("https://shiyin.example.com")));
        Assert.False(EnterpriseServer.SameServer(new Uri("https://a.example.com/"), new Uri("https://b.example.com/")));
    }

    /// <summary>加入連結可以指到任何網站：info、換 token 的型別不對都是「不是拾音的企業伺服器」，不能丟出別的例外讓 app 當掉</summary>
    [Fact]
    public async Task MalformedServerRepliesAreNotShiyin()
    {
        var server = Server();
        foreach (var body in new[]
        {
            """{"server":"shiyin","apiVersion":"1","minAppApi":1}""",
            """{"server":"shiyin","apiVersion":1e10,"minAppApi":1}""",
            """{"server":"shiyin","apiVersion":1,"minAppApi":1,"name":5}""",
            """{"server":"shiyin","apiVersion":1,"minAppApi":1,"transcription":"breeze"}""",
            """{"server":"shiyin","apiVersion":1,"minAppApi":1,"llm":"yes"}""",
            """{"server":"shiyin","server":"shiyin","apiVersion":1,"minAppApi":1}""",
            """{"server":["shiyin"]}""",
            """["shiyin"]""",
            "not json",
        })
        {
            fake.InfoBody = body;
            var failure = await Assert.ThrowsAsync<EnterpriseException>(() => server.FetchInfo(new Uri(fake.Server.Url + "/")));
            Assert.Equal(EnterpriseFailure.NotShiyin, failure.Kind);
        }
        fake.InfoBody = null;
        // 換 token 的回應型別不對、少了 token：不登入
        foreach (var body in new[] { """{"access_token":1,"refresh_token":"r"}""", """{"access_token":"a"}""", """{"access_token":"a","refresh_token":"r","user":"amy"}""" })
        {
            fake.TokenBody = body;
            var failure = await Assert.ThrowsAsync<EnterpriseException>(() => server.DebugDevSignIn(fake.Server.Url, "amy@example.com"));
            Assert.Equal(EnterpriseFailure.NotShiyin, failure.Kind);
            Assert.False(server.HasAccount);
        }
        // 錯誤的 kind、message 不是字串：當成沒有
        var odd = EnterpriseServer.Failure(500, """{"error":{"kind":5,"message":["x"]}}""");
        Assert.Equal(("server_error", EnterpriseFailure.Server), (odd.ServerKind, odd.Kind));
    }

    /// <summary>不跟著轉址（M§36.2、D126）：307 轉到別的主機時，body（refresh token、錄音、逐字稿）不能送過去</summary>
    [Fact]
    public async Task RedirectsAreNotFollowed()
    {
        using var other = new TestServer();
        var elsewhere = new List<string>();
        other.Handle = c => { lock (elsewhere) elsewhere.Add($"{c.Request.HttpMethod} {c.Request.Url!.AbsolutePath}"); c.Response.StatusCode = 404; c.Response.Close(); return Task.CompletedTask; };
        var server = await SignedIn();
        fake.RedirectTo = other.Url;
        fake.RedirectPath = "/api/v1/transcriptions";
        var content = new StringContent("""{"settings":{},"audio":{}}""", Encoding.UTF8, "application/json");
        var redirected = await Assert.ThrowsAsync<EnterpriseException>(() => server.Call(HttpMethod.Post, "api/v1/transcriptions", content));
        Assert.Equal("redirect", redirected.ServerKind);
        Assert.Contains("307", redirected.Message);
        Assert.False(redirected.IsTemporary || redirected.IsSetupProblem);   // 轉錄的工作算失敗，不會一直等
        // 換 token（body 是 refresh token）
        fake.RedirectPath = "/api/v1/auth/token";
        server.InvalidateAccess();
        Assert.Equal("redirect", (await Assert.ThrowsAsync<EnterpriseException>(() => server.AccessToken())).ServerKind);
        // 整理（body 是逐字稿）：LLMClient 共用的 HttpClient 會跟著轉址，企業伺服器用自己的
        fake.RedirectPath = null;
        using var shared = new HttpClient();
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), shared) { Enterprise = await SignedIn() };
        var format = new OutputFormat("""{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}""", "answer", "answer");
        fake.RedirectPath = "/api/v1/llm/chat/completions";
        var failed = await Assert.ThrowsAsync<LLMException>(() => llm.GenerateJson(LLMProvider.Enterprise, "", "s", "逐字稿", format, Deadline));
        Assert.Contains("307", failed.Message);
        // 加入連結、登入：info 轉到別的地方也不跟
        fake.RedirectPath = "/api/v1/info";
        Assert.Equal("redirect", (await Assert.ThrowsAsync<EnterpriseException>(() => Server().BeginSignIn(fake.Server.Url))).ServerKind);
        Assert.Empty(elsewhere);
        // 給錯 HttpClient（會跟著轉址）時也當成錯誤（body 已經送出去了，所以 app 一定要用 NoRedirectClient）
        fake.RedirectPath = "/api/v1/glossary";
        using var following = new HttpClient();
        var careless = new EnterpriseServer(settings, following, secrets, "4.2.0", "測試的筆電") { AllowLocalHttp = true };
        Assert.Equal("redirect", (await Assert.ThrowsAsync<EnterpriseException>(() => careless.Call(HttpMethod.Get, "api/v1/glossary"))).ServerKind);
        fake.RedirectPath = null;
    }

    /// <summary>
    /// 加入連結換到另一台（R49.7、M§36.2）：新的登入完成之前，舊的帳號、refresh token 都還在；
    /// 完成之後才換掉、撤銷舊伺服器上的登入（用舊伺服器自己的 token）、換掉公司詞彙表
    /// </summary>
    [Fact]
    public async Task JoiningAnotherServerKeepsTheOldLoginUntilTheNewOneCompletes()
    {
        fake.GlossaryTerms = ["舊公司的詞"];
        var server = await SignedIn();
        settings.Set(AppSettings.TranscriptionEngineKey, "server");
        settings.Set(AppSettings.ProviderKey, "enterprise");
        var oldRefresh = fake.Refresh;
        var oldAccess = await server.AccessToken();
        using var other = new FakeEnterprise { Name = "新公司", Llm = false, GlossaryTerms = ["新公司的詞"] };
        // 按了「加入」、瀏覽器還在登入：什麼都沒換
        var attempt = await server.BeginSignIn(other.Server.Url);
        Assert.Equal("新公司", attempt.Info.Name);
        Assert.True(server.IsSignedIn);
        Assert.Equal("測試公司", server.Account!.ServerName);
        Assert.Equal(oldRefresh, secrets.Values[EnterpriseServer.CredentialAccount]);
        // 新的伺服器拒絕：維持原本的登入
        await Assert.ThrowsAsync<EnterpriseException>(() => server.CompleteSignIn(
            new Uri($"shiyin://auth?error=access_denied&error_description=no&state={attempt.State}")));
        Assert.True(server.IsSignedIn);
        Assert.True(EnterpriseServer.SameServer(new Uri(fake.Server.Url), server.SavedUrl!));
        Assert.DoesNotContain("POST /api/v1/auth/logout", fake.Requests);
        Assert.Equal(["舊公司的詞"], server.Glossary.Terms);
        // 登入完成：換成新的，舊的伺服器用自己的 token 撤銷
        await server.DebugDevSignIn(other.Server.Url, "amy@example.com");
        Assert.Equal("新公司", server.Account!.ServerName);
        Assert.True(EnterpriseServer.SameServer(new Uri(other.Server.Url), server.SavedUrl!));
        Assert.Equal(other.Refresh, secrets.Values[EnterpriseServer.CredentialAccount]);
        Assert.Equal("Bearer " + oldAccess, fake.LastLogoutAuth);
        Assert.DoesNotContain("POST /api/v1/auth/logout", other.Requests);
        Assert.Equal(["新公司的詞"], server.Glossary.Terms);
        Assert.Equal(other.Access, await server.AccessToken());
        // 新的伺服器沒有提供整理：「公司」改成還沒設定；轉錄照舊用企業伺服器
        Assert.Null(settings.ChosenProvider);
        Assert.Equal("server", settings.TranscriptionEngine);
    }

    /// <summary>
    /// 換到另一台登入完成的那一刻，背景的同步剛好來要 token：新的 refresh token 只能送到新的伺服器，
    /// 不能送到舊的（被退回來還會把剛登入的當成失效；2026-12-22 code review）
    /// </summary>
    [Fact]
    public async Task SwitchingServersNeverSendsTheNewTokenToTheOldServer()
    {
        var server = await SignedIn();
        using var other = new FakeEnterprise { Name = "新公司" };
        Task<string>? background = null;
        // 看到新的代別時，帳號、網址一定都換好了（不然同步會拿新帳號的 token 送舊帳號的會議）
        var before = server.LoginGeneration;
        var seen = Task.Run(() =>
        {
            SpinWait.SpinUntil(() => server.LoginGeneration != before, 5000);
            return (server.Account?.ServerName, server.SavedUrl);
        });
        secrets.OnSaved = () =>
        {
            secrets.OnSaved = null;
            // 這時還在登入的那把鎖裡：背景的執行緒已經開始要 token，等鎖
            background = Task.Run(() => server.AccessToken());
            Thread.Sleep(150);
        };
        await server.DebugDevSignIn(other.Server.Url, "amy@example.com");
        Assert.NotNull(background);
        var (name, url) = await seen;
        Assert.Equal("新公司", name);
        Assert.True(EnterpriseServer.SameServer(new Uri(other.Server.Url), url!));
        Assert.Equal(other.Access, await background);
        Assert.True(server.IsSignedIn);
        Assert.Equal(other.Refresh, secrets.Values[EnterpriseServer.CredentialAccount]);
        Assert.DoesNotContain("POST /api/v1/auth/token", fake.Requests.Skip(tokensBefore(fake)));

        // 登入時已經用掉的那一次以外，舊的伺服器沒有再收到換 token 的請求
        static int tokensBefore(FakeEnterprise f) => f.Requests.IndexOf("POST /api/v1/auth/token") + 1;
    }

    /// <summary>伺服器的結果（M§36.2）：時間、說話者、聲紋、長度不合理的不收（說話者的數字太大會讓資料庫建一大堆說話者）</summary>
    [Fact]
    public void ServerResultsAreChecked()
    {
        var r = ServerTranscriber.Parse(JsonNode.Parse("""
            {"segments":[{"start":0,"end":1,"text":"太大","speaker":2147483647},{"start":1,"end":2,"text":"0","speaker":0},
                         {"start":2,"end":3,"text":"64","speaker":64},{"start":3,"end":4,"text":"65","speaker":65},
                         {"start":4,"end":5,"text":"負的","speaker":-1},{"start":5,"end":6,"text":"小數","speaker":1.5},
                         {"start":-1,"end":2,"text":"開始是負的","speaker":1},{"start":3,"end":2,"text":"倒過來","speaker":1},
                         {"start":0,"end":1e300,"text":"太長","speaker":1}],
             "voices":{"0":{"embedding":[0.1],"seconds":1,"source":"mix"},"64":{"embedding":[0.5],"seconds":1,"source":"mix"},
                       "65":{"embedding":[0.6],"seconds":1,"source":"mix"},"99999999999":{"embedding":[0.7],"seconds":1,"source":"mix"}},
             "seams":[-1,600,1e300,"x"],"duration":1e300}
            """)!.AsObject()).Transcription;
        Assert.Equal(["太大", "0", "64", "65", "負的", "小數"], r.Segments.Select(s => s.Text));
        Assert.Equal([null, null, 64, null, null, null], r.Speakers);
        Assert.Equal([64], r.Voices.Keys);
        Assert.Equal([600.0], r.Seams);
        Assert.Equal(6, r.Duration);
        Assert.Equal(91.5, ServerTranscriber.Parse(JsonNode.Parse("""{"segments":[{"start":0,"end":1,"text":"好"}],"duration":91.5}""")!.AsObject()).Transcription.Duration);
    }

    /// <summary>伺服器給的 Upload-Offset 不合理：負的、比檔案大就從頭傳；一直不往前就算失敗，不會一直重送（M§36.2）</summary>
    [Fact]
    public async Task UploadOffsetsFromTheServerAreChecked()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(5);
        // HEAD 說收到 -5、比檔案還多：從頭傳，照樣傳完
        fake.HeadOffset = "-5";
        Assert.NotNull(await Transcriber(server, [], []).Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline));
        Assert.Equal(File.ReadAllBytes(wav), fake.Received);
        fake.HeadOffset = (bytes + 100).ToString();
        Assert.NotNull(await Transcriber(server, [], []).Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline));
        fake.HeadOffset = null;
        // PATCH 之後位置一直不往前（負的、比檔案大、0）：失敗，不會一直送
        foreach (var offset in new[] { "-1", (bytes * 10).ToString(), "0" })
        {
            fake.PatchOffset = offset;
            lock (fake.Requests) fake.Requests.Clear();
            var failure = await Assert.ThrowsAsync<ServerTranscriber.FailedException>(() =>
                Transcriber(server, [], []).Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline));
            Assert.Equal("錄音一直沒辦法完整傳到企業伺服器", failure.Message);
            Assert.Equal(3, fake.Requests.Count(r => r.StartsWith("PATCH", StringComparison.Ordinal)));
        }
        fake.PatchOffset = null;
    }

    [Fact]
    public async Task SignInStoresAccountAndRefreshToken()
    {
        var server = await SignedIn();
        Assert.True(server.IsSignedIn);
        Assert.Equal(new EnterpriseAccount("amy@example.com", "Amy", "測試公司", "breeze", true, "1.0.0"), server.Account);   // 伺服器的版本給回報問題用（R52.3）
        Assert.Equal(fake.Refresh, secrets.Values[EnterpriseServer.CredentialAccount]);
        Assert.Equal(fake.Access, await server.AccessToken());
        // 換了一個 EnterpriseServer（等於 app 重開）：帳號在設定、refresh token 在認證管理員，換新的 access token
        var reopened = Server();
        Assert.True(reopened.IsSignedIn);
        var before = fake.Access;
        var token = await reopened.AccessToken();
        Assert.NotEqual(before, token);
        Assert.Equal(fake.Access, token);
    }

    [Fact]
    public async Task TokenRequestsCarryTheDeviceKey()
    {
        // 電腦改了名稱伺服器也認得是同一台（M§36.2、D272）：登入、換 token 都帶同一個代號；每台伺服器拿到的不一樣；沒給 seed 不帶
        var server = new EnterpriseServer(settings, http, secrets, "4.2.0", "測試的筆電") { AllowLocalHttp = true, DeviceSeed = "machine-guid-1" };
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        server.InvalidateAccess();
        await server.AccessToken();
        var key = EnterpriseServer.DeviceKey(new Uri(fake.Server.Url), "machine-guid-1");
        Assert.Matches("^[0-9a-f]{32}$", key);
        Assert.Equal([("authorization_code", key), ("refresh_token", key)], fake.DeviceKeys);
        Assert.NotEqual(key, EnterpriseServer.DeviceKey(new Uri("https://shiyin-api.weibuilds.com"), "machine-guid-1"));
        fake.DeviceKeys.Clear();
        await SignedIn();
        Assert.Equal([("authorization_code", (string?)null)], fake.DeviceKeys);
    }

    [Fact]
    public async Task WrongSiteAndStaleCallbacksAreRejected()
    {
        var server = Server();
        var notShiyin = await Assert.ThrowsAsync<EnterpriseException>(() => server.BeginSignIn(fake.Server.Url + "/nothing-here"));
        Assert.Equal(EnterpriseFailure.NotShiyin, notShiyin.Kind);
        Assert.Equal(EnterpriseFailure.InvalidUrl, (await Assert.ThrowsAsync<EnterpriseException>(() => server.BeginSignIn("http://example.com"))).Kind);
        await server.BeginSignIn(fake.Server.Url);
        // state 不是這次發的（網頁裡的連結）：忽略，不換 token
        var stale = await Assert.ThrowsAsync<EnterpriseException>(() => server.CompleteSignIn(new Uri("shiyin://auth?code=x&state=wrong")));
        Assert.Equal(EnterpriseFailure.Cancelled, stale.Kind);
        Assert.False(server.HasAccount);
        // 伺服器拒絕（不在允許的網域）
        var attempt = await server.BeginSignIn(fake.Server.Url);
        var denied = await Assert.ThrowsAsync<EnterpriseException>(() => server.CompleteSignIn(
            new Uri($"shiyin://auth?error=access_denied&error_description={Uri.EscapeDataString("只有 @example.com 的帳號可以登入")}&state={attempt.State}")));
        Assert.Equal("只有 @example.com 的帳號可以登入", denied.Message);
    }

    [Fact]
    public async Task ExpiredLoginWaitsForSignInAgain()
    {
        var server = await SignedIn();
        server.InvalidateAccess();
        fake.RejectRefresh = true;
        var changes = 0;
        server.Changed += () => changes++;
        Assert.Equal(EnterpriseFailure.LoginExpired, (await Assert.ThrowsAsync<EnterpriseException>(() => server.AccessToken())).Kind);
        Assert.False(server.IsSignedIn);
        Assert.True(server.HasAccount);
        Assert.NotNull(server.ExpiredMessage);
        Assert.False(secrets.Values.ContainsKey(EnterpriseServer.CredentialAccount));
        Assert.True(changes > 0);
        // 重新登入
        fake.RejectRefresh = false;
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        Assert.True(server.IsSignedIn);
    }

    /// <summary>
    /// 路上被擋（公司防火牆、飯店網路的登入頁回 401、403 的網頁，D299）：換 token、叫 API 都是暫時連不上，
    /// 登入留著、認證管理員那筆不能刪；網路恢復後自己接上，不用重新登入
    /// </summary>
    [Theory]
    [InlineData(false, 401)]
    [InlineData(false, 403)]
    [InlineData(true, 401)]
    [InlineData(true, 403)]
    public async Task BlockedNetworkKeepsTheLogin(bool cloud, int status)
    {
        var server = cloud ? await CloudSignedIn() : await SignedIn();
        var saved = secrets.Values[EnterpriseServer.CredentialAccount];
        async Task Blocked(string at)
        {
            fake.Blocked = status;
            var failure = await Assert.ThrowsAsync<EnterpriseException>(() => server.Call(HttpMethod.Get, "api/v1/transcriptions/x"));
            Assert.True(failure is { IsTemporary: true, IsSetupProblem: false, ExpiresLogin: false }, $"{at}：{failure.Kind} {failure.Message}");
            Assert.True(server.IsSignedIn, at);
            Assert.Null(server.ExpiredMessage);
            Assert.Equal(saved, secrets.Values[EnterpriseServer.CredentialAccount]);
            fake.Blocked = null;
        }
        await Blocked("手上的 access token 還沒過期");
        server.InvalidateAccess();
        await Blocked("要先換 token");
        // 只擋 API、換 token 照通：401 會先換一次再送，還是被擋；登入留著
        fake.BlockedOnly = (_, path) => path != "/api/v1/auth/token";
        await server.AccessToken();
        saved = secrets.Values[EnterpriseServer.CredentialAccount];
        fake.Blocked = status;
        var only = await Assert.ThrowsAsync<EnterpriseException>(() => server.Call(HttpMethod.Get, "api/v1/transcriptions/x"));
        Assert.True(only is { IsTemporary: true, ExpiresLogin: false }, only.Message);
        Assert.True(server.IsSignedIn);
        Assert.Equal(status == 401, saved != secrets.Values[EnterpriseServer.CredentialAccount]);
        fake.Blocked = null;
        Assert.Equal(404, (await server.CallRaw(HttpMethod.Get, "api/v1/transcriptions/x")).Status);
        Assert.True(server.IsSignedIn);
    }

    [Fact]
    public async Task DisabledAccountShowsTheServersReason()
    {
        var server = await SignedIn();
        fake.Disabled = true;
        server.InvalidateAccess();
        var failure = await Assert.ThrowsAsync<EnterpriseException>(() => server.Call(HttpMethod.Get, "api/v1/transcriptions/x"));
        Assert.Equal(EnterpriseFailure.Forbidden, failure.Kind);
        Assert.Equal("這個帳號已經被管理者停用", server.ExpiredMessage);
    }

    [Fact]
    public async Task SignOutRevertsSettings()
    {
        var server = await SignedIn();
        settings.Set(AppSettings.TranscriptionEngineKey, "server");
        settings.Set(AppSettings.ProviderKey, "enterprise");
        await server.SignOut();
        Assert.False(server.HasAccount);
        Assert.Equal("breeze", settings.TranscriptionEngine);
        Assert.Null(settings.ChosenProvider);
        Assert.False(secrets.Values.ContainsKey(EnterpriseServer.CredentialAccount));
        Assert.Contains("POST /api/v1/auth/logout", fake.Requests);
    }

    static float[] Samples(double seconds) => [.. Enumerable.Range(0, (int)(seconds * 16000)).Select(i => (float)Math.Sin(i / 20.0) * 0.3f)];

    (string Wav, long Bytes, string Sha) Wav(double seconds)
    {
        var path = Path.Combine(home.Path, "upload.wav");
        var (bytes, sha) = ServerTranscriber.WriteWav(Samples(seconds), path);
        return (path, bytes, sha);
    }

    [Fact]
    public void WavIs16BitMono16k()
    {
        var (path, bytes, sha) = Wav(1);
        var data = File.ReadAllBytes(path);
        Assert.Equal(data.Length, bytes);
        Assert.Equal(44 + 32000, data.Length);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), sha);
        Assert.Equal(1, BitConverter.ToInt16(data, 22));
        Assert.Equal(16000, BitConverter.ToInt32(data, 24));
        Assert.Equal(16, BitConverter.ToInt16(data, 34));
    }

    ServerTranscriber Transcriber(EnterpriseServer server, List<string?> remoteIds, List<ServerNote?> notes, Func<bool>? local = null) =>
        new(server)
        {
            OnRemoteId = id => remoteIds.Add(id),
            OnServer = note => { lock (notes) notes.Add(note); },
            SwitchToLocal = local ?? (() => false),
            RetryDelay = _ => TimeSpan.FromMilliseconds(50),
            PollQueued = TimeSpan.FromMilliseconds(10),
            PollRunning = TimeSpan.FromMilliseconds(10),
            PollSettled = TimeSpan.FromMilliseconds(10),
        };

    /// <summary>
    /// 伺服器收齊了、狀態還是上傳中（驗證整個檔時連線斷了，M§36.2）：不再傳、隔一下再問，連續 MaxSettledPolls 次就刪掉、重新建工作；
    /// 原本會不停地 GET＋HEAD
    /// </summary>
    [Fact]
    public async Task SettledUploadThatStaysUploadingIsRecreated()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(2);
        fake.StuckUploads = 1;
        var remoteIds = new List<string?>();
        var result = await Transcriber(server, remoteIds, []).Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline);
        Assert.NotNull(result);
        Assert.Equal(2, fake.CreateCount);
        Assert.Equal(["job1", null, "job1"], remoteIds);
        Assert.Equal(File.ReadAllBytes(wav), fake.Received);
        lock (fake.Requests)
        {
            // 每個工作各傳一次；卡住的那個：第一次 HEAD 之後傳完，之後每輪 HEAD 都說收齊了，第 MaxSettledPolls + 1 次就刪掉重建
            Assert.Equal(2, fake.Requests.Count(r => r == "PATCH /api/v1/transcriptions/job1/audio"));
            Assert.Equal(1 + (ServerTranscriber.MaxSettledPolls + 1) + 1, fake.Requests.Count(r => r == "HEAD /api/v1/transcriptions/job1/audio"));
            Assert.Single(fake.Requests, r => r == "DELETE /api/v1/transcriptions/job1");
        }
    }

    [Fact]
    public async Task UploadsWaitsAndParsesTheResult()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(20);
        var remoteIds = new List<string?>();
        var notes = new List<ServerNote?>();
        var options = new TranscriptionOptions { Language = MeetingLanguage.Zh, Glossary = ["拾音"], Diarize = true, MinSpeakers = 2 };
        var result = await Transcriber(server, remoteIds, notes).Transcribe(wav, bytes, sha, options, null, Deadline);
        Assert.NotNull(result);
        Assert.Equal("breeze", result.TranscribedWith);
        Assert.Equal(["大家好", "開始開會"], result.Transcription.Segments.Select(s => s.Text));
        Assert.Equal([1, 2], result.Transcription.Speakers);
        Assert.Equal([0.3f, 0.4f], result.Transcription.Voices[2].Embedding);
        Assert.Equal(0.2, result.Transcription.DiarizationQuality!.MergeRisk, 3);
        // 送出的設定：說話者也在伺服器辨識、詞彙表、人數；收到的檔案跟本機的一樣
        Assert.True(fake.Diarize);
        var sent = JsonNode.Parse(fake.LastSettings!)!;
        Assert.Equal(2, sent["minSpeakers"]!.GetValue<int>());
        Assert.Equal("拾音", sent["glossary"]![0]!.GetValue<string>());
        Assert.False(sent["splitChannels"]!.GetValue<bool>());
        Assert.Equal(File.ReadAllBytes(wav), fake.Received);
        Assert.Contains(notes, n => n?.Text.Contains('2') == true);
        Assert.Null(notes[^1]);
        // 拿到結果時伺服器上的工作還在、payload 的 id 不清（M§36.3）：逐字稿存好了才刪，之前結束 app 的話下次直接再拿
        Assert.Equal(["job1"], remoteIds);
        Assert.Equal("job1", result.RemoteId);
        Assert.Equal("done", fake.JobStatus);
        await ServerTranscriber.Remove(server, result.RemoteId);
        Assert.Equal("none", fake.JobStatus);
    }

    [Fact]
    public async Task ResumesUploadAfterTheConnectionDrops()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(300);   // 9.6 MB：分兩塊
        fake.DropAfterFirstChunk = true;
        var remoteIds = new List<string?>();
        var notes = new List<ServerNote?>();
        var transcriber = Transcriber(server, remoteIds, notes);
        var run = transcriber.Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline);
        // 斷線後在等伺服器；伺服器回來就從收到的地方接著傳
        await Eventually(() => { lock (notes) return notes.Any(n => n?.Waiting == true); }, 10);
        Assert.Contains(notes, n => n?.Waiting == true && n.Text.Contains("伺服器忙"));
        fake.Busy = false;
        var result = await run;
        Assert.NotNull(result);
        Assert.Equal(1, fake.CreateCount);
        Assert.Equal(File.ReadAllBytes(wav), fake.Received);
    }

    [Fact]
    public async Task ResumesAfterAStalledChunk()
    {
        // 第一塊送到一半伺服器不讀了（連線還在）：1 秒沒進度就斷掉、照連不上等一下，再從伺服器收到的地方接著傳（R165）
        var server = new EnterpriseServer(settings, http, secrets, "4.2.0", "測試的筆電")
        {
            AllowLocalHttp = true, UploadStall = (TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)),
        };
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        var (wav, bytes, sha) = Wav(300);   // 9.6 MB：分兩塊
        fake.StallPatches = 1;
        var notes = new List<ServerNote?>();
        var started = System.Diagnostics.Stopwatch.StartNew();
        var result = await Transcriber(server, [], notes).Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline);
        Assert.NotNull(result);
        Assert.True(started.Elapsed < fake.StallFor, $"卡住的那塊等了 {started.Elapsed.TotalSeconds:0.0} 秒才放棄");
        Assert.Contains(notes, n => n?.Waiting == true);
        Assert.Equal(1, fake.CreateCount);
        Assert.Equal(File.ReadAllBytes(wav), fake.Received);
        lock (fake.Requests) Assert.Equal(3, fake.Requests.Count(r => r == "PATCH /api/v1/transcriptions/job1/audio"));
    }

    [Fact]
    public async Task ContinuesAnEarlierJobAfterRestart()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(5);
        // 上次 app 結束前已經建了工作、傳了一部分
        await server.Call(HttpMethod.Post, "api/v1/transcriptions", new StringContent(new JsonObject
        {
            ["settings"] = new JsonObject { ["language"] = "zh", ["diarize"] = true },
            ["audio"] = new JsonObject { ["format"] = "wav", ["sampleRate"] = 16000, ["channels"] = 1, ["bytes"] = bytes, ["sha256"] = sha },
        }.ToJsonString(), Encoding.UTF8, "application/json"));
        fake.Received = File.ReadAllBytes(wav)[..1000];
        var remoteIds = new List<string?>();
        var result = await Transcriber(server, remoteIds, []).Transcribe(wav, bytes, sha, new TranscriptionOptions(), "job1", Deadline);
        Assert.NotNull(result);
        Assert.Equal(1, fake.CreateCount);
        Assert.Equal(File.ReadAllBytes(wav), fake.Received);
    }

    [Fact]
    public async Task UnreachableServerCanSwitchToThisComputer()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(2);
        // 伺服器關機（連線被拒）：設定裡的網址換成沒有在聽的埠，access token 還在記憶體
        _ = await server.AccessToken();
        settings.Set(EnterpriseServer.UrlKey, "http://127.0.0.1:9");
        var notes = new List<ServerNote?>();
        var local = false;
        var run = Transcriber(server, [], notes, () => local).Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline);
        await Eventually(() => { lock (notes) return notes.Any(n => n?.Waiting == true); }, 10);
        var waiting = notes.First(n => n?.Waiting == true)!;
        Assert.Contains("連不上", waiting.Text);
        local = true;
        await Assert.ThrowsAsync<ServerTranscriber.SwitchToLocalException>(() => run);
        Assert.Null(notes[^1]);
    }

    /// <summary>
    /// 連不上（網路不通、伺服器出錯）連續太久（R93、M§67）：自動改在這台電腦轉錄（Automatic）；
    /// 伺服器忙（在排隊）不算，等到伺服器好了照樣在伺服器轉完
    /// </summary>
    [Fact]
    public async Task UnreachableTooLongSwitchesToThisComputerAutomatically()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(2);
        _ = await server.AccessToken();
        // 伺服器出錯（500 server_error）也算連不上
        fake.ServerError = true;
        var notes = new List<ServerNote?>();
        var started = DateTime.UtcNow;
        var transcriber = new ServerTranscriber(server)
        {
            OnServer = note => { lock (notes) notes.Add(note); },
            RetryDelay = _ => TimeSpan.FromMilliseconds(50), AutoLocalAfter = TimeSpan.FromMilliseconds(400),
        };
        var error = await Assert.ThrowsAsync<ServerTranscriber.SwitchToLocalException>(() =>
            transcriber.Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline));
        Assert.True(error.Automatic);
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(400));
        Assert.Contains(notes, n => n?.Waiting == true && n.Text.Contains("伺服器出錯"));
        Assert.Null(notes[^1]);
        // 網路不通（連線被拒）
        fake.ServerError = false;
        settings.Set(EnterpriseServer.UrlKey, "http://127.0.0.1:9");
        error = await Assert.ThrowsAsync<ServerTranscriber.SwitchToLocalException>(() =>
            transcriber.Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline));
        Assert.True(error.Automatic);
        // 使用者自己按的不是 Automatic
        Assert.False(new ServerTranscriber.SwitchToLocalException().Automatic);
    }

    /// <summary>
    /// 網路只擋上傳（不收 PATCH、擋大的請求）、或轉好了拿不到結果：每一輪都問得到狀態，連不上的時間照算（R93），
    /// 不能一直隔 30 秒重送同一塊、永遠不改在這台電腦轉（D299）
    /// </summary>
    [Theory]
    [InlineData("PATCH", "/audio")]
    [InlineData("HEAD", "/audio")]
    [InlineData("GET", "/result")]
    public async Task BlockedUploadSwitchesToThisComputerAutomatically(string blockedMethod, string blockedPath)
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(2);
        fake.Blocked = 403;
        fake.BlockedOnly = (method, path) => method == blockedMethod && path.EndsWith(blockedPath, StringComparison.Ordinal);
        var attempts = new List<int>();
        var started = DateTime.UtcNow;
        var transcriber = new ServerTranscriber(server)
        {
            RetryDelay = attempt => { attempts.Add(attempt); return TimeSpan.FromMilliseconds(50); }, AutoLocalAfter = TimeSpan.FromSeconds(1),
            PollQueued = TimeSpan.FromMilliseconds(10), PollRunning = TimeSpan.FromMilliseconds(10),
        };
        var error = await Assert.ThrowsAsync<ServerTranscriber.SwitchToLocalException>(() =>
            transcriber.Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline));
        Assert.True(error.Automatic);
        Assert.True(DateTime.UtcNow - started >= transcriber.AutoLocalAfter);
        Assert.Equal(Enumerable.Range(1, attempts.Count), attempts);   // 等的時間一次比一次長，不是每次都從 30 秒開始
        Assert.True(attempts.Count >= 2);
        Assert.Equal("none", fake.JobStatus);
        Assert.True(server.IsSignedIn);
    }

    /// <summary>網路很差、每一塊都斷掉，但伺服器收到的一直往前：不算連不上，全部傳完、在伺服器轉完</summary>
    [Fact]
    public async Task UploadThatKeepsMovingStaysOnTheServer()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(2);
        fake.PatchBytes = 1300;
        var transcriber = new ServerTranscriber(server)
        {
            RetryDelay = _ => TimeSpan.FromMilliseconds(50), AutoLocalAfter = TimeSpan.FromSeconds(1.5),
            PollQueued = TimeSpan.FromMilliseconds(10), PollRunning = TimeSpan.FromMilliseconds(10),
        };
        var started = DateTime.UtcNow;
        Assert.NotNull(await transcriber.Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline));
        Assert.True(DateTime.UtcNow - started > transcriber.AutoLocalAfter, "整個上傳比自動改本機的時間長，才測得到");
        Assert.Equal(File.ReadAllBytes(wav), fake.Received);
        Assert.Equal(1, fake.CreateCount);
    }

    /// <summary>伺服器轉完說沒有內容：伺服器上那份刪掉、工作 id 清掉，重試時不會又拿到同一份</summary>
    [Fact]
    public async Task EmptyResultIsRemovedFromTheServer()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(2);
        fake.EmptyResult = true;
        var ids = new List<string?>();
        var transcriber = new ServerTranscriber(server)
        {
            OnRemoteId = ids.Add, PollQueued = TimeSpan.FromMilliseconds(10), PollRunning = TimeSpan.FromMilliseconds(10),
        };
        var e = await Assert.ThrowsAsync<Shiyin.Whisper.WhisperException>(() => transcriber.Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline));
        Assert.Equal(Shiyin.Whisper.WhisperErrorKind.Empty, e.Kind);
        Assert.Equal(["job1", null], ids);
        Assert.Equal("none", fake.JobStatus);
    }

    [Fact]
    public async Task BusyServerKeepsWaiting()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(2);
        fake.Busy = true;
        var notes = new List<ServerNote?>();
        var transcriber = new ServerTranscriber(server)
        {
            OnServer = note => { lock (notes) notes.Add(note); },
            RetryDelay = _ => TimeSpan.FromMilliseconds(50), AutoLocalAfter = TimeSpan.FromMilliseconds(200),
            PollQueued = TimeSpan.FromMilliseconds(10), PollRunning = TimeSpan.FromMilliseconds(10),
        };
        var run = transcriber.Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline);
        await Task.Delay(800);
        Assert.False(run.IsCompleted);
        lock (notes) Assert.Contains(notes, n => n?.Waiting == true && n.Text.Contains("伺服器忙"));
        fake.Busy = false;
        Assert.NotNull(await run);
    }

    /// <summary>JobRunner：連不上太久自動改本機時發 ServerFallback（App 發通知「企業伺服器連不上，已改在這台電腦轉錄」）</summary>
    [Fact]
    public async Task JobRunnerReportsAutomaticFallback()
    {
        var server = await SignedIn();
        _ = await server.AccessToken();
        settings.Set(EnterpriseServer.UrlKey, "http://127.0.0.1:9");
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        settings.Set(AppSettings.TranscriptionEngineKey, "server");
        settings.Set(AppSettings.ProviderKey, "none");
        var models = new ModelStore(paths.Models, http, OfflineModels());
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http);
        var power = new CountingPower();
        var runner = new JobRunner(db, settings, paths, models, llm, new WavDecoder(), new NoEngines(), new NoCompressor(), power)
        {
            IdleDelay = TimeSpan.FromMilliseconds(100), Enterprise = server, ServerAutoLocalAfter = TimeSpan.FromMilliseconds(300),
        };
        var fallbacks = new List<long>();
        runner.ServerFallback += id => { lock (fallbacks) fallbacks.Add(id); };
        var source = Path.Combine(home.Path, "會議.wav");
        File.Copy(Wav(2).Wav, source);
        var id = Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
        runner.Start();
        try
        {
            await Eventually(() => { lock (fallbacks) return fallbacks.Count > 0; }, 15);
            await Eventually(() => db.LatestJob(id)?.Status is not (JobStatus.Queued or JobStatus.Running), 15);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Equal([id], fallbacks);
        // 等伺服器時放掉、改在這台轉再拿、結束時放掉（M§20.14）：筆電不會為了一個在等的工作整晚不睡
        lock (power.Held) Assert.Equal([1, 0, 1, 0], power.Held);
    }

    /// <summary>記下「不讓電腦睡眠」拿著幾個（每次變動一筆）</summary>
    sealed class CountingPower : IPowerRequests
    {
        public readonly List<int> Held = [];
        int count;
        public IDisposable KeepAwake(string reason) { Add(1); return new Token(this); }
        void Add(int n) { lock (Held) Held.Add(count += n); }
        sealed class Token(CountingPower power) : IDisposable { public void Dispose() => power.Add(-1); }
    }

    /// <summary>工作結束之後才到的伺服器通知：不能又把電腦擋著不睡</summary>
    [Fact]
    public void FinishedJobNeverKeepsTheComputerAwake()
    {
        var power = new CountingPower();
        var state = new RunningJob(new Job { Id = 1, Kind = JobKind.Transcribe });
        state.KeepAwake(true, () => power.KeepAwake(""));
        state.KeepAwake(true, () => power.KeepAwake(""));
        state.End();
        state.KeepAwake(true, () => power.KeepAwake(""));
        Assert.Equal([1, 0], power.Held);
    }

    [Fact]
    public async Task JobRunnerTranscribesOnTheServer()
    {
        fake.GlossaryTerms = ["拾音", "自己的詞"];
        var server = await SignedIn();
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        settings.Set(AppSettings.TranscriptionEngineKey, "server");
        settings.Set(AppSettings.ProviderKey, "none");
        // 這台電腦沒有任何模型：轉錄用企業伺服器時不用等下載（R50.7）
        var models = new ModelStore(paths.Models, http, OfflineModels());
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http);
        var runner = new JobRunner(db, settings, paths, models, llm, new WavDecoder(), new NoEngines(), new NoCompressor(), NoPower.Instance)
        {
            IdleDelay = TimeSpan.FromMilliseconds(100), Enterprise = server,
        };
        var source = Path.Combine(home.Path, "會議.wav");
        File.Copy(Wav(4).Wav, source);
        var meeting = Importer.ImportFile(source, new ImportOptions(), db, paths, settings);
        var id = meeting.Id!.Value;
        db.AddTerm("自己的詞");
        runner.Start();
        try
        {
            await Eventually(() => db.Segments(id).Count > 0, 15);
            // 逐字稿存好之後：伺服器上那份刪掉
            await Eventually(() => fake.JobStatus == "none", 10);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Equal(["大家好", "開始開會"], db.Segments(id).Select(s => s.Text));
        Assert.Equal([1, 2], db.Segments(id).Select(s => s.Speaker ?? 0));
        Assert.Equal("breeze", db.Meeting(id)!.TranscribedWith);
        Assert.Equal(2, db.Speakers(id).Count);
        // 伺服器的工作 id 從 payload 清掉
        Assert.DoesNotContain("remoteId", db.LastTranscribePayload(id) ?? "");
        // 自己的詞在前、公司的接在後面，重複的去掉（R53.2）
        Assert.Equal(["自己的詞", "拾音"], JsonNode.Parse(fake.LastSettings!)!["glossary"]!.AsArray().Select(t => t!.GetValue<string>()));
    }

    /// <summary>
    /// 正式轉錄前整場確認語言（M§138.3、R166.3）：換了語言就用新的語言送上伺服器、記下換掉之前的語言給會議頁「改回」；
    /// 偵測完、存之前使用者自己選了語言（manual）就照他選的，不蓋掉、不出提示（同 Mac）
    /// </summary>
    [Fact]
    public async Task WholeFileLanguageCheckKeepsTheUsersOwnChoice()
    {
        var server = await SignedIn();
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        settings.Set(AppSettings.TranscriptionEngineKey, "server");
        settings.Set(AppSettings.ProviderKey, "none");
        // 語言偵測的模型算裝好了（偵測本身用下面的 DetectLanguage）
        var detection = new ModelStore.ModelFile("ggml-base-q5_1.bin", NowhereUrl + "ggml-base-q5_1.bin", 1, "");
        File.WriteAllBytes(Path.Combine(paths.Models, detection.Path), [0]);
        var models = new ModelStore(paths.Models, http, OfflineModels(new Dictionary<ModelStore.Model, ModelStore.ModelInfo>
        {
            [ModelStore.Model.LanguageDetection] = new("語言偵測", [detection]),
        }));
        Assert.True(models.IsInstalled(ModelStore.Model.LanguageDetection));
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http);
        var runner = new JobRunner(db, settings, paths, models, llm, new WavDecoder(), new NoEngines(), new NoCompressor(), NoPower.Instance)
        {
            IdleDelay = TimeSpan.FromMilliseconds(100), Enterprise = server,
            DetectLanguage = _ => new() { [MeetingLanguage.En] = 0.9, [MeetingLanguage.Zh] = 0.1 },
        };
        // 100 秒：每 0.1 秒一格，4 格裡 3 格大聲（算說話），五段都聽得到
        var samples = new float[100 * 16000];
        var random = new Random(7);
        for (var i = 0; i < samples.Length; i++) samples[i] = (float)(random.NextDouble() - 0.5) * (i / 1600 % 4 == 3 ? 0.002f : 0.6f);
        long Import(string name)
        {
            var source = Path.Combine(home.Path, name);
            ServerTranscriber.WriteWav(samples, source);
            return Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
        }
        async Task Finished(long id)
        {
            await Eventually(() => db.Segments(id).Count > 0, 15);
            await Eventually(() => fake.JobStatus == "none", 10);
        }
        (string, string, string?) State(long id) => (db.Meeting(id)!.Language, db.Meeting(id)!.LanguageSource, db.Meeting(id)!.DetectedFrom);
        runner.Start();
        try
        {
            // 中文的會議聽起來是英文：用英文轉，記下原本是中文
            var detected = Import("會議.wav");
            await Finished(detected);
            Assert.Equal("en", JsonNode.Parse(fake.LastSettings!)!["language"]!.GetValue<string>());
            Assert.Equal(("en", "detected", (string?)"zh"), State(detected));
            // 在伺服器上轉：這台不下載那個語言的模型
            Assert.IsNotType<ModelStore.State.Downloading>(models.StateOf(ModelStore.Model.Breeze));
            Assert.IsNotType<ModelStore.State.Failed>(models.StateOf(ModelStore.Model.Breeze));
            // 偵測完、還沒存語言時使用者改成日文：照他選的，沒有「改回」
            long chosen = 0;
            fake.OnCreate = () => db.SetLanguage(chosen, MeetingLanguage.Ja, LanguageSource.Manual);
            chosen = Import("另一場.wav");
            await Finished(chosen);
            Assert.Equal("en", JsonNode.Parse(fake.LastSettings!)!["language"]!.GetValue<string>());
            Assert.Equal(("ja", "manual", (string?)null), State(chosen));
            // 送上伺服器、還沒轉完：語言記在工作裡，會議還是中文（LA8：先寫的話，轉到一半同步套用別台的中文封包會變成「選過中文」，
            // 英文的逐字稿掛在中文的會議下）。這時取消：不留「已經用英文轉錄」
            long cancelled = 0;
            (string, string, string?)? during = null;
            string? payload = null;
            fake.OnPoll = () =>
            {
                if (during is not null) return;
                during = State(cancelled);
                payload = db.LatestJob(cancelled)!.Payload;
                runner.Cancel(cancelled);
            };
            cancelled = Import("取消的.wav");
            await Eventually(() => db.LatestJob(cancelled)?.Status == Model.JobStatus.Cancelled, 15);
            Assert.Equal(("zh", "default", (string?)null), during);
            Assert.Equal(new TranscribePayload(null, "job1", "en", "zh"), JobRunner.Decode<TranscribePayload>(payload));
            Assert.Equal(("zh", "default", (string?)null), State(cancelled));
            Assert.Empty(db.Segments(cancelled));
            // 伺服器上那份也刪掉：不然再轉一次會拿到取消之前那個語言的
            await Eventually(() => fake.JobStatus == "none", 5);
            Assert.Equal(new TranscribePayload(null), JobRunner.Decode<TranscribePayload>(TranscribePayload.Retrying(payload, cancelled: true, languageChosen: false)));
            Assert.Equal(new TranscribePayload(9.5), JobRunner.Decode<TranscribePayload>(
                TranscribePayload.Retrying(JobRunner.Encode(new TranscribePayload(9.5, "job1")), cancelled: false, languageChosen: true)));
            Assert.Equal(payload, TranscribePayload.Retrying(payload, cancelled: false, languageChosen: false));
            Assert.Null(TranscribePayload.Retrying(null, cancelled: true, languageChosen: true));
            // 取消後自己選了日文，再按「重新轉錄」（帶著原本的 payload）：照日文轉，不是偵測到的英文
            db.SetLanguage(cancelled, MeetingLanguage.Ja, LanguageSource.Manual);
            db.Enqueue(cancelled, JobKind.Transcribe, payload);
            runner.Wake();
            await Finished(cancelled);
            Assert.Equal("ja", JsonNode.Parse(fake.LastSettings!)!["language"]!.GetValue<string>());
            Assert.Equal(("ja", "manual", (string?)null), State(cancelled));
        }
        finally
        {
            fake.OnCreate = null;
            fake.OnPoll = null;
            runner.TerminateAll(TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>公司詞彙表（R53）：登入就拿、存在檔案（連不上時用）、建議的新詞排除、登出刪掉；舊的伺服器沒有就是空的</summary>
    [Fact]
    public async Task CompanyGlossaryIsFetchedCachedAndClearedOnSignOut()
    {
        fake.GlossaryTerms = ["拾音", "Breeze ASR", "拾音"];
        var file = Path.Combine(home.Path, "enterprise-glossary.json");
        var server = new EnterpriseServer(settings, http, secrets, "4.2.0", "測試的筆電") { AllowLocalHttp = true, Glossary = new CompanyGlossary(file) };
        var changed = 0;
        server.Glossary.Changed += () => changed++;
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        Assert.Equal(["拾音", "Breeze ASR"], server.Glossary.Terms);
        Assert.Equal(1, changed);
        Assert.True(server.Glossary.Contains("breeze asr"));
        Assert.Equal(["自己的", "breeze asr", "拾音"], server.Glossary.Merged(["自己的", "breeze asr"]));
        // 沒有公司的詞（沒登入的人）：自己的詞彙表一個字都不動，跟 4.1.2 一樣（R52.5）
        Assert.Equal(["API", "api", " 前後有空白 "], CompanyGlossary.Merge(["API", "api", " 前後有空白 "], []));
        // 沒變就不通知；重開之後從檔案讀（連不上時照樣用）
        await server.RefreshGlossary();
        Assert.Equal(1, changed);
        Assert.Equal(["拾音", "Breeze ASR"], new CompanyGlossary(file).Terms);
        // 管理者改了：重新讀伺服器的資訊時一起更新
        fake.GlossaryTerms = ["星光專案"];
        await server.RefreshInfo();
        Assert.Equal(["星光專案"], server.Glossary.Terms);
        // 舊的伺服器（404）：沒有
        fake.GlossaryTerms = null;
        await server.RefreshGlossary();
        Assert.Empty(server.Glossary.Terms);
        fake.GlossaryTerms = ["拾音"];
        await server.RefreshGlossary();
        await server.SignOut();
        Assert.Empty(server.Glossary.Terms);
        Assert.False(File.Exists(file));
    }

    /// <summary>公司詞彙表的上限（M§36.2，同 Mac）：最多 500 個、每個最多 100 字，太長的略過</summary>
    [Fact]
    public async Task CompanyGlossaryIsCapped()
    {
        var many = Enumerable.Range(0, 700).Select(i => $"詞{i}").ToList();
        many.Insert(3, new string('長', 101));
        many.Insert(5, new string('剛', 100));
        var limited = CompanyGlossary.Limited(many);
        Assert.Equal(CompanyGlossary.MaxTerms, limited.Count);
        Assert.DoesNotContain(new string('長', 101), limited);
        Assert.Equal(new string('剛', 100), limited[4]);
        Assert.Equal(["詞0", "詞1", "詞2"], limited.Take(3));
        fake.GlossaryTerms = many;
        var server = await SignedIn();
        Assert.Equal(limited, server.Glossary.Terms);
    }

    [Fact]
    public void JoinLinks()
    {
        const string link = "shiyin://join?server=https%3A%2F%2Fshiyin.example.com%2Fbase";
        Assert.True(EnterpriseServer.IsJoin(link));
        Assert.False(EnterpriseServer.IsJoin("shiyin://auth?code=1"));
        Assert.False(EnterpriseServer.IsCallback(link));
        Assert.Equal("https://shiyin.example.com/base", EnterpriseServer.JoinServer(link));
        Assert.Equal("", EnterpriseServer.JoinServer("shiyin://join"));
        Assert.Null(EnterpriseServer.Normalized(EnterpriseServer.JoinServer("shiyin://join?server=http%3A%2F%2Fevil.example.com")));
    }

    [Fact]
    public async Task SummarizerUsesTheAccessTokenAndRefreshesOnce()
    {
        var server = await SignedIn();
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http) { Enterprise = server };
        var format = new OutputFormat("""{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}""", "answer", "answer");
        var json = await llm.GenerateJson(LLMProvider.Enterprise, "", "system", "prompt", format, Deadline);
        Assert.Equal("""{"answer":"好"}""", json);
        Assert.Equal("Bearer " + fake.Access, fake.LastLlmAuth);
        // access token 被伺服器撤銷：換一次再送
        fake.LlmRejectsLeft = 1;
        Assert.Equal("""{"answer":"好"}""", await llm.GenerateJson(LLMProvider.Enterprise, "", "system", "prompt", format, Deadline));
        // 一直被拒絕：登入失效，是設定問題（暫停自動整理）
        fake.LlmRejectsLeft = 5;
        var failure = await Assert.ThrowsAsync<LLMException>(() => llm.GenerateJson(LLMProvider.Enterprise, "", "system", "prompt", format, Deadline));
        Assert.True(failure.IsSetupProblem);
        // 沒登入
        var signedOut = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http) { Enterprise = Server() };
        await server.SignOut();
        Assert.True((await Assert.ThrowsAsync<LLMException>(() => signedOut.GenerateJson(LLMProvider.Enterprise, "", "s", "p", format, Deadline))).IsSetupProblem);
    }

    /// <summary>
    /// 公司的伺服器、拾音雲端的提問也邊產生邊顯示（R161.9、M§36.2、M§36.3）：info 有 llmStream 時帳號記下來，StreamJson 帶 stream、
    /// 一段一段交出去；沒有時不帶 stream（舊的伺服器）；串流中伺服器自己的錯誤只顯示訊息；背景的 GenerateJson 一律不帶
    /// </summary>
    [Fact]
    public async Task AskStreamsOnlyWhenTheServerSaysSo()
    {
        var format = new OutputFormat("""{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}""", "answer", "answer");
        var partials = new List<string>();
        // 舊的伺服器：不帶 stream，照一般的回應
        var server = await SignedIn();
        Assert.False(server.StreamsLlm);
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http) { Enterprise = server };
        Assert.Equal("""{"answer":"好"}""", await llm.StreamJson(LLMProvider.Enterprise, "", "system", "prompt", format, p => { lock (partials) partials.Add(p); }, Deadline));
        Assert.Equal([false], fake.LlmStreamRequested);
        Assert.Empty(partials);
        // 伺服器更新了：重讀 info 之後記下來、帶 stream、一段一段交出去
        fake.LlmStream = true;
        await server.RefreshInfo();
        Assert.True(server.StreamsLlm);
        Assert.True(Server().StreamsLlm);   // 存進 settings.json，重開也在
        var json = await llm.StreamJson(LLMProvider.Enterprise, "", "system", "prompt", format, p => { lock (partials) partials.Add(p); }, Deadline);
        Assert.Equal("""{"answer":"好的"}""", json);
        Assert.Equal([false, true], fake.LlmStreamRequested);
        Assert.Contains("""{"answer":"好""", partials);
        // 背景的整理會議紀錄不串流
        await llm.GenerateJson(LLMProvider.Enterprise, "", "system", "prompt", format, Deadline);
        Assert.Equal([false, true, false], fake.LlmStreamRequested);
        // 送完 [DONE] 不關連線：讀到 [DONE] 就結束，不等到逾時
        fake.LlmStreamKeepOpen = true;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("""{"answer":"好的"}""", await llm.StreamJson(LLMProvider.Enterprise, "", "system", "prompt", format, _ => { }, Deadline));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
        fake.LlmStreamKeepOpen = false;
        // 串流到一半伺服器出錯：只顯示伺服器的訊息
        fake.LlmStreamError = true;
        var failure = await Assert.ThrowsAsync<LLMException>(() => llm.StreamJson(LLMProvider.Enterprise, "", "system", "prompt", format, _ => { }, Deadline));
        Assert.Equal("整理的模型中途出錯了", failure.Message);
        // 伺服器拿掉了：重讀 info 之後不帶
        fake.LlmStreamError = false;
        fake.LlmStream = false;
        await server.RefreshInfo();
        Assert.False(server.StreamsLlm);
    }

    /// <summary>標準答案（M§119.1）：這一場走不走伺服器、是不是只去拿，每一種組合跟 Mac 的 TranscriptionOptions.resolve 一樣</summary>
    [Fact]
    public void ServerDecisionMatchesMac()
    {
        var decisions = Golden.ExpectedJson("server/decisions.json").EnumerateArray().ToList();
        Assert.Equal(24, decisions.Count);
        foreach (var item in decisions)
        {
            var input = item.GetProperty("input");
            bool Flag(string name) => input.GetProperty(name).GetBoolean();
            var (server, collectOnly) = JobRunner.ServerDecision(Flag("settingIsServer"), Flag("hasAccount"), Flag("serverTranscribes"),
                Flag("local"), Flag("uploaded"));
            Assert.True(item.GetProperty("server").GetBoolean() == server && item.GetProperty("collectOnly").GetBoolean() == collectOnly,
                $"server/decisions.json：{input.GetRawText()} 應該是 server={item.GetProperty("server")}、collectOnly={item.GetProperty("collectOnly")}，這邊算出 {server}、{collectOnly}");
        }
    }

    /// <summary>標準答案（M§36.7、E1）：送給伺服器的 settings、伺服器的結果換成段落跟 Mac 一樣（Mac 的說話者在本機辨識，所以比的時候 diarize 用 false）</summary>
    [Fact]
    public void ServerSettingsAndResultsMatchMac()
    {
        var settings = Golden.ExpectedJson("server/settings.json").EnumerateArray().ToList();
        Assert.Equal(4, settings.Count);
        foreach (var item in settings)
        {
            var input = item.GetProperty("input");
            var options = new TranscriptionOptions
            {
                Language = MeetingLanguages.Parse(input.GetProperty("language").GetString()) ?? MeetingLanguage.Zh,
                Glossary = [.. input.GetProperty("glossary").EnumerateArray().Select(x => x.GetString()!)],
                AudioSource = input.GetProperty("audioSource").GetString()!,
                MinSpeakers = input.TryGetProperty("minSpeakers", out var min) ? min.GetInt32() : null,
                ServerEngine = input.TryGetProperty("engine", out var engine) ? engine.GetString() : null,
                Diarize = false,
            };
            Golden.SameJson(item.GetProperty("settings"), System.Text.Json.JsonDocument.Parse(ServerTranscriber.Settings(options).ToJsonString()).RootElement, "server/settings.json");
        }
        var results = Golden.ExpectedJson("server/result.json").EnumerateArray().ToList();
        var inputs = Golden.Fixtures.GetProperty("serverResults").EnumerateArray().ToList();
        Assert.Equal(inputs.Count, results.Count);
        for (var i = 0; i < inputs.Count; i++)
        {
            var o = JsonNode.Parse(inputs[i].GetRawText())!.AsObject();
            string actual;
            try
            {
                var r = ServerTranscriber.Parse(o);
                actual = new JsonObject
                {
                    ["segments"] = new JsonArray([.. r.Transcription.Segments.Select(s => (JsonNode)new JsonObject
                    {
                        ["start"] = s.Start, ["end"] = s.End, ["text"] = s.Text, ["lowConfidence"] = s.LowConfidence,
                    })]),
                    ["seams"] = new JsonArray([.. r.Transcription.Seams.Select(x => (JsonNode)x)]),
                    ["engine"] = r.TranscribedWith,
                }.ToJsonString();
            }
            catch (Shiyin.Whisper.WhisperException e) when (e.Kind == Shiyin.Whisper.WhisperErrorKind.Empty) { actual = "{\"error\":\"empty\"}"; }
            Golden.SameJson(results[i], System.Text.Json.JsonDocument.Parse(actual).RootElement, $"server/result.json[{i}]");
        }
        // Windows 另外用到的：說話者跟著段落（略過的段落不留說話者）
        var first = ServerTranscriber.Parse(JsonNode.Parse(inputs[0].GetRawText())!.AsObject());
        Assert.Equal([1, 2], first.Transcription.Speakers);
        var skipped = ServerTranscriber.Parse(JsonNode.Parse(inputs[3].GetRawText())!.AsObject());
        Assert.Equal((1, 1), (skipped.Transcription.Segments.Count, skipped.Transcription.Speakers.Count));
    }

    /// <summary>伺服器自己擋下的只顯示伺服器的訊息；模型回的錯誤照舊加前綴（R51.6、M§36.3）</summary>
    [Fact]
    public async Task ServerErrorsShowOnlyTheServersMessage()
    {
        var server = await SignedIn();
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http) { Enterprise = server };
        var format = new OutputFormat("""{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}""", "answer", "answer");
        fake.LlmReply = (400, new JsonObject { ["error"] = new JsonObject { ["kind"] = "bad_request", ["message"] = "不是拾音的整理請求，企業伺服器不轉送" } });
        var blocked = await Assert.ThrowsAsync<LLMException>(() => llm.GenerateJson(LLMProvider.Enterprise, "", "s", "p", format, Deadline));
        Assert.Equal("不是拾音的整理請求，企業伺服器不轉送", blocked.Message);
        // 轉送的模型回的錯誤（沒有 kind）：前綴說明是公司的伺服器轉回來的
        fake.LlmReply = (400, new JsonObject { ["error"] = new JsonObject { ["message"] = "model overloaded", ["type"] = "invalid_request_error" } });
        var upstream = await Assert.ThrowsAsync<LLMException>(() => llm.GenerateJson(LLMProvider.Enterprise, "", "s", "p", format, Deadline));
        Assert.Contains("HTTP 400", upstream.Message);
        Assert.Contains("model overloaded", upstream.Message);
        // 額度用完（429）是用量上限，暫停（429）一樣；只有訊息
        var limited = ApiRequest.ServerError(new ApiRequest.Response(429, JsonNode.Parse("""{"error":{"kind":"busy","message":"今天的整理額度用完了"}}"""), "今天的整理額度用完了"))!;
        Assert.Equal((LLMErrorKind.Limited, "今天的整理額度用完了"), (limited.Kind, limited.Message));
        Assert.Null(ApiRequest.ServerError(new ApiRequest.Response(429, JsonNode.Parse("""{"error":{"message":"Rate limit"}}"""), "Rate limit")));
        fake.LlmReply = null;
    }

    [Fact]
    public async Task SummarizerReadinessFollowsTheLogin()
    {
        // 登入時伺服器還沒有模型：已登入但不能整理（R51.3）
        fake.Llm = false;
        var server = await SignedIn();
        settings.EnterpriseSignedIn = () => server.IsSignedIn;
        settings.EnterpriseHasModels = () => server.Account?.Llm == true;
        settings.Set(AppSettings.ProviderKey, "enterprise");
        Assert.Equal(SummarizerProblemKind.EnterpriseNoModels, settings.SummarizerProblem?.Kind);
        // 管理者在後台加了模型：重新讀伺服器的資訊就好，不用重新登入（R51.5）
        fake.Llm = true;
        var changed = 0;
        server.Changed += () => changed++;
        await server.RefreshInfo();
        Assert.Equal(1, changed);
        Assert.Null(settings.SummarizerProblem);
        await server.RefreshInfo();
        Assert.Equal(1, changed);     // 沒變就不通知
        await server.SignOut();
        settings.Set(AppSettings.ProviderKey, "enterprise");
        Assert.Equal(SummarizerProblemKind.EnterpriseSignedOut, settings.SummarizerProblem?.Kind);
    }

    [Fact]
    public async Task CompanyCanTurnOffServerTranscription()
    {
        // 登入時伺服器不提供轉錄（R50.9）：轉錄留在這台電腦，整理照樣用公司的
        fake.TranscriptionEnabled = false;
        settings.Set(AppSettings.TranscriptionEngineKey, "qwen");
        var server = await SignedIn();
        ServerUse.AfterSignIn(settings, server);
        Assert.False(server.Transcribes);
        Assert.False(server.Account?.Transcription);
        Assert.Equal("qwen", settings.TranscriptionEngine);
        Assert.Equal(LLMProvider.Enterprise, settings.ChosenProvider);
        // 公司打開：記下來，但不自動切回伺服器
        fake.TranscriptionEnabled = true;
        await server.RefreshInfo();
        Assert.True(server.Transcribes);
        Assert.Null(server.Account?.Transcription);
        Assert.Equal("qwen", settings.TranscriptionEngine);
        // 員工自己選伺服器之後公司又關掉：改回之前的本機引擎，轉錄也不再走伺服器
        ServerUse.SetTranscription(settings, true);
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        var runner = new JobRunner(db, settings, paths,
            new ModelStore(paths.Models, http, OfflineModels()),
            new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http), new WavDecoder(), new NoEngines(), new NoCompressor(), NoPower.Instance)
            { Enterprise = server };
        Assert.True(runner.UsesEnterprise);
        fake.TranscriptionEnabled = false;
        await server.RefreshInfo();
        Assert.Equal("qwen", settings.TranscriptionEngine);
        Assert.False(runner.UsesEnterprise);
        // 舊的設定還是 server（例如換掉之前就排著的工作）：一樣照本機轉
        settings.Set(AppSettings.TranscriptionEngineKey, "server");
        Assert.False(runner.UsesEnterprise);
        // 換了一個 EnterpriseServer（等於 app 重開）：從設定讀回來
        Assert.False(Server().Transcribes);
    }

    [Fact]
    public async Task SigningInWhereTranscriptionIsOffFixesStaleServerSetting()
    {
        // 從有提供轉錄的公司換到關掉的公司（加入連結換一台、重新登入）：設定還是 server 時改回之前的本機引擎（R50.9），不會卡在 server
        settings.Set(AppSettings.TranscriptionEngineKey, "server");
        settings.Set(ServerUse.LocalEngineKey, "qwen");
        fake.TranscriptionEnabled = false;
        var server = await SignedIn();
        ServerUse.AfterSignIn(settings, server);
        Assert.False(server.Transcribes);
        Assert.Equal("qwen", settings.TranscriptionEngine);
        Assert.False(ServerUse.UsesServerTranscription(settings));
    }

    [Fact]
    public async Task UploadedJobStillCollectsFromServerAfterCompanyTurnsTranscriptionOff()
    {
        // 已經送到伺服器、還沒拿到結果的工作（有 RemoteId）：公司後來關掉伺服器轉錄也照樣去伺服器拿，伺服器的訊息照 R50.5 顯示（R50.9）
        var server = await SignedIn();
        ServerUse.SetTranscription(settings, true);
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        var runner = new JobRunner(db, settings, paths,
            new ModelStore(paths.Models, http, OfflineModels()),
            new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http), new WavDecoder(), new NoEngines(), new NoCompressor(), NoPower.Instance)
            { Enterprise = server };
        var job = new Job { Id = 7, Kind = JobKind.Transcribe };
        fake.TranscriptionEnabled = false;
        await server.RefreshInfo();
        Assert.False(runner.UsesEnterprise);
        Assert.True(runner.TranscribesOnServer(job, new TranscribePayload(null, "job1")));
        // 還沒送出去的照本機轉
        Assert.False(runner.TranscribesOnServer(job, new TranscribePayload(null)));
        // 登出了：沒辦法去拿，照本機轉
        await server.SignOut();
        Assert.False(runner.TranscribesOnServer(job, new TranscribePayload(null, "job1")));
    }

    [Fact]
    public async Task UploadedJobFollowsOwnChoiceWhileCompanyStillTranscribes()
    {
        // 公司照樣提供轉錄、使用者自己改成這台電腦：已經送出去的也照本機轉（同改之前）
        var server = await SignedIn();
        ServerUse.SetTranscription(settings, false);
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        var runner = new JobRunner(db, settings, paths,
            new ModelStore(paths.Models, http, OfflineModels()),
            new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http), new WavDecoder(), new NoEngines(), new NoCompressor(), NoPower.Instance)
            { Enterprise = server };
        Assert.True(server.Transcribes);
        Assert.False(runner.TranscribesOnServer(new Job { Id = 8, Kind = JobKind.Transcribe }, new TranscribePayload(null, "job1")));
    }

    [Fact]
    public async Task CollectOnlyDoesNotUploadAgainWhenServerJobIsGone()
    {
        // 只去拿（R50.9）：伺服器上那份不見了（not_found）就改在這台電腦轉，不重新建立、不重新上傳
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(2);
        var transcriber = new ServerTranscriber(server) { CollectOnly = true };
        await Assert.ThrowsAsync<ServerTranscriber.SwitchToLocalException>(() =>
            transcriber.Transcribe(wav, bytes, sha, new TranscriptionOptions(), "gone", Deadline));
        Assert.Equal(0, fake.CreateCount);
    }

    /// <summary>伺服器一直留不住工作（狀態是不認得的字、查不到）：重建最多 MaxRecreations 次就算失敗，不會一直重傳（M§36.3，同 Mac）</summary>
    [Fact]
    public async Task LostServerJobIsRecreatedAtMostTwice()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(2);
        // 不認得的狀態
        for (var i = 0; i < 10; i++) fake.StatusScript.Enqueue("archived");
        var remoteIds = new List<string?>();
        var failure = await Assert.ThrowsAsync<ServerTranscriber.FailedException>(() =>
            Transcriber(server, remoteIds, []).Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline));
        Assert.Equal("企業伺服器一直沒有留住這場的轉錄工作", failure.Message);
        Assert.Equal(1 + ServerTranscriber.MaxRecreations, fake.CreateCount);
        Assert.Null(remoteIds[^1]);
        // 查不到（not_found）
        fake.StatusScript.Clear();
        fake.CreateCount = 0;
        fake.JobGone = true;
        await Assert.ThrowsAsync<ServerTranscriber.FailedException>(() =>
            Transcriber(server, [], []).Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline));
        Assert.Equal(1 + ServerTranscriber.MaxRecreations, fake.CreateCount);
        // 只去拿的（R50.9）：不重建，改在這台電腦轉
        fake.JobGone = false;
        fake.CreateCount = 0;
        fake.JobStatus = "archived";
        await Assert.ThrowsAsync<ServerTranscriber.SwitchToLocalException>(() =>
            new ServerTranscriber(server) { CollectOnly = true }.Transcribe(wav, bytes, sha, new TranscriptionOptions(), "job1", Deadline));
        Assert.Equal(0, fake.CreateCount);
    }

    /// <summary>重建的次數是「連續」的：伺服器收下工作（排隊、轉錄中）就歸零</summary>
    [Fact]
    public async Task LostServerJobCountResetsOnceTheServerKeepsIt()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(2);
        foreach (var status in new[] { "expired", "cancelled", "queued", "expired", "cancelled" }) fake.StatusScript.Enqueue(status);
        var result = await Transcriber(server, [], []).Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline);
        Assert.NotNull(result);
        Assert.Equal(5, fake.CreateCount);
        Assert.Equal(File.ReadAllBytes(wav), fake.Received);
    }

    /// <summary>登出了（不是登入失效，R49.5）：等伺服器的轉錄改在這台電腦轉，不是停著等重新登入</summary>
    [Fact]
    public async Task SigningOutWhileWaitingSwitchesToThisComputer()
    {
        var server = await SignedIn();
        var (wav, bytes, sha) = Wav(2);
        fake.Busy = true;
        var remoteIds = new List<string?>();
        var notes = new List<ServerNote?>();
        // 等伺服器要等 20 秒才再試：登出時不用等到那時候
        var transcriber = new ServerTranscriber(server)
        {
            OnRemoteId = id => remoteIds.Add(id),
            OnServer = note => { lock (notes) notes.Add(note); },
            RetryDelay = _ => TimeSpan.FromSeconds(20),
        };
        var run = transcriber.Transcribe(wav, bytes, sha, new TranscriptionOptions(), "job1", Deadline);
        await Eventually(Waiting, 10);
        var started = DateTime.UtcNow;
        await server.SignOut();
        Assert.True(server.IsSignedOut);
        var switched = await Assert.ThrowsAsync<ServerTranscriber.SwitchToLocalException>(() => run);
        Assert.False(switched.Automatic);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
        Assert.Equal([null], remoteIds);
        // 一開始就沒有帳號：不連伺服器
        int before;
        lock (fake.Requests) before = fake.Requests.Count;
        await Assert.ThrowsAsync<ServerTranscriber.SwitchToLocalException>(() =>
            new ServerTranscriber(Server()).Transcribe(wav, bytes, sha, new TranscriptionOptions(), null, Deadline));
        lock (fake.Requests) Assert.Equal(before, fake.Requests.Count);

        bool Waiting() { lock (notes) return notes.Any(n => n?.Waiting == true); }
    }

    /// <summary>登入失效不算登出：照舊等使用者重新登入（R49.4）；DEBUG 假裝連不上的伺服器也不算</summary>
    [Fact]
    public async Task ExpiredLoginIsNotSignedOut()
    {
        var server = await SignedIn();
        Assert.False(server.IsSignedOut);
        server.InvalidateAccess();
        fake.RejectRefresh = true;
        await Assert.ThrowsAsync<EnterpriseException>(() => server.AccessToken());
        Assert.False(server.IsSignedIn);
        Assert.False(server.IsSignedOut);
        Assert.True(Server().IsSignedOut is false);
        await server.SignOut();
        Assert.True(server.IsSignedOut);
        Assert.False(new EnterpriseServer(AppSettings.InMemory(), http, new MemorySecrets(), "4.2.0", "測試的筆電") { DebugUnreachable = true }.IsSignedOut);
        Assert.True(new EnterpriseServer(AppSettings.InMemory(), http, new MemorySecrets(), "4.2.0", "測試的筆電").IsSignedOut);
    }

    JobRunner ServerRunner(AppDatabase db, ShiyinPaths paths, EnterpriseServer server)
    {
        settings.Set(AppSettings.TranscriptionEngineKey, "server");
        settings.Set(AppSettings.ProviderKey, "none");
        return new JobRunner(db, settings, paths, new ModelStore(paths.Models, http, OfflineModels()),
            new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http), new WavDecoder(), new NoEngines(), new NoCompressor(), NoPower.Instance)
        {
            IdleDelay = TimeSpan.FromMilliseconds(100), Enterprise = server,
        };
    }

    /// <summary>
    /// 上次拿到結果、還沒存逐字稿 app 就結束了（M§36.3）：伺服器上的工作還在、payload 還記著 id，
    /// 重開後直接再拿結果，不重新上傳、不重新轉錄；存好了才刪
    /// </summary>
    [Fact]
    public async Task FinishedServerJobIsCollectedAgainAfterRestart()
    {
        var server = await SignedIn();
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        var runner = ServerRunner(db, paths, server);
        var source = Path.Combine(home.Path, "會議.wav");
        File.Copy(Wav(4).Wav, source);
        var id = Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
        // 送上去時整場確認換成英文：接著拿結果的不再偵測，轉好了才寫進會議
        db.SetJobPayload(db.LatestJob(id)!.Id!.Value, JobRunner.Encode(new TranscribePayload(null, "job1", "en", "zh")));
        fake.JobStatus = "done";
        runner.Start();
        try
        {
            await Eventually(() => db.Segments(id).Count > 0, 15);
            await Eventually(() => fake.JobStatus == "none", 10);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Equal(["大家好", "開始開會"], db.Segments(id).Select(s => s.Text));
        Assert.Equal(0, fake.CreateCount);
        lock (fake.Requests) Assert.DoesNotContain(fake.Requests, r => r.StartsWith("PATCH", StringComparison.Ordinal));
        Assert.Equal("none", fake.JobStatus);
        Assert.DoesNotContain("remoteId", db.LastTranscribePayload(id) ?? "");
        Assert.DoesNotContain("detected", db.LastTranscribePayload(id) ?? "");
        Assert.Equal(("en", "detected", (string?)"zh"), (db.Meeting(id)!.Language, db.Meeting(id)!.LanguageSource, db.Meeting(id)!.DetectedFrom));
    }

    /// <summary>拿到伺服器的結果後工作被取消（按了取消、會議被丟掉）：不存逐字稿，伺服器上那份也刪掉</summary>
    [Fact]
    public async Task ServerJobIsRemovedWhenCancelledAfterTheResult()
    {
        var server = await SignedIn();
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        using var db = new AppDatabase(paths.Database, paths.Backups);
        var runner = ServerRunner(db, paths, server);
        var source = Path.Combine(home.Path, "會議.wav");
        File.Copy(Wav(4).Wav, source);
        var id = Importer.ImportFile(source, new ImportOptions(), db, paths, settings).Id!.Value;
        // 伺服器回結果的同時使用者按了取消
        fake.OnResult = () => db.CancelJobs(id);
        runner.Start();
        try
        {
            await Eventually(() => Requested("DELETE /api/v1/transcriptions/job1"), 15);
        }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.True(Requested("GET /api/v1/transcriptions/job1/result"));
        Assert.True(Requested("DELETE /api/v1/transcriptions/job1"));
        Assert.Equal("none", fake.JobStatus);
        Assert.Empty(db.Segments(id));

        bool Requested(string request) { lock (fake.Requests) return fake.Requests.Contains(request); }
    }

    [Fact]
    public async Task CompanyCanTurnOffMcp()
    {
        // 舊的伺服器（沒有 mcp）：允許
        var server = await SignedIn();
        Assert.Null(server.Account?.Mcp);
        Assert.False(EnterpriseServer.McpBlocked(settings));
        // 後台關掉：重新讀伺服器的資訊時記下來（R69.6）
        fake.Mcp = false;
        var changed = 0;
        server.Changed += () => changed++;
        await server.RefreshInfo();
        Assert.Equal(1, changed);
        Assert.False(server.Account?.Mcp);
        Assert.True(EnterpriseServer.McpBlocked(settings));
        // 打開：恢復
        fake.Mcp = true;
        await server.RefreshInfo();
        Assert.False(EnterpriseServer.McpBlocked(settings));
        await server.SignOut();
        Assert.False(EnterpriseServer.McpBlocked(settings));
    }

    /// <summary>公司在後台設定的模型（R51.1）：名稱給人看、id 給伺服器、哪個是預設</summary>
    [Fact]
    public async Task CompanyModelsComeFromTheServer()
    {
        var server = await SignedIn();
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http) { Enterprise = server };
        var models = await llm.EnterpriseModels(Deadline);
        Assert.NotNull(models);
        Assert.Equal(["機房的 Gemma 3", "Claude"], models!.Select(m => m.Name));
        Assert.Equal("gemma-3-27b", models.Single(m => m.IsDefault).Id);
        Assert.Equal(["gemma-3-27b", "claude-sonnet-5-5"], await llm.ListModels(LLMProvider.Enterprise, Deadline));
        Assert.Equal("公司", LLMProvider.Enterprise.Label());
        await server.SignOut();
        Assert.Null(await llm.EnterpriseModels(Deadline));
    }
}
