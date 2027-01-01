using Shiyin.Localization;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>偵測到開會時自動開始錄（R184、M§153、design-windows §11.104）</summary>
public class MeetingCallsTests
{
    /// <summary>誰在用麥克風 → 提醒、自動開始、不到 1 分鐘、會議結束：每 2 秒看一次，結果跟 Mac 一樣</summary>
    [Fact]
    public void SameEventsAsTheMac()
    {
        var cases = Golden.Fixtures.GetProperty("meetingCallCases").EnumerateArray().ToList();
        var expected = Golden.ExpectedJson("util/meeting-calls.json").EnumerateArray().ToList();
        Assert.Equal(expected.Count, cases.Count);
        var start = new DateTime(2026, 12, 31, 9, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < cases.Count; i++)
        {
            var c = cases[i];
            List<System.Text.Json.JsonElement> List(string key) => c.TryGetProperty(key, out var v) ? [.. v.EnumerateArray()] : [];
            var spans = List("using").Select(u => (App: u[0].GetString()!, From: u[1].GetInt32(), To: u[2].GetInt32())).ToList();
            var recording = List("recording").Select(r => (From: r[0].GetInt32(), To: r[1].GetInt32())).ToList();
            var muted = List("muted").Select(m => m.GetString()!).ToHashSet();
            IEnumerable<string> Apps(string key, int at) => List(key).Where(a => a[1].GetInt32() == at).Select(a => a[0].GetString()!);
            var calls = new MeetingCalls();
            var events = new List<string>();
            var active = new List<int>();
            for (var at = 0; at <= c.GetProperty("until").GetInt32(); at += 2)
            {
                foreach (var app in Apps("started", at)) calls.StartedRecording(app, automatically: false);
                foreach (var app in Apps("automatic", at)) calls.StartedRecording(app, automatically: true);
                foreach (var app in Apps("forget", at)) calls.Forget(app);
                foreach (var app in Apps("later", at)) calls.AskLater(app);
                calls.AlreadyRunning(Apps("already", at));
                events.AddRange(calls.Update(start.AddSeconds(at), spans.Where(s => s.From <= at && at < s.To).Select(s => s.App).ToHashSet(),
                    recording.Any(r => r.From <= at && at < r.To), muted).Select(e => e switch
                    {
                        MeetingCalls.Event.Start { Recorded: true } => $"{at} startRecorded {e.App}",
                        MeetingCalls.Event.Start => $"{at} start {e.App}",
                        MeetingCalls.Event.Brief { Others: var others } => $"{at} brief {string.Join("+", others.Prepend(e.App))}",
                        _ => $"{at} stop {e.App}",
                    }));
                if (calls.Active) active.Add(at);
            }
            var name = c.GetProperty("name").GetString()!;
            Assert.Equal(expected[i].GetProperty("name").GetString(), name);
            Assert.Equal((name, string.Join("\n", expected[i].GetProperty("events").EnumerateArray().Select(e => $"{e[0]} {e[1]} {e[2]}"))), (name, string.Join("\n", events)));
            Assert.Equal((name, string.Join(" ", expected[i].GetProperty("active").EnumerateArray())), (name, string.Join(" ", active)));
        }
    }

    [Fact]
    public void OnlyMeetingAppsStartThemselves()
    {
        foreach (var app in MeetingDetector.Browsers.Keys) Assert.False(MeetingDetector.StartsItself(app, recorded: false, MeetingDetector.Mode.Auto), app);
        foreach (var app in MeetingDetector.MeetingApps.Keys)
        {
            Assert.True(MeetingDetector.StartsItself(app, recorded: false, MeetingDetector.Mode.Auto), app);
            Assert.False(MeetingDetector.StartsItself(app, recorded: true, MeetingDetector.Mode.Auto), app);   // 自己停掉的不能又開始
            Assert.False(MeetingDetector.StartsItself(app, recorded: false, MeetingDetector.Mode.Remind), app);
        }
    }

    /// <summary>兩個鍵 ↔ 三種做法；舊版只認得第一個鍵，「自動」在舊版是「提醒我」</summary>
    [Theory]
    [InlineData(true, false, MeetingDetector.Mode.Remind)]
    [InlineData(true, true, MeetingDetector.Mode.Auto)]
    [InlineData(false, false, MeetingDetector.Mode.Off)]
    [InlineData(false, true, MeetingDetector.Mode.Off)]
    public void ModeKeys(bool detects, bool autoRecords, MeetingDetector.Mode mode)
    {
        Assert.Equal(mode, MeetingDetector.ModeOf(detects, autoRecords));
        var settings = AppSettings.InMemory();
        Assert.Equal(MeetingDetector.Mode.Remind, new MeetingDetector(new Usage(), settings).Setting);   // 預設
        settings.Set(AppSettings.MeetingDetectionKey, detects);
        settings.Set(AppSettings.MeetingAutoRecordKey, autoRecords);
        Assert.Equal(mode, new MeetingDetector(new Usage(), settings).Setting);
    }

