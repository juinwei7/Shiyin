import FluidAudio
import Foundation

/// 說話者辨識模型從鏡像下載（design §132.3、R157.2）。FluidAudio 自己下載時用下載來源給的檔案清單和雜湊，
/// 走鏡像時不能當驗證；它的主機設定又是全域的。所以來源是鏡像時拾音照內建的清單（manifest，固定版本）自己下載、
/// 逐檔比對大小和 SHA-256，全部對了才寫 FluidAudio 的版本標記、放進模型資料夾。FluidAudio 看到版本標記和檔案都在就不連網
enum DiarizerFiles {
    struct File: Sendable {
        let path: String
        let size: Int64
        let sha256: String
    }

    enum Failure: LocalizedError {
        case mismatch(String)
        case http(Int)

        var errorDescription: String? {
            switch self {
            case .mismatch: String(localized: "下載的模型檔驗證失敗（SHA-256 不符），請重新下載")
            case .http(let code): String(localized: "下載失敗：伺服器回傳 HTTP \(code)，請稍後再試")
            }
        }
    }

    /// FluidAudio 的版本標記（ModelCache 的 revisionMarkerName）
    static let revisionMarker = ".fluidaudio-revision"

    /// FluidAudio 放這個 repo 的資料夾：models/fluidaudio/speaker-diarization（fluidaudio 同 Diarizer.modelsDirectory）
    static var directory: URL {
        Paths.modelsDir.appendingPathComponent("fluidaudio", isDirectory: true).appendingPathComponent(Repo.diarizer.folderName, isDirectory: true)
    }

    /// 檔案齊了：版本標記對、每個檔都在而且大小對（放進來之前驗過 SHA-256，這裡不重算）
    static func isComplete(at folder: URL = directory, manifest: [File] = manifest, revision: String = revision) -> Bool {
        let marker = (try? String(contentsOf: folder.appendingPathComponent(revisionMarker), encoding: .utf8))?
            .trimmingCharacters(in: .whitespacesAndNewlines)
        guard marker == revision else { return false }
        return manifest.allSatisfy { file in
            let size = (try? FileManager.default.attributesOfItem(atPath: folder.appendingPathComponent(file.path).path))?[.size] as? Int64
            return size == file.size
        }
    }

    /// 來源是鏡像而且檔案不齊時下載（`Diarizer.prepare` 和評估用的 prepareModels 前呼叫）；來源是官方時照舊交給 FluidAudio
    static func ensure() async throws {
        let source = AppSettings.modelSource
        guard source == .hfMirror, !isComplete() else { return }
        try await Downloads.shared.run(source: source)
    }

    /// 同時只下載一份：設定頁的下載和轉錄時的說話者辨識可能同時要
    private actor Downloads {
        static let shared = Downloads()
        private var running: Task<Void, Error>?

        func run(source: ModelSource) async throws {
            if let running { return try await running.value }
            // 在外面檢查時還不齊、等到這裡時前一個下載已經放好了：不要再下載一次、換掉別人正在載入的資料夾（code review）
            if DiarizerFiles.isComplete() { return }
            let task = Task { try await DiarizerFiles.download(source: source) }
            running = task
            defer { running = nil }
            try await task.value
        }
    }

    /// 逐檔下載到暫存資料夾、比對大小和 SHA-256，全部對了寫版本標記、整個換掉目標資料夾；有一個不對就刪掉暫存、拋錯，目標不動
    static func download(source: ModelSource, to target: URL = directory, manifest: [File] = manifest, revision: String = revision,
                         repo: String = Repo.diarizer.remotePath, session: URLSession = .shared) async throws {
        let fm = FileManager.default
        try Paths.ensureDirectories()
        let staging = Paths.tmpDir.appendingPathComponent("diarizer-\(UUID().uuidString)", isDirectory: true)
        defer { try? fm.removeItem(at: staging) }
        log.info("model download started: diarizer source=\(source.rawValue, privacy: .public)")
        for file in manifest {
            try Task.checkCancellation()
            guard let official = URL(string: "\(ModelSource.officialPrefix)\(repo)/resolve/\(revision)/\(file.path)") else {
                throw Failure.mismatch(file.path)
            }
            let (downloaded, response) = try await session.download(from: source.url(official))
            defer { try? fm.removeItem(at: downloaded) }
            let code = (response as? HTTPURLResponse)?.statusCode ?? 200
            guard code == 200 else { throw Failure.http(code) }
            let destination = staging.appendingPathComponent(file.path)
            try fm.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
            try fm.moveItem(at: downloaded, to: destination)
        }
        try install(staging, to: target, manifest: manifest, revision: revision)
        log.info("model installed: diarizer source=\(source.rawValue, privacy: .public)")
    }

    /// 驗證暫存資料夾裡的每個檔（大小、SHA-256），寫版本標記，換掉目標資料夾。驗證不過就拋錯，目標不動
    static func install(_ staging: URL, to target: URL, manifest: [File] = manifest, revision: String = revision) throws {
        let fm = FileManager.default
        for file in manifest {
            let url = staging.appendingPathComponent(file.path)
            let size = (try? fm.attributesOfItem(atPath: url.path))?[.size] as? Int64
            guard size == file.size, (try? ModelStore.sha256(url)) == file.sha256 else {
                log.error("diarizer file mismatch: \(file.path, privacy: .public)")
                throw Failure.mismatch(file.path)
            }
        }
        try Data(revision.utf8).write(to: staging.appendingPathComponent(revisionMarker))
        try fm.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
        if fm.fileExists(atPath: target.path) { try fm.removeItem(at: target) }
        try fm.moveItem(at: staging, to: target)
    }
}
