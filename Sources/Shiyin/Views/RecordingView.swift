import SwiftUI
import Translation

/// 錄音中的畫面（design §5.4、R2）：即時逐字稿＋我的筆記＋重點
struct RecordingPanel: View {
    @Environment(AppModel.self) private var model
    @Environment(\.textScale) private var scale
    let detail: MeetingDetail
    @State private var followLatest = true
    @State private var liveFollow = LiveFollow()
    @State private var screenDropTargeted = false
    /// 左右兩欄加起來的寬度（視窗大小變了才變）：右欄最寬能拉到多少（R154.7）
    @State private var columnsWidth: CGFloat = 0
    // 即時翻譯（R132、design §106.4）：開關、問過了沒、顯示方式
    @AppStorage(AppSettings.liveTranslationKey) private var translating = false
    @AppStorage(AppSettings.liveTranslationAskedKey) private var translationAsked = false
    @AppStorage(AppSettings.translationDisplayKey) private var display: TranslationDisplay = .translationFirst

    var body: some View {
        #if DEBUG
        let _ = DebugMetrics.bump("recordingPanelBody")
        #endif
        let recorder = model.recorder
        VStack(spacing: 0) {
            // 計時、音量每 0.05 秒變一次，只讓這一塊重算（design §21.12）
            Isolated { controls(recorder) }
            if let change = recorder.languageSwitch {
                // 自動偵測換了語言（design §18.8）：可以改回來
                HStack(spacing: 12) {
                    Label("聽起來是\(change.to.uiName)，即時逐字稿和會議語言已經改成\(change.to.uiName)", systemImage: "globe")
                    Spacer()
                    // 翻譯還關著、新的語言能翻（R132.6）
                    if translationAsked && !translating && LiveTranslator.pair(for: change.to) != nil {
                        Button("翻譯成\(LiveTranslator.targetName)") { model.setTranslation(true) }
                    }
                    Button("改回\(change.from.uiName)") { recorder.switchLanguage(to: change.from, source: .manual) }
                }
                .font(.callout)
                .padding(.horizontal, 16)
                .padding(.vertical, 8)
                .background(Color.signal.opacity(0.12))
            }
            if !translationAsked && LiveTranslator.pair(for: recorder.language) != nil && model.liveTranslator.status != .unavailable {
                // 第一次錄外語會議（R132.6、design §106.4）：問一次，選了就記住
                HStack(spacing: 12) {
                    Label("這場是\(recorder.language.uiName)會議，要即時翻譯成\(LiveTranslator.targetName)嗎？", systemImage: "translate")
                    Spacer()
                    Button("不用") { model.setTranslation(false) }
                    Button("翻譯") { model.setTranslation(true) }
                }
                .font(.callout)
                .padding(.horizontal, 16)
                .padding(.vertical, 8)
                .background(Color.signal.opacity(0.12))
            }
            if recorder.idlePrompt {
                // 忘了停止錄音（design §35.2、R48.1）
                HStack(spacing: 12) {
                    Label("好像沒人在說話了，要停止錄音嗎？再 15 分鐘沒人說話會自動停止。", systemImage: "moon.zzz")
                    Spacer()
                    Button("繼續錄") { recorder.continueAfterIdle() }
                    Button("停止錄音") { recorder.stop() }
                }
                .font(.callout)
                .padding(.horizontal, 16)
                .padding(.vertical, 8)
                .background(Color.signal.opacity(0.12))
            }
            if let countdown = recorder.stopCountdown {
                // 定時停止的時間到了、倒數中（design §84、R110.3）
                HStack(spacing: 12) {
                    TimelineView(.periodic(from: .now, by: 1)) { context in
                        Label(String(localized: "已到設定的時間，\(StopTimer.secondsLeft(countdown, now: context.date)) 秒後停止錄音"),
                              systemImage: "timer")
                    }
                    Spacer()
                    Button("繼續錄") { model.continueAfterStopTimer() }
                        .help("取消定時停止，照常錄下去")
                    Button("停止並轉錄") { recorder.stop() }
                }
                .font(.callout)
                .padding(.horizontal, 16)
                .padding(.vertical, 8)
                .background(Color.signal.opacity(0.12))
            }
            if let problem = model.screenshotProblem {
                // 截不到圖（design §83.2、R109.3）
                HStack(spacing: 12) {
                    Label(problem == .denied ? "要允許拾音「錄製螢幕」才能截圖。貼上、拖進來的圖片不需要這個權限。"
                                             : "剛允許的權限要重新打開拾音才會生效，錄完這場再重新打開。",
                          systemImage: "camera.viewfinder")
                    Spacer()
                    if problem == .denied {
                        Button("打開系統設定") { Recorder.openPrivacySettings("Privacy_ScreenCapture") }
                            .primaryActionStyle()
                    }
                    Button("知道了") { model.screenshotProblem = nil }
                }
                .font(.callout)
                .padding(.horizontal, 16)
                .padding(.vertical, 8)
                .background(Color.signal.opacity(0.12))
            }
            if let hint = recorder.micHint {
                // 用藍牙耳機的麥克風錄現場會議（design §38.4、R58.3）
                HStack(spacing: 12) {
                    Label(hint.text, systemImage: "headphones")
                    Spacer()
                    if let builtIn = hint.builtIn {
                        Button("改用 \(builtIn.name)") { model.switchMicrophone(builtIn.uid) }
                            .primaryActionStyle()
                            .help("錄音不會中斷，接著用這支麥克風錄；之後的錄音也用這支")
                    }
                    Button("知道了") { recorder.dismissMicHint() }
                        .help("這場錄音不再提示這件事")
                }
                .font(.callout)
                .controlSize(.small)
                .padding(.horizontal, 16)
                .padding(.vertical, 8)
                .background(Color.signal.opacity(0.12))
            }
            if let hint = recorder.levelHint {
                // 收音提醒（design §26.1）
                HStack(spacing: 12) {
                    Label(recorder.text(for: hint), systemImage: hint.symbol)
                    Spacer()
                    if hint == .systemDenied {
                        // 錄不到電腦聲音（design §51.1、R75.2）：允許之後拾音自己接上，不用重新開始錄音
                        Button("打開系統設定") { Recorder.openPrivacySettings("Privacy_AudioCapture") }
                            .primaryActionStyle()
                            .help("允許之後，拾音會自己接上電腦的聲音")
                    }
                    Button("知道了") { recorder.dismissLevelHint() }
                        .help("這場錄音不再提示這件事")
                }
                .font(.callout)
                .padding(.horizontal, 16)
                .padding(.vertical, 8)
                .background(Color.signal.opacity(0.12))
            }
            Divider()
            // 不用 HSplitView：它在 NavigationSplitView 裡會把內容撐到視窗的預設寬度，視窗窄的時候左右被切掉
            HStack(spacing: 0) {
                VStack(spacing: 0) {
                    // 「即時逐字稿」和「翻譯」選單（R132、design §106.4）
                    LiveTranscriptHeader(recorder: recorder)
                    Isolated { liveTranscript(recorder) }
                }
                    .frame(minWidth: 300, maxWidth: .infinity)
                    // 拖進來的圖片是這個時間點的畫面（design §83.3）；其他檔案照主視窗的規則（參考文件、匯入）
                    .dropDestination(for: URL.self) { urls, _ in
                        let images = urls.filter { DocumentReader.kind(of: $0) == .image }
                        let others = urls.filter { DocumentReader.kind(of: $0) != .image }
                        if !images.isEmpty { model.addScreensHere(images.compactMap(ScreenImages.load)) }
                        if !others.isEmpty { model.requestImport(others) }
                        return true
                    } isTargeted: { screenDropTargeted = $0 }
                    .overlay {
                        if screenDropTargeted {
                            RoundedRectangle(cornerRadius: 12)
                                .strokeBorder(Color.celadon, style: StrokeStyle(lineWidth: 2, dash: [7, 5]))
                                .overlay(alignment: .bottom) {
                                    Label("放開就加到 \(TimeFormat.string(model.recorder.elapsed)) 的畫面", systemImage: "photo.badge.plus")
                                        .font(.callout)
                                        .padding(.horizontal, 12).padding(.vertical, 6)
                                        .background(.regularMaterial, in: Capsule())
                                        .padding(16)
                                }
                                .padding(6)
                                .allowsHitTesting(false)
                        }
                    }
                // 右欄「我的筆記｜提問」（design §129.1、R154.1）：只換右欄，左欄的即時逐字稿不動；左邊的分隔線可以拖寬（R154.7）
                RecordingSideColumn(detail: detail, available: columnsWidth)
            }
            // 右欄是固定寬：兩欄的最小寬不往上傳，不然存的寬度會把視窗撐大、縮視窗時卡住（右欄照量到的寬度夾，排得下）
            .frame(minWidth: 0, maxWidth: .infinity, alignment: .leading)
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { columnsWidth = $0 }
        }
    }