    sealed class Usage : IMicrophoneUsage
    {
        public HashSet<string> Apps { get; } = [];
        public IReadOnlySet<string> AppsUsingMicrophone() => Apps;
    }

    /// <summary>自動開始的倒數（R184.2、R184.3）：數完開始；那個 app 不用麥克風了就收起，再用滿 5 秒重新倒數；改了主意、自己開始錄了、關掉提醒都不開始</summary>
    [Fact]
    public void StartCountdown()
    {
        var now = new DateTime(2026, 12, 31, 9, 0, 0, DateTimeKind.Utc);
        var usage = new Usage();
        var settings = AppSettings.InMemory();
        settings.Set(AppSettings.MeetingAutoRecordKey, true);
        var recording = false;
        var detector = new MeetingDetector(usage, settings, () => now) { IsRecording = () => recording };
        var started = new List<string>();
        var ended = 0;
        var countdown = new MeetingStartCountdown(detector, () => recording, app => started.Add(app.Name));
        countdown.Ended += () => ended++;
        var prompts = new List<MeetingDetector.Prompt>();
        detector.Prompted += p => { prompts.Add(p); if (p is MeetingDetector.Prompt.AutoStart) countdown.Start(p.App, now); };
        void Advance(double seconds)
        {
            for (var t = 0.0; t < seconds; t += 0.5)
            {
                now = now.AddSeconds(0.5);
                if (now.Millisecond == 0 && now.Second % 2 == 0) detector.Tick();
                countdown.Tick(now);
            }
        }

        // 瀏覽器用問的
        usage.Apps.Add("chrome.exe");
        Advance(10);
        Assert.IsType<MeetingDetector.Prompt.Start>(Assert.Single(prompts));
        Assert.False(countdown.Active);
        usage.Apps.Clear();
        Advance(14);

        // 加入前的預覽畫面先用了一下：倒數到一半收起，再用滿 5 秒重新倒數
        usage.Apps.Add("zoom.exe");
        Advance(8.5);
        Assert.IsType<MeetingDetector.Prompt.AutoStart>(prompts[^1]);
        Assert.True(countdown.Active);
        Assert.InRange(countdown.Remaining(now), 1, 5);
        usage.Apps.Clear();
        Advance(3);
        Assert.False(countdown.Active);
        Assert.Equal((0, 1), (started.Count, ended));
        usage.Apps.Add("zoom.exe");
        Advance(7);
        Assert.Equal(3, prompts.Count);
        Assert.True(countdown.Active);
        Advance(6);
        Assert.Equal(["Zoom"], started);
        Assert.Equal(2, ended);
        Assert.Equal(-1, countdown.Remaining(now));

        // 倒數時自己開始錄了、關掉提醒、改成「提醒我」：都不開始
        var zoom = new MeetingDetector.MeetingApp("zoom.exe", "Zoom");
        countdown.Start(zoom, now);
        recording = true;
        countdown.Tick(now.AddSeconds(1));
        Assert.False(countdown.Active);
        recording = false;
        countdown.Start(zoom, now);
        detector.Mute("zoom.exe");
        countdown.Tick(now.AddSeconds(6));
        detector.Unmute("zoom.exe");
        countdown.Start(zoom, now);
        settings.Set(AppSettings.MeetingAutoRecordKey, false);
        countdown.Tick(now.AddSeconds(6));
        Assert.Single(started);
        Assert.Equal(5, ended);
        // 按了「這次不用」：取消，不另外通知
        countdown.Start(zoom, now);
        countdown.Cancel();
        countdown.Tick(now.AddSeconds(6));
        Assert.Equal((1, 5), (started.Count, ended));

        // 倒數到一半電腦睡著、過了很久才醒：不開始；那個 app 還在用的話重新倒數一次
        settings.Set(AppSettings.MeetingAutoRecordKey, true);
        countdown.Start(zoom, now);
        now = now.AddMinutes(30);
        countdown.Tick(now);
        Assert.Equal((1, 6, false), (started.Count, ended, countdown.Active));
        var before = prompts.Count;
        Advance(2);
        Assert.Equal(before + 1, prompts.Count);
        Assert.True(countdown.Active);
        Advance(6);
        Assert.Equal(["Zoom", "Zoom"], started);
    }

