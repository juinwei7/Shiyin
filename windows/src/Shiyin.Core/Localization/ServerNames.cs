namespace Shiyin.Localization;

/// <summary>
/// 介面上的「企業伺服器」字樣照登入的是哪一種寫（R136.9、M§109.1，同 Mac 的 EnterpriseServer.named）：公司的字一字不改，雲端另一句。
/// 整理工具的名稱、整理工具準備好了沒這些地方拿不到 EnterpriseServer：App 啟動時接上 IsCloud（讀存著的帳號）；
/// 沒接上（測試、shiyin-mcp）當成公司。拿得到 EnterpriseServer 的地方用它自己的 Named
/// </summary>
public static class ServerNames
{
    public static Func<bool>? IsCloud { get; set; }

    public static bool Cloud => IsCloud?.Invoke() == true;

    public static string Named(string company, string cloud) => Cloud ? cloud : company;

    /// <summary>拾音雲端的問題給使用者看的中性說法（R164、M§109.8）：沒有網路時照實說，其他一律忙碌中；企業伺服器不用這句</summary>
    public static string CloudBusy => NetworkStatus.IsOffline ? L.T("目前沒有網路，請連上網路後再試") : L.T("拾音雲端忙碌中，請稍後再試");

    /// <summary>拾音雲端沒有附訊息的錯誤（R164、M§109.8）：太大的照實說（再試也一樣），其他忙碌中</summary>
    public static string CloudFallback(int status) => status == 413 ? L.T("內容太大，拾音雲端沒辦法處理") : CloudBusy;
}
