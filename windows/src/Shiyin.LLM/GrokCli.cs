using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.Localization;
using Shiyin.Notes;

namespace Shiyin.LLM;

/// <summary>
/// Grok Build（grok，R185、M§154、design-windows §11.105）。grok 是會自己讀寫檔案、執行指令的代理：工具一個都不給（D307）；
/// 每次用自己暫存的設定資料夾，只有登入檔指到使用者的（D308），用完整個刪掉，%USERPROFILE%\.grok 不會留下會議內容
/// </summary>
sealed class GrokCli(LLMClient client, string model) : ILLMBackend
{
    public async Task<string> GenerateJson(string system, string prompt, OutputFormat format, CancellationToken cancel)
    {
        var tool = client.Tools.Find("grok") ?? throw LLMException.NotInstalled("grok");
        var effort = LLMUse.Current?.UserWaiting == true ? ClaudeCli.WaitingEffort : null;
        return await CliRun.Retrying(LLMProvider.Grok, ask: async failure =>
            // 對話開始了就有代號；沒開始的（沒登入、模型名稱不對）問它自己
            failure.Coded ? null : await GrokStatus.Reason(client, tool, model, failure.ToolMessage, cancel),
            // 沒開始對話就停了，可能是舊版不認得 --effort：再試的那一次不帶
            attempt: bare => Attempt(tool, system, prompt, format, bare ? null : effort, cancel), cancel);
    }

    /// <summary>limited：帶 --json-schema，由伺服器限制輸出的格式</summary>
    async Task<string> Attempt(ToolCommand tool, string system, string prompt, OutputFormat format, string? effort, CancellationToken cancel, bool limited = true)
    {
        var dir = TempDirectory.Create();
        try
        {
            // 設定、提示詞放在工作目錄外面；工作目錄是空的
            string home = Path.Combine(dir, "home"), workspace = Path.Combine(dir, "workspace");
            Prepare(home);
            Directory.CreateDirectory(workspace);
            // 提示詞用檔案，不放在命令列參數（R185.4）；grok 有 --prompt-file 時不讀標準輸入
            string systemFile = Path.Combine(dir, "system.txt"), promptFile = Path.Combine(dir, "prompt.txt");
            // 格式也寫進提示詞：用訂閱的帳號，伺服器不一定照 --json-schema 限制（M§154.1）
            await File.WriteAllTextAsync(systemFile, system + "\n\n" + OpenAICompatibleApi.SchemaInstruction + format.Schema, cancel);
            await File.WriteAllTextAsync(promptFile, prompt, cancel);
            var result = await client.Runner.Run(Command(tool, home), Arguments(systemFile, promptFile, limited ? format.Schema : null, model, effort), "",
                workspace, LLMClient.Timeout, cancel);
            var answer = ParseAnswer(result.Stdout);
            if (answer.Output is { } output) return output;
            var turn = FailedTurn(home) ?? answer.Turn;
            // 400、422：可能是伺服器不收格式的限制，不看訊息，不帶限制再送一次就知道（同 M§149.3）
            if (limited && turn?.Status is 400 or 422) return await Attempt(tool, system, prompt, format, effort, cancel, limited: false);
            throw Failure(result, answer, turn, model);
        }
        finally { TempDirectory.Delete(dir); }
    }

    /// <summary>只問一次就結束。工具先只留一個、再把它拿掉：模型收到 0 個工具（D307；--tools "" 沒有作用，search_tool、use_tool 是 MCP 的）</summary>
    internal static List<string> Arguments(string system, string prompt, string? schema, string model, string? effort)
    {
        var args = new List<string>
        {
            "--prompt-file", prompt, "--system-prompt-file", system, "--output-format", "json", "--verbatim",
            "--tools", "todo_write", "--disallowed-tools", "todo_write,search_tool,use_tool", "--disable-web-search",
            "--no-memory", "--no-subagents", "--no-plan", "--permission-mode", "dontAsk",
        };
        if (schema is not null) args.AddRange(["--json-schema", schema]);
        if (model.Length > 0) args.AddRange(["-m", model]);
        if (effort is not null) args.AddRange(["--effort", effort]);
        return args;
    }