    /// <summary>每 2 秒看一次的偵測器：給時間和誰在用，收集事件</summary>
    sealed class Watch
    {
        public DateTime Now = new(2026, 12, 31, 9, 0, 0, DateTimeKind.Utc);
        public Usage Microphone { get; } = new();
        public AppSettings Settings { get; } = AppSettings.InMemory();
        public bool Recording;
        public List<string> Events { get; } = [];
        public MeetingDetector Detector { get; }

        public Watch(MeetingDetector.Mode mode)
        {
            Set(mode);
            Detector = new(Microphone, Settings, () => Now) { IsRecording = () => Recording };
            Detector.Prompted += p => Events.Add($"{p.GetType().Name} {p.App.Name}");
            Detector.Brief += app => Events.Add($"Brief {app.Name}");
        }

        public void Set(MeetingDetector.Mode mode)
        {
            Settings.Set(AppSettings.MeetingDetectionKey, mode != MeetingDetector.Mode.Off);
            Settings.Set(AppSettings.MeetingAutoRecordKey, mode == MeetingDetector.Mode.Auto);
        }

        public void Run(int seconds, params string[] apps)
        {
            Microphone.Apps.Clear();
            Microphone.Apps.UnionWith(apps);
            for (var t = 0; t < seconds; t += 2) { Now = Now.AddSeconds(2); Detector.Tick(); }
        }
    }

    /// <summary>會議開到一半改成「不用管」：是不看了，不是大家都停了。正在錄的不能被停掉、丟掉；改回來之後，還在開的那場用問的（R184.1、R184.7）</summary>
    [Fact]
    public void TurningDetectionOffIsNotTheMeetingEnding()
    {
        var watch = new Watch(MeetingDetector.Mode.Auto);
        watch.Run(2);
        watch.Run(8, "zoom.exe");
        Assert.Equal(["AutoStart Zoom"], watch.Events);
        watch.Recording = true;
        watch.Detector.StartedRecording("zoom.exe", automatically: true);
        watch.Run(10, "zoom.exe");
        watch.Set(MeetingDetector.Mode.Off);
        watch.Run(30, "zoom.exe");
        Assert.Equal((false, false), (watch.Detector.MeetingAppActive, watch.Detector.Watching));
        watch.Run(30);
        Assert.Single(watch.Events);
        watch.Recording = false;
        watch.Set(MeetingDetector.Mode.Auto);
        watch.Run(10, "zoom.exe");
        Assert.Equal(["AutoStart Zoom", "Start Zoom"], watch.Events);
        // 這場結束之後的下一場照常自動開始
        watch.Run(20);
        watch.Run(10, "zoom.exe");
        Assert.Equal("AutoStart Zoom", watch.Events[^1]);
    }

    /// <summary>自動開始的那個 app 很快就停了，但別的會議 app 還在開：錄到的是那一場，不丟。只剩瀏覽器、不要再提醒的 app 就照丟（R184.4）</summary>
    [Theory]
    [InlineData("msteams_8wekyb3d8bbwe", false, false)]
    [InlineData("msteams_8wekyb3d8bbwe", true, true)]
    [InlineData("chrome.exe", false, true)]
    public void KeepsARecordingAnotherMeetingIsUsing(string other, bool muted, bool discards)
    {
        var watch = new Watch(MeetingDetector.Mode.Auto);
        if (muted) watch.Detector.Mute(other);
        watch.Run(2);
        watch.Run(8, "line.exe");
        watch.Recording = true;
        watch.Detector.StartedRecording("line.exe", automatically: true);
        watch.Run(10, "line.exe", other);
        watch.Run(20, other);
        Assert.Equal(discards, watch.Events.Contains("Brief LINE"));
        Assert.DoesNotContain(watch.Events, e => e.StartsWith("Stop"));
        watch.Run(20);
        Assert.StartsWith("Stop", watch.Events[^1]);
    }

    /// <summary>同一個 app 有好幾個名字（Teams 的套件和執行檔）：兩個來源各報一個也只算一個，不會問兩次；「不要再提醒」認得以前存的名字</summary>
    [Fact]
    public void OneAppUnderSeveralNames()
    {
        Assert.Equal("msteams_8wekyb3d8bbwe", MeetingDetector.Known("ms-teams.exe"));
        Assert.Equal("msteams_8wekyb3d8bbwe", MeetingDetector.Known("MSTeams_8wekyb3d8bbwe"));
        Assert.Equal("ciscocollabhost.exe", MeetingDetector.Known("atmgr.exe"));
        Assert.Equal("thebrowsercompany.arc", MeetingDetector.Known("TheBrowserCompany.Arc_ttt1ap7aakyb4"));
        Assert.Equal("zoom.exe", MeetingDetector.Known("Zoom.exe"));
        Assert.Null(MeetingDetector.Known("zoomit.exe"));
        var watch = new Watch(MeetingDetector.Mode.Remind);
        watch.Run(2);
        watch.Run(20, "ms-teams.exe", "msteams_8wekyb3d8bbwe");
        Assert.Equal(["Start Microsoft Teams"], watch.Events);
        watch.Run(20);
        watch.Settings.Set(MeetingDetector.MutedKey, ["teams.exe", "ms-teams.exe", "line.exe"]);
        Assert.Equal(["msteams_8wekyb3d8bbwe", "line.exe"], watch.Detector.Muted);
        watch.Run(20, "msteams_8wekyb3d8bbwe");
        Assert.Single(watch.Events);
        watch.Detector.Unmute("msteams_8wekyb3d8bbwe");
        Assert.Equal(["line.exe"], watch.Detector.Muted);
        watch.Run(4, "ms-teams.exe");
        Assert.Equal(2, watch.Events.Count);
    }

