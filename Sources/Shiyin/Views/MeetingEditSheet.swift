import AppKit
import SwiftUI

/// 編輯畫面打開的那場（sheet(item:) 要 Identifiable）
struct EditingMeeting: Identifiable { let id: Int64 }

/// 編輯會議（R107、design §81.5）：時間軸（議題帶、波形、把手、刪掉的段落、選取、切點）＋逐字稿＋套用
struct MeetingEditSheet: View {
    let meetingId: Int64
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var editor: MeetingEditor
    @State private var confirmation: ConfirmRequest?
    @State private var showMergePicker = false
    @FocusState private var timelineFocused: Bool

    /// sheet 照內容的最小尺寸開：依主視窗的大小給，比主視窗小一點（時間軸越寬越好拖），最寬 1000、最高 760
    private let size: CGSize

    init(meetingId: Int64) {
        self.meetingId = meetingId
        _editor = State(initialValue: MeetingEditor(meetingId: meetingId))
        let parent = (NSApp.windows.first { $0.identifier?.rawValue == "main" } ?? NSApp.mainWindow)?.frame.size ?? CGSize(width: 1200, height: 800)
        size = CGSize(width: min(1000, max(760, parent.width - 80)), height: min(760, max(580, parent.height - 60)))
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            SheetHeader(title: String(localized: "編輯會議"), subtitle: subtitle, onClose: cancel)
            EditTimelinePanel(editor: editor, focused: $timelineFocused)
            transportRow
            actionsRow
            EditTranscriptList(editor: editor)
            footer
        }
        .padding(24)
        .frame(width: size.width, height: size.height)
        .onAppear {
            if model.player.isPlaying { model.player.toggle() }
            timelineFocused = true
        }
        .task { await editor.load(db: model.db) }
        .onDisappear { editor.stopPlaying() }
        .sheet(isPresented: $showMergePicker) {
            MergePickerSheet(meetingId: meetingId) { other in
                // 那場的錄音只在雲端（R152）：先下載、這次不合併，不然套用時才擋，編輯畫面裡做的都白做
                if let id = other.id, let problem = model.cloudAudioProblem([id]) { model.noticeMessage = problem } else { Task { await editor.merge(with: other, db: model.db) } }
            }
        }
        .sheet(item: $confirmation) { ConfirmSheet(request: $0) }
        // 主視窗的提示被這個彈窗蓋住：在這裡也顯示一份
        .overlay(alignment: .bottom) { NoticeToast().padding(.bottom, 20) }
    }

    private var subtitle: String {
        guard let own = editor.ownPart else { return "" }
        var text = String(localized: "\(own.title)・原本 \(TimeFormat.string(own.length))")
        if let other = editor.mergedPart { text += String(localized: "（合併「\(other.title)」\(TimeFormat.string(other.length))）") }
        return text
    }

    // MARK: 播放列

    private var transportRow: some View {
        HStack(spacing: 12) {
            Button { editor.togglePlay() } label: {
                Image(systemName: editor.isPlaying ? "pause.fill" : "play.fill")
                    .font(.system(size: 12, weight: .semibold))
                    .frame(width: 30, height: 30)
                    .background(Circle().fill(Color.primary.opacity(0.1)))
                    .contentShape(Circle())
            }
            .buttonStyle(.plain)
            .help(editor.isPlaying ? String(localized: "暫停（空白鍵）") : String(localized: "試聽（空白鍵）：跳過刪掉、裁掉的部分"))
            .accessibilityLabel(editor.isPlaying ? String(localized: "暫停") : String(localized: "試聽"))
            Text(TimeFormat.string(editor.playhead))
                .font(.system(size: 15).monospacedDigit())
            Text("試聽時跳過刪掉、裁掉的部分")
                .font(.callout).foregroundStyle(.secondary)
                .lineLimit(1)
                .layoutPriority(-1)   // 窄的時候先縮這句，說話者的名字留完整
            Spacer(minLength: 8)
            speakerLegend
            zoomControl
        }
    }

    private var speakerLegend: some View {
        let speakers = editor.lines.reduce(into: [(name: String, idx: Int)]()) { list, line in
            guard let idx = line.speaker, !list.contains(where: { $0.name == line.speakerName }) else { return }
            list.append((line.speakerName, idx))
        }
        return HStack(spacing: 10) {
            ForEach(speakers.prefix(4), id: \.name) { s in
                HStack(spacing: 5) {
                    Circle().fill(Color.speaker(s.idx)).frame(width: 8, height: 8)
                    Text(s.name).font(.callout).lineLimit(1).fixedSize()
                }
            }
            if speakers.count > 4 { Text("+\(speakers.count - 4)").font(.callout).foregroundStyle(.secondary) }
        }
        .accessibilityElement(children: .combine)
    }

    private var zoomControl: some View {
        @Bindable var editor = editor
        return HStack(spacing: 4) {
            Button { editor.zoom = max(1, editor.zoom / 1.5) } label: { Image(systemName: "minus.magnifyingglass") }
                .buttonStyle(.borderless).help("縮小時間軸").accessibilityLabel("縮小時間軸").disabled(editor.zoom <= 1)
            Slider(value: Binding(get: { Foundation.log(editor.zoom) }, set: { editor.zoom = exp($0) }), in: 0...Foundation.log(40.0))
                .controlSize(.small).frame(width: 80)
                .accessibilityLabel("時間軸的縮放")
            Button { editor.zoom = min(40, editor.zoom * 1.5) } label: { Image(systemName: "plus.magnifyingglass") }
                .buttonStyle(.borderless).help("放大時間軸（也可以在時間軸上用觸控板捏合）").accessibilityLabel("放大時間軸").disabled(editor.zoom >= 40)
        }
        .foregroundStyle(.secondary)
    }

    // MARK: 動作

    private var actionsRow: some View {
        HStack(spacing: 8) {
            Button { editor.setStart(editor.playhead) } label: { Label("設成開頭", systemImage: "arrow.right.to.line") }
                .help("把開頭的把手移到播放頭：前面的部分裁掉")
            Button { editor.setEnd(editor.playhead) } label: { Label("設成結尾", systemImage: "arrow.left.to.line") }
                .help("把結尾的把手移到播放頭：後面的部分裁掉")
            Button { editor.deleteSelection() } label: { Label("刪掉選取的範圍", systemImage: "trash") }
                .disabled(editor.selection == nil && editor.selectedLines.isEmpty)
                .help("在波形上拖曳選一段，再按這裡（或 Delete）刪掉")
            Button { editor.toggleCut() } label: {
                Label(editor.cut == nil ? String(localized: "在這裡分成兩場") : String(localized: "拿掉切點"), systemImage: "scissors")
            }
            .disabled(editor.cut == nil && !editor.canCut)
            .help(editor.mergedPart != nil ? String(localized: "合併時不能同時分成兩場") : String(localized: "在播放頭的位置切開，後半變成新的一場"))
            Button {
                if editor.mergedPart != nil { editor.unmerge(db: model.db) } else { showMergePicker = true }
            } label: {
                Label(editor.mergedPart == nil ? String(localized: "合併另一場…") : String(localized: "取消合併"),
                      systemImage: editor.mergedPart == nil ? "rectangle.stack.badge.plus" : "rectangle.stack.badge.minus")
            }
            .disabled(editor.cut != nil)
            .help(editor.cut != nil ? String(localized: "有切點時不能同時合併") : String(localized: "把另一場會議接到這場，照開始的時間排先後"))
            // 先後排錯時對調（R107.11、GitHub #43）
            if editor.mergedPart != nil {
                Button { editor.swapMergeOrder(db: model.db) } label: { Label("對調先後", systemImage: "arrow.left.arrow.right") }
                    .help("把兩場的先後對調：合併照會議開始的時間排，匯入的會議記的是匯入的時間，可能排錯")
            }
        }
        .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
        .labelStyle(EditActionLabelStyle())
    }

    // MARK: 底下

    private var footer: some View {
        HStack(spacing: 12) {
            summary
            Spacer(minLength: 12)
            Button("取消", action: cancel)
                .buttonStyle(SheetPillButtonStyle(.secondary))
                .keyboardShortcut(.cancelAction)
            Button("套用…", action: confirmApply)
                .buttonStyle(SheetPillButtonStyle(.primary))
                .keyboardShortcut(.defaultAction)
                .disabled(!editor.hasChanges || editor.plan.duration < 1)
        }
    }

    private var summary: some View {
        let kept = editor.keptDuration()
        let removed = editor.removedLines
        let main: String, detail: String
        if let other = editor.mergedPart, let own = editor.ownPart {
            main = String(localized: "合併後 \(TimeFormat.string(kept))")
            // 照時間軸上的先後寫（可以對調，R107.11）
            let ownKept = TimeFormat.string(editor.keptDuration(own.offset, own.offset + own.length))
            let otherKept = TimeFormat.string(editor.keptDuration(other.offset, other.offset + other.length))
            detail = other.offset < own.offset ? String(localized: "（「\(other.title)」\(otherKept)＋這場 \(ownKept)）")
                                               : String(localized: "（這場 \(ownKept)＋「\(other.title)」\(otherKept)）")
        } else if let cut = editor.cut {
            main = String(localized: "分成兩場：\(TimeFormat.string(editor.keptDuration(0, cut))) 和 \(TimeFormat.string(editor.keptDuration(cut, nil)))")
            detail = removed > 0 ? String(localized: "（刪掉 \(TimeFormat.string(editor.total - kept))、\(removed) 句）") : ""
        } else {
            main = String(localized: "剩 \(TimeFormat.string(kept))")
            let marks = editor.removedMarks
            detail = editor.hasChanges ? (marks > 0 ? String(localized: "（刪掉 \(TimeFormat.string(editor.total - kept))、\(removed) 句、\(marks) 個標記重點）")
                                                    : String(localized: "（刪掉 \(TimeFormat.string(editor.total - kept))、\(removed) 句）"))
                                       : String(localized: "（拖兩端的把手裁切，或在波形上選一段刪掉）")
        }
        // 前半粗體、後半灰字（Text 用 + 接起來在 macOS 26 不建議用）
        var head = AttributedString(main)
        head.font = .body.weight(.semibold)
        var tail = AttributedString(detail)
        tail.foregroundColor = .secondary
        return Text(head + tail)
            .font(.body)
            .lineLimit(2)
    }

    private func cancel() {
        guard editor.hasChanges else { close(); return }
        confirmation = ConfirmRequest(id: "discardEdit", title: String(localized: "放棄這些改動？"),
                                      message: String(localized: "編輯畫面上的裁切、刪掉的段落、切點和合併都不會套用。"),
                                      confirmTitle: String(localized: "放棄")) { close() }
    }

    private func close() {
        editor.stopPlaying()
        model.editingMeeting = nil
        dismiss()
    }

    private func confirmApply() {
        editor.stopPlaying()
        let plan = editor.plan, cut = editor.planCut
        confirmation = ConfirmRequest(id: "applyEdit", title: String(localized: "套用這些改動？"), message: applyMessage(),
                                      confirmTitle: String(localized: "套用"), destructive: false) {
            model.applyMeetingEdit(meetingId, plan: plan, cut: cut)
            close()
        }
    }

    /// 套用前說清楚會怎樣（§81.5）
    private func applyMessage() -> String {
        var lines: [String] = []
        let kept = editor.keptDuration(), total = editor.total
        if let other = editor.mergedPart {
            lines.append(String(localized: "合併「\(other.title)」，合併後 \(TimeFormat.string(kept))。那場會移到垃圾桶，30 天內可以還原。"))
        } else {
            var parts: [String] = []
            if editor.start > 0.05 { parts.append(String(localized: "裁掉開頭 \(TimeFormat.string(editor.start))")) }
            if editor.end < total - 0.05 { parts.append(String(localized: "結尾 \(TimeFormat.string(total - editor.end))")) }
            let middle = editor.deleted.filter { $0.lowerBound > editor.start && $0.upperBound < editor.end }
            if !middle.isEmpty {
                let seconds = middle.reduce(0) { $0 + $1.upperBound - $1.lowerBound }
                parts.append(String(localized: "刪掉中間 \(middle.count) 段（\(TimeFormat.string(seconds))）"))
            }
            if !parts.isEmpty {
                lines.append(String(localized: "會議從 \(TimeFormat.string(total)) 變成 \(TimeFormat.string(kept))：\(parts.joined(separator: MeetingLanguage.ui(zh: "，", en: ", ")))。"))
            }
        }
        if let cut = editor.cut {
            lines.append(String(localized: "從 \(TimeFormat.string(cut)) 分成兩場：\(TimeFormat.string(editor.keptDuration(0, cut))) 和 \(TimeFormat.string(editor.keptDuration(cut, nil)))，後面那場叫「\(editor.ownPart?.title ?? "")（2）」。"))
        }
        let removed = editor.removedLines, marks = editor.removedMarks
        if removed > 0 || marks > 0 {
            lines.append(marks > 0 ? String(localized: "刪掉 \(removed) 句逐字稿、\(marks) 個標記重點；我的筆記都留著。")
                                   : String(localized: "刪掉 \(removed) 句逐字稿；我的筆記都留著。"))
        }
        if editor.resummarizes {
            lines.append(AppSettings.summarizerReady ? String(localized: "會議紀錄會重新整理，現在這份留在版本紀錄。")
                                                     : String(localized: "會議紀錄要重新整理：設定好整理工具後按「重新整理」。"))
        }
        if editor.retranscribes { lines.append(String(localized: "套用後會開始轉錄。")) }
        lines.append(String(localized: "30 天內可以從「更多」還原成編輯前的樣子。"))
        return lines.map { "・" + $0 }.joined(separator: "\n")  // l10n-skip
    }
}

