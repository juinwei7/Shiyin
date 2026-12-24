using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>沒有容器的 mp3、aac 逐格數出來的總長和位置（R172、design-windows §8）。音框是照規格組的（開頭對、內容是 0）</summary>
public class FrameIndexTests
{
    // MPEG-1 Layer III、44.1 kHz：位元率 kbps → 開頭寫的編號
    static readonly int[] Kbps = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];

    static byte[] Mp3(int kbps, int rate = 0, string? mark = null)
    {
        var hz = new[] { 44100, 48000, 32000 }[rate];
        var frame = new byte[144 * kbps * 1000 / hz];
        (frame[0], frame[1], frame[2]) = (0xFF, 0xFB, (byte)(Array.IndexOf(Kbps, kbps) << 4 | rate << 2));
        if (mark is not null) System.Text.Encoding.ASCII.GetBytes(mark).CopyTo(frame, 36);
        return frame;
    }

    static byte[] Adts(int length)
    {
        var frame = new byte[length];
        (frame[0], frame[1], frame[2], frame[3], frame[4], frame[5]) = (0xFF, 0xF1, 4 << 2, (byte)(length >> 11), (byte)(length >> 3), (byte)(length << 5));
        return frame;
    }

    static FrameIndex? Read(params IEnumerable<byte[]> parts) => FrameIndex.Read(new MemoryStream([.. parts.SelectMany(p => p)]));

    /// <summary>開頭安靜（位元率低）、後面大聲：照開頭的流量估會差好幾倍</summary>
    [Fact]
    public void CountsEveryFrame()
    {
        var frames = Enumerable.Range(0, 400).Select(i => Mp3(i < 100 ? 32 : i % 2 == 0 ? 320 : 128)).ToList();
        var index = Read(frames)!;
        Assert.Equal((400, false), (index.Frames, index.IsAac));
        Assert.Equal(400 * 1152 / 44100.0, index.Seconds, 6);
        long Offset(int frame) => frames.Take(frame).Sum(f => (long)f.Length);
        foreach (var frame in new[] { 0, 99, 100, 101, 399 })
        {
            var (offset, start) = index.Before(frame * index.FrameSeconds, 0);
            Assert.Equal(Offset(frame), offset);
            Assert.Equal(frame * index.FrameSeconds, start, 9);
        }
        Assert.Equal(Offset(190), index.Before(200.5 * index.FrameSeconds, 10).Offset);
        Assert.Equal((0, 0), index.Before(0.05, 10));
        Assert.Equal(Offset(399), index.Before(9999, 0).Offset);
    }

    [Fact]
    public void Aac()
    {
        var index = Read(Enumerable.Range(0, 300).Select(i => Adts(100 + i)))!;
        Assert.Equal((300, true), (index.Frames, index.IsAac));
        Assert.Equal(300 * 1024 / 44100.0, index.Seconds, 6);
        Assert.Equal(Enumerable.Range(0, 7).Sum(i => 100L + i), index.Before(7 * index.FrameSeconds, 0).Offset);
    }

    /// <summary>前後的標籤、封面不是聲音；寫著索引的第一格、檔尾不完整的那格也不算</summary>
    [Fact]
    public void SkipsWhatIsNotSound()
    {
        // 標籤裡的封面剛好有像音框開頭的位元
        byte[] cover = [.. Enumerable.Repeat<byte[]>([0xFF, 0xFB, 0x90, 0x00, 1, 2, 3], 3000).SelectMany(b => b)];
        byte[] tag = [.. "ID3"u8, 4, 0, 0, (byte)(cover.Length >> 21), (byte)(cover.Length >> 14 & 0x7F), (byte)(cover.Length >> 7 & 0x7F), (byte)(cover.Length & 0x7F), .. cover];
        var sound = Enumerable.Repeat(Mp3(128), 50).ToList();
        foreach (var mark in new[] { "Xing", "Info", "VBRI" })
        {
            var index = Read([tag, Mp3(64, mark: mark), .. sound, Mp3(128)[..200], [.. "TAG"u8, .. new byte[125]]])!;
            Assert.Equal(50, index.Frames);
            Assert.Equal(tag.Length + Mp3(64).Length, index.Before(0, 0).Offset);
        }
        // 兩個檔接起來：中間又有一個標籤、很大的封面
        var joined = Read([.. sound, tag, new byte[300_000], .. sound])!;
        Assert.Equal(100, joined.Frames);
        Assert.Equal(sound.Sum(f => (long)f.Length) + tag.Length + 300_000, joined.Before(50 * joined.FrameSeconds, 0).Offset);
    }

    /// <summary>算不準的不要猜：照系統的讀法，不能把後面當成沒有</summary>
    [Fact]
    public void GivesUpWhenItCanNotTell()
    {
        var sound = Enumerable.Repeat(Mp3(128), 50).ToList();
        Assert.Null(Read([.. sound, .. Enumerable.Repeat(Mp3(128, rate: 2), 50)]));   // 後半換了取樣率
        Assert.Null(Read([.. sound, .. Enumerable.Repeat(Adts(200), 50)]));
        Assert.Null(Read([]));
        Assert.Null(Read([new byte[5000]]));
        Assert.Null(Read([.. "RIFF"u8, .. new byte[5000]]));
        var random = new byte[2_000_000];
        new Random(7).NextBytes(random);
        Assert.Null(Read([random]));
    }

    /// <summary>同一個檔案連著開不用重數；內容變了就重數</summary>
    [Fact]
    public void RemembersTheLastFiles()
    {
        var folder = Directory.CreateTempSubdirectory("shiyin-seekmap").FullName;
        try
        {
            string Write(string name, int frames)
            {
                var path = Path.Combine(folder, name);
                File.WriteAllBytes(path, [.. Enumerable.Range(0, frames).SelectMany(_ => Mp3(128))]);
                return path;
            }
            var path = Write("a.mp3", 50);
            var first = SeekMap.Read(path)!;
            Assert.Same(first, SeekMap.Read(path));
            Write("a.mp3", 80);
            Assert.Equal(80 * 1152 / 44100.0, SeekMap.Read(path)!.Seconds, 6);
            // 記得的個數有限，開過很多別的之後重數，結果一樣
            var again = SeekMap.Read(path)!;
            for (var i = 0; i < 6; i++) SeekMap.Read(Write($"{i}.mp3", 10));
            Assert.NotSame(again, SeekMap.Read(path));
            Assert.Equal(again.Seconds, SeekMap.Read(path)!.Seconds);
        }
        finally { Directory.Delete(folder, true); }
    }
}
