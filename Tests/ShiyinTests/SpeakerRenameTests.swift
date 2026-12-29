import XCTest
@testable import Shiyin

/// 整理的期間改了說話者的名字（design §21.6、D296）：存下來的紀錄寫現在的名字。例子同 Windows 的 SpeakerRenameTests
@MainActor
final class SpeakerRenameTests: ShiyinTestCase {
    // MARK: 換名字

    private func notes(_ text: String) -> MeetingNotes {
        var notes = MeetingNotes(title: text)
        notes.summary = [.init(text: text, time: "00:01")]
        notes.actionItems = [.init(owner: text, task: text, due: "12/31", time: "00:02")]
        notes.topics = [.init(title: text, start: "00:03", points: [.init(text: text)])]
        notes.reviewItems = [.init(time: "00:04", question: text, yesNo: true)]
        notes.people = [.init(name: text, points: [.init(text: text)])]
        return notes
    }

    func testReplacesAllNamesAtOnce() {
        let cases: [(text: String, expected: String, names: [String: String])] = [
            // 兩個人的名字對調，不會變成同一個人
            ("小明問小華，小華說好", "小華問小明，小明說好", ["小明": "小華", "小華": "小明"]),
            // 沒改的「小明哥」不會被動到
            ("小明哥請小明回報", "小明哥請阿明回報", ["小明": "阿明", "小明哥": "小明哥"]),
            // 預設名稱後面接數字的是別人
            ("說話者 1 和說話者 10、說話者 1。", "小明 和說話者 10、小明。", ["說話者 1": "小明", "說話者 10": "說話者 10"]),
            // 新名字裡有舊名字：已經寫全名的不會變成「王王小明」
            ("王小明說小明會來", "王小明說王小明會來", ["小明": "王小明"]),
            // 正規表示式的符號照字面
            ("A+B (主管) 說 $5", "C$1 說 $5", ["A+B (主管)": "C$1"]),
            ("沒有人改名", "沒有人改名", ["小明": "小明"]),
        ]
        for (text, expected, names) in cases {
            XCTAssertEqual(notes(text).replacingSpeakerNames(names, isDefaultName: AppDatabase.isDefaultSpeakerName), notes(expected))
        }
    }

    /// 平常的改名（只有一位）也一樣
    func testReplacesOneName() {
        XCTAssertEqual(notes("王小明說小明會來").replacingSpeakerName("小明", with: "王小明", isDefaultName: false), notes("王小明說王小明會來"))
        XCTAssertEqual(notes("說話者 1 和說話者 10").replacingSpeakerName("說話者 1", with: "$1 號", isDefaultName: true), notes("$1 號 和說話者 10"))
    }

    /// 紀錄轉成了簡體，名字是照打的繁體、設成簡體之前的「說話者 1」：改名時一樣換得到，已經寫全名的不會疊兩次
    func testReplacesOneNameInSimplifiedNotes() {
        let cases = [("说话者 1 和说话者 10", "說話者 1", "小明", "小明 和说话者 10"), ("陈美玲会来", "陳美玲", "王芳", "王芳会来"),
                     ("陳美玲会来", "陳美玲", "王芳", "王芳会来"), ("陈美玲会来", "陳美玲", "陈美玲老师", "陈美玲老师会来"),
                     ("陈志豪说志豪会来", "志豪", "陳志豪", "陳志豪说陳志豪会来"),
                     // 跟這個人無關的不動：另一位說話者、一般用字；一個字的名字不找簡體的寫法
                     ("说话者 1 问俊杰", "說話者 1", "俊傑", "俊傑 问俊杰"), ("说话者 1 采购茶叶", "说话者 1", "葉", "葉 采购茶叶"),
                     ("升说主机要升级", "昇", "阿昇", "升说主机要升级")]
        for (text, old, new, expected) in cases {
            XCTAssertEqual(notes(text).replacingSpeakerName(old, with: new, isDefaultName: AppDatabase.isDefaultSpeakerName(old), simplified: true), notes(expected))
        }
        XCTAssertEqual(notes("陈志豪说志豪会来").replacingSpeakerNames(["志豪": "陳志豪"], simplified: true, isDefaultName: AppDatabase.isDefaultSpeakerName),
                       notes("陳志豪说陳志豪会来"))
        // 另一位的名字剛好是新名字的簡體寫法：不動
        XCTAssertEqual(notes("说话者 1 问俊杰").replacingSpeakerNames(["说话者 1": "俊傑", "俊杰": "俊杰"], simplified: true, isDefaultName: AppDatabase.isDefaultSpeakerName),
                       notes("俊傑 问俊杰"))
    }

