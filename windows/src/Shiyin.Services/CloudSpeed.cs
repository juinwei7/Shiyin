using Shiyin.LLM;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Transcribe;

namespace Shiyin.Services;

/// <summary>
/// 會議頁「這台電腦轉得比較慢」的推薦（R176、M§148、design-windows §11.95）：會議頁每秒問一次這一行要顯示什麼。
/// 雲端收不收得下（支援的語言、方案的上限）只在真的轉得慢時才問，問到的 app 開著的期間記住；登入公司的伺服器時不問（R136.2）。
/// 只在介面執行緒用
/// </summary>
public sealed class CloudSpeed(AppSettings settings, EnterpriseServer enterprise, JobRunner runner, UsageStats? usage = null)
{
    /// <summary>按了「不用」：之後都不再推薦（R176.7）</summary>
    public const string DismissedKey = "cloudSpeedOfferDismissed";

    /// <summary>這一行的樣子：沒有、推薦、在瀏覽器登入中、改不過去（說原因）；Switching 是正在等這台電腦停下來，整條換成「正在改用拾音雲端…」</summary>
    public enum Row { None, Offer, SigningIn, Problem, Switching }

    /// <summary>改不過去的原因；這台電腦照樣接著轉。Upgrade：放「升級方案…」</summary>
    public sealed record Problem(long MeetingId, string Text, bool Upgrade = false, bool Devices = false);

    /// <summary>還要多久才推薦；DEBUG 可以縮短</summary>
    public TimeSpan Threshold { get; init; } = CloudSpeedOffer.DefaultThreshold;
    /// <summary>有沒有網路；測試換掉</summary>
    public Func<bool> Offline { get; init; } = () => NetworkStatus.IsOffline;
    /// <summary>問不到雲端時隔多久再問</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>推薦、原因正在顯示的工作：出現之後剩不到 5 分鐘才收（R176.1）</summary>
    long? shown;
    /// <summary>看過原因按了「知道了」的工作：這一次不再推薦</summary>
    long? declined;
    Problem? problem;
    (long Meeting, bool Always)? signingIn;
    EnterpriseInfo? info;
    DateTime? asked;
    bool asking;
    (DateTime At, bool Value)? offline;

    public Problem? Current => problem;
    public bool Dismissed => settings.Flag(DismissedKey, false);

    /// <summary>這場會議的這一行現在要顯示什麼</summary>
    public Row For(long meetingId)
    {
        if (runner.ShownJob(meetingId) is not { Here: true } job || job.Job.Id is not long id)
        {
            // 轉完、取消、換過去了：原因不用留著（登入中的留著，登入完才知道用不上）
            if (problem?.MeetingId == meetingId) problem = null;
            return runner.ShownJob(meetingId) is { ToCloud: true } ? Row.Switching : Row.None;
        }
        if (signingIn?.Meeting == meetingId) return Row.SigningIn;
        if (problem?.MeetingId == meetingId) return Row.Problem;
        var offers = declined != id
            && CloudSpeedOffer.Wanted(!job.LeftCloud, CloudSpeedOffer.IsSlow(job.Remaining, shown == id, Threshold), Dismissed, CloudReady, offline: false)
            && !IsOffline() && Accepts(job);
        if (offers) shown = id; else if (shown == id) shown = null;
        return offers ? Row.Offer : Row.None;
    }

    /// <summary>
    /// 拾音雲端開放、沒登入公司的伺服器；登入了雲端的，登入沒有失效、雲端提供轉錄。
    /// 沒登入、整理工具選了「不整理」又關掉匿名統計的不算：說明裡寫這樣設定就是完全離線，不去問雲端（R176.8）
    /// </summary>
    bool CloudReady => enterprise.CloudAvailable && enterprise.Kind switch
    {
        EnterpriseKind.None => settings.ChosenProvider != LLMProvider.None || settings.Flag(UsageStats.EnabledKey, true),
        EnterpriseKind.Cloud => enterprise.IsSignedIn && enterprise.Transcribes,
        _ => false,
    };

    /// <summary>每秒會問：15 秒看一次就好</summary>
    bool IsOffline()
    {
        if (offline is not { } last || DateTime.UtcNow - last.At > TimeSpan.FromSeconds(15)) offline = last = (DateTime.UtcNow, Offline());
        return last.Value;
    }

    bool Accepts(RunningJob job)
    {
        if (info is null) _ = Ask();
        return CloudSpeedOffer.Accepts(job.AudioSeconds, Supports(job), Room());
    }

    bool? Supports(RunningJob job) => info?.Languages is { } languages && job.Language is { } language ? languages.Contains(language.Code()) : null;

