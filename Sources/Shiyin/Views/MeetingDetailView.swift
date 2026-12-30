import SwiftUI

struct MeetingDetailView: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail

    private var isRecordingThis: Bool { model.recorder.meetingId == detail.meeting.id }
    private var isTrashed: Bool { detail.meeting.deletedAt != nil }

    var body: some View {
        @Bindable var model = model
        VStack(spacing: 0) {
            // 換會議時重新建立：編輯會議資訊的彈窗、猜到的名字的視窗、與會者的選單是這場的（D256）；頁首不大，重建不會慢
            MeetingTop(detail: detail, isRecording: isRecordingThis)
                .id(detail.meeting.id)

            Divider()

            if isRecordingThis {
                RecordingPanel(detail: detail).id(detail.meeting.id)
            } else {
                // 看以前的某一版會議紀錄時（R115.2），紀錄分頁和播放條的議題帶用那一版
                let shown = model.viewingNotes.map { detail.showingNotesVersion($0.notes) } ?? detail
                Group {
                    switch model.tab {
                    // 換會議時重新建立：編輯中的狀態、草稿是每場會議自己的（design §21.15）；紀錄換會議時要先存好正在編輯的（onDisappear）
                    case .summary: NotesPage(detail: shown).id(detail.meeting.id)
                    case .transcript: TranscriptTab(detail: detail).id(detail.meeting.id)
                    case .ask: AskTab(detail: detail).id(detail.meeting.id)
                    }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                // 換會議時重新建立：議題帶滑過時開著的卡片是這場的
                if detail.meeting.hasAudio { PlayerBar(detail: shown).id(detail.meeting.id) }
                else if let id = detail.meeting.id, let cloud = CloudRecords.downloadingAudio(id) {
                    // 錄音還在從雲端下載：打開時馬上同步一輪（這場排最前面），下載好就換成播放條（design §117.3）
                    CloudAudioDownloading(cloud: cloud, meetingId: id)
                        .task(id: detail.meeting.id) { await cloud.sync() }
                } else if detail.audioInCloud {
                    // 這台沒有留錄音（本機只留最近的錄音，R152）：按「下載」再拉回來
                    CloudAudioOffloaded(meetingId: detail.meeting.id!)
                }
            }
        }
        .environment(\.meetingLanguage, detail.meeting.meetingLanguage)   // 內容的字形、標題字型（design §18.6）
        .contentTextScale()   // 會議內容的文字大小（design §38.5）
        // 提示條的「一起改…」（R163.2）：用詞修正帶好錯誤寫法、正確寫法
        .sheet(item: $model.replacePrefill) { prefill in
            ReplaceSheet(initialFind: prefill.find, initialReplacement: prefill.replacement)
        }
        // 文字按鈕、連結用一般的字色；青瓷綠只給正在播放這類狀態，各自明寫（design §102.5、R128.6）
        .tint(Color.primary)
        .navigationTitle(detail.meeting.displayTitle)
        .toolbar {
            // 工具列不畫玻璃膠囊、分頁是文字按鈕（design §102.1、R128.1）
            if !isRecordingThis {
                ToolbarItem(placement: .principal) {
                    ToolbarTabs(selection: $model.tab)
                }
                .sharedBackgroundVisibility(.hidden)
                // 垃圾桶裡的會議不能操作
                if !isTrashed {
                    // 匯出放在「更多」左邊，看得到（R60、design §38.6）
                    ToolbarItem(placement: .primaryAction) {
                        ExportMenu()
                    }
                    .sharedBackgroundVisibility(.hidden)
                    ToolbarItem(placement: .primaryAction) {
                        MoreMenu(detail: detail)
                    }
                    .sharedBackgroundVisibility(.hidden)
                }
            }
            SettingsToolbarItem()
        }
    }
}

/// 頁首的資訊列（design §16.3、§59）：資訊和選單放得下就排一行（中間撐開），放不下選單換到下一行，資訊用整行的寬度。
/// 原本用 ViewThatFits：每次排版都把兩種擺法（裡面的與會者又有四種）整個量一遍，畫面上任何地方一動
/// （打字、捲動、展開筆記）頁首就跟著重量，2,000 句的會議打一個字要卡 0.2 秒（GitHub #66）。
/// 兩個子 view 的理想大小、換行時資訊的大小記在 cache，內容變了 SwiftUI 會叫 updateCache 才重量
struct InfoRowLayout: Layout {
    /// 同一行時資訊和選單中間至少留的寬（原本 HStack 的兩段間距）、換行時兩行之間
    var gap: CGFloat = 24
    var lineSpacing: CGFloat = 8

    struct Cache {
        var info: CGSize
        var menus: CGSize
        /// 換行時資訊在各個寬度下的大小：與會者多、英文介面常走這條，一樣不每次重量。
        /// 排版時也會用很窄的寬度問最小大小，這時與會者的 ViewThatFits 四種排法都要量過，很花時間
        var wrapped: [CGFloat: CGSize] = [:]
    }

    func makeCache(subviews: Subviews) -> Cache { measure(subviews) }

    /// 會議頁每次重畫（切分頁、資料重讀）都會叫到：資訊、選單的理想大小沒變時，換行的大小也不會變（資訊列只有一行，
    /// lineLimit(1)），留著不重量（切到逐字稿一次省約 20 毫秒，2026-12-15 量到）
    func updateCache(_ cache: inout Cache, subviews: Subviews) {
        let new = measure(subviews)
        if new.info != cache.info || new.menus != cache.menus { cache = new }
    }

    private func measure(_ subviews: Subviews) -> Cache {
        Cache(info: subviews[0].sizeThatFits(.unspecified), menus: subviews[1].sizeThatFits(.unspecified))
    }

    private func oneLine(_ width: CGFloat, _ cache: Cache) -> Bool {
        cache.info.width + gap + cache.menus.width <= width
    }

