namespace Shiyin.Services;

/// <summary>
/// 壓縮的錄音真的多長、哪一秒在檔案的哪裡（R172、M§6.1、design-windows §8）。Media Foundation 沒看到索引時照開頭或平均的流量估，總長、跳轉都會差很多。
/// 只看每一格的開頭，不解碼
/// </summary>
public abstract class SeekMap
{
    public abstract double Seconds { get; }

    /// <summary>從 seconds 開始聽要從檔案的哪裡解碼。Start 是那裡的時間，不會比 seconds 晚</summary>
    public abstract (long Offset, double Start) Before(double seconds);

    /// <summary>從中間開始讀時前面要接上的開頭（flac）</summary>
    public virtual byte[] Head => [];

    /// <summary>從串流讀沒有檔名，系統要靠這個知道是哪一種</summary>
    public abstract string ContentType { get; }

    /// <summary>最近幾個檔案的：點會議、打開編輯、試聽會連著開同一個，長的 mp3 每次都從頭數會慢</summary>
    static readonly List<(string Path, long Size, DateTime Modified, SeekMap? Map)> recent = [];

    /// <summary>mp3、aac、flac 以外的（容器自己有索引）、讀不出每一格的回傳 null，照系統的讀法</summary>
    public static SeekMap? Read(string path)
    {
        var extension = Importer.Extension(path);
        if (extension is not ("mp3" or "aac" or "flac")) return null;
        var file = new FileInfo(path);
        var (size, modified) = (file.Length, file.LastWriteTimeUtc);
        lock (recent)
        {
            var known = recent.FindIndex(x => x.Path == path && x.Size == size && x.Modified == modified);
            if (known >= 0) return recent[known].Map;
        }
        SeekMap? map = extension == "flac" ? FlacMap.Read(path) : FrameIndex.Read(path);
        lock (recent)
        {
            recent.RemoveAll(x => x.Path == path);
            recent.Insert(0, (path, size, modified, map));
            if (recent.Count > 4) recent.RemoveAt(4);
        }
        return map;
    }
}

/// <summary>沒有容器的 mp3、ADTS 的 aac：每一格的開頭寫著這格多大，從頭走一遍</summary>
public sealed class FrameIndex : SeekMap
{
    /// <summary>往前多解碼幾格：mp3 的一格可能用到前面幾格留下來的資料</summary>
    const int Preroll = 10;
    readonly long[] offsets;

    FrameIndex(long[] offsets, double frameSeconds, bool isAac) => (this.offsets, FrameSeconds, IsAac) = (offsets, frameSeconds, isAac);

    /// <summary>一格幾秒（44.1 kHz 的 mp3 約 0.026）</summary>
    public double FrameSeconds { get; }
    public bool IsAac { get; }
    public int Frames => offsets.Length;
    public override double Seconds => offsets.Length * FrameSeconds;
    public override string ContentType => IsAac ? "audio/aac" : "audio/mpeg";

    public override (long Offset, double Start) Before(double seconds) => Before(seconds, Preroll);

    public (long Offset, double Start) Before(double seconds, int preroll)
    {
        var frame = (int)Math.Clamp(Math.Floor(seconds / FrameSeconds + 1e-9) - preroll, 0, offsets.Length - 1);
        return (offsets[frame], frame * FrameSeconds);
    }

    /// <summary>讀不出連續的音框（不是這兩種、檔案壞了、中途換取樣率）回傳 null</summary>
    public static new FrameIndex? Read(string path)
    {
        using var file = FileWindow.Open(path);
        return Read(file);
    }

    public static FrameIndex? Read(Stream file)
    {
        var window = new FileWindow(file);
        var at = window.SkipTags();
        var offsets = new List<long>();
        Header? kind = null;
        while (true)
        {
            var header = Header.Parse(window.Peek(at, Header.Size));
            if (header is { } h && (kind is null ? Follows(window, at, h) : h.SameKind(kind.Value)))
            {
                // 第一格可能是 Xing、Info、VBRI 的索引，裡面沒有聲音
                if (kind is not null || !IsIndexFrame(window.Peek(at, Math.Min(h.Length, 200)), h)) offsets.Add(at);
                kind ??= h;
                at += h.Length;
                continue;
            }
            // 對不上：檔尾的標籤、中間夾了別的東西。往後找下一格
            if (Resync(window, at + 1, kind is null ? 1 << 20 : long.MaxValue) is not var (next, found)) break;
            // 後面換了取樣率（兩個檔接起來的）：這種索引算不出時間，不能把後面當成沒有
            if (kind is { } wanted && !found.SameKind(wanted)) return null;
            at = next;
        }
        // 檔案結尾那一格不完整就不算
        if (offsets.Count > 0 && kind is { } k && Header.Parse(window.Peek(offsets[^1], Header.Size)) is { } last && offsets[^1] + last.Length > file.Length) offsets.RemoveAt(offsets.Count - 1);
        return offsets.Count < 2 || kind is not { } one ? null : new FrameIndex([.. offsets], one.Seconds, one.IsAac);
    }

