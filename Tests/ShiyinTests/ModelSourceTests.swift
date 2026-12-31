import CryptoKit
import FluidAudio
import XCTest
@testable import Shiyin

/// 模型的下載來源（R157、design §132）：網址對應、連線錯誤、提示的條件、說話者辨識模型的清單和驗證。
/// 網址的例子同 Windows 的 ModelSourceTests
final class ModelSourceTests: ShiyinTestCase {
    func testMirrorOnlyChangesTheOfficialHost() {
        let official = URL(string: "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base-q5_1.bin")!
        XCTAssertEqual(ModelSource.hfMirror.url(official).absoluteString,
                       "https://hf-mirror.com/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base-q5_1.bin")
        XCTAssertEqual(ModelSource.huggingFace.url(official), official)
        for other in ["https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx",
                      "https://huggingface.co.evil.com/x", "http://huggingface.co/x"] {
            XCTAssertEqual(ModelSource.hfMirror.url(URL(string: other)!).absoluteString, other)
        }
    }

    func testEveryModelFileMapsToTheMirrorWithTheSamePath() {
        for model in ModelStore.Model.allCases {
            let official = ModelStore.info(model).url.absoluteString
            XCTAssertTrue(official.hasPrefix(ModelSource.officialPrefix), official)
            let mirror = ModelSource.hfMirror.url(ModelStore.info(model).url).absoluteString
            XCTAssertEqual(mirror, ModelSource.mirrorPrefix + official.dropFirst(ModelSource.officialPrefix.count))
        }
    }

    func testUnknownSettingIsOfficial() {
        XCTAssertEqual(ModelSource(setting: nil), .huggingFace)
        XCTAssertEqual(ModelSource(setting: ""), .huggingFace)
        XCTAssertEqual(ModelSource(setting: "xyz"), .huggingFace)
        XCTAssertEqual(ModelSource(setting: "hf-mirror"), .hfMirror)
    }

    func testConnectivityErrors() {
        for code in [NSURLErrorTimedOut, NSURLErrorCannotFindHost, NSURLErrorCannotConnectToHost, NSURLErrorNetworkConnectionLost,
                     NSURLErrorDNSLookupFailed, NSURLErrorSecureConnectionFailed] {
            XCTAssertTrue(ModelSource.isConnectivityError(URLError(URLError.Code(rawValue: code))), "\(code)")
        }
        // 沒有網路：換鏡像也沒用
        XCTAssertFalse(ModelSource.isConnectivityError(URLError(.notConnectedToInternet)))
        XCTAssertFalse(ModelSource.isConnectivityError(URLError(.cancelled)))
        XCTAssertFalse(ModelSource.isConnectivityError(DiarizerFiles.Failure.http(404)))
    }

    func testSuggestsMirror() {
        XCTAssertTrue(ModelSource.suggestsMirror(source: .huggingFace, connectivityFailed: true, simplifiedInterface: true, region: "TW"))
        XCTAssertTrue(ModelSource.suggestsMirror(source: .huggingFace, connectivityFailed: true, simplifiedInterface: false, region: "CN"))
        XCTAssertFalse(ModelSource.suggestsMirror(source: .huggingFace, connectivityFailed: true, simplifiedInterface: false, region: "TW"))
        XCTAssertFalse(ModelSource.suggestsMirror(source: .huggingFace, connectivityFailed: true, simplifiedInterface: false, region: nil))
        XCTAssertFalse(ModelSource.suggestsMirror(source: .huggingFace, connectivityFailed: false, simplifiedInterface: true, region: "CN"))
        XCTAssertFalse(ModelSource.suggestsMirror(source: .hfMirror, connectivityFailed: true, simplifiedInterface: true, region: "CN"))
    }

    /// 設定裡的「下載來源」（R181.10）：選了鏡像的一直看得到；用官方的，連不到時才出現
    func testShowsPicker() {
        XCTAssertFalse(ModelSource.showsPicker(source: .huggingFace, connectivityFailed: false))
        XCTAssertTrue(ModelSource.showsPicker(source: .huggingFace, connectivityFailed: true))
        XCTAssertTrue(ModelSource.showsPicker(source: .hfMirror, connectivityFailed: false))
        XCTAssertTrue(ModelSource.showsPicker(source: .hfMirror, connectivityFailed: true))
    }

    // MARK: 說話者辨識模型（design §132.3）

    func testManifestMatchesFluidAudio() {
        // 升級 FluidAudio、版本換了：重跑 scripts/dev/make-diarizer-manifest.py
        XCTAssertEqual(DiarizerFiles.revision, Repo.diarizer.revision)
        XCTAssertEqual(DiarizerFiles.manifest.count, 34)
        XCTAssertEqual(Set(DiarizerFiles.manifest.map(\.path)).count, DiarizerFiles.manifest.count)
        let bundles = Set(DiarizerFiles.manifest.compactMap { $0.path.split(separator: "/").first.map(String.init) }.filter { $0.hasSuffix(".mlmodelc") })
        let required = ModelNames.OfflineDiarizer.requiredModels.union(ModelNames.Diarizer.requiredModels)
        XCTAssertEqual(bundles, required.filter { $0.hasSuffix(".mlmodelc") })
        let paths = Set(DiarizerFiles.manifest.map(\.path))
        for name in required where !name.hasSuffix(".mlmodelc") { XCTAssertTrue(paths.contains(name), name) }
        for file in DiarizerFiles.manifest {
            XCTAssertFalse(file.path.hasPrefix("/") || file.path.split(separator: "/").contains(".."), file.path)
            XCTAssertGreaterThan(file.size, 0)
            XCTAssertEqual(file.sha256.count, 64)
        }
    }

