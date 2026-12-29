using Shiyin.Data;
using Shiyin.Model;
using Shiyin.Services;
using Xunit;

namespace Shiyin.Tests;

/// <summary>就地改一條紀錄改到一半（R20.6、M§74、M§60.2）。跟 Mac 的 NoteItemDraftTests 是同樣的情況</summary>
public sealed partial class AppTests
{
    MeetingNotes Notes(long id) => db.Meeting(id)!.DecodedNotes!;

    /// <summary>就地改一條、按「儲存」</summary>
    void EditItem(AppController controller, long id, NoteItemRef item, string text)
    {
        controller.NoteItems.Begin(id, item, Notes(id));
        controller.NoteItems.Save(text);
    }

    long MeetingWith(MeetingNotes notes, string title = "週會")
    {
        var id = db.InsertMeeting(new Meeting { SourceFilename = title, Title = title, MeetingDate = "2026-12-30" }, null).Id!.Value;
        db.SaveNotes(id, notes, "claude", "整理", NotesSource.Generated);
        return id;
    }

    static MeetingNotes Summary(params string[] items) => new() { Summary = [.. items.Select((text, i) => new MeetingNotes.Item(text, $"00:0{i + 1}"))] };
    static MeetingNotes Tasks(params (string Owner, string Task)[] items) =>
        new() { ActionItems = [.. items.Select((x, i) => new MeetingNotes.ActionItem(x.Owner, x.Task, "", $"00:0{i + 1}"))] };

    /// <summary>關掉拾音再打開</summary>
    NoteItemEditing Restarted() => Controller(AppSettings.InMemory(), out _).NoteItems;

    [Fact]
    public void HalfEditedItemComesBackAfterRestart()
    {
        var id = MeetingWith(Summary("上線時程照舊", "王小明下週三完成"));
        var before = Restarted();
        Assert.True(before.Begin(id, NoteItemRef.Summary(1), Notes(id)));
        Assert.True(before.TakeFocus());
        Assert.False(before.TakeFocus());
        before.Typed("王小明下週三完成\r還要測試");
        before.SaveDraft();

        var after = Restarted();
        after.Restore(db.Meeting(id)!, Notes(id));
        Assert.Equal((NoteItemRef.Summary(1), "王小明下週三完成", "王小明下週三完成\n還要測試"), (after.Current!.Item, after.Current.Original, after.Text));
        Assert.False(after.TakeFocus());   // 打開會議看到的，不搶焦點
        after.Save(after.Text);
        Assert.Equal(["上線時程照舊", "王小明下週三完成\n還要測試"], Notes(id).Summary.Select(i => i.Text));
        Assert.Null(after.Current);
        Assert.Empty(db.Drafts(id));
    }

    /// <summary>沒有改、改回原樣、整條刪光：不留草稿，下次打開是原本的那一條</summary>
    [Theory]
    [InlineData("上線時程照舊")]
    [InlineData("")]
    [InlineData(" \r")]
    public void NothingWorthKeepingLeavesNoDraft(string typed)
    {
        var id = MeetingWith(Summary("上線時程照舊"));
        var items = Restarted();
        items.Begin(id, NoteItemRef.Summary(0), Notes(id));
        items.Typed("打到一半");
        items.SaveDraft();
        Assert.Single(db.Drafts(id));
        items.Typed(typed);
        items.SaveDraft();
        Assert.Empty(db.Drafts(id));
    }

    [Fact]
    public void HalfEditedItemFollowsTheNotes()
    {
        var id = MeetingWith(Summary("上線時程照舊", "王小明下週三完成"));
        var controller = Controller(AppSettings.InMemory(), out _);
        var items = controller.NoteItems;
        items.Begin(id, NoteItemRef.Summary(1), Notes(id));
        var box = items.Current!.Id;
        items.Typed("王小明下週三完成測試");
        // 前面刪了一條：位置變了，打的字留著，框是同一個
        controller.DeleteNoteItem(id, NoteItemRef.Summary(0));
        items.Settle(id, Notes(id));
        Assert.Equal((box, NoteItemRef.Summary(0), "王小明下週三完成測試"), (items.Current.Id, items.Current.Item, items.Text));
        // 說話者改了名字：原文是新的
        db.SaveNotes(id, Notes(id).WithText(NoteItemRef.Summary(0), "王大明下週三完成"), null, "");
        items.Settle(id, Notes(id));
        Assert.Equal(("王大明下週三完成", "王小明下週三完成測試"), (items.Current.Original, items.Text));
        // 存著的草稿也跟上了
        var after = Restarted();
        after.Restore(db.Meeting(id)!, Notes(id));
        Assert.Equal((NoteItemRef.Summary(0), "王大明下週三完成", "王小明下週三完成測試"), (after.Current!.Item, after.Current.Original, after.Text));

        // 還沒動過的框換成新的字，按「儲存」不會把舊的名字存回去
        items.Cancel();
        items.Begin(id, NoteItemRef.Summary(0), Notes(id));
        db.SaveNotes(id, Notes(id).WithText(NoteItemRef.Summary(0), "王小華下週三完成"), null, "");
        items.Save("王大明下週三完成");
        Assert.Equal(["王小華下週三完成"], Notes(id).Summary.Select(i => i.Text));
    }

