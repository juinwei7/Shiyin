using System.Security;
using System.Text;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Platform;
using Shiyin.Services;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using Shiyin.Services.Capture;

namespace Shiyin.App;

/// <summary>
/// 系統通知（R11.2、R19.4、design-windows §12.2、D62）：完成、失敗、偵測會議（有按鈕）。
/// 用 Windows 本身的 ToastNotificationManager；點通知、按按鈕都是 shiyin: 網址，第二個拾音把網址轉過來（App.Activated）。
/// 通知被關掉時，偵測會議改用不搶焦點的小視窗（App 決定）
/// </summary>
public sealed class Notifier
{
    readonly AppHost host;
    readonly ToastNotifier? notifier;

    public NotificationLinks Links { get; } = new();

    /// <summary>短暫的提示（畫面下方，同 Mac 的 NoticeToast）</summary>
    public event Action<string>? Toast;

    public Notifier(AppHost host)
    {
        this.host = host;
        try
        {
            ToastRegistration.Register(L.T("拾音"), Path.Combine(AppContext.BaseDirectory, "Assets", "Shiyin.png"));
            notifier = ToastNotificationManager.CreateToastNotifier(ToastRegistration.AppId);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            Log.Error($"notifications unavailable: 0x{e.HResult:X8}");
        }
    }

