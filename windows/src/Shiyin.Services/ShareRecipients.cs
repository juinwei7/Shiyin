using Shiyin.Localization;

namespace Shiyin.Services;

/// <summary>
/// 分享、共用資料夾的收件人輸入框（R160.22、M§140）：打好、還沒變成一顆的字怎麼收進名單，什麼時候不能送出
/// </summary>
public static class ShareRecipients
{
    static readonly char[] Separators = [',', '，', ';', '；', '\n', ' '];   // l10n-skip

    static string[] Parts(string draft) => draft.Split(Separators, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>像信箱的（有 @）收進名單（小寫、不重複），其他的留在輸入框：回傳留下來的字（同 Mac 的 ColleagueEmailsField.take）</summary>
    public static string Take(string draft, List<string> emails)
    {
        var parts = Parts(draft);
        foreach (var email in parts.Where(p => p.Contains('@')).Select(p => p.ToLowerInvariant()))
            if (!emails.Contains(email)) emails.Add(email);
        return string.Join(" ", parts.Where(p => !p.Contains('@')));
    }

    /// <summary>還沒變成一顆的字裡有不像信箱的（只打了名字）：不能當成沒看到就送出去。沒有是 null</summary>
    public static string? Unfinished(string draft) => Parts(draft).All(p => p.Contains('@')) ? null : draft.Trim();

    public static string UnfinishedReason(string name) => L.F("「%@」不是信箱：從名單選，或打完整的信箱", name);

    /// <summary>「分享」不能按的原因（R160.7）；可以按是 null。canLink：公司的伺服器沒開放連結時沒有「同時建立連結」可以勾</summary>
    public static string? Blocked(string draft, int recipients, bool withLink, bool passwordMissing, bool canLink) =>
        Unfinished(draft) is { } name ? UnfinishedReason(name)
        : recipients == 0 && draft.Trim().Length == 0 && !withLink ? canLink ? L.T("先填同事的信箱，或勾選「同時建立連結」") : L.T("先填同事的信箱")
        : passwordMissing ? L.T("連結的密碼要 4 個字以上")
        : null;
}