    [Fact]
    public void TypedTextIsKeptWhenTheItemIsGone()
    {
        var id = MeetingWith(Summary("上線時程照舊"));
        var items = Restarted();
        items.Begin(id, NoteItemRef.Summary(0), Notes(id));
        items.Typed("上線延一週");
        db.SaveNotes(id, Summary("改成下個月上線", "預算不變"), "claude", "整理", NotesSource.Generated);
        items.Save(items.Text);
        Assert.Equal(["改成下個月上線", "預算不變"], Notes(id).Summary.Select(i => i.Text));
        Assert.Null(items.Current);
        Assert.Equal(new LostNoteText(id, "上線延一週", null), items.Lost);

        // 關掉拾音再打開還在；這時又有一條不在了，接在後面
        items = Restarted();
        items.Restore(db.Meeting(id)!, Notes(id));
        Assert.Equal("上線延一週", items.Lost?.Text);
        items.Begin(id, NoteItemRef.Summary(1), Notes(id));
        items.Typed("預算加一成");
        items.SaveDraft();
        db.SaveNotes(id, Summary("改成下個月上線"), "claude", "整理", NotesSource.Generated);
        items = Restarted();
        items.Restore(db.Meeting(id)!, Notes(id));
        Assert.Null(items.Current);
        Assert.Equal("上線延一週\n預算加一成", items.Lost?.Text);
        items.DismissLost();
        Assert.Null(items.Lost);
        Assert.Empty(db.Drafts(id));
    }

    [Fact]
    public void AnotherItemWaitsUntilThisOneIsSaved()
    {
        var id = MeetingWith(Summary("王小明下週三完成測試之後再上線", "預算不變"));
        var controller = Controller(AppSettings.InMemory(), out _);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        var items = controller.NoteItems;
        items.Begin(id, NoteItemRef.Summary(0), Notes(id));
        Assert.False(items.Begin(id, NoteItemRef.Summary(0), Notes(id)));   // 已經在改這一條
        Assert.Empty(notices);
        Assert.True(items.Begin(id, NoteItemRef.Summary(1), Notes(id)));    // 沒動過的直接換
        items.Begin(id, NoteItemRef.Summary(0), Notes(id));
        items.Typed("改了");
        Assert.False(items.Begin(id, NoteItemRef.Summary(1), Notes(id)));
        Assert.Equal((NoteItemRef.Summary(0), "改了"), (items.Current!.Item, items.Text));
        Assert.Equal(["「王小明下週三完成測試之後…」那一條改到一半，先儲存或取消"], notices);
    }

    [Fact]
    public void EveryMeetingKeepsItsOwnHalfEditedItem()
    {
        var a = MeetingWith(Summary("上線時程照舊"), "週會");
        var b = MeetingWith(Summary("預算不變"), "預算會議");
        var items = Restarted();
        items.Begin(a, NoteItemRef.Summary(0), Notes(a));
        items.Typed("上線延一週");
        items.Begin(b, NoteItemRef.Summary(0), Notes(b));
        items.Typed("預算加一成");
        items.Restore(db.Meeting(a)!, Notes(a));
        Assert.Equal((a, "上線延一週"), (items.Current!.MeetingId, items.Text));
        items.Restore(db.Meeting(b)!, Notes(b));
        Assert.Equal((b, "預算加一成"), (items.Current.MeetingId, items.Text));

        // 垃圾桶裡的先留著，還原了再接著改
        items.Cancel();
        db.SetTrashed(a, true);
        items.Restore(db.Meeting(a)!, Notes(a));
        Assert.Null(items.Current);
        db.SetTrashed(a, false);
        items.Restore(db.Meeting(a)!, Notes(a));
        Assert.Equal("上線延一週", items.Text);
    }

