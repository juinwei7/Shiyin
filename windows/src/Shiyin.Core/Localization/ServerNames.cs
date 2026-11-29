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
}
