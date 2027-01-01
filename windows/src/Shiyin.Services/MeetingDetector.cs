using Shiyin.Localization;

namespace Shiyin.Services;

/// <summary>哪些 app 正在用麥克風（Windows 看收音的工作階段和隱私設定的使用紀錄，design-windows §12.4、D309）</summary>
public interface IMicrophoneUsage
{
    /// <summary>正在用麥克風的 app：封裝的 app 是套件家族名稱，桌面 app 是執行檔名稱（小寫）。拾音自己不算</summary>
    IReadOnlySet<string> AppsUsingMicrophone();
}

/// <summary>
/// 偵測線上會議（M§21.7、M§153、R19.4、R184，同 Mac 的 MeetingDetector）：每 2 秒看哪些會議 app 在用麥克風，交給 MeetingCalls 判斷；
/// 要提醒、要自動開始、會議好像結束了，都交給 App
/// </summary>
public sealed class MeetingDetector
{
    public sealed record MeetingApp(string Id, string Name);

    public abstract record Prompt(MeetingApp App)
    {
        public sealed record Start(MeetingApp App) : Prompt(App);
        /// <summary>設定是自動開始（R184）：倒數完開始錄</summary>
        public sealed record AutoStart(MeetingApp App) : Prompt(App);
        /// <summary>倒數完、按了「開始錄音」卻開始不了（沒有麥克風權限、音源開不起來，R184.2）</summary>
        public sealed record StartFailed(MeetingApp App) : Prompt(App);
        public sealed record Stop(MeetingApp App) : Prompt(App);
    }

    /// <summary>偵測到線上會議時（R184.1）</summary>
    public enum Mode { Remind, Auto, Off }

    /// <summary>已知的會議 app（確切名稱待 T-W8 在真的電腦上確認）</summary>
    public static readonly Dictionary<string, string> MeetingApps = new()
    {
        ["zoom.exe"] = "Zoom", ["msteams_8wekyb3d8bbwe"] = "Microsoft Teams", ["ms-teams.exe"] = "Microsoft Teams", ["teams.exe"] = "Microsoft Teams",
        ["ciscocollabhost.exe"] = "Webex", ["webex.exe"] = "Webex", ["atmgr.exe"] = "Webex",
        ["slack.exe"] = "Slack", ["line.exe"] = "LINE", ["discord.exe"] = "Discord",
    };

    /// <summary>瀏覽器：可能在開 Google Meet</summary>
    public static readonly Dictionary<string, string> Browsers = new()
    {
        ["chrome.exe"] = "Chrome", ["msedge.exe"] = "Edge", ["firefox.exe"] = "Firefox", ["brave.exe"] = "Brave",
        ["thebrowsercompany.arc"] = "Arc", ["opera.exe"] = "Opera", ["vivaldi.exe"] = "Vivaldi",
    };

    public const string MutedKey = "meetingDetectionMuted";

    readonly IMicrophoneUsage usage;
    readonly AppSettings settings;
    readonly Func<DateTime> clock;
    readonly object gate = new();
    MeetingCalls calls = new();
    Timer? timer;
    /// <summary>看過第一次了（拾音剛打開、剛從「不用管」改回來時是 false）</summary>
    public bool Watching { get; private set; }

    /// <summary>要提醒時（AppController 決定用通知還是小視窗）。在背景執行緒觸發</summary>
    public event Action<Prompt>? Prompted;
    /// <summary>自動開始這場錄音的 app 不到 1 分鐘就不用麥克風了（R184.4）。在背景執行緒觸發，排在同一次的 Prompted 前面</summary>
    public event Action<MeetingApp>? Brief;
    public Func<bool> IsRecording { get; set; } = () => false;
    /// <summary>現在有會議 app 在用麥克風（R95：倒數時會議又開始了就不停止，同 Mac 的 meetingAppActive）</summary>
    public bool MeetingAppActive { get { lock (gate) return calls.Active; } }
    /// <summary>DEBUG 的 meetingapp：模擬某個 app 開始、停止用麥克風</summary>
    public Dictionary<string, bool> Simulated { get; } = [];

