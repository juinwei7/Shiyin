using Shiyin.Audio;
using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Qwen;
using Shiyin.Speakers;
using Shiyin.Speech;
using Shiyin.Transcribe;
using Shiyin.Whisper;

namespace Shiyin.Services;

/// <summary>解碼（design-windows §8）：Windows 是 Media Foundation（Platform），Mac 上測試用 WAV</summary>
public interface IAudioDecoder
{
    /// <summary>依序讀、轉成 16 kHz 單聲道（whisper 從檔案依序讀，M§21.16）</summary>
    IAudioStream Open(string path);
    /// <summary>整段解碼成 16 kHz 單聲道（說話者辨識）</summary>
    float[] Decode(string path, CancellationToken cancel = default);
    /// <summary>每個聲道各自解碼成 16 kHz（分聲道轉錄，M§17.3）</summary>
    float[][] DecodeChannels(string path, CancellationToken cancel = default);
    /// <summary>依序讀 16 kHz 的雙聲道（回音消除，M§97）；不是雙聲道時 null</summary>
    IStereoSource? OpenStereo(string path);
}

/// <summary>只讀 WAV（Mac 上的測試、評估）</summary>
public sealed class WavDecoder : IAudioDecoder
{
    public IAudioStream Open(string path) => new WavStream(path);
    public float[] Decode(string path, CancellationToken cancel = default) => WavStream.ReadAll(path);

    public float[][] DecodeChannels(string path, CancellationToken cancel = default)
    {
        using var reader = new WavReader(path);
        var channels = Enumerable.Range(0, reader.Channels).Select(_ => new List<float>()).ToArray();
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var block = reader.Read(16000);
            if (block[0].Length == 0) break;
            for (var c = 0; c < channels.Length; c++) channels[c].AddRange(block[c]);
        }
        if (reader.SampleRate != 16000) throw new NotSupportedException("16 kHz only");  // l10n-skip
        return channels.Select(c => c.ToArray()).ToArray();
    }

    public IStereoSource? OpenStereo(string path)
    {
        using (var reader = new WavReader(path))
        {
            if (reader.Channels != 2) return null;
            if (reader.SampleRate != 16000) throw new NotSupportedException("16 kHz only");  // l10n-skip
        }
        return new EchoCanceller.WavStereo(path);
    }
}

/// <summary>轉錄用的引擎（測試換成假的，不用載入模型）</summary>
public interface ISpeechEngines
{
    (List<TranscribedSegment> Segments, List<int> Seams, int SampleCount) WhisperFile(IAudioStream audio, double chunkSeconds, string model,
                                                                                       string prompt, string language, WhisperControl control);
    List<TranscribedSegment> WhisperSamples(float[] samples, IReadOnlyList<(int Start, int End)> chunks, string model, string prompt,
                                            string language, WhisperControl control);
    List<TranscribedSegment> Fast(IAudioStream audio, MeetingLanguage language, Action<double> progress, CancellationToken cancel);
    Diarizer.Output Diarize(float[] samples, int? minSpeakers, Action<double> progress, CancellationToken cancel);
    /// <summary>每一段用說話者辨識的聲紋模型各算一次聲紋（短句再確認，R34）；不到 0.5 秒的是 null</summary>
    List<float[]?> Embed(float[] samples, IReadOnlyList<(double Start, double End)> spans, CancellationToken cancel);
    /// <summary>Qwen3-ASR（design-windows §8.4）：已經分好段的取樣逐段轉錄，段落的時間就是分段的時間；中文已轉成台灣繁體</summary>
    List<TranscribedSegment> Qwen(float[] samples, IReadOnlyList<(int Start, int End)> chunks, MeetingLanguage language,
                                  IReadOnlyList<string> glossary, bool retry, bool guard, WhisperControl control);
}

/// <summary>Intel 顯示卡加速的檢查（R27 R4.8、design-windows §8）：GpuAcceleration 實作</summary>
public interface IWhisperGpuCheck
{
    /// <summary>這次正式轉錄前要先檢查</summary>
    bool CheckPending { get; }
    void BeginCheck();
    void FinishCheck(GpuCheckRules.Verdict verdict);
}

/// <summary>
/// 真的引擎：whisper.cpp、SenseVoice、sherpa-onnx、llama-server，模型從 ModelStore 的位置讀。qwenGpu：Qwen 用哪一版的 llama-server（CUDA、Vulkan、CPU）；
/// gpuCheck：Intel 顯示卡第一次正式轉錄前的檢查（R4.8）
/// </summary>
public sealed class SpeechEngines(ModelStore models, Func<GpuAcceleration.QwenGpu>? qwenGpu = null, IWhisperGpuCheck? gpuCheck = null) : ISpeechEngines
{
    public List<TranscribedSegment> Qwen(float[] samples, IReadOnlyList<(int Start, int End)> chunks, MeetingLanguage language,
                                         IReadOnlyList<string> glossary, bool retry, bool guard, WhisperControl control)
    {
        using var server = QwenServer.Start(QwenOptions() with { Device = control.GpuDevice }, Log.Error, control.Cancel);
        return QwenTranscriber.Transcribe(samples, chunks, server, language, glossary, control, retry, guard);
    }

