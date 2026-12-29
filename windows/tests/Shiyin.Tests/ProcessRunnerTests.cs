using System.Diagnostics;
using Shiyin.LLM;
using Xunit;

namespace Shiyin.Tests;

/// <summary>執行 claude、codex 的收尾（M§20.14，同 Mac 的 SubprocessTests）：用 sh 腳本假裝，只在有 /bin/sh 的機器跑</summary>
public sealed class ProcessRunnerTests
{
    static readonly TimeSpan Long = TimeSpan.FromMinutes(5);

    static async Task<(ProcessResult Result, TimeSpan Took)> Run(string script, string? stdin = null, TimeSpan? timeout = null,
                                                                  CancellationToken cancel = default, Action<string>? onLine = null)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("假的 CLI 是 sh 腳本，只在有 /bin/sh 的機器跑");
        var clock = Stopwatch.StartNew();
        var runner = new ProcessRunner { DrainGrace = TimeSpan.FromMilliseconds(400) };
        var result = await runner.Run(new ToolCommand("/bin/sh", []), ["-c", script], stdin, null, timeout ?? Long, cancel, onLine);
        return (result, clock.Elapsed);
    }

    [Fact]
    public async Task OutputInputAndExitCode()
    {
        var text = string.Concat(Enumerable.Repeat("會議紀錄\n", 40_000));
        var (result, _) = await Run("cat; echo 錯誤 >&2; exit 3", text);
        Assert.Equal((3, text, "錯誤\n"), (result.ExitCode, result.Stdout, result.Stderr));
        var lines = new List<string>();
        (result, _) = await Run("printf 'a\\nb\\nc'", onLine: lines.Add);
        Assert.Equal(["a", "b", "c"], lines);
        Assert.Equal("a\nb\nc\n", result.Stdout);
        // 子程序沒讀 stdin 就結束：不影響結果
        (result, _) = await Run("echo ok", text);
        Assert.Equal((0, "ok\n"), (result.ExitCode, result.Stdout));
    }

    /// <summary>輸入開著：收到回答再寫下一句，關掉輸入子程序才結束（一問一答，M§149.2）</summary>
    [Fact]
    public async Task TalkKeepsTheInputOpen()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("假的 CLI 是 sh 腳本，只在有 /bin/sh 的機器跑");
        var input = new ProcessInput();
        input.Write("1\n");
        var result = await new ProcessRunner().Talk(new ToolCommand("/bin/sh", []), ["-c", "while read -r line; do echo \"got $line\"; done; echo bye"],
            input, null, TimeSpan.FromSeconds(20), CancellationToken.None, line =>
            {
                if (line == "got 1") input.Write("2\n");
                if (line == "got 2") input.Close();
            });
        Assert.Equal((0, "got 1\ngot 2\nbye\n"), (result.ExitCode, result.Stdout));
        // 結束之後再寫：什麼都不做、不會丟例外
        input.Write("3\n");
        input.Close();
    }

    /// <summary>子程序結束了、它開的孫程序還拿著管線：等一下就用已經讀到的回去，不是等孫程序</summary>
    [Fact]
    public async Task GrandchildHoldingThePipes()
    {
        var (result, took) = await Run("echo done; echo warn >&2; sleep 20 &");
        Assert.Equal((0, "done\n", "warn\n"), (result.ExitCode, result.Stdout, result.Stderr));
        Assert.True(took < TimeSpan.FromSeconds(10), $"{took}");
        var lines = new List<string>();
        (result, took) = await Run("echo done; sleep 20 &", onLine: lines.Add);
        Assert.Equal(["done"], lines);
        Assert.True(took < TimeSpan.FromSeconds(10), $"{took}");
    }

    /// <summary>不讀 stdin 的子程序（卡在登入、更新）：管線寫滿了，逾時、取消照樣有用</summary>
    [Fact]
    public async Task ChildThatNeverReadsInput()
    {
        var big = new string('x', 4 << 20);
        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => Run("sleep 20", big, TimeSpan.FromMilliseconds(300)));
        using var cancel = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run("sleep 20", big, cancel: cancel.Token));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"{clock.Elapsed}");
    }

    /// <summary>逾時前已經讀到的行照樣送過</summary>
    [Fact]
    public async Task LinesBeforeTheTimeoutAreDelivered()
    {
        var lines = new List<string>();
        await Assert.ThrowsAsync<TimeoutException>(() => Run("echo first; sleep 20", timeout: TimeSpan.FromMilliseconds(700), onLine: lines.Add));
        Assert.Equal(["first"], lines);
    }
}
