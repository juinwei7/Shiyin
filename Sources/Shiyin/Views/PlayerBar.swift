import Combine
import SwiftUI

/// 底部播放列：播放鍵、時間、錄音時間軸（R5.3），有議題時上面加議題帶（R68）
struct PlayerBar: View {
    @Environment(AppModel.self) private var model
    @Environment(\.snapshotMode) private var snapshotMode
    let detail: MeetingDetail

    var body: some View {
        let player = model.player
        let duration = max(player.duration, Double(detail.meeting.durationSeconds ?? 0))
        let topics = detail.notes.map {
            MindMap.topicRanges(notes: $0, duration: duration, untitled: MeetingLanguage.ui(zh: MindMap.topicLabel(.zh), en: MindMap.topicLabel(.en)))
        } ?? []
        HStack(alignment: .timelineCenter, spacing: 14) {
            Button { player.toggle() } label: {
                Image(systemName: player.isPlaying ? "pause.fill" : "play.fill")
                    .font(.title3)
                    .frame(width: 28, height: 28)
            }
            .buttonStyle(.plain)
            .disabled(!player.isLoaded)
            .help(player.isPlaying ? "暫停（空白鍵）" : "播放（空白鍵）")
            .accessibilityLabel(player.isPlaying ? String(localized: "暫停") : String(localized: "播放"))   // R160.14

            // 播放時間每 0.1 秒變一次，不讓 SwiftUI 觀察（GitHub #62）：AppKit 的 view 自己跟著；DEBUG 截圖畫不出 AppKit 的 view，用 Text
            Group {
                if snapshotMode { Text(TimeFormat.string(player.currentTime)).font(.callout.monospacedDigit()) }
                else { PlaybackClock(time: player.time) }
            }
            .frame(width: 52, alignment: .trailing)

            VStack(spacing: 4) {
                if !topics.isEmpty {
                    TopicBand(ranges: topics, duration: duration, time: player.time,
                              card: topicCardInfo, onSeek: { seconds in player.seek(to: seconds, play: true) })
                }
                TimelineBar(segments: detail.segments,
                            reviewTimes: (detail.notes?.reviewItems ?? []).compactMap { TimeFormat.seconds($0.time) },
                            bookmarkTimes: detail.bookmarks.map(\.time),
                            screenTimes: detail.screens.compactMap(\.at),
                            duration: duration,
                            time: player.time,
                            onSeek: { seconds, play in player.seek(to: seconds, play: play) })
                    .frame(height: 30)
                    .alignmentGuide(.timelineCenter) { $0[VerticalAlignment.center] }
            }

            Text(TimeFormat.string(duration))
                .font(.callout.monospacedDigit())
                .foregroundStyle(.secondary)
                .frame(width: 52, alignment: .leading)

            // 自己畫的選單（R105.5、design §79）
            FloatingMenuDropdown(name: String(localized: "播放速度"), help: String(localized: "播放速度"), entries: {
                MenuEntry.choices([Float(0.75), 1, 1.25, 1.5, 2].map { ($0, speedLabel($0)) }, selected: player.rate) { player.setRate($0) }
            }) {
                Text(speedLabel(player.rate)).monospacedDigit()
            }
        }
        .padding(.horizontal, 18)
        .padding(.vertical, 10)
        .background(.bar)
        .overlay(alignment: .top) { Divider() }
        .opacity(player.isLoaded ? 1 : 0.5)
    }

    private func speedLabel(_ value: Float) -> String {
        value == 1 ? "1×" : String(format: "%g×", value)
    }

    /// 議題帶滑過的卡片（design §87）：那個議題的重點、這段時間說話的人（說得多的在前），卡片出現時才算
    private func topicCardInfo(_ range: MindMap.TopicRange) -> TopicCard.Info {
        let points = detail.notes.flatMap { MindMap.shownTopic($0, branch: range.branch) }?.points
            .map { $0.text.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty } ?? []
        var talk: [Int: Double] = [:]
        for segment in detail.segments {
            guard let speaker = segment.speaker else { continue }
            let overlap = min(segment.end, range.end) - max(segment.start, range.start)
            if overlap > 0 { talk[speaker, default: 0] += overlap }
        }
        let speakers = talk.sorted { $0.value != $1.value ? $0.value > $1.value : $0.key < $1.key }
            .map { detail.speakers[$0.key] ?? detail.meeting.meetingLanguage.defaultSpeaker($0.key) }
        return TopicCard.Info(points: points, speakers: speakers)
    }
}

