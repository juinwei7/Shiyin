import SwiftUI

/// 會議的參考文件（design §39.4、R61.1、R61.4）：會議標題下資訊列的選單，放在會議語言之後
struct DocumentsMenu: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail

    var body: some View {
        let reading = model.readingDocuments[detail.meeting.id ?? 0] ?? []
        // 自己畫的選單（R105.5、design §79）：每份文件一個子選單（打開、移除）
        FloatingMenuDropdown(label(reading: !reading.isEmpty), systemImage: "paperclip",
                             help: String(localized: "會議中一起討論的文件（簡報、規格書、報價單…）。整理會議紀錄、提問時會一起參考；也可以把文件拖進視窗")) {
            var items: [MenuEntry] = detail.documents.map { document in
                .submenu(title(document), icon: "doc", [
                    .action(String(localized: "打開"), icon: "arrow.up.right.square") { model.openDocument(document) },
                    .action(String(localized: "移除"), icon: "minus.circle") { model.removeDocument(document) },
                ])
            }
            items += reading.map { name in .action(String(localized: "正在讀取「\(name)」…"), enabled: false) {} }
            if !items.isEmpty { items.append(.divider) }
            items.append(.action(String(localized: "加入文件…"), icon: "plus") { model.chooseDocuments() })
            return items
        }
    }

    private func label(reading: Bool) -> String {
        if reading { return String(localized: "正在讀取文件…") }
        return detail.documents.isEmpty ? String(localized: "加入文件") : String(localized: "\(detail.documents.count) 份文件")
    }

    /// 「報價單.pdf（3 頁）」；照長度分配後被截掉的接「，太長，只用前 N 頁」（design §39.3）
    private func title(_ document: MeetingDocument) -> String {
        let use = detail.documentUse[document.id ?? 0]
        let pages = use?.document.pages.count ?? 0
        var text: String
        switch document.documentKind {
        case .pdf: text = String(localized: "\(document.name)（\(pages) 頁）")
        case .pptx: text = String(localized: "\(document.name)（\(pages) 張投影片）")
        case .docx, .text, .image: text = document.name
        }
        if let use, use.truncated {
            switch use.cutByPages ? document.documentKind : .text {
            case .pdf: text += String(localized: "，太長，只用前 \(use.includedPages) 頁")
            case .pptx: text += String(localized: "，太長，只用前 \(use.includedPages) 張")
            case .docx, .text, .image: text += String(localized: "，太長，只用前面的部分")
            }
        }
        return text
    }
}

/// 已經有會議紀錄、之後才加入或移除文件（R61.8）：紀錄分頁頂部提示重新整理
struct DocumentsBanner: View {
    @Environment(AppModel.self) private var model

    /// 文件、會議中的畫面（design §83.4）哪一種有變動
    private var message: String {
        let id = model.detail?.meeting.id ?? -1
        switch (model.documentsChanged.contains(id), model.screensChanged.contains(id)) {
        case (true, true): return String(localized: "文件和畫面有變動，會議紀錄還沒用上。")
        case (false, true): return String(localized: "畫面有變動，會議紀錄還沒用上。")
        default: return String(localized: "文件有變動，會議紀錄還沒用上。")
        }
    }

    var body: some View {
        HStack(spacing: 10) {
            Label(message, systemImage: "paperclip")
            Spacer()
            Button("不用") { model.dismissDocumentsChanged() }
            Button("重新整理會議紀錄") { model.resummarize() }
                .buttonStyle(.borderedProminent)
                .tint(.celadon)
        }
        .font(.callout)
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .background(Color.celadon.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
    }
}
