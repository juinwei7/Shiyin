import SwiftUI

// 會議紀錄的編輯器（從 NotesTabs.swift 分出來，2026-12-01）

extension Binding {
    /// 編輯中的草稿（可能是 nil）給編輯器用：草稿已經是 nil 時讀到 fallback，寫入不理會。
    /// 不能用 `Binding($editing)`：按「完成」「取消」把草稿設成 nil 時，同一次更新裡編輯器的欄位還會再讀一次，
    /// 它會強制解開 nil 而閃退（3.2.0 的錯誤，3.2.1 修正）
    init(draft base: Binding<Value?>, fallback: Value) {
        self.init(get: { base.wrappedValue ?? fallback },
                  set: { if base.wrappedValue != nil { base.wrappedValue = $0 } })
    }
}

/// 編輯清單用的陣列元素綁定：刪掉一條之後 SwiftUI 可能還會用舊的位置讀寫一次，越界時讀到空值、不寫入，不會閃退
extension Binding where Value: MutableCollection & RangeReplaceableCollection, Value.Index == Int {
    func safe(_ index: Int, fallback: Value.Element) -> Binding<Value.Element> {
        Binding<Value.Element>(
            get: { wrappedValue.indices.contains(index) ? wrappedValue[index] : fallback },
            set: { if wrappedValue.indices.contains(index) { wrappedValue[index] = $0 } })
    }
}

/// 編輯中的清單：每一列有自己的編號，往上移、往下移、刪掉別條時正在打字的還是同一列。
/// 照第幾條編號的話游標留在原本的位置，接著打的字會進到別條
struct EditableRows<Item, Content: View>: View {
    @Binding var items: [Item]
    let fallback: Item
    @ViewBuilder let content: (Binding<Item>, EditableRow) -> Content
    @State private var ids = EditableRowIDs()

    var body: some View {
        ForEach(ids.rows(items.count), id: \.id) { row in
            content($items.safe(row.index, fallback: fallback), EditableRow(index: row.index, count: items.count, move: { target in
                guard items.indices.contains(row.index), items.indices.contains(target) else { return }
                ids.swap(row.index, target)
                items.swapAt(row.index, target)
            }, delete: {
                guard items.indices.contains(row.index) else { return }
                ids.remove(row.index)
                items.remove(at: row.index)
            }))
        }
    }
}

struct EditableRow {
    let index: Int
    let count: Int
    let move: (Int) -> Void
    let delete: () -> Void
}

/// 每一列的編號。一般的 class：跟著清單一起改，不用另外叫畫面重算
final class EditableRowIDs {
    private var ids: [Int] = []
    private var next = 0

    /// 現在的每一列。新增的在最後面
    func rows(_ count: Int) -> [(id: Int, index: Int)] {
        while ids.count < count { ids.append(next); next += 1 }
        ids.removeLast(ids.count - count)
        return ids.enumerated().map { (id: $1, index: $0) }
    }

    func swap(_ a: Int, _ b: Int) { ids.swapAt(a, b) }
    func remove(_ index: Int) { ids.remove(at: index) }
}

/// 手動編輯會議紀錄（R6.6）：每一條都是可以改的欄位，可以新增、刪除、上下移動；按「完成」才存成新版本
struct NotesEditor: View {
    @Environment(\.textScale) private var scale
    @Binding var notes: MeetingNotes
    let onFinish: (Bool) -> Void
    /// 打開時有每個人的重點才顯示那一段（刪光了也留著，可以再新增）
    @State private var showsPeople: Bool

