using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 帳號：拾音雲端、公司的伺服器（R136、M§109、design-windows §11.67）：標準答案 server/cloud.json；假伺服器照 M§109.2 回應：
/// info 的 cloud、account、工作區（X-Shiyin-Workspace、workspace_forbidden）、quota_exceeded（轉錄停著等、整理失敗，都不登出）、
/// 403 只有 forbidden 才登出（D221）；轉錄、整理用伺服器的開關記住登入前的設定
/// </summary>
public sealed partial class EnterpriseTests
{
    sealed partial class FakeEnterprise
    {
        /// <summary>這台是拾音雲端（info 多 "cloud": true）</summary>
        public bool Cloud;
        /// <summary>帳號的工作區（第一個是預設）</summary>
        public List<(string Id, string Kind, string Name)> Workspaces = [("12", "personal", "Amy"), ("34", "team", "設計部")];
        /// <summary>每個請求帶的 X-Shiyin-Workspace（「方法 路徑 工作區」，沒帶是 -）</summary>
        public readonly List<string> WorkspaceHeaders = [];
        /// <summary>整理的請求帶的「種類 會議編號」（X-Shiyin-Purpose、X-Shiyin-Meeting，M§109.7）；沒帶是 -</summary>
        public readonly List<string> UseHeaders = [];
        /// <summary>建轉錄工作、整理回 403 quota_exceeded</summary>
        public bool QuotaTranscribe;
        /// <summary>建轉錄工作回 403 quota_exceeded 的 maxMeetingMinutes（比方案的單場上限長）</summary>
        public bool TooLongTranscribe;
        public bool QuotaSummarize;
        public int AccountRequests;
        /// <summary>info 的 transcription.languages、freePlan，account 的 limits（R176、M§148.4）；null 是舊的雲端沒有給</summary>
        public JsonArray? Languages;
        public JsonObject? FreePlan;
        public JsonObject? AccountLimits;
        /// <summary>account 的 usage.transcribeMinutes（個人的工作區）</summary>
        public (long Used, long? Limit) Minutes = (12, 60);
        public int InfoRequests;
        /// <summary>account 的 usage.records（雲端紀錄的空間，R144.10）；null 是伺服器沒給</summary>
        public JsonObject? AccountRecords;

        async Task<bool> HandleCloud(HttpListenerContext c, string method, string path)
        {
            if (method == "GET" && path == "/api/v1/account")
            {
                AccountRequests++;
                // 公司版沒有這個端點
                if (!Cloud) { await Error(c, 404, "not_found"); return true; }
                var header = c.Request.Headers["X-Shiyin-Workspace"];
                var current = Workspaces.FirstOrDefault(w => w.Id == header) is { Id: not null } found ? found : Workspaces[0];
                var team = current.Kind == "team";
                var records = AccountRecords?.DeepClone();
                var account = new JsonObject
                {
                    ["email"] = "amy@example.com", ["name"] = "Amy",
                    ["workspaces"] = new JsonArray([.. Workspaces.Select(w => (JsonNode)new JsonObject { ["id"] = w.Id, ["kind"] = w.Kind, ["name"] = w.Name, ["role"] = "owner" })]),
                    ["workspace"] = current.Id,
                    ["plan"] = new JsonObject { ["id"] = team ? "team" : "free", ["name"] = team ? "Team" : "Free" },
                    ["usage"] = new JsonObject
                    {
                        ["resetsAt"] = "2026-12-01T00:00:00+08:00",
                        ["transcribeMinutes"] = new JsonObject { ["used"] = Minutes.Used, ["limit"] = team ? null : Minutes.Limit },
                        ["summaries"] = new JsonObject { ["used"] = 3, ["limit"] = 10 },
                        ["records"] = records,
                    },
                    ["links"] = new JsonObject { ["pricing"] = Server.Url + "/pricing", ["account"] = Server.Url + "/account" },
                };
                if (AccountLimits is not null) account["limits"] = AccountLimits.DeepClone();
                await Json(c, 200, account);
                return true;
            }
            if (QuotaTranscribe && method == "POST" && path == "/api/v1/transcriptions")
            {
                await Quota(c, "transcribeMinutes", 60, 60);
                return true;
            }
            if (TooLongTranscribe && method == "POST" && path == "/api/v1/transcriptions")
            {
                await Quota(c, "maxMeetingMinutes", 31, 30);
                return true;
            }
            if (QuotaSummarize && method == "POST" && path == "/api/v1/llm/chat/completions")
            {
                await Quota(c, "summaries", 10, 10);
                return true;
            }
            return false;
        }

