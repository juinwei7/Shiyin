import Foundation
import os

/// 從網址匯入的下載工作（R156.7、design §131.5）：下載聲音、確認讀得了，接上這場會議再排轉錄
extension JobRunner {
    func download(_ job: Job, lane: JobLane) async throws {
        let payload = try JSONDecoder().decode(MediaImport.Payload.self, from: Data((job.payload ?? "{}").utf8))
        guard let url = URL(string: payload.url) else { throw MediaImport.Failure.message(String(localized: "網址不對，沒辦法下載")) }
        // 撤回同意後（R156.3）：排著的、重開 app 再排的都不下載
        guard AppSettings.mediaImportConsented else { throw MediaImport.Failure.message(MediaImport.withdrawnMessage) }
        let meetingId = job.meetingId
        log.info("download \(job.id ?? 0) from \(MediaLink.siteName(url), privacy: .public)")
        // 側欄、會議頁顯示「下載中 45%」（同轉錄的進度）；「下載」的英文是按鈕的 Download，這裡要 Downloading
        running[lane]?.stage = MeetingLanguage.ui(zh: "下載", en: "Downloading")
        running[lane]?.progress = 0   // 一開始就顯示「下載中 0%」（yt-dlp 讀網頁的幾秒還沒有進度）
        let work = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: work) }

        // 整段（裝、檢查 yt-dlp，下載，更新後再試）放在一個 Task：按「取消」停在哪一步都有用（design §131.5）
        let fetch = Task { @MainActor in
            payload.direct ? try await self.downloadDirect(url, into: work, lane: lane)
                           : try await self.downloadFromSite(url, job: job, into: work, lane: lane)
        }
        running[lane]?.cancelAction = { fetch.cancel() }
        let file = try await fetch.value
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

    /// 網站：先確定 yt-dlp 在、夠新，再下載；失敗時強制檢查一次新版（網站改了、yt-dlp 太舊最常見），有新版就換上再試，
    /// 還是失敗才問原因（design §131.3、§149.5）
    private func downloadFromSite(_ url: URL, job: Job, into work: URL, lane: JobLane) async throws -> URL {
        do {
            try await MediaTool.ensureReady()
        } catch {
            throw MediaImport.Failure.message(MediaTool.describe(error))
        }
        try Task.checkCancellation()
        do {
            return try await downloadWithTool(url, into: work, lane: lane)
        } catch var failure as MediaTool.ToolFailure {
            try Task.checkCancellation()
            if (try? await MediaTool.ensureReady(force: true)) == true {
                try Task.checkCancellation()
                log.info("download \(job.id ?? 0): retry with updated yt-dlp")
                do { return try await downloadWithTool(url, into: work, lane: lane) }
                catch let again as MediaTool.ToolFailure { failure = again }
                try Task.checkCancellation()
            }
            throw MediaImport.Failure.message(await MediaTool.diagnose(url) ?? MediaTool.unexplained(failure.stderr))
        }
    }

    /// 直接的音檔、影片連結：URLSession 下載（不用 yt-dlp）
    private func downloadDirect(_ url: URL, into work: URL, lane: JobLane) async throws -> URL {
        let ext = url.pathExtension.lowercased()
        let file = work.appendingPathComponent("media.\(ext.isEmpty ? "m4a" : ext)")
        let progress = progressReporter(lane)
        let response: FileDownloader.Response
        do {
            response = try await FileDownloader(destination: file) { received, total in
                if total > 0 { progress(Double(received) / Double(total)) }
            }.run(url)
        } catch {
            throw MediaImport.Failure.message(MediaTool.describe(error))
        }
        guard (200..<300).contains(response.status) else {
            throw MediaImport.Failure.message(response.status == 404 || response.status == 410
                                              ? String(localized: "找不到這個檔案（網址可能失效了）")
                                              : String(localized: "伺服器回傳 HTTP \(response.status)，請稍後再試"))
        }
        if let type = response.mimeType, type.hasPrefix("text/") {
            throw MediaImport.Failure.message(String(localized: "這個網址是網頁，不是音檔或影片"))
        }
        return file
    }

    /// yt-dlp 只下載聲音，標準輸出一行一行讀進度和檔案（design §131.5）。取消呼叫的 Task 就結束程序（Subprocess）
    private func downloadWithTool(_ url: URL, into work: URL, lane: JobLane) async throws -> URL {
        let path = OSAllocatedUnfairLock<String?>(initialState: nil)
        let progress = progressReporter(lane)
        let result = try await Subprocess(MediaTool.executable, MediaTool.downloadArguments(url, into: work))
            .run(timeout: 6 * 3600) { line in
                switch MediaTool.parseLine(line) {
                case .progress(let value)?: progress(value)
                case .file(let file)?: path.withLock { $0 = file }
                case nil: break
                }
            }
        guard result.succeeded else { throw MediaTool.ToolFailure(stderr: result.stderr) }
        // 沒印出路徑時（舊版 yt-dlp），找暫存資料夾裡的 media.*
        if let file = path.withLock({ $0 }), FileManager.default.fileExists(atPath: file) { return URL(fileURLWithPath: file) }
        if let file = try FileManager.default.contentsOfDirectory(at: work, includingPropertiesForKeys: nil)
            .first(where: { $0.lastPathComponent.hasPrefix("media.") && $0.pathExtension != "part" }) { return file }
        throw MediaImport.Failure.message(String(localized: "找不到下載的檔案"))
    }

    /// 背景回呼的進度：整數百分比變了才回主執行緒（URLSession、yt-dlp 的回呼比 1% 密得多，design §131.5）
    private func progressReporter(_ lane: JobLane) -> @Sendable (Double) -> Void {
        let last = OSAllocatedUnfairLock(initialState: -1)
        return { [weak self] value in
            let percent = Int(value * 100)
            guard last.withLock({ old in
                guard old != percent else { return false }
                old = percent
                return true
            }) else { return }
            Task { @MainActor in self?.setProgress(value, lane: lane) }
        }
    }
}
