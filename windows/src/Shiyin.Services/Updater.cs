using System.Security.Cryptography;
using System.Text.Json;
using Shiyin.Localization;

namespace Shiyin.Services;

/// <summary>更新失敗記在匿名統計的哪一種（R149.4、M§125.2）；Windows 裝在使用者自己的資料夾，沒有 Mac 的「沒有權限替換」</summary>
public enum UpdateFailure { Busy, Download, Signature, Other }

public sealed class UpdateException(string message, UpdateFailure reason = UpdateFailure.Other) : Exception(message)
{
    public UpdateFailure Reason => reason;
}

/// <summary>
/// 更新檔的說明（design-windows §14.2、D50）：CI 打包後寫「版本、架構、每個套件檔的 SHA-256」，用更新金鑰（ECDSA P-256）簽章，
/// 跟 Release 一起上傳（shiyin-update-win-&lt;架構&gt;.json 和 .sig）。app 內建公鑰，套用前驗證。等於 Mac 的「新版要跟目前同一個簽章身分」
/// </summary>
public sealed record UpdateManifest(string Version, string Arch, IReadOnlyList<UpdateManifest.PackageFile> Files, string? Notes = null)
{
    public sealed record PackageFile(string Name, long Size, string Sha256);

    public static UpdateManifest? Parse(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var files = r.GetProperty("files").EnumerateArray().Select(f => new PackageFile(
                f.GetProperty("name").GetString()!, f.GetProperty("size").GetInt64(), f.GetProperty("sha256").GetString()!.ToLowerInvariant())).ToList();
            var version = r.GetProperty("version").GetString()!;
            var arch = r.GetProperty("arch").GetString()!;
            if (files.Count == 0 || files.Any(f => f.Name.IndexOfAny(['/', '\\', ':']) >= 0 || f.Name.StartsWith('.'))) return null;
            return new UpdateManifest(version, arch, files, r.TryGetProperty("notes", out var n) ? n.GetString() : null);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or NullReferenceException)
        {
            return null;
        }
    }

    public string Json()
    {
        var o = new System.Text.Json.Nodes.JsonObject
        {
            ["version"] = Version, ["arch"] = Arch,
            ["files"] = new System.Text.Json.Nodes.JsonArray(Files.Select(f => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
            {
                ["name"] = f.Name, ["size"] = f.Size, ["sha256"] = f.Sha256,
            }).ToArray()),
        };
        if (Notes is not null) o["notes"] = Notes;
        return o.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}

public static class UpdateSignature
{
    /// <summary>簽 manifest 檔案的原始位元組（DER 格式的 ECDSA P-256、SHA-256），回傳 base64</summary>
    public static string Sign(byte[] manifest, string privateKeyPem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privateKeyPem);
        return Convert.ToBase64String(key.SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    public static bool Verify(byte[] manifest, string signatureBase64, string publicKeyPem)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(publicKeyPem);
            return key.KeySize == 256
                && key.VerifyData(manifest, Convert.FromBase64String(signatureBase64.Trim()), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>產生一把更新金鑰（scripts/windows/update-key.cs 用）：私鑰、公鑰的 PEM</summary>
    public static (string Private, string Public) Generate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key.ExportPkcs8PrivateKeyPem(), key.ExportSubjectPublicKeyInfoPem());
    }
}

/// <summary>Velopack 那一邊（Platform）：找新版、下載、套用並重開</summary>
public interface IUpdatePlatform
{
    string CurrentVersion { get; }
    /// <summary>x64 / arm64</summary>
    string Arch { get; }
    /// <summary>有比較新的版本就回傳版本號和說明；沒有回傳 null</summary>
    Task<(string Version, string? Notes)?> Check(CancellationToken cancel);
    /// <summary>下載新版的套件，回傳下載好的檔案（檔名 → 路徑）</summary>
    Task<IReadOnlyDictionary<string, string>> Download(string version, Action<int> progress, CancellationToken cancel);
    /// <summary>同一個 Release 裡的 shiyin-update-win-&lt;架構&gt;.json 和 .sig</summary>
    Task<(byte[] Manifest, string Signature)> FetchManifest(string version, CancellationToken cancel);
    void DeleteDownloads(string version);
    /// <summary>結束拾音、套用、重新開啟</summary>
    void ApplyAndRestart(string version);
}

