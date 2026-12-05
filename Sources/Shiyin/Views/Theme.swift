import AppKit
import SwiftUI

extension EnvironmentValues {
    /// DEBUG 截圖（ImageRenderer）時為 true：不包 ScrollView，內容才畫得出來（design §13）
    @Entry var snapshotMode = false
    /// 正在看的會議的語言：決定會議內容的字形和標題字型（design §18.6）
    @Entry var meetingLanguage: MeetingLanguage = .zh
    /// 會議內容的文字大小倍率（design §38.5、R59）：`contentFont`、`contentTitleFont` 和內容的欄寬乘上它
    @Entry var textScale: CGFloat = 1
}

/// DEBUG 截圖（ImageRenderer）畫不出 AppKit 的 view（畫成黃底的禁止符號）：拖曳把手、右鍵、選單的位置這些看不見的 view 截圖時不放
struct NotInSnapshot<Content: View>: View {
    @Environment(\.snapshotMode) private var snapshotMode
    @ViewBuilder var content: Content

    var body: some View {
        if !snapshotMode { content }
    }
}

/// 會議內容的文字大小（design §38.5、R59、D131）：設定存 −1～5，0 是 100%
enum TextSize {
    static let levels = -1...5
    static let scales: [CGFloat] = [0.85, 1, 1.15, 1.3, 1.5, 1.75, 2]

    static var level: Int { min(max(UserDefaults.standard.integer(forKey: AppSettings.textSizeKey), levels.lowerBound), levels.upperBound) }

    static func scale(_ level: Int) -> CGFloat {
        scales[min(max(level, levels.lowerBound), levels.upperBound) - levels.lowerBound]
    }

    static func label(_ level: Int) -> String {
        level == 0 ? String(localized: "100%（標準）") : "\(Int((scale(level) * 100).rounded()))%"
    }

    /// 放大（+1）、縮小（−1）、實際大小（nil）；到頭就不動
    static func change(_ step: Int?) {
        let next = step.map { min(max(level + $0, levels.lowerBound), levels.upperBound) } ?? 0
        UserDefaults.standard.set(next, forKey: AppSettings.textSizeKey)
    }
}

/// 視覺 token（design §9.3）
extension Color {
    /// 紀錄的卡片（design §101.1）：底和框
    static let cardFill = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua ? NSColor.white.withAlphaComponent(0.05) : NSColor.white
    })
    static let cardStroke = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua ? NSColor.white.withAlphaComponent(0.08) : NSColor.black.withAlphaComponent(0.07)
    })
    /// 青瓷綠：主要動作、目前播放的段落
    static let celadon = Color(nsColor: .dynamic(light: 0x2D6A5D, dark: 0x6DB2A1))
    /// VU 琥珀：低信心、待確認、進行中
    static let signal = Color(nsColor: .dynamic(light: 0xB97F06, dark: 0xE2AD3B))
}

extension View {
    /// 填色的主要按鈕：一律青瓷綠，不看外面的 tint（design §102.5）。會議頁整個是 `.tint(.primary)`，直接用
    /// `.borderedProminent` 的話視窗在最前面時是黑底、字看不見（GitHub #39）；要別的顏色（停止錄音的紅）不要用這個
    func primaryActionStyle() -> some View { buttonStyle(.borderedProminent).tint(.celadon) }
}

extension Color {
    /// 說話者的顏色（8 色循環，深淺色模式都看得清楚），也是頭像的「釉色」（design §58.1）：
    /// 天青、茄皮紫、茶葉末、鈞紫、霽紅、松石、醬釉、青瓷。
    /// 青瓷綠是時間點按鈕的顏色、琥珀色代表低信心，所以這兩種排在最後，人少的會議不會用到
    static func speaker(_ idx: Int) -> Color {
        let palette: [(UInt32, UInt32)] = [
            (0x3F5BA9, 0x8FA8EE), (0x8E3B6B, 0xE08BBE), (0x4F7A28, 0x9BCB6E), (0x7A4FB5, 0xBFA0EE),
            (0xA23B3B, 0xEE8E8E), (0x2F7486, 0x7CC4D6), (0x9A5B13, 0xE2A65E), (0x2D6A5D, 0x6DB2A1),
        ]
        let pair = palette[(max(idx, 1) - 1) % palette.count]
        return Color(nsColor: .dynamic(light: pair.0, dark: pair.1))
    }
}

extension NSColor {
    static func dynamic(light: UInt32, dark: UInt32) -> NSColor {
        NSColor(name: nil) { appearance in
            let hex = appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua ? dark : light
            return NSColor(srgbRed: CGFloat((hex >> 16) & 0xFF) / 255, green: CGFloat((hex >> 8) & 0xFF) / 255,
                           blue: CGFloat(hex & 0xFF) / 255, alpha: 1)
        }
    }
}

