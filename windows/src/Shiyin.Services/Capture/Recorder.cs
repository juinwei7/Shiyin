using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Speech;
using Shiyin.Transcribe;

namespace Shiyin.Services.Capture;

/// <summary>
/// 錄音（M§5、R1、R2；同 Mac 的 Recorder）：統籌音源、寫檔、即時逐字稿、暫停、音量、收音提醒、自動偵測語言。
/// 方法可以從任何執行緒呼叫；事件在背景執行緒觸發，畫面要自己切回 UI 執行緒（不能同步等 UI 執行緒，會卡住錄音）
/// </summary>
public sealed class Recorder
{
    /// <summary>
    /// IdleSince：沒人說話太久而自動停止（R48.2）時，最後有人說話的秒數；Scheduled：到了定時停止的時間（R110.3）；
    /// MicPauses：這場錄音麥克風暫停的時段（R116.7），都有 End
    /// </summary>
    public sealed record Result(long MeetingId, string? File, double Duration, string? Error, double? IdleSince = null, bool Scheduled = false,
                                IReadOnlyList<MicPause>? MicPauses = null);
    public sealed record LiveLine(double Start, double End, string Text);

    /// <summary>收音提醒（M§26.1、R24.1、R24.3）</summary>
    public enum LevelHint
    {
        /// <summary>麥克風的聲音完全是 0</summary>
        Silent,
        /// <summary>有人在說話，但聲音很小</summary>
        Quiet,
        /// <summary>背景一直很大聲</summary>
        Noisy,
        /// <summary>有 app 正在出聲，但它的聲音在別的輸出裝置上，拾音錄的預設裝置全是 0（R75.3、design-windows §11.18）</summary>
        SystemElsewhere,
        /// <summary>有 app 正在出聲、就在預設裝置上，電腦聲音還是全是 0</summary>
        SystemMissing,
    }

    /// <summary>正在出聲的 app（R75.3）：名稱、種類（meeting／browser／other）、它的輸出裝置、是不是錄音用的預設裝置、預設裝置的名稱</summary>
    public sealed record PlayingApp(string Name, string Kind, string DeviceName, bool OnDefault, string DefaultDeviceName);

    /// <summary>藍牙耳機的提醒（R58.3、M§38.4）：正在收音的那支的名稱、這台電腦的內建麥克風（可以「改用」，沒有時是 null）</summary>
    public sealed record MicHintInfo(string Name, MicrophoneDevice? BuiltIn)
    {
        public string Text => MicHints.Text(Name);
    }

    /// <summary>平台提供的東西：音源、即時辨識、語言偵測、剩餘空間、麥克風清單（測試換成假的）</summary>
    public sealed record Hooks(
        Func<string, string, IReadOnlyList<(int Channel, IAudioSource Source)>> MakeSources,
        Func<MeetingLanguage, ILiveTranscriber?> MakeLive,
        Func<float[], Dictionary<MeetingLanguage, double>>? DetectLanguage,
        Func<string, long?> AvailableBytes,
        Func<IReadOnlyList<MicrophoneDevice>>? Microphones = null,
        Func<MicrophoneDevice?>? DefaultMicrophone = null,
        Func<IReadOnlyList<PlayingApp>>? PlayingApps = null);

    readonly object gate = new();
    /// <summary>正在停止（Stop 放掉鎖去停音源、關檔的那一小段）：不再開始別的動作</summary>
    bool stopping;
    /// <summary>
    /// 停、開音源一次只做一件（Stop 停音源、RestartSource 重新連接），都在 gate 外面：同一個音源不會兩條執行緒同時動，
    /// Stop 等正在重新連接的做完才停。拿著 gate 的時候不能拿這把（裡面會等收音的執行緒，那條執行緒可能正在等 gate）
    /// </summary>
    readonly object sourceGate = new();
    /// <summary>正在重新連接的音源（BeginRestart 之後、RestartSource 做完之前）；值是做完要不要再來一次（中途又有人要重新連接：換了麥克風、裝置又變了）</summary>
    readonly Dictionary<IAudioSource, bool> restarting = [];
    readonly AppSettings settings;
    readonly ShiyinPaths paths;
    readonly IPowerRequests power;
    readonly Hooks hooks;

    public Recorder(AppSettings settings, ShiyinPaths paths, IPowerRequests power, Hooks hooks)
    {
        (this.settings, this.paths, this.power, this.hooks) = (settings, paths, power, hooks);
    }

    // MARK: 狀態（畫面讀；Changed 只在這些值真的變了才觸發，M§25）

