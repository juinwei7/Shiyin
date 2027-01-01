import AVFoundation
import SwiftUI
import UserNotifications

/// 首次使用引導（design §33.4、R44.6）：歡迎使用拾音（含權限）→ 整理工具 → 準備好了，模型在背景下載。每一步都可以略過。
struct OnboardingView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.openWindow) private var openWindow
    @Environment(\.webAuthenticationSession) private var webAuthenticationSession
    @AppStorage("hasCompletedOnboarding") private var hasCompletedOnboarding = false
    @AppStorage("hasSeenGuide") private var hasSeenGuide = false
    @AppStorage(AppSettings.providerKey) private var storedProvider = ""
    @State private var step: Int
    /// 視窗關過了：下次打開從頭開始
    @State private var closed = false
    @State private var micStatus = AVCaptureDevice.authorizationStatus(for: .audio)
    @State private var notificationsAllowed: Bool?
    @State private var speechInstalled: Bool?
    @State private var speechInstalling = false
    @State private var apiKey = ""
    @State private var keyError: String?
    /// 整理工具那一步的第一段「你平常用哪個 AI？」（R44.6、design §33.4）：claude、chatgpt、gemini、other、none；不存，只用來列第二段的選項
    @State private var usual: String?
    /// 第二段選的整理工具（R45.2、design §34.3）：選了不等於設定好，準備好（登入了、存了 key）才寫進設定
    @State private var pending: LLMProvider?
    @State private var setup: ProviderSetup = .idle
    /// Claude Code 安裝說明的「重新檢查」：重新找 claude
    @State private var toolRecheck = 0

    private enum ProviderSetup: Equatable {
        case idle, checkingLogin, notLoggedIn, needsKey, needsCompat, testing
        case tested(ok: Bool, message: String)
    }

    /// startStep：DEBUG 的 preview 指令直接打開某一步（design §19.5）
    init(startStep: Int = 0) { _step = State(initialValue: startStep) }

    /// 三步（R44.6、design §33.4、D111）：權限（開頭是原本歡迎頁的三句話）、整理工具（先問平常用哪個 AI）、開始（模型在背景下載）；
    /// 整理工具前一步「帳號」（R136.3、R136.8、design §109.3）：拾音雲端還沒開放時也有，雲端那一格停用
    private enum Page { case welcome, account, providers, done }
    private let pages: [Page] = [.welcome, .account, .providers, .done]
    private var titles: [String] {
        pages.map {
            switch $0 {
            case .welcome: String(localized: "歡迎使用拾音")
            case .account: String(localized: "帳號")
            case .providers: String(localized: "整理工具")
            case .done: String(localized: "準備好了")
            }
        }
    }
    @State private var signIn = AccountSignIn()

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 6) {
                ForEach(titles.indices, id: \.self) { i in
                    Capsule().fill(i <= step ? Color.celadon : Color.secondary.opacity(0.25)).frame(height: 4)
                }
            }
            .padding(.bottom, 24)
            Text(titles[step]).font(.songti(28))
                .padding(.bottom, 12)
            Group {
                switch pages[min(step, pages.count - 1)] {
                case .welcome: permissions
                case .account: account
                case .providers: providers
                case .done: done
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            HStack {
                if step > 0 && step < titles.count - 1 { Button("上一步") { step -= 1 } }
                Spacer()
                if step < titles.count - 1 {
                    Button("略過") { step += 1 }.buttonStyle(.borderless)
                    Button("下一步") { step += 1 }.keyboardShortcut(.defaultAction).primaryActionStyle()
                } else {
                    Button("開始使用") { finish() }.keyboardShortcut(.defaultAction).primaryActionStyle()
                }
            }
        }
        .padding(32)
        // 最擠的是「Claude」：桌面版的安裝說明、拾音雲端、API 的 key 和提示一起出現（R177.2），少於 600 會貼到下面的按鈕
        .frame(width: 600, height: 600)
        .tint(.celadon)
        .onAppear {
            // 視窗關了狀態還留著：「重新顯示首次使用引導」要從頭開始，不是停在最後一頁（那一頁沒有「上一步」）。
            // 打開時才清，不在關掉時清：關掉後還在查的登入狀態、還在跑的測試照樣要寫進設定（R45.2）
            if closed {
                closed = false
                step = 0
                usual = nil
                pending = nil
                setup = .idle
            }
            // 模型從引導打開就在背景下載，不佔一步（R44.6）；正式轉錄選了 macOS 內建就不用
            // 轉錄用企業伺服器時不用下載（R50.7）
            if !AppSettings.useSystemTranscriber && !AppSettings.usesEnterpriseTranscription {
                model.models.autoStartTranscription(for: AppSettings.defaultMeetingLanguage)
            }
            model.models.autoStart(.languageDetection)
            if model.models.diarizerState == .missing { model.models.prepareDiarizer() }
        }
        .onDisappear { closed = true }
        .task {
            speechInstalled = await LiveTranscriber.isLocaleInstalled(AppSettings.defaultMeetingLanguage)
            // 已經允許或拒絕過通知的話直接顯示，不要再顯示「允許」
            switch await UNUserNotificationCenter.current().notificationSettings().authorizationStatus {
            case .authorized, .provisional, .ephemeral: notificationsAllowed = true
            case .denied: notificationsAllowed = false
            default: break
            }
        }
    }

    /// 帳號（R136.3）：拾音雲端、公司的伺服器、只用這台電腦三個一樣大
    private var account: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("要不要登入？之後可以在「設定 → 帳號」改。").foregroundStyle(.secondary)
            AccountChooser(mode: .onboarding, signIn: signIn) { step += 1 }
        }
    }

    private var permissions: some View {
        VStack(alignment: .leading, spacing: 18) {
            // 原歡迎頁的重點，三行（R44.6）
            VStack(alignment: .leading, spacing: 6) {
                Label("錄下來：現場會議或線上會議，錄音時就有即時逐字稿。", systemImage: "waveform")
                Label("轉成逐字稿：在這台 Mac 上轉錄、分辨說話者，不會上傳。", systemImage: "lock")
                Label("整理成紀錄：用你選的 AI 整理成摘要、決議和待辦，只送逐字稿文字。", systemImage: "text.bubble")
            }
            .padding(.bottom, 4)
            permissionRow(icon: "mic", title: String(localized: "麥克風"), detail: String(localized: "錄現場會議或你自己的聲音。"),
                          status: micStatus == .authorized ? String(localized: "已允許") : micStatus == .denied ? String(localized: "被拒絕") : nil) {
                if micStatus == .notDetermined {
                    AVCaptureDevice.requestAccess(for: .audio) { _ in
                        Task { @MainActor in micStatus = AVCaptureDevice.authorizationStatus(for: .audio) }
                    }
                } else {
                    Recorder.openPrivacySettings()
                }
            }
            permissionRow(icon: "bell", title: String(localized: "通知"), detail: String(localized: "轉錄完成、會議紀錄整理好時通知你。"),
                          status: notificationsAllowed.map { $0 ? String(localized: "已允許") : String(localized: "被拒絕") }) {
                if notificationsAllowed == false {
                    // 被拒絕之後再要權限不會有反應，要到系統設定打開
                    if let url = URL(string: "x-apple.systempreferences:com.apple.Notifications-Settings.extension") { NSWorkspace.shared.open(url) }
                    return
                }
                Task {
                    let granted = (try? await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound])) ?? false
                    notificationsAllowed = granted
                }
            }
            // 「錄製系統音訊」不放按鈕（畫面檢視 O-2）：macOS 的清單要等拾音第一次錄電腦聲音之後才會出現拾音
            HStack(alignment: .top, spacing: 14) {
                Image(systemName: "speaker.wave.2").font(.title2).foregroundStyle(.secondary).frame(width: 30)
                VStack(alignment: .leading, spacing: 4) {
                    Text("錄製系統音訊").font(.headline)
                    Text("錄線上會議對方的聲音用。第一次選「麥克風＋電腦聲音」錄音時 macOS 會詢問，按允許就好。")
                        .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
            }
        }
    }

    private func permissionRow(icon: String, title: String, detail: String, status: String?,
                               buttonTitle: String = String(localized: "允許"), action: @escaping () -> Void) -> some View {
        HStack(alignment: .top, spacing: 14) {
            Image(systemName: icon).font(.title2).foregroundStyle(.secondary).frame(width: 30)
            VStack(alignment: .leading, spacing: 4) {
                Text(title).font(.headline)
                Text(detail).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            Spacer()
            if let status, status == String(localized: "已允許") {
                Label(status, systemImage: "checkmark.circle.fill").foregroundStyle(Color.celadon)
            } else {
                Button(status == String(localized: "被拒絕") ? String(localized: "打開系統設定") : buttonTitle, action: action)
            }
        }
    }

    private var primaryModel: ModelStore.Model { ModelStore.transcription(for: AppSettings.defaultMeetingLanguage) }

    /// 整理工具（R44.6、D111）：先問「你平常用哪個 AI？」，選了才列對應的一到兩個選項，每個一行寫要不要錢。
    /// 選了不等於設定好（R45.2）：準備好才寫進設定，寫進去時測一次
    private var providers: some View {
        _ = toolRecheck
        let claude = Paths.findTool("claude"), codex = Paths.findTool("codex"), agy = Paths.findTool("agy"), grok = Paths.findTool("grok")
        // 選了「拾音雲端」之後回上一步登出：這一段沒有了，照還沒選過重新推
        let usualValue = usual.flatMap { $0 == "cloud" && !cloudLLM ? nil : $0 } ?? guessedUsual(claude: claude, codex: codex, agy: agy, grok: grok)
        let list = options(for: usualValue, claude: claude, codex: codex, agy: agy, grok: grok)
        // 選的已經不在這幾個選項裡（登入、登出了雲端）：照設定裡的顯示
        let shown = pending.flatMap { choice in list.contains { $0.provider == choice } ? choice : nil } ?? shownProvider(in: list)
        return VStack(alignment: .leading, spacing: 14) {
            Text("會議紀錄要用哪個 AI 整理？之後可以在設定裡更改。").foregroundStyle(.secondary)
            // 登入了拾音雲端、雲端有提供整理：排第一個（R136.6）
            QuietSegmentedPicker(name: String(localized: "你平常用哪個 AI？"),
                                 options: (cloudLLM ? [("cloud", String(localized: "拾音雲端"))] : [])
                                    + [("claude", "Claude"), ("chatgpt", "ChatGPT"), ("gemini", "Gemini"),
                                       ("other", String(localized: "其他")), ("none", String(localized: "先不用"))],
                                 selection: Binding(get: { usualValue }, set: { pick($0, claude: claude, codex: codex, agy: agy, grok: grok) }))
            // 只有 Claude 桌面版：說明怎麼裝 Claude Code（R56.2）
            if usualValue == "claude" && claude == nil && DesktopApps.hasClaude {
                ClaudeCodeInstallHint {
                    DesktopApps.clearCache()
                    toolRecheck += 1
                }
            }
            Picker("整理工具", selection: Binding(get: { shown?.rawValue ?? "" }, set: { choose(LLMProvider(rawValue: $0)) })) {
                ForEach(list, id: \.provider) { option in
                    VStack(alignment: .leading, spacing: 2) {
                        Text(option.title)
                        Text(option.cost).font(.caption).foregroundStyle(.secondary)
                    }
                    .tag(option.provider.rawValue)
                }
            }
            .pickerStyle(.radioGroup)
            .labelsHidden()
            if let shown {
                setupStatus(shown, offersCloud: list.contains { $0.needsSignIn })
            } else if pending == .enterprise {
                // 登入了，但雲端現在不能整理：選項已經拿掉，原因留著（R177.2）
                cloudProblem
            }
        }
    }

    /// 選了第二段的選項之後的狀態：登入、API key、測試結果
    @ViewBuilder
    private func setupStatus(_ provider: LLMProvider, offersCloud: Bool) -> some View {
        let state = pending == provider ? setup : .idle
        if provider == .enterprise, EnterpriseServer.shared.kind == .none {
            cloudSignIn
        } else if provider == .openaiCompatible {
            // OpenAI 相容 API 要填網址、模型，引導裡只提示（design §19.4）
            Text("網址、API key 和模型請在完成引導後，到「設定 → 整理工具」填寫。填好之前不會整理。")
                .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        } else if provider.usesAPIKey {
            HStack {
                SecureField("貼上 API key", text: $apiKey).textFieldStyle(.roundedBorder)
                Button("儲存") { saveKey(provider) }
                    .disabled(apiKey.isEmpty)
            }
            // 貼錯家的提醒（R173、design §145）
            let hint = APIKeyHint.message(key: apiKey, provider: provider, baseURL: "")
            if let hint {
                Label { Text(hint).fixedSize(horizontal: false, vertical: true) } icon: { Image(systemName: "exclamationmark.triangle") }
                    .font(.caption).foregroundStyle(Color.signal)
            }
            if let keyError {
                Text(keyError).font(.caption).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            } else if Keychain.exists(provider.keychainAccount) {
                Label("已儲存在鑰匙圈", systemImage: "checkmark.circle.fill").foregroundStyle(Color.celadon)
            } else if state == .needsKey, hint == nil {
                // 提醒出現時這一行先收起來：key 已經貼了、用不到；這一頁高度固定，兩個一起會貼到下面的按鈕
                Text(offersCloud
                     ? "貼上 API key 並按「儲存」後才會用 \(provider.shortLabel) 整理；沒有 key 的話，可以選拾音雲端，或先跳過，之後到設定再選。"
                     : "貼上 API key 並按「儲存」後才會用 \(provider.shortLabel) 整理；沒有 key 的話可以先跳過，之後到設定再選。")
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            if let url = provider.apiKeyURL { Link("取得 API key", destination: url) }
        } else if provider.isCLI {
            let name = provider.cliProductName
            if state == .checkingLogin {
                Text("檢查登入狀態…").foregroundStyle(.secondary)
            } else if state == .notLoggedIn {
                Text("\(name) 還沒登入，登入之後才會用它整理。").foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                HStack {
                    // 桌面版附的 codex：打開那個 app 登入（R55.3）
                    Button(CLILogin.desktopApp(provider).map { String(localized: "打開 \($0) 登入") } ?? String(localized: "登入 \(name)")) {
                        CLILogin.openLogin(provider)
                    }
                    Button("重新檢查") { choose(provider) }
                }
            }
        }
        switch state {
        case .testing:
            HStack(spacing: 8) {
                ProgressView().controlSize(.small)
                Text("測試中…").foregroundStyle(.secondary)
            }
        case .tested(let ok, let message):
            Label(message, systemImage: ok ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                .foregroundStyle(ok ? Color.celadon : Color.red).fixedSize(horizontal: false, vertical: true)
        default:
            EmptyView()
        }
    }

    /// 選了還沒登入的拾音雲端（R177.2、design §148.6）：在瀏覽器登入中；取消、失敗時設定不動，寫原因、給再登入一次的按鈕
    @ViewBuilder private var cloudSignIn: some View {
        if signIn.busy == .cloud {
            HStack(spacing: 8) {
                ProgressView().controlSize(.small)
                Text("在瀏覽器登入中…").foregroundStyle(.secondary)
                Button("取消") { signIn.cancel() }
            }
        } else {
            if signIn.errors[.cloud] == nil {
                Text("還沒登入拾音雲端，登入之後才會用它整理。").foregroundStyle(.secondary)
            }
            cloudProblem
            Button("登入或註冊") { choose(.enterprise) }
        }
    }

    /// 登入拾音雲端失敗的原因；電腦數超過方案時多「管理已登入的電腦…」（同帳號那一步）
    @ViewBuilder private var cloudProblem: some View {
        if let error = signIn.errors[.cloud] {
            Label { Text(error).fixedSize(horizontal: false, vertical: true) } icon: { Image(systemName: "exclamationmark.triangle") }
                .foregroundStyle(.secondary)
        }
        if let page = signIn.devicesPages[.cloud] {
            Button("管理已登入的電腦…") { NSWorkspace.shared.open(page) }
        }
    }

    private typealias ProviderOption = OnboardingProvider.Option

    /// 還沒選第一段時：照目前的整理工具推回去（有 claude CLI 就是 Claude…），沒有就「先不用」
    /// 登入了拾音雲端、雲端有提供整理
    private var cloudLLM: Bool { EnterpriseServer.shared.kind == .cloud && EnterpriseServer.shared.account?.llm == true }

    private func guessedUsual(claude: URL?, codex: URL?, agy: URL?, grok: URL?) -> String {
        if cloudLLM && (storedProvider.isEmpty || storedProvider == LLMProvider.enterprise.rawValue) { return "cloud" }
        switch LLMProvider(rawValue: storedProvider) ?? (claude != nil ? .claude : codex != nil ? .codex : agy != nil ? .antigravity : grok != nil ? .grok : .none) {
        case .claude, .anthropic: return "claude"
        case .codex, .openai: return "chatgpt"
        case .antigravity, .gemini: return "gemini"
        case .grok, .openaiCompatible, .enterprise: return "other"
        case .none: return "none"
        }
    }

    /// 還沒選第二段時顯示的選項：設定裡的整理工具（沒選過就是自動選到的 CLI）；沒選過也沒有 CLI 時不選（不是「不整理」）
    private func shownProvider(in list: [ProviderOption]) -> LLMProvider? {
        guard let current = LLMProvider(rawValue: storedProvider) ?? Optional(AppSettings.detectedProvider),
              current != .none || !storedProvider.isEmpty else { return nil }
        return list.contains { $0.provider == current } ? current : nil
    }

    /// 選了第一段：只篩第二段的選項，第一個（不是還沒登入的雲端）當作選了（不直接寫設定，R45.2）
    private func pick(_ value: String, claude: URL?, codex: URL?, agy: URL?, grok: URL?) {
        usual = value
        // 本來就不會整理的電腦點「先不用」只是跳過（R177.1）：不寫設定，按了「不整理，只要逐字稿」才算
        if value == "none", !OnboardingProvider.skipTurnsOff(chosen: LLMProvider(rawValue: storedProvider), detected: AppSettings.detectedProvider) {
            return select(nil)
        }
        choose(OnboardingProvider.automatic(options(for: value, claude: claude, codex: codex, agy: agy, grok: grok))?.provider)
    }

    private func choose(_ provider: LLMProvider?) {
        guard let provider else { return }
        select(provider)
        if provider == .enterprise, EnterpriseServer.shared.kind == .none { return signInToCloud() }
        Task { await evaluate(provider) }
    }

    /// 換了暫時選的：前一個的狀態清掉；還在等瀏覽器登入雲端的話不等了，不然登入成功時會把後來選的換掉
    private func select(_ provider: LLMProvider?) {
        if pending == .enterprise, signIn.busy == .cloud { signIn.cancel() }
        pending = provider
        setup = .idle
        keyError = nil
    }

    /// 選了還沒登入的拾音雲端（R177.2、design §148.6）：在瀏覽器登入，成功而且雲端提供整理才寫進設定。
    /// 不算會議頁「用拾音雲端整理」的統計（R168.2）
    private func signInToCloud() {
        signIn.signIn(.cloud, session: webAuthenticationSession, model: model) {
            // 第一段換到「拾音雲端」：登入之後它自己是一段（R136.6）
            usual = "cloud"
            Task { await evaluate(.enterprise) }
            return true
        }
    }

    /// 準備好了才寫進設定（R45.2、design §34.3）
    private func evaluate(_ provider: LLMProvider) async {
        switch provider {
        case .none:
            storedProvider = LLMProvider.none.rawValue
        case .claude, .codex, .antigravity, .grok:
            setup = .checkingLogin
            let status = await CLILogin.refresh(provider)
            guard pending == provider else { return }
            if status?.loggedIn == false { setup = .notLoggedIn } else { await commit(provider) }
        case .anthropic, .openai, .gemini:
            if Keychain.exists(provider.keychainAccount) { await commit(provider) } else { setup = .needsKey }
        case .openaiCompatible:
            let url = UserDefaults.standard.string(forKey: OpenAICompatibleAPI.baseURLKey) ?? ""
            let model = UserDefaults.standard.string(forKey: provider.modelKey) ?? ""
            if OpenAICompatibleAPI.normalized(url) != nil && !model.isEmpty { await commit(provider) } else { setup = .needsCompat }
        case .enterprise:
            await commit(provider)
        }
    }

    /// 寫進設定並測一次；失敗是設定問題（key 錯誤、沒登入…）就改回原本的設定（R45.2）
    private func commit(_ provider: LLMProvider) async {
        let previous = storedProvider
        if provider == .enterprise { AppSettings.rememberLocalProvider() }
        storedProvider = provider.rawValue
        setup = .testing
        do {
            let seconds = try await SummarizerTest.run(provider: provider, model: SummarizerTest.model(for: provider))
            guard pending == provider else { return }
            setup = .tested(ok: true, message: String(localized: "可以使用（\(seconds) 秒）"))
        } catch {
            let setupProblem = (error as? LLMError)?.isSetupProblem == true
            if setupProblem && storedProvider == provider.rawValue { storedProvider = previous }
            guard pending == provider else { return }
            // 加在原因後面，不要接在工具自己的訊息後面
            let message = error.localizedDescription, reason = LLMError.reason(message)
            setup = .tested(ok: false, message: (setupProblem ? String(localized: "\(reason)（還沒改用 \(provider.shortLabel)）")
                : String(localized: "\(reason)（之後可以在設定 → 整理工具重新測試）")) + message.dropFirst(reason.count))
        }
    }

    private func saveKey(_ provider: LLMProvider) {
        do {
            try Keychain.set(provider.keychainAccount, apiKey)
            apiKey = ""
            keyError = nil
        } catch {
            keyError = error.localizedDescription
        }
        model.refreshEnvironment()
        if keyError == nil && pending == provider { Task { await commit(provider) } }
        else if keyError == nil && pending == nil { choose(provider) }
    }

    private func options(for usual: String, claude: URL?, codex: URL?, agy: URL?, grok: URL?) -> [ProviderOption] {
        // 沒有對應的 CLI、還沒登入時，API 上面多「拾音雲端」（R177.2）
        func cloud(hasCLI: Bool) -> [ProviderOption] {
            OnboardingProvider.offersCloud(usual: usual, hasCLI: hasCLI, cloudAvailable: CloudService.isAvailable, account: EnterpriseServer.shared.kind)
                ? [.init(provider: .enterprise, title: String(localized: "拾音雲端"),
                         cost: String(localized: "免費註冊，每個月有整理的次數，不用 API key"), needsSignIn: true)] : []
        }
        let subscription = String(localized: "用你的訂閱，不另外收費")
        let api = String(localized: "要 API key，依用量計費，一小時的會議通常不到台幣 10 元（2026-10 估）")
        switch usual {
        case "cloud":
            return [.init(provider: .enterprise, title: String(localized: "拾音雲端"), cost: String(localized: "不用自己的 API key，扣方案的整理次數"))]
        case "claude":
            var list = cloud(hasCLI: claude != nil)
            if claude != nil { list.append(.init(provider: .claude, title: String(localized: "Claude Code（這台 Mac 已經裝了 claude CLI）"), cost: subscription)) }
            list.append(.init(provider: .anthropic, title: String(localized: "Anthropic API"), cost: api))
            return list
        case "chatgpt":
            var list = cloud(hasCLI: codex != nil)
            if codex != nil {
                // 桌面版附的 codex（R55.3）
                let title = CLILogin.desktopApp(.codex).map { String(localized: "Codex（使用 \($0) 附的 codex）") }
                    ?? String(localized: "Codex（這台 Mac 已經裝了 codex CLI）")
                list.append(.init(provider: .codex, title: title, cost: subscription))
            }
            list.append(.init(provider: .openai, title: String(localized: "OpenAI API"), cost: api))
            return list
        case "gemini":
            // 裝了 agy 就排在 Gemini API 前面（R121.2）
            var list = cloud(hasCLI: agy != nil)
            if agy != nil {
                list.append(.init(provider: .antigravity, title: String(localized: "Antigravity（這台 Mac 已經裝了 agy CLI）"),
                                  cost: String(localized: "用你的 Google 帳號，不另外收費（每週有用量額度）")))
            }
            list.append(.init(provider: .gemini, title: String(localized: "Gemini API"), cost: api))
            return list
        case "other":
            // 登入了企業伺服器、伺服器有提供整理：排第一個（R51.1）
            let enterprise: [ProviderOption] = EnterpriseServer.shared.kind == .company && EnterpriseServer.shared.account?.llm == true
                ? [.init(provider: .enterprise, title: String(localized: "企業伺服器（\(EnterpriseServer.shared.account?.serverName ?? "")）"),
                         cost: String(localized: "公司提供，不用自己的 key"))] : []
            // 裝了 grok 才有（R185.1）
            let grok: [ProviderOption] = grok == nil ? []
                : [.init(provider: .grok, title: String(localized: "Grok（這台 Mac 已經裝了 grok CLI）"), cost: String(localized: "用你的 Grok 帳號，不另外收費（有用量額度）"))]
            return enterprise + grok + [.init(provider: .openaiCompatible, title: String(localized: "OpenAI 相容 API"), cost: String(localized: "Groq、OpenRouter、Ollama、LM Studio；網址和 key 到設定填"))]
        default:
            return [.init(provider: .none, title: String(localized: "不整理，只要逐字稿"), cost: String(localized: "隨時可以到設定選"))]
        }
    }

    private var done: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("按「開始使用」後會打開使用說明，介紹錄音、即時逐字稿、會議紀錄和匯出的用法。")
                .fixedSize(horizontal: false, vertical: true)
            // 模型在背景下載的狀態，一行（R44.6）
            if AppSettings.usesEnterpriseTranscription {
                Label(EnterpriseServer.named(String(localized: "正式轉錄用企業伺服器（\(EnterpriseServer.shared.account?.serverName ?? "")），這台 Mac 不用下載轉錄模型。"),
                                             cloud: String(localized: "正式轉錄用拾音雲端，這台 Mac 不用下載轉錄模型。")), systemImage: "checkmark.circle.fill")
                    .foregroundStyle(Color.celadon).fixedSize(horizontal: false, vertical: true)
            } else if !AppSettings.useSystemTranscriber {
                let state = model.models.combinedState(primaryModel)
                switch state {
                case .installed:
                    Label("轉錄模型已經就緒。", systemImage: "checkmark.circle.fill").foregroundStyle(Color.celadon)
                case .downloading(let received, let total):
                    // 速度每秒更新（R159、design §134.3）
                    TimelineView(.periodic(from: .now, by: 1)) { _ in
                        let percent = total > 0 ? Int(Double(received) / Double(total) * 100) : 0
                        Label(model.models.speed(primaryModel).map { String(localized: "轉錄模型下載中 \(percent)%（\(DownloadRate.text($0))），下載好之前先用 macOS 內建辨識轉錄。") }
                              ?? String(localized: "轉錄模型下載中 \(percent)%，下載好之前先用 macOS 內建辨識轉錄。"), systemImage: "arrow.down.circle")
                            .foregroundStyle(Color.signal).fixedSize(horizontal: false, vertical: true)
                    }
                default:
                    Label("轉錄模型還沒下載好，會先用 macOS 內建辨識轉錄；可以到「設定 → 模型與空間」下載，用模型轉錄比較準。", systemImage: "arrow.down.circle")
                        .foregroundStyle(Color.signal).fixedSize(horizontal: false, vertical: true)
                }
            }
            Text("之後可以在「設定 → 一般」重新顯示這個引導。").foregroundStyle(.secondary)
        }
    }

    private func finish() {
        hasCompletedOnboarding = true
        // 引導裡已經有帳號那一步：之後不用再跳舊用戶的彈窗（R136.4；雲端開放後沒看過的再跳一次，R136.8）
        AppModel.markAccountPrompt()
        // 在 Developer ID 版走完引導的人，權限是新問的：不用再跳換簽章的提示（design §112.5）
        if DeveloperIDNotice.applies { UserDefaults.standard.set(true, forKey: AppSettings.developerIDNoticeShownKey) }
        hasSeenGuide = true
        model.refreshEnvironment()
        openWindow(id: "guide")
        dismiss()
    }
}