    private func wrappedInfo(_ width: CGFloat, _ subviews: Subviews, _ cache: inout Cache) -> CGSize {
        if let info = cache.wrapped[width] { return info }
        let info = subviews[0].sizeThatFits(ProposedViewSize(width: width, height: nil))
        if cache.wrapped.count >= 8 { cache.wrapped.removeAll() }   // 拉視窗大小時不一直變多
        cache.wrapped[width] = info
        return info
    }

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout Cache) -> CGSize {
        // 沒給寬度（問理想大小）時排一行
        guard let width = proposal.width, !oneLine(width, cache) else {
            return CGSize(width: proposal.width ?? cache.info.width + gap + cache.menus.width, height: max(cache.info.height, cache.menus.height))
        }
        let info = wrappedInfo(width, subviews, &cache)
        return CGSize(width: width, height: info.height + lineSpacing + cache.menus.height)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout Cache) {
        if oneLine(bounds.width, cache) {
            let height = max(cache.info.height, cache.menus.height)
            subviews[0].place(at: CGPoint(x: bounds.minX, y: bounds.minY + (height - cache.info.height) / 2), proposal: ProposedViewSize(cache.info))
            subviews[1].place(at: CGPoint(x: bounds.maxX - cache.menus.width, y: bounds.minY + (height - cache.menus.height) / 2),
                              proposal: ProposedViewSize(cache.menus))
        } else {
            let info = wrappedInfo(bounds.width, subviews, &cache)
            subviews[0].place(at: bounds.origin, proposal: ProposedViewSize(width: bounds.width, height: info.height))
            subviews[1].place(at: CGPoint(x: bounds.minX, y: bounds.minY + info.height + lineSpacing), proposal: ProposedViewSize(cache.menus))
        }
    }
}

