import CryptoKit
import Foundation

/// 轉錄交給企業伺服器時，畫面上進度後面的說明（排隊第幾、為什麼在等）；有值就顯示「改在這台電腦轉錄」（R50.3、R50.5）
struct ServerNote: Equatable {
    var text: String
    /// 在等伺服器（連不上、登入失效）：不顯示百分比
    var waiting = false
    /// 在伺服器上排隊：進度不會動，不顯示百分比、剩餘時間（2026-12-16：排隊時顯示「排隊中 10%，約剩 25 分鐘」，越排越久）
    var queued = false
    /// 雲端的額度用完（R136.7）：旁邊多「升級方案…」
    var quota = false
    /// 免費方案在拾音雲端排隊、前面有人（R167.2）：旁邊多「訂閱優先轉錄…」
    var upgrade = false
}

/// 用企業伺服器轉錄（design §36.3、R50）：寫成 16-bit WAV → 建工作 → 分塊上傳（可以接著傳）→ 等結果 → 刪掉伺服器上的工作。
/// 說話者辨識、聲紋在 Mac 本機做（D122），這裡只拿逐字稿的段落。
/// 連不上、伺服器忙、登入失效時不算失敗：一直等、自動再試（R50.5、R49.4），使用者可以按「改在這台電腦轉錄」
@MainActor
struct ServerTranscriber {
    struct Remote {
        var segments: [TranscribedSegment]
        var seams: [Double]
        /// 伺服器用的引擎：breeze、qwen、japanese（寫進 transcribed_with）
        var engine: String
        /// 伺服器上的工作：逐字稿存好了才刪（design §36.3），中途結束 app 的話下次直接再拿結果、不用重傳
        var id: String?
    }

    /// 使用者按了「改在這台電腦轉錄」；automatic 是連不上太久自動改的（R93）
    struct SwitchToLocal: Error { var automatic = false }

    /// 連不上（網路、伺服器出錯）連續這麼久就自動改在這台電腦轉錄（R93、design §67）；DEBUG 可以用 -serverAutoLocalSeconds 改短
    static var autoLocalAfter: TimeInterval {
        #if DEBUG
        let seconds = UserDefaults.standard.double(forKey: "serverAutoLocalSeconds")
        if seconds > 0 { return seconds }
        #endif
        return 600
    }

    /// 伺服器轉錄失敗（例如錄音太長）：不是暫時的問題，工作算失敗
    struct Failed: LocalizedError {
        var message: String
        var errorDescription: String? { message }
    }

    /// 這場會議比拾音雲端方案的單場上限長（quota_exceeded 的 maxMeetingMinutes，R136.7）：等也不會變，不佔著轉錄線，
    /// 工作直接失敗；會議頁給「改在這台電腦轉錄」「升級方案…」「重試」（errorKind ServerTranscriber.tooLong）
    struct TooLong: LocalizedError {
        static let kind = "ServerTranscriber.tooLong"
        var message: String
        var errorDescription: String? { message }
    }

    var options: TranscriptionOptions
    var stage: (String) -> Void
    /// 0～1：上傳 0～0.1、伺服器轉錄 0.1～0.9（之後的 0.9～1 是本機的說話者辨識）
    var progress: @Sendable (Double) -> Void
    var shouldContinue: () -> Bool
    var switchToLocal: () -> Bool
    /// 伺服器的狀態（nil：伺服器的部分做完了）
    var onServer: (ServerNote?) -> Void
    /// 伺服器的工作 id 換了（建立、完成、重建）：JobRunner 記進工作的 payload，app 重開時接著做
    var onRemoteId: (String?) -> Void

    static let chunkSize = 8 * 1024 * 1024
    /// 伺服器上的工作不見了（過期、被取消、不認得的狀態）最多重建幾次（design §36.3）：超過算失敗，不會一直重傳
    static let maxRecreations = 2
    /// 伺服器給的時間的上限（design §36.2）：一天的錄音再多一成（24 × 3600 × 1.1 秒）。超過的段落、接縫不收（太大的值換成 Int 會當掉）
    nonisolated static let maxSeconds: Double = 95_040
    private var server: EnterpriseServer { .shared }

    // MARK: WAV

