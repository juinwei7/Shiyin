using System.Runtime.InteropServices;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>
/// 模型的下載、續傳、驗證（M§7、§18.2、R10.3；design-windows §8、§9）。轉錄模型跟 Mac 同一份網址和 SHA-256；
/// Windows 另外有快速辨識（SenseVoice＋VAD）和說話者辨識（sherpa-onnx）的模型。一個模型可以有好幾個檔案，全部下載、驗證過才算裝好。
/// 下載中的檔案是 models\.&lt;檔名&gt;.part，暫停、中斷後用 HTTP Range 接著下載
/// </summary>
public sealed class ModelStore
{
    /// <summary>Qwen：Qwen3-ASR 的兩個模型檔加 llama.cpp 的執行檔（design-windows §8.4）；QwenCuda：NVIDIA 用的 llama.cpp CUDA 版；
    /// GpuVulkan、QwenVulkan：AMD 用的 whisper、llama.cpp Vulkan 版（R27 R4.7、D127）</summary>
    public enum Model { Breeze, Japanese, LanguageDetection, FastRecognition, Diarization, GpuCuda, Qwen, QwenCuda, GpuVulkan, QwenVulkan }

    /// <summary>壓縮檔裡要解出來的檔案：壓縮檔裡的路徑、解到哪裡（models 底下）、大小</summary>
    public sealed record ArchiveEntry(string Entry, string Path, long Size);

    /// <summary>Extract 不是 null 時是壓縮檔：驗證後解出這些檔案、刪掉壓縮檔，解出來的都在才算裝好</summary>
    public sealed record ModelFile(string Path, string Url, long Size, string Sha256, IReadOnlyList<ArchiveEntry>? Extract = null);

    /// <summary>Folder：這個模型自己的資料夾（models 底下），刪除時整個刪掉（裡面可能有拾音另外放的檔案）</summary>
    public sealed record ModelInfo(string Name, IReadOnlyList<ModelFile> Files, string? Folder = null)
    {
        public long Size => Files.Sum(f => f.Size);
    }

    public abstract record State
    {
        public sealed record Missing : State;
        public sealed record Downloading(long Received, long Total) : State;
        public sealed record Paused(long Received, long Total) : State;
        public sealed record Verifying : State;
        public sealed record Installed : State;
        public sealed record Failed(string Message) : State;

        public bool IsBusy => this is Downloading or Verifying;
    }

    const string HuggingFace = "https://huggingface.co";

    /// <summary>社群轉檔的 Breeze ASR 25 GGML q8_0，固定 commit（同 Mac 的 ModelStore.breeze）</summary>
    public static readonly ModelInfo Breeze = new(L.T("Breeze ASR 25（q8_0）"), [new("breeze-asr-25-q8_0.bin",
        $"{HuggingFace}/shdennlin/breeze-asr-25-ggml/resolve/36c726093efe1760d1dd39c3cfe8b6a7282437d1/ggml-breeze-asr-25-q8_0.bin",
        1_656_129_691, "d4b187c40ffbf1f620734b77821e2ca8a97c8ecf5754d02b2a175069348cafcf")]);

    public static readonly ModelInfo Japanese = new(L.F("%@轉錄模型 Whisper large-v3-turbo（q5_0）", MeetingLanguages.UiNames("turbo")), [new("ggml-large-v3-turbo-q5_0.bin",
        $"{HuggingFace}/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-large-v3-turbo-q5_0.bin",
        574_041_195, "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2")]);

    public static readonly ModelInfo LanguageDetection = new(L.T("語言偵測模型 Whisper base（q5_1）"), [new("ggml-base-q5_1.bin",
        $"{HuggingFace}/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base-q5_1.bin",
        59_707_625, "422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898")]);

    /// <summary>快速辨識、即時逐字稿：SenseVoice-Small int8（FunASR Model License，原版 2024-07-17，D61）＋ Silero VAD（MIT），design-windows §7、§8</summary>
    public static readonly ModelInfo FastRecognition = new(L.T("快速辨識模型 SenseVoice"), [
        new("sensevoice/model.int8.onnx",
            $"{HuggingFace}/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/2365baeacb507f821a0c8120fcee3d484dba7a07/model.int8.onnx",
            239_233_841, "c71f0ce00bec95b07744e116345e33d8cbbe08cef896382cf907bf4b51a2cd51"),
        new("sensevoice/tokens.txt",
            $"{HuggingFace}/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/2365baeacb507f821a0c8120fcee3d484dba7a07/tokens.txt",
            315_894, "f449eb28dc567533d7fa59be34e2abca8784f771850c78a47fb731a31429a1dc"),
        new("vad/silero_vad.onnx", "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx",
            643_854, "9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6"),
    ]);

