import SwiftUI

/// 共用資料夾的視窗（R151.1、R151.2、design §126.2；彈窗的樣子照 §80）：
/// 一般的資料夾是「共用」（選同事、第一次的說明；雲端紀錄沒打開時先說明、接打開的流程）；
/// 我建立的看得到成員、加人、移除、在網頁上看、「停止共用…」；我加入的看得到成員、「離開…」
struct SharedFolderSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let folderId: Int64

    @State private var emails: [String] = []
    /// 輸入框裡還沒變成一顆的字：有字時 Return 是把它加進名單，不是按「共用」「加入」
    @State private var draft = ""
    @State private var busy = false
    @State private var problem: String?

    private var folder: Folder? { model.folderRecord(folderId) }
    private var name: String { folder?.name ?? "" }
    private var sharing: Int { folder?.shared ?? 0 }
    private var info: SharedFolders.Remote? { model.sharedFolderInfo(folderId) }
    private var cloudOn: Bool { CloudRecords.server.enabled }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            if sharing == 0 {
                SheetHeader(title: String(localized: "共用「\(name)」"), subtitle: cloudOn ? Self.explanation : Self.needsCloud)
                if cloudOn { newShare }
            } else {
                SheetHeader(title: String(localized: "「\(name)」的共用設定"), subtitle: settingsSubtitle, escCloses: true)
                members
                if sharing == 1 { adding }
                othersLine
            }
            if let problem {
                Label(problem, systemImage: "exclamationmark.circle").font(.callout).foregroundStyle(.red)
                    .fixedSize(horizontal: false, vertical: true)
            }
            footer
        }
        .sheetChrome(width: 460)
        .task { await refresh() }
        // 共用、停止、離開之後資料夾不見了（別台刪了）：關掉
        .onChange(of: folder == nil) { _, gone in if gone { dismiss() } }
    }

    // MARK: 說明（R151.1、R151.6）

    static var explanation: String {
        String(localized: "這個資料夾的會議（含錄音）會讓選的同事看得到；他們也可以把自己的會議放進來。誰放的會議只有他自己能改、移出。")
    }

    static var difference: String {
        String(localized: "跟「分享」不同：分享是給一場、對方匯入成自己的一份；共用資料夾是同一份，放的人改了大家看到新的。")
    }

    static var needsCloud: String {
        String(localized: "共用資料夾建在雲端紀錄上：要先打開雲端紀錄，資料夾裡的會議才會存到 \(EnterpriseServer.shared.host)，讓選的同事看得到。")
    }

    private var settingsSubtitle: String {
        if sharing == 1 { return String(localized: "你建立的共用資料夾。成員看得到放進來的會議（含錄音），誰放的只有他自己能改、移出。") }
        let owner = info?.owner.display ?? ""
        return owner.isEmpty ? String(localized: "你加入的共用資料夾。你放進來的會議成員都看得到，只有你能改、移出。")
            : String(localized: "\(owner) 建立的共用資料夾。你放進來的會議成員都看得到，只有你能改、移出。")
    }

    // MARK: 還沒共用

    @ViewBuilder private var newShare: some View {
        VStack(alignment: .leading, spacing: 8) {
            SheetFieldLabel(String(localized: "成員"))
            ColleagueEmailsField(emails: $emails, draft: $draft, exclude: [EnterpriseServer.shared.account?.email ?? ""], focusOnAppear: true) { share() }
        }
        Text(Self.difference).font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }

    // MARK: 共用了

    @ViewBuilder private var members: some View {
        VStack(alignment: .leading, spacing: 8) {
            if let info {
                SheetFieldLabel(String(localized: "成員（\(info.members.count + 1) 人）"))
                VStack(spacing: 0) {
                    memberRow(info.owner, note: String(localized: "建立的人"), removable: false)
                    ForEach(info.members, id: \.email) { person in
                        Divider().opacity(0.5)
                        memberRow(person, note: person.email.caseInsensitiveCompare(EnterpriseServer.shared.account?.email ?? "") == .orderedSame
                                  ? String(localized: "你") : nil, removable: sharing == 1)
                    }
                }
                .padding(.horizontal, 12)
                .padding(.vertical, 4)
                .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color.primary.opacity(0.04)))
                .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(Color.primary.opacity(0.12)))
            } else {
                SheetFieldLabel(String(localized: "成員"))
                ProgressView().controlSize(.small).frame(maxWidth: .infinity)
            }
        }
    }

    private func memberRow(_ person: EnterpriseShares.Person, note: String?, removable: Bool) -> some View {
        HStack(spacing: 10) {
            VStack(alignment: .leading, spacing: 1) {
                Text(person.display).lineLimit(1)
                if person.name?.isEmpty == false { Text(person.email).font(.caption).foregroundStyle(.secondary).lineLimit(1) }
            }
            Spacer(minLength: 8)
            if let note { Text(note).font(.callout).foregroundStyle(.secondary) }
            if removable {
                Button { remove(person.email) } label: { Image(systemName: "xmark").font(.system(size: 11, weight: .medium)) }
                    .buttonStyle(.plain)
                    .foregroundStyle(.secondary)
                    .help(String(localized: "移除 \(person.display)"))
                    .accessibilityLabel(Text("移除 \(person.display)"))
                    .disabled(busy)
            }
        }
        .padding(.vertical, 7)
    }

    @ViewBuilder private var adding: some View {
        VStack(alignment: .leading, spacing: 8) {
            SheetFieldLabel(String(localized: "加人"))
            HStack(alignment: .top, spacing: 8) {
                // 輸入框空著、沒有要加的人時 Return 是「完成」
                ColleagueEmailsField(emails: $emails, draft: $draft, exclude: [info?.owner.email ?? ""] + (info?.members.map(\.email) ?? [])) {
                    if emails.isEmpty { dismiss() } else { add() }
                }
                Button("加入") { add() }
                    .buttonStyle(SheetPillButtonStyle(.secondary))
                    .keyboardShortcut(draft.isEmpty && !emails.isEmpty ? .defaultAction : nil)
                    .disabled((emails.isEmpty && !draft.contains("@")) || busy)
            }
        }
    }

    /// 「你放了 3 場、同事放了 12 場・在網頁上看」
    @ViewBuilder private var othersLine: some View {
        if let info {
            HStack(spacing: 6) {
                Text("你放了 \(info.mine) 場、同事放了 \(info.others) 場").foregroundStyle(.secondary)
                if let web = model.sharedFolderWebURL(folderId) {
                    Text("・").foregroundStyle(.tertiary)  // l10n-skip
                    // 同側欄那一行：灰字底線，不用強調色
                    Button { NSWorkspace.shared.open(web) } label: { Text("在網頁上看").underline() }
                        .buttonStyle(.plain)
                        .foregroundStyle(.secondary)
                        .help(web.absoluteString)
                }
            }
            .font(.callout)
        }
    }

    // MARK: 按鈕

    @ViewBuilder private var footer: some View {
        HStack(spacing: 10) {
            if sharing == 1 {
                Button("停止共用…") {
                    dismiss()
                    model.confirmation = .stopSharingFolder(folderId)
                }
                .buttonStyle(.plain).foregroundStyle(.red)
            } else if sharing == 2 {
                Button("離開…") {
                    dismiss()
                    model.confirmation = .leaveFolder(folderId)
                }
                .buttonStyle(.plain).foregroundStyle(.red)
            }
            if busy { ProgressView().controlSize(.small) }
            Spacer()
            if sharing == 0 {
                Button("取消") { dismiss() }
                    .buttonStyle(SheetPillButtonStyle(.secondary))
                    .keyboardShortcut(.cancelAction)
                if cloudOn {
                    Button("共用") { share() }
                        .buttonStyle(SheetPillButtonStyle(.primary))
                        .keyboardShortcut(draft.isEmpty ? .defaultAction : nil)
                        .disabled((emails.isEmpty && !draft.contains("@")) || busy)
                } else {
                    // R144.1 的打開流程，打開後回到這裡
                    Button("打開雲端紀錄…") {
                        dismiss()
                        model.cloudEnablePrompt = CloudEnablePrompt(reopenSharing: folderId)
                    }
                    .buttonStyle(SheetPillButtonStyle(.primary))
                    .keyboardShortcut(.defaultAction)
                }
            } else {
                Button("完成") { dismiss() }
                    .buttonStyle(SheetPillButtonStyle(.primary))
                    .keyboardShortcut(draft.isEmpty && emails.isEmpty ? .defaultAction : nil)
            }
        }
    }

    // MARK: 動作

    /// 打開時重拿一次成員、場數（別人剛加、剛放的）
    private func refresh() async {
        guard sharing != 0, let list = try? await SharedFolders.list() else { return }
        let cloud = CloudRecords.server
        for remote in list where remote.id == folder?.cloudId { cloud.sharedFolders[remote.id] = remote }
    }

    /// 輸入框裡打好、還沒變成一顆的信箱也算（直接按「共用」「加入」時）
    private func takeDraft() { ColleagueEmailsField.take(&draft, into: &emails) }

    private func share() {
        takeDraft()
        guard !emails.isEmpty, !busy else { return }
        run {
            try await model.shareFolder(folderId, emails: emails)
            dismiss()
        }
    }

    private func add() {
        takeDraft()
        guard !emails.isEmpty, !busy else { return }
        run {
            try await model.addSharedFolderMembers(folderId, emails: emails)
            emails = []
        }
    }

    private func remove(_ email: String) {
        run { await model.removeSharedFolderMember(folderId, email: email) }
    }

    /// 送到伺服器：不在員工名單的信箱放回輸入框讓人改、說是哪幾個（伺服器整筆退回，其他人留成一顆，改好再按一次）；
    /// 其他錯誤寫出伺服器的訊息（not_owner 這類不會登出）
    private func run(_ work: @escaping () async throws -> Void) {
        busy = true
        problem = nil
        Task {
            defer { busy = false }
            do {
                try await work()
            } catch let unknown as SharedFolders.UnknownMembers {
                let rejected = emails.filter { email in unknown.emails.contains { $0.caseInsensitiveCompare(email) == .orderedSame } }
                emails.removeAll { rejected.contains($0) }
                draft = (rejected + [draft]).filter { !$0.isEmpty }.joined(separator: " ")
                problem = unknown.message
            } catch {
                problem = error.localizedDescription
            }
        }
    }
}

