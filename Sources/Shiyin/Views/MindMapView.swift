import AppKit
import SwiftUI

/// 心智圖（design §42.4、R67）：用 MindMap.layout 的座標畫；連線畫在 Canvas，節點是一般的文字。
/// 匯出（exporting）時白底、淺色的調色盤、時間是一般的字；畫面上跟著深色模式，時間點了播放
struct MindMapView: View {
    @Environment(\.snapshotMode) private var snapshotMode
    @Environment(\.textScale) private var textScale
    @Environment(\.colorScheme) private var colorScheme
    let layout: MindMap.Layout
    let language: MeetingLanguage
    /// 畫面上可以用的寬度（外面那層量的；放在上下捲的頁面裡，不能自己用 GeometryReader 量高度）
    var availableWidth: Double = 0
    var exporting = false
    /// 點時間點（畫面上、有錄音時才有）
    var onSeek: ((Double) -> Void)? = nil
    /// 使用者選的倍數（design §65、R91）；nil 是預設（符合寬度）。沒給就沒有縮放的按鈕
    var zoom: Binding<Double?>? = nil
    /// 兩指開合開始時的倍數
    @State private var pinchBase: Double?

    static let zoomRange = 0.25...3.0
    #if DEBUG
    /// shiyinctl mindmapzoom：官網截圖時把心智圖縮小到整張放得下（等於使用者按了縮放）
    nonisolated(unsafe) static var debugZoom: Double?
    #endif

    var body: some View {
        if exporting || snapshotMode {
            canvas
        } else {
            // 預設：比畫面寬時縮小到放得下（最小 0.6 倍）；使用者縮放過就用他選的。再乘上文字大小（⌘＋／⌘－）；
            // 比畫面寬時左右捲，上下跟著整頁捲
            let fit = max(0.6, min(1, (availableWidth - 16) / layout.width))
            #if DEBUG
            let scale = zoom?.wrappedValue ?? Self.debugZoom ?? fit
            #else
            let scale = zoom?.wrappedValue ?? fit
            #endif
            let total = scale * textScale
            VStack(alignment: .trailing, spacing: 4) {
                if let zoom {
                    MindMapZoomControl(zoom: zoom, current: scale)
                        .padding(.horizontal, 24)
                }
                ScrollView(.horizontal) {
                    canvas
                        .scaleEffect(total, anchor: .topLeading)
                        .frame(width: layout.width * total, height: layout.height * total, alignment: .topLeading)
                }
                .frame(height: layout.height * total)
                .simultaneousGesture(MagnifyGesture()
                    .onChanged { value in
                        guard let zoom else { return }
                        let base = pinchBase ?? scale
                        pinchBase = base
                        zoom.wrappedValue = min(max(base * value.magnification, Self.zoomRange.lowerBound), Self.zoomRange.upperBound)
                    }
                    .onEnded { _ in pinchBase = nil })
            }
        }
    }

    private var dark: Bool { !exporting && colorScheme == .dark }

    private var canvas: some View {
        ZStack(alignment: .topLeading) {
            Canvas { context, _ in
                for e in layout.edges {
                    var path = Path()
                    let mid = (e.x0 + e.x1) / 2
                    path.move(to: CGPoint(x: e.x0, y: e.y0))
                    path.addCurve(to: CGPoint(x: e.x1, y: e.y1), control1: CGPoint(x: mid, y: e.y0), control2: CGPoint(x: mid, y: e.y1))
                    context.stroke(path, with: .color(Color(hex: MindMap.color(e.branch, dark: dark))), lineWidth: e.from == 0 ? 2 : 1.5)
                }
            }
            .frame(width: layout.width, height: layout.height)
            ForEach(layout.boxes, id: \.id) { box in
                MindMapNode(box: box, language: language, dark: dark, exporting: exporting, onSeek: onSeek)
                    .frame(width: box.w, height: box.h)
                    .offset(x: box.x, y: box.y)
            }
        }
        .frame(width: layout.width, height: layout.height, alignment: .topLeading)
        .background(exporting ? Color.white : Color.clear)
        .environment(\.colorScheme, exporting ? .light : colorScheme)
    }
}

/// 心智圖的縮放（design §65、R91）：縮小、目前的百分比（按了回到符合寬度）、放大，一次 25%
private struct MindMapZoomControl: View {
    @Binding var zoom: Double?
    let current: Double

    var body: some View {
        HStack(spacing: 4) {
            Button { set(current - 0.25) } label: { Image(systemName: "minus.magnifyingglass") }
                .help("縮小")
                .accessibilityLabel(Text("縮小"))
                .disabled(current <= MindMapView.zoomRange.lowerBound + 0.001)
            Button { zoom = nil } label: {
                Text(verbatim: "\(Int((current * 100).rounded()))%").monospacedDigit().frame(minWidth: 40)
            }
            .help("回到符合寬度")
            .accessibilityLabel(Text("符合寬度"))
            Button { set(current + 0.25) } label: { Image(systemName: "plus.magnifyingglass") }
                .help("放大")
                .accessibilityLabel(Text("放大"))
                .disabled(current >= MindMapView.zoomRange.upperBound - 0.001)
        }
        .buttonStyle(.borderless)
        .foregroundStyle(.secondary)
        .font(.callout)
    }