struct MeetingHeader: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail
    @State private var editing = false

    var body: some View {
        let meeting = detail.meeting
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline, spacing: 12) {
                Text(meeting.displayTitle)
                    .contentTitleFont(26)
                    .textSelection(.enabled)
                    .lineLimit(2)
                // 灰色的鉛筆、分享圖示（design §102.2、R128.2）
                HStack(spacing: 2) {
                    QuietIconButton(systemImage: "pencil", label: String(localized: "編輯"),
                                    help: String(localized: "編輯會議資訊（名稱、日期、與會者…）")) { editing = true }
                        // 同其他彈窗的樣子（R106、design §80）
                        .sheet(isPresented: $editing) {
                            EditInfoForm(meeting: meeting) { editing = false }
                        }
                    // 分享（R125.1）：透過企業伺服器或用檔案
                    QuietIconButton(systemImage: "person.badge.plus", label: String(localized: "分享"),
                                    help: String(localized: "傳給同事、建立連結，或存成 .shiyin 用 AirDrop、Mail 傳")) {
                        model.shareTarget = ShareTarget(meetingId: meeting.id!)
                    }
                }
                .alignmentGuide(.firstTextBaseline) { $0[VerticalAlignment.center] + 5 }
                Spacer(minLength: 0)
            }
            // 分享的狀態（D212）：打開會議頁時問一次伺服器；沒分享過不會連網
            Color.clear.frame(height: 0).task(id: meeting.id) { if let id = meeting.id { await model.loadShareDetail(id) } }
            // 範本和語言選單放在資訊列右邊，標題才能用整行的寬度（英文標題比較長，design §16.3）；
            // 資訊列放不下時（說話者多、英文字比較長），選單改到下一行，說話者名字才不會被截斷（InfoRowLayout）
            InfoRowLayout {
                infoRow(meeting)
                HStack(spacing: 12) { menus(meeting) }
            }
        }
    }

    private func infoRow(_ meeting: Meeting) -> some View {
        HStack(spacing: 16) {
            if meeting.folderId != nil {
                // 子資料夾寫完整路徑（R153、design §128.3）
                Label(model.folderPathText(meeting.folderId), systemImage: "folder").help("這場會議所在的資料夾")
            }
            // 分享（R125.4、R125.5）：分享出去的寫幾個人、有沒有連結（點了打開分享視窗）；匯入的分享寫是誰分享的
            if let share = model.shareDetails[meeting.id ?? -1] {
                Button { model.shareTarget = ShareTarget(meetingId: meeting.id!) } label: {
                    Label(share.recipients.isEmpty ? String(localized: "已建立連結")
                          : share.link == nil ? String(localized: "已分享給 \(share.recipients.count) 人")
                          : String(localized: "已分享給 \(share.recipients.count) 人・連結"), systemImage: "person.2")
                }
                .buttonStyle(.plain)
                .help("看名單、連結，或停止分享")
            }
            if let from = meeting.sharedFrom, !from.isEmpty {
                Label("來自 \(from) 的分享", systemImage: "tray.and.arrow.down")
            }
            Text("\(meeting.meetingDate) \(DateText.weekday(meeting.meetingDate))")
            if meeting.durationSeconds != nil { Text(TimeFormat.duration(meeting.durationSeconds)) }
            // 從網址匯入的來源（R156.8、design §131.8）：網站名稱，點了用瀏覽器打開
            if !meeting.sourceUrl.isEmpty, let url = URL(string: meeting.sourceUrl) {
                Button { NSWorkspace.shared.open(url) } label: {
                    Label(MediaLink.siteName(url), systemImage: "link")
                }
                .buttonStyle(.plain)
                .help(meeting.sourceUrl)
            }
            // 雲端紀錄（design §117.5）：已同步、等著上傳
            if let id = meeting.id { CloudMeetingBadge(meetingId: id) }
            if let minutes = detail.untranscribedMinutes {
                // 自動停止的錄音（design §35.3、R48.3）：後面沒人說話的部分沒有轉錄
                Label("最後 \(minutes) 分鐘沒有人說話，沒有轉錄", systemImage: "moon.zzz")
                    .help("錄音中很久沒人說話，拾音自動停止了錄音。要轉錄全部的話，用「更多 → 重新處理 → 重新轉錄」。")
            }
            if !detail.speakers.isEmpty {
                // 與會者：頭像加名字，最多 4 位，其他收成「+N」（design §59、R84.1）。
                // 放不下時少放幾位、其他收進「+N」：不然手動改的名字會被擠到看不見（GitHub #50）。資料夾、日期這些先排，與會者用剩下的寬
                let ids = detail.speakers.keys.sorted()
                ViewThatFits(in: .horizontal) {
                    speakerChips(ids, visible: 4)
                    speakerChips(ids, visible: 3)
                    speakerChips(ids, visible: 2)
                    speakerChips(ids, visible: 1)
                }
                .layoutPriority(-1)
            } else if !meeting.participantList.isEmpty {
                Text(meeting.participantList.joined(separator: String(localized: "、")))
            }
        }
        .lineLimit(1)
        .font(.callout)
        .foregroundStyle(.secondary)
    }

    /// 前 visible 位與會者，其他收成「+N」選單（design §59）：每一位一個子選單，內容同點他的名字（R84.1；GitHub #50）
    private func speakerChips(_ ids: [Int], visible: Int) -> some View {
        let more = Array(ids.dropFirst(visible))
        return HStack(spacing: 10) {
            ForEach(ids.prefix(visible), id: \.self) { idx in speakerChip(idx) }
            if !more.isEmpty {
                // 自己畫的選單（R105.5、design §79）
                FloatingMenuDropdown(name: String(localized: "其他與會者"), chevron: false, help: String(localized: "其他與會者"), entries: {
                    // 聲紋自動帶入的名字照樣標「自動」（同外面的名字，GitHub #61）
                    more.map { idx in
                        .submenu(detail.speakers[idx] ?? "", badge: detail.speakerSources[idx] == "voiceprint" ? String(localized: "自動") : nil, nameMenu(idx))
                    }
                }) {
                    Text("+\(more.count)")
                }
            }
        }
    }

    /// 一位與會者：頭像加名字。選單按鈕只畫得出文字，頭像放在選單外面
    @ViewBuilder
    private func speakerChip(_ idx: Int) -> some View {
        let name = detail.speakers[idx] ?? ""
        HStack(spacing: 5) {
            PersonAvatar(name: name, color: Color.speaker(idx), size: 20, isMe: idx == detail.selfIdx, scales: false)
            if detail.speakerSources[idx] == "voiceprint" {
                AutoSpeakerName(name: name) { nameMenu(idx) }
            } else {
                // 名字是灰字，說話者的顏色只留在頭像（design §102.2、R128.3）
                Button { startRenaming(idx) } label: { Text(name) }
                    .buttonStyle(.plain)
                    .help("重新命名「\(name)」，整場的逐字稿和會議紀錄都會跟著改")
            }
        }
        // 自己畫的右鍵選單（R105.5）：app 層級看右鍵，按鈕吃不掉
        .floatingContextMenu { speakerMenu(idx) }
    }

    /// 點名字的選單：自動帶入的是「是別人／不是他」（R33.4）；其他的同右鍵（重新命名、合併到）。「+N」裡的子選單也用這份
    private func nameMenu(_ idx: Int) -> [MenuEntry] {
        guard detail.speakerSources[idx] == "voiceprint" else { return speakerMenu(idx) }
        let name = detail.speakers[idx] ?? ""
        let others = detail.speakerCandidates[idx] ?? []
        var items: [MenuEntry] = []
        if !others.isEmpty {
            items.append(.header(String(localized: "是別人：")))
            items += others.map { other in .action(other) { model.renameSpeaker(idx, to: other) } }
            items.append(.divider)
        }
        items.append(.action(String(localized: "其他人…")) { startRenaming(idx) })
        items += [.divider, .action(String(localized: "不是\(name)（不知道是誰）")) { model.rejectVoiceprintMatch(idx) }]
        return items + deleteLinesEntries(idx)
    }

    /// 說話者的右鍵（R100）：重新命名、合併到別的說話者（同逐字稿）
    private func speakerMenu(_ idx: Int) -> [MenuEntry] {
        var items: [MenuEntry] = [.action(String(localized: "重新命名…"), icon: "pencil") { startRenaming(idx) }]
        let others = detail.speakers.keys.sorted().filter { $0 != idx }
        if !others.isEmpty {
            items.append(.submenu(String(localized: "合併到"), icon: "person.2", others.map { other in
                .action(detail.speakers[other] ?? "") { model.mergeSpeaker(idx, into: other) }
            }))
        }
        return items + deleteLinesEntries(idx)
    }

    /// 「刪除「X」說的所有句子…」（R171.1、design §144）：放最後、前面分隔線、紅字；只有一位說話者時不放
    private func deleteLinesEntries(_ idx: Int) -> [MenuEntry] {
        guard detail.canDeleteLines(of: idx), let name = detail.speakers[idx] else { return [] }
        return [.divider, .action(String(localized: "刪除「\(name)」說的所有句子…"), icon: "trash", destructive: true) {
            model.requestDeleteSpeakerSegments(idx)
        }]
    }

    /// 重新命名說話者（R160.2）：同逐字稿，主視窗打開同一個彈窗
    private func startRenaming(_ idx: Int) { model.renamingSpeaker = idx }

    /// 「會議設定」：範本、會議語言、大約幾個人放在一起（design §59、R84.2）；文件選單照舊
    @ViewBuilder
    private func menus(_ meeting: Meeting) -> some View {
        let template = model.templates.first { $0.id == meeting.templateId }?.displayName ?? String(localized: "一般會議")
        let recordingThis = model.recorder.isRecording && model.recorder.meetingId == meeting.id
        // 自己畫的選單（R105.5、design §79）：沒有框，跟資訊列同一層，不比標題搶眼（design §59）；灰字（design §102.2）
        FloatingMenuDropdown(recordingThis && meeting.minSpeakers != nil
                             ? String(localized: "\(template)・\(meeting.meetingLanguage.name)・大約 \(meeting.minSpeakers ?? 0) 人")
                             : String(localized: "\(template)・\(meeting.meetingLanguage.name)"),
                             systemImage: "slider.horizontal.3",
                             help: recordingThis
                                ? String(localized: "範本、會議語言、大約幾個人。人多、吵雜或手機放在桌上錄音時，先告訴拾音大約幾個人，說話者會分得比較準")
                                : String(localized: "範本和會議語言。換了之後，從「更多 → 重新處理」重新轉錄或重新整理會議紀錄")) {
            var items: [MenuEntry] = [.header(String(localized: "範本"))]
            items += MenuEntry.choices(model.templates.map { ($0.id, $0.displayName) }, selected: meeting.templateId) { model.setTemplate($0) }
            // 會議語言（design §16.3）
            items += [.divider, .header(String(localized: "會議語言"))]
            items += MenuEntry.choices(MeetingLanguage.allCases.map { ($0, $0.name) }, selected: meeting.meetingLanguage) { model.setMeetingLanguage($0) }
            // 錄音中先填人數（design §26.2）：錄完轉錄時用。十幾個選項放子選單，選單才不會比螢幕高
            if recordingThis {
                let counts: [(value: Int?, title: String)] = [(nil, String(localized: "自動判斷"))]
                    + (2...12).map { (n: Int) -> (value: Int?, title: String) in (n, String(localized: "\(n) 人")) }
                items += [.divider, .submenu(String(localized: "大約幾個人"), icon: "person.3",
                                             MenuEntry.choices(counts, selected: meeting.minSpeakers) { model.setMinSpeakers($0) })]
            } else if meeting.deletedAt == nil {
                // 錄完才發現人數不對（R22.5、GitHub #57）：同一個地方打開重新辨識說話者，在那裡選大約幾個人
                items += [.divider, .action(String(localized: "大約幾個人…"), icon: "person.3") { model.requestRediarize() }]
            }
            return items
        }
        .foregroundStyle(.secondary)
        // 會議的參考文件（design §39.4）：垃圾桶裡的會議不放
        if meeting.deletedAt == nil { DocumentsMenu(detail: detail).foregroundStyle(.secondary) }
    }
}

