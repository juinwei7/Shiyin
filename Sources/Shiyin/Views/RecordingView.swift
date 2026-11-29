import SwiftUI
import Translation

/// 錄音中的畫面（design §5.4、R2）：即時逐字稿＋我的筆記＋重點
struct RecordingPanel: View {
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.textScale) private var scale
    let detail: MeetingDetail
    @State private var followLatest = true
    @State private var liveFollow = LiveFollow()
    @State private var screenDropTargeted = false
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
                    Button("改回\(change.from.uiName)") { recorder.switchLanguage(to: change.from) }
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
                            .buttonStyle(.borderedProminent)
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
                            .buttonStyle(.borderedProminent)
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
                            .buttonStyle(.borderedProminent)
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
                Divider()
                VStack(alignment: .leading, spacing: 8) {
                    Text("我的筆記").font(.songti(16))
                    Text("每換一行會自動加上當下的錄音時間；整理時會優先納入這些內容。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    UserNotesEditor(meetingId: detail.meeting.id!, initial: detail.meeting.userNotes) { recorder.elapsed }
                }
                .padding(16)
                .frame(width: 300)
            }
        }
    }

    private func controls(_ recorder: Recorder) -> some View {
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
        .padding(.vertical, 12)
        .overlay(alignment: .bottomLeading) {
            if let warning = warning(recorder) {
                Label(warning, systemImage: "exclamationmark.triangle.fill")
                    .font(.caption)
                    .foregroundStyle(Color.signal)
                    .padding(.leading, 20)
                    .offset(y: 14)
            }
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
            .help("截下游標所在的螢幕（⇧⌘S；在其他 app 裡按 \(GlobalHotKey.screenshotDisplay)），整理時會一起參考")
    }

    /// 字幕視窗（R132.7、design §106.4）：開著時圖示填滿、加淡灰底
    private var subtitleButton: some View {
        Button("字幕", systemImage: model.subtitlesVisible ? "captions.bubble.fill" : "captions.bubble") { model.toggleSubtitles() }
            .background(Color.primary.opacity(model.subtitlesVisible ? 0.1 : 0), in: RoundedRectangle(cornerRadius: 6))
            .help("浮動的字幕視窗，開其他 app、全螢幕時也看得到（\(GlobalHotKey.subtitleDisplay)）")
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
                        .id(line.id)
                    }
                    ForEach(placement.trailing) { ScreenRow(screen: $0, compact: true) }
                    ForEach(pauses.trailing, id: \.start) { MicPauseRow(pause: $0, timeWidth: 52, spacing: 12, inset: 0) }
                    // 還沒定稿的文字一直在變，只讓這一行重算，不拖著整份即時逐字稿（design §21.12）
                    Isolated {
                        if !recorder.volatileText.isEmpty {
                            HStack(alignment: .firstTextBaseline, spacing: 12) {
                                Text("…").frame(width: 52 * scale, alignment: .trailing).foregroundStyle(.tertiary)
                                // 辨識中的那一行也先翻（R132.4），整行淡一點
                                LiveLineText(text: recorder.volatileText, translation: translating ? model.liveTranslator.volatile?.text : nil, display: display)
                                    .opacity(0.6)
                            }
                            .id("volatile")
                            .onChange(of: recorder.volatileText.count) { _, _ in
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
            .onChange(of: recorder.liveLines.count + detail.screens.count) { _, _ in
                guard followLatest else { return }
                if reduceMotion { proxy.scrollTo("bottom", anchor: .bottom) }
                else { withAnimation(.easeOut(duration: 0.2)) { proxy.scrollTo("bottom", anchor: .bottom) } }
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

/// 使用者筆記（R2.3）：換行時自動加上時間點，停下來 0.8 秒後存檔
struct UserNotesEditor: View {
    @Environment(AppModel.self) private var model
    let meetingId: Int64
    let initial: String
    let now: () -> Double?
    @State private var text = ""
    @State private var savedText = ""
    @State private var saveTask: Task<Void, Never>?

    var body: some View {
        TextEditor(text: $text).meetingText()
            .contentFont()   // 文字大小（design §38.5）
            .scrollContentBackground(.hidden)
            .padding(8)
            .background(Color.secondary.opacity(0.07), in: RoundedRectangle(cornerRadius: 8))
            .onAppear {
                text = initial
                savedText = initial
            }
            .onChange(of: text) { old, new in
                if let stamp = now().map({ "[\(TimeFormat.string($0))] " }) {
                    if old.isEmpty && !new.isEmpty && !new.hasPrefix("[") {
                        text = stamp + new
                        return
                    }
                    if new.count == old.count + 1 && new.hasSuffix("\n") {
                        text = new + stamp
                        return
                    }
                }
                guard new != savedText else { return }
                saveTask?.cancel()
                saveTask = Task {
                    try? await Task.sleep(for: .milliseconds(800))
                    guard !Task.isCancelled else { return }
                    save()
                }
            }
            .onDisappear {
                saveTask?.cancel()
                // 只有使用者改過才存，避免用舊內容蓋掉別處寫進去的筆記
                if text != savedText { save() }
            }
            // 別處改了筆記（例如匯入 Markdown 筆記）：換成新的內容，不然下一次存檔會蓋回舊的
            .onChange(of: initial) { _, new in
                guard new != savedText else { return }
                saveTask?.cancel()
                text = new
                savedText = new
            }
    }

    private func save() {
        savedText = text
        model.saveUserNotes(meetingId, text)
    }
}

/// 逐字稿頂部的「我的筆記」（R44.3，design §33.1）：預設收起，標籤寫有幾行；展開是錄音中同一個編輯器，播放時換行會加上播放時間。
/// 展開狀態只記這次選取期間（AppModel.userNotesExpanded，換會議收起）
struct UserNotesDisclosure: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail

    /// 有字的行數
    private var lineCount: Int {
        detail.meeting.userNotes.split(whereSeparator: \.isNewline).filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }.count
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 8) {
                Button {
                    withAnimation(.easeInOut(duration: 0.15)) { model.userNotesExpanded.toggle() }
                } label: {
                    HStack(spacing: 8) {
                        Image(systemName: "note.text").foregroundStyle(.secondary)
                        Text(lineCount > 0 ? String(localized: "我的筆記（\(lineCount) 行）") : String(localized: "寫筆記")).font(.callout)
                        Image(systemName: model.userNotesExpanded ? "chevron.up" : "chevron.down").font(.caption).foregroundStyle(.secondary)
                        Spacer(minLength: 0)
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                if !detail.bookmarks.isEmpty {
                    // 每個標記：跳過去、重新命名、刪除（R100）；自己畫的選單（R105.5）
                    let title = String(localized: "重點標記 \(detail.bookmarks.count)")
                    FloatingMenuDropdown(title, bordered: true) { [model, bookmarks = detail.bookmarks] in
                        bookmarks.map { bookmark in
                            .submenu("\(TimeFormat.string(bookmark.time)) \(bookmark.label)", icon: "star", [
                                .action(String(localized: "跳到這裡"), icon: "play") { model.player.seek(to: bookmark.time) },
                                .action(String(localized: "重新命名…"), icon: "pencil") { if let id = bookmark.id { model.renameTarget = .bookmark(id) } },
                                .divider,
                                .action(String(localized: "刪除"), icon: "trash", destructive: true) { if let id = bookmark.id { model.deleteBookmark(id) } },
                            ])
                        }
                    }
                    .font(.callout)
                }
            }
            .padding(.horizontal, 20)
            .padding(.vertical, 8)
            if model.userNotesExpanded {
                VStack(alignment: .leading, spacing: 8) {
                    // 不能加 fixedSize：量最小高度時會用很窄的寬度，算出很高的高度，整個視窗的內容被往上推（2026-11-05 使用者看到）
                    Text("播放錄音時換行，會自動加上當下的播放時間。整理時 AI 會參考這些筆記；改完之後可以從「更多 → 重新處理」選「重新整理會議紀錄」。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    UserNotesEditor(meetingId: detail.meeting.id!, initial: detail.meeting.userNotes) {
                        model.player.isPlaying ? model.player.currentTime : nil
                    }
                    .frame(height: 180)
                    .id(detail.meeting.id)
                }
                .padding(.horizontal, 20)
                .padding(.bottom, 12)
                .frame(maxWidth: 760, alignment: .leading)
            }
        }
    }
}

/// 即時逐字稿要不要跟著最新（R2.2、design §25）：捲動的位置一變就算一次，記著上一次的位置；
/// 不是 @Observable，在排版途中改它不會讓畫面重算
final class LiveFollow {
    var following = true
    private var last: (offset: CGFloat, content: CGFloat)?

    /// offset 捲了多少、content 內容多高、bottom 看得到的底部在哪
    func update(offset: CGFloat, content: CGFloat, bottom: CGFloat) -> Bool {
        defer { last = (offset, content) }
        if bottom >= content - 40 {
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

/// 錄音畫面的麥克風名稱（design §38.3、R58.2）：寫出實際在收音的那一支，點一下從清單換，錄音不中斷。
/// 自己畫的選單（R105.5）；名字放不下時從中間截掉（視窗窄的時候先縮這個），所以不用固定大小的 FloatingMenuDropdown
struct MicrophoneMenu: View {
    @Environment(AppModel.self) private var model
    let recorder: Recorder
    @State private var box = MenuAnchorBox()
    @State private var hovering = false

    var body: some View {
        let current = recorder.micDevice
        Button {
            if let view = box.view { FloatingMenuController.shared.show(entries(), below: view) }
        } label: {
            HStack(spacing: 4) {
                Text(current?.name ?? String(localized: "麥克風")).lineLimit(1).truncationMode(.middle)
                Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold)).foregroundStyle(.secondary)
            }
            .padding(.horizontal, 6)
            .padding(.vertical, 3)
            .background(Color.primary.opacity(hovering ? 0.06 : 0), in: RoundedRectangle(cornerRadius: 6))
            .contentShape(Rectangle())
            .background(MenuAnchor(box: box))
        }
        .buttonStyle(.borderless)
        .onHover { hovering = $0 }
        .help(current.map { String(localized: "正在用「\($0.name)」收音，點一下可以換") } ?? String(localized: "點一下可以換麥克風"))
        .accessibilityLabel(String(localized: "麥克風：\(current?.name ?? "")"))
        #if DEBUG
        .onAppear { FloatingMenuDropdownRegistry.shared.add(String(localized: "麥克風"), box: box, entries: entries) }
        #endif
    }

    /// 暫停麥克風、系統預設、每一支麥克風（正在用的打勾）
    private func entries() -> [MenuEntry] {
        let monitor = MicrophoneMonitor.shared, recorder = recorder, model = model
        var items: [MenuEntry] = []
        // 單獨暫停麥克風、電腦聲音照錄（design §90、R116）
        if recorder.canPauseMic {
            items.append(.action(recorder.micPaused ? String(localized: "繼續錄麥克風") : String(localized: "暫停麥克風（只錄電腦聲音）"),
                                 icon: recorder.micPaused ? "mic" : "mic.slash") { recorder.setMicPaused(!recorder.micPaused) })
            items.append(.divider)
        }
        items.append(.action(monitor.defaultInput.map { String(localized: "系統預設（\($0.name)）") } ?? String(localized: "系統預設")) {
            model.switchMicrophone("")
        })
        items.append(.divider)
        let current = recorder.micDevice?.uid
        items += monitor.inputs.map { device in
            .action(device.name, icon: device.uid == current ? "checkmark" : nil) { model.switchMicrophone(device.uid) }
        }
        return items
    }
}

// MARK: - 定時停止（design §84、R110）

/// 定時停止的選單內容：「檔案」選單、選單列的小視窗（系統選單）；錄音畫面用同樣內容的 `entries`（自己畫的選單）
struct StopTimerMenuItems: View {
    let model: AppModel
    /// 「指定時間…」要先打開主視窗（從選單列、「檔案」選單）；錄音畫面本來就在主視窗裡，不用（也不搶前景）
    var opensWindow = true

    var body: some View {
        let recorder = model.recorder
        if let stopAt = recorder.stopAt {
            Text("\(StopTimer.label(stopAt)) 自動停止錄音")
            Divider()
        }
        ForEach(StopTimer.presets, id: \.minutes) { preset in
            Button(preset.title) { model.setStopTimer(minutes: preset.minutes) }
        }
        Button("指定時間…") {
            if opensWindow { model.openStopTimerSheet() } else { model.showStopTimerSheet = true }
        }
        if recorder.stopAt != nil {
            Divider()
            Button("取消定時停止") { model.setStopTimer(nil) }
        }
    }

    /// 同上的內容給自己畫的選單（錄音畫面，R105.5）
    @MainActor
    static func entries(_ model: AppModel, opensWindow: Bool) -> [MenuEntry] {
        var items: [MenuEntry] = []
        if let stopAt = model.recorder.stopAt {
            items += [.header(String(localized: "\(StopTimer.label(stopAt)) 自動停止錄音")), .divider]
        }
        items += StopTimer.presets.map { preset in .action(preset.title) { model.setStopTimer(minutes: preset.minutes) } }
        items.append(.action(String(localized: "指定時間…"), icon: "clock") {
            if opensWindow { model.openStopTimerSheet() } else { model.showStopTimerSheet = true }
        })
        if model.recorder.stopAt != nil {
            items += [.divider, .action(String(localized: "取消定時停止"), icon: "xmark.circle") { model.setStopTimer(nil) }]
        }
        return items
    }
}

/// 錄音畫面計時旁邊的選單：沒設定時寫「定時停止」，設定了寫「15:30 停止」；放不下時只留圖示（說明在滑過提示）
struct StopTimerMenu: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        ViewThatFits(in: .horizontal) {
            menu.labelStyle(.titleAndIcon)
            menu.labelStyle(.iconOnly)
        }
    }

    private var menu: some View {
        let stopAt = model.recorder.stopAt
        let help = stopAt.map { String(localized: "\(StopTimer.label($0)) 自動停止錄音（還有 \(StopTimer.remaining($0))），點一下可以改或取消") }
            ?? String(localized: "時間到自動停止錄音並轉錄")
        return FloatingMenuDropdown(name: String(localized: "定時停止"), help: help,
                                    entries: { [model] in StopTimerMenuItems.entries(model, opensWindow: false) }) {
            Label {
                if let stopAt { Text("\(StopTimer.label(stopAt)) 停止") } else { Text("定時停止") }
            } icon: {
                Image(systemName: "timer")
            }
        }
        .accessibilityLabel(stopAt.map { String(localized: "\(StopTimer.label($0)) 自動停止錄音") } ?? String(localized: "定時停止"))
    }
}

/// 「指定時間…」：輸入幾點幾分（共用的彈窗，design §80）
struct StopTimerSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var text = ""

    var body: some View {
        let time = StopTimer.parse(text)
        VStack(alignment: .leading, spacing: 18) {
            // 說明行寫還有多久，跟著時間走
            TimelineView(.periodic(from: .now, by: 1)) { context in
                SheetHeader(title: String(localized: "定時停止錄音"), subtitle: hint(time, now: context.date))
            }
            VStack(alignment: .leading, spacing: 6) {
                SheetFieldLabel(String(localized: "停止的時間"))
                SheetTextField(placeholder: "15:30", text: $text, focusOnAppear: true) { if let time { save(time) } }
            }
            HStack(spacing: 10) {
                Spacer()
                Button("取消") { dismiss() }
                    .buttonStyle(SheetPillButtonStyle(.secondary))
                    .keyboardShortcut(.cancelAction)
                // 「設定」在別處是名詞（Settings），這裡是動詞
                Button(MeetingLanguage.ui(zh: "設定", en: "Set")) { if let time { save(time) } }
                    .buttonStyle(SheetPillButtonStyle(.primary))
                    .keyboardShortcut(.defaultAction)
                    .disabled(time == nil)
            }
        }
        .sheetChrome()
        .onAppear { text = model.recorder.stopAt.map { StopTimer.clock($0) } ?? StopTimer.defaultTime() }
        // 彈窗開著時錄音停了（按了停止、時間到）：不用設了
        .onChange(of: model.recorder.isRecording) { _, recording in if !recording { dismiss() } }
    }

    /// 說明行：幾點停、還有多久；格式不對時說要怎麼寫
    private func hint(_ time: (hour: Int, minute: Int)?, now: Date) -> String {
        guard let time else {
            return text.trimmingCharacters(in: .whitespaces).isEmpty
                ? String(localized: "輸入幾點幾分，到時間自動停止錄音並轉錄。") : String(localized: "請輸入像 15:30 的時間。")
        }
        let date = StopTimer.next(hour: time.hour, minute: time.minute, after: now)
        let clock = StopTimer.clock(date), remaining = StopTimer.remaining(date, now: now)
        return Calendar.current.isDate(date, inSameDayAs: now)
            ? String(localized: "今天 \(clock) 自動停止錄音並轉錄（\(remaining)後）。")
            : String(localized: "明天 \(clock) 自動停止錄音並轉錄（\(remaining)後）。")
    }

    private func save(_ time: (hour: Int, minute: Int)) {
        model.setStopTimer(StopTimer.next(hour: time.hour, minute: time.minute, after: Date()))
        dismiss()
    }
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
