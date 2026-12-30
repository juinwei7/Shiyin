import AppKit
import CryptoKit
import Foundation

/// 分享視窗開著的會議（design §99.4）
struct ShareTarget: Identifiable, Equatable {
    var meetingId: Int64
    /// 直接打開「用 email 寄出」那一頁（DEBUG 的 shareopensheet … email）
    var email = false
    var id: Int64 { meetingId }
}

/// 透過企業伺服器分享會議（R125、design §99.4）：分享、名單、連結、期限、更新內容、停止分享；與我分享、匯入、shiyin://share
extension AppModel {
    /// 公司的伺服器有開分享、登入了（R125.7）；否則分享視窗只有「用檔案分享…」
    var sharing: EnterpriseShares.Sharing? {
        let server = EnterpriseServer.shared
        guard server.isSignedIn, let sharing = server.account?.sharing, sharing.enabled else { return nil }
        return sharing
    }

    /// meeting_shares 的 server 欄位：目前登入的伺服器
    private var shareServer: String? { EnterpriseServer.shared.savedURL?.absoluteString }

    /// 這場在目前的伺服器分享過的 id（新的在前）
    func shareId(_ meetingId: Int64) -> String? {
        guard let server = shareServer else { return nil }
        return (try? db.shareIds(meetingId, server: server))?.first
    }

    // MARK: 分享者

    /// 會議頁、分享視窗打開時問一次伺服器（D212）：過期、被撤銷（not_found）就忘掉這一列
    func loadShareDetail(_ meetingId: Int64) async {
        guard sharing != nil, let server = shareServer, let id = shareId(meetingId) else {
            shareDetails[meetingId] = nil
            unreadShares.remove(meetingId)
            return
        }
        do {
            shareDetails[meetingId] = try await EnterpriseShares.detail(id)
            unreadShares.remove(meetingId)
        } catch EnterpriseServer.Failure.server(kind: "not_found", _) {
            try? db.forgetShare(server: server, shareId: id)
            shareDetails[meetingId] = nil
            unreadShares.remove(meetingId)
        } catch {
            log.error("share detail failed: \(error.localizedDescription)")
            // 換會議時取消的不算讀不到；等的時候停止分享了、換了伺服器：不是這一份，不記
            if !Task.isCancelled, shareId(meetingId) == id { unreadShares.insert(meetingId) }
        }
    }

    /// 要帶的內容（R125.2）：不帶錄音時沒有 audio、不帶我的筆記時 userNotes 是空的、不帶文件時沒有參考文件和畫面
    nonisolated static func apply(_ contents: EnterpriseShares.Contents, to bundle: ExportBundle) -> ExportBundle {
        var b = bundle
        if !contents.audio { b.meeting.audioFile = "" }
        if !contents.userNotes { b.meeting.userNotes = "" }
        if !contents.documents {
            b.documents = []
            b.screens = []
        }
        return b
    }

    /// 打包（背景）：tmp 裡的 .shiyin、大小、SHA-256
    private func sharePackage(_ meetingId: Int64, contents: EnterpriseShares.Contents) async throws -> (URL, Int64, String) {
        let bundle = Self.apply(contents, to: try outgoingBundle(meetingId: meetingId))
        let url = Paths.tmpDir.appendingPathComponent("share-\(UUID().uuidString).shiyin")
        return try await Task.detached(priority: .userInitiated) {
            try MeetingPackage.export(bundle, to: url)
            let handle = try FileHandle(forReadingFrom: url)
            defer { try? handle.close() }
            var hash = SHA256()
            var bytes: Int64 = 0
            while let chunk = try handle.read(upToCount: 4 * 1024 * 1024), !chunk.isEmpty {
                hash.update(data: chunk)
                bytes += Int64(chunk.count)
            }
            return (url, bytes, hash.finalize().map { String(format: "%02x", $0) }.joined())
        }.value
    }

    private func shareMeetingInfo(_ meetingId: Int64) throws -> EnterpriseShares.MeetingInfo {
        guard let m = try db.meeting(meetingId) else { throw ExportError.meetingGone }
        return EnterpriseShares.MeetingInfo(title: m.displayTitle, meetingDate: m.meetingDate, durationSeconds: m.durationSeconds, language: m.language)
    }