    /// <summary>這次不要的功能（M§154.2）：更新、記憶、另外的小請求、統計；登入後對話預設可以同步到帳號，也關掉；其他工具的規則、帳號上接的服務不帶。
    /// HEADLESS_RETRY_DEADLINE_SECS：5 分鐘沒有輸出它就自己停，長的會議想得比這久，照拾音的 20 分鐘</summary>
    internal static readonly IReadOnlyDictionary<string, string> Switches = MakeSwitches();

    static Dictionary<string, string> MakeSwitches()
    {
        var switches = new Dictionary<string, string> { ["GROK_DISABLE_AUTOUPDATER"] = "1", ["GROK_STORAGE_MODE"] = "local" };
        foreach (var name in new[] { "MEMORY", "WORKFLOWS", "TURN_SUMMARY", "TITLE_REFRESH", "SESSION_RECAP", "SESSION_SEARCH",
                     "TELEMETRY_ENABLED", "TELEMETRY_TRACE_UPLOAD", "FEEDBACK_ENABLED", "AGENT_HOST_SESSION_PORTABILITY",
                     "MANAGED_MCPS_ENABLED", "MANAGED_MCP_GATEWAY_TOOLS_ENABLED", "HEADLESS_RETRY_DEADLINE_SECS" }) switches[$"GROK_{name}"] = "0";
        foreach (var tool in new[] { "CLAUDE", "CURSOR", "CODEX" })
            foreach (var kind in new[] { "AGENTS", "HOOKS", "MCPS", "RULES", "SKILLS", "SESSIONS" }) switches[$"GROK_{tool}_{kind}_ENABLED"] = "0";
        return switches;
    }

    /// <summary>環境變數關不掉的兩種：使用者在 Claude Code 打開的外掛（它的 hook 會執行，拿得到整份逐字稿和紀錄）、~/.agents 的技能和指令。
    /// imported 是它「已經匯入過 Claude 的設定」的記號：之後只看自己的設定，這裡是空的</summary>
    internal const string Config = "[claude_compat]\nimported = true\n\n[skills]\nignore = [\"~/.agents\"]\n";

    /// <summary>建好這次的設定資料夾。先放一份空的清單，它就不會每次重抓一份子代理的範本（一小時內抓過的不再抓）</summary>
    internal static void Prepare(string home)
    {
        var bundled = Path.Combine(home, "bundled");
        Directory.CreateDirectory(bundled);
        File.WriteAllText(Path.Combine(bundled, "manifest.json"), """{"version":"none","checksums":{}}""");
        File.WriteAllText(Path.Combine(home, "config.toml"), Config);
    }

    /// <summary>加上這次的環境變數；home 是這次暫存的設定資料夾</summary>
    internal static ToolCommand Command(ToolCommand tool, string home)
    {
        var variables = new Dictionary<string, string>(tool.Environment ?? new Dictionary<string, string>());
        foreach (var (name, value) in Switches) variables[name] = value;
        variables["GROK_HOME"] = home;
        variables["GROK_AUTH_PATH"] = AuthFile(Environment.GetEnvironmentVariable);
        return tool with { Environment = variables };
    }

