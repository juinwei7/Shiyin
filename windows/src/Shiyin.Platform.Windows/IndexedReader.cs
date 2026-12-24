using NAudio.Wave;
using Shiyin.Services;

namespace Shiyin.Platform;

/// <summary>
/// mp3、aac、flac 的讀取（R172、M§6.1、design-windows §8）：總長照每一格算出來的（SeekMap），跳到某個時間時從那一格的位置重新開始解碼。
/// Media Foundation 自己的總長和跳轉是照流量估的。從頭依序讀（轉錄）照舊是 Media Foundation 讀原檔
/// </summary>
sealed class IndexedReader : WaveStream
{
    static readonly MediaFoundationReader.MediaFoundationReaderSettings Settings = new() { RequestFloatOutput = true };

    readonly string path;
    readonly SeekMap map;
    MediaFoundationReader reader;
    Tail? tail;
    long position;
    /// <summary>跳到最後面了：沒有東西可以讀</summary>
    bool atEnd;

    IndexedReader(string path, SeekMap map)
    {
        (this.path, this.map) = (path, map);
        WaveFormat = DecodedFormat()!;
        reader = FromStart(0);
        WaveFormat ??= reader.WaveFormat;
    }

    /// <summary>從頭開、解碼到第 sample 個取樣。aac 先試從串流開，格式才跟 DecodedFormat 的相同</summary>
    MediaFoundationReader FromStart(long sample)
    {
        if (map.ContentType == "audio/aac" && WaveFormat is not null && OpenAt(map.Before(0).Offset, sample) is { } streamed) return streamed;
        var opened = new MediaFoundationReader(path, Settings);
        if (sample > 0) Skip(opened, sample * WaveFormat!.BlockAlign);
        return opened;
    }

    /// <summary>
    /// aac 真的取樣率、聲道：從頭也用串流開、解出一點聲音才知道。低取樣率的一開始會報成兩倍的取樣率、兩聲道；
    /// 從檔案開時 NAudio 照每一格寫的要聲音，HE-AAC 只寫一半，跟跳轉之後的對不起來。其他的回傳 null，照檔案的
    /// </summary>
    WaveFormat? DecodedFormat()
    {
        if (map.ContentType != "audio/aac" || OpenAt(map.Before(0).Offset, 0) is not { } first) return null;
        try { return first.Read(new byte[first.WaveFormat.BlockAlign]) > 0 ? first.WaveFormat : null; }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log.Error($"audio: first frame {e.GetType().Name} 0x{e.HResult:X8}");
            return null;
        }
        finally
        {
            first.Dispose();
            tail?.Dispose();
            tail = null;
        }
    }

    /// <summary>其他種類、讀不出每一格的回傳 null，照原本的讀法</summary>
    public static IndexedReader? Open(string path) => SeekMap.Read(path) is { } map ? new IndexedReader(path, map) : null;

    public override WaveFormat WaveFormat { get; }
    public override long Length => (long)Math.Round(map.Seconds * WaveFormat.SampleRate) * WaveFormat.BlockAlign;

    public override long Position
    {
        get => position;
        set
        {
            value = Math.Clamp(value - value % WaveFormat.BlockAlign, 0, Length);
            if (value == position) return;
            atEnd = value == Length;
            if (!atEnd) MoveTo(value / WaveFormat.BlockAlign);
            position = value;
        }
    }

    void MoveTo(long sample)
    {
        var (offset, start) = map.Before(sample / (double)WaveFormat.SampleRate);
        CloseReader();
        reader = OpenAt(offset, sample - (long)Math.Round(start * WaveFormat.SampleRate)) ?? FromStart(sample);
    }

    /// <summary>
    /// 從檔案中間的那一格開始讀，再往後 skip 個取樣。系統不認、解出來的格式跟整個檔的不同、解不出聲音時回傳 null：改成從頭解碼過去（慢，但是對的）
    /// </summary>
    MediaFoundationReader? OpenAt(long offset, long skip)
    {
        tail = new Tail(path, offset, map.Head);
        StreamMediaFoundationReader? opened = null;
        try
        {
            opened = new StreamMediaFoundationReader(tail, Settings, map.ContentType, "audio." + Importer.Extension(path));
            // 解出聲音之後報的格式才是真的，所以解碼過去再比
            if (skip == 0 || Skip(opened, skip * WaveFormat.BlockAlign) && opened.WaveFormat.Equals(WaveFormat)) return opened;
            Log.Error($"audio: tail {opened.WaveFormat}, expected {WaveFormat}");
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            Log.Error($"audio: tail {e.GetType().Name} 0x{e.HResult:X8}");
        }
        opened?.Dispose();
        tail.Dispose();
        tail = null;
        return null;
    }

    void CloseReader()
    {
        reader.Dispose();
        tail?.Dispose();
        tail = null;
    }

    /// <summary>解碼過去、丟掉。一點聲音都解不出來回傳 false；解到一半就沒有了是到檔案的結尾了</summary>
    static bool Skip(MediaFoundationReader reader, long bytes)
    {
        var scratch = new byte[reader.WaveFormat.AverageBytesPerSecond];
        var heard = bytes <= 0;
        while (bytes > 0 && reader.Read(scratch, 0, (int)Math.Min(bytes, scratch.Length)) is > 0 and var n) (bytes, heard) = (bytes - n, true);
        return heard;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var n = atEnd ? 0 : reader.Read(buffer);
        position += n;
        return n;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) CloseReader();
        base.Dispose(disposing);
    }

    /// <summary>檔案從某個位置之後的部分（前面接上 head），當成一個從 0 開始的檔案給 Media Foundation 讀</summary>
    sealed class Tail(string path, long from, byte[] head) : Stream
    {
        readonly FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => head.Length + file.Length - from;
        public override long Position { get; set; }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int n;
            if (Position < head.Length)
            {
                n = Math.Min(buffer.Length, head.Length - (int)Position);
                head.AsSpan((int)Position, n).CopyTo(buffer);
            }
            else
            {
                file.Position = from + Position - head.Length;
                n = file.Read(buffer);
            }
            Position += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) =>
            Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => Length + offset };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) file.Dispose();
            base.Dispose(disposing);
        }
    }
}
