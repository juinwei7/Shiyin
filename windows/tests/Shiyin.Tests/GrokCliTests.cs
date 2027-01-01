using System.Net;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Notes;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// Grok（grok CLI，R185、M§154、design-windows §11.105）：參數、環境變數、結果和失敗的代號，同 Mac 的 GrokCLITests。
/// 用假的 grok（sh 腳本，只在有 /bin/sh 的機器跑）；回的內容是 2027-01-01 用 grok 1.0.122 接本機的假伺服器錄的
/// </summary>
public sealed class GrokCliTests : IDisposable
{
    /// <summary>grok agent stdio 收到一行招呼就回 hello.out，等輸入關掉才結束；整理的第 n 次記下參數、設定資料夾、兩個提示詞檔、工作目錄，
    /// 把 updates.n 放進設定資料夾當成這次對話的紀錄，印 out.n、err.n，用 code.n 結束</summary>
    const string Script = """
        #!/bin/sh
        dir=$(dirname "$0")
        if [ "$1 $2" = "agent stdio" ]; then
          IFS= read -r line
          printf '%s\n' "$line" >> "$dir/hellos"
          cat "$dir/hello.out" 2>/dev/null
          cat > /dev/null
          exit 0
        fi
        n=$(( $(cat "$dir/count" 2>/dev/null || echo 0) + 1 ))
        echo "$n" > "$dir/count"
        printf '%s\n' "$@" > "$dir/args.$n"
        printf '%s\n' "$GROK_HOME" > "$dir/home.$n"
        cp "$GROK_HOME/bundled/manifest.json" "$dir/manifest.$n"
        cp "$GROK_HOME/config.toml" "$dir/config.$n"
        ls -A > "$dir/workspace.$n"
        while [ $# -gt 0 ]; do
          [ "$1" = "--prompt-file" ] && cp "$2" "$dir/prompt.$n"
          [ "$1" = "--system-prompt-file" ] && cp "$2" "$dir/system.$n"
          shift
        done
        if [ -f "$dir/updates.$n" ]; then
          mkdir -p "$GROK_HOME/sessions/%2Ft/01a2"
          cp "$dir/updates.$n" "$GROK_HOME/sessions/%2Ft/01a2/updates.jsonl"
        fi
        [ -f "$dir/err.$n" ] && cat "$dir/err.$n" >&2
        [ -f "$dir/out.$n" ] && cat "$dir/out.$n"
        exit "$(cat "$dir/code.$n" 2>/dev/null || echo 0)"

        """;