    public bool IsRecording { get; private set; }
    public bool IsPaused { get; private set; }
    public long? MeetingId { get; private set; }
    public DateTime? StartedAt { get; private set; }
    /// <summary>精確的錄音秒數（筆記的時間點、標記重點用）。每 0.05 秒變一次，畫面不要觀察這個，讀 ElapsedSeconds</summary>
    public double Elapsed { get; private set; }
    /// <summary>畫面顯示的錄音秒數：整秒變了才更新</summary>
    public int ElapsedSeconds { get; private set; }
    /// <summary>音量（0～1）。不觸發 Changed：音量條自己定時來讀（design-windows §11.2）</summary>
    public float MicLevel { get; private set; }
    public float SystemLevel { get; private set; }
    /// <summary>mic / system / both</summary>
    public string Source { get; private set; } = "mic";
    public MeetingLanguage Language { get; private set; } = MeetingLanguage.Zh;
    public IReadOnlyList<LiveLine> LiveLines { get { lock (gate) return [.. liveLines]; } }
    /// <summary>有沒有任何定稿的句子（錄音中提問，M§129.1，同 Mac 的 hasLiveLines）：提問區看這個、不複製整份 LiveLines</summary>
    public bool HasLiveLines { get { lock (gate) return liveLines.Count > 0; } }
    /// <summary>麥克風暫停的時段（R116.7、M§90.2）：只在暫停、繼續時改，還沒繼續的那段 End 是 null</summary>
    public IReadOnlyList<MicPause> MicPauses { get { lock (gate) return [.. micPauses]; } }
    public string VolatileText { get; private set; } = "";
    public string LiveStatus { get; private set; } = "";
    /// <summary>電腦聲音一直是靜音：沒有東西在播，或擷取不到</summary>
    public bool SystemSilent { get; private set; }
    public bool PermissionDenied { get; set; }
    public string? FailureMessage { get; set; }
    /// <summary>自動偵測換了會議語言（M§18.8）：錄音畫面顯示「改回」</summary>
    public (MeetingLanguage From, MeetingLanguage To)? LanguageSwitch { get; private set; }
    /// <summary>有音源超過 3 秒沒送資料、正在重新連接（M§20.2）</summary>
    public string? DeviceWarning { get; private set; }
    public LevelHint? Hint { get; private set; }
    /// <summary>錄不到電腦聲音的提示出現時是哪個 app（R75.4：名稱在提示出現時決定，之後不變）</summary>
    public PlayingApp? SystemCulprit { get; private set; }
    /// <summary>電腦聲音全是 0 多久才去看有沒有 app 在出聲（R75.3 是 10 秒；測試縮短）</summary>
    public double SystemMissingSeconds { get; set; } = 10;
    /// <summary>麥克風收到過聲音後連續幾秒完全是 0 就重新連接、還是 0 時隔幾秒再試（M§20.2、R18.8；測試改短）</summary>
    public double ZeroRestartSeconds { get; set; } = 10;
    public double ZeroRetrySeconds { get; set; } = 30;
    /// <summary>提示的文字（錄音畫面、系統匣、通知共用，R42）</summary>
    public string HintText(LevelHint hint) => hint.Text(SystemCulprit);
    /// <summary>正在收音的麥克風（R58.2）：實際開的那支，不是「系統預設」這幾個字；沒有麥克風時是 null</summary>
    public MicrophoneDevice? MicDevice { get; private set; }
    /// <summary>用藍牙耳機的麥克風錄現場會議（R58.3）</summary>
    public MicHintInfo? MicHint { get; private set; }
    /// <summary>DEBUG 的 state：收音提醒的數字（M§26.1）</summary>
    public Dictionary<string, object> LevelCheck { get; private set; } = [];
    /// <summary>好像沒人在說話了，要停止錄音嗎？（R48.1、M§35.2）</summary>
    public bool IdlePrompt { get; private set; }
    /// <summary>15 分鐘提醒、30 分鐘自動停止；DEBUG 用 --set idleRemindSeconds=…、idleStopSeconds=… 縮短（AppHost 設）</summary>
    public double IdleRemindSeconds { get; set; } = 900;
    public double IdleStopSeconds { get; set; } = 1800;
    /// <summary>定時停止（R110、M§84）：到這個時間（本機時間）就停止錄音；跟著時鐘走，暫停也照算</summary>
    public DateTime? StopAt { get { lock (gate) return stopAt; } }
    DateTime? stopAt;
    /// <summary>時間到了先倒數（R110.3、D192）：到這個時間（本機時間）才停止；null 是沒在倒數</summary>
    public DateTime? StopCountdown { get { lock (gate) return stopCountdown; } }
    DateTime? stopCountdown;
    /// <summary>倒數幾秒；DEBUG 用 --set stopTimerCountdownSeconds=… 縮短（AppHost 設）</summary>
    public double StopCountdownSeconds { get; set; } = 30;
    /// <summary>定時停止的時間到了、開始倒數（App 顯示提醒）。在背景執行緒觸發</summary>
    public event Action? StopTimerDue;
    /// <summary>沒人說話多久（DEBUG 的 state）</summary>
    public double IdleSeconds { get { lock (gate) return IsRecording ? Elapsed - lastSpeechAt : 0; } }
    public double LastSpeechAt { get { lock (gate) return lastSpeechAt; } }
    public bool LiveActive { get { lock (gate) return liveActive; } }

    public bool HasMic => Source != "system";
    public bool HasSystem => Source != "mic";
    /// <summary>單獨暫停麥克風、電腦聲音照錄（M§90、R116）</summary>
    public bool MicPaused { get; private set; }
    /// <summary>可以單獨暫停麥克風：麥克風＋電腦聲音的錄音</summary>
    public bool CanPauseMic => IsRecording && Source == "both";

    /// <summary>畫面要重畫的狀態變了</summary>
    public event Action? Changed;
    public event Action<Result>? Finished;
    /// <summary>錄音開始了（全域快捷鍵標記重點這時才註冊，M§21.10）</summary>
    public event Action? Started;
    /// <summary>停止後即時辨識收尾完，給草稿紀錄用（M§21.3）：會議 id、錄到的秒數</summary>
    public event Action<long, double>? LiveFinished;
    public event Action<long, double, double, string>? LiveFinal;
    /// <summary>錄音中換了會議語言（自動偵測或改回），要更新資料庫</summary>
    public event Action<long, MeetingLanguage, LanguageSource>? LanguageChanged;

    readonly List<LiveLine> liveLines = [];
    readonly List<MicPause> micPauses = [];
    readonly HashSet<LevelHint> dismissedHints = [];
    /// <summary>這場錄音已經通知過的提示（R42.1：每種每場最多一次）</summary>
    readonly HashSet<LevelHint> notifiedHints = [];
    /// <summary>提示第一次出現（M§31.5）：App 決定要不要送通知。跟 Changed 一樣在背景執行緒發</summary>
    public event Action<LevelHint>? HintAppeared;
    /// <summary>沒人說話的提醒出現（App 送通知）。跟 Changed 一樣在背景執行緒發</summary>
    public event Action? IdlePromptAppeared;
    /// <summary>藍牙耳機的提醒第一次出現（R58.3：同一場最多通知一次）。在呼叫的執行緒上發</summary>
    public event Action<MicHintInfo>? MicHintAppeared;
    bool micHintDismissed, micHintNotified;
    int noisySeconds, quietSeconds;
    /// <summary>電腦聲音全是 0 時最近一次看到的正在出聲的 app；每 2 秒看一次</summary>
    PlayingApp? playing;
    DateTime lastPlayingCheck = DateTime.MinValue;
    /// <summary>忘了停止錄音（M§35.1）：最後有人說話的錄音秒數；即時逐字稿有沒有接上音訊</summary>
    double lastSpeechAt;
    bool liveActive;
    RecordingWriter? writer;
    Dictionary<int, IAudioSource> sources = [];
    readonly Dictionary<int, DateTime> reconnecting = [];
    readonly Dictionary<int, string> reconnectErrors = [];
    readonly Dictionary<int, CancellationTokenSource> pendingRestarts = [];
    /// <summary>重新連接的節奏（M§50.1）：每個聲道 60 秒內重新連接的時間、上次重新連接完的時間</summary>
    readonly Dictionary<int, List<DateTime>> restarts = [];
    readonly Dictionary<int, DateTime> restartedAt = [];
    /// <summary>麥克風還在送資料、但一直完全是 0：上次因為這樣重新連接的時間</summary>
    DateTime? zeroRestartAt;
    DateTime lastDiskCheck = DateTime.MinValue;
    bool warnedLowDisk;
    bool simulationEnded;
    FileSource? simulation;
    ILiveTranscriber? live;
    /// <summary>錄音停了、還在把最後一段定稿的即時辨識：它的句子照樣存（LiveFinal），不進 liveLines（那是下一場的了）</summary>
    readonly HashSet<ILiveTranscriber> finishingLives = [];
    /// <summary>這一場即時逐字稿自己中斷、重新開始了幾次（最多 LiveRestartLimit 次，之後只錄音；M§35.1）</summary>
    int liveRestarts;
    internal const int LiveRestartLimit = 3;
    readonly MixTap tap = new();
    Timer? timer;
    IDisposable? keepAwake;
    long generation;

    void Notify() => Changed?.Invoke();

    // MARK: 開始、停止

    public void Start(long meetingId, MeetingLanguage language, string? source = null)
    {
        lock (gate)
        {
            if (IsRecording) return;
            Source = source ?? settings.RecordSource;
            Language = language;
            simulationEnded = false;
            simulation = null;
            Begin(meetingId, () => hooks.MakeSources(Source, settings.InputDevice));
        }
    }

