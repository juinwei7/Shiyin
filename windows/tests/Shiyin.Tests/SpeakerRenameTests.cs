using System.Text;
using System.Text.Json.Nodes;
using Shiyin.Data;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services;
using Shiyin.Speakers;
using Shiyin.Transcribe;
using Shiyin.Whisper;
using Xunit;

namespace Shiyin.Tests;

/// <summary>整理的期間改了說話者的名字（M§21.6、D296）：存下來的紀錄寫現在的名字。例子同 Mac 的 SpeakerRenameTests</summary>
public sealed class SpeakerRenameTests : IDisposable
{
    readonly TempHome home = new();
    readonly ShiyinPaths paths;
    readonly AppDatabase db;
    readonly HttpClient http = new();
    readonly TestServer server = new();

    public SpeakerRenameTests()
    {
        paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        db = new AppDatabase(paths.Database, paths.Backups);
        db.SeedTemplates();
    }

    public void Dispose()
    {
        server.Dispose();
        http.Dispose();
        db.Dispose();
        home.Dispose();
    }

    // MARK: 換名字

    static MeetingNotes Notes(string text) => new()
    {
        Title = text, Summary = [new(text, "00:01")], ActionItems = [new(text, text, "12/31", "00:02")], Topics = [new(text, "00:03", [new(text)])],
        ReviewItems = [new("00:04", text, true)], People = [new(text, [new(text)])],
    };

    [Theory]
    // 兩個人的名字對調，不會變成同一個人
    [InlineData("小明問小華，小華說好", "小華問小明，小明說好", "小明=小華", "小華=小明")]
    // 沒改的「小明哥」不會被動到
    [InlineData("小明哥請小明回報", "小明哥請阿明回報", "小明=阿明", "小明哥=小明哥")]
    // 預設名稱後面接數字的是別人
    [InlineData("說話者 1 和說話者 10、說話者 1。", "小明 和說話者 10、小明。", "說話者 1=小明", "說話者 10=說話者 10")]
    // 新名字裡有舊名字：已經寫全名的不會變成「王王小明」
    [InlineData("王小明說小明會來", "王小明說王小明會來", "小明=王小明")]
    // 正規表示式的符號照字面
    [InlineData("A+B (主管) 說 $5", "C$1 說 $5", "A+B (主管)=C$1")]
    [InlineData("沒有人改名", "沒有人改名", "小明=小明")]
    public void ReplacesAllNamesAtOnce(string text, string expected, params string[] names) =>
        Assert.Equal(Notes(expected).JsonString(),
            Notes(text).ReplacingSpeakerNames(names.Select(n => n.Split('=')).ToDictionary(n => n[0], n => n[1]), SpeakerNames.IsDefault).JsonString());

    /// <summary>平常的改名（只有一位）也一樣</summary>
    [Fact]
    public void ReplacesOneName()
    {
        Assert.Equal(Notes("王小明說王小明會來").JsonString(), Notes("王小明說小明會來").ReplacingSpeakerName("小明", "王小明", isDefaultName: false).JsonString());
        Assert.Equal(Notes("$1 號 和說話者 10").JsonString(), Notes("說話者 1 和說話者 10").ReplacingSpeakerName("說話者 1", "$1 號", isDefaultName: true).JsonString());
    }

    /// <summary>紀錄轉成了簡體，名字是照打的繁體、設成簡體之前的「說話者 1」：改名時一樣換得到，已經寫全名的不會疊兩次</summary>
    [Theory]
    [InlineData("说话者 1 和说话者 10", "說話者 1", "小明", "小明 和说话者 10")]
    [InlineData("陈美玲会来", "陳美玲", "王芳", "王芳会来")]
    [InlineData("陳美玲会来", "陳美玲", "王芳", "王芳会来")]
    [InlineData("陈美玲会来", "陳美玲", "陈美玲老师", "陈美玲老师会来")]
    [InlineData("陈志豪说志豪会来", "志豪", "陳志豪", "陳志豪说陳志豪会来")]
    // 跟這個人無關的不動：另一位說話者、一般用字；一個字的名字不找簡體的寫法
    [InlineData("说话者 1 问俊杰", "說話者 1", "俊傑", "俊傑 问俊杰")]
    [InlineData("说话者 1 采购茶叶", "说话者 1", "葉", "葉 采购茶叶")]
    [InlineData("升说主机要升级", "昇", "阿昇", "升说主机要升级")]
    public void ReplacesOneNameInSimplifiedNotes(string text, string old, string name, string expected) =>
        Assert.Equal(Notes(expected).JsonString(), Notes(text).ReplacingSpeakerName(old, name, SpeakerNames.IsDefault(old), simplified: true).JsonString());

