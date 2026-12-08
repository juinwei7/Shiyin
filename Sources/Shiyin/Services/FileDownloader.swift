import Foundation

/// 下載一個檔案到指定的位置，回報進度（更新的 DMG design §12、從網址匯入的 yt-dlp 和直接連結 design §131）：
/// 自己的 URLSession 加 delegate 才拿得到進度（同 ModelStore）。取消呼叫的 Task 就取消下載
final class FileDownloader: NSObject, URLSessionDownloadDelegate, @unchecked Sendable {
    struct Response {
        var status: Int
        /// Content-Type 的類型部分（小寫、沒有參數）
        var mimeType: String?
    }

    private let destination: URL
    private let onProgress: @Sendable (Int64, Int64) -> Void
    private let lock = NSLock()
    private var continuation: CheckedContinuation<Response, Error>?
    /// 結果比 continuation 早到（還沒開始就被取消時，取消的回呼可能先來）：先放著
    private var pending: Result<Response, Error>?
    private var response = Response(status: 0)
    private var moveError: Error?

    init(destination: URL, onProgress: @escaping @Sendable (Int64, Int64) -> Void) {
        self.destination = destination
        self.onProgress = onProgress
    }

    func run(_ url: URL) async throws -> Response {
        let session = URLSession(configuration: .ephemeral, delegate: self, delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }
        // 先建好下載的 task，取消只取消它：取消時把 session 作廢的話，還沒開始就被取消的 Task 會在作廢的 session 上
        // 建 task，Foundation 丟 Objective-C 例外、整個 app 當掉
        let task = session.downloadTask(with: url)
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                let early = lock.withLock { () -> Result<Response, Error>? in
                    if let pending { return pending }
                    self.continuation = continuation
                    return nil
                }
                if let early { continuation.resume(with: early) } else if Task.isCancelled { task.cancel() } else { task.resume() }
            }
        } onCancel: {
            task.cancel()
        }
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didWriteData bytesWritten: Int64,
                    totalBytesWritten: Int64, totalBytesExpectedToWrite: Int64) {
        onProgress(totalBytesWritten, max(0, totalBytesExpectedToWrite))
    }

    /// 暫存檔在這個方法回傳後就會被刪掉，要在這裡搬走
    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didFinishDownloadingTo location: URL) {
        let http = downloadTask.response as? HTTPURLResponse
        let result = Response(status: http?.statusCode ?? 0, mimeType: http?.mimeType?.lowercased())
        let error: Error?
        do {
            try? FileManager.default.removeItem(at: destination)
            try FileManager.default.moveItem(at: location, to: destination)
            error = nil
        } catch let e { error = e }
        lock.withLock { response = result; moveError = error }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        let (continuation, result) = lock.withLock { () -> (CheckedContinuation<Response, Error>?, Result<Response, Error>) in
            let result: Result<Response, Error> = (error ?? moveError).map { .failure($0) } ?? .success(response)
            defer { self.continuation = nil }
            if self.continuation == nil { pending = result }
            return (self.continuation, result)
        }
        continuation?.resume(with: result)
    }
}