/// 動作列的按鈕：圖示＋字，圖示小一點
private struct EditActionLabelStyle: LabelStyle {
    func makeBody(configuration: Configuration) -> some View {
        HStack(spacing: 6) {
            configuration.icon.font(.system(size: 12))
            configuration.title
        }
    }
}

// MARK: - 逐字稿

/// 下半部的逐字稿：播放到哪句就反白、捲過去；點一句從那裡播放，⌘、⇧ 點選好幾句；右鍵刪掉、恢復、設成開頭結尾、分成兩場
private struct EditTranscriptList: View {
    let editor: MeetingEditor
    @State private var anchor: Int64?
    @State private var hovered: Int64?

    var body: some View {
        let current = editor.lines.last { $0.start <= editor.playhead }?.id
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline) {
                Text("逐字稿").font(.callout).fontWeight(.semibold).foregroundStyle(.secondary)
                Spacer()
                Text("點一句從那裡播放；按住 ⌘、⇧ 選好幾句，按右鍵刪掉、設成開頭或結尾、從這句分成兩場")
                    .font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.head)
            }
            Divider()
            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 1) {
                        if editor.lines.isEmpty, !editor.parts.isEmpty {
                            Text("這場會議沒有逐字稿，用上面的時間軸裁切。").foregroundStyle(.secondary).padding(8)
                        }
                        ForEach(editor.lines) { line in
                            row(line, isCurrent: line.id == current).id(line.id)
                        }
                    }
                    .padding(.vertical, 2)
                }
                .onChange(of: current) { _, id in
                    if editor.isPlaying, let id { withAnimation(.easeInOut(duration: 0.2)) { proxy.scrollTo(id, anchor: .center) } }
                }
                // 在時間軸上點了：捲到那一句（點逐字稿的句子時不捲，免得清單跳）
                .onChange(of: editor.revealPlayhead) {
                    if let id = editor.lines.last(where: { $0.start <= editor.playhead })?.id {
                        withAnimation(.easeInOut(duration: 0.2)) { proxy.scrollTo(id, anchor: .center) }
                    }
                }
            }
        }
        .frame(maxHeight: .infinity)
    }

    private func row(_ line: MeetingEditor.Line, isCurrent: Bool) -> some View {
        let kept = editor.kept(line.mid)
        let selected = editor.selectedLines.contains(line.id)
        return HStack(alignment: .firstTextBaseline, spacing: 10) {
            Text(TimeFormat.string(line.start))
                .font(.callout.monospacedDigit()).foregroundStyle(Color.celadon)
                .frame(width: 56, alignment: .trailing)
            HStack(spacing: 5) {
                if let idx = line.speaker { Circle().fill(Color.speaker(idx)).frame(width: 8, height: 8) }
                Text(line.speakerName).lineLimit(1)
            }
            .font(.callout)
            .frame(width: 84, alignment: .leading)
            Text(line.text)
                .strikethrough(!kept)
                .foregroundStyle(kept ? .primary : .secondary)
                .lineLimit(2)
                .frame(maxWidth: .infinity, alignment: .leading)
            if hovered == line.id || selected {
                Button(actionTitle(line)) { primaryAction(line) }
                    .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                    .font(.callout)
            }
        }
        .padding(.vertical, 4)
        .padding(.horizontal, 8)
        .background(RoundedRectangle(cornerRadius: 6).fill(selected ? Color.primary.opacity(0.11) : isCurrent ? Color.primary.opacity(0.07) : .clear))   // 選到的是灰底（R160.6）
        .contentShape(Rectangle())
        .onSettledHover { inside in hovered = inside ? line.id : (hovered == line.id ? nil : hovered) }
        .onTapGesture { click(line) }
        .floatingContextMenu { menu(line) }
        .accessibilityElement(children: .combine)
        .accessibilityValue(kept ? "" : String(localized: "刪掉"))
        .accessibilityAction(named: Text(actionTitle(line))) { primaryAction(line) }
    }

    private func actionTitle(_ line: MeetingEditor.Line) -> String {
        if editor.kept(line.mid) { return String(localized: "刪掉") }
        if line.mid < editor.start { return String(localized: "從這句開始") }
        if line.mid > editor.end { return String(localized: "到這句結束") }
        return String(localized: "恢復")
    }

    private func primaryAction(_ line: MeetingEditor.Line) {
        if editor.kept(line.mid) { editor.deleteLines(editor.targetLines(for: line)) }
        else if line.mid < editor.start { editor.setStart(line.start) }
        else if line.mid > editor.end { editor.setEnd(line.end) }
        else { editor.restoreLines(editor.targetLines(for: line)) }
    }

    private func click(_ line: MeetingEditor.Line) {
        // 這一下點擊帶的修飾鍵（NSEvent.modifierFlags 是鍵盤現在的狀態）
        let flags = NSApp.currentEvent?.modifierFlags ?? NSEvent.modifierFlags
        if flags.contains(.command) {
            if editor.selectedLines.contains(line.id) { editor.selectedLines.remove(line.id) } else { editor.selectedLines.insert(line.id) }
            anchor = line.id
        } else if flags.contains(.shift), let anchor, let a = editor.lines.firstIndex(where: { $0.id == anchor }),
                  let b = editor.lines.firstIndex(where: { $0.id == line.id }) {
            editor.selectedLines = Set(editor.lines[min(a, b)...max(a, b)].map(\.id))
        } else {
            editor.selectedLines = []
            anchor = line.id
            editor.seek(line.start)
        }
    }

    /// 一句的右鍵（自己畫的選單，R105.5）
    private func menu(_ line: MeetingEditor.Line) -> [MenuEntry] {
        let editor = editor
        let targets = editor.targetLines(for: line)
        let anyKept = targets.contains { editor.kept($0.mid) }
        let anyRemoved = targets.contains { !editor.kept($0.mid) && $0.mid >= editor.start && $0.mid <= editor.end }
        var items: [MenuEntry] = [
            .action(String(localized: "從這裡播放"), icon: "play") { editor.seek(line.start); if !editor.isPlaying { editor.togglePlay() } },
            .divider,
        ]
        if anyKept {
            items.append(.action(targets.count > 1 ? String(localized: "刪掉這 \(targets.count) 句") : String(localized: "刪掉這句"), icon: "trash") {
                editor.deleteLines(targets)
            })
        }
        if anyRemoved {
            items.append(.action(targets.count > 1 ? String(localized: "恢復這 \(targets.count) 句") : String(localized: "恢復這句"), icon: "arrow.uturn.backward") {
                editor.restoreLines(targets)
            })
        }
        items += [
            .action(String(localized: "從這句開始（設成開頭）"), icon: "arrow.right.to.line") { editor.setStart(targets.map(\.start).min() ?? line.start) },
            .action(String(localized: "到這句結束（設成結尾）"), icon: "arrow.left.to.line") { editor.setEnd(targets.map(\.end).max() ?? line.end) },
            .divider,
            .action(String(localized: "從這句分成兩場"), icon: "scissors",
                    enabled: !(editor.mergedPart != nil || !editor.kept(line.mid) || line.start <= editor.start + 1)) { editor.cut(at: line.start) },
        ]
        return items
    }
}