    /// <summary>收音的程序是哪個會議 app（design-windows §12.4）：套件名稱、執行檔，WebView2 往上找</summary>
    [Fact]
    public void WhichAppIsCapturing()
    {
        RunningApps.Process[] processes =
        [
            new(10, 4, "explorer.exe"), new(20, 10, "zoom.exe"), new(30, 10, "ms-teams.exe"), new(31, 30, "msedgewebview2.exe"), new(32, 31, "msedgewebview2.exe"),
            new(33, 30, "ms-teams_modulehost.exe"), new(40, 10, "slack.exe"), new(50, 10, "notes.exe"), new(51, 50, "msedgewebview2.exe"),
            new(60, 999, "msedgewebview2.exe"), new(70, 71, "msedgewebview2.exe"), new(71, 70, "msedgewebview2.exe"),
        ];
        var packages = new Dictionary<int, string> { [30] = "msteams_8wekyb3d8bbwe", [33] = "msteams_8wekyb3d8bbwe", [40] = "91750d7e.slack_8she8kybcnzg4" };
        var running = new RunningApps(processes, packages.GetValueOrDefault, _ => null);
        Assert.Equal("zoom.exe", running.AppOf(20));
        Assert.Equal("msteams_8wekyb3d8bbwe", running.AppOf(30));
        Assert.Equal("msteams_8wekyb3d8bbwe", running.AppOf(32));   // Teams 的 WebView2（包兩層）
        Assert.Equal("msteams_8wekyb3d8bbwe", running.AppOf(33));   // Teams 另外開的通話程序
        Assert.Equal("slack.exe", running.AppOf(40));   // Microsoft Store 版：套件名稱不在名單，看執行檔
        Assert.Null(running.AppOf(50));
        Assert.Null(running.AppOf(51));
        Assert.Null(running.AppOf(60));   // 父程序不在了
        Assert.Null(running.AppOf(70));   // 程序編號被重複使用、繞一圈：不能一直找
        Assert.Null(running.AppOf(12345));
    }

    /// <summary>使用紀錄的「使用中」：程式還在跑、而且是在開始用麥克風之前就打開的才算；當掉、強制關機留下的不算</summary>
    [Fact]
    public void StaleUsageRecords()
    {
        var at = new DateTime(2027, 1, 1, 3, 0, 0, DateTimeKind.Utc);
        var started = new Dictionary<int, DateTime?> { [1] = at.AddMinutes(-5), [2] = at.AddHours(2), [3] = at.AddMinutes(-1), [4] = null };
        var packages = new Dictionary<int, string> { [3] = "91750d7e.slack_8she8kybcnzg4" };
        RunningApps Only(params (int Id, string Exe)[] list) => new(list.Select(p => new RunningApps.Process(p.Id, 0, p.Exe)), packages.GetValueOrDefault, started.GetValueOrDefault);
        Assert.Equal("zoom.exe", Only((1, "zoom.exe")).StillUsing("zoom.exe", packaged: false, at));
        Assert.Null(Only((9, "explorer.exe")).StillUsing("zoom.exe", packaged: false, at));   // 沒在跑了
        Assert.Null(Only((2, "zoom.exe")).StillUsing("zoom.exe", packaged: false, at));   // 之後才重新打開的
        Assert.Equal("zoom.exe", Only((2, "zoom.exe"), (1, "zoom.exe")).StillUsing("zoom.exe", packaged: false, at));   // 好幾個程序，有一個夠早就算
        Assert.Equal("zoom.exe", Only((4, "zoom.exe")).StillUsing("zoom.exe", packaged: false, at));   // 讀不到什麼時候打開的：當成還在用
        Assert.Equal("slack.exe", Only((3, "slack.exe")).StillUsing("91750d7e.slack_8she8kybcnzg4", packaged: true, at));
        Assert.Null(Only((1, "slack.exe")).StillUsing("91750d7e.slack_8she8kybcnzg4", packaged: true, at));
    }
}