/// <summary>
/// app 內更新（R10.6、M§12；design-windows §14.2）：檢查 → 使用者同意 → 下載 → 驗證更新金鑰的簽章、版本、架構、SHA-256 → 套用。
/// 錄音、轉錄、整理進行中不更新；驗證不過就刪掉下載的檔案，舊版完全不受影響。
/// onEvent：匿名統計的次數（R149、M§125.2，AppHost 接到 UsageStats.UpdateEvent）：started、failed 加上原因（FailureKey）、checkFailed
/// </summary>
public sealed class Updater(IUpdatePlatform platform, string publicKeyPem, AppSettings settings, Func<bool> busy, Action<string>? onEvent = null)
{
    public abstract record State
    {
        public sealed record Idle : State;
        public sealed record Checking : State;
        public sealed record UpToDate : State;
        public sealed record Available(string Version, string? Notes) : State;
        public sealed record Downloading(int Percent) : State;
        public sealed record Installing : State;
        public sealed record Failed(string Reason) : State;

        public string Label => this switch
        {
            Checking => L.T("正在檢查…"),
            UpToDate => L.T("已是最新版本"),
            Available a => L.F("有新版本 %@", a.Version),
            Downloading d => L.F("正在下載更新 %lld%%…", (long)d.Percent),
            Installing => L.T("正在準備安裝…"),
            Failed f => f.Reason,
            _ => "",
        };
    }

    const string LastCheckedKey = "updateLastChecked";

    public State Current { get; private set; } = new State.Idle();
    public event Action? Changed;

    /// <summary>套用更新、重開之前做的事（畫面還沒存的字先存起來）：更新器直接結束程式，不會經過「結束拾音」</summary>
    public Func<Task>? BeforeRestart { get; set; }

    void Set(State state)
    {
        Current = state;
        Changed?.Invoke();
    }

