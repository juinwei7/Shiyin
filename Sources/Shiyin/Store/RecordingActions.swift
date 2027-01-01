import AppKit
import Foundation
import GRDB
import os

/// 錄音的操作：開始、停止、定時停止、錄完之後、快捷鍵、換麥克風（R1、R2；AppModel 照功能分檔，2026-12-01）
extension AppModel {
    // MARK: 錄音（R1、R2）

    func toggleRecording() {
        guard recorder.isRecording else { return startRecording() }
        // 看到倒數就按錄音，剛好跟倒數完自動開始撞在一起：是要錄，不是要停
        if let started = meetingAppRecording, started.automatic, started.id == recorder.meetingId, recorder.elapsed < 1.5 { return }
        recorder.stop()
    }

    /// 怎麼開始的（R184、design §153.3）
    enum RecordingOrigin {
        case button
        /// 按了「要開始錄音嗎？」的「開始錄音」、倒數的「馬上開始」（哪個會議 app）
        case prompt(MeetingDetector.MeetingApp)
        /// 偵測到開會、倒數完自動開始
        case automatic(MeetingDetector.MeetingApp)
    }

    func startRecording(from origin: RecordingOrigin = .button) {
        guard !recorder.isRecording, !recorder.isAskingPermission else { return }
        cancelMeetingStartCountdown()
        MeetingPromptPanel.shared.close()
        RecordingIsland.shared.closePrompt()
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyy-MM-dd HH:mm"
        let now = Date()
        let (app, automatic): (MeetingDetector.MeetingApp?, Bool) = switch origin {
        case .button: (nil, false)
        case .prompt(let app): (app, false)
        case .automatic(let app): (app, true)
        }
        // 會議 app 開會時開始的：只錄麥克風的話，戴耳機就沒有對方的聲音（R184.6）
        let source = app != nil && AppSettings.recordSource == "mic" ? "both" : AppSettings.recordSource
        let before = selection
        do {
            let meeting = try db.insertMeeting(Meeting(
                meetingDate: DateText.string(now), sourceFilename: String(localized: "錄音 \(formatter.string(from: now))"),
                templateId: AppSettings.defaultTemplate, source: "recording", channels: source,
                // 自動開始的不放進剛好開著的資料夾：那時候不是在看拾音
                folderId: automatic ? nil : currentFolder, language: AppSettings.defaultMeetingLanguage.rawValue),
                audioExtension: nil)
            meetingAppRecording = app.map { (meeting.id!, $0, automatic, before, false) }
            startRecorder(meeting, source: source)
            // 沒有權限、音源開不起來：空的會議已經刪掉了（recordingFinished），留在原本的畫面
            guard recorder.isRecording || recorder.isAskingPermission else { return }
            reload()
            if let app { meetingDetector.startedRecording(for: app.bundleID, automatically: automatic) }
            // 正在用拾音做別的事（可能打字打到一半）：不換畫面，工具列、側欄看得到在錄
            if automatic, NSApp.isActive { return }
            showTrash = false
            sidebarMode = .meetings   // 停在詞彙、人物頁時按快捷鍵開始錄音：切到會議才看得到錄音畫面（同 reveal）
            selection = meeting.id
            tab = .transcript
        } catch {
            errorMessage = String(localized: "沒辦法開始錄音：\(error.localizedDescription)")
        }
    }

    private func startRecorder(_ meeting: Meeting, source: String) {
        #if DEBUG
        // 啟動參數 -debugRecordFile <音檔>：開始錄音改用模擬錄音，驗證時不要真的用使用者的麥克風錄（design §21.7）
        if let file = UserDefaults.standard.string(forKey: "debugRecordFile") {
            recorder.startSimulated(meetingId: meeting.id!, file: URL(fileURLWithPath: file), speed: 1, both: source == "both",
                                    systemOnly: source == "system", language: meeting.meetingLanguage)
            return
        }
        #endif
        recorder.start(meetingId: meeting.id!, source: source, language: meeting.meetingLanguage)
    }

    /// 定時停止（design §84、R110）：從現在起幾分鐘後
    func setStopTimer(minutes: Int) {
        setStopTimer(Date().addingTimeInterval(TimeInterval(minutes * 60)))
    }

    /// 設定、取消（nil）定時停止；倒數中改了時間也收起倒數的提醒
    func setStopTimer(_ date: Date?) {
        recorder.setStopTimer(date)
        closeStopTimerPrompt()
    }

