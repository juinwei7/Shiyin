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

    var body: some View {
        let _ = display   // 顯示方式換了，選單裡的勾跟著換
        FloatingMenuDropdown(name: String(localized: "翻譯"), help: String(localized: "在這台 Mac 上用系統的翻譯，把逐字稿翻成\(LiveTranslator.targetName)；翻譯不會送出去"),
                             entries: { Self.entries(model) }) {
            HStack(spacing: 4) {
                Image(systemName: "translate")
                if !iconOnly { Text(title) }
            }
        }
        .foregroundStyle(on ? Color.primary : Color.secondary)   // 不用強調色（R128.6）
        .accessibilityValue(on ? MeetingLanguage.ui(zh: "已打開", en: "On") : MeetingLanguage.ui(zh: "已關閉", en: "Off"))
    }

    private var title: String { on ? String(localized: "翻譯成\(LiveTranslator.targetName)") : String(localized: "翻譯") }

    /// 開關一項、分隔線、三種顯示方式（選到的打勾）
    static func entries(_ model: AppModel) -> [MenuEntry] {
        let on = AppSettings.liveTranslation, display = AppSettings.translationDisplay
        return [.toggle(String(localized: "翻譯成\(LiveTranslator.targetName)"), isOn: on) { model.setTranslation($0) }, .divider]
            + MenuEntry.choices(TranslationDisplay.allCases.map { ($0, $0.label) }, selected: display) {
                UserDefaults.standard.set($0.rawValue, forKey: AppSettings.translationDisplayKey)
            }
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
