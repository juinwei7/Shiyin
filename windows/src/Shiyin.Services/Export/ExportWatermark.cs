using System.Globalization;
using System.Net;

namespace Shiyin.Services.Export;

/// <summary>
/// PDF 的匯出浮水印（R142.4、M§114.4）：WebView2 印 PDF 之前在 HTML 加上去。頁尾用 CSS 的 @page 邊界盒（印在每一頁的下邊界），
/// 斜字用 position: fixed（Chromium 印的時候每一頁都畫），-30 度、6% 黑，縮到放得進頁面（同 Mac、後台的預覽）
/// </summary>
public static class ExportWatermark
{
    /// <summary>A4 扣掉 56 pt 邊界的版面（pt）</summary>
    const double PageWidth = 595 - 112, PageHeight = 842 - 112;

    public static string Html(string html, CompanyPolicy.Mark mark)
    {
        var css = mark.Text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ");
        var style = $$"""
            <style>
            @page { @bottom-center { content: "{{css}}"; font-size: 8pt; color: #8E8E93; } }
            .shiyin-watermark { position: fixed; top: 50%; left: 50%; transform: translate(-50%, -50%) rotate(-30deg); white-space: nowrap;
              font-size: {{DiagonalSize(mark.Text).ToString("0.#", CultureInfo.InvariantCulture)}}pt; font-weight: 600; color: rgba(0, 0, 0, 0.06); pointer-events: none; z-index: 1000; }
            </style>
            """;
        var layer = mark.Diagonal ? $"<div class=\"shiyin-watermark\" aria-hidden=\"true\">{WebUtility.HtmlEncode(mark.Text)}</div>" : "";
        var head = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        html = head >= 0 ? html.Insert(head, style) : style + html;
        var body = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        var open = body >= 0 ? html.IndexOf('>', body) : -1;
        return open >= 0 ? html.Insert(open + 1, layer) : html + layer;
    }

    /// <summary>斜字的大小：長度不超過 min(版面寬 ÷ cos30°, 版面高 ÷ sin30°) × 0.9，最大 36 pt（中日韓的字算 1 個字寬，其他 0.55）</summary>
    public static double DiagonalSize(string text)
    {
        var room = Math.Min(PageWidth / Math.Cos(Math.PI / 6), PageHeight / Math.Sin(Math.PI / 6)) * 0.9;
        var ems = text.Sum(c => c >= 0x2E80 ? 1.0 : 0.55);
        return ems <= 0 ? 36 : Math.Max(10, Math.Min(36, room / ems));
    }
}
