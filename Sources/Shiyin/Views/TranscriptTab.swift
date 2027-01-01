import SwiftUI
import Translation

/// 逐字稿分頁（R4）：時間點跳播、播放時高亮跟隨、搜尋、單段編輯、全文取代
struct TranscriptTab: View {
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.snapshotMode) private var snapshotMode
    @Environment(\.textScale) private var scale
    let detail: MeetingDetail

    @State private var query = ""
    @State private var matchCursor = 0
    /// 按一次上一個、下一個加一（design §85）：只有一段符合時游標不變，捲動要看這個
    @State private var matchJump = 0
    /// 目前跳到的那一段（R111.3）：游標換了才設，每一列不用重算 matches
    @State private var currentMatch: Int64?
    @State private var editingId: Int64?
    /// 編輯中那一句的文字：只有輸入框（SegmentEditField）讀，打字時不重算整份逐字稿（GitHub #66）
    @State private var edit = SegmentEditBuffer()
    @State private var showReplace = false
    @State private var showCorrectionGroups = false
    /// 播放中的段落。由 PlaybackFollower 在換段時才更新，只有每一列的時間點、底色讀它，換段時整份列表不重算（design §21.12、GitHub #62）
    @State private var playing = PlayingSegment()
    /// 看得到的段落（不讓 SwiftUI 觀察，捲動時一直變）；正在播的那一段被捲出畫面就先不跟（GitHub #62），按「回到播放位置」或捲回來再跟
    @State private var visibleRows = VisibleRows()
    @State private var followPaused = false
    @State private var speakerFilter: Int?
    /// 拆成兩句（design §46.2）：正在拆的那一句、游標的位置（UTF-16）、前半句、後半句的說話者（nil 是新的說話者）
    @State private var splittingId: Int64?
    @State private var splitOffset: Int?
    @State private var splitHead: Int?
    @State private var splitTarget: Int?
    /// 一次選好幾句（R182、design §151）：只有每一列的底、下面那一條讀它
    @State private var picker = SentencePicker()
    @FocusState private var searchFocused: Bool
    /// 原文／精簡（R96、design §70）
    @AppStorage(AppSettings.transcriptViewKey) private var transcriptView = "original"
    private var cleanMode: Bool { transcriptView == "clean" }
    /// 翻譯（R132.9、design §106.6）：同錄音中的開關、顯示方式
    @AppStorage(AppSettings.liveTranslationKey) private var translateOn = false
    @AppStorage(AppSettings.translationDisplayKey) private var translationDisplay: TranslationDisplay = .translationFirst
    private var canTranslate: Bool { LiveTranslator.pair(for: detail.meeting.meetingLanguage) != nil }
    /// 這一段要顯示的譯文（翻譯關著、還沒翻好是 nil）
    private func translation(of text: String) -> String? {
        guard translateOn, canTranslate, model.transcriptTranslation.meetingId == detail.meeting.id else { return nil }
        return model.transcriptTranslation.texts[text]
    }
    /// 顯示中的那一份（原文或精簡）的文字：要翻的就是這些
    private var translationSources: [String] {
        let clean = cleanMode && !detail.cleanLines.isEmpty
        return detail.segments.map { segment in clean ? (segment.id.flatMap { detail.cleanLines[$0] } ?? segment.text) : segment.text }
    }
    /// 翻譯工作的鍵：會議、開關、顯示的內容變了才重排
    private struct TranslationRequest: Equatable {
        var meetingId: Int64?
        var enabled: Bool
        var fingerprint: Int
    }
    private var translationRequest: TranslationRequest {
        var hasher = Hasher()
        let sources = canTranslate && translateOn ? translationSources : []
        for text in sources { hasher.combine(text) }
        return TranslationRequest(meetingId: detail.meeting.id, enabled: translateOn && canTranslate, fingerprint: hasher.finalize())
    }

    init(detail: MeetingDetail, speakerFilter: Int? = nil) {
        self.detail = detail
        _speakerFilter = State(initialValue: speakerFilter)
    }

    private var visibleSegments: [Segment] {
        // 精簡：整句都是贅字的那句不顯示（R96.1）；正在改的那一句留著，不然改到一半找不到
        let segments = cleanMode && !detail.cleanLines.isEmpty
            ? detail.segments.filter { segment in segment.id.map { detail.cleanLines[$0] != "" || $0 == editingId } ?? true } : detail.segments
        guard let speakerFilter else { return segments }
        return segments.filter { $0.speaker == speakerFilter }
    }

    /// 這一句在列表裡（還在這一場、沒有被說話者篩選、精簡版藏起來；規則同 visibleSegments）
    private func isListed(_ id: Int64) -> Bool {
        guard let index = detail.segmentIndex[id] else { return false }
        if cleanMode, !detail.cleanLines.isEmpty, detail.cleanLines[id] == "", id != editingId { return false }
        return speakerFilter == nil || detail.segments[index].speaker == speakerFilter
    }

    /// 在播、清單可以跟著捲：正在改的、正在選從哪裡拆的那一句不能被捲走；選取中一捲就會點到別句
    private var followsPlayback: Bool { model.player.isPlaying && !isEditing && !isSplitting && !picker.selection.isOn }

    /// 正在播的那一句被捲出畫面就馬上出現「回到播放位置」、捲回來就收起（GitHub #68：原本要等播到下一句才出現，長的句子等很久）。
    /// - 自動捲過去的動畫還在跑時不算（要捲到的那一句還沒進畫面），動畫跑完再判斷一次
    /// - 一列都不算看得到時不判斷：比畫面高很多的長句佔滿畫面時，每一列都不到 30%
    /// - 可見性的回呼在排版途中，等這一輪排版完才改狀態（§25.4）
    private func syncFollowPaused() {
        guard followsPlayback, playing.id != nil, !visibleRows.ids.isEmpty else { return }
        let wait = 0.6 - Date.now.timeIntervalSince(visibleRows.autoScrolledAt)
        if wait > 0 {
            guard !visibleRows.recheckPending else { return }
            visibleRows.recheckPending = true
            DispatchQueue.main.asyncAfter(deadline: .now() + wait + 0.05) {
                visibleRows.recheckPending = false
                syncFollowPaused()
            }
            return
        }
        DispatchQueue.main.async {
            guard followsPlayback, let id = playing.id else { return }
            // 這一輪排版時剛好自動捲過去（播完捲走再按播放）：等捲完再看
            guard Date.now.timeIntervalSince(visibleRows.autoScrolledAt) >= 0.6 else { return syncFollowPaused() }
            if isListed(id) { visibleRows.follow.looked(isShown: visibleRows.ids.contains(id)) }
            updateFollowPaused()
        }
    }

    /// 「回到播放位置」要不要出現。正在播的那一句沒列出來時收起來：沒有地方可以回去
    private func updateFollowPaused() {
        let paused = visibleRows.follow.away && playing.id.map(isListed) == true
        guard followPaused != paused else { return }
        followPaused = paused
        #if DEBUG
        if paused { DebugMetrics.bump("playbackFollowButton") }   // 出現過幾次：一閃而過的截圖抓不到
        #endif
    }

    /// 搜尋符合的段落：字、篩選、內容變了才重算（原本每次重畫找 6～8 遍，長會議打字會卡）
    @State private var matches: [Int64] = []
    private struct MatchKey: Equatable {
        var query: String
        var speaker: Int?
        var clean: [Int64: String]?
        var editing: Int64?   // 精簡版時正在改的那一句才列著（visibleSegments）
        var segments: [Segment]   // 同一份陣列比對不用逐段看
    }
    private var matchKey: MatchKey {
        let q = query.trimmingCharacters(in: .whitespaces)
        return q.isEmpty ? MatchKey(query: "", segments: [])
            : MatchKey(query: q, speaker: speakerFilter, clean: cleanMode ? detail.cleanLines : nil, editing: cleanMode ? editingId : nil, segments: detail.segments)
    }

    private func findMatches() -> [Int64] {
        let q = query.trimmingCharacters(in: .whitespaces)
        guard !q.isEmpty else { return [] }
        return visibleSegments.filter { $0.text.localizedCaseInsensitiveContains(q) }.compactMap(\.id)
    }

    /// 打的字沒變、列出來的段落變了（換說話者篩選、原文／精簡、改了一段）：還在的話停在同一段，不在了回到第一個
    private func refreshMatches(queryChanged: Bool) {
        matches = findMatches()
        if !queryChanged, let currentMatch, let at = matches.firstIndex(of: currentMatch) { matchCursor = at; return }
        matchCursor = 0
        currentMatch = matches.first
    }

    private var pendingCorrections: Int { detail.corrections.filter { $0.status == "pending" }.count }

    /// 有重點標記落在裡面的句子（R8.5）
    private var bookmarkedSegments: Set<Int64> { Set(detail.bookmarks.compactMap { detail.bookmarkSegmentId(at: $0.time) }) }

    var body: some View {
        #if DEBUG
        let _ = DebugMetrics.bump("transcriptBody")
        #endif
        VStack(spacing: 0) {
            searchBar
                // 翻譯（design §106.6）：會議、開關、顯示的內容換了就重排；語言還沒下載時跳出系統的下載確認
                .task(id: translationRequest) {
                    guard let id = detail.meeting.id else { return }
                    await model.transcriptTranslation.update(meetingId: id, language: detail.meeting.meetingLanguage,
                                                             sources: translateOn && canTranslate ? translationSources : [],
                                                             enabled: translateOn && canTranslate)
                }
                .translationTask(model.transcriptTranslation.downloadConfiguration) { session in
                    do {
                        try await session.prepareTranslation()
                        model.transcriptTranslation.downloadFinished(true)
                    } catch {
                        model.transcriptTranslation.downloadFinished(false)
                    }
                }
            Divider()
            // 我的筆記收在逐字稿頂部（R44.3，design §33.1）
            UserNotesDisclosure(detail: detail)
            Divider()
            if model.canUpgradeTranscript(detail.meeting) && model.detailStatus?.isActive != true {
                upgradeBar
                Divider()
            }
            if detail.showsSpeakerHint && model.detailStatus?.isActive != true {
                speakerHintBar
                Divider()
            }
            if pendingCorrections > 0 && !snapshotMode {
                correctionBar
                Divider()
            }
            if detail.segments.isEmpty {
                VStack(alignment: .leading, spacing: 12) {
                    Text(model.detailStatus?.isActive == true ? "轉錄完成後，逐字稿會出現在這裡。" : "沒有逐字稿。").foregroundStyle(.secondary)
                    HStack {
                        // 整份刪掉了：句子、說話者的選單都沒了，復原放在這裡（R182.5）
                        if let label = detail.speakerUndoLabel, model.detailStatus?.isActive != true, detail.meeting.deletedAt == nil {
                            Button("復原：\(label)") { model.undoSpeakerEdit() }
                        }
                        if model.offersTranscription { Button("開始轉錄") { model.retranscribe() } }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(.vertical, 32)
                .pageColumn(padding: 32)
                // 還沒有逐字稿時，錄音中截的畫面照樣看得到（design §83.4）
                if !detail.screens.isEmpty {
                    ScrollView {
                        LazyVStack(alignment: .leading, spacing: 2) {
                            ForEach(detail.screens) { ScreenRow(screen: $0, highlighted: $0.id == model.highlightScreen) }
                        }
                        .contentFont()
                        .pageColumn(padding: 20)
                    }
                }
                Spacer()
            } else if cleanMode && detail.cleanLines.isEmpty {
                cleanPlaceholder
                Spacer()
            } else if snapshotMode {
                let bookmarked = bookmarkedSegments
                VStack(alignment: .leading, spacing: 2) {
                    ForEach(visibleSegments.prefix(18)) { segment in row(segment, bookmarked: bookmarked) }
                }
                .contentFont()   // 文字大小（design §38.5）
                .pageColumn(padding: 20)
                .padding(.vertical, 14)
            } else {
                let segments = visibleSegments
                let bookmarked = bookmarkedSegments
                // 會議中的畫面夾在逐字稿裡（design §83.4）
                let placement = ScreenPlacement.place(detail.screens, starts: segments.map(\.start))
                // 麥克風暫停的時段（R116.7、design §90.2）也照時間夾進去
                let pauses = MicPausePlacement.place(detail.micPauses, starts: segments.map(\.start))
                ScrollViewReader { proxy in
                    ScrollView {
                        LazyVStack(alignment: .leading, spacing: 2) {
                            ForEach(Array(segments.enumerated()), id: \.element.id) { index, segment in
                                if let screens = placement.before[index] {
                                    ForEach(screens) { screenRow($0) }
                                }
                                if let paused = pauses.before[index] {
                                    ForEach(paused, id: \.start) { MicPauseRow(pause: $0) }
                                }
                                row(segment, bookmarked: bookmarked)
                                    .id(segment.id)
                            }
                            ForEach(placement.trailing) { screenRow($0) }
                            ForEach(pauses.trailing, id: \.start) { MicPauseRow(pause: $0) }
                            SelectionBarSpace(picker: picker)
                        }
                        .scrollTargetLayout()
                        .contentFont()   // 文字大小（design §38.5）
                        .pageColumn(padding: 20)
                        .padding(.vertical, 14)
                    }
                    .onScrollTargetVisibilityChange(idType: Int64?.self, threshold: 0.3) { ids in
                        visibleRows.ids = Set(ids.compactMap { $0 })
                        if let id = playing.id, visibleRows.ids.contains(id) { visibleRows.follow.seen(id) }
                        syncFollowPaused()
                        #if DEBUG
                        DebugMetrics.bump("transcriptVisibleRows")
                        #endif
                    }
                    // 換段時捲到播放中的那一段（在這裡算，不讓整份列表看播放的段落）。使用者把正在播的那一段捲出畫面（往前、往後看）就先不跟，
                    // 不然每換一段就被拉回來（GitHub #62）；在時間軸、時間點換了位置照樣捲過去
                    .background {
                        PlaybackFollower(detail: detail, playing: playing) { id, jumped in
                            let scrolls = visibleRows.follow.play(id, jumped: jumped, on: followsPlayback) { isListed($0) ? visibleRows.ids.contains($0) : nil }
                            updateFollowPaused()
                            guard scrolls, let id else { return }
                            #if DEBUG
                            DebugMetrics.bump("playbackFollowScroll")
                            #endif
                            visibleRows.autoScrolledAt = .now
                            if reduceMotion { proxy.scrollTo(id, anchor: .center) }
                            else { withAnimation(.easeInOut(duration: 0.25)) { proxy.scrollTo(id, anchor: .center) } }
                        }
                    }
                    .overlay(alignment: .bottomTrailing) {
                        if followPaused && model.player.isPlaying {
                            ReturnToPlayback(picker: picker) {
                                visibleRows.follow.returned()
                                updateFollowPaused()
                                visibleRows.autoScrolledAt = .now
                                if let id = playing.id { proxy.scrollTo(id, anchor: .center) }
                            }
                        }
                    }
                    .overlay(alignment: .bottom) { selectionBar }
                    #if DEBUG
                    .onAppear { SentencePicker.debugCurrent = picker }
                    #endif
                    // initial：清單不在畫面上時（還沒有精簡版的說明）換的，回來再看一次
                    .onChange(of: listedKey, initial: true) { _, _ in
                        if picker.selection.isOn { picker.selection.keep(only: Set(visibleSegments.compactMap(\.id))) }
                    }
                    .onChange(of: model.player.isPlaying) { _, _ in syncFollowPaused() }
                    .onChange(of: matchJump) { _, _ in
                        if let currentMatch { proxy.scrollTo(currentMatch, anchor: .center) }
                    }
                    .onChange(of: query) { _, _ in
                        if let first = findMatches().first { proxy.scrollTo(first, anchor: .center) }
                    }
                    // 單段編輯的草稿（design §21.15、R20.6）：換分頁、換會議、結束拾音都還在
                    .onAppear(perform: restoreEditDraft)
                    .onDisappear {
                        edit.draftTask?.cancel()
                        saveEditDraft()
                    }
                    .onReceive(NotificationCenter.default.publisher(for: .flushDrafts)) { _ in
                        edit.draftTask?.cancel()
                        saveEditDraft()
                    }
                    #if DEBUG
                    .onChange(of: model.debugEditSegment) { _, id in
                        if let segment = detail.segments.first(where: { $0.id == id }) { startEdit(segment) }
                        model.debugEditSegment = nil
                    }
                    #endif
                    .onChange(of: model.splitRequest, initial: true) { _, id in
                        guard let id else { return }
                        model.splitRequest = nil
                        startSplit(id)
                        Task { @MainActor in
                            try? await Task.sleep(for: .milliseconds(150))
                            proxy.scrollTo(id, anchor: .center)
                        }
                    }
                    .onChange(of: model.highlightScreen, initial: true) { _, id in
                        guard let id else { return }
                        Task { @MainActor in
                            try? await Task.sleep(for: .milliseconds(150))
                            proxy.scrollTo("screen-\(id)", anchor: .center)
                        }
                    }
                    .onChange(of: model.highlightSegment, initial: true) { _, id in
                        guard let id else { return }
                        // 要跳到的段落被說話者篩選藏起來時，先取消篩選
                        if !visibleSegments.contains(where: { $0.id == id }) { speakerFilter = nil }
                        Task { @MainActor in
                            try? await Task.sleep(for: .milliseconds(150))
                            proxy.scrollTo(id, anchor: .center)
                        }
                    }
                }
            }
        }
        .onChange(of: matchKey) { old, new in refreshMatches(queryChanged: old.query != new.query) }
        .sheet(isPresented: $showReplace) {
            ReplaceSheet(initialFind: query)
        }
        // 正在改一段、選從哪裡拆時別台的版本先不套用（design §117.3）：套用後每一句都是新的，拆句的框會自己關掉
        .holdsCloudUpdates(detail.meeting.id!, while: isEditing || isSplitting)
        // 正在改的那一句在別的地方被改了（用詞修正、接受校正建議）、不見了（刪掉、重新轉錄）。放在最外層：那一列捲遠、被篩選藏起來時不在畫面上
        .onChange(of: editedText) { _, text in
            guard editingId != nil else { return }
            if let text { edit.follow(text) } else if !edit.isChanged { cancelEdit() }   // 打過字的留著：按「復原」時那一句會回來
        }
        // 合併、改說話者後篩選的那位不見了：回到所有說話者
        .onChange(of: detail.speakers.keys.sorted()) { _, keys in
            if let speakerFilter, !keys.contains(speakerFilter) { self.speakerFilter = nil }
        }
    }

    private var searchBar: some View {
        HStack(spacing: 10) {
            HStack(spacing: 6) {
                Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
                TextField("搜尋逐字稿", text: $query)
                    .textFieldStyle(.plain)
                    .focused($searchFocused)
                    // ⇧Return 是上一個（R111.2）：onSubmit 拿不到修飾鍵，看送來的這個事件
                    .onSubmit { step(NSApp.currentEvent?.modifierFlags.contains(.shift) == true ? -1 : 1) }
                if !query.isEmpty {
                    Text(matches.isEmpty ? "找不到" : "\(min(matchCursor + 1, matches.count))／\(matches.count) 段")
                        .font(.caption)
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                    // 上一個、下一個（R111.1）
                    HStack(spacing: 2) {
                        Button { step(-1) } label: { Image(systemName: "chevron.up").font(.system(size: 11, weight: .semibold)).frame(width: 18, height: 16) }
                            .help("上一個（⇧Return）")
                            .accessibilityLabel("上一個")
                        Button { step(1) } label: { Image(systemName: "chevron.down").font(.system(size: 11, weight: .semibold)).frame(width: 18, height: 16) }
                            .help("下一個（Return）")
                            .accessibilityLabel("下一個")
                    }
                    .buttonStyle(.borderless)
                    .foregroundStyle(.secondary)
                    .disabled(matches.isEmpty)
                    Button { query = "" } label: { Image(systemName: "xmark.circle.fill") }
                        .buttonStyle(.plain)
                        .foregroundStyle(.secondary)
                        .help("清除搜尋")
                        .accessibilityLabel("清除搜尋")   // R160.14
                }
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 5)
            .background(Color.secondary.opacity(0.08), in: RoundedRectangle(cornerRadius: 6))
            .frame(minWidth: 150, maxWidth: 360)
            // ⌘F 聚焦搜尋框（design §9.4）
            Button("搜尋") { searchFocused = true }
                .keyboardShortcut("f")
                .hidden()
                .frame(width: 0)
            // ⌘G、⇧⌘G（R111.2）：沒有符合的段落時停用，不吃掉快捷鍵
            Button("下一個") { step(1) }
                .keyboardShortcut("g")
                .disabled(matches.isEmpty)
                .hidden()
                .frame(width: 0)
            Button("上一個") { step(-1) }
                .keyboardShortcut("g", modifiers: [.command, .shift])
                .disabled(matches.isEmpty)
                .hidden()
                .frame(width: 0)
            if !detail.speakers.isEmpty {
                // 自己畫的選單（R105.5），字寫目前選的那一位
                let name = { (idx: Int) in detail.speakers[idx] ?? detail.meeting.meetingLanguage.defaultSpeaker(idx) }
                FloatingMenuDropdown(speakerFilter.map(name) ?? String(localized: "所有說話者"), name: String(localized: "說話者"), bordered: true,
                                     help: String(localized: "只看某一位說話者的內容")) { [speakers = detail.speakers.keys.sorted()] in
                    // 目前選的在打開時才讀（State 的值），不在建畫面時複製一份
                    MenuEntry.choices([(Int?.none, String(localized: "所有說話者"))] + speakers.map { (Int?.some($0), name($0)) },
                                      selected: self.speakerFilter) { self.speakerFilter = $0 }
                }
            }
            // 原文／精簡（R96）
            QuietSegmentedPicker(name: String(localized: "逐字稿"), options: [("original", String(localized: "原文")), ("clean", String(localized: "精簡"))],
                                 selection: $transcriptView)
            .disabled(detail.segments.isEmpty)
            .help("精簡：用整理工具去掉贅字、重複和改口的版本；播放、搜尋、匯出照舊用原文")
            Spacer(minLength: 0)
            // 放不下時先收起琥珀色的說明（段落上的滑鼠提示照樣有），再讓「翻譯」只留圖示
            ViewThatFits(in: .horizontal) {
                trailingTools(legend: true, compact: false)
                trailingTools(legend: false, compact: false)
                trailingTools(legend: false, compact: true)
            }
        }
        .pageColumn(padding: 20)   // 跟逐字稿同一欄（design §147）
        .padding(.vertical, 10)
    }

    /// 翻譯的進度、失敗（design §106.6）：翻完就收起
    /// 上方那一列右邊：琥珀色的說明、翻譯、用詞修正
    private func trailingTools(legend: Bool, compact: Bool) -> some View {
        HStack(spacing: 10) {
            if legend && detail.segments.contains(where: \.lowConfidence) {
                Label("琥珀色是辨識信心低的段落", systemImage: "circle.fill")
                    .labelStyle(SmallDotLabelStyle())
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize()
            }
            if canTranslate {
                translationStatus.fixedSize()
                TranslationMenu(iconOnly: compact)
            }
            Button("用詞修正…") { showReplace = true }
                // 轉錄或整理中不能改：工作完成時會整份寫回逐字稿或會議紀錄
                .disabled(detail.segments.isEmpty || model.detailStatus?.isActive == true)
                // 停用時寫原因（R160.7）
                .help(detail.segments.isEmpty ? String(localized: "還沒有逐字稿")
                      : model.detailStatus?.isActive == true ? String(localized: "正在處理這場會議，完成後才能修正用詞")
                      : String(localized: "把逐字稿和會議紀錄裡的同一個詞一起改掉"))
                .fixedSize()
        }
    }

    @ViewBuilder private var translationStatus: some View {
        let t = model.transcriptTranslation
        if translateOn, t.meetingId == detail.meeting.id {
            Group {
                if case .failed(let reason) = t.status {
                    Text("翻譯暫時無法使用：\(reason)").lineLimit(1).truncationMode(.tail)
                } else if t.downloadConfiguration != nil {
                    Text("正在準備翻譯的語言…")
                } else if t.total > 0, t.done < t.total {
                    Text("正在翻譯 \(Int(Double(t.done) / Double(t.total) * 100))%").monospacedDigit()
                }
            }
            .font(.caption)
            .foregroundStyle(.secondary)
        }
    }

    /// 還沒有精簡版（R96.2）：說明和「產生精簡版」；產生中顯示進度；上次失敗寫原因
    @ViewBuilder private var cleanPlaceholder: some View {
        VStack(alignment: .leading, spacing: 12) {
            if let progress = model.cleaningProgress(detail.meeting.id!) {
                HStack(spacing: 10) {
                    ProgressView().controlSize(.small)
                    Text(progress.map { String(localized: "正在產生精簡版 \(Int($0 * 100))%") } ?? String(localized: "正在產生精簡版…"))
                }
            } else {
                Text("精簡版用整理工具去掉「嗯、呃、那個」這類贅字、重複的字詞和說到一半改口的部分，不改意思、不摘要。每一句的時間和說話者不變。")
                    .foregroundStyle(.secondary)
                if let failure = detail.cleanFailure {
                    Text(failure.isEmpty ? String(localized: "上次產生精簡版失敗。") : String(localized: "上次產生精簡版失敗：\(failure)"))
                        .foregroundStyle(Color.signal)
                }
                Button(detail.cleanFailure == nil ? "產生精簡版" : "再試一次", systemImage: "text.badge.minus") { model.generateCleanTranscript() }
                    .disabled(model.detailStatus?.isActive == true)
                    .help(model.detailStatus?.isActive == true ? String(localized: "正在處理這場會議，完成後才能產生精簡版")
                          : String(localized: "會用整理工具的額度；長的會議要幾分鐘"))
            }
        }
        .contentFont()
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.vertical, 32)
        .pageColumn(padding: 32)
    }

    /// 重新轉錄會用的模型（design §41.3）
    private var upgradeText: String {
        switch ModelStore.transcription(for: detail.meeting.meetingLanguage) {
        case .japanese:
            return String(localized: "這場會議是在模型下載好之前，用 macOS 內建辨識轉錄的。可以用\(MeetingLanguage.uiNames(model: "turbo"))轉錄模型重新轉錄，通常比較準。")
        case .qwen: return String(localized: "這場會議是在模型下載好之前，用 macOS 內建辨識轉錄的。可以用 Qwen3-ASR 重新轉錄，通常比較準。")
        default: return String(localized: "這場會議是在模型下載好之前，用 macOS 內建辨識轉錄的。可以用 Breeze 重新轉錄，通常比較準。")
        }
    }

    /// 模型下載好之前用 macOS 內建辨識轉錄的會議（design §21.17）
    private var upgradeBar: some View {
        HStack(spacing: 10) {
            Image(systemName: "waveform.badge.magnifyingglass").foregroundStyle(Color.signal)
            Text(upgradeText)
            // 不能加 fixedSize：在 HStack 裡量最小高度時會用很窄的寬度，算出很高的高度，整個視窗的內容被往上推
            Spacer()
            Button("重新轉錄…") { model.requestRetranscribe() }
                .primaryActionStyle()
                .help("逐字稿裡改過的文字會換成新的逐字稿，說話者的名字會留著")
        }
        .pageColumn(padding: 20)
        .padding(.vertical, 8)
        .font(.callout)
        .controlSize(.small)
        .background(Color.signal.opacity(0.08))
    }

    /// 說話者可能分得不夠（design §24.5）：說話者辨識的自我檢查覺得可能把不同的人併在一起
    private var speakerHintBar: some View {
        HStack(spacing: 10) {
            Image(systemName: "person.2.badge.gearshape").foregroundStyle(Color.signal)
            Text("說話者可能分得不夠：有些不同的人可能被當成同一位。人多、吵雜或手機放在桌上錄音時常發生，告訴拾音大約幾個人會分得比較準。")
            // 不能加 fixedSize：理由同 upgradeBar
            Spacer()
            Button("不用了") { model.dismissSpeakerHint() }
                .help("這場會議不再提示")
            Button("重新辨識說話者…") { model.requestRediarize() }
                .primaryActionStyle()
                .help("只重新分辨誰在說話，逐字稿的文字不會變")
        }
        .pageColumn(padding: 20)
        .padding(.vertical, 8)
        .font(.callout)
        .controlSize(.small)
        .background(Color.signal.opacity(0.08))
    }

    /// 有待確認的校正建議時，顯示在搜尋列下方；可以展開依詞處理（同一個詞的每一處一起接受或忽略）
    private var correctionBar: some View {
        let groups = detail.correctionGroups
        return VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 10) {
                Image(systemName: "text.magnifyingglass").foregroundStyle(Color.signal)
                Text("\(pendingCorrections) 處可能聽錯的字，已標在逐字稿裡")
                Button(showCorrectionGroups ? "收起" : "依詞處理（\(groups.count) 組）") { showCorrectionGroups.toggle() }
                    .buttonStyle(.link)
                    .help("同一個詞的每一處一起接受或忽略")
                Spacer()
                Button("全部忽略") { model.rejectAllCorrections() }
                // 會議頁的 tint 是一般的字色（design §102.5）：主要動作的按鈕自己指定青瓷綠，不然視窗在最前面時是黑底、字看不見（GitHub #39）
                Button("全部接受") { model.acceptAllCorrections() }
                    .primaryActionStyle()
                    .help("把所有建議套用到逐字稿，之後還能逐條還原")
            }
            .pageColumn(padding: 20)
            .padding(.vertical, 8)
            if showCorrectionGroups {
                Divider()
                // 組數少時照內容的高度，超過 220 才捲動（ScrollView 的理想高度是內容的高度，最多 220）
                ScrollView {
                    VStack(alignment: .leading, spacing: 6) {
                        ForEach(groups, id: \.first!.id) { group in correctionGroupRow(group) }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .pageColumn(padding: 20)
                    .padding(.vertical, 8)
                }
                .frame(maxHeight: 220)
                .fixedSize(horizontal: false, vertical: true)
            }
        }
        .font(.callout)
        .controlSize(.small)
        .background(Color.signal.opacity(0.08))
    }

    /// 一組「原文 → 建議」：點文字跳到第一處
    private func correctionGroupRow(_ group: [Correction]) -> some View {
        let first = group[0]
        let ids = group.compactMap(\.id)
        return HStack(alignment: .firstTextBaseline, spacing: 8) {
            Button {
                model.flashSegment(first.segmentId)
            } label: {
                Text("「\(first.original)」→「\(first.suggestion)」").fontWeight(.medium).meetingText()
            }
            .buttonStyle(.plain)
            .help("跳到第一處")
            Text("\(group.count) 處").foregroundStyle(.secondary).monospacedDigit()
            Text(first.reason).foregroundStyle(.secondary).lineLimit(1)
            Spacer(minLength: 8)
            Button("忽略") { model.rejectCorrections(ids) }
                .buttonStyle(.link)
            Button(group.count > 1 ? "接受 \(group.count) 處" : "接受") { model.acceptCorrections(ids) }
                .buttonStyle(.link)
        }
        .font(.caption)
    }

    /// 一則校正建議：待確認的有接受、忽略；已接受的可以還原
    @ViewBuilder
    private func correctionLine(_ c: Correction) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            if c.status == "accepted" {
                Text("已改成「\(c.suggestion)」（原本是「\(c.original)」）")
                    .foregroundStyle(.secondary)
                Button("還原") { if let id = c.id { model.revertCorrection(id) } }
                    .buttonStyle(.link)
            } else {
                Text("「\(c.original)」→「\(c.suggestion)」").fontWeight(.medium).meetingText()
                Text(c.reason).foregroundStyle(.secondary).lineLimit(2)
                Spacer(minLength: 8)
                Button("忽略") { if let id = c.id { model.rejectCorrection(id) } }
                    .buttonStyle(.link)
                Button("接受") { if let id = c.id { model.acceptCorrection(id) } }
                    .buttonStyle(.link)
            }
        }
        .contentFont(.caption)
    }

    private func screenRow(_ screen: MeetingDocument) -> some View {
        ScreenRow(screen: screen, highlighted: screen.id == model.highlightScreen)
            .id("screen-\(screen.id ?? 0)")
    }

    @ViewBuilder
    private func row(_ segment: Segment, bookmarked: Set<Int64>) -> some View {
        let isHighlighted = segment.id == model.highlightSegment
        HStack(alignment: .firstTextBaseline, spacing: 14) {
            // 正在播放的那一段，時間點用強調色（design §101.2）
            PlayingTimeButton(playing: playing, picker: picker, segment: segment)
                .frame(width: 58 * scale, alignment: .trailing)
            if let idx = segment.speaker {
                Button {
                    // 重新命名說話者（R160.2）：主視窗打開同一個彈窗
                    model.renamingSpeaker = idx
                } label: {
                    // 頭像加名字（design §58.2、R83.2）
                    HStack(spacing: 6) {
                        PersonAvatar(name: detail.speakerName(idx) ?? "", color: Color.speaker(idx), isMe: idx == detail.selfIdx)
                            .alignmentGuide(.firstTextBaseline) { $0[VerticalAlignment.center] + 4 * scale }
                        Text(detail.speakerName(idx) ?? "")
                    }
                }
                .buttonStyle(.plain)
                .contentFont(.callout, weight: .medium)
                .foregroundStyle(Color.speaker(idx))
                .frame(width: 96 * scale, alignment: .leading)
                .lineLimit(1)
                .help("點一下重新命名這位說話者")
            }
            if splittingId == segment.id {
                splitEditor(segment)
            } else if editingId == segment.id {
                VStack(alignment: .trailing, spacing: 6) {
                    SegmentEditField(buffer: edit, onChange: scheduleEditDraft, onSubmit: saveEdit)
                    HStack(spacing: 8) {
                        Button("取消") { cancelEdit() }
                            .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                            .keyboardShortcut(.cancelAction)
                        SegmentSaveButton(buffer: edit, action: saveEdit)
                    }
                }
            } else {
                // 每一段的校正建議（design §17.4）：待確認的標在文字上並列出，已接受的可以還原，已拒絕的不顯示
                // 精簡（R96）：顯示精簡版的文字，不標校正建議（校正對的是原文）；改過的句子沒有精簡版，照原文
                let clean = cleanMode ? segment.id.flatMap { detail.cleanLines[$0] } : nil
                let corrections = clean == nil ? (segment.id.flatMap { detail.correctionsBySegment[$0] } ?? []) : []
                // 譯文（R132.9）：照顯示方式排在原文上面、下面，或只看譯文（design §106.4）
                let translated = translation(of: clean ?? segment.text)
                VStack(alignment: .leading, spacing: 4) {
                    if let translated, translationDisplay == .translationFirst { translationText(translated, primary: true, segment) }
                    if translated == nil || translationDisplay != .translationOnly {
                        let original = Text(clean.map { AttributedString($0) } ?? highlighted(segment.text, corrections: corrections,
                                                                                            current: segment.id != nil && segment.id == currentMatch))
                        Group {
                            if translated != nil && translationDisplay == .translationFirst {
                                original.contentFont(.callout).foregroundStyle(.secondary)
                            } else {
                                original.meetingText()
                            }
                        }
                        .textSelection(.enabled)
                        .fixedSize(horizontal: false, vertical: true)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .textClicks(clean ?? segment.text, double: { startEdit(segment) }) { model.play(segment, from: $0) }
                        .overlay { SelectingCover(picker: picker) }
                    }
                    if let translated, translationDisplay == .translationOnly { translationText(translated, primary: true, segment) }
                    if let translated, translationDisplay == .originalFirst { translationText(translated, primary: false, segment) }
                    ForEach(corrections) { correctionLine($0) }
                }
            }
        }
        .padding(.vertical, 6)
        .padding(.horizontal, 10)
        .background { RowBackground(playing: playing, picker: picker, segmentId: segment.id, highlighted: isHighlighted) }
        .overlay(alignment: .leading) {
            if segment.lowConfidence {
                RoundedRectangle(cornerRadius: 1).fill(Color.signal).frame(width: 3).padding(.vertical, 6)
            }
        }
        // 標成重點的句子（R8.5）：星號畫在列左邊的空白，跟第一行對齊
        .overlay(alignment: .topLeading) {
            if let id = segment.id, bookmarked.contains(id) {
                Image(systemName: "star.fill")
                    .font(.system(size: 9 * scale))
                    .foregroundStyle(Color.celadon)
                    .offset(x: -14, y: 6 + 5 * scale)
                    .help("已標記")
                    .accessibilityLabel("已標記")
            }
        }
        // 自己畫的選單（R105.4、design §79）：可以選取的文字上按右鍵原本跳出系統的文字選單，空白處沒有選單（GitHub #19）；
        // app 層級的事件監看比文字先收到右鍵，這一句的任何地方都是同一份。滑過時右邊多一顆「⋯」，同紀錄的條目（R160.16）
        .floatingRowMenu(onClick: { clickRow(segment, $0) }) { rowMenu(segment) }
        .help(segment.lowConfidence ? "辨識信心低，建議對照錄音確認" : "")
    }

    /// 一段的譯文：主要的（翻譯在上、只看翻譯）用一般的字，次要的（原文在上）灰色小一號；雙擊同樣是改原文
    @ViewBuilder private func translationText(_ text: String, primary: Bool, _ segment: Segment) -> some View {
        Group {
            if primary { Text(text).meetingText() } else { Text(text).contentFont(.callout).foregroundStyle(.secondary) }
        }
        .textSelection(.enabled)
        .fixedSize(horizontal: false, vertical: true)
        .frame(maxWidth: .infinity, alignment: .leading)
        .textClicks(text, double: { startEdit(segment) }) { model.play(segment, from: $0) }
        .overlay { SelectingCover(picker: picker) }
    }

    // MARK: 拆成兩句（R70、design §46.2）

    private func startSplit(_ id: Int64) {
        guard let index = detail.segments.firstIndex(where: { $0.id == id }) else { return }
        if model.detailStatus?.isActive == true {
            model.noticeMessage = String(localized: "正在處理這場會議，完成後才能改說話者")
            return
        }
        if keepsUnsavedEdit(show: true) { return }
        picker.selection.end()
        // 預設：下一句的說話者；下一句是同一位時用上一句的；都是同一位時新的說話者
        let current = detail.segments[index].speaker
        let next = detail.segments.dropFirst(index + 1).first?.speaker
        let previous = index > 0 ? detail.segments[index - 1].speaker : nil
        splitTarget = [next, previous].compactMap { $0 }.first { $0 != current }
        // 前半句預設照舊（R70.9）
        splitHead = current
        splitOffset = nil
        splittingId = id
    }

    /// 前半句、後半句（去掉頭尾的空白）；任一邊沒有字是 nil（R70.2，同 `AppDatabase.splitSegment`）
    private func splitParts(_ text: String) -> (head: String, tail: String)? {
        guard let offset = splitOffset else { return nil }
        let ns = text as NSString
        guard offset > 0, offset < ns.length else { return nil }
        let blanks = CharacterSet(charactersIn: " \t\n\r\u{3000}")
        let head = ns.substring(to: offset).trimmingCharacters(in: blanks)
        let tail = ns.substring(from: offset).trimmingCharacters(in: blanks)
        return head.isEmpty || tail.isEmpty ? nil : (head, tail)
    }

    @ViewBuilder
    private func splitEditor(_ segment: Segment) -> some View {
        let parts = splitParts(segment.text)
        VStack(alignment: .leading, spacing: 6) {
            Text("在文字裡點一下要拆開的地方").font(.caption).foregroundStyle(.secondary)
            SplitTextView(text: segment.text, scale: scale, offset: $splitOffset)
                .frame(minHeight: 40)
                .sheetFieldBox(focused: true)
            if let parts {
                Text("前半句：…\(String(parts.head.suffix(8)))｜後半句：\(String(parts.tail.prefix(8)))…")
                    .font(.caption).foregroundStyle(.secondary).meetingText()
            }
            // 放不下一行時，按鈕換到下一行
            ViewThatFits(in: .horizontal) {
                HStack {
                    splitSpeakers(segment)
                    Spacer()
                    splitButtons(segment, enabled: parts != nil)
                }
                VStack(alignment: .leading, spacing: 6) {
                    splitSpeakers(segment)
                    HStack {
                        Spacer()
                        splitButtons(segment, enabled: parts != nil)
                    }
                }
            }
        }
    }

    /// 前半句、後半句各是誰說的（R70.1、R70.9）：其他說話者、同一位、新的說話者；自己畫的選單（R105.5）
    private func splitSpeakers(_ segment: Segment) -> some View {
        let label = { (idx: Int?) -> String in
            guard let idx else { return String(localized: "新的說話者") }
            let name = detail.speakerName(idx) ?? ""
            return idx == segment.speaker ? String(localized: "\(name)（同一位）") : name
        }
        let speakers = detail.speakers.keys.sorted()
        let choices = { (selected: Int?, pick: @escaping (Int?) -> Void) -> [MenuEntry] in
            MenuEntry.choices(speakers.map { (Int?.some($0), label($0)) }, selected: selected, pick)
                + [.divider] + MenuEntry.choices([(Int?.none, label(nil))], selected: selected, pick)
        }
        return HStack(spacing: 14) {
            HStack(spacing: 6) {
                Text("前半句是").foregroundStyle(.secondary)
                FloatingMenuDropdown(label(splitHead), name: String(localized: "前半句是"), bordered: true) {
                    choices(self.splitHead) { self.splitHead = $0 }
                }
            }
            HStack(spacing: 6) {
                Text("後半句是").foregroundStyle(.secondary)
                FloatingMenuDropdown(label(splitTarget), name: String(localized: "後半句是"), bordered: true) {
                    choices(self.splitTarget) { self.splitTarget = $0 }
                }
            }
        }
        .font(.callout)
    }

    private func splitButtons(_ segment: Segment, enabled: Bool) -> some View {
        HStack {
            Button("取消") { splittingId = nil }
                .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                .keyboardShortcut(.cancelAction)
            Button("拆開") {
                guard let id = segment.id, let offset = splitOffset else { return }
                splittingId = nil
                // 前半句沒換人就照舊（不算使用者指定）
                model.splitSegment(id, at: offset, to: splitTarget, headTo: splitHead == segment.speaker ? nil : .some(splitHead))
            }
            .buttonStyle(SheetPillButtonStyle(.primary, compact: true))
            .disabled(!enabled)
        }
    }

    /// 除了 idx 以外的說話者（合併、改說話者的選單）
    private func otherSpeakers(than idx: Int?) -> [(idx: Int, name: String)] {
        detail.speakers.keys.sorted().filter { $0 != idx }.map { ($0, detail.speakerName($0) ?? "") }
    }

    // MARK: 一次選好幾句（R182、design §151）

    /// 點在一句上：⌘ 加入或拿掉、⇧ 選一段；選取中直接點也是加入或拿掉。回傳 true 是用掉了，不給文字、名字的按鈕
    private func clickRow(_ segment: Segment, _ click: RowClick) -> Bool {
        guard let id = segment.id, segment.kind == "final", id != editingId, id != splittingId else { return false }
        let on = picker.selection.isOn
        // 選取中點時間照樣播放：要聽才知道是誰說的
        if on, click.flags.isEmpty, click.fromLeft < 10 + 58 * scale + 7 { return false }
        // 還沒開始選時 ⇧ 點照舊是延伸選起來的字
        guard click.flags == .command || on && (click.flags.isEmpty || click.flags == .shift) else { return false }
        guard on || readyToSelect() else { return true }
        click.window.makeFirstResponder(nil)   // 之後的 Delete、⌘C 是給選取的句子，不是搜尋框、剛剛選起來的字
        if click.flags == .shift {
            picker.selection.extend(to: id, listed: visibleSegments.compactMap(\.id))
        } else {
            picker.selection.toggle(id, endsWhenEmpty: click.flags == .command)
        }
        return true
    }

    /// 右鍵「選取多句」：先選這一句，接著直接點別句
    private func startSelecting(_ id: Int64) {
        guard picker.selection.isOn || readyToSelect() else { return }
        NSApp.keyWindow?.makeFirstResponder(nil)
        picker.selection.start(with: id)
    }

    /// 有一句改到一半還沒存就不開始選（說是哪一句）；沒打字的、正在選從哪裡拆的收起來
    private func readyToSelect() -> Bool {
        if keepsUnsavedEdit(show: false) { return false }
        splittingId = nil
        return true
    }

    /// 選起來的句子，照逐字稿的順序。看不到的（剛換了篩選）不算，不會動到看不見的
    private var selectedSegments: [Segment] {
        let ids = picker.selection.ids
        return visibleSegments.filter { $0.id.map(ids.contains) == true }
    }

    private struct ListedKey: Equatable {
        var speaker: Int?
        var clean: [Int64: String]?
        var segments: [Segment]   // 同一份陣列比對不用逐段看
    }
    /// 列出來的句子換了：說話者篩選、原文／精簡、逐字稿變了
    private var listedKey: ListedKey { ListedKey(speaker: speakerFilter, clean: cleanMode ? detail.cleanLines : nil, segments: detail.segments) }

    private var selectionBar: some View {
        SelectionBar(picker: picker, meetingId: detail.meeting.id ?? 0, hasSpeakers: !detail.speakers.isEmpty, listed: { visibleSegments.compactMap(\.id) },
                     copy: copySelected, speakers: { selectedSpeakerChoices() }, delete: deleteSelected)
    }

    /// 選起來的有兩句以上時，在上面按右鍵是整批的選單（同下面那一條）；其他照那一句的
    private func rowMenu(_ segment: Segment) -> [MenuEntry] {
        guard picker.selection.isOn, let id = segment.id, picker.selection.ids.contains(id) else { return segmentMenu(segment) }
        let count = selectedSegments.count
        guard count > 1 else { return segmentMenu(segment) }
        var entries: [MenuEntry] = [.action(String(localized: "拷貝 \(count) 句"), icon: "doc.on.doc", shortcut: "⌘C", copySelected)]
        if !detail.speakers.isEmpty {
            entries.append(.submenu(String(localized: "這 \(count) 句是誰說的"), icon: "person", selectedSpeakerChoices()))
        }
        entries.append(.action(String(localized: "結束選取"), icon: "xmark", shortcut: "esc") { picker.selection.end() })
        return entries + [.divider, .action(String(localized: "刪除 \(count) 句"), icon: "trash", shortcut: "⌫", destructive: true, deleteSelected)]
    }

    /// 「是誰說的」：選起來的都是同一位說的時不列那一位
    private func selectedSpeakerChoices() -> [MenuEntry] {
        let segments = selectedSegments
        let speakers = Set(segments.map(\.speaker))
        return speakerChoices(for: segments.compactMap(\.id), current: speakers.count == 1 ? segments[0].speaker : nil)
    }

    private func copySelected() {
        let colon = ExportText(detail.meeting.meetingLanguage).colon
        model.copyText(SentenceSelection.copied(selectedSegments.map { (detail.speakerName($0.speaker), shownText($0)) }, colon: colon))
    }

    private func deleteSelected() {
        if model.deleteSegments(selectedSegments.compactMap(\.id)) { picker.selection.end() }
    }

    /// 畫面上那一句的字：精簡版時是精簡過的
    private func shownText(_ segment: Segment) -> String {
        cleanMode ? segment.id.flatMap { detail.cleanLines[$0] } ?? segment.text : segment.text
    }

    /// 一句的右鍵選單（R105.4）：播放、編輯、拷貝；正式逐字稿再加拆句、改說話者、分成兩場、刪除、復原
    private func segmentMenu(_ segment: Segment) -> [MenuEntry] {
        // 點在哪個字上：從那個字開始播（R183）；「⋯」、空白的地方從句子的開頭
        let word = TextClickRegistry.shared.word(at: FloatingMenuController.shared.opening)
        var entries: [MenuEntry] = [
            .action(String(localized: "從這裡播放"), icon: "play", shortcut: word == nil ? nil : String(localized: "⌥ 點一下")) {
                if let word { word { model.play(segment, from: $0) } } else { model.play(segment, from: nil) }
            },
            .action(String(localized: "編輯這一句"), icon: "pencil") { startEdit(segment, fromMenu: true) },   // 同「拆成兩句」「刪除這句」用「句」（R160.8）
            .action(String(localized: "拷貝"), icon: "doc.on.doc") { model.copyText(shownText(segment)) },
        ]
        if let id = segment.id, segment.kind == "final", !picker.selection.ids.contains(id) {
            entries.append(.action(picker.selection.isOn ? String(localized: "加入選取") : String(localized: "選取多句"), icon: "checkmark.circle",
                                   shortcut: String(localized: "⌘ 點一下")) { startSelecting(id) })
        }
        // 標成重點（R8.5）：用重點標記；落在這一句的標記都算
        if let id = segment.id {
            let marks = detail.bookmarks.filter { detail.bookmarkSegmentId(at: $0.time) == id }.compactMap(\.id)
            entries.append(marks.isEmpty
                ? .action(String(localized: "標記重點"), icon: "star") { model.addBookmark(at: segment.start, label: Bookmark.sentenceLabel(segment.text)) }
                : .action(String(localized: "取消重點"), icon: "star.slash") { marks.forEach(model.deleteBookmark) })
        }
        guard let id = segment.id, segment.kind == "final" else { return entries }
        entries.append(.divider)
        // 改這句的說話者（design §24.3、R23.2）
        if !detail.speakers.isEmpty {
            entries.append(.action(String(localized: "拆成兩句…"), icon: "arrow.triangle.branch") { startSplit(id) })   // R70
            entries.append(.submenu(String(localized: "這句是誰說的"), icon: "person", speakerChoices(for: [id], current: segment.speaker)))
            let run = detail.speakerRun(around: id)
            if run.count > 1 {
                entries.append(.submenu(String(localized: "這段連續的話是誰說的（\(run.count) 句）"), icon: "person.2",
                                        speakerChoices(for: run, current: segment.speaker)))
            }
        }
        // 分割會議（R90、design §64）：第一句之前沒有東西，不能從第一句分
        if detail.segments.first(where: { $0.kind == "final" })?.id != id {
            entries.append(.action(String(localized: "從這裡分成兩場…"), icon: "rectangle.split.2x1") { model.splitMeetingRequest = id })
        }
        // 復原最近一次說話者的調整、刪除（R44.4、R89）：有東西可復原才出現
        if let label = detail.speakerUndoLabel {
            entries.append(.action(String(localized: "復原：\(label)"), icon: "arrow.uturn.backward") { model.undoSpeakerEdit() })
        }
        // 刪除放最後、前面分隔線（R160.8）
        entries += [.divider, .action(String(localized: "刪除這句"), icon: "trash", destructive: true) { model.deleteSegment(id) }]   // R89
        // 這句的說話者說的所有句子（R171.1、design §144）：只有一位說話者、這句沒有說話者時不放
        if let speaker = segment.speaker, detail.canDeleteLines(of: speaker), let name = detail.speakers[speaker] {
            entries.append(.action(String(localized: "刪除「\(name)」說的所有句子…"), icon: "trash", destructive: true) {
                model.requestDeleteSpeakerSegments(speaker)
            })
        }
        return entries
    }

    private func speakerChoices(for ids: [Int64], current: Int?) -> [MenuEntry] {
        func reassign(_ idx: Int?) {
            // 改的是選起來的那幾句：做完就結束選取（不能改的時候留著）
            if model.reassignSegments(ids, to: idx), picker.selection.ids == Set(ids) { picker.selection.end() }
        }
        return otherSpeakers(than: current).map { speaker in MenuEntry.action(speaker.name) { reassign(speaker.idx) } }
            + [.divider, .action(String(localized: "新的說話者")) { reassign(nil) }]
    }

    /// current：目前跳到的那一段，搜尋到的字底色深一點（R111.3）
    private func highlighted(_ text: String, corrections: [Correction] = [], current: Bool = false) -> AttributedString {
        var attributed = AttributedString(text)
        // 待確認的校正建議：原文加底線和底色
        for c in corrections where c.status == "pending" {
            if let range = attributed.range(of: c.original) {
                attributed[range].underlineStyle = .single
                attributed[range].backgroundColor = Color.signal.opacity(0.2)
            }
        }
        let q = query.trimmingCharacters(in: .whitespaces)
        guard !q.isEmpty else { return attributed }
        var searchRange = attributed.startIndex..<attributed.endIndex
        while let range = attributed[searchRange].range(of: q, options: .caseInsensitive) {
            attributed[range].backgroundColor = Color.signal.opacity(current ? 0.7 : 0.35)
            searchRange = range.upperBound..<attributed.endIndex
        }
        return attributed
    }

    /// 跳到上一個（-1）、下一個（1）符合的段落，到頭繞回（R111.1）
    private func step(_ delta: Int) {
        let found = matches
        guard !found.isEmpty else { return }
        matchCursor = ((matchCursor + delta) % found.count + found.count) % found.count
        currentMatch = found[matchCursor]
        matchJump += 1
    }

    /// 回傳有沒有打開編輯（雙擊沒打開時照平常選一個詞）。fromMenu：右鍵「編輯這一句」，不是雙擊
    @discardableResult
    private func startEdit(_ segment: Segment, fromMenu: Bool = false) -> Bool {
        if model.detailStatus?.isActive == true {
            model.noticeMessage = String(localized: "正在處理這場會議，完成後才能編輯逐字稿")
            return false
        }
        // 選取中點兩下是加入又拿掉；從選單編輯就結束選取
        if picker.selection.isOn {
            guard fromMenu else { return false }
            picker.selection.end()
        }
        // 已經在改這一句了（按到下面的譯文）、別句改到一半：不重來、不換過去
        if editingId != nil, editingId == segment.id || keepsUnsavedEdit(show: fromMenu) { return false }
        edit.start(segment.text)
        edit.focusOnAppear = true
        editingId = segment.id
        return true
    }

    /// 有一句改到一半還沒存：打的字不能不見，說是哪一句（R105.4）。沒打字的直接收起來。
    /// show：帶到那一句（可能捲遠了、被說話者篩選藏起來）；雙擊也可能是在選詞、拷貝，不動畫面
    private func keepsUnsavedEdit(show: Bool) -> Bool {
        guard let editingId else { return false }
        guard edit.isChanged, let segment = detail.segments.first(where: { $0.id == editingId }) else {
            cancelEdit()
            return false
        }
        model.noticeMessage = String(localized: "\(TimeFormat.string(segment.start)) 那一句改到一半，先儲存或取消")
        if show { model.flashSegment(editingId) }
        return true
    }

    /// 正在改的那一句現在的字；沒有在改、那一句不見了是 nil
    private var editedText: String? {
        editingId.flatMap { detail.segmentIndex[$0] }.map { detail.segments[$0].text }
    }

    /// 正在改字：清單不跟著播放捲、別台的版本先不套用。那一句刪掉了（打過的字留著，等按「復原」）不算
    private var isEditing: Bool { editedText != nil }

    /// 正在選從哪裡拆，同上。那一句不見了（刪掉、復原、重新轉錄）、被篩選藏起來時框也不在畫面上，不算：不然播放不跟、別台的更新一直擋著，看不出為什麼
    private var isSplitting: Bool { splittingId.map(isListed) == true }

    private func saveEdit() {
        guard let id = editingId, !edit.isEmpty else { return }   // 全部刪掉不是取消：留在編輯，「儲存」停用、寫原因
        if let text = edit.textToSave { model.updateSegment(id, text: text) }
        clearEditDraft()
        editingId = nil
    }

    private func cancelEdit() {
        clearEditDraft()
        editingId = nil
    }

    private func clearEditDraft() {
        edit.draftTask?.cancel()
        model.deleteDrafts(detail.meeting.id!, prefix: "segment:")
    }

    /// 打字停 0.8 秒存一次
    private func scheduleEditDraft() {
        guard editingId != nil else { return }
        edit.draftTask?.cancel()
        edit.draftTask = Task {
            try? await Task.sleep(for: .milliseconds(800))
            guard !Task.isCancelled else { return }
            saveEditDraft()
        }
    }

    /// 跟原本一樣（剛開始編輯、改回原樣）就不留草稿
    private func saveEditDraft() {
        guard let editingId else { return }
        model.saveDraft(detail.meeting.id!, key: "segment:\(editingId)", text: edit.isChanged ? edit.text : "")
    }

    /// 上次沒存的編輯：回到編輯狀態，內容是草稿
    private func restoreEditDraft() {
        guard editingId == nil, let draft = model.latestDraft(detail.meeting.id!, prefix: "segment:"),
              let id = Int64(draft.key.dropFirst("segment:".count)),
              let segment = detail.segments.first(where: { $0.id == id }) else { return }
        edit.start(segment.text, draft: draft.text)
        edit.focusOnAppear = false   // 自己回到編輯的，不搶焦點（切到這個分頁時空白鍵是播放）
        editingId = id
        model.flashSegment(id)
    }
}

