import AuthenticationServices
import SwiftUI

// MARK: - 登入（R136、design §109.3）

/// 登入拾音雲端或公司的伺服器：引導、舊用戶的彈窗、設定的帳號頁共用。登入的做法同 R49（伺服器的登入頁＋PKCE），雲端的網址是內建的
@MainActor @Observable
final class AccountSignIn {
    enum Target: Equatable { case cloud, company }

    /// 正在登入哪一個（按鈕換成「在瀏覽器登入中…」、其他停用）
    private(set) var busy: Target?
    /// 每一列自己的錯誤
    private(set) var errors: [Target: String] = [:]
    /// 電腦數超過方案時官網「已登入的電腦」：錯誤下面放「管理已登入的電腦…」
    private(set) var devicesPages: [Target: URL] = [:]
    var companyURL = ""
    @ObservationIgnored private var task: Task<Void, Never>?

    /// onSignedIn：登入成功、伺服器提供整理時再做的事，回傳做成了沒（會議頁的「用拾音雲端整理」，design §125.1；引導的「拾音雲端」，§148.6）。
    /// countsOffer：匿名統計的「用拾音雲端整理」記這次的結果（R168.2、§139.2）：改用雲端、取消、失敗。只有會議頁的算，引導的不算
    func signIn(_ target: Target, session: WebAuthenticationSession, model: AppModel, countsOffer: Bool = false, onSignedIn: (() -> Bool)? = nil) {
        task?.cancel()
        busy = target
        errors[target] = nil
        devicesPages[target] = nil
        task = Task {
            var outcome: UsageStats.CloudOfferStep = .failed
            do {
                let server = EnterpriseServer.shared
                let address = target == .cloud ? CloudService.url.absoluteString : companyURL
                let llm: Bool
                #if DEBUG
                if let email = Self.debugDevEmail {
                    // shiyinctl cloudoffer <id> <信箱>：開發用的登入，不開瀏覽器（只用這一次）
                    Self.debugDevEmail = nil
                    try await server.debugDevSignIn(address, email: email)
                    llm = server.account?.llm ?? false
                } else {
                    llm = try await browserSignIn(address, session: session)
                }
                #else
                llm = try await browserSignIn(address, session: session)
                #endif
                Self.afterSignIn(model: model, llm: llm)
                // 登入成功：之前別的一列、別的流程留下的原因都不算了（同 Windows 的 Finished）
                errors = [:]
                devicesPages = [:]
                if Task.isCancelled {
                    // 快登入好時按了取消：帳號登入了，整理工具不動（R148.4、R177.2）
                    outcome = .cancelled
                } else if let onSignedIn {
                    if llm, onSignedIn() { outcome = .switched } else { errors[target] = EnterpriseServer.cloudBusy }
                }
            } catch let failure as ASWebAuthenticationSessionError where failure.code == .canceledLogin {
                // 使用者關掉登入的網頁
                outcome = .cancelled
            } catch is CancellationError {
                outcome = .cancelled
            } catch let failure as EnterpriseServer.Failure where failure == .cancelled {
                outcome = .cancelled
            } catch let failure as EnterpriseServer.Failure {
                // 登入雲端的過程中還沒有存著的帳號：錯誤用雲端的說法（不是「在公司外面要先連 VPN」）
                if Task.isCancelled { outcome = .cancelled } else {
                    errors[target] = failure.text(cloud: target == .cloud)
                    if case .quotaExceeded(let quota) = failure { devicesPages[target] = quota.devicesPage }
                }
            } catch {
                if Task.isCancelled { outcome = .cancelled } else { errors[target] = error.localizedDescription }
            }
            if countsOffer { UsageStats.shared.cloudOffer(outcome) }
            if !Task.isCancelled { busy = nil }
        }
    }

    /// 瀏覽器登入（同 R49）：回傳伺服器提供不提供整理
    private func browserSignIn(_ address: String, session: WebAuthenticationSession) async throws -> Bool {
        let server = EnterpriseServer.shared
        let attempt = try await server.beginSignIn(address)
        let callback = try await openLoginPage(attempt.loginURL, session: session)
        try await server.completeSignIn(attempt, callback: callback)
        return attempt.info.llm
    }

