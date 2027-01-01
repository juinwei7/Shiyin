namespace Shiyin.Services;

/// <summary>
/// 偵測到開會、倒數完自動開始錄音（R184.2、R184.3、M§153.3、design-windows §11.104；同 Mac 的 AppModel.startMeetingStartCountdown）：
/// 每 0.5 秒看一次：已經在錄了（自己按的）、那個 app 不用麥克風了就收起，後者再用滿 5 秒會重新倒數；
/// 時間到再看一次設定還是自動、沒有被關掉提醒，才開始。按鈕（島、小視窗）都先取消倒數
/// </summary>
public sealed class MeetingStartCountdown(MeetingDetector detector, Func<bool> isRecording, Action<MeetingDetector.MeetingApp> start)
{
    public const int DefaultSeconds = 5;

    readonly object gate = new();
    Timer? timer;
    MeetingDetector.MeetingApp? app;
    DateTime deadline;

    /// <summary>倒數幾秒（不讓使用者改；DEBUG 的 --set meetingStartCountdownSeconds 改）</summary>
    public int Seconds { get; set; } = DefaultSeconds;

    /// <summary>倒數到什麼時候（UTC）；沒在倒數是 null</summary>
    public DateTime? Deadline { get { lock (gate) return app is null ? null : deadline; } }
    public bool Active => Deadline is not null;

    /// <summary>倒數自己收起了（時間到、已經在錄、那個 app 不用麥克風了）：島、小視窗上的提醒跟著收起。在計時器的執行緒觸發</summary>
    public event Action? Ended;

    /// <summary>剩幾秒（無條件進位）；沒在倒數是 -1</summary>
    public int Remaining(DateTime now) => Deadline is DateTime d ? Math.Max(0, (int)Math.Ceiling((d - now).TotalSeconds)) : -1;

    public void Start(MeetingDetector.MeetingApp target, DateTime? now = null)
    {
        lock (gate)
        {
            app = target;
            deadline = (now ?? DateTime.UtcNow).AddSeconds(Seconds);
            timer ??= new Timer(_ => Tick(DateTime.UtcNow), null, 500, 500);
        }
        Log.Info($"meeting detected, recording starts in {Seconds}s: {target.Id}");
    }

    /// <summary>按了按鈕、自己開始錄了（不觸發 Ended，按的那個提醒自己會收起）</summary>
    public void Cancel() { lock (gate) Close(); }

    void Close()
    {
        app = null;
        timer?.Dispose();
        timer = null;
    }

    /// <summary>每 0.5 秒一次（測試直接呼叫）</summary>
    public void Tick(DateTime now)
    {
        MeetingDetector.MeetingApp? starting = null;
        lock (gate)
        {
            if (app is not { } target) return;
            if (isRecording()) Close();
            else if (!detector.IsUsing(target.Id))
            {
                // 掛掉了，或只是加入前的預覽畫面先用一下：再用滿 5 秒重新倒數（R184.3）
                detector.Forget(target.Id);
                Close();
            }
            else if (now >= deadline)
            {
                Close();
                // 倒數到一半電腦睡著了：醒來時那場會議不一定還在，還在用的話會再倒數一次
                if (now - deadline >= TimeSpan.FromSeconds(5)) detector.AskLater(target.Id);
                // 倒數時在設定改了主意
                else if (detector.Setting == MeetingDetector.Mode.Auto && !detector.Muted.Contains(target.Id)) starting = target;
            }
            else return;
        }
        Ended?.Invoke();
        if (starting is null) return;
        Log.Info($"meeting detected, recording started automatically: {starting.Id}");
        start(starting);
    }
}