    /// 「分享」（R125.2）：打包、上傳、記下來，再加名單、建連結。回傳沒加進名單的信箱（放回欄位讓人改）；
    /// 沒傳完（取消、失敗）的分享請伺服器刪掉，不留半套
    /// password：連結是「知道連結和密碼的人」時的密碼；viewOnly：只能看，不能下載或匯入（R137）
    func shareMeeting(_ meetingId: Int64, emails: [String], link: String?, password: String? = nil, days: Int?, contents: EnterpriseShares.Contents,
                      viewOnly: Bool = false) async -> [String] {
        guard sharing != nil, let server = shareServer, !shareBusy, shareDetails[meetingId] != nil || !unreadShares.contains(meetingId) else { return emails }
        shareBusy = true
        shareBusyMeeting = meetingId
        shareProgress = 0
        defer { shareBusy = false; shareBusyMeeting = nil; shareProgress = nil }
        var created: String?
        let id: String
        do {
            let (file, bytes, sha) = try await sharePackage(meetingId, contents: contents)
            defer { try? FileManager.default.removeItem(at: file) }
            if let max = sharing?.maxBytes, bytes > max {
                let size = ByteCountFormatter.string(fromByteCount: max, countStyle: .file)
                errorMessage = EnterpriseServer.named(String(localized: "這場會議超過公司的伺服器一場的上限（\(size)），可以不帶錄音再試"),
                                                      cloud: String(localized: "這場會議超過拾音雲端一場的上限（\(size)），可以不帶錄音再試"))
                return emails
            }
            try Task.checkCancellation()
            let body = EnterpriseShares.createBody(meeting: try shareMeetingInfo(meetingId), contents: contents, bytes: bytes, sha256: sha, expiresInDays: days,
                                                   viewOnly: viewOnly)
            id = try await EnterpriseShares.create(body)
            created = id
            try await EnterpriseShares.upload(id, file: file, bytes: bytes) { [weak self] value in Task { @MainActor in self?.shareProgress = value } }
            // 剛傳完就按了取消、關掉彈窗：一樣是不分享了
            try Task.checkCancellation()
            try db.recordShare(meetingId, server: server, shareId: id)
        } catch {
            if let created { Task { try? await EnterpriseShares.stop(created) } }
            if !(error is CancellationError) { errorMessage = error.localizedDescription }
            return emails
        }
        var back: [String] = []
        if !emails.isEmpty {
            do { _ = try await EnterpriseShares.addRecipients(id, emails: emails) } catch {
                if !Task.isCancelled { errorMessage = error.localizedDescription }
                back = emails
            }
        }
        if let link, !Task.isCancelled {
            do { _ = try await EnterpriseShares.setLink(id, access: link, password: link == "password" ? password : nil) } catch {
                if !Task.isCancelled { errorMessage = error.localizedDescription }
            }
        }
        if !Task.isCancelled { await loadShareDetail(meetingId) }
        if Task.isCancelled {
            // 在加名單、建連結時關掉：也是不分享了（R160.24）。伺服器可能已經加了，請它整個刪掉；刪不掉時留著紀錄，看得到、可以再停止。
            // 另開一個 Task：這一個已經取消，直接送會馬上失敗
            await Task { await stopSharing(meetingId, quiet: true) }.value
            return emails
        }
        UsageStats.shared.shareEvent("shared")
        return back
    }

    /// 「更新分享的內容」（R125.4）：照原本帶的內容重新打包上傳，名單、連結不變
    func updateShareContents(_ meetingId: Int64) async {
        guard let id = shareId(meetingId), let detail = shareDetails[meetingId], !shareBusy else { return }
        // 這場分享有帶錄音、錄音還在雲端：先下載，不然更新之後分享裡的錄音會不見（提示會被分享的視窗蓋住，用對話框說）
        if detail.contents.audio, let problem = cloudAudioProblem([meetingId]) { errorMessage = problem; return }
        shareBusy = true
        shareBusyMeeting = meetingId
        shareProgress = 0
        defer { shareBusy = false; shareBusyMeeting = nil; shareProgress = nil }
        do {
            let (file, bytes, sha) = try await sharePackage(meetingId, contents: detail.contents)
            defer { try? FileManager.default.removeItem(at: file) }
            let body = EnterpriseShares.createBody(meeting: try shareMeetingInfo(meetingId), contents: detail.contents, bytes: bytes, sha256: sha, expiresInDays: nil)
            try await EnterpriseShares.startVersion(id, body: body)
            try await EnterpriseShares.upload(id, file: file, bytes: bytes) { [weak self] value in Task { @MainActor in self?.shareProgress = value } }
            noticeMessage = String(localized: "已更新分享的內容")
        } catch is CancellationError {
        } catch {
            errorMessage = error.localizedDescription
        }
        await loadShareDetail(meetingId)
    }