    /// 倒數中的「繼續錄」（R110.3）：取消定時，照常錄下去
    func continueAfterStopTimer() { setStopTimer(nil) }

    /// 時間到了、開始倒數（R110.3、design §84）：分流同 showMeetingPrompt。錄音島打開時由島倒數；
    /// 島關掉時有通知權限用通知（帶按鈕），沒有用右上角的小視窗
    func showStopTimerPrompt() {
        guard let deadline = recorder.stopCountdown, let meetingId = recorder.meetingId else { return }
        let actions: [(id: String, title: String, action: () -> Void)] = [
            ("continue", String(localized: "繼續錄"), { [weak self] in self?.continueAfterStopTimer() }),
            ("stop", String(localized: "停止並轉錄"), { [weak self] in self?.recorder.stop() }),
        ]
        let countdown: (Int) -> String = { String(localized: "已到設定的時間，\($0) 秒後停止錄音") }
        let seconds = Int(Recorder.stopCountdownSeconds)
        if RecordingIsland.isEnabled {
            RecordingIsland.shared.showPrompt(nil, actions: actions, message: countdown(seconds), deadline: deadline, countdown: countdown)
            return
        }
        Task {
            if await notifier.isAuthorized() {
                notifier.stopTimerPrompt(meetingId: meetingId, seconds: seconds)
            } else if recorder.stopCountdown != nil {
                MeetingPromptPanel.shared.show(nil, actions: actions, message: countdown(seconds), deadline: deadline, countdown: countdown)
            }
        }
    }

    /// 收起島上、小視窗裡定時停止的提醒（會議 app 的提醒不動）
    private func closeStopTimerPrompt() {
        if let prompt = RecordingIsland.shared.state.prompt, prompt.prompt == nil { RecordingIsland.shared.closePrompt() }
        if MeetingPromptPanel.shared.showsStopTimer { MeetingPromptPanel.shared.close() }
    }

    func openStopTimerSheet() {
        guard recorder.isRecording else { return }
        openMainWindow?()
        showStopTimerSheet = true
    }

    #if DEBUG
    /// 只在 DEBUG：用音訊檔模擬錄音（shiyinctl record-sim）
    func startSimulatedRecording(file: URL, speed: Double, both: Bool, systemSilent: Bool = false, stereo: Bool = false, systemOnly: Bool = false) {
        guard !recorder.isRecording, let meeting = try? db.insertMeeting(Meeting(
            meetingDate: DateText.string(Date()), sourceFilename: String(localized: "模擬錄音"), source: "recording",
            channels: both ? "both" : systemOnly ? "system" : "mic", folderId: currentFolder, language: AppSettings.defaultMeetingLanguage.rawValue),
            audioExtension: nil) else { return }
        recorder.startSimulated(meetingId: meeting.id!, file: file, speed: speed, both: both, systemSilent: systemSilent, stereo: stereo,
                                systemOnly: systemOnly, language: meeting.meetingLanguage)
        reload()
        selection = meeting.id
    }
    #endif

