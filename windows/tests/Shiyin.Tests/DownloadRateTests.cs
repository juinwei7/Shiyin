using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>下載速度（R159、M§134.1）：固定的時間，數字同 Mac 的 DownloadRateTests</summary>
public class DownloadRateTests
{
    [Fact]
    public void AverageOverTheLastThreeSecondsAndStall()
    {
        var rate = new DownloadRate();
        // 續傳：第一次回報就有 1 MB，只當起點
        rate.Record(1_000_000, 10);
        Assert.Null(rate.BytesPerSecond(10.5));
        rate.Record(2_000_000, 11);
        Assert.Equal(1_000_000, rate.BytesPerSecond(11));
        rate.Record(3_000_000, 12);
        rate.Record(4_000_000, 13);
        rate.Record(5_000_000, 14);
        Assert.Equal(1_000_000, rate.BytesPerSecond(14));
        // 卡住：起點往後移，分母變大
        Assert.Equal(2_000_000 / 3.5, rate.BytesPerSecond(15.5)!.Value, 3);
        Assert.Equal(0, rate.BytesPerSecond(17));
        Assert.Equal(0, rate.BytesPerSecond(60));
    }

    [Fact]
    public void RestartClearsTheHistory()
    {
        var rate = new DownloadRate();
        rate.Record(0, 0);
        rate.Record(4_000_000, 2);
        // 位元組變少：重新下載了
        rate.Record(100, 3);
        Assert.Null(rate.BytesPerSecond(3.5));
        rate.Record(500_100, 4);
        Assert.Equal(500_000, rate.BytesPerSecond(4));
    }

    [Fact]
    public void Text()
    {
        Assert.Equal("3.4 MB/s", DownloadRate.Text(3_400_000));
        Assert.Equal("0 bytes/s", DownloadRate.Text(0));
    }
}
