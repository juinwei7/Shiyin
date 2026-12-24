import AVFoundation
import Foundation

/// 從網址匯入影片、音檔（R156、design §131）
enum MediaImport {
    /// 使用說明的版本（R156.3）：說明改了就加一，使用者要重新同意
    static let consentVersion = 1

    enum Failure: LocalizedError, Equatable {
        case message(String)
        var errorDescription: String? { if case .message(let text) = self { return text }; return nil }
    }

    /// 撤回同意後，排著的下載、「重新下載」都不跑（R156.3）
    static var withdrawnMessage: String { String(localized: "已撤回從網址匯入的同意：要下載的話，按「重新下載」再同意一次") }

    /// 下載工作的內容（design §131.5）
    struct Payload: Codable, Equatable {
        var url: String
        var direct: Bool
    }

    /// 下載下來的檔案拾音讀得了（有音軌、長度大於 0）才收（design §131.5）
    static func isReadable(_ file: URL) async -> Bool {
        let asset = AVURLAsset.precise(file)
        guard let tracks = try? await asset.loadTracks(withMediaType: .audio), !tracks.isEmpty,
              let duration = try? await asset.load(.duration) else { return false }
        return duration.seconds.isFinite && duration.seconds > 0
    }
}

/// 貼上的網址：直接的音檔、影片連結，或交給 yt-dlp 的網站（design §131.1）
enum MediaLink: Equatable {
    case direct(URL)
    case site(URL)

    var url: URL {
        switch self {
        case .direct(let url), .site(let url): return url
        }
    }

    var isDirect: Bool { if case .direct = self { return true }; return false }

    /// 拾音讀得了的副檔名：網址結尾是這些就直接下載；匯入檔案讀不到類型時（`AppModel.isMedia`）也用這份
    nonisolated static let directExtensions: Set<String> = ["mp3", "m4a", "wav", "aac", "flac", "mp4", "mov", "m4v", "caf", "aif", "aiff"]

    /// 文字裡第一個 http、https 網址（取法同分享網址，R135.4）；拾音分享的網址先由 `EnterpriseShares.parsePastedLink` 認
    nonisolated static func parse(_ text: String) -> MediaLink? {
        for candidate in EnterpriseShares.urlCandidates(text) where !candidate.lowercased().hasPrefix("shiyin://") {
            guard let url = URL(string: candidate), let scheme = url.scheme?.lowercased(), scheme == "http" || scheme == "https",
                  let host = url.host(percentEncoded: false), !host.isEmpty else { continue }
            return directExtensions.contains(url.pathExtension.lowercased()) ? .direct(url) : .site(url)
        }
        return nil
    }

    /// 顯示、log 用的網站名稱：主機去掉 www.、m.（log 只寫這個，不寫完整網址，R156.10）
    nonisolated static func siteName(_ url: URL) -> String {
        var host = (url.host(percentEncoded: false) ?? "").lowercased()
        for prefix in ["www.", "m."] where host.hasPrefix(prefix) { host.removeFirst(prefix.count) }
        return host
    }
}

/// 預覽看到的資訊（design §131.4）
struct MediaInfo: Equatable, Sendable {
    var title: String
    var duration: Double?
    var uploader: String?
    /// yyyy-MM-dd
    var uploadDate: String?
    var site: String
    var isPlaylist = false
    var isLive = false

