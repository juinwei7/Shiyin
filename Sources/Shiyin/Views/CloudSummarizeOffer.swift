import SwiftUI

/// 還沒設定整理工具、設成「不整理」時的「用拾音雲端整理」（R148、R177.3、design §125.1）：按了先確認（寫清楚會送出什麼），確認後才登入、改設定、整理這場。
/// 不加 fixedSize：預留位置不在 ScrollView 裡，量最小高度時整個視窗的內容會被往上推
struct CloudSummarizeOffer: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    @Environment(\.webAuthenticationSession) private var webAuthenticationSession
    let meetingId: Int64

    var body: some View {
        let signIn = model.cloudOfferSignIn
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                if signIn.busy == .cloud {
                    ProgressView().controlSize(.small)
                    Text("在瀏覽器登入中…").foregroundStyle(.secondary)
                    Button("取消") { signIn.cancel() }
                } else {
                    Button("用拾音雲端整理") { model.cloudOfferRequest = meetingId }
                        .disabled(signIn.busy != nil)
                    Button("設定整理工具") { openWindow.settings(.provider) }
                }
            }
            // 登入過的不再寫「免費註冊」
            Text(signedIn ? "會把這場的逐字稿送到拾音雲端整理，扣方案的整理次數。" : "會把這場的逐字稿送到拾音雲端整理。免費註冊，每個月有整理的次數。")
                .font(.callout)
                .foregroundStyle(.secondary)
            if let error = signIn.errors[.cloud] {
                Label(error, systemImage: "exclamationmark.triangle")
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }
            // 電腦數超過方案（R136.3）：同設定的帳號頁
            if let page = signIn.devicesPages[.cloud] {
                Button("管理已登入的電腦…") { NSWorkspace.shared.open(page) }
            }
        }
        // 先排這一塊：不加的話外層的 VStack 只給灰字一行的高度，英文、視窗最窄時句尾被截成「…」
        .layoutPriority(1)
        .sheet(item: Binding(get: { model.cloudOfferRequest.map(request) }, set: { if $0 == nil { model.cloudOfferRequest = nil } })) {
            ConfirmSheet(request: $0)
        }
        // 匿名統計（R168.2）：出現過，一天只記一次
        .onAppear { UsageStats.shared.cloudOfferShown() }
    }

    private var signedIn: Bool { EnterpriseServer.shared.kind == .cloud && EnterpriseServer.shared.status == .signedIn }

    /// 確認（R148.2）：送出什麼、之後的會議也會用雲端、還沒登入時接下來要登入
    private func request(_ id: Int64) -> ConfirmRequest {
        // 登入失效的照沒登入走（重新登入）
        let signedIn = signedIn
        var lines = [String(localized: "・整理、提問、猜說話者時，會把逐字稿文字、你的筆記、參考文件的文字、詞彙表和會議基本資料送到拾音雲端整理，整理完不會留著。錄音檔不會送出。"),
                     String(localized: "・之後的會議轉錄完也會自動用拾音雲端整理，可以在「設定 → 整理工具」換掉。")]
        if !signedIn { lines.append(String(localized: "・接下來會在瀏覽器登入，沒有帳號可以免費註冊。")) }
        return ConfirmRequest(id: "cloudOffer:\(id)", title: String(localized: "用拾音雲端整理會議紀錄？"), message: lines.joined(separator: "\n"),
                              confirmTitle: signedIn ? String(localized: "用拾音雲端整理") : String(localized: "登入並整理"), destructive: false) {
            // 確認之後才改設定、送出（R148.4）；取消、關掉登入網頁、失敗都不碰整理工具。統計記走到哪一步（R168.2）
            UsageStats.shared.cloudOffer(.confirmed)
            if signedIn {
                let switched = model.useCloudSummarizer(for: id)
                UsageStats.shared.cloudOffer(switched ? .switched : .failed)
                if !switched { model.cloudOfferSignIn.report(.cloud, EnterpriseServer.cloudBusy) }
            } else {
                model.cloudOfferSignIn.signIn(.cloud, session: webAuthenticationSession, model: model, countsOffer: true) {
                    model.useCloudSummarizer(for: id)
                }
            }
        }
    }
}
