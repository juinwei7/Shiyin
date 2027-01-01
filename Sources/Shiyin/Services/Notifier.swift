import Foundation
import UserNotifications

/// 系統通知（design §10、R12）。沒有授權就不發，其他功能不受影響。
@MainActor
final class Notifier: NSObject, UNUserNotificationCenterDelegate {
    var onOpen: ((Int64) -> Void)?
    /// 偵測到會議的通知按鈕（design §21.7）：動作（start、mute、stop、continue）、哪個 app
    var onMeetingAction: ((String, String) -> Void)?
    /// 忘了停止錄音的通知按鈕（design §35.2）：stop、continue
    var onIdleAction: ((String) -> Void)?
    /// 定時停止倒數的通知按鈕（design §84）：stop、continue
    var onStopTimerAction: ((String) -> Void)?
    /// 正在錄音：其他通知不出聲（D243：用喇叭時提示音會被麥克風錄進會議）。AppModel 設
    var isRecording: () -> Bool = { false }
    #if DEBUG
    /// 驗證用：最近要發的通知內容（沒有通知權限時也記錄）
    private(set) var recent: [[String: Any]] = []
    /// 驗證用：最近發的通知有沒有聲音（D243：錄音中只有錄音的提示出聲），新的在前
    private(set) var sounds: [String] = []
    #endif

    func activate() {
        UNUserNotificationCenter.current().delegate = self
        let start = UNNotificationCategory(identifier: "MEETING_START", actions: [
            UNNotificationAction(identifier: "start", title: String(localized: "開始錄音"), options: []),
            UNNotificationAction(identifier: "mute", title: String(localized: "不要再提醒這個 app"), options: []),
        ], intentIdentifiers: [])
        let stop = UNNotificationCategory(identifier: "MEETING_STOP", actions: [
            UNNotificationAction(identifier: "stop", title: String(localized: "停止並轉錄"), options: []),
            UNNotificationAction(identifier: "continue", title: String(localized: "繼續錄"), options: []),
        ], intentIdentifiers: [])
        let idle = UNNotificationCategory(identifier: "IDLE_PROMPT", actions: [
            UNNotificationAction(identifier: "stop", title: String(localized: "停止錄音"), options: []),
            UNNotificationAction(identifier: "continue", title: String(localized: "繼續錄"), options: []),
        ], intentIdentifiers: [])
        let stopTimer = UNNotificationCategory(identifier: "STOP_TIMER", actions: [
            UNNotificationAction(identifier: "stop", title: String(localized: "停止並轉錄"), options: []),
            UNNotificationAction(identifier: "continue", title: String(localized: "繼續錄"), options: []),
        ], intentIdentifiers: [])
        UNUserNotificationCenter.current().setNotificationCategories([start, stop, idle, stopTimer])
    }

    func isAuthorized() async -> Bool {
        let status = await UNUserNotificationCenter.current().notificationSettings().authorizationStatus
        return status == .authorized || status == .provisional
    }

    /// 偵測到會議（design §21.7）。stops：會議結束的倒數在跑
    func meetingPrompt(_ prompt: MeetingDetector.Prompt, stops: Bool) {
        let content = UNMutableNotificationContent()
        switch prompt {
        // 自動開始的倒數、開始不了都不用通知（design §153.3）
        case .start(let app), .autoStart(let app), .startFailed(let app):
            content.title = String(localized: "\(app.name) 正在開會")
            content.body = String(localized: "要開始錄音嗎？")
            content.categoryIdentifier = "MEETING_START"
            content.userInfo = ["bundle": app.bundleID]
        case .stop(let app):
            content.title = String(localized: "會議好像結束了")
            content.body = stops ? String(localized: "\(AppSettings.meetingEndCountdown) 秒後自動停止錄音並轉錄")
                                 : String(localized: "要停止錄音並轉錄嗎？")
            content.categoryIdentifier = "MEETING_STOP"
            content.userInfo = ["bundle": app.bundleID]
        }
        content.sound = .default
        post(content, recordingPrompt: true)
    }