    /// <summary>說話者辨識：pyannote segmentation-3.0（MIT）＋聲紋嵌入（design-windows §9、D47、D58）</summary>
    public static readonly ModelInfo Diarization = new(L.T("說話者辨識模型"), [
        new("diarization/segmentation.onnx",
            $"{HuggingFace}/csukuangfj/sherpa-onnx-pyannote-segmentation-3-0/resolve/9403a6902bb58e3d5ae8c7e77c3422de279db2e0/model.onnx",
            5_992_913, "220ad67ca923bef2fa91f2390c786097bf305bceb5e261d4af67b38e938e1079"),
        // 3D-Speaker ERes2Net base（Apache-2.0）：中文會議分得開（D58）
        new("diarization/embedding.onnx",
            $"{HuggingFace}/csukuangfj/speaker-embedding-models/resolve/0743f301363dec56491a490f6d6cbc9d67f9a3bf/3dspeaker_speech_eres2net_base_sv_zh-cn_3dspeaker_16k.onnx",
            39_593_761, "1a331345f04805badbb495c775a6ddffcdd1a732567d5ec8b3d5749e3c7a5e4b"),
    ]);

    // 要在 GpuCuda 之前宣告：靜態欄位照順序初始化
    static readonly (string Name, long Size)[] CudaFiles =
    [
        ("whisper.dll", 1_312_256), ("ggml.dll", 60_928), ("ggml-base.dll", 677_376), ("ggml-cuda.dll", 569_981_440),
        ("ggml-cpu-alderlake.dll", 1_004_544), ("ggml-cpu-cannonlake.dll", 1_047_040), ("ggml-cpu-cascadelake.dll", 1_045_504),
        ("ggml-cpu-haswell.dll", 1_005_568), ("ggml-cpu-icelake.dll", 1_045_504), ("ggml-cpu-sandybridge.dll", 1_001_472),
        ("ggml-cpu-skylakex.dll", 1_047_040), ("ggml-cpu-sse42.dll", 838_656), ("ggml-cpu-x64.dll", 839_168),
        ("cudart64_12.dll", 553_984), ("cublas64_12.dll", 100_033_536), ("cublasLt64_12.dll", 473_551_360),
    ];

    /// <summary>
    /// NVIDIA 顯示卡加速（R27 R4.6、design-windows §8、D64）：whisper.cpp 官方同一版（b5454）的 CUDA 12.4 版，只解出 whisper 要的 DLL（約 1.1 GB）。
    /// 整套 whisper 都用這裡的（同一次建置的 ggml 才能搭配 ggml-cuda）
    /// </summary>
    public static readonly ModelInfo GpuCuda = new(L.T("NVIDIA 顯示卡加速（CUDA）"), [new("gpu-cuda12/whisper-cuda.zip",
        "https://github.com/ggml-org/whisper.cpp/releases/download/b5454/whisper-bin-win-cuda-12.4.0-x64.zip",
        684_913_404, "afef0b881c500958921c3f5523b50e59ee2ec9b6f5cbd25b324c51ed308a957a",
        [.. CudaFiles.Select(f => new ArchiveEntry("Release/" + f.Name, "gpu-cuda12/" + f.Name, f.Size))])], Folder: "gpu-cuda12");

    // 要在 GpuVulkan 之前宣告。zip 裡另外有 parakeet.dll，whisper 用不到，不解出來
    static readonly (string Name, long Size)[] VulkanFiles =
    [
        ("whisper.dll", 1_930_752), ("ggml.dll", 178_176), ("ggml-base.dll", 892_928), ("ggml-vulkan.dll", 45_598_720),
        ("ggml-cpu-alderlake.dll", 1_184_256), ("ggml-cpu-cannonlake.dll", 1_224_192), ("ggml-cpu-cascadelake.dll", 1_235_968),
        ("ggml-cpu-haswell.dll", 1_185_280), ("ggml-cpu-icelake.dll", 1_235_968), ("ggml-cpu-sandybridge.dll", 1_200_640),
        ("ggml-cpu-skylakex.dll", 1_224_192), ("ggml-cpu-sse42.dll", 1_037_824), ("ggml-cpu-x64.dll", 1_042_432),
    ];

