using System.Buffers.Binary;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>flac 的總長、哪一秒在哪裡（R172、design-windows §8）。音框是照規格組的：開頭對、內容是假的</summary>
public class FlacMapTests
{
    const int Rate = 44100, Block = 4096;

    static byte Crc(IEnumerable<byte> data)
    {
        var crc = 0;
        foreach (var value in data)
        {
            crc ^= value;
            for (var i = 0; i < 8; i++) crc = (crc & 0x80) != 0 ? (crc << 1 ^ 7) & 0xFF : crc << 1 & 0xFF;
        }
        return (byte)crc;
    }

    /// <summary>編號的寫法同 UTF-8（到 21 個位元，夠測試用）</summary>
    static byte[] Number(int n) => n switch
    {
        < 0x80 => [(byte)n],
        < 0x800 => [(byte)(0xC0 | n >> 6), (byte)(0x80 | n & 0x3F)],
        < 0x10000 => [(byte)(0xE0 | n >> 12), (byte)(0x80 | n >> 6 & 0x3F), (byte)(0x80 | n & 0x3F)],
        _ => [(byte)(0xF0 | n >> 18), (byte)(0x80 | n >> 12 & 0x3F), (byte)(0x80 | n >> 6 & 0x3F), (byte)(0x80 | n & 0x3F)],
    };

    /// <summary>一格：number 是第幾格（variable 時是第幾個取樣），samples 個取樣</summary>
    static byte[] Frame(int number, int size, int samples = Block, bool variable = false, byte fill = 0)
    {
        byte[] head = [0xFF, (byte)(variable ? 0xF9 : 0xF8), 0x79, 0x18, .. Number(number), (byte)(samples - 1 >> 8), (byte)(samples - 1)];
        var frame = new byte[size];
        Array.Fill(frame, fill);
        head.CopyTo(frame, 0);
        frame[head.Length] = Crc(head);
        return frame;
    }

    static byte[] Head(long total, int block = Block, params byte[][] more)
    {
        var info = new byte[34];
        BinaryPrimitives.WriteUInt16BigEndian(info, (ushort)block);
        BinaryPrimitives.WriteUInt16BigEndian(info.AsSpan(2), (ushort)block);
        BinaryPrimitives.WriteUInt64BigEndian(info.AsSpan(10), (ulong)Rate << 44 | 15UL << 36 | (ulong)total);
        return [.. "fLaC"u8, (byte)(more.Length == 0 ? 0x80 : 0), 0, 0, 34, .. info,
                .. more.SelectMany((data, i) => (byte[])[(byte)(i == more.Length - 1 ? 0x84 : 4), 0, (byte)(data.Length >> 8), (byte)data.Length, .. data])];
    }

    static FlacMap? Read(TempHome home, params IEnumerable<byte[]> parts)
    {
        var path = Path.Combine(home.Path, "a.flac");
        File.WriteAllBytes(path, [.. parts.SelectMany(p => p)]);
        return FlacMap.Read(path);
    }

    /// <summary>前面安靜（一格 200 個位元組）、後面大聲：照平均的流量估會差很多。從中間切出來的接上開頭就是一個完整的檔案</summary>
    [Fact]
    public void FindsTheFrame()
    {
        using var home = new TempHome();
        var frames = Enumerable.Range(0, 3000).Select(i => Frame(i, i < 1500 ? 200 : 900)).ToList();
        var cover = new byte[5000];
        var map = Read(home, frames.Prepend(Head(3000L * Block, more: cover)))!;
        Assert.Equal(3000.0 * Block / Rate, map.Seconds, 6);
        var start = 42 + 4 + cover.Length;
        foreach (var frame in new[] { 0, 1, 127, 128, 1499, 1500, 2047, 2048, 2999 })
        {
            var (offset, at) = map.Before((frame * (long)Block + 100) / (double)Rate);
            Assert.Equal((start + frames.Take(frame).Sum(f => (long)f.Length), frame * (double)Block / Rate), (offset, at));
        }
        Assert.Equal(2999.0 * Block / Rate, map.Before(9999).Start);
        // 封面不帶：STREAMINFO 標成最後一塊
        Assert.Equal((42, 0x80), (map.Head.Length, map.Head[4]));
        Assert.Equal("audio/flac", map.ContentType);
    }

    /// <summary>邊錄邊存的 flac 沒寫總長：看最後一格（通常比較短）</summary>
    [Fact]
    public void TotalFromTheLastFrame()
    {
        using var home = new TempHome();
        var map = Read(home, Enumerable.Range(0, 700).Select(i => Frame(i, 300)).Append(Frame(700, 60, samples: 1000)).Prepend(Head(0)))!;
        Assert.Equal((700.0 * Block + 1000) / Rate, map.Seconds, 6);
        Assert.Equal(700.0 * Block / Rate, map.Before(map.Seconds).Start, 9);
    }

    /// <summary>每格不一樣長的，開頭寫的是第幾個取樣</summary>
    [Fact]
    public void VariableBlocks()
    {
        using var home = new TempHome();
        var (parts, at) = (new List<byte[]>(), 0);
        foreach (var samples in Enumerable.Range(0, 600).Select(i => i % 3 == 0 ? 1152 : 4096)) { parts.Add(Frame(at, 250, samples, variable: true)); at += samples; }
        var map = Read(home, parts.Prepend(Head(at)))!;
        Assert.Equal((42 + 250 * 301L, (100 * 1152 + 200 * 4096 + 1152) / (double)Rate), map.Before((100 * 1152 + 200 * 4096 + 1152 + 5) / (double)Rate));
    }

    /// <summary>聲音的資料裡剛好有一段跟音框的開頭一模一樣（連檢查碼都對）：下一格接不上，不當成開頭</summary>
    [Fact]
    public void LookalikesInsideAFrame()
    {
        using var home = new TempHome();
        var frames = Enumerable.Range(0, 2000).Select(i =>
        {
            var frame = Frame(i, 500, fill: 0xFF);
            if (i >= 100) Frame(1, 20).CopyTo(frame, 200);
            return frame;
        }).ToList();
        var map = Read(home, frames.Prepend(Head(2000L * Block)))!;
        foreach (var frame in new[] { 3, 999, 1500, 1998 }) Assert.Equal(42 + 500L * frame, map.Before((frame * (long)Block + 1) / (double)Rate).Offset);
    }

    /// <summary>不是 flac、只有開頭、空的：照系統的讀法</summary>
    [Fact]
    public void NotFlac()
    {
        using var home = new TempHome();
        Assert.Null(Read(home));
        Assert.Null(Read(home, "OggS"u8.ToArray(), new byte[200]));
        Assert.Null(Read(home, Head(0)));
        Assert.Null(Read(home, Head(1000), new byte[4000]));
        Assert.Null(SeekMap.Read(Path.Combine(home.Path, "a.m4a")));
    }
}
