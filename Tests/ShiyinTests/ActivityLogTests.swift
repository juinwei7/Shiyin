import XCTest
@testable import Shiyin

/// 動態（design §123）：公告的檢查（跟 Windows 共用 shared/fixtures/announcements.json）、合併、保留、看過
@MainActor
final class ActivityLogTests: ShiyinTestCase {
    private func fixture() throws -> [[String: Any]] {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("shared/fixtures/announcements.json")
        let root = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
        return try XCTUnwrap(root["cases"] as? [[String: Any]])
    }

    func testAnnouncementRulesMatchFixture() throws {
        for testCase in try fixture() {
            let name = testCase["name"] as? String ?? ""
            let input = try JSONSerialization.data(withJSONObject: testCase["input"] ?? [:])
            let parsed = ActivityLog.parseAnnouncements(input, server: "s")
            let expected = testCase["expected"] as? [[String: Any]] ?? []
            XCTAssertEqual(parsed.count, expected.count, name)
            for (got, want) in zip(parsed, expected) {
                XCTAssertEqual(got.server, "s", name)
                XCTAssertEqual(got.id, want["id"] as? String, name)
                XCTAssertEqual(got.level.rawValue, want["level"] as? String, name)
                XCTAssertEqual(got.title, want["title"] as? String, name)
                XCTAssertEqual(got.body, want["body"] as? String, name)
                XCTAssertEqual(got.url?.absoluteString, want["url"] as? String, name)
                for (date, key) in [(got.publishedAt, "publishedAt"), (got.startsAt, "startsAt"), (got.endsAt, "endsAt")] {
                    if let seconds = want[key] as? Double {
                        XCTAssertEqual(try XCTUnwrap(date, "\(name) \(key)").timeIntervalSince1970, seconds, accuracy: 0.001, "\(name) \(key)")
                    } else {
                        XCTAssertNil(date, "\(name) \(key)")
                    }
                }
            }
        }
    }

    private func temporaryLog() -> (ActivityLog, URL) {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("activity-\(UUID().uuidString).json")
        return (ActivityLog(file: file), file)
    }

    private func announcement(_ id: String, server: String = "s", title: String? = nil) -> ActivityLog.Announcement {
        .init(server: server, id: id, level: .info, title: title ?? "公告 \(id)", body: "", url: nil, publishedAt: nil, startsAt: nil, endsAt: nil)
    }

    /// 新的加、改了更新（不再算新的）、沒拿到的拿掉、刪過的不再加、別台伺服器的拿掉
    func testMergeAnnouncements() {
        let (log, file) = temporaryLog()
        defer { try? FileManager.default.removeItem(at: file) }
        log.jobFinished(.transcribed, meetingId: 1, title: "週會")
        var added = log.mergeAnnouncements([announcement("a"), announcement("b")], server: "s")
        XCTAssertEqual(added.map { $0.announcement?.id }, ["a", "b"])
        XCTAssertEqual(log.items.map(\.kind), [.announcement, .announcement, .transcribed])

        _ = log.opened()
        added = log.mergeAnnouncements([announcement("a", title: "改過的標題"), announcement("b")], server: "s")
        XCTAssertEqual(added.count, 0)
        XCTAssertEqual(log.items.first?.announcement?.title, "改過的標題")
        XCTAssertFalse(log.hasUnseen, "內容改了不算新的")

        log.mergeAnnouncements([announcement("a")], server: "s")
        XCTAssertEqual(log.items.compactMap { $0.announcement?.id }, ["a"], "撤掉的拿掉")

        log.delete(log.items[0].id)
        XCTAssertEqual(log.mergeAnnouncements([announcement("a")], server: "s").count, 0, "刪過的不再加")

        log.mergeAnnouncements([announcement("c")], server: "s")
        log.mergeAnnouncements([announcement("z", server: "t")], server: "t")
        XCTAssertEqual(log.items.compactMap { $0.announcement?.id }, ["z"], "換了伺服器，原本那台的拿掉")
        log.mergeAnnouncements([], server: nil)
        XCTAssertEqual(log.items.map(\.kind), [.transcribed], "登出：公告都拿掉，這台的事留著")
    }

    /// 存檔再讀回來一樣；看過的時間、刪過的公告也留著
    func testSaveAndLoad() {
        let (log, file) = temporaryLog()
        defer { try? FileManager.default.removeItem(at: file) }
        log.recorded(meetingId: 3, title: "訪談", reason: "idle")
        log.shared(id: "sh1", title: "週會", from: "王小明", updated: false)
        log.shared(id: "sh1", title: "週會", from: "王小明", updated: true)
        log.mergeAnnouncements([announcement("a"), announcement("b")], server: "s")
        log.delete(log.items.first { $0.announcement?.id == "b" }!.id)
        _ = log.opened()
        let reloaded = ActivityLog(file: file)
        // 時間存到毫秒
        func dateless(_ items: [ActivityLog.Item]) -> [ActivityLog.Item] { items.map { var item = $0; item.date = .distantPast; return item } }
        XCTAssertEqual(dateless(reloaded.items), dateless(log.items))
        for (a, b) in zip(reloaded.items, log.items) { XCTAssertEqual(a.date.timeIntervalSince1970, b.date.timeIntervalSince1970, accuracy: 0.002) }
        XCTAssertEqual(reloaded.items.filter { $0.kind == .shared }.count, 1, "同一場分享只留最新的")
        XCTAssertEqual(reloaded.lastSeen.timeIntervalSince1970, log.lastSeen.timeIntervalSince1970, accuracy: 0.01)
        XCTAssertEqual(reloaded.mergeAnnouncements([announcement("a"), announcement("b")], server: "s").count, 0)
    }

