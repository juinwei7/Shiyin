using System.Diagnostics;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Shiyin.App;

/// <summary>
/// 播放錄音（R8.2、design-windows §2）：Windows.Media.Playback.MediaPlayer，倍速用 PlaybackRate（變速時保持音高待 T-W9 確認）。
/// 畫面讀 CurrentTime 自己定時更新，不用事件（播放中每秒變好幾次，M§25）
/// </summary>
public sealed class Player : IDisposable
{
    readonly MediaPlayer player = new() { AutoPlay = false };
    string? loaded;
    /// <summary>自己讀檔案餵給 MediaPlayer 的：「麥克風＋電腦聲音」混成單聲道播（R73.1、design-windows §11.16），mp3、aac、flac 跳轉才準（R172、§8）</summary>
    Platform.MixedAudioSource? mixed;
    /// <summary>還在開的那一份：mp3、aac 要從頭數一遍，長的放在慢的硬碟上要一兩秒，不能讓點會議的時候畫面停住</summary>
    Task<Platform.MixedAudioSource?>? opening;
    /// <summary>
    /// 開好了、還沒交給 MediaPlayer：這台沒有可以出聲的裝置（沒接喇叭的桌機）。換來源、跳轉、設倍速都要等兩三秒裝置失敗才回來，
    /// 每點一場會議畫面就停住一次；接上裝置、按播放或跳轉時再給（design-windows §2）
    /// </summary>
    bool waiting;
    /// <summary>還沒交給 MediaPlayer 時跳到的位置：播放條、逐字稿照樣跟著跳，交過去時從這裡開始</summary>
    double position;
    double rate = 1;
    /// <summary>MF_E_NO_AUDIO_PLAYBACK_DEVICE：沒接喇叭的桌機。直接播原檔一樣播不出來，再試一次只會讓下一個操作多等兩三秒</summary>
    const int NoAudioDevice = unchecked((int)0xC00D36FA);
    /// <summary>
    /// DEBUG 的假播放（控制通道 playerclock on，正式版一直是 null）：不出聲、不用 MediaPlayer，從 position 照真的時間走。
    /// 虛擬機沒有音效裝置，MediaPlayer 不會前進，播放中的畫面驗不到（同編輯會議試聽的 debugMutePreview）
    /// </summary>
    Stopwatch? clock = null;

    public bool IsLoaded => loaded is not null;
    public bool IsMixing => mixed is not null;
    /// <summary>沒有可以出聲的裝置，錄音還沒交給 MediaPlayer</summary>
    public bool IsWaiting => waiting;
    public bool IsPlaying => clock is { } c ? c.IsRunning : Get(() => player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing, false);
    public double CurrentTime => clock is { } c ? position + c.Elapsed.TotalSeconds * rate : waiting ? position : Get(() => player.PlaybackSession.Position.TotalSeconds, 0);
    public double Duration => Get(() => player.PlaybackSession.NaturalDuration.TotalSeconds, 0);
    public double Rate
    {
        get => rate;
        set
        {
            if (clock is { IsRunning: true } c)
            {
                position = CurrentTime;
                c.Restart();
            }
            rate = value <= 0 ? 1 : value;
            if (!waiting && clock is null) Do(() => player.PlaybackSession.PlaybackRate = rate);
        }
    }

    /// <summary>開始、暫停、換檔案、知道長度了（可能不在 UI 執行緒）</summary>
    public event Action? StateChanged;
    /// <summary>換了位置（在 UI 執行緒）：播放列沒在播放時不會自己更新，要叫它</summary>
    public event Action? Moved;
    /// <summary>跳了幾次、最後一次跳到幾秒（逐字稿分得出是跳過去的，還是播到下一句；同 Mac 的 Player.seeks）。換檔案後接回原本的位置不算</summary>
    public int Seeks { get; private set; }
    public double Sought { get; private set; }
    /// <summary>開始播放時（本機只留最近的錄音從最後一次用到算，M§127）</summary>
    public event Action? Played;

    /// <summary>從哪一條紀錄的時間點開始播的（M§101.2、R127.3）：那一條的時間點用強調色；其他地方跳轉、換錄音就清掉</summary>
    public string? Anchor { get; private set; }
    /// <summary>Anchor 變了（紀錄分頁就地換那兩列的樣子，不整頁重畫）</summary>
    public event Action? AnchorChanged;

    void SetAnchor(string? anchor)
    {
        if (Anchor == anchor) return;
        Anchor = anchor;
        AnchorChanged?.Invoke();
    }

    public Player()
    {
        player.PlaybackSession.PlaybackStateChanged += (_, _) => StateChanged?.Invoke();
        player.PlaybackSession.NaturalDurationChanged += (_, _) => StateChanged?.Invoke();
        // 播不出來：改回直接播原檔（至少聽得到）
        player.MediaFailed += (_, e) =>
        {
            if (mixed is not { } failed || loaded is not { } path) return;
            Services.Log.Error($"player: mixed source failed {e.Error} 0x{e.ExtendedErrorCode?.HResult:X8}");
            if (e.ExtendedErrorCode?.HResult == NoAudioDevice) return;
            failed.Dispose();
            if (mixed == failed) mixed = null;
            // 這個事件不在 UI 執行緒：同時換了會議就不要把舊的檔案放回去
            if (loaded != path) return;
            Do(() => player.Source = MediaSource.CreateFromUri(new Uri(path)));
            StateChanged?.Invoke();
        };
    }

