using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>狀態分成名稱、百分比兩段（側欄的列放不下時截名稱、百分比留著，M§22.2）：合起來要跟原本的一整句一樣</summary>
public class StatusLabelTests
{
    [Fact]
    public void PartsJoinIntoTheLabel()
    {
        var stage = L.T("企業伺服器轉錄");
        MeetingStatus running = new MeetingStatus.Transcribing(0.456, stage);
        Assert.Equal("45%", running.LabelParts.Percent);
        Assert.Equal($"{running.LabelParts.Name} 45%", running.Label);
        Assert.DoesNotContain("%", running.LabelParts.Name);
        // 還沒有進度、在等伺服器：沒有百分比，整句就是名稱
        Assert.Null(new MeetingStatus.Transcribing(null, stage).LabelParts.Percent);
        MeetingStatus waiting = new MeetingStatus.Transcribing(0.3, L.T("等企業伺服器"));
        Assert.Null(waiting.LabelParts.Percent);
        Assert.Equal(L.T("等企業伺服器"), waiting.Label);
        MeetingStatus[] others =
        [
            new MeetingStatus.Recording(), new MeetingStatus.Queued(), new MeetingStatus.Summarizing(), new MeetingStatus.Failed(JobKind.Transcribe, ""),
            new MeetingStatus.Cancelled(), new MeetingStatus.Review(2), new MeetingStatus.Done(),
        ];
        foreach (var status in others)
        {
            Assert.Null(status.LabelParts.Percent);
            Assert.Equal(status.Label, status.LabelParts.Name);
            Assert.NotEqual("", status.Label);
        }
    }
}
