namespace Shiyin.Services;

/// <summary>
/// 正在跑的程式（design-windows §12.4、D309）：收音的程序是哪個會議 app、使用紀錄寫的「使用中」還算不算數。
/// 純邏輯：程序清單、套件家族名稱（小寫，沒有封裝的是 null）、什麼時候開始跑的（讀不到是 null）由 Shiyin.Platform.Windows 給
/// </summary>
public sealed class RunningApps(IEnumerable<RunningApps.Process> processes, Func<int, string?> package, Func<int, DateTime?> started)
{
    /// <summary>Exe：執行檔名稱（小寫）</summary>
    public sealed record Process(int Id, int Parent, string Exe);

    const string WebView = "msedgewebview2.exe";
    readonly Dictionary<int, Process> all = processes.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());

    /// <summary>這個程序是哪個會議 app、瀏覽器（不認識的是 null）。WebView2 的程序往上找打開它的那個程式</summary>
    public string? AppOf(int pid)
    {
        for (var hops = 0; hops < 10; hops++)
        {
            if (all.GetValueOrDefault(pid) is not { } process) return null;
            if (Known(process) is { } app) return app;
            if (process.Exe != WebView) return null;
            pid = process.Parent;
        }
        return null;
    }

    /// <summary>
    /// 使用紀錄寫著這個程式（套件家族名稱或執行檔）從 since 用到現在：是哪個會議 app。
    /// 程式已經不在、或是之後才打開的，就是當掉、強制關機時沒寫到停止的時間，不算
    /// </summary>
    public string? StillUsing(string name, bool packaged, DateTime since) =>
        all.Values.Where(p => (packaged ? package(p.Id) : p.Exe) == name && (started(p.Id) is not { } at || at <= since))
            .Select(Known).FirstOrDefault(app => app is not null);

    /// <summary>套件名稱不在名單的看執行檔（Microsoft Store 版的 Slack、Firefox）</summary>
    string? Known(Process process) => (package(process.Id) is { } family ? MeetingDetector.Known(family) : null) ?? MeetingDetector.Known(process.Exe);
}