        static Task Quota(HttpListenerContext c, string limit, int used, int max) => Json(c, 403, new JsonObject
        {
            ["error"] = new JsonObject
            {
                ["kind"] = "quota_exceeded", ["message"] = "用完了", ["limit"] = limit, ["used"] = used, ["max"] = max, ["resetsAt"] = "2026-12-01T00:00:00+08:00",
            },
        });
    }

    EnterpriseServer CloudServer() => new(settings, http, secrets, "5.1.0", "測試的筆電") { AllowLocalHttp = true, CloudDebugUrl = new Uri(fake.Server.Url + "/") };

    async Task<EnterpriseServer> CloudSignedIn()
    {
        fake.Cloud = true;
        var server = CloudServer();
        await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        ServerUse.AfterSignIn(settings, server);
        return server;
    }

    // MARK: 標準答案

    /// <summary>舊用戶的「帳號」對話框（R136.4、R136.8）：沒跳過就跳；跳的時候雲端還沒開放、現在開放了再跳一次；沒完成引導不跳</summary>
    [Fact]
    public void AccountPromptShowsOnceAndAgainWhenCloudOpens()
    {
        Assert.True(CloudService.ShouldPromptAccount(onboarded: true, shown: false, sawCloud: false, cloudAvailable: false));
        Assert.False(CloudService.ShouldPromptAccount(onboarded: true, shown: true, sawCloud: false, cloudAvailable: false));
        Assert.True(CloudService.ShouldPromptAccount(onboarded: true, shown: true, sawCloud: false, cloudAvailable: true));
        Assert.False(CloudService.ShouldPromptAccount(onboarded: true, shown: true, sawCloud: true, cloudAvailable: true));
        Assert.False(CloudService.ShouldPromptAccount(onboarded: false, shown: false, sawCloud: false, cloudAvailable: true));
    }

    /// <summary>標準答案（M§109.5）：account 的解析（數字型的 id、缺 id、負數、小數、不是 http(s) 的連結）、quota_exceeded 的解析和組出來的字（沒有重算日的才比字）、各種錯誤會不會登出</summary>
    [Fact]
    public void CloudMatchesMac()
    {
        var f = JsonNode.Parse(Golden.Fixtures.GetProperty("cloud").GetRawText())!.AsObject();
        static JsonNode? Meter(CloudAccount.Meter? m) => m is null ? null : new JsonObject { ["used"] = m.Used, ["limit"] = m.Limit is long l ? l : null };
        var actual = new JsonObject
        {
            ["account"] = new JsonArray([.. f["account"]!.AsArray().Select(input =>
            {
                var a = CloudAccount.Parse(input);
                return (JsonNode)new JsonObject
                {
                    ["input"] = input?.DeepClone(),
                    ["account"] = a is null ? null : new JsonObject
                    {
                        ["email"] = a.Email, ["name"] = a.Name, ["workspace"] = a.CurrentWorkspace, ["planId"] = a.PlanId, ["planName"] = a.PlanName,
                        ["workspaces"] = new JsonArray([.. a.Workspaces.Select(w => (JsonNode)new JsonObject { ["id"] = w.Id, ["kind"] = w.Kind, ["name"] = w.Name, ["role"] = w.Role })]),
                        ["resetsAt"] = a.ResetsAt, ["transcribeMinutes"] = Meter(a.TranscribeMinutes), ["summaries"] = Meter(a.Summaries),
                        ["pricing"] = a.PricingUrl, ["accountPage"] = a.AccountUrl,
                        ["records"] = Meter(a.Records), ["recordsExpiresAt"] = a.RecordsExpiresAt, ["recordsPage"] = a.RecordsUrl,
                        ["planHasNoRecords"] = a.PlanHasNoRecords,
                    },
                };
            })]),
            ["errors"] = new JsonArray([.. f["errors"]!.AsArray().Select(input =>
            {
                var failure = EnterpriseServer.Failure(input!["status"]!.GetValue<int>(), input["body"]!.ToJsonString());
                var o = new JsonObject { ["input"] = input.DeepClone(), ["expiresLogin"] = failure.ExpiresLogin };
                switch (failure.Kind)
                {
                    case EnterpriseFailure.QuotaExceeded:
                        var q = failure.Quota!;
                        o["kind"] = "quota_exceeded";
                        o["quota"] = new JsonObject
                        {
                            ["limit"] = q.Limit, ["used"] = q.Used is long u ? u : null, ["max"] = q.Max is long m ? m : null, ["resetsAt"] = q.ResetsAt,
                            ["devicesPage"] = q.DevicesPage?.AbsoluteUri,
                        };
                        if (q.ResetsAt is null) o["text"] = q.Text;
                        break;
                    case EnterpriseFailure.Forbidden: o["kind"] = "forbidden"; break;
                    case EnterpriseFailure.LoginExpired: o["kind"] = "login_expired"; break;
                    case EnterpriseFailure.Server: o["kind"] = failure.ServerKind; break;
                    default: o["kind"] = "other"; break;
                }
                return (JsonNode)o;
            })]),
        };
        Golden.Json("server/cloud.json", actual.ToJsonString());
        // 有重算日的字：日期照這台電腦的時區（標準答案不比，這裡比格式）
        var day = DateText.ServerDay("2026-12-01T00:00:00+08:00");
        Assert.Equal($"這個月的雲端轉錄用完了（60／60 分鐘，{day} 重算）。可以升級方案，或改在這台電腦轉錄。",
            new CloudQuota("transcribeMinutes", 60, 60, "2026-12-01T00:00:00+08:00", "").Text);
        Assert.Equal($"這個月的雲端整理用完了（10／10 次，{day} 重算）。可以升級方案，或改用其他整理工具。",
            new CloudQuota("summaries", 10, 10, "2026-12-01T00:00:00+08:00", "").Text);
        Assert.Equal("拾音雲端的額度用完了。可以升級方案。", new CloudQuota("shareGB", null, null, null, "").Text);
    }