    /// 回傳沒加進去的信箱（伺服器拒絕時放回欄位）
    func addShareRecipients(_ meetingId: Int64, emails: [String]) async -> [String] {
        guard let id = shareId(meetingId), !emails.isEmpty else { return emails }
        var back: [String] = []
        do { _ = try await EnterpriseShares.addRecipients(id, emails: emails) } catch {
            errorMessage = error.localizedDescription
            back = emails
        }
        await loadShareDetail(meetingId)
        return back
    }

    func removeShareRecipient(_ meetingId: Int64, email: String) async {
        guard let id = shareId(meetingId) else { return }
        do { try await EnterpriseShares.removeRecipient(id, email: email) } catch { errorMessage = error.localizedDescription }
        await loadShareDetail(meetingId)
    }

    /// access 是 nil 時停止連結
    /// password：換成密碼連結、改密碼時帶（R137.1）
    func setShareLink(_ meetingId: Int64, access: String?, password: String? = nil) async {
        guard let id = shareId(meetingId) else { return }
        do {
            if let access { _ = try await EnterpriseShares.setLink(id, access: access, password: password) } else { try await EnterpriseShares.deleteLink(id) }
            if password != nil { noticeMessage = String(localized: "已設定連結的密碼") }
        } catch { errorMessage = error.localizedDescription }
        await loadShareDetail(meetingId)
    }

    /// 只能看，不能下載或匯入（R137.2）
    func setShareViewOnly(_ meetingId: Int64, _ on: Bool) async {
        guard let id = shareId(meetingId) else { return }
        do { shareDetails[meetingId] = try await EnterpriseShares.setViewOnly(id, on) } catch { errorMessage = error.localizedDescription }
    }

    func setShareExpiry(_ meetingId: Int64, days: Int?) async {
        guard let id = shareId(meetingId) else { return }
        do { shareDetails[meetingId] = try await EnterpriseShares.setExpiry(id, days: days) } catch { errorMessage = error.localizedDescription }
    }

    /// 「停止分享…」（R125.4）：伺服器刪掉這場，別人已經匯入的不受影響
    /// quiet：分享到一半取消，不提示「已停止分享」、不算一次停止
    func stopSharing(_ meetingId: Int64, quiet: Bool = false) async {
        guard let server = shareServer, let id = shareId(meetingId) else { return }
        do {
            try await EnterpriseShares.stop(id)
        } catch EnterpriseServer.Failure.server(kind: "not_found", _) {
        } catch {
            errorMessage = error.localizedDescription
            // 分享到一半取消、卻刪不掉：彈窗可能還開著，要看得到這份、可以再停止
            if quiet { await loadShareDetail(meetingId) }
            return
        }
        try? db.forgetShare(server: server, shareId: id)
        shareDetails[meetingId] = nil
        unreadShares.remove(meetingId)
        if quiet { return }
        UsageStats.shared.shareEvent("stopped")
        noticeMessage = String(localized: "已停止分享")
    }

    // MARK: 收到的人（R125.5）

    /// 看過的分享：id → 版本（新的、更新過的才通知）
    private var seenShares: [String: Int] {
        get { (UserDefaults.standard.dictionary(forKey: AppSettings.seenSharesKey) as? [String: Int]) ?? [:] }
        set { UserDefaults.standard.set(newValue, forKey: AppSettings.seenSharesKey) }
    }

