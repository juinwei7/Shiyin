using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>
/// 設定（design-windows §12.8、D48）：SHIYIN_HOME\settings.json，鍵名跟 Mac 的 UserDefaults 相同。
/// 寫入時先寫暫存檔再取代；啟動參數 <c>--set 鍵=值</c> 覆蓋單一設定，只在這次執行有效、不寫進檔案（同 Mac 的 <c>-llmProvider none</c>）
/// </summary>
public sealed class AppSettings
{
    public const string ProviderKey = "llmProvider";
    public const string AutoSummarizeKey = "autoSummarize";
    public const string CompressAudioKey = "compressAudio";
    /// <summary>雲端有一份的錄音，本機只留最近幾天（R152、M§127）：7、30、90；0 是關（預設）</summary>
    public const string LocalAudioDaysKey = "localAudioDays";
    public const string DiarizeKey = "diarize";
    public const string SplitChannelsKey = "splitChannels";
    public const string EchoCancellationKey = "echoCancellation";
    public const string CorrectTranscriptKey = "correctTranscript";
    public const string LiveTranscriptionKey = "liveTranscription";
    public const string AutoDetectLanguageKey = "autoDetectLanguage";
    public const string RecordSourceKey = "recordSource";
    public const string InputDeviceKey = "inputDeviceUID";
    public const string DefaultTemplateKey = "defaultTemplate";
    public const string GlobalHotKeyKey = "globalHotKey";
    public const string TranscriptionEngineKey = "transcriptionEngine";
    public const string DefaultMeetingLanguageKey = "defaultMeetingLanguage";
    public const string VoiceprintsKey = "voiceprints";
    public const string MeetingDetectionKey = "meetingDetection";
    public const string BookmarkHotKeyKey = "bookmarkHotKey";
    /// <summary>錄音中 Ctrl+Alt+Shift+M 暫停或繼續錄麥克風（R116.6）：同 Mac 的 micHotKey</summary>
    public const string MicHotKeyKey = "micHotKey";
    public const string MicPausedAtStartKey = "micPausedAtStart";   // 錄「麥克風＋電腦聲音」時一開始先暫停麥克風（R116.8）
    public const string MediaImportConsentKey = "mediaImportConsent";   // 從網址匯入的使用說明同意的版本（R156.3、M§131.2）
    public const string MediaImportConsentAtKey = "mediaImportConsentAt";
    public const string MediaToolCheckedAtKey = "mediaToolCheckedAt";   // 上次檢查 yt-dlp 新版的時間（M§131.3）
    /// <summary>很久沒人說話時提醒，30 分鐘後自動停止（M§35、R48.5）</summary>
    public const string IdleStopKey = "idleStop";
    /// <summary>NVIDIA 顯示卡加速已經自動下載過（R27 R4.6）：只自動一次，使用者刪掉後不再下載</summary>
    public const string GpuPackOfferedKey = "gpuPackOffered";
    /// <summary>Qwen3-ASR 的 CUDA 版已經自動下載過（design-windows §8.4）</summary>
    public const string QwenCudaOfferedKey = "qwenCudaOffered";
    /// <summary>AMD 顯示卡加速（R27 R4.7）：whisper、Qwen 的 Vulkan 版各自只自動下載一次</summary>
    public const string GpuVulkanOfferedKey = "gpuVulkanOffered";
    /// <summary>Intel 顯示卡加速的檢查結果（R27 R4.8）：沒有值、running、gpu、cpu（GpuAcceleration.Check*）</summary>
    public const string GpuVulkanCheckKey = "gpuVulkanCheck";
    public const string QwenVulkanOfferedKey = "qwenVulkanOffered";
    public const string CompatibleBaseUrlKey = "openaiCompatibleBaseURL";
    public const string OnboardingKey = "hasCompletedOnboarding";
    public const string GuideKey = "hasSeenGuide";
    /// <summary>會議內容的文字大小（R59、M§38.5）：−1～5，0 是 100%（TextSizes）</summary>
    public const string TextSizeKey = "contentTextSize";
    /// <summary>紀錄分頁：list（條列）／mindMap（心智圖，M§42.4）</summary>
    public const string NotesViewKey = "notesView";
    /// <summary>讓 AI 工具讀取會議（本地 MCP，M§44.1），預設關</summary>
    public const string McpEnabledKey = "mcpEnabled";
    /// <summary>AI 工具可以做的事：read / edit / delete（沒有值 = read，M§133.1、R158）</summary>
    public const string McpAccessKey = "mcpAccess";
    /// <summary>分享畫面時藏起拾音的視窗（R77、design-windows §11.19），預設關</summary>
    public const string HideFromScreenSharingKey = "hideFromScreenSharing";
    /// <summary>在螢幕上方顯示錄音島，預設開（M§57.2、R81.8、design-windows §11.21）</summary>
    public const string RecordingIslandKey = "recordingIsland";
    /// <summary>會議結束時倒數後自動停止錄音，預設開（R95、M§69、design-windows §11.28）</summary>
    public const string AutoStopOnMeetingEndKey = "autoStopOnMeetingEnd";
    /// <summary>逐字稿：original（原文）／clean（精簡，R96、M§70）</summary>
    public const string TranscriptViewKey = "transcriptView";
    /// <summary>詞彙表的排序（R126.5、M§100.3）：added（加入順序）／recent（最近加入）／alpha（字母順序）</summary>
    public const string GlossarySortKey = "glossarySort";
    /// <summary>詞彙的「建議加入」展開全部（R160.18，鍵同 Mac）；預設只列前 5 條</summary>
    public const string GlossarySuggestionsExpandedKey = "glossarySuggestionsExpanded";
    /// <summary>會議列表的排序、分組（R97、M§71、design-windows §11.30）：dateDesc／dateAsc／title／duration、none／month／folder（以前存的 series 讀成不分組）</summary>
    public const string MeetingSortKey = "meetingSort";
    public const string MeetingGroupingKey = "meetingGrouping";
    /// <summary>側欄收起來的段落、在原地展開的資料夾（R101、M§75、design-windows §11.34）：字串陣列，鍵同 Mac</summary>
    public const string SidebarCollapsedKey = "sidebarCollapsed";
    public const string SidebarExpandedKey = "sidebarExpanded";
    /// <summary>側欄「資料夾」那一段拖曳排好的順序（R103.2、M§77、design-windows §11.36）：字串陣列（照順序），鍵同 sidebarExpanded</summary>
    public const string SidebarOrderKey = "sidebarOrder";
    /// <summary>中文的字：traditional／simplified（沒有值 = traditional，M§47.2）</summary>
    public const string ChineseScriptKey = "chineseScript";
    /// <summary>Windows 才有：介面語言（空的是跟著 Windows 的顯示語言，zh、en）</summary>
    public const string InterfaceLanguageKey = "interfaceLanguage";
    /// <summary>設定視窗上次停在哪一頁（R108.5、M§82）：SettingsPages 的代號，鍵同 Mac</summary>
    public const string SettingsPageKey = "settingsPage";
    /// <summary>模型的下載來源（R157、M§132.1）：huggingface（沒有值、不認得的值都算）／hf-mirror，鍵同 Mac</summary>
    public const string ModelDownloadSourceKey = "modelDownloadSource";

