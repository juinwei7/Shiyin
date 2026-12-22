using System.Buffers.Binary;
using Shiyin.IO;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Services.Capture;
using Shiyin.Speech;
using Xunit;

namespace Shiyin.Tests;

/// <summary>錄音的測試不跟其他測試同時跑：看時間的測試在忙的 CI 機器上會被拖慢（2026-10-22 CI 的 macOS 失敗過）</summary>
[CollectionDefinition(nameof(RecorderTests), DisableParallelization = true)]
public sealed class RecorderCollection;

/// <summary>錄音（M§5、§20.2、§26；design-windows §6）：用模擬錄音（同 Mac 的 record-sim）在 Mac 上測</summary>
[Collection(nameof(RecorderTests))]
public sealed class RecorderTests : IDisposable
{
    readonly TempHome home = new();
    readonly ShiyinPaths paths;

    public RecorderTests()
    {
        paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
    }

    public void Dispose() => home.Dispose();

    /// <summary>每 blockSeconds 秒交替大聲、小聲（語言偵測要比背景大聲的片段）</summary>
    string Wav(double seconds, double blockSeconds = 0, float loud = 0.2f, float quiet = 0.2f)
    {
        var path = Path.Combine(home.Path, Guid.NewGuid() + ".wav");
        var count = (int)(seconds * 16000);
        var data = new float[count];
        for (var i = 0; i < count; i++)
        {
            var block = blockSeconds > 0 ? (int)(i / (blockSeconds * 16000)) : 0;
            data[i] = (block % 2 == 0 ? loud : quiet) * MathF.Sin(i * 0.07f);
        }
        using var writer = new WavWriter(path, 1);
        writer.Write([data], count);
        return path;
    }

    sealed class FakeLive : ILiveTranscriber
    {
        public event Action<string>? Volatile;
        public event Action<double, double, string>? Final;
        public double Offset { get; set; }
        long fed;
        public bool Finished { get; private set; }

        /// <summary>每次收音故意拖幾毫秒：把「寫檔執行緒正在交音訊給逐字稿」的時間拉長（測停止時的死結）</summary>
        public int FeedDelay { get; init; }

        public void Feed(ReadOnlySpan<float> samples)
        {
            if (FeedDelay > 0) Thread.Sleep(FeedDelay);
            var before = fed / 16000;
            fed += samples.Length;
            Volatile?.Invoke("說話中");
            // 每 1 秒定稿一句
            if (fed / 16000 > before) Final?.Invoke(Offset + before, Offset + before + 1, $"第 {before + 1} 句");
        }

        /// <summary>Finish 時才定稿的最後一句（真的辨識停止時會把手上那段講完）</summary>
        public string? Tail { get; init; }

        public event Action<Exception>? Ended;
        /// <summary>當成辨識自己出錯</summary>
        public void Fail() => Ended?.Invoke(new InvalidOperationException());

        public void Finish()
        {
            Finished = true;
            if (Tail is not null) Final?.Invoke(Offset + fed / 16000.0, Offset + fed / 16000.0, Tail);
        }
        public void Dispose() { }
    }

    sealed class FailingSource(bool denied) : IAudioSource
    {
        public Action<float[]>? OnSamples { get; set; }
        public Action? OnInterruption { get; set; }
        public void Start() => throw new CaptureException("沒有權限", denied);
        public void Stop() { }
    }

    /// <summary>一開始先暫停麥克風（R116.8、M§90.3）：兩個音源的錄音一開始就暫停、時段從 0 秒開始標；只錄麥克風時不暫停</summary>
    [Fact]
    public async Task MicPausedAtStartSetting()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string>
            { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO", ["micPausedAtStart"] = "YES" });
        var recorder = Make(settings);
        Recorder.Result? result = null;
        recorder.Finished += r => result = r;
        recorder.StartSimulated(1, Wav(4), 2, both: true, MeetingLanguage.Zh, new WavDecoder());
        Assert.True(recorder.MicPaused);
        var open = Assert.Single(recorder.MicPauses);
        Assert.Equal(0, open.Start);
        await Eventually(() => recorder.Elapsed >= 2);
        recorder.SetMicPaused(false);
        await Eventually(() => recorder.Elapsed >= 3.9);
        recorder.Stop();
        var (_, _, data) = Read(result!.File!);
        // 一開始（離繼續的時間點遠一點）麥克風全是 0、電腦聲音照常
        Assert.All(data[0][..16000], s => Assert.Equal(0f, s));
        Assert.Contains(data[1][..16000], s => s != 0);
        Assert.Equal(0, result.MicPauses![0].Start);

        var micOnly = Make(settings);
        micOnly.StartSimulated(2, Wav(2), 4, both: false, MeetingLanguage.Zh, new WavDecoder());
        Assert.False(micOnly.MicPaused);
        Assert.Empty(micOnly.MicPauses);
        micOnly.Stop();
    }

    /// <summary>音源一啟動就送聲音（開始錄音還沒做完）：麥克風那一聲道照樣是 0；電腦聲音沒能啟動時不暫停，麥克風照常錄（R116.8）</summary>
    [Fact]
    public async Task MicPausedAtStartCoversFirstSamples()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string>
            { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO", ["micPausedAtStart"] = "YES" });
        var both = MakeBoth(settings, new EagerSource(), new EagerSource());
        Recorder.Result? result = null;
        both.Finished += r => result = r;
        both.Start(11, MeetingLanguage.Zh, "both");
        Assert.True(both.MicPaused);
        both.Stop();
        var (_, frames, data) = Read(result!.File!);
        Assert.Equal(1600, frames);
        Assert.All(data[0], s => Assert.Equal(0f, s));
        Assert.All(data[1], s => Assert.Equal(0.2f, s, 0.001f));

        var mic = new ToneSource { Loud = true };
        var noSystem = MakeBoth(settings, mic, new FailingSource(denied: false));
        noSystem.Finished += r => result = r;
        noSystem.Start(12, MeetingLanguage.Zh, "both");
        Assert.False(noSystem.MicPaused);
        await Eventually(() => noSystem.Elapsed >= 0.5);
        noSystem.Stop();
        Assert.Contains(Read(result!.File!).Data[0], s => s != 0);
    }