    /// 收音提醒（R42.1、design §31.5）：內容跟錄音畫面同一句，點了打開錄音中的會議
    /// `kind` 是提示的種類（silent、quiet、noisy、bluetooth），只給 DEBUG 的紀錄
    func levelHint(_ text: String, kind: String, meetingId: Int64) {
        let content = UNMutableNotificationContent()
        content.title = String(localized: "收音提醒")
        content.body = text
        content.categoryIdentifier = "LEVEL_HINT"
        content.sound = .default
        content.userInfo = ["meetingId": NSNumber(value: meetingId)]
        #if DEBUG
        recent = Array(([["title": content.title, "body": content.body, "meetingId": meetingId, "hint": kind]] + recent).prefix(10))
        #endif
        post(content, recordingPrompt: true)
    }

    /// 錄音中很久沒人說話（R48.1）：按鈕「停止錄音」「繼續錄」，點通知本身打開錄音中的會議
    func idlePrompt(meetingId: Int64) {
        let content = UNMutableNotificationContent()
        content.title = String(localized: "好像沒人在說話了")
        content.body = String(localized: "要停止錄音嗎？再 15 分鐘沒人說話會自動停止。")
        content.categoryIdentifier = "IDLE_PROMPT"
        content.sound = .default
        content.userInfo = ["meetingId": NSNumber(value: meetingId), "idle": true]
        #if DEBUG
        recent = Array(([["title": content.title, "body": content.body, "meetingId": meetingId, "idle": "prompt"]] + recent).prefix(10))
        #endif
        post(content, recordingPrompt: true)
    }

    /// 沒人說話太久，自動停止了（R48.2）：點了打開那場會議
    func idleStopped(meetingId: Int64, title: String) {
        let content = UNMutableNotificationContent()
        content.title = String(localized: "已自動停止錄音")
        content.body = String(localized: "\(title)：30 分鐘沒有人說話")
        content.sound = .default
        content.userInfo = ["meetingId": NSNumber(value: meetingId)]
        #if DEBUG
        recent = Array(([["title": content.title, "body": content.body, "meetingId": meetingId, "idle": "stopped"]] + recent).prefix(10))
        #endif
        post(content)
    }

    /// 會議結束、倒數完自動停止錄音（R95、design §69）
    func meetingEndStopped(meetingId: Int64, title: String) {
        let content = UNMutableNotificationContent()
        content.title = String(localized: "會議結束，已自動停止錄音")
        content.body = title
        content.sound = .default
        content.userInfo = ["meetingId": NSNumber(value: meetingId)]
        #if DEBUG
        recent = Array(([["title": content.title, "body": content.body, "meetingId": meetingId]] + recent).prefix(10))
        #endif
        post(content)
    }

    /// 定時停止的時間到了、開始倒數（R110.3、design §84）：按鈕「停止並轉錄」「繼續錄」，點通知本身打開錄音中的會議
    func stopTimerPrompt(meetingId: Int64, seconds: Int) {
        let content = UNMutableNotificationContent()
        content.title = String(localized: "已到設定的時間")
        content.body = String(localized: "\(seconds) 秒後自動停止錄音並轉錄")
        content.categoryIdentifier = "STOP_TIMER"
        content.sound = .default
        content.userInfo = ["meetingId": NSNumber(value: meetingId), "stopTimer": true]
        #if DEBUG
        recent = Array(([["title": content.title, "body": content.body, "meetingId": meetingId, "timer": "countdown"]] + recent).prefix(10))
        #endif
        post(content, recordingPrompt: true)
    }

    /// 倒數完、自動停止了（R110.4、design §84）
    func timerStopped(meetingId: Int64, title: String) {
        let content = UNMutableNotificationContent()
        content.title = String(localized: "已到設定的時間，自動停止錄音")
        content.body = title
        content.sound = .default
        content.userInfo = ["meetingId": NSNumber(value: meetingId)]
        #if DEBUG
        recent = Array(([["title": content.title, "body": content.body, "meetingId": meetingId, "timer": "stopped"]] + recent).prefix(10))
        #endif
        post(content)
    }

