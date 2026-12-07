import XCTest
@testable import Shiyin

final class SmallLogicTests: ShiyinTestCase {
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

    @MainActor func testVersionCompare() {
        XCTAssertTrue(Updater.isNewer("3.0.10", than: "3.0.9"))
        XCTAssertTrue(Updater.isNewer("5.6", than: "5.5.2"))
        XCTAssertFalse(Updater.isNewer("5.5.2", than: "5.5.2"))
        XCTAssertFalse(Updater.isNewer("5.5", than: "5.5.0"))
        XCTAssertFalse(Updater.isNewer("5.5.1", than: "5.5.2"))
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
}
