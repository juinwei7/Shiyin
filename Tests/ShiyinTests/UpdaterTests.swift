import XCTest
@testable import Shiyin

/// 背景下載好、結束時換上（R169、design §142）：找到新版怎麼做、替換腳本
final class UpdaterTests: ShiyinTestCase {
    /// 更新資訊的版本會當成 updates/ 底下的資料夾名稱：只收數字和點（第九次 code review）
    func testPlainVersion() {
        XCTAssertTrue(Updater.isPlainVersion("6.3.4"))
        XCTAssertTrue(Updater.isPlainVersion("10.0"))
        XCTAssertFalse(Updater.isPlainVersion("99.0/../../../../Documents"))
        XCTAssertFalse(Updater.isPlainVersion(".."))
        XCTAssertFalse(Updater.isPlainVersion("6.3.4 "))
        XCTAssertFalse(Updater.isPlainVersion("v6.3.4"))
        XCTAssertFalse(Updater.isPlainVersion(""))
    }

    /// 啟動時只卸載真的掛著的 DMG：留下來的一般資料夾不能 detach -force（第十四次 code review）
    func testMountPoint() throws {
        let plain = root.appendingPathComponent("tmp/x/mnt", isDirectory: true)
        try FileManager.default.createDirectory(at: plain, withIntermediateDirectories: true)
        XCTAssertFalse(Updater.isMountPoint(plain))
        XCTAssertTrue(Updater.isMountPoint(URL(fileURLWithPath: "/")))
    }

    /// 放新的一版時只刪自己放的：同一個 SHIYIN_HOME 的另一份拾音放的留著（第十六次 code review）
    func testRemoveOwnStagedKeepsOtherCopy() throws {
        let updates = root.appendingPathComponent("updates", isDirectory: true)
        let fm = FileManager.default
        // 另一份拾音：B 是 6.3.3（還用得到 6.3.5），C 已經是 6.3.8（用不到 6.3.7），D 不在了（被搬走）
        let other = root.appendingPathComponent("B/拾.app"), updated = root.appendingPathComponent("C/拾.app")
        try makeApp(other, version: "6.3.3")
        try makeApp(updated, version: "6.3.8")
        let entries: [(String, String?)] = [("6.3.4", "/A/拾.app"), ("6.3.5", other.path), ("6.3.6", nil),
                                            ("6.3.7", updated.path), ("6.3.9", root.appendingPathComponent("D/拾.app").path)]
        for (name, target) in entries {
            let dir = updates.appendingPathComponent(name, isDirectory: true)
            try fm.createDirectory(at: dir, withIntermediateDirectories: true)
            if let target { try target.write(to: dir.appendingPathComponent("target"), atomically: true, encoding: .utf8) }
        }
        Updater.removeOwnStaged(in: updates, me: "/A/拾.app")
        XCTAssertEqual(try fm.contentsOfDirectory(atPath: updates.path).sorted(), ["6.3.5"],
                       "自己的、沒寫給誰的、那一份已經更新或不在了的刪掉，另一份還用得到的留著")
    }

    /// updates/ 的資料夾名稱是「版本@這一份拾音的代號」（第二十次 code review）
    func testStagedFolderNames() {
        XCTAssertEqual(Updater.versionOf(folder: "6.3.4@a1b2c3d4"), "6.3.4")
        XCTAssertEqual(Updater.versionOf(folder: "6.3.4"), "6.3.4")
        XCTAssertNil(Updater.versionOf(folder: "../x@a1b2c3d4"))
        XCTAssertNil(Updater.versionOf(folder: "@a1b2c3d4"))
        XCTAssertEqual(Updater.copyTag("/Applications/拾.app").count, 8)
        XCTAssertNotEqual(Updater.copyTag("/Applications/拾.app"), Updater.copyTag("/Users/x/Desktop/拾.app"))
        XCTAssertEqual(Updater.copyTag("/Applications/拾.app"), Updater.copyTag("/Applications/拾.app"))
    }

    /// 背景的檢查、下載被睡眠、斷線打斷的不算失敗（R169.11）：只算連線類的錯誤、只算背景的
    func testNetworkPause() {
        let lost = URLError(.networkConnectionLost)
        func paused(_ error: Error, user: Bool = false, offline: Bool = false, slept: Bool = false) -> Bool {
            Updater.isNetworkPause(error, userInitiated: user, offline: offline, slept: slept)
        }
        XCTAssertTrue(paused(lost, offline: true))
        XCTAssertTrue(paused(lost, slept: true))
        XCTAssertTrue(paused(URLError(.timedOut), slept: true))
        // 有網路、沒睡著還是連不到：真的失敗
        XCTAssertFalse(paused(lost))
        XCTAssertFalse(paused(URLError(.notConnectedToInternet)))
        // 使用者按的照樣算（他在等結果）
        XCTAssertFalse(paused(lost, user: true, offline: true, slept: true))
        // 伺服器回錯誤碼、下載的檔案不對、簽章不符：就算剛好沒有網路也照樣算
        XCTAssertFalse(paused(Updater.UpdateError.http(503), offline: true, slept: true))
        XCTAssertFalse(paused(Updater.UpdateError.checksum, offline: true))
        XCTAssertFalse(paused(Updater.UpdateError.signature("x"), slept: true))
        XCTAssertFalse(paused(CancellationError(), offline: true))
        // 沒算成失敗的還是歸在「下載」，分類本身不變（R149.4）
        XCTAssertEqual(Updater.failureReason(lost), .download)
    }