    /// <summary>llama-server 的位置：SHIYIN_QWEN_SERVER（Mac 上評估用）、CUDA 版（有 NVIDIA 而且裝好）、Vulkan 版（有 AMD 而且裝好）、CPU 版。
    /// CUDA 版的 cudart、cublas 用 whisper 那一份（子程序的 PATH）；Vulkan 版不用另外的執行階段</summary>
    public QwenServer.Options QwenOptions()
    {
        var gpu = qwenGpu?.Invoke() ?? GpuAcceleration.QwenGpu.None;
        var custom = Environment.GetEnvironmentVariable("SHIYIN_QWEN_SERVER");
        var files = models.InfoOf(ModelStore.Model.Qwen).Files;
        var server = gpu switch
        {
            GpuAcceleration.QwenGpu.Cuda => ModelStore.QwenCudaServerPath,
            GpuAcceleration.QwenGpu.Vulkan => ModelStore.QwenVulkanServerPath,
            _ => ModelStore.QwenServerPath,
        };
        return new QwenServer.Options(custom ?? models.PathIn(server),
            models.PathOf(files[0]), models.PathOf(files[1]), QwenServer.DefaultThreads, gpu != GpuAcceleration.QwenGpu.None || custom is not null,
            gpu == GpuAcceleration.QwenGpu.Cuda ? models.PathIn(ModelStore.CudaRuntimePath) : null);
    }

    public SenseVoiceModels FastModels
    {
        get
        {
            var files = models.InfoOf(ModelStore.Model.FastRecognition).Files;
            return new SenseVoiceModels(models.PathOf(files[0]), models.PathOf(files[1]), models.PathOf(files[2]));
        }
    }

    /// <summary>說話者辨識在哪裡算、用幾個執行緒（null 用 Diarizer.Options 的預設）；app 照預設，伺服器的工人自己設</summary>
    public string DiarizerProvider { get; init; } = "cpu";
    public int? DiarizerThreads { get; init; }

    public Diarizer.Options DiarizerOptions
    {
        get
        {
            var files = models.InfoOf(ModelStore.Model.Diarization).Files;
            var options = new Diarizer.Options(models.PathOf(files[0]), models.PathOf(files[1])) { Provider = DiarizerProvider };
            return DiarizerThreads is { } threads ? options with { Threads = threads } : options;
        }
    }

    public (List<TranscribedSegment> Segments, List<int> Seams, int SampleCount) WhisperFile(
        IAudioStream audio, double chunkSeconds, string model, string prompt, string language, WhisperControl control)
    {
        LogBackend();
        // Intel 顯示卡：第一次正式轉錄前，用這場錄音的一段比對顯示卡和 CPU（R4.8）；讀過的開頭接回串流前面
        if (gpuCheck is not null) audio = GpuCheckFlow.Run(audio, gpuCheck, WhisperEngine.GpuDevice, Timed(model, prompt, language, control));
        return WhisperEngine.TranscribeFile(audio, chunkSeconds, model, prompt, language, control);
    }

    public List<TranscribedSegment> WhisperSamples(float[] samples, IReadOnlyList<(int Start, int End)> chunks, string model, string prompt,
                                                   string language, WhisperControl control)
    {
        LogBackend();
        if (gpuCheck is not null) GpuCheckFlow.Run(samples, gpuCheck, WhisperEngine.GpuDevice, Timed(model, prompt, language, control));
        return WhisperEngine.Transcribe(samples, chunks, model, prompt, language, control);
    }

    static GpuCheckFlow.Transcriber Timed(string model, string prompt, string language, WhisperControl control) =>
        (sample, useGpu) => WhisperEngine.TimedTranscribe(sample, model, prompt, language, control, useGpu);

    static int backendLogged;

    /// <summary>第一次轉錄時記下 whisper 用的是哪張顯示卡、從哪裡載入（顯示卡加速，design-windows §8）</summary>
    static void LogBackend()
    {
        if (Interlocked.Exchange(ref backendLogged, 1) == 1) return;
        var gpu = WhisperEngine.GpuDevice;
        var from = WhisperEngine.NativeDirectory is { } pack && WhisperEngine.LoadedDirectory == pack ? "gpu pack" : "app";
        // Intel 還沒通過檢查時 ggml 找得到顯示卡，但 whisper 用 CPU（R4.8）
        var backend = gpu.Length == 0 ? "CPU" : WhisperEngine.UseGpu ? gpu : $"CPU ({gpu} not used)";
        Log.Info($"whisper: {backend}, loaded from {from}");
    }

    public List<TranscribedSegment> Fast(IAudioStream audio, MeetingLanguage language, Action<double> progress, CancellationToken cancel) =>
        FastTranscriber.Transcribe(audio, FastModels, language, progress, cancel);

    public Diarizer.Output Diarize(float[] samples, int? minSpeakers, Action<double> progress, CancellationToken cancel)
    {
        using var diarizer = new Diarizer(DiarizerOptions);
        return diarizer.Diarize(samples, minSpeakers, progress, cancel);
    }

