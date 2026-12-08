import Foundation

/// 從網址匯入的下載工作（R156.7、design §131.5）：下載聲音、確認讀得了，接上這場會議再排轉錄
extension JobRunner {
    func download(_ job: Job, lane: JobLane) async throws {
        let payload = try JSONDecoder().decode(MediaImport.Payload.self, from: Data((job.payload ?? "{}").utf8))
        guard let url = URL(string: payload.url) else { throw MediaImport.Failure.message(String(localized: "網址不對，沒辦法下載")) }
        let meetingId = job.meetingId
        log.info("download \(job.id ?? 0) from \(MediaLink.siteName(url), privacy: .public)")
        // 側欄、會議頁顯示「下載中 45%」（同轉錄的進度）；「下載」的英文是按鈕的 Download，這裡要 Downloading
        running[lane]?.stage = MeetingLanguage.ui(zh: "下載", en: "Downloading")
        running[lane]?.progress = 0   // 一開始就顯示「下載中 0%」（yt-dlp 讀網頁的幾秒還沒有進度）
        let work = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: work) }

        let file: URL
        if payload.direct {
            file = try await downloadDirect(url, into: work, lane: lane)
        } else {
            do {
                try await MediaTool.ensureReady()
                file = try await downloadWithTool(url, into: work, lane: lane)
            } catch MediaImport.Failure.message(let message) where isStillRunning(job) {
                // 網站改了、yt-dlp 舊了：強制檢查一次新版，有新版就換上再試一次（design §131.3）
                guard try await MediaTool.ensureReady(force: true) else { throw MediaImport.Failure.message(message) }
                log.info("download \(job.id ?? 0): retry with updated yt-dlp")
                file = try await downloadWithTool(url, into: work, lane: lane)
            }
        }
        guard isStillRunning(job) else { return }
        guard await MediaImport.isReadable(file) else {
            throw MediaImport.Failure.message(String(localized: "這個網址沒有拾音讀得了的聲音格式"))
        }
        guard isStillRunning(job), let meeting = try db.meeting(meetingId) else { return }
        let ext = file.pathExtension.lowercased().isEmpty ? "m4a" : file.pathExtension.lowercased()
        let filename = "\(meetingId).\(ext)"
        try Paths.ensureDirectories()
        let target = Paths.audioDir.appendingPathComponent(filename)
        try? FileManager.default.removeItem(at: target)
        try FileManager.default.moveItem(at: file, to: target)
        try db.setAudioFile(meetingId, filename)
        try db.enqueue(meetingId, kind: .transcribe)
        UsageStats.shared.imported()
        onAudioReplaced?(meeting.id!)
        wake()
    }

    /// 直接的音檔、影片連結：URLSession 下載（不用 yt-dlp）
    private func downloadDirect(_ url: URL, into work: URL, lane: JobLane) async throws -> URL {
        let ext = url.pathExtension.lowercased()
        let file = work.appendingPathComponent("media.\(ext.isEmpty ? "m4a" : ext)")
        let task = Task { @MainActor in
            try await FileDownloader(destination: file) { [weak self] received, total in
                guard total > 0 else { return }
                Task { @MainActor in self?.setProgress(Double(received) / Double(total), lane: lane) }
            }.run(url)
        }
        running[lane]?.cancelAction = { task.cancel() }
        let response: FileDownloader.Response
        do { response = try await task.value } catch let error as URLError {
            throw MediaImport.Failure.message(error.code == .cancelled ? String(localized: "已取消")
                                              : String(localized: "網路連不上，請確認網路再試一次"))
        }
        guard (200..<300).contains(response.status) else {
            throw MediaImport.Failure.message(response.status == 404 || response.status == 410
                                              ? String(localized: "找不到這個檔案（網址可能失效了）")
                                              : String(localized: "下載失敗（HTTP \(response.status)）"))
        }
        if let type = response.mimeType, type.hasPrefix("text/") {
            throw MediaImport.Failure.message(String(localized: "這個網址是網頁，不是音檔或影片"))
        }
        return file
    }

    /// 網站：yt-dlp 只下載聲音，標準輸出一行一行讀進度和檔案（design §131.5）
    private func downloadWithTool(_ url: URL, into work: URL, lane: JobLane) async throws -> URL {
        let process = Subprocess(MediaTool.executable, MediaTool.downloadArguments(url, into: work))
        let path = LockedValue<String?>(nil)
        let task = Task {
            try await process.run(timeout: 6 * 3600) { [weak self] line in
                switch MediaTool.parseLine(line) {
                case .progress(let value)?: Task { @MainActor in self?.setProgress(value, lane: lane) }
                case .file(let file)?: path.set(file)
                case nil: break
                }
            }
        }
        running[lane]?.cancelAction = { task.cancel() }
        let result = try await task.value
        guard result.succeeded else { throw MediaImport.Failure.message(MediaTool.explain(result.stderr)) }
        // 沒印出路徑時（舊版 yt-dlp），找暫存資料夾裡的 media.*
        if let file = path.get(), FileManager.default.fileExists(atPath: file) { return URL(fileURLWithPath: file) }
        if let file = try FileManager.default.contentsOfDirectory(at: work, includingPropertiesForKeys: nil)
            .first(where: { $0.lastPathComponent.hasPrefix("media.") && $0.pathExtension != "part" }) { return file }
        throw MediaImport.Failure.message(String(localized: "下載失敗：找不到下載的檔案"))
    }
}

/// 背景回呼寫、結束後讀的一個值
final class LockedValue<T>: @unchecked Sendable {
    private let lock = NSLock()
    private var value: T
    init(_ value: T) { self.value = value }
    func set(_ newValue: T) { lock.withLock { value = newValue } }
    func get() -> T { lock.withLock { value } }
}