/// 彈窗裡的次要按鈕（膠囊）按了打開自己畫的選單（R105.5）：改名小視窗的「合併到…」
struct MenuPillButton: View {
    let title: String
    let help: String
    let entries: () -> [MenuEntry]
    @State private var box = MenuAnchorBox()

    var body: some View {
        Button(title) {
            if let view = box.view { FloatingMenuController.shared.show(entries(), below: view) }
        }
        .buttonStyle(SheetPillButtonStyle(.secondary))
        .background(MenuAnchor(box: box))
        .fixedSize()
        .help(help)
        #if DEBUG
        .onAppear { FloatingMenuDropdownRegistry.shared.add(title, box: box, entries: entries) }
        #endif
    }
}

struct SmallDotLabelStyle: LabelStyle {
    func makeBody(configuration: Configuration) -> some View {
        HStack(spacing: 5) {
            RoundedRectangle(cornerRadius: 1).fill(Color.signal).frame(width: 3, height: 12)
            configuration.title
        }
    }
}

/// 播放中的段落（design §21.12、GitHub #62）：只有每一列的時間點、底色讀它，換段時只重畫看得到的那幾列
@MainActor @Observable
private final class PlayingSegment {
    var id: Int64?
}

/// 看得到的段落：一般的 class，捲動時改它不會讓畫面重算
private final class VisibleRows {
    var ids: Set<Int64> = []
    /// 上次自動捲到播放中的那一句的時間（syncFollowPaused 在動畫跑完前不算被捲走）、動畫跑完後要再判斷一次
    var autoScrolledAt = Date.distantPast
    var recheckPending = false
    var follow = PlaybackFollow()
}

