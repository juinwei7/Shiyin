import SwiftUI

/// 設定的「iCloud 同步」（R147、design §124.4）：開關、狀態、說明、刪除 iCloud 裡的會議。Mac 在帳號頁，iPhone 是設定首頁的一頁
struct ICloudSyncSettings: View {
    @Environment(AppModel.self) private var model
    @State private var enabling = false
    @State private var confirm: ConfirmRequest?

    private var icloud: ICloudSync { .shared }
    private var cloud: CloudRecords { .icloud }

    /// 打開了、這個帳號也打開了同步
    private var syncing: Bool { icloud.account != nil && cloud.enabled }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Toggle("用 iCloud 同步這台的會議", isOn: Binding(get: { syncing }, set: { on in
                if on {
                    icloud.setOn(true)
                    cloud.refreshCounts()
                    enabling = true
                } else {
                    cloud.disable()
                    icloud.setOn(false)
                }
            }))
            .disabled(!syncing && icloud.blockedReason != nil)
            if !syncing, let reason = icloud.blockedReason {
                Text(reason).font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            if syncing {
                LabeledContent("狀態") { Text(CloudRecordsText.status(cloud)).multilineTextAlignment(.trailing) }
                CloudStuckRow(cloud: cloud)
                LocalAudioSetting()
                HStack {
                    Spacer()
                    Button("刪除 iCloud 裡的會議…", role: .destructive) {
                        let count = cloud.usage?.count ?? cloud.counts.synced
                        confirm = ConfirmRequest(id: "icloudDeleteRemote", title: String(localized: "刪除 iCloud 裡的會議？"),
                                                 message: CloudRecordsText.sentences(String(localized: "iCloud 裡的 \(count) 場會議會刪掉，其他裝置不再同步。各台裝置上的會議不會刪。"),
                                                                                     CloudRecordsText.deleteRemoteWarning(cloud)),
                                                 confirmTitle: String(localized: "刪除 iCloud 裡的會議")) {
                            Task {
                                do {
                                    try await cloud.deleteRemote()
                                    icloud.setOn(false)
                                } catch {
                                    model.errorMessage = error.localizedDescription
                                }
                            }
                        }
                    }
                }
            }
            Text(Self.explanation)
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            if syncing, CloudRecords.server.enabled {
                // 雲端紀錄也開著（R147.5、design §124.7）：這些會議也會在伺服器上
                Text(EnterpriseServer.named(String(localized: "雲端紀錄也開著：這些會議也會存在 \(EnterpriseServer.shared.host)，iPhone 的修改由這台傳上去。"),
                                            cloud: String(localized: "雲端紀錄也開著：這些會議也會存在拾音雲端，iPhone 的修改由這台傳上去。")))
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        }
        // 第一次打開：現有的要不要也放進去；取消就關回去（不然雲端紀錄停著、iCloud 也沒在同步）
        .sheet(isPresented: $enabling) { CloudEnableSheet(cloud: .icloud, onCancel: { icloud.setOn(false) }) }
        .sheet(item: $confirm) { ConfirmSheet(request: $0) }
    }

    nonisolated static var explanation: String {
        String(localized: "會議（含錄音）加密後存在你自己的 iCloud，只有登入同一個 Apple ID 的 Mac、iPhone 讀得到，拾音的伺服器看不到。兩台都能改，幾秒內同步。")
    }
}