    public List<float[]?> Embed(float[] samples, IReadOnlyList<(double Start, double End)> spans, CancellationToken cancel)
    {
        var options = DiarizerOptions;
        using var embedder = new SpeakerEmbedder(options.EmbeddingModel, options.Threads, options.Provider);
        var result = new List<float[]?>(spans.Count);
        foreach (var (start, end) in spans)
        {
            cancel.ThrowIfCancellationRequested();
            result.Add(embedder.Embed(samples, start, end));
        }
        return result;
    }
}

/// <summary>轉錄的設定（M§6、M§17）。工作佇列用目前的 app 設定產生；評估工具從 JSON 讀</summary>
public sealed record TranscriptionOptions
{
    /// <summary>Breeze：whisper.cpp，模型依會議語言；Fast：快速辨識（SenseVoice，Mac 的「macOS 內建」，D45）；Qwen：Qwen3-ASR（llama-server，design-windows §8.4）</summary>
    public enum EngineKind { Breeze, Fast, Qwen }
    /// <summary>分聲道時怎麼處理麥克風收到的回音（M§17.3）</summary>
    public enum EchoKind { None, Dedupe }

    public EngineKind Engine { get; init; } = EngineKind.Breeze;
    public MeetingLanguage Language { get; init; } = MeetingLanguage.Zh;
    public IReadOnlyList<string> Glossary { get; init; } = [];
    public bool Diarize { get; init; } = true;
    public bool SplitChannels { get; init; }
    public EchoKind Echo { get; init; } = EchoKind.Dedupe;
    /// <summary>轉錄前消除喇叭的回音（M§97、R123）：錄「麥克風＋電腦聲音」的會議才做</summary>
    public bool EchoCancel { get; init; }
    /// <summary>評估用：換一個 whisper 模型檔；null 依會議語言選</summary>
    public string? Model { get; init; }
    /// <summary>沒分聲道時聲紋記成哪種收音（M§21.4）：mic、system，雙聲道混在一起是 mix</summary>
    public string AudioSource { get; init; } = "mix";
    /// <summary>whisper 每段幾秒（M§21.16、D34）；0 不分段</summary>
    public double ChunkSeconds { get; init; } = 600;
    /// <summary>說話者辨識至少分出幾個人（M§23.2），null 自動判斷</summary>
    public int? MinSpeakers { get; init; }
    /// <summary>Qwen3-ASR 的評估開關（同 Mac 的 DecoderTuning，M§32.4）：每段最長幾秒、跳針要不要重試、要不要先辨識說話者再分段、幻覺防線、換人處一律切、混到第二個人的段再切</summary>
    public double? QwenChunkSeconds { get; init; }
    public bool? QwenRetry { get; init; }
    public bool? QwenTurns { get; init; }
    public bool? QwenGuard { get; init; }
    public bool? QwenCutsAny { get; init; }
    public bool? QwenSplitMixed { get; init; }
    /// <summary>whisper 照 Qwen3-ASR 的分段（先辨識說話者、在換人處和安靜處切）；null 照模型（<see cref="WhisperByTurns"/>）</summary>
    public bool? WhisperTurns { get; init; }
    /// <summary>whisper 照說話者和安靜處切成短段再轉（M§138.5、D269）：large-v3-turbo 一次轉長的一段會跳過整句；Breeze 照舊從檔案依序讀</summary>
    public bool WhisperByTurns => WhisperTurns ?? (Model is null && Language.UsesTurbo());
    /// <summary>用第幾張 NVIDIA 顯示卡（企業伺服器分配，M§36.6、D125）；null 用第一張（app 一律 null）</summary>
    public int? GpuDevice { get; init; }

    /// <summary>寫進 meetings.transcribed_with（M§21.17）：快速辨識跟 Mac 的內建一樣寫 system</summary>
    public string TranscribedWith => Engine == EngineKind.Fast ? "system" : Engine == EngineKind.Qwen ? "qwen" : Language.UsesTurbo() ? "japanese" : "breeze";

    /// <summary>這個語言的模型還沒下載好時，這一場先用快速辨識（M§21.17、D35）；選了 Qwen 還沒下載好、Breeze 在時先用 Breeze（R43.7）</summary>
    public static TranscriptionOptions Current(AppSettings settings, ModelStore models, MeetingLanguage language, IReadOnlyList<string> glossary,
                                               string channels, int? minSpeakers) => new()
    {
        MinSpeakers = minSpeakers,
        Engine = Pick(settings, models, language),
        Language = language,
        Glossary = glossary,
        Diarize = settings.Diarize && models.IsInstalled(ModelStore.Model.Diarization),
        // 只有錄音時選了「麥克風＋電腦聲音」的會議才分聲道；匯入的雙聲道檔案（音樂、影片）照舊混成一軌
        SplitChannels = settings.SplitChannels && channels == "both",
        EchoCancel = settings.EchoCancellation && channels == "both",
        AudioSource = channels == "both" ? "mix" : channels,
    };

    static EngineKind Pick(AppSettings settings, ModelStore models, MeetingLanguage language)
    {
        if (settings.UseFastTranscriber) return EngineKind.Fast;
        var wanted = ModelStore.Transcription(language, settings.TranscriptionEngine);
        if (models.IsInstalled(wanted)) return wanted == ModelStore.Model.Qwen ? EngineKind.Qwen : EngineKind.Breeze;
        return wanted == ModelStore.Model.Qwen && ModelStore.BreezeStandsInForQwen(language) && models.IsInstalled(ModelStore.Model.Breeze)
            ? EngineKind.Breeze : EngineKind.Fast;
    }
}

