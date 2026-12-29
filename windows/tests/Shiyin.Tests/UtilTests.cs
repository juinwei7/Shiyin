using System.Text.Json;
using Shiyin.IO;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Text;
using Shiyin.Transcribe;
using Xunit;

namespace Shiyin.Tests;

/// <summary>小工具：會議紀錄的寬鬆解碼、時間格式、日期、檔名、匯入、回傳結果的檢查</summary>
public class UtilTests
{
    /// <summary>會議內容的文字大小（R59.3、M§38.5）：七段、存 −1～5、超出範圍拉回來</summary>
    /// <summary>逐字稿的一句標成重點時的名稱（R8.5）：前後空白去掉，超過 30 個字（字素）取前 30 個加「…」（同 Mac 的 testBookmarkSentenceLabel）</summary>
    [Fact]
    public void BookmarkSentenceLabel()
    {
        Assert.Equal("預算下週三前要定案。", Bookmark.SentenceLabel("  預算下週三前要定案。\n"));
        Assert.Equal(new string('字', 30), Bookmark.SentenceLabel(new string('字', 30)));
        Assert.Equal(new string('字', 30) + "…", Bookmark.SentenceLabel(new string('字', 31)));
        Assert.Equal(string.Concat(Enumerable.Repeat("👨‍👩‍👧", 30)) + "…", Bookmark.SentenceLabel(string.Concat(Enumerable.Repeat("👨‍👩‍👧", 31))));
        Assert.Equal("", Bookmark.SentenceLabel("　 "));
    }

    [Fact]
    public void TextSizesClampAndLabel()
    {
        Assert.Equal(0.85, Shiyin.Services.TextSizes.Scale(-1));
        Assert.Equal(1, Shiyin.Services.TextSizes.Scale(0));
        Assert.Equal(2, Shiyin.Services.TextSizes.Scale(5));
        Assert.Equal(2, Shiyin.Services.TextSizes.Scale(9));
        Assert.Equal("130%", Shiyin.Services.TextSizes.Label(2));
        Assert.Equal(0, Shiyin.Services.AppSettings.InMemory().TextSize);
        Assert.Equal(5, Shiyin.Services.AppSettings.InMemory(new Dictionary<string, string> { ["contentTextSize"] = "12" }).TextSize);
        var settings = Shiyin.Services.AppSettings.InMemory();
        settings.Set(Shiyin.Services.AppSettings.TextSizeKey, 3.0);
        Assert.Equal(3, settings.TextSize);
    }

    /// <summary>主視窗合併重讀（MainState）：安靜 0.15 秒才重讀；一直有新的變動進來時，從第一個算起最多等 0.5 秒</summary>
    [Fact]
    public void ReloadDebounceHasAMaximumWait()
    {
        var debounce = new Shiyin.Services.ReloadDebounce(quietMs: 150, maxWaitMs: 500);
        // 每 100 毫秒一個變動（比 quiet 密）：計時器最後一次重新開始是在第 300 毫秒，到的時間（450）不超過 500
        var restarts = Enumerable.Range(0, 20).Select(i => i * 100L).Where(debounce.Extend).ToList();
        Assert.Equal([0, 100, 200, 300], restarts);
        Assert.True(restarts[^1] + 150 <= 500);
        // 重讀之後重新算
        debounce.Flushed();
        Assert.True(debounce.Extend(5000));
        Assert.True(debounce.Extend(5350));
        Assert.False(debounce.Extend(5351));
        // 只有一個變動：照 quiet
        debounce.Flushed();
        Assert.True(debounce.Extend(9000));
    }

    /// <summary>模型下載的進度往前只重畫側欄底部；開始、暫停、裝好、刪掉才重畫整個畫面（都不重讀資料庫）</summary>
    [Fact]
    public void ModelProgressIsNotAFullChange()
    {
        var downloading = new Shiyin.Services.ModelStore.State.Downloading(10, 100);
        Assert.True(Shiyin.Services.ModelStore.IsProgressOnly(downloading, new Shiyin.Services.ModelStore.State.Downloading(20, 100)));
        Assert.False(Shiyin.Services.ModelStore.IsProgressOnly(null, downloading));
        Assert.False(Shiyin.Services.ModelStore.IsProgressOnly(new Shiyin.Services.ModelStore.State.Missing(), downloading));
        Assert.False(Shiyin.Services.ModelStore.IsProgressOnly(downloading, new Shiyin.Services.ModelStore.State.Paused(20, 100)));
        Assert.False(Shiyin.Services.ModelStore.IsProgressOnly(downloading, new Shiyin.Services.ModelStore.State.Verifying()));
        Assert.False(Shiyin.Services.ModelStore.IsProgressOnly(new Shiyin.Services.ModelStore.State.Verifying(), new Shiyin.Services.ModelStore.State.Installed()));
    }