    /// <summary>
    /// AMD、Intel 顯示卡加速（R27 R4.7、R4.8、design-windows §8、D127、D138）：拾音自己在 CI 用同一個 commit 建的 whisper Vulkan 版（windows-gpu-pack.yml），
    /// 放在 GitHub 的 prerelease（官網、Windows 的檢查更新都跳過 prerelease）。整套 whisper 都用這裡的，shim 用安裝資料夾的（同 CUDA）
    /// </summary>
    public static readonly ModelInfo GpuVulkan = new(L.T("AMD、Intel 顯示卡加速（Vulkan）"), [new("gpu-vulkan/whisper-vulkan.zip",
        "https://github.com/juinwei7/Shiyin/releases/download/win-gpu-vulkan-b5454/whisper-vulkan-x64.zip",
        19_779_448, "34e2f79a224f0b9f0edcaaca442732246230f2556435743761fad167490621af", [.. VulkanFiles.Select(f => new ArchiveEntry(f.Name, "gpu-vulkan/" + f.Name, f.Size))])], Folder: "gpu-vulkan");

    // MARK: Qwen3-ASR（R43.9、design-windows §8.4、D95）：模型同 Mac，執行檔是 llama.cpp 官方 b11840 的 Windows 版

    const string LlamaRelease = "https://github.com/ggml-org/llama.cpp/releases/download/b11840";
    const string QwenRepo = $"{HuggingFace}/ggml-org/Qwen3-ASR-1.7B-GGUF/resolve/36a678687ba7d07a74ca70ccb0e36902e005fb80";

    /// <summary>x64 CPU 版 zip 裡 llama-server 要的檔案（ggml-cpu-* 執行時依 CPU 指令集選一個）</summary>
    static readonly (string Name, long Size)[] LlamaX64 =
    [
        ("llama-server.exe", 9_216), ("llama-server-impl.dll", 9_679_360), ("llama-common.dll", 8_222_208), ("llama.dll", 3_609_600),
        ("mtmd.dll", 1_932_288), ("ggml.dll", 78_848), ("ggml-base.dll", 805_888), ("libomp.dll", 768_000),
        ("ggml-cpu-alderlake.dll", 1_419_264), ("ggml-cpu-cannonlake.dll", 1_613_824), ("ggml-cpu-cascadelake.dll", 1_587_200),
        ("ggml-cpu-cooperlake.dll", 1_596_416), ("ggml-cpu-haswell.dll", 1_424_384), ("ggml-cpu-icelake.dll", 1_593_344),
        ("ggml-cpu-ivybridge.dll", 1_305_600), ("ggml-cpu-piledriver.dll", 1_298_432), ("ggml-cpu-sandybridge.dll", 1_294_848),
        ("ggml-cpu-sapphirerapids.dll", 1_873_408), ("ggml-cpu-skylakex.dll", 1_607_168), ("ggml-cpu-sse42.dll", 920_576),
        ("ggml-cpu-x64.dll", 913_920), ("ggml-cpu-zen4.dll", 1_603_072),
    ];

    static readonly (string Name, long Size)[] LlamaArm64 =
    [
        ("llama-server.exe", 9_728), ("llama-server-impl.dll", 8_848_384), ("llama-common.dll", 7_265_280), ("llama.dll", 3_159_040),
        ("mtmd.dll", 1_596_416), ("ggml.dll", 69_120), ("ggml-base.dll", 668_672), ("ggml-cpu.dll", 823_296), ("libomp.dll", 764_928),
    ];

    /// <summary>CUDA 12.4 版：整套 ggml 用同一次建置的；cudart、cublas 用 whisper 的 gpu-cuda12 那一份（子程序的 PATH）</summary>
    static readonly (string Name, long Size)[] LlamaCuda =
    [
        ("ggml-cuda.dll", 577_741_824), .. LlamaX64,
    ];