/// 選同事：打字時從公司的員工名單補完（同分享，R125.2），Return 或逗號變成一顆，可以刪
struct ColleagueEmailsField: View {
    @Binding var emails: [String]
    /// 輸入框裡的字（呼叫的人看有沒有字，決定 Return 給誰）
    @Binding var draft: String
    /// 已經在名單上的（不再建議）
    var exclude: [String] = []
    var focusOnAppear = false
    var placeholder = String(localized: "同事的名字或信箱")
    /// 輸入框空著時按 Return：彈窗的主要按鈕（輸入框有焦點時 Return 先到輸入框，同重新命名的彈窗）
    var onSubmitEmpty: () -> Void = {}
    @State private var suggestions: [EnterpriseShares.Person] = []

    /// 輸入框裡打好、還沒變成一顆的信箱收進名單，不像信箱的留在輸入框（直接按「分享」「共用」「加入」時；分享的彈窗也用）
    static func take(_ draft: inout String, into emails: inout [String]) {
        let parts = draft.split(whereSeparator: { ",，;；\n ".contains($0) }).map(String.init)   // l10n-skip
        for email in parts.filter({ $0.contains("@") }).map({ $0.lowercased() }) where !emails.contains(email) { emails.append(email) }
        draft = parts.filter { !$0.contains("@") }.joined(separator: " ")
    }
    /// 從名單選的人的名字（顆粒上顯示名字）
    @State private var names: [String: String] = [:]

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if !emails.isEmpty {
                FlowLayout(spacing: 6) {
                    ForEach(emails, id: \.self) { email in
                        HStack(spacing: 4) {
                            Text(names[email] ?? email).font(.callout)
                            Button { emails.removeAll { $0 == email } } label: { Image(systemName: "xmark").font(.caption2) }
                                .buttonStyle(.plain).help("移除 \(email)").accessibilityLabel(Text("移除 \(email)"))
                        }
                        .padding(.horizontal, 8).padding(.vertical, 3)
                        .background(Color.primary.opacity(0.08), in: Capsule())
                        .help(email)
                    }
                }
            }
            SheetTextField(placeholder: placeholder, text: $draft, focusOnAppear: focusOnAppear) {
                if draft.trimmingCharacters(in: .whitespaces).isEmpty { onSubmitEmpty() } else { addDraft() }
            }
            .onChange(of: draft) { _, text in
                if text.contains(",") || text.contains("，") { addDraft() } else { lookup(text) }   // l10n-skip
            }
            if !suggestions.isEmpty {
                VStack(alignment: .leading, spacing: 2) {
                    ForEach(suggestions) { person in
                        Button { add(person.email, name: person.name) } label: {
                            HStack {
                                Text(person.display)
                                if person.name?.isEmpty == false { Text(person.email).foregroundStyle(.secondary) }
                                Spacer()
                            }
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain).font(.callout)
                    }
                }
                .padding(8)
                .background(Color.primary.opacity(0.04), in: RoundedRectangle(cornerRadius: 8))
            }
        }
    }

    private func addDraft() {
        // 只打了一個名字、員工名單裡剛好一個人：用那個人
        let text = draft.trimmingCharacters(in: .whitespaces)
        if !text.contains("@"), suggestions.count == 1, let person = suggestions.first {
            add(person.email, name: person.name)
            return
        }
        // 不像信箱的（打了名字、名單裡沒有或不只一個）留在輸入框，從下面的名單選
        let parts = draft.split(whereSeparator: { ",，;；\n ".contains($0) }).map(String.init)   // l10n-skip
        for part in parts where part.contains("@") { add(part, name: nil) }
        draft = parts.filter { !$0.contains("@") }.joined(separator: " ")
        if draft.isEmpty { suggestions = [] }
    }

    private func add(_ email: String, name: String?) {
        let trimmed = email.trimmingCharacters(in: .whitespaces).lowercased()
        guard trimmed.contains("@"), !emails.contains(trimmed) else { return }
        emails.append(trimmed)
        if let name, !name.isEmpty { names[trimmed] = name }
        draft = ""
        suggestions = []
    }

    private func lookup(_ text: String) {
        let query = text.trimmingCharacters(in: .whitespaces)
        guard query.count >= 1 else { suggestions = []; return }
        Task {
            try? await Task.sleep(for: .milliseconds(250))
            guard draft.trimmingCharacters(in: .whitespaces) == query else { return }
            let skip = Set((emails + exclude).map { $0.lowercased() })
            suggestions = ((try? await EnterpriseShares.people(query)) ?? []).filter { !skip.contains($0.email.lowercased()) }
        }
    }
}