    /// 繁體的紀錄不找簡體的寫法：「俊傑」「俊杰」是兩個人，「升」是別的字
    func testTraditionalNotesKeepSimplifiedSpellings() {
        XCTAssertEqual(notes("俊傑回報，俊杰同意").replacingSpeakerName("俊傑", with: "陳俊傑", isDefaultName: false), notes("陳俊傑回報，俊杰同意"))
        XCTAssertEqual(notes("說話者 1 問俊杰").replacingSpeakerName("說話者 1", with: "俊傑", isDefaultName: true), notes("俊傑 問俊杰"))
        XCTAssertEqual(notes("昇說主機要升級").replacingSpeakerName("昇", with: "阿昇", isDefaultName: false), notes("阿昇說主機要升級"))
    }

    /// 修正期間改過名：改到名字的題目還是同一題，不能當成已經確認；真的確認、略過的照樣拿掉
    func testQuestionsSurviveRenames() {
        let cases: [(start: [String], current: [String], renamed: [String: String], speakers: Set<String>, kept: [String])] = [
            (["小明 是負責人嗎？", "延多久？"], ["王小明 是負責人嗎？"], ["小明": "王小明"], ["小明", "王小明"], ["小明 是負責人嗎？"]),
            (["說話者 1 會來嗎？"], ["阿德 會來嗎？"], ["說話者 1": "阿德"], ["說話者 1", "阿德"], ["說話者 1 會來嗎？"]),
            // 人物頁改名：紀錄裡的題目沒有改
            (["小明 會來嗎？"], ["小明 會來嗎？"], ["小明": "王小明"], ["小明", "王小明"], ["小明 會來嗎？"]),
            // 只差在說話者的兩題，略過其中一題：沒改名、另一位改了名、兩個人的名字對調
            (["小明 會來嗎？", "小華 會來嗎？"], ["小華 會來嗎？"], [:], ["小明", "小華"], ["小華 會來嗎？"]),
            (["小明 會來嗎？", "小華 會來嗎？"], ["王小明 會來嗎？"], ["小明": "王小明", "小華": "小華"], ["小明", "王小明", "小華"], ["小明 會來嗎？"]),
            (["小明 會來嗎？", "小華 會來嗎？"], ["小明 會來嗎？"], ["小明": "小華", "小華": "小明"], ["小明", "小華"], ["小華 會來嗎？"]),
            // 兩位都叫小明、只改了一位：紀錄裡的都換了，分不出是哪一位
            (["小明 會來嗎？", "小華 會來嗎？"], ["大明 會來嗎？"], ["小明": "小明", "小華": "小華"], ["小明", "大明", "小華"], ["小明 會來嗎？"]),
            // 同一題寫了兩次、略過其中一次：還有一題沒回答，都留著
            (["誰負責？", "誰負責？"], ["誰負責？"], [:], [], ["誰負責？", "誰負責？"]),
        ]
        for (start, current, renamed, speakers, kept) in cases {
            var revised = asking(start)
            revised.dropReviewItems(resolvedBetween: asking(start), and: asking(current), renamed: renamed, speakers: speakers,
                                    isDefaultName: AppDatabase.isDefaultSpeakerName)
            XCTAssertEqual(revised.reviewItems.map(\.question), kept)
        }
    }

    private func asking(_ questions: [String]) -> MeetingNotes {
        var notes = MeetingNotes(title: "x")
        notes.reviewItems = questions.map { .init(time: "", question: $0) }
        return notes
    }