    /// <summary>雙聲道的錄音混在一起（R73、M§49.1）：(L + R) × 0.7071、截在 ±1；其他聲道數取平均</summary>
    [Fact]
    public void ChannelMixSumsStereo()
    {
        var mono = new float[3];
        Shiyin.Services.Capture.ChannelMix.Mix([0.5f, 0, -0.5f, 0.2f, 0.9f, 0.9f], 2, mono);
        Assert.Equal([0.35355f, -0.21213f, 1f], mono.Select(v => MathF.Round(v, 5)));
        var three = new float[1];
        Shiyin.Services.Capture.ChannelMix.Mix([0.3f, 0.6f, 0.9f], 3, three);
        Assert.Equal(0.6f, three[0], 5);
    }

    /// <summary>左聲道有聲音、右聲道靜音的 WAV 讀成單聲道：峰值是左聲道 × 0.7071、長度不變</summary>
    [Fact]
    public void ChannelMixReadsStereoWavAsMono()
    {
        using var home = new TempHome();
        var path = Path.Combine(home.Path, "both.wav");
        var count = 16000;
        var left = Enumerable.Range(0, count).Select(i => 0.5f * MathF.Sin(i * 0.1f)).ToArray();
        using (var writer = new WavWriter(path, 2)) writer.Write([left, new float[count]], count);
        using var reader = new NAudio.Wave.WaveFileReader(path);
        var mono = new Shiyin.Services.Capture.ChannelMix.ToMono(NAudio.Wave.WaveExtensionMethods.ToSampleProvider(reader));
        Assert.Equal(1, mono.WaveFormat.Channels);
        var all = new List<float>();
        var buffer = new float[1600];
        int n;
        while ((n = mono.Read(buffer)) > 0) all.AddRange(buffer[..n]);
        Assert.Equal(count, all.Count);
        Assert.Equal(0.5f * 0.7071f, all.Max(MathF.Abs), 3);
    }

    static IEnumerable<JsonElement> Items(string path) => Golden.ExpectedJson(path).EnumerateArray();

    /// <summary>語言檔推出來的東西（M§41.8）：每種語言的名稱、預設說話者、轉錄的參數、給人看的字、提示詞的字，跟 Mac 逐項相同</summary>
    [Fact]
    public void LanguageProfiles()
    {
        string[] glossary = ["Lumio", "Redis", "Kubernetes"];
        var expected = Items("util/languages.json").ToList();
        Assert.Equal(expected.Select(e => e.Str("code")!).ToList(), MeetingLanguages.All.Select(l => l.Code).ToList());
        foreach (var item in expected)
        {
            var l = MeetingLanguages.Parse(item.Str("code"))!.Value;
            var p = l.Profile;
            Assert.Equal(item.Str("name"), l.Name());
            Assert.Equal(item.Strings("uiName"), [p.UiName.Zh, p.UiName.En]);
            Assert.Equal(item.Str("tier"), p.Tier);
            Assert.Equal(item.Str("base"), p.Base);
            Assert.Equal(item.Strings("speaker"), [l.DefaultSpeaker(1), l.DefaultSpeaker(12)]);
            Assert.Equal(item.Get("isDefault")!.Value.EnumerateArray().Select(b => b.GetBoolean()).ToList(),
                [SpeakerNames.IsDefault(l.DefaultSpeaker(3)), SpeakerNames.IsDefault(l.DefaultSpeaker(3) + "x")]);
            Assert.Equal(item.Str("whisper"), l.WhisperCode());
            Assert.Equal(item.Str("qwen"), QwenRules.LanguageName(l));
            Assert.Equal(item.Str("detect"), p.Detect);
            Assert.Equal(item.Str("family"), p.Family);
            Assert.Equal(item.Get("usesTurbo")!.Value.GetBoolean(), l.UsesTurbo());
            Assert.Equal(item.Str("whisperPrompt"), WhisperRules.Prompt(glossary, l));
            Assert.Equal(item.Str("qwenContext"), QwenRules.Context(glossary, l));
            Assert.Equal(item.Strings("duration"), [TimeFormat.Duration(65, l), TimeFormat.Duration(3600, l), TimeFormat.Duration(3900, l)]);
            Assert.Equal(item.Str("weekday"), DateText.Weekday("2026-11-04", l));
            Assert.Equal(item.Strings("text"), [l.Text("摘要", "Summary", "要約"), l.Text("沒有的字", "Not in table", "ない")]);
            Assert.Equal(item.Strings("prompt"), [l.Prompt("摘要", "Summary", "要約")]);
            Assert.Equal(item.Strings("format"), [l.Format("「%@」是%@嗎？", "Is “%@” %@?", "「%@」は%@ですか？", "A", "B")]);
            Assert.Equal(item.Strings("yesNo"), [new YesNoAnswer(true).Text(l), new YesNoAnswer(false, "C").Text(l)]);
            Assert.Equal(item.Strings("sections"), TemplateDefinition.BuiltinSectionIds.Select(id => TemplateDefinition.SectionLabel(id, l)).ToList());
            Assert.Equal(item.Strings("promptSections"), TemplateDefinition.BuiltinSectionIds.Select(id => TemplateDefinition.SectionLabel(id, l, prompt: true)).ToList());
            Assert.Equal(item.Str("script"), p.FixScript(ChineseScript.ToTaiwan("我系陈家豪，唔系好稳定，系统同关系都冇问题，唔该晒，联系我，晒太阳")));
        }
    }

