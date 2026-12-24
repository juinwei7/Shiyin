using System.Buffers.Binary;

namespace Shiyin.Services;

/// <summary>
/// flac：每一格的開頭寫著自己是第幾格（或從第幾個取樣開始），對半找過去就到，不用整個檔案讀一遍。
/// 沒有跳轉表的，Media Foundation 照平均的流量估，會差十幾秒
/// </summary>
public sealed class FlacMap : SeekMap
{
    /// <summary>開頭的 fLaC、STREAMINFO（標成最後一塊）：接在中間的音框前面就是一個完整的檔案</summary>
    const int HeadSize = 8 + 34;
    readonly string path;
    readonly byte[] head;
    readonly long first;
    readonly int rate, blockSize, maxFrame;
    readonly long samples;

    FlacMap(string path, FileWindow window, long at)
    {
        this.path = path;
        head = window.Peek(at, HeadSize).ToArray();
        head[4] |= 0x80;
        var info = head.AsSpan(8);
        blockSize = BinaryPrimitives.ReadUInt16BigEndian(info[2..]);
        var packed = BinaryPrimitives.ReadUInt64BigEndian(info[10..]);
        rate = (int)(packed >> 44);
        // 沒寫最大的一格多大時，用沒壓縮的大小（再多一點）
        var raw = blockSize * (int)((packed >> 41 & 7) + 1) * (int)((packed >> 36 & 31) + 1) / 8;
        maxFrame = (info[7] << 16 | info[8] << 8 | info[9]) is > 0 and var written ? written : raw + raw / 8 + 64;
        samples = (long)(packed & 0xF_FFFF_FFFF);
        // 後面的封面、標籤、跳轉表略過，接著就是第一格
        at += 4;
        while (window.Peek(at, 4) is { Length: 4 } block)
        {
            var last = (block[0] & 0x80) != 0;
            at += 4 + (block[1] << 16 | block[2] << 8 | block[3]);
            if (last) break;
        }
        first = at;
        // 邊錄邊存的沒寫總長：看最後一格
        if (samples == 0 && rate > 0 && Find(window, long.MaxValue) is { } end) samples = end.Sample + end.Samples;
    }

    public override double Seconds => samples / (double)rate;
    public override byte[] Head => head;
    public override string ContentType => "audio/flac";

    public override (long Offset, double Start) Before(double seconds)
    {
        using var file = FileWindow.Open(path);
        var frame = Find(new FileWindow(file, 64 << 10), (long)Math.Floor(seconds * rate + 1e-6));
        return frame is { } f ? (f.At, f.Sample / (double)rate) : (first, 0);
    }

    public static new FlacMap? Read(string path)
    {
        using var file = FileWindow.Open(path);
        var window = new FileWindow(file, 64 << 10);
        var at = window.SkipTags();
        // 第一塊一定是 STREAMINFO
        if (window.Peek(at, HeadSize) is not { Length: HeadSize } head || !head.StartsWith("fLaC"u8) || (head[4] & 0x7F) != 0) return null;
        var map = new FlacMap(path, window, at);
        return map.rate > 0 && map.blockSize > 0 && map.samples > 0 && map.At(window, map.first) is { Sample: 0 } ? map : null;
    }

    /// <summary>聽得到第 sample 個取樣的那一格：對半找，最後一小段一格一格走</summary>
    Frame? Find(FileWindow window, long sample)
    {
        if (At(window, first) is not { } low) return null;
        var high = window.Length;
        while (high - low.At > 128 << 10)
        {
            var middle = low.At + (high - low.At) / 2;
            if (Next(window, middle, high) is { } f && f.Sample <= sample) low = f;
            else high = middle;
        }
        while (Next(window, low.At + 1, window.Length) is { } f && f.Sample <= sample) low = f;
        return low;
    }

    /// <summary>從 at 往後第一個真的音框（下一格接得上的）。聲音的資料裡也會剛好出現像開頭的位元</summary>
    Frame? Next(FileWindow window, long at, long end)
    {
        while (Scan(window, at, end) is { } f)
        {
            // 下一格最遠在一格的最大長度之後；到檔尾了就是最後一格
            var limit = Math.Min(window.Length, f.At + maxFrame + Frame.MaxHeader);
            for (var next = Scan(window, f.At + 1, limit); next is { } n; next = Scan(window, n.At + 1, limit))
                if (n.Sample == f.Sample + f.Samples) return f;
            if (limit == window.Length && (samples == 0 || f.Sample + f.Samples == samples)) return f;
            at = f.At + 1;
        }
        return null;
    }

    Frame? Scan(FileWindow window, long at, long end)
    {
        while (at < end)
        {
            var part = window.Peek(at, (int)Math.Min(4096, end - at));
            var skip = part.IndexOf((byte)0xFF);
            if (skip < 0) { at += part.Length; continue; }
            at += skip;
            if (At(window, at) is { } f) return f;
            at++;
        }
        return null;
    }

    Frame? At(FileWindow window, long at) => Frame.Parse(window.Peek(at, Frame.MaxHeader), at, blockSize);

    /// <summary>一格：在檔案的哪裡、從第幾個取樣開始、有幾個取樣</summary>
    readonly record struct Frame(long At, long Sample, int Samples)
    {
        public const int MaxHeader = 16;

        public static Frame? Parse(ReadOnlySpan<byte> b, long at, int blockSize)
        {
            if (b.Length < 6 || b[0] != 0xFF || (b[1] & 0xFE) != 0xF8) return null;
            var (sizeCode, rateCode) = (b[2] >> 4, b[2] & 0xF);
            if (sizeCode == 0 || rateCode == 15 || b[3] >> 4 > 10 || (b[3] & 1) != 0) return null;
            // 編號的寫法同 UTF-8，最多 7 個位元組
            var more = b[4] switch { < 0x80 => 0, < 0xC0 => -1, < 0xE0 => 1, < 0xF0 => 2, < 0xF8 => 3, < 0xFC => 4, < 0xFE => 5, 0xFE => 6, _ => -1 };
            var end = 5 + more;
            if (more < 0 || b.Length < end + 5) return null;
            long number = more == 0 ? b[4] : b[4] & 0x3F >> more;
            foreach (var next in b[5..end])
            {
                if ((next & 0xC0) != 0x80) return null;
                number = number << 6 | (uint)(next & 0x3F);
            }
            var samples = sizeCode switch
            {
                1 => 192,
                <= 5 => 576 << sizeCode - 2,
                6 => b[end++] + 1,
                7 => (b[end++] << 8 | b[end++]) + 1,
                _ => 256 << sizeCode - 8,
            };
            end += rateCode switch { 12 => 1, 13 or 14 => 2, _ => 0 };
            if (Crc(b[..end]) != b[end]) return null;
            // 每格一樣長的寫第幾格，不一樣長的寫第幾個取樣
            return new(at, (b[1] & 1) == 0 ? number * blockSize : number, samples);
        }

        static byte Crc(ReadOnlySpan<byte> data)
        {
            var crc = 0;
            foreach (var value in data)
            {
                crc ^= value;
                for (var i = 0; i < 8; i++) crc = (crc << 1 ^ ((crc & 0x80) != 0 ? 7 : 0)) & 0xFF;
            }
            return (byte)crc;
        }
    }
}
