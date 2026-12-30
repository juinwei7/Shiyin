import AppKit
import SwiftUI

// 編輯會議的時間軸：波形、刻度、把手、標籤（從 MeetingEditSheet.swift 分出來，2026-12-01）

/// 上面一列標籤（開頭、結尾、切點、合併進來的那場）、中間的時間軸、下面的刻度；放大時左右捲動
struct EditTimelinePanel: View {
    let editor: MeetingEditor
    var focused: FocusState<Bool>.Binding
    @State private var dragStart: Double?
    @State private var zoomBase: Double?
    @Environment(\.colorScheme) private var colorScheme

    static let trackHeight: CGFloat = 132

    var body: some View {
        GeometryReader { geo in
            let width = max(1, geo.size.width - 24) * editor.zoom
            ScrollViewReader { proxy in
                ScrollView(.horizontal, showsIndicators: editor.zoom > 1.01) {
                    VStack(alignment: .leading, spacing: 4) {
                        EditLabelsRow(editor: editor, width: width)
                        track(width: width)
                        EditRuler(total: editor.total, width: width)
                    }
                    .frame(width: width)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 8)
                }
                .onChange(of: editor.zoom) { proxy.scrollTo("playhead", anchor: .center) }
                .onChange(of: Int(editor.playhead / max(1, editor.total / editor.zoom / 2))) {
                    if editor.isPlaying && editor.zoom > 1.01 { proxy.scrollTo("playhead", anchor: .center) }
                }
            }
        }
        .frame(height: (editor.mergedPart == nil ? 18 : 38) + 4 + Self.trackHeight + 4 + 16 + 16)
        .background(RoundedRectangle(cornerRadius: 10).fill(Color.primary.opacity(colorScheme == .dark ? 0.12 : 0.05)))
        .focusable()
        .focused(focused)
        .focusEffectDisabled()
        .onKeyPress(.space) { editor.togglePlay(); return .handled }
        .onKeyPress(.leftArrow, phases: [.down, .repeat]) { press in
            editor.seek(editor.playhead - (press.modifiers.contains(.shift) ? 10 : 1)); return .handled
        }
        .onKeyPress(.rightArrow, phases: [.down, .repeat]) { press in
            editor.seek(editor.playhead + (press.modifiers.contains(.shift) ? 10 : 1)); return .handled
        }
        // Delete 鍵走 onDeleteCommand（同側欄）：onKeyPress(.delete) 對的是 U+0008，Mac 的 Delete 鍵送的是 U+007F，接不到
        .onDeleteCommand { editor.deleteSelection() }
        .gesture(MagnifyGesture()
            .onChanged { value in
                if zoomBase == nil { zoomBase = editor.zoom }
                editor.zoom = min(40, max(1, (zoomBase ?? 1) * value.magnification))
            }
            .onEnded { _ in zoomBase = nil })
        .accessibilityElement(children: .contain)
        .accessibilityLabel("編輯的時間軸")
    }

    private func time(_ x: CGFloat, _ width: CGFloat) -> Double {
        Double(min(max(0, x), width) / width) * editor.total
    }

    private func x(_ t: Double, _ width: CGFloat) -> CGFloat {
        editor.total > 0 ? CGFloat(t / editor.total) * width : 0
    }

    private func track(width: CGFloat) -> some View {
        ZStack(alignment: .topLeading) {
            EditWaveform(editor: editor, width: width, dark: colorScheme == .dark)
                .frame(width: width, height: Self.trackHeight)
                .contentShape(Rectangle())
                .gesture(DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        focused.wrappedValue = true
                        if abs(value.translation.width) > 4 {
                            let a = time(value.startLocation.x, width), b = time(value.location.x, width)
                            editor.selection = min(a, b)...max(a, b)
                        }
                    }
                    .onEnded { value in
                        if abs(value.translation.width) <= 4 {
                            editor.selection = nil
                            editor.seek(time(value.location.x, width))
                            editor.revealPlayhead += 1
                        }
                    })
                .accessibilityElement()
                .accessibilityLabel("播放位置")
                .accessibilityValue("\(TimeFormat.string(editor.playhead))／\(TimeFormat.string(editor.total))")
                .accessibilityAdjustableAction { direction in
                    editor.seek(editor.playhead + (direction == .increment ? 10 : -10))
                }
            ForEach(editor.deleted, id: \.lowerBound) { range in
                restoreChip(range, width: width)
            }
            if let cut = editor.cut {
                Button { editor.toggleCut() } label: {
                    Image(systemName: "scissors")
                        .font(.system(size: 11, weight: .bold))
                        .foregroundStyle(Color(nsColor: .windowBackgroundColor))
                        .frame(width: 22, height: 22)
                        .background(Circle().fill(Color.signal))
                }
                .buttonStyle(.plain)
                .help("切點 \(TimeFormat.string(cut))：按一下拿掉")
                .accessibilityLabel("切點 \(TimeFormat.string(cut))，按一下拿掉")
                .offset(x: x(cut, width) - 11, y: -6)
            }
            EditHandle(editor: editor, isStart: true, width: width)
                .offset(x: x(editor.start, width) - 4.5, y: -4)
            EditHandle(editor: editor, isStart: false, width: width)
                .offset(x: x(editor.end, width) - 4.5, y: -4)
            playhead(width: width)
        }
        .frame(width: width, height: Self.trackHeight, alignment: .topLeading)
        .coordinateSpace(.named("editTrack"))
    }

    private func restoreChip(_ range: ClosedRange<Double>, width: CGFloat) -> some View {
        let x0 = x(range.lowerBound, width), x1 = x(range.upperBound, width)
        let label = String(localized: "刪掉 \(TimeFormat.string(range.upperBound - range.lowerBound))・恢復")
        return Button { editor.restore(range) } label: {
            Group {
                if x1 - x0 >= 130 { Text(label) }
                else if x1 - x0 >= 56 {
                    HStack(spacing: 4) { Image(systemName: "arrow.uturn.backward"); Text("恢復") }
                } else { Image(systemName: "arrow.uturn.backward") }
            }
            .font(.system(size: 11))
            .padding(.horizontal, 7)
            .padding(.vertical, 2)
            .background(Capsule().fill(Color(nsColor: .windowBackgroundColor).opacity(0.92)))
            .overlay(Capsule().strokeBorder(Color.primary.opacity(0.25)))
            .fixedSize()
        }
        .buttonStyle(.plain)
        .help(String(localized: "刪掉的段落 \(TimeFormat.string(range.lowerBound))–\(TimeFormat.string(range.upperBound))，按一下恢復"))
        .accessibilityLabel(String(localized: "刪掉的段落 \(TimeFormat.string(range.lowerBound)) 到 \(TimeFormat.string(range.upperBound))，按一下恢復"))
        .frame(width: 0)
        .offset(x: (x0 + x1) / 2, y: 36)
    }

    private func playhead(width: CGFloat) -> some View {
        ZStack(alignment: .top) {
            Rectangle().fill(Color.primary).frame(width: 2, height: Self.trackHeight - 8)
            Circle().fill(Color.primary).frame(width: 10, height: 10).offset(y: -4)
        }
        .frame(width: 10)
        .offset(x: x(editor.playhead, width) - 5, y: -2)
        .allowsHitTesting(false)
        .id("playhead")
        .accessibilityHidden(true)
    }
}

