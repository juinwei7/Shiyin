using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Shiyin.Services;

namespace Shiyin.Platform;

/// <summary>
/// 哪些會議 app 正在用麥克風（design-windows §12.4、D309），兩個來源合起來：
/// 收音裝置上正在收音的工作階段（<see cref="Capturing"/>），和隱私設定的使用紀錄（<see cref="Recorded"/>，新版的 Windows 11 可能不再寫）
/// </summary>
public sealed class WindowsMicrophoneUsage : IMicrophoneUsage
{
    /// <summary>封裝的 app 用套件家族名稱當子鍵，桌面 app 在 NonPackaged 下、路徑的 \ 換成 #；LastUsedTimeStop = 0 表示正在用</summary>
    const string Root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    readonly string self = (Environment.ProcessPath ?? "").ToLowerInvariant();
    /// <summary>每 2 秒看一次：讀不到只記一次</summary>
    readonly HashSet<string> failed = [];

    public IReadOnlySet<string> AppsUsingMicrophone()
    {
        var running = new Lazy<RunningApps>(Running);
        return Read("audio sessions", () => Capturing(running)).Union(Read("usage records", () => Recorded(running))).ToHashSet();
    }

    HashSet<string> Read(string source, Func<HashSet<string>> read)
    {
        try { return read(); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (failed.Add(source)) Log.Error($"microphone usage unreadable ({source}): {e.GetType().Name}");
            return [];
        }
    }

    /// <summary>每個啟用中的收音裝置上，狀態是 Active 的工作階段。拾音自己不算</summary>
    public HashSet<string> Capturing(Lazy<RunningApps>? running = null)
    {
        running ??= new(Running);
        var result = new HashSet<string>();
        using var devices = new MMDeviceEnumerator();
        foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using var _ = device;
            try
            {
                var sessions = device.AudioSessionManager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    using var session = sessions[i];
                    if (session.State != AudioSessionState.AudioSessionStateActive) continue;
                    var pid = (int)session.GetProcessID;
                    if (pid != 0 && pid != Environment.ProcessId && running.Value.AppOf(pid) is { } app) result.Add(app);
                }
            }
            // 剛拔掉的裝置、剛結束的工作階段：跳過，下一次再看
            catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or InvalidOperationException) { }
        }
        return result;
    }

    /// <summary>使用紀錄寫著「使用中」、程式也還在跑的</summary>
    public HashSet<string> Recorded(Lazy<RunningApps>? running = null)
    {
        running ??= new(Running);
        var result = new HashSet<string>();
        using var root = Registry.CurrentUser.OpenSubKey(Root);
        if (root is null) return result;
        foreach (var name in root.GetSubKeyNames())
        {
            if (name == "NonPackaged")
            {
                using var nonPackaged = root.OpenSubKey(name);
                if (nonPackaged is null) continue;
                foreach (var app in nonPackaged.GetSubKeyNames())
                {
                    var path = app.Replace('#', '\\').ToLowerInvariant();
                    var exe = Path.GetFileName(path);
                    if (path != self && MeetingDetector.Known(exe) is not null && Since(nonPackaged, app) is { } since) Add(exe, packaged: false, since);
                }
                continue;
            }
            if (Since(root, name) is { } at) Add(name.ToLowerInvariant(), packaged: true, at);
        }
        return result;

        void Add(string name, bool packaged, DateTime since) { if (running.Value.StillUsing(name, packaged, since) is { } app) result.Add(app); }
    }

    /// <summary>從什麼時候用到現在；沒有在用是 null</summary>
    static DateTime? Since(RegistryKey parent, string name)
    {
        using var key = parent.OpenSubKey(name);
        return key?.GetValue("LastUsedTimeStop") is long and 0 && key.GetValue("LastUsedTimeStart") is long start and > 0 ? DateTime.FromFileTimeUtc(start) : null;
    }

    static RunningApps Running() => new(Snapshot(), Packages.FamilyOf, Started);

    static List<RunningApps.Process> Snapshot()
    {
        var list = new List<RunningApps.Process>();
        var snapshot = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
        if (snapshot == -1) return list;
        try
        {
            var entry = new Native.PROCESSENTRY32 { Size = (uint)Marshal.SizeOf<Native.PROCESSENTRY32>() };
            for (var more = Native.Process32First(snapshot, ref entry); more; more = Native.Process32Next(snapshot, ref entry))
                list.Add(new((int)entry.ProcessId, (int)entry.ParentProcessId, entry.Exe.ToLowerInvariant()));
        }
        finally { Native.CloseHandle(snapshot); }
        return list;
    }

    static DateTime? Started(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }
}
