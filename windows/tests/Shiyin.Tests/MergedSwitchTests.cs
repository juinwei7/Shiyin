using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>好幾個設定合成一個開關（R181.4、M§150.3）。例子同 Mac 的 MergedSwitchTests</summary>
public sealed class MergedSwitchTests
{
    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false)]
    public void OnWhenAnyIsOn(bool on, params bool[] values) => Assert.Equal(on, MergedSwitch.IsOn(values));

    /// <summary>只列「只關掉一部分」的；全開、全關時開關自己就說得清楚</summary>
    [Fact]
    public void ListsOnlyThePartsTurnedOff()
    {
        Assert.Equal([2], MergedSwitch.Off([true, true, false, true, true]));
        Assert.Equal([0, 2], MergedSwitch.Off([false, true, false]));
        Assert.Empty(MergedSwitch.Off([true, true]));
        Assert.Empty(MergedSwitch.Off([false, false]));
        Assert.Empty(MergedSwitch.Off([false]));
    }
}
