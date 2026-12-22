using System.Collections.ObjectModel;
using Xunit;

namespace Shiyin.Tests;

/// <summary>畫面上的長清單只換有變的列（design-windows §11.89）</summary>
public class ListSyncTests
{
    sealed class Row(int id, string text) { public readonly int Id = id; public string Text = text; }

    static (ObservableCollection<Row> Rows, List<string> Changes) Make(params (int, string)[] items)
    {
        var rows = new ObservableCollection<Row>(items.Select(i => new Row(i.Item1, i.Item2)));
        var changes = new List<string>();
        rows.CollectionChanged += (_, e) => changes.Add(e.Action.ToString());
        return (rows, changes);
    }

    static bool Apply(ObservableCollection<Row> rows, (int Id, string Text)[] items, int limit = 200) =>
        ListSync.Apply(rows, items, (row, item) => row.Id == item.Id, item => new Row(item.Id, item.Text), (row, item) => row.Text = item.Text, limit);

    static string Dump(IEnumerable<Row> rows) => string.Join(" ", rows.Select(r => $"{r.Id}{r.Text}"));

    [Fact]
    public void ReloadingTheSameRowsKeepsEveryObject()
    {
        var (rows, changes) = Make((1, "a"), (2, "b"), (3, "c"));
        var before = rows.ToList();
        Assert.True(Apply(rows, [(1, "a"), (2, "改過"), (3, "c")]));
        Assert.Empty(changes);   // 清單沒有收到任何通知，捲動位置不會動
        Assert.Equal(before, rows);
        Assert.Equal("1a 2改過 3c", Dump(rows));
    }

    [Theory]
    [InlineData("1 2 3 4", "1 3 4", 1)]        // 刪掉一句
    [InlineData("1 2 3 4", "1 2 9 3 4", 1)]    // 拆成兩句
    [InlineData("1 2 3 4", "1 9 4", 3)]        // 中間兩句合成一句
    [InlineData("1 2", "1 2 3 4", 2)]          // 後面多了
    [InlineData("1 2 3", "", 3)]
    [InlineData("", "1 2", 2)]
    [InlineData("1 1 1", "1 1", 1)]            // 重複的不會多拿
    public void OnlyTheMiddleChanges(string old, string fresh, int notifications)
    {
        static (int, string)[] Parse(string s) => [.. s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => (int.Parse(n), "x"))];
        var (rows, changes) = Make(Parse(old));
        Assert.True(Apply(rows, Parse(fresh)));
        Assert.Equal(Parse(fresh).Select(i => i.Item1), rows.Select(r => r.Id));
        Assert.Equal(notifications, changes.Count);
    }

    [Fact]
    public void LeavesTheRowsAloneWhenTooMuchChanged()
    {
        var (rows, changes) = Make((1, "a"), (2, "b"), (3, "c"));
        Assert.False(Apply(rows, [(7, "x"), (8, "y"), (9, "z")], limit: 5));
        Assert.Empty(changes);
        Assert.Equal("1a 2b 3c", Dump(rows));
    }
}
