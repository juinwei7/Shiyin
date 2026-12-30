import SwiftUI

/// 雲端紀錄的畫面（R144、design §117.5）：帳號頁的一段、第一次打開的說明、側欄的同步狀態、會議頁的雲朵

/// 設定 → 帳號：「雲端紀錄」一段（帳號可以用雲端紀錄時才有）
struct CloudRecordsSettings: View {
    @Environment(AppModel.self) private var model
    @State private var enabling = false
    @State private var confirm: ConfirmRequest?

    private var cloud: CloudRecords { .server }
    private var server: EnterpriseServer { .shared }

    /// 拾音雲端的方案沒有雲端紀錄的空間（R144.10）
    private var noPlan: Bool { server.cloudAccount?.planHasNoRecords == true }

    @ViewBuilder var body: some View {
        if noPlan && !cloud.enabled {
            // 沒有空間的方案不給打開：寫出來、給「升級方案…」
            LabeledContent("雲端紀錄") {
                HStack(spacing: 10) {
                    Text(CloudRecordsText.noPlan(server.cloudAccount)).multilineTextAlignment(.trailing)
                    Button("升級方案…") { model.openCloudPricing() }
                }
            }
        } else {
            Toggle("把會議存到雲端", isOn: Binding(get: { cloud.enabled }, set: { on in
                if on { enabling = true } else { cloud.disable() }
            }))
        }
        if cloud.enabled {
            // 方案沒有空間、有會議等著上傳時，狀態那一行跟下面的說明是同一句：只留說明
            if !(noPlan && cloud.isFull) {
                LabeledContent("雲端紀錄") {
                    Text(CloudRecordsText.status(cloud)).multilineTextAlignment(.trailing)
                }
            }
            CloudStuckRow(cloud: cloud)
            // 打開之後方案降回沒有空間的：新的不再上傳，雲端上的留到哪一天寫出來
            if noPlan {
                HStack(spacing: 10) {
                    Text(CloudRecordsText.noPlan(server.cloudAccount)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    Spacer()
                    Button("升級方案…") { model.openCloudPricing() }
                }
            }
            LocalAudioSetting()
            HStack(spacing: 10) {
                if let web = CloudRecordsText.webURL { Link("在網頁上看", destination: web) }
                Spacer()
                Button("刪除雲端上的紀錄…", role: .destructive) {
                    let count = cloud.usage?.count ?? cloud.counts.synced
                    confirm = ConfirmRequest(id: "cloudDeleteRemote", title: String(localized: "刪除雲端上的紀錄？"),
                                             message: CloudRecordsText.sentences(String(localized: "雲端上的 \(count) 場會議會刪掉，其他裝置不再同步、網頁上也看不到。這台電腦的會議不會刪。"),
                                                                                 CloudRecordsText.deleteRemoteWarning(cloud)),
                                             confirmTitle: String(localized: "刪除雲端上的紀錄")) {
                        Task {
                            do { try await cloud.deleteRemote() } catch { model.errorMessage = error.localizedDescription }
                        }
                    }
                }
            }
        }
        Text(CloudRecordsText.explanation(host: server.host))
            .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            .sheet(isPresented: $enabling) { CloudEnableSheet(cloud: .server) }
            .sheet(item: $confirm) { ConfirmSheet(request: $0) }
    }
}

enum CloudRecordsText {
    static func explanation(host: String) -> String {
        EnterpriseServer.named(String(localized: "雲端紀錄：會議（含錄音）會加密存在 \(host)。你在其他電腦登入同一個帳號、或用瀏覽器打開網頁版，就看得到。公司的管理者只看得到你存了幾場、佔多少空間，看不到標題和內容。"),
                               cloud: String(localized: "雲端紀錄：會議（含錄音）會加密存在拾音雲端。你在其他電腦登入同一個帳號、或用瀏覽器打開網頁版，就看得到。"))
    }

    /// 網頁版（R144.7）：公司的伺服器是伺服器網址的 /records；拾音雲端的網頁在官網，網址由帳號資料給（沒給就不顯示）
    @MainActor static var webURL: URL? {
        let server = EnterpriseServer.shared
        return server.kind == .cloud ? server.cloudAccount?.recordsURL : server.savedURL?.appending(path: "records")
    }

