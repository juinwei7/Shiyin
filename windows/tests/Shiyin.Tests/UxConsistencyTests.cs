using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>
/// 介面一致性第一批（R160、M§135、design-windows §11.82）的純邏輯：重新命名說話者的「儲存」和說明、提問頁的例子、
/// 用詞修正按之前的處數（跟真的取代同一套規則）
/// </summary>
public sealed class UxConsistencyTests : IDisposable
{
    readonly TempHome home = new();
    readonly AppDatabase db;

    public UxConsistencyTests()
    {
        db = new AppDatabase(Path.Combine(home.Path, "shiyin.sqlite"));
        db.SeedTemplates();
    }

    public void Dispose()
    {
        db.Dispose();
        home.Dispose();
    }

    [Fact]
    public void SpeakerRenameSavesOnlyRealChanges()
    {
        // R160.2：空白、沒改不能存；名字一樣但「用這段聲音認得他」改了可以（R130.2），勾選沒顯示時不算
        Assert.False(Renaming.CanSaveSpeaker("王小明", "  ", learnShown: true, learn: true, previousLearn: true));
        Assert.False(Renaming.CanSaveSpeaker("王小明", " 王小明 ", learnShown: true, learn: true, previousLearn: true));
        Assert.True(Renaming.CanSaveSpeaker("王小明", "王大明", learnShown: true, learn: true, previousLearn: true));
        Assert.True(Renaming.CanSaveSpeaker("王小明", "王小明", learnShown: true, learn: false, previousLearn: true));
        Assert.False(Renaming.CanSaveSpeaker("王小明", "王小明", learnShown: false, learn: false, previousLearn: true));
        Assert.True(Renaming.CanSaveSpeaker("說話者 1", "陳美玲", learnShown: false, learn: true, previousLearn: null));
    }

    [Fact]
    public void SpeakerRenamePeopleSuggestionsFilterAndSort()
    {
        // R160.2：沒打字列出全部、照名字不分大小寫；打字後去頭尾空白、子字串、大小寫不分（同 Mac 的 SpeakerRename.peopleSuggestions）
        SpeakerPersonSuggestion[] people = [new(3, "陳美玲"), new(1, "王小明"), new(4, "Amy"), new(2, "bob"), new(5, "Alice")];
        Assert.Equal(["Alice", "Amy", "bob", "王小明", "陳美玲"], Renaming.SpeakerPeopleSuggestions(people, "").Select(p => p.Name));
        Assert.Equal(["Alice", "Amy", "bob", "王小明", "陳美玲"], Renaming.SpeakerPeopleSuggestions(people, "   ").Select(p => p.Name));
        Assert.Equal(["Alice"], Renaming.SpeakerPeopleSuggestions(people, "  ALI  ").Select(p => p.Name));
        Assert.Equal(["王小明"], Renaming.SpeakerPeopleSuggestions(people, "明").Select(p => p.Name));
        Assert.Equal(["陳美玲"], Renaming.SpeakerPeopleSuggestions(people, "美").Select(p => p.Name));
        Assert.Equal(["Alice", "Amy"], Renaming.SpeakerPeopleSuggestions(people, "a").Select(p => p.Name));
        Assert.Empty(Renaming.SpeakerPeopleSuggestions(people, "xyz"));
        Assert.Empty(Renaming.SpeakerPeopleSuggestions([], ""));
        Assert.Empty(Renaming.SpeakerPeopleSuggestions([], "王"));
    }

    [Fact]
    public void SpeakerRenameHintMatchesMac()
    {
        // 字同 Mac 的 RenameSpeakerSheet.hint
        Assert.Equal("名字不能是空的。", Renaming.SpeakerHint(automatic: true, learnShown: true, empty: true));
        Assert.Equal("整場逐字稿和之後的會議紀錄都會用這個名字。", Renaming.SpeakerHint(automatic: false, learnShown: true, empty: false));
        Assert.Equal("整場逐字稿和之後的會議紀錄都會用這個名字；拾音也會記住這個人的聲音，之後的會議自動帶入。",
            Renaming.SpeakerHint(automatic: false, learnShown: false, empty: false));
        Assert.Equal("這個名字是拾音認出聲音後自動帶入的，不對的話直接改，或按「不是他」。整場逐字稿和之後的會議紀錄都會用這個名字。",
            Renaming.SpeakerHint(automatic: true, learnShown: true, empty: false));
    }