    /// 錄音結束：把錄音檔接到會議上並排轉錄（R2.5）
    func recordingFinished(_ result: Recorder.Result) {
        defer { meetingEndStopped = nil }
        let meetingApp = meetingAppRecording.flatMap { $0.id == result.meetingId ? $0 : nil }
        meetingAppRecording = nil
        MeetingPromptPanel.shared.close()   // 還開著的「要停止錄音嗎？」不用了
        closeStopTimerPrompt()   // 定時停止的倒數（按了停止、倒數完）
        GlobalHotKey.shared.apply(recording: false)   // 不錄音時只留 ⌃⌥⌘R
        // 麥克風暫停的時段（R116.7）：逐字稿標示用
        if !result.micPauses.isEmpty { try? db.setMicPauses(result.meetingId, result.micPauses) }
        liveTranslator.stop()
        syncSubtitles()
        do {
            if let error = result.error {
                errorMessage = error
                UsageStats.shared.failed(.recording)
            }
            guard var meeting = try db.meeting(result.meetingId) else { return }
            // 只有檔案本身確實幾乎是空的（不到 0.5 秒的音訊）才當作沒錄到東西；
            // 不能只看 duration，萬一計算出錯會把整場錄音刪掉
            let bytes = (result.file.flatMap { try? FileManager.default.attributesOfItem(atPath: $0.path)[.size] as? Int }) ?? 0
            guard let file = result.file, bytes > 44 + Int(CaptureFormat.sampleRate) else {
                if let file = result.file { try? FileManager.default.removeItem(at: file) }
                try db.deleteMeeting(result.meetingId)
                reload()
                if result.file == nil, let meetingApp { showMeetingPrompt(.startFailed(meetingApp.app)) }
                return
            }
            let destination = Paths.audioDir.appendingPathComponent("\(result.meetingId).wav")
            try? FileManager.default.removeItem(at: destination)
            try FileManager.default.moveItem(at: file, to: destination)
            let original = meeting
            do {
                meeting.audioFile = destination.lastPathComponent
                if result.duration > 0 { meeting.durationSeconds = Int(result.duration.rounded()) }
                try db.updateMeeting(meeting)
                if let meetingApp, meetingApp.brief {
                    try discarded(meeting, app: meetingApp.app.name, before: meetingApp.before)
                    return
                }
                // 沒人說話太久而自動停止：只轉錄到最後說話後 15 秒（design §35.3、R48.3）
                let until = result.idleSince.map { $0 + 15 }.flatMap { $0 < result.duration ? $0 : nil }
                let payload = until.flatMap { try? JSONEncoder().encode(TranscribePayload(until: $0)) }.map { String(decoding: $0, as: UTF8.self) }
                try db.enqueue(result.meetingId, kind: .transcribe, payload: payload)
                if result.idleSince != nil { notifier.idleStopped(meetingId: result.meetingId, title: meeting.displayTitle) }
                if result.scheduled { notifier.timerStopped(meetingId: result.meetingId, title: meeting.displayTitle) }
                // 動態（design §123.1）：自動停止的寫原因
                let reason = result.idleSince != nil ? "idle" : result.scheduled ? "timer" : meetingEndStopped == result.meetingId ? "meetingEnd" : nil
                ActivityLog.shared.recorded(meetingId: result.meetingId, title: meeting.displayTitle, reason: reason)
                UsageStats.shared.recorded(seconds: result.duration)
            } catch {
                // 資料庫寫不進去（磁碟滿時常一起發生）：搬回 recording/，下次開啟由復原流程接回（design §20.3）。
                // 會議已經改到一半的話改回去，不要指向搬走的檔案
                try? FileManager.default.moveItem(at: destination, to: file)
                try? db.updateMeeting(original)
                throw error
            }
            runner.wake()
            reload()
            sidebarMode = .meetings
            selection = result.meetingId
        } catch {
            // 搬不回 recording/ 時還在 audio/，下次開啟一樣會接回來（recoverRecordings）
            let moved = Paths.audioDir.appendingPathComponent("\(result.meetingId).wav")
            let kept = [result.file, moved].compactMap { $0 }.first { FileManager.default.fileExists(atPath: $0.path) } ?? result.file
            errorMessage = String(localized: "錄音存檔失敗：\(error.localizedDescription)（檔案還在 \(kept?.path ?? "")）")
        }
    }

    /// 自動開始、不到 1 分鐘就結束的那場（R184.4、design §153.4）：錄音檔已經接到會議上，放到垃圾桶、不轉錄、不算進統計，回到原本看的那一場
    private func discarded(_ meeting: Meeting, app: String, before: Int64?) throws {
        let id = meeting.id!
        try db.setTrashed(id, true)
        ActivityLog.shared.recorded(meetingId: id, title: meeting.displayTitle, reason: "brief")
        reload()
        if selection == id { selection = before.flatMap { b in meetings.contains { $0.id == b } ? b : nil } }
        noticeMessage = String(localized: "\(app) 用麥克風不到 1 分鐘，這段錄音放到垃圾桶了")
    }

    /// 草稿紀錄（design §21.3、R19.1）：即時辨識收尾後，錄音夠長、即時逐字稿夠多、會自動整理時，
    /// 轉錄的同時先用即時逐字稿整理一份草稿
    func enqueueDraftNotes(meetingId: Int64, duration: Double) {
        guard duration >= Self.draftMinimumSeconds, AppSettings.autoSummarize, AppSettings.summarizerReady,
              let meeting = try? db.meeting(meetingId), meeting.hasAudio, meeting.notes == nil,
              let live = try? db.segments(meetingId, kind: "live"),
              live.reduce(0, { $0 + $1.text.count }) >= 100 else { return }
        let payload = String(decoding: (try? JSONEncoder().encode(SummarizePayload(draft: true))) ?? Data(), as: UTF8.self)
        do {
            try db.enqueue(meetingId, kind: .summarize, payload: payload)
            runner.wake()
        } catch { log.error("enqueue draft notes failed: \(error.localizedDescription)") }
    }

