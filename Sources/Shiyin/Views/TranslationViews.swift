import SwiftUI

/// 翻譯的顯示方式（R132.3、design §106.2）：錄音畫面、字幕視窗、會議頁共用
enum TranslationDisplay: String, CaseIterable, Identifiable {
    case translationFirst, originalFirst, translationOnly
    var id: String { rawValue }

    var label: String {
        switch self {
        case .translationFirst: String(localized: "翻譯在上")
        case .originalFirst: String(localized: "原文在上")
        case .translationOnly: String(localized: "只看翻譯")
        }
    }
}

/// 逐字稿上方的「翻譯」選單（design §106.4）：開關、顯示方式。錄音畫面、會議頁共用同一個設定；
/// 自己畫的選單（同「版本紀錄」，design §79），打開時字是一般的顏色、關著是灰色
struct TranslationMenu: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.liveTranslationKey) private var on = false
    @AppStorage(AppSettings.translationDisplayKey) private var display: TranslationDisplay = .translationFirst
    /// 窄的時候只放圖示（會議頁上方那一列放不下時）
    var iconOnly = false
    @State private var box = MenuAnchorBox()
    @State private var hovering = false

    var body: some View {
        Button {
            if let view = box.view { FloatingMenuController.shared.show(Self.entries(model), below: view) }
        } label: {
            HStack(spacing: 4) {
                Image(systemName: "translate")
                if !iconOnly { Text(title) }
                Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold)).foregroundStyle(.secondary)
            }
            .padding(.horizontal, 6)
            .padding(.vertical, 3)
            .background(hovering ? Color.primary.opacity(0.06) : .clear, in: RoundedRectangle(cornerRadius: 6))
            .contentShape(Rectangle())
            .background(MenuAnchor(box: box))
        }
        .buttonStyle(.borderless)
        .foregroundStyle(on ? Color.primary : Color.secondary)   // 不用強調色（R128.6）
        .fixedSize()
        .onHover { hovering = $0 }
        .help("在這台 Mac 上用系統的翻譯，把逐字稿翻成\(LiveTranslator.targetName)；翻譯不會送出去")
        .accessibilityLabel(Text(title))
        .accessibilityValue(on ? MeetingLanguage.ui(zh: "已打開", en: "On") : MeetingLanguage.ui(zh: "已關閉", en: "Off"))
    }

    private var title: String { on ? String(localized: "翻譯成\(LiveTranslator.targetName)") : String(localized: "翻譯") }

    /// 開關一項、分隔線、三種顯示方式（選到的打勾）
    static func entries(_ model: AppModel) -> [MenuEntry] {
        let on = AppSettings.liveTranslation, display = AppSettings.translationDisplay
        var items: [MenuEntry] = [
            .action(String(localized: "翻譯成\(LiveTranslator.targetName)"), icon: on ? "checkmark" : nil) { model.setTranslation(!on) },
            .divider,
        ]
        items += TranslationDisplay.allCases.map { mode in
            .action(mode.label, icon: display == mode ? "checkmark" : nil) {
                UserDefaults.standard.set(mode.rawValue, forKey: AppSettings.translationDisplayKey)
            }
        }
        return items
    }
}

/// 一句原文和它的譯文，照顯示方式排（design §106.4）：主要的那一行用一般的字，次要的灰色小一號
struct TranslatedText: View {
    let original: String
    let translation: String?
    let display: TranslationDisplay

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            if let translation {
                switch display {
                case .translationFirst:
                    Text(translation)
                    Text(original).font(.callout).foregroundStyle(.secondary)
                case .originalFirst:
                    Text(original)
                    Text(translation).font(.callout).foregroundStyle(.secondary)
                case .translationOnly:
                    Text(translation)
                }
            } else {
                // 還沒有譯文：原文照常（只看翻譯時灰色），譯文來了再換
                Text(original).foregroundStyle(display == .translationOnly ? .secondary : .primary)
            }
        }
    }
}
