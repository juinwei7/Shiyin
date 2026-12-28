using System.Runtime.InteropServices;
using Shiyin.Services;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace Shiyin.Platform;

/// <summary>
/// Velopack 那一邊（design-windows §14.2、D50）：GitHub Releases 找新版、下載、套用並重開。
/// 驗證更新金鑰、SHA-256 在 Services 的 Updater；這裡只負責 Velopack
/// </summary>
public sealed class VelopackUpdates : IUpdatePlatform
{
    public const string Repository = "https://github.com/juinwei7/Shiyin";

    readonly UpdateManager manager;
    readonly HttpClient http;
    readonly string? testSource;
    UpdateInfo? pending;

    /// <param name="testSource">只有測試更新的建置（pack.ps1 -UpdateTest）會給：從這個網址讀 Velopack 的更新檔和更新說明，不讀 GitHub</param>
    public VelopackUpdates(HttpClient http, string? testSource = null)
    {
        this.http = http;
        this.testSource = testSource?.TrimEnd('/');
        // GitHub 的 release 清單讀 100 筆（Velopack 原本只讀 10 筆，Mac 的 release 多時會找不到 Windows 的，§14.3、D94）
        IUpdateSource source = this.testSource is null ? new WindowsReleaseSource(Repository) : new SimpleWebSource(this.testSource);
        manager = new UpdateManager(source, null, null);
    }

    public bool IsInstalled => manager.IsInstalled;
    public string CurrentVersion => manager.CurrentVersion?.ToString() ?? "0";
    public string Arch => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    public async Task<(string Version, string? Notes)?> Check(CancellationToken cancel)
    {
        if (!manager.IsInstalled) return null;
        pending = await manager.CheckForUpdatesAsync();
        return pending is { IsDowngrade: false } info ? (info.TargetFullRelease.Version.ToString(), info.TargetFullRelease.NotesMarkdown) : null;
    }

    public async Task<IReadOnlyDictionary<string, string>> Download(string version, Action<int> progress, CancellationToken cancel)
    {
        var info = pending is not null && pending.TargetFullRelease.Version.ToString() == version ? pending
            : await manager.CheckForUpdatesAsync() ?? throw new UpdateException(Localization.L.T("更新檔裡找不到拾音"));
        pending = info;
        await manager.DownloadUpdatesAsync(info, progress, cancel);
        var packages = VelopackLocator.Current.PackagesDir ?? throw new UpdateException(Localization.L.T("更新檔裡找不到拾音"));
        return new Dictionary<string, string> { [info.TargetFullRelease.FileName] = Path.Combine(packages, info.TargetFullRelease.FileName) };
    }

    /// <summary>同一個 Release 的 shiyin-update-win-&lt;架構&gt;.json 和 .sig（tag 是 win-v&lt;版本&gt;，D51）</summary>
    public async Task<(byte[] Manifest, string Signature)> FetchManifest(string version, CancellationToken cancel)
    {
        var baseUrl = testSource is null ? $"{Repository}/releases/download/win-v{version}/shiyin-update-win-{Arch}.json" : $"{testSource}/shiyin-update-win-{Arch}.json";
        var manifest = await http.GetByteArrayAsync(baseUrl, cancel);
        var signature = await http.GetStringAsync(baseUrl + ".sig", cancel);
        return (manifest, signature);
    }

    public void DeleteDownloads(string version)
    {
        if (pending?.TargetFullRelease is not { } asset) return;
        if (VelopackLocator.Current.PackagesDir is not { } packages) return;
        Shiyin.IO.LocalFiles.TryDelete(Path.Combine(packages, asset.FileName));
    }

    public void ApplyAndRestart(string version)
    {
        if (Downloaded(version) is { } asset) manager.ApplyUpdatesAndRestart(asset, []);
    }

    /// <summary>
    /// 已經下載、驗證過的那一版（M§142.6）：剛下載的是 pending；之後又檢查到更新的版本時 pending 換掉了，
    /// 改用 Velopack 記著的本機更新檔。版本不對就不套用（不會套到還沒驗證的版本）
    /// </summary>
    public bool HasDownloaded(string version) => Downloaded(version) is not null;

    VelopackAsset? Downloaded(string version)
    {
        if (pending?.TargetFullRelease is { } asset && asset.Version.ToString() == version) return asset;
        return manager.UpdatePendingRestart is { } local && local.Version.ToString() == version ? local : null;
    }