    /// 16 kHz、16-bit、單聲道的 WAV（伺服器只收這種，D120）；邊換算邊寫，不在記憶體多留一份
    nonisolated static func writeWAV(_ samples: [Float], to url: URL) throws -> (bytes: Int64, sha256: String) {
        let dataBytes = samples.count * 2
        var header = Data()
        func append<T: FixedWidthInteger>(_ value: T) { withUnsafeBytes(of: value.littleEndian) { header.append(contentsOf: $0) } }
        header.append(contentsOf: Array("RIFF".utf8)); append(UInt32(36 + dataBytes)); header.append(contentsOf: Array("WAVE".utf8))
        header.append(contentsOf: Array("fmt ".utf8)); append(UInt32(16)); append(UInt16(1)); append(UInt16(1))
        append(UInt32(16_000)); append(UInt32(32_000)); append(UInt16(2)); append(UInt16(16))
        header.append(contentsOf: Array("data".utf8)); append(UInt32(dataBytes))
        FileManager.default.createFile(atPath: url.path, contents: nil)
        let handle = try FileHandle(forWritingTo: url)
        defer { try? handle.close() }
        var hasher = SHA256()
        try handle.write(contentsOf: header)
        hasher.update(data: header)
        let block = 160_000
        var index = 0
        while index < samples.count {
            let end = min(index + block, samples.count)
            var chunk = Data(count: (end - index) * 2)
            chunk.withUnsafeMutableBytes { raw in
                let out = raw.bindMemory(to: Int16.self)
                for i in index..<end {
                    let v = max(-1, min(1, samples[i])) * 32767
                    out[i - index] = Int16(v.rounded()).littleEndian
                }
            }
            try handle.write(contentsOf: chunk)
            hasher.update(data: chunk)
            index = end
        }
        let digest = hasher.finalize().map { String(format: "%02x", $0) }.joined()
        return (Int64(header.count + dataBytes), digest)
    }

    // MARK: 流程