/// 工具列中間的分頁（design §102.1、R128.1）：文字按鈕，選到的有淡灰底、字照常的顏色，不用分段控制和強調色
struct ToolbarTabs: View {
    @Binding var selection: DetailTab
    @State private var hovered: DetailTab?

    var body: some View {
        HStack(spacing: 2) {
            ForEach(DetailTab.allCases) { tab in
                let selected = tab == selection
                Button { selection = tab } label: {
                    Text(tab.label)
                        .font(.system(size: 13))
                        .foregroundStyle(selected ? Color.primary : Color.secondary)
                        .padding(.horizontal, 12)
                        .frame(height: 26)
                        .background(selected ? Color.primary.opacity(0.09) : hovered == tab ? Color.primary.opacity(0.05) : .clear,
                                    in: RoundedRectangle(cornerRadius: 8))
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .onHover { hovered = $0 ? tab : (hovered == tab ? nil : hovered) }
                .accessibilityAddTraits(selected ? .isSelected : [])
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(Text("分頁"))
    }
}

/// 修改標題、日期、與會者
struct EditInfoForm: View {
    @Environment(AppModel.self) private var model
    let meeting: Meeting
    let onDone: () -> Void
    @State private var title = ""
    @State private var date = Date()
    @State private var participants = ""
    /// 打開時三個欄位寫的：彈窗開著時整理剛好取好標題、說話者改了名字、別台改了日期，沒動過的欄位不會被當成使用者改的（R160.5）
    @State private var opened = (title: "", date: "", participants: "")

    var body: some View {
        let edited = title.trimmingCharacters(in: .whitespaces)
        // 沒改就不能按（R160.5）；標題清空是交給整理時取名（同匯入的「選填」），可以存
        let changed = edited != opened.title || DateText.string(date) != opened.date || participants != opened.participants
        VStack(alignment: .leading, spacing: 18) {
            SheetHeader(title: String(localized: "編輯會議資訊"),
                        subtitle: edited.isEmpty ? String(localized: "標題空白時，整理會議紀錄時會自動取名。") : String(localized: "標題、日期、與會者。"),
                        onClose: onDone)
            VStack(alignment: .leading, spacing: 6) {
                SheetFieldLabel(String(localized: "標題"))
                SheetTextField(placeholder: String(localized: "標題"), text: $title, focusOnAppear: true)
            }
            VStack(alignment: .leading, spacing: 6) {
                SheetFieldLabel(String(localized: "會議日期"))
                SheetDateField(label: String(localized: "會議日期"), date: $date)
            }
            VStack(alignment: .leading, spacing: 6) {
                SheetFieldLabel(String(localized: "與會者"))
                SheetTextField(placeholder: String(localized: "用逗號分隔"), text: $participants)
            }
            // 從網址匯入的來源（R156.8）：點了用瀏覽器打開
            if let url = URL(string: meeting.sourceUrl), !meeting.sourceUrl.isEmpty {
                HStack(spacing: 4) {
                    Text("來源：").foregroundStyle(.secondary)
                    Link(MediaLink.siteName(url), destination: url)
                        .help(meeting.sourceUrl)
                }
                .font(.callout)
            }
            HStack(spacing: 10) {
                Spacer()
                Button("取消", action: onDone)
                    .buttonStyle(SheetPillButtonStyle(.secondary))
                    .keyboardShortcut(.cancelAction)
                Button("儲存") {
                    // 沒動過的不存。標題欄預先填的是顯示用的標題（還沒命名時是檔名），存了會被當成自訂標題鎖住，整理時不會再取名；
                    // 與會者預先帶入的說話者也不寫進去（說話者之後改名，這裡才不會留著舊名字）
                    let day = DateText.string(date)
                    model.updateInfo(title: edited == opened.title ? nil : edited, date: day == opened.date ? nil : day,
                                     participants: participants == opened.participants ? nil : participants)
                    onDone()
                }
                .buttonStyle(SheetPillButtonStyle(.primary))
                .keyboardShortcut(.defaultAction)
                .disabled(!changed)
                .help(changed ? "" : String(localized: "還沒有修改"))
            }
        }
        .sheetChrome()
        .onAppear {
            title = meeting.displayTitle
            date = DateText.date(meeting.meetingDate) ?? Date()
            // 原本填的加上會議頁上方的說話者（GitHub #50）
            let names = (model.detail?.meeting.id == meeting.id ? model.detail?.speakers : nil)?.sorted { $0.key < $1.key }.map(\.value) ?? []
            participants = meeting.participantsWithSpeakers(names, separator: String(localized: "、"))
            opened = (title.trimmingCharacters(in: .whitespaces), DateText.string(date), participants)
        }
    }
}

struct TrashBanner: View {
    @Environment(AppModel.self) private var model
    let meetingId: Int64

    var body: some View {
        HStack(spacing: 12) {
            Label("這場會議在垃圾桶裡，30 天後會永久刪除", systemImage: "trash")
            Spacer()
            Button("還原") { model.restore(meetingId) }
            Button("永久刪除…", role: .destructive) { model.confirmPurge = [meetingId] }   // 會開確認（R160.8）
        }
        .font(.callout)
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
        .background(Color.secondary.opacity(0.1), in: RoundedRectangle(cornerRadius: 8))
    }
}

/// 錄音快被公司規定刪掉（R142.3、design §114.3）：灰色的提示條，「匯出錄音…」打開匯出視窗、選好錄音
struct RetentionBanner: View {
    @Environment(AppModel.self) private var model
    let daysLeft: Int

    var body: some View {
        HStack(spacing: 12) {
            Label(daysLeft == 0 ? String(localized: "錄音今天會依公司規定刪除，逐字稿和會議紀錄會留著。")
                                : String(localized: "錄音會在 \(daysLeft) 天後依公司規定刪除，逐字稿和會議紀錄會留著。"),
                  systemImage: "info.circle")
                .lineLimit(2)
            Spacer(minLength: 8)
            Button("匯出錄音…") {
                model.exportInitialItem = .audio
                model.openExportSheet()
            }
        }
        .font(.callout)
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
        .background(Color.secondary.opacity(0.1), in: RoundedRectangle(cornerRadius: 8))
    }
}

/// 橫幅的說明最多幾行（同它自己的 lineLimit）
struct BannerLines: LayoutValueKey {
    static let defaultValue = 2
}

/// 橫幅裡「說明＋右邊的按鈕」的排法（design §22.2）：按鈕照自己的大小、說明拿剩下的寬度。
/// 剩下的寬度讓說明在它的行數內放不下時，按鈕換到說明下面一行、靠右。
/// 原本是 HStack：說明跟按鈕平分寬度（按鈕的字被截掉），英文三顆按鈕時說明只剩「Queued on Shiyin…」
struct BannerLayout: Layout {
    var spacing: CGFloat = 12
    var rowSpacing: CGFloat = 8
    /// 說明再短也要有這麼寬才跟按鈕同一行（比它短的說明照自己的寬度）
    var minContent: CGFloat = 180
    /// 換行時每一行尾巴空著的：一行的寬度要比「整句的寬度 ÷ 行數」多這麼多才放得下（差不多一個長的英文字）
    var wrapSlack: CGFloat = 56

    private struct Plan {
        var stacked: Bool
        /// 給說明的寬度（nil 是照它自己的）
        var room: CGFloat?
        var size: CGSize
    }

    private func plan(width: CGFloat?, _ subviews: Subviews) -> Plan {
        guard subviews.count == 2 else { return Plan(stacked: false, room: width, size: subviews.first?.sizeThatFits(ProposedViewSize(width: width, height: nil)) ?? .zero) }
        let natural = subviews[0].sizeThatFits(.unspecified)
        let buttons = subviews[1].sizeThatFits(.unspecified)
        let gap = buttons.width > 0 ? spacing : 0
        guard let width, width.isFinite else {
            return Plan(stacked: false, room: nil, size: CGSize(width: natural.width + gap + buttons.width, height: max(natural.height, buttons.height)))
        }
        let room = width - buttons.width - gap
        let lines = CGFloat(max(1, subviews[0][BannerLines.self]))
        if room >= min(natural.width, max(minContent, natural.width / lines + wrapSlack)) {
            let content = subviews[0].sizeThatFits(ProposedViewSize(width: room, height: nil))
            return Plan(stacked: false, room: room, size: CGSize(width: width, height: max(content.height, buttons.height)))
        }
        let content = subviews[0].sizeThatFits(ProposedViewSize(width: width, height: nil))
        let below = subviews[1].sizeThatFits(ProposedViewSize(width: width, height: nil))
        return Plan(stacked: true, room: width, size: CGSize(width: width, height: content.height + rowSpacing + below.height))
    }

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        plan(width: proposal.width, subviews).size
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        let plan = plan(width: bounds.width, subviews)
        guard subviews.count == 2 else {
            subviews.first?.place(at: bounds.origin, anchor: .topLeading, proposal: ProposedViewSize(width: bounds.width, height: nil))
            return
        }
        if plan.stacked {
            subviews[0].place(at: bounds.origin, anchor: .topLeading, proposal: ProposedViewSize(width: bounds.width, height: nil))
            subviews[1].place(at: CGPoint(x: bounds.maxX, y: bounds.maxY), anchor: .bottomTrailing, proposal: ProposedViewSize(width: bounds.width, height: nil))
        } else {
            subviews[0].place(at: CGPoint(x: bounds.minX, y: bounds.midY), anchor: .leading, proposal: ProposedViewSize(width: plan.room, height: nil))
            subviews[1].place(at: CGPoint(x: bounds.maxX, y: bounds.midY), anchor: .trailing, proposal: .unspecified)
        }
    }
}

/// 工作進度、失敗原因
struct StatusBanner: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    let detail: MeetingDetail

    var body: some View {
        if model.applyingEdit == detail.meeting.id {
            // 編輯會議、分成兩場、還原：接錄音要幾秒（design §81.5）
            HStack(spacing: 10) {
                ProgressView().controlSize(.small)
                Text("正在套用編輯…")
                Spacer(minLength: 12)
            }
            .font(.callout)
            .foregroundStyle(.secondary)
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
            .background(Color.secondary.opacity(0.06), in: RoundedRectangle(cornerRadius: 8))
        } else if let status = model.detailStatus, status != .recording, let content = content(status) {
            BannerLayout {
                content.layoutValue(key: BannerLines.self, value: lines(status))
                HStack(spacing: 12) { actions(status) }
            }
            .font(.callout)
            .padding(.horizontal, 14)
            .padding(.vertical, 10)
            .background(background(status), in: RoundedRectangle(cornerRadius: 8))
        } else if let helper = model.runner.running.values.first(where: {
            $0.job.meetingId == detail.meeting.id && ($0.job.kind == .correct || $0.job.kind == .nameSpeakers || $0.job.kind == .rediarize)
        }) {
            // 背景的輔助工作（design §21.2）：不算會議的狀態，但讓使用者知道還在跑
            let provider = helper.provider?.shortLabel ?? ""
            HStack(spacing: 10) {
                ProgressView().controlSize(.small)
                switch helper.job.kind {
                case .correct: Text("正在用 \(provider) 檢查可能聽錯的字…")
                case .rediarize: Text("正在重新辨識說話者…")
                default: Text("正在用 \(provider) 猜說話者的名字…")
                }
                Spacer(minLength: 12)
                Button("取消") { model.cancelJobs() }
            }
            .font(.callout)
            .foregroundStyle(.secondary)
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
            .background(Color.secondary.opacity(0.06), in: RoundedRectangle(cornerRadius: 8))
        } else if let result = model.helperResult, result.meetingId == detail.meeting.id {
            // 做完的結果留在同一個位置（GitHub #67），按「知道了」收起
            HStack(spacing: 10) {
                Image(systemName: "checkmark.circle")
                Text(result.text)
                Spacer(minLength: 12)
                Button("知道了") { model.helperResult = nil }
            }
            .font(.callout)
            .foregroundStyle(.secondary)
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
            .background(Color.secondary.opacity(0.06), in: RoundedRectangle(cornerRadius: 8))
        }
    }

    /// 說明最多幾行（失敗的原因三行，其他兩行）：BannerLayout 用來決定按鈕要不要換到下一行
    private func lines(_ status: MeetingStatus) -> Int {
        if case .failed = status { return 3 }
        return 2
    }

    private func content(_ status: MeetingStatus) -> AnyView? {
        let running = model.runner.runningJob(for: detail.meeting.id!)
        switch status {
        case .queued:
            if detail.latestJob?.kind == .download { return AnyView(Label("排隊等待下載", systemImage: "clock")) }
            guard detail.latestJob?.kind == .transcribe else { return AnyView(Label("排隊等待整理", systemImage: "clock")) }
            // 排第幾（R122.3、design §96.3）：不算正在轉的那場
            switch model.queuePosition(detail.meeting.id!) {
            case 0?: return AnyView(Label("排隊等待轉錄，下一個就輪到這場", systemImage: "clock"))
            case let ahead?: return AnyView(Label("排隊等待轉錄，前面還有 \(ahead) 場在排隊", systemImage: "clock"))
            case nil: return AnyView(Label("排隊等待轉錄", systemImage: "clock"))
            }
        case .transcribing(_, _) where running?.server?.waiting == true:
            // 在等企業伺服器（連不上、登入失效，R50.5）：不顯示百分比
            return AnyView(Label(running?.server?.text ?? "", systemImage: "clock").lineLimit(2))
        case .transcribing(_, let stage) where running?.server?.queued == true:
            // 在伺服器上排隊：進度不會動，不顯示百分比、剩餘時間（同上面的排隊等待轉錄）
            let note = running?.server?.text ?? ""
            return AnyView(Label(String(localized: "\(stage)中") + (note.isEmpty ? "" : String(localized: "，\(note)")), systemImage: "clock").lineLimit(2))
        case .transcribing(let progress, let stage):
            let note = running?.server?.text ?? ""
            return AnyView(HStack(spacing: 10) {
                // 字先拿寬度、進度條放不下時縮短：原本進度條固定 160，英文「Transcribing on the enterprise server 10%」
                // 在 960 寬的視窗只剩一百多點、折成三四行（design §22.2）
                Text(transcribingText(progress, stage: stage, remaining: running?.remaining) + (note.isEmpty ? "" : String(localized: "，\(note)")))
                    .monospacedDigit().layoutPriority(1)
                if let progress {
                    ProgressView(value: progress).frame(minWidth: 60, idealWidth: 160, maxWidth: 160).tint(.signal)
                } else {
                    ProgressView().controlSize(.small)
                }
            })
        case .summarizing:
            let provider = running?.provider?.shortLabel ?? ""
            return AnyView(HStack(spacing: 10) {
                ProgressView().controlSize(.small)
                switch running?.job.kind {
                case .revise: Text("正在用 \(provider) 依你的回答修正會議紀錄…")
                default: Text("正在用 \(provider) 整理會議紀錄…")
                }
            })
        case .failed(let kind, let stored):
            let message = MeetingLanguage.uiStored(stored)
            return AnyView(Label {
                Text(kind == .transcribe ? String(localized: "轉錄失敗：\(message)")
                     : kind == .download ? String(localized: "下載失敗：\(message)") : String(localized: "整理失敗：\(message)"))
                    .lineLimit(3).textSelection(.enabled)
            } icon: {
                Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.red)
            })
        case .cancelled:
            return AnyView(Label(detail.latestJob?.kind == .download ? String(localized: "已取消下載") : String(localized: "已取消轉錄"),
                                 systemImage: "xmark.circle"))
        default:
            return nil
        }
    }