    /// <summary>
    /// 通知有沒有被關掉。用登錄的 AppUserModelID 時讀 ToastNotifier.Setting 會丟出例外（2026-10-21 在虛擬機看到），
    /// 改看 Windows 存使用者設定的登錄：全部的通知關掉、或只關掉拾音
    /// </summary>
    public bool Enabled
    {
        get
        {
            if (notifier is null) return false;
            try { return notifier.Setting == NotificationSetting.Enabled; }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or ArgumentException) { return ToastRegistration.EnabledInSettings(); }
        }
    }

    public void Notice(string message) => Toast?.Invoke(message);

    /// <summary>驗證用：最近一次要發的通知（通知被關掉時也記）</summary>
    public (string Title, string Body)? LastShown { get; private set; }

    /// <summary>收音提醒（R42.3、M§31.5）：內容跟錄音畫面同一句，點了打開錄音中的會議</summary>
    public void LevelHint(string text, long meetingId) => Prompt(NotificationLinks.OpenMeeting(meetingId), L.T("收音提醒"), text);

    /// <summary>用藍牙耳機的麥克風錄現場會議（R58.3）：同收音提醒，點了打開錄音中的會議</summary>
    public void MicHint(Recorder.MicHintInfo hint, long meetingId) => Prompt(NotificationLinks.OpenMeeting(meetingId), L.T("收音提醒"), hint.Text);

    /// <summary>叫正在錄的人注意這場錄音的提示（收音、忘了停止、定時停止、偵測到會議開始或結束）：錄音中照樣出聲</summary>
    void Prompt(string launch, string title, string body, params (string Label, string Url)[] buttons) => Post(launch, title, body, true, buttons);

    /// <summary>
    /// 其他的通知（別場轉錄完成、分享、公告…）：錄音中不出聲、橫幅照常（D243：Windows 錄的是整個輸出裝置，提示音會錄進會議；
    /// code review 2026-12-07，同 Mac 的 Notifier.post）
    /// </summary>
    void Show(string launch, string title, string body, params (string Label, string Url)[] buttons) => Post(launch, title, body, false, buttons);

    void Post(string launch, string title, string body, bool recordingPrompt, (string Label, string Url)[] buttons)
    {
        LastShown = (title, body);
        if (!Enabled) return;
        var xml = new StringBuilder();
        xml.Append($"<toast launch=\"{SecurityElement.Escape(launch)}\" activationType=\"protocol\"><visual><binding template=\"ToastGeneric\">");
        xml.Append($"<text>{SecurityElement.Escape(title)}</text><text>{SecurityElement.Escape(body)}</text></binding></visual>");
        if (buttons.Length > 0)
        {
            xml.Append("<actions>");
            foreach (var (label, url) in buttons)
                xml.Append($"<action content=\"{SecurityElement.Escape(label)}\" activationType=\"protocol\" arguments=\"{SecurityElement.Escape(url)}\"/>");
            xml.Append("</actions>");
        }
        if (!recordingPrompt && host.Recorder.IsRecording) xml.Append("<audio silent=\"true\"/>");
        xml.Append("</toast>");
        try
        {
            var document = new XmlDocument();
            document.LoadXml(xml.ToString());
            notifier!.Show(new ToastNotification(document));
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Log.Error($"notification failed: 0x{e.HResult:X8}");
        }
    }

    public void JobFinished(Job job, Exception? error)
    {
        if (host.Db.Meeting(job.MeetingId) is not { } meeting) return;
        var title = meeting.DisplayTitle;
        var launch = NotificationLinks.OpenMeeting(job.MeetingId);
        // 動態（R146.2、M§123.1）：同一件事，字在顯示時組；通知關掉也寫
        var activity = host.Activity;
        // 從網址匯入的下載（R156.7）：下載完接著轉錄，轉錄完才通知；失敗才發
        if (job.Kind == JobKind.Download && error is null) return;
        if (error is not null)
        {
            // 只取第一行（M§40.2）：額度用完的第二行是 CLI 的原文，放不下就不要擠進來
            var firstLine = error.Message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? error.Message;
            var message = firstLine.Length > 60 ? firstLine[..60] : firstLine;
            activity.JobFinished(job.Kind switch
            {
                JobKind.Transcribe => ActivityLog.Kind.TranscribeFailed,
                JobKind.Download => ActivityLog.Kind.DownloadFailed,
                _ => ActivityLog.Kind.SummarizeFailed,
            }, job.MeetingId, title, message);
            Show(launch, job.Kind switch { JobKind.Transcribe => L.T("轉錄失敗"), JobKind.Download => L.T("下載失敗"), _ => L.T("整理失敗") },
                L.F("%@：%@", title, message));
        }
        else if (job.Kind == JobKind.Transcribe)
        {
            activity.JobFinished(ActivityLog.Kind.Transcribed, job.MeetingId, title);
            Show(launch, L.T("轉錄完成"), title);
        }
        else if (job.Kind == JobKind.Summarize && job.Payload?.Contains("\"draft\":true") == true)
        {
            activity.JobFinished(ActivityLog.Kind.Draft, job.MeetingId, title);
            Show(launch, L.T("會議紀錄草稿好了"), L.F("%@（正式轉錄完成後會自動更新）", title));
        }
        else
        {
            var count = meeting.DecodedNotes?.ReviewItems.Count ?? 0;
            activity.JobFinished(ActivityLog.Kind.Summarized, job.MeetingId, title, count > 0 ? count.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
            Show(launch, L.T("會議紀錄整理好了"), count > 0 ? L.F("%@，有 %lld 題待確認", title, count) : title);
        }
    }

    /// <summary>錄音中很久沒人說話（R48.1）：停止錄音、繼續錄；點通知本身打開錄音中的會議</summary>
    public bool IdlePrompt(long meetingId)
    {
        if (!Enabled) return false;
        Prompt(NotificationLinks.OpenMeeting(meetingId), L.T("好像沒人在說話了"), L.T("要停止錄音嗎？再 15 分鐘沒人說話會自動停止。"),
            (L.T("停止錄音"), Links.Prompt("stop", "idle")), (L.T("繼續錄"), Links.Prompt("continue", "idle")));
        return true;
    }

    /// <summary>沒人說話太久，自動停止了（R48.2）：點了打開那場會議</summary>
    public void IdleStopped(long meetingId, string title) =>
        Show(NotificationLinks.OpenMeeting(meetingId), L.T("已自動停止錄音"), L.F("%@：30 分鐘沒有人說話", title));

    /// <summary>定時停止的時間到了、開始倒數（R110.3、M§84）：停止並轉錄、繼續錄；點通知本身打開錄音中的會議</summary>
    public bool StopTimerPrompt(long meetingId, int seconds)
    {
        if (!Enabled) return false;
        Prompt(NotificationLinks.OpenMeeting(meetingId), L.T("已到設定的時間"), L.F("%lld 秒後自動停止錄音並轉錄", (long)seconds),
            (L.T("停止並轉錄"), Links.Prompt("stop", "stoptimer")), (L.T("繼續錄"), Links.Prompt("continue", "stoptimer")));
        return true;
    }

    /// <summary>倒數完、自動停止了（R110.4、M§84）：內文是會議標題，點了打開那場會議</summary>
    public void TimerStopped(long meetingId, string title) =>
        Show(NotificationLinks.OpenMeeting(meetingId), L.T("已到設定的時間，自動停止錄音"), title);

    /// <summary>會議結束、倒數完自動停止錄音（R95、M§69）：點了打開那場會議</summary>
    public void MeetingEndStopped(long meetingId, string title) =>
        Show(NotificationLinks.OpenMeeting(meetingId), L.T("會議結束，已自動停止錄音"), title);

    /// <summary>企業伺服器連不上太久，自動改在這台電腦轉錄（R93、M§67）：內文是會議標題，點了打開那場會議</summary>
    public void ServerFallback(long meetingId)
    {
        if (host.Db.Meeting(meetingId) is not { } meeting) return;
        host.Activity.ServerFallback(meetingId, meeting.DisplayTitle);
        // 拾音雲端用中性的說法；沒有網路時照實說（R164）
        Show(NotificationLinks.OpenMeeting(meetingId), host.Enterprise.Named(L.T("企業伺服器連不上，已改在這台電腦轉錄"),
            NetworkStatus.IsOffline ? L.T("目前沒有網路，已改在這台電腦轉錄") : L.T("拾音雲端忙碌中，已改在這台電腦轉錄")), meeting.DisplayTitle);
    }

    /// <summary>偵測到會議（M§21.7）：開始錄音、不要再提醒這個 app；停止並轉錄、繼續錄。
    /// 會議結束在倒數時（R95）內文寫「60 秒後自動停止錄音並轉錄」</summary>
    public bool MeetingPrompt(MeetingDetector.Prompt prompt)
    {
        if (!Enabled) return false;
        var app = prompt.App.Id;
        if (prompt is MeetingDetector.Prompt.Start)
            Prompt(NotificationLinks.Scheme + ":open", L.F("%@ 正在開會", prompt.App.Name), L.T("要開始錄音嗎？"),
                (L.T("開始錄音"), Links.Prompt("start", app)), (L.T("不要再提醒這個 app"), Links.Prompt("mute", app)));
        else
            Prompt(NotificationLinks.Scheme + ":open", L.T("會議好像結束了"),
                host.MeetingEnd.Active ? L.F("%lld 秒後自動停止錄音並轉錄", (long)host.MeetingEnd.Seconds) : L.T("要停止錄音並轉錄嗎？"),
                (L.T("停止並轉錄"), Links.Prompt("stop", app)), (L.T("繼續錄"), Links.Prompt("continue", app)));
        return true;
    }

    /// <summary>有人透過企業伺服器分享了會議（R125.5）：點了打開「與我分享」的那一場</summary>
    public void SharedMeeting(EnterpriseShares.SharedItem item)
    {
        host.Activity.Shared(item.Id, item.Title, item.From.Display, item.ImportedVersion is not null);
        Show(NotificationLinks.OpenShare(item.Id), L.F("%@分享了「%@」給你", item.From.Display, item.Title),
            item.ImportedVersion is null ? L.T("在側欄的「與我分享」匯入") : L.T("分享的內容更新了，可以再匯入一次"));
    }

    /// <summary>共用資料夾不再共用（被移除、建立的人停止共用，M§126.2）：通知一次；點了打開拾音</summary>
    public void SharedFolderStopped(string name) =>
        Show($"{NotificationLinks.Scheme}:open", L.F("「%@」已經停止共用", name), L.T("你放的會議留在這台電腦的同名資料夾"));

    /// <summary>伺服器的新公告（R146.5、M§123.2）：標題；內容的第一段，維護的先寫時間。點了打開動態、展開那一則</summary>
    public void Announcement(ActivityLog.Item item)
    {
        if (item.Announcement is not { } announcement) return;
        Show(NotificationLinks.OpenActivity(item.Id), L.Ui(announcement.Title), ActivityLog.Summary(announcement));
    }

    /// <summary>點了通知或按鈕（第二個拾音轉過來的 shiyin: 網址，或拾音沒開時啟動參數裡的網址）</summary>
    public void Open(string url)
    {
        switch (Links.Parse(url))
        {
            case NotificationLinks.Link.Prompt { Action: "start", App: var meeting }: host.Controller.StartRecording(null, meeting); break;
            case NotificationLinks.Link.Prompt { Action: "mute", App: var app }: host.Detector.Mute(app); break;
            // 定時停止的倒數（R110.3）：「繼續錄」取消定時，「停止並轉錄」馬上停
            case NotificationLinks.Link.Prompt { Action: "continue", App: "stoptimer" }: host.Recorder.SetStopTimer(null); break;
            case NotificationLinks.Link.Prompt { Action: "stop", App: "stoptimer" }: host.Recorder.Stop(); break;
            // 「停止並轉錄」「繼續錄」都取消會議結束的倒數（R95）
            case NotificationLinks.Link.Prompt { Action: "stop" }: host.MeetingEnd.Cancel(); host.Recorder.Stop(); break;
            case NotificationLinks.Link.Prompt { Action: "continue", App: "idle" }: host.Recorder.ContinueAfterIdle(); break;   // 忘了停止錄音（R48.1）
            case NotificationLinks.Link.Prompt { Action: "continue" }: host.MeetingEnd.Continue(); break;   // 繼續錄
            case NotificationLinks.Link.Prompt: break;
            case NotificationLinks.Link.OpenShare { Id: var share }: host.ShowShared?.Invoke(share); break;
            // 公告的通知（M§123.2）：打開動態、展開那一則
            case NotificationLinks.Link.OpenActivity { Id: var activity }: host.ShowActivity?.Invoke(activity); break;
            // AI 工具給的會議連結有時間點（M§44.5）：切到逐字稿、從那裡開始
            case NotificationLinks.Link.Open { MeetingId: long id, Seconds: double at } when host.ShowMeetingAt is { } show: show(id, at); break;
            case NotificationLinks.Link.Open { MeetingId: var id }: host.ShowMain?.Invoke(id); break;
        }
    }

    /// <summary>解除安裝時（Velopack 的 hook）清掉通知和登錄</summary>
    public static void Unregister()
    {
        try { ToastNotificationManager.History.Clear(ToastRegistration.AppId); } catch (Exception) { }
        ToastRegistration.Unregister();
    }
}
