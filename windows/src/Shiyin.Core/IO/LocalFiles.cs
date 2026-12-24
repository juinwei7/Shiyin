namespace Shiyin.IO;

/// <summary>
/// 拾音自己資料夾裡的檔案（錄音、參考文件）。File.Copy 會連唯讀屬性一起複製：從唯讀的來源（光碟、設成唯讀的檔）匯入之後，
/// File.Delete 丟的是 UnauthorizedAccessException 不是 IOException（2026-12-22 審查：永久刪除刪不掉檔案、啟動時清垃圾桶中斷了後面的事）
/// </summary>
public static class LocalFiles
{
    /// <summary>拿掉唯讀屬性；拿不掉就算了</summary>
    public static void ClearReadOnly(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// 讀檔，讀的時候別人照樣可以改名、刪除（同 Mac 開著的檔案；File.OpenRead 不行）：上傳錄音要好幾分鐘，不能擋住編輯會議（R107.13）。
    /// 改名、刪除之後讀到的還是原本那一份
    /// </summary>
    public static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    /// <summary>刪檔（唯讀的也刪）；檔案不在算成功，刪不掉（被別的程式開著）回傳 false，不丟例外</summary>
    public static bool TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return true;
            ClearReadOnly(path);
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>刪檔；正被開著（播放器剛要放掉、防毒正在掃）時每 0.2 秒再試，最多 2 秒，還是刪不掉回傳 false</summary>
    public static async Task<bool> TryDeleteWithRetry(string path)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (TryDelete(path)) return true;
            await Task.Delay(200);
        }
        return TryDelete(path);
    }

    /// <summary>
    /// 刪暫存的資料夾；刪不掉（防毒正在掃、權限）回傳 false，不丟例外：多半寫在 finally 裡，
    /// 丟出來會把已經轉好的結果蓋成失敗。留下來的下次啟動會清（2026-12-22 code review）
    /// </summary>
    public static bool TryDeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>搬回原來的地方（出錯時還原用）；搬不動回傳 false，不丟例外，不擋住後面的還原</summary>
    public static bool TryMove(string from, string to)
    {
        try { File.Move(from, to); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