    /// 「中文的字」是簡體：修正的結果整份是簡體，紀錄裡的名字照打的（繁體），同一題要認得出來
    func testQuestionsInSimplifiedNotes() {
        for (current, renamed, kept) in [(["延多久？"], [:], ["延多久？"]), (["藍天 是负责人吗？"], ["蓝心": "藍天"], ["蓝心 是负责人吗？"])] {
            var revised = asking(["蓝心 是负责人吗？", "延多久？"])
            revised.dropReviewItems(resolvedBetween: asking(["藍心 是负责人吗？", "延多久？"]), and: asking(current), renamed: renamed,
                                    speakers: ["藍心", "藍天"], simplified: true)
            XCTAssertEqual(revised.reviewItems.map(\.question), kept)
        }
    }

    private func segments(_ speakers: [Int?]) -> [Segment] {
        speakers.enumerated().map { i, speaker in
            Segment(id: nil, meetingId: 1, seq: i, start: Double(i), end: Double(i + 1), text: "好", lowConfidence: false, speaker: speaker)
        }
    }

    private func context(_ speakers: [Int?], _ names: [Int: String]) -> NotesContext {
        NotesContext(meeting: Meeting(meetingDate: "2026-12-01", sourceFilename: "a", templateId: "general", source: "import"),
                     segments: segments(speakers), speakers: names, bookmarks: [], glossary: [], template: .decode("{}"))
    }

    func testRenamedSpeakersComparesNamesBySpeaker() {
        let spoken: [Int?] = [1, 2, nil, 1, 3]
        let start = context(spoken, [1: "說話者 1", 2: "小華"])
        // 沒改名
        XCTAssertEqual(start.renamedSpeakers(now: [1: "說話者 1", 2: "小華"], segments: segments(spoken)), [:])
        // 改了一位；沒改的也列；說話者 3 沒有名字，用預設名稱。沒說話的說話者 9 不列
        XCTAssertEqual(start.renamedSpeakers(now: [1: "小明", 2: "小華", 9: "路人"], segments: segments(spoken)),
                       ["說話者 1": "小明", "小華": "小華", "說話者 3": "說話者 3"])
        // 整理的期間取了名字、改回預設名稱
        XCTAssertEqual(start.renamedSpeakers(now: [3: "阿德"], segments: segments(spoken)),
                       ["說話者 1": "說話者 1", "小華": "說話者 2", "說話者 3": "阿德"])
        // 重新辨識過說話者（編號換人了）、別台拆了句子：對不上，不換
        XCTAssertEqual(start.renamedSpeakers(now: [1: "小華", 2: "小明"], segments: segments([2, 1, nil, 2, 3])), [:])
        XCTAssertEqual(start.renamedSpeakers(now: [1: "小明", 2: "小華"], segments: segments([1, 2, nil, 1, 3, 3])), [:])
        // 兩位同名、只改了一位：分不出紀錄裡寫的是哪一位
        XCTAssertEqual(context([1, 2, 3], [1: "小明", 2: "小明"]).renamedSpeakers(now: [1: "小明", 2: "小華", 3: "阿德"], segments: segments([1, 2, 3])),
                       ["小明": "小明", "說話者 3": "阿德"])
    }

    /// 紀錄轉成簡體的：找的是轉過的舊名字，換上去的照現在的名字；轉完變成同名、只改了一位的不換
    func testRenamedSpeakersInSimplifiedNotes() {
        let start = context([1, 2], [1: "说话者 1", 2: "藍心"])
        XCTAssertEqual(start.renamedSpeakers(now: [1: "藍天", 2: "藍心"], segments: segments([1, 2]), simplified: true), ["说话者 1": "藍天", "蓝心": "蓝心"])
        XCTAssertEqual(start.renamedSpeakers(now: [1: "说话者 1", 2: "小華"], segments: segments([1, 2]), simplified: true), ["说话者 1": "说话者 1", "蓝心": "小華"])
        XCTAssertEqual(start.renamedSpeakers(now: [1: "说话者 1", 2: "藍心"], segments: segments([1, 2]), simplified: true), [:])
        XCTAssertEqual(context([1, 2], [1: "阿發", 2: "阿髮"]).renamedSpeakers(now: [1: "小明", 2: "阿髮"], segments: segments([1, 2]), simplified: true), ["阿发": "阿发"])
        // 一個字的不找簡體的寫法：「升」也是「升级」的「升」
        XCTAssertEqual(context([1, 2], [1: "昇", 2: "藍心"]).renamedSpeakers(now: [1: "阿昇", 2: "藍心"], segments: segments([1, 2]), simplified: true),
                       ["昇": "阿昇", "蓝心": "蓝心"])
    }