private extension VerticalAlignment {
    /// 播放列的其他元件對齊時間軸的中間（上面有議題帶時也一樣）
    struct TimelineCenter: AlignmentID {
        static func defaultValue(in context: ViewDimensions) -> CGFloat { context[VerticalAlignment.center] }
    }

    static let timelineCenter = VerticalAlignment(TimelineCenter.self)
}

/// 議題帶（design §43.2、R68）：時間軸上面每個議題一段，顏色同心智圖的那一支，點了從那個議題開始播放；
/// 滑過一段出現卡片（design §87、R113.3）
struct TopicBand: View {
    let ranges: [MindMap.TopicRange]
    let duration: Double
    /// 播放的位置：訂閱它、換了議題才改 `current`（不讓 SwiftUI 每 0.1 秒重排，GitHub #62）
    let time: CurrentValueSubject<Double, Never>
    /// 卡片的內容（重點、說話者），卡片出現時才算
    let card: (MindMap.TopicRange) -> TopicCard.Info
    let onSeek: (Double) -> Void
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.snapshotMode) private var snapshotMode
    #if DEBUG
    @Environment(AppModel.self) private var model
    #endif
    /// 正在播的議題
    @State private var current: Int?
    /// 游標在哪一段、卡片開著的是哪一段
    @State private var hovered: Int?
    @State private var shown: Int?
    @State private var hoverTask: Task<Void, Never>?

    var body: some View {
        // DEBUG 截圖（ImageRenderer）收不到訂閱，直接用當下的位置
        let playing = snapshotMode ? topic(at: time.value) : current
        GeometryReader { geo in
            let scale = duration > 0 ? geo.size.width / CGFloat(duration) : 0
            ZStack(alignment: .topLeading) {
                ForEach(Array(ranges.enumerated()), id: \.offset) { index, range in
                    segment(range, index: index, width: max(2, CGFloat(range.end - range.start) * scale - 2), isCurrent: index == playing)
                        .offset(x: CGFloat(range.start) * scale)
                }
            }
            // 卡片在議題帶上面 6 點、左邊對齊那一段，超出右邊時往左挪；不接點擊（不擋議題帶）
            .overlay(alignment: .bottomLeading) {
                if let shown, ranges.indices.contains(shown) {
                    let range = ranges[shown]
                    TopicCard(range: range, info: card(range))
                        .offset(x: min(CGFloat(range.start) * scale, max(0, geo.size.width - TopicCard.width)), y: -24)
                        .allowsHitTesting(false)
                        .transition(.opacity)
                }
            }
            .animation(reduceMotion ? nil : .easeOut(duration: 0.12), value: shown)
        }
        .frame(height: 18)
        .onReceive(time) { follow($0) }
        .onChange(of: ranges.map(\.start)) { follow(time.value) }
        #if DEBUG
        .onChange(of: model.debugTopicHover) { _, index in hovered = index; shown = index }
        #endif
    }

    private func topic(at seconds: Double) -> Int? {
        ranges.firstIndex { seconds >= $0.start && seconds < $0.end }
    }

    private func follow(_ seconds: Double) {
        let index = topic(at: seconds)
        if current != index { current = index }
    }

    /// 滑過 0.3 秒後出現；卡片開著時移到另一段馬上換；移開稍等一下才收（段與段之間有 2 點的空隙）
    private func hover(_ index: Int, inside: Bool) {
        hoverTask?.cancel()
        if inside {
            hovered = index
            if shown != nil { shown = index; return }
            hoverTask = Task { @MainActor in
                try? await Task.sleep(for: .milliseconds(300))
                if !Task.isCancelled, hovered == index { shown = index }
            }
        } else if hovered == index {
            hovered = nil
            hoverTask = Task { @MainActor in
                try? await Task.sleep(for: .milliseconds(120))
                if !Task.isCancelled, hovered == nil { shown = nil }
            }
        }
    }

    private func segment(_ range: MindMap.TopicRange, index: Int, width: CGFloat, isCurrent: Bool) -> some View {
        let color = Color(hex: MindMap.color(range.branch, dark: colorScheme == .dark))
        let label = "\(range.title)　\(TimeFormat.string(range.start))–\(TimeFormat.string(range.end))"  // l10n-skip：名稱和時間，不用翻譯
        return Button { onSeek(range.start) } label: {
            ZStack(alignment: .leading) {
                RoundedRectangle(cornerRadius: 4).fill(color.opacity(isCurrent ? 0.45 : 0.18))
                // 整個標題放得下，或至少放得下一兩個字加「…」才寫字，不然只留色塊（只剩「…」看不出是什麼）
                if MindMap.width(range.title, size: 11) + 10 <= width || width >= 40 {
                    Text(range.title)
                        .font(.system(size: 11, weight: isCurrent ? .semibold : .regular))
                        .lineLimit(1)
                        .truncationMode(.tail)
                        .padding(.horizontal, 5)
                }
            }
            .frame(width: width, height: 18)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hover(index, inside: $0) }
        .accessibilityLabel(label)
    }
}

