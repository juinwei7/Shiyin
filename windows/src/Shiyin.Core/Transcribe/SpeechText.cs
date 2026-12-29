using System.Text.RegularExpressions;

namespace Shiyin.Transcribe;

/// <summary>語音辨識模型（SenseVoice）回的文字</summary>
public static class SpeechText
{
    /// <summary>
    /// 拿掉模型的標籤（&lt;|zh|&gt; 這種）；一個字都沒有時是空字串：咳嗽、敲桌子這類聲音有時整段只回「。」，
    /// 留著的話逐字稿會多一行只有句號（同 Mac 的 ClosingMarks，M§5.3）
    /// </summary>
    public static string Words(string text)
    {
        var plain = Regex.Replace(text, @"<\|[^|]*\|>", "").Trim();
        return plain.Any(char.IsLetterOrDigit) ? plain : "";
    }
}
