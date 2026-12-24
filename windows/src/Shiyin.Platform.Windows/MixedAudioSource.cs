using System.Buffers.Binary;
using System.Runtime.InteropServices.WindowsRuntime;
using NAudio.Wave;
using Shiyin.Services;
using Shiyin.Services.Capture;
using Windows.Media.Core;
using Windows.Media.MediaProperties;

namespace Shiyin.Platform;

/// <summary>
/// 自己讀原檔、解碼好再交給 MediaPlayer：每次送 0.1 秒 16-bit PCM（原檔的取樣率），跳播時從要求的位置接著讀。兩種錄音用這個——
/// 「麥克風＋電腦聲音」的混成單聲道（R73.1、design-windows §11.16）；mp3、aac、flac 保留原本的聲道（MediaPlayer 自己跳會跳錯，R172、§8）
/// </summary>
public sealed class MixedAudioSource : IDisposable
{
    readonly object gate = new();
    readonly WaveStream reader;
    readonly ISampleProvider samples;
    readonly int rate;
    TimeSpan position;
    /// <summary>放掉了。晚到的事件不能再讀：NAudio 會自己重新開檔，之後沒有人關</summary>
    bool closed;

    public MediaStreamSource Source { get; }

    /// <summary>不用自己讀的（MediaPlayer 直接播檔案就對）回傳 null</summary>
    public static MixedAudioSource? Open(string path, bool mixChannels) =>
        mixChannels ? new(OpenReader(path), mix: true) : IndexedReader.Open(path) is { } indexed ? new(indexed, mix: false) : null;

    MixedAudioSource(WaveStream reader, bool mix)
    {
        this.reader = reader;
        samples = new MediaFoundationCompressor.StandardFormat(reader).ToSampleProvider();
        if (mix) samples = new ChannelMix.ToMono(samples);
        rate = reader.WaveFormat.SampleRate;
        var channels = samples.WaveFormat.Channels;
        Source = new MediaStreamSource(new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm((uint)rate, (uint)channels, 16)))
        {
            CanSeek = true,
            Duration = reader.TotalTime,
        };
        Source.Starting += (_, e) =>
        {
            lock (gate)
            {
                if (closed) return;
                if (e.Request.StartPosition is TimeSpan start && start <= reader.TotalTime)
                {
                    reader.CurrentTime = start;
                    position = start;
                }
                e.Request.SetActualStartPosition(position);
            }
        };
        Source.SampleRequested += (_, e) =>
        {
            lock (gate)
            {
                if (closed) return;
                var part = new float[rate / 10 * channels];
                var n = samples.Read(part);
                if (n <= 0) return;   // 播完：不給樣本就是結束
                var bytes = new byte[n * 2];
                for (var i = 0; i < n; i++)
                    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)Math.Clamp(part[i] * 32767f, -32768f, 32767f));
                var sample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), position);
                sample.Duration = TimeSpan.FromSeconds(n / channels / (double)rate);
                position += sample.Duration;
                e.Request.Sample = sample;
            }
        };
    }

    /// <summary>wav 直接讀（同解碼），其他用 Media Foundation 讀成浮點</summary>
    public static WaveStream OpenReader(string path) => Importer.Extension(path) == "wav" ? new WaveFileReader(path) : MediaFoundationDecoder.OpenReader(path);

    public void Dispose()
    {
        lock (gate)
        {
            closed = true;
            reader.Dispose();
        }
    }
}