/// 議題帶滑過的卡片（design §87、R113.3）：議題名稱、時間、說話者、前幾條重點
struct TopicCard: View {
    struct Info {
        var points: [String]
        var speakers: [String]
    }

    static let width: CGFloat = 300
    /// 列出幾條重點（原本 3 條，卡片點不到「還有 N 條」，2026-11-25 #19 改成直接列出來）
    static let maxPoints = 8
    let range: MindMap.TopicRange
    let info: Info

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(verbatim: range.title)
                .font(.system(size: 13, weight: .semibold))
                .lineLimit(3)
                .fixedSize(horizontal: false, vertical: true)
            Text(verbatim: "\(TimeFormat.string(range.start))–\(TimeFormat.string(range.end))・\(TimeFormat.duration(Int((range.end - range.start).rounded())))")
                .font(.caption.monospacedDigit())
                .foregroundStyle(.secondary)
            if !info.speakers.isEmpty {
                Text(String(localized: "說話者：\(MeetingLanguage.uiList(info.speakers))"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if !info.points.isEmpty {
                VStack(alignment: .leading, spacing: 3) {
                    ForEach(Array(info.points.prefix(Self.maxPoints).enumerated()), id: \.offset) { _, point in
                        HStack(alignment: .firstTextBaseline, spacing: 2) {
                            Text(verbatim: "・")
                            Text(verbatim: point).lineLimit(2).fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    // 卡片不接點擊、移開就收起：多的指到紀錄分頁（#19）
                    if info.points.count > Self.maxPoints {
                        Text("還有 \(info.points.count - Self.maxPoints) 條，在「紀錄」分頁的這個議題裡").foregroundStyle(.secondary)
                    }
                }
                .font(.system(size: 12))
                .padding(.top, 2)
            }
            Text("點一下從這裡播放").font(.caption2).foregroundStyle(.tertiary).padding(.top, 2)
        }
        .padding(12)
        .frame(width: Self.width, alignment: .leading)
        .floatingPanelChrome()
    }
}

/// 錄音時間軸（design §9.3）：整場會議畫成一條帶子，每段逐字稿一格；
/// 格子高度依說話密度變化，低信心段落是琥珀色，待確認題目在上方有標記。點擊或拖曳就跳播。
struct TimelineBar: View {
    let segments: [Segment]
    let reviewTimes: [Double]
    var bookmarkTimes: [Double] = []
    /// 會議中的畫面（design §83.4）
    var screenTimes: [Double] = []
    let duration: Double
    /// 播放的位置（GitHub #62）：播放頭、正在播的那一格由 AppKit 的 `TimelinePlayhead` 跟著畫，整條帶子只在資料變了才重畫
    let time: CurrentValueSubject<Double, Never>
    let onSeek: (Double, Bool) -> Void
    @Environment(\.snapshotMode) private var snapshotMode

    /// 一格：時間、高度比例（說話密度）、是不是低信心
    struct Bar {
        let start: Double
        let end: Double
        let ratio: CGFloat
        let lowConfidence: Bool
    }

    /// 上方留給待確認的三角形、下方留給重點的圓點，格子畫在中間
    static let markerSpace: CGFloat = 6

    /// 說話密度（每秒字數）決定格子高度，看起來像波形
    static func bars(_ segments: [Segment]) -> [Bar] {
        let densities = segments.map { Double($0.text.count) / max(0.5, $0.end - $0.start) }
        let maxDensity = max(densities.max() ?? 1, 1)
        return zip(segments, densities).map { segment, density in
            Bar(start: segment.start, end: segment.end, ratio: 0.35 + 0.65 * CGFloat(density / maxDensity), lowConfidence: segment.lowConfidence)
        }
    }

    static func rect(_ bar: Bar, size: CGSize, scale: CGFloat) -> CGRect {
        let barHeight = size.height - markerSpace * 2
        let h = barHeight * bar.ratio
        return CGRect(x: CGFloat(bar.start) * scale, y: markerSpace + (barHeight - h) / 2,
                      width: max(1.5, CGFloat(bar.end - bar.start) * scale - 1), height: h)
    }

    static func playhead(_ seconds: Double, size: CGSize, scale: CGFloat) -> CGRect {
        CGRect(x: min(size.width - 2, CGFloat(seconds) * scale), y: 0, width: 2, height: size.height)
    }

    /// 播到 seconds 時正在播的格子（低信心的照樣是琥珀色，不算）：開始時間不晚於 seconds 的最後一格往前找幾格
    static func playing(_ bars: [Bar], at seconds: Double) -> [Int] {
        var low = 0, high = bars.count
        while low < high {
            let mid = (low + high) / 2
            if bars[mid].start <= seconds { low = mid + 1 } else { high = mid }
        }
        return (max(0, low - 8)..<low).filter { bars[$0].end > seconds && !bars[$0].lowConfidence }
    }

    var body: some View {
        let bars = Self.bars(segments)
        GeometryReader { geo in
            Canvas { context, size in
                draw(context, size, bars: bars)
            }
            .overlay {
                if !snapshotMode {
                    TimelinePlayhead(bars: bars, duration: duration, time: time, onSeek: onSeek)
                        .allowsHitTesting(false)
                }
            }
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in onSeek(seconds(at: value.location.x, width: geo.size.width), false) }
                    .onEnded { value in onSeek(seconds(at: value.location.x, width: geo.size.width), true) }
            )
        }
    }

    private func seconds(at x: CGFloat, width: CGFloat) -> Double {
        guard width > 0, duration > 0 else { return 0 }
        return Double(max(0, min(x, width)) / width) * duration
    }

    private func draw(_ context: GraphicsContext, _ size: CGSize, bars: [Bar]) {
        let width = size.width, height = size.height
        let track = CGRect(x: 0, y: height / 2 - 0.5, width: width, height: 1)
        context.fill(Path(track), with: .color(.secondary.opacity(0.25)))
        guard duration > 0 else { return }
        let scale = width / CGFloat(duration)
        // DEBUG 截圖畫不出 AppKit 的 view：正在播的那一格、播放頭畫在這裡
        let playing = snapshotMode ? Set(Self.playing(bars, at: time.value)) : []
        for (i, bar) in bars.enumerated() {
            let color: Color = bar.lowConfidence ? .signal : (playing.contains(i) ? .celadon : .secondary.opacity(0.45))
            context.fill(Path(roundedRect: Self.rect(bar, size: size, scale: scale), cornerRadius: 1), with: .color(color))
        }

        // 待確認題目的位置：上方的小三角形
        for t in reviewTimes {
            let x = CGFloat(t) * scale
            var marker = Path()
            marker.move(to: CGPoint(x: x - 3.5, y: 0))
            marker.addLine(to: CGPoint(x: x + 3.5, y: 0))
            marker.addLine(to: CGPoint(x: x, y: 5))
            marker.closeSubpath()
            context.fill(marker, with: .color(.signal))
        }

        // 重點標記：下方的小圓點（R8.4）
        for t in bookmarkTimes {
            let x = CGFloat(t) * scale
            context.fill(Path(ellipseIn: CGRect(x: x - 2.5, y: height - 5, width: 5, height: 5)), with: .color(.celadon))
        }

        // 會議中的畫面：下方的小方框（像一張相片），跟重點的圓點分得開
        for t in screenTimes {
            let x = CGFloat(t) * scale
            let frame = CGRect(x: x - 3, y: height - 5.5, width: 6, height: 5)
            context.stroke(Path(roundedRect: frame, cornerRadius: 1), with: .color(.primary.opacity(0.55)), lineWidth: 1)
        }

        if snapshotMode {
            context.fill(Path(roundedRect: Self.playhead(time.value, size: size, scale: scale), cornerRadius: 1), with: .color(.celadon))
        }
    }
}

/// 時間軸上正在播的那一格（青瓷綠）和播放頭（GitHub #62）：AppKit 的 view 自己訂閱播放時間，播放頭移到別的位置、換了格子才重畫，
/// SwiftUI 不用每 0.1 秒重排整個視窗（同錄音的音量條，D40）。輔助使用的「錄音時間軸」也在這裡，值是當下的時間
struct TimelinePlayhead: NSViewRepresentable {
    let bars: [TimelineBar.Bar]
    let duration: Double
    let time: CurrentValueSubject<Double, Never>
    let onSeek: (Double, Bool) -> Void