    /// <summary>接下來兩格也對得上才算開頭：聲音的資料裡也會剛好出現像開頭的位元</summary>
    static bool Follows(FileWindow window, long at, Header header)
    {
        for (var i = 0; i < 2; i++)
        {
            at += header.Length;
            var next = Header.Parse(window.Peek(at, Header.Size));
            if (next is null) return i > 0 && at >= window.Length;
            if (!next.Value.SameKind(header)) return false;
            header = next.Value;
        }
        return true;
    }

    /// <summary>從 at 往後找下一格（連著三格都對得上的），最多找 limit 個位元組</summary>
    static (long At, Header Header)? Resync(FileWindow window, long at, long limit)
    {
        var end = limit > window.Length - at ? window.Length : at + limit;
        while (at < end)
        {
            var part = window.Peek(at, 4096);
            var skip = part.IndexOf((byte)0xFF);
            if (skip < 0) { at += part.Length; continue; }
            at += skip;
            if (Header.Parse(window.Peek(at, Header.Size)) is { } h && Follows(window, at, h)) return (at, h);
            at++;
        }
        return null;
    }

    static bool IsIndexFrame(ReadOnlySpan<byte> frame, Header header) =>
        !header.IsAac && (frame.IndexOf("Xing"u8) is > 0 and < 60 || frame.IndexOf("Info"u8) is > 0 and < 60 || frame.IndexOf("VBRI"u8) == 36);

    /// <summary>一格的開頭。Seconds：這格幾秒（HE-AAC 寫的是一半的取樣率、一半的取樣數，秒數一樣）</summary>
    readonly record struct Header(int Length, int Rate, int Samples, int Version, int Layer, bool IsAac)
    {
        public const int Size = 7;
        static readonly int[] Rates1 = [44100, 48000, 32000];
        static readonly int[] AacRates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
        // 位元率（kbps）：MPEG-1 的 Layer I、II、III，MPEG-2／2.5 的 Layer I、Layer II 和 III
        static readonly int[][] Bitrates =
        [
            [32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448],
            [32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384],
            [32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320],
            [32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256],
            [8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160],
        ];

        public double Seconds => Samples / (double)Rate;
        public bool SameKind(Header other) => IsAac == other.IsAac && Rate == other.Rate && Version == other.Version && Layer == other.Layer;

        public static Header? Parse(ReadOnlySpan<byte> b)
        {
            if (b.Length < 4 || b[0] != 0xFF || (b[1] & 0xE0) != 0xE0) return null;
            var layerBits = b[1] >> 1 & 3;
            if (layerBits == 0)
            {
                // ADTS：同步的 12 個位元都是 1、layer 是 0
                if (b.Length < 7 || (b[1] & 0xF0) != 0xF0 || (b[2] >> 2 & 0xF) is var index && index >= AacRates.Length) return null;
                var length = (b[3] & 3) << 11 | b[4] << 3 | b[5] >> 5;
                return length < 7 ? null : new Header(length, AacRates[b[2] >> 2 & 0xF], 1024 * ((b[6] & 3) + 1), b[1] >> 3 & 1, 0, true);
            }
            var version = b[1] >> 3 & 3;   // 3：MPEG-1、2：MPEG-2、0：MPEG-2.5
            var (bitrate, rateIndex) = (b[2] >> 4, b[2] >> 2 & 3);
            if (version == 1 || bitrate is 0 or 15 || rateIndex == 3) return null;
            var layer = 4 - layerBits;
            var mpeg1 = version == 3;
            var rate = Rates1[rateIndex] / (mpeg1 ? 1 : version == 2 ? 2 : 4);
            var kbps = Bitrates[mpeg1 ? layer - 1 : layer == 1 ? 3 : 4][bitrate - 1];
            var samples = layer == 1 ? 384 : layer == 3 && !mpeg1 ? 576 : 1152;
            var padding = b[2] >> 1 & 1;
            var size = layer == 1 ? (12 * kbps * 1000 / rate + padding) * 4 : samples / 8 * kbps * 1000 / rate + padding;
            return new Header(size, rate, samples, version, layer, false);
        }
    }
}

/// <summary>檔案一小段一小段讀進來看，不把整個檔案放進記憶體</summary>
sealed class FileWindow(Stream file, int size = 256 << 10)
{
    readonly byte[] buffer = new byte[size];
    long start = -1;
    int count;
    public long Length { get; } = file.Length;

    public static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);

    /// <summary>從 at 起最多 length 個位元組（到檔尾會比較少）</summary>
    public ReadOnlySpan<byte> Peek(long at, int length)
    {
        if (at < 0 || at >= Length) return [];
        length = (int)Math.Min(length, Length - at);
        if (start < 0 || at < start || at + length > start + count)
        {
            file.Position = start = at;
            count = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
        var from = (int)(at - start);
        return from >= count ? [] : buffer.AsSpan(from, Math.Min(length, count - from));
    }

    /// <summary>檔案開頭的 ID3v2（可能不只一個）之後</summary>
    public long SkipTags()
    {
        var at = 0L;
        while (Peek(at, 10) is { Length: 10 } head && head[0] == 'I' && head[1] == 'D' && head[2] == '3')
            at += 10 + ((head[6] & 0x7F) << 21 | (head[7] & 0x7F) << 14 | (head[8] & 0x7F) << 7 | (head[9] & 0x7F)) + ((head[5] & 0x10) != 0 ? 10 : 0);
        return at;
    }
}