    /// 有人透過企業伺服器分享了會議（R125.5）：點了打開「與我分享」的那一場
    var onOpenShare: ((String) -> Void)?

    func sharedMeeting(_ item: EnterpriseShares.SharedItem) {
        let content = UNMutableNotificationContent()
        content.title = String(localized: "\(item.from.display)分享了「\(item.title)」給你")
        content.body = item.importedVersion == nil ? String(localized: "在側欄的「與我分享」匯入") : String(localized: "分享的內容更新了，可以再匯入一次")
        content.sound = .default
        content.userInfo = ["shareId": item.id]
        ActivityLog.shared.shared(id: item.id, title: item.title, from: item.from.display, updated: item.importedVersion != nil)
        #if DEBUG
        recent = Array(([["title": content.title, "body": content.body, "shareId": item.id]] + recent).prefix(10))
        #endif
        post(content)
    }

    /// 共用資料夾不再共用（被移除、建立的人停止共用，design §126.2）：通知一次；點了打開拾音
    func sharedFolderStopped(_ name: String) {
        let content = UNMutableNotificationContent()
        content.title = String(localized: "「\(name)」已經停止共用")
        content.body = String(localized: "你放的會議留在這台電腦的同名資料夾")
        content.sound = .default
        #if DEBUG
        recent = Array(([["title": content.title, "body": content.body, "sharedFolder": name]] + recent).prefix(10))
        #endif
        post(content)
    }

    /// 企業伺服器連不上太久，自動改在這台電腦轉錄（R93、design §67）
    func serverFallback(meeting: Meeting) {
        let content = UNMutableNotificationContent()
        // 拾音雲端用中性的說法；沒有網路時照實說（R164）
        content.title = EnterpriseServer.named(String(localized: "企業伺服器連不上，已改在這台電腦轉錄"),
                                               cloud: NetworkStatus.isOffline ? String(localized: "目前沒有網路，已改在這台電腦轉錄") : String(localized: "拾音雲端忙碌中，已改在這台電腦轉錄"))
        content.body = meeting.displayTitle
        content.sound = .default
        content.userInfo = ["meetingId": NSNumber(value: meeting.id ?? 0)]
        ActivityLog.shared.serverFallback(meetingId: meeting.id ?? 0, title: meeting.displayTitle)
        #if DEBUG
        recent = Array(([["title": content.title, "body": content.body, "meetingId": meeting.id ?? 0]] + recent).prefix(10))
        #endif
        post(content)
    }

    func jobFinished(_ job: Job, meeting: Meeting, error: Error?) {
        let content = UNMutableNotificationContent()
        let title = meeting.displayTitle
        // 動態（design §123.1）：同一件事，字在顯示時組
        let activity = ActivityLog.shared
        let id = meeting.id ?? 0
        // 從網址匯入的下載（R156.7）：下載完接著轉錄，轉錄完才通知；失敗才發
        if job.kind == .download && error == nil { return }
        if let error {
            content.title = job.kind == .transcribe ? String(localized: "轉錄失敗")
                : job.kind == .download ? String(localized: "下載失敗") : String(localized: "整理失敗")
            // 只取第一行（design §40.2）：額度用完的第二行是 CLI 的原文，放不下就不要擠進來
            let firstLine = error.localizedDescription.split(whereSeparator: \.isNewline).first.map(String.init) ?? error.localizedDescription
            content.body = String(localized: "\(title)：\(String(firstLine.prefix(60)))")
            activity.jobFinished(job.kind == .transcribe ? .transcribeFailed : job.kind == .download ? .downloadFailed : .summarizeFailed,
                                 meetingId: id, title: title, detail: String(firstLine.prefix(60)))
        } else if job.kind == .transcribe {
            content.title = String(localized: "轉錄完成")
            content.body = title
            activity.jobFinished(.transcribed, meetingId: id, title: title)
        } else if job.kind == .summarize, let payload = job.payload,
                  (try? JSONDecoder().decode(SummarizePayload.self, from: Data(payload.utf8)))?.draft == true {
            content.title = String(localized: "會議紀錄草稿好了")
            content.body = String(localized: "\(title)（正式轉錄完成後會自動更新）")
            activity.jobFinished(.draft, meetingId: id, title: title)
        } else {
            let count = meeting.decodedNotes?.reviewItems.count ?? 0
            content.title = String(localized: "會議紀錄整理好了")
            content.body = count > 0 ? String(localized: "\(title)，有 \(count) 題待確認") : title
            activity.jobFinished(.summarized, meetingId: id, title: title, detail: count > 0 ? String(count) : nil)
        }
        content.sound = .default
        content.userInfo = ["meetingId": NSNumber(value: meeting.id ?? 0)]
        #if DEBUG
        recent = Array(([["title": content.title, "body": content.body, "meetingId": meeting.id ?? 0]] + recent).prefix(10))
        #endif
        post(content)
    }