    /// 錄音太短就不整理草稿：轉錄很快，等正式版就好
    static var draftMinimumSeconds: Double {
        #if DEBUG
        // 啟動參數 -debugDraftMinimumSeconds 10：驗證時不用真的錄 3 分鐘
        if UserDefaults.standard.object(forKey: "debugDraftMinimumSeconds") != nil {
            return UserDefaults.standard.double(forKey: "debugDraftMinimumSeconds")
        }
        #endif
        return 180
    }

    /// 啟動時處理上次沒正常結束的錄音（R1.5）
    func recoverRecordings() {
        // 錄音檔已經搬到 audio/、會議還沒寫好就當掉（或斷電）：搬回 recording/，走下面同一條路。
        // 不接的話，會議會被當成沒有錄音的空會議刪掉，錄音留在資料夾裡找不到（2026-12-22 code review）
        func stray(_ id: Int64) -> URL { Paths.audioDir.appendingPathComponent("\(id).wav") }
        // recording/ 裡已經有這場的檔案時，這一份另外變成一場（檔名不帶會議 id）：兩個檔接到同一場的話，後面那個會蓋掉前面的
        func recordingIds() -> Set<Int64> {
            Set(((try? FileManager.default.contentsOfDirectory(at: Paths.recordingDir, includingPropertiesForKeys: nil)) ?? [])
                .compactMap { Int64($0.deletingPathExtension().lastPathComponent.split(separator: "-").first ?? "") })
        }
        let waiting = recordingIds()
        for id in (try? db.unfinishedRecordings()) ?? [] where recorder.meetingId != id && FileManager.default.fileExists(atPath: stray(id).path) {
            let name = waiting.contains(id) ? "moved" : "\(id)"
            try? FileManager.default.moveItem(at: stray(id), to: Paths.recordingDir.appendingPathComponent("\(name)-\(UUID().uuidString).wav"))
        }
        let files = (try? FileManager.default.contentsOfDirectory(at: Paths.recordingDir, includingPropertiesForKeys: nil)) ?? []
        for file in files where file.pathExtension.lowercased() == "wav" {
            do {
                let seconds = try WAVRepair.repair(file)
                // 檔名是 <會議id>-<uuid>.wav；找不到會議就建一場新的
                let id = Int64(file.deletingPathExtension().lastPathComponent.split(separator: "-").first ?? "")
                if let id, var meeting = try db.meeting(id) {
                    let destination = Paths.audioDir.appendingPathComponent("\(id).wav")
                    try? FileManager.default.removeItem(at: destination)
                    try FileManager.default.moveItem(at: file, to: destination)
                    let original = meeting
                    do {
                        meeting.audioFile = destination.lastPathComponent
                        // 沒寫長度的話，錄音之後照公司規定刪掉時會跟錄到一半的空會議一樣，下次啟動整場刪掉（design §20.6）
                        if let seconds { meeting.durationSeconds = max(1, Int(seconds.rounded())) }
                        if meeting.title.isEmpty { meeting.title = String(localized: "復原的錄音") }
                        try db.updateMeeting(meeting)
                        try db.enqueue(id, kind: .transcribe)
                    } catch {
                        // 搬回 recording/、會議改回去，下次開啟再試（design §20.6）
                        try? FileManager.default.moveItem(at: destination, to: file)
                        try? db.updateMeeting(original)
                        throw error
                    }
                } else {
                    try Importer.importFile(file, options: ImportOptions(title: String(localized: "復原的錄音"), sourceName: String(localized: "復原的錄音.wav")),
                                            db: db, move: true)
                }
                noticeMessage = String(localized: "找到上次沒有正常結束的錄音，已經復原並開始轉錄。")
            } catch {
                log.error("recover recording failed: \(error.localizedDescription)")
            }
        }
        // 錄音中途當掉、連錄音檔都沒有的空會議（design §20.6）。直接查資料庫（這時 meetings 還沒載入）；
        // recording/ 裡還有錄音檔的會議是這次沒復原成功的，留著下次再試
        let remaining = recordingIds()
        for id in (try? db.emptyRecordingMeetings()) ?? [] where !remaining.contains(id) && recorder.meetingId != id
            && !FileManager.default.fileExists(atPath: stray(id).path) {
            try? db.deleteMeeting(id)
        }
    }