    @ViewBuilder
    private func controls(_ recorder: Recorder) -> some View {
        let warning = warning(recorder)
        HStack(spacing: 14) {
            HStack(spacing: 8) {
                Circle().fill(recorder.isPaused ? Color.secondary : .red).frame(width: 10, height: 10)
                Text(recorder.isPaused ? "已暫停" : "錄音中")
                RecorderClock(recorder: recorder).foregroundStyle(.secondary)
            }
            .font(.title3)
            // 定時停止（design §84、R110）：跟麥克風選單一起先縮（放不下時只留圖示），按鈕的字留到最後
            StopTimerMenu()
                .layoutPriority(-1)
            if recorder.hasMic {
                micStatus(recorder)
                // 正在用哪一支麥克風，點一下可以換（design §38.3、R58.2）；視窗窄的時候先縮這個
                MicrophoneMenu(recorder: recorder)
                    .frame(maxWidth: 180, alignment: .leading)
                    .layoutPriority(-1)
            }
            if recorder.hasSystem {
                Label { RecorderMeter(recorder: recorder, system: true) } icon: { Image(systemName: "speaker.wave.2") }
                    .help("電腦播放的聲音（線上會議的對方）")
            }
            Spacer(minLength: 0)
            // 視窗窄的時候（側邊欄打開、視窗寬 960）按鈕只留圖示，說明放在滑鼠提示。
            // 英文的字比較長，中間多一層：暫停、標記只留圖示，「停止並轉錄」保留文字
            ViewThatFits(in: .horizontal) {
                actionButtons(recorder).labelStyle(.titleAndIcon)
                HStack(spacing: 14) {
                    HStack(spacing: 14) { pauseButton(recorder); bookmarkButton(recorder); screenshotButton; subtitleButton }.labelStyle(.iconOnly)
                    stopButton(recorder).labelStyle(.titleAndIcon)
                }
                .fixedSize()
                actionButtons(recorder).labelStyle(.iconOnly)
            }
        }
        .padding(.horizontal, 20)
        .padding(.top, 12)
        .padding(.bottom, warning == nil ? 12 : 8)
        if let warning {
            // 自己一列：原本疊在下緣往下挪 14 點，壓到下面的提示條、「即時逐字稿」那一列
            Label(warning, systemImage: "exclamationmark.triangle.fill")
                .font(.caption)
                .foregroundStyle(Color.signal)
                .lineLimit(2)
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(.horizontal, 20)
                .padding(.bottom, 10)
        }
    }

