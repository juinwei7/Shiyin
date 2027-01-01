import SwiftUI
import UniformTypeIdentifiers

// MARK: 整理工具與金鑰（R6.1）

struct ProviderSettings: View {
    @AppStorage(AppSettings.compatibleSendsImagesKey) private var compatibleSendsImages = false
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.providerKey) private var storedProvider = ""
    @AppStorage(AppSettings.autoSummarizeKey) private var autoSummarize = true
    @AppStorage(AppSettings.correctTranscriptKey) private var correctTranscript = true
    @State private var modelName = ""
    @State private var baseURL = ""
    @State private var key = ""
    @State private var keySaved = false
    @State private var keyError: String?
    @State private var availableModels: [LLMModelChoice] = []
    // 「選擇」的模型清單：按了才取（取的時候要讀 key，可能跳出鑰匙圈的確認，design §22.1）
    @State private var pickingModel = false
    @State private var loadingModels = false
    /// 第幾次問模型清單：網址、key 換了，之前問的回來就不用
    @State private var modelRequest = 0
    @State private var modelListError: String?
    @State private var testing = false
    @State private var testResult: (ok: Bool, message: String)?
    @State private var login: CLILogin.Status?
    @State private var checkingLogin = false
    @State private var recheckCount = 0
    /// 公司提供的模型（R51.1）：nil 是還沒取到或取不到
    @State private var companyModels: [EnterpriseAPI.Model]?

    /// 選單顯示的值：沒選過時顯示自動選到的那一個，找不到 CLI 時是「之後再設定」（空字串）；改了才寫進設定（R35.3）
    private var provider: String {
        if LLMProvider(rawValue: storedProvider) != nil { return storedProvider }
        let detected = AppSettings.detectedProvider
        return detected == .none ? "" : detected.rawValue
    }
    private var current: LLMProvider { LLMProvider(rawValue: provider) ?? .none }

    var body: some View {
        Form {
            Picker("整理工具", selection: Binding(get: { provider }, set: {
                if $0 == LLMProvider.enterprise.rawValue { AppSettings.rememberLocalProvider() }
                storedProvider = $0
            })) {
                // 這台 Mac 沒有 claude、codex、agy、grok 時才有：選它等於清掉設定，回到「還沒設定」
                if AppSettings.detectedProvider == .none { Text("之後再設定（先不整理）").tag("") }
                // 沒安裝的 CLI 不能選（R45.3）；目前選的就是它時照樣顯示
                // 公司：登入了企業伺服器、公司有提供整理才出現（R51.1、D124；登入在進階）
                ForEach(LLMProvider.allCases.filter { $0 != .enterprise || EnterpriseServer.shared.account?.llm == true || $0 == current }) { item in
                    let missing = item.cliName.map { Paths.findTool($0) == nil } ?? false
                    Text(missing ? String(localized: "\(item.label)（沒有安裝）") : item == .enterprise ? companyLabel : item.label).tag(item.rawValue)
                        .selectionDisabled(missing && item != current)
                }
            }
            // 還沒準備好：說原因，設定好之前不會自動整理（R45.3、design §34.3）
            if current != .none, let notice = problemNotice {
                Text(notice).font(.caption).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
            }
            if let cliName = current.cliName {
                LabeledContent("狀態") {
                    HStack(spacing: 8) {
                        if Paths.findTool(cliName) == nil {
                            Text(current == .codex ? "這台 Mac 沒有安裝 codex：沒有在用 Codex 的話，請改選 API"
                                 : current == .antigravity ? "這台 Mac 沒有安裝 agy：沒有在用 Antigravity 的話，請改選 API"
                                 : current == .grok ? "這台 Mac 沒有安裝 grok：沒有在用 Grok 的話，請改選 API"
                                 : showClaudeHint ? "這台 Mac 沒有安裝 Claude Code（命令列版），安裝方法在下面"
                                 : "這台 Mac 沒有安裝 claude：沒有在用 Claude Code 的話，請改選 API")
                                .foregroundStyle(.secondary)
                        } else if checkingLogin {
                            Text("檢查登入狀態…").foregroundStyle(.secondary)
                        } else if let login {
                            Text(!login.loggedIn ? String(localized: "沒有登入")
                                 : login.detail.isEmpty ? String(localized: "已登入") : String(localized: "已登入 \(login.detail)"))
                                .foregroundStyle(login.loggedIn ? Color.celadon : Color.red)
                            if !login.loggedIn {
                                // 桌面版附的 codex：打開那個 app 登入（R55.3）
                                Button(desktopApp.map { String(localized: "打開 \($0) 登入") } ?? String(localized: "登入 \(current.shortLabel)")) {
                                    CLILogin.openLogin(current)
                                }
                            }
                        } else {
                            Text("已安裝，看不出登入狀態").foregroundStyle(.secondary)
                        }
                        Button { recheck() } label: { Image(systemName: "arrow.clockwise") }
                            .buttonStyle(.borderless)
                            .help("重新檢查登入狀態")
                            .disabled(checkingLogin)
                    }
                }
                // 用的是桌面版附的 codex：寫出來，使用者才知道沒有另外裝 CLI（R55.3）
                if let desktopApp {
                    Text("使用 \(desktopApp) 附的 codex（這台 Mac 沒有另外安裝 Codex CLI）")
                        .font(.caption).foregroundStyle(.secondary)
                }
            }
            if showClaudeHint {
                ClaudeCodeInstallHint { recheck() }
            }
            // OpenAI 相容 API 的網址（design §19.3、§19.4）
            if current == .openaiCompatible {
                HStack {
                    TextField("網址", text: $baseURL, prompt: Text(verbatim: "https://api.groq.com/openai/v1"))
                    Menu("常用") {
                        ForEach(OpenAICompatibleAPI.presets, id: \.url) { preset in
                            Button { baseURL = preset.url } label: { Text(verbatim: "\(preset.name)  \(preset.url)") }
                        }
                    }
                    .fixedSize()
                }
                .onChange(of: baseURL) { _, value in
                    UserDefaults.standard.set(value, forKey: OpenAICompatibleAPI.baseURLKey)
                    availableModels = []
                    modelListError = nil
                    modelRequest += 1
                    loadingModels = false
                }
                if !baseURL.trimmingCharacters(in: .whitespaces).isEmpty && OpenAICompatibleAPI.normalized(baseURL) == nil {
                    Text("網址要以 http:// 或 https:// 開頭").font(.caption).foregroundStyle(.red)
                }
                // 會議中的畫面（design §83.5、D188）：很多本機模型不能看圖，預設只送畫面上辨識出的文字
                Toggle("整理時附上會議中的畫面（模型要能看圖）", isOn: $compatibleSendsImages)
                Text("關掉時只送畫面上辨識出的文字。模型不能看圖時拾音會自動改成只送文字。")
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            // 公司：模型由公司的後台決定，這裡只顯示（R51.1）
            if current == .enterprise && EnterpriseServer.shared.isSignedIn && EnterpriseServer.shared.account?.llm == true {
                companyModelRow
            }
            if current.usesAPIKey {
                SecureField("API key", text: $key, prompt: Text(keySaved ? "已儲存在鑰匙圈（輸入新的會取代）"
                                                                 : current.keyOptional ? "可以不填（本機的 Ollama、LM Studio 不需要）" : "貼上 API key"))
                // 貼錯家的提醒（R173、design §145）：按「儲存 key」之前就看得到；只是提醒，照樣可以存
                if let hint = APIKeyHint.message(key: key, provider: current, baseURL: baseURL) {
                    Label { Text(hint).fixedSize(horizontal: false, vertical: true) } icon: { Image(systemName: "exclamationmark.triangle") }
                        .font(.caption).foregroundStyle(Color.signal)
                }
                HStack {
                    Button("儲存 key", action: saveKey)
                        .disabled(key.trimmingCharacters(in: .whitespaces).isEmpty)
                    if keySaved {
                        // 刪掉要再去服務商那裡拿一把，先確認（R160.4）
                        Button("刪除 key…", role: .destructive) {
                            let provider = current
                            AppDialog.present(ConfirmRequest(id: "deleteAPIKey", title: String(localized: "刪除 \(provider.label) 的 API key？"),
                                                             message: String(localized: "會從鑰匙圈刪掉，之後要用得再貼一次。"),
                                                             confirmTitle: String(localized: "刪除")) { deleteKey(provider) })
                        }
                    }
                }
                if let keyError {
                    Text(keyError).font(.caption).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                }
                if let url = current.apiKeyURL { Link("取得 API key", destination: url) }
            }
            if current != .none && current != .enterprise {
                HStack {
                    TextField("模型", text: $modelName, prompt: Text(current == .openaiCompatible ? "必填"
                                                                    : current == .enterprise ? "留空使用公司設定的預設模型"
                                                                    : current.defaultModel.isEmpty ? "留空使用預設模型" : "預設：\(current.defaultModel)"))
                    if canListModels {
                        Button("選擇", action: openModelPicker)
                            .popover(isPresented: $pickingModel, arrowEdge: .bottom) { modelList }
                    }
                }
                .onChange(of: modelName) { _, value in UserDefaults.standard.set(value, forKey: current.modelKey) }
            }
            // 測試：送一個很短的請求，確認登入、key、模型都能用（使用者回報：開完會才發現登入過期）
            if current != .none && (current != .enterprise || EnterpriseServer.shared.isSignedIn) {
                LabeledContent("測試") {
                    HStack(spacing: 8) {
                        if let testResult {
                            Text(testResult.message)
                                .foregroundStyle(testResult.ok ? Color.celadon : Color.red)
                                .multilineTextAlignment(.leading)   // LabeledContent 預設靠右，兩段的說明會很亂
                                .fixedSize(horizontal: false, vertical: true)
                        }
                        Button(testing ? "測試中…" : "測試整理工具") { Task { await test() } }
                            .disabled(testing)
                    }
                }
            }
            // 整理和逐字稿校正（design §17.4）一個開關（R181.4）
            MergedToggle(title: "轉錄完成後自動整理", caption: "整理成會議紀錄，並標出可能聽錯的字。聽錯的字由你決定要不要改。", parts: [
                .init(name: String(localized: "整理成會議紀錄"), isOn: autoSummarize) { autoSummarize = $0 },
                .init(name: String(localized: "檢查可能聽錯的字"), isOn: correctTranscript) { correctTranscript = $0 },
            ])
            .disabled(current == .none)
            Section {
                Text(privacyText)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .formStyle(.grouped)
        .onAppear(perform: load)
        .onChange(of: storedProvider) { _, _ in load() }
        // 在這頁登入、重新登入之後取公司的模型
        .onChange(of: EnterpriseServer.shared.account) { _, account in
            guard current == .enterprise, account != nil else { return }
            Task {
                let models = await EnterpriseAPI.models()
                if current == .enterprise { companyModels = models }
            }
        }
        #if DEBUG
        .onChange(of: model.debugSettingsAction) { _, action in
            guard let action else { return }
            model.debugSettingsAction = nil
            if action.first == "pickmodel" { openModelPicker() }
            if action.first == "savekey", action.count > 1 { key = action[1]; saveKey() }
        }
        #endif
    }

    private func saveKey() {
        do {
            try Keychain.set(current.keychainAccount, key)
            key = ""
            keyError = nil
            // 剛存的 key 已經記在記憶體，取模型清單不會再問鑰匙圈
            availableModels = []
            refreshModels()
        } catch {
            keyError = error.localizedDescription
        }
        keySaved = Keychain.exists(current.keychainAccount)
        model.refreshEnvironment()
        // 存好 key 就測一次（R45.3）
        if keyError == nil && AppSettings.summarizerReady { Task { await test() } }
    }

    private func openModelPicker() {
        pickingModel = true
        // 每次打開都重新問（R179）：工具更新、服務多了模型，清單就跟著換；問的時候先顯示上次的
        if !loadingModels { refreshModels() }
    }

    private func test() async {
        testing = true
        testResult = nil
        let tested = current
        let result: (Bool, String)
        do {
            let seconds = try await SummarizerTest.run(provider: tested, model: modelName)
            result = (true, String(localized: "可以使用（\(seconds) 秒）"))
        } catch {
            result = (false, error.localizedDescription)
        }
        // 測試期間換了整理工具：結果是舊工具的，不顯示（換工具時 load() 已經重設狀態）
        guard tested == current else { return }
        testResult = result
        testing = false
    }

    /// 用桌面版附的 codex 時是那個 app 的名稱（R55.3）
    private var desktopApp: String? { current == .codex ? CLILogin.desktopApp(.codex) : nil }

    /// 只有 Claude 桌面版：說明怎麼裝 Claude Code（R56.2、R56.3）；已經在用別的整理工具的人不顯示
    private var showClaudeHint: Bool {
        _ = recheckCount   // 按了「重新檢查」要重新算
        return (current == .claude || AppSettings.needsProviderSetup) && ClaudeCodeInstallHint.applies
    }

    /// 「重新檢查」：剛裝好、剛移除的 CLI 和桌面版馬上看得到，再查一次登入
    private func recheck() {
        DesktopApps.clearCache()
        recheckCount += 1
        model.refreshSummarizerProblem()
        Task { await checkLogin(userInitiated: true) }
    }

    /// userInitiated：使用者按了「重新檢查」，查到已登入就測一次（R45.3）；打開設定頁時的自動檢查不測（不花額度）
    private func checkLogin(userInitiated: Bool = false) async {
        guard current.isCLI else { login = nil; return }
        checkingLogin = true
        let checked = current
        let status = await CLILogin.refresh(checked)
        guard checked == current else { return }   // 查的時候換了整理工具
        login = status
        checkingLogin = false
        if userInitiated && status?.loggedIn == true { await test() }
    }

    /// 選單下面的紅字（design §34.3）：沒安裝、沒登入在「狀態」那一列已經寫了原因
    private var problemNotice: String? {
        switch model.summarizerProblem {
        case nil, .notChosen?, .off?: return nil
        case .notInstalled?, .notLoggedIn?: return String(localized: "設定好之前不會自動整理。")
        case .missingKey?: return String(localized: "還沒有存 API key：貼上之後按「儲存 key」。設定好之前不會自動整理。")
        case .incomplete?: return String(localized: "還沒有填網址或模型。設定好之前不會自動整理。")
        case .enterpriseSignedOut?: return EnterpriseServer.named(String(localized: "公司的伺服器還沒登入或登入已失效：到「帳號」那一頁登入。設定好之前不會自動整理。"),
                                                                  cloud: String(localized: "拾音雲端還沒登入或登入已失效：到「帳號」那一頁登入。設定好之前不會自動整理。"))
        case .enterpriseNoModels?: return String(localized: "公司的伺服器還沒有提供整理用的模型：請管理者在伺服器後台的「整理模型」加上模型。")
        case .paused(_, let detail, _)?:
            let reason = MeetingLanguage.uiStored(LLMError.reason(detail).trimmingCharacters(in: CharacterSet(charactersIn: "。. ")))   // l10n-skip
            return String(localized: "上次整理失敗：\(reason)。改好設定，或按「測試整理工具」成功之後，才會再自動整理。")
        }
    }

    private func deleteKey(_ provider: LLMProvider) {
        Keychain.delete(provider.keychainAccount)
        if provider == current {
            keySaved = false
            availableModels = []
            testResult = nil   // 剛才測試成功的是刪掉的那把
        }
        model.refreshEnvironment()
    }

    private func load() {
        // 換了整理工具：還沒存的 key 是上一家的，不能存到這一家；換到的就是這把 key 那一家才留著（看了提醒改選的，R173.5）
        if !APIKeyHint.keeps(key, for: current) { key = "" }
        testResult = nil
        testing = false
        login = nil
        Task { await checkLogin() }
        modelName = UserDefaults.standard.string(forKey: current.modelKey) ?? ""
        companyModels = nil
        Task { await refreshCompany() }
        baseURL = UserDefaults.standard.string(forKey: OpenAICompatibleAPI.baseURLKey) ?? ""
        // 只看有沒有存，不讀出 key：打開設定頁不能跳出鑰匙圈的確認（R18.7、R21.1）
        keySaved = current.usesAPIKey && Keychain.exists(current.keychainAccount)
        keyError = nil
        availableModels = []
        modelListError = nil
        loadingModels = false
    }

    /// 選單上的「公司（範例公司）」
    private var companyLabel: String {
        let name = EnterpriseServer.shared.account?.companyName ?? ""
        return name.isEmpty ? LLMProvider.enterprise.label : String(localized: "公司（\(name)）")
    }

    /// 重新讀伺服器的資訊（R51.5）：公司後來才提供整理，選單就多「公司」；選的是公司時再取模型
    private func refreshCompany() async {
        guard EnterpriseServer.shared.isSignedIn else { return }
        await EnterpriseServer.shared.refreshInfo()
        guard current == .enterprise else { return }
        let models = await EnterpriseAPI.models()
        guard current == .enterprise else { return }
        companyModels = models
    }

    /// 公司提供的模型（R51.1、design §36.3）：「公司的預設」存空字串；選過的不在清單裡了就當成預設，設定不清掉
    @ViewBuilder private var companyModelRow: some View {
        if let models = companyModels, !models.isEmpty {
            let fallback = models.first { $0.isDefault } ?? models[0]
            if models.count == 1 {
                LabeledContent("模型") { Text(fallback.name) }
            } else {
                Picker("模型", selection: Binding(
                    get: { models.contains { $0.id == modelName } ? modelName : "" },
                    set: { modelName = $0; UserDefaults.standard.set($0, forKey: current.modelKey) })) {
                    Text("公司的預設（\(fallback.name)）").tag("")
                    ForEach(models) { item in Text(item.name).tag(item.id) }
                }
            }
        } else {
            LabeledContent("模型") {
                Text(companyModels == nil ? "正在取得公司的模型…" : "公司的預設").foregroundStyle(.secondary)
            }
        }
        Text("模型和 API key 由公司在伺服器的後台設定。").font(.caption).foregroundStyle(.secondary)
    }

    /// 可以從清單選模型：API 要有存 key，OpenAI 相容 API 要有網址
    private var canListModels: Bool {
        switch current {
        case .openaiCompatible: OpenAICompatibleAPI.normalized(baseURL) != nil
        case .enterprise: EnterpriseServer.shared.isSignedIn
        // CLI 的模型清單問它自己（R121.6、R179）
        case .claude, .codex, .antigravity, .grok: current.cliName.flatMap { Paths.locateTool($0) } != nil
        default: current.usesAPIKey && keySaved
        }
    }

    /// 「選擇」用的模型清單；取的時候換了整理工具就不用。
    /// 先讀 key：macOS 沒允許就顯示原因，不再呼叫 listModels（不然會再問一次，design §22.1）
    private func refreshModels() {
        let checked = current
        modelRequest += 1
        let request = modelRequest
        loadingModels = true
        modelListError = nil
        Task {
            let result = await Task.detached { () -> Result<[LLMModelChoice], Error> in
                do {
                    _ = try Keychain.read(checked.keychainAccount)
                    return .success(await LLMClient.listModelChoices(checked))
                } catch {
                    return .failure(error)
                }
            }.value
            guard checked == current, request == modelRequest else { return }
            loadingModels = false
            switch result {
            case .success(let models): if !models.isEmpty { availableModels = models }   // 這次沒問到：留著上次的
            case .failure(let error): modelListError = error.localizedDescription
            }
        }
    }

    private var modelList: some View {
        Group {
            if loadingModels && availableModels.isEmpty {
                HStack(spacing: 8) {
                    ProgressView().controlSize(.small)
                    Text("正在取得模型清單…").foregroundStyle(.secondary)
                }
                .padding(14)
            } else if availableModels.isEmpty {
                Text(modelListError ?? String(localized: "取得不到模型清單，可以直接輸入模型名稱。"))
                    .foregroundStyle(modelListError == nil ? Color.secondary : Color.red)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(width: 300, alignment: .leading)
                    .padding(14)
            } else {
                // 建議的不在下面再列一次
                let recommended = availableModels.filter(\.recommended), others = availableModels.filter { !$0.recommended }
                let named = availableModels.contains { $0.name != $0.id }
                ScrollView {
                    VStack(alignment: .leading, spacing: 0) {
                        if !recommended.isEmpty {
                            modelListHeader("建議")
                            ForEach(recommended, id: \.id, content: modelRow)
                            if !others.isEmpty { modelListHeader("其他") }
                        }
                        ForEach(others, id: \.id, content: modelRow)
                    }
                    .padding(6)
                }
                .frame(width: named ? 420 : 300,
                       height: min(320, CGFloat(availableModels.count + (recommended.isEmpty ? 0 : 2)) * 24 + 16))
            }
        }
    }

    private func modelListHeader(_ title: LocalizedStringKey) -> some View {
        Text(title).font(.caption).foregroundStyle(.secondary)
            .padding(.horizontal, 12)
            .padding(.top, 6)
            .padding(.bottom, 2)
    }

    /// 顯示名稱，右邊是代號；選了填代號（R179）
    private func modelRow(_ choice: LLMModelChoice) -> some View {
        Button {
            modelName = choice.id
            pickingModel = false
        } label: {
            HStack(spacing: 8) {
                Text(verbatim: choice.name)
                if choice.name != choice.id {
                    Spacer(minLength: 0)
                    Text(verbatim: choice.id).font(.caption).foregroundStyle(.secondary)
                }
            }
            .lineLimit(1)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, 12)
            .padding(.vertical, 4)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .background(choice.id == modelName ? Color.primary.opacity(0.09) : .clear, in: RoundedRectangle(cornerRadius: 5))
    }

    private var privacyText: String {
        switch current {
        case .none:
            return provider.isEmpty
                ? String(localized: "還沒設定整理工具：錄音、轉錄、逐字稿全部留在這台 Mac。選好整理工具之後，才會整理成會議紀錄。")
                : String(localized: "目前不整理：錄音、轉錄、逐字稿全部留在這台 Mac。")
        case .claude, .anthropic:
            return String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 Anthropic（Claude）。錄音檔不會送出。")
        case .codex, .openai:
            return String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 OpenAI。錄音檔不會送出。")
        case .gemini:
            return String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 Google（Gemini）。錄音檔不會送出。")
        case .antigravity:
            return String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 Google（Antigravity）。錄音檔不會送出。")
        case .grok:
            return String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 xAI（Grok）。錄音檔不會送出。")
        case .enterprise:
            // 送到公司的伺服器，再由公司設定的模型整理（R51.4、design §36.5）
            let host = EnterpriseServer.shared.host
            if EnterpriseServer.shared.kind == .cloud {
                return String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到拾音雲端整理，不會留著。錄音檔不會因為整理而送出。")
            }
            return host.isEmpty
                ? String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到公司的伺服器，再由公司設定的模型整理。錄音檔不會因為整理而送出。")
                : String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 \(host)（公司的伺服器），再由公司設定的模型整理。錄音檔不會因為整理而送出。")
        case .openaiCompatible:
            // 說清楚送到哪一台主機；本機的服務不會離開電腦（design §19.3、R17.5）
            guard let url = OpenAICompatibleAPI.normalized(baseURL), let host = url.host(percentEncoded: false) else {
                return String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到你填的網址。錄音檔不會送出。")
            }
            if OpenAICompatibleAPI.isLocal(url) {
                return String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到這台 Mac 上的服務（\(host)），不會離開電腦。錄音檔不會送出。")
            }
            return url.scheme?.lowercased() == "http"
                ? String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 \(host)。錄音檔不會送出。用 http 傳送沒有加密，建議改用 https。")
                : String(localized: "整理、提問、猜說話者時會把逐字稿文字、你的筆記、詞彙表和會議基本資料送到 \(host)。錄音檔不會送出。")
        }
    }
}