    func cleanUpPreviousRun() {
        // 上次背景解開更新時結束的話，DMG 還掛在 tmp 裡（design §142.2）
        Updater.detachMounts()
        if let leftovers = try? FileManager.default.contentsOfDirectory(at: Paths.tmpDir, includingPropertiesForKeys: nil) {
            leftovers.forEach { try? FileManager.default.removeItem(at: $0) }
        }
    }

    /// ⌃⌥⌘B：在其他 app 裡標記重點，選單列圖示換成星號 1 秒。錄音中拾音不出聲：用喇叭時提示音會被錄進去（GitHub #47、D243）
    func bookmarkFromHotKey() {
        guard recorder.isRecording, let id = recorder.meetingId else { return }
        addBookmark(at: recorder.elapsed, meetingId: id)
        bookmarkFlash = true
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(1))
            bookmarkFlash = false
        }
    }

    /// ⌃⌥⌘M（R116.6、design §90.1）：在別的 app 裡暫停或繼續錄麥克風，選單列、錄音島看得到暫停中；只有一個音源時不做事。
    /// 不出聲（同標記重點，D243）
    func micFromHotKey() {
        guard recorder.isRecording, recorder.canPauseMic else { return }
        recorder.setMicPaused(!recorder.micPaused)
    }

    var menuBarSymbol: String {
        if bookmarkFlash { return "star.circle.fill" }
        if screenFlash { return "camera.circle.fill" }
        // 收音提醒還在時換成警示的樣子（R42.2），按「知道了」或提示消失就換回來。
        // 圖示同提示列（mic.badge.exclamationmark 不是系統有的 SF Symbol，4.1～4.8.1 選單列在這時是空白的）
        if recorder.isRecording {
            if let hint = recorder.levelHint { return hint.symbol }
            if recorder.micHint != nil || recorder.idlePrompt { return "mic.badge.xmark" }
            // 麥克風暫停中（R116.6）：在別的 app 裡也看得到
            return recorder.micPaused ? "mic.slash.circle.fill" : "record.circle.fill"
        }
        if runner.isBusy || queuedCount > 0 { return "waveform.circle.fill" }
        return "waveform"
    }

    /// 收音提醒第一次出現（R42.1、design §31.5）：拾音不是最前面的 app、或主視窗沒開時送通知，點了打開錄音中的會議。
    /// 每場每種最多一次由 Recorder 管；拾音在前面時只有錄音畫面和選單列的提示
    func levelHintAppeared(_ hint: Recorder.LevelHint) {
        // 錄音島打開時提醒在島上，不另外送通知（design §57.2、R81.4）
        guard let id = recorder.meetingId, !mainWindowInFront, !RecordingIsland.isEnabled else { return }
        notifier.levelHint(recorder.text(for: hint), kind: hint.rawValue, meetingId: id)
    }

    /// 用藍牙耳機的麥克風錄現場會議（design §38.4、R58.3）：通知的規則同收音提醒
    func micHintAppeared(_ hint: Recorder.MicHint) {
        guard let id = recorder.meetingId, !mainWindowInFront, !RecordingIsland.isEnabled else { return }
        notifier.levelHint(hint.text, kind: "bluetooth", meetingId: id)
    }

    private var mainWindowInFront: Bool {
        NSApp.isActive && NSApp.windows.contains { $0.isVisible && $0.identifier?.rawValue.hasPrefix("main") == true }
    }

    /// 換麥克風（design §38.2、§38.3、R58）：錄音中就接著用新的這支錄；沒在錄音時只改設定。提示讓人知道選到了
    func switchMicrophone(_ uid: String) {
        let monitor = MicrophoneMonitor.shared
        recorder.switchMicrophone(uid: uid)
        let name = monitor.resolve(uid)?.name ?? ""
        if recorder.isRecording {
            noticeMessage = uid.isEmpty ? String(localized: "已改用系統預設的麥克風（\(name)），之後的錄音也用系統預設")
                : String(localized: "已改用 \(name)，之後的錄音也用這支")
        } else {
            noticeMessage = uid.isEmpty ? String(localized: "之後的錄音用系統預設的麥克風（\(name)）")
                : String(localized: "之後的錄音用 \(name)")
        }
    }
}