    [Fact]
    public void AskSuggestionsFollowTheNotes()
    {
        // R160.10：這場會議一定有「重點」，再依有沒有待辦、決議挑，還有空位才放未決問題，最多 3 個（同 Mac 的 AskSuggestions.forMeeting）
        Assert.Equal(["這場會議的重點是什麼？"], AskSuggestions.ForMeeting(null));
        Assert.Equal(["這場會議的重點是什麼？"], AskSuggestions.ForMeeting(new MeetingNotes { Title = "週會" }));
        var all = new MeetingNotes
        {
            Title = "週會",
            ActionItems = [new("小王", "寄信", "")],
            Decisions = [new("下週上線")],
            OpenQuestions = [new("預算多少？")],
        };
        Assert.Equal(["這場會議的重點是什麼？", "誰負責什麼？期限是哪一天？", "做了哪些決定？為什麼？"], AskSuggestions.ForMeeting(all));
        Assert.Equal(["這場會議的重點是什麼？", "做了哪些決定？為什麼？", "還有哪些問題沒有結論？"],
            AskSuggestions.ForMeeting(new MeetingNotes { Title = "週會", Decisions = [new("下週上線")], OpenQuestions = [new("預算多少？")] }));
        Assert.Equal(["這場會議的重點是什麼？", "還有哪些問題沒有結論？"],
            AskSuggestions.ForMeeting(new MeetingNotes { Title = "週會", OpenQuestions = [new("預算多少？")] }));
        // 所有會議固定 3 個
        Assert.Equal(["最近一週有哪些待辦？", "最近一個月做了哪些決定？", "哪些問題一直沒有結論？"], AskSuggestions.ForAll);
        // 停用的原因：整理工具不能用優先，再來是正在回答
        Assert.Null(AskSuggestions.BlockedReason(null, asking: false));
        Assert.Equal("正在回答上一個問題", AskSuggestions.BlockedReason(null, asking: true));
        Assert.Equal("不能用", AskSuggestions.BlockedReason("不能用", asking: true));
    }

    [Fact]
    public void ReplacePreviewCountsLikeReplace()
    {
        // R160.11：按之前算的處數跟真的取代一樣（這場所有段落、區分大小寫；會議紀錄換掉後有沒有變），算的時候不寫入
        var id = db.InsertMeeting(new Meeting { Title = "週會", MeetingDate = "2026-12-10", SourceFilename = "a.wav" }, null).Id!.Value;
        string[] lines = ["Redis 要升級", "redis 的版本", "先看 Redis 和 Redis Cluster", "沒有關係的一句"];
        db.SaveTranscript(id, lines.Select((t, i) => new Segment { MeetingId = id, Seq = i, Start = i * 10, End = i * 10 + 9, Text = t }).ToList(), 40, 0);
        db.SaveNotes(id, new MeetingNotes { Title = "週會", Summary = [new("Redis 下週升級")] }, "claude", "整理", NotesSource.Generated);

        var found = db.CountOccurrences(id, "Redis");
        Assert.Equal(new ReplaceResult(2, true), found);
        Assert.Equal("找到：逐字稿 2 段，會議紀錄也有。", AppController.ReplacePreviewText(found, "Redis"));
        Assert.Equal(new ReplaceResult(1, false), db.CountOccurrences(id, "redis"));
        Assert.Equal("找到：逐字稿 1 段。", AppController.ReplacePreviewText(db.CountOccurrences(id, "redis"), "redis"));
        Assert.Equal(new ReplaceResult(0, true), db.CountOccurrences(id, "下週升級"));
        Assert.Equal("找到：只有會議紀錄裡有。", AppController.ReplacePreviewText(db.CountOccurrences(id, "下週升級"), "下週升級"));
        Assert.Equal(new ReplaceResult(0, false), db.CountOccurrences(id, "Kafka"));
        Assert.Equal("這場會議裡沒有「Kafka」。", AppController.ReplacePreviewText(db.CountOccurrences(id, "Kafka"), "Kafka"));
        Assert.Equal(new ReplaceResult(0, false), db.CountOccurrences(id, ""));
        // 算過不會改到東西；真的取代的結果跟算的一樣
        Assert.Equal(lines, db.Segments(id).Select(s => s.Text));
        Assert.Equal(found, db.Replace(id, "Redis", "Valkey"));
        Assert.Equal(new ReplaceResult(0, false), db.CountOccurrences(id, "Redis"));
    }

    [Fact]
    public void GlossarySuggestionsShowFiveUntilExpanded()
    {
        // R160.18：預設列前 5 條、其他收起來；展開了全部列（同 Mac）
        var twelve = Enumerable.Range(1, 12).Select(i => $"詞{i}").ToList();
        var (first, hidden) = AppController.GlossarySuggestionPage(twelve, expanded: false);
        Assert.Equal(twelve.Take(5), first);
        Assert.Equal(7, hidden);
        var (all, none) = AppController.GlossarySuggestionPage(twelve, expanded: true);
        Assert.Equal(twelve, all);
        Assert.Equal(0, none);
        var (five, zero) = AppController.GlossarySuggestionPage(twelve.Take(5).ToList(), expanded: false);
        Assert.Equal(5, five.Count);
        Assert.Equal(0, zero);
    }