    /// <summary>Vulkan 版（AMD，R4.7）：ggml-vulkan 加上跟 CPU 版一樣的檔案（大小也一樣）；Vulkan 的執行階段是顯示卡驅動附的</summary>
    static readonly (string Name, long Size)[] LlamaVulkan =
    [
        ("ggml-vulkan.dll", 41_530_368), .. LlamaX64,
    ];

    static IReadOnlyList<ArchiveEntry> Entries((string Name, long Size)[] files, string folder) =>
        [.. files.Select(f => new ArchiveEntry(f.Name, folder + "/" + f.Name, f.Size))];

    static readonly bool Arm64 = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    /// <summary>Qwen3-ASR 1.7B q8_0 和它的音訊編碼器（llama.cpp 官方轉檔，固定 commit，同 Mac 的 ModelStore.qwen／qwenEncoder），
    /// 加 llama.cpp 的執行檔（依架構）；三個一起下載、一起算裝好、一起刪</summary>
    public static readonly ModelInfo Qwen = new(L.T("Qwen3-ASR 1.7B（q8_0）"), [
        new("qwen3-asr-1.7b-q8_0.gguf", $"{QwenRepo}/Qwen3-ASR-1.7B-Q8_0.gguf",
            2_165_034_944, "58e22d0532d4eacaf034cfac17a6fed159f37c41390c710186783be439d1fc57"),
        new("qwen3-asr-1.7b-mmproj-q8_0.gguf", $"{QwenRepo}/mmproj-Qwen3-ASR-1.7B-Q8_0.gguf",
            355_709_344, "46c1d533af3f354ceb37ce855dbceff7da7fa7cf1e6a523df3b13440bd164c0d"),
        Arm64
            ? new("qwen-runtime/llama-cpu.zip", $"{LlamaRelease}/llama-b11840-bin-win-cpu-arm64.zip",
                12_781_980, "9bfdb90329cd190c8286e5e53ed74391f8455c7cf7a6370725817440dd7ff085", Entries(LlamaArm64, "qwen-runtime"))
            : new("qwen-runtime/llama-cpu.zip", $"{LlamaRelease}/llama-b11840-bin-win-cpu-x64.zip",
                24_156_518, "f805935dec8a6f527bf3d587419865c1cf486ba6a430dc0381ca97aedf0da034", Entries(LlamaX64, "qwen-runtime")),
    ], Folder: "qwen-runtime");

    public static readonly ModelInfo QwenCuda = new(L.T("Qwen3-ASR 的 NVIDIA 顯示卡加速（CUDA）"), [
        new("qwen-runtime-cuda/llama-cuda.zip", $"{LlamaRelease}/llama-b11840-bin-win-cuda-12.4-x64.zip",
            272_406_409, "519357996dfae171eee635cfbe9b4ca0c21bdfd85a59356b593578b41c1a2d0f", Entries(LlamaCuda, "qwen-runtime-cuda")),
    ], Folder: "qwen-runtime-cuda");

    public static readonly ModelInfo QwenVulkan = new(L.T("Qwen3-ASR 的 AMD 顯示卡加速（Vulkan）"), [
        new("qwen-runtime-vulkan/llama-vulkan.zip", $"{LlamaRelease}/llama-b11840-bin-win-vulkan-x64.zip",
            36_956_784, "406c827d9cb6f968eafeabdfb6bca5a2c3c3a20722f6b8d4f0714fcba303a492", Entries(LlamaVulkan, "qwen-runtime-vulkan")),
    ], Folder: "qwen-runtime-vulkan");

    /// <summary>llama-server 在哪：CUDA 版（有裝、有 NVIDIA）、Vulkan 版（有裝、有 AMD）或 CPU 版</summary>
    public const string QwenServerPath = "qwen-runtime/llama-server.exe";
    public const string QwenCudaServerPath = "qwen-runtime-cuda/llama-server.exe";
    public const string QwenVulkanServerPath = "qwen-runtime-vulkan/llama-server.exe";
    public const string CudaRuntimePath = "gpu-cuda12";

    public static ModelInfo Info(Model model) => model switch
    {
        Model.Breeze => Breeze,
        Model.GpuCuda => GpuCuda,
        Model.Qwen => Qwen,
        Model.QwenCuda => QwenCuda,
        Model.GpuVulkan => GpuVulkan,
        Model.QwenVulkan => QwenVulkan,
        Model.Japanese => Japanese,
        Model.LanguageDetection => LanguageDetection,
        Model.FastRecognition => FastRecognition,
        _ => Diarization,
    };