    /// <summary>
    /// 完全沒有網路（R169.11）：沒有任何連上的網路介面（飛航模式、沒接線、Wi-Fi 沒連上）。寧可漏判、不能誤判成沒有網路
    /// （誤判的電腦永遠不會自動更新）：
    /// 不用 Windows 的「有沒有網際網路」（公司網路擋掉它的探測時會一直說沒有）；不看預設閘道（撥接、行動網卡、只走代理的網路可能沒有）。
    /// 所以裝了 WSL、Hyper-V、虛擬機軟體的電腦（虛擬網卡一直連著）關了 Wi-Fi 也算有網路，照原本的做。
    /// 自己列舉：GetIsNetworkAvailable 讀不到時是回「沒有」。讀不到當成有網路
    /// </summary>
    public bool IsOffline
    {
        get
        {
            try
            {
                return !System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                    n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                    && n.NetworkInterfaceType is not (System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                        or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel));
            }
            catch (Exception e)
            {
                Log.Error($"network availability unavailable: {e.GetType().Name}");
                return false;
            }
        }
    }

    /// <summary>
    /// 計量付費連線（R169.4、M§142.6）：網路的費用是固定上限或依用量計費，或漫遊、超過上限。讀不到當成不是
    /// </summary>
    public bool IsMetered
    {
        get
        {
            try
            {
                var cost = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost();
                return cost is not null && (cost.NetworkCostType is Windows.Networking.Connectivity.NetworkCostType.Fixed
                    or Windows.Networking.Connectivity.NetworkCostType.Variable || cost.Roaming || cost.OverDataLimit);
            }
            catch (Exception e)
            {
                Log.Error($"network cost unavailable: {e.GetType().Name}");
                return false;
            }
        }
    }

    /// <summary>
    /// 拾音結束後套用、不重開（R169.3）：Velopack 的 Update.exe 等這個程式結束（最多 60 秒）再套用。
    /// 沒套用成（當機、強制結束）的話，下次打開時 Updater.Restore 找回驗證過的版本、這次結束再套用。
    /// Velopack 啟動時自動套用關掉了（Program.Main）：下載完、還沒驗證簽章時結束的話，下次打開會套用沒驗證過的更新檔
    /// </summary>
    public void ApplyOnExit(string version)
    {
        if (Downloaded(version) is { } asset) manager.WaitExitThenApplyUpdates(asset, silent: true, restart: false);
    }
}

/// <summary>
/// 結束時交給 Velopack 套用的更新還在等、還在套用（結束後幾秒內又打開拾音，M§142.6、design-windows §14.2）：
/// Update.exe 套用時會結束安裝資料夾（ShiyinApp）裡所有的程式，這時打開的拾音（含剛開始的錄音）會被結束掉。
/// 看到的話這次不打開：把 Update.exe 複製到暫存資料夾（放在 ShiyinApp 裡的也會被結束），用它的 start 等套完再打開新版，
/// 自己馬上結束（還沒出現任何畫面）
/// </summary>
public static class PendingApply
{
    public static bool HandOff(IReadOnlyList<string> args)
    {
        // Velopack 套用完重新打開的就是這一次：它自己的 Update.exe 可能還沒結束
        if (!Shortcuts.IsInstalledApp || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VELOPACK_RESTART"))) return false;
        if (VelopackLocator.Current.UpdateExePath is not { } update || !File.Exists(update)
            || VelopackLocator.Current.RootAppDir is not { } root) return false;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(update)))
        {
            try
            {
                if (!string.Equals(p.MainModule?.FileName, update, StringComparison.OrdinalIgnoreCase)) continue;
                var waiter = CopyOutside(update);
                var start = new System.Diagnostics.ProcessStartInfo(waiter) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in new[] { "start", "--silent", "--rootDir", root, "--waitPid", p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), "--" })
                    start.ArgumentList.Add(a);
                foreach (var a in args) start.ArgumentList.Add(a);
                System.Diagnostics.Process.Start(start);
                return true;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException) { }
        }
        return false;
    }

    /// <summary>%TEMP%\Shiyin-reopen\&lt;這個程序&gt;\Update.exe；之前留下、已經沒在用的順便刪掉</summary>
    static string CopyOutside(string update)
    {
        var parent = Path.Combine(Path.GetTempPath(), "Shiyin-reopen");
        if (Directory.Exists(parent))
            foreach (var old in Directory.GetDirectories(parent))
                try { Directory.Delete(old, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var dir = Path.Combine(parent, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        var copy = Path.Combine(dir, Path.GetFileName(update));
        File.Copy(update, copy, true);
        return copy;
    }
}
