import SwiftUI

/// 選單列圖示：閒置、錄音中、工作中三種狀態（R13.1）
struct MenuBarLabel: View {
    @Environment(AppModel.self) private var model
    /// 錄音島的設定（R81.8）：錄音中關掉時要馬上顯示時間，所以觀察這個值（RecordingIsland.isEnabled 是直接讀 UserDefaults，畫面不會跟著變）
    @AppStorage(AppSettings.recordingIslandKey) private var recordingIsland = true
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        label
            .onAppear {
                // 選單列圖示一直存在，用它提供「重新打開主視窗」的方法
                let open = openWindow
                if model.openMainWindow == nil {
                    model.openMainWindow = {
                        open(id: "main")
                        NSApp.activate()
                    }
                }
            }
    }
}

extension MenuBarLabel {
    /// 錄音中而且錄音島沒在顯示（關掉了、系統的動態島，R81.11）時，圖示旁邊加經過的時間：在別的 app 裡也看得到錄了多久
    @ViewBuilder
    private var label: some View {
        if model.recorder.isRecording, !recordingIsland {
            HStack(spacing: 4) {
                Image(systemName: model.menuBarSymbol)
                Text(TimeFormat.string(Double(model.recorder.elapsedSeconds))).monospacedDigit()
            }
        } else {
            Image(systemName: model.menuBarSymbol)
        }
    }
}