    // MARK: 帳號

    /// <summary>登入雲端（R136.1）：帳號記成雲端、名稱換成拾音雲端；轉錄留在這台電腦、整理不動（R136.6）；公司照舊</summary>
    [Fact]
    public async Task CloudSignInIsACloudAccount()
    {
        settings.Set(AppSettings.TranscriptionEngineKey, "qwen");
        settings.Set(AppSettings.ProviderKey, "claude");
        var server = await CloudSignedIn();
        Assert.Equal((EnterpriseKind.Cloud, true, "拾音雲端"), (server.Kind, server.IsCloud, server.DisplayName));
        Assert.Equal("拾音雲端", server.Named("企業伺服器", "拾音雲端"));
        Assert.Equal(("qwen", LLMProvider.Claude), (settings.TranscriptionEngine, settings.ChosenProvider));
        // 雲端的字（R136.9）
        Assert.Equal("拾音雲端的登入已失效，請重新登入", EnterpriseException.Of(EnterpriseFailure.LoginExpired, cloud: server.IsCloud).Message);
        // 拾音雲端的問題用中性的說法（R164）：連不上、5xx、沒有訊息的錯誤是「忙碌中」，沒有網路時照實說；公司的照舊
        var probe = NetworkStatus.Probe;
        try
        {
            NetworkStatus.Probe = () => false;
            Assert.Equal("拾音雲端忙碌中，請稍後再試", EnterpriseException.Of(EnterpriseFailure.Unreachable, "要求逾時。", server.IsCloud).Message);
            Assert.Equal("拾音雲端忙碌中，請稍後再試", EnterpriseServer.Failure(502, "<html>Bad gateway</html>", cloud: true).Message);
            // 伺服器帶 kind 的訊息照用（伺服器那邊也是中性的說法，有的不是忙碌）；沒有附訊息的 413 照實說太大
            Assert.Equal("這場會議沒辦法用拾音雲端整理，可以改用其他整理工具",
                EnterpriseServer.Failure(502, """{"error":{"kind":"upstream_error","message":"這場會議沒辦法用拾音雲端整理，可以改用其他整理工具"}}""", cloud: true).Message);
            Assert.Equal("內容太大，拾音雲端沒辦法處理", EnterpriseServer.Failure(413, "<html>Too large</html>", cloud: true).Message);
            Assert.Equal("密碼不對", EnterpriseServer.Failure(403, """{"error":{"kind":"wrong_password","message":"密碼不對"}}""", cloud: true).Message);
            Assert.Equal("企業伺服器回傳錯誤（HTTP 502）", EnterpriseServer.Failure(502, "<html>Bad gateway</html>", cloud: false).Message);
            Assert.StartsWith("連不到企業伺服器（要求逾時）", EnterpriseException.Of(EnterpriseFailure.Unreachable, "要求逾時。", cloud: false).Message);
            // 已經登入雲端時加入公司的伺服器：公司那台連不到用公司的說法（先連 VPN），不是「拾音雲端忙碌中」
            var join = await Assert.ThrowsAsync<EnterpriseException>(() => server.FetchInfo(new Uri("http://127.0.0.1:1/")));
            Assert.StartsWith("連不到企業伺服器", join.Message);
            NetworkStatus.Probe = () => true;
            Assert.Equal("目前沒有網路，請連上網路後再試", EnterpriseException.Of(EnterpriseFailure.Unreachable, "要求逾時。", server.IsCloud).Message);
        }
        finally { NetworkStatus.Probe = probe; }
        // 公司（info 沒有 cloud）：名稱照舊，登入後預設用公司的（R49.3）
        await server.SignOut();
        fake.Cloud = false;
        var company = Server();
        await company.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        ServerUse.AfterSignIn(settings, company);
        Assert.Equal((EnterpriseKind.Company, false, "企業伺服器（測試公司）"), (company.Kind, company.IsCloud, company.DisplayName));
        Assert.Equal(("server", LLMProvider.Enterprise), (settings.TranscriptionEngine, settings.ChosenProvider));
        Assert.Null(company.CloudAccount);
        fake.AccountRequests = 0;
        await company.RefreshCloudAccount(force: true);
        Assert.Equal(0, fake.AccountRequests);   // 公司版不問 account
        Assert.True(company.CloudAvailable);   // 沒有 --set cloudServerURL 也開放（R136.12）
    }

