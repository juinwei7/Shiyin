import SwiftUI

/// 分享視窗（R125.2～R125.4、R125.11、design §99.4；彈窗的樣子照 §80）：
/// 沒有伺服器的分享時是「用 email 寄出」；還沒分享時是名單、連結、期限、要帶的內容；分享了之後是名單的狀態、連結、期限、更新、停止。
/// 有伺服器時左下的「用 email 寄出…」換到 email 那一頁
struct ShareSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let meetingId: Int64

    init(meetingId: Int64, startWithEmail: Bool = false) {
        self.meetingId = meetingId
        _emailPage = State(initialValue: startWithEmail)
    }

    @State private var emails: [String] = []
    @State private var draft = ""
    @State private var withLink = false
    @State private var access = "company"
    /// 密碼連結的密碼（R137.1）：只在這個視窗，不存
    @State private var password = ""
    /// 已分享的連結要換成密碼連結、改密碼時打開密碼欄位
    @State private var editingPassword = false
    @State private var viewOnly = false
    @State private var days: Int? = 30
    @State private var contents = EnterpriseShares.Contents()
    @State private var loaded = false
    @State private var emailPage: Bool
    @State private var emailItems = EmailAttachment.saved
    /// 正在做附件（關掉視窗時一起取消）
    @State private var emailing = false
    /// 這個視窗正在建立分享（打包、上傳）：關掉就取消，不會關了還在分享
    @State private var creating = false
    /// 正在建立連結
    @State private var linking = false
    /// 剛拷貝了連結：按鈕寫「已拷貝」一下（主視窗的提示被這個彈窗蓋住）
    @State private var copied = false
    /// 打開時算一次：有沒有會議紀錄、.shiyin 那一項的字（錄音的大小）
    @State private var hasNotes = true
    @State private var packageLabel = String(localized: "整場會議（.shiyin，對方有拾音才能匯入）")

    /// 不是目前這場時，打開時讀一次存起來（R160.13：不要每次重畫都查資料庫）
    @State private var loadedMeeting: Meeting?
    private var meeting: Meeting? { model.detail?.meeting.id == meetingId ? model.detail?.meeting : loadedMeeting }
    /// 別台剪過、新的錄音還沒下載好（design §117.4）：這台的是舊的那一份，不能帶。目前這場下載好就更新，其他場打開時讀一次
    @State private var loadedOutdated = false
    private var hasAudio: Bool {
        meeting?.hasAudio == true && !(model.detail?.meeting.id == meetingId ? model.detail?.audioOutdated == true : loadedOutdated)
    }
    private var detail: EnterpriseShares.Detail? { model.shareDetails[meetingId] }
    /// 分享過、讀不到狀態（R160.25）
    /// 這次還在讀時不拿上一次的失敗當結果
    private var unread: Bool { loaded && detail == nil && model.unreadShares.contains(meetingId) }
    @State private var retrying = false

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            SheetHeader(title: String(localized: "分享「\(meeting?.displayTitle ?? "")」"), subtitle: subtitle)
            if showsEmail {
                emailView
            } else if let detail {
                sharedView(detail)
            } else if unread {
                unreadView
            } else if loaded {
                newShareView
            } else {
                ProgressView().frame(maxWidth: .infinity)
            }
            if model.shareBusy, model.shareBusyMeeting != meetingId {
                // 傳的是別場（按了「更新內容」就關掉、又打開這一場）：說現在為什麼不能分享，不給那一場的「取消」
                Text("正在傳另一場會議，等它完成再試一次").font(.callout).foregroundStyle(.secondary)
            } else if model.shareBusy, let progress = model.shareProgress {
                HStack(spacing: 10) {
                    ProgressView(value: progress).frame(maxWidth: .infinity)
                    Text("\(Int(progress * 100))%").font(.caption).monospacedDigit().foregroundStyle(.secondary)
                    Button("取消") { model.shareTask?.cancel() }.buttonStyle(.link)
                }
            }
            footer
        }
        .sheetChrome()
        .frame(width: 520)
        // 第一次分享還在上傳時關掉（取消、✕、Esc）：不分享了。分享好之後的「更新內容」關掉視窗照樣傳完
        .onDisappear { if emailing || (creating && detail == nil) { model.shareTask?.cancel() } }
        .task {
            if model.detail?.meeting.id != meetingId {
                loadedMeeting = try? model.db.meeting(meetingId)
                loadedOutdated = model.audioOutdated(meetingId)
            }
            hasNotes = meeting?.notes?.isEmpty == false
            packageLabel = Self.packageLabel(hasAudio ? meeting : nil)
            if let max = model.sharing?.maxDays { days = min(30, max) }
            if let first = model.sharing?.allowedAccess.first { access = first }
            await model.loadShareDetail(meetingId)
            loaded = true
        }
    }

    /// 第一次透過伺服器分享的說明（R160.1：拾音樣式的確認，疊在分享彈窗上）
    private func confirmShareNotice() {
        AppDialog.present(ConfirmRequest(
            id: "shareNotice", title: EnterpriseServer.named(String(localized: "透過公司的伺服器分享？"), cloud: String(localized: "透過拾音雲端分享？")),
            message: EnterpriseServer.named(String(localized: "這場會議會存在 \(EnterpriseServer.shared.host)（公司的伺服器），直到你停止分享或到期。收到的人匯入後是他自己的一份，停止分享不會刪掉別人已經匯入的。"),
                                            cloud: String(localized: "這場會議會存在拾音雲端，直到你停止分享或到期。收到的人匯入後是他自己的一份，停止分享不會刪掉別人已經匯入的。")),
            confirmTitle: String(localized: "分享"), destructive: false) {
            UserDefaults.standard.set(true, forKey: AppSettings.shareNoticeShown)
            share()
        })
    }

    private func confirmStopSharing() {
        AppDialog.present(ConfirmRequest(
            id: "stopSharing", title: String(localized: "停止分享這場會議？"),
            message: EnterpriseServer.named(String(localized: "公司的伺服器會刪掉這場，名單上的人和連結都打不開；別人已經匯入的那份不受影響。"),
                                            cloud: String(localized: "拾音雲端會刪掉這場，名單上的人和連結都打不開；別人已經匯入的那份不受影響。")),
            confirmTitle: String(localized: "停止分享")) { [model, meetingId] in Task { await model.stopSharing(meetingId) } })
    }

    /// 停止之後再建立是另一個網址，已經傳出去的連結救不回來：先確認（R160.4）
    private func confirmStopLink() {
        AppDialog.present(ConfirmRequest(
            id: "stopShareLink", title: String(localized: "停止這個連結？"),
            message: String(localized: "已經拿到連結的人都會打不開；之後再建立連結，網址會不一樣。名單上的人不受影響。"),
            confirmTitle: String(localized: "停止連結")) { [model, meetingId] in Task { await model.setShareLink(meetingId, access: nil) } })
    }

    private var subtitle: String {
        guard model.sharing != nil else {
            return CloudService.isAvailable && EnterpriseServer.shared.kind != .company ? String(localized: "登入拾音雲端或公司的伺服器後，也可以直接傳給同事或建立連結。")
                : String(localized: "登入企業伺服器、公司有開分享時，也可以直接傳給同事或建立連結。")
        }
        return EnterpriseServer.named(String(localized: "透過 \(EnterpriseServer.shared.host)（公司的伺服器）分享，收到的人匯入成自己的一份。"),
                                      cloud: String(localized: "透過拾音雲端分享，收到的人匯入成自己的一份。"))
    }

    // MARK: 用 email 寄出（R125.11）

    private var showsEmail: Bool { model.sharing == nil || emailPage }
    private func available(_ item: EmailAttachment) -> Bool { !item.needsNotes || hasNotes }
    private var chosenAttachments: Set<EmailAttachment> { emailItems.filter(available) }

    @ViewBuilder private var emailView: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("用 email 寄出").font(.callout).foregroundStyle(.secondary)
            Text(EnterpriseServer.named(String(localized: "拾音做好附件、打開你的郵件 app 的新郵件，收件人自己填、自己按寄出；不經過公司的伺服器。"),
                                        cloud: String(localized: "拾音做好附件、打開你的郵件 app 的新郵件，收件人自己填、自己按寄出；不經過拾音雲端。")))
                .font(.caption).foregroundStyle(.tertiary).fixedSize(horizontal: false, vertical: true)
            ForEach(EmailAttachment.allCases) { item in
                Toggle(item == .pdf ? String(localized: "會議紀錄（PDF）") : item == .docx ? String(localized: "會議紀錄（Word）") : packageLabel, isOn: Binding(
                    get: { emailItems.contains(item) && available(item) },
                    set: { on in
                        if on { emailItems.insert(item) } else { emailItems.remove(item) }
                        EmailAttachment.saved = emailItems
                    }))
                    .toggleStyle(.checkbox).disabled(!available(item))
            }
            if !hasNotes { Text("這場還沒有會議紀錄").font(.caption).foregroundStyle(.secondary) }
        }
        Button("存成檔案或用其他方式分享…") {
            dismiss()
            model.exportInitialItem = .package
            model.openExportSheet(meetingId)
        }
        .buttonStyle(.link)
    }

    private static func packageLabel(_ meeting: Meeting?) -> String {
        guard let meeting, meeting.hasAudio,
              let size = (try? FileManager.default.attributesOfItem(atPath: meeting.audioURL.path))?[.size] as? NSNumber
        else { return String(localized: "整場會議（.shiyin，對方有拾音才能匯入）") }
        return String(localized: "整場會議（.shiyin，約 \(ByteCountFormatter.string(fromByteCount: size.int64Value, countStyle: .file))，對方有拾音才能匯入）")
    }

    private func writeEmail() {
        let items = chosenAttachments
        emailing = true
        model.shareTask = Task {
            let opened = await model.emailShare(meetingId, items: items)
            emailing = false
            if opened { dismiss() }
        }
    }

    /// 分享過、讀不到狀態（R160.25）：說清楚，不給「分享」（再分享一份，原本那份就看不到、停不掉了）
    private var unreadView: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("已經分享了，但現在讀不到名單和連結，請確認網路後再試。").fixedSize(horizontal: false, vertical: true)
            Button("再試一次") {
                retrying = true
                Task {
                    await model.loadShareDetail(meetingId)
                    retrying = false
                }
            }
            .buttonStyle(SheetPillButtonStyle(.secondary)).disabled(retrying)
        }
    }

    // MARK: 還沒分享

    @ViewBuilder private var newShareView: some View {
        recipientsInput
        // 伺服器沒有允許任何連結權限時不能建連結（R137.3）
        if canLink {
        VStack(alignment: .leading, spacing: 8) {
            Toggle("同時建立連結", isOn: $withLink).toggleStyle(.checkbox)
            if withLink {
                accessPicker($access)
                if access == "password" { SharePasswordField(password: $password) }
            }
        }
        }
        expiryPicker($days)
        VStack(alignment: .leading, spacing: 6) {
            Text("要帶的內容").font(.callout).foregroundStyle(.secondary)
            Text("會議資訊、逐字稿、說話者名字、會議紀錄、重點標記一定會帶。").font(.caption).foregroundStyle(.tertiary)
            Toggle(audioLabel, isOn: hasAudio ? $contents.audio : .constant(false)).toggleStyle(.checkbox).disabled(!hasAudio)
            CloudAudioHint(meetingId: meetingId, reason: String(localized: "這場的錄音在雲端，下載回來才能一起分享錄音"), font: .caption)
            Toggle("我的筆記", isOn: $contents.userNotes).toggleStyle(.checkbox)
            Toggle("參考文件和會議中的畫面", isOn: $contents.documents).toggleStyle(.checkbox)
        }
        if model.sharing?.supportsViewOnly == true { viewOnlyToggle($viewOnly) }
    }

    /// 只能看，不能下載或匯入（R137.2）
    private func viewOnlyToggle(_ value: Binding<Bool>) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Toggle("只能看，不能下載或匯入", isOn: value).toggleStyle(.checkbox)
            Text("網頁上可以看紀錄、逐字稿、聽錄音，但不能下載 .shiyin 或匯入拾音。").font(.caption).foregroundStyle(.tertiary)
        }
    }

    private var canLink: Bool { !(model.sharing?.allowedAccess.isEmpty ?? true) }

    /// 這次要不要等密碼：選了「知道連結和密碼的人」而且密碼還不夠長
    private var passwordMissing: Bool { withLink && access == "password" && !EnterpriseShares.validPassword(password) }

    private var audioLabel: String {
        guard let meeting, hasAudio,
              let size = (try? FileManager.default.attributesOfItem(atPath: meeting.audioURL.path))?[.size] as? NSNumber else { return String(localized: "錄音") }
        return String(localized: "錄音（\(ByteCountFormatter.string(fromByteCount: size.int64Value, countStyle: .file))）")
    }

    /// 信箱：打字時從員工名單補完，Return 或逗號變成一顆，可以刪（同共用資料夾的彈窗）
    private var recipientsInput: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("傳給同事").font(.callout).foregroundStyle(.secondary)
            ColleagueEmailsField(emails: $emails, draft: $draft, exclude: detail?.recipients.map(\.email) ?? [], focusOnAppear: detail == nil) {
                // 輸入框空著時按 Return：主要按鈕
                if detail == nil { startSharing() } else { addRecipients() }
            }
        }
    }

    /// 還沒變成一顆的字裡有不像信箱的（只打了名字）：不能當成沒看到就送出去
    private var unfinishedName: String? {
        let text = draft.trimmingCharacters(in: .whitespacesAndNewlines)
        return text.isEmpty || text.split(whereSeparator: { ",，;；\n ".contains($0) }).allSatisfy { $0.contains("@") } ? nil : text   // l10n-skip
    }
    private var hasRecipients: Bool { !emails.isEmpty || !draft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }

    /// 「分享」不能按的原因（R160.7）
    private var shareBlocked: String? {
        if let unfinishedName { return String(localized: "「\(unfinishedName)」不是信箱：從名單選，或打完整的信箱") }
        // 公司的伺服器沒開放連結時沒有那個勾選
        if !hasRecipients && !withLink { return canLink ? String(localized: "先填同事的信箱，或勾選「同時建立連結」") : String(localized: "先填同事的信箱") }
        if passwordMissing { return String(localized: "連結的密碼要 4 個字以上") }
        return nil
    }

    private func startSharing() {
        guard shareBlocked == nil, loaded, !unread, !model.shareBusy else { return }
        ColleagueEmailsField.take(&draft, into: &emails)
        if UserDefaults.standard.bool(forKey: AppSettings.shareNoticeShown) { share() } else { confirmShareNotice() }
    }

    private func addRecipients() {
        guard unfinishedName == nil else { return }
        ColleagueEmailsField.take(&draft, into: &emails)
        guard !emails.isEmpty else { return }
        let added = emails
        emails = []
        Task {
            let back = await model.addShareRecipients(meetingId, emails: added)
            emails = back + emails.filter { !back.contains($0) }
        }
    }

    /// 誰打得開（R137.3）：照伺服器允許的。自己畫的選單、選到的打勾（R160.15）
    private func accessPicker(_ value: Binding<String>) -> some View {
        let allowed = model.sharing?.allowedAccess ?? ["company"]
        let options = (allowed.contains(value.wrappedValue) ? allowed : allowed + [value.wrappedValue]).map { ($0, EnterpriseShares.accessLabel($0)) }
        return labeledMenu(String(localized: "誰打得開"), current: EnterpriseShares.accessLabel(value.wrappedValue)) {
            MenuEntry.choices(options, selected: value.wrappedValue) { value.wrappedValue = $0 }
        }
    }

    private func expiryPicker(_ value: Binding<Int?>) -> some View {
        let max = model.sharing?.maxDays
        var options: [(value: Int?, title: String)] = [7, 30].filter { max == nil || $0 <= max! }.map { (Optional($0), String(localized: "\($0) 天")) }
        if let max, max != 7, max != 30 { options.append((Optional(max), String(localized: "\(max) 天"))) }
        if max == nil { options.append((nil, String(localized: "不限"))) }
        return labeledMenu(String(localized: "有效期限"), current: options.first { $0.value == value.wrappedValue }?.title ?? "") {
            MenuEntry.choices(options, selected: value.wrappedValue) { value.wrappedValue = $0 }
        }
    }

    /// 「標籤：目前的值 ⌄」（取代 Picker(.menu)，R160.15）
    private func labeledMenu(_ label: String, current: String, entries: @escaping () -> [MenuEntry]) -> some View {
        HStack(spacing: 8) {
            Text(label).fixedSize()   // 旁邊的選單字長時（知道連結和密碼的人）不要被擠成兩行
            FloatingMenuDropdown(current, name: label, bordered: true, entries: entries)
        }
    }

    // MARK: 分享了之後

    @ViewBuilder private func sharedView(_ detail: EnterpriseShares.Detail) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(detail.recipients.isEmpty ? String(localized: "還沒有傳給任何人") : String(localized: "已傳給 \(detail.recipients.count) 人"))
                .font(.callout).foregroundStyle(.secondary)
            ForEach(detail.recipients) { r in
                HStack {
                    VStack(alignment: .leading, spacing: 1) {
                        Text(r.name.flatMap { $0.isEmpty ? nil : $0 } ?? r.email)
                        if r.name?.isEmpty == false { Text(r.email).font(.caption).foregroundStyle(.secondary) }
                    }
                    Spacer()
                    Text(r.importedAt != nil ? String(localized: "已匯入") : r.openedAt != nil ? String(localized: "已打開") : String(localized: "還沒打開"))
                        .font(.caption).foregroundStyle(.secondary)
                    Button { Task { await model.removeShareRecipient(meetingId, email: r.email) } } label: { Image(systemName: "xmark.circle") }
                        .buttonStyle(.borderless).help("從名單移除 \(r.email)")
                }
            }
        }
        recipientsInput
        if hasRecipients {
            Button("加入名單") { addRecipients() }
                .disabled(unfinishedName != nil)
                .help(unfinishedName == nil ? "" : shareBlocked ?? "")
        }
        Divider()
        if let link = detail.link {
            VStack(alignment: .leading, spacing: 6) {
                Text("連結").font(.callout).foregroundStyle(.secondary)
                HStack {
                    Text(link.url).font(.callout.monospaced()).textSelection(.enabled).lineLimit(1).truncationMode(.middle)
                    Spacer()
                    Button(copied ? "已拷貝" : "拷貝") {
                        model.copyText(link.url)
                        copied = true
                        Task { try? await Task.sleep(for: .seconds(1.5)); copied = false }
                    }
                }
                HStack {
                    accessPicker(Binding(get: { editingPassword && link.access != "password" ? "password" : link.access }, set: { value in
                        // 換成密碼連結要先設密碼（R137.1）：打開密碼欄位，按「儲存」才送
                        if value == "password" && link.access != "password" { password = ""; editingPassword = true; return }
                        editingPassword = false
                        Task { await model.setShareLink(meetingId, access: value) }
                    }))
                    Spacer()
                    Button("停止連結…") { confirmStopLink() }.buttonStyle(.link)
                }
                if link.access == "password" && !editingPassword {
                    HStack(spacing: 8) {
                        Label("已設密碼", systemImage: "lock").font(.callout).foregroundStyle(.secondary)
                        Button("改密碼…") { password = ""; editingPassword = true }.buttonStyle(.link)
                    }
                }
                if editingPassword {
                    HStack(spacing: 8) {
                        SharePasswordField(password: $password)
                        Button("儲存") {
                            let value = password
                            editingPassword = false
                            Task { await model.setShareLink(meetingId, access: "password", password: value) }
                        }
                        .buttonStyle(SheetPillButtonStyle(.primary, compact: true))
                        .disabled(!EnterpriseShares.validPassword(password))
                        Button("取消") { editingPassword = false }.buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                    }
                    Text("密碼不會存在這台 Mac，記得另外告訴收到的人；忘記了可以改一個新的。").font(.caption).foregroundStyle(.tertiary)
                }
            }
        } else if canLink {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    accessPicker($access)
                    Button("建立連結") {
                        linking = true   // 建好換成連結那一段之前，連按兩下不要送兩次
                        Task {
                            await model.setShareLink(meetingId, access: access, password: access == "password" ? password : nil)
                            linking = false
                        }
                    }
                    .disabled(linking || access == "password" && !EnterpriseShares.validPassword(password))
                }
                if access == "password" { SharePasswordField(password: $password) }
            }
        }
        if model.sharing?.supportsViewOnly == true {
            viewOnlyToggle(Binding(get: { detail.viewOnly }, set: { on in Task { await model.setShareViewOnly(meetingId, on) } }))
        }
        HStack {
            Text(detail.expiresAt.map { String(localized: "到期：\(ShareDate.day($0))") } ?? String(localized: "不限期")).font(.callout).foregroundStyle(.secondary)
            Spacer()
            // 自己畫的選單（R160.15）
            FloatingMenuDropdown(String(localized: "改期限")) { [model, meetingId] in
                let max = model.sharing?.maxDays
                var days: [Int?] = [7, 30].filter { max == nil || $0 <= max! }.map { Optional($0) }
                if let max, max != 7, max != 30 { days.append(max) }
                if max == nil { days.append(nil) }
                return days.map { n in
                    .action(n.map { String(localized: "從今天起 \($0) 天") } ?? String(localized: "不限期")) {
                        Task { await model.setShareExpiry(meetingId, days: n) }
                    }
                }
            }
        }
    }

    // MARK: 按鈕

    @ViewBuilder private var footer: some View {
        if showsEmail { emailFooter } else { shareFooter }
    }

    private var emailFooter: some View {
        HStack(spacing: 10) {
            if model.sharing != nil {
                Button("返回") { emailPage = false }.buttonStyle(.link).disabled(model.shareBusy)
            }
            Spacer()
            Button("取消") {
                if emailing { model.shareTask?.cancel() }
                dismiss()
            }
            .buttonStyle(SheetPillButtonStyle(.secondary))
            .keyboardShortcut(.cancelAction)
            Button("寫 email…") { writeEmail() }
                .buttonStyle(SheetPillButtonStyle(.primary))
                .keyboardShortcut(.defaultAction)
                .disabled(model.shareBusy || chosenAttachments.isEmpty)
        }
    }

    private var shareFooter: some View {
        HStack(spacing: 10) {
            Button("用 email 寄出…") { emailPage = true }
                .buttonStyle(.link)
            if detail != nil || unread, model.sharing != nil {
                Button("停止分享…", role: .destructive) { confirmStopSharing() }
                    .buttonStyle(.plain).foregroundStyle(.red).disabled(model.shareBusy)
            }
            Spacer()
            if detail != nil, model.sharing != nil {
                // 不看 detail.uploading：取消、斷線後伺服器上那半份要隔天才清，再按一次就從頭傳、換掉它
                Button("更新內容") { model.shareTask = Task { await model.updateShareContents(meetingId) } }
                    .buttonStyle(SheetPillButtonStyle(.secondary)).disabled(model.shareBusy)
                    .help("改過會議之後重新上傳（名單、連結不變），收到的人會看到「已更新」")
            }
            Button(detail == nil && !unread && model.sharing != nil ? String(localized: "取消") : String(localized: "完成")) { dismiss() }
                .buttonStyle(SheetPillButtonStyle(.secondary))
                .keyboardShortcut(.cancelAction)
            if detail == nil, !unread, model.sharing != nil {
                Button("分享") { startSharing() }
                    .buttonStyle(SheetPillButtonStyle(.primary))
                    .keyboardShortcut(draft.isEmpty ? .defaultAction : nil)   // 輸入框有字時 Return 是變成一顆
                    .disabled(model.shareBusy || !loaded || shareBlocked != nil)
                    .help(shareBlocked ?? "")
            }
        }
    }

    private func share() {
        let (list, link, secret) = (emails, withLink ? access : nil, password)
        emails = []
        creating = true
        model.shareTask = Task {
            defer { creating = false }
            let back = await model.shareMeeting(meetingId, emails: list, link: link, password: link == "password" ? secret : nil, days: days,
                                                contents: contents, viewOnly: viewOnly)
            emails = back + emails.filter { !back.contains($0) }
        }
    }
}