    /// <summary>DEBUG：用音訊檔模擬錄音（record-sim，speed 是倍速）</summary>
    public void StartSimulated(long meetingId, string file, double speed, bool both, MeetingLanguage language, IAudioDecoder decoder, bool systemSilent = false,
                               bool stereo = false)
    {
        lock (gate)
        {
            if (IsRecording) return;
            Source = both ? "both" : "mic";
            Language = language;
            simulationEnded = false;
            Begin(meetingId, () =>
            {
                if (!File.Exists(file)) return [];   // 沒有音源：驗開始不了的時候（M§153.3）
                var fileSource = new FileSource(file, speed, decoder, stereo);
                fileSource.OnEnded = () => { lock (gate) simulationEnded = true; };
                simulation = fileSource;
                var list = new List<(int, IAudioSource)> { (0, fileSource) };
                if (both)
                {
                    var mirror = new MirroredSource { Silent = systemSilent };
                    fileSource.Mirror = mirror;
                    list.Add((1, mirror));
                }
                return list;
            });
        }
    }

    /// <summary>DEBUG 的 recordstall：某個聲道停止送資料幾秒，null 是馬上恢復（M§20.2）</summary>
    public void SimulateStall(int channel, double? seconds) => simulation?.Stall(channel, seconds);

    /// <summary>DEBUG 的 recordinterrupt：等於音源發現裝置變了。連續送幾次，驗證只會重新開始一次</summary>
    public void SimulateInterruption(int channel, int times = 3)
    {
        IAudioSource? source;
        lock (gate) source = sources.GetValueOrDefault(channel);
        for (var i = 0; i < times; i++) source?.OnInterruption?.Invoke();
    }

    public void Pause()
    {
        lock (gate)
        {
            if (!IsRecording || IsPaused) return;
            writer?.SetPaused(true);
            IsPaused = true;
        }
        Notify();
    }

    public void Resume()
    {
        lock (gate)
        {
            if (!IsRecording || !IsPaused) return;
            writer?.ResetRecentLevels();
            (noisySeconds, quietSeconds) = (0, 0);
            writer?.SetPaused(false);
            IsPaused = false;
            MarkSpeechLocked();   // 按了繼續表示人還在，重新計時（M§35.1）
        }
        Notify();
    }

    /// <summary>單獨暫停、繼續錄麥克風（M§90、R116）：麥克風那一聲道寫 0，電腦聲音照錄</summary>
    public void SetMicPaused(bool value)
    {
        lock (gate)
        {
            if (!CanPauseMic || value == MicPaused) return;
            writer?.SetMicMuted(value);
            MicPaused = value;
            if (value) micPauses.Add(new MicPause(Elapsed, null));
            else if (micPauses.Count > 0) micPauses[^1] = micPauses[^1] with { End = Elapsed };
            (noisySeconds, quietSeconds) = (0, 0);   // 暫停時不再累計，留著的秒數會讓「太小聲」「太吵」一直在
        }
        Log.Info(value ? "microphone paused" : "microphone resumed");
        Notify();
    }

    /// <summary>「繼續錄」：人還在，重新計時（R48.1）</summary>
    public void ContinueAfterIdle()
    {
        lock (gate)
        {
            if (!IsRecording) return;
            MarkSpeechLocked();
        }
        Notify();
    }

    /// <summary>定時停止（R110.1）：錄音中才有作用；null 是取消（倒數中的「繼續錄」也是）。選了新的時間就取代原本的，倒數也收起</summary>
    public void SetStopTimer(DateTime? at)
    {
        lock (gate)
        {
            if (!IsRecording || stopAt == at) return;
            stopAt = at;
            stopCountdown = null;
        }
        Log.Info(at is DateTime t ? $"stop timer set, {(int)(t - DateTime.Now).TotalSeconds}s from now" : "stop timer cancelled");
        Notify();
    }

    /// <summary>有人在說話：重新計時、提醒收掉。回傳提醒有沒有收掉（畫面要重畫）</summary>
    bool MarkSpeechLocked()
    {
        lastSpeechAt = Elapsed;
        if (!IdlePrompt) return false;
        IdlePrompt = false;
        return true;
    }

    /// <summary>每秒檢查沒人說話多久（M§35）：回傳畫面要不要重畫、要不要自動停止</summary>
    (bool Changed, bool Stop) CheckIdle(RecordingWriter w)
    {
        if (!settings.IdleStop || IsPaused) return (false, false);
        // 即時逐字稿沒在跑時才看聲音（打字、關門也會算，只當備用，D115）
        var changed = !liveActive && SoundsLikeSpeech(w) && MarkSpeechLocked();
        var idle = Elapsed - lastSpeechAt;
        if (idle >= IdleStopSeconds) return (changed, true);
        var prompt = idle >= IdleRemindSeconds;
        if (prompt == IdlePrompt) return (changed, false);
        IdlePrompt = prompt;
        if (prompt) IdlePromptAppeared?.Invoke();
        return (true, false);
    }

    /// <summary>最近 1 秒有 30% 以上的音框像說話（M§35.1）：比背景（最近 30 秒的第 10 百分位）大 12 dB 而且高於 -50 dBFS，
    /// 或本身就高於 -40 dBFS（一開始就一直有人說話時，背景也是說話的音量）</summary>
    bool SoundsLikeSpeech(RecordingWriter w)
    {
        // 暫停麥克風時只看電腦聲音：麥克風最近的音量停在暫停前（M§90）
        for (var channel = Source == "both" && MicPaused ? 1 : 0; channel < (Source == "both" ? 2 : 1); channel++)
        {
            var levels = w.RecentLevels(channel);
            if (levels.Length < 20) continue;
            var sorted = (float[])levels.Clone();
            Array.Sort(sorted);
            var threshold = Math.Min(Math.Max(sorted[(int)((sorted.Length - 1) * 0.1)] + 12, -50), -40);
            var last = levels[^10..];
            if (last.Count(l => l > threshold) >= last.Length * 0.3) return true;
        }
        return false;
    }

    /// <summary>「知道了」：這一種提示這場錄音不再出現</summary>
    public void DismissLevelHint()
    {
        lock (gate)
        {
            if (Hint is not LevelHint hint) return;
            dismissedHints.Add(hint);
            Hint = null;
        }
        Notify();
    }

    /// <summary>
    /// 換麥克風（R58.2、M§38.3）：存成設定（之後的錄音也用這支，D130）；錄音中就接著用新的麥克風錄進同一個檔案。
    /// id 空的是系統預設。模擬錄音時音訊照樣從檔案來，只換顯示的裝置（FileSource 從停下的位置接著送）
    /// </summary>
    public void SwitchMicrophone(string id)
    {
        settings.Set(AppSettings.InputDeviceKey, id.Length == 0 ? null : id);
        IAudioSource? restart;
        lock (gate)
        {
            if (!IsRecording || !HasMic || !sources.TryGetValue(0, out var source)) return;
            if (source is IMicrophoneSource mic) mic.DeviceId = id;
            Log.Info("switching microphone");
            restart = BeginRestart(0, counted: false);
        }
        if (restart is not null) RestartSource(0, restart);
        Notify();
    }