    /// 打開登入頁，等它轉回 shiyin://auth?…
    private func openLoginPage(_ url: URL, session: WebAuthenticationSession) async throws -> URL {
        #if DEBUG
        if Self.debugHoldsPage { return try await Self.debugHold(url) }
        #endif
        return try await session.authenticate(using: url, callbackURLScheme: EnterpriseServer.callbackScheme, preferredBrowserSession: .shared)
    }

    #if DEBUG
    /// shiyinctl cloudoffer 的信箱：有值時登入改用開發用的登入
    static var debugDevEmail: String?

    /// 啟動參數 -debugHoldSignIn YES：不開瀏覽器，停在「在瀏覽器登入中…」等 shiyinctl（design §109.6）：
    /// enterprise pending 拿登入頁的網址、callback 交回 shiyin://auth?…、closepage 等於關掉登入的網頁
    static let debugHoldsPage = UserDefaults.standard.bool(forKey: "debugHoldSignIn")
    private(set) static var debugHeld: (url: URL, continuation: CheckedContinuation<URL, Error>)?

    private static func debugHold(_ url: URL) async throws -> URL {
        try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { debugHeld = (url, $0) }
        } onCancel: {
            Task { @MainActor in if debugHeld?.url == url { debugRelease(.failure(CancellationError())) } }
        }
    }

    static func debugRelease(_ result: Result<URL, Error>) {
        let held = debugHeld
        debugHeld = nil
        held?.continuation.resume(with: result)
    }
    #endif

    /// 登入之後：公司照 R49.3 預設轉錄、整理都用公司的；雲端轉錄留在這台電腦、整理不動（R136.6：使用者自己選）
    static func afterSignIn(model: AppModel, llm: Bool) {
        let server = EnterpriseServer.shared
        if server.kind == .company {
            model.applyEnterpriseDefaults(llm: llm)
        } else {
            model.refreshEnvironment()
            NotificationCenter.default.post(name: .summarizerStateChanged, object: nil)
            Task { await server.refreshCloudAccount(force: true) }
        }
    }

    /// 這一列寫一個原因（會議頁的「用拾音雲端整理」改不了設定時，design §125.1）
    func report(_ target: Target, _ message: String) {
        errors[target] = message
    }

    func cancel() {
        task?.cancel()
        task = nil
        busy = nil
    }

    func signOut(model: AppModel) async {
        await EnterpriseServer.shared.signOut()
        model.refreshEnvironment()
        NotificationCenter.default.post(name: .summarizerStateChanged, object: nil)
    }
}

// MARK: - 三個選項（R136.3）

/// 拾音雲端、公司的伺服器、只用這台電腦三列一樣大。登入了就只剩登入的那一列：已登入誰、轉錄放哪裡、登出
struct AccountChooser: View {
    enum Mode { case onboarding, prompt, settings }

    @Environment(AppModel.self) private var model
    @Environment(\.webAuthenticationSession) private var webAuthenticationSession
    let mode: Mode
    @Bindable var signIn: AccountSignIn
    /// 引導的「只用這台電腦」：下一步
    var onLocal: () -> Void = {}

    private var server: EnterpriseServer { .shared }

