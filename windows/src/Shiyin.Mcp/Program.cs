using System.Reflection;
using System.Text;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Services.Mcp;

// shiyin-mcp.exe（design-windows §11.12）：AI 工具（Claude Code、Codex、Claude Desktop…）用 stdio 叫起來，讀這台電腦上的會議；
// 使用者在設定允許時也可以修改、刪除（移到垃圾桶），寫完通知開著的拾音（design-windows §11.80）。
// 不碰錄音、工作佇列；--set 鍵=值 只對這次執行有效（同 DEBUG 版的啟動參數）
var paths = ShiyinPaths.FromEnvironment();
Log.Configure(paths.Logs);
var overrides = AppSettings.ParseOverrides(args);
// 介面語言同 Shiyin.exe：修改的工具存進資料庫的文字（版本紀錄的原因）照這個語言；簡體照繁體存，顯示時才轉
try { InterfaceLanguages.Use(AppSettings.Load(paths.Settings, overrides).String(AppSettings.InterfaceLanguageKey), typeof(McpStrings).Assembly, simplifiedTable: false); }
catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
// 中文會議用簡體時，在紀錄裡找說話者的名字照簡體的寫法（M§21.6）、預設名稱也是簡體（同 AppHost）；app 隨時會換設定，用到時才讀
MeetingLanguages.SimplifiedChineseContent = () => InterfaceLanguages.SimplifiedContent(AppSettings.Load(paths.Settings, overrides));
var utf8 = new UTF8Encoding(false);
using var input = new StreamReader(Console.OpenStandardInput(), utf8);
using var output = new StreamWriter(Console.OpenStandardOutput(), utf8);
var version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";
McpServer.Run(input, output, paths, version, overrides);

/// <summary>shiyin-mcp 的組件（嵌著翻譯表；測試用它確認有嵌進來）</summary>
public static class McpStrings
{
    public static System.Reflection.Assembly Assembly => typeof(McpStrings).Assembly;
}
