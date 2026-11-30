using Microsoft.Web.WebView2.Core;
using Shiyin.Localization;
using Shiyin.IO;
using Shiyin.Services;
using Shiyin.Services.Export;
using Windows.ApplicationModel.DataTransfer;

namespace Shiyin.App;

/// <summary>
/// 匯出的平台部分（design-windows §13）：Word 用 DocxWriter（Services）、PDF 用 WebView2 把同一份 HTML 印成 A4（邊界 56 pt）、錄音用 Media Foundation
/// </summary>
public sealed class ExportPlatform(AppHost host) : IExportPlatform
{
    /// <summary>公司的匯出浮水印（R142.4）：公司沒打開時是 null，檔案跟原本一樣</summary>
    CompanyPolicy.Mark? Mark => CompanyPolicy.Watermark(host.Enterprise.Account, DateTime.Now);

    public Task NotesDocx(ExportBundle b, string path, CancellationToken cancel)
    {
        var mark = Mark;
        return Task.Run(() => DocxWriter.Write(ExportScript.Html(host.Settings, b, NotesExporter.Html(b, ExportFonts.Windows)), path, b.Meeting.MeetingLanguage,
            host.Settings.SimplifiedChinese(b.Meeting.MeetingLanguage), mark?.Text), cancel);
    }

    public Task TranscriptDocx(ExportBundle b, bool times, bool speakers, string path, CancellationToken cancel)
    {
        var mark = Mark;
        return Task.Run(() => DocxWriter.Write(ExportScript.Html(host.Settings, b, TranscriptExporter.Html(b, times, speakers, ExportFonts.Windows)), path,
            b.Meeting.MeetingLanguage, host.Settings.SimplifiedChinese(b.Meeting.MeetingLanguage), mark?.Text), cancel);
    }

    public Task NotesPdf(ExportBundle b, string path, CancellationToken cancel)
    {
        var html = ExportScript.Html(host.Settings, b, NotesExporter.Html(b, ExportFonts.Windows));
        return Pdf.Print(Mark is { } mark ? ExportWatermark.Html(html, mark) : html, path, cancel);
    }

    public async Task MindMapPng(Notes.MindMap.Layout layout, Model.MeetingLanguage language, string path, CancellationToken cancel)
    {
        var png = await MindMapImage.Png(layout, language);
        await File.WriteAllBytesAsync(path, png, cancel);
    }

    /// <summary>HTML 裡只放那張 SVG，紙張跟圖一樣大、沒有邊（SVG 自己留了邊），一頁</summary>
    public Task MindMapPdf(Notes.MindMap.Layout layout, Model.MeetingLanguage language, string path, CancellationToken cancel) =>
        Pdf.Print($"<!doctype html><html><head><meta charset=\"utf-8\"><style>html,body{{margin:0;padding:0}}svg{{display:block}}</style></head><body>{Notes.MindMap.Svg(layout, language)}</body></html>",
            path, cancel, layout.Width / 96, layout.Height / 96, 0);

    public Task Audio(string source, string format, string path, bool mixChannels, IProgress<double>? progress, CancellationToken cancel) =>
        host.Compressor.Export(source, format, path, cancel, mixChannels, progress);
}

/// <summary>
/// HTML 印成 PDF：不放進畫面的 WebView2（用主視窗的 HWND 建 controller、不顯示），PrintToPdfAsync。
/// WebView2 的執行環境 Windows 11 內建；使用者資料放 SHIYIN_HOME\tmp，用完刪掉
/// </summary>
public static class Pdf
{
    public static IntPtr Window { get; set; }

    /// <summary>pageWidth、pageHeight（英吋）、margin（pt）沒給時是 A4、邊界 56 pt</summary>
    public static async Task Print(string html, string path, CancellationToken cancel, double pageWidth = 8.27, double pageHeight = 11.69, double margin = 56)
    {
        // Windows 11 本來就有 WebView2 執行階段，但 N 版、LTSC、被精簡過的系統可能沒有（2026-10-21 在虛擬機看到「系統找不到指定的檔案」）
        string? runtime = null;
        try { runtime = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or FileNotFoundException) { }
        if (string.IsNullOrEmpty(runtime))
            throw new Services.AppController.ExportException(L.T("匯出 PDF 需要 Microsoft Edge WebView2 執行階段，這台電腦沒有安裝。可以到微軟的網站下載安裝（免費），或先匯出成 Word。"));
        var dir = AppHost.Current.Paths.MakeTempDirectory();
        try
        {
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, dir, new CoreWebView2EnvironmentOptions());
            var controller = await environment.CreateCoreWebView2ControllerAsync(CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)Window));
            try
            {
                controller.IsVisible = false;
                var web = controller.CoreWebView2;
                web.Settings.IsScriptEnabled = false;
                var loaded = new TaskCompletionSource<bool>();
                web.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
                web.NavigateToString(html);
                await loaded.Task.WaitAsync(TimeSpan.FromSeconds(30), cancel);
                var settings = environment.CreatePrintSettings();
                settings.PageWidth = pageWidth;
                settings.PageHeight = pageHeight;
                // 56 pt = 0.78 英吋
                settings.MarginTop = settings.MarginBottom = settings.MarginLeft = settings.MarginRight = margin / 72.0;
                settings.ShouldPrintBackgrounds = true;
                settings.ShouldPrintHeaderAndFooter = false;
                if (!await web.PrintToPdfAsync(path, settings)) throw new IOException(Localization.L.T("匯出 PDF 失敗"));
            }
            finally
            {
                controller.Close();
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

/// <summary>複製會議紀錄（R7.3、D54）：純文字、Markdown，或同時放純文字和 HTML（Word、Outlook、Notion 都吃 HTML）</summary>
public static class Copy
{
    public static void Text(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    /// <summary>圖片（心智圖，design-windows §11.10）</summary>
    public static async Task Image(byte[] png)
    {
        var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(png));
        stream.Seek(0);
        var package = new DataPackage();
        package.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));
        Clipboard.SetContent(package);
    }

    public static void Rich(string plain, string html)
    {
        var package = new DataPackage();
        package.SetText(plain);
        package.SetHtmlFormat(HtmlFormatHelper.CreateHtmlFormat(html));
        Clipboard.SetContent(package);
    }
}