    var body: some View {
        VStack(spacing: 0) {
            if server.kind != .none {
                signedInRow
            } else {
                let rows = visibleRows
                ForEach(rows.indices, id: \.self) { i in
                    if i > 0 { Divider().padding(.leading, 54) }
                    row(rows[i])
                }
            }
        }
        .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Color.cardFill))
        .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(Color.cardStroke))
    }

    private enum Row { case cloud, company, local }

    /// 雲端還沒開放時雲端那一列照樣在、停用（R136.8）；彈窗、設定沒有「只用這台電腦」
    private var visibleRows: [Row] {
        var rows: [Row] = [.cloud, .company]
        if mode == .onboarding { rows.append(.local) }
        return rows
    }

    @ViewBuilder
    private func row(_ row: Row) -> some View {
        switch row {
        case .cloud:
            AccountRow(symbol: "cloud", title: String(localized: "拾音雲端"),
                       detail: String(localized: "分享會議給同事、雲端轉錄和整理。免費註冊。"), error: signIn.errors[.cloud],
                       devicesPage: signIn.devicesPages[.cloud], enabled: CloudService.isAvailable) {
                if CloudService.isAvailable {
                    signInButton(.cloud, title: String(localized: "登入或註冊"))
                } else {
                    Button("即將推出") {}
                        .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                        .disabled(true)
                        .accessibilityHint("拾音雲端還沒開放")
                }
            }
        case .company:
            AccountRow(symbol: "building.2", title: String(localized: "公司的伺服器"),
                       detail: String(localized: "公司架好的拾音伺服器，輸入公司給你的網址。"), error: signIn.errors[.company],
                       devicesPage: signIn.devicesPages[.company]) {
                EmptyView()
            } below: {
                HStack(spacing: 8) {
                    SheetCompactField(placeholder: "https://shiyin.example.com", text: $signIn.companyURL) { start(.company) }  // l10n-skip
                        .disabled(signIn.busy != nil)
                    signInButton(.company, title: String(localized: "登入"))
                        .disabled(signIn.companyURL.trimmingCharacters(in: .whitespaces).isEmpty && signIn.busy == nil)
                }
            }
        case .local:
            AccountRow(symbol: "laptopcomputer", title: String(localized: "只用這台電腦"),
                       detail: String(localized: "錄音、轉錄、整理都在這台電腦，不用帳號。之後可以在「設定 → 帳號」登入。"), error: nil) {
                Button("只用這台電腦") { onLocal() }
                    .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                    .disabled(signIn.busy != nil)
            }
        }
    }

    @ViewBuilder
    private func signInButton(_ target: AccountSignIn.Target, title: String) -> some View {
        if signIn.busy == target {
            HStack(spacing: 8) {
                ProgressView().controlSize(.small)
                Text("在瀏覽器登入中…").font(.callout).foregroundStyle(.secondary)
                Button("取消") { signIn.cancel() }
                    .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
            }
        } else {
            Button(title) { start(target) }
                .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                .disabled(signIn.busy != nil)
        }
    }

    private func start(_ target: AccountSignIn.Target) {
        guard signIn.busy == nil, target == .cloud || !signIn.companyURL.trimmingCharacters(in: .whitespaces).isEmpty else { return }
        signIn.signIn(target, session: webAuthenticationSession, model: model)
    }

    /// 登入之後：已登入誰（雲端加方案）、轉錄放哪裡（R136.6）、登出
    private var signedInRow: some View {
        let cloud = server.kind == .cloud
        let plan = cloud ? server.cloudAccount?.planName : nil
        let who = [server.account?.email ?? "", plan.map { String(localized: "\($0) 方案") } ?? ""].filter { !$0.isEmpty }.joined(separator: " · ")
        return AccountRow(symbol: cloud ? "cloud" : "building.2", title: server.displayName,
                          detail: String(localized: "已登入 \(who)"), error: nil, logo: cloud ? nil : server.companyLogo) {
            Button("登出") { Task { await signIn.signOut(model: model) } }
                .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
        } below: {
            if EnterpriseServer.shared.transcribes { TranscriptionPlacePicker() }
            if let account = server.account, !CompanyPolicy.lines(account).isEmpty { CompanyPolicyList(account: account) }
        }
    }
}

/// 一列：圖示、標題、灰字說明、右邊的按鈕；below 是說明下面多的東西（網址欄位、轉錄選單）
private struct AccountRow<Trailing: View, Below: View>: View {
    let symbol: String
    let title: String
    let detail: String
    let error: String?
    /// 電腦數超過方案：錯誤下面放「管理已登入的電腦…」
    let devicesPage: URL?
    /// 停用（雲端還沒開放，R136.8）：圖示和字變淡
    let enabled: Bool
    /// 公司的 logo（R142.1）：有就取代圖示
    let logo: NSImage?
    @ViewBuilder var trailing: Trailing
    @ViewBuilder var below: Below