    /// <summary>
    /// 登入的路上被擋（飯店網路回一頁網頁，D299）：說明照要登入的那台寫，不是照存著的帳號。雲端的網址是內建的，不說「這個網址不是拾音的企業伺服器」
    /// </summary>
    [Fact]
    public async Task BlockedSignInTellsWhichServer()
    {
        const string busy = "拾音雲端忙碌中，請稍後再試", wrong = "這個網址不是拾音的企業伺服器";
        var probe = NetworkStatus.Probe;
        NetworkStatus.Probe = () => false;
        try
        {
            fake.Cloud = true;
            using var company = new FakeEnterprise { Blocked = 403 };
            async Task Check(EnterpriseServer server, string at)
            {
                async Task<string> Message(Func<Task> work) => $"{at}：{(await Assert.ThrowsAsync<EnterpriseException>(work)).Message}";
                foreach (var status in new[] { 200, 401, 403 })
                {
                    (fake.Blocked, company.Blocked) = (status, status);
                    (fake.BlockedOnly, company.BlockedOnly) = (null, null);
                    Assert.Equal($"{at}：{busy}", await Message(() => server.FetchInfo(new Uri(fake.Server.Url + "/"))));
                    Assert.Equal($"{at}：{wrong}", await Message(() => server.FetchInfo(new Uri(company.Server.Url + "/"))));
                    // info 通、換 token 被擋
                    fake.BlockedOnly = company.BlockedOnly = (_, path) => path == "/api/v1/auth/token";
                    Assert.Equal($"{at}：{busy}", await Message(() => server.DebugDevSignIn(fake.Server.Url, "amy@example.com")));
                    Assert.Equal($"{at}：{(status == 200 ? wrong : $"企業伺服器回傳錯誤（HTTP {status}）")}",
                        await Message(() => server.DebugDevSignIn(company.Server.Url, "amy@example.com")));
                }
                (fake.Blocked, company.Blocked) = (null, null);
            }
            var server = CloudServer();
            await Check(server, "還沒登入");
            await server.DebugDevSignIn(fake.Server.Url, "amy@example.com");
            await Check(server, "已經登入雲端");
            Assert.True(server.IsSignedIn);
        }
        finally { NetworkStatus.Probe = probe; }
    }

    /// <summary>雲端的帳號、方案、用量（M§109.3）：30 秒內不重拿；換工作區之後請求帶 X-Shiyin-Workspace；不是成員了改用預設再送一次；登出清掉</summary>
    [Fact]
    public async Task CloudAccountAndWorkspaces()
    {
        var server = await CloudSignedIn();
        await server.RefreshCloudAccount(force: true);
        var account = server.CloudAccount!;
        Assert.Equal(("amy@example.com", "12", "Free", "個人"), (account.Email, account.CurrentWorkspace, account.PlanName, account.WorkspaceName));
        Assert.Equal(new CloudAccount.Meter(12, 60), account.TranscribeMinutes);
        Assert.Equal(fake.Server.Url + "/pricing", account.PricingUrl);
        var requests = fake.AccountRequests;
        await server.RefreshCloudAccount();
        Assert.Equal(requests, fake.AccountRequests);   // 30 秒內不重拿
        await server.SelectWorkspace("34");
        Assert.Equal(("34", "Team", "設計部"), (server.CloudAccount!.CurrentWorkspace, server.CloudAccount.PlanName, server.CloudAccount.WorkspaceName));
        Assert.Null(server.CloudAccount.TranscribeMinutes!.Limit);   // 不限
        await server.RefreshGlossary();
        Assert.Contains("GET /api/v1/glossary 34", fake.WorkspaceHeaders);
        // 退出了那個團隊：workspace_forbidden → 清掉選的工作區、不帶標頭再送一次，不登出
        fake.Workspaces.RemoveAt(1);
        fake.WorkspaceHeaders.Clear();
        await server.RefreshGlossary();
        Assert.Equal(["GET /api/v1/glossary 34", "GET /api/v1/glossary -"], fake.WorkspaceHeaders);
        Assert.Null(settings.String(CloudService.WorkspaceKey));
        Assert.True(server.IsSignedIn);
        await server.SelectWorkspace("12");
        await server.SignOut();
        Assert.Null(settings.String(CloudService.WorkspaceKey));
        Assert.Null(server.CloudAccount);
    }