    [Theory]
    [InlineData("陈志豪说志豪会来", "陳志豪说陳志豪会来", "志豪=陳志豪")]
    // 另一位的名字剛好是新名字的簡體寫法：不動
    [InlineData("说话者 1 问俊杰", "俊傑 问俊杰", "说话者 1=俊傑|俊杰=俊杰")]
    public void ReplacesAllNamesInSimplifiedNotes(string text, string expected, string names) =>
        Assert.Equal(Notes(expected).JsonString(), Notes(text).ReplacingSpeakerNames(Names(names), SpeakerNames.IsDefault, simplified: true).JsonString());

    /// <summary>繁體的紀錄不找簡體的寫法：「俊傑」「俊杰」是兩個人，「升」是別的字</summary>
    [Theory]
    [InlineData("俊傑回報，俊杰同意", "俊傑", "陳俊傑", "陳俊傑回報，俊杰同意")]
    [InlineData("說話者 1 問俊杰", "說話者 1", "俊傑", "俊傑 問俊杰")]
    [InlineData("昇說主機要升級", "昇", "阿昇", "阿昇說主機要升級")]
    public void TraditionalNotesKeepSimplifiedSpellings(string text, string old, string name, string expected) =>
        Assert.Equal(Notes(expected).JsonString(), Notes(text).ReplacingSpeakerName(old, name, SpeakerNames.IsDefault(old)).JsonString());

    /// <summary>修正期間改過名：改到名字的題目還是同一題，不能當成已經確認；真的確認、略過的照樣拿掉（題目、名字用 | 分開）</summary>
    [Theory]
    [InlineData("小明 是負責人嗎？|延多久？", "王小明 是負責人嗎？", "小明=王小明", "小明|王小明", "小明 是負責人嗎？")]
    [InlineData("說話者 1 會來嗎？", "阿德 會來嗎？", "說話者 1=阿德", "說話者 1|阿德", "說話者 1 會來嗎？")]
    // 人物頁改名：紀錄裡的題目沒有改
    [InlineData("小明 會來嗎？", "小明 會來嗎？", "小明=王小明", "小明|王小明", "小明 會來嗎？")]
    // 只差在說話者的兩題，略過其中一題：沒改名、另一位改了名、兩個人的名字對調
    [InlineData("小明 會來嗎？|小華 會來嗎？", "小華 會來嗎？", "", "小明|小華", "小華 會來嗎？")]
    [InlineData("小明 會來嗎？|小華 會來嗎？", "王小明 會來嗎？", "小明=王小明|小華=小華", "小明|王小明|小華", "小明 會來嗎？")]
    [InlineData("小明 會來嗎？|小華 會來嗎？", "小明 會來嗎？", "小明=小華|小華=小明", "小明|小華", "小華 會來嗎？")]
    // 兩位都叫小明、只改了一位：紀錄裡的都換了，分不出是哪一位
    [InlineData("小明 會來嗎？|小華 會來嗎？", "大明 會來嗎？", "小明=小明|小華=小華", "小明|大明|小華", "小明 會來嗎？")]
    // 同一題寫了兩次、略過其中一次：還有一題沒回答，都留著
    [InlineData("誰負責？|誰負責？", "誰負責？", "", "", "誰負責？|誰負責？")]
    public void QuestionsSurviveRenames(string start, string current, string renamed, string speakers, string kept)
    {
        var revised = Asking(start).WithoutReviewItemsResolvedBetween(Asking(start), Asking(current), Names(renamed), Split(speakers).ToHashSet(),
            isDefaultName: SpeakerNames.IsDefault);
        Assert.Equal(kept, string.Join("|", revised.ReviewItems.Select(r => r.Question)));
    }

