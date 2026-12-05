import AppKit
import SwiftUI

// 編輯會議時選要合併的另一場（從 MeetingEditSheet.swift 分出來，2026-12-01）

/// 選要合併的會議（§81.5）：同一天、前後三天的在上面，可以搜尋標題；會議語言不同時說明照這場的語言整理
struct MergePickerSheet: View {
    let meetingId: Int64
    let onPick: (Meeting) -> Void
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var query = ""
    @State private var picked: Int64?

    var body: some View {
        let candidates = model.mergeCandidates(for: meetingId)
        let matches = { (rows: [MeetingRow]) in
            query.isEmpty ? rows : rows.filter { $0.meeting.displayTitle.localizedCaseInsensitiveContains(query) }
        }
        let near = matches(candidates.near), older = matches(candidates.older)
        VStack(alignment: .leading, spacing: 14) {
            SheetHeader(title: String(localized: "合併另一場會議"),
                        subtitle: String(localized: "照會議開始的先後接在一起。合併後另一場移到垃圾桶，30 天內可以還原。"))
            SheetTextField(placeholder: String(localized: "搜尋會議標題"), text: $query, focusOnAppear: true)
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 4) {
                    if near.isEmpty && older.isEmpty {
                        Text(query.isEmpty ? String(localized: "沒有可以合併的會議") : String(localized: "找不到「\(query)」"))
                            .foregroundStyle(.secondary).padding(8)
                    }
                    if !near.isEmpty { section(String(localized: "前後三天"), near) }
                    if !older.isEmpty { section(String(localized: "更早或更晚"), older) }
                }
            }
            .frame(height: 300)
            HStack {
                Spacer()
                Button("取消") { dismiss() }
                    .buttonStyle(SheetPillButtonStyle(.secondary))
                    .keyboardShortcut(.cancelAction)
                Button("合併") {
                    if let picked, let meeting = try? model.db.meeting(picked) { onPick(meeting) }
                    dismiss()
                }
                .buttonStyle(SheetPillButtonStyle(.primary))
                .keyboardShortcut(.defaultAction)
                .disabled(picked == nil)
            }
        }
        .sheetChrome(width: 520)
    }

    private func section(_ title: String, _ rows: [MeetingRow]) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(.callout).foregroundStyle(.secondary).padding(.leading, 4).padding(.top, 4)
            ForEach(rows) { row in item(row) }
        }
    }

    private func item(_ row: MeetingRow) -> some View {
        let meeting = row.meeting
        let selected = picked == row.id
        let own = model.meetings.first { $0.id == meetingId }?.meeting
        let otherLanguage = own.map { $0.language != meeting.language } ?? false
        var meta = [meeting.meetingDate, TimeFormat.string(Double(meeting.durationSeconds ?? 0))]
        if meeting.folderId != nil { meta.append(model.folderPathText(meeting.folderId)) }
        return Button { picked = row.id } label: {
            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: 3) {
                    Text(meeting.displayTitle).font(.body).lineLimit(1)
                    Text(meta.joined(separator: "・")).font(.callout).foregroundStyle(.secondary)  // l10n-skip
                    if selected && otherLanguage {
                        Text("兩場的會議語言不同，合併後照這場的語言整理").font(.callout).foregroundStyle(Color.signal)
                    }
                }
                Spacer()
                if selected { Image(systemName: "checkmark").foregroundStyle(Color.celadon).fontWeight(.semibold) }
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 8)
            .background(RoundedRectangle(cornerRadius: 10).fill(selected ? Color.celadon.opacity(0.16) : .clear))
            .overlay(RoundedRectangle(cornerRadius: 10).strokeBorder(selected ? Color.celadon.opacity(0.7) : .clear))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }
}