    /// <summary>mixChannels：「麥克風＋電腦聲音」的錄音（左右聲道是不同的音源），兩個聲道混在一起播</summary>
    public async void Load(string path, bool mixChannels = false)
    {
        if (loaded == path) return;
        Do(() => player.Source = null);
        DisposeMixed();
        loaded = path;
        clock?.Reset();
        position = 0;
        SetAnchor(null);
        StateChanged?.Invoke();
        try
        {
            var task = opening = Task.Run(() => Open(path, mixChannels));
            await task;
            if (opening == task) Ready();
        }
        catch (Exception e) { Services.Log.Error($"player: load failed {e.GetType().Name}"); }
    }

    static Platform.MixedAudioSource? Open(string path, bool mixChannels)
    {
        try { return Platform.MixedAudioSource.Open(path, mixChannels); }
        // 什麼樣的檔案都可能遇到：自己讀不出來就直接播原檔，不能讓 app 當掉
        catch (Exception e)
        {
            Services.Log.Error($"player: can't mix {e.GetType().Name}");
            return null;
        }
    }

    /// <summary>開好的換上去。還沒開好就按播放、跳轉時在這裡等。false：沒有可以出聲的裝置，還沒交給 MediaPlayer</summary>
    bool Ready()
    {
        if (loaded is not { } path) return false;
        if (clock is not null) return true;
        if (opening is { } task)
        {
            opening = null;
            mixed = task.GetAwaiter().GetResult();
            waiting = true;
        }
        if (!waiting) return true;
        if (!Platform.AudioOutputs.Available())
        {
            StateChanged?.Invoke();
            return false;
        }
        waiting = false;
        var source = mixed is { } m ? MediaSource.CreateFromMediaStreamSource(m.Source) : MediaSource.CreateFromUri(new Uri(path));
        Do(() => player.Source = source);
        // 換了檔案系統會改回一倍速。沒有音效裝置時設一次要等兩三秒，本來就是一倍就不設
        if (rate != 1 || Get(() => player.PlaybackSession.PlaybackRate, 1) != 1) Rate = rate;
        if (position > 0) Do(() => player.PlaybackSession.Position = TimeSpan.FromSeconds(position));
        StateChanged?.Invoke();
        return true;
    }

    public void Unload()
    {
        Do(player.Pause);
        Do(() => player.Source = null);
        DisposeMixed();
        clock?.Reset();
        loaded = null;
        SetAnchor(null);
        StateChanged?.Invoke();
    }

    void DisposeMixed()
    {
        // 還在開的：開好就關掉
        opening?.ContinueWith(t => t.Result?.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
        opening = null;
        waiting = false;
        mixed?.Dispose();
        mixed = null;
    }

    /// <summary>
    /// anchor：紀錄的條目按了自己的時間點（M§101.2）；其他的跳轉（播放條、逐字稿、鍵盤、議題帶）不給，會清掉。
    /// restoring：換了檔案、接回原本的位置，不是使用者跳的
    /// </summary>
    public void Seek(double seconds, bool play = true, string? anchor = null, bool restoring = false)
    {
        if (!IsLoaded) return;
        var ready = Ready();
        SetAnchor(anchor);
        position = Math.Max(0, seconds);
        if (!restoring) (Seeks, Sought) = (Seeks + 1, position);
        if (clock is { IsRunning: true } c) c.Restart();
        else if (ready && clock is null) Do(() => player.PlaybackSession.Position = TimeSpan.FromSeconds(position));
        Moved?.Invoke();
        if (!play || !ready) return;
        Play();
    }

    public void Toggle()
    {
        if (!IsLoaded || !Ready()) return;
        if (IsPlaying)
        {
            Pause();
            return;
        }
        Play();
    }

    void Play()
    {
        if (clock is { } c)
        {
            c.Start();
            StateChanged?.Invoke();
        }
        else Do(player.Play);
        Played?.Invoke();
    }

    void Pause()
    {
        if (clock is { } c)
        {
            position = CurrentTime;
            c.Reset();
            StateChanged?.Invoke();
        }
        else Do(player.Pause);
    }

#if DEBUG
    /// <summary>控制通道的 playerclock on|off：打開、關掉假播放（見 clock）</summary>
    public void DebugClock(bool on)
    {
        if (on == (clock is not null)) return;
        position = CurrentTime;
        clock = on ? new Stopwatch() : null;
        StateChanged?.Invoke();
    }
#endif

    public void Dispose()
    {
        player.Dispose();
        DisposeMixed();
    }

    // 沒有音訊輸出裝置（沒接喇叭的桌機、裝置被停用）時 MediaPlayer 的操作會丟出 0x800F1000「並未偵測出安裝元件」：
    // 播不出聲音就算了，不能讓 app 當掉（2026-10-21 在沒有音效卡的虛擬機看到）
    static void Do(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            Services.Log.Error($"player: {e.GetType().Name} 0x{e.HResult:X8}");
        }
    }

    static T Get<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { return fallback; }
    }
}