    init(symbol: String, title: String, detail: String, error: String?, devicesPage: URL? = nil, enabled: Bool = true, logo: NSImage? = nil,
         @ViewBuilder trailing: () -> Trailing, @ViewBuilder below: () -> Below = { EmptyView() }) {
        self.symbol = symbol
        self.title = title
        self.detail = detail
        self.error = error
        self.devicesPage = devicesPage
        self.enabled = enabled
        self.logo = logo
        self.trailing = trailing()
        self.below = below()
    }

    var body: some View {
        HStack(alignment: .top, spacing: 12) {
            Group {
                if let logo {
                    Image(nsImage: logo)
                        .resizable()
                        .aspectRatio(contentMode: .fit)
                        .frame(width: 24, height: 24)
                        .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                        .accessibilityLabel(Text("公司的 logo"))
                } else {
                    Image(systemName: symbol)
                        .font(.system(size: 20, weight: .light))
                }
            }
                .frame(width: 28, height: 24)
                .opacity(enabled ? 1 : 0.45)
            VStack(alignment: .leading, spacing: 6) {
                HStack(alignment: .firstTextBaseline, spacing: 12) {
                    VStack(alignment: .leading, spacing: 3) {
                        Text(title).font(.system(size: 15, weight: .semibold))
                        Text(detail).font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    }
                    .opacity(enabled ? 1 : 0.45)
                    Spacer(minLength: 8)
                    trailing
                }
                below
                if let error {
                    Label { Text(error).fixedSize(horizontal: false, vertical: true) } icon: { Image(systemName: "exclamationmark.triangle") }
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                if let devicesPage {
                    Button("管理已登入的電腦…") { NSWorkspace.shared.open(devicesPage) }
                        .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                }
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 12)
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

/// 公司規定（R142.3、design §114.3）：公司在伺服器打開的資料保留、浮水印，一條一行的灰字
struct CompanyPolicyList: View {
    let account: EnterpriseServer.Account

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text("公司規定").font(.callout).foregroundStyle(.secondary)
            ForEach(CompanyPolicy.lines(account), id: \.self) { line in
                Label { Text(line).fixedSize(horizontal: false, vertical: true) } icon: { Image(systemName: "checkmark.shield") }
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }
        }
        .padding(.top, 4)
        .accessibilityElement(children: .combine)
    }
}

/// 「轉錄：在這台電腦／用拾音雲端（企業伺服器）」（R136.6）：用伺服器時記住原本的本機引擎，改回來時用它
struct TranscriptionPlacePicker: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.transcriptionEngineKey) private var engine = "breeze"

    var body: some View {
        HStack(spacing: 8) {
            let title = MeetingLanguage.ui(zh: "轉錄", en: "Transcription")   // 「轉錄」在別處是動詞（Transcribing）
            Text(title).font(.callout).foregroundStyle(.secondary)
            Picker(title, selection: Binding(get: { engine == "server" }, set: { model.setServerTranscription($0) })) {
                Text("在這台電腦").tag(false)
                Text(EnterpriseServer.named(String(localized: "用企業伺服器"), cloud: String(localized: "用拾音雲端"))).tag(true)
            }
            .labelsHidden()
            .pickerStyle(.menu)
            .fixedSize()
            .tint(.secondary)
        }
    }
}

// MARK: - 舊用戶的彈窗（R136.4）

struct AccountSheet: View {
    @Environment(\.dismiss) private var dismiss
    @State private var signIn = AccountSignIn()

