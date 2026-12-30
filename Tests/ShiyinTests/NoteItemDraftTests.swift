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

    /// 有輸入框的那一列，前面多了、少了一條還是同一列（design §74）：編號一直是開始時的那一個，被它佔走的那一列拿它的位置
    func testHeldRowKeepsItsNumber() {
        XCTAssertEqual((0..<4).map { HeldRows<Int>()[$0] }, [0, 1, 2, 3], "平常編號就是位置")
        var held = HeldRows<Int>()
        held.hold(3, as: 1)   // 前面多了兩條
        XCTAssertEqual((0..<5).map { held[$0] }, [0, 3, 2, 1, 4])
        held = HeldRows()
        held.hold(0, as: 2)   // 前面少了兩條；2 已經超過清單的長度也一樣
        XCTAssertEqual((0..<2).map { held[$0] }, [2, 1])
    }

    /// 展開著一條的就地回答、又在改另一條：兩列都不換編號，別列也不會撞到
    func testTwoHeldRows() {
        func held(_ rows: [(now: Int, row: Int)]) -> HeldRows<Int> { rows.reduce(into: HeldRows()) { $0.hold($1.now, as: $1.row) } }
        // 展開第 1 條之後前面多了一條；接著改現在的第 1 條：編號接著用畫面上那一列的
        let before = held([(now: 2, row: 1)])
        let row = before[1]
        XCTAssertEqual((0..<5).map { held([(now: 1, row: row), (now: 2, row: 1)])[$0] }, (0..<5).map { before[$0] }, "開始改的那一刻沒有一列換編號")
        for shift in -1...3 {
            let now = held([(now: 1 + shift, row: row), (now: 2 + shift, row: 1)])
            XCTAssertEqual(now[1 + shift], row, "前面差 \(shift) 條：正在改的")
            XCTAssertEqual(now[2 + shift], 1, "前面差 \(shift) 條：展開的")
            XCTAssertEqual(Set((0..<8).map { now[$0] }).count, 8, "前面差 \(shift) 條：不重複")
        }
    }

    /// 一組一組的（議題、自訂段落、每個人的重點）：整組往下移時還是同一組。前面多了一個議題之後才開始改的，
    /// 就算原本展開著的那一張收起來，正在改的那一組也不換編號
    func testHeldGroupKeepsItsNumber() {
        let answering = (ref: NoteItemRef.topicPoint(1, 0), row: HeldNotes().row(.topicPoint(1, 0)))
        XCTAssertEqual(answering.row, NoteRowID(item: .topicPoint(1, 0), group: .topic(1)))
        // 前面多了一個議題：第 1 個變第 2 個；這時開始改它的另一條
        var held = HeldNotes()
        held.hold(.topicPoint(2, 0), as: answering.row)
        XCTAssertEqual((0..<4).map { held.groups[.topic($0)] }, [.topic(0), .topic(2), .topic(1), .topic(3)])
        XCTAssertEqual((0..<3).map { held.groups[.custom($0)] }, [.custom(0), .custom(1), .custom(2)], "別種的不受影響")
        let editing = held.row(.topicPoint(2, 1))
        XCTAssertEqual(editing, NoteRowID(item: .topicPoint(2, 1), group: .topic(1)))
        // 收起來：只剩正在改的那一條
        held = HeldNotes()
        held.hold(.topicPoint(2, 1), as: editing)
        XCTAssertEqual(held.groups[.topic(2)], .topic(1))
        XCTAssertEqual(held.items[.topicPoint(2, 1)], .topicPoint(2, 1))
        // 又多一個議題
        held = HeldNotes()
        held.hold(.topicPoint(3, 1), as: editing)
        XCTAssertEqual(held.row(.topicPoint(3, 1)), editing)
        // 不分組的
        XCTAssertNil(HeldNotes().row(.decisions(0)).group)
        // 「負責的待辦」在第 2 張人物卡片動手：那一張的編號也留住，前面少了一個人也一樣
        let task = HeldNotes().row(.actionItems(3), card: 2)
        XCTAssertEqual(task, NoteRowID(item: .actionItems(3), group: .person(2)))
        held = HeldNotes()
        held.hold(.actionItems(3), as: task, card: 1)
        XCTAssertEqual(held.groups[.person(1)], .person(2))
        XCTAssertEqual(held.row(.actionItems(3), card: 1), task)
        held = HeldNotes()
        held.hold(.actionItems(3), as: task)
        XCTAssertEqual(held.groups[.person(2)], .person(2), "那張卡片不在了")
    }

    /// 人物卡片照名字找現在是第幾張；改了名字的照位置
    func testPersonCardFollows() {
        func people(_ names: [String]) -> MeetingNotes {
            var now = MeetingNotes()
            now.people = names.map { MeetingNotes.Person(name: $0, points: []) }
            return now
        }
        let old = people(["王小明", "李小美", "張先生"])
        XCTAssertEqual(old.followPerson(1, from: old), 1)
        XCTAssertEqual(people(["新的人", "王小明", "李小美", "張先生"]).followPerson(1, from: old), 2, "前面多了一個人")
        XCTAssertEqual(people(["李小美", "張先生"]).followPerson(1, from: old), 0, "前面少了一個人")
        XCTAssertEqual(people(["王小明", "李美麗", "張先生"]).followPerson(1, from: old), 1, "改了名字")
        XCTAssertNil(people(["王小明", "張先生"]).followPerson(1, from: old), "不在了")
        XCTAssertNil(old.followPerson(5, from: old))
    }

    /// 待確認的題目換了：回答、打到一半的字跟著題目走，不是跟著題號（design §31.2）
    func testReviewItemsMove() {
        func asking(_ questions: [String], time: String = "00:05", item: String = "王小明下週三完成") -> MeetingNotes {
            var now = notes([(item, "00:12")])
            now.reviewItems = questions.map { MeetingNotes.ReviewItem(time: time, question: $0) }
            return now
        }
        let old = asking(["糖漿誰調？", "燕麥奶跟誰訂？", "場地費問誰？"])
        XCTAssertEqual(old.reviewItemsMoved(from: old), [0: 0, 1: 1, 2: 2])
        XCTAssertEqual(asking(["燕麥奶跟誰訂？", "場地費問誰？"]).reviewItemsMoved(from: old), [1: 0, 2: 1], "前一題整理好了")
        XCTAssertEqual(asking(["新的一題？", "場地費問誰？", "糖漿誰調？"], time: "00:09").reviewItemsMoved(from: old), [0: 2, 2: 1])
        XCTAssertEqual(asking(["改成下個月上線？"]).reviewItemsMoved(from: old), [:], "重新整理過，整份換掉")
        // 改了說話者的名字：題目的字變了，條數和時間點都沒變
        let named = asking(["王小明說的日期對嗎？", "場地費問誰？"])
        XCTAssertEqual(asking(["王大明說的日期對嗎？", "場地費問誰？"], item: "王大明下週三完成").reviewItemsMoved(from: named), [0: 0, 1: 1])
        XCTAssertEqual(asking(["場地費問誰？", "王大明說的日期對嗎？"]).reviewItemsMoved(from: named), [1: 0], "字一樣的先認，位置被佔走了就分不出來")
        // 沒有時間點的（從文字匯入的會議）：字換了就分不出是不是同一題，回答不能接到別題
        let untimed = asking(["場地費問誰？", "燕麥奶跟誰訂？"], time: "")
        XCTAssertEqual(asking(["場地費問誰？", "上線日期對嗎？"], time: "").reviewItemsMoved(from: untimed), [0: 0])
        XCTAssertEqual(asking(["燕麥奶跟誰訂？", "場地費問誰？"], time: "").reviewItemsMoved(from: untimed), [0: 1, 1: 0])
        // 兩題的字一樣：一題對一題
        let twice = asking(["是誰？", "是誰？", "哪一天？"])
        XCTAssertEqual(twice.reviewItemsMoved(from: twice), [0: 0, 1: 1, 2: 2])
        XCTAssertEqual(asking(["是誰？", "哪一天？"]).reviewItemsMoved(from: twice), [0: 0, 2: 1])
        // 同一句問兩次、時間點不同：照時間點認，前一題整理好了，後面那題的回答留著
        var apart = asking(["是誰？", "哪一天？", "是誰？"])
        apart.reviewItems[2].time = "00:30"
        var left = apart
        left.reviewItems.removeFirst()
        XCTAssertEqual(left.reviewItemsMoved(from: apart), [1: 0, 2: 1])
        XCTAssertEqual(apart.reviewItemsMoved(from: left), [0: 1, 1: 2], "復原上一版")
    }

    /// 換成新的字：新的框先出現、舊的才消失，焦點算在新的上面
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
