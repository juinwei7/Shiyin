using System.Text.Json;
using System.Text.RegularExpressions;
using Shiyin.Text;

namespace Shiyin.Model;

/// <summary>
/// 會議紀錄 v2（M§8.1）：每一條都帶錄音時間點。讀取時相容 v1（字串陣列轉成 time 是空的條目），
/// 解碼規則跟 Mac 的 <c>MeetingNotes.init(from:)</c> 一樣寬鬆：欄位型別不對就當作沒有。
/// </summary>
public sealed record MeetingNotes
{
    public sealed record Item(string Text, string Time = "");
    public sealed record Topic(string Title, string Start, List<Item> Points);
    public sealed record ActionItem(string Owner, string Task, string Due, string Time = "");
    public sealed record CustomSection(string Title, List<Item> Items);
    /// <summary>YesNo：能用是或否回答（R32、M§27），畫面上給「是」「不是」的按鈕</summary>
    public sealed record ReviewItem(string Time, string Question, bool YesNo = false);
    /// <summary>每個人的重點（R92、M§66）：Name 是逐字稿裡的說話者名稱</summary>
    public sealed record Person(string Name, List<Item> Points);

    public string Title { get; init; } = "";
    public List<Item> Summary { get; init; } = [];
    public List<Item> Decisions { get; init; } = [];
    public List<ActionItem> ActionItems { get; init; } = [];
    public List<Item> OpenQuestions { get; init; } = [];
    public List<Topic> Topics { get; init; } = [];
    public List<CustomSection> Custom { get; init; } = [];
    public List<ReviewItem> ReviewItems { get; init; } = [];
    public List<Person> People { get; init; } = [];

    public bool IsEmpty => Summary.Count == 0 && Decisions.Count == 0 && ActionItems.Count == 0 && OpenQuestions.Count == 0
                           && Topics.Count == 0 && Custom.Count == 0 && People.Count == 0;

    /// <summary>比對待確認的題目是不是問過了用（M§88）：去掉所有空白</summary>
    public static string QuestionKey(string question) => new([.. question.Where(c => !char.IsWhiteSpace(c))]);

    /// <summary>依回答修正的結果拿掉修正期間被確認、略過的題目（開始時有、存的時候紀錄裡已經沒有）：整份換掉時不然又跑回來
    /// （前一批還在修正時又送出，M§31.2、GitHub #41；同 Mac 的 dropReviewItems）。
    /// 題目沒有編號，照文字一題對一題，都對不到的才是處理掉的。期間改過名的，紀錄裡的題目不一定跟著改（人物頁改名不改紀錄、
    /// 兩位同名只改一位，M§21.6），所以對三次：把開始時的名字換成現在的（renamed）、原樣、把名字都當成同一個字（speakers）。
    /// simplified：這一份是簡體，紀錄裡的名字可能是繁體，都轉成簡體再比</summary>
    public MeetingNotes WithoutReviewItemsResolvedBetween(MeetingNotes start, MeetingNotes current, IReadOnlyDictionary<string, string>? renamed = null,
        IReadOnlySet<string>? speakers = null, bool simplified = false, Func<string, bool>? isDefaultName = null)
    {
        string Script(string text) => simplified ? ChineseScript.ToSimplified(text) : text;
        List<string> Keys(MeetingNotes notes, IEnumerable<KeyValuePair<string, string>>? names = null)
        {
            var scripted = new Dictionary<string, string>();
            foreach (var (old, name) in names ?? []) scripted.TryAdd(Script(old), Script(name));
            var replace = Replacement(scripted, isDefaultName ?? (_ => false)) ?? (text => text);
            return [.. notes.ReviewItems.Select(r => QuestionKey(replace(Script(r.Question))))];
        }
        var anyone = speakers?.Select(name => KeyValuePair.Create(name, "\uFFFC")).ToList();
        var (before, now) = (Keys(start), Keys(current));
        var (open, left) = (Enumerable.Range(0, before.Count).ToList(), Enumerable.Range(0, now.Count).ToList());
        var kept = new HashSet<string>();
        foreach (var (old, latest) in new[] { (Keys(start, renamed), now), (before, now), (Keys(start, anyone), Keys(current, anyone)) })
        {
            var unmatched = new List<int>();
            foreach (var i in open)
            {
                var match = left.FindIndex(j => latest[j] == old[i]);
                if (match < 0) { unmatched.Add(i); continue; }
                left.RemoveAt(match);
                kept.Add(before[i]);
            }
            open = unmatched;
        }
        var resolved = open.Select(i => before[i]).Where(key => !kept.Contains(key)).ToHashSet();
        return resolved.Count == 0 ? this : this with { ReviewItems = [.. ReviewItems.Where(r => !resolved.Contains(QuestionKey(Script(r.Question))))] };
    }