    [Fact]
    public void SimplifiedToTaiwan()
    {
        // 簡體轉台灣繁體（M§32.5）：跟 Mac 的 ChineseScript.toTaiwan 逐字相同
        foreach (var item in Items("util/s2tw.json"))
            Assert.Equal(item.Str("out"), ChineseScript.ToTaiwan(item.Str("in")!));
    }

    [Fact]
    public void TaiwanToSimplified()
    {
        // 繁轉簡（M§47.1）：跟 Mac 的 ChineseScript.toSimplified 逐字相同
        foreach (var item in Items("util/tw2s.json"))
            Assert.Equal(item.Str("out"), ChineseScript.ToSimplified(item.Str("in")!));
    }

    [Fact]
    public void SimplifiedInterfaceTerms()
    {
        // 簡體介面的用語（M§48.1）：跟 Mac 的 ChineseScript.toSimplifiedUI 逐字相同
        foreach (var item in Items("util/ui-hans.json"))
            Assert.Equal(item.Str("out"), ChineseScript.ToSimplifiedUI(item.Str("in")!));
    }

    [Fact]
    public void SimplifiedInterfaceTables()
    {
        // 兩份翻譯表的中文條目都有簡體（l10n.py hans 產生），沒有繁體字
        foreach (var path in new[] { "Resources/Localizable.xcstrings", "windows/src/Shiyin.App/Strings/Windows.xcstrings" })
        {
            var file = Path.Combine(Golden.Root, "..", "..", path);
            var hans = Localization.L.ReadXcstringsHans(File.ReadAllText(file));
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var entry in doc.RootElement.GetProperty("strings").EnumerateObject())
            {
                if (!entry.Name.Any(c => c >= 0x4E00 && c <= 0x9FFF)) continue;
                Assert.True(hans.TryGetValue(entry.Name, out var value), $"{path}：{entry.Name} 沒有簡體");
                Assert.Equal(value, ChineseScript.ToSimplified(value!));
            }
        }
    }

    [Fact]
    public void ReleaseNotesBrief()
    {
        // 更新說明只列前幾項（R10.6）：取段落、取條目跟 Mac 的 ReleaseNotes.brief 相同
        foreach (var item in Items("util/release-notes.json"))
        {
            var (items, more) = ReleaseNotes.Brief(item.Str("notes")!, item.GetProperty("english").GetBoolean());
            Assert.Equal(item.GetProperty("items").EnumerateArray().Select(x => x.GetString()), items);
            Assert.Equal(item.GetProperty("more").GetInt32(), more);
        }
    }

    [Fact]
    public void NotesDecode()
    {
        foreach (var item in Items("util/notes-decode.json"))
        {
            var input = item.Str("input")!;
            // 會議的 key（zh、en、ja、yue、ko…）是那場會議的紀錄，其他是要解碼的 JSON
            var notes = Golden.Meetings.Any(m => m.Key == input) ? Golden.Meeting(input).Notes : MeetingNotes.Decode(input);
            if (item.Get("jsonString") is { ValueKind: JsonValueKind.Null })
            {
                Assert.Null(notes);
                continue;
            }
            Assert.NotNull(notes);
            Assert.Equal(item.Str("jsonString"), notes.JsonString());
            Assert.Equal(item.Str("plainText"), notes.PlainText);
            Assert.Equal(item.Bool("isEmpty"), notes.IsEmpty);
        }
        foreach (var item in Items("util/renames.json"))
        {
            var old = item.Str("old")!;
            var replacement = item.Str("new")!;
            var key = Golden.Fixtures.GetProperty("speakerRenames").EnumerateArray().First(r => r.Str("old") == old).Str("notesKey")!;
            var notes = Golden.Meeting(key).Notes!;
            Assert.Equal(item.Str("speakerName"), notes.ReplacingSpeakerName(old, replacement, SpeakerNames.IsDefault(old)).JsonString());
            Assert.Equal(item.Str("replacing"), notes.Replacing(old, replacement).JsonString());
        }
    }

    /// <summary>每個人的重點（R92、M§66、design-windows §11.25）：空的時候不寫進 JSON（以前的紀錄一字不差）；
    /// 解碼的寬鬆規則同 Mac 的 Person.init(from:)；改說話者名字、簡體、搜尋；待確認的連結（排序值在 custom 後面）</summary>
    [Fact]
    public void PeopleNotes()
    {
        const string old = """{"actionItems":[],"custom":[],"decisions":[],"openQuestions":[],"reviewItems":[],"summary":[{"text":"a","time":"00:01"}],"title":"t","topics":[]}""";
        Assert.Equal(old, MeetingNotes.Decode(old)!.JsonString());
        var empty = MeetingNotes.Decode(old.Replace("\"title\"", "\"people\":[],\"title\"", StringComparison.Ordinal))!;
        Assert.Empty(empty.People);
        Assert.Equal(old, empty.JsonString());

        // 陣列裡有不是物件的：整個 people 當作沒有；name、points 型別不對當作空的；條目可以是字串（v1）
        Assert.Empty(MeetingNotes.Decode("""{"people":[{"name":"A","points":[]},3]}""")!.People);
        var loose = MeetingNotes.Decode("""{"people":[{"name":5,"points":"x"},{"points":["提議"]}]}""")!;
        Assert.Equal(new[] { "", "" }, loose.People.Select(p => p.Name));
        Assert.Empty(loose.People[0].Points);
        Assert.Equal("提議", loose.People[1].Points[0].Text);
        Assert.False(loose.IsEmpty);
        Assert.Equal("""{"actionItems":[],"custom":[],"decisions":[],"openQuestions":[],"people":[{"name":"","points":[]},{"name":"","points":[{"text":"提議","time":""}]}],"reviewItems":[],"summary":[],"title":"","topics":[]}""",
            loose.JsonString());

        // 改說話者名字：名字、重點都換；預設名稱後面接數字的（說話者 10）不換
        var notes = new MeetingNotes
        {
            People = [new("說話者 1", [new("同意說話者 10 的提議", "00:05")]), new("說話者 10", [new("負責測試", "00:20")])],
            Summary = [new("摘要", "00:30")],
            ReviewItems = [new("00:20", "負責人是說話者 10 嗎？", true)],
        };
        var renamed = notes.ReplacingSpeakerName("說話者 1", "王小明", isDefaultName: true);
        Assert.Equal(new[] { "王小明", "說話者 10" }, renamed.People.Select(p => p.Name));
        Assert.Equal("同意說話者 10 的提議", renamed.People[0].Points[0].Text);
        Assert.Equal("00:05", renamed.People[0].Points[0].Time);
        Assert.Contains("王小明\n同意說話者 10 的提議\n說話者 10\n負責測試", renamed.PlainText);
        Assert.Equal("说话者 10", notes.Simplified().People[1].Name);

        // 待確認的連結：第幾個人的第幾條
        var links = ReviewLinks.Compute(notes);
        Assert.Equal(new[] { 0 }, links[NoteItemRef.Person(1, 0)]);
        Assert.Single(links);
        Assert.True(NoteSection.Person > NoteSection.Custom);
        Assert.Equal("person", NoteItemRef.Person(1, 0).SectionName);
    }

    [Fact]
    public void TimeAndDate()
    {
        foreach (var item in Items("util/time-string.json"))
            Assert.Equal(item.Str("text"), TimeFormat.String(Golden.Number(item.Get("seconds"))));
        foreach (var item in Items("util/time-parse.json"))
        {
            Assert.Equal(item.Str("clean"), TimeFormat.Clean(item.Str("text")!));
            var seconds = item.Get("seconds") is { ValueKind: JsonValueKind.Number } n ? n.GetDouble() : (double?)null;
            Assert.Equal(seconds, TimeFormat.Seconds(item.Str("text")!));
        }
        foreach (var item in Items("util/durations.json"))
        {
            var s = item.Get("seconds") is { ValueKind: JsonValueKind.Number } n ? n.GetInt32() : (int?)null;
            Assert.Equal(item.Str("zh"), TimeFormat.Duration(s, MeetingLanguage.Zh));
            Assert.Equal(item.Str("en"), TimeFormat.Duration(s, MeetingLanguage.En));
            Assert.Equal(item.Str("ja"), TimeFormat.Duration(s, MeetingLanguage.Ja));
        }
        foreach (var item in Items("util/subtitle.json"))
        {
            Assert.Equal(item.Str("srt"), TimeFormat.Subtitle(Golden.Number(item.Get("seconds")), ","));
            Assert.Equal(item.Str("vtt"), TimeFormat.Subtitle(Golden.Number(item.Get("seconds")), "."));
        }
        foreach (var item in Items("util/weekday.json"))
        {
            var date = item.Str("date")!;
            Assert.Equal(item.Str("zh"), DateText.Weekday(date, MeetingLanguage.Zh));
            Assert.Equal(item.Str("en"), DateText.Weekday(date, MeetingLanguage.En));
            Assert.Equal(item.Str("ja"), DateText.Weekday(date, MeetingLanguage.Ja));
            Assert.Equal(item.Strings("dateLine"), MeetingLanguages.All.Select(l => new ExportText(l).DateLine(date)).ToList());
        }
    }

    [Fact]
    public void ImportRulesMatchMac()
    {
        var today = DateText.Date(Golden.Fixtures.Str("today")!)!.Value;
        foreach (var item in Items("util/infer-date.json"))
        {
            var modified = item.Str("modified") is { } m ? DateText.Date(m) : null;
            Assert.Equal(item.Str("date"), ImportRules.InferDate(item.Str("filename")!, modified, today));
        }
        foreach (var item in Items("util/safe-extension.json"))
            Assert.Equal(item.Str("ext"), ImportRules.SafeExtension(item.Str("name")!));
        foreach (var item in Items("util/display-title.json"))
            Assert.Equal(item.Str("displayTitle"), new Meeting { Title = item.Str("title")!, SourceFilename = item.Str("sourceFilename")! }.DisplayTitle);
        foreach (var item in Items("util/participants.json"))
            Assert.Equal(item.Strings("list"), new Meeting { Participants = item.Str("text")! }.ParticipantList);
        foreach (var item in Items("util/default-speaker-names.json"))
            Assert.Equal(item.Bool("isDefault"), SpeakerNames.IsDefault(item.Str("name")!));
        // 頭像的字和釉色（M§58、design-windows §11.22）：Mac 的 PersonAvatar.initials、Color.person、Color.speaker
        static string[] Hexes((uint Light, uint Dark) c) => [c.Light.ToString("X6"), c.Dark.ToString("X6")];
        var avatars = Golden.ExpectedJson("util/avatars.json");
        foreach (var item in avatars.GetProperty("people").EnumerateArray())
        {
            var name = item.Str("name")!;
            Assert.True(item.Str("initials") == Avatars.Initials(name), $"「{name}」的頭像：預期 {item.Str("initials")}，實際 {Avatars.Initials(name)}");
            Assert.Equal(item.Strings("color"), Hexes(Avatars.Speaker(Avatars.PersonIndex(name))));
        }
        foreach (var item in avatars.GetProperty("speakers").EnumerateArray())
            Assert.Equal(item.Strings("color"), Hexes(Avatars.Speaker((int)item.Long("idx")!)));
        foreach (var item in Items("util/transcript-import.json"))
        {
            var input = Golden.Fixtures.GetProperty("transcriptImports").EnumerateArray().First(x => x.Str("ext") == item.Str("ext")).Str("text")!;
            var parsed = TranscriptImporter.Parse(input, item.Str("ext")!);
            var expected = item.GetProperty("segments").EnumerateArray().ToList();
            Assert.Equal(expected.Count, parsed.Count);
            for (var i = 0; i < expected.Count; i++)
            {
                Assert.Equal(Golden.Number(expected[i].Get("start")), parsed[i].Start, 9);
                Assert.Equal(Golden.Number(expected[i].Get("end")), parsed[i].End, 9);
                Assert.Equal(expected[i].Str("text"), parsed[i].Text);
            }
        }
    }

    [Fact]
    public void Voiceprints()
    {
        foreach (var item in Items("util/similarity.json"))
        {
            var a = item.GetProperty("a").EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
            var b = item.GetProperty("b").EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
            Assert.Equal(Golden.Number(item.Get("similarity")), Voiceprint.Similarity(a, b), 12);
        }
        var data = Items("util/voiceprint-data.json").First();
        var vector = data.GetProperty("vector").EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
        Assert.Equal(data.Str("base64"), Convert.ToBase64String(Voiceprint.Data(vector)));
        Assert.Equal(vector, Voiceprint.Vector(Convert.FromBase64String(data.Str("base64")!)));
    }

    /// <summary>提問的回答解析（M§21.8）：缺欄位用預設值，只有沒有 answer 才失敗，跟 Mac 的 util/answer-decode.json 逐字比</summary>
    [Fact]
    public void DecodeAnswerLeniently()
    {
        var expected = Golden.ExpectedJson("util/answer-decode.json").EnumerateArray().ToList();
        var cases = Golden.Fixtures.GetProperty("answerDecodeCases").EnumerateArray().ToList();
        Assert.Equal(expected.Count, cases.Count);
        for (var i = 0; i < cases.Count; i++)
        {
            var decoded = AskPrompt.Answer.Decode(cases[i].GetRawText());
            if (expected[i].ValueKind == System.Text.Json.JsonValueKind.Null) Assert.True(decoded is null, $"answerDecodeCases[{i}]");
            else Assert.Equal(expected[i].GetString(), decoded?.JsonString());
        }
    }

    [Fact]
    public void ValidateModelOutput()
    {
        var expected = Golden.ExpectedJson("util/validate-answer.json");
        var source = Golden.Fixtures.GetProperty("validateAnswers");
        var raw = AskPrompt.Answer.Decode(source.GetProperty("answer").GetRawText())!;
        var ids = source.GetProperty("meetingIds").EnumerateArray().Select(x => x.GetInt64()).ToHashSet();
        Assert.Equal(expected.Str("single"), AskPrompt.Validate(raw, null).JsonString());
        Assert.Equal(expected.Str("all"), AskPrompt.Validate(raw, ids).JsonString());

        var zh = Golden.Meeting("zh");
        var names = zh.SpeakerTable;
        var unnamed = names.Keys.Order().Where(i => SpeakerNames.IsDefault(names[i])).ToList();
        var naming = new SpeakerNaming.Context(MeetingLanguage.Zh, "", "", [], [], [], unnamed, i => names.GetValueOrDefault(i, ""), []);
        var suggestions = Golden.Fixtures.GetProperty("validateNames").EnumerateArray()
            .Select(s => new SpeakerNaming.Suggestion((int)s.Long("speaker")!, s.Str("name")!, s.Str("reason")!, s.Str("time")!));
        var valid = SpeakerNaming.Validate(suggestions, naming);
        var expectedNames = Items("util/validate-names.json").ToList();
        Assert.Equal(expectedNames.Count, valid.Count);
        for (var i = 0; i < valid.Count; i++)
        {
            Assert.Equal(expectedNames[i].Long("speaker"), valid[i].Speaker);
            Assert.Equal(expectedNames[i].Str("name"), valid[i].Name);
            Assert.Equal(expectedNames[i].Str("reason"), valid[i].Reason);
            Assert.Equal(expectedNames[i].Str("time"), valid[i].Time);
        }

        var context = new TranscriptCorrection.Context(MeetingLanguage.Zh, "", [], [], [], zh.Segments.Select(s => (s.Text, (string?)null)).ToList());
        var corrections = Golden.Fixtures.GetProperty("validateCorrections").EnumerateArray()
            .Select(c => new CorrectionSuggestion((int)c.Long("segment")!, c.Str("original")!, c.Str("suggestion")!, c.Str("reason")!));
        var validCorrections = TranscriptCorrection.Validate(corrections, context, 0, 4);
        var expectedCorrections = Items("util/validate-corrections.json").ToList();
        Assert.Equal(expectedCorrections.Count, validCorrections.Count);
        for (var i = 0; i < validCorrections.Count; i++)
        {
            var e = expectedCorrections[i];
            var s = validCorrections[i];
            Assert.Equal(e.Long("segment"), s.Segment);
            Assert.Equal(e.Str("original"), s.Original);
            Assert.Equal(e.Str("suggestion"), s.Suggestion);
            var applied = TranscriptCorrection.Apply(s.Original, s.Suggestion, zh.Segments[s.Segment].Text);
            Assert.Equal(e.Str("applied"), applied);
            Assert.Equal(e.Str("reverted"), applied is null ? null : TranscriptCorrection.Revert(s.Original, s.Suggestion, applied));
        }

        // 精簡逐字稿的驗證（R96、M§70）：輸入同 Mac 的 GoldenDump（去頭尾空白、重複的留第一個、跟原文一樣的丟、空字串留、比原文長太多的丟、範圍外的丟）
        var clean = new TranscriptCleanup.Context(MeetingLanguage.Zh, zh.Segments.Select(s => s.Text).ToList());
        var first = zh.Segments[0].Text;
        TranscriptCleanup.Line[] cleanRaw =
        [
            new(0, "  " + SwiftText.Prefix(first, SwiftText.Count(first) - 1) + " "), new(0, "重複的第二個"), new(1, zh.Segments[1].Text),
            new(2, ""), new(3, zh.Segments[3].Text + new string('補', 40)), new(9, "範圍外"),
        ];
        var validClean = TranscriptCleanup.Validate(cleanRaw, clean, 0, 4);
        var expectedClean = Items("util/validate-clean.json").ToList();
        Assert.Equal(expectedClean.Count, validClean.Count);
        for (var i = 0; i < validClean.Count; i++)
        {
            Assert.Equal(expectedClean[i].Long("segment"), validClean[i].Segment);
            Assert.Equal(expectedClean[i].Str("text"), validClean[i].Text);
        }

        // 精簡只能刪字、補標點（GitHub #42，輸入同 Mac 的 GoldenDump）：照抄的行首編號拿掉；加了原文沒有的字就丟（說話者的名字、只換一個字的都算）
        string Shorter(int n) => SwiftText.Prefix(zh.Segments[n].Text, SwiftText.Count(zh.Segments[n].Text) - 1);
        TranscriptCleanup.Line[] addedRaw =
        [
            new(0, "[0] " + Shorter(0)), new(1, "[1]\u3000" + zh.Segments[1].Text), new(2, "王小明：" + Shorter(2)), new(3, Shorter(3).Replace("沒變", "不變")),
        ];
        var validAdded = TranscriptCleanup.Validate(addedRaw, clean, 0, 4);
        var expectedAdded = Items("util/validate-clean-added.json").ToList();
        Assert.Equal(expectedAdded.Count, validAdded.Count);
        for (var n = 0; n < validAdded.Count; n++)
        {
            Assert.Equal(expectedAdded[n].Long("segment"), validAdded[n].Segment);
            Assert.Equal(expectedAdded[n].Str("text"), validAdded[n].Text);
        }

        // 簡體的會議（存的是簡體）模型照繁體寫回來：只差字形不算加字；真的加了字、只換字形沒精簡的照樣不用（R71，同 Mac 的 testValidateIgnoresScriptDifference）
        var simplified = new TranscriptCleanup.Context(MeetingLanguage.Zh, ["嗯，我们讨论一下这个问题", "那个，预算大概一百万", "我们讨论一下这个问题"], Simplified: true);
        var validScript = TranscriptCleanup.Validate([new(0, "我們討論一下這個問題"), new(1, "預算大概不到一百萬"), new(2, "我們討論一下這個問題")], simplified, 0, 3);
        Assert.Equal([0], validScript.Select(l => l.Segment));
        // 繁體的會議照字比：「週」改成「周」也是改字
        var traditional = new TranscriptCleanup.Context(MeetingLanguage.Zh, ["那個，下週一再看"]);
        Assert.Empty(TranscriptCleanup.Validate([new(0, "下周一再看")], traditional, 0, 1));
        // 「加了幾個字」的算法：每一組照 Mac 算出來的數字
        var pairs = Items("util/clean-added.json").ToList();
        Assert.Equal(14, pairs.Count);
        Assert.All(pairs, p => Assert.Equal(p.Long("added"), TranscriptCleanup.AddedCount(p.Str("cleaned")!, p.Str("original")!)));
        // 原文本來就是「名字：」開頭的不動；英文的冒號、預設的說話者名字；已經存下來的整份一起處理（兩種寫法的名字都試）
        Assert.Equal("王小明：我先說", TranscriptCleanup.StripEcho("王小明：我先說", "王小明", "王小明：我先說一下"));
        Assert.Equal("Let's start.", TranscriptCleanup.StripEcho("Speaker 1: Let's start.", "Speaker 1", "Um, let's start."));
        Assert.Equal("[重點] 先看時程", TranscriptCleanup.StripEcho("[重點] 先看時程", null, "嗯，[重點] 先看時程"));
        Assert.Equal("劉先生說的對", TranscriptCleanup.StripEcho("劉先生說的對", "劉先生", "嗯，劉先生說的對"));
        var stored = new Dictionary<long, string> { [1] = "刘先生：先看时程", [2] = "", [3] = "沒有說話者：照舊" };
        var stripped = TranscriptCleanup.StripEchoes(stored, [(1L, "嗯，先看時程", (IReadOnlyList<string>)["劉先生", "刘先生"]), (2L, "嗯。", (IReadOnlyList<string>)["劉先生", "刘先生"])]);
        Assert.Equal(["先看时程", "", "沒有說話者：照舊"], [stripped[1], stripped[2], stripped[3]]);
    }

    /// <summary>一次貼上好幾個詞彙（R94.1、M§68）：分隔、去空白、去重複同 Mac 的 GlossaryInput.split</summary>
    [Fact]
    public void GlossarySplitMatchesMac()
    {
        var expected = Items("util/glossary-split.json").ToList();
        Assert.NotEmpty(expected);
        foreach (var e in expected)
            Assert.Equal(e.Strings("terms") ?? [], GlossaryInput.Split(e.Str("input")!));
    }

    /// <summary>轉錄時詞彙的順序（R124、M§98.1）：分層、幾場出現過、英數字的邊界、只轉 ASCII 的大小寫同 Mac 的 GlossaryOrder</summary>
    [Fact]
    public void GlossaryOrderMatchesMac()
    {
        var expected = Items("util/glossary-order.json").ToList();
        Assert.NotEmpty(expected);
        foreach (var e in expected)
        {
            var context = new GlossaryContext(e.Str("meeting") ?? "", e.Strings("folder") ?? [], e.Strings("recent") ?? []);
            // 群組（M§100.2）：只有新的情況有
            List<IReadOnlyList<long>>? groups = e.Get("groups") is { ValueKind: JsonValueKind.Array } g
                ? [.. g.EnumerateArray().Select(a => (IReadOnlyList<long>)[.. a.EnumerateArray().Select(x => x.GetInt64())])] : null;
            var ranked = GlossaryOrder.Rank(e.Strings("terms") ?? [], context, groups);
            Assert.Equal(e.Strings("ranked") ?? [], ranked.Terms);
            Assert.Equal(e.Long("related"), ranked.Related);
        }
    }

    /// <summary>詞彙表的檔案（R117、M§91）：匯入的分法、匯出的格式、文字編碼同 Mac 的 GlossaryFile</summary>
    [Fact]
    public void GlossaryFileMatchesMac()
    {
        var expected = Golden.ExpectedJson("util/glossary-file.json");
        var parse = expected.GetProperty("parse").EnumerateArray().ToList();
        Assert.NotEmpty(parse);
        foreach (var e in parse)
            Assert.Equal(e.Strings("terms") ?? [], GlossaryFile.TermsFromFile(e.Str("input")!));
        foreach (var e in expected.GetProperty("export").EnumerateArray())
            Assert.Equal(e.Str("text"), GlossaryFile.Export(e.Strings("terms") ?? []));
        foreach (var e in expected.GetProperty("decode").EnumerateArray())
            Assert.Equal(e.Str("text"), GlossaryFile.Decode(Convert.FromBase64String(e.Str("base64")!)));
    }
}

