import AVFoundation
import Foundation

/// 環境檢查（設定 → 一般，R181.12、design §150.7）：只列跟現在的設定有關的，沒在用的整理工具、用不到的模型不列
struct EnvironmentStatus: Equatable {
    struct Item: Identifiable, Equatable {
        let id: String
        var name: String
        var ok: Bool
        /// 正常時是現況，有問題時是怎麼辦
        var detail: String
    }

    var items: [Item]
    var problems: [Item] { items.filter { !$0.ok } }
    var fine: [Item] { items.filter(\.ok) }

    @MainActor
    static func check(models: ModelStore) -> EnvironmentStatus {
        var items: [Item] = []
        if let account = EnterpriseServer.shared.account {
            let signedIn = EnterpriseServer.shared.isSignedIn
            items.append(Item(id: "account", name: EnterpriseServer.named(String(localized: "企業伺服器"), cloud: String(localized: "拾音雲端")), ok: signedIn,
                              detail: signedIn ? String(localized: "已登入 \(account.email)（\(account.serverName)）")
                                  : String(localized: "登入已失效：到「設定 → 帳號」重新登入")))
        }
        // 正式轉錄用 macOS 內建、企業伺服器時，這台 Mac 不用轉錄模型（R50.7）
        if !AppSettings.useSystemTranscriber && !AppSettings.usesEnterpriseTranscription {
            let model = ModelStore.transcription(for: AppSettings.defaultMeetingLanguage)
            let name = switch model {
            case .qwen, .qwenEncoder: String(localized: "轉錄模型 Qwen3-ASR 1.7B")
            case .japanese: String(localized: "\(MeetingLanguage.uiNames(model: "turbo"))轉錄模型")
            case .breeze, .languageDetection: String(localized: "轉錄模型 Breeze ASR 25")
            }
            items.append(modelItem("transcription", name, models.combinedState(model),
                                   fix: String(localized: "到設定的「模型與空間」下載，或在「轉錄」把正式轉錄改成 macOS 內建")))
        }
        let download = String(localized: "到設定的「模型與空間」下載")
        items.append(modelItem("languageDetection", String(localized: "語言偵測模型"), models.state(.languageDetection), fix: download))
        items.append(modelItem("diarizer", String(localized: "說話者辨識模型"), models.diarizerState, fix: download))
        let mic = AVCaptureDevice.authorizationStatus(for: .audio)
        items.append(Item(id: "microphone", name: String(localized: "麥克風權限"), ok: mic == .authorized || mic == .notDetermined,
                          detail: mic == .authorized ? String(localized: "已允許") : mic == .notDetermined ? String(localized: "第一次錄音時會詢問")
                              : String(localized: "到「系統設定 → 隱私權與安全性 → 麥克風」打開拾音")))
        if let summarizer = summarizerItem() { items.append(summarizer) }
        return EnvironmentStatus(items: items)
    }

    private static func modelItem(_ id: String, _ name: String, _ state: ModelStore.State, fix: String) -> Item {
        Item(id: id, name: name, ok: state == .installed,
             detail: state == .installed ? String(localized: "已下載") : state.isBusy ? String(localized: "正在下載") : fix)
    }

    /// 現在選的整理工具（R45）；不整理、還沒選就不列。公司、雲端的登入失效在帳號那一項
    @MainActor
    private static func summarizerItem() -> Item? {
        let provider = AppSettings.provider
        let problem = AppSettings.summarizerProblem
        guard provider != .none, !(problem == .enterpriseSignedOut && EnterpriseServer.shared.account != nil) else { return nil }
        return Item(id: "summarizer", name: String(localized: "整理工具 \(provider.shortLabel)"), ok: problem == nil,
                    detail: problem?.message ?? summarizerDetail(provider))
    }

    /// 可以用的時候寫出用的是哪一份：CLI 的位置（桌面版附的 codex 寫是哪個 app 的，R55.3）、key、網址和模型
    @MainActor
    private static func summarizerDetail(_ provider: LLMProvider) -> String {
        if let name = provider.cliName, let tool = Paths.locateTool(name) {
            return tool.desktopApp.map { String(localized: "\($0) 附的 codex") } ?? tool.url.path
        }
        if provider == .openaiCompatible {
            return "\(OpenAICompatibleAPI.normalized(OpenAICompatibleAPI.savedBaseURL)?.host(percentEncoded: false) ?? "")・\(AppSettings.model)"   // l10n-skip
        }
        return provider.usesAPIKey ? String(localized: "已儲存在鑰匙圈") : String(localized: "已登入")
    }
}