    @ViewBuilder
    private func actions(_ status: MeetingStatus) -> some View {
        switch status {
        case .transcribing where model.runner.runningJob(for: detail.meeting.id!)?.server != nil:
            // 企業伺服器在排隊、連不上時，可以改在這台 Mac 轉錄（R50.5）
            Button("改在這台電腦轉錄") { model.runner.transcribeLocally(meetingId: detail.meeting.id!) }
            // 雲端的額度用完（R136.7）
            if model.runner.runningJob(for: detail.meeting.id!)?.server?.quota == true { Button("升級方案…") { model.openCloudPricing() } }
            // 免費方案在拾音雲端排隊、前面有人（R167.2）
            if model.runner.runningJob(for: detail.meeting.id!)?.server?.upgrade == true { Button("訂閱優先轉錄…") { model.openCloudPricing() } }
            Button("取消") { model.cancelJobs() }
        case .queued where (model.queuePosition(detail.meeting.id!) ?? 0) > 0:
            // 先轉錄這場（R122.3、design §96.3）：已經是下一個時不放
            Button("先轉錄這場") { model.prioritizeTranscription([detail.meeting.id!], announce: false) }
            Button("取消") { model.cancelJobs() }
        case .queued, .transcribing, .summarizing: Button("取消") { model.cancelJobs() }
        case .failed(.download, _):
            // 從網址匯入的下載（R156.7）：同一個網址再排一次
            Button("重新下載") { model.retry() }
        case .failed(let kind, _):
            // 設定問題（沒登入、key 錯誤…）而且還沒修好（R46.2、design §34.4）：給修的按鈕，不放「重試」（重試也一樣會失敗）
            if kind != .transcribe, LLMError.isSetupProblem(errorKind: detail.latestJob?.errorKind),
               let problem = model.summarizerProblem {
                Button(problem.actionTitle) {
                    switch problem.action {
                    case .openSettings: openWindow.settings(problem.settingsPage)
                    case .login(let provider): CLILogin.openLogin(provider)
                    }
                }
            } else {
                // 登入問題（3.1.2）：先引導重新登入，登入完再按重試
                if kind != .transcribe, LLMError.needsLogin(errorKind: detail.latestJob?.errorKind, provider: AppSettings.provider) {
                    // 桌面版附的 codex：打開那個 app 登入（R55.3）
                    let title = CLILogin.desktopApp(AppSettings.provider).map { String(localized: "打開 \($0) 登入") }
                        ?? String(localized: "重新登入 \(AppSettings.provider.shortLabel)")
                    Button(title) { CLILogin.openLogin(AppSettings.provider) }
                }
                // 雲端的整理次數用完（R136.7）
                if kind != .transcribe, detail.latestJob?.errorKind == "LLMError.quota" { Button("升級方案…") { model.openCloudPricing() } }
                // 比雲端方案的單場上限長（R136.7）：改在這台電腦轉，或升級後重試
                if kind == .transcribe, detail.latestJob?.errorKind == ServerTranscriber.TooLong.kind {
                    Button("改在這台電腦轉錄") { model.retryLocally() }
                    Button("升級方案…") { model.openCloudPricing() }
                }
                Button(detail.retryTranscribes ? "開始轉錄" : "重試") { model.retry() }
            }
        case .cancelled: Button(detail.latestJob?.kind == .download ? String(localized: "重新下載") : String(localized: "重新轉錄")) { model.retry() }
        default: EmptyView()
        }
    }

