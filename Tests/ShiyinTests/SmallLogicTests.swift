import XCTest
@testable import Shiyin

final class SmallLogicTests: ShiyinTestCase {
    /// 狀態分成名稱、百分比兩段（側欄的列放不下時截名稱、百分比留著，design §22.2）：合起來的那一句不能變
    func testStatusLabelParts() {
        let running = MeetingStatus.transcribing(0.456, "企業伺服器轉錄")
        XCTAssertEqual(running.label, "企業伺服器轉錄中 45%")
        XCTAssertEqual(running.labelParts.name, "企業伺服器轉錄中")
        XCTAssertEqual(running.labelParts.percent, "45%")
        XCTAssertEqual(MeetingStatus.transcribing(0.5, "").label, "轉錄中 50%")
        XCTAssertEqual(MeetingStatus.transcribing(0.5, "轉錄").label, "轉錄中 50%")
        // 還沒有進度、在等伺服器：沒有百分比
        XCTAssertEqual(MeetingStatus.transcribing(nil, "企業伺服器轉錄").label, "企業伺服器轉錄中")
        XCTAssertNil(MeetingStatus.transcribing(nil, "企業伺服器轉錄").labelParts.percent)
        let waiting = MeetingStatus.transcribing(0.3, ServerTranscriber.waitingStage)
        XCTAssertEqual(waiting.label, ServerTranscriber.waitingStage)
        XCTAssertNil(waiting.labelParts.percent)
        let others: [(MeetingStatus, String)] = [
            (.recording, "錄音中"), (.queued, "排隊中"), (.summarizing, "整理中"), (.failed(.transcribe, ""), "轉錄失敗"), (.failed(.download, ""), "下載失敗"),
            (.failed(.summarize, ""), "整理失敗"), (.cancelled, "已取消"), (.review(2), "待確認 2 題"), (.done, "完成"),
        ]
        for (status, text) in others {
            XCTAssertEqual(status.label, text)
            XCTAssertEqual(status.labelParts.name, text)
            XCTAssertNil(status.labelParts.percent)
        }
    }

    /// 自己畫的選單：子選單開著時，游標正往子選單移才等一下再換，其他時候馬上換（GitHub #66、design §79）
    func testFloatingMenuHeadingTowardSubmenu() {
        let right = CGRect(x: 200, y: 0, width: 200, height: 300)
        let from = CGPoint(x: 150, y: 100)
        XCTAssertTrue(FloatingMenuState.heading(from: from, to: CGPoint(x: 160, y: 105), toward: right))    // 往右下、在三角形裡
        XCTAssertTrue(FloatingMenuState.heading(from: from, to: CGPoint(x: 160, y: 140), toward: right))
        XCTAssertFalse(FloatingMenuState.heading(from: from, to: CGPoint(x: 160, y: 150), toward: right))   // 太往下，到不了子選單
        XCTAssertFalse(FloatingMenuState.heading(from: from, to: CGPoint(x: 150, y: 130), toward: right))   // 直直往下換人
        XCTAssertFalse(FloatingMenuState.heading(from: from, to: CGPoint(x: 140, y: 100), toward: right))   // 往反方向
        XCTAssertFalse(FloatingMenuState.heading(from: nil, to: CGPoint(x: 160, y: 105), toward: right))
        // 子選單開在左邊（右邊放不下）
        let left = CGRect(x: -200, y: 0, width: 200, height: 300)
        XCTAssertTrue(FloatingMenuState.heading(from: CGPoint(x: 50, y: 100), to: CGPoint(x: 40, y: 100), toward: left))
        XCTAssertFalse(FloatingMenuState.heading(from: CGPoint(x: 50, y: 100), to: CGPoint(x: 60, y: 100), toward: left))
    }