/// 連結的密碼（R137.1）：眼睛圖示切換顯示、「產生」填一組 8 個字的隨機密碼並顯示出來
struct SharePasswordField: View {
    @Binding var password: String
    @State private var visible = false

    var body: some View {
        HStack(spacing: 8) {
            SheetCompactField(placeholder: String(localized: "密碼（4 個字以上）"), text: $password, secure: !visible)
                .frame(maxWidth: 240)
            Button { visible.toggle() } label: { Image(systemName: visible ? "eye.slash" : "eye") }
                .buttonStyle(.borderless)
                .help(visible ? String(localized: "隱藏密碼") : String(localized: "顯示密碼"))
                .accessibilityLabel(visible ? String(localized: "隱藏密碼") : String(localized: "顯示密碼"))
            Button("產生") {
                password = Self.generate()
                visible = true
            }
            .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
        }
    }

    /// 8 個字，不用容易看錯的字（0／O、1／l）
    static func generate() -> String {
        let letters = Array("abcdefghjkmnpqrstuvwxyz23456789")
        var generator = SystemRandomNumberGenerator()
        return String((0..<8).map { _ in letters.randomElement(using: &generator)! })
    }
}

/// 側欄「與我分享」的一列（R125.5）：標題、分享者、日期；沒匯入過或已更新的有圓點
struct SharedRow: View {
    let item: EnterpriseShares.SharedItem

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: "tray.and.arrow.down").foregroundStyle(.secondary).frame(width: 18)
            VStack(alignment: .leading, spacing: 1) {
                Text(item.title).lineLimit(1)
                // 分享者的名字（沒有名字時是信箱）長的時候截名字、日期留著（原本一整句一起截，日期整個不見，design §22.2）
                HStack(spacing: 0) {
                    Text(item.from.display).lineLimit(1)
                    Text(verbatim: " · \(item.meeting?.meetingDate ?? "")").fixedSize()
                }
                .font(.caption).foregroundStyle(.secondary)
                // VoiceOver 照舊念成一句（分成兩段 Text 之後會變兩個元素）
                .accessibilityElement(children: .combine)
            }
            Spacer(minLength: 4)
            if item.isNew { Circle().fill(Color.celadon).frame(width: 7, height: 7).help(item.importedVersion == nil ? "還沒匯入" : "已更新") }
        }
    }
}