    /// <summary>403 只有 kind 是 forbidden 才登出（D221；沒有 kind 的見 BlockedNetworkKeepsTheLogin）：額度用完、密碼不對、只能看照常回錯誤</summary>
    [Fact]
    public async Task OnlyForbiddenSignsOut()
    {
        var server = await CloudSignedIn();
        fake.QuotaTranscribe = true;
        var quota = await Assert.ThrowsAsync<EnterpriseException>(() => server.Call(HttpMethod.Post, "api/v1/transcriptions", new StringContent("{}")));
        Assert.Equal((EnterpriseFailure.QuotaExceeded, "transcribeMinutes", 60L), (quota.Kind, quota.Quota!.Limit, quota.Quota.Used));
        Assert.False(quota.IsSetupProblem || quota.IsTemporary);
        Assert.True(server.IsSignedIn);
        Assert.Null(server.ExpiredMessage);
        fake.QuotaTranscribe = false;
        // 帳號被停用：照舊登出
        fake.Disabled = true;
        server.InvalidateAccess();
        var forbidden = await Assert.ThrowsAsync<EnterpriseException>(() => server.Call(HttpMethod.Get, "api/v1/glossary"));
        Assert.True(forbidden.ExpiresLogin);
        Assert.False(server.IsSignedIn);
    }

    /// <summary>雲端的轉錄額度用完（R136.7）：停著等（不是失敗），說明是用了多少、哪天重算，標成額度（畫面多「升級方案…」）；升級了就接著轉</summary>
    [Fact]
    public async Task TranscriptionQuotaWaits()
    {
        var server = await CloudSignedIn();
        fake.QuotaTranscribe = true;
        var (wav, bytes, sha) = Wav(4);
        var notes = new List<ServerNote?>();
        var stages = new List<string>();
        var transcriber = new ServerTranscriber(server)
        {
            OnServer = note => { lock (notes) notes.Add(note); },
            Stage = stage => { lock (stages) stages.Add(stage); },
            QuotaRetry = TimeSpan.FromMilliseconds(100), PollQueued = TimeSpan.FromMilliseconds(10), PollRunning = TimeSpan.FromMilliseconds(10),
        };
        var task = transcriber.Transcribe(wav, bytes, sha, new TranscriptionOptions { Language = MeetingLanguage.Zh }, null, Deadline);
        await Eventually(() => { lock (notes) return notes.Any(n => n?.Quota == true); }, 10);
        ServerNote waiting;
        lock (notes) waiting = notes.First(n => n?.Quota == true)!;
        Assert.True(waiting.Waiting);
        Assert.StartsWith("這個月的雲端轉錄用完了（60／60 分鐘，", waiting.Text);
        lock (stages) Assert.Contains("等拾音雲端", stages);
        Assert.True(MeetingStatus.IsWaitingForServer("等拾音雲端"));
        Assert.True(server.IsSignedIn);
        fake.QuotaTranscribe = false;
        var result = await task;
        Assert.NotNull(result);
        lock (stages) Assert.Contains("拾音雲端轉錄", stages);
    }

