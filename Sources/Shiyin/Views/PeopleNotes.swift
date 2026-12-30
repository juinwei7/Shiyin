import SwiftUI

// 紀錄分頁的「人物」（從 NotesTabs.swift 分出來，2026-12-01）

/// 右上角的「編輯」按鈕；有上一版時旁邊多一顆「復原上一版」（R44.4，原本在「更多」）；左邊是「條列｜心智圖」（R67）
/// 人物（R92、design §66）：每個人一張：頭像、名字、說了多久，重點（時間點、待確認的標記）、負責的待辦。
/// 這場的紀錄還沒有每個人的重點時說明原因；有兩位以上說話者時可以只補上這一段（其他段落不動）
struct PeopleNotes: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail
    let notes: MeetingNotes

    var body: some View {
        if notes.people.contains(where: { !$0.points.isEmpty }) {
            let spoken = spokenSeconds
            let total = spoken.values.reduce(0, +)
            let editingCard = editingCard
            VStack(alignment: .leading, spacing: 16) {
                // 每個人一張卡片（design §101.1）
                NoteGroups(groups: notes.people, ref: NoteGroupRef.person) { p, person in
                    if !person.points.isEmpty {
                        NotesCard { card(p, person, spoken: spoken, total: total) }
                            .environment(\.noteItemCard, NoteItemCard(index: p, editing: p == editingCard))
                    }
                }
            }
            .padding(.top, 10)
        } else {
            VStack(alignment: .leading, spacing: 12) {
                if detail.speakers.count < 2 {
                    Text("這場會議只有一位說話者（或沒有辨識說話者），沒有依人物整理的重點。").foregroundStyle(.secondary)
                } else {
                    Text("這場的會議紀錄還沒有每個人的重點。").foregroundStyle(.secondary)
                    Button("產生每個人的重點", systemImage: "person.2") { model.generatePeopleNotes() }
                        .disabled(model.detailStatus?.isActive == true)
                        .help(model.detailStatus?.isActive == true ? String(localized: "正在處理這場會議，完成後才能產生")
                              : String(localized: "用整理工具依說話者整理每個人的重點；摘要、決議、待辦這些段落不會變"))
                }
            }
            .contentFont()
            .padding(.top, 10)
        }
    }

    private func card(_ p: Int, _ person: MeetingNotes.Person, spoken: [Int: Double], total: Double) -> some View {
        let idx = speakerIdx(person.name)
        let owned = notes.actionItems.enumerated().filter { owns($0.element.owner, person.name) }
        return VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 10) {
                PersonAvatar(name: person.name, color: idx.map(Color.speaker) ?? Color.person(person.name),
                             size: 30, isMe: idx != nil && idx == detail.selfIdx)
                VStack(alignment: .leading, spacing: 2) {
                    Text(person.name).contentTitleFont(16)
                    if let idx, let seconds = spoken[idx], total > 0 {
                        Text("說了 \(TimeFormat.duration(Int(seconds.rounded())))（\(Int((seconds / total * 100).rounded()))%）")
                            .contentFont(.caption)
                            .foregroundStyle(.secondary)
                    }
                }
            }
            ItemList(items: person.points, detail: detail) { .person(p, $0) }
            if !owned.isEmpty {
                Text("負責的待辦").contentFont(.callout).foregroundStyle(.secondary).padding(.top, 4)
                ItemList(items: owned.map { MeetingNotes.Item(text: dueText($0.element), time: $0.element.time) }, detail: detail) {
                    .actionItems(owned[$0].offset)
                }
            }
        }
    }

    /// 編輯框放哪一張卡片：動手的那一張；它沒有這一條了（拾音重開過、紀錄變了）放第一張有的
    private var editingCard: Int? {
        switch model.editingNoteItem {
        case .person(let p, _): return p
        case .actionItems(let i) where notes.actionItems.indices.contains(i):
            let holders = notes.people.indices.filter { !notes.people[$0].points.isEmpty && owns(notes.actionItems[i].owner, notes.people[$0].name) }
            return holders.first { $0 == model.noteItemEdit?.card } ?? holders.first
        default: return nil
        }
    }

    /// 每位說話者在正式逐字稿裡說了幾秒
    private var spokenSeconds: [Int: Double] {
        var seconds: [Int: Double] = [:]
        for s in detail.segments where s.kind == "final" {
            if let idx = s.speaker { seconds[idx, default: 0] += max(0, s.end - s.start) }
        }
        return seconds
    }

    /// 名字對到哪一位說話者（不分大小寫、去頭尾空白）；對不到是 nil，頭像照名字算顏色（同人物頁）
    private func speakerIdx(_ name: String) -> Int? {
        let target = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return detail.speakers.first { $0.value.trimmingCharacters(in: .whitespacesAndNewlines).caseInsensitiveCompare(target) == .orderedSame }?.key
    }

    /// 負責人跟名字一樣或包含名字（不分大小寫，同人物頁的待辦，R85.3）
    private func owns(_ owner: String, _ name: String) -> Bool {
        let target = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return !target.isEmpty && owner.range(of: target, options: .caseInsensitive) != nil
    }

    private func dueText(_ item: MeetingNotes.ActionItem) -> String {
        item.due.isEmpty ? item.task : String(localized: "\(item.task)（期限 \(item.due)）")
    }
}
