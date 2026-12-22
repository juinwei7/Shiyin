import SwiftUI

/// 動態（R146、design §123.4）：工具列齒輪左邊的鈴鐺，有新的時一個紅點；點了開 popover
struct ActivityBellButton: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        Button { model.showActivity.toggle() } label: {
            Label("動態", systemImage: "bell")
                .overlay(alignment: .topTrailing) {
                    if ActivityLog.shared.hasUnseen {
                        Circle().fill(Color.red).frame(width: 7, height: 7).offset(x: 2, y: -1)
                            .accessibilityHidden(true)
                    }
                }
        }
        .help("動態")
        .accessibilityValue(ActivityLog.shared.hasUnseen ? String(localized: "有新的動態") : "")
        .popover(isPresented: $model.showActivity, arrowEdge: .bottom) { ActivityPanel() }
    }
}

/// 動態的清單：新的在上，這次打開時新的那幾條粗體
struct ActivityPanel: View {
    @Environment(AppModel.self) private var model
    @State private var fresh: Set<String> = []
    @State private var expanded: String?

    private var activity: ActivityLog { .shared }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack {
                Text("動態").font(.headline).accessibilityAddTraits(.isHeader)
                Spacer()
                Button("全部清除") { activity.clear() }
                    .buttonStyle(.plain)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .disabled(activity.items.isEmpty)
            }
            .padding(.horizontal, 16)
            .padding(.top, 14)
            .padding(.bottom, 8)
            if activity.items.isEmpty {
                VStack(spacing: 6) {
                    Text("還沒有動態").foregroundStyle(.secondary)
                    Text("錄音、轉錄、整理完成和伺服器的公告會列在這裡")
                        .font(.callout).foregroundStyle(.tertiary).multilineTextAlignment(.center)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .frame(maxWidth: .infinity)
                .padding(.horizontal, 24)
                .padding(.top, 20)
                .padding(.bottom, 32)
            } else {
                ScrollView {
                    LazyVStack(spacing: 2) {
                        ForEach(activity.items) { item in
                            ActivityRow(item: item, meeting: meeting(item), fresh: fresh.contains(item.id), expanded: expanded == item.id) {
                                tap(item)
                            }
                        }
                    }
                    .padding(.horizontal, 8)
                    .padding(.bottom, 8)
                }
                .scrollBounceBehavior(.basedOnSize)
                .frame(maxHeight: 460)
                .fixedSize(horizontal: false, vertical: true)
            }
        }
        .frame(width: 380)
        .onAppear {
            fresh = activity.opened()
            expanded = model.activityFocus
            model.activityFocus = nil
        }
        .onChange(of: model.activityFocus) { _, focus in
            guard let focus else { return }
            expanded = focus
            model.activityFocus = nil
        }
    }

    /// 資料庫裡現在的那場（改了名用新的標題）；刪了是 nil
    private func meeting(_ item: ActivityLog.Item) -> Meeting? {
        guard let id = item.meetingId else { return nil }
        return (model.meetings.first { $0.id == id } ?? model.trash.first { $0.id == id })?.meeting
    }

    private func tap(_ item: ActivityLog.Item) {
        if item.kind == .announcement {
            withAnimation(.easeInOut(duration: 0.18)) { expanded = expanded == item.id ? nil : item.id }
        } else {
            model.showActivity = false
            model.openActivityItem(item)
        }
    }
}

private struct ActivityRow: View {
    @Environment(AppModel.self) private var model
    let item: ActivityLog.Item
    let meeting: Meeting?
    let fresh: Bool
    let expanded: Bool
    let action: () -> Void
    @State private var hovering = false

    var body: some View {
        let text = item.display(meeting: meeting)
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: item.symbol)
                .font(.system(size: 15))
                .frame(width: 22)
                .foregroundStyle(.secondary)
                .padding(.top, 1)
            VStack(alignment: .leading, spacing: 3) {
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Text(text.title)
                        .fontWeight(fresh ? .bold : .regular)
                        .lineLimit(2)
                    Spacer(minLength: 0)
                    Text(ActivityLog.when(item.date))
                        .font(.caption)
                        .foregroundStyle(.tertiary)
                        .fixedSize()
                }
                if expanded, let announcement = item.announcement {
                    VStack(alignment: .leading, spacing: 8) {
                        if let window = announcement.window { Text(window).foregroundStyle(.secondary) }
                        if !announcement.body.isEmpty { Text(announcement.shownBody).textSelection(.enabled) }
                        if let url = announcement.url {
                            Button("打開連結") { NSWorkspace.shared.open(url) }
                                .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                        }
                    }
                    .font(.callout)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(.top, 2)
                } else if !text.detail.isEmpty {
                    Text(text.detail)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .lineLimit(item.kind == .recorded ? 3 : 2)
                }
            }
        }
        .padding(.vertical, 8)
        .padding(.leading, 8)
        .contentShape(Rectangle())
        .onTapGesture(perform: action)
        .floatingRowMenu { entries }
        .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Color.primary.opacity(hovering ? 0.06 : 0)))
        .onSettledHover { hovering = $0 }
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.isButton)
    }

    private var entries: [MenuEntry] {
        var list: [MenuEntry] = []
        if item.kind != .announcement, item.shareId != nil || meeting != nil {
            list.append(.action(String(localized: "打開"), icon: "arrow.up.forward.square") { action() })
        }
        if let url = item.announcement?.url {
            list.append(.action(String(localized: "打開連結"), icon: "safari") { NSWorkspace.shared.open(url) })
        }
        if !list.isEmpty { list.append(.divider) }
        list.append(.action(String(localized: "刪除"), icon: "trash", destructive: true) { ActivityLog.shared.delete(item.id) })
        return list
    }
}