    /// 查新的分享（啟動、回到前景、每 15 分鐘）；新的或更新過的送通知
    func refreshSharedWithMe(notify: Bool = true) async {
        guard sharing != nil else {
            sharedWithMe = []
            return
        }
        let login = EnterpriseServer.shared.loginGeneration
        do {
            let items = try await EnterpriseShares.sharedWithMe()
            // 查的時候登出、換了帳號：上一個帳號的清單不能放回來，也不通知
            guard login == EnterpriseServer.shared.loginGeneration, sharing != nil else { return }
            var seen = seenShares
            for item in items where seen[item.id].map({ item.version > $0 }) ?? true {
                if notify && item.isNew { notifier.sharedMeeting(item) }
                seen[item.id] = item.version
            }
            seenShares = seen.filter { id, _ in items.contains { $0.id == id } }
            sharedWithMe = items
            if let selected = selectedShared, !items.contains(where: { $0.id == selected }) { selectedShared = nil }
        } catch {
            log.error("shared-with-me failed: \(error.localizedDescription)")
        }
    }

    /// 登入、登出、換帳號之後（refreshEnvironment）：馬上拿新帳號的清單、拿掉原本那個帳號的（design §99.4）。
    /// 只靠「回到前景」和 15 分鐘一次的話，登出後還看得到原本那個帳號的
    func sharedAccountChanged() {
        let server = EnterpriseServer.shared
        let account = server.account.map { "\(server.host) \($0.email)" }
        let before = Self.sharesAccount
        Self.sharesAccount = account
        guard server.loginGeneration != Self.sharesLogin else { return }
        Self.sharesLogin = server.loginGeneration
        // 換成別的帳號：先拿掉，這次剛好查不到也不會留著別人的。同一個帳號重新登入時留著，正在看的那一場不要關掉
        if account != before {
            sharedWithMe = []
            selectedShared = nil
        }
        Task { await refreshSharedWithMe(notify: false) }
    }

    private static var sharesLogin = 0
    private static var sharesAccount: String?