/// 播放跟隨（design §21.12）：訂閱播放時間（每 0.1 秒變一次，不讓 SwiftUI 觀察，GitHub #62），算出目前的段落，換段時才更新
private struct PlaybackFollower: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail
    let playing: PlayingSegment
    /// 換到另一段、換了播放位置、開始播：現在的段落（還沒有句子是 nil）、是不是跳過去的（時間軸、時間點換了位置，不是播到下一段）
    let onChange: (Int64?, Bool) -> Void
    @State private var last = LastTime()

    /// 上次收到的播放時間、跳轉次數：一般的 class，改它不會讓畫面重算
    final class LastTime {
        var value: Double?
        var seeks = 0
    }

    var body: some View {
        Color.clear.frame(width: 0, height: 0)
            .onReceive(model.player.time) { follow($0) }
            .onChange(of: model.player.isPlaying) { follow(model.player.currentTime, toggled: true) }
            .onChange(of: detail.segments.count) { follow(model.player.currentTime) }
    }

    private func follow(_ time: Double, toggled: Bool = false) {
        // 播放時每次前進 0.1 秒左右（倍速 2 倍是 0.2 秒）；差得多就是換了位置
        let sought = model.player.seeks != last.seeks
        let jumped = sought || (last.value.map { abs(time - $0) > 1.5 } ?? true)
        last.value = time
        last.seeks = model.player.seeks
        let id = model.player.isPlaying || time > 0 ? detail.segmentId(at: time) : nil
        // 跳到正在播的同一句（再按一次同一個重點標記，GitHub #68）也要通知：那一句可能已經被捲出畫面。
        // 只認真的換了位置（seek），不用時間差推測：主執行緒卡一下時差也會超過 1.5 秒，不能把使用者捲走的畫面拉回來
        let moved = playing.id != id
        guard moved || sought || toggled else { return }
        if moved { playing.id = id }
        onChange(id, moved ? jumped : sought)
    }
}