    init(notes: Binding<MeetingNotes>, onFinish: @escaping (Bool) -> Void) {
        _notes = notes
        self.onFinish = onFinish
        _showsPeople = State(initialValue: !notes.wrappedValue.people.isEmpty)
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Text("編輯會議紀錄").font(.title3).fontWeight(.bold)
                Spacer()
                Button("取消") { onFinish(false) }
                    .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                    .keyboardShortcut(.cancelAction)
                Button("完成") { onFinish(true) }
                    .buttonStyle(SheetPillButtonStyle(.primary, compact: true))
                    .keyboardShortcut(.defaultAction)
            }
            .pageColumn(padding: 32)
            .padding(.vertical, 10)
            Divider()
            ScrollView {
                VStack(alignment: .leading, spacing: 22) {
                    TextField("標題", text: $notes.title).contentTitleFont(18)
                    EditorSection(title: String(localized: "摘要")) { ItemsEditor(items: $notes.summary) }
                    EditorSection(title: String(localized: "決議")) { ItemsEditor(items: $notes.decisions) }
                    EditorSection(title: String(localized: "待辦")) { ActionItemsEditor(items: $notes.actionItems) }
                    EditorSection(title: String(localized: "未決問題")) { ItemsEditor(items: $notes.openQuestions) }
                    // 議題（原「詳細」分頁的編輯器，R44.1 合併成一份）
                    EditorSection(title: String(localized: "議題")) {
                        EditableRows(items: $notes.topics, fallback: .init(title: "", start: "", points: [])) { topic, row in
                            VStack(alignment: .leading, spacing: 8) {
                                HStack {
                                    TextField("時間", text: topic.start).frame(width: 70 * scale).monospacedDigit()
                                    TextField("議題", text: topic.title).contentTitleFont(16)
                                    Button(action: row.delete) { Image(systemName: "trash") }
                                        .buttonStyle(.borderless).help("刪除這個議題").accessibilityLabel("刪除這個議題")
                                }
                                ItemsEditor(items: topic.points)
                            }
                        }
                        Button("新增議題", systemImage: "plus") {
                            notes.topics.append(.init(title: "", start: "", points: []))
                        }
                        .buttonStyle(.borderless)
                        .contentFont(.callout)
                    }
                    ForEach(notes.custom.indices, id: \.self) { i in
                        let section = $notes.custom.safe(i, fallback: .init(title: "", items: []))
                        EditorSection(title: section.wrappedValue.title) { ItemsEditor(items: section.items) }
                    }
                    // 每個人的重點（R92，「人物」顯示的那一段）：有這一段時才出現，原本的編輯器不變；同議題，名字欄＋重點
                    if showsPeople {
                        EditorSection(title: String(localized: "每個人的重點")) {
                            EditableRows(items: $notes.people, fallback: .init(name: "", points: [])) { person, row in
                                VStack(alignment: .leading, spacing: 8) {
                                    HStack {
                                        TextField("名字", text: person.name).contentTitleFont(16)
                                        Button(action: row.delete) { Image(systemName: "trash") }
                                            .buttonStyle(.borderless).help("刪除這個人的重點").accessibilityLabel("刪除這個人的重點")
                                    }
                                    ItemsEditor(items: person.points)
                                }
                            }
                            Button("新增一個人", systemImage: "plus") {
                                notes.people.append(.init(name: "", points: []))
                            }
                            .buttonStyle(.borderless)
                            .contentFont(.callout)
                        }
                    }
                    if !notes.reviewItems.isEmpty {
                        EditorSection(title: String(localized: "待確認")) {
                            ForEach(Array(notes.reviewItems.enumerated()), id: \.offset) { index, item in
                                HStack(alignment: .firstTextBaseline) {
                                    Text(item.time).monospacedDigit().foregroundStyle(.secondary)
                                    Text(item.question).meetingText()
                                    Spacer()
                                    Button { if notes.reviewItems.indices.contains(index) { notes.reviewItems.remove(at: index) } } label: { Image(systemName: "trash") }
                                        .buttonStyle(.borderless).help("刪除這一題").accessibilityLabel("刪除這一題")
                                }
                            }
                        }
                    }
                }
                .textFieldStyle(.sheetCompact)
                .contentFont()   // 文字大小（design §38.5）
                .frame(maxWidth: .infinity, alignment: .leading)
                .pageColumn(padding: 32)
                .padding(.vertical, 20)
            }
        }
    }
}

private struct EditorSection<Content: View>: View {
    let title: String
    @ViewBuilder var content: Content

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title).contentTitleFont(16)
            content
        }
    }
}

private struct ItemsEditor: View {
    @Environment(\.textScale) private var scale
    @Binding var items: [MeetingNotes.Item]

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            EditableRows(items: $items, fallback: .init(text: "")) { item, row in
                HStack(spacing: 6) {
                    TextField("內容", text: item.text, axis: .vertical).meetingText()
                    TextField("時間", text: item.time).frame(width: 64 * scale).monospacedDigit()
                    RowButtons(row: row)
                }
            }
            Button("新增一條", systemImage: "plus") { items.append(.init(text: "")) }
                .buttonStyle(.borderless)
                .contentFont(.callout)
        }
    }
}

private struct ActionItemsEditor: View {
    @Environment(\.textScale) private var scale
    @Binding var items: [MeetingNotes.ActionItem]

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            EditableRows(items: $items, fallback: .init(owner: "", task: "", due: "")) { item, row in
                HStack(spacing: 6) {
                    TextField("負責人", text: item.owner).frame(width: 90 * scale)
                    TextField("事項", text: item.task, axis: .vertical).meetingText()
                    TextField("yyyy-MM-dd", text: item.due).frame(width: 100 * scale).monospacedDigit()
                    TextField("時間", text: item.time).frame(width: 64 * scale).monospacedDigit()
                    RowButtons(row: row)
                }
            }
            Button("新增待辦", systemImage: "plus") { items.append(.init(owner: "", task: "", due: "")) }
                .buttonStyle(.borderless)
                .contentFont(.callout)
        }
    }
}

private struct RowButtons: View {
    let row: EditableRow

    var body: some View {
        HStack(spacing: 2) {
            // VoiceOver 唸得出名字（R160.14）
            Button { row.move(row.index - 1) } label: { Image(systemName: "chevron.up") }.disabled(row.index == 0).help("往上移").accessibilityLabel("往上移")
            Button { row.move(row.index + 1) } label: { Image(systemName: "chevron.down") }.disabled(row.index >= row.count - 1).help("往下移").accessibilityLabel("往下移")
            Button(action: row.delete) { Image(systemName: "trash") }.help("刪除").accessibilityLabel("刪除")
        }
        .buttonStyle(.borderless)
    }
}
