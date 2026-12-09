import Foundation
import os

/// 「從網址匯入」的彈窗（R135、design §99.4）：字改了 0.4 秒後解析網址、問伺服器是哪一場（再改就取消上一次）。
/// 不是拾音分享的網址當成影片、音檔的網址（R156、design §131）：先同意使用說明、需要時下載 yt-dlp，再讀資訊預覽
@MainActor @Observable
final class LinkImport: Identifiable {
    enum Status: Equatable {
        /// 沒有字
        case empty
        /// 剛改過字，等 0.4 秒
        case waiting
        /// 找不到網址
        case invalid
        /// 正在問伺服器
        case loading(host: String)
        case ready(EnterpriseShares.ShareLink, EnterpriseShares.Summary)
        case failed(String)
        /// 密碼連結（R137.1）：wrong 是剛才輸入的不對
        case needsPassword(host: String, wrong: Bool)
        /// 影片、音檔的網址，還沒同意使用說明（R156.3）
        case needsConsent(MediaLink)
        /// 第一次用：正在下載 yt-dlp（R156.4）。total 是 0 時還不知道大小
        case installingTool(received: Int64, total: Int64)
        /// 正在讀影片、音檔的資訊
        case loadingMedia(host: String)
        /// 讀到了，可以匯入（R156.5）
        case media(MediaLink, MediaInfo)
    }

    var text: String { didSet { if text != oldValue { password = ""; refresh(after: .milliseconds(400)) } } }
    private(set) var status: Status = .empty
    /// 密碼連結的密碼：只在這個彈窗，不存
    var password = ""
    /// 使用說明的「我了解並同意」（R156.3）
    var consentChecked = false
    /// 影片、音檔的匯入選項（同匯入錄音）：網站預設「課堂／演講」，直接的連結照設定的預設範本
    var templateId = AppSettings.defaultTemplate
    var language = AppSettings.defaultMeetingLanguage
    /// 撤回同意後按「重新下載」打開的（R156.3）：按「匯入」重新下載這一場，不另外建一場
    let retrying: Int64?
    @ObservationIgnored private var task: Task<Void, Never>?

    /// 帶著字打開（DEBUG 的 importlink、拖網址進來、重新下載）時馬上解析。
    /// 重新下載時範本、語言從那一場原本的開始（不換成網站預設的「課堂／演講」，5.8.0 發版前的 code review）
    init(text: String = "", retrying: Meeting? = nil) {
        self.text = text
        self.retrying = retrying?.id
        if let retrying {
            templateId = retrying.templateId
            language = retrying.meetingLanguage
        }
        refresh(after: .zero)
    }

    var ready: (link: EnterpriseShares.ShareLink, summary: EnterpriseShares.Summary)? {
        if case .ready(let link, let summary) = status { return (link, summary) }
        return nil
    }

    var media: (link: MediaLink, info: MediaInfo)? {
        if case .media(let link, let info) = status { return (link, info) }
        return nil
    }

    /// 「同意並繼續」（R156.3）：記下同意的版本、時間，接著往下
    func acceptConsent() {
        guard consentChecked, case .needsConsent = status else { return }
        AppSettings.setMediaImportConsent(true)
        log.info("media import consent accepted")
        refresh(after: .zero)
    }

    /// 輸入密碼後再查一次
    func submitPassword() {
        guard !password.isEmpty else { return }
        refresh(after: .zero, password: password)
    }