    private func background(_ status: MeetingStatus) -> Color {
        if case .failed = status { return Color.red.opacity(0.1) }
        return Color.signal.opacity(0.12)
    }

    private func transcribingText(_ progress: Double?, stage: String, remaining: TimeInterval?) -> String {
        guard let progress else { return stage.isEmpty ? String(localized: "準備轉錄…") : "\(stage)…" }
        var text = String(localized: "\(stage.isEmpty ? String(localized: "轉錄") : stage)中 \(Int(progress * 100))%")
        if let remaining, remaining > 0 {
            text += remaining < 60 ? String(localized: "，快好了") : String(localized: "，約剩 \(Int((remaining / 60).rounded(.up))) 分鐘")
        }
        return text
    }
}

/// 右上角的「匯出」（R60、design §38.6）：按下打開匯出對話框，箭頭直接複製會議紀錄。
/// 按鈕和箭頭分成兩個控制項，各自有輔助使用的名字（A11Y1：分割選單的箭頭在 VoiceOver 沒有名字）。
/// 工具列的選單建立一次就不更新，動作在按下時才看目前選取的會議（同「更多」）
struct ExportMenu: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        ControlGroup {
            Button { model.openExportSheet() } label: {
                Label("匯出", systemImage: "square.and.arrow.up")
            }
            .labelStyle(.titleAndIcon)
            .help("匯出會議紀錄、逐字稿或錄音（⌘E）；箭頭可以直接複製會議紀錄")
            Menu {
                Button("複製會議紀錄：保留格式（貼到 Word、Notion、郵件）") { model.copyNotes(.rich) }
                Button("複製會議紀錄：Markdown") { model.copyNotes(.markdown) }
                Button("複製會議紀錄：純文字（貼到 Slack、訊息）") { model.copyNotes(.plain) }
                Divider()
                Button("複製心智圖（圖片）") { model.copyMindMap() }
            } label: {
                Label(MeetingLanguage.ui(zh: "複製", en: "Copy"), systemImage: "chevron.down")   // 「複製」在別處是另存一份（Duplicate）
            }
            .menuIndicator(.hidden)
            .help("複製會議紀錄或心智圖")
            .accessibilityLabel(Text(MeetingLanguage.ui(zh: "複製", en: "Copy")))
        }
        .controlGroupStyle(.navigation)
    }
}

