using System.Text.Json;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Notes;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 提問邊產生邊顯示（M§136、design-windows §11.83）：讀到一半的回答、追問帶建議（跟 Mac 共用 shared/fixtures/ask-stream.json）、
/// 一半的 JSON、claude stream-json 的一行、節流、拷貝的純文字、常用的問題
/// </summary>
public sealed class AskStreamTests
{
    static JsonElement Fixture() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(Golden.Root, "..", "fixtures", "ask-stream.json"))).RootElement.Clone();

    [Fact]
    public void PartialAnswersMatchFixture()
    {
        foreach (var item in Fixture().GetProperty("partialAnswers").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString();
            IReadOnlySet<long>? ids = item.TryGetProperty("meetingIds", out var list) ? list.EnumerateArray().Select(x => x.GetInt64()).ToHashSet() : null;
            var got = AskPrompt.PartialAnswer(item.GetProperty("input").GetString()!, ids);
            var want = item.GetProperty("expected");
            if (want.ValueKind == JsonValueKind.Null)
            {
                Assert.True(got is null, name);
                continue;
            }
            Assert.True(got is not null, name);
            Assert.Equal(want.GetProperty("answer").GetString(), got!.Text);
            Assert.Equal(want.GetProperty("found").GetBoolean(), got.Found);
            var points = want.GetProperty("points").EnumerateArray().ToList();
            Assert.Equal(points.Select(p => p.GetProperty("text").GetString()), got.Points!.Select(p => p.Text));
            Assert.Equal(points.Select(p => string.Join(",", p.GetProperty("sources").EnumerateArray().Select(n => n.GetInt32()))),
                got.Points!.Select(p => string.Join(",", p.Sources)));
            Assert.Equal(want.GetProperty("suggestions").EnumerateArray().Select(s => s.GetString()), got.Suggestions!);
            var citations = want.GetProperty("citations").EnumerateArray().ToList();
            Assert.Equal(citations.Select(c => c.GetProperty("time").GetString()), got.Citations.Select(c => c.Time));
            Assert.Equal(citations.Select(c => c.GetProperty("quote").GetString()), got.Citations.Select(c => c.Quote));
            Assert.Equal(citations.Select(c => c.TryGetProperty("meetingId", out var m) ? m.GetInt64() : (long?)null), got.Citations.Select(c => c.MeetingId));
        }
    }

    /// <summary>追問帶進提示詞的上一個回答（R162.3）：建議也帶，三種語言的開頭</summary>
    [Fact]
    public void HistoryTextMatchesFixture()
    {
        foreach (var item in Fixture().GetProperty("historyText").EnumerateArray())
        {
            var answer = AskPrompt.Answer.Decode(item.GetProperty("answer").GetRawText())!;
            var language = item.GetProperty("language").GetString() switch { "en" => MeetingLanguage.En, "ja" => MeetingLanguage.Ja, _ => MeetingLanguage.Zh };
            Assert.Equal(item.GetProperty("expected").GetString(), AskPrompt.HistoryText(answer, language));
        }
    }

    /// <summary>一半的 JSON 本身（同 Mac）：沒結束的物件標 __partial、結尾還在寫的數字和字面值不算、代理對寫完才放</summary>
    [Fact]
    public void PartialJsonValues()
    {
        var obj = (Dictionary<string, object?>)PartialJson.Parse("""{"a": [1, 2, {"b": "x"}, {"c": "y""")!;
        var list = (List<object?>)obj["a"]!;
        Assert.Equal(4, list.Count);
        Assert.Equal(1L, list[0]);
        Assert.False(((Dictionary<string, object?>)list[2]!).ContainsKey(PartialJson.PartialKey));
        Assert.True(((Dictionary<string, object?>)list[3]!).ContainsKey(PartialJson.PartialKey));
        Assert.Equal("y", ((Dictionary<string, object?>)list[3]!)["c"]);
        Assert.True(obj.ContainsKey(PartialJson.PartialKey));
        var numbers = (Dictionary<string, object?>)PartialJson.Parse("""{"n": [1, 12""")!;
        Assert.Equal([1L], ((List<object?>)numbers["n"]!).OfType<long>());
        var full = (Dictionary<string, object?>)PartialJson.Parse("""{"ok": true, "n": null, "x": 1.5}""")!;
        Assert.False(full.ContainsKey(PartialJson.PartialKey));
        Assert.Equal(true, full["ok"]);
        Assert.Equal(1.5, full["x"]);
        Assert.Equal("😀", ((Dictionary<string, object?>)PartialJson.Parse("""{"e": "😀""")!)["e"]);
        Assert.Equal("a", ((Dictionary<string, object?>)PartialJson.Parse("""{"e": "a\ud83d""")!)["e"]);
        Assert.Null(PartialJson.Parse("還沒有大括號"));
    }

    /// <summary>claude 的 stream-json（同 Mac 的 testClaudePartialDelta：claude 2.1.311 實測的樣子）</summary>
    [Fact]
    public void ClaudePartialDelta()
    {
        Assert.Equal((true, ""), ClaudeCli.PartialDelta("""{"type":"stream_event","event":{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"t","name":"StructuredOutput","input":{}}}}"""));
        Assert.Equal((false, "{\"answer\": \"陽光"), ClaudeCli.PartialDelta("""{"type":"stream_event","event":{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"answer\": \"陽光"}}}"""));
        Assert.Null(ClaudeCli.PartialDelta("""{"type":"stream_event","event":{"type":"content_block_start","content_block":{"type":"thinking","thinking":""}}}"""));
        Assert.Null(ClaudeCli.PartialDelta("""{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"thinking_delta","thinking":""}}}"""));
        Assert.Null(ClaudeCli.PartialDelta("""{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"input_json_delta","partial_json":""}}}"""));
        Assert.Null(ClaudeCli.PartialDelta("""{"type":"result","subtype":"success","structured_output":{}}"""));
        Assert.Null(ClaudeCli.PartialDelta("not json"));
    }

    /// <summary>使用者在等的請求（M§136.2，同 Mac）：提問、測試整理工具是；背景的整理不是</summary>
    [Fact]
    public void UserWaiting()
    {
        Assert.True(new LLMUse(1, "ask").UserWaiting);
        Assert.True(new LLMUse(null, "test").UserWaiting);
        foreach (var purpose in new[] { "summarize", "draft", "revise", "review", "people", "correct", "names", "cleanup" })
            Assert.False(new LLMUse(1, purpose).UserWaiting, purpose);
    }

    /// <summary>Claude Code 怎麼加快（同 Mac 的 testClaudeEffort）：使用者在等時加 --effort low，模型照設定；錯誤提到 effort 時拿掉再試一次</summary>
    [Fact]
    public void ClaudeEffort()
    {
        var waiting = ClaudeCli.Arguments("s", "{}", "", true, ClaudeCli.WaitingEffort);
        Assert.Equal(["--effort", "low"], waiting[^2..]);
        Assert.Contains("--include-partial-messages", waiting);
        var background = ClaudeCli.Arguments("s", "{}", "opus", false, null);
        Assert.DoesNotContain("--effort", background);
        Assert.Equal(["--model", "opus"], background[^2..]);
        Assert.True(ClaudeCli.MentionsEffort("error: unknown option '--effort'"));
        Assert.False(ClaudeCli.MentionsEffort("error: unknown option '--json-schema'"));
        Assert.False(ClaudeCli.MentionsEffort("Not logged in"));
        Assert.False(ClaudeCli.MentionsEffort("Unknown --effort value \"low\" for this model, using the default effort\nAPI Error: Connection error"));
    }

    /// <summary>節流（M§136.1）：短時間內很多次只交出少數幾次，最後一次一定是最新的；Close 之後不再交出去</summary>
    [Fact]
    public async Task ThrottleDeliversLatest()
    {
        var received = new List<string>();
        var throttle = new StreamThrottle(text => { lock (received) received.Add(text); });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 1; i <= 50; i++)
        {
            throttle.Update($"v{i}");
            await Task.Delay(2);
        }
        // 次數上限照實際花的時間算（同 Mac：CI 的機器慢時固定的上限不準）
        var limit = (int)(watch.Elapsed / StreamThrottle.Interval) + 2;
        await Task.Delay(StreamThrottle.Interval * 4);
        lock (received)
        {
            Assert.Equal("v50", received[^1]);
            Assert.True(received.Count <= limit && received.Count < 50, $"{received.Count} 次（上限 {limit}）");
        }
        throttle.Close();
        throttle.Update("after");
        await Task.Delay(300);
        lock (received) Assert.Equal("v50", received[^1]);
    }

    /// <summary>handler 很慢（虛擬機上解析長回答、排進畫面）時：同一時間只有一個 handler，照順序，最後交出去的是最新的（2026-12-15 code review）</summary>
    [Fact]
    public async Task ThrottleRunsOneHandlerAtATime()
    {
        var received = new List<string>();
        int running = 0, most = 0;
        var throttle = new StreamThrottle(text =>
        {
            var now = Interlocked.Increment(ref running);
            lock (received) { most = Math.Max(most, now); received.Add(text); }
            Thread.Sleep(250);
            Interlocked.Decrement(ref running);
        });
        for (var i = 1; i <= 40; i++)
        {
            throttle.Update($"v{i}");
            await Task.Delay(20);
        }
        await Task.Delay(StreamThrottle.Interval * 2 + TimeSpan.FromMilliseconds(800));
        lock (received)
        {
            Assert.Equal(1, most);
            Assert.Equal("v40", received[^1]);
            // 照順序：數字只會變大
            var numbers = received.Select(r => int.Parse(r[1..])).ToList();
            Assert.Equal(numbers.OrderBy(n => n), numbers);
        }
        throttle.Close();
    }

    /// <summary>跨會議、範圍是「目前的資料夾」的回答記下資料夾（同 Mac 的 testAnswerKeepsFolder）</summary>
    [Fact]
    public void AnswerKeepsFolder()
    {
        var json = new AskPrompt.Answer("好", true, [], Folder: 7).JsonString();
        Assert.Contains("\"folder\":7", json);
        Assert.Equal(7, AskPrompt.Answer.Decode(json)!.Folder);
        Assert.Null(AskPrompt.Answer.Decode("""{"answer":"好","found":true,"citations":[]}""")!.Folder);
    }

    /// <summary>拷貝回答的純文字（R161.5，同 Mac 的 testPlainText）</summary>
    [Fact]
    public void PlainText()
    {
        var answer = new AskPrompt.Answer("**小王**負責。", true, [new(7, "00:05", "我來寫"), new(8, "1:02:03", "週三")],
            Points: [new("範本", [1]), new("週三", [])], Suggestions: ["可以先問小王"]);
        var content = new AskAnswerContent(answer, id => id == 7 ? "週會" : "月會", id => id == 7 ? "2026-12-01" : "");
        Assert.Equal("小王負責。\n\n重點\n• 範本 ①\n• 週三\n\nAI 的建議\n• 可以先問小王\n\n來源\n週會（2026-12-01）\n① 00:05 我來寫\n月會\n② 1:02:03 週三",
            content.PlainText);
        Assert.Equal("沒提到", new AskAnswerContent(new AskPrompt.Answer("沒提到", false, []), null).PlainText);
    }

    /// <summary>停止過的寫 stopped: true、建議跟著存；舊的存檔沒有這兩個（同 Mac）</summary>
    [Fact]
    public void StoppedAndSuggestionsRoundTrip()
    {
        var json = (new AskPrompt.Answer("到一半", true, [], Suggestions: ["建議"]) with { Stopped = true }).JsonString();
        Assert.Equal("""{"answer":"到一半","citations":[],"found":true,"stopped":true,"suggestions":["建議"]}""", json);
        var old = AskPrompt.Answer.Decode("""{"answer":"舊的","found":true,"citations":[],"stopped":false}""")!;
        Assert.False(old.Stopped);
        Assert.Null(old.Suggestions);
    }

    /// <summary>錄音中的常用問題（R162.4）：四個，名字和送出的問題都不是空的</summary>
    [Fact]
    public void QuickQuestions()
    {
        Assert.Equal(4, AskService.QuickQuestions.Count);
        Assert.All(AskService.QuickQuestions, q => Assert.True(q.Label.Length > 0 && q.Question.Length > q.Label.Length));
    }
}