    // MARK: 整理到一半改名

    /// 假的 Anthropic API：收到請求先做 meanwhile（改名），再回 reply
    private final class StubProtocol: URLProtocol {
        nonisolated(unsafe) static var meanwhile: (@MainActor () throws -> Void)?
        nonisolated(unsafe) static var reply = ""

        override class func canInit(with request: URLRequest) -> Bool { request.url?.host() == "anthropic.test" }
        override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
        override func stopLoading() {}
        override func startLoading() {
            let failure = DispatchQueue.main.sync { MainActor.assumeIsolated { () -> Error? in
                do { try Self.meanwhile?(); return nil } catch { return error }
            } }
            if let failure { client?.urlProtocol(self, didFailWithError: failure); return }
            let response = HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: ["Content-Type": "application/json"])!
            client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
            client?.urlProtocol(self, didLoad: Data(#"{"content": [{"type": "tool_use", "name": "save_meeting_notes", "input": \#(Self.reply)}]}"#.utf8))
            client?.urlProtocolDidFinishLoading(self)
        }
    }

    private var db: AppDatabase!

    override func setUp() async throws {
        try await super.setUp()
        db = try makeDatabase()
        URLProtocol.registerClass(StubProtocol.self)
        AppSettings.debugProvider = .anthropic
        AppSettings.debugModel = "test"
        LLMClient.debugBaseURLs[.anthropic] = "https://anthropic.test"
        Keychain.debugKeys["anthropic"] = "sk-test"
    }

    override func tearDown() async throws {
        URLProtocol.unregisterClass(StubProtocol.self)
        StubProtocol.meanwhile = nil
        MeetingLanguage.testInterface = "zh-Hant"
        AppSettings.debugProvider = nil
        AppSettings.debugModel = nil
        LLMClient.debugBaseURLs = [:]
        Keychain.debugKeys = [:]
        Keychain.debugForget("anthropic")
        db = nil
        try await super.tearDown()
    }

    private func insert(_ notes: MeetingNotes? = nil) throws -> Int64 {
        let id = try insertMeeting(db)
        let lines = [("快取下週好", 1), ("延後一週吧", 2)].enumerated().map { i, line in
            Segment(id: nil, meetingId: id, seq: i, start: Double(i * 2), end: Double(i * 2 + 2), text: line.0, lowConfidence: false, speaker: line.1)
        }
        try db.saveTranscript(id, segments: lines, duration: 4, speakerCount: 2)
        if let notes { _ = try db.saveNotes(id, notes: notes, by: "codex", reason: "整理", source: .generated) }
        return id
    }

    private func rename(_ id: Int64, _ idx: Int, _ name: String) throws {
        try db.renameSpeakerEverywhere(id, idx: idx, name: name, old: db.speakers(id).first { $0.idx == idx }?.name, learn: false)
    }