struct MoreMenu: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail

    // 工具列右上角的選單建立一次就不會更新（換會議、工作開始或結束都一樣，加 .id 也沒用），
    // 所以這裡不預先停用：按下時由 AppModel 檢查目前的會議，不能做就說明原因
    var body: some View {
        // 三項（R44.4、R60，design §33.2、§38.6）：重新處理的四個動作收成子選單；兩個「復原」回到紀錄的編輯列和說話者的改名處；
        // 匯出、複製會議紀錄在左邊的「匯出」
        Menu {
            Menu("重新處理", systemImage: "arrow.clockwise") {
                Button("重新整理會議紀錄", systemImage: "arrow.clockwise") { model.resummarize() }
                Button("檢查可能聽錯的字", systemImage: "text.magnifyingglass") { model.checkTranscript() }
                Button("再找不確定的地方", systemImage: "questionmark.bubble") { model.findMoreReview() }
                Button("重新轉錄（含說話者辨識）…", systemImage: "waveform") { model.requestRetranscribe() }
                Button("重新辨識說話者…", systemImage: "person.2.wave.2") { model.requestRediarize() }
            }
            // 編輯會議（R107.1）。選單建立一次就不更新，「還原」一直在，沒編輯過時按了說明（R107.8）
            Button("編輯會議…", systemImage: "scissors") { if let id = model.selection { model.requestEditMeeting(id) } }
            Button("還原成編輯前的樣子…", systemImage: "arrow.uturn.backward") { if let id = model.selection { model.requestRestoreEdit(id) } }
            Divider()
            // 工具列的選單建立一次就不會更新（停用狀態、按鈕記住的會議），動作一律在按下時才看目前選取的會議
            FolderMenu()
            DestructiveMenuButton(String(localized: "移到垃圾桶")) {
                if let id = model.selection { model.moveToTrash(id) }
            }
        } label: {
            Label("更多", systemImage: "ellipsis.circle")
        }
        // 工具列的選單只顯示圖示，輔助使用拿不到 Label 的文字，要另外給名字
        .accessibilityLabel(Text("更多"))
        .help("更多動作")
    }
}

/// 會議頁上方：標題、狀態或垃圾桶提示、草稿提示。截圖（DEBUG 的 snapshot）也用這一份
struct MeetingTop: View {
    let detail: MeetingDetail
    var isRecording = false

    var body: some View {
        let trashed = detail.meeting.deletedAt != nil
        VStack(alignment: .leading, spacing: 14) {
            MeetingHeader(detail: detail)
            if trashed { TrashBanner(meetingId: detail.meeting.id!) } else { StatusBanner(detail: detail) }
            // 公司規定的錄音保留（R142.3）：3 天內會被刪時提醒，可以先匯出
            if !trashed, !isRecording, detail.meeting.hasAudio,
               let left = CompanyPolicy.audioDaysLeft(detail.meeting, policy: CompanyPolicy.account?.deviceRetention), left <= 3 {
                RetentionBanner(daysLeft: left)
            }
            if detail.meeting.notesDraft != 0 && detail.notes != nil && !isRecording && !trashed {
                DraftNotesBanner()
            }
            if !detail.speakerSuggestions.isEmpty && !isRecording && !trashed {
                SpeakerSuggestionsBanner(detail: detail)
            }
            if !isRecording && !trashed { LostNoteDraftBanner(meetingId: detail.meeting.id!) }
            if !isRecording && !trashed { TermFixBanner(meetingId: detail.meeting.id!) }
            if !isRecording && !trashed { DetectedLanguageBanner(detail: detail) }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .environment(\.textScale, 1)   // 標題列的字不跟著文字大小（R59.2）；欄寬照內容的倍率（下一行讀的是外面的）
        // 跟下面的內容同一欄（design §147）；錄音中下面是左右兩欄、佔整個視窗，標題照舊靠左
        .pageColumn(padding: 32, maxWidth: isRecording ? .infinity : PageColumn.maxWidth)
        .padding(.top, 22)
        .padding(.bottom, 12)
    }
}

/// 會議紀錄是用即時逐字稿整理的草稿（design §21.3、R19.1）
struct DraftNotesBanner: View {
    var body: some View {
        Label("草稿：用錄音中的即時逐字稿整理的，正式轉錄完成後會自動更新", systemImage: "doc.badge.clock")
            .font(.callout)
            .foregroundStyle(.secondary)
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(Color.secondary.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
    }
}

/// 聲紋自動帶入的說話者名字（design §21.4、R19.3）：名字後面標「自動」。
/// 點一下直接選是別人（最像的幾位認識的人，一次改名、記住聲音、改會議紀錄，R33.4），或說不是他（選單是 `MeetingHeader.nameMenu`）
private struct AutoSpeakerName: View {
    let name: String
    let entries: () -> [MenuEntry]

