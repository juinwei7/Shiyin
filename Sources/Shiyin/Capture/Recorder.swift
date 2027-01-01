import AVFoundation
import AppKit
import Observation

/// 錄音（design §5、R1、R2）：統籌音源、寫檔、即時逐字稿、暫停、音量
@MainActor
@Observable
final class Recorder {
    struct Result {
        var meetingId: Int64
        var file: URL?
        var duration: Double
        var error: String?
        /// 沒人說話太久而自動停止（R48.2）：最後有人說話的秒數
        var idleSince: Double? = nil
        /// 到了定時停止的時間（R110.3）
        var scheduled = false
        /// 這場錄音麥克風暫停的時段（R116.7），都有 end
        var micPauses: [MicPause] = []
    }

    /// 麥克風暫停的一段（R116.7、design §90.2）：還沒繼續時 end 是 nil
    struct MicPause: Equatable {
        var start: Double
        var end: Double?
    }

    struct LiveLine: Identifiable, Hashable {
        let id = UUID()
        var start: Double
        var end: Double
        var text: String
    }

    private(set) var isRecording = false
    private(set) var isPaused = false
    /// 單獨暫停麥克風、電腦聲音照錄（design §90、R116）：只在麥克風＋電腦聲音時
    private(set) var micPaused = false
    /// 麥克風暫停的時段（R116.7）：只在暫停、繼續時改
    private(set) var micPauses: [MicPause] = []
    private(set) var meetingId: Int64?
    private(set) var startedAt: Date?
    /// 精確的錄音秒數（筆記的時間點、標記重點用）。每 0.05 秒變一次，畫面不要讀這個，讀 elapsedSeconds（design §25）
    @ObservationIgnored private(set) var elapsed: Double = 0
    /// 畫面顯示的錄音秒數：整秒變了才更新
    private(set) var elapsedSeconds = 0
    /// 音量（0～1）。不讓 SwiftUI 觀察：音量條（LevelMeter）自己定時來讀，
    /// 不然說話時每秒變十幾次，每次整個視窗都要重新排版（design §25）
    @ObservationIgnored private(set) var micLevel: Float = 0
    @ObservationIgnored private(set) var systemLevel: Float = 0
    private(set) var source = "mic"            // mic / system / both
    private(set) var liveLines: [LiveLine] = []
    /// 有沒有任何定稿的句子（錄音中提問，design §129.1）：只在第一句定稿、新的錄音開始時變；提問區看這個、不看 liveLines
    private(set) var hasLiveLines = false
    private(set) var volatileText = ""
    private(set) var liveStatus = ""
    /// 系統聲音一直是靜音：可能沒有允許「錄製系統音訊」或沒有東西在播
    private(set) var systemSilent = false
    var permissionDenied = false
    var failureMessage: String?
    /// 自動偵測換了會議語言（design §18.8）：錄音畫面顯示「改回」
    private(set) var languageSwitch: (from: MeetingLanguage, to: MeetingLanguage)?
    /// 有音源超過 3 秒沒送資料、正在重新連接（design §20.2）：錄音畫面的提示列顯示
    private(set) var deviceWarning: String?

    /// 收音提醒（design §26.1、R24.1、R24.3）
    enum LevelHint: String {
        case silent   // 麥克風的聲音完全是 0
        case suppressed   // 幾乎沒聲音：被別的 app 的語音處理佔住（design §45、R57）
        case systemDenied   // 沒有「錄製系統音訊」的權限，電腦聲音全是 0（design §51.1、R75）
        case quiet    // 有人在說話，但聲音很小
        case noisy    // 背景一直很大聲

        /// 錄音畫面、選單列、通知都用同一句（R42）
        var text: String {
            switch self {
            case .silent: return String(localized: "麥克風沒有收到聲音：可能被靜音、被其他 app 佔用，或選錯了麥克風。可以在設定的「錄音」換一個。")
            case .suppressed: return Self.suppressedText(nil)
            case .systemDenied: return String(localized: "拾音沒有「錄製系統音訊」的權限，錄不到電腦的聲音（線上會議裡其他人說話的聲音）：請到「系統設定 → 隱私權與安全性 → 錄製螢幕與系統錄音」允許拾音。")
            case .quiet: return String(localized: "聲音有點小：手機或筆電放近說話的人一點。")
            case .noisy: return String(localized: "背景有點吵，說話者可能分不準。錄完可以用「重新辨識說話者」告訴拾音大約幾個人。")
            }
        }

        /// 提示列、選單列的圖示
        var symbol: String {
            switch self {
            case .noisy: return "waveform.badge.exclamationmark"
            case .systemDenied: return "speaker.slash"
            default: return "mic.badge.xmark"
            }
        }

        /// 被佔住的提示要寫出是哪個 app（design §45.3、R57.1、R57.2）：瀏覽器、找不到是誰時建議改用 Chrome，其他 app 只建議換麥克風
        static func suppressedText(_ user: MeetingDetector.MicrophoneUser?) -> String {
            guard let user, !user.isBrowser else {
                let name = user?.name ?? String(localized: "其他 app")
                return String(localized: "麥克風幾乎收不到聲音：\(name) 可能正在用這支麥克風做回音消除（例如用 Safari 開的 Google Meet），拾音收不到你的聲音。請改用 Chrome 開會，或讓會議和拾音用不同的麥克風。")
            }
            return String(localized: "麥克風幾乎收不到聲音：\(user.name) 可能正在用這支麥克風做回音消除，拾音收不到你的聲音。請讓 \(user.name) 和拾音用不同的麥克風。")
        }

        /// Mac 上的通話佔住麥克風（design §45.5、R57.7）：沒有收到聲音、幾乎收不到聲音都換成這句
        static var callText: String {
            String(localized: "麥克風被 Mac 上的通話（iPhone 轉接的電話、FaceTime）佔住，拾音收不到你的聲音。請讓通話用 AirPods 或其他耳機的麥克風，或在 iPhone 上接聽。")
        }
    }
    private(set) var levelHint: LevelHint?
    /// 提示的文字（錄音畫面、選單列、通知共用，R42）
    func text(for hint: LevelHint) -> String {
        if hint == .silent || hint == .suppressed, suppressedBy?.isCall == true { return LevelHint.callText }
        return hint == .suppressed ? LevelHint.suppressedText(suppressedBy) : hint.text
    }
    /// 沒有收到聲音、被佔住的提示出現時，正在用麥克風的 app（design §45.2、§45.5）；AppModel 接到 MeetingDetector
    @ObservationIgnored var microphoneUser: (() -> MeetingDetector.MicrophoneUser?)?
    @ObservationIgnored private var suppressedBy: MeetingDetector.MicrophoneUser?
    /// 這場錄音稍早的背景音量（最低值）；晚 10 秒才算數，還沒算數的放 pendingFloor（design §45.1）
    @ObservationIgnored private var micFloor: Float?
    @ObservationIgnored private var pendingFloor: [Float] = []
    /// 幾乎沒聲音之後 30 秒內的背景不算：30 秒的音量裡還有那時候的
    @ObservationIgnored private var floorHold = 0