    /// first、second：整理工具寫的兩位說話者
    private func summarize(_ id: Int64, answers: [ReviewAnswer]? = nil, peopleOnly: Bool = false, review: Bool = false,
                           first: String = "說話者 1", second: String = "說話者 2",
                           listen: (JobRunner) -> Void = { _ in }, meanwhile: @escaping @MainActor () throws -> Void) async throws -> MeetingNotes {
        StubProtocol.meanwhile = meanwhile
        StubProtocol.reply = """
            {"title":"\(first) 的進度","summary":[{"text":"\(first) 回報，\(second) 同意","time":"00:01"}],
             "people":[{"name":"\(first)","points":[{"text":"快取下週好","time":"00:01"}]},{"name":"\(second)","points":[{"text":"提議延後","time":"00:03"}]}],
             "decisions":[],"actionItems":[{"owner":"\(first)","task":"寫快取","due":"","time":"00:01"}],"openQuestions":[],"topics":[],"custom":[],
             "reviewItems":[{"question":"\(first) 是負責人嗎？","time":"00:01","yesNo":true},{"question":"\(first) 說的下週是哪一天？","time":"00:01","yesNo":false}]}
            """
        _ = try db.enqueue(id, kind: answers == nil ? .summarize : .revise)
        let job = try XCTUnwrap(db.claimNext(lane: .llm))
        let runner = JobRunner(db: db)
        listen(runner)
        _ = try await runner.summarize(job, lane: .llm, answers: answers, peopleOnly: peopleOnly, review: review)
        try db.finish(job.id!, status: .done)
        return try XCTUnwrap(db.meeting(id)?.decodedNotes)
    }

    func testSummaryUsesNamesChangedMeanwhile() async throws {
        let id = try insert()
        let notes = try await summarize(id) { try self.rename(id, 1, "小明"); try self.rename(id, 2, "小華") }
        XCTAssertEqual(try db.meeting(id)?.title, "小明 的進度")
        XCTAssertEqual(notes.summary.map(\.text), ["小明 回報，小華 同意"])
        XCTAssertEqual(notes.actionItems.map(\.owner), ["小明"])
        XCTAssertEqual(notes.people.map(\.name), ["小明", "小華"])
        XCTAssertFalse(try XCTUnwrap(db.meeting(id)?.notes).contains("說話者"))
        // 之後再改名照樣換得到
        try rename(id, 1, "王小明")
        XCTAssertEqual(try db.meeting(id)?.decodedNotes?.summary.map(\.text), ["王小明 回報，小華 同意"])
    }

    /// 「中文的字」是簡體：整理工具回的是繁體，資料庫的預設名稱是簡體（「说话者 1」），自己打的名字照打的
    func testSimplifiedNotesUseTheNewName() async throws {
        MeetingLanguage.testInterface = "zh-Hans"
        let id = try insert()
        let notes = try await summarize(id) { try self.rename(id, 1, "藍心") }
        XCTAssertEqual(notes.summary.map(\.text), ["藍心 回报，说话者 2 同意"])
        XCTAssertEqual(notes.people.map(\.name), ["藍心", "说话者 2"])
        let again = try await summarize(id, first: "藍心") { try self.rename(id, 1, "小華") }
        XCTAssertEqual(again.summary.map(\.text), ["小華 回报，说话者 2 同意"])
        // 「再找」：問過的題目寫的是「小華」，整理工具回的轉成「小华」，還是同一題
        let more = try await summarize(id, review: true, first: "小華") {}
        XCTAssertEqual(more.reviewItems.map(\.question), ["小華 是负责人吗？", "小華 说的下周是哪一天？"])
        // 依回答修正的期間略過的，不會又跑回來
        let revised = try await summarize(id, answers: [], first: "小華") { try self.db.dismissReviewItems(id, indexes: [0]) }
        XCTAssertEqual(revised.reviewItems.map(\.question), ["小华 说的下周是哪一天？"])
        // 之後再改名、合併：資料庫裡的名字是照打的，紀錄裡是簡體的寫法
        try rename(id, 1, "張偉")
        XCTAssertEqual(try db.meeting(id)?.decodedNotes?.summary.map(\.text), ["張偉 回报，说话者 2 同意"])
        try db.renameSpeaker(id, idx: 2, name: "說話者 2")
        _ = try db.mergeSpeakers(id, from: 2, into: 1, label: "合併")
        XCTAssertEqual(try db.meeting(id)?.decodedNotes?.summary.map(\.text), ["張偉 回报，張偉 同意"])
    }