/// 移進共用資料夾、同事還看不到時（design §126.2）：雲端紀錄沒打開、這幾場不同步。
/// 「打開雲端紀錄…」「存到雲端並移過去」是移過去再接著存；「照樣移過去」只在這台（同事看不到）
struct SharedFolderMoveSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let prompt: SharedMovePrompt

    var body: some View {
        let cloudOn = CloudRecords.server.enabled
        let name = model.folderName(prompt.folderId)
        VStack(alignment: .leading, spacing: 22) {
            SheetHeader(title: String(localized: "移到共用資料夾「\(name)」？"), subtitle: message(cloudOn))
            HStack(spacing: 10) {
                Spacer()
                Button("取消") { dismiss() }
                    .buttonStyle(SheetPillButtonStyle(.secondary))
                    .keyboardShortcut(.cancelAction)
                Button("照樣移過去") {
                    dismiss()
                    model.moveToFolder(prompt.ids, folderId: prompt.folderId, checkShared: false)
                }
                .buttonStyle(SheetPillButtonStyle(.secondary))
                Button(cloudOn ? String(localized: "存到雲端並移過去") : String(localized: "打開雲端紀錄…")) {
                    dismiss()
                    model.moveToSharedFolderWithCloud(prompt)
                }
                .buttonStyle(SheetPillButtonStyle(.primary))
                .keyboardShortcut(.defaultAction)
            }
        }
        .sheetChrome()
    }

    private func message(_ cloudOn: Bool) -> String {
        let only = prompt.ids.count > 1 ? String(localized: "只移過去的話，這幾場只在這台電腦，同事看不到。") : String(localized: "只移過去的話，這場只在這台電腦，同事看不到。")
        // 兩句各自翻譯再接：英文中間要空一格（CloudRecordsText.sentences）
        guard cloudOn else { return CloudRecordsText.sentences(String(localized: "要打開雲端紀錄（這場也要同步）同事才看得到。"), only) }
        return CloudRecordsText.sentences(prompt.ids.count > 1 ? String(localized: "有幾場不同步，要存到雲端同事才看得到。")
                                                               : String(localized: "這場不同步，要存到雲端同事才看得到。"), only)
    }
}

