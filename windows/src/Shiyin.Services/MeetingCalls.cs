namespace Shiyin.Services;

/// <summary>
/// 誰在用麥克風 → 什麼時候問要不要錄、說會議好像結束了（M§21.7、M§153.2）。純邏輯：時間、誰在用、有沒有在錄都從外面給。
/// 跟 Mac 的 Services/MeetingCalls.swift 同一套，標準答案 util/meeting-calls.json
/// </summary>
public sealed class MeetingCalls
{
    public abstract record Event(string App)
    {
        /// <summary>開始開會、沒在錄。Recorded：這次通話已經錄過一段（停掉的不能又自動開始），或拾音打開時就已經在開：只用問的（R184.7）</summary>
        public sealed record Start(string App, bool Recorded) : Event(App);
        /// <summary>自動開始這場錄音的 app 不到 1 分鐘就不用麥克風了（R184.4）。Others：還在開會的別的 app</summary>
        public sealed record Brief(string App, IReadOnlyList<string> Others) : Event(App);
        /// <summary>錄音期間用過麥克風的都停了</summary>
        public sealed record Stop(string App) : Event(App);
    }

    /// <summary>用滿幾秒算在開會、停滿幾秒算結束、自動開始的不到幾秒不留</summary>
    public static readonly TimeSpan StartsAfter = TimeSpan.FromSeconds(5), EndsAfter = TimeSpan.FromSeconds(10), BriefUnder = TimeSpan.FromSeconds(60);

    readonly Dictionary<string, DateTime> activeSince = [];
    readonly Dictionary<string, DateTime> inactiveSince = [];
    /// <summary>這次通話問過了的、錄過了的</summary>
    readonly HashSet<string> asked = [], recorded = [];
    readonly HashSet<string> usedDuringRecording = [];
    bool stopReported;
    /// <summary>這場錄音是哪個 app 開會時自動開始的</summary>
    string? automatic;

    /// <summary>有 app 在開會（停了還不到 10 秒的也算）</summary>
    public bool Active => activeSince.Count > 0;

    /// <summary>現在正在用麥克風</summary>
    public bool IsUsing(string app) => activeSince.ContainsKey(app) && !inactiveSince.ContainsKey(app);

    /// <summary>因為這個 app 開會才開始錄的（按了提醒的「開始錄音」、自動開始）：算它用過，剛開始錄就掛掉也知道會議結束了</summary>
    public void StartedRecording(string app, bool automatically)
    {
        if (activeSince.ContainsKey(app))
        {
            usedDuringRecording.Add(app);
            recorded.Add(app);
        }
        automatic = automatically ? app : null;
    }

    /// <summary>拾音剛打開、剛從「不用管」改回來時就已經在用的：不知道是不是自己停掉的，只用問的</summary>
    public void AlreadyRunning(IEnumerable<string> apps) => recorded.UnionWith(apps);

    /// <summary>現在不能問（別的 app 正在倒數）：下一次看的時候再問</summary>
    public void AskLater(string app) => asked.Remove(app);

    /// <summary>倒數到一半不用麥克風了：再用滿 5 秒要再問一次（很多會議 app 加入前的預覽畫面會先用一下）</summary>
    public void Forget(string app)
    {
        activeSince.Remove(app);
        inactiveSince.Remove(app);
        asked.Remove(app);
        recorded.Remove(app);
    }

    public List<Event> Update(DateTime now, IReadOnlySet<string> active, bool recording, IReadOnlySet<string> muted)
    {
        var events = new List<Event>();
        if (!recording) automatic = null;
        foreach (var app in activeSince.Keys.Union(active).Order(StringComparer.Ordinal).ToList())
        {
            if (active.Contains(app))
            {
                inactiveSince.Remove(app);
                activeSince.TryAdd(app, now);
                if (recording)
                {
                    usedDuringRecording.Add(app);
                    recorded.Add(app);
                    stopReported = false;   // 斷線又連回來：之後真的結束時要再說一次（R184.8）
                }
                else if (!asked.Contains(app) && !muted.Contains(app) && now - activeSince[app] >= StartsAfter)
                {
                    asked.Add(app);
                    events.Add(new Event.Start(app, recorded.Contains(app)));
                }
            }
            else
            {
                inactiveSince.TryAdd(app, now);
                var since = inactiveSince[app];
                if (now - since < EndsAfter) continue;
                if (app == automatic)
                {
                    automatic = null;
                    if (since - activeSince[app] < BriefUnder)
                        events.Add(new Event.Brief(app, [.. activeSince.Keys.Where(o => o != app && (!inactiveSince.TryGetValue(o, out var at) || now - at < EndsAfter))
                                                                            .Order(StringComparer.Ordinal)]));
                }
                Forget(app);
            }
        }
        if (!recording)
        {
            usedDuringRecording.Clear();
            stopReported = false;
        }
        else if (!stopReported && usedDuringRecording.Count > 0 && !usedDuringRecording.Any(activeSince.ContainsKey))
        {
            stopReported = true;
            events.Add(new Event.Stop(usedDuringRecording.Min(StringComparer.Ordinal)!));
        }
        return events;
    }
}
