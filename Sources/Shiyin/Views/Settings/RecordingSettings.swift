import SwiftUI
import UniformTypeIdentifiers

// MARK: 錄音與轉錄（R1、R4、R10.3；R44.5 分成四組）

struct RecordingSettings: View {
    /// 錄音一頁（錄音來源、提醒與快捷鍵）、轉錄一頁（轉錄、語言），同一份狀態（R108）
    enum Part { case recording, transcription }
    let part: Part
    @Environment(AppModel.self) private var model
    /// 存的值；沒選過是 nil，照「中文的字」（簡體預設 Qwen3-ASR，design §138.1、D265）
    @AppStorage(AppSettings.transcriptionEngineKey) private var storedEngine: String?
    private var engine: String { storedEngine ?? AppSettings.transcriptionEngine(stored: nil, chineseScript: chineseScript) }
    private var simplified: Bool { chineseScript == "simplified" }  // l10n-skip

    /// 正式轉錄引擎的說明；Breeze、Qwen3-ASR 後面接不跟著這個設定的語言
    private var engineDescription: String {
        switch engine {
        case "server":
            return EnterpriseServer.named(String(localized: "錄音會送到 \(EnterpriseServer.shared.host)（公司的伺服器）轉錄，轉完就刪；說話者辨識和聲紋在這台 Mac 上做，聲紋不會送出。會參考詞彙表。連不上時會等，也可以改在這台 Mac 轉錄。"),
                                          cloud: String(localized: "錄音會送到拾音雲端轉錄，轉完就刪，扣方案的雲端轉錄分鐘；說話者辨識和聲紋在這台 Mac 上做，聲紋不會送出。會參考詞彙表。忙碌時會等，也可以改在這台 Mac 轉錄。"))
        case "system":
            return String(localized: "不用下載模型，速度快很多；但不參考詞彙表，英文專有名詞、人名比較容易錯。")
        case "qwen":
            // 簡體的逐字稿本來就不轉繁體（design §32.5）
            return (simplified
                ? String(localized: "會參考詞彙表，大陸口音、多人會議的漏字和同音字比 Breeze 少，速度快三成；阿里巴巴開源的模型，全程在這台 Mac 上跑、不連網；需要下載約 2.5 GB 的模型。")
                : String(localized: "會參考詞彙表，多人會議的漏字和同音字比 Breeze 少、速度快三成；阿里巴巴開源的模型，全程在這台 Mac 上跑、不連網，輸出會轉成台灣繁體；需要下載約 2.5 GB 的模型。"))
                + Self.otherEngines
        default:
            return String(localized: "會參考詞彙表，中英夾雜、專有名詞比較準；聯發科開源的台灣模型，需要下載約 1.7 GB。") + Self.otherEngines
        }
    }

    /// 不跟著這個設定的語言（design §41.3）：「日文和韓文會議改用 Whisper large-v3-turbo（574 MB）。廣東話會議一律用 Qwen3-ASR。」
    static var otherEngines: String {
        let space = MeetingLanguage.ui(zh: "", en: " ")
        var text = space + String(localized: "\(MeetingLanguage.uiNames(model: "turbo"))會議改用 Whisper large-v3-turbo（574 MB）。")
        let qwen = MeetingLanguage.uiNames(model: "qwen")
        if !qwen.isEmpty { text += space + String(localized: "\(qwen)會議一律用 Qwen3-ASR。") }
        return text
    }
    @AppStorage(AppSettings.defaultMeetingLanguageKey) private var meetingLanguage: MeetingLanguage = .systemDefault
    @AppStorage(AppSettings.recordSourceKey) private var source = "mic"
    @AppStorage(AppSettings.inputDeviceKey) private var device = ""
    @AppStorage(AppSettings.liveTranscriptionKey) private var live = true
    @AppStorage(AppSettings.liveTranslationKey) private var translating = false
    @AppStorage(AppSettings.translationDisplayKey) private var translationDisplay: TranslationDisplay = .translationFirst
    @AppStorage(AppSettings.autoDetectLanguageKey) private var autoDetect = true
    @AppStorage(AppSettings.chineseScriptKey) private var chineseScript = AppSettings.defaultChineseScript
    @AppStorage(AppSettings.diarizeKey) private var diarize = true
    @AppStorage(AppSettings.echoCancellationKey) private var echoCancellation = true
    @AppStorage(AppSettings.diarizationModelKey) private var diarizationModel = Diarizer.Model.standard.rawValue
    @AppStorage(AppSettings.globalHotKeyKey) private var hotKey = true
    @AppStorage(AppSettings.meetingDetectionKey) private var meetingDetection = true
    @AppStorage(AppSettings.autoStopOnMeetingEndKey) private var autoStopOnMeetingEnd = true
    @AppStorage(AppSettings.recordingIslandKey) private var recordingIsland = true
    @AppStorage(AppSettings.liveActivityKey) private var liveActivity = true
    @AppStorage(AppSettings.idleStopKey) private var idleStop = true
    @AppStorage(AppSettings.bookmarkHotKeyKey) private var bookmarkHotKey = true
    @AppStorage(AppSettings.screenshotHotKeyKey) private var screenshotHotKey = true
    @AppStorage(AppSettings.subtitleHotKeyKey) private var subtitleHotKey = true
    @AppStorage(AppSettings.micHotKeyKey) private var micHotKey = true
    @AppStorage(AppSettings.micPausedAtStartKey) private var micPausedAtStart = false
    @State private var mutedApps: [String] = []
    @State private var hotKeyFailed = false