    /// 方案沒有雲端紀錄的空間（R144.10）：還沒打開時說這個方案沒有；打開過的說新的不再上傳、雲端上的留到哪一天
    @MainActor static func noPlan(_ account: CloudAccount?) -> String {
        let plan = account?.planName ?? ""
        guard CloudRecords.server.enabled else { return String(localized: "目前的方案（\(plan)）沒有雲端紀錄") }
        if let day = account?.recordsExpiresAt.map(ShareDate.day) {
            return String(localized: "目前的方案（\(plan)）沒有雲端紀錄，新的會議只存在這台電腦。雲端上的紀錄保留到 \(day)，之後會刪除；這台電腦的會議不受影響。")
        }
        return String(localized: "目前的方案（\(plan)）沒有雲端紀錄，新的會議只存在這台電腦。")
    }

    @MainActor static func status(_ cloud: CloudRecords) -> String {
        switch cloud.phase {
        case .syncing(let done, let total): return String(localized: "同步中（\(done)／\(total)）")
        case .full where cloud.usesICloud: return String(localized: "iCloud 的空間不夠，新的會議先留在這台，空出空間後接著同步")
        case .full(_, 0) where EnterpriseServer.shared.kind == .cloud: return String(localized: "目前的方案沒有雲端紀錄，新的會議只存在這台電腦")
        case .full(let used, let quota): return String(localized: "雲端紀錄的空間滿了（\(bytes(used))／\(bytes(quota))），新的會議只存在這台電腦")
        case .failed(let message): return String(localized: "上次沒有同步成功：\(message)")
        case .idle: break
        }
        // 場數照雲端上的（等著上傳的也算在雲端上）；還沒問過伺服器時用這台已同步的
        var parts = [cloud.usage.map { cloud.usesICloud ? String(localized: "iCloud 裡有 \($0.count) 場") : String(localized: "雲端上有 \($0.count) 場") }
                     ?? String(localized: "已同步 \(cloud.counts.synced) 場")]
        if let usage = cloud.usage {
            parts.append(usage.quota.map { "\(bytes(usage.used))／\(bytes($0))" } ?? bytes(usage.used))  // l10n-skip
        }
        if cloud.counts.pending > 0 { parts.append(String(localized: "\(cloud.counts.pending) 場等著上傳")) }
        if let last = cloud.lastSynced { parts.append(when(last)) }
        return parts.joined(separator: "・")  // l10n-skip
    }

    /// 有幾場失敗、其他的都好了（側欄的「N 場沒辦法同步」）：連原因一起寫。整輪失敗、空間滿了的 status 已經寫了
    @MainActor static func stuck(_ cloud: CloudRecords) -> String? {
        if case .failed = cloud.phase { return nil }
        guard cloud.stuckCount > 0, !cloud.isFull else { return nil }
        return cloud.stuckReason.isEmpty ? String(localized: "\(cloud.stuckCount) 場沒辦法同步")
            : String(localized: "\(cloud.stuckCount) 場沒辦法同步：\(cloud.stuckReason)")
    }

    static func bytes(_ value: Int64) -> String { ByteCountFormatter.string(fromByteCount: value, countStyle: .file) }

    /// 把幾句接成一段：中文直接接，英文中間空一格（兩句各自翻譯後再接）
    static func sentences(_ parts: String...) -> String {
        parts.filter { !$0.isEmpty }.joined(separator: MeetingLanguage.interface == .en ? " " : "")
    }

    /// 錄音只在雲端、這個帳號沒登入或同步沒打開（R152）
    static var audioNeedsSignIn: String { String(localized: "錄音在雲端，登入同一個帳號、打開同步才能下載") }

    /// 錄音只在雲端的會議估計有多大（R152.1）：照長度和聲道算，同雲端的 AAC（單聲道一小時約 14 MB、雙聲道約 29 MB，design §117.3）
    @MainActor static func offloadedBytes(_ ids: [Int64], model: AppModel) -> Int64 {
        let set = Set(ids)
        return model.meetings.filter { set.contains($0.id) }.reduce(Int64(0)) { total, row in
            total + Int64(row.meeting.durationSeconds ?? 0) * (row.meeting.channels == "both" ? 29_000_000 : 14_000_000) / 3600
        }
    }

