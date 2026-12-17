import Foundation
import XCTest
@testable import Shiyin

/// 分塊上傳卡住（R165、design §36.2）：本機開一個真的 TCP 伺服器，收一點就不讀、收完不回，看 sendUpload 幾秒內丟「連不上」；
/// 正常回應的照樣傳完
final class UploadStallTests: XCTestCase {
    /// 一次接一個連線：讀完標頭，照 mode 讀本體、回應
    final class TinyServer: @unchecked Sendable {
        enum Mode { case respond, stallAfter(Int), hangAfterBody }
        let port: UInt16
        private let listener: Int32
        private let mode: Mode
        private var clients: [Int32] = []
        private var closed = false
        private let lock = NSLock()

        init(_ mode: Mode) throws {
            self.mode = mode
            let fd = Darwin.socket(AF_INET, SOCK_STREAM, 0)
            var small: Int32 = 16 * 1024   // 收的緩衝小一點，不讀時送的那邊很快就塞住
            setsockopt(fd, SOL_SOCKET, SO_RCVBUF, &small, socklen_t(MemoryLayout<Int32>.size))
            var address = sockaddr_in()
            address.sin_family = sa_family_t(AF_INET)
            address.sin_addr.s_addr = inet_addr("127.0.0.1")
            address.sin_port = 0
            var length = socklen_t(MemoryLayout<sockaddr_in>.size)
            let bound = withUnsafeMutablePointer(to: &address) { pointer in
                pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.bind(fd, $0, length) == 0 && Darwin.listen(fd, 4) == 0 && getsockname(fd, $0, &length) == 0 }
            }
            guard bound else { Darwin.close(fd); throw POSIXError(.EADDRINUSE) }
            listener = fd
            port = UInt16(bigEndian: address.sin_port)
            Thread.detachNewThread { [self] in serve() }
        }

        /// 關掉之後 accept 回來的連線一律丟掉（關掉的 fd 號碼可能給下一個測試的伺服器用）
        func close() {
            lock.withLock {
                closed = true
                Darwin.shutdown(listener, SHUT_RDWR)
                Darwin.close(listener)
                clients.forEach { _ = Darwin.close($0) }
            }
        }

        private func serve() {
            while true {
                let client = Darwin.accept(listener, nil, nil)
                guard client >= 0 else { return }
                let accepted = lock.withLock { () -> Bool in
                    if closed { return false }
                    clients.append(client)
                    return true
                }
                guard accepted else { Darwin.close(client); return }
                Thread.detachNewThread { [self] in handle(client) }
            }
        }

