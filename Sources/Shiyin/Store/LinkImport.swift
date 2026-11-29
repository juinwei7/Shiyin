import Foundation

/// 「從連結匯入」的彈窗（R135、design §99.4）：字改了 0.4 秒後解析網址、問伺服器是哪一場（再改就取消上一次）
@MainActor @Observable
final class LinkImport: Identifiable {
    enum Status: Equatable {
        /// 沒有字
        case empty
        /// 剛改過字，等 0.4 秒
        case waiting
        /// 不是拾音分享的網址
        case invalid
        /// 正在問伺服器
        case loading(host: String)
        case ready(EnterpriseShares.ShareLink, EnterpriseShares.Summary)
        case failed(String)
        /// 密碼連結（R137.1）：wrong 是剛才輸入的不對
        case needsPassword(host: String, wrong: Bool)
    }

    var text: String { didSet { if text != oldValue { password = ""; refresh(after: .milliseconds(400)) } } }
    private(set) var status: Status = .empty
    /// 密碼連結的密碼：只在這個彈窗，不存
    var password = ""
    @ObservationIgnored private var task: Task<Void, Never>?

    /// 帶著字打開（DEBUG 的 importlink）時馬上解析
    init(text: String = "") {
        self.text = text
        refresh(after: .zero)
    }

    var ready: (link: EnterpriseShares.ShareLink, summary: EnterpriseShares.Summary)? {
        if case .ready(let link, let summary) = status { return (link, summary) }
        return nil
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
            guard let pasted = EnterpriseShares.parsePastedLink(value) else { status = .invalid; return }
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
}