    /// 查新的分享的時機（design §99.4）：啟動、回到前景、每 15 分鐘；登入登出之後是 sharedAccountChanged
    func startSharePolling() {
        Task { [weak self] in
            while !Task.isCancelled {
                await self?.refreshSharedWithMe()
                try? await Task.sleep(for: .seconds(15 * 60))
            }
        }
        NotificationCenter.default.addObserver(forName: NSApplication.didBecomeActiveNotification, object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in await self?.refreshSharedWithMe() }
        }
        notifier.onOpenShare = { [weak self] id in
            guard let self else { return }
            Task {
                await self.refreshSharedWithMe(notify: false)
                self.openWindowById?("main")
                self.selection = nil
                self.selectedShared = id
            }
        }
    }

    /// 「匯入」：下載、匯入成自己的一份、記下是誰分享的、回報伺服器
    /// 「匯入」「再匯入一次」：replace 是 nil 時，之前匯入的那份還在就先問（DEBUG 的 shareimport 直接指定）
    func importShared(_ item: EnterpriseShares.SharedItem, replace: Bool? = nil) async {
        guard let server = EnterpriseServer.shared.savedURL, !shareIsBusy() else { return }
        if item.viewOnly { openSharedOnWeb(item); return }
        let previous = (try? db.meetingsFromShare(item.id)) ?? []
        var replacing = false
        if !previous.isEmpty {
            guard let choice = replace ?? askReimport(String(localized: "再匯入「\(item.title)」？"), detail: nil) else { return }
            replacing = choice
        }
        await importShare(EnterpriseShares.ShareLink(server: server, id: item.id, token: nil), from: item.from.display, bytes: item.bytes,
                          version: item.version, replacing: replacing ? previous : [], viaLink: false)
        await refreshSharedWithMe(notify: false)
    }

    /// 正在分享、更新或匯入另一場時不開始（先說，不要等使用者選完才沒反應）
    private func shareIsBusy() -> Bool {
        guard shareBusy else { return false }
        errorMessage = String(localized: "正在傳另一場會議，等它完成再試一次")
        return true
    }

    /// 之前匯入的那份還在（R125.5）：取代（true，舊的移到垃圾桶）、另存一份（false）、取消（nil）
    private func askReimport(_ message: String, detail: String?) -> Bool? {
        NSApp.activate()
        let alert = NSAlert()
        alert.messageText = message
        alert.informativeText = [detail, String(localized: "之前匯入的那份還在。取代的話，舊的那份會移到垃圾桶，30 天內可以還原；你在那份改過的地方不會帶過來。")]
            .compactMap { $0 }.joined(separator: "\n\n")
        alert.addButton(withTitle: String(localized: "取代之前匯入的那份"))
        alert.addButton(withTitle: String(localized: "另存一份"))
        alert.addButton(withTitle: String(localized: "取消"))
        switch alert.runModal() {
        case .alertFirstButtonReturn: return true
        case .alertSecondButtonReturn: return false
        default: return nil
        }
    }

    func hideShared(_ id: String) async {
        do { try await EnterpriseShares.hide(id) } catch { errorMessage = error.localizedDescription }
        if selectedShared == id { selectedShared = nil }
        await refreshSharedWithMe(notify: false)
    }

    /// 下載、匯入；replacing 是要換掉的舊的那幾場（新的匯入成功後才移到垃圾桶）。暫存檔名帶版本：下載到一半的檔案只接同一版；
    /// 下載失敗時留著（再按一次接著下載），封包讀不出來時刪掉（壞掉的檔案不能一直接下去）
    private func importShare(_ link: EnterpriseShares.ShareLink, from: String, bytes: Int64, version: Int, replacing: [Int64], viaLink: Bool) async {
        guard !shareIsBusy() else { return }
        shareBusy = true
        shareProgress = 0
        defer { shareBusy = false; shareProgress = nil }
        let prefix = "shared-\(link.id)-v"
        let file = Paths.tmpDir.appendingPathComponent("\(prefix)\(version).shiyin")
        for old in (try? FileManager.default.contentsOfDirectory(atPath: Paths.tmpDir.path)) ?? [] where old.hasPrefix(prefix) && old != file.lastPathComponent {
            try? FileManager.default.removeItem(at: Paths.tmpDir.appendingPathComponent(old))
        }
        let downloaded: Int
        do {
            downloaded = try await EnterpriseShares.download(link, to: file, bytes: bytes, version: version) { [weak self] value in Task { @MainActor in self?.shareProgress = value } }
        } catch {
            errorMessage = error.localizedDescription
            return
        }
        let meeting: Meeting
        do {
            let (db, folder) = (db, currentFolder)
            meeting = try await Task.detached(priority: .userInitiated) {
                try MeetingPackage.importPackage(file, db: db, folder: folder, shared: (from: from, id: link.id))
            }.value
        } catch {
            try? FileManager.default.removeItem(at: file)
            errorMessage = error.localizedDescription
            return
        }
        try? FileManager.default.removeItem(at: file)
        await EnterpriseShares.imported(link, version: downloaded)
        UsageStats.shared.shareEvent(viaLink ? "linkImported" : "imported")
        if !replacing.isEmpty { moveToTrash(replacing) }
        reload()
        showTrash = false
        selectedShared = nil
        selection = meeting.id
        noticeMessage = replacing.isEmpty ? String(localized: "已匯入「\(meeting.displayTitle)」")
                                          : String(localized: "已匯入「\(meeting.displayTitle)」，之前匯入的那份移到垃圾桶了")
    }

    /// shiyin://share（網頁的「用拾音打開」，R125.6）：先拿標題、分享者，問過再匯入
    func openShareLink(_ url: URL) async {
        start()
        guard let link = EnterpriseShares.parseShareLink(url) else {
            errorMessage = String(localized: "這個分享的連結不對")
            return
        }
        guard !shareIsBusy() else { return }
        NSApp.activate()
        do {
            let summary = try await EnterpriseShares.summary(link)
            // 只能看（R137.2）：不匯入，改開「從網址匯入」，那裡的按鈕是「在網頁上看」
            if summary.viewOnly { showLinkImport(url.absoluteString); return }
            if ((try? db.meetingsFromShare(link.id)) ?? []).isEmpty {
                let alert = NSAlert()
                alert.messageText = Self.linkImportQuestion(summary)
                alert.informativeText = String(localized: "來自 \(EnterpriseServer.displayHost(link.server))。匯入後是你自己的一份，可以編輯、重新整理。")
                alert.addButton(withTitle: String(localized: "匯入"))
                alert.addButton(withTitle: String(localized: "取消"))
                guard alert.runModal() == .alertFirstButtonReturn else { return }
            }
            await importFromLink(link, summary: summary)
        } catch EnterpriseServer.Failure.server(let kind, _) where kind == "password_required" || kind == "wrong_password" {
            // 密碼連結（R137.1）：改開「從網址匯入」，在那裡輸入密碼
            showLinkImport(url.absoluteString)
        } catch EnterpriseServer.Failure.loginExpired {
            errorMessage = String(localized: "要先在「設定 → 帳號」登入 \(EnterpriseServer.displayHost(link.server))，才打得開這個分享")
        } catch {
            errorMessage = error.localizedDescription
        }
    }

    /// 「在網頁上看」（R137.2）：名單上的人的網頁版（要登入）
    func openSharedOnWeb(_ item: EnterpriseShares.SharedItem) {
        guard let server = EnterpriseServer.shared.savedURL else { return }
        NSWorkspace.shared.open(EnterpriseShares.ShareLink(server: server, id: item.id, token: nil).webURL)
    }

    /// 打開「從網址匯入」（R135）；主視窗關著時先打開
    func showLinkImport(_ text: String = "") {
        openMainWindow?()
        linkImport = LinkImport(text: text)
    }

    /// 連結的分享確認要匯入之後（shiyin://share 問過、「從網址匯入」的預覽按了「匯入」）：之前匯入的那份還在時問取代或另存（R125.5）
    func importFromLink(_ link: EnterpriseShares.ShareLink, summary: EnterpriseShares.Summary) async {
        guard !shareIsBusy() else { return }
        let previous = (try? db.meetingsFromShare(link.id)) ?? []
        var replacing: [Int64] = []
        if !previous.isEmpty {
            guard let choice = askReimport(Self.linkImportQuestion(summary),
                                           detail: String(localized: "來自 \(EnterpriseServer.displayHost(link.server))。")) else { return }
            if choice { replacing = previous }
        }
        await importShare(link, from: summary.from.display, bytes: summary.bytes, version: summary.version, replacing: replacing, viaLink: true)
    }

    /// 「匯入王小明分享的「週會」？」
    static func linkImportQuestion(_ summary: EnterpriseShares.Summary) -> String {
        String(localized: "匯入\(summary.from.display)分享的「\(summary.title)」？")
    }
}

