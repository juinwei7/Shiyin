using Shiyin.Model;
using Xunit;

namespace Shiyin.Tests;

/// <summary>逐字稿改一句（R105.4、M§79）：那一句在別的地方被改了時框裡的字、存回去的字。例子同 Mac 的 SegmentEditTests</summary>
public sealed class SegmentEditTests
{
    static SegmentEdit Editing(string text, string? draft = null)
    {
        var edit = new SegmentEdit();
        edit.Start(text, draft);
        return edit;
    }

    [Fact]
    public void UntouchedBoxFollowsTheSentence()
    {
        var edit = Editing("今天講進度");
        Assert.False(edit.Changed);
        Assert.Null(edit.TextToSave);
        // 接受了校正建議：框裡換成新的字，直接按儲存不寫
        edit.Follow("今天講近度");
        Assert.Equal("今天講近度", edit.Text);
        Assert.False(edit.Changed);
        Assert.Null(edit.TextToSave);
        // 接著打
        edit.Text = "今天講近度。再補一句";
        Assert.True(edit.Changed);
        Assert.Equal("今天講近度。再補一句", edit.TextToSave);
    }

    /// <summary>接受之後想改回原本的字：要寫回去，不能因為跟打開編輯時一樣就當成沒改</summary>
    [Fact]
    public void TypingTheOldTextBackIsAChange()
    {
        var edit = Editing("今天講進度");
        edit.Follow("今天講近度");
        edit.Text = "今天講進度";
        Assert.True(edit.Changed);
        Assert.Equal("今天講進度", edit.TextToSave);
    }

    /// <summary>打過字才被改到：留著打的字；刪回原本的樣子也是要存的</summary>
    [Fact]
    public void TypedTextIsKept()
    {
        var edit = Editing("今天講進度");
        edit.Text = "今天講進度x";
        edit.Follow("今天講近度");
        Assert.Equal("今天講進度x", edit.Text);
        Assert.Equal("今天講進度x", edit.TextToSave);
        edit.Text = "今天講進度";
        Assert.True(edit.Changed);
        Assert.Equal("今天講進度", edit.TextToSave);
        // 打的跟現在的字一樣了：沒有東西要存，之後又被改到就跟著換
        edit.Text = "今天講近度";
        Assert.False(edit.Changed);
        edit.Follow("今天講進度");
        Assert.Equal("今天講進度", edit.Text);
    }

    /// <summary>上次沒存的草稿：跟那一句現在的字比</summary>
    [Fact]
    public void Draft()
    {
        var edit = Editing("今天講進度", draft: "今天講進度和預算");
        Assert.True(edit.Changed);
        edit.Follow("今天講近度");
        Assert.Equal("今天講進度和預算", edit.TextToSave);
        Assert.False(Editing("今天講進度", draft: "今天講進度").Changed);
    }

    /// <summary>頭尾的空白不寫；全部刪掉不能存</summary>
    [Fact]
    public void Blanks()
    {
        var edit = Editing("今天講進度");
        edit.Text = " 今天講進度 ";
        Assert.True(edit.Changed);
        Assert.Null(edit.TextToSave);
        edit.Text = " 今天講預算 ";
        Assert.Equal("今天講預算", edit.TextToSave);
        edit.Text = "  ";
        Assert.True(edit.IsEmpty);
        Assert.Null(edit.TextToSave);
    }
}