private struct PlayingTimeButton: View {
    let playing: PlayingSegment
    let picker: SentencePicker
    let segment: Segment

    var body: some View {
        TimeButton(time: TimeFormat.string(segment.start), seek: segment.start, highlighted: segment.id != nil && playing.id == segment.id)
            // 選起來的是灰底，VoiceOver 看不到：每一列第一個唸到的是時間
            .accessibilityAddTraits(segment.id.map(picker.selection.ids.contains) == true ? .isSelected : [])
    }
}

/// 一列的底：選起來的灰色（同側欄的選取，不用強調色），播放中的青瓷綠，從別的地方跳過來的（搜尋、紀錄的出處）琥珀色
private struct RowBackground: View {
    let playing: PlayingSegment
    let picker: SentencePicker
    let segmentId: Int64?
    let highlighted: Bool

    var body: some View {
        let isPlaying = segmentId != nil && playing.id == segmentId
        let isSelected = segmentId.map(picker.selection.ids.contains) == true
        RoundedRectangle(cornerRadius: 6)
            .fill(isSelected ? Color.primary.opacity(0.11) : isPlaying ? Color.celadon.opacity(0.13) : highlighted ? Color.signal.opacity(0.18) : .clear)
    }
}

/// 選取中，清單最後多留一點空白：最後幾句捲得到那一條的上面
private struct SelectionBarSpace: View {
    let picker: SentencePicker

