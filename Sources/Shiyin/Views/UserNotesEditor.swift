import SwiftUI

// 我的筆記的輸入框（錄音中、會議頁共用；從 RecordingView.swift 分出來，2026-12-01）

/// 使用者筆記（R2.3）：換行時自動加上時間點，停下來 0.8 秒後存檔
struct UserNotesEditor: View {
    @Environment(AppModel.self) private var model
    let meetingId: Int64
    let initial: String
    let now: () -> Double?
    @State private var text = ""
    @State private var savedText = ""
    @State private var saveTask: Task<Void, Never>?

    var body: some View {
        TextEditor(text: $text).meetingText()
            .contentFont()   // 文字大小（design §38.5）
            .scrollContentBackground(.hidden)
            .padding(8)
            .background(Color.secondary.opacity(0.07), in: RoundedRectangle(cornerRadius: 8))
            .onAppear {
                text = initial
                savedText = initial
            }
            .onChange(of: text) { old, new in
                // 打開編輯器、別處改了筆記時放進來的字跟存著的一樣，不算打的：不然播放中打開，原本的筆記前面會多一個時間、還存回去
                if new != savedText, let stamp = now().map({ "[\(TimeFormat.string($0))] " }) {
                    if old.isEmpty && !new.isEmpty && !new.hasPrefix("[") {
                        text = stamp + new
                        return
                    }
                    if new.count == old.count + 1 && new.hasSuffix("\n") {
                        text = new + stamp
                        return
                    }
                }
                guard new != savedText else { return }
                saveTask?.cancel()
                saveTask = Task {
                    try? await Task.sleep(for: .milliseconds(800))
                    guard !Task.isCancelled else { return }
                    save()
                }
            }
            .onDisappear {
                saveTask?.cancel()
                // 只有使用者改過才存，避免用舊內容蓋掉別處寫進去的筆記
                if text != savedText { save() }
            }
            // 別處改了筆記（例如匯入 Markdown 筆記）：換成新的內容，不然下一次存檔會蓋回舊的
            .onChange(of: initial) { _, new in
                guard new != savedText else { return }
                saveTask?.cancel()
                text = new
                savedText = new
            }
            // 打的字還沒存（0.8 秒）時別台的版本先不套用：不然剛打的會被換掉（design §117.3）
            .holdsCloudUpdates(meetingId, while: text != savedText)
    }

    private func save() {
        savedText = text
        model.saveUserNotes(meetingId, text)
    }
}

/// 逐字稿頂部的「我的筆記」（R44.3，design §33.1）：預設收起，標籤寫有幾行；展開是錄音中同一個編輯器，播放時換行會加上播放時間。
/// 展開狀態只記這次選取期間（AppModel.userNotesExpanded，換會議收起）
struct UserNotesDisclosure: View {
    @Environment(AppModel.self) private var model
    let detail: MeetingDetail

    /// 有字的行數
    private var lineCount: Int {
        detail.meeting.userNotes.split(whereSeparator: \.isNewline).filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }.count
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 8) {
                Button {
                    withAnimation(.easeInOut(duration: 0.15)) { model.userNotesExpanded.toggle() }
                } label: {
                    HStack(spacing: 8) {
                        Image(systemName: "note.text").foregroundStyle(.secondary)
                        Text(lineCount > 0 ? String(localized: "我的筆記（\(lineCount) 行）") : String(localized: "寫筆記")).font(.callout)
                        Image(systemName: model.userNotesExpanded ? "chevron.up" : "chevron.down").font(.caption).foregroundStyle(.secondary)
                        Spacer(minLength: 0)
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                if !detail.bookmarks.isEmpty {
                    // 每個標記：跳過去、重新命名、刪除（R100）；自己畫的選單（R105.5）
                    let title = String(localized: "重點標記 \(detail.bookmarks.count)")
                    FloatingMenuDropdown(title, bordered: true) { [model, bookmarks = detail.bookmarks] in
                        bookmarks.map { bookmark in
                            .submenu("\(TimeFormat.string(bookmark.time)) \(bookmark.label)", icon: "star", [
                                .action(String(localized: "跳到這裡"), icon: "play") { model.player.seek(to: bookmark.time) },
                                .action(String(localized: "重新命名…"), icon: "pencil") { if let id = bookmark.id { model.renameTarget = .bookmark(id) } },
                                .divider,
                                .action(String(localized: "刪除"), icon: "trash", destructive: true) { if let id = bookmark.id { model.deleteBookmark(id) } },
                            ])
                        }
                    }
                    .font(.callout)
                }
            }
            .pageColumn(padding: 20)   // 跟逐字稿同一欄（design §147）
            .padding(.vertical, 8)
            if model.userNotesExpanded {
                VStack(alignment: .leading, spacing: 8) {
                    // 不能加 fixedSize：量最小高度時會用很窄的寬度，算出很高的高度，整個視窗的內容被往上推（2026-11-05 使用者看到）
                    Text("播放錄音時換行，會自動加上當下的播放時間。整理時 AI 會參考這些筆記；改完之後可以從「更多 → 重新處理」選「重新整理會議紀錄」。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    UserNotesEditor(meetingId: detail.meeting.id!, initial: detail.meeting.userNotes) {
                        model.player.isPlaying ? model.player.currentTime : nil
                    }
                    .frame(height: 180)
                    .id(detail.meeting.id)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .pageColumn(padding: 20)
                .padding(.bottom, 12)
            }
        }
    }
}