    readonly string? path;
    readonly object gate = new();
    JsonObject values;
    readonly Dictionary<string, string> overrides;
    /// <summary>啟動時檔案讀不到（被別的程式開著）、之後改過的鍵：讀到時合併回去。null 是已經讀到了</summary>
    HashSet<string>? unread;
    /// <summary>有改過、還沒寫進檔案的</summary>
    bool dirty;
    Timer? retry;
    int failures;

    /// <summary>某個設定改了（鍵）。在呼叫 Set 的執行緒上觸發；晚一點才讀到檔案時，在計時器的執行緒上觸發</summary>
    public event Action<string>? Changed;

    AppSettings(string? path, JsonObject values, IReadOnlyDictionary<string, string>? overrides)
    {
        this.path = path;
        this.values = values;
        this.overrides = overrides?.ToDictionary() ?? [];
    }

    /// <summary>讀 settings.json；讀不出來（壞掉）就當成沒有設定，寫入時會換掉</summary>
    public static AppSettings Load(string path, IReadOnlyDictionary<string, string>? overrides = null)
    {
        // 防毒、備份程式剛好開著：等一下再讀（最多 1 秒）
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (TryRead(path, out var values)) return new AppSettings(path, values, overrides);
            Thread.Sleep(100);
        }
        Log.Error("settings unreadable, will keep trying");
        var late = new AppSettings(path, UntilRead(), overrides) { unread = [] };
        lock (late.gate) late.RetryLater();
        return late;
    }

    /// <summary>
    /// 還讀不到使用者的設定時先用的值：不整理、不送統計、分享畫面時藏起來。照預設值的話，選了「不整理」的人的逐字稿
    /// 可能在這幾秒被送去自動找到的整理工具。這些不算改過，讀到檔案就換掉
    /// </summary>
    static JsonObject UntilRead() => new()
    {
        [ProviderKey] = LLMProvider.None.Code(), [AutoSummarizeKey] = false, [UsageStats.EnabledKey] = false, [HideFromScreenSharingKey] = true,
    };

    /// <summary>讀設定檔；被別的程式開著、沒有權限回 false。沒有檔案、內容壞了是空的（壞的留一份 settings.json.bad）</summary>
    static bool TryRead(string path, out JsonObject values)
    {
        values = [];
        try
        {
            if (!File.Exists(path)) return true;
            // 讀的時候不擋別人換檔：MCP 的程序也會讀這個檔，擋住的話拾音這時存設定會失敗
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            try { values = JsonNode.Parse(text) as JsonObject ?? []; }
            catch (JsonException)
            {
                Log.Error("settings are not valid JSON, starting over");
                try { File.Copy(path, path + ".bad", overwrite: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>只在記憶體（測試用）</summary>
    public static AppSettings InMemory(IReadOnlyDictionary<string, string>? overrides = null) => new(null, [], overrides);

    /// <summary>啟動參數裡的 <c>--set 鍵=值</c></summary>
    public static Dictionary<string, string> ParseOverrides(IEnumerable<string> args)
    {
        var result = new Dictionary<string, string>();
        using var e = args.GetEnumerator();
        while (e.MoveNext())
        {
            if (e.Current != "--set" || !e.MoveNext()) continue;
            var i = e.Current.IndexOf('=');
            if (i > 0) result[e.Current[..i]] = e.Current[(i + 1)..];
        }
        return result;
    }

    // MARK: 讀寫

    public string? String(string key)
    {
        lock (gate)
        {
            if (overrides.TryGetValue(key, out var o)) return o;
            return values[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : values[key]?.ToJsonString();
        }
    }

    /// <summary>開關類的設定。啟動參數是字串，認得 YES、NO、true、false、1、0（同 Mac 的 bool(forKey:)）</summary>
    public bool Flag(string key, bool fallback)
    {
        lock (gate)
        {
            if (overrides.TryGetValue(key, out var o)) return ParseBool(o) ?? fallback;
            return values[key] switch
            {
                JsonValue v when v.TryGetValue<bool>(out var b) => b,
                JsonValue v when v.TryGetValue<string>(out var s) => ParseBool(s) ?? fallback,
                JsonValue v when v.TryGetValue<double>(out var d) => d != 0,
                _ => fallback,
            };
        }
    }

    public double? Double(string key)
    {
        var s = String(key);
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    static bool? ParseBool(string s) => s.Trim().ToLowerInvariant() switch
    {
        "yes" or "true" or "1" => true,
        "no" or "false" or "0" => false,
        _ => null,
    };

    /// <summary>字串清單（例如不要再提醒的會議 app）</summary>
    public List<string> StringList(string key)
    {
        lock (gate)
            return values[key] is JsonArray array ? array.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList() : [];
    }

    public void Set(string key, IEnumerable<string> list) => Store(key, new JsonArray(list.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()));

    public bool Has(string key)
    {
        lock (gate) return overrides.ContainsKey(key) || values.ContainsKey(key);
    }

    public void Set(string key, string? value) => Store(key, value is null ? null : JsonValue.Create(value));
    public void Set(string key, bool value) => Store(key, JsonValue.Create(value));
    public void Set(string key, double value) => Store(key, JsonValue.Create(value));
    public void Remove(string key) => Store(key, null);

    void Store(string key, JsonNode? value)
    {
        string[] late;
        lock (gate)
        {
            // 這次執行被啟動參數覆蓋的設定，畫面上改了也只在記憶體（不然會把測試的值寫進使用者的設定）
            if (overrides.ContainsKey(key))
            {
                if (value is null) overrides.Remove(key);
                else overrides[key] = value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value.ToJsonString();
            }
            else
            {
                if (value is null) values.Remove(key);
                else values[key] = value;
                unread?.Add(key);
                dirty = true;
            }
            late = Save();
        }
        Changed?.Invoke(key);
        foreach (var other in late) if (other != key) Changed?.Invoke(other);
    }

    /// <summary>結束、更新重開之前：還沒寫進去的再試幾次</summary>
    public void Flush()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            lock (gate)
            {
                if (!dirty) return;
                Save();
                if (!dirty) return;
            }
            Thread.Sleep(100);
        }
        Log.Error("settings not saved before quitting");
    }

    /// <summary>
    /// 寫進檔案（在 gate 裡叫）；寫不進去就留在記憶體、過一下自己再試，不丟例外（登入換到一半會停在中間；2026-12-22 code review）。
    /// 回傳這時才讀到的檔案帶進來、跟剛才不一樣的鍵（要通知）
    /// </summary>
    string[] Save()
    {
        if (path is null) { dirty = false; return []; }
        if (ReadLate() is not { } late) { RetryLater(); return []; }
        if (dirty && !Write()) { RetryLater(); return late; }
        dirty = false;
        failures = 0;
        retry?.Dispose();
        retry = null;
        return late;
    }

    /// <summary>啟動時沒讀到的，現在讀：檔案裡的為主，加上這段時間改過的。還是讀不到回 null</summary>
    string[]? ReadLate()
    {
        if (unread is not { } changed) return [];
        if (!TryRead(path!, out var saved)) return null;
        foreach (var key in changed)
            if (values[key] is { } value) saved[key] = value.DeepClone();
            else saved.Remove(key);
        var different = saved.Select(p => p.Key).Union(values.Select(p => p.Key)).Where(k => !JsonNode.DeepEquals(saved[k], values[k])).ToArray();
        (values, unread) = (saved, null);
        Log.Info("settings read after the file was released");
        return different;
    }

    /// <summary>0.5 秒後再試，之後每次加倍，最多 30 秒</summary>
    void RetryLater()
    {
        failures++;
        retry ??= new Timer(_ =>
        {
            string[] late;
            lock (gate) late = Save();
            foreach (var key in late) Changed?.Invoke(key);
        });
        retry.Change(Math.Min(30_000, 250 << Math.Min(failures, 7)), Timeout.Infinite);
    }

    bool Write()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            // 內容真的寫到磁碟才換檔名：只靠換檔名的話，突然斷電、當機之後可能留下檔名換好了、內容還沒寫進去的檔，
            // 下次啟動整份設定讀不出來、全部變回預設（2026-12-01 虛擬機被強制關機後遇到）
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(new UTF8Encoding(false).GetBytes(values.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path!, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 防毒正在掃、別的程式開著時換檔名會失敗（Windows 丟的常是 UnauthorizedAccessException）
            if (failures == 0) Log.Error($"settings write failed, will retry: {e.GetType().Name}");
            return false;
        }
    }

    // MARK: 各項設定（預設值同 Mac 的 AppSettings）

    /// <summary>DEBUG 的 llmprovider：只在記憶體換整理工具（M§19.5）</summary>
    public LLMProvider? DebugProvider { get; set; }
    public string? DebugModel { get; set; }

    /// <summary>使用者選過的整理工具；沒選過（或不是認得的值）是 null（R35）</summary>
    public LLMProvider? ChosenProvider => LLMProviders.Parse(String(ProviderKey));
    /// <summary>找這台電腦上的 CLI（先 claude、再 codex、最後 agy，R121.3）：App 用 WindowsToolLocator 給（快取 30 秒，design-windows §10）；沒給就是找不到</summary>
    public Func<LLMProvider?> DetectCli { get; set; } = () => null;
    /// <summary>沒選過時自動用找得到的 CLI，都沒有就先不整理（R35.1、M§19.6）</summary>
    public LLMProvider DetectedProvider => DetectCli() ?? LLMProvider.None;
    public LLMProvider Provider => DebugProvider ?? ChosenProvider ?? DetectedProvider;
    /// <summary>還沒選過整理工具、也找不到 CLI：介面說「還沒設定整理工具」，不說「不整理」（R35.2）</summary>
    public bool NeedsProviderSetup => DebugProvider is null && ChosenProvider is null && Provider == LLMProvider.None;
    public string Model => DebugModel ?? String(Provider.ModelKey()) ?? "";

    // MARK: 整理工具準備好了沒（R45、R46、M§34）

    /// <summary>這台電腦有沒有這個 CLI（App 用 WindowsToolLocator 給，有快取）；沒給（測試、評估工具）當作有：看不出來時當作準備好（D112）</summary>
    public Func<string, bool> HasTool { get; set; } = _ => true;
    /// <summary>認證管理員有沒有這個 key（只看有沒有，不讀出來）；沒給當作有</summary>
    public Func<string, bool> HasKey { get; set; } = _ => true;
    /// <summary>claude、codex、agy 的登入狀態快取（App 的 CliLogin 給）；null 是還沒查或看不出來，當作準備好</summary>
    public Func<LLMProvider, bool?> CliLoggedIn { get; set; } = _ => null;
    /// <summary>存或刪 key 的次數（只在記憶體）：整理工具設定的指紋，換了 key 就解除暫停</summary>
    public int KeyGeneration { get; private set; }
    /// <summary>登入狀態、key、暫停變了（設定的值變了走 Changed）</summary>
    public event Action? SummarizerChanged;

    sealed record PauseState(LLMProvider Provider, string Message, string Signature);
    PauseState? pause;

    public void NotifyKeysChanged()
    {
        lock (gate) KeyGeneration++;
        SummarizerChanged?.Invoke();
    }

    public void NotifySummarizerChanged() => SummarizerChanged?.Invoke();

    /// <summary>設定問題的失敗之後暫停自動整理（R46.3、M§34.4、D113）：只在記憶體，指紋變了就不算</summary>
    public void PauseSummarizer(LLMProvider provider, string message)
    {
        lock (gate) pause = new PauseState(provider, message, Signature(provider));
        SummarizerChanged?.Invoke();
    }

    public void ClearSummarizerPause()
    {
        lock (gate)
        {
            if (pause is null) return;
            pause = null;
        }
        SummarizerChanged?.Invoke();
    }

    /// <summary>企業伺服器登入了（R51.3）；App 接上 EnterpriseServer</summary>
    public Func<bool> EnterpriseSignedIn { get; set; } = () => false;
    /// <summary>企業伺服器有提供整理用的模型（R51.3）</summary>
    public Func<bool> EnterpriseHasModels { get; set; } = () => false;

    /// <summary>整理工具設定的指紋：換工具、改模型或網址、存或刪 key 都會變</summary>
    string Signature(LLMProvider provider) =>
        string.Join("|", provider.Code(), Model, provider == LLMProvider.OpenAICompatible ? CompatibleBaseUrl : "", KeyGeneration);

    /// <summary>整理工具準備好了沒；null 是準備好了（M§34.1）</summary>
    public SummarizerProblem? SummarizerProblem
    {
        get
        {
            if (NeedsProviderSetup) return new(SummarizerProblemKind.NotChosen, LLMProvider.None);
            var provider = Provider;
            switch (provider)
            {
                case LLMProvider.None: return new(SummarizerProblemKind.Off, provider);
                case LLMProvider.Claude or LLMProvider.Codex or LLMProvider.Antigravity:
                    if (!HasTool(provider.CliName()!)) return new(SummarizerProblemKind.NotInstalled, provider);
                    if (CliLoggedIn(provider) == false) return new(SummarizerProblemKind.NotLoggedIn, provider);
                    break;
                case LLMProvider.Anthropic or LLMProvider.OpenAI or LLMProvider.Gemini:
                    if (!HasKey(provider.KeyAccount())) return new(SummarizerProblemKind.MissingKey, provider);
                    break;
                case LLMProvider.OpenAICompatible:
                    if (OpenAICompatibleApi.Normalized(CompatibleBaseUrl) is null || Model.Length == 0) return new(SummarizerProblemKind.Incomplete, provider);
                    break;
                case LLMProvider.Enterprise:
                    if (!EnterpriseSignedIn()) return new(SummarizerProblemKind.EnterpriseSignedOut, provider);
                    if (!EnterpriseHasModels()) return new(SummarizerProblemKind.EnterpriseNoModels, provider);
                    break;
            }
            PauseState? paused;
            lock (gate) paused = pause;
            if (paused is not null && paused.Provider == provider && paused.Signature == Signature(provider))
                return new(SummarizerProblemKind.Paused, provider, paused.Message);
            return null;
        }
    }

    /// <summary>自動排程（整理、校正、猜說話者、草稿）只在準備好時排（R45.4）</summary>
    public bool SummarizerReady => SummarizerProblem is null;
    public bool AutoSummarize => Flag(AutoSummarizeKey, true);
    public bool McpEnabled => Flag(McpEnabledKey, false);
    public Mcp.McpAccess McpAccess => Mcp.McpPermissions.Parse(String(McpAccessKey));
    public bool HideFromScreenSharing => Flag(HideFromScreenSharingKey, false);
    public bool CompressAudio => Flag(CompressAudioKey, true);
    /// <summary>本機只留最近幾天的錄音（R152）：7、30、90；0 是關（預設）</summary>
    public int LocalAudioDays => Math.Max(0, (int)(Double(LocalAudioDaysKey) ?? 0));
    public bool Diarize => Flag(DiarizeKey, true);
    /// <summary>線上會議的麥克風、電腦聲音分開轉錄（M§17.3）；還在評估，設定裡沒有開關</summary>
    public bool SplitChannels => Flag(SplitChannelsKey, false);
    /// <summary>錄「麥克風＋電腦聲音」的會議，轉錄前消除喇叭的回音（M§97、R123）</summary>
    public bool EchoCancellation => Flag(EchoCancellationKey, true);
    public bool CorrectTranscript => Flag(CorrectTranscriptKey, true);
    public bool LiveTranscription => Flag(LiveTranscriptionKey, true);
    public bool AutoDetectLanguage => Flag(AutoDetectLanguageKey, true);
    public bool GpuPackOffered => Flag(GpuPackOfferedKey, false);
    public bool QwenCudaOffered => Flag(QwenCudaOfferedKey, false);
    public bool GpuVulkanOffered => Flag(GpuVulkanOfferedKey, false);
    public bool QwenVulkanOffered => Flag(QwenVulkanOfferedKey, false);
    /// <summary>mic / system / both</summary>
    public string RecordSource => String(RecordSourceKey) ?? "mic";
    /// <summary>麥克風的端點 ID；空的是系統預設</summary>
    public string InputDevice => String(InputDeviceKey) ?? "";
    /// <summary>會議內容的文字大小（R59）：存的值超出範圍時拉回來</summary>
    public string NotesView => String(NotesViewKey) ?? "list";
    public int TextSize => TextSizes.Clamp((int)Math.Round(Double(TextSizeKey) ?? 0));
    public string DefaultTemplate => String(DefaultTemplateKey) ?? "general";
    public bool GlobalHotKey => Flag(GlobalHotKeyKey, true);
    public bool Voiceprints => Flag(VoiceprintsKey, true);
    public bool MeetingDetection => Flag(MeetingDetectionKey, true);
    /// <summary>在螢幕上方顯示錄音島（M§57、R81.8）</summary>
    public bool RecordingIsland => Flag(RecordingIslandKey, true);
    /// <summary>會議結束時倒數 60 秒自動停止錄音（R95.2）</summary>
    public bool AutoStopOnMeetingEnd => Flag(AutoStopOnMeetingEndKey, true);
    /// <summary>逐字稿顯示原文還是精簡版（R96.1）</summary>
    public string TranscriptView => String(TranscriptViewKey) == "clean" ? "clean" : "original";
    public string GlossarySort => String(GlossarySortKey) is "recent" or "alpha" ? String(GlossarySortKey)! : "added";
    public bool GlossarySuggestionsExpanded => Flag(GlossarySuggestionsExpandedKey, false);
    /// <summary>會議列表的排序、分組（R97.2）：記住；認不得的值用預設</summary>
    public MeetingSort MeetingSort => MeetingSorts.Parse(String(MeetingSortKey)) ?? MeetingSort.DateDesc;
    public MeetingGrouping MeetingGrouping => MeetingGroupings.Parse(String(MeetingGroupingKey)) ?? MeetingGrouping.None;
    public bool BookmarkHotKey => Flag(BookmarkHotKeyKey, true);
    public bool MicHotKey => Flag(MicHotKeyKey, true);
    public bool MicPausedAtStart => Flag(MicPausedAtStartKey, false);
    public bool IdleStop => Flag(IdleStopKey, true);
    /// <summary>正式轉錄用快速辨識（Mac 的「macOS 內建」，D45）：設定值同 Mac 是 system</summary>
    public bool UseFastTranscriber => String(TranscriptionEngineKey) == "system";
    /// <summary>正式轉錄的引擎：breeze、qwen、system、server（同 Mac 的 transcriptionEngine，M§32.3）</summary>
    public string TranscriptionEngine => TranscriptionEngineFor(String(TranscriptionEngineKey), ChineseScript);
    /// <summary>送伺服器轉錄時的引擎偏好（M§36.2、M§138.1，雲端照它用 Qwen3-ASR）：用伺服器轉錄時存的是 server，看改用伺服器之前記的本機引擎</summary>
    public string? ServerEnginePreference => ServerEngineFor(String(TranscriptionEngineKey), String(ServerUse.LocalEngineKey), ChineseScript);
    /// <summary>沒記的照「中文的字」的預設；是 Qwen3-ASR 才帶（其他照伺服器的預設，同 Mac 的 serverEngine）</summary>
    public static string? ServerEngineFor(string? stored, string? localEngine, string chineseScript) =>
        TranscriptionEngineFor(stored == "server" ? localEngine : stored, chineseScript) == "qwen" ? "qwen" : null;  // l10n-skip
    /// <summary>沒選過、不認得的值照「中文的字」（M§138.1、D265）：簡體的用 Qwen3-ASR（大陸口音比 Breeze 準），其他用 Breeze</summary>
    public static string TranscriptionEngineFor(string? stored, string chineseScript) =>
        stored is "breeze" or "qwen" or "system" or "server" ? stored : chineseScript == "simplified" ? "qwen" : "breeze";  // l10n-skip
    public bool UseQwen => TranscriptionEngine == "qwen";
    public string CompatibleBaseUrl => String(CompatibleBaseUrlKey) ?? "";
    /// <summary>模型從哪裡下載（R157）：ModelSource.HuggingFace（預設）或 ModelSource.Mirror</summary>
    public string ModelDownloadSource => ModelSource.Parse(String(ModelDownloadSourceKey));

    /// <summary>中文會議用簡體（R71、M§47.2）：設定是簡體、會議語言是中文時。轉錄、整理、匯出各自在做的時候看</summary>
    public bool SimplifiedChinese(MeetingLanguage language) => language == MeetingLanguage.Zh && ChineseScript == "simplified";
    /// <summary>「中文的字」：沒有選過時簡體介面是 simplified、其他 traditional（R72.5、D157）</summary>
    public string ChineseScript => String(ChineseScriptKey) ?? (L.Simplified ? "simplified" : "traditional");  // l10n-skip
    /// <summary>中文會議用簡體時轉成簡體，其他原樣</summary>
    public string Script(string text, MeetingLanguage language) => SimplifiedChinese(language) ? Shiyin.Text.ChineseScript.ToSimplified(text) : text;

    /// <summary>新會議的會議語言（M§16.3）；沒設定時跟著介面語言</summary>
    public MeetingLanguage DefaultMeetingLanguage => MeetingLanguages.Parse(String(DefaultMeetingLanguageKey)) ?? SystemDefaultLanguage;

    /// <summary>
    /// 同 Mac 的 systemDefault：英文介面而且 Windows 的語言是語言檔裡中文、英文以外的語言（日文、韓文）時用那個語言，其他跟著介面。
    /// 香港的中文仍然預設中文，粵語要自己選（M§41.6）
    /// </summary>
    public static MeetingLanguage SystemDefaultLanguage
    {
        get
        {
            if (!L.English) return MeetingLanguage.Zh;
            var first = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return MeetingLanguages.All.FirstOrDefault(l => l != MeetingLanguage.En && l.Profile.Family != "zh" && l.Code == first, MeetingLanguage.En);
        }
    }
}

/// <summary>會議內容的文字大小（R59.3、M§38.5）：七段 85%～200%，設定存的是 −1～5（0 是 100%），同 Mac</summary>
public static class TextSizes
{
    public static readonly double[] Scales = [0.85, 1, 1.15, 1.3, 1.5, 1.75, 2];
    public const int Min = -1;
    public const int Max = 5;

    public static int Clamp(int level) => Math.Clamp(level, Min, Max);
    public static double Scale(int level) => Scales[Clamp(level) - Min];
    /// <summary>「130%」；100% 是「100%（標準）」</summary>
    public static string Label(int level) => level == 0 ? L.T("100%（標準）") : $"{Math.Round(Scale(level) * 100)}%";
}