    /// <summary>藍牙耳機的提醒按「知道了」：這場錄音不再出現</summary>
    public void DismissMicHint()
    {
        lock (gate)
        {
            if (MicHint is null) return;
            micHintDismissed = true;
            MicHint = null;
        }
        Notify();
    }

    /// <summary>
    /// 開始、重新開始之後：記下正在收音的麥克風，判斷藍牙耳機的提醒（R58.3、R58.4）。
    /// 只錄麥克風（現場會議）、麥克風是系統預設、實際收音的是藍牙、這場沒按過「知道了」才提醒。回傳畫面要不要重畫
    /// </summary>
    bool UpdateMicrophone()
    {
        MicrophoneDevice? device = null;
        if (HasMic && sources.GetValueOrDefault(0) is { } source)
        {
            if (source is IMicrophoneSource mic) device = mic.Current;
            else if (simulation is not null)
            {
                // 模擬錄音：照設定找（DEBUG 的 fakemic 給的假裝置），找不到就是系統預設
                var id = settings.InputDevice;
                device = (id.Length > 0 ? hooks.Microphones?.Invoke().FirstOrDefault(d => d.Id == id) : null) ?? hooks.DefaultMicrophone?.Invoke();
            }
        }
        MicHintInfo? hint = null;
        if (device is { IsBluetooth: true } && Source == "mic" && settings.InputDevice.Length == 0 && !micHintDismissed)
            hint = new MicHintInfo(device.Name, hooks.Microphones?.Invoke().FirstOrDefault(d => d.IsBuiltIn && d.Id != device.Id));
        var changed = device != MicDevice || hint != MicHint;
        MicDevice = device;
        MicHint = hint;
        if (hint is not null && !micHintNotified)
        {
            micHintNotified = true;
            MicHintAppeared?.Invoke(hint);
        }
        return changed;
    }

    public void Stop() => Stop(null);

    /// <summary>idleSince：沒人說話太久而自動停止（R48.2），最後有人說話的秒數；scheduled：到了定時停止的時間（R110.3）</summary>
    public void Stop(double? idleSince, bool scheduled = false)
    {
        Result result;
        ILiveTranscriber? finishing;
        double duration;
        long meetingId;
        List<IAudioSource> stopped;
        RecordingWriter w;
        lock (gate)
        {
            if (!IsRecording || MeetingId is not long id || writer is null || stopping) return;
            stopping = true;
            meetingId = id;
            stopped = [.. sources.Values];
            sources = [];
            w = writer;
        }
        // 停音源、等寫檔執行緒收尾都放在鎖外面：寫檔執行緒正在把最後一段交給即時逐字稿時，逐字稿的事件要拿同一把鎖，
        // 鎖裡 Join 會互等到永遠（測試的 FakeLive 在同一條執行緒上發事件，CI 偶爾整個卡死）；裝置停得慢時畫面也不會跟著凍住
        lock (sourceGate) foreach (var s in stopped) s.Stop();
        duration = w.Finish();
        lock (gate)
        {
            stopping = false;
            var file = w.Path;
            if (w.WriteFailed)
            {
                // 寫不進去時標頭的大小可能沒更新，照實際的檔案大小補上（復原流程也是這樣修）
                try { WavRepair.Repair(file); } catch (Exception e) when (e is IOException or WavRepair.RepairException) { }
                FailureMessage = L.T("錄音寫不進磁碟（可能是空間不足），已經停止錄音。停止前錄到的部分有保留，會照常轉錄。");
            }
            finishing = live;
            if (finishing is not null) finishingLives.Add(finishing);
            Cleanup();
            // 還沒繼續的那段到錄音結束（R116.7）
            var pauses = micPauses.Select(p => p with { End = p.End ?? duration }).Where(p => p.End > p.Start).ToList();
            result = new Result(meetingId, file, duration, null, idleSince, scheduled, pauses);
        }
        Log.Info($"recording stopped, {(int)duration}s");
        _ = Task.Run(() =>
        {
            try { finishing?.Finish(); } catch (Exception e) { Log.Error($"live finish failed: {e.GetType().Name}"); }
            if (finishing is not null) lock (gate) finishingLives.Remove(finishing);
            finishing?.Dispose();
            LiveFinished?.Invoke(meetingId, duration);
        });
        Notify();
        Finished?.Invoke(result);
    }

    void Begin(long meetingId, Func<IReadOnlyList<(int Channel, IAudioSource Source)>> makeSources)
    {
        try
        {
            paths.EnsureDirectories();
            // 檔名帶會議 id：當掉後可以接回原本的會議（復原流程）
            var path = System.IO.Path.Combine(paths.Recording, $"{meetingId}-{Guid.NewGuid()}.wav");
            var channels = Source == "both" ? 2 : 1;
            var newWriter = new RecordingWriter(path, channels);
            // 一開始先暫停麥克風（R116.8）：音源開始送資料前就把麥克風那一聲道設成 0。等下面 SetMicPaused 才設的話，
            // 開電腦聲音那段時間麥克風已經在送，開頭會錄進一小段（CI 的模擬錄音是一整塊 0.1 秒）。只有一個音源啟動成功時再打開
            var micPausedAtStart = settings.MicPausedAtStart && channels == 2;
            if (micPausedAtStart) newWriter.SetMicMuted(true);
            var started = new Dictionary<int, IAudioSource>();
            var warnings = new List<string>();
            var denied = false;
            // 先接好每個聲道的接收，再開始：模擬錄音的第二個聲道是第一個的鏡像（MirroredSource），第一個一開始就送資料，
            // 第二個還沒接上的話開頭那幾段會丟掉，兩個聲道對不齊（2026-10-22 CI 的 macOS 機器比較慢時看到）
            var made = makeSources();
            foreach (var (channel, source) in made)
            {
                var c = channel;
                source.OnSamples = samples => newWriter.Append(c, samples);
                source.OnInterruption = () => ScheduleRestart(c);
            }
            foreach (var (channel, source) in made)
            {
                try
                {
                    source.Start();
                    started[channel] = source;
                }
                catch (Exception e)
                {
                    if (e is CaptureException { AccessDenied: true }) denied = true;
                    warnings.Add(e.Message);
                }
            }
            if (started.Count == 0)
            {
                newWriter.Finish();
                File.Delete(path);
                if (denied)
                {
                    Abort(meetingId, permission: true);
                    return;
                }
                throw new CaptureException(warnings.FirstOrDefault() ?? L.T("開始錄音"));
            }
            if (warnings.Count > 0) FailureMessage = L.F("有一個音源沒辦法啟動，只錄到另一個：%@", string.Join(L.T("；"), warnings));
            if (micPausedAtStart && started.Count != 2) newWriter.SetMicMuted(false);
            newWriter.OnMix = tap.Handle;
            newWriter.Start();
            writer = newWriter;
            sources = started;
            warnedLowDisk = false;
            CheckDiskSpace(newWriter, starting: true);
            MeetingId = meetingId;
            StartedAt = DateTime.Now;
            Elapsed = 0;
            ElapsedSeconds = 0;
            Hint = null;
            dismissedHints.Clear();
            notifiedHints.Clear();
            (micHintDismissed, micHintNotified) = (false, false);
            MicHint = null;
            (noisySeconds, quietSeconds) = (0, 0);
            (playing, SystemCulprit, lastPlayingCheck) = (null, null, DateTime.MinValue);
            lastSpeechAt = 0;
            liveActive = false;
            liveRestarts = 0;
            IdlePrompt = false;
            liveLines.Clear();
            VolatileText = "";
            SystemSilent = false;
            IsPaused = false;
            MicPaused = false;
            micPauses.Clear();
            IsRecording = true;
            // 一開始先暫停麥克風（R116.8、M§90.3）：兩個音源都啟動了才暫停，只剩麥克風時暫停就什麼都沒錄到
            if (micPausedAtStart && sources.Count == 2) SetMicPaused(true);
            generation++;
            keepAwake = power.KeepAwake(L.T("拾音正在錄音"));
            var current = generation;
            timer = new Timer(_ => Tick(current), null, 50, 50);
            if (settings.LiveTranscription) StartLive(newWriter, meetingId, restarted: false);
            StartLanguageDetection(meetingId);
            Log.Info($"recording started ({Source})");
            UpdateMicrophone();
        }
        catch (Exception e)
        {
            Abort(meetingId, message: L.F("沒辦法開始錄音：%@", e.Message));
            return;
        }
        Notify();
        Started?.Invoke();
    }