extension Font {
    /// 會議標題、會議紀錄段落標題：宋體，讓紀錄讀起來像一份文件。簡體介面用宋體-簡（design §48.2）
    static func songti(_ size: CGFloat, weight: Font.Weight = .semibold) -> Font {
        .custom(MeetingLanguage.simplifiedInterface ? "Songti SC" : "Songti TC", size: size).weight(weight)  // l10n-skip
    }
}

/// 會議內容的文字（逐字稿、會議紀錄的條目、筆記）：字形跟著會議語言，日文會議用日文字形（design §18.6）。
/// 只套在內容上，介面的說明文字、按鈕維持繁中字形
private struct MeetingText: ViewModifier {
    @Environment(\.meetingLanguage) private var language

    func body(content: Content) -> some View {
        content.typesettingLanguage(Locale.Language(identifier: language.contentTypesetting))
    }
}

/// 會議內容的標題（會議標題、段落、議題）：宋體-繁；日文會議改用ヒラギノ明朝，宋體的漢字是中文寫法（design §18.6）。
/// 字級跟著文字大小（design §38.5）
private struct ContentTitleFont: ViewModifier {
    @Environment(\.meetingLanguage) private var language
    @Environment(\.textScale) private var scale
    let size: CGFloat

    func body(content: Content) -> some View {
        let size = size * scale
        return content.font(.custom(language.contentTitleFont, size: size).weight(.semibold))   // 語言檔（design §41.5），簡體跟著「中文的字」（§48.2）
            .meetingText()
    }
}

/// 會議內容的字級（design §38.5）：macOS 的字級乘上文字大小的倍率。
/// macOS 的 SwiftUI 不理 `dynamicTypeSize`，所以自己算（D131）
private struct ContentFont: ViewModifier {
    @Environment(\.textScale) private var scale
    let style: Font.TextStyle
    let weight: Font.Weight?
    let monospacedDigit: Bool

    func body(content: Content) -> some View {
        var font = Font.system(size: Self.size(style) * scale, weight: weight ?? (style == .headline ? .bold : .regular))
        if monospacedDigit { font = font.monospacedDigit() }
        return content.font(font)
    }

    /// macOS 的字級（NSFont.preferredFont(forTextStyle:)，2026-10-30 在 macOS 26 量的）
    static func size(_ style: Font.TextStyle) -> CGFloat {
        switch style {
        case .largeTitle: return 26
        case .title: return 22
        case .title2: return 17
        case .title3: return 15
        case .headline, .body: return 13
        case .callout: return 12
        case .subheadline: return 11
        default: return 10   // footnote、caption、caption2
        }
    }
}

/// 依設定把文字大小的倍率放進 environment（會議頁、問所有會議）
private struct TextScaleFromSettings: ViewModifier {
    @AppStorage(AppSettings.textSizeKey) private var level = 0

    func body(content: Content) -> some View {
        content.environment(\.textScale, TextSize.scale(level))
    }
}

extension View {
    func meetingText() -> some View { modifier(MeetingText()) }
    func contentTitleFont(_ size: CGFloat) -> some View { modifier(ContentTitleFont(size: size)) }
    func contentFont(_ style: Font.TextStyle = .body, weight: Font.Weight? = nil, monospacedDigit: Bool = false) -> some View {
        modifier(ContentFont(style: style, weight: weight, monospacedDigit: monospacedDigit))
    }
    func contentTextScale() -> some View { modifier(TextScaleFromSettings()) }
}

/// 灰色的細線圖示按鈕（design §102.2、§102.4）：標題旁的鉛筆、編輯列的動作。滑過有淡底，停用時 35% 透明度
struct QuietIconButton: View {
    @Environment(\.isEnabled) private var isEnabled
    let systemImage: String
    /// 輔助使用的名字（原本按鈕上的字）
    let label: String
    var help: String? = nil
    var size: CGFloat = 15
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        Button(action: action) {
            Image(systemName: systemImage)
                .font(.system(size: size, weight: .light))
                .foregroundStyle(.secondary)
                .frame(width: size + 11, height: size + 11)
                .background(hovering && isEnabled ? Color.primary.opacity(0.06) : .clear, in: RoundedRectangle(cornerRadius: 6))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .opacity(isEnabled ? 1 : 0.35)
        .onHover { hovering = $0 }
        .help(help ?? label)
        .accessibilityLabel(Text(label))
    }
}

/// 可以點的時間點：跳到錄音的那個位置播放（R4.2、R5.2）
struct TimeButton: View {
    @Environment(AppModel.self) private var model
    let time: String
    /// 要跳到的秒數；沒給就照顯示的時間。逐字稿的段落給真正的開始時間（24.4 秒的段落顯示 00:24，跳到 24.0 高亮會落在上一段）
    var seek: Double? = nil
    /// 紀錄的條目（design §101.2）：按了記住是從這一條播的，這一條的時間點用強調色
    var anchor: String? = nil
    /// 逐字稿正在播放的那一段（design §101.2）
    var highlighted = false

