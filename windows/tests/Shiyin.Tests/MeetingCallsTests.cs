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
                events.AddRange(calls.Update(start.AddSeconds(at), spans.Where(s => s.From <= at && at < s.To).Select(s => s.App).ToHashSet(),
                    recording.Any(r => r.From <= at && at < r.To), muted).Select(e => e switch
                    {
                        MeetingCalls.Event.Start { Recorded: true } => $"{at} startRecorded {e.App}",
                        MeetingCalls.Event.Start => $"{at} start {e.App}",
                        MeetingCalls.Event.Brief => $"{at} brief {e.App}",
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
    }
}
