import AuthenticationServices
import SwiftUI

/// 設定 → 帳號，登入了公司的伺服器時（R49、design §36.3、§109.3）：帳號、轉錄和整理要不要用企業伺服器（R49.3）、登出。
/// 還沒登入時是 AccountSettings 的三個選項
struct EnterpriseServerSettings: View {
    @Environment(AppModel.self) private var model
    @Environment(\.webAuthenticationSession) private var webAuthenticationSession
    @State private var signIn = AccountSignIn()

    private var server: EnterpriseServer { .shared }

    var body: some View {
        if let account = server.account {
            LabeledContent("伺服器") {
                HStack(spacing: 8) {
                    // 公司的 logo（R142.1、design §114.2）
                    if let logo = server.companyLogo {
                        Image(nsImage: logo)
                            .resizable()
                            .aspectRatio(contentMode: .fit)
                            .frame(width: 20, height: 20)
                            .clipShape(RoundedRectangle(cornerRadius: 5, style: .continuous))
                            .accessibilityLabel(Text("公司的 logo"))
                    }
                    Text("\(account.companyName)（\(server.host)）").textSelection(.enabled)
                }
            }
            LabeledContent("帳號") {
                HStack(spacing: 8) {
                    Text(account.email).textSelection(.enabled)
                    if server.isSignedIn {
                        Text("已登入").foregroundStyle(Color.celadon)
                    } else {
                        Text("登入已失效").foregroundStyle(.red)
                    }
                }
            }
            if case .expired(let message) = server.status {
                Text(message).font(.caption).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                Button(signIn.busy != nil ? "登入中…" : "重新登入") {
                    signIn.companyURL = server.savedURL?.absoluteString ?? ""
                    signIn.signIn(.company, session: webAuthenticationSession, model: model)
                }
                .disabled(signIn.busy != nil)
                if let error = signIn.errors[.company] {
                    Text(error).font(.caption).foregroundStyle(.red).fixedSize(horizontal: false, vertical: true)
                }
                if let page = signIn.devicesPages[.company] {
                    Button("管理已登入的電腦…") { NSWorkspace.shared.open(page) }
                }
            }
            // 公司規定（R142.3）：資料保留、匯出浮水印
            if !CompanyPolicy.lines(account).isEmpty {
                LabeledContent("公司規定") {
                    VStack(alignment: .trailing, spacing: 3) {
                        ForEach(CompanyPolicy.lines(account), id: \.self) { Text($0) }
                    }
                    .multilineTextAlignment(.trailing)
                }
            }
            ServerUseToggles()
            // 雲端紀錄（R144.1）：公司打開了才有
            if account.records == true { CloudRecordsSettings() }
            // 公司關掉伺服器轉錄時（R50.9）：錄音不會送到伺服器；伺服器用外部服務轉錄時寫出送到哪裡（R143）
            Group {
                if !server.transcribes {
                    Text("轉錄：公司的伺服器沒有提供轉錄，錄音在這台 Mac 上轉錄，不會送出。")
                } else if let external = account.transcriptionExternal {
                    Text("轉錄：錄音會送到 \(server.host)（公司的伺服器），再由伺服器切成小段送到\(external.phrase)轉錄，轉完就刪。說話者辨識和聲紋在這台 Mac 上做，聲紋、筆記、會議紀錄不會因為轉錄送出。")
                } else {
                    Text("轉錄：錄音會送到 \(server.host)（公司的伺服器），轉完就刪。說話者辨識和聲紋在這台 Mac 上做，聲紋、筆記、會議紀錄不會因為轉錄送出。伺服器用的轉錄引擎：\(engineName(account.engine))。")
                }
            }
            .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            // 分享（R125.8、design §99.5）：公司有開時
            if account.sharing != nil {
                Text("分享：你分享的會議（封包）存在 \(server.host)，直到你停止分享或到期；收到的人匯入後是他自己的一份。")
                    .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            Button("登出", role: .destructive) { Task { await signIn.signOut(model: model) } }
        }
    }

    private func engineName(_ engine: String) -> String {
        engine == "qwen" ? String(localized: "Qwen3-ASR（阿里巴巴開源）") : String(localized: "Breeze ASR 25（聯發科）")
    }
}