    /// <summary>空間滿了存不進去：框和打的字留著</summary>
    [Fact]
    public void BoxStaysWhenSavingFails()
    {
        var id = MeetingWith(Summary("上線時程照舊"));
        var controller = Controller(AppSettings.InMemory(), out _);
        var errors = new List<string>();
        controller.Error += errors.Add;
        controller.NoteItems.Begin(id, NoteItemRef.Summary(0), Notes(id));
        db.Write(d => d.Execute("CREATE TRIGGER full BEFORE INSERT ON notes_versions BEGIN SELECT RAISE(ABORT, 'full'); END"));
        controller.NoteItems.Save("上線延一週");
        Assert.Single(errors);
        Assert.Equal((NoteItemRef.Summary(0), "上線延一週"), (controller.NoteItems.Current!.Item, controller.NoteItems.Text));
        Assert.Single(db.Drafts(id));
        db.Write(d => d.Execute("DROP TRIGGER full"));
        controller.NoteItems.Save(controller.NoteItems.Text);
        Assert.Equal(["上線延一週"], Notes(id).Summary.Select(i => i.Text));
    }

    /// <summary>人物頁的待辦跟會議頁的紀錄是同一份（R85.9）</summary>
    [Fact]
    public void PersonPageSharesTheHalfEditedItem()
    {
        var a = MeetingWith(Tasks(("小明", "寄報價單"), ("小華", "訂會議室"), ("小明", "改簡報")), "週會");
        var b = MeetingWith(Tasks(("小明", "回客戶信")), "客戶會議");
        var controller = Controller(AppSettings.InMemory(), out _);
        var notices = new List<string>();
        controller.Notice += notices.Add;
        var items = controller.NoteItems;
        var listed = db.PersonActionItems("小明");
        PersonActionItem Item(string task) => listed.Single(x => x.Item.Task == task);

        Assert.True(items.BeginPerson(Item("寄報價單"), listed));
        items.Typed("寄新的報價單");
        // 到那場的會議頁：同一條、同樣的字
        items.Restore(db.Meeting(a)!, Notes(a));
        Assert.Equal((a, NoteItemRef.ActionItems(0), "寄新的報價單"), (items.Current!.MeetingId, items.Current.Item, items.Text));
        // 這一頁的別條、別場的別條都要先存
        Assert.False(items.BeginPerson(Item("改簡報"), listed));
        Assert.False(items.BeginPerson(Item("回客戶信"), listed));
        Assert.Equal(["「寄報價單」那一條改到一半，先儲存或取消", "「寄報價單」那一條改到一半，先儲存或取消"], notices);
        items.Save(items.Text);
        Assert.Equal(["寄新的報價單", "訂會議室", "改簡報"], Notes(a).ActionItems.Select(i => i.Task));

        // 同一場、這一頁看不到的（小華的）改到一半：說在哪一場；別場的可以改，回來還在
        notices.Clear();
        listed = db.PersonActionItems("小明");
        items.Begin(a, NoteItemRef.ActionItems(1), Notes(a));
        items.Typed("訂大會議室");
        Assert.False(items.BeginPerson(Item("改簡報"), listed));
        Assert.Equal(["「訂會議室」那一條在「週會」的會議紀錄裡改到一半，先到那裡儲存或取消"], notices);
        Assert.True(items.BeginPerson(Item("回客戶信"), listed));
        Assert.False(items.BeginPerson(Item("改簡報"), listed));
        Assert.Equal((a, NoteItemRef.ActionItems(1), "訂大會議室"), (items.Current!.MeetingId, items.Current.Item, items.Text));

        // 關掉拾音，直接打開小華的人物頁：接著改；小明的那一頁沒有這一條
        items.SaveDraft();
        items = Restarted();
        items.RestorePerson(listed);
        Assert.Null(items.Current);
        items.RestorePerson(db.PersonActionItems("小華"));
        Assert.Equal((a, "訂大會議室"), (items.Current!.MeetingId, items.Text));

        // 那一條不在了：這一頁的提示條也要有
        items.PersonPage = 7;
        db.SaveNotes(a, Tasks(("小明", "改簡報")), "claude", "整理", NotesSource.Generated);
        items.SettlePerson();
        Assert.Null(items.Current);
        Assert.Equal(new LostNoteText(a, "訂大會議室", 7), items.Lost);
    }