public sealed record TranscriptionResult(
    List<TranscribedSegment> Segments, List<int?> Speakers, List<int?> Channels, double Duration,
    Dictionary<int, SpeakerVoice> Voices, List<double> Seams, SpeakerRules.Quality? DiarizationQuality);

/// <summary>
/// 轉錄流程：解碼 → 辨識 → 說話者辨識（M§6）；雙聲道錄音可以分開轉錄再合併（M§17.3）。在背景執行緒跑、會卡住那個執行緒。
/// 回傳 null 表示中途被取消
/// </summary>
public sealed class TranscriptionPipeline(TranscriptionOptions options, IAudioDecoder decoder, ISpeechEngines engines, string modelPath)
{
    public TranscriptionOptions Options => options;
    /// <summary>目前在做哪一步（顯示在會議列表）</summary>
    public Action<string> Stage { get; init; } = _ => { };
    /// <summary>整體進度 0～1</summary>
    public Action<double> Progress { get; init; } = _ => { };
    /// <summary>每一步之間檢查工作是否還要繼續（使用者按了取消、工作被改成別的狀態）</summary>
    public Func<bool> ShouldContinue { get; init; } = () => true;
    /// <summary>回音消除的暫存資料夾（app 用 SHIYIN_HOME 的 tmp）</summary>
    public Func<string> MakeTempDirectory { get; init; } = () => Directory.CreateTempSubdirectory("shiyin-").FullName;