    private func file(_ path: String, _ text: String) -> (DiarizerFiles.File, Data) {
        let data = Data(text.utf8)
        let sha = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        return (DiarizerFiles.File(path: path, size: Int64(data.count), sha256: sha), data)
    }

    private func folder(_ name: String) -> URL {
        Self.home.appendingPathComponent("diarizer-test-\(name)-\(UUID().uuidString)", isDirectory: true)
    }

    private func write(_ entries: [(DiarizerFiles.File, Data)], into staging: URL) throws {
        for (file, data) in entries {
            let url = staging.appendingPathComponent(file.path)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try data.write(to: url)
        }
    }

    func testInstallVerifiesEveryFile() throws {
        let entries = [file("config.json", "{}"), file("A.mlmodelc/weights/weight.bin", "weights")]
        let manifest = entries.map(\.0)
        let staging = folder("ok"), target = folder("target")
        try write(entries, into: staging)
        try DiarizerFiles.install(staging, to: target, manifest: manifest, revision: "rev1")
        XCTAssertTrue(DiarizerFiles.isComplete(at: target, manifest: manifest, revision: "rev1"))
        XCTAssertFalse(DiarizerFiles.isComplete(at: target, manifest: manifest, revision: "rev2"))
        XCTAssertFalse(FileManager.default.fileExists(atPath: staging.path))
    }

    func testInstallRejectsAChangedOrMissingFileAndKeepsTheOldFolder() throws {
        let entries = [file("config.json", "{}"), file("A.mlmodelc/weights/weight.bin", "weights")]
        let manifest = entries.map(\.0)
        let target = folder("keep")
        try write(entries, into: target)
        try Data("old".utf8).write(to: target.appendingPathComponent(DiarizerFiles.revisionMarker))

        // 同樣大小、改一個字
        let changed = folder("changed")
        try write([entries[0], (entries[1].0, Data("weighTs".utf8))], into: changed)
        XCTAssertThrowsError(try DiarizerFiles.install(changed, to: target, manifest: manifest, revision: "rev1"))
        // 少一個檔
        let missing = folder("missing")
        try write([entries[0]], into: missing)
        XCTAssertThrowsError(try DiarizerFiles.install(missing, to: target, manifest: manifest, revision: "rev1"))

        XCTAssertEqual(try String(contentsOf: target.appendingPathComponent(DiarizerFiles.revisionMarker), encoding: .utf8), "old")
        XCTAssertEqual(try Data(contentsOf: target.appendingPathComponent("A.mlmodelc/weights/weight.bin")), Data("weights".utf8))
    }

    func testDownloadFromMirrorUsesPinnedPathsAndVerifies() async throws {
        let entries = [file("config.json", "{}"), file("A.mlmodelc/weights/weight.bin", "weights")]
        let manifest = entries.map(\.0)
        StubProtocol.responses = [:]
        StubProtocol.requested = []
        for (file, data) in entries {
            StubProtocol.responses["https://hf-mirror.com/Org/repo/resolve/rev1/\(file.path)"] = (200, data)
        }
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [StubProtocol.self]
        let session = URLSession(configuration: config)

        let target = folder("download")
        try await DiarizerFiles.download(source: .hfMirror, to: target, manifest: manifest, revision: "rev1", repo: "Org/repo", session: session)
        XCTAssertTrue(DiarizerFiles.isComplete(at: target, manifest: manifest, revision: "rev1"))
        XCTAssertEqual(Set(StubProtocol.requested), Set(StubProtocol.responses.keys))

        // 鏡像給了不一樣的內容：不放進去
        StubProtocol.responses["https://hf-mirror.com/Org/repo/resolve/rev1/config.json"] = (200, Data("[]".utf8))
        let other = folder("tampered")
        do {
            try await DiarizerFiles.download(source: .hfMirror, to: other, manifest: manifest, revision: "rev1", repo: "Org/repo", session: session)
            XCTFail("內容不同還是裝了")
        } catch {}
        XCTAssertFalse(FileManager.default.fileExists(atPath: other.path))
    }
}

/// 假的伺服器：照網址回固定的內容，記下要求過的網址
private final class StubProtocol: URLProtocol {
    nonisolated(unsafe) static var responses: [String: (Int, Data)] = [:]
    nonisolated(unsafe) static var requested: [String] = []

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        let url = request.url!
        Self.requested.append(url.absoluteString)
        let (code, data) = Self.responses[url.absoluteString] ?? (404, Data())
        client?.urlProtocol(self, didReceive: HTTPURLResponse(url: url, statusCode: code, httpVersion: nil, headerFields: nil)!,
                            cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: data)
        client?.urlProtocolDidFinishLoading(self)
    }

    override func stopLoading() {}
}
