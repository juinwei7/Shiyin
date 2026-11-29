namespace Shiyin.Model;

/// <summary>
/// 麥克風暫停的時段放在逐字稿的哪裡（R116.7、M§90.2）：同 Mac 的 MicPausePlacement，放在第一個開始時間不早於暫停開始的段落前面，
/// 都沒有就放最後。Before 的鍵是段落在清單裡的位置
/// </summary>
public static class MicPausePlacement
{
    public static (Dictionary<int, List<MicPause>> Before, List<MicPause> Trailing) Place(IEnumerable<MicPause> pauses, IReadOnlyList<double> starts)
    {
        var before = new Dictionary<int, List<MicPause>>();
        var trailing = new List<MicPause>();
        foreach (var pause in pauses)
        {
            var index = -1;
            for (var i = 0; i < starts.Count; i++)
                if (starts[i] >= pause.Start) { index = i; break; }
            if (index < 0) trailing.Add(pause);
            else if (before.TryGetValue(index, out var list)) list.Add(pause);
            else before[index] = [pause];
        }
        return (before, trailing);
    }
}