    func testPeopleOnlyUsesTheNewName() async throws {
        var before = MeetingNotes(title: "週會")
        before.summary = [.init(text: "說話者 1 省錢", time: "00:01")]
        let id = try insert(before)
        let notes = try await summarize(id, peopleOnly: true) { try self.rename(id, 1, "小明") }
        XCTAssertEqual(notes.people.map(\.name), ["小明", "說話者 2"])
        XCTAssertEqual(notes.summary.map(\.text), ["小明 省錢"])
    }

    /// 再找不確定的地方：問過的題目（寫的是舊名字）照樣認得出來，新的題目寫新名字
    func testMoreReviewUsesTheNewName() async throws {
        var before = MeetingNotes(title: "週會")
        before.reviewItems = [.init(time: "00:01", question: "說話者 1 是負責人嗎？", yesNo: true)]
        let id = try insert(before)
        var found: [Int] = []
        let notes = try await summarize(id, review: true, listen: { $0.onMoreReview = { found.append($1) } }) { try self.rename(id, 1, "小明") }
        XCTAssertEqual(notes.reviewItems.map(\.question), ["小明 是負責人嗎？", "小明 說的下週是哪一天？"])
        XCTAssertEqual(found, [1])
    }

    /// 依回答修正：還沒回答的題目改到名字，不能當成已經確認拿掉；修正期間略過的照樣拿掉
    func testReviseKeepsOpenQuestionsAfterRename() async throws {
        var before = MeetingNotes(title: "週會")
        before.reviewItems = [.init(time: "00:01", question: "說話者 1 是負責人嗎？", yesNo: true),
                              .init(time: "00:01", question: "說話者 1 說的下週是哪一天？"), .init(time: "00:03", question: "延多久？")]
        let id = try insert(before)
        let notes = try await summarize(id, answers: [ReviewAnswer(time: "00:03", question: "延多久？", answer: "一週")]) {
            try self.rename(id, 1, "小明")
            try self.db.dismissReviewItems(id, indexes: [1])
        }
        XCTAssertEqual(notes.reviewItems.map(\.question), ["小明 是負責人嗎？"])
        XCTAssertEqual(notes.summary.map(\.text), ["小明 回報，說話者 2 同意"])
    }

    /// 修正期間在「人物」頁改名（不改這場的紀錄）、兩位同名只改了一位（紀錄裡的兩位都換了）：沒回答的題目都還在
    func testReviseKeepsOpenQuestionsWhenNotesDisagreeWithTheRename() async throws {
        var before = MeetingNotes(title: "週會")
        before.reviewItems = [.init(time: "00:01", question: "小明 是負責人嗎？", yesNo: true), .init(time: "00:03", question: "延多久？")]
        let answers = [ReviewAnswer(time: "00:03", question: "延多久？", answer: "一週")]

        let one = try insert(before)
        try db.renameSpeakerEverywhere(one, idx: 1, name: "小明", old: nil, learn: false)
        let person = try db.enrollVoiceprint(name: "小明", embedding: [1, 0])
        try await db.pool.write { try $0.execute(sql: "UPDATE speakers SET person_id = ? WHERE meeting_id = ? AND idx = 1", arguments: [person, one]) }
        let renamed = try await summarize(one, answers: answers, first: "小明") {
            try self.db.renamePerson(person, to: "王小明")
            try self.db.dismissReviewItems(one, indexes: [1])
        }
        XCTAssertEqual(renamed.reviewItems.map(\.question), ["王小明 是負責人嗎？", "王小明 說的下週是哪一天？"])

        let two = try insert(before)
        try db.renameSpeaker(two, idx: 1, name: "小明")
        try db.renameSpeaker(two, idx: 2, name: "小明")
        let same = try await summarize(two, answers: answers, first: "小明", second: "小明") { try self.rename(two, 2, "小華") }
        XCTAssertEqual(same.reviewItems.map(\.question), ["小明 是負責人嗎？", "小明 說的下週是哪一天？"])
    }
}
