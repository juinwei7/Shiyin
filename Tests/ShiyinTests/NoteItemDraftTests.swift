import XCTest
@testable import Shiyin

/// 會議紀錄改到一半（R20.6、design §74）：就地改的那一條接回來時找得到、框重建時焦點不會跑掉
@MainActor
final class NoteItemDraftTests: ShiyinTestCase {
    private func notes(_ summary: [(String, String)]) -> MeetingNotes {
        var notes = MeetingNotes()
        notes.summary = summary.map { MeetingNotes.Item(text: $0.0, time: $0.1) }
        return notes
    }

    /// 存成草稿再讀回來，照現在的紀錄找
    private func restored(_ saved: SavedNoteItem, in now: MeetingNotes) throws -> (ref: NoteItemRef, text: String)? {
        let back = try JSONDecoder().decode(SavedNoteItem.self, from: JSONEncoder().encode(saved))
        XCTAssertEqual(back.text, saved.text)
        return now.follow(back.ref, text: back.original, from: back.notes)
    }

    func testSavedItemIsFoundAgain() throws {
        let old = notes([("上線時程照舊", "00:05"), ("王小明下週三完成", "00:12")])
        let saved = try XCTUnwrap(SavedNoteItem(NoteItemEdit(meetingId: 1, ref: .summary(1), original: "王小明下週三完成", notes: old), text: "王小明下週三完成測試"))
        // 沒有變
        XCTAssertEqual(try restored(saved, in: old)?.ref, .summary(1))
        // 前面刪了一條：位置變了
        XCTAssertEqual(try restored(saved, in: notes([("王小明下週三完成", "00:12")]))?.ref, .summary(0))
        // 說話者改過名字：同一條，原文是新的
        let renamed = try restored(saved, in: notes([("上線時程照舊", "00:05"), ("王大明下週三完成", "00:12")]))
        XCTAssertEqual(renamed?.ref, .summary(1))
        XCTAssertEqual(renamed?.text, "王大明下週三完成")
        // 重新整理過，那一條不在了
        XCTAssertNil(try restored(saved, in: notes([("改成下個月上線", "00:07")])))
    }

    /// 接回來：照現在的紀錄給位置和原文，打的字留著；那一條不在了是 nil
    func testResumedEditFollowsTheNotes() throws {
        var old = MeetingNotes()
        old.actionItems = [.init(owner: "王小明", task: "寄報價單", due: "", time: "00:05"), .init(owner: "李小美", task: "訂會議室", due: "", time: "00:12")]
        let saved = try XCTUnwrap(SavedNoteItem(NoteItemEdit(meetingId: 7, ref: .actionItems(1), original: "訂會議室", notes: old), text: "訂大會議室"))
        let back = try XCTUnwrap(SavedNoteItem(json: XCTUnwrap(saved.json)))
        XCTAssertEqual(back.text, "訂大會議室")
        var now = old
        now.actionItems.removeFirst()
        let edit = try XCTUnwrap(back.resumed(meetingId: 7, in: now))
        XCTAssertEqual(edit.ref, .actionItems(0))
        XCTAssertEqual(edit.original, "訂會議室")
        XCTAssertEqual(edit.notes, now, "之後照現在的這一份跟")
        now.actionItems = [.init(owner: "李小美", task: "改線上開", due: "", time: "00:15")]
        XCTAssertNil(back.resumed(meetingId: 7, in: now))
        XCTAssertNil(SavedNoteItem(json: "不是 JSON"))
    }

    /// 人物頁的待辦跟會議頁是同一條：同一場、同一個位置
    func testPersonItemIsTheSameEdit() throws {
        var notes = MeetingNotes()
        notes.actionItems = [.init(owner: "王小明", task: "寄報價單", due: "", time: "00:05")]
        var meeting = Meeting(meetingDate: "2026-12-01", sourceFilename: "週會", templateId: "general", source: "import")
        meeting.id = 7
        let entry = PersonActionItem(meeting: meeting, index: 0, item: notes.actionItems[0])
        XCTAssertTrue(NoteItemEdit(meetingId: 7, ref: .actionItems(0), original: "寄報價單", notes: notes).isItem(entry))
        XCTAssertFalse(NoteItemEdit(meetingId: 8, ref: .actionItems(0), original: "寄報價單", notes: notes).isItem(entry), "別場")
        XCTAssertFalse(NoteItemEdit(meetingId: 7, ref: .summary(0), original: "寄報價單", notes: notes).isItem(entry), "摘要的第一條")
    }