    /// `yt-dlp -J` 的輸出
    nonisolated static func decode(_ data: Data, url: URL) -> MediaInfo? {
        guard let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { return nil }
        let type = object["_type"] as? String
        let title = (object["title"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        var date: String?
        if let raw = object["upload_date"] as? String, raw.count == 8, raw.allSatisfy(\.isNumber) {
            date = "\(raw.prefix(4))-\(raw.dropFirst(4).prefix(2))-\(raw.suffix(2))"
        }
        let uploader = ((object["uploader"] as? String) ?? (object["channel"] as? String))?.trimmingCharacters(in: .whitespacesAndNewlines)
        let live = object["live_status"] as? String
        return MediaInfo(title: title.isEmpty ? MediaLink.siteName(url) : title,
                         duration: (object["duration"] as? NSNumber)?.doubleValue,
                         uploader: uploader?.isEmpty == false ? uploader : nil,
                         uploadDate: date,
                         site: MediaLink.siteName(url),
                         isPlaylist: type == "playlist" || type == "multi_video",
                         isLive: live == "is_live" || live == "is_upcoming" || (object["is_live"] as? Bool) == true)
    }
}

/// yt-dlp：同意後第一次用到時在 app 裡下載官方發布檔、比對 SHA-256，每天最多檢查一次新版（R156.4、design §131.3）
enum MediaTool {
    nonisolated static let assetName = "yt-dlp_macos"
    nonisolated static let releasesURL = "https://github.com/yt-dlp/yt-dlp/releases"

    nonisolated static var directory: URL { Paths.home.appendingPathComponent("tools", isDirectory: true) }

    nonisolated static var executable: URL {
        #if DEBUG
        // -debugToolDirectory 裡有 yt-dlp 時用那一個（假的，測錯誤，design §131.7）
        if let debugDir = UserDefaults.standard.string(forKey: "debugToolDirectory"), !debugDir.isEmpty {
            let path = (debugDir as NSString).appendingPathComponent("yt-dlp")
            if FileManager.default.isExecutableFile(atPath: path) { return URL(fileURLWithPath: path) }
        }
        #endif
        return directory.appendingPathComponent("yt-dlp")
    }

    nonisolated static var isInstalled: Bool { FileManager.default.isExecutableFile(atPath: executable.path) }

    /// 設定「模型與空間」顯示的大小
    nonisolated static var installedSize: Int64 {
        ((try? FileManager.default.attributesOfItem(atPath: executable.path))?[.size] as? NSNumber)?.int64Value ?? 0
    }

    /// `SHA2-256SUMS` 裡那個檔名的 SHA-256（小寫）
    nonisolated static func expectedHash(_ sums: String, asset: String) -> String? {
        for line in sums.split(whereSeparator: \.isNewline) {
            let parts = line.split(separator: " ", omittingEmptySubsequences: true)
            guard parts.count >= 2 else { continue }
            let name = parts.last!.hasPrefix("*") ? parts.last!.dropFirst() : parts.last!
            if name == asset { return parts[0].lowercased() }
        }
        return nil
    }

    /// 最新版的版本號：`releases/latest` 轉址到 `…/tag/<版本>`（不用 API，沒有次數限制）
    static func latestVersion() async throws -> String {
        var request = URLRequest(url: URL(string: "\(releasesURL)/latest")!)
        request.httpMethod = "HEAD"
        request.timeoutInterval = 20
        let (_, response) = try await URLSession.shared.data(for: request)
        guard let final = response.url, final.pathComponents.contains("tag"), let tag = final.pathComponents.last, !tag.isEmpty, tag != "tag" else {
            throw MediaImport.Failure.message(String(localized: "讀不到 yt-dlp 的最新版本，請稍後再試"))
        }
        return tag
    }

    private static var cachedVersion: (path: String, modified: Date, version: String)?

    /// 裝的版本（`yt-dlp --version`）：記在記憶體，檔案換了才再跑（design §131.3；每次啟動要解開約 30 MB）
    static func installedVersion() async -> String? {
        guard isInstalled else { return nil }
        let path = executable.path
        let modified = ((try? FileManager.default.attributesOfItem(atPath: path))?[.modificationDate] as? Date) ?? .distantPast
        if let cached = cachedVersion, cached.path == path, cached.modified == modified { return cached.version }
        let result = try? await Subprocess(executable, ["--version"]).run(timeout: 30)
        guard let result, result.succeeded else { return nil }
        let text = String(decoding: result.stdout, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return nil }
        cachedVersion = (path, modified, text)
        return text
    }

    /// 下載這一版、比對官方的 SHA-256，對了才換上去（design §131.3）
    static func install(version: String, onProgress: @escaping @Sendable (Int64, Int64) -> Void) async throws {
        let base = "\(releasesURL)/download/\(version)/"
        let work = try Paths.makeTempDirectory()
        defer { try? FileManager.default.removeItem(at: work) }
        let sumsFile = work.appendingPathComponent("SHA2-256SUMS")
        let sums = try await FileDownloader(destination: sumsFile) { _, _ in }.run(URL(string: base + "SHA2-256SUMS")!)
        guard sums.status == 200, let text = try? String(contentsOf: sumsFile, encoding: .utf8),
              let expected = expectedHash(text, asset: assetName) else {
            throw MediaImport.Failure.message(String(localized: "下載 yt-dlp 失敗：讀不到官方的檢查碼"))
        }
        let file = work.appendingPathComponent(assetName)
        let response = try await FileDownloader(destination: file, onProgress: onProgress).run(URL(string: base + assetName)!)
        guard response.status == 200 else { throw MediaImport.Failure.message(String(localized: "下載 yt-dlp 失敗（HTTP \(response.status)）")) }
        let hash = try await Task.detached { try ModelStore.sha256(file) }.value
        guard hash == expected else { throw MediaImport.Failure.message(String(localized: "下載的 yt-dlp 跟官方的檢查碼不符，沒有使用")) }
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: file.path)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        let target = directory.appendingPathComponent("yt-dlp")
        if FileManager.default.fileExists(atPath: target.path) {
            _ = try FileManager.default.replaceItemAt(target, withItemAt: file)
        } else {
            try FileManager.default.moveItem(at: file, to: target)
        }
        UserDefaults.standard.set(Date(), forKey: AppSettings.mediaToolCheckedAtKey)
        log.info("yt-dlp \(version, privacy: .public) installed")
    }

    /// 沒裝就裝最新版；裝了就每天最多檢查一次新版（force：下載失敗後強制檢查）。回傳有沒有換新版。
    /// 新版下載失敗照用舊的（已經裝了的話）
    @discardableResult
    static func ensureReady(force: Bool = false, onProgress: @escaping @Sendable (Int64, Int64) -> Void = { _, _ in }) async throws -> Bool {
        #if DEBUG
        if UserDefaults.standard.string(forKey: "debugToolDirectory").map({ FileManager.default.isExecutableFile(atPath: ($0 as NSString).appendingPathComponent("yt-dlp")) }) == true {
            return false
        }
        #endif
        guard isInstalled else {
            try await install(version: try await latestVersion(), onProgress: onProgress)
            return true
        }
        let last = UserDefaults.standard.object(forKey: AppSettings.mediaToolCheckedAtKey) as? Date ?? .distantPast
        guard force || Date().timeIntervalSince(last) > 24 * 3600 else { return false }
        do {
            let latest = try await latestVersion()
            UserDefaults.standard.set(Date(), forKey: AppSettings.mediaToolCheckedAtKey)
            guard await installedVersion() != latest else { return false }
            try await install(version: latest, onProgress: onProgress)
            return true
        } catch {
            log.error("yt-dlp update check failed: \(error.localizedDescription, privacy: .public)")
            return false
        }
    }

    static func remove() {
        try? FileManager.default.removeItem(at: directory.appendingPathComponent("yt-dlp"))
        UserDefaults.standard.removeObject(forKey: AppSettings.mediaToolCheckedAtKey)
    }

    /// 預覽（design §131.4）：`-J`，播放清單只列不展開
    static func probe(_ url: URL) async throws -> MediaInfo {
        let result = try await Subprocess(executable, ["--no-config", "--no-warnings", "-J", "--no-playlist", "--flat-playlist", url.absoluteString])
            .run(timeout: 90)
        guard result.succeeded, let info = MediaInfo.decode(result.stdout, url: url) else {
            throw MediaImport.Failure.message(explain(result.stderr))
        }
        return info
    }

    /// 只下載聲音、雙聲道以內（design §131.5；2026-12-08 實測只寫 m4a 會挑到 5.1 聲道）；Podcast 這類只有 mp3 的也收，
    /// 都沒有才下載小的影片。webm、opus 拾音讀不了，不選
    nonisolated static let formatSelector =
        "bestaudio[ext=m4a][audio_channels<=2]/bestaudio[acodec^=mp4a][audio_channels<=2]/bestaudio[ext=m4a]"
        + "/bestaudio[ext=mp3]/bestaudio[ext=aac]/bestaudio[ext=flac]/bestaudio[ext=wav]/best[ext=mp4][height<=480]/best[ext=mp4]"

    nonisolated static func downloadArguments(_ url: URL, into directory: URL) -> [String] {
        ["--no-config", "--no-warnings", "--no-playlist", "-f", formatSelector,
         "-o", directory.appendingPathComponent("media.%(ext)s").path,
         "--newline", "--progress",
         "--progress-template", "download:SHIYIN %(progress.downloaded_bytes)s %(progress.total_bytes)s %(progress.total_bytes_estimate)s",
         "--print", "after_move:FILE %(filepath)s", "--no-simulate", "--no-mtime", url.absoluteString]
    }

    enum OutputLine: Equatable {
        case progress(Double)
        case file(String)
    }

    /// 下載時標準輸出的一行：`SHIYIN 已下載 總數 估計`（NA 跳過）、`FILE 路徑`
    nonisolated static func parseLine(_ line: String) -> OutputLine? {
        let text = line.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.hasPrefix("FILE ") { return .file(String(text.dropFirst(5))) }
        guard text.hasPrefix("SHIYIN ") else { return nil }
        let parts = text.split(separator: " ").dropFirst().map { Double($0) }
        guard parts.count == 3, let received = parts[0], let total = parts[1] ?? parts[2], total > 0 else { return nil }
        return .progress(min(1, max(0, received / total)))
    }

    /// yt-dlp 下載失敗：retryable 是可能 yt-dlp 太舊（網站改了），值得強制檢查一次新版再試；
    /// 網址本身的問題（要登入、地區、直播、不存在）和網路斷線換新版也沒用（design §131.3）
    struct ToolFailure: LocalizedError, Equatable {
        var message: String
        var retryable: Bool
        var errorDescription: String? { message }
    }

    nonisolated static func failure(_ stderr: String) -> ToolFailure {
        let (message, retryable) = classify(stderr)
        return ToolFailure(message: message, retryable: retryable)
    }

    /// yt-dlp 的錯誤說成人話（R156.9、design §131.4）：看最後一行 `ERROR:`
    nonisolated static func explain(_ stderr: String) -> String { classify(stderr).message }

    private nonisolated static func classify(_ stderr: String) -> (message: String, retryable: Bool) {
        let lines = stderr.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }
        let error = lines.last { $0.hasPrefix("ERROR:") } ?? lines.last ?? ""
        let lower = error.lowercased()
        func has(_ words: String...) -> Bool { words.contains { lower.contains($0) } }
        // 新開的網站、改版的網站：新版的 yt-dlp 可能就支援了
        if has("unsupported url") { return (String(localized: "拾音不支援這個網站的網址"), true) }
        if has("sign in", "login", "log in", "members", "cookies", "age-restricted", "confirm your age") {
            return (String(localized: "這部影片要登入才看得到，拾音沒辦法下載"), false)
        }
        // 地區限制的訊息常常也有 unavailable，要先看
        if has("not available in your country", "geo-restricted", "geo restricted", "your region") {
            return (String(localized: "這部影片在這個地區看不到"), false)
        }
        if has("live event", "is live", "premieres", "live stream") { return (String(localized: "直播中、還沒開始的影片不能匯入"), false) }
        if has("private video", "unavailable", "does not exist", "removed", "not found", "http error 404") {
            return (String(localized: "影片不存在、被刪除或不公開"), false)
        }
        if has("requested format is not available", "no video formats") { return (String(localized: "這個網址沒有拾音讀得了的聲音格式"), true) }
        // 連不上網路（DNS、逾時）換新版沒用；其他「下載不到」（例如網站回 403）常常是 yt-dlp 太舊
        if has("getaddrinfo", "nodename nor servname", "name or service not known", "timed out", "network is unreachable",
               "connection refused", "connection reset", "no route to host") {
            return (String(localized: "網路連不上，請確認網路再試一次"), false)
        }
        var detail = error.hasPrefix("ERROR:") ? String(error.dropFirst(6)).trimmingCharacters(in: .whitespaces) : error
        if detail.hasPrefix("["), let close = detail.firstIndex(of: "]") {
            detail = String(detail[detail.index(after: close)...]).trimmingCharacters(in: .whitespaces)
        }
        if detail.isEmpty { return (String(localized: "下載失敗"), true) }
        return (String(localized: "下載失敗：\(String(detail.prefix(200)))"), true)
    }

    /// 下載工具、直接連結的錯誤說成人話：網路的錯誤（沒有網路、連不上 GitHub）一律是「網路連不上」（R156.9）
    nonisolated static func describe(_ error: Error) -> String {
        if let failure = error as? MediaImport.Failure, case .message(let text) = failure { return text }
        if let failure = error as? ToolFailure { return failure.message }
        if error is CancellationError { return String(localized: "已取消") }
        if let url = error as? URLError {
            return url.code == .cancelled ? String(localized: "已取消") : String(localized: "網路連不上，請確認網路再試一次")
        }
        return error.localizedDescription
    }
}