    /// 打開時新的那幾條照樣標著，之後算看過；開著時進來的新的算沒看過
    func testOpened() {
        let (log, file) = temporaryLog()
        defer { try? FileManager.default.removeItem(at: file) }
        log.jobFinished(.transcribed, meetingId: 1, title: "週會")
        XCTAssertTrue(log.hasUnseen)
        XCTAssertEqual(log.opened(), [log.items[0].id])
        XCTAssertFalse(log.hasUnseen)
        log.jobFinished(.summarized, meetingId: 1, title: "週會", detail: "2")
        XCTAssertTrue(log.hasUnseen)
    }

    /// 壞掉的檔案當成空的；讀不懂的一條略過，其他照讀
    func testBrokenFile() throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("activity-\(UUID().uuidString).json")
        defer { try? FileManager.default.removeItem(at: file) }
        try Data("不是 JSON".utf8).write(to: file)
        XCTAssertEqual(ActivityLog(file: file).items.count, 0)
        let now = ISO8601DateFormatter().string(from: Date())
        try Data("""
        {"version":1,"items":[{"id":"x","kind":"later","date":"\(now)"},{"id":"y","kind":"transcribed","date":"\(now)","meetingId":2,"title":"週會"}]}
        """.utf8).write(to: file)
        XCTAssertEqual(ActivityLog(file: file).items.map(\.id), ["y"])
    }

    /// 最多 200 條、30 天內
    func testRetention() throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("activity-\(UUID().uuidString).json")
        defer { try? FileManager.default.removeItem(at: file) }
        let formatter = ISO8601DateFormatter()
        let old = formatter.string(from: Date().addingTimeInterval(-31 * 86400))
        let recent = formatter.string(from: Date().addingTimeInterval(-86400))
        let items = (0..<210).map { #"{"id":"r\#($0)","kind":"transcribed","date":"\#(recent)"}"# } + [#"{"id":"old","kind":"transcribed","date":"\#(old)"}"#]
        try Data(#"{"version":1,"items":[\#(items.joined(separator: ","))]}"#.utf8).write(to: file)
        let log = ActivityLog(file: file)
        XCTAssertEqual(log.items.count, 200)
        XCTAssertFalse(log.items.contains { $0.id == "old" })
    }

    /// 雲端的 push 欄位（只有 true 才算）；簡體介面把伺服器給的繁體轉成簡體（design §123.2）
    func testPushFlagAndSimplified() throws {
        let data = Data(#"{"announcements":[{"id":"p","title":"系統維護","body":"錄音不受影響","push":true},{"id":"q","title":"x","push":"true"}]}"#.utf8)
        let list = ActivityLog.parseAnnouncements(data, server: "s")
        XCTAssertEqual(list.map(\.push), [true, nil])
        MeetingLanguage.testInterface = "zh-Hans"
        defer { MeetingLanguage.testInterface = "zh-Hant" }
        XCTAssertEqual(list[0].shownTitle, "系统维护")
        XCTAssertEqual(list[0].summary, "录音不受影响")
    }

    func testDisplay() {
        let recorded = ActivityLog.Item(id: "1", kind: .recorded, date: Date(), meetingId: 9, title: "訪談", detail: "meetingEnd")
        XCTAssertEqual(recorded.display(meeting: nil).title, "錄音完成")
        XCTAssertEqual(recorded.display(meeting: nil).detail, "訪談\n會議結束，已自動停止")
        let failed = ActivityLog.Item(id: "2", kind: .transcribeFailed, date: Date(), meetingId: 9, title: "訪談", detail: "連不上")
        XCTAssertEqual(failed.display(meeting: nil).detail, "訪談：連不上")
        var maintenance = announcement("m")
        maintenance.level = .maintenance
        maintenance.body = "\n第一段\n第二段"
        XCTAssertEqual(maintenance.summary, "第一段")
        let calendar = Calendar.current
        let now = calendar.date(from: DateComponents(year: 2026, month: 12, day: 2, hour: 15))!
        XCTAssertEqual(ActivityLog.when(now.addingTimeInterval(-30), now: now), "剛剛")
        XCTAssertEqual(ActivityLog.when(now.addingTimeInterval(-86400), now: now), "昨天")
    }
}