    /// 睡著過：會繼續走的時鐘比睡著就停的多走超過 3 秒；差一點點（兩次讀時鐘之間）不算
    func testSleepWatch() {
        XCTAssertFalse(Updater.SleepWatch.slept(wall: .seconds(60), awake: .seconds(60)))
        XCTAssertFalse(Updater.SleepWatch.slept(wall: .milliseconds(20_500), awake: .seconds(20)))
        XCTAssertTrue(Updater.SleepWatch.slept(wall: .seconds(3600), awake: .seconds(12)))
        XCTAssertTrue(Updater.SleepWatch.slept(wall: .seconds(24), awake: .seconds(20)))
        XCTAssertFalse(Updater.SleepWatch().slept)
    }

    func testNewVersionAction() {
        func action(staged: String? = nil, user: Bool = false, recording: Bool = false, canReplace: Bool = true, metered: Bool = false) -> Updater.NewVersionAction {
            Updater.action(for: "9.1.0", staged: staged, userInitiated: user, recording: recording, canReplace: canReplace, metered: metered)
        }
        XCTAssertEqual(action(), .stage)
        XCTAssertEqual(action(user: true), .stage)
        // 已經放好同一版：自動檢查不做事，手動檢查再問一次（R169.6）
        XCTAssertEqual(action(staged: "9.1.0"), .nothing)
        XCTAssertEqual(action(staged: "9.1.0", user: true), .offerAgain)
        // 放好的是舊的那版：下載新的
        XCTAssertEqual(action(staged: "9.0.0"), .stage)
        // 行動網路、低數據模式、不能寫入的資料夾：照 R10.6 先問（R169.4）
        XCTAssertEqual(action(metered: true), .ask)
        XCTAssertEqual(action(canReplace: false), .ask)
        XCTAssertEqual(action(user: true, metered: true), .ask)
        // 錄音中：自動的錄完再說（行動網路、不能寫入的也是，錄完才問，不在會議中跳出來），手動的先問（R169.5）
        XCTAssertEqual(action(recording: true), .waitThenStage)
        XCTAssertEqual(action(recording: true, metered: true), .waitThenStage)
        XCTAssertEqual(action(recording: true, canReplace: false), .waitThenStage)
        XCTAssertEqual(action(user: true, recording: true), .ask)
        XCTAssertEqual(action(user: true, recording: true, metered: true), .ask)
    }

    // MARK: 替換腳本（design §142.4）

    private var root: URL!

    override func setUpWithError() throws {
        try super.setUpWithError()
        root = FileManager.default.temporaryDirectory.appendingPathComponent("shiyin-updater-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        // 不能寫入的測試把權限改回來才刪得掉
        try? FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: root.appendingPathComponent("Apps 應用程式").path)
        try? FileManager.default.removeItem(at: root)
        try super.tearDownWithError()
    }

    /// 假的 app：Contents/version 寫版本，用來看換了沒
    private func makeApp(_ url: URL, version: String) throws {
        let contents = url.appendingPathComponent("Contents", isDirectory: true)
        try FileManager.default.createDirectory(at: contents.appendingPathComponent("MacOS"), withIntermediateDirectories: true)
        try version.write(to: contents.appendingPathComponent("version"), atomically: true, encoding: .utf8)
        let plist = try PropertyListSerialization.data(fromPropertyList: ["CFBundleShortVersionString": version], format: .xml, options: 0)
        try plist.write(to: contents.appendingPathComponent("Info.plist"))
    }

    private func version(_ app: URL) -> String? {
        try? String(contentsOf: app.appendingPathComponent("Contents/version"), encoding: .utf8)
    }

    /// 目標放在有空白、中文的資料夾（使用者的拾音可能改過名字、放在桌面）
    private func layout() throws -> (target: URL, work: URL, staged: URL) {
        let apps = root.appendingPathComponent("Apps 應用程式", isDirectory: true)
        let target = apps.appendingPathComponent("拾.app", isDirectory: true)
        let work = root.appendingPathComponent("updates/9.1.0", isDirectory: true)
        let staged = work.appendingPathComponent("Shiyin.staged", isDirectory: true)
        try makeApp(target, version: "old")
        try makeApp(staged, version: "new")
        return (target, work, staged)
    }