    private var signedIn: Bool { EnterpriseServer.shared.kind != .none }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            SheetHeader(title: String(localized: "帳號"),
                        subtitle: CloudService.isAvailable
                            ? String(localized: "拾音現在可以登入了：分享會議給同事、在雲端轉錄和整理。不登入也照舊能用所有本機的功能。")
                            : String(localized: "可以登入公司架好的拾音伺服器；拾音雲端即將推出。不登入也照舊能用所有本機的功能。"),
                        onClose: { signIn.cancel(); dismiss() }, escCloses: true)
            AccountChooser(mode: .prompt, signIn: signIn)
            HStack {
                Text("之後可以在「設定 → 帳號」登入或登出。").font(.caption).foregroundStyle(.secondary)
                Spacer()
                if signedIn {
                    Button("完成") { dismiss() }
                        .keyboardShortcut(.defaultAction)
                        .buttonStyle(SheetPillButtonStyle(.primary))
                } else {
                    Button("先不要") { signIn.cancel(); dismiss() }
                        .buttonStyle(SheetPillButtonStyle(.secondary))
                }
            }
        }
        .padding(24)
        .frame(width: 540)
    }
}

// MARK: - 設定的「帳號」（R136.5）

struct AccountSettings: View {
    @State private var signIn = AccountSignIn()

    var body: some View {
        switch EnterpriseServer.shared.kind {
        case .none:
            ScrollView {
                VStack(alignment: .leading, spacing: 12) {
                    AccountChooser(mode: .settings, signIn: signIn)
                    Text("不登入也能用所有本機的功能：錄音、轉錄、說話者辨識都在這台 Mac，整理用你選的 AI。")
                        .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    // iCloud 同步（R147）：不用登入；沒有 iCloud 權限的版本（自簽、ad-hoc）不顯示（R147.1）
                    if ICloudSync.supported {
                        Text("iCloud 同步").font(.headline).padding(.top, 12)
                        ICloudSyncSettings()
                            .padding(14)
                            .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Color.cardFill))
                            .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(Color.cardStroke))
                    }
                }
                .padding(20)
                .frame(maxWidth: 640, alignment: .leading)
            }
        case .company:
            Form {
                Section { EnterpriseServerSettings() }
                if ICloudSync.supported { Section("iCloud 同步") { ICloudSyncSettings() } }
            }
            .formStyle(.grouped)
        case .cloud:
            CloudAccountSettings(signIn: signIn)
        }
    }
}

/// 登入雲端時的帳號頁：帳號、工作區、方案、這個月的用量、轉錄和整理要不要用雲端、登出（design §109.3）
struct CloudAccountSettings: View {
    @Environment(AppModel.self) private var model
    @Environment(\.webAuthenticationSession) private var webAuthenticationSession
    @Bindable var signIn: AccountSignIn

    private var server: EnterpriseServer { .shared }

