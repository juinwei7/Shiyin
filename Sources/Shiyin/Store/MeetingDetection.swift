import AppKit
import AVFoundation
import Foundation
import GRDB
import os

/// 偵測線上會議：提醒錄音、自動開始、會議結束的倒數（design §21.7、§69、§153；AppModel 照功能分檔，2026-12-01）
extension AppModel {
    // MARK: 偵測線上會議（design §21.7、R19.4）

    /// 有通知權限就發通知（帶按鈕），沒有就用不搶焦點的浮動視窗
    func showMeetingPrompt(_ prompt: MeetingDetector.Prompt) {
        switch prompt {
        // 正在倒數要開始錄了：別的 app 不能蓋掉它（先倒數的那場會整場沒錄到）。倒數取消的話，下一次看的時候再問
        case .start(let app) where meetingStartDeadline != nil, .autoStart(let app) where meetingStartDeadline != nil:
            meetingDetector.askLater(app)
            return
        case .autoStart(let app):
            startMeetingStartCountdown(app)
            return
        case .startFailed:
            // 人在會議裡，看不到主視窗上寫原因的對話框。正在用拾音就看得到，不用再說一次
            if !NSApp.isActive { showMeetingPanel(prompt) }
            return
        // 不到 1 分鐘的那場剛停掉、放到垃圾桶了（§153.4）：沒有在錄，不用再說會議結束
        case .stop where !recorder.isRecording:
            return
        // 會議好像結束了：倒數完自動停止錄音（R95、design §69）。這場按過「繼續錄」就只提醒，不再自己停（R184.8）
        case .stop where AppSettings.autoStopOnMeetingEnd && meetingEndDeclined != recorder.meetingId:
            startMeetingEndCountdown()
        default: break
        }
        // 錄音島打開時由島顯示，取代右上角的浮動視窗和通知（design §57.2、R81.3）
        if RecordingIsland.isEnabled {
            showMeetingPanel(prompt)
            return
        }
        Task {
            if await notifier.isAuthorized() {
                notifier.meetingPrompt(prompt, stops: meetingEndDeadline != nil)
            } else {
                showMeetingPanel(prompt)
            }
        }
    }

    /// 顯示在錄音島上，島關著時是右上角的浮動視窗
    private func showMeetingPanel(_ prompt: MeetingDetector.Prompt) {
        let actions: [(id: String, title: String, action: () -> Void)]
        var deadline: Date?
        var countdown: ((Int) -> String)?
        let message: String
        switch prompt {
        case .start(let app):
            actions = [
                ("later", String(localized: "這次不用"), {}),
                // 名稱長的 app（Microsoft Teams）放進按鈕會被截掉；訊息裡已經有 app 的名字
                ("mute", String(localized: "不要再提醒這個 app"), { MeetingDetector.mute(app.bundleID) }),
                ("start", String(localized: "開始錄音"), { [weak self] in self?.startRecording(from: .prompt(app)) }),
            ]
            message = String(localized: "\(app.name) 正在開會，要開始錄音嗎？")
        case .autoStart(let app):
            actions = [
                ("later", String(localized: "這次不用"), { [weak self] in self?.cancelMeetingStartCountdown() }),
                ("mute", String(localized: "不要再提醒這個 app"), { [weak self] in
                    self?.cancelMeetingStartCountdown()
                    MeetingDetector.mute(app.bundleID)
                }),
                ("start", String(localized: "馬上開始"), { [weak self] in self?.startRecording(from: .prompt(app)) }),
            ]
            deadline = meetingStartDeadline
            countdown = { String(localized: "\(app.name) 正在開會，\($0) 秒後開始錄音") }
            message = countdown?(AppSettings.meetingStartCountdown) ?? ""
        case .startFailed:
            actions = [("open", String(localized: "打開拾音"), { [weak self] in self?.openMainWindow?() })]
            message = String(localized: "沒辦法開始錄音，打開拾音看原因")
        case .stop:
            actions = [
                ("continue", String(localized: "繼續錄"), { [weak self] in self?.declineMeetingEnd() }),
                ("stop", String(localized: "停止並轉錄"), { [weak self] in self?.cancelMeetingEndCountdown(); self?.recorder.stop() }),
            ]
            deadline = meetingEndDeadline
            if deadline != nil { countdown = { String(localized: "會議好像結束了，\($0) 秒後自動停止錄音") } }
            message = countdown?(AppSettings.meetingEndCountdown) ?? String(localized: "會議好像結束了，要停止錄音嗎？")
        }
        if RecordingIsland.isEnabled {
            RecordingIsland.shared.showPrompt(prompt, actions: actions, message: message, deadline: deadline, countdown: countdown)
        } else {
            MeetingPromptPanel.shared.show(prompt, actions: actions, message: message, deadline: deadline, countdown: countdown)
        }
    }

    private func closeMeetingPrompt() {
        RecordingIsland.shared.closePrompt()
        MeetingPromptPanel.shared.close()
    }

    // MARK: 自動開始錄音（R184、design §153.3）