        private func handle(_ client: Int32) {
            var buffer = [UInt8](repeating: 0, count: 64 * 1024)
            var head = Data()
            while head.range(of: Data("\r\n\r\n".utf8)) == nil {
                let n = Darwin.read(client, &buffer, buffer.count)
                guard n > 0 else { return }
                head.append(contentsOf: buffer[0..<n])
            }
            let split = head.range(of: Data("\r\n\r\n".utf8))!
            let text = String(decoding: head[..<split.lowerBound], as: UTF8.self).lowercased()
            let length = text.split(separator: "\r\n").first { $0.hasPrefix("content-length:") }.flatMap { Int($0.dropFirst(15).trimmingCharacters(in: .whitespaces)) } ?? 0
            var received = head.count - split.upperBound
            let limit: Int
            switch mode {
            case .stallAfter(let bytes): limit = bytes
            case .respond, .hangAfterBody: limit = length
            }
            while received < min(limit, length) {
                let n = Darwin.read(client, &buffer, min(buffer.count, min(limit, length) - received))
                guard n > 0 else { return }
                received += n
            }
            guard case .respond = mode else { return }   // 不讀、不回：連線留著，等對方放棄
            let response = "HTTP/1.1 204 No Content\r\nUpload-Offset: \(received)\r\nContent-Length: 0\r\n\r\n"
            _ = response.withCString { Darwin.write(client, $0, strlen($0)) }
        }
    }

    private func upload(_ server: TinyServer, bytes: Int, limits: UploadWatch.Limits) async throws -> HTTPURLResponse {
        var request = URLRequest(url: URL(string: "http://127.0.0.1:\(server.port)/api/v1/transcriptions/x/audio")!)
        request.httpMethod = "PATCH"
        request.timeoutInterval = 300
        request.setValue("application/offset+octet-stream", forHTTPHeaderField: "Content-Type")
        return try await EnterpriseServer.sendUpload(request, body: Data(count: bytes), limits: limits).1
    }

    /// 收了 64 KB 就不讀：送不出去 1 秒就放棄，丟 unreachable（不是等到 300 秒的逾時）
    func testGivesUpWhenSendingStalls() async throws {
        let server = try TinyServer(.stallAfter(64 * 1024))
        defer { server.close() }
        let started = Date()
        do {
            _ = try await upload(server, bytes: 32 * 1024 * 1024, limits: .init(sending: 1, waiting: 60))
            XCTFail("卡住的上傳應該丟錯誤")
        } catch EnterpriseServer.Failure.unreachable {
            XCTAssertLessThan(Date().timeIntervalSince(started), 10)
        }
    }

    /// 整塊收完但不回應：送完 1 秒就放棄
    func testGivesUpWhenResponseNeverComes() async throws {
        let server = try TinyServer(.hangAfterBody)
        defer { server.close() }
        let started = Date()
        do {
            _ = try await upload(server, bytes: 256 * 1024, limits: .init(sending: 30, waiting: 1))
            XCTFail("沒有回應的上傳應該丟錯誤")
        } catch EnterpriseServer.Failure.unreachable {
            XCTAssertLessThan(Date().timeIntervalSince(started), 10)
        }
    }

    /// 正常的伺服器：照樣傳完、拿到伺服器的回應（看門狗不會誤判）
    func testNormalUploadCompletes() async throws {
        let server = try TinyServer(.respond)
        defer { server.close() }
        let response = try await upload(server, bytes: 8 * 1024 * 1024, limits: .init(sending: 1, waiting: 1))
        XCTAssertEqual(response.statusCode, 204)
        XCTAssertEqual(response.value(forHTTPHeaderField: "Upload-Offset"), String(8 * 1024 * 1024))
    }

    /// 階段：還沒開始送、送完都用 waiting（排隊等連線、伺服器算 SHA-256），送到一半才用 sending
    func testSendingLimitOnlyAppliesMidUpload() {
        let watch = UploadWatch(.init(sending: 30, waiting: 120))
        let task = URLSession.shared.dataTask(with: URL(string: "http://127.0.0.1:9/")!)
        let start = Date()
        XCTAssertFalse(watch.giveUpIfStalled(now: start.addingTimeInterval(60)))   // 還沒開始送：120 秒才算
        watch.urlSession(.shared, task: task, didSendBodyData: 1024, totalBytesSent: 1024, totalBytesExpectedToSend: 8192)
        XCTAssertFalse(watch.giveUpIfStalled(now: Date().addingTimeInterval(20)))
        XCTAssertTrue(watch.giveUpIfStalled(now: Date().addingTimeInterval(31)))   // 送到一半：30 秒
        let sent = UploadWatch(.init(sending: 30, waiting: 120))
        sent.urlSession(.shared, task: task, didSendBodyData: 8192, totalBytesSent: 8192, totalBytesExpectedToSend: 8192)
        XCTAssertTrue(sent.sentAll)
        XCTAssertFalse(sent.giveUpIfStalled(now: Date().addingTimeInterval(60)))   // 送完：120 秒
        XCTAssertTrue(sent.giveUpIfStalled(now: Date().addingTimeInterval(121)))
    }

    /// 外面取消（使用者按取消）是取消，不是連不上
    func testOuterCancelIsCancellation() async throws {
        let server = try TinyServer(.stallAfter(64 * 1024))
        defer { server.close() }
        let task = Task { try await upload(server, bytes: 32 * 1024 * 1024, limits: .init(sending: 30, waiting: 60)) }
        try await Task.sleep(for: .milliseconds(500))
        task.cancel()
        do {
            _ = try await task.value
            XCTFail("取消的上傳應該丟錯誤")
        } catch is CancellationError {
        }
    }
}
