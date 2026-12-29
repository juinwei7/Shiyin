import XCTest
@testable import Shiyin

/// 子程序的收尾（design §20.14）：孫程序開著管線、逾時、取消都要回得來
final class SubprocessTests: ShiyinTestCase {
    private let shell = URL(fileURLWithPath: "/bin/sh")

    private func elapsed(_ work: () async throws -> Void) async rethrows -> TimeInterval {
        let start = Date()
        try await work()
        return Date().timeIntervalSince(start)
    }

    /// 子程序結束了、背景的孫程序還開著 stdout：等管線的時間到了就用已經讀到的回去
    func testReturnsWhenGrandchildKeepsPipeOpen() async throws {
        var result: SubprocessResult?
        let seconds = try await elapsed {
            result = try await Subprocess(shell, ["-c", "sleep 20 & echo done; echo oops >&2"], environment: [:]).run(timeout: 15)
        }
        XCTAssertLessThan(seconds, 8)
        XCTAssertEqual(result?.succeeded, true)
        XCTAssertEqual(String(decoding: result?.stdout ?? Data(), as: UTF8.self), "done\n")
        XCTAssertEqual(result?.stderr, "oops\n")
    }

    /// 逾時：孫程序開著管線也要丟出逾時，不是卡到孫程序結束
    func testTimeoutWithGrandchild() async {
        var thrown: Error?
        let seconds = await elapsed {
            do {
                _ = try await Subprocess(shell, ["-c", "sleep 20 & sleep 20"], environment: [:]).run(timeout: 1)
            } catch { thrown = error }
        }
        XCTAssertLessThan(seconds, 9)
        guard case SubprocessError.timeout? = thrown else { return XCTFail("要丟出逾時，拿到 \(String(describing: thrown))") }
    }

    /// 輸入開著：收到回答再寫下一句，關掉輸入子程序才結束（一問一答，design §149.2）
    func testKeepsInputOpen() async throws {
        let process = Subprocess(shell, ["-c", "while read -r line; do echo \"got $line\"; done; echo bye"], environment: [:])
        let result = try await process.run(input: Data("1\n".utf8), keepsInputOpen: true, timeout: 10) { line in
            if line == "got 1" { process.write(Data("2\n".utf8)) }
            if line == "got 2" { process.closeInput() }
        }
        XCTAssertTrue(result.succeeded)
        XCTAssertEqual(String(decoding: result.stdout, as: UTF8.self), "got 1\ngot 2\nbye\n")
        // 結束之後再寫：什麼都不做、不會當掉
        process.write(Data("3\n".utf8))
        process.closeInput()
    }

    /// 取消 Task 會結束子程序
    func testCancellationTerminates() async throws {
        let process = Subprocess(shell, ["-c", "exec sleep 20"], environment: [:])
        let task = Task { try await process.run() }
        try await Task.sleep(for: .milliseconds(300))
        let seconds = try await elapsed {
            task.cancel()
            let result = try await task.value
            XCTAssertFalse(result.succeeded)
        }
        XCTAssertLessThan(seconds, 5)
    }

    /// 開始前就取消：子程序一開始就被結束
    func testCancelledBeforeStart() async throws {
        let task = Task {
            try? await Task.sleep(for: .seconds(60))   // 被取消後才往下
            return try await Subprocess(self.shell, ["-c", "exec sleep 20"], environment: [:]).run()
        }
        task.cancel()
        let seconds = try await elapsed {
            let result = try await task.value
            XCTAssertFalse(result.succeeded)
        }
        XCTAssertLessThan(seconds, 5)
    }

    /// 一般情況照舊：輸入、逐行、結束碼
    func testInputLinesAndStatus() async throws {
        let lines = OSAllocatedUnfairLockBox<[String]>([])
        let result = try await Subprocess(shell, ["-c", "cat; exit 3"], environment: [:])
            .run(input: Data("a\nb".utf8), timeout: 10) { line in lines.withLock { $0.append(line) } }
        XCTAssertEqual(result.status, 3)
        XCTAssertFalse(result.succeeded)
        XCTAssertEqual(lines.withLock { $0 }, ["a", "b"])
    }
}

/// 測試裡跨執行緒收集的小盒子
final class OSAllocatedUnfairLockBox<Value>: @unchecked Sendable {
    private let lock = NSLock()
    private var value: Value
    init(_ value: Value) { self.value = value }
    func withLock<R>(_ body: (inout Value) -> R) -> R { lock.withLock { body(&value) } }
}