    /// 刪除雲端上的會議前（R152.6）：這一邊有錄音只在雲端的會議時多一句
    @MainActor static func deleteRemoteWarning(_ cloud: CloudRecords) -> String {
        let count = cloud.offloadedIds.count
        let others = String(localized: "其他電腦只留在雲端的錄音也會一起刪除。")
        guard count > 0 else { return others }
        return sentences(String(localized: "這台電腦有 \(count) 場的錄音只在雲端，刪除後就沒有了；要留著請先在「只在雲端的錄音」那一列按「全部下載」。"), others)
    }

    static func when(_ date: Date) -> String {
        Date().timeIntervalSince(date) < 60 ? String(localized: "剛剛")
            : RelativeDateTimeFormatter().localizedString(for: date, relativeTo: Date())
    }
}

/// 設定的「狀態」下面：有幾場沒辦法同步、為什麼、重試（R144.5；雲端紀錄、iCloud 共用）
struct CloudStuckRow: View {
    let cloud: CloudRecords

    var body: some View {
        if let text = CloudRecordsText.stuck(cloud) {
            HStack(spacing: 10) {
                Text(text).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                Spacer()
                Button("重試") { cloud.retrySkipped() }
            }
        }
    }
}

/// 第一次打開（R144.1）：說明存什麼、存在哪裡、誰看得到；這台現有的會議要不要也存上去
struct CloudEnableSheet: View {
    @Environment(\.dismiss) private var dismiss
    @State private var existing: (count: Int, bytes: Int64) = (0, 0)
    /// 打開哪一個（雲端紀錄、iCloud）
    let cloud: CloudRecords
    /// 按了取消（iCloud 同步：關回去）
    var onCancel: () -> Void = {}
    /// 打開了（共用資料夾：回到共用的視窗、把移進去的幾場存上去，design §126.2）
    var onEnabled: () -> Void = {}

    var body: some View {
        VStack(alignment: .leading, spacing: 22) {
            if cloud.usesICloud {
                // iCloud 同步（R147.1）
                SheetHeader(title: String(localized: "把會議放進 iCloud？"), subtitle: ICloudSyncSettings.explanation)
            } else {
                SheetHeader(title: String(localized: "把會議存到雲端？"), subtitle: CloudRecordsText.explanation(host: EnterpriseServer.shared.host))
            }
            if existing.count > 0 {
                Text("這台電腦現有 \(existing.count) 場會議（錄音壓縮後約 \(CloudRecordsText.bytes(existing.bytes))）。要一起存上去，還是只存之後的會議？")
                    .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 10) {
                Spacer()
                Button("取消") {
                    dismiss()
                    onCancel()
                }
                    .buttonStyle(SheetPillButtonStyle(.secondary))
                    .keyboardShortcut(.cancelAction)
                if existing.count > 0 {
                    Button("只存之後的") {
                        dismiss()
                        cloud.enable(all: false)
                        onEnabled()
                    }
                    .buttonStyle(SheetPillButtonStyle(.secondary))
                }
                // 「打開」這裡是打開同步（英文 Turn On，跟打開檔案的 Open 分開）
                Button(existing.count > 0 ? String(localized: "全部存上去") : MeetingLanguage.ui(zh: "打開", en: "Turn On")) {
                    dismiss()
                    cloud.enable(all: true)
                    onEnabled()
                }
                .buttonStyle(SheetPillButtonStyle(.primary))
                .keyboardShortcut(.defaultAction)
            }
        }
        .sheetChrome()
        .onAppear { existing = cloud.unassignedSummary() }
    }
}

/// 會議頁播放條的位置：這場的錄音還在從 iCloud、雲端紀錄下載（design §117.3、§124.3；2026-12-02 使用者問「介面上會提示嗎？」）
struct CloudAudioDownloading: View {
    let cloud: CloudRecords
    let meetingId: Int64

