import SwiftUI
import UniformTypeIdentifiers

// 匯入對話框（從 MainWindow.swift 分出來，2026-12-01）

/// 從視窗匯入時的對話框
struct ImportSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let urls: [URL]
    @State private var title = ""
    @State private var date = Date()
    @State private var participants = ""
    @State private var templateId = AppSettings.defaultTemplate
    @State private var language = AppSettings.defaultMeetingLanguage
    @State private var speakerCount = 0

    var body: some View {
        // 同其他彈窗的樣子（R106、design §80）
        VStack(alignment: .leading, spacing: 16) {
            SheetHeader(title: urls.count == 1 ? String(localized: "匯入錄音") : String(localized: "匯入 \(urls.count) 個錄音檔"),
                        onClose: { model.pendingImport = []; dismiss() })
            VStack(alignment: .leading, spacing: 4) {
                ForEach(urls, id: \.self) { url in
                    Label(url.lastPathComponent, systemImage: "waveform").lineLimit(1).truncationMode(.middle)
                }
            }
            .foregroundStyle(.secondary)
            if urls.count == 1 {
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "標題"))
                    SheetTextField(placeholder: String(localized: "選填，沒填就由整理時命名"), text: $title)
                }
            }
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "會議日期"))
                    if urls.count == 1 {
                        SheetDateField(label: String(localized: "會議日期"), date: $date)
                    } else {
                        Text("依各檔案的檔名或修改日期").font(.system(size: 15)).foregroundStyle(.secondary)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .sheetFieldBox()
                    }
                }
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "大約幾個人"))
                    // 先填人數（design §26.2）
                    SheetMenuField(options: [(0, String(localized: "自動判斷"))] + (2...12).map { ($0, String(localized: "\($0) 人")) },
                                   selection: $speakerCount, name: String(localized: "大約幾個人"))
                        .help("人多、吵雜或手機放在桌上錄音時，先告訴拾音大約幾個人，說話者會分得比較準")
                }
            }
            VStack(alignment: .leading, spacing: 6) {
                SheetFieldLabel(String(localized: "與會者"))
                SheetTextField(placeholder: String(localized: "選填，用逗號分隔"), text: $participants)
            }
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "範本"))
                    SheetMenuField(options: model.templates.map { ($0.id, $0.displayName) }, selection: $templateId)
                }
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "會議語言"))
                    SheetMenuField(options: MeetingLanguage.allCases.map { ($0, $0.name) }, selection: $language)
                        .help("決定轉錄和會議紀錄用的語言")
                }
            }
            HStack(spacing: 10) {
                Spacer()
                Button("取消") {
                    model.pendingImport = []
                    dismiss()
                }
                .buttonStyle(SheetPillButtonStyle(.secondary))
                .keyboardShortcut(.cancelAction)
                Button("匯入並開始轉錄") {
                    model.confirmImport(ImportOptions(title: title, date: urls.count == 1 ? DateText.string(date) : nil,
                                                      participants: participants, templateId: templateId, language: language,
                                                      minSpeakers: speakerCount == 0 ? nil : speakerCount))
                }
                .buttonStyle(SheetPillButtonStyle(.primary))
                .keyboardShortcut(.defaultAction)
            }
        }
        .sheetChrome(width: 480)
        .onAppear {
            if let first = urls.first,
               let inferred = DateText.date(Importer.inferDate(filename: first.lastPathComponent, modified: Importer.modificationDate(first))) {
                date = inferred
            }
        }
    }
}
