namespace Shiyin.Model;

/// <summary>
/// 就地改、刪一條紀錄（R100、M§74，同 Mac 的 MeetingNotes.text(at:)、setText(_:at:)、remove(at:)）：待辦是事項（負責人、期限照舊用「編輯」）；
/// 位置不在了時 TextAt 是 null、WithText／Removing 原樣回傳。都回傳新的一份，原本的不動
/// </summary>
public static class NoteItemEdits
{
    public static string? TextAt(this MeetingNotes n, NoteItemRef r) => r.Section switch
    {
        NoteSection.Summary => At(n.Summary, r.Index)?.Text,
        NoteSection.Decisions => At(n.Decisions, r.Index)?.Text,
        NoteSection.ActionItems => At(n.ActionItems, r.Index)?.Task,
        NoteSection.OpenQuestions => At(n.OpenQuestions, r.Index)?.Text,
        NoteSection.TopicPoint => At(At(n.Topics, r.Index)?.Points, r.Sub)?.Text,
        NoteSection.Custom => At(At(n.Custom, r.Index)?.Items, r.Sub)?.Text,
        _ => At(At(n.People, r.Index)?.Points, r.Sub)?.Text,
    };

    /// <summary>
    /// 原文是 text 的那一條現在在哪（同 Mac 的 MeetingNotes.locate）：前面刪了一條、復原上一版、重新整理之後位置會變，只認第幾條會動到別條。
    /// 原來的位置對得上就是它，不然找同一段裡最近的；沒有了是 null。
    /// 給了那時的紀錄（old）時分得出文字一樣的好幾條（兩個人都要「準備簡報」）：負責人、時間點也一樣的才是它，跟別人那一條一樣的不是
    /// </summary>
    public static NoteItemRef? Locate(this MeetingNotes n, NoteItemRef r, string text, MeetingNotes? old = null)
    {
        var same = n.Siblings(r).Where(x => n.TextAt(x) == text).ToList();
        if (old is not null)
        {
            var mine = old.DetailsAt(r);
            var others = old.Siblings(r).Where(x => x != r && old.TextAt(x) == text).Select(old.DetailsAt).ToList();
            var exact = same.Where(x => n.DetailsAt(x) == mine).ToList();
            // 負責人改了名字的：剩下對不上別條的
            same = exact.Count > 0 ? exact : [.. same.Where(x => !others.Contains(n.DetailsAt(x)))];
        }
        if (same.Contains(r)) return r;
        return same.OrderBy(x => Math.Abs(x.Index - r.Index)).ThenBy(x => Math.Abs(x.Sub - r.Sub)).Select(x => (NoteItemRef?)x).FirstOrDefault();
    }

    /// <summary>
    /// 正在就地改的那一條，紀錄從 old 變成這一份之後在哪、原文變成什麼（M§74，同 Mac 的 follow）；不在了是 null。
    /// 改說話者的名字、「一起改…」會把每一條的字換掉、條數和時間點都不變：原文找不到、但整份的條數和時間點都一樣時，同一個位置就是它
    /// </summary>
    public static (NoteItemRef Item, string Text)? Follow(this MeetingNotes n, NoteItemRef r, string text, MeetingNotes old)
    {
        if (n.Locate(r, text, old) is { } at) return (at, text);
        // 沒有時間點的（從文字匯入的會議）分不出是不是同一條
        return n.TextAt(r) is { } now && n.DetailsAt(r).Time.Length > 0 && Layout(n) == Layout(old) ? (r, now) : null;
    }

    /// <summary>
    /// 待確認的題目：old 的第幾題現在是第幾題，不在了的沒有（M§31.2，同 Mac 的 reviewItemsMoved）。前一題整理好拿掉、後面的往前移時照題目找；
    /// 改說話者的名字、「一起改…」把題目的字也換了，條數和時間點都沒變時照位置（同 Follow）
    /// </summary>
    public static Dictionary<int, int> ReviewItemsMoved(this MeetingNotes n, MeetingNotes old)
    {
        var (now, before) = (n.ReviewItems, old.ReviewItems);
        var moved = new Dictionary<int, int>();
        void Match(Func<MeetingNotes.ReviewItem, MeetingNotes.ReviewItem, bool> same)
        {
            foreach (var stays in new[] { true, false })   // 先看原來的位置，再找別的位置
                for (var i = 0; i < before.Count; i++)
                {
                    if (moved.ContainsKey(i)) continue;
                    var at = Enumerable.Range(0, now.Count).FirstOrDefault(x => (!stays || x == i) && same(now[x], before[i]) && !moved.ContainsValue(x), -1);
                    if (at >= 0) moved[i] = at;
                }
        }
        // 字和時間點都一樣的先認：同一句問兩次時（「是誰？」）分得出是哪一題；再認只有字一樣的
        Match((a, b) => a.Question == b.Question && a.Time == b.Time);
        Match((a, b) => a.Question == b.Question);
        // 字換了的照位置。沒有時間點的（從文字匯入的會議）分不出是不是同一題
        if (!now.Select(r => (r.Time, r.YesNo)).SequenceEqual(before.Select(r => (r.Time, r.YesNo))) || Layout(n) != Layout(old)) return moved;
        for (var i = 0; i < before.Count; i++)
            if (before[i].Time.Length > 0 && !moved.ContainsKey(i) && !moved.ContainsValue(i)) moved[i] = i;
        return moved;
    }