    /// <summary>whisper 這條路用的模型：large-v3-turbo（日文、韓文…）或 Breeze，不看引擎設定</summary>
    public static Model Transcription(MeetingLanguage language) => language.UsesTurbo() ? Model.Japanese : Model.Breeze;

    /// <summary>
    /// 正式轉錄用哪個模型（M§32.3、§41.3）：語言檔的 transcription.model；engineSetting 的語言（中文、英文）
    /// 依設定的引擎（transcriptionEngine：breeze、qwen、system）用 Breeze 或 Qwen。Japanese 就是 large-v3-turbo（日文以外的語言也用）
    /// </summary>
    public static Model Transcription(MeetingLanguage language, string engine)
    {
        var t = language.Profile.Transcription;
        return t.Model switch
        {
            "turbo" => Model.Japanese,
            "qwen" => Model.Qwen,
            _ => t.EngineSetting && t.Qwen is not null && engine == "qwen" ? Model.Qwen : Model.Breeze,
        };
    }

    /// <summary>Qwen 還沒下載好時能不能先用 Breeze（R43.7）：只有自己選了 Qwen 的中文、英文；固定用 Qwen 的語言（粵語）先用快速辨識（M§41.3）</summary>
    public static bool BreezeStandsInForQwen(MeetingLanguage language) => language.Profile.Transcription.EngineSetting;

    readonly string root;
    readonly HttpClient http;
    readonly object gate = new();
    readonly Dictionary<Model, State> states = [];
    readonly Dictionary<Model, CancellationTokenSource> tasks = [];
    /// <summary>下載速度的紀錄（R159、M§134.2）：Start 清掉、Progress 記一筆</summary>
    readonly Dictionary<Model, DownloadRate> rates = [];
    /// <summary>每個模型最近一次的下載：暫停後馬上再開始時，等上一次真的停了（還在寫 .part）再接著下載</summary>
    readonly Dictionary<Model, Task> downloads = [];

    /// <summary>某個模型的狀態變了；下載中約每 0.25 秒一次。在背景執行緒觸發</summary>
    public event Action<Model>? Changed;
    /// <summary>某個模型裝好了（工作佇列收到後馬上再找工作）</summary>
    public event Action<Model>? Installed;

    /// <summary>DEBUG 的 modelurl：改從別的網址下載，測下載出錯（同 Mac）。只用在只有一個檔案的模型</summary>
    public Dictionary<Model, string> DebugUrls { get; } = [];

    /// <summary>下載來源（R157、M§132）：ModelSource.HuggingFace 或 Mirror。App 接上設定；每個檔案送出要求前讀一次</summary>
    public Func<string> Source { get; set; } = () => ModelSource.HuggingFace;

    volatile bool connectivityFailed;
    /// <summary>
    /// 最近一次下載失敗是連不上主機（ModelSource.IsConnectivityError，M§132.4）：失敗時照錯誤種類設，有模型下載成功、換來源時清掉。
    /// 設定頁用它決定要不要提示改用鏡像（ModelSource.SuggestsMirror）
    /// </summary>
    public bool ConnectivityFailed => connectivityFailed;

    readonly IReadOnlyDictionary<Model, ModelInfo>? catalog;

    /// <summary>catalog：測試換成小檔案；平常用上面固定的網址和 SHA-256</summary>
    public ModelStore(string modelsDirectory, HttpClient http, IReadOnlyDictionary<Model, ModelInfo>? catalog = null)
    {
        root = modelsDirectory;
        this.http = http;
        this.catalog = catalog;
        Refresh();
    }

    public ModelInfo InfoOf(Model model) => catalog?.GetValueOrDefault(model) ?? Info(model);