    /// <summary>
    /// 比雲端方案的單場上限長（R136.7、maxMeetingMinutes）：不停著等（不佔著轉錄線，後面的會議照常轉），工作直接失敗、
    /// 種類是 ServerTranscriber.tooLong（同 Mac，會議頁給「改在這台電腦轉錄」「升級方案…」），不登出
    /// </summary>
    [Fact]
    public async Task MeetingLongerThanThePlanFailsWithoutWaiting()
    {
        var server = await CloudSignedIn();
        fake.TooLongTranscribe = true;
        var (wav, bytes, sha) = Wav(4);
        var notes = new List<ServerNote?>();
        var transcriber = new ServerTranscriber(server)
        {
            OnServer = note => { lock (notes) notes.Add(note); },
            QuotaRetry = TimeSpan.FromSeconds(30), PollQueued = TimeSpan.FromMilliseconds(10), PollRunning = TimeSpan.FromMilliseconds(10),
        };
        var started = DateTime.UtcNow;
        var failure = await Assert.ThrowsAsync<ServerTranscriber.TooLongException>(() =>
            transcriber.Transcribe(wav, bytes, sha, new TranscriptionOptions { Language = MeetingLanguage.Zh }, null, Deadline));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10), "沒有等額度");
        Assert.Equal("ServerTranscriber.tooLong", failure.LogSummary());
        Assert.Equal("這場會議比方案的單場上限（30 分鐘）長。可以升級方案，或改在這台電腦轉錄。", failure.Message);
        lock (notes) Assert.DoesNotContain(notes, n => n?.Waiting == true);
        Assert.True(server.IsSignedIn);
    }

    /// <summary>整理的請求帶這是哪一場會議的哪一種工作（R136.11、M§109.7）：雲端一場會議只算一次；範圍外的請求不帶、巢狀的出來後回到外面的</summary>
    [Fact]
    public async Task LlmRequestsCarryMeetingAndPurpose()
    {
        var server = await CloudSignedIn();
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http) { Enterprise = server };
        var format = new OutputFormat("""{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}""", "answer", "answer");
        Task Ask() => llm.GenerateJson(LLMProvider.Enterprise, "", "s", "p", format, Deadline);
        await Ask();
        using (LLMUse.Begin(7, "summarize"))
        {
            await Ask();
            using (LLMUse.Begin(null, "test")) await Ask();
            await Ask();
        }
        await Ask();
        Assert.Equal(["- -", "summarize 7", "test -", "summarize 7", "- -"], fake.UseHeaders);
        // 同時進行的兩個工作各帶各的
        fake.UseHeaders.Clear();
        async Task Job(long id, string purpose)
        {
            using var use = LLMUse.Begin(id, purpose);
            await Task.Yield();
            await Ask();
        }
        await Task.WhenAll(Job(1, "correct"), Job(2, "names"));
        Assert.Equal(["correct 1", "names 2"], fake.UseHeaders.Order());
    }

    /// <summary>雲端的整理次數用完（R136.7）：整理失敗、不是設定問題、不登出；整理的請求也帶工作區</summary>
    [Fact]
    public async Task SummarizerQuotaIsNotASetupProblem()
    {
        var server = await CloudSignedIn();
        await server.SelectWorkspace("34");
        var llm = new LLMClient(new MemoryKeys(), new NoTools(), new ProcessRunner(), http) { Enterprise = server };
        var format = new OutputFormat("""{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}""", "answer", "answer");
        Assert.Contains("好", await llm.GenerateJson(LLMProvider.Enterprise, "", "s", "p", format, Deadline));
        Assert.Contains("POST /api/v1/llm/chat/completions 34", fake.WorkspaceHeaders);
        fake.QuotaSummarize = true;
        var e = await Assert.ThrowsAsync<LLMException>(() => llm.GenerateJson(LLMProvider.Enterprise, "", "s", "p", format, Deadline));
        Assert.Equal((LLMErrorKind.Quota, "LLMError.quota", false), (e.Kind, e.LogSummary, e.IsSetupProblem));
        Assert.StartsWith("這個月的雲端整理用完了（10／10 次，", e.Message);
        Assert.Equal("limited", UsageStats.SummarizeFailureKind(e));
        Assert.True(server.IsSignedIn);
        // 不是那個工作區的成員了：整理也改用預設再送一次
        fake.QuotaSummarize = false;
        fake.Workspaces.RemoveAt(1);
        fake.WorkspaceHeaders.Clear();
        Assert.Contains("好", await llm.GenerateJson(LLMProvider.Enterprise, "", "s", "p", format, Deadline));
        Assert.Equal(["POST /api/v1/llm/chat/completions 34", "POST /api/v1/llm/chat/completions -"], fake.WorkspaceHeaders);
        Assert.True(server.IsSignedIn);
    }

    /// <summary>轉錄、整理用伺服器的開關（R49.3、R136.5）：取消時改回登入前的設定</summary>
    [Fact]
    public void ServerUseRemembersTheLocalSettings()
    {
        settings.Set(AppSettings.TranscriptionEngineKey, "qwen");
        settings.Set(AppSettings.ProviderKey, "gemini");
        ServerUse.ApplyCompanyDefaults(settings, llm: true, transcription: true);
        Assert.Equal(("server", LLMProvider.Enterprise), (settings.TranscriptionEngine, settings.ChosenProvider));
        ServerUse.SetTranscription(settings, false);
        ServerUse.SetSummarizer(settings, false);
        Assert.Equal(("qwen", LLMProvider.Gemini), (settings.TranscriptionEngine, settings.ChosenProvider));
        // 再打開再關：還是原本的
        ServerUse.SetTranscription(settings, true);
        ServerUse.SetTranscription(settings, true);
        ServerUse.SetTranscription(settings, false);
        Assert.Equal("qwen", settings.TranscriptionEngine);
        // 沒有記過的：改回預設
        var fresh = AppSettings.InMemory();
        ServerUse.SetTranscription(fresh, true);
        ServerUse.SetTranscription(fresh, false);
        ServerUse.SetSummarizer(fresh, true);
        ServerUse.SetSummarizer(fresh, false);
        Assert.Equal(("breeze", (LLMProvider?)null), (fresh.TranscriptionEngine, fresh.ChosenProvider));
        // 沒選過引擎的不記成 breeze、也不留之前記的舊值，改回時照「中文的字」的預設（簡體是 Qwen3-ASR，M§138.1）
        var simplified = AppSettings.InMemory();
        simplified.Set(AppSettings.ChineseScriptKey, "simplified");
        simplified.Set(ServerUse.LocalEngineKey, "breeze");
        Assert.Equal("qwen", simplified.TranscriptionEngine);
        ServerUse.SetTranscription(simplified, true);
        ServerUse.SetTranscription(simplified, false);
        Assert.Null(simplified.String(AppSettings.TranscriptionEngineKey));
        Assert.Equal("qwen", simplified.TranscriptionEngine);
    }

    /// <summary>正式轉錄引擎沒選過時照「中文的字」（M§138.1、D265）：簡體 Qwen3-ASR、繁體 Breeze；選過的照選的</summary>
    [Fact]
    public void TranscriptionEngineDefaultFollowsChineseScript()
    {
        Assert.Equal("qwen", AppSettings.TranscriptionEngineFor(null, "simplified"));
        Assert.Equal("breeze", AppSettings.TranscriptionEngineFor("breeze", "simplified"));
        Assert.Equal("breeze", AppSettings.TranscriptionEngineFor(null, "traditional"));
        Assert.Equal("qwen", AppSettings.TranscriptionEngineFor("qwen", "traditional"));
        Assert.Equal("server", AppSettings.TranscriptionEngineFor("server", "simplified"));
        // 不認得的值當沒選過（同 Mac）
        Assert.Equal("qwen", AppSettings.TranscriptionEngineFor("whisper", "simplified"));
        // 送伺服器轉錄時的引擎偏好（M§36.2）：用伺服器轉錄時看改用之前記的本機引擎，是 Qwen3-ASR 才帶（同 Mac 的 testServerEnginePreference）
        Assert.Equal("qwen", AppSettings.ServerEngineFor("server", null, "simplified"));
        Assert.Null(AppSettings.ServerEngineFor("server", null, "traditional"));
        Assert.Null(AppSettings.ServerEngineFor("server", "breeze", "simplified"));
        Assert.Equal("qwen", AppSettings.ServerEngineFor("server", "qwen", "traditional"));
        Assert.Equal("qwen", AppSettings.ServerEngineFor("qwen", null, "traditional"));
        Assert.Null(AppSettings.ServerEngineFor("system", "qwen", "simplified"));
        // 從設定組出來的轉錄選項帶上偏好，送伺服器的 settings 才有 engine
        var settings = AppSettings.InMemory();
        settings.Set(AppSettings.ChineseScriptKey, "simplified");
        settings.Set(AppSettings.TranscriptionEngineKey, "server");
        var models = new ModelStore(new ShiyinPaths(home.Path).Models, http, OfflineModels());
        JsonObject Sent() => ServerTranscriber.Settings(TranscriptionOptions.Current(settings, models, MeetingLanguage.Zh, [], "mic", null));
        Assert.Equal("qwen", Sent()["engine"]?.GetValue<string>());
        settings.Set(ServerUse.LocalEngineKey, "breeze");
        Assert.False(Sent().ContainsKey("engine"));
    }

    /// <summary>
    /// 會議頁的「用拾音雲端整理」（R148.3、R148.4、M§125.1）：登入拾音雲端（而且雲端提供整理）才把整理工具改成雲端、排這場的整理（只排一個）；
    /// 沒登入、登入公司、雲端不提供整理時什麼都不改
    /// </summary>
    [Fact]
    public async Task UseCloudSummarizerOnlyForTheCloud()
    {
        EnterpriseServer? current = null;
        settings.EnterpriseSignedIn = () => current?.IsSignedIn == true;
        settings.EnterpriseHasModels = () => current?.Account?.Llm == true;
        (bool Used, List<Job> Jobs) Offer(EnterpriseServer server, string name)
        {
            current = server;
            var (controller, db, _, _) = Device(server, name);
            settings.Remove(AppSettings.ProviderKey);   // 沒選過整理工具（R35.2）
            Assert.True(settings.NeedsProviderSetup);
            var id = db.InsertMeeting(new Meeting { Title = "週會" }, null).Id!.Value;
            db.SaveTranscript(id, [new Segment { MeetingId = id, Start = 0, End = 2, Text = "大家好", Kind = "final" }], 2, 1);
            db.InsertMeeting(new Meeting { Title = "沒整理的另一場" }, null);
            return (controller.UseCloudSummarizer(id), db.ActiveJobs());
        }
        // 沒登入
        var none = Offer(CloudServer(), "none");
        Assert.False(none.Used);
        Assert.Empty(none.Jobs);
        Assert.Null(settings.ChosenProvider);
        // 登入公司
        var company = Server();
        await company.DebugDevSignIn(fake.Server.Url, "amy@example.com");
        Assert.Equal(EnterpriseKind.Company, company.Kind);
        var used = Offer(company, "company");
        Assert.False(used.Used);
        Assert.Empty(used.Jobs);
        Assert.Null(settings.ChosenProvider);
        await company.SignOut();
        // 拾音雲端不提供整理
        fake.Llm = false;
        var noLlm = await CloudSignedIn();
        used = Offer(noLlm, "nollm");
        Assert.False(used.Used);
        Assert.Empty(used.Jobs);
        Assert.Null(settings.ChosenProvider);
        await noLlm.SignOut();
        // 登入拾音雲端：整理工具改成雲端、只排這一場
        fake.Llm = true;
        var cloud = await CloudSignedIn();
        used = Offer(cloud, "cloud");
        Assert.True(used.Used);
        Assert.Equal(LLMProvider.Enterprise, settings.ChosenProvider);
        Assert.False(settings.NeedsProviderSetup);
        var job = Assert.Single(used.Jobs);
        Assert.Equal(JobKind.Summarize, job.Kind);
    }

    /// <summary>整理工具的名稱、回報問題照登入的是哪一種寫（R136.9）</summary>
    [Fact]
    public void NamesFollowTheAccount()
    {
        var company = new EnterpriseAccount("amy@example.com", "Amy", "測試公司", "breeze", true, "1.0.0");
        var cloud = company with { Cloud = true };
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        var db = new Shiyin.Data.AppDatabase(paths.Database, paths.Backups);
        settings.Set(AppSettings.TranscriptionEngineKey, "server");
        var env = new ProblemReport.Environment("5.1.0", "1", "Windows 11", "CPU", 8L << 30, "GPU", "CPU");
        Assert.Contains("- 拾音雲端：已登入（伺服器 1.0.0）", ProblemReport.Text(db, settings, env, cloud, true));
        Assert.Contains("- 轉錄：拾音雲端；", ProblemReport.Text(db, settings, env, cloud, true));
        Assert.Contains("- 企業伺服器：已登入（伺服器 1.0.0）", ProblemReport.Text(db, settings, env, company, true));
        Assert.Equal("公司", LLMProvider.Enterprise.Label());
        Assert.Equal("公司的伺服器還沒登入或登入已失效，請到設定 → 帳號登入",
            new SummarizerProblem(SummarizerProblemKind.EnterpriseSignedOut, LLMProvider.Enterprise).Message);
    }

    /// <summary>
    /// 拾音雲端排隊時看得到方案的優先（R167，同 Mac 的 CloudQueueNoteTests）：照工作的 prioritized（伺服器看工作本身的優先序），
    /// 舊的雲端沒有時看帳號的方案；公司的伺服器、什麼都不知道時照舊
    /// </summary>
    [Fact]
    public void Cloud_queue_note_follows_the_jobs_priority()
    {
        var plain = new ServerNote("前面還有 2 場", Queued: true);
        var priority = new ServerNote("訂閱優先，前面還有 2 場", Queued: true);
        var upgrade = plain with { Upgrade = true };
        ServerNote Note(string? plan, bool? prioritized, bool cloud = true) => ServerTranscriber.QueueNote(2, cloud, plan, prioritized);
        // 照伺服器說的：剛升級、剛到期、換了工作區都對得上
        Assert.Equal(priority, Note("free", true));
        Assert.Equal(priority, Note(null, true));
        Assert.Equal(upgrade, Note(null, false));
        Assert.Equal(upgrade, Note("free", false));
        Assert.Equal(plain, Note("pro", false));   // 付費的方案但這場沒有優先：不叫他升級
        // 舊的雲端：看方案
        Assert.Equal(priority, Note("standard", null));
        Assert.Equal(upgrade, Note("free", null));
        Assert.Equal(plain, Note(null, null));
        Assert.Equal(plain, Note("", null));
        // 公司的伺服器
        Assert.Equal(plain, Note("pro", true, cloud: false));
    }
}
