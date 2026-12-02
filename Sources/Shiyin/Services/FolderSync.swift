import Foundation

/// iCloud 雲碟同步的資料夾（R147、design §124）：在哪裡、這個資料夾的 id。
/// 記在 SHIYIN_HOME/folder-sync.json（跟著這份資料，不放共用的設定）：Mac 記路徑，iPhone 記 security-scoped bookmark
@MainActor @Observable
final class FolderSync {
    static let shared = FolderSync(file: Paths.home.appendingPathComponent("folder-sync.json"))

    /// 選的資料夾（iPhone 已經 startAccessingSecurityScopedResource）
    private(set) var root: URL?
    /// 資料夾裡 shiyin-sync.json 的 id：兩台同一個資料夾就是同一個 id
    private(set) var folderId: String?
    /// 資料夾讀不到（iCloud 雲碟沒打開、資料夾被搬走）：設定頁寫原因
    private(set) var problem: String?

    /// 雲端紀錄用的帳號（CloudRecords.account）
    var account: String? { folderId.map { "folder \($0)" } }

    private let file: URL

    init(file: URL) {
        self.file = file
        load()
    }

    private struct Stored: Codable {
        var path: String?
        var bookmark: Data?
    }

    /// 重讀設定、資料夾的 id
    func load() {
        root?.stopAccessingSecurityScopedResource()
        (root, folderId, problem) = (nil, nil, nil)
        guard let data = try? Data(contentsOf: file), let stored = try? JSONDecoder().decode(Stored.self, from: data) else { return }
        var url: URL?
        if let bookmark = stored.bookmark {
            var stale = false
            url = try? URL(resolvingBookmarkData: bookmark, bookmarkDataIsStale: &stale)
            _ = url?.startAccessingSecurityScopedResource()
        } else if let path = stored.path {
            url = URL(fileURLWithPath: path, isDirectory: true)
        }
        guard let url else {
            problem = String(localized: "找不到同步的資料夾，請重新選一次")
            return
        }
        root = url
        do {
            folderId = try FolderRecordsRemote.marker(url)
        } catch {
            problem = String(localized: "讀不到同步的資料夾（\(url.lastPathComponent)）：iCloud 雲碟有沒有打開？")
            log.error("folder sync marker unreadable: \(error.logSummary, privacy: .public)")
        }
    }

    /// 選了資料夾：裡面沒有 shiyin-sync.json 就建一個（第一台）；iPhone 用 bookmark 記著
    func choose(_ url: URL) throws {
        let scoped = url.startAccessingSecurityScopedResource()
        defer { if scoped { url.stopAccessingSecurityScopedResource() } }
        _ = try FolderRecordsRemote.marker(url, create: true)
        #if os(iOS)
        let stored = Stored(bookmark: try url.bookmarkData())
        #else
        let stored = Stored(path: url.path)
        #endif
        try JSONEncoder().encode(stored).write(to: file, options: .atomic)
        load()
    }

    /// 不用這個資料夾了（雲端紀錄回到登入的伺服器，R147.5）
    func clear() {
        root?.stopAccessingSecurityScopedResource()
        try? FileManager.default.removeItem(at: file)
        (root, folderId, problem) = (nil, nil, nil)
    }

    /// 資料夾是不是在 iCloud 雲碟裡（設定頁的說明）
    var isICloudDrive: Bool { root.map { Self.isInICloudDrive($0) } ?? false }

    nonisolated static func isInICloudDrive(_ url: URL) -> Bool {
        url.path.contains("/Mobile Documents/com~apple~CloudDocs") || url.path.contains("/com~apple~CloudDocs/")
    }

    #if os(macOS)
    /// Mac：iCloud 雲碟裡建議的「拾音」資料夾（iCloud 雲碟沒打開是 nil）
    nonisolated static var suggestedICloudFolder: URL? {
        let drive = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Mobile Documents/com~apple~CloudDocs", isDirectory: true)
        guard FileManager.default.fileExists(atPath: drive.path) else { return nil }
        return drive.appendingPathComponent(String(localized: "拾音"), isDirectory: true)
    }
    #endif
}