    /// 提示裡說是哪一條：長的只寫前面幾個字
    func testPreviewIsShort() {
        func preview(_ text: String) -> String { NoteItemEdit(meetingId: 1, ref: .summary(0), original: text, notes: MeetingNotes()).preview }
        XCTAssertEqual(preview("王小明下週三完成測試了"), "王小明下週三完成測試了")
        XCTAssertEqual(preview("王小明下週三完成測試之後再上線"), "王小明下週三完成測試之後…")
    }

    /// 草稿的 key 照開頭找、照開頭刪：一種不能是另一種的開頭；人物頁要找每一場的
    func testDraftKeysStayApart() throws {
        let db = try makeDatabase()
        let a = try insertMeeting(db), b = try insertMeeting(db)
        for (key, text) in [("note-item", "改到一半"), ("lost-note-item", "不在了的"), ("ask", "問到一半"), ("review:什麼時候上線", "下週")] {
            try db.setDraft(a, key: key, text: text)
        }
        try db.setDraft(b, key: "note-item", text: "另一場")
        XCTAssertEqual(Set(try db.drafts(key: "note-item").map(\.meetingId)), [a, b])
        try db.deleteDrafts(a, prefix: "note-item")
        XCTAssertEqual(try db.drafts(a), ["lost-note-item": "不在了的", "ask": "問到一半", "review:什麼時候上線": "下週"])
        XCTAssertEqual(try db.drafts(key: "note-item").map(\.text), ["另一場"])
        try db.setDraft(a, key: "ask", text: "")
        XCTAssertNil(try db.latestDraft(a, prefix: "ask"))
    }

    /// 還沒出字就停止的那一題放回輸入框；已經在打下一題的不蓋掉（R161.3、R160.22）
    func testStoppedQuestionDoesNotReplaceWhatIsTyped() {
        let restore = AskRestore(target: .meeting(1), question: "誰負責寄信")
        XCTAssertEqual(restore.putBack(over: ""), "誰負責寄信")
        XCTAssertEqual(restore.putBack(over: " \n"), "誰負責寄信")
        XCTAssertEqual(restore.putBack(over: "什麼時候上線"), "什麼時候上線")
    }

    /// 沒有改、改回原樣、整條刪光：不留草稿，下次打開是原本的那一條
    func testNothingToKeep() {
        let edit = NoteItemEdit(meetingId: 1, ref: .summary(0), original: "上線時程照舊", notes: notes([("上線時程照舊", "00:05")]))
        for text in ["上線時程照舊", "", " \n"] { XCTAssertNil(SavedNoteItem(edit, text: text), "「\(text)」") }
        XCTAssertEqual(SavedNoteItem(edit, text: "上線時程照舊。")?.text, "上線時程照舊。")
    }

    /// 條目挪了位置、換成新的字：新的框先出現、舊的才消失，焦點算在新的上面
    func testRebuiltBoxKeepsFocus() {
        let boxes = NoteItemBoxes(), old = UUID(), new = UUID()
        boxes.focusesNext = true   // 按了「編輯這一條」
        XCTAssertTrue(boxes.appeared(old))
        boxes.focusChanged(old, to: true)
        boxes.focusesNext = boxes.isFocused   // 重讀會議時（settleNoteItemEdit）
        XCTAssertTrue(boxes.appeared(new), "正在打字：新的框接著給焦點")
        boxes.focusChanged(new, to: true)
        boxes.disappeared(old)
        XCTAssertTrue(boxes.isShown)
        XCTAssertTrue(boxes.isFocused, "舊的框消失不能把新的焦點算掉")
    }

    /// 切到別的分頁再回來：焦點不過去；離開的時候改了名字、框重建也一樣
    func testComingBackDoesNotTakeFocus() {
        let boxes = NoteItemBoxes(), box = UUID()
        boxes.focusesNext = true
        XCTAssertTrue(boxes.appeared(box))
        boxes.focusChanged(box, to: true)
        boxes.disappeared(box)
        XCTAssertFalse(boxes.isShown)
        XCTAssertFalse(boxes.isFocused)
        boxes.focusesNext = boxes.isFocused
        XCTAssertFalse(boxes.appeared(UUID()))
    }

    /// 「負責的待辦」同一條在兩個人的卡片都有：焦點只給一個
    func testOnlyOneBoxTakesFocus() {
        let boxes = NoteItemBoxes()
        boxes.focusesNext = true
        XCTAssertTrue(boxes.appeared(UUID()))
        XCTAssertFalse(boxes.appeared(UUID()))
        boxes.returnsNext = true
        XCTAssertTrue(boxes.takeReturn())
        XCTAssertFalse(boxes.takeReturn(), "只捲一次")
    }
}
