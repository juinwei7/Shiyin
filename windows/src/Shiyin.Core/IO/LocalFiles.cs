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
}
