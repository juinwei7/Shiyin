using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.Localization;

namespace Shiyin.LLM;

/// <summary>CLI 登入了沒有（同 Mac 的 CLILogin.status，M§149.2）：只看結束代碼、JSON 的欄位，印出來的字（Detail）只拿來顯示。
/// 不會送出請求、不消耗額度</summary>
public sealed record CliLoginStatus(bool LoggedIn, string Detail)
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);
    /// <summary>agy 說沒登入時確認是不是只是連不到（兩種的結束代碼一樣，M§95.3）：Google 的登入伺服器，任何回應都算連得到</summary>
    static readonly Uri AgySignInServer = new("https://oauth2.googleapis.com/");

    /// <summary>找不到指令、執行不起來、看不出來時是 null。取消時丟 OperationCanceledException</summary>
    public static async Task<CliLoginStatus?> Check(LLMProvider provider, IToolLocator tools, ProcessRunner runner, HttpClient http, CancellationToken cancel)
    {
        if (provider.CliName() is not { } name || tools.Find(name) is not { } tool) return null;
        Task<ProcessResult> Run(params string[] arguments) => runner.Run(tool, arguments, null, Path.GetTempPath(), Limit, cancel);
        try
        {
            switch (provider)
            {
                case LLMProvider.Claude:
                    if (JsonNode.Parse((await Run("auth", "status", "--json")).Stdout) is not JsonObject status
                        || status["loggedIn"]?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) return null;
                    var detail = ModelList.Text(status["email"]) ?? ModelList.Text(status["authMethod"]) ?? "";
                    if (ModelList.Text(status["subscriptionType"]) is { Length: > 0 } plan) detail += L.F("（%@ 方案）", char.ToUpperInvariant(plan[0]) + plan[1..]);
                    return new(status["loggedIn"]!.GetValue<bool>(), detail);
                case LLMProvider.Codex:
                    // 結束代碼 0 已登入。1 可能是沒登入，也可能是設定檔壞掉、用自訂的服務（不用登入）：再問 app-server 才分得出來（M§149.2）
                    var codex = await Run("login", "status");
                    if (!codex.Succeeded) return await CodexStatus.NeedsLogin(runner, tool, cancel) ? new(false, "") : null;
                    // 印出來的那一行（stdout 或 stderr）只拿來顯示
                    return new(true, (codex.Stdout + "\n" + codex.Stderr).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "");
                case LLMProvider.Grok:
                    return await GrokStatus.LoggedIn(runner, tool, http, cancel) is { } signedIn ? new(signedIn, "") : null;
                default:
                    // agy login --status 的結束代碼：0 已登入；1 沒登入，連不到時也是 1（M§95.3）
                    var agy = await Run("login", "--status");
                    // 舊版沒有這個指令：看 agy models，0、1 的分法一樣
                    if (agy.ExitCode > 1) agy = await Run("models");
                    if (agy.Succeeded) return new(true, "");
                    if (agy.ExitCode != 1) return null;
                    var (_, unreachable) = await NetworkStatus.Visit(http, HttpMethod.Head, AgySignInServer, TimeSpan.FromSeconds(8), cancel);
                    return unreachable ? null : new(false, "");
            }
        }
        catch (Exception e) when (e is JsonException or IOException or TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }
}