    /// <summary>登入的網站連不連得到</summary>
    sealed class SignInServer : HttpMessageHandler
    {
        public bool Reachable { get; set; } = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            Reachable && request.RequestUri?.Host == "auth.x.ai" ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))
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

    public GrokCliTests()
    {
        http = new HttpClient(signIn);
        client = new LLMClient(new NoKeys(), new Folder(tools), new ProcessRunner(), http);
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
    string Read(string name) => File.Exists(Path.Combine(tools, name)) ? File.ReadAllText(Path.Combine(tools, name)).TrimEnd('\n') : "";

    /// <summary>放好假的 grok（要跑腳本的測試先叫）</summary>
    void FakeGrok()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("假的 CLI 是 sh 腳本，只在有 /bin/sh 的機器跑"); return; }
        Write("grok", Script);
        File.SetUnixFileMode(Path.Combine(tools, "grok"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    int Runs => int.TryParse(Read("count"), out var n) ? n : 0;

    Task<string> Ask(string model = "") => client.GenerateJson(LLMProvider.Grok, model, "S", "逐字稿", OutputFormat.MeetingNotes, deadline.Token);

    Task<LLMException> Failure(string model = "") => Assert.ThrowsAsync<LLMException>(() => Ask(model));

    // MARK: 錄下來的內容

    const string Ok = """{"text":"{\"title\":\"週會\"}","stopReason":"end_turn","structuredOutput":{"title":"t"},"type":"result","subtype":"success","is_error":false}""";
    const string Mismatch = """{"text":"這不是 JSON","structuredOutput":null,"type":"result","subtype":"error_max_structured_output_retries","is_error":true,"errors":["model output was not valid JSON"]}""";
    /// <summary>伺服器沒照限制回：結果包在文字裡</summary>
    const string Written = """{"text":"好的：\n\n```json\n{\"title\":\"t\"}\n```\n要調整再說。","structuredOutput":null,"type":"result","subtype":"error_max_structured_output_retries","is_error":true,"errors":["model output was not valid JSON"]}""";
    const string Stopped = """{"type":"error","message":"Couldn't set model 'x'","cwd":"/t"}""";
    /// <summary>2.0.31 接本機的假伺服器錄的：沒有對話紀錄檔，狀態碼夾在訊息裡</summary>
    static string Unified(int status) =>
        $$"""{"type":"error","message":"Internal error: {\n  \"message\": \"API error (status {{status}}): x\",\n  \"http_status\": {{status}}\n}","cwd":"/t"}""";

    /// <summary>一輪失敗的對話紀錄；data 是 error.data 的 JSON，kind 是 retry_state 的 error_type</summary>
    static string Updates(int code, string data, string kind) => """
        {"timestamp":1,"method":"session/update","params":{"sessionId":"01a2","update":{"sessionUpdate":"user_message_chunk","content":{"type":"text","text":"逐字稿"}}}}
        {"timestamp":2,"method":"_x.ai/session/update","params":{"sessionId":"01a2","update":{"sessionUpdate":"retry_state","type":"failed","error_type":"<kind>","message":"m"}}}
        {"timestamp":3,"method":"_x.ai/session/update","params":{"sessionId":"01a2","update":{"sessionUpdate":"turn_completed","stop_reason":"error","error":{"code":<code>,"message":"Internal error","data":<data>}}}}

        """.Replace("<kind>", kind).Replace("<code>", $"{code}").Replace("<data>", data);

    static string Status(int status, string kind = "api") =>
        Updates(-32603, $$"""{"message":"API error (status {{status}}): x","http_status":{{status}}}""", kind);

    static string Hello(string method) => """
        {"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"_meta":{"grokShell":true,"defaultAuthMethodId":<method>,"modelState":{"currentModelId":"grok-4.6","availableModels":[{"modelId":"grok-4.6","name":"Grok 4.6"},{"modelId":"grok-4.5"}]}}}}

        """.Replace("<method>", method);

    // MARK: 參數、環境變數

    /// <summary>工具一個都不給、不連網；提示詞在檔案裡。跟 Mac 一字不差</summary>
    [Fact]
    public void ArgumentsAreTheSameAsTheMac()
    {
        string[] expected = ["--prompt-file", "/t/prompt.txt", "--system-prompt-file", "/t/system.txt", "--output-format", "json", "--verbatim",
            "--tools", "todo_write", "--disallowed-tools", "todo_write,search_tool,use_tool", "--disable-web-search",
            "--no-memory", "--no-subagents", "--no-plan", "--permission-mode", "dontAsk"];
        Assert.Equal(expected, GrokCli.Arguments("/t/system.txt", "/t/prompt.txt", null, "", null));
        Assert.Equal([.. expected, "--json-schema", "{}", "-m", "grok-4.6", "--effort", "low"], GrokCli.Arguments("/t/system.txt", "/t/prompt.txt", "{}", "grok-4.6", "low"));
    }

    /// <summary>設定資料夾是這次暫存的、登入檔是使用者的；上傳、同步、別的工具的規則都關掉；找到 grok 時補的 PATH 還在</summary>
    [Fact]
    public void EnvironmentIsIsolated()
    {
        var command = GrokCli.Command(new ToolCommand("grok.exe", [], new Dictionary<string, string> { ["PATH"] = @"C:\g" }), @"C:\t\home");
        var variables = command.Environment!;
        Assert.Equal((@"C:\g", @"C:\t\home", "local", "1"), (variables["PATH"], variables["GROK_HOME"], variables["GROK_STORAGE_MODE"], variables["GROK_DISABLE_AUTOUPDATER"]));
        Assert.Equal(GrokCli.AuthFile(Environment.GetEnvironmentVariable), variables["GROK_AUTH_PATH"]);
        foreach (var name in new[] { "GROK_MEMORY", "GROK_TELEMETRY_ENABLED", "GROK_TELEMETRY_TRACE_UPLOAD", "GROK_CLAUDE_RULES_ENABLED", "GROK_CURSOR_MCPS_ENABLED", "GROK_CODEX_SESSIONS_ENABLED",
                     "GROK_AGENT_HOST_SESSION_PORTABILITY", "GROK_MANAGED_MCPS_ENABLED", "GROK_HEADLESS_RETRY_DEADLINE_SECS" })
            Assert.Equal("0", variables[name]);
        Assert.Equal(33, GrokCli.Switches.Count);
        var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".grok", "auth.json");
        static Func<string, string?> Set(params (string Name, string Value)[] values) => name => values.FirstOrDefault(v => v.Name == name).Value;
        Assert.Equal(standard, GrokCli.AuthFile(Set()));
        Assert.Equal(Path.Combine("g", "auth.json"), GrokCli.AuthFile(Set(("GROK_HOME", "g"))));
        Assert.Equal("a.json", GrokCli.AuthFile(Set(("GROK_HOME", "g"), ("GROK_AUTH_PATH", "a.json"))));
        Assert.Equal(standard, GrokCli.AuthFile(Set(("GROK_HOME", ""), ("GROK_AUTH_PATH", ""))));
    }

    /// <summary>不要的功能跟 Mac 一樣多、一樣的名字（讀 Mac 的原始碼比）</summary>
    [Fact]
    public void SwitchesMatchTheMac()
    {
        var mac = File.ReadAllText(Path.Combine(Golden.Root, "..", "..", "Sources", "Shiyin", "Notes", "Backends", "GrokCLI.swift"));
        foreach (var name in GrokCli.Switches.Keys)
        {
            var parts = name.Split('_');
            Assert.Contains(parts is ["GROK", "CLAUDE" or "CURSOR" or "CODEX", _, "ENABLED"] ? $"\"{parts[2]}\"" : name is "GROK_DISABLE_AUTOUPDATER" or "GROK_STORAGE_MODE" ? $"\"{name}\"" : $"\"{name[5..]}\"", mac);
        }
    }

    // MARK: 結果、代號

    [Fact]
    public void AnswerIsTheStructuredOutput()
    {
        Assert.Equal(new GrokCli.Answer("""{"title":"t"}""", Finished: true), GrokCli.ParseAnswer(Ok + "\r\n"));
        Assert.Equal(new GrokCli.Answer(Message: "model output was not valid JSON", Finished: true), GrokCli.ParseAnswer(Mismatch));
        Assert.Equal(new GrokCli.Answer("""{"title":"t"}""", Finished: true), GrokCli.ParseAnswer(Written));
        // 前面的說明提到 {}：不拿空的當結果
        Assert.Equal("""{"title":"a"}""", GrokCli.ParseAnswer("""{"type":"result","text":"照 {} 的格式：{\"title\":\"a\"}"}""").Output);
        Assert.Null(GrokCli.ParseAnswer("""{"type":"result","text":"{}"}""").Output);
        Assert.Equal(new GrokCli.Answer(Message: "Couldn't set model 'x'"), GrokCli.ParseAnswer(Stopped));
        // 空的 structuredOutput 也不算：改看文字，文字裡沒有就是失敗，不會存成空白的紀錄
        Assert.Equal("""{"title":"a"}""", GrokCli.ParseAnswer("""{"type":"result","structuredOutput":{},"text":"{\"title\":\"a\"}"}""").Output);
        foreach (var empty in new[] { "{}", "[]" })
        {
            var answer = GrokCli.ParseAnswer($$$"""{"type":"result","is_error":false,"structuredOutput":{{{empty}}},"text":"{}"}""");
            Assert.Null(answer.Output);
            Assert.True(answer.Finished);
        }
        // 不是物件的結果不算
        Assert.Null(GrokCli.ParseAnswer("""{"type":"result","is_error":false,"structuredOutput":null}""").Output);
        Assert.Null(GrokCli.ParseAnswer("""{"type":"result","is_error":false,"structuredOutput":"x"}""").Output);
        Assert.Equal(new GrokCli.Answer(), GrokCli.ParseAnswer("error: unexpected argument '--json-schema' found"));
        Assert.Equal(new GrokCli.Answer(), GrokCli.ParseAnswer(""));
        // 2.x：狀態碼在訊息裡；跑完的文字裡有同樣的字不算
        Assert.Equal(new GrokCli.Turn(null, 404, Message: "API error (status 404): x"), GrokCli.ParseAnswer(Unified(404)).Turn);
        Assert.Null(GrokCli.ParseAnswer("""{"type":"result","is_error":true,"errors":["{\"http_status\":404}"]}""").Turn);
    }

    /// <summary>代號說得出來的原因；說不出來的是 null（照一般的失敗再試一次）</summary>
    [Fact]
    public void Codes()
    {
        (string Updates, string? Reason)[] cases =
        [
            (Updates(-32003, "\"API error (status 429 Too Many Requests): x\"", "rate_limit"), "LLMError.limited"),
            (Status(402), "LLMError.limited"), (Status(429), "LLMError.limited"),
            (Status(401, "auth"), "LLMError.notLoggedIn(grok)"), (Status(401, "legacy_auth"), "LLMError.notLoggedIn(grok)"),
            (Updates(-32000, "\"x\"", "auth"), "LLMError.notLoggedIn(grok)"),
            (Updates(-32603, "\"x\"", "auth"), "LLMError.notLoggedIn(grok)"),
            // 登入還在，只是剛睡醒之類的換不到憑證：不叫人重新登入
            (Status(401, "auth_transient"), null),
            (Status(404), "LLMError.notConfigured"),
            (Status(403), null), (Status(400), null), (Status(500), null),
            (Updates(-32603, "null", "server"), null),
        ];
        foreach (var (updates, reason) in cases)
        {
            var turn = GrokCli.ParseTurn(updates.Replace("\n", "\r\n"));
            Assert.NotNull(turn);
            var failure = GrokCli.Failure(new ProcessResult(1, "", ""), new GrokCli.Answer(Message: "一句話"), turn, "");
            Assert.Equal(reason, failure.Reason?.LogSummary);
            Assert.Equal((true, true, FailureCause.CliError), (failure.Coded, failure.Answered, failure.Cause));
        }
        Assert.Equal("API error (status 404): x", GrokCli.ParseTurn(Status(404))!.Message);
        Assert.Equal("API error (status 429 Too Many Requests): x", GrokCli.ParseTurn(cases[0].Updates)!.Message);
        // 成功的一輪、不是 JSON 的行、沒有紀錄
        Assert.Null(GrokCli.ParseTurn("""{"params":{"update":{"sessionUpdate":"turn_completed","stop_reason":"end_turn"}}}"""));
        Assert.Null(GrokCli.ParseTurn("x\n"));
        Assert.Null(GrokCli.FailedTurn(Path.Combine(tools, "沒有這個資料夾")));
    }

    [Fact]
    public void HelloSaysWhetherItIsSignedIn()
    {
        var status = GrokStatus.Parse(Hello("\"cached_token\""))!;
        Assert.True(status.SignedIn);
        Assert.Equal([new LLMModelChoice("grok-4.6", "Grok 4.6"), new LLMModelChoice("grok-4.5", "grok-4.5")], status.Models);
        Assert.False(GrokStatus.Parse(Hello("null"))!.SignedIn);
        // 別的通知、錯誤、沒有這個欄位的版本：看不出來
        Assert.Null(GrokStatus.Parse("""{"jsonrpc":"2.0","method":"_x.ai/models","params":{}}"""));
        Assert.Null(GrokStatus.Parse("""{"jsonrpc":"2.0","id":1,"error":{"code":-32601,"message":"x"}}"""));
        Assert.Null(GrokStatus.Parse("""{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"_meta":{"grokShell":true}}}"""));
        Assert.Null(GrokStatus.Parse("Error: x"));
    }

    // MARK: 走一遍

    /// <summary>提示詞在檔案、工作目錄是空的、用完整個刪掉；使用者在等時才加 --effort</summary>
    [Fact]
    public async Task RunsInItsOwnFolder()
    {
        FakeGrok();
        Write("out.1", Ok);
        Assert.Equal("""{"title":"t"}""", await Ask("grok-4.5"));
        // 格式也寫在提示詞裡
        Assert.Equal("S\n\nRespond with only a JSON object that matches this JSON schema, with no other text:\n" + OutputFormat.MeetingNotes.Schema.TrimEnd('\n'), Read("system.1"));
        Assert.Equal(("逐字稿", "", """{"version":"none","checksums":{}}"""), (Read("prompt.1"), Read("workspace.1"), Read("manifest.1")));
        // 使用者在 Claude Code 打開的外掛、~/.agents 都不帶：外掛的 hook 會執行
        Assert.Equal("[claude_compat]\nimported = true\n\n[skills]\nignore = [\"~/.agents\"]", Read("config.1"));
        var arguments = Read("args.1").Split('\n');
        Assert.DoesNotContain(arguments, a => a.Contains("逐字稿"));
        Assert.Equal(["-m", "grok-4.5"], arguments[^2..]);
        Assert.StartsWith(TempDirectory.Root, Read("home.1"));
        Assert.False(Directory.Exists(Path.GetDirectoryName(Read("home.1"))));
        Write("out.2", Ok);
        using (LLMUse.Begin(null, "ask")) await Ask();
        Assert.Equal(["--effort", "low"], Read("args.2").Split('\n')[^2..]);
    }

    /// <summary>伺服器不收格式的限制（400、422）：不帶限制馬上再送一次，不等；又失敗才照一般的失敗再試</summary>
    [Fact]
    public async Task FormatRejectedByTheServer()
    {
        FakeGrok();
        CliRun.RetryDelays = (TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));   // 等到就會逾時
        foreach (var (first, status) in new[] { (1, 400), (3, 422) })
        {
            Write($"updates.{first}", Status(status));
            Write($"out.{first}", Stopped);
            Write($"code.{first}", "1");
            Write($"out.{first + 1}", Written);
            Assert.Equal("""{"title":"t"}""", await Ask("grok-4.5"));
            Assert.Equal(first + 1, Runs);
            Assert.Contains("--json-schema", Read($"args.{first}"));
            Assert.DoesNotContain("--json-schema", Read($"args.{first + 1}"));
            Assert.Equal(Read($"system.{first}"), Read($"system.{first + 1}"));
        }
        CliRun.RetryDelays = (TimeSpan.Zero, TimeSpan.Zero);
        for (var n = 5; n <= 8; n++) { Write($"updates.{n}", Status(400)); Write($"out.{n}", Stopped); Write($"code.{n}", "1"); }
        Assert.Equal("LLMError.failed.cliError", (await Failure()).LogSummary);
        Assert.Equal(8, Runs);
    }

    /// <summary>額度用完、要重新登入、模型不能用：第一次就說，不再試</summary>
    [Fact]
    public async Task KnownReasonsAreNotRetried()
    {
        FakeGrok();
        (string Updates, string Summary, string Start)[] cases =
        [
            (Status(429), "LLMError.limited", "Grok 的用量額度用完了，"), (Status(401, "auth"), "LLMError.notLoggedIn(grok)", "Grok 還沒登入或登入已過期，"),
            (Status(404), "LLMError.notConfigured", "Grok 預設的模型現在不能用。"),
        ];
        for (var i = 0; i < cases.Length; i++)
        {
            Write($"updates.{i + 1}", cases[i].Updates);
            Write($"out.{i + 1}", Stopped);
            Write($"code.{i + 1}", "1");
            var error = await Failure();
            Assert.Equal(cases[i].Summary, error.LogSummary);
            Assert.StartsWith(cases[i].Start, error.Message);
            Assert.Equal(i + 1, Runs);
        }
        Assert.Equal("", Read("hellos"));   // 有代號就不用再問
    }

    /// <summary>2.x：402、404 一樣第一次就說；400 馬上不帶限制再送；401 分不出是不是暫時的，再試一次還是 401 才說要重新登入</summary>
    [Fact]
    public async Task TheUnifiedBuildPutsTheStatusInItsMessage()
    {
        FakeGrok();
        foreach (var (run, status, reason) in new[] { (1, 402, "LLMError.limited"), (2, 404, "LLMError.notConfigured") })
        {
            Write($"out.{run}", Unified(status));
            Write($"code.{run}", "1");
            Assert.Equal(reason, (await Failure()).LogSummary);
            Assert.Equal(run, Runs);
        }
        Write("out.3", Unified(400));
        Write("code.3", "1");
        Write("out.4", Written);
        Assert.Equal("""{"title":"t"}""", await Ask());
        Assert.DoesNotContain("--json-schema", Read("args.4"));
        Write("out.5", Unified(401));
        Write("code.5", "1");
        Write("out.6", Ok);
        Assert.Equal("""{"title":"t"}""", await Ask());
        foreach (var n in new[] { 7, 8 }) { Write($"out.{n}", Unified(401)); Write($"code.{n}", "1"); }
        Assert.Equal("LLMError.notLoggedIn(grok)", (await Failure()).LogSummary);
        Assert.Equal((8, ""), (Runs, Read("hellos")));
    }

    /// <summary>伺服器忙、剛睡醒換不到憑證、內容不符合 schema：自動再試一次，又失敗才說，附 grok 的訊息</summary>
    [Fact]
    public async Task OtherFailuresAreRetriedOnce()
    {
        FakeGrok();
        Write("updates.1", Status(401, "auth_transient"));
        Write("out.1", Stopped);
        Write("code.1", "1");
        Write("out.2", Ok);
        Assert.Equal("""{"title":"t"}""", await Ask());
        Write("out.3", Mismatch);
        Write("updates.4", Status(500));
        Write("out.4", Stopped);
        Write("code.4", "1");
        var error = await Failure();
        Assert.Equal("LLMError.failed.cliError", error.LogSummary);
        Assert.Equal("Grok 沒有完成，已經自動再試過一次。請稍後再試，或到設定 → 整理工具換一種。\nGrok 的訊息：API error (status 500): x", error.Message);
        Assert.Equal((4, ""), (Runs, Read("hellos")));
    }

    /// <summary>對話沒開始就停了：問它登入了沒有、模型在不在清單裡</summary>
    [Fact]
    public async Task AsksWhyItNeverStarted()
    {
        FakeGrok();
        for (var n = 1; n <= 5; n++) { Write($"out.{n}", Stopped); Write($"code.{n}", "1"); }
        Write("hello.out", Hello("null"));
        Assert.Equal("LLMError.notLoggedIn(grok)", (await Failure()).LogSummary);
        Assert.Equal(1, Runs);
        // 模型不在清單裡只是旁證：先再試一次
        Write("hello.out", Hello("\"cached_token\""));
        var model = await Failure("grok-1");
        Assert.Equal("LLMError.notConfigured", model.LogSummary);
        Assert.Equal("Grok 現在不能用模型 grok-1。請到設定 → 整理工具換一個模型，或留空用預設。\nGrok 的訊息：Couldn't set model 'x'", model.Message);
        Assert.Equal(3, Runs);
        // 連不到登入的網站：看不出是不是沒登入
        Write("hello.out", Hello("null"));
        signIn.Reachable = false;
        Assert.Equal("LLMError.failed.cliExit1", (await Failure()).LogSummary);
        Assert.Equal(5, Runs);
    }

    /// <summary>登入狀態、設定頁的模型清單；沒登入時清單是空的（它會列內建的那幾個）</summary>
    [Fact]
    public async Task StatusAndModels()
    {
        FakeGrok();
        Assert.Null(await client.LoginStatus(LLMProvider.Grok, deadline.Token));
        Write("hello.out", Hello("\"cached_token\""));
        Assert.Equal(new CliLoginStatus(true, ""), await client.LoginStatus(LLMProvider.Grok, deadline.Token));
        Assert.Equal([new LLMModelChoice("grok-4.6", "Grok 4.6"), new LLMModelChoice("grok-4.5", "grok-4.5")], await client.ListModelChoices(LLMProvider.Grok, deadline.Token));
        Write("hello.out", Hello("null"));
        Assert.Equal(new CliLoginStatus(false, ""), await client.LoginStatus(LLMProvider.Grok, deadline.Token));
        Assert.Empty(await client.ListModelChoices(LLMProvider.Grok, deadline.Token));
        signIn.Reachable = false;
        Assert.Null(await client.LoginStatus(LLMProvider.Grok, deadline.Token));
    }
}
