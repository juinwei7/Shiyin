using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shiyin.LLM;

/// <summary>
/// codex exec 失敗的原因（R180、M§149.2，同 Mac 的 CodexStatus）：它的錯誤只有訊息、沒有代號，所以失敗之後問 codex app-server
///（JSON-RPC 走標準輸入輸出，Codex 自己的桌面版、編輯器外掛用的介面）登入、額度、模型。不花額度，約半秒
/// </summary>
static class CodexStatus
{
    const string Hello =
        """{"id":1,"method":"initialize","params":{"clientInfo":{"name":"shiyin","title":"Shiyin","version":"1.0"}}}""" + "\n"
        + """{"method":"initialized"}""" + "\n";

    /// <summary>失敗之後一次問完：額度、模型清單（含隱藏的）、設定</summary>
    const string Questions =
        """{"id":2,"method":"account/rateLimits/read"}""" + "\n"
        + """{"id":3,"method":"model/list","params":{"includeHidden":true}}""" + "\n"
        + """{"id":4,"method":"config/read","params":{"includeLayers":false}}""" + "\n";

    /// <summary>登入了沒有。refresh：換發 token 才知道登入是不是被取消了，額度查不到時才這樣問。不能每次都換發：
    /// 換發的 token 只能用一次，會跟使用者正在用的 Codex 搶</summary>
    static string Account(bool refresh) => """{"id":5,"method":"account/read","params":{"refreshToken":""" + (refresh ? "true" : "false") + "}}\n";

    /// <summary>app-server 的回答：id → result；回錯誤的那一題是 null。沒等到的題目也算說不出來，其他題照樣看</summary>
    internal sealed class Answers
    {
        readonly Dictionary<int, JsonObject?> results = [];

        /// <summary>一行回答；通知、看不懂的行不管</summary>
        public void Add(string line)
        {
            if (ModelList.Object(line) is not { } o || o["id"] is not JsonValue v || !v.TryGetValue<int>(out var id)
                || (o["result"] is null && o["error"] is null)) return;
            results[id] = o["result"] as JsonObject;
        }

        JsonObject? Result(int id) => results.GetValueOrDefault(id);

        /// <summary>額度查不到：可能沒登入，要再問帳號</summary>
        public bool NeedsAccount => results.ContainsKey(2) && Result(2) is null;

        public bool Answered(int id) => results.ContainsKey(id);

        public bool Complete => results.ContainsKey(2) && results.ContainsKey(3) && results.ContainsKey(4) && (!NeedsAccount || results.ContainsKey(5));

        /// <summary>要登入才能用、又沒有登入。自訂的服務不用登入（requiresOpenaiAuth 是 false）；設定檔壞掉時這一題回的是錯誤，看不出來</summary>
        public bool NeedsLogin => Result(5) is { } account && account["account"] is not JsonObject && IsTrue(account["requiresOpenaiAuth"]);

        /// <summary>回答裡的代號說得出來的原因；model 是使用者在設定裡填的，沒填是空字串</summary>
        public LLMException? Reason(string model, string message)
        {
            if (NeedsLogin) return LLMException.NotLoggedIn("codex");
            // 自訂的服務（model_provider；舊版可以寫在 profile 裡）有自己的額度、模型，ChatGPT 帳號的額度和這份模型清單都跟它無關
            var config = Result(4)?["config"] as JsonObject;
            if (!Answered(4) || ModelList.Text(config?["model_provider"]) is not (null or "" or "openai") || ModelList.Text(config?["profile"]) is not null) return null;
            // 額度查得到：ChatGPT 帳號、連得到伺服器
            if (Result(2) is not { } usage || usage["rateLimits"] is not JsonObject limits) return null;
            if (usage["ordinaryUsageAllowed"]?.GetValueKind() == JsonValueKind.False || UsedUp(limits))
                return LLMException.CliLimited(LLMProvider.Codex, ResetsAt(limits), message);
            var used = model.Length > 0 ? model : ModelList.Text(config?["model"]) ?? "";
            // 清單沒有完整給時不判斷
            if (used.Length == 0 || Result(3) is not { } list || ModelList.Text(list["nextCursor"]) is not null
                || list["data"] is not JsonArray { Count: > 0 } models
                || models.OfType<JsonObject>().Any(m => ModelList.Text(m["model"]) == used || ModelList.Text(m["id"]) == used)) return null;
            return LLMException.ModelUnavailable(LLMProvider.Codex, used, chosen: model.Length > 0, message);
        }

        static bool IsTrue(JsonNode? node) => node?.GetValueKind() == JsonValueKind.True;

        static double Number(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var n) ? n : 0;

        /// <summary>用滿的那幾段（primary、secondary）</summary>
        static List<JsonObject> Full(JsonObject limits) =>
            [.. new[] { limits["primary"], limits["secondary"] }.OfType<JsonObject>().Where(w => Number(w["usedPercent"]) >= 100)];

        static bool UsedUp(JsonObject limits)
        {
            if (ModelList.Text(limits["rateLimitReachedType"]) is not null || IsTrue(limits["spendControlReached"])) return true;
            // 加購的點數還有時，額度滿了照樣能用
            var credits = limits["credits"] as JsonObject;
            return Full(limits).Count > 0 && !IsTrue(credits?["hasCredits"]) && !IsTrue(credits?["unlimited"]);
        }

        /// <summary>用滿的那一段幾點恢復；兩段都滿時取晚的</summary>
        static DateTimeOffset? ResetsAt(JsonObject limits) => LLMException.UnixTime(Full(limits).Select(w => Number(w["resetsAt"])).DefaultIfEmpty().Max());
    }

    /// <summary>問這次失敗的原因；代號說不出來、app-server 跑不起來（舊版）是 null</summary>
    public static async Task<LLMException?> Reason(ProcessRunner runner, ToolCommand tool, string model, string message, CancellationToken cancel) =>
        (await Ask(runner, tool, Questions, a => a.Complete, cancel)).Reason(model, message);

    /// <summary>確定是沒登入（要登入才能用）。codex login status 的結束代碼 1 分不出來：設定檔壞掉、用自訂的服務也是 1（CliLoginStatus）</summary>
    public static async Task<bool> NeedsLogin(ProcessRunner runner, ToolCommand tool, CancellationToken cancel) =>
        (await Ask(runner, tool, Account(refresh: false), a => a.Answered(5), cancel)).NeedsLogin;

    /// <summary>送出問題，等到 done 或 15 秒。標準輸入要開著等回答：收到檔案結尾它就結束、不回答</summary>
    static async Task<Answers> Ask(ProcessRunner runner, ToolCommand tool, string questions, Func<Answers, bool> done, CancellationToken cancel)
    {
        var answers = new Answers();
        var askedAccount = false;
        var input = new ProcessInput();
        input.Write(Hello + questions);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try
        {
            await runner.Talk(tool, ["app-server"], input, Path.GetTempPath(), TimeSpan.FromSeconds(15), stop.Token, line =>
            {
                if (done(answers)) return;
                answers.Add(line);
                if (answers.NeedsAccount && !askedAccount)
                {
                    askedAccount = true;
                    input.Write(Account(refresh: true));
                }
                if (!done(answers)) return;
                // 問完了：關掉輸入它就會結束；3 秒還在就結束它
                input.Close();
                stop.CancelAfter(TimeSpan.FromSeconds(3));
            });
        }
        catch (Exception e) when (ModelList.CannotRun(e)) { cancel.ThrowIfCancellationRequested(); }
        return answers;
    }
}