    /// <summary>使用者的登入檔在哪裡，同 grok 自己的規則。拾音只告訴它位置，不讀內容（R55.2）</summary>
    internal static string AuthFile(Func<string, string?> variable) =>
        variable("GROK_AUTH_PATH") is { Length: > 0 } path ? path
            : Path.Combine(variable("GROK_HOME") is { Length: > 0 } home ? home
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".grok"), "auth.json");

    /// <summary>Message：grok 自己的訊息；Finished：對話跑完了，只是內容不能用；Turn：2.x 沒有對話紀錄檔，伺服器的狀態碼夾在訊息裡</summary>
    internal sealed record Answer(string? Output = null, string? Message = null, bool Finished = false, Turn? Turn = null);

    /// <summary>標準輸出是一個 JSON 物件：照限制回的在 structuredOutput；伺服器沒照限制時結果在文字裡，常包著 ```json（同 agy，M§95.1）；
    /// 沒跑起來、失敗是 {"type":"error","message":…}</summary>
    internal static Answer ParseAnswer(string stdout)
    {
        if (ModelList.Object(stdout) is not { } o) return new();
        var finished = ModelList.Text(o["type"]) != "error";
        // 只收有內容的物件：空的 {} 會存成空白的紀錄（同文字那一條路）
        if (finished && o["is_error"]?.GetValueKind() != JsonValueKind.True
            && (o["structuredOutput"] ?? o["structured_output"]) is JsonObject { Count: > 0 } output)
            return new(output.ToJsonString(), Finished: true);
        if (finished && ModelList.Text(o["text"]) is { } text && AgyCli.FirstJsonObject(text) is { } written) return new(written, Finished: true);
        var errors = string.Join(" ", (o["errors"] as JsonArray ?? []).Select(ModelList.Text).OfType<string>());
        var message = new[] { ModelList.Text(o["message"]), errors }.FirstOrDefault(m => !string.IsNullOrEmpty(m));
        return new(Message: message, Finished: finished, Turn: finished || message is null ? null : TurnInMessage(message));
    }

    /// <summary>2.x 的訊息：Internal error: {"message":"API error (status 404 Not Found): …","http_status":404}</summary>
    static Turn? TurnInMessage(string message) =>
        AgyCli.FirstJsonObject(message) is { } inner && ModelList.Object(inner) is { } o && Number(o["http_status"]) is { } status
            ? new(null, status, Message: ModelList.Text(o["message"])) : null;

    /// <summary>這次對話的紀錄裡，失敗的那一輪（M§154.4）：代號只有這裡有，標準輸出只給一句話。
    /// Code：-32003 額度用完（HTTP 429）、-32000 要登入，2.x 沒有；Kind：auth 要使用者重新登入，auth_transient 登入還在、只是暫時換不到憑證，自己會好</summary>
    internal sealed record Turn(int? Code, int? Status = null, string? Kind = null, string? Message = null);

    internal static Turn? FailedTurn(string home)
    {
        // sessions\<工作目錄>\<對話>\updates.jsonl：這個設定資料夾只跑過這一次，只有一份
        var sessions = Path.Combine(home, "sessions");
        try
        {
            return Directory.Exists(sessions) && Directory.EnumerateFiles(sessions, "updates.jsonl", SearchOption.AllDirectories).FirstOrDefault() is { } file
                ? ParseTurn(File.ReadAllText(file)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static Turn? ParseTurn(string updates)
    {
        string? kind = null;
        Turn? turn = null;
        foreach (var line in updates.Split('\n'))
        {
            if ((ModelList.Object(line)?["params"] as JsonObject)?["update"] is not JsonObject update) continue;
            switch (ModelList.Text(update["sessionUpdate"]))
            {
                case "retry_state" when ModelList.Text(update["type"]) == "failed": kind = ModelList.Text(update["error_type"]); break;
                case "turn_completed":
                    var error = update["error"] as JsonObject;
                    var data = error?["data"] as JsonObject;
                    turn = Number(error?["code"]) is not { } code ? null
                        : new(code, Number(data?["http_status"]), Message: ModelList.Text(data?["message"]) ?? ModelList.Text(error!["data"]));
                    break;
            }
        }
        return turn is null ? null : turn with { Kind = kind };
    }

    static int? Number(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

    /// <summary>沒有結果的原因：代號說得出來的直接說，其他的照一般的失敗再試一次</summary>
    internal static CliAttemptException Failure(ProcessResult result, Answer answer, Turn? turn, string model)
    {
        var message = turn?.Message ?? answer.Message ?? result.StderrTail(500);
        // 2.x 的 401 分不出是要重新登入、還是暫時換不到憑證
        var unsure = turn is { Code: null, Status: 401 };
        LLMException? reason = (turn?.Code, turn?.Status, turn?.Kind) switch
        {
            _ when unsure => null,
            (-32003, _, _) or (_, 402 or 429, _) => LLMException.CliLimited(LLMProvider.Grok, null, message),
            (_, _, "auth_transient") => null,
            (-32000, _, _) or (_, 401, _) or (_, _, "auth") => LLMException.NotLoggedIn("grok"),
            (_, 404, _) => LLMException.ModelUnavailable(LLMProvider.Grok, model, chosen: model.Length > 0, message),
            _ => null,
        };
        var known = turn is not null || answer.Finished;
        return new CliAttemptException(known ? FailureCause.CliError : FailureCauses.Cli(result))
        {
            Reason = reason, Unsure = unsure ? LLMException.NotLoggedIn("grok") : null, Coded = known, ToolMessage = message, Answered = known,
        };
    }

    public async Task<List<string>> ListModels(CancellationToken cancel) => [.. (await ListChoices(cancel)).Select(c => c.Id)];

    /// <summary>這個帳號能用的模型和名稱；沒登入、問不到是空的</summary>
    public async Task<List<LLMModelChoice>> ListChoices(CancellationToken cancel)
    {
        if (client.Tools.Find("grok") is not { } tool) return [];
        try { return await GrokStatus.Ask(client.Runner, tool, cancel) is { SignedIn: true } status ? status.Models : []; }
        catch (OperationCanceledException) { return []; }
    }
}

/// <summary>登入了沒有、能用哪些模型（M§154.4）：跟 grok agent stdio（ACP，編輯器接 grok 用的介面）打一次招呼，不開對話、不花額度，約 0.1 秒</summary>
sealed record GrokStatus(bool SignedIn, List<LLMModelChoice> Models)
{
    const string Hello = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":1,"clientCapabilities":{}}}""" + "\n";

    /// <summary>登入的網站：沒登入、登入過期又連不到，grok 的回答一樣，多連一次才分得出來</summary>
    static readonly Uri SignInServer = new("https://auth.x.ai/");

    /// <summary>招呼的回答；別的行、舊版沒有這個欄位是 null（看不出來）</summary>
    internal static GrokStatus? Parse(string line)
    {
        if (ModelList.Object(line) is not { } o || o["id"] is not JsonValue id || !id.TryGetValue<int>(out var n) || n != 1
            || (o["result"] as JsonObject)?["_meta"] is not JsonObject meta || !meta.ContainsKey("defaultAuthMethodId")) return null;
        var models = (meta["modelState"] as JsonObject)?["availableModels"] as JsonArray ?? [];
        return new(ModelList.Text(meta["defaultAuthMethodId"]) is not null,
            [.. models.OfType<JsonObject>().Where(m => ModelList.Text(m["modelId"]) is { Length: > 0 })
                .Select(m => new LLMModelChoice(ModelList.Text(m["modelId"])!, ModelList.Text(m["name"]) ?? ModelList.Text(m["modelId"])!))]);
    }

    /// <summary>標準輸入要開著等回答；15 秒沒有回答是 null</summary>
    internal static async Task<GrokStatus?> Ask(ProcessRunner runner, ToolCommand tool, CancellationToken cancel)
    {
        GrokStatus? status = null;
        var home = TempDirectory.Create();
        var input = new ProcessInput();
        input.Write(Hello);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try
        {
            GrokCli.Prepare(home);
            await runner.Talk(GrokCli.Command(tool, home), ["agent", "stdio"], input, Path.GetTempPath(), TimeSpan.FromSeconds(15), stop.Token, line =>
            {
                if (status is not null || Parse(line) is not { } answer) return;
                status = answer;
                // 問完了：關掉輸入它就會結束；3 秒還在就結束它
                input.Close();
                stop.CancelAfter(TimeSpan.FromSeconds(3));
            });
        }
        catch (Exception e) when (ModelList.CannotRun(e)) { cancel.ThrowIfCancellationRequested(); }
        finally { TempDirectory.Delete(home); }
        return status;
    }

    /// <summary>登入過期又連不到時它也說沒登入：連得到登入的網站才算；看不出來是 null</summary>
    internal static async Task<bool?> LoggedIn(ProcessRunner runner, ToolCommand tool, HttpClient http, CancellationToken cancel) =>
        await Ask(runner, tool, cancel) is not { } status ? null : status.SignedIn ? true : await Reachable(http, cancel) ? false : null;

    static async Task<bool> Reachable(HttpClient http, CancellationToken cancel) =>
        !(await NetworkStatus.Visit(http, HttpMethod.Head, SignInServer, TimeSpan.FromSeconds(8), cancel)).Unreachable;

    /// <summary>對話沒開始就停了的原因：沒登入、填的模型不在清單裡；說不出來是 null</summary>
    internal static async Task<LLMException?> Reason(LLMClient client, ToolCommand tool, string model, string message, CancellationToken cancel)
    {
        if (await Ask(client.Runner, tool, cancel) is not { } status) return null;
        if (!status.SignedIn) return await Reachable(client.Http, cancel) ? LLMException.NotLoggedIn("grok") : null;
        return model.Length == 0 || status.Models.Count == 0 || status.Models.Any(m => m.Id == model) ? null
            : LLMException.ModelUnavailable(LLMProvider.Grok, model, chosen: true, message);
    }
}