    public MeetingDetector(IMicrophoneUsage usage, AppSettings settings, Func<DateTime>? clock = null)
    {
        (this.usage, this.settings) = (usage, settings);
        this.clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>存兩個鍵（M§153.1）：舊版讀到「自動」時是「提醒我」</summary>
    public static Mode ModeOf(bool detects, bool autoRecords) => !detects ? Mode.Off : autoRecords ? Mode.Auto : Mode.Remind;
    public Mode Setting => ModeOf(settings.MeetingDetection, settings.MeetingAutoRecord);

    /// <summary>自動開始錄，還是用問的（R184.3、R184.7）：瀏覽器用麥克風不一定是在開會；這次通話錄過一段、自己停掉的不能又開始</summary>
    public static bool StartsItself(string id, bool recorded, Mode mode) => mode == Mode.Auto && !recorded && MeetingApps.ContainsKey(id);

    /// <summary>現在正在用麥克風（倒數時每 0.5 秒看一次）</summary>
    public bool IsUsing(string id) { lock (gate) return calls.IsUsing(id); }
    /// <summary>因為這個 app 開會才開始錄的（按了提醒、自動開始，M§153.2）</summary>
    public void StartedRecording(string id, bool automatically) { lock (gate) calls.StartedRecording(id, automatically); }
    public void Forget(string id) { lock (gate) calls.Forget(id); }
    public void AskLater(string id) { lock (gate) calls.AskLater(id); }
    /// <summary>以前存的可能是同一個 app 的另一個名字（ms-teams.exe）</summary>
    public List<string> Muted => [.. settings.StringList(MutedKey).Select(x => Known(x) ?? x).Distinct()];

    public void Mute(string id)
    {
        settings.Set(MutedKey, Muted.Append(id).Distinct());
    }

    public void Unmute(string id) => settings.Set(MutedKey, Muted.Where(x => x != id));

    public static string DisplayName(string id) =>
        MeetingApps.TryGetValue(id, out var name) ? name : Browsers.TryGetValue(id, out var browser) ? L.F("%@（可能是 Google Meet）", browser) : id;

    /// <summary>
    /// 已知名單裡的 ID：完全相同；封裝的 app 的套件家族名稱比對前綴（Arc 的套件家族名稱後面有發行者代碼）。
    /// 同一個 app 有好幾個名字的（Teams 的套件和執行檔、新舊版的 Webex）一律用第一個，才不會當成兩個 app、問兩次
    /// </summary>
    public static string? Known(string id)
    {
        var lower = id.ToLowerInvariant();
        var all = MeetingApps.Concat(Browsers);
        return all.FirstOrDefault(a => lower == a.Key || lower.StartsWith(a.Key + "_", StringComparison.Ordinal)) is { Key: not null, Value: var name } ? all.First(a => a.Value == name).Key : null;
    }

    public void Start() => timer ??= new Timer(_ => Tick(), null, 2000, 2000);

    public void Stop()
    {
        timer?.Dispose();
        timer = null;
    }

    public void Tick()
    {
        List<MeetingCalls.Event> events;
        var mode = Setting;
        var muted = Muted.ToHashSet();
        lock (gate)
        {
            // 「不用管」：是不看了，不是大家都停了。當成都停了的話，正在錄的會議會被停掉，自動開始的還會放到垃圾桶
            if (mode == Mode.Off)
            {
                (calls, Watching) = (new(), false);
                return;
            }
            var active = Current();
            if (!Watching) calls.AlreadyRunning(active);
            Watching = true;
            events = calls.Update(clock(), active, IsRecording(), muted);
        }
        foreach (var e in events)
        {
            var app = new MeetingApp(e.App, DisplayName(e.App));
            switch (e)
            {
                case MeetingCalls.Event.Start { Recorded: var recorded }:
                    Log.Info($"meeting app started using the microphone: {e.App}");
                    Prompted?.Invoke(StartsItself(e.App, recorded, mode) ? new Prompt.AutoStart(app) : new Prompt.Start(app));
                    break;
                // 別的會議 app 還在開（一場剛結束就換到另一個 app 開）：錄到的是那一場，繼續錄。瀏覽器、不要再提醒的本來就不會自己錄，不算
                case MeetingCalls.Event.Brief { Others: var others } when others.Any(o => MeetingApps.ContainsKey(o) && !muted.Contains(o)): break;
                case MeetingCalls.Event.Brief:
                    Log.Info($"meeting app used the microphone for less than a minute: {e.App}");
                    Brief?.Invoke(app);
                    break;
                case MeetingCalls.Event.Stop:
                    Log.Info("meeting apps stopped using the microphone");
                    Prompted?.Invoke(new Prompt.Stop(app));
                    break;
            }
        }
    }

    HashSet<string> Current()
    {
        var result = new HashSet<string>();
        IReadOnlySet<string> apps;
        try { apps = usage.AppsUsingMicrophone(); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error($"microphone usage unreadable: {e.GetType().Name}");
            apps = new HashSet<string>();
        }
        foreach (var app in apps) if (Known(app) is { } known) result.Add(known);
        // 模擬的 app 也經過同一套對照
        foreach (var (app, on) in Simulated)
        {
            if (Known(app) is not { } known) continue;
            if (on) result.Add(known); else result.Remove(known);
        }
        return result;
    }
}