    /// 回傳 nil 表示被取消（伺服器上的工作也刪掉）
    func transcribe(wav: URL, bytes: Int64, sha256: String, remoteId: String?) async throws -> Remote? {
        var id = remoteId
        var waited = 0
        var rejectedUploads = 0
        var recreations = 0
        /// 伺服器說收齊了、狀態還是上傳中的次數
        var settledPolls = 0
        /// 正在顯示「多久後再試」
        var waiting = false
        /// 從什麼時候開始連續連不上（R93）、伺服器收到錄音的哪裡
        var unreachableSince: Date?
        var received: Int64 = 0
        /// 真的有進展才從頭算。只看問不問得到狀態的話，網路只擋上傳（不收 PATCH、擋大的請求）、或轉好了拿不到結果時，
        /// 每一輪都問得到，10 分鐘永遠算不到、一直隔 30 秒重送同一塊
        func moved() { unreachableSince = nil; waited = 0 }
        func moved(to offset: Int64) { if offset > received { received = offset; moved() } }
        /// 伺服器上的工作不見了：重新建一個、從頭上傳；一直不見就算失敗（只去拿的改在這台電腦轉）
        func lost() throws {
            id = nil
            received = 0
            onRemoteId(nil)
            recreations += 1
            guard recreations > Self.maxRecreations else { return }
            log.error("enterprise job lost \(recreations) times, giving up")
            if options.collectOnly { throw SwitchToLocal() }
            throw Failed(message: EnterpriseServer.named(String(localized: "企業伺服器一直沒有留住這場的轉錄工作"), cloud: EnterpriseServer.cloudBusy))
        }
        onServer(ServerNote(text: ""))
        defer { onServer(nil) }
        while true {
            guard shouldContinue() else { await delete(id); return nil }
            if switchToLocal() { await delete(id); onRemoteId(nil); throw SwitchToLocal() }
            // 登出了（R49.5）：轉錄改回這台電腦，不是停著等重新登入（登入失效的才等）
            if server.isSignedOut { onRemoteId(nil); throw SwitchToLocal() }
            do {
                if id == nil {
                    // 只去拿（R50.9）：伺服器上那份不見了（過期、被取消）就改在這台電腦轉，不再上傳到不提供轉錄的伺服器
                    if options.collectOnly { throw SwitchToLocal() }
                    id = try await create(bytes: bytes, sha256: sha256)
                    onRemoteId(id)
                }
                let state = try await status(id!)
                if waiting { onServer(ServerNote(text: "")); waiting = false }
                if state.status != "uploading", state.status != "done" { moved() }
                switch state.status {
                case "uploading":
                    let sent = try await upload(id!, wav: wav, bytes: bytes, received: moved(to:))
                    moved()
                    switch sent {
                    case false?:
                        // 伺服器說收到的檔案不對，從頭再傳；連續兩次就放棄
                        received = 0
                        rejectedUploads += 1
                        if rejectedUploads > 2 { throw Failed(message: EnterpriseServer.named(String(localized: "錄音一直沒辦法完整傳到企業伺服器"), cloud: String(localized: "錄音上傳沒有完成，請稍後再試"))) }
                    case nil:
                        // 伺服器收齊了、狀態還是上傳中（驗證整個檔時連線斷了，伺服器可能一直停在這裡）：隔 3 秒再問，
                        // 約 2 分鐘還是這樣就當成工作不見了、重新建一個，不會一直快速重問
                        settledPolls += 1
                        if settledPolls > 40 {
                            settledPolls = 0
                            await delete(id)
                            try lost()
                            continue
                        }
                        try await Task.sleep(for: .seconds(3))
                    case true?:
                        settledPolls = 0
                    }
                case "queued", "running":
                    recreations = 0
                    report(state)
                    try await Task.sleep(for: .seconds(state.status == "running" ? 2 : 5))
                case "done":
                    progress(0.9)
                    do {
                        var remote = try await result(id!)
                        remote.id = id
                        return remote
                    } catch WhisperError.empty {
                        // 沒有內容：同下面的 failed，伺服器上那份刪掉，不要留到過期、重試時又拿到同一份
                        await delete(id)
                        onRemoteId(nil)
                        throw WhisperError.empty
                    }
                case "failed":
                    await delete(id)
                    onRemoteId(nil)
                    if state.errorKind == "empty" { throw WhisperError.empty }
                    if options.collectOnly { throw SwitchToLocal() }
                    throw Failed(message: state.errorMessage ?? EnterpriseServer.named(String(localized: "企業伺服器轉錄失敗"), cloud: EnterpriseServer.cloudBusy))
                default:
                    // 取消、過期（伺服器清掉了）、不認得的狀態
                    try lost()
                }
            } catch let failure as EnterpriseServer.Failure where failure.isTemporary || failure.isSetupProblem || failure.isQuota {
                if case .server(let kind, _) = failure, kind == "not_found" {
                    try lost()
                    continue
                }
                // 比方案的單場上限長：不停著等（後面的會議照常轉），使用者決定改在這台電腦轉或升級方案後重試
                if case .quotaExceeded(let quota) = failure, quota.limit == "maxMeetingMinutes" {
                    await delete(id)
                    onRemoteId(nil)
                    throw TooLong(message: failure.errorDescription ?? "")
                }
                // 連不上（網路、伺服器出錯）連續太久：自動改在這台電腦轉錄（R93）；伺服器忙、登入失效照舊等
                var limit: TimeInterval?
                if Self.isUnreachable(failure) {
                    let since = unreachableSince ?? Date()
                    unreachableSince = since
                    let left = Self.autoLocalAfter - Date().timeIntervalSince(since)
                    if left <= 0 {
                        await delete(id)
                        onRemoteId(nil)
                        log.info("enterprise server unreachable for \(Int(Self.autoLocalAfter))s, switching to local transcription")
                        throw SwitchToLocal(automatic: true)
                    }
                    limit = left
                } else {
                    unreachableSince = nil
                }
                waited += 1
                waiting = true
                try await waitForServer(failure, attempt: waited, atMost: limit)
            } catch let failure as EnterpriseServer.Failure {
                if case .server(let kind, _) = failure, kind == "not_found" {
                    try lost()
                    continue
                }
                await delete(id)
                onRemoteId(nil)
                // 只去拿（R50.9）：伺服器拒絕了（例如公司關掉了轉錄）就改在這台電腦轉
                if options.collectOnly { throw SwitchToLocal() }
                throw Failed(message: failure.errorDescription ?? "")
            }
        }
    }

    /// 等伺服器時的階段名稱（狀態列不接「中」、不顯示百分比，AppModel 的 label 比對這個字）
    nonisolated static var waitingStage: String {
        EnterpriseServer.named(String(localized: "等企業伺服器"), cloud: String(localized: "等拾音雲端"))
    }