    var body: some View {
        if picker.selection.isOn { Color.clear.frame(height: 52) }
    }
}

/// 拆成兩句時放游標的文字（design §46.2）：看得到游標、選得到位置，但不能改字。位置用 UTF-16（NSString 的單位）
private struct SplitTextView: NSViewRepresentable {
    let text: String
    let scale: CGFloat
    @Binding var offset: Int?

    func makeNSView(context: Context) -> NSTextView {
        let view = NSTextView()
        view.delegate = context.coordinator
        view.isRichText = false
        view.drawsBackground = false
        view.textContainerInset = NSSize(width: 2, height: 2)
        view.setAccessibilityLabel(String(localized: "要拆開的句子"))
        view.string = text
        view.font = .systemFont(ofSize: NSFont.systemFontSize * scale)
        view.textContainer?.widthTracksTextView = true
        DispatchQueue.main.async { view.window?.makeFirstResponder(view) }
        return view
    }

    func updateNSView(_ view: NSTextView, context: Context) {
        context.coordinator.parent = self
        if view.string != text { view.string = text }
        view.font = .systemFont(ofSize: NSFont.systemFontSize * scale)
    }

    func sizeThatFits(_ proposal: ProposedViewSize, nsView view: NSTextView, context: Context) -> CGSize? {
        guard let width = proposal.width, let container = view.textContainer, let layout = view.layoutManager else { return nil }
        container.containerSize = NSSize(width: max(width - 4, 10), height: .greatestFiniteMagnitude)
        layout.ensureLayout(for: container)
        return CGSize(width: width, height: ceil(layout.usedRect(for: container).height) + 4)
    }