    public TranscriptionResult? Run(string audio, CancellationToken cancel)
    {
        if (!options.EchoCancel) return RunFile(audio, cancel);
        // 喇叭的回音（M§97）：先做一份扣掉回音的暫存檔，後面的轉錄、說話者辨識都讀它；沒有回音時照原本的錄音
        Stage(L.T("消除回音"));
        var folder = MakeTempDirectory();
        try
        {
            var input = audio;
            try
            {
                var cleaned = Path.Combine(folder, "echo-free.wav");
                if (decoder.OpenStereo(audio) is { } first)
                {
                    var opened = 0;
                    var report = EchoCanceller.Process(() => opened++ == 0 ? first : decoder.OpenStereo(audio)!, cleaned, cancel);
                    if (report.EchoFound) input = cleaned;
                    Log.Info($"echo cancellation: {(report.EchoFound ? "echo found" : "no echo")}, {report.Confident}/{report.Windows} windows, {report.Segments.Count} segments, {report.Seconds:F1}s");
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // 只是輔助：做不出來就照原本的錄音轉錄
                Log.Error($"echo cancellation failed: {e.GetType().Name}");
            }
            if (!ShouldContinue()) return null;
            return RunFile(input, cancel);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    TranscriptionResult? RunFile(string audio, CancellationToken cancel)
    {
        if (options.Engine == TranscriptionOptions.EngineKind.Qwen) return RunQwen(audio, cancel);
        if (options.Engine == TranscriptionOptions.EngineKind.Breeze && !File.Exists(modelPath)) throw new WhisperException(WhisperErrorKind.ModelMissing);
        Stage(L.T("讀取錄音"));
        if (options.SplitChannels)
        {
            var channels = decoder.DecodeChannels(audio, cancel);
            if (channels.Length == 2) return RunSplit(channels[0], channels[1], cancel);
        }
        if (!ShouldContinue()) return null;
        if (options.Engine == TranscriptionOptions.EngineKind.Breeze && options.WhisperByTurns) return RunWhisperTurns(audio, cancel);
        var fast = options.Engine == TranscriptionOptions.EngineKind.Fast;
        Stage(fast ? L.T("轉錄（快速辨識）") : L.T("轉錄"));
        // 還不知道長度（太短不辨識說話者），先照要辨識說話者算進度
        var share = options.Diarize ? 0.85 : 1.0;
        Progress(0);
        List<TranscribedSegment> segments;
        List<double> seams = [];
        double duration;
        using (var stream = new CountingStream(decoder.Open(audio)))
        {
            if (fast)
            {
                segments = engines.Fast(stream, options.Language, p => Progress(p * share), cancel);
                duration = stream.Count / WhisperRules.SampleRate;
                if (segments.Count == 0) throw new WhisperException(WhisperErrorKind.Empty);
            }
            else
            {
                var control = new WhisperControl(p => Progress(p * share), cancel) { GpuDevice = options.GpuDevice, Glossary = options.Glossary };
                var prompt = WhisperRules.Prompt(options.Glossary, options.Language);
                var result = engines.WhisperFile(stream, options.ChunkSeconds, modelPath, prompt, options.Language.WhisperCode(), control);
                segments = result.Segments;
                seams = result.Seams.Select(s => s / WhisperRules.SampleRate).ToList();
                duration = result.SampleCount / WhisperRules.SampleRate;
            }
        }
        cancel.ThrowIfCancellationRequested();
        if (!ShouldContinue()) return null;
        List<int?> speakers = segments.Select(_ => (int?)null).ToList();
        var voices = new Dictionary<int, SpeakerVoice>();
        SpeakerRules.Quality? quality = null;
        if (options.Diarize && duration > 5)
        {
            Stage(L.T("辨識說話者"));
            var samples = decoder.Decode(audio, cancel);
            if (!ShouldContinue()) return null;
            (speakers, voices, quality) = Speakers(segments, samples, options.AudioSource, p => Progress(share + p * (1 - share)), cancel);
        }
        if (!ShouldContinue()) return null;
        return new TranscriptionResult(segments, speakers, segments.Select(_ => (int?)null).ToList(), duration, voices, seams, quality);
    }

    // MARK: Qwen3-ASR（M§32.4、design-windows §8.4）

    /// <summary>先解碼整段、先辨識說話者，再依說話者片段和安靜處分段轉錄；段落的時間就是分段的時間，說話者是那一段重疊最多的人（同 Mac 的 runQwen）</summary>
    TranscriptionResult? RunQwen(string audio, CancellationToken cancel)
    {
        Stage(L.T("讀取錄音"));
        var samples = decoder.Decode(audio, cancel);
        if (!ShouldContinue()) return null;
        var duration = samples.Length / WhisperRules.SampleRate;
        var diarize = options.Diarize && duration > 5 && options.QwenTurns != false;
        Progress(0);
        Diarizer.Output? output = null;
        var share = diarize ? 0.15 : 0.0;
        if (diarize)
        {
            Stage(L.T("辨識說話者"));
            try { output = engines.Diarize(samples, options.MinSpeakers, p => Progress(p * share), cancel); }
            catch (Exception e) when (e is not OperationCanceledException) { Log.Error($"diarization failed: {e.GetType().Name}"); }
        }
        if (!ShouldContinue()) return null;
        Stage(L.T("轉錄"));
        var control = new WhisperControl(p => Progress(share + p * (1 - share)), cancel) { GpuDevice = options.GpuDevice };
        var chunks = QwenRules.Chunks(samples, output?.Turns ?? [], options.QwenChunkSeconds ?? QwenRules.MaxChunkSeconds,
            options.QwenCutsAny ?? false, options.QwenSplitMixed ?? true);
        var segments = engines.Qwen(samples, chunks, options.Language, options.Glossary, options.QwenRetry ?? true, options.QwenGuard ?? true, control);
        cancel.ThrowIfCancellationRequested();
        if (!ShouldContinue()) return null;
        List<int?> speakers = segments.Select(_ => (int?)null).ToList();
        var voices = new Dictionary<int, SpeakerVoice>();
        if (output is not null) (speakers, voices) = Assign(output, segments, samples, options.AudioSource, cancel);
        var seams = chunks.Skip(1).Select(c => c.Start / WhisperRules.SampleRate).ToList();
        return new TranscriptionResult(segments, speakers, segments.Select(_ => (int?)null).ToList(), duration, voices, seams, output?.Quality);
    }

    /// <summary>large-v3-turbo（日文、韓文，M§138.5、D269）：同 Qwen3-ASR，先解碼整段、先辨識說話者，在換人處和安靜處切成最長 15 秒的段再轉；
    /// 一次轉長的一段（從檔案依序讀，每段 10 分鐘）turbo 會跳過整句（同 Mac 的 runWhisperTurns）</summary>
    TranscriptionResult? RunWhisperTurns(string audio, CancellationToken cancel)
    {
        var samples = decoder.Decode(audio, cancel);
        if (!ShouldContinue()) return null;
        var duration = samples.Length / WhisperRules.SampleRate;
        Progress(0);
        Diarizer.Output? output = null;
        var share = options.Diarize && duration > 5 ? 0.15 : 0.0;
        if (share > 0)
        {
            Stage(L.T("辨識說話者"));
            try { output = engines.Diarize(samples, options.MinSpeakers, p => Progress(p * share), cancel); }
            catch (Exception e) when (e is not OperationCanceledException) { Log.Error($"diarization failed: {e.GetType().Name}"); }
        }
        if (!ShouldContinue()) return null;
        Stage(L.T("轉錄"));
        var control = new WhisperControl(p => Progress(share + p * (1 - share)), cancel) { GpuDevice = options.GpuDevice, Glossary = options.Glossary };
        var chunks = QwenRules.Chunks(samples, output?.Turns ?? [], options.QwenChunkSeconds ?? QwenRules.MaxChunkSeconds,
            options.QwenCutsAny ?? false, options.QwenSplitMixed ?? true);
        var segments = engines.WhisperSamples(samples, chunks, modelPath, WhisperRules.Prompt(options.Glossary, options.Language),
            options.Language.WhisperCode(), control);
        cancel.ThrowIfCancellationRequested();
        if (!ShouldContinue()) return null;
        List<int?> speakers = segments.Select(_ => (int?)null).ToList();
        var voices = new Dictionary<int, SpeakerVoice>();
        if (output is not null) (speakers, voices) = Assign(output, segments, samples, options.AudioSource, cancel);
        var seams = chunks.Skip(1).Select(c => c.Start / WhisperRules.SampleRate).ToList();
        return new TranscriptionResult(segments, speakers, segments.Select(_ => (int?)null).ToList(), duration, voices, seams, output?.Quality);
    }

    /// <summary>已經辨識好說話者：段落依重疊量標說話者、短句再確認（R34）、每位說話者的聲紋（跟 Speakers 後半一樣）</summary>
    (List<int?>, Dictionary<int, SpeakerVoice>) Assign(Diarizer.Output output, List<TranscribedSegment> segments, float[] samples, string source,
                                                       CancellationToken cancel)
    {
        var (speakers, numbering) = SpeakerRules.AssignNumbering(output.Turns, segments);
        var voices = new Dictionary<int, SpeakerVoice>();
        foreach (var (raw, number) in numbering)
            if (output.Voiceprints.TryGetValue(raw, out var embedding))
                voices[number] = new SpeakerVoice(embedding, output.SpeechSeconds.GetValueOrDefault(raw), source);
        speakers = Recheck(engines, segments, speakers, voices, samples, null, cancel);
        return (speakers, voices);
    }

    // MARK: 分聲道（M§17.3）

    TranscriptionResult? RunSplit(float[] microphone, float[] system, CancellationToken cancel)
    {
        if (!ShouldContinue()) return null;
        var duration = Math.Max(microphone.Length, system.Length) / WhisperRules.SampleRate;
        var diarize = options.Diarize && duration > 5;
        Progress(0);
        // 兩個聲道各自轉錄、各自辨識說話者；沒有聲音的聲道（例如沒有播放任何聲音）直接跳過
        var parts = new List<(int Channel, List<TranscribedSegment> Segments, List<int?> Speakers, Dictionary<int, SpeakerVoice> Voices)>();
        var inputs = new[] { (0, microphone), (1, system) }.Where(x => TextRules.HasSound(x.Item2)).ToList();
        for (var index = 0; index < inputs.Count; index++)
        {
            var (channel, samples) = inputs[index];
            var (baseline, width) = ((double)index / inputs.Count, 1.0 / inputs.Count);
            var share = diarize ? 0.85 : 1.0;
            var segments = TranscribeSamples(samples, baseline, width * share, cancel);
            if (segments is null) return null;
            List<int?> speakers = segments.Select(_ => (int?)null).ToList();
            var voices = new Dictionary<int, SpeakerVoice>();
            if (diarize && segments.Count > 0)
            {
                Stage(L.T("辨識說話者"));
                (speakers, voices, _) = Speakers(segments, samples, channel == 0 ? "mic" : "system",
                    p => Progress(baseline + width * (share + p * (1 - share))), cancel);
            }
            if (!ShouldContinue()) return null;
            parts.Add((channel, segments, speakers, voices));
        }

        // 說話者編號：麥克風那一邊的人先編，電腦聲音那一邊接著編
        var merged = new List<(TranscribedSegment Segment, int? Speaker, int Channel)>();
        var offsetVoices = new Dictionary<int, SpeakerVoice>();
        var offset = 0;
        foreach (var part in parts)
        {
            for (var i = 0; i < part.Segments.Count; i++) merged.Add((part.Segments[i], part.Speakers[i] + offset, part.Channel));
            foreach (var (number, voice) in part.Voices) offsetVoices[number + offset] = voice;
            offset += part.Speakers.Max() ?? 0;
        }
        if (options.Echo == TranscriptionOptions.EchoKind.Dedupe)
        {
            var systemSegments = merged.Where(m => m.Channel == 1).Select(m => m.Segment).ToList();
            merged.RemoveAll(m => m.Channel == 0 && TextRules.IsEcho(m.Segment, systemSegments));
        }
        merged = merged.OrderBy(m => m.Segment.Start).ToList();
        // 刪掉回音段落後，說話者編號可能有空號，依出現順序重新編
        var numbering = new Dictionary<int, int>();
        var renumbered = merged.Select(m =>
        {
            if (m.Speaker is not int s) return (int?)null;
            if (numbering.TryGetValue(s, out var n)) return n;
            numbering[s] = numbering.Count + 1;
            return numbering.Count;
        }).ToList();
        if (merged.Count == 0) throw new WhisperException(WhisperErrorKind.Empty);
        var result = new Dictionary<int, SpeakerVoice>();
        foreach (var (old, n) in numbering) if (offsetVoices.TryGetValue(old, out var v)) result[n] = v;
        return new TranscriptionResult(merged.Select(m => m.Segment).ToList(), renumbered, merged.Select(m => (int?)m.Channel).ToList(),
            duration, result, [], null);
    }

    /// <summary>辨識一段已經解碼的聲音（分聲道）；進度換算到整體的 from…from+span。回傳 null 表示被取消；沒有文字回傳空陣列</summary>
    List<TranscribedSegment>? TranscribeSamples(float[] samples, double from, double span, CancellationToken cancel)
    {
        var fast = options.Engine == TranscriptionOptions.EngineKind.Fast;
        Stage(fast ? L.T("轉錄（快速辨識）") : L.T("轉錄"));
        List<TranscribedSegment> segments;
        try
        {
            if (fast)
            {
                using var stream = new SampleStream(samples);
                segments = engines.Fast(stream, options.Language, p => Progress(from + p * span), cancel);
            }
            else
            {
                var control = new WhisperControl(p => Progress(from + p * span), cancel) { GpuDevice = options.GpuDevice, Glossary = options.Glossary };
                var prompt = WhisperRules.Prompt(options.Glossary, options.Language);
                segments = engines.WhisperSamples(samples, WhisperRules.Chunks(samples, options.ChunkSeconds), modelPath, prompt,
                    options.Language.WhisperCode(), control);
            }
        }
        catch (WhisperException e) when (e.Kind == WhisperErrorKind.Empty)
        {
            // 分聲道時某一邊沒人說話是正常的
            segments = [];
        }
        cancel.ThrowIfCancellationRequested();
        return ShouldContinue() ? segments : null;
    }

    /// <summary>說話者辨識；失敗不影響逐字稿，回傳全部沒有說話者。每位說話者的聲紋換成逐字稿上的編號</summary>
    (List<int?>, Dictionary<int, SpeakerVoice>, SpeakerRules.Quality?) Speakers(List<TranscribedSegment> segments, float[] samples, string source,
                                                                               Action<double> progress, CancellationToken cancel)
    {
        try
        {
            var output = engines.Diarize(samples, options.MinSpeakers, progress, cancel);
            var (speakers, voices) = Assign(output, segments, samples, source, cancel);
            return (speakers, voices, output.Quality);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error($"diarization failed: {e.GetType().Name}");
            return (segments.Select(_ => (int?)null).ToList(), [], null);
        }
    }

    /// <summary>短句再跟每位說話者比一次（R34、design-windows §9）；算不出來就照說話者辨識的結果。locked：使用者改過說話者的句子</summary>
    public static List<int?> Recheck(ISpeechEngines engines, IReadOnlyList<TranscribedSegment> segments, List<int?> speakers,
                                     IReadOnlyDictionary<int, SpeakerVoice> voices, float[] samples, IReadOnlySet<int>? locked, CancellationToken cancel)
    {
        try
        {
            var result = SpeakerRecheck.Refine(segments, speakers, voices.ToDictionary(p => p.Key, p => p.Value.Embedding),
                spans => engines.Embed(samples, spans, cancel), locked);
            Log.Info($"speaker recheck: {result.Checked} checked, {result.Changed} changed");
            return result.Speakers;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Error($"speaker recheck failed: {e.GetType().Name}");
            return speakers;
        }
    }
}

/// <summary>
/// Intel 顯示卡第一次正式轉錄前的檢查（R27 R4.8、design-windows §8、D138）：開頭最多 180 秒裡挑最大聲的 30 秒，
/// CPU、顯示卡各轉一次再判斷
/// </summary>
static class GpuCheckFlow
{
    /// <summary>用顯示卡（true）或 CPU 轉一段，回傳文字和轉錄花的秒數</summary>
    public delegate (string Text, double Seconds) Transcriber(float[] sample, bool useGpu);

    static int ScanSamples => (int)(GpuCheckRules.ScanSeconds * WhisperRules.SampleRate);

    /// <summary>從串流讀（正式轉錄）：回傳的串流先吐出讀過的開頭，正式轉錄照樣從頭</summary>
    public static IAudioStream Run(IAudioStream audio, IWhisperGpuCheck check, string gpuDevice, Transcriber transcribe)
    {
        if (!Ready(check, gpuDevice)) return audio;
        var head = new List<float>();
        audio.Fill(head, ScanSamples);
        var samples = head.ToArray();
        Check(samples, check, transcribe);
        return new ReplayStream(samples, audio);
    }

    /// <summary>已經解碼好的整段（分聲道轉錄）</summary>
    public static void Run(float[] samples, IWhisperGpuCheck check, string gpuDevice, Transcriber transcribe)
    {
        if (Ready(check, gpuDevice)) Check(samples.AsSpan(0, Math.Min(samples.Length, ScanSamples)), check, transcribe);
    }

    /// <summary>要檢查、而且 whisper 找得到顯示卡；驅動沒有 Vulkan 裝置（或太舊）時本來就只能用 CPU，直接記成沒通過</summary>
    static bool Ready(IWhisperGpuCheck check, string gpuDevice)
    {
        if (!check.CheckPending) return false;
        if (gpuDevice.Length > 0) return true;
        check.FinishCheck(GpuCheckRules.Verdict.Cpu);
        Log.Info("gpu check: cpu (no gpu device)");
        return false;
    }

    static void Check(ReadOnlySpan<float> head, IWhisperGpuCheck check, Transcriber transcribe)
    {
        var rate = (int)WhisperRules.SampleRate;
        var window = (int)(GpuCheckRules.SampleSeconds * rate);
        var start = GpuCheckRules.LoudestWindow(head, window, (int)(GpuCheckRules.StepSeconds * rate));
        var sample = head.Slice(start, Math.Min(window, head.Length - start)).ToArray();
        // 判斷不了、取消、CPU 那次出錯都清回還沒檢查（finally），下一場再試；只有顯示卡那次出錯才算沒通過
        var verdict = GpuCheckRules.Verdict.Inconclusive;
        check.BeginCheck();
        try
        {
            // CPU 先：電腦還沒熱起來時量 CPU，對顯示卡偏保守。CPU 出錯是 whisper 本身的問題（例如模型壞了），照原樣丟出
            var cpu = transcribe(sample, false);
            (string Text, double Seconds) gpu;
            try { gpu = transcribe(sample, true); }
            catch (Exception e) when (e is not OperationCanceledException and not WhisperException { Kind: WhisperErrorKind.Cancelled })
            {
                // 顯示卡那次載入失敗、算失敗，或驅動丟出別的例外：沒通過，這一場接著用 CPU 轉
                verdict = GpuCheckRules.Verdict.Cpu;
                Log.Error($"gpu check: cpu (gpu failed: {(e is ILogSummary summary ? summary.LogSummary : e.GetType().Name)})");
                return;
            }
            verdict = GpuCheckRules.Decide(gpu.Text, cpu.Text, gpu.Seconds, cpu.Seconds);
            Log.Info($"gpu check: {verdict.ToString().ToLowerInvariant()} similarity={GpuCheckRules.TextSimilarity(gpu.Text, cpu.Text):F2} "
                + $"gpu={gpu.Seconds:F1}s cpu={cpu.Seconds:F1}s");
        }
        finally { check.FinishCheck(verdict); }
    }
}

/// <summary>先吐出已經讀過的取樣，再接著讀原本的串流（顯示卡檢查讀過的開頭，R4.8）</summary>
sealed class ReplayStream(float[] head, IAudioStream inner) : IAudioStream
{
    int position;
    public int EstimatedCount => inner.EstimatedCount;
    public bool Finished => position >= head.Length && inner.Finished;

    public void Fill(List<float> buffer, int count)
    {
        if (position < head.Length)
        {
            var take = Math.Min(head.Length - position, Math.Max(count - buffer.Count, 0));
            buffer.AddRange(head.AsSpan(position, take));
            position += take;
        }
        if (position >= head.Length && buffer.Count < count) inner.Fill(buffer, count);
    }

    public void Dispose() => inner.Dispose();
}

/// <summary>記下讀了多少取樣（快速辨識的錄音長度；檔案標頭的長度只是估計）</summary>
sealed class CountingStream(IAudioStream inner) : IAudioStream
{
    public long Count { get; private set; }
    public int EstimatedCount => inner.EstimatedCount;
    public bool Finished => inner.Finished;

    public void Fill(List<float> buffer, int count)
    {
        var before = buffer.Count;
        inner.Fill(buffer, count);
        Count += buffer.Count - before;
    }

    public void Dispose() => inner.Dispose();
}

/// <summary>已經解碼的聲音當成依序讀的來源（分聲道的快速辨識）</summary>
sealed class SampleStream(float[] samples) : IAudioStream
{
    int position;
    public int EstimatedCount => samples.Length;
    public bool Finished => position >= samples.Length;

    public void Fill(List<float> buffer, int count)
    {
        var take = Math.Min(samples.Length - position, Math.Max(0, count - buffer.Count));
        buffer.AddRange(samples.AsSpan(position, take));
        position += take;
    }

    public void Dispose() { }
}

/// <summary>
/// 正式轉錄前用整場確認語言（M§138.3、R166.3；同 Mac 的 LanguageDetector.wholeFile）：錄音平均分成 5 段，每段從開頭起跟錄音時一樣收集
/// 第一個湊滿的片段（<see cref="LanguageCollector"/>，最多看 60 秒），湊到 3 段以上才判斷，回傳各段機率的平均；湊不到回 null。
/// Windows 的解碼器不能跳著讀，從頭依序讀過去（只有那 5 段附近交給偵測）
/// </summary>
public static class LanguageCheck
{
    public static Dictionary<MeetingLanguage, double>? WholeFile(IAudioStream stream, Func<float[], Dictionary<MeetingLanguage, double>> detect)
    {
        var rate = (long)WhisperRules.SampleRate;
        long part = stream.EstimatedCount / 5;
        if (part <= 0) return null;
        var windows = new List<float[]>();
        var buffer = new List<float>();
        long position = 0;
        var index = -1;
        LanguageCollector? collector = null;
        float[]? found = null;
        while (true)
        {
            buffer.Clear();
            stream.Fill(buffer, (int)rate);
            if (buffer.Count == 0) break;
            var offset = 0;
            while (offset < buffer.Count)
            {
                var at = position + offset;
                var current = (int)Math.Min(4, at / part);
                if (current != index)
                {
                    if (found is not null) windows.Add(found);
                    (found, index) = (null, current);
                    collector = new LanguageCollector(samples => found = samples);
                }
                var end = current == 4 ? long.MaxValue : (current + 1) * part;
                var take = (int)Math.Min(Math.Min(1600, buffer.Count - offset), end - at);
                if (found is null && at - current * part < 60 * rate)
                    collector!.Feed(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(buffer).Slice(offset, take));
                offset += take;
            }
            position += buffer.Count;
            if (stream.Finished) break;
        }
        if (found is not null) windows.Add(found);
        if (windows.Count < 3) return null;
        var sums = new Dictionary<MeetingLanguage, double>();
        foreach (var window in windows)
            foreach (var (language, value) in detect(window)) sums[language] = sums.GetValueOrDefault(language) + value;
        return sums.Count == 0 ? null : sums.ToDictionary(p => p.Key, p => p.Value / windows.Count);
    }
}