    void StartLive(RecordingWriter w, long meetingId, bool restarted)
    {
        var language = Language;
        var current = generation;
        LiveStatus = L.T("正在準備即時逐字稿…");
        liveActive = false;
        _ = Task.Run(() =>
        {
            ILiveTranscriber? created;
            try { created = hooks.MakeLive(language); }
            catch (Exception e)
            {
                lock (gate) if (generation == current && Language == language)
                    LiveStatus = L.F("即時逐字稿沒辦法啟動（%@），錄音照常進行，錄完會正式轉錄", e.Message);
                Notify();
                return;
            }
            if (created is null)
            {
                lock (gate) if (generation == current) LiveStatus = "";
                Notify();
                return;
            }
            lock (gate)
            {
                // 準備期間錄音停了、或又換了語言
                if (generation != current || !IsRecording || Language != language)
                {
                    created.Dispose();
                    return;
                }
                live = created;
                // 中途重新開始時，新的辨識從 0 秒算，要加上接上音訊時已經錄了多久
                if (restarted) created.Offset = w.RecordedSeconds;
                created.Volatile += text =>
                {
                    text = settings.Script(text, Language);   // 中文會議用簡體時轉成簡體（M§47.2）
                    lock (gate)
                    {
                        if (live != created) return;
                        // 有新的字就是有人在說話（M§35.1）
                        if (text.Length > 0 && text != VolatileText) MarkSpeechLocked();
                        VolatileText = text;
                    }
                    Notify();
                };
                created.Final += (start, end, text) =>
                {
                    text = settings.Script(text, language);
                    lock (gate)
                    {
                        if (live == created)
                        {
                            liveLines.Add(new LiveLine(start, end, text));
                            if (text.Length > 0) MarkSpeechLocked();
                        }
                        // 停止時才定稿的最後一句照樣存進逐字稿；換語言丟掉的舊辨識不要
                        else if (!finishingLives.Contains(created)) return;
                    }
                    LiveFinal?.Invoke(meetingId, start, end, text);
                    Notify();
                };
                created.Ended += e => LiveEnded(created, e, w, meetingId);
                tap.SetLive(created);
                LiveStatus = "";
                liveActive = true;
            }
            Notify();
        });
    }

    /// <summary>
    /// 即時逐字稿自己中斷了（辨識出錯）：接著重新開始，一場最多 3 次。liveActive 要改掉：沒人說話多久改看聲音，
    /// 不然還在開的會 30 分鐘後會被當成沒人說話、自動停止（M§35.1，2026-12-22 審查）
    /// </summary>
    void LiveEnded(ILiveTranscriber ended, Exception error, RecordingWriter w, long meetingId)
    {
        Log.Error($"live transcription ended: {error.GetType().Name}");
        lock (gate)
        {
            if (live != ended) return;   // 換了語言、錄音停了：那邊會收
            live = null;
            tap.SetLive(null);
            liveActive = false;
            VolatileText = "";
            if (IsRecording && !stopping && MeetingId == meetingId)
            {
                if (liveRestarts < LiveRestartLimit)
                {
                    liveRestarts++;
                    Log.Info($"live transcription restarting ({liveRestarts})");
                    StartLive(w, meetingId, restarted: true);
                }
                else LiveStatus = L.T("即時逐字稿中斷了，錄音照常進行，錄完會正式轉錄");
            }
        }
        // 這裡是它自己的執行緒，Dispose 會等那條執行緒結束：換一條做
        _ = Task.Run(ended.Dispose);
        Notify();
    }

    // MARK: 自動偵測主要語言（M§18.8、R16、D21）

    /// <summary>開始錄音後收集約 10 秒有聲音的片段，判斷是中文、英文還是日文；跟目前不同而且有把握才切換，只判斷一次</summary>
    void StartLanguageDetection(long meetingId)
    {
        LanguageSwitch = null;
        if (hooks.DetectLanguage is not { } detect) return;
        var current = generation;
        tap.SetDetector(new LanguageCollector(samples => _ = Task.Run(() =>
        {
            Dictionary<MeetingLanguage, double>? probabilities = null;
            try { probabilities = detect(samples); }
            catch (Exception e) { Log.Error($"language detection failed: {e.GetType().Name}"); }
            ApplyDetection(probabilities, meetingId, current);
        })));
    }

    void ApplyDetection(Dictionary<MeetingLanguage, double>? probabilities, long meetingId, long current)
    {
        lock (gate)
        {
            tap.SetDetector(null);
            if (!IsRecording || MeetingId != meetingId || generation != current || probabilities is null || probabilities.Count == 0) return;
            Log.Info("language detection: " + string.Join(", ", probabilities.OrderBy(p => p.Key.Code(), StringComparer.Ordinal)
                .Select(p => $"{p.Key.Code()} {p.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}")));
            var best = probabilities.OrderByDescending(p => p.Value).First();
            // 同一個語系不切（M§41.4）：例如粵語會議偵測成中文
            if (best.Key.Profile.Family == Language.Profile.Family || best.Value < LanguageCollector.Threshold) return;
            var from = Language;
            SwitchLanguageLocked(best.Key, LanguageSource.Detected);
            LanguageSwitch = (from, best.Key);
        }
        Notify();
    }

    /// <summary>錄音中換會議語言：即時逐字稿用新的語言重新開始（之前的逐字稿保留，錄完會正式轉錄）</summary>
    public void SwitchLanguage(MeetingLanguage language, LanguageSource source)
    {
        lock (gate) SwitchLanguageLocked(language, source);
        Notify();
    }

    void SwitchLanguageLocked(MeetingLanguage language, LanguageSource source)
    {
        if (!IsRecording || MeetingId is not long id || writer is null || stopping || language == Language) return;
        Language = language;
        LanguageSwitch = null;
        tap.SetDetector(null);
        LanguageChanged?.Invoke(id, language, source);
        if (!settings.LiveTranscription) return;
        tap.SetLive(null);
        // 舊的辨識收尾送來的是用錯的語言聽的，不加進逐字稿（live 換掉後它的事件會被略過）
        var old = live;
        live = null;
        liveActive = false;
        VolatileText = "";
        if (old is not null) _ = Task.Run(() => { old.Finish(); old.Dispose(); });
        StartLive(writer, id, restarted: true);
    }