    var body: some View {
        let cloud = server.cloudAccount
        Form {
            Section {
                LabeledContent("帳號") {
                    HStack(spacing: 8) {
                        Text(server.account?.email ?? "").textSelection(.enabled)
                        if server.isSignedIn {
                            Text("已登入").foregroundStyle(.secondary)
                        } else {
                            Text("登入已失效").foregroundStyle(.red)
                        }
                    }
                }
                if case .expired(let message) = server.status {
                    Text(message).font(.caption).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                    Button(signIn.busy == .cloud ? "登入中…" : "重新登入") { signIn.signIn(.cloud, session: webAuthenticationSession, model: model) }
                        .disabled(signIn.busy != nil)
                    // 重新登入失敗的原因（電腦數超過方案這類）：不寫出來的話按了像沒反應
                    if let error = signIn.errors[.cloud] {
                        Text(error).font(.caption).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                    }
                    if let page = signIn.devicesPages[.cloud] {
                        Button("管理已登入的電腦…") { NSWorkspace.shared.open(page) }
                    }
                }
                if let cloud, cloud.workspaces.count > 1 {
                    Picker("算在", selection: Binding(get: { cloud.workspace ?? "" }, set: { id in Task { await server.selectWorkspace(id) } })) {
                        ForEach(cloud.workspaces) { workspace in
                            Text(workspace.kind == "personal" ? String(localized: "個人") : workspace.name).tag(workspace.id)
                        }
                    }
                }
                LabeledContent("方案") {
                    HStack(spacing: 10) {
                        Text(cloud?.planName ?? "—")
                        Button("升級方案…") { model.openCloudPricing() }
                    }
                }
            }
            if let cloud, cloud.transcribeMinutes != nil || cloud.summaries != nil {
                Section {
                    if let meter = cloud.transcribeMinutes {
                        MeterRow(title: String(localized: "雲端轉錄"), meter: meter, unit: String(localized: "分鐘"))
                    }
                    if let meter = cloud.summaries {
                        MeterRow(title: String(localized: "雲端整理"), meter: meter, unit: String(localized: "次"))
                    }
                } header: {
                    Text("這個月")
                } footer: {
                    if let resetsAt = cloud.resetsAt {
                        Text("\(ShareDate.day(resetsAt)) 重算").font(.caption).foregroundStyle(.secondary)
                    }
                }
            }
            Section {
                ServerUseToggles()
                Text("轉錄：選「用拾音雲端轉錄」時，錄音會送到拾音雲端，轉完就刪；說話者辨識和聲紋在這台 Mac 上做。整理：選拾音雲端時，逐字稿送到拾音雲端整理，不會留著。帳號、用量（分鐘、次數，不含會議內容）存在拾音雲端。")
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                if server.account?.sharing != nil {
                    Text("分享：你分享的會議（封包）存在拾音雲端，直到你停止分享或到期；收到的人匯入後是他自己的一份。")
                        .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
            }
            // 雲端紀錄（R144.1、R144.10）：方案有空間才有開關
            if server.account?.records == true {
                Section { CloudRecordsSettings() }
            }
            // iCloud 同步（R147）：沒有 iCloud 權限的版本不顯示（R147.1）
            if ICloudSync.supported { Section("iCloud 同步") { ICloudSyncSettings() } }
            Section {
                HStack {
                    Button("管理帳號…") { model.openCloudAccountPage() }
                    Spacer()
                    Button("登出", role: .destructive) { Task { await signIn.signOut(model: model) } }
                }
            }
        }
        .formStyle(.grouped)
        .task { await server.refreshCloudAccount(force: true) }
    }
}

/// 「12／60 分鐘」和細的進度條；不限寫「不限」
private struct MeterRow: View {
    let title: String
    let meter: CloudAccount.Meter
    let unit: String

    var body: some View {
        LabeledContent(title) {
            VStack(alignment: .trailing, spacing: 4) {
                if let limit = meter.limit {
                    Text("\(meter.used)／\(limit) \(unit)").monospacedDigit()
                    ProgressView(value: Double(min(meter.used, limit)), total: Double(max(limit, 1)))
                        .frame(width: 160)
                        .tint(meter.used >= limit ? Color.red : Color.primary.opacity(0.55))
                } else {
                    Text("\(meter.used) \(unit) · 不限").monospacedDigit()
                }
            }
        }
    }
}

/// 「用 <伺服器> 轉錄」「用 <伺服器> 整理會議紀錄」（R49.3、R136.5）：公司、雲端共用；取消時改回登入前的設定
struct ServerUseToggles: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.transcriptionEngineKey) private var engine = "breeze"
    @AppStorage(AppSettings.providerKey) private var storedProvider = ""
    @AppStorage(AppSettings.previousProviderKey) private var previousProvider = ""

    var body: some View {
        let server = EnterpriseServer.shared
        if server.transcribes {
            Toggle(EnterpriseServer.named(String(localized: "用企業伺服器轉錄"), cloud: String(localized: "用拾音雲端轉錄")),
                   isOn: Binding(get: { engine == "server" }, set: { model.setServerTranscription($0) }))
        }
        if server.account?.llm == true {
            Toggle(EnterpriseServer.named(String(localized: "用企業伺服器整理會議紀錄"), cloud: String(localized: "用拾音雲端整理會議紀錄")), isOn: Binding(
                get: { storedProvider == LLMProvider.enterprise.rawValue },
                set: { on in
                    if on { AppSettings.rememberLocalProvider(); storedProvider = LLMProvider.enterprise.rawValue }
                    else { storedProvider = previousProvider == LLMProvider.enterprise.rawValue ? "" : previousProvider }
                    NotificationCenter.default.post(name: .summarizerStateChanged, object: nil)
                }))
        }
    }
}