    func makeNSView(context: Context) -> TimelinePlayheadView { TimelinePlayheadView(time: time) }

    func updateNSView(_ view: TimelinePlayheadView, context: Context) {
        view.update(bars: bars, duration: duration, time: time, onSeek: onSeek)
    }
}

final class TimelinePlayheadView: NSView {
    private var bars: [TimelineBar.Bar] = []
    private var duration: Double = 0
    private var onSeek: ((Double, Bool) -> Void)?
    private var source: CurrentValueSubject<Double, Never>?
    private var subscription: AnyCancellable?
    private var seconds: Double = 0
    /// 上次畫的：播放頭的位置（半點為單位）、正在播的格子
    private var drawn: (x: Int, playing: [Int])?

    init(time: CurrentValueSubject<Double, Never>) {
        super.init(frame: .zero)
        subscribe(time)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError() }

    override var isFlipped: Bool { true }

    func update(bars: [TimelineBar.Bar], duration: Double, time: CurrentValueSubject<Double, Never>, onSeek: @escaping (Double, Bool) -> Void) {
        self.bars = bars
        self.duration = duration
        self.onSeek = onSeek
        subscribe(time)
        drawn = nil
        needsDisplay = true
    }

    private func subscribe(_ time: CurrentValueSubject<Double, Never>) {
        guard time !== source else { return }
        source = time
        subscription = time.sink { [weak self] in self?.follow($0) }
    }