    /// <summary>Start 裡就同步送一塊聲音（0.2）：音源開始後、錄音器還沒做完開始的那段</summary>
    sealed class EagerSource : IAudioSource
    {
        public Action<float[]>? OnSamples { get; set; }
        public Action? OnInterruption { get; set; }
        public void Start() => OnSamples?.Invoke(Enumerable.Repeat(0.2f, 1600).ToArray());
        public void Stop() { }
    }

    Recorder MakeBoth(AppSettings settings, IAudioSource mic, IAudioSource system) =>
        new(settings, paths, NoPower.Instance, new Recorder.Hooks((_, _) => [(0, mic), (1, system)], _ => new FakeLive(), null, _ => 50_000_000_000));

    Recorder Make(AppSettings settings, List<FakeLive>? lives = null, Func<float[], Dictionary<MeetingLanguage, double>>? detect = null,
                  long? available = 50_000_000_000, IAudioSource? source = null, int feedDelay = 0) =>
        new(settings, paths, NoPower.Instance, new Recorder.Hooks(
            (_, _) => source is null ? [] : [(0, source)],
            _ =>
            {
                var live = new FakeLive { FeedDelay = feedDelay };
                lock (lives ?? []) lives?.Add(live);
                return live;
            },
            detect, _ => available));

    static (int Channels, long Frames, float[][] Data) Read(string path)
    {
        using var reader = new WavReader(path);
        var frames = reader.Frames;
        return (reader.Channels, frames, reader.Read((int)frames));
    }

    [Fact]
    public async Task SimulatedRecordingWritesBothChannelsAndLiveTranscript()
    {
        var lives = new List<FakeLive>();
        var recorder = Make(AppSettings.InMemory(new Dictionary<string, string> { ["autoDetectLanguage"] = "NO" }), lives);
        var finals = new List<string>();
        Recorder.Result? result = null;
        var liveDone = new TaskCompletionSource<double>();
        recorder.LiveFinal += (_, _, _, text) => { lock (finals) finals.Add(text); };
        recorder.Finished += r => result = r;
        recorder.LiveFinished += (_, d) => liveDone.TrySetResult(d);
        // 12 秒的錄音（8 倍速約 1.5 秒）：即時逐字稿是在背景建好才開始收音，機器忙的時候會晚一點接上，
        // 錄音太短的話收到的不夠 3 秒、等不到 3 句（4 秒的錄音在 CI 的 macOS 上失敗過）
        recorder.StartSimulated(7, Wav(12), 8, both: true, MeetingLanguage.Zh, new WavDecoder());
        Assert.True(recorder.IsRecording);
        Assert.Equal("both", recorder.Source);
        await Eventually(() => recorder.Elapsed >= 11.95);
        await Eventually(() => recorder.LiveLines.Count >= 3);
        recorder.Stop();
        Assert.False(recorder.IsRecording);
        Assert.NotNull(result);
        Assert.Equal(7, result!.MeetingId);
        Assert.StartsWith(Path.Combine(paths.Recording, "7-"), result.File);
        Assert.Equal(12, result.Duration, 1);
        var (channels, frames, data) = Read(result.File!);
        Assert.Equal(2, channels);
        Assert.Equal(192000, frames);
        Assert.Equal(data[0], data[1]);
        Assert.Equal(12, await liveDone.Task.WaitAsync(TimeSpan.FromSeconds(5)), 1);
        Assert.True(lives.Single().Finished);
        Assert.Contains("第 1 句", finals);
    }