    // MARK: 每 0.05 秒

    void Tick(long current)
    {
        var changed = false;
        var stop = false;
        var scheduled = false;
        var due = false;
        double? idleSince = null;
        // 看門狗決定要重新連接的音源：放掉鎖才做
        List<(int Channel, IAudioSource Source)>? restartsDue = null;
        lock (gate)
        {
            if (generation != current || stopping || writer is not { } w) return;
            if (w.WriteFailed) stop = true;
            // 定時停止（M§84）：放在整秒的判斷外面，暫停時 Elapsed 不走也要停。時間到先倒數，倒數完才停（R110.3）
            else if (stopCountdown is DateTime end && DateTime.Now >= end)
            {
                Log.Info("recording stopped at the scheduled time");
                (stop, scheduled) = (true, true);
            }
            else
            {
                if (stopAt is DateTime at && stopCountdown is null && DateTime.Now >= at)
                {
                    stopCountdown = DateTime.Now.AddSeconds(StopCountdownSeconds);
                    (due, changed) = (true, true);
                    Log.Info("stop timer reached, counting down");
                }
                Elapsed = w.RecordedSeconds;
                var seconds = (int)Elapsed;
                if (seconds != ElapsedSeconds)
                {
                    ElapsedSeconds = seconds;
                    changed = true;
                    changed |= CheckLevels(w);
                    var idle = CheckIdle(w);
                    changed |= idle.Changed;
                    // 「一直在重新連接」1 分鐘沒再重新連接就收起（M§50.1）
                    var warning = DeviceWarning;
                    UpdateDeviceWarning();
                    changed |= warning != DeviceWarning;
                    if (idle.Stop)
                    {
                        Log.Info($"recording auto-stopped after {(int)(Elapsed - lastSpeechAt)}s without speech");
                        (stop, idleSince) = (true, lastSpeechAt);
                    }
                }
                var silent = SystemSilent;
                if (Source == "both")
                {
                    MicLevel = w.Level(0);
                    SystemLevel = w.Level(1);
                    silent = w.Silence(1) > 15;
                }
                else if (Source == "system")
                {
                    SystemLevel = w.Level(0);
                    silent = w.Silence(0) > 15;
                }
                else MicLevel = w.Level(0);
                if (silent != SystemSilent) { SystemSilent = silent; changed = true; }
                changed |= Watchdog(w, ref restartsDue);
                if (DateTime.UtcNow - lastDiskCheck >= TimeSpan.FromSeconds(30)) changed |= CheckDiskSpace(w, starting: false);
            }
        }
        if (stop) Stop(idleSince, scheduled);
        else
        {
            if (changed) Notify();
            if (due) StopTimerDue?.Invoke();
            if (restartsDue is not null)
            {
                foreach (var (channel, source) in restartsDue) RestartSource(channel, source);
                Notify();
            }
        }
    }

    /// <summary>收音提醒（M§26.1）：每秒看麥克風最近 30 秒的音量。第 90 百分位是說話的音量、第 10 百分位是背景</summary>
    bool CheckLevels(RecordingWriter w)
    {
        if (IsPaused) return false;
        var system = CheckSystemCapture(w);
        var silent = false;
        float speech = 0, background = 0;
        var frames = 0;
        // 暫停麥克風時麥克風的提醒都不出現（M§90）
        if (HasMic && !MicPaused)
        {
            silent = w.Silence(0) > 10;
            var levels = w.RecentLevels(0);
            Array.Sort(levels);
            frames = levels.Length;
            if (levels.Length >= 300)
            {
                speech = levels[(int)((levels.Length - 1) * 0.9)];
                background = levels[(int)((levels.Length - 1) * 0.1)];
                noisySeconds = background > -36 ? noisySeconds + 1 : 0;
                // 說話比背景大 4 dB 以上才算有人在說話（完全安靜時聲音很平），不是安靜的停頓
                quietSeconds = speech < -50 && speech - background >= 4 ? quietSeconds + 1 : 0;
            }
        }
        // 優先順序同 Mac（M§51.1）：麥克風沒有收到聲音 → 錄不到電腦聲音 → 聲音太小 → 背景太吵
        LevelHint? hint = silent ? LevelHint.Silent : system ?? (quietSeconds >= 60 ? LevelHint.Quiet : noisySeconds >= 45 ? LevelHint.Noisy : null);
        var shown = hint is LevelHint h && dismissedHints.Contains(h) ? null : hint;
        LevelCheck = new()
        {
            ["speech"] = speech, ["background"] = background, ["frames"] = frames, ["silentSeconds"] = HasMic ? w.Silence(0) : 0,
            ["noisySeconds"] = noisySeconds, ["quietSeconds"] = quietSeconds, ["hint"] = shown?.ToString().ToLowerInvariant() ?? "",
            ["systemSilentSeconds"] = HasSystem ? w.Silence(Source == "both" ? 1 : 0) : 0, ["playingApp"] = playing?.Name ?? "",
            ["micPaused"] = MicPaused,
        };
        if (shown == Hint) return false;
        // 是哪個 app 在提示出現時決定，之後不跟著變（R75.4）
        if (shown is LevelHint.SystemElsewhere or LevelHint.SystemMissing) SystemCulprit = playing;
        Hint = shown;
        // 第一次出現才通知（R42.1）；提示消失又出現不再通知
        if (shown is LevelHint appeared && notifiedHints.Add(appeared)) HintAppeared?.Invoke(appeared);
        return true;
    }

    /// <summary>錄不到電腦聲音（R75.3、design-windows §11.18）：電腦聲音那一聲道全是 0 超過 10 秒時，每 2 秒看一次
    /// 有沒有 app 正在出聲（看得到實際的音量，開著但靜音的不算）。有的話：不在預設裝置上是 SystemElsewhere，在的話是 SystemMissing</summary>
    LevelHint? CheckSystemCapture(RecordingWriter w)
    {
        if (!HasSystem || hooks.PlayingApps is null) return null;
        if (w.Silence(Source == "both" ? 1 : 0) < SystemMissingSeconds)
        {
            playing = null;
            return null;
        }
        if (DateTime.UtcNow - lastPlayingCheck >= TimeSpan.FromSeconds(2))
        {
            lastPlayingCheck = DateTime.UtcNow;
            IReadOnlyList<PlayingApp> apps;
            try { apps = hooks.PlayingApps(); }
            catch (Exception e) { Log.Error($"playing apps: {e.GetType().Name}"); apps = []; }
            // 先寫會議 app，再寫瀏覽器、其他（R75.4）
            playing = apps.OrderBy(a => a.Kind switch { "meeting" => 0, "browser" => 1, _ => 2 }).FirstOrDefault();
        }
        return playing is null ? null : playing.OnDefault ? LevelHint.SystemMissing : LevelHint.SystemElsewhere;
    }