    private var scale: CGFloat { duration > 0 ? bounds.width / CGFloat(duration) : 0 }

    private func follow(_ value: Double) {
        seconds = value
        guard duration > 0 else { return }
        let state = (x: Int((TimelineBar.playhead(value, size: bounds.size, scale: scale).minX * 2).rounded()),
                     playing: TimelineBar.playing(bars, at: value))
        if let drawn, drawn.x == state.x, drawn.playing == state.playing { return }
        needsDisplay = true
    }

    override func setFrameSize(_ newSize: NSSize) {
        super.setFrameSize(newSize)
        drawn = nil
        needsDisplay = true
    }

    override func viewDidChangeEffectiveAppearance() {
        super.viewDidChangeEffectiveAppearance()
        needsDisplay = true
    }

    override func draw(_ dirtyRect: NSRect) {
        guard duration > 0 else { return }
        let scale = scale
        let playing = TimelineBar.playing(bars, at: seconds)
        let color = NSColor(Color.celadon)
        color.setFill()
        for i in playing {
            NSBezierPath(roundedRect: TimelineBar.rect(bars[i], size: bounds.size, scale: scale), xRadius: 1, yRadius: 1).fill()
        }
        let playhead = TimelineBar.playhead(seconds, size: bounds.size, scale: scale)
        NSBezierPath(roundedRect: playhead, xRadius: 1, yRadius: 1).fill()
        drawn = (x: Int((playhead.minX * 2).rounded()), playing: playing)
    }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    // 輔助使用：可調整的「錄音時間軸」，一次前後 10 秒（同原本 SwiftUI 的寫法）
    override func isAccessibilityElement() -> Bool { true }
    override func accessibilityRole() -> NSAccessibility.Role? { .slider }
    override func accessibilityLabel() -> String? { String(localized: "錄音時間軸") }
    override func accessibilityValue() -> Any? { "\(TimeFormat.string(seconds))／\(TimeFormat.string(duration))" }   // l10n-skip：時間，不用翻譯