    /// <summary>現在的方案收得下多長的；沒登入看免費方案。不知道是 null</summary>
    public CloudSpeedOffer.Room? Room()
    {
        if (enterprise.Kind == EnterpriseKind.None) return info?.FreePlan;
        if (enterprise.CloudAccount is not { } account) { _ = enterprise.RefreshCloudAccount(); return null; }
        return account.Room;
    }

    /// <summary>問拾音雲端支援哪些語言、免費方案的上限（不用登入、不帶會議的內容）</summary>
    async Task Ask()
    {
        if (asking || (asked is { } at && DateTime.UtcNow - at < RetryAfter)) return;
        (asking, asked) = (true, DateTime.UtcNow);
        try { info = await enterprise.FetchInfo(enterprise.CloudUrl); }
        catch (Exception e) when (e is EnterpriseException or HttpRequestException or OperationCanceledException) { Log.Info($"cloud speed offer: info unavailable ({e.GetType().Name})"); }
        finally { asking = false; }
    }

    // MARK: 按下去之後（R176.2～R176.4）：確定雲端收得下才停這台電腦的，其他情況這台電腦照樣接著轉

    /// <summary>「不用」：不管哪一場，之後都不再推薦</summary>
    public void Dismiss()
    {
        settings.Set(DismissedKey, true);
        usage?.CloudSpeed(UsageStats.CloudSpeedStep.Dismissed);
    }

    /// <summary>「知道了」：收起原因，這一次不再推薦</summary>
    public void Acknowledge(long meetingId)
    {
        problem = null;
        declined = runner.ShownJob(meetingId)?.Job.Id;
    }

    /// <summary>確認了、還沒登入：在瀏覽器登入的這段時間</summary>
    public void SignIn(long meetingId, bool always) => (problem, signingIn) = (null, (meetingId, always));

    /// <summary>取消登入：回到推薦</summary>
    public void SignInCancelled()
    {
        if (signingIn is null) return;
        signingIn = null;
        usage?.CloudSpeed(UsageStats.CloudSpeedStep.Cancelled);
    }

    /// <summary>登入失敗：說原因</summary>
    public void SignInFailed(string message, bool devices = false)
    {
        if (signingIn is not { } pending) return;
        signingIn = null;
        Fail(new Problem(pending.Meeting, message, Devices: devices));
    }

    /// <summary>登入好了：接著換過去</summary>
    public Task<bool> SignedIn()
    {
        if (signingIn is not { } pending) return Task.FromResult(false);
        return Use(pending.Meeting, pending.Always);
    }

    /// <summary>
    /// 已經登入：重拿一次方案和用量，收得下才換過去（M§148.2）；回傳換過去了沒。
    /// 等的時候這台電腦剛好轉完、被取消了：什麼都不做，用轉好的
    /// </summary>
    public async Task<bool> Use(long meetingId, bool always)
    {
        problem = null;
        // 問的這一兩秒也算登入中：那一行不會先閃回推薦
        signingIn = (meetingId, always);
        CloudAccount? account;
        try
        {
            account = await enterprise.RefreshCloudAccount(force: true);
            if (info is null) { asked = null; await Ask(); }
        }
        finally { signingIn = null; }
        if (runner.ShownJob(meetingId) is not { Here: true } job) return false;
        if (account?.Room is not { } room || !CloudReady || job.AudioSeconds is not double seconds) return Fail(new Problem(meetingId, ServerNames.CloudBusy));
        if (Supports(job) == false) return Fail(new Problem(meetingId, L.T("拾音雲端還不支援這個會議語言。這台電腦會接著轉。")));
        switch (CloudSpeedOffer.FitOf(seconds, room))
        {
            case CloudSpeedOffer.Fit.TooLong:
                return Fail(new Problem(meetingId, L.F("這場會議比方案的單場上限（%lld 分鐘）長。這台電腦會接著轉。", room.MaxMeetingMinutes ?? 0), Upgrade: true));
            case CloudSpeedOffer.Fit.NotEnough:
                return Fail(new Problem(meetingId, L.F("這個月的雲端轉錄剩 %lld 分鐘，不夠轉這場（%lld 分鐘）。這台電腦會接著轉。",
                    room.MinutesLeft ?? 0, CloudSpeedOffer.Minutes(seconds)), Upgrade: true));
        }
        if (!runner.TranscribeOnCloud(meetingId, always)) return false;
        usage?.CloudSpeed(UsageStats.CloudSpeedStep.Switched);
        return true;
    }

    bool Fail(Problem reason)
    {
        problem = reason;
        usage?.CloudSpeed(UsageStats.CloudSpeedStep.Failed);
        return false;
    }
}