/// <summary>翻譯表（design-windows §11.4）：直接讀 Mac 的 Localizable.xcstrings</summary>
public sealed class StringsTests
{
    [Fact]
    public void ReadsMacTableWithPlurals()
    {
        var path = Path.Combine(Golden.Root, "..", "..", "Resources", "Localizable.xcstrings");
        var (table, plurals) = Shiyin.Localization.L.ReadXcstrings(File.ReadAllText(path));
        Assert.Equal("## What happened", table["## 問題描述"]);
        Assert.Equal(("%lld person", "%lld people"), plurals["%lld 人"]);
        try
        {
            Shiyin.Localization.L.Use(table, plurals);
            Assert.Equal("1 person", Shiyin.Localization.L.F("%lld 人", 1));
            Assert.Equal("3 people", Shiyin.Localization.L.F("%lld 人", 3));
            Assert.Equal("找不到的鍵", Shiyin.Localization.L.T("找不到的鍵"));
        }
        finally { Shiyin.Localization.L.Use(null); }
        Assert.Equal("3 人", Shiyin.Localization.L.F("%lld 人", 3));
    }

    /// <summary>「編輯會議資訊」的與會者預先帶入說話者（GitHub #50）：同 Mac 的 testParticipantsWithSpeakers</summary>
    [Fact]
    public void ParticipantsWithSpeakers()
    {
        var m = new Meeting { MeetingDate = "2026-12-07", SourceFilename = "a.m4a" };
        Assert.Equal("劉家豪、趙文華", m.ParticipantsWithSpeakers(["劉家豪", "說話者 2", "说话者 3", "Speaker 4", "趙文華"], "、"));
        m.Participants = "Amy, 劉家豪";
        Assert.Equal("Amy、劉家豪、趙文華", m.ParticipantsWithSpeakers(["amy", "劉家豪", "趙文華"], "、"));
        Assert.Equal("Amy, 劉家豪", m.ParticipantsWithSpeakers(["AMY", "說話者 1"], "、"));
        Assert.Equal("Amy, 劉家豪", m.ParticipantsWithSpeakers([], ", "));
    }