    /// 麥克風的音量；麥克風＋電腦聲音時麥克風圖示可以單獨暫停、繼續錄麥克風（design §90、R116）
    @ViewBuilder
    private func micStatus(_ recorder: Recorder) -> some View {
        if recorder.canPauseMic {
            HStack(spacing: 6) {
                Button { recorder.setMicPaused(!recorder.micPaused) } label: {
                    Image(systemName: recorder.micPaused ? "mic.slash" : "mic").frame(minWidth: 20, minHeight: 20).contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help(recorder.micPaused ? "繼續錄麥克風（⇧⌘M）" : "暫停麥克風：只錄電腦聲音（⇧⌘M）。用喇叭開會時避免錄到回音，同一個房間的人說話也不會錄到")
                .accessibilityLabel(recorder.micPaused ? "繼續錄麥克風" : "暫停麥克風")
                if recorder.micPaused {
                    Text("麥克風已暫停").foregroundStyle(.secondary).lineLimit(1)
                } else {
                    RecorderMeter(recorder: recorder, system: false).help("麥克風音量")
                }
            }
        } else {
            Label { RecorderMeter(recorder: recorder, system: false) } icon: { Image(systemName: "mic") }
                .help("麥克風音量")
        }
    }

    private func actionButtons(_ recorder: Recorder) -> some View {
        HStack(spacing: 14) {
            pauseButton(recorder)
            bookmarkButton(recorder)
            screenshotButton
            subtitleButton
            stopButton(recorder)
        }
        .fixedSize()
    }

    private func pauseButton(_ recorder: Recorder) -> some View {
        Button(recorder.isPaused ? "繼續" : "暫停", systemImage: recorder.isPaused ? "play.fill" : "pause.fill") {
            recorder.isPaused ? recorder.resume() : recorder.pause()
        }
        .help(recorder.isPaused ? "繼續錄音（⇧⌘P）" : "暫停錄音（⇧⌘P）")
    }

    private func bookmarkButton(_ recorder: Recorder) -> some View {
        Button("標記重點", systemImage: "star") {
            model.addBookmark(at: recorder.elapsed, meetingId: detail.meeting.id)
            model.noticeMessage = String(localized: "已標記 \(TimeFormat.string(recorder.elapsed)) 為重點")
        }
        .help("標記這個時間點（⌘B），整理時會被當成重點")
    }

    /// 會議中的畫面（R109.1）：截游標所在的螢幕，拾音自己的視窗不會進去
    private var screenshotButton: some View {
        Button("截圖", systemImage: "camera.viewfinder") { model.captureScreen() }
            .help("截下游標所在的螢幕（⇧⌘S；在其他 app 裡按 \(GlobalHotKey.Key.screenshot.display)），整理時會一起參考")
    }

    /// 字幕視窗（R132.7、design §106.4）：開著時圖示填滿、加淡灰底
    private var subtitleButton: some View {
        Button("字幕", systemImage: model.subtitlesVisible ? "captions.bubble.fill" : "captions.bubble") { model.toggleSubtitles() }
            .background(Color.primary.opacity(model.subtitlesVisible ? 0.1 : 0), in: RoundedRectangle(cornerRadius: 6))
            .help("浮動的字幕視窗，開其他 app、全螢幕時也看得到（\(GlobalHotKey.Key.subtitle.display)）")
            .accessibilityValue(model.subtitlesVisible ? MeetingLanguage.ui(zh: "已打開", en: "On") : MeetingLanguage.ui(zh: "已關閉", en: "Off"))
    }

    private func stopButton(_ recorder: Recorder) -> some View {
        Button("停止並轉錄", systemImage: "stop.fill") { recorder.stop() }
            .buttonStyle(.borderedProminent)
            .tint(.red)
            .help("停止錄音，開始正式轉錄")
    }

    private func warning(_ recorder: Recorder) -> String? {
        if let warning = recorder.deviceWarning { return warning }
        // 錄不到電腦聲音的提示（design §51.1）出現時不再講一次
        if recorder.hasSystem && recorder.systemSilent && recorder.levelHint != .systemDenied {
            return String(localized: "超過 15 秒沒有收到系統聲音：請確認線上會議有聲音，並在「系統設定 → 隱私權與安全性 → 錄製螢幕與系統錄音」允許拾音")
        }
        return recorder.liveStatus.isEmpty ? nil : recorder.liveStatus
    }

    private func liveTranscript(_ recorder: Recorder) -> some View {
        #if DEBUG
        DebugMetrics.bump("liveTranscriptBuild")
        #endif
        // 每個重點只標在一段上：開始時間不晚於它的最後一段
        let starred = Set(detail.bookmarks.compactMap { mark in recorder.liveLines.last(where: { $0.start <= mark.time })?.id })
        // 截好的畫面插在當下的位置（選了「插在即時逐字稿裡」，design §83.4）
        let placement = ScreenPlacement.place(detail.screens, starts: recorder.liveLines.map(\.start))
        // 麥克風暫停的時段（R116.7）：還沒繼續的那段也放
        let pauses = MicPausePlacement.place(recorder.micPauses, starts: recorder.liveLines.map(\.start))
        // 翻好的句子（R132.1）：一句翻完才變一次；翻譯關著時不放
        let translations = translating ? model.liveTranslator.translations : [:]
        let display = display
        // 點了錄音中回答的出處（design §129.1）：那一句亮一下；點的時候才變
        let highlight = model.liveHighlight
        return ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 8) {
                    if recorder.liveLines.isEmpty && recorder.volatileText.isEmpty {
                        Text(AppSettings.liveTranscription ? "開始說話後，逐字稿會即時出現在這裡。" : "即時逐字稿已在設定中關閉，錄音結束後會正式轉錄。")
                            .foregroundStyle(.secondary)
                    }
                    ForEach(Array(recorder.liveLines.enumerated()), id: \.element.id) { index, line in
                        if let screens = placement.before[index] {
                            ForEach(screens) { ScreenRow(screen: $0, compact: true) }
                        }
                        if let paused = pauses.before[index] {
                            ForEach(paused, id: \.start) { MicPauseRow(pause: $0, timeWidth: 52, spacing: 12, inset: 0) }
                        }
                        HStack(alignment: .firstTextBaseline, spacing: 12) {
                            Text(TimeFormat.string(line.start)).contentFont(.callout, monospacedDigit: true).foregroundStyle(.secondary)
                                .frame(width: 52 * scale, alignment: .trailing)
                            LiveLineText(text: line.text, translation: translations[line.id], display: display)
                                .textSelection(.enabled)
                            if starred.contains(line.id) {
                                Image(systemName: "star.fill").foregroundStyle(Color.signal).contentFont(.caption)
                            }
                        }
                        .background {
                            // 底色往外多 4 點，不改這一句的排版
                            if highlight == line.id { RoundedRectangle(cornerRadius: 6).fill(Color.signal.opacity(0.18)).padding(-4) }
                        }
                        .id(line.id)
                    }
                    ForEach(placement.trailing) { ScreenRow(screen: $0, compact: true) }
                    ForEach(pauses.trailing, id: \.start) { MicPauseRow(pause: $0, timeWidth: 52, spacing: 12, inset: 0) }
                    // 還沒定稿的文字一直在變，只讓這一行重算，不拖著整份即時逐字稿（design §21.12）
                    Isolated {
                        let volatileTranslation = translating ? model.liveTranslator.volatile?.text : nil
                        if !recorder.volatileText.isEmpty {
                            HStack(alignment: .firstTextBaseline, spacing: 12) {
                                Text("…").frame(width: 52 * scale, alignment: .trailing).foregroundStyle(.tertiary)
                                // 辨識中的那一行也先翻（R132.4），整行淡一點
                                LiveLineText(text: recorder.volatileText, translation: volatileTranslation, display: display)
                                    .opacity(0.6)
                            }
                            .id("volatile")
                            .onChange(of: [recorder.volatileText.count, volatileTranslation?.count ?? 0]) { _, _ in
                                guard followLatest else { return }
                                proxy.scrollTo("bottom", anchor: .bottom)
                            }
                        }
                    }
                    Color.clear.frame(height: 1).id("bottom")
                }
                .contentFont()   // 文字大小（design §38.5）
                .padding(20)
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            // 使用者往回看時不要自動捲動（R2.2）：看捲動的位置。往上捲（內容沒有變短）就不跟了，回到底部再跟。
            // 位置每一點變化都在排版途中算，只有「跟不跟」變了才觸發動作，狀態等這一輪排版結束再改：
            // 每次都觸發、當下改狀態，長逐字稿的排版會一直重來，AppKit 丟例外整個 app 結束（design §25.4）
            .onScrollGeometryChange(for: Bool.self) { geometry in
                #if DEBUG
                DebugMetrics.bump("liveScrollTransform")
                #endif
                return liveFollow.update(offset: geometry.contentOffset.y, content: geometry.contentSize.height,
                                         bottom: geometry.visibleRect.maxY)
            } action: { _, follow in
                #if DEBUG
                DebugMetrics.bump("liveScrollAction")
                #endif
                DispatchQueue.main.async { if followLatest != follow { followLatest = follow } }
            }
            // 新的一句、截圖、翻好一句（那一句變高）：跟著最新時捲到底。不用動畫：捲動的動畫還沒跑完、內容又變高再捲一次時，
            // 前一個動畫會把位置往回拉一點，被當成使用者往上捲，就停在舊的地方（GitHub #45）
            .onChange(of: [recorder.liveLines.count, detail.screens.count, translations.count]) { _, _ in
                guard followLatest else { return }
                proxy.scrollTo("bottom", anchor: .bottom)
            }
            // 點了錄音中回答的出處（R154.2）：不再跟著最新（同使用者往上捲，「回到最新」照舊），把那一句捲到中間
            .onChange(of: model.liveJump) { _, jump in
                guard let jump else { return }
                liveFollow.following = false
                followLatest = false
                proxy.scrollTo(jump.line, anchor: .center)
            }
            .overlay(alignment: .bottomTrailing) {
                if !followLatest {
                    Button("回到最新", systemImage: "arrow.down") {
                        proxy.scrollTo("bottom", anchor: .bottom)
                        liveFollow.following = true
                        followLatest = true
                    }
                    .padding(12)
                }
            }
        }
    }
}