    var body: some View {
        CloudAudioProgress(cloud: cloud, meetingId: meetingId)
            .font(.callout)
            .frame(maxWidth: .infinity)
            .padding(.vertical, 12)
    }
}

/// 分享、匯出的視窗裡「錄音」是灰的時候寫原因（R152.3、design §117.4）：只在雲端的可以先下載；正在下載的（按了下載、別台剪過的新錄音）
/// 寫下載中，好了「錄音」就能選。不是目前這場、錄音能用的不顯示
struct CloudAudioHint: View {
    @Environment(AppModel.self) private var model
    let meetingId: Int64?
    let reason: String
    var font = Font.callout

    var body: some View {
        if let meetingId, let detail = model.detail, detail.meeting.id == meetingId, detail.audioInCloud || detail.audioOutdated {
            Group {
                if let cloud = CloudRecords.downloadingAudio(meetingId) {
                    CloudAudioProgress(cloud: cloud, meetingId: meetingId)
                } else if CloudRecords.anyStatus(meetingId).isEmpty {
                    Text(CloudRecordsText.audioNeedsSignIn).foregroundStyle(.secondary)   // 沒登入、同步沒打開：按了也下載不到
                } else {
                    HStack(spacing: 8) {
                        Text(reason).foregroundStyle(.secondary)
                        Button("下載") { model.downloadCloudAudio([meetingId]) }.controlSize(.small)
                    }
                }
            }
            .font(font)
        }
    }
}

/// 錄音下載中的一行：會議頁播放條的位置、分享和匯出的視窗共用
private struct CloudAudioProgress: View {
    let cloud: CloudRecords
    let meetingId: Int64

    /// 現在下載不了的原因：連不上（離線、伺服器出錯）、這場下載失敗、這台電腦的問題（磁碟滿了）；正在下載是 nil
    private var problem: String? {
        if case .failed = cloud.phase, cloud.stopped != .uploads {
            return cloud.stopped == .computer ? String(localized: "錄音下載失敗") : String(localized: "要連上網路才能下載錄音")
        }
        return cloud.audioFailed(meetingId) ? String(localized: "錄音下載失敗") : nil
    }

    var body: some View {
        HStack(spacing: 8) {
            if let problem {
                // 不要一直轉圈（R152.4）
                Image(systemName: "exclamationmark.icloud").foregroundStyle(.secondary)
                Text(problem).foregroundStyle(.secondary)
                Button("再試一次") { cloud.retrySkipped() }
            } else {
                ProgressView().controlSize(.small)
                Text(cloud.usesICloud ? String(localized: "正在從 iCloud 下載錄音…") : String(localized: "正在從雲端下載錄音…"))
                    .foregroundStyle(.secondary)
            }
        }
    }
}

/// 會議頁播放條的位置：這台沒有留錄音、在雲端（R152、design §127）。按「下載」拉回來（下載中換成 CloudAudioDownloading）
struct CloudAudioOffloaded: View {
    @Environment(AppModel.self) private var model
    let meetingId: Int64

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: "icloud").foregroundStyle(.secondary)
            if CloudRecords.anyStatus(meetingId).isEmpty {
                Text(CloudRecordsText.audioNeedsSignIn).foregroundStyle(.secondary)
            } else {
                Text("錄音在雲端，這台電腦沒有留").foregroundStyle(.secondary)
                Button("下載") { model.downloadCloudAudio([meetingId]) }
            }
        }
        .font(.callout)
        .frame(maxWidth: .infinity)
        .padding(.vertical, 12)
    }
}