    /// 伺服器的新公告（design §123.2）：點了打開動態、展開那一則
    var onOpenActivity: ((String) -> Void)?

    func announcement(_ item: ActivityLog.Item) {
        guard let announcement = item.announcement else { return }
        let content = UNMutableNotificationContent()
        content.title = announcement.shownTitle
        content.body = announcement.summary
        content.sound = .default
        content.userInfo = ["activity": item.id]
        #if DEBUG
        recent = Array(([["title": content.title, "body": content.body, "activity": item.id]] + recent).prefix(10))
        #endif
        post(content)
    }

    /// recordingPrompt：叫正在錄的人注意這場錄音的提示（會議結束了、收音、忘了停止、定時停止），錄音中照樣出聲；
    /// 其他的（別場轉錄完成、分享、公告…）錄音中不出聲，橫幅照常（D243，code review 2026-12-07）
    private func post(_ content: UNMutableNotificationContent, recordingPrompt: Bool = false) {
        if !recordingPrompt && isRecording() { content.sound = nil }
        #if DEBUG
        sounds = Array(([content.sound == nil ? "silent" : "sound"] + sounds).prefix(10))
        // -debugNoNotifications YES：測試版不跳系統通知、不問權限（不打擾使用者；要發的內容看 recent、state 的 notifications）
        if UserDefaults.standard.bool(forKey: "debugNoNotifications") { return }
        #endif
        let center = UNUserNotificationCenter.current()
        Task {
            var settings = await center.notificationSettings()
            if settings.authorizationStatus == .notDetermined {
                _ = try? await center.requestAuthorization(options: [.alert, .sound])
                settings = await center.notificationSettings()
            }
            guard settings.authorizationStatus == .authorized || settings.authorizationStatus == .provisional else { return }
            let request = UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil)
            do { try await center.add(request) } catch { log.error("notification failed: \(error.localizedDescription)") }
        }
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse,
                                            withCompletionHandler completionHandler: @escaping () -> Void) {
        let id = (response.notification.request.content.userInfo["meetingId"] as? NSNumber)?.int64Value
        let bundle = response.notification.request.content.userInfo["bundle"] as? String
        let idle = response.notification.request.content.userInfo["idle"] as? Bool ?? false
        let stopTimer = response.notification.request.content.userInfo["stopTimer"] as? Bool ?? false
        let shareId = response.notification.request.content.userInfo["shareId"] as? String
        let activity = response.notification.request.content.userInfo["activity"] as? String
        let action = response.actionIdentifier
        Task { @MainActor in
            let button = action != UNNotificationDefaultActionIdentifier && action != UNNotificationDismissActionIdentifier
            if let bundle, button {
                self.onMeetingAction?(action, bundle)
            } else if idle, button {
                self.onIdleAction?(action)
            } else if stopTimer, button {
                self.onStopTimerAction?(action)
            } else if let shareId {
                self.onOpenShare?(shareId)
            } else if let activity {
                self.onOpenActivity?(activity)
            } else if let id, id > 0 { self.onOpen?(id) }
            completionHandler()
        }
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification,
                                            withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
        completionHandler([.banner, .list, .sound])
    }
}