/// 錄音畫面右欄的分頁（design §129.1）；state 的 sideTab 用 rawValue（Windows 同名）
enum RecordingSideTab: String, CaseIterable, Identifiable {
    case notes, ask
    var id: String { rawValue }
    var label: String {
        switch self {
        case .notes: return String(localized: "我的筆記")
        case .ask: return String(localized: "提問")
        }
    }
}

/// 右欄的寬度（R154.7、design §129.1）：點數；available 是左右兩欄加起來的寬度
enum RecordingSideWidth {
    static let standard: Double = 300
    static let minimum: Double = 260
    /// 即時逐字稿至少留這麼寬
    static let transcriptMinimum: Double = 360
    /// 即時逐字稿最窄（左欄的 minWidth）：視窗窄到一般寬也放不下時，右欄縮到逐字稿剩這麼寬
    static let transcriptFloor: Double = 300
    /// 比一般寬這麼多才算「寬」（按鈕、雙擊回一般）
    static let wideThreshold: Double = 20

    /// 視窗放得下的最寬：即時逐字稿留 360；兩欄加起來放不下逐字稿 300＋一般寬時，右欄縮到放得下（最窄 260）。
    /// 還沒量到兩欄的寬度時最多一般寬（右欄是固定寬，照存的寬度排會先把視窗撐大）
    static func maximum(available: Double) -> Double {
        guard available > 0 else { return standard }
        return max(minimum, min(max(standard, available - transcriptMinimum - 1), available - transcriptFloor - 1))
    }
    static func clamped(_ width: Double, available: Double) -> Double {
        min(max(width, minimum), maximum(available: available))
    }
    /// 「寬」：兩欄各一半，至少比一般寬 120；放不下就最寬
    static func wide(available: Double) -> Double {
        clamped(max(available / 2, standard + 120), available: available)
    }
    static func isWide(_ width: Double) -> Bool { width > standard + wideThreshold }
    /// 視窗窄到放不寬
    static func canWiden(available: Double) -> Bool { isWide(wide(available: available)) }
    /// 雙擊分隔線、按標題列的按鈕：寬的回一般，不然變寬
    static func toggled(_ width: Double, available: Double) -> Double {
        isWide(width) ? standard : wide(available: available)
    }
    #if DEBUG
    /// 最近一次量到的兩欄寬度（DEBUG 的 recordingside wide、state 用）
    @MainActor static var lastAvailable: Double = 0
    #endif
}