    /// 等伺服器（R50.5）：30 秒、1 分鐘、2 分鐘…最長 5 分鐘再試；登入失效時等使用者重新登入（每 5 秒看一次）
    private func waitForServer(_ failure: EnterpriseServer.Failure, attempt: Int, atMost limit: TimeInterval? = nil) async throws {
        let setup = failure.isSetupProblem
        // 額度用完（R136.7）：一分鐘再問一次（升級了就接著轉），使用者也可以改在這台電腦轉錄
        var seconds = failure.isQuota ? 60 : setup ? 5 : min(300, 30 * (1 << min(attempt - 1, 4)))
        // 快到自動改本機的時間（R93）時只等到那時候
        if let limit { seconds = max(1, min(seconds, Int(limit.rounded(.up)))) }
        let text: String
        if setup || failure.isQuota { text = failure.errorDescription ?? "" }
        // 拾音雲端：忙、出錯、連不上都是中性的說法；沒有網路時照實說（R164、design §109.8）
        else if EnterpriseServer.isCloud {
            text = NetworkStatus.isOffline ? String(localized: "目前沒有網路，連上後會自動再試") : String(localized: "拾音雲端忙碌中，\(seconds) 秒後自動再試")
        } else if case .server(let kind, _) = failure {
            text = kind == "busy" ? String(localized: "等企業伺服器：伺服器忙，\(seconds) 秒後再試") : String(localized: "等企業伺服器：伺服器出錯，\(seconds) 秒後再試")
        } else { text = String(localized: "等企業伺服器：連不上，\(seconds) 秒後再試") }
        onServer(ServerNote(text: text, waiting: true, quota: failure.isQuota))
        stage(Self.waitingStage)
        log.info("waiting for enterprise server: \(failure.isSetupProblem ? "login" : "unreachable", privacy: .public)")
        let startedOffline = NetworkStatus.isOffline
        for _ in 0..<seconds {
            try await Task.sleep(for: .seconds(1))
            guard shouldContinue() else { return }
            if switchToLocal() || server.isSignedOut { return }
            // 重新登入了就馬上再試
            if setup && server.isSignedIn { return }
            // 開始等時沒有網路、現在連上了：馬上再試（間隔一路加到 5 分鐘，不然網路回來後「目前沒有網路」還掛好幾分鐘）
            if startedOffline && !NetworkStatus.isOffline { return }
        }
    }

    /// 算「連不上」的失敗（R93）：網路不通、伺服器出錯；伺服器忙（在排隊）不算
    private static func isUnreachable(_ failure: EnterpriseServer.Failure) -> Bool {
        switch failure {
        case .unreachable: return true
        case .server(let kind, _): return kind == "server_error"
        default: return false
        }
    }

    /// 前面還有人在排（R167）：拾音雲端照方案排隊（付費的在免費的前面），付費的寫「訂閱優先」，免費的旁邊給「訂閱優先轉錄…」。
    /// 照這場工作的 prioritized（伺服器看工作本身的優先序：方案剛換、換了工作區都對得上）；舊的雲端沒有這個欄位時看帳號的方案，
    /// 不是優先的時候順便重拿帳號（30 秒內不重拿）：剛到期的人帳號還記著付費方案、不給按鈕，拿到 free 就給。公司的伺服器沒有方案，照舊
    func queueNote(ahead: Int, prioritized: Bool?) -> ServerNote {
        let cloud = server.kind == .cloud
        if cloud, prioritized != true { Task { await server.refreshCloudAccount() } }
        return Self.queueNote(ahead: ahead, cloud: cloud, plan: server.cloudAccount?.planId, prioritized: prioritized)
    }

    /// plan：雲端帳號的方案 id（free、standard、pro…；還沒拿到是 nil）；prioritized：伺服器說這場照付費的優先序排（舊的雲端沒有是 nil）
    nonisolated static func queueNote(ahead: Int, cloud: Bool, plan: String?, prioritized: Bool?) -> ServerNote {
        let plain = ServerNote(text: String(localized: "前面還有 \(ahead) 場"), queued: true)
        let priority = ServerNote(text: String(localized: "訂閱優先，前面還有 \(ahead) 場"), queued: true)
        let upgrade = ServerNote(text: plain.text, queued: true, upgrade: true)
        guard cloud else { return plain }
        let known = plan.flatMap { $0.isEmpty ? nil : $0 }
        switch prioritized {
        case true?: return priority
        // 沒有優先：付費的方案（後台把那個方案的優先序設成 0）不叫他升級
        case false?: return known.map { $0 == "free" } ?? true ? upgrade : plain
        case nil:
            guard let known else { return plain }
            return known == "free" ? upgrade : priority
        }
    }