    static string[] Split(string text) => text.Split('|', StringSplitOptions.RemoveEmptyEntries);
    static MeetingNotes Asking(string questions) => new() { ReviewItems = [.. Split(questions).Select(q => new MeetingNotes.ReviewItem("", q))] };
    static Dictionary<string, string> Names(string pairs) => Split(pairs).Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]);

    /// <summary>「中文的字」是簡體：修正的結果整份是簡體，紀錄裡的名字照打的（繁體），同一題要認得出來</summary>
    [Theory]
    [InlineData("延多久？", "", "延多久？")]
    [InlineData("藍天 是负责人吗？", "蓝心=藍天", "蓝心 是负责人吗？")]
    public void QuestionsInSimplifiedNotes(string current, string renamed, string kept)
    {
        var revised = Asking("蓝心 是负责人吗？|延多久？").WithoutReviewItemsResolvedBetween(Asking("藍心 是负责人吗？|延多久？"), Asking(current), Names(renamed),
            new HashSet<string> { "藍心", "藍天" }, simplified: true);
        Assert.Equal(kept, string.Join("|", revised.ReviewItems.Select(r => r.Question)));
    }

    static NotesContext Context(int?[] speakers, Dictionary<int, string> names) =>
        new(new Meeting(), Segments(speakers), names, [], [], TemplateDefinition.Decode("{}"));

    static List<Segment> Segments(int?[] speakers) => speakers.Select((s, i) => new Segment { Seq = i, Start = i, End = i + 1, Text = "好", Speaker = s }).ToList();

    [Fact]
    public void RenamedSpeakersComparesNamesBySpeaker()
    {
        int?[] spoken = [1, 2, null, 1, 3];
        var context = Context(spoken, new() { [1] = "說話者 1", [2] = "小華" });
        // 沒改名
        Assert.Empty(context.RenamedSpeakers(new Dictionary<int, string> { [1] = "說話者 1", [2] = "小華" }, Segments(spoken)));
        // 改了一位；沒改的也列；說話者 3 沒有名字，用預設名稱。沒說話的說話者 9 不列
        Assert.Equal(new Dictionary<string, string> { ["說話者 1"] = "小明", ["小華"] = "小華", ["說話者 3"] = "說話者 3" },
            context.RenamedSpeakers(new Dictionary<int, string> { [1] = "小明", [2] = "小華", [9] = "路人" }, Segments(spoken)));
        // 整理的期間取了名字、改回預設名稱
        Assert.Equal(new Dictionary<string, string> { ["說話者 1"] = "說話者 1", ["小華"] = "說話者 2", ["說話者 3"] = "阿德" },
            context.RenamedSpeakers(new Dictionary<int, string> { [3] = "阿德" }, Segments(spoken)));
        // 重新辨識過說話者（編號換人了）、別台拆了句子：對不上，不換
        Assert.Empty(context.RenamedSpeakers(new Dictionary<int, string> { [1] = "小華", [2] = "小明" }, Segments([2, 1, null, 2, 3])));
        Assert.Empty(context.RenamedSpeakers(new Dictionary<int, string> { [1] = "小明", [2] = "小華" }, Segments([1, 2, null, 1, 3, 3])));
        // 兩位同名、只改了一位：分不出紀錄裡寫的是哪一位
        Assert.Equal(new Dictionary<string, string> { ["小明"] = "小明", ["說話者 3"] = "阿德" },
            Context([1, 2, 3], new() { [1] = "小明", [2] = "小明" }).RenamedSpeakers(new Dictionary<int, string> { [1] = "小明", [2] = "小華", [3] = "阿德" }, Segments([1, 2, 3])));
    }

    /// <summary>紀錄轉成簡體的：找的是轉過的舊名字，換上去的照現在的名字；轉完變成同名、只改了一位的不換</summary>
    [Fact]
    public void RenamedSpeakersInSimplifiedNotes()
    {
        static Dictionary<string, string> Renamed(Dictionary<int, string> start, Dictionary<int, string> now) =>
            Context([1, 2], start).RenamedSpeakers(now, Segments([1, 2]), simplified: true);
        Dictionary<int, string> start = new() { [1] = "说话者 1", [2] = "藍心" };
        Assert.Equal(new Dictionary<string, string> { ["说话者 1"] = "藍天", ["蓝心"] = "蓝心" }, Renamed(start, new() { [1] = "藍天", [2] = "藍心" }));
        Assert.Equal(new Dictionary<string, string> { ["说话者 1"] = "说话者 1", ["蓝心"] = "小華" }, Renamed(start, new() { [1] = "说话者 1", [2] = "小華" }));
        Assert.Empty(Renamed(start, start));
        Assert.Equal(new Dictionary<string, string> { ["阿发"] = "阿发" }, Renamed(new() { [1] = "阿發", [2] = "阿髮" }, new() { [1] = "小明", [2] = "阿髮" }));
        // 一個字的不找簡體的寫法：「升」也是「升级」的「升」
        Assert.Equal(new Dictionary<string, string> { ["昇"] = "阿昇", ["蓝心"] = "蓝心" },
            Renamed(new() { [1] = "昇", [2] = "藍心" }, new() { [1] = "阿昇", [2] = "藍心" }));
    }

    // MARK: 整理到一半改名

    /// <summary>整理一場：整理工具收到請求後做 meanwhile（改名），再回 reply。回傳存下來的會議</summary>
    async Task<Meeting> Summarize(long id, string reply, Action meanwhile, SummarizePayload? payload = null, List<ReviewAnswer>? answers = null,
        Dictionary<string, string>? settings = null, Action<JobRunner>? listen = null)
    {
        server.Handle = async c =>
        {
            using var reader = new StreamReader(c.Request.InputStream);
            await reader.ReadToEndAsync();
            meanwhile();
            var answer = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = "save_meeting_notes", ["input"] = JsonNode.Parse(reply) }) };
            c.Response.ContentType = "application/json";
            await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(answer.ToJsonString()));
            c.Response.Close();
        };
        var app = AppSettings.InMemory(new Dictionary<string, string>(settings ?? []) { ["llmProvider"] = "anthropic" });
        var llm = new LLMClient(new Fakes(), new Fakes(), new ProcessRunner(), http);
        llm.BaseUrlOverrides[LLMProvider.Anthropic] = server.Url;
        var runner = new JobRunner(db, app, paths, new ModelStore(paths.Models, http), llm, new WavDecoder(), new Fakes(), new Fakes(), NoPower.Instance)
        {
            IdleDelay = TimeSpan.FromMilliseconds(100),
        };
        listen?.Invoke(runner);
        db.Enqueue(id, answers is null ? JobKind.Summarize : JobKind.Revise,
            answers is null ? JobRunner.Encode(payload ?? new SummarizePayload())
                : JobRunner.Encode(new RevisePayload(answers.Select(a => new ReviewAnswerJson(a.Time, a.Question, a.Answer)).ToList())));
        runner.Start();
        try { await TestSupport.Eventually(() => db.LatestJob(id)?.Status is JobStatus.Done or JobStatus.Failed); }
        finally { runner.TerminateAll(TimeSpan.FromSeconds(5)); }
        Assert.Equal(JobStatus.Done, db.LatestJob(id)!.Status);
        return db.Meeting(id)!;
    }

    long Insert(MeetingNotes? notes = null)
    {
        var id = db.InsertMeeting(new Meeting { SourceFilename = "a" }, null).Id!.Value;
        db.SaveTranscript(id, [
            new Segment { MeetingId = id, Seq = 0, Start = 0, End = 2, Text = "快取下週好", Speaker = 1 },
            new Segment { MeetingId = id, Seq = 1, Start = 2, End = 4, Text = "延後一週吧", Speaker = 2 },
        ], 4, 2);
        if (notes is not null) db.SaveNotes(id, notes, "codex", "整理", NotesSource.Generated);
        return id;
    }

    void Rename(long id, int idx, string name) =>
        db.RenameSpeakerEverywhere(id, idx, name, db.Speakers(id).First(s => s.Idx == idx).Name, voiceprints: false);

    /// <summary>整理工具回的（說話者 1、2 換成別的名字用 Replace）</summary>
    const string Reply = """
        {"title":"說話者 1 的進度","summary":[{"text":"說話者 1 回報，說話者 2 同意","time":"00:01"}],
         "people":[{"name":"說話者 1","points":[{"text":"快取下週好","time":"00:01"}]},{"name":"說話者 2","points":[{"text":"提議延後","time":"00:03"}]}],
         "decisions":[],"actionItems":[{"owner":"說話者 1","task":"寫快取","due":"","time":"00:01"}],"openQuestions":[],"topics":[],"custom":[],
         "reviewItems":[{"question":"說話者 1 是負責人嗎？","time":"00:01","yesNo":true},{"question":"說話者 1 說的下週是哪一天？","time":"00:01","yesNo":false}]}
        """;

    [Fact]
    public async Task SummaryUsesNamesChangedMeanwhile()
    {
        var id = Insert();
        var meeting = await Summarize(id, Reply, () => { Rename(id, 1, "小明"); Rename(id, 2, "小華"); });
        var notes = meeting.DecodedNotes!;
        Assert.Equal("小明 的進度", meeting.Title);
        Assert.Equal("小明 回報，小華 同意", notes.Summary[0].Text);
        Assert.Equal("小明", notes.ActionItems[0].Owner);
        Assert.Equal(["小明", "小華"], notes.People.Select(p => p.Name));
        Assert.DoesNotContain("說話者", meeting.Notes);
        // 之後再改名照樣換得到
        Rename(id, 1, "王小明");
        Assert.Equal("王小明 回報，小華 同意", db.Meeting(id)!.DecodedNotes!.Summary[0].Text);
    }

    /// <summary>「中文的字」是簡體：整理工具回的是繁體，資料庫的預設名稱是簡體（「说话者 1」），自己打的名字照打的</summary>
    [Fact]
    public async Task SimplifiedNotesUseTheNewName()
    {
        MeetingLanguages.SimplifiedChineseContent = () => true;
        try
        {
            var id = Insert();
            Dictionary<string, string> settings = new() { ["chineseScript"] = "simplified" };
            var notes = (await Summarize(id, Reply, () => Rename(id, 1, "藍心"), settings: settings)).DecodedNotes!;
            Assert.Equal("藍心 回报，说话者 2 同意", notes.Summary[0].Text);
            Assert.Equal(["藍心", "说话者 2"], notes.People.Select(p => p.Name));
            var again = (await Summarize(id, Reply.Replace("說話者 1", "藍心"), () => Rename(id, 1, "小華"), settings: settings)).DecodedNotes!;
            Assert.Equal("小華 回报，说话者 2 同意", again.Summary[0].Text);
            // 「再找」：問過的題目寫的是「小華」，整理工具回的轉成「小华」，還是同一題
            var reply = Reply.Replace("說話者 1", "小華");
            var more = (await Summarize(id, reply, () => { }, new SummarizePayload(Review: true), settings: settings)).DecodedNotes!;
            Assert.Equal(["小華 是负责人吗？", "小華 说的下周是哪一天？"], more.ReviewItems.Select(r => r.Question));
            // 依回答修正的期間略過的，不會又跑回來
            var revised = (await Summarize(id, reply, () => db.DismissReviewItems(id, new HashSet<int> { 0 }), answers: [], settings: settings)).DecodedNotes!;
            Assert.Equal(["小华 说的下周是哪一天？"], revised.ReviewItems.Select(r => r.Question));
            // 之後再改名、合併：資料庫裡的名字是照打的，紀錄裡是簡體的寫法
            Rename(id, 1, "張偉");
            Assert.Equal("張偉 回报，说话者 2 同意", db.Meeting(id)!.DecodedNotes!.Summary[0].Text);
            db.RenameSpeaker(id, 2, "說話者 2");
            db.MergeSpeakers(id, 2, 1, "合併");
            Assert.Equal("張偉 回报，張偉 同意", db.Meeting(id)!.DecodedNotes!.Summary[0].Text);
        }
        finally { MeetingLanguages.SimplifiedChineseContent = () => false; }
    }

    [Fact]
    public async Task PeopleOnlyUsesTheNewName()
    {
        var id = Insert(new MeetingNotes { Title = "週會", Summary = [new("說話者 1 省錢", "00:01")] });
        var notes = (await Summarize(id, Reply, () => Rename(id, 1, "小明"), new SummarizePayload(People: true))).DecodedNotes!;
        Assert.Equal(["小明", "說話者 2"], notes.People.Select(p => p.Name));
        Assert.Equal("小明 省錢", notes.Summary[0].Text);
    }

    /// <summary>再找不確定的地方：問過的題目（寫的是舊名字）照樣認得出來，新的題目寫新名字</summary>
    [Fact]
    public async Task MoreReviewUsesTheNewName()
    {
        var id = Insert(new MeetingNotes { Title = "週會", ReviewItems = [new("00:01", "說話者 1 是負責人嗎？", true)] });
        var found = new List<int>();
        var notes = (await Summarize(id, Reply, () => Rename(id, 1, "小明"), new SummarizePayload(Review: true),
            listen: r => r.MoreReviewFound += (_, n) => found.Add(n))).DecodedNotes!;
        Assert.Equal(["小明 是負責人嗎？", "小明 說的下週是哪一天？"], notes.ReviewItems.Select(r => r.Question));
        Assert.Equal([1], found);
    }

    /// <summary>依回答修正：還沒回答的題目改到名字，不能當成已經確認拿掉；修正期間略過的照樣拿掉</summary>
    [Fact]
    public async Task ReviseKeepsOpenQuestionsAfterRename()
    {
        var id = Insert(new MeetingNotes
        {
            Title = "週會", ReviewItems = [new("00:01", "說話者 1 是負責人嗎？", true), new("00:01", "說話者 1 說的下週是哪一天？"), new("00:03", "延多久？")],
        });
        var notes = (await Summarize(id, Reply, () =>
        {
            Rename(id, 1, "小明");
            db.DismissReviewItems(id, new HashSet<int> { 1 });
        }, answers: [new("00:03", "延多久？", "一週")])).DecodedNotes!;
        Assert.Equal(["小明 是負責人嗎？"], notes.ReviewItems.Select(r => r.Question));
        Assert.Equal("小明 回報，說話者 2 同意", notes.Summary[0].Text);
    }

    /// <summary>修正期間在「人物」頁改名（不改這場的紀錄）、兩位同名只改了一位（紀錄裡的兩位都換了）：沒回答的題目都還在</summary>
    [Fact]
    public async Task ReviseKeepsOpenQuestionsWhenNotesDisagreeWithTheRename()
    {
        var before = new MeetingNotes { Title = "週會", ReviewItems = [new("00:01", "小明 是負責人嗎？", true), new("00:03", "延多久？")] };
        List<ReviewAnswer> answers = [new("00:03", "延多久？", "一週")];

        var one = Insert(before);
        db.RenameSpeakerEverywhere(one, 1, "小明", null, voiceprints: false);
        var person = db.EnrollVoiceprint("小明", [1, 0]);
        db.Write(d => d.Execute("UPDATE speakers SET person_id = ? WHERE meeting_id = ? AND idx = 1", person, one));
        var renamed = (await Summarize(one, Reply.Replace("說話者 1", "小明"), () =>
        {
            db.RenamePerson(person, "王小明");
            db.DismissReviewItems(one, new HashSet<int> { 1 });
        }, answers: answers)).DecodedNotes!;
        Assert.Equal(["王小明 是負責人嗎？", "王小明 說的下週是哪一天？"], renamed.ReviewItems.Select(r => r.Question));

        var two = Insert(before);
        db.RenameSpeaker(two, 1, "小明");
        db.RenameSpeaker(two, 2, "小明");
        var same = (await Summarize(two, Reply.Replace("說話者 1", "小明").Replace("說話者 2", "小明"), () => Rename(two, 2, "小華"), answers: answers)).DecodedNotes!;
        Assert.Equal(["小明 是負責人嗎？", "小明 說的下週是哪一天？"], same.ReviewItems.Select(r => r.Question));
    }

    /// <summary>整理用不到的那幾樣；key 給一把假的</summary>
    sealed class Fakes : IKeyStore, IToolLocator, ISpeechEngines, IAudioCompressor
    {
        public string? Read(string account) => "sk-test";
        public bool Exists(string account) => true;
        public ToolCommand? Find(string name) => null;
        public Task Compress(string wavPath, string m4aPath, CancellationToken cancel) => throw new NotSupportedException();
        public double? Seconds(string path) => null;
        public List<TranscribedSegment> Qwen(float[] samples, IReadOnlyList<(int Start, int End)> chunks, MeetingLanguage language,
            IReadOnlyList<string> glossary, bool retry, bool guard, WhisperControl control) => throw new NotSupportedException();
        public (List<TranscribedSegment> Segments, List<int> Seams, int SampleCount) WhisperFile(IAudioStream audio, double chunkSeconds,
            string model, string prompt, string language, WhisperControl control) => throw new NotSupportedException();
        public List<TranscribedSegment> WhisperSamples(float[] samples, IReadOnlyList<(int Start, int End)> chunks, string model, string prompt,
            string language, WhisperControl control) => throw new NotSupportedException();
        public List<TranscribedSegment> Fast(IAudioStream audio, MeetingLanguage language, Action<double> progress, CancellationToken cancel) =>
            throw new NotSupportedException();
        public Diarizer.Output Diarize(float[] samples, int? minSpeakers, Action<double> progress, CancellationToken cancel) => throw new NotSupportedException();
        public List<float[]?> Embed(float[] samples, IReadOnlyList<(double Start, double End)> spans, CancellationToken cancel) => throw new NotSupportedException();
    }
}