    // MARK: 讀取

    /// <summary>解析失敗（不是 JSON 物件）回傳 null，跟 Swift 的 <c>try? JSONDecoder().decode</c> 一樣</summary>
    public static MeetingNotes? Decode(string? json)
    {
        if (json is null || JsonRead.Parse(json) is not { ValueKind: JsonValueKind.Object } root) return null;
        return Decode(root);
    }

    public static MeetingNotes Decode(JsonElement root) => new()
    {
        Title = root.Str("title") ?? "",
        Summary = Items(root.Get("summary")) ?? [],
        Decisions = Items(root.Get("decisions")) ?? [],
        ActionItems = List(root.Get("actionItems"), DecodeAction) ?? [],
        OpenQuestions = Items(root.Get("openQuestions")) ?? [],
        Custom = List(root.Get("custom"), DecodeCustom) ?? [],
        ReviewItems = List(root.Get("reviewItems"), DecodeReview) ?? [],
        Topics = List(root.Get("topics"), DecodeTopic) ?? [],
        People = List(root.Get("people"), DecodePerson) ?? [],
    };

    /// <summary>陣列裡任何一個元素解不開，整個陣列就是 null（Swift 的 <c>try? decode([T].self)</c>）</summary>
    static List<T>? List<T>(JsonElement? e, Func<JsonElement, T?> decode) where T : class
    {
        if (e is not { ValueKind: JsonValueKind.Array } array) return null;
        var list = new List<T>();
        foreach (var item in array.EnumerateArray())
        {
            if (decode(item) is not { } value) return null;
            list.Add(value);
        }
        return list;
    }

    static List<Item>? Items(JsonElement? e) => List(e, DecodeItem);