/// 錄音畫面的右欄（R154.1、R154.7）：左邊緣的分隔線可以拖寬、雙擊切換；標題列右邊的按鈕同雙擊。
/// 寬度只在這個 view 裡變，拖的時候不重算 RecordingPanel（§25）
struct RecordingSideColumn: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail
    let available: CGFloat
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @AppStorage(AppSettings.recordingSideWidthKey) private var stored = RecordingSideWidth.standard
    /// 拖的期間的寬度（放開才存；手勢被取消時自己歸零）
    @GestureState private var dragging: Double?

    var body: some View {
        let width = RecordingSideWidth.clamped(dragging ?? stored, available: Double(available))
        HStack(spacing: 0) {
            Divider()
                .overlay { handle(width) }
                .zIndex(1)
            VStack(alignment: .leading, spacing: 8) {
                HStack(spacing: 8) {
                    RecordingSideTabs(selection: Binding(get: { model.recordingSideTab }, set: { model.recordingSideTab = $0 }))
                    Spacer(minLength: 0)
                    let wide = RecordingSideWidth.isWide(width)
                    QuietIconButton(systemImage: wide ? "arrow.right.and.line.vertical.and.arrow.left" : "arrow.left.and.line.vertical.and.arrow.right",
                                    label: wide ? String(localized: "還原寬度") : String(localized: "加寬右欄"),
                                    help: wide ? String(localized: "還原寬度（也可以拖左邊的分隔線，或雙擊它）")
                                               : String(localized: "加寬右欄（也可以拖左邊的分隔線，或雙擊它）"),
                                    size: 13) { toggle(width) }
                        .disabled(!wide && !RecordingSideWidth.canWiden(available: Double(available)))
                        .padding(.vertical, -6)
                }
                switch model.recordingSideTab {
                case .notes:
                    Text("每換一行會自動加上當下的錄音時間；整理時會優先納入這些內容。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    UserNotesEditor(meetingId: detail.meeting.id!, initial: detail.meeting.userNotes) { model.recorder.elapsed }
                case .ask:
                    // 自己的 body：只看問答的清單、回答中的狀態（§25），不拖著錄音畫面重算
                    LiveAskPanel()
                }
            }
            .padding(16)
            .frame(width: width)
        }
        #if DEBUG
        .onChange(of: available, initial: true) { _, new in RecordingSideWidth.lastAvailable = Double(new) }
        #endif
    }

    /// 分隔線上 8 點寬的拖曳區（往左只多 2 點，不蓋到即時逐字稿的捲軸）：滑過游標變左右箭頭，拖了調寬度、雙擊切換；輔助使用可以上下調
    private func handle(_ width: Double) -> some View {
        // 開始拖時的寬度：拖的期間存的值不變
        let base = RecordingSideWidth.clamped(stored, available: Double(available))
        return Color.clear
            .frame(width: 8)
            .contentShape(Rectangle())
            .offset(x: 2)
            .pointerStyle(.columnResize)
            .gesture(
                // 移動 3 點以上才算拖（雙擊時手抖一下不會變成拖、改到寬度）；右欄在右邊，往左拖是變寬
                DragGesture(minimumDistance: 3, coordinateSpace: .global)
                    .updating($dragging) { value, state, _ in
                        state = RecordingSideWidth.clamped(base - value.translation.width, available: Double(available))
                    }
                    .onEnded { value in
                        stored = RecordingSideWidth.clamped(base - value.translation.width, available: Double(available))
                    }
            )
            .onTapGesture(count: 2) { toggle(width) }
            .accessibilityElement()
            .accessibilityLabel(Text("右欄寬度"))
            .accessibilityValue(Text(verbatim: "\(Int(width))"))
            .accessibilityAdjustableAction { direction in
                let step: Double = direction == .increment ? 40 : direction == .decrement ? -40 : 0
                stored = RecordingSideWidth.clamped(width + step, available: Double(available))
            }
    }

    private func toggle(_ width: Double) {
        // 放不寬時（按鈕是停用的）雙擊也不做事：不然會把存的寬度改成照窄視窗夾過的值
        guard RecordingSideWidth.isWide(width) || RecordingSideWidth.canWiden(available: Double(available)) else { return }
        let next = RecordingSideWidth.toggled(width, available: Double(available))
        withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.18)) { stored = next }
    }
}