/// 開頭、結尾的把手：拖曳、焦點在把手上時 ← → 微調（⇧ 一秒），VoiceOver 唸時間（R107.9）
private struct EditHandle: View {
    let editor: MeetingEditor
    let isStart: Bool
    let width: CGFloat
    @FocusState private var focused: Bool
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        let value = isStart ? editor.start : editor.end
        RoundedRectangle(cornerRadius: 4)
            .fill(Color.celadon)
            .overlay(RoundedRectangle(cornerRadius: 1).fill(Color.black.opacity(0.35)).frame(width: 2, height: 22))
            .overlay(RoundedRectangle(cornerRadius: 4).strokeBorder(focused ? Color.primary.opacity(0.75) : Color.black.opacity(0.3), lineWidth: focused ? 1.5 : 1))   // 焦點框不用強調色（R160.6）
            .frame(width: 9, height: EditTimelinePanel.trackHeight - 4)
            .contentShape(Rectangle().inset(by: -4))
            .onHover { inside in if inside { NSCursor.resizeLeftRight.push() } else { NSCursor.pop() } }
            .gesture(DragGesture(minimumDistance: 1, coordinateSpace: .named("editTrack"))
                .onChanged { drag in
                    let t = Double(min(max(0, drag.location.x), width) / width) * editor.total
                    if isStart { editor.setStart(t) } else { editor.setEnd(t) }
                })
            .focusable()
            .focused($focused)
            .focusEffectDisabled()
            .onKeyPress(.leftArrow, phases: [.down, .repeat]) { press in nudge(press.modifiers.contains(.shift) ? -1 : -0.1); return .handled }
            .onKeyPress(.rightArrow, phases: [.down, .repeat]) { press in nudge(press.modifiers.contains(.shift) ? 1 : 0.1); return .handled }
            .help(isStart ? String(localized: "開頭 \(TimeFormat.string(value))：拖到會議真正開始的地方") : String(localized: "結尾 \(TimeFormat.string(value))：拖到會議真正結束的地方"))
            .accessibilityElement()
            .accessibilityLabel(isStart ? String(localized: "開頭") : String(localized: "結尾"))
            .accessibilityValue(String(localized: "\(TimeFormat.string(value))，剩下 \(TimeFormat.string(editor.keptDuration()))"))
            .accessibilityAdjustableAction { direction in nudge(direction == .increment ? 1 : -1) }
    }

    private func nudge(_ seconds: Double) {
        if isStart { editor.setStart(editor.start + seconds) } else { editor.setEnd(editor.end + seconds) }
    }
}