    /// <summary>字串直接當文字；物件的 text 一定要是字串，time 可以沒有</summary>
    static Item? DecodeItem(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.String) return new Item(e.GetString()!);
        if (e.ValueKind != JsonValueKind.Object || e.Str("text") is not { } text) return null;
        return new Item(text, TimeFormat.Clean(e.Str("time") ?? ""));
    }

    static Topic? DecodeTopic(JsonElement e) => e.ValueKind != JsonValueKind.Object ? null
        : new Topic(e.Str("title") ?? "", TimeFormat.Clean(e.Str("start") ?? ""), Items(e.Get("points")) ?? []);

    static ActionItem? DecodeAction(JsonElement e) => e.ValueKind != JsonValueKind.Object ? null
        : new ActionItem(e.Str("owner") ?? "", e.Str("task") ?? "", e.Str("due") ?? "", TimeFormat.Clean(e.Str("time") ?? ""));

    /// <summary>自訂段落是 Swift 自動產生的解碼：title、items 都要有</summary>
    static CustomSection? DecodeCustom(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || e.Str("title") is not { } title || Items(e.Get("items")) is not { } items) return null;
        return new CustomSection(title, items);
    }

    /// <summary>每個人的重點（同 Mac 的 Person.init(from:)）：name、points 型別不對就當作沒有；不是物件時整個陣列解不開</summary>
    static Person? DecodePerson(JsonElement e) => e.ValueKind != JsonValueKind.Object ? null
        : new Person(e.Str("name") ?? "", Items(e.Get("points")) ?? []);

    static ReviewItem? DecodeReview(JsonElement e) => e.ValueKind != JsonValueKind.Object ? null
        : new ReviewItem(TimeFormat.Clean(e.Str("time") ?? ""), e.Str("question") ?? "", e.Bool("yesNo") ?? false);

    // MARK: 寫出

    /// <summary>跟 Mac 的 <c>jsonString()</c> 逐字元相同：排序鍵、斜線不跳脫、緊湊</summary>
    public string JsonString() => SwiftJsonWriter.Write(ToJson(), sortKeys: true, escapeSlashes: false);

    /// <summary>內容相同（同 Mac 的 Equatable；record 的 Equals 只比清單的參考）</summary>
    public static bool Same(MeetingNotes? a, MeetingNotes? b) => a is null ? b is null : b is not null && a.JsonString() == b.JsonString();

    public JNode.Obj ToJson()
    {
        static JNode ItemNode(Item i) => new JNode.Obj().Add("text", i.Text).Add("time", i.Time);
        static JNode Items(IEnumerable<Item> items) => new JNode.Arr(items.Select(ItemNode));
        var obj = new JNode.Obj()
            .Add("title", Title)
            .Add("summary", Items(Summary))
            .Add("decisions", Items(Decisions))
            .Add("actionItems", new JNode.Arr(ActionItems.Select(a =>
                (JNode)new JNode.Obj().Add("owner", a.Owner).Add("task", a.Task).Add("due", a.Due).Add("time", a.Time))))
            .Add("openQuestions", Items(OpenQuestions))
            .Add("topics", new JNode.Arr(Topics.Select(t =>
                (JNode)new JNode.Obj().Add("title", t.Title).Add("start", t.Start).Add("points", Items(t.Points)))))
            .Add("custom", new JNode.Arr(Custom.Select(c =>
                (JNode)new JNode.Obj().Add("title", c.Title).Add("items", Items(c.Items)))))
            // yesNo 是 false 時不寫（同 Mac）：以前的會議紀錄、沒有是非題的會議紀錄存起來跟以前一字不差
            .Add("reviewItems", new JNode.Arr(ReviewItems.Select(r =>
            {
                var item = new JNode.Obj().Add("time", r.Time).Add("question", r.Question);
                return (JNode)(r.YesNo ? item.Add("yesNo", JNode.Of(true)) : item);
            })));
        // people 是空的時不寫（同 Mac 的 MeetingNotes.encode，M§66）：以前的會議紀錄、沒有這一段的會議紀錄存起來跟以前一字不差
        if (People.Count > 0)
            obj.Add("people", new JNode.Arr(People.Select(p => (JNode)new JNode.Obj().Add("name", p.Name).Add("points", Items(p.Points)))));
        // 以前定期會議的 followUps（M§73，D177 拿掉）不讀不寫：以前存的解碼時略過，存回去時就沒了
        return obj;
    }

    // MARK: 修改

    /// <summary>全文取代：每一個文字欄位做區分大小寫的單純取代（時間點不變）</summary>
    public MeetingNotes Replacing(string find, string replacement) =>
        find.Length == 0 ? this : MappingText(s => s.Replace(find, replacement, StringComparison.Ordinal));

    /// <summary>
    /// 說話者改名後，會議紀錄裡的舊名字換成新名字（M§21.6）。舊名字是預設名稱時，後面不能接數字。
    /// simplified：「中文的字」是簡體（Written）。繁體的會議不找簡體的寫法：「俊傑」「俊杰」可能是兩個人
    /// </summary>
    public MeetingNotes ReplacingSpeakerName(string old, string replacement, bool isDefaultName, bool simplified = false)
    {
        if (!isDefaultName && !simplified && !replacement.Contains(old, StringComparison.Ordinal)) return Replacing(old, replacement);
        var written = Written(old, simplified);
        return ReplacingSpeakerNames(new Dictionary<string, string> { [old] = replacement, [written] = replacement },
            name => isDefaultName && (name == old || name == written), simplified);
    }

    /// <summary>
    /// 說話者的名字（照打的，可能是繁體）在紀錄裡的寫法：「中文的字」是簡體時紀錄整份轉過（M§47.2）。
    /// 一個字的照原樣、不去找：「葉」的「叶」也是「茶叶」的「叶」，「昇」的「升」也是「升级」的「升」
    /// </summary>
    public static string Written(string name, bool simplified) => simplified && name.Length > 1 ? ChineseScript.ToSimplified(name) : name;

    /// <summary>
    /// 好幾位說話者的名字一起換（整理的期間改了名，M§21.6，同 Mac 的 replacingSpeakerNames）：舊名字 → 新名字，一次掃過，
    /// 兩個人的名字對調也不會變成同一個人。沒改的名字也放進來（新舊一樣），長的先比：「小明」改了名，不會動到另一位「小明哥」；
    /// 已經寫成新名字的也不動（「小明」改成「王小明」，原本就寫「王小明」的不會變成「王王小明」）。預設名稱、simplified 的規則同上
    /// </summary>
    public MeetingNotes ReplacingSpeakerNames(IReadOnlyDictionary<string, string> renamed, Func<string, bool> isDefaultName, bool simplified = false) =>
        Replacement(renamed, isDefaultName, simplified) is { } replace ? MappingText(replace) : this;

    /// <summary>上面那個規則用在一段文字上；沒有人改名是 null</summary>
    static Func<string, string>? Replacement(IReadOnlyDictionary<string, string> renamed, Func<string, bool> isDefaultName, bool simplified = false)
    {
        var changed = renamed.Where(p => p.Key != p.Value && p.Key.Length > 0).Select(p => p.Key).ToList();
        if (changed.Count == 0) return null;
        var names = new Dictionary<string, string>(renamed);
        foreach (var name in renamed.Values.Order(StringComparer.Ordinal))
        {
            names.TryAdd(name, name);
            // 新名字的簡體寫法裡有要換的舊名字（「志豪」改成「陳志豪」時的「陈志豪」）：整個換，不然會疊兩次。
            // 沒有的不碰：「俊傑」的「俊杰」可能是另一個人，「葉」的「叶」也是「茶叶」的「叶」
            if (simplified && ChineseScript.ToSimplified(name) is var written && changed.Any(old => written.Contains(old, StringComparison.Ordinal)))
                names.TryAdd(written, name);
        }
        var pattern = string.Join("|", names.Keys.Where(n => n.Length > 0).OrderByDescending(n => n.Length)
            .Select(n => Regex.Escape(n) + (isDefaultName(n) ? "(?![0-9])" : "")));
        if (pattern.Length == 0) return null;
        var regex = new Regex(pattern);
        return s => regex.Replace(s, m => names[m.Value]);
    }

    /// <summary>
    /// 每個時間點（條目、待辦、議題的開始、待確認）換成 f 算出來的時間；不是時間的照留（編輯會議，M§81.1、同 Mac 的 mappingTimes）
    /// </summary>
    public MeetingNotes MappingTimes(Func<double, double> f)
    {
        string Time(string text) => TimeFormat.Seconds(text) is double s ? TimeFormat.String(f(s)) : text;
        List<Item> Items(List<Item> list) => list.Select(i => new Item(i.Text, Time(i.Time))).ToList();
        return this with
        {
            Summary = Items(Summary),
            Decisions = Items(Decisions),
            OpenQuestions = Items(OpenQuestions),
            ActionItems = ActionItems.Select(a => a with { Time = Time(a.Time) }).ToList(),
            Topics = Topics.Select(t => new Topic(t.Title, Time(t.Start), Items(t.Points))).ToList(),
            Custom = Custom.Select(c => c with { Items = Items(c.Items) }).ToList(),
            People = People.Select(p => p with { Points = Items(p.Points) }).ToList(),
            ReviewItems = ReviewItems.Select(r => r with { Time = Time(r.Time) }).ToList(),
        };
    }

    /// <summary>每一個文字欄位轉成簡體（M§47.2）</summary>
    public MeetingNotes Simplified() => MappingText(Text.ChineseScript.ToSimplified);

    MeetingNotes MappingText(Func<string, string> r)
    {
        Item Ri(Item i) => new(r(i.Text), i.Time);
        return new MeetingNotes
        {
            Title = r(Title),
            Summary = Summary.Select(Ri).ToList(),
            Decisions = Decisions.Select(Ri).ToList(),
            ActionItems = ActionItems.Select(a => new ActionItem(r(a.Owner), r(a.Task), a.Due, a.Time)).ToList(),
            OpenQuestions = OpenQuestions.Select(Ri).ToList(),
            Topics = Topics.Select(t => new Topic(r(t.Title), t.Start, t.Points.Select(Ri).ToList())).ToList(),
            Custom = Custom.Select(c => new CustomSection(r(c.Title), c.Items.Select(Ri).ToList())).ToList(),
            ReviewItems = ReviewItems.Select(x => new ReviewItem(x.Time, r(x.Question), x.YesNo)).ToList(),
            People = People.Select(p => new Person(r(p.Name), p.Points.Select(Ri).ToList())).ToList(),
        };
    }

    // 段落的「拷貝這一段」（R155、GitHub #53，同 Mac 的 MeetingNotes.copyText）：只有內容、每條一行，不帶段落標題和時間點

    public static string CopyText(IEnumerable<Item> items) => string.Join("\n", items.Select(i => i.Text));

    /// <summary>待辦：負責人、事項、期限用 tab 分開，貼到試算表是三欄</summary>
    public static string CopyText(IEnumerable<ActionItem> items) => string.Join("\n", items.Select(a => $"{a.Owner}\t{a.Task}\t{a.Due}"));

    /// <summary>議題：名稱一行、下面是它的重點，議題之間空一行</summary>
    public static string CopyText(IEnumerable<Topic> topics) =>
        string.Join("\n\n", topics.Select(t => string.Join("\n", new[] { t.Title }.Concat(t.Points.Select(i => i.Text)))));

    /// <summary>給搜尋索引用的純文字</summary>
    public string PlainText
    {
        get
        {
            var lines = new List<string> { Title };
            lines.AddRange(Summary.Select(i => i.Text));
            lines.AddRange(Decisions.Select(i => i.Text));
            lines.AddRange(OpenQuestions.Select(i => i.Text));
            foreach (var p in People) { lines.Add(p.Name); lines.AddRange(p.Points.Select(i => i.Text)); }
            lines.AddRange(ActionItems.Select(a => $"{a.Owner} {a.Task} {a.Due}"));
            foreach (var t in Topics) { lines.Add(t.Title); lines.AddRange(t.Points.Select(i => i.Text)); }
            foreach (var c in Custom) { lines.Add(c.Title); lines.AddRange(c.Items.Select(i => i.Text)); }
            lines.AddRange(ReviewItems.Select(r => r.Question));
            return string.Join("\n", lines.Where(l => l.Length > 0));
        }
    }

    /// <summary>內容相等（record 的 List 只比參考，這裡比 JSON）</summary>
    public bool SameAs(MeetingNotes? other) => other is not null && JsonString() == other.JsonString();

    // 給 Claude --json-schema、Codex --output-schema、OpenAI strict json_schema、Anthropic tool input_schema（同 Mac）
    const string ItemsSchema = """{"type":"array","items":{"type":"object","additionalProperties":false,"required":["text","time"],"properties":{"text":{"type":"string"},"time":{"type":"string"}}}}""";

    public static readonly string JsonSchema =
        """{"type":"object","additionalProperties":false,"required":["title","summary","people","decisions","actionItems","openQuestions","topics","custom","reviewItems"],"properties":{"title":{"type":"string"},"summary":""" + ItemsSchema
        + ""","people":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["name","points"],"properties":{"name":{"type":"string"},"points":""" + ItemsSchema + "}}}"
        + ""","decisions":""" + ItemsSchema
        + ""","actionItems":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["owner","task","due","time"],"properties":{"owner":{"type":"string"},"task":{"type":"string"},"due":{"type":"string"},"time":{"type":"string"}}}}"""
        + ""","openQuestions":""" + ItemsSchema
        + ""","topics":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["title","start","points"],"properties":{"title":{"type":"string"},"start":{"type":"string"},"points":""" + ItemsSchema + "}}}"
        + ""","custom":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["title","items"],"properties":{"title":{"type":"string"},"items":""" + ItemsSchema + "}}}"
        + ""","reviewItems":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["time","question","yesNo"],"properties":{"time":{"type":"string"},"question":{"type":"string"},"yesNo":{"type":"boolean"}}}}}}""";
}
