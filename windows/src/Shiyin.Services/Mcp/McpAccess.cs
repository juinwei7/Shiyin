using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Shiyin.Services.Mcp;

/// <summary>AI 工具可以做的事（M§133.1、R158、design-windows §11.80）：只能讀取（預設）、可以修改、可以修改和刪除</summary>
public enum McpAccess { Read, Edit, Delete }

/// <summary>權限的規則（同 Mac 的 MCPAccess）</summary>
public static class McpPermissions
{
    public static readonly string[] EditTools = ["update_meeting_notes", "update_meeting_info", "rename_speaker", "replace_text"];
    public static readonly string[] DeleteTools = ["delete_meeting"];

    /// <summary>設定的值（settings.json 的 mcpAccess）；沒有值、不認得的值都是只能讀取（同 Mac 的 rawValue，分大小寫）</summary>
    public static McpAccess Parse(string? setting) => setting switch
    {
        "edit" => McpAccess.Edit,
        "delete" => McpAccess.Delete,
        _ => McpAccess.Read,
    };

    /// <summary>存進設定的值</summary>
    public static string Code(this McpAccess access) => access switch
    {
        McpAccess.Edit => "edit",
        McpAccess.Delete => "delete",
        _ => "read",
    };

    /// <summary>這個工具要的權限</summary>
    public static McpAccess Required(string tool) =>
        DeleteTools.Contains(tool) ? McpAccess.Delete : EditTools.Contains(tool) ? McpAccess.Edit : McpAccess.Read;

    public static bool Allows(this McpAccess access, string tool) => access >= Required(tool);

    /// <summary>權限不夠時回給 AI 的原因：請使用者到設定的哪裡改（中英文的選項名稱都寫，同 Mac）</summary>
    public static string Denied(string tool)
    {
        const string place = "under \"AI 工具可以做的事 / What AI tools can do\" in Shiyin › Settings › AI Tools (AI 工具).";  // l10n-skip
        return Required(tool) == McpAccess.Delete
            ? "Shiyin doesn't let AI tools delete meetings. To delete meetings, ask the user to choose \"可以修改和刪除 / Can edit and delete\" " + place  // l10n-skip
            : "Shiyin only lets AI tools read meetings. To change meetings, ask the user to choose \"可以修改 / Can edit\" " + place;  // l10n-skip
    }
}

/// <summary>
/// AI 工具改了資料庫，通知開著的拾音重新載入（M§133.4、design-windows §11.80）：具名事件 Local\Shiyin.Changed.&lt;代號&gt;。
/// 代號是 SHIYIN_HOME 的代號：只通知用同一個資料夾的拾音（DEBUG 版用暫存資料夾時不會收到使用者的）
/// </summary>
public static class McpChangeNotice
{
    /// <summary>路徑的 UTF-8 SHA-256 前 12 個十六進位小寫（同 Mac 的 MCPChangeNotice.code）</summary>
    public static string Code(string home) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(home)))[..12];

    /// <summary>
    /// 事件的名字：SHIYIN_HOME 的完整路徑（Path.GetFullPath；結尾的「\」拿掉，同 Mac 的 standardizedFileURL：
    /// app 和 shiyin-mcp.exe 拿到的 SHIYIN_HOME 寫法差一個結尾的斜線時還是同一個）
    /// </summary>
    public static string Name(string home) => @"Local\Shiyin.Changed." + Code(Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)));

    /// <summary>shiyin-mcp.exe 寫入後：拾音開著（事件在）就叫醒它，沒開就不送。只有 Windows</summary>
    public static void Post(string home)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            if (!EventWaitHandle.TryOpenExisting(Name(home), out var handle)) return;
            using (handle) handle.Set();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            Log.Error($"mcp change notice failed: {e.GetType().Name}");
        }
    }

    /// <summary>
    /// app 啟動時建立同名的事件（AutoReset），背景執行緒等著，收到就叫 handler（在背景執行緒，呼叫的人自己切回 UI 執行緒）。
    /// 回傳事件（留著，app 結束時才放掉）；不是 Windows、建不起來是 null
    /// </summary>
    public static EventWaitHandle? Observe(string home, Action handler)
    {
        if (!OperatingSystem.IsWindows()) return null;
        EventWaitHandle handle;
        try { handle = new EventWaitHandle(false, EventResetMode.AutoReset, Name(home)); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            Log.Error($"mcp change observer failed: {e.GetType().Name}");
            return null;
        }
        var thread = new Thread(() =>
        {
            while (true)
            {
                try { handle.WaitOne(); }
                catch (ObjectDisposedException) { return; }
                try { handler(); }
                catch (Exception e) { Log.Error($"mcp change handler failed: {e.GetType().Name}"); }
            }
        }) { IsBackground = true, Name = "mcp-changed" };
        thread.Start();
        return handle;
    }
}

/// <summary>
/// shiyin-mcp.exe 有沒有套件身分（design-windows §11.80）：MSIX 打包的 AI 工具（例如 Claude Desktop）叫起來的子程序會繼承套件身分，
/// Windows 把它在 AppData 新建的檔案（SQLite 的 -wal、-shm）放進那個套件自己的資料夾，拾音看到的是另一份：這時修改、刪除的工具不寫
/// </summary>
public static class PackageIdentity
{
    const int ErrorInsufficientBuffer = 122;

    static readonly Lazy<bool> current = new(Detect);

    /// <summary>這個程序有套件身分（不會變，算一次）；不是 Windows 是 false</summary>
    public static bool Current() => current.Value;

    /// <summary>GetCurrentPackageFullName（長度給 0）：15700（APPMODEL_ERROR_NO_PACKAGE）是沒有；122（緩衝區不夠）或 0 是有；其他的當成沒有</summary>
    static bool Detect()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            uint length = 0;
            return GetCurrentPackageFullName(ref length, IntPtr.Zero) is 0 or ErrorInsufficientBuffer;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll")]
    static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}
