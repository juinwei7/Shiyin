using System.Globalization;
using System.Reflection;
using Shiyin.Localization;

namespace Shiyin.Services;

/// <summary>
/// 介面語言（design-windows §11.4、§11.15、D57）：選哪一種、載入翻譯表。Shiyin.exe（AppHost）和 shiyin-mcp.exe 共用；
/// 翻譯表是嵌在那個程式裡的 Localizable.xcstrings（Mac 的）和 Windows.xcstrings
/// </summary>
public static class InterfaceLanguages
{
    static readonly string[] Catalogs = ["Localizable.xcstrings", "Windows.xcstrings"];

    /// <summary>設定的 zh、zh-Hans、en，沒設定時跟著 Windows 的顯示語言：
    /// 中國大陸、新加坡的中文（zh-CN、zh-SG、zh-Hans*）是簡體，其他中文是繁體，中文以外都用英文</summary>
    public static string Resolve(string? setting) => setting switch
    {
        "zh" or "zh-Hans" or "en" => setting,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "zh" ? "en"
            : CultureInfo.CurrentUICulture.Name is "zh-CN" or "zh-SG" || CultureInfo.CurrentUICulture.Name.StartsWith("zh-Hans", StringComparison.Ordinal) ? "zh-Hans" : "zh",
    };

    /// <summary>
    /// 「中文的字」是簡體，沒選過時簡體介面才是（同 AppSettings.ChineseScript）。shiyin-mcp.exe 用：它的簡體介面照繁體載入，L.Simplified 是 false
    /// </summary>
    public static bool SimplifiedContent(AppSettings settings) =>
        settings.String(AppSettings.ChineseScriptKey) is { } script ? script == "simplified"
            : Resolve(settings.String(AppSettings.InterfaceLanguageKey)) == "zh-Hans";

    /// <summary>
    /// 照介面語言載入 resources 裡的翻譯表（L.Use／L.UseSimplified）。simplifiedTable 是 false 時簡體介面照繁體：
    /// shiyin-mcp.exe 存進資料庫的文字（版本紀錄的原因）用繁體，顯示時才轉（M§48.2、§133.2）
    /// </summary>
    public static void Use(string? setting, Assembly resources, bool simplifiedTable = true)
    {
        var language = Resolve(setting);
        if (language == "zh" || (language == "zh-Hans" && !simplifiedTable)) { L.Use(null); return; }
        if (language == "zh-Hans")
        {
            // 簡體（M§48.3）：兩份翻譯表的 zh-Hans，同一個鍵以 Windows 的為準；查不到的鍵 L.T 執行時轉
            var hans = new Dictionary<string, string>();
            foreach (var json in Read(resources))
                foreach (var (k, v) in L.ReadXcstringsHans(json)) hans[k] = v;
            L.UseSimplified(hans);
            return;
        }
        var table = new Dictionary<string, string>();
        var plurals = new Dictionary<string, (string, string)>();
        // 先讀 Mac 的，再讀 Windows 才有的（同一個鍵以 Windows 的為準）
        foreach (var json in Read(resources))
        {
            var (t, p) = L.ReadXcstrings(json);
            foreach (var (k, v) in t) table[k] = v;
            foreach (var (k, v) in p) plurals[k] = v;
        }
        L.Use(table, plurals);
    }

    static IEnumerable<string> Read(Assembly resources)
    {
        foreach (var name in Catalogs)
        {
            using var stream = resources.GetManifestResourceStream(name);
            if (stream is null) continue;
            using var reader = new StreamReader(stream);
            yield return reader.ReadToEnd();
        }
    }
}