    /// 對齊到 25% 的格子（預設的倍數不是整數格時，第一下就對齊）
    private func set(_ value: Double) {
        zoom = min(max((value * 4).rounded() / 4, MindMapView.zoomRange.lowerBound), MindMapView.zoomRange.upperBound)
    }
}

private struct MindMapNode: View {
    let box: MindMap.Box
    let language: MeetingLanguage
    let dark: Bool
    let exporting: Bool
    let onSeek: ((Double) -> Void)?

    var body: some View {
        let s = box.style
        let color = Color(hex: MindMap.color(box.branch, dark: dark))
        HStack(alignment: .top, spacing: 0) {
            if box.side < 0 { text; time } else { time; text }
        }
        .padding(.horizontal, s.padH)
        .padding(.vertical, s.padV)
        .frame(width: box.w, height: box.h, alignment: box.side == 0 ? .center : box.side > 0 ? .topLeading : .topTrailing)
        .background {
            switch box.level {
            case 0: RoundedRectangle(cornerRadius: 12).fill(Color(hex: MindMap.rootColor))
            case 1:
                RoundedRectangle(cornerRadius: 8).fill(exporting ? Color.white : Color(nsColor: .textBackgroundColor))
                RoundedRectangle(cornerRadius: 8).strokeBorder(color, lineWidth: 1.5)
            default: EmptyView()
            }
        }
        .contentShape(Rectangle())
        .onTapGesture { if let seconds = seconds { onSeek?(seconds) } }
    }

    private var seconds: Double? { box.time.isEmpty ? nil : TimeFormat.seconds(box.time) }

    @ViewBuilder private var time: some View {
        if !box.time.isEmpty {
            // 估的寬度比真的字窄一點時寧可超出到間距裡，不要變成「00:…」
            let label = Text(box.time).font(.system(size: MindMap.timeSize).monospacedDigit()).lineLimit(1).fixedSize()
            Group {
                if let onSeek, let seconds {
                    Button { onSeek(seconds) } label: { label.foregroundStyle(Color.secondary) }   // 時間點平常灰色（R160.6，同 TimeButton；心智圖沒有正在播放的狀態）
                        .buttonStyle(.plain)
                        .help("從這裡播放")
                } else {
                    label.foregroundStyle(exporting ? Color(hex: MindMap.secondaryColor) : Color.secondary)
                }
            }
            .frame(width: box.timeWidth - MindMap.timeGap, height: box.style.lineHeight, alignment: box.side < 0 ? .trailing : .leading)
            .padding(box.side < 0 ? .leading : .trailing, MindMap.timeGap)
        }
    }

    private var text: some View {
        let s = box.style
        let alignment: HorizontalAlignment = box.side == 0 ? .center : box.side > 0 ? .leading : .trailing
        return VStack(alignment: alignment, spacing: 0) {
            ForEach(Array(box.lines.enumerated()), id: \.offset) { _, line in
                Text(line)
                    .font(font)
                    .foregroundStyle(foreground)
                    .lineLimit(1)
                    .fixedSize()
                    .frame(height: s.lineHeight)
            }
        }
        .typesettingLanguage(Locale.Language(identifier: language.contentTypesetting))
    }

    private var font: Font {
        let s = box.style
        return box.level == 2 ? .system(size: s.size) : .custom(language.contentTitleFont, size: s.size).weight(.semibold)
    }

    private var foreground: Color {
        if box.level == 0 { return .white }
        return exporting ? Color(hex: MindMap.textColor) : .primary
    }
}

extension Color {
    /// "#RRGGBB"
    init(hex: String) {
        let value = UInt32(hex.dropFirst(), radix: 16) ?? 0
        self.init(red: Double((value >> 16) & 0xFF) / 255, green: Double((value >> 8) & 0xFF) / 255, blue: Double(value & 0xFF) / 255)
    }
}

/// 匯出、複製心智圖（design §42.4）：跟畫面同一個 MindMapView，匯出模式
@MainActor
enum MindMapExport {
    static func layout(_ b: ExportBundle) -> MindMap.Layout? {
        guard let notes = b.notes, !notes.isEmpty else { return nil }
        let language = b.meeting.meetingLanguage
        return MindMap.layout(MindMap.tree(notes: notes, title: b.meeting.displayTitle,
                                           labels: .init(language, script: { AppSettings.script($0, for: language) })))
    }

    private static func renderer(_ layout: MindMap.Layout, language: MeetingLanguage) -> ImageRenderer<some View> {
        let renderer = ImageRenderer(content: MindMapView(layout: layout, language: language, exporting: true))
        renderer.scale = 2
        return renderer
    }

    static func png(_ layout: MindMap.Layout, language: MeetingLanguage) -> Data? {
        guard let image = renderer(layout, language: language).cgImage else { return nil }
        return NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:])
    }

    static func pdf(_ layout: MindMap.Layout, language: MeetingLanguage, to url: URL) throws {
        var failed = true
        renderer(layout, language: language).render { size, render in
            var box = CGRect(origin: .zero, size: size)
            guard let context = CGContext(url as CFURL, mediaBox: &box, nil) else { return }
            context.beginPDFPage(nil)
            render(context)
            context.endPDFPage()
            context.closePDF()
            failed = false
        }
        if failed { throw ExportError.failed(String(localized: "沒辦法建立 PDF")) }
    }
}
