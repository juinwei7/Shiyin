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

/// 逐字稿上方的「翻譯」選單（design §106.4）：開關、顯示方式。錄音畫面、會議頁共用同一個設定
struct TranslationMenu: View {
    @Environment(AppModel.self) private var model
    @AppStorage(AppSettings.liveTranslationKey) private var on = false
    @AppStorage(AppSettings.translationDisplayKey) private var display: TranslationDisplay = .translationFirst

    var body: some View {
        Menu {
            Toggle("翻譯成\(LiveTranslator.targetName)", isOn: Binding(get: { on }, set: { model.setTranslation($0) }))
            Divider()
            Picker("顯示方式", selection: $display) {
                ForEach(TranslationDisplay.allCases) { Text($0.label).tag($0) }
            }
            .pickerStyle(.inline)
        } label: {
            Label(on ? String(localized: "翻譯成\(LiveTranslator.targetName)") : String(localized: "翻譯"), systemImage: "translate")
                .labelStyle(.titleAndIcon)
        }
        .menuStyle(.borderlessButton)
        .fixedSize()
        .tint(.primary)
        .help("在這台 Mac 上用系統的翻譯，把逐字稿翻成\(LiveTranslator.targetName)；翻譯不會送出去")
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
