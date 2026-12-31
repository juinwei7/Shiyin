import SwiftUI

/// 設定 → 轉錄（R4、R12、R181）：正式轉錄和即時逐字稿；語言；說話者
struct TranscriptionSettings: View {
    @Environment(AppModel.self) private var model
    /// 存的值；沒選過是 nil，照「中文的字」（簡體預設 Qwen3-ASR，design §138.1、D265）
    @AppStorage(AppSettings.transcriptionEngineKey) private var storedEngine: String?
    @AppStorage(AppSettings.liveTranscriptionKey) private var live = true
    @AppStorage(AppSettings.defaultMeetingLanguageKey) private var meetingLanguage: MeetingLanguage = .systemDefault
    @AppStorage(AppSettings.chineseScriptKey) private var chineseScript = AppSettings.defaultChineseScript

    private var simplified: Bool { chineseScript == "simplified" }  // l10n-skip
    /// 選單顯示的引擎：存著 server、公司卻不提供轉錄時（R50.9，只有啟動參數這種情況）顯示實際會用的 Breeze
    private var engine: String {
        let engine = storedEngine ?? AppSettings.transcriptionEngine(stored: nil, chineseScript: chineseScript)
        return engine == "server" && !EnterpriseServer.shared.transcribes ? "breeze" : engine
    }

    /// 選到的引擎一句話。Breeze、Qwen3-ASR 只有中文、英文會議用，其他語言用哪個模型寫在「模型與空間」（design §41.3）
    private var engineDescription: String {
        switch engine {
        case "server":
            EnterpriseServer.named(String(localized: "錄音會送到 \(EnterpriseServer.shared.host)（公司的伺服器）轉錄，轉完就刪。"),
                                   cloud: String(localized: "錄音會送到拾音雲端轉錄，轉完就刪，扣方案的雲端轉錄分鐘。"))
        case "system":
            String(localized: "不用下載模型，速度快很多；不參考詞彙表，專有名詞和人名比較容易錯。")
        case "qwen":
            // 簡體的逐字稿本來就不轉繁體（design §32.5）
            simplified ? String(localized: "中文、英文會議用，大陸口音、多人會議比較不會漏字。在這台 Mac 上跑，不連網，約 2.5 GB。")
                : String(localized: "中文、英文會議用，多人會議比較不會漏字。在這台 Mac 上跑，不連網，約 2.5 GB。")
        default:
            String(localized: "中文、英文會議用，中英夾雜、專有名詞比較準。在這台 Mac 上跑，不連網，約 1.7 GB。")
        }
    }

    var body: some View {
        Form {
            Section { engineRows }
            Section("語言") { languageRows }
            Section(MeetingLanguage.ui(zh: "說話者", en: "Speakers")) { SpeakerSettings() }
        }
        .formStyle(.grouped)
    }

    @ViewBuilder
    private var engineRows: some View {
        // 正式轉錄引擎（R4.1、design §6.2.1、D11；Qwen3-ASR 見 §32.6）
        Picker(selection: Binding(get: { engine }, set: { storedEngine = $0 })) {
            // 企業伺服器（R50.1）：登入過、公司沒有關掉伺服器轉錄（R50.9）才有
            if EnterpriseServer.shared.transcribes {
                Text(EnterpriseServer.shared.displayName).tag("server")
            }
            // 「建議」跟著預設（「中文的字」是簡體的建議 Qwen3-ASR，design §138.1）
            Text(simplified ? String(localized: "Breeze ASR 25（聯發科）") : String(localized: "Breeze ASR 25（聯發科，建議）")).tag("breeze")
            Text(simplified ? String(localized: "Qwen3-ASR 1.7B（阿里巴巴，建議）") : String(localized: "Qwen3-ASR 1.7B（阿里巴巴）")).tag("qwen")
            Text("macOS 內建").tag("system")
        } label: {
            Text("正式轉錄")
            Text(verbatim: engineDescription)
        }
        .onChange(of: engine) { _, _ in
            model.runner.wake()
            model.refreshEnvironment()
        }
        Toggle("錄音中顯示即時逐字稿", isOn: $live)
    }

    @ViewBuilder
    private var languageRows: some View {
        // 會議語言（R12.4、design §16.3）；開始錄音後聽到別的語言會自動換（R16、design §18.8）
        Picker(selection: $meetingLanguage) {
            ForEach(MeetingLanguage.allCases) { Text($0.name).tag($0) }
        } label: {
            Text("預設會議語言")
            Text("新的錄音和匯入先用這個語言，聽到別的語言會自動換。")
        }
        // 模型沒下載好（下載失敗、暫停）就不會自動換，要讓人知道
        if !model.models.isInstalled(.languageDetection) {
            let busy = model.models.state(.languageDetection).isBusy
            HStack {
                Text(busy ? "正在下載語言偵測模型…" : "語言偵測模型還沒下載，下載好之前不會自動換語言")
                    .font(.callout).foregroundStyle(Color.signal)
                Spacer()
                if !busy { Button("下載") { model.models.start(.languageDetection) }.controlSize(.small) }
            }
        }
        // 中文的字（R71、design §47.3）
        Picker(selection: $chineseScript) {
            Text("繁體（台灣）").tag("traditional")
            Text("簡體").tag("simplified")
        } label: {
            Text("中文的字")
            Text("只影響中文會議的逐字稿、會議紀錄和匯出，已經做好的會議不會變。")
        }
    }
}
