import XCTest
@testable import Shiyin

/// 這一場用哪個引擎（TranscriptionOptions.resolve，design §119.1）：R50.9 改過兩次都是這裡，一格一格寫下來
final class EngineResolveTests: ShiyinTestCase {
    private typealias Inputs = TranscriptionOptions.EngineInputs

    /// 中文、設定 Breeze、Breeze 下載好了、沒登入企業伺服器
    private func inputs(_ change: (inout Inputs) -> Void = { _ in }) -> Inputs {
        var value = Inputs(setting: "breeze", wanted: .breeze, engineSetting: true, wantedDownloaded: true, breezeDownloaded: true,
                           hasAccount: false, serverTranscribes: false)
        change(&value)
        return value
    }

    private func check(_ inputs: Inputs, _ engine: TranscriptionOptions.Engine, collectOnly: Bool = false,
                       file: StaticString = #filePath, line: UInt = #line) {
        let result = TranscriptionOptions.resolve(inputs)
        XCTAssertEqual(result.engine, engine, file: file, line: line)
        XCTAssertEqual(result.collectOnly, collectOnly, file: file, line: line)
    }

    func testLocalEngines() {
        check(inputs(), .breeze)
        check(inputs { $0.setting = "system" }, .system)
        // 模型還沒下載好：這一場先用 macOS 內建（D35）
        check(inputs { $0.wantedDownloaded = false; $0.breezeDownloaded = false }, .system)
        // Qwen3-ASR 下載好了
        check(inputs { $0.setting = "qwen"; $0.wanted = .qwen }, .qwen)
        // 選了 Qwen3-ASR 還沒下載好、有 Breeze：先用 Breeze（R43.7）
        check(inputs { $0.setting = "qwen"; $0.wanted = .qwen; $0.wantedDownloaded = false }, .breeze)
        // 兩個都沒有
        check(inputs { $0.setting = "qwen"; $0.wanted = .qwen; $0.wantedDownloaded = false; $0.breezeDownloaded = false }, .system)
        // 粵語固定 Qwen3-ASR（沒得選）：還沒下載好時不用 Breeze，先用內建（design §41.3）
        check(inputs { $0.wanted = .qwen; $0.engineSetting = false; $0.wantedDownloaded = false }, .system)
        check(inputs { $0.wanted = .qwen; $0.engineSetting = false }, .qwen)
        // 日文、韓文用 large-v3-turbo（走 whisper 那條路）
        check(inputs { $0.wanted = .japanese; $0.engineSetting = false }, .breeze)
        check(inputs { $0.wanted = .japanese; $0.engineSetting = false; $0.wantedDownloaded = false }, .system)
        // 設定是內建時不看模型
        check(inputs { $0.setting = "system"; $0.wantedDownloaded = false; $0.breezeDownloaded = false }, .system)
    }

    func testEnterpriseServer() {
        let server: (inout Inputs) -> Void = { $0.setting = "server"; $0.hasAccount = true; $0.serverTranscribes = true }
        check(inputs(server), .server)
        // 這個語言的模型有沒有下載好都一樣交給伺服器
        check(inputs { server(&$0); $0.wantedDownloaded = false; $0.breezeDownloaded = false }, .server)
        // 這一場按了「改在這台電腦轉錄」（R50.5）
        check(inputs { server(&$0); $0.local = true }, .breeze)
        check(inputs { server(&$0); $0.local = true; $0.wantedDownloaded = false; $0.breezeDownloaded = false }, .system)
        // 設定還是伺服器、但登出了：照本機
        check(inputs { $0.setting = "server" }, .breeze)
        // 登入著、設定不是伺服器：照本機
        check(inputs { $0.hasAccount = true; $0.serverTranscribes = true }, .breeze)
        check(inputs { $0.hasAccount = true; $0.serverTranscribes = true; $0.uploaded = true }, .breeze)
    }

    /// 公司關掉伺服器轉錄（R50.9）
    func testServerTranscriptionTurnedOff() {
        let off: (inout Inputs) -> Void = { $0.setting = "server"; $0.hasAccount = true; $0.serverTranscribes = false }
        // 新的工作照本機
        check(inputs(off), .breeze)
        // 已經送出去的：照樣去拿、不再上傳
        check(inputs { off(&$0); $0.uploaded = true }, .server, collectOnly: true)
        // 設定已經被改回本機（重讀 info 時會改）也一樣去拿
        check(inputs { off(&$0); $0.setting = "breeze"; $0.uploaded = true }, .server, collectOnly: true)
        // 已經送出去、又按了改在這台電腦
        check(inputs { off(&$0); $0.uploaded = true; $0.local = true }, .breeze)
        // 登出了（沒有帳號）：有 remoteId 也不去拿
        check(inputs { $0.setting = "server"; $0.uploaded = true }, .breeze)
        // 公司還提供時，已經送出去的照一般的伺服器轉錄（不是只去拿）
        check(inputs { $0.setting = "server"; $0.hasAccount = true; $0.serverTranscribes = true; $0.uploaded = true }, .server)
    }

    /// whisper 先辨識說話者、切短段再轉（design §138.5、D269）：只有 large-v3-turbo 的語言；評估指定了模型、開關照指定的
    func testWhisperByTurns() {
        var options = TranscriptionOptions()
        options.language = .ja
        XCTAssertTrue(options.whisperByTurns)
        options.language = MeetingLanguage(rawValue: "ko")!
        XCTAssertTrue(options.whisperByTurns)
        options.language = .zh
        XCTAssertFalse(options.whisperByTurns)
        options.language = .en
        XCTAssertFalse(options.whisperByTurns)
        options.language = .ja
        options.model = "/tmp/other.bin"
        XCTAssertFalse(options.whisperByTurns)
        options.tuning = TranscriptionOptions.DecoderTuning(whisperTurns: true)
        XCTAssertTrue(options.whisperByTurns)
        options.model = nil
        options.tuning = TranscriptionOptions.DecoderTuning(whisperTurns: false)
        XCTAssertFalse(options.whisperByTurns)
    }
}
