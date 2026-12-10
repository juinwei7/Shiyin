import SwiftUI
import UniformTypeIdentifiers

// 全文搜尋的結果清單（從 MainWindow.swift 分出來，2026-12-01）

/// 全文搜尋結果（R9.1）：依會議分組，顯示摘錄
struct SearchResultsList: View {
    @Environment(AppModel.self) private var model
    /// 選到的那一筆（R160.9）：點一下、↑↓ 換選取都打開它
    @State private var selectedHit: String?

    var body: some View {
        let groups = Dictionary(grouping: model.searchResults, by: \.meetingId)
        let order = model.searchResults.map(\.meetingId).reduce(into: [Int64]()) { if !$0.contains($1) { $0.append($1) } }
        // 這幾場的標題和語言先查好，不要每一筆結果都掃一次整份清單
        let meetings = Dictionary(model.meetings.filter { groups[$0.id] != nil }.map { ($0.id, $0.meeting) }, uniquingKeysWith: { a, _ in a })
        List(selection: $selectedHit) {
            // 還在等、還在查的時候不說找不到（結果是上一次查的）
            if model.searchResults.isEmpty && model.searchedQuery == model.searchQuery {
                Text("找不到「\(model.searchQuery)」").foregroundStyle(.secondary)
            }
            ForEach(order, id: \.self) { meetingId in
                Section(meetings[meetingId]?.displayTitle ?? String(localized: "會議")) {
                    ForEach(groups[meetingId] ?? []) { hit in
                        VStack(alignment: .leading, spacing: 2) {
                            Text(kindLabel(hit.kind)).font(.caption2).foregroundStyle(.secondary)
                            Text(hit.snippet).font(.callout).lineLimit(3)
                                .contentGlyphs(meetings[meetingId]?.meetingLanguage ?? .zh)
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .contentShape(Rectangle())
                        // 同會議列（R160.9）：點一下不經過 List 的點擊（.plain 按鈕會讓點擊卡住，design §77）、灰底選取、
                        // 「⋯」和右鍵是這場會議的選單；↑↓ 是 List 自己的選取
                        .sidebarClick { open(hit) }
                        .floatingRowMenu(selected: selectedHit == hit.id) { model.meetingMenu([meetingId]) }
                        .sidebarSelectableRow(selected: selectedHit == hit.id)
                        .tag(hit.id)
                        .accessibilityAddTraits(.isButton)
                    }
                }
            }
        }
        .onChange(of: selectedHit) { _, id in
            if let hit = model.searchResults.first(where: { $0.id == id }) { model.openSearchHit(hit) }
        }
    }

    private func open(_ hit: SearchHit) {
        if selectedHit == hit.id { model.openSearchHit(hit) } else { selectedHit = hit.id }
    }

    private func kindLabel(_ kind: SearchHit.Kind) -> String {
        switch kind {
        case .title: return String(localized: "標題")
        case .segment: return String(localized: "逐字稿")
        case .notes: return String(localized: "會議紀錄")
        case .userNotes: return String(localized: "我的筆記")
        case .screen: return String(localized: "會議中的畫面")
        }
    }
}