    /// <summary>版本號依數字逐段比較，例如 3.0.10 比 3.0.9 新</summary>
    public static bool IsNewer(string candidate, string current)
    {
        static int[] Parts(string v) => v.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var (a, b) = (Parts(candidate), Parts(current));
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var (x, y) = (i < a.Length ? a[i] : 0, i < b.Length ? b[i] : 0);
            if (x != y) return x > y;
        }
        return false;
    }

    /// <summary>啟動 30 秒後檢查一次，之後每小時看看距離上次檢查是否超過 24 小時</summary>
    public async Task RunAutomaticChecks(CancellationToken cancel)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancel);
            while (!cancel.IsCancellationRequested)
            {
                var last = settings.Double(LastCheckedKey) is double t ? DateTimeOffset.FromUnixTimeSeconds((long)t) : DateTimeOffset.MinValue;
                if (DateTimeOffset.UtcNow - last > TimeSpan.FromHours(24)) await Check(userInitiated: false, cancel);
                await Task.Delay(TimeSpan.FromHours(1), cancel);
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task Check(bool userInitiated, CancellationToken cancel = default)
    {
        if (Current is State.Downloading or State.Installing) return;
        try
        {
            Set(new State.Checking());
            var found = await platform.Check(cancel);
            settings.Set(LastCheckedKey, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Set(found is { } f && IsNewer(f.Version, platform.CurrentVersion) ? new State.Available(f.Version, f.Notes) : new State.UpToDate());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // 自動檢查失敗不跳視窗打擾使用者，只顯示在設定裡
            Set(new State.Failed(e.Message));
            onEvent?.Invoke("checkFailed");
            Log.Error($"update check failed: {e.GetType().Name}");
        }
    }

    /// <summary>下載、驗證、套用。失敗回傳原因（也會寫進 Current）；成功時 app 會結束重開，不會回來</summary>
    public async Task<string?> Install(string version, CancellationToken cancel = default)
    {
        // 已經在下載（例如設定頁按了、主視窗的詢問又按一次）就不再下載一次
        if (Current is State.Downloading or State.Installing) return null;
        onEvent?.Invoke("started");
        try
        {
            if (busy()) throw new UpdateException(L.T("錄音或轉錄、整理進行中，完成後再更新"), UpdateFailure.Busy);
            if (!IsNewer(version, platform.CurrentVersion)) throw new UpdateException(L.T("更新檔的版本沒有比較新"));
            Set(new State.Downloading(0));
            // Velopack 的回呼同一個百分比會來好幾次：變了才通知，畫面不用一直重畫（R10.6）
            var files = await platform.Download(version, p => { if (Current != new State.Downloading(p)) Set(new State.Downloading(p)); }, cancel);
            Set(new State.Installing());
            var (manifestBytes, signature) = await platform.FetchManifest(version, cancel);
            await Verify(manifestBytes, signature, version, files, cancel);
            // 下載期間可能開始了錄音或轉錄
            if (busy()) throw new UpdateException(L.T("錄音或轉錄、整理進行中，完成後再更新"), UpdateFailure.Busy);
            if (BeforeRestart is { } before) await before();
            platform.ApplyAndRestart(version);
            return null;
        }
        catch (Exception e)
        {
            // Velopack 自己的例外也要接住：不然狀態停在「正在下載」，這次執行都不能再更新，統計也漏記（R149.4）
            platform.DeleteDownloads(version);
            // 呼叫的人取消的才算取消；HttpClient 逾時也是 OperationCanceledException，算下載失敗
            var canceled = e is OperationCanceledException && cancel.IsCancellationRequested;
            var reason = canceled ? L.T("已取消更新，舊版沒有改動") : e.Message;
            Set(new State.Failed(reason));
            // 取消的不算失敗（R149.1）；其他的記 failed 和原因（R149.4）
            if (!canceled)
            {
                onEvent?.Invoke("failed");
                onEvent?.Invoke(FailureKey(e));
            }
            Log.Error($"update failed: {e.GetType().Name}");
            return reason;
        }
    }

    /// <summary>更新失敗記在匿名統計的哪一種（R149.4、M§125.2）：連不到、下載中斷、逾時、SHA-256 不符都算下載；鍵同 Mac 的 UsageStats.UpdateFailure</summary>
    public static string FailureKey(Exception e) => e switch
    {
        UpdateException { Reason: UpdateFailure.Busy } => "failedBusy",
        UpdateException { Reason: UpdateFailure.Download } => "failedDownload",
        UpdateException { Reason: UpdateFailure.Signature } => "failedSignature",
        UpdateException => "failedOther",
        HttpRequestException or IOException or OperationCanceledException => "failedDownload",
        _ => "failedOther",
    };

    /// <summary>簽章、版本、架構、每個套件檔的 SHA-256 都要對</summary>
    public async Task Verify(byte[] manifestBytes, string signature, string version, IReadOnlyDictionary<string, string> files, CancellationToken cancel)
    {
        if (!UpdateSignature.Verify(manifestBytes, signature, publicKeyPem))
            throw new UpdateException(L.F("新版的簽章跟目前的拾音不符，拒絕安裝（%@）", L.T("更新金鑰不符")), UpdateFailure.Signature);
        var manifest = UpdateManifest.Parse(manifestBytes) ?? throw new UpdateException(L.T("更新資訊的格式不對"));
        if (manifest.Version != version || !IsNewer(manifest.Version, platform.CurrentVersion))
            throw new UpdateException(L.T("更新檔的版本沒有比較新"));
        if (!string.Equals(manifest.Arch, platform.Arch, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException(L.T("更新資訊的格式不對"));
        foreach (var (name, path) in files)
        {
            var expected = manifest.Files.FirstOrDefault(f => f.Name == name) ?? throw new UpdateException(L.T("更新資訊的格式不對"));
            if (new FileInfo(path).Length != expected.Size || await ModelStore.Sha256(path, cancel) != expected.Sha256)
                throw new UpdateException(L.T("下載的檔案驗證失敗（SHA-256 不符），已刪除"), UpdateFailure.Download);
        }
        if (files.Count == 0) throw new UpdateException(L.T("更新檔裡找不到拾音"));
    }
}