    /// 階段的文字會接「中 N%」（「企業伺服器轉錄中 42%」），排隊第幾放在後面的說明；排隊時只接「中」（ServerNote.queued）
    private func report(_ state: JobState) {
        if state.status == "queued" {
            stage(EnterpriseServer.named(String(localized: "企業伺服器排隊"), cloud: String(localized: "拾音雲端排隊")))
            if state.stage == "waiting_models" { onServer(ServerNote(text: String(localized: "伺服器正在準備模型"), queued: true)) }
            // 現在沒有轉錄主機能接（主機斷線、外接的辨識服務暫時不能用，design §36.2）：中性的說法，比排第幾優先
            else if state.stage == "busy" { onServer(ServerNote(text: String(localized: "伺服器忙碌中，請稍候"), queued: true)) }
            else if let ahead = state.queueAhead, ahead > 0 { onServer(queueNote(ahead: ahead, prioritized: state.prioritized)) }
            else { onServer(ServerNote(text: "", queued: true)) }
            progress(0.1)
        } else {
            stage(EnterpriseServer.named(String(localized: "企業伺服器轉錄"), cloud: String(localized: "拾音雲端轉錄")))
            onServer(ServerNote(text: ""))
            progress(0.1 + 0.8 * (state.progress ?? 0))
        }
    }

    // MARK: API（M§36.2）

    struct JobState {
        var status: String
        var queueAhead: Int?
        var stage: String?
        var progress: Double?
        var errorKind: String?
        var errorMessage: String?
        /// 拾音雲端：這場照付費的優先序排（R167；公司的伺服器、舊的雲端沒有）
        var prioritized: Bool? = nil
    }

    /// 建工作時送的 settings（M§36.2；標準答案 server/settings.json）：說話者在本機辨識（D122），分聲道不送（伺服器收的是混好的單聲道）；
    /// engine 是引擎偏好（`AppSettings.serverEnginePreference`，只有 qwen 才帶，design §138.1）
    nonisolated static func settings(language: MeetingLanguage, glossary: [String], audioSource: String, minSpeakers: Int?,
                                     engine: String? = nil) -> [String: Any] {
        var settings: [String: Any] = ["language": language.rawValue, "glossary": glossary, "diarize": false,
                                       "splitChannels": false, "audioSource": audioSource]
        if let minSpeakers { settings["minSpeakers"] = minSpeakers }
        if engine == "qwen" { settings["engine"] = "qwen" }
        return settings
    }

    private func create(bytes: Int64, sha256: String) async throws -> String {
        let settings = Self.settings(language: options.language, glossary: options.glossary, audioSource: options.audioSource,
                                     minSpeakers: options.minSpeakers, engine: AppSettings.serverEnginePreference)
        let (data, response) = try await server.call("POST", "api/v1/transcriptions", json: [
            "settings": settings,
            "audio": ["format": "wav", "sampleRate": 16000, "channels": 1, "bytes": bytes, "sha256": sha256],
        ])
        guard response.statusCode == 201, let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let id = json["id"] as? String else { throw EnterpriseServer.failure(data, response) }
        log.info("enterprise job created")
        return id
    }

    private func status(_ id: String) async throws -> JobState {
        let (data, response) = try await server.call("GET", "api/v1/transcriptions/\(id)", timeout: 30)
        guard response.statusCode == 200, let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let status = json["status"] as? String else { throw EnterpriseServer.failure(data, response) }
        let error = json["error"] as? [String: Any]
        // 進度限在 0～1：畫面拿來算百分比（Int 換不了的值會當掉）
        let progress = (json["progress"] as? Double).map { $0.isFinite ? min(1, max(0, $0)) : 0 }
        return JobState(status: status, queueAhead: json["queueAhead"] as? Int, stage: json["stage"] as? String,
                      progress: progress, errorKind: error?["kind"] as? String, errorMessage: error?["message"] as? String,
                      prioritized: json["prioritized"] as? Bool)
    }