    var body: some View {
        HStack(spacing: 3) {
            // 自己畫的選單（R105.5、design §79）
            FloatingMenuDropdown(name: name, chevron: false, entries: entries) {
                Text(name)
            }
            .foregroundStyle(.secondary)   // 名字是灰字，顏色只在頭像（R128.3）
            .padding(.horizontal, -6).padding(.vertical, -3)   // 抵掉按鈕的內距：名字跟其他與會者對齊，滑過的底照樣有
            Text("自動")
                .font(.caption2)
                .fixedSize()   // 資訊列擠的時候不能被壓成半個字
                .padding(.horizontal, 4)
                .padding(.vertical, 1)
                .background(Color.secondary.opacity(0.15), in: Capsule())
        }
        .help("拾音認出這個人的聲音，自動帶入名字。不對的話點名字")
    }
}

/// 在紀錄、標題改字之後，建議一起改逐字稿（R163、design §137）：「一起改…」打開帶好字的用詞修正，✕ 收起來。
/// 同猜到說話者那一條的樣子
struct TermFixBanner: View {
    @Environment(AppModel.self) private var model
    let meetingId: Int64

    var body: some View {
        if let fix = model.termFix, fix.meetingId == meetingId {
            HStack(spacing: 10) {
                Label(String(localized: "逐字稿還有 \(fix.offer.segments) 段寫成「\(fix.offer.from)」，要一起改成「\(fix.offer.to)」嗎？"),
                      systemImage: "character.cursor.ibeam")
                    .lineLimit(1)
                    .truncationMode(.middle)
                Spacer(minLength: 8)
                Button("一起改…") { model.openTermFix() }
                    .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                    .help(String(localized: "打開用詞修正，把「\(fix.offer.from)」換成「\(fix.offer.to)」"))
                QuietIconButton(systemImage: "xmark", label: String(localized: "不用"), size: 11) { model.termFix = nil }
            }
            .font(.callout)
            .padding(.horizontal, 14)
            .padding(.vertical, 6)
            .background(Color.celadon.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
        }
    }
}

/// 就地改到一半、那一條已經不在了（重新整理過，design §74）：打的字留著，可以拷貝到別的地方；✕ 收掉。同一起改逐字稿那一條的樣子。
/// 人物頁的待辦也用（R85.9）
struct LostNoteDraftBanner: View {
    @Environment(AppModel.self) private var model
    let meetingId: Int64

    var body: some View {
        if let lost = model.lostNoteDraft, lost.meetingId == meetingId {
            HStack(spacing: 10) {
                Label(String(localized: "會議紀錄已經變了，你正在改的那一條不在了。還沒存的字：「\(lost.text)」"), systemImage: "pencil")
                    .lineLimit(1)
                    .truncationMode(.tail)
                    .help(lost.text)
                Spacer(minLength: 8)
                Button("拷貝") { model.copyLostNoteDraft() }
                    .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                QuietIconButton(systemImage: "xmark", label: String(localized: "不用"), size: 11) { model.dismissLostNoteText() }
            }
            .font(.callout)
            .padding(.horizontal, 14)
            .padding(.vertical, 6)
            .background(Color.celadon.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
        }
    }
}

/// 正式轉錄前整場確認語言換了語言（design §138.3、R166.3）：轉完才顯示；「改回」用原本的語言重新轉錄，✕ 收掉
private struct DetectedLanguageBanner: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail

    var body: some View {
        if let from = detail.meeting.detectedFrom.flatMap(MeetingLanguage.init(rawValue:)), from != detail.meeting.meetingLanguage,
           model.detailStatus?.isActive != true, detail.segments.contains(where: { $0.kind == "final" }) {
            let now = detail.meeting.meetingLanguage
            HStack(spacing: 10) {
                Label(String(localized: "這場聽起來是\(now.uiName)，已經用\(now.uiName)轉錄"), systemImage: "globe")
                    .lineLimit(1)
                    .truncationMode(.tail)
                Spacer(minLength: 8)
                Button("改回\(from.uiName)") { model.revertDetectedLanguage() }
                    .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                    .help(String(localized: "用\(from.uiName)重新轉錄這場會議"))
                QuietIconButton(systemImage: "xmark", label: String(localized: "不用"), size: 11) { model.dismissDetectedLanguage() }
            }
            .font(.callout)
            .padding(.horizontal, 14)
            .padding(.vertical, 6)
            .background(Color.celadon.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
        }
    }
}

/// AI 猜到的說話者名字（design §21.5、R19.2）：按「套用」才改名
private struct SpeakerSuggestionsBanner: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail
    @State private var showing = false

    var body: some View {
        let suggestions = detail.speakerSuggestions.sorted { $0.key < $1.key }
        HStack(spacing: 10) {
            Label("猜到 \(suggestions.count) 位說話者的名字", systemImage: "person.crop.circle.badge.questionmark")
            Spacer()
            Button("查看") { showing = true }
                .popover(isPresented: $showing, arrowEdge: .bottom) {
                    VStack(alignment: .leading, spacing: 12) {
                        Text("猜到的說話者名字").font(.title3).fontWeight(.bold)
                        ForEach(suggestions, id: \.key) { idx, suggestion in
                            VStack(alignment: .leading, spacing: 4) {
                                HStack(spacing: 8) {
                                    Text(detail.speakers[idx] ?? "").foregroundStyle(Color.speaker(idx))
                                    Image(systemName: "arrow.right").foregroundStyle(.secondary)
                                    Text(suggestion.name).fontWeight(.semibold)
                                    Spacer()
                                    Button("忽略") { model.dismissSpeakerSuggestion(idx) }.buttonStyle(.link)
                                    Button("套用") { model.applySpeakerSuggestion(idx) }.buttonStyle(.link)
                                }
                                HStack(alignment: .firstTextBaseline, spacing: 6) {
                                    if !suggestion.time.isEmpty { TimeButton(time: suggestion.time) }
                                    Text(suggestion.reason).font(.caption).foregroundStyle(.secondary)
                                        .fixedSize(horizontal: false, vertical: true)
                                }
                            }
                        }
                        Divider()
                        HStack {
                            Text("套用後，逐字稿和會議紀錄都會換成名字。").font(.caption).foregroundStyle(.secondary)
                            Spacer()
                            Button("全部套用") { model.applyAllSpeakerSuggestions(); showing = false }
                                .buttonStyle(SheetPillButtonStyle(.primary, compact: true))
                        }
                    }
                    .padding(18)
                    .frame(width: 420)
                }
        }
        .font(.callout)
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .background(Color.celadon.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
    }
}
