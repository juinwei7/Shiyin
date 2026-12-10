using System.Diagnostics;
using Shiyin.Services.Capture;

namespace Shiyin.Services;

/// <summary>
/// 下載速度（R159、M§134.1、design-windows §11.81）：記每次進度回報的時間和已經收到的位元組，用「現在往前 3 秒」算平均；
/// 卡住沒有新資料時會降到 0，剛開始不到 1 秒不給。沒有自己的鎖，ModelStore 在 gate 裡用
/// </summary>
public sealed class DownloadRate
{
    public const double Window = 3;
    public const double Minimum = 1;

    readonly List<(double Time, long Bytes)> samples = [];

    public void Record(long bytes, double time)
    {
        // 比上一筆少：重新下載了，從頭算
        if (samples.Count > 0 && bytes < samples[^1].Bytes) samples.Clear();
        samples.Add((time, bytes));
        // 只留起點（3 秒前以前的最後一筆）和之後的
        while (samples.Count > 1 && samples[1].Time <= time - Window) samples.RemoveAt(0);
    }

    /// <summary>每秒幾個位元組；第一筆到現在不到 1 秒是 null</summary>
    public double? BytesPerSecond(double now)
    {
        if (samples.Count == 0 || now - samples[0].Time < Minimum) return null;
        var start = samples.LastOrDefault(s => s.Time <= now - Window, samples[0]);
        var span = now - start.Time;
        return span > 0 ? Math.Max(0, samples[^1].Bytes - start.Bytes) / span : null;
    }

    /// <summary>「3.4 MB/s」（0 是「0 bytes/s」）</summary>
    public static string Text(double bytesPerSecond) =>
        Recorder.ByteCount((long)Math.Round(bytesPerSecond, MidpointRounding.AwayFromZero)) + "/s";

    /// <summary>單調的時鐘（秒）：改系統時間不影響</summary>
    public static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
}
