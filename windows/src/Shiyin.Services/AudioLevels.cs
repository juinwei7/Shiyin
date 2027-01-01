using Shiyin.Services.Capture;

namespace Shiyin.Services;

/// <summary>錄音的一小段每 10 毫秒的音量（從那個字開始播，R183、M§152.2）：先轉成 16 kHz 再算，同 Mac 的 AudioDecoder.levels</summary>
public static class AudioLevels
{
    const int Hop = StreamResampler.OutputRate / 100;

    /// <summary>channel：雙聲道的錄音只看這一邊（0 麥克風、1 電腦聲音），不然對方在說話的時候也算進來；null 是每個聲道的平均</summary>
    public static float[] Read(IPcmReader reader, double start, double seconds, int? channel)
    {
        const int block = 8192;
        reader.Seek(start);
        var (channels, only) = (reader.Channels, channel is int c && c >= 0 && c < reader.Channels ? channel : null);
        var left = (long)Math.Round(seconds * reader.SampleRate);
        var resampler = new StreamResampler(reader.SampleRate);
        var interleaved = new float[block * channels];
        var mono = new float[block];
        var samples = new List<float>();
        int frames;
        while (left > 0 && (frames = reader.Read(interleaved, (int)Math.Min(block, left))) > 0)
        {
            left -= frames;
            for (var f = 0; f < frames; f++)
            {
                if (only is int one)
                {
                    mono[f] = interleaved[f * channels + one];
                    continue;
                }
                var sum = 0f;
                for (var k = 0; k < channels; k++) sum += interleaved[f * channels + k];
                mono[f] = sum / channels;
            }
            samples.AddRange(resampler.Process(mono.AsSpan(0, frames)));
        }
        var levels = new float[samples.Count / Hop];
        for (var i = 0; i < levels.Length; i++)
        {
            var square = 0f;
            for (var k = i * Hop; k < (i + 1) * Hop; k++) square += samples[k] * samples[k];
            levels[i] = 10 * MathF.Log10(square / Hop + 1e-18f);
        }
        return levels;
    }
}
