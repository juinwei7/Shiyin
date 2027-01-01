using Shiyin.Localization;

namespace Shiyin.LLM;

/// <summary>CLI（claude、codex、agy、grok）跑完沒有給結果（R180、M§149.1，同 Mac 的 CLIAttemptFailure）。
/// 原因只照固定的代號認；工具自己的訊息只附給使用者看，不拿來判斷</summary>
sealed class CliAttemptException(FailureCause cause) : Exception
{
    /// <summary>輸出裡的代號說得出來的原因：沒登入、額度用完、模型不能用</summary>
    public LLMException? Reason { get; init; }
    /// <summary>有代號，但可能只是暫時的（grok 2.x 的 401，M§154.4）：先再試一次，又是它才這麼說</summary>
    public LLMException? Unsure { get; init; }
    /// <summary>工具給了代號，只是不是上面那幾種（伺服器忙、請求太長…）：不用再問登入了沒有</summary>
    public bool Coded { get; init; }
    /// <summary>工具自己的訊息；沒有是空字串</summary>
    public string ToolMessage { get; init; } = "";
    /// <summary>結束代碼（統計、回報問題用，M§61.1）</summary>
    public FailureCause Cause { get; } = cause;
    /// <summary>有沒有印出看得懂的 JSON。一行都沒有：可能是舊版不認得參數</summary>
    public bool Answered { get; init; } = true;
    /// <summary>說明最後的附註（桌面版附的 codex，R55.4）</summary>
    public string? Note { get; init; }
}

/// <summary>CLI 的整理工具共用（同 Mac 的 CLIRun）：失敗時照代號說原因，代號說不出來就自動再試一次（R180.2）</summary>
static class CliRun
{
    /// <summary>再試之前等多久：使用者在等的（提問、測試整理工具）、背景的。測試改成 0</summary>
    public static (TimeSpan Waiting, TimeSpan Background) RetryDelays { get; set; } = (TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(15));

    /// <summary>attempt 沒有結果時丟 <see cref="CliAttemptException"/>；它的參數（bare）是第一次什麼都沒回，再試時少帶一點（舊版不認得參數）。
    /// ask 是輸出裡沒有原因時再問工具（登入、額度、模型），不花額度。逾時、執行不起來照原本的錯誤丟，不再試</summary>
    public static async Task<string> Retrying(LLMProvider provider, Func<CliAttemptException, Task<LLMException?>> ask,
                                              Func<bool, Task<string>> attempt, CancellationToken cancel)
    {
        CliAttemptException first, second;
        try { return await attempt(false); }
        catch (CliAttemptException e) { first = e; }
        // 問來的「模型不在清單裡」只是旁證，不是這次失敗的代號：先照樣再試一次，又失敗才這麼說。
        // 只是伺服器忙的話，不會被當成設定問題、暫停整理
        if (await Explain(first, ask, cancel) is { } known && first.Unsure is null
            && (known.Kind != LLMErrorKind.NotConfigured || first.Reason is not null)) throw known;
        var wait = LLMUse.Current?.UserWaiting == true ? RetryDelays.Waiting : RetryDelays.Background;
        ApiRequest.LogInfo?.Invoke($"{provider.Code()} gave no result ({first.Cause.Key()}), retry in {wait.TotalSeconds:0}s");
        await Task.Delay(wait, cancel);
        try { return await attempt(!first.Answered); }
        catch (CliAttemptException e) { second = e; }
        throw await Explain(second, ask, cancel) ?? LLMException.CliGaveUp(provider, second);
    }

    static async Task<LLMException?> Explain(CliAttemptException failure, Func<CliAttemptException, Task<LLMException?>> ask, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if ((failure.Reason ?? failure.Unsure) is { } reason) return reason;
        if (NetworkStatus.IsOffline) return LLMException.Unreachable(L.T("目前沒有網路，請連上網路後再試"));
        var answer = await ask(failure);
        cancel.ThrowIfCancellationRequested();
        return answer;
    }
}
