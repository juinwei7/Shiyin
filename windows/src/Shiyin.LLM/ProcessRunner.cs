using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Shiyin.Localization;

namespace Shiyin.LLM;

public sealed record ProcessResult(int ExitCode, string Stdout, string Stderr)
{
    public bool Succeeded => ExitCode == 0;

    /// <summary>錯誤訊息只取 stderr 的結尾，不帶逐字稿內容</summary>
    public string StderrTail(int limit)
    {
        var trimmed = Stderr.Trim();
        return trimmed.Length > limit ? "…" + trimmed[^limit..] : trimmed;
    }
}

/// <summary>
/// 一直開著的標準輸入（同 Mac 的 Subprocess 的 keepsInputOpen、write、closeInput）：一問一答的程式（codex app-server）收到回答再送下一題，
/// 不送了要 <see cref="Close"/>，子程序才讀得到結尾
/// </summary>
public sealed class ProcessInput
{
    readonly Channel<string> texts = Channel.CreateUnbounded<string>();

    internal ChannelReader<string> Texts => texts.Reader;

    /// <summary>哪個執行緒都可以呼叫，照順序寫；子程序已經結束時不做事</summary>
    public void Write(string text) => texts.Writer.TryWrite(text);

    public void Close() => texts.Writer.TryComplete();
}

/// <summary>
/// 執行外部程式（同 Mac 的 Subprocess）：一律用參數陣列，不經過 shell 或 cmd.exe（design-windows §10）。
/// 取消、逾時時結束整棵程序樹。Windows 另外用 <see cref="OnStarted"/> 把程序放進 Job Object，拾音當掉時子程序一起結束
/// </summary>
public sealed class ProcessRunner
{
    /// <summary>程序啟動後呼叫（Windows：放進 Job Object）</summary>
    public Action<Process>? OnStarted { get; set; }

    /// <summary>子程序的環境變數（補上找到 CLI 的資料夾，Mac 是 Paths.subprocessEnvironment）</summary>
    public Func<IDictionary<string, string?>, IDictionary<string, string?>>? Environment { get; set; }

    /// <summary>
    /// 子程序結束後最多再等多久讀完 stdout、stderr（同 Mac 的 drainGrace，M§20.14）：claude、codex 開的孫程序還拿著管線時，
    /// 管線要等孫程序結束才會關，原本會一直等下去，取消、逾時都沒用
    /// </summary>
    internal TimeSpan DrainGrace { get; init; } = TimeSpan.FromSeconds(2);

    /// <param name="onLine">每讀到 stdout 的一行就呼叫（同 Mac Subprocess 的 onLine）；逾時、取消時已經讀到的行照樣送過</param>
    public Task<ProcessResult> Run(ToolCommand command, IReadOnlyList<string> arguments, string? stdin, string? directory,
                                   TimeSpan timeout, CancellationToken cancel, Action<string>? onLine = null)
    {
        if (stdin is null) return Execute(command, arguments, null, directory, timeout, cancel, onLine);
        var input = new ProcessInput();
        input.Write(stdin);
        input.Close();
        return Execute(command, arguments, input, directory, timeout, cancel, onLine);
    }

    /// <summary>同 Run，標準輸入一直開著，直到 <see cref="ProcessInput.Close"/>（一問一答）</summary>
    public Task<ProcessResult> Talk(ToolCommand command, IReadOnlyList<string> arguments, ProcessInput input, string? directory,
                                    TimeSpan timeout, CancellationToken cancel, Action<string> onLine) =>
        Execute(command, arguments, input, directory, timeout, cancel, onLine);

    async Task<ProcessResult> Execute(ToolCommand command, IReadOnlyList<string> arguments, ProcessInput? input, string? directory,
                                      TimeSpan timeout, CancellationToken cancel, Action<string>? onLine)
    {
        var info = new ProcessStartInfo(command.Executable)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input is not null,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        if (input is not null) info.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var a in command.PrefixArguments) info.ArgumentList.Add(a);
        foreach (var a in arguments) info.ArgumentList.Add(a);
        if (directory is not null) info.WorkingDirectory = directory;
        if (Environment is not null)
        {
            var env = Environment(info.Environment);
            foreach (var (k, v) in env) info.Environment[k] = v;
        }
        if (command.Environment is not null) foreach (var (k, v) in command.Environment) info.Environment[k] = v;

        using var process = new Process { StartInfo = info };
        process.Start();
        OnStarted?.Invoke(process);
        // 一啟動就開始算：原本寫完 stdin 才算，子程序不讀 stdin（卡在登入、更新）時管線寫滿就停在那裡，逾時、取消都沒作用
        using var timer = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, timer.Token);
        using var stdout = new Output(process.StandardOutput, onLine);
        using var stderr = new Output(process.StandardError, null);
        // 不等它寫完：子程序結束就好，寫到一半的會自己失敗
        if (input is not null) _ = Task.Run(() => Write(process.StandardInput, input.Texts, linked.Token), CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            // 整棵樹有的關不掉（已經結束、沒有權限）時照樣往下
            try { process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
            await process.WaitForExitAsync(CancellationToken.None);
            await Drain(stdout, stderr);
            if (cancel.IsCancellationRequested) throw;
            throw new TimeoutException(L.F("執行超過 %lld 分鐘，已停止", (long)timeout.TotalMinutes));
        }
        finally { input?.Close(); }
        await Drain(stdout, stderr);
        // onLine 丟的例外照樣往外丟
        if (stdout.Reading.IsFaulted) await stdout.Reading;
        return new ProcessResult(process.ExitCode, stdout.Text, stderr.Text);
    }

    Task Drain(Output stdout, Output stderr) => Task.WhenAny(Task.WhenAll(stdout.Reading, stderr.Reading), Task.Delay(DrainGrace, CancellationToken.None));

    /// <summary>子程序先結束時寫入會失敗，不影響結果（M§20.1）</summary>
    static async Task Write(StreamWriter writer, ChannelReader<string> texts, CancellationToken cancel)
    {
        try
        {
            await foreach (var text in texts.ReadAllAsync(cancel))
            {
                await writer.WriteAsync(text.AsMemory(), cancel);
                await writer.FlushAsync(cancel);
            }
            writer.Close();
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>
    /// 一條管線：讀到多少留多少，管線還沒關也拿得到目前的內容。收掉之後才讀到的不要（孫程序還在寫），也不再叫 onLine；
    /// 讀的那個動作留到管線關掉為止，不影響結果
    /// </summary>
    sealed class Output : IDisposable
    {
        readonly StringBuilder all = new();
        readonly Action<string>? onLine;
        bool closed;

        public Output(StreamReader reader, Action<string>? onLine)
        {
            this.onLine = onLine;
            Reading = Task.Run(() => Read(reader));
        }

        /// <summary>讀到管線關掉為止；只有 onLine 丟例外時才會失敗</summary>
        public Task Reading { get; }

        public string Text { get { lock (all) return all.ToString(); } }

        async Task Read(StreamReader reader)
        {
            try
            {
                if (onLine is not null)
                {
                    while (await reader.ReadLineAsync() is { } line) if (!Add(line + "\n", line)) return;
                    return;
                }
                var buffer = new char[4096];
                int n;
                while ((n = await reader.ReadAsync(buffer)) > 0) if (!Add(new string(buffer, 0, n), null)) return;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        }

        bool Add(string text, string? line)
        {
            lock (all)
            {
                if (closed) return false;
                all.Append(text);
                if (line is not null) onLine!(line);
                return true;
            }
        }

        public void Dispose() { lock (all) closed = true; }
    }
}