    var body: some View {
        // 沒有錄音的會議（例如匯入逐字稿）點了也沒辦法播，顯示成一般文字
        if let seconds = seek ?? TimeFormat.seconds(time), model.player.isLoaded {
            // 時間點平常是灰色，只有正在播放的地方是強調色（R127.4、D215）
            let active = highlighted || (anchor != nil && anchor == model.player.anchor)
            Button(time) { model.player.seek(to: seconds, anchor: anchor) }
                .buttonStyle(.plain)
                .contentFont(.callout, monospacedDigit: true)   // 跟著文字大小（design §38.5）
                .foregroundStyle(active ? Color.celadon : Color.secondary)
                .help("從 \(time) 開始播放")
        } else if !time.isEmpty {
            Text(time).contentFont(.callout, monospacedDigit: true).foregroundStyle(.secondary)
        }
    }
}

/// 錄音音量表：模仿 VU 表的分段 LED，滿格的地方是琥珀色（design §9.3）
struct VUMeter: View {
    var level: Float
    var segments = 14

    var body: some View {
        HStack(spacing: 2) {
            ForEach(0..<segments, id: \.self) { i in
                RoundedRectangle(cornerRadius: 1)
                    .fill(color(i))
                    .frame(width: 4, height: 12)
            }
        }
        .accessibilityElement()
        .accessibilityLabel("音量")
        .accessibilityValue("\(Int(level * 100))%")
    }

    private func color(_ i: Int) -> Color {
        let lit = Float(i) < level * Float(segments)
        guard lit else { return Color.secondary.opacity(0.18) }
        return i >= segments - 3 ? .signal : .celadon
    }
}

/// 跟 VUMeter 長得一樣的音量條，但用 AppKit 的圖層畫、自己每 0.08 秒讀一次音量（design §25）：
/// SwiftUI 的 view 每變一次，整個視窗都要重新排版、重算最小尺寸，錄音時音量一直在變，CPU 會多用三成
struct LevelMeter: NSViewRepresentable {
    var segments = 14
    let level: @MainActor () -> Float

    func makeNSView(context: Context) -> LevelMeterView { LevelMeterView(segments: segments, level: level) }

    func updateNSView(_ view: LevelMeterView, context: Context) { view.level = level }

    func sizeThatFits(_ proposal: ProposedViewSize, nsView: LevelMeterView, context: Context) -> CGSize? {
        nsView.intrinsicContentSize
    }
}

final class LevelMeterView: NSView {
    var level: @MainActor () -> Float
    private let segments: Int
    private var bars: [CALayer] = []
    private var lit = -1
    private var timer: Timer?

    init(segments: Int, level: @escaping @MainActor () -> Float) {
        self.segments = segments
        self.level = level
        super.init(frame: NSRect(origin: .zero, size: CGSize(width: segments * 6 - 2, height: 12)))
        wantsLayer = true
        for i in 0..<segments {
            let bar = CALayer()
            bar.frame = CGRect(x: i * 6, y: 0, width: 4, height: 12)
            bar.cornerRadius = 1
            layer?.addSublayer(bar)
            bars.append(bar)
        }
        setAccessibilityElement(true)
        setAccessibilityRole(.levelIndicator)
        setAccessibilityLabel(String(localized: "音量"))
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) has not been implemented") }

    override var intrinsicContentSize: NSSize { NSSize(width: segments * 6 - 2, height: 12) }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        timer?.invalidate()
        timer = nil
        guard window != nil else { return }
        let timer = Timer(timeInterval: 0.08, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.refresh() }
        }
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
        refresh()
    }

    override func viewDidChangeEffectiveAppearance() {
        super.viewDidChangeEffectiveAppearance()
        lit = -1
        refresh()
    }

    /// 亮的格數變了才改顏色（跟 VUMeter 同樣的規則：最後三格是琥珀色）
    private func refresh() {
        let value = level()
        let count = (0..<segments).filter { Float($0) < value * Float(segments) }.count
        guard count != lit else { return }
        lit = count
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        effectiveAppearance.performAsCurrentDrawingAppearance {
            let off = NSColor.secondaryLabelColor.withAlphaComponent(0.18).cgColor
            let green = NSColor.dynamic(light: 0x2D6A5D, dark: 0x6DB2A1).cgColor
            let amber = NSColor.dynamic(light: 0xB97F06, dark: 0xE2AD3B).cgColor
            for (i, bar) in bars.enumerated() {
                bar.backgroundColor = i < count ? (i >= segments - 3 ? amber : green) : off
            }
        }
        CATransaction.commit()
        setAccessibilityValue("\(Int(value * 100))%")
    }
}

/// 錄音經過時間，每秒更新
struct ElapsedText: View {
    let since: Date

    var body: some View {
        TimelineView(.periodic(from: .now, by: 1)) { context in
            Text(TimeFormat.string(context.date.timeIntervalSince(since)))
                .monospacedDigit()
        }
    }
}