    /// 從伺服器收到的地方接著傳（HEAD 問位置），一次 8 MB。回傳 false 表示伺服器說檔案不對、要從頭傳；nil 表示伺服器早就收齊了、這次沒有送。
    /// 伺服器給的位置不合理（負的、比檔案大）就從頭傳；位置一直不往前就算失敗，不會一直重送（design §36.2）。
    /// received：伺服器收到哪裡（上次斷掉的那一塊可能收了一部分）
    private func upload(_ id: String, wav: URL, bytes: Int64, received: (Int64) -> Void) async throws -> Bool? {
        let (_, head) = try await server.call("HEAD", "api/v1/transcriptions/\(id)/audio", timeout: 30)
        guard head.statusCode == 200 else { throw EnterpriseServer.Failure.server(kind: "not_found", message: "") }
        var offset = Self.offset(head, bytes: bytes) ?? 0
        received(offset)
        if offset >= bytes { return nil }
        let file = try FileHandle(forReadingFrom: wav)
        defer { try? file.close() }
        stage(String(localized: "上傳錄音"))
        let chunks = Int((bytes + Int64(Self.chunkSize) - 1) / Int64(Self.chunkSize))
        var sent = 0
        var stalled = 0
        while offset < bytes {
            guard shouldContinue(), !switchToLocal() else { return true }
            sent += 1
            if stalled >= 3 || sent > chunks * 2 + 3 {
                log.error("enterprise upload offset not advancing")
                throw Failed(message: EnterpriseServer.named(String(localized: "錄音一直沒辦法完整傳到企業伺服器"), cloud: String(localized: "錄音上傳沒有完成，請稍後再試")))
            }
            try file.seek(toOffset: UInt64(offset))
            let chunk = try file.read(upToCount: Self.chunkSize) ?? Data()
            if chunk.isEmpty { break }
            let (data, response) = try await server.call("PATCH", "api/v1/transcriptions/\(id)/audio", body: chunk, headers: [
                "Upload-Offset": String(offset), "Content-Type": EnterpriseServer.chunkType,
            ], timeout: 300)
            let before = offset
            switch response.statusCode {
            case 204:
                offset = Self.offset(response, bytes: bytes) ?? offset + Int64(chunk.count)
            case 409:
                offset = Self.offset(response, bytes: bytes) ?? 0
            case 400:
                log.error("enterprise upload rejected, restarting")
                return false
            default:
                throw EnterpriseServer.failure(data, response)
            }
            stalled = offset > before ? 0 : stalled + 1
            received(offset)
            progress(0.1 * Double(offset) / Double(max(bytes, 1)))
        }
        return true
    }

    /// 伺服器回的 Upload-Offset：沒有、不是數字是 nil；負的、比檔案大當成 0（從頭傳）
    private static func offset(_ response: HTTPURLResponse, bytes: Int64) -> Int64? {
        guard let value = response.value(forHTTPHeaderField: "Upload-Offset").flatMap({ Int64($0) }) else { return nil }
        return (0...bytes).contains(value) ? value : 0
    }

    private func result(_ id: String) async throws -> Remote {
        let (data, response) = try await server.call("GET", "api/v1/transcriptions/\(id)/result", timeout: 120)
        guard response.statusCode == 200, let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              json["segments"] is [[String: Any]] else { throw EnterpriseServer.failure(data, response) }
        return try Self.parse(json)
    }

    /// 伺服器的結果換成段落（M§36.2；標準答案 server/result.json）：少了開始、結束、文字的段落略過；一段都沒有是「沒有辨識出文字」。
    /// 時間不合理的段落也略過（不是有限的數字、開始是負的、結束比開始早、超過 maxSeconds），接縫只留 0～maxSeconds（同 Windows）。
    /// 說話者在本機辨識，結果裡的 speaker、voices 不用
    nonisolated static func parse(_ json: [String: Any]) throws -> Remote {
        let items = json["segments"] as? [[String: Any]] ?? []
        let segments = items.compactMap { item -> TranscribedSegment? in
            guard let start = item["start"] as? Double, let end = item["end"] as? Double, let text = item["text"] as? String,
                  start.isFinite, end.isFinite, start >= 0, end >= start, end <= maxSeconds else { return nil }
            return TranscribedSegment(start: start, end: end, text: text, lowConfidence: item["lowConfidence"] as? Bool ?? false)
        }
        if segments.isEmpty { throw WhisperError.empty }
        let seams = (json["seams"] as? [Any] ?? []).compactMap { $0 as? Double }.filter { $0.isFinite && $0 >= 0 && $0 <= maxSeconds }
        return Remote(segments: segments, seams: seams,
                      engine: json["transcribedWith"] as? String ?? json["engine"] as? String ?? "breeze")
    }

    private func delete(_ id: String?) async { await Self.remove(id) }

    /// 刪掉伺服器上的工作（錄音、結果）；送不出去不管，伺服器過期會自己清
    static func remove(_ id: String?) async {
        guard let id else { return }
        _ = try? await EnterpriseServer.shared.call("DELETE", "api/v1/transcriptions/\(id)", timeout: 15)
    }
}
