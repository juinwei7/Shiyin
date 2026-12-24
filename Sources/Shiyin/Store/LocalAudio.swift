import Foundation

/// 本機只留最近的錄音（R152、design §127）：雲端（雲端紀錄、iCloud）已經有一份的錄音，超過天數、也這麼久沒用到的，
/// 這台就不留；要聽、要用到錄音時再從雲端下載
extension AppModel {
    /// 跑一次（啟動後、之後每 6 小時同資料保留；改了設定時）。回傳移走了哪幾場
    @discardableResult
    func offloadLocalAudio(now: Date = Date()) -> [Int64] {
        let days = AppSettings.localAudioDays
        guard days > 0, let candidates = try? db.offloadCandidates(before: now.addingTimeInterval(-Double(days) * 86_400)) else { return [] }
        var busy = (try? db.meetingsWithPendingJobs()) ?? []
        if recorder.isRecording, let recording = recorder.meetingId { busy.insert(recording) }
        var removed: [Int64] = []
        for (meeting, signature) in candidates {
            // 正在編輯、正在播的那場不動；檔案的簽章要跟雲端記的一樣（雲端那份就是這個檔）
            guard let id = meeting.id, !busy.contains(id), editingMeeting != id, applyingEdit != id,
                  !(selection == id && player.isPlaying),
                  CloudAudio.signature(meeting.audioURL) == signature,
                  (try? db.setCloudAudioOffloaded(id, signature: signature, removing: meeting.audioURL)) == true else { continue }
            removed.append(id)
        }
        guard !removed.isEmpty else { return removed }
        log.info("local audio: kept \(removed.count) recordings only in the cloud")
        CloudRecords.all.forEach { $0.refreshCounts() }
        reload()
        if let current = selection, removed.contains(current) { reloadDetail(forceAudio: true) }
        return removed
    }

    /// 要聽了（會議頁的「下載」、要用到錄音的動作）：改成等著下載，打開的那一邊馬上同步一輪（打開的那場排第一）。
    /// 那個帳號沒登入、同步沒打開的不改（改了也下載不到）
    func downloadCloudAudio(_ ids: [Int64]) {
        let reachable = ids.filter { !CloudRecords.anyStatus($0).isEmpty }
        guard (try? db.requestCloudAudio(reachable)) == true else { return }
        CloudRecords.all.forEach { $0.refreshCounts() }
        if let current = selection, ids.contains(current) { reloadDetail() }
        for channel in CloudRecords.all where channel.enabled { Task { await channel.sync() } }
    }

    /// 雲端的錄音換過（別台剪過）、這台的還是舊的，新的正在下載：照舊的重新轉錄、辨識說話者，會把剪掉的內容帶回來（design §117.4）
    func audioOutdated(_ id: Int64) -> Bool {
        CloudRecords.all.contains { channel in
            guard channel.enabled, let account = channel.account else { return false }
            return (try? db.cloudMeeting(id, account: account))?.audioPending == true
        }
    }

    /// 要用到錄音的動作（編輯會議、重新轉錄、重新辨識說話者）：錄音只在雲端時先開始下載、回傳要顯示的說明；有錄音是 nil
    func cloudAudioProblem(_ ids: [Int64]) -> String? {
        let inCloud = ids.filter { (try? db.audioInCloud($0)) == true }
        guard !inCloud.isEmpty else { return nil }
        guard inCloud.allSatisfy({ !CloudRecords.anyStatus($0).isEmpty }) else { return CloudRecordsText.audioNeedsSignIn }
        downloadCloudAudio(inCloud)
        return String(localized: "錄音在雲端，正在下載，好了再試一次")
    }
}