    /// <summary>停止錄音時才定稿的最後一句：照樣存進那一場（原本丟掉），在通知「即時逐字稿好了」之前；不混進錄音中的句子</summary>
    [Fact]
    public async Task LastSentenceFinishedAfterStopIsKept()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["autoDetectLanguage"] = "NO" });
        var recorder = new Recorder(settings, paths, NoPower.Instance, new Recorder.Hooks((_, _) => [], _ => new FakeLive { Tail = "最後一句" }, null, _ => 50_000_000_000));
        var finals = new List<(long Id, string Text)>();
        var done = new TaskCompletionSource<int>();
        recorder.LiveFinal += (id, _, _, text) => { lock (finals) finals.Add((id, text)); };
        recorder.LiveFinished += (_, _) => { lock (finals) done.TrySetResult(finals.Count); };
        recorder.StartSimulated(9, Wav(12), 8, both: false, MeetingLanguage.Zh, new WavDecoder());
        await Eventually(() => recorder.LiveLines.Count >= 1);
        recorder.Stop();
        var count = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((9, "最後一句"), finals[^1]);
        Assert.Equal(finals.Count, count);
        Assert.DoesNotContain(recorder.LiveLines, l => l.Text == "最後一句");
    }

    /// <summary>即時逐字稿中途自己中斷（M§35.1）：接著重新開始、時間接得上，一場最多 3 次；之後說明中斷了，改看聲音判斷有沒有人說話，錄音照常</summary>
    [Fact]
    public async Task LiveTranscriptRestartsWhenTheRecognizerFails()
    {
        var lives = new List<FakeLive>();
        FakeLive Last() { lock (lives) return lives[^1]; }
        int Count() { lock (lives) return lives.Count; }
        var recorder = Make(AppSettings.InMemory(new Dictionary<string, string> { ["autoDetectLanguage"] = "NO" }), lives);
        recorder.StartSimulated(10, Wav(60), 4, both: false, MeetingLanguage.Zh, new WavDecoder());
        await Eventually(() => recorder.LiveActive && recorder.LiveLines.Count >= 1);
        var before = recorder.LiveLines.Count;
        for (var i = 1; i <= Recorder.LiveRestartLimit; i++)
        {
            Last().Fail();
            await Eventually(() => Count() == i + 1 && recorder.LiveActive);
            Assert.True(Last().Offset > 0);
        }
        // 重新開始之後照樣有新的字，之前的還在
        await Eventually(() => recorder.LiveLines.Count > before);
        // 舊的再來事件：不理它
        lock (lives) lives[0].Fail();
        Assert.True(recorder.LiveActive);
        Last().Fail();
        Assert.False(recorder.LiveActive);
        Assert.StartsWith("即時逐字稿中斷了", recorder.LiveStatus);
        Assert.Equal(Recorder.LiveRestartLimit + 1, Count());
        Assert.True(recorder.IsRecording);
        recorder.Stop();
        Assert.Equal("", recorder.LiveStatus);
    }

    /// <summary>
    /// 錄音中提問（M§129.2，同 Mac 的 testVolatileNotSent）：送出時讀錄音的即時逐字稿，只有已定稿的句子，還在變的那一句（VolatileText）不送；
    /// 有沒有句子（HasLiveLines）第一句定稿時才變
    /// </summary>
    [Fact]
    public async Task LiveAskSendsOnlyFinishedLines()
    {
        var recorder = Make(AppSettings.InMemory(new Dictionary<string, string> { ["autoDetectLanguage"] = "NO" }), []);
        Assert.False(recorder.HasLiveLines);
        recorder.StartSimulated(8, Wav(12), 8, both: false, MeetingLanguage.Zh, new WavDecoder());
        await Eventually(() => recorder.LiveLines.Count >= 2 && recorder.VolatileText.Length > 0);
        Assert.True(recorder.HasLiveLines);
        var live = recorder.LiveLines;
        var volatileText = recorder.VolatileText;
        recorder.Stop();
        var lines = AskService.LiveTranscript(live);
        Assert.Equal(live.Count, lines.Count);
        Assert.Equal("[00:00] 第 1 句", lines[0]);
        // 之後每一句都是「[時間] 第 n 句」：CI 忙的時候切句的時間會差一點（2026-12-06 第二句變成 [00:02] 第 3 句），不比對確切的秒數和句號
        Assert.All(lines, l => Assert.Matches(@"^\[\d\d:\d\d\] 第 \d+ 句$", l));
        Assert.Equal("說話中", volatileText);
        var prompt = Shiyin.Notes.AskPrompt.LivePrompt(new Meeting { MeetingDate = "2026-12-05" }, lines, [], [], "剛剛說了什麼？", "2026-12-05");
        Assert.Contains("[00:00] 第 1 句", prompt);
        Assert.DoesNotContain(volatileText, prompt);
    }

    [Fact]
    public async Task StopWhileLiveTranscriptIsFedDoesNotDeadlock()
    {
        // 即時逐字稿還在收音的時候按停止：寫檔執行緒正把音訊交給逐字稿（事件要拿 Recorder 的鎖），Stop 不能拿著同一把鎖等它收尾。
        // 以前會互等到永遠（win-v5.5.2 的 CI 在 x64 卡了兩次，整個測試程序沒有輸出）。
        // 逐字稿每次收音拖 95 毫秒（寫檔的週期是 100 毫秒），停止時幾乎一定正好在交音訊；整段放在背景跑、給 60 秒，
        // 再壞掉時是這個測試失敗，不是整個測試程序卡住
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["autoDetectLanguage"] = "NO" });
        await Task.Run(async () =>
        {
            for (var round = 0; round < 5; round++)
            {
                var recorder = Make(settings, [], feedDelay: 95);
                recorder.StartSimulated(100 + round, Wav(30), 20, both: true, MeetingLanguage.Zh, new WavDecoder());
                await Eventually(() => recorder.LiveLines.Count >= 1);
                await Task.Delay(round * 23 % 100);   // 每一輪停在寫檔週期裡不同的地方
                recorder.Stop();
                Assert.False(recorder.IsRecording);
            }
        }).WaitAsync(TimeSpan.FromSeconds(60));
    }

    /// <summary>
    /// 停的時候等收音的執行緒結束的音源（真的 WASAPI 音源也是這樣）。那條執行緒結束前還會回報「裝置變了」（InterruptsOnStop 次，
    /// 回報要拿 Recorder 的鎖）；SlowRestart：重新開始要這麼久（藍牙裝置）
    /// </summary>
    sealed class JoiningSource : IAudioSource
    {
        public Action<float[]>? OnSamples { get; set; }
        public Action? OnInterruption { get; set; }
        public int InterruptsOnStop;
        public TimeSpan SlowRestart;
        public int Starts => Volatile.Read(ref starts);
        public bool Running => thread is { IsAlive: true };
        int starts;
        CancellationTokenSource? cancel;
        volatile Thread? thread;

        public void Start()
        {
            if (Interlocked.Increment(ref starts) > 1 && SlowRestart > TimeSpan.Zero) Thread.Sleep(SlowRestart);
            var cts = cancel = new CancellationTokenSource();
            var capture = new Thread(() =>
            {
                while (!cts.Token.WaitHandle.WaitOne(20)) OnSamples?.Invoke(new float[320]);
                if (Interlocked.Decrement(ref InterruptsOnStop) >= 0) OnInterruption?.Invoke();
            }) { IsBackground = true };
            thread = capture;
            capture.Start();
        }

        public void Stop()
        {
            cancel?.Cancel();
            thread?.Join();
            thread = null;
        }
    }

    [Fact]
    public async Task RestartWhileTheSourceThreadReportsBackDoesNotDeadlock()
    {
        // 重新連接要等音源收音的執行緒結束，那條執行緒這時正好回報「裝置變了」（要拿 Recorder 的鎖）：重新連接不能拿著同一把鎖等它，
        // 不然互等到永遠（design-windows §6：鎖裡不等別的執行緒）。整段放在背景跑、給 60 秒：再壞掉時是這個測試失敗，不是整個測試程序卡住
        await Task.Run(async () =>
        {
            var source = new JoiningSource { InterruptsOnStop = 2 };
            var recorder = Make(Quiet(), source: source);
            recorder.Start(11, MeetingLanguage.Zh, "mic");
            await Eventually(() => recorder.Elapsed > 0.2);
            // 換麥克風：在呼叫的執行緒上重新連接，回來時已經接上
            recorder.SwitchMicrophone("");
            Assert.Equal(2, source.Starts);
            // 收音的執行緒回報的「裝置變了」排的兩次重新連接也做得完
            await Eventually(() => source.Starts >= 4, 10);
            var before = recorder.Elapsed;
            await Eventually(() => recorder.Elapsed > before + 0.2);
            recorder.Stop();
            Assert.False(recorder.IsRecording);
            Assert.False(source.Running);
        }).WaitAsync(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task SlowRestartDoesNotHoldTheRecorderLockAndStopWaitsForIt()
    {
        // 重新開始很慢的音源（藍牙）：重新連接的那 1.5 秒裡讀狀態不用等（畫面不會凍住）；這時候按停止，等重新連接做完才停音源，
        // 停止回來之後音源沒有在收音，之後也不會又被開起來
        await Task.Run(async () =>
        {
            var source = new JoiningSource { SlowRestart = TimeSpan.FromSeconds(1.5) };
            var recorder = Make(Quiet(), source: source);
            recorder.Start(12, MeetingLanguage.Zh, "mic");
            await Eventually(() => recorder.Elapsed > 0.2);
            recorder.SimulateInterruption(0, 1);
            // 0.3 秒後開始重新連接：音源停了、還沒開起來
            await Eventually(() => source.Starts == 2 && !source.Running, 5);
            var reading = System.Diagnostics.Stopwatch.StartNew();
            _ = recorder.LiveLines;
            _ = recorder.StopAt;
            Assert.True(reading.ElapsedMilliseconds < 500, $"讀狀態等了 {reading.ElapsedMilliseconds} 毫秒");
            recorder.Stop();
            Assert.False(recorder.IsRecording);
            Assert.False(source.Running);
            await Task.Delay(500);
            Assert.False(source.Running);
            Assert.Equal(2, source.Starts);
        }).WaitAsync(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task PauseDropsAudio()
    {
        var recorder = Make(AppSettings.InMemory(new Dictionary<string, string> { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO" }));
        Recorder.Result? result = null;
        recorder.Finished += r => result = r;
        recorder.StartSimulated(1, Wav(6), 4, both: false, MeetingLanguage.Zh, new WavDecoder());
        // 只錄麥克風時不能單獨暫停麥克風（R116.1，用「暫停」）
        Assert.False(recorder.CanPauseMic);
        recorder.SetMicPaused(true);
        Assert.False(recorder.MicPaused);
        await Eventually(() => recorder.Elapsed >= 1);
        recorder.Pause();
        Assert.True(recorder.IsPaused);
        var paused = recorder.Elapsed;
        await Task.Delay(500);       // 4 倍速：約 2 秒的音訊丟掉
        // 暫停前收進來、還在排隊寫入的幾段（每段 0.1 秒）會晚一點才算進去：慢的機器（CI 的 ARM）會到 0.2 秒；
        // 沒有丟掉的話會多出約 2 秒，0.5 秒以內就分得出來
        Assert.InRange(recorder.Elapsed, paused, paused + 0.5);
        recorder.Resume();
        await Task.Delay(1500);
        recorder.Stop();
        Assert.InRange(result!.Duration, 2.5, 4.5);
        Assert.Equal((long)Math.Round(result.Duration * 16000), Read(result.File!).Frames);
    }

    [Fact]
    public async Task MicPauseWritesSilenceOnMicChannelOnly()
    {
        var recorder = Make(AppSettings.InMemory(new Dictionary<string, string> { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO" }));
        Recorder.Result? result = null;
        recorder.Finished += r => result = r;
        // 兩聲道是同一個音檔（同 Mac 的 record-sim）：沒暫停的地方兩邊一樣
        // 2 倍速、檢查的區段離切換的時間點至少 1 秒（實際 0.5 秒）：Elapsed 是計時器更新的，機器忙的時候會比實際送到哪裡晚，
        // 靜音是照樣本送到的時間算的。4 倍速、只留 0.5 秒時，在慢的 CI（macOS）上暫停前就多送了一塊進去
        recorder.StartSimulated(1, Wav(8), 2, both: true, MeetingLanguage.Zh, new WavDecoder());
        Assert.True(recorder.CanPauseMic);
        await Eventually(() => recorder.Elapsed >= 2);
        recorder.SetMicPaused(true);
        Assert.True(recorder.MicPaused);
        // 暫停的時段（R116.7）：還沒繼續時沒有結束時間
        var open = Assert.Single(recorder.MicPauses);
        Assert.InRange(open.Start, 2, 2.5);
        Assert.Null(open.End);
        await Eventually(() => recorder.Elapsed >= 5.5);
        recorder.SetMicPaused(false);
        var closed = Assert.Single(recorder.MicPauses);
        Assert.InRange(closed.End!.Value, 5.5, 6);
        // 第二次暫停到停止都沒繼續：結束時間是錄音長度
        await Eventually(() => recorder.Elapsed >= 7.4);
        recorder.SetMicPaused(true);
        await Eventually(() => recorder.Elapsed >= 7.95);
        recorder.Stop();
        Assert.Equal(2, result!.MicPauses!.Count);
        Assert.Equal(closed, result.MicPauses[0]);
        Assert.Equal(result.Duration, result.MicPauses[1].End);
        var (_, frames, data) = Read(result!.File!);
        // 長度不變：暫停麥克風時那一聲道寫 0，不是丟掉（R116.1）
        Assert.Equal(8 * 16000, frames);
        // 暫停的那段（3.5～4.5 秒，離切換的時間點遠一點）麥克風全是 0、電腦聲音照常
        Assert.All(data[0][(7 * 8000)..(9 * 8000)], s => Assert.Equal(0f, s));
        Assert.Contains(data[1][(7 * 8000)..(9 * 8000)], s => s != 0);
        Assert.Equal(data[1][..16000], data[0][..16000]);
        Assert.Equal(data[1][(13 * 8000)..(14 * 8000)], data[0][(13 * 8000)..(14 * 8000)]);
    }

    [Fact]
    public async Task DetectsLanguageAndSwitchesLiveTranscript()
    {
        var lives = new List<FakeLive>();
        float[]? detected = null;
        var recorder = Make(AppSettings.InMemory(), lives, samples =>
        {
            detected = samples;
            return new() { [MeetingLanguage.Zh] = 0.1, [MeetingLanguage.En] = 0.85, [MeetingLanguage.Ja] = 0.05 };
        });
        var changes = new List<MeetingLanguage>();
        recorder.LanguageChanged += (_, l, _) => { lock (changes) changes.Add(l); };
        recorder.StartSimulated(3, Wav(30, blockSeconds: 1, loud: 0.2f, quiet: 0.002f), 20, both: false, MeetingLanguage.Zh, new WavDecoder());
        await Eventually(() => recorder.LanguageSwitch is not null);
        Assert.Equal((MeetingLanguage.Zh, MeetingLanguage.En), recorder.LanguageSwitch);
        Assert.Equal(MeetingLanguage.En, recorder.Language);
        Assert.Equal([MeetingLanguage.En], changes);
        // 湊滿 10 秒有聲音的片段才交出去；20 倍速時寫檔一次送 2 秒，會多一點。機器忙的時候一次送得更多（CI 偶發 12 秒多），
        // 上限只擋明顯不對的
        Assert.InRange(detected!.Length / 16000.0, 9.9, 20);
        // 新的即時辨識從錄到的秒數接著算
        await Eventually(() => lives.Count == 2 && lives[1].Offset > 0);
        recorder.Stop();
    }

    static readonly MicrophoneDevice AirPods = new("bt", "AirPods Pro", IsBluetooth: true);
    static readonly MicrophoneDevice BuiltIn = new("in", "麥克風陣列", IsBuiltIn: true);

    Recorder MakeWithMicrophones(AppSettings settings) =>
        new(settings, paths, NoPower.Instance, new Recorder.Hooks((_, _) => [], _ => null, null, _ => 50_000_000_000, () => [AirPods, BuiltIn], () => AirPods));

    static AppSettings Quiet(Dictionary<string, string>? extra = null)
    {
        var values = new Dictionary<string, string> { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO" };
        foreach (var (k, v) in extra ?? []) values[k] = v;
        return AppSettings.InMemory(values);
    }

    /// <summary>藍牙耳機的提醒、錄音中換麥克風（R58.2～R58.4、M§38.3、§38.4）：用模擬錄音和假的麥克風清單（同 DEBUG 的 fakemic）</summary>
    [Fact]
    public async Task BluetoothMicHintAndSwitchingMicrophone()
    {
        var settings = Quiet();
        var recorder = MakeWithMicrophones(settings);
        var appeared = new List<Recorder.MicHintInfo>();
        recorder.MicHintAppeared += h => { lock (appeared) appeared.Add(h); };
        Recorder.Result? result = null;
        recorder.Finished += r => result = r;
        recorder.StartSimulated(1, Wav(8), 2, both: false, MeetingLanguage.Zh, new WavDecoder());
        // 系統預設是藍牙耳機、只錄麥克風：提醒，可以改用內建麥克風
        Assert.Equal(AirPods, recorder.MicDevice);
        Assert.Equal(new Recorder.MicHintInfo("AirPods Pro", BuiltIn), recorder.MicHint);
        Assert.Contains("AirPods Pro", recorder.MicHint!.Text);
        Assert.Single(appeared);
        await Eventually(() => recorder.Elapsed > 0.5);
        // 「改用」：存成設定、換成內建、提醒收起來，錄音不中斷
        recorder.SwitchMicrophone(BuiltIn.Id);
        Assert.Equal("in", settings.InputDevice);
        Assert.Equal(BuiltIn, recorder.MicDevice);
        Assert.Null(recorder.MicHint);
        var before = recorder.Elapsed;
        await Task.Delay(400);
        Assert.True(recorder.Elapsed > before);
        // 換回系統預設：又是藍牙，提醒再出現，但同一場不再通知
        recorder.SwitchMicrophone("");
        Assert.Equal("", settings.InputDevice);
        Assert.NotNull(recorder.MicHint);
        Assert.Single(appeared);
        // 「知道了」之後這場不再出現
        recorder.DismissMicHint();
        Assert.Null(recorder.MicHint);
        recorder.SwitchMicrophone(BuiltIn.Id);
        recorder.SwitchMicrophone("");
        Assert.Null(recorder.MicHint);
        recorder.Stop();
        Assert.Null(recorder.MicDevice);
        // 換了三次麥克風，錄到的長度照樣是整段（2 倍速的 8 秒，停的時候還沒送完的不算）
        Assert.Equal((long)Math.Round(result!.Duration * 16000), Read(result.File!).Frames);
    }

    [Theory]
    [InlineData("bt", false)]      // 自己指定那支藍牙耳機：選了就是知道（R58.4）
    [InlineData("", true)]         // 線上會議（有電腦聲音）：戴耳機說話是正常的
    public void NoBluetoothHintWhenChosenOrOnlineMeeting(string device, bool both)
    {
        var settings = Quiet(device.Length > 0 ? new() { ["inputDeviceUID"] = device } : null);
        var recorder = MakeWithMicrophones(settings);
        var appeared = 0;
        recorder.MicHintAppeared += _ => appeared++;
        recorder.StartSimulated(2, Wav(4), 1, both, MeetingLanguage.Zh, new WavDecoder());
        Assert.Equal(AirPods, recorder.MicDevice);
        Assert.Null(recorder.MicHint);
        Assert.Equal(0, appeared);
        recorder.Stop();
    }

    [Fact]
    public async Task WatchdogWarnsWhenSourceStalls()
    {
        var recorder = Make(AppSettings.InMemory(new Dictionary<string, string> { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO" }));
        recorder.StartSimulated(4, Wav(20), 1, both: false, MeetingLanguage.Zh, new WavDecoder());
        await Eventually(() => recorder.Elapsed > 0.3);
        recorder.SimulateStall(0, 4.5);
        await Eventually(() => recorder.DeviceWarning is not null, 6);
        Assert.Contains("麥克風", recorder.DeviceWarning);
        await Eventually(() => recorder.DeviceWarning is null, 6);
        // 換裝置的通知連續來好幾次，只重新開始一次（之後照常收到資料）
        recorder.SimulateInterruption(0);
        await Task.Delay(600);
        var before = recorder.Elapsed;
        await Task.Delay(400);
        Assert.True(recorder.Elapsed > before);
        recorder.Stop();
    }

    /// <summary>
    /// 一直說裝置變了、重新開始後很久才有資料的音源（藍牙耳機切換成通話模式，M§50.4）：開始後 0.2 秒送「裝置變了」（Flaps 次），
    /// 重新開始後 SilentAfterRestart 秒才有資料
    /// </summary>
    sealed class FlappingSource : IAudioSource
    {
        public Action<float[]>? OnSamples { get; set; }
        public Action? OnInterruption { get; set; }
        public int Flaps;
        public double SilentAfterRestart;
        public readonly List<DateTime> Starts = [];
        CancellationTokenSource? cancel;

        public void Start()
        {
            var cts = cancel = new CancellationTokenSource();
            bool flap;
            double silent;
            lock (Starts)
            {
                Starts.Add(DateTime.UtcNow);
                flap = Flaps-- > 0;
                silent = Starts.Count > 1 ? SilentAfterRestart : 0;
            }
            new Thread(() =>
            {
                if (silent > 0 && cts.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(silent))) return;
                while (!cts.IsCancellationRequested)
                {
                    OnSamples?.Invoke(new float[1600]);
                    if (cts.Token.WaitHandle.WaitOne(100)) return;
                }
            }) { IsBackground = true }.Start();
            if (flap) _ = Task.Delay(200).ContinueWith(_ => OnInterruption?.Invoke());
        }

        public void Stop() => cancel?.Cancel();
        public double[] Gaps() { lock (Starts) return [.. Starts.Zip(Starts.Skip(1), (a, b) => (b - a).TotalSeconds)]; }
        public int Count { get { lock (Starts) return Starts.Count; } }
    }

    /// <summary>每 0.1 秒送一段：Loud 時是正弦波，不然全是 0（模擬錄不到的電腦聲音）</summary>
    sealed class ToneSource : IAudioSource
    {
        public Action<float[]>? OnSamples { get; set; }
        public Action? OnInterruption { get; set; }
        public volatile bool Loud;
        /// <summary>開始了幾次（第一次開始＋重新連接）</summary>
        public int Starts => Volatile.Read(ref starts);
        int starts;
        CancellationTokenSource? cancel;

        public void Start()
        {
            Interlocked.Increment(ref starts);
            var cts = cancel = new CancellationTokenSource();
            new Thread(() =>
            {
                var t = 0;
                while (!cts.IsCancellationRequested)
                {
                    var chunk = new float[1600];
                    if (Loud) for (var i = 0; i < chunk.Length; i++) chunk[i] = 0.2f * MathF.Sin(t++ * 0.07f);
                    OnSamples?.Invoke(chunk);
                    if (cts.Token.WaitHandle.WaitOne(100)) return;
                }
            }) { IsBackground = true }.Start();
        }

        public void Stop() => cancel?.Cancel();
    }

    Recorder MakeBoth(AppSettings settings, IAudioSource mic, IAudioSource system, Func<IReadOnlyList<Recorder.PlayingApp>> playing) =>
        new(settings, paths, NoPower.Instance, new Recorder.Hooks(
            (_, _) => [(0, mic), (1, system)], _ => new FakeLive(), null, _ => 50_000_000_000, PlayingApps: playing))
        { SystemMissingSeconds = 1 };

    /// <summary>R75.3：電腦聲音全是 0、有 app 在別的輸出裝置出聲：提示寫出 app、它的裝置、預設裝置；會議 app 排在瀏覽器前面</summary>
    [Fact]
    public async Task SystemAudioOnOtherDeviceHints()
    {
        var settings = Quiet();
        var mic = new ToneSource { Loud = true };
        var system = new ToneSource();
        Recorder.PlayingApp[] apps =
        [
            new("Chrome", "browser", "Speakers", true, "Speakers"),
            new("Microsoft Teams", "meeting", "Jabra Speak 710", false, "Speakers"),
        ];
        var recorder = MakeBoth(settings, mic, system, () => apps);
        recorder.Start(11, MeetingLanguage.Zh, "both");
        await Eventually(() => recorder.Hint == Recorder.LevelHint.SystemElsewhere);
        Assert.Equal("Microsoft Teams", recorder.SystemCulprit?.Name);
        var text = recorder.HintText(Recorder.LevelHint.SystemElsewhere);
        Assert.Contains("Microsoft Teams", text);
        Assert.Contains("「Jabra Speak 710」", text);
        Assert.Contains("「Speakers」", text);
        // 電腦聲音恢復就收起來（R75.1）
        system.Loud = true;
        await Eventually(() => recorder.Hint is null);
        recorder.Stop();
    }

    /// <summary>
    /// R18.8：麥克風收到過聲音後一直送完全是 0：重新連接；還是 0 隔一段時間再試；暫停麥克風時、一開始就是 0 的不重新連接
    /// （秒數改短：1 秒是 0 就重新連接、隔 2 秒再試）
    /// </summary>
    [Fact]
    public async Task MicSendingZerosReconnects()
    {
        var mic = new ToneSource { Loud = true };
        var recorder = MakeBoth(Quiet(), mic, new ToneSource { Loud = true }, () => []);
        (recorder.ZeroRestartSeconds, recorder.ZeroRetrySeconds) = (1, 2);
        recorder.Start(14, MeetingLanguage.Zh, "both");
        await Task.Delay(500);
        mic.Loud = false;
        await Eventually(() => mic.Starts >= 2, 5);
        // 還是 0：2 秒內不再重新連接，之後再試一次
        var first = mic.Starts;
        await Task.Delay(800);
        Assert.Equal(first, mic.Starts);
        await Eventually(() => mic.Starts > first, 5);
        // 自己暫停麥克風：寫進去的 0 不算，不重新連接
        recorder.SetMicPaused(true);
        await Task.Delay(300);
        var paused = mic.Starts;
        await Task.Delay(3500);
        Assert.Equal(paused, mic.Starts);
        recorder.Stop();

        // 一開始就是 0（硬體靜音）：不重新連接
        var muted = new ToneSource();
        var quiet = MakeBoth(Quiet(), muted, new ToneSource { Loud = true }, () => []);
        (quiet.ZeroRestartSeconds, quiet.ZeroRetrySeconds) = (1, 2);
        quiet.Start(15, MeetingLanguage.Zh, "both");
        await Task.Delay(3500);
        Assert.Equal(1, muted.Starts);
        quiet.Stop();
    }

    /// <summary>R75.3：app 就在預設裝置上還是錄不到 → SystemMissing；沒有 app 在出聲 → 不提示</summary>
    [Fact]
    public async Task SystemAudioMissingOrNobodyPlaying()
    {
        var settings = Quiet();
        Recorder.PlayingApp[] apps = [new("Zoom", "meeting", "Speakers", true, "Speakers")];
        var playing = true;
        var recorder = MakeBoth(settings, new ToneSource { Loud = true }, new ToneSource(), () => playing ? apps : []);
        recorder.Start(12, MeetingLanguage.Zh, "both");
        await Eventually(() => recorder.Hint == Recorder.LevelHint.SystemMissing);
        Assert.Contains("Zoom", recorder.HintText(Recorder.LevelHint.SystemMissing));
        playing = false;
        await Eventually(() => recorder.Hint is null);
        recorder.Stop();

        var quiet = MakeBoth(settings, new ToneSource { Loud = true }, new ToneSource(), () => []);
        quiet.Start(13, MeetingLanguage.Zh, "both");
        await Task.Delay(3500);
        Assert.Null(quiet.Hint);
        quiet.Stop();
    }

    [Fact]
    public void RestartDelayBacksOff()
    {
        Assert.Equal([0.3, 0.3, 0.3, 2, 4, 8, 16, 30, 30], Enumerable.Range(0, 9).Select(Recorder.RestartDelay));
    }

    /// <summary>一直重新連接時間隔拉長、提示「一直在重新連接」（R74.2、R74.3、M§50.1）</summary>
    [Fact]
    public async Task FlappingSourceBacksOffAndWarns()
    {
        var source = new FlappingSource { Flaps = 5 };
        var recorder = Make(Quiet(), source: source);
        recorder.Start(9, MeetingLanguage.Zh, "mic");
        // 開始 + 5 次重新開始：0.3、0.3、0.3 秒之後是 2、4 秒（加上每次開始後 0.2 秒才送通知）
        await Eventually(() => source.Count >= 6, 15);
        var gaps = source.Gaps();
        Assert.All(gaps[..3], g => Assert.InRange(g, 0.4, 1.5));
        Assert.InRange(gaps[3], 2.1, 3.5);
        Assert.InRange(gaps[4], 4.1, 5.5);
        Assert.Contains("一直在重新連接", recorder.DeviceWarning);
        // 通知用完了：不再重新開始
        await Task.Delay(1500);
        Assert.Equal(6, source.Count);
        recorder.Stop();
    }

    /// <summary>重新開始後要等幾秒才有資料（藍牙）：看門狗在重新連接完 5 秒內不再重開，等資料來（R74.1）</summary>
    [Fact]
    public async Task WatchdogWaitsAfterRestart()
    {
        var source = new FlappingSource { Flaps = 1, SilentAfterRestart = 4.5 };
        var recorder = Make(Quiet(), source: source);
        recorder.Start(10, MeetingLanguage.Zh, "mic");
        await Eventually(() => source.Count >= 2, 5);
        // 3 秒沒有資料時照舊提示，但不重新開始；資料來了提示收起
        await Eventually(() => recorder.DeviceWarning is not null, 6);
        Assert.Contains("正在重新連接", recorder.DeviceWarning);
        await Eventually(() => recorder.DeviceWarning is null, 6);
        Assert.Equal(2, source.Count);
        recorder.Stop();
    }

    [Fact]
    public async Task WarnsAboutDiskAndPermission()
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO" });
        var low = Make(settings, available: 500_000_000);
        low.StartSimulated(5, Wav(2), 4, both: false, MeetingLanguage.Zh, new WavDecoder());
        Assert.Contains("500 MB", low.FailureMessage);
        low.Stop();

        var denied = Make(settings, source: new FailingSource(denied: true));
        var finished = new TaskCompletionSource<Recorder.Result>();
        denied.Finished += r => finished.TrySetResult(r);
        denied.Start(6, MeetingLanguage.Zh, "mic");
        var result = await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(result.File);
        Assert.True(denied.PermissionDenied);
        Assert.False(denied.IsRecording);
        Assert.Empty(Directory.GetFiles(paths.Recording, "6-*"));

        var failing = Make(settings, source: new FailingSource(denied: false));
        failing.Start(8, MeetingLanguage.Zh, "mic");
        Assert.Contains("沒有權限", failing.FailureMessage);
        Assert.False(failing.PermissionDenied);
    }

    [Fact]
    public void RepairsTruncatedWav()
    {
        var path = Wav(1);
        var bytes = File.ReadAllBytes(path);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 36);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 0);
        File.WriteAllBytes(path, bytes);
        WavRepair.Repair(path);
        Assert.Equal(16000, Read(path).Frames);
        File.WriteAllBytes(path, new byte[20]);
        Assert.Throws<WavRepair.RepairException>(() => WavRepair.Repair(path));
    }

    [Fact]
    public void ByteCountLikeMac()
    {
        Assert.Equal("500 MB", Recorder.ByteCount(500_000_000));
        Assert.Equal("1.23 GB", Recorder.ByteCount(1_234_567_890));
        Assert.Equal("999 bytes", Recorder.ByteCount(999));
    }

    /// <summary>前 speechSeconds 秒是大聲的音（像說話），後面是很小的底噪（約 −66 dBFS）</summary>
    string SpeechThenQuiet(double speechSeconds, double seconds)
    {
        var path = Path.Combine(home.Path, Guid.NewGuid() + ".wav");
        var count = (int)(seconds * 16000);
        var data = new float[count];
        var random = new Random(1);
        for (var i = 0; i < count; i++)
            data[i] = i < speechSeconds * 16000 ? 0.2f * MathF.Sin(i * 0.07f) : 0.0005f * (float)(random.NextDouble() * 2 - 1);
        using var writer = new WavWriter(path, 1);
        writer.Write([data], count);
        return path;
    }

    [Fact]
    public async Task IdlePromptsThenStopsWithoutSpeech()
    {
        // 忘了停止錄音（R48.1、R48.2、M§35）：沒有即時逐字稿時看聲音；4 秒提醒、8 秒自動停止（正式是 15、30 分鐘）
        var recorder = Make(AppSettings.InMemory(new Dictionary<string, string> { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO" }));
        recorder.IdleRemindSeconds = 4;
        recorder.IdleStopSeconds = 8;
        var prompts = 0;
        Recorder.Result? result = null;
        recorder.IdlePromptAppeared += () => Interlocked.Increment(ref prompts);
        recorder.Finished += r => result = r;
        recorder.StartSimulated(5, SpeechThenQuiet(2, 30), 4, both: false, MeetingLanguage.Zh, new WavDecoder());
        await Eventually(() => recorder.IdlePrompt);
        Assert.InRange(recorder.LastSpeechAt, 1, 3);
        Assert.Equal(1, prompts);
        await Eventually(() => result is not null);
        Assert.False(recorder.IsRecording);
        Assert.InRange(result!.IdleSince!.Value, 1, 3);
        Assert.InRange(result.Duration, result.IdleSince.Value + 7.5, result.IdleSince.Value + 9.5);
    }

    [Fact]
    public async Task StopTimerCountsDownThenStopsEvenWhilePaused()
    {
        // 定時停止（R110、M§84）：跟著時鐘走；時間到先倒數（R110.3），倒數完才停，暫停中也停；停止就取消，下一場沒有定時
        var recorder = Make(AppSettings.InMemory(new Dictionary<string, string> { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO" }));
        recorder.StopCountdownSeconds = 1.5;
        Recorder.Result? result = null;
        var due = 0;
        recorder.Finished += r => result = r;
        recorder.StopTimerDue += () => Interlocked.Increment(ref due);
        recorder.SetStopTimer(DateTime.Now.AddSeconds(1));
        Assert.Null(recorder.StopAt);   // 沒在錄音：沒作用
        recorder.StartSimulated(9, Wav(30), 1, both: false, MeetingLanguage.Zh, new WavDecoder());
        recorder.SetStopTimer(DateTime.Now.AddSeconds(30));
        recorder.SetStopTimer(null);
        Assert.Null(recorder.StopAt);
        recorder.SetStopTimer(DateTime.Now.AddSeconds(0.5));
        recorder.Pause();
        // StopTimerDue 在鎖外面、倒數設好之後才發：等事件，不是等 StopCountdown（CI 的機器慢時兩者之間有空檔，win-v5.1.0 第一次建置失敗在這裡）
        await Eventually(() => Volatile.Read(ref due) == 1, 10);
        Assert.NotNull(recorder.StopCountdown);
        Assert.True(recorder.IsRecording);   // 倒數中還在錄
        await Eventually(() => result is not null, 10);
        Assert.True(result!.Scheduled);
        Assert.Null(result.IdleSince);
        Assert.Equal(1, due);
        Assert.False(recorder.IsRecording);
        Assert.Null(recorder.StopAt);
        Assert.Null(recorder.StopCountdown);
        result = null;
        recorder.StartSimulated(10, Wav(30), 1, both: false, MeetingLanguage.Zh, new WavDecoder());
        Assert.Null(recorder.StopAt);
        recorder.Stop();
        Assert.False(result!.Scheduled);
    }

    [Fact]
    public async Task ContinueDuringStopTimerCountdownKeepsRecording()
    {
        // 倒數中按「繼續錄」（R110.3）：定時取消、照常錄下去，倒數過了也不停
        var recorder = Make(AppSettings.InMemory(new Dictionary<string, string> { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO" }));
        recorder.StopCountdownSeconds = 1;
        recorder.StartSimulated(11, Wav(30), 1, both: false, MeetingLanguage.Zh, new WavDecoder());
        recorder.SetStopTimer(DateTime.Now.AddSeconds(0.3));
        await Eventually(() => recorder.StopCountdown is not null, 10);
        recorder.SetStopTimer(null);
        Assert.Null(recorder.StopCountdown);
        Assert.Null(recorder.StopAt);
        await Task.Delay(1800);
        Assert.True(recorder.IsRecording);
        // 倒數中換成新的時間：倒數收起、等新的時間
        recorder.SetStopTimer(DateTime.Now.AddSeconds(0.3));
        await Eventually(() => recorder.StopCountdown is not null, 10);
        recorder.SetStopTimer(DateTime.Now.AddMinutes(30));
        Assert.Null(recorder.StopCountdown);
        await Task.Delay(1500);
        Assert.True(recorder.IsRecording);
        recorder.Stop();
    }

    [Fact]
    public async Task ContinueAfterIdleRestartsTheTimer()
    {
        var recorder = Make(AppSettings.InMemory(new Dictionary<string, string> { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO" }));
        recorder.IdleRemindSeconds = 3;
        recorder.IdleStopSeconds = 60;
        recorder.StartSimulated(6, SpeechThenQuiet(1, 30), 4, both: false, MeetingLanguage.Zh, new WavDecoder());
        await Eventually(() => recorder.IdlePrompt);
        recorder.ContinueAfterIdle();
        Assert.False(recorder.IdlePrompt);
        Assert.InRange(recorder.IdleSeconds, 0, 1);
        recorder.Stop();
    }

    [Fact]
    public async Task IdleOffOrSpeechNeverPrompts()
    {
        // 設定關掉：不提醒、不停止
        var off = Make(AppSettings.InMemory(new Dictionary<string, string> { ["liveTranscription"] = "NO", ["autoDetectLanguage"] = "NO", ["idleStop"] = "NO" }));
        off.IdleRemindSeconds = 2;
        off.IdleStopSeconds = 4;
        off.StartSimulated(7, SpeechThenQuiet(1, 40), 8, both: false, MeetingLanguage.Zh, new WavDecoder());
        await Eventually(() => off.Elapsed >= 10);
        Assert.False(off.IdlePrompt);
        Assert.True(off.IsRecording);
        off.Stop();
        // 即時逐字稿一直有新的字（FakeLive 每秒一句）：打字之類的聲音沒有也算有人說話，不提醒
        var talking = Make(AppSettings.InMemory(new Dictionary<string, string> { ["autoDetectLanguage"] = "NO" }), []);
        talking.IdleRemindSeconds = 3;
        talking.IdleStopSeconds = 6;
        talking.StartSimulated(8, SpeechThenQuiet(0, 40), 4, both: false, MeetingLanguage.Zh, new WavDecoder());
        await Eventually(() => talking.LiveActive);
        await Eventually(() => talking.Elapsed >= 10);
        Assert.False(talking.IdlePrompt);
        Assert.True(talking.IsRecording);
        talking.Stop();
    }

    [Fact]
    public void TrimsTheTailForIdleStoppedRecordings()
    {
        // 只轉錄到最後說話（M§35.3）：前段複製成暫存 WAV，錄音不動；payload 存 until
        var source = SpeechThenQuiet(2, 10);
        var trimmed = AudioTrim.Prefix(source, 4, paths.Tmp);
        Assert.NotNull(trimmed);
        Assert.Equal(64000, Read(trimmed!).Frames);
        Assert.Equal(160000, Read(source).Frames);
        Assert.Null(AudioTrim.Prefix(source, 12, paths.Tmp));   // 錄音沒有比 until 長
        Assert.Equal(19.5, JobRunner.TranscribedUntil(JobRunner.Encode(new TranscribePayload(19.5))));
        Assert.Null(JobRunner.TranscribedUntil(null));
        Assert.Null(JobRunner.TranscribedUntil("{}"));
    }
}