    public string PathOf(ModelFile file) => PathIn(file.Path);
    /// <summary>models 資料夾裡的路徑（用 / 分隔）</summary>
    public string PathIn(string relative) => System.IO.Path.Combine(root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
    public string PathOf(Model model) => PathOf(InfoOf(model).Files[0]);
    public string Directory(Model model) => System.IO.Path.GetDirectoryName(PathOf(model))!;
    string PartPath(ModelFile file) => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PathOf(file))!, "." + System.IO.Path.GetFileName(file.Path) + ".part");

    public State StateOf(Model model) { lock (gate) return states.GetValueOrDefault(model) ?? new State.Missing(); }
    public bool IsInstalled(Model model) => StateOf(model) is State.Installed;
    /// <summary>只是下載的進度往前（主視窗只重畫側欄底部的進度條）；其他的變化（開始、暫停、驗證、裝好、失敗、刪掉）畫面別的地方也會跟著變</summary>
    public static bool IsProgressOnly(State? before, State after) => before is State.Downloading && after is State.Downloading;
    public bool HasTranscriptionModel(MeetingLanguage language) => IsInstalled(Transcription(language));
    public bool HasTranscriptionModel(MeetingLanguage language, string engine) => IsInstalled(Transcription(language, engine));

    /// <summary>從檔案重新判斷每個模型的狀態（下載中、驗證中的不動；失敗的保留訊息，使用者按「繼續下載」才重來）</summary>
    public void Refresh()
    {
        foreach (var model in Enum.GetValues<Model>())
        {
            lock (gate)
            {
                var current = states.GetValueOrDefault(model);
                if (current?.IsBusy == true) continue;
                var info = InfoOf(model);
                if (info.Files.All(IsDone))
                    states[model] = new State.Installed();
                else if (info.Files.Any(f => File.Exists(PartPath(f))))
                    states[model] = new State.Paused(Received(info), info.Size);
                else if (current is not State.Failed)
                    states[model] = new State.Missing();
            }
        }
    }

    /// <summary>這個檔案裝好了：一般的檔案大小對；壓縮檔是解出來的檔案都在、大小對</summary>
    bool IsDone(ModelFile file) => file.Extract is { } entries
        ? entries.All(e => new FileInfo(PathIn(e.Path)) is { Exists: true } fi && fi.Length == e.Size)
        : new FileInfo(PathOf(file)) is { Exists: true } done && done.Length == file.Size;

    long Received(ModelInfo info) => info.Files.Sum(f =>
        IsDone(f) ? f.Size : new FileInfo(PartPath(f)) is { Exists: true } part ? part.Length : 0);

    void Set(Model model, State state)
    {
        lock (gate) states[model] = state;
        Changed?.Invoke(model);
    }

    // MARK: 下載

    public void Start(Model model)
    {
        CancellationTokenSource cts;
        lock (gate)
        {
            var state = StateOf(model);
            if (state.IsBusy || state is State.Installed) return;
            cts = new CancellationTokenSource();
            tasks[model] = cts;
            rates[model] = new DownloadRate();
        }
        var info = InfoOf(model);
        Set(model, new State.Downloading(Received(info), info.Size));
        Log.Info($"model download started: {model} source={ModelSource.Parse(Source())}");
        lock (gate)
        {
            var previous = downloads.GetValueOrDefault(model) ?? Task.CompletedTask;
            downloads[model] = Task.Run(async () =>
            {
                try { await previous; } catch { }
                await Download(model, info, cts.Token);
            });
        }
    }

    /// <summary>目前這個模型的下載（測試等它停下來用）</summary>
    internal Task Pending(Model model) { lock (gate) return downloads.GetValueOrDefault(model) ?? Task.CompletedTask; }

    /// <summary>需要時自動下載（日文會議第一次轉錄）：只在還沒下載過時開始，使用者暫停或下載失敗就不自動重來</summary>
    public void AutoStart(Model model)
    {
        if (StateOf(model) is State.Missing) Start(model);
    }

    public void Pause(Model model)
    {
        CancellationTokenSource? cts;
        lock (gate)
        {
            if (StateOf(model) is not State.Downloading || !tasks.Remove(model, out cts)) return;
        }
        cts.Cancel();
        var info = InfoOf(model);
        Set(model, new State.Paused(Received(info), info.Size));
    }

    /// <summary>
    /// 換了下載來源（R157.3、M§132.2）：下載中的取消、用新的來源接著下載；失敗的重新開始；暫停的維持暫停（之後按「繼續下載」用新的來源）。
    /// .part 留著，用 Range 從新的來源接著下載（同一個 commit 的同一個檔，最後照樣驗證）。已經下載好的、沒下載過的不動；
    /// 剩下的檔案都不在 Hugging Face 上的（GitHub 的元件）換來源也一樣，不動。最近一次連不上的紀錄清掉
    /// </summary>
    public void SourceChanged()
    {
        connectivityFailed = false;
        foreach (var model in Enum.GetValues<Model>())
        {
            var info = InfoOf(model);
            if (!info.Files.Any(f => !IsDone(f) && ModelSource.Mirrored(f.Url))) continue;
            switch (StateOf(model))
            {
                case State.Downloading:
                    CancellationTokenSource? cts;
                    lock (gate)
                    {
                        if (StateOf(model) is not State.Downloading || !tasks.Remove(model, out cts)) continue;
                        // 先換成暫停（不發事件），Start 才會再開始；舊的下載停下來之前新的會等它（downloads）
                        states[model] = new State.Paused(Received(info), info.Size);
                    }
                    cts.Cancel();
                    Start(model);
                    break;
                case State.Failed:
                    Start(model);
                    break;
            }
        }
    }

    public void Delete(Model model)
    {
        CancellationTokenSource? cts;
        lock (gate) tasks.Remove(model, out cts);
        cts?.Cancel();
        var info = InfoOf(model);
        foreach (var file in info.Files)
        {
            TryDelete(PathOf(file));
            TryDelete(PartPath(file));
            foreach (var entry in file.Extract ?? []) TryDelete(PathIn(entry.Path));
        }
        if (info.Folder is { } folder)
        {
            try { System.IO.Directory.Delete(PathIn(folder), recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error($"model folder delete failed: {e.GetType().Name}"); }
        }
        Set(model, new State.Missing());
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    async Task Download(Model model, ModelInfo info, CancellationToken cancel)
    {
        try
        {
            var before = 0L;
            foreach (var file in info.Files)
            {
                var path = PathOf(file);
                if (IsDone(file))
                {
                    before += file.Size;
                    continue;
                }
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                // 目錄（file.Url）是官方的網址，送出要求前才換成選的來源（R157、M§132.2）
                var url = DebugUrls.TryGetValue(model, out var custom) && info.Files.Count == 1 ? custom : ModelSource.Url(file.Url, Source());
                await DownloadFile(model, info, file, url, before, cancel);
                // 暫停、刪除之後不能再改狀態（暫停時剛好下載完的檔案留著 .part，下次直接驗證）
                cancel.ThrowIfCancellationRequested();
                Progress(model, new State.Verifying(), cancel);
                var part = PartPath(file);
                if (await Sha256(part, cancel) != file.Sha256)
                {
                    TryDelete(part);
                    Finish(model, new State.Failed(L.T("下載的模型檔驗證失敗（SHA-256 不符），請重新下載")));
                    return;
                }
                cancel.ThrowIfCancellationRequested();
                if (file.Extract is { } entries)
                {
                    await Task.Run(() => Extract(part, entries, cancel), cancel);
                    TryDelete(part);
                }
                else File.Move(part, path, overwrite: true);
                before += file.Size;
                Progress(model, new State.Downloading(before, info.Size), cancel);
            }
            cancel.ThrowIfCancellationRequested();
            connectivityFailed = false;
            Finish(model, new State.Installed());
            Log.Info($"model installed: {model}");
            Installed?.Invoke(model);
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            // 暫停、刪除或換來源，狀態已經設好（取消之後才冒出來的錯也一樣，不能蓋掉狀態、拿掉下一次下載的 token）
        }
        catch (ModelDownloadException e)
        {
            connectivityFailed = false;
            Finish(model, new State.Failed(e.Message));
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            connectivityFailed = ModelSource.IsConnectivityError(e);
            // 系統的錯誤說明本身可能已經有句號
            var reason = e.Message.TrimEnd('。', '.', ' ');
            var resumable = InfoOf(model).Files.Any(f => File.Exists(PartPath(f)));
            Finish(model, new State.Failed(resumable
                ? L.F("下載中斷：%@。按「繼續下載」會從中斷的地方接著下載", reason)
                : L.F("下載中斷：%@。按「繼續下載」會重新下載", reason)));
        }
    }

    /// <summary>從壓縮檔解出指定的檔案：先寫成 .part，大小對了才換上</summary>
    void Extract(string archive, IReadOnlyList<ArchiveEntry> entries, CancellationToken cancel)
    {
        using var zip = ZipFile.OpenRead(archive);
        foreach (var e in entries)
        {
            cancel.ThrowIfCancellationRequested();
            var entry = zip.GetEntry(e.Entry) ?? throw new ModelDownloadException(L.T("下載的壓縮檔裡少了需要的檔案，請重新下載"));
            var target = PathIn(e.Path);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            var temp = target + ".part";
            entry.ExtractToFile(temp, overwrite: true);
            if (new FileInfo(temp).Length != e.Size)
            {
                TryDelete(temp);
                throw new ModelDownloadException(L.T("下載的壓縮檔裡少了需要的檔案，請重新下載"));
            }
            File.Move(temp, target, overwrite: true);
        }
    }

    /// <summary>
    /// 下載中改狀態：這個下載還是目前那一個才改。暫停、換來源先拿掉 token 再取消，舊的下載在取消前可能還會回報一次，
    /// 不能蓋掉暫停的狀態，也不能讓 Start 以為還在下載、不開始新的（code review，R157.3）
    /// </summary>
    void Progress(Model model, State state, CancellationToken cancel)
    {
        lock (gate)
        {
            if (!tasks.TryGetValue(model, out var current) || current.Token != cancel) return;
            states[model] = state;
            if (state is State.Downloading d) rates.GetValueOrDefault(model)?.Record(d.Received, DownloadRate.Now());
        }
        Changed?.Invoke(model);
    }

    /// <summary>下載中的速度（每秒位元組，R159）：還算不出來、不在下載時 null</summary>
    public double? Speed(Model model)
    {
        lock (gate)
            return StateOf(model) is State.Downloading && rates.TryGetValue(model, out var rate) ? rate.BytesPerSecond(DownloadRate.Now()) : null;
    }

    void Finish(Model model, State state)
    {
        lock (gate) tasks.Remove(model);
        Set(model, state);
    }

    sealed class ModelDownloadException(string message) : Exception(message);

    async Task DownloadFile(Model model, ModelInfo info, ModelFile file, string url, long before, CancellationToken cancel)
    {
        var part = PartPath(file);
        var existing = new FileInfo(part) is { Exists: true } fi ? fi.Length : 0;
        if (existing > file.Size) { TryDelete(part); existing = 0; }
        if (existing == file.Size) return;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // 留下的 .part 跟伺服器上的檔案對不起來：從頭下載
            TryDelete(part);
            await DownloadFile(model, info, file, url, before, cancel);
            return;
        }
        // 伺服器回傳錯誤頁（404、500…）不要拿去驗 SHA-256（會誤報成檔案損壞）
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent))
        {
            TryDelete(part);
            throw new ModelDownloadException(L.F("下載失敗：伺服器回傳 HTTP %lld，請稍後再試", (int)response.StatusCode));
        }
        // 伺服器不支援續傳（回 200）就從頭寫
        var append = response.StatusCode == HttpStatusCode.PartialContent && existing > 0;
        if (!append) existing = 0;
        await using var output = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        await using var input = await response.Content.ReadAsStreamAsync(cancel);
        var buffer = new byte[1 << 16];
        var received = existing;
        var lastReport = DateTime.UtcNow;
        // 整個下載沒有逾時（模型很大），但 30 秒沒收到資料就算中斷
        while (true)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            idle.CancelAfter(TimeSpan.FromSeconds(30));
            int n;
            try { n = await input.ReadAsync(buffer, idle.Token); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                // 同 HttpClient 的逾時（帶 TimeoutException）：算連不上（ModelSource.IsConnectivityError）
                throw new TaskCanceledException(L.T("連線逾時"), new TimeoutException());
            }
            if (n == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, n), cancel);
            received += n;
            if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(250))
            {
                lastReport = DateTime.UtcNow;
                Progress(model, new State.Downloading(before + received, info.Size), cancel);
            }
        }
        if (received != file.Size) throw new IOException(L.T("下載的檔案不完整"));
    }

    /// <summary>檔案的 SHA-256（小寫十六進位），串流計算；更新檔的驗證也用這個</summary>
    public static async Task<string> Sha256(string path, CancellationToken cancel = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancel));
    }
}