extension AppModel {
    /// 側欄點「與我分享」的一場：右邊換成預覽
    func selectShared(_ id: String) {
        selection = nil
        listSelection = []
        selectedShared = id
    }

    /// 「與我分享」的右鍵和「⋯」（R125.5）
    func sharedMenu(_ item: EnterpriseShares.SharedItem) -> [MenuEntry] {
        // 只能看的分享（R137.2）：第一項換成「在網頁上看」
        [item.viewOnly ? .action(String(localized: "在網頁上看"), icon: "safari") { self.openSharedOnWeb(item) }
                       : .action(item.importedVersion == nil ? String(localized: "匯入") : String(localized: "再匯入一次"), icon: "square.and.arrow.down") {
            Task { await self.importShared(item) }
         },
         .divider,
         .action(String(localized: "從清單移除"), icon: "minus.circle") { Task { await self.hideShared(item.id) } }]
    }
}

// MARK: 用 email 寄出（R125.11、design §99.4、D225）

/// 附件的種類：會議紀錄 PDF、Word，整場會議 .shiyin
enum EmailAttachment: String, CaseIterable, Identifiable {
    case pdf, docx, shiyin
    var id: String { rawValue }
    var needsNotes: Bool { self != .shiyin }

    /// 上次勾的（AppSettings.emailShareItems），沒存過是只有 PDF
    static var saved: Set<EmailAttachment> {
        get {
            guard let raw = UserDefaults.standard.stringArray(forKey: AppSettings.emailShareItems) else { return [.pdf] }
            return Set(raw.compactMap(EmailAttachment.init(rawValue:)))
        }
        set { UserDefaults.standard.set(allCases.filter(newValue.contains).map(\.rawValue), forKey: AppSettings.emailShareItems) }
    }
}