    /// 方向看幾次移動之前的位置：斜著往子選單移、跨進下一列那一下剛好只往下動，子選單也不能被換掉；直直往下才馬上換
    @MainActor
    func testFloatingMenuDiagonalMoveKeepsSubmenu() {
        func menu() -> FloatingMenuState {
            let items = [MenuEntry.action("改名") {}]
            let state = FloatingMenuState(entries: [.submenu("甲", items), .submenu("乙", items), .submenu("丙", items)], dismiss: {})
            for i in 0..<3 { state.rowFrames[i] = CGRect(x: 0, y: CGFloat(i) * 24, width: 200, height: 24) }
            state.submenuFrame = CGRect(x: 200, y: 0, width: 180, height: 120)
            state.trackMouse(CGPoint(x: 100, y: 12))
            return state
        }
        let diagonal = menu()
        XCTAssertEqual(diagonal.openSubmenu, 0)
        for p in [CGPoint(x: 110, y: 16), CGPoint(x: 120, y: 20), CGPoint(x: 130, y: 23), CGPoint(x: 130, y: 25)] { diagonal.trackMouse(p) }
        XCTAssertEqual(diagonal.highlighted, 1)
        XCTAssertEqual(diagonal.openSubmenu, 0)
        let down = menu()
        for p in [CGPoint(x: 100, y: 16), CGPoint(x: 100, y: 20), CGPoint(x: 100, y: 25)] { down.trackMouse(p) }
        XCTAssertEqual(down.openSubmenu, 1)
    }