    /// 已經結束的程序的 pid：腳本不用等
    private func exitedPid() throws -> Int32 {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/bin/true")
        try p.run()
        p.waitUntilExit()
        return p.processIdentifier
    }

    private func run(target: URL, work: URL, staged: URL, expected: String = "old") throws {
        // 從 Finder 打開的拾音沒有 LANG：C locale 的 ps 會把「拾.app」跳脫掉（code review 2026-12-22），測試照那樣跑
        let script = try Updater.launchReplacement(staged: staged, target: target, work: work, relaunch: false, expected: expected, pid: exitedPid(),
                                                   environment: ["PATH": "/usr/bin:/bin:/usr/sbin:/sbin"])
        script.waitUntilExit()
        if let file = script.arguments?.first { try? FileManager.default.removeItem(atPath: file) }
    }

    private func leftovers(_ target: URL) -> [String] {
        let names = (try? FileManager.default.contentsOfDirectory(atPath: target.deletingLastPathComponent().path)) ?? []
        return names.filter { $0 != target.lastPathComponent }.sorted()
    }

    func testReplacementSwapsAndCleansUp() throws {
        let (target, work, staged) = try layout()
        try run(target: target, work: work, staged: staged)
        XCTAssertEqual(version(target), "new")
        XCTAssertEqual(leftovers(target), [], "備份、複製到一半的都要刪掉")
        XCTAssertFalse(FileManager.default.fileExists(atPath: work.path), "換好之後放好的新版刪掉")
    }

    /// 結束之後使用者自己裝了別的版本：不換回放好的那一版（code review 2026-12-22）
    func testReplacementSkipsWhenUserInstalledAnother() throws {
        let (target, work, staged) = try layout()
        try run(target: target, work: work, staged: staged, expected: "6.3.3")
        XCTAssertEqual(version(target), "old", "使用者裝的不能被換掉")
        XCTAssertEqual(leftovers(target), [])
        XCTAssertTrue(FileManager.default.fileExists(atPath: staged.path), "放好的留著，下次打開時決定")
    }

    /// 在目標的 Contents/MacOS/Shiyin 跑一個會等的程式（等於拾音在跑）。複製 /bin/sleep 會被系統殺掉（平台的程式），自己編一個
    private func startFakeShiyin(in target: URL, arguments: [String]) throws -> Process {
        let source = root.appendingPathComponent("wait.c")
        try "#include <unistd.h>\nint main(void) { sleep(30); return 0; }\n".write(to: source, atomically: true, encoding: .utf8)
        let binary = target.appendingPathComponent("Contents/MacOS/Shiyin")
        let cc = Process()
        cc.executableURL = URL(fileURLWithPath: "/usr/bin/clang")
        cc.arguments = ["-o", binary.path, source.path]
        try cc.run()
        cc.waitUntilExit()
        try XCTSkipUnless(cc.terminationStatus == 0, "沒有 clang")
        let process = Process()
        process.executableURL = binary
        process.arguments = arguments
        try process.run()
        Thread.sleep(forTimeInterval: 0.3)
        return process
    }

    /// 剛結束又打開了（目標裡有程式在跑）：這次不換，放好的留著，下次結束再換（R169.3）
    func testReplacementSkipsWhenReopened() throws {
        let (target, work, staged) = try layout()
        let reopened = try startFakeShiyin(in: target, arguments: [])
        defer { reopened.terminate() }

        try run(target: target, work: work, staged: staged)
        XCTAssertEqual(version(target), "old")
        XCTAssertEqual(leftovers(target), [])
        XCTAssertEqual(version(staged), "new", "放好的新版留著")
    }

    /// AI 工具開著的 MCP 伺服器（同一個執行檔加 --mcp）不算又打開了：照樣換（code review 2026-12-22）
    func testReplacementIgnoresMCPServer() throws {
        let (target, work, staged) = try layout()
        let mcp = try startFakeShiyin(in: target, arguments: ["--mcp"])
        defer { mcp.terminate() }

        try run(target: target, work: work, staged: staged)
        XCTAssertEqual(version(target), "new")
        XCTAssertEqual(leftovers(target), [])
    }

    /// 換不了（資料夾不能寫入）：舊版留在原位，放好的留著
    func testReplacementKeepsOldWhenFolderIsReadOnly() throws {
        let (target, work, staged) = try layout()
        try FileManager.default.setAttributes([.posixPermissions: 0o555], ofItemAtPath: target.deletingLastPathComponent().path)
        try run(target: target, work: work, staged: staged)
        XCTAssertEqual(version(target), "old")
        XCTAssertEqual(leftovers(target), [])
        XCTAssertEqual(version(staged), "new")
    }
}