/// 時間軸上面的標籤：開頭、結尾（青瓷綠）、切點（琥珀色）、合併進來的那場的名字
private struct EditLabelsRow: View {
    let editor: MeetingEditor
    let width: CGFloat

    var body: some View {
        ZStack(alignment: .topLeading) {
            if editor.start > 0.05 {
                label(String(localized: "開頭 \(TimeFormat.string(editor.start))"), at: editor.start).foregroundStyle(Color.celadon)
            }
            if editor.end < editor.total - 0.05 {
                label(String(localized: "結尾 \(TimeFormat.string(editor.end))"), at: editor.end).foregroundStyle(Color.celadon)
            }
            if let cut = editor.cut {
                label(String(localized: "切點 \(TimeFormat.string(cut))"), at: cut).foregroundStyle(Color.signal)
            }
        }
        .frame(width: width, height: 18, alignment: .topLeading)
        .padding(.top, editor.mergedPart == nil ? 0 : 20)
        .overlay(alignment: .topLeading) {
            // 合併時多一行：每一場從哪裡開始、叫什麼
            if editor.mergedPart != nil {
                ZStack(alignment: .topLeading) {
                    ForEach(editor.parts) { part in
                        // 太窄的那一段不寫名字（短的錄音接長的）：寫了會疊到旁邊那一場的名字上；放大到放得下就會出現
                        let room = CGFloat(part.length / max(1, editor.total)) * width - 8
                        if room >= 40 {
                            Text(part.title)
                                .font(.system(size: 11))
                                .lineLimit(1)
                                .truncationMode(.tail)
                                .padding(.horizontal, 6)
                                .frame(maxWidth: room, alignment: .leading)
                                .background(RoundedRectangle(cornerRadius: 4).fill(Color.primary.opacity(0.12)))
                                .fixedSize(horizontal: false, vertical: true)
                                .offset(x: CGFloat(part.offset / max(1, editor.total)) * width + 2)
                        }
                    }
                }
                .frame(width: width, height: 18, alignment: .topLeading)
            }
        }
    }

    private func label(_ text: String, at t: Double) -> some View {
        let x = CGFloat(t / max(1, editor.total)) * width
        return Text(text)
            .font(.system(size: 11).monospacedDigit())
            .fixedSize()
            .frame(width: 0, alignment: x < 50 ? .leading : x > width - 50 ? .trailing : .center)
            .offset(x: x)
    }
}

/// 下面的刻度：間隔跟著寬度挑（至少 70 點一格）
private struct EditRuler: View {
    let total: Double
    let width: CGFloat

    var body: some View {
        let steps: [Double] = [5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600]
        let step = steps.first { total > 0 && CGFloat($0 / total) * width >= 70 } ?? 3600
        // 離結尾太近、字會跟右邊的總長疊在一起的不畫（視窗窄時 0.4 格可能不到一個字寬）。
        // 刻度的字置中（一半在右邊），總長的字靠右
        let ticks = stride(from: 0, through: max(0, total - step * 0.4), by: step).filter { t in
            width - CGFloat(t / max(1, total)) * width >= Self.labelWidth(t) / 2 + Self.labelWidth(total) + 4
        }
        ZStack(alignment: .topLeading) {
            ForEach(ticks, id: \.self) { t in
                let x = CGFloat(t / max(1, total)) * width
                Text(TimeFormat.string(t))
                    .fixedSize()
                    .frame(width: 0, alignment: x < 30 ? .leading : .center)
                    .offset(x: x)
            }
            Text(TimeFormat.string(total))
                .frame(width: width, alignment: .trailing)
        }
        .font(.system(size: 11).monospacedDigit())
        .foregroundStyle(.secondary)
        .frame(width: width, height: 16, alignment: .topLeading)
    }