    private func refresh(after delay: Duration, password: String? = nil) {
        task?.cancel()
        let value = text
        guard !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { status = .empty; return }
        status = .waiting
        task = Task { [weak self] in
            if delay > .zero { try? await Task.sleep(for: delay) }
            guard !Task.isCancelled, let self else { return }
            guard let pasted = EnterpriseShares.parsePastedLink(value) else {
                // 看起來是分享的網址卻認不得（複製不完整、伺服器不是 https）：說明，不當成影片網址交給 yt-dlp
                if EnterpriseShares.looksLikeShareLink(value) { status = .failed(EnterpriseShares.incompleteShareLinkMessage); return }
                guard let media = MediaLink.parse(value) else { status = .invalid; return }
                await resolveMedia(media)
                return
            }
            let host = EnterpriseServer.displayHost(pasted.server)
            status = .loading(host: host)
            do {
                let (link, summary) = try await EnterpriseShares.resolve(pasted, password: password)
                guard !Task.isCancelled else { return }
                status = .ready(link, summary)
            } catch EnterpriseServer.Failure.server(let kind, _) where kind == "password_required" || kind == "wrong_password" {
                guard !Task.isCancelled else { return }
                status = .needsPassword(host: host, wrong: kind == "wrong_password" && password != nil)
            } catch EnterpriseServer.Failure.loginExpired {
                guard !Task.isCancelled else { return }
                status = .failed(String(localized: "要先在「設定 → 帳號」登入 \(host)，才打得開這個分享"))
            } catch {
                guard !Task.isCancelled, (error as? URLError)?.code != .cancelled, !(error is CancellationError) else { return }
                status = .failed(error.localizedDescription)
            }
        }
    }

    func cancel() { task?.cancel() }

    /// 影片、音檔的網址（design §131.2～§131.4）：同意 → 需要時下載 yt-dlp → 讀資訊
    private func resolveMedia(_ media: MediaLink) async {
        guard AppSettings.mediaImportConsented else { status = .needsConsent(media); return }
        let site = MediaLink.siteName(media.url)
        do {
            let info: MediaInfo
            switch media {
            case .direct(let url):
                status = .loadingMedia(host: site)
                info = await Self.directInfo(url)
            case .site(let url):
                status = MediaTool.isInstalled ? .loadingMedia(host: site) : .installingTool(received: 0, total: 0)
                // 百分比變了才回主執行緒（URLSession 的回呼很密）
                let last = OSAllocatedUnfairLock(initialState: -1)
                try await MediaTool.ensureReady { received, total in
                    let percent = total > 0 ? Int(received * 100 / total) : -2
                    guard last.withLock({ old in
                        guard old != percent else { return false }
                        old = percent
                        return true
                    }) else { return }
                    Task { @MainActor [weak self] in self?.toolProgress(received, total) }
                }
                guard !Task.isCancelled else { return }
                status = .loadingMedia(host: site)
                info = try await MediaTool.probe(url)
            }
            guard !Task.isCancelled else { return }
            if info.isPlaylist { status = .failed(String(localized: "這是播放清單或頻道：請貼其中一支影片的網址")); return }
            if info.isLive { status = .failed(String(localized: "直播中、還沒開始的影片不能匯入")); return }
            if retrying == nil { templateId = media.isDirect ? AppSettings.defaultTemplate : "lecture" }
            status = .media(media, info)
        } catch {
            guard !Task.isCancelled, (error as? URLError)?.code != .cancelled, !(error is CancellationError) else { return }
            status = .failed(MediaTool.describe(error))
        }
    }

    /// 下載 yt-dlp 的進度：百分比變了才設（值真的變了才設，CLAUDE.md 的坑）
    private func toolProgress(_ received: Int64, _ total: Int64) {
        switch status {
        case .installingTool(let old, let oldTotal):
            guard total == 0 || oldTotal == 0 || received * 100 / max(total, 1) != old * 100 / max(oldTotal, 1) else { return }
        case .loadingMedia: break   // 每天檢查新版時換新版：也顯示進度
        default: return
        }
        status = .installingTool(received: received, total: total)
    }

    /// 直接的連結：不先連線（是網頁的話下載時才知道，說「這個網址是網頁」）；標題用檔名
    private static func directInfo(_ url: URL) async -> MediaInfo {
        let name = (url.deletingPathExtension().lastPathComponent.removingPercentEncoding ?? url.deletingPathExtension().lastPathComponent)
        return MediaInfo(title: name.isEmpty ? MediaLink.siteName(url) : name, site: MediaLink.siteName(url))
    }
}
