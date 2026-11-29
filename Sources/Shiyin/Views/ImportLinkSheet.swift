import SwiftUI

/// 從連結匯入（R135、design §99.4）：貼上分享的網址，自動解析、先看是哪一場，再按「匯入」
struct ImportLinkSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Bindable var state: LinkImport

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            SheetHeader(title: String(localized: "從連結匯入"),
                        subtitle: String(localized: "貼上同事給你的分享網址（瀏覽器打開是網頁版的那一個），拾音先顯示是哪一場，再按「匯入」。"))
            VStack(alignment: .leading, spacing: 6) {
                SheetFieldLabel(String(localized: "網址"))
                SheetTextField(placeholder: "https://…/s/…", text: $state.text, focusOnAppear: true) { importNow() }  // l10n-skip
            }
            statusView
                .frame(maxWidth: .infinity, minHeight: 112, alignment: .topLeading)
            HStack(spacing: 10) {
                Spacer()
                Button("取消") { dismiss() }
                    .keyboardShortcut(.cancelAction)
                    .buttonStyle(SheetPillButtonStyle(.secondary))
                if let ready = state.ready, ready.summary.viewOnly {
                    // 只能看（R137.2）：換成打開網頁版
                    Button("在網頁上看") {
                        NSWorkspace.shared.open(ready.link.webURL)
                        dismiss()
                    }
                    .keyboardShortcut(.defaultAction)
                    .buttonStyle(SheetPillButtonStyle(.primary))
                } else {
                    Button("匯入") { importNow() }
                        .keyboardShortcut(.defaultAction)
                        .buttonStyle(SheetPillButtonStyle(.primary))
                        .disabled(state.ready == nil)
                }
            }
        }
        .padding(24)
        .frame(width: 480)
        .onDisappear { state.cancel() }
    }

    @ViewBuilder private var statusView: some View {
        switch state.status {
        case .empty, .waiting:
            Text("連結的網址、通知信裡的網址都可以，整段訊息貼進來也行。")
                .font(.callout).foregroundStyle(.secondary)
        case .invalid:
            note("exclamationmark.circle", String(localized: "這不是拾音分享的網址：要是瀏覽器打開分享時，網址列上的那一個（…/s/…）。"))
        case .loading(let host):
            HStack(spacing: 8) {
                ProgressView().controlSize(.small)
                Text("正在讀取 \(host) 上的分享…").font(.callout).foregroundStyle(.secondary)
            }
        case .failed(let message):
            note("exclamationmark.triangle", message)
        case .ready(let link, let summary):
            preview(link, summary)
        case .needsPassword(let host, let wrong):
            // 密碼連結（R137.1）
            VStack(alignment: .leading, spacing: 8) {
                note(wrong ? "exclamationmark.triangle" : "lock", wrong ? String(localized: "密碼不對，再試一次。")
                                                                       : String(localized: "這個連結要密碼（\(host)）。請向分享的人要密碼。"))
                HStack(spacing: 8) {
                    SecureField("密碼", text: $state.password)
                        .textFieldStyle(.sheetCompact)
                        .frame(maxWidth: 260)
                        .onSubmit { state.submitPassword() }
                    Button("確定") { state.submitPassword() }
                        .buttonStyle(SheetPillButtonStyle(.secondary, compact: true))
                        .disabled(state.password.isEmpty)
                }
            }
        }
    }

    private func note(_ icon: String, _ text: String) -> some View {
        Label { Text(text).fixedSize(horizontal: false, vertical: true) } icon: { Image(systemName: icon) }
            .font(.callout)
            .foregroundStyle(.secondary)
    }

    /// 預覽卡：標題、誰分享・日期・長度、帶了哪些內容、大小・來自哪台伺服器
    private func preview(_ link: EnterpriseShares.ShareLink, _ summary: EnterpriseShares.Summary) -> some View {
        let first = [String(localized: "\(summary.from.display) 分享"), summary.meeting?.meetingDate ?? "",
                     summary.meeting?.durationSeconds.map { TimeFormat.duration($0) } ?? ""].filter { !$0.isEmpty }
        let second = [ByteCountFormatter.string(fromByteCount: summary.bytes, countStyle: .file),
                      String(localized: "來自 \(EnterpriseServer.displayHost(link.server))")]
        let imported = !((try? model.db.meetingsFromShare(link.id)) ?? []).isEmpty
        return VStack(alignment: .leading, spacing: 6) {
            Text(summary.title).font(.system(size: 15, weight: .semibold)).lineLimit(2)
            Text(first.joined(separator: " · ")).foregroundStyle(.secondary)
            Text("內容：\(summary.contents.displayText)").foregroundStyle(.secondary)
            Text(second.joined(separator: " · ")).foregroundStyle(.secondary)
            if summary.viewOnly {
                Text("分享的人設定只能看，不能匯入；可以在網頁上看紀錄、逐字稿、聽錄音。").foregroundStyle(.secondary).padding(.top, 2)
            } else if imported {
                Text("之前匯入過，匯入時會問要取代還是另存一份。").foregroundStyle(.secondary).padding(.top, 2)
            }
        }
        .font(.callout)
        .padding(14)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color.cardFill))
        .overlay(RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(Color.cardStroke))
    }

    private func importNow() {
        guard let ready = state.ready, !ready.summary.viewOnly else { return }
        dismiss()
        Task { await model.importFromLink(ready.link, summary: ready.summary) }
    }
}
