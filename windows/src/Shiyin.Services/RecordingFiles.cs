using System.Globalization;
using Shiyin.Data;

namespace Shiyin.Services;

/// <summary>
/// audio\ 裡每一場的錄音檔。一場會議的錄音是 &lt;會議 id&gt;.&lt;副檔名&gt;，編輯前的收在 audio\edits\ 同樣的名字；
/// 編輯、還原換錄音檔時（R107.13、design-windows §11.40）另外有 &lt;會議 id&gt;.&lt;副檔名&gt;.&lt;記號&gt;.&lt;種類&gt;，換好就沒有了
/// </summary>
public static class RecordingFiles
{
    /// <summary>移開的：這次要換掉的錄音</summary>
    public const string Aside = "editing";
    /// <summary>編輯好的，還沒換上去</summary>
    public const string Edited = "edited";
    /// <summary>編輯好的，分成兩場時後面那一場的（檔名是原本那場的 id，改資料庫之前還不知道新的那場是幾號）</summary>
    public const string SplitOff = "split";

    /// <summary>沒編輯過的記號</summary>
    public const string Never = "0";

    /// <summary>換到一半的檔案。Before 是這次之前、上一次編輯的記號：資料庫現在的跟它不一樣，就是這次已經記進資料庫了。6.4.1 移開的沒有記號（null）</summary>
    public sealed record Swap(string Path, long Id, string Extension, string? Before, string Kind)
    {
        /// <summary>換好之後的檔名（移開的是原本的檔名）</summary>
        public string Name => $"{Id}.{Extension}";
    }

    /// <summary>上一次編輯的記號：時間的數字（檔名不能有冒號），每次編輯都不一樣（AppDatabase.ApplyEdit）；沒編輯過、還原了是 0</summary>
    public static string Stamp(MeetingEditRecord? record) => record is null ? Never : string.Concat(record.EditedAt.Where(char.IsAsciiDigit));

    public static string SwapName(long id, string extension, string before, string kind) => $"{id}.{extension}.{before}.{kind}";

    /// <summary>換到一半的檔案；其他的檔是 null</summary>
    public static Swap? ParseSwap(string path)
    {
        var parts = Path.GetFileName(path).Split('.');
        if (parts.Length < 3 || IdOf(parts[0]) is not long id) return null;
        return (parts.Length, parts[^1]) switch
        {
            (3, Aside) => new Swap(path, id, parts[1], null, Aside),
            (4, Aside or Edited or SplitOff) => new Swap(path, id, parts[1], parts[2], parts[3]),
            _ => null,
        };
    }

    /// <summary>每一場的錄音檔：現在的、編輯前的、壓縮前的、換到一半的、正要移到雲端的。認不出是哪一場的不算</summary>
    public static ILookup<long, string> ByMeeting(ShiyinPaths paths) =>
        new[] { paths.Audio, paths.EditsAudio }.Where(Directory.Exists).SelectMany(Directory.EnumerateFiles)
            .Select(file => (Id: MeetingId(file), File: file)).Where(f => f.Id is not null).ToLookup(f => f.Id!.Value, f => f.File);

    static long? MeetingId(string file)
    {
        var parts = Path.GetFileName(file).Split('.');
        return parts.Length == 2 || (parts.Length == 3 && parts[2] == "offloading") || ParseSwap(file) is not null ? IdOf(parts[0]) : null;
    }

    /// <summary>檔名開頭的會議 id；不是拾音自己取的名字（「備份」「05」）是 null</summary>
    static long? IdOf(string text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id.ToString(CultureInfo.InvariantCulture) == text ? id : null;
}