    override func accessibilityPerformIncrement() -> Bool {
        onSeek?(seconds + 10, false)
        return true
    }

    override func accessibilityPerformDecrement() -> Bool {
        onSeek?(max(0, seconds - 10), false)
        return true
    }
}

/// 播放列的時間（GitHub #62）：AppKit 的 view 自己訂閱播放時間、字變了才重畫，SwiftUI 不用每 0.1 秒重排整個視窗。
/// 大小固定（字靠右），字變長變短都不會要求重新排版
struct PlaybackClock: NSViewRepresentable {
    let time: CurrentValueSubject<Double, Never>

    func makeNSView(context: Context) -> PlaybackClockView { PlaybackClockView(time: time) }

    func updateNSView(_ view: PlaybackClockView, context: Context) { view.subscribe(time) }

    func sizeThatFits(_ proposal: ProposedViewSize, nsView: PlaybackClockView, context: Context) -> CGSize? {
        nsView.intrinsicContentSize
    }
}

final class PlaybackClockView: NSView {
    /// 同 SwiftUI 的 `.callout.monospacedDigit()`
    private let font = NSFont.monospacedDigitSystemFont(ofSize: NSFont.preferredFont(forTextStyle: .callout).pointSize, weight: .regular)
    private var text = ""
    private var source: CurrentValueSubject<Double, Never>?
    private var subscription: AnyCancellable?

    init(time: CurrentValueSubject<Double, Never>) {
        super.init(frame: .zero)
        setFrameSize(intrinsicContentSize)
        subscribe(time)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError() }

    override var intrinsicContentSize: NSSize { NSSize(width: 52, height: ceil(font.ascender - font.descender + font.leading)) }

    func subscribe(_ time: CurrentValueSubject<Double, Never>) {
        guard time !== source else { return }
        source = time
        subscription = time.sink { [weak self] in self?.show($0) }
    }

    private func show(_ seconds: Double) {
        let new = TimeFormat.string(seconds)
        guard new != text else { return }
        text = new
        needsDisplay = true
    }

    override func viewDidChangeEffectiveAppearance() {
        super.viewDidChangeEffectiveAppearance()
        needsDisplay = true
    }

    override func draw(_ dirtyRect: NSRect) {
        let attributes: [NSAttributedString.Key: Any] = [.font: font, .foregroundColor: NSColor.labelColor]
        let size = (text as NSString).size(withAttributes: attributes)
        (text as NSString).draw(at: NSPoint(x: bounds.width - size.width, y: (bounds.height - size.height) / 2), withAttributes: attributes)
    }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    override func isAccessibilityElement() -> Bool { true }
    override func accessibilityRole() -> NSAccessibility.Role? { .staticText }
    override func accessibilityValue() -> Any? { text }
}