    /// <summary>段落的「拷貝這一段」（R155、GitHub #53）：同 Mac 的 testSectionCopyText</summary>
    [Fact]
    public void SectionCopyText()
    {
        Assert.Equal("第一條\n第二條", MeetingNotes.CopyText([new MeetingNotes.Item("第一條", "00:05"), new MeetingNotes.Item("第二條")]));
        Assert.Equal("張志明\t後端介面\t下週三\n\t補文件\t",
            MeetingNotes.CopyText([new MeetingNotes.ActionItem("張志明", "後端介面", "下週三", "00:12"), new MeetingNotes.ActionItem("", "補文件", "")]));
        Assert.Equal("時程\n目標 10/21\n\n部署",
            MeetingNotes.CopyText([new MeetingNotes.Topic("時程", "00:00", [new MeetingNotes.Item("目標 10/21")]), new MeetingNotes.Topic("部署", "00:04", [])]));
    }

    /// <summary>辨識模型回的文字：拿掉標籤；沒有字的（雜訊有時只回一個句號）不算一句</summary>
    [Fact]
    public void SpeechTextNeedsWords()
    {
        Assert.Equal("今天的會議。", SpeechText.Words("<|zh|><|NEUTRAL|><|Speech|><|withitn|>今天的會議。 "));
        Assert.Equal("30", SpeechText.Words(" 30"));
        foreach (var text in new[] { "", " ", "。", ".", "<|nospeech|><|Event_UNK|>。", "…？！" }) Assert.Equal("", SpeechText.Words(text));
        foreach (var text in new[] { "嗯。", "はい。", "네.", "OK" }) Assert.Equal(text, SpeechText.Words(text));
    }

    /// <summary>待確認只有確認、略過時送出後的提示（GitHub #52）：同 Mac 的 testReviewResolvedNotice</summary>
    [Fact]
    public void ReviewResolvedNotice()
    {
        Assert.Null(Shiyin.Services.AppController.ResolvedNotice(0, 0));
        Assert.Equal("已確認 2 題，會議紀錄不用修改", Shiyin.Services.AppController.ResolvedNotice(2, 0));
        Assert.Equal("已略過 3 題，會議紀錄不用修改", Shiyin.Services.AppController.ResolvedNotice(0, 3));
        Assert.Equal("已確認 1 題、略過 4 題，會議紀錄不用修改", Shiyin.Services.AppController.ResolvedNotice(1, 4));
        Assert.Equal("已處理 3 題；回答「不是」的 1 題沒有填正確答案，會議紀錄沒有修改", Shiyin.Services.AppController.ResolvedNotice(1, 2, 1));
    }
}