/// 選單內容（R13.2）
struct MenuBarContent: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            recording
            Divider()
            jobs
            Divider()
            VStack(alignment: .leading, spacing: 6) {
                Button("打開拾音") { model.openMainWindow?() }
                Button("使用說明") {
                    openWindow(id: "guide")
                    NSApp.activate()
                }
                Button("結束拾音") { NSApp.terminate(nil) }
            }
            .buttonStyle(.plain)
        }
        .padding(14)
        .frame(width: 290, alignment: .leading)
        .tint(.celadon)
    }

    @ViewBuilder
    private var recording: some View {
        let recorder = model.recorder
        if recorder.isRecording {
            VStack(alignment: .leading, spacing: 8) {
                HStack(spacing: 8) {
                    Circle().fill(recorder.isPaused ? Color.secondary : .red).frame(width: 8, height: 8)
                    Text(recorder.isPaused ? "已暫停" : "錄音中")
                    RecorderClock(recorder: recorder).foregroundStyle(.secondary)
                    Spacer()
                    Button(recorder.isPaused ? "繼續" : "暫停") { recorder.isPaused ? recorder.resume() : recorder.pause() }
                    Button("停止") { recorder.stop() }
                }
                // 定時停止（design §84、R110）
                Menu {
                    StopTimerMenuItems(model: model)
                } label: {
                    Label {
                        if let stopAt = recorder.stopAt { Text("\(StopTimer.label(stopAt)) 自動停止錄音") } else { Text("定時停止") }
                    } icon: {
                        Image(systemName: "timer")
                    }
                }
                .menuStyle(.borderlessButton)
                .controlSize(.small)
                .fixedSize()
                // 字幕視窗（R132.7、design §106.5）
                Toggle("字幕視窗（\(GlobalHotKey.Key.subtitle.display)）", isOn: Binding(get: { model.subtitlesVisible }, set: { model.setSubtitles($0) }))
                    .controlSize(.small)
                if recorder.hasMic {
                    if recorder.micPaused {
                        Label("麥克風已暫停", systemImage: "mic.slash").font(.caption).foregroundStyle(.secondary)
                    } else {
                        RecorderMeter(recorder: recorder, system: false, segments: 24)
                    }
                    HStack(spacing: 8) {
                        // 正在用哪一支麥克風（design §38.3）
                        if let device = recorder.micDevice {
                            Text("麥克風：\(device.name)").font(.caption).foregroundStyle(.secondary).lineLimit(1)
                        }
                        Spacer(minLength: 0)
                        // 單獨暫停麥克風、電腦聲音照錄（design §90、R116）
                        if recorder.canPauseMic {
                            Button(recorder.micPaused ? "繼續錄麥克風" : "暫停麥克風") { recorder.setMicPaused(!recorder.micPaused) }
                                .controlSize(.small)
                                .help(recorder.micPaused ? "繼續錄麥克風" : "暫停麥克風：只錄電腦聲音。用喇叭開會時避免錄到回音，同一個房間的人說話也不會錄到")
                        }
                    }
                }
                if recorder.hasSystem { RecorderMeter(recorder: recorder, system: true, segments: 24) }
                if recorder.idlePrompt {
                    // 忘了停止錄音（R48.1）：同錄音畫面
                    VStack(alignment: .leading, spacing: 6) {
                        Label("好像沒人在說話了，要停止錄音嗎？", systemImage: "moon.zzz")
                            .font(.caption)
                            .foregroundStyle(Color.signal)
                            .fixedSize(horizontal: false, vertical: true)
                        HStack {
                            Button("繼續錄") { recorder.continueAfterIdle() }
                            Button("停止錄音") { recorder.stop() }
                        }
                        .font(.caption)
                    }
                }
                if let countdown = recorder.stopCountdown {
                    // 定時停止的倒數（R110.3）：同錄音畫面
                    VStack(alignment: .leading, spacing: 6) {
                        TimelineView(.periodic(from: .now, by: 1)) { context in
                            Label(String(localized: "已到設定的時間，\(StopTimer.secondsLeft(countdown, now: context.date)) 秒後停止錄音"),
                                  systemImage: "timer")
                        }
                        .font(.caption)
                        .foregroundStyle(Color.signal)
                        HStack {
                            Button("繼續錄") { model.continueAfterStopTimer() }
                            Button("停止並轉錄") { recorder.stop() }
                        }
                        .font(.caption)
                    }
                }
                if let hint = recorder.micHint {
                    // 用藍牙耳機的麥克風錄現場會議（design §38.4）：同錄音畫面
                    VStack(alignment: .leading, spacing: 6) {
                        Label(hint.text, systemImage: "headphones")
                            .font(.caption)
                            .foregroundStyle(Color.signal)
                            .fixedSize(horizontal: false, vertical: true)
                        HStack {
                            if let builtIn = hint.builtIn {
                                Button("改用 \(builtIn.name)") { model.switchMicrophone(builtIn.uid) }
                            }
                            Button("知道了") { recorder.dismissMicHint() }
                        }
                        .font(.caption)
                    }
                }
                if let hint = recorder.levelHint {
                    // 收音提醒（R42.2）：跟錄音畫面同一句，「知道了」這場不再提示
                    VStack(alignment: .leading, spacing: 6) {
                        Label(recorder.text(for: hint), systemImage: hint.symbol)
                            .font(.caption)
                            .foregroundStyle(Color.signal)
                            .fixedSize(horizontal: false, vertical: true)
                        HStack {
                            if hint == .systemDenied {
                                Button("打開系統設定") { Recorder.openPrivacySettings("Privacy_AudioCapture") }
                            }
                            Button("知道了") { recorder.dismissLevelHint() }
                        }
                        .font(.caption)
                    }
                }
                if !recorder.volatileText.isEmpty || !recorder.liveLines.isEmpty {
                    Text(recorder.volatileText.isEmpty ? recorder.liveLines.last?.text ?? "" : recorder.volatileText)
                        .font(.caption).foregroundStyle(.secondary).lineLimit(2)
                }
            }
        } else {
            Button { model.startRecording() } label: {
                Label("開始錄音", systemImage: "record.circle")
            }
        }
    }

    @ViewBuilder
    private var jobs: some View {
        VStack(alignment: .leading, spacing: 8) {
            if let t = model.runner.running[.transcribe] {
                VStack(alignment: .leading, spacing: 4) {
                    Text(String(localized: "\(t.job.kind == .compress ? String(localized: "壓縮錄音") : t.stage.isEmpty ? String(localized: "轉錄") : t.stage)中：\(title(t.job.meetingId))")).lineLimit(1)
                    if let p = t.progress {
                        ProgressView(value: p).tint(.signal)
                    } else {
                        ProgressView().controlSize(.small)
                    }
                }
            }
            // 從網址匯入的下載（自己的線，design §131.8）：同轉錄那一列
            if let d = model.runner.running[.download] {
                VStack(alignment: .leading, spacing: 4) {
                    Text(String(localized: "\(d.stage.isEmpty ? MeetingLanguage.ui(zh: "下載", en: "Downloading") : d.stage)中：\(title(d.job.meetingId))")).lineLimit(1)
                    ProgressView(value: d.progress ?? 0).tint(.signal)
                }
            }
            // 整理線、輔助線（逐字稿校正）同時跑（design §21.2）
            ForEach([JobLane.llm, .assist], id: \.self) { lane in
                if let l = model.runner.running[lane] {
                    HStack(spacing: 8) {
                        ProgressView().controlSize(.small)
                        Text(llmStatus(l.job.kind, title(l.job.meetingId))).lineLimit(1)
                    }
                }
            }
            if model.queuedCount > 0 {
                Text("排隊中 \(model.queuedCount) 項").foregroundStyle(.secondary)
            }
            if !model.runner.isBusy && model.queuedCount == 0 {
                Text("目前沒有進行中的工作").foregroundStyle(.secondary)
            }
        }
        .font(.callout)
    }

    /// 整理那條線正在做什麼：整理、依回答修正、檢查可能聽錯的字
    private func llmStatus(_ kind: JobKind, _ title: String) -> String {
        switch kind {
        case .revise: return String(localized: "依回答修正中：\(title)")
        case .correct: return String(localized: "檢查可能聽錯的字：\(title)")
        case .nameSpeakers: return String(localized: "猜說話者：\(title)")
        default: return String(localized: "整理中：\(title)")
        }
    }

    private func title(_ meetingId: Int64) -> String {
        model.meetings.first { $0.id == meetingId }?.meeting.displayTitle ?? String(localized: "會議")
    }
}