/// 帳號頁雲端紀錄、iCloud 同步那一段：「這台電腦只留最近的錄音」（R152.1）。兩段是同一個設定
struct LocalAudioSetting: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.localAudioDaysKey) private var days = 0

    /// 一列一個控制項（設定頁的 Form 裡每一列各自畫）
    @ViewBuilder var body: some View {
        Toggle("這台電腦只留最近的錄音", isOn: Binding(get: { days > 0 }, set: { on in change(on ? 30 : 0) }))
        if days > 0 {
            Picker("只留最近", selection: Binding(get: { days }, set: change)) {
                Text("7 天").tag(7)
                Text("30 天").tag(30)
                Text("90 天").tag(90)
            }
        }
        let offloaded = Array(Set(CloudRecords.all.flatMap(\.offloadedIds)))
        if !offloaded.isEmpty {
            LabeledContent("只在雲端的錄音") {
                HStack(spacing: 10) {
                    Text("\(offloaded.count) 場，這台省了約 \(CloudRecordsText.bytes(CloudRecordsText.offloadedBytes(offloaded, model: model)))")
                    Button("全部下載") { model.downloadCloudAudio(offloaded) }
                }
            }
        }
        // 公司有規定錄音保留幾天時才提（R152.5）；拾音雲端、iCloud 的個人使用者沒有
        let company = CompanyPolicy.account?.deviceRetention?.audioDays != nil ? String(localized: "公司規定的錄音保留到期時，雲端的錄音一樣會刪除。") : ""
        Text(CloudRecordsText.sentences(String(localized: "已經存到雲端的錄音，超過這個天數、也這麼久沒聽的，這台電腦就不留了；逐字稿和會議紀錄照樣留著，要聽時再從雲端下載。"), company))
            .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }

    private func change(_ value: Int) {
        days = value
        // 打開、改短了馬上跑一次；關掉不會自動下載回來（要聽時照樣下載，design §127）
        if value > 0 { model.offloadLocalAudio() }
    }
}

/// 側欄最下面（同「正在匯入 N 個檔案…」的位置）：同步中、沒同步成功、空間滿了才出現；iCloud、雲端紀錄各一行（design §124.7）
struct CloudSyncStatus: View {
    var body: some View {
        let both = CloudRecords.icloud.enabled && CloudRecords.server.enabled
        ForEach([CloudRecords.icloud, CloudRecords.server].filter(\.enabled), id: \.channel) { cloud in
            CloudChannelStatus(cloud: cloud, labeled: both)
        }
    }
}

private struct CloudChannelStatus: View {
    @Environment(\.openWindow) private var openWindow
    let cloud: CloudRecords
    /// 兩個都開著：前面寫是哪一邊
    let labeled: Bool

    var body: some View {
        Group {
            switch cloud.phase {
            case .syncing(let done, let total):
                HStack(spacing: 8) {
                    ProgressView().controlSize(.small)
                    Text(labeledText(String(localized: "同步中（\(done)／\(total)）"))).foregroundStyle(.secondary)
                    Spacer()
                }
            case .full(_, let quota):
                // 拾音雲端的方案沒有空間（上限 0，R144.10）不是「滿了」
                row(icon: "exclamationmark.icloud",
                    text: cloud.usesICloud ? String(localized: "iCloud 的空間不夠")
                        : quota == 0 && EnterpriseServer.shared.kind == .cloud ? String(localized: "目前的方案沒有雲端紀錄") : String(localized: "雲端紀錄的空間滿了"),
                    action: String(localized: "管理…")) {
                    openWindow.settings(.enterprise)
                }
            case .failed:
                row(icon: "exclamationmark.icloud",
                    text: cloud.usesICloud ? String(localized: "iCloud 沒有同步成功") : String(localized: "雲端紀錄沒有同步成功"),
                    action: String(localized: "重試")) {
                    Task { await cloud.sync() }
                }
            case .idle:
                if cloud.stuckCount > 0 {
                    // 有幾場失敗、其他的都好了（伺服器上的檔案壞了、封包打不開、錄音轉不了，design §117.3）
                    row(icon: "exclamationmark.icloud", text: labeledText(String(localized: "\(cloud.stuckCount) 場沒辦法同步")),
                        action: String(localized: "重試")) { cloud.retrySkipped() }
                }
            }
        }
        .font(.callout)
        .padding(.horizontal, 14)
        .padding(.top, 8)
    }

    /// 兩個都開著時前面加「iCloud：」「雲端紀錄：」
    private func labeledText(_ text: String) -> String {
        guard labeled else { return text }
        return (cloud.usesICloud ? String(localized: "iCloud：") : String(localized: "雲端紀錄：")) + text  // l10n-skip
    }