/// 右欄上方「我的筆記｜提問」（design §129.1）：同會議頁的分頁（§102.1），選到的淡灰圓角底、沒選到灰字；
/// 字同左欄的「即時逐字稿」，兩欄的標題對齊
struct RecordingSideTabs: View {
    @Binding var selection: RecordingSideTab
    @State private var hovered: RecordingSideTab?

    var body: some View {
        HStack(spacing: 2) {
            ForEach(RecordingSideTab.allCases) { tab in
                let selected = tab == selection
                Button { selection = tab } label: {
                    Text(tab.label)
                        .font(.songti(16))
                        .foregroundStyle(selected ? Color.primary : Color.secondary)
                        .padding(.horizontal, 8)
                        .padding(.vertical, 2)
                        .background(selected ? Color.primary.opacity(0.09) : hovered == tab ? Color.primary.opacity(0.05) : .clear,
                                    in: RoundedRectangle(cornerRadius: 7))
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .onHover { hovered = $0 ? tab : (hovered == tab ? nil : hovered) }
                .accessibilityAddTraits(selected ? .isSelected : [])
            }
        }
        // 第一個字對齊下面的內容；上下的內距抵掉，跟左欄的標題同一條線
        .padding(.leading, -8)
        .padding(.vertical, -2)
        .accessibilityElement(children: .contain)
        .accessibilityLabel(Text("分頁"))
    }
}

/// 錄音中提問（design §129.1、R154）：這場錄音中問過的問答、輸入框；出處點了即時逐字稿捲過去。
/// 自己的 body 只看 liveQuestions、asking、hasLiveLines（送出、回答回來、第一句定稿時才變），不讀即時逐字稿（§25）
struct LiveAskPanel: View {
    @Environment(AppModel.self) private var model
    @Environment(\.snapshotMode) private var snapshotMode
    @State private var question = ""
    @State private var follow = AskFollow()

    private var asking: Bool { if case .live = model.asking { true } else { false } }
    private static var caption: String { String(localized: "根據即時逐字稿：錯字還沒校正、還沒分說話者") }