/// 共用資料夾的會議列表最上面一行（R151.3）：「還有 N 場是同事放的・在網頁上看」
struct SharedOthersLine: View {
    @Environment(AppModel.self) private var model
    let folderId: Int64

    var body: some View {
        if let folder = model.folderRecord(folderId), folder.shared != 0, folder.sharedOthers > 0 {
            Group {
                if let web = model.sharedFolderWebURL(folderId) {
                    // 英文「12 more added by colleagues・View on the Web」比側欄寬：放不下時連結換到下一行，
                    // 不要把前半句截成「12 more added b…」
                    ViewThatFits(in: .horizontal) {
                        HStack(spacing: 4) {
                            count(folder.sharedOthers)
                            Text("・").foregroundStyle(.tertiary)  // l10n-skip
                            link(web)
                        }
                        VStack(alignment: .leading, spacing: 2) {
                            count(folder.sharedOthers)
                            link(web)
                        }
                    }
                } else {
                    count(folder.sharedOthers)
                }
            }
            .font(.callout)
            .lineLimit(1)
        }
    }

    private func count(_ others: Int) -> some View {
        Text("還有 \(others) 場是同事放的").foregroundStyle(.secondary)
    }

    private func link(_ web: URL) -> some View {
        Text("在網頁上看").foregroundStyle(.secondary).underline()
            .contentShape(Rectangle())
            .sidebarClick { NSWorkspace.shared.open(web) }
            .help(web.absoluteString)
            .accessibilityAddTraits(.isLink)
            .accessibilityAction { NSWorkspace.shared.open(web) }
    }
}

/// 主視窗的共用資料夾彈窗（R151、design §126.2）：共用的視窗、移進共用資料夾的說明、打開雲端紀錄（接著回到共用、存這幾場）
struct SharedFolderSheets: ViewModifier {
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content
            .sheet(item: Binding(get: { model.sharingFolder }, set: { model.sharingFolder = $0 })) { SharedFolderSheet(folderId: $0.id) }
            .sheet(item: Binding(get: { model.sharedMovePrompt }, set: { model.sharedMovePrompt = $0 })) { SharedFolderMoveSheet(prompt: $0) }
            .sheet(item: Binding(get: { model.cloudEnablePrompt }, set: { model.cloudEnablePrompt = $0 })) { prompt in
                CloudEnableSheet(cloud: .server, onEnabled: {
                    // 這個彈窗關掉之後才能開下一個
                    Task {
                        try? await Task.sleep(for: .milliseconds(350))
                        model.cloudEnabled(after: prompt)
                    }
                })
            }
    }
}