    var body: some View {
        Form {
            if part == .recording { recordingSections } else { transcriptionSections }
        }
        .formStyle(.grouped)
        .onAppear {
            hotKeyFailed = hotKey && !GlobalHotKey.shared.isRegistered
            mutedApps = MeetingDetector.muted
        }
    }

    @ViewBuilder
    private var recordingSections: some View {
        Section("錄音來源") {
            Picker("錄音來源", selection: $source) {
                Text("只錄麥克風").tag("mic")
                Text("麥克風＋電腦聲音（線上會議）").tag("both")
                Text("只錄電腦聲音").tag("system")
            }
            Picker("麥克風", selection: $device) {
                MicrophoneOptions(saved: device)
            }
            .disabled(source == "system")
            // 一開始先暫停麥克風（R116.8、design §90.3）：預設的來源不是「麥克風＋電腦聲音」也可以開（錄音按鈕旁可以換這一場的來源）
            Toggle("錄「麥克風＋電腦聲音」時，一開始先暫停麥克風", isOn: $micPausedAtStart)
            Text("大部分時間是別人說話時用：開始錄音後只錄電腦聲音，要說話時按麥克風圖示或 \(GlobalHotKey.micDisplay) 繼續錄麥克風。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            // R58.6：其他換麥克風的地方、藍牙耳機會把系統預設換掉
            Text("錄音按鈕旁的箭頭、錄音畫面也可以換麥克風。藍牙耳機連著時，系統預設可能會自動變成耳機的麥克風，現場會議請選這台 Mac 的麥克風。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Text("錄線上會議時選「麥克風＋電腦聲音」：你的聲音和對方的聲音會分別錄在左右聲道。第一次錄電腦聲音時，macOS 會詢問「錄製系統音訊」的權限。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            HStack {
                Button("麥克風權限設定") { Recorder.openPrivacySettings() }
                Button("系統錄音權限設定") { Recorder.openPrivacySettings("Privacy_AudioCapture") }
            }
        }
        Section("提醒與快捷鍵") {
            // 偵測線上會議（design §21.7、R19.4）
            Toggle("偵測到線上會議時提醒錄音", isOn: $meetingDetection)
            // 會議結束時倒數自動停止（design §69、R95）
            Toggle("會議結束時自動停止錄音", isOn: $autoStopOnMeetingEnd)
                .disabled(!meetingDetection)
            // 錄音島（design §57、R81.8）
            Toggle("在螢幕上方顯示錄音島", isOn: $recordingIsland)
            Text("錄音中在螢幕上方正中間（有瀏海的 Mac 接在瀏海兩側）顯示錄音的時間和提醒，全螢幕開會、分享畫面時也看得到，分享畫面拍不到它。偵測到線上會議時的「要開始錄音嗎？」也在這裡。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            // 系統的即時動態（design §57.5、R81.13.6）：這一版有、系統是 27.3 以上才出現
            if LiveActivitySupport.isAvailable {
                Toggle("用系統的即時動態顯示錄音", isOn: $liveActivity)
                Text("錄音中的時間和暫停、標記重點、停止的按鈕改在系統的動態島（沒有動態島的 Mac 在選單列），錄音島只在提醒、偵測會議時出現。分享整個螢幕時對方看得到系統的島（時間、點開時的提醒和按鈕，沒有會議內容）。")
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            Text("Zoom、Teams、Webex、Google Meet（瀏覽器）等開始用麥克風、拾音沒在錄音時提醒你，不會自動開始錄音。會議 app 停止用麥克風時倒數 60 秒，沒按「繼續錄」就停止並轉錄；關掉「自動停止」時只問要不要停止。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            ForEach(mutedApps, id: \.self) { bundle in
                HStack {
                    Text("不提醒：\(MeetingDetector.displayName(bundle))").font(.callout)
                    Spacer()
                    Button("恢復提醒") {
                        MeetingDetector.unmute(bundle)
                        mutedApps = MeetingDetector.muted
                    }
                    .buttonStyle(.link)
                }
            }
            // 忘了停止錄音（design §35、R48.5）
            Toggle("很久沒人說話時提醒，30 分鐘後自動停止", isOn: $idleStop)
            Text("錄音中 15 分鐘沒人說話時提醒你；再 15 分鐘還是沒人說話就自動停止，只轉錄到最後有人說話的地方，錄音檔完整保留。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Toggle("全域快捷鍵 \(GlobalHotKey.display)：在其他 app 裡也能開始或停止錄音", isOn: $hotKey)
                .onChange(of: hotKey) { _, enabled in
                    GlobalHotKey.shared.setEnabled(enabled)
                    hotKeyFailed = enabled && !GlobalHotKey.shared.isRegistered
                }
            if hotKeyFailed {
                Text("沒辦法註冊 \(GlobalHotKey.display)，可能已經被其他 app 使用。")
                    .font(.caption).foregroundStyle(.red)
            }
            Toggle("錄音中按 \(GlobalHotKey.bookmarkDisplay) 標記重點（在其他 app 裡也能用）", isOn: $bookmarkHotKey)
                .onChange(of: bookmarkHotKey) { _, enabled in
                    GlobalHotKey.shared.setBookmarkEnabled(enabled && model.recorder.isRecording)
                }
            // 會議中的畫面（R109.1、design §83.2）
            Toggle("錄音中按 \(GlobalHotKey.screenshotDisplay) 截圖（在其他 app 裡也能用）", isOn: $screenshotHotKey)
                .onChange(of: screenshotHotKey) { _, enabled in
                    GlobalHotKey.shared.setScreenshotEnabled(enabled && model.recorder.isRecording)
                }
            // 暫停麥克風（R116.6、design §90.1）
            Toggle("錄音中按 \(GlobalHotKey.micDisplay) 暫停或繼續錄麥克風（在其他 app 裡也能用）", isOn: $micHotKey)
                .onChange(of: micHotKey) { _, enabled in
                    GlobalHotKey.shared.setMicEnabled(enabled && model.recorder.isRecording)
                }
            // 字幕視窗（R132.7、design §106.5）
            Toggle("錄音中按 \(GlobalHotKey.subtitleDisplay) 打開或收起字幕視窗（在其他 app 裡也能用）", isOn: $subtitleHotKey)
                .onChange(of: subtitleHotKey) { _, enabled in
                    GlobalHotKey.shared.setSubtitleEnabled(enabled && model.recorder.isRecording)
                }
            if screenshotHotKey && model.recorder.isRecording && !GlobalHotKey.shared.isScreenshotRegistered {
                Text("這組按鍵被別的 app 佔用了，可以用錄音島或錄音畫面上的「截圖」。")
                    .font(.caption).foregroundStyle(.red)
            }
        }
    }

    @ViewBuilder
    private var transcriptionSections: some View {
        Section(MeetingLanguage.ui(zh: "轉錄", en: "Transcription")) {
            // 正式轉錄引擎（R4.1、design §6.2.1、D11；Qwen3-ASR 見 §32.6）
            // 存著 server、公司卻不提供轉錄時（R50.9，只有啟動參數這種情況）：顯示實際會用的 Breeze
            Picker("正式轉錄", selection: Binding(get: { engine == "server" && !EnterpriseServer.shared.transcribes ? "breeze" : engine },
                                               set: { storedEngine = $0 })) {
                // 企業伺服器（R50.1）：登入過、公司沒有關掉伺服器轉錄（R50.9）才有
                if EnterpriseServer.shared.transcribes {
                    Text(EnterpriseServer.shared.displayName).tag("server")
                }
                // 「建議」跟著預設（「中文的字」是簡體的建議 Qwen3-ASR，design §138.1）
                Text(simplified ? String(localized: "Breeze ASR 25（聯發科）") : String(localized: "Breeze ASR 25（聯發科，建議）")).tag("breeze")
                Text(simplified ? String(localized: "Qwen3-ASR 1.7B（阿里巴巴，建議）") : String(localized: "Qwen3-ASR 1.7B（阿里巴巴）")).tag("qwen")
                Text("macOS 內建").tag("system")
            }
            .onChange(of: engine) { _, _ in
                model.runner.wake()
                model.refreshEnvironment()
            }
            Text(verbatim: engineDescription)
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Toggle("轉錄時辨識說話者", isOn: $diarize)
            // 說話者辨識的模型（design §61.2、R87）
            Picker("說話者辨識的模型", selection: $diarizationModel) {
                Text("標準").tag(Diarizer.Model.standard.rawValue)
                Text("Nemotron-3（實驗性，英文會議比較準）").tag(Diarizer.Model.nemotron.rawValue)
            }
            .disabled(!diarize)
            .onChange(of: diarizationModel) { _, value in
                if value == Diarizer.Model.nemotron.rawValue { model.models.prepareNemotron() }
            }
            if diarizationModel == Diarizer.Model.nemotron.rawValue {
                Text("NVIDIA 的模型，最多分 8 人。英文會議的測試（AMI）中，沒被插話的句子標對 77% → 90%；中文會議會分出比較多人，還在觀察。超過 8 人的會議、模型還沒下載好時用標準的。")
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            // 喇叭的回音（design §97、R123）
            Toggle("轉錄前消除喇叭的回音", isOn: $echoCancellation)
            Text("錄「麥克風＋電腦聲音」時，用喇叭開會的話麥克風也會收到對方的聲音。轉錄前先拿電腦聲音把這些回音扣掉，對方說的話比較不會聽錯；戴耳機、沒有回音時不會改動。錄音檔保留原本的聲音。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Toggle("錄音中顯示即時逐字稿", isOn: $live)
        }
        Section("語言") {
            // 會議語言（R12.4、design §16.3）
            Picker("預設會議語言", selection: $meetingLanguage) {
                ForEach(MeetingLanguage.allCases) { Text($0.name).tag($0) }
            }
            Text("新的錄音和匯入預設用這個語言轉錄、整理會議紀錄；錄音選單、匯入時和會議頁都可以改。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            // 中文的字（R71、design §47.3）
            Picker("中文的字", selection: $chineseScript) {
                Text("繁體（台灣）").tag("traditional")
                Text("簡體").tag("simplified")
            }
            Text("只影響中文會議的逐字稿、會議紀錄和匯出，介面文字不變。已經做好的會議不會變，重新轉錄或重新整理後才會換。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Toggle("自動偵測會議語言", isOn: $autoDetect)
                .onChange(of: autoDetect) { _, on in if on { model.models.autoStart(.languageDetection) } }
            if autoDetect && !model.models.isInstalled(.languageDetection) {
                // 模型沒下載好（下載失敗、暫停）就不會偵測，要讓人知道
                HStack {
                    Text(model.models.state(.languageDetection).isBusy ? "正在下載語言偵測模型…" : "語言偵測模型還沒下載，下載好之前錄音不會自動偵測")
                        .font(.caption).foregroundStyle(Color.signal)
                    Spacer()
                    if !model.models.state(.languageDetection).isBusy {
                        Button("下載") { model.models.start(.languageDetection) }.controlSize(.small)
                    }
                }
            }
            Text("開始錄音後聽約 10 秒，判斷是哪一種語言（\(MeetingLanguage.uiNames(MeetingLanguage.detectable))）；跟會議語言不同而且有把握時會自動切換，錄音畫面可以改回來。需要 60 MB 的語言偵測模型。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
        // 翻譯（R132、design §106.2）：同錄音畫面、會議頁的「翻譯」選單
        Section(MeetingLanguage.ui(zh: "翻譯", en: "Translation")) {
            Toggle("外語會議翻譯成\(LiveTranslator.targetName)", isOn: Binding(get: { translating }, set: { model.setTranslation($0) }))
            Picker("顯示方式", selection: $translationDisplay) {
                ForEach(TranslationDisplay.allCases) { Text($0.label).tag($0) }
            }
            Text("會議語言跟介面語言不同時，錄音中的即時逐字稿、字幕視窗和會議頁的逐字稿都翻成\(LiveTranslator.targetName)。用這台 Mac 內建的翻譯，不會送出去；粵語沒有系統翻譯。")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
    }
}
