using System.Net;
using System.Text.Json;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Notes;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// CLI 的整理工具失敗時照固定的代號說原因，代號說不出來就自動再試一次（R180、M§149，同 Mac 的 CLIFailureTests）。
/// 用假的 claude、codex、agy（sh 腳本，只在有 /bin/sh 的機器跑）；回的內容是 2026-12-29 用 Claude Code 2.1.354、Codex 0.180.0、agy 1.6.5 實測的樣子
/// </summary>
public sealed class CliFailureTests : IDisposable
{
    /// <summary>整理的第 n 次印 out.n、err.n，用 code.n 結束，codex 把 result.n 寫進 -o 的檔案；查登入、額度、模型印 名稱.out，用 名稱.code 結束</summary>
    const string Script = """
        #!/bin/sh
        dir=$(dirname "$0")
        printf '%s\n' "$*" >> "$dir/calls"
        answer() { cat "$dir/$1.out" 2>/dev/null; exit "$(cat "$dir/$1.code" 2>/dev/null || echo 0)"; }
        case "$1 $2" in
          "auth status"|"login status"|"login --status") answer login;;
          "usage --json") answer usage;;
          "models "*) answer models;;
          "app-server "*)
            [ -f "$dir/limits.out" ] || exit 2
            while IFS= read -r line; do
              case "$line" in
                *'"id":2,'*) cat "$dir/limits.out";;
                *'"id":3,'*) cat "$dir/catalog.out";;
                *'"id":4,'*) cat "$dir/config.out";;
                *'"id":5,'*) cat "$dir/account.out";;
              esac
            done
            exit 0;;
        esac
        n=$(( $(cat "$dir/count" 2>/dev/null || echo 0) + 1 ))
        echo "$n" > "$dir/count"
        cat > "$dir/input.$n"
        while [ $# -gt 0 ]; do
          [ "$1" = "-o" ] && [ -f "$dir/result.$n" ] && cp "$dir/result.$n" "$2"
          shift
        done
        [ -f "$dir/err.$n" ] && cat "$dir/err.$n" >&2
        [ -f "$dir/out.$n" ] && cat "$dir/out.$n"
        exit "$(cat "$dir/code.$n" 2>/dev/null || echo 0)"

        """;

