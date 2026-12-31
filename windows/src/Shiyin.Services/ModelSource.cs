namespace Shiyin.Services;

/// <summary>
/// 模型的下載來源（R157、M§132.1、design-windows §11.79，純函式，規則同 Mac 的 ModelSource）：
/// 設定 modelDownloadSource 是 huggingface（沒有值、不認得的值都算）或 hf-mirror。
/// 鏡像只換 Hugging Face 的網址，路徑（repo、固定的 commit、檔名）不變；不管從哪裡下載，都要過內建的 SHA-256
/// </summary>
public static class ModelSource
{
    public const string HuggingFace = "huggingface";
    public const string Mirror = "hf-mirror";

    const string OfficialPrefix = "https://huggingface.co/";
    const string MirrorPrefix = "https://hf-mirror.com/";

    /// <summary>設定的值：只認 hf-mirror，其他（沒有值、打錯的）都是 huggingface</summary>
    public static string Parse(string? value) => value == Mirror ? Mirror : HuggingFace;

    /// <summary>
    /// 實際要求的網址：來源是鏡像、網址開頭完全是 https://huggingface.co/ 時換成 https://hf-mirror.com/，後面的路徑不變；
    /// 其他網址（GitHub 的 Silero VAD、顯示卡加速、llama.cpp）照舊
    /// </summary>
    public static string Url(string official, string source) =>
        Parse(source) == Mirror && official.StartsWith(OfficialPrefix, StringComparison.Ordinal)
            ? MirrorPrefix + official[OfficialPrefix.Length..]
            : official;

    /// <summary>這個網址會不會因為來源不同而換（Hugging Face 的檔案）</summary>
    public static bool Mirrored(string official) => Url(official, Mirror) != official;

    /// <summary>
    /// 連不到下載的主機（R157.4）：找不到主機、連不上、加密連線失敗，或逾時（不是使用者取消的 TaskCanceledException：
    /// HttpClient 的逾時帶 TimeoutException；使用者取消的帶著已經取消的 token）。伺服器回錯誤、檔案驗證失敗、寫檔失敗都不算
    /// </summary>
    public static bool IsConnectivityError(Exception error) => error switch
    {
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError } => true,
        OperationCanceledException canceled => canceled.InnerException is TimeoutException || !canceled.CancellationToken.IsCancellationRequested,
        _ => false,
    };

    /// <summary>設定裡要不要有「下載來源」可以選（R181.10）：平常都從官方下載，選了鏡像、或這次打開之後連不到官方才有</summary>
    public static bool ShowsPicker(string source, bool connectivityFailed) => Parse(source) == Mirror || connectivityFailed;

    /// <summary>
    /// 要不要提示改用鏡像（R157.4）：來源是 Hugging Face、最近一次下載失敗是連不上，而且是簡體介面或系統地區是中國大陸（region 是兩個字母的地區代碼）
    /// </summary>
    public static bool SuggestsMirror(string source, bool connectivityFailed, bool simplified, string? region) =>
        Parse(source) == HuggingFace && connectivityFailed && (simplified || string.Equals(region, "CN", StringComparison.OrdinalIgnoreCase));
}