    /// 倒數完開始錄。島關著時一律用右上角的小視窗：5 秒內要按得到按鈕，系統通知的按鈕要滑過去才出現
    private func startMeetingStartCountdown(_ app: MeetingDetector.MeetingApp) {
        cancelMeetingStartCountdown()
        let deadline = Date().addingTimeInterval(TimeInterval(AppSettings.meetingStartCountdown))
        meetingStartDeadline = deadline
        showMeetingPanel(.autoStart(app))
        meetingStartTask = Task { [weak self] in
            while Date() < deadline {
                try? await Task.sleep(for: .seconds(min(0.5, max(0.01, deadline.timeIntervalSinceNow))))
                guard !Task.isCancelled, let self else { return }
                guard meetingDetector.isUsing(app) else {
                    // 掛掉了，或只是加入前的預覽畫面先用一下：再用滿 5 秒重新倒數（R184.3）
                    meetingDetector.forget(app)
                    cancelMeetingStartCountdown()
                    closeMeetingPrompt()
                    return
                }
            }
            guard !Task.isCancelled, let self else { return }
            cancelMeetingStartCountdown()
            closeMeetingPrompt()
            // 倒數到一半電腦睡著了：醒來時那場會議不一定還在，還在用的話會再倒數一次
            guard Date().timeIntervalSince(deadline) < 5 else { return meetingDetector.askLater(app) }
            await askForMicrophone()
            guard meetingDetector.isUsing(app) else { return meetingDetector.forget(app) }
            // 倒數時在設定改了主意、開始錄別的了
            guard !recorder.isRecording, MeetingDetector.mode == .auto, !MeetingDetector.muted.contains(app.bundleID) else { return }
            log.info("meeting detected, recording started automatically: \(app.bundleID, privacy: .public)")
            startRecording(from: .automatic(app))
        }
    }

    /// 第一次錄音還沒問過麥克風權限：先問完再開始（問過的馬上回來）。等人回答的時候還不算在錄，
    /// 「這場是自動開始的」會被清掉；會議也可能在那時候就結束了
    private func askForMicrophone() async {
        #if DEBUG
        // 模擬錄音不用麥克風；-debugMicrophoneWait <秒>：當成等了這麼久才有人回答
        if UserDefaults.standard.string(forKey: "debugRecordFile") != nil {
            try? await Task.detached { try await Task.sleep(for: .seconds(UserDefaults.standard.double(forKey: "debugMicrophoneWait"))) }.value
            return
        }
        #endif
        if AppSettings.recordSource != "system" { _ = await AVCaptureDevice.requestAccess(for: .audio) }
    }

    func cancelMeetingStartCountdown() {
        meetingStartTask?.cancel()
        meetingStartTask = nil
        meetingStartDeadline = nil
    }

    /// 自動開始的那場不到 1 分鐘就結束了（語音訊息、試麥克風；R184.4、design §153.4）：停止、放到垃圾桶、不轉錄。
    /// 使用者動過的（標記、筆記、截圖、會議語言…；筆記打到一半、正在回答提問也算）不丟，照平常的「會議好像結束了」
    func discardBriefRecording(_ app: MeetingDetector.MeetingApp) {
        guard let started = meetingAppRecording, started.automatic, recorder.isRecording, recorder.meetingId == started.id,
              !CloudRecords.isEditing(started.id), asking?.meetingId != started.id,
              (try? db.isUntouchedRecording(started.id, template: AppSettings.defaultTemplate)) == true else { return }
        meetingAppRecording?.brief = true
        recorder.stop()
    }

    // MARK: 會議結束的倒數（R95、design §69）

    private func startMeetingEndCountdown() {
        meetingEndTask?.cancel()
        let seconds = AppSettings.meetingEndCountdown
        let meetingId = recorder.meetingId
        meetingEndDeadline = Date().addingTimeInterval(TimeInterval(seconds))
        meetingEndTask = Task { [weak self] in
            // 每秒看一次：錄音已經停了（按了停止、別的原因）、又開始開會了（斷線又連回來，R184.8）、在設定改了主意就收起倒數
            for _ in 0..<seconds {
                try? await Task.sleep(for: .seconds(1))
                guard !Task.isCancelled, let self else { return }
                if !stillEnding(meetingId) { break }
            }
            guard !Task.isCancelled, let self else { return }
            self.meetingEndDeadline = nil
            closeMeetingPrompt()
            guard stillEnding(meetingId), let id = meetingId else { return }
            let title = (try? self.db.meeting(id))?.displayTitle ?? ""
            log.info("meeting ended, auto-stopping the recording after \(seconds)s")
            self.meetingEndStopped = id
            self.recorder.stop()
            self.notifier.meetingEndStopped(meetingId: id, title: title)
        }
    }

    private func stillEnding(_ meetingId: Int64?) -> Bool {
        recorder.isRecording && recorder.meetingId == meetingId && !meetingDetector.meetingAppActive
            && MeetingDetector.mode != .off && AppSettings.autoStopOnMeetingEnd
    }

    /// 「繼續錄」：這場之後只提醒，不再自己停（錄現場會議時，電腦上的通話跟它沒關係）
    private func declineMeetingEnd() {
        meetingEndDeclined = recorder.meetingId
        cancelMeetingEndCountdown()
    }

    private func cancelMeetingEndCountdown() {
        meetingEndTask?.cancel()
        meetingEndTask = nil
        meetingEndDeadline = nil
    }

    /// 通知上的按鈕
    func handleMeetingAction(_ action: String, bundle: String) {
        switch action {
        case "start": startRecording(from: .prompt(MeetingDetector.app(bundle)))
        case "mute": MeetingDetector.mute(bundle)
        case "stop": cancelMeetingEndCountdown(); recorder.stop()
        case "continue": declineMeetingEnd()
        default: break
        }
    }
}
