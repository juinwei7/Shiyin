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
    }

    var text: String { didSet { if text != oldValue { refresh(after: .milliseconds(400)) } } }
    private(set) var status: Status = .empty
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

    private func refresh(after delay: Duration) {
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
                let (link, summary) = try await EnterpriseShares.resolve(pasted)
                guard !Task.isCancelled else { return }
                status = .ready(link, summary)
            } catch EnterpriseServer.Failure.loginExpired {
                guard !Task.isCancelled else { return }
                status = .failed(String(localized: "要先在「設定 → 企業伺服器」登入 \(host)，才打得開這個分享"))
            } catch {
                guard !Task.isCancelled, (error as? URLError)?.code != .cancelled, !(error is CancellationError) else { return }
                status = .failed(error.localizedDescription)
            }
        }
    }

    func cancel() { task?.cancel() }
}