    /// <summary>跟 r 同一種段落的每一條</summary>
    static IEnumerable<NoteItemRef> Siblings(this MeetingNotes n, NoteItemRef r) => r.Section switch
    {
        NoteSection.Summary => Flat(n.Summary.Count, NoteItemRef.Summary),
        NoteSection.Decisions => Flat(n.Decisions.Count, NoteItemRef.Decisions),
        NoteSection.ActionItems => Flat(n.ActionItems.Count, NoteItemRef.ActionItems),
        NoteSection.OpenQuestions => Flat(n.OpenQuestions.Count, NoteItemRef.OpenQuestions),
        NoteSection.TopicPoint => n.Topics.SelectMany((t, i) => Flat(t.Points.Count, p => NoteItemRef.TopicPoint(i, p))),
        NoteSection.Custom => n.Custom.SelectMany((c, i) => Flat(c.Items.Count, p => NoteItemRef.Custom(i, p))),
        _ => n.People.SelectMany((c, i) => Flat(c.Points.Count, p => NoteItemRef.Person(i, p))),
    };

    /// <summary>一條紀錄文字以外的：時間點、負責人、期限、在哪一組。文字一樣的有好幾條時分得出是哪一條；位置不在了都是空的</summary>
    static (string Time, string Owner, string Due) DetailsAt(this MeetingNotes n, NoteItemRef r) => r.Section switch
    {
        NoteSection.Summary => (At(n.Summary, r.Index)?.Time ?? "", "", ""),
        NoteSection.Decisions => (At(n.Decisions, r.Index)?.Time ?? "", "", ""),
        NoteSection.ActionItems => At(n.ActionItems, r.Index) is { } a ? (a.Time, a.Owner, a.Due) : ("", "", ""),
        NoteSection.OpenQuestions => (At(n.OpenQuestions, r.Index)?.Time ?? "", "", ""),
        NoteSection.TopicPoint => (At(At(n.Topics, r.Index)?.Points, r.Sub)?.Time ?? "", At(n.Topics, r.Index)?.Title ?? "", ""),
        NoteSection.Custom => (At(At(n.Custom, r.Index)?.Items, r.Sub)?.Time ?? "", At(n.Custom, r.Index)?.Title ?? "", ""),
        _ => (At(At(n.People, r.Index)?.Points, r.Sub)?.Time ?? "", At(n.People, r.Index)?.Name ?? "", ""),
    };

    /// <summary>每一段有幾條、各在什麼時間</summary>
    static string Layout(MeetingNotes n)
    {
        static string Times(IEnumerable<MeetingNotes.Item> items) => string.Join(',', items.Select(i => $"[{i.Time}]"));
        return string.Join('|', Times(n.Summary), Times(n.Decisions), string.Join(',', n.ActionItems.Select(a => $"[{a.Time}]")), Times(n.OpenQuestions),
            string.Join(',', n.Topics.Select(t => $"({Times(t.Points)})")), string.Join(',', n.Custom.Select(c => $"({Times(c.Items)})")),
            string.Join(',', n.People.Select(p => $"({Times(p.Points)})")));
    }

    static IEnumerable<NoteItemRef> Flat(int count, Func<int, NoteItemRef> make) => Enumerable.Range(0, count).Select(make);

    static T? At<T>(List<T>? list, int i) where T : class => list is not null && i >= 0 && i < list.Count ? list[i] : null;

    /// <summary>改一條的文字（時間點不變）</summary>
    public static MeetingNotes WithText(this MeetingNotes n, NoteItemRef r, string text) => n.TextAt(r) is null ? n : r.Section switch
    {
        NoteSection.Summary => n with { Summary = Replace(n.Summary, r.Index, i => i with { Text = text }) },
        NoteSection.Decisions => n with { Decisions = Replace(n.Decisions, r.Index, i => i with { Text = text }) },
        NoteSection.ActionItems => n with { ActionItems = Replace(n.ActionItems, r.Index, a => a with { Task = text }) },
        NoteSection.OpenQuestions => n with { OpenQuestions = Replace(n.OpenQuestions, r.Index, i => i with { Text = text }) },
        NoteSection.TopicPoint => n with { Topics = Replace(n.Topics, r.Index, t => t with { Points = Replace(t.Points, r.Sub, i => i with { Text = text }) }) },
        NoteSection.Custom => n with { Custom = Replace(n.Custom, r.Index, c => c with { Items = Replace(c.Items, r.Sub, i => i with { Text = text }) }) },
        _ => n with { People = Replace(n.People, r.Index, p => p with { Points = Replace(p.Points, r.Sub, i => i with { Text = text }) }) },
    };

    /// <summary>刪掉一條</summary>
    public static MeetingNotes Removing(this MeetingNotes n, NoteItemRef r) => n.TextAt(r) is null ? n : r.Section switch
    {
        NoteSection.Summary => n with { Summary = Remove(n.Summary, r.Index) },
        NoteSection.Decisions => n with { Decisions = Remove(n.Decisions, r.Index) },
        NoteSection.ActionItems => n with { ActionItems = Remove(n.ActionItems, r.Index) },
        NoteSection.OpenQuestions => n with { OpenQuestions = Remove(n.OpenQuestions, r.Index) },
        NoteSection.TopicPoint => n with { Topics = Replace(n.Topics, r.Index, t => t with { Points = Remove(t.Points, r.Sub) }) },
        NoteSection.Custom => n with { Custom = Replace(n.Custom, r.Index, c => c with { Items = Remove(c.Items, r.Sub) }) },
        _ => n with { People = Replace(n.People, r.Index, p => p with { Points = Remove(p.Points, r.Sub) }) },
    };

    static List<T> Replace<T>(List<T> list, int index, Func<T, T> change)
    {
        var copy = new List<T>(list);
        copy[index] = change(copy[index]);
        return copy;
    }

    static List<T> Remove<T>(List<T> list, int index)
    {
        var copy = new List<T>(list);
        copy.RemoveAt(index);
        return copy;
    }
}