    /// 11 點等寬數字的時間大約多寬：數字約 6.3 點、冒號約 3.3 點
    private static func labelWidth(_ t: Double) -> CGFloat {
        TimeFormat.string(t).reduce(0) { $0 + ($1 == ":" ? 3.3 : 6.3) }
    }
}

/// 議題帶、波形（依說話者著色）、標記重點、裁掉和刪掉的部分、選取、切點、合併的分隔線（不含播放頭：播放時才不會整張重畫）
private struct EditWaveform: View {
    let editor: MeetingEditor
    let width: CGFloat
    let dark: Bool

    var body: some View {
        let bars = Self.bars(editor, width: width)
        let topics = editor.topics, marks = editor.marks, total = max(1, editor.total)
        let start = editor.start, end = editor.end, deleted = editor.deleted, selection = editor.selection, cut = editor.cut
        let boundary: Double? = editor.mergedPart.flatMap { other in editor.ownPart.map { max($0.offset, other.offset) } }
        let keptAt = { (t: Double) in t >= start && t <= end && !deleted.contains { t >= $0.lowerBound && t < $0.upperBound } }
        Canvas { context, size in
            let scale = size.width / CGFloat(total)
            let veil = dark ? Color.black.opacity(0.55) : Color.white.opacity(0.6)
            // 議題帶
            for topic in topics {
                let rect = CGRect(x: CGFloat(topic.start) * scale, y: 0, width: max(2, CGFloat(topic.end - topic.start) * scale - 2), height: 18)
                let color = Color(hex: MindMap.color(topic.branch, dark: dark))
                let alpha = keptAt((topic.start + topic.end) / 2) ? 1.0 : 0.45
                context.fill(Path(roundedRect: rect, cornerRadius: 4), with: .color(color.opacity(0.3 * alpha)))
                if rect.width >= 40 {
                    var text = context.resolve(Text(topic.title).font(.system(size: 11)))
                    text.shading = .color(.primary.opacity(alpha))
                    context.drawLayer { layer in
                        layer.clip(to: Path(rect.insetBy(dx: 5, dy: 0)))
                        layer.draw(text, at: CGPoint(x: rect.minX + 5, y: rect.midY), anchor: .leading)
                    }
                }
            }
            // 波形
            let waveTop: CGFloat = 26, waveHeight: CGFloat = 92
            for bar in bars {
                let h = max(2, CGFloat(bar.level.squareRoot()) * waveHeight)
                let rect = CGRect(x: bar.x, y: waveTop + (waveHeight - h) / 2, width: 2, height: h)
                let color = bar.speaker.map { Color.speaker($0) } ?? Color.secondary
                context.fill(Path(roundedRect: rect, cornerRadius: 1), with: .color(color.opacity(bar.kept ? 0.9 : 0.25)))
            }
            // 標記重點
            for t in marks {
                let x = CGFloat(t) * scale
                var diamond = Path()
                diamond.move(to: CGPoint(x: x, y: 120))
                diamond.addLine(to: CGPoint(x: x + 4, y: 124))
                diamond.addLine(to: CGPoint(x: x, y: 128))
                diamond.addLine(to: CGPoint(x: x - 4, y: 124))
                diamond.closeSubpath()
                context.fill(diamond, with: .color(Color.signal.opacity(keptAt(t) ? 1 : 0.35)))
            }
            // 裁掉的兩端
            let fullHeight: CGFloat = 120
            context.fill(Path(CGRect(x: 0, y: 0, width: CGFloat(start) * scale, height: fullHeight)), with: .color(veil))
            context.fill(Path(CGRect(x: CGFloat(end) * scale, y: 0, width: size.width - CGFloat(end) * scale, height: fullHeight)), with: .color(veil))
            // 刪掉的段落：斜線、虛線邊
            for range in deleted {
                let rect = CGRect(x: CGFloat(range.lowerBound) * scale, y: 0, width: CGFloat(range.upperBound - range.lowerBound) * scale, height: fullHeight)
                context.fill(Path(rect), with: .color(veil))
                context.drawLayer { layer in
                    layer.clip(to: Path(rect))
                    var stripes = Path()
                    var sx = rect.minX - fullHeight
                    while sx < rect.maxX {
                        stripes.move(to: CGPoint(x: sx, y: fullHeight))
                        stripes.addLine(to: CGPoint(x: sx + fullHeight, y: 0))
                        sx += 8
                    }
                    layer.stroke(stripes, with: .color(.primary.opacity(0.16)), lineWidth: 3)
                }
                var edges = Path()
                edges.move(to: CGPoint(x: rect.minX, y: 0)); edges.addLine(to: CGPoint(x: rect.minX, y: fullHeight))
                edges.move(to: CGPoint(x: rect.maxX, y: 0)); edges.addLine(to: CGPoint(x: rect.maxX, y: fullHeight))
                context.stroke(edges, with: .color(.primary.opacity(0.45)), style: StrokeStyle(lineWidth: 1, dash: [3, 3]))
            }
            // 選取
            if let selection {
                let rect = CGRect(x: CGFloat(selection.lowerBound) * scale, y: 0,
                                  width: max(1, CGFloat(selection.upperBound - selection.lowerBound) * scale), height: fullHeight)
                // 選取用系統藍：把手、時間點是青瓷綠，同色分不出來
                let blue = Color(nsColor: .systemBlue)
                context.fill(Path(roundedRect: rect, cornerRadius: 3), with: .color(blue.opacity(0.22)))
                context.stroke(Path(roundedRect: rect, cornerRadius: 3), with: .color(blue.opacity(0.9)), lineWidth: 1)
                let label = context.resolve(Text("選取 \(TimeFormat.string(selection.upperBound - selection.lowerBound))")
                    .font(.system(size: 11).monospacedDigit()).foregroundStyle(.white))
                let labelSize = label.measure(in: size)
                let chip = CGRect(x: rect.midX - labelSize.width / 2 - 7, y: 36, width: labelSize.width + 14, height: labelSize.height + 4)
                context.fill(Path(roundedRect: chip, cornerRadius: 6), with: .color(blue))
                context.draw(label, at: CGPoint(x: chip.midX, y: chip.midY))
            }
            // 合併的分隔線
            if let boundary {
                let x = CGFloat(boundary) * scale
                context.fill(Path(CGRect(x: x - 1, y: -4, width: 2, height: fullHeight + 8)), with: .color(.primary.opacity(0.75)))
            }
            // 切點
            if let cut {
                var line = Path()
                line.move(to: CGPoint(x: CGFloat(cut) * scale, y: 0))
                line.addLine(to: CGPoint(x: CGFloat(cut) * scale, y: fullHeight + 8))
                context.stroke(line, with: .color(Color.signal), style: StrokeStyle(lineWidth: 2, dash: [5, 3]))
            }
        }
        .overlay(alignment: .center) {
            if editor.isLoadingPeaks {
                HStack(spacing: 6) {
                    ProgressView().controlSize(.small)
                    Text("正在讀取錄音…").font(.callout).foregroundStyle(.secondary)
                }
                .padding(.horizontal, 10).padding(.vertical, 4)
                .background(Capsule().fill(.regularMaterial))
            }
        }
    }

    struct Bar { var x: CGFloat; var level: Float; var speaker: Int?; var kept: Bool }

    /// 每 3 點一條（2 點寬）：那段時間的峰值、說話者（那時候在說話的那句）、留不留
    static func bars(_ editor: MeetingEditor, width: CGFloat) -> [Bar] {
        let total = editor.total
        guard total > 0, width > 3 else { return [] }
        let count = Int(width / 3)
        let lines = editor.lines
        var cursor = 0
        var bars: [Bar] = []
        bars.reserveCapacity(count)
        for i in 0..<count {
            let t0 = Double(i) * 3 / Double(width) * total, t1 = Double(i + 1) * 3 / Double(width) * total
            let mid = (t0 + t1) / 2
            while cursor < lines.count - 1 && lines[cursor + 1].start <= mid { cursor += 1 }
            let line = lines.isEmpty ? nil : lines[cursor]
            let speaking = line.map { $0.start <= mid && $0.end >= t0 } ?? false
            bars.append(Bar(x: CGFloat(i) * 3, level: editor.level(from: t0, to: t1), speaker: speaking ? line?.speaker : nil, kept: editor.kept(mid)))
        }
        return bars
    }
}
