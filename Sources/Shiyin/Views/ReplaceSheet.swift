import SwiftUI

// 尋找與取代（從 TranscriptTab.swift 分出來，2026-12-01）

/// 全文取代（R4.5、design §6.4）
struct ReplaceSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let initialFind: String
    /// 「一起改…」帶好的正確寫法（R163.2）；逐字稿分頁打開時是空的
    var initialReplacement = ""
    @State private var find = ""
    @State private var replacement = ""
    @State private var addToGlossary = true
    @State private var result: ReplaceResult?
    /// 會改到的：逐字稿幾段、會議紀錄有沒有（輸入後 0.2 秒查資料庫，同 replace 的規則，design §135.4）
    @State private var preview: (segments: Int, notes: Bool, isEmpty: Bool)?

    var body: some View {
        // 同其他彈窗的樣子（R106、design §80）
        VStack(alignment: .leading, spacing: 16) {
            SheetHeader(title: String(localized: "用詞修正"),
                        subtitle: String(localized: "把逐字稿裡的錯字換成正確寫法，會議紀錄裡同樣的字也會一起改。區分大小寫。"))
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "錯誤寫法"))
                    SheetTextField(placeholder: String(localized: "錯誤寫法"), text: $find, focusOnAppear: true)
                }
                VStack(alignment: .leading, spacing: 6) {
                    SheetFieldLabel(String(localized: "正確寫法"))
                    SheetTextField(placeholder: String(localized: "正確寫法"), text: $replacement)
                }
            }
            Toggle("把正確寫法加進詞彙表，之後轉錄比較容易一次轉對", isOn: $addToGlossary)
                .toggleStyle(.checkbox)
            // 按之前就知道會改幾處（R160.11）：同 replace 的比對（區分大小寫）
            if result == nil, let preview {
                Text(previewText(preview))
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }
            if let result {
                Text(resultText(result))
                    .font(.callout)
                    .foregroundStyle(Color.celadon)
            }
            HStack(spacing: 10) {
                Spacer()
                Button(result == nil ? "取消" : "完成") { dismiss() }
                    .buttonStyle(SheetPillButtonStyle(.secondary))
                    .keyboardShortcut(.cancelAction)
                Button("全部取代") {
                    result = model.replace(find: find, with: replacement, addToGlossary: addToGlossary)
                    Task { await refreshPreview() }   // 取代完這個寫法就沒有了：「全部取代」停用
                }
                .buttonStyle(SheetPillButtonStyle(.primary))
                .keyboardShortcut(.defaultAction)
                .disabled(find.isEmpty || find == replacement || preview?.isEmpty == true)
                // 停用時寫原因（R160.7）
                .help(find.isEmpty ? String(localized: "先填錯誤寫法") : find == replacement ? String(localized: "錯誤寫法和正確寫法一樣")
                      : preview?.isEmpty == true ? String(localized: "這場會議裡沒有「\(find)」") : "")
            }
        }
        .sheetChrome(width: 480)
        .onAppear {
            find = initialFind
            replacement = initialReplacement
        }
        // 又改了字：上一次的結果收起來，換成新的字找到幾處
        .onChange(of: find) { _, _ in result = nil }
        .onChange(of: replacement) { _, _ in result = nil }
        .task(id: find) {
            preview = nil
            try? await Task.sleep(for: .milliseconds(200))
            if !Task.isCancelled { await refreshPreview() }
        }
    }

    private func refreshPreview() async {
        guard !find.isEmpty, let id = model.detail?.meeting.id, let found = try? model.db.countOccurrences(id, find: find) else { preview = nil; return }
        preview = (found.segmentsChanged, found.notesChanged, found.segmentsChanged == 0 && !found.notesChanged)
    }

    private func previewText(_ p: (segments: Int, notes: Bool, isEmpty: Bool)) -> String {
        if p.isEmpty { return String(localized: "這場會議裡沒有「\(find)」。") }
        if p.segments > 0 && p.notes { return String(localized: "找到：逐字稿 \(p.segments) 段，會議紀錄也有。") }
        if p.segments > 0 { return String(localized: "找到：逐字稿 \(p.segments) 段。") }
        return String(localized: "找到：只有會議紀錄裡有。")
    }

    private func resultText(_ r: ReplaceResult) -> String {
        if r.segmentsChanged == 0 && !r.notesChanged { return String(localized: "沒有找到「\(find)」。") }
        var parts: [String] = []
        if r.segmentsChanged > 0 { parts.append(String(localized: "逐字稿改了 \(r.segmentsChanged) 段")) }
        if r.notesChanged { parts.append(String(localized: "會議紀錄也一起改了（按「編輯」旁的「復原上一版」可以還原）")) }
        return parts.joined(separator: String(localized: "，")) + String(localized: "。")
    }
}