    var body: some View {
        #if DEBUG
        let _ = DebugMetrics.bump("liveAskPanelBody")
        #endif
        VStack(alignment: .leading, spacing: 8) {
            if snapshotMode {
                list(nil)
                Spacer(minLength: 0)
            } else {
                ScrollViewReader { proxy in
                    ScrollView { list(proxy) }
                        .onChange(of: model.liveQuestions.count) { old, new in
                            if new > old, let last = model.liveQuestions.last?.id { withAnimation { proxy.scrollTo(last, anchor: .top) } }
                        }
                        .followingAsk(follow, asking: asking && model.askStream.request?.replacing == nil, proxy: proxy)
                }
            }
            input
        }
        .onAppear {
            // 換到「我的筆記」再回來，打到一半的問題還在；停止錄音後在會議頁的提問接著打
            question = restored(model.recorder.meetingId.map(model.askDraft) ?? question)
        }
        .onChange(of: question) { _, text in if let id = model.recorder.meetingId { model.askDrafts[id] = text } }
        .onChange(of: model.askRestore) { question = restored(question) }
        .onDisappear { if let id = model.recorder.meetingId { model.clearAskFailure(.live(id)) } }
    }

    /// 還沒出字就停止的那一題：問題放回輸入框（R161.3）
    private func restored(_ typed: String) -> String {
        // 只拿這場的（停止時是別場、或已經離開錄音畫面的，不放進這場的輸入框）
        guard let restore = model.askRestore, case .live(let id) = restore.target, id == model.recorder.meetingId else { return typed }
        model.askRestore = nil
        return restore.putBack(over: typed)
    }

    /// 這場錄音失敗的那一題（R161.4）：上一場錄音失敗、沒清掉的不顯示在這裡（按重試會問到上一場；2026-12-15 發版前的 code review）
    private var failure: AskFailure? {
        guard let failure = model.askFailure, failure.request.replacing == nil, case .live(let id) = failure.request.target,
              id == model.recorder.meetingId else { return nil }
        return failure
    }

    private func list(_ proxy: ScrollViewProxy?) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            if model.liveQuestions.isEmpty && !asking && failure == nil {
                Text("問這場會議到目前為止說過的內容。回答根據即時逐字稿，點時間點就捲到那一句。")
                    .contentFont(.callout)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            ForEach(model.liveQuestions) { record in
                QuestionView(record: record, isLast: record.id == model.liveQuestions.last?.id, caption: Self.caption) { time in
                    model.jumpLive(to: time)
                }
                .id(record.id)
            }
            // 新問的那一題（重新回答的畫在原本的位置）、失敗的那一題（R161.1、R161.4）
            if asking, model.askStream.request?.replacing == nil {
                StreamingQuestionView(caption: Self.caption, onCitation: { model.jumpLive(to: $0) },
                                      onGrow: { if follow.following { proxy?.scrollTo("asking", anchor: .top) } }).id("asking")
            } else if let failure {
                FailedQuestionView(failure: failure).id("failure")
            }
        }
        .contentFont()   // 文字大小（design §38.5）
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    /// 輸入框和「提問」；不能問時停用、寫原因（R154.3）。整理工具的問題同會議頁用警示的樣子，其他是一般的灰字
    private var input: some View {
        let reason = model.liveAskUnavailableReason
        let providerProblem = reason != nil && reason == model.askUnavailableReason
        return VStack(alignment: .leading, spacing: 6) {
            quickQuestions(reason)
            if let reason {
                if providerProblem {
                    Label(reason, systemImage: "exclamationmark.triangle").font(.caption).foregroundStyle(Color.signal)
                        .fixedSize(horizontal: false, vertical: true)
                } else {
                    Text(reason).font(.caption).foregroundStyle(.secondary)
                }
            }
            HStack(alignment: .bottom, spacing: 8) {
                // 右欄窄：輸入框獨佔一行、兩行起，送出是框內的 ↑（R154.8）
                AskComposer(placeholder: String(localized: "問到目前為止的內容"), text: $question, minLines: 2,
                            canSubmit: canSubmit(reason), disabled: reason != nil, onSubmit: submit)
                if !model.liveQuestions.isEmpty {
                    // 同會議頁的提問（R105.5）：「⋯」清除這場的問答紀錄
                    FloatingMenuDropdown(name: String(localized: "更多"), chevron: false, help: String(localized: "更多"), entries: {
                        [.action(String(localized: "清除問答紀錄…"), icon: "trash", destructive: true, {
                            if let id = model.recorder.meetingId {
                                model.confirmClearQuestions(meetingId: id, count: model.liveQuestions.count) { model.loadLiveQuestions() }
                            }
                        })]
                    }) {
                        Image(systemName: "ellipsis").frame(width: 18, height: 18)
                    }
                    .foregroundStyle(.secondary)
                    .padding(.bottom, 8)
                }
            }
        }
    }

    /// 常用的問題（R162.4）：點了直接問；不能問、正在回答時停用，提示寫原因
    private func quickQuestions(_ reason: String?) -> some View {
        let blocked = reason ?? (model.asking != nil ? String(localized: "正在回答上一個問題") : nil)
        return FlowLayout(spacing: 6) {
            ForEach(LiveAsk.quickQuestions, id: \.label) { item in
                Button(item.label) { model.askLive(item.question) }
                    .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                    .disabled(blocked != nil)
                    .help(blocked ?? item.question)
            }
        }
    }