/// 選到「與我分享」的一場時右邊的預覽（R125.5）：標題、分享者、日期、長度、大小、帶了哪些內容、到期日；匯入、從清單移除
struct SharedPreview: View {
    @Environment(AppModel.self) private var model
    let item: EnterpriseShares.SharedItem

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(item.title).contentTitleFont(26).textSelection(.enabled)
            Text("\(item.from.display)（\(item.from.email)）分享").foregroundStyle(.secondary)
            Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 6) {
                if let date = item.meeting?.meetingDate, !date.isEmpty { row(String(localized: "日期"), date) }
                if let seconds = item.meeting?.durationSeconds { row(String(localized: "長度"), TimeFormat.duration(seconds)) }
                row(String(localized: "大小"), ByteCountFormatter.string(fromByteCount: item.bytes, countStyle: .file))
                row(String(localized: "內容"), item.contents.displayText)
                row(String(localized: "到期"), item.expiresAt.map { ShareDate.day($0) } ?? String(localized: "不限期"))
                if item.importedVersion != nil {
                    row(String(localized: "狀態"), item.isNew ? String(localized: "分享者更新過，可以再匯入一次") : String(localized: "已匯入"))
                }
            }
            .font(.callout)
            Text(item.viewOnly ? String(localized: "分享的人設定只能看，不能匯入；可以在網頁上看紀錄、逐字稿、聽錄音。")
                               : String(localized: "匯入後是你自己的一份，可以編輯、重新整理，跟分享者那份無關。")).font(.caption).foregroundStyle(.secondary)
            HStack(spacing: 10) {
                if item.viewOnly {
                    // 只能看（R137.2）：打開網頁版
                    Button("在網頁上看") { model.openSharedOnWeb(item) }.buttonStyle(SheetPillButtonStyle(.primary))
                } else {
                    Button(item.importedVersion == nil ? String(localized: "匯入") : String(localized: "再匯入一次")) { Task { await model.importShared(item) } }
                        .buttonStyle(SheetPillButtonStyle(.primary)).disabled(model.shareBusy)
                }
                Button("從清單移除") { Task { await model.hideShared(item.id) } }
                    .buttonStyle(SheetPillButtonStyle(.secondary)).disabled(model.shareBusy)
                if model.shareBusy, let progress = model.shareProgress {
                    ProgressView(value: progress).frame(width: 160)
                }
            }
            Spacer()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.vertical, 28)
        .pageColumn(padding: 28)   // 視窗很寬時同會議頁置中（design §147）
        .frame(maxHeight: .infinity, alignment: .top)
    }

    private func row(_ title: String, _ value: String) -> some View {
        GridRow {
            Text(title).foregroundStyle(.secondary)
            Text(value)
        }
    }
}

extension EnterpriseShares.Contents {
    /// 「逐字稿、紀錄、錄音、我的筆記、參考文件」：分享帶了哪些內容（「與我分享」的預覽、「從網址匯入」）
    var displayText: String {
        var parts = [String(localized: "逐字稿、紀錄")]
        if audio { parts.append(String(localized: "錄音")) }
        if userNotes { parts.append(String(localized: "我的筆記")) }
        if documents { parts.append(String(localized: "參考文件")) }
        return parts.joined(separator: MeetingLanguage.ui(zh: "、", en: ", "))
    }
}

/// 伺服器給的時間（ISO 8601、UTC）換成這台電腦的日期
enum ShareDate {
    static func day(_ stamp: String) -> String {
        let parser = ISO8601DateFormatter()
        parser.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        guard let date = parser.date(from: stamp) ?? ISO8601DateFormatter().date(from: stamp) else { return stamp }
        return DateText.string(date)
    }
}