    /// 訊息最多兩行、右邊的按鈕照自己的寬度（英文、側欄最窄時一行放不下：「Your plan doesn't incl…」看不出在說什麼，design §22.2）
    private func row(icon: String, text: String, action: String, perform: @escaping () -> Void) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Image(systemName: icon)
            Text(text).lineLimit(2).multilineTextAlignment(.leading)
            Spacer(minLength: 4)
            Button(action, action: perform).buttonStyle(.borderless).fixedSize()
        }
        .foregroundStyle(.secondary)
    }
}

/// 編輯器開著時，別台的版本先不套用（design §117.3）：開著的時候登記、關掉或畫面消失時取消
private struct CloudEditingHold: ViewModifier {
    let meetingId: Int64
    let active: Bool
    @State private var token = UUID()

    func body(content: Content) -> some View {
        content
            .onChange(of: active, initial: true) { _, on in CloudRecords.all.forEach { $0.setEditing(token, on ? meetingId : nil) } }
            .onDisappear { CloudRecords.all.forEach { $0.setEditing(token, nil) } }
    }
}

extension View {
    func holdsCloudUpdates(_ meetingId: Int64, while active: Bool) -> some View { modifier(CloudEditingHold(meetingId: meetingId, active: active)) }
}

/// 會議頁第二列的雲朵（design §117.5）：已同步、等著上傳；兩邊都開著時看比較要緊的那邊（等著上傳 > 已同步，design §124.7）；
/// 點了是這場的雲端動作（同「⋯」的那幾項）
struct CloudMeetingBadge: View {
    @Environment(AppModel.self) private var model
    let meetingId: Int64

    var body: some View {
        let statuses = CloudRecords.anyStatus(meetingId).filter { $0.synced || $0.dirty != 0 }
        if let cloud = statuses.max(by: { Self.rank($0) < Self.rank($1) }) {
            let (icon, help) = Self.look(cloud, icloudOnly: !CloudRecords.server.enabled)
            FloatingMenuDropdown(name: help, chevron: false, help: help, entries: { model.cloudMenuEntries(meetingId) }) {
                Image(systemName: icon)
            }
            .accessibilityLabel(Text(help))
        }
    }

    private static func rank(_ cloud: AppDatabase.CloudMeeting) -> Int {
        cloud.dirty != 0 || cloud.revision == nil ? 1 : 0
    }

    static func look(_ cloud: AppDatabase.CloudMeeting, icloudOnly: Bool = false) -> (String, String) {
        if cloud.dirty != 0 || cloud.revision == nil {
            return ("icloud.and.arrow.up", icloudOnly ? String(localized: "等著放進 iCloud") : String(localized: "等著存到雲端"))
        }
        return ("icloud", icloudOnly ? String(localized: "已放進 iCloud") : String(localized: "已存到雲端"))
    }
}

extension AppModel {
    /// 會議的「⋯」、右鍵、會議頁的雲朵：存到雲端／不再同步這場（雲端紀錄或 iCloud 打開時才有；兩個都開著時對兩邊，design §124.7）
    func cloudMenuEntries(_ id: Int64) -> [MenuEntry] {
        let open = CloudRecords.all.filter(\.enabled)
        guard !open.isEmpty, !(recorder.isRecording && recorder.meetingId == id) else { return [] }
        let icloudOnly = !CloudRecords.server.enabled
        // status 只有算這個帳號的會議（記憶體裡的，不查資料庫）
        var entries: [MenuEntry] = []
        let missing = open.filter { cloud in cloud.status(id).map { !($0.synced || $0.dirty != 0) } ?? true }
        if !missing.isEmpty {
            // 不在（某一邊的）雲端上：還沒決定的（只存之後的）、不再同步的、那一邊整個清掉的
            entries.append(.action(icloudOnly ? String(localized: "放進 iCloud") : String(localized: "存到雲端"), icon: "icloud.and.arrow.up") {
                missing.forEach { $0.add(id) }
            })
        }
        if missing.count < open.count {
            entries.append(.action(String(localized: "不再同步這場…"), icon: "icloud.slash") {
                if !CloudRecords.excludeBlocked(id, model: self) { self.confirmation = .cloudExclude(id) }
            })
        }
        return entries
    }
}
