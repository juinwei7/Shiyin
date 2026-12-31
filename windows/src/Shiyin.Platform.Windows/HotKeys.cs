using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.Platform;

/// <summary>哪一組快捷鍵（同 Mac 的 GlobalHotKey.Key；Windows 沒有截圖、字幕）。數字是註冊時的編號</summary>
public enum HotKey { Record = 1, Bookmark = 2, Mic = 3 }

/// <summary>
/// 全域快捷鍵（R11.3、R19.5、design-windows §12.3）：Ctrl+Alt+Shift+R 開始或停止錄音、Ctrl+Alt+Shift+B 標記重點、
/// Ctrl+Alt+Shift+M 暫停或繼續錄麥克風（R116.6、design-windows §11.70；這兩個只在錄音中註冊）。
/// RegisterHotKey 綁在呼叫的執行緒上：開一條有訊息迴圈的執行緒，註冊、取消都在那條執行緒做
/// </summary>
public sealed class GlobalHotKeys : IDisposable
{
    const uint Run = Native.WM_APP + 1, Quit = Native.WM_APP + 2;

    readonly Thread thread;
    uint threadId;
    readonly ManualResetEventSlim started = new();
    readonly ConcurrentQueue<Action> work = new();
    /// <summary>註冊著的；只在那條執行緒上用</summary>
    readonly HashSet<HotKey> registered = [];

    public event Action<HotKey>? Pressed;

    public static string Display(HotKey key) => key switch
    {
        HotKey.Bookmark => "Ctrl+Alt+Shift+B",
        HotKey.Mic => "Ctrl+Alt+Shift+M",
        _ => "Ctrl+Alt+Shift+R",
    };

    /// <summary>設定頁說「以前關掉的」是哪幾組時用</summary>
    public static string Name(HotKey key) => key switch
    {
        HotKey.Bookmark => L.T("標記重點"),
        HotKey.Mic => L.T("暫停麥克風"),
        _ => MeetingLanguages.Ui("錄音", "Record"),
    };

    public GlobalHotKeys()
    {
        thread = new Thread(Loop) { IsBackground = true, Name = "hotkeys" };
        thread.Start();
        started.Wait();
    }

    void Loop()
    {
        threadId = Native.GetCurrentThreadId();
        // 先拿一次訊息讓這條執行緒建立訊息佇列，PostThreadMessage 才送得到
        started.Set();
        while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == Native.WM_HOTKEY) Pressed?.Invoke((HotKey)msg.wParam);
            else if (msg.message == Run) { while (work.TryDequeue(out var item)) item(); }
            else if (msg.message == Quit) break;
        }
        foreach (var key in registered.ToList()) Unregister(key);
    }

    /// <summary>在那條執行緒上做；2 秒沒有回應時是 fallback</summary>
    T OnThread<T>(Func<T> f, T fallback)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        work.Enqueue(() => { try { done.SetResult(f()); } catch (Exception e) { done.SetException(e); } });
        // 訊息佇列可能還沒建好，重試幾次
        for (var i = 0; i < 50 && !Native.PostThreadMessage(threadId, Run, 0, 0); i++) Thread.Sleep(20);
        return done.Task.Wait(TimeSpan.FromSeconds(2)) ? done.Task.Result : fallback;
    }

    bool Register(HotKey key)
    {
        if (registered.Contains(key)) return true;
        var letter = Display(key)[^1];   // 虛擬鍵碼 A～Z 就是大寫字母的編碼
        if (!Native.RegisterHotKey(IntPtr.Zero, (int)key, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_SHIFT | Native.MOD_NOREPEAT, letter))
        {
            Log.Error($"global hot key {key} registration failed: {Marshal.GetLastPInvokeError()}");
            return false;
        }
        registered.Add(key);
        return true;
    }

    void Unregister(HotKey key)
    {
        if (registered.Remove(key)) Native.UnregisterHotKey(IntPtr.Zero, (int)key);
    }

    /// <summary>只註冊這幾組，其他放掉：打開拾音、錄音開始和停止、設定改了的時候叫</summary>
    public void Apply(IEnumerable<HotKey> wanted)
    {
        var keys = wanted.ToHashSet();
        OnThread(() =>
        {
            foreach (var key in Enum.GetValues<HotKey>()) { if (keys.Contains(key)) Register(key); else Unregister(key); }
            return true;
        }, false);
    }

    /// <summary>
    /// 打開了卻註冊不了的（被別的 app 佔用），設定頁列出來（同 Mac）。現在該註冊著的（wanted）試成功就留著：那個 app 後來放掉了，
    /// 拿回來才按得動；沒在錄音時標記重點、暫停麥克風本來就不註冊，試一下馬上放掉
    /// </summary>
    public List<HotKey> Conflicts(IEnumerable<HotKey> enabled, IEnumerable<HotKey> wanted)
    {
        var (keys, keep) = (enabled.ToList(), wanted.ToHashSet());
        return OnThread(() => keys.Where(key =>
        {
            if (registered.Contains(key)) return false;
            if (!Register(key)) return true;
            if (!keep.Contains(key)) Unregister(key);
            return false;
        }).ToList(), []);
    }

    /// <summary>註冊著哪幾組（DEBUG 的 state）</summary>
    public List<HotKey> Registered() => OnThread(() => registered.Order().ToList(), []);

    /// <summary>DEBUG 的 hotkey：模擬按下（不能用送按鍵測）</summary>
    public void Simulate(HotKey key) => Pressed?.Invoke(key);

    public void Dispose()
    {
        Native.PostThreadMessage(threadId, Quit, 0, 0);
        thread.Join(TimeSpan.FromSeconds(2));
    }
}