    /// <summary>開始錄音時剩不到 1 GB、錄音中剩不到 300 MB 就提醒（錄音照常進行；寫不進去時 Tick 會停止錄音）</summary>
    bool CheckDiskSpace(RecordingWriter w, bool starting)
    {
        lastDiskCheck = DateTime.UtcNow;
        if (hooks.AvailableBytes(paths.Recording) is not long available) return false;
        if (available >= (starting ? 1_000_000_000 : 300_000_000) || (!starting && warnedLowDisk)) return false;
        if (!starting) warnedLowDisk = true;
        // 16 kHz、16 位元：單聲道每小時約 115 MB，雙聲道約 230 MB
        var bytesPerMinute = RecordingWriter.SampleRate * 2 * w.Channels * 60;
        var minutes = (int)(available / bytesPerMinute);
        Log.Info($"low disk space: {available / 1_000_000} MB");
        var message = L.F("磁碟只剩 %@，大約只能錄 %lld 分鐘。空間用完時會自動停止錄音，已經錄到的部分會保留。", ByteCount(available), minutes);
        FailureMessage = FailureMessage is null ? message : FailureMessage + "\n\n" + message;
        return true;
    }

    /// <summary>檔案大小的寫法（同 Mac 的 ByteCountFormatter .file：十進位）</summary>
    public static string ByteCount(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1) { value /= 1000; unit++; }
        return unit == 0 ? $"{bytes} bytes" : value.ToString(unit >= 3 ? "0.##" : "0.#", System.Globalization.CultureInfo.InvariantCulture) + " " + units[unit];
    }

    // MARK: 換裝置、看門狗（M§20.2、R18.2、D25；節奏 M§50.1）

    /// <summary>60 秒內已經重新連接 n 次，下一次等多久：前兩次 0.3 秒，之後 2、4、8、16 秒，最多 30 秒（M§50.1、R74.2）</summary>
    public static double RestartDelay(int n) => n < 3 ? 0.3 : Math.Min(30, Math.Pow(2, n - 2));

    /// <summary>這個聲道 60 秒內重新連接了幾次（順便丟掉更早的）</summary>
    int RecentRestarts(int channel, DateTime now)
    {
        if (!restarts.TryGetValue(channel, out var times)) return 0;
        times.RemoveAll(t => now - t >= TimeSpan.FromSeconds(60));
        return times.Count;
    }

    /// <summary>裝置切換時通知會連續來好幾次，等一下沒有新的通知再重新開始；一直重新連接時等久一點</summary>
    void ScheduleRestart(int channel)
    {
        CancellationTokenSource cts;
        double delay;
        lock (gate)
        {
            if (!IsRecording) return;
            pendingRestarts.GetValueOrDefault(channel)?.Cancel();
            pendingRestarts[channel] = cts = new CancellationTokenSource();
            delay = RestartDelay(RecentRestarts(channel, DateTime.UtcNow));
        }
        _ = Task.Delay(TimeSpan.FromSeconds(delay), cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            IAudioSource? restart;
            lock (gate)
            {
                if (pendingRestarts.GetValueOrDefault(channel) != cts) return;
                pendingRestarts.Remove(channel);
                restart = BeginRestart(channel);
            }
            if (restart is not null) RestartSource(channel, restart);
            Notify();
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// 重新連接的前半（拿著 gate）：算次數、記下這個音源正在重新連接，回傳要重開的音源，呼叫的人放掉鎖之後交給 RestartSource。
    /// 不用做時是 null：沒在錄、正在停；這個音源已經在重新連接（做完會再來一次）。counted：算進重新連接的次數（使用者換麥克風不算）
    /// </summary>
    IAudioSource? BeginRestart(int channel, bool counted = true)
    {
        if (!IsRecording || stopping || !sources.TryGetValue(channel, out var source)) return null;
        if (counted)
        {
            if (!restarts.TryGetValue(channel, out var times)) restarts[channel] = times = [];
            times.Add(DateTime.UtcNow);
        }
        if (restarting.ContainsKey(source))
        {
            restarting[source] = true;
            return null;
        }
        restarting[source] = false;
        return source;
    }

    /// <summary>
    /// 重新連接的後半，不能拿著 gate 呼叫（design-windows §6：鎖裡不等別的執行緒）：停、開音源會等收音的執行緒，那條執行緒可能正在等 gate
    /// （OnInterruption → ScheduleRestart）；藍牙裝置開得慢的時候，讀狀態的畫面、Tick 也不會跟著卡住。source 是 BeginRestart 給的。
    /// 輪到的時候錄音已經停了（Stop 把音源拿走、停掉了）就不再開
    /// </summary>
    void RestartSource(int channel, IAudioSource source)
    {
        while (true)
        {
            var ran = false;
            string? error = null;
            lock (sourceGate)
            {
                bool current;
                lock (gate) current = IsRecording && !stopping && sources.GetValueOrDefault(channel) == source;
                if (current)
                {
                    ran = true;
                    try { source.Restart(); }
                    catch (Exception e)
                    {
                        // 錄音不停：另一個音源照常錄，雙聲道時這段會補靜音；看門狗再試
                        error = e.Message;
                        Log.Error($"audio source {channel} restart failed: {e.GetType().Name}");
                    }
                }
            }
            lock (gate)
            {
                var again = restarting.Remove(source, out var more) && more;
                if (!ran || !IsRecording || stopping || sources.GetValueOrDefault(channel) != source) return;
                if (error is null)
                {
                    reconnectErrors.Remove(channel);
                    Log.Info($"audio source {channel} restarted");
                }
                else reconnectErrors[channel] = error;
                restartedAt[channel] = DateTime.UtcNow;
                UpdateDeviceWarning();
                if (channel == 0) UpdateMicrophone();
                if (!again) return;
                restarting[source] = false;
            }
        }
    }

    /// <summary>
    /// 音源超過 3 秒沒送資料：提示並重新連接；重新連接完 5 秒內、等著重新連接時不再重開（R74.1），
    /// 重試的間隔 max(5, 重新連接的節奏)；收到資料後提示消失
    /// </summary>
    bool Watchdog(RecordingWriter w, ref List<(int Channel, IAudioSource Source)>? restartsDue)
    {
        if (simulationEnded) return false;
        var now = DateTime.UtcNow;
        var before = DeviceWarning;
        foreach (var channel in sources.Keys.Order().ToList())
        {
            if (w.SecondsSinceSamples(channel) > 3)
            {
                if (!reconnecting.ContainsKey(channel))
                {
                    Log.Info($"audio source {channel} stalled");
                    reconnecting[channel] = DateTime.MinValue;
                    UpdateDeviceWarning();
                }
                if (pendingRestarts.ContainsKey(channel) || restarting.ContainsKey(sources[channel])) continue;
                if (restartedAt.TryGetValue(channel, out var done) && now - done < TimeSpan.FromSeconds(5)) continue;
                var interval = TimeSpan.FromSeconds(Math.Max(5, RestartDelay(RecentRestarts(channel, now))));
                if (now - reconnecting[channel] < interval) continue;
                reconnecting[channel] = now;
                if (BeginRestart(channel) is { } restart) (restartsDue ??= []).Add((channel, restart));
            }
            else if (reconnecting.Remove(channel))
            {
                reconnectErrors.Remove(channel);
                Log.Info($"audio source {channel} recovered");
                UpdateDeviceWarning();
            }
        }
        RestartIfMicSendsZeros(w, now, ref restartsDue);
        return before != DeviceWarning;
    }

    /// <summary>
    /// 麥克風還在送資料、但送的完全是 0（這場稍早有過聲音）：重新連接一次（M§20.2、R18.8）。真的麥克風一定有底噪，
    /// 完全是 0 是裝置那頭斷了但音源沒停、看門狗看不到。收音提醒（R24.3）照舊；還是 0 就至少隔 ZeroRetrySeconds 再試。
    /// 一開始就是 0 的（硬體靜音）、自己暫停麥克風（寫檔那邊不累計無聲的秒數）不重試
    /// </summary>
    void RestartIfMicSendsZeros(RecordingWriter w, DateTime now, ref List<(int Channel, IAudioSource Source)>? restartsDue)
    {
        if (!HasMic || IsPaused || MicPaused || !sources.TryGetValue(0, out var mic) || !w.HasHeard(0) || w.Silence(0) <= ZeroRestartSeconds)
        {
            zeroRestartAt = null;
            return;
        }
        if (pendingRestarts.ContainsKey(0) || reconnecting.ContainsKey(0) || restarting.ContainsKey(mic)) return;
        var interval = TimeSpan.FromSeconds(Math.Max(ZeroRetrySeconds, RestartDelay(RecentRestarts(0, now))));
        if (zeroRestartAt is DateTime last && now - last < interval) return;
        zeroRestartAt = now;
        Log.Info($"microphone sent only zeros for {(int)w.Silence(0)} s, reconnecting");
        if (BeginRestart(0) is { } restart) (restartsDue ??= []).Add((0, restart));
    }

    /// <summary>提示列（M§50.1）：重新連接失敗的原因 ＞ 一直在重新連接（60 秒內 3 次以上）＞ 正在重新連接…</summary>
    void UpdateDeviceWarning()
    {
        bool IsMic(int channel) => Source != "system" && channel == 0;
        var now = DateTime.UtcNow;
        int? stalled = reconnecting.Count > 0 ? reconnecting.Keys.Min() : null;
        int? flapping = sources.Keys.Order().Where(c => RecentRestarts(c, now) >= 3).Select(c => (int?)c).FirstOrDefault();
        string? warning = null;
        if (stalled is int s && reconnectErrors.TryGetValue(s, out var reason))
            warning = IsMic(s) ? L.F("麥克風沒有送出聲音，重新連接失敗：%@。會繼續重試，錄音沒有停", reason)
                : L.F("電腦聲音的擷取中斷了，重新連接失敗：%@。會繼續重試，錄音沒有停", reason);
        else if (flapping is int f)
            warning = IsMic(f) ? L.T("麥克風一直在重新連接，錄音可能斷斷續續。藍牙耳機的麥克風常這樣，可以點上面的麥克風名稱換成內建麥克風。")
                : L.T("電腦聲音的擷取一直在重新連接，錄音可能斷斷續續。");
        else if (stalled is int r)
            warning = IsMic(r) ? L.T("麥克風沒有送出聲音，正在重新連接…") : L.T("電腦聲音的擷取中斷了，正在重新連接…");
        DeviceWarning = warning;
    }

    void Abort(long meetingId, bool permission = false, string? message = null)
    {
        if (permission) PermissionDenied = true;
        if (message is not null) FailureMessage = message;
        var result = new Result(meetingId, null, 0, null);
        _ = Task.Run(() =>
        {
            Notify();
            Finished?.Invoke(result);
        });
    }

    void Cleanup()
    {
        timer?.Dispose();
        timer = null;
        generation++;
        foreach (var p in pendingRestarts.Values) p.Cancel();
        pendingRestarts.Clear();
        restarting.Clear();
        restarts.Clear();
        restartedAt.Clear();
        zeroRestartAt = null;
        reconnecting.Clear();
        reconnectErrors.Clear();
        DeviceWarning = null;
        keepAwake?.Dispose();
        keepAwake = null;
        writer = null;
        live = null;
        liveActive = false;
        IdlePrompt = false;
        stopAt = null;
        stopCountdown = null;
        simulation = null;
        tap.SetLive(null);
        tap.SetDetector(null);
        LanguageSwitch = null;
        Hint = null;
        MicDevice = null;
        MicHint = null;
        MeetingId = null;
        StartedAt = null;
        IsRecording = false;
        IsPaused = false;
        MicLevel = 0;
        SystemLevel = 0;
        VolatileText = "";
        LiveStatus = "";
    }

    /// <summary>錄音的單聲道混音要同時送給即時逐字稿和語言偵測；寫檔的執行緒呼叫 Handle</summary>
    sealed class MixTap
    {
        readonly object gate = new();
        ILiveTranscriber? live;
        LanguageCollector? detector;

        public void SetLive(ILiveTranscriber? value) { lock (gate) live = value; }
        public void SetDetector(LanguageCollector? value) { lock (gate) detector = value; }

        public void Handle(float[] samples)
        {
            ILiveTranscriber? l;
            LanguageCollector? d;
            lock (gate) (l, d) = (live, detector);
            l?.Feed(samples);
            d?.Feed(samples);
        }
    }
}

/// <summary>收音提醒的文字（R42）：錄音畫面、系統匣、通知共用（同 Mac 的 Recorder.LevelHint.text）</summary>
public static class LevelHints
{
    /// <summary>app：錄不到電腦聲音的那兩種要寫出是哪個 app、哪個裝置（R75.3）</summary>
    public static string Text(this Recorder.LevelHint hint, Recorder.PlayingApp? app = null) => hint switch
    {
        Recorder.LevelHint.Silent => L.T("麥克風沒有收到聲音：可能被靜音、被其他 app 佔用，或選錯了麥克風。可以在設定的「錄音」換一個。"),
        Recorder.LevelHint.Quiet => L.T("聲音有點小：手機或筆電放近說話的人一點。"),
        Recorder.LevelHint.SystemElsewhere when app is not null =>
            L.F("%1$@ 的聲音從「%2$@」播出，拾音錄的是預設的「%3$@」，所以錄不到。請把 Windows 的預設輸出裝置改成「%2$@」（設定 → 系統 → 音效 → 輸出），或在 %1$@ 裡把喇叭改成預設的裝置。", app.Name, app.DeviceName, app.DefaultDeviceName),
        Recorder.LevelHint.SystemElsewhere or Recorder.LevelHint.SystemMissing => L.F("%@ 正在播放聲音，但拾音錄不到電腦的聲音。", app?.Name ?? L.T("其他 app")),
        _ => L.T("背景有點吵，說話者可能分不準。錄完可以用「重新辨識說話者」告訴拾音大約幾個人。"),
    };
}

/// <summary>藍牙耳機的提醒（R58.3）：錄音畫面、系統匣、通知共用（同 Mac 的 §38.4）</summary>
public static class MicHints
{
    public static string Text(string name) => L.F("正在用「%@」收音：這是藍牙耳機的麥克風，人不在旁邊時錄不到現場的聲音。", name);
}