    [Fact]
    public void DismissingAllGlossarySuggestions()
    {
        // R160.18 的「全部忽略」：建議的詞一次都不再建議；已經忽略過的再忽略一次不出錯
        db.InsertMeeting(new Meeting { Title = "週會", MeetingDate = "2026-12-10", SourceFilename = "a.wav", Participants = "王小明, 陳美玲, 林大華" }, null);
        var terms = db.GlossarySuggestions().Select(s => s.Term).ToList();
        Assert.Equal(["林大華", "王小明", "陳美玲"], terms.Order(StringComparer.Ordinal));
        db.DismissGlossarySuggestion(terms[0]);
        db.DismissGlossarySuggestions(terms);
        Assert.Empty(db.GlossarySuggestions());
    }

    [Fact]
    public void DraftKeepsNamesThatAreNotEmails()
    {
        // R160.22：像信箱的收進名單（小寫、不重複），只打了名字的留在輸入框（同 Mac 的 testDraftKeepsNamesThatAreNotEmails）
        var emails = new List<string> { "amy@example.com" };
        Assert.Equal("王小明", ShareRecipients.Take("Amy@example.com, 王小明；bob@example.com amy@example.com", emails));
        Assert.Equal(["amy@example.com", "bob@example.com"], emails);
        Assert.Equal("", ShareRecipients.Take("  carol@example.com ", emails));
        Assert.Equal(3, emails.Count);
    }

    [Fact]
    public void ShareSaysWhyItCannotBeSent()
    {
        // R160.22、R160.7：打了名字不能當成沒看到就送出；沒有收件人也沒有連結時沒有東西可以分享
        Assert.Equal("「王小明」不是信箱：從名單選，或打完整的信箱", ShareRecipients.Blocked(" 王小明 ", 1, withLink: true, passwordMissing: false, canLink: true));
        Assert.Equal("先填同事的信箱，或勾選「同時建立連結」", ShareRecipients.Blocked("  ", 0, withLink: false, passwordMissing: false, canLink: true));
        // 公司的伺服器沒開放連結：對話框裡沒有那個勾選，不能叫人去勾
        Assert.Equal("先填同事的信箱", ShareRecipients.Blocked("  ", 0, withLink: false, passwordMissing: false, canLink: false));
        Assert.Equal("連結的密碼要 4 個字以上", ShareRecipients.Blocked("", 1, withLink: true, passwordMissing: true, canLink: true));
        // 有一顆、打好一個信箱還沒按 Enter、只要連結：都可以
        Assert.Null(ShareRecipients.Blocked("", 1, withLink: false, passwordMissing: false, canLink: true));
        Assert.Null(ShareRecipients.Blocked("bob@example.com", 0, withLink: false, passwordMissing: false, canLink: true));
        Assert.Null(ShareRecipients.Blocked("", 0, withLink: true, passwordMissing: false, canLink: true));
        Assert.Null(ShareRecipients.Unfinished(""));
        Assert.Equal("bob@example.com 王小明", ShareRecipients.Unfinished("bob@example.com 王小明"));
    }

    [Fact]
    public void HalfTypedQuestionsStayWithTheirMeeting()
    {
        // R160.22：輸入框是同一個，換會議再回來字還在；「字變了」還沒通知就換會議也一樣
        var drafts = new AskDrafts();
        var box = "";
        var field = new AskDrafts.Field(drafts, () => box, t => box = t);
        field.Show(1);
        box = "誰負責寄信";
        field.Show(2);
        Assert.Equal("", box);
        box = "第二場的問題";
        field.Save();
        field.Show(1);
        Assert.Equal("誰負責寄信", box);
        // 送出後清掉，換了再回來不會又出現
        box = "";
        field.Save();
        field.Show(2);
        Assert.Equal("第二場的問題", box);
        field.Show(1);
        Assert.Equal("", box);
        Assert.Equal("", drafts[AskDrafts.All]);
    }

    [Fact]
    public void QuestionTypedWhileRecordingContinuesInTheMeeting()
    {
        // R160.22：錄音中的提問和會議頁的提問是同一格；沒有自己改過的那個輸入框不能把舊的字寫回去
        var drafts = new AskDrafts();
        var (live, page) = ("", "");
        var liveField = new AskDrafts.Field(drafts, () => live, t => live = t);
        var pageField = new AskDrafts.Field(drafts, () => page, t => page = t);
        pageField.Show(7);
        liveField.Show(7);
        live = "剛才說的期限是";
        liveField.Save();
        pageField.Show(7);
        Assert.Equal("剛才說的期限是", page);
        page = "剛才說的期限是哪一天？";
        pageField.Save();
        // 錄音的面板換到下一場：它的輸入框還是舊的字，不能蓋掉會議頁接著打的
        liveField.Show(8);
        Assert.Equal("", live);
        Assert.Equal("剛才說的期限是哪一天？", drafts[7]);
    }
}
