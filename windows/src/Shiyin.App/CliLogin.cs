using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Platform;

namespace Shiyin.App;

/// <summary>Claude Code、Codex、Antigravity、Grok 的登入狀態與重新登入（同 Mac 的 CLILogin，design-windows §10、§11.54、§11.105）</summary>
public static class CliLogin
{
    static ToolCommand? Tool(LLMProvider provider) =>
        provider.CliName() is { } name ? AppHost.Current.Tools.Find(name) : null;

    /// <summary>DEBUG 的 --set debugCliLogin=NO：當成沒登入、不執行 CLI（M§34.6）</summary>
    static bool DebugLoggedOut => AppHost.Current.Debug && !AppHost.Current.Settings.Flag("debugCliLogin", true);

    static readonly object gate = new();
    static readonly Dictionary<LLMProvider, (bool? LoggedIn, DateTime CheckedAt)> cache = [];

    /// <summary>登入狀態的快取（M§34.1）：null 是還沒查或看不出來（當作準備好）</summary>
    public static bool? Cached(LLMProvider provider)
    {
        if (DebugLoggedOut) return false;
        lock (gate) return cache.TryGetValue(provider, out var v) ? v.LoggedIn : null;
    }

    /// <summary>查登入狀態並記進快取；查到已登入就解除暫停，值變了才通知</summary>
    public static async Task<CliLoginStatus?> Refresh(LLMProvider provider)
    {
        var status = await Check(provider);
        bool changed;
        lock (gate)
        {
            changed = !cache.TryGetValue(provider, out var old) || old.LoggedIn != status?.LoggedIn;
            cache[provider] = (status?.LoggedIn, DateTime.UtcNow);
        }
        var settings = AppHost.Current.Settings;
        if (status?.LoggedIn == true) settings.ClearSummarizerPause();
        if (changed) settings.NotifySummarizerChanged();
        return status;
    }

    /// <summary>目前的整理工具是 CLI 時，距離上次查超過 60 秒才再查（app 啟動、視窗回到前景）</summary>
    public static async Task RefreshIfStale()
    {
        var provider = AppHost.Current.Settings.Provider;
        if (!provider.IsCli()) return;
        lock (gate)
            if (cache.TryGetValue(provider, out var v) && DateTime.UtcNow - v.CheckedAt < TimeSpan.FromSeconds(60)) return;
        await Refresh(provider);
    }

    /// <summary>查登入狀態，不會送出請求、不消耗額度。找不到指令或看不出來時回傳 null</summary>
    public static async Task<CliLoginStatus?> Check(LLMProvider provider) => provider.IsCli() && DebugLoggedOut
        ? new CliLoginStatus(false, "")
        : await CliLoginStatus.Check(provider, AppHost.Current.Tools, AppHost.Current.Processes, AppHost.Current.Http, CancellationToken.None);

    /// <summary>登入 agy 的說明（同 Mac 的 AntigravityCLI.loginIntro）：照畫面登入，完成後輸入 /quit 離開</summary>
    static string AgyLoginIntro => L.T("拾音：正在打開 Antigravity CLI。照畫面在瀏覽器登入，完成後輸入 /quit 離開，再回到拾音按「重試」或「測試整理工具」。");

    /// <summary>開終端機執行登入指令（會開瀏覽器登入頁）</summary>
    public static void Open(AppHost host, LLMProvider provider)
    {
        if (Tool(provider) is not { } tool)
        {
            host.Notifier.Notice(LLMException.NotInstalled(provider.CliName() ?? "claude").Message);
            return;
        }
        // 桌面版附的 codex：打開那個 app 登入（R55.3），不開終端機
        if (tool.DesktopApp is { } app && tool.AppUserModelId is { } appId)
        {
            Shell.OpenPackagedApp(appId);
            host.Notifier.Notice(L.F("拾音：正在打開 %@。在那裡登入之後，回到拾音按「重新檢查」。", app));
            return;
        }
        // agy 沒有登入的子指令：直接開 agy（第一次會問配色、信任資料夾，接著在瀏覽器登入，M§95.3）
        Shell.OpenLoginTerminal(tool, provider switch { LLMProvider.Codex or LLMProvider.Grok => ["login"], LLMProvider.Antigravity => [], _ => ["auth", "login"] });
        host.Notifier.Notice(provider == LLMProvider.Antigravity ? AgyLoginIntro
            : L.F("拾音：正在打開瀏覽器登入 %@。登入完成後，回到拾音按「重試」或「測試整理工具」。", provider.ShortLabel()));
    }
}