    /// <summary>刪掉正在改的那一條：一起收起來，不當成「那一條不在了」</summary>
    [Fact]
    public void DeletingTheEditedItemClosesTheBox()
    {
        var id = MeetingWith(Tasks(("小明", "寄報價單"), ("小明", "改簡報")));
        var controller = Controller(AppSettings.InMemory(), out _);
        var items = controller.NoteItems;
        var listed = db.PersonActionItems("小明");
        items.BeginPerson(listed[0], listed);
        items.Typed("寄新的報價單");
        Assert.True(controller.DeletePersonActionItem(listed[0]));
        items.SettlePerson();
        Assert.Null(items.Current);
        Assert.Null(items.Lost);
        Assert.Empty(db.Drafts(id));
        // 改到一半時刪的是別條：照原文找，框還在
        items.Begin(id, NoteItemRef.ActionItems(0), Notes(id));
        items.Typed("改完簡報");
        db.SaveNotes(id, Tasks(("小華", "訂會議室"), ("小明", "改簡報")), null, "");
        controller.DeleteNoteItem(id, NoteItemRef.ActionItems(0), "訂會議室");
        items.Settle(id, Notes(id));
        Assert.Equal((NoteItemRef.ActionItems(0), "改完簡報"), (items.Current!.Item, items.Text));
    }

    /// <summary>打到一半的提問：關掉拾音再打開還在，送出的不會又出現（R160.22、R20.6）</summary>
    [Fact]
    public void HalfTypedQuestionsComeBackAfterRestart()
    {
        var settings = AppSettings.InMemory();
        long a = MeetingWith(Summary("a"), "a"), b = MeetingWith(Summary("b"), "b"), gone = MeetingWith(Summary("c"), "c");
        var drafts = new AskDrafts(db, settings) { [gone] = "永久刪除的那一場", [a] = "誰負責寄信", [b] = "什麼時候上線", [AskDrafts.All] = "上個月談了哪些客戶" };
        db.DeleteMeeting(gone);
        drafts.Flush();

        drafts = new AskDrafts(db, settings);
        Assert.Equal(("誰負責寄信", "什麼時候上線", "上個月談了哪些客戶", ""), (drafts[a], drafts[b], drafts[AskDrafts.All], drafts[gone]));
        // 送出了：這次打開和下次打開都是空的；沒動過的照舊
        drafts[a] = "";
        drafts[AskDrafts.All] = "";
        Assert.Equal(("", ""), (drafts[a], drafts[AskDrafts.All]));
        drafts.Flush();
        drafts = new AskDrafts(db, settings);
        Assert.Equal(("", "什麼時候上線", ""), (drafts[a], drafts[b], drafts[AskDrafts.All]));
        Assert.Null(settings.String(AppSettings.AskAllDraftKey));
    }

    /// <summary>還沒出字就停止的那一題放回輸入框；已經在打下一題的不蓋掉（R161.3、R160.22）</summary>
    [Fact]
    public void StoppedQuestionDoesNotReplaceWhatIsTyped()
    {
        var box = "";
        var drafts = new AskDrafts();
        var field = new AskDrafts.Field(drafts, () => box, text => box = text);
        field.Show(1);
        field.PutBack("誰負責寄信");
        Assert.Equal(("誰負責寄信", "誰負責寄信"), (box, drafts[1]));
        box = "什麼時候上線";
        field.PutBack("誰負責寄信");
        Assert.Equal("什麼時候上線", box);
        box = " ";
        field.PutBack("誰負責寄信");
        Assert.Equal("誰負責寄信", box);
    }

    /// <summary>草稿的 key 照開頭找、照開頭刪：一種不能是另一種的開頭；人物頁要找每一場的</summary>
    [Fact]
    public void DraftKeysStayApart()
    {
        long a = MeetingWith(Summary("a"), "a"), b = MeetingWith(Summary("b"), "b");
        foreach (var (key, text) in new[] { ("note-item", "改到一半"), ("lost-note-item", "不在了的"), ("ask", "問到一半"), ("review:什麼時候上線", "下週") }) db.SetDraft(a, key, text);
        db.SetDraft(b, "note-item", "另一場");
        Assert.Equal(new[] { a, b }.Order(), db.Drafts("note-item").Select(x => x.MeetingId).Order());
        db.DeleteDrafts(a, "note-item");
        Assert.Equal(["ask", "lost-note-item", "review:什麼時候上線"], db.Drafts(a).Keys.Order(StringComparer.Ordinal));
        Assert.Equal([(b, "另一場")], db.Drafts("note-item"));
        // 不是這一版寫的、壞掉的草稿：不接，也不當掉
        var items = Restarted();
        items.Restore(db.Meeting(b)!, Notes(b));
        items.RestorePerson([]);
        Assert.Null(items.Current);
    }
}
