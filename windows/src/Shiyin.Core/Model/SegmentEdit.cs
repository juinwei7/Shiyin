namespace Shiyin.Model;

/// <summary>逐字稿正在改的那一句（R105.4、M§79，同 Mac 的 SegmentEditBuffer）：框裡的字，和那一句現在的字</summary>
public sealed class SegmentEdit
{
    /// <summary>那一句現在的字，在別的地方被改了也跟著換（Follow）</summary>
    string saved = "";

    public string Text { get; set; } = "";
    /// <summary>改到一半還沒存</summary>
    public bool Changed => Text != saved;
    public bool IsEmpty => string.IsNullOrWhiteSpace(Text);

    /// <summary>按「儲存」要寫的字；沒有改（只多了頭尾的空白也是）是 null</summary>
    public string? TextToSave => Changed && Text.Trim() is { Length: > 0 } trimmed && trimmed != saved ? trimmed : null;

    public void Start(string text, string? draft = null) => (saved, Text) = (text, draft ?? text);

    /// <summary>那一句在別的地方被改了（用詞修正、接受校正建議）：還沒打字的框跟著換成新的字，不然接著打、存回去的是舊的；打過字的留著</summary>
    public void Follow(string latest)
    {
        if (!Changed) Text = latest;
        saved = latest;
    }
}