    /// 正在收音的麥克風（design §38.3、R58.2）：開始、重新開始、換麥克風後更新
    private(set) var micDevice: AudioDevices.Device?
    /// 用藍牙耳機的麥克風錄現場會議（design §38.4、R58.3）
    struct MicHint: Equatable {
        var name: String
        /// 這台電腦的內建麥克風，提示列的「改用」按鈕用；沒有就不放按鈕
        var builtIn: AudioDevices.Device?

        /// 錄音畫面、選單列、通知都用同一句
        var text: String {
            String(localized: "正在用「\(name)」收音：這是藍牙耳機的麥克風，人不在旁邊時錄不到現場的聲音。")
        }
    }
    private(set) var micHint: MicHint?
    @ObservationIgnored private var micHintDismissed = false
    @ObservationIgnored private var micHintNotified = false
    /// 藍牙的提示第一次出現：AppModel 決定要不要送通知（同收音提醒，design §31.5）
    @ObservationIgnored var onMicHint: ((MicHint) -> Void)?
    @ObservationIgnored private var dismissedLevelHints: Set<LevelHint> = []
    /// 這場錄音已經通知過的提示（R42.1：每種每場最多一次）
    @ObservationIgnored private var notifiedLevelHints: Set<LevelHint> = []
    /// 提示第一次出現（design §31.5）：AppModel 決定要不要送通知
    @ObservationIgnored var onLevelHint: ((LevelHint) -> Void)?
    @ObservationIgnored private var noisySeconds = 0
    @ObservationIgnored private var quietSeconds = 0
    /// 這場錄音看過「錄製系統音訊」被拒絕（design §51.1）：之後每秒再查，變成允許就重新接上電腦聲音
    @ObservationIgnored private var systemDeniedSeen = false
    @ObservationIgnored private var systemPermission: SystemAudioPermission?
    /// 因為允許了權限而重新接上電腦聲音的次數（DEBUG 的 state）
    @ObservationIgnored private(set) var permissionRestarts = 0

    /// 忘了停止錄音（design §35、R48）：最後有人說話的錄音秒數；即時逐字稿有沒有接上音訊
    @ObservationIgnored private var lastSpeechAt: Double = 0
    @ObservationIgnored private var liveActive = false
    /// 這一場即時逐字稿自己中斷、重新開始了幾次（最多 liveRestartLimit 次，之後只錄音）
    @ObservationIgnored private var liveRestarts = 0
    static let liveRestartLimit = 3
    /// 即時逐字稿最後一次有新的字（錄音的秒數）：太久沒有新字時改看電腦聲音（§35.1，即時辨識中途沒反應）
    @ObservationIgnored private var lastLiveTextAt: Double = 0
    /// 好像沒人在說話了，要停止錄音嗎？（錄音畫面、選單列顯示）
    private(set) var idlePrompt = false
    /// 提醒出現（AppModel 送通知）
    @ObservationIgnored var onIdlePrompt: (() -> Void)?
    /// 定時停止（design §84、R110）：到這個時間就停止錄音；跟著時鐘走，暫停也照算
    private(set) var stopAt: Date?
    /// 時間到了先倒數（R110.3、D192）：到這個時間才停止；nil 是沒在倒數
    private(set) var stopCountdown: Date?
    /// 倒數開始了（AppModel 顯示提醒）
    @ObservationIgnored var onStopTimerDue: (() -> Void)?
    /// 倒數 30 秒；DEBUG 可以用啟動參數縮短
    static var stopCountdownSeconds: Double { debugSeconds("stopTimerCountdownSeconds") ?? 30 }
    /// 15 分鐘提醒、30 分鐘自動停止；DEBUG 可以用啟動參數縮短（design §35.2）
    static var idleRemindSeconds: Double { debugSeconds("idleRemindSeconds") ?? 900 }
    static var idleStopSeconds: Double { debugSeconds("idleStopSeconds") ?? 1800 }
    /// 即時逐字稿這麼久沒有新的字，就當它沒反應了，有人說話改看聲音（§35.1）
    static var liveStallSeconds: Double { debugSeconds("liveStallSeconds") ?? 120 }
    private static func debugSeconds(_ key: String) -> Double? {
        #if DEBUG
        let value = UserDefaults.standard.double(forKey: key)
        return value > 0 ? value : nil
        #else
        return nil
        #endif
    }
    #if DEBUG
    @ObservationIgnored private(set) var levelCheck: [String: Any] = [:]
    /// 忘了停止錄音的狀態（design §35.2）：shiyinctl state 的 recorder.idle
    var idleInfo: [String: Any] {
        ["idleSeconds": isRecording ? elapsed - lastSpeechAt : 0, "lastSpeechAt": lastSpeechAt, "prompt": idlePrompt,
         "liveActive": liveActive, "remindAfter": Self.idleRemindSeconds, "stopAfter": Self.idleStopSeconds]
    }
    /// 定時停止（design §84）：shiyinctl state 的 recorder.stopTimer
    var stopTimerInfo: [String: Any] {
        ["remaining": stopAt.map { max(0, $0.timeIntervalSinceNow) } ?? -1, "label": stopAt.map { StopTimer.label($0) } ?? "",
         "countdown": stopCountdown.map { max(0, $0.timeIntervalSinceNow) } ?? -1]
    }
    #endif

    @ObservationIgnored var onFinished: ((Result) -> Void)?
    /// 要自動偵測語言、但語言偵測的模型還沒下載：AppModel 接到 ModelStore 開始下載
    @ObservationIgnored var onLanguageModelNeeded: (() -> Void)?
    /// 錄音開始了（全域快捷鍵標記重點這時才註冊，design §21.10）
    @ObservationIgnored var onStarted: (() -> Void)?
    /// 停止後即時辨識收尾完（最後還沒定稿的文字已經存進去），給草稿紀錄用（design §21.3）：會議 id、錄到的秒數
    @ObservationIgnored var onLiveFinished: ((Int64, Double) -> Void)?
    @ObservationIgnored var onLiveFinal: ((Int64, Double, Double, String) -> Void)?
    /// 上一行接上收尾的標點：會議、那一行現在的字
    @ObservationIgnored var onLiveTail: ((Int64, String) -> Void)?
    /// 錄音中換了會議語言（自動偵測或改回），要更新資料庫
    @ObservationIgnored var onLanguageChange: ((Int64, MeetingLanguage, LanguageSource) -> Void)?
    /// 辨識中的字變了（即時翻譯先翻這一行，design §106.3）
    @ObservationIgnored var onVolatileText: ((String) -> Void)?
    @ObservationIgnored private let tap = MixTap()
    @ObservationIgnored private var writer: RecordingWriter?
    @ObservationIgnored private var sources: [Int: AudioSource] = [:]   // 聲道 → 音源
    /// 看門狗：沒送資料的聲道 → 上次試著重新連接的時間；重新連接失敗的原因
    @ObservationIgnored private var reconnecting: [Int: Date] = [:]
    @ObservationIgnored private var reconnectErrors: [Int: String] = [:]
    @ObservationIgnored private var pendingRestarts: [Int: DispatchWorkItem] = [:]
    /// 重新連接的節奏（design §50.1）：每個聲道 60 秒內重新連接的時間、上次重新連接完的時間
    @ObservationIgnored private var restarts: [Int: [Date]] = [:]
    @ObservationIgnored private var restartedAt: [Int: Date] = [:]
    /// 重新連接在背景佇列做（design §50.2）：正在做的聲道、做完要再做一次的聲道（中途換了麥克風）
    @ObservationIgnored private var restarting: Set<Int> = []
    @ObservationIgnored private var restartAgain: Set<Int> = []
    /// 麥克風還在送資料、但一直完全是 0：上次因為這樣重新連接的時間
    @ObservationIgnored private var zeroRestartAt: Date?
    @ObservationIgnored private let deviceQueue = DispatchQueue(label: "com.weiwei.shiyin.devices", qos: .userInitiated)
    /// 磁碟空間（design §20.3）：上次檢查的時間；錄音中不到 300 MB 只提醒一次
    @ObservationIgnored private var lastDiskCheck = Date.distantPast
    @ObservationIgnored private var warnedLowDisk = false
    #if DEBUG
    /// 模擬錄音的檔案送完了，之後沒有資料是正常的
    @ObservationIgnored private var simulationEnded = false
    #endif
    @ObservationIgnored private var live: LiveTranscriber?
    @ObservationIgnored private var meterTimer: Timer?
    @ObservationIgnored private var activity: NSObjectProtocol?