    private func canSubmit(_ reason: String?) -> Bool {
        reason == nil && model.asking == nil && !question.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }

    private func submit() {
        guard canSubmit(model.liveAskUnavailableReason) else { return }
        if model.askLive(question) { question = "" }
    }
}

/// 即時逐字稿要不要跟著最新（R2.2、design §25）：捲動的位置一變就算一次，記著上一次的位置；
/// 不是 @Observable，在排版途中改它不會讓畫面重算
final class LiveFollow {
    var following = true
    /// 離底部多少點以內還算在最底下
    private let slack: CGFloat
    private var last: (offset: CGFloat, content: CGFloat)?

    init(slack: CGFloat = 40) { self.slack = slack }

    /// offset 捲了多少、content 內容多高、bottom 看得到的底部在哪
    func update(offset: CGFloat, content: CGFloat, bottom: CGFloat) -> Bool {
        defer { last = (offset, content) }
        if bottom >= content - slack {
            following = true
        } else if let last, offset < last.offset - 1, content >= last.content {
            following = false
        }
        return following
    }
}

/// 錄音的經過時間：在自己的 body 裡讀，整秒變了只重算這一個 Text（design §25）
struct RecorderClock: View {
    let recorder: Recorder
    var body: some View { Text(TimeFormat.string(Double(recorder.elapsedSeconds))).monospacedDigit() }
}

/// 錄音的音量條（design §25）：AppKit 的 view 自己定時讀音量，不經過 SwiftUI 的更新。
/// DEBUG 截圖（ImageRenderer 畫不出 AppKit 的 view）時用 SwiftUI 的 VUMeter
struct RecorderMeter: View {
    @Environment(\.snapshotMode) private var snapshotMode
    let recorder: Recorder
    let system: Bool
    var segments = 14

    var body: some View {
        if snapshotMode {
            VUMeter(level: system ? recorder.systemLevel : recorder.micLevel, segments: segments)
        } else {
            LevelMeter(segments: segments) { [recorder, system] in system ? recorder.systemLevel : recorder.micLevel }
        }
    }
}

/// 讓內容在自己的 body 裡算：裡面讀到、一直在變的資料（計時、音量、播放位置、還沒定稿的文字）
/// 只會讓這一塊重算，不會拖著外面整個畫面一起重算（design §21.12）
struct Isolated<Content: View>: View {
    @ViewBuilder let content: () -> Content
    var body: some View { content() }
}

/// 即時逐字稿上方一列（R132.1、design §106.4）：左邊「即時逐字稿」，右邊能翻時是「翻譯」選單。
/// 翻譯的開始、新的句子跟著錄音走（AppModel，§106.3），這裡只放語言下載的系統確認
struct LiveTranscriptHeader: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.liveTranslationKey) private var on = false
    let recorder: Recorder

    var body: some View {
        let translator = model.liveTranslator
        // 標題同右邊的「我的筆記」，兩欄的標題對齊
        HStack(alignment: .firstTextBaseline, spacing: 10) {
            Text("即時逐字稿").font(.songti(16))
            Spacer(minLength: 0)
            if LiveTranslator.pair(for: recorder.language) != nil && translator.status != .unavailable {
                Group {
                    if case .failed(let reason) = translator.status {
                        Text("翻譯暫時無法使用：\(reason)").lineLimit(1).truncationMode(.tail)
                    } else if on && translator.downloadConfiguration != nil {
                        Text("正在準備翻譯的語言…")
                    }
                }
                .font(.callout)
                .foregroundStyle(.secondary)
                TranslationMenu().font(.callout)
            }
        }
        .padding(.horizontal, 20)
        .padding(.top, 16)
        .frame(maxWidth: .infinity)
        // 語言還沒下載：打開開關時跳出系統的下載確認（design §106.3）
        .translationTask(translator.downloadConfiguration) { session in
            do {
                try await session.prepareTranslation()
                translator.downloadFinished(true)
            } catch {
                translator.downloadFinished(false)
            }
        }
    }
}

/// 即時逐字稿的一句（design §106.4）：照顯示方式排原文和譯文；原文用會議語言的字型
struct LiveLineText: View {
    let text: String
    let translation: String?
    let display: TranslationDisplay

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            if let translation {
                switch display {
                case .translationFirst:
                    Text(translation).fixedSize(horizontal: false, vertical: true)
                    Text(text).contentFont(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true).meetingText()
                case .originalFirst:
                    Text(text).fixedSize(horizontal: false, vertical: true).meetingText()
                    Text(translation).contentFont(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                case .translationOnly:
                    Text(translation).fixedSize(horizontal: false, vertical: true)
                }
            } else {
                // 還沒有譯文：原文照常（只看翻譯時灰色），譯文來了再換
                Text(text).foregroundStyle(display == .translationOnly ? .secondary : .primary)
                    .fixedSize(horizontal: false, vertical: true).meetingText()
            }
        }
    }
}
