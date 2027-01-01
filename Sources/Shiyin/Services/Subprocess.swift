import Foundation

struct SubprocessResult {
    var status: Int32
    var reason: Process.TerminationReason
    var stdout: Data
    var stderr: String

    var succeeded: Bool { reason == .exit && status == 0 }

    /// 錯誤訊息只取 stderr 的結尾，不帶逐字稿內容（design §4.1、§6.2）
    func stderrTail(_ limit: Int) -> String {
        let trimmed = stderr.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.count > limit ? "…" + String(trimmed.suffix(limit)) : trimmed
    }
}

enum SubprocessError: LocalizedError {
    case timeout(Int)

    var errorDescription: String? {
        switch self {
        case .timeout(let minutes): return String(localized: "執行超過 \(minutes) 分鐘，已停止")
        }
    }
}

/// 執行外部程式。一律用參數陣列，不經過 shell（N1）。
/// stdout 可以逐行回呼（轉錄進度），stderr 全部收集。
final class Subprocess: @unchecked Sendable {
    let process = Process()
    private let lock = NSLock()
    private var lineBuffer = Data()
    private var stdoutData = Data()
    private var stderrData = Data()
    private var onLine: (@Sendable (String) -> Void)?
    private var timedOut = false
    private var cancelled = false
    private var resumed = false
    /// 寫標準輸入照順序來；大的輸入（圖片）會等子程序讀，不佔別的執行緒
    private let inputQueue = DispatchQueue(label: "com.weiwei.shiyin.subprocess.input")
    private var inputHandle: FileHandle?

    /// 子程序結束後等管線讀完的時間（design §20.14）：孫程序還開著 stdout、stderr 時管線不會關，
    /// 等到這麼久就用已經讀到的回去，不然整理會卡到孫程序結束
    static let drainGrace: TimeInterval = 2

    init(_ executable: URL, _ arguments: [String], environment: [String: String]? = nil, directory: URL? = nil) {
        process.executableURL = executable
        process.arguments = arguments
        process.environment = environment ?? Paths.subprocessEnvironment()
        if let directory { process.currentDirectoryURL = directory }
    }

    /// 這個 Task 被取消時會結束子程序（回來的是被訊號結束的結果，呼叫端照原本的方式看 `Task.isCancelled`）。
    /// keepsInputOpen：寫完 input 不關標準輸入，之後用 `write` 再寫、`closeInput` 關掉（一問一答的 `codex app-server`，design §149.2）
    func run(input: Data? = nil, keepsInputOpen: Bool = false, timeout: TimeInterval? = nil,
             onLine: (@Sendable (String) -> Void)? = nil) async throws -> SubprocessResult {
        try await withTaskCancellationHandler {
            try await start(input: input, keepsInputOpen: keepsInputOpen, timeout: timeout, onLine: onLine)
        } onCancel: {
            lock.withLock { cancelled = true }
            terminate()
        }
    }

    /// 再寫一段到標準輸入（`keepsInputOpen` 時）；子程序已經結束就什麼都不做
    func write(_ data: Data) {
        inputQueue.async { try? self.inputHandle?.write(contentsOf: data) }
    }

    func closeInput() {
        inputQueue.async {
            try? self.inputHandle?.close()
            self.inputHandle = nil
        }
    }