    /// 標記重點對到的句子（R8.5、design §74）：後半句的開頭離前半句不到 0.05 秒時，前半句的標記不算到後半句；播放跟隨照舊多算 0.05 秒
    func testBookmarkMapsToItsOwnSentence() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db)
        try db.saveTranscript(id, segments: [
            Segment(meetingId: id, seq: 0, start: 4.20, end: 4.24, text: "大家", lowConfidence: false, kind: "final"),
            Segment(meetingId: id, seq: 1, start: 4.24, end: 5.0, text: "好，今天的週會", lowConfidence: false, kind: "final"),
        ], duration: 5, speakerCount: 1)
        let segments = try db.segments(id)
        var detail = MeetingDetail(meeting: try XCTUnwrap(try db.meeting(id)), segments: segments, notes: nil, versionCount: 0, latestJob: nil,
                                   speakers: [:], bookmarks: [], corrections: [])
        detail.buildIndexes()
        let (first, second) = (segments[0].id, segments[1].id)
        XCTAssertEqual(detail.bookmarkSegmentId(at: 4.20), first)
        XCTAssertEqual(detail.bookmarkSegmentId(at: 4.24), second)
        XCTAssertNil(detail.bookmarkSegmentId(at: 4.0))
        XCTAssertEqual(detail.segmentId(at: 4.20), second)
    }

    /// 60 秒內重新連接 n 次後等多久（design §50.1）
    func testRestartDelay() {
        XCTAssertEqual([0, 1, 2, 3, 4, 5, 6, 7, 20].map(Recorder.restartDelay), [0.3, 0.3, 0.3, 2, 4, 8, 16, 30, 30])
    }

    /// 比雲端方案的單場上限長（R136.7）：工作的錯誤種類（會議頁看這個給「改在這台電腦轉錄」「升級方案…」，同 Windows）和說明的字
    func testMeetingLongerThanThePlan() {
        let quota = EnterpriseServer.Quota.parse(["limit": "maxMeetingMinutes", "used": 31, "max": 30, "message": "x"])
        let failure = ServerTranscriber.TooLong(message: EnterpriseServer.Failure.quotaExceeded(quota).errorDescription ?? "")
        XCTAssertEqual((failure as Error).logSummary, "ServerTranscriber.tooLong")
        XCTAssertEqual(failure.localizedDescription, "這場會議比方案的單場上限（30 分鐘）長。可以升級方案，或改在這台電腦轉錄。")
    }

    /// 即時逐字稿一行開頭的句尾標點屬於上一句（design §5.3）：拆出來接回上一行，上一行已經收尾就不加
    func testClosingMarks() throws {
        func split(_ text: String) -> [String] { let parts = ClosingMarks.split(text); return [parts.marks, parts.rest] }
        XCTAssertEqual(split("。接著看下一題"), ["。", "接著看下一題"])
        XCTAssertEqual(split(" ？ 好，那就這樣。"), ["？", "好，那就這樣。"])
        XCTAssertEqual(split("」他說"), ["」", "他說"])
        XCTAssertEqual(split("。"), ["。", ""])
        XCTAssertEqual(split(""), ["", ""])
        XCTAssertEqual(split(". Next item"), [".", "Next item"])
        XCTAssertEqual(split("...那個"), ["...", "那個"])
        // 一句話真的會這樣開頭：左引號、左括號、.NET、小數
        for text in ["「好」他說", "（笑）好", ".NET 的專案", ".5 公尺", "’em all", "今天。"] { XCTAssertEqual(split(text), ["", text]) }
        // 接回上一行：重複的不要，引號、括號前後的標點都留著
        for (line, marks, expected) in [("今天先到這裡", "。", "今天先到這裡。"), ("他說：「好。", "」", "他說：「好。」"), ("用這個（公司版）", "。", "用這個（公司版）。"),
                                        ("他說：「好", "。」", "他說：「好。」"), ("他說：「好。", "。」", "他說：「好。」"), ("那個", "……", "那個……")] {
            XCTAssertEqual(ClosingMarks.close(line, with: marks), expected)
        }
        for (line, marks) in [("今天先到這裡。", "。"), ("今天先到這裡，", "。"), ("真的嗎？", "?"), ("他說「好」", "」"), ("", "。")] { XCTAssertNil(ClosingMarks.close(line, with: marks), line) }
    }

    /// 接上標點時改的是這場會議最後一段即時預覽
    func testLastLiveSegment() throws {
        let db = try makeDatabase()
        let id = try insertMeeting(db), other = try insertMeeting(db)
        try db.appendLiveSegment(id, start: 0, end: 1, text: "第一句")
        try db.appendLiveSegment(id, start: 1, end: 2, text: "第二句")
        try db.appendLiveSegment(other, start: 0, end: 1, text: "別場")
        try db.setLastLiveSegment(id, text: "第二句。")
        XCTAssertEqual(try db.segments(id, kind: "live").map(\.text), ["第一句", "第二句。"])
        XCTAssertEqual(try db.segments(other, kind: "live").map(\.text), ["別場"])
    }

    /// 逐字稿的一句標成重點時的名稱（R8.5）：前後空白去掉，超過 30 個字（字素）取前 30 個加「…」（同 Windows 的 BookmarkSentenceLabel）
    func testBookmarkSentenceLabel() {
        XCTAssertEqual(Bookmark.sentenceLabel("  預算下週三前要定案。\n"), "預算下週三前要定案。")
        XCTAssertEqual(Bookmark.sentenceLabel(String(repeating: "字", count: 30)), String(repeating: "字", count: 30))
        XCTAssertEqual(Bookmark.sentenceLabel(String(repeating: "字", count: 31)), String(repeating: "字", count: 30) + "…")
        XCTAssertEqual(Bookmark.sentenceLabel(String(repeating: "👨‍👩‍👧", count: 31)), String(repeating: "👨‍👩‍👧", count: 30) + "…")
        XCTAssertEqual(Bookmark.sentenceLabel("　 "), "")
    }

    @MainActor func testVersionCompare() {
        XCTAssertTrue(Updater.isNewer("3.0.10", than: "3.0.9"))
        XCTAssertTrue(Updater.isNewer("5.6", than: "5.5.2"))
        XCTAssertFalse(Updater.isNewer("5.5.2", than: "5.5.2"))
        XCTAssertFalse(Updater.isNewer("5.5", than: "5.5.0"))
        XCTAssertFalse(Updater.isNewer("5.5.1", than: "5.5.2"))
    }

    /// 更新失敗的原因（R149.4）：匿名統計只記這幾種，同 Windows 的 Updater.FailureKey
    @MainActor func testUpdateFailureReason() {
        XCTAssertEqual(Updater.failureReason(Updater.UpdateError.busy), .busy)
        XCTAssertEqual(Updater.failureReason(URLError(.networkConnectionLost)), .download)
        XCTAssertEqual(Updater.failureReason(Updater.UpdateError.http(404)), .download)
        XCTAssertEqual(Updater.failureReason(Updater.UpdateError.checksum), .download)
        XCTAssertEqual(Updater.failureReason(Updater.UpdateError.signature("x")), .signature)
        XCTAssertEqual(Updater.failureReason(Updater.UpdateError.noApp), .other)
        XCTAssertEqual(Updater.failureReason(CocoaError(.fileWriteOutOfSpace)), .other)
        XCTAssertEqual(UsageStats.UpdateFailure.busy.rawValue, "failedBusy")
    }

    /// 依回答修正的期間題目被確認、略過了（GitHub #41）：整份換掉時也拿掉，其他題目、整理工具新問的留著
    func testRevisedNotesDropReviewItemsResolvedMeanwhile() {
        func notes(_ questions: [String]) -> MeetingNotes {
            var n = MeetingNotes(title: "x")
            n.reviewItems = questions.map { MeetingNotes.ReviewItem(time: "", question: $0) }
            return n
        }
        let start = notes(["A 是誰？", "B 的日期對嗎？", "C 要改嗎？"])
        let current = notes(["A 是誰？", "C 要改嗎？"])          // 修正期間 B 被確認了
        var revised = notes(["B 的 日期對嗎？", "C 要改嗎？", "D 是新的題目？"])   // 整理工具照開始時的紀錄回（A 已經依回答改好）
        revised.dropReviewItems(resolvedBetween: start, and: current)
        XCTAssertEqual(revised.reviewItems.map(\.question), ["C 要改嗎？", "D 是新的題目？"])
    }

    /// 正在看的那場移走後改選哪一場（R9.3）
    func testNeighborAfterRemoval() {
        XCTAssertEqual(MeetingNeighbor.after(2, in: [1, 2, 3, 4], removing: [2]), 3)
        XCTAssertEqual(MeetingNeighbor.after(2, in: [1, 2, 3, 4], removing: [2, 3]), 4)
        XCTAssertEqual(MeetingNeighbor.after(4, in: [1, 2, 3, 4], removing: [4]), 3)
        XCTAssertNil(MeetingNeighbor.after(1, in: [1], removing: [1]))
        XCTAssertNil(MeetingNeighbor.after(9, in: [1, 2], removing: [9]))
    }

    /// 企業伺服器的網址（R49.2、design §36.2）：加入連結、後台、API 的網址都認得
    func testEnterpriseURL() {
        XCTAssertEqual(EnterpriseServer.normalized("https://meet.example.com/join")?.absoluteString.trimmingCharacters(in: ["/"]), "https://meet.example.com")
        XCTAssertEqual(EnterpriseServer.normalized("meet.example.com")?.scheme, "https")
        XCTAssertNil(EnterpriseServer.normalized(""))
        let a = URL(string: "https://Meet.Example.com/")!, b = URL(string: "https://meet.example.com")!
        XCTAssertTrue(EnterpriseServer.sameServer(a, b))
        XCTAssertFalse(EnterpriseServer.sameServer(a, URL(string: "https://other.example.com")!))
    }

    /// 公司的伺服器用外部服務轉錄（R143、design §116）：info 解得出來，名稱接在中文句子裡時英文字前後才有空白
    func testExternalTranscription() throws {
        let json = #"{"engine": "openai", "languages": ["zh"], "enabled": true, "external": {"provider": "openai", "model": "gpt-transcribe"}}"#
        let transcription = try JSONDecoder().decode(EnterpriseServer.Info.Transcription.self, from: Data(json.utf8))
        let external = try XCTUnwrap(transcription.external)
        XCTAssertEqual(external.label, "OpenAI（gpt-transcribe）")
        XCTAssertEqual(external.phrase, " OpenAI（gpt-transcribe）")
        XCTAssertEqual(EnterpriseServer.ExternalTranscription(provider: "gemini", model: nil).phrase, " Google Gemini ")
        XCTAssertEqual(EnterpriseServer.ExternalTranscription(provider: "compatible", model: "").phrase, "公司自架的轉錄服務")
        // 舊的伺服器、在伺服器自己轉：沒有 external
        let old = try JSONDecoder().decode(EnterpriseServer.Info.Transcription.self, from: Data(#"{"engine": "breeze", "languages": ["zh"]}"#.utf8))
        XCTAssertNil(old.external)
    }

    /// 「編輯會議資訊」的與會者預先帶入說話者（GitHub #50）：原本的在前、去掉重複（大小寫不分）、預設名稱不算；沒有要加的照原字串
    func testParticipantsWithSpeakers() {
        var m = Meeting(meetingDate: "2026-12-07", sourceFilename: "a.m4a", templateId: "general", source: "import")
        XCTAssertEqual(m.participantsWithSpeakers(["劉家豪", "說話者 2", "说话者 3", "Speaker 4", "趙文華"], separator: "、"), "劉家豪、趙文華")
        m.participants = "Amy, 劉家豪"
        XCTAssertEqual(m.participantsWithSpeakers(["amy", "劉家豪", "趙文華"], separator: "、"), "Amy、劉家豪、趙文華")
        XCTAssertEqual(m.participantsWithSpeakers(["AMY", "說話者 1"], separator: "、"), "Amy, 劉家豪")
        XCTAssertEqual(m.participantsWithSpeakers([], separator: ", "), "Amy, 劉家豪")
    }

    /// 段落的「拷貝這一段」（R155、GitHub #53）：同 Windows 的 UtilTests.SectionCopyText
    func testSectionCopyText() {
        typealias N = MeetingNotes
        XCTAssertEqual(N.copyText([N.Item(text: "第一條", time: "00:05"), N.Item(text: "第二條", time: "")]), "第一條\n第二條")
        XCTAssertEqual(N.copyText([N.ActionItem(owner: "張志明", task: "後端介面", due: "下週三", time: "00:12"),
                                   N.ActionItem(owner: "", task: "補文件", due: "", time: "")]), "張志明\t後端介面\t下週三\n\t補文件\t")
        XCTAssertEqual(N.copyText([N.Topic(title: "時程", start: "00:00", points: [N.Item(text: "目標 10/21", time: "")]),
                                   N.Topic(title: "部署", start: "00:04", points: [])]), "時程\n目標 10/21\n\n部署")
    }

    /// 側欄一列放下時做什麼（design §77）：能不能放和放下都照同一個判斷。GitHub #51：可以放子資料夾的資料夾列，拖會議過去要是「會議」
    func testSidebarDropAction() {
        let folderRow = SidebarRowDrop(meetings: { _ in }, item: { _, _ in }, files: { _ in }, into: { _ in }, accepts: { key, _ in key != "folderid:9" })
        func act(_ drop: SidebarRowDrop, folder: Bool = false, meetings: Bool = false, files: Bool = false, y: CGFloat = 14, dragging: String? = nil) -> SidebarDropAction? {
            drop.action(folder: folder, meetings: meetings, files: files, y: y, height: 28, dragging: dragging)
        }
        // 會議、檔案拖到資料夾：放進去，不會被當成拖資料夾
        XCTAssertEqual(act(folderRow, meetings: true), .meetings)
        XCTAssertEqual(act(folderRow, meetings: true, y: 2), .meetings)
        XCTAssertEqual(act(folderRow, files: true), .files)
        // 共用資料夾不收 Finder 的檔案（files 是 nil，R151.2），會議照樣可以拖進去
        let sharedRow = SidebarRowDrop(meetings: { _ in }, item: { _, _ in }, files: nil, into: { _ in }, accepts: nil)
        XCTAssertNil(act(sharedRow, files: true))
        XCTAssertEqual(act(sharedRow, meetings: true), .meetings)
        // 資料夾拖到資料夾：上四分之一排在前面、中間放進去、下四分之一排在後面；不能放的資料夾不收
        XCTAssertEqual(act(folderRow, folder: true, y: 3, dragging: "folderid:2"), .folder(.before))
        XCTAssertEqual(act(folderRow, folder: true, y: 14, dragging: "folderid:2"), .folder(.into))
        XCTAssertEqual(act(folderRow, folder: true, y: 25, dragging: "folderid:2"), .folder(.after))
        XCTAssertNil(act(folderRow, folder: true, dragging: "folderid:9"))
        // 第三層、共用資料夾（收不了子資料夾）：只能排序，上半前、下半後
        let noInto = SidebarRowDrop(meetings: { _ in }, item: { _, _ in }, files: { _ in })
        XCTAssertEqual(act(noInto, folder: true, y: 10), .folder(.before))
        XCTAssertEqual(act(noInto, folder: true, y: 18), .folder(.after))
        XCTAssertEqual(act(noInto, meetings: true), .meetings)
        // 只收會議的列（不收檔案）、什麼都不收
        XCTAssertNil(act(SidebarRowDrop(meetings: { _ in }), files: true))
        XCTAssertNil(act(SidebarRowDrop(), meetings: true))
    }

    /// 待確認只有確認、略過時送出後的提示（GitHub #52）：同 Windows 的 ReviewResolvedNotice
    @MainActor func testReviewResolvedNotice() {
        XCTAssertNil(AppModel.resolvedNotice(confirmed: 0, skipped: 0))
        XCTAssertEqual(AppModel.resolvedNotice(confirmed: 2, skipped: 0), "已確認 2 題，會議紀錄不用修改")
        XCTAssertEqual(AppModel.resolvedNotice(confirmed: 0, skipped: 3), "已略過 3 題，會議紀錄不用修改")
        XCTAssertEqual(AppModel.resolvedNotice(confirmed: 1, skipped: 4), "已確認 1 題、略過 4 題，會議紀錄不用修改")
        // 「不是」沒填正確答案算在略過裡，但不能說「不用修改」（code review 2026-12-08）
        XCTAssertEqual(AppModel.resolvedNotice(confirmed: 1, skipped: 2, rejected: 1), "已處理 3 題；回答「不是」的 1 題沒有填正確答案，會議紀錄沒有修改")
    }
}
