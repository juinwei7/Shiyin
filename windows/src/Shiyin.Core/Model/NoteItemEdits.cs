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
    /// 原來的位置對得上就是它，不然找同一段裡最近的；沒有了是 null
    /// </summary>
    public static NoteItemRef? Locate(this MeetingNotes n, NoteItemRef r, string text)
    {
        if (n.TextAt(r) == text) return r;
        var all = r.Section switch
        {
            NoteSection.Summary => Flat(n.Summary.Count, NoteItemRef.Summary),
            NoteSection.Decisions => Flat(n.Decisions.Count, NoteItemRef.Decisions),
            NoteSection.ActionItems => Flat(n.ActionItems.Count, NoteItemRef.ActionItems),
            NoteSection.OpenQuestions => Flat(n.OpenQuestions.Count, NoteItemRef.OpenQuestions),
            NoteSection.TopicPoint => n.Topics.SelectMany((t, i) => Flat(t.Points.Count, p => NoteItemRef.TopicPoint(i, p))),
            NoteSection.Custom => n.Custom.SelectMany((c, i) => Flat(c.Items.Count, p => NoteItemRef.Custom(i, p))),
            _ => n.People.SelectMany((c, i) => Flat(c.Points.Count, p => NoteItemRef.Person(i, p))),
        };
        return all.Where(x => n.TextAt(x) == text).OrderBy(x => Math.Abs(x.Index - r.Index)).ThenBy(x => Math.Abs(x.Sub - r.Sub))
            .Select(x => (NoteItemRef?)x).FirstOrDefault();
    }

    /// <summary>
    /// 正在就地改的那一條，紀錄從 old 變成這一份之後在哪、原文變成什麼（M§74，同 Mac 的 follow）；不在了是 null。
    /// 改說話者的名字、「一起改…」會把每一條的字換掉、條數和時間點都不變：原文找不到、但整份的條數和時間點都一樣時，同一個位置就是它
    /// </summary>
    public static (NoteItemRef Item, string Text)? Follow(this MeetingNotes n, NoteItemRef r, string text, MeetingNotes old)
    {
        if (n.Locate(r, text) is { } at) return (at, text);
        // 沒有時間點的（從文字匯入的會議）分不出是不是同一條
        return n.TextAt(r) is { } now && n.TimeAt(r) is { Length: > 0 } && Layout(n) == Layout(old) ? (r, now) : null;
    }

    static string? TimeAt(this MeetingNotes n, NoteItemRef r) => r.Section switch
    {
        NoteSection.Summary => At(n.Summary, r.Index)?.Time,
        NoteSection.Decisions => At(n.Decisions, r.Index)?.Time,
        NoteSection.ActionItems => At(n.ActionItems, r.Index)?.Time,
        NoteSection.OpenQuestions => At(n.OpenQuestions, r.Index)?.Time,
        NoteSection.TopicPoint => At(At(n.Topics, r.Index)?.Points, r.Sub)?.Time,
        NoteSection.Custom => At(At(n.Custom, r.Index)?.Items, r.Sub)?.Time,
        _ => At(At(n.People, r.Index)?.Points, r.Sub)?.Time,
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