    private func start(input: Data?, keepsInputOpen: Bool, timeout: TimeInterval?,
                       onLine: (@Sendable (String) -> Void)?) async throws -> SubprocessResult {
        self.onLine = onLine
        let outPipe = Pipe(), errPipe = Pipe()
        process.standardOutput = outPipe
        process.standardError = errPipe
        let inPipe = input == nil ? nil : Pipe()
        process.standardInput = inPipe ?? FileHandle.nullDevice

        let group = DispatchGroup()
        group.enter()
        DispatchQueue.global().async {
            let handle = outPipe.fileHandleForReading
            while true {
                let chunk = handle.availableData
                if chunk.isEmpty { break }
                self.appendStdout(chunk)
            }
            self.flushLine()
            group.leave()
        }
        group.enter()
        DispatchQueue.global().async {
            // 一段一段收：管線一直沒關時（孫程序開著），已經讀到的也拿得到
            let handle = errPipe.fileHandleForReading
            while true {
                let chunk = handle.availableData
                if chunk.isEmpty { break }
                self.lock.withLock { self.stderrData.append(chunk) }
            }
            group.leave()
        }

        return try await withCheckedThrowingContinuation { continuation in
            // 只回去一次：管線讀完、等管線逾時，誰先到算誰的
            let finish: @Sendable () -> Void = {
                let outcome: Result<SubprocessResult, Error>? = self.lock.withLock {
                    guard !self.resumed else { return nil }
                    self.resumed = true
                    // 回呼裡常抓著這個 Subprocess（問到了就關輸入）：不放掉會互相留著，管線的檔案代號也不會還
                    self.onLine = nil
                    if self.timedOut, let timeout { return .failure(SubprocessError.timeout(Int(timeout / 60))) }
                    return .success(SubprocessResult(status: self.process.terminationStatus,
                                                     reason: self.process.terminationReason,
                                                     stdout: self.stdoutData,
                                                     stderr: String(decoding: self.stderrData, as: UTF8.self)))
                }
                if let outcome { continuation.resume(with: outcome) }
            }
            process.terminationHandler = { _ in
                group.notify(queue: .global(), execute: finish)
                DispatchQueue.global().asyncAfter(deadline: .now() + Self.drainGrace, execute: finish)
            }
            do {
                try process.run()
            } catch {
                process.terminationHandler = nil
                try? outPipe.fileHandleForWriting.close()
                try? errPipe.fileHandleForWriting.close()
                lock.withLock {
                    resumed = true
                    self.onLine = nil
                }
                continuation.resume(throwing: error)
                return
            }
            // 還沒開始就被取消：onCancel 那次 terminate 時子程序還不在
            if lock.withLock({ cancelled }) { terminate() }
            if let input, let inPipe {
                // 子程序先結束時寫入只回傳錯誤，不送 SIGPIPE（design §20.1）
                _ = fcntl(inPipe.fileHandleForWriting.fileDescriptor, F_SETNOSIGPIPE, 1)
                inputQueue.async { self.inputHandle = inPipe.fileHandleForWriting }
                write(input)
                if !keepsInputOpen { closeInput() }
            }
            if let timeout {
                DispatchQueue.global().asyncAfter(deadline: .now() + timeout) { [weak self] in
                    guard let self, self.process.isRunning else { return }
                    self.lock.withLock { self.timedOut = true }
                    self.terminate()
                }
            }
        }
    }

    /// 先送 SIGTERM，3 秒內沒結束就 SIGKILL（design §4）
    func terminate() {
        guard process.isRunning else { return }
        process.terminate()
        let pid = process.processIdentifier
        DispatchQueue.global().asyncAfter(deadline: .now() + 3) { [weak self] in
            if self?.process.isRunning == true { kill(pid, SIGKILL) }
        }
    }

    private func appendStdout(_ chunk: Data) {
        var lines: [String] = []
        let onLine = lock.withLock {
            stdoutData.append(chunk)
            guard let onLine = self.onLine else { return nil as (@Sendable (String) -> Void)? }
            lineBuffer.append(chunk)
            while let newline = lineBuffer.firstIndex(of: 0x0A) {
                lines.append(String(decoding: lineBuffer[lineBuffer.startIndex..<newline], as: UTF8.self))
                lineBuffer.removeSubrange(lineBuffer.startIndex...newline)
            }
            return onLine
        }
        if let onLine { lines.forEach(onLine) }
    }

    private func flushLine() {
        let last: (onLine: @Sendable (String) -> Void, text: String)? = lock.withLock {
            guard let onLine, !lineBuffer.isEmpty else { return nil }
            defer { lineBuffer.removeAll() }
            return (onLine, String(decoding: lineBuffer, as: UTF8.self))
        }
        if let last { last.onLine(last.text) }
    }
}
