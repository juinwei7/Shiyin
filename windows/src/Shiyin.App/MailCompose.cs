using System.Runtime.InteropServices;
using Microsoft.Win32;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// 用 email 寄出（R125.11、M§99.4、design-windows §11.58、D225）：用使用者的郵件程式開新郵件、附件放好。
/// 先用 Simple MAPI（傳統 Outlook、Thunderbird 這類），不支援時（新版 Outlook、Windows 的郵件、沒有預設的郵件程式）改開 Windows 的分享視窗
/// </summary>
public static class MailCompose
{
    const int MapiLogonUi = 0x1, MapiDialog = 0x8;
    const int SuccessSuccess = 0, MapiUserAbort = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MapiMessageW
    {
        public int Reserved;
        public string Subject;
        public string NoteText;
        public IntPtr MessageType, DateReceived, ConversationId;
        public int Flags;
        public IntPtr Originator;
        public int RecipCount;
        public IntPtr Recips;
        public int FileCount;
        public IntPtr Files;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MapiFileDescW
    {
        public int Reserved;
        public int Flags;
        public int Position;
        public string PathName;
        public string FileName;
        public IntPtr FileType;
    }

    [DllImport("MAPI32.DLL", CharSet = CharSet.Unicode)]
    static extern int MAPISendMailW(IntPtr session, IntPtr uiParam, ref MapiMessageW message, int flags, int reserved);

    /// <summary>開新郵件；MAPI 不行時開分享視窗（選 Outlook 或郵件）</summary>
    public static async Task Compose(MainWindow window, string subject, string body, IReadOnlyList<string> files)
    {
        try
        {
            if (HasMapiClient())
            {
                var result = await SendMail(subject, body, files);
                if (result is SuccessSuccess or MapiUserAbort) return;
                Log.Info($"MAPI failed ({result}); using the share sheet");
            }
            await Share.Files(window, files, subject);
        }
        catch (Exception e)
        {
            // 分享視窗也打不開（例如檔案被鎖住）：打開附件的資料夾，讓使用者自己拖進郵件（同 Mac 找不到郵件 app 時）
            Log.Error($"compose email failed: {e.GetType().Name} 0x{e.HResult:X8}");
            if (files.Count > 0 && Path.GetDirectoryName(files[0]) is { } folder)
                _ = Windows.System.Launcher.LaunchFolderPathAsync(folder);
            window.ShowError(Shiyin.Localization.L.T("找不到郵件 app，附件在這個資料夾，可以拖進郵件裡"));
        }
    }

    /// <summary>
    /// 有沒有支援 Simple MAPI 的預設郵件程式（Clients\Mail 的預設值，那個程式有 DLLPath）。沒有時不呼叫 MAPI：
    /// Windows 會先跳自己的「沒有相關的電子郵件程式」（虛擬機實測），按掉才輪到分享視窗
    /// </summary>
    static bool HasMapiClient()
    {
        try
        {
            // 預設的郵件程式：使用者自己設的（HKCU）優先；那個程式的 DLLPath 常常只登錄在 HKLM（傳統 Outlook 就是），兩邊都找
            string? name = null;
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var clients = root.OpenSubKey(@"Software\Clients\Mail");
                if (clients?.GetValue(null) is string { Length: > 0 } value) { name = value; break; }
            }
            if (name is null) return false;
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var client = root.OpenSubKey($@"Software\Clients\Mail\{name}");
                if (client?.GetValue("DLLPath") is string { Length: > 0 } || client?.GetValue("DLLPathEx") is string { Length: > 0 }) return true;
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return false;
    }

    /// <summary>
    /// MAPISendMailW 會一直等到使用者寄出或關掉新郵件，在另一條 STA 執行緒做（不卡住畫面）。
    /// 回傳 MAPI 的結果；MAPI32.DLL 不在或沒有這個函式時是 -1
    /// </summary>
    static Task<int> SendMail(string subject, string body, IReadOnlyList<string> files)
    {
        var done = new TaskCompletionSource<int>();
        var thread = new Thread(() =>
        {
            var size = Marshal.SizeOf<MapiFileDescW>();
            var array = Marshal.AllocHGlobal(size * files.Count);
            var written = 0;
            try
            {
                for (; written < files.Count; written++)
                    Marshal.StructureToPtr(new MapiFileDescW { Position = -1, PathName = files[written], FileName = Path.GetFileName(files[written]) },
                        array + written * size, false);
                var message = new MapiMessageW { Subject = subject, NoteText = body, FileCount = files.Count, Files = array };
                done.SetResult(MAPISendMailW(IntPtr.Zero, IntPtr.Zero, ref message, MapiLogonUi | MapiDialog, 0));
            }
            catch (Exception e)
            {
                // MAPI32.DLL 不在、沒有這個函式，或郵件程式出錯：都改用分享視窗（背景執行緒的例外不接住會讓整個 app 結束）
                Log.Error($"MAPISendMailW failed: {e.GetType().Name}");
                done.TrySetResult(-1);
            }
            finally
            {
                for (var i = 0; i < written; i++) Marshal.DestroyStructure<MapiFileDescW>(array + i * size);
                Marshal.FreeHGlobal(array);
            }
        }) { IsBackground = true, Name = "MAPISendMail" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