    /// <summary>agy 的登入伺服器連不連得到</summary>
    sealed class SignInServer : HttpMessageHandler
    {
        public bool Reachable { get; set; } = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => Reachable
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))
            : Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.NameResolutionError));
    }

    sealed class Folder(string dir) : IToolLocator
    {
        public ToolCommand? Find(string name) => new(Path.Combine(dir, name), []);
    }

    sealed class NoKeys : IKeyStore
    {
        public string? Read(string account) => null;
        public bool Exists(string account) => false;
    }

    readonly string tools = TempDirectory.Create();
    readonly SignInServer signIn = new();
    readonly HttpClient http;
    readonly LLMClient client;
    readonly Func<bool> probe = NetworkStatus.Probe;
    readonly (TimeSpan, TimeSpan) delays = CliRun.RetryDelays;
    readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(60));

    public CliFailureTests()
    {
        http = new HttpClient(signIn);
        client = new LLMClient(new NoKeys(), new Folder(tools), new ProcessRunner(), http) { AgyDataDirectory = Path.Combine(tools, "agy-data") };
        NetworkStatus.Probe = () => false;
        CliRun.RetryDelays = (TimeSpan.Zero, TimeSpan.Zero);
    }

    public void Dispose()
    {
        NetworkStatus.Probe = probe;
        CliRun.RetryDelays = delays;
        http.Dispose();
        deadline.Dispose();
        TempDirectory.Delete(tools);
    }

    void Write(string name, string text) => File.WriteAllText(Path.Combine(tools, name), text);
    string Read(string name) => File.Exists(Path.Combine(tools, name)) ? File.ReadAllText(Path.Combine(tools, name)) : "";

    /// <summary>放好假的 CLI（要跑腳本的測試先叫）</summary>
    void FakeTools()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("假的 CLI 是 sh 腳本，只在有 /bin/sh 的機器跑"); return; }
        foreach (var name in new[] { "claude", "codex", "agy" })
        {
            Write(name, Script);
            File.SetUnixFileMode(Path.Combine(tools, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>整理跑了幾次</summary>
    int Runs => int.TryParse(Read("count").Trim(), out var n) ? n : 0;
    string[] Calls => Read("calls").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    Task<string> Ask(LLMProvider provider, string model = "") =>
        client.GenerateJson(provider, model, "S", "P", OutputFormat.MeetingNotes, deadline.Token);

    Task<LLMException> Failure(LLMProvider provider, string model = "") => Assert.ThrowsAsync<LLMException>(() => Ask(provider, model));

    // MARK: Claude Code

    const string ClaudeOk = """
        {"type":"system","subtype":"init","model":"claude-opus-5-6"}
        {"type":"result","subtype":"success","is_error":false,"result":"","structured_output":{"title":"t"}}

        """;

    /// <summary>失敗時 claude 印的：init、assistant（代號在 error）、result（狀態碼在 api_error_status）；limits 是 rate_limit_event 那一行</summary>
    static string ClaudeError(string? code, int? status, string message, string? limits = null) => string.Join("\n", new[]
    {
        """{"type":"system","subtype":"init","model":"claude-opus-5-6"}""", limits,
        $$"""{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"{{message}}"}]}{{(code is null ? "" : $",\"error\":\"{code}\"")}}}""",
        $$"""{"type":"result","subtype":"success","is_error":true,"api_error_status":{{status?.ToString() ?? "null"}},"result":"{{message}}"}""",
    }.OfType<string>()) + "\n";

    /// <summary>代號說得出來的原因：沒登入、額度用完、模型不能用；其他的有代號但不是這三種</summary>
    [Theory]
    [InlineData("authentication_failed", null, "LLMError.notLoggedIn(claude)")]
    [InlineData("authentication_failed", 401, "LLMError.notLoggedIn(claude)")]
    [InlineData("authentication_failed", 403, "LLMError.notLoggedIn(claude)")]
    [InlineData("oauth_org_not_allowed", null, "LLMError.notLoggedIn(claude)")]
    [InlineData("rate_limit", 429, "LLMError.limited")]
    [InlineData("billing_error", 400, "LLMError.limited")]
    [InlineData("unknown", 402, "LLMError.limited")]
    [InlineData("model_not_found", 404, "LLMError.notConfigured")]
    [InlineData("server_error", 529, null)]
    [InlineData("server_error", null, null)]
    [InlineData("invalid_request", 400, null)]
    [InlineData(null, 413, null)]
    [InlineData(null, null, null)]
    public void ClaudeCodes(string? code, int? status, string? expected)
    {
        // 訊息寫什麼都不影響判斷
        foreach (var message in new[] { "x", "usage limit reached, please run /login" })
        {
            var failure = ClaudeCli.Failure(new ProcessResult(1, ClaudeError(code, status, message).Replace("\n", "\r\n"), ""), "");
            Assert.Equal(expected, failure.Reason?.LogSummary);
            Assert.Equal((code is not null || status is not null, true, FailureCause.CliError, message), (failure.Coded, failure.Answered, failure.Cause, failure.ToolMessage));
        }
    }

    [Fact]
    public void ClaudeWithoutJsonIsNotAnswered()
    {
        // 一行 JSON 都沒有（舊版不認得參數）
        var old = ClaudeCli.Failure(new ProcessResult(1, "", "error: unknown option '--effort'\n"), "");
        Assert.Equal((false, false, FailureCause.CliExit1, "error: unknown option '--effort'"), (old.Answered, old.Coded, old.Cause, old.ToolMessage));
        Assert.Null(old.Reason);
        Assert.Equal("""{"title":"t"}""", ClaudeCli.Output(ClaudeOk));
        Assert.Null(ClaudeCli.Output(ClaudeError("server_error", 500, "x")));
        Assert.Null(ClaudeCli.Output("""{"type":"result","is_error":false,"structured_output":null}"""));
        Assert.Null(ClaudeCli.Output(""));
    }

    /// <summary>模型不能用：自己填的寫那個名字；沒填時寫 Claude Code 這次用的</summary>
    [Fact]
    public void ClaudeModelMessage()
    {
        var result = new ProcessResult(1, ClaudeError("model_not_found", 404, "not available"), "");
        Assert.Equal("Claude Code 現在不能用模型 sonnet-9。請到設定 → 整理工具換一個模型，或留空用預設。\nClaude Code 的訊息：not available",
            ClaudeCli.Failure(result, "sonnet-9").Reason!.Message);
        Assert.Equal("Claude Code 預設的模型 claude-opus-5-6 現在不能用。請到設定 → 整理工具的「模型」選一個能用的。\nClaude Code 的訊息：not available",
            ClaudeCli.Failure(result, "").Reason!.Message);
        Assert.Equal("Claude Code 預設的模型現在不能用。請到設定 → 整理工具的「模型」選一個能用的。",
            LLMException.ModelUnavailable(LLMProvider.Claude, "", chosen: false, "").Message);
    }

    /// <summary>額度用完：不再試，說幾點恢復（rate_limit_event 的 resetsAt，只看 rejected 的那一行）</summary>
    [Fact]
    public async Task ClaudeLimitIsNotRetried()
    {
        FakeTools();
        var resets = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3 * 86400);
        Write("out.1", ClaudeError("rate_limit", 429, "You've hit your weekly limit",
            $$$"""{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","resetsAt":{{{resets.ToUnixTimeSeconds()}}},"rateLimitType":"seven_day"}}"""));
        Write("code.1", "1");
        var e = await Failure(LLMProvider.Claude);
        Assert.Equal(LLMErrorKind.Limited, e.Kind);
        Assert.Equal("Claude Code 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Codex 或 API。\n" + LLMException.ResetText(resets, DateTimeOffset.Now), e.Message);
        Assert.Equal(1, Runs);
    }

    /// <summary>伺服器忙：自動再試一次就好</summary>
    [Fact]
    public async Task RetriesOnceAndSucceeds()
    {
        FakeTools();
        Write("out.1", ClaudeError("server_error", 529, "Overloaded"));
        Write("code.1", "1");
        Write("out.2", ClaudeOk);
        Assert.Equal("""{"title":"t"}""", await Ask(LLMProvider.Claude));
        Assert.Equal((2, "P"), (Runs, Read("input.2")));
    }

    /// <summary>一直失敗：再試過一次就停，說明下一行附工具自己的訊息；統計的種類照舊</summary>
    [Fact]
    public async Task GivesUpAfterOneRetry()
    {
        FakeTools();
        for (var n = 1; n <= 2; n++)
        {
            Write($"out.{n}", ClaudeError("server_error", 500, "Internal server error"));
            Write($"code.{n}", "1");
        }
        var e = await Failure(LLMProvider.Claude);
        Assert.Equal("LLMError.failed.cliError", e.LogSummary);
        Assert.Equal("Claude Code 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。\nClaude Code 的訊息：Internal server error", e.Message);
        Assert.Equal(2, Runs);
        // 有代號：不用再問登入
        Assert.DoesNotContain(Calls, c => c.StartsWith("auth status", StringComparison.Ordinal));
    }

    /// <summary>舊版不認得 --effort（一行 JSON 都沒有）：再試的那一次不帶</summary>
    [Fact]
    public async Task OldClaudeWithoutEffort()
    {
        FakeTools();
        Write("err.1", "error: unknown option '--effort'\n");
        Write("code.1", "1");
        Write("out.2", ClaudeOk);
        Write("login.out", """{"loggedIn":true,"email":"a@example.com"}""");
        using (LLMUse.Begin(1, "ask")) Assert.Equal("""{"title":"t"}""", await Ask(LLMProvider.Claude));
        var generations = Calls.Where(c => c.StartsWith("-p", StringComparison.Ordinal)).ToList();
        Assert.Equal([true, false], generations.Select(c => c.Contains("--effort low", StringComparison.Ordinal)));
    }

    /// <summary>一個代號都沒有：問它登入了沒有</summary>
    [Fact]
    public async Task ClaudeWithoutCodesAsksLogin()
    {
        FakeTools();
        Write("err.1", "something odd\n");
        Write("code.1", "1");
        Write("login.out", """{"loggedIn":false}""");
        Write("login.code", "1");
        Assert.Equal("LLMError.notLoggedIn(claude)", (await Failure(LLMProvider.Claude)).LogSummary);
        Assert.Equal(1, Runs);
    }

    /// <summary>沒有網路：不問工具、不再試</summary>
    [Fact]
    public async Task Offline()
    {
        FakeTools();
        NetworkStatus.Probe = () => true;
        Write("out.1", ClaudeError("server_error", null, "Unable to connect to API"));
        Write("code.1", "1");
        var e = await Failure(LLMProvider.Claude);
        Assert.Equal((LLMErrorKind.Unreachable, "目前沒有網路，請連上網路後再試", 1), (e.Kind, e.Message, Runs));
    }

    /// <summary>等著再試的時候按取消：馬上停，不再跑</summary>
    [Fact]
    public async Task CancelWhileWaiting()
    {
        FakeTools();
        CliRun.RetryDelays = (TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        Write("out.1", ClaudeError("server_error", 500, "x"));
        Write("code.1", "1");
        using var cancel = new CancellationTokenSource();
        var run = client.GenerateJson(LLMProvider.Claude, "", "S", "P", OutputFormat.MeetingNotes, cancel.Token);
        await Eventually(() => Runs == 1);
        await Task.Delay(500, deadline.Token);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{clock.Elapsed}");
        Assert.Equal(1, Runs);
    }

    // MARK: Codex

    const string CodexBusy = """
        {"type":"thread.started","thread_id":"1"}
        {"type":"turn.started"}
        {"type":"error","message":"Reconnecting... 1/5"}
        {"type":"turn.failed","error":{"message":"We're currently experiencing high demand, which may cause temporary errors."}}

        """;

    /// <summary>app-server 的回答；額度的內容照官方的欄位</summary>
    void CodexAnswers()
    {
        Write("limits.out", """{"id":2,"result":{"ordinaryUsageAllowed":null,"rateLimits":{"primary":{"usedPercent":20,"resetsAt":1800000000},"secondary":{"usedPercent":35,"resetsAt":1800500000},"credits":{"hasCredits":false,"unlimited":false},"rateLimitReachedType":null}}}""" + "\n");
        Write("catalog.out", """{"id":3,"result":{"data":[{"id":"gpt-6.3","model":"gpt-6.3","hidden":false,"isDefault":true}],"nextCursor":null}}""" + "\n");
        Write("config.out", """{"id":4,"result":{"config":{}}}""" + "\n");
        Write("account.out", """{"id":5,"result":{"account":null,"requiresOpenaiAuth":true}}""" + "\n");
    }

    /// <summary>伺服器忙（訊息是英文、沒有代號）：問過登入、額度、模型都沒問題，自動再試一次就好</summary>
    [Fact]
    public async Task CodexRetriesWhenNothingIsWrong()
    {
        FakeTools();
        CodexAnswers();
        Write("out.1", CodexBusy);
        Write("code.1", "1");
        Write("result.2", """{"title":"週會"}""");
        Assert.Equal("""{"title":"週會"}""", await Ask(LLMProvider.Codex));
        Assert.Equal(2, Runs);
        Assert.Contains("--json", Calls[0]);
        Assert.Single(Calls, c => c.StartsWith("app-server", StringComparison.Ordinal));
    }

    /// <summary>一直失敗：說明下一行是 turn.failed 的訊息（不是重連的那一行、不含提示詞）</summary>
    [Fact]
    public async Task CodexGivesUp()
    {
        FakeTools();
        CodexAnswers();
        for (var n = 1; n <= 2; n++)
        {
            Write($"out.{n}", CodexBusy);
            Write($"err.{n}", "user\n逐字稿的內容\n");
            Write($"code.{n}", "1");
        }
        var e = await Failure(LLMProvider.Codex);
        Assert.Equal("LLMError.failed.cliExit1", e.LogSummary);
        Assert.Equal("Codex 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。\nCodex 的訊息：We're currently experiencing high demand, which may cause temporary errors.", e.Message);
        Assert.Equal(2, Runs);
    }

    /// <summary>設定檔壞掉時 app-server 每一題都回錯誤，codex login status 的結束代碼也是 1（跟沒登入一樣）</summary>
    void BrokenCodexConfig()
    {
        foreach (var (file, id) in new[] { ("limits", 2), ("catalog", 3), ("config", 4), ("account", 5) })
            Write(file + ".out", """{"id":ID,"error":{"code":-32603,"message":"invalid configuration at config.toml:2:6"}}""".Replace("ID", id.ToString()) + "\n");
        Write("login.out", "Error loading configuration: config.toml:2:6: key with no value\n");
        Write("login.code", "1");
    }

    /// <summary>還沒開始就失敗（設定檔壞掉）：沒有事件，錯誤在 stderr。不能說成沒登入，使用者重新登入也沒有用</summary>
    [Fact]
    public async Task CodexErrorBeforeItStarts()
    {
        FakeTools();
        BrokenCodexConfig();
        for (var n = 1; n <= 2; n++) { Write($"err.{n}", "Error loading config.toml: invalid type\n"); Write($"code.{n}", "1"); }
        Assert.EndsWith("換一種。\nCodex 的訊息：Error loading config.toml: invalid type", (await Failure(LLMProvider.Codex)).Message);
    }

    /// <summary>登入被取消：額度查不到才問帳號（換發 token）；不再試</summary>
    [Fact]
    public async Task CodexSignedOut()
    {
        FakeTools();
        CodexAnswers();
        Write("limits.out", """{"id":2,"error":{"code":-32600,"message":"codex account authentication required to read rate limits"}}""" + "\n");
        Write("out.1", CodexBusy);
        Write("code.1", "1");
        Assert.Equal("LLMError.notLoggedIn(codex)", (await Failure(LLMProvider.Codex)).LogSummary);
        Assert.Equal(1, Runs);
    }

    /// <summary>舊版沒有 app-server：問不出原因，照一般的失敗再試一次</summary>
    [Fact]
    public async Task CodexWithoutAppServer()
    {
        FakeTools();
        Write("out.1", CodexBusy);
        Write("code.1", "1");
        Write("login.code", "1");
        Write("result.2", "{}");
        Assert.Equal("{}", await Ask(LLMProvider.Codex));
        Assert.Equal(2, Runs);
    }

    /// <summary>回答的一行一行 → 原因</summary>
    static LLMException? Reason(string[] lines, string model = "")
    {
        var answers = new CodexStatus.Answers();
        foreach (var line in lines) answers.Add(line);
        return answers.Reason(model, "m");
    }

    /// <summary>app-server 的回答 → 原因（M§149.2 的表）</summary>
    [Fact]
    public void CodexReasons()
    {
        const string catalog = """{"id":3,"result":{"data":[{"id":"gpt-6.3","model":"gpt-6.3"},{"id":"gpt-6.3-mini","model":"gpt-6.3-mini","hidden":true}],"nextCursor":null}}""";
        const string config = """{"id":4,"result":{"config":{"model":null,"model_provider":null}}}""";
        static string Limits(string body, string allowed = "null") => """{"id":2,"result":{"ordinaryUsageAllowed":ALLOWED,"rateLimits":BODY}}""".Replace("ALLOWED", allowed).Replace("BODY", body);
        var normal = Limits("""{"primary":{"usedPercent":99,"resetsAt":1800000000},"secondary":null,"credits":null,"rateLimitReachedType":null}""");
        Assert.Null(Reason([normal, catalog, config]));

        // 額度：用滿的那一段、伺服器說的種類、花費上限、伺服器說不能用；還有加購的點數就不算
        const string full = """{"primary":{"usedPercent":100,"resetsAt":4000000000},"secondary":{"usedPercent":40,"resetsAt":4100000000},"credits":{"hasCredits":false,"unlimited":false}}""";
        const string advice = "Codex 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Claude Code 或 API。\n";
        Assert.Equal(advice + LLMException.ResetText(DateTimeOffset.FromUnixTimeSeconds(4_000_000_000), DateTimeOffset.Now), Reason([Limits(full), catalog, config])!.Message);
        Assert.Null(Reason([Limits(full.Replace("\"hasCredits\":false", "\"hasCredits\":true")), catalog, config]));
        foreach (var body in new[] { """{"primary":null,"secondary":null,"rateLimitReachedType":"workspace_member_credits_depleted"}""", """{"primary":null,"secondary":null,"spendControlReached":true}""" })
            Assert.Equal(advice + "Codex 的訊息：m", Reason([Limits(body), catalog, config])!.Message);
        Assert.Equal("LLMError.limited", Reason([Limits("""{"primary":null,"secondary":null}""", "false"), catalog, config])?.LogSummary);
        // 用自訂的服務：ChatGPT 帳號的額度滿了也跟它無關（設定可能寫在 profile 裡，看不出是哪個服務）
        foreach (var own in new[] { "\"model_provider\":\"azure\"", "\"model_provider\":null,\"profile\":\"work\"" })
            Assert.Null(Reason([Limits(full), catalog, config.Replace("\"model_provider\":null", own)]));

        // 模型：清單裡沒有；隱藏的也算有。自訂的服務、清單沒有完整給時不判斷
        Assert.Null(Reason([normal, catalog, config], "gpt-6.3-mini"));
        Assert.Equal("Codex 現在不能用模型 gpt-5。請到設定 → 整理工具換一個模型，或留空用預設。\nCodex 的訊息：m", Reason([normal, catalog, config], "gpt-5")!.Message);
        Assert.Equal("Codex 預設的模型 gpt-5 現在不能用。請到設定 → 整理工具的「模型」選一個能用的。\nCodex 的訊息：m",
            Reason([normal, catalog, config.Replace("\"model\":null", "\"model\":\"gpt-5\"")])!.Message);
        Assert.Null(Reason([normal, catalog, config.Replace("\"model_provider\":null", "\"model_provider\":\"azure\"")], "gpt-5"));
        Assert.Null(Reason([normal, catalog.Replace("\"nextCursor\":null", "\"nextCursor\":\"2\""), config], "gpt-5"));

        // API key 登入：額度查不到、帳號還在，看不出原因；沒登入；自己的服務不用登入
        const string noLimits = """{"id":2,"error":{"code":-32600,"message":"chatgpt authentication required"}}""";
        Assert.Null(Reason([noLimits, catalog, config, """{"id":5,"result":{"account":{"type":"apiKey"},"requiresOpenaiAuth":true}}"""]));
        Assert.Equal("LLMError.notLoggedIn(codex)", Reason([noLimits, catalog, config, """{"id":5,"result":{"account":null,"requiresOpenaiAuth":true}}"""])?.LogSummary);
        Assert.Null(Reason([noLimits, catalog, config, """{"id":5,"result":{"account":null,"requiresOpenaiAuth":false}}"""]));
        // 沒等到的題目不影響已經有答案的：說了沒登入就是沒登入；設定還沒回來時不能拿額度來說
        Assert.Equal("LLMError.notLoggedIn(codex)", Reason([noLimits, """{"id":5,"result":{"account":null,"requiresOpenaiAuth":true}}"""])?.LogSummary);
        Assert.Null(Reason([Limits(full), catalog]));
    }

    /// <summary>什麼時候問完：額度查不到時要等帳號的回答；通知、看不懂的行不算</summary>
    [Fact]
    public void CodexAnswersComplete()
    {
        var answers = new CodexStatus.Answers();
        foreach (var line in new[] { "not json", """{"method":"account/updated","params":{}}""", """{"id":7,"method":"currentTime/read"}""", """{"id":3,"result":{}}""", """{"id":4,"error":{"code":1}}""" })
            answers.Add(line);
        Assert.False(answers.Complete);
        answers.Add("""{"id":2,"error":{"code":-32600}}""");
        Assert.Equal((true, false), (answers.NeedsAccount, answers.Complete));
        answers.Add("""{"id":5,"result":{}}""");
        Assert.True(answers.Complete);
    }

    [Fact]
    public void CodexErrorMessage()
    {
        Assert.Equal("We're currently experiencing high demand, which may cause temporary errors.", CodexCli.ErrorMessage(CodexBusy));
        Assert.Equal("b", CodexCli.ErrorMessage("""{"type":"error","message":"a"}""" + "\r\n" + """{"type":"error","message":"b"}"""));
        Assert.Null(CodexCli.ErrorMessage("user\n逐字稿\n"));
    }

    // MARK: Antigravity

    static string AgyUsage(string gemini) => """{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"name":"Gemini Models","buckets":[{"id":"gemini-weekly","window":"weekly","remaining_fraction":%@,"reset_time":"2099-01-05T02:06:58Z"}]},{"name":"Claude and GPT models","buckets":[{"id":"3p-weekly","window":"weekly","remaining_fraction":0,"reset_time":"2099-01-06T02:06:58Z"}]}]}}}"""
        .Replace("%@", gemini);

    const string AgyFailed = """{"event":"result","result":{"status":"ERROR","error":"Individual quota reached. Resets in 157h34m50s."}}""" + "\n";

    /// <summary>額度分組：Gemini 的跟其他模型的分開算，沒填模型當成 Gemini</summary>
    [Fact]
    public void AgyUsedUp()
    {
        var (half, empty) = (AgyUsage("0.4"), AgyUsage("0"));
        Assert.Null(AgyCli.UsedUp(half, ""));
        Assert.Null(AgyCli.UsedUp(half, "gemini-4-hydrogen-high"));
        Assert.Equal(new DateTimeOffset(2099, 1, 5, 2, 6, 58, TimeSpan.Zero), AgyCli.UsedUp(empty, "")!.Value.ResetsAt);
        Assert.Equal(new DateTimeOffset(2099, 1, 6, 2, 6, 58, TimeSpan.Zero), AgyCli.UsedUp(half, "claude-sonnet-5-6")!.Value.ResetsAt);
        Assert.Null(AgyCli.UsedUp("", ""));
    }

    [Fact]
    public async Task AgyReasons()
    {
        FakeTools();
        Write("out.1", AgyFailed);
        Write("code.1", "3");
        // 沒登入：結束代碼 1，而且連得到登入的伺服器
        Write("login.code", "1");
        Assert.Equal("LLMError.notLoggedIn(agy)", (await Failure(LLMProvider.Antigravity)).LogSummary);
        // 額度用完
        Write("count", "0");
        Write("login.code", "0");
        Write("usage.out", AgyUsage("0"));
        var limited = await Failure(LLMProvider.Antigravity);
        Assert.Equal("LLMError.limited", limited.LogSummary);
        Assert.StartsWith("Antigravity 的用量額度用完了，", limited.Message);
        // 填的模型不在清單裡
        Write("count", "0");
        Write("usage.out", AgyUsage("0.5"));
        Write("models.out", "Fetching available models...\ngemini-4-hydrogen-high\tGemini Hydrogen (High)\n");
        Write("out.2", AgyFailed);
        Write("code.2", "3");
        Assert.Equal("LLMError.notConfigured", (await Failure(LLMProvider.Antigravity, "gemini-2")).LogSummary);
        Assert.Equal(2, Runs);
    }

    /// <summary>用的模型不在清單裡：那只是旁證，先照樣再試一次，好了就算了（只是忙的話不能說成模型不能用、暫停整理）；又失敗才說是模型</summary>
    [Fact]
    public async Task UnlistedModelIsRetriedFirst()
    {
        FakeTools();
        CodexAnswers();
        Write("out.1", CodexBusy);
        Write("code.1", "1");
        Write("result.2", """{"title":"週會"}""");
        Assert.Equal("""{"title":"週會"}""", await Ask(LLMProvider.Codex, "gpt-mine"));
        Write("count", "0");
        Write("out.2", CodexBusy);
        Write("code.2", "1");
        File.Delete(Path.Combine(tools, "result.2"));
        Assert.Equal("LLMError.notConfigured", (await Failure(LLMProvider.Codex, "gpt-mine")).LogSummary);
        Assert.Equal(2, Runs);
        // 工具自己的代號說的（claude 的 model_not_found）：不用再試
        Write("count", "0");
        Write("out.1", ClaudeError("model_not_found", 404, "x"));
        Assert.Equal("LLMError.notConfigured", (await Failure(LLMProvider.Claude, "x")).LogSummary);
        Assert.Equal(1, Runs);
    }

    /// <summary>agy 的結束代碼 1 分不出沒登入和連不到：連不到登入的伺服器時看不出來，照一般的失敗再試一次</summary>
    [Fact]
    public async Task AgyUnreachableIsNotSignedOut()
    {
        FakeTools();
        signIn.Reachable = false;
        Write("login.code", "1");
        Assert.Null(await client.LoginStatus(LLMProvider.Antigravity, deadline.Token));
        for (var n = 1; n <= 2; n++) { Write($"out.{n}", AgyFailed); Write($"code.{n}", "3"); }
        Assert.Equal("Antigravity 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。\nAntigravity 的訊息：Individual quota reached. Resets in 157h34m50s.",
            (await Failure(LLMProvider.Antigravity)).Message);
        Assert.Equal(2, Runs);
    }

    /// <summary>登入狀態只看結束代碼，印出來的字只拿來顯示；舊版 agy 沒有 login --status（結束代碼 2）看 agy models</summary>
    [Fact]
    public async Task LoginStatusReadsExitCodes()
    {
        FakeTools();
        Write("login.out", "Logged in using ChatGPT\n");
        Assert.Equal(new CliLoginStatus(true, "Logged in using ChatGPT"), await client.LoginStatus(LLMProvider.Codex, deadline.Token));
        // Codex 的結束代碼 1：沒登入、設定檔壞掉、用自訂的服務都是，問 app-server 才知道是哪一種；沒有 app-server（舊版）看不出來
        Write("login.code", "1");
        Assert.Null(await client.LoginStatus(LLMProvider.Codex, deadline.Token));
        CodexAnswers();
        Write("limits.out", """{"id":2,"error":{"code":-32600,"message":"codex account authentication required"}}""" + "\n");
        Assert.Equal(new CliLoginStatus(false, ""), await client.LoginStatus(LLMProvider.Codex, deadline.Token));
        // 只問帳號：額度、模型清單、設定都沒有回答也看得出來
        foreach (var file in new[] { "limits", "catalog", "config" }) Write($"{file}.out", "");
        Assert.Equal(new CliLoginStatus(false, ""), await client.LoginStatus(LLMProvider.Codex, deadline.Token));
        Write("account.out", """{"id":5,"result":{"account":null,"requiresOpenaiAuth":false}}""" + "\n");
        Assert.Null(await client.LoginStatus(LLMProvider.Codex, deadline.Token));
        BrokenCodexConfig();
        Write("login.code", "2");
        Assert.Null(await client.LoginStatus(LLMProvider.Codex, deadline.Token));
        Assert.True((await client.LoginStatus(LLMProvider.Antigravity, deadline.Token))!.LoggedIn);
        Write("models.code", "1");
        Assert.False((await client.LoginStatus(LLMProvider.Antigravity, deadline.Token))!.LoggedIn);
        // Claude Code 看 JSON 的欄位
        Write("login.out", """{"loggedIn":true,"authMethod":"claude.ai","email":"a@example.com","subscriptionType":"max"}""");
        Assert.Equal(new CliLoginStatus(true, "a@example.com（Max 方案）"), await client.LoginStatus(LLMProvider.Claude, deadline.Token));
        Write("login.out", "Not logged in");
        Assert.Null(await client.LoginStatus(LLMProvider.Claude, deadline.Token));
    }

    // MARK: 說明

    /// <summary>幾點恢復：今天的只寫幾點，其他天寫日期；過了的不寫</summary>
    [Fact]
    public void ResetText()
    {
        static DateTimeOffset Local(int month, int day, int hour, int minute = 0) => new(new DateTime(2026, month, day, hour, minute, 0, DateTimeKind.Local));
        var now = Local(12, 29, 20);
        Assert.Equal("預計 21:05 恢復。", LLMException.ResetText(Local(12, 29, 21, 5), now));
        Assert.Equal("預計 12月30日 09:00 恢復。", LLMException.ResetText(Local(12, 30, 9), now));
        Assert.Null(LLMException.ResetText(now, now));
        Assert.Null(LLMException.ResetText(Local(12, 28, 9), now));
        Assert.Null(LLMException.UnixTime(0));
        L.Use(new Dictionary<string, string> { ["預計 %@ 恢復。"] = "It should be back %@." });
        try { Assert.Equal("It should be back Dec 30 at 09:00.", LLMException.ResetText(Local(12, 30, 9), now)); }
        finally { L.Use(null); }
    }

    /// <summary>附的訊息併成一行、最多 300 字；沒有訊息就不附</summary>
    [Fact]
    public void ToolMessageIsOneShortLine()
    {
        const string advice = "Codex 的用量額度用完了，等恢復後再試，或到設定 → 整理工具先換成 Claude Code 或 API。";
        Assert.Equal(advice, LLMException.CliLimited(LLMProvider.Codex, null, " \r\n ").Message);
        Assert.Equal(advice + "\nCodex 的訊息：a b", LLMException.CliLimited(LLMProvider.Codex, null, "a\r\n\n  b\n").Message);
        Assert.Equal(advice + "\nCodex 的訊息：" + new string('長', 300) + "…", LLMException.CliLimited(LLMProvider.Codex, null, new string('長', 400)).Message);
        Assert.Equal(advice + "\nCodex 的訊息：" + new string('x', 299) + "…", LLMException.CliLimited(LLMProvider.Codex, null, new string('x', 299) + "😀😀").Message);
        var gaveUp = LLMException.CliGaveUp(LLMProvider.Codex, new CliAttemptException(FailureCause.CliExit1) { ToolMessage = "x", Note = "這是 ChatGPT 附的 codex" });
        Assert.EndsWith("換一種。\nCodex 的訊息：x\n這是 ChatGPT 附的 codex", gaveUp.Message);
        // 引導、設定頁在原因後面再接一句時，不含工具的訊息
        Assert.EndsWith("整理工具換一種。", LLMException.Reason(gaveUp.Message));
        Assert.Equal("只有一段", LLMException.Reason("只有一段"));
        // 失敗橫幅的「重新登入」只認代號
        Assert.True(LLMException.NeedsLogin("LLMError.notLoggedIn(codex)", LLMProvider.Codex));
        Assert.False(LLMException.NeedsLogin("LLMError.notLoggedIn(codex)", LLMProvider.Claude));
        Assert.False(LLMException.NeedsLogin("LLMError.failed.cliExit1", LLMProvider.Codex));
        Assert.False(LLMException.NeedsLogin(null, LLMProvider.Codex));
        Assert.False(LLMException.NeedsLogin("LLMError.rejected", LLMProvider.Gemini));
    }
}