/// 郵件的主旨、內文（跟著介面語言；Windows 的 EmailDraft 一樣的字）
enum EmailDraft {
    static let siteURL = "https://shiyin.weibuilds.com"   // l10n-skip

    static func subject(_ meeting: Meeting) -> String { meeting.displayTitle }

    static func body(_ meeting: Meeting, package: Bool) -> String {
        var text = String(localized: "附件是「\(meeting.displayTitle)」（\(meeting.meetingDate)）的會議紀錄。")
        if package {
            text += "\n\n" + String(localized: ".shiyin 用拾音打開可以匯入整場會議（逐字稿、錄音、說話者）。還沒有拾音：\(siteURL)")
        }
        return text
    }

    /// 附件太大的提醒（很多信箱收不了超過 20 MB 的信）
    static let warnBytes: Int64 = 20 * 1_000_000
}

extension AppModel {
    /// 做附件：tmp/email-<uuid>/ 裡用匯出的檔名；會議紀錄 PDF、Word、封包都同匯出
    func emailAttachments(_ meetingId: Int64, items: Set<EmailAttachment>, progress: (@Sendable (Double) -> Void)? = nil) async throws -> [URL] {
        guard let meeting = try db.meeting(meetingId) else { throw ExportError.meetingGone }
        let dir = Paths.tmpDir.appendingPathComponent("email-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let ordered = EmailAttachment.allCases.filter(items.contains)
        var files: [URL] = []
        for (index, item) in ordered.enumerated() {
            let (exportItem, format): (ExportItem, String) = switch item {
            case .pdf: (.notes, "pdf")
            case .docx: (.notes, "docx")
            case .shiyin: (.package, "shiyin")
            }
            let url = dir.appendingPathComponent(suggestedFilename(exportItem, format: format, meeting: meeting))
            let base = Double(index) / Double(ordered.count), span = 1 / Double(ordered.count)
            try await export(exportItem, format: format, times: true, speakers: true, meetingId: meetingId, to: url) { value in progress?(base + span * value) }
            files.append(url)
        }
        progress?(1)
        return files
    }

    /// 「寫 email…」：做附件、太大先問，打開郵件 app 的新郵件；回傳有沒有打開（取消、失敗是 false）
    @discardableResult
    func emailShare(_ meetingId: Int64, items: Set<EmailAttachment>) async -> Bool {
        guard !shareIsBusy(), !items.isEmpty, let meeting = try? db.meeting(meetingId) else { return false }
        shareBusy = true
        shareBusyMeeting = meetingId
        shareProgress = 0
        defer { shareBusy = false; shareBusyMeeting = nil; shareProgress = nil }
        let files: [URL]
        do {
            files = try await emailAttachments(meetingId, items: items) { [weak self] value in Task { @MainActor in self?.shareProgress = value } }
        } catch is CancellationError {
            return false
        } catch {
            errorMessage = error.localizedDescription
            return false
        }
        // 做附件時關掉了分享視窗（取消、✕、Esc）：不問、不開郵件 app
        if Task.isCancelled { return false }
        let bytes = files.reduce(Int64(0)) { $0 + (((try? FileManager.default.attributesOfItem(atPath: $1.path))?[.size] as? NSNumber)?.int64Value ?? 0) }
        if bytes > EmailDraft.warnBytes {
            let alert = NSAlert()
            alert.messageText = String(localized: "附件有 \(ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file))，很多信箱收不了超過 20 MB 的信")
            alert.informativeText = String(localized: "可以不附 .shiyin（錄音在裡面），或用公司的伺服器分享。")
            alert.addButton(withTitle: String(localized: "照樣寫 email"))
            alert.addButton(withTitle: String(localized: "取消"))
            guard alert.runModal() == .alertFirstButtonReturn else { return false }
        }
        let body = EmailDraft.body(meeting, package: items.contains(.shiyin))
        let payload: [Any] = [body] + files
        if let service = NSSharingService(named: .composeEmail), service.canPerform(withItems: payload) {
            service.subject = EmailDraft.subject(meeting)
            service.perform(withItems: payload)
        } else {
            NSWorkspace.shared.activateFileViewerSelecting(files)
            noticeMessage = String(localized: "找不到郵件 app，附件在這個資料夾，可以拖進郵件裡")
        }
        return true
    }
}