    func makeCoordinator() -> Coordinator { Coordinator(parent: self) }

    final class Coordinator: NSObject, NSTextViewDelegate {
        var parent: SplitTextView
        init(parent: SplitTextView) { self.parent = parent }

        /// 不能改字（打字、貼上、刪除都擋掉），游標照樣看得到
        func textView(_ textView: NSTextView, shouldChangeTextIn range: NSRange, replacementString: String?) -> Bool { false }

        func textViewDidChangeSelection(_ notification: Notification) {
            guard let view = notification.object as? NSTextView else { return }
            let location = view.selectedRange().location
            parent.offset = location == NSNotFound ? nil : location
        }
    }
}

/// 編輯中那一句的文字（GitHub #66）：放在這個物件、只有輸入框的 view 讀。放在 TranscriptTab 的 @State 的話，
/// 每打一個字整份逐字稿（2,000 句的會議）都要重算，打字跟不上
@Observable
final class SegmentEditBuffer {
    var text = ""
    /// 那一句現在的字，在別的地方被改了也跟著換（follow）
    @ObservationIgnored private var saved = ""
    /// 改到一半還沒存
    var isChanged: Bool { text != saved }
    var isEmpty: Bool { text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
    /// 按「儲存」要寫的字；沒有改（只多了頭尾的空白也是）是 nil
    var textToSave: String? {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return isChanged && !trimmed.isEmpty && trimmed != saved ? trimmed : nil
    }

    func start(_ saved: String, draft: String? = nil) {
        self.saved = saved
        text = draft ?? saved
    }

    /// 那一句在別的地方被改了（用詞修正、接受校正建議）：還沒打字的框跟著換成新的字，不然接著打、存回去的是舊的；打過字的留著
    func follow(_ latest: String) {
        if !isChanged { text = latest }
        saved = latest
    }

    /// 使用者按了編輯才給焦點
    @ObservationIgnored var focusOnAppear = false
    /// 存草稿的計時（打字停 0.8 秒）：不讓畫面觀察，重排計時不會重畫逐字稿
    @ObservationIgnored var draftTask: Task<Void, Never>?
}

/// 單句編輯的輸入框：打字只重畫自己；改了就通知存草稿（design §21.15）
private struct SegmentEditField: View {
    @Bindable var buffer: SegmentEditBuffer
    let onChange: () -> Void
    let onSubmit: () -> Void
    @FocusState private var focused: Bool

    var body: some View {
        TextField("段落內容", text: $buffer.text, axis: .vertical).meetingText()
            .textFieldStyle(.sheet)
            .focused($focused)
            .onAppear {
                guard buffer.focusOnAppear else { return }
                buffer.focusOnAppear = false
                DispatchQueue.main.async { focused = true }
            }
            .onSubmit(onSubmit)
            .onChange(of: buffer.text) { _, _ in onChange() }
    }
}

/// 「儲存」：沒有字時停用。自己的 view 讀編輯中的字，打字時不重算整份逐字稿
private struct SegmentSaveButton: View {
    let buffer: SegmentEditBuffer
    let action: () -> Void

    var body: some View {
        let empty = buffer.isEmpty
        Button("儲存", action: action)
            .buttonStyle(SheetPillButtonStyle(.primary, compact: true))
            .disabled(empty)
            .help(empty ? "這一段不能是空的" : "")
    }
}
