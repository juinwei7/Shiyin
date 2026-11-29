import Foundation

/// 即時翻譯和字幕視窗跟著錄音走（R132、design §106.3、§106.5）：主視窗關掉、在看別場會議時字幕照樣有翻譯
extension AppModel {
    /// 錄音開始：看這場的語言能不能翻、要不要翻；字幕視窗上次開著就打開
    func recordingStartedTranslation() {
        Task { await liveTranslator.start(language: recorder.language, enabled: AppSettings.liveTranslation) }
        syncSubtitles()
    }

    /// 翻譯的開關（選單、第一次問的提示列、錄音按鈕的選單；R132.1、R132.6）：錄音中馬上開始或停止
    func setTranslation(_ on: Bool) {
        AppSettings.setLiveTranslation(on)
        guard recorder.isRecording else { return }
        liveTranslator.setEnabled(on)
        if on { liveTranslator.enqueue(recorder.liveLines) }
    }

    func toggleSubtitles() { setSubtitles(!subtitlesVisible) }

    func setSubtitles(_ on: Bool) {
        UserDefaults.standard.set(on, forKey: AppSettings.subtitleWindowKey)
        syncSubtitles()
    }

    /// 錄音中、設定開著時顯示字幕視窗，其他時候收起（設定不變，下次錄音照上次）
    func syncSubtitles() {
        let show = recorder.isRecording && AppSettings.subtitleWindow
        if show { SubtitlePanel.shared.show(self) } else { SubtitlePanel.shared.hide() }
        if subtitlesVisible != show { subtitlesVisible = show }
    }
}
