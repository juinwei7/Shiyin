using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services;
using Shiyin.Services.Capture;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 錄音中提問（R154、M§129.3，同 Mac 的 LiveAskTests）：送出的即時逐字稿、不能問的原因、出處對到哪一句、存成 scope live、system 的規則。
/// 提示詞本身由標準答案比（prompts/&lt;語言&gt;/ask-live-*.txt，PromptTests.LiveAskPrompts）
/// </summary>
public sealed class LiveAskTests : IDisposable
{
    readonly TempHome home = new();
    readonly AppDatabase db;

    public LiveAskTests()
    {
        var paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        db = new AppDatabase(paths.Database, paths.Backups);
    }

    public void Dispose()
    {
        db.Dispose();
        home.Dispose();
    }

    sealed class MemoryKeys : Shiyin.LLM.IKeyStore
    {
        public string? Read(string account) => null;
        public bool Exists(string account) => false;
    }

    sealed class NoTools : Shiyin.LLM.IToolLocator
    {
        public Shiyin.LLM.ToolCommand? Find(string name) => null;
    }

    /// <summary>即時逐字稿：[時間] 內容，沒有說話者；前後空白去掉、空的句子不送；一小時以上寫 h:mm:ss</summary>
    [Fact]
    public void LiveLines()
    {
        Assert.Equal(["[00:00] 大家好。", "[00:59] 上線日期先訂在下週三。", "[1:02:05] Redis 再確認。"],
            AskPrompt.LiveLines([(0.4, "大家好。"), (59.96, "  上線日期先訂在下週三。 "), (75, "   "), (3725.7, "Redis 再確認。")]));
        Assert.Equal(["[00:05] 我們先看預算"], AskService.LiveTranscript([new Recorder.LiveLine(5.4, 7, " 我們先看預算 "), new Recorder.LiveLine(9, 10, "  ")]));
    }

    /// <summary>不能問的三種原因（R154.3）：即時逐字稿關著（沒有句子）、整理工具、還沒說話；順序照 M§129.1</summary>
    [Fact]
    public void UnavailableReasons()
    {
        const string provider = "還沒設定整理工具";
        Assert.Equal("即時逐字稿關著，錄完才能提問", AskService.LiveUnavailableReason(false, false, provider));
        Assert.Equal("即時逐字稿關著，錄完才能提問", AskService.LiveUnavailableReason(false, false, null));
        Assert.Equal(provider, AskService.LiveUnavailableReason(true, false, provider));
        Assert.Equal("開始說話後才能提問", AskService.LiveUnavailableReason(true, false, null));
        Assert.Equal(provider, AskService.LiveUnavailableReason(true, true, provider));
        Assert.Null(AskService.LiveUnavailableReason(true, true, null));
        // 錄音中才在設定裡關掉：已經有的句子照樣能問
        Assert.Null(AskService.LiveUnavailableReason(false, true, null));
        // 接在設定上：即時逐字稿關著；整理工具「不整理」
        AskService Ask(Dictionary<string, string> values) =>
            new(db, AppSettings.InMemory(values), new Shiyin.LLM.LLMClient(new MemoryKeys(), new NoTools(), new Shiyin.LLM.ProcessRunner(), new HttpClient()));
        Assert.Equal("即時逐字稿關著，錄完才能提問", Ask(new() { ["llmProvider"] = "none", ["liveTranscription"] = "NO" }).LiveUnavailableReason(false));
        var off = Ask(new() { ["llmProvider"] = "none" });
        Assert.NotNull(off.UnavailableReason);
        Assert.Equal(off.UnavailableReason, off.LiveUnavailableReason(false));
        Assert.Equal(off.UnavailableReason, off.LiveUnavailableReason(true));
    }

    /// <summary>出處的時間點對到哪一句（R154.2）：畫面上的時間剛好是它的優先、再來是落在 start～end、都沒有就最接近的</summary>
    [Fact]
    public void CitationLine()
    {
        (double, double)[] lines = [(10.2, 12.7), (12.7, 15.0), (20.0, 25.0)];
        Assert.Equal(1, AskPrompt.LiveLineIndex(lines, 12));     // 畫面上 B 寫 00:12（A 的 end 也過了 12 秒）
        Assert.Equal(0, AskPrompt.LiveLineIndex(lines, 10));
        Assert.Equal(0, AskPrompt.LiveLineIndex(lines, 11));     // 落在 A 裡
        Assert.Equal(1, AskPrompt.LiveLineIndex(lines, 17));     // B 結束 2 秒、C 開始還有 3 秒
        Assert.Equal(2, AskPrompt.LiveLineIndex(lines, 100));
        Assert.Equal(0, AskPrompt.LiveLineIndex(lines, 0));
        Assert.Equal(-1, AskPrompt.LiveLineIndex([], 5));
    }

    /// <summary>存成 scope live（R154.4）：同一張表、同一場；會議頁照時間列出全部，錄音中問的是 live；問所有會議的紀錄不混進來</summary>
    [Fact]
    public void LiveScopeStored()
    {
        var id = db.InsertMeeting(new Meeting { SourceFilename = "錄音" }, null).Id!.Value;
        const string answer = """{"answer":"下週三","citations":[{"quote":"上線日期先訂在下週三","time":"00:59"}],"found":true,"points":[]}""";
        db.SaveQuestion(new QuestionRecord { MeetingId = id, Scope = AskPrompt.LiveScope, Question = "上線日期？", Answer = answer, Provider = "anthropic" });
        db.SaveQuestion(new QuestionRecord { MeetingId = id, Question = "誰負責？", Answer = answer, Provider = "anthropic" });
        var all = db.Questions(id);
        Assert.Equal(["上線日期？", "誰負責？"], all.Select(q => q.Question));
        Assert.Equal(["live", ""], all.Select(q => q.Scope));
        Assert.Equal(["上線日期？"], all.Where(q => q.IsLive).Select(q => q.Question));
        Assert.Equal("00:59", all[0].Decoded?.Citations.First().Time);
        Assert.Empty(db.Questions(null));
    }

    /// <summary>錄音中提問的 system：單場的規則 2～6 原樣、多一條規則 7；參考文件的規則接在後面（Windows 沒有畫面那一條）</summary>
    [Fact]
    public void LiveSystemRules()
    {
        var system = AskPrompt.LiveSystem(MeetingLanguage.Zh, documents: true);
        Assert.Contains("\n7. 逐字稿是會議進行中的即時辨識", system);
        // AI 的建議那三條（8～10，R162），參考文件接在後面；Windows 沒有畫面那一條
        Assert.Contains("\n8. 使用者請你出主意", system);
        Assert.Contains("\n10. 追問要求換個角度", system);
        Assert.Contains("\n11. 「會議參考資料」", system);
        Assert.DoesNotContain("\n12. ", system);
        var single = AskPrompt.MeetingSystem(MeetingLanguage.Zh);
        foreach (var rule in new[] { "2.", "3.", "4.", "5.", "6." })
        {
            static string? Line(string text, string rule) => text.Split('\n').FirstOrDefault(l => l.StartsWith(rule, StringComparison.Ordinal));
            Assert.Equal(Line(single, rule), Line(system, rule));
        }
        // 原本單場、跨會議的提示詞沒有這一條
        Assert.DoesNotContain("即時辨識", AskPrompt.MeetingSystem(MeetingLanguage.Zh, documents: true));
        Assert.DoesNotContain("即時辨識", AskPrompt.AllSystem(MeetingLanguage.Zh));
    }
}