    /// 這場錄音的會議語言，決定即時逐字稿的辨識語言（design §16.4）
    private(set) var language: MeetingLanguage = .zh

    var hasMic: Bool { source != "system" }
    var hasSystem: Bool { source != "mic" }
    /// 可以單獨暫停麥克風：麥克風＋電腦聲音的錄音（design §90）
    var canPauseMic: Bool { isRecording && source == "both" }

    /// 正在等使用者回答麥克風權限的詢問（第一次錄音）：這時還不算錄音中，再按一次錄音、全域快捷鍵不能再開始一場
    /// （會建兩場會議、begin 兩次，第一組音源被蓋掉、沒人停，麥克風一直開著）
    @ObservationIgnored private(set) var isAskingPermission = false

    func start(meetingId: Int64, source: String = AppSettings.recordSource, language: MeetingLanguage) {
        guard !isRecording, !isAskingPermission else { return }
        self.source = source
        self.language = language
        if source == "system" {
            begin(meetingId: meetingId, makeSources: makeDeviceSources)
            return
        }
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .authorized:
            begin(meetingId: meetingId, makeSources: makeDeviceSources)
        case .notDetermined:
            isAskingPermission = true
            AVCaptureDevice.requestAccess(for: .audio) { granted in
                Task { @MainActor in
                    self.isAskingPermission = false
                    if granted { self.begin(meetingId: meetingId, makeSources: self.makeDeviceSources) }
                    else { self.abort(meetingId, permission: true) }
                }
            }
        default:
            abort(meetingId, permission: true)
        }
    }

    #if DEBUG
    /// 只在 DEBUG：直接塞假的即時文字，壓力測試即時逐字稿的捲動（design §25）。final 是定稿的一行，volatile 是還沒定稿的字
    func injectLive(final text: String?, volatile: String) {
        if let text { appendLive(LiveLine(start: elapsed, end: elapsed, text: text)) }
        volatileText = volatile
        onVolatileText?(volatile)
    }

    /// 只在 DEBUG：用音訊檔當麥克風，驗證錄音流程（speed 是倍速）。systemOnly：當成只錄電腦聲音（一個聲道，design §35.1）
    func startSimulated(meetingId: Int64, file: URL, speed: Double, both: Bool, systemSilent: Bool = false, stereo: Bool = false,
                        systemOnly: Bool = false, language: MeetingLanguage) {
        guard !isRecording else { return }
        source = both ? "both" : systemOnly ? "system" : "mic"
        self.language = language
        simulationEnded = false
        begin(meetingId: meetingId) {
            guard FileManager.default.fileExists(atPath: file.path) else { return [] }   // 沒有音源：驗開始不了的時候（design §153.3）
            let source = FileSource(url: file, speed: speed, stereo: stereo)
            source.deviceUID = AppSettings.inputDeviceUID
            source.onEnded = { [weak self] in Task { @MainActor in self?.simulationEnded = true } }
            var list: [(Int, AudioSource)] = [(0, source)]
            if both {
                let mirror = MirroredSource()
                mirror.silent = systemSilent
                source.mirror = mirror
                list.append((1, mirror))
            }
            return list
        }
    }

    /// 只在 DEBUG：recordstall，某個聲道停止送資料幾秒，nil 是馬上恢復（design §20.2）
    func simulateStall(channel: Int, seconds: Double?) {
        (sources[0] as? FileSource)?.stall(channel: channel, seconds: seconds)
    }

    /// 只在 DEBUG：recordzero，麥克風那一聲道照常送資料但全是 0，重新連接才恢復
    func simulateZeros() {
        (sources[0] as? FileSource)?.sendZeros()
    }

    /// 只在 DEBUG：recordinterrupt，等於音源發現裝置變了。連續送幾次，驗證只會重新開始一次
    func simulateInterruption(channel: Int, times: Int = 3) {
        for _ in 0..<times { sources[channel]?.onInterruption?() }
    }

    /// 只在 DEBUG：recordflap，麥克風一直說裝置變了、重新開始很慢（design §50.4）
    func simulateFlapping(times: Int, seconds: Double) {
        (sources[0] as? FileSource)?.flap(times: times, seconds: seconds)
    }

    /// state 的 recorder.capture：各聲道收到的取樣數和時間（兩次相減就是實際的取樣速度）、電腦聲音和麥克風擷取的格式（design §50.4、§50.6）
    var captureInfo: [String: Any] {
        var info: [String: Any] = ["received": writer?.debugReceived ?? [], "uptime": ProcessInfo.processInfo.systemUptime]
        if let system = sources.values.compactMap({ $0 as? SystemAudioSource }).first { info["system"] = system.debugFormat }
        if let mic = sources.values.compactMap({ $0 as? MicrophoneSource }).first { info["mic"] = mic.debugFormat }
        return info
    }

    /// state 的 recorder.restarts：每個聲道 60 秒內重新連接的時間（錄音開始後的秒數）、正在重新連接的聲道
    var restartInfo: [String: Any] {
        let start = startedAt ?? Date()
        return ["times": Dictionary(uniqueKeysWithValues: restarts.map { ("\($0.key)", $0.value.map { (($0.timeIntervalSince(start)) * 10).rounded() / 10 }) }),
                "restarting": restarting.sorted()]
    }
    #endif

    func pause() {
        guard isRecording, !isPaused else { return }
        writer?.setPaused(true)
        isPaused = true
    }

    func resume() {
        guard isRecording, isPaused else { return }
        writer?.resetRecentLevels()
        resetMicFloor()
        (noisySeconds, quietSeconds) = (0, 0)
        markSpeech()   // 按了繼續表示人還在，重新計時（design §35.1）
        writer?.setPaused(false)
        isPaused = false
    }

    /// 單獨暫停、繼續錄麥克風（design §90、R116）：麥克風那一聲道寫 0，電腦聲音照錄
    func setMicPaused(_ value: Bool) {
        guard canPauseMic, value != micPaused else { return }
        writer?.setMicMuted(value)
        micPaused = value
        if value { micPauses.append(MicPause(start: elapsed)) } else if !micPauses.isEmpty { micPauses[micPauses.count - 1].end = elapsed }
        if !value {
            resetMicFloor()
            (noisySeconds, quietSeconds) = (0, 0)
        }
        log.info("microphone \(value ? "paused" : "resumed", privacy: .public)")
    }

    /// 「繼續錄」：人還在，重新計時（R48.1）
    func continueAfterIdle() {
        guard isRecording else { return }
        markSpeech()
    }

    /// 定時停止（R110.1）：錄音中才有作用；nil 是取消（倒數中的「繼續錄」也是）。選了新的時間就取代原本的，倒數也收起
    func setStopTimer(_ date: Date?) {
        guard isRecording, date != stopAt else { return }
        stopAt = date
        if stopCountdown != nil { stopCountdown = nil }
        if let date { log.info("stop timer set, \(Int(date.timeIntervalSinceNow))s from now") } else { log.info("stop timer cancelled") }
    }

    /// 有人在說話：重新計時，提醒收掉
    private func markSpeech() {
        lastSpeechAt = elapsed
        if idlePrompt { idlePrompt = false }
    }

    /// 即時逐字稿有新的字：有人在說話，也表示即時辨識還有反應
    private func liveHeard() {
        lastLiveTextAt = elapsed
        markSpeech()
    }

    /// 每秒檢查沒人說話多久（design §35）：15 分鐘提醒、30 分鐘自動停止
    private func checkIdle(_ writer: RecordingWriter) {
        guard AppSettings.idleStop, !isPaused else { return }
        // 即時逐字稿沒在跑時才看聲音（打字、關門也會算，只當備用，D115）。
        // 即時逐字稿在跑、但 2 分鐘沒有新的字（辨識中途沒反應）：只看電腦聲音，線上會議別人說話不會被當成沒人；
        // 打字、關門在麥克風那一聲道，不會讓錄音停不下來。只錄電腦聲音時電腦聲音在第 0 聲道
        let systemChannel = source == "both" ? 1 : source == "system" ? 0 : nil
        if !liveActive {
            if soundsLikeSpeech(writer) { markSpeech() }
        } else if let systemChannel, elapsed - lastLiveTextAt >= Self.liveStallSeconds,
                  soundsLikeSpeech(writer, channels: [systemChannel]) {
            markSpeech()
        }
        let idle = elapsed - lastSpeechAt
        if idle >= Self.idleStopSeconds {
            log.info("recording auto-stopped after \(Int(idle))s without speech")
            stop(idleSince: lastSpeechAt)
            return
        }
        let prompt = idle >= Self.idleRemindSeconds
        if prompt != idlePrompt {
            idlePrompt = prompt
            if prompt { onIdlePrompt?() }
        }
    }

    /// 最近 1 秒有 30% 以上的音框像說話（design §35.1）：比背景（最近 30 秒的第 10 百分位）大 12 dB 而且高於 -50 dBFS，
    /// 或本身就高於 -40 dBFS（一開始就一直有人說話時，背景也是說話的音量）
    private func soundsLikeSpeech(_ writer: RecordingWriter, channels: [Int]? = nil) -> Bool {
        // 暫停麥克風時只看電腦聲音：麥克風最近的音量停在暫停前（design §90）
        for channel in channels ?? (source != "both" ? [0] : micPaused ? [1] : [0, 1]) {
            let levels = writer.recentLevels(channel)
            guard levels.count >= 20 else { continue }
            let background = levels.sorted()[Int(Double(levels.count - 1) * 0.1)]
            let threshold = min(max(background + 12, -50), -40)
            let last = levels.suffix(10)
            if Double(last.filter { $0 > threshold }.count) >= Double(last.count) * 0.3 { return true }
        }
        return false
    }

    /// 換麥克風（design §38.3、R58.2）：存成設定，錄音中就接著用新的這支錄（同一個檔案，錄音不停）
    func switchMicrophone(uid: String) {
        UserDefaults.standard.set(uid, forKey: AppSettings.inputDeviceKey)
        guard isRecording, let mic = sources[0] as? MicrophoneInput else { return }
        mic.deviceUID = uid
        log.info("switching microphone")
        restartSource(0, counted: false)
    }

    /// 藍牙提示的「知道了」：這場錄音不再出現
    func dismissMicHint() {
        micHintDismissed = true
        updateMicHint()
    }

    private func updateMicDevice() {
        let device = (sources[0] as? MicrophoneInput)?.current
        if device != micDevice {
            micDevice = device
            resetMicFloor()   // 換了一支麥克風，底噪不一樣
        }
        updateMicHint()
    }

    /// 只錄麥克風（現場會議）、實際收音的是藍牙、不是使用者自己指定的那支時提示（R58.3、R58.4、D130）
    private func updateMicHint() {
        var hint: MicHint?
        if isRecording, source == "mic", !micHintDismissed, let device = micDevice, device.isBluetooth,
           device.uid != AppSettings.inputDeviceUID {
            hint = MicHint(name: device.name, builtIn: MicrophoneMonitor.shared.inputs.first(where: \.isBuiltIn))
        }
        guard hint != micHint else { return }
        micHint = hint
        if let hint, !micHintNotified {
            micHintNotified = true
            onMicHint?(hint)
        }
    }

    private func resetMicFloor() {
        micFloor = nil
        pendingFloor = []
        floorHold = 0
    }

    /// 「知道了」：這一種提示這場錄音不再出現
    func dismissLevelHint() {
        guard let levelHint else { return }
        dismissedLevelHints.insert(levelHint)
        self.levelHint = nil
    }

    func stop(idleSince: Double? = nil, scheduled: Bool = false) {
        guard isRecording, let meetingId else { return }
        // 在重新連接的佇列上停：等正在進行的重新連接做完，不會同時動 AVAudioEngine（design §50.2）
        let stopping = Array(sources.values)
        deviceQueue.sync { stopping.forEach { $0.stop() } }
        sources = [:]
        let duration = writer?.finish() ?? 0
        let file = writer?.url
        if writer?.writeFailed == true {
            // 寫不進去時關檔可能也沒更新 WAV 標頭的大小，照實際的檔案大小補上（復原流程也是這樣修）
            if let file { try? WAVRepair.repair(file) }
            failureMessage = String(localized: "錄音寫不進磁碟（可能是空間不足），已經停止錄音。停止前錄到的部分有保留，會照常轉錄。")
        }
        let live = live
        Task {
            await live?.finish()
            self.onLiveFinished?(meetingId, duration)
        }
        cleanup()
        log.info("recording stopped, \(Int(duration))s")
        // 還沒繼續的那段到錄音結束（R116.7）
        let pauses = micPauses.map { MicPause(start: $0.start, end: $0.end ?? duration) }.filter { ($0.end ?? 0) > $0.start }
        onFinished?(Result(meetingId: meetingId, file: file, duration: duration, error: nil, idleSince: idleSince, scheduled: scheduled, micPauses: pauses))
    }

    static func openPrivacySettings(_ pane: String = "Privacy_Microphone") {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?\(pane)") {
            NSWorkspace.shared.open(url)
        }
    }

    // MARK: 內部

    private func makeDeviceSources() -> [(Int, AudioSource)] {
        switch source {
        case "system": return [(0, SystemAudioSource())]
        case "both": return [(0, MicrophoneSource(deviceUID: AppSettings.inputDeviceUID)), (1, SystemAudioSource())]
        default: return [(0, MicrophoneSource(deviceUID: AppSettings.inputDeviceUID))]
        }
    }

    private func begin(meetingId: Int64, makeSources: () -> [(Int, AudioSource)]) {
        guard !isRecording else { return }
        do {
            try Paths.ensureDirectories()
            // 檔名帶會議 id：當掉後可以接回原本的會議（AppModel.recoverRecordings）
            let url = Paths.recordingDir.appendingPathComponent("\(meetingId)-\(UUID().uuidString).wav")
            let channels = source == "both" ? 2 : 1
            let writer = try RecordingWriter(url: url, channels: channels)
            // 一開始先暫停麥克風（R116.8）：音源開始送資料前就把麥克風那一聲道設成 0。等下面 setMicPaused 才設的話，
            // 開電腦聲音那段時間麥克風已經在送，開頭會錄進一小段。只有一個音源啟動成功時再打開
            let micPausedAtStart = AppSettings.micPausedAtStart && channels == 2
            if micPausedAtStart { writer.setMicMuted(true) }
            var started: [Int: AudioSource] = [:]
            var warnings: [String] = []
            for (channel, audioSource) in makeSources() {
                audioSource.onSamples = { [weak writer] samples in writer?.append(channel: channel, samples) }
                audioSource.onInterruption = { [weak self] in
                    Task { @MainActor in self?.scheduleRestart(channel) }
                }
                do {
                    try audioSource.start()
                    started[channel] = audioSource
                } catch {
                    warnings.append(error.localizedDescription)
                }
            }
            guard !started.isEmpty else {
                try? FileManager.default.removeItem(at: url)
                throw CaptureError.coreAudio(warnings.first ?? String(localized: "開始錄音"), -1)
            }
            if !warnings.isEmpty { failureMessage = String(localized: "有一個音源沒辦法啟動，只錄到另一個：\(warnings.joined(separator: String(localized: "；")))") }
            if micPausedAtStart, started.count != 2 { writer.setMicMuted(false) }
            writer.onMix = tap.handler
            writer.start()
            self.writer = writer
            self.sources = started
            warnedLowDisk = false
            checkDiskSpace(writer, starting: true)
            self.meetingId = meetingId
            startedAt = Date()
            elapsed = 0
            elapsedSeconds = 0
            levelHint = nil
            dismissedLevelHints = []
            notifiedLevelHints = []
            micHint = nil
            micHintDismissed = false
            micHintNotified = false
            (noisySeconds, quietSeconds) = (0, 0)
            systemDeniedSeen = false
            systemPermission = nil
            permissionRestarts = 0
            suppressedBy = nil
            resetMicFloor()
            lastSpeechAt = 0
            lastLiveTextAt = 0
            liveActive = false
            liveRestarts = 0
            idlePrompt = false
            liveLines = []
            hasLiveLines = false
            volatileText = ""
            systemSilent = false
            isPaused = false
            micPaused = false
            micPauses = []
            isRecording = true
            // 一開始先暫停麥克風（R116.8、design §90.3）：兩個音源都啟動了才暫停，只剩麥克風時暫停就什麼都沒錄到
            if micPausedAtStart, sources.count == 2 { setMicPaused(true) }
            activity = ProcessInfo.processInfo.beginActivity(options: [.idleSystemSleepDisabled, .userInitiated],
                                                             reason: String(localized: "拾音正在錄音"))
            let timer = Timer(timeInterval: 0.05, repeats: true) { [weak self] _ in
                MainActor.assumeIsolated { self?.tick() }
            }
            RunLoop.main.add(timer, forMode: .common)
            meterTimer = timer
            updateMicDevice()
            if AppSettings.liveTranscription { startLive(writer: writer, meetingId: meetingId) }
            startLanguageDetection(meetingId: meetingId)
            log.info("recording started (\(self.source, privacy: .public))")
            onStarted?()
        } catch {
            abort(meetingId, message: String(localized: "沒辦法開始錄音：\(error.localizedDescription)"))
        }
    }

    /// 加一句定稿的即時逐字稿；hasLiveLines 只在第一句時變（值沒變不設，§25）
    private func appendLive(_ line: LiveLine) {
        liveLines.append(line)
        if !hasLiveLines { hasLiveLines = true }
    }

    private func startLive(writer: RecordingWriter, meetingId: Int64, restarted: Bool = false) {
        let live = LiveTranscriber(language: language)
        self.live = live
        liveStatus = String(localized: "正在準備即時逐字稿…")
        liveActive = false
        live.onVolatile = { [weak self] text in
            #if DEBUG
            DebugMetrics.bump("volatileUpdate")
            #endif
            guard let self else { return }
            // 有新的字就是有人在說話（design §35.1）
            // 中文會議用簡體時轉成簡體（design §47.2）
            let text = AppSettings.script(text, for: self.language)
            if !text.isEmpty && text != self.volatileText { self.liveHeard() }
            self.volatileText = text
            self.onVolatileText?(text)
        }
        // 中途重新開始時，新的辨識從 0 秒算，要加上接上音訊時已經錄了多久
        let offset = LiveOffset()
        live.onFinal = { [weak self] start, end, text in
            guard let self else { return }
            let (start, end) = (start + offset.seconds, end + offset.seconds)
            let text = AppSettings.script(text, for: self.language)
            // 停止後馬上又開始錄：上一場收尾的最後幾行不能進新這一場的畫面（資料庫照樣寫進原本那一場）
            if self.meetingId == nil || self.meetingId == meetingId {
                self.appendLive(LiveLine(start: start, end: end, text: text))
                if !text.isEmpty { self.liveHeard() }
            }
            self.onLiveFinal?(meetingId, start, end, text)
        }
        live.onTail = { [weak self] marks in
            guard let self, self.meetingId == nil || self.meetingId == meetingId, let last = self.liveLines.last,
                  let text = ClosingMarks.close(last.text, with: marks) else { return }
            self.liveLines[self.liveLines.count - 1].text = text
            self.onLiveTail?(meetingId, text)
        }
        live.onEnded = { [weak self, weak live] error in
            guard let self, let live, self.live === live else { return }
            self.liveEnded(error, writer: writer, meetingId: meetingId)
        }
        Task {
            do {
                try await live.start()
                // 準備期間又換了語言、停止了錄音：這一個已經沒人用，收掉（不然辨識器一直留著）
                guard self.live === live else { await live.finish(); return }
                if restarted { offset.seconds = writer.recordedSeconds }
                tap.setLive(live.feedHandler)
                liveStatus = ""
                liveActive = true
            } catch {
                liveStatus = String(localized: "即時逐字稿沒辦法啟動（\(error.localizedDescription)），錄音照常進行，錄完會正式轉錄")
            }
        }
    }

    /// 即時逐字稿自己中斷了：接著重新開始（最多 3 次）。liveActive 要改掉：沒人說話多久改看聲音，
    /// 不然還在開的會 30 分鐘後會被當成沒人說話、自動停止（design §35.1，2026-12-22 code review）
    private func liveEnded(_ error: Error?, writer: RecordingWriter, meetingId: Int64) {
        tap.setLive(nil)
        liveActive = false
        volatileText = ""
        onVolatileText?("")
        // 舊的要收尾：結果斷了，系統的辨識器還開著，一場最多會累積好幾個（2026-12-22 code review）
        if let old = live { Task { await old.finish() } }
        guard isRecording, self.meetingId == meetingId else { return }
        if liveRestarts < Self.liveRestartLimit {
            liveRestarts += 1
            log.info("live transcription restarting (\(self.liveRestarts))")
            startLive(writer: writer, meetingId: meetingId, restarted: true)
        } else {
            live = nil
            liveStatus = String(localized: "即時逐字稿中斷了，錄音照常進行，錄完會正式轉錄")
        }
    }

    #if DEBUG
    /// shiyinctl livefail：當成系統的辨識出錯
    func debugFailLive() { live?.onEnded?(nil) }
    #endif

    // MARK: 自動偵測主要語言（design §18.8、R16、D21）

    /// 開始錄音後收集約 10 秒有聲音的片段，判斷是中文、英文還是日文；跟目前不同而且有把握才切換，只判斷一次
    private func startLanguageDetection(meetingId: Int64) {
        languageSwitch = nil
        let path = ModelStore.path(.languageDetection).path
        guard FileManager.default.fileExists(atPath: path) else {
            onLanguageModelNeeded?()   // 這次來不及，下次錄音就能用
            return
        }
        tap.setDetector(LanguageDetector.Collector { [weak self] samples in
            let recorder = self
            Task.detached(priority: .utility) {
                let result = Swift.Result { try LanguageDetector.detect(samples, modelPath: path) }
                await recorder?.applyDetection(result, meetingId: meetingId)
            }
        })
    }

    private func applyDetection(_ result: Swift.Result<[MeetingLanguage: Double], Error>, meetingId: Int64) {
        tap.setDetector(nil)
        guard isRecording, self.meetingId == meetingId else { return }
        switch result {
        case .success(let probabilities):
            let summary = probabilities.sorted { $0.key.rawValue < $1.key.rawValue }
                .map { "\($0.key.rawValue) \(String(format: "%.2f", $0.value))" }.joined(separator: ", ")
            log.info("language detection: \(summary, privacy: .public)")
            guard let (best, p) = probabilities.max(by: { $0.value < $1.value }).map({ ($0.key, $0.value) }),
                  best.profile.family != language.profile.family, p >= LanguageDetector.threshold else { return }   // 同一個語系不切（design §41.4）
            let from = language
            switchLanguage(to: best, source: .detected)
            languageSwitch = (from, best)
        case .failure(let error):
            log.error("language detection failed: \(error.localizedDescription, privacy: .public)")
        }
    }

    /// 錄音中換會議語言：即時逐字稿用新的語言重新開始（之前的逐字稿保留，錄完會正式轉錄）
    func switchLanguage(to newLanguage: MeetingLanguage, source: LanguageSource) {
        guard isRecording, let meetingId, let writer, newLanguage != language else { return }
        language = newLanguage
        languageSwitch = nil
        tap.setDetector(nil)
        onLanguageChange?(meetingId, newLanguage, source)
        guard AppSettings.liveTranscription else { return }
        tap.setLive(nil)
        // 舊的辨識收尾送來的是用錯的語言聽的，不加進逐字稿
        let old = live
        old?.onFinal = nil
        old?.onTail = nil
        old?.onVolatile = nil
        old?.onEnded = nil
        volatileText = ""
        Task { await old?.finish() }
        startLive(writer: writer, meetingId: meetingId, restarted: true)
    }

    private func tick() {
        guard let writer else { return }
        if writer.writeFailed {
            stop()
            return
        }
        // 定時停止（design §84）：放在整秒的判斷外面，暫停時 elapsed 不走也要停。時間到先倒數，倒數完才停（R110.3）
        if let stopAt, Date() >= stopAt {
            if let stopCountdown {
                if Date() >= stopCountdown {
                    log.info("recording stopped at the scheduled time")
                    stop(scheduled: true)
                    return
                }
            } else {
                stopCountdown = Date().addingTimeInterval(Self.stopCountdownSeconds)
                log.info("stop timer reached, counting down")
                onStopTimerDue?()
            }
        }
        // 觀察的屬性只在值真的變了才設（@Observable 設成同樣的值也會讓畫面重算，design §25）
        elapsed = writer.recordedSeconds
        let seconds = Int(elapsed)
        if seconds != elapsedSeconds {
            elapsedSeconds = seconds
            checkLevels(writer)
            checkIdle(writer)
            guard isRecording else { return }   // 沒人說話太久，剛自動停止
            updateDeviceWarning()   // 「一直在重新連接」1 分鐘沒再重新連接就收起（design §50.1）
        }
        var silent = systemSilent
        if source == "both" {
            micLevel = writer.level(0)
            systemLevel = writer.level(1)
            silent = writer.silence(1) > 15
        } else if source == "system" {
            systemLevel = writer.level(0)
            silent = writer.silence(0) > 15
        } else {
            micLevel = writer.level(0)
        }
        if silent != systemSilent { systemSilent = silent }
        watchdog(writer)
        if Date().timeIntervalSince(lastDiskCheck) >= 30 { checkDiskSpace(writer, starting: false) }
    }

    /// 收音提醒（design §26.1）：每秒看麥克風最近 30 秒的音量。第 90 百分位是說話的音量、第 10 百分位是背景
    private func checkLevels(_ writer: RecordingWriter) {
        guard !isPaused else { return }
        let systemDenied = checkSystemPermission(writer)
        // 暫停麥克風時也走這條：麥克風的提醒都不出現（design §90）
        guard hasMic, !micPaused else {
            updateLevelHint(systemDenied ? .systemDenied : nil)
            #if DEBUG
            levelCheck = ["hint": levelHint?.rawValue ?? "", "systemPermission": systemPermission?.rawValue ?? "",
                          "systemSilentSeconds": writer.silence(source == "both" ? 1 : 0), "micPaused": micPaused,
                          "text": levelHint.map { text(for: $0) } ?? ""]
            #endif
            return
        }
        let silent = writer.silence(0) > 10
        let recent = writer.recentLevels(0)
        let levels = recent.sorted()
        var speech: Float = 0, background: Float = 0
        if levels.count >= 300 {
            speech = levels[Int(Double(levels.count - 1) * 0.9)]
            background = levels[Int(Double(levels.count - 1) * 0.1)]
            noisySeconds = background > -36 ? noisySeconds + 1 : 0
            // 說話比背景大 4 dB 以上才算有人在說話（完全安靜時聲音很平），不是安靜的停頓
            quietSeconds = speech < -50 && speech - background >= 4 ? quietSeconds + 1 : 0
        }
        // 被別的 app 的語音處理佔住（design §45.1、R57）：最近 8 秒幾乎沒聲音（完全是 0 的不算），
        // 而且是內建麥克風、或這場錄音稍早的背景比現在高 12 dB 以上
        var nearSilent = false, suppressed = false
        if recent.count >= 80 {
            let tail = recent.suffix(80).sorted()
            nearSilent = tail.count(where: { $0 > -119 && $0 < -70 }) >= 72
            if nearSilent {
                quietSeconds = 0   // 不是「聲音有點小」（R57.3）
                pendingFloor = []
                floorHold = 30
                suppressed = micIsBuiltIn || micFloor.map { $0 - tail[71] >= 12 } ?? false
            } else if floorHold > 0 {
                floorHold -= 1
            } else if levels.count >= 300 {
                pendingFloor.append(background)
                if pendingFloor.count > 10 {
                    let value = pendingFloor.removeFirst()
                    if value > -119 { micFloor = min(micFloor ?? value, value) }
                }
            }
        }
        let hint: LevelHint? = silent ? .silent : suppressed ? .suppressed : systemDenied ? .systemDenied
            : quietSeconds >= 60 ? .quiet : noisySeconds >= 45 ? .noisy : nil
        updateLevelHint(hint)
        #if DEBUG
        levelCheck = ["speech": speech, "background": background, "frames": levels.count, "silentSeconds": writer.silence(0),
                      "noisySeconds": noisySeconds, "quietSeconds": quietSeconds, "hint": levelHint?.rawValue ?? "",
                      "nearSilent": nearSilent, "floor": micFloor ?? 0, "suppressedApp": suppressedBy?.name ?? "",
                      "systemPermission": systemPermission?.rawValue ?? "",
                      "systemSilentSeconds": hasSystem ? writer.silence(source == "both" ? 1 : 0) : 0,
                      "text": levelHint.map { text(for: $0) } ?? ""]
        #endif
    }

    private func updateLevelHint(_ hint: LevelHint?) {
        let shown = hint.flatMap { dismissedLevelHints.contains($0) ? nil : $0 }
        guard shown != levelHint else { return }
        // 是哪個 app 在提示出現時決定，之後不跟著變（design §45.2）；沒有收到聲音時也看是不是 Mac 上的通話（§45.5）
        if shown == .suppressed || shown == .silent { suppressedBy = microphoneUser?() }
        levelHint = shown
        // 第一次出現才通知（R42.1）；提示消失又出現不再通知
        if let shown, notifiedLevelHints.insert(shown).inserted { onLevelHint?(shown) }
    }

    /// 錄不到電腦聲音（design §51.1、R75.2）：電腦聲音那一聲道完全是 0 超過 5 秒時才查權限；被拒絕就提示。
    /// 看過被拒絕之後每秒再查（按了「知道了」也一樣），變成允許就重新接上電腦聲音，不用重新開始錄音
    private func checkSystemPermission(_ writer: RecordingWriter) -> Bool {
        guard hasSystem else { return false }
        let channel = source == "both" ? 1 : 0
        guard systemDeniedSeen || writer.silence(channel) >= 5 else { return false }
        systemPermission = SystemAudioPermission.status()
        if systemPermission == .denied {
            systemDeniedSeen = true
            return writer.silence(channel) >= 5
        }
        if systemDeniedSeen && systemPermission == .granted {
            systemDeniedSeen = false
            permissionRestarts += 1
            restartSource(channel, counted: false)
        }
        return false
    }

    /// 正在收音的是這台 Mac 的內建麥克風；模擬錄音沒有真的裝置，DEBUG 用 -debugMicBuiltIn YES 當成內建（design §45.4）
    private var micIsBuiltIn: Bool {
        #if DEBUG
        if UserDefaults.standard.bool(forKey: "debugMicBuiltIn") { return true }
        #endif
        return micDevice?.isBuiltIn == true
    }

    /// 開始錄音時剩不到 1 GB、錄音中剩不到 300 MB 就提醒（錄音照常進行；寫不進去時 tick 會停止錄音）
    private func checkDiskSpace(_ writer: RecordingWriter, starting: Bool) {
        lastDiskCheck = Date()
        // ForImportantUsage 含可以清掉的空間，但磁碟映像、外接磁碟會回傳 0，所以跟一般的剩餘空間取大的
        guard let values = try? Paths.recordingDir.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey, .volumeAvailableCapacityKey])
        else { return }
        let available = max(values.volumeAvailableCapacityForImportantUsage ?? 0, Int64(values.volumeAvailableCapacity ?? 0))
        guard available < (starting ? 1_000_000_000 : 300_000_000), starting || !warnedLowDisk else { return }
        if !starting { warnedLowDisk = true }
        // 16 kHz、16 位元：單聲道每小時約 115 MB，雙聲道約 230 MB
        let bytesPerMinute = CaptureFormat.sampleRate * 2 * Double(writer.channels) * 60
        let minutes = Int(Double(available) / bytesPerMinute)
        let size = ByteCountFormatter.string(fromByteCount: available, countStyle: .file)
        log.info("low disk space: \(available / 1_000_000) MB")
        let message = String(localized: "磁碟只剩 \(size)，大約只能錄 \(minutes) 分鐘。空間用完時會自動停止錄音，已經錄到的部分會保留。")
        failureMessage = failureMessage.map { $0 + "\n\n" + message } ?? message
    }

    // MARK: 換裝置、看門狗（design §20.2、R18.2、D25；節奏 §50.1）

    /// 60 秒內已經重新連接 n 次，下一次等多久：前兩次 0.3 秒，之後 2、4、8、16 秒，最多 30 秒（design §50.1、R74.2）
    nonisolated static func restartDelay(_ n: Int) -> Double {
        n < 3 ? 0.3 : min(30, pow(2, Double(n - 2)))
    }

    /// 這個聲道 60 秒內重新連接了幾次（順便丟掉更早的）
    private func recentRestarts(_ channel: Int, now: Date = Date()) -> Int {
        restarts[channel] = restarts[channel]?.filter { now.timeIntervalSince($0) < 60 }
        return restarts[channel]?.count ?? 0
    }

    /// 裝置切換時通知會連續來好幾次，等一下沒有新的通知再重新開始；一直重新連接時等久一點
    private func scheduleRestart(_ channel: Int) {
        guard isRecording else { return }
        pendingRestarts[channel]?.cancel()
        let item = DispatchWorkItem { [weak self] in
            MainActor.assumeIsolated {
                self?.pendingRestarts[channel] = nil
                self?.restartSource(channel)
            }
        }
        pendingRestarts[channel] = item
        DispatchQueue.main.asyncAfter(deadline: .now() + Self.restartDelay(recentRestarts(channel)), execute: item)
    }

    /// 在背景佇列重新開始（design §50.2）：藍牙裝置開始收音要好幾秒，不能卡住畫面。
    /// counted：算進重新連接的次數（使用者換麥克風不算）
    private func restartSource(_ channel: Int, counted: Bool = true) {
        guard isRecording, let audioSource = sources[channel] else { return }
        if counted { restarts[channel, default: []].append(Date()) }
        guard !restarting.contains(channel) else {
            restartAgain.insert(channel)
            return
        }
        restarting.insert(channel)
        let box = SourceBox(source: audioSource)
        deviceQueue.async { [weak self] in
            let failure: Error?
            do { try box.source.restart(); failure = nil } catch { failure = error }
            DispatchQueue.main.async {
                MainActor.assumeIsolated { self?.finishRestart(channel, box.source, failure) }
            }
        }
    }

    private func finishRestart(_ channel: Int, _ audioSource: AudioSource, _ failure: Error?) {
        restarting.remove(channel)
        // 錄音已經停了（音源在 stop() 停掉了）：結果丟掉
        guard isRecording, sources[channel] === audioSource else {
            restartAgain.remove(channel)
            return
        }
        restartedAt[channel] = Date()
        if let failure {
            // 錄音不停：另一個音源照常錄，雙聲道時這段會補靜音；看門狗再試
            reconnectErrors[channel] = failure.localizedDescription
            log.error("audio source \(channel) restart failed: \(failure.localizedDescription, privacy: .public)")
        } else {
            reconnectErrors[channel] = nil
            log.info("audio source \(channel) restarted")
        }
        if channel == 0 { updateMicDevice() }
        updateDeviceWarning()
        if restartAgain.remove(channel) != nil { restartSource(channel, counted: false) }
    }

    /// 音源超過 3 秒沒送資料：提示並重新連接；重新連接完 5 秒內、正在重新連接時不再重開（R74.1），
    /// 重試的間隔 max(5, 重新連接的節奏)；收到資料後提示消失
    private func watchdog(_ writer: RecordingWriter) {
        #if DEBUG
        if simulationEnded { return }
        #endif
        let now = Date()
        for channel in sources.keys.sorted() {
            if writer.secondsSinceSamples(channel) > 3 {
                if reconnecting[channel] == nil {
                    log.info("audio source \(channel) stalled")
                    reconnecting[channel] = .distantPast
                    updateDeviceWarning()
                }
                guard !restarting.contains(channel), pendingRestarts[channel] == nil else { continue }
                if let done = restartedAt[channel], now.timeIntervalSince(done) < 5 { continue }
                let interval = max(5, Self.restartDelay(recentRestarts(channel, now: now)))
                if let last = reconnecting[channel], now.timeIntervalSince(last) < interval { continue }
                reconnecting[channel] = now
                restartSource(channel)
            } else if reconnecting[channel] != nil {
                reconnecting[channel] = nil
                reconnectErrors[channel] = nil
                log.info("audio source \(channel) recovered")
                updateDeviceWarning()
            }
        }
        restartIfMicSendsZeros(writer, now: now)
    }

    /// 麥克風超過幾秒完全是 0 就重新連接
    nonisolated static let zeroRestartSeconds: Double = 10

    /// 麥克風還在送資料、但送的完全是 0（這場稍早有過聲音）：重新連接一次。真的麥克風一定有底噪，
    /// 完全是 0 是裝置那頭斷了（藍牙耳機換協定、別的 app 搶走、裝置睡著）但 engine 沒停、看門狗看不到。
    /// 收音提醒（R24.3）照舊出現；還是 0 就至少隔 30 秒再試，一開始就是 0 的（硬體靜音）不重試
    private func restartIfMicSendsZeros(_ writer: RecordingWriter, now: Date) {
        // 自己暫停麥克風時寫的 0 不算（design §90；寫檔那邊也不累計無聲的秒數）
        guard hasMic, !isPaused, !micPaused, sources[0] != nil, writer.hasHeard(0),
              writer.silence(0) > Self.zeroRestartSeconds else {
            zeroRestartAt = nil
            return
        }
        guard !restarting.contains(0), pendingRestarts[0] == nil, reconnecting[0] == nil else { return }
        if let last = zeroRestartAt,
           now.timeIntervalSince(last) < max(30, Self.restartDelay(recentRestarts(0, now: now))) { return }
        zeroRestartAt = now
        // Mac 上的通話佔著麥克風（design §45.5）：重新連接也一樣是 0，提示會說是通話；隔 30 秒再看
        if microphoneUser?()?.isCall == true { return }
        log.info("microphone sent only zeros for \(Int(writer.silence(0)), privacy: .public) s, reconnecting")
        restartSource(0)
    }

    /// 提示列（design §50.1）：重新連接失敗的原因 ＞ 一直在重新連接（60 秒內 3 次以上）＞ 正在重新連接…
    private func updateDeviceWarning() {
        let isMic = { (channel: Int) in self.source != "system" && channel == 0 }
        let stalled = reconnecting.keys.sorted().first
        let flapping = sources.keys.sorted().first { recentRestarts($0) >= 3 }
        var warning: String?
        if let channel = stalled, let reason = reconnectErrors[channel] {
            warning = isMic(channel) ? String(localized: "麥克風沒有送出聲音，重新連接失敗：\(reason)。會繼續重試，錄音沒有停")
                : String(localized: "電腦聲音的擷取中斷了，重新連接失敗：\(reason)。會繼續重試，錄音沒有停")
        } else if let channel = flapping {
            warning = isMic(channel) ? String(localized: "麥克風一直在重新連接，錄音可能斷斷續續。藍牙耳機的麥克風常這樣，可以點上面的麥克風名稱換成內建麥克風。")
                : String(localized: "電腦聲音的擷取一直在重新連接，錄音可能斷斷續續。")
        } else if let channel = stalled {
            warning = isMic(channel) ? String(localized: "麥克風沒有送出聲音，正在重新連接…") : String(localized: "電腦聲音的擷取中斷了，正在重新連接…")
        }
        if warning != deviceWarning { deviceWarning = warning }
    }

    private func abort(_ meetingId: Int64, permission: Bool = false, message: String? = nil) {
        if permission { permissionDenied = true }
        if let message { failureMessage = message }
        onFinished?(Result(meetingId: meetingId, file: nil, duration: 0, error: nil))
    }

    private func cleanup() {
        meterTimer?.invalidate()
        meterTimer = nil
        pendingRestarts.values.forEach { $0.cancel() }
        pendingRestarts = [:]
        restarts = [:]
        restartedAt = [:]
        restarting = []
        restartAgain = []
        zeroRestartAt = nil
        reconnecting = [:]
        reconnectErrors = [:]
        deviceWarning = nil
        if let activity { ProcessInfo.processInfo.endActivity(activity) }
        activity = nil
        writer = nil
        live = nil
        tap.setLive(nil)
        tap.setDetector(nil)
        languageSwitch = nil
        levelHint = nil
        micHint = nil
        micDevice = nil
        idlePrompt = false
        stopAt = nil
        stopCountdown = nil
        liveActive = false
        meetingId = nil
        startedAt = nil
        isRecording = false
        isPaused = false
        micLevel = 0
        systemLevel = 0
        volatileText = ""
        liveStatus = ""
    }
}

/// 交給背景佇列重新開始的音源（design §50.2）：同一個音源的重新開始、停止都在 Recorder 的 deviceQueue 上，不會同時
private struct SourceBox: @unchecked Sendable {
    let source: AudioSource
}

/// 一個即時辨識的時間偏移（design §18.8）
@MainActor
private final class LiveOffset {
    var seconds: Double = 0
}
