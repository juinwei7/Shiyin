import Foundation
#if os(macOS)
import AppKit
#endif

/// 動態（R146、design §123）：拿公告的時機、點了一條要做的事
extension AppModel {
    /// 啟動、回到前景、每 15 分鐘拿一次公告；新的公告跳通知
    func startActivityPolling() {
        ActivityLog.shared.onNewAnnouncement = { [weak self] item in self?.notifier.announcement(item) }
        notifier.onOpenActivity = { [weak self] id in self?.openActivity(focus: id) }
        Task {
            while !Task.isCancelled {
                await ActivityLog.shared.refreshAnnouncements()
                try? await Task.sleep(for: .seconds(15 * 60))
            }
        }
        NotificationCenter.default.addObserver(forName: NSApplication.didBecomeActiveNotification, object: nil, queue: .main) { _ in
            Task { @MainActor in await ActivityLog.shared.refreshAnnouncements() }
        }
    }

    /// 打開動態（點了公告的通知、推播）：focus 是要展開的那一條
    func openActivity(focus: String?) {
        openMainWindow?()
        activityFocus = focus
        showActivity = true
        Task { await ActivityLog.shared.refreshAnnouncements(force: true) }
    }

    /// 點了動態的一條：會議的打開那場、分享的打開「與我分享」那一場（公告在原地展開，不走這裡）
    func openActivityItem(_ item: ActivityLog.Item) {
        if let shareId = item.shareId {
            notifier.onOpenShare?(shareId)
        } else if let id = item.meetingId, (try? db.meeting(id)) != nil {
            reveal(id)
        }
    }
}
